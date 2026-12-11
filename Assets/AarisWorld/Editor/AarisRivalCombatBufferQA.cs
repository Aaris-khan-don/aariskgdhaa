#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Unity.Profiling;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>Measures the actual query-admission method after JIT warmup.
    /// A retained-allocation positive control must validate the native GC.Alloc
    /// event counter before any zero-allocation result can pass. CLR byte totals
    /// are optional and explicitly unavailable when their own control fails.
    /// This is scoped native Editor evidence, not whole-frame or Android timing.</summary>
    public static class AarisRivalCombatBufferQA
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        private const int Count = 100;
        private const int CalibrationSize = 65536;
        private static readonly string[] Names = { "sightHits", "crowdedSightHits", "coverCandidates", "crowdedCoverCandidates" };
        private static readonly int[] Lengths = { 20, 128, 24, 128 };
        private static readonly byte[][] calibrationRetention = new byte[4][];

        private struct Measurement
        {
            internal long events, byteDelta;
        }

        public static void Run()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("CI_BATCHMODE_ONLY");
            string directory = Environment.GetEnvironmentVariable("AARIS_GAMEPLAY_QA_OUT");
            directory = Path.GetFullPath(string.IsNullOrEmpty(directory)
                ? "/tmp/aaris-rival-combat-buffers" : directory);
            if (!directory.StartsWith("/tmp/", StringComparison.Ordinal))
                throw new InvalidOperationException("QA_OUTPUT_MUST_BE_UNDER_TMP");
            Directory.CreateDirectory(directory);
            int exit = 1;
            GameObject root = null;
            try
            {
                for (int i = 0; i < SceneManager.sceneCount; i++)
                    Require(!SceneManager.GetSceneAt(i).isDirty, "UNSAVED_SCENE");
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                root = new GameObject("Query buffer admission fixture");
                AarisOfflineBRDirector director = root.AddComponent<AarisOfflineBRDirector>();
                director.enabled = false;
                Type rival = typeof(AarisOfflineBRDirector).Assembly.GetType("Aaris.MapReview.AarisOfflineRival", true);
                MethodInfo admission = rival.GetMethod("EnsurePhysicalCombatBuffers", Hidden);
                MethodInfo prewarm = typeof(AarisOfflineBRDirector).GetMethod("PrewarmRivalCombatQueries", Hidden);
                Component[] actors = new Component[Count];
                Action[] calls = new Action[Count];
                Action[] fallbackCalls = new Action[Count];
                for (int i = 0; i < Count; i++)
                {
                    actors[i] = CreateActor(root.transform, rival, "Prepared query slot");
                    rival.GetField("owner", Hidden).SetValue(actors[i], director);
                    rival.GetField("spatialSlot", Hidden).SetValue(actors[i], i);
                    calls[i] = (Action)Delegate.CreateDelegate(typeof(Action), actors[i], admission);
                    // Current production retains this exact four-array lazy
                    // fallback for actors outside the loading lifecycle. It
                    // provides a positive cold-path comparison even when the
                    // prior revision is no longer the checked-out runtime.
                    Component fallback = CreateActor(root.transform, rival, "Unowned cold query slot");
                    fallbackCalls[i] = (Action)Delegate.CreateDelegate(typeof(Action), fallback, admission);
                }

                Component warmActor = CreateActor(root.transform, rival, "JIT warmup query slot");
                Action warmAdmission = (Action)Delegate.CreateDelegate(typeof(Action), warmActor, admission);
                warmAdmission();
                Action[] noOp = { NoOp };
                Action[] known = { AllocateKnown };
                // Warm both the measurement implementation and both control
                // delegate bodies before the reported positive/negative pair.
                AllocateKnown();
                MeasureCalls(noOp, false);
                MeasureCalls(known, false);
                Measurement calibration = MeasureCalls(known, false);
                Measurement empty = MeasureCalls(noOp, false);
                Require(calibration.events == 4, "NATIVE_ALLOCATION_COUNTER_POSITIVE_CONTROL_FAILED");
                Require(empty.events == 0, "NATIVE_ALLOCATION_COUNTER_EMPTY_CONTROL_FAILED");
                long calibrationMinimum = CalibrationSize * 10L;
                bool byteCounterSupported = calibration.byteDelta >= calibrationMinimum && empty.byteDelta == 0;

                int loadingYields = 0;
                long loadingBegin = GC.GetAllocatedBytesForCurrentThread();
                if (prewarm != null)
                {
                    IEnumerator routine = (IEnumerator)prewarm.Invoke(director, null);
                    while (routine.MoveNext()) loadingYields++;
                    // Warm the prepared-owner lookup/JIT without touching any
                    // of the one hundred still-cold measured actors.
                    rival.GetField("owner", Hidden).SetValue(warmActor, director);
                    rival.GetField("spatialSlot", Hidden).SetValue(warmActor, 0);
                    foreach (string name in Names) rival.GetField(name, Hidden).SetValue(warmActor, null);
                    warmAdmission();
                }
                long loadingBytes = GC.GetAllocatedBytesForCurrentThread() - loadingBegin;
                Measurement fallbackCold = MeasureCalls(fallbackCalls, false);
                Measurement first = MeasureCalls(calls, false);
                Measurement repeated = MeasureCalls(calls, true);
                Require(fallbackCold.events >= Count * 4, "ACTUAL_LAZY_FALLBACK_POSITIVE_CONTROL_FAILED");
                Require(repeated.events == 0, "REPEATED_QUERY_ADMISSION_ALLOCATED");
                if (byteCounterSupported)
                    Require(repeated.byteDelta == 0, "REPEATED_QUERY_ADMISSION_BYTE_DELTA_NONZERO");

                for (int field = 0; field < Names.Length; field++)
                {
                    FieldInfo info = rival.GetField(Names[field], Hidden);
                    HashSet<object> distinct = new HashSet<object>();
                    for (int i = 0; i < actors.Length; i++)
                    {
                        Array values = (Array)info.GetValue(actors[i]);
                        Require(values != null && values.Length == Lengths[field], "QUERY_CAPACITY_CHANGED");
                        Require(distinct.Add(values), "RIVAL_QUERY_ARRAYS_ALIAS");
                    }
                }
                bool strict = Environment.GetEnvironmentVariable("AARIS_EXPECT_BUFFER_PREWARM") == "1";
                if (prewarm == null)
                    Require(first.events >= Count * 4, "OLD_COLD_ADMISSION_MUST_HAVE_POSITIVE_ALLOCATION_EVENTS");
                if (strict)
                {
                    Require(prewarm != null && loadingYields == 25, "PREMATCH_PREWARM_NOT_SLICED");
                    Require(first.events == 0, "FIRST_QUERY_ADMISSION_ALLOCATED");
                    if (byteCounterSupported)
                        Require(first.byteDelta == 0, "FIRST_QUERY_ADMISSION_BYTE_DELTA_NONZERO");
                }
                File.WriteAllText(Path.Combine(directory, "rival-combat-buffers.txt"),
                    "RESULT=PASS\nSCOPE=native-Editor-actual-query-admission-only\n" +
                    "COUNTER=GC.Alloc events; current-thread; stopped synchronous method scope\n" +
                    "CALIBRATION_NATIVE_EVENTS=" + calibration.events +
                    "\nCALIBRATION_EXPECTED_MIN_BYTES=" + calibrationMinimum +
                    "\nCALIBRATION_CLR_BYTE_DELTA=" + calibration.byteDelta +
                    "\nCONTROL_NOOP_NATIVE_EVENTS=" + empty.events +
                    "\nCLR_BYTE_COUNTER=" + (byteCounterSupported ? "CALIBRATED" : "UNAVAILABLE") +
                    "\nROSTER=" + Count + "\nFIRST_ADMISSION_GC_ALLOC_EVENTS=" + first.events +
                    "\nREPEATED_ADMISSION_GC_ALLOC_EVENTS=" + repeated.events +
                    "\nACTUAL_LAZY_FALLBACK_GC_ALLOC_EVENTS=" + fallbackCold.events +
                    "\nFIRST_ADMISSION_GC_BYTES=" + Bytes(first.byteDelta, byteCounterSupported) +
                    "\nREPEATED_ADMISSION_GC_BYTES=" + Bytes(repeated.byteDelta, byteCounterSupported) +
                    "\nLOADING_FIXTURE_GC_BYTES=" + Bytes(loadingBytes, byteCounterSupported) +
                    "\nLOADING_YIELDS=" + loadingYields + "\nDISTINCT_QUERY_SETS=100\n");
                exit = 0;
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(directory, "rival-combat-buffers.txt"),
                    "RESULT=FAIL\n" + error.GetType().Name + ": " + error.Message + "\n");
            }
            finally
            {
                for (int i = 0; i < calibrationRetention.Length; i++) calibrationRetention[i] = null;
                if (root != null) Object.DestroyImmediate(root);
                EditorApplication.Exit(exit);
            }
        }

        private static Component CreateActor(Transform root, Type rival, string name)
        {
            GameObject actor = new GameObject(name);
            actor.transform.SetParent(root, false);
            Component component = actor.AddComponent(rival);
            ((Behaviour)component).enabled = false;
            return component;
        }

        private static Measurement MeasureCalls(Action[] calls, bool reverse)
        {
            // Unity 6000.3 documents this exact GC.Alloc count technique:
            // ProfilerRecorderOptions.SumAllSamplesInFrame plus current-thread
            // filtering; Stop flushes the synchronous scope before GetSample.
            // Value is not interpreted as bytes: only the documented Count is.
            using (var recorder = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "GC.Alloc", 1,
                ProfilerRecorderOptions.SumAllSamplesInFrame | ProfilerRecorderOptions.CollectOnlyOnCurrentThread))
            {
                Require(recorder.Valid, "NATIVE_GC_ALLOC_RECORDER_UNAVAILABLE");
                long before = GC.GetAllocatedBytesForCurrentThread();
                if (reverse)
                    for (int i = calls.Length - 1; i >= 0; i--) calls[i]();
                else
                    for (int i = 0; i < calls.Length; i++) calls[i]();
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                recorder.Stop();
                Require(!recorder.WrappedAround && recorder.Count <= 1, "NATIVE_GC_ALLOC_SCOPE_OVERFLOW");
                return new Measurement {
                    events = recorder.Count == 0 ? 0 : recorder.GetSample(0).Count,
                    byteDelta = bytes
                };
            }
        }

        private static void AllocateKnown()
        {
            for (int i = 0; i < calibrationRetention.Length; i++)
            {
                calibrationRetention[i] = new byte[CalibrationSize * (i + 1)];
                calibrationRetention[i][0] = 1;
            }
        }

        private static void NoOp() { }
        private static string Bytes(long value, bool supported) =>
            supported ? value.ToString(CultureInfo.InvariantCulture) : "UNAVAILABLE";
        private static void Require(bool accepted, string reason)
        {
            if (!accepted) throw new InvalidOperationException(reason);
        }
    }
}
#endif
