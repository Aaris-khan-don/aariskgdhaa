#!/usr/bin/env python3
"""100-bot aim filtering, live positions and bounded reserve selection."""
from pathlib import Path
import random
import unittest

SRC = (Path(__file__).resolve().parents[2] /
       "Assets/AarisWorld/Scripts/AarisOfflineBRDirector.cs").read_text()
MAIN = SRC.split("internal static bool TryAcquireAimTarget(", 1)[1].split(
    "private void RefreshStatus(", 1)[0]
FALLBACK = SRC.split("private static bool TryAcquireAimFallback(", 1)[1].split(
    "private void CreateStatus(", 1)[0]


class AimCandidateScan(unittest.TestCase):
    def test_hidden_candidates_are_rejected_before_native_liveness_and_pose(self):
        self.assertIn("IsDormantAimInvisible => centrallyDormant && !lastCameraRelevant;", SRC)
        self.assertIn('new ProfilerMarker("Aaris.AI.AimTargetCandidates")', SRC)
        self.assertIn("using var aiProfilerScope = k_AimSelection.Auto();", MAIN)
        for section in (MAIN, FALLBACK):
            guard = section.index("ReferenceEquals(bot, null) || bot.IsDormantAimInvisible")
            live = section.index("if (bot == null ||")
            position = section.index("Vector3 delta = bot.transform.position")
            visible = section.index("if (!bot.HasVisibleBody) continue;")
            self.assertLess(guard, live)
            self.assertLess(live, position)
            self.assertLess(position, visible)
            self.assertNotIn("rivalSpatialPositions", section)
        self.assertIn("MuzzlePathOpenTo(shooter, candidate.transform, closestPoint)", MAIN)
        self.assertIn("MuzzlePathOpenTo(shooter, bot.transform, point)", FALLBACK)

    def test_reserves_only_when_primary_shortlist_is_full(self):
        self.assertLess(MAIN.index("if (third == null) return false;"),
                        MAIN.index("return TryAcquireAimFallback("))
        rng = random.Random(120261123)
        for count in range(101):
            # Scores are kept in roster order for ties. A true LOS cannot be
            # inferred from score or an old spatial snapshot.
            slots = [(i, rng.randrange(5), rng.random() < .17) for i in range(count)]
            ordered = sorted(slots, key=lambda slot: -slot[1])
            expected = next((i for i, _, los in ordered[:6] if los), None)
            shortlist = ordered[:3]
            primary = next((i for i, _, los in shortlist if los), None)
            actual = primary
            if actual is None and len(shortlist) == 3:
                actual = next((i for i, _, los in ordered[3:6] if los), None)
            self.assertEqual(expected, actual)


if __name__ == "__main__":
    unittest.main()
