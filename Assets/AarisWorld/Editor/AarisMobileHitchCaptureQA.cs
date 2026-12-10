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
            public long scopedRecorderAllocatedBytes;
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
            // Warm delegates/counter access before the allocation measurement.
            for (int i = 0; i < 32; i++) record(21f);
            start(120);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 3000; i++) record(21f);
            report.scopedRecorderAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            report.retainedLongCaptureIntervals = (int)Read("hitchCount");
            Array samples = (Array)Read("hitches");
            Require(report.retainedLongCaptureIntervals == 3000 && samples.Length >= 3000, "OLD_48_SAMPLE_RING_DROPPED_EVIDENCE");
            FieldInfo sampleField = samples.GetType().GetElementType().GetField("sample", BindingFlags.Instance | BindingFlags.NonPublic);
            Require((int)sampleField.GetValue(samples.GetValue(0)) == 1 &&
                (int)sampleField.GetValue(samples.GetValue(2999)) == 3000, "SAMPLES_WERE_OVERWRITTEN");
            Require(report.scopedRecorderAllocatedBytes == 0, "CAPTURE_LOOP_ALLOCATED_MANAGED_MEMORY");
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
