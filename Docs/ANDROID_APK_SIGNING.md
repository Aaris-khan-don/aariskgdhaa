# Android APK signing and installation checks

Use `Tools/Codespaces/android_apk.sh` on the selected, verified Codespace.
Keep the native Unity version, Android modules, project revision, Git LFS,
disk, scene and package checks in that script. A successful Unity build alone
does not establish Android installation or update compatibility.

Before opening private build logs, the script verifies and explicitly sets
its owned task directories to mode `0700`, without following symbolic links.
This is necessary on hosts whose inherited default ACL overrides `umask`.
The enclosing directories restrict log access even when a newly created file
inherits a broader mode. The script does not change `/tmp`, remove default
ACLs, or recursively change existing files or their permissions.

Android toolchain setup places both the Editor and its installer download cache
on the `/tmp` build filesystem. It scopes Unity CLI 1.3.0's
`UNITY_DOWNLOAD_CACHE` to the installer invocation, preserving prior downloads
and receipts without changing the saved cache preference or moving home.
The official installer lock wait is bounded to 60 seconds; the outer command
still bounds the full installation. A restart can remove `/tmp`, so setup does
not blindly add `--resume` for a retained operation pointing at an old folder.
Diagnose a prior install result before choosing an explicit recovery. In the
Unity CLI, `--download-directory` means a portable install destination, not the
download cache; it cannot be combined with `--resume`.

See the official [Unity CLI cache reference](https://docs.unity.com/en-us/unity-cli/reference/editor-project-commands#share-the-download-cache-in-ci)
and [installation reference](https://github.com/Unity-Technologies/skills/blob/main/skills/unity-cli/references/editors-install.md).

## Existing app

The default signing mode is `existing`. It keeps `com.aaris.game` and requires
the effective owner's existing `~/.android/debug.keystore` plus an explicitly
expected public certificate SHA-256 in `AARIS_APK_EXPECTED_SIGNER_SHA256`.
The script refuses a missing key or mismatched fingerprint before starting
Unity. It never generates a replacement key for the established app ID.

Obtain the expected fingerprint from a verified previously distributed APK
with `apksigner verify --print-certs`. Do not simply substitute whatever
certificate happens to be on a new host. Matching a certificate does not
recover its private key. This entry point supports the existing Android test
alias/password, not arbitrary production signing credentials.

## Separate test app

Explicitly set `AARIS_APK_SIGNING_MODE=isolated-test` to build **Aaris Test**.
It uses a separate ID, `com.aaris.game.test.k` followed by its full certificate
SHA-256. It installs alongside previous Aaris packages with separate data;
it does not replace those apps or migrate their progress.

The first explicit test build initializes a private key and identity receipt
under the source repository's actual Git directory:
`aaris-signing/isolated-test`. Repeated builds reuse the same key and receipt.
A missing key after initialization, changed certificate, unsafe path, or
partial initialization refuses the build; none permits silent replacement.
Keep the retained files and inspect the original initialization result. Restore
only a matching key/receipt from an authorized private backup after checking
its certificate. Do not delete the receipt or create a substitute key to make
the check pass. Without the original key, updating that same app ID is blocked.
The receipt and key stay off GitHub. They survive within this Codespace, not
across deletion/replacement of the host. Continuing the same test app on a
different host requires the same private key through an authorized private
backup/recovery arrangement. A newly initialized host derives a different ID.

Both modes pass the exact key path to Unity. Shared build configuration and
pre/post-build checks retain the selected identity across preprocessors.
The final APK must match the selected package, version, title and certificate.
Direct Android Editor/menu builds without this pinned signing environment now
refuse deliberately. Use the reviewed script or workflow to prepare it.

After toolchain setup, a terminal build uses the same single entry point. Set
`SOURCE_SHA` to the verified canonical main commit and `BUILD_RUN` to an unused
numeric run-attempt pair, such as `1796900000-1`, before invoking:

```bash
AARIS_EXPECTED_BUILD_SHA="$SOURCE_SHA" \
AARIS_APK_RUN="$BUILD_RUN" \
AARIS_APK_SIGNING_MODE=isolated-test \
bash Tools/Codespaces/android_apk.sh build
```

For an existing-app build use mode `existing` and supply the separately verified
`AARIS_APK_EXPECTED_SIGNER_SHA256`. Local build success is a candidate; the
workflow below performs the emulator gate and verified publication.

## Owner build automation

The existing Codespace APK workflow offers `existing` and `isolated-test`
as explicit dispatch inputs. The optional public expected certificate may be
supplied as an input; existing mode also reads the repository variable
`AARIS_ANDROID_EXPECTED_SIGNER_SHA256`. Never put a private key or password in
that variable or the input.

The owner-only issue title `AARIS APK TEST BUILD` selects isolated-test mode
using the same exact repository, owner and selected-machine guards as the
existing build operation. `AARIS APK BUILD` retains existing mode.
There is no APK build trigger on a source push or pull request.

For Codespace APKs, the Unity Gradle callback turns off legacy native
library packaging in both modules. Android loads the shared libraries directly
from the archive on internal storage. The build checks the merged manifest,
ZIP alignment, uncompressed entries and each ELF load segment, including
16 KB alignment for ARM64. The single APK contains both ARM64 and ARMv7.
Direct loading increases the download size and avoids an extra copy of the
native libraries when installing. See [Android page sizes](https://developer.android.com/guide/practices/page-sizes).

Gradle signs with the same selected key using v1, v2 and v3. The standard
[apksigner verification](https://developer.android.com/tools/apksigner)
uses the manifest minimum of API 26. A separate API 23 signature check forces
verification of the JAR signature and its certificate. The game still requires
API 26 or later.

Before publishing, the workflow verifies the candidate signature for API 35
and runs fresh Google APIs emulators for Android 13 and Android 15. Each uses
verified ARM64 translation, installs the same candidate twice, checks the
launcher and compares the installed APK with the candidate by SHA-256.
The API 33 check retains coexistence with the original Game and Install Fix
packages. On API 35 the workflow also verifies the previous Aaris Test release
(`apk-test-49243241751-1`). When the certificate matches, it tests an upgrade
from 0.3.4. A new isolated identity must install alongside 0.3.4 and leave its
APK intact. The API 33 check retains the upgrade from 0.3.3 for its matching
certificate. The temporary emulators never connect to a phone.

The top-level installation report records API 33. Its `android_15` object
records the second installation and either `previous_release_coexistence`
or `previous_release_upgrade` for the isolated test profile. Any failed
installation or mismatch prevents publication. The Android runtime being
tested is independent of the game's existing target SDK 33.

The release includes an APK checksum, public identity JSON and sanitized
installation report. These report emulator installation separately from
physical-phone installation and game runtime, which remain untested until
actually exercised. Preserve the private signer; never attach it to a release.

### Retesting a signed candidate

If only the install stage failed after a successful build and transfer, the
owner can run the build workflow on main with the same machine, signing mode
and explicit expected certificate. Set the optional `retry_install` input to
`RUN-ATTEMPT:SHA256` using the original run number from its URL, attempt
number and verified APK digest. Leave the field empty for a new build.

The workflow checks the original main dispatch and its step results, requires
the source to be a recent ancestor, and accepts only changes to this workflow,
the installation test and documentation. It reads the previously signed file
from that run's temporary directory, checks the signer, exact digest and
native library layout, then repeats both emulator tests. The release tag
points to the original Unity source. A missing file, changed game input or
failed check prevents publication.
