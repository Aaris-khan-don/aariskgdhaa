#!/usr/bin/env bash
# Test install and update behavior with an Android PackageManager that supports ARM.
set -Eeuo pipefail
old_apk="$(realpath -- "${1:?prior APK required}")"
original_apk="$(realpath -- "${2:?reported APK required}")"
candidate_apk="$(realpath -- "${3:?repaired APK required}")"
api="${4:?Android API level required}"
flavor="${5:?Android image flavor required}"
[[ "$api" =~ ^[0-9]{2}$ && "$flavor" =~ ^google_apis(_playstore)?$ ]]
old_package=com.aaris.game
candidate_package=com.aaris.game.installfix
temp="$(mktemp -d "${RUNNER_TEMP:-/tmp}/aaris-install-smoke.XXXXXXXX")"
sdk="$temp/sdk"
sdk_image="system-images;android-$api;$flavor;x86_64"
export ANDROID_AVD_HOME="$temp/avd" ANDROID_HOME="$sdk" ANDROID_SDK_ROOT="$sdk"

if ! test -c /dev/kvm; then echo AARIS_INSTALL_SMOKE_KVM_MISSING; exit 21; fi
if ! test -r /dev/kvm || ! test -w /dev/kvm; then sudo chmod a+rw /dev/kvm; fi
if test -n "${JAVA_HOME_21_X64:-}"; then export JAVA_HOME="$JAVA_HOME_21_X64"; fi
export PATH="$JAVA_HOME/bin:$PATH"
mkdir -p "$sdk/cmdline-tools" "$ANDROID_AVD_HOME"
cli="$temp/command-line-tools.zip"
curl --fail --location --silent --show-error --retry 3 --max-time 180 \
  https://dl.google.com/android/repository/commandlinetools-linux-17093898_latest.zip --output "$cli"
printf '%s  %s\n' 004febf4fc1c08a429c3a8bb9811ce5b48c69652 "$cli" | sha1sum --check
unzip -q "$cli" -d "$sdk/cmdline-tools"
mv "$sdk/cmdline-tools/cmdline-tools" "$sdk/cmdline-tools/latest"
cli="$sdk/cmdline-tools/latest/bin"
{ yes || true; } | "$cli/sdkmanager" --sdk_root="$sdk" --licenses >"$temp/licenses.log"
"$cli/sdkmanager" --sdk_root="$sdk" 'platform-tools' 'emulator' "$sdk_image" \
  >"$temp/sdk.log" 2>&1 || { tail -n 24 "$temp/sdk.log"; exit 22; }
printf 'no\n' | "$cli/avdmanager" create avd --name aaris-apk-smoke --package "$sdk_image"

adb="$sdk/platform-tools/adb"
device=emulator-5554
"$sdk/emulator/emulator" -avd aaris-apk-smoke -port 5554 -no-window -no-audio -no-boot-anim \
  -no-snapshot -gpu swiftshader_indirect -accel on -memory 3072 -cores 2 -partition-size 5120 \
  >"$temp/emulator.log" 2>&1 &
emulator_pid=$!
trap 'kill "$emulator_pid" 2>/dev/null || true' EXIT
if ! timeout 480 bash -c '
  adb="$1"; device="$2"
  until test "$("$adb" -s "$device" shell getprop sys.boot_completed 2>/dev/null | tr -d "\r")" = 1; do
    sleep 5
  done
  "$adb" -s "$device" shell pm list packages android >/dev/null
' bash "$adb" "$device"; then
  tail -n 35 "$temp/emulator.log"
  echo AARIS_INSTALL_SMOKE_BOOT_FAILED
  exit 23
fi
test "$("$adb" -s "$device" shell getprop ro.build.version.sdk | tr -d '\r')" = "$api"
abis="$("$adb" -s "$device" shell getprop ro.product.cpu.abilist | tr -d '\r')"
printf 'Android API %s ABIs: %s\n' "$api" "$abis"
if [[ ",$abis," != *,arm64-v8a,* && ",$abis," != *,armeabi-v7a,* ]]; then
  echo AARIS_INSTALL_SMOKE_ARM_ABI_MISSING
  exit 24
fi
install_apk() {
  local apk="$1"
  shift
  if ! timeout 300 "$adb" -s "$device" install --no-streaming "$@" "$apk"; then
    "$adb" -s "$device" logcat -d -s PackageManager PackageInstaller NativeLibraryHelper installd | tail -n 90
    return 1
  fi
}
"$adb" -s "$device" logcat -c
install_apk "$candidate_apk"
"$adb" -s "$device" shell pm path "$candidate_package" | grep -F '/base.apk'
echo AARIS_REPAIRED_APK_FRESH_INSTALL_PASSED
"$adb" -s "$device" uninstall "$candidate_package"

install_apk "$old_apk"
if timeout 300 "$adb" -s "$device" install --no-streaming -r "$original_apk" 2>&1 |
    tee "$temp/original-update.log"; then
  echo AARIS_ORIGINAL_SIGNER_CONFLICT_NOT_REPRODUCED
  exit 25
fi
grep -qF INSTALL_FAILED_UPDATE_INCOMPATIBLE "$temp/original-update.log"
echo AARIS_ORIGINAL_SIGNER_CONFLICT_REPRODUCED

install_apk "$candidate_apk"
"$adb" -s "$device" shell pm path "$old_package" | grep -F '/base.apk'
"$adb" -s "$device" shell pm path "$candidate_package" | grep -F '/base.apk'
"$adb" -s "$device" shell cmd package resolve-activity --brief \
  -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -p "$candidate_package" |
  grep -F 'com.unity3d.player.UnityPlayerActivity'
echo AARIS_REPAIRED_APK_SIDE_BY_SIDE_INSTALL_PASSED
