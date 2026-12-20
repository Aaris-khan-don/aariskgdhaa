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
        }

        public const int RootBytes = 6, Cells = 8;
        private const int PatchCapacity = Cells * Cells;
        private const int BatchSize = 192;
        // The shader retires the last tips at 72 m. Keep an extra patch
        // resident around the entire camera, even behind the player.
        private const float Outer = 72f;
        private const int Side = 15;
        private static readonly int RangeId = Shader.PropertyToID("_AarisGrassInvRangeSq");

        // The island bake supplies one layer. Keep the normal native range
        // when the device, material or scene cannot draw the replacement.
        private static AarisDistantGrass activeLayer;
        internal static bool Available => !ReferenceEquals(activeLayer, null);

        [SerializeField] private Tile[] tiles;
        [SerializeField] private Material material;
        private Mesh tuft;
        private Matrix4x4[] resident, batch;
        private Plane[] planes;
        private Slot[] slots;
        private int visibleCount;
        private Bounds visibleBounds;
        private RenderParams draw;
#if UNITY_EDITOR
        public int CandidateTufts { get; private set; }
        public int SubmittedTufts { get; private set; }
        public int SubmittedBatches { get; private set; }
        public int BulkSplitTufts { get; private set; }
#endif

        private struct Slot
        {
            public int tile, patch, count;
            public Bounds bounds;
        }

        public void Configure(Tile[] source, Material blades)
        {
            tiles = source;
            material = blades;
        }

        private void OnEnable()
        {
            if (tiles == null || tiles.Length == 0 || !SystemInfo.supportsInstancing ||
                !material || !material.enableInstancing || !material.shader.isSupported) return;
            if (slots == null)
            {
                slots = new Slot[Side * Side];
                resident = new Matrix4x4[slots.Length * PatchCapacity];
                batch = new Matrix4x4[BatchSize];
                planes = new Plane[6];
                tuft = CreateTuft();
            }
            draw = new RenderParams(material) {
                layer = gameObject.layer, shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false, lightProbeUsage = LightProbeUsage.Off,
                reflectionProbeUsage = ReflectionProbeUsage.Off,
                motionVectorMode = MotionVectorGenerationMode.ForceNoMotion
            };
            RenderPipelineManager.beginCameraRendering += Submit;
            activeLayer = this;
        }

        private void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= Submit;
            if (ReferenceEquals(activeLayer, this)) activeLayer = null;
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
            CandidateTufts = SubmittedTufts = SubmittedBatches = BulkSplitTufts = 0;
#endif
            if (!camera || camera.cameraType != CameraType.Game || camera.orthographic ||
                (camera.cullingMask & (1 << draw.layer)) == 0) return;
            float inverseRangeSq = Shader.GetGlobalFloat(RangeId);
            if (!(inverseRangeSq > 0f)) return;

            Vector3 eye = camera.transform.position;
            GeometryUtility.CalculateFrustumPlanes(camera, planes);
            draw.camera = camera;
            visibleCount = 0;
            for (int i = 0; i < tiles.Length; ++i)
            {
                ref Tile tile = ref tiles[i];
                if (!tile.terrain || !tile.terrain.isActiveAndEnabled || !tile.terrain.drawTreesAndFoliage) continue;
                Vector3 origin = tile.terrain.transform.position;
                Vector3 local = eye - origin;
                float step = tile.patchSize;
                int cx = Mathf.FloorToInt(local.x / step), cz = Mathf.FloorToInt(local.z / step);
                int radius = Mathf.CeilToInt(Outer / step) + 1;
                int x0 = Mathf.Max(0, cx - radius), x1 = Mathf.Min(tile.columns - 1, cx + radius);
                int z0 = Mathf.Max(0, cz - radius), z1 = Mathf.Min(tile.columns - 1, cz + radius);
                if (x1 < x0 || z1 < z0 || local.y > tile.height + Outer || local.y < -Outer) continue;
                int baseX = Mathf.RoundToInt(origin.x / step), baseZ = Mathf.RoundToInt(origin.z / step);
                for (int z = z0; z <= z1; ++z)
                for (int x = x0; x <= x1; ++x)
                {
                    int patch = z * tile.columns + x;
                    int first = tile.offsets[patch], end = tile.offsets[patch + 1];
                    if (first == end) continue;
                    // Adjacent island tiles share one rolling cache. A turn
                    // only changes submission, never which roots are prepared.
                    int slot = Wrap(baseZ + z) * Side + Wrap(baseX + x);
                    ref Slot cell = ref slots[slot];
                    int start = slot * PatchCapacity;
                    if (cell.tile != i + 1 || cell.patch != patch)
                    {
                        cell.tile = i + 1;
                        cell.patch = patch;
                        cell.count = (end - first) / RootBytes;
                        Fill(ref cell, start, in tile, first, end, origin + new Vector3(x * step, 0f, z * step));
                    }
                    float nearestSq = cell.bounds.SqrDistance(eye);
                    if (nearestSq > Outer * Outer ||
                        !GeometryUtility.TestPlanesAABB(planes, cell.bounds)) continue;
#if UNITY_EDITOR
                    CandidateTufts += cell.count;
#endif
                    AppendPatch(in cell, start, eye, nearestSq, inverseRangeSq);
                }
            }
            if (visibleCount > 0) Flush();
        }

        // The shader collapses every vertex onto the root outside its fade
        // interval. Keep those roots resident for turns and scope changes,
        // but don't submit 72 vertices per invisible tuft to each pass.
        private void AppendPatch(in Slot cell, int start, Vector3 eye, float nearestSq, float inverseRangeSq)
        {
            Vector3 delta = cell.bounds.center - eye;
            Vector3 extent = cell.bounds.extents;
            float x = Mathf.Abs(delta.x) + extent.x;
            float y = Mathf.Abs(delta.y) + extent.y;
            float z = Mathf.Abs(delta.z) + extent.z;
            float farthestSq = x * x + y * y + z * z;
            // Leave a small rounding margin at both shader cutoffs.
            if (farthestSq * inverseRangeSq < .2499f) return;
            if (nearestSq * inverseRangeSq >= .25f && farthestSq <= Outer * Outer)
            {
                // Every root is already known to be eligible. Even when the
                // patch straddles a batch boundary, copy two contiguous spans
                // instead of re-testing up to 64 root distances.
                AppendFullyVisiblePatch(in cell, start);
                return;
            }

            // Filter boundary patches and use the remaining room in each
            // batch, including when one patch straddles two draw calls.
            bool included = false;
            for (int k = start; k < start + cell.count; ++k)
            {
                ref readonly Matrix4x4 m = ref resident[k];
                float dx = m.m03 - eye.x, dy = m.m13 - eye.y, dz = m.m23 - eye.z;
                float d2 = dx * dx + dy * dy + dz * dz;
                if (IsCollapsed(d2, inverseRangeSq)) continue;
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

        private static bool IsCollapsed(float distanceSquared, float inverseRangeSq) =>
            distanceSquared * inverseRangeSq < .2499f ||
            distanceSquared > Outer * Outer + 1f;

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

        private static int Wrap(int value) => (value % Side + Side) % Side;

        private void Fill(ref Slot cell, int start, in Tile tile, int first, int end, Vector3 corner)
        {
            byte[] data = tile.roots;
            float scale = tile.patchSize / 256f, dy = tile.height / 65535f;
            float low = float.PositiveInfinity, high = float.NegativeInfinity;
            for (int k = first; k < end; k += RootBytes)
            {
                float y = corner.y + (data[k + 2] | data[k + 3] << 8) * dy;
                ref Matrix4x4 m = ref resident[start++];
                m.m00 = m.m22 = data[k + 4] * (1f / 128f);
                m.m11 = data[k + 5] * (1f / 255f);
                m.m03 = corner.x + (data[k] + .5f) * scale;
                m.m13 = y;
                m.m23 = corner.z + (data[k + 1] + .5f) * scale;
                m.m33 = 1f;
                low = Mathf.Min(low, y);
                high = Mathf.Max(high, y);
            }
            float half = tile.patchSize * .5f;
            cell.bounds = new Bounds(new Vector3(corner.x + half, (low + high) * .5f, corner.z + half),
                new Vector3(tile.patchSize + 3f, high - low + 3f, tile.patchSize + 3f));
        }

        private void Flush()
        {
#if UNITY_EDITOR
            SubmittedTufts += visibleCount;
            SubmittedBatches++;
#endif
            draw.worldBounds = visibleBounds;
            Graphics.RenderMeshInstanced(draw, tuft, 0, batch, visibleCount);
            visibleCount = 0;
        }

        // Tapered, double-sided triangles. Different azimuths avoid a flat
        // camera-facing card and cost no texture fetch or transparency pass.
        private static Mesh CreateTuft()
        {
            const int blades = 24;
            var positions = new Vector3[blades * 3];
            var triangles = new int[positions.Length];
            for (int i = 0; i < blades; ++i)
            {
                float angle = i * 2.399963f;
                Vector3 outwards = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                Vector3 root = outwards * (.42f * Mathf.Sqrt((i + .5f) / blades));
                Vector3 across = new Vector3(-outwards.z, 0f, outwards.x) * (.035f + .009f * (i % 3));
                positions[3*i] = root - across - Vector3.up * .15f;
                positions[3*i+1] = root + across - Vector3.up * .15f;
                positions[3*i+2] = root + outwards * .09f + Vector3.up * (.58f + .06f * (i * 5 % 8));
            }
            for (int i = 0; i < triangles.Length; ++i) triangles[i] = i;
            var mesh = new Mesh { name = "Aaris distant grass", vertices = positions, triangles = triangles };
            mesh.UploadMeshData(true);
            return mesh;
        }
    }
}
