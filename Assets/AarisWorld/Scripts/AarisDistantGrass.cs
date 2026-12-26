using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview
{
    // One sparse, depth-writing silhouette per painted detail cell. The Android
    // scene processor supplies the roots. No terrain queries or objects per
    // blade, and no change to collision, sight lines or tactical bush scatter.
    [DisallowMultipleComponent]
    public sealed class AarisDistantGrass : MonoBehaviour
    {
        [Serializable]
        public struct Tile
        {
            public Terrain terrain;
            public int columns;
            public float patchSize, height;
            public int[] offsets;
            public byte[] roots;
            // Conservative min/max high bytes of the same baked elevations.
            public byte[] heightBands;
            // Maximum packed tuft radius per patch, rounded up in 1/32 m units.
            public byte[] scopePadding;
        }

        public const int RootBytes = 6, Cells = 8;
        private const int PatchCapacity = Cells * Cells;
        private const int BatchSize = 192;
        // The wide view stays resident in all directions. Only the narrow
        // lens can read beyond this square and it never evicts a near slot.
        private const float Outer = 72f;
        private const int Side = 15;
        private const float MaxScopeRange = 260f;
        private const float ScopePadding = 4f;
        private static readonly int FadeId = Shader.PropertyToID("_AarisGrassFarFade");
        private Camera scopeCamera;
        private float drawRange, drawRangeSq;

        internal static void SetScopeCamera(Camera camera)
        {
            if (Available) activeLayer.scopeCamera = camera;
        }

        // Bound the horizontal sector even for an unusually wide aspect.
        // The same continuous lens motion that magnifies a root brings in
        // its silhouette. A 2x sight and all non-aim cameras stay at 72 m.
        private static float ScopeRange(float verticalFov, float aspect)
        {
            if (!(verticalFov > 0f && verticalFov < 30f && aspect > 0f)) return Outer;
            float tangent = Mathf.Tan(verticalFov * (.5f * Mathf.Deg2Rad));
            float range = Mathf.Lerp(Outer, MaxScopeRange, (.268f - tangent) / .196f);
            return Mathf.Max(Outer, Mathf.Min(range, Mathf.Sqrt(11000f / (tangent * aspect))));
        }
        private static readonly int RangeId = Shader.PropertyToID("_AarisGrassInvRangeSq");
        internal static readonly int CanopyId = Shader.PropertyToID("_AarisPaintedCanopies");

        // The island bake supplies one layer. Keep the normal native range
        // when the device, material or scene cannot draw the replacement.
        private static AarisDistantGrass activeLayer;
        internal static bool Available => !ReferenceEquals(activeLayer, null);

        [SerializeField] private Tile[] tiles;
        [SerializeField] private Material material;
        private Mesh tuft;
        private Matrix4x4[] resident, batch;
        private Plane[] planes;
        private RowPlane[] scopeEdges;
        private Slot[] slots, scopeSlots;
        private uint[] scopeUse;
        private byte[] scopeHints;
        private uint scopePass;
        private int nearSide;
        private int visibleCount;
        public int SubmittedTufts { get; private set; }
        public int SubmittedBatches { get; private set; }
        private Bounds visibleBounds;
        private RenderParams draw;
#if UNITY_EDITOR
        public int ScopeCandidates { get; private set; }
        public int ScopeSkipped { get; private set; }
        public int ScopeDecodedRoots { get; private set; }
        public int ScopeReusedRoots { get; private set; }
        public int NearDecodedRoots { get; private set; }
        public int CandidateTufts { get; private set; }
        public int BulkSplitTufts { get; private set; }
        public int OutsideViewTufts { get; private set; }
#endif

        private struct Slot
        {
            public int tile, patch, count;
            public Bounds bounds;
            public float radius;
        }

        public void Configure(Tile[] source, Material blades)
        {
            tiles = source;
            material = blades;
            if (resident != null && tiles != null) PartitionSlots();
        }

        private static int NearRadius(float step) => Mathf.CeilToInt(Outer / step) + 1;

        // Reserve the entire wide view in both axes, even behind the
        // camera. The island needs 13x13 entries. Its remaining 57 can
        // retain scoped patches across pans. At the minimum 12 m step
        // all 15x15 near entries are needed, leaving one scratch entry.
        private void PartitionSlots()
        {
            int radius = 0;
            foreach (var tile in tiles) radius = Math.Max(radius, NearRadius(tile.patchSize));
            nearSide = Math.Min(Side, 2 * radius + 1);
            slots = new Slot[nearSide * nearSide];
            scopeSlots = new Slot[Side * Side + 1 - slots.Length];
            scopeUse = new uint[scopeSlots.Length];
            // At most 226 matrix slots. One byte per hint, reset with the partition.
            scopeHints = new byte[1024];
        }

        private void OnEnable()
        {
            if (tiles == null || tiles.Length == 0 || !SystemInfo.supportsInstancing ||
                !material || !material.enableInstancing || !material.shader.isSupported) return;
            if (slots == null)
            {
                PartitionSlots();
                resident = new Matrix4x4[(Side * Side + 1) * PatchCapacity];
                batch = new Matrix4x4[BatchSize];
                planes = new Plane[6];
                scopeEdges = new RowPlane[4];
                tuft = CreateTuft();
            }
            drawRange = 0f;
            draw = new RenderParams(material) {
                matProps = new MaterialPropertyBlock(),
                layer = gameObject.layer, shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false, lightProbeUsage = LightProbeUsage.Off,
                reflectionProbeUsage = ReflectionProbeUsage.Off,
                motionVectorMode = MotionVectorGenerationMode.ForceNoMotion
            };
            RenderPipelineManager.beginCameraRendering += Submit;
            activeLayer = this;
            Shader.SetGlobalFloat(CanopyId, 1f);
        }

        private void OnDisable()
        {
            scopeCamera = null;
            RenderPipelineManager.beginCameraRendering -= Submit;
            if (!ReferenceEquals(activeLayer, this)) return;
            activeLayer = null;
            Shader.SetGlobalFloat(CanopyId, 0f);
        }

        private void OnDestroy()
        {
            if (!tuft) return;
            if (Application.isPlaying) Destroy(tuft);
            else DestroyImmediate(tuft);
        }

        private void Submit(ScriptableRenderContext context, Camera camera)
        {
#if UNITY_EDITOR
            ScopeCandidates = ScopeSkipped = 0;
            NearDecodedRoots = ScopeDecodedRoots = ScopeReusedRoots = 0;
            CandidateTufts = BulkSplitTufts = OutsideViewTufts = 0;
#endif
            SubmittedTufts = SubmittedBatches = 0;
            if (!camera || camera.cameraType != CameraType.Game || camera.orthographic ||
                (camera.cullingMask & (1 << draw.layer)) == 0) return;
            float inverseRangeSq = Shader.GetGlobalFloat(RangeId);
            if (!(inverseRangeSq > 0f)) return;

            long started = AarisMobilePerfOverlay.BeginSection();
            float range = ReferenceEquals(camera, scopeCamera)
                ? ScopeRange(camera.fieldOfView, camera.aspect) : Outer;
            if (range != drawRange)
            {
                drawRange = range;
                drawRangeSq = range * range;
                float start = range * (50f / Outer);
                draw.matProps.SetVector(FadeId, new Vector4(start * start,
                    1f / (drawRangeSq - start * start), 0f, 0f));
            }
            Vector3 eye = camera.transform.position;
            GeometryUtility.CalculateFrustumPlanes(camera, planes);
            draw.camera = camera;
            if (range > Outer) unchecked { ++scopePass; }
            visibleCount = 0;
            // Warm the remaining corners of the near square gradually for
            // a future zoom. Share this allowance across all four tiles.
            int sparePatches = 2;
            for (int i = 0; i < tiles.Length; ++i)
            {
                ref Tile tile = ref tiles[i];
                if (!tile.terrain || !tile.terrain.isActiveAndEnabled || !tile.terrain.drawTreesAndFoliage) continue;
                Vector3 origin = tile.terrain.transform.position;
                Vector3 local = eye - origin;
                float step = tile.patchSize;
                float warmReach = range + step * .5f;
                float heightUnit = tile.height * (256f / 65535f);
                int cx = Mathf.FloorToInt(local.x / step), cz = Mathf.FloorToInt(local.z / step);
                int nearRadius = NearRadius(step);
                int radius = range > Outer ? Mathf.CeilToInt(range / step) + 1 : nearRadius;
                int x0 = Mathf.Max(0, cx - radius), x1 = Mathf.Min(tile.columns - 1, cx + radius);
                int z0 = Mathf.Max(0, cz - radius), z1 = Mathf.Min(tile.columns - 1, cz + radius);
                if (x1 < x0 || z1 < z0 || local.y > tile.height + range || local.y < -range) continue;
                int baseX = Mathf.RoundToInt(origin.x / step), baseZ = Mathf.RoundToInt(origin.z / step);
                bool scoped = radius > nearRadius;
                if (scoped) PrepareRows(planes, scopeEdges, origin, step, tile.height);
                for (int z = z0; z <= z1; ++z)
                {
                    int firstX = x0, lastX = x1;
                    if (scoped)
                    {
                        ClipRow(scopeEdges, z, cx, cz, nearRadius, ref firstX, ref lastX);
#if UNITY_EDITOR
                        ScopeCandidates += x1 - x0 + 1;
                        ScopeSkipped += x1 - x0 + 1 - Math.Max(0, lastX - firstX + 1);
#endif
                    }
                    if (firstX > lastX) continue;
                    int row = Wrap(baseZ + z) * nearSide;
                    int column = Wrap(baseX + firstX);
                    for (int x = firstX; x <= lastX; ++x, column = column + 1 == nearSide ? 0 : column + 1)
                    {
                        int patch = z * tile.columns + x;
                        int first = tile.offsets[patch], end = tile.offsets[patch + 1];
                        if (first == end) continue;
                        if (scoped && (Math.Abs(x - cx) > nearRadius || Math.Abs(z - cz) > nearRadius))
                        {
                            AppendScopePatch(in tile, i, patch, first, end, origin + new Vector3(x * step, 0f, z * step),
                                eye, inverseRangeSq);
                            continue;
                        }
                        // Adjacent island tiles share one rolling cache. A turn
                        // only changes submission, never which roots are prepared.
                        int slot = row + column;
                        ref Slot cell = ref slots[slot];
                        int start = slot * PatchCapacity;
                        if (cell.tile != i + 1 || cell.patch != patch)
                        {
                            // During descent the tile maximum can be hundreds
                            // of metres above this patch. Read two baked bytes
                            // before expanding up to 64 matrices. Never evict a
                            // resident slot for a patch we are skipping.
                            if (range == Outer && tile.heightBands != null &&
                                patch * 2 + 1 < tile.heightBands.Length)
                            {
                                float high = (tile.heightBands[patch * 2 + 1] + 1) * heightUnit;
                                if (local.y > high + warmReach) continue;
                                float low = tile.heightBands[patch * 2] * heightUnit;
                                Vector3 centre = new Vector3((x + .5f) * step,
                                    (low + high) * .5f, (z + .5f) * step);
                                if (!ScopeRootsInRange(centre - local, step * .5f,
                                    (high - low) * .5f, warmReach * warmReach))
                                {
                                    if (sparePatches == 0) continue;
                                    sparePatches--;
                                }
                            }
                            cell.tile = i + 1;
                            cell.patch = patch;
                            cell.count = (end - first) / RootBytes;
#if UNITY_EDITOR
                            NearDecodedRoots += cell.count;
#endif
                            Fill(ref cell, start, in tile, first, end, origin + new Vector3(x * step, 0f, z * step));
                        }
                        AppendPatch(in cell, start, eye, inverseRangeSq, checkFrustum: true);
                    }
                }
            }
            if (visibleCount > 0) Flush();
            AarisMobilePerfOverlay.EndSection(started, AarisMobilePerfOverlay.Section.Grass,
                SubmittedTufts, SubmittedBatches, range);
        }

        // A zoomed camera can reach across 2,209 patches at the smallest
        // supported step. Project the four side planes onto that tile once.
        // For a patch (x,z), a*x + b*z + c bounds the greatest signed
        // distance of ANY point of its padded elevation band. Only negative
        // maxima can be rejected. This also works for pitch, roll and seams.
        private struct RowPlane
        {
            internal float a, b, c;
        }

        private static void PrepareRows(Plane[] source, RowPlane[] edges, Vector3 origin,
            float step, float height)
        {
            // Maximum possible end of the inclusive high-byte band.
            float top = height * (65536f / 65535f);
            for (int i = 0; i < edges.Length; ++i)
            {
                Vector3 n = source[i].normal;
                float support = step * (Mathf.Max(n.x, 0f) + Mathf.Max(n.z, 0f)) +
                    top * Mathf.Max(n.y, 0f) +
                    ScopePadding * (Mathf.Abs(n.x) + Mathf.Abs(n.y) + Mathf.Abs(n.z));
                edges[i] = new RowPlane { a = n.x * step, b = n.z * step,
                    c = source[i].GetDistanceToPoint(origin) + support + .02f };
            }
        }

        private static void ClipRow(RowPlane[] edges, int z, int cx, int cz, int nearRadius,
            ref int first, ref int last)
        {
            int left = first, right = last;
            for (int i = 0; i < edges.Length; ++i)
            {
                ref readonly RowPlane edge = ref edges[i];
                float offset = edge.b * z + edge.c;
                // Divide only when the line crosses this interval. Constant
                // and near-parallel planes never produce an unbounded index.
                bool outsideLeft = edge.a * left + offset < 0f;
                bool outsideRight = edge.a * right + offset < 0f;
                if (outsideLeft && outsideRight) { left = last + 1; right = first - 1; break; }
                if (outsideLeft) left = Mathf.FloorToInt(-offset / edge.a);
                if (outsideRight) right = Mathf.CeilToInt(-offset / edge.a);
            }
            // Keep all nearby patches resident even behind the lens. A flick
            // or ADS release must not trigger a second round of decoding.
            if (Math.Abs(z - cz) <= nearRadius)
            {
                left = Math.Min(left, cx - nearRadius);
                right = Math.Max(right, cx + nearRadius);
            }
            first = Math.Max(first, left);
            last = Math.Min(last, right);
        }

        // A held scope can revisit more than fifty patches. Start at the
        // last known slot but verify both tags: the hint is shared across
        // rows and tiles and may refer to an evicted patch.
        private int SelectScopeSlot(int tileIndex, int patch, int patchCount)
        {
            int capacity = scopeSlots.Length;
            if (capacity == 1) return 0;
            int key = patch + tileIndex * patchCount;
            ref byte hint = ref scopeHints[key & (scopeHints.Length - 1)];
            ref readonly Slot recent = ref scopeSlots[hint];
            if (recent.tile == tileIndex + 1 && recent.patch == patch) return hint;

            int index = key % capacity;
            int stride = 2 + 3 * ((key / capacity) & 7);
            int victim = index;
            int cheapest = int.MaxValue;
            for (int probe = 0; probe < 16; ++probe)
            {
                ref readonly Slot cell = ref scopeSlots[index];
                // End a miss early during rapid turns. If all candidates
                // are from this view or the last, retain the denser ones.
                if (cell.tile == 0 || (cell.tile == tileIndex + 1 && cell.patch == patch) ||
                    unchecked(scopePass - scopeUse[index]) > 1)
                {
                    victim = index;
                    break;
                }
                if (cell.count < cheapest)
                {
                    cheapest = cell.count;
                    victim = index;
                }
                index += stride;
                if (index >= capacity) index -= capacity;
            }
            hint = (byte)victim;
            return victim;
        }

        // The narrow cone can cross a different terrain or an unloaded
        // near-cache row. Test the entire patch before decoding any root.
        // A collision only costs a decode. Submitted matrices are already
        // copied to the batch and the near cache cannot be displaced.
        private void AppendScopePatch(in Tile tile, int tileIndex, int patch, int first, int end,
            Vector3 corner, Vector3 eye, float inverseRangeSq)
        {
            float unit = tile.height * (256f / 65535f);
            float low = tile.heightBands[patch * 2] * unit;
            float high = (tile.heightBands[patch * 2 + 1] + 1) * unit;
            float half = tile.patchSize * .5f;
            Vector3 centre = corner + new Vector3(half, (low + high) * .5f, half);
            // The fade uses the root, even for a wide canopy. Reject a whole
            // band beyond the last possible root before selecting a slot.
            if (!ScopeRootsInRange(centre - eye, half, (high - low) * .5f, drawRangeSq)) return;
            // Reject empty margins before they can evict a useful scope slot.
            // Older tiles retain the full envelope used by ClipRow.
            float padding = tile.scopePadding != null && patch < tile.scopePadding.Length &&
                tile.scopePadding[patch] != 0 ? tile.scopePadding[patch] * (1f / 32f) : ScopePadding;
            var bounds = new Bounds(centre,
                new Vector3(tile.patchSize + 2f * padding, high - low + 2f * padding,
                    tile.patchSize + 2f * padding));
            if (!GeometryUtility.TestPlanesAABB(planes, bounds)) return;
            int slot = SelectScopeSlot(tileIndex, patch, tile.offsets.Length - 1);
            scopeUse[slot] = scopePass;
            ref Slot cell = ref scopeSlots[slot];
            int start = slots.Length * PatchCapacity;
            start += slot * PatchCapacity;
            bool cached = cell.tile == tileIndex + 1 && cell.patch == patch;
            if (!cached)
            {
                cell.tile = tileIndex + 1;
                cell.patch = patch;
                cell.count = (end - first) / RootBytes;
                Fill(ref cell, start, in tile, first, end, corner);
            }
#if UNITY_EDITOR
            if (cached) ScopeReusedRoots += cell.count;
            else ScopeDecodedRoots += cell.count;
#endif
            // The scoped height band already passed the frustum before decoding.
            AppendPatch(in cell, start, eye, inverseRangeSq, checkFrustum: false);
        }

        private const float RootMargin = .02f;

        // The high-byte band contains every decoded elevation. Leave the
        // same rounding margin and squared-distance tolerance as RootRange.
        private static bool ScopeRootsInRange(Vector3 delta, float half, float rise, float outerSq)
        {
            float x = Mathf.Max(0f, Mathf.Abs(delta.x) - (half + RootMargin));
            float y = Mathf.Max(0f, Mathf.Abs(delta.y) - (rise + RootMargin));
            float z = Mathf.Max(0f, Mathf.Abs(delta.z) - (half + RootMargin));
            return x * x + y * y + z * z <= outerSq + 1f;
        }

        // The shader fades by root position. Undo only the cylinder
        // expansion from Fill, keeping its rounding margin.
        // The frustum and draw bounds still include the entire silhouette.
        private static bool RootRange(Vector3 delta, Vector3 extent, float radius,
            float inverseRangeSq, float drawRangeSq, out bool allInRange)
        {
            float expansion = radius - RootMargin;
            float ex = extent.x - expansion, ey = extent.y - expansion, ez = extent.z - expansion;
            float ax = Mathf.Abs(delta.x), ay = Mathf.Abs(delta.y), az = Mathf.Abs(delta.z);
            float x = Mathf.Max(0f, ax - ex);
            float y = Mathf.Max(0f, ay - ey);
            float z = Mathf.Max(0f, az - ez);
            float nearestSq = x * x + y * y + z * z;
            // Corners of the resident square are often outside the fade.
            // Do not compute the far corner for an already rejected patch.
            if (nearestSq > drawRangeSq + 1f)
            {
                allInRange = false;
                return false;
            }
            x = ax + ex;
            y = ay + ey;
            z = az + ez;
            float farthestSq = x * x + y * y + z * z;
            allInRange = nearestSq * inverseRangeSq >= .25f && farthestSq <= drawRangeSq;
            return !(farthestSq * inverseRangeSq < .2499f);
        }

        private void AppendPatch(in Slot cell, int start, Vector3 eye, float inverseRangeSq, bool checkFrustum)
        {
            // Fade depends on roots, not blade tips. Classify once before
            // testing the expanded near silhouette against the camera.
            if (!RootRange(cell.bounds.center - eye, cell.bounds.extents, cell.radius,
                    inverseRangeSq, drawRangeSq, out bool allInRange)) return;
            if (checkFrustum && !GeometryUtility.TestPlanesAABB(planes, cell.bounds)) return;
#if UNITY_EDITOR
            CandidateTufts += cell.count;
#endif
            int edge = CuttingPlane(cell.bounds, cell.radius, out int other);
            if (edge < 0 && allInRange)
            {
                // Every root is already known to be eligible. Even when the
                // patch straddles a batch boundary, copy two contiguous spans
                // instead of re-testing up to 64 root distances.
                AppendFullyVisiblePatch(in cell, start);
                return;
            }

            // Filter boundary patches and use the remaining room in each
            // batch, including when one patch straddles two draw calls.
            Plane plane = edge < 0 ? default : planes[edge];
            Plane second = other < 0 ? default : planes[other];
            bool included = false;
            for (int k = start; k < start + cell.count; ++k)
            {
                ref readonly Matrix4x4 m = ref resident[k];
                // A patch can cross a side plane without crossing a fade boundary.
                if (!allInRange)
                {
                    float dx = m.m03 - eye.x, dy = m.m13 - eye.y, dz = m.m23 - eye.z;
                    float d2 = dx * dx + dy * dy + dz * dz;
                    if (IsCollapsed(d2, inverseRangeSq, drawRangeSq)) continue;
                }
                if ((edge >= 0 && OutsidePlane(in m, in plane)) ||
                    (other >= 0 && OutsidePlane(in m, in second)))
                {
#if UNITY_EDITOR
                    OutsideViewTufts++;
#endif
                    continue;
                }
                if (visibleCount == BatchSize)
                {
                    Flush();
                    included = false;
                }
                if (!included)
                {
                    IncludePatch(cell.bounds);
                    included = true;
                }
                batch[visibleCount++] = m;
            }
        }

        // At narrow FOV a patch often crosses two sides. Bound the work
        // to those two, retaining the bulk copy for wholly interior patches.
        private int CuttingPlane(Bounds bounds, float radius, out int other)
        {
            Vector3 centre = bounds.center;
            float closest = float.PositiveInfinity, next = float.PositiveInfinity;
            int edge = other = -1;
            for (int i = 0; i < 4; ++i)
            {
                float distance = planes[i].GetDistanceToPoint(centre);
                if (distance >= next) continue;
                if (distance < closest)
                {
                    next = closest;
                    other = edge;
                    closest = distance;
                    edge = i;
                }
                else
                {
                    next = distance;
                    other = i;
                }
            }
            // OutsidePlane can reject only a root on the negative side.
            // Use the same padded root box as RootRange, leaving the full
            // silhouette bounds intact for frustum culling and draw calls.
            Vector3 extent = bounds.extents - Vector3.one * (radius - RootMargin);
            if (next >= 0f && next >= ProjectedExtent(extent, planes[other].normal)) other = -1;
            if (closest < 0f || closest < ProjectedExtent(extent, planes[edge].normal)) return edge;
            // A farther, more horizontal plane may still cut the patch.
            edge = other;
            other = -1;
            return edge;
        }

        private static float ProjectedExtent(Vector3 extent, Vector3 normal) =>
            extent.x * Mathf.Abs(normal.x) + extent.y * Mathf.Abs(normal.y) + extent.z * Mathf.Abs(normal.z);

        // A tall shrub must not give every short tuft in the patch its
        // radius. Test the root first, then its own conservative envelope.
        // Both rotations and the entire width fade fit this cylinder.
        private static bool OutsidePlane(in Matrix4x4 m, in Plane plane)
        {
            Vector3 n = plane.normal;
            float d = m.m03 * n.x + m.m13 * n.y + m.m23 * n.z + plane.distance + .02f;
            if (d >= 0f) return false;
            float widthSq = m.m00 * m.m00 + m.m02 * m.m02;
            return d * d > widthSq * (.55f * .55f) + m.m11 * m.m11;
        }

        private static bool IsCollapsed(float distanceSquared, float inverseRangeSq, float outerSq) =>
            distanceSquared * inverseRangeSq < .2499f ||
            distanceSquared > outerSq + 1f;

        private void AppendFullyVisiblePatch(in Slot cell, int start)
        {
            int first = Math.Min(BatchSize - visibleCount, cell.count);
            if (first > 0)
            {
                IncludePatch(cell.bounds);
                Array.Copy(resident, start, batch, visibleCount, first);
                visibleCount += first;
            }
            int remaining = cell.count - first;
            if (remaining == 0) return;
#if UNITY_EDITOR
            BulkSplitTufts += cell.count;
#endif
            // The first copy filled the old batch (or it was already full).
            // A patch is at most 64 roots, so the remainder fits one batch.
            Flush();
            IncludePatch(cell.bounds);
            Array.Copy(resident, start + first, batch, 0, remaining);
            visibleCount = remaining;
        }

        private void IncludePatch(Bounds bounds)
        {
            if (visibleCount == 0) visibleBounds = bounds;
            else visibleBounds.Encapsulate(bounds);
        }

        private int Wrap(int value)
        {
            int index = value % nearSide;
            return index < 0 ? index + nearSide : index;
        }

        private void Fill(ref Slot cell, int start, in Tile tile, int first, int end, Vector3 corner)
        {
            byte[] data = tile.roots;
            float scale = tile.patchSize / 256f, dy = tile.height / 65535f;
            float low = float.PositiveInfinity, high = float.NegativeInfinity;
            float radiusSq = 0f;
            for (int k = first; k < end; k += RootBytes)
            {
                float y = corner.y + (data[k + 2] | data[k + 3] << 8) * dy;
                ref Matrix4x4 m = ref resident[start++];
                // Encode the palette as proper rotations about Y. Grass uses
                // 0/180 degrees, bush/twig +/-90 and red/heather 45/135. No extra
                // property arrays or draw per material. Reset both axes when
                // a rolling slot changes between grass and shrubs.
                int w = data[k + 4], h = data[k + 5];
                bool shrub = h >= 128, diagonal = h >= 192;
                float width = (w & 127) * (shrub ? 6.4f / 127f : 1.6f / 127f);
                float axis = diagonal ? .70710678f * width : width;
                float signedAxis = w >= 128 ? -axis : axis;
                m.m00 = m.m22 = shrub && !diagonal ? 0f : signedAxis;
                m.m02 = diagonal ? axis : shrub ? signedAxis : 0f;
                m.m20 = -m.m02;
                m.m11 = shrub ? (h & 63) * .05f : h * (.72f / 127f);
                // Both mesh profiles lie inside a cylinder of radius .55
                // and height 1. Account for the widest and tallest roots.
                radiusSq = Mathf.Max(radiusSq, width * width * (.55f * .55f) + m.m11 * m.m11);
                m.m03 = corner.x + (data[k] + .5f) * scale;
                m.m13 = y;
                m.m23 = corner.z + (data[k + 1] + .5f) * scale;
                m.m33 = 1f;
                low = Mathf.Min(low, y);
                high = Mathf.Max(high, y);
            }
            cell.radius = Mathf.Sqrt(radiusSq) + RootMargin;
            float half = tile.patchSize * .5f;
            float padding = cell.radius * 2f;
            cell.bounds = new Bounds(new Vector3(corner.x + half, (low + high) * .5f, corner.z + half),
                new Vector3(tile.patchSize + padding, high - low + padding, tile.patchSize + padding));
        }

        private void Flush()
        {
            SubmittedTufts += visibleCount;
            SubmittedBatches++;
            draw.worldBounds = visibleBounds;
            Graphics.RenderMeshInstanced(draw, tuft, 0, batch, visibleCount);
            visibleCount = 0;
        }

        // Tapered, double-sided triangles. Different azimuths avoid a flat
        // camera-facing card and cost no texture fetch or transparency pass.
        private static Mesh CreateTuft()
        {
            const int blades = 16;
            var positions = new Vector3[blades * 3];
            var crown = new Vector3[positions.Length];
            var ranks = new Vector3[positions.Length];
            var triangles = new int[positions.Length];
            for (int i = 0; i < blades; ++i)
            {
                // A triangle shares one threshold. Rotate this permutation
                // by the painted root's seed in the vertex shader.
                float rank = ((i * 7) % blades) / (float)blades;
                float angle = i * 2.399963f;
                Vector3 outwards = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                Vector3 root = outwards * (.42f * Mathf.Sqrt((i + .5f) / blades));
                ranks[3*i] = ranks[3*i+1] = ranks[3*i+2] = new Vector3(root.x, root.z, rank);
                Vector3 across = new Vector3(-outwards.z, 0f, outwards.x) * (.052f + .014f * (i % 3));
                positions[3*i] = root - across - Vector3.up * .15f;
                positions[3*i+1] = root + across - Vector3.up * .15f;
                positions[3*i+2] = root + outwards * .09f + Vector3.up * (.58f + .06f * (i * 5 % 8));
                // Stagger leafy ends and gaps around the crown. Joining
                // every triangle at the pivot makes a solid, identical
                // polygon on the skyline and a dark band across ferns.
                Vector3 side = new Vector3(-outwards.z, 0f, outwards.x);
                Vector3 spread = side * (.055f + .018f * (i % 4));
                Vector3 stem = outwards * (.07f + .037f * (i % 5));
                float reach = .19f + .046f * (i * 3 % 8);
                crown[3*i] = stem - spread + Vector3.up * (.12f * (i % 3) - .05f);
                crown[3*i+1] = stem + spread + Vector3.up * (.22f + .08f * (i % 4));
                crown[3*i+2] = outwards * reach + Vector3.up * (1.14f - reach - .055f * (i % 3));
            }
            for (int i = 0; i < triangles.Length; ++i) triangles[i] = i;
            var mesh = new Mesh { name = "Aaris distant grass", vertices = positions, triangles = triangles };
            mesh.SetUVs(0, crown);
            mesh.SetUVs(1, ranks);
            mesh.UploadMeshData(true);
            return mesh;
        }
    }
}
