#!/usr/bin/env python3
"""Regression tests for privacy-safe, evidence-only Unity diagnostics analysis."""
from io import StringIO
import importlib.util
import json
from pathlib import Path
import unittest

PATH = Path(__file__).with_name("analyze_android_runtime_diagnostics.py")
SPEC = importlib.util.spec_from_file_location("aaris_runtime_diagnostics", PATH)
MOD = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(MOD)


def report(*items):
    return MOD.analyze(StringIO("".join(
        json.dumps(i) + "\n" if isinstance(i, dict) else i + "\n" for i in items)))


class RuntimeDiagnosticEvidence(unittest.TestCase):
    def test_interval_rate_and_display_target_have_distinct_scopes(self):
        sample = {"reason": "sample", "targetFps": 60, "effectiveTargetFps": 45,
                  "cpuOnlyTimingSamples": 2, "latestCpuOnlyFrameMs": 13.5,
                  "peakFixedStepsPerRender": 3, "interval": {"frames": 510, "seconds": 15}}
        data = report(sample, dict(sample, effectiveTargetFps=30, targetFps=30,
                                   cpuOnlyTimingSamples=0, interval={"frames": 450, "seconds": 15}),
                      dict(sample, effectiveTargetFps=10**400, targetFps="private",
                           latestCpuOnlyFrameMs=-1, interval={"frames": 4, "seconds": 0}),
                      "[" * 2000 + "]" * 2000)
        first, second, legacy = [i["pacing"] for i in data["intervals"]["recent"]]
        self.assertEqual(first, dict(requestedFpsAtEnd=60, effectiveFpsAtEnd=45,
                                    targetMsAtEnd=22.222, intervalFps=34,
                                    peakFixedStepsPerRender=3, lastCpuOnlyMs=13.5))
        self.assertEqual(second["intervalFps"], 30)
        self.assertEqual(second["targetMsAtEnd"], 33.333)
        self.assertIsNone(second["lastCpuOnlyMs"])
        for key in ("intervalFps", "effectiveFpsAtEnd", "requestedFpsAtEnd", "targetMsAtEnd", "lastCpuOnlyMs"):
            self.assertIsNone(legacy[key])
        self.assertNotIn("private", json.dumps(data["intervals"]))
        self.assertEqual(data["invalid_records"], 1)

    def test_slow_frame_markers_are_scoped_to_the_interval(self):
        window = dict(frames=400, slowActivityOnly=1, slowStreamingOnly=3, slowBoth=1,
                      slowUnmarked=2, slowestFrameInInterval=4, slowestActivityMask=2 | 1024,
                      slowestStreamingMask=8 | 64, slowestActivity="private input")
        quiet = dict.fromkeys(window, 0)
        quiet["frames"] = 450
        cases = [window, quiet, {"frames": 6}, dict(window, slowBoth=True),
                 dict(window, slowestActivityMask=4096), dict(window, slowestFrameInInterval=401),
                 dict(window, slowestStreamingMask="private input"), dict(window, slowBoth=0),
                 dict(window, slowUnmarked=400)]
        result = report(*({"reason": "sample", "interval": case} for case in cases))
        values = [i["slowFrames"] for i in result["intervals"]["recent"]]
        self.assertEqual(values[0]["atLeast50Ms"], 7)
        self.assertEqual(values[0]["slowestActivity"], ["Shot", "BotWake"])
        self.assertEqual(values[0]["slowestStreaming"], ["VisualIn", "RivalRig"])
        self.assertEqual(values[1]["atLeast50Ms"], 0)
        self.assertIsNone(values[1]["slowestFrameInInterval"])
        self.assertTrue(all(v is None for v in values[2:]))
        self.assertNotIn("private input", json.dumps(result))

    def test_loot_retirement_keeps_existing_streaming_bits(self):
        window = dict(frames=30, slowActivityOnly=0, slowStreamingOnly=1, slowBoth=0,
                      slowUnmarked=0, slowestFrameInInterval=8, slowestActivityMask=0,
                      slowestStreamingMask=(1 << 11) | (1 << 15) | (1 << 16))
        sample = report({"reason": "sample", "interval": window})["intervals"]["recent"][0]
        self.assertEqual(sample["slowFrames"]["slowestStreaming"],
                         ["GroundLoot", "FlightVisual", "LootRetirement"])

    def test_streaming_policy_and_counters_require_valid_evidence(self):
        empty = report({"reason": "sample"})["optional_streaming"]
        self.assertTrue(all(value is None for value in empty.values()))
        result = report(
            {"reason": "sample", "optionalStreamConstrained": True,
             "optionalStreamImportDeferrals": 4,
             "optionalStreamImportSettleDeferrals": 3,
             "optionalStreamPressureDeferredFrames": 2},
            {"reason": "sample", "optionalStreamConstrained": "private-device-name",
             "optionalStreamImportDeferrals": -1,
             "optionalStreamImportSettleDeferrals": True,
             "optionalStreamPressureDeferredFrames": float("inf")})
        self.assertEqual(result["optional_streaming"], {
            "constrained_policy_when_observed": True,
            "import_busy_attempts_cumulative_max": 4,
            "integration_frame_attempts_cumulative_max": 3,
            "pressure_recovery_frames_cumulative_max": 2,
        })
        self.assertNotIn("private-device-name", json.dumps(result))

    def test_full_interval_trends_are_bounded_and_exclude_rolling_events(self):
        window = {"frames": 450, "seconds": 15, "maxMs": 2712, "p99Ms": 60.25,
                  "collections": 1, "unexpected": "private-device-name"}
        rows = [{"reason": "sample", "interval": window, "seconds": i * 15,
                 "androidThermalStatus": -1, "androidForecastThermalHeadroom": .85,
                 "managedBytes": 1024, "meanGpuFrameMs": 0} for i in range(1, 124)]
        result = report(*rows, {"reason": "frame-stall", "interval": window},
                        {"reason": "sample", "interval": {"frames": False}},
                        {"reason": "sample", "frameSamples": 180})
        intervals = result["intervals"]
        self.assertEqual(intervals["samples"], 123)
        self.assertEqual(intervals["older_samples_omitted"], 3)
        first = intervals["recent"][0]
        self.assertEqual(first["endUnscaledSeconds"], 60)
        self.assertEqual(first["seconds"], 15)
        self.assertEqual(first["maxMs"], 2712)
        self.assertEqual(first["p99Ms"], 60.25)
        self.assertEqual(first["androidForecastThermalHeadroom"], .85)
        self.assertIsNone(first["androidThermalStatus"])
        self.assertNotIn("meanGpuFrameMs", first)
        self.assertNotIn("private-device-name", json.dumps(result))
        self.assertIsNone(result["frame_windows"]["max_recorded_rolling_frame_ms"])

    def test_empty_log_does_not_invent_crash_cause(self):
        result = MOD.analyze([])
        self.assertEqual(result["valid_records"], 0)
        self.assertIsNone(result["frame_windows"]["max_recorded_rolling_frame_ms"])
        self.assertIsNone(result["aircraft_startup"]["total_visual_create_ms_max"])
        self.assertIn("No valid Aaris JSON telemetry was provided",
                      result["signals_to_investigate"])
        self.assertNotIn("driver deadlock", json.dumps(result).lower())

    def test_reports_stall_and_nearby_unload_without_causation(self):
        result = report(
            {"reason": "low-memory", "assetUnloadStartedCount": 1,
             "assetUnloadInProgress": True},
            {"reason": "frame-stall", "assetUnloadInProgress": True,
             "maxFrameMs": 3100, "p95FrameMs": 45},
            {"reason": "asset-unload-complete", "assetUnloadCompletedCount": 1,
             "lastAssetUnloadElapsedMs": 1500},
            {"reason": "sample", "p95FrameMs": 70, "maxFrameMs": 3100})
        self.assertEqual(result["frame_windows"]["explicit_stall_reports"], 1)
        self.assertEqual(result["memory_recovery"]["low_memory_reports"], 1)
        self.assertEqual(result["memory_recovery"]["stall_records_during_asset_unload"], 1)
        self.assertEqual(result["memory_recovery"]["max_reported_unload_wall_ms"], 1500)
        self.assertEqual(result["frame_windows"]["max_recorded_p95_ms"], 70)
        self.assertIn("association is not causation", json.dumps(result))

    def test_plane_stages_remain_independent_and_unknown_is_null(self):
        result = report(
            {"reason": "start", "planeModelResolveMs": -1, "planeInstantiateMs": -1,
             "planeTotalCreationMs": -1},
            {"reason": "startup", "planeModelResolveMs": 140,
             "planeInstantiateMs": 30, "planeTotalCreationMs": 205,
             "planeHighDetailSelected": True})
        self.assertEqual(result["aircraft_startup"]["model_resolve_ms_max"], 140)
        self.assertEqual(result["aircraft_startup"]["prefab_instantiate_ms_max"], 30)
        self.assertEqual(result["aircraft_startup"]["total_visual_create_ms_max"], 205)
        self.assertTrue(result["aircraft_startup"]["high_detail_selected_when_observed"])

    def test_gpu_and_cpu_labels_require_real_frame_samples(self):
        result = report(
            {"reason": "sample", "gpuTimingSamples": 4, "meanCpuMainMs": 35,
             "meanGpuFrameMs": 4},
            {"reason": "sample", "gpuTimingSamples": 10, "meanCpuMainMs": 34,
             "meanGpuFrameMs": 8},
            {"reason": "sample", "gpuTimingSamples": 6, "meanCpuMainMs": 7,
             "meanGpuFrameMs": 28})
        self.assertEqual(result["frame_windows"]["cpu_dominant_sample_windows"], 1)
        self.assertEqual(result["frame_windows"]["gpu_dominant_sample_windows"], 1)

    def test_render_bound_frame_window_is_not_reported_as_gpu_bound(self):
        sample = dict(reason="sample", gpuTimingSamples=12, meanCpuMainMs=6,
                      meanGpuFrameMs=24, interval={"frames": 450})
        for render, cpu, gpu in [(6, 0, 1), (22, 0, 0), (38, 1, 0), (0, 0, 1)]:
            with self.subTest(render=render):
                data = report(dict(sample, meanCpuRenderMs=render,
                                   cpuLimitedSamples=12 * cpu, gpuLimitedSamples=12 * gpu))
                self.assertEqual(data["frame_windows"]["gpu_dominant_sample_windows"], gpu)
                self.assertEqual(data["frame_windows"]["cpu_dominant_sample_windows"], cpu)
                self.assertEqual(data["intervals"]["recent"][0]["meanCpuRenderMs"], render)

    def test_alternating_threads_cannot_turn_cpu_votes_into_gpu_evidence(self):
        # Alternate (30, 2) and (2, 30) ms with GPU at 24 ms. Every paired
        # observation is CPU-heavy even though both thread means are 16 ms.
        row = dict(reason="sample", gpuTimingSamples=10, meanCpuMainMs=16,
                   meanCpuRenderMs=16, meanGpuFrameMs=24, cpuLimitedSamples=10,
                   gpuLimitedSamples=0)
        result = report(row)["frame_windows"]
        self.assertEqual(result["gpu_dominant_sample_windows"], 0)
        self.assertEqual(result["cpu_dominant_sample_windows"], 0)

    def test_incomplete_or_conflicting_timings_do_not_assign_a_bottleneck(self):
        sample = dict(reason="sample", gpuTimingSamples=8, meanCpuMainMs=5,
                      meanCpuRenderMs=6, meanGpuFrameMs=30, interval={"frames": 42})
        variants = [dict(meanCpuRenderMs=x) for x in (-1, float("inf"), "private", None)]
        variants += [dict(gpuTimingSamples=5.5), dict(meanCpuMainMs=0, meanCpuRenderMs=0),
                     dict(meanCpuMainMs=30, meanGpuFrameMs=0), dict(cpuLimitedSamples=0),
                     dict(cpuLimitedSamples=4, gpuLimitedSamples=4),
                     dict(cpuLimitedSamples=0, gpuLimitedSamples=0),
                     dict(cpuLimitedSamples=4, gpuLimitedSamples=8),
                     dict(cpuLimitedSamples=False, gpuLimitedSamples=8)]
        data = report(*(dict(sample, **v) for v in variants))
        self.assertEqual(data["frame_windows"]["gpu_dominant_sample_windows"], 0)
        self.assertEqual(data["frame_windows"]["cpu_dominant_sample_windows"], 0)
        self.assertNotIn("private", json.dumps(data))

    def test_flight_to_ground_views_partition_but_actions_can_overlap(self):
        # Same seven intervals as the FrameInterval fixture in MobileDiagnosticsTests.
        def group(count, peak, slow=0, hundred=0, streamed=0):
            return dict(frames=count, maxMs=peak, atLeast50Ms=slow,
                        atLeast100Ms=hundred, slowWithStreaming=streamed)

        window = dict(frames=7, loadingOrUnknown=group(1, 30), plane=group(1, 50, 1),
                      freefall=group(1, 100, 1, 1, 1), canopy=group(3, 1250, 1, 1, 1),
                      ground=group(1, 250, 1, 1), turn=group(3, 250, 3, 2, 1),
                      botWake=group(3, 1250, 1, 1, 1), loot=group(1, 250, 1, 1),
                      shot=group(0, 0))
        cases = [window, dict(window, frames=8), dict(window, loot=group(1, 10, 0, 0, 1)),
                 dict(window, shot=group(True, 20)), dict(window, plane="private"),
                 dict(window, turn=group(8, 10)), {"frames": 7}]
        data = report(*(dict(reason="sample", interval=w) for w in cases))
        first, gap, bad, boolean, missing, excess, legacy = data["intervals"]["recent"]
        self.assertEqual(sum(v["frames"] for v in first["views"].values()), 7)
        self.assertEqual(first["views"]["canopy"], window["canopy"])
        self.assertEqual(first["views"]["ground"], window["ground"])
        self.assertEqual(first["activities"]["turn"], window["turn"])
        self.assertEqual(first["activities"]["shot"], window["shot"])
        self.assertIsNone(gap["views"])
        self.assertIsNone(missing["views"])
        for row in (bad, boolean, excess, legacy):
            self.assertIsNone(row["activities"])
        self.assertIsNone(legacy["views"])
        self.assertNotIn("private", json.dumps(data))

    def test_malformed_oversized_and_nonfinite_data_do_not_crash(self):
        result = report(
            "bad-json",
            "q" * (MOD.MAX_LINE_CHARS + 1),
            {"reason": "sample", "maxFrameMs": float("inf"),
             "p95FrameMs": -1, "planeInstantiateMs": None})
        self.assertEqual(result["invalid_records"], 1)
        self.assertEqual(result["oversized_records_skipped"], 1)
        self.assertIsNone(result["frame_windows"]["max_recorded_rolling_frame_ms"])

    def test_no_personal_identifiers_or_error_stacks_leak_to_report(self):
        secret = "PRIVATE_ANDROID_SERIAL_123"
        result = report({"reason": "sample", "device": secret,
                         "lastError": secret, "gpu": secret,
                         "version": secret, "frameSamples": 9,
                         "previousExitReasonCode": 3})
        self.assertNotIn(secret, json.dumps(result))
        self.assertEqual(result["previous_process_exit_reason_codes_observed"], [3])

    def test_android_exit_reason_classes_distinguish_anr_memory_and_native_crash(self):
        result = report(
            {"reason": "previous-process-exit", "previousExitReasonCode": 3},
            {"reason": "sample", "previousExitReasonCode": 5},
            {"reason": "sample", "previousExitReasonCode": 6},
            {"reason": "sample", "previousExitReasonCode": 99})
        self.assertEqual(result["previous_process_exit_reason_codes_observed"],
                         [3, 5, 6, 99])
        self.assertEqual(result["previous_process_exit_reason_labels_observed"],
                         ["low-memory-kill", "native-crash", "anr", "other"])
        signals = " ".join(result["signals_to_investigate"]).lower()
        self.assertIn("low-memory kill", signals)
        self.assertIn("anr", signals)
        self.assertIn("native crash", signals)
        self.assertIn("before inferring a graphics-driver fault", signals)
        self.assertNotIn("confirmed gpu driver deadlock", signals)

    def test_signaled_exit_cannot_be_misidentified_as_low_memory(self):
        result = report(
            {"reason": "previous-process-exit", "previousExitReasonCode": 2},
            {"reason": "sample", "previousExitReasonCode": -1},
            {"reason": "sample", "previousExitReasonCode": float("inf")})
        self.assertEqual(result["previous_process_exit_reason_codes_observed"], [2])
        self.assertEqual(result["previous_process_exit_reason_labels_observed"],
                         ["signaled"])
        signals = " ".join(result["signals_to_investigate"]).lower()
        self.assertIn("ambiguous", signals)
        self.assertNotIn("previous low-memory kill", signals)

    def test_input_limit_is_reported_not_silently_ignored(self):
        original_limit = MOD.MAX_EVENTS
        try:
            MOD.MAX_EVENTS = 2
            result = report({"reason": "start"}, {"reason": "sample"},
                            {"reason": "frame-stall"})
        finally:
            MOD.MAX_EVENTS = original_limit
        self.assertTrue(result["input_truncated_at_record_limit"])
        self.assertEqual(result["valid_records"], 2)
        self.assertEqual(result["frame_windows"]["explicit_stall_reports"], 0)

    def test_unknown_reason_not_echoed_and_rollups_are_bounded(self):
        result = report({"reason": "my-secret-marker", "warningCount": 1,
                         "assetUnloadStartedCount": 1_000_000})
        self.assertEqual(result["event_counts"], {"other": 1})
        self.assertNotIn("my-secret-marker", json.dumps(result))
        self.assertEqual(
            result["memory_recovery"]["asset_unloads_started_cumulative_max"], 1_000_000)


class AndroidAssetUnloadCompletionPacing(unittest.TestCase):
    """Source contract for native cleanup frame pacing, not Unity FPS."""

    @classmethod
    def setUpClass(cls):
        cls.source = (Path(__file__).resolve().parents[2] /
                      "Assets/AarisWorld/Scripts/AarisMobileRuntime.cs").read_text()

    def test_completion_counters_are_immediate_but_full_report_is_deferred(self):
        source = self.source
        update = source.split("private void Update()", 1)[1].split(
            "private bool CanRecordPeriodicDiagnostics()", 1)[0]
        completion = update.split(
            "if (assetUnloadStartedRealtime >= 0f", 1)[1].split(
                "if (lowMemoryPending)", 1)[0]
        self.assertIn("assetUnloadCompletedCount++;", completion)
        self.assertIn("assetUnloadStartedRealtime = -1f;", completion)
        self.assertIn("assetUnloadCompletionReportPending = true;", completion)
        self.assertIn("assetUnloadCompletionObservedFrame = Time.frameCount;", completion)
        self.assertIn("#if UNITY_ANDROID && !UNITY_EDITOR", completion)
        self.assertIn('#else\n                Record("asset-unload-complete");', completion)
        self.assertLess(completion.index("assetUnloadCompletedCount++;"),
                        completion.index("assetUnloadCompletionReportPending = true;"))

        later = update.split(
            "// Avoid two diagnostic snapshots in the same frame.", 1)[1].split(
                "// The regular 15-second ring", 1)[0]
        self.assertIn("if (assetUnloadCompletionReportPending &&", later)
        self.assertIn("Time.frameCount != assetUnloadCompletionObservedFrame &&", later)
        self.assertIn("CanRecordPeriodicDiagnostics())", later)
        self.assertLess(later.index("assetUnloadCompletionReportPending = false;"),
                        later.index('Record("asset-unload-complete");'))
        self.assertLess(update.index('Record("low-memory");'),
                        update.index("// Avoid two diagnostic snapshots"))

    def test_cleanup_is_not_deferred_only_its_nonessential_report(self):
        source = self.source
        update = source.split("private void Update()", 1)[1].split(
            "private bool CanRecordPeriodicDiagnostics()", 1)[0]
        self.assertIn("unloading = Resources.UnloadUnusedAssets();", update)
        self.assertIn(
            "AarisMobileStreamingFrameGate.DeferOptionalWorkDuringAssetCleanup(unloading);",
            update)
        self.assertIn('Record("low-memory");', update)
        self.assertIn("private int assetUnloadCompletionObservedFrame = -1;", source)
        self.assertIn("private bool assetUnloadCompletionReportPending;", source)


if __name__ == "__main__":
    unittest.main(verbosity=2)
