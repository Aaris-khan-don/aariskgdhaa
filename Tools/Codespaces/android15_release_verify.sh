#!/usr/bin/env bash
# Inspect a fixed public release on a disposable hosted Android 15 emulator.
# This never builds, signs, publishes, or connects to a Codespace or handset.
set -Eeuo pipefail
umask 077

[[ "$GITHUB_ACTIONS" == true && "$RUNNER_ENVIRONMENT" == github-hosted &&
   "$RUNNER_OS" == Linux && "$RUNNER_ARCH" == X64 &&
   "$GITHUB_REPOSITORY" == sundamunda299-rok/Unity-Game-Aris &&
   "$GITHUB_REPOSITORY_ID" == 1476186335 && "$GITHUB_ACTOR_ID" == 362433507 ]] || {
  echo AARIS_API35_HOST_OR_OWNER_MISMATCH
  exit 2
}

release_url=https://github.com/sundamunda299-rok/Unity-Game-Aris/releases/download/apk-test-49243241751-1/AarisGame.apk
source_sha=06d05d0b7cadc530e5eda98aa089bbcece3a9c19
expected_hash=53d7396adbafc582e622bebd390d9a30611c4492f20dae059b9a0e5c8697b82e
expected_bytes=550793415
certificate=1e61e3a9b68e3dd458c17e488ecea104986daf9cca5692140c9b4276f0c42c9b
package=com.aaris.game.test.k1e61e3a9b68e3dd458c17e488ecea104986daf9cca5692140c9b4276f0c42c9b
component="$package/com.unity3d.player.UnityPlayerActivity"
device=emulator-5580
phase=prepare
emulator_pid=
evidence="$GITHUB_WORKSPACE/api35-evidence"
# Refuse an existing output path instead of overwriting unrelated files.
mkdir -- "$evidence"
work="$(mktemp -d "$RUNNER_TEMP/aaris-api35.XXXXXXXX")"
apk="$work/release.apk"
record() {
  printf '%s=%s\n' "$1" "$2" >>"$evidence/status.log"
  printf 'AARIS_API35_%s=%s\n' "$1" "$2"
}
fail() { record failure "$1"; exit 1; }
finish() {
  rc=$?
  trap - EXIT
  set +e
  record final_phase "$phase"
  record exit_code "$rc"
  if [[ -n "$emulator_pid" ]]; then
    kill -TERM "$emulator_pid" 2>/dev/null
    for ((stopping=0; stopping<25; stopping++)); do
      kill -0 "$emulator_pid" 2>/dev/null || break
      sleep 0.2
    done
    kill -KILL "$emulator_pid" 2>/dev/null
    wait "$emulator_pid" 2>/dev/null
  fi
  python3 - "$evidence" "$rc" <<'PY'
import json, pathlib, sys
root = pathlib.Path(sys.argv[1])
facts = {}
for line in (root / "status.log").read_text().splitlines():
    key, value = line.split("=", 1)
    if value in ("true", "false"):
        value = value == "true"
    elif value.isdigit():
        value = int(value)
    facts[key] = value
report = {
    "schema": 1,
    "status": "passed_install_and_launch_observation" if int(sys.argv[2]) == 0 else "failed",
    "facts": facts,
    "rendering_visually_verified": False,
    "physical_device_tested": False,
    "gameplay_or_fps_tested": False,
    "screenshot_review_required": True,
    "evidence_scope": "Published APK installation and 90-second activity/process observation on an API35 emulator.",
}
(root / "report.json").write_text(json.dumps(report, indent=2, sort_keys=True) + "\n")
PY
  report_rc=$?
  if [[ "$rc" -eq 0 && "$report_rc" -ne 0 ]]; then rc=1; fi
  exit "$rc"
}
trap finish EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

record apk_source_sha "$source_sha"
record diagnostic_source_sha "$GITHUB_SHA"
record public_download_url "$release_url"
record expected_apk_sha256 "$expected_hash"
record expected_apk_bytes "$expected_bytes"
record emulator_memory_mb 4096
record requested_api 35
record observation_seconds 90

phase=download
# -q disables curl configuration; no authentication, cookies, or GitHub token.
timeout 330 curl -q --fail --location --silent --show-error \
  --proto '=https' --proto-redir '=https' --connect-timeout 30 --max-time 300 \
  --output "$apk" --write-out '%{http_code}\n' "$release_url" >"$work/http-status" \
  2>"$work/download-private.log" || fail ANONYMOUS_DOWNLOAD_FAILED
[[ "$(cat "$work/http-status")" == 200 ]] || fail DOWNLOAD_STATUS_UNEXPECTED
[[ "$(stat -c %s "$apk")" == "$expected_bytes" ]] || fail APK_SIZE_MISMATCH
actual_hash="$(sha256sum "$apk" | cut -d' ' -f1)"
[[ "$actual_hash" == "$expected_hash" ]] || fail APK_SHA256_MISMATCH
record anonymous_download_http 200
record actual_apk_bytes "$expected_bytes"
record actual_apk_sha256 "$actual_hash"

phase=android_tools
[[ -c /dev/kvm ]] || fail KVM_UNAVAILABLE
if [[ ! -r /dev/kvm || ! -w /dev/kvm ]]; then sudo chmod a+rw /dev/kvm; fi
[[ -r /dev/kvm && -w /dev/kvm ]] || fail KVM_UNUSABLE
sdk="$ANDROID_HOME"
manager="$sdk/cmdline-tools/latest/bin"
[[ -x "$manager/sdkmanager" && -x "$manager/avdmanager" ]] || fail SDK_MANAGER_MISSING
java21="$(printenv JAVA_HOME_21_X64 || true)"
if [[ -n "$java21" ]]; then export JAVA_HOME="$java21"; fi
export PATH="$JAVA_HOME/bin:$PATH"
timeout 480 "$manager/sdkmanager" --sdk_root="$sdk" --install \
  'platform-tools' 'emulator' 'build-tools;35.0.0' \
  'system-images;android-35;google_apis;x86_64' \
  >"$work/sdk-private.log" 2>&1 || fail OFFICIAL_SDK_INSTALL_FAILED
adb="$sdk/platform-tools/adb"
build_tools="$sdk/build-tools/35.0.0"
image="$sdk/system-images/android-35/google_apis/x86_64"
[[ -x "$adb" && -x "$sdk/emulator/emulator" && -f "$image/system.img" ]] || fail SDK_COMPONENT_MISSING
record image_package 'system-images;android-35;google_apis;x86_64'
image_revision="$(sed -n 's/^Pkg.Revision=//p' "$image/source.properties" | tr -d ' \r')"
[[ "$image_revision" =~ ^[0-9.]+$ ]] || fail IMAGE_REVISION_UNREADABLE
record image_revision "$image_revision"

phase=package_metadata
timeout 120 "$build_tools/apksigner" verify --verbose --print-certs \
  --min-sdk-version 35 --max-sdk-version 35 "$apk" >"$work/signature-private.log" 2>&1 \
  || fail API35_SIGNATURE_REJECTED
timeout 120 "$build_tools/zipalign" -c -P 16 4 "$apk" >"$work/alignment-private.log" 2>&1 \
  || fail APK_ALIGNMENT_REJECTED
timeout 60 "$build_tools/aapt2" dump badging "$apk" >"$work/badging-private.log" 2>&1 \
  || fail APK_MANIFEST_UNREADABLE
python3 - "$work" "$evidence" "$package" "$certificate" <<'PY'
import json, pathlib, re, struct, sys, zipfile
work, out = map(pathlib.Path, sys.argv[1:3])
signers = set(re.findall(r"^(?:Signer #\d+|V[\d.]+ Signer):? certificate SHA-256 digest:\s*([a-fA-F0-9]{64})\s*$",
                         (work / "signature-private.log").read_text(), re.M))
assert {s.lower() for s in signers} == {sys.argv[4]}, "Signing certificate mismatch"
badging = (work / "badging-private.log").read_text()
identity = re.search(r"^package: name='([^']+)' versionCode='([0-9]+)' versionName='([^']*)'", badging, re.M)
assert identity and identity.groups() == (sys.argv[3], "20261214", "0.3.4"), "Package or version mismatch"
assert re.search(r"^minSdkVersion:'26'$", badging, re.M), "Unexpected minimum API"
assert re.search(r"^targetSdkVersion:'33'$", badging, re.M), "Unexpected target API"
with zipfile.ZipFile(work / "release.apk") as archive, (work / "release.apk").open("rb") as stream:
    entry = archive.getinfo("resources.arsc")
    assert entry.compress_type == zipfile.ZIP_STORED, "Compressed resources.arsc"
    stream.seek(entry.header_offset)
    header = stream.read(30)
    assert header[:4] == b"PK\x03\x04", "Bad resources local header"
    name_length, extra_length = struct.unpack_from("<HH", header, 26)
    offset = entry.header_offset + 30 + name_length + extra_length
    assert offset % 4 == 0, "Misaligned resources.arsc"
(out / "identity.json").write_text(json.dumps({
    "package": sys.argv[3], "version_name": "0.3.4", "version_code": 20261214,
    "certificate_sha256": sys.argv[4], "signature_verifies_for_api35": True,
    "zipalign_16kb": True, "resources_arsc_stored": True,
    "resources_arsc_offset_mod4": offset % 4, "min_sdk": 26, "target_sdk": 33
}, indent=2, sort_keys=True) + "\n")
PY
record signature_and_metadata_verified true

phase=emulator
# All emulator state belongs to this newly created disposable test directory.
export ANDROID_AVD_HOME="$work/avd"
export ANDROID_USER_HOME="$work/android-user"
export ANDROID_EMULATOR_HOME="$work/emulator-home"
mkdir -p "$ANDROID_AVD_HOME" "$ANDROID_USER_HOME" "$ANDROID_EMULATOR_HOME"
printf 'no\n' | "$manager/avdmanager" create avd --name aaris-api35-release \
  --package 'system-images;android-35;google_apis;x86_64' >"$work/avd-private.log" 2>&1 \
  || fail AVD_CREATE_FAILED
python3 - "$ANDROID_AVD_HOME/aaris-api35-release.avd/config.ini" <<'PY'
from pathlib import Path
import socket, sys
path = Path(sys.argv[1])
config = {}
for line in path.read_text().splitlines():
    if "=" in line:
        key, value = line.split("=", 1)
        config[key] = value
config.update({"hw.lcd.width": "1280", "hw.lcd.height": "720",
               "hw.lcd.density": "240", "hw.keyboard": "yes"})
path.write_text("\n".join(key + "=" + value for key, value in config.items()) + "\n")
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
"$sdk/emulator/emulator" -avd aaris-api35-release -port 5580 \
  -no-window -no-audio -no-boot-anim -no-snapshot -gpu swiftshader \
  -accel on -memory 4096 -cores 2 -partition-size 8192 \
  >"$work/emulator-private.log" 2>&1 &
emulator_pid=$!
boot_deadline=$((SECONDS + 360))
booted=false
while ((SECONDS < boot_deadline)); do
  kill -0 "$emulator_pid" 2>/dev/null || fail EMULATOR_EXITED
  if [[ "$(timeout 5 "$adb" -s "$device" shell getprop sys.boot_completed 2>/dev/null | tr -d '\r')" == 1 ]]; then
    booted=true
    break
  fi
  sleep 3
done
[[ "$booted" == true ]] || fail EMULATOR_BOOT_TIMEOUT
api="$(timeout 10 "$adb" -s "$device" shell getprop ro.build.version.sdk | tr -d '\r')"
abis="$(timeout 10 "$adb" -s "$device" shell getprop ro.product.cpu.abilist | tr -d '\r')"
page_size="$(timeout 10 "$adb" -s "$device" shell getconf PAGE_SIZE | tr -d '\r')"
[[ "$api" == 35 ]] || fail DEVICE_API_MISMATCH
[[ "$abis" =~ ^[a-zA-Z0-9_,.-]+$ && ",$abis," == *,arm64-v8a,* ]] || fail ARM64_TRANSLATION_MISSING
[[ "$page_size" == 4096 || "$page_size" == 16384 ]] || fail PAGE_SIZE_UNEXPECTED
record actual_api "$api"
record abis "$abis"
record page_size_bytes "$page_size"
timeout 15 "$adb" -s "$device" shell pm list packages >"$work/initial-packages-private.txt"
if grep -qxF "package:$package" "$work/initial-packages-private.txt"; then fail PACKAGE_NOT_FRESH; fi

install_candidate() {
  local label="$1"
  shift
  if ! timeout 300 "$adb" -s "$device" install --no-incremental --no-streaming "$@" "$apk" \
      >"$work/install-private.log" 2>&1; then
    codes="$(python3 - "$work/install-private.log" <<'PY'
from pathlib import Path
import re, sys
text = Path(sys.argv[1]).read_text(errors="replace")
codes = sorted(set(re.findall(r"\bINSTALL_(?:FAILED|PARSE_FAILED)_[A-Z0-9_]+\b", text)))
print(",".join(codes or ["UNREPORTED"]))
PY
)"
    record package_manager_failure "$codes"
    fail INSTALL_REJECTED
  fi
  tr -d '\r' <"$work/install-private.log" | grep -qxF Success || fail INSTALL_SUCCESS_MISSING
  record "$label" true
  timeout 15 "$adb" -s "$device" shell pm path "$package" | tr -d '\r' >"$work/installed-path-private.txt"
  installed="$(python3 - "$work/installed-path-private.txt" <<'PY'
from pathlib import Path
import re, sys
lines = Path(sys.argv[1]).read_text().splitlines()
assert len(lines) == 1 and re.fullmatch(r"package:/data/app/[^\s]+/base\.apk", lines[0])
print(lines[0].removeprefix("package:"))
PY
)"
  timeout 120 "$adb" -s "$device" pull "$installed" "$work/installed.apk" >"$work/pull-private.log" 2>&1
  installed_hash="$(sha256sum "$work/installed.apk" | cut -d' ' -f1)"
  [[ "$installed_hash" == "$expected_hash" ]] || fail INSTALLED_BYTES_MISMATCH
  record "$label-installed_sha256" "$installed_hash"
  rm -- "$work/installed.apk"
}

phase=fresh_install
install_candidate fresh_install
phase=reinstall
install_candidate same_apk_reinstall -r
timeout 15 "$adb" -s "$device" shell cmd package resolve-activity --brief \
  -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -p "$package" \
  | tr -d '\r' >"$work/launcher-private.txt"
grep -qxF "$component" "$work/launcher-private.txt" || fail UNITY_LAUNCHER_MISSING
record unity_launcher_resolved true

phase=launch
timeout 10 "$adb" -s "$device" shell input keyevent 82 >/dev/null 2>&1 || true
timeout 15 "$adb" -s "$device" logcat -c
timeout 90 "$adb" -s "$device" shell am start -W -n "$component" \
  >"$work/launch-private.log" 2>&1 || fail ACTIVITY_START_FAILED
tr -d '\r' <"$work/launch-private.log" | grep -qxF 'Status: ok' || fail ACTIVITY_NOT_STARTED
python3 - "$work/launch-private.log" "$evidence/launch-status.log" "$component" <<'PY'
from pathlib import Path
import re, sys
lines = Path(sys.argv[1]).read_text().splitlines()
safe = [line for line in lines if line in ("Status: ok", "Complete", "Activity: " + sys.argv[3])
        or re.fullmatch(r"(?:ThisTime|TotalTime|WaitTime): \d+", line)]
Path(sys.argv[2]).write_text("\n".join(safe) + "\n")
PY
record activity_start_acknowledged true
initial_pid="$(timeout 10 "$adb" -s "$device" shell pidof "$package" | tr -d '\r' || true)"
[[ "$initial_pid" =~ ^[0-9]+$ ]] || fail APP_PID_MISSING_AFTER_LAUNCH
record launch_pid "$initial_pid"

capture() {
  local name="$1"
  timeout 20 "$adb" -s "$device" exec-out screencap -p >"$evidence/$name"
  python3 - "$evidence/$name" <<'PY'
from pathlib import Path
import struct, sys
data = Path(sys.argv[1]).read_bytes()
assert data[:8] == b"\x89PNG\r\n\x1a\n" and len(data) > 100
width, height = struct.unpack(">II", data[16:24])
assert 0 < width <= 4096 and 0 < height <= 4096
PY
}
phase=launch_observation
observation_started=$SECONDS
for ((sample=0; sample<=18; sample++)); do
  target=$((observation_started + sample * 5))
  while ((SECONDS < target)); do sleep 1; done
  current_pid="$(timeout 10 "$adb" -s "$device" shell pidof "$package" 2>/dev/null | tr -d '\r' || true)"
  if [[ "$current_pid" == "$initial_pid" ]]; then alive=true; else alive=false; fi
  printf '{"elapsed_seconds":%s,"same_process_alive":%s}\n' \
    "$((SECONDS - observation_started))" "$alive" >>"$evidence/runtime-samples.jsonl"
  if [[ "$alive" == false ]]; then record process_loss_observed true; fi
  if [[ "$sample" == 6 ]]; then capture launch-30s.png; fi
done
capture launch-90s.png
timeout 15 "$adb" -s "$device" logcat --pid="$initial_pid" -d -v brief >"$work/app-private.log"
timeout 15 "$adb" -s "$device" logcat -b crash -d -v brief >"$work/crash-private.log"
timeout 15 "$adb" -s "$device" shell dumpsys activity activities >"$work/activities-private.log"
python3 - "$work" "$evidence" "$package" "$initial_pid" <<'PY'
import json, pathlib, re, sys
work, out = map(pathlib.Path, sys.argv[1:3])
package, pid = sys.argv[3:5]
samples = [json.loads(line) for line in (out / "runtime-samples.jsonl").read_text().splitlines()]
app = (work / "app-private.log").read_text(errors="replace")
crash = (work / "crash-private.log").read_text(errors="replace")
activities = (work / "activities-private.log").read_text(errors="replace")
app_crash = (bool(re.search(r"Process:\s*" + re.escape(package) + r"(?:,|\s)", crash)) or
             (">>> " + package + " <<<") in crash or
             bool(re.search(r"\bpid:\s*" + re.escape(pid) + r"\b", crash)) or
             "FATAL EXCEPTION" in app or "Fatal signal " in app)
foreground = any(package + "/" in line and ("mResumedActivity" in line or "topResumedActivity" in line)
                 for line in activities.splitlines())
continuous = (len(samples) == 19 and samples[-1]["elapsed_seconds"] >= 90
              and all(sample["same_process_alive"] for sample in samples))
runtime = {
    "api": 35, "package": package, "launch_pid": int(pid),
    "observed_seconds": samples[-1]["elapsed_seconds"] if samples else 0,
    "samples": len(samples), "same_process_alive_throughout": continuous,
    "package_foreground_at_end": foreground, "app_crash_marker_seen": app_crash,
    "unity_log_records": len(re.findall(r"(?m)^[VDIWEF]/Unity\s*\(", app)),
    "unity_engine_initialization_marker_seen": "Initialize engine version" in app,
    "visual_rendering_verified": False,
    "note": "Process/activity/log observation only. Inspect the genuine screenshots before claiming the game rendered."
}
(out / "runtime.json").write_text(json.dumps(runtime, indent=2, sort_keys=True) + "\n")
assert continuous, "Application stopped or restarted during observation"
assert not app_crash, "Application crash marker observed"
assert foreground, "Application was not the resumed activity"
PY
record launch_observation_passed true
record screenshots_captured true
record rendering_visually_verified false
phase=complete
echo AARIS_API35_INSTALL_AND_LAUNCH_OBSERVATION_PASSED

