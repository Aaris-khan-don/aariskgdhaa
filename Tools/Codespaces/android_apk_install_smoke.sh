#!/usr/bin/env bash
# Install the exact release candidate twice on a fresh, ARM-capable Android 13
# emulator. This verifies PackageManager acceptance, not game runtime or phones.
# Usage: android_apk_install_smoke.sh APK APPLICATION_ID CERTIFICATE_SHA256
set -Eeuo pipefail
umask 077

fail() { printf 'AARIS_APK_INSTALL_SMOKE_%s\n' "$1" >&2; exit "${2:-1}"; }
[[ $# == 3 ]] || fail ARGUMENTS_INVALID 2
apk="$(realpath -- "$1")"
package="$2"
certificate="$3"
[[ -f "$apk" && "$package" =~ ^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z][A-Za-z0-9_]*)+$ &&
   "$certificate" =~ ^[a-f0-9]{64}$ ]] || fail ARGUMENTS_INVALID 2
coexist=false
if [[ "$package" == "com.aaris.game.test.k$certificate" ]]; then
  coexist=true
elif [[ "$package" != com.aaris.game ]]; then
  fail PACKAGE_PROFILE_INVALID 2
fi
[[ "${GITHUB_ACTIONS:-}" == true && "${RUNNER_ENVIRONMENT:-}" == github-hosted &&
   "${RUNNER_OS:-}" == Linux && "${RUNNER_ARCH:-}" == X64 ]] || fail HOST_UNSUPPORTED 3
[[ -c /dev/kvm && -r /dev/kvm && -w /dev/kvm ]] || fail KVM_UNAVAILABLE 4

work="$(mktemp -d "${RUNNER_TEMP:?}/aaris-apk-install.XXXXXXXX")"
host_sdk="${ANDROID_HOME:?Android SDK required on the runner}"
manager="$host_sdk/cmdline-tools/latest/bin"
[[ -x "$manager/sdkmanager" && -x "$manager/avdmanager" ]] || fail SDK_MANAGER_MISSING 5
if [[ -n "${JAVA_HOME_21_X64:-}" ]]; then export JAVA_HOME="$JAVA_HOME_21_X64"; fi
export PATH="${JAVA_HOME:?}/bin:$PATH"

# This installs test tools on the disposable Actions runner, never changes the
# Codespace's Unity SDK/NDK, and never invokes Unity or generates signing keys.
if ! timeout 480 "$manager/sdkmanager" --sdk_root="$host_sdk" --install \
    'emulator' 'platform-tools' 'build-tools;35.0.0' >"$work/sdk-tools.log" 2>&1; then
  fail SDK_TOOLS_FAILED 6
fi
build_tools="$host_sdk/build-tools/35.0.0"
[[ -x "$build_tools/apksigner" && -x "$build_tools/aapt2" &&
   -x "$host_sdk/emulator/emulator" && -x "$host_sdk/platform-tools/adb" ]] || fail SDK_TOOLS_MISSING 6

apk_sha256="$(sha256sum -- "$apk" | cut -d' ' -f1)"
apk_bytes="$(stat -c %s -- "$apk")"
if ! "$build_tools/apksigner" verify --verbose --print-certs "$apk" >"$work/candidate-signer.txt" 2>&1; then
  fail SIGNATURE_INVALID 7
fi
"$build_tools/aapt2" dump badging "$apk" >"$work/candidate-badging.txt"
python3 - "$work" "$package" "$certificate" <<'PY'
import pathlib, re, sys
work = pathlib.Path(sys.argv[1])
signers = set(re.findall(r"^(?:Signer #\d+|V[\d.]+ Signer):? certificate SHA-256 digest:\s*([a-fA-F0-9]{64})\s*$",
                         (work / "candidate-signer.txt").read_text(), re.M))
if {s.lower() for s in signers} != {sys.argv[3]}:
    raise SystemExit("AARIS_APK_INSTALL_SMOKE_CERTIFICATE_MISMATCH")
badging = (work / "candidate-badging.txt").read_text()
identity = re.search(r"^package: name='([^']+)' versionCode='([0-9]+)'", badging, re.M)
if not identity or identity[1] != sys.argv[2]:
    raise SystemExit("AARIS_APK_INSTALL_SMOKE_PACKAGE_MISMATCH")
(work / "version-code.txt").write_text(identity[2])
PY

# Some current API 33 images omit ARM translation. Pin the Google image proven
# by run 48451858778; its source.properties says revision 9 although the archive
# is named r10. The byte pin is independently published by Android's own build:
# https://android.googlesource.com/platform/tools/base/+/7bf1856df50fac20b1ddb25868c2e712ee54f3a8/bazel/toplevel.WORKSPACE
image_url=https://dl.google.com/android/repository/sys-img/google_apis/x86_64-33_r10.zip
image_sha256=71cd5ab0990ae34a98f48d1b282414219ba22160e253f7bf8d91d84a08d4da57
if ! curl --fail --location --silent --show-error --proto '=https' --proto-redir '=https' \
    --retry 2 --connect-timeout 30 --max-time 420 "$image_url" -o "$work/image.zip"; then
  fail IMAGE_DOWNLOAD_FAILED 8
fi
printf '%s  %s\n' "$image_sha256" "$work/image.zip" | sha256sum --check --status || fail IMAGE_HASH_MISMATCH 9
sdk="$work/sdk"
mkdir -p "$sdk/system-images/android-33/google_apis" "$work/avd"
unzip -q "$work/image.zip" -d "$sdk/system-images/android-33/google_apis"
image="$sdk/system-images/android-33/google_apis/x86_64"
[[ -f "$image/system.img" && -f "$image/source.properties" ]] || fail IMAGE_LAYOUT_INVALID 10
grep -qxF 'AndroidVersion.ApiLevel=33' "$image/source.properties" || fail IMAGE_API_INVALID 10
grep -qxF 'SystemImage.Abi=x86_64' "$image/source.properties" || fail IMAGE_ABI_INVALID 10
grep -qxF 'SystemImage.TagId=google_apis' "$image/source.properties" || fail IMAGE_TAG_INVALID 10
rm -- "$work/image.zip"
ln -s "$host_sdk/emulator" "$sdk/emulator"
ln -s "$host_sdk/platform-tools" "$sdk/platform-tools"
# avdmanager can infer its SDK from its own location. Keep its distribution in
# the isolated SDK instead of allowing it to discover host images accidentally.
mkdir -p "$sdk/cmdline-tools/latest"
cp -a "$host_sdk/cmdline-tools/latest/." "$sdk/cmdline-tools/latest/"
manager="$sdk/cmdline-tools/latest/bin"
export ANDROID_HOME="$sdk" ANDROID_SDK_ROOT="$sdk" ANDROID_AVD_HOME="$work/avd"
printf 'no\n' | "$manager/avdmanager" create avd --name aaris-release-api33 \
  --package 'system-images;android-33;google_apis;x86_64' >"$work/avd-create.log" 2>&1

# Never select a handset, existing AVD or arbitrary adb default device.
device=emulator-5580
python3 - <<'PY'
import socket
sockets = []
try:
    for port in (5580, 5581):
        sock = socket.socket()
        sock.bind(("127.0.0.1", port))
        sockets.append(sock)
finally:
    for sock in sockets:
        sock.close()
PY
adb="$host_sdk/platform-tools/adb"
"$host_sdk/emulator/emulator" -avd aaris-release-api33 -port 5580 \
  -no-window -no-audio -no-boot-anim -no-snapshot -gpu swiftshader_indirect \
  -accel on -memory 3072 -cores 2 -partition-size 8192 >"$work/emulator.log" 2>&1 &
emulator_pid=$!
finish() {
  kill "$emulator_pid" 2>/dev/null || true
  for ((stopping=0; stopping<25; stopping++)); do
    kill -0 "$emulator_pid" 2>/dev/null || break
    sleep 0.2
  done
  kill -KILL "$emulator_pid" 2>/dev/null || true
  wait "$emulator_pid" 2>/dev/null || true
}
trap finish EXIT
booted=false
boot_deadline=$((SECONDS + 360))
while ((SECONDS < boot_deadline)); do
  kill -0 "$emulator_pid" 2>/dev/null || fail EMULATOR_EXITED 11
  if [[ "$(timeout 5 "$adb" -s "$device" shell getprop sys.boot_completed 2>/dev/null | tr -d '\r')" == 1 ]]; then
    booted=true
    break
  fi
  sleep 3
done
[[ "$booted" == true ]] || fail BOOT_TIMEOUT 12
[[ "$("$adb" -s "$device" shell getprop ro.build.version.sdk | tr -d '\r')" == 33 ]] || fail DEVICE_API_MISMATCH 13
abis="$("$adb" -s "$device" shell getprop ro.product.cpu.abilist | tr -d '\r')"
[[ ",$abis," == *,arm64-v8a,* ]] || fail ARM64_TRANSLATION_MISSING 13
[[ "$("$adb" -s "$device" shell getprop ro.dalvik.vm.native.bridge | tr -d '\r')" == libndk_translation.so ]] || fail NATIVE_BRIDGE_MISMATCH 13
[[ "$("$adb" -s "$device" shell getprop ro.build.fingerprint | tr -d '\r')" == \
   google/sdk_gphone_x86_64/emu64xa:13/TE1A.220922.025/9795748:userdebug/dev-keys ]] || fail IMAGE_FINGERPRINT_MISMATCH 13
"$adb" -s "$device" shell pm list packages >"$work/initial-packages.txt"
if grep -qxF "package:$package" "$work/initial-packages.txt"; then fail PACKAGE_NOT_FRESH 14; fi
printf 'AARIS_APK_INSTALL_SMOKE_DEVICE api=33 abis=%s\n' "$abis"

# These are public immutable release bytes, not credentials or a request to
# inspect the owner's phone. Install them only on this new test emulator.
fetch_legacy() {
  local output="$1" expected_sha="$2" url="$3"
  if ! curl --fail --location --silent --show-error --proto '=https' --proto-redir '=https' \
      --retry 2 --connect-timeout 30 --max-time 300 "$url" -o "$output"; then
    fail LEGACY_DOWNLOAD_FAILED 18
  fi
  printf '%s  %s\n' "$expected_sha" "$output" | sha256sum --check --status || fail LEGACY_HASH_MISMATCH 18
}
if [[ "$coexist" == true ]]; then
  fetch_legacy "$work/original.apk" 1fe0213f0e3b40522680dd87f97d8b4396e9ca96d5d69f04185a6683ab5cc1b6 \
    https://github.com/sundamunda299-rok/Unity-Game-Aris/releases/download/apk-test-48298823644-1/AarisGame.apk
  fetch_legacy "$work/installfix.apk" 3b2be7faef8dd8efc54eda8ed12be63f7ab39ebb1437761586ecb58fa714655e \
    https://github.com/sundamunda299-rok/Unity-Game-Aris/releases/download/apk-installfix-48333808042-1/AarisGame-InstallFix.apk
fi

verify_installed() {
  local phase="$1" expected_hash="${2:-$apk_sha256}" installed
  "$adb" -s "$device" shell pm path "$package" | tr -d '\r' >"$work/$phase-path.txt"
  installed="$(python3 - "$work/$phase-path.txt" <<'PY'
import pathlib, re, sys
paths = pathlib.Path(sys.argv[1]).read_text().splitlines()
if len(paths) != 1 or not re.fullmatch(r"package:/data/app/[^\s]+/base\.apk", paths[0]):
    raise SystemExit("AARIS_APK_INSTALL_SMOKE_INSTALLED_PACKAGE_INVALID")
print(paths[0].removeprefix("package:"))
PY
)"
  timeout 180 "$adb" -s "$device" pull "$installed" "$work/installed.apk" >"$work/$phase-pull.log" 2>&1
  [[ "$(sha256sum "$work/installed.apk" | cut -d' ' -f1)" == "$expected_hash" ]] || fail INSTALLED_BYTES_MISMATCH 16
  rm -- "$work/installed.apk"
  "$adb" -s "$device" shell dumpsys package "$package" >"$work/$phase-package.txt"
  grep -q 'primaryCpuAbi=arm64-v8a' "$work/$phase-package.txt" || fail INSTALLED_ABI_MISMATCH 16
  "$adb" -s "$device" shell cmd package resolve-activity --brief \
    -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -p "$package" |
    tr -d '\r' >"$work/$phase-launcher.txt"
  grep -qxF "$package/com.unity3d.player.UnityPlayerActivity" "$work/$phase-launcher.txt" || fail LAUNCHER_MISSING 16
}

for phase in fresh reinstall; do
  args=()
  if [[ "$phase" == reinstall ]]; then
    # Keep both established applications installed while accepting an update to
    # the new independent package. Never uninstall or downgrade any package.
    if [[ "$coexist" == true ]]; then
      for legacy in original installfix; do
        if ! timeout 300 "$adb" -s "$device" install --no-streaming "$work/$legacy.apk" >"$work/$legacy-install.log" 2>&1; then
          fail LEGACY_INSTALL_FAILED 19
        fi
        tr -d '\r' <"$work/$legacy-install.log" | grep -qxF Success || fail LEGACY_INSTALL_FAILED 19
      done
    fi
    args=(-r)
  fi
  if ! timeout 300 "$adb" -s "$device" install --no-streaming "${args[@]}" "$apk" >"$work/$phase-install.log" 2>&1; then
    # PackageManager's fixed error token is sufficient for public diagnostics.
    python3 - "$work/$phase-install.log" <<'PY'
import pathlib, re, sys
text = pathlib.Path(sys.argv[1]).read_text(errors="replace")
codes = sorted(set(re.findall(r"\bINSTALL_(?:FAILED|PARSE_FAILED)_[A-Z0-9_]+\b", text)))
print("AARIS_APK_INSTALL_SMOKE_PACKAGE_MANAGER_FAILURE " + ",".join(codes or ["UNREPORTED"]))
PY
    fail "${phase^^}_FAILED" 15
  fi
  tr -d '\r' <"$work/$phase-install.log" | grep -qxF Success || fail INSTALL_SUCCESS_MISSING 15
  verify_installed "$phase"
  printf 'AARIS_APK_INSTALL_SMOKE_%s_PASSED\n' "${phase^^}"
done
if [[ "$coexist" == true ]]; then
  for legacy_package in com.aaris.game com.aaris.game.installfix; do
    "$adb" -s "$device" shell pm path "$legacy_package" | tr -d '\r' | grep -qE '^package:/data/app/.+/base\.apk$' || fail LEGACY_PACKAGE_MISSING 19
  done
  echo AARIS_APK_INSTALL_SMOKE_LEGACY_COEXISTENCE_PASSED
fi
# Reinstalling one file cannot exercise an upgrade. Only test the previous
# public release against the same test app and a strictly newer version.
# This emulator was created by this job and had no such app before the test.
previous_hash=
previous_code=20261116
if [[ "$coexist" == true &&
      "$certificate" == 1e61e3a9b68e3dd458c17e488ecea104986daf9cca5692140c9b4276f0c42c9b ]]; then
  [[ "$(cat "$work/version-code.txt")" -gt "$previous_code" ]] || fail VERSION_NOT_NEWER 20
  previous_hash=230f3c2bd745fd9abc1eb7fbdf44354114b80d03ea0c86b3363eda733c702c93
  fetch_legacy "$work/previous.apk" "$previous_hash" \
    https://github.com/sundamunda299-rok/Unity-Game-Aris/releases/download/apk-test-49229971675-1/AarisGame.apk
  timeout 60 "$adb" -s "$device" uninstall "$package" >"$work/remove-fixture.log" 2>&1 || fail EMULATOR_RESET_FAILED 20
  timeout 300 "$adb" -s "$device" install --no-streaming "$work/previous.apk" \
    >"$work/previous-install.log" 2>&1 || fail PREVIOUS_INSTALL_FAILED 20
  verify_installed previous "$previous_hash"
  # Exercise a streamed update too, in addition to the two file installs.
  timeout 300 "$adb" -s "$device" install --streaming -r "$apk" \
    >"$work/upgrade-install.log" 2>&1 || fail UPGRADE_FAILED 20
  verify_installed upgrade
  echo AARIS_APK_INSTALL_SMOKE_PREVIOUS_RELEASE_UPGRADE_PASSED
fi
echo AARIS_APK_INSTALL_SMOKE_INSTALLED_BYTES_VERIFIED
[[ "$(sha256sum -- "$apk" | cut -d' ' -f1)" == "$apk_sha256" ]] || fail CANDIDATE_CHANGED 17
python3 - "$work" "$package" "$certificate" "$apk_sha256" "$apk_bytes" "$coexist" "$previous_hash" "$previous_code" <<'PY'
import json, pathlib, sys
work = pathlib.Path(sys.argv[1])
report = {"schema": 1, "status": "passed", "api": 33, "primary_abi": "arm64-v8a",
          "package": sys.argv[2], "certificate_sha256": sys.argv[3],
          "apk_sha256": sys.argv[4], "apk_bytes": int(sys.argv[5]),
          "version_code": int((work / "version-code.txt").read_text()),
          "fresh_install": True, "same_apk_reinstall": True,
          "legacy_coexistence": ["com.aaris.game", "com.aaris.game.installfix"] if sys.argv[6] == "true" else [],
          "installed_bytes_match": True, "unity_launcher_resolved": True,
          "game_runtime_tested": False, "physical_device_tested": False}
if sys.argv[7]:
    report.update(upgrade_from_version_code=int(sys.argv[8]), upgrade_from_sha256=sys.argv[7],
                  previous_release_upgrade=True)
(work / "report.json").write_text(json.dumps(report, indent=2) + "\n")
print("AARIS_APK_INSTALL_SMOKE_REPORT " + json.dumps(report, sort_keys=True))
PY
echo AARIS_APK_INSTALL_SMOKE_PASSED
