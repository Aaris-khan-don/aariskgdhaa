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

The Editor returned zero render counters even for nonempty images. These counts exclude terrain and other objects. Occlusion, batching, extra passes and animated foliage can affect the final result. Actual draw calls, power and FPS require a device capture.

To repeat, use a disposable project with Git LFS hydrated. Copy `Tools/Validation/AarisIslandRenderProbe.cs` into `Assets/AarisWorld/Editor`. Set `AARIS_RENDER_PROBE_OUT` to a fresh directory and launch Unity with `-batchmode -force-glcore -projectPath <copy> -executeMethod AarisIslandRenderProbe.Run` on a graphical display. Inspect the six images and the `ISLAND_PROBE` lines. The test modifies temporary scene settings and exits on its own.

## Verification and field comparison

Run `Tools/Validation/run_mobile_diagnostics_csharp.py` and `Tools/Validation/run_streaming_admission_csharp.py` with Mono or set `AARIS_UNITY_EDITOR_DATA` to the Editor Data directory. The fixtures exercise the production decisions, including pause, recovery, zoom, immediate entry, double claims and long stalls. Unity Editor checks use `Aaris.MapReview.Editor.AarisMobileDiagnosticsQA.Verify`, `AarisMobileHitchCaptureQA.Run` and `AarisFullSceneCombatSoak.Run` from the same namespace. The last two own their exit. Use the compact HUD and 180 seconds for the full scene.

For the next authorized phone comparison, use the same display mode, starting temperature, loadout and route on both revisions. Hold three fingers for 1.2 seconds, select **20 min** and allow the 20-second warmup. Include landing, driving across districts, a camera turn toward buildings, a scoped fight and a warm repeat. Compare p95/p99, the longest run of intervals at least 250 ms, 500/1,000 ms counts, GC, thermal status, CPU/GPU timing and the rate of stalls coinciding with streaming. The report splits positive draw samples above and below the 100 ms threshold and shows sample counts. Missing counters appear as `n/a`. Use a device trace to distinguish GPU work, CPU catch-up and asset integration. A simultaneous streaming event alone cannot establish causation.

## Public engineering references

[Unity draw submission and batching](https://docs.unity3d.com/6000.0/Documentation/Manual/optimizing-draw-calls.html) and [Renderer.forceRenderingOff](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Renderer-forceRenderingOff.html) inform the separate rendering override. [Android Frame Pacing](https://developer.android.com/games/sdk/frame-pacing) and [Thermal API](https://developer.android.com/games/optimize/adpf/thermal) describe pacing and sustainable workloads. [Kakao Games](https://developer.android.com/stories/games/kakaogames-adaptability) and [NCSoft's Lineage W](https://developer.android.com/stories/games/lineagew-adpf) document adaptive quality changes. [Netmarble](https://developer.android.com/android-performance-analyzer/case-study/netmarble-perf-analyzer) describes side-by-side GPU trace analysis. The distances and timing thresholds here are specific to this island. Free Fire and PUBG Mobile have private implementations.
