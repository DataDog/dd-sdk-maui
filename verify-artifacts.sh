#!/bin/bash
# Unless explicitly stated otherwise all files in this repository are licensed under the Apache-2.0 License.
# This product includes software developed at Datadog (https://www.datadoghq.com/)
# Copyright 2026 - Present Datadog, Inc.
#
# verify-artifacts.sh
#
# Validates build artifacts produced by build.sh:
#   - NuGet packages exist in local-packages/
#   - ProGuard rules contain the required keep directives
#   - NuGet package structure includes the .targets + merged rules for propagation
#   - Shipped AARs don't embed classes that consumers already get via NuGet
#
# Run after build.sh. Does NOT run unit tests (use check.sh for that).
#
# Usage:
#   ./verify-artifacts.sh              # Run all checks
#   ./verify-artifacts.sh --nuget      # NuGet existence + structure only
#   ./verify-artifacts.sh --proguard   # ProGuard rules content only
#   ./verify-artifacts.sh -h           # Help

# Colors for output
RED='\033[0;31m'
GREEN='\033[0;32m'
YELLOW='\033[1;33m'
BLUE='\033[0;34m'
NC='\033[0m'

log_section() {
    echo ""
    echo -e "${BLUE}━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━${NC}"
    echo -e "${BLUE}▶ $1${NC}"
    echo -e "${BLUE}━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━${NC}"
}

log_pass() { echo -e "  ${GREEN}✓${NC} $1"; }
log_fail() { echo -e "  ${RED}✗${NC} $1"; }
log_warn() { echo -e "  ${YELLOW}⚠${NC} $1"; }

SCRIPT_DIR="$( cd "$( dirname "${BASH_SOURCE[0]}" )" && pwd )"
cd "$SCRIPT_DIR"

# Load version references
source "$SCRIPT_DIR/versions.properties"

# ── Argument parsing ─────────────────────────────────────────────────────────

RUN_NUGET=false
RUN_PROGUARD=false
RUN_DEPS=false
RUN_ALL=true

while [[ $# -gt 0 ]]; do
    case $1 in
        --nuget)
            RUN_NUGET=true
            RUN_ALL=false
            shift
            ;;
        --proguard)
            RUN_PROGUARD=true
            RUN_ALL=false
            shift
            ;;
        --deps)
            RUN_DEPS=true
            RUN_ALL=false
            shift
            ;;
        -h|--help)
            echo "Usage: ./verify-artifacts.sh [OPTIONS]"
            echo ""
            echo "Validates build artifacts produced by build.sh."
            echo "With no options, all checks are run."
            echo ""
            echo "Options:"
            echo "  --nuget      Check NuGet package existence and structure"
            echo "  --proguard   Check ProGuard rules content and completeness"
            echo "  --deps       Check Android transitive dependency version alignment"
            echo "  -h, --help   Show this help message"
            exit 0
            ;;
        *)
            echo -e "${RED}Unknown option: $1${NC}"
            echo "Run ./verify-artifacts.sh --help for usage"
            exit 1
            ;;
    esac
done

if [ "$RUN_ALL" = true ]; then
    RUN_NUGET=true
    RUN_PROGUARD=true
    RUN_DEPS=true
fi

FAILED=0

# ── Helper: assert a file exists ─────────────────────────────────────────────

assert_file() {
    local label="$1"
    local path="$2"
    if [ -f "$path" ]; then
        log_pass "$label"
        return 0
    else
        log_fail "$label  →  not found: $path"
        FAILED=1
        return 1
    fi
}

# ── Helper: assert a pattern exists in a file ────────────────────────────────

assert_pattern() {
    local label="$1"
    local file="$2"
    local pattern="$3"
    if grep -q "$pattern" "$file" 2>/dev/null; then
        log_pass "$label"
        return 0
    else
        log_fail "$label  →  pattern not found: $pattern"
        FAILED=1
        return 1
    fi
}

# ── Helper: assert a path exists inside a .nupkg ─────────────────────────────

assert_nupkg_contains() {
    local label="$1"
    local nupkg="$2"
    local inner_path="$3"
    if unzip -l "$nupkg" 2>/dev/null | grep -q "$inner_path"; then
        log_pass "$label"
        return 0
    else
        log_fail "$label  →  missing from $(basename "$nupkg"): $inner_path"
        FAILED=1
        return 1
    fi
}

# ── Helper: assert a TFM dependency group exists in a .nupkg's .nuspec ───────

assert_nuspec_has_tfm() {
    local label="$1"
    local nupkg="$2"
    local tfm_prefix="$3"
    if unzip -p "$nupkg" "*.nuspec" 2>/dev/null | grep -q "targetFramework=\"${tfm_prefix}"; then
        log_pass "$label"
        return 0
    else
        log_fail "$label  →  missing targetFramework group '${tfm_prefix}*' in $(basename "$nupkg") .nuspec"
        FAILED=1
        return 1
    fi
}

# ════════════════════════════════════════════════════════════════════════════
# NUGET CHECKS
# ════════════════════════════════════════════════════════════════════════════

NUGET_RESULT=0

if [ "$RUN_NUGET" = true ]; then

    # ── 1. All packages must be present ──────────────────────────────────────
    log_section "NuGet packages exist"

    PACKAGES=(
        "Datadog.iOS.Binding.${SDK_VERSION}.nupkg"
        "Datadog.Android.Internal.${SDK_VERSION}.nupkg"
        "Datadog.Android.Core.${SDK_VERSION}.nupkg"
        "Datadog.Android.Logs.${SDK_VERSION}.nupkg"
        "Datadog.Android.Trace.${SDK_VERSION}.nupkg"
        "Datadog.Android.Rum.${SDK_VERSION}.nupkg"
        "Datadog.Android.SessionReplay.${SDK_VERSION}.nupkg"
        "Datadog.Android.Binding.${SDK_VERSION}.nupkg"
        "Datadog.Maui.${SDK_VERSION}.nupkg"
    )

    for pkg in "${PACKAGES[@]}"; do
        assert_file "$pkg" "local-packages/$pkg" || NUGET_RESULT=1
    done

    # ── 2. Multi-TFM NuGet completeness (net9 / net10 / net11) ───────────────
    log_section "Multi-TFM NuGet completeness"

    IOS_PKG="local-packages/Datadog.iOS.Binding.${SDK_VERSION}.nupkg"
    if [ -f "$IOS_PKG" ]; then
        for tfm in net9.0-ios net10.0-ios net11.0-ios; do
            assert_nupkg_contains \
                "Datadog.iOS.Binding lib/${tfm}*/Datadog.iOS.Binding.dll" \
                "$IOS_PKG" \
                "lib/${tfm}[^/]*/Datadog\.iOS\.Binding\.dll" || NUGET_RESULT=1
            assert_nuspec_has_tfm \
                "Datadog.iOS.Binding .nuspec group ${tfm}" \
                "$IOS_PKG" \
                "$tfm" || NUGET_RESULT=1
        done
    fi

    ANDROID_PACKAGES=(
        "Datadog.Android.Internal"
        "Datadog.Android.Core"
        "Datadog.Android.Logs"
        "Datadog.Android.Trace"
        "Datadog.Android.Rum"
        "Datadog.Android.SessionReplay"
        "Datadog.Android.Binding"
    )

    for pkg_id in "${ANDROID_PACKAGES[@]}"; do
        pkg_path="local-packages/${pkg_id}.${SDK_VERSION}.nupkg"
        if [ -f "$pkg_path" ]; then
            for tfm in net9.0-android net10.0-android net11.0-android; do
                assert_nupkg_contains \
                    "${pkg_id} lib/${tfm}*/${pkg_id}.dll" \
                    "$pkg_path" \
                    "lib/${tfm}[^/]*/${pkg_id//./\.}\.dll" || NUGET_RESULT=1
                assert_nuspec_has_tfm \
                    "${pkg_id} .nuspec group ${tfm}" \
                    "$pkg_path" \
                    "$tfm" || NUGET_RESULT=1
            done
        fi
    done

    MAUI_PKG="local-packages/Datadog.Maui.${SDK_VERSION}.nupkg"
    if [ -f "$MAUI_PKG" ]; then
        for tfm in net9.0-ios net10.0-ios net11.0-ios net9.0-android net10.0-android net11.0-android; do
            assert_nupkg_contains \
                "Datadog.Maui lib/${tfm}*/Datadog.Maui.dll" \
                "$MAUI_PKG" \
                "lib/${tfm}[^/]*/Datadog\.Maui\.dll" || NUGET_RESULT=1
            assert_nuspec_has_tfm \
                "Datadog.Maui .nuspec group ${tfm}" \
                "$MAUI_PKG" \
                "$tfm" || NUGET_RESULT=1
        done
    fi

    # ── 2b. Android Binding buildTransitive structure ────────────────────────
    log_section "Datadog.Android.Binding NuGet structure"

    BINDING_PKG="local-packages/Datadog.Android.Binding.${SDK_VERSION}.nupkg"

    if [ -f "$BINDING_PKG" ]; then
        for tfm in net9.0-android net10.0-android net11.0-android; do
            # .targets file — injects ProGuard rules into consuming app builds
            assert_nupkg_contains \
                "buildTransitive/${tfm}*/Datadog.Android.Binding.targets" \
                "$BINDING_PKG" \
                "buildTransitive/${tfm}[^/]*/Datadog\.Android\.Binding\.targets" || NUGET_RESULT=1

            # Merged ProGuard rules file — must be under buildTransitive alongside .targets
            assert_nupkg_contains \
                "buildTransitive/${tfm}*/proguard/datadog-merged.pro" \
                "$BINDING_PKG" \
                "buildTransitive/${tfm}[^/]*/proguard/datadog-merged\.pro" || NUGET_RESULT=1
        done
    else
        log_warn "Skipping structure checks — Datadog.Android.Binding.${SDK_VERSION}.nupkg not found"
        NUGET_RESULT=1
    fi

    # ── 3. No NuGet-provided classes embedded in our AARs ────────────────────
    #
    # Consumers get okhttp/okio/gson/Kotlin/AndroidX as NuGet PackageReferences. If we
    # ALSO package one as an AndroidMavenLibrary, its classes land inside our AAR where
    # NuGet cannot version-resolve them, and any app pulling a different version of that
    # library fails dex-merge with a duplicate-class error it cannot fix. See issue #72.
    log_section "No embedded NuGet-provided dependencies"

    if [ ! -f "$SCRIPT_DIR/verify-no-embedded-deps.py" ]; then
        log_fail "verify-no-embedded-deps.py not found — the guard cannot run"
        NUGET_RESULT=1
    elif ! command -v python3 &> /dev/null; then
        log_fail "python3 is required but not found — the guard cannot run"
        NUGET_RESULT=1
    elif ls local-packages/*.nupkg >/dev/null 2>&1; then
        python3 "$SCRIPT_DIR/verify-no-embedded-deps.py" local-packages/*.nupkg || NUGET_RESULT=1
    else
        log_warn "No packages in local-packages/ — run ./build.sh first"
        NUGET_RESULT=1
    fi

fi

# ════════════════════════════════════════════════════════════════════════════
# PROGUARD CHECKS
# ════════════════════════════════════════════════════════════════════════════

PROGUARD_RESULT=0

if [ "$RUN_PROGUARD" = true ]; then

    # ── 4. Current proguard.txt baseline ─────────────────────────────────────
    # These rules are already committed. They must never regress.
    log_section "ProGuard baseline rules (Transforms/proguard.txt)"

    CURRENT_RULES="bindings/Datadog.Android.Binding/Transforms/proguard.txt"

    if [ -f "$CURRENT_RULES" ]; then
        assert_pattern "keep com.datadog.** classes"      "$CURRENT_RULES" "keep class com.datadog\.\*\*"       || PROGUARD_RESULT=1
        assert_pattern "keep com.datadog.** interfaces"   "$CURRENT_RULES" "keep interface com.datadog\.\*\*"   || PROGUARD_RESULT=1
        # Kotlin metadata — required for Kotlin stdlib reflection
        assert_pattern "keep kotlin.Metadata"             "$CURRENT_RULES" "kotlin.Metadata"                    || PROGUARD_RESULT=1
        # JvmStatic annotation — ensures @JvmStatic methods are retained
        assert_pattern "keepclassmembers @JvmStatic"      "$CURRENT_RULES" "@kotlin.jvm.JvmStatic"              || PROGUARD_RESULT=1
    else
        log_fail "Transforms/proguard.txt not found — has it been deleted?"
        PROGUARD_RESULT=1
    fi

    # ── 5. Merged ProGuard rules file ─────────────────────────────────────────
    log_section "Merged ProGuard rules (proguard/datadog-merged.pro)"

    MERGED_RULES="bindings/Datadog.Android.Binding/proguard/datadog-merged.pro"

    if [ -f "$MERGED_RULES" ]; then
        assert_pattern "keep com.datadog.** classes"      "$MERGED_RULES" "keep class com.datadog\.\*\*"       || PROGUARD_RESULT=1
        assert_pattern "keep com.datadog.** interfaces"   "$MERGED_RULES" "keep interface com.datadog\.\*\*"   || PROGUARD_RESULT=1
        assert_pattern "keep kotlin.Metadata"             "$MERGED_RULES" "kotlin.Metadata"                    || PROGUARD_RESULT=1
        # At least the Datadog namespace must be protected
        assert_pattern "upstream Datadog namespace kept"  "$MERGED_RULES" "com.datadog."                        || PROGUARD_RESULT=1
    else
        log_fail "proguard/datadog-merged.pro not found"
        log_warn "  This file is generated by the ProGuard extraction step in build.sh."
        log_warn "  Implement that step and re-run build.sh to generate it."
        PROGUARD_RESULT=1
    fi

fi

# ════════════════════════════════════════════════════════════════════════════
# TRANSITIVE DEPENDENCY CHECKS
# ════════════════════════════════════════════════════════════════════════════

DEPS_RESULT=0

if [ "$RUN_DEPS" = true ]; then

    log_section "Android transitive dependency alignment"

    if [ -f "$SCRIPT_DIR/resolve-android-deps.sh" ] && [ -f "$SCRIPT_DIR/android-transitive-deps.json" ]; then
        # Capture output instead of piping into tail: without pipefail, the `if`
        # would test tail's exit status and drift would never be reported.
        DEPS_EXIT=0
        DEPS_OUTPUT=$("$SCRIPT_DIR/resolve-android-deps.sh" --check 2>&1) || DEPS_EXIT=$?
        echo "$DEPS_OUTPUT" | tail -n +7
        if [ "$DEPS_EXIT" -eq 0 ] && echo "$DEPS_OUTPUT" | grep -q "NuGet PackageReference versions need updating"; then
            # Known upstream gap (no NuGet release covers the resolved Maven version yet): warn, don't fail.
            log_warn "Transitive dependency versions match the mapping, but some NuGet packages lag behind Maven (see above)"
        elif [ "$DEPS_EXIT" -eq 0 ]; then
            log_pass "Transitive dependency versions match the mapping"
        else
            log_fail "Transitive dependency drift detected"
            log_warn "  Run ./resolve-android-deps.sh to update the mapping and csproj files"
            DEPS_RESULT=1
        fi
    else
        log_warn "resolve-android-deps.sh or android-transitive-deps.json not found — skipping"
    fi

fi

# ════════════════════════════════════════════════════════════════════════════
# Summary
# ════════════════════════════════════════════════════════════════════════════

log_section "Results"

if [ "$RUN_NUGET" = true ]; then
    if [ "$NUGET_RESULT" -eq 0 ]; then
        echo -e "  ${GREEN}✓${NC} NuGet checks"
    else
        echo -e "  ${RED}✗${NC} NuGet checks"
    fi
fi

if [ "$RUN_PROGUARD" = true ]; then
    if [ "$PROGUARD_RESULT" -eq 0 ]; then
        echo -e "  ${GREEN}✓${NC} ProGuard checks"
    else
        echo -e "  ${RED}✗${NC} ProGuard checks"
    fi
fi

if [ "$RUN_DEPS" = true ]; then
    if [ "$DEPS_RESULT" -eq 0 ]; then
        echo -e "  ${GREEN}✓${NC} Dependency alignment checks"
    else
        echo -e "  ${RED}✗${NC} Dependency alignment checks"
    fi
fi

echo ""

[ "$NUGET_RESULT" -ne 0 ] && FAILED=1
[ "$PROGUARD_RESULT" -ne 0 ] && FAILED=1
[ "$DEPS_RESULT" -ne 0 ] && FAILED=1

if [ "$FAILED" -ne 0 ]; then
    echo -e "${RED}Some checks failed.${NC}"
    exit 1
else
    echo -e "${GREEN}All checks passed.${NC}"
fi
