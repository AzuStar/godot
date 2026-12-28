#!/usr/bin/env bash
#
# Run this on a Mac. Builds everything needed to export C# games to iOS:
#   1. The GodotNx editor for macOS. C# games can only be exported to iOS from a macOS editor.
#   2. The iOS export templates of the same version, installed for that editor.
# See misc/godotnx/README.md.
#
# Options (environment variables):
#   PARTS="editor ios"      Leave one out to build only the other.
#   INSTALL=yes             "no" leaves the finished template in bin/ios_templates/.
#   DRY_RUN=0               "1" checks the requirements, prints the plan and stops.
#   NUM_JOBS                Parallel compile jobs. Default: all CPU threads.
#
# macOS comes with bash 3.2, so newer bash features can't be used here.

set -euo pipefail

ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd)"
BIN_DIR="${ROOT_DIR}/bin"
OUT_DIR="${BIN_DIR}/ios_templates"
PYTHON_BIN="${ROOT_DIR}/.venv/bin/python"
ACCESSKIT_DIR="${BIN_DIR}/build_deps/accesskit"

PARTS="${PARTS:-editor ios}"
INSTALL="${INSTALL:-yes}"
DRY_RUN="${DRY_RUN:-0}"

fail() {
	echo "ERROR: $*" >&2
	exit 1
}

# --- Requirements ---

cd "${ROOT_DIR}"

build_editor=no
build_ios=no
for part in ${PARTS}; do
	case "${part}" in
		editor) build_editor=yes ;;
		ios) build_ios=yes ;;
		*) fail "Unknown part '${part}'. Use editor or ios." ;;
	esac
done
[[ "${INSTALL}" == "yes" || "${INSTALL}" == "no" ]] || fail "INSTALL must be yes or no."

[[ "$(uname -s)" == "Darwin" ]] || fail "This script only works on a Mac."
NUM_JOBS="${NUM_JOBS:-$(sysctl -n hw.ncpu)}"

XCODE_VERSION="$(xcodebuild -version 2> /dev/null | sed -n 's/^Xcode \([0-9]*\).*/\1/p')" || true
[[ -n "${XCODE_VERSION}" ]] || fail "Xcode is not ready. Install it from the App Store, open it once, then run: sudo xcode-select -s /Applications/Xcode.app/Contents/Developer"
[[ "${XCODE_VERSION}" -ge 26 ]] || fail "Xcode ${XCODE_VERSION} is too old. Godot 4.8 is built with Xcode 26 or newer."
for sdk in iphoneos iphonesimulator; do
	xcrun --sdk "${sdk}" --show-sdk-path > /dev/null 2>&1 || fail "Xcode has no ${sdk} SDK. Run: xcodebuild -downloadPlatform iOS"
done

command -v python3 > /dev/null || fail "python3 is not installed."
command -v dotnet > /dev/null || fail "The .NET SDK is not installed. Get .NET 10 from https://dotnet.microsoft.com/download"
dotnet --list-sdks | grep -q '^10\.' || fail "The .NET 10 SDK is missing. Get it from https://dotnet.microsoft.com/download"

case "$(uname -m)" in
	arm64)
		MAC_ARCH="arm64"
		RENDERING_FLAGS="metal=yes vulkan=no"
		;;
	x86_64)
		# Godot's Metal driver needs Apple silicon, so Intel Macs run the editor with Vulkan.
		MAC_ARCH="x86_64"
		RENDERING_FLAGS="metal=no vulkan=yes"
		if [[ "${build_editor}" == "yes" && ! -d "${HOME}/VulkanSDK" ]]; then
			fail "Intel Macs need the Vulkan SDK. Run: bash misc/scripts/install_vulkan_sdk_macos.sh"
		fi
		;;
	*) fail "Unknown processor type $(uname -m)." ;;
esac

VERSION="$(python3 -c '
from methods import get_version_info
v = get_version_info(".mono", True)
number = "{major}.{minor}".format(**v) + (".{patch}".format(**v) if v["patch"] else "")
print("{}.{status}{module_config}.{build}".format(number, **v))
')"
INSTALL_DIR="${HOME}/Library/Application Support/Godot/export_templates/${VERSION}"

echo "GodotNx version: ${VERSION}"
echo "Parts:           ${PARTS}"
echo "Mac:             ${MAC_ARCH}, Xcode ${XCODE_VERSION}"
if [[ "${build_ios}" == "yes" ]]; then
	if [[ "${INSTALL}" == "yes" ]]; then
		echo "Install to:      ${INSTALL_DIR}"
	else
		echo "Output:          ${OUT_DIR}"
	fi
fi

if [[ "${DRY_RUN}" == "1" ]]; then
	echo "Dry run only."
	exit 0
fi

# --- Build tools and libraries ---

if ! "${PYTHON_BIN}" -m SCons --version > /dev/null 2>&1; then
	python3 -m venv .venv
	"${PYTHON_BIN}" -m pip install --quiet scons
fi

# Screen reader support, as in official builds.
if [[ ! -f "${ACCESSKIT_DIR}/include/accesskit.h" ]]; then
	"${PYTHON_BIN}" misc/scripts/install_accesskit.py
fi

build() {
	"${PYTHON_BIN}" -m SCons "$@" \
		module_mono_enabled=yes \
		"cache_path=${BIN_DIR}/scons_cache" \
		cache_limit=30 \
		"-j${NUM_JOBS}"
}

# --- Editor ---

if [[ "${build_editor}" == "yes" ]]; then
	EDITOR_BIN="${BIN_DIR}/godot.macos.editor.${MAC_ARCH}.mono"
	EDITOR_APP="${BIN_DIR}/godot_macos_editor_mono.app"

	build_mac_editor() {
		# RENDERING_FLAGS holds several options, so it must stay unquoted.
		# shellcheck disable=SC2086
		build platform=macos target=editor "arch=${MAC_ARCH}" ${RENDERING_FLAGS} angle=no \
			optimize=speed_trace scu_build=yes "$@"
	}

	echo "== Compiling the macOS editor"
	build_mac_editor
	[[ -x "${EDITOR_BIN}" ]] || fail "${EDITOR_BIN} was not created."

	echo "== Building the C# libraries"
	"${EDITOR_BIN}" --headless --generate-mono-glue modules/mono/glue
	DOTNET_CLI_HOME="${BIN_DIR}/dotnet_home" NUGET_PACKAGES="${BIN_DIR}/nuget_packages" \
		"${PYTHON_BIN}" modules/mono/build_scripts/build_assemblies.py --godot-output-dir ./bin

	# Every GodotNx version uses the same NuGet version number, so .NET would keep using the packages
	# of an older build from its cache. It copies them again from bin/GodotSharp/Tools/nupkgs.
	NUPKG="$(ls -t "${BIN_DIR}"/GodotSharp/Tools/nupkgs/Godot.NET.Sdk.*.nupkg 2> /dev/null | head -n 1)" || true
	[[ -n "${NUPKG}" ]] || fail "The C# packages were not created in bin/GodotSharp/Tools/nupkgs."
	NUGET_VERSION="$(basename "${NUPKG}" .nupkg)"
	NUGET_VERSION="${NUGET_VERSION#Godot.NET.Sdk.}"
	for package in godot.net.sdk godot.sourcegenerators godotsharp godotsharpeditor; do
		rm -rf "${HOME}/.nuget/packages/${package}/${NUGET_VERSION:?}"
	done

	echo "== Creating the editor app"
	# The app contains a copy of bin/GodotSharp, so it can only be created after the C# libraries.
	build_mac_editor generate_bundle=yes
	[[ -x "${EDITOR_APP}/Contents/MacOS/Godot" && -d "${EDITOR_APP}/Contents/Resources/GodotSharp" ]] || fail "${EDITOR_APP} is incomplete."
	codesign --verify --deep "${EDITOR_APP}" || fail "${EDITOR_APP} is not signed correctly."
	echo "Editor: ${EDITOR_APP}"
fi

# --- iOS templates ---

if [[ "${build_ios}" == "yes" ]]; then
	build_ios_library() {
		# Only Metal: it is Godot's default on iOS, and Vulkan would need the MoltenVK library.
		build platform=ios arch=arm64 production=yes vulkan=no "$@"
	}

	rm -f "${BIN_DIR}/godot_ios.zip"
	echo "== Compiling the iOS release template"
	build_ios_library target=template_release
	echo "== Compiling the iOS debug template and packing both"
	build_ios_library target=template_debug generate_bundle=yes
	[[ -s "${BIN_DIR}/godot_ios.zip" ]] || fail "bin/godot_ios.zip was not created."

	for type in release debug; do
		lib="libgodot.ios.${type}.xcframework/ios-arm64/libgodot.a"
		matches="$(unzip -p "${BIN_DIR}/godot_ios.zip" "${lib}" 2> /dev/null | LC_ALL=C grep -acF "${VERSION}" || true)"
		[[ "${matches}" -gt 0 ]] || fail "${lib} in bin/godot_ios.zip is missing or is not version ${VERSION}."
	done

	mkdir -p "${OUT_DIR}"
	mv -f "${BIN_DIR}/godot_ios.zip" "${OUT_DIR}/ios.zip"
	echo "${VERSION}" > "${OUT_DIR}/version.txt"

	if [[ "${INSTALL}" == "yes" ]]; then
		mkdir -p "${INSTALL_DIR}"
		cp -f "${OUT_DIR}/ios.zip" "${OUT_DIR}/version.txt" "${INSTALL_DIR}/"
		echo "iOS templates: ${INSTALL_DIR}"
	else
		echo "iOS templates: ${OUT_DIR}"
	fi
fi
