#!/usr/bin/env python3
"""Synthetic 100-bot CPU QA must initialize the real terrain-probe cache."""
import unittest
from pathlib import Path

ROOT=Path(__file__).resolve().parents[2]
BENCH=(ROOT/"Assets/AarisWorld/Editor/AarisBotFrameBenchmark.cs").read_text()
AI=(ROOT/"Assets/AarisWorld/Scripts/AarisOfflineBRDirector.cs").read_text()
SETUP=BENCH.split("private static void Begin()",1)[1].split(
    "private static void SpawnRivals()",1)[0]
PROBE=AI.split("private bool TryGetGround(float x, float z,",1)[1].split(
    "private bool SpawnClear(",1)[0]
ACCESSOR=AI.split("internal bool TryVirtualGround(",1)[1].split(
    "internal void EnsureRivalArchitecturalSupport(",1)[0]
MOVE=AI.split("internal bool TryVirtualSupportedMove(",1)[1].split(
    "internal bool WouldCrossInactiveCover(",1)[0]
REMOTE=AI.split("private void TickVirtualCombat(",1)[1].split(
    "private static float HorizontalShotDistanceSquared(",1)[0]

class BenchmarkTerrainMetadata(unittest.TestCase):
    def test_cache_initialized_after_synthetic_terrain_and_before_bots(self):
        for s in (
            'Set(director, "terrains", new Terrain[] { qaTerrain });',
            '"CacheTerrainProbeMetadata", Private);',
            "metadataSetup.Invoke(director, null);",
            "QA_TERRAIN_CACHE_INITIALIZER_MISSING",
            "terrainData.size = new Vector3(2600f, 10f, 2600f);"):
            self.assertIn(s,SETUP)
        self.assertLess(SETUP.index('Set(director, "terrains",'),
                        SETUP.index("metadataSetup.Invoke(director, null);"))
        self.assertLess(SETUP.index("metadataSetup.Invoke(director, null);"),
                        SETUP.index("botTransforms = new Transform[100];"))

    def test_same_ground_rules_for_production_and_qa(self):
        self.assertIn("TerrainProbeMeta meta = terrainProbeMeta[i];",PROBE)
        self.assertIn("data.GetInterpolatedNormal(u, v).y < 0.78f",PROBE)
        self.assertIn("origin.y + tile.SampleHeight(new Vector3(x, 0f, z))",PROBE)
        self.assertIn("height > OceanCutoff",PROBE)
        self.assertIn("CacheTerrainProbeMetadata();",AI)
        # Architectural support now owns movement. Follow its real call chain
        # to the SAME cached terrain accessor used by the benchmark's director.
        self.assertIn("bool clearStep = smoothVirtualMotion",REMOTE)
        self.assertIn("owner.TryVirtualMotionPath(selfPosition, step, virtualMotionPath, out checkedPoints, out next)",REMOTE)
        self.assertIn("owner.TryVirtualSupportedMove(selfPosition, step, out next)",REMOTE)
        self.assertIn("if (!clearStep) continue;",REMOTE)
        # Visible interpolation and hidden movement share the same support
        # resolver, including its cached terrain and architectural checks.
        supported=MOVE.split("internal bool TryVirtualMotionPath(",1)[0]
        motion=MOVE.split("internal bool TryVirtualMotionPath(",1)[1].split(
            "private bool ResolveVirtualSupportedMove(",1)[0]
        self.assertIn("=> ResolveVirtualSupportedMove(from, displacement, out result, null, out _);",supported)
        self.assertIn("=> ResolveVirtualSupportedMove(from, displacement, out result, points, out pointCount);",motion)
        self.assertIn("if (!TryVirtualGround(next.x, next.z, out float ground)) return false;",MOVE)
        self.assertIn("TryVirtualGround(desired.x, desired.z, out float ground)",MOVE)
        self.assertIn("nearbyColliders.TryResolveArchitecturalStep(current, desired, ground, out current)",MOVE)
        self.assertIn("return TryGetGround(x, z, out height, margin: 0f);",ACCESSOR)

    def test_100_bots_live_far_simulation_contract(self):
        for s in ("for (int i = 0; i < 100; i++)",
                  "100 lightweight rivals spawned",
                  "director.TickDormantRivals(Time.time)",
                  "REMOTE_BOTS_NOT_MOVING",
                  "moved != botTransforms.Length",
                  "virtualized < 90"):
            self.assertIn(s,BENCH)

if __name__=="__main__":
    unittest.main()
