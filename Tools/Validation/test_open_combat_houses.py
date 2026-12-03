#!/usr/bin/env python3
"""Source and serialized-prefab contracts for offline doorless combat homes.

These are license-free static checks. They do not replace Unity Play Mode
collision probes, native map baking or real Android frame-time measurements.
"""
import json
import re
import unittest
from pathlib import Path

from test_settlement_expansion import assert_baked_architecture_catalog

ROOT = Path(__file__).resolve().parents[2]
SCRIPTS = ROOT / "Assets/AarisWorld/Scripts"
RESOURCES = ROOT / "Assets/Resources"
MODULAR = SCRIPTS / "AarisModularHouse.cs"
EXPANSION = SCRIPTS / "AarisSettlementExpansion.cs"
PLAN = RESOURCES / "AarisExpansion/WorldExpansionPlan.json"
CATALOG = RESOURCES / "AarisExpansion/AarisExpansionCatalog.asset"
PREFABS = RESOURCES / "AarisBuildings"


def guarded_body(source, guard):
    """Return the exact C# brace block belonging to a known if statement."""
    where = source.index(guard)
    opening = source.index("{", where + len(guard))
    depth = 1
    i = opening + 1
    while depth:
        if i >= len(source):
            raise AssertionError("Unclosed guarded block")
        if source[i] == "{":
            depth += 1
        elif source[i] == "}":
            depth -= 1
        i += 1
    return source[opening + 1 : i - 1]


class OpenCombatHouseContracts(unittest.TestCase):
    def test_four_modular_sites_have_empty_openings_by_default(self):
        modular = MODULAR.read_text(encoding="utf-8")
        expansion = EXPANSION.read_text(encoding="utf-8")
        plan = json.loads(PLAN.read_text(encoding="utf-8"))
        interactive = [s for s in plan["sites"] if s.get("interactive")]
        self.assertEqual(len(interactive), 4)
        self.assertEqual({s["prefabKey"] for s in interactive},
                         {"cottage", "bungalow", "detached"})
        self.assertIn("GameObject originalPrefab,bool includePanels = false)",
                      modular)
        self.assertIn("!Prepare(originalPrefab, includePanels)", modular)
        self.assertIn("Front(t,width,depth,h,player,includePanels);", modular)
        self.assertIn("Back(t,width,depth,h,includePanels);", modular)
        self.assertIn("AarisModularHouse.Create(position, rotation", expansion)
        # The current battle-royale requirement removes door leaves and glass
        # from every site, including the four former interactive fallbacks.
        self.assertIn("transform, interactionTarget, prefab,", expansion)
        self.assertIn("includePanels: false)", expansion)
        self.assertNotIn("includePanels: true)", expansion)
        self.assertNotIn("transform, interactionTarget, prefab, true)", expansion)

        window = modular.split("private static void Window(", 1)[1].split(
            "private static void Front(", 1)[0]
        door = modular.split("private static void Front(", 1)[1].split(
            "private static void Back(", 1)[0]
        self.assertIn('new GameObject(id + "_WindowBreakable")',
                      guarded_body(window, "if (includePanels)"))
        self.assertIn('new GameObject("AutomaticBreakableDoorHinge")',
                      guarded_body(door, "if (includePanels)"))
        self.assertIn("AddComponent<AarisBreakablePanel>()",
                      guarded_body(window, "if (includePanels)"))
        self.assertIn("AddComponent<AarisBreakablePanel>()",
                      guarded_body(door, "if (includePanels)"))
        self.assertIn("Window(root,x,z,i==0?\"FrontLeft\":\"FrontRight\",includePanels);",
                      door)
        self.assertIn('Window(root,0f,z,"Rear",includePanels);', modular)
        # A false default means no transparent glass mesh/collider or door
        # panel/hinge is created on the actual default four-site path.
        self.assertIn("if (includePanels)", modular.split(
            "private static bool Prepare(", 1)[1].split(
            "private static Material Match(", 1)[0])
        self.assertRegex(modular, r"if \(includePanels\)\s+door = Match")

    def test_interactive_door_swings_and_keeps_real_collider(self):
        modular = MODULAR.read_text(encoding="utf-8")
        panel = (SCRIPTS / "AarisBreakablePanel.cs").read_text(encoding="utf-8")
        front = modular.split("private static void Front(", 1)[1].split(
            "private static void Back(", 1)[0]
        self.assertIn('new GameObject("AutomaticBreakableDoorHinge")', front)
        self.assertIn('GameObject leaf = Box(hinge.transform,"RealDoorLeaf",', front)
        self.assertIn("leaf.transform,leaf.GetComponent<BoxCollider>(),player,true,85f,root);", front)
        self.assertIn("private const float NearRadius = 3.2f;", panel)
        self.assertIn("transform.localRotation = Quaternion.Euler(0f, currentAngle, 0f);", panel)
        self.assertIn("if (!shouldOpen && Mathf.Abs(currentAngle) > .01f)", panel)
        self.assertIn("if (now < nextBlockedDoorCheck) shouldOpen = true;", panel)
        self.assertIn("else if (ClosingBlocked())", panel)
        self.assertIn("nextBlockedDoorCheck = now + 0.125f;", panel)
        self.assertLess(panel.index("else if (ClosingBlocked())"),
                        panel.index("nextBlockedDoorCheck = now + 0.125f;"))
        self.assertIn("if (solid != null) solid.enabled = false;", panel)
        # Closed-leaf center must determine BOTH proximity and safe closing.
        # The hinge's X offset must not shift the activation volume.
        self.assertIn("leaf.position : transform.position;", panel)
        self.assertIn("house.InverseTransformPoint(closedLeafCenter)", panel)
        self.assertIn("Vector3 middle = worldDoorwayCenter;", panel)
        query = panel.split("private bool ClosingBlocked()", 1)[1].split("public void ApplyDamage", 1)[0]
        self.assertNotIn("new Collider[", panel.split("private bool ClosingBlocked()", 1)[0])
        self.assertLess(query.index("if (blockers == null) blockers = new Collider[16];"),
                        query.index("Physics.OverlapBoxNonAlloc"))
        self.assertLess(query.index("if (hits >= blockers.Length)"),
                        query.index("if (crowdedBlockers == null) crowdedBlockers = new Collider[64];"))
        self.assertIn("Collider[] candidates = blockers;", panel)
        self.assertIn("candidates = crowdedBlockers;", panel)
        self.assertIn("if (hits >= crowdedBlockers.Length)", panel)
        self.assertIn("candidates = Physics.OverlapBox(middle, halfExtents,", panel)
        self.assertIn("var hit = candidates[i];", panel)
        self.assertNotIn("if (hits >= blockers.Length) return true;", panel)

    def test_openings_retain_walls_and_fit_player(self):
        src = MODULAR.read_text(encoding="utf-8")
        self.assertIn("WallSection(root,left,right,DoorHeight,height,z);", src)
        self.assertIn("WallSection(root,left,right,0f,Sill,z);", src)
        self.assertIn("WallSection(root,left,right,Sill+WindowHeight,height,z);",
                      src)
        self.assertIn("private const float DoorWidth = 1.52f, DoorHeight = 2.34f;",
                      src)
        self.assertGreater(1.52, 2 * 0.35, "Player capsule must fit doorway")
        self.assertGreater(2.34, 1.78, "Player must fit below door lintel")
        self.assertIn("FlatRoofWithRealCollider", src)
        self.assertIn("FloorWithRealCollider", src)
        self.assertIn("WestSolidWall", src)
        self.assertIn("EastSolidWall", src)

    def test_static_batching_and_roof_shape_contracts(self):
        src = MODULAR.read_text(encoding="utf-8")
        for term in ("PitchedRoof(t,width,depth,h,owned);",
                     "CombineStaticSurfaces(t,owned);",
                     "combined.CombineMeshes(", "combined.UploadMeshData(true);",
                     "mesh.RecalculateNormals();"):
            self.assertIn(term, src)
        self.assertIn("source.isReadable", src)
        self.assertIn("new Dictionary<Material, List<CombineInstance>>()", src)

    def test_existing_local_cc0_prefabs_are_stored_and_physically_bounded(self):
        self.assertEqual(len(json.loads(PLAN.read_text())["sites"]), 23)
        for name, expected_guid in (("OpenCottage", "64f3de8b33ff288b5ac880b2c5287fc6"),
                                    ("OpenBungalow", "2d0579356206d6006a0bfc34e9e56ffe"),
                                    ("OpenDetached", "0beffc006563d8d93a6a2bd4b5b2a9fc")):
            with self.subTest(name=name):
                prefab = PREFABS / (name + ".prefab")
                text = prefab.read_text(encoding="utf-8")
                self.assertTrue(text.startswith("%YAML"))
                self.assertNotIn("version https://git-lfs", text)
                self.assertEqual(text.count("MeshRenderer:"), 1)
                self.assertEqual(text.count("MeshFilter:"), 1)
                self.assertEqual(text.count("MeshCollider:"), 1)
                self.assertIn("m_Convex: 0", text)
                self.assertNotIn("RealDoorLeaf", text)
                self.assertNotIn("ShootableGlass", text)
                meta = (PREFABS / (name + ".prefab.meta")).read_text()
                guid = re.search(r"(?m)^guid:\s*([0-9a-f]{32})$", meta)
                self.assertIsNotNone(guid)
                self.assertEqual(guid.group(1), expected_guid, "Original open-house GUID changed")
                # These original open prefabs remain preserved assets. The active
                # catalog now references the sixteen terrain-authored replacements.

    def test_current_catalog_uses_baked_open_houses_without_legacy_dependencies(self):
        self.assertEqual(len(assert_baked_architecture_catalog(self)), 18)


    def test_saved_scene_house_colliders_can_reenter_streaming(self):
        # Regression for 56 native MeshColliders serialized with m_Enabled:0
        # while AarisNearbyColliders.Awake() intentionally skips disabled
        # colliders. Such walls would remain permanently non-solid in play.
        scene = (ROOT / "Assets/TerrainDemoScene_URP/Scenes/"
                 "TerrainDemoScene.unity").read_text(encoding="utf-8")
        sections = re.split(r"(?=^--- !u!)", scene, flags=re.MULTILINE)
        gameobjects = {}
        colliders = []
        streamer = None
        for section in sections:
            match = re.match(r"--- !u!(\d+) &([-\d]+)", section)
            if not match:
                continue
            component_type, object_id = int(match.group(1)), match.group(2)
            owner = re.search(r"(?m)^  m_GameObject: \{fileID: ([-\d]+)\}", section)
            if component_type == 1:
                name = re.search(r"(?m)^  m_Name: (.*)$", section)
                if name:
                    gameobjects[object_id] = name.group(1)
            elif component_type == 64 and owner:
                colliders.append((object_id, owner.group(1), section))
            elif component_type == 114 and (
                "guid: f99aebde001f56119c583c593f64c271" in section
            ):
                streamer = section

        self.assertIsNotNone(streamer, "Missing authored collider streamer")
        tracked = set(re.findall(
            r"(?m)^  - \{fileID: ([-\d]+)\}", streamer
        ))
        tracked_meshes = [
            (object_id, gameobjects.get(go, "<unknown>"), section)
            for object_id, go, section in colliders if object_id in tracked
        ]
        self.assertGreaterEqual(len(tracked_meshes), 90)
        disabled = [
            (name, object_id) for object_id, name, section in tracked_meshes
            if re.search(r"(?m)^  m_Enabled: 0$", section)
        ]
        self.assertEqual(disabled, [], f"Phantom house mesh colliders: {disabled}")
        missing_mesh = [
            (name, object_id) for object_id, name, section in tracked_meshes
            if "m_Mesh: {fileID: 0}" in section or
               "m_Mesh: {fileID: 0," in section
        ]
        self.assertEqual(missing_mesh, [])
        self.assertIn("target: {fileID: 201417}", streamer)
        runtime = (SCRIPTS / "AarisNearbyColliders.cs").read_text(encoding="utf-8")
        self.assertIn("if (c == null || !c.enabled) return;", runtime)
        refresh = runtime.split("private void RefreshNow(bool forcePhysicsSync)", 1)[1].split(
            "private void FlushPendingColliderReleases()", 1)[0]
        self.assertEqual(refresh.count("if (!enabled)"), 2)
        self.assertEqual(refresh.count("c.enabled = true;"), 2)
        guarded = refresh.split("if (!enabled)", 1)[1].split("c.enabled = true;", 1)[0]
        self.assertIn("AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();", guarded)
        # Rebuilding the map must not silently revert #505's native fix.
        # Gate ALL distant colliders at runtime, only AFTER the streamer
        # has indexed their local geometry in Awake.
        generator = (ROOT / "Tools/MapBuild/mobile_review.py").read_text(
            encoding="utf-8")
        self.assertIn("d['m_Enabled']=1", generator)
        self.assertIn("initially_disabled=0", generator)
        self.assertNotIn("d['m_Enabled']=int(dx*dx+dz*dz<=55*55)", generator)

    def test_native_house_baker_preserves_unsaved_editor_scenes(self):
        src = (ROOT / "Assets/AarisWorld/Editor/AarisGpt6OpenEntrySceneBaker.cs").read_text(encoding="utf-8")
        self.assertIn("SceneManager.sceneCount", src)
        self.assertIn("SceneManager.GetSceneAt(i)", src)
        self.assertIn("openScene.IsValid() && openScene.isDirty", src)
        self.assertIn("UNSAVED_OPEN_SCENE_BLOCKED", src)
        self.assertLess(src.index("openScene.isDirty"),
                        src.index("EditorSceneManager.OpenScene"))



if __name__ == "__main__":
    unittest.main(verbosity=2)
