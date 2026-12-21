# Android match pacing and combat checks

## What changed

### Repeated stalls while moving

At a target of 30 FPS, two 33 ms frames followed by a 100 ms frame average 18 FPS. A majority-of-frames test can miss that pattern. The ground budget also tracks four consecutive one-second windows with at least two double-length frames per window, fewer than half the frames double-length, a mean of at least 40 ms in each window and a combined mean of at least 48 ms. Slower display divisors raise these thresholds. Intervals of 250 ms or more count as one paced frame in this test. Pausing or changing the display clears its history.

A qualifying sequence limits distant work. Another four windows with the profile active on the ground can reduce native detail range. Render scale reductions need timing evidence and respect the CPU veto. Existing recovery and scope overrides still apply. If two consecutive speculative starts in 24 frames each precede a separate stall, the next speculative start waits until six frames after the last. Due work and required scenes bypass this extra spacing. A clean retry clears the streak.

Run `Tools/Validation/run_mobile_diagnostics_csharp.py` for phased 17–24 FPS traces on 60, 90 and 120 Hz panels and `Tools/Validation/run_streaming_admission_csharp.py` for optional work at 30, 45 and 60 FPS. Compare frame intervals, late frames and missed loads on a phone over the same route before drawing conclusions about device performance.

### Boarding, swipe response and house loot

On Android the island camera is masked during asynchronous aircraft setup. The original mask and clear settings return after EJECT and the flight camera are ready. Native model creation and the first visible flight frame land on separate frames. The plane camera uses the requested orbit directly. After ejection, the camera carries the previous offset around the subject before applying position smoothing and collision checks.

Use the batch Editor with the `AARIS_ASYNC_FLIGHT_QA` scripting define in an isolated project to exercise this path in `AarisForestDropProbe.Run`. The probe checks the mask while waiting, then the restored camera and two consecutive half-turns. Repeat with `AARIS_FOREST_HZ` set to 30 and 60. These are fixed simulation steps. A handset trace is still needed for frame delivery, memory pressure and GPU time.

### Firing beside a tree

Run `AarisForestDropProbe.Run` again at both rates with `AARIS_FOREST_FIRE=1`. After landing, the probe holds Fire and feeds pixel deltas through the player's drag handler for eight seconds beside a terrain tree. The test gives the stationary player extra health so rival fire cannot end the match early. It checks that a shot occurred, the requested yaw was reached, Fire stayed held through the turns and release cleared it.

Look for `QA_FOREST_FIRE` with `shot=true released=true` and `QA_ROUTE` with positive contacts and zero jumps. The camera step limit is 21 metres per second divided by the simulation rate plus a 1 cm tolerance. Leave the flag unset to run the original sweep. Neither route simulates physical finger contact.

Repeat with `AARIS_FOREST_FIRE=iron` for the shotgun's iron sights. The probe raises the sights during the settling interval and adjusts the injected drag for the current lens so the requested turn stays at 120 degrees per second. It verifies aim remains active through the sweep. Iron sights use a shorter shoulder arm and retain the same tree clearance as hip fire. Magnified optics use a separate forward pose.

### Combat and supplies

The director keeps combat decisions near the player available while limiting distant catch-up during protected input. The flight planner carries unfinished work forward. Rivals holding a loaded shotgun will contest close cover, and some change position during a burst pause. Sight, reload, cover and settling rules still apply.

Every saved residence has at least two different weapon choices. Room canisters replenish the one starting wall up to 15. Accessible flat roofs with stairs add a separate gun beside the roof supply. With `AARIS_EXTENDED_ROOMS=1`, `AarisTacticalSystemsAcceptanceQA.RunRoomLoot` checks 256 placement rolls. The single-match inventory check separately verifies the weapon mix, roofs and extra supplies. On constrained phones, a pile releases one automatic supply per frame, with the next pickup check due immediately.

### Sudden camera movement beside a tree

At about (−514, 15.3, −137) on the saved island, one 7 cm walking step made the shoulder camera jump forward 3.35 m. The Editor interval was 16.8 ms. A tree clipped the camera path near the player while most of the arm was still clear. This can feel like a hitch even with regular frame intervals.

During normal movement, a sideways terrain hit that would shorten the arm by over half a metre can trigger one more sphere sweep towards the centreline. Only a fully clear second path with the same 18 cm radius and 8 cm padding can keep the longer view. The spring holds a more central view briefly before returning to the shoulder. A blocked second path keeps the first safe stop. Ordinary clear views, instant handoffs, aiming and firing do not request that second sweep.

In two fixed-step Unity Play Mode runs with 100 spawned rivals, all 4,800 sampled player positions matched. On frame 2,963 the camera travelled 0.21 m after the change, down from 3.35 m. Both runs ended against the same terrain obstacle. The native `AarisCoreGameplayVerification.Run` fixture checks this location, a blocked alternate and the existing wall clearance during sharp turns. These are spatial measurements, independent of handset presentation time.

Shorter walks through the same eight-metre section revealed another graze while the camera returned to the shoulder. At 90 simulation steps per second a one-metre threshold left a 91 cm jump. Reducing the threshold to half a metre brought that peak down to 14 cm. The table shows the largest single camera step in each replay. The rates refer to fixed simulation timing in the Editor.

| Steps per second | Original | With clearance check |
| ---: | ---: | ---: |
| 30 | 3.40 m | 0.42 m |
| 45 | 3.38 m | 0.28 m |
| 60 | 3.36 m | 0.21 m |
| 90 | 3.34 m | 0.14 m |
| 120 | 3.33 m | 0.11 m |

### Stopping beside the trunk

Releasing the stick during the 0.8 second hold exposed a separate snap. The spring returned to the obstructed shoulder after the player stopped, when a walking correction was no longer possible. On expiry the camera now checks the full shoulder path once. A terrain obstruction that would shorten it by more than 50 cm renews the hold. A clear path releases the spring. The final camera sweep still runs through the same padding, and aim, fire and instant handoffs cancel the hold.

In a disposable copy of the four-tile scene, start at (−513.9305, 15.49, −141.99) with yaw −0.5° and pitch 12°. After 100 rivals spawn, reset the player, idle for one second, walk forward at full stick and release as Z passes −137.35, −136.96 or −136.57. Run each five-second trial at 30, 45, 60, 90 and 120 fixed simulation steps per second. Count stationary samples from half a second after stick release when player travel is under 1 mm per step.

The two Editor runs had matching reported stop positions and 2,196 stationary samples each. With the previous camera, the maximum stationary step was 3.1622 m. After the change it was 0.0001 m at the recorded precision. The largest step anywhere in the measured approach and stop was 0.4238 m at 30 simulation steps per second. These are spatial distances. The native gameplay fixture also checks that the camera retries a blocked shoulder and releases a clear one.

### Turning with the stick released

With the player already stationary a swipe could still swing the camera into a trunk. Allow the same clearance test while the camera spring moves along the shoulder axis, including the end of a turn. Idle or vertical spring motion alone cannot trigger a step. The existing limits on the step, the second sweep and the aim and fire exclusions still apply.

To replay in the four-tile scene after 100 rivals spawn, start at (−513.9745, 15.49, −136.88), yaw 12° and pitch 12°. Leave the stick released. From 1.0 to 1.5 seconds turn to yaw −0.5° at 25°/s, hold until 3.8 seconds, then reverse the turn over half a second. Walk forward from 5 to 7 seconds. Measure the largest camera displacement per step from 0.8 through 3.8 seconds.

| Simulation steps/s | Before | With turn clearance |
| ---: | ---: | ---: |
| 30 | 3.191 m | 0.355 m |
| 45 | 3.178 m | 0.237 m |
| 60 | 3.172 m | 0.178 m |
| 90 | 3.190 m | 0.121 m |
| 120 | 3.183 m | 0.090 m |

The player stayed stationary during the measured turn. The final walking positions matched to the recorded millimetre for each pair. These fixed-step Editor runs measure camera motion. They cannot establish phone FPS.

### Swiping across the joystick

Early Android streaming decisions use the finger IDs already captured by the walking motor. A fast camera swipe that crosses onto the left still protects its frame from optional model work. A joystick dragged to the right leaves nearby preparation eligible. Unclaimed touches and disabled controls keep the screen-position rule.

### Walking on high-refresh displays

The Android scheduler now uses the cached panel period when a single missed refresh is shorter than its old delay threshold. At a 30 FPS cap the normal interval is 33.3 ms. Losing one refresh yields about 50 ms at 60 Hz, 44.4 ms at 90 Hz or 41.7 ms at 120 Hz. The last two can be invisible to the old 1.42× test. At 120 Hz even the strict greater-than-1.25× check can miss a whole refresh.

The short history still repays one miss after three on-time frames. The longer history still requires recurring late windows in both halves of eight windows. Both now allow 80% of a display tick, with a jitter floor of 10% of the game interval and their previous thresholds as ceilings. Switching display modes clears the relevant history even if the cap stays at 30. A sparse signal alone only spaces optional loading. It leaves image quality, mandatory loads, collision and touch response unchanged.

The 24-frame record of double-length stalls resets on the same display change as the short missed-frame debt. Two separate stalls on the new display can qualify again. The C# replay switches from 90 to 120 Hz at a constant 30 FPS target.

The opt-in capture retains the original 1.42× count. Each minute now also reports **late <100 ms**, including how many of those intervals had streaming work in the preceding frame. This count uses the longer history's timing threshold and the target in effect when the frame started. The counts overlap. A matching work flag shows coincidence and cannot establish the cause.

### Searching after a lost contact

A rival near the last confirmed location listens briefly and looks across the likely exit. Two fresh, plausible footstep positions can suggest which side to check. A quiet step cannot shorten an ongoing gunshot investigation. Repeated clues at the same spot keep the original heading and permit another look without repeating the sidestep. The new step uses the normal grounded motor. A patient rival holds position, a cautious rival takes a shorter step, and contact with a wall cancels the step. Firing still requires current sight and an attacker slot.

An upstairs sound at the same horizontal position preserves a blocked step. For a new horizontal clue the full three-dimensional distance must be plausible before it can suggest a direction. A first clue at match time zero is valid.

The search stays anchored to the original position within 1.5 m. Direction uses the latest pair of sounds within 0.7 seconds, so a fresh sprint after a pause can reveal an exit. Repeated sounds in place cannot extend the earlier direction's 1.4 second lifetime or restart a blocked step.

### Scheduling during combat

At a 30 Hz smoothed cadence the constrained profile can start six primary sight searches per frame. Previously each blocked search could investigate six more actors. The separate FIFO now admits two blocked searches at this cadence, with a maximum of 12 alternative candidates in place of 36. These are worst-case candidate counts, not timings or ray counts. A deferred turn checks the original target again. Movement, visibility at the instant of a shot and the two real player-attacker reservations remain independent. At 60 Hz and 10 Hz the corresponding fallback limits are one and three searches per frame.

A 50 ms interval on a 30 FPS target can escape both the short missed-frame history and the severe-hitch criteria. At least two affected windows in each half of the last eight roughly one-second windows now limit speculative camera prefetch. On the ground this also activates the shared optional-work slot on phones outside the constrained startup profile. The first paced EarlyUpdate already sees the prefetch limit. This signal leaves mandatory chunk loads, collisions, render scale and scene content alone. Quiet windows, pauses and changes of target cadence release the history.

Overdue dormant rivals keep their first millisecond of scheduling time. On a busy Android frame they can spend one third of the usual extra catch-up time. A started turn finishes. Close wakes and active combat keep their own priority. With 100 overdue rivals at a simulated 0.6 ms per turn and a 30 Hz target, the test serves four per busy frame and eight on a quiet one. It checks that every rival receives a turn. Leaf contacts also have a separate cap of two landing refinements per frame. A third leaf waits at its last checked position and gets priority on the next pass.

### Checking distant building submissions

Under sustained load the wide ground camera preserves distant buildings in its final view. The mobile budget runs before the player camera finishes moving. The URP camera callback checks the final frustum before culling, including a turn without travel. Only the selected gameplay camera drives this check. Outside the view and a 64 m margin, groups and individual silhouettes can still be excluded beyond 760 m and return by 680 m. Entering the margin overrides both distances. Zoom, flight, invalid camera data and shutdown release the limit.

The 13 detail scenes keep their last mesh visible until the persistent silhouette takes over. Their 94 buildings use two reversible, screen-size driven transitions. Each spans 10% of the former threshold and keeps its midpoint. The weathered architecture shader uses the same URP coverage test in its color, depth, normal and shadow passes. Authored material slots and collision meshes stay unchanged.

This prioritizes skyline continuity over the previous distance-only savings. A view over several districts can submit more geometry, and both neighboring meshes can draw inside a transition. Measure phone frame times on the same route before drawing performance conclusions. The comparisons below describe the original distance-only baseline.

To compare the two visibility states in a disposable hydrated project, copy `Tools/Validation/AarisIslandRenderProbe.cs` into `Assets/AarisWorld/Editor`. Set `AARIS_RENDER_PROBE_OUT` to a fresh directory and `AARIS_RENDER_PROBE_SEVERE=1`. Run the Linux Editor with `-batchmode -force-glcore -force-gfx-direct -executeMethod AarisIslandRenderProbe.Run`. The probe exits after three camera positions. Each uses two warmed pairs at 640 × 360 with no shadow distance and identical vegetation settings. Compare `severe` with `limited` and `reference` with `limitedAgain`.

Use the pipeline queries for submitted primitives. The material slot counts are frustum candidates only. On a Linux Mesa trace, count `draw_vbo` submissions between the matching pipeline query markers and verify the input primitive total against the Editor log. The saved scene has no streamed details in this test. A view facing away from the affected groups can see no benefit. These comparisons isolate rendering work and cannot establish phone FPS. Use the on-device capture below for that measurement.

Set `AARIS_RENDER_PROBE_SINGLES=1` to hold the group limit on and alternate the 23 standalone silhouettes. In Unity 6000.3.26f1 with Mesa llvmpipe, all twelve trace segments matched the input primitive query. The high view varied between repetitions. The start and forest counts repeated exactly.

| Camera | Groups only, runs 1 / 2 | With standalone limit, runs 1 / 2 |
| --- | ---: | ---: |
| Start | 444 / 444 | 341 / 341 |
| Forest | 215 / 215 | 215 / 215 |
| High view | 487 / 487 | 479 / 469 |

Compatible visible gear meshes share submissions by weapon layout, part, submesh and layer. A late pose, unsupported device, transparent material or singleton retains individual rendering. The counter reports C# submissions avoided before culling. The actual GPU draws must be read separately. Ground track filtering uses continuous road UV derivatives to avoid unstable widths at track centers. Distant actor shading adds warm ground bounce and cool sky fill per vertex.

An engaged rival can stage one inactive cover object during its delayed reaction when art and the frame budget are available. It spends its own stock only after checking current support, clearance and sight. A reload or heal still takes time. A low-memory signal drops spare cover. A drawn gun shows a center mark and an equipped optic shows a small rim before firing. Magnification stays on the existing aim control.

### Forest turn and approach measurements

In an isolated copy of the project, place `Tools/Validation/AarisIslandRenderProbe.cs` under the Editor folder. Run `AarisIslandRenderProbe.Run` with a fresh `AARIS_RENDER_PROBE_OUT` directory, `AARIS_RENDER_PROBE_TREE_LOD=1`, GLCore and a single graphics thread. The probe renders seven camera views. It warms each setting, records three pipeline counters and saves a PNG. Use a graphical batch without `-quit` so all 28 renders can finish.

These are millions of fragment shader invocations per view from a Unity 6000.3.26f1 Linux software GLCore run at 640 × 360. The global LOD bias was 0.5. The columns change only the terrain tree LOD multiplier within each row. The last column repeats the first setting to show normal variation.

| Camera view | 1.00 | 0.85 | 0.75 | 1.00 again |
| --- | ---: | ---: | ---: | ---: |
| Saved start | 8.47 | 8.58 | 8.74 | 8.58 |
| Forest slope at X −575, Z −212 | 17.52 | 16.95 | 16.93 | 17.82 |
| Open view at X 65, Z 100 | 8.61 | 8.51 | 8.55 | 8.55 |
| Beside tree at X −514, Z −137, yaw −60° | 20.92 | 21.64 | 22.10 | 21.49 |
| Same eye position, yaw +60° | 12.91 | 12.93 | 12.51 | 12.93 |
| Forest approach at Y 155 | 7.35 | 7.36 | 7.41 | 7.21 |
| Forest approach at Y 48 | 7.51 | 7.41 | 7.43 | 7.45 |

The turn changes the amount of shading from the same location. Lowering the tree multiplier increased fragment work in the busier direction even as vertex work fell. These measurements predate the stable SpeedTree thresholds described below. This probe counts the full camera pipeline with the saved map and fallback buildings. It cannot isolate a single tree or measure phone GPU time, draw calls or FPS.

The flight cap now releases at 115 m of clearance and resumes above 130 m. Lost support data releases it after the normal eject grace period. The 200 m district and 70 m loot rules still use unfiltered clearance. On the four-tile island the budget restores at most one terrain tile at a time, then the global shadow and LOD settings on a separate frame. Render target growth and late vegetation expansion also respect the frame already used. Renewed pressure can still reduce detail immediately.

For a device comparison, open the performance overlay in the plane, select **60s now**, follow the forest approach and turn both ways at the same point. Compare the hitch rows by phase, world position, heading, terrain contact, frame activity and streaming work. A single turn without a camera jump can still contain a long render interval.

### Grass and tree visibility during a turn

The four island tiles each divide 1,000 m into 512 detail cells with eight cells per patch. The resulting 15.625 m patch is larger than the previous 12 m critical draw radius. The regular mobile radius is 48 m. Flight and the first stage of ground pressure retain 40 m around the camera, including across a turn. Turning leaves the painted density and native detail layers unchanged. Authored shorter limits still win.

For ordinary instanced grass the vertex shader uses squared distance from the camera to the root. A clump keeps its size through 20 m and shrinks smoothly to zero by 40 m. The same fade on both wide budgets hides the outer 8 m of native meadow meshes before the budget contracts. A scope can move the cap out to 68 m, with the fade ending at 64 m. The shader waits for all tiles before widening the fade. Shrub profiles, the 600 m tactical cover pass, native trees, colliders and combat queries retain their own rules.

[Unity applies the terrain tree multiplier to the current LOD bias](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Terrain-treeLODBiasMultiplier.html). For an island tree with multiplier 1, the former critical product was 0.50 × 0.75 = 0.375. With the new compensation the product stays at 0.68 even when the general bias moves to 0.50. A lower starting bias is respected. All seven tree prefabs now blend by projected size. The three bands stay centred on their previous thresholds and span 14.4%, 11% and 7.6% of those thresholds. Walking back through a boundary reverses the blend. The narrower band near the billboard limits simultaneous draws of two models. The 240 m minimum mobile tree cap and 50 full-LOD tree limit on constrained hardware still apply.

### Distant grass on Android

When Unity processes the island for Android, `AarisDistantGrassBake` reads the instanced meadow layers using `ComputeDetailInstanceTransforms`. It keeps the tallest painted root per occupied cell in an 8 × 8 grid per patch. The four tiles currently produce 173,452 roots. The packed records and patch indices total 1,106,264 bytes before Unity serialization. The source scene stays unchanged.

With the mobile grass budget active, the camera keeps a ring of patch transforms ready on every side. One extra patch beyond the 72 m cutoff gives a 15.625 m minimum margin on this map. The fixed buffer holds 226 patches of 64 transforms each. On this island the 13 × 13 near grid leaves 57 entries for scoped views. At the smallest supported patch size, the 15 × 15 grid leaves one. Scope entries are keyed by tile and patch. Cache misses can replace only another scope entry, and visibility is retested every frame. Submission tests patch bounds against distance and the view frustum, then groups up to 192 tufts per draw. Each tuft uses 24 two-sided triangles with matching depth and colour positions. The layer adds no colliders, shadow casters, transparent blending or per-blade objects.

Wide views blend in this layer as the original grass shrinks from 20 to 40 m. The stand-ins fade out between 50 and 72 m. A scope moves the inner transition with the native grass. The outer transition stays fixed. The 72 m limit is the point where the last blades reach zero size. Small blades can fall below pixel size sooner. CPU submission rejects entire collapsed patches and collapsed roots on fade boundaries, with a conservative margin at both shader thresholds. Fully visible patches always use contiguous matrix copies, even when a patch crosses the 192-instance batch boundary; split copies keep all internal batches packed without repeating per-root distance tests. This leaves the shader, native grass density, rolling cache, scope range, trees, tactical cover and collision unchanged.

For a repeatable test, copy `Tools/Validation/AarisDistantGrassQA.cs` and `Tools/Validation/AarisTreeTravelQA.cs` into the Editor folder of an isolated, hydrated project. Use graphical batch mode with `-force-glcore`, one fresh `AARIS_RENDER_PROBE_OUT` directory per run and `-executeMethod AarisDistantGrassQA.Run` or `-executeMethod AarisTreeTravelQA.Run`. Let each method exit the Editor. The first checks the actual map records, both fade thresholds, original and submitted instance counts, fully visible split copies, cold and retained scope submissions during slow pans, and managed allocations, then isolates one real grass patch at 15 distances with wide and magnified views. The second moves the camera past each tree boundary on a test terrain. Compare the resulting pixel counts and snapshots separately from Android frame time.

### Native layer checks

To verify coverage, copy `Tools/Validation/AarisFoliageDistanceQA.cs` to `Assets/AarisWorld/Editor` in a disposable hydrated checkout. Launch a graphical batch with `-force-glcore -executeMethod AarisFoliageDistanceQA.Run`. The probe keeps a real instanced grass patch framed at 13 distances. It compares the painted density against the old critical cap, the active budget and the restored reference. Set `AARIS_RENDER_PROBE_OUT` to a fresh directory for the comparison images. A controlled patch measures visibility. Use the forest sweep and phone telemetry above to check camera motion and frame time separately.

### Touch controls during the drop and on foot

Run `AarisTacticalSystemsAcceptanceQA.Run` in the tactical QA environment with `AARIS_MAP_HUD_QA=1`, `AARIS_MAP_HUD_ONLY=1` and `AARIS_MOBILE_HUD_QA=1`. In the repeated-packet case a stationary event reports a stale −14 px delta, followed by a +7 px movement reporting zero delta. Fire must turn for exactly the seven new pixels. The canopy control must accept a small correction before the UI drag threshold while ignoring a second thumb. A reused finger ID needs a new press on that control.

### Previous detail limits during a turn

The forest probe can hold the eye at X −513.9745, Y 17.1, Z −136.9503 and turn between two headings. Use the same isolated project and direct GLCore flags as above. Set `AARIS_RENDER_PROBE_GRASS=1` with a fresh output directory. Each case has a warmup render. The table shows millions of fragment shader invocations at 640 × 360 in Unity 6000.3.26f1 with software GLCore. It holds tree distance at 240 m, the billboard transition at 55 m, the terrain tree LOD multiplier at 1 and shadows off.

| Yaw | 28 m before | 24 m | 20 m | 16 m | 12 m | 28 m repeat |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| −60° | 19.72 | 18.23 | 17.83 | 15.45 | 15.45 | 19.72 |
| +60° | 12.78 | 9.14 | 9.14 | 9.14 | 9.14 | 12.78 |

At 16 m the two views used 21.6% and 28.5% fewer fragment shader invocations than at 28 m. The change in vertex invocations was 26.2% and 35.8% respectively. These are two views in a software renderer. They do not predict the frame rate of a phone. For controls across seven poses use `AARIS_RENDER_PROBE_FOLIAGE=1` in a separate run. That mode also tests zero grass, zero trees and half tree distance. The zero ranges are confined to the probe.

The earlier Android profile capped terrain details at 16 m under repeated pressure and at 12 m in the critical tier. Those limits reduced submitted geometry but let whole patches appear close to a player. The following historical comparisons show why the wider view needs a separate performance check.

Use `AARIS_RENDER_PROBE_GRASS=mobile` to replay both historical pressure tiers with the constrained limit of 50 fully detailed trees. Each sequence renders the old radius, the new radius and the old radius again. The critical tier also uses the existing shorter billboard distance, terrain settings and tree LOD multiplier. Compare columns within a tier.

| View | Busy 28 m | Busy 16 m | Repeat 28 m | Critical 20 m | Critical 12 m | Repeat 20 m |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Forest slope | 15.30 | 15.29 | 15.29 | 16.63 | 16.67 | 16.70 |
| Open view | 8.58 | 8.58 | 8.54 | 8.44 | 8.45 | 7.65 |
| Tree at −60° | 21.00 | 16.69 | 20.92 | 20.64 | 18.28 | 18.88 |
| Tree at +60° | 13.12 | 9.32 | 12.92 | 9.19 | 9.20 | 8.29 |

The clearest repeatable reduction was in the busy tier at the two tree headings. The slope and open view changed little there. Variability between the critical controls limits what can be inferred from a single comparison.

### Flight and landing on larger phones

A phone outside the startup profile previously skipped timing observations in flight. It now observes intervals from the plane while retaining normal quality through isolated stalls. Sustained slow windows or severe pressure can admit a temporary flight profile through the shared streaming gate. This path keeps the previous frame target. After landing grace the ground lens can take over the original distance snapshots even if pressure continues. Turning a scope on and off therefore cannot strand that camera at the aerial range.

On this four-tile island the temporary profile releases tile changes first. Restoring render scale, re-enabling multisampling and restoring the global shadow and LOD settings have separate opportunities. Multisampling waits for the larger target to settle. A camera turn or a competing work reservation can defer recovery. The C# replay in `Tools/Validation/run_mobile_diagnostics_csharp.py` covers an isolated stall, sustained descent misses, changing lenses after touchdown and an interrupted return to full quality.

### Prolonged ground pressure and screen recording

A phone presenting a frame every 50 ms can stay at 20 FPS without reaching the 16 FPS emergency tier. Before this change the permanent profile stopped at its first resolution reduction. A phone outside the startup profiles could still draw the full 850 m tree radius, 145 m of terrain details and a multisampled target.

- Four consecutive slow windows require misses on at least half the frames and a capped mean of at least 48 ms or 1.2 times the frame budget, whichever is longer. During ordinary ground play this also brings the temporary wide view to 360 m of trees, 55 m to billboards and 40 m of terrain details. An eligible temporary target moves to at most 0.80 with one sample.
- Four more slow windows after landing grace and profile admission select the 48 m terrain basemap distance and 16 pixel error threshold. With an active baked grass layer the permanent profile crossfades the dense grass limit from 40 m to 32 m in about half a second. The sparse outer fade still ends at 72 m. Recovery extends one native tile per admitted frame before widening the shared fade. A scoped camera can complete its own tile requests during sustained misses.
- The second target reduction to at most 0.65 requires time at the first target and either GPU evidence or a valid CPU-only sample below the busy threshold. A missing CPU counter alone cannot request this reduction. The existing severe and critical paths remain independent. On a 720-pixel short edge the change from 0.75 to 0.65 uses about 25% fewer world target pixels. UI resolution stays fixed. Handset frame time also depends on CPU work, memory traffic and other GPU passes.

Run `python3 Tools/Validation/run_mobile_diagnostics_csharp.py` for the controlled replays. The diagnostic fields `compactGround` and `compactTarget` record policy decisions. Compare them with the actual `renderScale`, CPU samples and frame intervals.

For a handset comparison, use the same phone, refresh rate, quality settings and starting temperature. Hold three idle fingers for 1.2 seconds to open the overlay and select **60s now**. Walk the same forest route, turn both ways beside the same tree, scope in and out, then fire. Repeat with the system recorder on at fixed resolution and frame rate. Alternate the order after cooling. Check that each recording plays back and compare the sustained FPS, p95 frame interval, intervals at least 50 ms, CPU time, draw submissions and thermal status. Keep cold-start loading separate. The game responds to measured pressure and does not detect or control the system recorder.

#### Five camera views under sustained pressure

Copy `Tools/Validation/AarisIslandRenderProbe.cs` into the Editor folder of a disposable hydrated project. Use a fresh `AARIS_RENDER_PROBE_OUT` directory, `AARIS_RENDER_PROBE_GROUND=1`, and `-batchmode -force-glcore -force-gfx-direct -executeMethod AarisIslandRenderProbe.Run`. Let the probe exit after 30 images. Each setting gets a warm-up draw. Check `ISLAND_FOREST` for the GPU pipeline queries and `ISLAND_MEADOW` for the instanced grass counts.

The table gives millions of fragment shader invocations per view from Unity 6000.3.26f1 on Linux software GLCore. The unlisted and limited columns compare the original 850 m trees and 145 m terrain details with the temporary 360 m and 40 m limits. For the permanent profile, regular uses 40 m of dense grass, compact uses 32 m plus the terrain changes, and scaled also reduces the target from 640 × 360 to 555 × 312 to approximate the 0.75 to 0.65 ratio. The last column repeats regular as a control. All columns use the same single-sampled output, shadow distance of zero, tree LOD compensation and distant building limit. The Editor retains its reference HDR intermediate. The comparison excludes any benefit from reducing multisampling.

| Camera | Unlisted | Limited | Regular | Compact | Scaled | Regular repeat |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Start | 18.81 | 10.74 | 10.74 | 10.64 | 8.69 | 10.74 |
| Forest slope | 29.90 | 19.13 | 19.13 | 18.97 | 15.48 | 19.13 |
| Elevated view | 75.73 | 7.99 | 7.99 | 7.83 | 6.36 | 7.99 |
| Tree at −60° | 57.86 | 21.34 | 21.34 | 19.78 | 16.32 | 21.34 |
| Tree at +60° | 48.05 | 11.04 | 11.04 | 10.72 | 8.77 | 11.04 |

In the two tree views, the compact settings alone reduced submitted primitives by 26.8% and 13.2%. Across all five views the scaled target with compact settings reduced fragment invocations by 19.1–23.5% compared with regular. The change depends on camera position and heading. The elevated view looks across numerous patches from 28 m above the ground. It exaggerates the savings relative to many ground-level views. The final heading was measured in a separate Editor run after the first batch timed out. These counters measure submitted graphics work in a saved scene. They cannot predict recording stability, heat, frame time or FPS on Android.

The separate `AarisDistantGrassQA` run checked the 32 m transition on one painted patch. In its magnified sweep the compact and native reference views both covered 7,871 pixels at 10 m. Compact coverage stayed positive at each 5 m stop through 70 m and reached zero at 75 and 80 m. A wide view still showed the patch at 50 m. The warmed grass submission callback allocated zero managed bytes over 256 travel samples. These are patch and callback measurements only.

## Recovery within a match

On the Adreno 610 profile, a 60 FPS request starts at a 30 FPS limit. The existing refresh-rate divisor still applies. A 90 Hz panel can present the faster target at 45 FPS. The first trial requires 12 seconds of stable ground play. Recent active CPU or GPU time at or above 90% of the faster frame budget vetoes an increase. The timers expire independently. Missing timers leave frame intervals, thermal status and memory pressure in control. Promotion also waits for the end of an interaction and an on-time frame.

The old two-trial limit could keep a match at 30 FPS after two busy fights, even if each faster stretch lasted several minutes. A first trial that lasts at least 15 seconds can recover after 30 stable seconds at the lower target. Each later trial needs a full minute of sustained faster play to earn another attempt. A shorter failed trial holds the safe target for the rest of the match. Thermal and memory pressure still take precedence. The controlled replay includes three cycles of faster play, thermal pressure and recovery. Only a phone trace can show whether this happened during a particular match.

At a 60 FPS target, a single lost refresh can produce a 33 ms frame. The previous 30 FPS detail threshold missed these intervals when deciding whether to space optional work. The eight-window detector now uses the paced interval for this decision. At faster targets at least half the samples in each affected window must be on time, so a steady slower divisor does not look like intermittent jank. The 30 FPS detail threshold stays independent.

The current frame target and the faster trial share one display reading. The cache refreshes every 120 frames, on a target change and after resume. Moving from 90 to 60 Hz cuts the proposed frame budget from 22.2 to 16.7 ms even when the active target stays at 30 FPS. A display budget change or pause clears the partial stability window. Temperature and memory limits still apply.

A temporary unavailable Android thermal forecast can recover at the next scheduled forecast, normally about 15 seconds later. After three consecutive unavailable values the worker waits at least a minute between forecast attempts. It continues polling thermal status. An exception from the forecast API disables that call for the governor's lifetime.

### Missed refreshes at faster targets

At 45 FPS on a 90 Hz screen a single missed refresh stretches 22.2 ms to 33.3 ms. A strict test for intervals longer than 1.5 times the target misses that exact step. Faster targets spanning more than one refresh now use the streaming gate's display-aware threshold too. The detector accepts an alternating pair in either order, allowing one extra late frame in an odd window. A steady lower divisor has no on-time samples and does not get that vote.

Three consecutive one-second windows with at least three misses affecting at least 10% of frames in each window now activate both reversible detail relief and spacing of optional work. This signal alone leaves the render target size and FPS request unchanged. Under this temporary budget even a high-memory phone can fit a distant vehicle body in a separate frame from physics setup. The split applies only to eligible vehicles beyond 12 m. Nearby interaction, blocked locations, cached vehicles and memory limits keep their existing checks.

Run `python3 Tools/Validation/run_mobile_diagnostics_csharp.py` and `python3 Tools/Validation/run_streaming_admission_csharp.py`. The timing replay loses one tick every second, fourth or sixth frame at 90, 120, 144 and 165 Hz, using every starting offset for 24 seconds. Against `866a8ba2`, optional work first slowed after 8.000–8.194 s and none of the 48 patterns activated detail relief. The updated policy activated both after 3.000–3.073 s in all 48 cases and recovered on stable input. Those times measure the policy response in a controlled replay.

The current `AARIS_RENDER_PROBE_CADENCE=1` sweep uses the 48 m and 40 m detail radii, compensated tree LOD and the baked grass fade. Use the probe command below with the current sources. These are submitted primitives from the same five cameras on Unity 6000.3.26f1, Linux software GLCore, 640 × 360, with shadows off and a warm-up draw for each view and setting.

| View | Normal | Busy | Restored |
| --- | ---: | ---: | ---: |
| Starting camera | 1,616,147 | 1,586,435 | 1,616,147 |
| Slope | 1,227,191 | 1,204,895 | 1,227,191 |
| Elevated view | 4,437,481 | 2,129,199 | 4,433,385 |
| Forest at −60° | 3,684,451 | 2,586,341 | 3,684,451 |
| Forest at +60° | 2,922,099 | 2,104,337 | 2,922,099 |

At the same tree, turning from +60° to −60° increased normal fragment shader invocations from 11.71 to 22.21 million. The busy setting reduced submitted primitives by 28.0% and 29.8% at those two headings, while fragment invocations fell by only 5.3% and 3.9%. This compares the two existing profiles. The change makes the lighter profile available sooner during recurring misses. Measuring the effect on frame delivery still requires a handset trace.

### Alternating smooth and slow seconds

At a 30 FPS target on a 60 Hz display, losing one refresh changes a 33.3 ms interval to 50 ms. Alternating those two rates every second exposed a gap in the consecutive-window detector. In a controlled replay against `ffa74ba6`, six of 20 starting offsets never activated relief. With the additional five-window history all 20 did. The detector looks for affected first and last windows and at least one affected window between them. Each must meet the existing overload test or have at least three misses affecting at least a third of its frames.

This signal spaces optional background work and temporarily reduces wide-view ground detail. On the constrained profile, tree range changes from 360 to 240 m and the native detail radius from 48 to 40 m. Full-detail meadow grass fades out by 40 m in both views. The sparse distant layer remains visible across that change. The effective terrain tree LOD bias stays fixed. Scope range still follows the lens. The intermittent signal alone does not resize the ground render target. The existing 30 FPS policy still controls trials at faster rates and waits for recovery. Run `python3 Tools/Validation/run_mobile_diagnostics_csharp.py` to check phase offsets at 60, 90 and 120 Hz, pause, display changes, sparse misses, scope and recovery on four terrain tiles.

The table below records the earlier 16 m relief profile before tree LOD compensation and the grass fade. Its geometry savings do not describe the current 40 m profile. To reproduce the historical comparison on the original sources from `05cc8601`, copy `Tools/Validation/AarisIslandRenderProbe.cs` into the Editor folder of a disposable hydrated project. Set `AARIS_RENDER_PROBE_CADENCE=1`, point `AARIS_RENDER_PROBE_OUT` at a fresh directory under `/tmp` and run `-batchmode -force-glcore -force-gfx-direct -executeMethod AarisIslandRenderProbe.Run`. The table gives submitted primitives from Unity 6000.3.26f1 with Linux llvmpipe at 640 × 360. Every view had one warm-up render per setting, shadows off and all 22 building groups eligible.

| View | Normal | Busy | Restored |
| --- | ---: | ---: | ---: |
| Starting camera | 1,551,053 | 1,528,181 | 1,551,053 |
| Slope | 1,373,993 | 1,067,431 | 1,373,993 |
| Elevated view | 4,886,153 | 1,524,507 | 4,873,925 |
| Forest at −60° | 3,614,089 | 1,357,559 | 3,604,945 |
| Forest at +60° | 2,889,147 | 1,405,473 | 2,889,075 |

The starting view saved little geometry and fragment invocations rose by 0.94% there. The two forest views saved 62% and 51% of submitted primitives. These counters describe work for the sampled cameras. Phone frame delivery, thermal limits and GPU time require an Android trace.

### Camera turns and rival poses

Visibility checks can reactivate a distant model without advancing its simulation clock. The director now includes those checks in elapsed time before starting another ordinary wake. In `python3 Tools/Validation/run_streaming_admission_csharp.py`, a 0.4 ms simulated cost used to allow eight probes in one swipe frame. The same replay now permits two, keeps both close contacts first after a warp and services all 100 sleepers. A started operation can still exceed its allowance.

During weapon fitting, the two animated arm lengths stay fixed while the weapon moves. The solver reuses them within one pose and reads both grips again after corrections. In a separate Editor comparison of 8,192 poses, the old and new solvers matched on 73,728 transform comparisons at Unity's reported precision. Median cost across nine batches of 20,000 solves fell from 10.17 to 5.81 microseconds per pose. This measures only the isolated solver.

## Sight, cover and nearby loot

An equipped optic draws four light arcs with a dark edge around the open center before the first shot. The small sight shares the HUD texture. The existing aim action controls zoom. A rifle with a 6x optic keeps its ordinary field of view until the player aims.

At 7.2 m the old fixed 2.95 m sidestep could leave the wall between the rival and its last sighting. The new step projects the far corner of the placed wall onto the movement line, checks both sides as needed and brakes near the tested point. A peek has 12 cm of horizontal stopping tolerance. Support, capsule sweep, obstruction, sight and the existing limit of two active player attackers still apply.

Up to 16 death crates retain their own pooled shells and authoritative loot. Supported devices share one dynamic marker mesh and one transparent material for those crates. A strip has two triangles, its width follows the camera and the vertex shader animates full crates. Only a change of membership, height or contents requires an upload. Unsupported devices retain the individual markers. The weapon pickup batch remains separate.

The road shader filters verge width using the pixel footprint across the nearest edge and blends local surface grain into the dust. Distant clothing and boots carry baked ambient occlusion in the existing vertex alpha. Both use the same texture samples and passes as before.

The compact HUD shows the fitted magnification on the aim control. With a gun drawn, a direct target can turn the reticle red before the first shot. After a miss, the idle check normally waits 100 ms. A turn of about 0.29 degrees or movement of 8 cm since that sample triggers an earlier spatial check. Only a possible contact needs an exact sight test. A retained contact gets a new visibility check after 45 ms. This idle cue never requests target priority or aim assistance. The real shot still checks the camera, the muzzle and streamed cover.

A physical rival checks the first collision along its sight line. A self contact takes the existing pooled multi-hit path and a saturated self-obstructed query rejects the shot. Cover candidates are ordered by squared horizontal distance in one fixed 128-entry buffer per director. Only a potential winner needs a ground probe. Vertical displacement can only add to the cost, and equal final costs preserve the original overlap order. The production C# replay checks 4,096 cases against exhaustive selection. A synthetic set of 128 valid candidates ordered farthest first needs one ground test. Actual savings depend on obstacles and support.

A rival can retry a blocked wall once at a closer position after 120 ms. It must still pass current priority, sight, support and clearance checks. The bot waits for its reload and the healing quiet period before allowing time to finish a medkit. The shared cooldown leaves natural cover available. If treatment or reloading runs past the scheduled peek, a sheltered rival keeps the planned move until the action finishes. The next decision rechecks the route around the wall.

The weapon loot world submits nearby beams in one transparent submesh. A membership change rebuilds the shared strip vertices and the camera-facing width is applied in the vertex shader. Logged component counts do not establish a device-wide draw-call reduction. The original line renderer remains available on unsupported hardware. Roads use the existing dust and wear masks for contrasting roughness. Architecture filters sharp highlights using the local variation of the mapped normal. Both changes use the existing forward pass and texture samples.

### Room pickups on rematch

Each address pairs a gun with a separate Gloo canister. The planner varies the packing direction wherever the cleared room allows it. The two points stay at least 2.5 m apart. Entry rooms reserve 3.4 m along the selected axis for ammo and medicine. If either point would be within 1.2 m of its own previous position, exchanging the two roles clears both prior positions by the triangle inequality. Only the last gun ID and the two positions survive an offline rematch. A fresh app session starts without that history.

At a steady 30 or 60 Hz the 330 ms weapon poll can land every 10 or 20 frames. During a long camera swipe, a three-frame attempt window can repeatedly miss every fifth frame available for optional work. Reserved frames now leave the window intact. Polling caps the remaining allowance at three. The usual placement and native work checks still apply. After weapon textures, quiet flight frames can start shared asynchronous Gloo and medkit mesh requests. The normal pickup scan can finish either request if the player reaches the ground first.

Run `AarisTacticalSystemsAcceptanceQA.RunRoomLoot` for 32 successive layouts per house, then `AarisTacticalSystemsAcceptanceQA.Run` for actual Play Mode restarts. The fixed island has 175 rooms in 83 homes. All 18 expansion homes add 36 more rooms when present. The two Python C# runners in `Tools/Validation`, `run_streaming_admission_csharp.py` and `run_mobile_diagnostics_csharp.py`, exercise frame scheduling with controlled timing.

## Cover and patrol costs

### Floor and collision checks inside a building

Houses with at least 24 solids build a 4 × 4 horizontal index once during collider preparation. A small probe uses one cell. Each solid extends into the preceding cells by the maximum probe width of 75 cm, so crossing a boundary cannot drop a candidate. The exact intersection and floor-height tests still run in authored order. Large probes and small structures use the full list.

Run `Aaris.MapReview.Editor.AarisArchitecturalMovementQA.RunBatch` in a disposable Editor project. For each of eight rotated, scaled house styles, the fixture compares 4,096 positions using capsule, bounds and support probes with the index off and on. All 98,304 results, including floor heights, matched. The fixture alternates warmed runs and reports total ticks for each path. Treat these as measurements of the three queries only.

Two Editor runs spent 26.6% and 26.1% less time in those query loops. On the full island, `1acbbc1` and `54c1263` each completed all 1,980 patrols and 844 authored routes in the 83-building test with zero collision samples, speed violations, native query overflows or replay mismatches. Both recorded 44,286 turns with a p95 of 17.6 microseconds per turn. The mean moved from 6.36 to 6.58 microseconds. The local query savings did not produce a measurable speedup across all patrol decisions in this pair.

### Repeated queries in busy matches

For a multi-step movement through buildings, the director borrows a conservative grid candidate list for one synchronous turn. Every substep checks its own bounds, floor and clearance. A new grid query invalidates the list and out-of-bounds steps fall back to a fresh query. Sight first rejects definitely missed wall pieces in world space, then intersects the remaining oriented boxes exactly. The fixture compares this against an exhaustive traversal of the same shapes.

On the saved island in Unity 6000.3.26f1, the baseline at `67ad23c3` and the optimized run returned the same results for 1,980 patrols and 844 authored routes. Both reached 1,806 and 844 goals respectively, with 108,242 patrol turns and zero collision samples, speed violations or replay mismatches. All 42,496 filtered box tests agreed with exhaustive tests, including 30,048 hits. One paired run measured 22.1 to 20.7 microseconds per turn on average and 50.7 to 47.6 microseconds at p95. These are individual Linux Editor observations. Scheduling noise and scene load can affect timing.

### Grid and route selection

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

### Outdoor orders past a building

On `cc921321`, 87 route and tick schedule combinations failed in both collider modes. Of the 87, 47 ended at least 1.5 m above the goal. A rival could choose stairs on the way to an outdoor waypoint beyond a building, step aside and repeat the same search until the order expired.

The director already staggers new orders. A bot checks the first 24 m for a wall when it receives an order and checks again on its usual search schedule. It uses the existing grid and prepared solid shapes. If a wall blocks the path between two outdoor points, the bot can follow one or two corners with 80 cm of clearance around the building bounds. It keeps the normal search interval after the last turn, so it can clear a nearby entrance. Support and collision still govern each step. A new destination, urgent combat, a pickup or a stall cancels the detour. Indoor traversal and free exploration stay available.

| Saved island, 83 buildings | `cc921321` | With outdoor routing |
| --- | ---: | ---: |
| Arrived in 45 simulated seconds | 1,774 / 1,980 | 1,980 / 1,980 |
| Arrived before the turn limit | 1,806 / 1,980 | 1,980 / 1,980 |
| Bot turns across the same orders | 108,242 | 44,286 |
| Authored routes completed | 844 / 844 | 844 / 844 |
| Collision samples, speed violations, replay mismatches | 0 / 0 / 0 | 0 / 0 / 0 |

The two original invalid endpoint pairs stayed excluded. Each run stops counting a patrol when it arrives. Fewer turns here measure earlier arrivals. The live match continues to simulate all 100 rivals.

Repeat the 83-building run above with `AARIS_ISLAND_QA_OBLIQUE=1` to include diagonal approaches. Set `AARIS_ISLAND_QA_PLAN_DELAY_MS=2500` as well to give the actor a pending exploration search when it receives the new order. Use a fresh output directory each time. These runs use the same three tick schedules and verify that the active and cached geometry give identical corner plans.

## Reading Android intervals

Run `python3 Tools/Validation/analyze_android_runtime_diagnostics.py /tmp/current.jsonl` on a copy of `AarisDiagnostics/current.jsonl`. Compare successive `intervals.recent` entries before and after the first minute. Each ordinary sample covers around 15 seconds, excluding pauses. Check the interval percentiles alongside thermal status, CPU/GPU timing when available, managed memory and collections.

Read `pacing.intervalFps` as the frame count divided by accumulated frame time. The requested and effective FPS and target milliseconds describe the end of the interval. A change of display mode or FPS limit can occur inside one interval. Use `peakFixedStepsPerRender` to spot physics catch-up and `lastCpuOnlyMs` for the last CPU-only sample when present.

The ordered background writer reuses a bounded UTF-8 buffer and still closes the file after each record. In the standalone Unity Mono test, 20 warmed appends of a 5,009-character payload averaged 7,072 managed bytes per append with StreamWriter and 1,712 with the reused buffer. This comparison covers file output only. Measure full frame allocations separately on the device.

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
2. Hold three fingers still away from gameplay buttons for 1.2 seconds to open the overlay. Choose **20 min** and allow the 20-second warmup. Keep playing beyond the first two minutes. Use **Stop capture** and **Copy report** before leaving the match. Repeat in the next match without cooling the phone. Keep an overlay-off run to check observation cost.
3. Compare minute 1 with minutes 2, 3 and later. Check measured FPS, the effective Android target range, the worst frame and the count of intervals at least 1.42 times their preceding target budget. A 33.3 ms interval qualifies at 60 FPS and is ordinary at 30 FPS. The count is a frame-time signal, not a hardware presentation counter. Also compare intervals at least 50 and 100 ms, mean draw calls, managed bytes, gear submissions saved per frame and end-of-minute thermal status. The last minute can be partial. Missing draw or allocation counters show as n/a. Thermal status -1 means unavailable. Match intervals in the hitch CSV against activity, streaming work and CPU times. Use Android system tracing to distinguish CPU work, GPU waits, missed presentation and thermal throttling.
4. Run the production C# replays in Tools/Validation/run_streaming_admission_csharp.py and run_mobile_diagnostics_csharp.py. In Unity 6000.3.26f1 run AarisCombatHealthConsistencyQA, AarisCombatFeelQA, AarisBotCombatIntegrationQA, AarisMobileHitchCaptureQA, AarisRivalTacticsQA.RunShaderVariants and AarisFullSceneCombatSoak. Use the detailed HUD for the diagnostic label tests and the compact HUD for the shipping scene. Editor results cannot establish sustained handset FPS.

## Public implementation references

- [Android frame pacing](https://developer.android.com/games/sdk/frame-pacing) and [thermal guidance](https://developer.android.com/games/optimize/adpf/thermal) explain presentation intervals and sustained load.
- [Unity draw call optimization](https://docs.unity3d.com/6000.0/Documentation/Manual/optimizing-draw-calls.html) and [UI recommendations](https://unity.com/how-to/unity-ui-optimization-tips) inform the shared gear submissions and isolated reticle canvas.
- The [Unity Boss Room pool](https://github.com/Unity-Technologies/com.unity.multiplayer.samples.coop/blob/main/Assets/Scripts/Infrastructure/NetworkObjectPool.cs) illustrates explicit registration and release. [Unity batching guidance](https://docs.unity3d.com/6000.0/Documentation/Manual/DrawCallBatching.html) describes the cost of batching and restrictions on transparent geometry.
- [Unity Boids](https://github.com/Unity-Technologies/EntityComponentSystemSamples/blob/master/EntitiesSamples/Assets/Boids/Scripts/BoidSystem.cs) demonstrates spatially grouped neighbor queries. The existing Aaris grid remains in use.
- [Unity FPS Sample](https://github.com/Unity-Technologies/FPSSample/blob/master/Assets/Scripts/Game/Modules/Effect/SpatialEffect/SpatialEffectSystems.cs) illustrates collecting requests for later processing. [Unity pool source](https://github.com/Unity-Technologies/UnityCsReference/blob/master/Runtime/Export/ObjectPool/ObjectPools.cs) illustrates reuse with bounded retention.
