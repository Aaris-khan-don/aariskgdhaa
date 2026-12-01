#!/usr/bin/env python3
"""Source/pacing guard for grounded loot meshes and the nearby loot marker.

This is a Python model of the timing contract, not Unity rendering or GPU FPS.
"""
from pathlib import Path
import unittest

SRC = (Path(__file__).resolve().parents[2] /
       "Assets/AarisWorld/Scripts/AarisWeaponPickup.cs").read_text()


def simulate_beacon(fps):
    # Approach, stay inside the hysteresis band, leave it, then approach again.
    distances = (20, 12, 14, 17, 14, 12)
    enabled = False
    next_check = 0.0
    checks = 0
    changes = []
    for frame in range(len(distances) * fps):
        now = frame / fps
        if now < next_check:
            continue
        checks += 1
        next_check = now + .45
        visible = distances[frame // fps] < (16 if enabled else 13)
        if visible != enabled:
            enabled = visible
            changes.append((now, visible))
    return checks, changes


class LootVisibilityPacing(unittest.TestCase):
    def test_ground_pose_never_animates_on_visible_or_hidden_frames(self):
        update = SRC.split("private void Update()", 1)[1].split(
            "private void OnEnable()", 1
        )[0]
        for operation in ("model.Rotate(", "model.localRotation", "model.localPosition",
                          "modelRenderers", "isVisible", "Time.deltaTime"):
            self.assertNotIn(operation, update)
        self.assertNotIn("pendingSpinDegrees", SRC)
        self.assertIn("private const int MaximumActiveLoot = 40;", (
            Path(__file__).resolve().parents[2] /
            "Assets/AarisWorld/Scripts/AarisWeaponLootWorld.cs"
        ).read_text())

    def test_beacon_does_not_draw_without_an_active_camera(self):
        update = SRC.split("private void Update()", 1)[1].split(
            "private void OnEnable()", 1
        )[0]
        self.assertIn("if (beaconObserver == null || !beaconObserver.isActiveAndEnabled)", update)
        self.assertIn("else if (beacon.enabled)", update)
        self.assertIn("beacon.enabled = false;", update)
        self.assertIn("nextBeaconVisibilityCheck = Time.unscaledTime + 0.45f;", update)

    def test_missing_camera_lookup_shared_by_all_pickups(self):
        # Forty streamed weapons must not each call Camera.main during
        # Android focus loss / scene swap. Lookup is shared and throttled.
        self.assertIn("private static Camera sharedBeaconCamera;", SRC)
        self.assertIn("private static float nextSharedCameraLookup;", SRC)
        self.assertIn("if (Time.unscaledTime < nextSharedCameraLookup) return null;", SRC)
        self.assertIn("nextSharedCameraLookup = Time.unscaledTime + 0.45f;", SRC)
        self.assertIn("sharedBeaconCamera = null;", SRC)
        self.assertIn("nextSharedCameraLookup = 0f;", SRC)
        self.assertEqual(SRC.count("Camera.main"), 1)
        self.assertEqual(SRC.count("beaconObserver = FindBeaconCamera();"), 2)
        for fps in (15, 30, 60, 90, 120):
            next_lookup, calls = 0.0, 0
            for frame in range(2 * fps):
                now = frame / fps
                for _ in range(40):
                    if now < next_lookup:
                        continue
                    next_lookup = now + 0.45
                    calls += 1
            self.assertLessEqual(calls, 5, fps)

    def test_nearby_marker_is_paced_and_keeps_range_hysteresis(self):
        self.assertIn("beacon.enabled ? rangeSq < 16f * 16f :", SRC)
        self.assertIn("rangeSq < 13f * 13f;", SRC)
        for fps in (15, 30, 60, 90, 120):
            with self.subTest(fps=fps):
                checks, changes = simulate_beacon(fps)
                self.assertLessEqual(checks, 14)
                self.assertEqual([visible for _, visible in changes], [True, False, True])
                for (observed, _), transition in zip(changes, (1, 3, 5)):
                    self.assertGreaterEqual(observed, transition)
                    self.assertLessEqual(observed - transition, .45 + 1 / fps)


if __name__ == "__main__":
    unittest.main(verbosity=2)
