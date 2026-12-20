#!/usr/bin/env python3
"""Guard four-style GT geometry and canonical production-capture wiring.

These source contracts do not substitute for a native capture of the selected scope.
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
        # Wide SUV/pickup envelopes use the existing production cap. Keep the
        # road budget tied to the actual 7/8 m layout and size-aware parking
        # probe, rather than retaining the former catalogue-only 2.10 m limit.
        self.assertIn("Mathf.Clamp(widthMetres, 1.65f, 2.15f)", WORLD)
        narrowest_road = min(road["width"] for road in LAYOUT["roads"])
        for item in CATALOG["vehicles"]:
            self.assertGreater(item["referenceWidthMetres"], 1.65)
            self.assertLessEqual(item["referenceWidthMetres"], 2.15)
            self.assertLess(item["referenceLengthMetres"], 5.50)
            clearance_width = 2 * max(1.14, item["referenceWidthMetres"] * .55)
            self.assertLess(2 * clearance_width, narrowest_road,
                            "Two conservative vehicle envelopes must fit the narrowest authored road")

    def test_gt_corrects_short_roof_without_elliptic_tyre_roll_plane(self):
        build = WORLD.split("private bool Build(", 1)[1].split("private void Update()", 1)[0]
        self.assertIn('record.type.id == "GT"', build)
        self.assertIn("record.type.useEmbeddedAuthoredWheels", build)
        self.assertIn("new Vector3(lateral, rolling, rolling)", build)
        self.assertIn("widthMetres / bounds.size.x", build)
        self.assertIn("lengthMetres / bounds.size.z", build)
        gt, uniform = build.split("new Vector3(lateral, rolling, rolling));", 1)[1].split(
            "float uniform = Mathf.Clamp(scale, .01f, 50f);", 1)
        self.assertIn("if (!TryGetVisualBoundsLocal(root.transform, out bounds))", gt)
        self.assertIn('FallBackToVerifiedModel(typeIndex, "model scale");', gt)
        self.assertIn("mesh.transform.localScale *= uniform;", uniform)
        self.assertIn("AlignEmbeddedTyresToRoad(root.transform, mesh.transform, embeddedWheels)", build)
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

    def test_photo_entry_keeps_one_canonical_default_five_subject_capture(self):
        self.assertIn("AarisVehicleFleetVisualQA.Capture();", PHOTO)
        self.assertNotIn("AssetDatabase.LoadAssetAtPath", PHOTO)
        self.assertNotIn("WritePng(", PHOTO)
        # Every live catalog type and the one bike must be represented once.
        subjects = re.search(r'string\[\] SubjectIds\s*=\s*\{([^}]+)\}', FLEET)
        self.assertIsNotNone(subjects)
        ids = re.findall(r'"([^"\n]+)"', subjects.group(1))
        self.assertEqual(len(ids), len(CATALOG["vehicles"]) + 1)
        self.assertEqual(set(ids), {item["id"] for item in CATALOG["vehicles"]} | {"Bike"})
        self.assertEqual(ids[-1], "Bike")
        self.assertEqual(set(ids[:-1]), {item["id"] for item in CATALOG["vehicles"]})

    def test_optional_car_scope_drives_capture_evidence_and_completion(self):
        # A car-only run must be complete for the selected scope while retaining
        # the canonical five-subject default and every native image check.
        for required in (
                'Environment.GetEnvironmentVariable("AARIS_FLEET_QA_CARS_ONLY") == "1"',
                'static int ExpectedSubjects => heroPair ? HeroFleetIndices.Length :',
                'carsOnly ? SubjectIds.Length - 1 : SubjectIds.Length;',
                'if (subjectIndex == ExpectedSubjects) { Finish(); return; }',
                'evidence.carsOnly = carsOnly;',
                'evidence.expectedSubjects = ExpectedSubjects; evidence.expectedImages = ExpectedImages;',
                'evidence.completedSubjects != ExpectedSubjects',
                'evidence.subjects.Count != ExpectedSubjects',
                'evidence.completedImages != ExpectedImages',
                '"AARIS_FLEET_NATIVE_QA_PASS subjects=" + ExpectedSubjects',
                '" Cars-only capture: Hatchback, SUV, GT and Utility; Bike is excluded."',
                '" Default fleet capture includes Hatchback, SUV, GT, Utility and Bike."',
                'Need(shot.foregroundPixels > pixels.Length / 400,',
                'Need(shot.magentaPixels < 20,'):
            self.assertIn(required, FLEET)
        image_count = FLEET.split('static int ExpectedImages', 1)[1].split('static int ViewCount(', 1)[0]
        self.assertIn('i < ExpectedSubjects', image_count)
        self.assertIn('images += ViewCount(SubjectIds[FleetIndex(i)])', image_count)
        self.assertRegex(FLEET, r'static int FleetIndex\(int \w+\)\s*=>\s*heroPair \? HeroFleetIndices\[\w+\] : \w+;')
        self.assertIn('static int ViewCount(Subject s) => ViewCount(s.id);', FLEET)
        self.assertNotIn('evidence.completedSubjects != 5', FLEET)
        self.assertNotIn('evidence.subjects.Count != 5', FLEET)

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
