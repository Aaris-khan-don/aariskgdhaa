#!/usr/bin/env python3
"""Offline automotive polish regression; not proof of a Unity render or drive."""
import json
import math
import re
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
WORLD = (ROOT / "Assets/AarisWorld/Scripts/AarisVehicleWorld.cs").read_text()
MOTOR = (ROOT / "Assets/AarisWorld/Scripts/AarisVehicleMotor.cs").read_text()
SESSION = (ROOT / "Assets/AarisWorld/Scripts/AarisVehicleSession.cs").read_text()
AUTOMOTIVE_INPUT = (ROOT / "Assets/Resources/AarisAutomotiveInput.hlsl").read_text()
AUTOMOTIVE_LIGHTING = (ROOT / "Assets/Resources/AarisAutomotiveLighting.hlsl").read_text()
CATALOG = json.loads((ROOT / "Assets/Resources/AarisVehicles/vehicle_catalog.json").read_text())


class AutomotiveRefinement(unittest.TestCase):
    def test_catalog_has_distinct_stroke_profiles_and_safe_bounds(self):
        ride = {v["id"]: v["suspensionTravelScale"] for v in CATALOG["vehicles"]}
        self.assertEqual(len(CATALOG["vehicles"]), 4)
        self.assertEqual(set(ride), {"Hatchback", "SUV", "GT", "Utility"})
        self.assertLess(ride["GT"], ride["Hatchback"])
        self.assertGreater(ride["SUV"], ride["Hatchback"])
        self.assertGreater(ride["Utility"], ride["SUV"])
        self.assertLessEqual(max(ride.values()), 1.25)
        for factor in ride.values():
            stroke = min(.31, max(.18, .24 * factor))
            self.assertTrue(math.isfinite(stroke))
            self.assertGreaterEqual(stroke, .18)
            self.assertLessEqual(stroke, .31)
        self.assertIn("motor.ConfigureHandling(record.type.drivetrain,", WORLD)
        self.assertIn("record.type.steeringScale, record.type.suspensionTravelScale)", WORLD)
        self.assertIn("wheel.suspensionDistance * travelScale", MOTOR)
        self.assertIn("spring.spring *= springScale / Mathf.Sqrt(travelScale)", MOTOR)
        self.assertIn("spring.damper /= Mathf.Sqrt(travelScale)", MOTOR)

    def test_tire_feedback_preserves_wheel_authority(self):
        section = MOTOR.split("private void FixedUpdate()", 1)[1].split(
            "private void ApplyAckermannSteering(", 1)[0]
        self.assertIn("previousTyreSlip", section)
        self.assertIn("float slipBlend =", section)
        self.assertIn("float steeringRateScale =", section)
        self.assertIn("Mathf.Lerp(1f, .82f, slipBlend)", section)
        self.assertIn("Mathf.Lerp(1f, .63f, speedBlend)", section)
        self.assertIn("ApplyAckermannSteering(smoothSteer)", section)
        self.assertNotIn("body.linearVelocity =", section)
        for speed in (0, 10, 25, 100):
            speed01 = max(0, min(1, (speed - 10) / 15))
            steer_rate = 1 - .37 * speed01
            self.assertGreaterEqual(steer_rate, .63)
            self.assertLessEqual(steer_rate, 1)

    def test_mass_aware_roll_and_no_airborne_suction(self):
        motor = MOTOR
        configure = motor.split("public void Configure(string id,", 1)[1].split(
            "private static float SafeHandlingScale(", 1)[0]
        antiroll = motor.split("private void ApplyAntiRoll(", 1)[1].split(
            "private void OnDisable()", 1)[0]
        step = motor.split("private void FixedUpdate()", 1)[1].split(
            "private void ApplyAckermannSteering(", 1)[0]
        self.assertIn("AntiRollStrength = 4800f", motor)
        self.assertIn("antiRollMassScale = Mathf.Clamp(", configure)
        self.assertIn("Mathf.Sqrt(body.mass / 1250f), .85f, 1.24f", configure)
        self.assertIn("groundedWheelCount = 0;", step)
        self.assertEqual(antiroll.count("groundedWheelCount++;"), 2)
        self.assertEqual(antiroll.count("GetGroundHit(out WheelHit"), 2)
        self.assertIn("effectiveAntiRoll = AntiRollStrength * antiRollMassScale", antiroll)
        self.assertIn("if (planarSpeed > 6f && groundedWheelCount >= 2 &&", step)
        self.assertIn("groundedAxleMask == 3", step)
        self.assertNotIn("Physics.Raycast(", step)
        for mass in (850, 1050, 1250, 1650, 1950, 2300):
            factor = max(.85, min(1.24, math.sqrt(mass / 1250)))
            self.assertTrue(.85 <= factor <= 1.24)
            self.assertTrue(math.isfinite(4800 * factor))
        for velocity in (0, 6, 12, 28):
            for grounded in range(5):
                applies = velocity > 6 and grounded >= 2
                if grounded == 0:
                    self.assertFalse(applies)

    def test_shared_pbr_textures_no_per_frame_allocations(self):
        method = WORLD.split("private Material AuthoredUrpMaterial(", 1)[1].split(
            "private void ApplyAuthoredMaterials(", 1)[0]
        masks = WORLD.split("private static bool TryGetAuthoredPaintMask(", 1)[1].split(
            "private static bool ConfigureAutomotivePaint(", 1)[0]
        self.assertIn("authoredMaterialCache.TryGetValue(source, out Material cached)", method)
        self.assertIn("authoredMaterialCache[source] = polished;", method)
        self.assertIn("new Material(source)", method)
        self.assertIn("ConfigureAutomotivePaint(polished, maskMode, referenceLuma)", method)
        self.assertIn("ConfigureOpaqueVehicleGlass(polished)", method)
        self.assertIn('sourceLabel.Contains("glass") || sourceLabel.Contains("window")', method)
        self.assertRegex(method, r'if \(!paint && !separateGlass && !tyre && !rim && !trim\)\s*'
                         r'\{\s*authoredPassthroughMaterials.Add\(source\);\s*return source;\s*\}')
        self.assertIn('if (authoredPassthroughMaterials.Contains(source)) return source;', method)
        # Borrowed source assets are ready without becoming owned material copies.
        self.assertNotIn('authoredMaterialCache[source] = source;', method)
        self.assertEqual(set(re.findall(r'Contains\("([^"\n]+_body_pbr)"\)', masks)),
            {'1990s-hatchback_body_pbr','1990s-suv_body_pbr','1990s-pickup-truck_body_pbr'})
        self.assertIn('if (label.Contains("aarispaint")) return true;', masks)
        self.assertIn('source.GetTexture("_MetallicGlossMap") != null', masks)
        self.assertIn('source.IsKeywordEnabled("_METALLICSPECGLOSSMAP")', masks)
        self.assertIn('mode = 2f;', masks)
        self.assertNotIn("renderer.material", method)
        for src in ("_BaseMap", "_BumpMap", "_MetallicGlossMap"):
            self.assertIn(src, method)
        self.assertIn("foreach (Material converted in authoredMaterialCache.Values)", WORLD)
        self.assertIn('paletteMaterial.SetFloat("_Metallic", .24f);', WORLD)
        self.assertIn('wheelPaletteMaterial.SetFloat("_Smoothness", .18f);', WORLD)

    def test_service_brakes_match_direction_not_lateral_speed(self):
        apply = MOTOR.split("private void ApplyWheelForces(", 1)[1].split(
            "private static float ContinuousDriveTorque(", 1)[0]
        self.assertIn("driver != null && body != null", apply)
        self.assertIn("brake >= 500f", apply)
        self.assertIn("brake < ParkingBrakeTorque", apply)
        self.assertIn("float longitudinalSpeed = SpeedMetresPerSecond;", apply)
        self.assertIn("if (longitudinalSpeed > 2f) brakeDirection = 1;", apply)
        self.assertIn("else if (longitudinalSpeed < -2f) brakeDirection = -1;", apply)
        self.assertIn("brakeDirection != appliedServiceBrakeDirection", apply)
        self.assertIn("appliedServiceBrakeDirection = brakeDirection;", apply)
        self.assertIn("(i < 2) == (brakeDirection > 0) ? 1.12f : .88f", apply)
        self.assertNotIn("body.linearVelocity.sqrMagnitude > 4f", apply)
        for brake in (500, 1200, 3200):
            for direction in (-1, 0, 1):
                biases = [1 if direction == 0 else
                          (1.12 if (i < 2) == (direction > 0) else .88)
                          for i in range(4)]
                self.assertAlmostEqual(sum(brake * b for b in biases), 4 * brake)
        self.assertIn("appliedServiceBrakeDirection = 0;", MOTOR)

    def test_paint_uses_verified_mask_without_recolouring_other_atlas_surfaces(self):
        configure = WORLD.split("private static bool ConfigureAutomotivePaint(", 1)[1].split(
            "private static void ConfigureOpaqueVehicleGlass(", 1)[0]
        body = WORLD.split("private static void PaintVerifiedBodySlots(", 1)[1].split(
            "private void FallBackToVerifiedModel(", 1)[0]
        build = WORLD.split("private bool Build(", 1)[1].split("private void Update()", 1)[0]
        self.assertIn("record.type.preserveAuthoredUrpMaterials)", build)
        self.assertIn("ApplyAuthoredMaterials(renderers);", build)
        self.assertIn('AarisShaderCache.Find("Aaris/Mobile Automotive Lit")', configure)
        self.assertIn('material.EnableKeyword("_AARIS_AUTOMOTIVE_FINISH")', configure)
        self.assertIn('material.DisableKeyword("_CLEARCOAT")', configure)
        self.assertIn('material.DisableKeyword("_CLEARCOATMAP")', configure)
        self.assertIn('material.SetFloat("_AarisPaintMaskMode", maskMode)', configure)
        self.assertIn('if (!automotive && (!separatePaint || bodyAtlas || civilianPaint)) continue;', body)
        self.assertIn('block.SetColor(automotive ? "_AarisPaintColor" : "_BaseColor",', body)
        mask = AUTOMOTIVE_INPUT.split('half AarisAutomotivePaintMask(',1)[1].split(
            'inline void InitializeAarisAutomotiveSurfaceData(',1)[0]
        self.assertIn('metallicSample.g', mask)
        self.assertNotIn('SAMPLE_TEXTURE2D', mask)
        self.assertIn('paintMask = AarisAutomotivePaintMask(uv, specGloss);', AUTOMOTIVE_INPUT)
        for field, original, paint in (('albedo','outSurfaceData.albedo','pigment'),
                                      ('metallic','outSurfaceData.metallic','saturate(_AarisPaintMetallic)'),
                                      ('smoothness','outSurfaceData.smoothness','saturate(_AarisPaintSmoothness)')):
            self.assertIn(f'outSurfaceData.{field} = lerp({original}, {paint}, paintMask);', AUTOMOTIVE_INPUT)
        self.assertNotIn("new Material(", body)
        self.assertNotIn("renderer.material", body)

    def test_ruby_lens_classifies_original_atlas_only_inside_mode2_optics(self):
        helper = AUTOMOTIVE_INPUT.split('half3 AarisAutomotiveRubyLens(', 1)[1].split(
            'inline void InitializeAarisAutomotiveSurfaceData(', 1)[0]
        mode2 = AUTOMOTIVE_INPUT.split(
            'if (_AarisPaintMaskMode >= 1.5h && _AarisPaintMaskMode < 2.5h)', 1)[1]
        for required in ('max(authoredColor.r, 0.01h)',
                         'authoredColor.r - max(authoredColor.g, authoredColor.b)',
                         'max(authoredColor.g - authoredColor.b, 0.0h)',
                         '* saturate(lensMask)',
                         'return lerp(lensBase, ruby, rubyCoverage);'):
            self.assertIn(required, helper)
        self.assertIn('lensMask = saturate(specGloss.b) * (1.0h - paintMask);', mode2)
        self.assertIn('AarisAutomotiveRubyLens(outSurfaceData.albedo, albedoAlpha.rgb, lensMask)', mode2)
        self.assertEqual(AUTOMOTIVE_INPUT.count('AarisAutomotiveRubyLens('), 2)
        self.assertNotIn('SAMPLE_TEXTURE', helper)
        self.assertNotIn('_AarisPaintColor', helper)

    def test_ruby_lens_numeric_atlas_probes_preserve_amber_clear_and_paint(self):
        # Read the response constants from the production helper, then exercise
        # independently selected native atlas colors in shader-linear space.
        # These are color-selection checks, not compiled GPU or photo evidence.
        helper = AUTOMOTIVE_INPUT.split('half3 AarisAutomotiveRubyLens(', 1)[1].split(
            'inline void InitializeAarisAutomotiveSurfaceData(', 1)[0]
        limits = {key: (float(a), float(b)) for a, b, key in re.findall(
            r'smoothstep\(([.0-9]+)h, ([.0-9]+)h, (redDominance|amberSeparation)\)', helper)}
        tint = tuple(map(float, re.search(
            r'half3 ruby = lensBase.r \* half3\(([.0-9]+)h, ([.0-9]+)h, ([.0-9]+)h\)', helper).groups()))
        self.assertEqual(set(limits), {'redDominance', 'amberSeparation'})

        def linear(rgb):
            return tuple(x / 255 / 12.92 if x / 255 <= .04045 else
                         ((x / 255 + .055) / 1.055) ** 2.4 for x in rgb)

        def smooth(bounds, value):
            a, b = bounds
            x = min(1, max(0, (value - a) / (b - a)))
            return x * x * (3 - 2 * x)

        def response(authored, coverage=1, base=None):
            base = authored if base is None else base
            r, g, b = authored
            denom = max(r, .01)
            weight = smooth(limits['redDominance'], (r - max(g, b)) / denom)
            weight *= 1 - smooth(limits['amberSeparation'], max(g - b, 0) / denom)
            weight *= min(1, max(0, coverage))
            return tuple(a * (1 - weight) + base[0] * t * weight for a, t in zip(base, tint))

        # Exact selected tail pixels: Hatch (1790,570), SUV (939,64), Pickup
        # (57,856); original broader SUV coral is also covered deliberately.
        for rgb in ((230,118,104), (239,123,108), (214,128,105)):
            before = linear(rgb); after = response(before)
            self.assertGreater(after[0], before[0] * .85)
            self.assertLess(after[0], before[0])
            self.assertLess(after[1], after[0] * .04)
            self.assertLess(after[2], after[0] * .05)
            self.assertTrue(all(math.isfinite(x) and 0 <= x <= 1 for x in after))
            self.assertEqual(response(before, 0), before)  # no lamp / full paint
            half = response(before, .5)
            self.assertTrue(all(min(a,b) <= h <= max(a,b) for a,b,h in zip(before,after,half)))

        # Actual selected amber and clear pixels from all three original atlases,
        # plus blue optics and neutral/black edges. Preserve them under any paint
        # tint because classification uses the authored atlas, not painted RGB.
        for rgb in ((246,180,146), (240,186,142), (247,184,140),
                    (217,238,241), (220,240,241), (80,140,220),
                    (0,0,0), (128,128,128)):
            authored = linear(rgb)
            self.assertEqual(response(authored), authored)
            altered = (.25, .015, .02)
            self.assertEqual(response(authored, .9, altered), altered)

    def test_factory_profiles_keep_a_rough_base_beneath_the_clearcoat(self):
        for profile in (
            'case "Hatchback": metallic = .22f; smoothness = .59f; coat = .44f;',
            'case "SUV": metallic = .25f; smoothness = .61f; coat = .49f;',
            'case "GT": metallic = .31f; smoothness = .59f; coat = .51f;',
            'case "Utility": metallic = .17f; smoothness = .58f; coat = .42f;',
        ):
            self.assertIn(profile, WORLD)
        profiles = WORLD.split("private static void PaintVerifiedBodySlots(", 1)[1].split(
            "var renderers =", 1)[0]
        values = re.findall(r'case "(Hatchback|SUV|GT|Utility)": metallic = ([.0-9]+)f; smoothness = ([.0-9]+)f; coat = ([.0-9]+)f;', profiles)
        self.assertEqual(len(values), 4)
        for name, metallic, smoothness, coat in values:
            self.assertTrue(all(math.isfinite(float(x)) for x in (metallic, smoothness, coat)))
            self.assertTrue(.10 <= float(metallic) <= .35, name)
            self.assertTrue(.50 <= float(smoothness) <= .75, name)
            # The metallic base remains broader than the unchanged neutral coat.
            self.assertLess(float(smoothness), .84, name)
        self.assertIn('material.SetFloat("_ClearCoatSmoothness", .84f);', WORLD)

    def test_analytic_coat_flop_and_cavity_reuse_existing_surface_data(self):
        lighting = AUTOMOTIVE_LIGHTING
        self.assertIn("AarisAutomotiveHorizon", lighting)
        self.assertIn("_AarisPaintMetallic * paintMask", lighting)
        self.assertIn("(1.0h - surfaceData.occlusion) * 1.5h", lighting)
        self.assertIn("varianceRoughness", lighting)
        self.assertIn("half3 reflected = reflect(", lighting)
        self.assertIn("0.045h + 0.065h * reflected.x", lighting)
        self.assertIn("half3 horizonTint = lerp(", lighting)
        self.assertIn("broadHorizon * horizonTint", lighting)
        self.assertIn("peak - 0.90h", lighting)
        self.assertNotIn("SAMPLE_TEXTURE2D", lighting)
        self.assertNotIn("_CameraDepthTexture", lighting)
        self.assertNotIn("abs(reflectedY - 0.065h)", lighting)

    def test_body_wear_retains_spawn_paint_and_indexed_property_overrides(self):
        wear = MOTOR.split("public void ConfigureBodyWear(", 1)[1].split(
            "public void ConfigureRearTyreTraces(", 1)[0]
        spawn = WORLD.split("private static void PaintVerifiedBodySlots(", 1)[1].split(
            "private void FallBackToVerifiedModel(", 1)[0]
        helper = WORLD.split("internal static Color SelectPaintTint(", 1)[1].split(
            "private static void PaintVerifiedBodySlots(", 1)[0]
        self.assertIn("Color fresh = AarisVehicleWorld.SelectPaintTint(", wear)
        self.assertIn("SelectPaintTint(material, paint, bodyAtlas, civilianPaint)", spawn)
        self.assertIn('if (UsesAutomotivePaint(material))', helper)
        self.assertIn('if (bodyAtlas || civilianPaint) return original;', helper)
        self.assertIn("? paint : Color.Lerp(original, paint, .85f)", helper)
        self.assertIn("fresh = fresh, atlas = atlas, civilian = sedan, automotive = automotive", wear)
        self.assertIn("if (!automotive && (!separate || atlas || sedan)) continue;", wear)
        # Zero damage starts at the shared spawn swatch; wear changes the paint
        # property only and merges the existing indexed metallic/coat overrides.
        self.assertIn("float fade = Mathf.Clamp01(damage01 / .85f);", wear)
        self.assertIn("float darkness = Mathf.Lerp(1f,", wear)
        self.assertIn("Color fresh = entry.fresh;", wear)
        self.assertIn("fresh.g * darkness, fresh.b * darkness, fresh.a", wear)
        self.assertIn("entry.renderer.GetPropertyBlock(bodyPaintBlock, entry.index)", wear)
        self.assertIn('bodyPaintBlock.SetColor(entry.automotive ? "_AarisPaintColor" : "_BaseColor", worn)', wear)
        self.assertIn("entry.renderer.SetPropertyBlock(bodyPaintBlock, entry.index)", wear)
        self.assertNotIn('entry.material.Set', wear)
        self.assertNotIn("new Material(", wear)

    def test_grounded_aero_load_is_mass_bounded_without_duplicate_queries(self):
        step = MOTOR.split("private void FixedUpdate()", 1)[1].split(
            "private void ApplyAckermannSteering(", 1)[0]
        dynamics = MOTOR.split("private void SampleBodyDynamics()", 1)[1].split(
            "private void UpdateVisualBodyDynamics()", 1)[0]
        self.assertIn("if (planarSpeed > 6f && groundedWheelCount >= 2 &&", step)
        self.assertIn("groundedAxleMask == 3", step)
        self.assertIn("body.mass *", step)
        self.assertIn("Mathf.Min(3.5f, .007f * planarSpeed * planarSpeed)", step)
        self.assertIn("int grounded = groundedWheelCount;", dynamics)
        self.assertNotIn(".isGrounded", dynamics)
        self.assertNotIn("Physics.Raycast(", step)
        for mass in (850, 1040, 1250, 1650, 2050, 2300):
            for speed in (0, 6, 10, 20, 25, 28):
                force = mass * min(3.5, .007 * speed * speed)
                self.assertLessEqual(force / mass, 3.5)
                self.assertGreaterEqual(force, 0)

    def test_camera_uses_velocity_but_keeps_wall_sweep(self):
        camera = SESSION.split("private void FollowCarCamera()", 1)[1].split(
            "private void ClearHeldDrivingInput()", 1)[0]
        self.assertIn("car.DrivingVelocityWorld", camera)
        self.assertIn("Vector3.ClampMagnitude(planarTravel * .035f, .75f)", camera)
        self.assertIn("Physics.SphereCastNonAlloc", camera)
        self.assertIn("followCamera.transform.position = next;", camera)
        self.assertIn("Vector3.SmoothDamp(", camera)
        self.assertIn("Vector3.ProjectOnPlane(\n                vehicle.forward, Vector3.up);", camera)
        self.assertIn("lastChaseHeading * chaseDistance", camera)
        self.assertNotIn("vehicle.forward * chaseDistance", camera)
        self.assertNotIn("new Material(", camera)


if __name__ == "__main__":
    unittest.main()
