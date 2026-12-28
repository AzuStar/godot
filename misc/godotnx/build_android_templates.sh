#!/usr/bin/env bash
#
# Builds the GodotNx Android export templates (C# edition) and installs them for the editor
# of the same GodotNx version. See misc/godotnx/README.md.
#
# Options (environment variables):
#   ARCHS="arm64"           Any of: arm64 arm32 x86_64 x86_32. Emulators on a PC need x86_64.
#   INSTALL=yes             "no" leaves the finished templates in bin/android_templates/.
#   DRY_RUN=0               "1" checks the requirements, prints the plan and stops.
#   NUM_JOBS                Parallel compile jobs. Default: all CPU threads.
#   ANDROID_HOME            Android SDK. Default: ~/Android/Sdk.
#   JAVA_HOME               JDK 17 or newer. Default: Java 21 from the system packages.
#   PYTHON_BIN              Python with SCons. Default: .venv/bin/python.

set -euo pipefail

ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd)"
BIN_DIR="${ROOT_DIR}/bin"
JAVA_PROJECT_DIR="${ROOT_DIR}/platform/android/java"
JNI_LIBS_DIR="${JAVA_PROJECT_DIR}/lib/libs"
OUT_DIR="${BIN_DIR}/android_templates"
DEPS_DIR="${BIN_DIR}/template_deps"

read -r -a ARCH_LIST <<< "${ARCHS:-arm64}"
INSTALL="${INSTALL:-yes}"
DRY_RUN="${DRY_RUN:-0}"
NUM_JOBS="${NUM_JOBS:-$(nproc)}"
PYTHON_BIN="${PYTHON_BIN:-${ROOT_DIR}/.venv/bin/python}"
SCONS_CACHE_DIR="${SCONS_CACHE_DIR:-${BIN_DIR}/scons_cache}"
SCONS_CACHE_LIMIT_GB="${SCONS_CACHE_LIMIT_GB:-30}"
export ANDROID_HOME="${ANDROID_HOME:-${HOME}/Android/Sdk}"
export JAVA_HOME="${JAVA_HOME:-/usr/lib/jvm/java-21-openjdk-amd64}"

fail() {
	echo "ERROR: $*" >&2
	exit 1
}

abi_of() {
	case "$1" in
		arm64) echo "arm64-v8a" ;;
		arm32) echo "armeabi-v7a" ;;
		x86_64) echo "x86_64" ;;
		x86_32) echo "x86" ;;
		*) return 1 ;;
	esac
}

# --- Requirements ---

cd "${ROOT_DIR}"

[[ ${#ARCH_LIST[@]} -gt 0 ]] || fail "ARCHS is empty."
for arch in "${ARCH_LIST[@]}"; do
	abi_of "${arch}" > /dev/null || fail "Unknown architecture '${arch}'. Use arm64, arm32, x86_64 or x86_32."
done
[[ "${INSTALL}" == "yes" || "${INSTALL}" == "no" ]] || fail "INSTALL must be yes or no."
"${PYTHON_BIN}" -m SCons --version > /dev/null 2>&1 || fail "No SCons for ${PYTHON_BIN}. Run: python3 -m venv .venv && .venv/bin/pip install scons"
# Gradle doesn't start without a "scons" command, although this script compiles the engine itself.
SCONS_PATH="$(dirname -- "${PYTHON_BIN}"):${PATH}"
PATH="${SCONS_PATH}" command -v scons > /dev/null || fail "No scons command next to ${PYTHON_BIN} or in PATH."
[[ -x "${JAVA_HOME}/bin/javac" ]] || fail "No JDK in ${JAVA_HOME}. Set JAVA_HOME, or run: sudo apt install openjdk-21-jdk"
command -v unzip > /dev/null || fail "unzip is not installed."

NDK_VERSION="$(sed -n "s/^ *ndkVersion *: *'\([^']*\)'.*/\1/p" "${JAVA_PROJECT_DIR}/app/config.gradle")"
COMPILE_SDK="$(sed -n "s/^ *compileSdk *: *\([0-9]*\).*/\1/p" "${JAVA_PROJECT_DIR}/app/config.gradle")"
BUILD_TOOLS="$(sed -n "s/^ *buildTools *: *'\([^']*\)'.*/\1/p" "${JAVA_PROJECT_DIR}/app/config.gradle")"
[[ -n "${NDK_VERSION}" && -n "${COMPILE_SDK}" && -n "${BUILD_TOOLS}" ]] || fail "Could not read the Android versions from config.gradle."

missing=()
[[ -d "${ANDROID_HOME}/platform-tools" ]] || missing+=("platform-tools")
[[ -d "${ANDROID_HOME}/build-tools/${BUILD_TOOLS}" ]] || missing+=("build-tools;${BUILD_TOOLS}")
[[ -d "${ANDROID_HOME}/platforms/android-${COMPILE_SDK}" ]] || missing+=("platforms;android-${COMPILE_SDK}")
[[ -d "${ANDROID_HOME}/ndk/${NDK_VERSION}" ]] || missing+=("ndk;${NDK_VERSION}")
if [[ ${#missing[@]} -gt 0 ]]; then
	echo "ERROR: The Android SDK in ${ANDROID_HOME} is incomplete. Run:" >&2
	printf '  %q' "${ANDROID_HOME}/cmdline-tools/latest/bin/sdkmanager" "${missing[@]}" >&2
	printf '\n' >&2
	exit 1
fi

VERSION="$("${PYTHON_BIN}" -c '
from methods import get_version_info
v = get_version_info(".mono", True)
number = "{major}.{minor}".format(**v) + (".{patch}".format(**v) if v["patch"] else "")
print("{}.{status}{module_config}.{build}".format(number, **v))
')"
INSTALL_DIR="${XDG_DATA_HOME:-${HOME}/.local/share}/godot/export_templates/${VERSION}"

echo "GodotNx version: ${VERSION}"
echo "Architectures:   ${ARCH_LIST[*]}"
echo "Android SDK:     ${ANDROID_HOME} (NDK ${NDK_VERSION})"
echo "Java:            ${JAVA_HOME}"
if [[ "${INSTALL}" == "yes" ]]; then
	echo "Install to:      ${INSTALL_DIR}"
else
	echo "Output:          ${OUT_DIR}"
fi

if [[ "${DRY_RUN}" == "1" ]]; then
	echo "Dry run only."
	exit 0
fi

# --- Libraries that official templates contain too ---

# Even frame pacing (Swappy).
if [[ ! -f thirdparty/swappy-frame-pacing/arm64-v8a/libswappy_static.a ]]; then
	"${PYTHON_BIN}" misc/scripts/install_swappy_android.py
fi

# Screen reader support (AccessKit). Kept out of bin/build_deps, so that Linux editor builds don't change.
ACCESSKIT_DIR="${DEPS_DIR}/bin/build_deps/accesskit"
if [[ ! -f "${ACCESSKIT_DIR}/include/accesskit.h" ]]; then
	mkdir -p "${DEPS_DIR}"
	(cd "${DEPS_DIR}" && "${PYTHON_BIN}" "${ROOT_DIR}/misc/scripts/install_accesskit.py")
fi

# --- Native libraries ---

# Gradle packs every library it finds here, so libraries of an older build must not be left over.
if [[ -d "${JNI_LIBS_DIR}" ]]; then
	find "${JNI_LIBS_DIR}/debug" "${JNI_LIBS_DIR}/release" -type f -name '*.so' -delete 2> /dev/null || true
fi

for target in template_release template_debug; do
	for arch in "${ARCH_LIST[@]}"; do
		echo "== Compiling ${target} for ${arch}"
		"${PYTHON_BIN}" -m SCons \
			platform=android \
			"target=${target}" \
			"arch=${arch}" \
			module_mono_enabled=yes \
			production=yes \
			debug_symbols=yes \
			separate_debug_symbols=yes \
			"accesskit_sdk_path=${ACCESSKIT_DIR}" \
			"cache_path=${SCONS_CACHE_DIR}" \
			"cache_limit=${SCONS_CACHE_LIMIT_GB}" \
			"-j${NUM_JOBS}"
	done
done

# --- Template packages ---

echo "== Packing the templates with Gradle"
mkdir -p "${OUT_DIR}"
rm -f "${BIN_DIR}/android_monoRelease.apk" "${BIN_DIR}/android_monoDebug.apk" "${BIN_DIR}/android_source.zip"
(cd "${JAVA_PROJECT_DIR}" && PATH="${SCONS_PATH}" ./gradlew --no-daemon --quiet generateGodotMonoTemplates)

for file in android_monoRelease.apk android_monoDebug.apk android_source.zip; do
	[[ -s "${BIN_DIR}/${file}" ]] || fail "Gradle did not create bin/${file}."
done
for apk in android_monoRelease.apk android_monoDebug.apk; do
	for arch in "${ARCH_LIST[@]}"; do
		lib="lib/$(abi_of "${arch}")/libgodot_android.so"
		matches="$(unzip -p "${BIN_DIR}/${apk}" "${lib}" 2> /dev/null | grep -acF "${VERSION}" || true)"
		[[ "${matches}" -gt 0 ]] || fail "${lib} in bin/${apk} is missing or is not version ${VERSION}."
	done
done

mv -f "${BIN_DIR}/android_monoRelease.apk" "${OUT_DIR}/android_release.apk"
mv -f "${BIN_DIR}/android_monoDebug.apk" "${OUT_DIR}/android_debug.apk"
mv -f "${BIN_DIR}/android_source.zip" "${OUT_DIR}/android_source.zip"
# Needed to read crash reports of released games: upload the release one to the Play Console.
for type in release debug; do
	mv -f "${BIN_DIR}/android-template-${type}-native-symbols.zip" "${OUT_DIR}/android_${type}_native_symbols.zip"
done
echo "${VERSION}" > "${OUT_DIR}/version.txt"

if [[ "${INSTALL}" == "yes" ]]; then
	mkdir -p "${INSTALL_DIR}"
	cp -f "${OUT_DIR}"/* "${INSTALL_DIR}/"
	echo "Installed to ${INSTALL_DIR}"
else
	echo "Done: ${OUT_DIR}"
fi
