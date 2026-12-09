#!/usr/bin/env bash
# Package the previously verified Unity player with a separate Android install ID.
set -Eeuo pipefail
umask 077
build_run="${1:?source run and attempt required}"
source_sha="${2:?source commit required}"
apk_sha="${3:?source APK SHA-256 required}"
[[ "$build_run" =~ ^[0-9]+-[0-9]+$ && "$source_sha" =~ ^[a-f0-9]{40}$ && "$apk_sha" =~ ^[a-f0-9]{64}$ ]]
root=/tmp/aaris-codespaces/android-apk
source="$root/run-$build_run"
output="$root/install-repair-$build_run"
name=AarisGame-InstallFix.apk
package=com.aaris.game.installfix
android="$root/managed-editors/6000.3.26f1/Editor/Data/PlaybackEngines/AndroidPlayer"
tools="$android/SDK/build-tools/36.0.0"
original="$source/Build/AarisGame.apk"
owner_dir="$(getent passwd "$(id -u)" | cut -d: -f6)"
keystore="$owner_dir/.android/debug.keystore"
export JAVA_HOME="$android/OpenJDK"
export PATH="$JAVA_HOME/bin:$PATH"
export GRADLE_USER_HOME="$root/GradleUserHome"
export ANDROID_HOME="$android/SDK" ANDROID_SDK_ROOT="$android/SDK"

mkdir -p "$output"
exec 9>"$output/package.lock"
flock -w 60 9
test "$(git -C "$source/source" rev-parse HEAD)" = "$source_sha"
printf '%s  %s\n' "$apk_sha" "$original" | sha256sum --check --status
test -s "$keystore" && test ! -L "$keystore"
"$tools/apksigner" verify --min-sdk-version 33 --max-sdk-version 33 --print-certs "$original" >"$output/original-signer.txt"
cert="$(sed -n 's/^Signer #1 certificate SHA-256 digest: //p' "$output/original-signer.txt")"
local_cert="$(keytool -exportcert -keystore "$keystore" -storepass android -alias androiddebugkey 2>"$output/key-check.log" |
  sha256sum | cut -d' ' -f1)"
[[ "$cert" =~ ^[a-f0-9]{64}$ && "$local_cert" = "$cert" ]] || {
  echo AARIS_INSTALL_REPAIR_SIGNER_MISMATCH; exit 12;
}
echo AARIS_INSTALL_REPAIR_SOURCE_AND_SIGNER_VERIFIED

if ! test -s "$output/$name" && ! test -s "$output/staged.apk"; then
  stage="$(mktemp -d "$output/package.XXXXXXXX")"
  gradle_source="$source/source/Library/Bee/Android/Prj/IL2CPP/Gradle"
  test -d "$gradle_source"
  cp -a --reflink=auto "$gradle_source" "$stage/Gradle"
  cd "$stage/Gradle"
  python3 - "$package" <<'PY'
from pathlib import Path
import re
import sys


def replace_once(path, pattern, replacement):
    path = Path(path)
    updated, count = re.subn(pattern, replacement, path.read_text(), flags=re.MULTILINE)
    if count != 1:
        raise SystemExit(f"Unexpected generated Android setting in {path}")
    path.write_text(updated)


replace_once(
    "launcher/build.gradle", r'^(\s*applicationId\s+)"com\.aaris\.game"[ \t]*$',
    lambda match: f'{match[1]}"{sys.argv[1]}"',
)
replace_once(
    "launcher/build.gradle", r"^(\s*useLegacyPackaging\s+)true[ \t]*$", r"\g<1>false",
)
replace_once(
    "unityLibrary/src/main/AndroidManifest.xml", r'android:extractNativeLibs="true"',
    'android:extractNativeLibs="false"',
)
replace_once(
    "launcher/src/main/res/values/strings.xml", r'(<string name="app_name">)[^<]+',
    r'\g<1>Aaris Game (Install Fix)',
)
PY
  echo AARIS_INSTALL_REPAIR_GRADLE_STARTED
  launcher="$(find "$android/Tools/gradle/lib" -maxdepth 1 -name 'gradle-launcher-*.jar' -type f -print -quit)"
  test -s "$launcher" || { echo AARIS_INSTALL_REPAIR_GRADLE_LAUNCHER_MISSING; exit 20; }
  timeout 900 "$JAVA_HOME/bin/java" -classpath "$launcher" org.gradle.launcher.GradleMain \
    -Dorg.gradle.jvmargs=-Xmx4096m --offline --console=plain --max-workers=2 :launcher:assembleRelease >"$stage/gradle.log" 2>&1 || {
      echo AARIS_INSTALL_REPAIR_GRADLE_FAILED; exit 20;
    }
  echo AARIS_INSTALL_REPAIR_GRADLE_COMPLETE
  built=launcher/build/outputs/apk/release/launcher-release.apk
  test -s "$built"
  "$tools/zipalign" -P 16 -f 4 "$built" "$stage/aligned.apk"
  "$tools/apksigner" sign --ks "$keystore" --ks-key-alias androiddebugkey \
    --ks-pass pass:android --key-pass pass:android \
    --v1-signing-enabled true --v2-signing-enabled true --v3-signing-enabled true \
    --out "$stage/$name" "$stage/aligned.apk"
  mv "$stage/$name" "$output/staged.apk"
fi
candidate="$output/$name"
if ! test -s "$candidate"; then candidate="$output/staged.apk"; fi

"$tools/apksigner" verify --verbose --print-certs "$candidate" >"$output/signer.txt"
"$tools/apksigner" verify --min-sdk-version 23 --max-sdk-version 23 --verbose "$candidate" >"$output/signer-v1.txt"
grep -q '^Verified using v1 scheme .*: true$' "$output/signer-v1.txt"
grep -q '^Verified using v2 scheme .*: true$' "$output/signer.txt"
grep -q '^Verified using v3 scheme .*: true$' "$output/signer.txt"
grep -qxF "Signer #1 certificate SHA-256 digest: $cert" "$output/signer.txt"
"$tools/zipalign" -c -P 16 4 "$candidate"
"$tools/aapt" dump badging "$candidate" >"$output/badging.txt"
"$tools/aapt" dump xmltree "$candidate" AndroidManifest.xml >"$output/manifest.txt"
grep -qE "^package: name='com[.]aaris[.]game[.]installfix' " "$output/badging.txt"
grep -qxF "application-label:'Aaris Game (Install Fix)'" "$output/badging.txt"
grep -qxF "sdkVersion:'26'" "$output/badging.txt"
grep -qxF "targetSdkVersion:'33'" "$output/badging.txt"
grep -qE 'android:extractNativeLibs\([^)]*\)=\(type 0x12\)0x0$' "$output/manifest.txt"

python3 - "$original" "$candidate" <<'PY'
import hashlib
import struct
import sys
from zipfile import ZIP_STORED, ZipFile


def digest(stream):
    result = hashlib.sha256()
    for block in iter(lambda: stream.read(1024 * 1024), b""):
        result.update(block)
    return result.digest()


def without_swappy_build_id(binary):
    # Gradle relinks Unity's frame-pacing wrapper. Its GNU build ID can differ
    # even when all executable bytes are identical.
    assert binary[:4] == b"\x7fELF" and binary[5] == 1
    if binary[4] == 2:
        table_offset = struct.unpack_from("<Q", binary, 40)[0]
        entry_size, count, names_index = struct.unpack_from("<HHH", binary, 58)
        range_format, range_offset = "<QQ", 24
    else:
        assert binary[4] == 1
        table_offset = struct.unpack_from("<I", binary, 32)[0]
        entry_size, count, names_index = struct.unpack_from("<HHH", binary, 46)
        range_format, range_offset = "<II", 16
    names_offset, names_size = struct.unpack_from(
        range_format, binary, table_offset + names_index * entry_size + range_offset)
    names = binary[names_offset:names_offset + names_size]
    for index in range(count):
        entry = table_offset + index * entry_size
        name_offset = struct.unpack_from("<I", binary, entry)[0]
        if names[name_offset:].split(b"\0", 1)[0] != b".note.gnu.build-id":
            continue
        note_offset, note_size = struct.unpack_from(
            range_format, binary, entry + range_offset)
        assert note_size == 36 and binary[note_offset:note_offset + 16] == (
            struct.pack("<III", 4, 20, 3) + b"GNU\0")
        start = note_offset + 16
        return binary[:start] + bytes(20) + binary[start + 20:]
    raise AssertionError("Swappy GNU build ID note missing")



def payload(archive):
    return {
        entry.filename for entry in archive.infolist()
        if entry.filename.startswith(("assets/", "lib/")) and not entry.is_dir()
    }


with ZipFile(sys.argv[1]) as original, ZipFile(sys.argv[2]) as repaired, open(sys.argv[2], "rb") as apk:
    assert repaired.testzip() is None
    assert len(repaired.infolist()) == len(repaired.NameToInfo)
    names = payload(original)
    assert names and names == payload(repaired)
    for name in sorted(names):
        if name.startswith("lib/"):
            info = repaired.getinfo(name)
            assert info.compress_type == ZIP_STORED, name
            apk.seek(info.header_offset + 26)
            file_len, extra_len = struct.unpack("<HH", apk.read(4))
            assert (info.header_offset + 30 + file_len + extra_len) % 16384 == 0, name
        with original.open(name) as left, repaired.open(name) as right:
            if name.endswith("/libswappywrapper.so"):
                assert without_swappy_build_id(left.read()) == without_swappy_build_id(right.read()), name
            else:
                assert digest(left) == digest(right), name
    print("AARIS_INSTALL_REPAIR_UNITY_PAYLOAD_VERIFIED")
PY
if test "$candidate" != "$output/$name"; then mv "$candidate" "$output/$name"; fi
cd "$output"
sha256sum "$name" > AarisGame-InstallFix.sha256
cat AarisGame-InstallFix.sha256
echo AARIS_INSTALL_REPAIR_PACKAGE_VERIFIED
