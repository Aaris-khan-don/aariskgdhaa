# Environment realism review

Review date: 2026-12-05. Project: aaris, Unity 6000.3.26f1. Saved world: four native terrain tiles spanning 2 × 2 km. Target device class: Snapdragon 680 / Adreno 610.

**Review status:** Accepted for the reviewed terrain, foliage, ground-surface and modest house-base changes, within the evidence limits below. Native asset and shader gates and matched visual reviews are complete. Exact-checkout publication preflight and actual PR-head CI remain publication steps; no future commit or check result is claimed.

**Base revision:** `a7beafa4d8397936ff44e4d3561e2763be67746f`.

**Reviewed final file snapshot and publication scope:** 159 explicit publication paths, including `Docs/ENVIRONMENT_REALISM_REVIEW.md`. The other 158 file hashes were observed in the existing checkout at `2026-12-05T08:52:38.590792+00:00`. Their canonical file-map SHA256 is `961879be1663321e2ca5f47aeb5e3f77eddca66f11afa47a5333f39cef3fc146`; the exact inventory JSON SHA256 is `bb784cb1d13871668e4300ee70ad8583dc04a6bdb00b3d35551fd485daff73e3`. Every resolved reviewed template pin matched, with the previously pending Wall entry now bound to the normalized enabled material. The ten original user paths remain excluded from publication and separately protected. The restrained house-base treatment is accepted following the final input audit, architecture compiler gate and three matched house views.

The file-snapshot fingerprint covers the exact reviewed repository file hashes, excluding this new document. The document is hashed separately in the publication manifest. This identifies the reviewed bytes before a commit exists without making the document depend on its own hash. The future PR head, CI results and merge commit belong to the live PR publication record.

This work addresses repeated ground coverage, abrupt road and foundation-pad edges, stale distant-building shading, foliage illumination, and exposed tree-base rims. The initial authoring pass is recorded separately from the resumed, saved steep-soil pass. That follow-up passed native readback on all four tiles and was accepted in seven matched views. The fresh foliage gate passed all 128 native programs against an unchanged 596-file source snapshot. The final file inventory reconciled the current saved assets; publication must recheck those bindings. The separate house-base treatment passed its native gates and was accepted in three matched views for modest lower-wall grounding. Device performance remains unmeasured.

## Terrain and ground surfaces

The initial terrain-cohesion pass bakes broad grass and soil variation into existing TerrainData control textures. Integer weight transfers stay within existing RGBA groups, protect road and building footprints, and feather into unchanged tile edges. Earlier native clone round-trips and saved readback reproduced the candidate bytes exactly. Layer order, packed-group mass, and occupancy were preserved. Existing rock coverage was retained; this pass introduced no extra terrain layers, geometry, triplanar samples, or per-frame terrain updates.

That initial broad pass changed **13,948,342 control pixels across four tiles**. This is its historical operation count, not a total for all subsequent edits. A pixel affected again by the resumed work must not be counted as a second distinct pixel in a combined total.

The separate `steep-soil-v1` recipe is designed to move weight from the two observed grass roles into their existing shared-group soil role above an explicit slope threshold. It disables the earlier broad grass/moisture exchange and rock transfer. Its bounds, protected footprints, and tile edges are checked before native writes. The recipe changes terrain pigment weights; it does not change the terrain's planar texture projection.

**Steep-soil decision and saved result:** Accepted for the bounded steep-soil change. Native Preview and Apply each reported **717,273 changed control-map pixels**, all classified as soil transfers across four tiles. All four clone round-trips, saved native readbacks, and steep-soil scope checks passed. Apply and the following seven captures completed in the same finite run with normal process exit, no C# or launch errors, and unchanged source snapshots. This acceptance does not certify every terrain feature or eliminate planar texture stretching.

Preview and Apply used the same source fingerprint (`a755b033df461fda9b4ee1f947e173028bce3c4746d140e5b8bb9f50a1771a81`) and candidate fingerprint (`010535251d23df7a9ab2002b2d311719109b41b41d3fa9e836a3596a3f8c0ac3`). The inspected pre-Apply terrain is the baseline for this separate recipe. The saved operation counts below must not be added to the initial broad-pass count and described as distinct pixels.

| Terrain tile | Saved soil-transfer pixels | Native saved SHA256 |
|---|---:|---|
| Terrain_1_1 | 269,675 | `a375256f517be5cab0597544cfb253cd4fe0939f054356e19c3c741cdab1b7b9` |
| Terrain_1_2 | 24,899 | `ce3c4ca429ad94e1256d4777af799a21b2a42c40df79bd107091e7c5ea67127e` |
| Terrain_2_1 | 350,088 | `b87c2f4a909ba2ba29f2dc39794f4408be99dbfb8b5cc15e95b1b54b5f6c05d2` |
| Terrain_2_2 | 72,611 | `2761beda758e7f6ba54ab8663139cafcc041217dcb2b82f41a2b7e535d73ec11` |

The native Apply receipt SHA256 is `133b55d16088d05cbfc8e0347aa1857c8ec67c2d17dbb7b4cb951a33ee954d97`; its finite batch receipt SHA256 is `56eb3a02df87f7ac38670cc11229c7ce8293ea3cb10a9c269ff4cba3376d7bb5`. The preserved nonpaint invariants include terrain heights and holes, tree/detail data, layer/prototype identities and packed-group mass. Metadata hashes remained unchanged. The final publication gate must match these four saved hashes against the actual checkout and recheck the remaining retained ground, HLOD and wind assets.

`AarisGroundedSurfaceBaker` adds UV1 coordinates/dimensions and Color32 ground pigment to referenced road and pad meshes. Two shared asphalt and concrete materials use that metadata for grain, subtle wheel wear, and irregular soil-colored edges. Terrain pigment is sampled in linear color space during authoring. The shader retains URP lighting, shadows, fog, instancing, and depth passes. The earlier verified implementation added no decal renderers, transparent edge layer, or per-frame terrain sampling.

## Buildings and distant representations

The earlier pass strengthened the existing plaster material's normal detail and saturation. `AarisArchitectureHlodRefresh` synchronized distant proxies with current source shading: 16 groups received referenced RGB updates, and six cabin groups routed 48 existing floor triangles from Trim to the already assigned Timber material. Removing unused vertices reduced their vertex payload. Indexed positions, winding, normals, tangents, UVs, and colors were compared with the current source in all 22 groups; compacted raw vertex layouts differ.

Window recesses and roof overhangs were already present before this pass. They are not new geometry delivered by these changes.

**House-base treatment decision:** Accepted at `_BaseWeathering = 0.18` for restrained lower-wall darkening and a slightly warmer ground transition. The root and independent reviewers accepted the three matched house views: normal street shading, a gradual wall-base transition without a hard stripe, and preserved interior readability. The broad facade and concrete apron remain simple. Existing opening frames, window recesses, porch and roof structures are unchanged.

**House-base treatment scope and native evidence:** The shader adds a default-zero weathering scalar using the existing sampled wall texture and physical-height UVs. The authored Wall material enables it at 0.18. This change adds no geometry, texture sample, material slot, renderer or render pass. The post-normalization native input audit and all 340 explicit Android architecture programs passed against the final material and unchanged source snapshot. The completed matched comparison supports the modest lower-wall change; it does not establish a comprehensive facade transformation.

The reviewed source candidate adds a default-zero base-weathering scalar using existing wall texture data and physical-height UVs. Its corrected native geometry inspection reported **83 houses, 288 source renderers, 310 Wall renderers, 22 HLOD groups and 922,584 eligible corners**. The fresh zero-strength inspection run `inspect0-20261205T083040.112657Z` completed successfully after the private launcher's timestamp parser was corrected. The earlier failed wrapper remains a failed historical attempt.

The first street capture showed an abnormally black house and was rejected as a visual baseline despite completing the generic capture checks. A cold repeat with unchanged repository source, camera and capture profile produced a normal street view. The root reviewer accepted that exterior pair together with the separately captured interior as the pre-enable baseline. The original black frame remains excluded; its cause was not diagnosed. These baseline images establish no post-treatment benefit.

Native material enable set `_BaseWeathering` to 0.18 and exited normally. Its private wrapper nevertheless failed because Unity also inserted one trailing space on the empty `m_LockedProperties` line. The original failed result remains immutable at SHA256 `d2023cca12ae7c9c5f4967455d92c6103f3e6e8c602df30efeaf0c9bd8a259be`; the successful native operation's original receipt remains `82b24d6039f1b2777d261ffd4925b141578050158969134acaa12bf261f1247b`. A separately recorded operation removed only that one serialization space, preserving the original receipt, backup, raw enabled bytes, material metadata, non-Wall materials and source snapshot. Its genuine reconciliation record SHA256 is `845717a547c46444e471db67a55f67f99130d264887b34bb77bfa37a52de4d31`.

The resulting Wall material SHA256 is `0a69d9b151d7cc52c36bcea829733f42b31b4bfedb308e8693742db71e657c5f`. Removing its one literal `_BaseWeathering: 0.18` line reproduces the original material byte-for-byte. This reconciliation does not relabel the failed wrapper as passed.

Fresh post-normalization inspection `inspect18-20261205T085126.779177Z` passed in 25.074 seconds with exit 0, no timeout, no observed C# or launch errors, unchanged source/material bytes and restored scene state. It again audited **83 houses, 288 source renderers, 310 Wall renderers, 22 HLOD groups and 922,584 eligible corners** at enabled strength 0.18. Launcher result SHA256: `80ccc86aca530d7ff5fba40a9987c1900d0fe39b74618868872857fc402f68ba`; native inspection SHA256: `c6990fbfc11b3136f780b92f831f2fd10325cec40fc486b6e8ac2a9fcec91cd5`; final inspection source fingerprint: `be3a4a2b00988d8611416b1e7493ad4affb7051eec380613b81a9cd5e9be0cab`.

The architecture compiler run `compile-20261205T085210.206437Z` passed all **340 native programs** with zero failed/unavailable programs, shader warnings or observed Unity errors. Asset and shader gates passed, covering 83 houses, five shared materials and eight shared textures. The launcher completed in 114.656 seconds with exit 0 and unchanged final source/material bytes. Its result SHA256 is `8381ee989ea57b231f0f12ae53a324d5df30f58cee43910a587c7f429f47f25a`; native report SHA256 is `fb986e187681717934635d5b232f30a8b757fa9bd41b08d6f8c8afdc59202e24`. This audit covers 170 explicit keyword permutations per compiler on Android GLES3x and Vulkan; Unity-injected stereo, DOTS and build stripping are outside its scope. The separate completed visual comparison accepted the three final house views as described below.

## Foliage and tree contact

The earlier SpeedTree change narrowed the transmission sun lobe and strengthened canopy-AO attenuation, reducing interior-card illumination while retaining exposed-leaf peaks. It added no samples, meshes, lights, or shadow casters.

The seating baker changed **165 selected tree Y positions** and synchronized **162 wind-index Y records**, preserving other instance fields. Native preview, four clone round-trips, unchanged safety limits, and exact saved readback passed in the earlier run. Its follow-up audit measured all **1,939 native trees**, with exposed sampled rims decreasing from **165 to zero** and sampled lower-bark air gaps remaining **zero**. Earlier matched downhill and side photos showed the worst exposed cut-bottom rim seated into the slope. The narrow AI bridge change preserves unrelated authored Y positions during individual tree edits.

The worst baseline rim gap was 3.623 m at Pine_B instance 1417 on a 59.29° slope; a native photo confirmed the exposed cut edge. These contact checks concern sampled LOD0 bark in rest pose. They do not establish contact for every triangle, wind frame, camera-facing deformation, billboard, or terrain LOD.

The fresh audit after the saved steep-soil pass again measured **all 1,939 trees**, with **zero unmeasured trees, zero sampled lower-bark air gaps, zero exposed sampled rims and zero hole pivots**. It reported unchanged source files and clean saved scenes. The current audit SHA256 is `80cfd61d9ab9acf4b8f8d03bd84403cabe45cad3edf99dda22e33e459b6f4a9b`. The soil pass writes only the four terrain control maps; its nonpaint invariants preserve the seated tree fields. The previously saved wind index remains a separately hash-bound asset in the final publication gate.

## Previously verified asset budgets

The following measurements belong to the earlier completed authoring pass. Retaining them as publication-revision claims requires the current asset reconciliation recorded below.

| Scope | Earlier verified result |
|---|---|
| Initial broad terrain pass | Four native tiles; 13,948,342 changed control pixels; exact candidate readback and packed-group byte sums preserved |
| Ground surfaces | 39 roads and 55 pads; 22,404 vertices and 33,152 triangles unchanged |
| Ground metadata | 448,080 additional vertex bytes; geometry, indices, bounds, other attributes, and mesh read flags preserved |
| HLOD vertices | 276,825 → 241,601 |
| HLOD vertex payload | 17,716,800 → 15,462,464 bytes |
| HLOD submission structure | 243,380 triangles and 118 material draw slots unchanged; existing bounds and material identities retained |
| Tree seating | 165 selected Y changes; 162 dependent wind-index Y records |

The earlier combined ground-metadata and HLOD vertex-payload change was a decrease of **1,806,256 bytes**, approximately 1.72 MiB. This measures serialized vertex payload and submission structure, not application RAM, GPU frame cost, or handset FPS.

The publication manifest pins the 94 ground meshes, 22 HLOD meshes and wind index to their retained saved-asset hashes, while the four TerrainData entries use the new soil-pass hashes above. Asphalt/concrete and the unchanged ground shader are separately pinned. The final 158-file checkout inventory reproduced all resolved hashes, establishing current applicability of the earlier geometry/binding measurements; the strict publication preflight rechecks them before staging. The soil operation adds no geometry or terrain layers. The house material treatment also passed its separate native and visual gates without adding geometry, texture samples or material draw slots.

## Native and source validation

| Check | Evidence and finalization requirement |
|---|---|
| Earlier source suites | All 23 checks passed with workflow-pinned Python 3.11 dependencies in the earlier run; retain their revision labels |
| Earlier targeted source checks | Five material/road/world checks and three nature checks passed in the earlier run |
| Current local source checks | The final native Editor runs compiled the installed C# and exercised source-bound foliage128, post-enable input inspection and architecture340. Their 596-file compiler source snapshots remained identical. The 23-script and eight targeted source-suite counts above retain their historical run labels; no new Python-suite execution is implied. |
| PR head and CI | Recorded in the live PR after the reviewed snapshot is committed and pushed. Required final-head checks must pass before merge; this precommit document does not claim a future CI result. |
| Grounded shader | Earlier 56 native GLES3/Vulkan programs passed with zero compiler warnings, errors, or unavailable programs. The retained resume inventory confirms shader SHA256 `3814fa7396f7d3152ec60ed24d43acd429b789ae9e65bbca67c0a5233d5f2a99`; final reuse requires this exact pin. |
| Ground CPU bindings | Earlier 94/94 annotated meshes had valid metadata. All 94 saved mesh bytes and the corresponding shader are pinned for final-inventory reconciliation; the soil pass changes neither. |
| SRP Batcher eligibility | Earlier native OpenGLCore Editor eligibility passed with compatibility code 0, compiled ForwardLit, and batching enabled; device batching remains unmeasured |
| Final foliage programs | Passed all 128 unique native programs in 79.492 seconds with exit 0: 16 programs for each GLES3x/Vulkan × ForwardLit/ShadowCaster/DepthOnly/DepthNormals combination. Zero failed or unavailable programs and zero shader compiler warnings. |
| Final Editor C# compilation | The same native Editor run completed with no observed C# or launch errors; its extracted C# warning list was empty. This describes that run's diagnostics, not every historical log or all possible project configurations. |
| Final architecture programs | All 340 native programs and asset gates passed against normalized enabled Wall `0a69d9...`, with zero shader failures/unavailable programs/warnings or observed Unity errors. Exact run/report bindings appear in the buildings section. |
| Reviewed source binding | All 596 source-file bytes remained unchanged across the final foliage run. Canonical source-map SHA256: `0e0680af5848b4a178f47f8b568fa46b5bef701212c6a3350c785b989979886f`. The strict publication preflight must reproduce this exact map from the final checkout. |
| Publication record | The base revision and reviewed file-snapshot fingerprint identify this precommit review. The created PR, actual head commit, final-head CI and supported merge outcome are recorded in the live PR after publication. |

The final foliage run `foliage-20261205T083711.124910Z` began at `2026-12-05T08:37:11.204425+00:00` and finished at `2026-12-05T08:38:30.697471+00:00`. Its launcher result SHA256 is `3fbc6571b3d3fd6666f941b9179920b1be409f75ca16ce332f7d3a1aa85feefa`; its native report SHA256 is `839dfcfff1fc408fefe32cc3bb877c5b65e17a00c597dea95419cbd81920f3c1`. The native report records `COMPILED=128 FAILED=0 UNAVAILABLE=0 WARNINGS=0` and `AARIS_SPEEDTREE_VARIANTS_PASS`.

This 596-file compiler source map is separate from the final publication file-map fingerprint, which also binds the saved native assets. The foliage result remains applicable only while the final source snapshot matches. This native shader check is separate from an Android player build and does not establish the separate architecture shader gate or handset performance. Existing unrelated historical C# warnings must not be relabeled as new diagnostics or erased by this run's empty warning list.

## Matched native images and findings

The earlier nine-view review comprised five world views, two worst-root contact views, and two house views. Those images remain historical evidence for their recorded source state. They must not be relabeled as captures of a later steep-soil or facade revision.

The finite resumed capture helper targets **seven views**: the five world views and two root views, using the recovered original camera plans. The original world and root capture profile is `software-reference-v1`: 960 × 540, one render to an sRGB single-sample target, HDR allowed, and preserved authored quality, lighting, and terrain settings. Wind remains unfrozen. House cameras use their separately matched plans.

The resumed baseline run `inspect-20261205T075457.996086Z` and saved follow-up `apply-20261205T081137.815603Z` each completed all seven requested frames. Native root/world reports and their original PNG hashes are bound by the respective batch receipts and retained byte-identical report copies. Both runs retained their source bytes, matched camera/profile settings and restored temporary state. The Apply run's result SHA256 is `8a0b101ddb213b19abbc6b14641aee8b0e2ec85699a7898365dce49b0fa9bcfb`; its world-report SHA256 is `38e4d36f909b249c0b5c9e9db3224d3ebaf81df3c91067ee3752eddca844f809` and root-report SHA256 is `d4286ed07b991257d7f01b64adac7b4c4d61960c5f0bbe0830c86621ab6c4e30`.

The root reviewer inspected all seven matched pairs, and an independent reviewer accepted the targeted soil iteration from the hash-verified contact sheet and close root images. The independent review SHA256 is `0bba851c0f2d173891a8f65e90c067a65eb2ec4621bf5d76ab08eb34127f3aa4`; it explicitly distinguishes viewed derivatives from the root's original-file checks.

| Matched view | Observed result |
|---|---|
| root-downhill | Bright directional grass streaks are reduced; muted soil grain is clearer and the root remains seated. |
| root-side | The bank beside the trunk has less bright grass contrast and more subdued soil variation; no new root gap or sharp paint edge was observed at this scale. |
| town-main-fallback | Before/after native PNG hashes are identical. |
| native-tree-leaf | Tree and sky structure remain stable; the ground change is small. Existing planar fronds remain visible. |
| native-tree-root | Before/after native PNG hashes are identical. |
| forest-field-wide | Overall terrain/tree layout is preserved; the pre-existing dark foreground wedge remains unresolved. |
| town-native-detail | Before/after native PNG hashes are identical. |

No new regression was observed in these seven views. The soil acceptance is limited to these cameras and this bounded paint change.

**House-view disposition:** Fresh matched exterior street, wall-detail and entry-interior images were captured before and after enabling the house-base scalar. The accepted pre-enable baseline is the cold exterior repeat plus the original interior capture; the earlier black street frame remains rejected and preserved. The final comparison uses all three new after frames at the normalized enabled Wall material, with matching camera plans and stable capture settings. The root and independent reviewers accept the modest lower-wall effect in these views.

The after-exterior run `after-exterior-20261205T085427.615457Z` completed both requested frames in 129.93 seconds with exit 0, no timeout and no C#/launch or native capture errors. It preserved the normalized Wall material, the 596-file source snapshot, scene state and capture settings. The exact camera-plan SHA256 `9ca4d3d68406fdeb13323172770e49aea6eb787fe4a24b5428c07c9abf502b5f` matches the accepted exterior baseline. Result SHA256: `35571d36f9a3f9bbe60efa9a9511207351171c8bb17d2ceb80c3a9d2232df1ba`; native report SHA256: `37d6e2baff7c41e4063db594e1f5262ec484698de83dd586babad3dc811aae56`. The after street and wall-detail PNG hashes are `5e851362f803a60c6014ee945a0df395296744ba14df296a0a44075a7e06d8c9` and `6e088ea6183628e9687257b1d87b12136c3a74983012f4801e0bf2465ae6b90d`. The completed root and independent visual reviews accepted both after-exterior images within the modest-treatment scope.

The after-interior run `after-interior-20261205T085706.128141Z` completed in 89.849 seconds with exit 0, no timeout and no C#/launch or native capture errors. It preserved final source/material bytes, scene state and capture settings. Its camera-plan SHA256 `eb3c87c171d26e75b6ba35bfe6b2ac99cf1f54b73b748bae96980280431a5940` matches the accepted interior baseline. Launcher result SHA256: `50851e6f7028546c6fcd46ec84e78f8f1bbd36f8c3d21f779147c75184869020`; native report SHA256: `d6859d6696ba524e2fb87cb4ecaa6c88659122163863aadeebc188afb63a7d1d`; final interior PNG SHA256: `806b2659eef158eca5be8fd6ba7a8cabed5613e8e4d9d34e45fc9925fa981339`.

The completed root review SHA256 is `a0b2f549bad263ccf5095c2c8d0fde409dfdcf8cb4c21c97f5906a0272dd5a87`. The independent review, completed at `2026-12-05T09:04:08.325400Z`, has SHA256 `d1a5d950555f3299adf97665b402a25456246eee027ac1f36a23c4c8f3b75715`. Both accept the modest wall-base increment. The independently viewed paired contact-sheet SHA256 is `59b443d0ce36dca86a0a1f41fa401af072252bdb87f2dd22de251741775f592d`. That review used 640-pixel-wide JPEG derivatives of the native 1280 × 720 frames; exact raw PNG/report identities were supplied by the root review and native archive verification, not independently reopened by the visual reviewer. The complete eight-run reference export has SHA256 `bb998696bc4157636e76dc9e8feb2fba9d51d4fc143a7cd5322f45d6d22127f8` and retains the failed original enable wrapper separately from the successful normalization and fresh gates.

| Matched house view | Accepted observation and limit |
|---|---|
| Street | Facade, gable, porch, frames and openings remain normally shaded. The change is subtle at this distance; the rejected black silhouette did not recur. |
| Wall detail | The lower wall shows restrained darker, slightly warmer shading with a gradual transition. Plaster grain and the wall-to-ground boundary remain readable; the broad facade is still simple. |
| Entry interior | Wall/floor separation, stair silhouette and outdoor openings remain distinguishable. No obvious new hard band, floor stain or loss of readability is visible; the room remains dim. |

These three cameras do not establish every building's appearance, all HLOD transition distances or all lighting conditions. Existing opening and roof geometry were preserved.

The accepted pre-enable baseline uses `before-exterior-20261205T084202.923629Z` and `before-interior-20261205T083427.440752Z`, at Wall material SHA256 `6d548875d9a17a83d35e17b6ea819273c8d99d15cc9af0d8d2cf8e66f6a40bd4`. The exterior result SHA256 is `c2c4b4c3efd0d93ac40bb1c0bd4255f175040c2ff7a51bacbc2edd7d6fb700d8`; its native report SHA256 is `8fe614009314ac56f8099f41a5e590d9d29bf5f6e6498a1cfa73e1721f179e63`. The interior result SHA256 is `be7e846d166e9d02ebd0713f02dc7d21e4c515a5b4d4dc5e0917bb678753ce39`; its native report SHA256 is `9a407ebddd34b4d2329841f963d9e1e63961d72ece3c15f7282ba2492873d7a6`.

The accepted street PNG hash is `a5adeaa72d7fefd7a291571b0a1a6a316948b2074cffb0db60b90de30241cd8c`. The wall-detail PNG remains byte-identical to the first attempt at `189883f48d84a92faa734e69cf2390b088a05adcd30d8ee31d1ab290a648cd29`; the interior PNG hash is `9e29f9964f2e2f409431284816d2c538b17253fb6f88827a8551e571ecb74504`. All three native frames are 1280 × 720. The reviewed contact sheet is a derivative of those exact images, not a replacement native capture. The independent baseline review SHA256 is `4301d535d00875eb1071fd8c8e42e3938063c06d3d359c07183525c4572116cc`; its scope explicitly covers the viewed derivative and preserves the original native identities without claiming direct raw-PNG review or any after-treatment acceptance.

The earlier street comparison showed soil fades at both apron verges and less prominent coarse grass repetition. Earlier plaster and foliage-lighting differences were modest. The new soil comparison reduces the color contrast of steep-bank streaks but retains the underlying planar texture projection.

**Remaining limitations in the accepted terrain images:** Directional UV stretch and coarse soil patterning remain on close steep surfaces; planar conifer fronds and relatively sparse canopy volume remain visible. The matched house review also confirms that broad facades and concrete aprons remain simple; the interior remains dim although its readability is preserved. A straight dark wedge/drop appearance in the lower-right foreground of `forest-field-wide` is visible before and after. Its cause is unresolved: camera/tile-bound analysis makes an ordinary four-tile join unlikely, but the retained evidence does not distinguish a saved local height feature from an internal LOD or shadow/render issue. It is excluded from broad whole-map quality claims. The paint bake preserves heights and holes; no speculative terrain or navigation change was made to hide this limitation.

llvmpipe images establish visible content. Image-validity checks establish that a frame was acquired; visual acceptance additionally requires inspecting the frame. Neither establishes performance on a phone.

## Reproduction and evidence boundaries

Reusable entry points are under `Aaris.MapReview.Editor` in a hydrated project with an idle Editor:

- Initial authoring: `AarisTerrainCohesionBaker.Inspect/Preview/Apply`, `AarisGroundedSurfaceBaker.Preview/Apply`, `AarisArchitectureHlodRefresh.Preview/Apply`, and `AarisTreeGroundContactBaker.Preview/Apply`. Review source/request/preview fingerprints and existing receipts before any Apply; an interrupted or completed Apply is not permission to repeat it.
- Separate steep-soil authoring: `AarisTerrainCohesionBaker.InspectSteepSoil/PreviewSteepSoil/ApplySteepSoil`, with its dedicated recipe request and evidence directory.
- Finite orchestration: `AarisArtUpgradeCommands.RunSteepSoilBatch`, with an explicit inspect, preview, or apply phase and normal process exit. Optional capture requires the original camera plans, the supported after/profile arguments, and a real graphics device.
- Native checks: `AarisGroundedSurfaceQA.Run/AuditBindings/AuditBatcherEligibility`, `AarisSpeedTreeVariantQA.RunAndroid`, `AarisArchitectureHlodAudit.Run`, and `AarisTreeGroundContactAudit.Run`.
- Images: `AarisEnvironmentVisualQA.Run` and `AarisTreeGroundContactVisualQA.CaptureAfter`, with the matched saved plans. House capture must follow its own reviewed flow.

Publication retains reusable implementation and QA while excluding temporary owned-close, pinned-apron, drawable, and canopy diagnostic code. Screenshots, raw logs, backups, and transport artifacts stay under `/tmp`.

No APK build is part of this change. Native shader success and asset invariants do not establish Android player compilation, 100-bot gameplay, handset FPS, thermals, or total RAM use. No device-performance result is claimed here.
