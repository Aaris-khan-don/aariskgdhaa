// Compiles the actual Android memory sampler with controlled JNI stand-ins.
// Verifies scheduling/error/lifetime contracts; not Android API or device performance proof.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Aaris.MapReview;
using UnityEngine;
using AndroidApplication = UnityEngine.Android.AndroidApplication;

namespace UnityEngine
{
    public enum RuntimeInitializeLoadType
    {
        SubsystemRegistration
    }

    public sealed class RuntimeInitializeOnLoadMethodAttribute : Attribute
    {
        public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType loadType) { }
    }

    public static class Time
    {
        public static double realtimeSinceStartupAsDouble;
    }

    public static class Debug
    {
        public static readonly List<string> Warnings = new List<string>();
        public static int MainThread;

        public static void LogWarning(string text)
        {
            if (Thread.CurrentThread.ManagedThreadId != MainThread)
                throw new Exception("warning off main thread");
            Warnings.Add(text);
        }
    }

    public static class AndroidJNI
    {
        public static int AttachResult, AttachCount, DetachCount;
        public static bool ThrowDetach, AlreadyAttached;
        public static void InvokeAttached(Action action)
        {
            if (AlreadyAttached) { action(); return; }
            if (AttachCurrentThread() < 0) return;
            try { action(); }
            finally { DetachCurrentThread(); }
        }

        public static int AttachCurrentThread()
        {
            Interlocked.Increment(ref AttachCount);
            return AttachResult;
        }

        public static void DetachCurrentThread()
        {
            Interlocked.Increment(ref DetachCount);
            if (ThrowDetach) throw new InvalidOperationException();
        }
    }

    public sealed class AndroidJavaObject : IDisposable
    {
        public static bool MissingService, ThrowQuery, Low;
        public static long Available = 1024L * 1024 * 1024;
        public static long Threshold = 128L * 1024 * 1024;
        public static ManualResetEventSlim Gate;
        public static int Queries;

        public static int clones, released;
        private readonly string type;
        public AndroidJavaObject(string type) { this.type = type; }
        public AndroidJavaObject CloneReference()
        {
            if (type != "activity" || Thread.CurrentThread.ManagedThreadId != Debug.MainThread)
                throw new Exception("unexpected clone");
            Interlocked.Increment(ref clones);
            return new AndroidJavaObject("owned");
        }

        public T Call<T>(string method, params object[] args)
        {
            if (type != "owned" || method != "getSystemService") throw new Exception(method);
            return (T)(object)(MissingService ? null : new AndroidJavaObject("manager"));
        }

        public void Call(string method, params object[] args)
        {
            if (method != "getMemoryInfo") throw new Exception(method);
            Interlocked.Increment(ref Queries);
            if (Gate != null) Gate.Wait();
            if (ThrowQuery) throw new InvalidOperationException();
        }

        public T Get<T>(string name)
        {
            object value = name == "availMem" ? (object)Available :
                name == "threshold" ? (object)Threshold : (object)Low;
            return (T)value;
        }

        public void Dispose()
        {
            if (type == "activity") throw new Exception("borrowed activity disposed");
            if (type == "owned") Interlocked.Increment(ref released);
        }
    }
}

namespace UnityEngine.Android
{
    public static class AndroidApplication
    {
        public static bool Missing, Throw;
        public static int Acquisitions;
        public static void InvokeOnUnityMainThread(Action action) { action(); }

        public static AndroidJavaObject currentActivity
        {
            get
            {
                Acquisitions++;
                if (Throw) throw new InvalidOperationException();
                return Missing ? null : new AndroidJavaObject("activity");
            }
        }
    }
}

static class Tests
{
    static int assertions;
    static readonly BindingFlags Hidden = BindingFlags.Static | BindingFlags.NonPublic;

    static void Check(bool result, string reason)
    {
        assertions++;
        if (!result) throw new Exception(reason);
    }

    static Task Pending()
    {
        return (Task)typeof(AarisAndroidMemoryPressure)
            .GetField("pending", Hidden).GetValue(null);
    }

    static void Reset()
    {
        Task pending = Pending();
        Check(pending == null || pending.IsCompleted, "test leaked worker");
        typeof(AarisAndroidMemoryPressure).GetMethod("Reset", Hidden).Invoke(null, null);

        Time.realtimeSinceStartupAsDouble = 0;
        Debug.Warnings.Clear();
        Debug.MainThread = Thread.CurrentThread.ManagedThreadId;

        AndroidJNI.AttachResult = AndroidJNI.AttachCount = AndroidJNI.DetachCount = 0;
        AndroidJNI.ThrowDetach = AndroidJNI.AlreadyAttached = false;
        Check(AndroidJavaObject.clones == AndroidJavaObject.released, "bad clone lifetime");
        AndroidApplication.Missing = AndroidApplication.Throw = false;
        AndroidApplication.Acquisitions = 0;
        AndroidJavaObject.MissingService = AndroidJavaObject.ThrowQuery = AndroidJavaObject.Low = false;
        AndroidJavaObject.Available = 1024L * 1024 * 1024;
        AndroidJavaObject.Threshold = 128L * 1024 * 1024;
        AndroidJavaObject.Queries = 0;
        AndroidJavaObject.Gate = null;
    }

    static void Ready()
    {
        Check(SpinWait.SpinUntil(() => Pending().IsCompleted, 3000), "worker timeout");
    }

    static bool BeginAndConsume(float at = 1, bool available = true)
    {
        bool pressure;
        Check(!AarisAndroidMemoryPressure.TrySample(out pressure) && !pressure, "first queues");
        Ready();
        Time.realtimeSinceStartupAsDouble = at;
        Check(AarisAndroidMemoryPressure.TrySample(out pressure) == available, "availability");
        return pressure;
    }

    static void HealthyMemorySample()
    {
        Reset();
        Check(!BeginAndConsume(), "normal memory not pressure");
        Check(AarisAndroidMemoryPressure.FailureCount == 0, "healthy failure count");
        Check(AndroidJNI.AttachCount == 1 && AndroidJNI.DetachCount == 1, "thread detach");
    }

    static void OsLowMemorySample()
    {
        Reset();
        AndroidJavaObject.Low = true;
        Check(BeginAndConsume(), "OS low memory preserved");
        Check(AarisAndroidMemoryPressure.RecentPressure, "recent pressure");
    }

    static void SoftHeadroomSample()
    {
        Reset();
        AndroidJavaObject.Available = 220L * 1024 * 1024;
        Check(BeginAndConsume(), "soft headroom preserved");
    }

    static void StalePositiveSample()
    {
        Reset();
        AndroidJavaObject.Low = true;
        Check(!BeginAndConsume(6, false), "stale result cannot reclaim");
        Check(!AarisAndroidMemoryPressure.RecentPressure, "stale recent pressure");
        Check(Debug.Warnings.Count == 1 && Debug.Warnings[0].Contains("stale") &&
            AarisAndroidMemoryPressure.FailureCount == 0, "late sample diagnostics");
    }

    static void QueryFailure()
    {
        Reset();
        AndroidJavaObject.ThrowQuery = true;
        Check(!BeginAndConsume(1, false), "failed sample not pressure");
        Check(AarisAndroidMemoryPressure.FailureCount == 1 &&
            AarisAndroidMemoryPressure.LastFailureCode == "query-InvalidOperationException",
            "query failure evidence");
        Check(AndroidJNI.DetachCount == 1, "failure detaches");
        Check(Debug.Warnings.Count == 1, "failure surfaced");
    }

    static void ThreadAttachFailure()
    {
        Reset();
        AndroidJNI.AttachResult = -1;
        Check(!BeginAndConsume(1, false), "attach fail not pressure");
        Check(AarisAndroidMemoryPressure.LastFailureCode == "jni-attach" &&
            AndroidJNI.DetachCount == 0, "no false detach");
    }

    static void MissingMemoryService()
    {
        Reset();
        AndroidJavaObject.MissingService = true;
        Check(!BeginAndConsume(1, false), "missing service no pressure");
        Check(AarisAndroidMemoryPressure.LastFailureCode == "memory-service-unavailable",
            "missing service evidence");
    }

    static void ThreadDetachFailure()
    {
        Reset();
        AndroidJNI.ThrowDetach = true;
        Check(!BeginAndConsume(1, false), "fault no pressure");
        Check(AarisAndroidMemoryPressure.LastFailureCode == "worker-InvalidOperationException",
            "task fault surfaced");
    }

    static void ActivityFailureBackoffAndWarningThrottle()
    {
        Reset();
        AndroidApplication.Throw = true;
        bool result;
        Check(!AarisAndroidMemoryPressure.TrySample(out result) && !result, "activity failure handled");
        Check(AarisAndroidMemoryPressure.FailureCount == 1 && Debug.Warnings.Count == 1,
            "activity evidence");

        Time.realtimeSinceStartupAsDouble = 1;
        for (int i = 0; i < 10000; i++)
            Check(!AarisAndroidMemoryPressure.TrySample(out result), "backoff");
        Check(AndroidApplication.Acquisitions == 1, "no retry storm");

        Time.realtimeSinceStartupAsDouble = 30;
        Check(!AarisAndroidMemoryPressure.TrySample(out result), "retry after30");
        Check(AarisAndroidMemoryPressure.FailureCount == 2 && Debug.Warnings.Count == 1,
            "warning throttled count retained");

        Time.realtimeSinceStartupAsDouble = 60;
        Check(!AarisAndroidMemoryPressure.TrySample(out result), "retry60");
        Check(AarisAndroidMemoryPressure.FailureCount == 3 && Debug.Warnings.Count == 2,
            "warning eventually repeated");
    }

    static void BlockedWorkerRemainsSingleAndNonblocking()
    {
        Reset();
        var gate = new ManualResetEventSlim(false);
        AndroidJavaObject.Gate = gate;
        bool result;
        Check(!AarisAndroidMemoryPressure.TrySample(out result), "blocked worker queued");
        Check(SpinWait.SpinUntil(() => AndroidJavaObject.Queries == 1, 3000), "blocked query started");
        Task original = Pending();

        Time.realtimeSinceStartupAsDouble = 29;
        Check(!AarisAndroidMemoryPressure.TrySample(out result) && Debug.Warnings.Count == 0,
            "brief worker delay is not a stall");
        Time.realtimeSinceStartupAsDouble = 30;
        Check(!AarisAndroidMemoryPressure.TrySample(out result) && Debug.Warnings.Count == 1 &&
            Debug.Warnings[0].Contains("pending"), "stalled worker must become visible");
        Time.realtimeSinceStartupAsDouble = 100;
        for (int i = 0; i < 10000; i++)
            Check(!AarisAndroidMemoryPressure.TrySample(out result), "blocked worker nonblocking");
        Check(ReferenceEquals(original, Pending()) && AndroidApplication.Acquisitions == 1,
            "only one blocked worker");

        gate.Set();
        Ready();
        Check(!AarisAndroidMemoryPressure.TrySample(out result) && !result, "blocked stale sample");
        Check(!AarisAndroidMemoryPressure.TrySample(out result) && Pending() == null,
            "immediate retry after stale sample");
        gate.Dispose();
        AndroidJavaObject.Gate = null;
        Check(AarisAndroidMemoryPressure.FailureCount == 0, "stale is not API failure");
        Check(Debug.Warnings.Count == 1, "one warning per stalled request, including late completion");
    }

    static void PreviousMatchCannotPublish()
    {
        Reset();
        using (var gate = new ManualResetEventSlim(false))
        {
            AndroidJavaObject.Gate = gate;
            AndroidJavaObject.Low = true;
            bool value;
            Time.realtimeSinceStartupAsDouble = 120;
            Check(!AarisAndroidMemoryPressure.TrySample(out value), "start prior match");
            Task old = Pending();
            typeof(AarisAndroidMemoryPressure).GetMethod("Reset", Hidden).Invoke(null, null);
            Time.realtimeSinceStartupAsDouble = 125;
            Check(!AarisAndroidMemoryPressure.TrySample(out value) && ReferenceEquals(old, Pending()),
                "reset started a second worker");
            Check(Debug.Warnings.Count == 0, "reset invented a stall");
            Time.realtimeSinceStartupAsDouble = 151;
            Check(!AarisAndroidMemoryPressure.TrySample(out value) && Debug.Warnings.Count == 1 &&
                ReferenceEquals(old, Pending()), "prior worker stall hidden across reset");
            gate.Set();
            Ready();
            Check(!AarisAndroidMemoryPressure.TrySample(out value) && !value &&
                !AarisAndroidMemoryPressure.RecentPressure, "prior match published");
            AndroidJavaObject.Gate = null;
        }
    }

    static void InvalidSamplesAndRecency()
    {
        Reset();
        AndroidJNI.AlreadyAttached = true;
        AndroidJavaObject.Threshold = long.MaxValue;
        Check(BeginAndConsume() && AndroidJNI.DetachCount == 0, "overflow or shared thread detach");
        Time.realtimeSinceStartupAsDouble = 5;
        AndroidJavaObject.Available = 0;
        bool value;
        Check(!AarisAndroidMemoryPressure.TrySample(out value), "schedule invalid sample");
        Ready();
        Check(!AarisAndroidMemoryPressure.TrySample(out value) &&
            AarisAndroidMemoryPressure.LastFailureCode == "invalid-available-memory" &&
            AarisAndroidMemoryPressure.RecentPressure, "invalid sample erased pressure");
        Time.realtimeSinceStartupAsDouble = 12;
        Check(!AarisAndroidMemoryPressure.RecentPressure, "paused clock left signal active");
        Reset();
        AndroidJavaObject.Available = 0;
        AndroidJavaObject.Low = true;
        Check(BeginAndConsume(), "actual low memory flag lost");
    }

    static void PressureWindowUsesSampleTime()
    {
        Reset();
        AndroidJavaObject.Low = true;
        Check(BeginAndConsume(4), "delayed positive sample");
        Time.realtimeSinceStartupAsDouble = 10;
        Check(AarisAndroidMemoryPressure.RecentPressure, "pressure expired before two polls");
        Time.realtimeSinceStartupAsDouble = 10.1;
        Check(!AarisAndroidMemoryPressure.RecentPressure, "consumption extended stale pressure");
    }

    static void InvalidThresholdPreservesPressure()
    {
        Reset();
        AndroidJavaObject.Low = true;
        AndroidJavaObject.Threshold = -1;
        Check(BeginAndConsume(), "lowMemory must win over a malformed threshold");
        AndroidJavaObject.Low = false;
        Time.realtimeSinceStartupAsDouble = 5;
        Check(!BeginAndConsume(6, false) && AarisAndroidMemoryPressure.RecentPressure &&
            AarisAndroidMemoryPressure.LastFailureCode == "invalid-memory-threshold",
            "negative threshold incorrectly cleared pressure");
    }

    static void ZeroThreshold()
    {
        Reset();
        AndroidJavaObject.Threshold = 0;
        AndroidJavaObject.Available = 64L * 1024 * 1024;
        Check(BeginAndConsume(), "zero threshold bypassed the absolute headroom floor");
        Time.realtimeSinceStartupAsDouble = 5;
        AndroidJavaObject.Available = 128L * 1024 * 1024;
        Check(BeginAndConsume(6), "absolute headroom boundary");
        Time.realtimeSinceStartupAsDouble = 10;
        AndroidJavaObject.Available++;
        Check(!BeginAndConsume(11, false) && AarisAndroidMemoryPressure.RecentPressure &&
            AarisAndroidMemoryPressure.LastFailureCode == "invalid-memory-threshold",
            "unknown threshold cannot prove recovery");
        Reset();
        AndroidJavaObject.Threshold = 0;
        AndroidJavaObject.Low = true;
        Check(BeginAndConsume(), "zero threshold masked explicit low memory");
    }

    public static int Main()
    {
        ZeroThreshold();
        HealthyMemorySample();
        OsLowMemorySample();
        SoftHeadroomSample();
        StalePositiveSample();
        QueryFailure();
        ThreadAttachFailure();
        MissingMemoryService();
        ThreadDetachFailure();
        ActivityFailureBackoffAndWarningThrottle();
        BlockedWorkerRemainsSingleAndNonblocking();
        PreviousMatchCannotPublish();
        InvalidSamplesAndRecency();
        InvalidThresholdPreservesPressure();
        PressureWindowUsesSampleTime();
        Reset();
        Console.WriteLine("MEMORY_PRESSURE_REGRESSION_PASS assertions=" + assertions);
        return 0;
    }
}
