/*
 * Unless explicitly stated otherwise all files in this repository are licensed under the Apache License Version 2.0.
 * This product includes software developed at Datadog (https://www.datadoghq.com/).
 * Copyright 2026-Present Datadog, Inc.
 */

using System.Diagnostics;
using System.IO.Compression;
using Datadog.Maui.Tools.DebugIdManifestGenerator;
using Xunit;
using Outcome = Datadog.Maui.Tools.DebugIdManifestGenerator.NativeSymbolsChecker.Outcome;

namespace DebugIdManifestGenerator.Tests;

/// <summary>
/// Runs the Android native symbols targets (Datadog.Maui.AndroidNativeSymbols.targets) with
/// stand-ins for the Android build steps they hook — trimming, Mono's AOT compilation (with its
/// stamp, like the real one), the native library list packaging reads, and packaging — and
/// fakes of llvm-strip and datadog-ci, to pin what ships in the app and what is uploaded
/// (RUM-20516). The stand-in compiler writes a library with symbols when the SDK asked Mono to
/// keep them (or in debug-like mode), and a stripped one otherwise, as Mono does.
/// </summary>
public sealed class AndroidNativeSymbolsTargetTests : IDisposable
{
    private static readonly string TargetsFile = FindTargetsFile();
    private static readonly string GeneratorDll = typeof(PdbStager).Assembly.Location;
    private static readonly TimeSpan BuildTimeout = TimeSpan.FromMinutes(3);
    private const string NdkUploaded = "Native libraries: 2 uploaded, 0 skipped, 0 failed.\n✅ Uploaded symbol 2 files in 0.5 seconds.";
    private const string MappingUploaded = "✅ Uploaded symbol 1 file in 0.5 seconds.";

    private readonly DirectoryInfo _workDir = Directory.CreateTempSubdirectory();

    public void Dispose() => _workDir.Delete(recursive: true);

    private static string FindTargetsFile()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "bindings", "Datadog.Maui", "build", "Datadog.Maui.targets");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        throw new FileNotFoundException("Datadog.Maui.targets not found above " + AppContext.BaseDirectory);
    }

    private sealed record Result(int ExitCode, string Output, string[]? NdkArgs, string Root)
    {
        public string? BuildId => ReadText(Path.Combine(Root, "obj", "datadog.buildId"));
        public string StagedLibrary(string assembly) => Path.Combine(Root, "obj", "dd_ndk_upload", "arm64-v8a", $"libaot-{assembly}.dll.so");
        public string MonoOutput(string assembly) => Path.Combine(Root, "obj", "aot", $"{assembly}.dll.so");
        public string[] AotStripSettings => ReadLines("aot-runs.txt");
        public string[] TrimmerRemoveSymbolsValues => ReadLines("illink-runs.txt");
        public string[] StripCalls => ReadLines("llvm-strip-calls.txt");

        /// <summary>What the published APK ships for an assembly's compiled library.</summary>
        public Outcome? Packaged(string assembly)
        {
            using var zip = ZipFile.OpenRead(Path.Combine(Root, "publish", "com.example.app-Signed.apk"));
            var entry = zip.GetEntry($"lib/arm64-v8a/libaot-{assembly}.dll.so");
            if (entry == null)
            {
                return null;
            }
            using var contents = new MemoryStream();
            using (var stream = entry.Open())
            {
                stream.CopyTo(contents);
            }
            contents.Position = 0;
            return NativeSymbolsChecker.Check(contents);
        }

        private string[] ReadLines(string name) => File.Exists(Path.Combine(Root, "obj", name)) ? File.ReadAllLines(Path.Combine(Root, "obj", name)) : [];
        private static string? ReadText(string path) => File.Exists(path) ? File.ReadAllText(path).Trim() : null;
    }

    /// <param name="marshalMethods">.NET 10's Release default: the compiled libraries come back in _AotResolvedFileToPublish.</param>
    /// <param name="debugLike">AndroidIncludeDebugSymbols=true, as with -p:AndroidIncludeDebugSymbols=true.</param>
    /// <param name="trimmerRemoveSymbols">A TrimmerRemoveSymbols the customer passes, if any.</param>
    /// <param name="monoStripsAnyway">The compiler stand-in strips whatever the SDK asked (as if the Android build changed).</param>
    /// <param name="packagingBypassesSdk">Packaging takes Mono's output directly (as if the Android build changed).</param>
    /// <param name="lateProperties">Properties set after the SDK's targets are imported, as a Directory.Build.targets does.</param>
    /// <param name="linesIn">Which compiled libraries get line information, when Mono keeps symbols: "App" (as when only the app's assembly has a PDB), "all" or "none".</param>
    /// <param name="bundleConfig">If set, packaging also makes an AAB, with this BundleConfig.pb.</param>
    /// <param name="packageFormats">AndroidPackageFormats: Release's default, unless set.</param>
    /// <param name="packageFormat">AndroidPackageFormat, if set; otherwise Android derives it from AndroidPackageFormats.</param>
    private Result Publish(
        bool native = true,
        bool uploadSymbols = true,
        bool r8 = true,
        bool mono = true,
        bool aot = true,
        bool marshalMethods = true,
        bool debugLike = false,
        string trimmerRemoveSymbols = "",
        bool ndkCommand = true,
        bool mappingCommand = true,
        bool apiKey = true,
        bool monoStripsAnyway = false,
        bool packagingBypassesSdk = false,
        bool failOnError = false,
        string linesIn = "all",
        string lateProperties = "",
        string ndkOutput = NdkUploaded,
        byte[]? bundleConfig = null,
        string packageFormats = "aab;apk",
        string packageFormat = "",
        string targets = "BeforeBuild;_TestPackage;DatadogUploadMapping;DatadogUploadNdkSymbols;DatadogSymbolReport")
    {
        var root = _workDir.FullName;
        var obj = Directory.CreateDirectory(Path.Combine(root, "obj")).FullName;
        var bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
        Directory.CreateDirectory(Path.Combine(root, "publish"));
        if (r8)
        {
            File.WriteAllText(Path.Combine(bin, "mapping.txt"), "# R8 mapping\n");
        }

        var fixtures = Directory.CreateDirectory(Path.Combine(root, "fixtures")).FullName;
        File.WriteAllBytes(Path.Combine(fixtures, "full.so"), ElfBuilder.WithSymbols());
        File.WriteAllBytes(Path.Combine(fixtures, "stripped.so"), ElfBuilder.Stripped());
        File.WriteAllBytes(Path.Combine(fixtures, "symbols-only.so"), ElfBuilder.SymbolsOnly());
        var bundleConfigFixture = Path.Combine(fixtures, "BundleConfig.pb");
        File.Delete(bundleConfigFixture);
        if (bundleConfig != null)
        {
            File.WriteAllBytes(bundleConfigFixture, bundleConfig);
        }
        var appLibrary = linesIn == "none" ? "symbols-only.so" : "full.so";
        var otherLibrary = linesIn == "all" ? "full.so" : "symbols-only.so";
        // The inputs of trimming and AOT: older than their stamps after a first run, so both are
        // up to date unless something removes a stamp.
        var input = Path.Combine(obj, "input.dll");
        if (!File.Exists(input))
        {
            File.WriteAllText(input, "assembly\n");
            File.SetLastWriteTimeUtc(input, DateTime.UtcNow.AddHours(-1));
        }

        var fakeBin = Directory.CreateDirectory(Path.Combine(root, "fakebin")).FullName;
        var binutils = Directory.CreateDirectory(Path.Combine(root, "binutils")).FullName;
        var ndkArgsFile = Path.Combine(root, "ndk-args.txt");
        File.Delete(ndkArgsFile);
        File.WriteAllText(Path.Combine(root, "ndk-output.txt"), ndkOutput + "\n");
        File.WriteAllText(Path.Combine(root, "mapping-output.txt"), MappingUploaded + "\n");
        const string missing = "  echo 'Unknown Syntax Error: Command not found'; exit 1\n";
        WriteScript(Path.Combine(fakeBin, "datadog-ci"),
            "#!/bin/sh\n" +
            "if [ \"$1\" = version ]; then echo v0.0.0; exit 0; fi\n" +
            "if [ \"$1\" = jvm-mappings ]; then\n" +
            (mappingCommand ? "" : missing) +
            "  if [ \"$3\" = --help ]; then exit 0; fi\n" +
            $"  cat '{root}/mapping-output.txt'; exit 0\n" +
            "fi\n" +
            "if [ \"$1\" = ndk-symbols ]; then\n" +
            (ndkCommand ? "" : missing) +
            "  if [ \"$3\" = --help ]; then exit 0; fi\n" +
            $"  printf '%s\\n' \"$@\" > '{ndkArgsFile}'\n" +
            $"  cat '{root}/ndk-output.txt'; exit 0\n" +
            "fi\n" +
            $"if [ \"$1\" = flutter-symbols ]; then cat '{root}/mapping-output.txt'; exit 0; fi\n" +
            "exit 0\n");
        // llvm-strip --strip-all -o <output> <input>
        WriteScript(Path.Combine(binutils, "llvm-strip"),
            "#!/bin/sh\n" +
            $"printf '%s\\n' \"$4\" >> '{obj}/llvm-strip-calls.txt'\n" +
            $"cp '{fixtures}/stripped.so' \"$3\"\n");

        var project = Path.Combine(root, "app.proj");
        File.WriteAllText(project, $"""
            <Project>
              <PropertyGroup>
                <TargetFramework>net10.0-android</TargetFramework>
                <AndroidApplication>true</AndroidApplication>
                <AssemblyName>App</AssemblyName>
                <ApplicationId>com.example.app</ApplicationId>
                <OutputPath>bin\</OutputPath>
                <PublishDir>publish\</PublishDir>
                <IntermediateOutputPath>obj\</IntermediateOutputPath>
                <ApplicationDisplayVersion>1.0.0</ApplicationDisplayVersion>
                <DatadogUploadSymbols>{uploadSymbols}</DatadogUploadSymbols>
                <DatadogUploadAndroidNativeSymbols>{native}</DatadogUploadAndroidNativeSymbols>
                <DatadogFailOnSymbolUploadError>{failOnError}</DatadogFailOnSymbolUploadError>
                <_IsPublishing>true</_IsPublishing>
                <EmbedAssembliesIntoApk>true</EmbedAssembliesIntoApk>
                <UseMonoRuntime>{mono}</UseMonoRuntime>
                <AotAssemblies>{aot}</AotAssemblies>
                <AndroidIncludeDebugSymbols>{debugLike}</AndroidIncludeDebugSymbols>
                <TrimmerRemoveSymbols>{trimmerRemoveSymbols}</TrimmerRemoveSymbols>
                <AndroidLinkTool>{(r8 ? "r8" : "")}</AndroidLinkTool>
                <AndroidCreateProguardMappingFile>{r8}</AndroidCreateProguardMappingFile>
                <RuntimeIdentifier>android-arm64</RuntimeIdentifier>
                <AndroidBinUtilsDirectory>{binutils}/</AndroidBinUtilsDirectory>
                <_AndroidStampDirectory>obj\stamp\</_AndroidStampDirectory>
                <IntermediateLinkDir>obj\linked\</IntermediateLinkDir>
                <_LinkSemaphore>$(IntermediateLinkDir)Link.semaphore</_LinkSemaphore>
                <_AndroidUseMarshalMethods>{marshalMethods}</_AndroidUseMarshalMethods>
                <AndroidPackageFormats>{packageFormats}</AndroidPackageFormats>
                <AndroidPackageFormat>{packageFormat}</AndroidPackageFormat>
              </PropertyGroup>
              <!-- As Android sets it (Xamarin.Android.Common.targets): it builds an AAB only when
                   this is aab. -->
              <PropertyGroup>
                <AndroidPackageFormat Condition=" $(AndroidPackageFormats.Contains('aab')) And '$(AndroidPackageFormat)' == '' ">aab</AndroidPackageFormat>
                <AndroidPackageFormat Condition=" '$(AndroidPackageFormat)' == '' ">apk</AndroidPackageFormat>
              </PropertyGroup>
              <Import Project="{TargetsFile}" />
              <PropertyGroup>
                <_DdDebugIdManifestGeneratorDll>{GeneratorDll}</_DdDebugIdManifestGeneratorDll>
                {lateProperties}
              </PropertyGroup>

              <Target Name="BeforeBuild" />

              <!-- Trimming: Android sets TrimmerRemoveSymbols=true unless in debug-like mode, and the
                   trimmer defaults it to true. -->
              <Target Name="PrepareForILLink">
                <PropertyGroup>
                  <TrimmerRemoveSymbols Condition="'$(TrimmerRemoveSymbols)' == ''">true</TrimmerRemoveSymbols>
                </PropertyGroup>
              </Target>
              <!-- Like the real trimmer, it writes PDBs only when keeping them, and never removes old ones. -->
              <Target Name="_RunILLink" DependsOnTargets="PrepareForILLink" Inputs="obj\input.dll" Outputs="$(_LinkSemaphore)">
                <MakeDir Directories="$(IntermediateLinkDir)" />
                <WriteLinesToFile File="$(IntermediateLinkDir)App.dll" Lines="assembly" Overwrite="true" />
                <WriteLinesToFile File="$(IntermediateLinkDir)App.pdb" Lines="pdb" Overwrite="true" Condition="'$(TrimmerRemoveSymbols)' != 'true'" />
                <WriteLinesToFile File="obj\illink-runs.txt" Lines="$(TrimmerRemoveSymbols)" />
                <Touch Files="$(_LinkSemaphore)" AlwaysCreate="true" />
              </Target>

              <!-- Mono's AOT compilation, incremental on its stamp like the real one. -->
              <Target Name="_AndroidAotCompilation" Inputs="obj\input.dll" Outputs="$(_AndroidStampDirectory)_AndroidAot.stamp">
                <PropertyGroup>
                  <_TestKeepSymbols Condition="('$(_AndroidAotStripLibraries)' == 'False' OR '$(AndroidIncludeDebugSymbols)' == 'true') AND '{monoStripsAnyway}' != 'True'">true</_TestKeepSymbols>
                  <_TestCompiled Condition="'$(_TestKeepSymbols)' == 'true'">{fixtures}/{appLibrary};{fixtures}/{otherLibrary}</_TestCompiled>
                  <_TestCompiled Condition="'$(_TestKeepSymbols)' != 'true'">{fixtures}/stripped.so;{fixtures}/stripped.so</_TestCompiled>
                </PropertyGroup>
                <MakeDir Directories="obj\aot;$(_AndroidStampDirectory)" />
                <Copy SourceFiles="$(_TestCompiled)" DestinationFiles="obj\aot\App.dll.so;obj\aot\Lib.dll.so" />
                <WriteLinesToFile File="obj\aot-runs.txt" Lines="[$(_AndroidAotStripLibraries)]" />
                <WriteLinesToFile File="$(_AndroidStampDirectory)_AndroidAot.stamp" Lines="obj\aot\App.dll.so;obj\aot\Lib.dll.so" Overwrite="true" />
              </Target>
              <Target Name="_AndroidAot" DependsOnTargets="_RunILLink;_AndroidAotCompilation">
                <ReadLinesFromFile File="$(_AndroidStampDirectory)_AndroidAot.stamp">
                  <Output TaskParameter="Lines" ItemName="_AotCompiledAssemblies" />
                </ReadLinesFromFile>
                <ItemGroup>
                  <ResolvedFileToPublish Include="@(_AotCompiledAssemblies)" Condition=" '$(_AndroidUseMarshalMethods)' != 'True' "
                      ArchiveFileName="libaot-$([System.IO.Path]::GetFileNameWithoutExtension('%(_AotCompiledAssemblies.Identity)')).so" RuntimeIdentifier="$(RuntimeIdentifier)" />
                  <_AotResolvedFileToPublish Include="@(_AotCompiledAssemblies)" Condition=" '$(_AndroidUseMarshalMethods)' == 'True' "
                      ArchiveFileName="libaot-$([System.IO.Path]::GetFileNameWithoutExtension('%(_AotCompiledAssemblies.Identity)')).so" RuntimeIdentifier="$(RuntimeIdentifier)" />
                </ItemGroup>
              </Target>

              <!-- The outer build: the compiled libraries come back, and become the native library list. -->
              <Target Name="_IncludeNativeSystemLibraries" DependsOnTargets="_AndroidAot">
                <ItemGroup>
                  <ResolvedFileToPublish Include="@(_AotResolvedFileToPublish)" />
                  <_ResolvedNativeLibraries Include="@(ResolvedFileToPublish)" Condition=" '%(ResolvedFileToPublish.Extension)' == '.so' " />
                  <FrameworkNativeLibrary Include="@(_ResolvedNativeLibraries)" Condition="'{packagingBypassesSdk}' != 'True'" />
                  <FrameworkNativeLibrary Include="@(_AotCompiledAssemblies)" Condition="'{packagingBypassesSdk}' == 'True'"
                      ArchiveFileName="libaot-$([System.IO.Path]::GetFileNameWithoutExtension('%(_AotCompiledAssemblies.Identity)')).so" RuntimeIdentifier="$(RuntimeIdentifier)" />
                </ItemGroup>
              </Target>

              <!-- Packaging: the listed assets and native libraries go into the APK. -->
              <Target Name="_TestPackage" DependsOnTargets="_IncludeNativeSystemLibraries">
                <RemoveDir Directories="obj\pkg" />
                <MakeDir Directories="obj\pkg\assets;obj\pkg\lib\arm64-v8a" />
                <Copy SourceFiles="@(AndroidAsset)" DestinationFolder="obj\pkg\assets" />
                <Copy SourceFiles="@(FrameworkNativeLibrary)" DestinationFiles="@(FrameworkNativeLibrary->'obj\pkg\lib\arm64-v8a\%(ArchiveFileName)')" />
                <WriteLinesToFile File="obj\pkg\classes.dex" Lines="dex" Overwrite="true" />
                <ZipDirectory SourceDirectory="obj\pkg" DestinationFile="bin\com.example.app-Signed.apk" Overwrite="true" />
                <Copy SourceFiles="bin\com.example.app-Signed.apk" DestinationFolder="publish" />
                <!-- An AAB too, when the test gives a bundle configuration: like bundletool's, with
                     the configuration at its root, and the base module's assets. -->
                <RemoveDir Directories="obj\aab" />
                <MakeDir Directories="obj\aab\base\assets" Condition="Exists('{bundleConfigFixture}')" />
                <Copy SourceFiles="{bundleConfigFixture}" DestinationFolder="obj\aab" Condition="Exists('{bundleConfigFixture}')" />
                <Copy SourceFiles="@(AndroidAsset)" DestinationFolder="obj\aab\base\assets" Condition="Exists('{bundleConfigFixture}')" />
                <ZipDirectory SourceDirectory="obj\aab" DestinationFile="bin\com.example.app-Signed.aab" Overwrite="true" Condition="Exists('{bundleConfigFixture}')" />
                <Copy SourceFiles="bin\com.example.app-Signed.aab" DestinationFolder="publish" Condition="Exists('{bundleConfigFixture}')" />
              </Target>
            </Project>
            """);

        var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        var startInfo = new ProcessStartInfo(dotnet)
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in new[] { "msbuild", project, "-nologo", "-v:n", "-t:" + targets })
        {
            startInfo.ArgumentList.Add(arg);
        }
        foreach (var name in startInfo.Environment.Keys.Where(k => k.StartsWith("DD_", StringComparison.Ordinal) || k.StartsWith("DATADOG_", StringComparison.Ordinal)).ToList())
        {
            startInfo.Environment.Remove(name);
        }
        // Only the fake datadog-ci can be found; dotnet too, for the SDK's tool.
        var dotnetDirectory = Path.GetDirectoryName(Path.GetFullPath(dotnet)) ?? "";
        startInfo.Environment["PATH"] = string.Join(Path.PathSeparator, fakeBin, dotnetDirectory, "/usr/bin", "/bin");
        if (apiKey)
        {
            startInfo.Environment["DATADOG_API_KEY"] = "fake-key-for-tests";
        }

        using var process = Process.Start(startInfo)!;
        var stdOut = process.StandardOutput.ReadToEndAsync();
        var stdErr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(BuildTimeout))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"msbuild did not finish within {BuildTimeout}");
        }
        process.WaitForExit();
        return new Result(process.ExitCode, stdOut.Result + stdErr.Result, File.Exists(ndkArgsFile) ? File.ReadAllLines(ndkArgsFile) : null, root);
    }

    private static void WriteScript(string path, string contents)
    {
        File.WriteAllText(path, contents);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [UnixTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void UploadsTheFullLibrariesKeyedByTheBuildIdAndShipsSlimOnes(bool marshalMethods)
    {
        var result = Publish(marshalMethods: marshalMethods);

        Assert.Equal(0, result.ExitCode);
        // Mono was asked to keep names, and the trimmer to keep the PDBs.
        Assert.Equal(["[False]"], result.AotStripSettings);
        Assert.Equal(["false"], result.TrimmerRemoveSymbolsValues);
        // The app ships stripped copies; Mono's output is left as it was.
        Assert.Equal(Outcome.NoSymbolTable, result.Packaged("App"));
        Assert.Equal(Outcome.NoSymbolTable, result.Packaged("Lib"));
        Assert.Equal(Outcome.HasSymbols, NativeSymbolsChecker.Check(result.MonoOutput("App")));
        // The full libraries are uploaded under their APK names, keyed by the shipped build ID.
        Assert.Equal(Outcome.HasSymbols, NativeSymbolsChecker.Check(result.StagedLibrary("App")));
        Assert.Equal(Outcome.HasSymbols, NativeSymbolsChecker.Check(result.StagedLibrary("Lib")));
        Assert.Equal(new[]
        {
            "ndk-symbols", "upload", "obj/dd_ndk_upload/",
            "--build-id", result.BuildId!,
        }, result.NdkArgs);
        Assert.Contains("the mapping file and the native symbols will be uploaded keyed by it.", result.Output);
        Assert.Contains("Android native symbols: uploaded (2 of 2 libraries), keyed by build ID", result.Output);
        Assert.Contains("Android mapping: uploaded, keyed by build ID", result.Output);
        Assert.DoesNotContain("warning", result.Output);
    }

    [UnixFact]
    public void LeavesTheBuildAsItIsWithTheSettingOff()
    {
        var result = Publish(native: false);

        Assert.Equal(["[]"], result.AotStripSettings);
        Assert.Equal(["true"], result.TrimmerRemoveSymbolsValues);
        Assert.Empty(result.StripCalls);
        Assert.Null(result.NdkArgs);
        Assert.Equal(Outcome.NoSymbolTable, result.Packaged("App"));
        Assert.DoesNotContain("Android native symbols", result.Output);
        Assert.False(Directory.Exists(Path.Combine(result.Root, "obj", "dd_ndk_upload")));
    }

    [UnixFact]
    public void ShipsABuildIdForTheNativeSymbolsAloneWithoutR8()
    {
        var result = Publish(r8: false);

        Assert.NotNull(result.BuildId);
        Assert.Contains("the native symbols will be uploaded keyed by it.", result.Output);
        Assert.Contains(result.BuildId!, result.NdkArgs!);
        Assert.Contains("Android mapping: not run", result.Output);
        Assert.DoesNotContain("FAILED", result.Output);
    }

    [UnixFact]
    public void SkipsTheNativeSymbolsWithADatadogCiThatLacksTheCommand()
    {
        var result = Publish(ndkCommand: false);

        Assert.Null(result.NdkArgs);
        Assert.Contains("warning : Datadog: no Android native symbols uploaded: the installed datadog-ci has no ndk-symbols command; upgrade it.", result.Output);
        // The mapping is still keyed by the build ID, and the app still ships slim libraries.
        Assert.NotNull(result.BuildId);
        Assert.Contains("Android mapping: uploaded, keyed by build ID", result.Output);
        Assert.Equal(Outcome.NoSymbolTable, result.Packaged("App"));
    }

    [UnixFact]
    public void ShipsNoBuildIdForTheNativeSymbolsAloneWithADatadogCiThatLacksTheCommand()
    {
        var result = Publish(r8: false, ndkCommand: false);

        Assert.Null(result.BuildId);
        Assert.Null(result.NdkArgs);
        Assert.Contains("not shipped (the installed datadog-ci has no ndk-symbols command; upgrade it)", result.Output);
    }

    [UnixFact]
    public void ShipsNoBuildIdKeyedOnlyByNativeSymbolsWithoutTheMappingCommand()
    {
        // With a mapping, the ID needs jvm-mappings: the mapping must be found by it.
        var result = Publish(mappingCommand: false);

        Assert.Null(result.BuildId);
        Assert.Null(result.NdkArgs);
        Assert.Contains("Android native symbols: skipped (no build ID shipped: the installed datadog-ci has no jvm-mappings command; upgrade it)", result.Output);
        Assert.Contains("warning : Datadog: no Android native symbols uploaded: no build ID shipped: the installed datadog-ci has no jvm-mappings command; upgrade it.", result.Output);
        Assert.Equal(Outcome.NoSymbolTable, result.Packaged("App"));
    }

    [UnixFact]
    public void StillShipsStrippedLibrariesWhenSymbolUploadsAreTurnedOffLater()
    {
        // Mono was told to keep symbols when the project was read; a later override of
        // DatadogUploadSymbols must not leave the full libraries in the app.
        var result = Publish(lateProperties: "<DatadogUploadSymbols>false</DatadogUploadSymbols>");

        Assert.Equal(["[False]"], result.AotStripSettings);
        Assert.Equal(Outcome.NoSymbolTable, result.Packaged("App"));
        Assert.Equal(Outcome.NoSymbolTable, result.Packaged("Lib"));
        Assert.Null(result.NdkArgs);
        Assert.Contains("warning : Datadog: no Android native symbols uploaded: DatadogUploadAndroidNativeSymbols needs DatadogUploadSymbols=true.", result.Output);

        // Mono's output is unstripped all the same: the next build with the setting off from the
        // start resets, so the app doesn't ship it.
        var off = Publish(native: false);
        Assert.Equal(["[False]", "[]"], off.AotStripSettings);
        Assert.Equal(Outcome.NoSymbolTable, off.Packaged("App"));
    }

    [UnixTheory]
    [InlineData("<DatadogUploadAndroidNativeSymbols>true</DatadogUploadAndroidNativeSymbols>", false, true)]
    [InlineData("<DatadogUploadSymbols>true</DatadogUploadSymbols>", true, false)]
    public void WarnsWhenTheSettingsAreSetTooLateForMono(string lateProperties, bool native, bool uploadSymbols)
    {
        var result = Publish(native: native, uploadSymbols: uploadSymbols, lateProperties: lateProperties);

        Assert.Equal(["[]"], result.AotStripSettings);
        Assert.Null(result.NdkArgs);
        Assert.Contains("warning : Datadog: no Android native symbols uploaded: DatadogUploadAndroidNativeSymbols and DatadogUploadSymbols were set too late for Mono to keep the symbols", result.Output);
        Assert.Contains("Android native symbols: skipped (DatadogUploadAndroidNativeSymbols and DatadogUploadSymbols were set too late", result.Output);
        Assert.DoesNotContain("FAILED", result.Output);
        Assert.Equal(Outcome.NoSymbolTable, result.Packaged("App"));
    }

    [UnixTheory]
    [InlineData("<DatadogUploadAndroidNativeSymbols>true</DatadogUploadAndroidNativeSymbols>", false, true)]
    [InlineData("<DatadogUploadSymbols>true</DatadogUploadSymbols>", true, false)]
    public void UploadsOnceTheSettingsAreMovedWhereMonoSeesThem(string lateProperties, bool native, bool uploadSymbols)
    {
        // Set too late first (Mono strips), then moved to the project or the command line, as the
        // warning says: Mono has to compile again, or there would be no symbols to upload.
        Publish(native: native, uploadSymbols: uploadSymbols, lateProperties: lateProperties);
        var moved = Publish();
        Assert.Equal(["[]", "[False]"], moved.AotStripSettings);
        Assert.NotNull(moved.NdkArgs);
        Assert.Equal(Outcome.HasSymbols, NativeSymbolsChecker.Check(moved.StagedLibrary("App")));
    }

    [UnixFact]
    public void NeverLeavesAnEarlierBuildsLibrariesStaged()
    {
        Assert.NotNull(Publish().NdkArgs);

        var result = Publish(packagingBypassesSdk: true);

        Assert.Null(result.NdkArgs);
        Assert.False(Directory.Exists(Path.Combine(result.Root, "obj", "dd_ndk_upload")));
    }

    [UnixFact]
    public void ReportsASkippedUploadAsSkippedEvenWhenACheckFailed()
    {
        var result = Publish(apiKey: false, packagingBypassesSdk: true, failOnError: true);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Android native symbols: skipped (no build ID shipped: DATADOG_API_KEY is not set)", result.Output);
        Assert.DoesNotContain("FAILED", result.Output);
        // The app still gets stripped libraries.
        Assert.Equal(Outcome.NoSymbolTable, result.Packaged("App"));
    }

    [UnixFact]
    public void SwitchesBetweenDebugLikeAndNormalBuilds()
    {
        Assert.Equal(Outcome.NoSymbolTable, Publish().Packaged("App"));

        var debugLike = Publish(debugLike: true, trimmerRemoveSymbols: "false");
        Assert.Equal(Outcome.HasSymbols, debugLike.Packaged("App"));
        Assert.NotNull(debugLike.NdkArgs);

        var normal = Publish();
        Assert.Equal(Outcome.NoSymbolTable, normal.Packaged("App"));
        Assert.Equal(Outcome.HasSymbols, NativeSymbolsChecker.Check(normal.StagedLibrary("App")));
    }

    [UnixTheory]
    [InlineData("notMono", "the app doesn't use the Mono runtime")]
    [InlineData("notAot", "the app's C# code isn't AOT-compiled")]
    public void WarnsWhenTheSettingCantApply(string scenario, string reason)
    {
        var result = Publish(mono: scenario != "notMono", aot: scenario != "notAot");

        Assert.Null(result.NdkArgs);
        Assert.Empty(result.StripCalls);
        Assert.Contains($"warning : Datadog: no Android native symbols uploaded: {reason}.", result.Output);
    }

    [UnixFact]
    public void WarnsWhenSymbolUploadsAreOff()
    {
        var result = Publish(uploadSymbols: false);

        Assert.Equal(["[]"], result.AotStripSettings);
        Assert.Null(result.NdkArgs);
        Assert.Contains("warning : Datadog: no Android native symbols uploaded: DatadogUploadAndroidNativeSymbols needs DatadogUploadSymbols=true.", result.Output);
    }

    [UnixFact]
    public void UploadsLibrariesWithoutLineInformationToo()
    {
        // The runtime's own assemblies come without PDBs: their libraries keep names only.
        var result = Publish(linesIn: "App");

        Assert.Equal(Outcome.NoDebugInfo, NativeSymbolsChecker.Check(result.StagedLibrary("Lib")));
        Assert.NotNull(result.NdkArgs);
        Assert.Contains("2 with a symbol table, 1 with line information", result.Output);
        Assert.Contains("Android native symbols: uploaded (2 of 2 libraries)", result.Output);
        Assert.DoesNotContain("warning", result.Output);
    }

    [UnixFact]
    public void WarnsWhenNoLibraryHasLineInformation()
    {
        var result = Publish(linesIn: "none");

        Assert.NotNull(result.NdkArgs);
        Assert.Contains("Android native symbols: uploaded (2 of 2 libraries)", result.Output);
        Assert.Contains("warning : Datadog: the app's compiled C# libraries have no line information", result.Output);
        Assert.Contains("DebugType portable", result.Output);
        Assert.DoesNotContain("symbol uploads FAILED", result.Output);
    }

    [UnixFact]
    public void ReportsLibrariesWithoutSymbolsAndUploadsNone()
    {
        var result = Publish(monoStripsAnyway: true);

        Assert.Null(result.NdkArgs);
        Assert.Contains("has no symbol table", result.Output);
        Assert.Contains("Android native symbols: FAILED (the compiled C# libraries have no symbols", result.Output);
        Assert.Contains("warning : Datadog: one or more symbol uploads FAILED", result.Output);
        // The rest goes on as without the setting.
        Assert.Contains("Android mapping: uploaded, keyed by build ID", result.Output);
        Assert.Equal(0, result.ExitCode);
    }

    [UnixFact]
    public void FailsTheBuildOnLibrariesWithoutSymbolsWithFailOnSymbolUploadError()
    {
        var result = Publish(monoStripsAnyway: true, failOnError: true);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("error : Datadog: one or more symbol uploads FAILED", result.Output);
    }

    [UnixFact]
    public void SlimsWhatThePackagingGetsWhenTheLibrariesWereNotPrepared()
    {
        var result = Publish(packagingBypassesSdk: true);

        // Mono kept the symbols, but the packaging got its output, not our copies: those are
        // stripped now, so the app keeps its size; nothing is uploaded.
        Assert.Equal(Outcome.NoSymbolTable, result.Packaged("App"));
        Assert.Equal(Outcome.NoSymbolTable, result.Packaged("Lib"));
        Assert.Equal(Outcome.HasSymbols, NativeSymbolsChecker.Check(result.MonoOutput("App")));
        Assert.Null(result.NdkArgs);
        Assert.Contains("Android native symbols: FAILED (2 of the app's 2 compiled C# libraries were not prepared for upload", result.Output);
        Assert.Contains("warning : Datadog: one or more symbol uploads FAILED", result.Output);
    }

    [UnixTheory]
    [InlineData(true, false, "the compiled C# libraries have no symbols")]
    [InlineData(false, true, "2 of the app's 2 compiled C# libraries were not prepared for upload")]
    public void SuggestsDebugLikeModeWhenTheAndroidBuildChanged(bool monoStripsAnyway, bool packagingBypassesSdk, string problem)
    {
        var result = Publish(monoStripsAnyway: monoStripsAnyway, packagingBypassesSdk: packagingBypassesSdk);

        Assert.Contains($"warning : Datadog: the SDK can't keep the symbols of the app's compiled C# libraries with this Android build ({problem}", result.Output);
        Assert.Contains("-p:AndroidIncludeDebugSymbols=true -p:TrimmerRemoveSymbols=false on the command line", result.Output);
        // Still a warning, not an error.
        Assert.Equal(0, result.ExitCode);
    }

    [UnixTheory]
    // The library check itself failed: the Android build is fine.
    [InlineData("check failed", "Android native symbols: FAILED (checking the compiled C# libraries for symbols failed")]
    // An upload that failed: the Android build is fine.
    [InlineData("upload failed", "Android native symbols: FAILED (some library uploads failed")]
    // The setting can't apply: debug-like mode wouldn't change that.
    [InlineData("not Mono", "no Android native symbols uploaded")]
    // Already in debug-like mode.
    [InlineData("debug-like", "Android native symbols: FAILED (the compiled C# libraries have no symbols")]
    public void SuggestsDebugLikeModeOnlyWhenItWouldHelp(string scenario, string outcome)
    {
        var result = scenario switch
        {
            "check failed" => Publish(lateProperties: "<_DdDebugIdManifestGeneratorDll>$(MSBuildProjectDirectory)/missing-tool.dll</_DdDebugIdManifestGeneratorDll>"),
            "upload failed" => Publish(ndkOutput: "Native libraries: 1 uploaded, 0 skipped, 1 failed.\n❌ Some symbol files may not been uploaded correctly."),
            "not Mono" => Publish(mono: false),
            "debug-like" => Publish(debugLike: true, monoStripsAnyway: true),
            _ => throw new ArgumentException(scenario),
        };

        Assert.Contains(outcome, result.Output);
        Assert.DoesNotContain("the SDK can't keep the symbols", result.Output);
    }

    [UnixFact]
    public void UploadsTheLibrariesAsTheyAreInDebugLikeMode()
    {
        var result = Publish(debugLike: true, trimmerRemoveSymbols: "false");

        Assert.Empty(result.StripCalls);
        Assert.Equal(["false"], result.TrimmerRemoveSymbolsValues);
        // The APK is left as the customer built it.
        Assert.Equal(Outcome.HasSymbols, result.Packaged("App"));
        Assert.Contains(result.BuildId!, result.NdkArgs!);
        Assert.Contains("Android native symbols: uploaded (2 of 2 libraries)", result.Output);
        Assert.DoesNotContain("no line information", result.Output);
    }

    [UnixFact]
    public void WarnsAboutMissingLinesInDebugLikeModeWithoutTrimmerRemoveSymbols()
    {
        var result = Publish(debugLike: true);

        Assert.Equal(["true"], result.TrimmerRemoveSymbolsValues);
        Assert.NotNull(result.NdkArgs);
        Assert.Contains("warning : Datadog: the app's compiled C# libraries have no line information, because the trimmer removed the PDBs", result.Output);
        Assert.Contains("-p:TrimmerRemoveSymbols=false", result.Output);
    }

    [UnixFact]
    public void RunsTrimmingAndAotAgainOnlyWhenTheSettingChanges()
    {
        Publish(native: false);
        var on = Publish();
        Assert.Equal(["[]", "[False]"], on.AotStripSettings);
        Assert.Equal(["true", "false"], on.TrimmerRemoveSymbolsValues);
        Assert.Equal(Outcome.HasSymbols, NativeSymbolsChecker.Check(on.StagedLibrary("App")));

        var unchanged = Publish();
        Assert.Equal(2, unchanged.AotStripSettings.Length);
        Assert.Equal(2, unchanged.TrimmerRemoveSymbolsValues.Length);
        Assert.NotNull(unchanged.NdkArgs);

        Assert.True(File.Exists(Path.Combine(on.Root, "obj", "linked", "App.pdb")));

        // Back off: Mono strips again, so the app doesn't ship the full libraries, and the PDBs
        // the trimmer kept are gone (Android's marshal methods rewriter fails on stale ones).
        var off = Publish(native: false);
        Assert.Equal(["[]", "[False]", "[]"], off.AotStripSettings);
        Assert.False(File.Exists(Path.Combine(off.Root, "obj", "linked", "App.pdb")));
        Assert.Equal(Outcome.NoSymbolTable, NativeSymbolsChecker.Check(off.MonoOutput("App")));
        Assert.Equal(Outcome.NoSymbolTable, off.Packaged("App"));
    }

    [UnixFact]
    public void StripsOnlyLibrariesMonoCompiledAgain()
    {
        Assert.Equal(2, Publish().StripCalls.Length);

        var unchanged = Publish();

        Assert.Equal(2, unchanged.StripCalls.Length);
        Assert.Equal(Outcome.NoSymbolTable, unchanged.Packaged("App"));
    }

    [UnixTheory]
    [InlineData("Native libraries: 1 uploaded, 1 skipped, 0 failed.\n⚠️  Some symbol files have been skipped.", "datadog-ci skipped some libraries")]
    [InlineData("Native libraries: 1 uploaded, 0 skipped, 1 failed.\n❌ Some symbol files may not been uploaded correctly.", "some library uploads failed")]
    [InlineData("✅ Uploaded symbol 1 file in 0.5 seconds.", "datadog-ci uploaded 1 of 2 staged libraries")]
    [InlineData("⚠️ No actions were taken. Did you specify the correct path?", "datadog-ci found none of the 2 staged libraries")]
    public void ReportsUploadsThatDidNotHappen(string ndkOutput, string problem)
    {
        var result = Publish(ndkOutput: ndkOutput);

        Assert.Contains($"Android native symbols: FAILED ({problem}", result.Output);
        Assert.Contains("warning : Datadog: one or more symbol uploads FAILED", result.Output);
    }

    [UnixFact]
    public void ReportsAnUnrecognizedUploadSummaryAsUnverified()
    {
        var result = Publish(ndkOutput: "Some future summary wording.");

        Assert.Contains("Android native symbols: upload not verified", result.Output);
        Assert.Contains("could not confirm these symbol uploads: Android native symbols", result.Output);
        Assert.DoesNotContain("symbol uploads FAILED", result.Output);
    }

    [UnixFact]
    public void SkipsTheNativeSymbolsWhenNoBuildDecidedTheBuildId()
    {
        Assert.NotNull(Publish().NdkArgs);

        // The upload called without a build, as `dotnet msbuild -t:DatadogUploadNdkSymbols` does:
        // no build ID was decided, so there's nothing to key the libraries by.
        var result = Publish(targets: "DatadogUploadNdkSymbols;DatadogSymbolReport");

        Assert.Null(result.NdkArgs);
        Assert.Contains("Android native symbols: skipped (this build didn't decide the app's build ID (no build ran))", result.Output);
        // What the last publish staged stays, for the manual upload SYMBOLS.md describes.
        Assert.Equal(Outcome.HasSymbols, NativeSymbolsChecker.Check(result.StagedLibrary("App")));
        Assert.True(File.Exists(Path.Combine(result.Root, "obj", "dd_ndk_upload.files")));
    }

    /// <summary>
    /// Makes a file impossible to delete, as a file in use on Windows is, with macOS's immutable
    /// flag (MSBuild's RemoveDir would undo a read-only permission). Returns false on other
    /// systems, where setting such a flag needs root: the test then has nothing to check. On
    /// macOS (where CI runs these tests), a flag that can't be set fails the test.
    /// </summary>
    private static bool MakeUndeletable(string file)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return false;
        }
        Assert.True(Chflags("uchg", file), $"chflags uchg {file} failed");
        return true;
    }

    private static void MakeDeletable(string file)
    {
        if (OperatingSystem.IsMacOS())
        {
            Chflags("nouchg", file);
        }
    }

    private static bool Chflags(string flags, string file)
    {
        using var process = Process.Start(new ProcessStartInfo("chflags") { ArgumentList = { flags, file } })!;
        process.WaitForExit();
        return process.ExitCode == 0;
    }

    [UnixTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReportsAListOfLibrariesThatCantBeWrittenAsAFailedUpload(bool failOnError)
    {
        // A folder where the list goes: writing it fails, as with a file in use.
        Directory.CreateDirectory(Path.Combine(_workDir.FullName, "obj", "dd_ndk_upload.files"));

        var result = Publish(failOnError: failOnError);

        // Not the publish failing on its own: the symbol report applies the configured policy.
        Assert.Equal(failOnError, result.ExitCode != 0);
        Assert.Null(result.NdkArgs);
        Assert.Contains("Android native symbols: FAILED (writing the list of libraries to check", result.Output);
        Assert.Contains((failOnError ? "error" : "warning") + " : Datadog: one or more symbol uploads FAILED", result.Output);
    }

    [UnixFact]
    public void UploadsNothingWhenAnEarlierPublishsStagingCantBeRemoved()
    {
        Assert.NotNull(Publish().NdkArgs);
        // A library only the earlier publish staged (an ABI or an assembly this build doesn't
        // have): this build's staging wouldn't overwrite it.
        var stale = Path.Combine(_workDir.FullName, "obj", "dd_ndk_upload", "x86_64", "libaot-Old.dll.so");
        Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
        File.WriteAllBytes(stale, ElfBuilder.WithSymbols());
        if (!MakeUndeletable(stale))
        {
            return;
        }
        try
        {
            var result = Publish();

            // datadog-ci uploads the whole folder: the earlier library would go up under this
            // build's ID.
            Assert.Equal(0, result.ExitCode);
            Assert.Null(result.NdkArgs);
            Assert.Contains("Android native symbols: FAILED (the staging folder of an earlier publish", result.Output);
        }
        finally
        {
            MakeDeletable(stale);
        }
    }

    [UnixFact]
    public void AsksToDeleteObjWhenTheTrimmersFolderCantBeRemoved()
    {
        // A PDB the trimmer kept, in use: the trimmer's folder survives the reset.
        Publish();
        var pdb = Path.Combine(_workDir.FullName, "obj", "linked", "App.pdb");
        if (!MakeUndeletable(pdb))
        {
            return;
        }
        Result off;
        try
        {
            off = Publish(native: false);
        }
        finally
        {
            MakeDeletable(pdb);
        }

        // The build goes on and Mono strips again, but the PDB left in the folder would break
        // Android's marshal methods rewriter (XARMM7009): the build asks for obj to be deleted.
        Assert.Equal(0, off.ExitCode);
        Assert.Contains("warning : Datadog: couldn't fully reset the trimmer's and Mono's output", off.Output);
        Assert.Contains("Delete the obj folder and build again", off.Output);
        Assert.Equal(Outcome.NoSymbolTable, off.Packaged("App"));

        // No automatic retry: in a build for several ABIs, resetting one ABI alone would break
        // .NET Android's incremental build. The state is recorded, as in every other ABI.
        var again = Publish(native: false);
        Assert.Equal(["[False]", "[]"], again.AotStripSettings);
        Assert.DoesNotContain("couldn't fully reset the trimmer's and Mono's output", again.Output);
    }

    [UnixFact]
    public void UploadsAgainWhenTurningTheSettingBackOnAfterAFailedReset()
    {
        Publish();
        var pdb = Path.Combine(_workDir.FullName, "obj", "linked", "App.pdb");
        if (!MakeUndeletable(pdb))
        {
            return;
        }
        try
        {
            Publish(native: false);
        }
        finally
        {
            MakeDeletable(pdb);
        }

        // Mono stripped in the build whose reset failed: the next build with the setting on has
        // to make it run again, or there would be no symbols to upload.
        var on = Publish();
        Assert.Equal(["[False]", "[]", "[False]"], on.AotStripSettings);
        Assert.NotNull(on.NdkArgs);
        Assert.Equal(Outcome.HasSymbols, NativeSymbolsChecker.Check(on.StagedLibrary("App")));
    }

    [UnixFact]
    public void AsksToDeleteObjWhenMonosStampCantBeRemovedTurningTheSettingOn()
    {
        Publish(native: false);
        var stamp = Path.Combine(_workDir.FullName, "obj", "stamp", "_AndroidAot.stamp");
        if (!MakeUndeletable(stamp))
        {
            return;
        }
        Result on;
        try
        {
            on = Publish();
        }
        finally
        {
            MakeDeletable(stamp);
        }

        // Mono didn't run again, so its libraries are the earlier build's stripped ones: nothing
        // to upload, reported, and the app still gets stripped copies. The build asks for obj to
        // be deleted.
        Assert.Equal(0, on.ExitCode);
        Assert.Contains("warning : Datadog: couldn't fully reset the trimmer's and Mono's output", on.Output);
        Assert.Contains("Delete the obj folder and build again", on.Output);
        Assert.Null(on.NdkArgs);
        Assert.Contains("Android native symbols: FAILED (the compiled C# libraries have no symbols", on.Output);
        Assert.Equal(Outcome.NoSymbolTable, on.Packaged("App"));
    }

    [UnixFact]
    public void TurnsTheSettingOnDespiteALeftoverTrimmerFolder()
    {
        // A file in the trimmer's folder that the trimmer doesn't write again: the folder
        // survives, but the trimmer's stamp in it goes, so the trimmer and Mono run again.
        Publish(native: false);
        var stale = Path.Combine(_workDir.FullName, "obj", "linked", "Old.dll");
        File.WriteAllText(stale, "assembly");
        if (!MakeUndeletable(stale))
        {
            return;
        }
        Result on;
        try
        {
            on = Publish();
        }
        finally
        {
            MakeDeletable(stale);
        }

        // The folder only matters when turning the setting off (the PDBs the trimmer kept).
        Assert.DoesNotContain("couldn't fully reset the trimmer's and Mono's output", on.Output);
        Assert.Equal(["[]", "[False]"], on.AotStripSettings);
        Assert.NotNull(on.NdkArgs);

        // Mono made unstripped libraries: the next build with the setting off resets, so the
        // app doesn't ship them.
        var off = Publish(native: false);
        Assert.Equal(["[]", "[False]", "[]"], off.AotStripSettings);
        Assert.Equal(Outcome.NoSymbolTable, off.Packaged("App"));
    }

    [UnixFact]
    public void AsksToDeleteObjWhenAnOldPdbSurvivesTurningTheSettingOn()
    {
        // A PDB an earlier build kept, for an assembly now built without one: the trimmer won't
        // write it again, and Android's marshal methods rewriter fails on a stale PDB.
        Publish(native: false);
        var pdb = Path.Combine(_workDir.FullName, "obj", "linked", "Old.pdb");
        File.WriteAllText(pdb, "pdb");
        if (!MakeUndeletable(pdb))
        {
            return;
        }
        Result on;
        try
        {
            on = Publish();
        }
        finally
        {
            MakeDeletable(pdb);
        }

        Assert.Contains("warning : Datadog: couldn't fully reset the trimmer's and Mono's output", on.Output);
        Assert.Contains("Delete the obj folder and build again", on.Output);
    }

    [UnixFact]
    public void ResetsAnAbiWithoutAotTooWhenTheSettingChanges()
    {
        // An ABI the app doesn't AOT-compile (AOT off for the emulator's, say) re-trims with the
        // others: .NET Android needs the trimmed assemblies of all ABIs to match.
        Publish(aot: false);
        var off = Publish(native: false, aot: false);
        Assert.Equal(2, off.TrimmerRemoveSymbolsValues.Length);
        var unchanged = Publish(native: false, aot: false);
        Assert.Equal(2, unchanged.TrimmerRemoveSymbolsValues.Length);
    }

    [UnixFact]
    public void StopsTheBuildWhenTurningTheSettingOffLeavesMonosStamp()
    {
        Publish();
        var stamp = Path.Combine(_workDir.FullName, "obj", "stamp", "_AndroidAot.stamp");
        if (!MakeUndeletable(stamp))
        {
            return;
        }
        Result off;
        try
        {
            off = Publish(native: false);
        }
        finally
        {
            MakeDeletable(stamp);
        }

        // Mono could reuse its unstripped libraries in this very build: it stops before packaging.
        Assert.NotEqual(0, off.ExitCode);
        Assert.Contains("error : Datadog: couldn't delete", off.Output);
        Assert.Equal(["[False]"], off.AotStripSettings);

        // The next build resets again, and the app gets stripped libraries.
        var again = Publish(native: false);
        Assert.Equal(0, again.ExitCode);
        Assert.Equal(["[False]", "[]"], again.AotStripSettings);
        Assert.Equal(Outcome.NoSymbolTable, again.Packaged("App"));
    }

    [UnixFact]
    public void DoesNotStopADebugLikeBuildThatLeavesMonosStamp()
    {
        Publish();
        var stamp = Path.Combine(_workDir.FullName, "obj", "stamp", "_AndroidAot.stamp");
        if (!MakeUndeletable(stamp))
        {
            return;
        }
        Result debugLike;
        try
        {
            // The setting turned off, in debug-like mode.
            debugLike = Publish(native: false, debugLike: true);
        }
        finally
        {
            MakeDeletable(stamp);
        }

        // In debug-like mode the libraries keep their symbols anyway: the build only warns.
        Assert.Equal(0, debugLike.ExitCode);
        Assert.DoesNotContain("couldn't delete", debugLike.Output);
        Assert.Contains("warning : Datadog: couldn't fully reset the trimmer's and Mono's output", debugLike.Output);
    }

    [UnixFact]
    public void StopsTheBuildWhenTurningTheSettingOnCantBeRecorded()
    {
        Publish(native: false);
        var state = Path.Combine(_workDir.FullName, "obj", "dd_native_symbols.state");
        if (!MakeUndeletable(state))
        {
            return;
        }
        try
        {
            var on = Publish();

            // Mono would make unstripped libraries that the next build with the setting off
            // would reuse: the build stops before Mono runs.
            Assert.NotEqual(0, on.ExitCode);
            Assert.Contains("error : Datadog: couldn't record in", on.Output);
            Assert.Equal(["[]"], on.AotStripSettings);
            Assert.Null(on.NdkArgs);
        }
        finally
        {
            MakeDeletable(state);
        }
    }

    [UnixFact]
    public void ResetsAgainWhenTurningTheSettingOffCantBeRecorded()
    {
        Publish();
        var state = Path.Combine(_workDir.FullName, "obj", "dd_native_symbols.state");
        if (!MakeUndeletable(state))
        {
            return;
        }
        Result off;
        try
        {
            off = Publish(native: false);
        }
        finally
        {
            MakeDeletable(state);
        }

        // No reason to stop: this app is stripped. But the state still says "slim", so in a build
        // for several ABIs they'd no longer agree: the build asks for obj to be deleted first.
        Assert.Equal(0, off.ExitCode);
        Assert.Equal(Outcome.NoSymbolTable, off.Packaged("App"));
        Assert.Contains("warning : Datadog: couldn't record in", off.Output);
        Assert.Contains("delete the obj folder before building again", off.Output);
        Assert.Equal("slim", File.ReadAllText(state).Trim());
        var again = Publish(native: false);
        Assert.Equal(["[False]", "[]", "[]"], again.AotStripSettings);
        Assert.Equal("default", File.ReadAllText(state).Trim());
        Assert.DoesNotContain("couldn't record in", again.Output);
    }

    [UnixFact]
    public void SkipsTheNativeSymbolsWithoutAnApiKey()
    {
        var result = Publish(apiKey: false);

        Assert.Null(result.NdkArgs);
        Assert.Null(result.BuildId);
        // Like the other uploads without a key: no warning of its own.
        Assert.DoesNotContain("no Android native symbols uploaded", result.Output);
        Assert.Equal(Outcome.NoSymbolTable, result.Packaged("App"));
    }

    // Google Play builds the APKs it installs from the AAB, by default with the native libraries
    // left uncompressed: Android loads them from inside the APK, and crash frames name the APK.
    private const string AabWarningStart = "warning : Datadog: native crashes in C# code won't show C# methods and lines in apps installed from Google Play: the APKs Play builds from ";
    private const string AabWarningEnd = "com.example.app-Signed.aab leave the native libraries uncompressed (on Android 6 and later), and Android loads them from inside the APK. Turn off uncompressNativeLibraries (\"enabled\": false) in the app's bundle configuration (AndroidBundleConfigurationFile, see SYMBOLS.md); if you ship this AAB, publish again and upload the new AAB instead. This warning doesn't stop the native symbols upload (APKs from dotnet publish aren't affected).";
    private const string AabUnreadableWarning = "warning : Datadog: couldn't check whether the APKs Google Play builds from ";

    private static byte[] BundleConfigNamed(string name) => name switch
    {
        "dotnet default" => BundleConfigCheckerTests.DotnetDefault,
        "dotnet compressed" => BundleConfigCheckerTests.DotnetWithLibrariesCompressed,
        "enabled" => BundleConfigCheckerTests.Optimizations(BundleConfigCheckerTests.UncompressNativeLibraries(BundleConfigCheckerTests.Enabled(1))),
        _ => throw new ArgumentException(name),
    };

    [UnixTheory]
    [InlineData("dotnet default", "aab;apk", "")]
    [InlineData("dotnet default", "aab", "")]
    [InlineData("dotnet default", "apk", "aab")]
    [InlineData("enabled", "aab;apk", "")]
    public void WarnsBeforeUploadingWhenThePublishedAabLeavesTheLibrariesUncompressed(string bundleConfig, string packageFormats, string packageFormat)
    {
        var result = Publish(bundleConfig: BundleConfigNamed(bundleConfig), packageFormats: packageFormats, packageFormat: packageFormat);

        Assert.Equal(0, result.ExitCode);
        // One warning, the SDK's: the check's exit code isn't a failure.
        Assert.DoesNotContain("MSB3073", result.Output);
        Assert.Contains(AabWarningStart, result.Output);
        Assert.Contains(AabWarningEnd, result.Output);
        // Before the upload, which goes on.
        Assert.True(result.Output.IndexOf(AabWarningStart, StringComparison.Ordinal) < result.Output.IndexOf("Datadog: Uploading 2 Android native libraries", StringComparison.Ordinal));
        Assert.Equal(new[]
        {
            "ndk-symbols", "upload", "obj/dd_ndk_upload/",
            "--build-id", result.BuildId!,
        }, result.NdkArgs);
        Assert.Contains("Android native symbols: uploaded (2 of 2 libraries), keyed by build ID", result.Output);
        Assert.Contains("Android mapping: uploaded, keyed by build ID", result.Output);
        Assert.DoesNotContain(AabUnreadableWarning, result.Output);
        Assert.DoesNotContain("FAILED", result.Output);
    }

    [UnixFact]
    public void DoesNotWarnWhenThePublishedAabStoresTheLibrariesCompressed()
    {
        var result = Publish(bundleConfig: BundleConfigNamed("dotnet compressed"));

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("com.example.app-Signed.aab has uncompressNativeLibraries turned off", result.Output);
        Assert.Contains("Android native symbols: uploaded (2 of 2 libraries), keyed by build ID", result.Output);
        Assert.DoesNotContain("warning", result.Output);
    }

    [UnixFact]
    public void WarnsInDebugLikeModeToo()
    {
        var result = Publish(debugLike: true, trimmerRemoveSymbols: "false", bundleConfig: BundleConfigNamed("dotnet default"));

        Assert.Contains(AabWarningEnd, result.Output);
        Assert.NotNull(result.NdkArgs);
    }

    [UnixFact]
    public void TheAabWarningDoesNotFailTheBuildWithFailOnSymbolUploadError()
    {
        var result = Publish(failOnError: true, bundleConfig: BundleConfigNamed("dotnet default"));

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(AabWarningEnd, result.Output);
        Assert.DoesNotContain("symbol uploads FAILED", result.Output);
    }

    // An AAB from an earlier build: publishing copies whatever AAB the build output has when
    // either property names aab, but Android only builds one when AndroidPackageFormat is aab.
    [UnixTheory]
    [InlineData("apk", "")]
    [InlineData("aab;apk", "apk")]
    public void DoesNotCheckAnAabThisBuildDidNotMake(string packageFormats, string packageFormat)
    {
        var result = Publish(bundleConfig: BundleConfigNamed("dotnet default"), packageFormats: packageFormats, packageFormat: packageFormat);

        Assert.True(File.Exists(Path.Combine(result.Root, "publish", "com.example.app-Signed.aab")));
        Assert.DoesNotContain("--check-bundle-config", result.Output);
        Assert.DoesNotContain("warning", result.Output);
        Assert.NotNull(result.NdkArgs);
    }

    [UnixTheory]
    [InlineData("setting off")]
    [InlineData("no ndk-symbols command")]
    [InlineData("no API key")]
    [InlineData("symbol uploads off")]
    public void DoesNotCheckTheAabWhenNoNativeSymbolsAreToBeUploaded(string scenario)
    {
        var bundleConfig = BundleConfigNamed("dotnet default");
        var result = scenario switch
        {
            "setting off" => Publish(native: false, bundleConfig: bundleConfig),
            "no ndk-symbols command" => Publish(ndkCommand: false, bundleConfig: bundleConfig),
            "no API key" => Publish(apiKey: false, bundleConfig: bundleConfig),
            _ => Publish(uploadSymbols: false, bundleConfig: bundleConfig),
        };

        Assert.True(File.Exists(Path.Combine(result.Root, "publish", "com.example.app-Signed.aab")));
        Assert.DoesNotContain("--check-bundle-config", result.Output);
        Assert.DoesNotContain("installed from Google Play", result.Output);
    }

    [UnixFact]
    public void StillWarnsAboutTheAabWhenTheNativeSymbolsUploadFails()
    {
        // Check 2 failed: nothing is uploaded, and the warning doesn't claim otherwise.
        var result = Publish(packagingBypassesSdk: true, bundleConfig: BundleConfigNamed("dotnet default"));

        Assert.Contains(AabWarningEnd, result.Output);
        Assert.Null(result.NdkArgs);
        Assert.Contains("Android native symbols: FAILED", result.Output);
    }

    [UnixFact]
    public void WarnsWhenTheAabsConfigurationCantBeRead()
    {
        var result = Publish(bundleConfig: [0x12]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(AabUnreadableWarning, result.Output);
        Assert.Contains("com.example.app-Signed.aab leave the native libraries uncompressed (see the lines above). If they do, native crashes in C# code won't show C# methods and lines in apps installed from Google Play: see SYMBOLS.md.", result.Output);
        Assert.Contains("reading the bundle configuration of", result.Output);
        Assert.DoesNotContain(AabWarningStart, result.Output);
        Assert.NotNull(result.NdkArgs);
    }
}
