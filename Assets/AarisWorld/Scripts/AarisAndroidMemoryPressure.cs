using System;
using UnityEngine;
#if UNITY_ANDROID && !UNITY_EDITOR
using System.Threading.Tasks;
#endif

namespace Aaris.MapReview
{
    // Low-frequency Android system-memory signal. The frame thread only
    // starts or consumes one sample. Binder never blocks Unity's Update.
    internal static class AarisAndroidMemoryPressure
    {
        // Retain bounded diagnostic evidence instead of silently treating a
        // failed Android/JNI query as a healthy memory sample.
        internal static int FailureCount { get; private set; }
        internal static string LastFailureCode { get; private set; }
#if UNITY_ANDROID && !UNITY_EDITOR
        private const float PollSeconds = 5f;
        private const float RetryAfterFailureSeconds = 30f;
        private const long MinimumSoftHeadroomBytes = 128L * 1024L * 1024L;
        private struct PressureSample
        {
            internal bool available, pressure;
            internal string failure;
            internal static PressureSample Unavailable(string code) =>
                new PressureSample { failure = code };
        }

        private static Task<PressureSample> pending;
        private static double sampleStartedAt, nextSampleAt, lastPressureAt = -1d;
        private static double nextFailureWarningAt, nextDelayWarningAt;
        private static bool discardPending, delayReported;

        internal static bool RecentPressure =>
            lastPressureAt >= 0d && Time.realtimeSinceStartupAsDouble - lastPressureAt <= PollSeconds * 2d;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            // A blocked system call can outlive a match. Drain it without
            // starting a second worker or publishing the old match's result.
            discardPending = pending != null;
            if (!discardPending) sampleStartedAt = 0d;
            nextSampleAt = nextDelayWarningAt = 0d;
            lastPressureAt = -1f;
            nextFailureWarningAt = 0f;
            FailureCount = 0;
            LastFailureCode = null;
        }

        internal static bool TrySample(out bool pressure)
        {
            pressure = false;
            double now = Time.realtimeSinceStartupAsDouble;
            if (pending != null)
            {
                if (!pending.IsCompleted)
                {
                    // Binder can't safely be cancelled. Keep the single worker
                    // across match resets and report a prolonged wait once.
                    if (!delayReported && now - sampleStartedAt >= RetryAfterFailureSeconds)
                        WarnDelay("pending", now);
                    return false;
                }
                PressureSample sample;
                try { sample = pending.GetAwaiter().GetResult(); }
                catch (Exception ex)
                {
                    sample = PressureSample.Unavailable("worker-" + ex.GetType().Name);
                }
                pending = null;
                if (discardPending)
                {
                    discardPending = false;
                    return false;
                }
                if (!sample.available) RecordFailure(sample.failure, now);
                // A result left over from a pause or an old district
                // retirement is too old to trigger another global reclaim.
                bool fresh = sample.available && now - sampleStartedAt <= PollSeconds;
                nextSampleAt = !sample.available ? now + RetryAfterFailureSeconds :
                    fresh ? sampleStartedAt + PollSeconds : now + PollSeconds;
                // An unknown observation cannot clear a still-recent signal.
                if (!fresh)
                {
                    if (sample.available && !delayReported) WarnDelay("stale", now);
                    return false;
                }
                pressure = sample.pressure;
                // Use the same clock as the freshness check. A delayed
                // coroutine or frame must not extend the eviction window.
                lastPressureAt = pressure ? sampleStartedAt : -1d;
                return true;
            }

            if (now < nextSampleAt) return false;
            try
            {
                // Unity owns the activity reference. Acquire it here and
                // access Android services only on the attached worker.
                AndroidJavaObject activity = UnityEngine.Android.AndroidApplication.currentActivity;
                if (activity != null)
                {
                    sampleStartedAt = now;
                    delayReported = false;
                    pending = AarisAndroidWorker.Run(activity, ReadPressure,
                        PressureSample.Unavailable("jni-attach"));
                    return false;
                }
                RecordFailure("activity-unavailable", now);
            }
            catch (Exception ex)
            {
                RecordFailure("activity-" + ex.GetType().Name, now);
            }
            nextSampleAt = now + RetryAfterFailureSeconds;
            return false;
        }

        private static void WarnDelay(string state, double now)
        {
            // A late reply or a paused game is not evidence of an API error.
            if (now < nextDelayWarningAt) return;
            nextDelayWarningAt = now + 60d;
            delayReported = true;
            Debug.LogWarning("Aaris Android memory sample " + state);
        }

        private static void RecordFailure(string code, double now)
        {
            if (FailureCount < int.MaxValue) FailureCount++;
            LastFailureCode = string.IsNullOrEmpty(code) ? "sample-unavailable" : code;
            // Failure retries remain bounded to 30 seconds, with at most one
            // warning per minute. The counters preserve every failed sample.
            if (now < nextFailureWarningAt) return;
            nextFailureWarningAt = now + 60f;
            Debug.LogWarning("Aaris Android memory sample unavailable: " + LastFailureCode);
        }

        private static PressureSample ReadPressure(AndroidJavaObject activity)
        {
            try
            {
                using (var activityManager = activity.Call<AndroidJavaObject>("getSystemService", "activity"))
                using (var memoryInfo = new AndroidJavaObject("android.app.ActivityManager$MemoryInfo"))
                {
                    if (activityManager == null)
                        return PressureSample.Unavailable("memory-service-unavailable");
                    activityManager.Call("getMemoryInfo", memoryInfo);
                    long available = memoryInfo.Get<long>("availMem");
                    long threshold = memoryInfo.Get<long>("threshold");
                    bool low = memoryInfo.Get<bool>("lowMemory");

                    if (!low && available <= 0L)
                        return PressureSample.Unavailable("invalid-available-memory");
                    // With a missing threshold the absolute floor can still
                    // prove pressure, but cannot establish recovery.
                    if (!low && (threshold < 0L ||
                        (threshold == 0L && available > MinimumSoftHeadroomBytes)))
                        return PressureSample.Unavailable("invalid-memory-threshold");
                    // Subtract nonnegative values instead of adding to a
                    // potentially malformed, near-Int64.MaxValue threshold.
                    bool nearThreshold = threshold >= 0L && available > 0L &&
                        available - threshold <= Math.Max(threshold / 2L, MinimumSoftHeadroomBytes);
                    return new PressureSample { available = true,
                        pressure = low || nearThreshold };
                }
            }
            catch (Exception ex)
            {
                return PressureSample.Unavailable("query-" + ex.GetType().Name);
            }
        }
#else
        internal static bool TrySample(out bool pressure)
        {
            pressure = false;
            return false;
        }
#endif
    }
}
