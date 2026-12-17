# .NET 11 Upgrade Architecture & Record — Datadog SDK for .NET MAUI

> **Status**: Implemented in PR #114  
> **Base branch**: `develop`  
> **Scope**: Added `net11.0-ios` and `net11.0-android` across all bindings, `Datadog.Maui`, unit tests, the example app, local scripts, CI pipelines, and documentation — **while retaining full `.NET 9` and `.NET 10` support**.

---

## 1. Target Matrix

Every published package now ships all three major .NET bands (`.NET 9`, `.NET 10`, and `.NET 11`):

| Layer | Projects | Target Frameworks | Min OS Platform |
|---|---|---|---|
| Meta-package | `Datadog.Maui` | `net9.0-ios`; `net9.0-android`; `net10.0-ios`; `net10.0-android`; `net11.0-ios`; `net11.0-android` | iOS `15.0`; Android `23.0` (net9/net10), `24.0` (net11) |
| iOS binding | `Datadog.iOS.Binding` | `net9.0-ios`; `net10.0-ios`; `net11.0-ios` | iOS `15.0` |
| Android bindings (7) | `Datadog.Android.{Internal,Core,Logs,Trace,Rum,SessionReplay,Binding}` | `net9.0-android`; `net10.0-android`; `net11.0-android` | Android `23.0` (net9/net10), `24.0` (net11) |
| C# unit tests | `Datadog.Maui.Tests`, `Datadog.Maui.Tests.Fixtures.CrossAssembly` | `net9.0`; `net10.0`; `net11.0` | N/A (host runtime) |
| Example app | `example/example.csproj` | `net11.0-android`; `net11.0-ios`; `net10.0-android`; `net10.0-ios`; `net9.0-android`; `net9.0-ios` | iOS `15.0`; Android `23.0` (net9/net10), `24.0` (net11) |
| Build-time tool & its tests | `DebugIdManifestGenerator`, `DebugIdManifestGenerator.Tests` | `net9.0` (unchanged, `RollForward=LatestMajor`) | N/A |

**Why `DebugIdManifestGenerator` stays on `net9.0`**: It is a precompiled console binary shipped under `buildTransitive/tools/DebugIdManifestGenerator/` and invoked at consuming-app build time via `dotnet exec`. Keeping it on `net9.0` with `<RollForward>LatestMajor</RollForward>` lets it run on machines that only have `.NET 9`, only `.NET 10`, or only `.NET 11` installed.

---

## 2. Why a Dual-SDK Build + `.nupkg` Merge Is Required

Before `.NET 11`, a single `.NET 10` SDK with its `maui` workload built and packed `net9.0-*` and `net10.0-*` in one pass. Trial builds against the GA `.NET 11` SDK proved that a single SDK cannot build all three mobile bands:

### 2.1 Workload Band Contents

| SDK / Workload Band | iOS SDK Packs | Android SDK Packs | MAUI SDK Packs |
|---|---|---|---|
| **SDK `11.0.101`** (`11.0.100` band) | `Microsoft.iOS.Sdk.net11.0_27.2` (`27.2.11078`, Xcode 27.2)<br>`Microsoft.iOS.Sdk.net10.0_26.0` (`26.0.11017`, Xcode 26.0) | `Microsoft.Android.Sdk` `37.2.65` (`net11.0-android`, API 37.0)<br>`Microsoft.Android.Sdk` `36.1.135` (`net10.0-android`, API 36.0) | `Microsoft.Maui.Sdk` `11.0.0`<br>`Microsoft.Maui.Sdk` `10.0.110` |
| **SDK `10.0.405`** (`10.0.400` band) | `Microsoft.iOS.Sdk.net10.0_27.3` (`27.3.10074`, Xcode 27.3)<br>`Microsoft.iOS.Sdk.net10.0_26.0` (`26.0.11017`, Xcode 26.0)<br>`Microsoft.iOS.Sdk.net9.0_26.5` (`26.5.9004`, Xcode 26.5) | `Microsoft.Android.Sdk` `36.1.135` (`net10.0-android`, API 36.0)<br>`Microsoft.Android.Sdk` `35.0.105` (`net9.0-android`, API 35.0) | `Microsoft.Maui.Sdk` `10.0.110`<br>`Microsoft.Maui.Sdk` `9.0.120` |

### 2.2 Observed Constraints from Trial Builds

1. **SDK `11.0.1xx` cannot restore or build `net9.0-ios` / `net9.0-android`**: `.NET 9` mobile workload packs are omitted from the `11.0.100` workload band. Any project whose evaluated `<TargetFrameworks>` includes `net9.0-ios` or `net9.0-android` fails restore immediately with `error NETSDK1202`, and `-p:CheckEolWorkloads=false` fails with `NETSDK1135` (iOS `TargetPlatformVersion=1.0`) or `NU1202` (Android `TargetPlatformVersion=21.0`).
2. **SDK `10.0.4xx` cannot restore `net11.0-*`**: Any project whose evaluated `<TargetFrameworks>` includes `net11.0-*` fails restore under SDK 10 with `error NETSDK1139`. Passing `-p:TargetFramework=...` (singular) does not override `<TargetFrameworks>` (plural) during restore.
3. **Xcode 27.2 compatibility**: SDK 11's `net10.0` iOS pack is pinned to Xcode 26.0, whereas SDK `10.0.4xx` provides Xcode 27.x-era `net10.0-ios` packs. Routing both `net9.0-*` and `net10.0-*` through SDK `10.0.4xx` avoids that mismatch.

---

## 3. Implemented Architecture

### 3.1 SDK Pinning and SDK-Conditioned `<TargetFrameworks>`

- **Root `global.json`**: Pins `{"sdk":{"version":"11.0.100","rollForward":"latestFeature","allowPrerelease":false}}`. Default `dotnet` commands in the repo resolve to `11.0.1xx`.
- **SDK 10 invocation helper (`run_dotnet_sdk10`)**: Used consistently across `build.sh`, `setup.sh`, `example/build.sh`, `example/publish.sh`, `example/verify-pdb-strip.sh`, and `.github/workflows/publish.yml`. Creates a temporary directory with:
  ```json
  {
    "sdk": {
      "version": "10.0.400",
      "rollForward": "latestFeature",
      "allowPrerelease": false
    }
  }
  ```
  and executes `(cd "$SDK10_DIR" && dotnet "$@")` with explicit project paths, cleaned up via `trap`, without ever mutating the repo's `global.json`. Pinning `10.0.400` with `rollForward: latestFeature` ensures a `10.0.4xx` SDK is selected and refuses older `10.0.1xx` bands.
- **Mobile `.csproj` files** (all 9 binding/meta-package projects + `example/example.csproj`): Condition `<TargetFrameworks>` on `$([MSBuild]::VersionGreaterThanOrEquals('$(NETCoreSdkVersion)', '11.0'))` so SDK 11 evaluates `net11.0-*` and SDK `10.0.4xx` evaluates `net9.0-*;net10.0-*`.
- **Desktop test projects** (`Datadog.Maui.Tests`, `Datadog.Maui.Tests.Fixtures.CrossAssembly`): Unconditionally target `net9.0;net10.0;net11.0` because SDK 11 builds and runs all three directly (with `.NET 9` and `.NET 10` runtimes installed).

### 3.2 Package Merging (`merge-nupkgs.py`)

For `Datadog.iOS.Binding`, each of the 6 `ANDROID_DEPS`, `Datadog.Android.Binding`, and `Datadog.Maui`, `build.sh`:
1. Cleans `bin/` and `obj/`.
2. Builds and packs `net9.0-*` + `net10.0-*` under SDK `10.0.4xx` (keeping sequential `for TFM in net9.0-android net10.0-android` for Maven cache lock safety).
3. Cleans `obj/` (preserving `bin/Release/net{9,10}.0-android` for `ProjectReference`s) and builds + packs `net11.0-*` under SDK `11.0.1xx`.
4. Merges both `.nupkg` archives immediately into `local-packages/<Pkg>.<SDK_VERSION>.nupkg` via `merge-nupkgs.py`, combining TFM-scoped entries (`lib/`, `buildTransitive/net*/`, `build/net*/`), `<dependencies><group>` elements in `.nuspec`, and `[Content_Types].xml` extensions so downstream packages restore all 3 TFMs cleanly.

---

## 4. Platform-Specific Findings Resolved During Implementation

1. **Android minimum API 24.0 on `.NET 11`**: All 7 Android bindings, `Datadog.Maui`, and `example/example.csproj` condition `<SupportedOSPlatformVersion>` to `24.0` for `net11.0-android` and `23.0` for `net9.0-android` / `net10.0-android`. Writing `24.0` (two-part) avoids 530+ Roslyn `CA1416`/`CA1418` warnings.
2. **Gradle 8.5 for JDK 21**: `Microsoft.Android.Sdk 37.2.65` raises `MinimumSupportedJavaVersion` to `21.0`, which breaks Gradle `8.4`. Bumped `native-wrappers/android/gradle/wrapper/gradle-wrapper.properties:3` to `gradle-8.5-bin.zip` (leaving AGP `8.2.0` and Kotlin `1.9.0` untouched); `./gradlew :datadogwrapper:assembleRelease :datadogwrapper:test` passes on JDK 21.
3. **Android binding generator (`Datadog.Android.Trace/Transforms/Metadata.xml`)**: Under `Microsoft.Android.Sdk 37.2.65`, `class-parse` receives `Bind="false"` AARs (`dd-sdk-android-trace-api`) as `ReferenceJars`, exposing internal/extension types referencing unbound `Com.Datadog.Android.Trace.Api.*`. Removed `com.datadog.android.trace.internal`, `com.datadog.android.trace.internal.net`, `DatadogTracing`, `GlobalDatadogTracer`, `SpanExtKt`, and `InternalCoreWriterProvider` in `Metadata.xml`. Because `Metadata.xml` applies across all three TFMs (`net9.0-android`, `net10.0-android`, `net11.0-android`), these internal/extension trace types (none of which are part of the public `Datadog.Maui` API) are removed uniformly.
4. **`Datadog.Maui` Android runtime dependency alignment on `net11.0-android`**: Conditioned `Xamarin.Kotlin.StdLib`/`Reflect` (`2.4.0.1`), `GoogleGson` (`2.14.0.1`), `Xamarin.AndroidX.Annotation` (`1.10.0.1`), and `Xamarin.AndroidX.Collection`/`Ktx` (`1.6.0.1`) on `net11.0-android` in `Datadog.Maui.csproj` to match `Microsoft.Maui.Controls 11.0.0`, preserving `2.2.0.1` / `2.13.1.1` / `1.9.1.5` / `1.5.0.3` on `net9.0-android` and `net10.0-android`. These `net11.0-android` bumps are delivered by the `Datadog.Maui` meta-package, while the individual Android binding `.csproj` files keep their single `android-transitive-deps.json`-tracked versions.
5. **NuGet `NU1012` on `Datadog.Android.Binding` `buildTransitive` paths**: `Microsoft.NET.Sdk 11` rejects TFM folders without a platform version in `PackagePath`. Updated `Datadog.Android.Binding.csproj` to pack `buildTransitive/net11.0-android24.0/` (SDK 11 pass) and `buildTransitive/net9.0-android23.0/` + `buildTransitive/net10.0-android23.0/` (SDK 10 pass), eliminating trailing double slashes and satisfying `NU1012`.
6. **iOS 27 `UIScene` lifecycle requirement (`MT7199`)**: `Microsoft.iOS.Sdk 27.2` requires a `UIApplicationSceneManifest` in `Info.plist` and a `MauiUISceneDelegate` subclass. Added `UIApplicationSceneManifest` to `example/Platforms/iOS/Info.plist` and `example/Platforms/iOS/SceneDelegate.cs` (compatible with `.NET 9`, `.NET 10`, and `.NET 11`).
7. **iOS `verify-pdb-strip.sh` ad-hoc signing (`MT7139`)**: `Microsoft.iOS.Sdk 27.2` rejects `CodesignKey=-` without a provisioning profile when implicit entitlements are evaluated. Switching to `-p:EnableCodeSigning=false` allows unattended CI verification on `net11.0-ios`, confirming CoreCLR Debug device publishes still bundle Portable PDBs when unstripped and strip them cleanly under `DatadogUploadSymbols=true`.
8. **`dotnet format` under `.NET 11`**: Updated `build.sh` and `.gitlab-ci.yml` (`verify:lint`) to pass `--exclude "**/obj/**"` so generated Android binding sources under `obj/` are skipped, and normalized `bindings/Datadog.iOS.Binding/StructsAndEnums.cs` to LF.
9. **CoreCLR symbol targets (`SYMBOLS.md`)**: On `.NET 11`, CoreCLR replaces Mono on both platforms. `DatadogUploadAndroidNativeSymbols` (Mono AOT `libaot-*.dll.so`) and `datadog.buildId` apply to `.NET 9`/`.NET 10` Mono builds only; `.NET 11` Android Release publishes generate `mapping.txt` and `dd_debug_ids.json` and upload R8 mappings by service + version.

---

## 5. Toolchain & CI Requirements

- **Local development (`./setup.sh`)**: `.NET 11` SDK (`11.0.1xx`) + `maui` workload, `.NET 10` SDK (`10.0.4xx`) + `maui` workload, `.NET 9` runtime, macOS 26.6+, Xcode 27.2+, JDK 21+, and Android SDK `platforms;android-35`, `platforms;android-36`, `platforms;android-37.0`, `build-tools;37.0.0`.
- **GitHub Actions (`.github/workflows/publish.yml`)**: Provisions `9.x`, `10.x` (verifying `10.0.4xx`), and `11.x`; installs `maui` workloads under both SDK 11 and SDK `10.0.4xx`; verifies JDK 21+ and Android API 35/36/37.0 before running `./prepare-release.sh`.
- **GitLab CI (`.gitlab-ci.yml`)**: Keeps default jobs (now exercising `.NET 11`) and existing `.NET 9` jobs, and adds explicit `.NET 10` jobs (`test:maui-net10`, `build:example-ios-net10`, `build:example-android-net10`). Both `build:example-ios-net10` and `build:example-ios-net9` select their workload-matching Xcode via `DEVELOPER_DIR` when present alongside the default Xcode 27.2 installation: `Microsoft.iOS.Sdk.net10.0_27.3` (`27.3.10074` under SDK `10.0.405`) requires Xcode 27.3, and `Microsoft.iOS.Sdk.net9.0_26.5` (`26.5.9004`) requires Xcode 26.5. (Library binding builds in `./build.sh` do not enforce the app-level Xcode check and pack all three iOS TFMs under Xcode 27.2.)

---

## 6. Validation Matrix

| Check | Command | Verified Outcome |
|---|---|---|
| Full dual-SDK build & merge | `./build.sh` | Exited `0`; all 9 `.nupkg`s produced in `local-packages/` with `net9.0-*`, `net10.0-*`, and `net11.0-*` |
| Artifact & TFM verification | `./verify-artifacts.sh` | Exited `0` (NuGet TFM/nuspec/`buildTransitive` checks, no embedded NuGet classes, ProGuard rules, dependency alignment) |
| Format check | `./build.sh --check-format` | Exited `0` under SDK `11.0.101` |
| Unit tests (`.NET 11` + Swift + Kotlin) | `./check.sh` | Exited `0` (364 `net11.0` xUnit + 218 `DebugIdManifestGenerator.Tests` + iOS XCTest + Android JUnit on Gradle 8.5 / JDK 21) |
| Unit tests (`.NET 10` & `.NET 9`) | `./check.sh --maui --net10` & `--net9` | 364/364 passed on both `net10.0` and `net9.0` |
| Example app (`.NET 11` iOS + Android) | `cd example && ./build.sh --ios && ./build.sh --android` | Both built cleanly (`0 Warning(s), 0 Error(s)`) |
| Example app (`.NET 10` & `.NET 9` Android) | `cd example && ./build.sh --android --net10 && ./build.sh --android --net9` | Both built cleanly |
| Example app (`.NET 11` Release R8) | `cd example && ./publish.sh --android --no-upload` | Built APK, `mapping.txt` (Datadog & `JavaThrower` preserved), and `dd_debug_ids.json` |
| iOS PDB strip guard (`.NET 11`) | `cd example && ./verify-pdb-strip.sh` | Exited `0` across all 3 cases (0 PDBs stripped; 2 PDBs kept with opt-out and default) |
