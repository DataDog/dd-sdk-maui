/*
 * Unless explicitly stated otherwise all files in this repository are licensed under the Apache License Version 2.0.
 * This product includes software developed at Datadog (https://www.datadoghq.com/).
 * Copyright 2026-Present Datadog, Inc.
 */

using System.IO.Compression;

namespace Datadog.Maui.Tools.DebugIdManifestGenerator;

/// <summary>
/// Tells how the APKs that Google Play builds from an Android App Bundle (AAB) store the app's
/// native libraries, from the configuration bundletool writes into the AAB (BundleConfig.pb,
/// made from .NET's settings and the app's AndroidBundleConfigurationFile, if any).
/// By default (no uncompressNativeLibraries setting), on Android 6 and later they're usually
/// left uncompressed (always on Android 9 and later), and Android loads them from inside the
/// APK: Mono's compiled C# libraries loaded that way show up in native crash reports under the
/// APK's name instead of their own. With uncompressNativeLibraries set and not enabled
/// ("enabled": false), they're stored compressed for every Android version, and Android extracts
/// them at install, under their own names. This is how bundletool decides (an empty setting, as
/// "enabled": false is written, counts as set), and Google Play builds the APKs with bundletool.
/// It reads BundleConfig.optimizations (field 2), its uncompress_native_libraries (field 2) and
/// that one's enabled (field 1), merging repeated occurrences as protobuf parsers do; it doesn't
/// validate the rest of the configuration.
/// </summary>
public static class BundleConfigChecker
{
    public enum Outcome
    {
        /// <summary>Stored compressed: Android extracts them at install, under their own names.</summary>
        Extracted,
        /// <summary>Left uncompressed (bundletool's default, on Android 6 and later): Android loads them from inside the APK.</summary>
        LoadedFromApk,
    }

    public const string ConfigEntryName = "BundleConfig.pb";

    private const int WireVarint = 0;
    private const int WireFixed64 = 1;
    private const int WireLengthDelimited = 2;
    private const int WireFixed32 = 5;
    private const int BundleConfigOptimizations = 2;
    private const int OptimizationsUncompressNativeLibraries = 2;
    private const int UncompressNativeLibrariesEnabled = 1;
    // Bundletool writes a few hundred bytes; anything this big isn't a bundle configuration.
    private const long MaxConfigSize = 1024 * 1024;

    private readonly record struct Field(ulong Number, int WireType, ulong Value, ReadOnlyMemory<byte> Payload);

    /// <exception cref="InvalidDataException">The file isn't a zip file, or has no readable BundleConfig.pb.</exception>
    public static Outcome CheckBundle(string aabPath)
    {
        using var zip = ZipFile.OpenRead(aabPath);
        var entry = zip.GetEntry(ConfigEntryName) ?? throw new InvalidDataException($"it has no {ConfigEntryName}");
        if (entry.Length > MaxConfigSize)
        {
            throw new InvalidDataException($"its {ConfigEntryName} is {entry.Length} bytes long");
        }
        using var stream = entry.Open();
        using var contents = new MemoryStream();
        stream.CopyTo(contents);
        return CheckConfig(contents.ToArray());
    }

    /// <exception cref="InvalidDataException">The configuration isn't valid protobuf.</exception>
    public static Outcome CheckConfig(ReadOnlyMemory<byte> config)
    {
        bool isSet = false, isEnabled = false;
        foreach (var optimizations in ReadFields(config, BundleConfigOptimizations, WireLengthDelimited))
        {
            foreach (var setting in ReadFields(optimizations.Payload, OptimizationsUncompressNativeLibraries, WireLengthDelimited))
            {
                isSet = true;
                // The last value wins; an occurrence without one leaves the earlier value.
                foreach (var enabled in ReadFields(setting.Payload, UncompressNativeLibrariesEnabled, WireVarint))
                {
                    isEnabled = enabled.Value != 0;
                }
            }
        }
        return isSet && !isEnabled ? Outcome.Extracted : Outcome.LoadedFromApk;
    }

    /// <summary>
    /// The fields of a message with this number and wire type, in order. A field with another
    /// wire type is an unknown field to protobuf parsers, and skipped like one.
    /// </summary>
    private static List<Field> ReadFields(ReadOnlyMemory<byte> message, ulong number, int wireType)
    {
        var fields = new List<Field>();
        var bytes = message.Span;
        int position = 0;
        while (position < bytes.Length)
        {
            ulong tag = ReadVarint(bytes, ref position);
            var field = new Field(tag >> 3, (int)(tag & 7), 0, default);
            if (field.Number == 0)
            {
                throw new InvalidDataException("a field has number 0");
            }
            switch (field.WireType)
            {
                case WireVarint:
                    field = field with { Value = ReadVarint(bytes, ref position) };
                    break;
                case WireFixed64:
                    Skip(bytes, ref position, 8);
                    break;
                case WireFixed32:
                    Skip(bytes, ref position, 4);
                    break;
                case WireLengthDelimited:
                    ulong length = ReadVarint(bytes, ref position);
                    if (length > (ulong)(bytes.Length - position))
                    {
                        throw new InvalidDataException("a field runs past the end of its message");
                    }
                    field = field with { Payload = message.Slice(position, (int)length) };
                    position += (int)length;
                    break;
                default:
                    // Groups (wire types 3 and 4) are deprecated; bundletool's configuration has none.
                    throw new InvalidDataException($"a field has wire type {field.WireType}");
            }
            if (field.Number == number && field.WireType == wireType)
            {
                fields.Add(field);
            }
        }
        return fields;
    }

    private static ulong ReadVarint(ReadOnlySpan<byte> bytes, ref int position)
    {
        ulong value = 0;
        for (int shift = 0; shift < 64; shift += 7)
        {
            if (position >= bytes.Length)
            {
                throw new InvalidDataException("a number runs past the end of its message");
            }
            byte b = bytes[position++];
            value |= (ulong)(b & 0x7f) << shift;
            if ((b & 0x80) == 0)
            {
                return value;
            }
        }
        throw new InvalidDataException("a number is longer than 10 bytes");
    }

    private static void Skip(ReadOnlySpan<byte> bytes, ref int position, int count)
    {
        if (bytes.Length - position < count)
        {
            throw new InvalidDataException("a field runs past the end of its message");
        }
        position += count;
    }
}
