# Settlement expansion — 2 km × 2 km offline world

**Implementation verified December 3, 2026.** the current plan contains **23 sites: 18 prebaked residential prefabs and five placements of the existing watchtower prefab**. Unity 6000.3.26f1 Play Mode verified all 23 placements, with 100 distinct rivals observed moving and zero runtime errors in the observed run. Handset frame rates require an Android device run.

## Saved houses and runtime additions

These are separate groups and must not be counted twice:

| Group | Houses | Single-storey | Two-storey | Where it exists |
| --- | ---: | ---: | ---: | --- |
| Existing houses upgraded in place | 83 | 50 | 33 | Saved native Main/detail-scene architecture |
| Residential expansion | 18 | 12 | 6 | Saved prefabs, instantiated during normal game startup |
| Watchtower expansion | 5 towers | — | — | Existing tower prefab, instantiated during startup |

The 83-house authoring preserves the existing residential roots, world poses, persistent collider identities and 13 detail-scene paths. The 18 expansion houses are additional sites, including two ForestCabin sites in woodland clearings. A complete successful startup would therefore contain 101 residential houses; the planned count alone does not prove that every addition was placed.

`Assets/Resources/AarisExpansion/WorldExpansionPlan.json` supplies the 23 site names, positions, yaw, footprint anchors and district references. They cover 12 of the 13 existing districts:

| District | Houses | Towers |
| --- | ---: | ---: |
| OldVillage | 3 | 0 |
| ValleySettlement | 4 | 0 |
| ClockTowerTown | 2 | 0 |
| CoastalHamlet | 2 | 0 |
| NorthernRidgeTown | 2 | 0 |
| LakesideHamlet | 1 | 1 |
| CanalMarket | 1 | 0 |
| EasternPort | 1 | 0 |
| FreightDistrict | 1 | 1 |
| HighlandObservatory | 0 | 1 |
| ForestLookout | 1 | 1 |
| SouthernAirfield | 0 | 1 |

## Authored assets and startup behavior

`AarisArchitectureExpansionBaker` creates a separate prefab for each residential site under `Assets/AarisWorld/Generated/BattleRoyaleHomes/Expansion_*`. Each has three visual LOD meshes, shared architecture materials, one aperture-aware collision mesh and serialized architectural cover/traversal data. Doorways and windows remain real openings without door leaves or glass panels. Shared textures and their CC0 provenance are recorded in `Docs/ArchitectureTextureSources.json`.

`AarisExpansionCatalog.asset` references the 18 prebaked houses by exact site name and retains the existing watchtower reference. Its six unused legacy residential fields are empty; the original model and open-house assets remain preserved in the project. The legacy construction fallback also omits door/window panels. Baked houses bypass the older runtime facade-trim generator because their detail is already authored.

`AarisSettlementExpansion` runs only in the native game scene. It loads the local plan/catalog, validates all four TerrainData tiles and places accepted instances under `__AarisAdditionalSettlements`. Android startup spreads preparation and placement across frames. The runtime does not generate the new house meshes, sculpt terrain or download assets.

All sites retain ground-height, slope, vegetation and obstacle checks. Baked houses must also match their authored terrain-support profile. Only the four existing interactive-designated sites may try the bounded twelve-offset relocation search; every candidate repeats the safety checks. An unsafe site is skipped and reported rather than admitted by bypassing a check.

## Roads and vehicle corridors

The authored asphalt and vehicle aprons are visual meshes without colliders, so physics overlap alone cannot reserve them. Startup now requires these actual sources:

| Source | Required count | Reservation |
| --- | ---: | --- |
| `RoadNetwork` asphalt meshes | 39 | Readable native mesh triangles |
| Saved vehicle bay/exit aprons | 45 | Mesh envelopes verified against matching spawn markers |
| Authored roadside vehicle entries | 33 | Existing positions/yaw and the vehicle system's maximum clearance envelope |

The temporary cache retains relevant nearby triangles and is released after placement. Queries use actual prefab bounds, including scale, roof overhang and entry geometry, with a 0.35 m corridor margin. Triangle intersection avoids treating the empty middle of a curved road's broad bounds as asphalt. The original site and both relocation paths use the same gate. Missing or invalid required sources stop placement rather than silently disabling corridor protection.

`AARIS_EXPANSION_RESERVATIONS_READY` reports the 39/45/33 counts. `AARIS_EXPANSION_RESULT` reports placed sites and skip categories. `RejectedReservationCandidates` counts attempted candidates, not missing houses; a positive value can coexist with all 23 sites successfully placed.

## Validation and evidence

The following static checks run without Unity rendering or a Unity license:

```bash
python3 Tools/Validation/test_settlement_expansion.py
python3 Tools/Validation/test_settlement_streamed_obstacles.py
python3 Tools/Validation/test_open_combat_houses.py
python3 Tools/Validation/test_house_facade_details.py
```

They verify the saved 18-slot catalog and prefab/GUID/material/collider relationships, preserve original assets, and check reservation, relocation, cleanup and pacing contracts within actual C# method boundaries. They require the native saved catalog/prefabs to be synchronized; missing output is a failure. LFS mesh payloads need not be hydrated for these serialized-reference checks. They do not prove that Unity imported, rendered or physically placed the assets.

Native verification uses the existing licensed checkout, with captures and PlayQA run sequentially. `AarisArchitecturePlayQA` observes ordinary startup and requires 23 live named placements, 18 correct house roles, five towers, zero skips, the 39/45/33 source counts and complete registration of the 83 saved plus 18 runtime architectural homes. It also records real rival objects, route support, errors and scene/source restoration. Separate native traversal/vault fixtures test movement and collision behavior.

Edit-mode photographs show the saved houses; Play-mode imagery is needed to assess the runtime additions. A placed tower is not proof of climbability, and observed bot route assignments are not complete traversal results. Shared materials, LODs and paced startup are implementation choices, not measured Snapdragon 680 frame times or a zero-allocation guarantee. Actual placement, final visual approval and device performance remain separate gates.
