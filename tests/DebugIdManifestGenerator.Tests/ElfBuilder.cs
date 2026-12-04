/*
 * Unless explicitly stated otherwise all files in this repository are licensed under the Apache License Version 2.0.
 * This product includes software developed at Datadog (https://www.datadoghq.com/).
 * Copyright 2026-Present Datadog, Inc.
 */

using System.Buffers.Binary;
using System.Text;

namespace DebugIdManifestGenerator.Tests;

/// <summary>
/// Builds minimal ELF files (header, section contents, a section names table and the section
/// headers; no program headers), enough to tell which sections a library has.
/// </summary>
internal static class ElfBuilder
{
    public const uint ProgBits = 1;
    public const uint SymTab = 2;
    public const uint StrTab = 3;
    public const uint NoBits = 8;

    /// <param name="Contents">The section's bytes; zeros of <paramref name="Size"/> bytes if null.</param>
    public sealed record Section(string Name, uint Type, int Size = 16, byte[]? Contents = null);

    /// <summary>A line table naming a C# source file, as Mono writes for an assembly it has a PDB for.</summary>
    public static byte[] LineTableNaming(string fileName) => [.. new byte[16], .. Encoding.ASCII.GetBytes(fileName + "\0"), .. new byte[16]];

    /// <summary>A Mono AOT library as it comes out without -s: code, symbols, debug information.</summary>
    public static byte[] WithSymbols(bool is64 = true, bool bigEndian = false) => Build(
        [
            new(".text", ProgBits, 64),
            new(".symtab", SymTab, 48),
            new(".strtab", StrTab, 32),
            new(".debug_info", ProgBits, 32),
            new(".debug_line", ProgBits, Contents: LineTableNaming("MainPage.xaml.cs")),
        ],
        is64,
        bigEndian);

    /// <summary>A library Mono had no PDB for: code and symbols, no debug information.</summary>
    public static byte[] SymbolsOnly() => Build([new(".text", ProgBits, 64), new(".symtab", SymTab, 48), new(".strtab", StrTab, 32)]);

    /// <summary>The same library stripped: code only.</summary>
    public static byte[] Stripped() => Build([new(".text", ProgBits, 64)]);

    public static byte[] Build(IReadOnlyList<Section> sections, bool is64 = true, bool bigEndian = false, bool extendedNumbering = false)
    {
        var all = new List<Section> { new("", 0, 0) };
        all.AddRange(sections);
        all.Add(new(".shstrtab", StrTab, 0));
        var namesIndex = all.Count - 1;

        var names = new MemoryStream();
        names.WriteByte(0);
        var nameOffsets = new List<uint>();
        foreach (var section in all)
        {
            if (section.Name.Length == 0)
            {
                nameOffsets.Add(0);
                continue;
            }
            nameOffsets.Add((uint)names.Length);
            names.Write(Encoding.ASCII.GetBytes(section.Name));
            names.WriteByte(0);
        }
        var namesBytes = names.ToArray();

        int headerSize = is64 ? 64 : 52, entrySize = is64 ? 64 : 40;
        var body = new MemoryStream();
        body.Write(new byte[headerSize]);
        var offsets = new List<long>();
        var sizes = new List<long>();
        foreach (var section in all)
        {
            offsets.Add(body.Length);
            if (section.Name == ".shstrtab")
            {
                sizes.Add(namesBytes.Length);
                body.Write(namesBytes);
            }
            else if (section.Contents != null)
            {
                sizes.Add(section.Contents.Length);
                body.Write(section.Contents);
            }
            else
            {
                sizes.Add(section.Size);
                if (section.Type != NoBits)
                {
                    body.Write(new byte[section.Size]);
                }
            }
        }

        var sectionHeadersOffset = body.Length;
        var file = new byte[sectionHeadersOffset + (all.Count * entrySize)];
        body.ToArray().CopyTo(file, 0);

        void U16(int at, int value) { if (bigEndian) BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(at), (ushort)value); else BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at), (ushort)value); }
        void U32(long at, long value) { if (bigEndian) BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan((int)at), (uint)value); else BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan((int)at), (uint)value); }
        void U64(long at, long value) { if (bigEndian) BinaryPrimitives.WriteUInt64BigEndian(file.AsSpan((int)at), (ulong)value); else BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan((int)at), (ulong)value); }
        void Address(long at, long value) { if (is64) U64(at, value); else U32(at, value); }

        file[0] = 0x7f; file[1] = (byte)'E'; file[2] = (byte)'L'; file[3] = (byte)'F';
        file[4] = (byte)(is64 ? 2 : 1);
        file[5] = (byte)(bigEndian ? 2 : 1);
        file[6] = 1;
        U16(0x10, 3);                        // ET_DYN
        U16(0x12, is64 ? 183 : 40);          // aarch64 / arm
        U32(0x14, 1);
        Address(is64 ? 0x28 : 0x20, sectionHeadersOffset);
        U16(is64 ? 0x34 : 0x28, headerSize);
        U16(is64 ? 0x3A : 0x2E, entrySize);
        U16(is64 ? 0x3C : 0x30, extendedNumbering ? 0 : all.Count);
        U16(is64 ? 0x3E : 0x32, extendedNumbering ? 0xffff : namesIndex);

        for (var index = 0; index < all.Count; index++)
        {
            long at = sectionHeadersOffset + ((long)index * entrySize);
            U32(at, nameOffsets[index]);
            U32(at + 4, all[index].Type);
            Address(at + (is64 ? 24 : 16), offsets[index]);
            Address(at + (is64 ? 32 : 20), sizes[index]);
            if (index == 0 && extendedNumbering)
            {
                Address(at + (is64 ? 32 : 20), all.Count);
                U32(at + (is64 ? 40 : 24), namesIndex);
            }
        }

        return file;
    }
}
