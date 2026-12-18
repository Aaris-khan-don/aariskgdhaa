#!/usr/bin/env bash
# Install the exact release candidate on clean ARM-capable Android 13 and 15
# emulators. This verifies PackageManager acceptance, not game runtime or phones.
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
compat=false
if [[ "$package" == "com.aaris.game.test.k$certificate" ]]; then
  coexist=true
elif [[ "$package" == "com.aaris.fix.k${certificate:0:16}" ]]; then
  # The shorter ID is only a package name. Still check all 256 signer bits.
  coexist=true
  compat=true
elif [[ "$package" != com.aaris.game ]]; then
  fail PACKAGE_PROFILE_INVALID 2
fi
[[ "${GITHUB_ACTIONS:-}" == true && "${RUNNER_ENVIRONMENT:-}" == github-hosted &&
   "${RUNNER_OS:-}" == Linux && "${RUNNER_ARCH:-}" == X64 ]] || fail HOST_UNSUPPORTED 3
[[ -c /dev/kvm && -r /dev/kvm && -w /dev/kvm ]] || fail KVM_UNAVAILABLE 4

work="$(mktemp -d /tmp/aaris-apk-install.XXXXXXXX)"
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

# Keep SDK discovery, the emulator PID and teardown local to one run. Reuse
# the same read-only candidate and version identity on both Android versions.
root="$work"
run_device() (
api="$1"
work="$root/api$api"
mkdir "$work"
cp "$root/version-code.txt" "$work/"
if [[ "$api" == 35 ]]; then
  # Google APIs x86_64, Android 15 revision 9, with ARM64 native translation.
  image_url=https://dl.google.com/android/repository/sys-img/google_apis/x86_64-35_r09.zip
  image_sha256=c67b9ba0ff5bc0eb6d046871bfa228af14d4d47b02f0cdae94f048e511b7566e
  fingerprint=google/sdk_gphone64_x86_64/emu64xa:15/AE3A.240806.043/12960925:userdebug/dev-keys
elif [[ "$api" == 33 ]]; then
  # Some current API 33 images omit ARM translation. Pin the Google image proven
  # by run 48451858778; its source.properties says revision 9 although the archive
  # is named r10. The byte pin is independently published by Android's own build:
  # https://android.googlesource.com/platform/tools/base/+/7bf1856df50fac20b1ddb25868c2e712ee54f3a8/bazel/toplevel.WORKSPACE
  image_url=https://dl.google.com/android/repository/sys-img/google_apis/x86_64-33_r10.zip
  image_sha256=71cd5ab0990ae34a98f48d1b282414219ba22160e253f7bf8d91d84a08d4da57
  fingerprint=google/sdk_gphone_x86_64/emu64xa:13/TE1A.220922.025/9795748:userdebug/dev-keys
else
  fail DEVICE_API_MISMATCH 13
fi
if ! curl --fail --location --silent --show-error --proto '=https' --proto-redir '=https' \
    --retry 2 --connect-timeout 30 --max-time 420 "$image_url" -o "$work/image.zip"; then
  fail IMAGE_DOWNLOAD_FAILED 8
fi
printf '%s  %s\n' "$image_sha256" "$work/image.zip" | sha256sum --check --status || fail IMAGE_HASH_MISMATCH 9
sdk="$work/sdk"
mkdir -p "$sdk/system-images/android-$api/google_apis" "$work/avd"
unzip -q "$work/image.zip" -d "$sdk/system-images/android-$api/google_apis"
image="$sdk/system-images/android-$api/google_apis/x86_64"
[[ -f "$image/system.img" && -f "$image/source.properties" ]] || fail IMAGE_LAYOUT_INVALID 10
grep -qxF "AndroidVersion.ApiLevel=$api" "$image/source.properties" || fail IMAGE_API_INVALID 10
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
printf 'no\n' | "$manager/avdmanager" create avd --name "aaris-release-api$api" \
  --package "system-images;android-$api;google_apis;x86_64" >"$work/avd-create.log" 2>&1

# Never select a handset, existing AVD or arbitrary adb default device.
port=5580
if [[ "$api" == 35 ]]; then port=5582; fi
device="emulator-$port"
python3 - "$port" <<'PY'
import socket, sys
console = int(sys.argv[1])
sockets = []
try:
    for port in (console, console + 1):
        sock = socket.socket()
        sock.bind(("127.0.0.1", port))
        sockets.append(sock)
finally:
    for sock in sockets:
        sock.close()
PY
adb="$host_sdk/platform-tools/adb"
"$host_sdk/emulator/emulator" -avd "aaris-release-api$api" -port "$port" \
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
[[ "$("$adb" -s "$device" shell getprop ro.build.version.sdk | tr -d '\r')" == "$api" ]] || fail DEVICE_API_MISMATCH 13
abis="$("$adb" -s "$device" shell getprop ro.product.cpu.abilist | tr -d '\r')"
[[ ",$abis," == *,arm64-v8a,* ]] || fail ARM64_TRANSLATION_MISSING 13
[[ "$("$adb" -s "$device" shell getprop ro.dalvik.vm.native.bridge | tr -d '\r')" == libndk_translation.so ]] || fail NATIVE_BRIDGE_MISMATCH 13
[[ "$("$adb" -s "$device" shell getprop ro.build.fingerprint | tr -d '\r')" == \
   "$fingerprint" ]] || fail IMAGE_FINGERPRINT_MISMATCH 13
"$adb" -s "$device" shell pm list packages >"$work/initial-packages.txt"
if grep -qxF "package:$package" "$work/initial-packages.txt"; then fail PACKAGE_NOT_FRESH 14; fi
printf 'AARIS_APK_INSTALL_SMOKE_DEVICE api=%s abis=%s\n' "$api" "$abis"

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
if [[ "$coexist" == true && "$api" == 33 ]]; then
  fetch_legacy "$work/original.apk" 1fe0213f0e3b40522680dd87f97d8b4396e9ca96d5d69f04185a6683ab5cc1b6 \
    https://github.com/sundamunda299-rok/Unity-Game-Aris/releases/download/apk-test-48298823644-1/AarisGame.apk
  fetch_legacy "$work/installfix.apk" 3b2be7faef8dd8efc54eda8ed12be63f7ab39ebb1437761586ecb58fa714655e \
    https://github.com/sundamunda299-rok/Unity-Game-Aris/releases/download/apk-installfix-48333808042-1/AarisGame-InstallFix.apk
fi

verify_installed() {
  local checked_package="${3:-$package}"
  local phase="$1" expected_hash="${2:-$apk_sha256}" installed actual
  printf 'AARIS_APK_INSTALL_SMOKE_CHECK api=%s phase=%s\n' "$api" "$phase"
  "$adb" -s "$device" shell pm path "$checked_package" | tr -d '\r' >"$work/$phase-path.txt" ||
    fail PACKAGE_PATH_FAILED 16
  installed="$(python3 - "$work/$phase-path.txt" <<'PY'
import pathlib, re, sys
paths = pathlib.Path(sys.argv[1]).read_text().splitlines()
if len(paths) != 1 or not re.fullmatch(r"package:/data/app/[A-Za-z0-9_./=~-]+/base\.apk", paths[0]):
    raise SystemExit("AARIS_APK_INSTALL_SMOKE_INSTALLED_PACKAGE_INVALID")
print(paths[0].removeprefix("package:"))
PY
)"
  # Read the exact base APK in place. Avoid another full-size APK on the
  # runner while the Android 15 system image and both apps are installed.
  actual="$(timeout 180 "$adb" -s "$device" shell sha256sum "$installed" |
    tr -d '\r' | cut -d' ' -f1)" || fail INSTALLED_HASH_FAILED 16
  [[ "$actual" == "$expected_hash" ]] || fail INSTALLED_BYTES_MISMATCH 16
  "$adb" -s "$device" shell dumpsys package "$checked_package" >"$work/$phase-package.txt" ||
    fail PACKAGE_DUMP_FAILED 16
  grep -q 'primaryCpuAbi=arm64-v8a' "$work/$phase-package.txt" || fail INSTALLED_ABI_MISMATCH 16
  "$adb" -s "$device" shell cmd package resolve-activity --brief \
    -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -p "$checked_package" |
    tr -d '\r' >"$work/$phase-launcher.txt" || fail LAUNCHER_QUERY_FAILED 16
  grep -qxF "$checked_package/com.unity3d.player.UnityPlayerActivity" "$work/$phase-launcher.txt" || fail LAUNCHER_MISSING 16
}

# An isolated signing key on a replacement host owns a separate package.
# Test with the most recent public Aaris Test already installed on Android 15.
last_cert=1e61e3a9b68e3dd458c17e488ecea104986daf9cca5692140c9b4276f0c42c9b
last_package="com.aaris.game.test.k$last_cert"
last_hash=53d7396adbafc582e622bebd390d9a30611c4492f20dae059b9a0e5c8697b82e
last_url=https://github.com/sundamunda299-rok/Unity-Game-Aris/releases/download/apk-test-49243241751-1/AarisGame.apk
side_by_side=false
if [[ "$compat" == true ]]; then
  # Exercise the actual reported 0.3.6 app on both APIs, including Android 13.
  last_package=com.aaris.game.test.k33dfa0d465f9445d50c27ca7f4627eef3fc3115a025cf39fcdf6e9af086e7aca
  last_hash=00ae5fcd8dc61760630a6d9d6b1c5b6c313bd9cd348b0da4a2acf547f2a2582e
  last_url=https://github.com/sundamunda299-rok/Unity-Game-Aris/releases/download/apk-test-50259019964-2/AarisGame.apk
fi
if [[ ( "$api" == 35 || "$compat" == true ) && "$coexist" == true && "$package" != "$last_package" ]]; then
  fetch_legacy "$work/last.apk" "$last_hash" "$last_url"
  timeout 300 "$adb" -s "$device" install --no-streaming "$work/last.apk" \
    >"$work/last-install.log" 2>&1 || fail PREVIOUS_INSTALL_FAILED 20
  tr -d '\r' <"$work/last-install.log" | grep -qxF Success || fail PREVIOUS_INSTALL_FAILED 20
  verify_installed last "$last_hash" "$last_package"
  rm -- "$work/last.apk"
  side_by_side=true
fi

for phase in fresh reinstall; do
  args=()
  if [[ "$phase" == reinstall ]]; then
    # Keep both established applications installed while accepting an update to
    # the new independent package. Never uninstall or downgrade any package.
    if [[ "$coexist" == true && "$api" == 33 ]]; then
      for legacy in original installfix; do
        if ! timeout 300 "$adb" -s "$device" install --no-streaming "$work/$legacy.apk" >"$work/$legacy-install.log" 2>&1; then
          fail LEGACY_INSTALL_FAILED 19
        fi
        tr -d '\r' <"$work/$legacy-install.log" | grep -qxF Success || fail LEGACY_INSTALL_FAILED 19
      done
    fi
    args=(-r)
  fi
  transfer=--no-streaming
  if [[ "$phase" == reinstall && "$compat" == true ]]; then transfer=--streaming; fi
  if ! timeout 300 "$adb" -s "$device" install "$transfer" "${args[@]}" "$apk" >"$work/$phase-install.log" 2>&1; then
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
if [[ "$side_by_side" == true ]]; then
  verify_installed retained "$last_hash" "$last_package"
  if [[ "$api" == 35 ]]; then
    echo AARIS_APK_ANDROID_15_PREVIOUS_APP_RETAINED
  else
    echo AARIS_APK_ANDROID_13_PREVIOUS_APP_RETAINED
  fi
fi
if [[ "$coexist" == true && "$api" == 33 ]]; then
  for legacy_package in com.aaris.game com.aaris.game.installfix; do
    "$adb" -s "$device" shell pm path "$legacy_package" | tr -d '\r' | grep -qE '^package:/data/app/.+/base\.apk$' || fail LEGACY_PACKAGE_MISSING 19
  done
  rm -- "$work/original.apk" "$work/installfix.apk"
  echo AARIS_APK_INSTALL_SMOKE_LEGACY_COEXISTENCE_PASSED
fi
# Reinstalling one file cannot exercise an upgrade. Only test the previous
# public release against the same test app and a strictly newer version.
# This emulator was created by this job and had no such app before the test.
previous_hash=
previous_code=20261116
if [[ "$coexist" == true && "$compat" == false &&
      "$certificate" == "$last_cert" ]]; then
  if [[ "$api" == 35 ]]; then
    previous_code=20261214
    previous_hash="$last_hash"
    previous_url="$last_url"
  else
    previous_hash=230f3c2bd745fd9abc1eb7fbdf44354114b80d03ea0c86b3363eda733c702c93
    previous_url=https://github.com/sundamunda299-rok/Unity-Game-Aris/releases/download/apk-test-49229971675-1/AarisGame.apk
  fi
  [[ "$(cat "$work/version-code.txt")" -gt "$previous_code" ]] || fail VERSION_NOT_NEWER 20
  fetch_legacy "$work/previous.apk" "$previous_hash" "$previous_url"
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
python3 - "$work" "$package" "$certificate" "$apk_sha256" "$apk_bytes" "$coexist" "$previous_hash" "$previous_code" "$api" "$side_by_side" "$last_hash" <<'PY'
import json, pathlib, sys
work = pathlib.Path(sys.argv[1])
report = {"schema": 1, "status": "passed", "api": int(sys.argv[9]), "primary_abi": "arm64-v8a",
          "package": sys.argv[2], "certificate_sha256": sys.argv[3],
          "apk_sha256": sys.argv[4], "apk_bytes": int(sys.argv[5]),
          "version_code": int((work / "version-code.txt").read_text()),
          "fresh_install": True, "same_apk_reinstall": True,
          "legacy_coexistence": ["com.aaris.game", "com.aaris.game.installfix"] if sys.argv[6] == "true" and sys.argv[9] == "33" else [],
          "installed_bytes_match": True, "unity_launcher_resolved": True,
          "game_runtime_tested": False, "physical_device_tested": False}
if sys.argv[10] == "true":
    report.update(previous_release_coexistence=True, previous_release_sha256=sys.argv[11])
if sys.argv[7]:
    report.update(upgrade_from_version_code=int(sys.argv[8]), upgrade_from_sha256=sys.argv[7],
                  previous_release_upgrade=True)
(work / "report.json").write_text(json.dumps(report, indent=2) + "\n")
PY
printf 'AARIS_APK_INSTALL_SMOKE_API_%s_PASSED\n' "$api"
)

run_device 33
# Reclaim only this job's generated emulator data before extracting the
# second image. Keep logs and reports for failure diagnosis.
python3 - "$root/api33" <<'PY'
import pathlib, shutil, sys
for folder in ('avd', 'sdk'):
    shutil.rmtree(pathlib.Path(sys.argv[1]) / folder)
PY
run_device 35
python3 - "$root" <<'PY'
import json, pathlib, sys
root = pathlib.Path(sys.argv[1])
reports = []
for api in (33, 35):
    result = json.loads((root / f"api{api}" / "report.json").read_text())
    if result["api"] != api or result["status"] != "passed" or not all(
        result[k] is True for k in ("fresh_install", "same_apk_reinstall",
                                    "installed_bytes_match", "unity_launcher_resolved")):
        raise SystemExit("AARIS_APK_INSTALL_SMOKE_INCOMPLETE")
    reports.append(result)
report, android15 = reports
for key in ("apk_sha256", "apk_bytes", "package", "version_code", "certificate_sha256", "primary_abi"):
    if report[key] != android15[key]:
        raise SystemExit("AARIS_APK_INSTALL_SMOKE_DEVICE_ARTIFACT_MISMATCH")
report["android_15"] = android15
print("AARIS_APK_INSTALL_SMOKE_REPORT " + json.dumps(report, sort_keys=True))
PY
echo AARIS_APK_INSTALL_SMOKE_PASSED
