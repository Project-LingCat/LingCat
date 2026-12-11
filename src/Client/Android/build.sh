#!/usr/bin/env bash
set -euo pipefail

android_dir=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
repo_dir=$(cd -- "$android_dir/../../.." && pwd)

if [[ ${1:-} == --help || ${1:-} == -h ]]; then
    printf '%s\n' 'Usage: build.sh [--aar-only]' \
        'Set ANDROID_HOME (or ANDROID_SDK_ROOT) to your Android SDK.' \
        'Optional: NDK overrides the r26d LLVM toolchain directory; GRADLE overrides the Gradle executable.'
    exit 0
fi
if (( $# > 1 )) || [[ $# == 1 && $1 != --aar-only ]]; then
    printf '%s\n' 'Usage: build.sh [--aar-only]' >&2
    exit 2
fi

sdk=${ANDROID_HOME:-${ANDROID_SDK_ROOT:-}}
if [[ -z $sdk || ! -d $sdk ]]; then
    printf '%s\n' 'Set ANDROID_HOME or ANDROID_SDK_ROOT to a valid Android SDK directory.' >&2
    exit 1
fi
export ANDROID_HOME="$sdk"
ndk=${NDK:-"$sdk/ndk/26.3.11579264/toolchains/llvm/prebuilt/linux-x86_64"}
if [[ ! -x $ndk/bin/clang || ! -x $ndk/bin/llvm-objcopy ]]; then
    printf 'NDK toolchain not found: %s\nInstall Android NDK r26d (26.3.11579264) or set NDK to its LLVM toolchain directory.\n' "$ndk" >&2
    exit 1
fi

gradle=${GRADLE:-gradle}
for tool in dotnet protoc "$gradle"; do
    if ! command -v "$tool" >/dev/null; then
        printf 'Required executable not found: %s\n' "$tool" >&2
        exit 1
    fi
done

native_dir="$repo_dir/artifacts/android-arm64"
aar="$android_dir/build/outputs/aar/lingcat-client-protocol-android-arm64.aar"
apk="$android_dir/app/build/outputs/apk/debug/app-debug.apk"

# Resolve global.json against the repository even when invoked from elsewhere.
(
    cd -- "$repo_dir"
    dotnet publish src/Client/LingCat.JavaNativeBridge -c Release -r android-arm64 \
        -p:PublishAot=true -p:PublishAotUsingRuntimePack=true \
        "-p:CppCompilerAndLinker=$ndk/bin/clang" "-p:ObjCopyName=$ndk/bin/llvm-objcopy" \
        -o "$native_dir"
)

"$gradle" -p "$android_dir" assembleLingCatProtocolAar \
    "-PlingcatNativeDir=$native_dir" \
    "-PlingcatAndroidSodium=$native_dir/libsodium.so" \
    "-PlingcatAndroidCryptoJar=$native_dir/libSystem.Security.Cryptography.Native.Android.jar"
printf 'AAR: %s\n' "$aar"

if [[ ${1:-} != --aar-only ]]; then
    "$gradle" -p "$android_dir" :app:assembleDebug "-PlingcatProtocolAar=$aar"
    printf 'APK: %s\n' "$apk"
fi
