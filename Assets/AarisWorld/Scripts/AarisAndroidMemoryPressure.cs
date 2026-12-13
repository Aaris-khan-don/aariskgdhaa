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
        private static float sampleStartedAt, nextSampleAt, lastPressureAt = -1f;
        private static float nextFailureWarningAt;

        internal static bool RecentPressure =>
            lastPressureAt >= 0f && Time.unscaledTime - lastPressureAt <= PollSeconds * 2f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            pending = null;
            sampleStartedAt = nextSampleAt = 0f;
            lastPressureAt = -1f;
            nextFailureWarningAt = 0f;
            FailureCount = 0;
            LastFailureCode = null;
        }

        internal static bool TrySample(out bool pressure)
        {
            pressure = false;
            float now = Time.unscaledTime;
            if (pending != null)
            {
                if (!pending.IsCompleted) return false;
                PressureSample sample;
                try { sample = pending.GetAwaiter().GetResult(); }
                catch (Exception ex)
                {
                    sample = PressureSample.Unavailable("worker-" + ex.GetType().Name);
                }
                pending = null;
                if (!sample.available) RecordFailure(sample.failure, now);
                // A result left over from a pause or an old district
                // retirement is too old to trigger another global reclaim.
                bool fresh = sample.available && now - sampleStartedAt <= PollSeconds;
                nextSampleAt = sample.available ? sampleStartedAt + PollSeconds :
                    now + RetryAfterFailureSeconds;
                pressure = fresh && sample.pressure;
                lastPressureAt = pressure ? now : -1f;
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
                    pending = Task.Run(() => ReadPressure(activity));
                    return false;
                }
                RecordFailure("activity-unavailable", now);
            }
            catch (Exception ex)
            {
                RecordFailure("activity-" + ex.GetType().Name, now);
            }
            nextSampleAt = now + RetryAfterFailureSeconds;
            lastPressureAt = -1f;
            return true;
        }

        private static void RecordFailure(string code, float now)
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
            bool attached = false;
            try
            {
                if (AndroidJNI.AttachCurrentThread() < 0)
                    return PressureSample.Unavailable("jni-attach");
                attached = true;
                using (var activityManager = activity.Call<AndroidJavaObject>("getSystemService", "activity"))
                using (var memoryInfo = new AndroidJavaObject("android.app.ActivityManager$MemoryInfo"))
                {
                    if (activityManager == null)
                        return PressureSample.Unavailable("memory-service-unavailable");
                    activityManager.Call("getMemoryInfo", memoryInfo);
                    long available = memoryInfo.Get<long>("availMem");
                    long threshold = memoryInfo.Get<long>("threshold");
                    bool low = memoryInfo.Get<bool>("lowMemory");

                    long softHeadroom = threshold > 0L
                        ? threshold + Math.Max(threshold / 2L, MinimumSoftHeadroomBytes)
                        : 0L;
                    return new PressureSample { available = true,
                        pressure = low || (available > 0L && softHeadroom > 0L && available <= softHeadroom) };
                }
            }
            catch (Exception ex)
            {
                return PressureSample.Unavailable("query-" + ex.GetType().Name);
            }
            finally
            {
                if (attached) AndroidJNI.DetachCurrentThread();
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
