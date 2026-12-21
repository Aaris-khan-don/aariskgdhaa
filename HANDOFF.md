## 2026-12-21 — Rival cover during combat

[PR #437](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/437) merged as 95d5dfa2880a21c14b8284494fa95aaf271cd64b from aa88a76eec08fcd6b045e05e6fcc03faba91ff2d on ed00ac09f48fa3e55ddfd9f66c5440545c0f94e6 after integrating #438. Defer the self hierarchy check until the cover option can win. Read the ground collider and rigidbody once per eligible hit. Preserve the 24/128 fallback, original index tie break, floor checks and reservations.

Remote main and the clean detached Codespace match the tested tree and merged revision, with 2,020 hydrated LFS paths. The collider job passed after retrying an upstream package index HTTP 403. The same production probe passed 3,375 checks locally along with 13 grid tests.

Both new checks exposed the old repeated reads or early hierarchy walk. 259 focused tests and 6 physics integration checks passed. Unity 6000.3.26f1 Roslyn compiled 119 scripts with Android and Editor response files (three unrelated Editor warnings). Isolated script project RunCover passed 70 native checks on the combined revision. No GC.Alloc events recorded for 100 warmed dense queries, byte counter unavailable. Five PR workflows and two push workflows passed. Branch-specific gunplay gate skipped.

Before integrating #438, 10,000 synthetic Mono comparisons matched destination, expiry and probe trace. Hierarchy calls fell from 306960 to 25927. In isolated Unity Editor A/B runs (250 warmups + 2000 alternating pairs per layout, 70 short decoys plus 44 extra walls), median search time in microseconds was 57.7 to 53.8 and 83.7 to 74.3. No consistent tail improvement. Without extra walls median was roughly flat. No handset, PlayMode or full-frame result. Next measure rival self-hit line-of-sight fallback after the first hit is a child, and look for Android traces of dense combat and forest turns with and without recording.

## 2026-12-21 — Rival hearing and blocked shots

[PR #436](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/436) merged as 2d73f34383b30f6402e44b45225cc59490b36dd4 from 27378e536f890e81d1e94da059e3f4a844af5d8d on ec5348bfcce684c23e18ae12ecb89c140bfe3841. Verified remote main and the clean detached Codespace at that SHA, with 2,020 hydrated LFS paths.

ReportPlayerNoise now checks distance before accessing Unity objects. HearPlayer retains the health check. TryFindVisibleRivalAlternative rejects distant dormant candidates before Unity checks and reads the candidate Transform once for ranking. 259 focused Python tests passed. Five GitHub workflows passed, one branch-specific gate skipped. Compiled 119 runtime sources with Unity Roslyn and saved Android and Editor response files. Three unused-field Editor warnings outside the change.

Extracted old/new C# methods on Mono with stand-in actors gave identical ordered hearing responses in 1,000 seeded 100-slot layouts per radius (paired events at the same timestamp). IsAlive calls went from 126,764 to 2,160 for sprint and 77,597 to 17,564 for firing. In 2,000 blocked-shot layouts with simulated sight, identical outcomes, Transform getter calls went from 125,290 to 67,502. No handset, PlayMode or frame-time result. Next check simultaneous cover queries triggered by loud gunfire in crowded towns, and profile p95/p99 on Android with and without recording.

## 2026-12-21 — Uneven Android frames and scoped grass work

[PR #435](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/435) merged as ec5348bfcce684c23e18ae12ecb89c140bfe3841 from 99cfa79feeadb6cc1d8f651107f724d0f434cf8a on d66486700732495074fdf6b9cd224db62935c661. The existing detached Codespace fast-forwarded to the same revision as origin/main, with a clean Git status and 2,020 hydrated LFS paths.

- Ground pressure now recognizes recurring minority stalls over four windows. Existing timing vetoes, gradual recovery and the extra dwell under the installed ground profile protect image quality. Two successive speculative starts followed by separate stall onsets trigger a six-frame spacing rule. Required loads and due work bypass it.
- Scoped grass keeps up to 57 distant patches on the current island without expanding the matrix buffer. A full 13 × 13 near square stays resident. Small 12 m patches retain the full 15 × 15 near grid with one scope slot.
- All seven PR workflows passed. Mobile diagnostics passed 349,896 fixture assertions and 740 visual policy checks. Streaming passed 43,984 Android checks and 606 each on the desktop and Editor paths. In the repeated triple-interval simulation, speculative starts per 240 frames fell from 81 to 41. A separate 720-run jitter replay selected relief for all 360 slower traces, none of the 360 controls and recovered in all cases.
- Unity 6000.3.26f1 passed native diagnostics and both 30 and 60 Hz fixed-step forest drops with firing, release and zero camera jumps. Android-defined runtime code compiled against Editor references. The four-tile sweep retained 158,998 tufts in 955 batches over 256 views, with zero measured managed bytes. All 74 vegetation images matched byte for byte. In 128 slow scoped views the cache reused 168,878 of 281,569 root transforms with identical submission counts against cold replay. All ten GLES3x and Vulkan grass shader cases compiled.
- In the Linux software GLCore comparison, four matched views (including both forest turns) recorded 60,132,064 fragment invocations at the regular profile and 47,056,096 at compact with a reduced target, down 21.75% in aggregate. Compact alone at equal resolution reduced submitted primitives by 14.80% across these views. The five-view probe stalled in the software renderer at the elevated camera. An alternate vector-width run crashed. Retried with isolated settings and excluded the incomplete camera from totals. These counters do not measure device FPS.

Next, measure p95 and p99 frame intervals, sustained FPS, power and recording overhead on a physical Android device during landing, forest sweeps and prolonged scope use. No APK or release was requested or produced.

## 2026-12-21 — Sprint tree detail, scope workload and Pine B

[PR #427](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/427) merged as d66486700732495074fdf6b9cd224db62935c661 from 86512506933df1b690afae0fb6fa7a911e8464f4 on 0a6043b78d9ce80d232d2e0f29989a2a2211089c. The selected detached checkout fast-forwarded cleanly. HEAD, origin/main and canonical main matched. Verified tree 0c8e51835a7080c716c7fc4a8daa3e642ec6e9b5 and all 2,020 LFS digests. Nine PR workflows succeeded, one photo workflow for a different branch skipped. All eleven main push workflows succeeded after retrying a transient package repository 403 in the photographer preflight. Its conditional photograph job skipped.

Sprint-only compensation follows the current lens and composes with existing pressure compensation. The nearby grass cache survives turns while out-of-view rows and boundary tufts are rejected. Collapsed billboard faces skip lighting work. The diagnostics suite recorded 345,788 assertions including 3,872 sprint samples. Android-defined development and release C# compiled against imported references.

The mobile distant billboard now has a neutral-by-default foliage gain. Only Pine B opts in. Applying the same tint to the whole material hurt the full lighting path, so that experiment was discarded.

### Verification
- In Unity 6000.3.26f1, four tiles retained 179,962 roots. Over the same 256 warmed views including 88 scoped views, grass submissions fell from 169,250 to 158,998 and batches from 1,006 to 955. Scoped rows skipped 71,428 of 94,371 patch visits. Both callbacks allocated zero managed bytes in this sample. All 74 reference JPEGs matched byte for byte.
- The 512-camera conservative coverage fixture kept all 45,892 protected near patches and 43,272 potentially visible boxes. There were 10,911 real-root grazing checks.
- A controlled GLCore comparison (mobile lighting defines, fixed wind and foreground mask, Pine B, 16 azimuths by three sun directions) reduced mean absolute differences of per-view foreground RGB channel means from 11.414 to 5.906 out of 255 for LOD0 vs billboard (48/48 improved), and 9.941 to 5.187 for LOD2 vs billboard (43/48 improved, worst regression 2.805). The 96 mobile mesh PNGs and 144 desktop control PNGs were identical. Silhouette differences remain.
- All 216 SpeedTree variant requests compiled across GLCore, GLES3x and Vulkan, plus 10 Android grass variants. An initial Editor session faulted during cleanup after reporting PASS. A fresh run on the final shader exited 0 without compiler warnings or errors.
- Both headless forest routes at fixed 30 and 60 Hz recorded zero camera jumps, a shot and release. Scripted routes and Editor renders cannot establish device frame rate, thermal drift or recording cost. No APK build or release.

Next, check rolling frame time on a handset through a sustained forest route, ADS, landing, and recording. Inspect Pine B at the five weaker mid-to-billboard transitions under the highest sun before further tuning.

## 2026-12-21 — Mobile foliage, repeating frame dips and pre-hitch capture

[PR #424](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/424) merged as 0a6043b78d9ce80d232d2e0f29989a2a2211089c from dd0eec85b99e474627a377cff85f2c3fa42d0d7b on 1fe722cf9d27bc25031cfd36291614b70d186ecd. The existing detached checkout fast-forwarded cleanly. Its HEAD, origin/main and canonical main matched. Verified tree 3192136737ba7965d123b499d02993e08e4775fc, all 16 changed files and 2,020 hydrated LFS digests. Ten PR workflows passed, one branch-specific gunplay gate skipped and all 13 main push workflows passed.

Added a rolling eight-window slow-time vote alongside sustained pressure, deterministic grass thinning at fixed height, conservative scope culling out to 260 m, reduced redundant tree faces, mobile distant leaf lighting and an opt-in 30-frame lead-in to the worst captured interval. The new context CSV records CPU section times. It cannot measure GPU pass times.

All 43 local suites passed including 1,800 cadence cases, 341,844 diagnostics assertions and 740 visual policy checks. Android-defined release and development C# compiled with the imported Editor references. Unity 6000.3.26f1 compiled 216 SpeedTree and 36 terrain variant requests across GLCore, GLES3x and Vulkan plus 10 Android grass variants. Four tiles retained 179,962 roots. The warmed submit callback allocated zero managed bytes over 256 camera samples including 88 zoomed views. Controlled readbacks passed at 140, 220 and 275 m. The 3,000-interval recorder test passed.

In controlled GLCore draws with mobile lighting switches, the mean absolute difference in foreground RGB channel means between near and billboard levels decreased from 18.28 to 9.11 out of 255 across six trees. Five improved, Pine B got worse. The compact-HUD headless fixture spawned all 100 rivals. All 10,800 loaded rows over 180 s had the director enabled. It observed 180 shots and 93 damage popups. The fixture replenishes player health. Unity exited 0, and the PASS report and raw CSV were independently verified after a shell failure. Raw GC averaged 158.9 B/frame.

Pending a real handset build and trace, compare forest turns and Pine B at multiple light angles, scope transitions, missed presents, thermal drift and GPU cost on GLES3 and Vulkan. The Editor results cannot establish Android FPS. No APK build or release was requested or started.

## 2026-12-21 — Painted vegetation, camera replacement and resolution stability

[PR #421](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/421) merged as 1fe722cf9d27bc25031cfd36291614b70d186ecd from b6a2071d28f5eb5d7c89e9f58643f2fcf877d113 on a072778016dc4f99e96064edb2c41075873f827d. The selected checkout fast-forwarded cleanly. HEAD, origin/main and canonical main matched the reviewed tree 234547ffdba6ec9e9d4f44b3b063434ceac8ab43. All 13 changed files matched. Eight PR, two branch push and eleven main push workflows succeeded.

Six plant palettes fit the original six-byte root and 48-vertex budget. Bare twigs retain gaps and brown stems. Wind cutoff no longer turns the whole canopy toward the sky. A retired camera releases its building exclusions. The first flight budget can find terrain tiles without instancing. A corrupt CPU timer can no longer vote for a GPU-driven resolution drop.

Unity 6000.3.26f1 software GLCore compared 12 plants from three directions at equal framing, 15 m and 45 m. The average absolute difference between the foreground mean RGB channels fell from 15.43 to 8.27 out of 255. Thirty-two of 36 pairs improved. A camera replacement test at 850 m recovered 1,040 foreground pixels after disabling or destroying the previous camera. The final seven-plant sweep, scope and turns passed. The new red bush fixture uses one plant per cell after a dense four-per-cell software rendering run stalled. Four island tiles produced 179,962 roots and 256 warmed submissions allocated zero managed bytes.

The headless 30 and 60 Hz forest routes passed with zero reported camera jumps and an unrelated Editor QuickSearch startup exception. Android-defined release and development C# compilation passed. The merged checkout passed 337,519 diagnostics assertions, 740 visual policy checks, 56 fallback checks, mobile hot paths, foliage and 57 unit tests. No APK was requested or built.

Pending handset validation includes recording through landing and fast turns, watching dense red foliage and the four less consistent colour pairs, and profiling the extra canopy vertex math. These Editor results do not establish device FPS or invisible changes in every lighting condition.

## 2026-12-21 — District visibility and building transitions

[PR #418](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/418) merged as a072778016dc4f99e96064edb2c41075873f827d from ba3d172e6b3b5683ec6ffe8ad6dfcf45b1629b58 on 33bf1518ce28ef7544f6226852d52295ea9aad86. The selected checkout fast-forwarded cleanly. HEAD, origin/main and canonical main matched the tested tree 3cf2210d47feb133ab987728b4117fa3c05671e9. All 23 files matched. Eight PR checks, one branch push and eleven main push workflows passed.

The Android wide ground view keeps building silhouettes inside the final URP camera frustum and a 64 m margin during pressure. The 760/680 m exclusion and return thresholds still apply outside it. All 94 buildings in the 13 detail scenes use reversible screen-size transitions centered on the two previous boundaries. The last mesh remains eligible until retirement. The weathered shader applies the same coverage rule in its four passes. The residential authoring tool and map validation preserve the profiles.

An isolated Unity 6000.3.26f1 GLCore check opened the four terrain tiles and 13 details. No in-frustum exclusions in four turn views. Two seven-step sweeps of one ValleySettlement house retained coverage. A separate ground-level approach to Southeast Lighthouse compared 840, 780, 720 and 650 m views under the two policies against unrestricted visibility. All four guarded PNGs matched their references byte for byte. The previous distance-only rule differed at 780 m. Tested Android release and development defines and Editor reference compilation. The merged copy passed 53 fallback checks, 337,513 diagnostics assertions, 740 visual policy checks and focused scene checks.

Open views and transition bands can cost extra draws. Android GPU time, sustained heat and motion on a real phone still need measurement. No APK or release. Recheck current main and the selected checkout before further work.

## 2026-12-21 — Android memory threshold and delayed samples

[PR #417](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/417) merged as 33bf1518ce28ef7544f6226852d52295ea9aad86 from 85556bc22c56bac5bd112ac4dbd9c59d7dcc4588 on ff611be4578787644ada32290de0e34511e95bd7. The selected checkout fast-forwarded to that exact SHA. Local HEAD, origin/main and canonical main agreed. The working tree was clean and the nine files from #415 through #417 matched the tested versions. Two PR, one branch push and four main push workflows passed.

When the OS reports zero threshold, the absolute 128 MiB floor still identifies pressure. A higher value with no usable threshold is inconclusive. The sampler reports an outstanding request after 30 seconds and distinguishes stale replies from API failures. It retains one outstanding request across match resets. It does not cancel Android system calls or start a parallel replacement.

The added cases reproduced on the previous source. The updated sampler passed 20,144 assertions in each of 12 controlled runs and again after merging. The final checkout also passed all four scene fixtures, 61 reclamation checks, the shared admission suite, 337,513 diagnostics checks, 740 visual policy checks, and targeted source and frame-callback checks. This does not establish native Editor or handset behavior. No APK, build configuration or release changes. Use the current main and recheck local changes before further work.

## 2026-12-21 — Mobile shadow restoration and crouch interpolation

[PR #416](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/416) merged as ff611be4578787644ada32290de0e34511e95bd7 from e3f2a538be0a3eff5e11045101fa36adb06839be on 8706a0427142b9b2a882cb92a29f060d461840bc. The selected checkout was fast-forwarded. Local HEAD, origin/main and canonical main matched, and all nine files from #415 and #416 matched the tested sources. The working tree was clean. Three PR, one branch push and five main push workflows passed.

Copies of the Adreno 610 profile share one restoration. A light can be restored after pipeline destruction. Fully baked lights are skipped and equal-intensity fallback selection has a stable order within the scene. Exact caps protect later small adjustments. A third party rewriting an identical value still cannot be distinguished by reading that value. ALS interpolation now handles tiny rates, large opposing endpoints and complete steps. Authored stance timings are unchanged.

The controlled visual fixture reproduced nine failures before the change. The expanded suite passed 740 checks and the diagnostics replay passed 337,513 assertions. The merged checkout also passed four scene variants, memory, reclamation, shared admission, texture IO, overlay, crouch integration and mobile hotpath checks. Native Unity rendering, camera-specific light selection, live poses and Android frame times were not measured. No assets, packages or build configuration were changed. Recheck canonical main and the selected checkout for follow-up work.

## 2026-12-21 — District residency and Android pressure

[PR #415](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/415) merged as 8706a0427142b9b2a882cb92a29f060d461840bc from 13d16d43d70874b96c513454765e99c1f3f8a2d7 on cf2d1b0c26822b7cf5708d2cdc787c9801ed8554. The selected checkout fast-forwarded to that exact commit with a clean working tree. All five source and test files matched the tested copies. Four PR workflows, two branch push workflows and six main push workflows passed.

The streamer keeps unretired districts in its optional budget, retires stale offscreen camera detail under memory pressure and rejects interrupted activation measurements. Timing excludes failure logging and the pre-unload check requires explicit ownership. Android memory samples use their original start time and reject malformed negative thresholds unless low memory is explicit.

The four C# scene fixtures passed 164,854, 164,723, 164,779 and 164,712 assertions for Android with Unity 6 staging, desktop with staging, Android and Editor policy. Also passed 20,118 memory checks, 61 reclamation checks, shared admission replays and focused source tests. Controlled API substitutes only. Native scene behavior and handset memory and frame times remain unmeasured. No assets, APK or release changes. Recheck current main before subsequent work.

## 2026-12-21 — Verified single camera pose per shot and scoped drag

[PR #414](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/414) merged as cf2d1b0c26822b7cf5708d2cdc787c9801ed8554 from f81c676c364f12969b739b9f25637694ec55e853 on 87447862b816039938a5bbb1a0e9992cdf296a85. Supersedes the pending #414 verification below. Clean selected checkout fast-forwarded, both changed files matched the tested copy byte for byte, HEAD, origin/main and canonical main matched. Tree dbe5d4c6b5f1f1cb69167fbacf9ee885e68bf3b1. Three PR, one branch and five main workflows passed. Native gunplay workflow skipped by its branch filter.

An accepted shot shares the camera pose and shooter transform across pellets. Temporary controlled C# comparison of extracted firing logic recorded identical ray data, tracer endpoints, damage contacts, pellet sequence and random state in 6,000 single and 6,000 eight-pellet discharges with alternating aim assist and five cover configurations. Instrumented pose reads fell from 168,000 to 36,000 for the eight-pellet group. No cross-frame caching. Android release, development and Editor reference compilation passed, with three existing Editor field warnings. Passed 289 source tests plus runtime, physics hit buffers, streaming, mobile diagnostics, tree clearance, foliage, leaf motion and hotpath checks. Merged checkout passed 118 tests and 6,126 hit buffer checks.

Controlled replay of merged motor and lens methods passed 3,072 swipe sequences across eight directions, four screen heights, 15/30/60/120 Hz, hip and 2x/4x/6x lens transitions, Fire drag, resting or moving second finger and same-frame ownership transfer. Sensitivity unchanged. Synthetic inputs, math and hit backends only. Device touch feel, native physics and frame traces near trees during turns, landing, travel and firing remain unverified. No APK or release. Recheck latest main and current work before any further fix.

## 2026-12-21 — Pending verification for one pose per discharge

Continue [PR #414](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/414) on perf/snapshot-shot-pose-8744786. The reviewed head is f81c676c364f12969b739b9f25637694ec55e853 on 87447862b816039938a5bbb1a0e9992cdf296a85, candidate tree dbe5d4c6b5f1f1cb69167fbacf9ee885e68bf3b1. It is open and has not been synchronized to the selected checkout. Reuse the existing PR and recheck main, owner instructions, selection, active queue, local change state and head before continuing.

The existing eight-pellet shotgun looked up camera position and both spread axes per pellet. Read these values once per accepted discharge and reuse the shooter transform and barrel forward direction. Retain the per-pellet spread draws, owner filtering, assisted shot direction, physical muzzle queries and damage rules. No cross-frame pose cache or sensitivity changes.

The exact two-file diff matched an isolated GitHub source copy. Passed 102 Python source tests, the PR weapon, map explorer and mobile gameplay checks and branch sync. The branch-specific native gunplay workflow skipped. No Android or Editor reference compile of this gun change, gameplay replay, device timings, APK or release.

The selected terminal remained unavailable during the provider request limit. Preserve the selection and expired queue entries. After service recovers, follow the power guide and verify a fresh heartbeat and bounded pwd. Compile and validate the same candidate on an isolated copy, compare single and eight-pellet behavior across controlled cover and aim cases, then finish the guarded merge, fast-forward and verify when safe.

## 2026-12-21 — Camera obstruction checks while driving and descending

[PR #410](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/410) merged as 87447862b816039938a5bbb1a0e9992cdf296a85 from d19ce50c1f0503385f39ad2c0bcf4ff8e972b257 on 7c548574a492247f847451bc1672ad1d84aeb7b0. Clean selected checkout fast-forwarded and all five files matched byte for byte. HEAD, origin/main and canonical main aligned at the tested tree 597f3baba333c88934cf829f0b96db2c004db116. Two branch, four PR and eight main workflows passed.

Query the existing 128-slot vehicle camera buffer directly, retaining complete fallback on saturation. Both vehicle and airborne cameras reject hits that cannot reduce clearance before collider resolution and stop after an external contact fully compresses the arm. Keep player, aircraft and vehicle exclusions and both wall gaps. Updated source contracts including the full-buffer boundary.

Two temporary C# replays used production sweep logic with 0–350 controlled contacts. For 30,000 cases each, recorded position and spring state matched byte for byte. Vehicle nonalloc sweeps went from 51,000 to 30,000, with 10,500 full queries unchanged. Descent collider reads went from 6,862,397 to 601,335. Separate hip-fire travel checks passed in 384 cases with four screen heights, simulated 15–120 Hz and controlled look and fire ownership. No sensitivity change.

Passed 208 Python tests, Android release and development and Editor reference compilation (three existing Editor warnings), driving, HUD, runtime, physics buffers, streaming, diagnostics, tree clearance, foliage and hotpath checks. Merged checkout passed 87 focused tests plus vehicle hardening and physics probes. Synthetic work counts only. Native camera behavior and device frame times during canopy turns, travel, landing and combat still need on-device traces. No APK or release.

## 2026-12-21 — Bound airborne height and landing queries

[PR #409](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/409) merged as 7c548574a492247f847451bc1672ad1d84aeb7b0 from d64d61fea2e8facb0b914a2f8b4706814cfe77e7 on 5f2b1e77dad1c22a4a90af2b9429987e5d244fd7. Recompiled and retested with #408 before publication. Clean selected checkout fast-forwarded and all three files matched byte for byte. HEAD, origin/main and canonical main matched the tested tree 67bb9c1e288d9c01b0cffe998aade394c709d36e. Two branch, five PR and seven main workflows passed.

Limit the airborne support ray to the highest sampled terrain or sea surface with the existing origin lift and 5 cm margin. Do not lengthen short landing probes. At zero ALT skip the cast. Filter hits by point and normal before resolving colliders, retaining roof and bridge candidates, self exclusion and buffer fallback. Added three production C# helper checks. No swipe sensitivity or firing behavior change.

Temporary C# differential runs exercised the production altitude calculation and ray buffer with controlled geometry. 60,000 mixed cases included zero altitude, negative clearance, seams, null and self hits, slopes and saturation. Ray calls including retries went from 60,238 to 36,042. In another 60,000 cases all above ground with 0–7 hits, both issued 60,000 calls and collider reads went from 323,481 to 47,055. Results matched byte for byte in both sets and matched an independent maximum-floor reference in the second.

Passed 205 Python tests, C# Android release, development and Editor reference compile (three existing Editor warnings), streaming, HUD, diagnostics, tree clearance, leaf motion, mobile foliage and mobile hotpaths. Reran 853,527 runtime checks and 77 focused tests after merge. These are controlled work counts. Device frame timing, native PhysX and real map feel remain to verify during drops, travel, tree turns and Fire drags. No APK or release.

## 2026-12-21 — Per-tree leaf scheduling while turning and during blasts

[PR #407](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/407) merged as 1f653b157a113ccabbf65992856767f2c9a8c825 from 250ff467db43450da9d0f34181d30439daa2494b on b9fd1973a95ba41c295e45b4f4c4bd50f73dc915. The clean selected checkout fast-forwarded and the changed file matched byte for byte. HEAD, origin/main and canonical main aligned with the tested tree ba56980bacc0522dd258ecef27dd545131f40f37. One branch, both PR and four main workflows passed.

AarisFallingLeaves now reuses the last live history slot only when occupied for the same tree and same refill instant. This preserves depletion and refunds between anchor visits. Zero-weight blast candidates skip the occupancy scan after updating history. No changes to wind density, damage, touch response or scene content.

A temporary differential C# replay used 7,756 actual map anchors and production scheduling, reservation and refund methods with controlled camera rotation, wind, timing, release and pool resets. In 12,000 wind samples the history probe count went from 5,187,988 to 1,418,833. For 12,000 blasts it went from 9,231,461 to 2,598,400. Blast occupancy calls went from 154,408 to 93,789. Both binary comparisons of history and reservation records matched. Counts include the new lookup. No device frame-time inference.

Passed 196 Python tests, leaf source index, contact, mobile foliage, runtime swipes, streaming, diagnostics, tree clearance and mobile hotpaths. Android release and development reference compilation passed. Editor had three existing unused-field warnings. Merged source passed 78 reaction and 40,429 motion assertions, 400 position comparisons, the battle HUD contract and 40 combat, pointer and vehicle tests with some overlap. Further verification needs phone traces during actual canopy turns, drops, travel and simultaneous Fire and aim. No APK or release.

## 2026-12-21 — Leaf pool checks during gunfire near trees

[PR #406](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/406) merged as b9fd1973a95ba41c295e45b4f4c4bd50f73dc915 from 259f7d20d6fd371018e2c74822bd96ff29a1ca97 on ee59de56784aac2c18839b30781eea0591a3c4e2. The selected checkout fast-forwarded cleanly and all three files matched. HEAD, origin/main and canonical main matched the tested tree 1d5f9d5b4535e96e1a964197ae1a17e739aa9b3f. Branch workflow, both PR workflows and four main workflows passed.

Reject branches outside the bullet corridor and candidates that cannot beat the nearest eligible anchor before checking the 32 leaf slots. Keep occupancy validation before updating the winning candidate, including extra leaves from the selected tree. The test host now supplies the missing vehicle explosion callback and verifies separate audio and matching foliage dispatch.

A temporary C# replay used the real source index (7,756 map anchors), production selection methods and controlled collision and reservation inputs. Across 12,000 cases each for player rays, rival rays, terrain trunks and standalone trees, calls to AnchorBusy dropped from 482,446 to 116,781. The output matched byte for byte including admitted anchor order, due times, seeds, acceptance and cooldown. Operation counts only. The merged code passed 78 foliage reaction checks, 40,429 leaf motion checks and 400 position comparisons. Also passed 27 foliage contract groups, contact prism, index, 196 Python tests, mobile hotpaths, runtime, tree clearance, streaming and diagnostics. Android release and development reference compilation passed. Editor had three existing unused-field warnings.

Device frame timings, real PhysX behavior during dense tree combat, thermal load and visible response still need phone verification. No APK built.

## 2026-12-21 — Held movement from parachute to first grounded step

[PR #403](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/403) merged as ee59de56784aac2c18839b30781eea0591a3c4e2 from 914010ad1c263ad9d3792e5af163a8e9495b3fc6 on 60473fbe0d67834252b8834d7002e33541952680 (PR #402). Clean fast-forward to the tested tree d4af467ae6c960ca1050fbbbe852f6fe1f720730. Both branch workflows, four PR workflows and 8 main workflows passed. Canonical main, origin/main and HEAD matched. Compared all three tested files.

On touchdown only, transfer the live legacy steering contact before hiding the flight HUD. Convert raw stick deflection to the foot motor's coordinate space and let its regular touch reconciliation apply the dead zone once. Camera aim keeps its separate owner. Aborts, recycled IDs, cancellation and lost thumbs must not keep the player moving.

A 30 Hz native forest route used temporary synthetic input in an isolated project. The stationary stick previously went from (0.30, 0.40) to zero at landing. With the fix that intent survived, then returned to zero on centering and dropped ownership on contact loss. Removed synthetic input hooks before final tests. Unity 6000.3.26f1 Play Mode passed 272 combat checks without warnings. The unmodified 60 Hz iron-sight route accepted the landing swipe and fire and release with 234 terrain-side contacts and zero above-limit camera jumps. Android release and development reference compilation passed, along with 196 Python tests, jump and mobile hotpaths, 24,758 tree checks, 853,524 runtime checks, 43,842 Android plus 606 each Editor and desktop streaming checks and 337,513 diagnostics assertions.

Real device steering across landing with simultaneous aim, CPU/GPU timings, thermal behavior and frame delivery remain unverified. No APK built.

## 2026-12-20 — Final swipe travel before Android loading

[PR #401](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/401) merged as c7498d71e20ac0dd86c2cb3b736701ae0c118c1b from ea54fd6cfbcc88c784bcf7beb8ecf260c685a07f on 42429457acfd6f1813cb1a81d7671be5501c34db. The selected checkout fast-forwarded cleanly. All three changed files matched the tested versions. HEAD, origin/main and canonical main matched tree b6020dcc8c270ebdae19b9af58723bc5c7f2d51a. The branch workflow, three PR workflows and five main workflows passed.

PreUpdate now recognizes an owned Ended sample using the same TryFinishLook rule as the foot, flight, Fire and Gloo Wall handlers. A short swipe can deliver its entire turn in that sample. Keep the previous owner priority, sensitivity, shot timing, normal loading windows and bounded turn protection. Unowned, contradictory and canceled releases do not create extra turn reservations.

The old Android pass missed 32/32 valid turns in 120 controlled release cases. The new pass marked all 32 and none of the other 88. At 720p the next-frame optional model request was admitted in 16/16 fast cases before and 0/16 after. An expanded 5,760-case simulation across eight directions at 15–120 Hz passed against matched frame budgets. Slow frames can independently block loading. Merged source passed 43,842 Android and 606 each Editor and desktop streaming checks. Also passed 194 Python tests, 24,758 tree clearance comparisons, 853,524 runtime checks, 337,513 diagnostics assertions and mobile hotpaths. Android release and development reference compilation passed. Editor reference compilation had three existing unused-field warnings.

No APK built. Phone touch routing, CPU/GPU frame times and visible hitches around foliage, descent, travel and combat still need device evidence. These checks measure admission decisions and simulated inputs.

## 2026-12-20 — Android performance gestures during travel and combat

[PR #400](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/400) merged as 42429457acfd6f1813cb1a81d7671be5501c34db from 7bf8d3ede819d775c159e832668227eeb175abd0 on ec556a58310c39f72261784f82bbc1ad5c0c0d03. The selected checkout fast-forwarded cleanly. All three changed files matched the tested versions. HEAD, origin/main and canonical main matched tree 74913a829cf5325746c6be1eb7de70c189f3ef9c. The branch workflow, three PR workflows and five main workflows passed.

Driving arrows, canopy steering, a deflected foot stick and Gloo Wall aim now cancel diagnostic holds. Use the shared touch snapshot. A fourth finger restarts the timer while preserving the original three swipe baselines. Losing that fourth contact does not start a three-finger toggle. No new HUD, sensitivity or trigger changes.

The old Android handler failed the three-finger drive test. A controlled C# replay at 15, 20, 30, 60, 90 and 120 Hz across all pointer slots and four controls counted 168/168 unintended toggles before and 0/168 after. Both versions accepted all 168 intentional holds. The fixtures use simulated input and HUD ownership. Merged-source diagnostics passed 337,513 assertions. Also passed 70,346 writer checks, 853,524 runtime checks, 43,110 Android streaming checks plus 606 each Editor and desktop, 134 Python tests and mobile hotpaths. Unity reference compilation passed for Android release and development, and Editor with three unused-field warnings. No APK produced.

Phone confirmation is pending for touch routing, unintended recording, real frame timings, GPU cost and thermal behavior during descent, foliage turns, district travel and combat. No measured device performance gain.

## 2026-12-20 — Mobile frame pacing, streaming and gameplay stability

[PR #399](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/399) merged as ec556a58310c39f72261784f82bbc1ad5c0c0d03 from 056b9085095e06569f51bdf46304b137c049a36e on 60ac316f75767858929fbbbf2045642c3a7a76ec. The selected checkout fast-forwarded cleanly. All 30 changed files matched the merged revision byte for byte. HEAD, origin/main and canonical main matched the tested tree 2c511eb45f3f441a04781a12b39048d3e217add7. Seven PR workflows and eleven main workflows passed.

District retirement now tolerates short camera samples, tracks scene ownership and bounds retries. Frame pacing recognizes a repeated fast-slow-slow rhythm without penalizing a steady lower divisor. Android service requests own their JNI references and discard stale results. Other fixes cover crouch blending, prone movement, punch reach and obstruction, touch interruption, covered loot footprints, stairs, window reservations, shadow restoration and DSP clock changes.

Ninety-nine validation programs passed across source and hydrated asset fixtures. Unity 6000.3.26f1 compiled 19 Android player script assemblies in a temporary compiler installation. The stance, punch, combat feel, audio, movement, vault, hitch capture and mobile diagnostics fixtures passed. The final headless compact-HUD encounter spawned 100 rivals, received 29 live damage events and recorded 10,800 loaded intervals in 180 seconds. Frame interval p99 was 16.765 ms, maximum 21.073 ms, one interval above 20 ms. The Editor logged two QuickSearch indexing exceptions outside the runtime test.

Pending handset work includes frame pacing, CPU and GPU timings, draw calls, GC and thermal behavior during descent, forest camera turns, district travel and combat. Editor timing does not establish Android performance. No APK or release was requested or produced.

## 2026-12-20 — Automatic Fire after a released tap

[PR #398](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/398) merged as 60ac316f75767858929fbbbf2045642c3a7a76ec from f55aca46b9647096b2409fd2d93e99fd391b7064 on 09f9858337dea60b016cc00dc6d954acbfb30c06. The selected checkout fast-forwarded cleanly. Both tested files matched byte for byte. HEAD, origin/main and canonical main matched the tested tree ebef328e24773927041c7b3328dd8d526656c290. The branch workflow, three PR workflows and seven main workflows passed.

A complete Fire touch can resolve after the finger lifts. The accepted shot previously restarted automatic cadence and let the next press catch up over time spent idle. End the burst after that deferred shot when Fire is already up. Retain its cooldown and the two-round limit for continuous fire. No sensitivity change.

The new right-tap to left-hold Play Mode regression failed on the old runtime at the fresh press. Unity 6000.3.26f1 passed 254 Combat Feel checks and 106 Pro Gunplay checks with the fix. Headless native map forest probes at fixed 30 Hz hip fire and 60 Hz iron sight both accepted a first-grounded-frame swipe, fired and released. Recorded 114 and 234 terrain-side contact frames respectively with zero above-limit camera jumps. These are controlled motion checks. Phone frame timing, GPU load during foliage turns and physical touch feel still need device evidence.

Both Android C# reference configurations, 142 Python tests, mobile hotpaths, 853,524 native work checks, 43,110 Android streaming checks plus 606 each Editor and desktop, and 254,685 diagnostics assertions passed. No APK built.

## 2026-12-20 — GA recovery and Android sign-in

[PR #397](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/397) merged as 09f9858337dea60b016cc00dc6d954acbfb30c06 from 24b89ede52a9f5b879d4107b587c2476823d1c69. Termux pins runtime 5c8d820f7e0894b7cd3f8c1268a6121c4fc81328. Canonical main, origin/main and the selected clean checkout matched tree 873af73ec47f85a822133ffc58d1db14e3154d48. Both branch checks, both PR checks and three main workflows passed. The verified phone download path returned the expected launcher and release manifest.

Read AGENTS.md and the GA section of Docs/TERMUX_ACCOUNT_SWITCH.md. The read-only audit has produced a private report. The new watchdog adopted a continuing review without interrupting it. Verify live status before reporting current coverage. Respect a stop, sign-out, model choice and login expiry. Never publish private findings or request an authorization code in chat. The previous note's request to repeat the initial sign-in is superseded.

The 18 GA tests passed locally and on the selected host. Installer, terminal and controller regression tests passed locally. A simulated phone verified the old-to-new upgrade, uppercase shortcut, browser and clipboard requests, and hidden input. Actual Android browser and clipboard behavior remains untested. Existing GA users can run `CD --terminal && GA status` once in Termux for the phone update. Future recovery on CD is limited to a registered matching selection and requires a running Codespace. No game content changed.

## 2026-12-20 — GA launch on the existing hosting fork

[PR #396](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/396) merged as 2687711f9289f97cbb3180e4590af001f5112c35 from becb2b5ead89e72590e1436a38c0908f3e91736c. The selected checkout fast-forwarded cleanly to the same revision as canonical main and origin/main, tree f515d67a0c1d7d4431a0491c81d8b902bbdbe7c1. Verified release channel and launcher bytes for Termux runtime 6f17d154c4682cf2e924f605b3d2d96912e1927e. All 15 GA tests passed on this host and locally. Both PR and both branch workflows passed.

The owner reached GA_MACHINE_CHANGED with the previous GA release. GitHub reports a hosting fork with the canonical parent and source. GA now checks the exact saved machine, owner and GitHub fork lineage. No host selection change, no new GitHub sign-in and no change to the read-only model policy. Use CD --terminal && GA in the existing Termux shell, without reloading the entire .bashrc. Tested upgrading a simulated previous installation and checked live fork metadata against a fixture phone selection. The owner still needs to install the update on the phone and complete Google approval and model selection. The last host check reported LOGIN_REQUIRED and no active worker.

## 2026-12-20 — GA read-only Gemini bug audits

[PR #395](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/395) merged as 742a6302fe879b21f478fc5cd926183ee0399055 from d5ef7fdcac8febecd810ff5558eb37e3fc5cc3a6. Termux pins runtime 45697644520a8f44c100af3bb08bdc9153e1e952. Both PR and branch checks and all three main workflows passed. The selected clean checkout, origin/main and canonical main matched the reviewed tree ce40f79ff513b61ffbee519452e4139ba7b6e54a. Verified the release manifest and installer via the phone's download route.

The owner's GA role is read-only bug review. Only ChatGPT applies separately authorized fixes. Use the GA section of AGENTS.md and Docs/TERMUX_ACCOUNT_SWITCH.md. The isolated CLI saw 1,028 eligible source paths. The CLI and login URL path worked on Linux, and sandbox probes denied project reads, writes outside its private profile and shell execution. Fourteen GA tests passed locally and on the selected host with simulated provider responses. Existing terminal/bootstrap and installer regression tests also passed. No game changes or package build.

Pending owner action on the phone is Google sign-in and explicit model selection. No authenticated model run or handset installation has been verified. Keep approval and the report private. Never collect credentials or auto-select a model.

## 2026-12-20 — Aerial swipe touch reads and handoff

[PR #394](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/394) merged as 35ef2384904776c43166551b5847815b515a3f08 from ee695674a3c65213fe3ba1e63afe0290a7a365d0 on 3f0f1a1571f19de6379d85fccbfabdb7bd4c2788. Passed 5 PR, 2 branch and 7 main workflows. Fast-forwarded the clean checkout and compared the three tested files. HEAD, origin/main and canonical main matched the tested tree 05c8561c6c6f224477bc797896e99e97ccacd8d9.

The airborne camera now uses the same per-frame touch snapshot as Android PreUpdate, the HUD and foot motor. An active camera finger only needs one pass. Releases still apply the final pixels and search from the beginning for a valid replacement. No sensitivity changes.

With an early scan, two-thumb cases took two reads instead of five or six. A separate seeded 20,000-frame replay with 80,366 contacts matched finger IDs and travel on every frame and reduced counted GetTouch calls from 157,273 to 68,901. Passed 853,524 runtime checks, 43,110 Android streaming checks plus 606 each Editor and desktop, 254,685 mobile diagnostics assertions, 142 Python tests and the mobile hotpath check. Unity reference compilation passed for Android and development. Editor retained three unrelated unused-field warnings. Controlled API fixtures only. Device timings, including descent and the first swipe after landing, remain unmeasured. No package built.

## 2026-12-20 — Smooth foliage detail after aiming and landing

[PR #393](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/393) merged as 3f0f1a1571f19de6379d85fccbfabdb7bd4c2788 from accfc91dfd78fbd26aca4c54ffcf0259e1b2ddc8 on e3ff5d933e29dd42eda05435a153f6a21215e30d. Both checkouts fast-forwarded to the tested tree 203c8679289628640379a6218e8bf6a8b4be0656. All four files matched. Git was clean and the branch workflow, five PR workflows and seven main workflows passed.

Active aim now skips the idle poll. Camera turns and work reservations still defer tile growth. Native grass and its distant layer expand together once terrain is ready. The shared fade advances by at most 100 m/s and 5 m per frame. Contractions remain immediate. A temporary landing fade completes even after pressure clears.

At 60 Hz the old Android logic waited six extra frames after reservations cleared and switched from 40 to 64 m in one frame. The same replay now admitted the first tile immediately and used 15 steps. Replays passed at 15, 20, 30, 60, 90 and 120 Hz, including cancellation and recovery. Merged-source mobile diagnostics passed 254,685 assertions and Android streaming admission passed 43,110 checks. Android player C# compilation passed.

Unity 6000.3.26f1 software GLCore captured fixed views at 35 m. The peak adjacent-frame sum of absolute RGB changes fell by 62.1% for grass, 72.9% for dry grass, 69.9% for bush and 47.6% for fern compared with an instant switch. The travel probe measured zero managed allocations across 256 poses. Separate headless forest drops at 30 and 60 Hz reported zero camera jumps and successful fire and release.

Phone GPU timing, warmup spikes, thermal load, recording and visual continuity during real zoom still need device verification. No APK built.

## 2026-12-20 — Keep painted grass and shrubs visible beyond the native detail range

[PR #392](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/392) merged as e3ff5d933e29dd42eda05435a153f6a21215e30d from 5d78854a3d65dfb838fd50efa89a5485b3bfb344 on 1787454246ea0b00d03fb3ab67af4806c4a960e7. The selected Codespace advanced by fast-forward to the tested tree 2f3ea3eeab955c3e6bba67fdfb18ef1263ff4c12. All nine files matched and Git was clean. One branch workflow, six PR workflows and nine main workflows passed.

The mobile scene bake now represents dry grass, bushes, ferns, heather and shrubs with six-byte world anchors. The native and distant shapes share a fade. Dedicated tactical cover retains its size. The regular mobile profile avoids the redundant native ring from 40 to 48 m while the replacement is active. The distant silhouettes recede from 50 to 72 m. The fallback, zoom and tree assets remain intact.

Unity 6000.3.26f1 software GLCore checks covered four terrain tiles, five island views and 256 travel poses. Distant submissions fell from 198,249 to 164,314, vertices per instance from 72 to 48 and batches from 1,155 to 981. The warmed callback allocated zero managed bytes. Its mean time varied between runs. In the equal-framing sweep Bush_A had 570 then 0 pixels at 42 and 44 m before the fix, and 1,037 then 1,029 after. All seven tree types retained silhouettes across the sampled LOD transitions. Some distant needles changed coverage. All 51 terrain and distant grass shader variants compiled. Mobile diagnostics passed 253,825 assertions and the Android streaming replay passed 43,110.

Separate headless Editor Play Mode passes recorded no camera jumps after landing and firing beside a tree at fixed 30 and 60 Hz. Combat with 100 initial rivals recorded 10,800 loaded intervals over 180 seconds, p99 16.764 ms and maximum 18.31 ms. Prewarm reached 44.95 ms. These tests exclude phone GPU and thermal load. No APK built. Next device check is the same descent, forest turn and scope route with recording off and on. Compare frame intervals and colour stability in motion.

## 2026-12-20 — Ground contact when walking into a stance change

[PR #387](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/387) merged as 1787454246ea0b00d03fb3ab67af4806c4a960e7 from 4d676f23a4dffd3b3e2a6f14e6d9c74f6457c224 on 3fa762087f9d6de39d011a32120928a2e6bee35d. The work continues 27c7437082b8e817ef3698b7dd095444fddf96d6. The selected checkout was fast-forwarded to the verified merge tree ed6f0c15b25e107bfa55d607da95b8c7a79e3ee8. All four changed files matched the tested sources.

The old map survey moved only after crouch entry. Use AarisPoseFrames.CaptureTerrainStances with AARIS_POSE_WALK_IN=1 to hold real movement through all three inputs. For uneven ground and a slower step, use AARIS_POSE_STOP_AND_GO=1, AARIS_POSE_FISTS=1 and AARIS_POSE_MIN_SLOPE=0. These Editor tests check dressed mesh clearance every sampled frame, actual movement before each input and recovery to standing.

The visual rig now retains walking contact through the last sampled stride. Boots and hips follow local terrain, the knees ease into prone, the head follows the slope, and unarmed bracing runs after chest tilt. Both the hem and the front panels account for ground near the knees. No scenes, native assets or movement authority changed.

Unity 6000.3.26f1 Play Mode on the saved four-tile scene passed 324 samples for each of the two moving routes with and without rendering, plus 324 stationary samples. On the 21.86° rendered rifle route, peak 30 Hz knee displacement changed from 52.8 cm to 22.0 cm, settled gaze error from 51.3° to 8°, and the minimum outfit gap from −14.3 mm to +4.2 mm. The 15 Hz stop-and-go route stayed at least 0.6 mm clear. Also passed 3,749 stance assertions, 21 focused source checks, 19 evidence-auditor tests and all four reference compilations. Four PR workflows, one branch push and seven main workflows passed. Camera evidence used a shorter far clip for software rendering in a disposable copy. No APK built or device verification performed. The next device check is to repeat moving crouch, crawl and get-up on uneven Android terrain.

## 2026-12-20 — Gloo Wall gesture timing and shared touch snapshot

[PR #386](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/386) merged as 3fa762087f9d6de39d011a32120928a2e6bee35d from 343464a3ef22ebec2b9cd5405cb701ae9607a5b0 on e9b9aa95779d4d9cfa3595e4034b2419583289b8. Passed 5 PR, 3 branch and 7 main workflows. Separate native gunplay workflow excluded this branch. Fast-forwarded the clean checkout and compared all four files. HEAD, origin/main and canonical main matched the tested tree d6577d19800be406df0a914290b2b324a7665b37.

Android PreUpdate previews the actual wall finger’s unconsumed motion on either side of the screen. Use free look, then Fire, then wall motion for simultaneous drags. Reuse the HUD touch snapshot. Preserve release, shot timing and sensitivity. Before the patch a zero native delta could hide a real swipe, a stale delta could reserve a turn and wall travel could mask a smaller aim correction. Twelve two-finger replays now need two counted touch reads instead of four.

Passed 43,110 Android streaming assertions, 606 each desktop and Editor, 853,492 native-work assertions, 253,797 diagnostics assertions, 142 Python tests and mobile hotpath checks. Additional controlled replay with production wall lookup passed owner, cancellation and missing HUD checks. Android and development compilation passed against Unity references. Editor retained three unrelated unused-field warnings. Device frame time and subjective touch response remain unmeasured. No package built.

## 2026-12-20 — Held fire, crouch reversals and Gloo Wall placement

[PR #385](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/385) merged as e9b9aa95779d4d9cfa3595e4034b2419583289b8 from 35f5da37b25af3cd5678e43fa886c39d38c9dc04 on 56a2644026d006d4e1470c0901f293370ac17b67. All 11 main workflows passed. The clean checkout fast-forwarded to the merge. All nine changed files matched the tested copy and the merge tree matched 22ab00339da161419f08e7e1d4b03ce87018f6a0.

Starting a wall preview used to release both Fire pointers. Keep an armed trigger and its cooldown through preview and deployment. Give free look and Fire drag priority over the wall finger, check placement against the final camera and retain wall-first confirmation. Crouch and stand take 200 ms at full travel, with shorter reversals. Share touch samples within each frame and avoid duplicate placement work during a burst.

In 64 controlled Unity Play Mode starts with a moving view, held triggers survived 0/64 before and 64/64 after. Placement passes fell from 128 to 64 and raycast calls from 896 to 448. A separate moving SMG replay with crouch, stand and eight aim directions fired 3 rounds before preview, 7 during and 7 after a single deployment. No shots in 16 frames after release. Passed 251 combat checks, 35 action edge cases, 3,749 stance assertions, 28 validation scripts and Android reference compilation.

A 50-second headless 100-bot run on each revision averaged 16.67 ms per frame on both. Neither reproduced a large hitch. Device GPU timing, touch latency and feel still need Android testing. No APK built.

## 2026-12-20 — Scoped foliage admission during camera pans

[PR #384](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/384) merged as 56a2644026d006d4e1470c0901f293370ac17b67 from 3985ce77a1d534dc0f4a5d276acfc6ee302d3e16 on f724eae97f67e9348f20e02b417936e2eeacb8d7. Passed 5 PR, 1 branch and 7 main workflows. Fast-forwarded the clean checkout and compared both files. HEAD, origin/main and canonical main matched the tested tree 55fc40e1546b9c3abe69887213450d9f2573d7c6.

Light turns can mark CameraTurning without reserving an interaction frame. The first scoped tile could then grow its tree distance from 360 m to 510 m during a pan. Hold initial and higher-tier expansion during turns. Retry blocked narrow-lens growth using the current lens instead of waiting for the 160 ms wide-view poll. Keep immediate contractions and one-tile growth.

In 112 controlled replays at 15–120 FPS intervals, two lens angles and one to four blocked frames, turn-time growth went from 56/56 to 0/56 and missed first clear frames after competing work from 52/56 to 0/56. No wide-exit failures. Passed 253,797 diagnostics assertions, 43,058 Android streaming checks plus 606 each Editor and desktop, 136 Python tests, foliage and mobile checks. Unity reference compilation passed for Android and development. Editor retained three unused-field warnings. No package built. Real tree visibility, device frame timing and touch feel still require on-device verification.

## 2026-12-20 — Button drags during travel and combat

[PR #383](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/383) merged as f724eae97f67e9348f20e02b417936e2eeacb8d7 from 425b11be84e3458d6dac4bdb0f8255b4a51f208f on 4a33ed0b59cb7e394b133ae55a405754fd8d14f8. All three PR workflows, one branch workflow and 6 main workflows passed. Fast-forwarded the clean checkout and compared the five tested files. HEAD, origin/main and canonical main matched the tested tree 509e6cf3d0491559c4215529f5d9cbeabd2d99d1.

A right-side drag on a held action or accelerator incorrectly reserved a camera turn and blocked optional model work. Both cases failed before the fix. Android PreUpdate now checks existing pointer ownership for battle buttons and driving arrows. Only the actual Fire aim owner uses its stored position. Keep unclaimed touch fallback, separate look, touch edges, shot reservations and sensitivity intact.

Passed 43,058 Android streaming assertions, 606 each Editor and desktop, 853,358 native-work policy checks, 113 Python tests and additional jump, drive and mobile checks. Supplementary controlled C# replays passed 68 button ownership cases and 144 combinations of simultaneous stick, held action and Fire aim with shot timing. Android and development symbol compilations against Unity references passed, Editor retained three unused-field warnings in unchanged files. No package built. Real device frame times around tree turns, landing, travel and combat and perceived swipe feel still need on-device evidence.

## 2026-12-20 — Crowded arrivals, vehicle work and Android frame protection

[PR #382](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/382) merged as 4a33ed0b59cb7e394b133ae55a405754fd8d14f8 from d55d7bb162067aa2b0de84a0961d9a57238cfe74 on a96e0d147efa766ab76d7a7a4551275994aa3760. Verified the combined tree cf11295739d292b00e24c00d0ae616155e8c7cb9 including #381. Fast-forwarded the same clean checkout and compared its three runtime scripts with the tested project. HEAD, origin/main and canonical main matched. All 14 applicable PR checks, three branch checks and 17 main checks passed. The separate gunplay job was skipped by its branch filter.

A single Editor frame spent 35.83 ms on two vehicle builds in a pre-fix warmup. Give each build attempt its own frame and resume only within the same poll with the remaining probe and retirement allowances. Recheck the nearest bay and ownership at the new position. Under temporary pressure, parked-cache expiry and spatial index work now respect input, physics and scene reservations. Low-memory eviction remains immediate.

A disposable Play Mode probe moved the vehicle observer through 22 pairs of planned bays per run. Both runs recorded 36 successful creations or reactivations. With the old vehicle script, 16 frames each delivered two cars. With the fix, no frame delivered two and 15 arrivals were on consecutive frames. The randomized plans and fresh versus reused mix differed. This checks the per-frame limit, without assuming a matched timing improvement.

Six simultaneous close arrivals used to bypass the elapsed-time check and ran in roster order. In the controlled 9 ms case the 75 m contact ran before the 5 m contact. The nearest now goes first and the next wake waits for a fresh slice after an expensive step. A second relocation releases stale priority while preserving outstanding probes and the independent combat deadlines.

Passed 155 selected scripts, the standalone chunk runs and 43,050 Android admission checks. Both symbol builds compiled 118 player scripts without errors or warnings. Unity 6000.3.26f1 passed 30.017 seconds with 100 rivals and 1,801 loaded frames, p95 16.736 ms and max 23.359 ms. An eight-second baseline did not meet the combined player fire, hit UI, kill and loot coverage requirement. The full run passed it.

A separate 79.195 ms Editor warmup frame coincided with district loading. The Editor also logged a Search database exception on startup on both versions. Handset timing across a cold district boundary remains unverified. No player build or store upload.

## 2026-12-20 — Keep canopy steering separate from camera turns

[PR #381](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/381) merged as a96e0d147efa766ab76d7a7a4551275994aa3760 from d331e93b6ed2766a821f53e17152adcd55d7dc67 on 7394fb8e6b78dd674edbd12693f6d2970890d5b9. All four PR, two branch and 6 main workflows passed. Fast-forwarded the clean checkout and verified all three files, canonical main, origin/main and tree f8b047d5f4f1d8527cd0bfe7be8c56581904eaab.

Resolved the two-thumb follow-up from #380. The early Android frame loop now reads the drop stick’s existing pointer while flight owns controls. Crossing into the look region with that stick alone no longer reserves a turn. Genuine simultaneous look and the unowned fallback after release stay intact. No changes to sensitivity, canopy physics or visual detail.

The regression failed before the change and passed afterward. Controlled checks passed for 42,478 Android streaming assertions, 606 each Editor and desktop, 853,358 native-work policy assertions, mobile hotpaths and 101 targeted Python tests. A separate 432-case replay combined both pointer orders, three reported deltas, four horizontal and diagonal directions, both screen regions, three distances and three owners. Unity reference compilation passed for Android and development, plus Editor with the same three unused-field warnings. Device timing, including tree turns, sustained travel, landing and combat, and subjective touch feel are still unmeasured. No package was built or released.

## 2026-12-20 — Android turn detection before optional loading

[PR #380](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/380) merged as 7394fb8e6b78dd674edbd12693f6d2970890d5b9 from 8267192cc692c3070fe17a91825f96a33f83194f on 9f21e4b41650a0da23e5de9958f29bea20e1ba90. Five PR, two branch and eight main workflows passed, including HUD and weapon checks. Fast-forwarded the clean checkout and verified the six files, canonical main, origin/main and tree 8419684fa13dcc76b63a880640a7792dd4c04d5c.

For owned swipes on foot, in flight and on either Fire button, preview current position minus the last consumed position. Keep sensitivity and controls unchanged. In 18 controlled vertical swipe cases the previous native delta path misclassified all 18 interaction fences and 12 model decisions. Fixed cases passed in 42,475 Android checks, 606 each Editor and desktop, 853,358 native-work policy checks, 101 Python tests and mobile hotpath checks. Android and development symbol builds passed against Unity references. Editor compilation had three unused-field warnings in unchanged files.

A separate two-thumb replay found a canopy stick crossing into the right region can still register a false turn. Follow up with the existing drop-stick pointer and check simultaneous look. Real phone frame times and touch feel still require device evidence.

## 2026-12-20 — Repeated Android frame skips and vehicle streaming

[PR #379](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/379) merged as 9f21e4b41650a0da23e5de9958f29bea20e1ba90 from e95045bce7d773f47edf94476ce4d0b450814c94 on 866a8ba2a7c62ab7d494a7834dd4389cb9c0216d. All 10 PR workflows, the branch check and 13 main workflows passed. Fast-forwarded the existing clean checkout and verified HEAD, origin/main, canonical main and the tested tree b7409d9fb028dbe34c40bcaa14d47e523e1cc25f.

A lost refresh at 45 FPS on a 90 Hz display stretched 22.2 ms to 33.3 ms and escaped the strict 1.5x test. Use the display clock to recognize repeated misses even in odd windows. After three qualifying windows pace optional streaming and allow reversible ground detail relief. Under temporary pressure on higher-memory phones, split eligible vehicle fitting beyond 12 m from physics work. Preserve immediate access, blocked locations, memory and cache guards.

In 48 synthetic cases at 90–165 Hz, first spacing moved from 8.000–8.194 s to 3.000–3.073 s. All recovered on stable input. Seven clocks including fractional rates passed vehicle admission and turn checks. All 125 selected validation scripts passed, including 253,784 diagnostics assertions and 42,427 Android admission checks. Android and development symbol checks compiled 118 player scripts without errors or warnings. Unity 6000.3.26f1 passed native diagnostics, 30 physics residency checks and Play Mode vehicle contacts.

The updated GLCore sweep in [the pacing notes](https://github.com/sundamunda299-rok/Unity-Game-Aris/blob/9f21e4b41650a0da23e5de9958f29bea20e1ba90/Docs/ANDROID_MATCH_PACING.md#missed-refreshes-at-faster-targets) compared the existing profiles on five cameras. At one tree, normal fragment counts differed by 1.9x with heading. Busy settings reduced geometry by 28–30% and fragment counts by 4–5%. The headless 100-rival compact HUD test passed. Across 1,801 measured combat frames over 30.017 s, p95 was 16.736 ms and max 18.671 ms. A separate 82.897 ms warmup frame followed accelerated spawning and the fixture relocating the player and five rivals. It included bot wake, scene loading and proxy activity. It does not isolate a cause in ordinary gameplay.

A final fixed-step island rerun checked both mobile camera routes with the merged sources. The 30 Hz hip-fire and 60 Hz iron-sight tests bounded touchdown motion at 0.7000 and 0.3500 m respectively, with 114 and 234 tree contacts and no flagged jumps. An earlier Editor search index exception appeared on both sides of the original camera comparison. The final reruns passed.

No player build or store submission. Android timing remains open. Compare cold and repeated drops, forest turns and vehicle arrivals on the same phone, logging frame intervals, CPU/GPU timing where available and temperature.

## 2026-12-20 — Immediate swipe without a touchdown camera snap

[PR #376](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/376) merged as 866a8ba2a7c62ab7d494a7834dd4389cb9c0216d from c6a3ab9cc93f4850b6e8d3e469f1e97bc2e12df9 on 2ba8c4c50db2c0f1770c6387b0c517ea6ccbb00f. Four PR, one branch push and seven main workflows passed. Fast-forwarded the existing clean checkout. Verified HEAD, origin/main, canonical main, both files and the tested tree 8a9b6f412ccb70449175c46d6976bdd3daf99c8c.

A quarter-degree first-frame swipe cancelled the landing spring. On the Unity island route the old 30 Hz motor moved the camera up to 2.0381 m in a frame. Keep the gesture rotation on the arm, velocity and sight immediately while bounding the residual recentering. No change to swipe sensitivity, the collision sweep or active fire and ADS precedence. The new firing-route fixture checks first-frame response and keeps the no-input route available.

Unity 6000.3.26f1 showed maxima of 0.7000 m at 30 Hz and 0.3500 m at 60 Hz with 0.3840 and 0.3715 degrees of first-frame yaw including natural shoulder drift. Hip fire and iron sights passed at the native tree with 114/234 contact frames and no flagged jumps. The first rerun with tightened test bounds was interrupted by a host shutdown. After recovery the shared validation of the same PR passed both tightened routes and reproduced a 1.9702 m pre-fix failure. Android and development symbol compiles, 57 Python cases, jump contact and hot path guards passed. Multi-rate testing requires fresh ammo per sweep. No APK or device timing evidence. Next useful evidence is matched cold and warmed frame traces on device during arrivals and turns.

## 2026-12-20 — Raised-surface landing preparation

[PR #373](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/373) merged as 2ba8c4c50db2c0f1770c6387b0c517ea6ccbb00f from 547ec9415d0a0bb7a9400412c309d3de5df1313b on 39e9cf9f7842d9103509c59d0bffb70a402e310a. Updated the isolated copy after #372 landed, reran validation, then fast-forwarded the existing checkout. Verified clean main, origin/main, canonical remote, tested tree 77a0a69c51f45b1d62fead114d49ea98974bfe1c and both changed files. All three PR, two branch push and six main push checks passed.

The contact ray started 0.75 m above the feet but extended only 1.25 m, leaving just 2 cm of Android advance reservation above the 0.48 m touchdown band on raised roofs. Its range now includes both the origin lift and the existing speed-dependent preparation threshold (1.81 m below the feet at 9.5 m/s). No additional queries or changes to the contact threshold.

Unity 6000.3.26f1 native airborne collider QA passed 20 checks, including inside/outside a raised roof detection window at 3, 9.5 and 18 m/s. The first full-scene check timed out at boarding in the isolated test copy. MonoScript classes were unresolved despite correct source GUIDs. Reimporting runtime scripts and the catalog in that disposable copy and reopening the Editor restored the bindings. No scene, metadata or import tooling changes published. The updated base passed Play Mode landing and tree sweeps (30 Hz hip fire and 60 Hz iron sights, 114/234 obstacle frames, no camera steps beyond the route limit) and HUD testing (171 checks in three matches). Android and development symbol builds against Editor references passed, along with 48 drop tests, 4 shoreline tests, jump contact, mobile hot paths and the streaming admission harness (38,187 Android assertions).

No APK or phone performance measurement. Remaining evidence needed is real frame timing for first arrival versus a repeated route, including roofs. Do not treat fixed-step camera checks as device FPS.

## 2026-12-20 — Ground rendering and scope recovery at 15–20 FPS

[PR #372](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/372) merged as 39e9cf9f7842d9103509c59d0bffb70a402e310a from 3d9ecff91605967507fdf0cba5513e96e0a8d427. Verified clean main checkout and remote at 39e9cf9f7842d9103509c59d0bffb70a402e310a.

Sustained ground misses can now limit vegetation and multisampling on temporary profiles. On constrained hardware a second stage trims terrain and crossfades dense grass to 32 m when the baked layer is available. The extra target step to 0.65 needs time at the intermediate target and a valid timing signal. Scoped terrain requests can finish one tile per admitted frame. Android diagnostics include compactGround and compactTarget.

109 local validation scripts passed. Unity 6000.3.26f1 passed diagnostics, world restoration, CPU recorder and shared work admission, hitch capture and the extended 10–80 m grass sweep. Five software GLCore views with six settings each measured 19.1–23.5% fewer fragment shader invocations from the regular constrained profile to the scaled compact profile. See [measurements and device protocol](https://github.com/sundamunda299-rok/Unity-Game-Aris/blob/39e9cf9f7842d9103509c59d0bffb70a402e310a/Docs/ANDROID_MATCH_PACING.md#prolonged-ground-pressure-and-screen-recording). Roslyn compiled the Android-symbol C# paths with Unity references. The player module was unavailable. No APK or release was created.

Pending handset verification with recording off and on, identical routes, warm runs, frame interval percentiles, playback integrity and thermal status. Preserve the no-build instruction until separately authorized.

## 2026-12-20 — Sustained Android load and grass submissions

[PR #370](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/370) merged as dfdcb3763d93c0216c0d2f5f36e8128425a8bb72 from ef316db12f1129ad0b27bb2fb767ffbcbcf38112 on b1f9f0c6bc1692c3338d43019b83f8c48d01322d. Five PR and eight main workflows succeeded. The merged tree b26b0b5bcefe0639c7811a39cd97ffa8a7f7e030 matches the tested head. The selected Codespace's main and origin/main were fast-forwarded and verified while preserving another active checkout. Reconcile any concurrent distant-grass edits with the new fade checks before integration.

Four consecutive windows with widespread misses and mean capped frame intervals of at least 48 ms at a 30 FPS target can now pause speculative district work and limit distant wide-view proxies. The low-end profile can reuse its intermediate world target in CPU-only timing mode. A busy CPU can veto that step. The native HUD, zoom visibility and emergency threshold are preserved.

In a disposable Unity 6000.3.26f1 GLCore project the four-tile camera sweep submitted 236,669 of 362,026 distant tufts in 1,373 instead of 2,218 instanced draw submissions. The 256 warmed callbacks allocated zero managed bytes. All 31 test JPGs and five pixel sweeps matched. World budget restoration and native CPU-only Play Mode passed. The Play Mode test now supplies the probe flag and checks missed offers separately from request expiry. It recorded zero allocation events with the byte counter unavailable. Roslyn compiled the runtime with both Android symbol sets against installed Editor references. Mobile diagnostics passed 122,552 assertions and streaming admission passed 38,187 Android checks. No APK build. Actual FPS, temperature and external screen recording still require matched on-device measurements.

## 2026-12-20 — GT lamp measurements and combat regression

[PR #369](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/369) merged as b1f9f0c6bc1692c3338d43019b83f8c48d01322d from 96fe74b28fe2e11b9eb0998468c4c77d888f9134 on 8b07dfefe1fc1f92e967b5f4b32fd21a27472f1a. All eight PR workflows, the branch push and eleven main workflows passed. Fast-forwarded clean main, checked the canonical remote, origin/main and the tested tree ac0410d34735ffe585c173c395783ecddfe22d60. Compared the merged sources for both #368 and #369 with their tested contents.

On GT creation a successful detached-shell measurement discarded an earlier named-body search. Query the shell first and retain the existing fallback. The instrumented Unity factory verified the four-transform GT search disappeared and the final lamp bounds matched at round-trip precision on all four cars. Temporary instrumentation was removed and uninstrumented native rolling passed all four with zero native errors. The vehicle suite passed 227 tests, production helper stubs passed 1,011 checks, vehicle and mobile guards passed and both Android symbol configurations compiled.

Unity Play Mode combat feel passed 239 checks, including firing, sight and recoil. The capture fixture exported all 3,000 synthetic intervals and reported the byte counter unavailable. The streaming admission harness passed 38,187 Android assertions and 606 each for Editor and desktop. Current main already covers mid-import pressure, so do not replay #262 wholesale. No APK or phone timings. Next useful evidence is a cold versus warmed first-arrival frame trace for the same landing, tree and combat route. Preserve the distinction between camera continuity, CPU work counts and measured device frame times.

## 2026-12-20 — Uniform vehicle fit and fire-drag verification

[PR #368](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/368) merged as 8b07dfefe1fc1f92e967b5f4b32fd21a27472f1a from 9fd2797ddf095586cd022903572f0c28f514b21b on f557dc93db13728b73e4c34e86a86292c44e527d. Fast-forwarded the existing clean main checkout. Verified origin/main, the exact tested tree b736b396234465fdf696ac8e24cb519808d3cf7d and all five changed files. All eight PR checks and the branch push check passed. All eleven main push workflows passed.

Adapted only the uniform chassis fit idea from #113. Reuse the last measured extents about the child pivot for uniform scale. Keep the GT nonuniform scan, wheel measurements and fallback. Unity 6000.3.26f1 rolling evidence passed for all four models before and after with unchanged wheel radii and shell differences below 0.00000048 m. The baseline shell wrapper returned nonzero but the Editor exited zero and its JSON was independently verified. The candidate wrapper passed. Geometry harness passed 343 checks, vehicle suite 226 tests, both mobile hot path and vehicle system guards passed. Both Android symbol compiles passed. Added Xvfb and xauth on the selected host for Editor QA.

Fixed-step Play Mode after landing passed eight-second fire sweeps with iron sights at 60 Hz and hip fire at 30 Hz. Terrain side contact samples were 234 and 114 respectively, with zero camera steps beyond the route bound. HUD QA passed 171 cases across three matches including right fire drag, repeated drag and medium sensitivity. No APK or on-device frame time measurements. Further investigation should distinguish cold streaming and rendering time from fixed-step camera movement. Check the redundant named body scan before GT lamp placement separately.

## 2026-12-20 — Mobile grass range, tree detail and tactical controls

[PR #365](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/365) merged as 110bb6a80c9798d968ef90e338e39e77ee797687 from 90dda5aea280fa86db98fa4dd285dbf951b79d11 on 8951483e5df033887dd21420db0a2d1809ab44fa. The fetched main tree 191afb26df2088c42aedce3d22c1434141e1fc02 exactly matches the reviewed change. Seven PR workflows passed, two were skipped by their conditions, and all twelve main push workflows passed.

The Android island build copy now bakes real meadow roots and draws instanced tufts through the native grass fade, with a 50 to 72 m outer fade and an extra prepared patch around the camera. The seven tree prefabs blend with projected size. Terrain data, trunk colliders and mesh references are unchanged. Tactical controls now cancel interrupted holds and steer cover by absolute pointer travel.

Unity 6000.3.26f1 processed all four terrain tiles. The native grass probe passed wide, scoped, turn and teardown checks with zero managed bytes over 256 warmed camera submissions. The fixed 58-degree test view retained visible blades at 50 m. Seven standalone tree types rendered before and after. The terrain LOD sweep ran, but the separate distance loop initially held the camera still. The corrected probe's final run was interrupted. Play Mode passed 239 combat checks, 43 compact HUD checks and 419 tactical checks over three matches. Both Android-symbol C# configurations compiled. All 35 local validation suites passed again on the merged sources.

Pending work when the original selected host is available again includes verifying its working state and safely fast-forwarding the existing checkout to main. The last confirmed clean host revision was 8951483e5df033887dd21420db0a2d1809ab44fa. Reconcile the interrupted probe before repeating AarisTreeTravelQA. Use the forest firing sweeps and an owner-authorized Android test to check rapid turns, tree transitions, native touch and GPU frame times. No player build ran.

## 2026-12-20 — Empty vehicle support queries during travel

[PR #362](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/362) merged as 8951483e5df033887dd21420db0a2d1809ab44fa from 2dff23dd1504fe7611726c7a6be42389808b27d6 on 1b3f63f71f59c5c79d5b25e19d6ce7f0c0e4f62b. Canonical main and the clean selected checkout matched tree e09d474369a4e8efd07471fe985cbb5f2379169e and both tested files after fast-forward. Four PR checks and one branch workflow passed.

Applied only the empty footprint case of #186 on top of #359. Cache up to 44 exact empty bounds and keep normal lookup beyond capacity. Grid additions invalidate cached empties. Any indexed intersection including wanted, native-disabled and oversized solids prevents an empty result. The package, graphics, motor, gravity, collider distances and release policy are unchanged.

The isolated preview QA exposed ten repeat grid visits on ten polls before the change, zero after. Unity 6000.3.26f1 passed 30 native support checks including late indexing and a disabled then restored floor, with 15 rolling support changes and zero player rescans. Rolling and landing positions matched to three decimals. An instrumented headless mobile HUD route observed 81 repeated candidate visits in 34 footprint checks on the parent and zero in 33 on the candidate. Both ran 156 checks with two restarts. These are work counts on separate routes, not phone speed measurements. Removed the temporary counters and verified file hashes. Native airborne QA passed 14 checks with explicit -quit following an initial timeout after report generation. The exact isolated headless process was closed before running again. Passed 378 focused Python cases, 3375 bounded collider probes, 6126 hit buffer checks, release, native work, streaming and mobile guards plus two Android symbol compiles using Unity Roslyn. The controlled 30 Hz forest hip-fire sweep passed with 114 contacts, no excess steps, max landing step 0.7000 m, shot and release. The final 60 Hz iron-sight route passed with 234 contacts, zero excessive steps, 0.2333 m max tree step and 0.3500 m max landing step. GitHub main push had seven successful workflows. Final status clean and all four files from #361 and #362 compared byte for byte. No Unity job left running.

Next investigate remaining first-time vehicle body integration under the canopy and the first landing HUD render with measurements. Distinguish Editor JIT, simulated steps, and actual Android CPU/GPU time. Do not import the other #186 changes wholesale. No APK or build trigger.

## 2026-12-20 — Quiet radar updates at landing

[PR #361](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/361) merged as 1b3f63f71f59c5c79d5b25e19d6ce7f0c0e4f62b from 5745a250b3ae4f87ccc6a5d6c6b02b146ba256c5 on fefa99530c7122315ce725543ae8ad01d073778a. Verified clean fast-forward of the selected checkout, both source files, canonical main and tree 0c2265d30dd421399622d57834115cdc8f3ca48f. Both PR workflows, one branch workflow and all five main workflows passed. The Cloudflare camera QA job hit a two-second Docker inspect timeout and passed after rerunning only the failed job.

Three-match headless Unity 6000.3.26f1 observation: first visible tactical HUD call took 6.875 ms, later matches 0.333/0.336 ms. These are cold Editor costs. Of 217 empty polls all called DrawSounds on parent. The candidate observed 232 empty polls, zero calls. Different run lengths. The deadline still advances and a previous visible sample is retired even when the overview drained the queue. Counters removed before publishing. Both HUD variants passed 156 checks with 2 restarts, separate compact sound QA passed 43 checks including return from silence, stale clearing and turning. 21 Python HUD cases, geometry, mobile hotpaths, native work fixtures and both Android-symbol Unity Roslyn compiles passed. Use bundled DotNetSdkRoslyn for C# 9. Initial 60 Hz iron-sight forest route had an Editor SearchDatabase startup exception. Dedicated AARIS_TACTICAL_QA_DIR with compact HUD prevented startup indexing on the fresh clean run. 234 contacts, no oversize steps, max landing 0.3500 m, fire and release verified. No phone performance claim.

Next inspect unchanged parked vehicle grid traversals from #186 against #359. Preserve native state checks, support releases, pool changes and grid amendments. Do not bulk merge the old graphics changes.

## 2026-12-20 — Mobile HUD pistol replacement regression

[PR #360](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/360) merged as fefa99530c7122315ce725543ae8ad01d073778a from 989ac8da41291c0c595e2a88c9b27054b0e76b94 on 66a716e748d23e20f04623ce06d667c84a51c2bb. Clean selected checkout fast-forwarded, verified canonical main, tree 90dce4892c74d43e8c76e8de4a5e6de516ed935a and the single Editor file. One PR, one branch and 4 main push workflows passed.

Resolved the prior FLOOR_SWAP_DID_NOT_COMMIT failure. The held component is legitimately reused for matching spec identity. The test now compares the pictured state and selected slot immediately after tapping, including ammo, spread seed, reload state and deadlines. It retains the competing-offer and following-frame spare/pistol checks. No player code changed.

Unity 6000.3.26f1 headless mobile HUD passed 156 cases across three matches and two restarts with a rifle starter and again with a temporary same-model pistol setup (7 rounds and 11 reserve). Verified removal of the temporary setup. Both included medium swipe scaling, right-fire drag and final release travel after fire pointer handoff. Passed 21 HUD Python tests and battle HUD layout/control checks. No Android performance claims.

Open investigation for next pass: the instrumented Editor drop with additional method timers recorded a 39.33 ms landing interval, including 7.76 ms in TacticalAwareness.LateUpdate (nested DrawMarkers 2.10 and DrawSounds 1.21 ms). Compare cold and repeat landings before changing visibility, sound cues or input timing. The larger arrival interval in VehicleWorld remains only partly explained. Avoid replaying #358–360 or merging old overlapping branches wholesale.

## 2026-12-20 — Rolling vehicle support and player grid queries

[PR #359](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/359) merged as 66a716e748d23e20f04623ce06d667c84a51c2bb from e48807d71259a1a959c2690248e7b5e99a6c93b1 on 2dba4c454a4750b1ef514c26fd3b70fb91b24be1. Clean selected checkout fast-forwarded and canonical main verified against tree 335ab6b845eaa562a5c07e2eabbe0f65f0d47de3 and both tested files. Four PR, one branch and 7 main push workflows passed.

Integrated the separate support acquisition idea from #185. In a Unity 6000.3.26f1 preview with real bridge physics, 100 fixed steps of 0.02 s with a stationary observer gave 15 changed car footprints before and after, reducing 15 full player queries to zero while isolating motion from the deadline. Same endpoint and landing to three decimals. Tested deadline and movement separately. Preserve full queries on lost pins and last-car removal. Passed 26 native vehicle checks including shared and separated vehicle floors, 14 airborne checks, 394 Python tests, collider, release, streaming, runtime work and mobile hotpath guards and two Android-symbol compiles. Headless 60 Hz forest drop passed with fire and release, 234 contacts, no excess steps and max landing step 0.3500 m. These are work counts and simulated timings only.

Follow-up mobile HUD run passed short swipes, simultaneous right fire and aim and pointer promotion, then failed FLOOR_SWAP_DID_NOT_COMMIT. Both original and pictured weapons were Compact Pistol. Verify the incoming state instead of requiring a new held object when TryReplaceMatchingState intentionally reuses the same model. Landing callback and on-device timing remain open.

## 2026-12-20 — Remove the paint-time renderer rescan on vehicle arrival

[PR #358](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/358) merged as 2dba4c454a4750b1ef514c26fd3b70fb91b24be1 from 5f9beb73864ccb0d84108e52fb3206040c0eb2f5 on 4ce156da66dcaab77fa04abdc29a4b20028e598e. Clean fast-forward and canonical main verified with tree 571bcd6858e2eb82ef4d0f9ed272c44f742e0916 and all six tested files. Eight PR, one branch and 12 main workflows passed.

Headless Unity 6000.3.26f1 fixed 30 Hz forest route, temporary Editor wall-clock sampling. Two under-canopy intervals measured 55.47 and 51.39 ms including 36.74 and 32.67 ms in VehicleWorld.Update. A drilldown found a fresh build at 32.98 ms including 1.94 ms in PaintVerifiedBodySlots. These include cold method costs. The actual duplicated renderer scan was only part of paint. Vehicle staging differs on Android. The landing intervals were 37.81 and 38.50 ms, including 7.40 and 7.17 ms in TacticalAwareness.LateUpdate. Avoid attributing those intervals to a single callback. Verified removal of temporary timing instrumentation before validation.

Reuse the validated renderer list before wheel detachment and read the changed shared materials. Eight original and candidate GT swatch captures matched byte for byte in GLCore. Passed 228 Python cases, 468 renderer material, 328 bounds and 1011 authored validation checks, drive/system guards and two Roslyn Android symbol compiles against Editor references. Fresh hip-fire drop verified 114 contacts with zero oversize steps. No Android frame time or GPU measurement. Next reproduce redundant player coverage queries on rolling vehicle support changes, keeping immediate floor admission and old pin release.

## 2026-12-20 — Essential startup imports under pressure and combined match checks

[PR #357](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/357) merged as 4ce156da66dcaab77fa04abdc29a4b20028e598e from 9957f5d7145ff12d77b3d7984fe2de42bb3d9d8f on f7069b281fca06e76813836c5df73e9ccb28a305. Five PR workflows, branch sync and seven main workflows passed. Verified clean fast-forward, canonical main, tree f5320ac22da9b649ba0b34e51de87190367609d1 and combined QA source. The essential audio, weapon and loot channels each independently let a new optional load start during pressure on the parent. Larger phones now share the parallel request observations. A request after EarlyUpdate also prevents an optional controller from continuing in that pressured frame. Essential requests still start immediately. The constrained path remains separate.

Controlled C# tests cover concurrent model, sound, loot and weapon completion, healthy recovery and late arrivals. Passed 38187 Android policy assertions, 606 each for non-Android and Editor, 122216 mobile diagnostics assertions, 186 targeted Python tests and the mobile hotpath guard. Android and development variants compiled against Editor references. Compare any remaining #262 ideas to current main. Its old merge would duplicate newer work.

Unity 6000.3.26f1 headless Play Mode passed 39 vehicle edge cases and 236 combat feel checks. Four nonfatal front/reverse and moving vehicle fixtures recorded 116 HP and 2.065 m displacement. Fatal strikes credited the driver. The combined tactical run passed 417 checks over three matches and two restarts. All 100 stress health fixtures restored. In its 45 s stress window, 2698 frame samples had median 16.666 ms, p99 16.757 ms and maximum 17.485 ms. Maximum marker invocations were 0.203 ms for TacticalHUD.Tick, 0.050 ms for MatchDirector.Pacing and 0.0068 ms for TacticalSound.Publish. These are selected markers in a paced headless Editor, not the full director cost or Android frame delivery. No handset input, GPU measurement or APK. Next isolate any reproducible travel or landing cost outside this window. Recheck active work before edits.

## 2026-12-20 — Pending optional imports under Android frame pressure

[PR #356](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/356) merged as f7069b281fca06e76813836c5df73e9ccb28a305 from 2c6c43da9f275da4a81d7a34c5f321b51114785c on b8375b631a15a8f160132b3de21fc3bcaf6e1e18. All five PR, one branch and seven main workflows passed. Clean selected checkout fast-forwarded to the canonical main SHA. The verified tree ff72b62043ad53dac504502cd6b81f1920e13180 matched the two tested files.

The new replay failed on the parent when an 8 GB profile admitted a third optional import after pressure began with two requests still pending. Track parallel optional requests in EarlyUpdate and protect completion on recovery. During healthy frames, imports remain parallel. Replays cover 500 pending frames, repeated pressure changes, scene and model completion on different frames, new match reset and one poll per outstanding handle per frame. Passed 38157 Android streaming checks and 606 each for non-Android and Editor, 122216 mobile diagnostics assertions, 180 targeted Python tests, 19 separate evidence-auditor tests and the mobile hotpath guard. Android release and development symbols compiled against Unity Editor references. No APK or device frame measurements.

This selectively advances the optional model portion of #262. Its old branch contains overlapping changes and should not be merged wholesale. Next check essential startup audio, weapon and loot imports without delaying the critical requests.

## 2026-12-20 — Match recovery and input across flight and landing

[PR #349](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/349) merged as b8375b631a15a8f160132b3de21fc3bcaf6e1e18 from e9f770f364e83cbe5dfddf070ac09e7625012dbc on 7a16691f54b6064975b4af964d7bf42ee97d8532. Preserved the original c35a49c7b76f48241c289f20c2367db70f719269 and integrated current main. Three PR, two branch and six main workflows passed. The selected checkout was clean after fast-forward with canonical main and tree 0508893603c09b980771272fae49a4f4469999f2. Verified all 33 changed paths since #348 against the combined QA copy.

Unity 6000.3.26f1 headless Play Mode passed 155 tactical map and mobile HUD checks across three matches with two restarts, including Eject release after a competing jump, flight confirmation, cancelled steering, Fire travel (+7 px gave the expected +1.26 degrees) and reused finger IDs. Core gameplay passed 167 checks. The first two forest runs raised a Quick Search indexing exception in UnityEditor.Search.SearchDatabase. Repeated the suite using a separate AARIS_TACTICAL_QA_DIR for each process to disable Editor startup indexing. No exceptions in the four clean runs. All verified a shot, requested yaw, continuous hold, release and zero oversized camera steps. At 30/60 simulation Hz hip-fire contacts were 114/224 and maximum steps 0.5106/0.2604 m. Iron sights had 110/234 contacts and maxima 0.4667/0.2333 m. Maximum landing steps were 0.7000/0.3500 m. No APK, phone input, frame delivery or GPU claims.

Next investigate optional ResourceRequests that were already in flight before temporary Android pressure. #262 is a historical branch. Its district and pending-poll changes partly exist on main. Keep the newer scene handling and replay the missing transition separately.

## 2026-12-20 — Fire drag ownership and stable terrain detail

[PR #353](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/353) merged as 7a16691f54b6064975b4af964d7bf42ee97d8532 from 6bdadc90d4520fc043b52c44f9139945a839619e on a85b15b74f5a2807c7ef4bab7d49962cab7d2b8d. The branch retained original head 9a1cb90d6b3d45a71de0429289d6e9b43c4d6ca4 and incorporated main without rewriting history. Seven PR checks, both branch workflows and twelve main workflows passed. Verified clean fast-forward and canonical main with tested tree c187e5ee658550501c6feb97db7c578e67c5f09c.

Fire uses position history for drag and lift. Action buttons, vehicle buttons and canopy steering reject a new touch masquerading as a continued press. Only the active canopy thumb bypasses the redundant drag threshold. The 40 m pressure detail profile replaces the former 16 m and 12 m profiles and maintains the wide grass fade and the effective terrain tree LOD. The older primitive counts are historical. Reproduced and fixed the four-tile assertion at integration. The combined C# replay passed 122216 assertions including steady terrain tree LOD and grass fade during alternating pressure and the return to 48 m. Streaming admission passed 37138 Android-symbol and 606 non-Android checks per non-Android variant. The simulated visibility sweep still covered all 100 actors. No phone or APK test. Next check the combined flight and ground input transitions on #349.

## 2026-12-20 — Recurring misses and camera visibility costs

[PR #350](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/350) merged as a85b15b74f5a2807c7ef4bab7d49962cab7d2b8d from 05cc8601acfd242a8fb65a28ec619f65ada4d4bd on ffa74ba65c890a0f0e67d6ceaf0ca2d99b32833a. Verified selected checkout clean, fast-forwarded, identical to canonical main and tree 3b4afe72fac54377e5c3900948992f5a319405a9. Seven PR workflows passed, one native gate skipped, both branch checks and nine main push workflows passed.

Reviewed the alternating-window relief, time accounting for visibility-only wakes and rival weapon fit changes. Replayed mobile diagnostics at the exact PR source with 119584 assertions. The simulated camera sweep at 0.4 ms per probe serviced all 100 actors with two probes on a swipe, three on a quiet frame, one for an expensive probe and both immediate warp contacts first. Streaming admission passed 37138 Android-symbol and 606 non-Android checks per non-Android variant. No device performance measurements.

A trial merge with #353 reproduced a four-tile failure because the new coverage retained a 16 m assertion after the pressure budget moved to 40 m. Updated that PR with main and checked both the effective tree LOD and the wide grass fade under alternating load. The 16 m geometry table is now explicitly historical in that candidate. Pending final checks and integration of #353 and the flight input changes in #349.

## 2026-12-20 — Iron-sight shoulder at a terrain tree

[PR #348](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/348) merged as ffa74ba65c890a0f0e67d6ceaf0ca2d99b32833a from 44965fb4fe3ed5317be9708ffad89d2b4ce1dc33 on 5d0055d4e29b1584719f135b46d00dcfffcbb11d. Verified clean fast-forward, matching canonical main, tree 1ba489a8b2c63e65f669cae121dce5e3ab2ca574 and three files identical to the tested source. Four PR checks, branch sync and all seven main push workflows passed.

Iron sights keep the shoulder clearance correction. The scope pose, touch gains and landing transition are unchanged. Unity 6000.3.26f1 headless Play Mode with AARIS_FOREST_FIRE=iron verified a shot, hold, yaw and release after a native drop. Oversized steps fell from four to zero at both 30 and 60 simulated Hz. Maximum steps fell from 0.7518 to 0.4667 m and 0.6845 to 0.2333 m respectively. Landing stayed in bounds. A separate temporary 60 Hz run toggled aim eight times, with 206 contacts and zero oversized steps. Removed that variant. Also passed 236 combat feel, 167 core, 122 mobile HUD and 30 Python checks, mobile hotpaths and the two Android symbol compiles against Editor references. Device touch, frame delivery and GPU cost remain unverified. Check open mobile pacing and touch branches before further changes.

## 2026-12-19 — Hip-fire camera jumps at a terrain tree

[PR #347](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/347) merged as 5d0055d4e29b1584719f135b46d00dcfffcbb11d from b6366529b339826e6c9e1108f5544e1be8b1cd9c on 01935bb05a9971f496da3458b531e15534645870. Fast-forwarded the selected checkout. Local HEAD, canonical main, tree 91b6a16af9368b75e43a1f3ed6d73ed3a36fdb7e and all four files matched the tested source with clean Git status. Four PR checks, branch sync and 7 main push workflows passed.

The trigger used to cancel the swept shoulder correction, retreat and rebound limit for the same hip orbit. Hip fire now keeps these protections. The instant camera, active landing handoff, ADS, wall sweep, swipe scale, recoil and aim point are unchanged. Docs/ANDROID_MATCH_PACING.md describes the opt-in AARIS_FOREST_FIRE=1 test. It adds test-only health to prevent an early kill and checks a shot, uninterrupted Fire, yaw per drag and release. An exploratory run interrupted by a rival was excluded.

Unity 6000.3.26f1 headless Play Mode, same final probe on both versions, eight seconds of stationary turns at a native tree after a drop. At 30 simulation Hz oversized steps fell from 16 to 0 and maximum camera displacement per step from 3.3480 m to 0.5102 m. At 60 Hz the count went from 20 to 0 and the maximum from 3.3140 m to 0.2604 m. The candidate had 114 and 224 terrain-side contacts and maximum landing steps of 0.7000 and 0.3500 m. Both original no-fire routes passed with zero jumps. An unrelated Editor SearchDatabase indexing exception appeared on both sides of the fire comparison.

The core verifier still expected compact hit numbers to be disabled despite #333. Both HUDs now check correct visible damage and no pool changes for a hit behind the camera. Both verification modes passed 167 checks each including a blocked alternate and wall clearance. Mobile HUD passed 122 checks over three matches. Passed 30 Python checks, mobile hotpaths and Android plus Android development symbol compilations against Editor references.

These are camera-motion results. No phone frame delivery, physical touches or GPU performance were measured. Continue separating actual frame spikes from camera movement on forest travel and landing. The firing probe exercises the hip camera only. Check scope transitions near cover separately before changing any ADS behavior.

## 2026-12-19 — Sound direction when the minimap refreshes early

[PR #343](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/343) merged as 01935bb05a9971f496da3458b531e15534645870 from 6f5e6b567b6dd6d1aa65e319710cfc6414175c2b on 15a6c68fd271d8ffbeca58d77f188380158d3680. Fast-forwarded the selected checkout. Local HEAD, canonical main, tested tree a871462cae00f65aa99f020eb3278080190c7630 and both file contents matched, with clean status. Both PR workflows, branch sync and all five main push workflows passed.

Bounty changes and panel transitions can wake the HUD ahead of the 12 Hz sound poll. Previously the terrain rotated while the sound markers kept their old coordinates. The early draw now projects the last selection of at most six sounds, dropping expired and out-of-range cues without advancing the poll or pulling in new reports. No sensitivity or input changes.

Unity 6000.3.26f1 headless Play Mode failed at the 90-degree assertion on the base. Compact HUD passed 33 cases after the fix including +90, -90 and 180 degrees, delayed new position, range exit, re-entry and expiry. Android defines compiled with Unity Roslyn and Editor references. Passed 18 focused Python tests, mobile hotpath checks and both GitHub HUD checks. The selected host shut down during an initial broader run. That incomplete run is excluded. After recovery on the same host, a fresh QA copy passed 396 tactical and 122 mobile controls cases across three matches each. Both Unity invocations returned 0. The login shell returned 1 after explicit exit under errexit, also reproduced by an empty control without Unity. A separate successful verifier checked every case, Play Mode status and source identity. Use a final result assertion instead of explicit shell exit for this host.

Temporary pre-change probes did not reproduce the earlier tactical GC events during UI toggles or 900 instrumented LateUpdates. No probes committed. In the uninstrumented candidate stress fixture the tactical HUD tick had 163 observations, median 0.086 ms and maximum 0.724 ms over 899 headless frames. Frame-wide allocation includes Editor and QA work. These samples cannot establish player FPS, graphics cost or causation. Next prioritize isolating travel and tree-turn frame spikes with rendering or representative device evidence. Physical touch, actual Android frame timing and GPU cost remain unverified.

## 2026-12-19 — Compact radar during sustained gunfire

[PR #342](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/342) merged as 15a6c68fd271d8ffbeca58d77f188380158d3680 from d2a07e17376860ba611dc29851baf99472408f45 on 11290333c10a97fd473c16dc85ec3b02375f1de7. The selected Codespace fast-forwarded cleanly to the tested tree 3d22b0b28f75a21aadd014572189f3fdc429639b. All five files matched the Play Mode project byte for byte. Both PR workflows, branch sync and five main push workflows passed.

The compact radar previously picked the top six sounds and then hid gunshots, leaving no icons for nearby footsteps and vehicles when six shots outranked them. It now skips gunfire before ranking radar icons. The independent shot bearings, detailed HUD and expiry handling are preserved. The open full map uses a separate reusable six-event buffer in compact mode.

Unity 6000.3.26f1 headless Play Mode alternated six distant and nearby gunshots with steps at 20 m and a vehicle at 30 m. Both cues were missing on 17 of 34 redraws before and 0 of 34 after. Full map markers still held all six nearby shots. The focused run passed 27 checks and the three-match suite passed 396. Android defines compiled against Editor references. Passed 18 Python tests, mobile hotpath checks, 853,358 controlled runtime assertions and 164 enemy cue assertions. A temporary mixed-queue sweep covered 12,000 windows.

The calibrated recorder found zero GC.Alloc events on 32 warmed synchronous compact redraws on both revisions. This narrows the #340 investigation but does not attribute the wider LateUpdate events. Next isolate other tactical HUD activation and deferred canvas work during travel/combat. No APK, phone touch, GPU or device frame-time measurements.

## 2026-12-19 — Runway lobby and saved outfits

[PR #341](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/341) merged as 11290333c10a97fd473c16dc85ec3b02375f1de7 from 7d1a802ed17043bef927b405c2f91ca0ca5db39a on c0a4c29eb3b66baa25b3196b5d71776b26e79180. The selected Codespace advanced by clean fast-forward to the tested tree c0b0282c63aabdb83051e003946cebb88db64263. All 19 Unity asset and script files matched the Play Mode test copy. All 2,020 LFS files were materialized. Four PR and seven main push workflows passed.

The first build scene now presents the local idle hero on an original runway. Drag to turn, use two arrows to change between Vanguard, Firebrand, Ranger and Frostline, and press START to load the island. The last outfit is stored under `aaris.hero.outfit.v1`. Results return to the lobby. The existing island, 100 rivals and drop sequence are unchanged. Fixed a missing backdrop under URP depth priming and garment trim clipping during visual review.

All 16 source checks passed. Unity 6000.3.26f1 batch Play Mode passed the AarisLobbyQA round trip at 1280×720 with async flight enabled and 1600×720 with standard Editor settings. Checked rendered outfits, sunset, three controls, drag, wrapping, invalid saved data, one load on duplicate Start, the selected jacket on the island player and the return from a simulated win with time, audio and selection restored. Software OpenGL stalled on full island drawing. The successful runs masked island geometry only during the match in the Editor probe. The actual island scene and result UI ran. Android defines compiled for 116 sources against Editor references. No APK was built. Full island rendering, physical touch, cold launch latency and phone performance still require device verification. See Docs/ANDROID_WORLD_ENTRY_AND_RESIDENCY.md.

## 2026-12-19 — Multi-touch combat and Android diagnostic shortcuts

[PR #340](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/340) merged as c0a4c29eb3b66baa25b3196b5d71776b26e79180 from e3dc0df402804bbb11b5fa0d897e547137d4e9bc on c9ef24049c68f27b7e225dd045493ff2f5b76976. The selected checkout advanced by clean fast-forward and the tested tree and all six files matched. All three PR and 5 main push workflows passed.

Replayed the Android input handler from the base revision in C# with controlled contacts. Three-finger Fire enabled the performance overlay and four-finger Fire started CSV logging after a 1.3 s hold. The new guard checks battle-button ownership, stable contact IDs, phase and displacement from the initial hold. Movement beyond 2% of screen height cancels a diagnostic hold. Release below three contacts to rearm. Deliberate 1.2 s holds, reordered contacts and F8/F9 remain supported. Gameplay sensitivity and touch processing are unchanged.

Passed 25,465 C# diagnostics assertions, 46 focused Python tests and mobile hot path checks. Roslyn compiled Android symbols against Unity 6000.3.26f1 Editor references. A separate uninstrumented Play Mode run passed 122 mobile HUD checks including Fire dragging, camera scale, transfer and non-stacking across three matches. No APK, physical touch or Android frame timing.

Allocation investigation for #339 used temporary probes on the pre-fix gameplay code with controlled vehicle, loot, director and flight seeds. The managed thread byte counter was unusable. A native GC.Alloc recorder counted one retained array and zero quiet events. Across 890 measured callback passes it counted 99 events in 13 tactical awareness LateUpdates, 50 in two director Updates and 15 across six rival Updates. An Editor trace showed UI Image/Text activation under tactical awareness. The button LateUpdate and motor Update scopes had no observed events in this stationary fixture. The profiler readout itself allocated heavily in the QA tick. These are event counts, not byte totals or evidence of a regression from #339. Full-frame differences remain unattributed. Next isolate repeated tactical cue activation under controlled sound turnover, with independently calibrated counters and no profiler dump in the measured window. Preserve visible cues and validate any change. All probe scripts were removed from the test project before final verification. No probe entered the repository.

## 2026-12-19 — Camera ownership through touchdown and overlapping Fire contacts

[PR #339](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/339) merged as c9ef24049c68f27b7e225dd045493ff2f5b76976 from 57c45b40e4e1316d4a0a148e85ee6958081f8fbc on eab375dd043d43c2b4a9d5f8044b48dcbc286eae. The selected checkout advanced cleanly by fast-forward. Local HEAD, canonical main, the tested tree and five changed files matched. All four PR checks and eight main workflows passed.

A second finger on one Fire button can take over when the first lifts. The waiting position now follows that finger without steering, so a final lift before the first owned drag counts only the latest displacement. Touchdown passes the camera finger and last consumed pixel after the motor reset. Aborted drops and the stick retain their resets. The lens step and base sensitivity are unchanged.

Unity 6000.3.26f1 Play Mode reproduced both regressions before their respective fixes. The mobile HUD run passed 122 cases including a 12 px waiting drag and a 5 px release, non-stacking, left and right Fire, and medium swipe scaling. The player action, motion and grenade run passed including a seeded look contact across the production landing path. The tactical run passed 396 cases over three match starts. The first cold-import baseline reported a transient Editor message header error. The complete baseline rerun and final candidate passed. Also passed 97 focused Python cases, jump/contact and mobile hot path checks and a 540-case fixed-lens C# input sweep.

The 15 s tactical stress window used 100 logical rivals with fixture health, distance virtualization and repeated sound events. The baseline and candidate captured 899 and 898 frames, respectively. Headless Editor frame p99 was 16.766 and 16.755 ms, maximum 17.201 and 17.702 ms. Raw mean managed bytes/frame including Editor and QA were 10,305 and 11,723. These are single samples without attribution. Investigate using matched seeds and scoped allocation measurements. Keep distinct from the compact combat soak. No new FPS claim. Physical multi-touch, tree-turn GPU costs, the EasternPort IO outlier and landing performance on Android remain unverified. No APK built.

## 2026-12-19 — Mobile optics, hit feedback, rival movement and vehicle contact

[PR #337](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/337) merged as 19a9b91f2565be9ac4cb237e02b836fc4cb51864 from e98a5a84ca895cd86446b1a627c45f6fffb56541 on a18ee58a7d9589c110628634d9d82d27c7894180. [PR #338](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/338) merged as eab375dd043d43c2b4a9d5f8044b48dcbc286eae from 814e453decaea2752d07a1afb68ebad5da9e1b5b and only releases the culling test graph. The selected Codespace was fast-forwarded to eab375dd043d43c2b4a9d5f8044b48dcbc286eae with a clean status. All 2,020 LFS payloads matched pointer sizes and SHA-256 digests.

The scope moves close to the eye, keeps the measured reticle point while raising and matches the swipe response to the displayed lens step. The lock rejects rear contacts and limits lateral correction. The HUD combines actual HP loss by discharge and victim. Vehicle strikes retain driver attribution and check the previous bumper pose during deep contact. A retreat uses observed movement and two supported steps, including an alternate lane when a wall blocks the first. Far clothing uses consistent tones across optical tiers on the existing shared mesh. World geometry, roster and damage balance are unchanged.

Unity 6000.3.26f1 compiled 19 Android player script assemblies and 43 native shader programs per backend for GLES3, Vulkan and OpenGL Core. Controlled renders passed 58 checks, including occlusion at 240, 360 and 480 m. At 6x the brightness spread improved from 69 to 109, while the mean absolute RGB difference against the green test background dropped from 67 to 63. Vehicle Play Mode passed 39 cases. Three 100-slot encounter rounds passed 3,326 checks including perception, targeting and reset. The camera, contact, split-shot and close rear-muzzle fixtures passed. The integration rerun after #338 closed the Edit Mode test graph without the two prior output and shutdown warnings.

A compact HUD full-scene run spawned 100 rivals, used 300.017 s and captured 18,001 contiguous loaded frames. All 80 actual HP-loss events had reused markers and popups across 141 shots, 5 credited kills and 5 pooled visible crates. The seven weapon probes and five scope tiers passed. One early run missed the reused label assertion. This did not recur in the short rerun or the 300 s run. The short detailed HUD run also passed the distant rig retirement and rebuild checks. Headless Editor frame intervals were 16.729 ms p95, 16.751 ms p99 and 20.682 ms max, with one interval above 20 ms. The raw mean for Editor, game and QA combined was 158.7 B/frame. The fixture restores low player health, uses controlled encounters and the first-to-last shot window was 41.833 s. Nineteen rivals remained at the end. These figures do not establish handset FPS or sustained firefights. No APK was built. Physical Android touch, image quality and thermal testing remain open.

## 2026-12-19 — Green grass and stable distant foliage

[PR #335](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/335) merged as a18ee58a7d9589c110628634d9d82d27c7894180 from 36ca02c0a058f725b371357fa4e906ee983474e0 on top of #334. The selected checkout was fast-forwarded and verified against main.

Adjusted two-sided grass lighting and live blade colour, grass terrain tints, tree texture filtering, crown wind, angled billboard overlap and detached leaf visibility. Native meshes and placements are unchanged. The repeatable batch camera methods are documented in Docs/AARIS_FOLIAGE_REACTIONS.md.

Unity 6000.3.26f1 compiled 216 tree, 36 terrain detail and 6 falling leaf variants across OpenGL Core, GLES3 and Vulkan. Native landing checks admitted 31 of 32 sampled paths, matching the established result. Editor camera comparisons at 125 and 210 m reduced three-frame reversals from 64 to 34 in 108 frames. Dark pixels in the fixed grass-and-ground foreground went from 6.21% to 0.64%. Elevated views were also checked. Two tree compiler processes exited abnormally during shutdown after successful compilation. A final run with the test controlling Editor shutdown exited cleanly. The camera and contact checks exited cleanly.

No APK was built. Physical Android camera motion, frame time and sustained thermal performance still need device testing.


## 2026-12-19 — Android district loads during pressure and recovery

[PR #334](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/334) merged as 864af8732ac75329e161a6babc159f20f718a06d from 47fe3b1420198d18a6a21e9232fdc9c02f1ec095. All five PR and seven main push workflows passed. The selected checkout advanced cleanly from 3505a681471fa371fedc786ca0ab851f7a40c406 by fast-forward. The merged tree and both files matched the tested sources.

This advances the scene-specific part of #262 on current main. A district started before pressure could escape the Android work gate. A second failure let a new model load start during district completion on recovery. A 500-frame test now covers pressure, recovery, renewed pressure and completion. Requests begun on healthy devices allow optional work during healthy intervals. Requests begun under pacing maintain the existing IO fence through integration. The other import channels in #262 remain separate. Check the current implementation before carrying forward any of that older PR.

Passed 30,470 Android-policy assertions and 606 each with non-Android and Editor policies under controlled Unity stubs. All 44 focused Python checks passed including the Mono thermal harness, along with the additive streaming safety check. Roslyn compiled the game code with Android symbols using Unity 6000.3.26f1 Editor references. No Android build or device timing. The slow EasternPort request from #332 and the isolated warmup hitch still need controlled profiling. A useful next check is attribution of the managed allocation samples from #333 using the same combat scene, HUD mode and profiler settings before changing gameplay.

## 2026-12-19 — Touch, scope, combat feedback, foliage and terrain cover

[PR #333](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/333) merged as 3505a681471fa371fedc786ca0ab851f7a40c406 from b8d731bb09ce048384ec47ac956e5c3a29961446 after integrating #332. The selected checkout fast-forwarded cleanly, all 2,020 LFS files were present and the post-merge quick combat gate passed all 110 tests.

This restores confirmed hit feedback and safe-area HP in compact mode, adds camera-relative incoming arcs without new player-hit audio, and routes grenade cues through pooled 3D playback. Touch updates follow finger ownership. Optical transitions and small scoped pans update the sight and long-range presentation. A single terrain-fitted pose is used for preview and solid gloo cover. Canopy color and wind use the existing mobile pass. The roster remains 100.

Unity 6000.3.26f1 verified all five aim tiers, real damage in both directions, native terrain and blocker cases, launch/bounce/blast routing and isolated rendering. Isolated HUD checks passed at 1280×720 and 1600×720, including a right-hand bullet and 40/200 HP warning in the wide capture. The short rig test retired distant graphs and restored the original five renderers. The 180 s headless compact run covered 10,800 loaded frames. All 81 actual HP-loss events from player gunfire produced pooled numbers and hit markers. 162 real incoming events were observed. Loaded p99 was 19.50 ms, max 30.10 ms. Raw managed allocations averaged 9,363 B/frame, with a 34,910 B peak. Startup is separate and the warmup included a 36.79 ms frame. These Editor measurements exclude device rendering.

Full-world software rendering stalled during the first frame. Follow-up on Snapdragon 680 / Adreno 610 hardware should measure GPU/CPU frame pacing, long-session memory and thermal behavior, and confirm spatial audio on a real output device. No Android package or build workflow was requested.

## 2026-12-19 — District prediction after a stop or reversal

[PR #332](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/332) merged as c844e6bce16b245e8bf043357aa790ad534512d6. The selected checkout advanced from 51ac3da043e0a65eebb4fc2f9be2230f63581488 with a clean fast-forward. The merged tree and both changed files matched the tested sources. All four PR and six main push workflows passed.

An asynchronous scene cooldown can offset district polling from movement sampling. The original streamer requested an eastbound scene even after a stop or reversal. The new regression failed before the patch. The poll now samples recent displacement when at least 50 ms have elapsed since the movement sample. It preserves the periodic clock, speed cap and teleport/required-entry checks. Production sources with Unity stubs passed 164,757 Android-policy assertions and 164,696 Editor-policy assertions. Unity Roslyn compiled Android symbols with Editor references.

The temporary Unity 6000.3.26f1 headless probe drove a synthetic observer along a fixed approach and retreat at 0.5 m/frame through the real streamer with the two authored detail scenes. Each run recorded 4,380 frames across three returns each to CanalMarket and EasternPort. All 12 loads and unloads completed. First samples included startup (331 and 564 ms). Remaining peak frame intervals were 29.04 and 24.42 ms. The first run had an Editor Search startup exception. The repeat with startup indexing disabled had no logged exception. Neither run reproduced the 175.55 ms combat warmup hitch during travel. No claim about rendering or device performance.

One EasternPort request took 8,349.77 ms, including 8,320.16 ms deserialization and 0.67 ms integration. It completed on route step 694 after departure and unloaded on 711. Host workloads and caching varied. Investigate whether slow in-flight speculative loads delay essential detail or other native work on Android. Compare fixed routes in the full world under controlled load before changing budgets. Preserve visible proxies, collision and the shared operation fence.

## 2026-12-19 — Fire release and rival model pacing merged

[PR #330](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/330) merged as 7c254412b3e2e1118cf3c69b7034af6ab525e3c0. [PR #331](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/331) merged as 51ac3da043e0a65eebb4fc2f9be2230f63581488. The selected checkout advanced cleanly by fast-forward for both merges. Remote main, local HEAD, the tested Git tree and all six changed files matched. All five and seven respective main push workflows passed.

#330 shares native lift validation between Fire and free look, ignores canceled native Fire drag travel and skips unchanged HUD updates. Unity 6000.3.26f1 headless Play Mode passed 120 mobile HUD and 396 tactical cases. The fixed forest route recorded zero jumps over 120 and 232 obstructed frames at 30 and 60 Hz. Separate simulated pointer tests covered 90 release combinations and 600 stable frames.

#331 limits the detailed model builds in TickRival to one per match frame after existing budget checks. In a temporary instrumented 100-rival run, five calls took 9.82 ms combined in one frame. One model per frame reduced that burst, with visible proxies, simulation and physical receivers still independent. The production limiter replay and 11 rival distance tests passed. Short Play Mode confirmed retirement and restoration of hit receivers and the five-renderer model. Two 30-second uninstrumented combat runs recorded 1,801 and 1,800 loaded intervals with p95 of 16.741 and 16.730 ms. The first BotWake warmup intervals were 32.95 and 23.76 ms. Android symbols compiled with Roslyn and Editor references. No Android Player build or device test.

Pending investigation: one 175.55 ms warmup interval eight frames after the QA setup burst had no work or activity flags and 904 bytes allocated. It did not repeat. The first run streamed CanalMarket, the second EasternPort. Do not assume causality from asynchronous durations. Correlate district starts/completions to frame indices and repeat the same route before changing streaming. Benchmark actual Android rendering and input latency separately.

## 2026-12-19 — Fire release and HUD checks in progress

[PR #330](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/330) at 83f6c158ce110405f982e453642604adbc05b969 builds on merged #329. Both PR workflows passed. The isolated candidate passed 90 simulated native pointer releases, 600 steady HUD frames, three orphan recovery tests, the runtime native work fixture and Android/non-Android streaming fixtures. Unity 6000.3.26f1 compiled the candidate and is importing the project for the mobile HUD run. Pending Play Mode and forest sweep validation before merge and checkout sync.

In both earlier 100-rival captures the first loaded warmup frame included over 1 MB of managed allocations during fixture setup. The following frame recorded BotWake and RivalRig together (41.90 ms in the 1x setup). These are Editor observations. Separate QA overhead and rig cost before changing the Android budget.

## 2026-12-19 — Combat, controls and terrain merged

[PR #329](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/329) merged as 0feacc92ae9d23cbd36a4e69ea4ec056a9c63808 from 45246d0b65097092918b8dddb069ae446b5ca1f1. The selected checkout fast-forwarded from 9aa567e7b9ea642d2bf856d13174efa6513e16e4. Local and remote main matched, the tested tree and all 26 changed files matched, and the working tree was clean. All 10 applicable PR workflows and all 14 push workflows passed.

Either fire control now supports fine drag aiming. Held shots use the updated camera. Vehicle hits use closing speed, safe displacement and driver credit. Rivals can sidestep a visible approach when the exit is supported. The descent camera shows more of the island and blends at canopy opening. The leaf and grass tones are greener.

The merged code passed 295 source checks, 32 contact and gesture cases, 3,749 stance assertions, 118 HUD checks, 396 tactical cases and seven rendered slope cases. In 2,592 terrain frames across four slopes, measured leg clearance stayed at least 4.46 mm. Boot and sleeve overlaps stayed within 3.73 mm. In the forest camera runs, 352 obstructed samples showed no abrupt camera jumps. Two additional captures did not reproduce the dark background objects seen in one initial tree view. Check the first rendered view on hardware.

The 100-rival Unity Editor tests each sampled 1,800 combat frames over 30 seconds without a main-thread time or frame interval above 20 ms during combat. The standard accelerated setup had seven frames above that threshold before combat. A separate 1x setup experiment had eight such frames, with the largest interval of 41.90 ms during warmup. The 1x run recorded 129 accepted player shots and four credited eliminations. Review startup work and profile graphics, frame pacing and touch latency on a device. Android player C# compilation passed for 19 assemblies. No APK or Android device test.

## 2026-12-19 — Mobile combat and hillside testing

[PR #329](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/329) is ready for checks at 45246d0b65097092918b8dddb069ae446b5ca1f1 against 9aa567e7b9ea642d2bf856d13174efa6513e16e4. The occupied-car, swipe, stance, canopy framing and foliage changes passed the 295 source checks, 32 vehicle/gesture cases, 3,749 stance assertions, 118 HUD checks, 396 tactical checks and 2,592 real terrain measurements. The Linux Editor combat run with 100 rivals completed 1,800 loaded frames. Android player C# compilation succeeded for 19 assemblies in a temporary compiler environment. No APK or handset test.

Confirm current PR checks, remaining camera and foliage views, compare normal-speed setup against the accelerated setup, then merge and safely fast-forward the selected checkout.

## 2026-12-18 — Mobile combat and hillside audit in progress

Work continues on `codex/aris-touch-impact-landing` at 177693595b120453cf78db772a809f504132fdd4 from 9aa567e7b9ea642d2bf856d13174efa6513e16e4. Earlier candidates passed 32 vehicle and swipe cases, 396 tactical checks, 118 mobile HUD checks, 25 standalone C# fixtures, and forest camera sweeps at 30 and 60 Hz. The new map harness found leg, sleeve and coat penetration in motion that static portraits missed. The last complete sweep cleared four of five routes. The 17 degree route still had three outliers. The latest idle rifle, knee and drape adjustments await a full rerun. The session was interrupted during a separate seven-ramp graphics check. Recheck those photos and the new drop and foliage views before merge. No Android package or handset results.

## 2026-12-18 — Branch movement and mobile leaf clarity

[PR #323](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/323) merged into main as 9aa567e7b9ea642d2bf856d13174efa6513e16e4 from 499b331cd44e967e7a83c698a769b1eef176b7a7. The selected checkout fast-forwarded from 410f3dd8b4a71f577891e659cb4c5a18041e940a. The remote and local trees matched and all 13 changed files matched their tested SHA-256 values. The checkout stayed clean.

The Fast and Fastest wind tiers now share a twig bend with a longer range than tip flutter. Leaf joints stay pinned. The six texture biases, more precise UVs and green tint improve separation. Distant leaves skip a packed map read. Billboard, contact, projection and upload work is bounded. No changes to sound or placement.

Unity 6000.3.26f1 passed all 216 SpeedTree variants on OpenGL Core, GLES3 and Vulkan with zero warnings, plus six leaf variants and the native contact tests. All 12 focused suites and four applicable PR workflows passed. The historical tree photo job is scoped to a different branch. Fixed views at 8, 20, 25 and 30 m were inspected. In the 25 m view, single-frame luma reversals over 25 levels fell from 370 to 261 across seven samples. Over 1.03 s the changed pixel count remained close to baseline. A separate trial with anisotropy disabled on the color atlases softened the 30 m view too much and was discarded.

The software renderer had long stalls during the extended capture. The first 90 frames were available for motion review before the longer run timed out. Device frame pacing, thermal behavior and the final visual result on an actual Android handset remain unmeasured. No APK was built.

## 2026-12-18 — Mobile forest visibility and wind

[PR #322](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/322) merged into main as 410f3dd8b4a71f577891e659cb4c5a18041e940a from 6b50311eb768c007108c466417c1588bff6633f4. The existing checkout fast-forwarded from 4f2aa8d67e8d092f88688c6e125c7438ee695a7d. All 23 changed file hashes matched the tested source and the checkout stayed clean.

Independent flutter fades at 9–32 m while the canopy keeps swaying. The six leaf atlases use trilinear filtering. Conifer and Cypress use individually tuned coverage. Distant 3D leaves use vertex normals. The ambient fall radius accounts for resolution and field of view. New work yields to busy frames within the original deadline. Clearing a visible card no longer resends all its style arrays.

Unity 6000.3.26f1 passed 216 native shader compilation cases across OpenGL Core, GLES3 and Vulkan, six falling leaf shader cases and the native contact suite. Fixed-view captures use the real terrain, software GL and the Android quality approximation at 960 × 540 with 0.8 render scale. At 25 m, seven consecutive frames contained 393 transient luminance reversals above 25 levels compared with 1,157 on the base revision. Recheck frame pacing, GPU time and visual quality on a physical phone when available. This task did not build an APK.

## 2026-12-18 — Android setup passed and native build #182 started

[PR #319](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/319) merged as 4f2aa8d67e8d092f88688c6e125c7438ee695a7d with all seven checks passing. Run #180 stopped at APK_CODESPACE_BUILD_UTILITY_MISSING before starting Unity. The owner requested prerequisite setup and verification before restarting. [Setup #181](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/50288797006) installed Xvfb, xvfb-run, xauth and SDK 33, verified software OpenGL, active Unity license, JDK 17, NDK r27c, SDK 33/35, Build Tools 36 and the isolated test signer. The Android target is now API 35 and the minimum is still 26. Resource packing is checked before publication.

[Run #182](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/50289000797) from #321 is the requested fresh build. The selected checkout was clean. The actual Unity batch process, APK build method, Android target, nonempty editor log, both source revisions, all 2,020 LFS payloads and matching setup certificate were verified. Leave it running. The owner requested stopping at confirmed startup. Build outcome, package tests, release and physical phone installation are still pending.

## 2026-12-18 — New host rebuild requested for Aaris Test 0.3.6

The handset also rejected the separate compatibility variant. The reported size is consistent with the published APK. No device-side hash or detailed Package Manager failure code is available. Both releases previously passed emulator installation checks. The handset issue remains open.

The owner requested a fresh build on the newly selected Codespace and a stop after startup. The broker selection changed since #317. [Request #318](https://github.com/sundamunda299-rok/Unity-Game-Aris/issues/318) started [Android workflow #180](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/50285420488) from main 7567f071b0f5e5813eb65af61576820dd5a255d3. The workflow validated the selected host and entered official Android toolchain setup. This is a full isolated test build with release checks. Check this run before starting any further build. No release or handset success has been confirmed for this run.

## 2026-12-18 — Aaris Compat 0.3.6, Android install repair

The reported invalid-package message concerned [Aaris Test 0.3.6](https://github.com/sundamunda299-rok/Unity-Game-Aris/releases/tag/apk-test-50259019964-2). Its public download matched the original signed APK. The exact handset failure is unresolved without device diagnostics.

[Compatibility APK release](https://github.com/sundamunda299-rok/Unity-Game-Aris/releases/tag/apk-compat-50272303359-1) uses the same Unity source 7567f071b0f5e5813eb65af61576820dd5a255d3 and the same signing certificate. A separate copy of the generated Gradle project produced a shorter application ID, `com.aaris.fix.k33dfa0d465f9445d`, and compressed native libraries with extraction enabled. The Aaris Compat app keeps separate data. Version code 20261218. All 1,456 assets matched. Both ARM ABIs contain the six expected libraries. Only GNU build IDs changed in the two Swappy wrappers. The DEX string changes were confined to the three generated launcher resource class names. Android signatures v1, v2 and v3 and ZIP alignment passed.

[Release job](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/50272303359) used delivery branch commit ca3f73989db5b48e820365fa034bc80b82641485. Pinned Android 13 and 15 emulators installed and reinstalled the signed file with the reported 0.3.6 APK already installed. Both installed hashes matched, the Unity activity resolved and the original app remained installed. Android 13 also retained the old game and install fix. No gameplay or physical device result is claimed.

The delivery workflow is specific to this signed artifact. Main and the selected checkout remain at the game revision above, with a clean checkout and unchanged default package settings. Keep the original build and signer intact.

Public anonymous download returned HTTP 200 and all 448,694,098 bytes. The file matched both the tested candidate and the published SHA-256 `4bd4ac7fe5ebce7062a8593e78af293309b6bba4e58f8b43a8db04d8d8925536`.

## 2026-12-18 — Aaris Test 0.3.6, PR #316 and Android run 50259019964

Main and the selected Codespace are at 7567f071b0f5e5813eb65af61576820dd5a255d3. The checkout fast-forwarded cleanly from 250a96a. The tree 33a41c725a03fdf7e39d6f4544fe0fde84f08b0a matches the reviewed head e50fbb622b93a75432232fbf82afed21a2e0a6d2. All 13 applicable PR workflows passed. The historical feature-branch-only gunplay check was skipped. Verified all 2,020 Git LFS payloads, active Unity license, Editor 6000.3.26f1, Android modules, JDK 17 and NDK r27c.

Swipes rotate the camera arm, primary bot searches use a measured budget, blocked sidesteps pause, weapon indexing yields and unavailable district operations retry on a per-scene delay. Unity Editor passed 166 checks in each HUD mode, 3,749 stance assertions, 192 rival checks, 83 houses and 12 accessible roofs. Async launch remained masked until aircraft and rig readiness. The simulated forest route recorded 111 contacts with no discontinuity. Device FPS is unmeasured.

The first attempt stopped at the signing directory permissions check before launching Unity. The selected checkout now passes the required owner and mode checks. The isolated signing setup and reuse checks both passed. Attempt 2 of the same Actions run is the current request.

The requested isolated test build was dispatched through #317. Follow [Actions run 50259019964](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/50259019964) for the authoritative install tests and release outcome. Preserve the private test signer. Do not dispatch a duplicate. The current handoff precedes APK verification, publication and physical handset testing.

## 2026-12-18 — Match update merged in #315

GitHub main and the selected Codespace are at 250a96a51e58baf81ee84ea24962ac2d8e4546c7. The merged tree f8b18401dc2d4e321be116908ce605f739a01684 matches reviewed head 9ad9a0162d40c98005df6b679a7b03d3ea5c2b68. The checkout fast-forwarded from 17268b2 with no local changes. Verified all 2,020 LFS payloads. The 10 applicable PR workflows passed. A separate historical branch-only workflow was skipped by its own trigger.

Boarding, flight input, reverse movement, rival scheduling, room and roof supplies and weapon reuse are merged. Software-rendered Unity Play Mode passed the complete rival pose lifecycle with 710 constant-scale samples, including retained-rig reentry and pooled return. Four saved-house styles passed 31 motor cases. The final native diagnostic and terrain budget checks passed with all six flight and landing states serialized. Existing runtime terrain limits are unchanged. Additional C# tests cover measured secondary sight costs and allocation-free frame groups. No further source audit is pending for this task. No APK was requested or built. Android handset FPS and thermals remain unverified.

## 2026-12-18 — Offline Android match pacing and pickup checkpoint

Continue on perf/steady-drop-rivals-and-supplies at cb522928f8744d34de6ccf41b5bba01fca788e91, based on 17268b273a6c29adbffcdf82e1049850ff5473c6. No APK requested. Keep the existing full roster and terrain. The new floor transaction keeps one inert shot-effects cache and rebinds the next floor model. Unity 6000.3.26f1 Editor passed 192 rival tactics, 125 combat and 162 core assertions, both survival passes, same-frame swaps, the inherited ammo state, range, barrel fit and 14 native effects. The cover screen retained 278 blocking rays and ruled out 867 queries. An earlier real landing visit pass on 5865a36 sampled 12 roofs and 20 rooms, 32 weapons and 32 stock sites, full-inventory Gloo retention and no missed points. Local validation passed 1433 tests plus 2246 subtests and 25 C# suites. Runtime scripts compile with Android symbols against Editor references. Still open are the rendered lifecycle retry after a software driver stall, full map soak comparisons, household motor checks, final review and merge after the requested work interval. No handset timing or GPU claim.

## 2026-12-18 • Match pacing, motion and house loot in progress

Work on `perf/steady-drop-rivals-and-supplies` through `edb826d0095cd05aedee3a3202e1b39c41c35808` is based on main `17268b273a6c29adbffcdf82e1049850ff5473c6`. The activation mask, rig readiness, reverse gait, airborne controls, staged glide safety checks, room and reachable roof supplies, pickup model reuse and observed-cue searches are under test. Existing roster and map remain intact. Unity Editor exercised match loading, 30/60 Hz flight input, weapon transfers, room placement and the gameplay acceptance suite on intermediate revisions. Island route and C# admission fixtures also ran. The native rival motion check needs to measure aggressive closing before it evaluates the slow strafe. Recheck that sequence and the integrated match, inspect late camera changes, run regression checks and CI, then merge and sync the existing checkout. No device frame rates established. No Android build requested.

## 2026-12-18 — PR #312 merged and selected Codespace synchronized

[PR #312](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/312) was squash-merged into `main` at `17268b273a6c29adbffcdf82e1049850ff5473c6`. The selected Codespace was fast-forwarded from `b598423a` and verified against remote main. The checkout is clean, all 23 changed files matched the tested copy and all 2,020 LFS files are hydrated. The private test copy was removed.

Boarding keeps the island hidden until the aircraft camera and EJECT are ready. Flight swipes, bot scheduling and close-range tactics changed. Small homes receive distinct weapons, accessible roofs gain a weapon, and wall inventory starts at one and replenishes up to 15. The extended Play Mode visit test passed in six single-room homes and on all 12 stair-accessible roofs. Wall count advanced from one to seven. Earlier branch checks included 256 placement rolls, two fixed-step routes, a three-match restart fixture and 180 seconds of compact HUD combat. All six applicable pull-request workflows passed. No handset frame rate or GPU result is inferred from Editor checks. No APK build or release was started.

## 2026-12-18 — PR #312 validated through sustained combat

Source head `5a260d1` passed the applicable PR workflows. Dedicated Editor runs covered async boarding at 30 and 60 fixed steps, eight live loot locations, core gameplay and 180 seconds of compact-HUD combat with all 100 initial rivals. The 256-roll room fixture and three-match restart acceptance also passed during the branch work. A separate extended visit probe was interrupted by provider shutdown. Same-machine START #314 was confirmed and a fresh terminal check succeeded. Repeating only the extended validation in a separate temporary project. No device FPS claim or APK. Merge and verify the same Codespace checkout after final review.

## 2026-12-18 — Aircraft entry, house loot and rival pacing in PR #312

Ready PR #312 on `codex/match-entry-loot-rival-pacing` is at `5a260d10208201c73a99414bc82e15f94889e765` against `b598423a`. The selected Codespace checkout remains on its original revision during isolated validation. Initial Unity room, flight, input, rival and tactical probes passed. The latest revision adds paced auto-pickups and an opt-in asynchronous flight probe. Recheck those and current PR checks before merging and fast-forwarding. No APK or handset measurement.

## Start flight and home loot validation from b598423a

Branch codex/match-entry-loot-rival-pacing at d332c4f2c61d7fc33585c96d76c3311e3b5d7927 adds an Android boarding screen, aerial orbit changes, a one-wall starter and additional entry and roof loot. Confirmed the selected checkout at b598423a with 2,020 materialized LFS files. The isolated Unity import and 48 drop asset checks passed. Island placement validation, bot and frame pacing changes, review, merge and checkout synchronization are pending. No Android build was started.

## Merged PR 311 and verified b598423a on the selected checkout

Forest camera pacing, flight recovery and match loot improvements are merged into main at b598423a876aa13648f9ea3e425204a7f7197468. The existing detached checkout was fast-forwarded from 9292f938. Its clean status, revision, tree 95993ce5d963ea93d6a5414997b1491262fbbec5 and all 11 tested files match canonical main. Reclaimed only the disposable validation copies and isolated Python packages.

Eight applicable PR workflows passed. The branch-specific gunplay gate was skipped by its own condition. All 128 selected source suites passed. The 256-seed island test passed 192,000 placements, including 175 saved residential rooms, five landmark approaches and 36 expansion rooms. The final three-match tactical session passed 396 checks and confirmed both rerolls at all 180 saved addresses. The 30 and 60 Hz camera sweeps showed zero discontinuities. The airborne and ground query checks also passed.

The four-minute 100-rival headless run recorded 14,400 measured frames, p99 16.739 ms and maximum 21.224 ms. Separate warmup reached 56.651 ms. Software GLCore comparison details and limits are in Docs/ANDROID_MATCH_PACING.md. No APK was built. Handset GPU time, draw calls and actual device FPS are unmeasured. No merge or sync step remains.

## Ready PR 311 for forest pacing, descent and room loot

Ready PR #311 targets main at 9292f938be05f687f8d5ced8c25a316bbba764be with head 75c17ea367d24152a598fb957cf0c9c7c347b1ef. The published 11-file change matches the tested Git tree 95993ce5d963ea93d6a5414997b1491262fbbec5. All 95 selected regression suites and a managed Android-symbol compilation passed. Unity passed 192,000 placement checks and 396 tactical cases in three Play Mode matches. Both restarts changed primary and positions at all 180 saved packs. Up to 36 additional rooms are covered. The five non-traversal landmarks use their checked exterior approaches. The constrained software GL controls are in the pacing document. Awaiting the combat run, remaining QA, current-head checks, merge and same-machine fast-forward. No physical device measurements or APK build.

## Map pickup access and constrained render controls

Investigation against 9292f938be05f687f8d5ced8c25a316bbba764be. Fixed-step forest turns after a real eject and canopy touchdown showed zero camera discontinuities at 30 and 60 Hz. The constrained 50-tree GLCore controls measured about 20.5% and 29.0% fewer fragment invocations at the two tree headings with 16 m details in the busy tier. The slope and town changed little. These are software reference counts. The first three-match tactical run passed 396 cases. Additional player movement tests found the warehouse shutters block a normal approach despite valid interior floor and pickup checks. Rechecking a change using surveyed open approaches for the five non-traversal landmarks. The 175 residential room pairs retain their strict floor checks. Final validation, publication, merge and synchronization remain pending. No APK build.

## Forest turn and landing measurements on 9292f938

The current investigation reproduced camera-dependent rendering cost at one forest trunk on the saved island. In a 640 × 360 software GLCore comparison the two 28 m detail views used 19.72M and 12.78M fragment invocations. Changing only the detail radius to 16 m gave 15.45M and 9.14M. These counters describe the Editor reference, without phone frame or draw-call measurements. The candidate preserves normal and scoped ranges. The temporary Android flight/recovery and range changes passed 25,439 C# assertions. Initial room arrival tests now prioritize the correct primary and Gloo at every one of the 175 existing house rooms. Further rematch, dock and full scene validation, source review and publication are pending. Main remains at 9292f938be05f687f8d5ced8c25a316bbba764be. No APK build.

## 18 December 2026 | Forest and room arrival investigation

Baseline main 9292f938be05f687f8d5ced8c25a316bbba764be remains clean. A separate copy verified 2,020 LFS files. On the 30 Hz fixed drop route Unity recorded 97 terrain contacts and zero out-of-bound camera steps. At seed 0xAABBCCDD the existing scans chose the gun in the occupied room on 140 of 175 approaches from its canister and chose that room's canister on 142 approaches from its gun. Ten gun priorities went to another floor. A prototype uses the baked slab and partition to rank the occupied room first. Rendering comparisons, landmark floor checks, Android timing fixtures, native verification and review are pending. No Android build or release requested.

## 18 December 2026 | PR #310 merged and checkout synchronized

Main advanced from 6ba9857983d55b78dbb4237981de731f92924cdb to 9292f938be05f687f8d5ced8c25a316bbba764be via PR #310. The merged tree 8942aae075f2a94dd6e2dbf1f4f707dd7def89de exactly matches tested head 4f71e10feee491a3e7182d3789f8908490d3a65c. The existing selected checkout was fast-forwarded and stayed clean, with HEAD and origin/main at the merge. All 2,020 LFS payloads verified by SHA-256, totalling 4,503,726,352 bytes. The isolated Unity and source verification copies were removed.

- Four-tile terrain, global LOD and shadow passes, render target growth and vegetation recover on separate frames. The high view leaves at 115 m and re-enters above 130 m. A continuous turn no longer consumes the weapon stream window on reserved frames. Quiet flight can warm shared Gloo and medical meshes.
- Each registered room has a randomized weapon and a separate canister at least 2.5 m apart. Each item moves at least 1.2 m from its own last offline match position. The app session owns the previous roll. 32 layouts across 175 saved and 36 expansion rooms passed 23,200 placement checks. Play Mode passed 396 cases across three matches. All 175 saved rooms changed guns and moved both items on each restart.
- The forest approach and turn recorded 111 and 223 terrain contacts at 30/60 Hz with zero camera discontinuities. The graphical core verifier passed 149 checks. Pickup overflow, streamed-wall blocking and airborne collision checks passed. The Linux headless 100-rival run captured 10,801 loaded frames over 180.017 seconds, 157 accepted shots and 105 player damage events. The 62 source suites, Android-symbol Roslyn compile and eight applicable GitHub workflows passed. One historical branch-only workflow was skipped.
- For measurements and scope see Docs/ANDROID_MATCH_PACING.md. A real phone trace is still needed to quantify Android FPS and thermal behavior. No APK build or release was requested or started.

## 18 December 2026 | Island camera pacing and room loot in PR #310

Ready PR #310 targets main 6ba9857983d55b78dbb4237981de731f92924cdb from perf/aris-streaming-room-pickups at 4f71e10feee491a3e7182d3789f8908490d3a65c. The active game scripts match f62beb60a72a3c3ced1088c96157e95935da14f2. Staggered four-tile recovery, aerial threshold hysteresis, protected turn windows, shared quiet-flight room mesh requests and minimum room rematch distances are in place. Unity checked 23,200 placements in 175 saved rooms plus 36 expansion rooms. Three Play Mode matches passed 396 cases with 175/175 saved rooms changed on each restart. A continuous-turn admission comparison went from 4/10 starved cases to 0/10. The seven-view GLCore comparison is in Docs/ANDROID_MATCH_PACING.md. The latest Android-symbol Roslyn check, 25,423 mobile diagnostics and 29,453 Android admission checks passed. Extended combat, final-source rechecks, GitHub status, merge and same-host checkout sync remain. Phone performance needs on-device evidence. No APK requested or started.

## 18 December 2026 | Room separation and forest profiling in progress

Base 6ba9857983d55b78dbb4237981de731f92924cdb remains clean. Branch perf/aris-streaming-room-pickups at d4f58b0233398509f1feda8cd073802a4f379046 adds the seven-pose GLCore comparison and changes gun and Gloo position rolls on offline restarts. The original 30 Hz Editor route landed near ValleySettlement with 343 canopy steps and recorded 111 tree-side hits and zero camera jumps. The first project import reported an exception requiring classification. Rendering comparisons, new placement checks, gameplay, Android simulations and PR verification remain pending. No APK requested or started.

## 18 December 2026 | PR #309 merged and synchronized

Main 6ba9857983d55b78dbb4237981de731f92924cdb is the squash of b94e72fa08f5141ccdaf381cd5ad0d797897feda on b192c8a3f701d7b41ce11999e644798b52806831. Its tree matches 819bfc8ef1128b23d07a46827b8ac0362a01e80d. Eight PR checks passed and two were skipped. All eleven post-merge workflows succeeded. The existing checkout was fast-forwarded to match origin/main and stayed clean. All 17 changes matched their reviewed blob IDs. All 2,020 Git LFS payloads matched their SHA-256 hashes, covering 4,503,726,352 bytes. The temporary test project was removed.

Unity 6000.3.26f1 passed the fixed ejection, landing and tree-turn route at 30 and 60 simulation steps per second with 111 and 223 terrain-side contacts and zero camera jumps over the route bound. The original 30 Hz route was also within bounds. The ValleySettlement detail scene took 0.43 to 0.53 ms for integration in the Editor. Its longer asynchronous load duration must not be counted as one frame. All 149 core gameplay and 396 tactical cases passed. Three matches covered two restarts. All 175 original rooms changed gun and both positions on each restart. Registration covered 211 gun and canister pairs, including 36 expansion rooms. The production selector and generator also passed a 32,768-rematch seven-home fixture.

A full 100-rival compact HUD run passed for 180 seconds with 10,800 measured frames, 180 accepted shots and 46 real incoming damage events. Loaded frame p99 was 16.736 ms and max was 17.131 ms in the Linux headless Editor. The short rig lifecycle companion passed. Android-symbol Roslyn compilation passed with no errors or warnings. All 53 selected validation suites passed, including 305 Python tests. The warm index microbenchmark, tree variant compilation and gesture replay are detailed below.

Physical-device checks remain open for GPU frame time, lighting during close foliage turns, mobile memory pressure, thermals and actual frame delivery on descent. The Editor cannot certify phone FPS. No APK was requested or built.

## 18 December 2026 | PR #309 in verification

PR #309 reviews b94e72fa08f5141ccdaf381cd5ad0d797897feda from b192c8a3f701d7b41ce11999e644798b52806831. The 17 intended files match the reviewed tree 819bfc8ef1128b23d07a46827b8ac0362a01e80d. Eight GitHub checks passed and two were skipped. Android simulation passed 28,860 streaming admission assertions and the Editor and desktop variants passed 606 each. The fixture now drives production gesture handling, wind deferral and flight teardown through crossed screen positions and a sustained turn. The Android symbol build of 113 runtime files reported no warnings or errors.

The selected workspace shut down during a route test. Its original checkout stayed clean at the base. The same saved workspace resumed successfully and a new disposable test project is being prepared for the remaining Editor runs. The interrupted route is excluded. Main has not yet been merged. Phone profiling, GPU timing and visual confirmation on hardware remain open. No APK requested or started.

## 18 December 2026 | Forest turns and room loot in verification

Work on perf/aris-forest-rematches from main b192c8a3f701d7b41ce11999e644798b52806831 has reached 2b46b1e20557d5b1c555b037f1767fd02179b4a4. The existing checkout remains on the base while a disposable copy runs Unity 6000.3.26f1 tests. No APK or phone run.

The camera probe follows a fixed line through the native landing surface, then repeats yaw sweeps beside a real terrain tree. The base at 30 simulation steps per second had 111 obstacle contacts and no jumps above the test bound. The mobile foliage shader uses ambient lighting for indirect specular. All 192 requested shader variants compiled without errors or warnings. Actual mobile GPU timing and visual quality still need a phone.

Room selection avoids repeating the previous gun where alternatives exist. Floor priority and the Gloo visual pool were exercised in the real scene. A warm Editor benchmark with all 1,685 loot candidates selected measured 1,670 GC allocation events per index rebuild before the compact grid and one afterward. Across 128 rebuilds per version mean time changed from 911 to 139 microseconds. This measures the index alone. Flight cleanup and final regression tests are in progress.

## 18 December 2026 | PR #306 merged and synchronized

Main b192c8a3f701d7b41ce11999e644798b52806831 contains reviewed head cd5040b5b6c5eb78e057b892917cf35df1025212 on base c9c752dc26cf98423e3d91afd2f95fbcb0dc8a72. The main tree matches 73a73411d7ecef16ef38e0496d822f1d9eb1f6d6. Nine PR checks passed, two were skipped, and all eight push workflows succeeded. The existing checkout was fast-forwarded safely. HEAD and origin main match, the working tree is clean, all seven files matched SHA-256 and all 2,020 LFS payloads matched sizes and hashes.

The final code passed 149 Unity 6000.3.26f1 gameplay checks and a separate uninstrumented 60-second combat test with 100 rivals, 180 accepted shots and 3,601 frames. Headless frame p99 was 16.730 ms and max was 17.902 ms. The earlier 180-second sample before the last Editor-only extension reached 30.340 ms max. The fixed route improved the first on-foot frame and first shotgun install as recorded below. Both tree routes collected the upstairs gun and separate Gloo. Temporary project copies were removed.

Physical phone testing remains open for GPU, memory pressure, long sessions, and real frame delivery at the reported trouble spots. No APK build was requested or started. Keep the owner’s no-build instruction in effect.

## 18 December 2026 | PR #306 in verification

PR #306 reviews cd5040b5b6c5eb78e057b892917cf35df1025212 from main c9c752dc26cf98423e3d91afd2f95fbcb0dc8a72. The seven source and test files on the branch match the verified tree 73a73411d7ecef16ef38e0496d822f1d9eb1f6d6. The existing checkout stays on the base revision during tests.

Flight preparation spreads dormant shot effects, humanoid lookup and serial weapon texture requests across quiet frames. On approach, the ordinary pickup can complete any unfinished work. Mono Editor also spreads first-use compilation for ground poses, starter validation and held-gun alignment. Android C# compilation of 113 runtime files with IL2CPP symbols excluded the Editor preparation. No build or device measurements.

Unity 6000.3.26f1 headless passed 149 uninstrumented gameplay assertions. Controlled instrumented runs with the director active at the same heading and loot seed measured the first on-foot frame at 28.12 ms on the base and 11.67 ms on the head. The first shotgun install measured 13.15 and 4.03 ms respectively. The 30 and 60 step routes each completed eight camera sweeps by trees, the upstairs gun pickup and a separate Gloo pickup from 5 to 6. A 180-second 100-rival combat run passed before the final Editor-only starter preparation change. Pending the last uninstrumented combat run, required checks, merge and safe checkout sync.

## 18 December 2026 | PR #305 merged and synchronized

Main c9c752dc26cf98423e3d91afd2f95fbcb0dc8a72 contains reviewed head 2ca64cddb01190b5f27029e31110f5d8c9cdafdd from base ab8da76aaecf59edbf7b8473e85aae7727ebbdd4. The existing checkout was fast-forwarded and checked against the published revision. The working tree is clean. All 18 source and test files matched the reviewed tree. All 2,020 LFS payloads matched both size and SHA-256. Thirteen PR checks succeeded and two were skipped.

Terrain and tree detail recover one tile per eligible frame. The camera yields to swipes at touchdown. The final glide admits one ground weapon construction per frame. The starter pickup omits its never-rendered floor FBX. Nearby room pickups have priority within the existing cap. The first three rooms draw different primaries. Gun and Gloo positions vary by home and match within the tested clear space.

Unity 6000.3.26f1 headless checks passed 133 gameplay checks and 393 tactical cases over three matches. All 5,800 placements passed for 175 original and 36 expansion rooms. The live plan registered 211 gun and Gloo pairs. The upstairs route collected both items at both fixed step rates. Maximum camera motion after touchdown changed from 1.180 to 0.700 metres per 30 Hz step and 0.577 to 0.350 metres per 60 Hz step. Compact HUD combat passed 180 seconds with a starting roster of 100 rivals, 180 accepted shots and 10,800 intervals. P99 was 16.732 ms and the maximum was 23.677 ms in the headless Editor.

Some cold pickup and touchdown frames in the isolated route still took around 25 to 29 ms. No Android device timing, thermal or graphics claim. No APK build. On a future device run use the three-finger overlay and 60s now to record location, heading, flight phase and terrain-side contact. A terrain-side contact alone does not identify a particular tree.

## 18 December 2026 | PR #305 in validation

Base ab8da76aaecf59edbf7b8473e85aae7727ebbdd4. Ready branch perf/aris-room-streaming at 2ca64cddb01190b5f27029e31110f5d8c9cdafdd. All 18 files match the reviewed tree. This change paces forest and landing work, gives nearby room pickups priority, varies layouts by home and adds location and camera details to opt-in traces.

The hydrated map passed 5,800 placement checks and registered 211 weapon and Gloo pairs. An upstairs gun and its separate canister were collected in both route trials. The immediate starter retains a synchronous inventory transaction and avoids building a second FBX. Source and mobile fixtures pass. Rechecking the detailed HUD smoke test after preserving the five-argument drop entry point, the multi-match scenario and long combat run. Check CI before merging and synchronize the existing checkout afterward. Android rendering and on-device frame pacing are unverified. No APK build.

## 17 December 2026 | PR #303 merged and synchronized

Main ab8da76aaecf59edbf7b8473e85aae7727ebbdd4 includes reviewed head 833cf2369ce9b65c7c2af2a7f3bfddc3fd2a0863 from base 43f0cc11ed63f665d9c67e07359f1f200efbe348. The existing checkout was fast-forwarded to the merged main revision. HEAD and the published revision match, the working tree is clean, and all 2,020 Git LFS file hashes matched.

Camera retraction now sweeps the previous arm from the current pivot. Ejection eases into the new framing. Android admits one terrain tile expansion per available frame and suppresses new flyover loads. Each residential room rolls a gun and a separate Gloo pickup. Keep the collector exclusion when a player reaches a room before its loot streams. Other colliders still block the spot.

Unity 6000.3.26f1 headless validation passed 133 core checks and 5,800 placement checks across eight seeds. In Play Mode all 175 island and 36 placed expansion rooms registered both items. A controlled repeat of a previously blocked pickup collected the upstairs SMG, downstairs Battle Rifle and both Gloo canisters. Earlier camera and drop comparisons found 14 to zero jumps above 0.5 metres during eight standing turns. The compact HUD 100-rival run before the final pickup overlap correction passed 180 seconds and 10,800 intervals. Android and standalone game script compilations passed, along with mobile diagnostics and required PR checks.

Remaining evidence gap is real device rendering, thermal behavior and frame pacing. Occasional slow touchdown frames remained in the Editor. No Android package build was requested or started.

## 17 December 2026 | PR #303 in validation

Base 43f0cc11ed63f665d9c67e07359f1f200efbe348. Ready branch fix/room-loot-and-camera-pacing at 5c2da24947ca4059eabd514b7bf4155f6b27bb16. Changes cover the tree camera, aircraft exit, terrain recovery and per-room weapons and Gloo canisters. Eight seeds passed 5,800 placement checks in Unity 6000.3.26f1 across 83 island homes and 18 rotated expansion prefabs. Mobile diagnostics passed the interrupted recovery case.

Pending final native Play Mode checks at the current revision, review, CI, merge and verification of the existing checkout against main. No handset measurement or Android package build.

## 17 December 2026 | PR #302 merged and synchronized on main

Completed stationary turn clearance, Android gesture ownership during streaming and rival search direction from consecutive sounds. GitHub merged head 50e71c66f49617af8008624042d26f3f36a8683e as 43f0cc11ed63f665d9c67e07359f1f200efbe348 on main. The merged tree cf909e415bdf3c786e6bc0dc0377fd4e0050ec3a matches the tested branch. The selected checkout advanced by fast-forward and stayed clean, with all eight changed paths verified and all 2,020 LFS hashes matching. Five applicable pull request jobs and eleven applicable main jobs passed. All nine push workflows succeeded.

The four-tile headless Unity replay at 60 fixed simulation steps per second reduced the largest stationary turn step from 3.1715 m to 0.1775 m, with improvement at 30, 45, 90 and 120 as well. The 15 stop trials retained a maximum stationary step of 0.0001 m across 2,196 samples. Both combat runs passed. The 180 second run started with 100 rivals and recorded 10,800 consecutive loaded intervals, p99 16.729 ms and max 19.963 ms. The peak main-thread sample was 20.311 ms. Native gameplay 132, rival tactics 160, validation scripts 320 and all four runtime compiler configurations passed. The standalone configurations retain two unused Android field warnings.

No pending merge or sync. The disposable imports were removed. Reproduction steps are in Docs/ANDROID_MATCH_PACING.md. Live Android frame pacing, touch feel and GPU work remain unmeasured. No package build was requested or started.

## 17 December 2026 | Stationary camera replay and crossed touch input in PR #302

The tested branch head is 50e71c66f49617af8008624042d26f3f36a8683e on fix/steady-turns-and-rival-sound-trails against a0a9e00e5f652d0ddbb8a62cee52a32003710fe9. A fresh Unity 6000.3.26f1 import of the four-tile scene reproduced a stationary turn moving the camera 3.1715 m in one 60 Hz simulation step. The same replay moved it at most 0.1775 m after the change, with the same final player positions at all five rates. Native gameplay 132 checks and rival tactics 160 checks passed. Android and Android Development compiler checks passed, with two established unused-field warnings in standalone configurations. The branch also handles swipe ownership and consecutive footstep clues. Pending broader validation, the previous stop replay, combat soak, CI, merge and clean fast-forward verification. No handset profiling or package build.

## 17 December 2026 | Crossed touch gestures and fresh sound trails in PR #302

Saved [PR #302](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/302) head `1bac0d954a1b93f069b0ad4e8926f6df9e5e66db` on `fix/steady-turns-and-rival-sound-trails` from main `a0a9e00`. The fetched tree matches the source. Controlled C# replays reproduced the lost camera swipe and the stale doorway clue before the changes. The updated Android fixture passes 28,791 checks, plus the rival replay and two other configurations. Android compiler checks passed. Two known standalone warnings remain. Pending work includes a stationary yaw and resumed walk replay, native gameplay checks, final validation and merge. The first disposable copy with a transplanted Unity cache had missing script references. A fresh import is underway. The selected real checkout is unchanged.

## 17 December 2026 | Camera stop recovery and rival search merged to main

[PR #301](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/301) merged on top of #298 at `a0a9e00e5f652d0ddbb8a62cee52a32003710fe9` from `ccf3ac18e3400e8138d6d78172d8d12cc5b8b8a6`. Seven PR workflows and all eleven push workflows passed. The selected checkout fast-forwarded cleanly, its tree and all seven changed files matched, and all 2,020 LFS payloads (4,503,726,352 bytes) passed SHA-256 verification. The two follow-up disposable projects were released.

The detailed HUD run passed 130 gameplay checks including return from a tree, blocked alternatives and a clear shoulder. Native rival tactics passed 160 checks. The compact HUD run passed 180.000 seconds with 100 original rivals spawned and 33 surviving. All 10,800 loaded rows had the production director enabled. The headless p99 was 16.732 ms with a 21.816 ms peak. Both melee checks passed. The tests and updated camera replay measurements are recorded in the PR and `Docs/ANDROID_MATCH_PACING.md`. Code and sync are complete. Device rendering, thermal behavior and sustained Android FPS remain unmeasured. No APK was built.

## 17 December 2026 | Stop beside a tree reproduced and corrected in PR #301

PR #301 head `ccf3ac18e3400e8138d6d78172d8d12cc5b8b8a6` on `fix/steady-camera-recovery-and-search` is based on `c66684f`. The branch is saved on GitHub and its fetched tree matched the local changes. After a stop beside the trunk, the camera spring returned to a blocked shoulder when its timer expired. Across 15 matched Editor trials on the saved island with 100 spawned rivals, the maximum stationary camera step fell from 3.1622 m to 0.0001 m, with 2,196 stationary samples per version. Source fixes also cover old refresh-mode stalls and blocked searches across floors. C# replays, 160 native rival checks and 318 project scripts plus the movement simulation and map inspection passed, including 14 reruns with Unity Mono on PATH. Both Android symbol configurations compiled cleanly. The two standalone compilations each show the existing unused Android fields. Pending items are the repeat 180 s combat run, native core verification with detailed HUD, final Actions, merge and selected checkout sync. The first core invocation used the compact HUD and failed a detailed-only popup assertion. No APK build or phone benchmark.

## 17 December 2026 | PR #298 verification and follow-up regressions

GitHub confirms the #298 squash on main at `c66684ffa68028012fedf09e5d3d9a11c1e88ebb`. Its tree matches `fcaa0d3`. The selected checkout moved to that merge. Verified the completed 180.017 s headless match with 100 spawned, 39 survivors and 10,801 loaded samples, p99 16.728 ms, max 20.756 ms. Both melee paths passed. The separate irregular-step Editor walk finished at 30, 45, 60, 90 and 120 simulation steps per second. No Android FPS conclusion. Follow-up on `fix/steady-camera-recovery-and-search` is in progress. Tests reproduced stale double-present history when the panel changes and a repeated blocked sidestep after a vertical-only sound. Check stopping during shoulder recovery on the saved scene before publishing.

## 17 December 2026 | Armor-aware combat verification before merge

The real 180-second combat measurement on `91550bb` reached 10,801 loaded frames. The subsequent unarmored melee assertion failed with 194.5 HP remaining on an original rival. A surviving rival can carry supply armor. PR #298 head `fcaa0d389641b8027411f944e535daae706fe3f8` keeps live damage unchanged and now requires both 5.5 HP loss plus 4.5 vest wear and the original full 10 HP unarmored hit after recording. The compact smoke passed both assertions and rig retirement and reconstruction. The 22-file tree was verified by independent fetch. All 318 validation scripts passed on hydrated sources. All four runtime configurations compiled with only the two existing standalone unused Android field warnings. Ten GitHub workflows passed and one conditional workflow skipped. The repeat endurance run, irregular-step walk, merge and checkout sync remain pending.

## 17 December 2026 | Walking camera recovery at multiple simulation rates

PR #298 now points to `91550bb19bb2844f1ef1e70dfa270b33a220fe85` over `1acbbc1`. The return to the shoulder at 90 fixed steps per second exposed a second graze. A swept correction for losses over half a metre reduced that replay’s peak step from 0.91 m to 0.14 m. Original camera peaks over the same eight metres were 3.40, 3.38, 3.36, 3.34 and 3.33 m at 30, 45, 60, 90 and 120 fixed steps per second. The revised replay measured 0.42, 0.28, 0.21, 0.14 and 0.11 m. The native core fixture passed 127 checks including a blocked alternate, the smaller graze and wall clearance. GitHub shows ten applicable workflows passing, one conditional skip, and the fetched head matches the tested source tree. The longer 100-rival run, final validation, merge and checkout sync are pending. No phone FPS conclusion or APK build.

## 17 December 2026 | Walking camera and premerge verification

Ready PR #298, head `4c07c0a`, is based on `1acbbc1`. Ten applicable GitHub workflows passed. The branch-specific gunplay job was skipped. The final source passed all four runtime compiler configurations and the 318-script sweep. Matched Play Mode walks found a terrain-tree contact that moved the camera 3.35 m during a 7 cm step. The new fully swept shoulder correction reduced the largest camera step to 0.21 m with all 4,800 player samples identical. Native verification passed the blocked alternate and original wall and handoff cases. The compact combat smoke, health, feel, tactics and capture fixtures passed. The interrupted 300-second endurance attempt has no final result. The same selected Codespace was started again after confirmed shutdown and verified by a completed private command. Its clean project stayed at `1acbbc1`. Reimport for extra rate and endurance checks is underway, and the 21 proposed files were reverified against the branch tree. Merge and checkout synchronization remain pending.

## 17 December 2026 | High refresh and native island checks

Candidate `perf/steady-walk-rivals` contains code through `54c1263` and measurement notes at `0c44a08` against `1acbbc1`. All 318 project checks passed on hydrated input. Four runtime configurations compiled. Unity 6000.3.26f1 passed the 83-house patrol fixture for both revisions (1,980 patrols, 844 authored routes, zero mismatches, p95 17.6 microseconds per turn), all 98,304 exhaustive movement comparisons, 160 rival tactics checks, the bot integration test and the 3,000-sample capture export. Interleaved local movement query loops took about 26% less time in both runs. Total patrol time did not improve in that pair. Refresh-aware short and long histories include 90–165 Hz replays and display changes. Remaining work includes another walk with contact markers, the native diagnostics method, sustained combat, final publication and checkout sync. No Android handset timing is established.

## 17 December 2026 | Walking and rival validation in progress

Work in progress on `perf/steady-walk-rivals` at `04b16b7` from `1acbbc1`. The isolated Unity 6000.3.26f1 project imports the shipped island with verified LFS assets. Candidate display pacing, independent far silhouettes and rival sound investigation passed all 318 standalone validations and four runtime compiler configurations. A controlled 640×360 Unity GLCore software-renderer comparison reported 444 to 341 draw submissions twice at the start and 215 unchanged twice in the forest. These camera samples do not establish Android performance. Collision profiling, extended gameplay checks and final review remain in progress. No player build was requested or made.

## 17 December 2026 | Walking performance investigation and display pacing

The current task starts at main 1acbbc1447cc4030c39b5b187674b04696a9c5f1. Investigate intermittent walking stalls, reduce rendering and CPU work, improve rival behavior, validate and merge. The selected host matched the clean baseline. All 2,020 original LFS payloads matched their digests and a fresh Unity Editor import passed in an isolated copy. A controlled 30 FPS test with a single lost 90 Hz refresh every second failed the original optional work detector. A local candidate uses the cached display interval and passes the expanded mobile and streaming fixtures. Native walks, render and combat comparisons, complete checks, publication and host sync remain pending. No Android build requested.

## 17 December 2026 | Ground streaming, dormant AI and far building submissions

[PR #297](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/297) merged at 1acbbc1447cc4030c39b5b187674b04696a9c5f1. The reviewed head 1eb6abbb1a23ec34a30c2c06e3eb8bd8037dee58 on dd9b5d0a8ef7db32e732620b4f8ecc1a6aca74d3 and merged main share tree c0454d94e643bcfcc5bc1b14878f64a336c31fad. The selected Codespace fast-forwarded safely and the clean detached HEAD, 12 file digests and canonical main were verified. The sync used public HTTPS and left the configured remote unchanged.

The sparse ground regression previously failed outside the constrained profile. Repeated misses now reach the shared optional slot and speculative prefetch spacing from the first paced frame. Busy Android frames spend a third of the extra overdue AI allowance. Two simultaneous landing refinements are admitted and the next path resumes at its certified position. Severely overloaded wide ground cameras can drop combined proxies beyond 760 m. Zoom and flight restore visibility immediately.

All 318 independent scripts passed, including 25 C# harnesses. Four Unity 6000.3.26f1 reference compiles passed. Both Android variants were warning-free. Both standalone variants retained the two unused Android configuration warnings. Native contacts, the landing burst and 12 warmed camera renders passed. All 2,020 LFS files matched SHA-256. The GitHub head had 14 successful checks and two conditional skips.

At the saved start Mesa draw submissions went from 551 to 447 in both pairs. The forest view initially showed no reduction. Two 179.9 m walks per revision with 100 rivals had no gameplay errors and no interval over 33.4 ms. Pooled Editor p99 was 18.39 ms before and 18.83 ms after, so there is no demonstrated walking CPU improvement. A five-minute combat soak in the uninstrumented headless project spawned 100 rivals with six placed nearby. Across 18,001 loaded intervals the p99 was 16.75 ms and the maximum was 21.43 ms. Separate prewarm and loaded warmup maxima were 41.70 and 39.80 ms. The player fired 109 shots and received 36 measured damage events. The original 60-second baseline also had no loaded interval above 33.4 ms.

The Editor and Mesa results do not establish handset FPS or thermal behavior. No APK requested or built. A future device capture can follow Docs/ANDROID_MATCH_PACING.md. No merge or checkout sync remains.

## 17 December 2026 | Hero stance and ground contact

[PR #296](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/296) merged into main at dd9b5d0a8ef7db32e732620b4f8ecc1a6aca74d3. The reviewed head was e228d4e27ee4e7c1d1e067d845d021bd82f4960b on 993fb73a446d7b81e79a96f3736ec837a9acd84b. The merged Git tree matches the tested tree b6740b8da8e141eefd07751cd32c611c82fffbfb. Verified the selected Codespace fast-forwarded to main with a clean detached checkout. The canonical SSH alias was unavailable, so the fetch and verification used the public canonical HTTPS URL without changing the configured remote or any credentials. Its five changed files are byte-identical to the Editor test copy.

The tactical hero follows the evaluated animation when kneeling, lying down and pushing up. The leg solver accounts for the boot shape, support plane and the direction of each knee. Hand supports, coat seams, upright boot contacts and rifle posture follow the motion. Physical speed limits, collision dimensions, inventory authority, scenes and assets are unchanged.

Unity 6000.3.26f1 passed the new opt-in AarisPoseFrames.CaptureGroundContacts review with isolated player rendering at Southern Airfield. Across 504 frames at 30 Hz and 180 images, the lowest outfit sample was 2 mm above the runway plane. The old prone-to-crouch minimum was 195 mm below it. Peak lateral crouch knee offset dropped from 440 to 166 mm. The armed matrix had 30 images, complete telemetry and no knee flags. The native stance suite passed 3,749 assertions across four frame rates. The separate seven-case full scene slope review passed with 14 images and zero runtime errors. A startup indexing exception and an interrupted software capture were followed by clean reruns. All 40 targeted source and simulation checks passed.

No outstanding merge or sync action. Future coverage includes fast sprint foot sliding on uneven terrain, longer sessions and physical Android performance. No APK was requested or built. Keep the existing no-build rule.

## 17 December 2026 | Android match pacing, bot decisions and forest light

[PR #289](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/289) merged at `e6f5da6f2352856010bc5b23f4773b7c11d6358f`. [PR #291](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/291) merged at `993fb73a446d7b81e79a96f3736ec837a9acd84b`. Both changes are on main. All 16 main workflows for #289 and all four for #291 succeeded. The selected Codespace and local validation checkout were clean at the final main tree `40d144a033e15186d17c590f12c16c944f6bcb5c`. The tested tree shader matched the final checkout byte for byte.

The Android gate now measures synchronous supply and leaf work and can leave a recovery frame after costly operations. The late collider release queue rechecks current pins before disabling distant blockers. Equipment and gloo wall setup reuse material and component buffers. Rival searches prioritize the nearest eligible threats and reuse clear muzzle checks within one synchronous scan. Rivals search from confirmed sightings and vary sidesteps around cover. Vehicle and descent cameras account for the wall gap in the sweep. Tree lighting retains more indirect light in deep occlusion. Frame captures append the largest timed work section with its duration.

All 318 independent validation scripts passed, including the 25 C# harnesses. The controlled 4,096-roster replay kept attacker choices with 60,087 sight checks versus 69,441. All 2,020 LFS paths matched SHA-256. Four C# configurations compiled against 6000.3.26f1 references, including Android symbols. Static map, mesh and shader checks passed.

Unity 6000.3.26f1 ran two compact-HUD, 180-second headless matches at the first merge. Each started with 100 active rivals and recorded 10,801 loaded intervals without gaps. Frame P99 and maximum were 16.755 and 25.824 ms, then 16.756 and 21.992 ms. Neither loaded segment reached 33.4 ms. Both exercised five scope levels, seven weapons, real player fire, enemy damage and crate reuse. The first import produced two UnityEditor.Search indexing exceptions outside the measured match. Raw mean managed allocations were 4,213.5 B/frame then 169.8 B/frame with the same runtime code. Treat these as separate Editor observations. The detailed HUD bot integration passed 125 checks. The hitch capture retained 3,000 records with zero scoped allocation events. An isolated native probe checked 360 descent clearances and 48 search bearings.

The first billboard correction increased fragment invocations by 17.3% in a starting view on Mesa GLCore. The follow-up gives each tree one projection ray, rejects the opposite side and tapers redundant overlap while preserving the main face and top card. Compared with the shader at `02864a5a`, the final relative change averaged −0.11% across 21 views, ranging from −0.41% to +0.21%, with identical counts for vertex invocations and submitted primitives. Unity compiled all 192 final variants for OpenGL Core, GLES3 and Vulkan without errors or warnings. The comparisons cover software rasterization and shader compilation only.

Pending validation is a matched handset capture on Snapdragon 680 and Adreno 610 with tree transitions, cover, vehicles and a district crossing. Use the [Android match audit](https://github.com/sundamunda299-rok/Unity-Game-Aris/blob/993fb73a446d7b81e79a96f3736ec837a9acd84b/Docs/ANDROID_MATCH_HITCH_AUDIT.md) to reproduce the checks. There is no handset FPS or thermal measurement. No Android player or APK was built.

## 17 December 2026 | Android frame pacing, AI and pooled visuals

[PR #288](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/288) merged to main at `02864a5a639bd9da84fe1bee0e891c11295ffad2` from `3912b8eb9d70b53b34254518477c5806dba368b4`. The selected Codespace fast-forwarded to the same tree and remained clean. All 2,020 LFS payloads matched SHA-256. All 16 applicable PR workflows passed. The branch-specific historical gunplay workflow was skipped. All 20 main workflows passed.

The streaming gate remembers distinct large frame misses after debt repayment. The dormant heap checks time after the first costly turn and gives late work a bounded 1–5 ms catch-up allowance. The next expensive remote turn can wait, while close warp wakes retain priority. Audio and impacts share one surface scan. Dense supply rays reuse expanded storage. Recycled contacts get fresh ground probes. Finger rotation uses a clamped arc with a fallback.

Unity 6000.3.26f1 passed a five-minute full-scene run, 100 initial rivals, 18,001 measured frames, five scope tiers, seven weapon checks, crowded supply cover and clustered pickup. Headless P95/P99/max were 16.737/16.762/20.835 ms. Raw mean GC allocation was 160.7 B/frame. Also passed short rig return, VFX, diagnostics, 3,000 hitch samples, contact lifecycle, subject/contact shader variants, 21 software island views, Android-conditional script compilation, 25 C# fixtures and 1,426 repository tests. In the separate studio rifle distance check the base and candidate each measured 808 foreground pixels, below the 1,215-pixel threshold. Four preceding rifle photos matched byte for byte. Keep the distance gate intact and investigate its reference framing separately.

Pending evidence is a repeatable sustained Snapdragon 680 / Adreno 610 device capture across warm play, drops and restarts. No handset, APK or device FPS claim. See the PR for the controlled comparisons and limits.

## 17 December 2026 | Wide ground views and rival search bursts

[PR #287](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/287) merged to main at `7148eeb852654925659c005e7fdf554cf28393c1` from `b781132acddaa4c248c4d45aec942b4bb28f9645`. The selected Codespace fast-forwarded to the same tested tree with a clean checkout and all 2,020 LFS payloads. All nine applicable PR workflows and twelve main workflows passed. The legacy gunplay job applies only to its listed branches.

Under sustained pressure the temporary ground profile now follows the active camera. A wide view can shorten the vegetation range, while zoom restores the scope range immediately. Rival cover and decision queues also apply to mid-match slowdowns. At 10–15 FPS a severe physics burst allows two alternate searches and eight primary turns. Deferred decisions can take longer in a crowd.

Unity 6000.3.26f1 passed diagnostics, 3,000 hitch samples and 180 seconds of full-scene combat with 100 rivals, five scope tiers and seven weapon/scope checks. The Android conditional C# compile used Editor references. The warmed Linux camera probe saw 28.5% fewer submitted primitives in the forest, 83.6–83.9% fewer in an elevated open view and no reduction at the start. The high camera loses nearby grass. The existing permanent low-memory profile already used the shorter ranges. Device draw counts, FPS and thermal behavior still need the [phone comparison](https://github.com/sundamunda299-rok/Unity-Game-Aris/blob/7148eeb852654925659c005e7fdf554cf28393c1/Docs/ANDROID_STALL_RECOVERY.md). No player build or release.

## 17 December 2026 | Android stalls during island traversal

[PR #286](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/286) merged to main at `537b65482c2057f34c2c71908b84c31699ddc840` from `6def56cdc24324674c93fabd0b7b7d3a0282fd9c`. Nine PR workflows passed. The selected Codespace fast-forwarded cleanly and matched the tested tree, with all 2,020 LFS payloads present.

The active-frame replay reached critical relief after 8 seconds at 2 FPS (previously 24) and 9 seconds at 1 FPS (previously no decision in 32 seconds). Severe pressure holds predicted work and allows mandatory district waits to overlap with physics reservations. A critical wide ground view can skip the most distant building groups. Flight, scopes, near detail, cover and physics remain available.

Unity 6000.3.26f1 passed diagnostics, the 3,000-row capture and the 180-second compact HUD soak with 100 spawned rivals, five scope tiers and seven weapon/scope checks. The Linux Editor compiler also checked the Android conditional C# paths against Editor references. The isolated start and open views went from 65 to 13 and 43 to 16 eligible building material slots respectively. Hardware draw counts and FPS remain unmeasured. The next device comparison is in [Docs/ANDROID_STALL_RECOVERY.md](https://github.com/sundamunda299-rok/Unity-Game-Aris/blob/537b65482c2057f34c2c71908b84c31699ddc840/Docs/ANDROID_STALL_RECOVERY.md). No player package or release was produced.

## 16 December 2026 | Unstick outdoor patrols on the saved island

[PR #285](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/285) merged to main at `b6d9ca3e01c89512a7084c525b05a3c731c5426d` from `e2f2e0414f6c2c692f577ceec3f15ef3f1dccad9`. The selected Codespace fast-forwarded cleanly to the same tree. Five applicable PR workflows and eight main workflows passed.

New outdoor orders use the existing spatial index to steer around a blocking building. Active and cached corners agree. Unity 6000.3.26f1 ran all 83 saved buildings. On the original routes, arrivals improved from 1,806 to 1,980 of 1,980 with all 844 authored routes passing. Total simulated turns until arrival fell from 108,242 to 44,286. Each expanded run reached 3,948 of 3,948, including a separate 2.5 second delay before ordinary exploration. No collision samples, speed violations or replay mismatches. The 180 second loaded scene passed with 100 rivals, 39 player damage events and all five scope tiers. Android conditional compilation and 27 Mono checks passed.

The two UnityEditor.Search startup indexing exceptions remain outside the game code. The next hardware check is a 20 minute Snapdragon 680 trace and warm repeat as described in Docs/ANDROID_MATCH_PACING.md. Editor results do not establish device FPS. No package build or release.

## 16 December 2026 | Android match pacing, cover and equipped sights

[PR #282](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/282) merged to main at `cc9213211fde5bf76c272bd96cab598b1832d2f0` from `61c837469c8028705fd4ea5c95313a17728ec777`. The same Codespace fast-forwarded cleanly. Its tree matches the tested head.

On Adreno 610, recurring short misses at 45 and 60 FPS can space optional streaming work. A sustained retry can earn another recovery after a cool interval. The phone report now shows per-minute target ranges, worst intervals and counts relative to the paced budget. The director reuses checked movement candidates and rejects definite misses before exact cover tests. Close peeks account for the gloo wall corner. Equipped optics have a contrast rim before firing. The 16 pooled crate shells can share one beam mesh. Road edges and distant clothing use the existing shader passes.

Two compact 180-second Unity 6000.3.26f1 runs passed. The final head spawned 100/100 rivals, logged 240 live incoming damage events, 66 player hits and five verified scope tiers. In each of its three minutes the headless Editor p99 interval was 16.75–16.76 ms. The seven catalog entries passed full 200 HP tests. Both runs logged Editor search index errors on startup. The saved island kept all 2,824 route outcomes including 174 unresolved patrol cases and 844/844 authored arrivals. All 42,496 filtered box queries matched exhaustive checks. The final patrol run averaged 20.8 µs per decision versus 22.1 µs on the base. Device performance remains unmeasured.

All six applicable PR checks passed. Unity passed native render, shader, gameplay, encounter, cover, health, optics and capture tests. Android conditional compilation and 26 C# runners passed. 794 local tests passed and the remaining thermal worker test passed on Unity Mono. Next verify a 20-minute Snapdragon 680 trace and warm repeat using Docs/ANDROID_MATCH_PACING.md. No package build or release.

## 16 December 2026 | Android refresh changes, swipe feedback and delayed cover actions

[PR #281](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/281) merged to main at `67ad23c31182af76e930d5a6e710ebc63a13a803` from `5effd194c23972632217cc5595f0ffd13137fc45`. The existing Codespace fast-forwarded cleanly. The merged tree matches the 16 tested files. PR checks had 11 passed and 2 skipped. Main checks had 13 passed and 2 skipped.

Current and proposed frame budgets share display samples. Thermal forecasts retry transient gaps. The report writer reuses UTF-8 storage, and interval analysis separates measured FPS from the ending display target. A fast swipe now invalidates a stale miss. Sheltered rivals retain their planned peek through delayed treatment. Roster, map and damage settings are unchanged.

Android-conditional C# compilation, production replays and 564 targeted tests passed. Unity 6000.3.26f1 passed the full scene, health, combat feel, bot integration, tactics, encounter reset, frame benchmark, diagnostics and hitch capture. The compact 180-second Linux Editor run started with 100 rivals, covered all seven loadouts and five sight tiers and registered 52 player damage events. The recorder exported 3,000 of 3,000 controlled intervals. The standalone warmed file append measured 1,712 managed bytes compared with 7,072 for StreamWriter.

Pending device verification remains the 20-minute Snapdragon 680 capture and the warm repeat described in Docs/ANDROID_MATCH_PACING.md. No device performance claim or package build.

## 16 December 2026 | Android cadence recovery, cover and equipped optics

[PR #280](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/280) merged to main at `199a1daa22c64ac8965c861efe07ade5da77a2c9` from `cf6497aacaf3b9929365edf005c1a67f3fb672f9`. The existing Codespace fast-forwarded cleanly and the merged tree matches the tested head. Fourteen PR checks passed and two were skipped. On main, 15 checks passed and two were skipped.

The Adreno 610 governor can recover a proven fast target once after sustained cooling. Physical sight queries check the first collision, grounded cover uses a bounded nearest-first search, and a blocked rival wall can retry once with a fresh placement check. Nearby loot markers share a slope-aligned mesh. The compact HUD shows fitted magnification and direct visibility feedback on draw. The existing 200 HP and seven catalog profiles produced 15–23 landed rounds to defeat a fresh rival in isolation. All 100 slots and the saved world are intact.

Unity 6000.3.26f1 ran the final compact scene for 180.017 loaded seconds with 100/100 spawned and 43 live incoming damage events. All five sight tiers passed. Across 10,801 loaded Linux Editor frames, p99 was 16.755 ms and max was 17.487 ms. The capped baseline p99 was 16.758 ms. Handset stalls were not reproduced. The 538 targeted regressions, three 100-slot rounds, camera marker fixture, 129 shader variant checks and Android conditional C# compile passed. No APK was built. The remaining evidence is a real Snapdragon 680 sustained trace using the route and controls in Docs/ANDROID_MATCH_PACING.md, including the next match on the same warm device.

## 16 December 2026 | Island queries, sustained patrols and frame diagnostics

[PR #279](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/279) merged to main at `69ca11d4aef444efdc8da7ff8e9377906d39ae93` from `2c0e1f946b791ca8ee8f5048e13f20cce7971482`. The existing Codespace fast-forwarded to that exact revision with a clean checkout. Eleven applicable pull-request workflows passed, one branch-specific check skipped and all 14 main workflows passed.

The 32 m collider grid, authoring tool and saved scene agree. The 55 m activation distance, 295 references and all four native terrain checksums were preserved. The island fixture matched 11,800 sight and 5,900 nearest-hit checks to exhaustive cover scans. In the same 1,980 ordered patrol cases, 1,806 reached their goal compared with 1,658 on e8b7c3d4. No previous arrival was lost. All 844 authored traversals completed with zero collision, speed or path replay errors. Of the 174 unresolved patrols, 166 reached the turn limit and eight released the order. Additional direction reversal experiments regressed existing routes and were excluded.

Unity 6000.3.26f1 ran the final game code for 180.017 loaded seconds in the compact HUD test. It spawned 100/100 rivals, recorded 35 live player damage events and verified 5/5 scope tiers. The 10,801 measured Linux Editor frames had p99 16.776 ms and maximum 19.086 ms. The Adreno 610 profile and terrain recovery fixture passed. Android conditional compilation passed. No APK was built. Handset stuttering was not reproduced or ruled out. Next field evidence is a sustained Snapdragon 680 trace from the first minute through the late match, including thermal status, frame timings and the new interval markers documented in Docs/ANDROID_MATCH_PACING.md.

## 16 December 2026 | Crowded encounters, equipped sights and sustained frame diagnostics

[PR #278](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/278) merged to main at `e8b7c3d4b8287ef8999738b242fe08152ac4c6d9` (tested head `27812f799e51069c5bddb474bae5ecb043d5c054`). Verified the existing Codespace on clean main with the same tree as the reviewed head and matching origin/main.

Kept the full world and 100 rival slots. Bounded fallback sight searches independently of primary decisions, spaced speculative prefetch after repeated misses, instanced compatible gear, filtered track detail and adjusted distant shading. Equipped sights now appear before firing. Applied the catalog's 200 HP rival balance to rival duels and staged reusable cover during contested reloads.

Unity 6000.3.26f1 passed compact full-scene runs of 128 and 180 seconds, a detailed rig return run, and native combat, shader and render checks. The final 180-second Linux Editor run spawned all 100 rivals and recorded 10,801 frames and 103 incoming damage events. The reported phone slowdown did not reproduce in the Editor. No APK or release. Next verify consecutive matches on Snapdragon 680 with the minute summaries in [the device check guide](https://github.com/sundamunda299-rok/Unity-Game-Aris/blob/e8b7c3d4b8287ef8999738b242fe08152ac4c6d9/Docs/ANDROID_MATCH_PACING.md).

## 16 December 2026 | Android pacing, rival combat and HUD

[PR #276](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/276) merged to main at `e4b5b6fb7d887201968bee16210e75e099f0f5c2` (reviewed head `d6aff3af713edfe628f8bf2f193c4e0e6f666f5d`). The existing Codespace was fast-forwarded and verified clean against origin/main.

Kept all 100 slots and the map. Updated frame pacing for the Adreno 610 profile, camera wakeups, collision pose publication, mobile surface lighting and instanced rival colors. Equipped weapons show a hip reticle. Full-health 200 HP rivals take at least 15 player rounds with per-weapon scaling and can reload and peek behind their own cover.

Unity 6000.3.26f1 Android C# compilation, native shader variants, combat, cover, HUD, render and rig checks passed. Two 180-second compact HUD runs spawned all 100 rivals. The headless Editor did not reproduce the handset slowdown. Pending device validation includes frame times, heat, memory, draw calls and visuals over consecutive matches on Snapdragon 680. No APK build or release in this change.

## 16 December 2026 | Aaris Test 0.3.5 published

[Direct APK](https://github.com/sundamunda299-rok/Unity-Game-Aris/releases/download/apk-test-49781639084-1/AarisGame.apk) · [Installation report](https://github.com/sundamunda299-rok/Unity-Game-Aris/releases/download/apk-test-49781639084-1/AarisGame.install-report.json) · [Passing release run](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/49781639084)

Version code 20261216. SHA-256 `4f10f4a8775d8cc5fa570fa17d25da3a19bb8fc9958c76a9a590a72bc8dfb0f8`, 551381943 bytes. The release tag points to the original [Unity build source](https://github.com/sundamunda299-rok/Unity-Game-Aris/commit/91395b86a7bf499af4ccd67812966abc30771656) after PRs #272, #273 and #274. [PR #275](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/275) updated only the installation test, workflow and docs. The selected Codespace and main were verified clean at `4d70794da3844380c5723d5245bef3b5b6227880`.

The retest verified the successful native build and transfer of run 49768301468, the pinned certificate, original source and the same APK hash. Android 13 and Android 15 emulators with ARM64 translation passed fresh install, same-file reinstall, installed digest and Unity launcher resolution. Android 15 also verified the prior 0.3.4 remained installed with the same digest. GitHub's public asset digest matches the built APK. The public direct link and report both responded. No further build required.

The original test signing key was unavailable on the replacement host. The new isolated Aaris Test uses separate data. Retain its signing key privately on the selected host for future updates. Do not remove previous installations. Actual gameplay, FPS, thermal behaviour and installation on the owner's Snapdragon phone remain unmeasured.

## 16 December 2026 | Verify existing signed Android candidate

[Native build 49768301468](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/49768301468) completed Unity compilation from `91395b86a7bf499af4ccd67812966abc30771656`. The 551381943-byte candidate has SHA-256 `4f10f4a8775d8cc5fa570fa17d25da3a19bb8fc9958c76a9a590a72bc8dfb0f8`. API 35 signature verification, v1 through v3, 16 KB ZIP alignment, 12 native libraries, transfer and API 33 installation passed. The API 35 test exited after device startup without a specific diagnostic. No release was published by this attempt.

[PR #275](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/275) merged at `4d70794da3844380c5723d5245bef3b5b6227880` after all three PR workflows passed. The Codespace is synced and clean. Game and build inputs are identical. Signed artifacts can now be rechecked after an installation-stage failure using a verified original run, signer, APK hash and source history. The installed digest is measured directly on each emulator.

[Retest 49781639084](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/49781639084) is running against the exact candidate. Check results before further action. APK publication and independent verification remain pending. No physical device or gameplay claim.

## 16 December 2026 | APK build from the corrected vehicle record

Attempt 2 of run 49758582384 stopped during Unity serialization. Only the Android player had the public vehicle deadline. No APK shipped. [PR #274](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/274) moved the session timer out of serialization and added a regression test. All eight PR workflows passed. Local validation passed 1,424 tests, 2,226 subtests, 22 signing tests, the vehicle plan checks, mobile hot paths and the streaming fixture with 100 bots.

Merge `91395b86a7bf499af4ccd67812966abc30771656` is verified on main and the clean selected Codespace. [Build 49768301468](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/49768301468) started from this merge with the previously verified isolated test signer. Check its status before any further build. Unity compilation, packaging, Android 13 and 15 emulator installs and the final download check are pending. No physical phone or frame rate evidence yet.

## 16 December 2026 | Android 0.3.5 build in progress

The owner explicitly requested this build and Android 15 installation checks. [PR #273](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/273) merged at `f4aba80e5f1aa2ae12af7fa688c418c96847ec33` after six successful workflows. The existing Codespace fast-forwarded cleanly from #272. The second attempt of [run 49758582384](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/49758582384) is running on that commit. Check this attempt before any retry. Do not dispatch a second build while it runs.

The new host lacked the previous test key. The reviewed isolated-test profile selected a new side-by-side Aaris Test identity without changing earlier releases. The first attempt stopped on Git directory permissions before creation. The Git directory was owner-verified and its group and other write permissions removed. The unchanged signing helper created and reused one private key with the same public certificate in both checks. All 17 hooks were preserved.

The official Unity Android modules, licence, JDK 17 and NDK passed preflight. CLI setup could not restore a previously missing install destination after extraction. The managed Android Editor was selected and the persistent Linux Editor was retained. Host Xvfb and xauth passed a launch check.

The APK workflow now validates signatures for API 35 in addition to the existing checks. Each clean Google APIs emulator must install and reinstall the exact candidate, verify the launcher and pull back identical bytes. The Android 15 run must retain the previous 0.3.4 package alongside this new ID. At this checkpoint installation, publication and the independent download check are pending. No physical phone result.

## 16 December 2026 | Nearby bot encounters, sustained turns and parking

[PR #272](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/272) merged as `266335a257915e20fc6ecf09988a8d5ff3495828` from `000621681ddf9bf5b81ae998d83b22957469791d`. The existing Codespace was fast-forwarded on main. Its HEAD, origin/main and GitHub main matched with a clean checkout.

Preserved all 100 passengers, terrain and match rules. Close targeting and real hits schedule one priority rival with a supporting actor. The four approaches use delayed cover reactions, finite stock, interruptible healing and checked peeks. Tracking queries are spaced while final contact and shot checks remain live. Landing preparation starts earlier. Long pans now leave a measured opportunity for due work every fifth frame. The existing four-model fleet rotates by catalog weight across unchanged seeded locations. Blue overview hints identify planned parking and green markers indicate nearby live vehicles.

During an injected ten-second continuous fast turn from match seconds 25 to 35, admitted ground actors stayed at 13 on the base revision and increased from 16 to 36 on the change. Both simulations reached 100 by second 60. This measures progress through the scheduler, with different initial seat timings, and does not measure device FPS.

Unity 6000.3.26f1 in a temporary Linux project compiled the runtime with Android release and development symbols. Both automatic and manual Play Mode routes on selected constrained Android code paths reached 100 exits, 100 open canopies and 100 spawned rivals. A paced visit to the 44 selected locations found 19 garage and 25 roadside motors across the four styles. Controlled hit, wall support, obstruction, inventory, medkit and edge selection probes passed. Native QA passed 125 combat checks with the detailed QA HUD enabled, 157 tactics checks and 22 vehicle edge cases. The isolated mixed-distance benchmark moved all 100 actors with 97 virtual bodies.

All seven tree prefabs showed crown motion, stable lower root pixels and stable repeat frames in software OpenGL. Unity compiled 192 wind variants across OpenGL Core, Android GLES3 and Vulkan without warnings. Local validation included 1,423 Python tests, 2,226 subtests, 25 executable C# harnesses and terrain-backed checks on 12,000 planned seats. Sixteen PR workflows passed. The branch-specific native gate was skipped.

The headless Linux match did not reproduce the reported persistent phone slowdown. The Editor search index raised an initialization exception outside the match. No APK was built. Physical Adreno 610 frame-time percentiles, heat, memory pressure, touch input and repeat-match behavior remain unmeasured.

## 16 December 2026 | Android road and garage vehicle arrival

[PR #271](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/271) merged as `5999f458303042511f62c383fb148898cee7b36a` from `f9bf10429b1fae930b73dc8b8f1366d9c1c64044`. The tested tree is `2956cd5d7af6be1c0476d315518b454a15616583`. All nine PR workflows and all twelve push workflows passed. The existing Codespace was fast-forwarded and verified clean on main at the merge revision.

On paced Android devices, eligible embedded-wheel cars beyond 12 metres can fit a single hidden shell before ground validation and physics registration. Existing cars retain their place until the new motor and wheels are valid. The fleet shares a brake mesh. Parked cars retain their original lenses. Approach can prepare illuminated overlays, with immediate fallback on entry. No changes to the 44-car plan, 100 rivals, map content, Gloo walls or flight mechanics.

Both Android-symbol C# configurations compiled against Unity 6000.3.26f1 references. All 1,423 Python tests, 25 executable C# harnesses, five audits and C# syntax checks passed. A temporary headless Editor fixture exercised all four car models with simulated Android settings, including repeated entry, clearance rejection, leaving range, expiry, component disable and low memory. Map QA used the four original TerrainData assets verified against their LFS hashes, including their tree and rock instances. The simulated 6 GB fixture approached each location separately in a single random plan. All 44 cars loaded and accepted a driver, including 27 on roadsides and 17 at garage points. This test isolated terrain placement and did not include the full scene's building and actor colliders.

A cold Editor comparison measured 44.30 ms for the original first car update and 16.90 ms plus 24.86 ms across two updates after the change. Instant boarding before an approach sample took 9.86 ms versus 5.59 ms. These are instrumented method times in a controlled fixture. They exclude rendering, and the Editor still logs its known SearchDatabase startup exception. No APK build or physical Snapdragon 680 test. Next measure sustained frame times, loading, instant boarding, temperature and memory across two complete matches with 100 bots on the target phone. Follow the existing no-build instruction until the owner explicitly requests a build.

## 16 December 2026 | Android landing performance, garage coverage and Gloo walls

[PR #268](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/268) merged as `aac848e20e0a61c998558c46a9bc9b2b2d074499` from `0b36b352705228f279cd009f95bcdedbab5c9a36`. The reviewed tree is `72217493379067fe172278c8b899367e03c56e30`. Fifteen PR workflows passed and one conditional workflow skipped. All 18 push workflows passed. The same Codespace fast-forwarded to main and matched origin with a clean checkout. Size and SHA-256 checks passed for all 2,020 Git LFS objects.

The Adreno 610 profile uses a 0.72–0.80 world scale in flight and for recurring hot misses, with a CPU veto and delayed restoration. The HUD stays full size. Pickup discovery runs in slices before landing, inactive supply shells can change meshes after admission, and virtual arrivals defer unused pose buffers. The plan still contains 44 cars across garages and road shoulders. A held Gloo preview accepts Fire confirmation, other walls and static trees. Solid obstacles, ground support, item spending and release checks remain in place. The two ice end strips close 32 formerly open edges. No changes to the map, 100 rivals, house openings or zone rules.

Unity 6000.3.26f1 Linux Editor probes with selected Android code paths completed manual and automatic 5,600-frame runs at a 30 FPS target. Each reached 100 exits, 100 canopy openings, 100 arrivals and 12 vehicle entries and exits across six garage and six roadside sites. Checks found all 494 eligible outdoor supply sites and 106 compound packs. One auto run recorded 1,686 tactical HUD allocation events in a single frame before staged discovery. The staged run peaked at 63 events per update. Different match routes and Editor timing limit the comparison. A cold vehicle update still reached 33.82 ms in the 4 GB simulation. The final conditional change passed a fresh 360-frame supply check.

The crossing, pine, blocked release, inventory and Fire probes passed. Software OpenGL showed full coverage across both side sample regions and moving crowns for six tree prefabs at near and far LOD. Both Android-symbol compiles, 25 C# validation runners, HUD and vehicle checks and 1,418 Python tests passed. Editor SearchDatabase raised a startup exception before Play Mode. No game exceptions were observed in the paced probes.

No APK built. Pending device evidence includes frame-time percentiles, GPU load, heat and actual touch behaviour across a sustained Snapdragon 680 match and a restart. Prioritize cold vehicle and pickup integration if device traces confirm spikes.

## 16 December 2026 | Adreno 610 terrain and car material allocations

[PR #267](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/267) merged as `a3a655a31c5e6012b53dc9ba9cd3b2ff35ec2712` from `ff1f6f2aa78099ba2681399b95de435c543bee2e`. The selected checkout fast-forwarded from `71f807395415f33a5af073184068d4a920b2e8fc`, matched tree `b0edb1c84fa9fa6054dc0a9fd4145500513cc3e8` and remained clean. SHA-256 checks covered all 2,020 LFS files. The 12 PR workflows passed with one conditional job skipped. All 15 main push workflows succeeded.

The Adreno 610 terrain profile transitions to the basemap at 85 m, with a 10 px heightmap error budget. Authored terrain, actor counts, collisions, foliage settings, scope ranges, the severe profile and other GPU defaults remain in place. A staged body with a usable resident pair now requests one measured material step at a time past the previous two-second cutoff. Legacy blocking loads keep their timeout. The match reuses immutable slot labels and skips converting unchanged imported materials again. Shared inputs and owned conversions have separate lifetimes. The garage and roadside rules, 44 planned vehicles, full map and 100 opponents are unchanged.

Two repeated blocks of 16 warmed builds through the Unity vehicle factory each reduced scoped GC.Alloc counts for material application, paint and wear setup from 424 + 560 + 180 to 0 + 0 + 20. The positive control recorded one event and the empty control recorded zero. First-use shader work still costs time. A fixed descent camera in software OpenGL reported 270 to 257 draw calls and 544,789 to 441,277 triangles for the two terrain profiles. Close to ground, an exploratory software OpenGL run measured 334 to 339 draws and 798,539 to 759,171 triangles while the world was still warming up. The first graphics backend stalled and the second timed out before the repeat baseline. This does not establish a ground draw-call or FPS improvement.

All 25 standalone C# suites and 1,416 Python tests passed with materialized assets. Unity 6000.3.26f1 Roslyn compiled both Android configurations. A separate instrumented headless Play Mode test with selected Android paths, a fixed vehicle seed and injected pressure recorded 4,287 frames in 142.9 simulated seconds before time scale reached zero. All 100 opponents exited, opened and spawned. Six garage and six roadside entries and exits passed. Zero gameplay errors. The pre-existing Editor SearchDatabase startup exception recurred. Physical Snapdragon 680 frame timing, thermal behavior and visual confirmation remain pending. No APK built or dispatched.

## 16 December 2026 | Android streaming fairness and aircraft drop checks

[PR #266](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/266) merged on main at `71f807395415f33a5af073184068d4a920b2e8fc` from `c127c234b0806e698f204bf749b76a795f88757a`. The clean, detached checkout fast-forwarded from `802e59e92b7b9c7892309c44919ea18e3c7ef32a` and matched the verified tree `f739b3f95d60877c55d238eb7a1c33e64ded17a0`. All 2,020 materialized LFS files passed SHA-256 verification. Twelve PR workflows succeeded with one conditional job skipped. All 15 main push workflows succeeded.

An inexpensive early visual update could repeatedly take the only native work slot before cars and rival arrivals could register their wait. The scheduler now tracks that contention, offers mature requests a turn and defers forced work on an already late main thread for up to two eligible frames. Flight planning spreads terrain checks across the route, caches fixed tile bounds and prepares the next landing query when a spare frame is available. The vehicle setup reuses asynchronous model, wheel, catalog and palette results. The 100 opponents, 44-car plans, map and gameplay constraints remain intact.

On 4 GB and 6 GB fixtures the mixed 600-frame replay changed from 546 visual, zero vehicle and zero rival admissions to 416, 65 and 65 respectively. The 35 ms replay retained 55 turns each for cars and rivals. All 25 standalone C# suites and 1,416 Python tests passed. Unity Roslyn compiled the Android release and development configurations. Saved terrain height fields passed 120 routes, 12,000 seats and 14 jump cases. All six terrain tree types passed near and far software OpenGL motion checks on unchanged assets.

Unity 6000.3.26f1 ran the manual drop for 210 simulated seconds. An instrumented Editor run with selected Android branches and injected pressure reached 240 simulated seconds with automatic ejection. A separate run with a 30 FPS target reached 132 simulated seconds before time scale became zero. Each recorded 100 exits, 100 canopies, 100 spawns and no gameplay errors. Tests moved the observer between six garage and six roadside points. Checking on the first visible frame can precede the proximity poll. All 12 entries and exits succeeded when waiting for the normal DRIVE indication. A pre-existing UnityEditor.Search.SearchDatabase startup exception also occurred on baseline. Gameplay runs had rendering disabled. Physical Snapdragon 680 frame times, thermal behavior and vehicle latency still need measurement. No APK build or release was started.

## 16 December 2026 | Android streaming, flight and roadside cars

[PR #265](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/265) merged as `802e59e92b7b9c7892309c44919ea18e3c7ef32a` on main from `88e9a14a99790dc8e866a561eee70068c716795d`. The selected detached checkout fast-forwarded from `403a38f423c003bf9570ae15ec60cea45f77db45`. The local and upstream revisions matched the verified PR tree with a clean checkout. SHA-256 checks covered 2,020 working LFS payloads and 4,503,726,352 bytes. Thirteen PR checks passed and one conditional job was skipped. All 15 main push workflows passed.

An unused measured streaming turn now expires at the frame boundary. Parachute preparation gets a measured turn ahead of deployment. Nearby cars can use a validated resident body and wheels while replacement paint is staged separately. Delayed placement can retry on the next available frame after rechecking admission. Surveyed offsets move 33 roadside car bays onto supported shoulders while retaining shared bike markers and all 45 garage locations. The 44-car plan, 100 rivals, island content and gameplay constraints remain in place.

The old scheduler admitted zero rival or loot operations over 300 controlled frames when vehicle polls aligned with protected input. The same 4 GB and 6 GB Adreno 610 fixtures now admit 33 rival and 32 loot operations each. All 1,416 Python tests and 25 standalone C# suites passed. Unity 6000.3.26f1 Roslyn compiled 109 gameplay scripts with Android release and development symbols. Native first-choice parking checks improved from 9 to 132 of 132 roadside model and marker combinations. All 180 garage combinations passed. Six terrain tree prefabs passed 12 software OpenGL motion checks at near and far distances.

Manual and automatic ejection, deployment and landing succeeded in Editor tests. The final manual run reached 6,600 frames and 220 simulated seconds with all 100 opponents spawned, all 12 vehicle entries and exits successful, and no gameplay errors. A 5,501-frame fixed-step run with selected Android paths and injected timing pressure recorded all 100 opponent flight sequences and spawns, six roadside and six district vehicle entries and exits, and zero gameplay errors. The longest wait to the entry check over the same twelve markers was 368 frames on the first PR revision and 208 on the last. These are individual instrumented runs with a 70-frame observation minimum at each stop. Rendering was disabled during gameplay. An Editor SearchDatabase startup exception was also present on the baseline. A physical Snapdragon 680 session is still needed to measure sustained frame times, thermal behavior and actual car latency. No APK build or release was started.

## 16 December 2026 | Android frame pacing and tree motion checks

[PR #264](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/264) merged as `403a38f423c003bf9570ae15ec60cea45f77db45` on main from `ec46691d3745e90b9ccb402be7a1772e14507bc0`. The same detached checkout fast-forwarded from `b430a9ba08bf30715bbd6320767b171444564f38` through the verified PR tree to the merge commit. Local and upstream revisions matched with clean status and all 2,020 LFS payloads present. All five PR checks and seven main push runs succeeded.

Recurring Android thermal status and headroom calls now use a single asynchronous query with an independent JNI reference. The main loop discards stale results. Pickup and supply placement now checks frame pressure and pending imports before terrain work, rechecks before construction, and releases unsuccessful turns. Pending import polling is shared within a frame. There are no map, gameplay, graphics-setting or roster changes.

The 4 GB and 6 GB Adreno 610 fixtures blocked 372 premature placement attempts and reduced pending model reads from 361 to 31 in 31 controlled frames. The sustained slowdown test admitted 25 valid builds. Validation passed 1,416 tests and 25 standalone C# suites, including delayed thermal replies and match teardown. Unity 6000.3.26f1 compiled the project and all 192 tree shader variants. The six terrain tree prefabs passed 12 near and distant render comparisons in software OpenGL. The saved island spawned 100 rivals in an instrumented 7,800-frame Editor run with a fixed simulation step and graphics disabled.

The periodic slowdown was not reproduced in that Editor run. Physical Snapdragon 680 frame timing, GPU pressure and sustained thermals still need device evidence. No Android player build was requested or started.

## 15 December 2026 | Complete Unity commit and Git LFS checkout fetched

The owner's requested full-commit fetch through the existing Cloudflare terminal is complete. On the currently selected Codespace, the clean detached checkout safely fast-forwarded from `33cf0f5224305eddd420ca7fc82182b75e4ed8ea` to canonical main `b430a9ba08bf30715bbd6320767b171444564f38`. A final canonical fetch confirmed that both HEAD and `origin/main` match that exact commit. The repository is not shallow.

- All **7,681 tracked files** are present. The commit contains no submodules or gitlinks.
- Initially all **2,020 LFS paths** were pointer files and the **1,904 required unique objects** were absent from the cache. A pinned-commit fetch with one concurrent LFS transfer downloaded all required objects; no historical `--all` fetch was used.
- Verified every cached object's SHA-256 before the safe fast-forward, then hydrated and independently checked every working LFS payload's size and SHA-256: **4,503,726,352 bytes**, **0 missing**, **0 unresolved pointers**, **0 mismatches**, **0 unsafe paths**. Unique LFS payload size is **4,336,803,732 bytes**; this is a content-size total, not a network-traffic measurement.
- Final checkout is clean, with **12,626,264,064 bytes** of free disk observed after hydration. Existing hooks and unrelated files were preserved. The terminal operation completed with exit 0 and all output consumed.

This checkpoint covers source and asset retrieval only. No Unity import, Editor/Play verification, FPS measurement, APK build or release was performed for this request. No pending retrieval work remains for the verified commit.

## 15 December 2026 | Android streaming follow-up in progress

Continuing from #261 on `b430a9ba08bf30715bbd6320767b171444564f38`. The selected Codespace is online and its clean checkout matches main. Investigating redundant native completion reads, unnecessary ground placement probes and outstanding imports during temporary pacing. Source and Editor validation only. No APK build or release.

## 15 December 2026 | Android clustered frame stalls and intermittent streaming

[PR #261](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/261) merged `179926556be6f7df7d79ed11812205204f2c1af2` into main as `b430a9ba08bf30715bbd6320767b171444564f38`. Verified the candidate and merged tree `fa987bcc8671a680f7ffe8781cfdda62253ff285` match. The selected Codespace was online. Its clean detached checkout fast-forwarded from `d41f0936e100e8b7c2236015b0f01fd328198a79` to the merge via canonical HTTPS. All 2,020 LFS payloads matched SHA-256 before and after.

- Four 33 ms frames followed by 200 ms average 15 FPS. The former throughput estimator missed this case. Four consecutive windows with multiple long presents and a low combined frame rate can now trigger the existing reversible relief. The extra test discounts stalls of at least 250 ms. Alternating slow and smooth seconds also protect input and serialize optional integrations independently of resolution. The 10/30 FPS replay at a 30 FPS target went from a peak of five simultaneous admissions to one. All simulated protected frames stayed clear and work resumed normally.
- Four PR and six main workflows passed. All 25 local C# runners passed including 1,531 diagnostics assertions and 21,562 Android streaming checks. Both hot-path guards and 1,415 Python tests with 2,222 subtests passed. A separate seeded replay over 4,320 cases and 6,411,237 ticks reached critical relief in all 2,160 tested 12–15 FPS patterns and avoided resizing in all 2,160 tested 18–30 FPS patterns. No stuck recovery.
- Unity 6000.3.26f1 in an isolated copy passed VerifyWorldBudget. A repeated 200 ms stall after four ordinary 30 Hz frames left the temporary profile at scale 1 and 4x MSAA on the base. At 12 seconds the new policy used 0.55 and one sample for a simulated 1080 px short edge. Inspected two pairs of native software GL camera readbacks. Lower clarity and more jagged edges are visible under pressure. No authored scene or quality asset edits.
- The stock off-screen camera readback returned uniform pixels on the software renderer. Temporarily using the pipeline color copy for the capture only in the disposable Editor probe yielded a valid Play Mode frame after 171 frames with four tiles, player, vehicle manager, camera, zero runtime errors and one Editor search indexing warning. That workaround is confined to QA. All 109 gameplay scripts compiled with Android release and development defines. No APK build or release. Measure actual frame times, quality and heat on an Android device before making any FPS claims.

## 15 December 2026 | Staged Android graphics recovery after deferred frames

[PR #260](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/260) merged `3ed6f6653edad0f58e334331e63357072b938286` into main as `d41f0936e100e8b7c2236015b0f01fd328198a79`. The selected checkout is clean at that revision. All 2,020 LFS files passed SHA-256 verification.

- Previously, 10 seconds of 15 FPS followed by 14 seconds of 30 FPS with quality work denied let render scale, MSAA, shadows and vegetation all return on the first free frame. In the production C# replay at 1080px short edge, the temporary profile now moves from 0.55 to 0.65 on admission, full scale at +89 frames, four samples at +97, then full distance and shadows at +179.
- Recovery keeps the optional streaming gate active after severe pressure. A delayed tier holds the following tier. The first quality claim honors input, physics and teardown reservations. A new hitch or thermal warning blocks growth. MSAA waits for 250 ms of stable frames after target growth. Immediate relief and synchronous teardown are preserved.
- All six PR and nine main workflows passed. Local validation passed 1,415 tests and 2,222 subtests, all 25 C# runners (1,070 mobile assertions and 17,946 Android streaming checks) and both hot-path guards. Both budget owners were exercised at 25/30/60/90/120 Hz. A separate seeded stress replay passed 100 scenarios with 1,222,000 simulated ticks and 228,300 protected frames.
- The initial graphics-free editor invocation timed out. Unity 6000.3.26f1 with software OpenGL in an isolated copy passed VerifyWorldBudget, including the new staged MSAA assertions on a URP asset. All 109 gameplay scripts compiled with Android player defines for release and development. No APK build or release. A physical Android run is still required to measure actual frame times, heat and visible quality.

## 15 December 2026 | Android frame stability during alternating slowdowns and overload

[PR #259](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/259) merged `4d43f4bbeece47e8bd4c701d797dc12f1c8ebe93` into `main` as `b1064fdfc4387607ecdd0250e61bf278f8d85911`. Both commits share tree `62d8766f0b74e8f3aed6bce39f78218f10864351`. The selected Codespace was already online. Cloudflare confirmed terminal access. The clean detached checkout fast-forwarded from `cdc4a5a8837f655ef013985ebab303ee7c341de2` to the merge. Canonical HTTPS worked for fetch. All 2,020 LFS payloads matched their SHA-256 hashes.

- Baseline alternating 10, 11, 13, 14 and 15 FPS seconds with 30 FPS seconds never triggered reversible relief in 60 seconds. All six replays from 10 through 15 now respond, retain the stronger thresholds for resolution and recover. A larger Android test profile running 50/50/100 ms intervals admitted five simultaneous optional requests before this change and at most one during severe pressure after it. Both 30 and 60 targets allowed continued progress and recovered.
- Critical terrain now limits SpeedTree LOD bias to 0.75 while respecting cheaper settings and later writers. Review `treeLodMultiplier` with the frame-time percentiles. A projected geometry estimate using the four native tiles and the authored LOD meshes at three positions found 23–28% fewer tree triangles and no extra fully culled trees in those samples. Two pairs of software GL readbacks were inspected. Timing was noisy with no convincing render-time gain. A uniform readback and two time-limited rendering trials were excluded from timing conclusions.
- Six GitHub PR workflows, nine main push workflows and all 25 local C# validation scripts passed. Local tests passed 1,415 tests with 2,222 subtests, 973 mobile diagnostic assertions, 17,942 Android admission checks and both hot-loop guards. Unity 6000.3.26f1 passed the native terrain settings and restoration test in an isolated copy. Roslyn compiled 109 gameplay scripts with Android release and development symbols.
- The software OpenGL Play Mode test with the pressure profile applied in memory failed the default camera readback with `FRAME_NEARLY_UNIFORM`. A separate diagnostic switched on the camera depth texture only at readback and passed at 159 frames with four terrain tiles, the player, camera and vehicle manager present, zero reported runtime errors and one Editor lifecycle warning. The preview showed the aircraft over the island. No shipping camera change. Do not claim an unmodified Play Mode pass.
- A physical Android trace is still needed for frame-time percentiles, memory, image quality and thermal behavior. No APK build or release.

## 15 December 2026 | Recurring Android stalls and terrain work

[PR #258](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/258) merged `faca6447315f0dcfd56070b8a36f38dbfb04d04e` into canonical `main` as `cdc4a5a8837f655ef013985ebab303ee7c341de2`. The candidate and merge share tree `e24061498c600ac16c8969861fb001118793e6d0`. Five PR checks and eight main push workflows passed.

- At `87b412c9a84fb658a560f8d22755e5ae09e3e2e6`, three controlled 14.4–14.9 FPS traces never reached severe relief over 60 s. Replays of the updated C# code paths now enter severe relief after 4.03–4.33 s and critical after 8.07–8.65 s. These intervals describe the policy response to supplied samples.
- The temporary ground profile limits trees, billboards and details to 510/85/68 m during sustained overload, respecting existing lower limits. Persistent critical pressure can move the basemap to 48 m and raise pixel error to 16, including on small screens. Watch `treeBillboardMetres`, `terrainBasemapMetres` and `terrainPixelError` alongside existing frame percentiles. The authored map, HUD, colliders and normal FPS targets are unchanged.
- Local verification passed 1,415 tests with the required LFS files hydrated, 532 mobile diagnostics assertions and 17,923 Android streaming checks. Both Android symbol sets compiled against Unity references via Roslyn. Unity 6000.3.26f1 in an isolated full project passed the corrected native terrain and restoration probe. The selected Codespace was already online and confirmed through Cloudflare. Its clean checkout fast-forwarded to the merge with all 2,020 LFS content hashes verified.
- Linux software OpenGL main-camera Play Mode failed the uniform-frame check. Repeated samples showed only background even after shaders had finished compiling. A temporary camera test recovered colour with either a depth or colour copy enabled. No shipping camera options changed. The software Vulkan run also failed the stock capture check. A separate OpenGL Play Mode diagnostic using the pipeline depth setting passed after 171 frames with four terrain tiles, a player, a camera and a vehicle manager, zero reported runtime errors and one Editor lifecycle warning. The render was checked numerically only. A separate camera at two locations produced 40 timed 640×360 renders with nonuniform pixels and no magenta. Median render plus readback changes of 1.2% and 0.14% are too small to infer performance on Android.
- Device frame time, visual quality and thermals still require an Android capture. No APK build or release was performed.

## 15 December 2026 | Android frame pacing during uneven low FPS

[PR #257](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/257) merged `a98b4f0a44069ea85eb91c62e8573210b68eb51c` into `main` as `87b412c9a84fb658a560f8d22755e5ae09e3e2e6`. The tested tree and the merge tree both equal `96cc2aac31204a726aebbf78148952d734693aef`. Five PR workflows and seven main push workflows succeeded.

- A controlled replay of the production pressure monitor at `fd563a0ac5805c9b7f2f240d6f524f13aab5440d` found that repeating 50/50/100 ms or 60/60/60/96 ms frame intervals never reached severe relief in 60 seconds. The merged code recognizes these patterns after 4.00 and 4.14 seconds. It caps the contribution of outliers to the throughput test, requires multiple bad windows and stages recovery.
- Persistent overload can temporarily reduce multisampling and the amount of nearby full-detail geometry. On larger displays the extra render-scale step can go from 0.65 to 0.55 if overload persists. Paired CPU-bound evidence blocks this extra scale cut. Review `worldCritical` alongside `renderScale`, `urpMsaaSamples` and frame percentiles when phone diagnostics are available.
- A clean scripts-only Unity 6000.3.26f1 compile of 281 files completed with zero C# errors and the sentinel. The temporary project omitted unused VFX and regenerated the package lock. Separate Roslyn checks compiled 109 runtime scripts with Android release and development symbols against Editor and bundled template assemblies. Mobile diagnostics passed 433 assertions, Android streaming admission passed 17,923 checks, and local validation passed 1,415 tests and 2,222 subtests.
- The selected Codespace was started from Shutdown, verified through Cloudflare and fast-forwarded without changing its checkout arrangement. The checkout was clean at the merge. All 2,020 LFS payloads matched their committed sizes and SHA-256 hashes.
- Physical Android frame times, memory, thermal behavior and image quality remain unmeasured. No Play Mode session, APK build or release was performed.

## 15 December 2026 | Android district residency, rival reactions and tree wind

Continued from the PR #248 merge at `7845f0fdb0ff50dba206a4eb086c9d9c5a3737e4`. Candidate `b52ebe164b987801be3ff96ba8009d471740312a` merged into canonical `main` as `fd563a0ac5805c9b7f2f240d6f524f13aab5440d`. The merge tree `41ccf9d2291c3995d181078d9d17b6b670f20b50` matches the tested candidate. Thirteen PR checks passed, two conditional native checks skipped, and all 14 main push workflows passed. [PR #254](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/254)

- An unused travel-prefetched district can now yield its slot after a brief grace when a new route needs it, or under Android memory pressure. Actual near detail and districts still on the predicted route retain priority. Returning before native unload restores staged visuals. Existing proxy buildings cover the transition.
- The 4 GB Android tier uses the existing 224 MB streamed mip budget even on a capable GPU. The cap applies to texture streaming and does not represent total process memory. Rivals retain reaction timing across brief occlusion while still settling aim again and checking current sight and muzzle clearance. The two cheapest tree-wind modes skip distant transforms beyond their last sway band.
- A controlled production C# replay reproduced the abandoned travel slot on the previous main. The candidate passed 164,741 host streaming checks with controlled Unity APIs, including pressure and staged retirement cancellation. The isolated production rival reaction method passed seven checks. Full local validation passed 1,415 Python tests and 2,222 subtests after hydrating the fixtures. Four Pillow deprecation warnings came from the existing photo QA. All 281 Unity C# sources parsed in the Android release, Android development and Editor configurations. Wind tests covered 1,800 simulated seconds and 1,200 shader orientation cases. Unity Play Mode and native shader rendering remain unverified for this revision.
- The current GitHub connection returned HTTP 403 on the direct Codespaces repository endpoint, and direct Codespace SSH found no accessible machine. The original Codespace was last verified at the PR #248 merge and has not been checked or synchronized in this continuation. Its next step is a preserved fast-forward to the verified canonical `main` once direct access returns. No APK was built or released. Physical 4 GB Android frame time, GPU time, PSS, thermals and visual foliage behavior remain unmeasured.

## 15 December 2026 | PR #248 merged and original Unity Codespace synchronized

[PR #248](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/248) continued the existing branch through `80b7db87da12999bca7c008f8244520529d911b3`. GitHub merged it into main as `7845f0fdb0ff50dba206a4eb086c9d9c5a3737e4`. The merge tree `fd4da2d4596b39137ff17ab4e6154dd514a1aa2e` matches the tested candidate. The same restarted Codespace fast-forwarded from `51ab8a06edae59b676510782dfc63fd3e0785bbe` without changing its detached checkout arrangement or Git hooks. Its status was clean. All 2,020 Git LFS payload sizes and SHA-256 hashes matched. The local validation checkout and canonical main matched as well.

The constrained Android camera buffer avoids reloading detail at the unload edge. Stale visual activation stops on departure. Distant parked cars and bikes reserve a slot before retirement, with emergency cache drainage preserved. On a controlled C# trace of 12 oscillations between 169 and 171 m per side of 13 saved districts, main before the merge requested 624 target loads and 624 unloads. The candidate requested zero of each. Both loaded the target on 52/52 near approaches. The project retains the full 100-rival roster.

Local tests passed 1,412 Python cases and 2,214 subtests. Both Android-defined managed compilations passed with 110 runtime files, 198 references and 47 warnings each. Unity 6000.3.26f1 in the isolated copy verified all 94 visual roots across 13 scenes, 41 vehicle checks, 150 architecture checks and all 236 authored routes on 24 buildings. The observational patrol sample arrived in 498/564 cases. No collision samples, speed violations or replay mismatches. The 100-slot encounter passed 3,326 checks over three rounds. Both detailed rig retirement and the compact HUD soak passed. The headless Editor captured 10,801 intervals over 180.017 loaded seconds, p99 16.770 ms and maximum 20.506 ms. No Unity Search exception recurred. All 281 C# files matched before and after the project suites.

The PR had 25 successful checks and four conditional skips. All 25 push workflows succeeded on the merge commit. No APK was built or released. Physical 4 GB Android frame timing, thermal stability, GPU and PSS remain unmeasured. Compare the same drive and turn back across a district edge under matched conditions when a device capture is available.

## 15 December 2026 | PR #248 streaming boundary and vehicle scheduling

The selected Codespace resumed through the owner START workflow. A fresh heartbeat, completed working-directory check and Python command confirmed the same terminal. Its clean source was at main `51ab8a06edae59b676510782dfc63fd3e0785bbe`, with 2,020 hydrated asset entries. Testing uses an isolated copy.

[PR #248](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/248) advanced from `e76ea981791ce47dff83a09b45e1a018ac085f97` to `80b7db87da12999bca7c008f8244520529d911b3`. A repeated camera-only traversal at 169 and 171 metres produced 12 loads and 12 unloads before the change, and zero of either afterward in the controlled production C# fixture. Predicted travel and near detail still load. Late visual stages now stop building on departure. Routine parked-vehicle work takes a measured slot before changing a root. Critical pool drainage remains immediate. The local Python suite passed 1,412 tests. The Android admission fixture passed 17,923 checks.

Pending work covers current-head CI and isolated Unity evidence, final review, merge and a clean fast-forward. No APK build or physical phone result.

## 15 December 2026 | PR #248 sustained combat and scheduling validation

- Main is `51ab8a06edae59b676510782dfc63fd3e0785bbe`. [PR #248](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/248) is open at `240956898abccf2f2b24fac9e9e22a20bbd5aef0`. The current tree was verified against the isolated test copy and GitHub. The user's task is to improve stutter and bot behavior. No APK build.
- Added bounded turn-taking for due physical rival perception, vehicle work timing and renderer reuse, small loot shadow and dynamic HUD changes, plus deferred diagnostics serialization with a bounded writer. The full-scene test now accepts long measurement windows.
- All 22 applicable GitHub jobs passed. Four conditional jobs skipped. 103 local scripts passed. Both Android-defined managed compilations passed with 110 runtime sources and 198 real references. The constrained policy fixture covered 100 slots under reversed dispatch, with 4, 6 and 8 sight searches admitted at 60, 30 and 10 Hz. The actual Android branch still requires on-device timing.
- Unity 6000.3.26f1 compact HUD headless soak passed for 180 seconds after loading, with 100 initial rivals, 37 player hits, five attributed kills and five pooled visible crates. The 10,800 measured frame intervals had p99 16.755 ms, max 18.043 ms and mean whole-frame allocation 166.6 bytes. The detailed HUD run and a separate three-round 100-slot encounter also passed. Editor startup logged a Unity Search indexing exception. These controlled runs cannot establish phone thermals, draw calls or sustained real-device FPS.
- Pending work includes checking Android shader variants with a temporary matching Editor module, resolving the disposable Editor index, running vehicle and route checks and completing the ready PR merge and safe same-checkout synchronization.

## 15 December 2026 | Native validation checkpoint for continued PR #248 work

- Main is still `51ab8a06edae59b676510782dfc63fd3e0785bbe`; PR #248 head is `59cf60a1ac7f58355aaa41d4ee8804ad14118d79`, open and mergeable. This is an active investigation, not a completed merge. The owner authorizes the validated merge and synchronization; no APK build is authorized.
- Full native import succeeded with the shipping package manifest, all 2,020 verified LFS objects and Unity 6000.3.26f1. Candidate source compiled. Android-defined release and development managed compilations also passed against real Unity/package references: 110 runtime files, 198 references, zero errors and 47 serialized/default-field warnings. This did not build a Player or APK.
- Exact published-head checks passed: 356 mobile behavior assertions; streaming admission across Android/Editor/desktop, 100-rival pacing and 45 pooled rebind assertions. Native tactics, saturated loot queries, mobile diagnostics, capture calibration and the three-round 100-rival encounter also passed. Native allocation event controls are calibrated; unsupported CLR byte counts remain unavailable.
- An identical 24-building saved-island comparison observed main 472/564 patrol arrivals versus candidate 506/564. Both residency modes match. Net gains conceal eight lost unique direction/timing cases, currently being traced with real exploration/supply intent. Do not equate this synchronous traversal exercise with phone FPS.
- Both main and candidate reject the same 16/236 authored paths because Port_Sea_Pier bounds enclose clear neighboring house paths. Native full-capsule checks show those particular paths clear. A narrowly scoped exact-pier refinement and native collision/saturation controls are prepared but not yet validated or published.
- The old oracle cut straight chords across architectural steps. The corrected replay retains all actual endpoints, independently checks production substeps, requires <=1 mm replay agreement and preserves raw chord evidence. On unchanged candidate runtime it reproduces exactly 506/564 and 220/236 arrivals, with zero native collisions or speed violations, zero replay mismatches and all original 16 pier rejections. This is safety evidence, not an authored-path pass.
- The full-scene and short rig tests exposed a launch/fixture HUD mode mismatch: the runtime used shipping compact HUD while the fixture demanded detailed debug labels. Both runs are failed evidence. The short run nevertheless recorded actual combat and a warmed real-world loot-query scope with zero calibrated allocation events. Explicit compact/detailed acceptance modes are being repaired without changing production HUD or dropping combat assertions.
- A real supply-order diagnostic reproduces an unrelated house-entry route taking a bot away from a clear supply approach. Its required stair-exit control hits the same known pier defect, so preserve the failed control and rerun after the pier correction before implementing a supply routing change.
- A provider free-tier terminal quota interruption was reconciled after the daily reset using the existing selected Codespace and owner-only recovery flow. A completed command re-established control. Original source remains clean at main; all native work is isolated. Preserve source/assets/hooks and all original job evidence.
- Next: finish pier and current-intent route controls, fix verified defects, complete compact/detailed sustained captures, validate and publish the final source head, update PR evidence, merge and safely fast-forward the existing clean Codespace. Work started about 04:36 IST; do not misstate elapsed duration or physical-device frame rate.

## 15 December 2026 | Continued stutter and bot investigation | PR #248 checkpoint

- The owner's current request explicitly authorizes continued autonomous fixes, a validated merge to main, and synchronization of the existing selected Codespace. They requested sustained three-hour work; this continuation started about 04:36 IST. Do not claim that duration or physical-device FPS without evidence. The standing no-APK instruction remains in effect.
- Published the next reviewed candidate on the same PR #248: `59cf60a1ac7f58355aaa41d4ee8804ad14118d79`, tree `dee1b7f5d91b62b81f55cf950a4233b1fff71ea2`, parent `938a5c2f69796dccb3a2c6654066c1a640d331e1`. Local checkout matches and is clean. Main remains `51ab8a06edae59b676510782dfc63fd3e0785bbe`; this checkpoint is not a merge.
- New fixes coordinate quality recovery with current and later frame reservations, reject stale recovery after pacing/pause/memory changes, sanitize native frame timers, preserve deferred vegetation restoration, ground directional tactical cover, keep actual pickup priority through house-route planning, avoid redundant saturated blocked-loot queries, and fence idle-loot teardown/retry. Pool sizes, native assets, packages and shipping workflows are unchanged.
- Added reproducible saved-island route QA (four terrain tiles, 83 indexed houses, variable and hitch intervals), calibrated native allocation scopes, a dense 140-collider pickup fixture, and a nonmutating real-world loot-query observation in the full-scene soak's Fixture phase. The source scheduler benchmark disables loot scans, so it is not loot-allocation evidence.
- Current candidate passed 61 workflow-related source scripts and syntax parsing of all 281 C# files. The 11 pull-request workflows have completed: ten success and the existing native gunplay workflow skipped. Native Editor execution of the new candidate is still pending; do not conflate those CI checks with a full Unity or device pass.
- Independently reproduced two earlier controls with the installed Unity Mono compiler: old quality behavior fails because landing recovery overlaps an occupied frame; old invalid-GPU timing behavior fails because it contaminates the resolution decision. The repaired intermediate snapshot passed 337 behavior assertions. Final continuation and memory cases must run on the published candidate. CLI byte counters are not calibrated allocation proof.
- The existing selected Codespace's original source remained clean at main. In a disposable project, all 2,020 native LFS assets (4,503,726,352 bytes) matched canonical SHA-256 identities. Full native import is actively running with the shipping package manifest, one worker and software OpenGL. Do not start another Editor or overwrite that project while it is active. The prior source-only baseline compiled 279 C# files in the installed Unity 6000.3.26f1 Editor.
- Next: finish/reconcile native import; run the exact candidate's behavior suites, new cover/loot queries, encounter and survival fixtures, source-defined Android compile, saved-island routes and full-scene combat capture. Diagnose genuine failures, preserve raw logs privately, update evidence, merge only the validated head, safely fast-forward the same clean existing Codespace, and verify native asset/hook preservation. Existing original source and temporary validation copies are distinct.

## 15 December 2026 | Island frame pacing and patrols | PR #248 under validation

- Ready PR #248 at `b171773a8290a1de7ba740e6e97ce457f30d6f4b` on `perf/island-frame-pacing-bots` targets main `51ab8a06edae59b676510782dfc63fd3e0785bbe`. The 17 file hashes match the tested source. Owner authorizes merge and fast-forward after validation. Do not build or release an APK.
- Repeated hitches now spread optional streaming and temporarily trim distance. Adaptive scale respects the temporary caps. Patrols remember blocked turns, take checked exits and approach valid available pickups. Reuse renderer and geometry data.
- All 150 local validation scripts, Android managed source compile, native encounter, tactics, integration, survival and both 100-controller movement checks passed. Temporary Unity trials across 83 buildings raised arrivals from 1,418 to 1,852 in 1,992 routes. Headless Editor ran on an isolated copy without the Visual Effect Graph package. Phone rendering and thermals are unmeasured.
- Outstanding work includes the variable-rate island run, final acceptance, GitHub checks, merge, fast-forward of the selected clean checkout and final verification.

## 15 December 2026 | Android rival pacing and compound patrols | PR #247

- Merged [PR #247](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/247) from `cc4bf367eeb6ab300956faeb34b1ec9385b84a94` into `main` at `51ab8a06edae59b676510782dfc63fd3e0785bbe`. The tested tree was `8a15eeb1c7d1aa46f8a39a69bc0c03a9f34f3e98`. The existing Codespace fast-forwarded cleanly to the same revision. The scene, hooks and 2,020 materialized LFS entries stayed unchanged. All nine post-merge push workflows passed.
- Android spreads overdue distant turns using the smoothed frame interval. Camera hints no longer postpone overdue sleepers. Close contacts get priority after warps. Bound checks precede native collider lookups and a conservative empty corridor can avoid repeated outdoor obstacle queries. Compound arrivals pause and patrol locally without extending the original order.
- The 100-rival controlled replay inserted a 100 ms hitch into 20 seconds of nominal play. On the constrained profile at 30 Hz the peak fell from 32 to 12 full dormant turns, with 5,743 turns in both runs. Checked both profiles at 10, 15, 30 and 60 Hz. All 109 runtime files compiled with Android symbols against Unity managed references with the same warnings as the base. Passed six C# suites and 61 focused Python scripts.
- Unity 6000.3.26f1 isolated tests matched path results across 12,000 controlled inputs. Median time per 100 queries dropped from 4.669 to 0.660 ms outdoors, 1.415 to 0.654 ms for hidden travel and 17.704 to 8.293 ms inside the test building. The first asset import failed on a Crunch-compressed Visual Effect Graph preview. The temporary project omitted that unused package and used one worker. Shipping packages remain unchanged.
- The original benchmark used identical zero seeds and could end before the initial rest. It now uses per-seat seeds and measures displacement strictly after warm-up. Mixed and visible-far Play Mode each moved 100/100 actors. The three-round encounter fixture passed 3,103 checks and rival tactics passed 91. Initial Play entry exposed a UnityEditor.Search startup exception. Starting Play after Editor initialization yielded clean final logs.
- Physical Android frame times, thermal behavior and a full island match are unverified. Compare a sustained camera pan and repeated crossings of a dense settlement on the same device. No APK build or release was started.

## 14 December 2026 | Recurring Android stutter and supply drops | PR #242

- Merged [PR #242](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/242) from `25e1105fd48c0e27ca1b4c70679a111931b13eba` into `main` at `41456e9168809bd7f6bda1bdaca56cf708d6f4b2`. The merge matches the tested tree `b4d9ad45bec677e47802a6e2462aa244a307b5cc`. Both the cloud checkout and existing Codespace were fast-forwarded and clean. All 2,020 LFS files were present in the Codespace. The terrain scene checksum and Git hooks stayed unchanged.
- Android now observes recurring late frames after landing, reduces shadow and distant terrain work temporarily, and delays recovery after heat or a quick relapse. The sustained-load condition still gates the match-long 30 FPS profile. The first supply event starts at 105 seconds. Its search now checks one descent corridor per Android update, retaining the 16-site limit and six-second retry. Supply preparation shares the streaming budget and reuses the landing visual.
- All 10 post-merge workflows and 103 selected local validation scripts passed. The flight check covered 12,000 seats on 120 routes against saved terrain heights. All 109 gameplay scripts compiled with Android symbols against Unity references including URP, Burst and uGUI (zero errors). The Android player module was unavailable. In a five-minute synthetic replay with a 66.7 ms frame every fifth frame after two smooth minutes, the old policy never reacted. The new policy reacted after about three seconds. In a separate recovery simulation, detail changes fell from 29 to 9.
- The isolated Unity 6000.3.26f1 Editor probe passed the native diagnostics, terrain, shadows, render scale, recurring misses (2,999 ms), simulated heat and recovery checks. The first no-graphics run compiled scripts but crashed in native asset import. The clean second run used software OpenGL, two workers and a fresh temporary package lock without the unused Visual Effect Graph in the test copy. The shipping manifest and lock are unchanged.
- Physical Android frame times and full-match Play Mode remain unverified. Profile through the first and second supply events, including a warmed-up device, and check quality restoration after cooling. No APK build or release was started.

## 14 December 2026 | Plane drops, live duels, jump and score | PR #241

- Merged [PR #241](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/241) from `527836e93c76aab8f9f0b5c2094aac4730e4fa61` to `main` at `5fc94735cb9f61e9f40a7e8fe81c05d52fa0132a`. The tested tree `2d8ff96f936b1b07eaa252cdb617871d9f9790c6` matches the merge. The cloud checkout was fast-forwarded and clean.
- All 100 seats share the aircraft route and clock. Terrain-checked glides feed one grounded fighter per admission. Duels are independent of player kills. The compact minimap score counts passengers and survivors, with separate player credit. Jump gravity now integrates short taps across frame boundaries.
- Verified 133 existing local validation scripts, the new controlled flight and jump fixture (120 headings, 12,000 exits on saved island heights, 14 jump cases), a controlled hit and HP test, and the Android and Editor C# compile checks using Unity references with package stand-ins for URP and Burst. The PR checks completed with nine successes and two skips.
- Still to verify in Unity and on a phone are early and late ejection, actual canopy and HUD rendering, collision and damage in Play Mode, and Android frame times during takeoff, landing and combat. No APK build was requested or started.

## 14 December 2026 | Compact match HUD and coastal water | PR #240 complete

- Merged [PR #240](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/240) to `main` at `25dc987c9c462acca7906baed1c8498c1030dba5`. The existing Codespace was fast-forwarded to the identical commit with an empty Git status.
- The match uses corner minimap threat bearings and contextual touch controls. A baked 384 × 384 island relief avoids reconstructing the terrain texture during standard matches. Coastal wave changes reuse analytic normals and the existing render passes.
- The exact PR tree passed 1,409 validation tests, seven CI jobs, 52 pinned DXC/URP shader variants and the Android-symbol runtime compile. Unity 6000.3.26f1 passed 26 compact-HUD assertions on the same Codespace with an isolated 1280 × 720 capture. APK and physical Android performance were outside this run.

## 14 December 2026 | Landing performance and combat visibility | PR #233

- Merged https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/233 from `207995b72196e538d46fe0fd96a1c0d24d1a3496` into main `3a219f8972700e09076759fe9815ac64778091f6`. Verified the merge tree matches the tested candidate `6884d0aae0d649bbe9a9674397f22d51cf73c9b1`.
- Updated the same Codespace from `a3e8f5d68e947587a6171881770d701ca911a4f3` by clean fast-forward. HEAD, origin/main and canonical main matched. All 2,020 LFS objects remained hydrated, the native terrain scene hash matched and hooks remained unchanged.
- Prioritized landing work and bounded the first patrol and effects setup. Added reversible terrain detail under pressure and fair scheduling for vehicles, ground loot, medical supplies and leaves. Kept all 100 rivals. Improved enemy guidance, pickup feedback, accessible rooftop supplies, leaf batching, tall canopy motion, touch controls and match-end presentation.
- Passed the 1,409-test hydrated validation suite, the 17 executed PR workflows (one skipped), all 22 main push workflows and the targeted native Editor tests including 38 cue checks and 12 authored accessible roofs.
- On the merged source, compared all 277 tracked C# files and compiled the Android player scripts with Unity 6000.3.26f1 (19 assemblies). The separate full-project Play Mode check staged a landing, saw seven ground weapon pickups and two vehicles, collected a roof medkit, tracked the assigned rival at 136 m, and rendered the isolated victory HUD. The cold Editor launch logged a Quick Search indexing exception outside gameplay before completing the run.
- Remaining verification requires a phone. Measure frame times, peak memory, thermal behavior and visual detail during first descent, landing and sustained play on the 4 GB Android target. No APK was built or released, and no on-device FPS improvement is claimed.

## 14 December 2026 | Runtime flight budget and visible cues | PR #232 complete

- Owner request completed and merged: https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/232
- Main merge: `a3e8f5d68e947587a6171881770d701ca911a4f3`; validated candidate: `87acd6d377776e925883fc82b4ac38f8a0d22abc`. The merge tree exactly matches the validated candidate (`72caafa25fdfc21e9ef40e6975b86c609da0ee45`).
- The same selected Codespace was safely fast-forwarded from 41c84653 to the merged main. HEAD and origin/main match; worktree is clean. Existing Git hooks and the hydrated native scene checksum were preserved. No reset, clean, stash, force-push or unrelated source overwrite was used.
- Changes: defer ordinary ground-collider refreshes only during sufficiently high flight above the indexed obstacle ceiling, with immediate approach restoration; keep recent-shooter sight checks at a shared 12 Hz cadence while updating label positions each rendered frame; account for inactive streamed cover; keep ambient leaves represented in the camera view while retaining the existing pool and query caps. The pitched/rolled camera frustum prevents premature removal of visible overhead leaves.
- Existing #230/#231 terrain/render budgets, flight admission, distant crown/billboard wind and initial ENEMY direction labels remain the baseline. This task addressed remaining runtime behavior rather than duplicating those changes.

### Verified

- Unity 6000.3.26f1 native fixtures passed: airborne collider/roof/vehicle support 14 checks; enemy cues with real and indexed cover 20 checks; leaf-view budget all markers, including two steep-camera cases.
- Actual Android player script compilation passed with 19 assemblies and exit 0, including Android-only branches. No APK, IL2CPP build, build dispatch or release was started.
- Production C# enemy visibility harness passed 164 checks. Hydrated leaf/wind/source-index and native-work/admission regressions passed. Collider lifecycle, hotpaths, 4 GB budget and applicable candidate CI passed.
- GitHub confirmed PR closed/merged and main at the merge SHA. The existing Codespace synchronization completed with exit 0.

### Evidence limits retained

- The real four-terrain scene traversed aircraft, freefall, automatic opening, gliding and grounded landing over 374 fixed-step simulation frames. Motor, capsule, combat and control ownership restored; no forced positions/phases/landing or ocean recovery was used. High-flight collider deferral was observed during 120 freefall frames.
- The strict full-scene headless probe returned exit 1 for three EditorApplicationLayout display initialization errors on the Null graphics device; all gameplay-state assertions were observed satisfied, but this was not a clean Play-test pass. Those errors were not filtered or discarded.
- A separate OpenGL llvmpipe attempt produced an inspected, nonblank aircraft/terrain capture but timed out before finishing flight. The observed first-use Unity Search/Play startup race was removed only in the disposable QA project through its local startup-index setting. No production fix was inferred from the Editor-only race.
- Full rendered-flight validation and physical 4 GB Android phone FPS remain unmeasured. Do not claim a measured 30 FPS result. Sight checks are frame scheduled; 12 Hz is a frequency ceiling, not a strict wall-clock latency guarantee.
- Private probe scripts, raw logs, screenshots and terminal transfer state were kept off GitHub. Repository-shareable native fixtures and the CI integration are committed on main.

---
## 14 December 2026 | Runtime physics and visible cues | PR #232 validation

[PR #232](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/232) is based on main 41c84653f2e2f1d511d9b7715a14a7e39e0ba1a2. Current head 87acd6d377776e925883fc82b4ac38f8a0d22abc contains the runtime source initially published at b1aacc0d1ad799c9cb37c9c08b3ad5ce34180466 plus the updated collider lifecycle source contract. The owner requested autonomous correction of reported low FPS/first-drop hitches, visible enemy bearings and affordable visible tree/leaf motion, followed by a main merge. No APK requested.

The source candidate defers ordinary ground collider refresh in high flight only above a cached structure-height safety margin, resumes immediately before low approach, and preserves vehicle support/teleports. Shooter labels use a shared 12 Hz sight cadence and inactive-cover occlusion while following current transforms. Ambient leaf accounting follows the current view; sustained unseen rear cards recycle within unchanged caps, with overhead and steep-view protection.

The selected existing Codespace completed live terminal commands and remains clean at the base main revision. A separate native QA copy is importing with the installed Unity 6000.3.26f1. Production-method fixtures passed 164 enemy-cue checks, runtime work/movement checks, Android and non-Android streaming admission, and 433 leaf-source checks. The full leaf-motion staging initially lacked shader/audio files; completion is pending. Two initial CI jobs failed the obsolete exact-string aircraft-return source assertion; the revised test retains lookup ordering and now checks the high-flight latch and immediate safe resume. Current-head CI, native collision/cue/leaf checks, actual-map Play Mode, merge and final checkout synchronization are pending. No measured physical Android FPS improvement is established.

## 14 December 2026 | First drop, red bearings, trees | #231 merged

[PR #231](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/231) merged head 70279af50b2d8a6e03839d03c8da45a174014620 at main 41c84653f2e2f1d511d9b7715a14a7e39e0ba1a2. The clean selected checkout advanced by fast-forward from 3d1562e5eba79a24b3d177aa96660c10a4f062f5. Local HEAD, origin/main and GitHub main matched. Final tree f56ebc29c0a51d3cb17ec66c388e9b87a508c1c4 matched the candidate. All 2,020 LFS hashes verified, hooks unchanged. The temporary 7.6 GB test project and the blank video trial were removed.

Monitored Android devices use a lighter flight view and defer district detail above 200 m even on early canopy opening. Sustained frame misses reduce wide vegetation range and limit speculative loading. Persistent severe misses can lower the 3D scale from 0.80 to 0.65 with separate recovery. HUD size stays unchanged. Recent bot shots have an independent queue, with two red direction cues and last-heard fallback. Nearby leaves release in staggered pairs from existing anchors. Tree tops sway into the billboard range and fade by 190 m.

All 13 applicable PR checks and 16 main workflows passed. Native Unity compiled 192 tree shader variants with no errors or warnings. Nine visibility checks passed. Headless and rendered Play Mode reached landing on the actual map with player control restored, four terrains and zero gameplay errors. All five stage images from the second capture were nonblank and visually inspected. The original video attempt timed out with blank samples. A fixed-air-view Editor A/B/A measured 108 → 90 → 102 draws and around 452k → 286k → 451k triangles. The saved ground pose stayed at 374 draws. The extra Play Mode comparison produced useful images but zero profiler counters, which were excluded. See PR notes for software renderer warnings and capture limitations.

Physical 4 GB Android profiling of first drop, sustained frame rate, thermal behaviour, render sharpness and canopy visibility remains outstanding. No APK requested or built.

## 14 December 2026 | First drop, red bearings, trees | PR #231

[PR #231](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/231) at 70279af50b2d8a6e03839d03c8da45a174014620 is based on 3d1562e5eba79a24b3d177aa96660c10a4f062f5. The owner requested a main merge after improving a reported 9–10 FPS on 4 GB Android, especially the first jump, plus visible bot directions, leaves and distant crown motion.

All 13 applicable GitHub workflows passed. Two conditional workflows skipped. Isolated Unity 6000.3.26f1 validation on the selected Codespace passed 192 shader variants across GLES3, Vulkan and GLCore with zero warnings on the final tree. The Android-conditional C# compilation and targeted map, pacing, queue, foliage, wind and streaming suites passed. Unity verified terrain, shadow and render scale restoration. In a headless Play Mode run the actual island advanced through aircraft, freefall, opening, gliding and landing. The player controller returned with all four tiles active and zero gameplay errors across 256 simulated frames at fixed 0.1 s steps.

The earlier video probe produced blank samples and timed out before landing. Separate rendering checks, the requested merge and safe synchronization remain pending. No handset timing data or APK.

## 14 December 2026 | Android island rendering and enemy directions | #230 merged

[PR #230](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/230) merged head `158055bb32b48ceff73dd5d9ea81dad7bb97e734` into main at `3d1562e5eba79a24b3d177aa96660c10a4f062f5`. The same clean Codespace checkout fast-forwarded from `06d05d0b7cadc530e5eda98aa089bbcece3a9c19`. HEAD, origin/main and the remote main matched. All 15 changed files matched the tested candidate. Verified the 2,020 LFS payload hashes and unchanged Git hooks. Removed the two temporary project copies after validation.

Known constrained Android GPUs now start with the 0.8× SDR world target. Unlisted GPUs with up to 4 GB can switch on sustained misses. Distant foliage and terrain cost less. Budget devices defer new detail districts during the flight and freefall above 200 m. Heavy pressure can temporarily suppress shadows. The HUD shows two red directional ENEMY slots with live metres for engaged rivals and a short FIRE cue from the last heard location of other shooters. Bot count and collision remain unchanged.

All ten applicable PR checks and 1,409 local regression tests passed. Unity 6000.3.26f1 compiled 19 Android assemblies and a separate Unity fixture passed 28 checks. Fixed-camera Play Mode software rendering on the island measured draw calls of 379 → 309 → 278 in the air, 515 → 391 → 362 on descent and 596 → 424 → 359 near the ground (old constrained, mobile, heavy). The isolated 60-second 100-bot test without graphics passed with 3,600 loaded frames, p99 16.767 ms and max 20.784 ms. An earlier concurrent test recorded one 505 ms frame, cause unknown. Unity Editor Search also logged indexing exceptions outside gameplay. See the PR for capture limits.

Remaining validation requires physical Android profiling of first drop, sustained FPS, visuals and thermal behaviour. 30 FPS is a target. No APK built or dispatched.

## 14 December 2026 | Mobile island rendering and enemy directions | PR #230

[PR #230](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/230) at 158055bb32b48ceff73dd5d9ea81dad7bb97e734 is based on 06d05d0b. The owner reports 9–10 FPS on a 4 GB Android phone, worse on initial jump, and difficulty locating bots by sound. Requested merge to main after validation. No APK requested.

All 10 applicable GitHub workflows passed. One conditional workflow skipped. Mobile and HUD gates and the C# pressure, enemy, movement and streaming fixtures passed. The earlier isolated revision passed 1,409 tests and 19 Android assemblies. The last UI change avoids a per-frame visibility toggle when the bounty is also a live enemy. Final Editor checks, rendered comparisons, merge and safe checkout sync are pending. Do not claim handset FPS from the Linux Editor.

## 14 December 2026 | 0.3.4 install compatibility | #228 merged

The owner reported an invalid-package message on a physical Android device for apk-test-49229971675-1 and explicitly requested another Codespace build. The public download matched the previous published SHA-256 and all ZIP CRCs. Its v2 signature is valid. No device package-manager code or model was available, so the exact handset cause is unknown.

[PR #228](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/228) merged as 06d05d0b7cadc530e5eda98aa089bbcece3a9c19 from 3444be4. The verified checkout was fast-forwarded. The eight changes match Git, all 2,020 LFS files match, and the original hook files are unchanged. Same test identity, higher version code, internal standalone APK, direct native loading and three signature schemes. An isolated Gradle trial passed apksigner, 16 KB zipalign and the layout check for 12 libraries. Local validation passed 1,409 tests and 22 signing tests. The Editor scripts compiled using Unity's Android response file. All applicable PR checks passed.

[Build 49243241751](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/49243241751) from [issue #229](https://github.com/sundamunda299-rok/Unity-Game-Aris/issues/229) started the full Unity Android build on the selected Codespace at the merged revision. Packaging, emulator checks, upgrade and public download verification are pending. Do not publish a trial file or assume device acceptance.

## 14 December 2026 | PR #226 merged and Android test build started

[PR #226](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/226) merged as 43c3146b5f0fdf75c746efe27bdee58a8380b509. Its tree matches the tested 24a18d5 head. The same Codespace checkout fast-forwarded cleanly. The 36 changed files matched Git, all 2,020 LFS objects matched their content IDs and the 17 original hook files matched. All 16 applicable GitHub checks and 1,406 local tests passed.

Vehicle transitions are paced on constrained Android devices. The existing sticks float, reverse without excess travel and respect HUD buttons. Nearby leaves use ranked, compact candidate keys. On the unchanged gameplay scripts at 19782e8, 19 Android assemblies compiled and the Unity input check passed. The isolated 135-second headless 100-bot run captured 8,101 measured frames with no gaps, p99 16.752 ms and max 21.111 ms. The Unity leaf check accepted 31/32 paths as on baseline. An automatically released leaf showed measurable motion in four paired renders.

An initial static canopy led to a mesh-height fallback for terrain SpeedTree wind and an explicit default variant. At 24a18d5, software-rendered differences at fixed time were zero. Stepping wind changed 36,569 pixels in the scene and 3,152 on an isolated pine. Still air on that pine gave zero. All 128 Android GLES3/Vulkan shader variants compiled without warnings. Physical device performance and subjective appearance are unverified.

The owner's current task explicitly requested this APK. The established signer was unavailable. The repository's isolated Aaris Test mode uses a separate app identity. The Android modules passed preflight. The installer could not restore a missing prior CLI destination and left the managed editor path selected. The persistent editor was retained. [Build #49229971675](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/49229971675) from [issue #227](https://github.com/sundamunda299-rok/Unity-Game-Aris/issues/227) started the native Unity Android job on the synced merge. Check that run for final packaging, signatures, install and reinstall evidence before claiming an installable APK. No production signing or handset success claimed.

## 14 December 2026 | Mobile pacing, touch and foliage | PR #226

The owner requested a Codespace APK after this change is verified and merged. PR [#226](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/226) is at 19782e85847fc6da05a1c2ed2969b39f02df72c2. The 1,406 local tests and 104 gameplay script parses passed on this revision. The preceding revision 74bc9f6 passed a 60-second Unity headless scene soak and 31 of 32 sampled native leaf paths were accepted, matching the baseline. One Android retirement limit was moved to initialization to keep the source parsers working. Unity licensing and Android modules passed preflight. Final visual evidence, Android script compilation, merge, checkout sync and the signed Codespace APK are pending. No phone FPS or physical installation claim.

## 14 December 2026 | PR #225 merged and synchronized | Android frame pacing and touch controls

[PR #225](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/225) merged from `f7c67e857770c0dd1b1f3ef6101a399d22e85824` into main at `3d3d17d6c4a8614963231f04d553f621b3c06c3c`, tree `c736bb914cae2caf2dcb74fc7e7f795bd5b41012`. The selected existing checkout fast-forwarded from `214ea1afdf7a70c578fca5b24d5dc33f53fc1c71`. Verified clean HEAD, origin/main and live main, all 7,653 tracked file digests and modes including 2,020 LFS sizes and SHA-256 values, 17 unchanged hook files and only the eight reviewed files changed. This supersedes the previous sync blocker for this revision.

Constrained Android devices now space optional model builds when two frames run late in a 24-frame window or during a gentle pan. Releases on both sides reserve the input frame. Ground and flight cameras keep the final reported displacement of a swipe and ignore duplicate or canceled releases. The stick rejects center drift below 6% and keeps the original curve from 25% outward. Fixed stick layout work is cached. No bot count, vision distance, graphics or scene changes.

All 9 PR and 12 main workflows passed along with 1,405 validation tests. In a 600-frame simulated trace with every sixth frame late, consecutive optional admission pairs fell from 400 to 8, and steady input-free traces still admitted all 600 requests. Unity 6000.3.26f1 headless Play Mode passed the 100-rival full scene soak, input and action checks. The 15-second loaded p99 was 16.77 ms before and 16.78 ms after. A separate one-minute loaded run sampled 3,601 frames at p99 16.765 ms and max 17.274 ms. An isolated Unity replay of synthetic two-finger samples passed 555 assertions across both touch orders, including lost contact and ID reuse. Unity Android script compilation passed for 19 assemblies. No APK was built.

Still pending physical Android verification of touch latency, graphics load and thermal pacing. Editor startup and warm-up had longer frames, including a 28 ms vehicle build in one instrumented run. Android uses a distinct preparation path. Recheck device frame captures during first entry into a new area before attributing phone hitches to a specific system. The scheduling counts and headless timings do not establish phone FPS.

## 14 December 2026 | PR #221 merged; canonical movement preserved; native hosting blocked

[PR #221](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/221) merged at `214ea1afdf7a70c578fca5b24d5dc33f53fc1c71` from final head `6a0f5cf3feaa38d75ecdaf6ae1b80eb9fa8194d1`. Freshly verified main's tree `babec30ee2f1ee267780844ca3b36092b10509cd` is identical to the reviewed local and published final tree. [PR #222](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/222) had already merged at `f1d4b3c579c098e2d628e9be6fbeb9868b817f76`; its movement, fitted-scale guard, confirmed-attacker arrows, camera staggering, rig preparation and final combat-fixture correction remain unchanged.

The final incremental #221 diff is five files: the bounded tactical sound queue and its saturated-cue regression; twelve added lines admitting Android distant-receiver retirement through the existing measured-work gate; the production-method admission tests and extractor. It rejects weaker incoming cues rather than evicting strong nearby footsteps, while preserving refresh and expiry. Denied receiver cleanup preserves handles and retry state; existing distance/dwell eligibility and destruction fences remain. Removing only the two admission additions reproduces main's previous Director blob exactly. All 100 spawn slots, map content, health/damage, hitboxes and other gameplay remain.

The generic-retreat proposal from the earlier #221 draft was discarded. A separate combined movement prototype was also abandoned and was never published or validated. Do not revive or apply that prototype. Main's #222 urgent diagonal escape is the sole retained movement policy. Earlier 171 native tactics checks covered the discarded generic-retreat proposal and must not be cited as final movement validation.

Final-head CI: eight successful check runs, two conditional native jobs skipped. The exact retained production sound implementation passed 353 C# checks with zero warmed managed allocation, and its old implementation fails the near-footstep eviction negative control. The exact retained retirement method and production gate passed 5,197 Android scheduling checks and 502 each for Editor and desktop. These are bounded logic/scheduling tests, not a native destruction-time benchmark or Android device frame-rate claim. The final staged diff check passed.

[Power STATUS #223](https://github.com/sundamunda299-rok/Unity-Game-Aris/issues/223) confirmed Shutdown. The single [Power START #224](https://github.com/sundamunda299-rok/Unity-Game-Aris/issues/224) returned AARIS_POWER_QUOTA_OR_BILLING_BLOCKED. The user has been asked to restore quota/billing or select available hosting through the normal CD flow. Full rendered lifecycle, the final whole-player Android C# compile, natural four-match/three-restart soak and original live checkout synchronization are incomplete. The first rendered 30 Hz run timed out at 900 seconds in the last pooled-rig observation; the bounded rerun was interrupted by shutdown. Neither is a full pass. No natural long-soak run completed.

The last verified original checkout was clean at `62482a05de41f6308d1e03e7d8b8549d26ce451e`. Its private preservation manifest covers 7,653 tracked paths and 17 hooks; do not claim post-merge synchronization or a post-sync hash verification. On restored access, rediscover the current selected machine and generation first, verify a completed command and reconcile the preserved pending-job evidence without blindly replaying it. If the user selected a replacement, do not query or SSH to the predecessor. Then inspect fresh local status, safely fast-forward the selected existing checkout under standing authorization, preserve unrelated work and verify hashes/hooks/status before completing native tests. Do not reset, clean, stash, force-push, create a git worktree, bypass quota/gates, or replay uncertain jobs.

No APK was built or requested. The standing no-APK instruction remains. This current checkpoint supersedes stale draft/main/movement-integration status in the historical notes below; preserve those notes as evidence.

---

## 14 December 2026 | PR #222 merged on main, live checkout pending

Merged PR #222 from e9bd3905a86e1066cd8b6884d058ee95b5fe75e4 into main at f1d4b3c579c098e2d628e9be6fbeb9868b817f76. Verified the merged Git tree fde94b815465e6719ef3b0177eecd59c8615bc0f exactly matches the reviewed PR. A separate local clone fast-forwarded cleanly. No APK or scene changes. All 100 rivals remain.

Armed bots can interrupt aim for a short diagonal turn and jog within 7 m of a confirmed player. Fitted scale is restored on rig transitions and before visible pose work. Two confirmed attackers get separate direction arrows on the minimap. Distant post-pan camera checks are staggered, with reusable rig setup lists.

All five applicable PR jobs and eight main workflows passed. Local 1,405 tests, 107 C# parses, HUD and mobile checks, nine compiled C# suites and controlled movement, scale and hearing tests passed. Unity 6000.3.26f1 passed 91 tactics and UI checks, 8 damage cases and rig pooling on 3e3a93c, identical runtime sources. A combat fixture omitted the bot owner and slot. The editor-only follow-up binds both and models the existing duel threshold. A controlled replay reproduced and cleared the missing-owner exception.

The selected Codespace shut down during rendered QA. The official start result on #224 reports a quota or billing block. Last verified live checkout was clean at 62482a05de41f6308d1e03e7d8b8549d26ce451e. Do not assume outstanding terminal commands completed or replay them. Once hosting is available, verify the selected machine, reconcile pending jobs, inspect local changes and safely fast-forward the live checkout. Verify its hashes, hooks and status. Remaining checks include the full Unity combat fixture, rendered rival approach and re-entry, post-change full-scene soak, Android player compilation and actual handset profiling. The completed 30 s scene soak was baseline only.

## PR #221 execution blocked by provider quota · 14 December 2026

The selected Codespace shut down during native validation. [Power STATUS #223](https://github.com/sundamunda299-rok/Unity-Game-Aris/issues/223) independently reported `Shutdown`. One [Power START #224](https://github.com/sundamunda299-rok/Unity-Game-Aris/issues/224) reported `AARIS_POWER_QUOTA_OR_BILLING_BLOCKED`, remaining `Shutdown`. Do not blindly repeat START/RESUME, replay uncertain jobs, change credentials, alter job receipts or switch machines without a newly selected connection. The owner has been asked to restore quota/billing or select available hosting through the normal CD flow.

Current PR #221 is still draft at `55ce0258b234be4b2192a305985255026ecc16ea`; main is still `62482a05de41f6308d1e03e7d8b8549d26ce451e`. Verified counts in the previous checkpoint apply to this exact candidate. Original source checkout was clean; a private preservation manifest covers 7,653 tracked paths and 17 hooks. Source, test and review changes remain outside the original checkout.

The first real rendered 30 Hz fixture ended with `PLAY_MODE_TIMEOUT` at its 900-second wall limit, during the last pooled-rig standing observation (13 of 45 frames). Earlier movement, actual crouch/body-hit, size and detailed-LOD reentry assertions survived. Standing baked skin height was about 1.7835 m and model scale was constant across measured poses. This is partial evidence, not a full lifecycle pass. A fresh rerun changed only the temporary fixture wall allowance to 1,350 seconds; all simulation/frame/assertion requirements were retained. That rerun reached detailed reentry before host shutdown and has no completed receipt. Android player C# compilation and the natural four-match/three-restart soak remain unverified; queued private jobs require reconciliation after access returns. No APK was built.

Parallel [PR #222](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/222), head `3e3a93c35ebb2534060e2192d92fa04021a39ee8`, adds close diagonal escape, calibrated scale restoration, confirmed-attacker rim arrows and rig/camera scheduling work. Its text merges with #221, but both retreat clocks would run together and invalidate their return-fire timing. Do not merge both merely because Git reports no textual conflicts. A combined candidate is being prepared in a separate temporary checkout with explicit urgent-escape priority and recovery handoff, preserving both sets of unrelated changes and native regressions. Neither #222 nor main has been modified by this task.

After access returns: rediscover the currently selected host and complete a fresh command; reconcile retained jobs and test copies; finish combined-source review/CI and real native approach/scale/compilation/endurance validation; then perform the standing authorized merge and safe same-checkout synchronization. Preserve earlier work and the initial timeout/interruption evidence. Editor observations are not Android phone performance certification.

---

## PR #222 approaching rivals and minimap bearings · testing on 14 December 2026

[PR #222](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/222) is open at 3e3a93c35ebb2534060e2192d92fa04021a39ee8 from 62482a05de41f6308d1e03e7d8b8549d26ce451e. The reviewed Git tree is d4df51a1e08bc18b5ce24bac4c44bf3912319718. All five applicable GitHub jobs passed. Two conditional jobs were skipped. The 373 focused local regression cases passed. A combined-tree dry run against the separate #221 draft at 55ce0258b234be4b2192a305985255026ecc16ea has no content conflicts. Each PR remains independent.

The patch distributes distant camera checks, reuses rig setup buffers, restores fitted visual scale after animation and adds directional cues for confirmed attackers. A sighted armed rival can interrupt its aim and take a short diagonal run within seven metres. Roster size, map, health and damage are unchanged. The initial cached full-scene baseline reported a missing expansion catalog at runtime despite matching asset hashes. A clean import, native gameplay and Android script checks remain pending. No handset measurements or APK build.

## PR #221 natural rival movement and cue retention · validation checkpoint · 14 December 2026

[PR #221](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/221) is a temporary draft at `55ce0258b234be4b2192a305985255026ecc16ea`, based on main `62482a05de41f6308d1e03e7d8b8549d26ce451e`. The published tree `646ef2ba62e68b5c82af9e06b918f3cf1f14a6f1` matches the reviewed six-file test copy. No merge or source-checkout synchronization is claimed yet.

The candidate gives close rivals one short evasive step followed by a stationary return-fire opportunity; actual physical retreat reaches the aim gate, and persistent close pressure cannot cause endless retreat. It preserves strong nearby sound direction cues when the bounded queue is full. Android distant receiver teardown now claims the existing frame work budget before destroying collider/controller resources. Bot count remains 100 and gameplay, map, hit/damage rules and size settings are preserved.

Verified current candidate: 1,405 Python tests; 171 real Unity 6000.3.26f1 rival tactics checks; production C# admission checks 5,197 Android and 502 each for Editor/desktop; 353 production sound queue checks with zero warmed allocations. The original sound queue fails the new near-cue retention regression. All nine currently applicable GitHub checks passed; two conditional native CI jobs were skipped. Native rendered body/animation/hitbox validation is running. Android player C# compilation and a natural full-world long-match/restart observer remain pending. Editor testing is not handset FPS/thermal evidence.

Continue using the selected private terminal and preserve other active tasks. The original source checkout was clean main at the base revision; all test modifications and logs are in temporary copies. Reconcile outstanding private jobs before re-enqueueing anything. After native validation, update PR evidence, mark ready, merge the validated head and safely fast-forward the same original checkout under the standing autonomous-completion policy. No APK build is authorized or performed.

---

## PR #220 mobile frame pacing and Gloo Wall · 14 December 2026

[PR #220](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/220) merged into `main` at 62482a05de41f6308d1e03e7d8b8549d26ce451e. The merge and tested head c5f96cb2feafcb81270ef34e6e3d23f480b78e90 share tree a1216cb8bd1d20773a8b3dae10eb560eae07d9c1. The selected checkout and origin/main are clean and synchronized. Compared with ce4e7a160211b913ce0e5df38a3910176bb21631, 7,639 file hashes are unchanged and the 14 updated files match the reviewed copy. All 17 existing hooks match.

On constrained Android devices, the scheduler now protects held-fire deadlines before optional loads start and spaces speculative work under recurring frame pressure. Bots defer expensive cover searches. The camera, hand pose and reticle retain fresh feedback after a slow frame. The Gloo Wall follows one-finger drag, stays centered near the player and starts at 90% visual height with full collision. Deployment still checks for a newly blocked placement.

All 13 applicable GitHub check runs passed. Two conditional jobs were skipped. The test copy passed 1,405 Python tests and the focused source checks. The C# admission suite passed 5,167 Android checks and 502 checks each for Editor and desktop. A controlled simulation across 9,000 frames with five frame rate targets found 1,253 optional model admissions on 2,360 scheduled shot frames before the change and zero afterward. Between those frames, the optional admission count changed from 2,476 to 2,157. These numbers measure scheduler decisions only.

Unity 6000.3.26f1 compiled 19 Android player assemblies. Combat feel, rival tactics, input, buffer, visual effects, CPU timing and hitch capture tests passed. Inspected the first placement, settled wall and preview in a separate Editor render. Two earlier minimal imports failed while compressing a package thumbnail. A fresh Android import and the full project import completed successfully.

Both full-scene Linux headless Editor runs spawned 100 active rivals and passed. The 9-second combat window accepted 31 of 31 shot attempts. In the 25-second window, 69 of 69 attempts were accepted, with 50 registered hits. The 1,501 combat frames had a 16.77 ms P99 and a 17.13 ms maximum. No combat frame exceeded 20 ms. Six prewarm, spawn and setup frames did exceed that threshold, reaching 36.50 ms. A separate QA fixture frame after combat took 52.82 ms. The Editor reported SearchDatabase indexing exceptions outside gameplay. No gameplay errors were reported. These measurements exclude device graphics and cannot predict Android frame times.

Remaining work is to measure real frame times and touch feel on the target Android phone. No APK was built or deployed.

---

## PR #217 merged and verified on 13 December 2026

[PR #217](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/217) merged into `main` at ce4e7a160211b913ce0e5df38a3910176bb21631. The merge and tested head d449988ad26b78c6abad18b11be560c303984a80 share tree 265de86581f680e966c1f8b53f820e0064d30081. The selected checkout and origin/main match the merge and are clean. The parallel branch remains at 66a60d7a083d955e76e630e09a9b8888bf41b0ab. Of 7,653 tracked files, 7,650 match its baseline. The three intentional differences cover the upward camera orbit, its regression test and the test runner. Verified all 15 PR files, 272 production C# files, 2,020 hydrated LFS objects and 17 existing hooks.

The merged work covers parachute alignment, flight input, scope visibility and UI, local forest sound and camera height in grass. Six applicable PR checks passed, one conditional check skipped. The test copy passed 1,405 Python tests, focused C# checks and compilation of 19 Android assemblies in Unity 6000.3.26f1.

Play Mode showed canopy movement and falling leaves. One run recorded 26 releases and 25 leaves reaching rest within the observation window. The camera rose from 0.43 to 0.93 m above the standing player's feet at 14 degrees up. The graphical approach reached 1.75 m with stable rival scale over 300 close samples. A separate controlled frontal encounter reduced player health from 200 to 180. Temporary graphics overrides were confined to test copies.

A Vulkan run reached 3.03 m with zero gameplay errors but failed its roster assertion at 91. That counter only sampled live rivals when selecting a target. A separate run measured the director every frame and confirmed 100 spawned and 100 active at 3.58 m, with zero gameplay errors. This does not establish the final count of the Vulkan run. Earlier auxiliary graphics captures encountered native Linux Editor failures on shutdown. Later OpenGL and headless checks exited cleanly.

Merge and synchronization are complete. Remaining validation is handset performance, including frame-time spikes seen in earlier Editor runs, and device rendering and audio. No APK was built or tested on a phone.

---

## PR #217 updated after the forest camera review

Head d449988ad26b78c6abad18b11be560c303984a80 adds a smooth limit on the drop of the upward orbit. The standing camera was about 43 cm above the player’s feet in the 14-degree forest view. A comparison on the same sight line near 95 cm cleared the view. The change retains the existing collision sweep and leaves horizontal and downward orbits unchanged. The test copy passed 1,405 Python tests and the C# runtime fixture including the new angle sweep. The pre-change Play Mode approach reached 4.55 m with 100 close frames and no scale change. A same-frame comparison at the forest viewpoint showed leaf pixels near multiple projected positions. The native view test uses temporary rendering overrides. The primary checkout and local parallel branch remain untouched. Final graphical checks, CI, merge and sync are in progress. No handset test or APK.

---

## PR #217 independent Play Mode check

The original task continues on the same selected host. The two feature commits share tree 1ee2b2c9b78c2411c29a8219b5d90e39f25810a0. A fresh run of fourteen focused checks passed, including the C# wind and leaf motion fixtures, zoom scheduling, UI bounds and camera tests. The baseline checkout was clean. A separate four-tile Editor copy is testing actual leaf visibility, canopy wind and a player approach to a live rival. Preserve the existing local branch and check the PR state before merging or syncing, as the previous session is also active. No package build.

---

## PR 217 resumed from saved checkpoint; final forest validation running

Recovered the interrupted Play Mode task and reconnected to the same selected Codespace. Its clean local feature commit 66a60d7a083d955e76e630e09a9b8888bf41b0ab and published PR head be4d57df82773a45ba4c54ce0d08cc4e20781f57 share tree 1ee2b2c9b78c2411c29a8219b5d90e39f25810a0. All 272 production C# files match the final isolated test project. The completed final run recorded 620 simulated ground seconds, a longest match of 481.10 seconds, three natural-death Play Again restarts, 100 bots and zero runtime errors. Editor paced p99 was 21.934 ms with a 285.237 ms maximum; this is not a handset result. The failed backup-sync network fetch passed its targeted rerun. The unfinished forest harness had an undefined screenshot counter; repaired only the temporary harness and started a fresh graphical batch run with explicit error handling and graceful teardown. Pending native visual/forest evidence, final PR description, merge and same-checkout main sync. Preserve the local parallel feature history. No APK build.

---

## PR 217 visual fixes verified in part, final Play Mode run in progress

PR #217 now points to be4d57df82773a45ba4c54ce0d08cc4e20781f57, tree 1ee2b2c9b78c2411c29a8219b5d90e39f25810a0 shared with the published Codespace changes. Hands-on Unity 6000.3.26f1 Game View covered ejection, canopy deployment, 2x/4x/6x scopes, an approach down to 4.92 m, two incoming hits, the attacker pin and an elimination. The canopy pivot was detached during opening, the raised hand partially covered a target, a nearby loot beam crossed the scope and the loot button obscured the 4x label. The PR includes fixes for these plus the scheduling and audio changes. Unity Android compilation, 1,405 tests, HUD geometry, combat/loot and foliage checks passed. Auxiliary forest captures had native Linux Editor failures during teardown. Keep these distinct from handset testing. Pending final gameplay measurements, merge and main sync.

---

## Unity PR 217 runtime validation in progress

Current task: verify drop, scopes, rival motion, forest audio and mobile performance in the Unity Editor. PR #217 head bb11fe985d39ccba9831652c7a2958e55f952c1d prepared from 687bae24af7983c11e2a78e3a398444bc66b4002. The matched source passed 1,402 tests, ten C# fixtures, source contracts and Unity 6000.3.26f1 Android player compilation (19 assemblies). The first fresh full-world headless Play Mode run recorded a maximum roster of 100 and 625.77 simulated seconds on foot over three matches with two Play Again restarts. No runtime errors. A single 780 ms outlier requires follow-up. Pending work: graphical checks, evaluate remaining issues, verify latest changes, merge the PR and sync main. No handset claim or APK.

---

## PR #217 ready for visual review on 13 December 2026

The selected host returned after a provider shutdown. The original main stayed clean at 687bae24. Verified all 2,020 hydrated paths again. The local commit 84b73e8f and [PR #217](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/217) head bb11fe98 share the verified tree 54afa1c9a06f1df97ceda7c14087480ffdfd18ee. Changes cover scoped visibility scheduling, per-update flight controls and the local wind mix. All 1,402 Python tests, ten standalone C# fixtures, the hot path, remote combat and foliage checks passed. A Roslyn Android-symbol compile passed against Editor references. Full Unity import, interactive game view, longer simulation and merge verification remain pending. No device or APK result.

---

## Unity visual inspection in progress on 687bae24

The current task is a manual Play Mode review of parachuting, movement, close opponents, aiming, wind and stutter, followed by merging verified fixes. The checkout matched main 687bae24af7983c11e2a78e3a398444bc66b4002, clean, with 2,020 hydrated LFS paths verified by content. Temporary test projects are isolated from tracked files. No code changes published yet.

A Unity 6000.3.26f1 non-rendering run in the four-tile scene exercised variable drop steps, walking with a 2x optic, 100 rivals and 301 m of travel. The player took damage and the match stopped after 137.73 simulated seconds. No health replenishment. The second route reached 38 s on foot before the terminal disconnected. A cached graphical project reported missing references. A clean import, graphical inspection, profiling, fixes and merge remain pending. No phone or package test.

---

## PR #213 merged on 13 December 2026

[PR #213](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/213) merged into `main` at `687bae24af7983c11e2a78e3a398444bc66b4002`. Verified parents `168f4916ed6d11bf157b7a1e6ac6fb6ab443300f` and `874583efedce7cead56038991b34610485795259` and the tested tree `164e16b902b550eed4dc365d3c4001335acb109a`. The selected Codespace and origin/main fast-forwarded to the merge and the checkout is clean. Verified all 22 changed files, 272 tracked C# files against the isolated Editor project and 2,020 hydrated LFS files by SHA-256.

Drop and nearby rival displacement integrate the velocity ramp. Android budgets give optional native work space after repeated missed presents and protect flight transitions. Confirmed player attackers get red pins. New attackers recheck sight sooner while preserving the two-attacker limit. Forest loops stage earlier, retry and recover a lost voice. The wind clock, canopy and tip response, staged card setup, bounded shedding and sparse atlas cutout were updated.

Unity 6000.3.26f1 exercised the four-tile scene with irregular flight steps followed by 620 simulated seconds on foot. Both headless runs had two of 18,571 paced ground frames above 33.34 ms. P99 was 17.394 ms before and 17.443 ms after on different routes. The second run covered 2,395 m with 100 bots. The prolonged phone stall was not reproduced. In a separate graphics run the test restored health, approached two rivals, saw red pins and 33 incoming bullet damage events, then landed 10 hits and eliminated a rival. Minimum distance was 6.323 m and scale delta was zero in 764 close samples. The automated centered aim view partly hid the rival behind the player. An offset inspection view was also checked. Offscreen URP capture settings were temporary. An auxiliary project copy with a reused import cache timed out with missing script references. The matching primary project completed the tests.

The forest run recovered the interrupted audio voice with nonzero output and released 21 leaves in 20 simulated seconds. Initial graphics checks found missing coverage on sparse needle sprays. The final leaf-only adjustment was verified by toggling one leaf at 7.37 m in the scene. Three isolated close views showed 52, 85 and 103 changed pixels. Both leaf passes compiled for OpenGLCore, GLES3 and Vulkan. Audio import and native contact checks passed, including 31 accepted paths out of 32 native trials. Final checks passed for 1,402 Python tests, 12 standalone C# fixtures, Android conditional compilation, 10 applicable PR workflows and all 13 main push workflows.

No APK was built. A sustained physical handset run with thermal, memory and frame timings and a speaker check remains unverified.

## PR #212 merged on 13 December 2026

[PR #212](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/212) merged at `168f4916ed6d11bf157b7a1e6ac6fb6ab443300f` on `main`. Parents were `a30157200f526f4d051bfdad1ca0ba8c18ab863d` and `266e55ed10deaf7d00be855a935e938d0d294b2c`. The merged tree `8a077ab493c97d6d53e904874093f852ef9a9d52` matches the tested changes. The selected Codespace fast-forwarded cleanly to the same revision as GitHub and origin/main. Verified all 272 C# source files against the isolated Editor project and all 2,020 hydrated LFS paths by SHA-256.

The flight camera now carries aircraft and collision-resolved player travel before damping its offset. Canopy steering uses one blend, with early preparation and immediate deploy fallback. Hidden rival probes avoid repeat native teardown. Body and head calibration get separate loading frames, the shared distant model is prepared early, and denied close rigs can retry sooner. No map or population reduction. The existing attribution test now checks the shared player-kill predicate and its caller.

Unity 6000.3.26f1 Play Mode used the same repeating uneven flight steps before and after. Peak relative camera step error in the steady glide window dropped from 146.917 mm to 0.002 mm. Both runs continued for 610 simulated seconds after landing with replenished player health. The second covered 2,455 m with 100 bots. Receiver state calls were 316,341 and 113,556 on different random routes. In the separate 25 s headless combat run 61 accepted shots yielded 60 damage events and 6 kills. The 1,501 paced frames measured p99 16.752 ms and max 17.802 ms.

The stock drop video had blank frames and timed out. A second software capture produced 58 nonblank images but also timed out. A separate phase-by-phase graphics run passed all five stages, handoff and close combat using scoped offscreen URP settings. The player approached from 112.76 m to 6.326 m. Scale was unchanged in 176 close samples. The player's back partly occluded the target in the centered combat stills. The separate native pose test passed with 690 rendered frames, 73/73 visible and grounded re-entry frames and matching standing height of 1.7835 m after reuse. The reported giant bot was not reproduced.

All 1,402 Python tests and ten C# fixtures passed. The Android-conditional compilation succeeded. Five applicable PR workflows passed. The legacy allowlisted native job skipped this branch. All seven main push workflows passed.

Remaining verification requires a sustained Snapdragon 680 Android session with frame timings, temperature, streaming and memory-pressure data. The software-rendered and headless Editor results do not certify phone performance. No APK built. Raw evidence stayed private.

## PR #211 merged on 13 December 2026

[PR #211](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/211) merged into `main` at `a30157200f526f4d051bfdad1ca0ba8c18ab863d`. Verified parents `272b6ef52b774a638267ce4ba14dac7d223b640d` and `d7f32fdc20c63075274c775c6374c6324a68b46b`. The merge matches tested tree `8ce4b50a5c60b9ab6d6ddb037862b23671793453` with eleven changed files. The selected Codespace fast-forwarded cleanly. Local main, origin/main and GitHub matched. All 2,020 LFS paths were hydrated. All 271 Aaris C# files checked against the isolated Editor project matched the synchronized checkout.

Motion now integrates acceleration, braking and direction reversal within each frame. The camera follows resolved horizontal travel. The player reuses fixed terrain extents and Android schedules optional work around thumb input. Prone support, coat alignment and the skin bounds cover the measured low and airborne poses. No saved scene, mesh, gameplay quality setting or collider changed.

Unity 6000.3.26f1 Play Mode reproduced all nine failing travel and camera comparisons on the previous runtime. The final run passed all nine, including reversals and releases. At simulated 15 Hz, 60 Hz and alternating steps the first second of strafe measured 3.5215 m in all three runs. Alternating-step steady shoulder spread fell from 11.1 mm to zero at report precision. The 25 s, 100-bot headless Editor test passed with 1,500 measured frames, no missing frame records, p99 16.749 ms and maximum 20.574 ms. These timings include frame pacing.

The isolated graphics session returned 30 distinct player portraits across ten movement stages. The pose audit recorded zero escapes in 529,620 vertex checks. Settled prone hips changed from 99 mm below terrain to 131 mm above. Reviewed the three lateral knee flags. Two crouch-walk samples and one jump sample still show a wide bend. The Linux session had one depth-only attachment warning. Blank captures now fail validation. Continuous foot contact and full-world GPU performance remain unverified.

All eight PR and ten main push workflows passed, including the [movement regression](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/49112593014) and [mobile gameplay regression](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/49112592970). Five C# fixture suites, 98 local validation scripts and the Android-conditional compile passed. Pending device validation covers sustained frame timing, thermal load and physical thumb response. No APK build or release was started.

## PR #209 merged on 13 December 2026

[PR #209](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/209) merged into `main` at `272b6ef52b774a638267ce4ba14dac7d223b640d`. Verified parents `712604dab5dd18913d92613f97f40b25869731d2` and `b5cd1bb91a1de5d5e2cdd1ded58d4fdeac327b64`. The merge matches tested tree `061db3d1ce708447e03f13cc93285033e5588844` with nine changed files.

A swipe outside the previous target's cone and body now requests a new visibility check in the same HUD frame. The orange guide follows the first screen edge, leaves the reticle clear and briefly highlights a newly assigned rival. The label and guide hold their sides through small movements. Detailed rivals use the existing calibrated sprint clip above jogging pace, with shared stride timing and fallback for missing optional clips.

Six applicable PR workflows and all nine main push workflows passed. The [mobile gameplay run](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/49094275738/job/151017559990) checked 104 gameplay scripts. Controlled C# fixtures exercised 59,049 guide positions, 2,160 frames of small oscillations, 100 rival removals, fast swipes and sprint transitions at simulated 15, 30, 60 and 120 Hz.

Pending verification includes the selected Codespace checkout, native Play Mode checks for sprint foot contact and rapid aim changes, and Android play on a phone. No APK build or release was started.

## PR #208 merged on 13 December 2026

[PR #208](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/208) merged into `main` at `712604dab5dd18913d92613f97f40b25869731d2`. Verified both parents `2526889d893dea53eec1df83483cd5f8ae49b950` and `c983f9ad3b7b6e073b74472cd9225b07323d4aed` and the tested tree `81efd6a7837faf11a35b6fc60809414327733018`. The 14 changes are confined to gameplay, Editor scenarios and regression fixtures.

The HUD checks direct reticle crossings between cone scans with the shared visibility and cover rules. One orange guide and live distance follow the tracked bot. A player elimination reselects the closest living rival from the current player position. A passing rival cannot steal a live marker. Detailed rivals now blend the existing walk, jog and idle clips using measured travel, with a two-clip fallback.

Seven applicable PR workflows and all ten main push workflows passed. The [mobile gameplay job](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/49090680689/job/151006233972) parsed 104 gameplay scripts. Controlled C# tests covered 100 removals, 1,000 reads with no extra roster scans, off-target kills, simulated gait timing at 15/30/60/120 Hz and 8,000 steady ticks without redundant mixer writes.

Pending verification includes the selected Codespace checkout, Unity Play Mode scenarios for aim, encounter pacing and foot placement, and physical Android play. No APK build or release was requested or started.

## PR #206 merged on 13 December 2026

This supersedes the blocked checkpoint below. The nine commits through `361cdc97931f143f189721ae91e82b86ba847c08` were merged into `main` in [PR #206](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/206) at `2526889d893dea53eec1df83483cd5f8ae49b950`. Both parents and tree `956754c896acef2b2afb3ffd7c41ecf8d6aa8863` were verified. The selected Codespace was fast-forwarded to the same commit on clean main, with all 2,020 LFS paths hydrated. The preserved local rival branch at `e38301bc5dd439a3500cbd316c36b13a8380ab4e` and existing hooks were unchanged. All 24 push workflows succeeded.

### Scope and evidence

- Bounded diagnostic writes, Android low-memory cleanup across matches, fair ground probes, rig and pose corrections, one-pass wheel resolution and sliced material preparation are now in main. The roster remains at 100.
- The previous interrupted run expired with no completion. Its temporary workspace was gone. The task-owned diagnostics link was identified from its original operation and the regular directory was reinstated. The former temporary backup could not be recovered.
- A fresh isolated Unity 6000.3.26f1 run verified all 2,020 LFS payload hashes before import. All 272 C# files and shader sources matched. Import reserialized two settings files and upgraded a bush material only in the temporary project. No Editor-generated changes were published.
- Rival30 passed with 536 production pose frames, 45 recycled-rig frames, zero bounds reset error, standing height 1.783466 m, no pose or head-query failures and 11 captured views. The fresh actor equipped its helmet through the production API. Six views were visually inspected.
- 42 native rival shader checks passed across OpenGL Core, GLES3 and Vulkan. A further 136 Android tactical shader programs passed, with verified payload sizes and hashes. Android managed compilation passed with 19 assemblies. The earlier foot30 result remains attributed to 75ea.
- 71 source and integration scripts and eight C# test suites passed. On the controlled 1,500-construction wheel test, hierarchy queries fell from 13,500 to 1,500. No handset was attached. The timing of intermittent stutter on a Snapdragon 680 remains unverified. Use device frame, GC, memory, thermal and streaming traces for follow-up. No additional full-match restart series, APK, AAB or release was run.

---

## Unity Game Mission — BLOCKED checkpoint, 13 December 2026

Publication and native source installation completed, but interrupted access prevents confirmation of final native validation or mission completion.

### Connection blocker, current result and latest user scope

Repository `sundamunda299-rok/Unity-Game-Aris`, PR206, feature `fix/match-time-recovery-20261213`. Published candidate `361cdc97931f143f189721ae91e82b86ba847c08`. Actual merge commit: **NOT MERGED at this checkpoint**. Existing canonical checkout synchronization: **NOT COMPLETED; main remains 2f6abe80b1456094b4476a845090342590f83466 at the approximately 05:34 UTC snapshot**. Diagnostic-path restoration and evidence retention: **FINAL RESTORATION UNVERIFIED because the connection is offline; preserve the ownership journal and existing evidence**.

The exact existing Codespace connection is OFFLINE. Last heartbeat: **05:27:59 UTC**, 13 December 2026; last final-job output: **05:27:51 UTC**. Original job `job_bfb941c2b359e2d02185fd9a161a0b1f` was last recorded as `RUNNING_WITNESSED`; that is historical execution evidence, not proof of its current process state or completion. Final 361 publication and native installation/identity were witnessed successful at **05:26:29 UTC**. The installation receipt `/tmp/aaris-marathon/native-helmet-fixture-install-361cdc97/receipt.json` has status `INSTALLED_FINAL_NATIVE_SOURCES_REQUIRES_NATIVE_QA`. Only the final Rival30/shader outcomes and current host/process state remain unknown; completed installation is not a native QA pass. PR206 is still open/draft and mergeable at published head 361cdc; mergeability and green CI do not supply the missing native result.

Do not submit a duplicate job, restart the run or act on another host. If the same connection returns, first inspect the existing job and its preserved receipts. Preserve all current files and ownership journals.

The user asked to finish and merge with only necessary live checks. No further full-scene graphics, V4, GC, marathon/restart loop or repeated cadence sweep. No APK/AAB, release, build dispatch or deployment. Older next-action lists below are historical for their named revisions/tasks; they do not reinstate the declined work.

### Exact revisions, failures and final evidence

The chain is f527 → 04d3 (original 20 paths) → 75ea (one production Presentation path) → 361cdc (one Editor QA path). All production sources at 361cdc are identical to 75ea. The final manifest preserves 320 source/config guards, 36 cases, 16 watched requests and observers; it changes only candidate plus QA459e→e125.

The actual 04d3 Rival30 failed on four boot vertices with up to 8.78531 mm bounds escape. The 75ea correction adds 40 mm sole and 20 mm crown travel to the existing envelope, with the center shift; rig/palette/collider/proxy/width/depth/offscreen policy and 5 mm QA tolerance remain unchanged. The original failed receipt remains intact.

The actual 75ea Rival30 reached 536 poses, death checks and 45 pooled frames, maximum bounds-reset error 0 and height 1.7834659 m, but its final receipt remains FAIL. The new actor had never equipped the helmet the fixture required: fresh Health durability 0, no drawn helmet and zero helmet landmarks. 361cdc adds only seven QA setup lines: assert fresh bare Health and call the actual public TryEquipHelmet before unchanged observation. No production or numeric-gate change; do not relabel the 75ea failed run.

| Final check | Actual recorded outcome |
|---|---|
| Native Rival30 on 361 | UNKNOWN: final receipt unavailable after the connection went offline; no PASS/FAIL conclusion. |
| Selected rival/tactical shaders on 361 | UNKNOWN: no confirmed completion or individual case receipts; do not claim the cases ran. |
| One foot30 on 75ea | PASS in 180.2 s; temporary policy/QA overlay restored. |
| One Android managed-only compile on 75ea | PASS in 39.729 s; existing managed-output validator PASS. No APK/AAB. |
| 75ea terminal CI | 22 success, 3 conditional skips, 0 failures at 05:23:48 UTC. |
| Actual final 361 CI | Terminal snapshot at approximately 05:34 UTC on 13 December 2026: 24 check runs, 21 success, 3 conditional skips, 0 pending and 0 failures. |
| Temporary foot QA restoration / final source identity | 75ea temporary foot overlay RESTORED to baseline QA459e. Final 361 installation/source identity succeeded at 05:26:29 UTC, with status INSTALLED_FINAL_NATIVE_SOURCES_REQUIRES_NATIVE_QA. The current disconnected host state remains unverified. |

The 75ea foot and Android backend job closed and drained successfully. Android validation receipt SHA256: `98bbdee3911645d2fa70553bbbc2eafe874945e144f0fcdc21ca7ed101247867` (3627 bytes). The foot and Android evidence stays labeled 75ea. The later Editor-only pooled fixture amendment does not change production bytes; the intended final 361 Rival execution must validate that QA source, but its final receipt is currently unknown. No foot rebase, Android repin or repeated run was added. The foot label is **Editor fairness under production Adreno610 render settings**, retaining 100/180/3, all fairness/support gates, 182 policy observations and 900/1080 bounds. Its original DesktopHigh failure remains intact. No Android bootstrap/device-FPS or physical-handset claim follows.

### Earlier proofs retained without relabeling

04d3 scoped controls: 73 decoder, 37 integrity, 39 vehicle and 39 complete skin-helper checks passed. Native materials: 21 null slots removed across 11 assets with retained raw Editor JSON and native property semantics equal. Strict hydrated mesh/GUID validation: 1492 assets passed in 72.589 s with unchanged inputs; the original missing-yaml and failed sequence receipts remain separate. Native vehicle pair: four baseline early-ready failures reproduced; candidate four normal types, two cancellations and six teardown checks passed, native ledgers zero. Actual 04d3 and 75ea source promotions preserved all 320 guards, material/meta/settings inputs; mode-only staging failures remain historical.

Historical f527 Editor/Android and V3 aggregate PASS retain their revision labels and first-round driving/traversal limitation. No new full-scene, V4 or GC gameplay outcome is asserted.

### Preservation and handoff CAS

Preserve unpublished branch `preserve/rival-live-motion-20261212-201` at `e38301bc5dd439a3500cbd316c36b13a8380ab4e` and its thirteen unrelated files. Keep PR191 lobby/wardrobe work, PR185/186/192 histories and the 04121 forefoot alternative distinct; this checkpoint neither accepts nor discards them. Preserve hooks, cache, SSH transport and foreign work. No reset, clean, stash or force push. Restore task-owned diagnostic redirection only through its real ownership journal and retain outputs.

On later completion, freshly re-read state/cd-handoff HEAD and HANDOFF.md at that immutable revision and reconcile the actual merge/native receipts while preserving the full exact current history and concurrent notes. Use the fresh 40-character Git blob SHA for contents CAS; on conflict re-read/reconcile rather than overwrite. When the same selected host is reachable, fetch AGENTS/HANDOFF at immutable main/state revisions and deliver AGENTS.md, HANDOFF.md and checkpoint.json through the unchanged reviewed atomic receiver. Delivery and its receiver acknowledgement are currently unverified; do not claim them while disconnected. Optional portable checkpoint fields may remain absent if the genuine private operation journal is unavailable; do not invent/retarget operations or PROJECT_READY and do not query an earlier host. Exclude credentials, licensing material and private terminal logs from public notes.

---

# Unity-Game-Aris handoff

## 2026-12-13 IST · Active match-time recovery marathon

Candidate `f5270374ecbf76ef7b7ef98f590ad52372967828` is clean in the original Codespace and published on `fix/match-time-recovery-20261213`, draft PR #206 over main `2f6abe80b1456094b4476a845090342590f83466`. It bounds diagnostics I/O backlog, preserves and revalidates Android reclamation intent across scenes, exposes memory-query failures, schedules fair foot probes, corrects corpse skin bounds, resolves vehicle wheel identities once per build, and integrates the reviewed nine-file #194 correction. Subsequent fixes propagate legacy pose failures and report native cleanup owned by an earlier scene. Do not infer target-device performance from these source changes.

The exact current candidate passed real Unity 6000.3.26f1 Editor import and Android managed script compilation, producing 19 fresh assemblies. Earlier native failures remain preserved: 4884f20d exposed a cleanup getter inside the wrong conditional block; c0f2a6b6 fixes it. The 2a5afa4c Android compilation exposed the missing Task namespace still needed by the existing ExitHistory coroutine; f527 restores it. Current GitHub checks are terminal: 18 success, two historical branch-conditional skips, no failures. Final follow-ups require fresh current-head checks before merge.

All 2,020 tracked LFS paths were independently verified by size and SHA-256, totaling 4,503,726,352 bytes. Baseline passed all 305 validation scripts; candidate eeaec856 passed all 310 against full Codespace assets, plus 51 separate infrastructure/selftest fixtures and 52 fresh DXC programs. Five further hydrated-asset checks passed. The strict MapBuild Git/LFS repair in 2a5afa4c passed 37 regression tests and its actual 1,655-path verification: 1,644 LFS payloads plus 11 ordinary Git blobs, including full referenced cache verification. Asset inputs are identical at f527. The second historical MapBuild failure, incorrect vertex stride/index assumptions across 1,492 meshes, has a separately reviewed metadata-driven decoder and 49 portable regression tests; actual hydrated verification and promotion remain pending. A separate Editor skin-bound QA finite-value repair passed 39 complete-helper Mono assertions while preserving the original 10,000 independent corner oracles and 100,000 zero-byte transforms; it is not promoted yet.

Baseline V3 completed four starts with 100 rivals and three actual result-button restarts. Natural active durations were 251.639758 / 300.000246 / 300.000044 / 300.000216 seconds; each round covered movement, combat, kills, loot, driving and exits. Overall status is FAIL because the first natural death preceded the strict 300-second gate. The 81,772 frame records and 735,948 native counter records passed consistency checks, with zero observed gameplay runtime errors. Baseline Playing wall P99 was 17.139 / 17.185 / 17.142 / 17.137 ms; CPU P99 was 4.323 / 4.264 / 4.334 / 4.125 ms. No sustained two-minute CPU cliff was demonstrated on this Null-graphics host. A cold 28.734 ms vehicle build aligns with a 43.723 ms wall interval. Whole-Editor allocations average 276–304 B/frame including the observer; no zero-allocation claim. Managed used memory rises 3.68–4.10 MiB during Playing and is reclaimed on subsequent starts. Total Unity memory changes in content-related steps, rather than remaining flat. Most distant actors use existing dormant/virtualized representations.

The unchanged frozen V3 candidate soak is currently running under the quiet native lease. Its first round became stationary while trying to reach distant cars, so that interval is not continuous-gameplay stress proof and its coverage failure must remain. Independent source review demonstrates a driver bug: changing requestedYaw does not alter the nonzero Vehicle/Bounty destination direction. Its horizontal obstacle ray also cannot see the production motor's legal shoreline rejection; the actual shoreline cause remains an inference until captured with terrain/footing diagnostics. Later candidate rounds are advancing with movement/vehicle activity. Do not change or stop the current frozen source to disguise the failed round. A separate bounded normal-input V4 recovery driver is being prepared with preserved health, world, 100-rival, 300-second and restart gates; matched-observer before/after claims require matching V4 evidence.

Next: finish and analyze candidate V3; verify/promote the reviewed Editor/tool-only checks; run fresh native gameplay, pose/pool, GLES3/Vulkan shader gates, allocation callstack capture and full-world graphics/video inspection; rerun continuous-coverage soak as needed. All raw evidence and temporary scripts remain under /tmp. GC capture tooling has independent refusal/ownership and late error/warning ledger controls; native capture is still pending. Full-scene software capture is separate from timing acceptance. Preserve failed and incomplete outcomes. Physical Snapdragon 680/Adreno 610 frame pacing, GPU headroom and thermals remain unverified.

Finish with current-head required checks, a ready #206 PR, the already-authorized merge and safe original-checkout main fast-forward to the exact merge commit. No worktree, APK, bot-count reduction, emptied world, restored zones, gameplay shortcut or weakened validation gate. The diagnostic-path redirection is task-owned and must be restored after native testing. Main is not yet updated by this task.

## 2026-12-13 IST · #201 verification on the merged tree

The final PR head 2d8c00f1 and merge 2f6abe80 have identical trees. All 13 main push workflows succeeded. The isolated export passed 1,284 Python unit tests, 18 C# runners, 20 source checks, 52 DXC compilations, Android script compilation (19 assemblies), and 116 GLES3x plus 116 Vulkan shader program compilations. Terrain seams and 7,508 placements were checked separately. Legacy vendor reconstruction and pose image evidence were not validated on this tree.

Unity 6000.3.26f1 Null graphics Play Mode measured 57,974 intervals across four 100-rival starts and three Play Again transitions. Zero missing windows, missing snapshots, frame gaps or runtime errors on this series. Measured duration was 300/66/300/300 seconds. Overall gate FAILED. First match lacked loot and a measured kill. Second ended early. Third and fourth covered kills, loot, driving and exits. Five-minute runs had P95 16.74 ms, P99 16.77 ms, maxima 37.18/22.42/17.91 ms. Mean Editor GC allocation was 13,700 B/frame. A 28.54 ms vehicle build fell in the spike window of match one. Largest raw initial world transition was 1.54 s. Target and drop shared the passive HUD layer in the three long matches. No Android frame pacing or thermal conclusion.

A separate Mesa OpenGL capture under the Adreno render profile produced 21 HUD frames at 640×360 before stalling. Two initial frames had cyan artifacts. The remaining samples showed terrain, player and HUD. Both visual sessions were stopped after software rendering stalled. No phone or native Vulkan runtime verification. Evidence remains temporary in the Codespace only. Production worktree is clean on main. The local preservation branch from the preceding checkpoint remains intact.

## 2026-12-12 · #201 merged and Codespace synchronized

Merged #201 at 2f6abe80b1456094b4476a845090342590f83466 with the exact reviewed tree dc14c123ecba181cdaa7172572d6430c071cd101. All ten applicable PR workflows passed, one conditional workflow skipped. Remote main, origin/main and clean Codespace main matched after fast-forward. Thirteen unrelated working files from fix/rival-live-motion-20261212 were saved locally on preserve/rival-live-motion-20261212-201 at e38301bc5dd439a3500cbd316c36b13a8380ab4e. Their full patch and SHA-256 checks matched before and after switch. Do not discard that unpublished branch. Unity retest on an isolated source export is pending. Android device frame pacing and thermal status remain unverified.

## 2026-12-12 · Compass isolation and interrupted follow-up soak

Continued PR #201 on 2d8c00f165dc161f7c0aec882d627222c17253bd. Both moving bearings now share a passive child canvas when the first supply flight begins. Five viewport geometry cases passed. Awaiting fresh CI and Unity verification. At b2ae0576 the full Python discovery run passed 1,284 tests and all 18 standalone C# drivers succeeded. The additional CPU-only soak reached at least 153 seconds before loss of the hosting session. Its first 105–120 second interval had a 16.73 ms P95. Treat the run as incomplete until the real logs are reconciled. No device FPS, thermal or rendered acceptance. Preserve separate local rival presentation changes and the open #194 draft.

## 2026-12-12 • Sustained Android match profiling, PR #201

Ready head b2ae05762396f62dc9e3a0928dd777c012c79e8d against 55dc8342. All ten applicable PR workflows passed. Fixed Android deferred collider retirement ownership, support pin deduplication and queue compaction, spread distant loot retirement over eligible frames, released targeting scratch references, recognized common Adreno 610 names and measured the whole Android sampling interval. Unity 6000.3.26f1 compiled 19 Android assemblies on 39f1ba62 and 116 GLES3x plus 116 Vulkan shader programs on unchanged shader sources. No APK.
  
The baseline and first revision each exercised four matches with 100 rivals and three actual Play Again transitions, no runtime errors. At 1160c175, two rounds lasted five minutes. Two ended early through ordinary deaths, so full duration acceptance failed. Full-round Editor P95 stayed near 16.74 ms. The 36.857 ms baseline peak at 114 s was in a window with 28.576 ms of vehicle construction. A similar cold vehicle cost occurred during candidate descent. No persistent two-minute cliff demonstrated on the CPU host. Timing includes Editor observers and excludes graphics. Keep phone thermal, frame pacing and unverified sustained graphics tests open. Further native replay, final Android compilation, PR integration and safe synchronization are pending. Preserve concurrent rival work.

## Sustained match profiling, PR #201, 12 December 2026

Head 11529306e6e2c4bb1348dfe3f2cc7bb27f7f4a3f over 55dc834. Recovered a reproducible stale collider retirement, bounded the ongoing release queue, paced Android loot retirement and reused the fallback targeting cleanup from the rival work. Added full-interval Android timing to supplement the 180-frame quality controller. All ten applicable GitHub workflows passed. One historical branch-only job skipped.

The 1160c175 Unity 6000.3.26f1 CPU-only run achieved a complete five-minute gameplay segment and three Play Again transitions. Other rounds ended early. Native Android compilation, shader checks, further gameplay and visual checks on the latest revision are pending. No device or thermal acceptance. The independent rival work in the shared checkout must be preserved.

## PR #194 — native posture correction, 12 December 2026

Latest draft head `7672057d6d5e66b5ab45f4c8270c2651772c7033` over `0e8c4433e968d212d8f39d695c96de3b9a5a146a`. Native side views and 61 straight running frames confirmed a mean 11.98 degree backward lean. The new spine calibration and gaze correction turned it into an 8.25 degree mean forward pitch, with explicit idle and moving angular checks. The procedural pose test now checks all 15 expected joints individually. All 247 selected tests and the complete Unity 6000.3.26f1 Play Mode test at 30 Hz on software OpenGL Core passed. Standing mesh 1.7835 m, bounds 1.780 m, leg ratios 48.05% and 48.31%, 32 phase bins, 3.38 cycles. The earlier OpenGL 60 Hz test on the parent did not finish. Although Vulkan was requested, Unity reported Vulkan detection 0 on the CPU and switched to Mesa OpenGL Core. Check the actual renderer in the log. No worktrees.

Full-map runway input capture is in progress. Confirm the recording, HUD events, reaction and side-by-side evidence before acceptance. Verified all nine hashes and repeated Android compilation on 7672057 with 19 assemblies, 42 shared shader checks and 120 subject programs. All passed including GLES3x and Vulkan compiler targets. The native tactics test passed 67 checks. Device frame tails, draw calls and GC remain unverified. Keep PR #194 in draft and leave main unsynced until acceptance.

## Rival live-motion follow-up — 12 December 2026, native geometry and pose video accepted; full-scene test in progress

The original Codespace checkout remains on `fix/rival-live-motion-20261212` at `0e8c4433e968d212d8f39d695c96de3b9a5a146a`, with exactly three task-owned unstaged files. Director prewarm SHA256: `87aa02f37c676c51c465b165ffc4f43ba6854cc2a8bda3ce8a4d67373d26384f`. Current runtime: `04121e422a733786a4001eb5a0ac9f512af4d2446ec4dc819e4240fafd0fe647`; persistent geometry QA unchanged: `6d31020456b32edb26cfca3cc33de2238e3dfe2c8d32a597c4b1392d9dd033b8`. Guarded single-file application preserved HEAD, branch, index, hooks, status paths and mounted modes, backing up prior bytes and diff under /tmp/aaris-livefix-20261212/production_patch_04. These exact sources passed 39 logged existing source tests. No local git commit or hook mutation was used.

The previous `posture_foot_candidate_02` on ac34 correctly FAILED: 536 completed native/floor poses, 16 run bins, 3.384 cycles, eight violating poses, maximum 24.534 mm below the actual floor in slow phase 7, frame 355, right boot vertex 3769. That vertex is 94.003% RightToe_End and 5.997% RightToeBase weighted. The right heel was legitimately raised; ToeBase local rotation already matched calibrated idle, so blending that local rest alone could not remove inherited downward world pitch. Its six-second observer separately failed at 18.661 mm during steady running. Both exact side/front videos were privately transferred and actually reviewed by root and a second reviewer; they showed stable near-view proportions and alternating leg motion, but could not establish millimetre clearance, distance transitions or handset performance. Failed evidence is preserved.

The new 04121 runtime derives conservative world-metric forefoot support envelopes from actual toe-subtree-only skinned vertices during the existing loading prewarm, validates descendant transforms over 32 native run samples and idle, and releases loading references. At runtime, a bounded allocation-free toe-world-rotation solve corrects only an actually penetrating forefoot envelope after the existing ankle/foot helper. Raised-heel motion, original ankle IK, reach/release, bone positions/lengths/scales, bounds, cached native/completed restoration and physics budget are preserved. Source review, exact-source native real-mesh validation and both pose-video reviews are now complete for the isolated pose fixture.

Native `posture_foot_candidate_03` completed with exit 0 and ACCEPTED_NATIVE_REPORTS through frozen runner v6 `e425a74550e6bf36cc558a4594132bfe05259b924fc8682ca7d7f75478179454`. The unchanged persistent gate passed 538 completed native poses and 7,969,394 actual vertex samples, 16 run bins, 3.439 run cycles, zero skipped floor-support matches and zero violating frames. Maximum actual floor penetration was 0.452603 mm; maximum own-renderer-bounds excess was 2.337098 mm, both below the unchanged 15 mm threshold. These values are not literal zero error. All ten named lifecycle photographs were produced.

The supplementary observer `7337eb6e4fc57cc577688eee0e344c77fe033faefb124b83a8719a5cbccd83c7` passed 271 native samples and captured 108 paired 960x540 frames over nine seconds. Slow phase 7 now has 37 native samples and 15 capture pairs; its worst actual floor height is -0.097176 mm. Mean steady forward pitch is 5.555119 degrees and maximum leg-segment change is below one micrometre. Both actual side/front MP4s were encoded at native 12 Hz without interpolation, privately transferred, and independently reviewed by root and another reviewer, including dense critical slow-step frames. No limb elongation, resizing, sustained two-foot hovering or forced whole-boot flattening was seen. Mild slow-step bounce and the continuous reclined armed idle remain visible. These tracking views cannot establish precise sliding, distant LOD behavior or frame performance. The first-stage helmet/armed-pose change overlaps the existing fixture's real equip/damage test; it is not itself proof of a production near-handoff defect.

A separate exact cost fixture `52491878ca0e069bfe915a88fc77d491e601656cbb849434b975afb4a371a660` has been independently source-reviewed, installed and compiled through frozen v7, but not yet executed as a benchmark. It measures raw reset-only, original foot-helper pair and combined residual-helper pair scopes on real completed native poses, with replay parity, actual active and unchanged-clear branches, zero-allocation checks and positive allocation controls. It correctly distinguishes truthful local-toe change from inherited toe world motion. Whole-frame and device performance remain separate. Frozen runner v7 is `842802c9da22cc085630594b42d56f0a178ad4ba82ebef6c14f6f72fca2c28fe`; comparison consumer is `2dd8072dee42c7462ade134c560aea5d5a7ec55267dd46c17f8bbaa0367027c3`. Exact-source managed Android compilation passed with 19 assemblies; no APK, shader stripping, IL2CPP or handset result is implied.

Earlier ce30/ac34 results remain historical and are not substituted for the new 04121 evidence. The immutable export retains 7,633 tracked paths and 2,020 verified LFS paths (1,904 objects); its historical source overlays and failed v4 provenance run remain untouched. Actual rendering is software OpenGL Core/llvmpipe; requesting Vulkan did not produce Vulkan execution. This alternative remains separate from PR #194 at `7672057d6d5e66b5ab45f4c8270c2651772c7033`; do not combine its algorithm or evidence.

Full original-scene `scene_forefoot_candidate_01` is running on the same exact candidate through v7. The production spawn completed with 100 original living identities and all four original terrains/foliage intact. It is still settling its first full-world rendered view; no approach/combat/pair-photo acceptance is claimed yet. A read-only process check at 11:40 UTC found only this task's Unity processes, but quiet conditions must be rechecked for later benchmarks.

Still pending: full original-map distance transition, movement/look/HUD approach, real damage and bot reaction, same-plane player/bot height photograph, quiet cost and real-clock frame/GC comparisons, final current-head CI, clean PR merge and same-checkout sync. Physical Snapdragon 680/Adreno 610 measurements are unavailable here. Main remains `55dc8342a7b77ac68a8a74ef1c35f3e0e01ab5c8` at the latest read and has not been merged or synced. All temporary scripts/tests/media stay under /tmp; no worktree, APK, bot/world/quality reduction, test bypass or bounds padding.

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

## 2026-12-14 mobile touchdown and loot HUD

PR #239 merged as main `54727587033a57a283d8b749f171e23d5d413c02`. The selected Codespace fast-forwarded from `3a219f8972700e09076759fe9815ac64778091f6` to that exact revision with a clean working tree.

Flight rendering and the brief touchdown window use the smaller world target on monitored Android devices. Nearby supplies can stream under canopy, weapon fallback retries stay live during streaming, slow frames skip new speculative vehicle clones, and the pickup button names its item. Overhead leaf sources remain eligible in the camera view.

Verified 1,409 local tests and 15 executed PR checks. Unity 6000.3.26f1 passed the world render-budget, roof and leaf resource, enemy cue, match-end, vehicle-loot, and medkit checks. The rendered presentation run reached touchdown and 38 cases before its supply-phase time limit. Boarding, parachute, combat HUD and the separately staged victory overlay were captured. Unity Roslyn compiled the runtime with Android symbols and Editor references. The selected Editor lacks Android Player support. APK packaging and real handset FPS remain pending.

## 2026-12-20 responsive touch, vehicle HP and offline audio

PR #366 merged to main as `1e0563701f812764789deb08748488299039b17c` from validated candidate `7ec98e5ef7b15610346d548644447ccf27d2b203`. Existing Codespace fast-forwarded to that exact main revision; local and origin/main matched, clean status. No worktree, APK build, original map/terrain change, or bot-count change.

Fire touch edges resolve against the final camera and same-pointer coalesced drag/lift travel is retained, with separate jump ownership and Gloo Wall prewarm/cancellation. Vehicle motors receive real weapon and grenade damage with 600 HP, compact/detailed HUD percentage, persistent solid wreck, safe exit, disabled steering/throttle, bounded shared-material wreck burst and explosion cue. Wreck burst is presentation only, not a secondary area-damage mechanic. Grenade ticking, recovered speed/load/gear engine loop and original lobby loop are packaged local Resources/SFX WAVs, generated by deterministic local script with provenance; no CDN.

All 13 applicable PR workflows passed; the branch-specific native workflow skipped. Unity 6000.3.26f1 native Play Mode vehicle suite: 40 PASS, zero errors/failures. Audio suite: 74 PASS, including zero managed allocation on 256 warmed pooled dispatches and no new audio sources. Tactical input: 35 PASS. Headless production HUD: 156 PASS, three matches/two restarts; same-owner repeated fire drag expected=2.88 actual=2.88, reused-finger check passed. Four whitespace-only Editor import edits were proven generated by this run, backed up under /tmp and restored before fast-forward. Native device audio latency, physical multi-touch response and Snapdragon 680/Adreno 610 FPS were not measured; no APK built.

## 2026-12-20 continued responsive touch, tactical sequencing, vehicle blast and local audio

PR #367 (28 intended paths) merged to main as `f557dc93db13728b73e4c34e86a86292c44e527d`, tested candidate `da9ee16198894e09ae4543ab731156ee261b5de5`, exact tree `de069ae72358264d8ec428736c20b9e562278368`. Existing Codespace safely fast-forwarded from `1e0563701f812764789deb08748488299039b17c`; local HEAD, origin/main and exact tested tree matched. Working tree clean. Four solely Unity-generated animationImportWarnings whitespace changes were byte-verified, backed up under /tmp and restored; no unrelated files overwritten. No worktree, map/terrain edits, reduction of 100 authored bots, zone/door additions or APK build.

Fixes: same-frame Fire drag handoff without two-owner stacking; cancel/recycled release distinction and pre-motor orphan Jump reconciliation; one eligible already-completed Fire tap can cross tactical takeover and resolves after the same frame camera, with no replay, no cooldown bypass, no stale held fire. Wall/frag deferred release follows camera/jump and authority rules. Grenade pooled owner collision pairs cleared. Existing 600 HP car retains damage/solid wreck; one cover-aware secondary combatant blast on irreversible wreck, 6m and max 90 HP quadratic falloff, seat explicitly covered, no car/wall cascades, bounded scratch prewarm and saturation correctness. Distinct original vehicle_boom.wav, local Resources/SFX; deterministic 34 generated clips, original lobby/engine/tick and protected world audio routing. Lobby listener/async/pause lifecycle, no CDN. All 37 WAVs inspected for clipping, none clipped.

Final exact candidate: 12 PR workflows success; branch-specific native workflow skipped and mobile native AI job skipped. Unity 6000.3.26f1 direct Play Mode native HUD 171 PASS, full tactical 421 PASS (3 matches/2 result-button restarts in each), audio 91 PASS, tactical authority 35 PASS, vehicle 41 PASS zero errors/failures, frag cover 36 PASS, Combat Feel 239 PASS zero warnings, driving input 24 PASS. Thirteen selected static suites 76 checks passed; full CI parser/weapon/asset validation passed. Android conditional runtime compiled 118 actual runtime sources with Unity Roslyn and 266 Editor references; Android Player module absent, not an APK/device build. Detailed HUD smoke initial launch rejected requested-vs-runtime mode mismatch before gameplay; same source passed corrected explicitly configured detailed run, 100/100 spawn, 3.333s Loaded, native hitter and original 5-renderer rig retirement/restoration, 1548 capture rows no gaps/overflow. Separate local sparse checkout could not run six of 37 initially selected suites due missing asset/Mono prerequisites; full repository CI supplied applicable gates.

Three 300s compact headless runs: previous main baseline 300.005s, 17,993 Loaded rows P95 16.736, P99 16.763, max 141.213ms (one above 20ms); intermediate candidate 300.017s, 18,001 rows P95 16.732, P99 16.759, max 21.180ms (one above 20ms). Final exact SHA 300.000s, 18,000 Loaded rows frame interval P50 16.6665, P95 16.7360, P99 16.7595, max 17.1043ms, zero above 20ms; GC raw P50 0, P95 510, P99 1118, mean 149.96, max 21472 bytes/frame. Initial 100/100 spawned and alive; 18 remained alive at end through actual match eliminations, not population reduction. Final 143 accepted real SMG shots, 91 HP-loss events and reused damage popups, 7 attributed kills, 7 pooled visible crates, 42 real incoming events; 18,894 total capture rows, no gap or overflow. Existing setup-only health reserve restored to normal 200 before warmup/Loaded, no measured healing injection/relocation of targets. These uncontrolled headless repeats are not attribution/handset FPS guarantees; no GPU rasterization/device touch latency/device audio tested. Separate 17 process RSS samples every 15s over 240s of final run: 2146480–2146512 KiB (32 KiB range), not Android RSS/managed/native split. Full tactical controlled stress sample 45.000s, 2698 frames, 100/100 alive, P95 16.739ms max 16.952ms; director-turn P95 0.021961ms. Logs/captures retained under /tmp only. Physical Snapdragon 680/Adreno 610 GLES3/Vulkan, audio perception and multitouch latency remain unmeasured; no APK build requested or triggered.


### 2026-12-20 — mobile lag follow-up: PR #371 merged

Canonical main 5275b21c0358f6d81ed7994945cfd3b953b64082, tested candidate 44d8df169b366c771f9b2e0cbc31134d0e5a4523, exact merged/tested tree 2249b46049ae4dad36f65c059338d0909323eafb. Codespace main fast-forwarded to canonical and verified clean. PR #370 (dfdcb3763d93c0216c0d2f5f36e8128425a8bb72) was merged concurrently; retain its sustained low-throughput and fully faded grass culling changes. PR #371 additionally replaces redundant per-root distance checks for fully visible 192-instance batch splits with contiguous two-span copies; keeps all internal batches full, existing scope/fade thresholds, authored density/root records, trees, tactical cover, collision, weapons, and 100-rival roster. Four source/test/docs files only. Local pre-#370 independent QA checkpoint was not published; the Codespace auto-fork remote selection was reconciled and canonical origin/main tracking restored, no fork push. Unity-generated QualitySettings serialization and four FBX meta whitespace changes were backed up to /tmp and restored exactly; no map/asset edits or worktree.

Unity 6000.3.26f1 graphical GLCore comparison on four terrain tiles: 173,452 painted roots; 256 camera samples matched pre-#370 reference poses and alternating 40/64m envelopes. 323,741 old candidates vs 198,249 submitted roots (38.763% combined reduction, not overall FPS), 1,155 packed batches, 24,124 split-root distance tests avoided specifically by PR #371, 0 warmed managed bytes, observed mean callback 0.0735ms old vs 0.0531ms combined (Linux Editor only). 18,432 3D boundary samples: 8,823 kept, 9,609 collapsed, no positive-weight root dropped. All 75 pixel sweep samples (five sets of 15) identical and all 31 render JPEGs byte-identical to pre-#370 baseline. 27 foliage source/math groups, 5 wind tests, 4 tree-shadow tests and all 3 PR CI workflows succeeded. Production C# mobile-diagnostics replay 122,552 assertions, Android streaming admission 38,187 checks and both 606-check non-Android variants passed; controlled API fixtures, not physical-device measurements.

100/100 initial rival full-scene compact headless baseline b1f9f0c6 (180.017s; 10,801 Loaded production-enabled frames): P50 16.6666ms, P95 16.7303ms, P99 16.7591ms, max 18.945ms, no >20ms frames. Final exact candidate 180.000s, 10,800 Loaded production-enabled frames: P50 16.6660ms, P95 16.7321ms, P99 16.7558ms, max 19.9014ms, zero >20ms or >50ms; raw GC median 0, P95 510, mean 160.19, max 21472 bytes/frame; real sustained combat, physical scopes, HP/damage and close-rig QA passed. These are uncontrolled Linux headless repeats, not proof of handset GPU/thermal/FPS. No Snapdragon 680/Adreno 610 handset trace or Android player module available. Request user's in-match three-finger performance overlay Copy report (after symptoms), correlate timing/thermal/GC/streaming from phone; do not claim total lag eliminated. No APK build requested or triggered. All temporary logs and rendered captures in /tmp only.

## 2026-12-20 current Gemini audit gameplay follow-up

PR #402 merged to main as `60473fbe0d67834252b8834d7002e33541952680` from validated candidate `dc5f237042d9d99a305ae7d58f69700f258a0986`. The selected Codespace safely fast-forwarded from `c7498d71e20ac0dd86c2cb3b736701ae0c118c1b` to that exact merge revision. Local HEAD and origin/main matched and the working tree was clean. The existing supervised audit continued on the new main revision. No new audit, APK, release, asset, quality-profile or audit-tool change was started.

The battle HUD now treats death- and pause-hidden controls as unavailable, so the invisible movement-stick area cannot capture camera touches and Fire drag cannot pass through during the transition. Fire-button contact ownership is separate from actual trigger ownership. A Gloo Wall confirmation thumb stays captured but cannot steer the camera, keep another Fire button shooting, or suppress its cancellation. Exact pointer cleanup covers normal lift, cancellation, orphan reconciliation and HUD shutdown.

The two added regression cases failed on the previous main source and all 11 pointer lifecycle tests passed after the fix. Battle hardening, battle-feel simulation and all other local HUD-focused validation modules passed. Exact candidate workflows [Mobile Gameplay and Hotpath Regression](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/50658793988) and [Map explorer checks](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/50658793993) passed, including every saved AarisWorld C# syntax parse, the five-button HUD contract, mobile camera/hotpath checks and 10,000 weapon transactions. The selected Codespace has no Unity Editor executable, so native Unity import or Play Mode was unavailable. Physical Android multi-touch, FPS and GPU behavior remain unmeasured.

## 2026-12-21 additive scene ownership audit follow-up

PR #408 merged to main as `5f2b1e77dad1c22a4a90af2b9429987e5d244fd7` from exact tested head `f417ceb2e880fe0467055fd1e1002b59f0bed966`. The selected Codespace safely fast-forwarded from `1f653b157a113ccabbf65992856767f2c9a8c825` to the merge revision. Local HEAD and origin/main matched and the working tree remained clean. PR #403 through PR #407 were retained by building from their latest main.

Additive scene retirement now revalidates the exact scene handle immediately before dispatch and passes that verified Scene to Unity. A same-path replacement owned by another loader is retained as external instead of being unloaded. The load-side guard preserves its own matching ownership. Unity 6 synchronous scene-call work is recorded even when the asynchronous request throws or returns null.

The new source contract failed before the fix. Exact-head CI passed all four applicable workflows. The production C# state machine passed 164,709 Editor-path and 164,772 Android-path assertions, plus full C# syntax, mobile hotpath, source formatting and related thermal, scene-fence and asset-reclaim checks. The selected Codespace has neither a C# compiler nor a Unity Editor executable, so native Unity import and Play Mode remained unavailable. Physical Android FPS and GPU behavior were not measured. APK and release paths were untouched.

After synchronization the existing GA status reported both the worker and supervision stopped. It was not restarted or resumed, and no new audit was created. The recurring follow-up should remain closed unless the owner later starts a fresh explicitly requested audit.
