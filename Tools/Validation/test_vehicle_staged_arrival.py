"""Source contracts for paced vehicle arrival. Runtime timing needs Unity."""
from pathlib import Path
import unittest

from run_runtime_native_work_csharp import braced

SCRIPTS = Path(__file__).resolve().parents[2] / "Assets/AarisWorld/Scripts"
WORLD = (SCRIPTS / "AarisVehicleWorld.cs").read_text(encoding="utf-8")
MOTOR = (SCRIPTS / "AarisVehicleMotor.cs").read_text(encoding="utf-8")


class StagedArrival(unittest.TestCase):
    def test_editor_first_car_compilation_is_optional_and_after_texture_requests(self):
        inventory = (SCRIPTS / "AarisWeaponInventory.cs").read_text(encoding="utf-8")
        start = braced(inventory, "private IEnumerator Start()")
        guard = "#if UNITY_EDITOR && ENABLE_MONO"
        self.ordered(start, "yield return request;", guard, "AarisVehicleWorld.ActiveWorld",
                     "FreshVehicleBuilds == 0", "AarisVehicleWorld.FirstBuildMethods",
                     "AarisVehicleMotor.FirstBuildMethods", "#endif")
        for source, fit, finish in ((WORLD, "TryFitVehicle", "FinishVehicle"),
                                    (MOTOR, "ConfigureChassis", "BuildLampDetail")):
            names = braced(source, "internal static readonly string[] FirstBuildMethods")
            self.assertIn("nameof(" + fit + ")", names)
            self.assertIn("nameof(" + finish + ")", names)
            self.assertIn(names, source.split(guard, 1)[1].split("#endif", 1)[0])
        prepare = braced(inventory, "private IEnumerator PrepareEditorMethods(")
        self.ordered(prepare, "foreach (var method", "yield return null;", "FlightEnded(drop)",
                     "!QuietFlightFrame(drop)", "IsInteractionFrame", "GetFunctionPointer()")
        self.assertNotIn(".Invoke(", prepare)

    def ordered(self, body, *tokens):
        offset = 0
        for token in tokens:
            self.assertIn(token, body[offset:], token)
            offset = body.index(token, offset) + len(token)

    def test_one_hidden_body_spends_a_real_slot_without_taking_ownership(self):
        gate = braced(WORLD, "private bool CanStageFit(")
        for rule in ("paceVehicleTransitions", "distanceSq > 12f * 12f",
                     "record.type.useEmbeddedAuthoredWheels", "record.failedSpawnProbes == 0",
                     "now >= retryBodyPreparationAt", "!AarisAndroidMemoryPressure.RecentPressure",
                     "preparedBodyOperation == null", "preparedBodySource == prefabs[typeIndex]",
                     "!HasReusableParkedVehicle("):
            self.assertIn(rule, gate)
        poll = braced(WORLD, "private void Update()")
        self.ordered(poll, "pendingFit.record == null", "StartPreparedBodyClone(",
                     "TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.RoadVehicle",
                     "using var placementTimer", "pendingFit.record == null && CanStageFit(",
                     "out pendingFit", "pendingFit.root.SetActive(false)", "nextPoll = now;",
                     "return;", "spawnProbes++;", "TryResolvePlanned(record,",
                     "if (!Build(record, pos))", "RetireVehicle(parkedVictim,")
        fit = braced(WORLD, "private bool TryFitVehicle(")
        self.ordered(fit, "TryConsumePreparedBody(", "HasRenderableVehicleBody(",
                     "AlignEmbeddedTyresToRoad(", "HasPlausibleAuthoredSilhouette(", "new VehicleFit")
        for forbidden in ("BindVehicle(", "AddComponent<AarisVehicleMotor>", "record.visible ="):
            self.assertNotIn(forbidden, fit)

    def test_retirement_invalidation_and_timeout_leave_live_cars_alone(self):
        discard = braced(WORLD, "private void DiscardFit()")
        self.ordered(discard, "pendingFit.root", "pendingFit = default;", "Destroy(root);",
                     "ReserveNativeTeardownFrame()")
        self.assertNotIn("visible", discard)
        self.assertIn("DiscardFit();", braced(WORLD, "private void OnDisable()"))
        poll = braced(WORLD, "private void Update()")
        self.ordered(poll, "if (lowMemoryPending)", "DiscardFit();", "now >= fitExpiresAt",
                     "LoadRadius * LoadRadius", "TryClaimVehicleRetirement()",
                     "retryBodyPreparationAt = now + 2f;", "DiscardFit();",
                     "pendingFit.record != record", "pendingFit.source != prefabs[selectedType]",
                     "pendingFit.wheelSource != wheelPrefabs[selectedType]", "DiscardFit();",
                     "if (!TryResolvePlanned(", "DiscardFit();", "if (!Build(record, pos))")

    def test_reuse_precedes_activation_and_fresh_build_remains_available(self):
        build = braced(WORLD, "private bool Build(AarisVehicleRecord record,")
        self.ordered(build, "TryReuseParkedVehicle(", "pendingFit.record == record",
                     "pendingFit.source == source", "pendingFit.wheelSource == wheelSource",
                     "pendingFit = default;", "SetPositionAndRotation(pos, record.rotation)",
                     "ready.root.SetActive(true);", "FinishVehicle(typeIndex, ready)",
                     "TryFitVehicle(record, pos,", "FinishVehicle(typeIndex, fit)")
        finish = braced(WORLD, "private bool FinishVehicle(")
        self.ordered(finish, "AddComponent<AarisVehicleMotor>", "FitShellAndWheelbase(",
                     "if (!wheelsAttached)", "RestoreStreamedDamage(", "BindVehicle(")

    def test_shared_brakes_get_one_optional_slice_and_a_required_fallback(self):
        warm = braced(WORLD, "private IEnumerator PrewarmBodyMaterials(")
        self.ordered(warm, "sharedBrakeCaliperMesh == null", "yield return null;",
                     "IsPrewarmSource(", "TryClaimOptionalModelBuild()", "WorkTimer(",
                     "EnsureBrakeCaliperResources();")
        self.ordered(braced(WORLD, "private void AttachBrakeCalipers("),
                     "EnsureBrakeCaliperResources();", "motor.ConfigureBrakeCalipers(")

    def test_authored_lenses_only_and_immediate_driver_override(self):
        self.ordered(braced(MOTOR, "public void ConfigureExteriorLights("),
                     "if (hasAuthoredLenses && viewer != null && driver == null)",
                     "pendingLens = sharedLensMesh;", "return;", "BuildLampDetail(")
        self.ordered(braced(MOTOR, "private void UpdateLampDetailLod()"),
                     "Time.unscaledTime + .4f", "distanceSq <= 32f * 32f",
                     "Time.frameCount != lampScheduledFrame", "!AarisAndroidMemoryPressure.RecentPressure",
                     "!AarisAndroidThermalGovernor.SuspendSpeculativePrefetch",
                     "TryClaimOptionalModelBuild()", "WorkTimer(", "CompleteLampDetail();")
        self.ordered(braced(MOTOR, "private void CompleteLampDetail()"),
                     "pendingLens == null || frontLamps != null", "BuildLampDetail(", "pendingLens = null;")
        self.ordered(braced(MOTOR, "public bool TryTakeDriver("),
                     "!IsSafeToExit", "driver = session;", "CompleteLampDetail();",
                     "lampDetailRoot.SetActive(true);", "EnsureRoadHeadlight();", "RefreshExteriorLights();")
