#!/usr/bin/env python3
"""Android medical pickup candidate scanning: source and deterministic parity.

This is not a Unity compilation, Android FPS measurement, or runtime test.
"""
import json
import math
from pathlib import Path
import random
import unittest

ROOT = Path(__file__).resolve().parents[2]
SOURCE = (ROOT / "Assets/AarisWorld/Scripts/AarisOfflineTacticalHUD.cs").read_text()


def run_scanner(slots, limit=None):
    """Model the existing ordered scan with unchanged two-expensive-probe cap."""
    cursor = 0
    active = []
    scanned_per_frame = []
    probed_per_frame = []
    while cursor < len(slots) and len(active) < 8:
        visited = 0
        probed = 0
        while cursor < len(slots) and len(active) < 8:
            if limit is not None and visited >= limit:
                break
            index = cursor
            cursor += 1
            visited += 1
            eligible, nearby, spawn_ok = slots[index]
            if not eligible or not nearby:
                continue
            probed += 1
            if spawn_ok:
                active.append(index)
            if probed == 2 and cursor < len(slots) and len(active) < 8:
                break
        scanned_per_frame.append(visited)
        probed_per_frame.append(probed)
        assert visited > 0
    return active, cursor, scanned_per_frame, probed_per_frame


class MedicalCandidateScanBudget(unittest.TestCase):
    def test_android_only_bounded_candidate_visit(self):
        section = SOURCE.split("private void StreamMedicalSites()", 1)[1].split(
            "private void RecycleMedicalCase", 1)[0]
        self.assertIn("private const int MaxMobileMedicalCandidateChecksPerFrame = 48;", SOURCE)
        self.assertIn("Application.platform == RuntimePlatform.Android", section)
        self.assertIn("candidateChecks >= MaxMobileMedicalCandidateChecksPerFrame", section)
        self.assertLess(section.index("candidateChecks >= MaxMobileMedicalCandidateChecksPerFrame"),
                        section.index("int ordinal = medicalSpawnCursor++;"))
        self.assertLess(section.index("var site = medicalSites[siteIndex];"),
                        section.index("candidateChecks++;"))
        self.assertIn("medicalSiteIndex.CandidateAt(ordinal) : ordinal", section)
        self.assertIn("medicalSpawnCursor--;", section)
        self.assertIn("MedicalScanMovementMetres * MedicalScanMovementMetres", section)
        self.assertIn("MedicalActivationMetres + MedicalScanMovementMetres, preserveSourceOrder: true",
                      SOURCE)
        self.assertLess(section.index("candidateChecks++;"),
                        section.index("if (site.taken || site.visual != null"))
        self.assertIn("if (++probes == MaxMedicalSpawnProbesPerFrame &&", section)
        self.assertIn("medicalSpawnCursor = -1;", section)

    def test_all_slots_are_visited_and_nearby_order_preserved(self):
        slots = []
        for i in range(284):
            eligible = i % 11 != 0
            nearby = i in {1, 50, 51, 91, 93, 149, 177, 181, 220, 241, 269}
            spawn_ok = i not in {91, 220}
            slots.append((eligible, nearby, spawn_ok))
        original = run_scanner(slots)
        budgeted = run_scanner(slots, 48)
        self.assertEqual(original[0], budgeted[0])
        self.assertEqual(original[1], budgeted[1])
        self.assertLessEqual(max(budgeted[2]), 48)
        self.assertLessEqual(max(budgeted[3]), 2)
        self.assertGreater(len(budgeted[2]), len(original[2]))

    def test_authored_cells_preserve_order_and_range_on_resumed_scans(self):
        path = ROOT / "Assets/Resources/AarisWeapons/loot_candidates.json"
        doc = json.loads(path.read_text())
        sites = []
        for i, candidate in enumerate(doc["candidates"]):
            if candidate["kind"] != "open" or not (i % 5 == 0 or i % 20 in (7, 17)):
                continue
            x, z = candidate["x"], candidate["z"]
            if abs(x) > 955 or abs(z) > 955:
                continue
            if i % 20 in (7, 17):
                x += 1.25 if i % 40 < 20 else -1.25
            sites.append((x, z))

        cells = {}
        for i, (x, z) in enumerate(sites):
            cells.setdefault((math.floor(x / 64), math.floor(z / 64)), []).append(i)

        rng = random.Random(6842)
        samples = [(-64, -64), (0, 0), (63.9, 63.9), (955, -955)]
        samples.extend((rng.uniform(-980, 980), rng.uniform(-980, 980))
                       for _ in range(300))
        for x, z in samples:
            candidates = sorted(
                i
                for cell_x in range(math.floor((x - 50) / 64), math.floor((x + 50) / 64) + 1)
                for cell_z in range(math.floor((z - 50) / 64), math.floor((z + 50) / 64) + 1)
                for i in cells.get((cell_x, cell_z), ())
            )
            self.assertLess(len(candidates), len(sites))
            for dx, dz in ((0, 0), (-8, 0), (0, 8), (4, -4)):
                target_x, target_z = x + dx, z + dz
                def nearby(i):
                    sx, sz = sites[i]
                    return (sx - target_x) ** 2 + (sz - target_z) ** 2 <= 42 ** 2
                self.assertEqual([i for i in candidates if nearby(i)],
                                 [i for i in range(len(sites)) if nearby(i)])

    def test_all_distant_candidates_are_bounded_too(self):
        slots = [(False, False, False)] * 284
        selected, cursor, per_frame, probes = run_scanner(slots, 48)
        self.assertEqual(selected, [])
        self.assertEqual(cursor, 284)
        self.assertEqual(per_frame, [48, 48, 48, 48, 48, 44])
        self.assertEqual(probes, [0] * 6)


if __name__ == "__main__":
    unittest.main(verbosity=2)
