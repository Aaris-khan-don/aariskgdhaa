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
        public static float unscaledTime;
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
        public static bool ThrowDetach;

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

        public AndroidJavaObject(string type) { }

        public T Call<T>(string method, params object[] args)
        {
            if (method != "getSystemService") throw new Exception(method);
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

        public void Dispose() { }
    }
}

namespace UnityEngine.Android
{
    public static class AndroidApplication
    {
        public static bool Missing, Throw;
        public static int Acquisitions;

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

        Time.unscaledTime = 0;
        Debug.Warnings.Clear();
        Debug.MainThread = Thread.CurrentThread.ManagedThreadId;

        AndroidJNI.AttachResult = AndroidJNI.AttachCount = AndroidJNI.DetachCount = 0;
        AndroidJNI.ThrowDetach = false;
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

    static bool BeginAndConsume(float at = 1)
    {
        bool pressure;
        Check(!AarisAndroidMemoryPressure.TrySample(out pressure) && !pressure, "first queues");
        Ready();
        Time.unscaledTime = at;
        Check(AarisAndroidMemoryPressure.TrySample(out pressure), "consume");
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
        Check(!BeginAndConsume(6), "stale result cannot reclaim");
        Check(!AarisAndroidMemoryPressure.RecentPressure, "stale recent pressure");
    }

    static void QueryFailure()
    {
        Reset();
        AndroidJavaObject.ThrowQuery = true;
        Check(!BeginAndConsume(), "failed sample not pressure");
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
        Check(!BeginAndConsume(), "attach fail not pressure");
        Check(AarisAndroidMemoryPressure.LastFailureCode == "jni-attach" &&
            AndroidJNI.DetachCount == 0, "no false detach");
    }

    static void MissingMemoryService()
    {
        Reset();
        AndroidJavaObject.MissingService = true;
        Check(!BeginAndConsume(), "missing service no pressure");
        Check(AarisAndroidMemoryPressure.LastFailureCode == "memory-service-unavailable",
            "missing service evidence");
    }

    static void ThreadDetachFailure()
    {
        Reset();
        AndroidJNI.ThrowDetach = true;
        Check(!BeginAndConsume(), "fault no pressure");
        Check(AarisAndroidMemoryPressure.LastFailureCode == "worker-InvalidOperationException",
            "task fault surfaced");
    }

    static void ActivityFailureBackoffAndWarningThrottle()
    {
        Reset();
        AndroidApplication.Throw = true;
        bool result;
        Check(AarisAndroidMemoryPressure.TrySample(out result) && !result, "activity failure handled");
        Check(AarisAndroidMemoryPressure.FailureCount == 1 && Debug.Warnings.Count == 1,
            "activity evidence");

        Time.unscaledTime = 1;
        for (int i = 0; i < 10000; i++)
            Check(!AarisAndroidMemoryPressure.TrySample(out result), "backoff");
        Check(AndroidApplication.Acquisitions == 1, "no retry storm");

        Time.unscaledTime = 30;
        Check(AarisAndroidMemoryPressure.TrySample(out result), "retry after30");
        Check(AarisAndroidMemoryPressure.FailureCount == 2 && Debug.Warnings.Count == 1,
            "warning throttled count retained");

        Time.unscaledTime = 60;
        Check(AarisAndroidMemoryPressure.TrySample(out result), "retry60");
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

        Time.unscaledTime = 100;
        for (int i = 0; i < 10000; i++)
            Check(!AarisAndroidMemoryPressure.TrySample(out result), "blocked worker nonblocking");
        Check(ReferenceEquals(original, Pending()) && AndroidApplication.Acquisitions == 1,
            "only one blocked worker");

        gate.Set();
        Ready();
        Check(AarisAndroidMemoryPressure.TrySample(out result) && !result, "blocked stale sample");
        gate.Dispose();
        AndroidJavaObject.Gate = null;
        Check(AarisAndroidMemoryPressure.FailureCount == 0, "stale is not API failure");
    }

    public static int Main()
    {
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
        Console.WriteLine("MEMORY_PRESSURE_REGRESSION_PASS assertions=" + assertions);
        return 0;
    }
}
