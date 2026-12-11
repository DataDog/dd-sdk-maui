/*
 * Unless explicitly stated otherwise all files in this repository are licensed under the Apache License Version 2.0.
 * This product includes software developed at Datadog (https://www.datadoghq.com/).
 * Copyright 2026-Present Datadog, Inc.
 */

using Datadog.Maui.AutoTracking;
using Datadog.Maui.Configuration;
using Xunit;

namespace Datadog.Maui.Tests;

/// <summary>
/// Sanity tests for the tracing path of DdAutoResourceTracker.
/// These tests verify construction-time behaviour (reading DdSdk.Configuration)
/// without driving the DiagnosticListener plumbing.
/// </summary>
[Collection("InternalLog")]
public class DdAutoResourceTrackerTracingTests : IDisposable
{
    private readonly MockNativeSdkBridge _sdkBridge = new();
    private readonly MockRumBridge _rumBridge = new();

    public DdAutoResourceTrackerTracingTests()
    {
        DdSdk.testBridge = _sdkBridge;
        DdRum.testBridge = _rumBridge;
    }

    public void Dispose()
    {
        DdSdk.testBridge = null;
        DdRum.testBridge = null;
        DdSdk.Initialize(new DdSdkConfiguration
        {
            ClientToken = "reset",
            Environment = "reset",
            Site = DatadogSite.Us1,
        });
        GC.SuppressFinalize(this);
    }

    // ── Construction with no first-party hosts ────────────────────────────────

    [Fact]
    public void Constructor_WithNoFirstPartyHosts_DoesNotThrow()
    {
        // Explicitly initialize with no FirstPartyHosts so the matcher receives null.
        DdSdk.Initialize(new DdSdkConfiguration
        {
            ClientToken = "fake-token",
            Environment = "test",
            Site = DatadogSite.Us1,
        });

        var exception = Record.Exception(() => new DdAutoResourceTracker(20.0));
        Assert.Null(exception);
    }

    // ── Construction with first-party hosts ───────────────────────────────────

    [Fact]
    public void Constructor_WithFirstPartyHosts_DoesNotThrow()
    {
        DdSdk.Initialize(new DdSdkConfiguration
        {
            ClientToken = "fake-token",
            Environment = "test",
            Site = DatadogSite.Us1,
            FirstPartyHosts = new List<FirstPartyHost>
            {
                new() { Match = "api.example.com", HeaderTypes = new List<TracingHeaderType> { TracingHeaderType.Datadog } },
                new() { Match = "cdn.example.com", HeaderTypes = new List<TracingHeaderType> { TracingHeaderType.TraceContext } },
            }
        });

        var ex = Record.Exception(() => new DdAutoResourceTracker(50.0));
        Assert.Null(ex);
    }

    // ── resourceTraceSampleRate clamping and bounds ───────────────────────────

    [Fact]
    public void Constructor_ResourceTraceSampleRate_ClampsToValidRange()
    {
        Assert.Equal(0.0, new DdAutoResourceTracker(0.0).ResourceTraceSampleRate);
        Assert.Equal(100.0, new DdAutoResourceTracker(100.0).ResourceTraceSampleRate);
        Assert.Equal(33.3, new DdAutoResourceTracker(33.3).ResourceTraceSampleRate);
        Assert.Equal(0.0, new DdAutoResourceTracker(-1.0).ResourceTraceSampleRate);
        Assert.Equal(100.0, new DdAutoResourceTracker(101.0).ResourceTraceSampleRate);
    }

    // ── sessionSampleRate default and clamping ────────────────────────────────

    [Fact]
    public void Constructor_SessionSampleRate_DefaultsTo100()
    {
        Assert.Equal(100.0, new DdAutoResourceTracker(20.0).SessionSampleRate);
    }

    [Fact]
    public void Constructor_SessionSampleRate_ClampsToValidRange()
    {
        Assert.Equal(0.0, new DdAutoResourceTracker(20.0, 0.0).SessionSampleRate);
        Assert.Equal(100.0, new DdAutoResourceTracker(20.0, 100.0).SessionSampleRate);
        Assert.Equal(33.3, new DdAutoResourceTracker(20.0, 33.3).SessionSampleRate);
        Assert.Equal(0.0, new DdAutoResourceTracker(20.0, -1.0).SessionSampleRate);
        Assert.Equal(100.0, new DdAutoResourceTracker(20.0, 101.0).SessionSampleRate);
    }

    // ── _dd.rule_psr reports the rate the decision used ───────────────────────

    private const string FirstPartyHost = "api.example.com";

    private void InitializeWithFirstPartyHost()
    {
        DdSdk.Initialize(new DdSdkConfiguration
        {
            ClientToken = "fake-token",
            Environment = "test",
            Site = DatadogSite.Us1,
            FirstPartyHosts = new List<FirstPartyHost>
            {
                new() { Match = FirstPartyHost, HeaderTypes = new List<TracingHeaderType> { TracingHeaderType.Datadog } },
            }
        });
    }

    // Drives one request through the tracker's diagnostic events and returns the attributes
    // sent with StopResource. onStarted runs between the start and stop events.
    private Dictionary<string, object> TrackRequest(DdAutoResourceTracker tracker, Action? onStarted = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"https://{FirstPartyHost}/items");
        var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK);

        tracker.OnNext(new KeyValuePair<string, object?>(
            "System.Net.Http.HttpRequestOut.Start", new { Request = request }));
        onStarted?.Invoke();
        tracker.OnNext(new KeyValuePair<string, object?>(
            "System.Net.Http.HttpRequestOut.Stop", new { Request = request, Response = response }));

        return Assert.Single(_rumBridge.StopResourceCalls).Context;
    }

    [Theory]
    // session 50% × trace 50% → combined 25%
    [InlineData("00000000-0000-0000-0000-000000000469", 50.0, 50.0, 0.25)]
    // no session → the trace rate
    [InlineData(null, 50.0, 50.0, 0.5)]
    // 100% session → the trace rate
    [InlineData("00000000-0000-0000-0000-000000000469", 100.0, 50.0, 0.5)]
    public void TrackedRequest_RulePsr_IsEffectiveSampleRate(
        string? sessionId, double sessionSampleRate, double traceSampleRate, double expectedRulePsr)
    {
        InitializeWithFirstPartyHost();
        _rumBridge.SessionIdToReturn = sessionId;
        var tracker = new DdAutoResourceTracker(traceSampleRate, sessionSampleRate);

        var attributes = TrackRequest(tracker);

        Assert.True(attributes.ContainsKey("_dd.trace_id"));
        Assert.Equal(expectedRulePsr, (double)attributes["_dd.rule_psr"], precision: 10);
    }

    [Fact]
    public void TrackedRequest_RulePsr_UsesSessionAtRequestStart()
    {
        // The session ends mid-request: the reported rate must still be the one used at start.
        InitializeWithFirstPartyHost();
        _rumBridge.SessionIdToReturn = "00000000-0000-0000-0000-000000000469";
        var tracker = new DdAutoResourceTracker(50.0, 50.0);

        var attributes = TrackRequest(tracker, onStarted: () => _rumBridge.SessionIdToReturn = null);

        Assert.Equal(0.25, (double)attributes["_dd.rule_psr"], precision: 10);
    }

    [Fact]
    public void TrackedRequest_NotFirstParty_HasNoRulePsr()
    {
        DdSdk.Initialize(new DdSdkConfiguration
        {
            ClientToken = "fake-token",
            Environment = "test",
            Site = DatadogSite.Us1,
        });
        var tracker = new DdAutoResourceTracker(50.0, 50.0);

        var attributes = TrackRequest(tracker);

        Assert.False(attributes.ContainsKey("_dd.rule_psr"));
        Assert.False(attributes.ContainsKey("_dd.trace_id"));
    }

    // ── Hosts are the ones the native SDKs were initialized with ──────────────

    [Fact]
    public void TrackedRequest_HostAddedAfterInitialize_IsNotTraced()
    {
        // The native SDKs never see hosts added after Initialize (Android would then not report
        // the view's trace_sample_rate), so the C# tracker must not trace them either.
        var config = new DdSdkConfiguration
        {
            ClientToken = "fake-token",
            Environment = "test",
            Site = DatadogSite.Us1,
        };
        DdSdk.Initialize(config);
        config.FirstPartyHosts = new List<FirstPartyHost>
        {
            new() { Match = FirstPartyHost, HeaderTypes = new List<TracingHeaderType> { TracingHeaderType.Datadog } },
        };
        var tracker = new DdAutoResourceTracker(100.0, 100.0);

        var attributes = TrackRequest(tracker);

        Assert.False(attributes.ContainsKey("_dd.trace_id"));
    }

    [Fact]
    public void TrackedRequest_HostListMutatedAfterInitialize_UsesInitializeTimeHosts()
    {
        var hosts = new List<FirstPartyHost>
        {
            new() { Match = FirstPartyHost, HeaderTypes = new List<TracingHeaderType> { TracingHeaderType.Datadog } },
        };
        DdSdk.Initialize(new DdSdkConfiguration
        {
            ClientToken = "fake-token",
            Environment = "test",
            Site = DatadogSite.Us1,
            FirstPartyHosts = hosts,
        });
        hosts[0].HeaderTypes.Clear();
        hosts.Clear();
        var tracker = new DdAutoResourceTracker(100.0, 100.0);

        var attributes = TrackRequest(tracker);

        Assert.True(attributes.ContainsKey("_dd.trace_id"));
    }
}
