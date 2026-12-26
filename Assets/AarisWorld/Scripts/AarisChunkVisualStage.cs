using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;

namespace Aaris.MapReview
{
    // Authored detail roots start inactive. SceneManager can integrate the
    // passive scene while persistent physics and silhouettes cover the area.
    [DisallowMultipleComponent, DefaultExecutionOrder(-94)]
    public sealed class AarisChunkVisualStage : MonoBehaviour
    {
        [SerializeField] private GameObject[] visualRoots = new GameObject[0];

        private static readonly Dictionary<int, AarisChunkVisualStage> stages =
            new Dictionary<int, AarisChunkVisualStage>(16);
        private static readonly ProfilerMarker activation = new ProfilerMarker("Aaris.Streaming.ActivateVisual");
        private static readonly ProfilerMarker retirement = new ProfilerMarker("Aaris.Streaming.RetireVisual");
        private HashSet<string> readyVisuals;
        private struct VisualInfo
        {
            internal string name;
            internal Vector3 position;
            internal bool hasPosition;
        }
        private VisualInfo[] visuals;
        private Vector3 focus;
        private bool hasFocus, retiring, insideLoadMargin;
        private float dueAt;
        private int activeRoots, sceneHandle, retireIndex;
#if UNITY_ANDROID && !UNITY_EDITOR
        // Streamer retirement runs before stage activation. Count actual
        // nearby activations so missed frames never spend an arrival turn.
        private static uint requiredActivations;
        private uint activationsAtRetirement;
#endif

        internal bool Ready => activeRoots == visualRoots.Length && !retiring;
        internal bool IsRetiring => retiring;
        // Sticky for this scene instance. A hold can start and end between
        // streamer polls, before the owner samples first readiness.
        internal bool ActivationInterrupted { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            stages.Clear();
#if UNITY_ANDROID && !UNITY_EDITOR
            requiredActivations = 0;
#endif
        }

        internal static bool TryGet(int handle, out AarisChunkVisualStage stage)
        {
            return stages.TryGetValue(handle, out stage) && stage != null;
        }

        private void Awake()
        {
            sceneHandle = gameObject.scene.handle;
            readyVisuals = new HashSet<string>(visualRoots.Length, System.StringComparer.Ordinal);
            // Authored stage names identify the persistent fallback. Retain
            // each name after its first budgeted activation, so retirement
            // and re-entry do not allocate another native name string. Leave
            // inactive roots lazy to avoid a scene-integration name-read burst.
            visuals = new VisualInfo[visualRoots.Length];
            for (int i = 0; i < visualRoots.Length; i++)
            {
                GameObject root = visualRoots[i];
                if (root == null)
                {
                    // A missing authoring reference must leave its proxy visible.
                    activeRoots++;
                }
                else if (root.activeSelf)
                {
                    visuals[i].name = root.name;
                    activeRoots++;
                    readyVisuals.Add(visuals[i].name);
                }
            }
            stages.Add(sceneHandle, this);
            AarisChunkFallbackVisibility.RegisterStagedScene(sceneHandle, readyVisuals);
            dueAt = Time.unscaledTime + 0.65f;
        }

        internal void SetFocus(Vector3 position, bool required)
        {
            focus = position;
            hasFocus = true;
            insideLoadMargin = required;
            retiring = false;
            if (required) dueAt = Mathf.Min(dueAt, Time.unscaledTime + 0.12f);
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private static bool ArrivalInProgress()
        {
            // Only inspect the other resident stages, never the world manifest.
            // An old, partially activated district can run Update first and
            // consume every VisualIn opening even after a new district loads.
            if (stages.Count < 2 || !AarisMobileStreamingFrameGate.PaceOptionalWork) return false;
            foreach (var pair in stages)
            {
                var stage = pair.Value;
                if (stage != null && stage.insideLoadMargin && !stage.retiring &&
                    !stage.Ready && stage.isActiveAndEnabled) return true;
            }
            return false;
        }
#endif

        private void Update()
        {
            if (retiring || activeRoots >= visualRoots.Length) return;

            // A prefetch may have started before the slowdown. Its 650 ms
            // deadline must not promote distant cosmetic roots to urgent work.
            // Keep active visuals and the matching proxies until entry or recovery.
#if UNITY_ANDROID && !UNITY_EDITOR
            if (hasFocus && !insideLoadMargin &&
                (AarisMobileStreamingFrameGate.DistrictPrefetchHeld ||
                 AarisMobileStreamingFrameGate.ViewChanging ||
                 AarisAndroidThermalGovernor.SuspendSpeculativePrefetch ||
                 AarisAndroidMemoryPressure.RecentPressure || ArrivalInProgress()))
            {
                ActivationInterrupted = true;
                return;
            }
#endif
            var work = AarisMobileStreamingFrameGate.Work.VisualIn;
            if (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, Time.unscaledTime >= dueAt))
                return;
            long startedAt = AarisMobileStreamingFrameGate.Timestamp();
            int next = -1;
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < visualRoots.Length; i++)
            {
                GameObject root = visualRoots[i];
                if (root == null) continue;
                if (!hasFocus)
                {
                    if (root.activeSelf) continue;
                    next = i;
                    break;
                }
                // District LOD roots are stationary for this scene's lifetime.
                // Read each pose lazily on admitted work, never during Awake.
                // Re-rank against the live focus even after cancelled retirement.
                ref VisualInfo visual = ref visuals[i];
                if (!visual.hasPosition)
                {
                    visual.position = root.transform.position;
                    visual.hasPosition = true;
                }
                Vector3 delta = visual.position - focus;
                float planarSquared = delta.x * delta.x + delta.z * delta.z;
                if (planarSquared < nearest && !root.activeSelf)
                {
                    nearest = planarSquared;
                    next = i;
                }
            }
            if (next >= 0)
            {
                SetVisual(next, true);
#if UNITY_ANDROID && !UNITY_EDITOR
                if (insideLoadMargin) requiredActivations++;
#endif
            }
            else activeRoots = visualRoots.Length; // All surviving roots are already active.
            AarisMobileStreamingFrameGate.RecordMeasuredWork(work, startedAt);
        }

        // Stop building as soon as the streamer's latest position excludes
        // this cell. Do not spend a slot or touch an active root yet: another
        // district may need the next several frames. SetFocus cancels this.
        internal void BeginRetirement()
        {
            if (retiring) return;
            retiring = true;
            retireIndex = visualRoots.Length - 1;
#if UNITY_ANDROID && !UNITY_EDITOR
            activationsAtRetirement = requiredActivations;
#endif
        }

        // Only the selected retirement advances; cover each root first.
        internal bool PrepareForUnload()
        {
            BeginRetirement();
#if UNITY_ANDROID && !UNITY_EDITOR
            // Let the nearest arriving building use the first available
            // slot, then interleave teardown. Memory pressure, disabled
            // arrivals and unpaced devices retain the ordinary unload path.
            if (activationsAtRetirement == requiredActivations &&
                !AarisAndroidMemoryPressure.RecentPressure && ArrivalInProgress())
                return false;
#endif
            while (retireIndex >= 0)
            {
                GameObject root = visualRoots[retireIndex];
                if (root != null && root.activeSelf)
                {
                    var work = AarisMobileStreamingFrameGate.Work.VisualOut;
                    if (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, true)) return false;
                    long startedAt = AarisMobileStreamingFrameGate.Timestamp();
                    SetVisual(retireIndex--, false);
#if UNITY_ANDROID && !UNITY_EDITOR
                    activationsAtRetirement = requiredActivations;
#endif
                    AarisMobileStreamingFrameGate.RecordMeasuredWork(work, startedAt);
                    return false;
                }
                retireIndex--;
            }
            return true;
        }

        private void SetVisual(int index, bool visible)
        {
            using ((visible ? activation : retirement).Auto())
            {
                GameObject root = visualRoots[index];
                string visualName = visuals[index].name;
                if (visualName == null)
                    visuals[index].name = visualName = root.name;
                if (!visible)
                {
                    AarisChunkFallbackVisibility.SetStagedVisual(sceneHandle, visualName, false);
                    root.SetActive(false);
                    activeRoots--;
                }
                else
                {
                    root.SetActive(true);
                    AarisChunkFallbackVisibility.SetStagedVisual(sceneHandle, visualName, true);
                    activeRoots++;
                }
            }
        }

        private void OnDestroy()
        {
            stages.Remove(sceneHandle);
            AarisChunkFallbackVisibility.UnregisterStagedScene(sceneHandle);
        }
    }
}
