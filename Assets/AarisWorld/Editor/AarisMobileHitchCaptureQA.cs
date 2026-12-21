#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    // Executes the production capture path with known frame intervals. This
    // validates evidence completeness and allocations, not device frame times.
    [InitializeOnLoad]
    public static class AarisMobileHitchCaptureQA
    {
        private const string Key = "AarisMobileHitchCaptureQA";
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly string Folder = Path.Combine(Path.GetTempPath(), "aaris-mobile-hitch-qa");
        private static AarisMobilePerfOverlay overlay;
        private static int phase;
        private static Report report;
        [Serializable] private sealed class Report
        {
            public string status = "RUNNING", reason, unity, csv;
            public string scope = "Actual native capture code exercised with controlled intervals in Editor Play Mode; not Android P99 or total-frame GC evidence.";
            public int boundaryIntervals, retainedLongCaptureIntervals, csvRows;
            public long scopedRecorderAllocatedBytes = -1, scopedRecorderAllocationEvents = -1;
            public bool allocationControlsPassed, allocationByteCounterSupported;
            public bool unsupportedGcCounterReportedUnavailable;
            public bool pendingExportPreservesCapture;
        }
        static AarisMobileHitchCaptureQA() { EditorApplication.update += Tick; }
        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new InvalidOperationException("IDLE_BATCH_EDITOR_REQUIRED");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty)
                    throw new InvalidOperationException("UNSAVED_SCENE_MUST_BE_PRESERVED");
            Directory.CreateDirectory(Folder);
            SessionState.SetBool(Key, true);
            SessionState.SetBool(Key + "Finish", false);
            SessionState.SetFloat(Key + "Deadline", (float)EditorApplication.timeSinceStartup + 120f);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorApplication.isPlaying = true;
        }
        private static object Read(string field) => typeof(AarisMobilePerfOverlay).GetField(field, Hidden).GetValue(overlay);
        private static T Bind<T>(string method) where T : Delegate =>
            (T)Delegate.CreateDelegate(typeof(T), overlay, typeof(AarisMobilePerfOverlay).GetMethod(method, Hidden));
        private static void Require(bool pass, string reason)
        {
            if (!pass) throw new InvalidOperationException(reason);
        }
        private static void Tick()
        {
            if (!SessionState.GetBool(Key, false)) return;
            if (SessionState.GetBool(Key + "Finish", false))
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Key, false);
                EditorApplication.Exit(SessionState.GetInt(Key + "Exit", 1)); return;
            }
            if (EditorApplication.timeSinceStartup > SessionState.GetFloat(Key + "Deadline", 0f))
            { Finish(false, "TIMEOUT"); return; }
            if (!EditorApplication.isPlaying || Time.frameCount < 3) return;
            try
            {
                if (phase == 0) { Verify(); phase = 1; return; }
                Task export = (Task)Read("hitchWriteTask");
                if (export == null || !export.IsCompleted) return;
                Require(!export.IsFaulted && !export.IsCanceled, "CSV_EXPORT_FAILED");
                string path = (string)Read("hitchCsvPath");
                Require(path.StartsWith("/tmp/", StringComparison.Ordinal), "EDITOR_EVIDENCE_OUTSIDE_TMP");
                string[] lines = File.ReadAllLines(path);
                report.csv = path; report.csvRows = lines.Length - 1;
                Require(report.csvRows == report.retainedLongCaptureIntervals, "CSV_DROPPED_HITCH_SAMPLES");
                Require(lines[0].Contains("cpu_main_latest_ms") && lines[0].Contains("activity_mask"), "MISSING_TIMING_OR_EVENT_ATTRIBUTION");
                Require(lines[0].EndsWith(",peak_work,peak_work_ms,player_x,player_y,player_z,camera_yaw,drop_phase,terrain_side_hit", StringComparison.Ordinal) &&
                    lines[1].EndsWith(",,,,,,,,", StringComparison.Ordinal) &&
                    lines[2].EndsWith(",LeafPool,8.125,-513.500,15.375,-136.750,359,Gliding,0", StringComparison.Ordinal) &&
                    lines[3].EndsWith(",-513.500,15.375,-136.750,359,Landed,1", StringComparison.Ordinal),
                    "INVALID_WORK_TIMING_OR_CAMERA_EXPORT");
                for (int i = 1; i < lines.Length; i++)
                    Require(lines[i].Split(',').Length == 18, "INVALID_CAPTURE_COLUMN_COUNT");
                string[] context = File.ReadAllLines(Path.ChangeExtension(path, "context.csv"));
                Require(context.Length == 32 && context[0].EndsWith(",grass_roots,grass_batches,grass_range_m",
                    StringComparison.Ordinal), "MISSING_WORST_INTERVAL_HISTORY");
                for (int i = 1; i < context.Length; ++i)
                {
                    string[] fields = context[i].Split(',');
                    Require(fields.Length == 14 && int.Parse(fields[0]) == i && fields[2] == "21.000",
                        "CORRUPT_WORST_INTERVAL_HISTORY");
                }
                Finish(true, "COMPLETE_20MS_INTERVAL_CAPTURE");
            }
            catch (Exception ex) { Finish(false, ex.GetBaseException().ToString()); }
        }
        private static void Verify()
        {
            report = new Report { unity = Application.unityVersion };
            overlay = UnityEngine.Object.FindFirstObjectByType<AarisMobilePerfOverlay>();
            if (overlay == null) overlay = new GameObject("Temporary capture QA").AddComponent<AarisMobilePerfOverlay>();
            overlay.enabled = false;
            var start = Bind<Action<int>>("StartCapture");
            var record = Bind<Action<float>>("RecordCaptureFrame");
            var finish = Bind<Action>("FinishCapture");
            start(120);
            record(19f); record(20f); record(20.001f); record(30f); record(100f);
            report.boundaryIntervals = (int)Read("hitchCount");
            Require(report.boundaryIntervals == 3, "TWENTY_MS_BOUNDARY_WRONG");
            var budget = typeof(AarisMobilePerfOverlay).GetField("previousBudgetMs", Hidden);
            budget.SetValue(overlay, 1000f / 60f);
            record(1000f / 30f);
            budget.SetValue(overlay, 1000f / 30f);
            record(1000f / 30f);
            var first = ((Array)Read("minutes")).GetValue(0);
            Require((int)first.GetType().GetField("overBudget", Hidden).GetValue(first) == 1,
                "THIRTY_THREE_MS_MISCLASSIFIED_ACROSS_CADENCE_CHANGE");
            var cadence = Bind<Action<float, float>>("SetCaptureCadence");
            cadence(1f / 30f, 1f / 120f);
            record(37f); record(1000f / 24f);
            cadence(1f / 60f, 1f / 120f);
            record(17f); record(25f); record(100f);
            first = ((Array)Read("minutes")).GetValue(0);
            Require((int)first.GetType().GetField("shortLate", Hidden).GetValue(first) == 2,
                "SHORT_LATE_FRAMES_LOST_OR_DOUBLE_COUNTED");
            record(249f); record(250f); record(500f); record(1000f); record(33f); record(800f);
            first = ((Array)Read("minutes")).GetValue(0);
            Require((int)Read("longestStallRun") == 3 &&
                (int)first.GetType().GetField("halfSecond", Hidden).GetValue(first) == 3 &&
                (int)first.GetType().GetField("oneSecond", Hidden).GetValue(first) == 1,
                "EXTREME_STALL_BOUNDARIES_WRONG");
            var pause = Bind<Action<bool>>("OnApplicationPause");
            pause(true); pause(false);
            Require((int)Read("stallRun") == 0, "PAUSE_JOINED_UNRELATED_STALL_RUNS");
            // Force a wrap. Include sub-20ms frames in the lead-in and
            // make sure subsequent draws cannot replace the worst evidence.
            start(120);
            for (int i = 0; i < 47; i++) record(16f);
            record(90f);
            for (int i = 0; i < 40; i++) record(17f);
            Array context = (Array)Read("worst");
            Type contextType = context.GetType().GetElementType();
            var number = contextType.GetField("sample");
            var interval = contextType.GetField("intervalMs");
            Require((int)Read("worstCount") == 31, "INCORRECT_PRE_HITCH_LENGTH");
            for (int i = 0; i < 31; i++)
                Require((int)number.GetValue(context.GetValue(i)) == 18 + i &&
                    (float)interval.GetValue(context.GetValue(i)) == (i == 30 ? 90f : 16f),
                    "LOST_PRE_HITCH_FRAMES");
            pause(true); pause(false);
            record(16f); record(95f);
            Require((int)Read("worstCount") == 2 && (int)number.GetValue(context.GetValue(0)) == 89,
                "PAUSE_JOINED_UNRELATED_CONTEXT");
            // Warm delegates/counter access before the allocation measurement.
            for (int i = 0; i < 32; i++) record(21f);
            start(120);
            Require((float)Read("previousBudgetMs") == 0f && (float)Read("previousLateMs") == 0f,
                "PREVIOUS_CAPTURE_TARGET_LEAKED");
            cadence(1f / 60f, 1f / 120f);
            using (var allocation = new AarisCombatSoakAllocationScope())
            {
                // Construction proves a retained positive allocation and a
                // zero-event noop control before any zero can pass this QA.
                report.allocationControlsPassed = true;
                report.allocationByteCounterSupported = allocation.ByteCounterSupported;
                allocation.Start();
                for (int i = 0; i < 3000; i++) record(21f);
                AarisCombatSoakAllocationScope.Measurement measured = allocation.Stop();
                report.scopedRecorderAllocationEvents = measured.events;
                report.scopedRecorderAllocatedBytes = allocation.ByteCounterSupported ? measured.bytes : -1;
                Require(measured.events == 0 && (!allocation.ByteCounterSupported || measured.bytes == 0),
                    "CAPTURE_LOOP_ALLOCATED_MANAGED_MEMORY");
            }
            report.retainedLongCaptureIntervals = (int)Read("hitchCount");
            Array samples = (Array)Read("hitches");
            Require(report.retainedLongCaptureIntervals == 3000 && samples.Length >= 3000, "OLD_48_SAMPLE_RING_DROPPED_EVIDENCE");
            FieldInfo sampleField = samples.GetType().GetElementType().GetField("sample", BindingFlags.Instance | BindingFlags.NonPublic);
            Require((int)sampleField.GetValue(samples.GetValue(0)) == 1 &&
                (int)sampleField.GetValue(samples.GetValue(2999)) == 3000, "SAMPLES_WERE_OVERWRITTEN");
            // Exercise missing and measured work using the real asynchronous writer.
            object firstRow = samples.GetValue(0), secondRow = samples.GetValue(1);
            FieldInfo work = firstRow.GetType().GetField("peakWork", Hidden);
            FieldInfo duration = firstRow.GetType().GetField("peakWorkMs", Hidden);
            duration.SetValue(firstRow, 0f);
            duration.SetValue(secondRow, 8.125f);
            work.SetValue(secondRow, Enum.Parse(work.FieldType, "LeafPool"));
            FieldInfo viewField = firstRow.GetType().GetField("view", Hidden);
            object view = viewField.GetValue(secondRow);
            var viewType = view.GetType();
            viewType.GetField("position", Hidden).SetValue(view, new Vector3(-513.5f, 15.375f, -136.75f));
            viewType.GetField("heading", Hidden).SetValue(view, (short)359);
            viewType.GetField("phase", Hidden).SetValue(view, (byte)((int)AarisOfflineDrop.DropPhase.Gliding + 1));
            viewField.SetValue(secondRow, view);
            object thirdRow = samples.GetValue(2);
            viewType.GetField("phase", Hidden).SetValue(view, (byte)((int)AarisOfflineDrop.DropPhase.Landed + 1));
            viewType.GetField("terrainSide", Hidden).SetValue(view, true);
            viewField.SetValue(thirdRow, view);
            samples.SetValue(firstRow, 0);
            samples.SetValue(secondRow, 1);
            samples.SetValue(thirdRow, 2);
            MethodInfo gcReader = typeof(AarisMobilePerfOverlay).GetMethod("ReadGcAllocatedBytes", BindingFlags.Static | BindingFlags.NonPublic);
            long unavailable = (long)gcReader.Invoke(null, new object[] { default(Unity.Profiling.ProfilerRecorder) });
            report.unsupportedGcCounterReportedUnavailable = unavailable == -1;
            Require(report.unsupportedGcCounterReportedUnavailable, "UNSUPPORTED_COUNTER_MISREPORTED_AS_ZERO");
            // A slow export must retain ownership of its array even if the
            // capture button is pressed again. This models pending I/O without
            // introducing sleeps or relying on filesystem timing.
            var pending = new TaskCompletionSource<bool>();
            FieldInfo taskField = typeof(AarisMobilePerfOverlay).GetField("hitchWriteTask", Hidden);
            string previousReport = (string)Read("captureReport");
            taskField.SetValue(overlay, pending.Task);
            start(2);
            report.pendingExportPreservesCapture = ReferenceEquals(samples, Read("hitches")) &&
                (int)Read("hitchCount") == 3000 && (string)Read("captureReport") == previousReport;
            Require(report.pendingExportPreservesCapture, "PENDING_EXPORT_BUFFER_REUSED");
            pending.SetResult(true);
            taskField.SetValue(overlay, null);
            finish();
            string summary = (string)Read("captureReport");
            Require(summary.Contains("Minute 1 | frames 2858 |") &&
                summary.Contains("Minute 2 | frames 142 |") && !summary.Contains("Minute 3 |") &&
                summary.Contains(">=50 ms 0 | >=100 ms 0"), "MINUTE_SPLIT_OR_RESET_WRONG");
            Require(summary.Contains("Longest run >=250 ms 0 frames") &&
                summary.Contains(">=500 ms 0 | >=1000 ms 0") &&
                summary.Contains("draws >=100 ms n/a (0 samples)"), "STALE_STALL_OR_DRAW_EVIDENCE");
            Require(summary.Contains("worst 21.0 ms | paced target 60.0-60.0 FPS | >=1.42x interval 0"),
                "MISSING_MINUTE_PACING_SUMMARY");
        }
        private static void Finish(bool passed, string reason)
        {
            if (SessionState.GetBool(Key + "Finish", false)) return;
            if (report == null) report = new Report { unity = Application.unityVersion };
            report.status = passed ? "PASS" : "FAIL"; report.reason = reason;
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, "result.json"), JsonUtility.ToJson(report, true));
            SessionState.SetInt(Key + "Exit", passed ? 0 : 1);
            SessionState.SetBool(Key + "Finish", true);
            EditorApplication.isPlaying = false;
        }
    }
}
#endif

#if UNITY_EDITOR
namespace Aaris.MapReview.Editor
{
    using Unity.Profiling;
    // Native positive/negative controls for the production CPU recorder
    // helpers. All evidence is written under /tmp.
    [InitializeOnLoad]
    public static class AarisCpuOnlyTimingQA
    {
        private const string Key = "AarisCpuOnlyTimingQA";
        private const BindingFlags HiddenStatic = BindingFlags.Static | BindingFlags.NonPublic;
        private static readonly string Folder = Path.Combine(Path.GetTempPath(), "aaris-cpu-only-timing-qa");
        private delegate double Consume(ref ProfilerRecorder recorder);
        private delegate void Pause(ref ProfilerRecorder recorder, bool paused);
        private delegate void Dispose(ref ProfilerRecorder recorder);
        private static Func<ProfilerRecorder> create;
        private static Consume consume;
        private static Pause pause;
        private static Dispose dispose;
        private static ProfilerRecorder cpu, bytes;
        private static int phase, waitFrame;
        private static Type budgetGate;
        private static MethodInfo budgetBegin, budgetObserve, budgetFits, budgetProtect, budgetRecord, budgetReset, budgetRequest;
        private static object visualWork, generalWork, otherWork, busyWork, shotActivity;
        private static int budgetPhase, budgetStartedFrame, lastBudgetFrame = -1;
        private static int dueProgressBefore, speculativeProgressBefore;
        private static int dueWaitFrames, speculativeWaitFrames;
        private static object[] concurrentWork;
        private static readonly bool[] concurrentDue = { true, true, true, false, false };
        private static int contentionStartedFrame, lastContentionAdmissionFrame = -1;
        private static int expiryFrames, spacingFrames;
        private static int contentionDueBefore, contentionSpeculativeBefore;
        private static Report report;
        [Serializable] private sealed class Report
        {
            public string status = "RUNNING", reason, unity;
            public string scope = "Native Unity ProfilerRecorder controls and actual runtime helper execution; not Android frame-pacing or GPU evidence.";
            public double positiveCpuMs, resumedCpuMs;
            public long scopedReadAllocatedBytes = -1, scopedReadAllocationEvents = -1;
            public bool allocationControlsPassed, allocationByteCounterSupported;
            public bool invalidUnavailable, emptyUnavailable, wrongUnitUnavailable;
            public bool consumedSampleUnavailable, stoppedUnavailable, pauseClearsSamples;
            public bool resumeStartsEmpty, disposedUnavailable;
            public bool cachedPressureReset;
            public string measuredBudgetScope = "Actual shared measured-budget helper with sustained120ms observations and real rendered frame advancement. Existing Android native/import/thermal fences remain source/Android-compile contracts; no device pacing claim.";
            public bool normalBudgetAdmission, pressureInitiallyDeferred, sameFrameRetriesDeferred;
            public bool maturedInteractionPreserved, maturedBusyFramePreserved, sameFrameProgressExcluded;
            public bool sustainedDueProgress, sustainedSpeculativeProgress, pendingPressureReset;
            public int dueProgressAfterFrames, speculativeProgressAfterFrames;
            public int measuredBudgetDeferrals, dueProgressAdmissions, speculativeProgressAdmissions;
            public string contentionScope = "Five simultaneous work kinds retry in stable order across120 actual frames; a deterministic every-third-frame eligibility window exercises sparse opportunities without fabricating Android fence execution.";
            public string[] concurrentKinds = { "VisualIn/due", "RivalRig/due", "RivalProxy/due", "General/speculative", "Index/speculative" };
            public int[] concurrentAdmissions = new int[5];
            public bool concurrentFairProgress, sparseLivenessDoesNotAdmit, abandonedOldestInitiallyBlocks, abandonedOldestExpires;
            public int abandonedWaitAfterFrames;
        }

        static AarisCpuOnlyTimingQA() { EditorApplication.update += Tick; }
        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new InvalidOperationException("IDLE_BATCH_EDITOR_REQUIRED");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty)
                    throw new InvalidOperationException("UNSAVED_SCENE_MUST_BE_PRESERVED");
            Directory.CreateDirectory(Folder);
            SessionState.SetBool(Key, true);
            SessionState.SetBool(Key + "Finish", false);
            SessionState.SetFloat(Key + "Deadline", (float)EditorApplication.timeSinceStartup + 120f);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorApplication.isPlaying = true;
        }

        private static T Bind<T>(string name) where T : Delegate =>
            (T)Delegate.CreateDelegate(typeof(T), typeof(AarisMobileRuntime).GetMethod(name, HiddenStatic));
        private static void Need(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void Tick()
        {
            if (!SessionState.GetBool(Key, false)) return;
            if (SessionState.GetBool(Key + "Finish", false))
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Key, false);
                EditorApplication.Exit(SessionState.GetInt(Key + "Exit", 1));
                return;
            }
            if (EditorApplication.timeSinceStartup > SessionState.GetFloat(Key + "Deadline", 0f))
            { Finish(false, "TIMEOUT_NO_NATIVE_POSITIVE_SAMPLE"); return; }
            if (!EditorApplication.isPlaying || Time.frameCount < 3) return;
            try
            {
                if (phase == 0)
                {
                    report = new Report { unity = Application.unityVersion };
                    create = Bind<Func<ProfilerRecorder>>("StartCpuOnlyFrameRecorder");
                    consume = Bind<Consume>("ConsumeCpuOnlyFrameTiming");
                    pause = Bind<Pause>("SetCpuOnlyFrameTimingPaused");
                    dispose = Bind<Dispose>("DisposeCpuOnlyFrameRecorder");
                    ProfilerRecorder invalid = default;
                    report.invalidUnavailable = consume(ref invalid) == -1d;
                    Need(report.invalidUnavailable, "INVALID_REPORTED_AS_ZERO_OR_SAMPLE");
                    cpu = create();
                    Need(cpu.Valid && cpu.IsRunning, "NATIVE_CPU_COUNTER_UNAVAILABLE");
                    report.emptyUnavailable = consume(ref cpu) == -1d;
                    Need(report.emptyUnavailable, "NEW_EMPTY_COUNTER_NOT_UNAVAILABLE");
                    bytes = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "Total Reserved Memory", 1);
                    Need(bytes.Valid, "NATIVE_BYTES_NEGATIVE_CONTROL_UNAVAILABLE");
                    Type gate = typeof(AarisMobileRuntime).Assembly.GetType("Aaris.MapReview.AarisMobileStreamingFrameGate");
                    MethodInfo observe = gate.GetMethod("ObserveFrameTiming", HiddenStatic);
                    MethodInfo reset = gate.GetMethod("ResetObservedFrameTiming", HiddenStatic);
                    FieldInfo recentCpu = gate.GetField("recentCpuMs", HiddenStatic);
                    FieldInfo recentGpu = gate.GetField("recentGpuMs", HiddenStatic);
                    observe.Invoke(null, new object[] { 26d, 18d, 123UL });
                    Need((float)recentCpu.GetValue(null) > 0f && (float)recentGpu.GetValue(null) > 0f,
                        "PRESSURE_RESET_POSITIVE_CONTROL_FAILED");
                    reset.Invoke(null, null);
                    report.cachedPressureReset = (float)recentCpu.GetValue(null) == 0f &&
                        (float)recentGpu.GetValue(null) == 0f &&
                        (ulong)gate.GetField("lastFrameStartTimestamp", HiddenStatic).GetValue(null) == 0UL;
                    Need(report.cachedPressureReset, "PAUSE_RESET_RETAINS_CACHED_CPU_OR_GPU_PRESSURE");
                    waitFrame = Time.frameCount + 15;
                    phase = 1;
                    return;
                }
                if (Time.frameCount < waitFrame) return;
                if (phase == 1)
                {
                    report.positiveCpuMs = consume(ref cpu);
                    if (report.positiveCpuMs <= 0d) { waitFrame = Time.frameCount + 15; return; }
                    Need(bytes.Count > 0, "BYTES_CONTROL_HAS_NO_NATIVE_SAMPLE");
                    report.wrongUnitUnavailable = consume(ref bytes) == -1d;
                    Need(report.wrongUnitUnavailable, "BYTES_MISLABELLED_AS_CPU_MILLISECONDS");
                    report.consumedSampleUnavailable = consume(ref cpu) == -1d;
                    Need(report.consumedSampleUnavailable && cpu.IsRunning,
                        "RESET_DID_NOT_CLEAR_OR_RESTART_COLLECTION");
                    waitFrame = Time.frameCount + 15;
                    phase = 2;
                    return;
                }
                if (phase == 2)
                {
                    Need(cpu.Count > 0 && cpu.LastValue > 0, "NO_FRESH_SAMPLE_AFTER_RESET_START");
                    cpu.Stop();
                    report.stoppedUnavailable = consume(ref cpu) == -1d;
                    Need(report.stoppedUnavailable, "STOPPED_RECORDER_REUSED_STALE_SAMPLE");
                    cpu.Start();
                    waitFrame = Time.frameCount + 15;
                    phase = 3;
                    return;
                }
                if (phase == 3)
                {
                    double ms;
                    using (var allocation = new AarisCombatSoakAllocationScope())
                    {
                        // Native GC.Alloc event counts must observe a retained
                        // positive allocation and a zero-event noop first.
                        report.allocationControlsPassed = true;
                        report.allocationByteCounterSupported = allocation.ByteCounterSupported;
                        allocation.Start();
                        ms = consume(ref cpu);
                        AarisCombatSoakAllocationScope.Measurement measured = allocation.Stop();
                        report.scopedReadAllocationEvents = measured.events;
                        report.scopedReadAllocatedBytes = allocation.ByteCounterSupported ? measured.bytes : -1;
                        Need(measured.events == 0 && (!allocation.ByteCounterSupported || measured.bytes == 0),
                            "CPU_RECORDER_READ_ALLOCATED_MANAGED_MEMORY");
                    }
                    Need(ms > 0d, "POSITIVE_READ_PATH_NOT_EXERCISED");
                    pause(ref cpu, true);
                    report.pauseClearsSamples = !cpu.IsRunning && cpu.Count == 0 && consume(ref cpu) == -1d;
                    Need(report.pauseClearsSamples, "PAUSE_RETAINS_STALE_SAMPLE");
                    pause(ref cpu, false);
                    report.resumeStartsEmpty = cpu.IsRunning && cpu.Count == 0 && consume(ref cpu) == -1d;
                    Need(report.resumeStartsEmpty, "RESUME_NOT_EMPTY_OR_NOT_RUNNING");
                    waitFrame = Time.frameCount + 15;
                    phase = 4;
                    return;
                }
                if (phase == 4)
                {
                    report.resumedCpuMs = consume(ref cpu);
                    if (report.resumedCpuMs <= 0d) { waitFrame = Time.frameCount + 15; return; }
                    dispose(ref cpu);
                    dispose(ref cpu); // OnDisable + OnDestroy must be idempotent.
                    report.disposedUnavailable = !cpu.Valid && consume(ref cpu) == -1d;
                    Need(report.disposedUnavailable, "DISPOSE_LEFT_VALID_OR_READABLE_COUNTER");
                    phase = 5; waitFrame = Time.frameCount + 1;
                    return;
                }
                VerifyMeasuredBudgetProgress();
            }
            catch (Exception ex) { Finish(false, ex.GetBaseException().ToString()); }
        }

        // Reflection needs the optional probeOnly argument too. Exercise a
        // real admission so the spacing and fairness counters advance.
        private static bool FitsBudget(object work, bool due) =>
            (bool)budgetFits.Invoke(null, new object[] { work, due, false });

        private static int BudgetCounter(string name) =>
            (int)budgetGate.GetProperty(name, HiddenStatic).GetValue(null);

        private static void VerifyMeasuredBudgetProgress()
        {
            if (lastBudgetFrame == Time.frameCount) return;
            lastBudgetFrame = Time.frameCount;
            if (budgetGate == null)
            {
                budgetGate = typeof(AarisMobileRuntime).Assembly.GetType("Aaris.MapReview.AarisMobileStreamingFrameGate", true);
                budgetBegin = budgetGate.GetMethod("BeginBudgetFrame", HiddenStatic);
                budgetObserve = budgetGate.GetMethod("ObserveFrameTiming", HiddenStatic);
                budgetFits = budgetGate.GetMethod("FitsMeasuredBudget", HiddenStatic);
                budgetProtect = budgetGate.GetMethod("ProtectInteraction", HiddenStatic);
                budgetRecord = budgetGate.GetMethod("RecordMeasuredWork", HiddenStatic);
                budgetReset = budgetGate.GetMethod("ResetObservedFrameTiming", HiddenStatic);
                budgetRequest = budgetGate.GetMethod("NoteMeasuredBudgetRequest", HiddenStatic);
                Type work = budgetGate.GetNestedType("Work", BindingFlags.NonPublic);
                Type activity = budgetGate.GetNestedType("FrameActivity", BindingFlags.NonPublic);
                visualWork = Enum.Parse(work, "VisualIn"); generalWork = Enum.Parse(work, "General");
                otherWork = Enum.Parse(work, "RivalRig"); busyWork = Enum.Parse(work, "ShaderDraw");
                shotActivity = Enum.Parse(activity, "Shot");
                dueWaitFrames = (int)budgetGate.GetField("DueMeasuredProgressFrames", HiddenStatic).GetRawConstantValue();
                speculativeWaitFrames = (int)budgetGate.GetField("SpeculativeMeasuredProgressFrames", HiddenStatic).GetRawConstantValue();
                expiryFrames = (int)budgetGate.GetField("MeasuredWaiterExpiryFrames", HiddenStatic).GetRawConstantValue();
                spacingFrames = (int)budgetGate.GetField("MeasuredProgressSpacingFrames", HiddenStatic).GetRawConstantValue();
                concurrentWork = new object[] { visualWork, otherWork, Enum.Parse(work, "RivalProxy"), generalWork, Enum.Parse(work, "Index") };
                Need(expiryFrames > dueWaitFrames && expiryFrames < speculativeWaitFrames && spacingFrames > 0,
                    "WAITER_EXPIRY_AND_PROGRESS_SPACING_MUST_BE_BOUNDED");
                Need(dueWaitFrames > 0 && dueWaitFrames < speculativeWaitFrames && speculativeWaitFrames <= 60,
                    "PRESSURE_PROGRESS_MUST_BE_BOUNDED_AND_SPECULATIVE_SLOWER");
                dueProgressBefore = BudgetCounter("MeasuredBudgetDueProgressAdmissions");
                speculativeProgressBefore = BudgetCounter("MeasuredBudgetSpeculativeProgressAdmissions");
                budgetReset.Invoke(null, null);
            }
            budgetBegin.Invoke(null, null);
            budgetObserve.Invoke(null, new object[] { 120d, -1d, 0UL });
            if (budgetPhase >= 7) { VerifyConcurrentBudgetProgress(); return; }
            if (budgetPhase == 0)
            {
                budgetReset.Invoke(null, null);
                budgetObserve.Invoke(null, new object[] { 5d, -1d, 0UL });
                report.normalBudgetAdmission = FitsBudget(visualWork, true);
                Need(report.normalBudgetAdmission, "NORMAL_HEADROOM_POSITIVE_CONTROL_FAILED");
                budgetReset.Invoke(null, null);
                budgetObserve.Invoke(null, new object[] { 120d, -1d, 0UL });
                report.pressureInitiallyDeferred = !FitsBudget(visualWork, true);
                Need(report.pressureInitiallyDeferred, "PRESSURE_BYPASSED_INITIAL_WAIT");
                report.sameFrameRetriesDeferred = true;
                for (int i = 0; i < 64; i++) report.sameFrameRetriesDeferred &= !FitsBudget(visualWork, true);
                Need(report.sameFrameRetriesDeferred, "SAME_FRAME_RETRIES_SHORTENED_PRESSURE_WAIT");
                budgetStartedFrame = Time.frameCount; budgetPhase = 1;
                return;
            }
            if (budgetPhase == 1)
            {
                if (Time.frameCount - budgetStartedFrame < dueWaitFrames)
                {
                    Need(!FitsBudget(visualWork, true), "DUE_PROGRESS_BEFORE_BOUNDED_WAIT");
                    return;
                }
                budgetProtect.Invoke(null, new object[] { shotActivity, 0 });
                report.maturedInteractionPreserved = !FitsBudget(visualWork, true);
                Need(report.maturedInteractionPreserved, "MATURE_PROGRESS_STOLE_INTERACTION_FRAME");
                budgetPhase = 2; return;
            }
            if (budgetPhase == 2)
            {
                long timestamp = System.Diagnostics.Stopwatch.GetTimestamp();
                budgetRecord.Invoke(null, new object[] { busyWork, timestamp });
                report.maturedBusyFramePreserved = !FitsBudget(visualWork, true);
                Need(report.maturedBusyFramePreserved, "MATURE_PROGRESS_STACKED_WITH_EXISTING_WORK");
                Need(BudgetCounter("MeasuredBudgetDueProgressAdmissions") == dueProgressBefore,
                    "HARD_EXCLUSION_CONSUMED_PRESSURE_ADMISSION");
                budgetPhase = 3; return;
            }
            if (budgetPhase == 3)
            {
                report.sustainedDueProgress = FitsBudget(visualWork, true);
                report.dueProgressAfterFrames = Time.frameCount - budgetStartedFrame;
                Need(report.sustainedDueProgress && report.dueProgressAfterFrames <= dueWaitFrames + 6,
                    "SUSTAINED_CPU_PRESSURE_STRANDED_DUE_STARTUP_WORK");
                report.sameFrameProgressExcluded = !FitsBudget(otherWork, true) && !FitsBudget(generalWork, false);
                Need(report.sameFrameProgressExcluded, "MULTIPLE_PRESSURE_ADMISSIONS_IN_ONE_FRAME");
                budgetPhase = 4; return;
            }
            if (budgetPhase == 4)
            {
                Need(!FitsBudget(generalWork, false), "SPECULATIVE_WORK_SKIPPED_ITS_LONGER_WAIT");
                budgetStartedFrame = Time.frameCount; budgetPhase = 5; return;
            }
            if (budgetPhase == 5)
            {
                int waited = Time.frameCount - budgetStartedFrame;
                if (waited < speculativeWaitFrames)
                {
                    Need(!FitsBudget(generalWork, false), "SPECULATIVE_PROGRESS_BEFORE_BOUNDED_WAIT");
                    return;
                }
                report.sustainedSpeculativeProgress = FitsBudget(generalWork, false);
                report.speculativeProgressAfterFrames = waited;
                Need(report.sustainedSpeculativeProgress && waited <= speculativeWaitFrames + 4,
                    "SUSTAINED_CPU_PRESSURE_STRANDED_PREFAB_PREWARM");
                budgetPhase = 6; return;
            }
            Need(!FitsBudget(otherWork, true), "FRESH_WORK_MUST_ESTABLISH_ITS_OWN_WAIT");
            var waits = (int[])budgetGate.GetField("measuredBudgetWaitFramePlusOne", HiddenStatic).GetValue(null);
            bool hadPending = false;
            for (int i = 0; i < waits.Length; i++) hadPending |= waits[i] != 0;
            Need(hadPending, "PENDING_WAIT_RESET_POSITIVE_CONTROL_FAILED");
            budgetReset.Invoke(null, null);
            report.pendingPressureReset = true;
            for (int i = 0; i < waits.Length; i++) report.pendingPressureReset &= waits[i] == 0;
            Need(report.pendingPressureReset, "PAUSE_RESET_KEPT_STALE_PROGRESS_ELIGIBILITY");
            report.measuredBudgetDeferrals = BudgetCounter("MeasuredBudgetDeferredFrames");
            report.dueProgressAdmissions = BudgetCounter("MeasuredBudgetDueProgressAdmissions") - dueProgressBefore;
            report.speculativeProgressAdmissions = BudgetCounter("MeasuredBudgetSpeculativeProgressAdmissions") - speculativeProgressBefore;
            Need(report.dueProgressAdmissions == 1 && report.speculativeProgressAdmissions == 1,
                "PRESSURE_REASON_COUNTERS_DO_NOT_MATCH_ACTUAL_ADMISSIONS");
            budgetPhase = 7;
        }

        private static void VerifyConcurrentBudgetProgress()
        {
            if (budgetPhase == 7)
            {
                budgetReset.Invoke(null, null);
                budgetObserve.Invoke(null, new object[] { 120d, -1d, 0UL });
                contentionStartedFrame = Time.frameCount;
                contentionDueBefore = BudgetCounter("MeasuredBudgetDueProgressAdmissions");
                contentionSpeculativeBefore = BudgetCounter("MeasuredBudgetSpeculativeProgressAdmissions");
                for (int i = 0; i < concurrentWork.Length; i++)
                    Need(!FitsBudget(concurrentWork[i], concurrentDue[i]), "CONCURRENT_WAIT_SKIPPED_INITIAL_DEFERRAL");
                report.sparseLivenessDoesNotAdmit = true;
                budgetPhase = 8; return;
            }
            if (budgetPhase == 8)
            {
                int before = BudgetCounter("MeasuredBudgetDueProgressAdmissions") +
                    BudgetCounter("MeasuredBudgetSpeculativeProgressAdmissions");
                // Mirror only request liveness on hard-fenced frames. This
                // cannot start waits or grant work, and must preserve active
                // kinds even when their caller runs after a winning claimant.
                for (int i = 0; i < concurrentWork.Length; i++)
                    budgetRequest.Invoke(null, new object[] { concurrentWork[i], concurrentDue[i] });
                int elapsed = Time.frameCount - contentionStartedFrame;
                if (elapsed % 3 == 0)
                {
                    int admitted = 0;
                    for (int i = 0; i < concurrentWork.Length; i++)
                    {
                        if (!FitsBudget(concurrentWork[i], concurrentDue[i])) continue;
                        admitted++; report.concurrentAdmissions[i]++;
                    }
                    Need(admitted <= 1, "CONTENTION_ADMITTED_MULTIPLE_KINDS_IN_ONE_FRAME");
                    if (admitted != 0)
                    {
                        Need(lastContentionAdmissionFrame < 0 ||
                            Time.frameCount - lastContentionAdmissionFrame >= spacingFrames,
                            "CONTENTION_IGNORED_SHARED_PROGRESS_SPACING");
                        lastContentionAdmissionFrame = Time.frameCount;
                    }
                }
                else
                {
                    int after = BudgetCounter("MeasuredBudgetDueProgressAdmissions") +
                        BudgetCounter("MeasuredBudgetSpeculativeProgressAdmissions");
                    report.sparseLivenessDoesNotAdmit &= after == before;
                    Need(report.sparseLivenessDoesNotAdmit, "LIVENESS_BYPASSED_A_HARD_FENCE");
                }
                if (elapsed < 120) return;
                report.concurrentFairProgress = true;
                int totalDue = 0, totalSpeculative = 0;
                for (int i = 0; i < report.concurrentAdmissions.Length; i++)
                {
                    report.concurrentFairProgress &= report.concurrentAdmissions[i] >= 2;
                    if (concurrentDue[i]) totalDue += report.concurrentAdmissions[i];
                    else totalSpeculative += report.concurrentAdmissions[i];
                }
                Need(report.concurrentFairProgress, "STABLE_ORDER_STARVED_A_PENDING_WORK_KIND");
                Need(BudgetCounter("MeasuredBudgetDueProgressAdmissions") - contentionDueBefore == totalDue &&
                    BudgetCounter("MeasuredBudgetSpeculativeProgressAdmissions") - contentionSpeculativeBefore == totalSpeculative,
                    "CONCURRENT_ADMISSION_REASON_COUNTS_MISMATCH");
                budgetPhase = 9; return;
            }
            if (budgetPhase == 9)
            {
                budgetReset.Invoke(null, null);
                budgetObserve.Invoke(null, new object[] { 120d, -1d, 0UL });
                // Register one older pending kind, then deliberately cease
                // every retry. A dead owner cannot reserve all future work.
                Need(!FitsBudget(concurrentWork[2], true), "ABANDONED_CONTROL_SKIPPED_INITIAL_WAIT");
                contentionStartedFrame = Time.frameCount;
                budgetPhase = 10; return;
            }
            int age = Time.frameCount - contentionStartedFrame;
            if (budgetPhase == 10)
            {
                // The second caller starts one frame later. Its first
                // eligible frame belongs to the older request, but an
                // unclaimed offer cannot reserve the next free frame too.
                bool accepted = FitsBudget(otherWork, true);
                if (age <= dueWaitFrames + 1)
                {
                    Need(!accepted, "OLDEST_LIVE_WAITER_ARBITRATION_WAS_BYPASSED");
                    if (age == dueWaitFrames + 1) report.abandonedOldestInitiallyBlocks = true;
                    return;
                }
                Need(report.abandonedOldestInitiallyBlocks && accepted && age == dueWaitFrames + 2,
                    "UNCLAIMED_OFFER_STRANDED_LIVE_WORK");
                report.abandonedWaitAfterFrames = age;
                budgetPhase = 11;
                return;
            }
            // Independently check expiry. A returning caller must start a
            // fresh wait even though the shared spacing has elapsed.
            if (age <= expiryFrames) return;
            Need(age - report.abandonedWaitAfterFrames >= spacingFrames, "EXPIRY_CONTROL_INSIDE_COOLDOWN");
            report.abandonedOldestExpires = !FitsBudget(concurrentWork[2], true);
            Need(report.abandonedOldestExpires, "EXPIRED_WAITER_REUSED_STALE_TURN");
            Finish(true, "NATIVE_CPU_COUNTER_ALLOCATION_AND_FAIR_BUDGET_PROGRESS_CONTROLS_PASS");
        }

        private static void Finish(bool passed, string reason)
        {
            if (SessionState.GetBool(Key + "Finish", false)) return;
            if (budgetReset != null) budgetReset.Invoke(null, null);
            if (cpu.Valid) cpu.Dispose();
            if (bytes.Valid) bytes.Dispose();
            cpu = bytes = default;
            if (report == null) report = new Report { unity = Application.unityVersion };
            report.status = passed ? "PASS" : "FAIL";
            report.reason = reason;
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, "result.json"), JsonUtility.ToJson(report, true));
            SessionState.SetInt(Key + "Exit", passed ? 0 : 1);
            SessionState.SetBool(Key + "Finish", true);
            EditorApplication.isPlaying = false;
        }
    }
}
#endif

#if UNITY_EDITOR
namespace Aaris.MapReview.Editor
{
    // Compile the actual Android-only runtime branches without building an APK
    // or changing the project's active build target or serialized settings.
    public static class AarisAndroidRuntimeCompileQA
    {
        public static void Run()
        {
            string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aaris-android-runtime-compile");
            System.IO.Directory.CreateDirectory(folder);
            try
            {
                if (!UnityEngine.Application.isBatchMode || UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode ||
                    UnityEditor.EditorApplication.isCompiling)
                    throw new System.InvalidOperationException("IDLE_BATCH_EDITOR_REQUIRED");
                if (!UnityEditor.BuildPipeline.IsBuildTargetSupported(UnityEditor.BuildTargetGroup.Android,
                    UnityEditor.BuildTarget.Android))
                    throw new System.InvalidOperationException("INSTALLED_ANDROID_COMPILER_REQUIRED");
                var settings = new UnityEditor.Build.Player.ScriptCompilationSettings
                {
                    group = UnityEditor.BuildTargetGroup.Android,
                    target = UnityEditor.BuildTarget.Android,
                    options = UnityEditor.Build.Player.ScriptCompilationOptions.None
                };
                string assembliesFolder = System.IO.Path.Combine(folder, "assemblies-" + System.Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(assembliesFolder);
                bool compilerError = false;
                UnityEngine.Application.LogCallback log = (message, stack, type) =>
                {
                    if (type == UnityEngine.LogType.Error || type == UnityEngine.LogType.Exception ||
                        type == UnityEngine.LogType.Assert) compilerError = true;
                };
                UnityEditor.Build.Player.ScriptCompilationResult result;
                UnityEngine.Application.logMessageReceived += log;
                try { result = UnityEditor.Build.Player.PlayerBuildInterface.CompilePlayerScripts(settings, assembliesFolder); }
                finally { UnityEngine.Application.logMessageReceived -= log; }
                if (compilerError) throw new System.InvalidOperationException("ANDROID_COMPILER_REPORTED_ERROR");
                var names = new System.Collections.Generic.List<string>();
                bool runtimeFound = false;
                foreach (string assembly in result.assemblies)
                {
                    string name = System.IO.Path.GetFileName(assembly);
                    if (name.Contains("Editor")) throw new System.InvalidOperationException("EDITOR_ASSEMBLY_IN_PLAYER_RESULT");
                    names.Add(name);
                    if (name != "Assembly-CSharp.dll") continue;
                    string path = System.IO.File.Exists(assembly) ? assembly : System.IO.Path.Combine(assembliesFolder, name);
                    byte[] data = System.IO.File.ReadAllBytes(path);
                    string metadata = System.Text.Encoding.UTF8.GetString(data);
                    if (!metadata.Contains("cpuOnlyFrameRecorder") || !metadata.Contains("PrewarmAcrossFrames"))
                        throw new System.InvalidOperationException("ANDROID_ONLY_RUNTIME_BRANCHES_NOT_COMPILED");
                    runtimeFound = data.Length > 4096;
                }
                if (!runtimeFound) throw new System.InvalidOperationException("COMPILED_GAME_RUNTIME_MISSING");
                names.Sort(System.StringComparer.Ordinal);
                System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "result.txt"),
                    "PASS Android player script compilation\nUnity=" + UnityEngine.Application.unityVersion +
                    "\nAssemblies=" + names.Count + "\n" + string.Join("\n", names) +
                    "\nScope: C# compilation only; no APK, shader stripping, IL2CPP or handset performance claim.\n");
                UnityEditor.EditorApplication.Exit(0);
            }
            catch (System.Exception error)
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "result.txt"), "FAIL\n" + error);
                UnityEngine.Debug.LogException(error);
                UnityEditor.EditorApplication.Exit(1);
            }
        }
    }
}
#endif
