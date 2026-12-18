#!/bin/bash
# Unless explicitly stated otherwise all files in this repository are licensed under the Apache-2.0 License.
# This product includes software developed at Datadog (https://www.datadoghq.com/)
# Copyright 2026 - Present Datadog, Inc.
set -e

# Color codes for terminal output
RED='\033[0;31m'
GREEN='\033[0;32m'
YELLOW='\033[1;33m'
BLUE='\033[0;34m'
NC='\033[0m' # No Color

# Prevent running as root/sudo - many tools (Homebrew, sdkmanager) refuse to run as root
if [ "$EUID" -eq 0 ]; then
    echo ""
    echo -e "${RED}✗ Error: Do not run this script with sudo${NC}"
    echo ""
    echo "This script should be run as your normal user:"
    echo "  ./setup.sh"
    echo ""
    echo "The script will ask for your password (via sudo) only when"
    echo "specific steps require elevated privileges."
    echo ""
    exit 2
fi

# State variables (will be set by detection functions)
DOTNET_INSTALLED=false
DOTNET11_INSTALLED=false
DOTNET10_INSTALLED=false
DOTNET9_RUNTIME_INSTALLED=false
MAUI_INSTALLED=false
MAUI11_INSTALLED=false
MAUI10_INSTALLED=false
XCODE_INSTALLED=false
CLI_TOOLS_INSTALLED=false
IOS_SIMULATOR_AVAILABLE=false
JAVA_INSTALLED=false
ANDROID_SDK_INSTALLED=false
ANDROID_AVD_AVAILABLE=false
PYTHON_INSTALLED=false

# Temp directory with a 10.0.400 global.json for inspecting/installing the .NET 10
# MAUI workload band without mutating the repository global.json.
SDK10_CTX_DIR="$(mktemp -d)"
cat > "$SDK10_CTX_DIR/global.json" <<'EOF'
{
  "sdk": {
    "version": "10.0.400",
    "rollForward": "latestFeature",
    "allowPrerelease": false
  }
}
EOF
trap 'rm -rf "$SDK10_CTX_DIR"' EXIT

run_dotnet_sdk10() {
    (cd "$SDK10_CTX_DIR" && dotnet "$@")
}

# State variables for verification and flags
VERIFICATION_PASSED=""  # "" = not run, true = passed, false = failed
IOS_BUILD_PASSED=false
ANDROID_BUILD_PASSED=false
SHOW_HELP=false
VERIFY_ONLY=false
RUN_VERIFICATION=false

# Utility functions
print_header() {
    local text="$1"
    echo ""
    echo "━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━"
    echo " $text"
    echo "━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━"
    echo ""
}

print_status() {
    local label="$1"
    local value="$2"
    local color="$3"

    local symbol
    local color_code

    case "$color" in
        "green")
            symbol="✓"
            color_code="$GREEN"
            ;;
        "red")
            symbol="✗"
            color_code="$RED"
            ;;
        "yellow")
            symbol="⚠"
            color_code="$YELLOW"
            ;;
    esac

    # Format: symbol label (padded to 30 chars) value
    printf "${color_code}%-2s %-28s %s${NC}\n" "$symbol" "$label" "$value"
}

print_summary() {
    echo ""
    print_header "Summary"

    # Count missing required dependencies
    local missing=()

    [ "$DOTNET11_INSTALLED" = false ] && missing+=("• .NET SDK 11 (11.0.1xx)")
    [ "$DOTNET10_INSTALLED" = false ] && missing+=("• .NET SDK 10 (10.0.4xx+)")
    [ "$DOTNET9_RUNTIME_INSTALLED" = false ] && missing+=("• .NET 9 Runtime (9.0.x)")
    [ "$MAUI11_INSTALLED" = false ] && missing+=("• MAUI workload (.NET 11)")
    [ "$MAUI10_INSTALLED" = false ] && missing+=("• MAUI workload (.NET 10)")
    [ "$XCODE_INSTALLED" = false ] && missing+=("• Xcode 27.2+")
    [ "$CLI_TOOLS_INSTALLED" = false ] && missing+=("• Xcode Command Line Tools")
    [ "$IOS_SIMULATOR_AVAILABLE" = false ] && missing+=("• iOS Simulator")
    [ "$JAVA_INSTALLED" = false ] && missing+=("• Java JDK 21+")
    [ "$ANDROID_SDK_INSTALLED" = false ] && missing+=("• Android SDK")
    [ "$ANDROID_AVD_AVAILABLE" = false ] && missing+=("• Android Virtual Device (AVD)")
    [ "$PYTHON_INSTALLED" = false ] && missing+=("• Python 3")

    if [ ${#missing[@]} -eq 0 ]; then
        echo "Status: ✓ All required dependencies installed"
        echo -e "\n${BLUE}See CONTRIBUTING.md for next steps.${NC}\n"
        exit 0
    else
        echo "Status: ⚠ Missing required dependencies"
        echo ""
        echo "Missing:"
        for item in "${missing[@]}"; do
            echo "  $item"
        done
        echo ""
        echo "Run this script again to check progress, or see"
        echo "CONTRIBUTING.md for manual setup instructions."
        echo ""
        exit 1
    fi
}

prompt_user() {
    local message="$1"
    while true; do
        read -p "$(echo -e "${BLUE}${message} [y/n]:${NC} ")" yn
        case $yn in
            [Yy]* ) return 0;;
            [Nn]* ) return 1;;
            * ) echo "Please answer yes (y) or no (n).";;
        esac
    done
}

check_admin_privileges() {
    echo ""
    echo "This script requires administrator (sudo) privileges to install"
    echo "some components (.NET SDK, MAUI workload, Xcode license, etc.)."
    echo ""
    echo "If you are on a machine with restricted access, make sure you have"
    echo "requested admin privileges before"
    echo "continuing."
    echo ""

    if ! prompt_user "Do you have administrator (sudo) privileges?"; then
        echo ""
        echo "Please obtain admin privileges and re-run this script."
        exit 1
    fi
}

# Detection functions
check_macos() {
    local os_name=$(uname -s)

    if [ "$os_name" != "Darwin" ]; then
        echo ""
        echo "${RED}✗ Error: This script requires macOS${NC}"
        echo ""
        echo "The Datadog MAUI SDK requires macOS for iOS development."
        echo "You are currently running: $os_name"
        echo ""
        exit 2
    fi

    local macos_version=$(sw_vers -productVersion)
    print_status "macOS" "$macos_version" "green"
}

check_dotnet() {
    DOTNET11_INSTALLED=false
    DOTNET10_INSTALLED=false
    DOTNET9_RUNTIME_INSTALLED=false
    DOTNET_INSTALLED=false

    if ! command -v dotnet &> /dev/null; then
        print_status ".NET SDK 11" "Not found" "red"
        print_status ".NET SDK 10 (10.0.4xx+)" "Not found" "red"
        print_status ".NET 9 Runtime" "Not found" "red"
        return
    fi

    local sdks
    sdks=$(dotnet --list-sdks 2>/dev/null || true)
    # Match stable SDK versions only to align with global.json ("allowPrerelease": false)
    local sdk11
    sdk11=$(echo "$sdks" | awk '$1 ~ /^11\.0\.[0-9]+$/ {print $1}' | tail -n1)
    if [ -n "$sdk11" ]; then
        print_status ".NET SDK 11" "$sdk11" "green"
        DOTNET11_INSTALLED=true
    else
        local prerelease_sdk11
        prerelease_sdk11=$(echo "$sdks" | awk '$1 ~ /^11\.0\./ {print $1}' | tail -n1)
        if [ -n "$prerelease_sdk11" ]; then
            print_status ".NET SDK 11" "Found $prerelease_sdk11, need stable 11.0.1xx" "red"
        else
            print_status ".NET SDK 11" "Not found (need stable 11.0.1xx)" "red"
        fi
    fi

    # Require stable 10.0.4xx+ so the .NET 10 iOS workload supports Xcode 27.x and global.json
    local sdk10
    sdk10=$(echo "$sdks" | awk '$1 ~ /^10\.0\.[4-9][0-9]*$/ {print $1}' | tail -n1)
    if [ -n "$sdk10" ]; then
        print_status ".NET SDK 10 (10.0.4xx+)" "$sdk10" "green"
        DOTNET10_INSTALLED=true
    else
        local old_sdk10
        old_sdk10=$(echo "$sdks" | awk '$1 ~ /^10\.0\./ {print $1}' | tail -n1)
        if [ -n "$old_sdk10" ]; then
            print_status ".NET SDK 10 (10.0.4xx+)" "Found $old_sdk10, need stable 10.0.4xx+" "red"
        else
            print_status ".NET SDK 10 (10.0.4xx+)" "Not found" "red"
        fi
    fi

    local rt9
    rt9=$(dotnet --list-runtimes 2>/dev/null | awk '$1 == "Microsoft.NETCore.App" && $2 ~ /^9\.[0-9]+\.[0-9]+$/ {print $2}' | tail -n1)
    if [ -n "$rt9" ]; then
        print_status ".NET 9 Runtime" "$rt9" "green"
        DOTNET9_RUNTIME_INSTALLED=true
    else
        print_status ".NET 9 Runtime" "Not found (needed for --net9 tests)" "red"
    fi

    if [ "$DOTNET11_INSTALLED" = true ] && [ "$DOTNET10_INSTALLED" = true ] && [ "$DOTNET9_RUNTIME_INSTALLED" = true ]; then
        DOTNET_INSTALLED=true
    fi
}

check_maui_workload() {
    MAUI11_INSTALLED=false
    MAUI10_INSTALLED=false
    MAUI_INSTALLED=false

    if [ "$DOTNET11_INSTALLED" = true ]; then
        if dotnet workload list 2>/dev/null | grep -q "maui"; then
            print_status "MAUI workload (.NET 11)" "Installed" "green"
            MAUI11_INSTALLED=true
        else
            print_status "MAUI workload (.NET 11)" "Not installed" "red"
        fi
    else
        print_status "MAUI workload (.NET 11)" ".NET 11 SDK not available" "red"
    fi

    if [ "$DOTNET10_INSTALLED" = true ]; then
        if run_dotnet_sdk10 workload list 2>/dev/null | grep -q "maui"; then
            print_status "MAUI workload (.NET 10)" "Installed" "green"
            MAUI10_INSTALLED=true
        else
            print_status "MAUI workload (.NET 10)" "Not installed" "red"
        fi
    else
        print_status "MAUI workload (.NET 10)" ".NET 10.0.4xx SDK not available" "red"
    fi

    if [ "$MAUI11_INSTALLED" = true ] && [ "$MAUI10_INSTALLED" = true ]; then
        MAUI_INSTALLED=true
    fi
}

check_xcode() {
    if [ -d "/Applications/Xcode.app" ]; then
        XCODE_VERSION=$(xcodebuild -version 2>/dev/null | head -n1 | awk '{print $2}')
        XCODE_MAJOR=$(echo "$XCODE_VERSION" | cut -d. -f1)
        XCODE_MINOR=$(echo "$XCODE_VERSION" | cut -d. -f2)
        XCODE_MINOR=${XCODE_MINOR:-0}

        if [ "$XCODE_MAJOR" -gt 27 ] || { [ "$XCODE_MAJOR" -eq 27 ] && [ "$XCODE_MINOR" -ge 2 ]; }; then
            print_status "Xcode" "$XCODE_VERSION" "green"
            XCODE_INSTALLED=true
        else
            print_status "Xcode" "$XCODE_VERSION (need 27.2+)" "yellow"
            XCODE_INSTALLED=false
        fi

        # Check Command Line Tools
        if xcode-select -p &> /dev/null; then
            CLI_TOOLS_PATH=$(xcode-select -p)
            print_status "Command Line Tools" "Installed" "green"
            CLI_TOOLS_INSTALLED=true
        else
            print_status "Command Line Tools" "Not installed" "red"
            CLI_TOOLS_INSTALLED=false
        fi
    else
        print_status "Xcode" "Not installed" "red"
        print_status "Command Line Tools" "Not available" "red"
        XCODE_INSTALLED=false
        CLI_TOOLS_INSTALLED=false
    fi
}

check_ios_simulator() {
    if command -v xcrun &> /dev/null; then
        SIMULATOR_COUNT=$(xcrun simctl list devices available 2>/dev/null | grep -c "iPhone" || echo "0")
        if [ "$SIMULATOR_COUNT" -gt 0 ]; then
            print_status "iOS Simulator" "$SIMULATOR_COUNT available" "green"
            IOS_SIMULATOR_AVAILABLE=true
        else
            print_status "iOS Simulator" "No simulators configured" "red"
            IOS_SIMULATOR_AVAILABLE=false
        fi
    else
        print_status "iOS Simulator" "xcrun not available" "red"
        IOS_SIMULATOR_AVAILABLE=false
    fi
}

check_java() {
    if command -v java &> /dev/null; then
        JAVA_VERSION=$(java -version 2>&1 | head -n1 | awk -F '"' '{print $2}')
        JAVA_MAJOR=$(echo "$JAVA_VERSION" | cut -d. -f1)

        if [ "$JAVA_MAJOR" -ge 21 ]; then
            print_status "Java JDK" "$JAVA_VERSION" "green"
            JAVA_INSTALLED=true
        else
            print_status "Java JDK" "$JAVA_VERSION (need 21+)" "yellow"
            JAVA_INSTALLED=false
        fi
    else
        print_status "Java JDK 21+" "Not found" "red"
        JAVA_INSTALLED=false
    fi
}

missing_android_sdk_packages() {
    local android_home="$1"
    local missing=()

    [ -f "$android_home/platform-tools/adb" ] || missing+=("platform-tools")
    [ -d "$android_home/platforms/android-35" ] || missing+=("platforms;android-35")
    [ -d "$android_home/platforms/android-36" ] || missing+=("platforms;android-36")
    [ -d "$android_home/platforms/android-37.0" ] || missing+=("platforms;android-37.0")
    [ -d "$android_home/build-tools/37.0.0" ] || missing+=("build-tools;37.0.0")

    if [ ${#missing[@]} -gt 0 ]; then
        printf '%s\n' "${missing[@]}"
    fi
}

resolve_android_cmdline_tool() {
    local android_home="$1"
    local tool="$2"
    if [ -x "$android_home/cmdline-tools/latest/bin/$tool" ]; then
        echo "$android_home/cmdline-tools/latest/bin/$tool"
        return 0
    fi
    local candidate
    for candidate in "$android_home"/cmdline-tools/*/bin/"$tool"; do
        if [ -x "$candidate" ]; then
            echo "$candidate"
            return 0
        fi
    done
    if command -v "$tool" &> /dev/null; then
        command -v "$tool"
        return 0
    fi
    return 1
}

resolve_android_cmdline_bin() {
    local android_home="$1"
    if [ -d "$android_home/cmdline-tools/latest/bin" ]; then
        echo "$android_home/cmdline-tools/latest/bin"
        return 0
    fi
    local candidate
    for candidate in "$android_home"/cmdline-tools/*/bin; do
        if [ -d "$candidate" ]; then
            echo "$candidate"
            return 0
        fi
    done
    echo "$android_home/cmdline-tools/latest/bin"
}

check_android_sdk() {
    if [ -n "${ANDROID_HOME:-}" ] && [ -d "$ANDROID_HOME" ]; then
        local missing
        missing=$(missing_android_sdk_packages "$ANDROID_HOME" | paste -sd ', ' -)
        if [ -z "$missing" ]; then
            print_status "Android SDK" "$ANDROID_HOME" "green"
            ANDROID_SDK_INSTALLED=true
        else
            print_status "Android SDK" "Incomplete (missing: $missing)" "yellow"
            ANDROID_SDK_INSTALLED=false
        fi
    else
        print_status "Android SDK" "ANDROID_HOME not set" "red"
        ANDROID_SDK_INSTALLED=false
    fi
}

check_android_emulator() {
    if [ "$ANDROID_SDK_INSTALLED" = true ]; then
        AVD_COUNT=$("$ANDROID_HOME/emulator/emulator" -list-avds 2>/dev/null | wc -l | tr -d ' ')
        if [ "$AVD_COUNT" -gt 0 ]; then
            print_status "Android AVD" "$AVD_COUNT configured" "green"
            ANDROID_AVD_AVAILABLE=true
        else
            print_status "Android AVD" "No emulators configured" "red"
            ANDROID_AVD_AVAILABLE=false
        fi
    else
        print_status "Android AVD" "SDK not available" "red"
        ANDROID_AVD_AVAILABLE=false
    fi
}

check_python() {
    if command -v python3 &> /dev/null; then
        PYTHON_VERSION=$(python3 --version 2>/dev/null | awk '{print $2}')
        print_status "Python 3" "$PYTHON_VERSION" "green"
        PYTHON_INSTALLED=true
    else
        print_status "Python 3" "Not found" "red"
        PYTHON_INSTALLED=false
    fi
}

resolve_dotnet_root() {
    if [ -n "${DOTNET_ROOT:-}" ] && [ -x "$DOTNET_ROOT/dotnet" ]; then
        echo "$DOTNET_ROOT"
        return 0
    fi

    local dotnet_bin=""
    dotnet_bin=$(type -P dotnet 2>/dev/null || true)
    if [ -n "$dotnet_bin" ]; then
        local depth=0
        local link_target
        while [ -L "$dotnet_bin" ] && [ "$depth" -lt 40 ]; do
            link_target=$(readlink "$dotnet_bin") || break
            case "$link_target" in
                /*) dotnet_bin="$link_target" ;;
                *)  dotnet_bin="$(dirname "$dotnet_bin")/$link_target" ;;
            esac
            depth=$((depth + 1))
        done
        (cd "$(dirname "$dotnet_bin")" 2>/dev/null && pwd -P) || dirname "$dotnet_bin"
        return 0
    fi

    echo "/usr/local/share/dotnet"
}

dotnet_root_needs_sudo() {
    local dotnet_root="$1"
    if [ -d "$dotnet_root" ]; then
        [ ! -w "$dotnet_root" ]
        return $?
    fi
    local parent
    parent=$(dirname "$dotnet_root")
    [ ! -w "$parent" ]
}

run_as_dotnet_owner() {
    local dotnet_root="$1"
    shift
    if dotnet_root_needs_sudo "$dotnet_root"; then
        sudo env "DOTNET_ROOT=$dotnet_root" "PATH=$dotnet_root:$PATH" "$@"
    else
        "$@"
    fi
}

detect_dotnet_arch() {
    local dotnet_bin="$1"
    [ -x "$dotnet_bin" ] || return 0

    local arch=""
    arch=$("$dotnet_bin" --info 2>/dev/null | awk -F: '/^[[:space:]]*Architecture:[[:space:]]*/ { gsub(/^[[:space:]]+|[[:space:]]+$/, "", $2); print tolower($2); exit }')
    case "$arch" in
        arm64|x64|x86|arm)
            echo "$arch"
            return 0
            ;;
    esac

    if command -v file &> /dev/null; then
        local file_desc
        file_desc=$(file -b "$dotnet_bin" 2>/dev/null || true)
        case "$file_desc" in
            *arm64*|*aarch64*) echo "arm64"; return 0 ;;
            *x86_64*)          echo "x64"; return 0 ;;
        esac
    fi
}

# Installation functions
install_dotnet_sdk() {
    # Idempotency: check if already installed
    if [ "$DOTNET_INSTALLED" = true ]; then
        echo ".NET SDK 11, .NET SDK 10 (10.0.4xx+), and .NET 9 Runtime are already installed, skipping."
        return 0
    fi

    local dotnet_root
    dotnet_root=$(resolve_dotnet_root)

    # Check channel presence directly against the target root so all required versions
    # end up discoverable in one active DOTNET_ROOT (avoiding mixed-root splits).
    local need_sdk11=true
    local need_sdk10=true
    local need_rt9=true
    local dotnet_arch=""
    if [ -x "$dotnet_root/dotnet" ]; then
        dotnet_arch=$(detect_dotnet_arch "$dotnet_root/dotnet")
        local root_sdks root_rts
        root_sdks=$("$dotnet_root/dotnet" --list-sdks 2>/dev/null || true)
        root_rts=$("$dotnet_root/dotnet" --list-runtimes 2>/dev/null || true)
        if [ -n "$(echo "$root_sdks" | awk '$1 ~ /^11\.0\.[0-9]+$/ {print $1}' | tail -n1)" ]; then
            need_sdk11=false
        fi
        if [ -n "$(echo "$root_sdks" | awk '$1 ~ /^10\.0\.[4-9][0-9]*$/ {print $1}' | tail -n1)" ]; then
            need_sdk10=false
        fi
        if [ -n "$(echo "$root_rts" | awk '$1 == "Microsoft.NETCore.App" && $2 ~ /^9\.[0-9]+\.[0-9]+$/ {print $2}' | tail -n1)" ]; then
            need_rt9=false
        fi
    fi

    local install_args=(--install-dir "$dotnet_root")
    if [ -n "$dotnet_arch" ]; then
        install_args+=(--architecture "$dotnet_arch")
    fi

    # Use the official dotnet-install script which resolves the correct download URL automatically
    local install_script="/tmp/dotnet-install.sh"

    if [ "$need_sdk11" = true ] || [ "$need_sdk10" = true ] || [ "$need_rt9" = true ]; then
        echo ""
        echo "Downloading .NET install script (target root: $dotnet_root)..."
        if ! curl -fSL --retry 3 "https://dot.net/v1/dotnet-install.sh" -o "$install_script"; then
            echo "✗ Failed to download install script"
            echo "Please download manually from: https://dotnet.microsoft.com/download/dotnet"
            return 1
        fi
        chmod +x "$install_script"
    fi

    local failed=false

    if [ "$need_sdk11" = true ]; then
        echo "Installing .NET 11 SDK into $dotnet_root (this may take a few minutes)..."
        if run_as_dotnet_owner "$dotnet_root" "$install_script" --channel 11.0 "${install_args[@]}"; then
            echo "✓ .NET 11 SDK installed successfully"
        else
            echo "✗ Failed to install .NET 11 SDK"
            failed=true
        fi
    fi

    if [ "$need_sdk10" = true ]; then
        echo "Installing .NET 10 SDK (10.0.4xx+, for net9.0-* / net10.0-* mobile builds) into $dotnet_root..."
        if run_as_dotnet_owner "$dotnet_root" "$install_script" --channel 10.0 "${install_args[@]}"; then
            echo "✓ .NET 10 SDK installed successfully"
        else
            echo "✗ Failed to install .NET 10 SDK"
            failed=true
        fi
    fi

    if [ "$need_rt9" = true ]; then
        echo "Installing .NET 9 Runtime (for ./check.sh --maui --net9) into $dotnet_root..."
        if run_as_dotnet_owner "$dotnet_root" "$install_script" --channel 9.0 --runtime dotnet "${install_args[@]}"; then
            echo "✓ .NET 9 Runtime installed successfully"
        else
            echo "✗ Failed to install .NET 9 Runtime"
            failed=true
        fi
    fi

    rm -f "$install_script"
    export DOTNET_ROOT="$dotnet_root"
    if [[ "$PATH" != "$dotnet_root:"* ]] && [ "$PATH" != "$dotnet_root" ]; then
        export PATH="$dotnet_root:$PATH"
    fi

    if [ "$failed" = true ]; then
        echo "Please install missing .NET versions manually from: https://dotnet.microsoft.com/download/dotnet"
        return 1
    fi
    return 0
}

install_maui_workload() {
    # Idempotency: check if already installed
    if [ "$MAUI_INSTALLED" = true ]; then
        echo "MAUI workloads (.NET 11 and .NET 10) are already installed, skipping."
        return 0
    fi

    # Verify .NET SDK is available
    if ! command -v dotnet &> /dev/null; then
        echo "✗ .NET SDK not found. Install .NET SDK first."
        return 1
    fi

    local dotnet_root
    dotnet_root=$(resolve_dotnet_root)
    local dotnet_bin="$dotnet_root/dotnet"
    if [ ! -x "$dotnet_bin" ]; then
        dotnet_bin=$(type -P dotnet)
    fi

    local failed=false

    if [ "$MAUI11_INSTALLED" = false ]; then
        echo ""
        echo "Installing MAUI workload for .NET 11..."
        echo "(This may take several minutes to download and install)"
        if run_as_dotnet_owner "$dotnet_root" "$dotnet_bin" workload install maui; then
            echo "✓ .NET 11 MAUI workload installed successfully"
        else
            echo "✗ Failed to install .NET 11 MAUI workload"
            if dotnet_root_needs_sudo "$dotnet_root"; then
                echo "Try running manually: sudo env DOTNET_ROOT=\"$dotnet_root\" PATH=\"$dotnet_root:\$PATH\" \"$dotnet_bin\" workload install maui"
            else
                echo "Try running manually: \"$dotnet_bin\" workload install maui"
            fi
            failed=true
        fi
    fi

    if [ "$MAUI10_INSTALLED" = false ]; then
        echo ""
        echo "Installing MAUI workload for .NET 10 (10.0.4xx band)..."
        echo "(This may take several minutes to download and install)"
        if (cd "$SDK10_CTX_DIR" && run_as_dotnet_owner "$dotnet_root" "$dotnet_bin" workload install maui); then
            echo "✓ .NET 10 MAUI workload installed successfully"
        else
            echo "✗ Failed to install .NET 10 MAUI workload"
            failed=true
        fi
    fi

    if [ "$failed" = true ]; then
        return 1
    fi
    return 0
}

install_dotnet_components() {
    local success=true

    # Install .NET SDK if needed
    if [ "$DOTNET_INSTALLED" = false ]; then
        set +e  # Disable exit on error for installation
        install_dotnet_sdk
        if [ $? -ne 0 ]; then
            success=false
        else
            # Re-detect after installation
            check_dotnet
        fi
        set -e  # Re-enable exit on error
    fi

    # Install MAUI workload if needed (and .NET is now available)
    if [ "$DOTNET_INSTALLED" = true ] && [ "$MAUI_INSTALLED" = false ]; then
        set +e  # Disable exit on error for installation
        install_maui_workload
        if [ $? -ne 0 ]; then
            success=false
        else
            # Re-detect after installation
            check_maui_workload
        fi
        set -e  # Re-enable exit on error
    fi

    # Print final status
    echo ""
    print_header "Installation Complete"

    if [ "$success" = true ] && [ "$DOTNET_INSTALLED" = true ] && [ "$MAUI_INSTALLED" = true ]; then
        echo "✓ .NET environment configured successfully"
        return 0
    else
        echo "⚠ Some installations did not complete successfully."
        echo "Run ./setup.sh again to check status or install manually."
        return 1
    fi
}

# iOS installation functions
guide_xcode_installation() {
    echo ""
    print_header "Xcode Installation Required"

    echo "Xcode is not installed or is outdated (need 27.2+)"
    echo ""
    echo "Please install Xcode from one of these sources:"
    echo "  1. Mac App Store: https://apps.apple.com/app/xcode/id497799835"
    echo "  2. Apple Developer Downloads: https://developer.apple.com/download/"
    echo ""
    echo "After installing Xcode, run this script again."
    echo ""
}

install_xcode_cli_tools() {
    # Idempotency: check if already installed
    if [ "$CLI_TOOLS_INSTALLED" = true ]; then
        echo "Command Line Tools are already installed, skipping."
        return 0
    fi

    echo ""
    echo "Installing Xcode Command Line Tools..."
    echo "A system dialog will appear - click Install and follow the prompts."
    echo ""

    # Trigger installation dialog
    xcode-select --install 2>/dev/null

    echo "Waiting for Command Line Tools installation to complete..."
    echo "(This may take several minutes)"

    # Wait for installation (poll every 5 seconds)
    local max_wait=600  # 10 minutes max
    local elapsed=0
    while ! xcode-select -p &> /dev/null; do
        if [ $elapsed -ge $max_wait ]; then
            echo "✗ Installation timeout after 10 minutes"
            echo "Please complete installation manually and run setup.sh again"
            return 1
        fi
        sleep 5
        elapsed=$((elapsed + 5))
    done

    echo "✓ Command Line Tools installed successfully"
    return 0
}

accept_xcode_license() {
    # Check if license already accepted
    if sudo xcodebuild -license check 2>/dev/null; then
        echo "Xcode license is already accepted, skipping."
        return 0
    fi

    if prompt_user "Xcode license needs to be accepted. Accept now?"; then
        echo "Accepting Xcode license (requires sudo)..."

        if sudo xcodebuild -license accept; then
            echo "✓ Xcode license accepted"
            return 0
        else
            echo "✗ Failed to accept Xcode license"
            echo "Try manually: sudo xcodebuild -license accept"
            return 1
        fi
    else
        echo ""
        echo "Skipping license acceptance."
        echo "You can accept later by running: sudo xcodebuild -license accept"
        return 1
    fi
}

list_ios_simulators() {
    echo ""
    echo "Available iOS Simulators:"
    xcrun simctl list devices available 2>/dev/null | grep "iPhone" | sed 's/^/  • /' | head -5
    local total=$(xcrun simctl list devices available 2>/dev/null | grep -c "iPhone")
    if [ "$total" -gt 5 ]; then
        echo "  ... and $((total - 5)) more"
    fi
    echo ""
}

setup_ios_simulator() {
    # Idempotency: check if simulators already exist
    local simulator_count=$(xcrun simctl list devices available 2>/dev/null | grep -c "iPhone" || echo "0")
    if [ "$simulator_count" -gt 0 ]; then
        echo "iOS Simulators already exist ($simulator_count found), skipping."
        return 0
    fi

    echo ""
    echo "Setting up iOS Simulator..."

    # Check for available iOS runtimes
    local runtime=$(xcrun simctl list runtimes 2>/dev/null | grep "iOS" | grep -v "unavailable" | head -n1 | awk '{print $NF}')

    if [ -z "$runtime" ]; then
        echo "✗ No iOS runtimes available"
        echo "Please open Xcode and download an iOS simulator runtime:"
        echo "  Xcode → Settings → Platforms → iOS"
        return 1
    fi

    # Extract runtime identifier
    local runtime_id=$(echo "$runtime" | tr -d '()')

    # Get iPhone device type (try iPhone 15 first, fallback to any iPhone)
    local device_type=$(xcrun simctl list devicetypes 2>/dev/null | grep "iPhone-15" | head -n1 | awk '{print $NF}' | tr -d '()')
    if [ -z "$device_type" ]; then
        device_type=$(xcrun simctl list devicetypes 2>/dev/null | grep "iPhone" | head -n1 | awk '{print $NF}' | tr -d '()')
    fi

    if [ -z "$device_type" ]; then
        echo "✗ No iPhone device types available"
        return 1
    fi

    # Create simulator
    echo "Creating iPhone simulator with runtime: $runtime_id"
    if xcrun simctl create "iPhone" "$device_type" "$runtime_id" &> /dev/null; then
        echo "✓ iOS Simulator created successfully"
        list_ios_simulators
        return 0
    else
        echo "✗ Failed to create iOS Simulator"
        echo "Try manually: xcrun simctl create \"iPhone\" \"$device_type\" \"$runtime_id\""
        return 1
    fi
}

install_ios_components() {
    local success=true

    # Check Xcode first (cannot auto-install)
    if [ "$XCODE_INSTALLED" = false ]; then
        guide_xcode_installation
        exit 1
    fi

    # Install Command Line Tools if needed
    if [ "$CLI_TOOLS_INSTALLED" = false ]; then
        set +e
        install_xcode_cli_tools
        if [ $? -ne 0 ]; then
            success=false
        else
            check_xcode  # Re-detect after installation
        fi
        set -e
    fi

    # Accept Xcode license if needed
    if sudo xcodebuild -license check 2>/dev/null; then
        echo "Xcode license already accepted, continuing..."
    else
        set +e
        accept_xcode_license
        if [ $? -ne 0 ]; then
            success=false
        fi
        set -e
    fi

    # Setup iOS Simulator if needed
    if [ "$IOS_SIMULATOR_AVAILABLE" = false ]; then
        set +e
        setup_ios_simulator
        if [ $? -ne 0 ]; then
            success=false
        else
            check_ios_simulator  # Re-detect after setup
        fi
        set -e
    fi

    # Print final status
    echo ""
    print_header "iOS Setup Complete"

    if [ "$success" = true ] && [ "$CLI_TOOLS_INSTALLED" = true ] && [ "$IOS_SIMULATOR_AVAILABLE" = true ]; then
        echo "✓ iOS development environment configured successfully"
        return 0
    else
        echo "⚠ Some iOS components did not configure successfully."
        echo "Run ./setup.sh again to check status or configure manually."
        return 1
    fi
}

# Android installation functions
install_java_jdk() {
    # Idempotency: check if already installed
    if [ "$JAVA_INSTALLED" = true ]; then
        echo "Java JDK 21+ is already installed, skipping."
        return 0
    fi

    echo ""
    echo "Installing Java JDK 21..."

    # Check if Homebrew is installed
    if ! command -v brew &> /dev/null; then
        echo "Homebrew not found. Installing Homebrew first..."
        echo "(This will require your password and may take several minutes)"

        if /bin/bash -c "$(curl -fsSL https://raw.githubusercontent.com/Homebrew/install/HEAD/install.sh)"; then
            echo "✓ Homebrew installed successfully"

            # Add Homebrew to PATH for current session
            if [ -f "/opt/homebrew/bin/brew" ]; then
                eval "$(/opt/homebrew/bin/brew shellenv)"
            elif [ -f "/usr/local/bin/brew" ]; then
                eval "$(/usr/local/bin/brew shellenv)"
            fi
        else
            echo "✗ Failed to install Homebrew"
            echo "Please install manually from: https://brew.sh"
            return 1
        fi
    fi

    # Install Java JDK 21
    echo "Installing Java JDK 21 via Homebrew..."
    if brew install openjdk@21; then
        # Create symlink for system Java wrappers
        echo "Creating system Java symlink..."
        sudo ln -sfn "$(brew --prefix)/opt/openjdk@21/libexec/openjdk.jdk" /Library/Java/JavaVirtualMachines/openjdk-21.jdk

        echo "✓ Java JDK 21 installed successfully"
        return 0
    else
        echo "✗ Failed to install Java JDK 21"
        echo "Try manually: brew install openjdk@21"
        return 1
    fi
}

configure_android_env() {
    local android_home="$1"
    local cmdline_bin
    cmdline_bin=$(resolve_android_cmdline_bin "$android_home")

    # Set for current session even if shell profile already defines ANDROID_HOME
    export ANDROID_HOME="$android_home"
    export PATH="$PATH:$ANDROID_HOME/platform-tools"
    export PATH="$PATH:$ANDROID_HOME/emulator"
    export PATH="$PATH:$cmdline_bin"

    # Detect shell profile based on user's login shell (not the script interpreter)
    local shell_rc
    if [[ "$SHELL" == */zsh ]]; then
        shell_rc="$HOME/.zshrc"
    elif [[ "$SHELL" == */bash ]]; then
        shell_rc="$HOME/.bash_profile"
    else
        shell_rc="$HOME/.profile"
    fi

    # Check if already configured (idempotency)
    if grep -q "ANDROID_HOME" "$shell_rc" 2>/dev/null; then
        echo "Android environment variables already configured in $shell_rc"
        return 0
    fi

    echo "Configuring Android environment variables in $shell_rc"

    local cmdline_rc_path="$cmdline_bin"
    if [[ "$cmdline_bin" == "$android_home/"* ]]; then
        cmdline_rc_path="\$ANDROID_HOME/${cmdline_bin#"$android_home/"}"
    fi

    # Add to shell profile
    cat >> "$shell_rc" << EOF

# Android SDK (added by setup.sh on $(date))
export ANDROID_HOME="$android_home"
export PATH="\$PATH:\$ANDROID_HOME/platform-tools"
export PATH="\$PATH:\$ANDROID_HOME/emulator"
export PATH="\$PATH:$cmdline_rc_path"
EOF

    echo "✓ Environment variables added to $shell_rc"
    echo "Note: Restart your terminal or run: source $shell_rc"

    return 0
}

install_android_sdk() {
    # Target existing ANDROID_HOME when set so missing packages upgrade it in place
    local android_home="${ANDROID_HOME:-$HOME/Library/Android/sdk}"

    local packages_to_install=()
    local pkg
    while IFS= read -r pkg; do
        [ -n "$pkg" ] && packages_to_install+=("$pkg")
    done < <(missing_android_sdk_packages "$android_home")

    # Idempotency: when every required package is already present, never invoke sdkmanager --install
    if [ ${#packages_to_install[@]} -eq 0 ]; then
        if [ "$ANDROID_SDK_INSTALLED" = true ]; then
            echo "Android SDK is already installed with all required packages, skipping."
        else
            echo "Android SDK at $android_home already has all required packages; configuring environment..."
            configure_android_env "$android_home"
        fi
        return 0
    fi

    local is_fresh_install=false
    if [ ! -f "$android_home/platform-tools/adb" ]; then
        is_fresh_install=true
    fi

    echo ""
    if [ "$is_fresh_install" = true ]; then
        echo "Installing Android SDK..."
        echo "(This will download ~1-2 GB of data and may take 10-15 minutes)"
    else
        echo "Installing missing Android SDK packages into $android_home..."
        echo "Missing packages: ${packages_to_install[*]}"
    fi

    mkdir -p "$android_home"

    local sdkmanager=""
    sdkmanager=$(resolve_android_cmdline_tool "$android_home" "sdkmanager" || true)

    if [ -z "$sdkmanager" ]; then
        # Download command-line tools when sdkmanager is not already present
        echo "Downloading Android command-line tools..."
        local sdk_tools_url="https://dl.google.com/android/repository/commandlinetools-mac-11076708_latest.zip"
        local temp_zip="/tmp/android-cmdline-tools.zip"

        if ! curl -fSL "$sdk_tools_url" -o "$temp_zip"; then
            echo "✗ Download failed"
            echo "Please download manually from: https://developer.android.com/studio#command-tools"
            return 1
        fi

        # Extract to correct location
        echo "Extracting command-line tools..."
        mkdir -p "$android_home/cmdline-tools"
        # Remove existing latest dir to avoid mv conflicts, then extract with overwrite
        rm -rf "$android_home/cmdline-tools/latest"
        unzip -qo "$temp_zip" -d "$android_home/cmdline-tools"
        mv "$android_home/cmdline-tools/cmdline-tools" "$android_home/cmdline-tools/latest"
        rm -f "$temp_zip"

        sdkmanager="$android_home/cmdline-tools/latest/bin/sdkmanager"
    fi

    # Configure environment for installation
    export ANDROID_HOME="$android_home"
    export PATH="$PATH:$(dirname "$sdkmanager")"

    if [ "$is_fresh_install" = true ]; then
        packages_to_install+=("emulator" "system-images;android-36;google_apis;arm64-v8a")
    fi

    # Install essential SDK packages
    echo "Installing Android SDK packages: ${packages_to_install[*]}"
    echo "(This may take several minutes)"

    # Accept licenses without prompting
    yes | "$sdkmanager" --sdk_root="$android_home" --licenses > /dev/null 2>&1 || true

    if "$sdkmanager" --sdk_root="$android_home" --install "${packages_to_install[@]}"; then

        echo "✓ Android SDK packages installed at $android_home"

        # Configure environment variables
        configure_android_env "$android_home"

        return 0
    else
        echo "✗ Failed to install SDK packages"
        return 1
    fi
}

accept_android_licenses() {
    # Check if SDK is installed
    if [ "$ANDROID_SDK_INSTALLED" = false ]; then
        echo "Android SDK not installed, skipping license acceptance."
        return 1
    fi

    local sdkmanager=""
    sdkmanager=$(resolve_android_cmdline_tool "$ANDROID_HOME" "sdkmanager" || true)
    if [ -z "$sdkmanager" ]; then
        echo "✗ Could not find sdkmanager under $ANDROID_HOME/cmdline-tools or PATH"
        return 1
    fi

    # Check if licenses already accepted (idempotency)
    if "$sdkmanager" --sdk_root="$ANDROID_HOME" --licenses 2>&1 | grep -q "All SDK package licenses accepted"; then
        echo "Android SDK licenses already accepted, skipping."
        return 0
    fi

    echo ""
    echo "Accepting Android SDK licenses..."

    if yes | "$sdkmanager" --sdk_root="$ANDROID_HOME" --licenses > /dev/null 2>&1; then
        echo "✓ Android SDK licenses accepted"
        return 0
    else
        echo "✗ Failed to accept licenses"
        echo "Try manually: $sdkmanager --sdk_root=\"$ANDROID_HOME\" --licenses"
        return 1
    fi
}

list_android_avds() {
    echo ""
    echo "Available Android AVDs:"
    "$ANDROID_HOME/emulator/emulator" -list-avds 2>/dev/null | sed 's/^/  • /'
    echo ""
}

create_android_avd() {
    # Idempotency: check if AVDs already exist
    local avd_count=$("$ANDROID_HOME/emulator/emulator" -list-avds 2>/dev/null | wc -l | tr -d ' ')
    if [ "$avd_count" -gt 0 ]; then
        echo "Android AVDs already exist ($avd_count found), skipping."
        return 0
    fi

    echo ""
    echo "Creating Android Virtual Device..."

    local avd_name="Pixel_7_API_36"
    local system_image="system-images;android-36;google_apis;arm64-v8a"
    local sdkmanager=""
    local avdmanager=""
    sdkmanager=$(resolve_android_cmdline_tool "$ANDROID_HOME" "sdkmanager" || true)
    avdmanager=$(resolve_android_cmdline_tool "$ANDROID_HOME" "avdmanager" || true)

    if [ -z "$sdkmanager" ] || [ -z "$avdmanager" ]; then
        echo "✗ Could not find Android cmdline-tools (sdkmanager/avdmanager) under $ANDROID_HOME/cmdline-tools or PATH"
        return 1
    fi

    # Ensure system image is installed
    echo "Ensuring system image is installed..."
    if ! "$sdkmanager" --sdk_root="$ANDROID_HOME" "$system_image" 2>&1; then
        echo "✗ Failed to install system image: $system_image"
        echo "Try manually: $sdkmanager --sdk_root=\"$ANDROID_HOME\" \"$system_image\""
        return 1
    fi

    # Create AVD
    echo "Creating AVD: $avd_name"
    if echo "no" | "$avdmanager" create avd \
        --name "$avd_name" \
        --package "$system_image" \
        --device "pixel_7" 2>&1; then

        echo "✓ Android AVD created: $avd_name"
        list_android_avds
        return 0
    else
        echo "✗ Failed to create AVD: $avd_name"
        echo ""
        echo "You can create one manually:"
        echo "  1. Via Android Studio: Tools → Device Manager → Create Device"
        echo "  2. Via command line:"
        echo "     $avdmanager create avd --name \"$avd_name\" --package \"$system_image\" --device \"pixel_7\""
        return 1
    fi
}

install_android_components() {
    local success=true

    # Install Java JDK if needed
    if [ "$JAVA_INSTALLED" = false ]; then
        set +e
        install_java_jdk
        if [ $? -ne 0 ]; then
            success=false
        else
            check_java  # Re-detect
        fi
        set -e
    fi

    # Install Android SDK if needed
    if [ "$ANDROID_SDK_INSTALLED" = false ]; then
        set +e
        install_android_sdk
        if [ $? -ne 0 ]; then
            success=false
        else
            check_android_sdk  # Re-detect
        fi
        set -e
    fi

    # Accept licenses if SDK is now installed
    if [ "$ANDROID_SDK_INSTALLED" = true ]; then
        set +e
        accept_android_licenses
        set -e
    fi

    # Create AVD if needed
    if [ "$ANDROID_SDK_INSTALLED" = true ] && [ "$ANDROID_AVD_AVAILABLE" = false ]; then
        set +e
        create_android_avd
        if [ $? -ne 0 ]; then
            success=false
        else
            check_android_emulator  # Re-detect
        fi
        set -e
    fi

    # Print final status
    echo ""
    print_header "Android Setup Complete"

    if [ "$success" = true ] && [ "$JAVA_INSTALLED" = true ] && [ "$ANDROID_SDK_INSTALLED" = true ] && [ "$ANDROID_AVD_AVAILABLE" = true ]; then
        echo "✓ Android development environment configured successfully"
        echo ""
        echo "⚠ Important: Restart your terminal for environment variables to take effect"
        return 0
    else
        echo "⚠ Some Android components did not configure successfully."
        echo "Run ./setup.sh again to check status or configure manually."
        return 1
    fi
}

# Verification functions
verify_build_scripts() {
    echo ""
    echo "Checking build scripts..."

    # Test root build script exists
    if [ -x "./build.sh" ]; then
        echo "✓ Root build script found"
    else
        echo "⚠ Root build.sh not found or not executable"
    fi

    # Test example build script exists
    if [ -x "./example/build.sh" ]; then
        echo "✓ Example build script found"
    else
        echo "⚠ Example build.sh not found or not executable"
    fi
}

run_verification_test() {
    echo ""
    print_header "Running Verification Tests"

    echo "This will create a temporary MAUI project and test build capabilities."
    echo "(This may take 2-3 minutes and download NuGet packages)"
    echo ""

    # Create temporary test project
    local temp_dir=$(mktemp -d)
    local original_dir=$(pwd)

    echo "Creating test MAUI project in $temp_dir..."

    cd "$temp_dir"

    # Create test project
    if ! dotnet new maui -n VerificationTest -f net11.0 &> /dev/null; then
        echo "✗ Failed to create MAUI project"
        echo "  This indicates an issue with .NET or MAUI workload installation"
        cd "$original_dir"
        rm -rf "$temp_dir"
        VERIFICATION_PASSED=false
        return 1
    fi

    cd VerificationTest

    # Test iOS build
    echo "Testing iOS build (net11.0-ios)..."
    if dotnet build -f net11.0-ios &> /dev/null; then
        echo "✓ iOS build successful"
        IOS_BUILD_PASSED=true
    else
        echo "✗ iOS build failed"
        echo "  Check Xcode and iOS SDK installation"
        IOS_BUILD_PASSED=false
    fi

    # Test Android build
    echo "Testing Android build (net11.0-android)..."
    if dotnet build -f net11.0-android &> /dev/null; then
        echo "✓ Android build successful"
        ANDROID_BUILD_PASSED=true
    else
        echo "✗ Android build failed"
        echo "  Check Android SDK and environment variables"
        ANDROID_BUILD_PASSED=false
    fi

    # Cleanup
    cd "$original_dir"
    rm -rf "$temp_dir"

    # Overall result
    echo ""
    if [ "$IOS_BUILD_PASSED" = true ] && [ "$ANDROID_BUILD_PASSED" = true ]; then
        echo "✓ All verification tests passed"
        VERIFICATION_PASSED=true
        return 0
    else
        echo "⚠ Some verification tests failed"
        echo "  Review the errors above and re-run ./setup.sh"
        VERIFICATION_PASSED=false
        return 1
    fi
}

# Final reporting functions
generate_setup_report() {
    echo ""
    print_header "Setup Complete - Summary Report"

    # Required dependencies
    echo "Required Dependencies:"
    [ "$DOTNET11_INSTALLED" = true ] && echo "  ✓ .NET SDK 11" || echo "  ✗ .NET SDK 11"
    [ "$DOTNET10_INSTALLED" = true ] && echo "  ✓ .NET SDK 10 (10.0.4xx+)" || echo "  ✗ .NET SDK 10 (10.0.4xx+)"
    [ "$DOTNET9_RUNTIME_INSTALLED" = true ] && echo "  ✓ .NET 9 Runtime" || echo "  ✗ .NET 9 Runtime"
    [ "$MAUI11_INSTALLED" = true ] && echo "  ✓ MAUI workload (.NET 11)" || echo "  ✗ MAUI workload (.NET 11)"
    [ "$MAUI10_INSTALLED" = true ] && echo "  ✓ MAUI workload (.NET 10)" || echo "  ✗ MAUI workload (.NET 10)"
    [ "$XCODE_INSTALLED" = true ] && echo "  ✓ Xcode 27.2+" || echo "  ✗ Xcode 27.2+"
    [ "$CLI_TOOLS_INSTALLED" = true ] && echo "  ✓ Command Line Tools" || echo "  ✗ Command Line Tools"
    [ "$IOS_SIMULATOR_AVAILABLE" = true ] && echo "  ✓ iOS Simulator" || echo "  ✗ iOS Simulator"
    [ "$JAVA_INSTALLED" = true ] && echo "  ✓ Java JDK 21+" || echo "  ✗ Java JDK 21+"
    [ "$ANDROID_SDK_INSTALLED" = true ] && echo "  ✓ Android SDK" || echo "  ✗ Android SDK"
    [ "$ANDROID_AVD_AVAILABLE" = true ] && echo "  ✓ Android AVD" || echo "  ✗ Android AVD"
    [ "$PYTHON_INSTALLED" = true ] && echo "  ✓ Python 3" || echo "  ✗ Python 3"

    echo ""
    if [ "$VERIFICATION_PASSED" = true ]; then
        echo "Verification: ✓ Passed"
    elif [ "$VERIFICATION_PASSED" = false ]; then
        echo "Verification: ✗ Failed"
    else
        echo "Verification: - Not run (use --verify to run tests)"
    fi

    echo ""
}

print_next_steps() {
    # Determine overall status
    local required_deps_met=true
    [ "$DOTNET_INSTALLED" = false ] && required_deps_met=false
    [ "$MAUI_INSTALLED" = false ] && required_deps_met=false
    [ "$XCODE_INSTALLED" = false ] && required_deps_met=false
    [ "$CLI_TOOLS_INSTALLED" = false ] && required_deps_met=false
    [ "$IOS_SIMULATOR_AVAILABLE" = false ] && required_deps_met=false
    [ "$JAVA_INSTALLED" = false ] && required_deps_met=false
    [ "$ANDROID_SDK_INSTALLED" = false ] && required_deps_met=false
    [ "$ANDROID_AVD_AVAILABLE" = false ] && required_deps_met=false
    [ "$PYTHON_INSTALLED" = false ] && required_deps_met=false

    if [ "$required_deps_met" = true ]; then
        cat << 'EOF'
━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
 ✅ Environment Ready
━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━

Your development environment is fully configured.

Next Steps:
  1. Build the SDK:
     ./build.sh

  2. Run the example app:
     cd example
     ./build.sh --ios --run
     ./build.sh --android --run

  3. See CONTRIBUTING.md for development workflows

━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
EOF
        exit 0
    else
        cat << 'EOF'
━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
 ⚠ Setup Incomplete
━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━

Some required dependencies are still missing.

Next Steps:
  1. Review the summary above
  2. Run this script again to retry: ./setup.sh
  3. See CONTRIBUTING.md for manual setup instructions
  4. If issues persist, check the troubleshooting section

━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
EOF
        exit 1
    fi
}

# Argument parsing and help
parse_arguments() {
    while [[ $# -gt 0 ]]; do
        case $1 in
            -h|--help)
                SHOW_HELP=true
                shift
                ;;
            --verify-only)
                VERIFY_ONLY=true
                shift
                ;;
            --verify)
                RUN_VERIFICATION=true
                shift
                ;;
            *)
                echo "Unknown option: $1"
                echo "Run ./setup.sh --help for usage information"
                exit 2
                ;;
        esac
    done
}

show_help() {
    cat << 'EOF'
Datadog MAUI SDK - Environment Setup Script

Usage: ./setup.sh [OPTIONS]

This script checks for required development dependencies and
optionally installs missing components to prepare your environment
for contributing to the Datadog MAUI SDK.

Options:
  -h, --help          Show this help message
  --verify-only       Only run verification tests, skip detection/installation
  --verify            Run verification tests after setup

Examples:
  ./setup.sh                    # Full setup with prompts
  ./setup.sh --verify          # Setup + verification
  ./setup.sh --verify-only      # Only run verification

Required Dependencies:
  • .NET 11 SDK (11.0.1xx), .NET 10 SDK (10.0.4xx+), and .NET 9 Runtime
  • MAUI workloads for both .NET 11 and .NET 10
  • Xcode 27.2+ with Command Line Tools
  • iOS Simulator
  • Java JDK 21+
  • Android SDK (platforms;android-35, android-36, android-37.0, build-tools;37.0.0)
  • Android Virtual Device (AVD)
  • Python 3 (for NuGet merging and Android dependency resolution scripts)

For more information, see CONTRIBUTING.md
EOF
}

# Main execution
main() {
    parse_arguments "$@"

    if [ "$SHOW_HELP" = true ]; then
        show_help
        exit 0
    fi

    # If verify-only mode, skip detection and installation
    if [ "$VERIFY_ONLY" = true ]; then
        print_header "Verification Mode"
        echo "Running verification tests only (no detection or installation)"
        echo ""
        run_verification_test
        generate_setup_report
        if [ "$VERIFICATION_PASSED" = true ]; then
            exit 0
        else
            exit 1
        fi
    fi

    print_header "Datadog MAUI SDK - Environment Setup Check"

    # Platform check (exits if not macOS)
    check_macos

    # Check admin privileges early (before any installations)
    check_admin_privileges

    echo "Checking required dependencies..."
    echo ""

    # .NET and MAUI
    check_dotnet
    check_maui_workload

    # iOS tools
    check_xcode
    check_ios_simulator

    # Android tools
    check_java
    check_android_sdk
    check_android_emulator

    # Build tools
    check_python

    # Offer to install missing .NET components
    if [ "$DOTNET_INSTALLED" = false ] || [ "$MAUI_INSTALLED" = false ]; then
        echo ""
        print_header ".NET Components Missing"

        if prompt_user "Would you like to install missing .NET components now?"; then
            install_dotnet_components
        else
            echo ""
            echo "Skipping installation."
            echo -e "\n${BLUE}See CONTRIBUTING.md for manual installation instructions.${NC}"
        fi
    fi

    # Offer to install missing iOS components
    if [ "$XCODE_INSTALLED" = false ] || [ "$CLI_TOOLS_INSTALLED" = false ] || [ "$IOS_SIMULATOR_AVAILABLE" = false ]; then
        echo ""
        print_header "iOS Components Missing"

        if prompt_user "Would you like to set up missing iOS components now?"; then
            install_ios_components
        else
            echo ""
            echo "Skipping iOS setup."
            echo -e "\n${BLUE}See CONTRIBUTING.md for manual installation instructions.${NC}"
        fi
    fi

    # Offer to install missing Android components
    if [ "$JAVA_INSTALLED" = false ] || [ "$ANDROID_SDK_INSTALLED" = false ] || [ "$ANDROID_AVD_AVAILABLE" = false ]; then
        echo ""
        print_header "Android Components Missing"

        if prompt_user "Would you like to set up missing Android components now?"; then
            install_android_components
        else
            echo ""
            echo "Skipping Android setup."
            echo -e "\n${BLUE}See CONTRIBUTING.md for manual installation instructions.${NC}"
        fi
    fi

    # Run verification tests if requested
    if [ "$RUN_VERIFICATION" = true ]; then
        run_verification_test
    fi

    # Generate final report and next steps
    generate_setup_report
    print_next_steps
}

main "$@"
