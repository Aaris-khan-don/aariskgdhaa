# Vehicle and bike visual QA

The current visual-review roster is **Hatchback, SUV, GT, Utility, and Bike**. Use Unity **6000.3.26f1** with the project's **URP 17.3.0** package and the production-factory fixture in [AarisVehicleFleetVisualQA.cs](../../Assets/AarisWorld/Editor/AarisVehicleFleetVisualQA.cs).

**Final candidate:** `iteration-premium2` passed the native 57-image capture and the Android shader compilation gate. Manual comparison accepted the relative improvement in materials and lamp presentation. The models retain their existing stylized geometry and atlas detail; this is not a photorealism certification or a handset frame-rate result.

Bike remains **parked, non-rideable scenery**: 17 configured placements, at most three visible bikes, and four cached paint variants. The four cars retain their existing vehicle controls and physics.

## Final validation record

| Evidence | Final recorded result |
|---|---|
| Native capture | **PASS**, exit 0; **57 PNGs**, all five subjects completed |
| Production factories | All five factory-built; no fallback models |
| Car wheel contacts | Four contacts each for Hatchback, SUV, GT and Utility |
| Capture errors | Zero native errors, exceptions and asserts; empty error list |
| Settings restoration | `settingsRestored=true`; antialiasing 0 → 4 during initialization → 0 restored |
| Native graphics | OpenGLCore, software llvmpipe with LLVM 15 |
| Android compiler gate | **PASS**, exit 0; **34/34** successful combined programs for GLES3x/Vulkan |
| Compiler messages | Zero warnings, errors and native errors |
| Android capabilities | Both native compilers available; configured Android graphics API remained OpenGLES3 |
| Existing regression suite | **68/68 scripts passed**; production bike-material C# checks passed in desktop and Android configurations |

Current-machine output locations:

- Capture: `/tmp/aaris-vehicle-visual-20261204/iteration-premium2/`, containing `evidence.json`, `result.json`, `progress.json`, `Editor.log`, `source_hashes.json` and `source_status.txt`.
- Android gate: `/tmp/aaris-vehicle-visual-20261204/iteration-premium2/android/`, containing `android-shader-evidence.json`, `result.json`, `unity.log` and the compiled payload files.
- Source/C# regression run: `/tmp/aaris-vehicle-regression-premium2-20261204/`.

Manual review covered all five subjects' standard views, the GT active headlamp, SUV/Utility reversing lenses and bike headlamp. GT active-front used the authored `default` renderer's ClearLens slot 10; the capture verified that the other material slots and indexed paint-colour overrides remained unchanged. Editor-generated serialization drift in seven files, including both project settings files, was restored after the runs; `git diff --check` succeeded.

Earlier candidate evidence is retained separately: `iteration-premium1` completed PASS, exit 0, with 57 PNGs, `runtimeErrorCount=0`, and `settingsRestored=true`. Its evidence is `/tmp/aaris-vehicle-visual-20261204/iteration-premium1/evidence.json`, with `result.json` and `source_hashes.json` beside it. The first Android gate completed PASS with 34 combined programs, zero compiler warnings/messages/errors and zero native errors, with GLES3x and Vulkan compiler availability confirmed. Its evidence is `/tmp/aaris-android-support-6bc5fm6e/gate/android-shader-evidence.json`; the install/gate wrapper result is `/tmp/aaris-android-support-6bc5fm6e/result.json`. Those runs preceded the final material/lamp refinements; the table above records the completed premium2 rerun.

### Native SRP layout evidence

The final gate recorded the following raw results in each shader declaration's `srpBatcher` object. **The SRP diagnostic is inconclusive:** stock Lit selected a different Editor subshader, while both custom shaders returned an uninitialized result.

| Shader | Collected / active subshader | Native code read | Code and result | Native reason / detail | SetPass return |
|---|---|---|---|---|---|
| Universal Render Pipeline/Lit | 0 / 2 | false | −1 sentinel; `NOT_MEASURED` | Collected subshader 0 was not the active Editor subshader | true |
| Aaris/Mobile Subject Lit | 0 / 0 | true | 1; `not compatible` | `Not initialized ()` | true |
| Aaris/Mobile Automotive Lit | 0 / 0 | true | 1; `not compatible` | `Not initialized ()` | true |

The two `not compatible` labels are Unity's raw code-1 interpretation; their `Not initialized ()` reasons do not establish an actual layout failure or a fixed batching regression. The stock −1 value is the helper's unmeasured sentinel, not a native compatibility code. No shader-compatibility or batching-performance claim follows from this probe. Native code 0 would mean compatible under the [Unity 6000.3.26f1 Shader Inspector's semantics](https://github.com/Unity-Technologies/UnityCsReference/blob/6000.3.26f1/Editor/Mono/Inspector/ShaderInspector.cs); a nonzero code is accompanied by Unity's reason. It does not establish that a particular renderer uses the SRP Batcher, that its property blocks permit batching, or that an Android driver has executed the shader. A compatible layout is not a draw-count or performance measurement.

### Actual bike tyre geometry

The values below come from the Bike subject's `bikeTyreGround` records; both `measured` and `groundHit` were true. Values are from the rendered imported Tyre submesh's referenced vertices, transformed into world coordinates and split into front/rear by root-local Z. The diagnostic queries the studio floor collider directly; the bike's BoxCollider cannot supply the hit.

| Wheel | Vertices measured / floor hit | Unique indexed vertices | Lowest world Y (m) | Floor Y (m) | Signed vertical gap (mm) |
|---|---|---:|---:|---:|---:|
| Front | true / true | 480 | 0.0009994483552873135 | approximately 0 | +0.99945 |
| Rear | true / true | 480 | 0.0009994483552873135 | approximately 0 | +0.99945 |

Both signed distances were `0.0009994483552873135 m`, approximately 1 mm above the plane, consistent with the visual support offset. Signed gap is `1000 * groundDistance`: positive means the sampled tyre geometry is above the road, negative means penetration. If a read or floor hit is unavailable, report it as unmeasured with its detail. These static geometry values do not establish WheelCollider contact, suspension or driving behavior. They are recorded without moving the mesh or altering a photograph; a detached-looking shadow alone is not a tyre-height measurement.

## Native factory photographs

Run one Editor at a time in the existing project, after its required packages and Editor helpers have imported. Keep captures, logs and reports under `/tmp`. The fixture creates an unsaved studio scene and calls the production car and bike factories; it does not save scenes, materials, or project settings.

The staged helper returns to the Editor between subjects and views. **Do not pass `-quit`**: `Capture()` exits Unity itself after the final update, teardown and evidence write. It rejects `-quit`. A native graphics context is required, so do not use `-nographics`.

This command uses the verified local Unity Editor and a temporary Xvfb display with software OpenGL:

```bash
aaris_visual_out="$(mktemp -d /tmp/aaris-fleet-visual-XXXXXX)"
AARIS_FLEET_QA_DIR="$aaris_visual_out" \
  AARIS_FLEET_QA_LABEL=automotive-candidate \
  LIBGL_ALWAYS_SOFTWARE=1 \
  xvfb-run -a -s '-screen 0 1280x720x24' \
  /workspaces/Unity-Game-Aris/.git/aaris-runtime/editors/6000.3.26f1/Editor/Unity \
  -batchmode -force-glcore -projectPath /workspaces/Unity-Game-Aris \
  -executeMethod Aaris.MapReview.Editor.AarisVehicleFleetVisualQA.Capture \
  -logFile "$aaris_visual_out/unity.log"
```

The default output is **45 PNGs at 1280 × 720**: front, rear, side, low, paint, glass, wheel, headlight and taillight for each of the five subjects. `evidence.json` records the actual source assets, factory fallback checks, geometry/material inventory, paint selection, native graphics API/device, wheel contacts, image checks, native errors and restored settings. `progress.json` identifies the last subject, view and render/readback/encode phase reached. A process exit alone is not sufficient: inspect the final report, complete image set, Unity log and photographs.

The four cars use real production WheelColliders and a bounded native physics settle before photography. Four ground contacts establish contact in this fixture; they do not establish stationary velocity, handling quality, Play Mode contact registration, or gameplay spawn visibility. The photographs show parked lamp state. They do not exercise driving or braking inputs. Any optional forced active-lamp layout captures must be labeled as cosmetic diagnostics separately from the default 45 views.

For the optional active-lamp layout review, add **`AARIS_FLEET_QA_ACTIVE_LAMPS=1`** to the command's environment. The helper then requires **57 images: 45 standard views plus 12 forced-lens diagnostics**. Each car adds `active-front`, `active-brake` and `active-reverse`; Bike keeps its nine standard views. The extra images temporarily show the production active headlamp/brake materials and reverse-lens renderer, restoring material and renderer state after each view. GT active-front calls the production `SetHeadlampSurface(true)` path on the existing dedicated `AarisRoadGT_ClearLens` submesh, keeps the generic front overlay disabled, and checks that other material slots and indexed paint-colour overrides remain unchanged. Its cached and assigned material arrays are restored after capture. The report labels them as forced cosmetic layout evidence. They do not test driving/braking inputs, road-beam illumination or vehicle motion.

The studio disables depth priming only on its live temporary renderer and restores the recorded state. It reports quality settings before initialization, after initialization and after restoration. Inspect the repository diff after an Editor run, especially after interruption: Unity import/serialization changes are separate from the helper's intended output. A native call blocked inside a graphics driver cannot be interrupted by the managed progress writer.

## Android shader compilation gate

Run [AarisVehicleFleetAndroidShaderQA.cs](../../Assets/AarisWorld/Editor/AarisVehicleFleetAndroidShaderQA.cs) alongside the capture helper after all five paint bindings and the three atlas masks are installed. This gate renders no screenshots and invokes neither a player build nor an APK workflow.

```bash
aaris_android_out="$(mktemp -d /tmp/aaris-fleet-android-shaders-XXXXXX)"
AARIS_FLEET_ANDROID_QA_DIR="$aaris_android_out" \
  AARIS_FLEET_REQUIRE_AUTOMOTIVE=1 \
  LIBGL_ALWAYS_SOFTWARE=1 \
  xvfb-run -a -s '-screen 0 1280x720x24' \
  /workspaces/Unity-Game-Aris/.git/aaris-runtime/editors/6000.3.26f1/Editor/Unity \
  -batchmode -force-glcore -projectPath /workspaces/Unity-Game-Aris \
  -executeMethod Aaris.MapReview.Editor.AarisVehicleFleetAndroidShaderQA.Run \
  -logFile "$aaris_android_out/unity.log"
```

The host graphics context lets production factories choose their real shaders. The gate explicitly compiles for `BuildTarget.Android` and **GLES3x/Vulkan**, without switching the active target or installing modules. Missing Android support, the required native compiler, or its version-matched availability API produces **BLOCKED**, exit 2. A compile/fixture failure exits 1; PASS exits 0.

With `AARIS_FLEET_REQUIRE_AUTOMOTIVE=1`, the gate requires actual `Aaris/Mobile Automotive Lit` bindings and the automotive keyword on all five subjects. GT and Bike use full paint coverage; Hatchback, SUV and Utility use G from their existing metallic maps. It records each real paint value, mask mode, map and reference luminance, including the car's indexed property block. It does not synthesize a successful material by changing its keywords.

The material inventory also reads each car Motor's cached headlamp/brake on and glass-off materials, plus its reverse-lens material, even when the parked lens renderer is disabled. Material and compiled-program records retain those field origins; shared keyword sets are still compiled once per target. Collection does not activate a renderer or change a material.

`android-shader-evidence.json` records declared/enabled keywords, pass/stage identity, source dependency hashes, compiler messages, capability probes and compiled payload hashes/byte counts. It also records the Editor graphics API and the native SRP layout result described above. The layout probe creates a temporary material, calls `SetPass(0)` with asynchronous compilation disabled, queries the actual active subshader, and destroys the material immediately. It submits no geometry and changes no production material. Native compatibility is report-only; the existing compiler/error gate remains unchanged. The small matrix covers actual material keyword sets, declared instancing/linear-fog exercises and automotive-off controls. It requires vertex and fragment stages plus successful, nonempty combined program output without compiler errors or native Error/Exception/Assert logs. Warnings remain in the report for review.

Unity's [6000.3 CompileVariant API](https://docs.unity.com/en-us/engine/6000.3/script-reference/unityeditor/shaderdata/pass/compilevariant) places all stages in the **Vertex** result for GLES3x and Vulkan; an independent Fragment request may succeed with empty bytes. The gate follows that contract. It does not prove all URP lighting/quality variants, APK stripping/retention, Android driver execution, or Snapdragon 680 / Adreno 610 frame time. Editor OpenGL rendering and Android-target shader compilation are separate evidence.

## Material scope, licensing and budget

The dedicated automotive shader keeps the shared subject shader unchanged. Paint uses a masked pigment and neutral analytic coat; the analytic sky/horizon/ground approximation does not reflect surrounding scene geometry. The mixed body atlases reuse G from the existing metallic-map fetch, preserving unmasked material roles. Glass, rubber and wheel materials remain separate cached bindings. Dedicated opaque glass and alloy/rim slots use the unchanged Subject Lit shader for its existing analytic reflection contribution; tyres retain their own mapped rubber route. The parked bike headlamp also uses the existing Subject Lit response without emission. The GT active headlamp swaps only its verified untextured ClearLens slot to the existing shared active material; it adds no geometry or material instance. The shader keeps the existing five pass roles and adds arithmetic and fragment derivatives, without adding a texture fetch, render pass, real-time probe, depth-texture dependency or bloom requirement. These source properties do not establish zero GPU cost.

All passes use the same extended `UnityPerMaterial` layout. The existing car property blocks retain their batching limitations. The added constants are per-material; they do not implement DOTS per-instance paint. Runtime automotive and map keywords use local `multi_compile` declarations, but this compile-only gate cannot prove final player stripping behavior.

The URP-derived input and pass code is covered by the **Unity Companion License**, with attribution in the generated source. It is not MIT code. The version-matched public counterpart is [Unity Graphics snapshot 557f6ac](https://github.com/Unity-Technologies/Graphics/tree/557f6ac22b948284f57ffae6a789751fd1f63620/Packages/com.unity.render-pipelines.universal/Shaders); the generated files were based on the installed URP 17.3 sources.

The approved catalog is `Assets/Resources/AarisVehicles/vehicle_catalog.json`, SHA-256 `df4586913b411deb15acf2a09eb67070f2c67b5e96753d9cb2d252ea34a44aa6`. The nearby-car cap remains 10. The approved four-car composition uses **Hatchback 4, SUV 5, GT 2 and Utility 2**, total 13. Reducing GT from its initial candidate weight of 4 keeps its configured share close to the previous eight-car catalog:

| Catalog composition | GT selection-weight share |
|---|---:|
| Previous eight-car catalog | 4/27 = 14.81% |
| Initial four-car candidate | 4/15 = 26.67% |
| Approved four-car weights | 2/13 = 15.38% |

The native parked-car inventories are Hatchback 18,484, SUV 19,885, GT 67,598 and Utility 18,384 triangles. Applying the two four-car weightings to those same inventories gives a nominal mean of **32,034.7 → 26,563.5 triangles per car**, approximately **17.1% lower than the initial four-car candidate**. This is a composition estimate, not measured spawn frequency, a comparison against the old eight-car geometry average, a maximum-scene guarantee, or an FPS result. The dense GT remains possible within the ten-car cap. No body-mesh distance LOD is added; existing lamp-detail culling only hides lamp details. Unchanged pass/texture counts do not establish unchanged GPU time.

Source checks, these Editor checks and an authorized source PR do not authorize an APK build. Preserve existing workflow triggers and omit build-trigger commit markers and manual APK dispatch/comment commands.

## Historical images: previous roster

The existing November 18, 2026 images below are retained as historical source-art/previous-roster records. They do not document the current four-car-plus-bike candidate or its material routing:

- [Previous imported source fleet](2026-11-18-imported-fleet.jpg)
- [Previous eight-car catalog scale](2026-11-18-eight-cars-actual-catalog-scale.jpg)
- [Previous GT source photograph](2026-11-18-road-gt-photo.jpg)
- [Previous GT chrome review](2026-11-18-road-gt-chrome-qa.jpg)

Dated historical notes in this directory keep their original scope. Use the staged factory method above for current fleet evidence; the former `AarisVehiclePhotoStudio.Capture` / `AARIS_VEHICLE_AUDIT_DIR` source-art command is not the current fleet procedure.
