using System;
using UnityEngine;

namespace Aaris.MapReview
{
    /// <summary>
    /// Authored solid pieces of one static architectural MeshCollider. The
    /// persistent collider remains authoritative near the player; its identical
    /// boxes preserve open doors/windows for distant shot and movement tests.
    /// This component never enables colliders and has no per-frame behaviour.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class AarisArchitecturalCover : MonoBehaviour
    {
        public const int MaximumShapes = 192;

        [Serializable]
        public struct BoxShape
        {
            public Vector3 center;
            public Vector3 size;
            public Quaternion rotation;

            public BoxShape(Vector3 center, Vector3 size, Quaternion rotation)
            {
                this.center = center;
                this.size = size;
                this.rotation = rotation;
            }
        }

        [SerializeField] private BoxShape[] shapes = Array.Empty<BoxShape>();

        private struct PreparedBox
        {
            internal Matrix4x4 worldToShape;
            internal Vector3 extents;
            internal float uniformInverseScale;
            // Same two vectors as Bounds. A virtual step checks the floor
            // and two capsule samples against nearby pieces of a house.
            // Form the static limits once and the moving limits once per
            // query. Keep the inclusive comparisons of Bounds.Intersects.
            internal Vector3 min, max;

            internal bool Intersects(in Vector3 low, in Vector3 high) =>
                min.x <= high.x && max.x >= low.x &&
                min.z <= high.z && max.z >= low.z &&
                min.y <= high.y && max.y >= low.y;
        }

        // Both the shape transforms and the owning collider's inverse transform
        // are captured during the streamer's static index build, never per ray.
        private PreparedBox[] prepared;
        private FootprintIndex footprints;

        // Each small probe looks up its low XZ corner. A shape is indexed
        // from (min - Span) to max, so even a probe straddling a cell edge
        // visits every possible overlap once, in authored order. Wider probes
        // and small structures take the original exhaustive path.
        private sealed class FootprintIndex
        {
            internal const float Span = .75f;
            private const int Side = 4;
            private readonly float left, back, scaleX, scaleZ;
            private readonly int[] starts = new int[Side * Side + 1];
            internal readonly byte[] pieces; // MaximumShapes is 192.

            internal FootprintIndex(PreparedBox[] boxes)
            {
                Vector3 lo = boxes[0].min, hi = boxes[0].max;
                for (int i = 1; i < boxes.Length; i++)
                {
                    lo = Vector3.Min(lo, boxes[i].min);
                    hi = Vector3.Max(hi, boxes[i].max);
                }
                left = lo.x;
                back = lo.z;
                scaleX = Side / Mathf.Max(1f, hi.x - left);
                scaleZ = Side / Mathf.Max(1f, hi.z - back);
                // Count, prefix-sum, then fill backwards using the same array
                // as write cursors. Nothing is allocated during movement.
                for (int i = 0; i < boxes.Length; i++) Insert(in boxes[i], i, false);
                for (int c = 1; c < starts.Length; c++) starts[c] += starts[c - 1];
                pieces = new byte[starts[Side * Side]];
                for (int i = boxes.Length - 1; i >= 0; i--) Insert(in boxes[i], i, true);
            }

            private static int Cell(float v) => !(v > 0f) ? 0 : v >= Side ? Side - 1 : (int)v;
            private int X(float x) => Cell((x - left) * scaleX);
            private int Z(float z) => Cell((z - back) * scaleZ);

            private void Insert(in PreparedBox box, int index, bool fill)
            {
                // A width rounded down to Span can otherwise miss an exact
                // boundary. Extra candidates still pass the exact box test.
                const float paddedSpan = Span + .0001f;
                int x0 = X(box.min.x - paddedSpan), x1 = X(box.max.x);
                int z0 = Z(box.min.z - paddedSpan), z1 = Z(box.max.z);
                for (int z = z0; z <= z1; z++)
                    for (int x = x0; x <= x1; x++)
                    {
                        int cell = z * Side + x;
                        if (fill) pieces[--starts[cell]] = (byte)index;
                        else starts[cell]++;
                    }
            }

            internal void Range(in Vector3 low, out int begin, out int end)
            {
                int cell = Z(low.z) * Side + X(low.x);
                begin = starts[cell];
                end = starts[cell + 1];
            }
        }

        private byte[] Candidates(in Vector3 low, in Vector3 high, out int begin, out int end)
        {
            if (footprints != null && high.x - low.x <= FootprintIndex.Span &&
                high.z - low.z <= FootprintIndex.Span)
            {
                footprints.Range(in low, out begin, out end);
                return footprints.pieces;
            }
            begin = 0;
            end = prepared.Length;
            return null;
        }

        // Read the baked home solids even when the nearby-collider streamer
        // has temporarily disabled this house. No world queries or mesh reads.
        internal bool TryGetRoomFloor(out Vector3 center, out float width, out float depth, out float partition)
        {
            center = default;
            width = depth = partition = 0f;
            if (!ValidCount(shapes)) return false;
            BoxShape slab = shapes[0];
            Transform root = transform;
            Vector3 scale = root.lossyScale;
            if (!ValidShape(slab) || !Finite(scale)) return false;
            float slabWidth = slab.size.x * Mathf.Abs(scale.x);
            float slabDepth = slab.size.z * Mathf.Abs(scale.z);
            if (!Finite(slabWidth) || !Finite(slabDepth) ||
                !(slabWidth >= 5.5f && slabDepth >= 7.6f && Mathf.Abs(slab.size.y * scale.y - .7f) < .02f))
                return false;
            Vector3 localCenter = slab.center + Vector3.up * (slab.size.y * .5f);
            float coveredWidth = slabWidth, divider = 0f;
            for (int i = 1; i < shapes.Length; i++)
            {
                BoxShape wall = shapes[i];
                // The breached masonry house has an uncovered strip down
                // one side. Limit the footprint to its actual ceiling slab.
                if (wall.size.z >= slab.size.z && wall.size.x < slab.size.x &&
                    wall.size.x >= slab.size.x * .7f && wall.size.y * scale.y < .25f &&
                    Mathf.Abs((wall.center.y - slab.center.y) * scale.y - 3.47f) < .04f)
                {
                    // Choose the narrowest covering slab once, independent
                    // of partition order and duplicate ceiling pieces.
                    float candidate = wall.size.x * Mathf.Abs(scale.x);
                    if (candidate < coveredWidth)
                    {
                        localCenter.x = wall.center.x;
                        coveredWidth = candidate;
                    }
                }
                float z = (wall.center.z - slab.center.z) * Mathf.Abs(scale.z);
                if (divider == 0f && Mathf.Abs(z - slabDepth * .12f) < .02f &&
                    wall.size.y * scale.y > 2.9f && wall.size.x * Mathf.Abs(scale.x) > 1f &&
                    wall.size.z * Mathf.Abs(scale.z) < .35f) divider = z;
            }
            Vector3 worldCenter = root.TransformPoint(localCenter);
            if (!Finite(worldCenter)) return false;
            center = worldCenter;
            width = coveredWidth;
            depth = slabDepth;
            partition = divider;
            return true;
        }

        public int ShapeCount => shapes != null ? shapes.Length : 0;
        internal bool HasPreparedShapes => prepared != null && prepared.Length > 0;

        /// <summary>
        /// Called by the editor baker before indexing. Supply the same local
        /// solids used to build the collider mesh, including slab/stairwell gaps.
        /// Takes a defensive copy; malformed serialized data instead falls back
        /// to the streamer's conservative legacy cover query.
        /// </summary>
        public void SetShapes(BoxShape[] authoredShapes)
        {
            if (!ValidCount(authoredShapes))
                throw new ArgumentException("Architectural cover requires 1 to 192 solid boxes.",
                    nameof(authoredShapes));
            for (int i = 0; i < authoredShapes.Length; i++)
                if (!ValidShape(authoredShapes[i]))
                    throw new ArgumentException("Architectural cover contains an invalid solid box.",
                        nameof(authoredShapes));
            shapes = (BoxShape[])authoredShapes.Clone();
            Invalidate();
        }

        private void OnValidate() => Invalidate();

        private void Invalidate()
        {
            prepared = null;
            footprints = null;
        }

        internal bool PrepareCachedGeometry(Matrix4x4 worldToLocal, Bounds colliderBounds)
        {
            Invalidate();
            if (!ValidCount(shapes) || !Finite(worldToLocal) ||
                !Finite(colliderBounds.center) || !Finite(colliderBounds.extents) ||
                colliderBounds.size.x <= 0f || colliderBounds.size.y <= 0f ||
                colliderBounds.size.z <= 0f)
                return false;
            float determinant = worldToLocal.determinant;
            if (!Finite(determinant) || Mathf.Abs(determinant) < 1e-12f) return false;

            // Bad or stale metadata must not claim a doorway outside the actual
            // collider's indexed bounds. Allow only float-rounding tolerance.
            Vector3 min = colliderBounds.min, max = colliderBounds.max;
            float tolerance = Mathf.Max(.005f, colliderBounds.extents.magnitude * .0001f);
            for (int i = 0; i < shapes.Length; i++)
            {
                BoxShape shape = shapes[i];
                if (!ValidShape(shape)) return false;
                Quaternion rotation = UnitRotation(shape.rotation);
                Vector3 e = shape.size * .5f;
                Vector3 x = rotation * new Vector3(e.x, 0f, 0f);
                Vector3 y = rotation * new Vector3(0f, e.y, 0f);
                Vector3 z = rotation * new Vector3(0f, 0f, e.z);
                Vector3 rotatedExtent = new Vector3(
                    Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
                    Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
                    Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z));
                Vector3 shapeMin = shape.center - rotatedExtent;
                Vector3 shapeMax = shape.center + rotatedExtent;
                if (!Finite(shapeMin) || !Finite(shapeMax) ||
                    shapeMin.x < min.x - tolerance || shapeMax.x > max.x + tolerance ||
                    shapeMin.y < min.y - tolerance || shapeMax.y > max.y + tolerance ||
                    shapeMin.z < min.z - tolerance || shapeMax.z > max.z + tolerance)
                    return false;
            }

            var cache = new PreparedBox[shapes.Length];
            for (int i = 0; i < shapes.Length; i++)
            {
                BoxShape shape = shapes[i];
                Quaternion inverseRotation = Quaternion.Inverse(UnitRotation(shape.rotation));
                Matrix4x4 inverse = Matrix4x4.Rotate(inverseRotation) *
                    Matrix4x4.Translate(-shape.center) * worldToLocal;
                if (!Finite(inverse)) return false;
                Vector3 cx = inverse.MultiplyVector(Vector3.right);
                Vector3 cy = inverse.MultiplyVector(Vector3.up);
                Vector3 cz = inverse.MultiplyVector(Vector3.forward);
                float scale = cx.magnitude;
                float toleranceSquared = scale * scale * .0001f;
                bool uniform = Mathf.Abs(cy.sqrMagnitude - cx.sqrMagnitude) <= toleranceSquared &&
                    Mathf.Abs(cz.sqrMagnitude - cx.sqrMagnitude) <= toleranceSquared &&
                    Mathf.Abs(Vector3.Dot(cx, cy)) <= toleranceSquared &&
                    Mathf.Abs(Vector3.Dot(cx, cz)) <= toleranceSquared &&
                    Mathf.Abs(Vector3.Dot(cy, cz)) <= toleranceSquared;
                Matrix4x4 toWorld = inverse.inverse;
                Vector3 extent = shape.size * .5f;
                Vector3 wx = toWorld.MultiplyVector(Vector3.right * extent.x);
                Vector3 wy = toWorld.MultiplyVector(Vector3.up * extent.y);
                Vector3 wz = toWorld.MultiplyVector(Vector3.forward * extent.z);
                Vector3 worldExtent = new Vector3(Mathf.Abs(wx.x) + Mathf.Abs(wy.x) + Mathf.Abs(wz.x),
                    Mathf.Abs(wx.y) + Mathf.Abs(wy.y) + Mathf.Abs(wz.y),
                    Mathf.Abs(wx.z) + Mathf.Abs(wy.z) + Mathf.Abs(wz.z));
                if (!Finite(toWorld) || !Finite(worldExtent)) return false;
                Bounds bounds = new Bounds(toWorld.MultiplyPoint3x4(Vector3.zero), worldExtent * 2f);
                if (!Finite(bounds.min) || !Finite(bounds.max)) return false;
                cache[i] = new PreparedBox { worldToShape = inverse,
                    extents = extent, uniformInverseScale = uniform ? scale : 0f,
                    min = bounds.min, max = bounds.max };
            }
            if (cache.Length >= 24) footprints = new FootprintIndex(cache);
            prepared = cache;
            return true;
        }

        internal bool RaycastPrepared(Ray ray, float maximumDistance, out float distance) =>
            RaycastBoxes(ray, maximumDistance, true, out distance);

        // The island fixture runs the same local intersection test exhaustively.
        private bool RaycastBoxes(Ray ray, float maximumDistance, bool filter, out float distance)
        {
            distance = maximumDistance;
            if (!HasPreparedShapes || !Finite(maximumDistance) || maximumDistance < 0f)
                return false;
            Vector3 start = ray.origin, heading = ray.direction;
            if (!Finite(start) || !Finite(heading)) { distance = 0f; return true; }
            // One reciprocal per axis per ray. Cull whole pieces before
            // transforming the ray twice for each wall, stair and slab.
            Vector3 inverse = new Vector3(Reciprocal(heading.x), Reciprocal(heading.y),
                Reciprocal(heading.z));
            bool localRay = filter && start.sqrMagnitude <= 4096f * 4096f && maximumDistance <= 4096f;
            bool found = false;
            for (int i = 0; i < prepared.Length; i++)
            {
                ref PreparedBox shape = ref prepared[i];
                if (localRay && shape.uniformInverseScale > 0f)
                {
                    float first = 0f, last = distance;
                    if (!MayCross(start.y, inverse.y, shape.min.y, shape.max.y, ref first, ref last) ||
                        !MayCross(start.x, inverse.x, shape.min.x, shape.max.x, ref first, ref last) ||
                        !MayCross(start.z, inverse.z, shape.min.z, shape.max.z, ref first, ref last))
                        continue;
                }
                Vector3 origin = shape.worldToShape.MultiplyPoint3x4(start);
                Vector3 direction = shape.worldToShape.MultiplyVector(heading);
                // Unexpected numeric overflow cannot create a clear firing lane.
                if (!Finite(origin) || !Finite(direction)) { distance = 0f; return true; }
                float enter = 0f, exit = distance;
                // Do not normalize this transformed direction. Keeping the ray
                // parameter unchanged yields WORLD distances under rotations,
                // mirrored/nonuniform scale, and affine parent transforms.
                if (!Slab(origin.x, direction.x, shape.extents.x, ref enter, ref exit) ||
                    !Slab(origin.y, direction.y, shape.extents.y, ref enter, ref exit) ||
                    !Slab(origin.z, direction.z, shape.extents.z, ref enter, ref exit))
                    continue;
                distance = enter;
                found = true;
                // Starting in a real solid blocks immediately; starting inside
                // the HOUSE bounds alone does not, because each box is tested.
                if (distance == 0f) return true;
            }
            return found;
        }

        // Use a sentinel for axes with negligible travel instead of dividing
        // by zero or forming an unstable reciprocal.
        private static float Reciprocal(float direction) =>
            Mathf.Abs(direction) < 1e-7f ? 0f : 1f / direction;

        private static bool MayCross(float origin, float inverse, float low, float high,
            ref float first, ref float last)
        {
            const float padding = .02f;
            if (inverse == 0f)
            {
                // A horizontal patrol ray cannot reach another floor, nor can
                // a vertical footstep probe reach a wall outside its column.
                // The localRay limit bounds drift to 4096 * 1e-7 m. Allow an
                // extra millimetre on both sides and leave the interval intact.
                const float parallelPadding = padding + .001f;
                return origin >= low - parallelPadding && origin <= high + parallelPadding;
            }
            float a = (low - padding - origin) * inverse;
            float b = (high + padding - origin) * inverse;
            if (inverse < 0f) { float swap = a; a = b; b = swap; }
            if (a > first) first = a;
            if (b < last) last = b;
            return first <= last;
        }

        // Exact separating-axis test of the world AABB against each authored
        // solid. Transform all three probe edges, preserving parent shear and
        // nonuniform scale. The building's empty interior is never a solid.
        internal bool OverlapsBoundsPrepared(Bounds probe)
        {
            if (!HasPreparedShapes || !Finite(probe.center) || !Finite(probe.extents))
                return true;
            Vector3 low = probe.min, high = probe.max;
            byte[] pieces = Candidates(in low, in high, out int begin, out int end);
            for (int j = begin; j < end; j++)
            {
                int i = pieces == null ? j : pieces[j];
                if (prepared[i].Intersects(in low, in high) &&
                    BoxOverlaps(in prepared[i], probe)) return true;
            }
            return false;
        }

        private static bool BoxOverlaps(in PreparedBox box, Bounds probe)
        {
            Vector3 center = box.worldToShape.MultiplyPoint3x4(probe.center);
            Vector3 e = probe.extents;
            Vector3 x = box.worldToShape.MultiplyVector(new Vector3(e.x, 0f, 0f));
            Vector3 y = box.worldToShape.MultiplyVector(new Vector3(0f, e.y, 0f));
            Vector3 z = box.worldToShape.MultiplyVector(new Vector3(0f, 0f, e.z));
            if (!Finite(center) || !Finite(x) || !Finite(y) || !Finite(z)) return true;
            Vector3 extent = box.extents;
            if (Separated(Vector3.right, center, extent, x, y, z) ||
                Separated(Vector3.up, center, extent, x, y, z) ||
                Separated(Vector3.forward, center, extent, x, y, z) ||
                Separated(Vector3.Cross(x, y), center, extent, x, y, z) ||
                Separated(Vector3.Cross(y, z), center, extent, x, y, z) ||
                Separated(Vector3.Cross(z, x), center, extent, x, y, z)) return false;
            for (int axis = 0; axis < 3; axis++)
            {
                Vector3 a = axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward;
                if (Separated(Vector3.Cross(a, x), center, extent, x, y, z) ||
                    Separated(Vector3.Cross(a, y), center, extent, x, y, z) ||
                    Separated(Vector3.Cross(a, z), center, extent, x, y, z)) return false;
            }
            return true;
        }

        private static bool Separated(Vector3 axis, Vector3 center, Vector3 extent,
            Vector3 x, Vector3 y, Vector3 z)
        {
            float radius = Mathf.Abs(axis.x) * extent.x + Mathf.Abs(axis.y) * extent.y +
                Mathf.Abs(axis.z) * extent.z + Mathf.Abs(Vector3.Dot(axis, x)) +
                Mathf.Abs(Vector3.Dot(axis, y)) + Mathf.Abs(Vector3.Dot(axis, z));
            return Mathf.Abs(Vector3.Dot(axis, center)) > radius + .00001f;
        }

        // Virtual rivals use the same 1.8m / .31m upright capsule as their
        // physical receiver. Rounded feet clear a walkable sloped surface;
        // a rectangular probe would incorrectly collide with every ramp.
        internal bool OverlapsCapsulePrepared(Vector3 feet, float radius, float height)
        {
            if (!HasPreparedShapes || !Finite(feet) || !Finite(radius) || !Finite(height) ||
                radius <= 0f || height < radius * 2f) return true;
            Vector3 bottom = feet + Vector3.up * radius;
            Vector3 top = feet + Vector3.up * (height - radius);
            Bounds capsuleBounds = new Bounds(feet + Vector3.up * (height * .5f),
                new Vector3(radius * 2f, height, radius * 2f));
            Vector3 low = capsuleBounds.min, high = capsuleBounds.max;
            if (!Finite(low) || !Finite(high)) return true;
            byte[] pieces = Candidates(in low, in high, out int begin, out int end);
            for (int j = begin; j < end; j++)
            {
                int i = pieces == null ? j : pieces[j];
                if (!prepared[i].Intersects(in low, in high)) continue;
                ref PreparedBox box = ref prepared[i];
                if (box.uniformInverseScale <= 0f)
                {
                    // Baked houses require uniform scale. Unexpected sheared
                    // imports remain conservatively solid, never transparent.
                    if (BoxOverlaps(in box, capsuleBounds)) return true;
                    continue;
                }
                Vector3 a = box.worldToShape.MultiplyPoint3x4(bottom);
                Vector3 b = box.worldToShape.MultiplyPoint3x4(top);
                if (!Finite(a) || !Finite(b)) return true;
                float localRadius = Mathf.Max(0f, radius - .001f) * box.uniformInverseScale;
                if (SegmentBoxDistanceSquared(a, b, box.extents) < localRadius * localRadius)
                    return true;
            }
            return false;
        }

        // Squared distance from a segment to an AABB. The distance function is
        // quadratic between its six face crossings; solve each bounded interval
        // analytically. No allocations, raycasts, iterative physics or GC.
        private static float SegmentBoxDistanceSquared(Vector3 a, Vector3 b, Vector3 extent)
        {
            Vector3 direction = b - a;
            float minimum = float.PositiveInfinity;
            float start = 0f;
            for (int interval = 0; interval < 7; interval++)
            {
                float end = 1f;
                for (int axis = 0; axis < 3; axis++)
                {
                    float d = direction[axis];
                    if (Mathf.Abs(d) < 1e-12f) continue;
                    float first = (-extent[axis] - a[axis]) / d;
                    float second = (extent[axis] - a[axis]) / d;
                    if (first > start + 1e-7f && first < end) end = first;
                    if (second > start + 1e-7f && second < end) end = second;
                }
                float midpoint = (start + end) * .5f;
                float quadratic = 0f, linear = 0f;
                for (int axis = 0; axis < 3; axis++)
                {
                    float value = a[axis] + direction[axis] * midpoint;
                    if (value >= -extent[axis] && value <= extent[axis]) continue;
                    float face = value < 0f ? -extent[axis] : extent[axis];
                    quadratic += direction[axis] * direction[axis];
                    linear += direction[axis] * (a[axis] - face);
                }
                float t = quadratic > 1e-12f ? Mathf.Clamp(-linear / quadratic, start, end) : start;
                Vector3 point = a + direction * t;
                float dx = Mathf.Max(0f, Mathf.Abs(point.x) - extent.x);
                float dy = Mathf.Max(0f, Mathf.Abs(point.y) - extent.y);
                float dz = Mathf.Max(0f, Mathf.Abs(point.z) - extent.z);
                minimum = Mathf.Min(minimum, dx * dx + dy * dy + dz * dz);
                if (minimum == 0f || end >= 1f) break;
                start = end;
            }
            return minimum;
        }

        internal bool TrySupportHeightPrepared(Vector3 feet, float maximumRise,
            float maximumDrop, out float height)
        {
            height = float.NegativeInfinity;
            if (!HasPreparedShapes || !Finite(feet) || !Finite(maximumRise) ||
                !Finite(maximumDrop) || maximumRise < 0f || maximumDrop < 0f) return false;
            Vector3 origin = feet + Vector3.up * maximumRise;
            Bounds supportProbe = new Bounds(feet + Vector3.up * ((maximumRise - maximumDrop) * .5f),
                new Vector3(.002f, maximumRise + maximumDrop, .002f));
            Vector3 low = supportProbe.min, high = supportProbe.max;
            if (!Finite(origin) || !Finite(low) || !Finite(high)) return false;
            byte[] pieces = Candidates(in low, in high, out int begin, out int end);
            for (int j = begin; j < end; j++)
            {
                int i = pieces == null ? j : pieces[j];
                if (!prepared[i].Intersects(in low, in high)) continue;
                ref PreparedBox box = ref prepared[i];
                Vector3 localOrigin = box.worldToShape.MultiplyPoint3x4(origin);
                if (!Finite(localOrigin)) continue;
                Vector3 direction = box.worldToShape.MultiplyVector(Vector3.down);
                float enter = 0f, exit = maximumRise + maximumDrop;
                Vector3 normal = Vector3.zero;
                bool hit = true;
                for (int axis = 0; axis < 3; axis++)
                {
                    float o = localOrigin[axis], d = direction[axis], e = box.extents[axis];
                    if (Mathf.Abs(d) < 1e-12f)
                    {
                        if (o < -e || o > e) { hit = false; break; }
                        continue;
                    }
                    float near = (-e - o) / d, far = (e - o) / d;
                    if (near > far) { float swap = near; near = far; far = swap; }
                    if (near >= enter)
                    {
                        enter = near;
                        normal = Vector3.zero;
                        normal[axis] = d > 0f ? -1f : 1f;
                    }
                    exit = Mathf.Min(exit, far);
                    if (enter > exit) { hit = false; break; }
                }
                if (!hit || normal.sqrMagnitude < .5f) continue;
                Vector3 worldNormal = box.worldToShape.transpose.MultiplyVector(normal).normalized;
                if (!(worldNormal.y >= .7314f)) continue; // Physical capsule's 43-degree limit.
                float surface = origin.y - enter;
                if (Finite(surface)) height = Mathf.Max(height, surface);
            }
            return !float.IsNegativeInfinity(height);
        }

        private static bool Slab(float origin, float direction, float extent,
            ref float enter, ref float exit)
        {
            if (direction == 0f) return origin >= -extent && origin <= extent;
            float near = (-extent - origin) / direction;
            float far = (extent - origin) / direction;
            if (near > far) { float swap = near; near = far; far = swap; }
            enter = Mathf.Max(enter, near);
            exit = Mathf.Min(exit, far);
            return enter <= exit;
        }

        private static bool ValidCount(BoxShape[] value) =>
            value != null && value.Length > 0 && value.Length <= MaximumShapes;

        private static bool ValidShape(BoxShape shape)
        {
            if (!Finite(shape.center) || !Finite(shape.size) ||
                shape.size.x <= 0f || shape.size.y <= 0f || shape.size.z <= 0f ||
                !Finite(shape.rotation.x) || !Finite(shape.rotation.y) ||
                !Finite(shape.rotation.z) || !Finite(shape.rotation.w)) return false;
            float norm = shape.rotation.x * shape.rotation.x +
                shape.rotation.y * shape.rotation.y +
                shape.rotation.z * shape.rotation.z + shape.rotation.w * shape.rotation.w;
            return Finite(norm) && norm > 1e-12f;
        }

        private static Quaternion UnitRotation(Quaternion value)
        {
            float norm = Mathf.Sqrt(value.x * value.x + value.y * value.y +
                value.z * value.z + value.w * value.w);
            return new Quaternion(value.x / norm, value.y / norm, value.z / norm, value.w / norm);
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
        private static bool Finite(Matrix4x4 value)
        {
            for (int i = 0; i < 16; i++) if (!Finite(value[i])) return false;
            return true;
        }
    }
}
