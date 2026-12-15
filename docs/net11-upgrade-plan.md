# .NET 11 Upgrade Plan — Datadog SDK for .NET MAUI

> **Status**: Proposed plan (Piece 1 of 5)  
> **Base branch**: `develop`  
> **Goal**: Add `net11.0-ios` and `net11.0-android` support across all bindings, the `Datadog.Maui` meta-package, unit tests, the example app, local scripts, CI pipelines, and documentation — **while retaining full `.NET 9` and `.NET 10` support**.

---

## 1. Current State

As of `develop` (SDK version `1.0.1` in `versions.properties`, native wrappers iOS `3.19.0` / Android `3.17.0`):

- **SDK pin (`global.json`)**: `10.0.100` with `rollForward: latestFeature` and `allowPrerelease: false`. No `Directory.Build.props` or `Directory.Packages.props` exists at the repository root.
- **Target matrix**: `.NET 9` + `.NET 10` (`net9.0-ios`, `net9.0-android`, `net10.0-ios`, `net10.0-android`; `net9.0` and `net10.0` for C# xUnit tests).
- **Projects (14 `.csproj` files total)**:
  - `bindings/Datadog.Maui/Datadog.Maui.csproj` — unified meta-package (`net9.0-ios;net9.0-android;net10.0-ios;net10.0-android`), conditional `Microsoft.Maui.Controls` `9.0.0` / `10.0.0`, `SupportedOSPlatformVersion` `15.0` (iOS) / `23.0` (Android).
  - `bindings/Datadog.iOS.Binding/Datadog.iOS.Binding.csproj` — `net9.0-ios;net10.0-ios`, `SupportedOSPlatformVersion` `15.0`.
  - **7 Android binding projects** (6 upstream AAR bindings in `build.sh`'s `ANDROID_DEPS` array + `Datadog.Android.Binding` wrapper): `Datadog.Android.Internal`, `Datadog.Android.Core`, `Datadog.Android.Logs`, `Datadog.Android.Trace`, `Datadog.Android.Rum`, `Datadog.Android.SessionReplay`, and `Datadog.Android.Binding`. All target `net9.0-android;net10.0-android` with `SupportedOSPlatformVersion` `23`.
  - `bindings/Datadog.Maui/tools/DebugIdManifestGenerator/DebugIdManifestGenerator.csproj` — standalone build-time CLI invoked via `dotnet exec`, targeting `net9.0` with `<RollForward>LatestMajor</RollForward>`.
  - `tests/Datadog.Maui.Tests/Datadog.Maui.Tests.csproj` and `tests/Datadog.Maui.Tests.Fixtures.CrossAssembly/Datadog.Maui.Tests.Fixtures.CrossAssembly.csproj` — `net9.0;net10.0`.
  - `tests/DebugIdManifestGenerator.Tests/DebugIdManifestGenerator.Tests.csproj` — `net9.0` with `<RollForward>LatestMajor</RollForward>`.
  - `example/example.csproj` — `net10.0-android;net10.0-ios;net9.0-android;net9.0-ios`, `Microsoft.Maui.Controls` `$(MauiVersion)`, `Microsoft.Extensions.Logging.Debug` `10.0.0`, `SupportedOSPlatformVersion` `15.0` (iOS) / `23.0` (Android).
- **How multi-targeting works today**: A single `.NET 10` SDK (`10.0.x`) with its `maui` workload builds both `net9.0-*` and `net10.0-*` in one pass, and `dotnet pack -c Release` emits one multi-targeted `.nupkg` per project. **As proven in Section 3 below, that single-SDK model breaks with `.NET 11` because `.NET 9` reached EOL on 2026-11-10 and is no longer included in the `.NET 11` mobile workload band.**

---

## 2. Target Matrix

The supported target matrix expands from two major versions to three (`.NET 9` and `.NET 10` are explicitly retained):

| Layer | Projects | Target Frameworks | Min OS Platform |
|---|---|---|---|
| Meta-package | `Datadog.Maui` | `net9.0-ios`; `net9.0-android`; `net10.0-ios`; `net10.0-android`; `net11.0-ios`; `net11.0-android` | iOS `15.0`; Android `23.0` (net9/net10), `24.0` (net11) |
| iOS binding | `Datadog.iOS.Binding` | `net9.0-ios`; `net10.0-ios`; `net11.0-ios` | iOS `15.0` |
| Android bindings (7) | `Datadog.Android.{Internal,Core,Logs,Trace,Rum,SessionReplay,Binding}` | `net9.0-android`; `net10.0-android`; `net11.0-android` | Android `23.0` (net9/net10), `24.0` (net11) |
| C# unit tests | `Datadog.Maui.Tests`, `Datadog.Maui.Tests.Fixtures.CrossAssembly` | `net9.0`; `net10.0`; `net11.0` | N/A (host runtime) |
| Example app | `example/example.csproj` | `net11.0-android`; `net11.0-ios`; `net10.0-android`; `net10.0-ios`; `net9.0-android`; `net9.0-ios` | iOS `15.0`; Android `23.0` (net9/net10), `24.0` (net11) |
| Build-time tool & its tests | `DebugIdManifestGenerator`, `DebugIdManifestGenerator.Tests` | `net9.0` (unchanged, `RollForward=LatestMajor`) | N/A |

**Why `DebugIdManifestGenerator` stays on `net9.0`**: It is a precompiled console binary shipped inside `buildTransitive/tools/DebugIdManifestGenerator/` and executed at consuming-app build time via `dotnet exec`. Keeping it at `net9.0` (the SDK's minimum supported TFM) with `<RollForward>LatestMajor</RollForward>` lets it run on machines that have only `.NET 9`, only `.NET 10`, or only `.NET 11` installed. In our trial build under SDK `11.0.101` (with no `.NET 9` runtime installed yet), `dotnet test tests/DebugIdManifestGenerator.Tests/` passed all **218 / 218** tests cleanly.

---

## 3. SDK-Band and Workload Arrangement (Trial-Build Evidence)

### 3.1 Trial Environment

All trials were executed in an isolated scratch copy outside the repository (`/private/tmp/dd-sdk-maui-net11-trial`) with an isolated `DOTNET_ROOT` (`/private/tmp/dd-dotnet-trial/dotnet`) and isolated `ANDROID_HOME` (`/private/tmp/dd-dotnet-trial/android-sdk`), leaving the repository and system paths untouched:

- **Host**: macOS `27.2.1` (arm64), Xcode `27.2` (build `27B52`), OpenJDK `21.0.9` (`/Applications/Android Studio.app/Contents/jbr/Contents/Home`).
- **.NET releases installed into isolated `DOTNET_ROOT`**:
  - `.NET 11` SDK `11.0.101` (GA `11.0.1`, released 2026-12-08) + `dotnet workload install maui` → workload set `11.0.101.1` (`maui 11.0.0/11.0.100`, `android 37.2.65`, `ios 27.2.11078`).
  - `.NET 10` SDK `10.0.405` (`10.0.16`, released 2026-12-08) + `dotnet workload install maui` (invoked from a directory with a `10.0.100` `global.json`) → `maui 10.0.110/10.0.100`, `android 36.1.135`, `ios 27.2.10029`.
  - `.NET 9` runtime `9.0.23` (EOL 2026-11-10) for executing `net9.0` xUnit tests.

### 3.2 What Each Workload Band Actually Ships

Inspecting the installed `WorkloadManifest.json` files under `$DOTNET_ROOT/sdk-manifests/`:

| SDK / Workload Band | iOS SDK Packs Installed | Android SDK Packs Installed | MAUI SDK Packs Installed |
|---|---|---|---|
| **SDK `11.0.101`** (`11.0.100` band, workload set `11.0.101.1`) | `Microsoft.iOS.Sdk.net11.0_27.2` (`27.2.11078`, Xcode 27.2)<br>`Microsoft.iOS.Sdk.net10.0_26.0` (`26.0.11017`, **Xcode 26.0**) | `Microsoft.Android.Sdk.Darwin` `37.2.65` (`net11.0-android`, API 37.0)<br>`Microsoft.Android.Sdk.Darwin` `36.1.135` (`net10.0-android`, API 36.0) | `Microsoft.Maui.Sdk` `11.0.0`<br>`Microsoft.Maui.Sdk` `10.0.110` |
| **SDK `10.0.405`** (`10.0.400` band) | `Microsoft.iOS.Sdk.net10.0_27.2` (`27.2.10029`, **Xcode 27.2**)<br>`Microsoft.iOS.Sdk.net9.0_26.5` (`26.5.9004`, Xcode 26.5)<br>`Microsoft.iOS.Sdk.net9.0_18.0` (`18.0.9617`) | `Microsoft.Android.Sdk.Darwin` `36.1.135` (`net10.0-android`, API 36.0)<br>`Microsoft.Android.Sdk.Darwin` `35.0.105` (`net9.0-android`, API 35.0) | `Microsoft.Maui.Sdk` `10.0.110`<br>`Microsoft.Maui.Sdk` `9.0.120` |

**Key facts from the manifests**:
1. The `.NET 11` MAUI workload includes **no `net9.0-ios` or `net9.0-android` SDK packs at all**. Instead, `Microsoft.Sdk.Eol.targets` treats `net9.0-*` as EOL and escalates `NETSDK1202` to a hard error.
2. The `.NET 11` iOS workload ships `net10.0_26.0` (hard-pinned to Xcode 26.0), **not** `net10.0_27.2`, whereas the `.NET 10` (`10.0.400` band) iOS workload ships `net10.0_27.2` (matching Xcode 27.2).

### 3.3 Exact Trial Commands and Observed Outcomes

#### Finding 1 — SDK `11.0.101` cannot restore or build any project whose `<TargetFrameworks>` unconditionally includes `net9.0-ios` or `net9.0-android`

```bash
# With Datadog.iOS.Binding.csproj containing <TargetFrameworks>net9.0-ios;net10.0-ios;net11.0-ios</TargetFrameworks>
dotnet build bindings/Datadog.iOS.Binding/Datadog.iOS.Binding.csproj -c Release -f net11.0-ios -v minimal
```
Outcome (exit `1`):
```text
.../sdk/11.0.101/Sdks/Microsoft.NET.Sdk/targets/Microsoft.NET.EolTargetFrameworks.targets(38,5):
error NETSDK1202: The workload 'net9.0-ios' is out of support and will not receive security updates
in the future. Please refer to https://aka.ms/maui-support-policy for more information about the
support policy. [.../Datadog.iOS.Binding.csproj::TargetFramework=net9.0-ios]
```
Even passing `-f net11.0-ios` triggers a restore across every TFM in `<TargetFrameworks>`, failing immediately on `net9.0-ios` (and identically on `net9.0-android`).

Passing `-p:CheckEolWorkloads=false` does **not** make `net9.0-*` buildable under SDK `11.0.101`:
- `dotnet build bindings/Datadog.iOS.Binding/Datadog.iOS.Binding.csproj -c Release -f net9.0-ios -p:CheckEolWorkloads=false` → exit `1`:
  ```text
  error NETSDK1135: SupportedOSPlatformVersion 15.0 cannot be higher than TargetPlatformVersion 1.0.
  ```
  (`Microsoft.Sdk.Eol.targets` sets `<TargetPlatformVersion>1.0</TargetPlatformVersion>` because no `net9.0-ios` SDK pack exists.)
- `dotnet build bindings/Datadog.Android.Internal/Datadog.Android.Internal.csproj -c Release -f net9.0-android -p:CheckEolWorkloads=false` → exit `1`:
  ```text
  error NU1202: Package Xamarin.Kotlin.StdLib 2.2.0.1 is not compatible with net9.0-android21.0 (.NETCoreApp,Version=v9.0).
  Package Xamarin.Kotlin.StdLib 2.2.0.1 supports:
    - net10.0-android36.0 (.NETCoreApp,Version=v10.0)
    - net8.0-android34.0 (.NETCoreApp,Version=v8.0)
  ```
  (With no `net9.0-android` SDK pack, `TargetPlatformVersion` falls back to `21.0` instead of `35.0`, breaking NuGet compatibility even for `-f net11.0-android` restores.)

#### Finding 2 — SDK `10.0.405` cannot restore a project whose `<TargetFrameworks>` unconditionally includes `net11.0-*`

```bash
# From a directory with global.json pinned to 10.0.100 (resolving to 10.0.405)
dotnet build bindings/Datadog.Android.Internal/Datadog.Android.Internal.csproj -c Release -f net9.0-android -v minimal
```
Outcome (exit `1`):
```text
.../sdk/10.0.405/Sdks/Microsoft.NET.Sdk/targets/Microsoft.NET.EolTargetFrameworks.targets(38,5):
warning NETSDK1202: The workload 'net9.0-android' is out of support ...
.../sdk/10.0.405/Sdks/Microsoft.NET.Sdk/targets/Microsoft.NET.TargetFrameworkInference.targets(130,5):
error NETSDK1139: The target platform identifier android was not recognized.
[.../Datadog.Android.Internal.csproj::TargetFramework=net11.0-android]
```
Notice also:
- Passing `-p:TargetFramework=net9.0-android` (singular, as `example/build.sh` line 117 does today) does **not** override `<TargetFrameworks>` (plural) during restore — it produced the exact same `NETSDK1139` error.
- Passing `-p:TargetFrameworks=net9.0-ios%3Bnet10.0-ios` (escaped semicolon) without `-f` fails under SDK 10 with `error NETSDK1046: The TargetFramework value 'net9.0-ios;net10.0-ios' is not valid`.
- Under SDK `10.0.405`, `net9.0-*` emits `warning NETSDK1202` (not an error) and **builds cleanly** once `net11.0-*` is not in the evaluated `<TargetFrameworks>`.

#### Finding 3 — On an Xcode 27.2 machine, `net10.0-ios` apps fail under SDK `11.0.101` but succeed under SDK `10.0.405`

```bash
# Fresh net10.0 MAUI app built with SDK 11.0.101 on Xcode 27.2
dotnet build -c Debug -f net10.0-ios -v minimal
```
Outcome under SDK `11.0.101` (exit `1`):
```text
.../packs/Microsoft.iOS.Sdk.net10.0_26.0/26.0.11017/targets/Xamarin.Shared.Sdk.targets(2382,3):
error : This version of .NET for iOS (26.0.11017) requires Xcode 26.0. The current version of Xcode
is 27.2. Either install Xcode 26.0, or use a different version of .NET for iOS.
```
Same project built under SDK `10.0.405` (exit `0`):
```text
Maui10Trial -> .../bin/Debug/net10.0-ios/iossimulator-arm64/Maui10Trial.dll
Build succeeded.
    0 Warning(s)
    0 Error(s)
```
(`net10.0-ios` class libraries / bindings did compile under SDK `11.0.101`, because library builds skip the app Xcode-version check — but keeping **both** `net9.0-*` and `net10.0-*` on SDK `10.0.4xx` avoids this Xcode mismatch entirely and gives one consistent rule for bindings and apps alike.)

Note also: building a **`net9.0-ios` app** on Xcode 27.2 under SDK `10.0.405` failed with:
```text
.../packs/Microsoft.iOS.Sdk.net9.0_26.5/26.5.9004/targets/Xamarin.Shared.Sdk.targets(2346,3):
error : This version of .NET for iOS (26.5.9004) requires Xcode 26.5. The current version of Xcode is 27.2.
```
Whereas a **`net9.0-ios` class library** built cleanly under SDK `10.0.405` on Xcode 27.2 (0 Warnings, 0 Errors). See Section 9 (Risks) for the CI runner implication for `build:example-ios-net9`.

#### Finding 4 — Verified Builds Across All Three TFMs (Android, iOS, MAUI App, and Unit Tests)

| Trial Command | Active SDK | Exit | Observed Result |
|---|---|---|---|
| `dotnet build Datadog.Android.Internal.csproj -c Release -p:TargetFrameworks=net9.0-android` (API 35 installed) | `10.0.405` | `0` | `0 Error(s), 49 Warning(s)`, produced `bin/Release/net9.0-android/` |
| `dotnet build Datadog.Android.Internal.csproj -c Release -p:TargetFrameworks=net10.0-android` (API 36 installed) | `11.0.101` | `0` | `0 Error(s), 47 Warning(s)`, produced `bin/Release/net10.0-android/` |
| `dotnet build Datadog.Android.Internal.csproj -c Release -p:TargetFrameworks=net11.0-android` (`SupportedOSPlatformVersion=23`) | `11.0.101` | `1` | `error XA4216: The deployment target '23' is not supported (the minimum is '24.0')` + `error XA5207: Could not find android.jar for API level 37.0` |
| `dotnet build Datadog.Android.Internal.csproj -c Release -p:TargetFrameworks=net11.0-android -p:SupportedOSPlatformVersion=24` (API 37.0 installed) | `11.0.101` | `0` | `0 Error(s), 577 Warning(s)` — 530+ spurious `CA1416` + `CA1418: Version '24' is not valid for platform 'Android'. Use a version with 2-4 parts` |
| Same with `SupportedOSPlatformVersion=24.0` (conditional for `net11.0`) | `11.0.101` | `0` | `0 Error(s), 47 Warning(s)` — zero `CA1416`/`CA1418` warnings |
| `dotnet build IosTrial.csproj -c Release -p:TargetFrameworks=net9.0-ios` | `10.0.405` | `0` | `0 Error(s), 0 Warning(s)` |
| `dotnet build IosTrial.csproj -c Release -p:TargetFrameworks=net10.0-ios` | `10.0.405` | `0` | `0 Error(s), 0 Warning(s)` |
| `dotnet build IosTrial.csproj -c Release -p:TargetFrameworks=net11.0-ios` | `11.0.101` | `0` | `0 Error(s), 0 Warning(s)` |
| `dotnet new maui -n Maui11Trial -f net11.0 && dotnet build -c Debug -f net11.0-ios` (and `-f net11.0-android`) | `11.0.101` | `0` | Both succeeded: `0 Error(s), 0 Warning(s)` (iOS 9.69s, Android 23.70s) |
| `dotnet test tests/Datadog.Maui.Tests/ -f net9.0` (without .NET 9 runtime) | `11.0.101` | `1` | `testhost.dll` aborted: missing `Microsoft.NETCore.App 9.0.0` |
| `dotnet test tests/Datadog.Maui.Tests/ -f net9.0` (with .NET 9 runtime installed) | `11.0.101` | `0` | `Passed! - Failed: 0, Passed: 364, Skipped: 0, Total: 364` |
| `dotnet test tests/Datadog.Maui.Tests/ -f net10.0` (with .NET 10 runtime installed) | `11.0.101` | `0` | `Passed! - Failed: 0, Passed: 364, Skipped: 0, Total: 364` |
| `dotnet test tests/Datadog.Maui.Tests/ -f net11.0` (with `Microsoft.Maui.Controls 11.0.0`) | `11.0.101` | `0` | `Passed! - Failed: 0, Passed: 364, Skipped: 0, Total: 364` |
| `dotnet test tests/DebugIdManifestGenerator.Tests/` (only .NET 11 runtime installed) | `11.0.101` | `0` | `Passed! - Failed: 0, Passed: 218, Skipped: 0, Total: 218` (`RollForward=LatestMajor`) |

#### Finding 5 — Verified Multi-TFM `.nupkg` Assembly (Split-SDK Pack + Merge)

Because neither SDK `10.0.405` nor SDK `11.0.101` can restore and pack all three mobile TFMs in a single `dotnet pack` invocation, we verified the two-pass pack + merge flow on `Datadog.Android.Internal`:

1. **SDK 10 pass** (run from a temp dir with a `10.0.100` `global.json`): builds and packs `net9.0-android` (and in production, `net9.0-*;net10.0-*`) into a temporary `.nupkg` containing `lib/net9.0-android35.0/{dll,xml,aar}` and `<group targetFramework="net9.0-android35.0">`.
2. **SDK 11 pass** (using the repo's `11.0.100` `global.json`): builds and packs `net11.0-*` into a temporary `.nupkg` containing `lib/net11.0-android37.0/{dll,xml,aar}` and `<group targetFramework="net11.0-android37.0">`.
3. **Merge step** (small Python 3 script, e.g. `merge-nupkgs.py`, reusing Python 3 which `setup.sh` and `verify-artifacts.sh` already require): copies all TFM-specific entries (`lib/`, `buildTransitive/<tfm>/`, `build/<tfm>/`) and `<metadata><dependencies><group targetFramework="...">` elements from the SDK 10 `.nupkg` into the SDK 11 `.nupkg`, writing the single final `.nupkg` to `local-packages/`.

Verified output on `Datadog.Android.Internal.1.0.1.nupkg`:
- `unzip -l` confirmed all three TFMs present: `lib/net9.0-android35.0/`, `lib/net10.0-android36.0/`, `lib/net11.0-android37.0/` (each with `.dll`, `.xml`, and `dd-sdk-android-internal-3.17.0.aar`).
- `Datadog.Android.Internal.nuspec` contained all three `<group targetFramework="...">` dependency groups.
- `python3 verify-no-embedded-deps.py Datadog.Android.Internal.1.0.1.merged.nupkg` → `✓ No NuGet-provided classes embedded in 3 shipped AAR(s)` (exit `0`).

### 3.4 Recommended SDK & Workload Architecture

1. **Installed SDKs & runtimes (local dev & CI)**:
   - **.NET 11 SDK (`11.0.100+`, currently `11.0.101`)** + `dotnet workload install maui` (`11.0.100` band).
   - **.NET 10 SDK (`10.0.100+`, latest `10.0.4xx`, currently `10.0.405`)** + `dotnet workload install maui` (`10.0.400` band, installed from a temp directory with a `10.0.100` `global.json`).
   - **.NET 9 runtime (`9.0.x`)** (or `.NET 9` SDK in GitHub Actions via `actions/setup-dotnet`) so `./check.sh --maui --net9` runs on the real `.NET 9` runtime.
2. **Root `global.json`**: Bump `sdk.version` to `11.0.100` (`rollForward: latestFeature`, `allowPrerelease: false`). Default `dotnet` commands in the repo use `.NET 11`.
3. **SDK-aware `<TargetFrameworks>` in mobile `.csproj` files**:
   Use `$([MSBuild]::VersionGreaterThanOrEquals('$(NETCoreSdkVersion)', '11.0'))` in each mobile `.csproj` (all 9 binding/meta-package projects + `example/example.csproj`):
   ```xml
   <!-- Example: Datadog.Android.Internal.csproj -->
   <TargetFrameworks Condition="$([MSBuild]::VersionGreaterThanOrEquals('$(NETCoreSdkVersion)', '11.0'))">net11.0-android</TargetFrameworks>
   <TargetFrameworks Condition="!$([MSBuild]::VersionGreaterThanOrEquals('$(NETCoreSdkVersion)', '11.0'))">net9.0-android;net10.0-android</TargetFrameworks>
   ```
   Expected benefits over CLI `-p:TargetFrameworks=...` overrides (the Section 3.3 scratch trials used `-p:TargetFrameworks=` CLI overrides; verify this MSBuild-conditioned behavior directly in Piece 2):
   - `dotnet format` should run cleanly under SDK 11 without hitting `NETSDK1202` — both in `./build.sh --check-format` (`build.sh:83`, which invokes `dotnet format "$SCRIPT_DIR/example.slnx" --verify-no-changes`) and in GitLab `verify:lint` (`.gitlab-ci.yml:42`, which invokes `dotnet format --verify-no-changes` without passing `example.slnx` explicitly).
   - IDE loading of `example.slnx` is expected to restore cleanly under SDK 11 without `NETSDK1202` errors (to be verified in Piece 2).
   - Invoking SDK 10 (via a temp dir with a `10.0.100` `global.json`) should automatically evaluate `net9.0-*;net10.0-*` without `NETSDK1139` errors and without hitting the `NETSDK1046` CLI semicolon-escaping error observed in Section 3.3.
   - On Xcode 27.2 machines, `net10.0-ios` is always built by SDK 10's `27.2.10029` pack rather than SDK 11's `26.0.11017` pack.
   - Non-mobile test projects (`Datadog.Maui.Tests`, `Datadog.Maui.Tests.Fixtures.CrossAssembly`) keep an unconditional `<TargetFrameworks>net9.0;net10.0;net11.0</TargetFrameworks>` because SDK 11 restores, compiles, and runs all three desktop TFMs directly.
4. **How scripts invoke SDK 10 without mutating repo `global.json`**:
   A small helper function in `build.sh` / `example/build.sh` / `example/publish.sh` creates a temp directory with `{"sdk":{"version":"10.0.100","rollForward":"latestFeature","allowPrerelease":false}}`, runs `(cd "$SDK10_DIR" && dotnet <cmd> "$PROJECT_PATH" ...)` (note: `dotnet` resolves `global.json` from the **current working directory**, not from the target `.csproj` path — verified in our trial when `cd /tmp/dd-dotnet-trial/sdk10-ctx && dotnet build /tmp/dd-sdk-maui-net11-trial/...` selected SDK `10.0.405`).
5. **What this means for `setup.sh`, `build.sh`, `check.sh`, GitHub Actions, and GitLab CI**:
   - **`setup.sh`**: Must check for and install **both** `.NET 11` SDK (`--channel 11.0`) and `.NET 10` SDK (`--channel 10.0`) + `.NET 9` runtime (`--channel 9.0 --runtime dotnet`) via `dotnet --list-sdks` / `dotnet --list-runtimes` (not just `dotnet --version == 10.*`), and install the `maui` workload under **both** SDK bands (invoking `dotnet workload install maui` once under SDK 11 and once from a temp dir with a `10.0.100` `global.json`). Must also bump Java check/install from JDK 17 to **JDK 21+**, Xcode minimum guidance to **Xcode 27.2+**, and Android SDK packages to include **API 35, 36, and 37.0** + **`build-tools;37.0.0`**. Verification test builds `net11.0-ios` and `net11.0-android`.
   - **`build.sh`**: Runs the SDK 10 pass (`net9.0-*` + `net10.0-*`) and SDK 11 pass (`net11.0-*`) for `Datadog.iOS.Binding`, each of the 6 `ANDROID_DEPS` (sequentially per TFM to preserve the Maven cache lock guard), `Datadog.Android.Binding`, and `Datadog.Maui`, merging the two `.nupkg`s into `local-packages/` via `merge-nupkgs.py`. Merging each package into `local-packages/` immediately after building it lets downstream bindings (`Datadog.Android.Binding` and `Datadog.Maui`) restore all three TFMs from `local-packages/` seamlessly.
   - **`check.sh`**: Stays on SDK 11 (`global.json`), changes default `DOTNET_VERSION` to `11`, and supports `--net9`, `--net10`, and `--net11`. Requires `.NET 9` and `.NET 10` runtimes installed locally and in CI to execute `--net9` and `--net10`.
   - **`.github/workflows/publish.yml`**: `actions/setup-dotnet` lists `9.x`, `10.x`, `11.x` (with `global-json-file: global.json`), and the workload install step installs `maui` under **both** SDK 11 and SDK 10 (using a temp `10.0.100` `global.json` for the SDK 10 workload install), plus ensures Xcode 27.2, JDK 21+, and Android API 35/36/37.0 are available on the runner before `./prepare-release.sh`.
   - **`.gitlab-ci.yml`**: Keeps existing `net9` jobs, adds `net10` and `net11` (default) jobs for `check.sh --maui` and `example/build.sh`, and updates runner provisioning (macOS 26.6+ / Xcode 27.2, JDK 21+, Android API 35/36/37.0, SDKs 10 + 11 + runtime 9).

---

## 4. MAUI 11 Requirements (Primary Sources)

| Requirement | Value for `.NET 11` | Source |
|---|---|---|
| **.NET 11 SDK** | `11.0.100` minimum (latest servicing: `11.0.101`, released 2026-12-08) | [Microsoft .NET releases-index.json](https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json) |
| **`Microsoft.Maui.Controls`** | Pin **`11.0.0`** in `Datadog.Maui.csproj` and `Datadog.Maui.Tests.csproj` (matches existing `9.0.0` / `10.0.0` minimum-compatible library convention; NuGet also has `11.0.10` and `11.0.20`). `example/example.csproj` uses `$(MauiVersion)`. | [NuGet flatcontainer index](https://api.nuget.org/v3-flatcontainer/microsoft.maui.controls/index.json) |
| **`Microsoft.Extensions.Logging.Debug`** | `11.0.0` / `11.0.1` available on NuGet (example app currently pins `10.0.0`; conditionally reference `11.0.0` for `net11.0`). | [NuGet flatcontainer index](https://api.nuget.org/v3-flatcontainer/microsoft.extensions.logging.debug/index.json) |
| **Xcode / macOS (iOS)** | **Xcode 27.2** required (`RecommendedXcodeVersion = 27.2` in `Microsoft.iOS.Sdk.net11.0_27.2` v`27.2.11078`); requires **macOS 26.6+ (Tahoe)**. Target platform: **iOS 27.2**. Minimum deployment target (`SupportedOSPlatformVersion`): **iOS 15.0** (unchanged). | [`dotnet/macios` .NET 11 release notes](https://github.com/dotnet/macios/releases), `Microsoft.iOS.Sdk.Versions.props` |
| **Android minimum API** | **API 24 (Android 7.0 Nougat)** — raised from API 21/23. Must be written as `24.0` (not `24`) to avoid Roslyn `CA1418`/`CA1416` warnings. Android `x86` ABI is no longer supported (`armeabi-v7a`, `arm64-v8a`, `x86_64` remain). | [Microsoft Learn — Supported platforms](https://learn.microsoft.com/en-us/dotnet/maui/supported-platforms), [What's new in .NET MAUI for .NET 11](https://learn.microsoft.com/en-us/dotnet/maui/whats-new/dotnet-11) |
| **Android target API & Build-Tools** | **API 37.0** (`platforms;android-37.0`) and **Build-Tools `37.0.0`** (`Microsoft.Android.Sdk` `37.2.65`). Building `net9.0-android` also requires `platforms;android-35`, and `net10.0-android` requires `platforms;android-36`. | `Microsoft.Android.Sdk.SupportedPlatforms.targets`, `Xamarin.Installer.Common.props` (`37.2.65`) |
| **Java JDK (Android)** | **JDK 21.0 minimum** (`MinimumSupportedJavaVersion = 21.0`, `LatestSupportedJavaVersion = 25.0.99` — raised from JDK 17). Because `native-wrappers/android/gradle/wrapper/gradle-wrapper.properties:3` currently pins `gradle-8.4-bin.zip` (which fails on Java 21), Piece 2 must bump the Gradle wrapper to **8.5+** (or scope JDK 17 to `./gradlew` as a fallback). | `Xamarin.Android.Common.props` line 3 & line 12 (`37.2.65`), `native-wrappers/android/gradle/wrapper/gradle-wrapper.properties:3` |
| **Mobile runtime** | **CoreCLR replaces Mono** on both Android and iOS in Debug and Release. Setting `UseMonoRuntime=true` fails with `NETSDK1242`. NativeAOT remains opt-in. | [What's new in .NET MAUI for .NET 11](https://learn.microsoft.com/en-us/dotnet/maui/whats-new/dotnet-11) |
| **Android R8 default** | When `AndroidLinkTool=r8`, `AndroidR8ObfuscationMode` now defaults to `private-members` (enabling R8 optimization + private/package-private renaming) instead of `disabled`. | [What's new in .NET MAUI for .NET 11](https://learn.microsoft.com/en-us/dotnet/maui/whats-new/dotnet-11), `Xamarin.Android.Common.targets` line 251 |

---

## 5. Code, Packaging, and Build-Target Differences Beyond TFMs

1. **Conditional `Microsoft.Maui.Controls` `PackageReference`**
   - `bindings/Datadog.Maui/Datadog.Maui.csproj` (lines 80–85; `PackageReference`s on lines 81 and 84): add an `ItemGroup` for `Condition="$(TargetFramework.StartsWith('net11.0'))"` referencing `Microsoft.Maui.Controls` `11.0.0`.
   - `tests/Datadog.Maui.Tests/Datadog.Maui.Tests.csproj` (lines 14–15): add the matching `PackageReference` for `net11.0` (verified in our trial: without it, `DdAutoActionTracker.cs` and `DdAutoViewTracker.cs` fail with `CS0246`; with `11.0.0`, all 364/364 tests pass).
2. **`buildTransitive` `PackagePath` in `Datadog.Android.Binding.csproj`** (lines 36–42; `PackagePath` attributes on lines 38 and 41)
   - Currently packs `Datadog.Android.Binding.targets` to `buildTransitive\net9.0-android\;buildTransitive\net10.0-android\` and `datadog-merged.pro` to `buildTransitive\net9.0-android\proguard\;buildTransitive\net10.0-android\proguard\`.
   - **Must** add `buildTransitive\net11.0-android\` and `buildTransitive\net11.0-android\proguard\` (conditioned per SDK pass or included on all passes and deduplicated by `merge-nupkgs.py`). Without this, `net11.0-android` consumers would **not** receive the merged ProGuard/R8 rules.
   - By contrast, `bindings/Datadog.Maui/Datadog.Maui.csproj` (lines 37–51, 66–76) packs its `.props`/`.targets` and `DebugIdManifestGenerator` directly under `buildTransitive/` (TFM-agnostic), so no `PackagePath` change is needed there.
3. **`SupportedOSPlatformVersion` bump to `24.0` on `net11.0-android`**
   - Required in all 7 Android binding `.csproj` files (currently `23`), `bindings/Datadog.Maui/Datadog.Maui.csproj` (line 19, currently `23.0`), and `example/example.csproj` (line 53, currently `23.0`).
   - Condition on `$(TargetFramework.StartsWith('net11.0'))` so `net9.0-android` and `net10.0-android` keep `23.0` (no breaking min-SDK bump for existing consumers) while `net11.0-android` gets `24.0` (two-part version avoids 530+ `CA1416`/`CA1418` warnings).
4. **CoreCLR impact on MSBuild symbol targets (`bindings/Datadog.Maui/build/*.targets`)**
   - **`Datadog.Maui.DebugId.targets`**: All conditions use `$([MSBuild]::GetTargetPlatformIdentifier('$(TargetFramework)'))` (no hardcoded `net9`/`net10`) and invoke `DebugIdManifestGenerator.dll` via `dotnet exec`. On `net11.0-ios`, `_StripAssemblyIL` and `@(ResolvedFileToPublish)` still exist in `Microsoft.iOS.Sdk.net11.0_27.2` (`Xamarin.Shared.Sdk.targets` line 294), though `EnableAssemblyILStripping` defaults to `false` under CoreCLR R2R (`Xamarin.Shared.Sdk.props` line 296). **Action in P3**: verify `dd_debug_ids.json` generation and post-link ID matching on real `net11.0-ios` and `net11.0-android` Release publishes.
   - **`Datadog.Maui.AndroidNativeSymbols.targets`** (lines 75, 78): Already checks `'$(UseMonoRuntime)' == 'false' OR '$(PublishAot)' == 'true'` and cleanly skips with `the app doesn't use the Mono runtime`. Because `.NET 11` Android uses CoreCLR (composite partial ReadyToRun) instead of Mono AOT (`libaot-*.dll.so`), `DatadogUploadAndroidNativeSymbols` does not apply on `.NET 11`. Document this clearly in `SYMBOLS.md` (lines 178, 315).
   - **`Datadog.Maui.AndroidBuildId.targets`** (lines 14, 51, 58, 129): **Important behavioral difference.** Line 58 skips shipping `datadog.buildId` when `$(UseMonoRuntime) == 'false'` (noting that on CoreCLR/NativeAOT, a plain `dotnet build` cannot be distinguished from `dotnet publish`). On `.NET 11` Android, `DatadogUploadMapping` therefore safely falls back to uploading `mapping.txt` by service and version (via `datadog-ci flutter-symbols upload`) rather than build ID. No build failure occurs, but `SYMBOLS.md` (line 151) must be updated so `.NET 11` users know what to expect; adding CoreCLR publish detection for build-ID-keyed mappings can be tracked as a separate follow-up task.
   - **`Datadog.Maui.props`**, **`Datadog.Maui.targets`**, **`Datadog.Android.Binding.targets`**, **`StripTransitiveJni.targets`**: All use TFM-version-agnostic conditions (`$(TargetFramework.Contains('-ios'))` / `-android`). No TFM edits required.
5. **Android R8 `AndroidR8ObfuscationMode=private-members` default in `.NET 11`**
   - In `example/example.csproj` (line 43), Release builds set `<AndroidLinkTool>r8</AndroidLinkTool>`. Under `.NET 11`, R8 now optimizes and renames private/package-private Java members by default. Verify in P3 that `datadog-merged.pro` and `example/Platforms/Android/proguard.cfg` retain all reflection/JNI-reached Datadog and `JavaThrower` members in a `net11.0-android` Release build.
6. **iOS `example/verify-pdb-strip.sh` and ad-hoc signing under CoreCLR**
   - `example/verify-pdb-strip.sh` (line 61) hardcodes `IOS_TFM="net10.0-ios"` and its header notes it relies on `mono-aot-cross` / `_BundlerDebug` bundling `.pdb` files in Debug device publishes.
   - In our trial on a fresh `dotnet new maui -f net11.0` app, `dotnet publish -c Debug -f net11.0-ios -r ios-arm64 -p:CodesignKey=- -p:CodesignProvision= -p:BuildIpa=false` hit `error MT7139` because the template requests implicit entitlements (`application-identifier`, `keychain-access-groups`) without a provisioning profile. In P3, test `example/verify-pdb-strip.sh` against `example/example.csproj` on `net11.0-ios` (verifying both ad-hoc signing and whether CoreCLR Debug device publishes still bundle `.pdb`s into `example.app`, and keeping a `--net10` check alongside `--net11` if CoreCLR no longer bundles PDBs in Debug).
7. **iOS Xcode 27 `UIScene` lifecycle requirement**
   - `dotnet/macios` release notes warn that apps built with Xcode 27 must adopt the `UIScene` lifecycle or crash at launch. `example/Platforms/iOS/AppDelegate.cs` inherits `MauiUIApplicationDelegate` (which MAUI 11 wires up for `UIScene`), and `example/Platforms/iOS/Info.plist` has no custom scene manifest blocking it — verify clean launch on an iOS 27.2 simulator in P3.
8. **Conditional C# compilation directives**
   - Repo-wide grep for `NET9` / `NET10` in `*.cs` found only one directive: `example/MainPage.xaml.cs:111` (`#if NET10_0_OR_GREATER` choosing `DisplayActionSheetAsync` over `DisplayActionSheet`). That already evaluates to `true` on `net11.0` — no change needed.
9. **`tests/DebugIdManifestGenerator.Tests/` synthetic MSBuild fixtures**
   - `AndroidBuildIdTargetTests.cs:234`, `AndroidNativeSymbolsTargetTests.cs:175`, and `SymbolUploadTargetTests.cs:157` embed `<TargetFramework>net10.0-android</TargetFramework>` / `net10.0-ios` in synthetic project XML used to evaluate `.targets` files. All 218 tests pass as-is under SDK 11; adding a `net11.0-android` CoreCLR fallback assertion in `AndroidBuildIdTargetTests.cs` is an optional hardening improvement.
10. **Native Android Gradle wrapper (`8.4`) vs. `.NET 11` JDK 21 requirement**
   - `native-wrappers/android/gradle/wrapper/gradle-wrapper.properties:3` pins `gradle-8.4-bin.zip`, alongside AGP `8.2.0` (`native-wrappers/android/build.gradle.kts:7`) and Kotlin `1.9.0` (`native-wrappers/android/build.gradle.kts:8`). Gradle requires **8.5+** to run on Java 21 — running Gradle 8.4 under JDK 21 fails immediately.
   - **Recommended approach (Piece 2)**: Bump `native-wrappers/android/gradle/wrapper/gradle-wrapper.properties:3` from `gradle-8.4-bin.zip` to `gradle-8.5-bin.zip` (newer 8.x only if the AGP `8.2.0` + Kotlin `1.9.0` build stays clean) and verify `./gradlew :datadogwrapper:assembleRelease :datadogwrapper:test` directly under JDK 21.
   - **Fallback option**: If bumping the Gradle wrapper hits an unexpected AGP/Kotlin incompatibility, retain JDK 17 for Gradle by scoping `JAVA_HOME` to `./gradlew` invocations in `build.sh` and `check.sh`, while pointing `.NET 11` Android builds at JDK 21 via `-p:JavaSdkDirectory=...` / `JAVA_HOME`.

---

## 6. File-by-File Change Surface

### 6.1 `.csproj` Files and SDK Configuration (Piece 2)

| File | Current Lines / Facts | Concrete Change |
|---|---|---|
| `global.json` | Lines 2–6: `"version": "10.0.100"`, `"rollForward": "latestFeature"`, `"allowPrerelease": false` | Change `version` to `"11.0.100"` (keep `latestFeature`, `allowPrerelease: false`). |
| `bindings/Datadog.Maui/Datadog.Maui.csproj` | Line 17: `net9.0-ios;net9.0-android;net10.0-ios;net10.0-android`; line 19: Android `SupportedOSPlatformVersion` `23.0`; lines 80–85: conditional `Microsoft.Maui.Controls` `9.0.0` (line 81) & `10.0.0` (line 84) | Condition `TargetFrameworks` on `NETCoreSdkVersion >= 11.0` (`net11.0-ios;net11.0-android`) vs `< 11.0` (`net9.0-ios;net9.0-android;net10.0-ios;net10.0-android`). Set Android `SupportedOSPlatformVersion` to `24.0` for `net11.0-android` and `23.0` for `net9.0-android`/`net10.0-android`. Add `Microsoft.Maui.Controls` `11.0.0` `ItemGroup` for `net11.0`. |
| `bindings/Datadog.iOS.Binding/Datadog.iOS.Binding.csproj` | Line 3: `net9.0-ios;net10.0-ios`; line 4: `SupportedOSPlatformVersion` `15.0` | Condition `TargetFrameworks` on `NETCoreSdkVersion >= 11.0` (`net11.0-ios`) vs `< 11.0` (`net9.0-ios;net10.0-ios`). Keep `SupportedOSPlatformVersion` `15.0`. |
| `bindings/Datadog.Android.Internal/Datadog.Android.Internal.csproj` | Line 3: `net9.0-android;net10.0-android`; line 4: `SupportedOSPlatformVersion` `23` | Condition `TargetFrameworks` (`net11.0-android` vs `net9.0-android;net10.0-android`). Condition `SupportedOSPlatformVersion` (`24.0` for `net11.0`, `23.0` otherwise). |
| `bindings/Datadog.Android.Core/Datadog.Android.Core.csproj` | Line 3: `net9.0-android;net10.0-android`; line 4: `23` | Same TFM + `SupportedOSPlatformVersion` (`24.0` / `23.0`) change. |
| `bindings/Datadog.Android.Logs/Datadog.Android.Logs.csproj` | Line 3: `net9.0-android;net10.0-android`; line 4: `23` | Same TFM + `SupportedOSPlatformVersion` (`24.0` / `23.0`) change. |
| `bindings/Datadog.Android.Trace/Datadog.Android.Trace.csproj` | Line 3: `net9.0-android;net10.0-android`; line 4: `23` | Same TFM + `SupportedOSPlatformVersion` (`24.0` / `23.0`) change. |
| `bindings/Datadog.Android.Rum/Datadog.Android.Rum.csproj` | Line 3: `net9.0-android;net10.0-android`; line 4: `23` | Same TFM + `SupportedOSPlatformVersion` (`24.0` / `23.0`) change. |
| `bindings/Datadog.Android.SessionReplay/Datadog.Android.SessionReplay.csproj` | Line 3: `net9.0-android;net10.0-android`; line 4: `23` | Same TFM + `SupportedOSPlatformVersion` (`24.0` / `23.0`) change. |
| `bindings/Datadog.Android.Binding/Datadog.Android.Binding.csproj` | Line 6: `net9.0-android;net10.0-android`; line 7: `23`; lines 36–42 (`PackagePath` on lines 38 & 41): `buildTransitive` paths for `net9.0-android` & `net10.0-android` | Same TFM + `SupportedOSPlatformVersion` (`24.0` / `23.0`) change. Add `buildTransitive\net11.0-android\` and `buildTransitive\net11.0-android\proguard\` (conditioned per SDK pass or deduplicated by `merge-nupkgs.py`). |
| `tests/Datadog.Maui.Tests/Datadog.Maui.Tests.csproj` | Line 3: `net9.0;net10.0`; lines 14–15: `Microsoft.Maui.Controls` `9.0.0` / `10.0.0` | Change `TargetFrameworks` to `net9.0;net10.0;net11.0` (unconditional). Add `Microsoft.Maui.Controls` `11.0.0` for `net11.0`. |
| `tests/Datadog.Maui.Tests.Fixtures.CrossAssembly/Datadog.Maui.Tests.Fixtures.CrossAssembly.csproj` | Line 9: `net9.0;net10.0` | Change `TargetFrameworks` to `net9.0;net10.0;net11.0` (unconditional). |
| `bindings/Datadog.Maui/tools/DebugIdManifestGenerator/DebugIdManifestGenerator.csproj` | Line 5: `net9.0`, `RollForward=LatestMajor` | **No change** (intentional — see Section 2). |
| `tests/DebugIdManifestGenerator.Tests/DebugIdManifestGenerator.Tests.csproj` | Line 4: `net9.0`, `RollForward=LatestMajor` | **No change** (stays aligned with tool). |
| `example/example.csproj` | Line 5: `net10.0-android;net10.0-ios;net9.0-android;net9.0-ios`; line 43: `<AndroidLinkTool>r8</AndroidLinkTool>`; line 53: Android `SupportedOSPlatformVersion` `23.0`; line 78: `Microsoft.Extensions.Logging.Debug` `10.0.0` (referenced by `example.slnx:2`) | **Moved into Piece 2** so `example.slnx`, `./build.sh --check-format` (`build.sh:83`), and GitLab `verify:lint` (`.gitlab-ci.yml:42`) do not fail with `NETSDK1202` once root `global.json` switches to `11.0.100`: condition `TargetFrameworks` on `NETCoreSdkVersion >= 11.0` (`net11.0-android;net11.0-ios`) vs `< 11.0` (`net10.0-android;net10.0-ios;net9.0-android;net9.0-ios`), set Android `SupportedOSPlatformVersion` to `24.0` for `net11.0-android` and `23.0` otherwise, and conditionally reference `Microsoft.Extensions.Logging.Debug` `11.0.0` for `net11.0` (keeping `10.0.0` for `net9.0`/`net10.0`). |
| `native-wrappers/android/gradle/wrapper/gradle-wrapper.properties` | Line 3: `distributionUrl=.../gradle-8.4-bin.zip` (with AGP `8.2.0` & Kotlin `1.9.0` in `native-wrappers/android/build.gradle.kts:7–8`) | **Recommended**: Bump to `gradle-8.5-bin.zip` (newer 8.x only if the AGP `8.2.0` + Kotlin `1.9.0` build stays clean) so `./gradlew :datadogwrapper:assembleRelease :datadogwrapper:test` runs cleanly under JDK 21. **Fallback**: Keep `8.4` and scope JDK 17 `JAVA_HOME` to `./gradlew` calls in `build.sh` / `check.sh` while passing JDK 21 (`-p:JavaSdkDirectory=...` / `JAVA_HOME`) to `.NET 11` Android builds. |
| `Directory.Build.props` / `Directory.Packages.props` | Neither exists today | Optional: no `Directory.Packages.props` needed; if desired in P2, a minimal `Directory.Build.props` can define a single `<_IsNet11Sdk>` property to avoid repeating the `MSBuild::VersionGreaterThanOrEquals` expression across 10 `.csproj` files (or keep it inline in each `.csproj`). |

### 6.2 Root Build, Setup, Test, and Release Scripts (Piece 2)

| File | Current Lines / Facts | Concrete Change |
|---|---|---|
| `merge-nupkgs.py` (new helper) | N/A | Small Python 3 script (~50 lines) that merges `lib/`, TFM-specific `buildTransitive/`, and `<dependencies><group targetFramework="...">` entries from the SDK 10 `.nupkg` (`net9.0-*` + `net10.0-*`) into the SDK 11 `.nupkg` (`net11.0-*`). |
| `build.sh` | Lines 144–158 (iOS binding), 167–191 (6 `ANDROID_DEPS`, looping `net9.0-android net10.0-android`), 201–206 (ProGuard AAR paths in `bin/Release/net10.0-android`), 244–253 (`Datadog.Android.Binding`), 260–278 (`Datadog.Maui`) | Add a `run_dotnet_sdk10` helper (temp dir with `10.0.100` `global.json`, cleaned up via `trap`). For each package (`Datadog.iOS.Binding`, each `ANDROID_DEPS`, `Datadog.Android.Binding`, `Datadog.Maui`): (1) build & pack `net9.0-*` + `net10.0-*` under SDK 10 (keeping the sequential `for TFM in net9.0-android net10.0-android` loop for Maven cache lock safety), (2) build & pack `net11.0-*` under SDK 11, (3) merge both `.nupkg`s into `local-packages/` via `merge-nupkgs.py`. Update ProGuard extraction paths (lines 201–206) to `bin/Release/net11.0-android` right after the SDK 11 pass. |
| `setup.sh` | Lines 91, 93, 96, 170–179 (`10.*`), 190 (`maui` check), 204 (Xcode `>= 15`), 250 (Java `>= 17`), 328 (`--channel 10.0`), 362 (`sudo dotnet workload install maui`), 643 (`openjdk@17`), 750–751 (`platforms;android-34`, `build-tools;34.0.0`), 958 & 969 (`net10.0-ios` / `net10.0-android`), 1003 & 1008 | Check `dotnet --list-sdks` for **both** `10.*` and `11.*` and `dotnet --list-runtimes` for `Microsoft.NETCore.App 9.*`. Install `--channel 11.0`, `--channel 10.0`, and `--channel 9.0 --runtime dotnet`. Check and install `maui` workload under **both** SDK 11 and SDK 10 (via temp `10.0.100` `global.json`). Update Xcode check/guidance to `27.2+`, Java check/install to `JDK 21+` (`openjdk@21`), Android SDK packages to `platforms;android-35`, `platforms;android-36`, `platforms;android-37.0`, and `build-tools;37.0.0`. Update verification test builds (lines 958, 969) to `net11.0-ios` and `net11.0-android`. |
| `check.sh` | Line 53: `DOTNET_VERSION="10"`; lines 72–75: `--net9` only; lines 86, 91: help text | Change default `DOTNET_VERSION="11"`. Add `--net10` and `--net11` flags alongside `--net9`. Update help text and examples. (SDK 11 runs all three TFMs directly once `.NET 9` & `.NET 10` runtimes are installed.) |
| `verify-artifacts.sh` | Lines 157–196: checks 9 `.nupkg`s exist, `lib/.*Datadog.Android.Binding.dll`, `buildTransitive/.*Datadog.Android.Binding.targets`, `buildTransitive/.*datadog-merged.pro`, and runs `verify-no-embedded-deps.py` | Tighten NuGet structure assertions to explicitly verify **all three** TFMs (`net9.0-android`, `net10.0-android`, `net11.0-android` in Android `.nupkg`s; `net9.0-ios`, `net10.0-ios`, `net11.0-ios` in `Datadog.iOS.Binding`; all six in `Datadog.Maui`) AND all three `buildTransitive/net{9,10,11}.0-android/` entries in `Datadog.Android.Binding`. This guards `merge-nupkgs.py` against silently dropping a TFM. |
| `publish.sh` | Publishes the 9 `.nupkg` files from `local-packages/` by `SDK_VERSION` | **No change** (TFM-agnostic). |
| `prepare-release.sh` | Calls `build.sh`, `verify-artifacts.sh`, `check.sh` | Recommended: run `./check.sh` (`.NET 11` + native suites) plus `./check.sh --maui --net10` and `./check.sh --maui --net9` so every release verifies all three C# TFMs. |
| `bump-version.sh` | Replaces `<Version>` and `Datadog.*` `PackageReference` versions | **No change** (TFM-agnostic). |
| `update-native-sdk.sh`, `resolve-android-deps.sh`, `update-version-tracking.sh`, `upload-sdk-symbols.sh` | Audited via grep — zero `net9`/`net10`/`global.json` references | **No change**. |

### 6.3 Example App and Example Scripts (Piece 2 Compatibility + Piece 3)

| File | Current Lines / Facts | Concrete Change & Timing |
|---|---|---|
| `example/example.csproj` | Minimal SDK-conditioned `TargetFrameworks`, `SupportedOSPlatformVersion` `24.0` for `net11.0-android`, and `Microsoft.Extensions.Logging.Debug` `11.0.0` ref land in **Piece 2** (Section 6.1) to keep `example.slnx` / `verify:lint` green | **Piece 3**: Verify full `.NET 11` Debug/Release build, R8 `private-members` behavior (line 43), and iOS/Android runtime smoke tests (make any follow-up `example.csproj` / `example/MainPage.xaml.cs` / ProGuard adjustments discovered during app validation here). |
| `example/build.sh` | Line 42: `DOTNET_VERSION="10"`; lines 52–58, 80–83: `--net9` only; lines 116–117: `dotnet restore -p:TargetFramework="$RESTORE_TFM"`; lines 163–164: `.NET 10` actool workaround | **Piece 2 (minimal SDK-routing compatibility)**: Route `net9.0-*` and `net10.0-*` invocations through the temp `10.0.100` `global.json` wrapper (and `net11.0-*` through SDK 11) so existing GitLab jobs (`build:example-ios`, `build:example-android`, `build:example-ios-net9`, `build:example-android-net9`) stay green on P2's own PR once root `global.json` moves to `11.0.100`. **Piece 3**: Switch default `DOTNET_VERSION="11"`, add `--net10` and `--net11` alongside `--net9`, update help text/examples, and validate live iOS/Android runs. |
| `example/verify-pdb-strip.sh` | Line 61: hardcoded `IOS_TFM="net10.0-ios"` (invoked by GitLab `verify:pdb-strip-ios`, `.gitlab-ci.yml:95–101`) | **Piece 2 (minimal SDK-routing compatibility)**: Route `net10.0-ios` through the SDK 10 helper (or update it to run cleanly under the dual-SDK layout) so existing GitLab `verify:pdb-strip-ios` stays green on P2's PR. **Piece 3**: Add `--net10` / `--net11` flags and empirically verify CoreCLR PDB-strip behavior and ad-hoc signing on `net11.0-ios` (switching default to `net11.0-ios` only if CoreCLR Debug publish still bundles PDBs and passes ad-hoc signing). |
| `example/publish.sh` | Lines 130, 137, 267, 271–283: hardcoded `net10.0-ios` and `net10.0-android` (13 occurrences) | **Piece 3**: Parameterize `DOTNET_VERSION` defaulting to `11` with `--net9` / `--net10` / `--net11` flags (routing `--net9`/`--net10` via SDK 10 helper). Replace all hardcoded `net10.0-*` paths and `report_sdk_packages` prefix with `net${DOTNET_VERSION}.0-*`. |

### 6.4 CI Pipelines (Pre-P2 / With-P2 Provisioning + Piece 4 Matrix Expansion)

| File | Current Lines / Facts | Concrete Change & Timing |
|---|---|---|
| `.github/workflows/publish.yml` | Lines 25–31: `actions/setup-dotnet` with `9.x` and `10.x`, `global-json-file: global.json`; line 34: `dotnet workload install maui --skip-manifest-update` | **Land with (or ahead of) Piece 2**: Once P2 updates `global.json` to `11.0.100` and makes `build.sh` dual-SDK, line 34 would install `maui` only under SDK 11 and leave SDK 10 workloads missing on a clean GitHub runner. Add `11.x` to `dotnet-version` (`9.x`, `10.x`, `11.x`), install `maui` under **both** SDK 11 and SDK 10 (via a temp `10.0.100` `global.json` directory), and ensure Xcode 27.2, JDK 21+, and Android platforms `35`, `36`, `37.0` + `build-tools;37.0.0` are selected. **Verify in Piece 4** with a `dry_run: true` workflow run. |
| `.gitlab-ci.yml` | Lines 10–11: runner tag `macos:sequoia-arm64` (plus `specific:true` on line 12); jobs: `build:sdk`, `verify:artifacts`, `verify:lint` (line 42: `dotnet format --verify-no-changes`, without `example.slnx`), `test:maui`, `test:maui-net9`, `test:ios`, `test:android`, `build:example-ios`, `build:example-android`, `build:example-ios-net9` (lines 87–93), `verify:pdb-strip-ios` (lines 95–101), `build:example-android-net9` (lines 103–109) | **Pre-P2 gate & Piece 2**: Provision the GitLab macOS runner image (or update runner tags in P2) with macOS 26.6+ / Xcode 27.2 / JDK 21+ / Android API 35,36,37.0 / .NET SDKs 10 + 11 + both `maui` workload bands + `.NET 9` runtime **before P2 merges**, because existing PR jobs (`build:sdk`, `verify:lint`, `test:maui`, `build:example-*`, `verify:pdb-strip-ios`) immediately run on P2's PR. Also add `DEVELOPER_DIR` / Xcode 26.5 selection for `build:example-ios-net9` in **Piece 2** if the upgraded runners carry Xcode 27+ when P2 lands (see Section 9, Risk 1). **In Piece 4**: Expand the CI matrix — keep `test:maui-net9`, `build:example-ios-net9`, and `build:example-android-net9`, and add explicit `.NET 10` / `.NET 11` jobs (`test:maui-net10`, `build:example-ios-net10`, `build:example-android-net10` alongside the default `.NET 11` jobs `test:maui`, `build:example-ios`, `build:example-android`, `verify:pdb-strip-ios`). |

### 6.5 Documentation (Piece 5)

| File | Current Lines / Facts | Concrete Change |
|---|---|---|
| `README.md` | Line 15: `- .NET 9.0 or .NET 10.0`; line 16: `iOS 15.0+ / Android API 23+`; lines 576–591: `check.sh` & `example/build.sh` examples for `.NET 10` and `.NET 9` | Update Requirements to `.NET 9.0, .NET 10.0, or .NET 11.0` and `iOS 15.0+ / Android API 23+ (API 24+ on .NET 11)`. Update Testing and Example App command examples to default to `.NET 11` and show `--net10` and `--net9`. |
| `CONTRIBUTING.md` | Lines 36–51: macOS 13+, Xcode 15+, `.NET 10 SDK`, `global.json` note ("won't use a .NET 9 or .NET 11 SDK"); line 72: Java JDK 17+; lines 329–355: build/run examples for `.NET 10` and `.NET 9` | Update Prerequisites to macOS 26.6+, Xcode 27.2+, JDK 21+, Android API 35/36/37.0 + build-tools 37.0.0, and explain the dual-SDK setup (`.NET 11` SDK pinned in `global.json` + `.NET 10` SDK for `net9.0-*`/`net10.0-*` + `.NET 9` runtime for `--net9` tests). Update example commands to include `.NET 11`, `--net10`, and `--net9`. |
| `SPEC.md` | Line 8: `**Target Frameworks**: net10.0-ios, net10.0-android`; lines 527, 787, 857–858: `net10.0-*` only | Update to document the full `net9.0-*` / `net10.0-*` / `net11.0-*` matrix, Android API 24 minimum on `.NET 11`, and the split-SDK build + `.nupkg` merge architecture in `build.sh`. |
| `AGENTS.md` | Line 590: `obj/Release/net10.0-android/generated/src/`; build/test sections assume single-SDK `build.sh` | Update generated path example, document the dual-SDK (10 + 11) + `merge-nupkgs.py` build model, JDK 21+ / Xcode 27.2 / Android API 35+36+37.0 requirements, and CoreCLR-on-.NET-11 notes for symbol targets. |
| `SYMBOLS.md` | Lines 33, 40, 72, 142, 151, 155, 158–159, 178, 187–188, 191, 258, 268, 278, 285, 315: `net10.0-*` examples and Mono-default descriptions for `.NET 9 and 10` | Update publish examples to `net11.0-*` (or note `net9.0`/`net10.0`/`net11.0`) and explicitly document that on **`.NET 11`**, CoreCLR replaces Mono — so `DatadogUploadAndroidNativeSymbols` applies to `.NET 9`/`.NET 10` (Mono AOT) only, and Android R8 mapping upload on `.NET 11` uses service+version correlation (no `datadog.buildId` shipped under CoreCLR). |
| `NATIVE_SDK_VERSIONS.md` | Audited via grep — zero `.NET` TFM references | **No change**. |

---

## 7. Ordering and Dependencies Between the Four Implementation Pieces

Each follow-up piece ships as its own reviewable draft PR against `develop`:

```text
[P1: Upgrade Plan (this PR)]
            │
            ▼
[Pre-P2 Gate: Provision GitLab macOS runners (SDKs 10+11, both MAUI workloads, JDK 21, Xcode 27.2, Android 35/36/37.0)]
            │
            ▼
[P2: Core SDK / Bindings / Tests / Root Scripts / Gradle 8.5+ / minimal example compat / publish.yml dual-SDK setup]
            │
            ▼
[P3: Example App Ergonomics (example/*.sh defaults/flags, publish.sh) & Full .NET 11 App Validation]
            │
            ▼
[P4: CI Matrix Expansion (.gitlab-ci.yml explicit net10/net11 jobs & publish.yml dry-run verification)]
            │
            ▼
[P5: Documentation Updates]
```

- **Pre-P2 / with-P2 CI Provisioning Gate** (required before P2 merges):
  - Provision GitLab macOS runners with `.NET 10` + `.NET 11` SDKs, both `maui` workload bands, `.NET 9` runtime, JDK 21+, Xcode 27.2 (plus side-by-side Xcode 26.5 for `build:example-ios-net9`), and Android platforms `35`, `36`, `37.0` + `build-tools;37.0.0`, because existing GitLab PR jobs (`build:sdk`, `verify:lint`, `test:maui`, `build:example-ios`, `build:example-android`, `build:example-ios-net9`, `build:example-android-net9`, `verify:pdb-strip-ios`) immediately run on P2's PR.
  - Land the `.github/workflows/publish.yml` `actions/setup-dotnet` (`9.x`, `10.x`, `11.x`) and dual-workload (`maui` under SDK 11 and SDK 10) installation update **with (or ahead of) Piece 2** so clean GitHub runners never lack SDK 10's mobile workloads once `global.json` moves to `11.0.100`.
- **Piece 2 — Core TFMs, bindings, SDK pin, Gradle wrapper, root scripts, and minimal example/CI compatibility** (depends on P1 merged + Pre-P2 runner gate):
  - Updates `global.json`, all 9 binding/meta-package `.csproj` files, `Datadog.Maui.Tests` + `Fixtures.CrossAssembly`, `native-wrappers/android/gradle/wrapper/gradle-wrapper.properties` (bump from `8.4` to `8.5+` for JDK 21, or fallback scoping JDK 17 to `./gradlew`), adds `merge-nupkgs.py`, updates `build.sh`, `setup.sh`, `check.sh`, `verify-artifacts.sh`, `prepare-release.sh`, and updates `.github/workflows/publish.yml` dual-SDK/workload setup (if not landed ahead of P2).
  - Applies minimal dual-SDK compatibility in `example/` and `.gitlab-ci.yml` so every existing GitLab PR job stays green on P2's own PR:
    - `example/example.csproj`: SDK-conditioned `<TargetFrameworks>`, Android `SupportedOSPlatformVersion` `24.0` (`net11.0`), and conditional `Microsoft.Extensions.Logging.Debug` `11.0.0` reference (needed because `example.slnx:2` includes `example/example.csproj` and both `build.sh:83` `--check-format` and GitLab `verify:lint` at `.gitlab-ci.yml:42` restore `example.slnx` under root `global.json`).
    - `example/build.sh` & `example/verify-pdb-strip.sh`: minimal SDK-routing compatibility (routing `net9.0-*` and `net10.0-*` builds through the temp `10.0.100` `global.json` helper, while routing `net11.0-*` through SDK 11) so `build:example-ios`, `build:example-android`, `build:example-ios-net9`, `build:example-android-net9`, and `verify:pdb-strip-ios` do not fail under SDK 11.
    - `.gitlab-ci.yml`: add `DEVELOPER_DIR` / Xcode 26.5 selection for `build:example-ios-net9` (lines 87–93) if the upgraded runners carry Xcode 27+ when P2 lands.
    - *(Alternative: if `example/*` must stay out of Piece 2, defer bumping root `global.json` to `11.0.100` until Piece 3 and drive SDK 11 via a temp `11.0.100` `global.json` in `build.sh` during Piece 2.)*
  - **Exit gate**: `./build.sh` produces all 9 `.nupkg`s containing all three TFMs; `./gradlew :datadogwrapper:assembleRelease :datadogwrapper:test` succeeds under JDK 21; `./verify-artifacts.sh` passes all checks (including 3-TFM assertions); `./check.sh --maui` passes on `--net9`, `--net10`, and `--net11`; `./build.sh --check-format` / GitLab `verify:lint` pass under SDK 11; and all existing GitLab PR jobs (`build:example-*`, `verify:pdb-strip-ios`) stay green.
- **Piece 3 — Example app `.NET 11` ergonomics and full app validation** (depends on P2 merged):
  - Updates `example/publish.sh`, `example/MainPage.xaml.cs` (if needed), switches `example/build.sh` and `example/verify-pdb-strip.sh` defaults/flags (`DOTNET_VERSION="11"`, `--net10` / `--net11`, help text), and makes any ProGuard / `example.csproj` adjustments surfaced during runtime validation.
  - **Exit gate**: Example app builds and runs on iOS (Simulator, Xcode 27.2) and Android (Emulator) under `.NET 11` with logs reaching Datadog / local mock server; `example/build.sh` works for `--net11`, `--net10`, and `--net9` (Android; iOS where Xcode 26.5 is available); Release builds with R8 `private-members` and symbol targets (`dd_debug_ids.json`, `mapping.txt`, dSYM) verified; `verify-pdb-strip.sh` verified on CoreCLR.
- **Piece 4 — CI matrix expansion** (depends on P2 + P3 merged):
  - Adds the new explicit `.NET 10` / `.NET 11` GitLab matrix jobs (`test:maui-net10`, `build:example-ios-net10`, `build:example-android-net10`) in `.gitlab-ci.yml` and runs end-to-end validation of `.github/workflows/publish.yml`.
  - **Exit gate**: Full GitLab pipeline green across all `.NET 9`, `.NET 10`, and `.NET 11` jobs (including `verify:lint` and `verify:artifacts`); GitHub Actions `Publish to NuGet` workflow green in `dry_run: true` mode.
- **Piece 5 — Documentation** (depends on P2 + P3 + P4 merged so docs reflect the exact final flags and CI behavior):
  - Updates `README.md`, `CONTRIBUTING.md`, `SPEC.md`, `AGENTS.md`, and `SYMBOLS.md`.
  - **Exit gate**: Grep audit confirms no doc still describes the supported matrix as `.NET 9 + .NET 10` only, and all documented commands match the merged scripts.

---

## 8. Validation Matrix

| Claim / Requirement | Reproducible Command | Expected Outcome | Piece |
|---|---|---|---|
| All 9 NuGet packages built for `net9.0-*`, `net10.0-*`, `net11.0-*` | `./build.sh` | Exit `0`; all 9 `.nupkg`s in `local-packages/` | P2 |
| Package TFM completeness, `buildTransitive` ProGuard rules for all 3 Android TFMs, no embedded NuGet classes | `./verify-artifacts.sh` | Exit `0`; all 3 TFMs verified in `.nupkg` `lib/`, `.nuspec`, and `buildTransitive/` | P2 |
| C# linting clean under `.NET 11` SDK (no `NETSDK1202`) | `./build.sh --check-format` | Exit `0`; zero formatting diffs | P2 |
| C# unit tests pass on all 3 TFMs + `DebugIdManifestGenerator.Tests` | `./check.sh --maui --net11 && ./check.sh --maui --net10 && ./check.sh --maui --net9` | Exit `0`; 364/364 passed per TFM + 218/218 generator/target tests | P2 |
| Native Android wrapper builds & tests under JDK 21 (Gradle 8.5+) and native Swift tests pass | `(cd native-wrappers/android && ./gradlew :datadogwrapper:assembleRelease :datadogwrapper:test)` and `./check.sh --ios --android` | Exit `0` under JDK 21 (no Gradle 8.4 Java 21 incompatibility) | P2 |
| Fresh environment setup installs dual SDKs (10 + 11), runtime 9, both MAUI workloads, JDK 21, Android API 35/36/37.0 | `./setup.sh --verify` | Exit `0`; verification builds pass for `net11.0-ios` and `net11.0-android` | P2 |
| Example app builds & runs on iOS and Android under `.NET 11` and sends logs | `cd example && ./build.sh --ios --run` and `./build.sh --android --run` | App launches cleanly (no Xcode 27 UIScene crash); logs arrive at Datadog / mock intake | P3 |
| Example app still builds for `.NET 10` and `.NET 9` | `cd example && ./build.sh --ios --net10 && ./build.sh --android --net10 && ./build.sh --android --net9` (+ `--ios --net9` with Xcode 26.5) | Exit `0` for each | P3 |
| Release R8 (`private-members`) + symbol pipeline works on `.NET 11` | `cd example && ./publish.sh --android --no-upload && ./publish.sh --ios --no-upload` | Exit `0`; `dd_debug_ids.json`, `mapping.txt`, and `.dSYM` produced; ProGuard keeps Datadog + `JavaThrower` | P3 |
| iOS PDB strip regression guard validated | `cd example && ./verify-pdb-strip.sh` | Exit `0` (with CoreCLR behavior confirmed in P3) | P3 |
| GitLab CI green for full 3-TFM matrix | GitLab pipeline on P4 PR | All build, verify, lint, test, and example jobs green | P4 |
| GitHub Actions publish pipeline green | `Publish to NuGet` workflow (`dry_run: true`) | Exit `0`; artifacts contain 3-TFM `.nupkg`s | P4 |
| No stale `.NET 9 + .NET 10 only` docs remain | `grep -rnE '\.NET 9\|\.NET 10\|net9\|net10' *.md` | All references accurately reflect `.NET 9 + 10 + 11` | P5 |

---

## 9. Risks and Mitigations

| # | Risk | Impact | Mitigation |
|---|---|---|---|
| 1 | **`build:example-ios-net9` requires Xcode 26.5, while `net11.0-ios` requires Xcode 27.2** (proven in Section 3.3, Finding 3). | Running `example/build.sh --ios --net9` on an Xcode 27.2-only runner fails with `This version of .NET for iOS (26.5.9004) requires Xcode 26.5`. Note: `Datadog.iOS.Binding` and `Datadog.Maui` *library* builds for `net9.0-ios` still succeed on Xcode 27.2. | Keep Xcode 26.5 installed side-by-side on the GitLab macOS runner and set `DEVELOPER_DIR=/Applications/Xcode_26.5.app/Contents/Developer` for `build:example-ios-net9` (or route `build:example-ios-net9` to a runner tag with Xcode 26.5). |
| 2 | **GitLab macOS runner (`macos:sequoia-arm64`) and `.github/workflows/publish.yml` must support dual-SDK builds as soon as P2 lands.** | Existing GitLab jobs (`build:sdk`, `verify:lint`, `test:maui`) immediately invoke the dual-SDK `build.sh` on P2's PR, and a clean GitHub runner would only install SDK 11 workloads (missing SDK 10 `maui`) once `global.json` moves to `11.0.100`. | Treat runner provisioning (macOS 26.6+, Xcode 27.2, JDK 21+, Android API 35/36/37.0, SDKs 10 + 11, both `maui` workloads, runtime 9) as a **pre-P2 merge gate**, and land the `.github/workflows/publish.yml` `setup-dotnet` (`10.x` + `11.x`) and dual-workload install update **with (or ahead of) P2** rather than deferring it to P4. |
| 3 | **Custom `.nupkg` merge (`merge-nupkgs.py`) could produce malformed `.nuspec` or omit `buildTransitive` / `[Content_Types].xml` entries.** | Downstream NuGet restore failures or missing ProGuard rules on one TFM. | Keep `merge-nupkgs.py` minimal (merge only `lib/`, TFM-specific `buildTransitive/`, `build/`, and `<dependencies><group>`, taking the union of `[Content_Types].xml` extensions), validate every package in `verify-artifacts.sh`, and prove end-to-end restore by consuming the merged packages in `example/` across all three TFMs. |
| 4 | **CoreCLR replacing Mono in `.NET 11` changes Android symbol upload behavior and possibly iOS Debug PDB bundling.** | `DatadogUploadAndroidNativeSymbols` is a no-op on `.NET 11` Android; `datadog.buildId` is skipped on `.NET 11` Android (falls back to service+version mapping upload); `verify-pdb-strip.sh` hit `MT7139` on a fresh `.NET 11` template. | Document the Android CoreCLR behavior transparently in `SYMBOLS.md`; empirically verify `example/verify-pdb-strip.sh` and `example/publish.sh` on `net11.0-ios` and `net11.0-android` in P3; open a follow-up task if CoreCLR build-ID-keyed Android mapping upload is desired. |
| 5 | **Android R8 `AndroidR8ObfuscationMode=private-members` default in `.NET 11`.** | Aggressive R8 optimization/renaming could strip a reflection- or JNI-called Datadog member in Release builds. | Run `example/publish.sh --android --no-upload` on `net11.0-android` in P3 and smoke-test the Release APK on an Android emulator (including `NativeCrashHelper.TriggerNativeCrash` and log/RUM delivery). |
| 6 | **`.NET 9` is EOL (2026-11-10) and emits `warning NETSDK1202` under SDK 10.** | Warnings in build logs; future `.NET 10` servicing bands could eventually drop `net9.0` workload manifests. | Keep `net9.0-*` working on `10.0.4xx` now as requested, avoid `WarningsAsErrors` on `NETSDK1202` for the SDK 10 pass, and pin/record the working `10.0.4xx` workload version in CI if needed. |
| 7 | **Gradle `8.4` (`native-wrappers/android/gradle/wrapper/gradle-wrapper.properties:3`) cannot run on JDK 21**, which `.NET 11` Android requires. | `./build.sh` (native Android AAR build) and `./check.sh --android` fail when `JAVA_HOME` is bumped to JDK 21. | **Recommended (P2)**: Bump `gradle-wrapper.properties` to `gradle-8.5-bin.zip` (newer 8.x only if the AGP `8.2.0` + Kotlin `1.9.0` build stays clean) and verify `./gradlew :datadogwrapper:assembleRelease :datadogwrapper:test` on JDK 21. **Fallback**: Keep JDK 17 scoped to `./gradlew` calls in `build.sh` / `check.sh` while pointing `.NET 11` Android builds at JDK 21 (`-p:JavaSdkDirectory=...` / `JAVA_HOME`). |

---

## 10. Rollback Plan

Because the upgrade lands in five independent PRs against `develop` and never removes `net9.0-*` or `net10.0-*`:

- **Before any NuGet release**: Each piece (P2, P3, P4, P5) can be cleanly reverted via `git revert` in reverse dependency order (P5 → P4 → P3 → P2). Reverting P2 restores `global.json` to `10.0.100` and returns `build.sh` to single-SDK builds immediately.
- **After a NuGet release containing `net11.0-*`**:
  - Existing `.NET 9` and `.NET 10` consumers are unaffected because their `lib/net9.0-*` and `lib/net10.0-*` assemblies are still built by the exact same `.NET 10` SDK band as before.
  - If a `.NET 11`-specific regression is discovered post-release, either ship a patch version fixing the `net11.0-*` target or revert P2–P4 on `develop` and cut a patch release dropping `net11.0-*` temporarily while keeping `net9.0-*` and `net10.0-*` intact.
