/*
 * Unless explicitly stated otherwise all files in this repository are licensed under the Apache License Version 2.0.
 * This product includes software developed at Datadog (https://www.datadoghq.com/).
 * Copyright 2026-Present Datadog, Inc.
 */

using System.Buffers.Binary;
using System.Text;

namespace Datadog.Maui.Tools.DebugIdManifestGenerator;

/// <summary>
/// Tells whether a native library (an ELF file, such as Mono's compiled C# libraries
/// libaot-*.dll.so) still has what native crash symbolication needs: a symbol table, for
/// method names, and DWARF debug information with a line table that names a C# source file, for
/// files and lines. Mono writes a nearly empty line table for an assembly it has no PDB for, so
/// a line table only counts when it names a .cs file (in .debug_line, where DWARF 2 to 4 keep
/// file names, or .debug_line_str, where DWARF 5 does). It reads the section headers and those
/// two sections only; it doesn't validate the rest of the file.
/// </summary>
public static class NativeSymbolsChecker
{
    public enum Outcome
    {
        /// <summary>A symbol table, and debug information with a line table naming a .cs file.</summary>
        HasSymbols,
        /// <summary>Stripped: no symbol table.</summary>
        NoSymbolTable,
        /// <summary>A symbol table, but no debug information, or no line table naming a .cs file.</summary>
        NoDebugInfo,
        NotElf,
    }

    private const uint SectionTypeSymbolTable = 2;
    private const uint SectionTypeNoBits = 8;
    private const ushort SectionIndexExtended = 0xffff;
    private const int MaxSections = 65536;
    private static readonly byte[] DebugInfoName = Encoding.ASCII.GetBytes(".debug_info\0");
    private static readonly byte[] DebugLineName = Encoding.ASCII.GetBytes(".debug_line\0");
    private static readonly byte[] DebugLineStrName = Encoding.ASCII.GetBytes(".debug_line_str\0");
    private static readonly byte[] CSharpFileNameEnd = Encoding.ASCII.GetBytes(".cs\0");

    public static Outcome Check(string path)
    {
        using var file = File.OpenRead(path);
        return Check(file);
    }

    public static Outcome Check(Stream file)
    {
        try
        {
            return CheckSections(file);
        }
        catch (InvalidDataException)
        {
            return Outcome.NotElf;
        }
    }

    private static Outcome CheckSections(Stream file)
    {
        var ident = new byte[16];
        if (!TryRead(file, 0, ident) || ident[0] != 0x7f || ident[1] != (byte)'E' || ident[2] != (byte)'L' || ident[3] != (byte)'F')
        {
            return Outcome.NotElf;
        }

        bool is64 = ident[4] switch { 1 => false, 2 => true, _ => throw new InvalidDataException() };
        bool bigEndian = ident[5] switch { 1 => false, 2 => true, _ => throw new InvalidDataException() };
        var reader = new Reader(file, bigEndian);

        ulong sectionHeadersOffset = is64 ? reader.U64(0x28) : reader.U32(0x20);
        int sectionHeaderSize = reader.U16(is64 ? 0x3AUL : 0x2EUL);
        ulong sectionCount = reader.U16(is64 ? 0x3CUL : 0x30UL);
        uint namesSectionIndex = reader.U16(is64 ? 0x3EUL : 0x32UL);
        if (sectionHeadersOffset == 0 || sectionHeaderSize < (is64 ? 64 : 40))
        {
            return Outcome.NoSymbolTable;
        }

        var sections = new SectionReader(reader, is64, sectionHeadersOffset, sectionHeaderSize);
        // More sections than the header fields can hold: the real values are in section 0.
        if (sectionCount == 0)
        {
            sectionCount = sections.Size(0);
        }
        if (namesSectionIndex == SectionIndexExtended)
        {
            namesSectionIndex = sections.Link(0);
        }
        if (sectionCount > MaxSections || namesSectionIndex >= sectionCount)
        {
            throw new InvalidDataException();
        }

        var names = sections.Contents(namesSectionIndex);
        bool hasSymbolTable = false, hasDebugInfo = false;
        var lineSections = new List<uint>();
        for (uint index = 0; index < sectionCount; index++)
        {
            var type = sections.Type(index);
            var hasContents = type != SectionTypeNoBits && sections.Size(index) > 0;
            var nameOffset = sections.NameOffset(index);
            hasDebugInfo |= hasContents && NameIs(names, nameOffset, DebugInfoName);
            if (hasContents && (NameIs(names, nameOffset, DebugLineName) || NameIs(names, nameOffset, DebugLineStrName)) && lineSections.Count < 4)
            {
                lineSections.Add(index);
            }
            hasSymbolTable |= type == SectionTypeSymbolTable && hasContents;
        }

        return !hasSymbolTable ? Outcome.NoSymbolTable
            : !(hasDebugInfo && lineSections.Any(index => sections.Contains(index, CSharpFileNameEnd))) ? Outcome.NoDebugInfo
            : Outcome.HasSymbols;
    }

    // Compared in place, NUL included: no scan of what may be a huge, unterminated names table.
    private static bool NameIs(byte[] names, uint offset, byte[] name) =>
        offset <= names.Length && (ulong)name.Length <= (ulong)names.Length - offset
        && names.AsSpan((int)offset, name.Length).SequenceEqual(name);

    private static bool TryRead(Stream file, ulong offset, byte[] buffer)
    {
        if (offset > (ulong)file.Length || (ulong)buffer.Length > (ulong)file.Length - offset)
        {
            return false;
        }
        file.Position = (long)offset;
        file.ReadExactly(buffer);
        return true;
    }

    private sealed class Reader(Stream file, bool bigEndian)
    {
        public ushort U16(ulong offset) => bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(Read(offset, 2)) : BinaryPrimitives.ReadUInt16LittleEndian(Read(offset, 2));
        public uint U32(ulong offset) => bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(Read(offset, 4)) : BinaryPrimitives.ReadUInt32LittleEndian(Read(offset, 4));
        public ulong U64(ulong offset) => bigEndian ? BinaryPrimitives.ReadUInt64BigEndian(Read(offset, 8)) : BinaryPrimitives.ReadUInt64LittleEndian(Read(offset, 8));

        public byte[] Read(ulong offset, ulong length)
        {
            // Section names are read whole: refuse sizes no real names table has.
            if (length > 16 * 1024 * 1024)
            {
                throw new InvalidDataException();
            }
            var buffer = new byte[length];
            if (!TryRead(file, offset, buffer))
            {
                throw new InvalidDataException();
            }
            return buffer;
        }
    }

    private sealed class SectionReader(Reader reader, bool is64, ulong offset, int entrySize)
    {
        private ulong At(uint index) => offset + (ulong)index * (ulong)entrySize;

        public uint NameOffset(uint index) => reader.U32(At(index));
        public uint Type(uint index) => reader.U32(At(index) + 4);
        public ulong Size(uint index) => is64 ? reader.U64(At(index) + 32) : reader.U32(At(index) + 20);
        public uint Link(uint index) => reader.U32(At(index) + (is64 ? 40u : 24u));

        public byte[] Contents(uint index) => reader.Read(ContentsOffset(index), Size(index));

        /// <summary>Whether a section's contents contain the bytes, read in chunks.</summary>
        public bool Contains(uint index, byte[] pattern)
        {
            const ulong chunk = 1024 * 1024;
            ulong start = ContentsOffset(index), size = Size(index);
            var overlap = (ulong)pattern.Length - 1;
            for (ulong at = 0; at < size; at += chunk)
            {
                var length = Math.Min(chunk + overlap, size - at);
                if (reader.Read(start + at, length).AsSpan().IndexOf(pattern) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private ulong ContentsOffset(uint index) => is64 ? reader.U64(At(index) + 24) : reader.U32(At(index) + 16);
    }
}
