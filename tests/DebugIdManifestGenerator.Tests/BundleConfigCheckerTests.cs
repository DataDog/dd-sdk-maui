/*
 * Unless explicitly stated otherwise all files in this repository are licensed under the Apache License Version 2.0.
 * This product includes software developed at Datadog (https://www.datadoghq.com/).
 * Copyright 2026-Present Datadog, Inc.
 */

using System.IO.Compression;
using Datadog.Maui.Tools.DebugIdManifestGenerator;
using Xunit;
using Outcome = Datadog.Maui.Tools.DebugIdManifestGenerator.BundleConfigChecker.Outcome;

namespace DebugIdManifestGenerator.Tests;

public sealed class BundleConfigCheckerTests : IDisposable
{
    /// <summary>
    /// The BundleConfig.pb of an AAB published by .NET 10 (Android 36.1, bundletool 1.17.0)
    /// without a bundle configuration file: bundletool's version and .NET's uncompressed globs.
    /// </summary>
    internal static readonly byte[] DotnetDefault = Convert.FromBase64String(
        "CggSBjEuMTcuMBrxAgoKdHlwZW1hcC5tagoKdHlwZW1hcC5qbQoNYXNzZW1ibGllcy8qKgoIKiov" +
        "Ki4zZzIKCCoqLyouM2dwCgkqKi8qLjNncHAKCioqLyouM2dwcDIKCCoqLyouYWFjCggqKi8qLmFt" +
        "cgoIKiovKi5hd2IKCCoqLyouZ2lmCggqKi8qLmlteQoIKiovKi5qZXQKCSoqLyouanBlZwoIKiov" +
        "Ki5qcGcKCCoqLyoubTRhCggqKi8qLm00dgoIKiovKi5taWQKCSoqLyoubWlkaQoIKiovKi5ta3YK" +
        "CCoqLyoubXAyCggqKi8qLm1wMwoIKiovKi5tcDQKCSoqLyoubXBlZwoIKiovKi5tcGcKCCoqLyou" +
        "b2dnCggqKi8qLnBuZwoKKiovKi5ydHR0bAoIKiovKi5zbWYKCCoqLyoud2F2CgkqKi8qLndlYm0K" +
        "CCoqLyoud21hCggqKi8qLndtdgoIKiovKi54bWYKCSoqLyouYmxvYg==");

    /// <summary>
    /// The same app published with AndroidBundleConfigurationFile pointing to
    /// {"optimizations": {"uncompressNativeLibraries": {"enabled": false}}}: the setting is
    /// written as an empty message (false is protobuf's default value).
    /// </summary>
    internal static readonly byte[] DotnetWithLibrariesCompressed = Convert.FromBase64String(
        "CggSBjEuMTcuMBICEgAa8QIKCnR5cGVtYXAubWoKCnR5cGVtYXAuam0KDWFzc2VtYmxpZXMvKioK" +
        "CCoqLyouM2cyCggqKi8qLjNncAoJKiovKi4zZ3BwCgoqKi8qLjNncHAyCggqKi8qLmFhYwoIKiov" +
        "Ki5hbXIKCCoqLyouYXdiCggqKi8qLmdpZgoIKiovKi5pbXkKCCoqLyouamV0CgkqKi8qLmpwZWcK" +
        "CCoqLyouanBnCggqKi8qLm00YQoIKiovKi5tNHYKCCoqLyoubWlkCgkqKi8qLm1pZGkKCCoqLyou" +
        "bWt2CggqKi8qLm1wMgoIKiovKi5tcDMKCCoqLyoubXA0CgkqKi8qLm1wZWcKCCoqLyoubXBnCggq" +
        "Ki8qLm9nZwoIKiovKi5wbmcKCioqLyoucnR0dGwKCCoqLyouc21mCggqKi8qLndhdgoJKiovKi53" +
        "ZWJtCggqKi8qLndtYQoIKiovKi53bXYKCCoqLyoueG1mCgkqKi8qLmJsb2I=");

    private readonly DirectoryInfo _workDir = Directory.CreateTempSubdirectory();

    public void Dispose() => _workDir.Delete(recursive: true);

    private static Outcome Check(byte[] config) => BundleConfigChecker.CheckConfig(config);

    // Protobuf, by hand: BundleConfig { optimizations = 2 { uncompress_native_libraries = 2 { enabled = 1 } } }.
    internal static byte[] Config(params byte[][] fields) => fields.SelectMany(field => field).ToArray();
    internal static byte[] Optimizations(params byte[][] fields) => Message(2, fields);
    internal static byte[] UncompressNativeLibraries(params byte[][] fields) => Message(2, fields);
    internal static byte[] Enabled(ulong value) => [.. Varint(1 << 3), .. Varint(value)];
    private static byte[] Message(int number, params byte[][] fields)
    {
        var payload = Config(fields);
        return [.. Varint((ulong)(number << 3 | 2)), .. Varint((ulong)payload.Length), .. payload];
    }
    private static byte[] Varint(ulong value)
    {
        var bytes = new List<byte>();
        do
        {
            var low = (byte)(value & 0x7f);
            value >>= 7;
            bytes.Add(value == 0 ? low : (byte)(low | 0x80));
        }
        while (value != 0);
        return [.. bytes];
    }
    // Unknown fields of every wire type: varint, fixed64, length-delimited, fixed32.
    private static readonly byte[] UnknownFields = [.. Varint(9 << 3), .. Varint(300), .. Varint(10 << 3 | 1), 1, 2, 3, 4, 5, 6, 7, 8, .. Message(11, [1, 2, 3]), .. Varint(12 << 3 | 5), 1, 2, 3, 4];

    [Fact]
    public void ReadsTheDefaultOfAnAabPublishedByDotnet()
    {
        Assert.Equal(Outcome.LoadedFromApk, Check(DotnetDefault));
    }

    [Fact]
    public void ReadsTheSettingInAnAabPublishedByDotnet()
    {
        Assert.Equal(Outcome.Extracted, Check(DotnetWithLibrariesCompressed));
    }

    [Fact]
    public void TakesAnEmptyConfigurationAsBundletoolsDefault()
    {
        Assert.Equal(Outcome.LoadedFromApk, Check([]));
    }

    [Fact]
    public void TakesOtherOptimizationsAsBundletoolsDefault()
    {
        // splits_config (1) and uncompress_dex_files (3).
        Assert.Equal(Outcome.LoadedFromApk, Check(Optimizations(Message(1, []), Message(3, Enabled(0)))));
    }

    [Theory]
    [InlineData(1UL)]
    [InlineData(128UL)]
    public void ReportsTheSettingWhenEnabled(ulong value)
    {
        Assert.Equal(Outcome.LoadedFromApk, Check(Optimizations(UncompressNativeLibraries(Enabled(value)))));
    }

    [Fact]
    public void ReadsTheSettingWhenExplicitlyDisabled()
    {
        Assert.Equal(Outcome.Extracted, Check(Optimizations(UncompressNativeLibraries(Enabled(0)))));
    }

    [Fact]
    public void ReadsTheSettingWithOtherFieldsAround()
    {
        // alignment (2) in the setting, and unknown fields at each level.
        Assert.Equal(Outcome.Extracted, Check(Config(UnknownFields, Optimizations(UnknownFields, UncompressNativeLibraries([.. Varint(2 << 3), 1], UnknownFields)), UnknownFields)));
        Assert.Equal(Outcome.LoadedFromApk, Check(Config(UnknownFields, Optimizations(UnknownFields, UncompressNativeLibraries(UnknownFields, Enabled(1))), UnknownFields)));
    }

    [Fact]
    public void MergesRepeatedOccurrencesAsProtobufDoes()
    {
        // An occurrence without a value keeps the earlier one; the last value wins.
        Assert.Equal(Outcome.LoadedFromApk, Check(Config(Optimizations(UncompressNativeLibraries(Enabled(1))), Optimizations(UncompressNativeLibraries()))));
        Assert.Equal(Outcome.LoadedFromApk, Check(Optimizations(UncompressNativeLibraries(), UncompressNativeLibraries(Enabled(1)))));
        Assert.Equal(Outcome.LoadedFromApk, Check(Optimizations(UncompressNativeLibraries(Enabled(1)), UncompressNativeLibraries())));
        Assert.Equal(Outcome.Extracted, Check(Config(Optimizations(UncompressNativeLibraries(Enabled(1))), Optimizations(UncompressNativeLibraries(Enabled(0))))));
        Assert.Equal(Outcome.LoadedFromApk, Check(Optimizations(UncompressNativeLibraries(Enabled(0), Enabled(1)))));
        // The setting in one occurrence of optimizations, other optimizations in another.
        Assert.Equal(Outcome.Extracted, Check(Config(Optimizations(UncompressNativeLibraries()), Optimizations(Message(1, [])))));
    }

    [Fact]
    public void SkipsFieldsWithAnotherWireTypeLikeUnknownFields()
    {
        // optimizations, the setting and enabled as fixed32/varint/length-delimited fields.
        Assert.Equal(Outcome.LoadedFromApk, Check([.. Varint(2 << 3 | 5), 0, 0, 0, 0]));
        Assert.Equal(Outcome.LoadedFromApk, Check(Optimizations([.. Varint(2 << 3), 0])));
        Assert.Equal(Outcome.LoadedFromApk, Check(Optimizations(UncompressNativeLibraries(Enabled(1), Message(1, [0])))));
    }

    public static TheoryData<byte[]> Malformed => new()
    {
        { [0x12] },                               // a field without its length
        { [0x12, 0x05, 0x12, 0x00] },             // a field longer than what's left
        { [0x12, 0x02, 0x12, 0x05] },             // the same, in optimizations
        { [0x12, 0x02, 0x08, 0x80] },             // a number without its last byte
        { [0x08, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x01] }, // a number over 10 bytes
        { [0x0b, 0x0c] },                         // a group
        { [0x02, 0x00] },                         // field number 0
        { [0x09, 0x01, 0x02] },                   // a fixed64 field cut short
        { [0x0d, 0x01] },                         // a fixed32 field cut short
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public void RejectsMalformedConfigurations(byte[] config)
    {
        Assert.Throws<InvalidDataException>(() => Check(config));
    }

    internal static string WriteBundle(string path, byte[]? config)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(zip.CreateEntry("base/manifest/AndroidManifest.xml").Open()))
        {
            writer.Write("manifest");
        }
        if (config != null)
        {
            using var stream = zip.CreateEntry(BundleConfigChecker.ConfigEntryName).Open();
            stream.Write(config);
        }
        return path;
    }

    [Fact]
    public void ReadsTheConfigurationOfABundle()
    {
        Assert.Equal(Outcome.Extracted, BundleConfigChecker.CheckBundle(WriteBundle(Path.Combine(_workDir.FullName, "a.aab"), DotnetWithLibrariesCompressed)));
        Assert.Equal(Outcome.LoadedFromApk, BundleConfigChecker.CheckBundle(WriteBundle(Path.Combine(_workDir.FullName, "b.aab"), DotnetDefault)));
    }

    [Fact]
    public void RejectsABundleWithoutConfiguration()
    {
        var path = WriteBundle(Path.Combine(_workDir.FullName, "a.aab"), null);
        Assert.Contains("BundleConfig.pb", Assert.Throws<InvalidDataException>(() => BundleConfigChecker.CheckBundle(path)).Message);
    }

    [Fact]
    public void RejectsAConfigurationTooBigToBeOne()
    {
        var path = WriteBundle(Path.Combine(_workDir.FullName, "a.aab"), new byte[1024 * 1024 + 1]);
        Assert.Contains("bytes long", Assert.Throws<InvalidDataException>(() => BundleConfigChecker.CheckBundle(path)).Message);
    }

    [Fact]
    public void RejectsAFileThatIsNotAZip()
    {
        var path = Path.Combine(_workDir.FullName, "a.aab");
        File.WriteAllText(path, "not a zip");
        Assert.Throws<InvalidDataException>(() => BundleConfigChecker.CheckBundle(path));
    }

    [Fact]
    public void ToolExitCodes()
    {
        var compressed = WriteBundle(Path.Combine(_workDir.FullName, "compressed.aab"), DotnetWithLibrariesCompressed);
        var (exitCode, output, _) = ProgramTests.RunTool("--check-bundle-config", compressed);
        Assert.Equal(0, exitCode);
        Assert.Contains("has uncompressNativeLibraries turned off", output);

        var loadedFromApk = WriteBundle(Path.Combine(_workDir.FullName, "default.aab"), DotnetDefault);
        (exitCode, output, _) = ProgramTests.RunTool("--check-bundle-config", loadedFromApk);
        Assert.Equal(2, exitCode);
        Assert.Contains("doesn't have uncompressNativeLibraries turned off", output);

        string errors;
        (exitCode, _, errors) = ProgramTests.RunTool("--check-bundle-config", Path.Combine(_workDir.FullName, "missing.aab"));
        Assert.Equal(1, exitCode);
        Assert.Contains("reading the bundle configuration of", errors);
        Assert.DoesNotContain("   at ", errors);

        (exitCode, _, errors) = ProgramTests.RunTool("--check-bundle-config", WriteBundle(Path.Combine(_workDir.FullName, "malformed.aab"), [0x12]));
        Assert.Equal(1, exitCode);
        Assert.Contains("runs past the end", errors);

        Assert.Equal(1, ProgramTests.RunTool("--check-bundle-config").ExitCode);
        Assert.Equal(1, ProgramTests.RunTool("--check-bundle-config", compressed, compressed).ExitCode);
    }
}
