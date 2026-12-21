#!/usr/bin/env python3
"""Regression for cached dense-scenery rival physics queries.

Source + synthetic parity only: no Unity physics or Android timing claims.
"""
from pathlib import Path
import random
import unittest

ROOT = Path(__file__).resolve().parents[2]
SRC = (ROOT / "Assets/AarisWorld/Scripts/AarisOfflineBRDirector.cs").read_text()
POOL = (ROOT / "Assets/AarisWorld/Scripts/AarisOfflineBRDirector.CombatBuffers.cs").read_text()
MANAGER = SRC.split("internal sealed partial class AarisOfflineRival", 1)[0]
RIVAL = SRC.split("internal sealed partial class AarisOfflineRival", 1)[1]


class RivalNonAllocOverflow(unittest.TestCase):
    def test_spawn_overlap_reuses_crowded_buffer_before_allocation(self):
        self.assertIn("private readonly Collider[] spawnHits = new Collider[24];", MANAGER)
        self.assertIn("private readonly Collider[] crowdedSpawnHits = new Collider[96];", MANAGER)
        routine = MANAGER.split("private bool SpawnClear(Vector3 point)", 1)[1].split(
            "internal bool WouldCrossInactiveCover", 1
        )[0]
        self.assertIn("Physics.OverlapCapsuleNonAlloc(low, high, 0.34f,\n                spawnHits,", routine)
        self.assertIn("hits = crowdedSpawnHits;", routine)
        self.assertIn("count = Physics.OverlapCapsuleNonAlloc(low, high, 0.34f,\n                    crowdedSpawnHits,", routine)
        self.assertIn("if (count >= crowdedSpawnHits.Length)", routine)
        self.assertIn("hits = Physics.OverlapCapsule(low, high, 0.34f,", routine)
        self.assertEqual(routine.count("if (AarisPhysicsHitBuffer.ContainsNonTerrain(hits, count)) return false;"), 2)
        self.assertIn("return !AarisPhysicsHitBuffer.ContainsNonTerrain(hits, count);", routine)
        self.assertLess(routine.index("hits = crowdedSpawnHits;"),
                        routine.index("hits = Physics.OverlapCapsule("))

    def test_los_uses_nearest_then_pooled_queries_only_for_self_contact(self):
        self.assertIn("private RaycastHit[] sightHits;", RIVAL)
        self.assertIn("private RaycastHit[] crowdedSightHits;", RIVAL)
        routine = RIVAL.split("private bool HasSight()", 1)[1].split(
            "private void OnDied", 1
        )[0]
        # Normal matches bind these prewarmed per-slot arrays. The guarded
        # standalone-fixture fallback is covered by the admission contract.
        self.assertIn("internal readonly RaycastHit[] sight = new RaycastHit[20];", POOL)
        self.assertIn("internal readonly RaycastHit[] crowdedSight = new RaycastHit[128];", POOL)
        self.assertIn("Physics.RaycastNonAlloc(ray, sightHits, distance,", routine)
        self.assertIn("hits = crowdedSightHits;", routine)
        self.assertIn("Physics.RaycastNonAlloc(ray, crowdedSightHits, distance,", routine)
        self.assertIn("if (count >= crowdedSightHits.Length)", routine)
        self.assertIn("Physics.Raycast(ray, out RaycastHit nearestHit, distance,", routine)
        self.assertIn("return firstContact.IsChildOf(victim) &&", routine)
        self.assertIn("!owner.HasInactiveRivalShotCover(ray, nearestHit.distance)", routine)
        self.assertNotIn("Physics.RaycastAll(", routine)
        self.assertIn("if (!(hit.distance < first)) continue;", routine)
        self.assertIn("contact.transform.IsChildOf(shooter)", routine)
        self.assertIn("closest.transform.IsChildOf(victim)", routine)
        closest = "Physics.Raycast(ray, out RaycastHit nearestHit"
        self.assertEqual(routine.count(closest), 1)
        self.assertLess(routine.index(closest), routine.index("if (!firstContact.IsChildOf(shooter))"))
        self.assertLess(routine.index("return firstContact.IsChildOf(victim)"),
                        routine.index("Physics.RaycastNonAlloc(ray, sightHits, distance,"))
        self.assertLess(routine.index("Physics.RaycastNonAlloc(ray, sightHits, distance,"),
                        routine.index("hits = crowdedSightHits;"))
        self.assertIn("if (count >= crowdedSightHits.Length) return false;", routine)

    def test_sight_skips_noncompetitive_contacts_before_looking_up_colliders(self):
        sight = RIVAL.split("private bool TryGetSightHitAndOrigin(", 1)[1].split(
            "private bool MuzzlePathClear(", 1)[0]
        self.assertEqual(sight.count("Transform shooter = transform;"), 1)
        self.assertEqual(sight.count("firstCollider.transform"), 1)
        self.assertIn("Transform firstContact = firstCollider.transform;", sight)
        fallback = sight.split("float first = distance + 1f;", 1)[1]
        self.assertEqual(fallback.count("hit.collider"), 1)
        stages = ["if (!(hit.distance < first)) continue;",
                  "Collider contact = hit.collider;",
                  "if (contact == null || contact.transform.IsChildOf(shooter)) continue;",
                  "first = hit.distance;", "closest = contact;", "shotHit = hit;"]
        for stage in stages:
            self.assertIn(stage, fallback)
        offsets = [fallback.index(stage) for stage in stages]
        self.assertEqual(offsets, sorted(offsets))

    def test_synthetic_saturation_preserves_blockers_and_closest_hit(self):
        rng = random.Random(20261119)

        def staged_query(contacts, small, large):
            first = contacts[:small]
            if len(first) < small:
                return first, "small"
            second = contacts[:large]
            if len(second) < large:
                return second, "pooled"
            return contacts, "exhaustive"

        for count in (0, 1, 19, 20, 21, 24, 25, 70, 95, 96, 97, 127, 128, 151):
            hits = [{"distance": i * .11 + rng.random() * .03,
                     "self": i % 7 == 0, "target": i % 3 == 0}
                    for i in range(count)]
            rng.shuffle(hits)
            selected, stage = staged_query(hits, 20, 128)
            self.assertEqual(len(selected), count)
            self.assertEqual(stage, "small" if count < 20 else
                             "pooled" if count < 128 else "exhaustive")
            usable = [h for h in hits if not h["self"]]
            expected = bool(usable and min(usable, key=lambda h: h["distance"])["target"])
            observed = [h for h in selected if not h["self"]]
            actual = bool(observed and min(observed, key=lambda h: h["distance"])["target"])
            self.assertEqual(actual, expected)

            blockers = [i % 13 == 0 for i in range(count)]
            used, overlap_stage = staged_query(blockers, 24, 96)
            self.assertEqual(len(used), count)
            self.assertEqual(overlap_stage, "small" if count < 24 else
                             "pooled" if count < 96 else "exhaustive")
            self.assertEqual(not any(used), not any(blockers))

        # A saturated, unordered first buffer may omit a nearer wall.
        dense = [{"distance": float(100 - i), "self": False, "target": True}
                 for i in range(21)]
        dense[-1]["target"] = False
        selected, stage = staged_query(dense, 20, 128)
        self.assertEqual(stage, "pooled")
        self.assertFalse(min(selected, key=lambda h: h["distance"])["target"])

    def test_full_los_buffer_uses_closest_real_surface_fail_closed(self):
        # Model Physics.Raycast(out RaycastHit): nearest unfiltered collider
        # wins, even when a saturated NonAlloc array omitted a near wall.
        scenes = [
            ([(8, "bot"), (1, "wall"), (2, "bot")], False),
            ([(6, "wall"), (1, "bot"), (2, "wall")], True),
            ([(1, "self"), (2, "bot"), (4, "wall")], False),
        ]
        for hits, expected in scenes:
            nearest = min(hits, key=lambda hit: hit[0])
            visible = nearest[1] == "bot"   # self and cover fail closed
            self.assertEqual(visible, expected)
        source = RIVAL.split("private bool TryGetSightHitAndOrigin(", 1)[1].split(
            "private void OnDamaged(", 1)[0]
        self.assertNotIn("Physics.RaycastAll(", source)
        self.assertIn("shotHit = nearestHit;", source)
        self.assertIn("firstContact.IsChildOf(shooter)", source)

    def test_existing_live_frame_budget_and_native_collision_are_untouched(self):
        for token in ("FarSimulationDistance = 90f;", "FarSimulationInterval = 0.35f;",
                      "Time.time >= nextSpawn && touchdownDue &&", "owner.WouldCrossInactiveCover(",
                      "capsule.Move(displacement +"):
            self.assertIn(token, SRC)
        self.assertNotIn("RaycastCommand.ScheduleBatch", SRC)


if __name__ == "__main__":
    unittest.main(verbosity=2)
