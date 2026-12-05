# Combat juice implementation and validation — 5 December 2026

Unity **6000.3.26f1**, URP **17.3.0**. Canonical scene: `Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity`. This note records completed source checks, native Linux Editor fixtures and real-scene reruns, with their measurement limits.

## Behavior and bounded resources

Seven weapon profiles cover SMG, assault rifle, battle rifle, sniper, DMR, shotgun and pistol. An eight-step deterministic yaw pattern, damped camera recovery and weapon-model kick use accepted shots; damage, ammunition and firing cadence retain their existing authority. Grounded stationary crouch/prone recoil multipliers are 0.82/0.62, with movement reducing that stability benefit. Crosshair spacing follows stance, movement, airborne state and firing bloom.

Iron sights and 2x/4x/6x ADS use the existing game camera. Magnification follows the tangent-based FOV ratio, with smooth transitions and matching look sensitivity. Magnified ADS hides the local player/weapon layer and uses a thin reticle/rim; sniper breathing is a small bounded presentation offset. The UI has normal rendering cost; gameplay scopes add no second camera or RenderTexture.

| Resource | Fixed budget or admission rule |
| --- | --- |
| Camera recoil | Transient offsets capped at 10° pitch and ±4° yaw; base player aim remains independent. |
| Equipped gun presentation | Three reusable tracer lines, ten casing visuals and one muzzle-flash visual per configured gun; sixteen delayed casing-ejection deadlines. Objects are prepared during equip, before firing. |
| Gun and casing hit scratch | Player gun ray-hit arrays and the shared casing-ground array start at 256 entries. A native first-query fixture verifies the casing array is retained through 24 physical contacts and selects the nearest support. Saturation fallbacks remain as described below. |
| Shared rival presentation | 32 muzzle/tracer slots and 12 independent casing slots; at most two nearby shadowless burst lights when the active URP configuration supports them. |
| Rival tracer admission | Shooter within 120 m or shot segment passing within 35 m of the observer, followed by frustum rejection. Cosmetic lines follow the complete physical path; they do not apply damage. |
| Shared impacts | Four protected local slots plus eight world slots, each prewarmed for five particles. An impact emits 3–5 particles; world requests beyond 75 m or without a free world slot are dropped. |
| Surface lookup | Fixed 8,192-entry cache, at most twelve probes; concrete, dirt, grass, metal, flesh, wood and water. Loading-time labels and typed fallback avoid per-shot name/material strings. |
| Combat audio | Sixteen precreated sources: one hit/headshot, two local gun tails, three local equipment, eight world effects and two nearby rival footsteps. Five separately owned ambience/drop/vehicle loops are outside this combat pool. |
| Audio admission | Gunshots beyond 120 m are dropped; nearby threats within 35 m receive priority. Ten world sources have precreated low-pass filters. Pitch variation uses an independent 0.96–1.04 stream. Voices use explicit replacement/drop policy, not layered `PlayOneShot`. |
| Rival footsteps | At most two ground admissions per frame, sampled from existing contact updates; no per-bot source or new per-bot update loop. Five short original mono feedback cues are synthesized at startup. |

Local hit/headshot, equipment and footsteps retain reserved channels and mix headroom. Explosion protection, forest ambience, vehicle/drop loops and gait-dependent footfalls remain in place. Magazine/reserve labels use cached number strings and separate prebuilt UI text elements rather than formatting a combined string on every shot. Implementation: [feel](../Assets/AarisWorld/Scripts/AarisCombatFeel.cs), [impacts](../Assets/AarisWorld/Scripts/AarisCombatImpactPool.cs), [audio](../Assets/AarisWorld/Scripts/AarisAudioDirector.cs).

### Indoor footsteps

An authored house can share one MeshCollider across its outdoor ramp, floor, stairs and roof. Player and admitted rival footfalls therefore classify the actual contact position, using the existing prepared `AarisArchitecturalCover` solids. Covered points use the indoor cue while impact VFX remains Concrete; preparation and allocation do not occur in the footstep callback. Until a newly loaded house's existing index prepares those solids, its material cue remains the fallback.

The legacy modular fallback accepts a broad, flat, world-scaled BoxCollider beneath the existing owned-mesh component and checks a same-owner box ceiling with one upward query capped at 12 m. This covers the tallest current 10.244 m house plan. Unrecognized imported hierarchies retain their material cue. Prepared authored houses need no additional native physics query; the legacy branch adds at most one per admitted footfall.

In the production farmhouse fixture, prepared and native overhead queries agreed: no overhead hit at the uncovered back entry, a 2.690 m hit inside the room, and a 2.536927 m hit beneath the sheltered front porch. The cue follows these contact positions while the impact surface remains Concrete.

## Recorded native evidence

Counts below are completed fixture checks, not Android performance certifications. Allocation loops are warmed and measured with `GC.GetAllocatedBytesForCurrentThread`; setup/reflection work is outside the measured loops.

| Native fixture | Recorded result |
| --- | --- |
| `AarisCombatFeelQA` | **145 checks passed**. |
| `AarisCombatAudioQA`, final indoor rerun | **61 checks passed; zero errors/warnings. 256 accepted pooled dispatches and 384 point-aware footstep classifications each allocated 0 managed bytes** in separate measured loops. |
| `AarisCombatVfxQA`, final rerun | **40 checks passed**; **10,000 cached surface lookups, 1,000 warmed local impacts and 1,000 warmed alternating rival shots each allocated 0 managed bytes**. The **first actual casing-ground query through 24 colliders also allocated 0 bytes**, retained the same prewarmed 256-entry array and returned the nearest physical support. |
| `AarisCombatShaderQA` | **16 combined vertex/fragment programs passed: eight GLES3 and eight Vulkan; zero native warnings/errors.** These compile the retained URP particle forward pass across fog/instancing cases. |
| `AarisProGunplayQA` | **106 checks passed**. |
| `AarisSensoryCombatQA` | **30 checks passed**. |
| `AarisBotCombatIntegrationQA` | **115 checks passed** in its native fixture. |
| Extended `AarisFullSceneCombatSoak` | **100/100 real rivals**, 15-second loaded-combat target, **812 measured loaded frames** on the canonical terrain scene. |
| Default-duration `AarisFullSceneCombatSoak`, final rerun | **25 checks passed, zero runtime exceptions; 100/100 spawned**, 98 active at the spawn report and 97 alive after combat. **4.722 loaded seconds / 200 measured frames**. Rig retirement reduced six rigs to two; the disabled hit receiver retired, and the original receiver and rig were restored on return. |

Both real-scene runs passed **7/7 weapon damage/reload paths** and **5/5 aim tiers**. Final source-side validation also passed **102 combat checks** plus the applicable existing suites, including the **10,000-transaction regression**.

| Real-scene run | Baseline mean / maximum, B per frame | Loaded mean / maximum, B per frame |
| --- | ---: | ---: |
| Extended, 812 loaded frames | 577.9 / 41,196 | 1,250.4 / 29,454 |
| Default-duration rerun, 200 loaded frames | 577.6 / 41,196 | 2,913.4 / 79,538 |

The short rerun reached the larger loaded maximum, **79,538 B/frame**. These whole-frame counters include Editor and unrelated scene activity; they neither attribute all allocations to combat nor establish a scene-wide zero-GC result. These measured maxima are not guaranteed ceilings, and the 100 logical rivals do not imply 100 simultaneously rendered close-up rigs.

## Reproduce

Use a licensed Editor and hydrated assets. Preserve the original checkout and unrelated changes; use an ordinary dedicated project copy under `/tmp` for native QA, without a Git worktree. Run one Editor process per project. The fixtures do not save the authored scene. Keep temporary outputs under `/tmp`.

From the repository root, the relevant source checks include:

```bash
PYTHONDONTWRITEBYTECODE=1 python3 Tools/Validation/check_mobile_hotpaths.py
PYTHONDONTWRITEBYTECODE=1 python3 Tools/Validation/test_combat_juice_vfx.py
PYTHONDONTWRITEBYTECODE=1 python3 Tools/Validation/test_pro_gunplay_death_crate.py
PYTHONDONTWRITEBYTECODE=1 python3 Tools/Validation/test_audio_footstep_gait.py
```

Point these two variables at the installed Editor and prepared temporary project, then run a fresh batch process without `-quit` or `-nographics`:

```bash
AARIS_QA_EDITOR=/path/to/6000.3.26f1/Editor/Unity
AARIS_QA_PROJECT=/tmp/aaris-combat-native-review
env TMPDIR=/tmp xvfb-run -a -s '-screen 0 1280x720x24' \
  "$AARIS_QA_EDITOR" -batchmode -projectPath "$AARIS_QA_PROJECT" \
  -executeMethod Aaris.MapReview.Editor.AarisCombatAudioQA.Run \
  -logFile /tmp/aaris-combat-audio-editor.log
```

For separate runs, replace the entry point suffix with `AarisCombatFeelQA.Run`, `AarisCombatVfxQA.Run`, `AarisCombatShaderQA.Run`, `AarisProGunplayQA.Run`, `AarisSensoryCombatQA.Run`, `AarisBotCombatIntegrationQA.Run` or `AarisFullSceneCombatSoak.Run`, retaining the `Aaris.MapReview.Editor.` prefix. Each owns its exit and writes a report under `/tmp/aaris-*-qa` or `/tmp/aaris-full-scene-combat-soak`. The shader fixture also requires the Editor's Android build-support module; it compiles shaders without building a player. Prefix the scene command with `AARIS_FULLSCENE_SOAK_SECONDS=15` to reproduce the extended target; omit it for the default short run. Require the final report and exit status, rather than a process-start message.

## Evidence limits

- The zero-allocation measurements cover the specified loops and first casing-ground query. [Physics hit-buffer fallbacks](../Assets/AarisWorld/Scripts/AarisPhysicsHitBuffer.cs) preserve correctness when saturated: other retained query buffers can grow, and an exactly full capped query can use an allocating `RaycastAll`/equivalent fallback. Pathological overflow is not claimed allocation-free.
- GLES3/Vulkan compiler success covers the tested particle programs. Android player stripping, GPU pipeline creation, device pixels and GPU timing were not measured by that compiler test.
- No Android/APK build, Snapdragon 680/Adreno 610 device run, thermal measurement, handset FPS/latency guarantee or audio waveform/clipping capture is claimed. Headless Editor pacing and functional audio routing cannot establish those results.
- Native main-camera screenshot capture was attempted under Linux llvmpipe but returned uniform background images: **zero frames were accepted**. Both the supported URP render-request path and a controlled HDR/MSAA-off capture failed. The latest attempt retained two depth-only render warnings and the existing terrain-policy warning. The cause is unresolved; this is neither a confirmed engine defect nor proof of an Android rendering regression. Functional and shader results do not establish visual acceptance.
- Raw private logs, infrastructure identifiers and screenshots are excluded from this public note. Failed captures remain separate from successful functional evidence.
