#!/usr/bin/env python3
"""Regression: native import gate must inspect current floor-loot resources."""
import json
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
CS = ROOT / "Assets/AarisWorld/Editor/AarisWeaponImportValidation.cs"
CAT = ROOT / "Assets/Resources/AarisWeapons/weapon_catalog.json"
LOOT = ROOT / "Assets/Resources/AarisWeapons/loot_candidates.json"

class LiveGroundLootImport(unittest.TestCase):
    def test_editor_uses_current_catalog_not_legacy_models(self):
        s = CS.read_text()
        self.assertIn('Resources.Load<GameObject>(spec.VisualResource)', s)
        self.assertIn('AssetImporter.GetAtPath(path) as ModelImporter', s)
        self.assertIn('renderer', s)
        self.assertIn('r.enabled && r.gameObject.activeSelf', s)
        self.assertIn('AarisWeapons/loot_candidates', s)
        self.assertNotIn('string basePath = "Assets/Resources/AarisWeapons/Models/"', s)
        self.assertNotIn('parsed.weapons.Length != 5', s)
        self.assertIn('importedModels.Add(spec.VisualResource)', s)
        self.assertIn('if (!seenIds.Add(spec.id))', s)

    def test_all_live_model_files_exist_for_authored_loot(self):
        models = json.loads(CAT.read_text())['weapons']
        # DMR and BattleRifle share a mesh. The compact sidearm uses a native prefab.
        self.assertGreaterEqual(len(models), 6)
        self.assertGreaterEqual(len({model['modelResource'] for model in models}), 5)
        self.assertEqual(len({model['id'] for model in models}), len(models))
        # Validate every reviewed optic tier, including the current sniper's
        # 6x resource. The DMR remains 4x rather than silently inheriting 6x.
        self.assertEqual([0, 1, 2, 4, 6], sorted({model['scopePower'] for model in models}))
        scoped = {model['id']: model for model in models}
        self.assertEqual((4, 6), (scoped['DMR']['scopePower'], scoped['Sniper']['scopePower']))
        self.assertIn('DMR', {model['id'] for model in models})
        for model in models:
            p = ROOT / 'Assets/Resources' / model['modelResource']
            if model['id'] == 'Pistol':
                prefab = p.with_suffix('.prefab')
                mesh = p.with_name('CompactPistolMesh.asset')
                self.assertTrue(mesh.is_file())
                guid = Path(str(mesh) + '.meta').read_text().split('guid: ')[1].splitlines()[0]
                self.assertIn('guid: ' + guid, prefab.read_text())
                continue
            self.assertTrue(p.with_suffix('.fbx').is_file()
                            or p.with_suffix('.obj').is_file(), str(p))
            presentation = model.get('presentationResource')
            if presentation:
                visual = ROOT / 'Assets/Resources' / presentation
                self.assertTrue(visual.with_suffix('.prefab').is_file(), str(visual))
        data = json.loads(LOOT.read_text())
        self.assertEqual(data['schema'], 1)
        self.assertEqual(data['sizeMetres'], 2000)
        self.assertGreaterEqual(len(data['candidates']), 500)
        self.assertTrue(any(p['kind'] == 'open' for p in data['candidates']))
        self.assertTrue(any(p['kind'] == 'indoor' for p in data['candidates']))

    def test_presentation_loading_preserves_authored_finish_and_facing(self):
        scripts = ROOT / 'Assets/AarisWorld/Scripts'
        catalog = (scripts / 'AarisWeaponCatalog.cs').read_text()
        inventory = (scripts / 'AarisWeaponInventory.cs').read_text()
        self.assertIn('public string VisualResource => string.IsNullOrEmpty(presentationResource)', catalog)
        self.assertIn('? modelResource : presentationResource;', catalog)
        self.assertIn('Resources.Load<GameObject>(spec.VisualResource)', catalog)
        self.assertIn('Resources.LoadAsync<GameObject>(spec.VisualResource)', catalog)
        self.assertIn('modelCache.TryGetValue(spec.VisualResource,', catalog)
        finish = inventory.split('private static Material AuthoredPbrFinish(', 1)[1].split(
            'private static Material WeaponFinish(', 1)[0]
        facing = inventory.split('internal static Quaternion ImportedModelRotation(', 1)[1].split(
            'private static Material GroundPickupFinish(', 1)[0]
        self.assertIn('switch (spec.modelResource)', finish)
        self.assertIn('spec.modelResource ==', facing)
        self.assertNotIn('spec.VisualResource', finish)
        self.assertNotIn('spec.VisualResource', facing)

if __name__ == '__main__':
    unittest.main()
