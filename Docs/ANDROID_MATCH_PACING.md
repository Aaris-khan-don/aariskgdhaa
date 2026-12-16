# Android match pacing and combat checks

## What changed

At a 30 Hz smoothed cadence the constrained profile can start six primary sight searches per frame. Previously each blocked search could investigate six more actors. The separate FIFO now admits two blocked searches at this cadence, with a maximum of 12 alternative candidates in place of 36. These are worst-case candidate counts, not timings or ray counts. A deferred turn checks the original target again. Movement, visibility at the instant of a shot and the two real player-attacker reservations remain independent. At 60 Hz and 10 Hz the corresponding fallback limits are one and three searches per frame.

A 50 ms interval on a 30 FPS target can escape both the short missed-frame history and the severe-hitch criteria. At least two affected windows in each half of the last eight roughly one-second windows now limit speculative camera prefetch on constrained hardware. This signal leaves mandatory chunk loads, collisions, render scale and scene content alone. Quiet windows, pauses and changes of target cadence release the history.

Compatible visible gear meshes share submissions by weapon layout, part, submesh and layer. A late pose, unsupported device, transparent material or singleton retains individual rendering. The counter reports C# submissions avoided before culling. The actual GPU draws must be read separately. Ground track filtering uses continuous road UV derivatives to avoid unstable widths at track centers. Distant actor shading adds warm ground bounce and cool sky fill per vertex.

An engaged rival can stage one inactive cover object during its delayed reaction when art and the frame budget are available. It spends its own stock only after checking current support, clearance and sight. A reload or heal still takes time. A low-memory signal drops spare cover. A drawn gun shows a center mark and an equipped optic shows a small rim before firing. Magnification stays on the existing aim control.

## Cover and patrol costs

The map still contains the same 295 saved obstacle references and uses a 55 m activation radius. Its broad phase now uses 32 m cells. Long diagonal sight queries clip the row range per column, including a small margin at grid boundaries. A virtual sight query may stop after finding cover. Player queries against streamed-out geometry still find the nearest hit. A 64-cell budget bounds traversal, with a scan of authored solids for exceptional queries.

A patrol could walk in circles and satisfy the short movement check indefinitely. A rival on an order now tracks its best horizontal distance to the same goal. If it fails to gain one metre in ten seconds it prioritizes existing ground exits. A new goal, a break of more than two seconds between observations or renewed progress resets the timer. This change adds no extra movement sweeps. Combat, pickups, supply responses, traversal clearance and speed caps still use the existing checks.

### Editor comparison on the saved island

Unity 6000.3.26f1 in a disposable hydrated project, compared with commit `e8b7c3d4`. A local timing probe sampled 28 offsets per collider using seed 841. It repeated the same 8,260 inputs 40 times for each movement workload and ten times for sight (one 480 m ray per three 70 m rays). Both passes produced the same results for every input. The times are total milliseconds in those loops. They do not estimate Android frame time.

| Query loop | Previous, two passes | Updated, two passes |
| --- | ---: | ---: |
| Movement bounds | 334.6 / 336.6 | 270.6 / 270.0 |
| Building candidates | 288.2 / 290.6 | 216.9 / 217.1 |
| Static sight | 363.1 / 341.7 | 305.7 / 301.1 |

For a repeatable correctness check run `Aaris.MapReview.Editor.AarisIslandPatrolQA.RunBatch` with `AARIS_ISLAND_PATROL_QA_ISOLATED=1`, `AARIS_ISLAND_QA_HOUSES=83`, `AARIS_QA_SOURCE_REVISION` set to the source commit and `AARIS_ISLAND_QA_OUT` pointing to an empty temporary directory. Use an isolated hydrated project. The fixture runs both live and cached geometry. It compares sight with an exhaustive narrow-phase scan and verifies nearest distances for cached obstacles.

| Fixture metric | Previous | Updated |
| --- | ---: | ---: |
| Patrols reaching goal out of 1,980 | 1,658 | 1,806 |
| Arrivals within 45 simulated seconds | 1,620 | 1,774 |
| Scheduled turns across those patrols | 125,292 | 108,242 |
| Authored routes completed out of 844 | 844 | 844 |
| Collision samples, speed violations, replay differences | 0 / 0 / 0 | 0 / 0 / 0 |

All previously successful patrol cases still arrived. Of 174 remaining unresolved cases, 166 hit the turn limit and eight released the blocked order. Two unsafe endpoint pairs were excluded by the existing fixture in both runs. The fixture gives each test order a long expiry so route completion can be measured separately from live order lifetimes. Fewer turns in this test reflect earlier arrivals. The live match still schedules all 100 rivals.

## Reading Android intervals

Run `python3 Tools/Validation/analyze_android_runtime_diagnostics.py /tmp/current.jsonl` on a copy of `AarisDiagnostics/current.jsonl`. Compare successive `intervals.recent` entries before and after the first minute. Each ordinary sample covers around 15 seconds, excluding pauses. Check the interval percentiles alongside thermal status, CPU/GPU timing when available, managed memory and collections.

The `slowFrames` section partitions intervals of **at least** 50 ms into activity only, streaming work only, both and unmarked. It reports the 1-based sample number and labels from the longest such frame. The existing `over50Ms` and `over100Ms` fields keep their strict thresholds. Older or incomplete records have a null `slowFrames` value. Work labels indicate a budget claim and activity tags can include protected follow-up frames. Correlate them with a device trace before assigning a cause.

## Damage verification

The existing catalog uses a 200 HP rival and a maximum of 14 HP per complete round. Both physical and distant rival duels now use the same catalog as player hits against rivals. The table assumes an unarmored, fully healed opponent, no other damage or healing, and every pellet landing in the same region. Player damage retains its own rules.

| Catalog entry | Body rounds | Head rounds |
| --- | ---: | ---: |
| SMG | 23 | 17 |
| AssaultRifle | 20 | 16 |
| BattleRifle | 19 | 16 |
| Sniper | 15 | 15 |
| Shotgun | 16 | 15 |
| DMR | 17 | 15 |
| Pistol | 22 | 17 |

## Reproduce on Snapdragon 680

1. Compare the same route, display refresh rate, brightness and settings on each build. Start at comparable device temperatures. Use the full 100-rival match. Include a busy landing, camera turns, firefights, wall placement and traversal into another district.
2. Hold three fingers for 1.2 seconds to open the overlay. Choose **20 min** and allow the 20-second warmup. Keep playing beyond the first two minutes. Use **Stop capture** and **Copy report** before leaving the match. Repeat in the next match without cooling the phone. Keep an overlay-off run to check observation cost.
3. Compare minute 1 with minutes 2, 3 and later. Look at FPS, intervals at least 50 and 100 ms, mean draw calls, managed bytes, gear submissions saved per frame and end-of-minute thermal status. The last minute can be partial. Missing draw or allocation counters show as n/a. Thermal status -1 means unavailable. Match intervals in the hitch CSV against activity, streaming work and CPU times. Use Android system tracing to distinguish CPU work, GPU waits, missed presentation and thermal throttling.
4. Run the production C# replays in Tools/Validation/run_streaming_admission_csharp.py and run_mobile_diagnostics_csharp.py. In Unity 6000.3.26f1 run AarisCombatHealthConsistencyQA, AarisCombatFeelQA, AarisBotCombatIntegrationQA, AarisMobileHitchCaptureQA, AarisRivalTacticsQA.RunShaderVariants and AarisFullSceneCombatSoak. Use the detailed HUD for the diagnostic label tests and the compact HUD for the shipping scene. Editor results cannot establish sustained handset FPS.

## Public implementation references

- [Android frame pacing](https://developer.android.com/games/sdk/frame-pacing) and [thermal guidance](https://developer.android.com/games/optimize/adpf/thermal) explain presentation intervals and sustained load.
- [Unity draw call optimization](https://docs.unity3d.com/6000.0/Documentation/Manual/optimizing-draw-calls.html) and [UI recommendations](https://unity.com/how-to/unity-ui-optimization-tips) inform the shared gear submissions and isolated reticle canvas.
- [Unity Boids](https://github.com/Unity-Technologies/EntityComponentSystemSamples/blob/master/EntitiesSamples/Assets/Boids/Scripts/BoidSystem.cs) demonstrates spatially grouped neighbor queries. The existing Aaris grid remains in use.
- [Unity FPS Sample](https://github.com/Unity-Technologies/FPSSample/blob/master/Assets/Scripts/Game/Modules/Effect/SpatialEffect/SpatialEffectSystems.cs) illustrates collecting requests for later processing. [Unity pool source](https://github.com/Unity-Technologies/UnityCsReference/blob/master/Runtime/Export/ObjectPool/ObjectPools.cs) illustrates reuse with bounded retention.
