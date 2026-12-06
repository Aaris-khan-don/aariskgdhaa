#!/usr/bin/env python3
"""Static regression checks for optional Android model IO admission.

These tests verify source invariants; they are not a Unity compile or a
Snapdragon 680 runtime benchmark.
"""
from pathlib import Path
import unittest

SRC = Path(__file__).resolve().parents[2] / "Assets/AarisWorld/Scripts"
GATE = (SRC / "AarisMobileStreamingFrameGate.cs").read_text()
CARS = (SRC / "AarisVehicleWorld.cs").read_text()
BIKES = (SRC / "AarisRoadsideBikeScenery.cs").read_text()
RIVALS = (SRC / "AarisOfflineBRDirector.cs").read_text()
WEAPONS = (SRC / "AarisWeaponCatalog.cs").read_text()


class OptionalAssetAdmission(unittest.TestCase):
    def test_budget_is_android_only_and_preserves_fast_phones(self):
        self.assertIn("#if UNITY_ANDROID && !UNITY_EDITOR", GATE)
        self.assertIn("bool constrained = IsConstrainedDevice();", GATE)
        self.assertIn("if (IsOptionalImportBusy()) return false;", GATE)
        self.assertIn("if (!optionalLoadInFlight.isDone)", GATE)
        self.assertIn("if (!TryClaimOptionalModelBuild()) return null;", GATE)
        self.assertIn("optionalLoadInFlight = request;", GATE)
        self.assertIn("optionalLoadInFlight = null;", GATE)

    def test_admission_preserves_unmodified_assets_and_priority(self):
        self.assertIn("Resources.LoadAsync<T>(path)", GATE)
        self.assertIn("request.priority = -1;", GATE)
        self.assertNotIn("QualitySettings", GATE)
        self.assertNotIn("TerrainData", GATE)
        self.assertNotIn("renderScale", GATE)
        self.assertNotIn("mipmapLimit", GATE)

    def test_vehicle_startup_and_proximity_imports_share_admission(self):
        self.assertIn(
            "while ((request = AarisMobileStreamingFrameGate.TryStartRequiredVehicleLoadAsync<GameObject>(path)) == null)",
            CARS)
        self.assertIn("TryStartVehicleTypeLoad(i,\n                item.authoredModelResource)", CARS)
        self.assertIn("if (request == null) return false;", CARS)
        self.assertIn("TryStartVehicleTypeLoad(i,\n                        item.fallbackAuthoredModelResource)", CARS)
        self.assertIn("if (fallback == null) continue;", CARS)
        self.assertIn("authoredBodyRequests[i] = fallback;", CARS)

    def test_type_routing_retains_optional_prefetch_and_shared_import_fence(self):
        load = CARS.split("private ResourceRequest TryStartVehicleTypeLoad(", 1)[1].split(
            "private bool EnsureAuthoredMaterialsReady(", 1)[0]
        self.assertIn("return IsVehicleTypeRequired(typeIndex)", load)
        self.assertIn("? AarisMobileStreamingFrameGate.TryStartRequiredVehicleLoadAsync<GameObject>(path)", load)
        self.assertIn(": AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<GameObject>(path)", load)
        required = GATE.split("internal static ResourceRequest TryStartRequiredVehicleLoadAsync<T>(", 1)[1].split(
            "internal static bool TryClaimUrgentSceneLoad()", 1)[0]
        self.assertIn("!TryClaimRequiredVehicleWork()", required)
        self.assertIn("request.priority = -1;", required)
        self.assertIn("if (IsConstrainedDevice()) optionalLoadInFlight = request;", required)

    def test_completed_vehicle_request_is_not_lost_on_busy_frame(self):
        chunk = CARS.split("private void PumpAuthoredBodyLoads()", 1)[1].split(
            "private bool StartAuthoredBodyPrewarm(", 1)[0]
        # The first bodyRequests[i]=null is the already admitted wheel
        # branch, not the pending body-import branch. Scope them separately.
        wheel = chunk.split("if (authoredBodiesAwaitingWheels[i] != null)", 1)[1].split(
            "#endif", 1)[0]
        self.assertLess(wheel.index("!TryClaimVehicleTypeWork(i)"),
                        wheel.index("CommitAuthoredBody(i, authoredBodiesAwaitingWheels[i],"))
        self.assertLess(wheel.index("CommitAuthoredBody(i, authoredBodiesAwaitingWheels[i],"),
                        wheel.index("authoredBodyRequests[i] = null;"))
        body = chunk.split("var request = authoredBodyRequests[i];", 1)[1].split(
            "var item = vehicleTypes[i];", 1)[0]
        self.assertLess(body.index("if (!TryClaimVehicleTypeWork(i))"),
                        body.index("authoredBodyRequests[i] = null;"))
        self.assertLess(chunk.index("if (fallback == null) continue;"),
                        chunk.index("authoredBodyRequests[i] = fallback;"))
        self.assertIn("else\n                {\n                    authoredBodyRequests[i] = null;", chunk)

    def test_bike_and_rival_prewarm_share_global_slot(self):
        self.assertIn(
            "bikePrewarm = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<GameObject>(ModelResource);",
            BIKES)
        self.assertIn("if (bikePrewarm == null) return;", BIKES)
        self.assertIn("RivalVisualResourcePaths[i])) == null)", RIVALS)
        self.assertIn("TryStartRivalBootstrapLoadAsync<AnimationClip>(idlePath)", RIVALS)
        self.assertIn("TryStartRivalBootstrapLoadAsync<AnimationClip>(runPath)", RIVALS)
        self.assertIn("yield return request;", RIVALS)

    def test_vehicle_setup_is_budgeted_after_fallback_prewarm(self):
        boot = CARS.split("private IEnumerator SetupAfterBudgetAndroidPrewarm(", 1)[1].split(
            "private bool Setup()", 1)[0]
        self.assertLess(
            boot.index("while (!AarisMobileStreamingFrameGate.TryClaimRequiredVehicleWork())"),
            boot.index("if (!Setup(preloadedPoints, text))"))
        self.assertIn("yield return null;", boot)
        self.assertIn("AttachSessionAndHud(motor, this);", boot)

    def test_rival_prefab_native_inspection_waits_for_a_free_frame(self):
        prewarm = RIVALS.split("private IEnumerator PrewarmRivalVisuals()", 1)[1].split(
            "private static bool IsUsableRivalClip(", 1)[0]
        self.assertLess(prewarm.index("GameObject candidate = request.asset as GameObject;"),
                        prewarm.index("while (!TryClaimRivalBootstrapWork())"))
        self.assertLess(prewarm.index("while (!TryClaimRivalBootstrapWork())"),
                        prewarm.index("if (HasRenderableRivalPrefab(candidate))"))
        self.assertIn("if (candidate != null)", prewarm)

    def test_essential_weapon_preload_never_waits_for_optional_gate(self):
        # The player must not lose access to gameplay-critical weapons if an
        # optional vehicle/bike/rival request is still in flight.
        self.assertIn("Resources.LoadAsync<GameObject>(spec.VisualResource)", WEAPONS)
        self.assertNotIn("TryStartOptionalLoadAsync", WEAPONS)


if __name__ == "__main__":
    unittest.main(verbosity=2)
