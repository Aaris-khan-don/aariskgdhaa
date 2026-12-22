using System;
using System.Collections.Generic;
using UnityEngine;

namespace Aaris.MapReview
{
    public sealed partial class AarisNearbyColliders
    {
        // Allocated once with the static index. The query buffer is reused on
        // Unity's main thread; no per-bot Lists, overlaps or navmesh searches.
        private AarisArchitecturalTraversal[] architecturalTraversal;
        private int[] architecturalMovementCandidates;
        private float[] architecturalSupportUntil;
        private static AarisNearbyColliders architecturalRegistrationOwner;
        private readonly List<MeshCollider> pendingRuntimeArchitecture = new List<MeshCollider>(16);
        private int runtimeArchitectureCursor = -1;
        // Collected during the existing paced collider index build. No
        // FindObjects or scene traversal when the player lands.
        private readonly List<AarisArchitecturalTraversal> roofLandings =
            new List<AarisArchitecturalTraversal>(16);
        internal int RoofLandingCount => indexReady ? roofLandings.Count : 0;
        internal AarisArchitecturalTraversal RoofLandingAt(int i) => roofLandings[i];

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetArchitecturalRegistration() => architecturalRegistrationOwner = null;

        internal static void RegisterSpawnedArchitecture(MeshCollider collider)
        {
            if (architecturalRegistrationOwner != null && collider != null)
                architecturalRegistrationOwner.RegisterRuntimeArchitecture(collider);
        }

        /// <summary>
        /// Adopt a placed expansion house into the same shot/movement grid.
        /// Called once at spawn, never during AI ticks. Capacity grows in blocks
        /// of 32 so the sixteen paced expansion sites reuse one allocation.
        /// Existing serialized collider references and indices remain unchanged.
        /// </summary>
        public bool RegisterRuntimeArchitecture(MeshCollider collider)
        {
            if (collider == null || !collider.enabled || collider.isTrigger ||
                !collider.gameObject.activeInHierarchy || collider.sharedMesh == null ||
                collider.GetComponent<AarisArchitecturalCover>() == null || obstacles == null) return false;
            for (int i = 0; i < obstacles.Length; i++)
                if (obstacles[i] == collider) return true;
            if (!indexReady)
            {
                if (!pendingRuntimeArchitecture.Contains(collider)) pendingRuntimeArchitecture.Add(collider);
                return true;
            }
            if (runtimeArchitectureCursor < 0) runtimeArchitectureCursor = obstacles.Length;
            if (runtimeArchitectureCursor == obstacles.Length)
            {
                int capacity = obstacles.Length + 32;
                Array.Resize(ref obstacles, capacity);
                Array.Resize(ref worldBounds, capacity);
                Array.Resize(ref localBoxBounds, capacity);
                Array.Resize(ref worldToBox, capacity);
                Array.Resize(ref architecturalCover, capacity);
                Array.Resize(ref streamed, capacity);
                Array.Resize(ref disabledByStreaming, capacity);
                Array.Resize(ref visited, capacity);
                Array.Resize(ref wanted, capacity);
                Array.Resize(ref probeVisited, capacity);
                Array.Resize(ref colliderReleaseQueued, capacity);
                Array.Resize(ref architecturalTraversal, capacity);
                Array.Resize(ref architecturalMovementCandidates, capacity);
                Array.Resize(ref architecturalSupportUntil, capacity);
            }
            int index = runtimeArchitectureCursor++;
            obstacles[index] = collider;
            IndexCollider(index);
            if (!streamed[index] || architecturalCover[index] == null) return false;
            // Freshly appended index, possibly before the first grid query.
            RetainForNextRefresh(index);
            return true;
        }

        private void RegisterPendingArchitecture()
        {
            for (int i = 0; i < pendingRuntimeArchitecture.Count; i++)
                if (pendingRuntimeArchitecture[i] != null)
                    RegisterRuntimeArchitecture(pendingRuntimeArchitecture[i]);
            pendingRuntimeArchitecture.Clear();
        }

        private void IndexArchitecturalMovement(int index, Collider collider)
        {
            if (architecturalTraversal == null || architecturalTraversal.Length != obstacles.Length)
            {
                architecturalTraversal = new AarisArchitecturalTraversal[obstacles.Length];
                architecturalMovementCandidates = new int[obstacles.Length];
                architecturalSupportUntil = new float[obstacles.Length];
            }
            AarisArchitecturalTraversal traversal = collider.GetComponent<AarisArchitecturalTraversal>();
            architecturalTraversal[index] = traversal != null &&
                traversal.PrepareCachedGeometry(collider.transform.localToWorldMatrix) ? traversal : null;
            if (architecturalTraversal[index] != null && traversal.TryRoofLanding(out _) &&
                !roofLandings.Contains(traversal)) roofLandings.Add(traversal);
        }

        private bool ArchitecturalBoundsBlocked(int index, Bounds probe)
        {
            AarisArchitecturalCover cover = architecturalCover != null ? architecturalCover[index] : null;
            return cover == null || !cover.HasPreparedShapes || cover.OverlapsBoundsPrepared(probe);
        }

        private bool IsArchitecturalSupportPinned(int index) => architecturalSupportUntil != null &&
            architecturalSupportUntil[index] > Time.unscaledTime;

        private void IncludeArchitecturalSupport()
        {
            if (architecturalSupportUntil == null) return;
            float now = Time.unscaledTime;
            // Pins must remain in the shared active list to be retired once
            // their rival leaves. Merely skipping release would leak residency.
            for (int p = 0; p < active.Count; p++)
            {
                int index = active[p];
                if (architecturalSupportUntil[index] <= now || wanted[index] == query) continue;
                Collider collider = obstacles[index];
                if (collider == null || !collider.enabled || !collider.gameObject.activeInHierarchy) continue;
                wanted[index] = query;
                nextActive.Add(index);
            }
        }

        // Physical opponents exist beyond the player's 55m collider radius.
        // Pin only the house under/just ahead of one real capsule, for .75s.
        // The rival refreshes at 5Hz. This never activates a district or a
        // second 155m physics circle and never revives authored-off geometry.
        internal void EnsureArchitecturalSupport(Vector3 feet, Vector3 travel)
        {
            if (!indexReady || !isActiveAndEnabled || architecturalSupportUntil == null) return;
            travel.y = 0f;
            Vector3 ahead = travel.sqrMagnitude > .000001f ? travel.normalized * 1.5f : Vector3.zero;
            Bounds probe = new Bounds(feet + ahead * .5f + Vector3.up * .7f,
                new Vector3(1.6f + Mathf.Abs(ahead.x), 2.8f, 1.6f + Mathf.Abs(ahead.z)));
            int count = CollectArchitecturalMovementCandidates(probe);
            if (count < 0) return;
            float until = Time.unscaledTime + .75f;
            for (int p = 0; p < count; p++)
            {
                int index = architecturalMovementCandidates[p];
                if (architecturalCover[index] == null || !architecturalCover[index].HasPreparedShapes) continue;
                Collider collider = obstacles[index];
                architecturalSupportUntil[index] = until;
                if (!collider.enabled)
                {
                    AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
                    collider.enabled = true;
                    disabledByStreaming[index] = false;
                }
                RetainForNextRefresh(index);
            }
        }

        internal bool HasArchitecturalGeometryAlong(Vector3 feet, Vector3 travel)
        {
            return ProbeArchitecturalGeometryAlong(feet, travel, out _);
        }

        internal bool ProbeArchitecturalGeometryAlong(Vector3 feet, Vector3 travel, out bool empty)
        {
            empty = false;
            if (architecturalMovementCandidates == null) return false;
            Bounds probe = new Bounds(feet + travel * .5f + Vector3.up * .75f,
                new Vector3(.9f + Mathf.Abs(travel.x), 2.8f + Mathf.Abs(travel.y),
                    .9f + Mathf.Abs(travel.z)));
            int count = CollectArchitecturalMovementCandidates(probe);
            if (count < 0) return true;
            // The collector includes generic walls as well as houses, with
            // the same active/streamed filters as a virtual cover sweep.
            empty = count == 0;
            for (int p = 0; p < count; p++)
                if (architecturalCover[architecturalMovementCandidates[p]] != null) return true;
            return false;
        }

        // A synchronous movement query can take up to 26 small steps.
        // Borrow the grid's scratch list for just that query. A nested grid
        // probe or an excursion outside its bounds falls back to a fresh list.
        internal readonly struct MovementCorridor
        {
            internal readonly Bounds bounds;
            internal readonly int count, stamp;
            internal MovementCorridor(Bounds bounds, int count, int stamp)
            {
                this.bounds = bounds;
                this.count = count;
                this.stamp = stamp;
            }
        }

        internal MovementCorridor CollectMovementCorridor(Vector3 feet, Vector3 travel, int steps)
        {
            // Include the probe at every reachable height (.28 m up/.42 m
            // down per step) and pad for accumulated world-space rounding.
            var bounds = new Bounds(feet + travel * .5f + Vector3.up * .75f,
                new Vector3(.94f + Mathf.Abs(travel.x), 2.84f + .84f * steps,
                    .94f + Mathf.Abs(travel.z)));
            int count = CollectArchitecturalMovementCandidates(bounds);
            return new MovementCorridor(bounds, count, probeQuery);
        }

        internal bool TryResolveArchitecturalStep(Vector3 from, Vector3 desired,
            float terrainHeight, out Vector3 result) =>
            ResolveCorridorStep(from, desired, terrainHeight, default, out result);

        // One <=.24m horizontal substep. Support uses actual slab/ramp tops;
        // clearance uses exact authored capsule/box distances. Midpoint and
        // endpoint tests retain a <=.12m spacing, well below capsule diameter.
        // Non-architectural cover retains the conservative continuous AABB
        // sweep used by existing far combat, including thin generic walls.
        // Only the indexed port pier can refine its bounds with native geometry.
        internal bool ResolveCorridorStep(Vector3 from, Vector3 desired,
            float terrainHeight, in MovementCorridor corridor, out Vector3 result)
        {
            result = from;
            if (!indexReady || !Finite(from) || !Finite(desired) ||
                float.IsNaN(terrainHeight) || float.IsInfinity(terrainHeight)) return false;
            Vector3 delta = desired - from;
            delta.y = 0f;
            if (delta.sqrMagnitude > .241f * .241f) return false;
            Bounds probe = new Bounds(from + delta * .5f + Vector3.up * .75f,
                new Vector3(.9f + Mathf.Abs(delta.x), 2.8f, .9f + Mathf.Abs(delta.z)));
            bool reuse = corridor.stamp != 0 && corridor.stamp == probeQuery &&
                corridor.count >= 0 && corridor.bounds.Contains(probe.min) && corridor.bounds.Contains(probe.max);
            int count = reuse ? corridor.count : CollectArchitecturalMovementCandidates(probe);
            if (count < 0) return false;
            const float footOffset = .08f, maximumRise = .28f, maximumDrop = .42f;
            float support = float.NegativeInfinity;
            float terrainFeet = terrainHeight + footOffset;
            if (terrainFeet <= from.y + maximumRise && terrainFeet >= from.y - maximumDrop)
                support = terrainHeight;
            Vector3 next = new Vector3(desired.x, from.y, desired.z);
            for (int p = 0; p < count; p++)
            {
                int index = architecturalMovementCandidates[p];
                if (reuse && !worldBounds[index].Intersects(probe)) continue;
                AarisArchitecturalCover cover = architecturalCover[index];
                if (cover != null && cover.TrySupportHeightPrepared(next,
                    maximumRise - footOffset, maximumDrop + footOffset, out float height))
                    support = Mathf.Max(support, height);
            }
            // Never reset an upstairs bot to terrain or teleport over an
            // unsupported ledge. A descending authored ramp provides support.
            if (float.IsNegativeInfinity(support)) return false;
            next.y = support + footOffset;
            Vector3 actual = next - from;
            Bounds sweep = new Bounds((from + next) * .5f + Vector3.up * .9f,
                new Vector3(.62f + Mathf.Abs(actual.x), 1.8f + Mathf.Abs(actual.y),
                    .62f + Mathf.Abs(actual.z)));
            Vector3 middle = (from + next) * .5f;
            for (int p = 0; p < count; p++)
            {
                int index = architecturalMovementCandidates[p];
                if (reuse && !worldBounds[index].Intersects(probe)) continue;
                AarisArchitecturalCover cover = architecturalCover[index];
                if (cover != null && cover.HasPreparedShapes)
                {
                    if (cover.OverlapsCapsulePrepared(middle, .31f, 1.8f) ||
                        cover.OverlapsCapsulePrepared(next, .31f, 1.8f)) return false;
                }
                else if (worldBounds[index].Intersects(sweep) &&
                    !IsRivalPierArchitecturalStepClear(index, from, next)) return false;
            }
            result = next;
            return true;
        }

        // An outdoor order beyond a building is different from visiting it.
        // Only plan around a real wall on the forward path. An empty passage,
        // an indoor start or a destination in the house keeps local traversal.
        internal bool TryPatrolCorners(Vector3 feet, Vector3 goal, float hand,
            out Vector3 first, out Vector3 last)
        {
            first = last = default;
            if (architecturalMovementCandidates == null) return false;
            Vector3 travel = goal - feet;
            travel.y = 0f;
            float distance = travel.magnitude;
            if (!(distance > .01f)) return false;
            Vector3 direction = travel / distance;
            float reach = Mathf.Min(24f, distance);
            Vector3 ahead = direction * reach;
            var probe = new Bounds(feet + ahead * .5f + Vector3.up * .9f,
                new Vector3(Mathf.Abs(ahead.x) + .62f, 1.8f, Mathf.Abs(ahead.z) + .62f));
            int count = CollectArchitecturalMovementCandidates(probe);
            // A chest-high ray can see over a low wall that the .28 m
            // step cannot clear. Look just above step height for routing.
            var ray = new Ray(feet + Vector3.up * .42f, direction);
            int nearest = -1;
            for (int p = 0; p < count; ++p)
            {
                int index = architecturalMovementCandidates[p];
                AarisArchitecturalCover cover = architecturalCover[index];
                if (cover == null) continue;
                Bounds bounds = worldBounds[index];
                if (OutsideFaces(feet, bounds.min, bounds.max) == 0) return false;
                if (!bounds.IntersectRay(ray, out float at) || at > reach ||
                    !cover.RaycastPrepared(ray, reach, out float hit) || hit >= reach) continue;
                nearest = index;
                reach = hit;
            }
            if (nearest < 0) return false;
            Bounds house = worldBounds[nearest];
            house.Expand(1.6f);
            return SelectPatrolCorners(feet, goal, hand, house.min, house.max, out first, out last);
        }

        // Two points on the same exterior half-plane can be joined without
        // crossing the footprint. The shortest such path needs at most two
        // adjacent corners. This is guidance only, never a clearance result.
        private static int OutsideFaces(Vector3 position, Vector3 min, Vector3 max)
        {
            int x = position.x <= min.x ? 1 : position.x >= max.x ? 2 : 0;
            int z = position.z <= min.z ? 4 : position.z >= max.z ? 8 : 0;
            return x | z;
        }

        private static Vector3 Corner(int index, Vector3 min, Vector3 max, float y) =>
            new Vector3((index & 1) == 0 ? min.x : max.x, y, (index & 2) == 0 ? min.z : max.z);

        private static bool SelectPatrolCorners(Vector3 feet, Vector3 goal, float hand,
            Vector3 min, Vector3 max, out Vector3 first, out Vector3 last)
        {
            first = last = default;
            int start = OutsideFaces(feet, min, max), end = OutsideFaces(goal, min, max);
            if (start == 0 || end == 0 || (start & end) != 0) return false;
            goal.y = feet.y;
            float best = float.PositiveInfinity;
            Vector3 preferred = Vector3.Cross(Vector3.up, goal - feet) * hand;
            for (int i = 0; i < 4; i++)
            {
                Vector3 a = Corner(i, min, max, feet.y);
                if ((OutsideFaces(a, min, max) & start) == 0) continue;
                for (int j = 0; j < 4; j++)
                {
                    if ((i ^ j) == 3) continue; // diagonally opposite
                    Vector3 b = Corner(j, min, max, feet.y);
                    if ((OutsideFaces(b, min, max) & end) == 0) continue;
                    float length = (a - feet).magnitude + (b - a).magnitude + (goal - b).magnitude;
                    if (Vector3.Dot(preferred, a - feet) < 0f) length += .1f;
                    if (length >= best) continue;
                    best = length; first = a; last = b;
                }
            }
            return best < float.PositiveInfinity;
        }

        internal bool TryFindArchitecturalRoute(Vector3 feet, bool preferUpperFloor,
            out AarisArchitecturalTraversal traversal, out int route,
            out int point, out int direction, AarisArchitecturalTraversal excluded = null,
            int excludedRoute = -1, int excludedPoint = -1)
        {
            traversal = null; route = point = -1; direction = 0;
            if (architecturalTraversal == null || !indexReady) return false;
            int count = CollectArchitecturalMovementCandidates(new Bounds(feet,
                new Vector3(12f, 5f, 12f)));
            if (count < 0) return false;
            float best = 36f;
            for (int p = 0; p < count; p++)
            {
                AarisArchitecturalTraversal candidate = architecturalTraversal[architecturalMovementCandidates[p]];
                if (candidate != null && candidate.FindEndpoint(feet, preferUpperFloor, ref best,
                    out int foundRoute, out int foundPoint, out int foundDirection,
                    candidate == excluded ? excludedRoute : -1, candidate == excluded ? excludedPoint : -1))
                {
                    traversal = candidate; route = foundRoute; point = foundPoint; direction = foundDirection;
                }
            }
            return traversal != null;
        }

        internal bool TryFindArchitecturalVault(Vector3 feet, Vector3 heading, int owner, float now,
            out AarisArchitecturalTraversal traversal, out int link, out bool fromInside,
            AarisArchitecturalTraversal excluded = null, int excludedLink = -1, bool excludedInside = false)
        {
            traversal = null; link = -1; fromInside = false;
            if (architecturalTraversal == null || !indexReady) return false;
            int count = CollectArchitecturalMovementCandidates(new Bounds(feet + Vector3.up,
                new Vector3(8f, 5f, 8f)));
            if (count < 0) return false;
            float best = 3.5f * 3.5f;
            for (int p = 0; p < count; p++)
            {
                AarisArchitecturalTraversal candidate = architecturalTraversal[architecturalMovementCandidates[p]];
                if (candidate != null && candidate.FindVaultEndpoint(feet, heading, owner, now, ref best,
                    out int found, out bool inside, candidate == excluded ? excludedLink : -1, excludedInside))
                { traversal = candidate; link = found; fromInside = inside; }
            }
            return traversal != null;
        }

        internal bool TryArchitecturalVaultSupport(Vector3 feet, float terrainHeight, out float support,
            float maximumRise = .16f, float maximumDrop = .30f)
        {
            support = float.NegativeInfinity;
            if (!indexReady || !Finite(feet) || maximumRise < 0 || maximumDrop < 0 || maximumRise > .5f || maximumDrop > .6f) return false;
            if (!float.IsNaN(terrainHeight) && !float.IsInfinity(terrainHeight) &&
                terrainHeight <= feet.y + maximumRise && terrainHeight >= feet.y - maximumDrop) support = terrainHeight;
            Bounds probe = new Bounds(feet + Vector3.up * ((maximumRise - maximumDrop) * .5f),
                new Vector3(.8f, maximumRise + maximumDrop + .1f, .8f));
            int count = CollectArchitecturalMovementCandidates(probe); if (count < 0) return false;
            for (int p = 0; p < count; p++)
            {
                AarisArchitecturalCover cover = architecturalCover[architecturalMovementCandidates[p]];
                if (cover != null && cover.TrySupportHeightPrepared(feet, maximumRise, maximumDrop, out float height))
                    support = Mathf.Max(support, height);
            }
            return !float.IsNegativeInfinity(support);
        }

        // Conservative continuous segment clearance: the complete translated capsule is
        // contained in the midpoint capsule expanded by half the segment length. The tiny
        // parabola/chord deviation is added explicitly. Generic cover keeps its full bounds.
        // Only an already verified launch/landing support plane permits sole skin contact.
        internal bool ArchitecturalVaultSegmentClear(Vector3 from, Vector3 to, float curvaturePadding,
            float supportContactY = float.NegativeInfinity)
        {
            if (!indexReady || !Finite(from) || !Finite(to) || float.IsNaN(curvaturePadding) ||
                float.IsInfinity(curvaturePadding) || curvaturePadding < 0 || curvaturePadding > .004f) return false;
            Vector3 delta = to - from; float distance = delta.magnitude;
            if (distance > .121f) return false;
            float padding = distance * .5f + curvaturePadding + .001f;
            Vector3 middle = (from + to) * .5f;
            float radius = .31f + padding, height = 1.8f + 2f * padding;
            Vector3 queryFeet = middle - Vector3.up * padding;
            bool hasContactBand = false;
            Bounds contactBand = default;
            if (!float.IsNaN(supportContactY) && !float.IsInfinity(supportContactY) &&
                Mathf.Min(from.y, to.y) >= supportContactY - .055f &&
                Mathf.Min(from.y, to.y) <= supportContactY + .09f)
            {
                // Keep the original head and all wall clearance. The clipped part is only
                // the sole's native skin contact below this previously verified support.
                float clipped = Mathf.Max(0f, supportContactY + .001f - queryFeet.y);
                if (clipped > .12f) return false;
                queryFeet.y += clipped; height -= clipped;
                if (clipped > 0f)
                {
                    // Raising a capsule's lower sphere alone would shrink its
                    // shoulder near the sole. A conservative band preserves all
                    // of that real volume above the allowed support plane.
                    hasContactBand = true;
                    contactBand = new Bounds(queryFeet + Vector3.up * (radius * .5f),
                        new Vector3(radius * 2f, radius, radius * 2f));
                }
            }
            Bounds probe = new Bounds(middle + Vector3.up * .9f,
                new Vector3(.62f + 2f * padding, 1.8f + 2f * padding, .62f + 2f * padding));
            int count = CollectArchitecturalMovementCandidates(probe); if (count < 0) return false;
            for (int p = 0; p < count; p++)
            {
                int index = architecturalMovementCandidates[p];
                AarisArchitecturalCover cover = architecturalCover[index];
                if (cover != null && cover.HasPreparedShapes)
                {
                    if (cover.OverlapsCapsulePrepared(queryFeet, radius, height) ||
                        hasContactBand && cover.OverlapsBoundsPrepared(contactBand)) return false;
                }
                else if (worldBounds[index].Intersects(probe)) return false;
            }
            return true;
        }

        private int CollectArchitecturalMovementCandidates(Bounds probe)
        {
            if (!indexReady || architecturalMovementCandidates == null ||
                !Finite(probe.min) || !Finite(probe.max)) return -1;
            int firstX = Cell(probe.min.x), lastX = Cell(probe.max.x);
            int firstZ = Cell(probe.min.z), lastZ = Cell(probe.max.z);
            long width = (long)lastX - firstX + 1, depth = (long)lastZ - firstZ + 1;
            if (width <= 0 || depth <= 0 || width > MaxCellsPerProbe ||
                depth > MaxCellsPerProbe || width * depth > MaxCellsPerProbe) return -1;
            if (probeQuery == int.MaxValue)
            {
                Array.Clear(probeVisited, 0, probeVisited.Length);
                probeQuery = 0;
            }
            int stamp = ++probeQuery, count = 0;
            for (long x = firstX; x <= lastX; x++)
                for (long z = firstZ; z <= lastZ; z++)
                {
                    if (!cells.TryGetValue(Key((int)x, (int)z), out List<int> entries)) continue;
                    for (int p = 0; p < entries.Count; p++)
                        AddArchitecturalMovementCandidate(entries[p], stamp, probe, ref count);
                }
            for (int p = 0; p < oversizedIndices.Count; p++)
                AddArchitecturalMovementCandidate(oversizedIndices[p], stamp, probe, ref count);
            return count;
        }

        private void AddArchitecturalMovementCandidate(int index, int stamp, Bounds probe, ref int count)
        {
            if (probeVisited[index] == stamp) return;
            probeVisited[index] = stamp;
            // One cell can contain several buildings. Most pieces miss
            // the sub-metre step. Reject those with the static index before
            // crossing into Unity for collider and hierarchy state.
            if (!streamed[index] || !worldBounds[index].Intersects(probe)) return;
            Collider collider = obstacles[index];
            if (collider == null || collider.isTrigger ||
                !collider.gameObject.activeInHierarchy ||
                (!collider.enabled && !disabledByStreaming[index])) return;
            architecturalMovementCandidates[count++] = index;
        }
    }
}
