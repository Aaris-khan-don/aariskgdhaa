using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview
{
    /// <summary>
    /// Opt-in additive scene streaming for artist-authored world cells.
    /// Does nothing until attached to a persistent bootstrap scene and supplied
    /// with scenes that already exist in the build profile. It never changes
    /// terrain, materials, distant silhouettes, trees or collision parameters.
    /// Keep distant silhouette proxies in the bootstrap scene, not in chunks.
    /// </summary>
    // Run after the nearby-collider update and before the optional model
    // streamers, so required district transitions get the free slot first.
    [DisallowMultipleComponent, DefaultExecutionOrder(-95)]
    public sealed class AarisAdditiveChunkStreamer : MonoBehaviour
    {
        [Serializable]
        public sealed class Chunk
        {
            public string scenePath;
            public Vector2 center;
            public Vector2 halfExtents = new Vector2(128f, 128f);
        }

        [SerializeField] private Transform player;
        [SerializeField] private Chunk[] chunks = new Chunk[0];
        [SerializeField, Min(0f)] private float loadMargin = 90f;
        [SerializeField, Min(0f)] private float unloadMargin = 170f;
        [SerializeField, Min(0f)] private float lookaheadSeconds = 1.25f;
        // Scene IO latency differs sharply between a warm and cold Android
        // launch. Predict detail arrival from observed load time, but cap
        // speculative reach and never change the actual-position unload rule.
        [SerializeField, Min(0f)] private float maxLoadAwareLeadSeconds = 3.5f;
        [SerializeField, Min(1f)] private float maxPredictedSpeed = 35f;
        [SerializeField, Min(1f)] private float teleportRejectSpeed = 90f;
        [SerializeField, Min(0.05f)] private float pollSeconds = 0.25f;
        [SerializeField, Min(0f)] private float transitionCooldownSeconds = 0.25f;
        // Only speculative, not currently needed, scenes are capped on budget Android.
        // The near/visible authored cells and their bootstrap silhouette proxies stay intact.
        [SerializeField, Min(0f)] private int maxSpeculativeResidentCells = 2;

        private struct State
        {
            internal bool valid;
            internal bool externallyOwned;
            internal bool loadedByThisStreamer;
            internal int ownedHandle;
            internal float readyTailSeconds;
            internal float retryAt;
            internal float retryDelay;
#if UNITY_ANDROID && !UNITY_EDITOR
            internal bool prefetchedForTravel;
            internal float travelKeepUntil;
#endif
#if UNITY_6000_0_OR_NEWER
            internal AarisChunkVisualStage stage;
            internal float readinessStartedAt;
#endif
        }

        private State[] states;
        private AarisChunkSpatialIndex spatialIndex;
        // Build a large world index over multiple quiet frames. Until the last
        // cell is indexed, the original full scan remains authoritative.
        private int nextSpatialBuildIndex;
        private bool spatialReady;
        private float observedLoadSeconds, observedLoadTailSeconds, inFlightStartedAt;
        private AsyncOperation inFlight;
        private int inFlightCell = -1;
        private bool inFlightLoad;
#if UNITY_ANDROID && !UNITY_EDITOR
        // SceneManager operations consume native scene integration/retirement
        // even across different streamer components. One globally shared
        // in-flight operation prevents simultaneous additive scene transitions.
        // No GameObjects, art, terrain, resolution or collider ranges change.
        private static AsyncOperation sharedSceneOperation;
        private static bool sharedSceneIsLoad;
        private static int sharedSceneCompletionFrame = -1;
        private const float CameraWarmHoldSeconds = 1f;
        private const float TravelWarmHoldSeconds = 1f;
        private const float PrefetchRetentionBuffer = 20f;
        private const float RequiredTransitionRetrySeconds = 0.05f;
        private bool requiredTransitionPending;
        private int cameraWarmCell = -1;
        private int yieldingPrefetchCell = -1;
        private float cameraWarmKeepUntil;
#if UNITY_6000_0_OR_NEWER
        private AarisOfflineDrop offlineDrop;
#endif
#endif
        private bool previousSampleValid;
        private AarisThirdPersonPlayer playerMotor;
        private Camera previousViewCamera;
        private Vector3 previousViewForward;
        private float previousViewAt;
        private bool lastViewSteady;
        private Vector2 sampledVelocity;
        private float nextMovementSampleAt;
        // Round-robin check of one resident scene per poll; other scene
        // managers can retire an authored cell after this streamer loaded it.
        // Sparse resident roster: the cold, nonresident world costs O(1) to
        // reconcile, rather than scanning every authored cell each poll.
        // Slot + 1 uses zero as the untracked sentinel (no HashSet/GC).
        private int[] trackedResidentIndices, trackedResidentSlots;
        private int trackedResidentCount, nextReconcileIndex;
        private Vector3 previousSample;
        private float previousSampleAt, nextPollAt, nextTransitionAt;

        private void Awake()
        {
            if (chunks == null || chunks.Length == 0) return;
            if (player != null) playerMotor = player.GetComponent<AarisThirdPersonPlayer>();
            states = new State[chunks.Length];
            trackedResidentIndices = new int[chunks.Length];
            trackedResidentSlots = new int[chunks.Length];
            // Small authored pilots retain the original trivial scan.
            // For a genuine partitioned world, query only cells whose bounds
            // touch the player's actual unload boundary. Never skip a cell
            // because its *predicted* position fell outside the index.
            if (chunks.Length >= 32)
                spatialIndex = new AarisChunkSpatialIndex(chunks.Length);
            string hostPath = gameObject.scene.path;
            // A large authored partition can contain thousands of cells.
            // Preserve the old zero-allocation tiny-scene path, but avoid the
            // quadratic duplicate scan during cold boot of large manifests.
            // Record even invalid earlier cells: the original scan considered
            // all preceding scene paths when rejecting duplicates.
            HashSet<string> seenPaths = chunks.Length >= 16
                ? new HashSet<string>(chunks.Length, StringComparer.Ordinal)
                : null;
            for (int i = 0; i < chunks.Length; i++)
            {
                Chunk cell = chunks[i];
                bool duplicateInIndex = cell != null && seenPaths != null &&
                                        !seenPaths.Add(cell.scenePath);
                if (cell == null || string.IsNullOrEmpty(cell.scenePath) ||
                    cell.scenePath == hostPath ||
                    cell.halfExtents.x <= 0f || cell.halfExtents.y <= 0f ||
                    float.IsNaN(cell.center.x) || float.IsNaN(cell.center.y) ||
                    float.IsInfinity(cell.center.x) || float.IsInfinity(cell.center.y) ||
                    float.IsNaN(cell.halfExtents.x) || float.IsNaN(cell.halfExtents.y) ||
                    float.IsInfinity(cell.halfExtents.x) || float.IsInfinity(cell.halfExtents.y) ||
                    !IsBuiltScenePath(cell.scenePath))
                {
                    Debug.LogWarning("AARIS_CHUNK_INVALID: chunk must be a separate built scene");
                    continue;
                }
                bool duplicate = duplicateInIndex;
                if (seenPaths == null)
                {
                    for (int j = 0; j < i; j++)
                        if (chunks[j] != null && chunks[j].scenePath == cell.scenePath)
                        { duplicate = true; break; }
                }
                if (duplicate)
                {
                    Debug.LogWarning("AARIS_CHUNK_DUPLICATE: " + cell.scenePath);
                    continue;
                }
                states[i].valid = true;
                Scene preloaded = SceneManager.GetSceneByPath(cell.scenePath);
                states[i].externallyOwned = preloaded.IsValid() && preloaded.isLoaded;
                if (states[i].externallyOwned) TrackResident(i);
            }
        }

        private static bool IsBuiltScenePath(string path)
        {
            // Load accepts shorthand, but residency and ownership are keyed
            // by exact path. Reject aliases (including the host) at startup.
            int index = SceneUtility.GetBuildIndexByScenePath(path);
            return index >= 0 && SceneUtility.GetScenePathByBuildIndex(index) == path;
        }

        private void OnEnable()
        {
            nextPollAt = 0f;
            nextMovementSampleAt = 0f;
            previousSampleValid = false;
            sampledVelocity = default(Vector2);
            previousViewCamera = null;
            lastViewSteady = false;
            nextReconcileIndex = 0;
            // Keep ownership and pending operations. Their completion may
            // have gone unobserved while disabled, so discard only timing.
            inFlightStartedAt = -1f;
#if UNITY_6000_0_OR_NEWER
            for (int slot = 0; slot < trackedResidentCount; slot++)
                states[trackedResidentIndices[slot]].readinessStartedAt = -1f;
#endif
        }

        private void Update()
        {
            if (states == null || player == null) return;
            float now = Time.unscaledTime;
            SampleMovement(now);
            if (inFlight != null)
            {
                if (!inFlight.isDone) return;
                // Observe completion on a different rendered frame: don't
                // start a second scene integration/retirement on that frame.
                int finished = inFlightCell;
                Scene scene = SceneManager.GetSceneByPath(chunks[finished].scenePath);
                bool resident = scene.IsValid() && scene.isLoaded;
                if (inFlightLoad)
                {
                    if (resident)
                    {
                        states[finished].loadedByThisStreamer = true;
                        states[finished].ownedHandle = scene.handle;
                        states[finished].retryAt = states[finished].retryDelay = 0f;
                        TrackResident(finished);
                        bool staged = false;
#if UNITY_6000_0_OR_NEWER
                        if (AarisChunkVisualStage.TryGet(scene.handle, out AarisChunkVisualStage stage))
                        {
                            states[finished].stage = stage;
                            Chunk loaded = chunks[finished];
                            Vector3 focus = player.position;
                            float distance = AarisChunkStreamingPolicy.OutsideDistanceSquared(
                                focus.x, focus.z, loaded.center.x, loaded.center.y,
                                loaded.halfExtents.x, loaded.halfExtents.y);
                            // The observer may have left during IO. Avoid
                            // activating buildings throughout the cooldown
                            // just to put their proxies back next poll.
                            float retention = Mathf.Max(unloadMargin, loadMargin + 1f);
                            bool outside = distance > retention * retention;
                            states[finished].readinessStartedAt = outside ? -1f : inFlightStartedAt;
                            if (outside) stage.BeginRetirement();
                            else stage.SetFocus(focus, distance <= loadMargin * loadMargin);
                            staged = true;
                        }
#endif
                        if (!staged && inFlightStartedAt >= 0f)
                            ObserveReadiness(finished, now - inFlightStartedAt);
                    }
                    else
                    {
                        // isDone only tells us that the request ended. Leave
                        // the slot free for other cells until the next retry.
                        ForgetResident(finished, resetRetry: false);
                        DelayRetry(finished);
                    }
                }
                else if (resident && scene.handle == states[finished].ownedHandle)
                {
                    // The same district is still live. Keep its stage and
                    // re-evaluate the player's position before another unload.
                    DelayRetry(finished);
                }
                else
                {
#if UNITY_ANDROID && !UNITY_EDITOR
                    bool retiredOwnedScene = states[finished].loadedByThisStreamer;
#endif
                    ReleaseOwnership(finished, resident);
#if UNITY_ANDROID && !UNITY_EDITOR
                    // Scene retirement itself does not unload regular assets.
                    // Notify the memory governor only after a scene this
                    // streamer actually owned has completed retirement.
                    if (retiredOwnedScene)
                        AarisMobileStreamingFrameGate.NotifyAdditiveSceneRetired();
#endif
                }
#if UNITY_ANDROID && !UNITY_EDITOR
                // Native renderer/physics integration and scene retirement can finish
                // on this frame. Keep later optional builders from stacking onto it.
                if (inFlightLoad && resident)
                {
                    if (finished == cameraWarmCell)
                        cameraWarmKeepUntil = now + CameraWarmHoldSeconds;
                    if (states[finished].prefetchedForTravel)
                        states[finished].travelKeepUntil = now + TravelWarmHoldSeconds;
                }
                if (ReferenceEquals(sharedSceneOperation, inFlight))
                    FinishSharedOperation();
#endif
                inFlight = null;
                inFlightCell = -1;
                nextTransitionAt = now + transitionCooldownSeconds;
                return;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            // Another chunk manager may be loading or retiring a scene.
            // Observe its completion without native work in the same frame.
            // The owning streamer still reconciles its own in-flight state.
            if (sharedSceneOperation != null)
            {
                if (sharedSceneOperation.isDone)
                    FinishSharedOperation();
                return;
            }
            if (sharedSceneCompletionFrame == Time.frameCount) return;
#endif
#if UNITY_ANDROID && !UNITY_EDITOR
            // A 50 ms retry can repeatedly skip the only free frame in a pan.
            // Re-scan current priorities on that opening, without caching a
            // cell or bypassing cooldown, native fences or measured admission.
            if (requiredTransitionPending && AarisMobileStreamingFrameGate.DistrictTurnOpening)
                nextPollAt = now;
#endif
            // Index warmup shares the native-work admission slot. Doing it
            // before a due poll would make this streamer deny its own urgent
            // load on every warmup frame. Build between polls instead; until
            // complete, the full scan still finds every required nearby cell.
            if (now < nextPollAt)
            {
                BuildSpatialIndexSlice();
                return;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            requiredTransitionPending = false;
#endif
            if (now < nextTransitionAt)
            {
                // Wake at the end of the native cooldown. A check just
                // before it expires must not add another full polling gap.
                nextPollAt = nextTransitionAt;
                return;
            }
            nextPollAt = now + Mathf.Max(0.05f, pollSeconds);
            int verifiedOwner = ReconcileOneLoadedChunk();

#if UNITY_ANDROID && !UNITY_EDITOR
            bool deferSpeculative = AarisAndroidThermalGovernor.SuspendSpeculativePrefetch;
            deferSpeculative |= AarisMobileStreamingFrameGate.DistrictPrefetchHeld;
#if UNITY_6000_0_OR_NEWER
            bool memoryPressure = AarisAndroidMemoryPressure.RecentPressure;
            deferSpeculative |= memoryPressure;
            if (offlineDrop == null) offlineDrop = player.GetComponent<AarisOfflineDrop>();
            if (offlineDrop != null)
            {
                // During aircraft creation the player is still at the saved
                // walking spawn. Its position cannot predict a district load.
                if (offlineDrop.WaitingForAircraftVisual)
                {
                    nextPollAt = now + RequiredTransitionRetrySeconds;
                    return;
                }
                deferSpeculative |= offlineDrop.ShouldDeferGroundLoot;
            }
#else
            const bool memoryPressure = false;
#endif
#endif

            Vector3 current = player.position;
            bool steadyView = TryGetSteadyView(now, out Vector3 viewPosition,
                out Vector2 viewDirection, out float viewSlope);
            float loadTail = Mathf.Max(observedLoadSeconds * 1.35f, observedLoadTailSeconds);
            float leadSeconds = Mathf.Max(lookaheadSeconds, Math.Min(maxLoadAwareLeadSeconds,
                loadTail + pollSeconds + transitionCooldownSeconds));
            // IO completion and admission retries can offset polling from
            // movement samples. Use fresh travel after the policy's minimum
            // interval so a stop or reversal cannot warm the old route.
            float age = now - previousSampleAt;
            float vx = sampledVelocity.x, vz = sampledVelocity.y;
            if (age >= 0.05f)
                AarisChunkStreamingPolicy.SampleVelocity(current.x, current.z,
                    previousSample.x, previousSample.z, age, maxPredictedSpeed,
                    teleportRejectSpeed, out vx, out vz);
            float stepX = vx * leadSeconds, stepZ = vz * leadSeconds;
            // Even a shorter interval can contain a teleport.
            float travelLimit = teleportRejectSpeed * age;
            float sinceX = current.x - previousSample.x, sinceZ = current.z - previousSample.z;
            if (!(sinceX * sinceX + sinceZ * sinceZ <= travelLimit * travelLimit))
                stepX = stepZ = 0f;

            float entrySquared = loadMargin * loadMargin;
            float exitMargin = Mathf.Max(unloadMargin, loadMargin + 1f);
            float exitSquared = exitMargin * exitMargin;
            int loadCell = -1, unloadCell = -1;
            int viewCell = -1;
            int speculativeResidentCount = 0;
#if UNITY_ANDROID && !UNITY_EDITOR
#if UNITY_6000_0_OR_NEWER
            AarisChunkVisualStage returningPrefetchStage = null;
#endif
            bool cameraWarmCanYield = false;
            bool retiringCameraPrefetch = false;
            bool constrainedDevice = AarisMobileStreamingFrameGate.IsConstrainedDevice();
            int staleTravelCell = -1;
            float farthestStaleTravel = -1f;
            float warmRetentionMargin = loadMargin + PrefetchRetentionBuffer;
            float warmRetentionSquared = warmRetentionMargin * warmRetentionMargin;
#endif
            bool loadIsUrgent = false;
            float nearestLoad = float.MaxValue, farthestUnload = -1f;
            float nearestView = float.MaxValue;
            // Residency retirement is a sparse pass, including distant owned
            // cells that are OUTSIDE any near-player query. This is essential:
            // querying only near bins for unload would leak memory on traversal.
            for (int slot = 0; slot < trackedResidentCount; slot++)
            {
                int i = trackedResidentIndices[slot];
                if (!states[i].valid || states[i].externallyOwned ||
                    !states[i].loadedByThisStreamer) continue;
                Chunk cell = chunks[i];
                float distance = AarisChunkStreamingPolicy.OutsideDistanceSquared(
                    current.x, current.z, cell.center.x, cell.center.y,
                    cell.halfExtents.x, cell.halfExtents.y);
#if UNITY_6000_0_OR_NEWER
                AarisChunkVisualStage stage = states[i].stage;
                if (stage != null)
                {
                    if (stage.Ready && states[i].readinessStartedAt >= 0f)
                    {
                        // A pressure hold is not load latency. Counting it would
                        // extend predictive loading just as the device recovers.
                        if (!stage.ActivationInterrupted)
                            ObserveReadiness(i, now - states[i].readinessStartedAt);
                        states[i].readinessStartedAt = -1f;
                    }
                    bool refreshFocus = distance <= exitSquared;
                    if (!refreshFocus)
                    {
                        // A later return can resume this stage. Time spent away
                        // is not scene IO or uninterrupted activation latency.
                        states[i].readinessStartedAt = -1f;
                        stage.BeginRetirement();
                    }
#if UNITY_ANDROID && !UNITY_EDITOR
                    // Resume interrupted retirement unless this poll still needs the slot.
                    if (refreshFocus && i == yieldingPrefetchCell && stage.IsRetiring && distance > entrySquared)
                    {
                        returningPrefetchStage = stage;
                        refreshFocus = false;
                    }
#endif
                    if (refreshFocus)
                    {
                        bool required = distance <= entrySquared;
                        stage.SetFocus(current, required);
#if UNITY_ANDROID && !UNITY_EDITOR
                        // An in-flight neighbour fences all staged activation.
                        // Finish nearby roots before borrowing that slot for
                        // lookahead. Actual entries and distant unloads still run.
                        if (required && !stage.Ready && stage.isActiveAndEnabled &&
                            AarisMobileStreamingFrameGate.PaceOptionalWork)
                            deferSpeculative = true;
#endif
                    }
                }
#endif
                // Even beyond the exit margin, a scene awaiting an unload
                // retry still uses memory and may own the single camera slot.
                if (distance > entrySquared) speculativeResidentCount++;
#if UNITY_ANDROID && !UNITY_EDITOR
                if (i == cameraWarmCell)
                {
                    // Once it has served as required detail it gets the same
                    // retention as every other district the player visited.
                    if (distance <= entrySquared) cameraWarmCell = -1;
                    else if (distance <= exitSquared)
                    {
                        bool keepWarm = distance <= warmRetentionSquared ||
                            !steadyView || CameraWarmMayBeVisible(cell, viewPosition, viewDirection, viewSlope);
                        if (keepWarm) cameraWarmKeepUntil = now + CameraWarmHoldSeconds;
                        else cameraWarmCanYield = now >= cameraWarmKeepUntil && now >= states[i].retryAt;
                    }
                }
                if (states[i].prefetchedForTravel)
                {
                    if (distance <= entrySquared) states[i].prefetchedForTravel = false;
                    else if (distance <= exitSquared)
                    {
                        if (distance <= warmRetentionSquared ||
                            !float.IsPositiveInfinity(AarisChunkStreamingPolicy.FirstApproach(
                                current.x, current.z, stepX, stepZ,
                                cell.center.x, cell.center.y, cell.halfExtents.x,
                                cell.halfExtents.y, loadMargin)))
                            states[i].travelKeepUntil = now + TravelWarmHoldSeconds;
                        else if (now >= states[i].travelKeepUntil && now >= states[i].retryAt &&
                                 (distance > farthestStaleTravel ||
                                  (distance == farthestStaleTravel && i < staleTravelCell)))
                        {
                            staleTravelCell = i;
                            farthestStaleTravel = distance;
                        }
                    }
                }
#endif
                if (distance > exitSquared && now >= states[i].retryAt &&
                    (distance > farthestUnload ||
                     (distance == farthestUnload && i < unloadCell)))
                { unloadCell = i; farthestUnload = distance; }
            }

            // Warm the view only when no other optional detail is resident.
            // Leave the other slot for movement.
            bool considerView = steadyView && maxSpeculativeResidentCells >= 2 &&
                                speculativeResidentCount == 0;
            float prefetchSlope = Mathf.Min(0.60f, viewSlope);
            float viewEntrySquared = exitSquared;
#if UNITY_ANDROID && !UNITY_EDITOR
            // A held view used to reload detail immediately after crossing
            // back over the retirement edge. Reserve the outer quarter of
            // the band (at most 20 m) for retention and predicted travel.
            // This only affects camera-only admission, never the unload test.
            if (considerView && constrainedDevice)
            {
                float viewEntry = exitMargin - Mathf.Min(PrefetchRetentionBuffer,
                    (exitMargin - loadMargin) * .25f);
                viewEntrySquared = viewEntry * viewEntry;
            }
            // On slow frames reserve the remaining speculative slot for
            // travel. Camera pans alone must not queue a new district.
            considerView &= !AarisAndroidThermalGovernor.ModerateThermalPressure &&
                            !AarisMobileStreamingFrameGate.LimitViewPrefetch &&
                            !AarisMobileStreamingFrameGate.ViewChanging && !deferSpeculative;
#endif
            // The original load condition ALWAYS required the *actual* player
            // to be inside exitMargin, even when prefetch projected farther.
            // Thus one current-position broad-phase query cannot omit a load.
            // Invalid/extreme query bounds fail open to the original full scan.
            int nearby = spatialReady
                ? spatialIndex.Query(current.x, current.z, exitMargin) : -1;
            int count = nearby >= 0 ? nearby : chunks.Length;
#if UNITY_ANDROID && !UNITY_EDITOR && UNITY_6000_0_OR_NEWER
            // Crossing a district in the plane never predicts a stop, even
            // on a fast phone. After ejection healthy devices can load ahead.
            // Keep the high-altitude hold under pressure until the 200 m
            // approach. Existing scenes still finish and retire normally.
            if (offlineDrop != null && offlineDrop.ShouldDeferDistrictDetail &&
                (offlineDrop.IsRidingAircraft || constrainedDevice || memoryPressure ||
                 AarisMobileStreamingFrameGate.DistrictPrefetchHeld ||
                 AarisAndroidThermalGovernor.ModerateThermalPressure))
                count = 0;
#endif
            for (int ordinal = 0; ordinal < count; ordinal++)
            {
                int i = nearby >= 0 ? spatialIndex.CandidateAt(ordinal) : ordinal;
                if (!states[i].valid || states[i].externallyOwned ||
                    states[i].loadedByThisStreamer || now < states[i].retryAt) continue;
                Chunk cell = chunks[i];
                float distance = AarisChunkStreamingPolicy.OutsideDistanceSquared(
                    current.x, current.z, cell.center.x, cell.center.y,
                    cell.halfExtents.x, cell.halfExtents.y);
                if (distance > exitSquared) continue;
                bool urgent = distance <= entrySquared;
                float priority = urgent ? distance : AarisChunkStreamingPolicy.FirstApproach(
                    current.x, current.z, stepX, stepZ,
                    cell.center.x, cell.center.y, cell.halfExtents.x, cell.halfExtents.y, loadMargin);
                if (float.IsPositiveInfinity(priority))
                {
                    if (considerView && distance <= viewEntrySquared && (distance < nearestView ||
                        (distance == nearestView && i < viewCell)) &&
                        AarisChunkStreamingPolicy.IntersectsViewCone(viewPosition.x, viewPosition.z,
                            viewDirection.x, viewDirection.y, prefetchSlope,
                            cell.center.x, cell.center.y, cell.halfExtents.x, cell.halfExtents.y))
                    {
                        viewCell = i;
                        nearestView = distance;
                    }
                    continue;
                }
                // Route work ranks by slack to the measured readiness tail.
                // Required detail retains closest-first precedence.
                if (!urgent)
                    priority = priority * leadSeconds -
                        Mathf.Max(loadTail, states[i].readyTailSeconds);
                if (loadCell < 0 || (urgent && !loadIsUrgent) ||
                    (urgent == loadIsUrgent && (priority < nearestLoad ||
                    (priority == nearestLoad && i < loadCell))))
                {
                    nearestLoad = priority;
                    loadCell = i;
                    loadIsUrgent = urgent;
                }
            }
            // View-only work always yields to actual position or predicted movement.
            if (loadCell < 0) loadCell = viewCell;
#if UNITY_ANDROID && !UNITY_EDITOR
            int speculativeLimit = constrainedDevice
                ? maxSpeculativeResidentCells : int.MaxValue;
            if (AarisAndroidThermalGovernor.ModerateThermalPressure ||
                AarisMobileStreamingFrameGate.LimitViewPrefetch)
                speculativeLimit = Math.Min(speculativeLimit, 1);
            bool speculativeLoadBlocked = !loadIsUrgent &&
                (deferSpeculative || speculativeResidentCount >= speculativeLimit);
            // A stale, offscreen view can yield to memory pressure without a
            // new load. Otherwise only make room for a blocked travel request.
            // Never recycle a cell the route still crosses.
            if (cameraWarmCanYield && unloadCell < 0 && !loadIsUrgent &&
                (memoryPressure || (loadCell >= 0 && loadCell != viewCell && speculativeLoadBlocked &&
                    speculativeResidentCount == speculativeLimit && !deferSpeculative)))
            {
                Chunk warm = chunks[cameraWarmCell];
                if (float.IsPositiveInfinity(AarisChunkStreamingPolicy.FirstApproach(
                    current.x, current.z, stepX, stepZ,
                    warm.center.x, warm.center.y, warm.halfExtents.x, warm.halfExtents.y, loadMargin)))
                {
                    unloadCell = cameraWarmCell;
                    retiringCameraPrefetch = true;
                }
            }
            bool retiringTravelPrefetch = staleTravelCell >= 0 && unloadCell < 0 && !loadIsUrgent &&
                (memoryPressure || (loadCell >= 0 && loadCell != viewCell &&
                    speculativeLoadBlocked && !deferSpeculative));
            if (retiringTravelPrefetch) unloadCell = staleTravelCell;

            // Only one in-band retirement may advance per poll. A turn back toward
            // its district cancels the retirement and restores any retired roots.
            int nextYieldingCell = retiringCameraPrefetch || retiringTravelPrefetch ? unloadCell : -1;
#if UNITY_6000_0_OR_NEWER
            if (returningPrefetchStage != null && yieldingPrefetchCell != unloadCell)
                returningPrefetchStage.SetFocus(current, false);
#endif
            yieldingPrefetchCell = nextYieldingCell;
#endif
            // One integration operation in flight across the *entire* world.
            // Essential visible cells win over memory retirement; distant
            // proxy scenery lives in the persistent scene during transitions.
            // Retire a distant owned cell before a merely speculative
            // prefetch. Otherwise rapid traversal can stack old resident
            // scenes with new predicted ones and spike Android RAM. Cells
            // needed at the player's actual position always load first.
            if (unloadCell >= 0 && (loadCell < 0 || !loadIsUrgent))
            {
                // Selection is synchronous and does not toggle roots. Reuse
                // only this poll's exact owner. StartOperation still verifies
                // the handle after any stage callbacks and before dispatch.
                if (unloadCell != verifiedOwner && !NeedsTransition(unloadCell, false)) return;
#if UNITY_6000_0_OR_NEWER
                // In-band prefetch retirement can also interrupt activation.
                states[unloadCell].readinessStartedAt = -1f;
                AarisChunkVisualStage stage = states[unloadCell].stage;
                if (stage != null && !stage.PrepareForUnload())
                {
                    nextPollAt = now;
                    // Retirement retries every frame. If its heavier step was
                    // denied, a cheap index slice may still fit; if it ran,
                    // the shared gate rejects a second job in this frame.
                    BuildSpatialIndexSlice();
                    return;
                }
#endif
#if UNITY_ANDROID && !UNITY_EDITOR
                bool optionalRetirement = (retiringCameraPrefetch || retiringTravelPrefetch) && !memoryPressure;
                bool admitted = optionalRetirement
                    ? AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild()
                    : AarisMobileStreamingFrameGate.TryClaimSceneRetirement();
                if (!admitted)
                {
                    if (!optionalRetirement)
                    {
                        requiredTransitionPending = true;
                        nextPollAt = now + RequiredTransitionRetrySeconds;
                    }
                    return;
                }
                AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
#endif
                StartOperation(unloadCell, false);
            }
            else if (loadCell >= 0)
            {
                if (!NeedsTransition(loadCell, true)) return;
#if UNITY_ANDROID && !UNITY_EDITOR
                if (speculativeLoadBlocked) return;
                // Real-position entry must not inherit the thermal
                // *speculative* delay. It still claims the global native slot
                // and honours essential import, physics and teardown fences.
                if (loadIsUrgent)
                {
                    if (!AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad())
                    {
                        // Re-evaluate spatial relevance soon after an import or
                        // physics fence, instead of waiting a full travel poll.
                        requiredTransitionPending = true;
                        nextPollAt = now + RequiredTransitionRetrySeconds;
                        return;
                    }
                }
                else
                {
#if UNITY_6000_0_OR_NEWER
                    if (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                        AarisMobileStreamingFrameGate.Work.SceneLoad,
                        loadCell != viewCell && nearestLoad <= pollSeconds)) return;
#else
                    if (!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild()) return;
#endif
                }
#endif
                StartOperation(loadCell, true);
#if UNITY_ANDROID && !UNITY_EDITOR
                if (inFlight != null && !loadIsUrgent)
                {
                    if (loadCell == viewCell) cameraWarmCell = loadCell;
                    else states[loadCell].prefetchedForTravel = true;
                }
#endif
            }
            // An idle poll can advance the index too, after required loads and
            // retirements have had first refusal on this frame's work budget.
            if (inFlight == null) BuildSpatialIndexSlice();
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        // The owner may be disabled or run after a peer. The first observer
        // protects the actual integration frame, exactly once.
        private static void FinishSharedOperation()
        {
            sharedSceneOperation = null;
            sharedSceneCompletionFrame = Time.frameCount;
            if (sharedSceneIsLoad)
                AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
            else
                AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
        }

        private bool CameraWarmMayBeVisible(Chunk cell, Vector3 position, Vector2 direction, float slope)
        {
            // Enclose the perspective frustum's horizontal projection even
            // when the camera tilts. A steep view can project behind the
            // planar forward axis; keep its candidate rather than guessing.
            float vertical = slope / previousViewCamera.aspect;
            float radius = Mathf.Sqrt(slope * slope + vertical * vertical);
            float rise = Mathf.Max(Math.Abs(previousViewForward.y), Math.Abs(previousViewCamera.transform.forward.y));
            float forward = Mathf.Sqrt(1f - rise * rise) - rise * radius;
            return !(forward > 0f) || AarisChunkStreamingPolicy.IntersectsViewCone(
                position.x, position.z, direction.x, direction.y, radius / forward,
                cell.center.x, cell.center.y, cell.halfExtents.x, cell.halfExtents.y);
        }
#endif

        private void SampleMovement(float now)
        {
            if (now < nextMovementSampleAt) return;
            nextMovementSampleAt = now + Mathf.Max(0.05f, pollSeconds);
            // Read-only sampling continues during native IO. Keep a recent
            // velocity instead of confusing a slow load with an app resume.
            Vector3 position = player.position;
            if (previousSampleValid)
                AarisChunkStreamingPolicy.SampleVelocity(position.x, position.z,
                    previousSample.x, previousSample.z, now - previousSampleAt,
                    maxPredictedSpeed, teleportRejectSpeed, out sampledVelocity.x, out sampledVelocity.y);
            previousSample = position;
            previousSampleAt = now;
            previousSampleValid = true;
        }

        private bool TryGetSteadyView(float now, out Vector3 position,
            out Vector2 direction, out float slope)
        {
            position = default(Vector3);
            direction = default(Vector2);
            slope = 0f;
            Camera view = playerMotor != null && !playerMotor.IsInAir ? playerMotor.AimCamera : null;
            if (view == null || !view.isActiveAndEnabled || view.orthographic)
            {
                previousViewCamera = null;
                lastViewSteady = false;
                return false;
            }
            Transform lens = view.transform;
            Vector3 forward = lens.forward;
            float elapsed = now - previousViewAt;
            // One normal polling interval with the same camera and a steady
            // heading prevents a fast pan or a resume from warming a district.
            // Retirement can take one frame per root. Short retries must
            // neither erase a confirmed heading nor count as a fresh sample.
            // Keep the original baseline so many small pans still accumulate.
            bool aligned = view == previousViewCamera && elapsed >= 0f && elapsed <= 1.5f &&
                           Vector3.Dot(forward, previousViewForward) >= 0.97f;
            if (!aligned || elapsed >= 0.05f)
            {
                lastViewSteady = aligned;
                previousViewCamera = view;
                previousViewForward = forward;
                previousViewAt = now;
            }
            float planarLength = forward.x * forward.x + forward.z * forward.z;
            if (!lastViewSteady || !(planarLength >= 0.36f)) return false;
            float invLength = 1f / Mathf.Sqrt(planarLength);
            direction = new Vector2(forward.x * invLength, forward.z * invLength);
            position = lens.position;
            // Protect the whole visible width for retirement. Admission uses
            // a narrower central sector so it can only warm one spare cell.
            slope = Mathf.Tan(view.fieldOfView * 0.5f * Mathf.Deg2Rad) * view.aspect;
            return slope > 0f && !float.IsInfinity(slope);
        }

        private void BuildSpatialIndexSlice()
        {
            if (spatialReady || spatialIndex == null) return;
#if UNITY_6000_0_OR_NEWER
#if UNITY_ANDROID && !UNITY_EDITOR
            if (AarisMobileStreamingFrameGate.PaceOptionalWork &&
                !AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.Index))
                return;
#endif
            long startedAt = AarisMobileStreamingFrameGate.Timestamp();
#endif
            // The fixed slice remains bounded even when a frame has surplus time.
            const int MaxCellsPerRenderedFrame = 24;
            int end = Math.Min(chunks.Length,
                nextSpatialBuildIndex + MaxCellsPerRenderedFrame);
            for (int i = nextSpatialBuildIndex; i < end; i++)
            {
                if (!states[i].valid) continue;
                Chunk cell = chunks[i];
                spatialIndex.Add(i, cell.center.x, cell.center.y,
                    cell.halfExtents.x, cell.halfExtents.y);
            }
            nextSpatialBuildIndex = end;
            spatialReady = end == chunks.Length;
#if UNITY_6000_0_OR_NEWER
            AarisMobileStreamingFrameGate.RecordMeasuredWork(AarisMobileStreamingFrameGate.Work.Index, startedAt);
#endif
        }

        private void ObserveReadiness(int index, float seconds)
        {
            if (seconds < 0.01f || seconds >= 20f) return;
            observedLoadSeconds = observedLoadSeconds <= 0f
                ? seconds : observedLoadSeconds * 0.7f + seconds * 0.3f;
            observedLoadTailSeconds = Mathf.Max(observedLoadTailSeconds * 0.90f, seconds);
            states[index].readyTailSeconds = Mathf.Max(states[index].readyTailSeconds * 0.90f, seconds);
        }

        // Track only loaded/external cells, not all authored cells. The
        // roster is allocated once in Awake and uses swap-remove without GC.
        private void TrackResident(int index)
        {
            if (trackedResidentSlots[index] != 0) return;
            trackedResidentIndices[trackedResidentCount] = index;
            trackedResidentSlots[index] = ++trackedResidentCount;
        }

        private void ForgetResident(int index, bool resetRetry = true)
        {
            if (resetRetry) states[index].retryAt = states[index].retryDelay = 0f;
            states[index].externallyOwned = states[index].loadedByThisStreamer = false;
            states[index].ownedHandle = 0;
#if UNITY_6000_0_OR_NEWER
            states[index].stage = null;
            states[index].readinessStartedAt = -1f;
#endif
#if UNITY_ANDROID && !UNITY_EDITOR
            if (index == cameraWarmCell) cameraWarmCell = -1;
            if (index == yieldingPrefetchCell) yieldingPrefetchCell = -1;
            states[index].prefetchedForTravel = false;
            states[index].travelKeepUntil = 0f;
#endif
            int slot = trackedResidentSlots[index] - 1;
            if (slot < 0) return;
            int last = trackedResidentIndices[--trackedResidentCount];
            trackedResidentIndices[slot] = last;
            trackedResidentSlots[last] = slot + 1;
            trackedResidentSlots[index] = 0;
            // Deleting the just-checked slot swaps a new index into it.
            // Revisit that slot on the next poll rather than skipping it.
            if (slot < nextReconcileIndex) nextReconcileIndex--;
            if (nextReconcileIndex >= trackedResidentCount) nextReconcileIndex = 0;
        }

        // Another manager may retire a scene we previously owned. Recheck
        // exactly one resident scene per poll, including externally owned
        // cells, so it can reload immediately when the player is nearby.
        // With zero resident chunks this is O(1), even for huge world grids.
        private int ReconcileOneLoadedChunk()
        {
            if (trackedResidentCount == 0) return -1;
            if (nextReconcileIndex >= trackedResidentCount) nextReconcileIndex = 0;
            int index = trackedResidentIndices[nextReconcileIndex++];
            if (nextReconcileIndex >= trackedResidentCount) nextReconcileIndex = 0;
            if (!states[index].valid)
            {
                ForgetResident(index);
                return -1;
            }
            Scene scene = SceneManager.GetSceneByPath(chunks[index].scenePath);
            if (!scene.IsValid() || !scene.isLoaded)
                ForgetResident(index);
            else if (states[index].loadedByThisStreamer)
            {
                if (states[index].ownedHandle == scene.handle) return index;
                ReleaseOwnership(index, true);
            }
            return -1;
        }

        private void ReleaseOwnership(int index, bool replacementLoaded)
        {
            ForgetResident(index);
            if (!replacementLoaded) return;
            // Another loader may have replaced the scene under the same path.
            // Do not retire its objects using the previous owner's stage.
            states[index].externallyOwned = true;
            TrackResident(index);
        }

        // Recheck the selected cell before spending a frame slot or hiding
        // roots. All calls through dispatch are synchronous on the main thread.
        private bool NeedsTransition(int index, bool load)
        {
            Scene existing = SceneManager.GetSceneByPath(chunks[index].scenePath);
            if (load)
            {
                if (!existing.IsValid()) return true;
                if (existing.isLoaded)
                {
                    if (states[index].loadedByThisStreamer &&
                        existing.handle == states[index].ownedHandle) return false;
                    ReleaseOwnership(index, true);
                }
                else states[index].retryAt = Time.unscaledTime + Mathf.Max(.05f, pollSeconds);
                return false;
            }
            bool resident = existing.IsValid() && existing.isLoaded;
            if (resident && states[index].loadedByThisStreamer &&
                existing.handle == states[index].ownedHandle) return true;
            ReleaseOwnership(index, resident);
            return false;
        }

        private void DelayRetry(int index, Exception error = null)
        {
            ref State state = ref states[index];
            if (state.retryDelay == 0f)
                Debug.LogWarning("AARIS_CHUNK_OPERATION_UNAVAILABLE: " + chunks[index].scenePath +
                    (error == null ? "" : " " + error.Message));
            state.retryDelay = state.retryDelay == 0f ? .5f : Mathf.Min(8f, state.retryDelay * 2f);
            state.retryAt = Time.unscaledTime + state.retryDelay;
        }

        private void StartOperation(int index, bool load)
        {
            string path = chunks[index].scenePath;
            Scene ownedScene = default(Scene);
            if (!load)
            {
                ownedScene = SceneManager.GetSceneByPath(path);
                bool resident = ownedScene.IsValid() && ownedScene.isLoaded;
                if (!resident || !states[index].loadedByThisStreamer ||
                    ownedScene.handle != states[index].ownedHandle)
                {
                    ReleaseOwnership(index, resident);
                    return;
                }
            }
#if UNITY_6000_0_OR_NEWER
            long startedAt = AarisMobileStreamingFrameGate.Timestamp();
#endif
            AsyncOperation operation;
            Exception failure = null;
            try
            {
                operation = load
                    ? SceneManager.LoadSceneAsync(path, LoadSceneMode.Additive)
                    : SceneManager.UnloadSceneAsync(ownedScene);
            }
            catch (Exception ex)
            {
                operation = null;
                failure = ex;
            }
            finally
            {
#if UNITY_6000_0_OR_NEWER
                // SceneManager can spend synchronous main-thread time even
                // when it throws or refuses the asynchronous operation.
                AarisMobileStreamingFrameGate.RecordMeasuredWork(
                    load ? AarisMobileStreamingFrameGate.Work.SceneLoad :
                    AarisMobileStreamingFrameGate.Work.SceneUnload, startedAt);
#endif
            }
            if (operation == null)
            {
                // Keep retry bookkeeping and logging outside the native sample.
                DelayRetry(index, failure);
                return;
            }

            // Publish ownership before optional priority tuning or telemetry.
            // Clear the failure streak only on confirmed scene state.
            inFlight = operation;
            inFlightStartedAt = Time.unscaledTime;
            inFlightCell = index;
            inFlightLoad = load;
#if UNITY_ANDROID && !UNITY_EDITOR
            sharedSceneIsLoad = load;
            sharedSceneOperation = operation;
            AarisMobileStreamingFrameGate.TrackAdditiveSceneOperation(operation);
#endif
            try { operation.priority = -1; }
            catch (Exception ex)
            {
                Debug.LogWarning("AARIS_CHUNK_PRIORITY_UNAVAILABLE: " + path + " " + ex.Message);
            }
        }
    }
}
