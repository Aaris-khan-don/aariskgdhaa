# Unity-Game-Aris handoff

## Current task

[PR #163](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/163) introduces original pictograms, the upper-left minimap, two direct weapon slots, automatic loot rules, protected voluntary drops and contextual controls for the existing cars. Candidate head is `355f50a74bbe2641d36275b19d37a3ae44795857` and eight applicable CI workflows pass. Native Unity 6000.3.26f1 compiled four GLES3x and four Vulkan overlay variants. There was no player build.

Native Play Mode at 1280×720 reached all five HUD snapshots after fixing the ejected casing error on weapon replacement. The 1600×720 run reached the foot HUD and failed its manual swap assertion. The prior 1280×720 run also encountered a Unity artifact read error for an existing airfield texture on Play Again. The source image matches its immutable LFS hash and loaded all 11 mips in a fresh standalone Editor import. The selected Codespace is rebuilding the disposable project cache and retesting both dimensions with deferred screenshot capture.

The original checkout was confirmed clean at `6faabb0ce679938d39dfc5ac8ee6b72d89ee76d1`. Keep the PR unmerged pending the requested native reviews. Compare the local-change snapshot before and after a safe fast-forward once the PR merges.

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
