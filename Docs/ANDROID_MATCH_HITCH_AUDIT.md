# Android match hitch audit

Scope covers the Snapdragon 680 and Adreno 610 profile with 4–6 GB RAM. The comparison starts at `02864a5a`. A 30 FPS target gives one frame about 33.3 ms. Frame intervals, including runs of long frames, matter even when the average is close to target. No handset trace was available for this change.

## Work that could land in the same frame

- `AarisMobileStreamingFrameGate`, `AarisFallingLeaves` and `AarisTacticalAirdrop` now time additional synchronous work, excluding time spent suspended. When measured work in a claimed frame consumes at least a quarter of its budget, the gate leaves the next frame for integration before the next optional import. Urgent scene work retains its exception. The leaf reader can take smaller slices under pressure while keeping the same records.
- `AarisNearbyColliders` can resume after other systems have used the frame. Reserving time after the fact could still add 12 collider changes to a busy frame. The release queue can wait twice and then process up to four entries under sustained pressure. It checks the player, vehicle and building pins again after yielding. Nearby activation stays immediate.
- `AarisWeaponInventory`, `AarisWeaponPickup` and `AarisOfflineGlooWall` reuse scratch storage for component and shared-material queries. The resource cache uses a structured key. This removes specific allocations during equipment, pickup and cover work. A device profiler is still needed to attribute a GC pause.

## Rival perception and movement

`AarisOfflineBRDirector` tests nearer eligible threats first within the same bounded scan. Ties retain scan order. It can reuse a clear, target-independent muzzle segment within a single synchronous search. Each long sight ray and the final shot check stay independent. A victim contact or a saturated query cannot establish reusable clearance.

`AarisOfflineBRDirector.Encounters` uses actual sightings to update memory. A cached positive sight result previously let hidden movement refresh the remembered position between probes. After losing sight, a rival reaching the contact area now checks the likely exit from recent lateral motion and then the other side. Individual sidestep timings and a wall-triggered reversal keep rivals from marching sideways in sync. The shot rules and the two active player-attacker slots remain intact.

## Visual stability

- `AarisSpeedTree8MobilePasses.hlsl` transforms the world camera direction into tree space and normalizes the view basis before fading billboard faces. A forward transform could reverse the chosen direction on rotated trees. A curved response to indirect occlusion retains more light on dark leaves and bark, with less lift at the root. The sky, direct lighting, pass count and texture lookups stay intact.
- `AarisVehicleSession` and `AarisOfflineDrop` sweep through the required camera clearance. Previously the wall could fall just beyond the corrected camera endpoint on the next frame and the spring repeatedly advanced into the gap. The fix covers driving and descent, including a stationary camera near a wall.

## Reproducible checks

Run from the repository root with Python 3 and Mono available.

```sh
python3 Tools/Validation/run_streaming_admission_csharp.py
python3 Tools/Validation/run_colliders_release_admission_csharp.py
python3 Tools/Validation/test_mobile_foliage_illusion_contract.py
python3 Tools/Validation/test_vehicle_camera_pacing.py
```

- Across 4,096 controlled 100-rival rosters, attacker selection matched the reference with 60,087 sight checks versus 69,441. A separate empty-muzzle case used one short check for six alternatives and retained all six long rays. These counts measure specific calls in fixtures.
- The collider fixture exercises continued progress under pressure, travel back to a queued collider and ordinary release. Camera tests cover fixed walls at several frame rates.
- Additional offline checks compiled the tree stages with DXC against URP 17.3.0 headers in 96 SPIR-V and 96 DXIL cases. The number of sampled texture instructions stayed equal in all 96 SPIR-V comparisons. Unity import, final GPU timing and visual approval remain open.

## Handset comparison

Use the [match capture procedure](ANDROID_MATCH_PACING.md) on the same device, refresh rate, quality settings and starting temperature. Hold three fingers for 1.2 seconds, select **20 min**, and allow 20 seconds for warmup. Repeat the route on a warm phone and with capture disabled.

1. Land near a busy district. Pick up gear, place cover, reload, use a vehicle and cross a district boundary while turning. Compare p95 and p99 intervals, counts at 50 and 100 ms, runs at 250 ms, thermal status, allocations and CPU/GPU times where available.
2. Look around tree lines from several headings and distances. Inspect the transition between mesh and billboard, shaded trunk detail, root contact and the existing sky. Drive next to a wall and descend beside a roof. Watch for pumping and clipping.
3. Break sight behind cover, change direction while hidden and watch the search. Check that enemies cannot fire through the wall or track the new position without a fresh observation.
4. Match the report to the CSV. `peak_work` and `peak_work_ms` identify the longest individually timed streaming section in the preceding interval. Blank fields mean no duration was recorded. Nested scopes can overlap. The CSV retains intervals over 20 ms, so ordinary 30 FPS frames also appear. Use the full report for percentiles and a system trace to distinguish CPU, GPU, thermal and presentation delays.

## Public engineering references

- [LIGHTSPEED's PUBG Mobile session](https://www.gdcvault.com/play/1028709/LIGHTSPEED-STUDIOS-Developer-Summit-PUBG) describes mobile performance work at scale.
- [DetourCrowd](https://github.com/recastnavigation/recastnavigation/blob/main/DetourCrowd/Source/DetourCrowd.cpp) demonstrates bounded queues for expensive agent work. [Valve's Source SDK bot](https://github.com/ValveSoftware/source-sdk-2013/blob/master/src/game/server/hl2mp/bot/hl2mp_bot.cpp) illustrates decisions based on known threats.
- [Unity's transform helpers](https://github.com/Unity-Technologies/Graphics/blob/master/Packages/com.unity.render-pipelines.core/ShaderLibrary/SpaceTransforms.hlsl) define the world-to-object direction conversion. [Unity programming guidance](https://docs.unity.com/en-us/engine/6000.5/manual/scripting/optimization/programming-best-practices) covers collection reuse.
