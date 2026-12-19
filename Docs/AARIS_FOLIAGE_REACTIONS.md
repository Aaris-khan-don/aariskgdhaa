# Natural and combat foliage reactions

This change adds bounded, camera-local falling leaves and a shared tree response
to the existing native forest. It reuses the current wind clock, source leaf
textures, mobile loading gate, combat hit results and audio voice pool.

Cloudflare is the development transport. Leaf rendering and animation run in the
Unity client; this change does not move rendering or physics to a server.

## Behavior

| Event | Behavior |
| --- | --- |
| Ordinary wind | Gusts stagger releases from real tree anchors. Trees within 14 m can shed on all sides of the camera. The search extends to 28 m in front. Up to 10 pool slots can belong to wind. Calm intervals between gusts can release a single leaf while wind is active. |
| Explosion | Two bounded shared shock events rotate nearby tree geometry. Weighted nearby anchors reserve both an outward-kick stage and a delayed recoil stage. Wave arrival uses the same distance convention for tree motion and shedding. |
| Bullet | Only the final physical weapon hit is considered. Tree ancestry or a restricted native Terrain-tree hit test is required; nearby walls do not become trees. A shotgun round admits at most one foliage hit event. |
| Flight | Heavy, broad and curled motion profiles combine a decaying impulse, horizontal flutter and bounded tumble. A change in wind retargets drift while preserving the current position and velocity. |
| Contact | A bounded release-time planner accepts supported native terrain, rejects holes and obstructions, and stores the contact point and normal. Landed leaves stop translating and settle onto that stored plane before fading. |
| Audio | Successful releases add a brief local rustle. The air and rustle loops fade independently and check for interrupted playback twice a second during active play. |

An airborne or reserved leaf is never replaced to make room for another effect.
Expired, safely faded or unseen resting leaves can be reused. Saturation reduces
cosmetic density instead of interrupting an existing flight.

## Runtime budget

- One pool of **32 quads / 64 triangles**, shared by wind, bullets and explosions.
- Ten fixed `float4[32]` shader arrays hold **5,120 bytes of shader parameters**.
- Setup validates at most 768 cells and 256 anchors per step, then builds up to four renderers per frame.
- At most **two release-planning attempts per frame**, including failed attempts.
- At most **40 total physics queries per frame**, shared by exposure, obstacle and
  contact refinement. Budget exhaustion defers a reservation within a short
  deadline; it never expands the query limit.
- At most two source queries per frame. Each query examines at most 256 baked
  records and returns at most 64 candidates.
- Two concurrent tree-shock records. A full shock pool declines another cosmetic
  event rather than replacing an active response.
- The CPU advances live wind carry and moves the renderer bounds with the leaf.
  The carry array includes age and updates while leaves move. The other arrays
  update when a slot changes, including when the contact planner finds ground.

The existing renderer uses depth priming. The leaf shader therefore has matching
forward and depth passes, with identical motion and alpha clipping. One mesh is
not a promise of one draw across every camera and render pass. Small falling
leaves do not cast their own shadows. The two passes use the same single atlas
sample. Filtering stops at mip 2.5 and the cutout threshold falls as a pixel
covers more of a needle spray. To check visibility, render the same frame with
one airborne leaf enabled and hidden, then compare the pixels at its projection.
A nonzero release count alone cannot confirm visibility.

These are hard work limits, not handset timing measurements. There is no claim
of zero GPU/CPU cost, a guaranteed FPS gain, or a fixed percentage reduction in
power consumption.

## Foliage visibility

Each detached card uses the same visible size, aspect ratio and coverage in
the colour and depth passes. Below 12 projected square pixels it is culled.
From 12 to 24 square pixels the filtered silhouette fades in. This estimate
uses the card before tumble so each turn through an edge-on pose does not
toggle visibility. The physical size still governs contact.

For standing trees the mesh and billboard share a crown wave. Its amplitude
falls smoothly from 72 to 160 m. The horizontal atlas cap only contributes at
higher viewing elevations. The colour atlases preserve alpha coverage and
use trilinear filtering with species-specific bias. Live grass uses an upward
lighting frame on both sides of each blade. Dry seed heads retain their
warmer pigment and the root colour still blends toward the sampled ground.

### Repeatable camera checks

Run a graphics-enabled Editor in batch mode with a clean, disposable project
copy. Use the same graphics API and quality settings for both revisions.
Pass one of these methods to `-executeMethod` and use `-quit`.

| Method | Sampling |
| --- | --- |
| `Aaris.MapReview.Editor.AarisFoliageStabilityQA.Run` | Six trees near the camera, then 72, 125 and 210 m. Move the projection by one output pixel over eight intervals with the wind fixed. Inspect six detail models at four angles. |
| `Aaris.MapReview.Editor.AarisFoliageStabilityQA.RunWind` | Keep the camera fixed at each tree distance. Step the wind clock through 25 samples over 0.8 seconds. |

The `AARIS_FOLIAGE_STABILITY_READBACKS` log entry points to the first frame
of each sequence and `metrics.csv`. The tree level is a forced LOD. For ground
details the same column gives viewing angle in degrees. Counts accumulate per
sequence. An isolated pixel differs from its four direct neighbours, including
one-pixel holes. A reversal switches between foreground and background and
back again in three frames. Inspect these counts alongside total silhouette
coverage so that removing foliage cannot masquerade as an improvement.

The RGB means and dark count exclude blue background fringes. Divide
`dark` by `solid` for the fraction with all three channels below 55 on the
eight-bit readback. These measurements describe the controlled views.
Check the actual terrain, LOD transitions and frame pacing separately on a
phone.

## Main implementation files

| File | Responsibility |
| --- | --- |
| `Assets/AarisWorld/Scripts/AarisFallingLeaves.cs` | Pool, source selection, reservations, contact admission, lifecycle and event APIs. |
| `Assets/AarisWorld/Scripts/AarisLeafMotion.cs` | Shared trajectory contract, motion profiles, bounds and material buffers. |
| `Assets/AarisWorld/Scripts/AarisFoliageReactions.cs` | Fixed shock pool, signed recoil, travel delay and release-time inherited motion. |
| `Assets/AarisWorld/Scripts/AarisLeafSourceIndex.cs` | Validated immutable ARL1 index and bounded spatial queries. |
| `Assets/Resources/Shaders/AarisFallingLeaves.shader` | Forward/depth pass declarations. |
| `Assets/Resources/Shaders/AarisLeafMotion.hlsl` | Shared shader trajectory, orientation, contact and leaf lighting. |
| `Assets/TerrainDemoScene_URP/ShaderGraphs/CustomFunctions/AarisFoliageShock.hlsl` | Native SpeedTree shock deformation shared by its rendering passes. |
| `Assets/AarisWorld/Editor/AarisLeafSourceBaker.cs` | Offline native anchor and atlas bake; never saves the source scene. |

Existing `AarisMobileRuntime`, `AarisLandscapeWind`, `AarisMobileShaderResidency`,
`AarisAudioDirector`, `AarisOfflineFragGrenade` and `AarisEquippedGun` own the
integration points. Grenade damage, cover, hit markers and weapon hit resolution
remain authoritative. Foliage is optional presentation.

## Offline source bake

In a graphics-capable Unity 6000.3.26f1 Editor, run:

```text
Aaris/Foliage/Bake Falling Leaf Sources
```

The batch entry point is:

```text
Aaris.MapReview.Editor.AarisLeafSourceBaker.Build
```

It needs a valid Editor graphics device; do not use `-nographics` for this bake.
It reads supported native Terrain tree prototypes and their actual leaf-card
geometry, UVs, normals and instance transforms. It does not replace native
meshes, change their importers or invent canopy positions from a generic height.
Disconnected cards sharing a hinge are split by connected, position/UV-continuous
triangle edges. Each source therefore uses one component's centre and UV region.

Generated resources:

```text
Assets/Resources/Foliage/leaf_sources.bytes
Assets/Resources/Foliage/leaf_atlas.png
```

The 512 x 512 atlas contains up to 64 selected source-card regions, with padding,
RGB dilation, coverage-preserving mipmaps and Android ASTC 6x6 import settings.
The ARL1 header embeds the PNG SHA-256. `AarisLeafSourceBaker.Verify` validates
the pair, imported dimensions and parsed source counts.

The baker compares the prior generation before publication, keeps recovery data
under `/tmp`, and rolls both generated files and their metas back after ordinary
write/import failure. The two filesystem writes are not power-loss atomic.
An incomplete or mismatched prior generation requires reconciliation.

Rebake after changing supported tree placement, tree geometry or source leaf
materials. Missing/invalid resources disable this optional effect without
replacing the native forest.

## Validation

The standalone runners compile the production C# math/index using the existing
Unity Mono compiler and minimal test doubles. They do not launch Unity or an APK
build. Set `AARIS_UNITY_EDITOR_DATA` to the installed Editor's `Data` directory:

```text
python3 Tools/Validation/run_leaf_motion_csharp.py
python3 Tools/Validation/run_leaf_sources_csharp.py
python3 Tools/Validation/test_leaf_contact_prism.py
```

Observed source-level results on the connected machine:

- Leaf motion: 36,773 assertions.
- Shock/recoil/overlap: 22 assertions.
- Source-index parsing and bounded queries: 245 assertions.
- CPU versus extracted HLSL positions: 400 samples, maximum difference 0.00003 m.
- Extracted HLSL orientation: 1,200 cases, plus shared forward/depth contracts.
- Contact refinement: 196,000 capsule-containment points, nine floor-overlap
  fixtures and the production shared 40-query budget behavior.
- Existing weapon, grenade and tree-shadow contracts: 19 tests passed.

The HLSL arithmetic harness adapts production functions to C++; it is not a URP
or Android driver compiler. The contact-prism harness proves the enclosing
geometry and query limit, not native PhysX hit reporting. Native Editor and
device validation are separate evidence.

### Native Editor evidence

The complete bake and contact validation completed successfully in Unity
**6000.3.26f1**, with **zero C# compiler errors and zero shader errors**:

- 1,939 supported native trees and 7,756 real source anchors.
- 19 atlas regions and a 550,276-byte source index.
- Connectivity inspection found 2,508 components from 2,480 hinges; seven hinges
  contained disconnected components and were split instead of merged.
- Both leaf material passes activated successfully on **OpenGLCore**.
- All nine clear broad-leaf contact fixtures passed. A blocking wall and a real
  terrain hole were both rejected. These fixtures used at most 17 queries.
- On the authored scene, 31 of 32 sampled source paths were accepted and one was
  declined. No sample exhausted the budget; the maximum was 23 queries.

Run the same Editor checks with
`Aaris.MapReview.Editor.AarisLeafContactValidation.BakeAndValidate`, or use
`AarisLeafContactValidation.Validate` to validate an existing bake. The validator
uses actual Unity physics queries in Edit Mode, destroys its own fixtures and
preserves authored scenes. Only a pristine empty batch startup scene may be
temporarily replaced and restored to work around Unity's additive-scene guard.

This is desktop Editor evidence. It is not an Android driver test, a Play Mode
gameplay test, or a handset frame-time/thermal measurement. **No APK build was
run for this change.**

## Deliberate limits

- Baked sources cover supported painted Terrain trees under the native tree
  folder. Arbitrary standalone prefabs do not silently gain fabricated anchors.
- A source anchor is actual rest-pose leaf geometry. Shared shock displacement
  and velocity match the new tree response, but CPU code does not reconstruct
  every native per-instance SpeedTree wind or camera-facing-leaf transform.
- Native conifer source cards can contain needle sprays or small twigs. Their
  silhouettes are retained; the baker does not invent broad-leaf artwork for
  those trees. Empty pixels contain only nearby edge dilation, not unrelated
  source-atlas RGB.
- Contact planning supports cached native terrain. Roofs, terrain holes,
  unsupported steep/irregular patches, saturated hit buffers and unresolved
  obstructions decline the decorative leaf.
- The world contact plan is captured at release. This is not a simulation of
  subsequently moving platforms, doors, characters or destruction.
- The original tree card is not removed from the native instanced mesh. This is
  a sparse shedding illusion, not persistent botanical damage.
- A bounded contact planner still has a CPU cost at release. Device GPU/CPU
  timing, thermal behavior and visual review require representative Android
  testing. No such result is inferred from triangle count or source tests.
