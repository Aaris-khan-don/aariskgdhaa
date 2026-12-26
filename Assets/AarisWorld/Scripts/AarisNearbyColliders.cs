using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Unity.Profiling;

namespace Aaris.MapReview
{
    // Keep exact authored shapes. Terrain height/tree collisions and the player are never gated.
    [DisallowMultipleComponent, DefaultExecutionOrder(-250)]
    public sealed partial class AarisNearbyColliders : MonoBehaviour
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private static readonly ProfilerMarker k_ColliderGridIndex =
            new ProfilerMarker("Aaris.Startup.ColliderGridItem");
#endif
        [SerializeField] private Transform target;
        [SerializeField] private Collider[] obstacles;
        [SerializeField] private float activationDistance = 55;
        [SerializeField] private float cellSize = 32;
        private Bounds[] worldBounds;
        private Bounds[] localBoxBounds;
        private Matrix4x4[] worldToBox;
        private AarisArchitecturalCover[] architecturalCover;
        // Only supported static authored shapes are gated by the spatial grid.
        // Other collider types must remain enabled across disable/enable cycles.
        private bool[] streamed, disabledByStreaming;
        private bool restoredOnDisable;
        private Coroutine deferredDeactivation;
        private Coroutine deferredIndexBuild;
        private int indexCursor;
        private bool indexReady;
        private readonly Dictionary<long, List<int>> cells = new Dictionary<long, List<int>>(AarisSpatialCellComparer.Instance);
        // A single unexpectedly huge imported MeshCollider must not make one
        // Android indexing frame expand millions of cell entries. Large
        // authored shapes stay physical and are queried by their cached bounds.
        private readonly List<int> oversizedIndices = new List<int>(8);
        // Ordinary Android movement must never disable a whole settlement's
        // distant MeshColliders in one frame. Enabling nearby cover stays
        // immediate; the old distant solids retire in small native batches.
        private readonly List<int> pendingColliderRelease = new List<int>(64);
        private bool[] colliderReleaseQueued;
        private Coroutine deferredColliderRelease;
        private int colliderReleaseCursor;
        private const int AndroidReleaseUpdatesPerFrame = 12;
        private const double AndroidReleaseFrameBudgetSeconds = 0.001;
        private const int AndroidReleaseClockCheckInterval = 4;
        private const int MaxCellsPerCollider = 64;
        // Queries are usually vehicle/AI-sized. A corrupt or enormous
        // footprint must not iterate millions of grid coordinates on the
        // Android main thread. Large probes scan the bounded authored array.
        private const int MaxCellsPerProbe = 64;
        private List<int> active, nextActive;
        private int[] visited, wanted, probeVisited;
        private int query, probeQuery;
        private Vector3 lastPosition;
        private float nextCheck;
        private AarisOfflineDrop drop;
        private float nextDropRefresh;
        // While the player is high above every streamed structure, sweeping
        // a ground-only XZ ring wakes and retires unrelated house colliders.
        // Cache the ceiling during indexing, including runtime architecture;
        // terrain/tree physics and independently pinned supports stay live.
        private float highestStreamedObstacleY = float.NegativeInfinity;
        private const float AirborneColliderClearance = 80f;
        private bool deferredAirborneRefresh;
        // Player-only collider residency is insufficient: a real car can
        // remain alive to 160m while the player has already left a bridge's
        // 61m release range. Pin only small live-vehicle support/obstacle
        // footprints, not a second full player-sized physics radius.
        private const int VehiclePinCapacity = 44;
        private readonly List<Bounds> vehiclePhysicsPins = new List<Bounds>(VehiclePinCapacity);
        // Cache only exact footprints with no indexed solid. Native enable
        // state can change without a grid edit, so never cache a solid hit.
        private readonly Bounds?[] emptyVehiclePins = new Bounds?[VehiclePinCapacity];
        internal int VehicleSupportPinCount => vehiclePhysicsPins.Count;
#if UNITY_EDITOR
        internal int VehicleSupportGridPasses { get; private set; }
#endif
        internal int VehicleSupportRefreshCount { get; private set; }
        // Only entries added outside player and architectural coverage.
        private readonly List<int> vehicleOnly = new List<int>(32);
        internal int VehiclePinnedColliderCount => vehicleOnly.Count;
        // Keep an already-live collider for a few extra metres so tiny player
        // movements at the activation boundary do not churn physics broadphase.
        // Never use this margin to enable a previously unloaded collider early.
        private const float ColliderReleaseMargin = 6f;
        // A 55m activation radius is much wider than the player's 3m refresh
        // step. Avoid rescanning ~1.5k static author colliders every 2m.
        private const float RefreshTravelSquared = 9f;
        // Bound native collider state changes during Android cold start.
        private const int DeferredColliderUpdatesPerFrame = 24;
        // Native mesh metadata, bounds transforms and cell inserts are split
        // across Android frames, rather than concentrated in a single Awake.
        private const int AndroidIndexUpdatesPerFrame = 96;
        // Count budgets cannot reflect variable MeshCollider import cost.
        // Use a soft wall-clock budget too, checking only after small batches
        // to avoid paying for a native clock read on every indexed object.
        private const double AndroidIndexFrameBudgetSeconds = 0.002;
        private const int AndroidIndexClockCheckInterval = 8;
        private const double AndroidDeactivationBudgetSeconds = 0.0015;
        private const int AndroidDeactivationClockCheckInterval = 4;

        private void Awake()
        {
            if (target == null || obstacles == null) { enabled = false; return; }
            architecturalRegistrationOwner = this;
            worldBounds = new Bounds[obstacles.Length];
            localBoxBounds = new Bounds[obstacles.Length];
            worldToBox = new Matrix4x4[obstacles.Length];
            architecturalCover = new AarisArchitecturalCover[obstacles.Length];
            streamed = new bool[obstacles.Length];
            disabledByStreaming = new bool[obstacles.Length];
            visited = new int[obstacles.Length]; wanted = new int[obstacles.Length];
            probeVisited = new int[obstacles.Length];
            colliderReleaseQueued = new bool[obstacles.Length];
            active = new List<int>(obstacles.Length); nextActive = new List<int>(obstacles.Length);
            cellSize = Mathf.Max(32, cellSize);
            if (Application.platform == RuntimePlatform.Android)
            {
                // Keep the original solid world active until every collider
                // has been indexed. Never allow partial-grid streaming.
                BeginDeferredGridBuild();
                return;
            }
            for (int i = 0; i < obstacles.Length; i++)
                IndexCollider(i);
            FinishIndexBuild();
        }

        private void BeginDeferredGridBuild()
        {
            if (deferredIndexBuild != null) StopCoroutine(deferredIndexBuild);
            deferredIndexBuild = StartCoroutine(BuildGridAcrossFrames());
        }

        private IEnumerator BuildGridAcrossFrames()
        {
            // Don't compete with scene activation, player rig and URP state
            // during the first Android Awake. Untouched colliders stay solid.
            yield return null;
            AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
            int processed = 0;
            double frameStartedAt = Time.realtimeSinceStartupAsDouble;
            while (indexCursor < obstacles.Length)
            {
                IndexCollider(indexCursor);
                // Advance before yielding, so disable/re-enable cannot add
                // the same collider to the same cell more than once.
                indexCursor++;
                processed++;
                if (processed >= AndroidIndexUpdatesPerFrame ||
                    (processed % AndroidIndexClockCheckInterval == 0 &&
                     Time.realtimeSinceStartupAsDouble - frameStartedAt >=
                     AndroidIndexFrameBudgetSeconds))
                {
                    processed = 0;
                    yield return null;
                    AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
                    frameStartedAt = Time.realtimeSinceStartupAsDouble;
                }
            }
            // The final index batch may itself take the full soft budget.
            // Do not combine it with RefreshNow's native collider toggles
            // and the first deferred-deactivation batch in one frame.
            yield return null;
            deferredIndexBuild = null;
            FinishIndexBuild();
        }

        private void IndexCollider(int i)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using var profilerScope = k_ColliderGridIndex.Auto();
#endif
            Collider c = obstacles[i];
            if (c == null || !c.enabled) return;
            // Intentionally disabled authored colliders must stay off.
            // Collider.bounds is empty if its collider is disabled.
            Bounds local;
            if (c is MeshCollider mc && mc.sharedMesh != null)
            {
                local = mc.sharedMesh.bounds;
                IndexRivalPier(i, mc);
                if (architecturalCover != null) architecturalCover[i] = null;
                // Only authored static house metadata opts into precise distant
                // aperture tests. Cache the component and all inverse transforms
                // once; ordinary mesh cover retains its conservative behaviour.
                AarisArchitecturalCover cover = c.GetComponent<AarisArchitecturalCover>();
                if (cover != null && cover.PrepareCachedGeometry(
                    c.transform.worldToLocalMatrix, local))
                {
                    // Existing Editor fixtures may index without calling Awake.
                    if (architecturalCover == null)
                        architecturalCover = new AarisArchitecturalCover[obstacles.Length];
                    architecturalCover[i] = cover;
                    IndexArchitecturalMovement(i, c);
                }
            }
            else if (c is BoxCollider box)
            {
                local = new Bounds(box.center, box.size);
                localBoxBounds[i] = local;
                worldToBox[i] = box.transform.worldToLocalMatrix;
            }
            else { worldBounds[i] = c.bounds; return; }
            if (indexReady) Array.Clear(emptyVehiclePins, 0, emptyVehiclePins.Length);
            streamed[i] = true;
            Matrix4x4 m = c.transform.localToWorldMatrix;
            Vector3 e = local.extents;
            Vector3 x = m.MultiplyVector(new Vector3(e.x, 0, 0));
            Vector3 y = m.MultiplyVector(new Vector3(0, e.y, 0));
            Vector3 z = m.MultiplyVector(new Vector3(0, 0, e.z));
            Vector3 worldSize = 2 * new Vector3(Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
                Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y), Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z));
            worldBounds[i] = new Bounds(m.MultiplyPoint3x4(local.center), worldSize);
            Bounds bounds = worldBounds[i];
            Vector3 min = bounds.min, max = bounds.max;
            // Invalid or astronomically distant imports remain solid instead
            // of overflowing cell coordinates or silently losing collision.
            // The authored 2 km world is far inside this generous safe range.
            if (!Finite(min) || !Finite(max) ||
                Mathf.Abs(min.x) > 1000000f || Mathf.Abs(max.x) > 1000000f ||
                Mathf.Abs(min.z) > 1000000f || Mathf.Abs(max.z) > 1000000f)
            {
                streamed[i] = false;
                return;
            }
            highestStreamedObstacleY = Mathf.Max(highestStreamedObstacleY, max.y);
            int firstX = Cell(min.x), lastX = Cell(max.x);
            int firstZ = Cell(min.z), lastZ = Cell(max.z);
            long width = (long)lastX - firstX + 1;
            long depth = (long)lastZ - firstZ + 1;
            // The existing per-frame budget counts *colliders*, not grid
            // cells. Prevent a single huge collider from dominating a frame.
            // An overflow collider is still considered for activation, LOS
            // and placement via oversizedIndices in both query paths.
            if (width <= 0 || depth <= 0 ||
                width > MaxCellsPerCollider || depth > MaxCellsPerCollider ||
                width * depth > MaxCellsPerCollider)
            {
                oversizedIndices.Add(i);
                return;
            }
            // A long pier or building belongs to every intersected cell.
            // Long loop counters cannot wrap at int.MaxValue.
            for (long xCell = firstX; xCell <= lastX; xCell++)
                for (long zCell = firstZ; zCell <= lastZ; zCell++)
                {
                    long key = Key((int)xCell, (int)zCell);
                    if (!cells.TryGetValue(key, out List<int> entries))
                    { entries = new List<int>(); cells.Add(key, entries); }
                    entries.Add(i);
                }
        }

        private static bool Finite(Vector3 value)
        {
            return !float.IsNaN(value.x) && !float.IsInfinity(value.x) &&
                   !float.IsNaN(value.y) && !float.IsInfinity(value.y) &&
                   !float.IsNaN(value.z) && !float.IsInfinity(value.z);
        }

        private void FinishIndexBuild()
        {
            // Only a complete grid can gate physics and answer inactive
            // collider probes. Start live-player deactivation afterwards.
            indexReady = true;
            RegisterPendingArchitecture();
            RefreshNow();
            BeginDeferredDeactivation();
        }

        private void BeginDeferredDeactivation()
        {
            if (deferredDeactivation != null) StopCoroutine(deferredDeactivation);
            deferredDeactivation = StartCoroutine(DeactivateDistantAcrossFrames());
        }

        // Residency uses only XZ. Clamp against the cached world AABB in
        // managed code instead of crossing into Bounds.ClosestPoint per item.
        // Clamp the position before subtraction to preserve edge precision.
        private static void HorizontalOffset(Bounds bounds, Vector3 position, out float dx, out float dz)
        {
            Vector3 c = bounds.center, e = bounds.extents;
            dx = Mathf.Clamp(position.x, c.x - e.x, c.x + e.x) - position.x;
            dz = Mathf.Clamp(position.z, c.z - e.z, c.z + e.z) - position.z;
        }

        private IEnumerator DeactivateDistantAcrossFrames()
        {
            // A distant collider remains solid until its turn. We never
            // deactivate terrain, authored-off or unsupported collider types.
            int processed = 0;
            bool constrainTime = Application.platform == RuntimePlatform.Android;
            // FinishIndexBuild's RefreshNow has just synchronized live cover.
            // Avoid following that work with the first batch of native toggles
            // in the same Android render frame; Editor keeps its old cadence.
            if (constrainTime) yield return null;
            if (constrainTime)
                AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
            double frameStartedAt = constrainTime ? Time.realtimeSinceStartupAsDouble : 0d;
            // One native Transform read per coroutine slice. Unity resumes
            // coroutines on the main thread; no target movement can interleave
            // with individual collider checks inside this slice.
            Vector3 framePosition = target != null ? target.position : default(Vector3);
            float safeDistance = Mathf.Max(0f, activationDistance) +
                ColliderReleaseMargin;
            float safeDistanceSquared = safeDistance * safeDistance;
            for (int i = 0; i < obstacles.Length; i++)
            {
                if (target == null) { deferredDeactivation = null; yield break; }
                Collider c = obstacles[i];
                if (streamed[i] && c != null && c.enabled)
                {
                    // Recheck the *live* target; a teleport or moving player
                    // must retain all buildings within the 55m safety region.
                    float dx, dz;
                    HorizontalOffset(worldBounds[i], framePosition, out dx, out dz);
                    if (dx * dx + dz * dz > safeDistanceSquared &&
                        !IsVehicleSupportPinned(i))
                    {
                        disabledByStreaming[i] = true;
                        c.enabled = false;
                    }
                    else RetainForNextRefresh(i);
                }
                processed++;
                if (processed >= DeferredColliderUpdatesPerFrame ||
                    (constrainTime && processed % AndroidDeactivationClockCheckInterval == 0 &&
                     Time.realtimeSinceStartupAsDouble - frameStartedAt >=
                     AndroidDeactivationBudgetSeconds))
                {
                    processed = 0;
                    yield return null;
                    // A teleport/move between frames gets fresh coordinates
                    // before any collider in the next batch is disabled.
                    framePosition = target != null ? target.position : default(Vector3);
                    safeDistance = Mathf.Max(0f, activationDistance) +
                        ColliderReleaseMargin;
                    safeDistanceSquared = safeDistance * safeDistance;
                    if (constrainTime)
                        AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
                    if (constrainTime)
                        frameStartedAt = Time.realtimeSinceStartupAsDouble;
                }
            }
            deferredDeactivation = null;
        }

        private int Cell(float value) => Mathf.FloorToInt(value / cellSize);
        private static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;
        private void Start()
        {
            if (target != null) drop = target.GetComponent<AarisOfflineDrop>();
        }

        private void Update()
        {
            if (target == null)
            {
                // When the player disappears, stop streaming immediately.
                // OnDisable restores only the originally active colliders,
                // preventing distant structures from remaining non-solid.
                enabled = false;
                return;
            }
            if (!indexReady) return;
            // Scene-load bootstraps can attach the flight component AFTER
            // this streamer's Start. Retry no more than once per unscaled
            // second until present, then avoid repeated native lookups.
            if (drop == null && Time.unscaledTime >= nextDropRefresh)
            {
                nextDropRefresh = Time.unscaledTime + 1f;
                drop = target.GetComponent<AarisOfflineDrop>();
            }
            Vector3 current = target.position;
            // Altitude telemetry alone can miss a currently disabled roof.
            // The cached collider ceiling prevents a tall tower or a house
            // on raised terrain from being skipped. Even at the configured
            // 90 m/s dive limit, 80 m exceeds four capped 0.2 s movement steps.
            if (drop != null && (drop.IsRidingAircraft ||
                (drop.ShouldDeferDistrictDetail &&
                 current.y > highestStreamedObstacleY + AirborneColliderClearance)))
            {
                deferredAirborneRefresh = true;
                return;
            }
            // A vertical descent may not cross the 3 m XZ threshold and its
            // periodic deadline may still be in the future. Restore nearby
            // native solids on this early Update, before the drop motor moves.
            if (deferredAirborneRefresh)
            {
                deferredAirborneRefresh = false;
                RefreshNow(false);
                return;
            }
            // Refresh after three metres of movement (and at least every second).
            // Geometry stays active 55m away; 3m travel cannot leave a
            // player without nearby solid walls. Teleports call RefreshNow().
            // Only horizontal movement changes nearby X/Z collider cells.
            // Vertical jumps and falls still get the periodic 1 Hz safety poll.
            float dx = current.x - lastPosition.x;
            float dz = current.z - lastPosition.z;
            if (dx * dx + dz * dz >= RefreshTravelSquared ||
                Time.unscaledTime >= nextCheck) RefreshNow(false);
        }

        private void FixedUpdate()
        {
            if (!indexReady || target == null || worldBounds == null ||
                (AarisVehicleMotor.TrackedPhysicsResidentCount == 0 &&
                 vehiclePhysicsPins.Count == 0)) return;
            // Execution order -250 runs before the vehicle motor (-40) and
            // PhysX. A moving/reenabled car acquires its floor before its next
            // simulation step, even when the player has not moved at all.
            if (!AarisVehicleMotor.CollectPhysicsResidencyBounds(vehiclePhysicsPins))
                return;
            VehicleSupportRefreshCount++;
            if (CanExtendVehicleSupport())
                IncludeVehicleSupport(active);
            else
                RefreshWithVehicleBounds(false);
        }

        private bool CanExtendVehicleSupport()
        {
            if (query == 0 || deferredAirborneRefresh || vehiclePhysicsPins.Count == 0 ||
                Time.unscaledTime >= nextCheck) return false;
            Vector3 current = target.position;
            float dx = current.x - lastPosition.x, dz = current.z - lastPosition.z;
            if (dx * dx + dz * dz >= RefreshTravelSquared) return false;

            // A rolling car can add a floor without rebuilding the player's
            // entire active set. As soon as an old pin loses support, use the
            // normal refresh to reconcile ownership and queue safe releases.
            for (int p = 0; p < vehicleOnly.Count; p++)
            {
                int i = vehicleOnly[p];
                if (wanted[i] != query || !IsVehicleSupportPinned(i)) return false;
            }
            return true;
        }

        private bool IsVehicleSupportPinned(int index)
        {
            if (IsArchitecturalSupportPinned(index)) return true;
            Bounds bounds = worldBounds[index];
            for (int i = 0; i < vehiclePhysicsPins.Count; i++)
                if (bounds.Intersects(vehiclePhysicsPins[i])) return true;
            return false;
        }

        private void IncludeVehicleSupport(List<int> destination)
        {
            for (int p = 0; p < vehiclePhysicsPins.Count; p++)
            {
                Bounds pin = vehiclePhysicsPins[p];
                if (p < emptyVehiclePins.Length && emptyVehiclePins[p].HasValue &&
                    emptyVehiclePins[p].Value.Equals(pin)) continue;
                bool intersects = false;
#if UNITY_EDITOR
                VehicleSupportGridPasses++;
#endif
                Vector3 min = pin.min, max = pin.max;
                if (!Finite(min) || !Finite(max)) continue;
                int firstX = Cell(min.x), lastX = Cell(max.x);
                int firstZ = Cell(min.z), lastZ = Cell(max.z);
                long width = (long)lastX - firstX + 1;
                long depth = (long)lastZ - firstZ + 1;
                if (width <= 0 || depth <= 0 || width > MaxCellsPerProbe ||
                    depth > MaxCellsPerProbe || width * depth > MaxCellsPerProbe)
                {
                    // Only an invalid/extreme externally supplied velocity
                    // can take this bounded fallback. Normal car footprints
                    // visit one to four existing grid cells.
                    for (int i = 0; i < obstacles.Length; i++)
                        IncludeVehicleSupportCollider(i, pin, destination, ref intersects);
                    continue;
                }
                for (long x = firstX; x <= lastX; x++)
                    for (long z = firstZ; z <= lastZ; z++)
                    {
                        if (!cells.TryGetValue(Key((int)x, (int)z),
                            out List<int> entries)) continue;
                        foreach (int i in entries)
                            IncludeVehicleSupportCollider(i, pin, destination, ref intersects);
                    }
                foreach (int i in oversizedIndices)
                    IncludeVehicleSupportCollider(i, pin, destination, ref intersects);
                if (!intersects && p < emptyVehiclePins.Length) emptyVehiclePins[p] = pin;
            }
        }

        private void IncludeVehicleSupportCollider(int i, Bounds pin, List<int> destination, ref bool intersects)
        {
            // A collider rejected by the player's radius may already have
            // visited==query. Use wanted for deduplication, so the car can
            // still keep that exact floor/obstacle in the shared active set.
            if (!streamed[i] || !worldBounds[i].Intersects(pin)) return;
            intersects = true;
            if (wanted[i] == query) return;
            Collider collider = obstacles[i];
            if (collider == null) return;
            bool enabled = collider.enabled;
            if (!enabled && !disabledByStreaming[i])
                return; // Never resurrect an intentionally disabled solid.
            wanted[i] = query;
            if (!enabled)
            {
                AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
                collider.enabled = true;
                disabledByStreaming[i] = false;
            }
            destination.Add(i);
            vehicleOnly.Add(i);
        }
        // Explicit teleport and startup calls still synchronize immediately.
        // Periodic polls avoid a global physics sync if no collider changed.
        public void RefreshNow()
        {
            // Other systems may retain a reference after this streamer was
            // disabled. OnDisable restored the original solid colliders;
            // do not secretly gate them again while Update is inactive.
            if (!isActiveAndEnabled) return;
            if (!indexReady) return;
            RefreshNow(true);
        }

        private void RefreshNow(bool forcePhysicsSync)
        {
            if (!indexReady || target == null || worldBounds == null) return;
            AarisVehicleMotor.CollectPhysicsResidencyBounds(vehiclePhysicsPins);
            RefreshWithVehicleBounds(forcePhysicsSync);
        }

        private void RefreshWithVehicleBounds(bool forcePhysicsSync)
        {
            long started = AarisMobilePerfOverlay.BeginSection();
            // FixedUpdate has already collected the current vehicle bounds.
            // Forced startup/teleport refreshes can invoke Physics.SyncTransforms:
            // keep their original native-frame reservation. Routine movement
            // refreshes reserve only if a collider is actually re-enabled;
            // unchanged cached bounds do not need a native-toggle frame slot.
            if (forcePhysicsSync)
                AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
            lastPosition = target.position;
            nextCheck = Time.unscaledTime + 1f;
            float enterDistance = Mathf.Max(0f, activationDistance);
            float retainDistance = enterDistance + ColliderReleaseMargin;
            float enterLimit = enterDistance * enterDistance;
            float retainLimit = retainDistance * retainDistance;
            if (query == int.MaxValue) { Array.Clear(visited, 0, visited.Length); Array.Clear(wanted, 0, wanted.Length); query = 0; }
            query++;
            nextActive.Clear();
            for (int xCell = Cell(lastPosition.x - retainDistance); xCell <= Cell(lastPosition.x + retainDistance); xCell++)
                for (int zCell = Cell(lastPosition.z - retainDistance); zCell <= Cell(lastPosition.z + retainDistance); zCell++)
            {
                if (!cells.TryGetValue(Key(xCell, zCell), out List<int> entries)) continue;
                foreach (int i in entries)
                {
                    if (visited[i] == query) continue;
                    visited[i] = query;
                    // XZ distance supports long piers and elevated towers without early deactivation.
                    HorizontalOffset(worldBounds[i], lastPosition, out float dx, out float dz);
                    float distanceSquared = dx * dx + dz * dz;
                    // Even an already-enabled collider cannot be retained
                    // outside this radius. Reject using managed cached bounds
                    // before querying Unity Object/Collider native state.
                    if (distanceSquared > retainLimit) continue;
                    Collider c = obstacles[i];
                    if (c == null) continue;
                    bool enabled = c.enabled;
                    if (!enabled && !disabledByStreaming[i]) continue;
                    // Existing active colliders have a wider exit radius.
                    // New colliders still enter at the authored distance.
                    float limit = enabled ? retainLimit : enterLimit;
                    if (distanceSquared > limit) continue;
                    wanted[i] = query;
                    if (!enabled)
                    {
                        // Claim before PhysX receives a newly enabled collider.
                        // An unchanged nearby wall never blocks optional model work.
                        AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
                        c.enabled = true;
                        disabledByStreaming[i] = false;
                    }
                    nextActive.Add(i);
                }
            }
            // Large authored structures are intentionally absent from cells.
            // Scan just this small overflow list with the same exact XZ
            // distances, hysteresis and collision-enable rules as grid hits.
            foreach (int i in oversizedIndices)
            {
                if (visited[i] == query) continue;
                visited[i] = query;
                HorizontalOffset(worldBounds[i], lastPosition, out float dx, out float dz);
                float distanceSquared = dx * dx + dz * dz;
                if (distanceSquared > retainLimit) continue;
                Collider c = obstacles[i];
                if (c == null) continue;
                bool enabled = c.enabled;
                if (!enabled && !disabledByStreaming[i]) continue;
                float limit = enabled ? retainLimit : enterLimit;
                if (distanceSquared > limit) continue;
                wanted[i] = query;
                if (!enabled)
                {
                    // Claim before PhysX receives a newly enabled collider.
                    // An unchanged nearby wall never blocks optional model work.
                    AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
                    c.enabled = true;
                    disabledByStreaming[i] = false;
                }
                nextActive.Add(i);
            }
            IncludeArchitecturalSupport();
            vehicleOnly.Clear();
            IncludeVehicleSupport(nextActive);
            bool androidMovementRefresh = !forcePhysicsSync &&
                Application.platform == RuntimePlatform.Android;
            foreach (int i in active)
                if (wanted[i] != query && obstacles[i] != null && obstacles[i].enabled &&
                    !IsVehicleSupportPinned(i))
                {
                    if (androidMovementRefresh)
                    {
                        // Keep wall physics available until the worker verifies
                        // the *latest* player position. A return/teleport can
                        // reacquire the collider before this retirement runs.
                        if (!colliderReleaseQueued[i])
                        {
                            colliderReleaseQueued[i] = true;
                            pendingColliderRelease.Add(i);
                        }
                    }
                    else
                    {
                        disabledByStreaming[i] = true;
                        obstacles[i].enabled = false;
                    }
                }
            List<int> swap = active; active = nextActive; nextActive = swap;
            if (forcePhysicsSync)
            {
                // Explicit refresh/teleport retains the original all-at-once
                // guarantee. Pending previous-frame releases cannot escape
                // the new position's wanted set or linger indefinitely.
                FlushPendingColliderReleases();
            }
            else if (androidMovementRefresh && deferredColliderRelease == null &&
                     colliderReleaseCursor < pendingColliderRelease.Count)
                deferredColliderRelease = StartCoroutine(ReleaseDistantAcrossFrames());
            // Collider.enabled toggles do not require a global Transform sync.
            // Only startup/teleport callers explicitly request the flush; leave
            // regular 2-metre / 0.25-second streaming checks non-blocking.
            // Renderer visibility, terrain and native tree collisions are unchanged.
            if (forcePhysicsSync) Physics.SyncTransforms();
            AarisMobilePerfOverlay.EndSection(started, AarisMobilePerfOverlay.Section.Colliders);
        }
        private void FlushPendingColliderReleases()
        {
            if (deferredColliderRelease != null)
            {
                StopCoroutine(deferredColliderRelease);
                deferredColliderRelease = null;
            }
            for (int n = colliderReleaseCursor; n < pendingColliderRelease.Count; n++)
            {
                int i = pendingColliderRelease[n];
                colliderReleaseQueued[i] = false;
                // A collider reacquired by the latest spatial refresh is live.
                if (wanted[i] != query && obstacles[i] != null && obstacles[i].enabled &&
                    !IsVehicleSupportPinned(i))
                {
                    disabledByStreaming[i] = true;
                    obstacles[i].enabled = false;
                }
            }
            pendingColliderRelease.Clear();
            colliderReleaseCursor = 0;
        }

        // A position or support change between the grid pass and a deferred
        // batch can rescue a solid without a new grid pass. The next refresh
        // only retires entries from active. Keep this one in that set even if
        // the player immediately reverses direction again.
        private void RetainForNextRefresh(int i)
        {
            // Between grid passes the current query is also the active-set
            // membership stamp. Multiple rivals can pin the same building in
            // one frame, including while an older release is still queued.
            // Before the first grid pass, query and untouched array entries
            // are both zero. Use a distinct stamp so the first support pin
            // enters active and can later expire, even if several bots pin it.
            int stamp = query == 0 ? -1 : query;
            if (wanted[i] == stamp) return;
            wanted[i] = stamp;
            active.Add(i);
        }

        private IEnumerator ReleaseDistantAcrossFrames()
        {
            // An ordinary movement refresh already enabled nearby cover. Give
            // its expensive native collider toggles their own rendered frames.
            yield return null;
            // A stale retirement queue may contain only already-reacquired
            // walls. Do not reserve scarce low-end import time until native
            // collider state actually changes. One claim per changed frame.
            bool reservedReleaseFrame = false;
            bool busy = false;
            int deferrals = 0;
            int processed = 0;
            double frameStartedAt = Time.realtimeSinceStartupAsDouble;
            // Snapshot once per rendered batch, not once for each native
            // collider toggle. Refresh after every yield to handle teleports.
            Vector3 framePosition = target != null ? target.position : default(Vector3);
            float retain = Mathf.Max(0f, activationDistance) +
                ColliderReleaseMargin;
            float retainSquared = retain * retain;
            while (colliderReleaseCursor < pendingColliderRelease.Count)
            {
                int i = pendingColliderRelease[colliderReleaseCursor];
                bool defer = false;
                Collider collider = obstacles[i];
                // A newer grid pass or support pin can reclaim a queued wall.
                // Test its ownership stamp before touching Unity object state.
                if (wanted[i] != query && target != null &&
                    collider != null && collider.enabled)
                {
                    float dx, dz;
                    HorizontalOffset(worldBounds[i], framePosition, out dx, out dz);
                    if (dx * dx + dz * dz > retainSquared &&
                        !IsVehicleSupportPinned(i))
                    {
                        if (!reservedReleaseFrame)
                        {
                            busy = AarisMobileStreamingFrameGate.LateFrameBusy;
                            // Keep the queue head owned while waiting. On
                            // resume recheck player, car and building pins.
                            defer = busy && deferrals < 2;
                            if (defer) deferrals++;
                            else
                            {
                                deferrals = 0;
                                AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
                                reservedReleaseFrame = true;
                            }
                        }
                        if (!defer)
                        {
                            disabledByStreaming[i] = true;
                            collider.enabled = false;
                        }
                    }
                    else RetainForNextRefresh(i);
                }
                if (!defer)
                {
                    colliderReleaseCursor++;
                    colliderReleaseQueued[i] = false;
                    processed++;
                }
                // A continuously busy device still drains one small group
                // every third frame. Quiet frames retain the normal budget.
                if (defer || (busy && processed >= AndroidReleaseClockCheckInterval) ||
                    processed >= AndroidReleaseUpdatesPerFrame ||
                    (processed % AndroidReleaseClockCheckInterval == 0 &&
                     Time.realtimeSinceStartupAsDouble - frameStartedAt >=
                     AndroidReleaseFrameBudgetSeconds))
                {
                    processed = 0;
                    // Continuous driving can enqueue new departures while
                    // this coroutine is draining. Discard consumed prefixes
                    // amortized, preserving FIFO order and ownership bits.
                    if (colliderReleaseCursor >= 64 &&
                        colliderReleaseCursor >= pendingColliderRelease.Count - colliderReleaseCursor)
                    {
                        pendingColliderRelease.RemoveRange(0, colliderReleaseCursor);
                        colliderReleaseCursor = 0;
                    }
                    yield return null;
                    framePosition = target != null ? target.position : default(Vector3);
                    retain = Mathf.Max(0f, activationDistance) +
                        ColliderReleaseMargin;
                    retainSquared = retain * retain;
                    reservedReleaseFrame = false;
                    busy = false;
                    frameStartedAt = Time.realtimeSinceStartupAsDouble;
                }
            }
            pendingColliderRelease.Clear();
            colliderReleaseCursor = 0;
            deferredColliderRelease = null;
        }

        // Parked cars can stream as far as 105 m away, while authored house/wall
        // colliders only activate near the player. A remote Physics overlap query
        // cannot see the disabled geometry. Reject such candidate locations using
        // cached world bounds until the real collider enters the active radius.
        // This check does NOT toggle a collider or allocate per probe.
        // Physical movers keep the inactive-only default and let PhysX resolve
        // live geometry exactly. Virtual movers have no native sweep, so their
        // explicit includeActive mode must also see live authored solids.
        internal bool HasPotentialInactiveObstacle(Vector3 center,
            Vector3 halfExtents, Quaternion rotation, bool includeActive = false)
        {
            // While Android builds the index, physical movers still have the
            // original colliders. Math-only actors must wait for complete cover
            // rather than interpret a partial index as an empty world.
            if (includeActive && !indexReady && obstacles != null && obstacles.Length > 0)
                return true;
            if (!indexReady) return false;
            if ((!includeActive && !isActiveAndEnabled) || obstacles == null || streamed == null ||
                worldBounds == null) return false;
            Vector3 extents;
            // AI cover, player pickups and many spawn probes use EXACT
            // identity rotation. Avoid three quaternion-vector transforms per
            // probe without changing the bounds or streamed-collider rules.
            if (rotation.x == 0f && rotation.y == 0f &&
                rotation.z == 0f && rotation.w == 1f)
            {
                extents = new Vector3(Mathf.Abs(halfExtents.x),
                    Mathf.Abs(halfExtents.y), Mathf.Abs(halfExtents.z));
            }
            else
            {
                Vector3 right = rotation * (Vector3.right * halfExtents.x);
                Vector3 up = rotation * (Vector3.up * halfExtents.y);
                Vector3 forward = rotation * (Vector3.forward * halfExtents.z);
                extents = new Vector3(
                    Mathf.Abs(right.x) + Mathf.Abs(up.x) + Mathf.Abs(forward.x),
                    Mathf.Abs(right.y) + Mathf.Abs(up.y) + Mathf.Abs(forward.y),
                    Mathf.Abs(right.z) + Mathf.Abs(up.z) + Mathf.Abs(forward.z));
            }
            Bounds probe = new Bounds(center, 2f * extents);
            Vector3 probeMin = probe.min, probeMax = probe.max;
            // A broken/overflowing transform is not evidence of a clear
            // vehicle/AI spawn or safe exit. Reject it without grid traversal.
            if (!Finite(probeMin) || !Finite(probeMax)) return true;
            int firstX = Cell(probeMin.x), lastX = Cell(probeMax.x);
            int firstZ = Cell(probeMin.z), lastZ = Cell(probeMax.z);
            long width = (long)lastX - firstX + 1;
            long depth = (long)lastZ - firstZ + 1;
            // A saturated cell would wrap an inclusive int loop after
            // its final visit. Route it through the same bounded scan.
            if (width <= 0 || depth <= 0 || lastX == int.MaxValue || lastZ == int.MaxValue ||
                width > MaxCellsPerProbe || depth > MaxCellsPerProbe ||
                width * depth > MaxCellsPerProbe)
            {
                // Do not enumerate giant rectangular grids. Scan only the
                // serialized authored obstacle set (including oversized
                // grid members), preserving exact 3D bounds intersection.
                for (int i = 0; i < obstacles.Length; i++)
                {
                    if (!streamed[i] || !worldBounds[i].Intersects(probe))
                        continue;
                    Collider candidate = obstacles[i];
                    if (candidate != null && (includeActive
                        ? !candidate.isTrigger && candidate.gameObject.activeInHierarchy &&
                          (candidate.enabled || disabledByStreaming[i])
                        : !candidate.enabled) && ArchitecturalBoundsBlocked(i, probe))
                        return true;
                }
                return false;
            }
            // The same large wall can occupy several spatial cells. Check it only
            // once per placement probe, without allocating a HashSet in combat.
            if (probeQuery == int.MaxValue)
            {
                Array.Clear(probeVisited, 0, probeVisited.Length);
                probeQuery = 0;
            }
            int probeStamp = ++probeQuery;
            for (int xCell = firstX; xCell <= lastX; xCell++)
                for (int zCell = firstZ; zCell <= lastZ; zCell++)
                {
                    if (!cells.TryGetValue(Key(xCell, zCell), out List<int> entries)) continue;
                    foreach (int i in entries)
                    {
                        if (probeVisited[i] == probeStamp) continue;
                        probeVisited[i] = probeStamp;
                        Collider c = obstacles[i];
                        if (worldBounds[i].Intersects(probe) &&
                            streamed[i] && c != null && (includeActive
                                ? !c.isTrigger && c.gameObject.activeInHierarchy &&
                                  (c.enabled || disabledByStreaming[i])
                                : !c.enabled) && ArchitecturalBoundsBlocked(i, probe))
                            return true;
                    }
                }
            // The same large bridge/wall must be visible to placement and
            // rival-cover probes even when it spans more than 64 grid cells.
            foreach (int i in oversizedIndices)
            {
                if (probeVisited[i] == probeStamp) continue;
                probeVisited[i] = probeStamp;
                Collider c = obstacles[i];
                if (worldBounds[i].Intersects(probe) &&
                    streamed[i] && c != null && (includeActive
                        ? !c.isTrigger && c.gameObject.activeInHierarchy &&
                          (c.enabled || disabledByStreaming[i])
                        : !c.enabled) && ArchitecturalBoundsBlocked(i, probe))
                    return true;
            }
            return false;
        }

        // Long-range combat can reach past the active PhysX radius. Use the
        // same static grid to find disabled cover without waking colliders.
        // Boxes keep their exact oriented shape. Mesh bounds conservatively
        // occlude a shot until the real mesh is active.
        internal bool TryGetInactiveCoverHit(Ray ray, float distance, out float closest) =>
            TryGetStreamedCoverHit(ray, distance, includeActive: false, out closest);

        // Infrequent blast queries need exact disabled cover even while nearby
        // colliders are still queued for activation. Ordinary long gun rays
        // retain their established active-radius shortcut.
        internal bool TryGetInactiveCoverHit(Ray ray, float distance,
            bool checkPendingActivation, out float closest) =>
            TryGetStreamedCoverHit(ray, distance, includeActive: false,
                out closest, checkPendingActivation);

        // Virtual fighters use the same static cover whether PhysX currently
        // has it loaded or not. Query cached geometry without waking colliders.
        internal bool HasStreamedShotCover(Ray ray, float distance) =>
            TryGetStreamedCoverHit(ray, distance, includeActive: true, out _);

        private bool TryGetStreamedCoverHit(Ray ray, float distance,
            bool includeActive, out float closest, bool checkPendingActivation = false) =>
            QueryShotCover(ray, distance, includeActive, out closest,
                checkPendingActivation, anyHit: includeActive);

        // Sight and aim only need one blocker. Keep the inactive filter
        // and residency shortcut identical to the physical shot path.
        internal bool HasInactiveShotCover(Ray ray, float distance) =>
            QueryShotCover(ray, distance, includeActive: false, out _,
                checkPendingActivation: false, anyHit: true);

        private bool QueryShotCover(Ray ray, float distance, bool includeActive,
            out float closest, bool checkPendingActivation, bool anyHit)
        {
            closest = distance;
            if (!indexReady || !isActiveAndEnabled || distance <= 0f) return false;
            Vector3 start = ray.origin, end = ray.GetPoint(distance);
            if (!Finite(start) || !Finite(end)) return false;
            float activeRadius = Mathf.Max(0f, activationDistance);
            // The active-radius shortcut assumes all nearby colliders have
            // finished enabling. That is normally true for long combat rays,
            // but a <=3m crate pickup can overlap a collider still queued by
            // streaming. Never skip its exact disabled-cover check.
            if (!includeActive && distance > 3f && query > 0 &&
                !checkPendingActivation &&
                new Vector2(start.x - lastPosition.x, start.z - lastPosition.z).sqrMagnitude <
                    activeRadius * activeRadius &&
                new Vector2(end.x - lastPosition.x, end.z - lastPosition.z).sqrMagnitude <
                    activeRadius * activeRadius) return false;
            int firstX = Cell(Mathf.Min(start.x, end.x));
            int lastX = Cell(Mathf.Max(start.x, end.x));
            int firstZ = Cell(Mathf.Min(start.z, end.z));
            int lastZ = Cell(Mathf.Max(start.z, end.z));
            long width = (long)lastX - firstX + 1;
            long depth = (long)lastZ - firstZ + 1;
            // A 480 m diagonal crosses about 22 cells at 32 m resolution,
            // but its bounding rectangle alone can exceed the 64-cell budget.
            // Visit just the rows touched in each column. Keep small queries
            // cheap and use the bounded authored scan for extreme inputs.
            if (width <= 0 || depth <= 0 || width > MaxCellsPerProbe || depth > MaxCellsPerProbe)
                return ScanStreamedCover(ray, distance, includeActive, ref closest, anyHit);
            bool clipColumns = width >= 3 && depth >= 3 && width + depth <= 32 &&
                Mathf.Abs(start.x) <= 8192f && Mathf.Abs(start.z) <= 8192f &&
                Mathf.Abs(end.x) <= 8192f && Mathf.Abs(end.z) <= 8192f;
            if (!clipColumns && width * depth > MaxCellsPerProbe)
                return ScanStreamedCover(ray, distance, includeActive, ref closest, anyHit);
            double slope = clipColumns ? ((double)end.z - start.z) / ((double)end.x - start.x) : 0d;
            int remaining = MaxCellsPerProbe;
            if (probeQuery == int.MaxValue)
            {
                Array.Clear(probeVisited, 0, probeVisited.Length);
                probeQuery = 0;
            }
            int stamp = ++probeQuery;
            for (long x = firstX; x <= lastX; x++)
            {
                int low = firstZ, high = lastZ;
                if (clipColumns)
                {
                    // Expand both axes slightly at cell edges so a corner
                    // grazing ray keeps both neighbours, in either direction.
                    const double pad = .02d;
                    double a = start.z + (x * (double)cellSize - pad - start.x) * slope;
                    double b = start.z + ((x + 1) * (double)cellSize + pad - start.x) * slope;
                    low = Math.Max(firstZ, Cell((float)(Math.Min(a, b) - pad)));
                    high = Math.Min(lastZ, Cell((float)(Math.Max(a, b) + pad)));
                    remaining -= high - low + 1;
                    if (remaining < 0)
                        return ScanStreamedCover(ray, distance, includeActive, ref closest, anyHit);
                }
                for (long z = low; z <= high; z++)
                {
                    if (!cells.TryGetValue(Key((int)x, (int)z), out List<int> entries)) continue;
                    foreach (int i in entries)
                    {
                        if (probeVisited[i] == stamp) continue;
                        probeVisited[i] = stamp;
                        ProbeStreamedCover(i, ray, includeActive, ref closest);
                        // Impact and blast queries still need the nearest hit.
                        if (anyHit && closest < distance) return true;
                    }
                }
            }
            foreach (int i in oversizedIndices)
            {
                ProbeStreamedCover(i, ray, includeActive, ref closest);
                if (anyHit && closest < distance) return true;
            }
            return closest < distance;
        }

        private bool ScanStreamedCover(Ray ray, float distance, bool includeActive,
            ref float closest, bool anyHit)
        {
            for (int i = 0; i < obstacles.Length; i++)
            {
                ProbeStreamedCover(i, ray, includeActive, ref closest);
                if (anyHit && closest < distance) return true;
            }
            return closest < distance;
        }

        private void ProbeStreamedCover(int index, Ray ray, bool includeActive,
            ref float closest)
        {
            bool streamedOut = disabledByStreaming[index];
            if (includeActive ? !streamed[index] : !streamedOut) return;
            Bounds bounds = worldBounds[index];
            float distance = 0f;
            if (!bounds.Contains(ray.origin) &&
                !bounds.IntersectRay(ray, out distance)) return;
            if (distance >= closest) return;
            Collider candidate = obstacles[index];
            if (candidate == null || candidate.isTrigger ||
                !candidate.gameObject.activeInHierarchy) return;
            // Match the DefaultRaycastLayers used by real combat rays. A wall
            // on Ignore Raycast must not become solid only when streamed out.
            if ((Physics.DefaultRaycastLayers & (1 << candidate.gameObject.layer)) == 0)
                return;
            bool enabled = candidate.enabled;
            if (includeActive ? !enabled && !streamedOut : enabled) return;

            AarisArchitecturalCover authored = architecturalCover != null
                ? architecturalCover[index] : null;
            if (authored != null && authored.HasPreparedShapes)
            {
                if (authored.RaycastPrepared(ray, closest, out distance) && distance < closest)
                    closest = distance;
                // A valid metadata miss is an actual empty aperture, not a
                // reason to fall through to the whole building's solid bounds.
                return;
            }
            if (candidate is BoxCollider)
            {
                Matrix4x4 inverse = worldToBox[index];
                Vector3 localOrigin = inverse.MultiplyPoint3x4(ray.origin);
                Vector3 localDirection = inverse.MultiplyVector(ray.direction);
                float scale = localDirection.magnitude;
                Bounds box = localBoxBounds[index];
                if (scale <= 0f) return;
                if (box.Contains(localOrigin)) distance = 0f;
                else if (box.IntersectRay(new Ray(localOrigin, localDirection),
                    out float localDistance)) distance = localDistance / scale;
                else return;
            }
            if (distance < closest) closest = distance;
        }

        private void OnEnable()
        {
            // OnDisable temporarily restores all authored colliders. Without a
            // rescan, toggling this component leaves every distant building
            // collidable forever even though its grid still tracks only the
            // previously active indices.
            // When the target has gone away (e.g. scene teardown), keep
            // authored colliders enabled rather than disabling every wall.
            if (!restoredOnDisable || target == null || worldBounds == null ||
                streamed == null || active == null || nextActive == null ||
                obstacles == null) return;
            restoredOnDisable = false;
            if (!indexReady)
            {
                // An interrupted Android index resumes from its saved cursor.
                // No collider was gated while indexing was incomplete.
                BeginDeferredGridBuild();
                return;
            }
            active.Clear();
            nextActive.Clear();
            // OnDisable restored the original solid world. Rebuild only the
            // near active set now, then gate distant physics incrementally.
            RefreshNow();
            BeginDeferredDeactivation();
        }

        private void OnDisable()
        {
            deferredAirborneRefresh = false;
            if (deferredIndexBuild != null)
            {
                StopCoroutine(deferredIndexBuild);
                deferredIndexBuild = null;
            }
            if (deferredDeactivation != null)
            {
                StopCoroutine(deferredDeactivation);
                deferredDeactivation = null;
            }
            if (deferredColliderRelease != null)
            {
                StopCoroutine(deferredColliderRelease);
                deferredColliderRelease = null;
            }
            pendingColliderRelease.Clear();
            colliderReleaseCursor = 0;
            if (colliderReleaseQueued != null)
                Array.Clear(colliderReleaseQueued, 0, colliderReleaseQueued.Length);
            if (obstacles == null || streamed == null) return;
            restoredOnDisable = active != null;
            // Only restore colliders that this streamer disabled itself.
            // An authored-off collider or unsupported collider must retain
            // its original state, even when the component is toggled.
            for (int i = 0; i < obstacles.Length; i++)
                if (streamed[i] && obstacles[i] != null)
                {
                    if (!disabledByStreaming[i]) continue;
                    obstacles[i].enabled = true;
                    disabledByStreaming[i] = false;
                }
        }
    }
}
