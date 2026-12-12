# Unity-Game-Aris handoff

## PR #194 — native posture correction, 12 December 2026

Latest draft head `7672057d6d5e66b5ab45f4c8270c2651772c7033` over `0e8c4433e968d212d8f39d695c96de3b9a5a146a`. Native side views and 61 straight running frames confirmed a mean 11.98 degree backward lean. The new spine calibration and gaze correction turned it into an 8.25 degree mean forward pitch, with explicit idle and moving angular checks. The procedural pose test now checks all 15 expected joints individually. All 247 selected tests and the complete Unity 6000.3.26f1 Play Mode test at 30 Hz on software OpenGL Core passed. Standing mesh 1.7835 m, bounds 1.780 m, leg ratios 48.05% and 48.31%, 32 phase bins, 3.38 cycles. The earlier OpenGL 60 Hz test on the parent did not finish. Although Vulkan was requested, Unity reported Vulkan detection 0 on the CPU and switched to Mesa OpenGL Core. Check the actual renderer in the log. No worktrees.

Full-map runway input capture is in progress. Confirm the recording, HUD events, reaction and side-by-side evidence before acceptance. Verified all nine hashes and repeated Android compilation on 7672057 with 19 assemblies, 42 shared shader checks and 120 subject programs. All passed including GLES3x and Vulkan compiler targets. The native tactics test passed 67 checks. Device frame tails, draw calls and GC remain unverified. Keep PR #194 in draft and leave main unsynced until acceptance.

## Rival live-motion follow-up — 12 December 2026, toe support correction applied; native trial in progress

The original Codespace checkout remains on `fix/rival-live-motion-20261212` at `0e8c4433e968d212d8f39d695c96de3b9a5a146a`, with exactly three task-owned unstaged files. Director prewarm SHA256: `87aa02f37c676c51c465b165ffc4f43ba6854cc2a8bda3ce8a4d67373d26384f`. Current runtime: `04121e422a733786a4001eb5a0ac9f512af4d2446ec4dc819e4240fafd0fe647`; persistent geometry QA unchanged: `6d31020456b32edb26cfca3cc33de2238e3dfe2c8d32a597c4b1392d9dd033b8`. Guarded single-file application preserved HEAD, branch, index, hooks, status paths and mounted modes, backing up prior bytes and diff under /tmp/aaris-livefix-20261212/production_patch_04. These exact sources passed 39 logged existing source tests. No local git commit or hook mutation was used.

The previous `posture_foot_candidate_02` on ac34 correctly FAILED: 536 completed native/floor poses, 16 run bins, 3.384 cycles, eight violating poses, maximum 24.534 mm below the actual floor in slow phase 7, frame 355, right boot vertex 3769. That vertex is 94.003% RightToe_End and 5.997% RightToeBase weighted. The right heel was legitimately raised; ToeBase local rotation already matched calibrated idle, so blending that local rest alone could not remove inherited downward world pitch. Its six-second observer separately failed at 18.661 mm during steady running. Both exact side/front videos were privately transferred and actually reviewed by root and a second reviewer; they showed stable near-view proportions and alternating leg motion, but could not establish millimetre clearance, distance transitions or handset performance. Failed evidence is preserved.

The new 04121 runtime derives conservative world-metric forefoot support envelopes from actual toe-subtree-only skinned vertices during the existing loading prewarm, validates descendant transforms over 32 native run samples and idle, and releases loading references. At runtime, a bounded allocation-free toe-world-rotation solve corrects only an actually penetrating forefoot envelope after the existing ankle/foot helper. Raised-heel motion, original ankle IK, reach/release, bone positions/lengths/scales, bounds, cached native/completed restoration and physics budget are preserved. Source and syntax reviews are complete; real-mesh effectiveness is still being tested.

Native `posture_foot_candidate_03` started at 11:19 UTC through frozen runner v6 `e425a74550e6bf36cc558a4594132bfe05259b924fc8682ca7d7f75478179454`. The persistent 15 mm real-floor/own-renderer gate is unchanged. The supplementary observer `7337eb6e4fc57cc577688eee0e344c77fe033faefb124b83a8719a5cbccd83c7` extends only its capture window to nine seconds, nominally 108 paired native 960x540 images at 12 Hz, to include the previously missed slow phase-7 failure. The run is in progress; interim snapshots are not acceptance. No new video or gate pass is claimed yet.

A separate exact cost fixture `52491878ca0e069bfe915a88fc77d491e601656cbb849434b975afb4a371a660` has been independently source-reviewed, not installed or executed. It measures raw reset-only, original foot-helper pair and combined residual-helper pair scopes on real completed native poses, with replay parity, actual active and unchanged-clear branches, zero-allocation checks and positive allocation controls. It correctly distinguishes truthful local-toe change from inherited toe world motion. Whole-frame and device performance remain separate.

Earlier ce30 native/Android managed passes do not certify 04121. The immutable export retains 7,633 tracked paths and 2,020 verified LFS paths (1,904 objects); its historical source overlays and failed v4 provenance run remain untouched. Actual rendering is software OpenGL Core/llvmpipe; requesting Vulkan did not produce Vulkan execution. This alternative remains separate from PR #194 at `7672057d6d5e66b5ab45f4c8270c2651772c7033`; do not combine its algorithm or evidence.

Still pending: completed 04121 real-mesh gate and nine-second native video review, full original-map movement/look/HUD approach, real damage and bot reaction, same-plane player/bot height photograph, quiet cost and real-clock frame/GC comparisons, exact-source Android managed compilation and CI, clean PR merge and same-checkout sync. Physical Snapdragon 680/Adreno 610 measurements are unavailable here. Main has not been merged or synced. All temporary scripts/tests/media stay under /tmp; no worktree, APK, bot/world/quality reduction, test bypass or bounds padding.

## PR #194 — complete asset verification, 12 December 2026

On the newly selected host, the isolated /tmp source export of `0e8c4433e968d212d8f39d695c96de3b9a5a146a` passed the nine-file Git blob comparison and all 2,020 LFS path checks (1,904 unique objects, 4,503,726,352 bytes across the paths). The historical endpoint lacked 1,249 objects. The complete cache supplied exact SHA-256 and length matches. The 54 selected validation modules passed 247/247 with real assets. This resolves the pointer-only failure below. The native Editor checks, full input recording and review, Android compilation and device performance still need verification. Keep the source checkout and concurrent work intact. Do not merge or sync until acceptance. Recheck the selected machine and the commit before reusing any temporary evidence.

## Rival size and movement — 12 December 2026, follow-up

[Draft PR #194](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/194) on `fix/rival-scale-lod-20261212` now points to `0e8c4433e968d212d8f39d695c96de3b9a5a146a` over `55dc8342a7b77ac68a8a74ef1c35f3e0e01ab5c8`. This supersedes the preceding checkpoint. The latest correction retains the current renderer until the first proxy is available, retries on the visual clock and keeps grounded boots at the capsule skin offset on a missing foot sample. Existing Play Mode tests now cover both deferrals.

Six workflows passed on the new commit. The native C# workflow and conditional AI job were skipped. The asset workflow retrieved idle and run through LFS and passed all 47 checks, including the single check that failed on pointers in local discovery (246/247). The two FBX rest meshes showed 47.7–48.4% thigh plus shin lengths relative to height in Blender. All 103 runtime script blobs in the reviewed source snapshot matched the new revision.

The earlier 4b20292 Unity run stopped after the 150 and 120 m samples and the distant-to-detailed switch around 103 m. Those renderer heights were 1.780 m with a 1.820 m player envelope. This was a controlled runway with reduced rendering for capture. It cannot establish final acceptance. The host shut down and [the start request](https://github.com/sundamunda299-rok/Unity-Game-Aris/issues/198) was blocked. Keep the existing dirty materials, import metadata and settings intact. Rediscover the authorized host. Verify the current nine-file PR tree and LFS hydration before rerunning Unity. Do not reuse interrupted results.

Pending on the current head are the full native pose suite, distance sweep and continuous live input, pointer down and release, real reaction, same-plane height photo and video review, Android managed compile, GLES3x and Vulkan checks, and draw calls, frame tails and allocations. Keep temporary test projects and evidence under /tmp. No APK. Merge and sync only after acceptance.

## Rival size and movement — 12 December 2026 (verification in progress)

[PR #194](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/194) is a draft on `fix/rival-scale-lod-20261212` at `3ebf87a0e5343d15f05dade703492d105ac08bea` against `55dc8342a7b77ac68a8a74ef1c35f3e0e01ab5c8`. It replaces the box proxy with one instanced humanoid, calibrates the player and rival to a common height, anchors skin bounds at the actor and adjusts stride and foot planting. The first run had a blank recording and a 1.83 m near culling bound. Native Game View then measured a visible 1.780 m distant body at 150 m. A later comparison mixed a sprinting player's vertical projection with a standing envelope at 120 m. The player and coat had large, pose-dependent culling bounds. Both now use actor-space envelopes. The next run must compare actual upright bodies and like-for-like world renderer bounds, including the LOD switch. The host shut down during two tests. Both are recorded as interrupted, with no claimed result. The same host was started. Initial file hashes, all 2,020 large assets and the 9 updated file hashes matched on recovery. The targeted suite passed 252 Python cases. Continue Unity Play Mode, continuous footage review and the same-plane photo, shaders, cost checks and CI before merging and syncing. No APK or device measurement. Temporary evidence remains in /tmp only.

## Sequential stealth hunt — 12 December 2026, merged

[PR #193](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/193) merged as `55dc8342a7b77ac68a8a74ef1c35f3e0e01ab5c8` on main. The reviewed head is `dd2ca920b6954c761c893bc1b1dd13830d20152f` and the merged tree is `80e3b649f6cbf5c630ec5bdbe5f9fb5ad5137893`. The selected Codespace switched from the preserved lobby branch to main and fast-forwarded. HEAD, local main and both main tracking refs matched, with zero divergence. All 47 published paths matched the validation manifest. The 11 existing tracked edits retained their original hashes, Git status and both existing cache links were preserved. The independent draft #191 branch remains at `43d8fe96f112f38b5c944819ddaaaa49a00a710e`.

The arena boundary, damage, UI and migration logic are removed. One nearest living rival is tracked per vacancy with synchronous re-lock. Other kills keep the lock. Compound patrols use stance-aware forward vision, occlusion and time-limited noise or damage locations. Rival attrition is paced by player eliminations. Victory requires the complete roster and no remaining enemies.

Unity 6000.3.26f1 passed 82 production-scene headless Play Mode checks over three 100-rival landings and two Play Again transitions. An independent three-round physics fixture passed 1,303 checks. The controlled C# suite includes 1,000 live reads with no extra roster scan. All 67 selected source checks, six PR workflows and 144 GLES3x/Vulkan shader programs passed. Conditional native C# and virtualization jobs skipped. Full-scene software rendering stalled at boot. A separate 80-frame 1280×720 HUD fixture used controlled motion on simple terrain. Its warmed target read and draw probes measured zero managed bytes over 512 calls each with the map closed and open. Full-world visual review on a GPU and physical Snapdragon 680 profiling remain unverified. No APK was built. Keep temporary evidence private.

## Lobby, wardrobe and flight transition — 12 December 2026 checkpoint (in progress)

The 13-path candidate is published as commit `43d8fe96f112f38b5c944819ddaaaa49a00a710e`, tree `8c3c9c62e7a75ba54b82ec6defb85425d8f5ca7c`, in [draft PR #191](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/191). Its parent is the merged PR #189 main base `e2ce41042beb90c323a8d1534933fedc2ca702a9`. The existing Codespace feature branch `fix/lobby-flight-wardrobe-20261212` now matches this exact published commit, with an empty staged diff. All 17 hook contents/modes and all excluded local files were preserved. The candidate is not yet accepted for merge: native acceptance is blocked by a separate session's active and queued Unity work on the same Codespace. No APK, Android player build, new main merge or main synchronization has been performed for this follow-up.

### Verified in this resumed session

- All seven applicable PR workflows passed on exact published head `43d8fe96f112f38b5c944819ddaaaa49a00a710e`: mobile gameplay/hotpath, physics/streaming frame QA, authored additive scene build contracts, bounded collider probes, offline BR static assets, stance integration and map explorer checks. A historical branch filter skips the actual native CI job; the green workflow totals are not native Play Mode/shader acceptance.
- All 1,281 source/contract tests passed after the recovered loading contract update, before the two final Editor-only QA additions; those additions still require fresh native validation.
- The native vehicle physics/residency fixture passed all 20 checks.
- Unity 6000.3.26f1 native import completed and Android Build Support was restored. A fresh Android managed compilation of the final isolated candidate is still required; installation readiness is not a compilation pass.
- The 13 intended source hashes remained unchanged during the concurrent activity described below. Unrelated dirty assets/settings, animation metadata, cache links and Git hooks remain protected. The preservation manifest identifies seven excluded material/settings files and four excluded animation metadata files; the earlier handoff's six-file material/settings count should not be reused for this checkout.

### Candidate export and concurrent test boundary

A new independent project export under `/tmp` checked all 13 intended source hashes and copied 7,639 project inputs. It restores excluded tracked inputs from the exact base Git blobs, resolving LFS payloads against their recorded object identity and size. It uses neither a worktree nor hard links to mutable source.

The exporter refused final acceptance when another Unity job appeared, leaving the export explicitly **INCOMPLETE**. It did not modify the original checkout. Keep this refusal as evidence and retry into a fresh destination after the relevant Unity processes exit; do not weaken the idle or preservation checks to obtain a passing result.

The observed concurrent job runs `AarisRivalPresentationPlayQA.Capture` in a separate temporary project with its own Library directory and different source hashes. Its provenance is unconfirmed. It was not launched by this continuation, has not been interrupted, and its captures or eventual results must not be attributed to this candidate without verifying their source and execution evidence.

### Remaining acceptance work

1. Coordinate the separate active Unity session, then finish a fresh canonical export based on the published head and the post-commit preservation record. Preserve the earlier INCOMPLETE export as failed evidence; verify the new exact manifest and all preservation checks before running final native validation. No task-owned mutating command remains pending at this checkpoint.
2. Complete the actual lobby/wardrobe visual and input loop, including the portrait, outfit changes and Start-to-flight/freefall/landing transition. Inspect the captured images and verify that the player does not flash at an unrelated position before the aircraft sequence.
3. Run the exact wardrobe material's GLES3x and Vulkan shader gate, retain the existing strict rival/fleet/combat gates, and complete Android managed compilation without producing an APK.
4. Finish the candidate's player-fire/hit/kill/loot checks, natural rival motion and regular encounter checks in real Play Mode. Retain frame-spike/allocation evidence with its actual measurement scope; source tests and native software rendering do not certify Snapdragon 680/Adreno 610 performance.
5. Review only the intended change set, pass the applicable PR/CI gates, then merge and synchronize the existing Codespace while preserving unrelated working files. No new interactive house doors or windows are in scope.

### Exact intended source manifest

Manifest SHA-256: `67116e698594d6bf0b4eee24e90c55380f77082bf0f252cfbf201320acabfaec` (13 paths). These source-content hashes now correspond to the 13 changed paths in the published PR head above. They are not an APK identity. Any subsequent edit requires a new manifest and appropriately repeated candidate validation.

| Path | SHA-256 |
| --- | --- |
| `Assets/AarisWorld/Editor/AarisMobileSubjectVisualQA.cs` | `51cadc1f1afef3529b73bf997049806f92becec9576349671dd089274ddb0228` |
| `Assets/AarisWorld/Editor/AarisTacticalSystemsShaderQA.cs` | `6316fe5318bacd4b02d69a6bb2b9295d1062447f0fb31bf5012abdcc0155eb5e` |
| `Assets/AarisWorld/Editor/AarisVehiclePhysicsResidencyQA.cs` | `d723a859333eb2accdffcfbf6d67bb32c443b08416ee4fe9f94b25db418e6762` |
| `Assets/AarisWorld/Scripts/AarisCharacterVisual.cs` | `ec8a7b506b14d95cbee47440beab7e7d338d596dc9bbd7ac497210b73a5e7e27` |
| `Assets/AarisWorld/Scripts/AarisLobbyView.cs` | `9ad724f8d20274a3668c67789b4eef290b34e9b8b43224b474fca7cf2cc282a4` |
| `Assets/AarisWorld/Scripts/AarisLobbyView.cs.meta` | `f0538610222514c2c03ac10cccff23d9ec1726112b02aeaf08a463e6993feddf` |
| `Assets/AarisWorld/Scripts/AarisMatchLoading.cs` | `a1c2b14682721c27a675df3743e1cb853e70c21c340998c2374d714914be2e18` |
| `Assets/AarisWorld/Scripts/AarisNearbyColliders.cs` | `9807d613310622c33ffcbb40ddacba1c69fc8d7eba26891c4771db01e6e6fb2d` |
| `Assets/AarisWorld/Scripts/AarisOfflineDrop.cs` | `fa9b39a6f64fe301f02fd5f97770fb6500e6a9fcb967a279d04415b0567a7c5d` |
| `Assets/AarisWorld/Scripts/AarisVanguardCoat.cs` | `8a55af5304b0dd82af06d337a8679273a7df4c31b0be5f662de19b6215a36a33` |
| `Assets/AarisWorld/Scripts/AarisWardrobe.cs` | `0f737a341db05fb48eaa11df3ad9b9c5dc9caf86996c8cb8a35f0bee7941e841` |
| `Assets/AarisWorld/Scripts/AarisWardrobe.cs.meta` | `b7e7fd5be4b77563a508eec1cb4597c6eec8a01b969a7af5e6bdf74e62760be5` |
| `Tools/Validation/test_android_native_chunk_build_manifest.py` | `7d556bbc10a445b0417a1819b11b24af9b4bd24659f971e4333b4f7a08ac8b95` |


## Mobile stutter, grounded rivals and encounter pacing — 11 December 2026, completed

[PR #189](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/189) merged into main as `e2ce41042beb90c323a8d1534933fedc2ca702a9`. Its tested head was `e55bffd1c2a5be7f12f78f67cb0a2c12442e46c4`, with 54 source/validation paths and tree `4c1538d89eb2d29856ae87a5644e4919391451d6`. The same existing Codespace is on main at that merge; local main, origin/main and the canonical tracking ref agree.

All 16 workflow runs triggered by the merged main push also passed. The first ForestLookout post-merge attempt timed out in its combined quiet install/compile step; its logs cannot establish the exact subcommand. An unchanged retry passed the production fallback runtime and event-lifecycle fixture: `WORLD_CHUNK_FALLBACK_RUNTIME_PASS checks=29`. No assertions, workflow timeout or source code were altered for either CI retry.

### Implemented and reviewed

Bounded and prioritized chunk streaming/index work, cached fallback lookup/root names, compatible consumed-loot reuse, same-spec held-weapon reuse with outgoing state preservation, cached catalog ammo-hint labels, prewarmed combat/query resources and Android admission/render settings. A bounded 0.75-second encounter director uses three safe approach leases and the rival's actual weapon range; original rivals walk toward encounters without production teleporting. Corrected the visible native capsule's virtual-ground clearance offset and presentation support recovery. Existing map content, authored materials and vehicle instancing remain intact.

### Exact-candidate verification

- All 1,281 source/contract tests and the unchanged 182-material rendering integrity gate passed after the final fixture edit. Android release runtime, Editor runtime and Editor QA compiled. The preserved original checkout including concurrent lobby/wardrobe code also passed Android managed compilation.
- All 13 applicable PR workflows passed on the tested head. Historical branch allowlists skipped the native CI workflow/jobs; these skips are not native passes. One initial admission attempt timed out downloading Mono dependencies before any production fixture ran; its unchanged retry passed 3,006 Android, 401 Editor and 401 desktop checks plus parsing/formatting in 38 seconds.
- Real Unity 6000.3.26f1 core gameplay, native encounter pacing and five weapon-range approach tests passed. The latter use original walking actors and separate no-relocation checks.
- Canonical rival capture passed: 73/73 grounded/support frames after detailed presentation return, approximately 2.7 cm maximum sole gap, real zero-time/wall/12 cm step controls, strict pose and lifecycle checks. Ten actual Unity captures were inspected. The controlled 30 Hz simulation is not a hardware FPS measurement.
- Canonical 100-roster authored-map combat stress fixture passed 60.000 measured seconds/3,600 frames, 50 accepted player shots, 48 HP-loss/reused-popup events, six attributed player kills/six pooled visible crates, and 25 original-rival incoming damage events. The fixture positions six real actors before measurement; natural arrival evidence comes from the separate encounter tests. It recorded no missing measured frames or runtime errors.
- The separate canonical short authored-map soak passed distant rig/PlayableGraph and native receiver retirement, then restored the original humanoid rig with five renderers and original receiver.
- Native Android shader compilers passed 16 combat, 80 fleet and 120 rival programs across GLES3/Vulkan. The combat set was repeated successfully with canonical excluded assets. No APK or Android player build was made.
- Managed pooling/admission/streaming checks and cached ammo-label controls passed, including 8,317 ammo-label assertions and an original-code negative control.

The final full-scene test exposed an Editor callback aliasing bug in its own exact-modulo polling. Its test-only fix uses elapsed-frame admission and native odd/skipped/duplicate callback controls. A health reserve is confined to accelerated spawn setup, restores exact original maximum/current health before ordinary warmup, rejects measured leakage and never revives a dead/ended match. Failed/paused setups now exit with explicit failure diagnostics. The superseded timed-out canonical attempt is not counted as a pass.

### Preservation and evidence limits

All 20 protected local files retain their recorded hashes and both cache-link targets are unchanged. Concurrent lobby/wardrobe changes, six unrelated serialized asset/settings inputs and four pre-existing animation-meta whitespace changes remain local. All 17 existing Git hook contents/modes are preserved. The post-commit hook's earlier self-rename was reversed without changing its bytes/mode/mtime. Read-only Git status was observed to refresh the two LFS hook mtimes while retaining their exact bytes/modes; do not mistake that for a content change.

No worktree, reset, clean, stash, forced push, new interactive house door/window, APK trigger, temporary probe, screenshot or raw private log was added to the PR. Temporary native evidence remains outside the repository. Main synchronization intentionally retains the unrelated dirty working files.

Physical Snapdragon 680/Adreno 610 frame pacing, GPU drivers and thermal behavior remain unmeasured. Software-rendered/native headless Editor results are functional evidence, not handset certification. Whole-Editor allocation totals are nonzero; immutable outgoing weapon-state snapshots and exceptional correctness fallback paths remain. Do not claim universal zero GC or guaranteed zero stutter.

## Lobby, natural rival motion and streaming follow-up — 11 December 2026

The same Cloudflare-controlled checkout remains on `fix/mobile-encounters-combat-20261211`, based on `7f97857293be0e5fbd36e49c3d18bed3a327d270`. Existing local source and ten unrelated dirty asset/settings inputs are preserved; their recovered hashes matched the initial preservation record. No worktree or APK build was made. No new interactive house doors/windows were added. Current code is still uncommitted and is not accepted for merge. Draft PRs #185 and #186 remain separate.

The selected host recovered through the one guarded START in issue #188 after issue #187 confirmed Shutdown. Fresh Cloudflare command completion, same-host Unity authentication/license checks, and official Unity 6000.3.26f1 plus Android Build Support installation passed. Temporary import/test files from the interrupted host session were lost. Its interrupted pose run has an unconfirmed expired lease, not a passing result. A new native test sequence completed after a cold project import; no unfinished mutation was replayed.

Current native evidence: CPU ProfilerRecorder validity/freshness/pause/disposal and calibrated GC.Alloc controls passed. Five contending budget work kinds all made bounded progress under sustained 120 ms observations with sparse eligible frames, including abandoned-waiter expiry. Scoped allocation-byte counters are unsupported on this Mono host; calibrated warmed scope observed zero allocation events, not whole-game zero GC. Release Android C# compilation passed again for 19 assemblies. The unchanged combat/rival/HUD shader suites previously passed 144 selected GLES3x/Vulkan programs; final candidate shader/fleet checks remain required.

The production offscreen shader warmup used a layer excluded by the shipped URP renderer. The corrected supported layer passed all nine fresh native draw/pixel cases: actual muzzle, brass and shotgun geometry visible on layer 2, blank on original layer 30, visible again on restored layer 2; shared assets/settings stayed unchanged. The yellow HDR muzzle saturation is explicitly recognized without admitting white, blue, green or magenta as a valid warm-color control.

A valid native ten-car rendering comparison rejected the proposed shared paint palette: both mixed-color and same-color cases increased draw calls from 355 to 367, while SetPass calls fell from 16 to 14. Thirty fresh frames per case and actual visible/hidden image controls established this result. Restore only this task's vehicle palette production changes to the preserved original instanced MPB implementation; that coherent rollback is being prepared. Do not describe the rejected palette as a draw-call improvement or a handset measurement.

Strict rival testing now passes grounded running, slow planted-foot reach/drift, turning/stopping, and 100 completed crouch frames. Actual photographs exposed a separate roughly 16 cm buried-foot presentation on detailed-rig return; native graph/visibility/support tracing is staged before choosing the production fix. The death continuity verifier compared against an unrendered intermediate native pose rather than the preceding displayed pose; its narrow reference correction retains the original strict head/grip/root thresholds and reports both references. Full rival lifecycle acceptance remains pending.

The actual saved-scene lobby test now passes real EventSystem button hit testing but fails its production portrait image with a clear-only render target and native depth-only attachment warnings. A reviewed per-portrait runtime depth-priming scope is staged; it restores the renderer immediately and never edits shared renderer assets or world policy. The real lobby/flight/landing/natural 75-second encounter run has not yet reached gameplay. Weapon-aware final approaches for short-range guns remain staged pending the actual-map trace. Optional actual-world profile draw-call A/B is staged with its own comparability controls and is not a passed result.

Next: apply reviewed portrait and strict rival trace changes with Unity stopped; resolve native failures without weakening controls; finish natural fights, controlled combat/100-buffer admission, final C#/GLES3/Vulkan and exact intended-tree source/CI checks. Preserve unrelated dirty assets and hooks, then publish/merge the validated PR and safely synchronize the same checkout. No physical Snapdragon/Adreno test, zero-stutter claim, whole-frame zero-GC claim, final PR or main merge is established.

## Android frame pacing audit — 11 December 2026

The verified source patch is `3721cae166e9bb50cb90c7a2f5db2c551185b5d7` on [draft PR #186](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/186). The [Hindi audit](https://github.com/sundamunda299-rok/Unity-Game-Aris/blob/2d3f6aece3930020dde663d3117f4552c5c240a5/Docs/ANDROID_FRAME_PACING_AUDIT_20261211_HI.md) records five headless Play Mode routes per revision, two restarts per run, two genuine scene camera images, 1,278 Python tests per revision, release and development Android C# compilation, and 108 passing GLES3x and 108 passing Vulkan programs. All seven applicable CI workflows passed on the report head `2d3f6aece3930020dde663d3117f4552c5c240a5`.

The selected Codespace remains at `7f97857293be0e5fbd36e49c3d18bed3a327d270`. The private preservation comparison matched 38 of 38 original paths. The rendered baseline exceeded its deadline on the available Linux software graphics backends. The paired runtime draw-call capture remains the merge gate. Test evidence and local-change digests remain private.

## Mobile gameplay follow-up in progress — 11 December 2026

Fresh work starts from main `7f97857293be0e5fbd36e49c3d18bed3a327d270`. The existing selected Codespace was resumed through the authorized power flow and verified through Cloudflare terminal control. Initial source status was clean; all 17 existing hooks were recorded for byte/mode preservation. All 2,020 LFS payloads (4,503,726,352 bytes) passed fresh SHA-256/size verification. No worktree or APK build was created. Current local branch is `fix/mobile-encounters-combat-20261211`; source is not yet published or merged.

A new regression reproduced the old encounter director's distant-slot reservation starvation on unchanged runtime. The candidate's native Unity 6000.3.26f1 fixture then passed a 95-second route with original actors, bounded eight-candidate/two-waypoint ticks, progress/deadline checks and three real opening-cohort deaths. First sight-range encounter was 20.619 seconds; surviving second-wave sight-range encounter was 24.637 seconds. This is controlled native fixture evidence, not a universal authored-map or phone guarantee.

Fresh rendered photographs and actual baked vertices exposed a visual calibration defect missed by shared bounding-box approximations: idle visible soles were 0.1174 m above support, and running soles were 0.1358 m above support despite near-zero proxy gap. Vertex-based loading calibration and new strafe/crouch behavior are under native verification; the current candidate is not accepted yet.

The Editor's `GC.GetAllocatedBytesForCurrentThread()` returned zero for deliberate retained allocations and must not support any zero-byte claim, including historical gates that used it alone. A calibrated native `GC.Alloc` event recorder proved four known allocations and zero no-op allocations. Actual lazy buffer admission for 100 isolated actors produced 400 events; candidate prepared first and repeated admissions produced zero events, with 100 distinct sets prepared across 25 loading yields. Separate raw whole-frame GC counters correctly aligned 262,176/524,320-byte pulses with marked frames. Instrumentation is being hardened to retain raw whole-frame values and label unsupported scoped byte counters unavailable.

The first source run passed 102 of 103 command entries; the remaining render-integrity failure is caused by Unity's recorded automatic renderer-asset serialization. Restore only this session's verified import mutations to original hydrated bytes before final source verification. Remaining work: complete native pose/weapon/collision and sustained combat gates, shader-only GLES3/Vulkan compilation, inspect final genuine photographs, restore import mutations and verify preserved hashes, publish/merge the exact validated PR head after CI, and fast-forward the same Codespace. Do not treat this checkpoint or earlier reports as final acceptance.

## Mobile gameplay repair completed — 10 December 2026

[PR #182](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/182) merged the reviewed 72-file source change into `main` as `7f97857293be0e5fbd36e49c3d18bed3a327d270`. Candidate `1fb0f35b007de019d5be69165d47bfbfe379a91c` has tree `4af770c452d13382b517c504ffc3b51b9b027b11`, verified against the locally tested source. All nine applicable PR workflows passed; the dedicated native-source workflow and the mobile native-compile job were skipped by their existing branch conditions. Both feature-push workflows and all 13 main-push workflow runs succeeded. The main Photographer workflow passed its preflight and skipped its conditional photograph job; the actual rendering evidence is the separate Codespace run.

The fixes cover bounded, visibility-aware encounter routing without actor relocation; an evaluated approximately 1.78 m textured TacticalSoldier with seven prewarmed held-gun layouts; actual-travel gait phase, damped turning, reachable foot locks and finite supported corpse presentation; pooled damage/headshot/kill/audio/impact/loot dispatch; and budgeted rig/loot admission and retirement with preallocated >20 ms hitch capture. No interactive house doors/windows, authored scenes/materials/models/settings, packages or CI workflows were changed.

Final-source Unity 6000.3.26f1 gates passed: the real rendered visual7 actor/weapon/run/death test; 298 authored-map acceptance checks across three match lifecycles; and a 25.017 s / 1,420-frame real-scene soak with 100 spawned rivals (72 active at the post-spawn summary, 64 at the end), seven weapon paths and 40 player-damage events. Final source validation passed all 64 workflow-derived entries and 1,278 discovery tests. The controlled encounter fixture on an earlier candidate reached the <=86 m sight band at 20.615 s with the original roster and no teleport. Earlier native core-world, survival/cover, gunplay, rig-pool, health, pooled VFX/audio/loot and hitch-capture gates also passed; preserve their successive-revision scope.

Final Editor frame measurements: tactical P99 16.72949 ms / max 19.3268 ms; scene soak P99 16.741 ms / max 22.018 ms, against a zero-bot baseline max 21.869 ms. Whole-scene soak GC was nonzero (mean 839.2 B, max 30,631 B). Scoped warmed dispatch/capture tests measured 0 bytes; this is not a whole-frame zero-allocation claim. Native shader-only compilation passed 16 impact, 8 HUD and 120 soldier material/pass programs across GLES3x and Vulkan, with 60 distinct ordinary/instanced soldier payload pairs. No Android player/APK build or physical Snapdragon 680 / Adreno 610 performance acceptance was performed.

Actual final photographs were inspected, unedited, under `/tmp/aaris-mobile5-after-7` on the existing host; chat copies are `/tmp/aaris_final_images/three-quarter-held.png` and `running-side.png`. The run capture used a current-frame observer after production LateUpdate, travelled at 4.2 m/s, and had a 0.000246 m support gap; corpse settlement and graph release passed. Raw QA reports/logs remain under `/tmp`.

Preservation: initial tracked/staged/untracked source inventory was empty. Seven known Unity-generated serialization deltas were hash-guarded and restored, not committed. No worktree, stash, reset, clean or force push was used. The same existing checkout is on main at the merge SHA, with a clean status, all 72 intended source hashes matched, and all seven restored serialization hashes matched. All 17 original Git hook byte hashes and lstat modes matched the original inventory after synchronization.

Transport note for future work: the existing repository-scoped SSH remote requires the per-command bridge configuration documented by `Tools/Codespaces/provision_codespace.py::source_remote` (explicit GitHub HostName/HostKeyAlias and the existing owner-only key). A bare remote push lacks that alias configuration; do not rewrite remotes or expose key contents. The original Codespaces post-commit hook forks/reconfigures remotes and renames itself. It was preserved byte-for-byte by creating the reviewed commit with Git plumbing and a guarded ref update; the unchanged LFS pre-push hook ran normally.


## Android signing continuity repair — 10 December 2026

The owner explicitly requested diagnosis and a corrected new APK after the source fetch. [PR #176](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/176) merged as `a57ac26429eb8f8cf54357db86aa446d607c3e97` after the relevant GitHub checks passed. Independent source review and 22 real-key signing tests, five native-scene manifest tests and four frame-pacing preservation tests passed. No player build or emulator result is inferred from these source checks.

The normal build no longer generates a replacement signer under `com.aaris.game`: existing mode requires the matching private key and an explicitly pinned public certificate digest. Explicit isolated-test mode retains one private key/receipt in the source Git directory and derives a separate Aaris Test package ID from its certificate. The shared Unity preprocessor preserves that identity. The owner-only `AARIS APK TEST BUILD` workflow requires final APK verification, Android 13 fresh installation, same-file reinstall, installed-byte equality and coexistence with both historical packages before publication. Keys are not published; persistence is local to the existing host.

Before the host transition, all 2,020 LFS paths passed size/SHA-256 verification, totaling 4,503,726,352 bytes, with zero missing files, pointers, mismatches or unsafe paths. Same-host Unity auth and license checks passed. The pinned Linux Editor was present, but Android Build Support/JDK/SDK/NDK were absent. Required Linux build utilities installed successfully. The original official Android setup and historical APK download/audit were interrupted by the host transition; preserve their original private receipts and do not report them successful.

[Status #173](https://github.com/sundamunda299-rok/Unity-Game-Aris/issues/173), [START #174](https://github.com/sundamunda299-rok/Unity-Game-Aris/issues/174) and the single transition-aware [recovery #175](https://github.com/sundamunda299-rok/Unity-Game-Aris/issues/175) were reconciled. A subsequent fresh heartbeat and completed private terminal command proved the same selected host recovered. No installer or Unity process remained; prior temporary setup/download files were absent, while the persistent Editor, assets, credentials and utilities remained. License status passed again. A later read-only whole-LFS rehash exceeded its 300-second command budget, so that particular repeat is unverified; it did not mutate assets.

The interrupted installer retained about 7.36 GB of official downloads in the small persistent home, leaving about 5.26 GB free there, while the temporary build disk had about 117 GB free. The Android archive was incomplete. Official Unity metadata confirms the Linux module deliberately uses the published .pkg archive; its extension is not an OS mismatch. [PR #177](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/177) merged as `aca427ef28071ad08b32ef04399ac0fa877acddb` after all applicable checks and independent review passed. Setup now scopes the official download cache to the spacious temporary build root and bounds the official installer lock wait, without moving/deleting earlier evidence or blindly resuming stale state. The selected source checkout was safely fast-forwarded to this main SHA, clean, with all 17 existing hook contents/modes preserved.

The first authorized isolated-test attempt, [issue #178](https://github.com/sundamunda299-rok/Unity-Game-Aris/issues/178) / [run 48518869683](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/48518869683), completed official Android installation and JDK/SDK/NDK verification, then stopped before Unity at `APK_SIGNING_PERMISSIONS_UNSAFE`. The real Git directory was group/world writable and no signer existed. After verifying ownership and retaining a private mode journal, the selected workspace ancestors were narrowly hardened without changing their contents or the 17 hooks. The unchanged signer helper then created and reused one private identity successfully: public certificate SHA-256 `681632aae6bdf838e598f0d9d1408956e8c8f2cbf905f66c0066376f72b439b0`, package `com.aaris.game.test.k681632aae6bdf838e598f0d9d1408956e8c8f2cbf905f66c0066376f72b439b0`.

A real inherited default ACL also overrode shell umask for temporary directories/logs. [PR #179](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/179) merged as `0dc849acf700ed5556ea1181993e68febff30ae2` after independent review, applicable GitHub checks and an isolated real-ACL Codespace regression passed. The exact initializer made existing/new task directories owner-private, preserved file bytes/modes/default ACLs and the real roots, and rejected redirected, wrong-type and malformed paths. It does not weaken signing checks or change /tmp. The existing source checkout was fast-forwarded cleanly to this SHA, retaining all 17 hooks.

After reconciling the first terminal failure, the next build was requested exactly once through [issue #180](https://github.com/sundamunda299-rok/Unity-Game-Aris/issues/180). [Run 48521994076](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/48521994076), job `149066852493`, completed successfully at the pinned main source `0dc849acf700ed5556ea1181993e68febff30ae2`. Official toolchain setup, native Unity build, final APK validation, transfer/SHA-256 verification, Android installation/reinstallation and publication all passed. The selected source checkout remained clean at this exact commit; canonical main matches it. The retained test signer directory is mode 0700 and its key/receipt are mode 0600, owned by the same local user and not symbolic links.

The completed build passed the full LFS payload gate in its isolated source snapshot: 2,020 tracked LFS paths, zero pointers, missing files, mismatches or unsafe paths, and `AARIS_LFS_HYDRATED`. Native scene and four-painted-terrain preflights passed, followed by `AARIS_ANDROID_APK_NATIVE_BUILD_PASSED`, `APK_BUILD_SUCCESS_VALID_ZIP`, `APK_INSTALLABILITY_SIGNATURE_MANIFEST_API33_VERIFIED` and `APK_UPLOAD_READY`.

The new [published Aaris Test release](https://github.com/sundamunda299-rok/Unity-Game-Aris/releases/tag/apk-test-48521994076-1) contains `AarisGame.apk` (447,146,329 bytes), version code `20261116`, SHA-256 `6098ad0c557dea0666dfc607fd519c623ad217cd15ed19bbd3ded9e29d262114`. Its public identity matches the pinned source and retained certificate/package above. The release is published as a prerelease, not a draft. The GitHub asset digest matches the Codespace checksum. The three small published assets (`AarisGame.sha256`, `AarisGame.identity.json`, `AarisGame.install-report.json`) were also fetched from their public download URLs and checked against GitHub's exact sizes and SHA-256 digests.

The actual Android API 33 emulator report passed fresh installation, same-APK reinstallation, installed-base.apk byte equality and Unity launcher resolution with primary ABI `arm64-v8a`. Both `com.aaris.game` and `com.aaris.game.installfix` remained installed alongside the new package. Its package, certificate, version, APK size and SHA-256 match the published artifact. Independent final review agreed. The emulator uses ARM64 native translation; `physical_device_tested=false` and `game_runtime_tested=false` remain explicit. This verifies installation, not gameplay, physical-handset acceptance, future-version data migration or universal 16 KiB native-library compatibility.

The exact APK rejected by the owner's phone and its installed-package state still need correlation. Historical emulator tests reproduced an established-package signer conflict, but do not establish this handset's cause. Aaris Test has separate app data; it does not update or migrate an existing game.

## Android Install Fix follow-up, 10 December 2026

The published Install Fix APK was reported rejected on a handset. The [release run](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/48333808042) passed fresh and side-by-side installs on an Android API 35 emulator with ARM64 support. The handset PackageManager failure code is pending. The [selected Codespace start request](https://github.com/sundamunda299-rok/Unity-Game-Aris/issues/172) ended at Shutdown with `AARIS_POWER_QUOTA_OR_BILLING_BLOCKED`. No rebuild or new APK publication took place. Resume diagnosis with the exact install error and restore availability of the selected build host before running the Unity build.

The exact 549,667,436-byte artifact subsequently passed a [fresh Android 13 installation through the Downloads UI](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/48451858778). The Google API 33 emulator exposed ARM64 translation. The unmodified APK passed both a PackageManager control install and a separate tap-to-install from Downloads after uninstalling the emulator control copy. The Downloads copy used the reported duplicate filename and matched the release SHA-256. Android registered `com.aaris.game.installfix` with primary ABI `arm64-v8a`. A separate [manifest and signer audit](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/48450224914) verified v2/v3, ZIP alignment, stored/aligned resources, the standalone package, default testOnly=false, and exported=true on the filtered Unity activity. The earlier handset error remains unresolved. Compare the handset copy's SHA-256 with the release before changing game packaging or signing. These diagnostics used GitHub Actions and did not rebuild the player.

## Android APK install repair checkpoint

The 447,146,157-byte APK of `39c2edfd8305c797af03496c7cde1d0ec81ac9b5` passed checksum verification and installed on a clean Android API 35 emulator with ARM64 support. With the older public release `apk-test-44987106691` installed, the same APK reproduced `INSTALL_FAILED_UPDATE_INCOMPATIBLE` because both packages use `com.aaris.game` with different signing certificates. The generic screenshot alone cannot establish the state of the owner’s handset. Both attempted API 33 emulator images lacked ARM install support.

The selected Codespace has verified a separate-install package `com.aaris.game.installfix` against the immutable Unity payload and recorded SHA-256 `3b2be7faef8dd8efc54eda8ed12be63f7ab39ebb1437761586ecb58fa714655e`. The original APK and any handset data are preserved. [PR #170](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/170) adds checked packaging and actual fresh/side-by-side emulator install gates before GitHub publication. [PR #170](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/170) merged as `df788650d49786dac553650c7d73fd493636751d` and the selected Codespace main checkout matched it cleanly. [Release run 48333808042](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/48333808042) passed fresh and side-by-side installs, retained both package paths, and resolved the Unity launcher on an ARM-capable Android API 35 emulator. The 549,667,436-byte [Install Fix APK](https://github.com/sundamunda299-rok/Unity-Game-Aris/releases/tag/apk-installfix-48333808042-1) is published and its release digest matches the Codespace checksum. The new package has separate saves and physical handset confirmation is still pending.

## Android APK pipeline checkpoint

Cloudflare terminal access was reverified after the selected Codespace returned `Available` via [power run 48296679287](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/48296679287). The checkout was clean at `2e1932f2530205e1700f409297c667712d063eeb` and the Unity license status check succeeded.

[PR #168](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/168) repairs the owner-authenticated APK workflow, the committed launcher scene order and pinned LFS verification. The PR merged into canonical main as `39c2edfd8305c797af03496c7cde1d0ec81ac9b5` after all seven PR workflows passed. The Codespace advanced to that exact clean revision. [APK run 48298823644](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/48298823644) passed official Android toolchain preflight, SHA-256-verified all 2,020 LFS payloads in the isolated build snapshot, and completed the Unity 6000.3.26f1 player build with 15 scenes, four terrain tiles and zero build errors. Codespace `main` and `origin/main` matched the canonical commit and the checkout was clean after the build. The 447,146,157-byte test APK passed APK v2 signature, ZIP CRC, 16 KiB ZIP alignment, manifest, and ARM64/ARMv7 library checks. The SHA-256 verified through transfer and through the public [GitHub Release](https://github.com/sundamunda299-rok/Unity-Game-Aris/releases/tag/apk-test-48298823644-1). Unity recorded six build warnings. Physical Android installation and terrain rendering were not tested.

## Completed 9 December self-healing audit

[PR #166](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/166) merged at `2e1932f2530205e1700f409297c667712d063eeb`. GitHub main, the existing Codespace main, and its origin/main matched the exact merged tree. Git status was clean at both checkpoints. SHA-256 matched for 7,582 files and all 17 existing hooks. The manifest digest was `2c2ae361c57c03f6c62e551cd044928a6202b8a4af6c6e57e9e6f7053774ccd8`.

- Fixed a loot-card tap that could swap a different nearby gun after the card was drawn. The native check reproduced the issue before the fix and passed afterward. Repaired stale verifier assumptions, isolated the old demo prefab script links, and corrected LFS attributes for 11 existing blobs.
- Unity 6000.3.26f1 passed 294 headless and 142 rendered HUD assertions across three matches and two restarts in each suite, 96 core Play Mode assertions, 28 player-action assertions and 16 vehicle assertions. Unity loaded 15 scenes and 138 prefabs with zero missing scripts or unresolved serialized object references.
- The smoke, HUD overlay and combat shader gates compiled 32 Android programs across GLES3x and Vulkan. Five PR workflows and eight workflows on the merged main commit passed. The synced checkout passed Git LFS pointer verification.
- Full-terrain visuals and sustained Snapdragon 680 performance remain for device verification. The Play Mode HUD captures used isolated rendering after the full-scene software render stalled.

## Completed mobile HUD task

[PR #163](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/163) was merged into main at `982a786e3c2b35a3a1586a8e10712e3c70e6349a` from verified candidate `7d45a6b1b2811d8901d3142d94964bffddc3e5a6`. It adds original action pictograms, the upper-left minimap, two direct weapon slots, capped automatic loot, upgrade pickups, protected voluntary drops and local car entry and driving controls. Existing roadside motorcycles are scenery.

Unity 6000.3.26f1 passed 141 native Play Mode assertions each at 1280×720 and 1600×720 with cutout insets. Each run captured the five HUD states and completed two Play Again restarts. Images were reviewed from the isolated rendering run using the game scene and original hatchback. The production Android HUD overlay compiled all four UI clipping combinations on each of GLES3x and Vulkan. All eight applicable GitHub Actions workflows passed. No Android player was built or measured.

The original Codespace checkout fast-forwarded to exactly `982a786e3c2b35a3a1586a8e10712e3c70e6349a`. Its local-change manifest was empty before and after. Both SHA-256 results equal `44136fa355b3678a1146ad16f7e8649e94fb4fc21fe77e8310c060f61caaff8a`.

## Previous full-game audit

The full-game Aaris audit is complete for the validated source scope in [PR #161](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/161). GitHub `main`, Codespace `main` and its `origin/main` resolve to `6faabb0ce679938d39dfc5ac8ee6b72d89ee76d1`. The verified Git tree is `ae437c4829d40a116f1b8bf18335392de52dd2bb`. The existing checkout is clean and the 7,577 unchanged source files and all 17 Git hooks matched their baseline hashes.

- Fixed grenade cancellation, safe-zone damage and terrain alignment, and the flight telemetry and stick. Unity 6000.3.26f1 passed 293 headless Play Mode checks across three matches and two Play Again transitions. The separate 20:9 isolated presentation run passed 115 checks with 12 native GameView captures.
- Passed 1,276 Python tests, 18 standalone C# runners, seven applicable PR workflows, and ten applicable main push workflows. Unity compiled 112 Android shader variants across GLES3x and Vulkan. The APK workflow was skipped.
- Pending evidence includes continuous full-world rendering, the supplemental offscreen supply-smoke and landed pose captures, and physical Snapdragon 680 / Adreno 610 performance and touch checks. Preserve those limits in later reporting. [Hindi audit](https://github.com/sundamunda299-rok/Unity-Game-Aris/blob/6faabb0ce679938d39dfc5ac8ee6b72d89ee76d1/Docs/QA/2026-12-09-full-game-discovery-audit-hi.md)

## Previous map and HUD audit

Completed the map, mobile HUD and gameplay audit in [PR #160](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/160). Canonical `main`, the existing Codespace checkout at `/workspaces/Unity-Game-Aris`, and its `origin/main` all resolved to `099076287d52afc9b35b01b23f9b8cadf1f4ec47`. The fast-forward preserved the checkout's detached mode. Tree `ac6427613fb70f714f1ad4eeeec133e0d8d60b93` matches the reviewed PR tip `7bcf0af0174130188de058d25a9a5fa8a3f1c3bb`. The before and after preservation manifests contained zero modified, staged or untracked source paths and had identical SHA-256 digests.

- Unity 6000.3.26f1 verified `41dd5eb447bafb389fa10e0462e8970f4286616f` with 308 full headless and 90 focused native checks. Both 1280 × 720 and 1600 × 720 GameView runs passed 114 checks and produced 12 PNGs each. Native gates completed two Play Again transitions and verified a fresh HUD, touch, markers and audio with the island atlas already available.
- The exact PR tip passed all 12 applicable GitHub workflows. Unity compiled four GLES3x and four Vulkan overlay shader variants with zero shader warnings or errors.
- The native captures, logs and manifests remain under `/tmp/aaris-map-hud-audit/`. The rendered checks used isolated presentation mode. Full-island rendering and Snapdragon 680 / Adreno 610 player performance and physical cutout measurements remain open. [QA report](https://github.com/sundamunda299-rok/Unity-Game-Aris/blob/099076287d52afc9b35b01b23f9b8cadf1f4ec47/Docs/QA/2026-12-09-map-hud-gameplay-audit.md)

## Previous tactical match upgrade

Completed the tactical match upgrade in [PR #158](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/158). Canonical `main` and the existing clean Codespace at `/workspaces/Unity-Game-Aris` both resolved to `a27f67da1cdacbefe048d0b95ee9daf8177a3da9`. The checked-out tree `38545e78cbb0c996e6fb80a9cf043638ccec69a7` matches verified PR head `8674305c2c1d98599523e5c724c9fcd7373421c9`.

- Updated compound and airdrop pacing, the terrain minimap and directional sound/damage HUD, wall contact and throwable prediction, compound economy, drop controls and results. The two actual match restarts verified clean tactical state.
- Unity 6000.3.26f1 passed 288 Linux headless Play Mode checks and 92 Linux rendered Play Mode checks. The controlled 45-second sample with 100 rivals measured director P95 of 0.020 ms. Ten thousand warmed sound publications allocated 0 managed bytes.
- All 14 native captures passed. The supply smoke at an isolated 400 metres rendered 146 foreground pixels. Unity's Android shader compilers produced four GLES3x binaries and four Vulkan binaries. All six applicable GitHub Actions workflows passed. The older branch-filtered native workflow was skipped.
- Native evidence remains under `/tmp` in the Codespace. Handset FPS, GPU time and peak RAM await device profiling.

## Previous task

Completed the owner's vehicle realism upgrade. [PR #157](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/157) merged into canonical `main` as `49b12e40fcc3552e54931fadf00651c0f0b7f52c`. The existing Codespace was fast-forwarded to the same revision and verified clean.

## Vehicle realism checkpoint — 2026-12-08

- Completed two reviewed visual passes on all four car models and the road bike. Unity 6000.3.26f1 rendered 45 final comparison views in the saved island daylight and two full-island hero photographs. All five factories used their authored models. Every car settled on four wheel contacts, and the native runs recorded zero errors.
- Passed 15 focused source checks, the production material and runtime integration checks on the selected Codespace, and native saved LOD dependency validation. Unity compiled 40 GLES3x and 40 Vulkan shader programs with zero reported warnings or errors. No handset frame-time measurement was performed.
- Five GitHub PR workflows had passed at merge. The remaining three were running, with their production material and runtime checks verified separately on the same candidate in the Codespace.
- The two final photographs were delivered privately. Temporary captures and import-recovery files stayed outside tracked source. The live checkout and canonical `main` were verified at the same merge revision.

## Source download checkpoint — 2026-12-07

The owner requested the complete latest canonical main commit, including every Git LFS asset, in the existing project checkout.

- Verified canonical repository: `sundamunda299-rok/Unity-Game-Aris`.
- Verified commit: `42f8de77ae08ef0103cbaaa4752b00491982e464`. Canonical `main` still matched this commit at the final check.
- All **7,576 tracked files** were accounted for.
- **2,020 LFS files** passed their pointer-declared size and SHA256 checks, totaling **4,503,726,352 bytes** in the working tree.
- All **1,904 unique LFS objects** were downloaded, totaling **4,336,803,732 bytes**.
- **5,556 ordinary Git files** matched their committed blob hashes, sizes and executable modes, totaling **157,756,305 bytes**.
- Missing files, unexpanded LFS pointers and integrity mismatches: **zero**.
- Final HEAD and index matched the verified commit. Git connectivity checks passed, and the checkout had no tracked or untracked changes.
- All **15 pre-existing Git hooks** retained their exact content/mode/link identity. Git LFS added only its standard `post-checkout` and `pre-push` hooks; both contents matched the official templates.
- The previous setup receipt retained its original pinned revision. This latest-main task has a separate completion record. Existing work was preserved, and no additional checkout or worktree was created.

This checkpoint certifies repository source and asset completeness. No Unity project import, gameplay validation or APK build was performed.

## Earlier controller checkpoint

On 2026-12-07 PR #155 merged as 42f8de77ae08ef0103cbaaa4752b00491982e464. The Termux release pins 33cf0f5224305eddd420ca7fc82182b75e4ed8ea. Both GitHub PR checks passed. A blank-home test verified delivery of GitHub instructions and handoff notes, and a controller regression verified terminal-first ordering. Setup progress and the selected account stay in the private Termux journal.

On the selected host, the prior signed bootstrap run reached the prepared stage. The active registry had yet to change when these checks finished. Specifically, the selected host reached GitHub Codespaces Available. The signed workflow verified its local startup files and prepared the candidate agent. That run did not establish completed Cloudflare terminal control.

## Next action

Continue project work from the verified revision above. Preserve the completed asset cache. The older private setup operation remains pinned to its original revision; retain its history and use the supported checkpoint flow for any later resume instead of retargeting that receipt in place.

## Recording later work

At each task checkpoint, commit the current task, completed work, applicable Git revision and next action to this file on the state branch. Keep credentials, uncommitted private work and raw session output in their authorized private storage.

## Adreno 610 performance audit, 2026-12-11

Baseline source is `7f97857293be0e5fbd36e49c3d18bed3a327d270`. The selected Codespace completed a Cloudflare terminal command. An isolated source export verified 2,020 LFS assets by SHA-256. Unity `6000.3.26f1` completed the baseline combat soak and the headless tactical acceptance run.

Candidate branch `fix/adreno610-render-and-physics-budget` has code commit `e7c79a7c83f896348ef9e347aa025e8c8511f6a4` and report head `1d1e7033c1a88b6d5414fb881b603cee1d4eb9dd`. [Draft PR #185](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/185) applies a reversible Adreno 610 render policy, separates urgent vehicle support from scheduled cover sweeps, and exposes capture counters. The [Hindi performance report](https://github.com/sundamunda299-rok/Unity-Game-Aris/blob/1d1e7033c1a88b6d5414fb881b603cee1d4eb9dd/Docs/ANDROID_ADRENO_610_PERFORMANCE_20261211.md) contains baseline and candidate CPU, GC, memory, and paired visible-gameplay camera counters for compound, forest, road, driving, and a match that spawned 100 rivals.

On both revisions, the pinned native Editor completed the 100-rival stress workload and two match restarts. The candidate passed current-head GitHub workflows, Python tests, native vehicle and scoped render-profile QA, and 370 verified Android GLES3x/Vulkan shader programs across selected suites, including 80 for the production vehicle fleet. The official Android Build Support module was staged in an isolated Editor for the original rival, HUD, smoke and fleet checks. Two actual Edit Mode views showed the district and its road with the new profile. The native paired render counters are single-frame Unity OpenGL software-renderer captures. Sustained rendered frame timings and the source of the elevated compound allocation peak remain unresolved. PR #185 remains draft, with main merge and Codespace synchronization pending. The selected original checkout still matches the baseline and all 38 preserved local file identities.

## 2026-12-12 — Rival motion, encounter timing and performance, draft PR #192

Base e2ce41042beb90c323a8d1534933fedc2ca702a9. Runtime 86d7a778c28d1502a1492811673088c2fd98c3ae. Head edb7f6b77aa2d0561f8766bddf07bad782740979 updates the conflicting fixed approach-distance test reproduced on main, with independent staging, contact and negative controls. The selected live checkout had unrelated changes and was left intact. Temporary Unity verification used isolated copies.

Five CI workflows passed and a branch gate skipped. Android managed script compilation, shader checks, pooled audio, encounter movement, contact and full three-match tactical acceptance passed (298 checks, 100 rivals, two restarts). Controlled motion and offline mix reviewed. Residual reversal lean, incomplete full-map video and timing spikes remain. Four short sequential headless runs had candidate P99 16.769–16.772 ms and max 17.687–20.007 ms. Candidate peak GC was higher in both comparisons. A separate loaded sample reached 152.609 ms on a kill/loot frame. The Editor logged SearchDatabase indexing errors. See PR for scope and measurements. Do not certify or merge until full combat video, spike profiling, physical Snapdragon 680 GLES3/Vulkan checks and required CI are complete. No main synchronization yet.
