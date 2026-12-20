#!/usr/bin/env python3
"""Offline real-metre vehicle scale/paint/tyre positioning contracts.

These are geometric and source tests, NOT native Unity or Android screenshots.
"""
import json
import math
import re
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
WORLD = (ROOT / "Assets/AarisWorld/Scripts/AarisVehicleWorld.cs").read_text()
MOTOR = (ROOT / "Assets/AarisWorld/Scripts/AarisVehicleMotor.cs").read_text()
CATALOG = json.loads((ROOT / "Assets/Resources/AarisVehicles/vehicle_catalog.json").read_text())
LAYOUT = json.loads((ROOT / "Docs/MAP_LAYOUT.json").read_text())
CANDIDATES = json.loads((ROOT / "Assets/Resources/AarisVehicles/vehicle_candidates.json").read_text())

DIMENSIONS = {
    "Hatchback": (2.02, 4.28), "SUV": (2.15, 4.80),
    "GT": (2.08, 4.48), "Utility": (2.15, 5.42),
}


def parking_building_gap(point, half_width, half_length, building):
    """Independent separating-axis gap: oriented parking box vs map AABB."""
    angle = math.radians(point["yaw"])
    right = (math.cos(angle), -math.sin(angle))
    forward = (math.sin(angle), math.cos(angle))
    x0, z0, x1, z1 = building["aabb_xz_m"]
    delta = ((x0 + x1) / 2 - point["x"], (z0 + z1) / 2 - point["z"])
    building_half = ((x1 - x0) / 2, (z1 - z0) / 2)
    gaps = []
    for axis in ((1., 0.), (0., 1.), right, forward):
        building_radius = sum(h * abs(a) for h, a in zip(building_half, axis))
        vehicle_radius = (half_width * abs(sum(a * b for a, b in zip(axis, right))) +
                          half_length * abs(sum(a * b for a, b in zip(axis, forward))))
        gaps.append(abs(sum(a * b for a, b in zip(delta, axis))) - building_radius - vehicle_radius)
    return max(gaps)


class RealMetreVehicleFit(unittest.TestCase):
    def test_all_four_vehicle_archetypes_fit_road_without_flattening(self):
        self.assertEqual(len(CATALOG["vehicles"]), 4)
        self.assertEqual({v["id"] for v in CATALOG["vehicles"]}, set(DIMENSIONS))
        for v in CATALOG["vehicles"]:
            width, length = DIMENSIONS[v["id"]]
            self.assertAlmostEqual(v["referenceWidthMetres"], width)
            self.assertAlmostEqual(v["referenceLengthMetres"], length)
            self.assertGreater(width, 1.60)
            self.assertGreater(length, 3.35)
            # Per-class road-clearance overlap follows these proportions.
            self.assertLessEqual(width, 2.15)
            self.assertLess(length, 5.50)
            # The saved playable avatar measures 1.78 metres tall.
            # A 2.15 m wide SUV/pickup envelope is 1.208 avatar heights;
            # the former 1.18 ratio silently imposed the old 2.10 m cap.
            self.assertGreater(width / 1.78, .90)
            self.assertLess(width / 1.78, 1.21)
            self.assertLess(width / length, .60)
        self.assertLess(DIMENSIONS["Hatchback"][1], DIMENSIONS["GT"][1])
        self.assertGreater(DIMENSIONS["Utility"][1], DIMENSIONS["GT"][1])
        self.assertGreater(DIMENSIONS["SUV"][0], DIMENSIONS["Hatchback"][0])

    def test_uniform_scale_preserves_body_and_axle_aspect(self):
        fit = WORLD.split("private bool Build(", 1)[1].split(
            "private void Update()", 1)[0]
        self.assertIn("referenceWidthMetres", WORLD)
        self.assertIn("referenceLengthMetres", WORLD)
        self.assertIn("Mathf.Clamp(widthMetres, 1.65f, 2.15f)", fit)
        self.assertIn("Mathf.Clamp(lengthMetres, 3.35f, 5.50f)", fit)
        self.assertIn("Mathf.Min(widthMetres / bounds.size.x,", fit)
        self.assertIn("lengthMetres / bounds.size.z)", fit)
        uniform = fit.split("float uniform = Mathf.Clamp(scale, .01f, 50f);", 1)[1].split(
            "Vector3 measuredPosition =", 1)[0]
        self.assertIn("mesh.transform.localScale *= uniform;", uniform)
        self.assertIn("bounds = ScaleVehicleBounds(bounds, mesh.transform.localPosition, uniform);", uniform)
        self.assertNotIn("TryGetVisualBoundsLocal(", uniform)
        # The physical fit still preserves the rolling tyre axes. A later
        # source-specific GT correction may widen only the detached body shell.
        pre_physics, post_physics = fit.split("motor.FitShellAndWheelbase(bounds);", 1)
        self.assertNotIn("mesh.transform.localScale = new Vector3(", pre_physics)
        self.assertIn("new Vector3(lateral, rolling, rolling)", pre_physics)
        self.assertEqual(fit.count("motor.FitShellAndWheelbase("), 1)
        guard = ('if (record.type.id == "GT" && record.type.useEmbeddedAuthoredWheels &&\n'
                 '                record.type.authoredModelResource == '
                 '"AarisVehicles/PremiumRoadGT/AarisRoadGT" &&')
        self.assertEqual(post_physics.count(guard), 1)
        self.assertLess(post_physics.index("motor.AttachEmbeddedWheelModels(mesh.transform, embeddedWheels)"),
                        post_physics.index("if (!wheelsAttached)"))
        self.assertLess(post_physics.index("if (!wheelsAttached)"),
                        post_physics.index(guard))
        attachment_guard = post_physics.split("if (!wheelsAttached)", 1)[1].split(guard, 1)[0]
        self.assertIn('FallBackToVerifiedModel(typeIndex, "wheel attachment")', attachment_guard)
        self.assertIn("return false;", attachment_guard)
        cosmetic = post_physics[post_physics.index(guard):].split(
            "motor.ConfigureBodyDynamics(mesh.transform);", 1)[0]
        for token in (
            'record.type.authoredModelResource == "AarisVehicles/PremiumRoadGT/AarisRoadGT"',
            "TryGetVisualBoundsLocal(root.transform, mesh.transform, out Bounds gtShell)",
            "float fit = Mathf.Clamp(widthMetres /",
            "Mathf.Max(.01f, gtShell.size.x), 1f, 1.18f)",
            "Vector3 gtBodyScale = mesh.transform.localScale;",
            "mesh.transform.localScale = new Vector3(gtBodyScale.x * fit, gtBodyScale.y, gtBodyScale.z);",
        ):
            self.assertIn(token, cosmetic)
        self.assertEqual(fit.count("mesh.transform.localScale = new Vector3("), 1)
        for forbidden in ("FitShellAndWheelbase(", "AttachEmbeddedWheelModels(",
                          "ConfigureHandling(", "WheelCollider"):
            self.assertNotIn(forbidden, cosmetic)
        for name, body_w, body_l in (
            ("Hatchback", 2.00, 4.10), ("SUV", 2.15, 5.30),
            ("GT", 2.09, 4.63), ("Utility", 2.10, 5.80),
            ("Utility", 1.81, 4.65)):
            desired_w, desired_l = DIMENSIONS[name]
            factor = min(desired_w / body_w, desired_l / body_l)
            final_w, final_l = body_w * factor, body_l * factor
            self.assertLessEqual(final_w, desired_w + 1e-8)
            self.assertLessEqual(final_l, desired_l + 1e-8)
            self.assertAlmostEqual(final_w / final_l, body_w / body_l, places=10)
            self.assertGreater(final_w, 1.60)

    def test_spawn_ground_tyre_alignment_only_for_authored_wheels(self):
        helper = WORLD.split("private static bool AlignEmbeddedTyresToRoad(", 1)[1].split(
            "private static bool HasEmbeddedWheelSet(", 1)[0]
        for token in (
            "for (int i = 0; i < 4; i++)", "Transform tyre = wheels[i];",
            "TryGetVisualBoundsLocal(", "tyreBounds.min.y",
            "maximumBottom - minimumBottom > .22f",
            "const float TyreBottomInChassis = -.71f + .10f",
            "model.localPosition += Vector3.up * offset",
        ):
            self.assertIn(token, helper)
        self.assertNotIn("Physics.Raycast", helper)
        self.assertNotIn("new Material(", helper)
        build = WORLD.split("private bool Build(", 1)[1].split(
            "private void Update()", 1)[0]
        self.assertIn("if (record.type.useEmbeddedAuthoredWheels &&\n"
                      "                !AlignEmbeddedTyresToRoad(", build)
        self.assertIn('FallBackToVerifiedModel(typeIndex, "tyre ground alignment")', build)
        self.assertLess(build.index("AlignEmbeddedTyresToRoad("),
                        build.index("motor.FitShellAndWheelbase(bounds)"))
        self.assertIn("motor.ConfigureExhaust(exhaustMaterial, bounds);", build)
        self.assertIn("Bounds lampBounds = bounds;", build)
        self.assertIn("motor.FitShellAndWheelbase(bounds);", build)
        self.assertNotIn("new Bounds(new Vector3(0f, .48f, 0f)", build)
        for min_bottom in (-.58, -.15, .02, .25):
            offset = (-.71 + .10) - min_bottom
            self.assertAlmostEqual(min_bottom + offset, -.61)
        self.assertIn("Mathf.Clamp(visualBounds.min.y + .10f, -.35f, .40f)", MOTOR)

    def test_subtle_premium_paint_and_closed_opaque_glass(self):
        paint = WORLD.split("private static readonly Color[] BodyPaintColours =", 1)[1].split(
            "private static int StablePaintVariant(", 1)[0]
        values = re.findall(r"new Color\(([^)]*)\)", paint)
        self.assertEqual(len(values), 8)
        for raw in values:
            rgb = [float(x.rstrip("f")) for x in raw.split(",")[:3]]
            self.assertTrue(all(.10 <= c <= .90 for c in rgb))
            self.assertLess(max(rgb) - min(rgb), .70)
        tint = WORLD.split("private static void PaintVerifiedBodySlots(", 1)[1].split(
            "private void FallBackToVerifiedModel(", 1)[0]
        gt_paint = tint.split('case "GT":', 1)[1].split("break;", 1)[0]
        gt_coat = float(re.search(r"coat = ([0-9.]+)f;", gt_paint)[1])
        self.assertAlmostEqual(gt_coat, .51, places=5)
        self.assertIn("if (!automotive && (!separatePaint || bodyAtlas || civilianPaint)) continue;", tint)
        self.assertIn('block.SetColor(automotive ? "_AarisPaintColor" : "_BaseColor",', tint)
        self.assertIn("renderer.SetPropertyBlock(block, slot)", tint)
        material = WORLD.split("private Material AuthoredUrpMaterial(", 1)[1].split(
            "private void ApplyAuthoredMaterials(", 1)[0]
        self.assertIn('sourceLabel.Contains("glass") || sourceLabel.Contains("window")', material)
        self.assertIn('ConfigureOpaqueVehicleGlass(polished)', material)
        glass = WORLD.split("private static void ConfigureOpaqueVehicleGlass(",1)[1].split(
            "private Material AuthoredUrpMaterial(",1)[0]
        for setting in ('material.SetFloat("_Smoothness", .82f)',
                        'material.SetFloat("_Surface", 0f)',
                        'material.SetFloat("_ZWrite", 1f)',
                        'material.SetOverrideTag("RenderType", "Opaque")',
                        'material.DisableKeyword("_SURFACE_TYPE_TRANSPARENT")',
                        'material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Geometry'):
            self.assertIn(setting, glass)
        self.assertIn("authoredMaterialCache[source] = polished", material)
        self.assertNotIn("renderer.material", material)

    def test_vendor_fbx_orientation_is_detected_before_scale(self):
        build = WORLD.split("private bool Build(", 1)[1].split(
            "private void Update()", 1)[0]
        self.assertIn("bounds.size.y > 2.75f", build)
        self.assertIn("bounds.size.x > .8f && bounds.size.z > .7f", build)
        self.assertIn("Quaternion.Euler(-90f, 0f, 0f)", build)
        self.assertIn('"source axis correction"', build)
        self.assertLess(build.index("Quaternion.Euler(-90f, 0f, 0f)"),
                        build.index("FaceEmbeddedVehicleForward("))
        self.assertLess(build.index("FaceEmbeddedVehicleForward("),
                        build.index("float scale = Mathf.Min("))
        self.assertIn("Quaternion.Euler(0f, 90f, 0f) * mesh.transform.localRotation", build)
        # A Y-up, Z-forward prefab is not rotated by this geometry test.
        shapes = (
            ((1.90, 4.9, 1.4), True),  # raw vendor car length on Y
            ((1.90, 1.4, 4.9), False),  # Unity importer already Y-up
            ((2.1, 1.8, 5.4), False),
            ((1.0, 1.6, 2.0), False),
        )
        for (x, y, z), expected in shapes:
            detected = y > 2.75 and y > max(x, z) * 1.30 and x > .8 and z > .7
            self.assertEqual(detected, expected)

    def test_map_clearance_tracks_long_pickups_not_only_sedans(self):
        resolver = WORLD.split("private bool TryResolve(", 1)[1].split(
            "private bool TryResolvePlanned(", 1)[0]
        for fragment in (
            "record.type.referenceWidthMetres",
            "record.type.referenceLengthMetres",
            "Mathf.Max(1.42f, lengthMetres * .305f)",
            "Mathf.Max(.79f, widthMetres * .405f)",
            "Mathf.Max(1.14f, widthMetres * .55f)",
            "Mathf.Max(2.35f, lengthMetres * .55f)",
            "tallBody ? .94f : .64f",
            "Physics.OverlapBoxNonAlloc",
        ):
            self.assertIn(fragment, resolver)
        self.assertIn("Mathf.Clamp(size.z * .94f, 2.35f, 5.20f)", MOTOR)
        self.assertIn("Mathf.Clamp(size.z * .322f, .92f, 1.72f)", MOTOR)
        for width, length in DIMENSIONS.values():
            half_w = max(1.14, width * .55)
            half_l = max(2.35, length * .55)
            self.assertGreaterEqual(half_w * 2, width)
            self.assertGreaterEqual(half_l * 2, length)
            self.assertLess(half_w * 2, 2.55)
            self.assertLess(half_l * 2, 6.0)
        self.assertGreater(DIMENSIONS["Utility"][1], DIMENSIONS["SUV"][1])

    def test_authored_parking_envelopes_still_clear_map_buildings(self):
        # The historical 4.7 m check is a minimum, not a fixed parking length.
        # Long vehicles already expand it through the production resolver.
        # Audit actual node positions/yaws against authored building bounds;
        # live terrain, later streamed solids and corner support remain the
        # responsibility of TryResolve's unchanged native physics checks.
        points = CANDIDATES["candidates"]
        self.assertEqual(len(points), 78)
        self.assertEqual(sum(p["kind"] == "hub" for p in points), 45)
        self.assertEqual(sum(p["kind"] == "roadside" for p in points), 33)
        self.assertIn("TargetVehicles = 44", WORLD)
        for name, (width, length) in DIMENSIONS.items():
            half_width = max(1.14, width * .55)
            half_length = max(2.35, length * .55)
            for point in points:
                gap = min(parking_building_gap(point, half_width, half_length, building)
                          for building in LAYOUT["buildings"])
                self.assertGreater(gap, 0.,
                    f"{name} clearance probe overlaps an authored building at {point['id']}")


if __name__ == "__main__":
    unittest.main(verbosity=2)
