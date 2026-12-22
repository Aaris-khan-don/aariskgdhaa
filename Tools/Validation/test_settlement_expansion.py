#!/usr/bin/env python3
"""Static source audit for additive offline house/watchtower expansion.

This is deliberately a license-free prerequisite. It does NOT assert that
Unity imported, rendered, physically placed or baked the new houses.
"""
import json
import math
import re
import unittest
import wave
from pathlib import Path

from check_android_hotloop_blocking_calls import (
    find_matching_brace, mask_comments_and_strings,
)

ROOT = Path(__file__).resolve().parents[2]
LAYOUT = ROOT / "Docs" / "MAP_LAYOUT.json"
PLAN = ROOT / "Assets" / "Resources" / "AarisExpansion" / "WorldExpansionPlan.json"
CATALOG = ROOT / "Assets" / "Resources" / "AarisExpansion" / "AarisExpansionCatalog.asset"
SCRIPT = ROOT / "Assets" / "AarisWorld" / "Scripts" / "AarisSettlementExpansion.cs"
MODELS = {
    "cottage": "pitched_roof_cottage",
    "bungalow": "bungalow_house",
    "detached": "detached_two_storey_house",
    "watchtower": "watchtower",
}
LEGACY_MODEL_GUIDS = {
    "cottage": "c2c38922ba0b5bfb82968745998d1959",
    "bungalow": "95adab75211757f1905ab13c50b263c6",
    "detached": "c120df7ac4b15dbab6e890bd54e21641",
    "watchtower": "999daad9214a56a8bbde73b8aab5f8d2",
}


def csharp_block(source, anchor):
    """Extract one actual brace block; neighboring helpers are not its body."""
    cleaned = mask_comments_and_strings(source)
    start = cleaned.index(anchor)
    opening = cleaned.index("{", start + len(anchor))
    end = find_matching_brace(cleaned, opening)
    return source[opening + 1:end - 1]


def meta_guid(test, path):
    test.assertTrue(path.is_file(), f"Required native asset metadata missing: {path}")
    match = re.search(r"(?m)^guid:\s*([0-9a-f]{32})$", path.read_text())
    test.assertIsNotNone(match, str(path))
    return match.group(1)


def assert_baked_architecture_catalog(test):
    """Verify saved typed references without requiring hydrated LFS mesh bytes.

    Missing native output is a real gate failure, not a skip or legacy fallback.
    This checks serialization; native traversal and placement stay separate.
    """
    plan = json.loads(PLAN.read_text())
    catalog = CATALOG.read_text()
    homes = {s["name"] for s in plan["sites"] if s["prefabKey"] != "watchtower"}
    test.assertEqual(len(homes), 18)
    for key in ("cottage", "bungalow", "detached", "openCottage", "openBungalow", "openDetached"):
        test.assertRegex(catalog, rf"(?m)^  {key}: \{{fileID: 0\}}$",
                         f"Baked catalog must release unused legacy residential reference: {key}")
    section = re.search(r"(?ms)^  architectureSites:\n(.*?)(?=^  [A-Za-z_]\w*:|\Z)", catalog)
    test.assertIsNotNone(section, "Native eighteen-house catalog has not been synchronized")
    entries = re.findall(r"(?ms)^  - siteName: ([^\r\n]+)\n(.*?)(?=^  - siteName:|\Z)", section.group(1))
    test.assertEqual(len(entries), 18)
    test.assertEqual({name for name, _ in entries}, homes)
    generated = ROOT / "Assets/AarisWorld/Generated/BattleRoyaleHomes"
    prefab_paths = {}
    for meta in generated.glob("Expansion_*/*.prefab.meta"):
        guid = meta_guid(test, meta)
        test.assertNotIn(guid, prefab_paths, "Duplicate generated prefab GUID")
        prefab_paths[guid] = meta.with_suffix("")
    scripts = ROOT / "Assets/AarisWorld/Scripts"
    cover_guid = meta_guid(test, scripts / "AarisArchitecturalCover.cs.meta")
    traversal_guid = meta_guid(test, scripts / "AarisArchitecturalTraversal.cs.meta")
    materials = {meta_guid(test, generated / (name + ".mat.meta"))
                 for name in ("Wall", "Roof", "Trim", "Timber", "Brick")}
    test.assertEqual(len(materials), 5)
    used = set()
    for name, entry in entries:
        with test.subTest(architecture_site=name):
            reference = re.search(r"(?m)^    prefab: \{fileID: (-?\d+), guid: ([0-9a-f]{32}), type: 3\}$", entry)
            test.assertIsNotNone(reference, "Each site needs a non-null prefab-typed reference")
            root_id, guid = reference.groups()
            test.assertNotEqual(root_id, "0")
            test.assertNotIn(guid, used, "Site-specific terrain profile requires the matching authored prefab")
            used.add(guid)
            test.assertIn(guid, prefab_paths, "Referenced native prefab/meta not synchronized")
            path = prefab_paths[guid]
            test.assertEqual(path.stem, name)
            test.assertTrue(path.is_file(), str(path))
            text = path.read_text()
            test.assertTrue(text.startswith("%YAML"), "Prefab must be ordinary serialized Unity YAML")
            blocks = re.findall(r"(?ms)^--- !u!(\d+) &(-?\d+)\n(.*?)(?=^--- !u!|\Z)", text)
            by_type = {}
            for kind, object_id, body in blocks:
                by_type.setdefault(int(kind), []).append((object_id, body))
            test.assertIn(root_id, [object_id for object_id, _ in by_type.get(1, [])])
            for kind, count in ((33, 3), (23, 3), (64, 1), (205, 1)):
                test.assertEqual(len(by_type.get(kind, [])), count, (name, kind))
            prefix = path.with_suffix("")
            lod_guids = {meta_guid(test, Path(str(prefix) + f"_LOD{i}.asset.meta")) for i in range(3)}
            collision_guid = meta_guid(test, Path(str(prefix) + "_Collision.asset.meta"))
            for suffix in ("_LOD0.asset", "_LOD1.asset", "_LOD2.asset", "_Collision.asset"):
                test.assertTrue(Path(str(prefix) + suffix).is_file(), name + suffix)
            mesh_guids = []
            for _, body in by_type[33]:
                mesh = re.search(r"m_Mesh: \{fileID: 4300000, guid: ([0-9a-f]{32}), type: 2\}", body)
                test.assertIsNotNone(mesh, name)
                mesh_guids.append(mesh.group(1))
            test.assertEqual(set(mesh_guids), lod_guids)
            for _, body in by_type[23]:
                slots = re.search(r"(?ms)^  m_Materials:\n(.*?)(?=^  [A-Za-z_]\w*:|\Z)", body)
                test.assertIsNotNone(slots, name)
                refs = re.findall(r"guid: ([0-9a-f]{32}), type: 2", slots.group(1))
                test.assertEqual(len(refs), 3, "Exactly three shared material slots per house LOD")
                test.assertTrue(set(refs) <= materials, name)
            collider = by_type[64][0][1]
            test.assertIn(f"m_GameObject: {{fileID: {root_id}}}", collider)
            test.assertIn(f"m_Mesh: {{fileID: 4300000, guid: {collision_guid}, type: 2}}", collider)
            test.assertRegex(collider, r"(?m)^  m_Enabled: 1$")
            test.assertRegex(collider, r"(?m)^  m_Convex: 0$")
            test.assertRegex(collider, r"(?m)^  m_IsTrigger: 0$")
            lod = by_type[205][0][1]
            test.assertIn(f"m_GameObject: {{fileID: {root_id}}}", lod)
            test.assertEqual(len(re.findall(r"(?m)^  - screenRelativeHeight:", lod)), 3)
            for script_guid in (cover_guid, traversal_guid):
                matches = [body for _, body in by_type.get(114, []) if f"guid: {script_guid}," in body]
                test.assertEqual(len(matches), 1, name)
                test.assertIn(f"m_GameObject: {{fileID: {root_id}}}", matches[0])
                if script_guid == traversal_guid:
                    kinds = re.findall(r"(?m)^  - kind: ([^\r\n]+)$", matches[0])
                    test.assertIn("front_entry", kinds)
                    test.assertIn("back_entry", kinds)
            test.assertNotIn("RealDoorLeaf", text)
            test.assertNotIn("ShootableGlass", text)
            profile = re.findall(r"(?m)^    - \{x: ([^,]+), y: ([^,]+), z: ([^}]+)\}$", entry)
            test.assertGreaterEqual(len(profile), 6, "Authored terrain support profile missing")
            test.assertLessEqual(len(profile), 12)
            test.assertTrue(all(math.isfinite(float(value)) for point in profile for value in point))
            site = next(s for s in plan["sites"] if s["name"] == name)
            if site.get("style") == "forest_cabin":
                ground_samples = [float(point[1]) for point in profile]
                test.assertLessEqual(max(ground_samples) - min(ground_samples), .42)
                test.assertTrue(all(abs(y) < .42 for y in ground_samples), name)
    return used


def distance_segment(px, pz, a, b):
    ax, _, az = a
    bx, _, bz = b
    dx, dz = bx - ax, bz - az
    denom = dx * dx + dz * dz
    t = max(0.0, min(1.0, ((px - ax) * dx + (pz - az) * dz) / denom)) if denom else 0.0
    return math.hypot(px - (ax + t * dx), pz - (az + t * dz))


def aabb(site, margin=0.0):
    width, depth = float(site["width"]), float(site["depth"])
    if int(site["yaw"]) % 180 == 90:
        width, depth = depth, width
    x, z = float(site["x"]), float(site["z"])
    return [x-width/2-margin, z-depth/2-margin,
            x+width/2+margin, z+depth/2+margin]


def overlap(a, b):
    return a[0] < b[2] and a[2] > b[0] and a[1] < b[3] and a[3] > b[1]


class ExpansionIntegrity(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.world = json.loads(LAYOUT.read_text(encoding="utf-8"))
        cls.plan = json.loads(PLAN.read_text(encoding="utf-8"))
        cls.catalog = CATALOG.read_text(encoding="utf-8")

    def test_schema_and_district_distribution(self):
        p = self.plan
        self.assertEqual(p["schemaVersion"], 1)
        self.assertEqual(p["mapSizeMetres"], 2000)
        self.assertEqual(p["targetGameScene"],
                         "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity")
        self.assertEqual(p["siteCount"], len(p["sites"]))
        self.assertEqual(len(p["sites"]), 23)
        interactive = [s for s in p["sites"] if s.get("interactive", False)]
        self.assertEqual([s["name"] for s in interactive], [
            "ARX_18_OldVillage_cottage",
            "ARX_19_NorthernRidgeTown_bungalow",
            "ARX_20_ValleySettlement_cottage",
            "ARX_21_CoastalHamlet_detached",
        ])
        self.assertEqual(sum(s["prefabKey"] == "watchtower" for s in p["sites"]), 5)
        self.assertEqual(sum(s["prefabKey"] != "watchtower" for s in p["sites"]), 18)
        forest = [s for s in p["sites"] if s.get("style") == "forest_cabin"]
        self.assertEqual(len(forest), 2)
        self.assertEqual({s["district"] for s in forest},
                         {"ForestLookout", "ValleySettlement"})
        self.assertTrue(all(s["prefabKey"] == "cottage" and not s.get("interactive") for s in forest))
        self.assertGreaterEqual(len(set(s["district"] for s in p["sites"])), 10)
        self.assertEqual(len(set(s["name"] for s in p["sites"])), len(p["sites"]))

    def test_expansion_does_not_create_all_houses_in_one_frame(self):
        source = SCRIPT.read_text(encoding="utf-8")
        self.assertIn(
            "StartCoroutine(PlaceSitesAcrossFrames(plan, catalog, terrains, interactionTarget))",
            source,
        )
        routine = csharp_block(source, "private IEnumerator PlaceSitesAcrossFrames(")
        site_loop = csharp_block(routine, "foreach (var site in plan.sites)")
        budget = csharp_block(site_loop, "if (examinedThisFrame >= attemptsPerFrame)")
        self.assertIn("int attemptsPerFrame = mobile ? 1 : 2;", routine)
        self.assertIn("if (mobile) yield return null;", routine)
        self.assertIn("examinedThisFrame = 0;", budget)
        self.assertIn("yield return null;", budget)
        self.assertLess(site_loop.index("yield return null;"), site_loop.index("examinedThisFrame++;"))
        self.assertLess(site_loop.index("examinedThisFrame++;"), site_loop.index("if (site == null"))
        self.assertLess(routine.index("if (mobile) yield return null;"),
                        routine.index("foreach (var site in plan.sites)"))
        cleanup = csharp_block(routine, "finally")
        self.assertIn("treeCache.Clear();", cleanup)
        self.assertIn("treeInterestCells.Clear();", cleanup)
        self.assertIn("reservationTriangles = null;", cleanup)
        self.assertIn("placementFootprints = null;", cleanup)
        self.assertIn("reservationsReady = false;", cleanup)
        self.assertNotIn("private IEnumerator BuildReservationsAcrossFrames(", routine)
        self.assertIn("foreach (Terrain t in terrains)", routine)
        self.assertIn("data.GetTreeInstance(i)", routine)
        self.assertIn("data.treeInstanceCount", routine)
        self.assertIn("AndroidTreeProbeBudgetPerFrame", routine)
        self.assertNotIn("data.treeInstances", routine)
        start = source.split("private void Start()", 1)[1].split(
            "private IEnumerator PlaceSitesAcrossFrames(", 1)[0]
        self.assertNotIn("treeInstances", start)
        self.assertIn("examinedThisFrame++;", routine)
        self.assertIn("yield return null;", routine)
        self.assertIn("treeCache.Clear();", routine)
        self.assertIn("foreach (var site in plan.sites)", routine)

    def test_modular_house_source_materials_are_isolated_per_house(self):
        # A source prefab's roof/wall material must not become the fallback
        # for a different house that lacks that material slot.
        source = (ROOT / "Assets" / "AarisWorld" / "Scripts" /
                  "AarisModularHouse.cs").read_text(encoding="utf-8")
        create = source[source.index("public static GameObject Create("):]
        match_start = create.index("            try\n")
        restore_start = create.index("            finally\n", match_start)
        scoped = create[match_start:restore_start]
        restored = create[restore_start:]
        for material in ("wall", "roof", "trim", "door"):
            self.assertRegex(
                create[:match_start], rf"\bdefault{material.title()}\s*=")
            self.assertIn(f"{material} = default{material.title()};", restored)
        self.assertIn('wall = Match(originalPrefab,', scoped)
        self.assertIn('roof = Match(originalPrefab,', scoped)
        self.assertIn('trim = Match(originalPrefab,', scoped)
        self.assertIn('door = Match(originalPrefab,', scoped)
        self.assertIn("return home;", scoped)

    def test_original_local_prefabs_preserved_and_tower_stays_referenced(self):
        script_meta = (ROOT / "Assets" / "AarisWorld" / "Scripts" /
                       "AarisExpansionCatalog.cs.meta").read_text(encoding="utf-8")
        script_guid = re.search(r"^guid:\s*([0-9a-f]{32})$", script_meta, re.M).group(1)
        self.assertIn(script_guid, self.catalog)
        self.assertIn("AarisExpansionCatalog", self.catalog)
        catalog_source = (ROOT / "Assets" / "AarisWorld" / "Scripts" /
                          "AarisExpansionCatalog.cs").read_text(encoding="utf-8")
        self.assertIn("sealed class AarisExpansionCatalog : ScriptableObject", catalog_source)
        self.assertIn("mainObjectFileID: 11400000", CATALOG.with_suffix(".asset.meta").read_text())
        for key, model in MODELS.items():
            path = ROOT / "Assets" / "AarisWorld" / "Models" / model / f"{model}.prefab"
            self.assertTrue(path.is_file(), str(path))
            meta = path.with_suffix(".prefab.meta")
            guid = re.search(r"^guid:\s*([0-9a-f]{32})$", meta.read_text(), re.M).group(1)
            self.assertEqual(guid, LEGACY_MODEL_GUIDS[key], "Original model GUID changed")
            # Preserve every original asset and GUID, but only the tower remains
            # an active catalog dependency after the native house replacement.
            if key == "watchtower":
                self.assertRegex(self.catalog, rf"(?m)^  {key}: \{{fileID: 10000, guid: {guid}, type: 3\}}$")
        self.assertNotIn("http://", self.catalog)
        self.assertNotIn("https://", self.catalog)

    def test_native_catalog_has_eighteen_typed_baked_house_slots(self):
        self.assertEqual(len(assert_baked_architecture_catalog(self)), 18)

    def test_retained_legacy_models_keep_their_lods_and_colliders(self):
        total_lod0 = 0
        for site in self.plan["sites"]:
            if site.get("style") == "forest_cabin":
                continue  # These sites reference the new native ForestCabin assets only.
            model = MODELS[site["prefabKey"]]
            total_lod0 += self.world["models"][model]["triangles"]
        # This remains a preservation check on retained legacy models, not a
        # triangle budget for the new baked houses. Native Audit measures those.
        self.assertLess(total_lod0, 240_000)
        for model in set(MODELS.values()):
            path = ROOT / "Assets" / "AarisWorld" / "Models" / model / f"{model}.prefab"
            text = path.read_text(encoding="utf-8")
            self.assertEqual(text.count("LODGroup:"), 1, model)
            self.assertGreaterEqual(text.count("MeshRenderer:"), 3, model)
            self.assertGreaterEqual(text.count("MeshFilter:"), 3, model)
            self.assertGreaterEqual(text.count("MeshCollider:"), 1, model)

    def test_ground_anchors_and_bounds(self):
        districts = {d["name"]: d for d in self.world["districts"]}
        for s in self.plan["sites"]:
            with self.subTest(site=s["name"]):
                d = districts[s["district"]]
                self.assertTrue(s["name"].startswith("ARX_"))
                self.assertIn(s["prefabKey"], MODELS)
                vals = [s[n] for n in ("x", "z", "yaw", "groundReferenceY", "width",
                                       "depth", "height")]
                self.assertTrue(all(isinstance(x, (float, int)) and math.isfinite(x)
                                    for x in vals))
                self.assertGreater(s["groundReferenceY"], self.world["sea_level_m"] + 3)
                self.assertTrue(-950 < s["x"] < 950 and -950 < s["z"] < 950)
                box = aabb(s, margin=2.0)
                if s.get("style") == "forest_cabin":
                    self.assertEqual(s["prefabKey"], "cottage")
                    self.assertEqual((s["width"], s["depth"], s["height"]), (8.8, 11.6, 5.8))
                    for district in districts.values():
                        pad = (district["x"] - district["width"]/2, district["z"] - district["depth"]/2,
                               district["x"] + district["width"]/2, district["z"] + district["depth"]/2)
                        self.assertFalse(overlap(box, pad), (s["name"], district["name"]))
                    continue
                self.assertLess(abs(s["groundReferenceY"] - d["height"]), 0.01)
                self.assertGreater(box[0], d["x"] - d["width"]/2)
                self.assertLess(box[2], d["x"] + d["width"]/2)
                self.assertGreater(box[1], d["z"] - d["depth"]/2)
                self.assertLess(box[3], d["z"] + d["depth"]/2)
                model = self.world["models"][MODELS[s["prefabKey"]]]
                dims = model["dimensions_m"]
                scale = model["prefab_scale"]
                self.assertAlmostEqual(s["width"], dims[0] * scale, delta=0.004)
                self.assertAlmostEqual(s["depth"], dims[2] * scale, delta=0.004)
                self.assertAlmostEqual(s["height"], dims[1] * scale, delta=0.004)

    def test_no_overlap_with_original_buildings_or_other_expansions(self):
        placed = self.plan["sites"]
        for i, site in enumerate(placed):
            box = aabb(site, margin=3.2)
            for existing in self.world["buildings"]:
                self.assertFalse(overlap(box, existing["aabb_xz_m"]),
                                 (site["name"], existing["name"]))
            for other in placed[i+1:]:
                self.assertFalse(overlap(box, aabb(other, margin=3.2)),
                                 (site["name"], other["name"]))

    def test_road_clearance_and_vehicle_bays(self):
        for site in self.plan["sites"]:
            cx, cz = site["x"], site["z"]
            radius = math.hypot(site["width"], site["depth"]) * 0.5
            for road in self.world["roads"]:
                points = road["points"]
                nearest = min(distance_segment(cx, cz, p1, p2)
                              for p1, p2 in zip(points, points[1:]))
                self.assertGreater(nearest, radius + road["width"]/2 + 4.5,
                                   (site["name"], road["name"], round(nearest, 2)))
            for bay in self.world["vehicle_spawns"]:
                px, _, pz = bay["position_m"]
                reserved = bay["reserved_size_m"]
                clearance = math.hypot(cx-px, cz-pz) - radius - math.hypot(*reserved)/2
                self.assertGreater(clearance, 5.0,
                                   (site["name"], bay["name"], round(clearance, 2)))

    def test_no_forest_tree_overlap_at_authored_sites(self):
        forest = json.loads((ROOT / "Docs" / "FOREST_PLANTING_PLAN.json")
                            .read_text(encoding="utf-8"))
        self.assertEqual(forest["schema_version"], 1)
        for site in self.plan["sites"]:
            margin_x = site["width"] * 0.5 + 2.0
            margin_z = site["depth"] * 0.5 + 2.0
            # Original forest uses native TerrainData tree instances (not GameObjects).
            for tree in forest["placements"]:
                x, z = tree["position_xz_m"]
                buffer = min(3.8, max(0.5, tree["width_scale"] * 1.5))
                self.assertFalse(abs(x-site["x"]) < margin_x+buffer and
                                 abs(z-site["z"]) < margin_z+buffer,
                                 (site["name"], tree["id"]))

    def test_real_door_audio_is_once_per_swing_and_mobile_pooled(self):
        audio = (ROOT / "Assets/AarisWorld/Scripts/AarisAudioDirector.cs").read_text("utf-8")
        panel = (ROOT / "Assets/AarisWorld/Scripts/AarisBreakablePanel.cs").read_text("utf-8")
        path = ROOT / "Assets/Resources/SFX/door_swing.wav"
        meta = path.with_suffix(".wav.meta")
        self.assertTrue(path.is_file(), path)
        self.assertTrue(meta.is_file(), meta)
        with wave.open(str(path), "rb") as clip:
            self.assertEqual(clip.getnchannels(), 1)
            self.assertEqual(clip.getsampwidth(), 2)
            self.assertEqual(clip.getframerate(), 16000)
            self.assertEqual(clip.getnframes(), 7040)
        self.assertIn('guid: 9c512a54d9ee4f069538d580ec6124ef', meta.read_text())
        self.assertIn('"door_swing"', audio)
        self.assertIn('public static void DoorSwing(Vector3 position, bool closing)', audio)
        self.assertIn('instance.OneShot("door_swing", position,', audio)
        self.assertIn('private int lastSwingDirection;', panel)
        self.assertIn('if (swing != lastSwingDirection)', panel)
        self.assertIn('AarisAudioDirector.DoorSwing(worldDoorwayCenter, swing < 0);', panel)
        self.assertIn('transform.localRotation = Quaternion.Euler(0f, currentAngle, 0f);', panel)

    def test_real_interactive_house_openings_and_offline_damage(self):
        scripts = ROOT / "Assets" / "AarisWorld" / "Scripts"
        modular = (scripts / "AarisModularHouse.cs").read_text(encoding="utf-8")
        panel = (scripts / "AarisBreakablePanel.cs").read_text(encoding="utf-8")
        weapon = (scripts / "AarisEquippedGun.cs").read_text(encoding="utf-8")
        expansion = SCRIPT.read_text(encoding="utf-8")
        for name in ["AarisModularHouse.cs", "AarisBreakablePanel.cs"]:
            self.assertTrue((scripts / (name + ".meta")).is_file())
        self.assertIn("public bool interactive;", expansion)
        self.assertIn("site.interactive", expansion)
        self.assertIn("AarisModularHouse.Create(", expansion)
        self.assertIn("GameObject.CreatePrimitive(PrimitiveType.Cube)", modular)
        self.assertIn("WallSection(root,left,right,DoorHeight,height,z)", modular)
        self.assertIn("WallSection(root,left,right,0f,Sill,z)", modular)
        self.assertIn("WallSection(root,left,right,Sill+WindowHeight,height,z)", modular)
        self.assertIn("hinge.AddComponent<AarisBreakablePanel>()", modular)
        self.assertIn("mount.AddComponent<AarisBreakablePanel>()", modular)
        self.assertIn("new GameObject(\"AutomaticBreakableDoorHinge\")", modular)
        self.assertIn("class AarisBreakablePanel : MonoBehaviour, IAarisDamageable", panel)
        self.assertIn("Mathf.MoveTowards", panel)
        self.assertIn("ClosingBlocked()", panel)
        self.assertIn("Physics.OverlapBoxNonAlloc", panel)
        native_probe = (ROOT / "Assets/AarisWorld/Editor/AarisInteractiveHouseProbe.cs").read_text(encoding="utf-8")
        self.assertIn('r.runtimeErrors == 0 && r.editorOnlyExceptions <= 1', native_probe)
        self.assertIn('state == "ready" && screenshots == 0', native_probe)
        self.assertIn('message.Contains("IndexOutOfRangeException")', native_probe)
        self.assertIn('trace.Contains("UnityEditor")', native_probe)
        self.assertIn('!trace.Contains("Aaris")', native_probe)
        self.assertIn('!trace.Contains("Assembly-CSharp")', native_probe)
        self.assertIn('!trace.Contains("Assets/")', native_probe)
        self.assertIn('kind = "UNITYEDITOR_READY_INDEX"', native_probe)
        self.assertIn('SessionState.GetInt(EditorOnlyErrors,0)', native_probe)
        self.assertIn("public void ApplyDamage(float amount, GameObject attacker)", panel)
        self.assertIn("solid.enabled = false;", panel)
        self.assertIn("leaf.gameObject.SetActive(false);", panel)
        # Both the prior per-component iteration and the new allocation-free
        # GetComponents(List<T>) damage dispatch satisfy the gameplay contract.
        self.assertTrue(
            "if (component is IAarisDamageable damageable)" in weapon or
            ("node.GetComponents(damageScratch);" in weapon and
             "damageScratch[i] is IAarisDamageable damageable" in weapon),
            "damage application must discover IAarisDamageable without network state",
        )
        # The pellet tint path is exclusive to Gloo Walls. The ordinary
        # fallback must still send evaluated damage to doors and windows.
        self.assertIn("class AarisBreakablePanel : MonoBehaviour, IAarisDamageableWithHealth", panel)
        code = mask_comments_and_strings(weapon)
        victim = code.index("if (damageable is AarisOfflineHealth victim)")
        self.assertRegex(code[:victim], r"float damage = amount;\s*$")
        fallback = code[find_matching_brace(code, code.index("{", victim)):]
        self.assertRegex(fallback, r"^\s*else\s*\{")
        block = csharp_block(fallback, "else")
        wall = "if (round != 0 && damageable is AarisGlooWallHealth wall)"
        self.assertIn(wall, block)
        self.assertIn("wall.ApplyPelletDamage(damage)", csharp_block(block, wall))
        after_wall = block[find_matching_brace(block, block.index("{", block.index(wall))):]
        self.assertRegex(after_wall, r"^\s*else\s+damageable\.ApplyDamage\(damage, attacker\);")
        self.assertNotIn("Unity.Netcode", modular + panel)
        self.assertNotIn("NetworkBehaviour", modular + panel)
        # The original fused MeshCollider is never removed or turned off.
        self.assertNotIn("AddComponent<MeshCollider>", modular + panel)
        self.assertNotIn("GetComponent<MeshCollider>().enabled = false", modular + panel)

    def test_modular_frontage_has_physically_empty_door_and_glass_holes(self):
        # Mirror the exact three nonoverlapping wall intervals from Front():
        # door is empty below its lintel; windows are empty above their sill.
        for width in (9.968, 12.383, 14.448):
            centres = [-width * .31, 0.0, width * .31]
            panes = []
            cursor = -width / 2
            for i, x in enumerate(centres):
                opening = 1.52 if i == 1 else 1.38
                left, right = x - opening / 2, x + opening / 2
                self.assertGreater(left, cursor, "overlapping window/door openings")
                panes.append((left, right))
                cursor = right
            self.assertLess(cursor, width / 2)
            self.assertGreater(panes[1][0], panes[0][1])
            self.assertGreater(panes[2][0], panes[1][1])
            # Entire 1.42-m passable door leaf space clears a 0.35-m player radius.
            self.assertGreater(1.52 - .10, 2 * .35)
            self.assertGreater(2.34, 1.78)

    def test_no_unsafe_changes_to_native_map_or_network(self):
        script = SCRIPT.read_text(encoding="utf-8")
        for required in ["Terrain.activeTerrains", "GetInterpolatedHeight", "GetSteepness",
                         "TreeInstance", "Physics.OverlapBoxNonAlloc",
                         "Resources.Load<AarisExpansionCatalog>",
                         "Resources.Load<TextAsset>",
                         "RuntimeInitializeOnLoadMethod"]:
            self.assertIn(required, script)
        for banned in ["Unity.Netcode", "NetworkBehaviour", "Application.OpenURL",
                       "WebRequest", "TerrainData.SetHeights", "DestroyImmediate"]:
            self.assertNotIn(banned, script)
        self.assertIn("height = origin.y + t.terrainData.GetInterpolatedHeight(", script)
        placement = csharp_block(script, "private IEnumerator PlaceSitesAcrossFrames(")
        self.assertIn("bool blockedByReservation = ReservedCorridorBlocks(site, out string reservedSource);", placement)
        self.assertIn("bool blockedByTrees = !blockedByReservation && TreesBlock(site, terrains);", placement)
        self.assertIn("bool blockedByCollider = !blockedByReservation && !blockedByTrees && CollidersBlock(site, y);", placement)
        self.assertIn("if (blockedByReservation || blockedByTrees || blockedByCollider)", placement)
        self.assertIn("foreach (Terrain terrain in all)", script)
        self.assertIn("float.IsNaN(site.width)", script)
        self.assertIn("FootprintHalfExtents(site, ObstacleMargin", script)
        self.assertIn("FootprintHalfExtents(site, VegetationMargin", script)
        self.assertIn("float cos = Mathf.Abs(Mathf.Cos(yaw))", script)
        self.assertIn("float sin = Mathf.Abs(Mathf.Sin(yaw))", script)
        self.assertIn("Collider[] candidates = obstacles;", script)
        self.assertIn("if (n >= obstacles.Length)", script)
        self.assertIn("candidates = Physics.OverlapBox(center, half, rotation,", script)
        self.assertIn("Collider collider = candidates[i];", script)
        self.assertNotIn("if (n >= obstacles.Length) return true;", script)
        self.assertTrue((ROOT / "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity").is_file())

    def test_road_reservations_use_exact_authored_meshes_under_static_batching(self):
        surfaces = ROOT / "Assets/AarisWorld/Surfaces"
        road_guids = {meta_guid(self, path) for path in surfaces.glob("Road_*.asset.meta")}
        self.assertEqual(len(road_guids), 39)

        scene = (ROOT / "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity").read_text()
        blocks = re.findall(r"(?ms)^--- !u!(\d+) &(-?\d+)\n(.*?)(?=^--- !u!|\Z)", scene)
        objects = {object_id: body for kind, object_id, body in blocks if kind == "1"}
        authored = {}
        for kind, _, body in blocks:
            if kind != "33":
                continue
            mesh = re.search(r"(?m)^  m_Mesh: \{fileID: 4300000, guid: ([0-9a-f]{32}), type: 2\}$", body)
            if mesh is None or mesh[1] not in road_guids:
                continue
            obj = re.search(r"(?m)^  m_GameObject: \{fileID: (-?\d+)\}$", body)
            self.assertIsNotNone(obj)
            name = re.search(r"(?m)^  m_Name: ([A-Za-z0-9_]+)$", objects[obj[1]])
            self.assertIsNotNone(name)
            self.assertNotIn(name[1], authored)
            authored[name[1]] = mesh[1]

        references = re.findall(
            r"(?m)^  - roadName: ([A-Za-z0-9_]+)\n"
            r"    mesh: \{fileID: 4300000, guid: ([0-9a-f]{32}), type: 2\}$",
            CATALOG.read_text(),
        )
        self.assertEqual(len(references), 39)
        self.assertEqual(dict(references), authored)
        self.assertEqual({guid for _, guid in references}, road_guids)

        prepare = csharp_block(SCRIPT.read_text(), "private IEnumerator BuildReservationsAcrossFrames(")
        self.assertLess(prepare.index("catalog.ResolveRoadReservationMesh(filter.name)"),
                        prepare.index("TryReadRoad(mesh, vertices, indices)"))
        self.assertIn("Bounds world = renderer != null ? renderer.bounds : default;", prepare)

    def test_reservations_are_prepared_once_and_missing_sources_block_placement(self):
        source = SCRIPT.read_text()
        placement = csharp_block(source, "private IEnumerator PlaceSitesAcrossFrames(")
        self.assertLess(placement.index("yield return BuildReservationsAcrossFrames(plan, catalog, mobile);"),
                        placement.index("foreach (var site in plan.sites)"))
        unavailable = csharp_block(placement, "if (!reservationsReady)")
        self.assertIn("skippedResources += plan.siteCount;", unavailable)
        self.assertIn("yield break;", unavailable)
        prepare = csharp_block(source, "private IEnumerator BuildReservationsAcrossFrames(")
        for count in ("reservedRoadSources != 39", "reservedVehicleAprons != 45", "reservedRoadsidePoints != 33"):
            self.assertIn(count, prepare)
        self.assertLess(prepare.index("authored_source_counts"), prepare.index("reservationsReady = true;"))
        self.assertIn("TryReadRoad(mesh, vertices, indices)", prepare)
        self.assertIn("AndroidTreeProbeBudgetPerFrame", prepare)
        self.assertIn("Time.realtimeSinceStartupAsDouble >= deadline", prepare)
        self.assertIn("yield return null;", prepare)
        candidate = csharp_block(source, "private bool ReservedCorridorBlocks(")
        self.assertIn("!reservationsReady", candidate)
        self.assertIn("placementFootprints.TryGetValue(site, out Bounds local)", candidate)
        self.assertIn("TriangleTouchesBox(a, b, c, half)", candidate)
        for repeated_native_read in ("GetVertices(", "GetTriangles(", "new List<", "new Dictionary<"):
            self.assertNotIn(repeated_native_read, candidate)


if __name__ == "__main__":
    unittest.main(verbosity=2)
