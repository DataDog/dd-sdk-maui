/*
 * Unless explicitly stated otherwise all files in this repository are licensed under the Apache License Version 2.0.
 * This product includes software developed at Datadog (https://www.datadoghq.com/).
 * Copyright 2026-Present Datadog, Inc.
 */

using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace DebugIdManifestGenerator.Tests;

/// <summary>
/// Evaluates Datadog.Maui.targets to pin when it asks the iOS build to export Mono's
/// `mono_jit_info_table_find` and `mono_domain_get` (RUM-20652): only for iOS device builds on
/// Mono, where Mono is linked statically and only the app's export list is exported. On NativeAOT
/// and CoreCLR the symbols don't exist, so exporting them would break the native link.
/// </summary>
public sealed class MonoNativeSymbolsTargetTests : IDisposable
{
    private static readonly string TargetsFile = FindTargetsFile();
    private static readonly TimeSpan BuildTimeout = TimeSpan.FromMinutes(3);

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

    /// <summary>The `ReferenceNativeSymbol` items as "name:SymbolType", after evaluating the targets.</summary>
    private string[] ReferencedNativeSymbols(string runtimeIdentifier, string useMonoRuntime)
    {
        var root = _workDir.FullName;
        var project = Path.Combine(root, "app.proj");
        File.WriteAllText(project, $"""
            <Project>
              <PropertyGroup>
                <AssemblyName>App</AssemblyName>
                <RuntimeIdentifier>{runtimeIdentifier}</RuntimeIdentifier>
                <UseMonoRuntime>{useMonoRuntime}</UseMonoRuntime>
                <IntermediateOutputPath>obj\</IntermediateOutputPath>
              </PropertyGroup>
              <Import Project="{TargetsFile}" />
            </Project>
            """);

        var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in new[] { "msbuild", project, "-nologo", "-getItem:ReferenceNativeSymbol" })
        {
            startInfo.ArgumentList.Add(arg);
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
        Assert.True(process.ExitCode == 0, stdOut.Result + stdErr.Result);

        using var json = JsonDocument.Parse(stdOut.Result);
        if (!json.RootElement.GetProperty("Items").TryGetProperty("ReferenceNativeSymbol", out var items))
        {
            return Array.Empty<string>();
        }
        return items
            .EnumerateArray()
            .Select(item => item.GetProperty("Identity").GetString() + ":" + item.GetProperty("SymbolType").GetString())
            .OrderBy(symbol => symbol, StringComparer.Ordinal)
            .ToArray();
    }

    [Theory]
    [InlineData("true")]
    [InlineData("")]
    public void OnIOSDeviceWithMono_ExportsMonoLookupFunctions(string useMonoRuntime)
    {
        var symbols = ReferencedNativeSymbols("ios-arm64", useMonoRuntime);

        Assert.Equal(new[] { "mono_domain_get:Function", "mono_jit_info_table_find:Function" }, symbols);
    }

    [Theory]
    [InlineData("iossimulator-arm64", "true", "the simulator links Mono as a dylib, which already exports them")]
    [InlineData("ios-arm64", "false", "CoreCLR and NativeAOT don't have these functions")]
    [InlineData("android-arm64", "true", "it isn't iOS")]
    [InlineData("", "true", "there is no runtime identifier, as in a library or the outer build")]
    public void ExportsNothing_When(string runtimeIdentifier, string useMonoRuntime, string reason)
    {
        var symbols = ReferencedNativeSymbols(runtimeIdentifier, useMonoRuntime);

        Assert.True(symbols.Length == 0, $"Expected no symbols because {reason}, got: {string.Join(", ", symbols)}");
    }
}
