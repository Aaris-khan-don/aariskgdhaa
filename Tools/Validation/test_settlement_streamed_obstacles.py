#!/usr/bin/env python3
"""Static regression gate for distant authored-collider settlement overlap.

Requires separate Unity Play Mode + on-device testing for visual confirmation.
"""
import unittest
from pathlib import Path

from test_settlement_expansion import csharp_block

ROOT = Path(__file__).resolve().parents[2] / "Assets/AarisWorld/Scripts"
EXPANSION = (ROOT / "AarisSettlementExpansion.cs").read_text(encoding="utf-8")
STREAMER = (ROOT / "AarisNearbyColliders.cs").read_text(encoding="utf-8")


class StreamedSettlementSafety(unittest.TestCase):
    def test_cache_ready_before_site_probes(self):
        self.assertIn("DefaultExecutionOrder(-250)", STREAMER)
        initialize = csharp_block(EXPANSION, "private void InitializeExpansion(")
        self.assertIn("nearbyColliderBounds = FindFirstObjectByType<AarisNearbyColliders>();", initialize)
        self.assertLess(initialize.index("nearbyColliderBounds = FindFirstObjectByType"),
                        initialize.index("StartCoroutine(PlaceSitesAcrossFrames("))

    def test_streamed_disabled_colliders_guard_physics_gap(self):
        block = csharp_block(EXPANSION, "private bool CollidersBlock(")
        self.assertIn("nearbyColliderBounds.HasPotentialInactiveObstacle(center, half, rotation)", block)
        self.assertLess(block.index("HasPotentialInactiveObstacle("),
                        block.index("Physics.OverlapBoxNonAlloc("))
        self.assertIn("if (n >= obstacles.Length)", block)
        self.assertIn("candidates = Physics.OverlapBox(center, half, rotation,", block)
        self.assertIn("if (collider.bounds.max.y < y + 0.1f) continue;", block)
        self.assertNotIn(".enabled = true", block)
        self.assertNotIn("Physics.SyncTransforms()", block)
        # Admission must cover the new prefab's overhang and height, not only
        # the old plan's nominal rectangular wall dimensions.
        self.assertIn("placementFootprints.TryGetValue(site, out Bounds local)", block)
        self.assertIn("Vector3 half = local.extents +", block)
        self.assertIn("rotation * local.center", block)

    def test_streamer_preserves_authored_streaming_contract(self):
        probe = csharp_block(STREAMER, "internal bool HasPotentialInactiveObstacle(")
        self.assertIn("streamed[i] && c != null && (includeActive", probe)
        self.assertIn(": !c.enabled)", probe)
        self.assertRegex(STREAMER,
            r"internal bool HasPotentialInactiveObstacle\([^)]*bool includeActive = false\)")
        self.assertIn("worldBounds[i].Intersects(probe)", probe)
        self.assertIn("if (probeVisited[i] == probeStamp) continue;", probe)
        self.assertNotIn(".enabled = true", probe)
        # The oversized-collider safety guard now uses long-index iteration
        # and a non-grid fallback. Preserve both physical cover paths.
        self.assertIn("for (long xCell = firstX; xCell <= lastX; xCell++)", STREAMER)
        self.assertIn("width * depth > MaxCellsPerCollider", STREAMER)
        self.assertIn("foreach (int i in oversizedIndices)", probe)

    def test_relocation_remains_bounded_and_validated(self):
        for signature in ("private bool TryRelocateInteractiveSite(",
                          "private IEnumerator RelocateInteractiveSiteAcrossFrames("):
            code = csharp_block(EXPANSION, signature)
            for phrase in ("foreach (Vector2 offset in RelocationOffsets)",
                           "ReservedCorridorBlocks(site, out _)",
                           "TryGround(site, terrains,", "ArchitectureGroundMatches(site, terrains, candidateY)",
                           "TreesBlock(site, terrains)", "CollidersBlock(site, candidateY)",
                           "site.x = originalX;", "site.z = originalZ;"):
                self.assertIn(phrase, code, signature)
        paced = csharp_block(EXPANSION, "private IEnumerator RelocateInteractiveSiteAcrossFrames(")
        loop = csharp_block(paced, "foreach (Vector2 offset in RelocationOffsets)")
        self.assertLess(loop.index("CollidersBlock(site, candidateY)"), loop.index("yield return null;"))
        self.assertIn("yield break;", loop)
        rollback = csharp_block(csharp_block(paced, "finally"), "if (!committed)")
        self.assertIn("site.x = originalX;", rollback)
        self.assertIn("site.z = originalZ;", rollback)


    def test_tree_blocked_interactive_homes_try_safe_relocation(self):
        placement = csharp_block(EXPANSION, "private IEnumerator PlaceSitesAcrossFrames(")
        setup = csharp_block(placement, "foreach (var site in plan.sites)")
        self.assertIn("bool blockedByReservation = ReservedCorridorBlocks(site, out string reservedSource);", setup)
        self.assertIn("bool blockedByTrees = !blockedByReservation && TreesBlock(site, terrains);", setup)
        self.assertIn("bool blockedByCollider = !blockedByReservation && !blockedByTrees && CollidersBlock(site, y);", setup)
        blocked = csharp_block(setup, "if (blockedByReservation || blockedByTrees || blockedByCollider)")
        interactive = csharp_block(blocked, "if (site.interactive)")
        self.assertIn("yield return RelocateInteractiveSiteAcrossFrames(site, terrains);", interactive)
        self.assertIn("relocated = TryRelocateInteractiveSite(site, terrains, out y);", interactive)
        self.assertIn("if (!relocated)", setup)
        # No early unconditional tree skip before the relocation decision.
        self.assertNotIn("if (TreesBlock(site, terrains))", setup)
        self.assertLess(setup.index("bool blockedByTrees ="),
                        setup.index("yield return RelocateInteractiveSiteAcrossFrames("))
        # Noninteractive sites must never be moved.
        self.assertIn("if (site.interactive)", setup)
        self.assertIn("if (!relocated)", setup)

    def test_obstacle_classification_only_counts_abandoned_sites(self):
        setup = csharp_block(EXPANSION, "private IEnumerator PlaceSitesAcrossFrames(")
        abandoned = csharp_block(setup, "if (!relocated)")
        self.assertIn("if (blockedByTrees) skippedTrees++;", abandoned)
        self.assertIn("skippedObstacle++;", abandoned)
        self.assertIn('Debug.LogWarning(', abandoned)
        self.assertIn('"AARIS_EXPANSION_OBSTACLE_SITE "', abandoned)
        self.assertIn('"AARIS_EXPANSION_RESERVED_SITE "', abandoned)
        self.assertIn('blockedByReservation ? " source=" + reservedSource', abandoned)
        self.assertIn("continue;", abandoned)
        # Accepting a relocated candidate still requires independent terrain,
        # foliage and collider verification. Invalid sites retain old values.
        relocate = csharp_block(EXPANSION, "private bool TryRelocateInteractiveSite(")
        self.assertIn("!TryGround(site, terrains, out _, out float candidateY)", relocate)
        self.assertIn("TreesBlock(site, terrains) || CollidersBlock(site, candidateY)", relocate)
        self.assertIn("site.x = originalX;", relocate)
        self.assertIn("site.z = originalZ;", relocate)


if __name__ == "__main__":
    unittest.main(verbosity=2)
