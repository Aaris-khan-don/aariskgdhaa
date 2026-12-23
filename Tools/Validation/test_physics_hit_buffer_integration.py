#!/usr/bin/env python3
"""Integration contracts; native collision behavior requires separate device QA."""
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[2]
SCRIPTS = ROOT / 'Assets/AarisWorld/Scripts'


class PhysicsScratchIntegration(unittest.TestCase):
    def test_original_consumers_keep_geometry_and_filters(self):
        gun = (SCRIPTS / 'AarisEquippedGun.cs').read_text()
        feet = (SCRIPTS / 'AarisCharacterVisual.cs').read_text()
        drop = (SCRIPTS / 'AarisOfflineDrop.cs').read_text()
        self.assertIn('Physics.DefaultRaycastLayers, ref rayHits, 256,', gun)
        self.assertIn('collider.transform.IsChildOf(owner)', gun)
        self.assertIn('if (candidates[i].distance >= minDistance) continue;', gun)
        self.assertIn('ref ankleSupportHits, 128, out RaycastHit[] hits', feet)
        self.assertIn('hit.normal.y < minWalkableNormalY', feet)
        self.assertIn('hit.collider.transform.IsChildOf(transform)', feet)
        self.assertIn('hit.distance >= closest', feet)
        self.assertIn('groundRay, rayLength,', drop)
        self.assertIn('Physics.DefaultRaycastLayers, ref groundHits, 256,', drop)
        self.assertIn('h.normal.y < 0.5f', drop)
        self.assertIn('h.point.y > position.y + 0.05f', drop)
        self.assertIn('const float wallGap = 0.2f;', drop)
        self.assertIn('0.17f, distance + wallGap, Physics.DefaultRaycastLayers, ref cameraHits, 256,', drop)
        self.assertIn('plane != null && contact.IsChildOf(plane.transform)', drop)
        self.assertIn('Mathf.Max(0f, hit.distance - wallGap)', drop)

    def test_distance_precedes_object_lookup_but_only_external_hits_set_the_limit(self):
        gun = (SCRIPTS / 'AarisEquippedGun.cs').read_text()
        director = (SCRIPTS / 'AarisOfflineBRDirector.cs').read_text()
        for source, marker, array, limit in (
            (gun, 'bool FirstExternalHit(', 'candidates', 'minDistance'),
            (director, 'bool FirstMuzzleExternalHit(', 'hits', 'nearest'),
            (director, 'bool TryAcquireAimLock(', 'hits', 'nearest'),
            (director, 'bool TryAcquireAimFallback(', 'hits', 'nearest'),
        ):
            with self.subTest(method=marker):
                start = source.index('for (int i = 0; i < count; i++)', source.index(marker))
                loop = source[start:source.index('}', start)]
                distance = array + '[i].distance'
                self.assertLess(loop.index(distance), loop.index(array + '[i].collider'))
                self.assertLess(loop.index('.IsChildOf('), loop.index(limit + ' = ' + distance))

    def test_small_scenes_keep_original_initial_sizes(self):
        expected = {'AarisCharacterVisual.cs': [('ankleSupportHits', 12)],
                    'AarisOfflineDrop.cs': [('groundHits', 72), ('cameraHits', 64)]}
        for name, buffers in expected.items():
            code = (SCRIPTS / name).read_text()
            for field, size in buffers:
                self.assertIn(f'private RaycastHit[] {field} = new RaycastHit[{size}];', code)

    def test_combat_queries_prewarm_full_retained_capacity(self):
        # Shot and first casing-contact queries must not grow scratch storage
        # during combat; unrelated consumers retain their smaller initial sizes.
        gun = (SCRIPTS / 'AarisEquippedGun.cs').read_text()
        self.assertIn('private RaycastHit[] rayHits = new RaycastHit[256];', gun)
        self.assertIn('private static RaycastHit[] casingGroundHits = new RaycastHit[256];', gun)
        self.assertIn('Physics.DefaultRaycastLayers, ref casingGroundHits, 256,', gun)

    def test_no_global_pool_gameplay_shortcut_or_forced_collection(self):
        helper = (SCRIPTS / 'AarisPhysicsHitBuffer.cs').read_text()
        for token in ['Task.Run', 'Thread', 'GC.Collect', 'Array.Sort', 'Object.Find',
                      'Time.timeScale', 'QualitySettings', 'GetComponent', 'new GameObject']:
            self.assertNotIn(token, helper)
        self.assertEqual(helper.count('if (count >= retained.Length)'), 4)
        self.assertEqual(helper.count('count = hits.Length;'), 4)
        self.assertIn('Physics.RaycastAll(ray, distance,', helper)
        self.assertIn('Physics.SphereCastAll(ray, radius, distance,', helper)
        self.assertIn('Physics.OverlapSphere(position, radius, mask,', helper)
        self.assertIn('Physics.OverlapBox(center, halfExtents, rotation,', helper)

    def test_vehicle_bumper_keeps_complete_contacts_and_releases_scratch_references(self):
        motor = (SCRIPTS / 'AarisVehicleMotor.cs').read_text()
        contacts = motor.split('private void CheckRivalContacts()', 1)[1].split(
            'internal void ApplyControllerImpact(', 1)[0]
        self.assertIn('AarisPhysicsHitBuffer.OverlapBox(center, half + Vector3.one * .20f,', contacts)
        self.assertIn('rotation, Physics.AllLayers, ref impactCandidates, 256, out Collider[] hits', contacts)
        self.assertIn('Array.Clear(impactCandidates, 0, impactCandidates.Length);', contacts)
        self.assertIn('Collider candidate = hits[i];', contacts)
        self.assertIn('hits[i] = null;', contacts)
        self.assertNotIn('Physics.OverlapBoxNonAlloc(', contacts)

    def test_tactical_grenade_clearance_reuses_complete_physics_results(self):
        tactical = (SCRIPTS / 'AarisOfflineTacticalHUD.cs').read_text()
        method = tactical.split('private bool TryGetGrenadeRelease(', 1)[1].split(
            'private void Build()', 1)[0]
        self.assertIn('private Collider[] grenadeOverlapHits = new Collider[16];', tactical)
        self.assertIn('private RaycastHit[] grenadeSweepHits = new RaycastHit[16];', tactical)
        self.assertEqual(method.count('AarisPhysicsHitBuffer.OverlapSphere('), 2)
        self.assertEqual(method.count('AarisPhysicsHitBuffer.SphereCast('), 1)
        self.assertIn('new Ray(hand, flat), radius,', method)
        self.assertIn('0.85f, ~0, ref grenadeSweepHits, 128,', method)
        self.assertIn('ref grenadeOverlapHits, 128,', method)
        self.assertIn('overlaps[i].transform.IsChildOf(transform)', method)
        self.assertIn('sweep[i].collider.transform.IsChildOf(transform)', method)
        self.assertNotIn('Physics.OverlapSphere(', method)
        self.assertNotIn('Physics.SphereCastAll(', method)


if __name__ == '__main__':
    unittest.main(verbosity=2)
