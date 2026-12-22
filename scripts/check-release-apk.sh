#!/usr/bin/env bash
# Checks a PocketPC release APK before it is published. Fails (exit 1) when the APK:
#   - is debuggable (android:debuggable in the packaged manifest), which would let any computer trusted for USB
#     debugging read the app's files, including client.key;
#   - has no valid APK signature;
#   - is signed with the public debug key (android/app/debug-shared.keystore, password "android").
# Prints only public facts (the signer certificate's SHA-256), never a password or key.
#
# Usage: scripts/check-release-apk.sh path/to/app.apk
# Optional: POCKETPC_EXPECTED_CERT_SHA256=<hex> also requires that exact signer certificate (the release key's public
# fingerprint, from the "release" environment's variable POCKETPC_RELEASE_CERT_SHA256), so a swapped key is caught too.
# Needs the Android SDK build tools (ANDROID_HOME or ANDROID_SDK_ROOT) and keytool (any JDK).
set -euo pipefail

apk="${1:?usage: check-release-apk.sh path/to/app.apk}"
script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
shared_keystore="$script_dir/../android/app/debug-shared.keystore"

sdk="${ANDROID_HOME:-${ANDROID_SDK_ROOT:-}}"
if [[ -z "$sdk" || ! -d "$sdk/build-tools" ]]; then
    echo "check-release-apk: ANDROID_HOME (or ANDROID_SDK_ROOT) must point to an SDK with build tools" >&2
    exit 2
fi
build_tools="$(ls -d "$sdk"/build-tools/* | sort -V | tail -1)"
aapt2="$build_tools/aapt2"
apksigner="$build_tools/apksigner"

failed=0
fail() {
    echo "FAIL: $*" >&2
    failed=1
}

# 1. Not debuggable. aapt2 prints the attribute as "...:debuggable(0x0101000f)=true" (or a resource/hex form);
#    "application-debuggable" is badging's summary of the same flag.
manifest="$("$aapt2" dump xmltree --file AndroidManifest.xml "$apk")"
debuggable_attr="$(grep -E ':debuggable\(0x0101000f\)=' <<<"$manifest" || true)"
if [[ -n "$debuggable_attr" ]] && ! grep -Eq '=(false|0x0+|\(type 0x12\)0x0+)$' <<<"$debuggable_attr"; then
    fail "the APK is debuggable: $(sed 's/^ *//' <<<"$debuggable_attr")"
fi
if "$aapt2" dump badging "$apk" 2>/dev/null | grep -q '^application-debuggable'; then
    fail "the APK is debuggable (aapt2 badging: application-debuggable)"
fi

# 2. Validly signed (v2/v3 scheme included). apksigner prints the signer certificates' digests.
if ! certs="$("$apksigner" verify --print-certs "$apk" 2>/dev/null)"; then
    fail "the APK signature does not verify"
    certs=""
fi
signer_sha256="$(grep -m1 -i 'certificate SHA-256 digest' <<<"$certs" | awk '{print tolower($NF)}' || true)"
if [[ -z "$signer_sha256" ]]; then
    fail "no signer certificate found"
fi

# 3. Not the public debug key.
shared_sha256="$(keytool -list -v -keystore "$shared_keystore" -storepass android 2>/dev/null \
    | grep -m1 'SHA256:' | awk '{print $2}' | tr -d ':' | tr 'A-F' 'a-f')"
if [[ -z "$shared_sha256" ]]; then
    echo "check-release-apk: couldn't read the debug key's certificate from $shared_keystore" >&2
    exit 2
fi
if [[ -n "$signer_sha256" && "$signer_sha256" == "$shared_sha256" ]]; then
    fail "the APK is signed with the public debug key (debug-shared.keystore)"
fi

# 4. Optionally, exactly the expected release certificate.
expected="$(tr -d ': ' <<<"${POCKETPC_EXPECTED_CERT_SHA256:-}" | tr 'A-F' 'a-f')"
if [[ -n "$expected" && -n "$signer_sha256" && "$signer_sha256" != "$expected" ]]; then
    fail "the APK is signed with certificate $signer_sha256, not the expected release certificate $expected"
fi

if [[ "$failed" -ne 0 ]]; then
    exit 1
fi

echo "OK: $(basename "$apk") is not debuggable and is signed with the release key (certificate SHA-256 $signer_sha256)"
