# Android recovery during sustained island stalls

## What the replay found

The match already uses a paced frame target, pooled objects, a staggered rival simulation, an adaptive world budget, four terrain tiles and 13 additive detail scenes. The persistent scene keeps collision proxies and 22 combined groups of distant buildings. This change addresses three ways that work could pile up during a slowdown. The phone that produced the original report has no trace in this test set.

The old pressure monitor discarded every interval of one second or more. At half a second per frame its six-sample minimum stretched each nominal second of history to three seconds. Replaying the production pressure monitor against revision `b6d9ca3` gave these times to the **critical** tier. These are decision times under supplied input, independent of how quickly a device recovers.

| Repeated interval | Earlier | Current |
| --- | ---: | ---: |
| 100 ms | 8 s | 8 s |
| 250 ms | 12 s | 8 s |
| 500 ms | 24 s | 8 s |
| 1,000 ms | No decision in 32 s | 9 s |
| Five 12 FPS intervals, then one 1,000 ms stall | No decision in 32 s | 11.33 s |

Two consecutive intervals of at least 250 ms allow a smaller sample count. Each window still needs a second of accumulated time. Fractional time carries forward only during the stall run. Pausing, losing focus, a target change or a gap of at least two seconds clears the partial history. The existing recovery steps and thermal checks still apply.

## Keeping nearby work moving

* Under severe pressure the streamer suspends camera and travel predictions. A detail scene that already arrived outside the 90 m load margin stops activating new visual roots even after its timer expires. Existing visuals remain, the player can still enter a district and old cells can still retire beyond the 170 m exit margin.
* A required load or retirement used to wait through two physics reservations for every pressure deferral. A single blocked frame now counts toward both waits during severe pressure. A reserved frame stays closed. With five fixed ticks per render, one waiting district and no competing work, the first eligible frame moves from 9 to 3 at 100 ms and from 21 to 9 at 500 or 1,000 ms. Those figures exclude disk and integration time. Native import, input, cleanup and measured work limits can extend the wait.
* On the ground at critical pressure, a wide camera skips combined building proxies whose **nearest** point is more than 760 m away. They return at 680 m, with a 16 m travel threshold between checks. This keeps the boundary beyond the 485 m rival visual range. Zoom, flight, recovery and shutdown release the override. Distant skyline detail can change during overload. Terrain, water, individual fallback handoffs, scope ranges, fixed physics steps, cover and shot checks retain their existing behavior.

## Camera check

Unity 6000.3.26f1 rendered the saved island to a 640 × 360 GLCore target in an isolated Editor. Both sides use the same critical vegetation settings and 3,500 m far plane. Each row counts enabled combined building meshes whose bounds intersect the camera frustum, with no additive details resident.

| Camera | Eligible groups | Material slots | Candidate triangles |
| --- | ---: | ---: | ---: |
| Saved start | 13 → 4 | 65 → 13 | 160,536 → 7,534 |
| Forest | 0 → 0 | 0 → 0 | 0 → 0 |
| Open view | 9 → 5 | 43 → 16 | 73,489 → 9,216 |

UnityStats returned zero render counters even for nonempty images in this building test. These counts exclude terrain and other objects. Occlusion, batching, extra passes and animated foliage can affect the final result. Actual draw calls, power and FPS require a device capture.

To repeat, use a disposable project with Git LFS hydrated. Copy `Tools/Validation/AarisIslandRenderProbe.cs` into `Assets/AarisWorld/Editor`. Set `AARIS_RENDER_PROBE_OUT` to a fresh directory and launch Unity with `-batchmode -force-glcore -projectPath <copy> -executeMethod AarisIslandRenderProbe.Run` on a graphical display. Inspect the six images and the `ISLAND_PROBE` lines. The test modifies temporary scene settings and exits on its own.

## Vegetation while playing on the ground

The previous temporary profile kept the maximum mobile scope range even when the player was looking across the island without zoom. This affects phones that start with the authored ground view and fall behind during play. Phones that already use the permanent graphics profile keep their existing camera rules.

| Temporary profile | Trees | Ground details | Tree billboards |
| --- | ---: | ---: | ---: |
| Before overload and after full recovery | 850 m | 145 m | 175 m |
| Severe, wide ground view | 360 m | 28 m | 55 m |
| Critical, wide ground view | 240 m | 20 m | 40 m |
| Zoomed, narrow or unavailable camera during overload | 510 m | 68 m | 85 m |

These are upper limits on the four saved tiles. Relief requires landing, an active perspective camera, at least 50° vertical field of view and an aim scale of at least 0.95. A lens change can restore range in the same frame. Ordinary recovery waits for a quiet frame and keeps the range increase separate from a render target or terrain increase. The profile preserves shorter authored settings and leaves externally changed values alone. Distant foliage can appear or disappear at the threshold. Physics surfaces, hit checks, tactical bush cover and terrain assets are unchanged.

### What the driver submitted

The Linux Unity 6000.3.26f1 Editor rendered each pose twice at the old range with the variants in between. Each pose had a separate warmup render. The disposable project used the same critical settings for distant buildings, a 60° lens, a 640 × 360 color target and Mesa software GLCore. Both compared modes retained the authored maximum of 150 full-detail trees. The counts cover a complete camera render, including other geometry.

| Camera | Primitives at 510 m | Primitives at 240 m | Back at 510 m | Vertex shader invocations, first → wide | Fragment shader invocations, first → wide |
| --- | ---: | ---: | ---: | ---: | ---: |
| Saved start | 604,407 | 604,407 | 604,407 | 638,155 → 638,155 | 6,906,880 → 6,906,592 |
| Forest slope | 1,306,725 | 933,733 | 1,306,725 | 1,252,542 → 774,646 | 16,545,792 → 15,802,720 |
| Elevated open view | 7,858,583 | 1,267,463 | 7,733,031 | 8,427,865 → 1,263,817 | 31,428,576 → 7,776,448 |

Compared with the two original-range measurements, submitted primitives fell 28.5% in the forest and 83.6–83.9% in the open view. At the start they were identical. The elevated camera is 28 m above the ground, so the 20 m limit removes the patch of grass below it. The open-view saving includes this change and cannot be assumed at eye height. Repeat measurements can vary as the Editor settles. Driver counters describe submitted work. Measuring draw calls, elapsed GPU time and Android FPS requires separate instrumentation on a phone. These results apply to the temporary profile. The permanent low-memory profile already used the shorter ranges at critical pressure.

The probe also compares the permanent critical profile with individual alternatives. Reducing the tree LOD multiplier from 0.75 to 0.50 increased fragment shader invocations by 4–7% in all three views. Shortening ground detail from 20 m to 12 m saved no primitives at the first two poses. Doubling heightmap pixel error to 32 reduced primitives but can move the visible surface relative to colliders. The game retains the original values for these three settings.

For this comparison, follow the camera setup above, set `AARIS_RENDER_PROBE_FOREST=1` and add `-force-gfx-direct` to the Linux GLCore launch. The probe requires [ARB pipeline statistics queries](https://registry.khronos.org/OpenGL/extensions/ARB/ARB_pipeline_statistics_query.txt) and a fresh output directory. Verify 21 nonempty images and the `ISLAND_FOREST` lines. Compare `temporary`, `wide` and `repeat` within each pose. Compare `lod`, `grass` and `terrain` individually with `critical`. Running without that variable preserves the original six-image building check.

## Rival decisions during a slowdown

A phone can start a match without a hardware limit and fall behind as it heats up. While Android paces optional streaming work, dormant turns and cover requests now use the same limits as a constrained phone. The existing cover queue processes up to one valid search per frame and discards requests older than half a game second.

In a replay with 24 simultaneous requests at 10 FPS, a healthy unrestricted phone admitted all 24. Under temporary pressure it admitted eight primary decisions and three alternative searches in the first frame. After pressure cleared, the remaining alternative requests took seven more frames. The queue preserves arrival order and skips stale requests. A crowded fight can delay a bot's next target or cover choice.

When severe pressure overlaps at least three physics steps, the limit for blocked bots looking for another rival falls from three to two at 10–15 FPS. Each search can test six extra lines of sight. The primary budget stays at eight. This also applies on a frame that admits a waiting district. A rotating 100-bot replay checks progress at both limits. These counts describe the scheduling policy. They do not measure elapsed CPU time.

## Verification and field comparison

Run `Tools/Validation/run_mobile_diagnostics_csharp.py` and `Tools/Validation/run_streaming_admission_csharp.py` with Mono or set `AARIS_UNITY_EDITOR_DATA` to the Editor Data directory. The fixtures exercise the production decisions, including pause, recovery, zoom, immediate entry, double claims and long stalls. Unity Editor checks use `Aaris.MapReview.Editor.AarisMobileDiagnosticsQA.Verify`, `AarisMobileHitchCaptureQA.Run` and `AarisFullSceneCombatSoak.Run` from the same namespace. The last two own their exit. Use the compact HUD and 180 seconds for the full scene.

For the next authorized phone comparison, use the same display mode, starting temperature, loadout and route on both revisions. Hold three fingers for 1.2 seconds, select **20 min** and allow the 20-second warmup. Include landing, driving across districts, a camera turn toward buildings, a scoped fight and a warm repeat. Compare p95/p99, the longest run of intervals at least 250 ms, 500/1,000 ms counts, GC, thermal status, CPU/GPU timing and the rate of stalls coinciding with streaming. The report splits positive draw samples above and below the 100 ms threshold and shows sample counts. Missing counters appear as `n/a`. Use a device trace to distinguish GPU work, CPU catch-up and asset integration. A simultaneous streaming event alone cannot establish causation.

## Public engineering references

[Unity tree distance](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Terrain-treeDistance.html) and the [tree LOD multiplier](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Terrain-treeLODBiasMultiplier.html) explain why the two settings need separate measurements. Unity also describes how [multiple physics steps in one frame](https://docs.unity3d.com/6000.0/Documentation/Manual/physics-optimization-cpu-frequency.html) can compound a slowdown.

[Unity draw submission and batching](https://docs.unity3d.com/6000.0/Documentation/Manual/optimizing-draw-calls.html) and [Renderer.forceRenderingOff](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Renderer-forceRenderingOff.html) inform the separate rendering override. [Android Frame Pacing](https://developer.android.com/games/sdk/frame-pacing) and [Thermal API](https://developer.android.com/games/optimize/adpf/thermal) describe pacing and sustainable workloads. [Kakao Games](https://developer.android.com/stories/games/kakaogames-adaptability) and [NCSoft's Lineage W](https://developer.android.com/stories/games/lineagew-adpf) document adaptive quality changes. [Netmarble](https://developer.android.com/android-performance-analyzer/case-study/netmarble-perf-analyzer) describes side-by-side GPU trace analysis. The distances and timing thresholds here are specific to this island. Free Fire and PUBG Mobile have private implementations.
