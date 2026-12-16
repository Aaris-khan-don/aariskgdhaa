#!/usr/bin/env python3
"""Regression contracts for low-RAM vehicle bootstrap prewarming.

Structural checks only. Unity Editor compilation and Android profiling remain
separate acceptance gates. This never changes prefabs or serialized data.
"""
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[2]
SOURCE = (ROOT / "Assets/AarisWorld/Scripts/AarisVehicleWorld.cs").read_text()


class BudgetAndroidVehicleWarmup(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.bootstrap = SOURCE.split("internal static void EnsureForPlayer(", 1)[1].split(
            "private bool Setup()", 1
        )[0]
        cls.update = SOURCE.split("private void Update()", 1)[1].split(
            "float now = Time.unscaledTime;", 1
        )[0]

    def test_4gb_or_constrained_gpu_uses_async_boot(self):
        self.assertIn("SystemInfo.systemMemorySize <= 4096", self.bootstrap)
        self.assertIn("AarisMobileRuntime.UseConstrainedGpuStreamingBudget()", self.bootstrap)
        self.assertIn("world.StartCoroutine(world.SetupAfterBudgetAndroidPrewarm(motor))", self.bootstrap)
        self.assertIn("#if UNITY_ANDROID && !UNITY_EDITOR", self.bootstrap)

    def test_sequential_resource_requests_and_frame_yields(self):
        warmup = self.bootstrap.split(
            "private IEnumerator SetupAfterBudgetAndroidPrewarm(", 1
        )[1]
        self.assertIn('Resources.LoadAsync<TextAsset>("AarisVehicles/vehicle_catalog")', warmup)
        # Optional vehicle models now share the one low-RAM prewarm
        # admission. The gate owns LoadAsync and low-priority scheduling.
        self.assertIn(
            "AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<GameObject>(path, AarisMobileStreamingFrameGate.Work.RoadVehicle, due: true)",
            warmup)
        self.assertIn("while ((request =", warmup)
        gate = (ROOT / "Assets/AarisWorld/Scripts/AarisMobileStreamingFrameGate.cs").read_text()
        self.assertIn("Resources.LoadAsync<T>(path)", gate)
        self.assertIn("request.priority = -1;", gate)
        self.assertIn("yield return request;", warmup)
        self.assertIn("yield return null;", warmup)
        self.assertIn("new Dictionary<string, GameObject>(StringComparer.Ordinal)", self.bootstrap)
        self.assertIn("preload.models.ContainsKey(path)", warmup)
        self.assertIn("preload.models.Add(path, request.asset as GameObject);", warmup)
        self.assertIn("TryStartOptionalLoadAsync<Texture2D>(", warmup)
        self.assertLess(warmup.index("yield return paletteRequest;"), warmup.index("if (!Setup("))
        self.assertLess(warmup.index("if (!Setup("), warmup.index("preload = null;"))
        self.assertIn("preload.models.TryGetValue(item.modelResource, out prefabs[i])", SOURCE)
        self.assertIn("preload.models.TryGetValue(item.wheelResource, out wheelPrefabs[i])", SOURCE)
        self.assertIn("if (preload != null) palette = preload.palette;", SOURCE)
        self.assertIn("if (preload?.definitions != null) definitions = preload.definitions;", SOURCE)
        self.assertIn("type.modelResource, type.wheelResource", warmup)
        self.assertNotIn("type.authoredModelResource", warmup)
        self.assertNotIn("Instantiate(", warmup)
        self.assertLess(warmup.index("yield return request;"), warmup.index("if (!Setup(preloadedPoints, text))"))

    def test_original_validation_and_vehicles_kept(self):
        self.assertIn("if (!world.Setup()) { Destroy(obj); return; }", self.bootstrap)
        self.assertIn("if (!Setup(preloadedPoints, text)) { Destroy(gameObject); yield break; }", self.bootstrap)
        self.assertIn("AttachSessionAndHud(motor, this);", self.bootstrap)
        self.assertIn("AttachSessionAndHud(motor, world);", self.bootstrap)
        self.assertIn("private const int TargetVehicles = 44;", SOURCE)
        self.assertIn("preserveAuthoredUrpMaterials", SOURCE)
        self.assertIn("PumpAuthoredBodyLoads();", SOURCE)
        self.assertIn("if (player == null || vehicleTypes == null || prefabs == null) return;", self.update)

    def test_no_serialized_visual_quality_changes(self):
        self.assertIn("using System.Collections;", SOURCE)
        self.assertIn("var hud = hudObject.AddComponent<AarisVehicleHUD>();", SOURCE)
        self.assertIn("var session = motor.GetComponent<AarisVehicleSession>();", SOURCE)
        self.assertIn("prefabs[i] = Resources.Load<GameObject>(item.modelResource);", SOURCE)
        self.assertIn("wheelPrefabs[i] = Resources.Load<GameObject>(item.wheelResource);", SOURCE)


if __name__ == "__main__":
    unittest.main()
