#!/usr/bin/env bash
# Build the current canonical Android APK on the selected Codespace.
set -Eeuo pipefail
umask 077
MODE="${1:-preflight}"
case "$MODE" in preflight|setup|build) ;; *) echo APK_UNSUPPORTED_MODE; exit 2 ;; esac
SIGNING_MODE="${AARIS_APK_SIGNING_MODE:-existing}"
case "$SIGNING_MODE" in existing|isolated-test) ;; *) echo APK_SIGNING_MODE_INVALID; exit 28 ;; esac
EXPECTED_SIGNER="${AARIS_APK_EXPECTED_SIGNER_SHA256:-}"
if test -n "$EXPECTED_SIGNER" && ! [[ "$EXPECTED_SIGNER" =~ ^[a-f0-9]{64}$ ]]; then
  echo APK_SIGNING_EXPECTED_CERT_INVALID; exit 28
fi
SOURCE=/workspaces/Unity-Game-Aris
CANONICAL=https://github.com/sundamunda299-rok/Unity-Game-Aris.git
ROOT=/tmp/aaris-codespaces/android-apk
VERSION=6000.3.26f1
BASE="$ROOT"
if test -n "${AARIS_APK_RUN:-}"; then
  [[ "$AARIS_APK_RUN" =~ ^[0-9]+-[0-9]+$ ]] || exit 2
  BASE="$ROOT/run-$AARIS_APK_RUN"
fi
export AARIS_APK_BASE="$BASE"
# A default ACL can override umask for mkdir and shell redirections. Establish
# owner-only task directories before any private log is opened. Keep /tmp,
# inherited default ACLs and existing file contents/modes unchanged.
python3 - "$BASE" <<'PYPRIVATE'
import os,re,stat,sys
descriptors=[]
try:
    target=sys.argv[1]
    if not re.fullmatch(r'/tmp/aaris-codespaces/android-apk(?:/run-[0-9]+-[0-9]+)?',target):
        raise ValueError('invalid task path')
    flags=os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW
    parent=os.open('/tmp',flags)
    descriptors.append(parent)
    anchor=os.fstat(parent)
    if anchor.st_uid != 0 or not anchor.st_mode & stat.S_ISVTX:
        raise ValueError('untrusted temporary directory')
    for name in target.removeprefix('/tmp/').split('/'):
        try:
            os.mkdir(name,mode=0o700,dir_fd=parent)
        except FileExistsError:
            pass
        child=os.open(name,flags,dir_fd=parent)
        descriptors.append(child)
        before=os.fstat(child)
        entry=os.stat(name,dir_fd=parent,follow_symlinks=False)
        if (before.st_uid != os.geteuid() or
            (before.st_dev,before.st_ino) != (entry.st_dev,entry.st_ino)):
            raise ValueError('task directory ownership changed')
        os.fchmod(child,0o700)
        after=os.fstat(child)
        entry=os.stat(name,dir_fd=parent,follow_symlinks=False)
        if (stat.S_IMODE(after.st_mode) != 0o700 or
            (after.st_dev,after.st_ino) != (entry.st_dev,entry.st_ino)):
            raise ValueError('task directory not private')
        parent=child
except (OSError,ValueError):
    print('APK_PRIVATE_BUILD_DIRECTORY_UNSAFE',file=sys.stderr)
    raise SystemExit(16)
finally:
    for descriptor in reversed(descriptors):
        os.close(descriptor)
print('APK_PRIVATE_BUILD_DIRECTORY_READY')
PYPRIVATE
owner_dir="$(getent passwd "$(id -u)" | cut -d: -f6)"
git_dir="$(git -C "$SOURCE" rev-parse --absolute-git-dir 2>"$BASE/private-git.log")" || {
  echo APK_SOURCE_WORKSPACE_NOT_FOUND; exit 10;
}
CLI="$owner_dir/.local/share/aaris-unity-cli/bin/unity"
if ! test -x "$CLI"; then CLI="$(command -v unity || true)"; fi
export UNITY_CLI_HOME="$owner_dir/.local/share/aaris-unity-cli"
test -n "$CLI" && timeout 30 "$CLI" license status --format json --non-interactive \
  >"$BASE/private-license.log" 2>&1 || { echo APK_LICENSE_NOT_VERIFIED; exit 11; }
echo APK_LICENSE_ACTIVE

# A plain Linux Codespace can have Unity installed without a usable headless
# display. Report exactly what is missing and install only in setup mode.
check_host_tools() {
  local allow_install="$1" tool pkg
  local -a missing=() packages=()
  local -A selected=()
  for tool in xvfb-run Xvfb xauth glxinfo git-lfs unzip python3; do
    if command -v "$tool" >/dev/null; then continue; fi
    missing+=("$tool")
    case "$tool" in
      xvfb-run|Xvfb) pkg=xvfb ;;
      glxinfo) pkg=mesa-utils ;;
      *) pkg="$tool" ;;
    esac
    if [[ ! -v "selected[$pkg]" ]]; then
      packages+=("$pkg")
      selected[$pkg]=1
    fi
  done
  if ((${#missing[@]})); then
    printf 'APK_MISSING_HOST_TOOL=%s\n' "${missing[@]}"
    [[ "$allow_install" == setup ]] || { echo APK_CODESPACE_BUILD_UTILITY_MISSING; return 15; }
    local -a elevate=()
    if ((EUID != 0)); then elevate=(sudo -n); fi
    # Include the software GL driver on minimal images which lack a desktop.
    packages+=(libgl1-mesa-dri libgl1)
    if ! timeout 240 "${elevate[@]}" /usr/bin/apt-get -o Acquire::Retries=2 update -qq \
        >"$BASE/private-apt-update.log" 2>&1; then
      echo APK_HOST_PACKAGE_INDEX_FAILED; return 15
    fi
    if ! timeout 480 "${elevate[@]}" env DEBIAN_FRONTEND=noninteractive \
        /usr/bin/apt-get -o DPkg::Lock::Timeout=120 -o Acquire::Retries=2 \
        install -y --no-remove --no-install-recommends "${packages[@]}" \
        >"$BASE/private-apt-install.log" 2>&1; then
      echo APK_HOST_PACKAGE_INSTALL_FAILED; return 15
    fi
    hash -r
    check_host_tools verify
    return
  fi
  echo APK_HOST_TOOLS_PRESENT
}

check_display() {
  if ! timeout 40 env LIBGL_ALWAYS_SOFTWARE=1 xvfb-run -a \
      -s "-screen 0 1280x720x24 -nolisten tcp" glxinfo -B \
      >"$BASE/private-glx.log" 2>&1 ||
      ! grep -q 'OpenGL renderer string:' "$BASE/private-glx.log"; then
    echo APK_HEADLESS_OPENGL_FAILED; return 15
  fi
  echo APK_HEADLESS_OPENGL_VERIFIED
}

# Harden only the owner-controlled Git directory in a non-shared checkout.
# Never change keys, hooks, ACLs on unrelated paths, or a shared repository.
prepare_signing_parent() {
  [[ "$git_dir" == "$SOURCE/.git" && -O "$git_dir" && -d "$git_dir" && ! -L "$git_dir" ]] ||
    { echo APK_SIGNING_DIRECTORY_UNEXPECTED; return 28; }
  local shared
  shared="$(git -C "$SOURCE" config --get core.sharedRepository || test "$?" = 1)"
  case "$shared" in ""|false|0|umask) ;; *) echo APK_SIGNING_SHARED_REPOSITORY; return 28 ;; esac
  python3 - "$git_dir" <<'PYSIGNDIR'
import os, stat, sys
path = sys.argv[1]
if os.path.realpath(path) != path:
    raise SystemExit("APK_SIGNING_GIT_DIRECTORY_REDIRECTED")
fd = os.open(path, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
try:
    old = os.fstat(fd)
    if old.st_uid != os.geteuid():
        raise SystemExit("APK_SIGNING_GIT_OWNER_MISMATCH")
    mode = stat.S_IMODE(old.st_mode)
    if mode & 0o022:
        os.fchmod(fd, mode & ~0o022)
        print("APK_SIGNING_PARENT_WRITE_ACCESS_RESTRICTED")
    if os.fstat(fd).st_mode & 0o022 or not os.path.samestat(old, os.lstat(path)):
        raise SystemExit("APK_SIGNING_GIT_DIRECTORY_UNSAFE")
finally:
    os.close(fd)
PYSIGNDIR
}

find_android_editor() {
  local candidate android
  for candidate in "$ROOT/managed-editors/$VERSION/Editor/Unity" \
    "$git_dir/aaris-runtime/editors/$VERSION/Editor/Unity" \
    "$owner_dir/Unity/Hub/Editor/$VERSION/Editor/Unity" \
    "$owner_dir/.local/share/aaris-unity-editors/$VERSION/Editor/Unity" \
    "/workspaces/.aaris-unity-editors/$VERSION/Editor/Unity" \
    "/tmp/aaris-unity-runtime/editors/$VERSION/Editor/Unity"; do
    android="${candidate%/Unity}/Data/PlaybackEngines/AndroidPlayer"
    if test -x "$candidate" && test -d "$android/Variations" &&
       test -x "$android/OpenJDK/bin/javac" && test -x "$android/SDK/platform-tools/adb" &&
       test -x "$android/SDK/build-tools/36.0.0/apksigner" &&
       test -x "$android/SDK/build-tools/36.0.0/zipalign" &&
       test -r "$android/NDK/source.properties"; then
      EDITOR="$candidate"
      ANDROID="$android"
      return 0
    fi
  done
  return 1
}

install_android_editor() (
  # Keep the active Unity installation and CLI preference intact.
  exec 8>"$ROOT/android-toolchain.lock"
  flock -w 1800 8 || { echo APK_ANDROID_TOOLCHAIN_SETUP_BUSY; exit 12; }
  if find_android_editor; then exit 0; fi
  test "$(df -PB1 "$ROOT" | awk 'END {print $4}')" -ge $((35 * 1024**3)) || {
    echo APK_INSUFFICIENT_ANDROID_INSTALL_DISK; exit 12;
  }
  mkdir -p "$ROOT/managed-editors" "$ROOT/download-cache"
  # Portable installs leave the Hub preference intact. On a fresh host the
  # default directory may not exist, so restoring it with install-path fails
  # even after a successful download. Keep the cache separate from the Editor.
  echo APK_OFFICIAL_UNITY_ANDROID_TOOLCHAIN_DOWNLOADING
  # Download bytes must use the same spacious build filesystem as extraction.
  # The CLI's default Hub cache is in the persistent home, which can be much
  # smaller than /tmp. Scope this override to the installer; preserve saved
  # preferences and earlier download/receipt evidence. Do not blindly resume
  # an old operation whose stored destination may have disappeared on restart.
  timeout --signal=TERM --kill-after=15 3200 env UNITY_DOWNLOAD_CACHE="$ROOT/download-cache" \
    "$CLI" install "$VERSION" -c de8167e7440c --download-directory "$ROOT/managed-editors" \
    -m android --cm --yes --accept-eula --timeout 60 >"$BASE/private-android-install.log" 2>&1 || {
      echo APK_OFFICIAL_ANDROID_TOOLCHAIN_INSTALL_FAILED; exit 12;
    }
  echo APK_OFFICIAL_UNITY_ANDROID_TOOLCHAIN_INSTALLED
)

if ! find_android_editor; then
  if test "$MODE" = preflight; then echo APK_OFFICIAL_ANDROID_MODULES_MISSING; exit 12; fi
  install_android_editor
  find_android_editor || { echo APK_OFFICIAL_ANDROID_MODULES_MISSING; exit 12; }
fi
export AARIS_ANDROID_JDK_ROOT="$ANDROID/OpenJDK"
export AARIS_ANDROID_SDK_ROOT="$ANDROID/SDK"
export AARIS_ANDROID_NDK_ROOT="$ANDROID/NDK"
export JAVA_HOME="$AARIS_ANDROID_JDK_ROOT"
export PATH="$JAVA_HOME/bin:$PATH"
java -version >"$BASE/private-java.log" 2>&1 &&
  grep -qF 'openjdk version "17.' "$BASE/private-java.log" &&
  grep -Eq '^Pkg.Revision[[:space:]]*=[[:space:]]*27\.2\.12479018[[:space:]]*$' "$ANDROID/NDK/source.properties" || {
    echo APK_ANDROID_JDK_OR_NDK_VERSION_MISMATCH; exit 13;
  }
echo APK_OFFICIAL_ANDROID_MODULES_VERIFIED
echo "apk_tmp_free_gb=$(df -BG "$BASE" | awk 'END {gsub(/G/,"",$4);print $4}')"
echo "apk_available_processors=$(nproc)"
if test -r /sys/fs/cgroup/memory.max; then echo "apk_cgroup_memory_limit=$(cat /sys/fs/cgroup/memory.max)"; fi
if test -r /sys/fs/cgroup/cpu.max; then echo "apk_cgroup_cpu_quota=$(cat /sys/fs/cgroup/cpu.max)"; fi

exec 9>"$ROOT/android-build.lock"
flock -n 9 || { echo APK_BUILD_ALREADY_RUNNING; exit 14; }
if pgrep -x Unity >/dev/null 2>&1; then echo APK_EXISTING_UNITY_EDITOR_ACTIVE; exit 14; fi
check_host_tools "$MODE"
check_display
sdk="$AARIS_ANDROID_SDK_ROOT"
platforms=()
for api in 33 35; do
  if ! test -s "$sdk/platforms/android-$api/android.jar"; then
    platforms+=("platforms;android-$api")
  fi
done
if (("${#platforms[@]}")); then
  test "$MODE" = setup || { echo APK_REQUIRED_ANDROID_SDK_PLATFORMS_MISSING; exit 26; }
  printf 'APK_MISSING_PLATFORM=%s\n' "${platforms[@]}"
  manager="$(find "$sdk/cmdline-tools" -maxdepth 4 -type f -name sdkmanager | sort -V | tail -n1)"
  test -x "$manager" || { echo APK_ANDROID_SDKMANAGER_MISSING; exit 26; }
  echo APK_ANDROID_SDK_PLATFORMS_INSTALLING
  # Capture the SDK manager exit code, even when yes receives SIGPIPE.
  { yes || true; } | timeout 900 "$manager" --sdk_root="$sdk" "${platforms[@]}" \
    >"$BASE/private-sdkmanager.log" 2>&1 || { echo APK_ANDROID_SDK_PLATFORM_INSTALL_FAILED; exit 26; }
fi
test -s "$sdk/platforms/android-33/android.jar" && test -s "$sdk/platforms/android-35/android.jar" || {
  echo APK_REQUIRED_ANDROID_SDK_PLATFORMS_MISSING; exit 26;
}
tools="$sdk/build-tools/36.0.0"
for tool in "$tools/aapt" "$tools/aapt2" "$tools/zipalign" "$tools/apksigner" \
            "$sdk/platform-tools/adb" "$JAVA_HOME/bin/keytool" \
            "$ANDROID/NDK/toolchains/llvm/prebuilt/linux-x86_64/bin/clang"; do
  test -x "$tool" || { echo "APK_ANDROID_TOOL_MISSING=${tool##*/}"; exit 26; }
done
if ! { "$tools/aapt2" version && "$tools/apksigner" version && "$sdk/platform-tools/adb" version &&
       "$ANDROID/NDK/toolchains/llvm/prebuilt/linux-x86_64/bin/clang" --version &&
       git lfs version; } >"$BASE/private-android-tools.log" 2>&1; then
  echo APK_ANDROID_TOOL_EXEC_FAILED; exit 26
fi
echo APK_JDK17_NDK_R27C_SDK33_SDK35_BUILD_TOOLS36_VERIFIED
test "$(df -PB1 "$BASE" | awk 'END {print $4}')" -ge $((25 * 1024**3)) || {
  echo APK_INSUFFICIENT_BUILD_DISK; exit 17;
}
if test "$MODE" = preflight; then echo APK_PREFLIGHT_RECORDED; exit 0; fi
SHA="${AARIS_EXPECTED_BUILD_SHA:-}"
[[ "$SHA" =~ ^[0-9a-f]{40}$ ]] || { echo APK_EXPECTED_MAIN_SHA_REQUIRED; exit 18; }
export GIT_TERMINAL_PROMPT=0 GIT_LFS_SKIP_SMUDGE=1
test -z "$(git -C "$SOURCE" status --porcelain=v1 --untracked-files=all)" || {
  echo APK_LOCAL_SOURCE_CHANGES_NEED_PRESERVATION; exit 19;
}
timeout 90 git -C "$SOURCE" fetch --quiet --no-tags "$CANONICAL" refs/heads/main \
  >>"$BASE/private-git.log" 2>&1 || { echo APK_CANONICAL_GAME_REF_FETCH_FAILED; exit 20; }
test "$(git -C "$SOURCE" rev-parse FETCH_HEAD)" = "$SHA" || {
  echo APK_CANONICAL_MAIN_ADVANCED; exit 21;
}
if test "$(git -C "$SOURCE" rev-parse HEAD)" != "$SHA"; then
  git -C "$SOURCE" merge --ff-only --no-overwrite-ignore "$SHA" \
    >>"$BASE/private-git.log" 2>&1 || { echo APK_CODESPACE_FAST_FORWARD_BLOCKED; exit 22; }
fi
test "$(git -C "$SOURCE" rev-parse HEAD)" = "$SHA" || exit 22
echo APK_CODESPACE_MAIN_SYNCED
if [[ "$MODE" == setup && "$SIGNING_MODE" == isolated-test ]]; then prepare_signing_parent; fi

# Resolve the signer before creating/importing a build snapshot. Existing app
# identity never authorizes a replacement key. Isolated tests get their own
# certificate-derived app ID and retain one private signer in the actual Git dir.
if ! python3 "$SOURCE/Tools/Codespaces/android_signing.py" --project "$SOURCE" \
    --mode "$SIGNING_MODE" --expected-cert "$EXPECTED_SIGNER" \
    --keytool "$JAVA_HOME/bin/keytool" >"$BASE/private-signing-identity.json" \
    2>"$BASE/private-signing-error.log"; then
  grep -m1 -E '^APK_SIGNING_[A-Z_]+$' "$BASE/private-signing-error.log" || echo APK_SIGNING_PREPARATION_FAILED
  exit 28
fi
signing_fields="$(python3 - "$BASE/private-signing-identity.json" <<'PYSIGN'
import json,sys
r=json.load(open(sys.argv[1]))
for key in ("mode","certificate_sha256","application_id","product_name","keystore"):
    value=r[key]
    assert isinstance(value,str) and value and "\n" not in value and "\r" not in value
    print(value)
PYSIGN
)"
mapfile -t signing <<<"$signing_fields"
test "${#signing[@]}" = 5 || { echo APK_SIGNING_IDENTITY_INVALID; exit 28; }
export AARIS_APK_SIGNING_MODE="${signing[0]}"
export AARIS_APK_EXPECTED_SIGNER_SHA256="${signing[1]}"
export AARIS_APK_APPLICATION_ID="${signing[2]}"
export AARIS_APK_PRODUCT_NAME="${signing[3]}"
export AARIS_APK_KEYSTORE_PATH="${signing[4]}"
expected_cert="$AARIS_APK_EXPECTED_SIGNER_SHA256"
echo APK_TEST_SIGNING_CERTIFICATE_PINNED
printf 'APK_SIGNER_SHA256=%s\n' "$expected_cert"
echo APK_PREFLIGHT_RECORDED
if test "$MODE" = setup; then exit 0; fi

PROJECT="$BASE/source"
test ! -e "$PROJECT" && test ! -L "$PROJECT" && test ! -e "$BASE/Build/AarisGame.apk" || {
  echo APK_BUILD_DIRECTORY_ALREADY_USED; exit 23;
}
git clone --quiet --shared --no-checkout "$SOURCE" "$PROJECT" >>"$BASE/private-git.log" 2>&1 &&
  git -C "$PROJECT" remote set-url origin "$CANONICAL" &&
  git -C "$PROJECT" checkout --quiet --detach "$SHA" >>"$BASE/private-git.log" 2>&1 || {
    echo APK_IMMUTABLE_SOURCE_SNAPSHOT_FAILED; exit 24;
  }
cd "$PROJECT"
test "$(git rev-parse HEAD)" = "$SHA" || exit 24
lfs_home="$(git -C "$SOURCE" rev-parse --path-format=absolute --git-common-dir)/lfs"
echo APK_LFS_PAYLOAD_VERIFICATION_STARTED
# The standard checkout reads the live Git LFS cache. Any fallback download
# uses the isolated clone's own cache and the canonical GitHub source.
git -c "lfs.storage=$lfs_home" lfs checkout >"$BASE/private-lfs-checkout.log" 2>&1 || true
if ! python3 Tools/Codespaces/verify_lfs.py >"$BASE/private-lfs-proof.log"; then
  echo APK_LOCAL_LFS_CACHE_NEEDS_HYDRATION
  if grep -Eq '^AARIS_LFS_(MISMATCHES|UNSAFE)_[1-9][0-9]*$' "$BASE/private-lfs-proof.log"; then
    echo APK_LFS_INVALID_PAYLOAD_FOUND; exit 25
  fi
  timeout 720 git lfs fetch origin "$SHA" >>"$BASE/private-lfs-checkout.log" 2>&1 &&
    git lfs checkout >>"$BASE/private-lfs-checkout.log" 2>&1 &&
    python3 Tools/Codespaces/verify_lfs.py >"$BASE/private-lfs-proof.log" || {
      echo APK_LFS_HYDRATION_FAILED; exit 25;
    }
fi
grep -Ex 'AARIS_LFS_TRACKED_[1-9][0-9]*|AARIS_LFS_HYDRATED' "$BASE/private-lfs-proof.log"
echo APK_SOURCE_LFS_SHA256_VERIFIED

EXPECTED_VERSION_CODE="$(awk '$1 == "AndroidBundleVersionCode:" {print $2}' ProjectSettings/ProjectSettings.asset)"
[[ "$EXPECTED_VERSION_CODE" =~ ^[1-9][0-9]*$ ]] || { echo APK_SOURCE_VERSION_CODE_INVALID; exit 27; }

export GRADLE_USER_HOME="$ROOT/GradleUserHome"
mkdir -p "$BASE/UnityTemp" "$BASE/Build" "$GRADLE_USER_HOME"
echo APK_NATIVE_UNITY_BUILD_STARTED
# -buildTarget Android is required BEFORE executeMethod to avoid broken
# batchmode domain reload/scripting target switches.
# Report a live, sanitized heartbeat from the REAL Unity process, not a
# detached green GitHub timer. The GitHub SSH job exits when the editor does.
set +e
APK_UNITY_STARTED="$(date +%s)"
timeout --signal=TERM --kill-after=30 12000 env LIBGL_ALWAYS_SOFTWARE=1 \
  TMPDIR="$BASE/UnityTemp" xvfb-run -a -s "-screen 0 1280x720x24 -nolisten tcp" \
  "$EDITOR" -batchmode -quit -force-glcore -job-worker-count 2 \
  -projectPath "$PROJECT" -buildTarget Android \
  -executeMethod Aaris.MapReview.Editor.AarisCodespaceAndroidBuild.BuildTestApk \
  -logFile "$BASE/private-editor.log" \
  >"$BASE/private-stdout.log" 2>"$BASE/private-stderr.log" &
APK_EDITOR_SUPERVISOR_PID=$!
(
  last_log_bytes=-1
  last_cpu_time=
  last_progress="$APK_UNITY_STARTED"
  missing_ticks=0
  while kill -0 "$APK_EDITOR_SUPERVISOR_PID" 2>/dev/null; do
    sleep 10
    kill -0 "$APK_EDITOR_SUPERVISOR_PID" 2>/dev/null || break
    now="$(date +%s)"
    elapsed=$((now - APK_UNITY_STARTED))
    if pgrep -x Unity >/dev/null 2>&1; then
      missing_ticks=0
      log_bytes="$(stat -c %s "$BASE/private-editor.log" 2>/dev/null || echo 0)"
      cpu_time="$(ps -C Unity -o cputime= | tr -d '[:space:]')"
      if test "$log_bytes" != "$last_log_bytes" ||
         test "$cpu_time" != "$last_cpu_time"; then
        last_progress="$now"
        last_log_bytes="$log_bytes"
        last_cpu_time="$cpu_time"
      fi
      printf 'Unity build elapsed %02d:%02d (running)\n' "$((elapsed / 60))" "$((elapsed % 60))"
      echo "APK_NATIVE_UNITY_ACTIVE_ELAPSED_SECONDS_$elapsed"
      # Fail a truly silent/deadlocked editor instead of spinning green for
      # hours. Active shader import or Gradle compilation advances CPU/log.
      if test $((now - last_progress)) -ge 900; then
        echo APK_NATIVE_UNITY_STALLED_NO_CPU_OR_LOG_15_MIN
        kill -TERM "$APK_EDITOR_SUPERVISOR_PID" 2>/dev/null || true
        break
      fi
    else
      missing_ticks=$((missing_ticks + 1))
      echo "APK_NATIVE_UNITY_STARTUP_OR_EXIT_ELAPSED_SECONDS_$elapsed"
      if test "$missing_ticks" -ge 18; then
        echo APK_NATIVE_UNITY_PROCESS_MISSING_FAIL_CLOSED
        kill -TERM "$APK_EDITOR_SUPERVISOR_PID" 2>/dev/null || true
        break
      fi
    fi
  done
) &
APK_UNITY_HEARTBEAT_PID=$!
wait "$APK_EDITOR_SUPERVISOR_PID"
RC=$?
kill "$APK_UNITY_HEARTBEAT_PID" 2>/dev/null || true
wait "$APK_UNITY_HEARTBEAT_PID" 2>/dev/null || true
set -e
if test "$RC" -ne 0; then
  # Emit only fixed error categories. Private Unity logs, license state,
  # shader paths, stack traces and identity values stay on the Codespace.
  case "$RC" in
    124) echo APK_EDITOR_TIMEOUT ;;
    137) echo APK_EDITOR_KILLED_OR_OUT_OF_MEMORY ;;
    139) echo APK_EDITOR_SEGMENTATION_FAULT ;;
    134) echo APK_EDITOR_NATIVE_ABORT ;;
    143) echo APK_EDITOR_TERMINATED_OR_CODESPACE_STOPPED ;;
    *) echo APK_EDITOR_NONZERO_EXIT ;;
  esac
  build_logs=("$BASE/private-editor.log" "$BASE/private-stdout.log" "$BASE/private-stderr.log")
  if grep -Eqi 'No space left on device|Disk quota exceeded|(^|[^A-Z])ENOSPC([^A-Z]|$)' "${build_logs[@]}" 2>/dev/null; then
    echo APK_BUILD_STORAGE_EXHAUSTED
  elif grep -Eq 'error CS[0-9]{4}' "${build_logs[@]}" 2>/dev/null; then
    echo APK_CSHARP_COMPILE_FAILED
  elif grep -Eqi 'Java heap space|OutOfMemoryError|GC overhead limit exceeded' "${build_logs[@]}" 2>/dev/null; then
    echo APK_GRADLE_OUT_OF_MEMORY
  elif grep -Eqi 'Gradle build daemon disappeared|daemon has disappeared' "${build_logs[@]}" 2>/dev/null; then
    echo APK_GRADLE_DAEMON_EXITED
  elif grep -Eqi 'Could not (resolve all (files|dependencies)|download)|Failed to (download|resolve) .*gradle' "${build_logs[@]}" 2>/dev/null; then
    echo APK_GRADLE_DEPENDENCY_RESOLUTION_FAILED
  elif grep -Eqi 'Manifest merger failed' "${build_logs[@]}" 2>/dev/null; then
    echo APK_ANDROID_MANIFEST_MERGE_FAILED
  elif grep -Eqi 'licen[sc]e.*(invalid|expired|missing|failed)' "$BASE/private-editor.log" 2>/dev/null; then
    echo APK_EDITOR_LICENSE_FAILED
  elif grep -Eqi 'SIGSEGV|segmentation fault' "$BASE/private-editor.log" 2>/dev/null; then
    echo APK_EDITOR_NATIVE_CRASH_IN_LOG
  elif test -s "$BASE/build-report.json"; then
    python3 - "$BASE/build-report.json" <<'PYREPORT'
import json,sys
try:
    reason=json.load(open(sys.argv[1])).get("reason","")
except (OSError,ValueError):
    reason=""
if (isinstance(reason,str) and reason.isupper() and
    reason.isascii() and 3 <= len(reason) <= 70 and
    all(x.isupper() or x.isdigit() or x=="_" for x in reason)):
    print("APK_BUILD_REASON_"+reason)
else:
    print("APK_BUILD_REPORT_FAILURE_UNCLASSIFIED")
PYREPORT
  else
    echo APK_EDITOR_EXIT_BEFORE_BUILD_METHOD
  fi
  exit 30
fi
python3 - "$BASE" <<'PY'
import json,pathlib,sys,hashlib,zipfile,re,os
root=pathlib.Path(sys.argv[1])
p=root/"Build/AarisGame.apk"
j=root/"build-report.json"
try:
    d=json.loads(j.read_text())
    assert d["status"]=="passed" and d["terrainTiles"]==4
    build_scenes=pathlib.Path("ProjectSettings/EditorBuildSettings.asset").read_text()
    included=re.findall(r"(?m)^\s*- enabled: 1\s*\n\s+path: (Assets/[^\n]+\.unity)\s*$",build_scenes)
    assert included[:3]==[
        "Assets/AarisWorld/Scenes/AarisMatchLoading.unity",
        "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity",
        "Assets/AarisWorld/Scenes/Chunks/Aaris_ForestLookout_Detail.unity",
    ]
    assert all(pathlib.Path(path).is_file() for path in included)
    assert d["buildTarget"]=="Android" and d["sceneCount"]==len(included)
    assert d["targetSdk"]==35
    assert d["applicationId"]==os.environ["AARIS_APK_APPLICATION_ID"]
    assert d["signingMode"]==os.environ["AARIS_APK_SIGNING_MODE"]
    assert d["certificateSha256"]==os.environ["AARIS_APK_EXPECTED_SIGNER_SHA256"]
    assert p.is_file() and 100000<p.stat().st_size<2_000_000_000
    with zipfile.ZipFile(p) as z:
        names=set(z.namelist())
        assert len(names)==len(z.infolist()), "duplicate ZIP entries"
        assert "AndroidManifest.xml" in names
        assert "classes.dex" in names
        assert z.testzip() is None, "bad ZIP CRC"
    with p.open("rb") as stream:
        digest=hashlib.sha256()
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    sha=digest.hexdigest()
    (root/"apk-sha256.txt").write_text(sha+"  AarisGame.apk\n")
except Exception:
    raise SystemExit("APK_ARCHIVE_OR_NATIVE_REPORT_INVALID")
print("APK_BUILD_SUCCESS_VALID_ZIP")
print("apk_bytes="+str(p.stat().st_size))
PY
# Validate actual Android installation metadata before exposing an APK.
# The prior build was a valid ZIP, but did not check signing/API compatibility.
AARIS_ANDROID_PLAYER_ROOT="$ANDROID" bash Tools/Codespaces/apk_install_diagnostic.sh \
  > "$BASE/private-native-installability-report.log" 2>&1 || {
    echo APK_INSTALLABILITY_TOOLS_FAILED; exit 32;
  }
CHECK="$BASE/private-native-installability-report.log"
grep -qxF APK_INSTALL_DIAG_APKSIGNER_VERIFY_PASS "$CHECK" || {
  echo APK_SIGNER_VERIFICATION_FAILED; exit 33;
}
grep -qxF APK_INSTALL_DIAG_ZIPALIGN_PASS "$CHECK" || {
  echo APK_ZIPALIGN_VERIFICATION_FAILED; exit 34;
}
grep -qxF apk_signature_v2=true "$CHECK" || {
  echo APK_V2_SIGNATURE_MISSING; exit 35;
}
grep -qxF apk_signature_v3=true "$CHECK" || {
  echo APK_V3_SIGNATURE_MISSING; exit 35;
}
# apksigner skips JAR verification at our actual minimum API (26).
# Limit this second signature inspection to a v1-only verifier. This
# does not reduce minSdk or claim the game can run on Android 6.
jar_check="$BASE/private-jar-signature.log"
timeout 180 "$ANDROID/SDK/build-tools/36.0.0/apksigner" verify --verbose --print-certs \
  --min-sdk-version 23 --max-sdk-version 23 "$BASE/Build/AarisGame.apk" >"$jar_check" 2>&1 &&
  grep -q '^Verified using v1 scheme .*: true$' "$jar_check" &&
  grep -qxF 'Number of signers: 1' "$jar_check" &&
  grep -qxF "Signer #1 certificate SHA-256 digest: $expected_cert" "$jar_check" || {
    echo APK_JAR_SIGNATURE_OR_SIGNER_INVALID; exit 35;
  }
echo APK_V1_V2_V3_SIGNATURES_VERIFIED
# Verify the signed SDK range chosen by an Android 15 installer explicitly.
# A valid JAR signature alone cannot establish this.
api35_check="$BASE/private-api35-signature.log"
timeout 180 "$ANDROID/SDK/build-tools/36.0.0/apksigner" verify --verbose --print-certs \
  --min-sdk-version 35 --max-sdk-version 35 "$BASE/Build/AarisGame.apk" >"$api35_check" 2>&1 &&
  grep -Eq '^Verified using v3(\.1)? scheme .*: true$' "$api35_check" &&
  grep -qxF 'Number of signers: 1' "$api35_check" &&
  grep -qxF "Signer #1 certificate SHA-256 digest: $expected_cert" "$api35_check" || {
    echo APK_ANDROID_15_SIGNATURE_OR_SIGNER_INVALID; exit 35;
  }
echo APK_ANDROID_15_SIGNATURE_VERIFIED
grep -qxF apk_signer_count=1 "$CHECK" || {
  echo APK_SIGNER_COUNT_INVALID; exit 36;
}
grep -qxF apk_android_manifest=yes "$CHECK"
grep -qxF apk_classes_dex=yes "$CHECK"
grep -qxF apk_arm64_unity_lib=yes "$CHECK" || {
  echo APK_ARM64_NATIVE_LIBRARIES_MISSING; exit 36;
}
grep -qxF apk_armv7_unity_lib=yes "$CHECK" || {
  echo APK_ARMV7_NATIVE_LIBRARIES_MISSING; exit 36;
}
grep -qxF APK_INSTALL_DIAG_ZIPALIGN_16K_PASS "$CHECK" || {
  echo APK_ZIPALIGN_16K_VERIFICATION_FAILED; exit 36;
}
grep -qxF "Signer #1 certificate SHA-256 digest: $expected_cert"   "$BASE/private-android-install-diagnostic.log" || {
    echo APK_SIGNING_CERTIFICATE_MISMATCH; exit 36;
  }
grep -qxF apk_min_sdk=26 "$CHECK"
grep -qxF apk_target_sdk=35 "$CHECK" || {
  echo APK_ANDROID_API_TARGET_UNEXPECTED; exit 37;
}
# Compare the built package to the exact selected identity, never a loose prefix.
AAPT="$ANDROID/SDK/build-tools/36.0.0/aapt"
if ! test -x "$AAPT"; then echo APK_AAPT_MISSING; exit 38; fi
timeout 120 "$AAPT" dump badging "$BASE/Build/AarisGame.apk" \
  > "$BASE/private-package-id-report.log" 2>&1 || exit 39
python3 - "$BASE" "$EXPECTED_VERSION_CODE" "$SHA" <<'PYIDENTITY'
import json,os,re,sys
from pathlib import Path
root=Path(sys.argv[1])
text=(root/"private-package-id-report.log").read_text()
package=re.search(r"^package: name='([^']+)' versionCode='([0-9]+)'",text,re.M)
label=re.search(r"^application-label:'([^']+)'$",text,re.M)
if not package or package.groups()!=(os.environ["AARIS_APK_APPLICATION_ID"],sys.argv[2]):
    raise SystemExit("APK_PACKAGE_ID_OR_VERSION_INVALID")
if not label or label[1]!=os.environ["AARIS_APK_PRODUCT_NAME"]:
    raise SystemExit("APK_PRODUCT_NAME_INVALID")
r=json.loads((root/"private-signing-identity.json").read_text())
public={key:r[key] for key in ("schema","mode","application_id","product_name","certificate_sha256")}
public.update(source_sha=sys.argv[3],version_code=int(sys.argv[2]),physical_device_tested=False)
(root/"apk-identity.json").write_text(json.dumps(public,sort_keys=True)+"\n")
PYIDENTITY
timeout 120 "$AAPT" dump xmltree "$BASE/Build/AarisGame.apk" AndroidManifest.xml \
  >"$BASE/private-manifest-tree.log" 2>&1 || { echo APK_MERGED_MANIFEST_UNREADABLE; exit 41; }
if grep -Eq 'A: android:(testOnly|isSplitRequired)\([^)]*\)=\(type 0x12\)0x[fF]+' \
     "$BASE/private-manifest-tree.log" ||
   grep -Eq '^[[:space:]]+A: split=' "$BASE/private-manifest-tree.log"; then
  echo APK_SPLIT_OR_TEST_ONLY_MANIFEST
  exit 41
fi
grep -qE 'android:extractNativeLibs\([^)]*\)=\(type 0x12\)0x0+$' "$BASE/private-manifest-tree.log" &&
  grep -qE 'android:installLocation\([^)]*\)=\(type 0x10\)0x0*1$' "$BASE/private-manifest-tree.log" || {
    echo APK_DIRECT_LOAD_MANIFEST_INVALID; exit 42;
  }
python3 Tools/Codespaces/verify_android_packaging.py "$BASE/Build/AarisGame.apk" \
  2>"$BASE/private-apk-layout.log" || { echo APK_DIRECT_NATIVE_LOAD_INVALID; exit 43; }
echo APK_INSTALLABILITY_SIGNATURE_MANIFEST_API35_VERIFIED
echo "apk_commit=$SHA"
echo APK_UPLOAD_READY


