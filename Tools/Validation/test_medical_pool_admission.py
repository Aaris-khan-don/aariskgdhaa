#!/usr/bin/env python3
"""Real C# nearest-admission policy and fixed visual/physics budget contracts."""
import importlib.util
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
SCRIPTS = ROOT / "Assets/AarisWorld/Scripts"
SOURCE = (SCRIPTS / "AarisOfflineTacticalHUD.cs").read_text()
_SPEC = importlib.util.spec_from_file_location("aaris_receipt_stubs",
    ROOT / "Tools/Validation/test_runtime_compound_receipts.py")
_MODULE = importlib.util.module_from_spec(_SPEC)
_SPEC.loader.exec_module(_MODULE)

HARNESS = r'''
using System;
using Aaris.MapReview;
class AdmissionCases {
 static int Select(float candidate,params float[] retained){
  float far=AarisMedicalSupplyAdmission.ReplacementThresholdSquared(candidate*candidate);int chosen=-1;
  for(int i=0;i<retained.Length;i++)AarisMedicalSupplyAdmission.ConsiderFarthest(retained[i]*retained[i],i,ref far,ref chosen);
  return chosen;
 }
 static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
 static int Main(){try{
  Check(Select(5,5.1f,5.9f,6)==-1,"one metre hysteresis includes exact boundary");
  Check(Select(5,6.01f)==0,"strictly greater advantage admits");
  Check(Select(5.5f,18.5f,20.2f,24,28,30,33,38,41.2f)==7,"actual Valley retained pool must evict farthest");
  Check(Select(40,18,20,30,40,41)==-1,"farther incoming item cannot churn pool");
  Check(Select(0,0,1,1.01f)==2,"near pickup retains exact metre margin");
  Check(Select(5,20,20)==0,"equal farthest tie is stable");
  Check(Select(5,float.NaN,float.PositiveInfinity,7)==2,"invalid retained positions excluded");
  foreach(float invalid in new[]{-1f,float.NaN,float.PositiveInfinity,float.NegativeInfinity})
   Check(float.IsPositiveInfinity(AarisMedicalSupplyAdmission.ReplacementThresholdSquared(invalid)),"invalid incoming distance fails closed");
  Console.WriteLine("PASS medical admission: 11 independent selection/boundary cases");return 0;
 }catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
'''


class MedicalPoolAdmission(unittest.TestCase):
    def test_actual_production_csharp_nearest_policy(self):
        compiler, runtime = shutil.which("mcs"), shutil.which("mono")
        if compiler is None or runtime is None:
            self.fail("Required medical-admission C# gate needs mcs and mono; skipping is not valid")
        with tempfile.TemporaryDirectory(prefix="aaris-medical-admission-", dir="/tmp") as name:
            directory = Path(name)
            (directory / "Stubs.cs").write_text(_MODULE.STUBS)
            (directory / "Cases.cs").write_text(HARNESS)
            executable = directory / "Cases.exe"
            compiled = subprocess.run([compiler, "-langversion:latest", "-out:" + str(executable),
                str(directory / "Stubs.cs"), str(SCRIPTS / "AarisCompoundLootPlan.cs"),
                str(directory / "Cases.cs")], text=True, capture_output=True, timeout=60)
            self.assertEqual(compiled.returncode, 0, compiled.stdout + compiled.stderr)
            executed = subprocess.run([runtime, str(executable)], text=True, capture_output=True, timeout=15)
            self.assertEqual(executed.returncode, 0, executed.stdout + executed.stderr)
            self.assertIn("PASS medical admission", executed.stdout)

    def test_full_pool_retains_candidate_and_physics_budget(self):
        stream = SOURCE.split("private void StreamMedicalSites()", 1)[1].split(
            "private int FindMedicalReplacement(", 1)[0]
        self.assertIn("private const int MaxMedicalVisuals = 8;", SOURCE)
        self.assertIn("private const int MaxMedicalSpawnProbesPerFrame = 2;", SOURCE)
        self.assertIn("private const int MaxMobileMedicalCandidateChecksPerFrame = 48;", SOURCE)
        self.assertIn("while (medicalSpawnCursor < scanCount)", stream)
        self.assertNotIn("while (medicalSpawnCursor < scanCount && activeMedicalSites.Count", stream)
        self.assertLess(stream.index("candidateChecks >= MaxMobileMedicalCandidateChecksPerFrame"),
                        stream.index("int ordinal = medicalSpawnCursor++;"))
        self.assertRegex(stream, r"if \(\+\+probes == MaxMedicalSpawnProbesPerFrame && medicalSpawnCursor < scanCount\)\s+return;")
        self.assertIn("FindMedicalReplacement(playerPosition, candidateDistanceSquared) < 0", stream)

    def test_validation_precedes_replacement_and_failed_creation_restores(self):
        spawn = SOURCE.split("private bool TrySpawnMedicalCase(", 1)[1].split(
            "private static GameObject CreateMedicalVisual(", 1)[0]
        self.assertLess(spawn.index("Physics.OverlapBoxNonAlloc("), spawn.index("SuspendMedicalReplacement("))
        self.assertLess(spawn.index("if (replacementIndex < 0) return false;"),
                        spawn.index("SuspendMedicalReplacement("))
        pooled = spawn.split("IdleSupply idle =", 1)[1].split("#if UNITY_ANDROID", 1)[0]
        self.assertLess(pooled.index("SuspendMedicalReplacement(replacementIndex)"),
                        pooled.index("idle.root.SetActive(true);"))
        fresh = spawn.split("if (!immediateDrop && !AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.GroundSupply, due: true))", 1)[1]
        self.assertLess(fresh.index("deferredByBudget = true;"), fresh.index("SuspendMedicalReplacement(replacementIndex)"))
        self.assertLess(fresh.index("SuspendMedicalReplacement(replacementIndex)"),
                        fresh.index("GameObject root = AarisSupplyGeometry.Create(site.kind);"))
        self.assertRegex(fresh, r"if \(root == null\)\s*\{\s*RestoreMedicalReplacement\(displaced, replacementIndex\);\s*return false;")
        retire = SOURCE.split("private MedicalSite SuspendMedicalReplacement(", 1)[1].split(
            "private void OnLowMemory()", 1)[0]
        self.assertNotRegex(retire, r"\.taken\s*=")
        self.assertIn("retained.visual.SetActive(false);", retire)
        self.assertIn("activeMedicalSites.Insert(index, retained);", retire)


if __name__ == "__main__":
    unittest.main()
