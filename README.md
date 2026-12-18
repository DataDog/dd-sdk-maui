# Datadog SDK for .NET MAUI

> Datadog Real User Monitoring (RUM) enables you to visualize and analyze the real-time performance and user journeys of your application's individual users.

## Current Features

- **Core SDK**: Initialize Datadog with full configuration support, including runtime tracking consent updates, global attributes, user info, and account info.
- **Logs**: Send logs from your .NET MAUI application to Datadog with support for debug, info, warn, and error levels, plus custom attributes.
- **Traces**: Manual span tracking with support for nested parent-child relationships, custom context attributes, and configurable endpoints.
- **RUM (Real User Monitoring)**: Full RUM tracking API including views, actions, resources, operations, timings, and session management. Configure session sampling, vitals monitoring, native view/interaction tracking, crash reporting, and distributed tracing with RUM-to-APM correlation.
- **Error Tracking**: Automatic C# error and crash tracking. When RUM is enabled, unhandled exceptions and unobserved task exceptions are automatically captured and reported to Datadog. You can also manually report errors using `DdRum.AddError()`.

## Requirements

- .NET 9.0, .NET 10.0, or .NET 11.0
- iOS 15.0+ / Android API 23+ (API 24+ on .NET 11)

## Setup

To integrate the Datadog SDK into your .NET MAUI application, see the setup instructions below.

### Installation

Add the NuGet package to your MAUI `.csproj`:

```xml
<PackageReference Include="Datadog.Maui" Version="0.0.1" />
```

### Initialization

The SDK supports two initialization patterns. Pick whichever matches your app's hosting style — they are mutually exclusive but otherwise equivalent.

#### Pattern 1 — Builder extensions (recommended for `MauiProgram.CreateMauiApp`)

```csharp
using Datadog.Maui;
using Datadog.Maui.Configuration;
using Datadog.Maui.Hosting;

public static MauiApp CreateMauiApp()
{
    var builder = MauiApp.CreateBuilder();
    builder
        .UseMauiApp<App>()
        .UseDatadog(new DdSdkConfiguration
        {
            ClientToken = "your-client-token",
            Environment = "prod",
            TrackingConsent = TrackingConsent.Granted,
            Service = "my-maui-app",
            Site = DatadogSite.Us1,
            NativeCrashReportEnabled = true,
            FirstPartyHosts = new List<FirstPartyHost>
            {
                new() { Match = "api.example.com", HeaderTypes = new List<TracingHeaderType> { TracingHeaderType.Datadog, TracingHeaderType.TraceContext } }
            },
        })
        .UseDatadogLogs()
        .UseDatadogTrace()
        .UseDatadogRum(new DdRumConfiguration
        {
            ApplicationId = "your-rum-application-id",
            SessionSampleRate = 100.0,
        })
        .UseDatadogSessionReplay(new SessionReplayConfiguration { ReplaySampleRate = 100.0 });

    return builder.Build();
}
```

The `UseDatadog*` extensions live in `Datadog.Maui.Hosting`. Each feature's `Enable` runs synchronously on the chain; for RUM, the automatic page / action / resource trackers attach at the first post-launch lifecycle event (`FinishedLaunching` on iOS, `OnApplicationCreating` on Android) — by that point MAUI has resolved `IApplication` and the trackers can subscribe to the `Application` instance before the first page appears.

#### Pattern 2 — Standalone calls

For apps that already have a custom host pipeline, or that want to enable features lazily, call the static APIs directly:

```csharp
using Datadog.Maui;
using Datadog.Maui.Configuration;

public static MauiApp CreateMauiApp()
{
    var builder = MauiApp.CreateBuilder();
    builder.UseMauiApp<App>();

    DdSdk.Initialize(new DdSdkConfiguration
    {
        ClientToken = "your-client-token",
        Environment = "prod",
        TrackingConsent = TrackingConsent.Granted,
        // ...
    });

    return builder.Build();
}

public partial class MainPage : ContentPage
{
    public MainPage()
    {
        InitializeComponent();

        DdLogs.Enable();
        DdTrace.Enable();
        DdRum.Enable(new DdRumConfiguration { ApplicationId = "your-rum-application-id" });
        DdSessionReplay.Enable(new SessionReplayConfiguration { ReplaySampleRate = 100.0 });
    }
}
```

Call `DdRum.Enable` from a page constructor (or any time `Application.Current` is already set) so its automatic page/action trackers can subscribe to MAUI's `Application` events.

#### File-based Configuration

You can also initialize from a JSON configuration file:

```json
{
  "ClientToken": "your-client-token",
  "Environment": "prod",
  "Site": "Us1",
  "Service": "my-maui-app",
  "TrackingConsent": "Granted",
  "Verbosity": "DEBUG",
  "FirstPartyHosts": [
    { "Match": "api.example.com", "HeaderTypes": ["Datadog", "TraceContext"] }
  ]
}
```

```csharp
string json = File.ReadAllText("appsettings.json");
var config = FileBasedConfiguration.ParseJsonConfig(json);
DdSdk.Initialize(config);
```

**Required fields:**
- `ClientToken` - Your Datadog client token
- `Environment` - Environment name (e.g., "prod", "staging")
- `TrackingConsent` - User tracking consent (`Granted`, `NotGranted`, or `Pending`)

**Optional fields:**
- `Service` - Service name
- `Site` - Datadog site (`Us1`, `Us3`, `Us5`, `Eu1`, `Ap1`, `Ap2`, `Us1Fed`)
- `BatchSize` - Batch size for uploads (`Small`, `Medium`, `Large`)
- `BatchProcessingLevel` - Processing level (`Low`, `Medium`, `High`)
- `UploadFrequency` - Upload frequency (`Frequent`, `Average`, `Rare`)
- `Version` - Application version
- `VersionSuffix` - Version suffix
- `Verbosity` - SDK logging level
- `FirstPartyHosts` - List of first-party hosts for distributed tracing. When set, the SDK automatically injects tracing headers (`x-datadog-trace-id`, `traceparent`, etc.) into outgoing `HttpClient` requests whose host matches any entry (including subdomains). The RUM resource event is annotated with `_dd.trace_id` and `_dd.span_id`, enabling click-through to the corresponding APM trace in the Datadog UI.
- `NativeCrashReportEnabled` - Enable native iOS/Android crash reporting (default: `false`). On Android this covers NDK (C/C++) crashes and Java crashes that never pass through managed code. C# crashes, including Java exceptions that escape C# code, are always reported by RUM's unhandled exception handler, with C# frames attached.
- `AdditionalConfiguration` - Additional configuration dictionary
- `ProxyConfiguration` - Proxy configuration object (see Proxy Configuration section)

### Distributed Tracing (RUM-to-APM Correlation)

Configure `FirstPartyHosts` on `DdSdkConfiguration` to enable distributed tracing for outgoing HTTP requests. The SDK injects tracing headers into every `HttpClient` request whose host matches a configured entry (exact match or any subdomain), enabling click-through from a RUM resource to its backend APM trace in the Datadog UI.

```csharp
FirstPartyHosts = new List<FirstPartyHost>
{
    new()
    {
        Match = "api.mybackend.com",
        HeaderTypes = new List<TracingHeaderType>
        {
            TracingHeaderType.Datadog,      // x-datadog-trace-id / x-datadog-parent-id
            TracingHeaderType.TraceContext, // traceparent / tracestate (W3C)
        }
    }
},
```

`ResourceTraceSampleRate` on `DdRumConfiguration` controls what percentage of matched requests are actually traced (default: 20%). Sampling uses a Knuth-factor algorithm seeded by the RUM session ID to keep the sampling decision consistent within a session.

**Supported header formats:**

| `TracingHeaderType` | Headers injected |
|---|---|
| `Datadog` | `x-datadog-trace-id`, `x-datadog-parent-id`, `x-datadog-sampling-priority`, `x-datadog-tags`, `x-datadog-origin` |
| `TraceContext` | `traceparent`, `tracestate` (W3C standard) |
| `B3` | `b3` (single-header) |
| `B3Multi` | `X-B3-TraceId`, `X-B3-SpanId`, `X-B3-Sampled` |

Each host can have multiple header types if your backend supports more than one propagation format.

When a request is traced, the RUM resource event automatically receives `_dd.trace_id` and `_dd.span_id` attributes. In the Datadog RUM Explorer, traced resources show a **View Trace** button that opens the corresponding backend APM span.

### Tracking Consent

You can update the tracking consent at any time after initialization:

```csharp
// Update tracking consent at runtime (e.g., after user accepts a consent dialog)
DdSdk.SetTrackingConsent(TrackingConsent.Granted);
```

### Proxy Configuration

Route all SDK traffic through a proxy:

```csharp
using Datadog.Maui;
using Datadog.Maui.Configuration;

DdSdk.Initialize(new DdSdkConfiguration
{
    ClientToken = "your-client-token",
    Environment = "prod",
    TrackingConsent = TrackingConsent.Granted,
    ProxyConfiguration = new ProxyConfiguration
    {
        Type = ProxyType.Http,
        Address = "proxy.example.com",
        Port = 8080,
        Username = "user",       // optional
        Password = "password"    // optional
    }
});
```

Supported proxy types: `Http`, `Https`, `Socks`. Authentication (username/password) is supported for HTTP and HTTPS proxies only.

File-based configuration:

```json
{
  "ClientToken": "your-client-token",
  "Environment": "prod",
  "ProxyConfiguration": {
    "Type": "Http",
    "Address": "proxy.example.com",
    "Port": 8080,
    "Username": "user",
    "Password": "password"
  }
}
```

### Attributes

Set global attributes that are attached to all future events (RUM, Logs, Traces):

```csharp
// Add a global attribute
DdSdk.AddAttribute("plan", "premium");

// Add multiple attributes at once
DdSdk.AddAttributes(new Dictionary<string, object>
{
    { "plan", "premium" },
    { "experiment", "new-checkout-flow" }
});

// Remove a global attribute
DdSdk.RemoveAttribute("experiment");

// Remove multiple attributes at once
DdSdk.RemoveAttributes(new List<string> { "plan", "experiment" });

// Read current attributes (returns a snapshot copy)
var attributes = DdSdk.GetAttributes();
```

### User Info

Set user information that is attached to all Datadog events:

```csharp
// Set user info (id is required, other fields optional)
DdSdk.SetUserInfo("user-123", "Jane Doe", "jane@example.com",
    new Dictionary<string, object> { { "plan", "premium" } });

// Add extra info to the current user (merges with existing)
DdSdk.AddUserExtraInfo(new Dictionary<string, object> { { "subscription", "annual" } });

// Read current user info (returns null if not set)
var user = DdSdk.GetUserInfo();

// Clear user info
DdSdk.ClearUserInfo();
```

### Account Info

Set account information that is attached to all Datadog events:

```csharp
// Set account info (id is required, other fields optional)
DdSdk.SetAccountInfo("acct-456", "Acme Corp",
    new Dictionary<string, object> { { "tier", "enterprise" } });

// Add extra info to the current account (merges with existing)
DdSdk.AddAccountExtraInfo(new Dictionary<string, object> { { "region", "us-east" } });

// Read current account info (returns null if not set)
var account = DdSdk.GetAccountInfo();

// Clear account info
DdSdk.ClearAccountInfo();
```

### Logs

```csharp
using Datadog.Maui;
using Datadog.Maui.Configuration;

// Enable with default Datadog endpoint
DdLogs.Enable();

// Or with a custom endpoint (proxy, on-premises, or local mock server)
DdLogs.Enable(new DdLogsConfiguration
{
    CustomEndpoint = "https://logs-proxy.example.com/v1/input"
});

DdLogs.Debug("Debug message");
DdLogs.Info("Info message");
DdLogs.Warn("Warning message");
DdLogs.Error("Error message");
```

### Traces

```csharp
using Datadog.Maui;
using Datadog.Maui.Configuration;

// Enable with default Datadog endpoint
DdTrace.Enable();

// Or with a custom endpoint
DdTrace.Enable(new DdTraceConfiguration
{
    CustomEndpoint = "https://traces-proxy.example.com/v1/input"
});

// Start a span (returns a span ID for later use)
var spanId = DdTrace.StartSpan(
    "network.request",
    new Dictionary<string, string> { { "url", "/api/data" } },
    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
);

// Nested spans are automatically linked as parent-child
var childSpanId = DdTrace.StartSpan(
    "json.parse",
    new Dictionary<string, string>(),
    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
);

// Finish spans (LIFO order for proper nesting)
DdTrace.FinishSpan(childSpanId, new Dictionary<string, string>(),
    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
DdTrace.FinishSpan(spanId, new Dictionary<string, string> { { "status", "200" } },
    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
```

### RUM

```csharp
// Enable RUM with configuration
DdRum.Enable(new DdRumConfiguration
{
    ApplicationId = "your-rum-application-id",
    SessionSampleRate = 100.0,
    TrackFrustrations = true,
    TrackBackgroundEvents = true,
    NativeViewTracking = true,
    NativeInteractionTracking = true,
    VitalsUpdateFrequency = VitalsUpdateFrequency.Average
});

// Track views
DdRum.StartView("home_screen", "Home");
DdRum.StopView("home_screen");

// Track actions
DdRum.AddAction(RumActionType.Tap, "Login Button");
// Or for long-running actions:
DdRum.StartAction(RumActionType.Scroll, "Feed Scroll");
DdRum.StopAction(RumActionType.Scroll, "Feed Scroll");

// Track resources
DdRum.StartResource("api-call-1", RumResourceMethod.Get, "https://api.example.com/users");
DdRum.StopResource("api-call-1", 200, RumResourceKind.Xhr, 2048);

// Add custom timing
DdRum.AddTiming("time_to_interactive");

// Add view loading time
DdRum.AddViewLoadingTime(overwrite: false);

// Manage view attributes
// Call AddViewAttribute *after* the view has been started by the SDK. With
// automatic view tracking enabled, override OnNavigatedTo on your page (not
// the constructor or OnAppearing) — by then the SDK has already called
// StartView for the destination, so the attribute lands on the right view.
//
// protected override void OnNavigatedTo(NavigatedToEventArgs args)
// {
//     base.OnNavigatedTo(args);
//     DdRum.AddViewAttribute("screen_variant", "A");
// }
DdRum.AddViewAttribute("screen_variant", "A");
DdRum.RemoveViewAttribute("screen_variant");

// Track operations (e.g., checkout flow, file upload)
DdRum.StartOperation("checkout", operationKey: "op-1",
    new Dictionary<string, object> { { "step", "payment" } });
// On success:
DdRum.SucceedOperation("checkout", operationKey: "op-1");
// On failure:
DdRum.FailOperation("checkout", OperationFailure.Error, operationKey: "op-1",
    new Dictionary<string, object> { { "error_code", 500 } });

// Report a handled exception (symbolicated to file and line, like crashes)
try
{
    await checkout.PayAsync();
}
catch (Exception ex)
{
    DdRum.AddError(ex);
}

// Report an error that isn't an exception (not symbolicated)
DdRum.AddError("Something went wrong", RumErrorSource.Source, "stacktrace here");

// Stop session
DdRum.StopSession();
```

`DdRum.AddError(exception)` reports a handled exception with the same stack as an uncaught one, so Datadog shows its file and line numbers from the uploaded Portable PDBs (see [SYMBOLS.md](SYMBOLS.md)). It's reported as a handled error, not a crash. Its optional parameters are `message` (defaults to the exception's message), `source`, `context`, `timestampMs`, `fingerprint` and `stackTrace`. An exception that was created but never thrown has no stack of its own: pass `stackTrace: new System.Diagnostics.StackTrace(true)` captured where it was created, or the stack of the code calling `AddError` is reported. The overload that takes a stacktrace string can't be symbolicated; use it for errors that aren't .NET exceptions.

When RUM is enabled, C# error tracking is automatically started. Unhandled exceptions (`AppDomain.UnhandledException`) and unobserved task exceptions (`TaskScheduler.UnobservedTaskException`) are captured and reported as RUM errors.

On Android, a C# exception that escapes into Java and is not caught there is also captured by a Java uncaught exception handler that the SDK installs in front of the native JVM crash handler (enabled by `NativeCrashReportEnabled`). This reports the crash with its C# frames first, and RUM then drops the native handler's copy of the same crash as a duplicate. Exceptions that Java code catches are not reported as crashes. When `NativeCrashReportEnabled` is `false`, Java crashes that never passed through managed code are not reported.

#### Error Event Mapper

Use `ErrorEventMapper` to modify or drop error events before they are sent to Datadog:

```csharp
DdRum.Enable(new DdRumConfiguration
{
    ApplicationId = "your-rum-application-id",
    ErrorEventMapper = errorEvent =>
    {
        // Add custom context
        errorEvent.Context["team"] = "mobile";

        // Drop errors matching a pattern (return null to discard)
        if (errorEvent.Message.Contains("ignore-this"))
            return null;

        // Modify the message
        errorEvent.Message = "[MyApp] " + errorEvent.Message;

        return errorEvent;
    }
});
```

The mapper receives a `DdRumErrorEvent` with `Message`, `Source`, `Stacktrace`, `Context`, and `TimestampMs` properties. It applies to all C# errors — both automatic (crash tracking) and manual (both `DdRum.AddError` overloads).

Don't add or remove lines in `Stacktrace`: for C# exceptions, the frames Datadog symbolicates refer to its lines by position, so changing the number of lines makes file and line numbers point at the wrong frames. Editing the text of a line is fine.

### Automatic Tracking

By default, the SDK automatically tracks:
- **Views**: MAUI page navigations via `Application.PageAppearing` (one app-level event covering Shell route changes, `Navigation.PushAsync`, and modals). For Shell apps, the destination route is resolved at `Shell.Navigating` time and used as the view name (e.g. `MainPage/DetailPage`).
- **Actions**: User interactions with buttons, switches, checkboxes, pickers, and gesture recognizers. `Button` and `ImageButton` taps fire on `Pressed` (not `Clicked`) so the action is recorded against the source view before any navigation triggered by a `Clicked` handler can shift the active view. A consequence is that an abandoned press (finger dragged off the button before release) is recorded as a tap.
- **Resources**: HTTP requests via DiagnosticListener (all HttpClient requests, including third-party libraries)

Resource tracking relies on .NET's `HttpActivityPropagationSupport` feature switch, which the .NET for Android and iOS SDKs turn off for Release builds. The `Datadog.Maui` package turns it back on, so resources are tracked in Release builds without any setup. If you don't need automatic resource tracking and want to keep the switch off, set it in your app's `.csproj`:

```xml
<PropertyGroup>
  <HttpActivityPropagationSupport>false</HttpActivityPropagationSupport>
</PropertyGroup>
```

Automatic tracking is enabled by default. To customize or disable:

```csharp
DdRum.Enable(new DdRumConfiguration
{
    ApplicationId = "your-rum-application-id",

    // Disable automatic tracking
    AutomaticViewTracking = false,
    AutomaticActionTracking = false,
    AutomaticResourceTracking = false,

    // Or customize view names
    ViewNamePredicate = (page) => page switch
    {
        MainPage => "Home",
        _ => null  // use default name
    },

    // Skip specific pages
    ViewTrackingPredicate = (page) => page is not SplashPage,

    // Filter/modify auto-tracked actions
    ActionEventMapper = (action) =>
    {
        // Drop actions on debug buttons
        if (action.Name.Contains("Debug")) return null;
        return action;
    },

    // Filter/modify auto-tracked resources
    ResourceEventMapper = (resource) =>
    {
        // Drop analytics requests
        if (resource.Url.Contains("analytics")) return null;
        return resource;
    }
});
```

**View naming priority:** Custom `ViewNamePredicate` → `[DdView]` attribute → resolved Shell route (forward navs and back navs both produce absolute paths like `MainPage/DetailPage`) → Page class name. Pages pushed via `Navigation.PushAsync` (which Shell internally assigns synthetic `D_FAULT_…` routes) fall through to the page class name.

**Naming a view with `[DdView]`:** Annotate any `ContentPage` subclass with `[DdView("My Name")]` to give it a fixed RUM view name, regardless of routing or class name:

```csharp
using Datadog.Maui;

[DdView("Detail Screen")]
public partial class DetailPage : ContentPage { ... }
```

The attribute takes priority over the Shell route but loses to a `ViewNamePredicate` that returns a non-null value, so it can still be overridden programmatically.

**Setting view attributes from page code:** call `DdRum.AddViewAttribute(...)` from `OnNavigatedTo` (not the constructor or `OnAppearing`). The SDK's `StartView` for the destination has already fired by the time `OnNavigatedTo` runs, so the attribute attaches to the new view rather than the previous one.

**Known limitation — gesture-driven navigation:** `TapGestureRecognizer.Tapped` and `SwipeGestureRecognizer.Swiped` only fire on completion. If a tap/swipe handler triggers a navigation, the resulting action is bucketed under the destination view rather than the source. This applies only to `View`s with explicit gesture recognizers; `Button`/`ImageButton` taps are unaffected.

**Action target naming priority:** `AutomationId` → `StyleId` (x:Name) → control type name. Use `ActionEventMapper` to customize names further.

## Troubleshooting

If you encounter issues while using the SDK, check the existing [GitHub Issues](https://github.com/DataDog/dd-sdk-maui/issues) for known problems and solutions.

You can also enable verbose SDK logging to help diagnose issues:

```csharp
using Datadog.Maui;
using Datadog.Maui.Configuration;

DdSdk.Initialize(new DdSdkConfiguration
{
    ClientToken = "your-client-token",
    Environment = "prod",
    TrackingConsent = TrackingConsent.Granted,
    Verbosity = SdkVerbosity.DEBUG
});
```

## Testing

Run all test suites (iOS, Android, C#):

```bash
./check.sh
```

Individual suites:

```bash
./check.sh --maui              # C# unit tests (xUnit, .NET 11)
./check.sh --maui --net10      # C# unit tests against .NET 10
./check.sh --maui --net9       # C# unit tests against .NET 9
./check.sh --ios               # Swift tests (XCTest)
./check.sh --android           # Kotlin tests (JUnit + MockK)
```

## Example App

Build and run the example app (defaults to .NET 11):

```bash
cd example
./build.sh --ios --run             # iOS, .NET 11
./build.sh --android --run         # Android, .NET 11
./build.sh --ios --run --net10     # iOS, .NET 10
./build.sh --android --run --net10 # Android, .NET 10
./build.sh --ios --run --net9      # iOS, .NET 9
./build.sh --android --run --net9  # Android, .NET 9
```

## Contributing

Pull requests are welcome. First, open an issue to discuss what you would like to change.

See [CONTRIBUTING.md](CONTRIBUTING.md) for the development setup guide.

## License

[Apache License, v2.0](LICENSE)
