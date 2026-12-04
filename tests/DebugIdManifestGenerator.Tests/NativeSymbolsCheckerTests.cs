/*
 * Unless explicitly stated otherwise all files in this repository are licensed under the Apache License Version 2.0.
 * This product includes software developed at Datadog (https://www.datadoghq.com/).
 * Copyright 2026-Present Datadog, Inc.
 */

using System.Buffers.Binary;
using Datadog.Maui.Tools.DebugIdManifestGenerator;
using Xunit;
using static DebugIdManifestGenerator.Tests.ElfBuilder;
using Outcome = Datadog.Maui.Tools.DebugIdManifestGenerator.NativeSymbolsChecker.Outcome;

namespace DebugIdManifestGenerator.Tests;

public sealed class NativeSymbolsCheckerTests
{
    private static Outcome Check(byte[] file) => NativeSymbolsChecker.Check(new MemoryStream(file));

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void FindsSymbolsAndDebugInformation(bool is64, bool bigEndian)
    {
        Assert.Equal(Outcome.HasSymbols, Check(WithSymbols(is64, bigEndian)));
    }

    [Fact]
    public void ReportsAStrippedLibrary()
    {
        Assert.Equal(Outcome.NoSymbolTable, Check(Stripped()));
    }

    [Fact]
    public void ReportsSymbolsWithoutDebugInformation()
    {
        Assert.Equal(Outcome.NoDebugInfo, Check(Build([new(".text", ProgBits), new(".symtab", SymTab)])));
    }

    [Fact]
    public void ReportsDebugInformationWithoutALineTable()
    {
        Assert.Equal(Outcome.NoDebugInfo, Check(Build([new(".symtab", SymTab), new(".debug_info", ProgBits)])));
    }

    [Fact]
    public void ReportsDebugInformationLeftAsEmptySections()
    {
        // What `objcopy --only-keep-debug` leaves in the code library: headers without contents.
        Assert.Equal(Outcome.NoDebugInfo, Check(Build([new(".symtab", SymTab), new(".debug_info", NoBits), new(".debug_line", NoBits)])));
        Assert.Equal(Outcome.NoDebugInfo, Check(Build([new(".symtab", SymTab), new(".debug_info", ProgBits, 0), new(".debug_line", ProgBits, 0)])));
    }

    [Fact]
    public void ReportsALineTableThatNamesNoCSharpFile()
    {
        // What Mono writes for an assembly it has no PDB for: a line table header, no files.
        Assert.Equal(Outcome.NoDebugInfo, Check(Build([new(".symtab", SymTab), new(".debug_info", ProgBits), new(".debug_line", ProgBits, 45)])));
        Assert.Equal(Outcome.NoDebugInfo, Check(Build([new(".symtab", SymTab), new(".debug_info", ProgBits), new(".debug_line", ProgBits, Contents: LineTableNaming("lib.c"))])));
    }

    [Fact]
    public void FindsCSharpFileNamesInDwarf5LineStrings()
    {
        Assert.Equal(Outcome.HasSymbols, Check(Build([new(".symtab", SymTab), new(".debug_info", ProgBits), new(".debug_line", ProgBits, 45), new(".debug_line_str", ProgBits, Contents: LineTableNaming("App.cs"))])));
    }

    [Fact]
    public void FindsAFileNameAcrossTheChunksItReads()
    {
        // ".cs\0" straddles the 1 MB boundary of the reads.
        var lines = new byte[2 * 1024 * 1024];
        "MainPage.xaml.cs\0"u8.CopyTo(lines.AsSpan((1024 * 1024) - 15));
        Assert.Equal(Outcome.HasSymbols, Check(Build([new(".symtab", SymTab), new(".debug_info", ProgBits), new(".debug_line", ProgBits, Contents: lines)])));
    }

    [Fact]
    public void ReportsASymbolTableWithoutContents()
    {
        Assert.Equal(Outcome.NoSymbolTable, Check(Build([new(".symtab", SymTab, 0), new(".debug_info", ProgBits), new(".debug_line", ProgBits)])));
    }

    [Fact]
    public void ReadsExtendedSectionNumbering()
    {
        Assert.Equal(Outcome.HasSymbols, Check(Build([new(".symtab", SymTab), new(".debug_info", ProgBits), new(".debug_line", ProgBits, Contents: LineTableNaming("App.cs"))], extendedNumbering: true)));
    }

    [Fact]
    public void ChecksManySectionsWithAHugeUnterminatedNamesTableQuickly()
    {
        // 2,000 sections whose names point into a 16 MB names table with no NUL in it.
        const int size = 16 * 1024 * 1024;
        var sections = new List<Section> { new(".big", ProgBits, size) };
        sections.AddRange(Enumerable.Range(0, 2000).Select(_ => new Section("x", ProgBits, 1)));
        var file = Build(sections);
        file.AsSpan(64, size).Fill((byte)'A');                       // .big's contents, right after the header
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x3E), 1); // e_shstrndx = .big
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        Assert.Equal(Outcome.NoSymbolTable, Check(file));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"took {stopwatch.Elapsed}");
    }

    [Fact]
    public void ReportsFilesThatAreNotElf()
    {
        Assert.Equal(Outcome.NotElf, Check([]));
        Assert.Equal(Outcome.NotElf, Check("not an ELF file at all"u8.ToArray()));
        Assert.Equal(Outcome.NotElf, Check(WithSymbols()[..100]));
    }

    [Fact]
    public void ReportsMalformedHeaders()
    {
        var badClass = WithSymbols();
        badClass[4] = 7;
        Assert.Equal(Outcome.NotElf, Check(badClass));

        // The names table's section header (the last one) cut before its offset and size.
        var truncated = WithSymbols();
        Assert.Equal(Outcome.NotElf, Check(truncated[..(truncated.Length - 40)]));
    }

    [Fact]
    public void CommandListsTheLibrariesWithoutSymbols()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var withSymbols = Path.Combine(dir.FullName, "libaot-App.dll.so");
            var symbolsOnly = Path.Combine(dir.FullName, "libaot-System.Console.dll.so");
            var stripped = Path.Combine(dir.FullName, "libaot-Lib.dll.so");
            File.WriteAllBytes(withSymbols, WithSymbols());
            File.WriteAllBytes(symbolsOnly, SymbolsOnly());
            File.WriteAllBytes(stripped, Stripped());
            var list = Path.Combine(dir.FullName, "list.txt");

            // Libraries without line information are normal, as long as one has some.
            File.WriteAllLines(list, [withSymbols, symbolsOnly]);
            var (exitCode, output, _) = ProgramTests.RunTool("--check-native-symbols", "@" + list);
            Assert.Equal(0, exitCode);
            Assert.Contains("checked 2 native libraries: 2 with a symbol table, 1 with line information", output);
            Assert.DoesNotContain(" has ", output);

            File.WriteAllLines(list, [symbolsOnly]);
            (exitCode, output, _) = ProgramTests.RunTool("--check-native-symbols", "@" + list);
            Assert.Equal(3, exitCode);
            Assert.Contains("1 with a symbol table, 0 with line information", output);

            File.WriteAllLines(list, [withSymbols, stripped]);
            (exitCode, output, _) = ProgramTests.RunTool("--check-native-symbols", "@" + list);
            Assert.Equal(2, exitCode);
            Assert.Contains($"{stripped} has no symbol table", output);
            Assert.DoesNotContain($"{withSymbols} has", output);

            (exitCode, _, _) = ProgramTests.RunTool("--check-native-symbols", list);
            Assert.Equal(1, exitCode);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
