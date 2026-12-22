#!/bin/bash
# Rebuilds the prebuilt OpenSSL in openssl/ (libcrypto.a for 4 ABIs + headers). Moonlight's native code uses only
# libcrypto (AES for the stream, RSA/X.509 for pairing).
#
# Current: OpenSSL 4.0.4 (1 Dec 2026), NDK 29.0.14206865, API 21 (the oldest the NDK and APP_PLATFORM support).
#   Source: https://github.com/openssl/openssl/releases/download/openssl-4.0.4/openssl-4.0.4.tar.gz
#   SHA-256: 88224ea8adb1e1802465e2c9095decc7ab8b44b55b9bcf734745bfc2acfa4cd2 (check it before building)
#
# Usage: ANDROID_NDK_HOME=/path/to/ndk ./build-openssl.sh /path/to/openssl-4.0.4 /path/to/output
# Then copy output/<abi>/libcrypto.a and output/include/openssl/*.h over openssl/ here.
#
# Configure writes one configuration.h per ABI; they differ only in the bignum word size (64-bit vs 32-bit ABIs) and
# RC4_INT (arm64). openssl/include/openssl/configuration.h is x86_64's with those two blocks chosen by __LP64__ and
# __aarch64__, so every ABI compiles against exactly what its library was built with.
set -euo pipefail

SRC="$(cd "${1:?openssl source folder}" && pwd)"
OUTPUT_DIR="$(mkdir -p "${2:?output folder}" && cd "$2" && pwd)"
export ANDROID_NDK_ROOT="${ANDROID_NDK_HOME:?set ANDROID_NDK_HOME}"
export PATH="$ANDROID_NDK_HOME/toolchains/llvm/prebuilt/linux-x86_64/bin:$PATH"

BASE_ARGS="no-shared no-ssl3 no-stdio no-engine no-hw"

for pair in android-arm64:arm64-v8a android-arm:armeabi-v7a android-x86:x86 android-x86_64:x86_64; do
    target="${pair%%:*}"; abi="${pair##*:}"
    build="$OUTPUT_DIR/build-$abi"
    rm -rf "$build"; mkdir -p "$build" "$OUTPUT_DIR/$abi"
    (cd "$build" && perl "$SRC/Configure" "$target" $BASE_ARGS -D__ANDROID_API__=21 && make build_libs -j"$(nproc)")
    cp "$build/libcrypto.a" "$OUTPUT_DIR/$abi/"
done

rm -rf "$OUTPUT_DIR/include"; mkdir -p "$OUTPUT_DIR/include/openssl"
cp "$SRC"/include/openssl/*.h "$OUTPUT_DIR/include/openssl/"
cp "$OUTPUT_DIR"/build-x86_64/include/openssl/*.h "$OUTPUT_DIR/include/openssl/"
echo "Now merge configuration.h as described above (diff build-*/include/openssl/configuration.h)."
