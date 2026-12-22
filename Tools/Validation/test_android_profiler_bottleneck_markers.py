#!/usr/bin/env python3
"""Source contracts for Unity 6 optional CPU profiler attribution markers.

A static test cannot prove native Unity compile, player frames or GPU origin.
"""
from collections import Counter
from pathlib import Path
import re
import unittest
from run_runtime_native_work_csharp import braced

ROOT = Path(__file__).resolve().parents[2]
SCRIPTS = ROOT / "Assets" / "AarisWorld" / "Scripts"

# Each method is synchronous; never keep an AutoScope alive across a
# coroutine yield, which would misleadingly measure elapsed frame time.
MARKERS = [
    ("AarisCharacterVisual.cs", "private bool TryInstantiateCharacter(", "k_CharacterRig",
     "Aaris.Startup.CharacterRigInstantiate"),
    ("AarisVehicleWorld.cs", "private bool Build(AarisVehicleRecord record,", "k_VehicleBuild",
     "Aaris.Streaming.VehicleBuild"),
    ("AarisVehicleWorld.cs", "private bool TryResolvePlanned(", "k_VehiclePlacement",
     "Aaris.Streaming.VehiclePlacement"),
    ("AarisVehicleWorld.cs", "private bool TryFitVehicle(", "k_VehicleFit",
     "Aaris.Streaming.VehicleFit"),
    ("AarisVehicleWorld.cs", "private bool FinishVehicle(", "k_VehicleFinish",
     "Aaris.Streaming.VehicleFinish"),
    ("AarisVehicleWorld.cs", "private bool TryReuseParkedVehicle(", "k_VehicleReuse",
     "Aaris.Streaming.VehicleReuse"),
    ("AarisNearbyColliders.cs", "private void IndexCollider(int i)", "k_ColliderGridIndex",
     "Aaris.Startup.ColliderGridItem"),
    ("AarisSettlementExpansion.cs", "private bool TreesBlock(AarisExpansionSite site,",
     "k_TreeClearance", "Aaris.Startup.TreeClearance"),
    ("AarisOfflineDropVisuals.cs", "internal static GameObject CreatePlane(", "k_PlaneCreate",
     "Aaris.Startup.PlaneCreate"),
    ("AarisMobileRuntime.cs", "private void Record(string reason)", "k_DiagnosticsRecord",
     "Aaris.Diagnostics.Record"),
]

# Match the exact guard with no nested directive or alternative release arm.
GUARDED = re.compile(r"(?m)^#if UNITY_EDITOR \|\| DEVELOPMENT_BUILD\n([^#]*)^#endif")


class AndroidBottleneckProfilerMarkers(unittest.TestCase):
    def test_every_phase_has_one_unique_label_and_compiles_out_of_release(self):
        labels = set()
        for filename, method, field, label in MARKERS:
            with self.subTest(phase=filename):
                code = (SCRIPTS / filename).read_text(encoding="utf-8")
                self.assertIn("using Unity.Profiling;", code)
                self.assertEqual(code.count(f'new ProfilerMarker("{label}")'), 1)
                self.assertEqual(code.count(f"using var profilerScope = {field}.Auto();"), 1)
                # No marker scope is active in a normal Release APK; Development
                # Build or Editor only. This test also catches accidental
                # always-on sampling while optimizing 4GB Android devices.
                declaration = (f"private static readonly ProfilerMarker {field} =\n"
                               f'            new ProfilerMarker("{label}");')
                scope = f"using var profilerScope = {field}.Auto();"
                self.assertTrue(any(declaration in block for block in GUARDED.findall(code)), field)
                self.assertTrue(any(scope in block for block in GUARDED.findall(braced(code, method))), field)
                self.assertNotIn(label, labels)
                labels.add(label)

    def test_no_profiling_samples_wrap_unbounded_coroutines(self):
        counts = Counter(marker[0] for marker in MARKERS)
        for filename, method, field, _ in MARKERS:
            with self.subTest(file=filename, marker=field):
                code = (SCRIPTS / filename).read_text(encoding="utf-8")
                self.assertEqual(code.count(".Auto();"), counts[filename])
                # Long multiline signatures/comments are harmless. Inspect
                # the actual containing body instead of its character offset.
                body = braced(code, method)
                self.assertIn(f"using var profilerScope = {field}.Auto();", body)
                self.assertNotRegex(body, r"(?m)^\s*yield\s+(return|break)\b")

    def test_instrumented_original_runtime_paths_still_exist(self):
        character = (SCRIPTS / "AarisCharacterVisual.cs").read_text()
        car = (SCRIPTS / "AarisVehicleWorld.cs").read_text()
        colliders = (SCRIPTS / "AarisNearbyColliders.cs").read_text()
        trees = (SCRIPTS / "AarisSettlementExpansion.cs").read_text()
        plane = (SCRIPTS / "AarisOfflineDropVisuals.cs").read_text()
        diagnostics = (SCRIPTS / "AarisMobileRuntime.cs").read_text()
        self.assertIn("Instantiate(source, transform, false);", character)
        self.assertIn("private bool Build(AarisVehicleRecord record, Vector3 pos)", car)
        self.assertIn("worldBounds[i] = new Bounds(m.MultiplyPoint3x4", colliders)
        self.assertIn("IndexCollider(indexCursor);", colliders)
        self.assertIn("treeCache.TryGetValue(terrain, out AarisTreeClearanceIndex", trees)
        self.assertIn("internal static GameObject CreatePlane(", plane)
        self.assertIn('encoded = JsonUtility.ToJson(this);', diagnostics)
        record = diagnostics.split("private void Record(string reason)", 1)[1].split(
            "private static string InitializeLogFile(", 1)[0]
        self.assertIn('diagnosticWriter.EnqueueSnapshot(diagnosticSession, reason, s);', record)
        self.assertNotIn('JsonUtility.ToJson(', record)
        self.assertIn('Record("frame-stall");', diagnostics)


if __name__ == "__main__":
    unittest.main(verbosity=2)
