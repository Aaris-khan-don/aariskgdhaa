#!/usr/bin/env python3
"""Guard four-style GT geometry and canonical production-capture wiring.

These source contracts do not substitute for the native five-subject capture.
"""
import json
import re
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
WORLD = (ROOT / "Assets/AarisWorld/Scripts/AarisVehicleWorld.cs").read_text()
PHOTO = (ROOT / "Assets/AarisWorld/Editor/AarisVehiclePhotoStudio.cs").read_text()
FLEET = (ROOT / "Assets/AarisWorld/Editor/AarisVehicleFleetVisualQA.cs").read_text()
CATALOG = json.loads((ROOT / "Assets/Resources/AarisVehicles/vehicle_catalog.json").read_text())
LAYOUT = json.loads((ROOT / "Docs/MAP_LAYOUT.json").read_text())

class BalancedGtAndFleet(unittest.TestCase):
    def test_actual_map_widths_and_four_catalog_classes(self):
        self.assertEqual(LAYOUT["size_m"], [2000, 2000])
        self.assertEqual(sorted({road["width"] for road in LAYOUT["roads"]}), [7, 8])
        names = {item["id"] for item in CATALOG["vehicles"]}
        self.assertEqual(len(CATALOG["vehicles"]), 4)
        self.assertEqual(names, {"Hatchback", "SUV", "GT", "Utility"})
        for item in CATALOG["vehicles"]:
            self.assertGreater(item["referenceWidthMetres"], 1.65)
            self.assertLessEqual(item["referenceWidthMetres"], 2.10)
            self.assertLess(item["referenceLengthMetres"], 5.50)

    def test_gt_corrects_short_roof_without_elliptic_tyre_roll_plane(self):
        build = WORLD.split("private bool Build(", 1)[1].split("private void Update()", 1)[0]
        self.assertIn('record.type.id == "GT"', build)
        self.assertIn("record.type.useEmbeddedAuthoredWheels", build)
        self.assertIn("new Vector3(lateral, rolling, rolling)", build)
        self.assertIn("widthMetres / bounds.size.x", build)
        self.assertIn("lengthMetres / bounds.size.z", build)
        self.assertIn("float uniformScale = Mathf.Clamp(scale, .01f, 50f);", build)
        self.assertIn("mesh.transform.localScale *= uniformScale", build)
        self.assertIn("AlignEmbeddedTyresToRoad(root.transform, mesh.transform)", build)
        self.assertIn("motor.FitShellAndWheelbase(bounds)", build)
        gt = next(i for i in CATALOG["vehicles"] if i["id"] == "GT")
        self.assertEqual(gt["authoredModelResource"],
                         "AarisVehicles/PremiumRoadGT/AarisRoadGT")
        source_x, source_y, source_z = 2.486, 1.189, 4.631
        lateral = gt["referenceWidthMetres"] / source_x
        rolling = gt["referenceLengthMetres"] / source_z
        self.assertLess(lateral, rolling)
        self.assertAlmostEqual(source_x * lateral, 2.08, places=4)
        self.assertAlmostEqual(source_z * rolling, 4.48, places=4)
        self.assertGreater(source_y * rolling, 1.10)
        self.assertLess(source_y * min(lateral,rolling), 1.05)

    def test_photo_entry_uses_one_canonical_five_subject_capture(self):
        self.assertIn("AarisVehicleFleetVisualQA.Capture();", PHOTO)
        self.assertNotIn("AssetDatabase.LoadAssetAtPath", PHOTO)
        self.assertNotIn("WritePng(", PHOTO)
        # Every live catalog type and the one bike must be represented once.
        subjects = re.search(r'string\[\] SubjectIds\s*=\s*\{([^}]+)\}', FLEET)
        self.assertIsNotNone(subjects)
        ids = re.findall(r'"([^"\n]+)"', subjects.group(1))
        self.assertEqual(len(ids), len(CATALOG["vehicles"]) + 1)
        self.assertEqual(set(ids), {item["id"] for item in CATALOG["vehicles"]} | {"Bike"})

    def test_body_and_wheel_review_uses_complete_production_factories(self):
        # Check the factory boundary, not a second copy of body-scale/wheel-fit maths.
        self.assertIn('Call(world, "CommitAuthoredBody",', FLEET)
        self.assertIn('Call(world, "Build",', FLEET)
        self.assertIn('Get(world, "wheelPrefabs")', FLEET)
        self.assertIn('Call(factory, "CreateBike",', FLEET)
        self.assertNotIn("AttachWheelModels(", FLEET)
        self.assertNotIn("Studio Sedan Wheels", FLEET)

if __name__ == "__main__":
    unittest.main()
