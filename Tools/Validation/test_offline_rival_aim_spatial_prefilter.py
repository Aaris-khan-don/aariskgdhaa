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

    def test_occluded_shortlist_rechecks_only_this_scans_geometry(self):
        self.assertIn("int eligibleCount = 0;", MAIN)
        record = MAIN.index("aimEligibleSlots[eligibleCount++] = i;")
        self.assertLess(MAIN.index("WithinAssistRadius("), record)
        # A less centered fourth body can still win after the first three
        # fail the cover check. Do not prune it with the running third score.
        self.assertLess(record, MAIN.index("projected * projected <= threshold"))
        self.assertIn("if (eligibleCount <= AimBudget) return false;", MAIN)
        self.assertIn("slotIndex < eligibleCount", FALLBACK)
        self.assertIn("rivals[aimEligibleSlots[slotIndex]]", FALLBACK)
        self.assertNotIn("activeDirector.rivals.Length", FALLBACK)
        self.assertIn("bot.transform.position", FALLBACK)
        self.assertIn("!StreamedCoverBlocks(candidateRay, nearest)", FALLBACK)

    def test_occluded_reserves_preserve_ties_hidden_bodies_and_repeated_scans(self):
        rng = random.Random(466100)
        scratch = [-1] * 100
        for count in (100, 4, 3, 0, 6, 1) * 100:
            # Discrete scores deliberately tie. Scramble roster positions
            # and leave stale indices beyond the current scan's prefix.
            near = set(rng.sample(range(100), count))
            scores = [rng.randrange(10) for _ in range(100)]
            visible = [rng.random() > .2 for _ in range(100)]
            ordered = sorted((i for i in range(100) if i in near and visible[i]),
                             key=lambda i: -scores[i])
            used = 0
            for i in range(100):
                if i in near:
                    scratch[used] = i
                    used += 1
            primary = ordered[:3]
            reserve = []
            if len(primary) == 3 and used > 3:
                reserve = sorted((i for i in scratch[:used] if i not in primary and visible[i]),
                                 key=lambda i: -scores[i])[:3]
            self.assertEqual(primary + reserve, ordered[:6])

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
