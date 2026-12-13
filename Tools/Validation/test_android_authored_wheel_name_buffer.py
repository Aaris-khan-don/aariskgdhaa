#!/usr/bin/env python3
"""Bounded one-pass authored wheel resolution; executable equivalence has its own driver."""
from pathlib import Path
import unittest

SOURCE = (Path(__file__).resolve().parents[2] /
          'Assets/AarisWorld/Scripts/AarisVehicleWorld.cs').read_text('utf8')


class AuthoredWheelNameBuffer(unittest.TestCase):
    def test_one_hierarchy_pass_and_no_retained_body_cache(self):
        body = SOURCE.split('internal static AarisResolvedVehicleWheels ResolveEmbeddedWheels(Transform root)', 1)[1].split(
            'internal static bool HasPlausibleAuthoredSilhouette(', 1)[0]
        self.assertIn('[ThreadStatic] private static List<Transform> namedWheelQueryScratch;', SOURCE)
        self.assertIn('root.GetComponentsInChildren<Transform>(true, all);', body)
        self.assertIn('new List<Transform>(64)', body)
        self.assertEqual(body.count('root.GetComponentsInChildren<Transform>(true, all);'), 1)
        self.assertEqual(body.count('string label = candidate.name;'), 1)
        for slot in ('fl', 'fr', 'rl', 'rr'):
            self.assertIn(f'{slot} == null && label.IndexOf("wheel_{slot}", StringComparison.OrdinalIgnoreCase) >= 0', body)
        self.assertIn('return new AarisResolvedVehicleWheels(root, fl, fr, rl, rr);', body)
        self.assertIn('internal readonly struct AarisResolvedVehicleWheels', SOURCE)
        self.assertNotIn('static AarisResolvedVehicleWheels cached', SOURCE)
        self.assertIn('finally', body)
        self.assertGreaterEqual(body.count('all.Clear();'), 2)
        self.assertNotIn('GetComponentsInChildren<Transform>(true);', body)
        self.assertNotIn('new Transform[', body)
        self.assertNotIn('ToLowerInvariant()', body)

    def test_original_axle_and_grounding_contracts_remain(self):
        for token in ('Transform fl = wheels.FrontLeft;',
                      'Transform fr = wheels.FrontRight;',
                      'Transform rl = wheels.RearLeft;',
                      'Transform rr = wheels.RearRight;',
                      'Transform tyre = wheels[i];',
                      'TryGetVisualBoundsLocal(\n                    chassis, tyre, out Bounds tyreBounds)',
                      'FaceEmbeddedVehicleForward(Transform chassis,',
                      'AlignEmbeddedTyresToRoad(Transform chassis,'):
            self.assertIn(token, SOURCE)
        build = SOURCE.split('private bool Build(', 1)[1].split('private bool TryReuseParkedVehicle(', 1)[0]
        self.assertEqual(build.count('ResolveEmbeddedWheels(mesh.transform)'), 1)
        for call in ('FaceEmbeddedVehicleForward(root.transform, mesh.transform, embeddedWheels)',
                     'AlignEmbeddedTyresToRoad(root.transform, mesh.transform, embeddedWheels)',
                     'motor.AttachEmbeddedWheelModels(mesh.transform, embeddedWheels)'):
            self.assertIn(call, build)
        self.assertNotIn('QualitySettings.renderScale', SOURCE)


if __name__ == '__main__':
    unittest.main(verbosity=2)
