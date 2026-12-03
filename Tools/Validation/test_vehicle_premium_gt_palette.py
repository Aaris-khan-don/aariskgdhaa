#!/usr/bin/env python3
"""Source/asset regression tests. Does NOT claim a Unity/Android render."""
from pathlib import Path
import json, re, unittest

ROOT = Path(__file__).resolve().parents[2]
WORLD = (ROOT / 'Assets/AarisWorld/Scripts/AarisVehicleWorld.cs').read_text()
MOTOR = (ROOT / 'Assets/AarisWorld/Scripts/AarisVehicleMotor.cs').read_text()
CATALOG = json.loads((ROOT / 'Assets/Resources/AarisVehicles/vehicle_catalog.json').read_text())


class PremiumVehicleFleet(unittest.TestCase):
    def test_distinct_gt_uses_existing_licensed_body(self):
        vehicles = {x['id']: x for x in CATALOG['vehicles']}
        self.assertEqual(len(CATALOG['vehicles']), 4)
        self.assertEqual(set(vehicles), {'Hatchback', 'SUV', 'GT', 'Utility'})
        gt = vehicles['GT']
        self.assertEqual(gt['authoredModelResource'],
                         'AarisVehicles/PremiumRoadGT/AarisRoadGT')
        self.assertEqual(gt['fallbackAuthoredModelResource'],
                         'AarisVehicles/Authored/QuaterniusSports')
        self.assertEqual(gt['modelResource'], 'AarisVehicles/Models/sedan-sports')
        self.assertEqual(gt['wheelResource'], 'AarisVehicles/Models/wheel-racing')
        self.assertEqual(gt['drivetrain'], 'RWD')
        self.assertTrue(0.8 < gt['suspensionTravelScale'] < 1)
        asset = ROOT / 'Assets/Resources/AarisVehicles/Authored/QuaterniusSports.obj'
        self.assertTrue(asset.exists())
        self.assertTrue(Path(str(asset)+'.meta').exists())
        self.assertIn('usemtl AarisPaint', asset.read_text())
        premium = ROOT / 'Assets/Resources/AarisVehicles/PremiumRoadGT'
        prefab = premium / 'AarisRoadGT.prefab'
        self.assertTrue(prefab.exists())
        self.assertTrue(Path(str(prefab)+'.meta').exists())
        for component in ['body','wheel_fl','wheel_fr','wheel_rl','wheel_rr']:
            part=premium / ('AarisRoadGT_'+component+'.obj')
            self.assertTrue(part.exists(),part)
            self.assertTrue(Path(str(part)+'.meta').exists())
        self.assertIn('AarisPaint_RoadGT',
                      (premium / 'AarisRoadGT.mtl').read_text())
        self.assertEqual({name: item['weight'] for name, item in vehicles.items()},
                         {'Hatchback': 4, 'SUV': 5, 'GT': 2, 'Utility': 2})

    def test_premium_palette_readable_and_not_neon(self):
        section = WORLD.split('private static readonly Color[] BodyPaintColours =',1)[1].split(
            'private static int StablePaintVariant(',1)[0]
        values = re.findall(r'new Color\(([^)]*)\)', section)
        self.assertEqual(len(values), 8)
        for raw in values:
            rgb = [float(x.strip().rstrip('f')) for x in raw.split(',')[:3]]
            self.assertGreater(max(rgb), .35)
            self.assertLessEqual(max(rgb), .92)
            self.assertGreater(min(rgb), .10)

    def test_explicit_paint_replaces_pigment_and_unmasked_atlas_stays_authored(self):
        code = WORLD.split('internal static Color SelectPaintTint(',1)[1].split(
            'private static void PaintVerifiedBodySlots(',1)[0]
        self.assertIn('if (UsesAutomotivePaint(material))', code)
        self.assertIn('return new Color(paint.r, paint.g, paint.b, 1f);', code)
        self.assertIn('if (bodyAtlas || civilianPaint) return original;', code)
        self.assertIn('baseMap == Texture2D.whiteTexture', code)
        self.assertIn('? paint : Color.Lerp(original, paint, .85f)', code)
        self.assertIn('return new Color(dedicated.r, dedicated.g, dedicated.b, original.a);', code)
        self.assertNotIn('Color.Lerp(Color.white, paint,', code)

    def test_wear_and_spawn_use_identical_colour(self):
        spawn = WORLD.split('private static void PaintVerifiedBodySlots(',1)[1].split(
            'private void FallBackToVerifiedModel(',1)[0]
        self.assertIn('SelectPaintTint(material, paint, bodyAtlas, civilianPaint)', spawn)
        self.assertIn('Color fresh = AarisVehicleWorld.SelectPaintTint(', MOTOR)
        self.assertIn('automotive ? "_AarisPaintColor" : "_BaseColor"', spawn)
        self.assertIn('entry.automotive ? "_AarisPaintColor" : "_BaseColor"', MOTOR)
        self.assertIn('renderer.GetPropertyBlock(block, slot)', spawn)
        self.assertIn('renderer.SetPropertyBlock(block, slot)', spawn)
        self.assertIn('entry.renderer.GetPropertyBlock(bodyPaintBlock, entry.index)', MOTOR)
        self.assertNotIn('new Material(', spawn)

if __name__ == '__main__':
    unittest.main(verbosity=2)
