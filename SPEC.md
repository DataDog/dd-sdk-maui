# Technical Specification - Datadog SDK for .NET MAUI

## Overview

This document provides a comprehensive technical specification for the Datadog SDK .NET MAUI bindings. It describes the architecture, implementation details, build process, and design decisions.

**Version**: See `versions.properties` for current SDK and native SDK versions
**Target Frameworks**: net9.0-ios, net9.0-android, net10.0-ios, net10.0-android, net11.0-ios, net11.0-android
**Status**: Core SDK configuration complete, Logs module functional, Trace module functional, RUM module with error tracking, crash reporting, and automatic resource tracking complete


## Project Goals

1. **Provide native Datadog SDK functionality to .NET MAUI applications**
   - Expose iOS (Swift) and Android (Kotlin) SDKs to C#
   - Support observability features: Logs, RUM, Traces, Crash Reporting

2. **Maintain platform parity**
   - Feature parity between iOS and Android implementations
   - Consistent API surface across platforms

3. **Enable cross-platform development**
   - Single NuGet package for unified consumption
   - Platform-specific initialization while sharing core API

4. **Follow native SDK architecture**
   - Minimize abstractions to stay close to upstream SDKs
   - Preserve native SDK patterns and terminology

## Architecture

### Four-Layer Architecture

```
┌─────────────────────────────────────────────────┐
│         Consumer Application (.NET MAUI)        │
│              example/example.csproj             │
│                                                 │
│  using Datadog.Maui;                         │
│  DdSdk.Initialize(config);                      │
│  DdLogs.Info("message");                        │
│  DdRum.Enable(rumConfig);                       │
└─────────────────────┬───────────────────────────┘
                      │ PackageReference
                      ↓
┌─────────────────────────────────────────────────┐
│     C# Intermediary Layer (Datadog.Maui)     │
│     bindings/Datadog.Maui/...csproj          │
│                                                 │
│  - Unified cross-platform API (DdSdk, DdLogs,   │
│    DdTrace, DdRum)                              │
│  - Internal debug logging (Console.WriteLine)   │
│  - Platform branching via #if ANDROID / IOS     │
│  - Type marshaling (e.g. Dict → NSDictionary)   │
└──────────────┬──────────────────┬───────────────┘
               │                  │
       iOS     │                  │     Android
               ↓                  ↓
┌──────────────────────┐  ┌──────────────────────┐
│   iOS C# Binding     │  │  Android C# Bindings │
│  (Xamarin.iOS)       │  │  (Android Bindings)  │
│                      │  │                      │
│  - ApiDefinition.cs  │  │  - 4 NuGet projects  │
│  - StructsAndEnums   │  │    (Internal, Core,  │
│                      │  │     Logs, Wrapper)   │
└──────────┬───────────┘  └──────────┬───────────┘
           │                         │
           │ References              │ References
           │ XCFramework             │ AAR
           ↓                         ↓
┌──────────────────────┐  ┌──────────────────────┐
│  iOS Native Wrapper  │  │ Android Native Wrap. │
│  (Swift + ObjC)      │  │  (Kotlin + JVM)      │
│                      │  │                      │
│  - DatadogWrapper    │  │  - DatadogWrapper    │
│  - DdLogs            │  │  - DdLogs            │
│  - DdTrace           │  │  - DdTrace           │
│  - DdRum             │  │  - DdRum             │
└──────────┬───────────┘  └──────────┬───────────┘
           │                         │
           │ Imports                 │ Imports
           ↓                         ↓
┌──────────────────────┐  ┌──────────────────────┐
│    dd-sdk-ios        │  │   dd-sdk-android     │
│  (Native Swift SDK)  │  │  (Native Kotlin SDK) │
└──────────────────────┘  └──────────────────────┘
```

### Why This Architecture?

**Challenge**: Datadog provides native SDKs, but .NET MAUI requires C# APIs.

**Solution**: Multi-layer approach with clear separation of concerns:

1. **Native Wrappers**: Thin compatibility layer
   - iOS: Swift code with `@objc` annotations (Objective-C bridge)
   - Android: Kotlin code with `@JvmStatic` annotations
   - Simplifies native APIs for easier C# binding

2. **C# Bindings**: Platform-specific interop
   - iOS: Xamarin.iOS binding (ApiDefinition.cs)
   - Android: Android Java Bindings (auto-generated from AAR)
   - Handles marshaling between .NET and native types

3. **C# Intermediary Layer**: Unified cross-platform API
   - Provides `DdSdk`, `DdLogs` classes in the `Datadog.Maui` namespace
   - Consumers use a single API with no `#if` platform directives
   - Internal debug logging via `Console.WriteLine` when verbosity is `Debug`
   - Handles platform differences (e.g. `Dictionary` → `NSDictionary` on iOS)
   - Platform branching (`#if ANDROID` / `#elif IOS`) is contained within this layer

4. **Meta-package**: NuGet distribution
   - Single NuGet package (`Datadog.Maui`) for consumers
   - Bundles the C# layer + platform-specific binding references
   - Consumer apps only need one package reference

## iOS Implementation

### Native Wrapper (Swift)

**Location**: `native-wrappers/ios/DatadogWrapper/`

**Technology Stack**:
- Swift 5.9+
- Swift Package Manager
- dd-sdk-ios (Swift Package dependency, version defined in `versions.properties`)

**Key Files**:
```
DatadogWrapper/
├── Package.swift                    # SPM manifest
└── Sources/DatadogWrapper/
    ├── DatadogWrapper.swift         # SDK initialization
    ├── DdLogs.swift                 # Logging API
    └── DdTrace.swift                # Tracing API
```

**Package.swift**:
```swift
let package = Package(
    name: "DatadogWrapper",
    platforms: [.iOS(.v15)],
    products: [
        .library(name: "DatadogWrapper", type: .dynamic, targets: ["DatadogWrapper"])
    ],
    dependencies: [
        .package(url: "https://github.com/DataDog/dd-sdk-ios.git", exact: "<IOS_NATIVE_VERSION>")
    ],
    targets: [
        .target(
            name: "DatadogWrapper",
            dependencies: [
                .product(name: "DatadogCore", package: "dd-sdk-ios"),
                .product(name: "DatadogLogs", package: "dd-sdk-ios"),
                .product(name: "DatadogTrace", package: "dd-sdk-ios")
            ],
            path: "Sources/DatadogWrapper"
        )
    ]
)
```

**Objective-C Bridge Requirements**:

All Swift classes must:
1. Be marked with `@objc(ClassName)`
2. Inherit from `NSObject`
3. Mark methods as `@objc public static`

Example:
```swift
@objc(DatadogWrapper)
public class DdSdkNativeWrapper: NSObject {

    // Mapping helpers — extracted as testable pure functions
    static func mapSite(_ site: String) -> DatadogSite { ... }
    static func mapTrackingConsent(_ consent: String) -> TrackingConsent { ... }
    static func mapVerbosity(_ verbosity: String) -> CoreLoggerLevel { ... }
    static func mapBatchSize(_ batchSize: String) -> Datadog.Configuration.BatchSize { ... }
    static func mapUploadFrequency(_ freq: String) -> Datadog.Configuration.UploadFrequency { ... }
    static func mapBatchProcessingLevel(_ level: String) -> Datadog.Configuration.BatchProcessingLevel { ... }
    static func mapProxyConfiguration(_ dict: NSDictionary?) -> [AnyHashable: Any]? { ... }

    @objc public static func initialize(
        clientToken: String,
        environment: String,
        service: String?,           // nullable — optional service name
        site: String,
        verbosity: String,
        trackingConsent: String,    // "granted", "not_granted", "pending"
        batchSize: String?,         // "small", "medium", "large"
        uploadFrequency: String?,   // "frequent", "average", "rare"
        batchProcessingLevel: String?, // "low", "medium", "high"
        proxyConfiguration: NSDictionary?,  // dictionary with "type", "address", "port", optional "username"/"password"
        additionalConfiguration: NSDictionary?
    ) -> Bool {
        var configuration = DatadogCore.Datadog.Configuration(
            clientToken: clientToken,
            env: environment,
            site: mapSite(site),
            service: service
        )
        // batchSize / uploadFrequency / batchProcessingLevel applied if non-nil via map helpers
        // additionalConfiguration applied via _internal_mutation
        DatadogCore.Datadog.verbosityLevel = mapVerbosity(verbosity)
        DatadogCore.Datadog.initialize(with: configuration, trackingConsent: mapTrackingConsent(trackingConsent))
        return true
    }
}
```

> **Note**: The Swift class is named `DdSdkNativeWrapper` internally but exported to Objective-C as `DatadogWrapper` via `@objc(DatadogWrapper)`.

### XCFramework Build Process

**Script**: `native-wrappers/ios/build.sh`

**Steps**:
1. Clean previous builds (`.build`, `.swiftpm`, `build/`)
2. Build for iOS device (arm64):
   ```bash
   swift build -c release \
     --triple arm64-apple-ios \
     --sdk $(xcrun --sdk iphoneos --show-sdk-path)
   ```
3. Build for iOS simulator (arm64 + x86_64):
   ```bash
   swift build -c release \
     --triple arm64-apple-ios-simulator \
     --sdk $(xcrun --sdk iphonesimulator --show-sdk-path)

   swift build -c release \
     --triple x86_64-apple-ios-simulator \
     --sdk $(xcrun --sdk iphonesimulator --show-sdk-path)
   ```
4. Create fat binary for simulator architectures:
   ```bash
   lipo -create \
     .build/arm64-apple-ios-simulator/release/libDatadogWrapper.dylib \
     .build/x86_64-apple-ios-simulator/release/libDatadogWrapper.dylib \
     -output simulator/libDatadogWrapper.dylib
   ```
5. Create framework structure for each architecture
6. Generate XCFramework:
   ```bash
   xcodebuild -create-xcframework \
     -framework device/DatadogWrapper.framework \
     -framework simulator/DatadogWrapper.framework \
     -output build/DatadogWrapper.xcframework
   ```
7. Copy XCFramework to bindings directory:
   ```bash
   cp -R build/DatadogWrapper.xcframework \
     ../../bindings/Datadog.iOS.Binding/NativeReference/
   ```

**Output**: `DatadogWrapper.xcframework` with structure:
```
DatadogWrapper.xcframework/
├── Info.plist
├── ios-arm64/
│   └── DatadogWrapper.framework/
│       ├── DatadogWrapper (binary)
│       └── Info.plist
└── ios-arm64_x86_64-simulator/
    └── DatadogWrapper.framework/
        ├── DatadogWrapper (binary)
        ├── Info.plist
        └── _CodeSignature/CodeResources
```

### iOS C# Binding

**Location**: `bindings/Datadog.iOS.Binding/`

**Technology**: Xamarin.iOS binding project

**Key Files**:
- `ApiDefinition.cs` - Interface definitions for native APIs
- `StructsAndEnums.cs` - Supporting types
- `Datadog.iOS.Binding.csproj` - Project file with NativeReference

**ApiDefinition.cs Structure**:
```csharp
using System;
using Foundation;
using ObjCRuntime;

namespace Datadog.iOS.Binding
{
    [BaseType(typeof(NSObject))]
    interface DatadogWrapper
    {
        [Static]
        [Export("initializeWithClientToken:environment:service:site:verbosity:")]
        bool Initialize(string clientToken, string environment, string service, string site, string verbosity);
    }

    [BaseType(typeof(NSObject))]
    interface DdLogs
    {
        [Static]
        [Export("enableLogs")]
        void EnableLogs();

        [Static]
        [Export("logDebug:")]
        void LogDebug(string message);

        [Static]
        [Export("logInfo:")]
        void LogInfo(string message);

        [Static]
        [Export("logWarn:")]
        void LogWarn(string message);

        [Static]
        [Export("logError:")]
        void LogError(string message);
    }
}
```

**Export Selector Mapping**:
- Swift: `initialize(clientToken:environment:service:site:verbosity:trackingConsent:batchSize:uploadFrequency:batchProcessingLevel:additionalConfiguration:)`
- Objective-C selector: `initializeWithClientToken:environment:service:site:verbosity:trackingConsent:batchSize:uploadFrequency:batchProcessingLevel:additionalConfiguration:`
- C#: `Initialize(string, string, string, string, string, string, string, string, string, NSDictionary)`

Pattern: First parameter name becomes method name, subsequent become part of selector.

**Project Configuration**:
```xml
<ItemGroup>
  <NativeReference Include="NativeReference\DatadogWrapper.xcframework">
    <Kind>Framework</Kind>
    <ForceLoad>True</ForceLoad>
    <SmartLink>True</SmartLink>
  </NativeReference>
</ItemGroup>
```

## Android Implementation

### Native Wrapper (Kotlin)

**Location**: `native-wrappers/android/datadogwrapper/`

**Technology Stack**:
- Kotlin 1.9+
- Gradle 8.10+
- dd-sdk-android (Maven dependencies, version defined in `versions.properties`)

**Key Files**:
```
datadogwrapper/
├── build.gradle.kts                 # Module configuration
└── src/main/kotlin/com/datadog/wrapper/
    ├── DatadogWrapper.kt            # SDK initialization
    ├── DdLogs.kt                    # Logging API
    └── DdTrace.kt                   # Tracing API
```

**build.gradle.kts**:
```kotlin
plugins {
    id("com.android.library")
    kotlin("android")
}

android {
    namespace = "com.datadog.wrapper"
    compileSdk = 34

    defaultConfig {
        minSdk = 23
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            proguardFiles("consumer-rules.pro")
        }
    }
}

dependencies {
    implementation("com.datadoghq:dd-sdk-android-core:<ANDROID_NATIVE_VERSION>")
    implementation("com.datadoghq:dd-sdk-android-logs:<ANDROID_NATIVE_VERSION>")
    implementation("com.datadoghq:dd-sdk-android-trace:<ANDROID_NATIVE_VERSION>")
    implementation("com.datadoghq:dd-sdk-android-rum:<ANDROID_NATIVE_VERSION>")
}
```

**JvmStatic Requirement**:

Kotlin companion object methods must use `@JvmStatic` to expose as static methods:

```kotlin
class DatadogWrapper {
    companion object {
        // Mapping helpers — extracted as testable pure functions
        @JvmStatic fun mapSite(site: String): DatadogSite = ...
        @JvmStatic fun mapTrackingConsent(consent: String): TrackingConsent = ...
        @JvmStatic fun mapVerbosity(verbosity: String): Int = ...  // returns Log.* constant
        @JvmStatic fun mapBatchSize(batchSize: String): BatchSize = ...
        @JvmStatic fun mapUploadFrequency(uploadFrequency: String): UploadFrequency = ...
        @JvmStatic fun mapBatchProcessingLevel(level: String): BatchProcessingLevel = ...
        @JvmStatic fun mapProxyConfiguration(config: Map<String, Any>?): Pair<Proxy, Authenticator?>? = ...

        @JvmStatic
        fun initialize(
            context: Context,
            clientToken: String,
            environment: String,
            service: String?,               // nullable — optional service name
            site: String = "us1",
            verbosity: String = "error",
            trackingConsent: String = "pending",  // "granted", "not_granted", "pending"
            batchSize: String? = null,      // "small", "medium", "large"
            uploadFrequency: String? = null,  // "frequent", "average", "rare"
            batchProcessingLevel: String? = null, // "low", "medium", "high"
            proxyConfiguration: Map<String, Any> = emptyMap(),  // map with "type", "address", "port", optional "username"/"password"
            additionalConfiguration: Map<String, Any> = emptyMap()
        ): Boolean {
            return try {
                val builder = Configuration.Builder(clientToken, environment, service)
                    .useSite(mapSite(site))

                // batchSize / uploadFrequency / batchProcessingLevel applied if non-nil via map helpers
                // additionalConfiguration passed to builder.setAdditionalConfiguration()
                // If additionalConfiguration["_dd.needsClearTextHttp"] == true,
                //   _InternalProxy.allowClearTextHttp(builder) is called
                Datadog.initialize(context, builder.build(), mapTrackingConsent(trackingConsent))
                Datadog.setVerbosity(mapVerbosity(verbosity))
                true
            } catch (e: Exception) {
                e.printStackTrace()
                false
            }
        }
    }
}
```

**Internal proxy support**:

When `additionalConfiguration["_dd.needsClearTextHttp"] == true`, the Android wrapper calls `_InternalProxy.allowClearTextHttp(builder)` to configure OkHttp for plain HTTP transport. This is intended only for integration testing against local mock intake servers — not for production use.

### AAR Build Process

**Command**: `./gradlew :datadogwrapper:assembleRelease`

**Output**: `datadogwrapper/build/outputs/aar/datadogwrapper-release.aar`

**AAR Structure**:
```
datadogwrapper-release.aar (ZIP archive)
├── AndroidManifest.xml
├── classes.jar                      # Compiled Kotlin code
├── R.txt                           # Resources
└── libs/                           # Transitive dependencies (embedded)
```

### Android C# Bindings

**Challenge**: dd-sdk-android has complex Maven dependency tree. Binding the wrapper AAR directly would also bind all transitive dependencies, causing duplicate type definitions.

**Solution**: Multi-project approach

**Projects** (in dependency order):
1. **Datadog.Android.Internal** - Binds `dd-sdk-android-internal` AAR
2. **Datadog.Android.Core** - Binds `dd-sdk-android-core` AAR
3. **Datadog.Android.Logs** - Binds `dd-sdk-android-logs` AAR
4. **Datadog.Android.Trace** - Binds `dd-sdk-android-trace` AAR (with `trace-api`, `trace-internal`, `jctools-core`, `re2j` as `Bind="false"` runtime deps)
5. **Datadog.Android.Rum** - Binds `dd-sdk-android-rum` AAR (with `metrics-performance`, `dd-sdk-android-ndk` as `Bind="false"` runtime deps)
6. **Datadog.Android.Binding** - Binds `datadogwrapper-release.aar`

**Key Pattern**: Core SDK bindings are **PackageReferences**, not ProjectReferences.

**Datadog.Android.Internal.csproj**:
```xml
<ItemGroup>
  <AndroidMavenLibrary Include="com.datadoghq:dd-sdk-android-internal" Version="<ANDROID_NATIVE_VERSION>" />
</ItemGroup>
```

**Datadog.Android.Core.csproj**:
```xml
<ItemGroup>
  <PackageReference Include="Datadog.Android.Internal" Version="0.2.0" />
  <AndroidMavenLibrary Include="com.datadoghq:dd-sdk-android-core" Version="<ANDROID_NATIVE_VERSION>" />
</ItemGroup>
```

**Datadog.Android.Binding.csproj**:
```xml
<ItemGroup>
  <!-- Binding references -->
  <PackageReference Include="Datadog.Android.Logs" Version="<SDK_VERSION>" />
  <PackageReference Include="Datadog.Android.Trace" Version="<SDK_VERSION>" />

  <!-- Wrapper AAR -->
  <AndroidLibrary Include="Jars\datadogwrapper-release.aar" />
</ItemGroup>
```

**Metadata.xml Transformations**:

Remove duplicate types from transitive dependencies:
```xml
<metadata>
  <!-- Rename package to .NET convention -->
  <attr path="/api/package[@name='com.datadog.wrapper']"
        name="managedName">Datadog.Android.Binding</attr>

  <!-- Remove dd-sdk-android packages (already bound separately) -->
  <remove-node path="/api/package[starts-with(@name, 'com.datadog.android')]" />
  <remove-node path="/api/package[starts-with(@name, 'com.lyft.kronos')]" />
</metadata>
```

### Generated C# Code

Android bindings auto-generate C# from Java/Kotlin bytecode.

**Example Output** (`obj/Release/net11.0-android/generated/src/Datadog.Android.Binding.DatadogWrapper.cs`):
```csharp
namespace Datadog.Android.Binding {

    [Register("com/datadog/wrapper/DatadogWrapper", DoNotGenerateAcw=true)]
    public sealed partial class DatadogWrapper : Java.Lang.Object {

        [Register("initialize",
                  "(Landroid/content/Context;Ljava/lang/String;Ljava/lang/String;Ljava/lang/String;Ljava/lang/String;Ljava/lang/String;)Z",
                  "")]
        public static unsafe bool Initialize(
            Android.Content.Context context,
            string clientToken,
            string environment,
            string service,
            string site,
            string verbosity)
        {
            // JNI marshaling implementation
        }
    }
}
```

## C# Intermediary Layer (Datadog.Maui)

**Location**: `bindings/Datadog.Maui/`

**Purpose**: Unified cross-platform API + NuGet package for .NET MAUI applications

**Key Files**:
```
Datadog.Maui/
├── Datadog.Maui.csproj      # Multi-target project (iOS + Android)
├── Configuration/              # Configuration namespace
│   ├── DdSdkConfiguration.cs   # Main configuration class
│   ├── FileBasedConfiguration.cs # JSON config parser (ParseJsonConfig)
│   ├── DdLogsConfiguration.cs  # Logs module configuration
│   ├── DdTraceConfiguration.cs # Trace module configuration
│   ├── TrackingConsent.cs      # Tracking consent enum
│   ├── BatchSize.cs            # Batch size enum
│   ├── BatchProcessingLevel.cs # Processing level enum
│   ├── UploadFrequency.cs      # Upload frequency enum
│   ├── DatadogSite.cs          # Datadog site enum
│   ├── SdkVerbosity.cs         # SDK verbosity enum
│   ├── ProxyConfiguration.cs   # Proxy configuration class
│   └── ProxyType.cs            # Proxy type enum (Http, Https, Socks)
├── DdSdk.cs                    # SDK initialization + SetTrackingConsent (wraps native DatadogWrapper)
├── DdLogs.cs                   # Logging API (wraps native DdLogs)
├── DdTrace.cs                  # Tracing API (wraps native DdTrace)
└── InternalLog.cs              # SDK-internal console logging
```

### DdSdkConfiguration

Configuration object passed to `DdSdk.Initialize()`. Located in `Datadog.Maui.Configuration` namespace:

```csharp
namespace Datadog.Maui.Configuration
{
    public class DdSdkConfiguration
    {
        // --- Required ---
        public required string ClientToken { get; set; }
        public required string Environment { get; set; }
        public TrackingConsent TrackingConsent { get; set; } = TrackingConsent.Granted;

        // --- Optional ---
        public Dictionary<string, object>? AdditionalConfiguration { get; set; }
        public BatchSize? BatchSize { get; set; }
        public ProxyConfiguration? ProxyConfiguration { get; set; }
        public BatchProcessingLevel? BatchProcessingLevel { get; set; }
        public string? Service { get; set; }
        public DatadogSite Site { get; set; } = DatadogSite.Us1;
        public UploadFrequency? UploadFrequency { get; set; }
        public string? Version { get; set; }
        public string? VersionSuffix { get; set; }
        public SdkVerbosity? Verbosity { get; set; }
        public List<FirstPartyHost>? FirstPartyHosts { get; set; }
    }

    public enum TrackingConsent { Granted, NotGranted, Pending }
    public enum BatchSize { Small, Medium, Large }
    public enum BatchProcessingLevel { Low, Medium, High }
    public enum UploadFrequency { Frequent, Average, Rare }
    public enum DatadogSite { Us1, Us3, Us5, Eu1, Ap1, Ap2, Us1Fed }
    public enum SdkVerbosity { DEBUG, INFO, WARN, ERROR }
}
```

**Required fields:**
- `ClientToken` - Your Datadog client token
- `Environment` - Environment name (e.g., "prod", "staging", "dev")
- `TrackingConsent` - User tracking consent (defaults to `Granted`)

**Optional fields:**
- `Service` - Service name for grouping logs/traces
- `Site` - Datadog site region (defaults to `Us1`)
- `BatchSize` - Size of data batches for uploads
- `BatchProcessingLevel` - CPU/memory trade-off for batch processing
- `UploadFrequency` - How often to upload data to Datadog
- `Version` - Application version string (injected as `_dd.version` in `additionalConfiguration`)
- `VersionSuffix` - Additional version identifier (injected as `_dd.version_suffix`)
- `Verbosity` - SDK logging level for debugging
- `AdditionalConfiguration` - Pass-through dictionary for platform-specific or internal keys
- `ProxyConfiguration` - Proxy configuration object (type, address, port, optional username/password)
- `FirstPartyHosts` - List of first-party hosts for distributed tracing. When RUM automatic resource tracking is enabled (the default), the C# `DdAutoResourceTracker` injects tracing headers directly into outgoing `HttpClient` requests whose host matches any configured entry (exact domain or subdomain), then attaches `_dd.trace_id`, `_dd.span_id`, and `_dd.rule_psr` to the corresponding RUM resource event. This mirrors the React Native JS-layer approach and works on both iOS and Android without requiring the native OkHttp `DatadogInterceptor` (which cannot be bound). On Android, `Configuration.Builder.setFirstPartyHostsWithHeaderType()` is still called at init for core-level configuration. On iOS, `urlSessionTracking` is configured WITH `firstPartyHostsTracing` even when C# auto-tracking is on — the native URLSession swizzler (`TracingURLSessionHandler`) explicitly skips headers already present on the request (`do not overwrite existing header`), so it leaves C#-injected trace IDs on HttpClient requests untouched while still injecting headers into native URLSession traffic from platform code or third-party dependencies.

**Reserved `AdditionalConfiguration` keys**:

| Key | Type | Purpose |
|-----|------|---------|
| `_dd.version` | `string` | Set automatically from `Version` field |
| `_dd.version_suffix` | `string` | Set automatically from `VersionSuffix` field |
| `_dd.needsClearTextHttp` | `bool` | Enable plain HTTP (Android only, for integration testing) |

`Version` and `VersionSuffix` are merged into `AdditionalConfiguration` by `BuildAdditionalConfiguration()` before the config is passed to the native layer. Any other keys in `AdditionalConfiguration` flow through unchanged.

### FileBasedConfiguration

Static class for parsing JSON configuration files into `DdSdkConfiguration` objects.

```csharp
public static class FileBasedConfiguration
{
    public static DdSdkConfiguration ParseJsonConfig(string json);
}
```

**JSON format**: PascalCase keys, C# enum names for enum values, flat structure:
```json
{
  "ClientToken": "pub-xxx",
  "Environment": "prod",
  "Site": "Eu1",
  "Service": "my-app",
  "TrackingConsent": "Granted",
  "Verbosity": "DEBUG",
  "BatchSize": "Medium",
  "UploadFrequency": "Average",
  "BatchProcessingLevel": "Medium",
  "Version": "0.0.1",
  "VersionSuffix": "-beta",
  "AdditionalConfiguration": { "_dd.needsClearTextHttp": true }
}
```

**Implementation**: Uses `System.Text.Json` with `JsonDocument` for manual property mapping (avoids issues with `required` properties in direct deserialization). Enum fields use `Enum.TryParse<T>(value, ignoreCase: true)`. Throws `ArgumentException` for missing required fields or invalid enum values.

### DdSdk

Wraps native `DatadogWrapper.Initialize()` with platform branching:

```csharp
public static bool Initialize(DdSdkConfiguration config);
```

**Initialization flow:**
1. Stores configuration and sets `InternalLog.Verbosity`
2. Converts all configuration enums to lowercase strings for the native bridge
3. Calls `BuildAdditionalConfiguration(additionalConfig, version, versionSuffix)` to merge `Version` and `VersionSuffix` into the additional config dictionary
4. Marshals the merged config to native platform:
   - **Android**: `IDictionary<string, Java.Lang.Object>` (values type-boxed)
   - **iOS**: `NSDictionary` (values via `NSObject.FromObject`)
5. Calls `NativeDatadogWrapper.Initialize(...)` with all parameters

**`BuildAdditionalConfiguration` helper** (internal, testable):

```csharp
internal static Dictionary<string, object>? BuildAdditionalConfiguration(
    Dictionary<string, object>? additionalConfiguration,
    string? version,
    string? versionSuffix)
```

- Copies `additionalConfiguration` (does not mutate source)
- Injects `_dd.version` if `version != null`
- Injects `_dd.version_suffix` if `versionSuffix != null`
- All other keys in `additionalConfiguration` flow through unchanged
- Returns `null` when all inputs are null

When `Verbosity` is `DEBUG`, the SDK logs all C# layer calls via `Console.WriteLine("[Datadog] ...")`. The native SDKs also use the verbosity to control their internal logging (iOS: `Datadog.verbosityLevel`, Android: `Datadog.setVerbosity()`).

### DdLogsConfiguration

Configuration object for the Logs module. Located in `Datadog.Maui.Configuration` namespace:

```csharp
namespace Datadog.Maui.Configuration
{
    public class DdLogsConfiguration
    {
        /// <summary>
        /// Optional custom endpoint URL for sending logs.
        /// If not specified, uses Datadog's default endpoint based on the configured site.
        /// </summary>
        public string? CustomEndpoint { get; set; }
    }
}
```

**Optional fields:**
- `CustomEndpoint` - Custom server URL for logs (e.g., for proxy or on-premises deployments)

### DdLogs

Wraps native `DdLogs` methods. Each method logs before delegating to native:

```csharp
public static void Enable(DdLogsConfiguration? configuration = null);
public static void Debug(string message);
public static void Info(string message);
public static void Warn(string message);
public static void Error(string message);
public static void LogWithAttributes(string level, string message, Dictionary<string, string> attributes);
```

`Enable()` accepts an optional `DdLogsConfiguration` to customize log upload behavior. If no configuration is provided, uses default Datadog endpoint.

`LogWithAttributes` handles type marshaling: on Android it passes `IDictionary<string, string>` directly; on iOS it converts to `NSDictionary<NSString, NSString>`.

### DdTraceConfiguration

Configuration object for the Trace module. Located in `Datadog.Maui.Configuration` namespace:

```csharp
namespace Datadog.Maui.Configuration
{
    public class DdTraceConfiguration
    {
        public string? CustomEndpoint { get; set; }
    }
}
```

### DdTrace

Wraps native `DdTrace` methods for manual span tracking with parent-child nesting:

```csharp
public static void Enable(DdTraceConfiguration? configuration = null);
public static string StartSpan(string operation, Dictionary<string, string> context, long timestampMs);
public static void FinishSpan(string spanId, Dictionary<string, string> context, long timestampMs);
```

`Enable()` accepts an optional `DdTraceConfiguration` to customize the trace upload endpoint.

`StartSpan` creates a new span and returns a unique span ID. If another span is currently active, the new span is automatically nested as a child. On iOS this uses `childOf` + `setActive()`; on Android it uses `tracer.activateSpan()` with scope tracking.

`FinishSpan` finishes the span identified by `spanId`, sets any additional context tags, and restores the previous active span for continued nesting.

Both `StartSpan` and `FinishSpan` are thread-safe (iOS: `objc_sync_enter`/`objc_sync_exit`, Android: `synchronized` blocks).

Type marshaling: on Android, `context` passes as `Map<String, String>` directly; on iOS it converts to `NSDictionary<NSString, NSString>`.

### Project Configuration

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFrameworks Condition="$([MSBuild]::VersionGreaterThanOrEquals('$(NETCoreSdkVersion)', '11.0'))">net11.0-ios;net11.0-android</TargetFrameworks>
    <TargetFrameworks Condition="!$([MSBuild]::VersionGreaterThanOrEquals('$(NETCoreSdkVersion)', '11.0'))">net9.0-ios;net9.0-android;net10.0-ios;net10.0-android</TargetFrameworks>
    <RootNamespace>Datadog.Maui</RootNamespace>
    <PackageId>Datadog.Maui</PackageId>
    <Version>0.0.1</Version>
  </PropertyGroup>

  <!-- iOS binding -->
  <ItemGroup Condition="$(TargetFramework.Contains('-ios'))">
    <PackageReference Include="Datadog.iOS.Binding" Version="<SDK_VERSION>" />
  </ItemGroup>

  <!-- Android binding + runtime dependencies -->
  <ItemGroup Condition="$(TargetFramework.Contains('-android'))">
    <PackageReference Include="Datadog.Android.Binding" Version="<SDK_VERSION>" />
    <!-- Kotlin, OkHttp, Gson, AndroidX dependencies -->
  </ItemGroup>
</Project>
```

**Consumer Usage**:
```xml
<!-- Consumer app only needs one package -->
<ItemGroup>
  <PackageReference Include="Datadog.Maui" Version="<SDK_VERSION>" />
</ItemGroup>
```

## Build System

### Root Build Script (`./build.sh`)

**Purpose**: Complete rebuild of all components in dependency order

**Execution Flow**:
```
1. iOS Native Wrapper
   └─> Swift Package Manager → XCFramework

2. Android Native Wrapper
   └─> Gradle → AAR

3. iOS C# Binding (dual-SDK: SDK 10 net9/net10 + SDK 11 net11 → merge-nupkgs.py)
   └─> dotnet build + pack + merge → NuGet (.nupkg)

4. Android C# Bindings (sequential; dual-SDK + merge-nupkgs.py per package)
   ├─> Datadog.Android.Internal → NuGet
   ├─> Datadog.Android.Core → NuGet
   ├─> Datadog.Android.Logs → NuGet
   ├─> Datadog.Android.Trace → NuGet
   ├─> Datadog.Android.Rum → NuGet
   ├─> Datadog.Android.SessionReplay → NuGet
   └─> Datadog.Android.Binding → NuGet

5. Meta-package (dual-SDK + merge-nupkgs.py)
   └─> Datadog.Maui → NuGet
```

**Output**: Multi-targeted (`net9.0-*`, `net10.0-*`, `net11.0-*`) NuGet packages in `./local-packages/`

### Example Build Script (`./example/build.sh`)

**Purpose**: Build and run example application

**Options**:
- `--ios` - Build for iOS (default)
- `--android` - Build for Android
- `--run` - Launch on simulator/emulator

**Internal Steps** (always runs):
1. Clean `bin/` and `obj/` directories
2. Clear NuGet global cache for `Datadog.*` packages
3. `dotnet restore`
4. `dotnet build -f net{9|10|11}.0-{platform} --no-restore` (defaults to `net11.0`; `--net10`/`--net9` invoke SDK `10.0.4xx`)
5. If `--run`: `dotnet build -t:Run -f net{9|10|11}.0-{platform} --no-restore`

## Local Development Workflow

### NuGet.Config

**Location**: Project root

**Purpose**: Configure local package source during development

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <add key="local-packages" value="./local-packages" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
```

### Package Version Management

**Current Strategy**: All packages share the version defined in `versions.properties` (`SDK_VERSION`)

**Incrementing Versions**: Use `./bump-version.sh <version>` to update all `.csproj` files, `versions.properties`, and `NATIVE_SDK_VERSIONS.md` in one pass.

**Bumping Native SDK Versions**: Use `./update-native-sdk.sh --ios <ver> --android <ver>`. This updates all native SDK references and runs `resolve-android-deps.sh` to synchronize Android transitive dependencies.

### Android Transitive Dependency Management

Android runtime dependencies (OkHttp, Gson, Kotlin stdlib, AndroidX) must be explicitly declared in `.csproj` files because the AAR format doesn't statically link them. The mapping between Maven artifacts and NuGet packages is tracked in `android-transitive-deps.json`.

**One provider per dependency.** A dependency that has a NuGet binding is declared as a `PackageReference` and nothing else. Declaring it *also* as an `AndroidMavenLibrary` packages the Maven jar's classes into our AAR, where they sit outside NuGet's version resolution — a consuming app that pulls a different version of the same library then fails dex-merge with a duplicate-class error it has no clean way to fix. Only dependencies with no NuGet binding are packaged as `AndroidMavenLibrary` — of the artifacts tracked in `android-transitive-deps.json`, that is currently just kronos. In `android-transitive-deps.json` this is the invariant that `maven_library_csproj` and `package_ref_csproj` are never both non-empty for the same artifact.

Other `AndroidMavenLibrary` entries exist outside that file and are unaffected by the invariant, because none of them has a NuGet binding to conflict with: the `com.datadoghq:*` artifacts are the native SDK itself, and `org.jctools:jctools-core` and `com.google.re2j:re2j` (Trace) and `androidx.metrics:metrics-performance` (RUM) are Maven-only. Should any of them ever gain a NuGet binding, it must be added to `android-transitive-deps.json` and moved to a `PackageReference`.

**`resolve-android-deps.sh`** resolves the Gradle dependency tree and:
- Auto-updates `AndroidMavenLibrary` Version attributes (these use Maven versions directly)
- Warns when NuGet `PackageReference` versions may need manual review
- Uses `nuget_covers_maven` to determine if the current NuGet package already satisfies the new Maven version (avoids false warnings)

**`verify-artifacts.sh --deps`** runs `resolve-android-deps.sh --check` to detect drift without modifying files.

**`verify-artifacts.sh --nuget`** enforces the one-provider invariant by inspecting the built AARs for classes belonging to NuGet-provided artifacts.

**iOS does not have this problem** — SPM statically links all transitive dependencies into the XCFramework at build time.

## API Surface (Current)

### Initialization

Two supported patterns, mutually exclusive but otherwise equivalent. See the README's `### Initialization` section for the user-facing description.

**Pattern 1 — Builder extensions** (recommended; lives in `Datadog.Maui.Hosting`):

```csharp
builder
    .UseMauiApp<App>()
    .UseDatadog(new DdSdkConfiguration { /* ... */ })
    .UseDatadogLogs()
    .UseDatadogTrace()
    .UseDatadogRum(new DdRumConfiguration { /* ... */ })
    .UseDatadogSessionReplay(new SessionReplayConfiguration { /* ... */ });
```

Implementation: each `Use*` extension calls the corresponding static `Initialize` / `Enable` synchronously. `UseDatadogRum` additionally calls `DdRum.EnableCore(config)` (native enable + error tracking) immediately, then registers a MAUI lifecycle event — `FinishedLaunching` on iOS, `OnApplicationCreating` on Android. When the event fires, the handler resolves `IApplication` from `IPlatformApplication.Services` (the DI container exposed via the native shim) and calls `DdRum.AttachAutoTrackers(application, config)` to wire up the view / action / resource trackers. Lifecycle-event attachment is preferred over forcing `App` construction inside `Build()` because the latter would run user code (`App` / `AppShell` constructors) before the platform shim has populated `MauiApplication.Current.Services` / `MauiUIApplicationDelegate.Current.Services`.

**Pattern 2 — Standalone calls**:

```csharp
using Datadog.Maui;
using Datadog.Maui.Configuration;

// In MauiProgram.cs — works on both iOS and Android
DdSdk.Initialize(new DdSdkConfiguration
{
    ClientToken = "pub...",
    Environment = "prod",
    TrackingConsent = TrackingConsent.Granted,  // required
    Service = "my-app",                         // optional
    Site = DatadogSite.Us1,                     // optional, defaults to Us1
    Verbosity = SdkVerbosity.DEBUG,             // optional: DEBUG enables Console.WriteLine logging + verbose native SDK
    BatchSize = BatchSize.Medium,               // optional
    UploadFrequency = UploadFrequency.Average,  // optional
    ProxyConfiguration = new ProxyConfiguration // optional
    {
        Type = ProxyType.Http,
        Address = "proxy.example.com",
        Port = 8080
    }
});

// Feature `Enable` calls then run from a page constructor (where Application.Current is set)
// so DdRum.Enable can attach its automatic page/action trackers.
```

`DdRum.Enable` composes `EnableCore` + `AttachAutoTrackers(Application.Current, config)`, with a `WARN` fallback if `Application.Current` is null (which surfaces the case where a caller is on Pattern 2 but invoking from a too-early call site).

### Tracking Consent

```csharp
// Update tracking consent at runtime (e.g., after user accepts a consent dialog)
DdSdk.SetTrackingConsent(TrackingConsent.Granted);
DdSdk.SetTrackingConsent(TrackingConsent.NotGranted);
DdSdk.SetTrackingConsent(TrackingConsent.Pending);
```

### Global Attributes

Global attributes are attached to all events sent by the SDK. They are stored both locally in a thread-safe `ConcurrentDictionary` and on the native SDK.

- `AddAttribute(string key, object value)` — Adds a global attribute. Overwrites if key exists. Supported value types: `string`, `int`, `long`, `double`, `bool`.
- `AddAttributes(Dictionary<string, object> attributes)` — Adds multiple global attributes at once.
- `RemoveAttribute(string key)` — Removes a global attribute by key. No-op if key doesn't exist.
- `RemoveAttributes(List<string> keys)` — Removes multiple global attributes at once.
- `GetAttributes()` — Returns a snapshot copy of all current global attributes.

**Native SDK mapping:**

| Platform | AddAttribute calls | RemoveAttribute calls |
|----------|---|---|
| Android | `NativeDatadogWrapper.addAttribute(key, value)` | `NativeDatadogWrapper.removeAttribute(key)` |
| iOS | `NativeDatadogWrapper.addAttribute(key, value)` | `NativeDatadogWrapper.removeAttribute(key)` |

### User Info

User information is attached to all events sent by the SDK. Stored locally and on the native SDK.

- `SetUserInfo(string id, string? name, string? email, Dictionary<string, object>? extraInfo)` — Sets user info. `id` is required.
- `AddUserExtraInfo(Dictionary<string, object> extraInfo)` — Merges extra attributes into the current user. No-op with warning if no user is set.
- `ClearUserInfo()` — Clears all user information.
- `GetUserInfo()` — Returns a snapshot copy of current user info, or null.

### Account Info

Account information is attached to all events sent by the SDK. Stored locally and on the native SDK.

- `SetAccountInfo(string id, string? name, Dictionary<string, object>? extraInfo)` — Sets account info. `id` is required. No `email` field (unlike UserInfo).
- `AddAccountExtraInfo(Dictionary<string, object> extraInfo)` — Merges extra attributes into the current account. No-op with warning if no account is set.
- `ClearAccountInfo()` — Clears all account information.
- `GetAccountInfo()` — Returns a snapshot copy of current account info, or null.

**Native SDK mapping:**

| Platform | SetUserInfo | AddUserExtraInfo | SetAccountInfo | AddAccountExtraInfo |
|----------|---|---|---|---|
| Android | `Datadog.setUserInfo(id, name, email, extraInfo)` | `Datadog.addUserProperties(extraInfo)` | `Datadog.setAccountInfo(id, name, extraInfo)` | `Datadog.addAccountExtraInfo(extraInfo)` |
| iOS | `Datadog.setUserInfo(id:name:email:extraInfo:)` | `Datadog.addUserExtraInfo(extraInfo)` | `Datadog.setAccountInfo(id:name:extraInfo:)` | `Datadog.addAccountExtraInfo(extraInfo)` |

### Logging

```csharp
using Datadog.Maui;
using Datadog.Maui.Configuration;

// Enable logs module with default configuration
DdLogs.Enable();

// Or enable with custom endpoint (e.g., for proxy or on-premises)
DdLogs.Enable(new DdLogsConfiguration
{
    CustomEndpoint = "https://logs-proxy.example.com/v1/input"
});

// Log at different levels
DdLogs.Debug("Debug message");
DdLogs.Info("Info message");
DdLogs.Warn("Warning message");
DdLogs.Error("Error message");

// Log with custom attributes
DdLogs.LogWithAttributes("info", "Order placed", new Dictionary<string, string>
{
    { "order_id", "12345" },
    { "user_tier", "premium" }
});
```

### Tracing

```csharp
using Datadog.Maui;
using Datadog.Maui.Configuration;

// Enable trace module
DdTrace.Enable(new DdTraceConfiguration
{
    CustomEndpoint = "https://traces-proxy.example.com/v1/input"  // optional
});

// Start a span
var spanId = DdTrace.StartSpan("operation.name",
    new Dictionary<string, string> { { "key", "value" } },
    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

// Start a nested child span (automatically linked)
var childId = DdTrace.StartSpan("child.operation",
    new Dictionary<string, string>(),
    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

// Finish spans in LIFO order
DdTrace.FinishSpan(childId, new Dictionary<string, string>(),
    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
DdTrace.FinishSpan(spanId, new Dictionary<string, string> { { "status", "ok" } },
    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
```

When `SdkVerbosity.DEBUG` is set, all calls are logged to the console and the native SDK uses verbose logging:
```
[Datadog] DdSdk.Initialize called with service=my-app, env=prod, site=us1
[Datadog] DdSdk.Initialize completed: True
[Datadog] DdLogs.Enable called
[Datadog] DdLogs.Enable completed
[Datadog] DdLogs.Info called: Info message
```

### RUM

```csharp
using Datadog.Maui;
using Datadog.Maui.Configuration;

// Enable RUM module
DdRum.Enable(new DdRumConfiguration
{
    ApplicationId = "your-rum-application-id",

    // Sampling
    SessionSampleRate = 100.0,
    TelemetrySampleRate = 20.0,
    ResourceTraceSampleRate = 20.0,

    // Tracking
    TrackFrustrations = true,
    TrackBackgroundEvents = false,
    NativeViewTracking = true,
    NativeInteractionTracking = true,
    TrackMemoryWarnings = false,              // iOS only
    NativeLongTaskThresholdMs = 200.0,

    // Platform-specific (optional)
    AppHangThreshold = 2.0,                   // iOS only, seconds
    TrackWatchdogTerminations = true,          // iOS only
    TrackNonFatalAnrs = true,                  // Android only

    // Vitals and endpoints
    VitalsUpdateFrequency = VitalsUpdateFrequency.Average,
    CustomEndpoint = null,                     // optional
});
```

### RUM Tracking API

The following methods are available on `DdRum` for manual RUM event tracking:

**Views:**
- `StartView(string key, string name, Dictionary<string, object>? context, long timestampMs)` — Start tracking a view
- `StopView(string key, Dictionary<string, object>? context, long timestampMs)` — Stop tracking a view

**Actions:**
- `AddAction(RumActionType type, string name, Dictionary<string, object>? context, long timestampMs)` — Add an instant action
- `StartAction(RumActionType type, string name, Dictionary<string, object>? context, long timestampMs)` — Start a continuous action
- `StopAction(RumActionType type, string name, Dictionary<string, object>? context, long timestampMs)` — Stop a continuous action

`RumActionType` enum: `Tap`, `Scroll`, `Swipe`, `Click`, `Back`, `Custom`

**Resources:**
- `StartResource(string key, RumResourceMethod method, string url, Dictionary<string, object>? context, long timestampMs)` — Start tracking a resource
- `StopResource(string key, int statusCode, RumResourceKind kind, long size, Dictionary<string, object>? context, long timestampMs)` — Stop tracking a resource. Size of -1 means unknown.

`RumResourceMethod` enum: `Get`, `Post`, `Put`, `Delete`, `Head`, `Patch`, `Connect`, `Trace`, `Options`
`RumResourceKind` enum: `Xhr`, `Native`, `Fetch`, `Document`, `Beacon`, `Image`, `Font`, `Css`, `Media`, `Js`, `Other`

**Timing:**
- `AddTiming(string name)` — Add a custom timing to the current view
- `AddViewLoadingTime(bool overwrite)` — Add view loading time

**View Attributes:**
- `AddViewAttribute(string key, object value)` — Add an attribute to the current view
- `RemoveViewAttribute(string key)` — Remove a view attribute
- `AddViewAttributes(Dictionary<string, object> attributes)` — Add multiple view attributes
- `RemoveViewAttributes(List<string> keys)` — Remove multiple view attributes

These calls apply to whichever view is active at call time. With automatic view tracking enabled, the recommended call site from page code is `OnNavigatedTo` (after `base.OnNavigatedTo(args)`) — `Application.PageAppearing` fires earlier in the lifecycle and triggers the SDK's `StartView`, so by `OnNavigatedTo` the destination view is the active one and the attribute is attached to it rather than the previous view.

**Operations:**
- `StartOperation(string name, string? operationKey, Dictionary<string, object>? attributes)` — Start tracking an operation
- `SucceedOperation(string name, string? operationKey, Dictionary<string, object>? attributes)` — Mark an operation as succeeded
- `FailOperation(string name, OperationFailure reason, string? operationKey, Dictionary<string, object>? attributes)` — Mark an operation as failed

`OperationFailure` enum: `Error`, `Abandoned`, `Other`

The `operationKey` parameter is optional and allows distinguishing multiple concurrent operations with the same name.

**Session:**
- `StopSession()` — Stop the current RUM session

**Errors:**
- `AddError(string message, RumErrorSource source, string stacktrace, Dictionary<string, object>? context, long timestampMs, string? fingerprint)` — Report an error from a stacktrace string (not symbolicated)
- `AddError(Exception exception, string? message, RumErrorSource source, Dictionary<string, object>? context, long timestampMs, string? fingerprint, StackTrace? stackTrace)` — Report a handled exception with the same stack text and `_dd.error.sdk_frames` as crash tracking, as a non-crash (`_dd.error.handler: "DdRum.AddError"`). `message` defaults to the exception's message and `source` to `Source`. `stackTrace` replaces the outer exception's frames; when it's not set and the exception was never thrown, the caller's stack is used

`RumErrorSource` enum: `Network`, `Source`, `Console`, `Webview`, `Custom`

All methods that accept `context` and `timestampMs` use defaults of empty dictionary and 0 (current time) respectively.

### Automatic View, Action, and Resource Tracking

The SDK automatically tracks MAUI page navigations and user interactions when enabled (default: on).

**Architecture:**
- View tracking: subscribes to `Application.PageAppearing` (a single app-level event raised for any page appearing — Shell route changes, `Navigation.PushAsync`, modals) and calls `StartView`. Window-level `Resumed`/`Stopped` events drive view restart/stop on background/foreground transitions and are wired via `Application.DescendantAdded`.
  - View name resolution priority: `ViewNamePredicate` (if non-null) → `[DdView]` attribute on the page class → resolved Shell destination route → page class name.
  - `[DdView("Name")]` is a `DdViewAttribute` in the `Datadog.Maui` namespace. It can be applied to any `ContentPage` subclass to assign a fixed RUM view name, independent of Shell routing or class name.
  - Shell route resolution: when the appearing page is `Shell.Current.CurrentPage`, the destination route is computed in `Shell.Navigating` by resolving the (possibly relative) `Target.Location` (`..`, `../Other`, `DetailPage`) against the last `Shell.Navigated` location, so the name is correct even though `CurrentState.Location` lags `PageAppearing` by one nav step. Internal MAUI-generated routes (`D_FAULT_*`, `IMPL_*`, used for `PushAsync` inside Shell) are filtered out — those views fall back to the page class name. Non-Shell pages also use the page class name.
- Action tracking: per-control event binders for Button, ImageButton, Switch, CheckBox, RadioButton, Picker, Stepper, DatePicker, TapGestureRecognizer, SwipeGestureRecognizer. Hooked via `Application.DescendantAdded` / `DescendantRemoved`.
  - Button and ImageButton fire `AddAction` from `Pressed` (not `Clicked`). Pressed runs before any user-attached `Clicked` handler, so the native call happens before a `Clicked`-driven navigation can shift the active view. Trade-off: an abandoned press (drag-off before release) is recorded as a tap.
  - Tap and Swipe gestures still fire on completion (`Tapped` / `Swiped`); navigation triggered from those handlers is bucketed under the destination view rather than the source view. Documented limitation.
- Resource tracking: `DiagnosticListener` subscription to `HttpHandlerDiagnosticListener` intercepts all HttpClient requests. That listener only exists when the `HttpActivityPropagationSupport` feature switch is on; the .NET for Android SDK turns it off for every build and the .NET for iOS SDK for optimized builds, and the trimmer removes the code behind it. `buildTransitive/Datadog.Maui.props` defaults it to `true` (it must be a `.props`: the platform SDKs only set it while it's empty, and a `.targets` import comes too late); apps can still set it to `false` in their `.csproj`. Derives resource kind from Content-Type header. Adds `x-datadog-tracked-by: maui` header to prevent iOS native URLSession swizzler from creating a duplicate RUM resource. For requests whose host matches a configured `FirstPartyHost`, injects distributed tracing headers (`x-datadog-trace-id`, `traceparent`, `b3`, etc.) before the request leaves the device, and attaches `_dd.trace_id`, `_dd.span_id`, and `_dd.rule_psr` to the corresponding `StopResource` call. Sampling uses a Knuth-factor algorithm seeded by the current RUM session ID (`DdRum.GetCurrentSessionId()`), falling back to the trace ID's low bits when the session ID is unavailable.
- Relies on implicit view stop (new `StartView` auto-stops previous on the native SDK)
- 10ms debounce on action tracking to prevent duplicate events

**Configuration:**

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `AutomaticViewTracking` | `bool` | `true` | Track MAUI page navigations as RUM views |
| `AutomaticActionTracking` | `bool` | `true` | Track user interactions as RUM actions |
| `ViewNamePredicate` | `Func<Page, string?>?` | `null` | Custom view name resolution |
| `ViewTrackingPredicate` | `Func<Page, bool>?` | `null` | Filter which pages are tracked |
| `ActionEventMapper` | `Func<DdRumActionEvent, DdRumActionEvent?>?` | `null` | Filter/modify/drop actions before sending |
| `AutomaticResourceTracking` | `bool` | `true` | Track HTTP requests as RUM resources |
| `ResourceEventMapper` | `Func<DdRumResourceEvent, DdRumResourceEvent?>?` | `null` | Filter/modify/drop resources before sending |

## Known Limitations

### Current Limitations

1. **Logs,traces and RUM configuration**
   - RUM tracking API (views, actions, resources) not yet implemented
   - Traces module in review, Crash Reporting planned
   - Event mappers (error, resource, action) accepted but not wired to native

4. **No session management**
   - Session IDs not unified across modules
   - Planned for Phase 3+

5. **iOS and Android only**
   - No macOS, Windows support (platform bindings don't exist)
   - Mac Catalyst possible future addition

7. **Fixed site configuration**
   - Site must be specified at initialization
   - No runtime site switching

### Technical Constraints

1. **XCFramework size**
   - iOS XCFramework ~11MB (includes dd-sdk-ios)
   - Includes both device + simulator architectures
   - App store submissions use device-only slice

2. **Android APK size**
   - dd-sdk-android dependencies add ~2-3MB
   - R8/ProGuard minification reduces impact

3. **Minimum OS versions**
   - iOS: 15.0+ (dd-sdk-ios requirement, raised in dd-sdk-ios 3.17.0)
   - Android: API 23+ on .NET 9 / .NET 10 (`dd-sdk-android` requirement); API 24+ on .NET 11 (.NET 11 Android minimum)

## Roadmap

### Phase 2: Core SDK Configuration (Complete)
- ✅ Full `DdSdkConfiguration` object (TrackingConsent, BatchSize, UploadFrequency, BatchProcessingLevel, Site, Service, Version, VersionSuffix, Verbosity, AdditionalConfiguration, ProxyConfiguration)
- ✅ `_dd.needsClearTextHttp` internal key via `AdditionalConfiguration`
- ✅ `BuildAdditionalConfiguration` helper with version/suffix injection
- ✅ Unit tests at all three layers (iOS XCTest, Android JUnit/MockK, C# xUnit)
- ✅ Example app uses full configuration object

### Phase 3: RUM Configuration & Enablement (In Progress)
- ✅ `DdRumConfiguration` with all RUM parameters
- ✅ `DdRum.Enable()` wired to native iOS and Android
- ✅ Native crash reporting (iOS: CrashReporting, Android: JVM crash handler + NdkCrashReports)
- ✅ First-party hosts configuration (`DdSdkConfiguration.FirstPartyHosts`)
- ✅ Vitals, view tracking, interaction tracking, long tasks configuration
- ✅ Unit tests at all three layers
- ✅ `DdRum.AddError()` for manual error reporting
- ✅ Automatic C# error tracking (`DdRumErrorTracking`) — RUM-15107
- ✅ `NativeCrashReportEnabled` moved to `DdSdkConfiguration` (core-level initialization)
- ✅ `ErrorEventMapper` on `DdRumConfiguration` for modifying/dropping C# error events
- 🔲 RUM tracking API (views, actions, resources) — RUM-15184

### Phase 4: Error & Crash Reporting (Complete)
- ✅ Native crash reporting (iOS: CrashReporting, Android: JVM crash handler + NdkCrashReports) via `DdSdkConfiguration.NativeCrashReportEnabled`
- ✅ C# error tracking: `AppDomain.UnhandledException` and `TaskScheduler.UnobservedTaskException` handlers, plus a Java uncaught exception handler on Android, installed in front of the JVM crash handler, so uncaught C# crashes reach RUM before the JVM crash handler's copy (which RUM then drops as a duplicate)
- ✅ With `NativeCrashReportEnabled` off, Android Java crashes that never passed through managed code are skipped (`DdRumErrorTracking.IsSkippedPlatformCrash`)
- ✅ Manual error reporting via `DdRum.AddError(message, source, stacktrace, context, timestampMs, fingerprint)`
- ✅ Handled exceptions via `DdRum.AddError(exception, …)`, symbolicated like crashes (dd-sdk-maui#98)
- ✅ Error context includes `_dd.error.source_type: "maui"`, `_dd.error.is_crash`, and `_dd.error.handler`
- ✅ `ErrorEventMapper` for modifying or dropping error events before they are sent
- ✅ On Android, `JavaProxyThrowable` unwrapping to extract original C# exception details

### Phase 5: Tracing & APM (Complete)
- ✅ Manual span creation with `DdTrace.StartSpan` / `FinishSpan`
- ✅ Parent-child span nesting (iOS: `childOf` + `setActive()`, Android: `activateSpan` + scope)
- ✅ Thread-safe span state management
- ✅ Custom endpoint configuration
- ✅ Unit tests at all three layers
- ✅ Distributed tracing header injection via C# `DdAutoResourceTracker` (iOS + Android)
- ✅ RUM-to-APM correlation: `_dd.trace_id` / `_dd.span_id` attached to RUM resource events
- ✅ Knuth-factor sampler seeded by RUM session ID for consistent per-session sampling
- ✅ Subdomain-aware first-party host matching (matches `api.example.com` when `Match = "example.com"`)
- ✅ All four propagation formats: Datadog, W3C TraceContext, B3, B3Multi
- 🔲 `baggage` header injection (RUM session ID, user ID, account ID) for Datadog/W3C requests — requires `DdRum.GetCurrentSessionId()` to be wired to user/account info as well

### Phase 6: Advanced Features (Planned)
- Global context attributes
- User identification
- Feature flags integration

### Phase 7: Testing & Polish (Planned)
- Integration tests
- Performance benchmarks
- Documentation finalization

## Testing Strategy

### Unit Tests

Run with `check.sh`:

```bash
./check.sh               # All test suites
./check.sh --maui        # C# xUnit tests only
./check.sh --ios         # Swift XCTest tests only
./check.sh --android     # Kotlin JUnit + MockK tests only
```

**Coverage per layer:**

| Layer | Framework | Key test files |
|-------|-----------|---------------|
| iOS native | XCTest | `DatadogWrapperTests.swift`, `DdLogsTests.swift`, `DdTraceTests.swift` |
| Android native | JUnit + MockK | `DatadogWrapperTest.kt`, `DdLogsTest.kt`, `DdTraceTest.kt` |
| C# intermediary | xUnit | `DdSdkConfigurationTests.cs`, `FileBasedConfigurationTests.cs`, `DdSdkConversionTests.cs`, `InternalLogTests.cs`, `DdLogsConfigurationTests.cs`, `DdTraceConfigurationTests.cs` |

**C# test approach**: `DdSdk.INativeBridge` is a nested interface with an `internal static testBridge` field. `MockNativeSdkBridge` implements it and captures all parameters, enabling assertions without platform compilation.

**iOS test approach**: Mapping helpers are tested directly as pure functions. Integration tests call `DdSdkNativeWrapper.initialize()` and verify state via `Datadog.isInitialized()` and `Datadog.verbosityLevel`. Teardown uses `Datadog.stopInstance()`.

**Android test approach**: Mapping helpers are tested directly as pure functions. Integration tests use `mockkStatic(Datadog::class)` to mock `Datadog.initialize` and `Datadog.setVerbosity`, then `verify` that correct enum values and log levels were passed.

### Manual Validation

```bash
# Build bindings
./build.sh

# Test iOS
cd example && ./build.sh --ios --run
# Check Datadog Logs Explorer: service:datadog-maui-test env:dev

# Test Android
./build.sh --android --run
# Check Datadog Logs Explorer: service:datadog-maui-test env:dev
```

### Future Testing (Phase 7)

- Integration tests with mock Datadog backend (using `_dd.needsClearTextHttp` + custom endpoint)
- E2E tests on real devices
- Performance benchmarks
- Memory leak detection

## Contributing

See `CONTRIBUTING.md` for:
- Development environment setup
- Build instructions
- Testing procedures
- Pull request guidelines

## Versioning

**Current**: Defined in `versions.properties` (`SDK_VERSION`)

**Strategy**: Semantic Versioning (SemVer)
- Major: Breaking API changes
- Minor: New features (backward compatible)
- Patch: Bug fixes

**Pre-release**: Alpha/Beta tags during development
- Example: `1.1.0-alpha.1`, `1.1.0-beta.2`

## License

[License information to be added]

## References

- [dd-sdk-ios](https://github.com/DataDog/dd-sdk-ios) - Native iOS SDK
- [dd-sdk-android](https://github.com/DataDog/dd-sdk-android) - Native Android SDK
- [Datadog Documentation](https://docs.datadoghq.com/mobile/)
- [.NET MAUI Documentation](https://learn.microsoft.com/en-us/dotnet/maui/)
- [Xamarin.iOS Binding Documentation](https://learn.microsoft.com/en-us/xamarin/ios/platform/binding-objective-c/)
- [Android Java Binding Documentation](https://learn.microsoft.com/en-us/xamarin/android/platform/binding-java-library/)
