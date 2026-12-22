using System;

namespace Aaris.MapReview
{
    // The default Int64 hash XORs the packed axes, giving every (n,n) cell
    // the same hash. Compare the full key but distribute nearby columns separately.
    internal sealed class AarisSpatialCellComparer : System.Collections.Generic.IEqualityComparer<long>
    {
        internal static readonly AarisSpatialCellComparer Instance = new AarisSpatialCellComparer();
        private AarisSpatialCellComparer() { }
        public bool Equals(long left, long right) => left == right;
        public int GetHashCode(long key) => unchecked((int)(key >> 32) * 73856093 + (int)key);
    }

    /// <summary>Allocation-free XZ policy for authored additive scene cells.</summary>
    internal static class AarisChunkStreamingPolicy
    {
        // Squared distance outside an AABB (zero inside). Bounds represent the
        // entire chunk, not its centre, so large tiles do not vanish at edges.
        internal static float OutsideDistanceSquared(float x, float z,
            float centerX, float centerZ, float halfX, float halfZ)
        {
            float dx = Math.Max(0f, Math.Abs(x - centerX) - halfX);
            float dz = Math.Max(0f, Math.Abs(z - centerZ) - halfZ);
            return dx * dx + dz * dz;
        }

        // Ground-plane broad phase. Test the chunk's footprint against the
        // forward and side planes rather than the centre of an irregular cell.
        internal static bool IntersectsViewCone(float x, float z, float forwardX, float forwardZ,
            float slope, float centerX, float centerZ, float halfX, float halfZ)
        {
            float offsetX = centerX - x, offsetZ = centerZ - z;
            if (!ReachesViewPlane(offsetX, offsetZ, halfX, halfZ, forwardX, forwardZ))
                return false;
            float baseX = slope * forwardX, baseZ = slope * forwardZ;
            return ReachesViewPlane(offsetX, offsetZ, halfX, halfZ, baseX + forwardZ, baseZ - forwardX) &&
                   ReachesViewPlane(offsetX, offsetZ, halfX, halfZ, baseX - forwardZ, baseZ + forwardX);
        }

        private static bool ReachesViewPlane(float x, float z, float halfX, float halfZ,
            float normalX, float normalZ)
        {
            return x * normalX + z * normalZ +
                halfX * Math.Abs(normalX) + halfZ * Math.Abs(normalZ) >= 0f;
        }

        // One bounded velocity sample, reused while native scene IO is busy.
        internal static void SampleVelocity(float x, float z, float oldX, float oldZ,
            float elapsed, float speedCap, float teleportSpeed, out float speedX, out float speedZ)
        {
            speedX = speedZ = 0f;
            if (elapsed < 0.05f || elapsed > 1.5f) return;
            float vx = (x - oldX) / elapsed;
            float vz = (z - oldZ) / elapsed;
            float speedSquared = vx * vx + vz * vz;
            if (float.IsNaN(speedSquared) || float.IsInfinity(speedSquared) ||
                speedSquared > teleportSpeed * teleportSpeed)
                return;
            float speed = (float)Math.Sqrt(speedSquared);
            if (speed <= 1f) return;
            float ratio = Math.Min(1f, speedCap / speed);
            speedX = vx * ratio;
            speedZ = vz * ratio;
        }

        // The load margin around a rectangle consists of two strips and its
        // rounded corners. Return the first point along the movement segment
        // that reaches it; Infinity means the segment misses the whole band.
        internal static float FirstApproach(float x, float z, float stepX, float stepZ,
            float centerX, float centerZ, float halfX, float halfZ, float margin)
        {
            float lengthSquared = stepX * stepX + stepZ * stepZ;
            if (!(lengthSquared > 0f)) return float.PositiveInfinity;
            float left = centerX - halfX, right = centerX + halfX;
            float bottom = centerZ - halfZ, top = centerZ + halfZ;
            // Reject misses cheaply against the enclosing rectangle first.
            float first = BoxEntry(x, z, stepX, stepZ,
                left - margin, right + margin, bottom - margin, top + margin);
            if (float.IsPositiveInfinity(first)) return first;
            float entryX = x + first * stepX, entryZ = z + first * stepZ;
            if ((entryX >= left && entryX <= right) || (entryZ >= bottom && entryZ <= top))
                return first;

            float best = Math.Min(
                BoxEntry(x, z, stepX, stepZ, left - margin, right + margin, bottom, top),
                BoxEntry(x, z, stepX, stepZ, left, right, bottom - margin, top + margin));
            float marginSquared = margin * margin;
            best = Math.Min(best, CornerEntry(x - left, z - bottom, stepX, stepZ, lengthSquared, marginSquared));
            best = Math.Min(best, CornerEntry(x - left, z - top, stepX, stepZ, lengthSquared, marginSquared));
            best = Math.Min(best, CornerEntry(x - right, z - bottom, stepX, stepZ, lengthSquared, marginSquared));
            return Math.Min(best, CornerEntry(x - right, z - top, stepX, stepZ, lengthSquared, marginSquared));
        }

        private static float BoxEntry(float x, float z, float stepX, float stepZ,
            float left, float right, float bottom, float top)
        {
            float first = 0f, last = 1f;
            return ClipAxis(x, stepX, left, right, ref first, ref last) &&
                   ClipAxis(z, stepZ, bottom, top, ref first, ref last) ? first : float.PositiveInfinity;
        }

        private static bool ClipAxis(float origin, float step, float min, float max,
            ref float first, ref float last)
        {
            if (step == 0f) return origin >= min && origin <= max;
            float a = (min - origin) / step, b = (max - origin) / step;
            first = Math.Max(first, Math.Min(a, b));
            last = Math.Min(last, Math.Max(a, b));
            return first <= last;
        }

        private static float CornerEntry(float x, float z, float stepX, float stepZ,
            float lengthSquared, float marginSquared)
        {
            float outside = x * x + z * z - marginSquared;
            if (outside <= 0f) return 0f;
            float toward = -(x * stepX + z * stepZ);
            float discriminant = toward * toward - lengthSquared * outside;
            if (!(toward > 0f) || discriminant < 0f) return float.PositiveInfinity;
            // Equivalent to (toward - sqrt(discriminant)) / lengthSquared,
            // with less cancellation when starting just outside the corner.
            float first = outside / (toward + (float)Math.Sqrt(discriminant));
            return first <= 1f ? first : float.PositiveInfinity;
        }
    }

    /// <summary>
    /// Allocation-free XZ broad phase for authored scene bounds and points.
    /// Scene streaming uses 256 m buckets. Very large bounds are checked separately.
    /// Unsafe/extreme coordinates and oversized indexes fail OPEN to the
    /// old complete scan instead of hiding necessary world geometry.
    /// </summary>
    internal sealed class AarisChunkSpatialIndex
    {
        private readonly double bucketMeters;
        private const int MaxBucketsPerCell = 64;
        private const int MaxQueryBuckets = 128;
        private const int MaxTotalEntries = 65536;
        private readonly System.Collections.Generic.Dictionary<long,
            System.Collections.Generic.List<int>> buckets;
        private readonly System.Collections.Generic.List<LargeCell> largeCells;
        private readonly int[] visited;
        private readonly int[] candidates;
        private int generation, candidateCount, entryCount;
        private bool fullScan;

        // Supply sites are points on the 2 km island. Use one fixed grid
        // and one link per reserved site, including late roofs and homes.
        // Zero is the empty link, so no fill pass is needed. Other callers
        // keep their sparse, multi-bucket bounds index.
        private const int GridSide = 32;
        private struct PointBucket { internal ushort first, last; }
        private struct PointLink { internal ushort index, next; }
        private readonly PointBucket[] pointBuckets;
        private readonly PointLink[] pointLinks;

        private static int GridOffset(int x, int z)
        {
            x += GridSide / 2;
            z += GridSide / 2;
            return (uint)x < GridSide && (uint)z < GridSide ? x * GridSide + z : -1;
        }

        private struct LargeCell
        {
            internal int index;
            internal double x, z, halfX, halfZ;
        }

        internal AarisChunkSpatialIndex(int cellCount, double bucketMeters = 256d, bool islandPoints = false)
        {
            if (!(bucketMeters > 0d) || double.IsInfinity(bucketMeters))
                throw new ArgumentOutOfRangeException(nameof(bucketMeters));
            this.bucketMeters = bucketMeters;
            visited = new int[cellCount];
            candidates = new int[cellCount];
            // Links are one-based. Keep larger indexes on the sparse path.
            if (islandPoints && cellCount <= ushort.MaxValue)
            {
                pointBuckets = new PointBucket[GridSide * GridSide];
                pointLinks = new PointLink[cellCount];
            }
            else
            {
                buckets = new System.Collections.Generic.Dictionary<long,
                    System.Collections.Generic.List<int>>(AarisSpatialCellComparer.Instance);
                largeCells = new System.Collections.Generic.List<LargeCell>();
            }
        }

        private static long BucketKey(int x, int z)
        {
            return ((long)x << 32) | (uint)z;
        }

        private bool ToRange(double min, double max, out int first, out int last)
        {
            first = last = 0;
            if (double.IsNaN(min) || double.IsNaN(max) ||
                double.IsInfinity(min) || double.IsInfinity(max) ||
                min > max) return false;
            double lo = Math.Floor(min / bucketMeters);
            double hi = Math.Floor(max / bucketMeters);
            // Keep cast and loop arithmetic safe, even on malformed scenes
            // or a player teleported far outside the intended world.
            if (lo < -1000000000d || hi > 1000000000d) return false;
            first = (int)lo;
            last = (int)hi;
            return true;
        }

        internal void Add(int index, float centerX, float centerZ,
            float halfX, float halfZ)
        {
            if (fullScan) return;
            int x0, x1, z0, z1;
            if (pointBuckets != null && halfX == 0f && halfZ == 0f)
            {
                // Supply points need one bin per axis. Check the half-open grid
                // before casting so NaN, infinities and off-island sites fail open.
                double x = centerX / bucketMeters, z = centerZ / bucketMeters;
                const int edge = GridSide / 2;
                if (!(x >= -edge && x < edge && z >= -edge && z < edge))
                {
                    fullScan = true;
                    return;
                }
                x0 = x1 = (int)Math.Floor(x);
                z0 = z1 = (int)Math.Floor(z);
            }
            else if (!ToRange((double)centerX - halfX, (double)centerX + halfX, out x0, out x1) ||
                !ToRange((double)centerZ - halfZ, (double)centerZ + halfZ, out z0, out z1))
            {
                fullScan = true;
                buckets?.Clear();
                largeCells?.Clear();
                return;
            }
            if (pointBuckets != null)
            {
                int slot = GridOffset(x0, z0);
                // Fall back to the existing full scan if the map grows
                // beyond the grid or a caller supplies a spanning cell.
                if (slot < 0 || x0 != x1 || z0 != z1 || (uint)index >= pointLinks.Length ||
                    entryCount >= pointLinks.Length)
                {
                    fullScan = true;
                    return;
                }
                ushort link = (ushort)++entryCount;
                pointLinks[link - 1].index = (ushort)index;
                int tail = pointBuckets[slot].last;
                if (tail == 0) pointBuckets[slot].first = link;
                else pointLinks[tail - 1].next = link;
                pointBuckets[slot].last = link;
                return;
            }
            long nx = (long)x1 - x0 + 1;
            long nz = (long)z1 - z0 + 1;
            if (nx * nz > MaxBucketsPerCell)
            {
                largeCells.Add(new LargeCell
                {
                    index = index, x = centerX, z = centerZ,
                    halfX = halfX, halfZ = halfZ
                });
                return;
            }
            if (entryCount + nx * nz > MaxTotalEntries)
            {
                fullScan = true;
                buckets.Clear();
                largeCells.Clear();
                return;
            }
            for (int x = x0; x <= x1; x++)
            for (int z = z0; z <= z1; z++)
            {
                long key = BucketKey(x, z);
                System.Collections.Generic.List<int> list;
                if (!buckets.TryGetValue(key, out list))
                {
                    list = new System.Collections.Generic.List<int>(4);
                    buckets.Add(key, list);
                }
                list.Add(index);
            }
            entryCount += (int)(nx * nz);
        }

        private void AddCandidate(int index)
        {
            if (visited[index] == generation) return;
            visited[index] = generation;
            candidates[candidateCount++] = index;
        }

        /// <summary>
        /// Returns >= 0 candidate count, or -1 to request complete scanning.
        /// The query is an AABB BROAD PHASE; caller still checks exact radial
        /// hysteresis and predicted distances before admitting any scene load.
        /// </summary>
        internal int Query(float x, float z, float radius, bool preserveSourceOrder = false)
        {
            if (fullScan || radius < 0f) return -1;
            int x0, x1, z0, z1;
            if (!ToRange((double)x - radius, (double)x + radius, out x0, out x1) ||
                !ToRange((double)z - radius, (double)z + radius, out z0, out z1))
                return -1;
            long nx = (long)x1 - x0 + 1;
            long nz = (long)z1 - z0 + 1;
            if (nx * nz > MaxQueryBuckets) return -1;

            if (generation == int.MaxValue)
            {
                Array.Clear(visited, 0, visited.Length);
                generation = 1;
            }
            else generation++;
            candidateCount = 0;
            for (int xBin = x0; xBin <= x1; xBin++)
            for (int zBin = z0; zBin <= z1; zBin++)
            {
                if (pointBuckets != null)
                {
                    int slot = GridOffset(xBin, zBin);
                    if (slot < 0) continue;
                    for (int link = pointBuckets[slot].first; link != 0; link = pointLinks[link - 1].next)
                        AddCandidate(pointLinks[link - 1].index);
                    continue;
                }
                System.Collections.Generic.List<int> list;
                if (!buckets.TryGetValue(BucketKey(xBin, zBin), out list))
                    continue;
                for (int i = 0; i < list.Count; i++)
                    AddCandidate(list[i]);
            }
            // Extremely large authored cells are not replicated across a huge
            // number of hash buckets. Their bounds are queried exactly.
            for (int i = 0, count = largeCells?.Count ?? 0; i < count; i++)
            {
                LargeCell cell = largeCells[i];
                if (Math.Abs((double)x - cell.x) <= (double)radius + cell.halfX &&
                    Math.Abs((double)z - cell.z) <= (double)radius + cell.halfZ)
                    AddCandidate(cell.index);
            }
            if (preserveSourceOrder && candidateCount > 1)
            {
                // Dense queries already tagged a substantial part of the source.
                // Walking those tags emits the exact ordered subset without sorting.
                if (candidateCount >= 16 && candidateCount >= visited.Length / 4)
                {
                    int write = 0;
                    for (int i = 0; i < visited.Length; i++)
                        if (visited[i] == generation) candidates[write++] = i;
                }
                else if (candidateCount <= 64)
                {
                    // Array.Sort allocates on the tested Mono runtime. Nearby
                    // supplies and bushes arrive in short, partially ordered runs.
                    // Bound insertion sort so large sparse queries keep O(n log n).
                    for (int i = 1; i < candidateCount; i++)
                    {
                        int value = candidates[i], j = i;
                        while (j > 0 && candidates[j - 1] > value)
                        {
                            candidates[j] = candidates[j - 1];
                            j--;
                        }
                        candidates[j] = value;
                    }
                }
                else Array.Sort(candidates, 0, candidateCount);
            }
            return candidateCount;
        }

        internal int CandidateAt(int ordinal) { return candidates[ordinal]; }
    }

}
