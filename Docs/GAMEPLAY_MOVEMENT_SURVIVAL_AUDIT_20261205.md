# Gameplay movement and survival audit — 5 December 2026

## Scope and environment

This audit used the existing `/workspaces/Unity-Game-Aris` Codespace through its
Cloudflare connection. No worktree or replacement Codespace was created.
Temporary scripts and reports stayed under `/tmp`; test scenes and collision
fixtures were not saved as project assets. The ten pre-existing modified or
untracked asset, settings and allocation-probe files were excluded from the change.

Native verification used Unity 6000.3.26f1 and PhysX in the Linux headless Editor.
The Play coordinators execute actual Play Mode. The game uses custom
CharacterController movement with distance-based virtual rivals.

## Behavior changes

### Bot movement, support and presentation

Movement and AI use separate timestamps. Physical rivals in the 90–155 m band
move on rendered frames while perception and combat retain their scheduled brain
turns. A repeated timestamp cannot spend movement twice, and exceptional resume
or hitch time is capped. Downhill movement uses bounded downward contact velocity
and collision-resolved movement without a second Transform ground snap.

Visible virtual rivals follow a checked support path containing at most 27
samples. Storage is allocated once on first visible motion; ordinary frame
advance does not repeat terrain or cover searches. Keeping intermediate support
samples avoids cutting a straight vertical chord through a ridge or stair
profile. A small amount of checked lookahead maintains normal pace when a
350 ms brain deadline falls between rendered frames. It does not increase the
frame movement budget or advance the brain deadline.

Camera entry carries existing velocity after validating support, without an
extra perception, loot or attack turn. Visible window vaults have an admission
clock and discard earlier hidden or unavailable-receiver movement debt. Native
collision can stop a planned path; subsequent movement uses the actual resulting
pose. A lethal vehicle callback immediately stops the current movement/brain
call, including spatial re-registration and firing.

The saved `EasternPort/Port_Sea_Pier` uses an elevated MeshCollider. Its original
native shape now supplies deck support through the existing short residency-pin
policy. Exact deck height, slope, capsule sweep and destination clearance retain
railings, overhead beams and unsupported edges as blockers. The mesh's bounds
are not used as an invented walkable floor. Expiry releases the pin, and an
authored-disabled collider is never revived.

Moving bots use bounded spatial-index separation; stopped bots respond only to
immediate contact pressure. Blocked-travel recovery remains available during
zone escape and cover seeking. Animation playback follows actual movement, and
a returning Humanoid graph receives its current locomotion weights and pose
before it becomes visible.

See [the bot director](../Assets/AarisWorld/Scripts/AarisOfflineBRDirector.cs),
[pier support](../Assets/AarisWorld/Scripts/AarisNearbyColliders.RivalPier.cs) and
[the native bot regression](../Assets/AarisWorld/Editor/AarisBotSurvivalPlayQA.cs).

### Current-pose combat receivers

Native tests established that the CharacterController's hidden query actor can
lag its current Transform between physics steps. A roughly 70 mm rendered move
produced a roughly 70 mm query displacement. At an actual 10 Hz update rate,
immediate perpendicular center rays missed the moved controller in all 15
prototype samples. Global transform synchronization, a zero-distance controller
move and a later render-phase observation did not resolve the native lag.

Each admitted rival now owns an exact query companion: a nontrigger capsule on a
kinematic Rigidbody, published at the final actor pose. The original controller
retains movement and physical contact authority. The companion excludes physical
contacts, and the original source uses Ignore Raycast only while the companion
is active. Hidden, retired and dead receivers restore the authored layer and
disable or release the companion. Existing admission and retirement budgets
remain in place; the helper has no independent Update or FixedUpdate.

The companion is measured once from the admitted native controller. In this
Editor, a configured radius of 0.31 m and height of 1.8 m produced a native query
radius of approximately 0.248 m and height of 1.44 m, with the same center. The
implementation preserves the measured silhouette instead of hard-coding that
ratio or widening it to the configured dimensions. Final bot tests compare
stationary native surfaces within 3 mm and moving query poses within 6 mm. A
separate 120 mm relative-displacement control proves the moving gate's
sensitivity. Moving samples do not synchronize or recalibrate the query.

Only the exact registered companion inherits the source controller's body/head
classification. Ordinary child colliders retain their existing interpretation.
Explosion overlap admits the current receiver and excludes the active older
source; falloff and exposure use the canonical controller's `ClosestPoint`.
Native tests measured that API separately from the controller's bounds and
configured radius. Pier, tactical-cover and vault-self filters also distinguish
the exact companion from ordinary environmental colliders.

HUD grenade and Gloo clearance paths intentionally query all physics layers.
Six exact-active-source exclusions prevent the older controller from blocking a
valid hand position, throw sweep/release, Gloo forward ray, cover overlap or
reticle ray after the actor moves. The current companion and ordinary walls
remain blockers; layer masks and query buffers are unchanged. Fourteen native
clearance configurations passed, with independent old-source-only,
current-receiver-only and wall controls. A stale rounded-head reticle hit did
not displace the correct floor target 5 m away. These tests explicitly invoke
production clearance methods in actual Play Mode; the separate player suite
supplies input, flight and fuse coverage.

See [the receiver](../Assets/AarisWorld/Scripts/AarisRivalHitReceiver.cs) and
[native receiver/damage tests](../Assets/AarisWorld/Editor/AarisRivalHitReceiverDamageQA.cs).

### Survival priorities

Below 50% HP, a bot can start its four-second medkit channel after 2.5 seconds
without a recent threat, when its position and current situation permit it.
Damage, exposure, movement, vaulting, reload activity or required zone migration
cancels the channel without spending a kit. Healing clears stored horizontal
velocity and suppresses movement. Completion consumes one kit and restores the
existing 45 HP; healing and reloading do not run concurrently.

Current-zone escape takes priority over nearby combat. Next-zone migration uses
ordinary travel speed and a detour margin so it can start before the closing
boundary reaches the bot.

### Player actions and Gloo placement

Healing completion occurs after the frame's weapon input. Accepted swap, fists,
reload, ADS and Gloo actions cancel healing immediately. A quick fire
press/release is detected through the attack sequence even if the held flag has
already returned to false. Blocked movement intent also cancels healing.
Rejected swap, reload and tested grenade requests preserve a valid channel.
Completion clears channel state before notifying health observers, preventing
re-entrant double consumption.

Gloo placement samples all four corners of its actual collider footprint. A
narrow ledge supporting only the wall's width no longer permits its front or
rear to hang over an edge. Existing slope, player clearance, obstruction,
preview-cache and release-time revalidation rules remain in force.

The grenade launch and fuse implementation was retained. Actual Play tests
exercise an accepted HUD throw, blocked-release and cooldown rejection,
Rigidbody flight, Update-owned detonation and damage deduplication.

See [player action tests](../Assets/AarisWorld/Editor/AarisPlayerActionEdgeCaseQA.cs),
[player movement](../Assets/AarisWorld/Scripts/AarisThirdPersonPlayer.cs),
[character animation](../Assets/AarisWorld/Scripts/AarisCharacterVisual.cs) and
[grenade behavior](../Assets/AarisWorld/Scripts/AarisOfflineFragGrenade.cs).

### Vehicles and implemented scope

Exit checks use the actual scaled character capsule, including its center
offset, and sweep the route from the seat to the supported destination.
Regressions cover low walls, overhead beams and door jambs. Ordinary queries
reuse buffers; saturated explicit exit queries use a complete fallback.

Impact damage uses real Rigidbody and CharacterController contact callbacks,
contact-normal closing speed, a 3 m/s threshold, bounded damage and a
0.65-second per-car/per-victim cooldown. A fresh pre-physics velocity sample
retains impact speed when the solver has already stopped the chassis.
Stationary, tangential, receding, self/driver, paused and disabled cases are
rejected. The shared cooldown deduplicates compound contacts and the two
callback routes.

Roadside motorcycles are parked scenery. There is no rideable motorcycle
controller or bot vehicle-occupancy/driver state in this project. VehicleSession
is configured for AarisThirdPersonPlayer, so enter/exit coverage applies to the
player. Impact coverage includes bot and player health receivers.

See [vehicle movement](../Assets/AarisWorld/Scripts/AarisVehicleMotor.cs),
[vehicle occupancy](../Assets/AarisWorld/Scripts/AarisVehicleSession.cs) and
[native vehicle tests](../Assets/AarisWorld/Editor/AarisVehicleEdgeCasesQA.cs).

## Native acceptance results

### Full bot suite: 12 phases passed

The complete `AarisBotSurvivalPlayQA.Run` passed on the integrated receiver and
movement implementation. These movement phases use the actual rival Update and
native CharacterController. Expected distance is the authored 4.2 m/s pace
integrated over the allowed frame-time budget.

| Scenario | Moving / sampled frames | Travel / expected distance | Largest frame step |
|---|---:|---:|---:|
| Visible physical, initially 120 m away | 121 / 121 | 8.46973 / 8.46974 m | 0.07036 m |
| Native 24° uphill | 122 / 122 | 8.53975 / 8.53979 m | 0.07034 m |
| Native 24° downhill | 121 / 121 | 8.47006 / 8.47011 m | 0.07034 m |
| Near physical, initially 80 m away | 121 / 121 | 8.47012 / 8.47021 m | 0.07037 m |
| Visible virtual, initially 250 m away | 121 / 121 | 8.47023 / 8.47032 m | 0.07040 m |
| Far-to-physical 140 m handoff | 121 / 121 | 8.46988 / 8.46994 m | 0.07031 m |
| Visible virtual across a ridge crest | 121 / 121 | 8.47018 / 8.47014 m | 0.07034 m |
| Visible 350 m authored window vault | 28 / 28 | Checked arc and landing passed | Fresh-frame arc budget passed |
| Camera entry carrying existing motion | 73 / 73 | 5.10982 / 5.10990 m | Handoff speed bound passed |
| Physical-to-virtual moving boundary | 71 / 72 | 4.96988 / 5.04001 m | Handoff speed bound passed |
| Visible 250 m motion at an actual 10 Hz | 31 / 31 | 13.02007 / 13.02003 m | 0.42030 m |

The distant steady-motion phases retained seven brain turns during roughly two
seconds of sampling. Movement advanced on every sampled frame in phases 1–7.
The maximum ordinary 60 Hz step was 0.070404 m. The 10 Hz run observed a mean
frame duration of 0.10000025 s and nine brain turns, preserving authored pace.
The physical-to-virtual transition had one stationary frame; it retained about
98.6% of its distance budget rather than accumulating a 350 ms movement jump.

The remaining phase used three initially overlapping native bots and a generated
GabledFarmhouse with its real collision mesh, cover solids, route index and
unmodified 1.28 m door. All three acquired routes through ordinary Update and
crossed the opening at 2.049, 3.932 and 2.599 seconds, near its centerline, with
no outer bypass. Initial separation was 0.400 m; minimum spacing after the
warmup was 0.646 m. Native clearance found no penetration of the house outside
the existing controller skin allowance. The fixture did not inject routes or
reset goals each frame. One bot later used ordinary recovery after entering;
this test establishes doorway passage, not arrival of every bot at an identical
interior destination.

Additional accepted gates include:

- Duplicate same-time movement calls produce no second native step.
- Native support rays remain present. Maximum sole-to-support gaps were
  0.07935 m on the ramps and 0.08002 m on the ridge, within the configured skin
  and sole offsets; sampled feet did not sink beneath the allowed floor band.
- Current-pose query alignment and unchanged native query volume pass for near,
  far, sloped, ridge, low-rate and visible-vault motion.
- Pier activation, rail/beam rejection, unsupported-edge rejection, expiry and
  authored-off preservation pass. A disabled MeshCollider ray returns false;
  that measured engine behavior is why support pins reactivate the original
  authored-enabled shape.
- A real Humanoid graph resumes its locomotion pose without relocating the actor.
- Same-frame ground movement cannot advance a new vault twice. Missing-receiver
  and hidden movement debt is discarded on visible entry; the arc, landing and
  independent brain deadline remain valid.
- Camera entry preserves the next brain, think and attack deadlines. The retained
  query receiver reactivates without moving the actor.
- A real lethal vehicle/controller contact occurs once, stops the ongoing tick,
  removes roster/spatial ownership and disables the query receiver. Quiet
  retirement releases native ownership and restores the authored layer.
- Production healing and current/forecast zone decisions pass deterministic
  clock-input checks during Play Mode. Those checks do not represent an entire
  match elapsed through every zone phase.

### Player actions and movement

The player suite passed 19 native Editor cases and 19 primary Play scenarios.
The Play receipt contains 27 verification checks plus a native boot/drop setup
check; eight scenarios include separate release checks, so these are not 27
different scenarios.

| Gait | Steady speed | Distance during release/braking check |
|---|---:|---:|
| Walk | 4.2 m/s | 0.430 m |
| Unarmed sprint | 6.5 m/s | 1.058 m |
| Armed sprint | 5.7 m/s | 0.807 m |
| Crouch | 2.4 m/s | 0.132 m |
| Prone | 1.1 m/s | 0.023 m |
| ADS | 2.2 m/s | 0.109 m |

All eight release checks, including both jump variants, reached a zero final
horizontal step after braking. The existing 19 m/s² braking profile was
retained: it implies a continuous stopping time of 0.342 s and distance of
1.112 m from 6.5 m/s. These are calculated reference values; the shorter measured
1.058 m distance reflects braking before discrete movement steps. Held and
tapped jump apexes measured 0.900 m and 0.748 m. A low ceiling rejected a
crouched jump. Animation uses actual capsule velocity and resolved travel, but
these measurements do not establish perfect visual foot contact at every stop.

The grenade flight scenario observed 179 frames and a maximum displacement of
27.539 m from launch. Its original fuse detonated at 3.0000 s with 0.0000 s
recorded lateness. A controlled health receiver with two colliders lost
129.490 HP through one damage event with correct thrower attribution; the later
observation interval found no repeated damage and the projectile was removed.
Blocked-release and cooldown-rejected throws preserved healing and inventory.

### Native hit interpretation and blast exposure

Seven separate Play cases passed body-region, head-region, ordinary-child,
three explosion-exposure and deactivation checks. Each explosion case measures
the source controller's native `ClosestPoint` once while stationary, then uses
the same relative blast geometry after movement. Native overlap membership and
an independent source-ray control establish the distinct old and current poses.
Moving comparisons do not add a synchronization or recalibration.

| Blast exposure | Native overlap membership | Native distance | Health loss | Damage events |
|---|---|---:|---:|---:|
| Ordinary current exposure | Old source and current receiver | 1.7520 m | 118.4247 HP | 1 |
| Moved outside blast radius | Old source only | 5.5520 m | 0 HP | 0 |
| Moved inside blast radius | Current receiver only | 4.6520 m | 18.1380 HP | 1 |

Accepted hits retain attacker attribution. Deactivation restores the source
layer and a default-mask native ray again hits the original controller. These
cases explicitly invoke production damage/detonation in Play Mode; the separate
player grenade scenario supplies actual flight and Update-fuse coverage.

### Vehicle contacts and exits

Vehicle verification passed 22 native Editor cases and 16 Play scenarios,
including five registered-receiver contact/restoration scenarios. The approaching
car strikes a real gravity-moved controller through the car's native
`OnCollisionEnter`; a controller-side callback is not also required. Independent
witnesses verify the callback, pre-impact closing speed, solver-stopped chassis
and one health event.

Normal and approaching impacts each caused one 84 HP damage event, leaving 116 HP from 200. Stationary
and grazing contacts caused none, and the approaching-car case recorded no proxy
contacts. Immediate post-move rays identified the registered receiver while its
publication left source position, velocity, collision flags and grounded state
unchanged.

### 100-visible-rival CPU and allocation workload

`AarisBotFrameBenchmark.RunVisibleFar` passed with all 100 bots moving and all
97 remote bodies remaining virtual. Warmup lasted 918 rendered frames and
0.800 game seconds; the loaded sample covered 1,257 frames and 1.301 game
seconds. It includes the new current-pose receivers.

| Measurement | No-bot baseline | 100 visible rivals |
|---|---:|---:|
| Mean main-thread time | 0.200 ms | 1.034 ms |
| 95th-percentile main-thread time | 0.231 ms | 1.371 ms |
| Mean GC allocation | 0.0 B/frame | 11.8 B/frame |
| Maximum GC allocation | 0 B/frame | 7,167 B/frame |

This is an isolated Linux Editor CPU/native-query workload. It excludes rendered
meshes, Humanoids, map load, loot VFX and Android GPU work. The measured allocation
is nonzero; these figures are not a handset FPS or zero-GC claim.

### Saved-map and final compilation checks

Both final authored-map configurations passed with 100 spawned bots. The short
configuration targets 1.30 seconds but its minimum sampling requirement produced
4.702 seconds of actual loaded time. The sustained configuration targets
25 seconds and recorded 25.017 seconds across 1,420 loaded frames.

| Authored-map configuration | Bots moved more than 1 m | Maximum net travel rate | Player damage events |
|---|---:|---:|---:|
| Short, including explicit rig lifecycle checks | 96 / 100 | 5.71 m/s | 3 |
| Sustained, 25.017 loaded seconds | 88 / 100 | 5.73 m/s | 78 |

Both runs passed seven actual weapon shots with reloads, four scope tiers,
stance shots, opaque and streamed-cover blocking, health, armor and loot checks.
The short run explicitly reduced the resident rig count from nine to three,
retired a distant native receiver and restored a real receiver and Humanoid on
return. The sustained run intentionally omits that explicit rebuild sequence.

| Main-thread / allocation measurement | Short baseline | Short loaded | Sustained baseline | Sustained loaded |
|---|---:|---:|---:|---:|
| Mean main-thread time | 16.860 ms | 16.853 ms | 16.837 ms | 16.665 ms |
| 95th-percentile main-thread time | 16.710 ms | 16.720 ms | 16.715 ms | 16.708 ms |
| Mean GC allocation | 785.6 B/frame | 2,743.0 B/frame | 765.3 B/frame | 918.1 B/frame |
| Maximum GC allocation | 62,302 B/frame | 102,650 B/frame | 60,532 B/frame | 24,687 B/frame |

The sustained run's frame delta measured 16.667 ms mean and 16.723 ms at the
95th percentile. These saved-map main-thread samples include Editor and frame
pacing overhead; they do not isolate bot CPU cost or establish handset FPS.
The short workload also includes deliberate rig/receiver lifecycle operations.
Allocation is nonzero in both configurations.

The seven receiver/damage cases passed again after the 14 clearance cases, with
the same recorded damage/distance values. The final native batch exited
successfully with no reported C# errors or exceptions.

The final local Python source-validation batch passed all 90 scripts.
Android-conditional compilation passed all 81 runtime C# sources
against the installed Unity references. No APK or IL2CPP build was performed.

The existing PR workflows also execute nine Mono-based C# harnesses and six
map-review validators. See the associated PR for their exact run outcomes and
CI receipts.

## Repeating the native checks

Use the installed Editor with `-batchmode -nographics -projectPath
/workspaces/Unity-Game-Aris -executeMethod`, followed by the entry point, and
write the log under `/tmp`. Omit `-quit` for Play coordinators; they exit the
Editor after completing their checks.

| Entry point under `Aaris.MapReview.Editor` | Coverage |
|---|---|
| `AarisBotSurvivalPlayQA.Run` | Complete 12-phase movement/support/receiver/crowd/vault/handoff suite and survival decision checks |
| `AarisBotSurvivalPlayQA.RunCrowdAndHandoffs` | Focused phases 8–12; useful for investigation, separate from full-suite acceptance |
| `AarisPlayerActionEdgeCaseQA.Run` / `.RunPlay` | Player action, gait, placement and grenade checks |
| `AarisVehicleEdgeCasesQA.Run` / `.RunPlay` | Exit geometry, damage authority and actual native contacts |
| `AarisRivalHitReceiverDamageQA.Run` | Current-query/body/head/blast/deactivation checks in Play Mode |
| `AarisRivalHitReceiverDamageQA.RunActionClearance` | Fourteen native grenade/Gloo clearance configurations with exact source/query/wall controls |
| `AarisCoreGameplayVerification.Run` | Saved-scene drop/audio, Humanoid, pickups, stance, punch, Gloo and camera checks |
| `AarisBotFrameBenchmark.RunVisibleFar` | Isolated 100-visible-rival CPU/native-receiver workload |
| `AarisFullSceneCombatSoak.Run` | Authored map, 100 bots, actual weapon shots/scopes/reloads, health, cover and loot |

Set `AARIS_FULLSCENE_SOAK_SECONDS=25` for the sustained combat run. The short
configuration separately exercises explicit rig retirement and rebuild.

## Evidence limits

These results are headless Editor correctness and CPU/GC evidence. No Snapdragon
680 / Adreno 610 device was connected. GPU, touch-driver, thermal and sustained
handset FPS behavior were not measured, and no APK build was started.
Android-conditional C# compilation checks source branches against installed
Unity references; it does not substitute for an Android/IL2CPP build.

The tests cover selected native collision fixtures and the authored map. They do
not certify every location, every visual foot placement or a complete
human-played match. Source review and the exercised scenarios found no additional
proven match-end audio lifecycle defect requiring a runtime change.
