# Mobile presentation and loot retirement audit

Date: 2026-11-30

Baseline: `1c312a156f3691d201fd36868bdd4c286dcf043a` on canonical `main`.
Target: Snapdragon 680 / Adreno 610, 4–6 GB RAM.

## Acceptance status

Implementation and independent source review are complete. Local syntax,
gameplay-contract and streaming checks pass. The native Unity acceptance gate
is **pending**: the existing Codespace terminal stopped responding during the
baseline import. GitHub independently reports that Codespace as Available,
which is not proof that commands or Unity tests completed.

Do not interpret the checks below as a measured Android FPS improvement,
zero shader errors, a completed Unity compile, or a guarantee of zero stutter.
There is no connected handset/ADB or new on-device performance capture.

## Existing systems retained

The project already contains distance hysteresis, movement-predicted chunk
streaming, a shared native-work frame gate, dormant bot simulation, bounded
rig and loot pools, low-detail distant rivals, and thermal-responsive loading.
Adding a second scheduler or replacing these systems without measurements
would create overlapping policy and additional failure modes.

The audit found two concrete burst sources in those existing paths.

## 1. Passive rival rigs survive camera-only visibility changes

Previously, a resident detailed rival at 55–155 metres could call
`visualRoot.SetActive(false)` when the camera turned away, then reactivate
the complete imported hierarchy when the camera returned. The retained
object was already in memory; this was component lifecycle churn, not asset
unloading.

The runtime now separates three decisions:

| Decision | Behaviour |
| --- | --- |
| Detailed hierarchy residency | Keep an eligible passive rig active within its existing distance band. |
| Rendering and animation | Suppress cached renderers, stop the animation graph and disable its Animator while hidden. |
| Gameplay body eligibility | Preserve the original near/far combat, hit receiver and central-dormancy rules independently of hierarchy activation. |

The eligibility scan runs when the rig is built/reused, not on camera turns.
Unknown scripts, active physics, effects and additional native behaviours
retain the previous conservative deactivation lifecycle. Imported disabled
colliders awaiting destruction are allowed. Authored renderer flags are
restored, rather than blindly making every child visible.

Nearby rear attackers remain eligible for combat. A hidden midrange rig
cannot acquire a visible attack slot just because its hierarchy remains
active. Distant scoped targets retain the existing low-detail model and hit
receiver. The original distance/dwell retirement and bounded reuse pool stay
in force; no larger residency radius or extra rig pool was introduced.

## 2. Constrained-phone loot cleanup is spread across frames

The old distance refresh could retire six full imported gun hierarchies in
one 330 ms poll. The constrained Android policy now queues that bounded
allowance and retires at most one distant live loot model per frame.

- Recheck the current 69 m release distance before each actual release.
- Preserve dropped-gun state, magazine, reserve ammunition, reload timers,
  candidate consumption and match identity.
- Clear a dropped record's `visible` reference only when its model is released.
- Give a completed player/bot pickup priority over optional cleanup that frame.
- Finish a partially spent allowance instead of replenishing it at every poll.
- After a batch ends at frame `n`, permit settling at `n+1` and an optional
  build opportunity at `n+2`; another batch can retire from `n+3`.
- Keep three stream retries after freeing capacity, including when all live
  model slots were occupied.
- Pause/airborne/inventory guards continue to suspend this optional work.

The extra gap matters at 18–20 FPS, where refresh and cleanup clocks could
otherwise coincide repeatedly. It is an opportunity for the existing global
admission gate, not a promise that every queued model must build that frame.
Other essential transactions and idle-pool maintenance retain their own
existing policies; this is not a global one-Destroy-per-frame claim.
Because loot updates before ordinary bot updates, a bot pickup later in the
frame cannot cancel cleanup already completed earlier in that frame. The
pickup guard protects transactions that have already committed.

The same original art, 40-model live limit, 50 m activation distance, 69 m
release distance and exact-type Android reuse pool remain in use. Ordinary
non-constrained devices retain the existing six-per-refresh policy.

## Validation

### Completed locally

- Full project C# syntax parsing, including the changed Editor QA and runtime.
- Existing gameplay checks including 10,000 randomized weapon transactions,
  authored loot/grid identity, visible-target eligibility, rear combat,
  dormant proximity, distant visible simulation and original distance bands.
- Existing source/algorithm checks for loot frame pressure, reuse limits,
  low-memory behaviour, mobile hot paths, thermal streaming and frame pacing.
- Independent Performance Critic review. That review caught the low-FPS
  cleanup/refill coincidence; the batch gap fixes that specific risk.

Five unrelated source-text checks also fail on the unmodified baseline:
`test_combat_rival_retaliation.py`,
`test_offline_rival_benchmark_terrain_cache.py`,
`test_offline_rival_dormant_native_pose.py`, `test_rival_facing.py`, and
`test_combat_virtual_terrain_occlusion.py`. These expect older implementation
strings. They were not deleted or presented as passing native tests.

GitHub CI additionally exposed an existing animation-import metadata mismatch:
`test_offline_drop_assets.py::test_cc0_motion_provenance_and_guid_pairs`
expects translation DOF enabled, while the baseline `walk.fbx.meta` saves
`hasTranslationDoF: 0`. The asset and that test are unchanged by this patch.
Resolve the intended importer/asset state in Unity rather than silently
changing animation fidelity or weakening the check. Native-dependent jobs
that skip this branch do not count as passes.

### Native acceptance prepared, not yet executed

The existing `AarisRivalTacticsQA` provides two new entry points:

```text
Aaris.MapReview.Editor.AarisRivalTacticsQA.RunPresentationResidency
Aaris.MapReview.Editor.AarisRivalTacticsQA.RunLootRetirement
```

Set `AARIS_GAMEPLAY_QA_OUT` to a private results directory. Reports are
`rival-presentation-residency.txt` and `loot-retirement.txt`.

The presentation fixture exercises the actual production helper, camera
wake and central dormancy, measures 200 warmed presentation transitions,
checks native identity, and verifies the real bundled soldier's eligibility.
It checks near rear threats, 300 m distant targets and the original 191 m
retirement/reuse path. The first baseline assertion is intentionally the
old camera-driven hierarchy deactivation regression.

The loot fixture checks seven far guns plus one near gun, return inside
69 m, the real `Time.frameCount` guard, pickup precedence, the six-item
allowance, the next-batch deadline, paused/airborne/resume behaviour and
unmodified ammunition/reload state. Edit Mode explicitly releases frame
latches between later state assertions; that is not real elapsed frame-time
or Android-native pool measurement.

Before acceptance, run these in the actual imported Unity 6000.3.26f1
project, the existing rival/rig-pool and combat QA, and
`Aaris.MapReview.Editor.AarisRivalTacticsQA.RunShaderVariants`. Inspect
compiler/shader errors and genuine rendered output. The baseline and patched
fixtures must demonstrate the intended fail/pass difference.
The full-scene scope calibration now restores its deliberately teleported
victim through the same production presentation helper before asserting a
visible body. A direct hierarchy activation alone cannot restore a retained
hidden rig's logical visibility.

## Rendering and device limits

This patch removes unnecessary native activation/teardown bursts. It does
not claim a measured draw-call reduction or change materials, shaders,
terrain, building detail or graphics API. Existing off-camera suppression
still avoids those model submissions. A broad far-mesh instancing rewrite
was not justified by the available evidence: batching can change culling
granularity, and SRP batching alone is not draw-call merging.

Do not globally enable Frame Timing Stats on the current GLES build merely
to populate a chart; Unity documents measurement overhead on GLES. Do not
disable water depth/opaque inputs without validating its actual material.

Relevant primary documentation:

- [Renderer.forceRenderingOff](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Renderer-forceRenderingOff.html)
- [GPU instancing](https://docs.unity3d.com/2023.2/Documentation/Manual/GPUInstancing.html)
- [Frame Timing Manager](https://docs.unity.com/en-us/engine/6000.3/manual/analysis/graphics-performance-profiling/profile-rendering/frame-timing-manager/manager)

Final device acceptance requires the target handset: fast 180-degree turns,
running across dense settlement boundaries, entering a house, ADS/scope,
first-shot/smoke use, driving, and a sustained 15–20 minute match. Compare
p95/p99 frame time, long frames, GC allocation, peak memory and visible loot/
combat correctness. No private PUBG/Free Fire implementation is assumed.
