#!/usr/bin/env python3
"""Static regression guards for deterministic authored vehicle paint and fallback.
Native Unity/Android renders and WheelCollider play tests are separate.
"""
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
WORLD = (ROOT / "Assets/AarisWorld/Scripts/AarisVehicleWorld.cs").read_text()


class VehiclePaintAndFallback(unittest.TestCase):
    def test_paint_is_stable_and_instance_scoped(self):
        self.assertIn("private static int StablePaintVariant(string pointId, string vehicleId)", WORLD)
        self.assertIn("uint hash = 2166136261u;", WORLD)
        self.assertIn("16777619u", WORLD)
        self.assertNotIn("GetHashCode()", WORLD.split("private static int StablePaintVariant(", 1)[1].split("private static void PaintVerifiedBodySlots", 1)[0].replace("String.GetHashCode is not a persistence key.", ""))
        paint = WORLD.split("private static void PaintVerifiedBodySlots(", 1)[1].split("private void FallBackToVerifiedModel(", 1)[0]
        for term in ('new MaterialPropertyBlock()', 'renderer.GetPropertyBlock(block, slot)', 'renderer.SetPropertyBlock(block, slot)',
                     'label.IndexOf("AarisPaint"', 'label.IndexOf("body_pbr"',
                     'UsesAutomotivePaint(material)',
                     'if (!automotive && (!separatePaint || bodyAtlas || civilianPaint)) continue;',
                     'block.SetColor(automotive ? "_AarisPaintColor" : "_BaseColor",'):
            self.assertIn(term, paint)
        self.assertIn('label.IndexOf("AarisCivilianSurface"', paint)
        tint = WORLD.split("internal static Color SelectPaintTint(", 1)[1].split(
            "private static void PaintVerifiedBodySlots(", 1)[0]
        self.assertIn("if (UsesAutomotivePaint(material))", tint)
        self.assertIn("return new Color(paint.r, paint.g, paint.b, 1f);", tint)
        self.assertIn('Color original = material.GetColor("_BaseColor");', tint)
        self.assertIn("if (bodyAtlas || civilianPaint) return original;", tint)
        self.assertNotIn("Color.Lerp(Color.white, paint", tint)
        self.assertNotIn("renderer.material", paint)
        self.assertNotIn("new Material(", paint)

    def test_fallback_only_for_failed_imported_art(self):
        self.assertIn("safeBodyPrefabs[i] = prefabs[i];", WORLD)
        self.assertIn("safeWheelPrefabs[i] = wheelPrefabs[i];", WORLD)
        fallback = WORLD.split("private void FallBackToVerifiedModel(", 1)[1].split("private bool Build(", 1)[0]
        self.assertIn("ReferenceEquals(prefabs[index], safeBodyPrefabs[index])", fallback)
        self.assertIn("prefabs[index] = safeBodyPrefabs[index];", fallback)
        self.assertIn("wheelPrefabs[index] = safeWheelPrefabs[index];", fallback)
        self.assertIn("useEmbeddedAuthoredWheels = false;", fallback)
        build = WORLD.split("private bool Build(", 1)[1].split("private void Update()", 1)[0]
        for failure in ("renderer check", "visual bounds", "model orientation", "model scale", "wheel attachment"):
            self.assertIn(f'FallBackToVerifiedModel(typeIndex, "{failure}")', build)
        self.assertLess(build.index("PaintVerifiedBodySlots(renderers, record)"), build.index("TryGetVisualBoundsLocal(root.transform, out Bounds bounds)"))

    def test_urp_body_paint_assets_exist(self):
        assets = list((ROOT / "Assets/Resources/AarisVehicles/Authored").glob("PBR_*/*body_pbr.mat"))
        self.assertEqual(len(assets), 5)
        for a in assets:
            self.assertIn("m_EnableInstancingVariants: 1", a.read_text())


    def test_premium_palette_and_panel_only_clearcoat(self):
        palette = WORLD.split("private static readonly Color[] BodyPaintColours =", 1)[1].split("private static int StablePaintVariant(", 1)[0]
        self.assertEqual(palette.count("new Color("), 8)
        for shade in ("ceramic pearl", "satin titanium", "graphite blue steel", "deep burgundy", "navy sapphire", "muted olive", "antique champagne", "dark petrol teal"):
            self.assertIn(shade, palette)
        paint = WORLD.split("private static void PaintVerifiedBodySlots(", 1)[1].split("private void FallBackToVerifiedModel(", 1)[0]
        self.assertIn("if (automotive)", paint)
        finish = paint.split("if (automotive)", 1)[1].split("else", 1)[0]
        for term in ('block.SetFloat("_AarisPaintMetallic", metallic)',
                     'block.SetFloat("_AarisPaintSmoothness", smoothness)',
                     'block.SetFloat("_ClearCoatMask", coat)'):
            self.assertIn(term, finish)
        self.assertIn('block.SetFloat("_Smoothness"', paint)
        self.assertIn('block.SetFloat("_Metallic"', paint)
        self.assertLess(paint.index("if (!automotive && (!separatePaint || bodyAtlas || civilianPaint)) continue;"), paint.index("if (automotive)"))
        self.assertNotIn("renderer.material", paint)
        self.assertNotIn("new Material(", paint)


if __name__ == "__main__":
    unittest.main()
