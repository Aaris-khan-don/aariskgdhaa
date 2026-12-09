# Aaris map, mobile HUD and gameplay audit

Baseline commit `a27f67da1cdacbefe048d0b95ee9daf8177a3da9`. The target is Unity 6000.3.26f1 and the saved 2 × 2 km offline island.

| Finding | Change |
| --- | --- |
| The rotating terrain radar had no full map or zone boundaries. Its edge glyphs used a separate range conversion that could put their artwork past the terrain circle. | Both views share an X/Z projection and one static terrain texture. Road centre lines and house landmarks come from the authored map layout. The minimap follows camera yaw and its arrow shows actor facing. The north-up overview accepts a waypoint tap. |
| At a low Editor frame rate, fixed rows per frame delayed terrain artwork after landing. The first ground HUD after a quick restart could show an empty terrain disc. | The terrain texture builds in elapsed-time slices with a row cap. Both map views reuse the completed texture across matches on the saved island. Every new match still creates its own markers and zone state. |
| The zone UI showed only a centre marker. | The blue boundary reads the director's current centre and radius. The white forecast reads the next safe circle. The local lens clips ring segments and the overview clips to the island rectangle. |
| Nearby rivals and parked vehicles had no tracked map markers. | The map samples the two existing close, sight-verified combat contacts and active, unoccupied nearby vehicles. Sound cues keep their existing expiry. Airdrop and waypoint markers use the same world mapping. The offline roster has no teammate markers. |
| The DRIVE touch area covered the right-hand weapon controls. Several tactical buttons also allowed the movement controller to claim the same touch as camera look. | DRIVE sits by the left thumb and EXIT remains on the right while seated. Gloo, grenade, medkit, map, bag and vehicle entry touches are captured by their UI. |
| The game had no bag overlay. There was no shared input transition for opening a panel. | The bag reads actual weapon slots, ammunition, health, protection and carried supplies. Opening either panel releases held pointers, buffered combat, ADS, healing and steering. Closing restores fresh input. |
| The main actions relied on silhouettes, the pickup label was abbreviated, and reload lacked a remaining-time display. | The buttons say FIRE, JUMP, CROUCH, LIE DOWN and SPRINT. The loot action says PICK UP. Reload shows tenths of a second while the real reload is in progress. |
| Enlarged captures exposed cropped stance labels, development controls over the compass and the HP plate touching Sprint at 20:9. | Touch captions have room for their full text. The compact HP plate clears Sprint and the sound strip, while the armor panel sits beside Sprint. During regular play the debug controls are available via F10 in development. |
| The medkit caption could miss a capacity-only change. Kills appeared in transient notifications, and protection was text-only. | Capacity changes refresh the medkit count. The match status includes the real kill tally. Helmet and armor show both durability and a proportional fill. |

## Validation

The Python HUD validator compares the runtime landmarks with the canonical layout and checks authored touch geometry across five safe-area configurations. Native Play Mode includes the map and bag checks when `AARIS_MAP_HUD_QA=1`. The overlay shader audit uses `Aaris.MapReview.Editor.AarisTacticalSystemsShaderQA.RunMobileOverlay` to exercise Android GLES3x and Vulkan clipping variants.

The visual verifier waits for new Editor shader variants to render and validates screenshot dimensions and pixels. Unity documents cyan as the Editor placeholder during asynchronous shader compilation. [Unity Editor shader compilation](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/EditorSettings-asyncShaderCompilation.html)

### Native evidence and limits

Runtime and QA revision `41dd5eb447bafb389fa10e0462e8970f4286616f`. The report update is documentation only.

| Verification | Result |
| --- | --- |
| Full Linux headless Play Mode | 308 checks passed across three matches and two production Play Again restarts. The run exercised terrain projection, zone and compass data, timed sounds, native loot and combat, medical and tactical input, AI, and match lifecycle. The acceptance harness reported no runtime errors or exceptions. |
| Focused Linux Play Mode | 90 checks passed. The player drove a real WheelCollider vehicle, released throttle while opening the map, stayed seated, and resumed driving after closing it. The third match had fresh input, audio and markers with the terrain texture already visible. |
| Linux GameView at 1280 × 720 and 1600 × 720 | 114 checks and 12 PNGs per aspect ratio. Both runs completed two Play Again transitions. The captures include running, firing in ADS, the shrinking zone, bag, 30/200 HP, driving, victory, elimination and the restarted HUD. Sprint clears the compact HP plate and the captions stay readable at both ratios. |
| Android overlay compilation in Unity 6000.3.26f1 | Four GLES3x and four Vulkan variants passed with zero shader warnings or errors. |
| Local layout and regression checks | Five safe-area configurations, including 16:9 and 20:9 cutout models, and all 59 Python scripts run from the mobile gameplay workflow passed. |
| GitHub Actions | All 12 workflows applicable to the PR passed. The branch-specific native gunplay workflow reported skipped. |

The Linux native evidence records the source revision and Unity version in each JSON report. The initial full-world software-rendered baseline stopped progressing during entry to Play Mode. The headless suite loads the saved island and runs its real gameplay, terrain colliders, AI and scene transitions. The rendered suite uses the same saved world in isolated presentation mode. The captures cover the actual HUD and selected gameplay subjects. Full-island raster coverage remains pending. In the supply pickup test, the rival approaches the live crate from a six-metre starting point with valid native terrain and clearance.

The HUD renders one 384 × 384 terrain texture through its UI mesh and uses fixed pools and cached labels. The minimap, reticle, ammo and speed have dedicated canvases or UI layers. The native profiler captured an active 45-second simulation with 100 spawned rivals. Ten thousand warmed sound publications allocated zero managed bytes. Those samples measure the Linux Editor and the named code path. Snapdragon 680 / Adreno 610 FPS, GPU frame time, draw calls, sustained GC and RAM, physical cutout behavior, and Android player rendering on both backends still need handset measurement. The Android shader result covers the production overlay pass. The Linux Editor also reported existing C# compiler warnings in unrelated runtime and QA scripts.

Captures and editor evidence remain under `/tmp/aaris-map-hud-audit/` on the selected Codespace in `headless-41dd5eb4`, `focused-41dd5eb4`, `visual-16x9-41dd5eb4`, `visual-20x9-41dd5eb4` and `shader-41dd5eb4`.
