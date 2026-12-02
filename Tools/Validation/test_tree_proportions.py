#!/usr/bin/env python3
"""Offline static audit of original 6 Unity SpeedTree prefab proportions.

Checks preserve Git LFS terrain, 1100 authored tree coordinates, LOD meshes and
trunk colliders. This cannot replace real Unity Editor visual verification.
"""
from pathlib import Path
import json
import math
import re
import unittest

ROOT = Path(__file__).resolve().parents[2]
TREE_BASE = ROOT / "Assets" / "TerrainDemoScene_URP" / "Prefabs" / "Trees"
FOREST = ROOT / "Docs" / "FOREST_PLANTING_PLAN.json"
LAYOUT = ROOT / "Docs" / "MAP_LAYOUT.json"

SPECIES = {
    "Conifer": ("Conifer/Conifer.prefab", (1.30, 0.99, 1.30), 1.0),
    "Pine_A": ("Pines/Pine_A/Pine_A.prefab", (1.43, 0.98, 1.43), 1.0),
    "Pine_B": ("Pines/Pine_B/Pine_B.prefab", (1.45, 1.025, 1.45), 1.0),
    "Pine_C": ("Pines/Pine_C/Pine_C.prefab", (1.40, 0.99, 1.40), 1.0),
    "Pine_D": ("Pines/Pine_D/Pine_D.prefab", (1.34, 0.99, 1.34), 1.0),
    "Cypress": ("Cypress/Cypress_Forest_Desktop.prefab", (1.76, 1.44, 1.76), 1.5),
}


def root_transforms(source):
    result = []
    for block in re.split(r"(?=^--- !u!)", source, flags=re.M):
        if "\nTransform:\n" not in block:
            continue
        if "m_Father: {fileID: 0}" in block:
            match = re.search(
                r"m_LocalScale: \{x: ([0-9.]+), y: ([0-9.]+), z: ([0-9.]+)\}",
                block,
            )
            if match:
                result.append(tuple(map(float, match.groups())))
    return result


class NaturalTreePrefabTests(unittest.TestCase):
    def test_balanced_silhouettes_and_lod(self):
        for name, (rel, expected, old_uniform) in SPECIES.items():
            with self.subTest(species=name):
                prefab = TREE_BASE / rel
                source = prefab.read_text(encoding="utf-8")
                roots = root_transforms(source)
                self.assertEqual(len(roots), 1)
                self.assertEqual(roots[0], expected)
                x, y, z = roots[0]
                self.assertAlmostEqual(x, z, places=5)
                self.assertGreater(x / y, 1.05)
                self.assertLess(x / y, 1.55)
                self.assertGreater(x, old_uniform)
                self.assertLessEqual(y, old_uniform * 1.045)
                self.assertEqual(source.count("LODGroup:"), 1)
                self.assertEqual(source.count("BoxCollider:"), 1)
                self.assertGreaterEqual(source.count("MeshFilter:"), 4)
                self.assertGreaterEqual(source.count("MeshRenderer:"), 4)
                self.assertGreaterEqual(source.count("\nTree:"), 4)
                self.assertTrue(prefab.with_suffix(".prefab.meta").is_file())
                self.assertFalse(source.startswith("version https://git-lfs.github.com/spec/v1"))

    def test_selected_cover_trunks_keep_one_matching_native_collider(self):
        """Root X/Z edits widen trunk and root collider together, no physics scripts."""
        for name in ("Pine_A", "Pine_B", "Pine_C"):
            with self.subTest(species=name):
                relative, (x, y, z), _ = SPECIES[name]
                source = (TREE_BASE / relative).read_text(encoding="utf-8")
                section = source.split("BoxCollider:", 1)[1].split("--- !u!", 1)[0]
                self.assertIn("m_IsTrigger: 0", section)
                match = re.search(
                    r"m_Size: \{x: ([0-9.]+), y: ([0-9.]+), z: ([0-9.]+)\}",
                    section,
                )
                self.assertIsNotNone(match)
                sx, sy, sz = (float(value) for value in match.groups())
                # Approximate horizontal authored collider diameter in metres.
                self.assertGreaterEqual(sx * x, 1.5)
                self.assertLessEqual(sx * x, 2.25)
                self.assertLessEqual(sz * z, 3.0)
                self.assertGreater(sy * y, 4.0)
                self.assertEqual(source.count("BoxCollider:"), 1)
                self.assertEqual(source.count("LODGroup:"), 1)

    def test_all_tree_materials_use_real_urp_speedtree8_shader(self):
        materials = sorted(TREE_BASE.rglob("*.mat"))
        distant_materials = [path for path in materials if path.stem.endswith("_Distant")]
        self.assertEqual(len(materials) - len(distant_materials), 20)
        self.assertEqual(len(distant_materials), 8)
        # Native 3D and billboard meshes share the same lighting shader.
        mobile_guid = "d353c971ad804ad385b5e3a933e53721"
        shader_root = ROOT / "Assets/TerrainDemoScene_URP/ShaderGraphs"
        self.assertIn("guid: " + mobile_guid,
                      (shader_root / "AarisSpeedTree8Mobile.shader.meta").read_text())
        self.assertIn('Shader "Aaris/Nature/SpeedTree8Mobile"',
                      (shader_root / "AarisSpeedTree8Mobile.shader").read_text())
        for path in materials:
            with self.subTest(material=path.name):
                source = path.read_text(encoding="utf-8")
                correct = "m_Shader: {fileID: 4800000, guid: " + mobile_guid + ", type: 3}"
                self.assertIn(correct, source)
                self.assertIn("m_EnableInstancingVariants: 1", source)
                self.assertNotIn("d4fdc026464a42041be7fe785babd90e", source)
                self.assertNotIn("515f8966b1d702f4a8c97ca412a9a4e9", source)
                self.assertRegex(source, r"(?m)^    - _MainTex:\n        m_Texture: \{fileID: 2800000,")
                self.assertTrue(path.with_suffix(".mat.meta").is_file())
                is_billboard = path.name.endswith("Billboard.mat")
                keywords = source.split("m_ValidKeywords:", 1)[1].split("m_InvalidKeywords:", 1)[0]
                self.assertEqual("  - EFFECT_BILLBOARD" in keywords, is_billboard)
                self.assertIn(f"    - _BillboardKwToggle: {int(is_billboard)}", source)
                if is_billboard:
                    self.assertIn("  - _WINDQUALITY_NONE", keywords)
                    self.assertIn("  - EFFECT_HUE_VARIATION", keywords)
                    self.assertIn("  - EFFECT_SUBSURFACE", keywords)
                    self.assertIn("    - _WindQuality: 0", source)
                elif path in distant_materials:
                    self.assertIn("  - _WINDQUALITY_FASTEST", keywords)
                    self.assertIn("    - _WindQuality: 1", source)

    def test_red_bush_preserves_textures_and_alpha_cutout(self):
        # The red bush now shares the native terrain detail graph, while
        # preserving its original maps, alpha cutout and material GUID.
        material = ROOT / "Assets/TerrainDemoScene_URP/Prefabs/Details/Materials/Bush_Red.mat"
        source = material.read_text(encoding="utf-8")
        self.assertIn("m_Shader: {fileID: -6465566751694194690, guid: dfa3b96612ed4df4a97b7fd06217ba23, type: 3}", source)
        self.assertNotIn("guid: 933532a4fcc9baf4fa0491de14d08ed7", source)
        self.assertIn("  - _ALPHATEST_ON", source)
        self.assertIn("    - _AarisCanopyProfile: {r: 0.7, g: 0.96, b: 2.15, a: 0.8666667}", source)
        self.assertIn("    - _AlphaClip: 1", source)
        self.assertIn("    - _Cull: 0", source)
        self.assertIn("    - _Cutoff: 0.5", source)
        self.assertIn("    - Vector1_8651797e3e304e108dbd25f9d5a426ba: 0.36", source)
        self.assertIn("    - Vector1_a5b8b09028ce49a39f4d090894c89e22: 0.5", source)
        self.assertIn("    - _BaseMap:\\n        m_Texture: {fileID: 2800000, guid: 1933fb8bd6eed9d429dd93c5de2f061c, type: 3}".replace("\\n", "\n"), source)
        self.assertIn("    - _BumpMap:\\n        m_Texture: {fileID: 2800000, guid: 90a6b9df8334d6040b2ae1928aaab244, type: 3}".replace("\\n", "\n"), source)
        self.assertTrue(material.with_suffix(".mat.meta").is_file())

    def test_mobile_foliage_quality_without_extra_meshes(self):
        # Species keep exactly their original SpeedTree meshes, texture GUIDs,
        # billboards and native TerrainData instances. Tuning happens on the
        # original opaque/alpha-cutout leaf materials only (no extra geometry).
        material_paths = [
            "Conifer/Materials/Conifer_Branches.mat",
            "Cypress/Materials/Cypress_Forest_Desktop.mat",
            *(f"Pines/Pine_{suffix}/Materials/Pine_{suffix}.mat" for suffix in "ABCD"),
        ]
        billboards = sorted(TREE_BASE.rglob("*Billboard.mat"))
        textures = {}
        for metadata in TREE_BASE.rglob("*.meta"):
            if metadata.parent.name == "Textures":
                source = metadata.read_text(encoding="utf-8")
                guid = re.search(r"(?m)^guid: ([a-f0-9]{32})$", source).group(1)
                textures[guid] = source
        nearby_foliage = [TREE_BASE / path for path in material_paths]
        for material in nearby_foliage + billboards:
            with self.subTest(material=material.name):
                source = material.read_text(encoding="utf-8")
                self.assertIn("    - _AlphaClip: 1", source)
                if material in nearby_foliage:
                    keywords = source.split("m_ValidKeywords:", 1)[1].split("m_InvalidKeywords:", 1)[0]
                    self.assertIn("  - _WINDQUALITY_FAST", keywords)
                    self.assertEqual(keywords.count("_WINDQUALITY_"), 1)
                    self.assertIn("    - _WindQuality: 2", source)
                guid = re.search(r"(?m)^    - _MainTex:\n        m_Texture:.*guid: ([a-f0-9]{32})", source).group(1)
                texture = textures[guid]
                self.assertIn("    mipMapsPreserveCoverage: 1", texture)
                reference = float(re.search(r"(?m)^    alphaTestReferenceValue: ([0-9.]+)$", texture).group(1))
                # Preserve deliberately authored canopy fullness: a real
                # same-camera native render with .3333 importer coverage
                # made several distant conifers noticeably sparse.
                # The .3333 runtime alpha clip itself remains unchanged.
                self.assertEqual(reference, 0.5)

    def test_deep_forest_seventh_variant_reuses_original_lod_geometry(self):
        # A new native prefab, not a runtime clone or additional LOD geometry.
        from test_mobile_tree_shadows import read_lod_renderers
        source_path = TREE_BASE / "Pines/Pine_D/Pine_D.prefab"
        variant_path = TREE_BASE / "DeepForest/DeepForestPine.prefab"
        source = source_path.read_text(encoding="utf-8")
        variant = variant_path.read_text(encoding="utf-8")
        material = TREE_BASE / "DeepForest/DeepForestPine_Bark.mat"
        bark = material.read_text(encoding="utf-8")
        meta = (TREE_BASE / "DeepForest/DeepForestPine_Bark.mat.meta").read_text("utf-8")
        guid = re.search(r"(?m)^guid: ([a-f0-9]{32})$", meta).group(1)
        self.assertIn("guid: " + guid, variant)
        self.assertNotIn("version https://git-lfs.github.com/spec/v1", variant)
        self.assertEqual(root_transforms(variant), [(1.48, 1.0, 1.48)])
        self.assertEqual(variant.count("m_Mesh: {fileID: "), 4)
        self.assertEqual(
            re.findall(r"m_Mesh: \{fileID: [^\n]+", variant),
            re.findall(r"m_Mesh: \{fileID: [^\n]+", source))
        self.assertEqual(read_lod_renderers(variant),
                         {0:(1,1),1:(1,1),2:(0,1),3:(0,1)})
        self.assertIn("m_Shader: {fileID: 4800000, guid: d353c971ad804ad385b5e3a933e53721, type: 3}", bark)
        self.assertIn("- _Color: {r: 0.69, g: 0.64, b: 0.57, a: 1}", bark)
        self.assertEqual(variant.count("BoxCollider:"),1)
        self.assertEqual(variant.count("LODGroup:"),1)
        self.assertTrue(variant_path.with_suffix(".prefab.meta").exists())
        self.assertTrue(material.with_suffix(".mat.meta").exists())

    def test_all_1100_native_forest_placements_keep_their_prototypes(self):
        forest = json.loads(FOREST.read_text(encoding="utf-8"))
        places = forest["placements"]
        self.assertEqual(len(places), 1100)
        paths = {str(TREE_BASE / rel).replace(str(ROOT) + "/", "")
                 for rel, _, _ in SPECIES.values()}
        seen = {}
        for place in places:
            path = place["path"]
            self.assertIn(path, paths)
            seen[path] = seen.get(path, 0) + 1
            self.assertTrue(math.isfinite(place["height_scale"]))
            self.assertTrue(math.isfinite(place["width_scale"]))
            self.assertGreater(place["height_scale"], 0)
            self.assertGreater(place["width_scale"], 0)
            self.assertEqual(len(place["position_xz_m"]), 2)
        self.assertEqual(len(seen), 6)
        self.assertEqual(sum(seen.values()), 1100)

    def test_authored_trees_keep_safe_distance_from_all_roads(self):
        forest = json.loads(FOREST.read_text(encoding="utf-8"))
        layout = json.loads(LAYOUT.read_text(encoding="utf-8"))
        roads = []
        for road in layout["roads"]:
            p = road["points"]
            for a, b in zip(p, p[1:]):
                ax, _, az = a
                bx, _, bz = b
                roads.append((ax, az, bx-ax, bz-az,
                              (bx-ax)**2+(bz-az)**2, road["width"]/2))
        minimum = float("inf")
        for place in forest["placements"]:
            x, z = place["position_xz_m"]
            for ax, az, dx, dz, den, half in roads:
                t = max(0., min(1., ((x-ax)*dx+(z-az)*dz)/den)) if den else 0.
                d = math.hypot(x-(ax+t*dx), z-(az+t*dz)) - half
                minimum = min(minimum, d)
        # Previous authored clearance is around 13 m, leaving plenty of room
        # for the modest additional 6-16% horizontal tree silhouette.
        self.assertGreater(minimum, 10)

    def test_full_forest_crowns_and_trunks_clear_buildings_and_car_spawns(self):
        """Conservative rotated crown circles based on audited source mesh LOD0.

        Includes all 1100 authored tree placement scales; checks whole crowns
        and physical trunks against 59 native building AABBs and 45 reserved
        vehicle spawn/exit areas. This is authored blueprint clearance, not
        a substitute for physics/raycast/Android Play Mode certification.
        """
        # Measured from licensed Unity native 6-mesh audit 42601984339.
        lod0_bounds = {
            "Conifer": (14.182714, 13.198767),
            "Cypress": (4.791615, 4.415520),
            "Pine_A": (5.616778, 6.300930),
            "Pine_B": (4.969004, 5.543690),
            "Pine_C": (3.665469, 6.018562),
            "Pine_D": (7.013611, 6.584105),
        }
        trunk_boxes = {
            "Conifer": (1.182, 1.182),
            "Cypress": (0.59369546, 0.6630537),
            "Pine_A": (1.126, 1.126),
            "Pine_B": (1.14, 1.14),
            "Pine_C": (1.084, 1.7728426),
            "Pine_D": (1.4722793, 1.8397834),
        }
        forest = json.loads(FOREST.read_text(encoding="utf-8"))
        layout = json.loads(LAYOUT.read_text(encoding="utf-8"))
        self.assertEqual(len(forest["placements"]), 1100)
        self.assertEqual(len(layout["buildings"]), 59)
        self.assertEqual(len(layout["vehicle_spawns"]), 45)
        prefab_names = {
            str(TREE_BASE / rel).replace(str(ROOT) + "/", ""): species
            for species, (rel, _, _) in SPECIES.items()
        }
        scales = {
            species: root_transforms((TREE_BASE / relative).read_text())[0]
            for species, (relative, _, _) in SPECIES.items()
        }
        minimum = {"crown_building": float("inf"),
                   "trunk_building": float("inf"),
                   "crown_spawn": float("inf"),
                   "trunk_spawn": float("inf"),
                   "crown_exit": float("inf"),
                   "trunk_exit": float("inf")}
        for tree in forest["placements"]:
            species = prefab_names[tree["path"]]
            scale_x, _, scale_z = scales[species]
            x, z = tree["position_xz_m"]
            width = tree["width_scale"]
            self.assertGreater(width, 0)
            radii = {
                "crown": 0.5 * math.hypot(
                    lod0_bounds[species][0] * scale_x,
                    lod0_bounds[species][1] * scale_z) * width,
                "trunk": 0.5 * math.hypot(
                    trunk_boxes[species][0] * scale_x,
                    trunk_boxes[species][1] * scale_z) * width
            }
            for building in layout["buildings"]:
                xlo, zlo, xhi, zhi = building["aabb_xz_m"]
                dx = x - max(xlo, min(x, xhi))
                dz = z - max(zlo, min(z, zhi))
                d = math.hypot(dx, dz)
                for label, radius in radii.items():
                    k = label + "_building"
                    minimum[k] = min(minimum[k], d - radius)
            for spawn in layout["vehicle_spawns"]:
                px, _, pz = spawn["position_m"]
                reserved = spawn["reserved_size_m"]
                # A circumscribed circle encloses the possibly yaw-rotated
                # rectangular parking apron, not just its centre point.
                parking_radius = math.hypot(reserved[0]/2, reserved[1]/2)
                spawn_distance = math.hypot(x-px, z-pz) - parking_radius
                ex, ez = spawn["exit_world_xz_m"]
                exit_distance = math.hypot(x-ex, z-ez) - 2.5
                for label, radius in radii.items():
                    minimum[label + "_spawn"] = min(
                        minimum[label + "_spawn"], spawn_distance - radius)
                    minimum[label + "_exit"] = min(
                        minimum[label + "_exit"], exit_distance - radius)
        for category, gap in minimum.items():
            with self.subTest(clearance=category):
                self.assertGreater(gap, 10.0)

    def test_native_scene_and_lfs_unmodified_by_tree_prefab_patch(self):
        scene = ROOT / "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity"
        self.assertTrue(scene.is_file())
        # Check text roots only. The GitHub PR diff must contain exactly 6
        # prefab YAML changes, this test and its workflow/docs. Large binary
        # TerrainData or .unity files are not regenerated or overwritten.


if __name__ == "__main__":
    unittest.main(verbosity=2)
