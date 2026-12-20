using System;
using System.Collections;
using System.Threading.Tasks;
using UnityEngine;

namespace Aaris.MapReview
{
    /// <summary>
    /// Android PowerManager thermal telemetry for optional, ahead-of-player
    /// streaming only. It never reduces texture/mesh fidelity, visible range,
    /// collisions, player controls or authoritative near-player loads.
    /// Queries are infrequent and only after the first rendered scene.
    /// Unsupported OEM implementations fail OPEN to the existing scheduler.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class AarisAndroidThermalGovernor : MonoBehaviour
    {
        internal static int ThermalStatus { get; private set; } = -1;
        // -1 = unsupported/unobserved. 1.0 predicts severe thermal pressure.
        internal static float ForecastThermalHeadroom { get; private set; } = -1f;
        internal static bool SuspendSpeculativePrefetch { get; private set; }
        internal static bool ModerateThermalPressure =>
            ThermalStatus >= 2 || ForecastThermalHeadroom >= 0.95f;

#if UNITY_ANDROID && !UNITY_EDITOR
        // Android PowerManager.THERMAL_STATUS_MODERATE = 2;
        // THERMAL_STATUS_SEVERE = 3. Only severe pressure stops speculative work.
        // Three *consecutive* cool samples avoid rapid load/unload oscillation.
        private const int SevereStatus = 3;
        private const int CoolRecoverySamples = 3;
        private const float SampleIntervalSeconds = 5f;
        // Android recommends headroom no more than once per ten seconds;
        // one call per three OS-status polls gives a 15-second interval.
        private const int HeadroomPollPeriod = 3;
        private static AarisAndroidThermalGovernor active;
        private AndroidJavaObject powerManager;
        private int coolSamples, statusPolls, unavailableForecasts;
        private double nextForecastRetry;
        private bool supportsHeadroom;
        // Keep the single-flight fence even if a scene is destroyed with
        // a slow Binder request outstanding. Only the originating poll publishes.
        private static Task<ThermalReading> pending;

        private struct ThermalReading
        {
            internal int status;
            internal float? headroom;
            internal bool missingForecastApi;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            active = null;
            ThermalStatus = -1;
            ForecastThermalHeadroom = -1f;
            SuspendSpeculativePrefetch = false;
        }

        private void OnEnable()
        {
            if (active != null && active != this)
            {
                enabled = false;
                return;
            }
            active = this;
            StartCoroutine(Poll());
        }

        private IEnumerator Poll()
        {
            // No Java class lookup, binder call or extra work on the opening frame.
            var delay = new WaitForSecondsRealtime(SampleIntervalSeconds);
            yield return delay;
            if (pending != null)
            {
                while (!pending.IsCompleted) yield return null;
                // A previous owner went away before consuming its result.
                // Observe any fault and discard the old match's telemetry.
                _ = pending.Exception;
                pending = null;
            }
            if (!InitializePowerManager()) yield break;
            while (isActiveAndEnabled)
            {
                double started = Time.realtimeSinceStartupAsDouble;
                if (!SampleThermalStatus()) yield break;
                while (!pending.IsCompleted) yield return null;
                if (active != this || !isActiveAndEnabled) yield break;
                if (!PublishCompletedSample(started)) yield break;
                yield return delay;
            }
        }

        private bool InitializePowerManager()
        {
            try
            {
                using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                {
                    int sdk = version.GetStatic<int>("SDK_INT");
                    if (sdk < 29)
                    {
                        enabled = false;
                        return false;
                    }
                    supportsHeadroom = sdk >= 30;
                }
                using (var unity = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = unity.GetStatic<AndroidJavaObject>("currentActivity"))
                {
                    if (activity == null) throw new InvalidOperationException("no-activity");
                    powerManager = activity.Call<AndroidJavaObject>("getSystemService", "power");
                    if (powerManager == null) throw new InvalidOperationException("no-power-manager");
                }
                return true;
            }
            catch (Exception ex)
            {
                DisableUnsupported(ex);
                return false;
            }
        }

        // PowerManager queries can wait for Android's thermal service. Keep a
        // single outstanding request and publish it only from this coroutine.
        // The worker owns a separate JNI reference so scene teardown never
        // has to wait for a Binder reply or invalidate its receiver.
        private bool SampleThermalStatus()
        {
            try
            {
                bool forecast = supportsHeadroom && statusPolls++ % HeadroomPollPeriod == 0 &&
                    Time.realtimeSinceStartupAsDouble >= nextForecastRetry;
                pending = AarisAndroidWorker.Run(powerManager,
                    receiver => ReadThermalStatus(receiver, forecast), new ThermalReading { status = -1 });
                return true;
            }
            catch (Exception ex)
            {
                DisableUnsupported(ex);
                return false;
            }
        }

        private static ThermalReading ReadThermalStatus(AndroidJavaObject powerManager, bool forecast)
        {
            var reading = new ThermalReading {
                status = powerManager.Call<int>("getCurrentThermalStatus")
            };
            if (!forecast) return reading;
            try
            {
                float headroom = powerManager.Call<float>("getThermalHeadroom", 15);
                reading.headroom = float.IsNaN(headroom) || float.IsInfinity(headroom) ||
                    headroom < 0f ? -1f : headroom;
            }
            catch (AndroidJavaException)
            {
                // Status remains useful on OEMs missing headroom.
                reading.missingForecastApi = true;
                reading.headroom = -1f;
            }
            return reading;
        }

        private bool PublishCompletedSample(double started)
        {
            try
            {
                // A completed task can still hold a pre-pause reading. It
                // must not release a hot phone's existing prefetch limit.
                ThermalReading reading = pending.GetAwaiter().GetResult();
                if (reading.missingForecastApi)
                {
                    supportsHeadroom = false;
                    ForecastThermalHeadroom = -1f;
                }
                if (Time.realtimeSinceStartupAsDouble - started >= SampleIntervalSeconds)
                {
                    coolSamples = 0;
                    return true;
                }
                if (reading.headroom.HasValue && !reading.missingForecastApi)
                {
                    // One unavailable forecast must not clear a recent warning.
                    // Fall back to status alone if unavailability persists.
                    float value = reading.headroom.Value;
                    if (value >= 0f)
                    {
                        ForecastThermalHeadroom = value;
                        unavailableForecasts = 0;
                    }
                    else
                    {
                        if (++unavailableForecasts > 1 || ForecastThermalHeadroom < 0.95f)
                            ForecastThermalHeadroom = -1f;
                        if (unavailableForecasts >= 3)
                        {
                            nextForecastRetry = started + 60d;
                            unavailableForecasts = 0;
                        }
                    }
                }
                ObserveStatus(reading.status);
                return true;
            }
            catch (Exception ex)
            {
                DisableUnsupported(ex);
                return false;
            }
            finally { pending = null; }
        }

        private void ObserveStatus(int status)
        {
            if (status < 0 || status > 6)
            {
                coolSamples = 0;
                if (ForecastThermalHeadroom >= 1f) SuspendSpeculativePrefetch = true;
                return;
            }
            ThermalStatus = status;
            if (status >= SevereStatus || ForecastThermalHeadroom >= 1f)
            {
                SuspendSpeculativePrefetch = true;
                coolSamples = 0;
                return;
            }
            if (status >= 2 || ForecastThermalHeadroom >= 0.95f)
            {
                // MODERATE/forecast warning retains one speculative cell.
                // No actual-position scene or game mechanic is deferred.
                coolSamples = 0;
                return;
            }
            if (SuspendSpeculativePrefetch &&
                ++coolSamples >= CoolRecoverySamples)
            {
                SuspendSpeculativePrefetch = false;
                coolSamples = 0;
            }
        }

        private void DisableUnsupported(Exception ex)
        {
            // One bounded warning, no exception/retry storm every frame.
            Debug.LogWarning("AARIS_THERMAL_UNAVAILABLE: " + ex.GetType().Name);
            enabled = false;
            ThermalStatus = -1;
            ForecastThermalHeadroom = -1f;
            SuspendSpeculativePrefetch = false;
        }

        private void OnDisable()
        {
            StopAllCoroutines();
            Release();
        }

        private void OnDestroy() => Release();

        private void Release()
        {
            coolSamples = statusPolls = unavailableForecasts = 0;
            nextForecastRetry = 0d;
            if (powerManager != null)
            {
                powerManager.Dispose();
                powerManager = null;
            }
            if (active == this)
            {
                active = null;
                ThermalStatus = -1;
                ForecastThermalHeadroom = -1f;
                SuspendSpeculativePrefetch = false;
            }
        }
#endif
    }
}
