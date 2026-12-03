#!/bin/bash
# Builds the uoquitoqui_aec plugin into ../Runtime/Plugins for Android, iOS and the macOS Editor.
# Needs meson, ninja, Xcode and an Android NDK (ANDROID_NDK_HOME).
set -euo pipefail

cd "$(dirname "$0")"
: "${ANDROID_NDK_HOME:?Set ANDROID_NDK_HOME to an Android NDK}"

BUILD=build
PLUGINS=../Runtime/Plugins
ANDROID_API=23
IOS_MIN=13.0
MACOS_MIN=11.0
TOOLCHAIN="$ANDROID_NDK_HOME/toolchains/llvm/prebuilt/darwin-x86_64/bin"

mkdir -p "$BUILD"

# cross_file <name> <system> <cpu_family> <cpu> <c compiler> <cpp compiler> <ar> <strip> <extra args...>
cross_file() {
  local name=$1 system=$2 family=$3 cpu=$4 cc=$5 cxx=$6 ar=$7 strip=$8
  shift 8
  local args=""
  for arg in "$@"; do args+="'$arg', "; done
  cat > "$BUILD/$name.ini" <<INI
[binaries]
c = '$cc'
cpp = '$cxx'
ar = '$ar'
strip = '$strip'

[built-in options]
c_args = [$args]
cpp_args = [$args]
c_link_args = [$args]
cpp_link_args = [$args]

[host_machine]
system = '$system'
cpu_family = '$family'
cpu = '$cpu'
endian = 'little'
INI
}

configure_and_build() {
  local name=$1
  shift
  meson setup "$BUILD/$name" . --cross-file "$BUILD/$name.ini" "$@" --reconfigure 2>/dev/null \
    || meson setup "$BUILD/$name" . --cross-file "$BUILD/$name.ini" "$@"
  ninja -C "$BUILD/$name"
}

# android <abi> <cpu_family> <cpu> <triple> <extra args...>
android() {
  local abi=$1 family=$2 cpu=$3 triple=$4
  shift 4
  cross_file "android-$abi" android "$family" "$cpu" \
    "$TOOLCHAIN/$triple$ANDROID_API-clang" "$TOOLCHAIN/$triple$ANDROID_API-clang++" \
    "$TOOLCHAIN/llvm-ar" "$TOOLCHAIN/llvm-strip" -fvisibility=hidden -ffunction-sections -fdata-sections "$@"
  configure_and_build "android-$abi"
  mkdir -p "$PLUGINS/Android/libs/$abi"
  "$TOOLCHAIN/llvm-strip" --strip-unneeded -o "$PLUGINS/Android/libs/$abi/libuoquitoqui_aec.so" \
    "$BUILD/android-$abi/libuoquitoqui_aec.so"
}

macos() {
  local arch=$1 family=$2
  cross_file "macos-$arch" darwin "$family" "$arch" clang clang++ ar strip \
    -arch "$arch" "-mmacosx-version-min=$MACOS_MIN" -fvisibility=hidden
  configure_and_build "macos-$arch"
}

ios() {
  local sdk
  sdk=$(xcrun --sdk iphoneos --show-sdk-path)
  cross_file ios darwin aarch64 arm64 clang clang++ ar strip \
    -arch arm64 -isysroot "$sdk" "-miphoneos-version-min=$IOS_MIN" -fvisibility=hidden
  configure_and_build ios -Dstatic_plugin=true

  # One relocatable object that only exports the plugin's own functions, so the WebRTC and
  # abseil symbols cannot collide with other libraries linked into the game.
  local archives
  archives=$(find "$BUILD/ios/subprojects" -name '*.a')
  xcrun --sdk iphoneos ld -r -arch arm64 -platform_version ios "$IOS_MIN" "$(xcrun --sdk iphoneos --show-sdk-version)" \
    -exported_symbols_list exports.txt -force_load "$BUILD/ios/libuoquitoqui_aec_wrapper.a" \
    -o "$BUILD/ios/uoquitoqui_aec.o" $archives
  rm -f "$PLUGINS/iOS/libuoquitoqui_aec.a"
  xcrun --sdk iphoneos libtool -static -o "$PLUGINS/iOS/libuoquitoqui_aec.a" "$BUILD/ios/uoquitoqui_aec.o"
}

android arm64-v8a aarch64 aarch64 aarch64-linux-android
# 32-bit Android has no 64-bit file offsets before API 24, and meson asks for them by default.
android armeabi-v7a arm armv7a armv7a-linux-androideabi -U_FILE_OFFSET_BITS

macos arm64 aarch64
macos x86_64 x86_64
mkdir -p "$PLUGINS/macOS"
lipo -create "$BUILD/macos-arm64/libuoquitoqui_aec.dylib" "$BUILD/macos-x86_64/libuoquitoqui_aec.dylib" \
  -output "$PLUGINS/macOS/libuoquitoqui_aec.dylib"
strip -x "$PLUGINS/macOS/libuoquitoqui_aec.dylib"
codesign --force --sign - "$PLUGINS/macOS/libuoquitoqui_aec.dylib"

ios
