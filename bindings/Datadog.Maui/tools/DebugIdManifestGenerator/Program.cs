/*
 * Unless explicitly stated otherwise all files in this repository are licensed under the Apache License Version 2.0.
 * This product includes software developed at Datadog (https://www.datadoghq.com/).
 * Copyright 2026-Present Datadog, Inc.
 */

using System.Text.Json;
using Datadog.Maui.Tools.DebugIdManifestGenerator;

const string StagePdbsCommand = "--stage-pdbs";
const string CheckNativeSymbolsCommand = "--check-native-symbols";
const string CheckBundleConfigCommand = "--check-bundle-config";

// --stage-pdbs exit codes: 0 = every assembly that had candidates got a matching PDB staged;
// 2 = staging done, but at least one assembly had candidates and none matched (its frames
// won't symbolicate — the targets turn this into a warning); 1 = usage error or failure.
const int StageExitUnmatched = 2;
const int CheckExitNoLines = 3;

if (args.Length >= 1 && args[0] == StagePdbsCommand)
{
    return StagePdbs(args[1..]);
}

if (args.Length >= 1 && args[0] == CheckNativeSymbolsCommand)
{
    return CheckNativeSymbols(args[1..]);
}

if (args.Length >= 1 && args[0] == CheckBundleConfigCommand)
{
    return CheckBundleConfig(args[1..]);
}

if (args.Length < 1)
{
    PrintUsage();
    return 1;
}

var outputPath = args[0];
var assemblyPaths = ReadPathArguments(args[1..]);

var manifest = DebugIdReader.BuildManifest(assemblyPaths);

var fullOutputPath = Path.GetFullPath(outputPath);
Directory.CreateDirectory(Path.GetDirectoryName(fullOutputPath)!);
File.WriteAllText(fullOutputPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));

return 0;

static int StagePdbs(string[] stageArgs)
{
    if (stageArgs.Length is not (3 or 4) || !stageArgs[2].StartsWith('@') || (stageArgs.Length == 4 && !stageArgs[3].StartsWith('@')))
    {
        PrintUsage();
        return 1;
    }

    var manifestPath = stageArgs[0];
    var outputDirectory = stageArgs[1];

    List<PdbStager.Result> results;
    try
    {
        // Response files are read inside the try too, so a missing or unreadable one is
        // reported like any other staging failure (one line, exit code 1).
        var candidatePaths = ReadPathArguments([stageArgs[2]]);
        var onlyAssembliesNamedLike = stageArgs.Length == 4 ? ReadPathArguments([stageArgs[3]]) : null;
        results = PdbStager.Stage(PdbStager.ReadManifest(manifestPath), candidatePaths, outputDirectory, onlyAssembliesNamedLike);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Datadog: staging Portable PDBs failed: {ex.Message}");
        return 1;
    }

    foreach (var result in results)
    {
        Console.WriteLine(result.Outcome == PdbStager.Outcome.Staged
            ? $"Datadog: staged Portable PDB for {result.AssemblyName} from {result.SourcePath}"
            : $"Datadog: not uploading a Portable PDB for {result.AssemblyName} — none of its {result.CandidateCount} candidate(s) matches the debug id of the assembly the app ships");
    }

    return results.Any(result => result.Outcome == PdbStager.Outcome.NoMatchingPdb) ? StageExitUnmatched : 0;
}

// --check-native-symbols exit codes: 0 = every library has a symbol table, and at least one
// has line information; 3 = every library has a symbol table, none has line information;
// 2 = at least one has no symbol table, or isn't an ELF file (each is listed); 1 = usage error
// or failure. Libraries without line information are normal: Mono only writes it for assemblies
// it has a PDB for and compiled code from (the runtime's own assemblies come without PDBs).
static int CheckNativeSymbols(string[] checkArgs)
{
    if (checkArgs.Length != 1 || !checkArgs[0].StartsWith('@'))
    {
        PrintUsage();
        return 1;
    }

    int checkedCount = 0, withSymbolTable = 0, withLines = 0;
    try
    {
        foreach (var path in ReadPathArguments(checkArgs))
        {
            checkedCount++;
            switch (NativeSymbolsChecker.Check(path))
            {
                case NativeSymbolsChecker.Outcome.HasSymbols:
                    withSymbolTable++;
                    withLines++;
                    break;
                case NativeSymbolsChecker.Outcome.NoDebugInfo:
                    withSymbolTable++;
                    break;
                case NativeSymbolsChecker.Outcome.NoSymbolTable:
                    Console.WriteLine($"Datadog: {path} has no symbol table");
                    break;
                default:
                    Console.WriteLine($"Datadog: {path} is not a valid ELF file");
                    break;
            }
        }
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Datadog: checking native libraries failed: {ex.Message}");
        return 1;
    }

    Console.WriteLine($"Datadog: checked {checkedCount} native libraries: {withSymbolTable} with a symbol table, {withLines} with line information");
    return withSymbolTable != checkedCount ? StageExitUnmatched
        : withLines == 0 && checkedCount > 0 ? CheckExitNoLines
        : 0;
}

// --check-bundle-config exit codes: 0 = the APKs Google Play builds from the AAB store the
// native libraries compressed (uncompressNativeLibraries is turned off), and Android extracts
// them at install; 2 = they leave them uncompressed (bundletool's default, on Android 6 and
// later), and Android loads them from inside the APK; 1 = usage error, or the AAB's
// configuration couldn't be read.
static int CheckBundleConfig(string[] checkArgs)
{
    if (checkArgs.Length != 1)
    {
        PrintUsage();
        return 1;
    }

    var path = checkArgs[0];
    BundleConfigChecker.Outcome outcome;
    try
    {
        outcome = BundleConfigChecker.CheckBundle(path);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Datadog: reading the bundle configuration of {path} failed: {ex.Message}");
        return 1;
    }

    if (outcome == BundleConfigChecker.Outcome.Extracted)
    {
        Console.WriteLine($"Datadog: {path} has uncompressNativeLibraries turned off: the APKs built from it store the native libraries compressed, and Android extracts them at install");
        return 0;
    }
    Console.WriteLine($"Datadog: {path} doesn't have uncompressNativeLibraries turned off: the APKs built from it leave the native libraries uncompressed (on Android 6 and later), and Android loads them from inside the APK");
    return StageExitUnmatched;
}

// A single "@<file>" argument reads paths (one per line) from a response file instead of the
// command line — needed because a MAUI app's framework + package references can push the
// expanded path list past cmd.exe's ~8,191-character command-line limit.
static IEnumerable<string> ReadPathArguments(string[] pathArgs) =>
    pathArgs.Length == 1 && pathArgs[0].StartsWith('@')
        ? File.ReadAllLines(pathArgs[0][1..]).Where(line => !string.IsNullOrWhiteSpace(line))
        : pathArgs;

static void PrintUsage()
{
    Console.Error.WriteLine("Usage: DebugIdManifestGenerator <output-manifest-path> [assembly-path ...] | <output-manifest-path> @<response-file>");
    Console.Error.WriteLine("       DebugIdManifestGenerator --stage-pdbs <manifest-path> <output-directory> @<candidate-pdbs-response-file> [@<only-assemblies-named-like-response-file>]");
    Console.Error.WriteLine("       DebugIdManifestGenerator --check-native-symbols @<native-libraries-response-file>");
    Console.Error.WriteLine("       DebugIdManifestGenerator --check-bundle-config <aab-path>");
}
