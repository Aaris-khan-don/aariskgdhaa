// Execute the real Android coroutine with a controllable PowerManager.
using System;
using System.Collections;
using System.Reflection;
using System.Threading;
using Aaris.MapReview;
using UnityEngine;

namespace UnityEngine
{
    public sealed class DisallowMultipleComponent : Attribute { }
    public enum RuntimeInitializeLoadType { SubsystemRegistration }
    public sealed class RuntimeInitializeOnLoadMethodAttribute : Attribute
    {
        public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType mode) { }
    }
    public class MonoBehaviour
    {
        public bool enabled = true;
        public bool isActiveAndEnabled => enabled;
        public IEnumerator routine;
        public void StartCoroutine(IEnumerator value) { routine = value; }
        public void StopAllCoroutines() { routine = null; }
    }
    public class WaitForSecondsRealtime
    {
        public WaitForSecondsRealtime(float seconds) { if (seconds != 5f) throw new Exception(); }
    }
    public static class Time { public static double realtimeSinceStartupAsDouble; }
    public static class Debug
    {
        public static int warnings;
        public static void LogWarning(string message) { warnings++; }
    }
    public class AndroidJavaException : Exception { }
    public static class AndroidJNI
    {
        public static int attached, detached;
        public static int AttachCurrentThread() { Interlocked.Increment(ref attached); return 0; }
        public static void DetachCurrentThread() { Interlocked.Increment(ref detached); }
        public static void InvokeAttached(Action action)
        {
            if (AttachCurrentThread() < 0) return;
            try { action(); }
            finally { DetachCurrentThread(); }
        }
    }
    namespace Android
    {
        public static class AndroidApplication
        {
            public static void InvokeOnUnityMainThread(Action action) { action(); }
        }
    }
    public class AndroidJavaClass : IDisposable
    {
        public AndroidJavaClass(string type) { }
        public T GetStatic<T>(string field) => (T)(field == "SDK_INT" ? (object)33 : new AndroidJavaObject());
        public void Dispose() { }
    }
    public class AndroidJavaObject : IDisposable
    {
        internal static readonly ManualResetEvent entered = new ManualResetEvent(false);
        internal static readonly ManualResetEvent reply = new ManualResetEvent(false);
        internal static int main, status, samples, forecasts, live, invalid;
        internal static float headroom;
        internal static bool unsupported, fail;
        private bool disposed;
        public AndroidJavaObject() { Interlocked.Increment(ref live); }
        public AndroidJavaObject CloneReference() => new AndroidJavaObject();
        public void Dispose()
        {
            if (disposed) Interlocked.Increment(ref invalid);
            disposed = true;
            Interlocked.Decrement(ref live);
        }
        public T Call<T>(string name, params object[] args)
        {
            if (name == "getSystemService") return (T)(object)new AndroidJavaObject();
            if (Thread.CurrentThread.ManagedThreadId == main) throw new Exception("main-thread query");
            if (name == "getCurrentThermalStatus")
            {
                Interlocked.Increment(ref samples);
                entered.Set();
                if (!reply.WaitOne(4000) || disposed) Interlocked.Increment(ref invalid);
                if (fail) throw new AndroidJavaException();
                return (T)(object)status;
            }
            if (name != "getThermalHeadroom" || (int)args[0] != 15) throw new Exception(name);
            Interlocked.Increment(ref forecasts);
            if (unsupported) throw new AndroidJavaException();
            return (T)(object)headroom;
        }
    }
}

internal static class ThermalWorkerTests
{
    private static AarisAndroidThermalGovernor governor;
    private static IEnumerator poll;
    private static void Check(bool ok, string label) { if (!ok) throw new Exception(label); }
    private static object Invoke(string method) => governor.GetType().GetMethod(method,
        BindingFlags.Instance | BindingFlags.NonPublic).Invoke(governor, null);
    private static void Start()
    {
        governor = new AarisAndroidThermalGovernor();
        Invoke("OnEnable");
        poll = governor.routine;
        Check(poll.MoveNext() && poll.Current is WaitForSecondsRealtime, "start delay");
    }
    private static void Begin(int status)
    {
        Time.realtimeSinceStartupAsDouble += 5;
        AndroidJavaObject.status = status;
        AndroidJavaObject.entered.Reset();
        AndroidJavaObject.reply.Reset();
        int before = AndroidJavaObject.samples;
        Check(poll.MoveNext() && poll.Current == null, "yield during query");
        Check(AndroidJavaObject.entered.WaitOne(3000), "worker never started");
        for (int i = 0; i < 180; ++i)
            Check(poll.MoveNext() && poll.Current == null, "must yield while reply is blocked");
        Check(AndroidJavaObject.samples == before + 1, "concurrent queries");
    }
    private static void End(bool failed = false)
    {
        AndroidJavaObject.reply.Set();
        Check(SpinWait.SpinUntil(() => !poll.MoveNext() || poll.Current != null, 3000), "completion");
        Check(failed ? !governor.enabled : poll.Current is WaitForSecondsRealtime, "poll cadence");
    }
    private static void Sample(int status) { Begin(status); End(); }
    private static void Main()
    {
        AndroidJavaObject.main = Thread.CurrentThread.ManagedThreadId;
        Start();
        AndroidJavaObject.headroom = 1.01f;
        Begin(1);
        Check(AarisAndroidThermalGovernor.ThermalStatus == -1, "premature publish");
        End();
        Check(AarisAndroidThermalGovernor.SuspendSpeculativePrefetch, "forecast ignored");
        AndroidJavaObject.headroom = 0.4f;
        Sample(1); Sample(1);
        Check(AndroidJavaObject.forecasts == 1, "forecast too frequent");
        Sample(1); Sample(1);
        Begin(0);
        Time.realtimeSinceStartupAsDouble += 6;
        End();
        Check(AarisAndroidThermalGovernor.ThermalStatus == 1, "stale result applied");
        Sample(0); Sample(0);
        Check(AarisAndroidThermalGovernor.SuspendSpeculativePrefetch, "early recovery");
        Sample(0);
        Check(!AarisAndroidThermalGovernor.SuspendSpeculativePrefetch, "no recovery");
        AndroidJavaObject.headroom = float.NaN;
        Sample(0);
        int invalidAt = AndroidJavaObject.forecasts;
        Check(AarisAndroidThermalGovernor.ForecastThermalHeadroom == -1f, "invalid forecast published");
        AndroidJavaObject.headroom = 1.02f;
        Sample(0); Sample(0);
        Check(AndroidJavaObject.forecasts == invalidAt, "transient retry spam");
        Sample(0);
        Check(AndroidJavaObject.forecasts == invalidAt + 1 &&
            AarisAndroidThermalGovernor.SuspendSpeculativePrefetch, "transient NaN disabled later warning");
        AndroidJavaObject.headroom = float.NaN;
        for (int i = 0; i < 5; i++) Sample(1);
        Check(AarisAndroidThermalGovernor.SuspendSpeculativePrefetch,
            "one unavailable forecast cleared the last warning");
        for (int i = 0; i < 4; i++) Sample(1);
        int backedOff = AndroidJavaObject.forecasts;
        for (int i = 0; i < 11; i++) Sample(2);
        Check(AndroidJavaObject.forecasts == backedOff &&
            AarisAndroidThermalGovernor.ThermalStatus == 2, "missing forecast backoff disrupted status");
        AndroidJavaObject.unsupported = true;
        Sample(3);
        Check(AndroidJavaObject.forecasts == backedOff + 1, "missing bounded retry");
        for (int i = 0; i < 15; i++) Sample(3);
        Check(AndroidJavaObject.forecasts == backedOff + 1, "missing API must not throw repeatedly");
        Check(AarisAndroidThermalGovernor.SuspendSpeculativePrefetch &&
            AarisAndroidThermalGovernor.ForecastThermalHeadroom == -1f, "status fallback");
        Invoke("OnDisable");
        Check(governor.routine == null && AarisAndroidThermalGovernor.ThermalStatus == -1 &&
            !AarisAndroidThermalGovernor.SuspendSpeculativePrefetch, "disabled governor retained state");
        AndroidJavaObject.unsupported = false;
        AndroidJavaObject.headroom = 1.02f;
        Invoke("OnEnable");
        poll = governor.routine;
        Check(poll.MoveNext() && poll.Current is WaitForSecondsRealtime, "restart delay");
        Sample(7);
        Check(AarisAndroidThermalGovernor.SuspendSpeculativePrefetch &&
            AarisAndroidThermalGovernor.ThermalStatus == -1, "bad status hid severe forecast");
        Begin(2);
        Invoke("OnDestroy");
        Start();
        int prior = AndroidJavaObject.samples;
        for (int i = 0; i < 60; i++)
            Check(poll.MoveNext() && poll.Current == null, "replacement did not wait");
        Check(AndroidJavaObject.samples == prior, "two thermal workers in flight");
        AndroidJavaObject.reply.Set();
        Check(SpinWait.SpinUntil(() => AndroidJNI.detached == AndroidJNI.attached, 3000), "worker stuck");
        var task = (System.Threading.Tasks.Task)typeof(AarisAndroidThermalGovernor)
            .GetField("pending", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        Check(SpinWait.SpinUntil(() => task.IsCompleted, 3000), "old worker still returning");
        Check(AarisAndroidThermalGovernor.ThermalStatus == -1, "published into new match");
        AndroidJavaObject.fail = true;
        Begin(3); End(true);
        Check(Debug.warnings == 1 && !AarisAndroidThermalGovernor.SuspendSpeculativePrefetch, "fail open");
        Invoke("OnDestroy");
        Check(AndroidJNI.attached == AndroidJNI.detached && AndroidJavaObject.live == 0 &&
            AndroidJavaObject.invalid == 0, "JNI reference lifetime");
        Console.WriteLine("PASS thermal worker, samples=" + AndroidJavaObject.samples);
    }
}
