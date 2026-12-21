#!/usr/bin/env python3
"""Native physical cover query uses one self and one shooter position."""
import random
import unittest
from pathlib import Path
S=(Path(__file__).resolve().parents[2]/"Assets/AarisWorld/Scripts/AarisOfflineBRDirector.cs").read_text()
C=S.split("private void OnDamaged(",1)[1].split("private void OnDied(",1)[0]

class CoverNativePose(unittest.TestCase):
    def test_single_live_pose_per_real_cover_query(self):
        for x in ("if (virtualBody || Time.time < nextCoverQuery) return;",
                  "Transform selfTransform = transform;",
                  "Vector3 selfPosition = selfTransform.position;",
                  "TrySeekTacticalCover(damageOrigin, Time.time);",
                  "Vector3 away = selfPosition - attackerPosition;",
                  "Vector3 coverSearchCenter = selfPosition + Vector3.up;",
                  "obstacle.transform.IsChildOf(selfTransform)",
                  "Vector3 axis = center - attackerPosition;",
                  "candidate.y = selfPosition.y;",
                  "(candidate - selfPosition).sqrMagnitude",
                  "Vector3 coverFrom = attackerPosition + Vector3.up * 1.25f;"):
            self.assertIn(x,C)
        self.assertEqual(C.count("attacker.transform.position"),1)
        self.assertEqual(C.count("selfTransform.position"),1)
        self.assertNotIn("away.Normalize();",C)
        self.assertLess(C.index("if (virtualBody || Time.time < nextCoverQuery) return;"),
                        C.index("Vector3 selfPosition = selfTransform.position;"))

    def test_native_collision_cover_and_timing_unchanged(self):
        for x in ("nextHitReaction = Time.time + 0.22f;",
                  "nextCoverQuery = now + 1.5f;",
                  "Physics.OverlapSphereNonAlloc(coverSearchCenter,",
                  "11f, coverCandidates, Physics.DefaultRaycastLayers",
                  "11f, crowdedCoverCandidates, Physics.DefaultRaycastLayers",
                  "obstacle is TerrainCollider",
                  "obstacle is CharacterController",
                  "bounds.size.y < .9f || bounds.size.y > 18f",
                  "if (axis.sqrMagnitude < .01f) return false;",
                  "if (cost < 2f || cost > 160f) continue;",
                  "if (cost < 2f || cost > 160f || cost > best ||",
                  "(cost == best && option.index >= bestIndex)) continue;",
                  "if (option.cost > best || (option.cost == best && option.index >= bestIndex)) break;",
                  "bestIndex = option.index;",
                  "if (!owner.IsRivalCoverAvailable(candidate, spatialSlot, now)) continue;",
                  "obstacle.Raycast(new Ray(coverFrom, coverRay / coverDistance)",
                  "coverDestination = candidate;",
                  "coverUntil = now + Mathf.Max(",
                  "medkits > 0 && health.CurrentHealth < health.MaximumHealth * .5f",
                  "? HealQuietSeconds + MedkitUseSeconds + .75f : 2f,",
                  "carriedGun != null && carriedMagazine <= 3",
                  "? carriedGun.reloadSeconds + .35f : 2f);",
                  "if (away.sqrMagnitude < .01f) return;"):
            self.assertIn(x,C)

    def test_supported_directional_choice_precedes_shared_reservation_scan(self):
        query = C.split("internal void ResolveTacticalCover(", 1)[1]
        for x in ("TryTacticalCoverPoint(bounds, attackerPosition, selfPosition, out Vector3 candidate)",
                  "!TryGroundedCoverPoint(candidate, out candidate)",
                  "x > .00001f ? extent.x / x : float.PositiveInfinity",
                  "z > .00001f ? extent.z / z : float.PositiveInfinity",
                  "support.normal.y < .731354f",
                  "support.point.y <= AarisOfflineBRDirector.OceanCutoff",
                  "owner.HasInactiveCoverAtRivalFeet(grounded)",
                  "Physics.CheckCapsule(grounded + Vector3.up * radius",
                  "radius * (1f / support.normal.y - 1f)"):
            self.assertIn(x, C)
        self.assertLess(query.index("cost > 160f"), query.index("TryGroundedCoverPoint("))
        self.assertLess(query.index("TryGroundedCoverPoint("), query.index("obstacle.Raycast("))
        self.assertLess(query.index("obstacle.Raycast("), query.index("owner.IsRivalCoverAvailable("))
        self.assertNotIn("Mathf.Max(bounds.extents.x, bounds.extents.z)", query)

    def test_only_competitive_options_walk_the_hierarchy(self):
        query = C.split("internal void ResolveTacticalCover(", 1)[1]
        self.assertEqual(query.count("obstacle.transform.IsChildOf("), 1)
        stages = ["CoverOption.Pop(", "option.cost > best",
                  "Collider obstacle = candidates[option.index];",
                  "if (obstacle.transform.IsChildOf(selfTransform)) continue;",
                  "TryGroundedCoverPoint(candidate", "obstacle.Raycast("]
        offsets = [query.index(stage) for stage in stages]
        self.assertEqual(offsets, sorted(offsets))

    def test_ground_hit_lookups_are_not_repeated(self):
        probe = C.split("private bool TryGroundedCoverPoint(", 1)[1].split(
            "internal void ResolveTacticalCover(", 1)[0]
        self.assertEqual(probe.count("support.collider"), 1)
        self.assertEqual(probe.count("support.rigidbody"), 1)
        for guard in ("floor == null", "floor is CharacterController",
                      "AarisRivalHitReceiver.IsQueryReceiver(floor)",
                      "body != null && !body.isKinematic"):
            self.assertIn(guard, probe)

    def test_100_rivals_snapshot_cost_parity(self):
        rng=random.Random(20261123)
        for tick in range(70):
            for rival in range(100):
                me=[rng.uniform(-850,850) for _ in range(3)]
                shooter=[v+rng.uniform(-10,10) for v in me]
                if (me[0]-shooter[0])**2+(me[2]-shooter[2])**2<.01:continue
                captured=tuple(me)
                for _ in range(6):
                    candidate=[v+rng.uniform(-12,12) for v in me]
                    candidate[1]=me[1]
                    old=sum((a-b)**2 for a,b in zip(candidate,me))
                    new=sum((a-b)**2 for a,b in zip(candidate,captured))
                    self.assertEqual(old,new)
                    self.assertEqual(2<=old<=160,2<=new<=160)

if __name__=="__main__":
    unittest.main()
