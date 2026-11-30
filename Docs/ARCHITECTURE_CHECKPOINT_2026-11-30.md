# Architecture checkpoint — 30 November 2026

This is a progress checkpoint for the recovered, saved **v2 architecture candidate**. Phase 1 visual approval remains open. It records the current saved assets and verified checks without presenting the upgrade as finished.

## Saved world and planned expansion

- **83 existing residential roots** are preserved, with **50 single-storey and 33 two-storey homes** across the saved district scenes.
- The authored houses have open doorways and window frames, usable floors, varied roof and façade silhouettes, and exterior or interior stair routes with smooth ramp collision. Door panels and closed glazing are excluded from these authored house recipes.
- **16 residential expansion prefabs** are baked: **10 single-storey and 6 two-storey**. Together with **5 existing tower roles**, these configure **21 planned runtime sites**.
- The 83 saved homes and the 16 planned runtime homes are separate populations. The 21-site runtime placement has **not yet been verified in Play Mode**.
- Runtime placement includes authored road, garage-apron and vehicle-point exclusion checks. Their actual placement outcomes and gameplay clearance still need the normal-startup Play check.
- The saved world retains the main scene and **13 detail scenes**, including the separately named ForestLookout detail scene.

## Recovered scene identity before commit formatting

On 30 November, all 14 scene files matched the actual 29 November r03 capture receipt before and after the source/asset-graph validation run. The combined source fingerprint is:

```text
831c4d86a8e1ada6b726171b6ceb000c9d575b905c33c8c7c09c66f4edc8e079
```

The checks left those 14 scene files byte-for-byte unchanged. The saved scene identity is stronger evidence of continuity than a source revision or a generated mesh name alone.

## Validation executed on 30 November

The five reviewed validation-file repairs were recovered with their exact frozen hashes. Installation required every original file hash to match, preserved backups, replaced the files atomically, and verified the installed hashes.

| Check | Actual result |
|---|---:|
| Rival distance, combat range, scheduler, visibility and camera suites | 32/32 tests passed |
| Compiled bounded-collider production-method fixture | 3,375 checks passed |
| Compiled runtime-native-work production-method fixture | 618,099 checks passed |
| Native district partition source/asset contracts | 4/4 tests passed |
| ForestLookout partition contracts | 5/5 tests passed |
| Additive chunk streaming contract | Passed |
| World partition readiness audit | Completed, exit 0 |
| Android native chunk build-manifest contracts | 4/4 tests passed |

Both C# fixtures compiled and executed with the installed Unity package's Mono toolchain. Their controlled cover provider tests architectural dispatch, aperture-versus-solid decisions and conservative fallback. The original exhaustive comparisons, 12,000-sample activation/hysteresis coverage and stationary-ring checks remain intact. These are production-method fixture results, with Unity geometry and physics covered separately.

The readiness audit's `DIRECT_DISTRICT_MOVE=BLOCKED` preserves the safeguard against moving authoritative collider roots that have incoming references. The dedicated native partition contracts above passed.

Persistent private backups, receipts and logs are under `.git/aaris-world-recovery/20261130-validation/`, including `install-receipt.json`, `test-receipt.json` and `asset-graph-receipt.json`.

## Historical native Unity evidence

The **29 November saved-v2-mesh traversal run reported 3,117 checks and zero failures**. That is historical native Unity traversal evidence for the saved candidate. It is separate from the Python and compiled C# checks executed on 30 November.

The actual r03 Unity photographs remain evidence of the v2 appearance. They were reviewed as input for further correction, not as final Phase 1 art approval.

On 30 November, a fresh native Unity capture of the timber cabin and two-storey detached house completed **2/2 frames** at 01:34:36 UTC. Both original PNG hashes matched the completed report. The capture recorded zero invalid frames, zero observed C# or shader errors, stable preview settings, unchanged source scenes and restored scene state. Its source fingerprint matched the r03 fingerprint above. Root and the art critic inspected both originals and confirmed the saved v2 appearance; this was recovery confirmation, not a new art pass. The cold-start Editor script compilation also completed successfully.

These fresh camera angles were planned from current bounds, so they are confirmation views rather than exact Before camera repeats. The report retains the original eleven matched Before/After pairs and four partial stair views separately.

A screenshot capture with zero logged errors establishes the result for that capture window. It does not certify every Android/GLES shader variant, a complete Android build, or target-device performance.

## Source v3 ambient visibility is present, but not applied to saved assets

The source includes an Editor-only ambient-visibility bake that writes visual vertex alpha, and a shader that applies that value to ambient lighting. A v3 preview does not migrate saved assets.

**No v3 reauthoring of the saved houses or expansion prefabs is claimed here.** The v2 generator wrote alpha 1; that input gives the new shader a neutral ambient-visibility multiplier. Source installation alone therefore does not establish a v3 visual improvement. A fresh authoring run and matched native images are required to assess it.

## Remaining work

- **Phase 1 appearance:** improve and review flat interior fill, grey-looking opening views, ceiling/wall shadow bands and house grounding. The available images do not yet justify final art approval.
- **Runtime world:** verify all 21 planned sites in normal Play startup, including terrain support, road and vehicle clearance, collider registration, and actual bot entry/stair/window behaviour.
- **Rendering and delivery:** finish the applicable shader-target audit and build validation; any occlusion or additional grounding bake needs its own completed evidence.
- **Target device:** Snapdragon 680 / Adreno 610 phones with 4–6 GB RAM have not been profiled for this candidate. Frame rate, memory, thermal behaviour and allocation claims remain unmeasured on that hardware.
- **Phase 2 character:** posture, spine/feet support, crouch/prone review and the proposed long-coat outfit remain untouched.

## Whitespace-only preparation for the Git checkpoint

The unchanged Git whitespace gate identified 1,481 trailing-space diagnostics across 438 selected Unity YAML files. Only those diagnosed lines were normalized, and only where the value after the approved key was empty. Indentation, keys, values, Unity tags, object IDs, GUIDs, line endings, code and mesh data were preserved. Exact reverse reconstruction verified every original byte stream. The same Git whitespace gate then passed.

This includes 166 empty `m_Name` lines in Main, so the final raw scene-file fingerprint legitimately differs from the photographed pre-format scene:

```text
413ac8ccbe96a16fea66620770070d23c1a089feb92f760cd0c776fe1e19b3bc
```

The native capture reports were not rewritten. The separate private `empty-scalar-format-receipt.json` retains each original/final file hash, the precise line/key changes, both scene-fingerprint maps and the reverse-reconstruction result. All 21 unrelated tracked files remained byte-for-byte unchanged and are excluded from this checkpoint. The selected final source/assets were rechecked against their updated manifest before commit.
