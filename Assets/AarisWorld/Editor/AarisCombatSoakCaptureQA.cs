#if UNITY_EDITOR
using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    // Checks the actual fixed store/history, then enters an empty native Play
    // Mode scene to calibrate completed-frame counters against known allocations
    // on alternating frames. This fixture never runs inside the full scene's
    // production baseline/loaded windows or changes their acceptance gates.
    [InitializeOnLoad]
    public static class AarisCombatSoakCaptureQA
    {
        private const string Running = "AarisCombatSoakCaptureQA.Running";
        private const int ProbeCount = 32, ProbeBytes = 256 * 1024, ProbeEvent = 128;
        private static AarisCombatSoakFrameCapture capture;
        private static readonly long[] knownBytes = new long[ProbeCount], knownEvents = new long[ProbeCount];
        private static AarisCombatSoakAllocationScope probeAllocationScope;
        private static readonly long[] knownTicks = new long[ProbeCount];
        private static byte[] retainedProbe;
        private static int probeFrame = -1, probeEvents, firstFrame;
        private static double deadline;
        private struct AllocationProbe { }

        static AarisCombatSoakCaptureQA()
        {
            if (SessionState.GetBool(Running, false)) Attach();
        }

        [MenuItem("Aaris/CI/Verify combat frame capture contracts")]
        public static void Run()
        {
            if (!Application.isBatchMode)
                throw new InvalidOperationException("CI_BATCHMODE_ONLY");
            try
            {
                Check(!EditorApplication.isPlayingOrWillChangePlaymode,
                    "COUNTER_CALIBRATION_REQUIRES_EDIT_MODE");
                for (int i = 0; i < SceneManager.sceneCount; i++)
                    Check(!SceneManager.GetSceneAt(i).isDirty, "UNSAVED_SCENE");
                VerifyBufferContracts();
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                SessionState.SetBool(Running, true);
                Attach();
                EditorApplication.isPlaying = true;
            }
            catch (Exception ex) { Finish(1, "RESULT=FAIL " + ex.Message + "\n"); }
        }

        private static void Attach()
        {
            deadline = EditorApplication.timeSinceStartup + 60d;
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
        }

        private static void Tick()
        {
            try
            {
                Check(EditorApplication.timeSinceStartup < deadline, "COUNTER_CALIBRATION_TIMEOUT");
                if (!EditorApplication.isPlaying || EditorApplication.isPaused) return;
                if (capture == null)
                {
                    probeFrame = -1; probeEvents = 0;
                    Array.Clear(knownBytes, 0, knownBytes.Length);
                    Array.Clear(knownEvents, 0, knownEvents.Length);
                    probeAllocationScope = new AarisCombatSoakAllocationScope();
                    firstFrame = Time.frameCount + 24;
                    capture = new AarisCombatSoakFrameCapture(
                        () => probeFrame, () => probeEvents, () => 0, () => 0, () => true, 4096);
                    PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
                    SetProbe(ref loop, true);
                    PlayerLoop.SetPlayerLoop(loop);
                    return;
                }
                capture.AssertObserverHealthy();
                if (Time.frameCount < firstFrame + ProbeCount + 3) return;
                capture.Dispose();
                string directory = Path.Combine(Path.GetTempPath(), "aaris-combat-capture-qa");
                Directory.CreateDirectory(directory);
                capture.WriteCsv(Path.Combine(directory, "alignment-frames.csv"));
                VerifyCounterAlignment();
            }
            catch (Exception ex) { Finish(1, "RESULT=FAIL " + ex.Message + "\n"); }
        }

        private static void SetProbe(ref PlayerLoopSystem group, bool install)
        {
            PlayerLoopSystem[] old = group.subSystemList;
            if (old == null) return;
            if (group.type == typeof(UnityEngine.PlayerLoop.Update))
            {
                int keep = 0;
                for (int i = 0; i < old.Length; i++)
                    if (old[i].type != typeof(AllocationProbe)) keep++;
                var next = new PlayerLoopSystem[keep + (install ? 1 : 0)];
                for (int i = 0, n = 0; i < old.Length; i++)
                    if (old[i].type != typeof(AllocationProbe)) next[n++] = old[i];
                if (install) next[keep] = new PlayerLoopSystem {
                    type = typeof(AllocationProbe), updateDelegate = Probe
                };
                group.subSystemList = next;
                return;
            }
            for (int i = 0; i < old.Length; i++) SetProbe(ref old[i], install);
        }

        private static void Probe()
        {
            int frame = Time.frameCount;
            probeFrame = frame; probeEvents = 0;
            int offset = frame - firstFrame;
            if (offset < 0 || offset >= ProbeCount || (offset & 1) != 0) return;
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            probeAllocationScope.Start();
            // Retain the allocation so neither Mono nor a later optimizing
            // runtime can discard the known work. Alternate two sizes as well
            // as quiet frames; each row must retain its exact frame/event key.
            retainedProbe = new byte[ProbeBytes * ((offset & 2) == 0 ? 1 : 2)];
            retainedProbe[retainedProbe.Length - 1] = 1;
            AarisCombatSoakAllocationScope.Measurement allocation = probeAllocationScope.Stop();
            // The retained payload itself establishes the byte lower bound;
            // an unsupported CLR byte counter must never turn it into zero.
            // Omit one pulse after the 16-slot ring wraps. A stale
            // callback must not be attributed to this allocation.
            if (offset != 16)
            {
                long ticks = System.Diagnostics.Stopwatch.GetTimestamp() - start;
                knownTicks[offset] = ticks;
                // Exercise measured zero, no attempt, no player loop and a
                // callback without firing work after the ring wraps.
                long player = offset == 18 ? -1 : ticks / 2;
                long gun = offset == 0 ? 0 : offset % 4 == 0 ? ticks / 4 : -1;
                capture.RecordController(frame, allocation.bytes, allocation.events, ticks, player, gun);
                capture.RecordController(frame, 0, 0, 0);
                // An immediate tint can take zero ticks. Follow a multiple
                // tint shot with a no-tint discharge, then wrap the ring.
                if (offset == 0) capture.RecordAcceptedPlayerShot(frame, 1, 1, 0);
                if (offset == 4) capture.RecordAcceptedPlayerShot(frame, 2, 2, ticks / 8);
                if (offset == 8) capture.RecordAcceptedPlayerShot(frame, 3, 0, 0);
            }
            knownBytes[offset] = retainedProbe.Length;
            knownEvents[offset] = allocation.events;
            probeEvents = ProbeEvent;
        }

        private static void VerifyCounterAlignment()
        {
            capture.AssertObserverHealthy();
            int observed = 0, pulses = 0, quiet = 0;
            var detail = new StringBuilder(2048);
            detail.AppendLine("SCOPE=native-empty-scene-completed-frame-counter-calibration");
            detail.AppendLine("ALIGNMENT=PostLateUpdate-frame-F-to-EarlyUpdate-frame-F+1");
            detail.AppendLine("NARROW_COUNTER=positively-calibrated-native-GC.Alloc-events");
            detail.Append("NARROW_BYTE_COUNTER=").AppendLine(
                capture.ScopeByteCounterSupported ? "CALIBRATED" : "UNAVAILABLE");
            Check(!capture.Samples.Overflowed, "CALIBRATION_CAPTURE_OVERFLOW");
            for (int i = 0; i < capture.Samples.Count; i++)
            {
                AarisCombatSoakFrameCapture.Sample row = capture.Samples[i];
                int offset = row.frame - firstFrame;
                if (offset < 0 || offset >= ProbeCount) continue;
                Check(offset == observed++, "CALIBRATION_FRAME_LOST_OR_REORDERED");
                Check(row.totalGc >= 0 && row.cpuMs > 0f, "CALIBRATION_COUNTER_UNAVAILABLE");
                Check(row.observerAllocations == 0 &&
                    (!capture.ScopeByteCounterSupported || row.observerGc == 0),
                    "CALIBRATION_WARM_OBSERVER_ALLOCATED");
                float expectedMs = (offset & 1) != 0 || offset == 16 ? -1f :
                    (float)(knownTicks[offset] * 1000d / System.Diagnostics.Stopwatch.Frequency);
                Check(Math.Abs(row.controllerWallMs - expectedMs) < .0001f,
                    "CONTROLLER_WALL_TIME_MISALIGNED");
                double msPerTick = 1000d / System.Diagnostics.Stopwatch.Frequency;
                float playerMs = expectedMs < 0 || offset == 18 ? -1f :
                    (float)((knownTicks[offset] / 2) * msPerTick);
                float gunMs = expectedMs < 0 || offset % 4 != 0 ? -1f :
                    offset == 0 ? 0f : (float)((knownTicks[offset] / 4) * msPerTick);
                Check(Math.Abs(row.playerFireWallMs - playerMs) < .0001f &&
                    Math.Abs(row.tryFireWallMs - gunMs) < .0001f, "FIRE_WALL_TIME_MISALIGNED");
                int passes = offset == 0 ? 1 : offset == 4 ? 2 : 0;
                float tintMs = offset == 0 ? 0f : offset == 4 ? (float)((knownTicks[offset] / 8) * msPerTick) : -1f;
                Check(row.glooTintPasses == passes && Math.Abs(row.glooTintMs - tintMs) < .0001f,
                    "GLOO_TINT_TIME_MISALIGNED");
                int expectedEvents = ProbeEvent | (offset == 0 || offset == 4 || offset == 8 ? 2 : 0);
                long expected = knownBytes[offset];
                if ((offset & 1) == 0)
                {
                    Check(expected >= ProbeBytes && knownEvents[offset] == 1 && row.events == expectedEvents &&
                        row.totalGc >= expected && row.totalGc < expected + ProbeBytes / 2,
                        "ALLOCATION_COUNTER_OR_EVENT_NOT_ALIGNED_TO_PROBE_FRAME");
                    pulses++;
                }
                else
                {
                    // A completed counter shifted by one frame would put a
                    // >=256KiB pulse here. Excess unrelated Editor work makes
                    // calibration ambiguous and fails instead of claiming a
                    // verified mapping or subtracting a noise estimate.
                    Check(expected == 0 && knownEvents[offset] == 0 && row.events == 0 && row.totalGc < ProbeBytes / 2,
                        "QUIET_COUNTER_FRAME_CONTAINS_PROBE_OR_EXCESS_EDITOR_NOISE");
                    quiet++;
                }
                detail.Append("FRAME=").Append(row.frame).Append(" EXPECTED_PROBE_MIN_BYTES=")
                    .Append(expected).Append(" NATIVE_PROBE_ALLOCATION_EVENTS=").Append(knownEvents[offset])
                    .Append(" RAW_TOTAL_GC_BYTES=").Append(row.totalGc)
                    .Append(" EVENTS=").Append(row.events).AppendLine();
            }
            Check(observed == ProbeCount && pulses == ProbeCount / 2 && quiet == ProbeCount / 2,
                "CALIBRATION_SAMPLE_COVERAGE_INCOMPLETE");
            Finish(0, "RESULT=PASS\nBUFFER_CONTRACTS=PASS\nCOUNTER_ALIGNMENT=PASS\n" + detail);
        }

        private static void Finish(int code, string result)
        {
            EditorApplication.update -= Tick;
            SessionState.SetBool(Running, false);
            if (capture != null) { capture.Dispose(); capture = null; }
            if (probeAllocationScope != null) { probeAllocationScope.Dispose(); probeAllocationScope = null; }
            PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
            SetProbe(ref loop, false);
            PlayerLoop.SetPlayerLoop(loop);
            retainedProbe = null;
            string directory = Path.Combine(Path.GetTempPath(), "aaris-combat-capture-qa");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "result.txt"), result);
            EditorApplication.isPlaying = false;
            if (Application.isBatchMode) EditorApplication.Exit(code);
            else if (code != 0) Debug.LogError(result);
        }

        internal static void VerifyBufferContracts()
        {
            var bounded = new AarisCombatSoakFrameCapture.Buffer(2);
            var first = new AarisCombatSoakFrameCapture.Sample {
                frame = 100, phase = AarisCombatSoakFrameCapture.Phase.Baseline,
                totalGc = 816, observerGc = 0, controllerGc = 64, cpuMs = 23.5f,
                events = 128, precedingEvents = 2
            };
            Check(bounded.Append(first), "FIRST_ROW_MISSING");
            var second = first;
            second.frame = 101; second.phase = AarisCombatSoakFrameCapture.Phase.Loaded;
            second.totalGc = 48;
            Check(bounded.Append(second), "SECOND_ROW_MISSING");
            Check(!bounded.Append(first) && bounded.Overflowed && bounded.Count == 2 &&
                bounded.Capacity == 2, "OVERFLOW_MUST_BE_EXPLICIT_WITHOUT_RESIZING");
            Check(bounded[0].frame == 100 && bounded[0].totalGc == 816 &&
                bounded[0].controllerGc == 64 && bounded[0].cpuMs == 23.5f &&
                bounded[1].frame == 101 && bounded[1].totalGc == 48,
                "RAW_ROWS_OVERWRITTEN_OR_GC_SUBTRACTED");
            Check(bounded.CountIn(AarisCombatSoakFrameCapture.Phase.Baseline) == 1 &&
                bounded.CountIn(AarisCombatSoakFrameCapture.Phase.Loaded) == 1,
                "PHASE_COUNTS_CHANGED_ON_OVERFLOW");

            var history = new AarisCombatSoakFrameCapture.EventHistory();
            history.Record(200, 2 | 128);
            Check(history.Preceding(200) == 0, "CURRENT_EVENT_MISLABELED_AS_PREVIOUS");
            for (int frame = 201; frame <= 203; frame++)
                Check(history.Preceding(frame) == (2 | 128), "COMBAT_TAIL_FRAME_LOST");
            Check(history.Preceding(204) == 0, "COMBAT_TAIL_OUTLIVED_THREE_FRAMES");
            history.Record(208, 256);
            Check(history.Preceding(209) == 256 && history.Preceding(214) == 0,
                "RING_WRAP_OR_FRAME_GAP_REPLAYED_OLD_EVENT");
            history.Record(215, 1024); history.Record(216, 512);
            Check(history.Preceding(217) == (1024 | 512), "OVERLAPPING_EVENTS_LOST");

            // Use the real production buffer path after JIT warmup. All rows
            // fit the fixed capacity; this cannot hide a resize by clearing
            // or averaging an allocating sample out of the measurement.
            var prepared = new AarisCombatSoakFrameCapture.Buffer(4097);
            prepared.Append(first);
            history.Record(300, 2); history.Preceding(301);
            using (var allocation = new AarisCombatSoakAllocationScope())
            {
                using (var inner = new AarisCombatSoakAllocationScope())
                    AarisCombatSoakAllocationScope.VerifyNestedControls(allocation, inner);
                allocation.Start();
                for (int i = 0; i < 4096; i++)
                {
                    first.frame = 301 + i;
                    history.Record(first.frame, (i & 1) == 0 ? 128 : 256);
                    first.precedingEvents = history.Preceding(first.frame);
                    prepared.Append(first);
                }
                AarisCombatSoakAllocationScope.Measurement observed = allocation.Stop();
                Check(observed.events == 0 && (!allocation.ByteCounterSupported || observed.bytes == 0) &&
                    prepared.Count == 4097 && !prepared.Overflowed,
                    "WARM_CAPTURE_STORAGE_OR_HISTORY_ALLOCATED");
            }
            Check(prepared[4096].frame == 4396 && prepared[4096].totalGc == 816,
                "CAPTURE_ROWS_OR_UNADJUSTED_TOTALS_LOST");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
#endif
