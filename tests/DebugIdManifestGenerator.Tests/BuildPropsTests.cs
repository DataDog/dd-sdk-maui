/*
 * Unless explicitly stated otherwise all files in this repository are licensed under the Apache License Version 2.0.
 * This product includes software developed at Datadog (https://www.datadoghq.com/).
 * Copyright 2026-Present Datadog, Inc.
 */

using System.Diagnostics;
using Xunit;

namespace DebugIdManifestGenerator.Tests;

/// <summary>
/// Evaluates the defaults in Datadog.Maui.props the way an app build sees them: imported before
/// the app's project body (as NuGet does), followed by the .NET for Android / iOS SDKs, which only
/// default HttpActivityPropagationSupport to false when it's still empty.
/// </summary>
public sealed class BuildPropsTests : IDisposable
{
    private static readonly string PropsFile = FindPropsFile();
    private static readonly TimeSpan BuildTimeout = TimeSpan.FromMinutes(3);

    // What Microsoft.Android.Sdk.DefaultProperties.targets and Xamarin.Shared.Sdk.targets do.
    private const string PlatformSdkDefault =
        "<HttpActivityPropagationSupport Condition=\"'$(HttpActivityPropagationSupport)' == ''\">false</HttpActivityPropagationSupport>";

    private readonly DirectoryInfo _workDir = Directory.CreateTempSubdirectory();

    public void Dispose() => _workDir.Delete(recursive: true);

    private static string FindPropsFile()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "bindings", "Datadog.Maui", "build", "Datadog.Maui.props");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        throw new FileNotFoundException("Datadog.Maui.props not found above " + AppContext.BaseDirectory);
    }

    private string EvaluateHttpActivityPropagationSupport(string appProjectBody)
    {
        var project = Path.Combine(_workDir.FullName, "App.proj");
        File.WriteAllText(project, $"""
            <Project>
              <Import Project="{PropsFile}" />
              <PropertyGroup>
                {appProjectBody}
              </PropertyGroup>
              <PropertyGroup>
                {PlatformSdkDefault}
              </PropertyGroup>
            </Project>
            """);

        var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = _workDir.FullName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in new[] { "msbuild", project, "-nologo", "-getProperty:HttpActivityPropagationSupport" })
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
        return stdOut.Result.Trim();
    }

    [Fact]
    public void HttpActivityPropagationSupport_IsOnAheadOfThePlatformSdkDefault()
    {
        Assert.Equal("true", EvaluateHttpActivityPropagationSupport(appProjectBody: ""));
    }

    [Fact]
    public void HttpActivityPropagationSupport_AppCanOptOut()
    {
        Assert.Equal("false", EvaluateHttpActivityPropagationSupport(
            "<HttpActivityPropagationSupport>false</HttpActivityPropagationSupport>"));
    }
}
