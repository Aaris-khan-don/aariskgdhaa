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
#if UNITY_ANDROID && !UNITY_EDITOR
        private const float PollSeconds = 5f;
        private const float RetryAfterFailureSeconds = 30f;
        private const long MinimumSoftHeadroomBytes = 128L * 1024L * 1024L;
        private static Task<bool?> pending;
        private static float sampleStartedAt, nextSampleAt, lastPressureAt = -1f;

        internal static bool RecentPressure =>
            lastPressureAt >= 0f && Time.unscaledTime - lastPressureAt <= PollSeconds * 2f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            pending = null;
            sampleStartedAt = nextSampleAt = 0f;
            lastPressureAt = -1f;
        }

        internal static bool TrySample(out bool pressure)
        {
            pressure = false;
            float now = Time.unscaledTime;
            if (pending != null)
            {
                if (!pending.IsCompleted) return false;
                bool? sample = null;
                try { sample = pending.GetAwaiter().GetResult(); }
                catch (Exception) { }
                pending = null;
                // A result left over from a pause or an old district
                // retirement is too old to trigger another global reclaim.
                bool fresh = sample.HasValue && now - sampleStartedAt <= PollSeconds;
                nextSampleAt = sample.HasValue ? sampleStartedAt + PollSeconds :
                    now + RetryAfterFailureSeconds;
                pressure = fresh && sample.Value;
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
            }
            catch (Exception) { }
            nextSampleAt = now + RetryAfterFailureSeconds;
            lastPressureAt = -1f;
            return true;
        }

        private static bool? ReadPressure(AndroidJavaObject activity)
        {
            bool attached = false;
            try
            {
                if (AndroidJNI.AttachCurrentThread() < 0) return null;
                attached = true;
                using (var activityManager = activity.Call<AndroidJavaObject>("getSystemService", "activity"))
                using (var memoryInfo = new AndroidJavaObject("android.app.ActivityManager$MemoryInfo"))
                {
                    if (activityManager == null) return null;
                    activityManager.Call("getMemoryInfo", memoryInfo);
                    long available = memoryInfo.Get<long>("availMem");
                    long threshold = memoryInfo.Get<long>("threshold");
                    bool low = memoryInfo.Get<bool>("lowMemory");

                    long softHeadroom = threshold > 0L
                        ? threshold + Math.Max(threshold / 2L, MinimumSoftHeadroomBytes)
                        : 0L;
                    return low || (available > 0L && softHeadroom > 0L && available <= softHeadroom);
                }
            }
            catch (Exception) { return null; }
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
