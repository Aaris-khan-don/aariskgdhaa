# Android match loading and residency audit

Target hardware is Snapdragon 680 with Adreno 610 and 4 GB RAM. This audit
uses the canonical Unity 6000.3.26f1 / URP 17.3 project and the selected
Codespace. There is no handset capture for the reported launch hang,
multi-second stall or mid-match exit. Android exit history, logcat and a
frame trace are required to classify those incidents.

| Source finding | Change |
| --- | --- |
| The player opened the persistent 2 km island directly. Its first scene binds four native TerrainData assets, each about 54 MB serialized, plus terrain renderers, collision and match scripts. Those file sizes do not measure process RAM. | The launch scene presents the lobby. START retires the preview, draws a loading frame and requests the island asynchronously with the Adreno 610 integration budget. Returning to the lobby retires the previous island before another match can begin. |
| During aircraft setup the district loader could see the saved walking spawn as the player's current position. Speculatively loaded cells were also marked urgent at visual handoff. | Wait for the aircraft to establish the actual position, defer speculative loads during high flight or recent OS memory pressure, and evaluate each loaded cell's actual distance at handoff. Required district detail still takes priority. |
| Proactive reclamation called Android's `ActivityManager.getMemoryInfo` from Unity Update. Slow service responses could block the frame that requested them. | Sample on one attached worker after a real district retirement. A completed fresh sample can suppress speculative district prefetch and allow the existing quiet-frame reclaim. Critical Unity low-memory handling remains immediate. |
| The small offscreen shader warmup camera could also draw world geometry from its default culling mask. | Run warmup after world entry with an isolated mesh layer and a camera without shadows, depth copies, opaque copies or post-processing. |
| A successful async rival prewarm could leave detached Avatar or FBX clip fallbacks for the first native rig setup. | Finish those original fallbacks in admitted frames before spawning rivals. The match still uses the same prefab and clip preference and 100 logical rival slots. |

The 13 built detail scenes, distant silhouettes, terrain and collision data
keep their existing ownership. Terrain and collider registration stay in the
persistent island; that scene still has a native integration step. The
stored 50 Hz physics step, six-step Android catch-up cap and sliced collider
index stay in effect. Saved URP uses the SRP Batcher, render scale 1.0 and
the depth and opaque textures used by water. The saved world disables
adaptive render scaling. Existing material instancing and foliage mip
coverage, textures, vegetation density and lighting are retained. Unity's
Frame Debugger can establish which draws actually instance on a specific
player backend.

## Lobby checks

The hangar is an original generated backdrop in `Assets/Resources/AarisRunway.jpg`. Its single unlit pass draws behind the 3D character. The idle preview uses the same local hero and tailoring as gameplay. Only the preview retains the alternate UV buffer. The two arrows update `aaris.hero.outfit.v1` in PlayerPrefs. Starting a match or pausing the app flushes pending changes.

The load bar follows Unity's island scene progress. **Preparing flight** uses a moving indicator while the aircraft is being prepared. If the scene cannot be queued or completes without leaving the launch scene, use **Retry** or **Back to lobby**. The game never starts a second scene request while the first is pending.

During play, **Back** or **Esc** closes an open map, bag or confirmation. With those closed it opens **Leave match?** once flight controls are ready. After landing the map also has a **Leave match** button. **Keep playing** dismisses the prompt. The simulation, automatic ejection and emergency parachute deployment continue while the prompt owns input. **Leave** returns to the lobby without recording a defeat. The result button accepts taps once the reveal finishes.

Run `Aaris.MapReview.Editor.AarisLobbyQA.Run` in a dedicated graphics-enabled batch Editor with `AARIS_TACTICAL_QA_DIR` pointing to a fresh directory under `/tmp`. Omit `-quit` as the probe exits after Play Mode. It checks the four rendered outfits, the sunset, button raycasts, interrupted drags, wrapping, duplicate Start callbacks, the equipped jacket, and restored audio and time. The default run simulates a victory and tests early and duplicate return callbacks.

| Optional Editor setting | Coverage |
| --- | --- |
| `AARIS_LOBBY_LOOK=0` through `3` | Select the outfit for the round trip. The default is 1. |
| `AARIS_COMPACT_HUD_QA=1` and `AARIS_MAP_HUD_WIDE=1` | Use a 1600×720 Game View instead of 1280×720. |
| `AARIS_LOBBY_EXIT_VIA_MAP=1` | Press Eject and Open, land on a temporary collider, check both three-digit scores, cancel departure, then confirm through the map. |
| `AARIS_LOBBY_EXIT_IN_FLIGHT=1` | Request a return under canopy via the Back handler and press the confirmation button. This takes precedence over the map route. |

The tactical acceptance suite also exercises held Eject touches, competing fingers, backgrounding with a prompt open and rejected callbacks. Use `AARIS_MAP_HUD_QA=1`, `AARIS_MAP_HUD_ONLY=1`, `AARIS_MOBILE_HUD_QA=1` and `AARIS_COMPACT_HUD_QA=0` for a three-match run that exits through the map in the last round. Editor pointer events and calls to the Back handler do not verify Android gesture delivery.

For software OpenGL, `AARIS_LOBBY_SKIP_ISLAND_DRAW=1` masks the world camera only during the match portion of this Editor test. The lobby still renders and the actual scene, match components and result UI run. This mode gives no evidence of island rendering or phone frame time.

## Device follow-up

Capture an interleaved cold launch, landing, fast camera pan, vehicle
traversal and return to the lobby on the target phone. Pair `AARIS_BOOT_WORLD_LOAD_BEGIN`
and `AARIS_BOOT_WORLD_AWAKE` in logcat with the existing
`AarisDiagnostics/current.jsonl`, Android process-exit reasons, a live
PSS sample and a CPU/GPU trace. The startup markers time the interval until
world Awake; they do not report GPU time. Compare the same route and
thermal conditions across builds. A steady 30 FPS leaves 33.3 ms per
frame on this device profile. Inspect p95/p99, long-frame counts and OS
termination reasons alongside average FPS.

- [Unity 6 async loading and integration priority](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Application-backgroundLoadingPriority.html)
- [Unity mipmap streaming](https://docs.unity3d.com/6000.0/Documentation/Manual/TextureStreaming.html)
- [Android process exit diagnosis](https://developer.android.com/games/engines/unity/unity-anrs)
- [PUBG Mobile engine performance talk](https://www.gdcvault.com/play/1029294/LIGHTSPEED-STUDIOS-Developer-Summit-PUBG)
