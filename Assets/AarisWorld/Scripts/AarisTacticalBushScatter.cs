using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview
{
    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class AarisTacticalBushScatter : MonoBehaviour
    {
        private const int PlacementFormat = 0x31304241; // AB01
        private const int PlacementStride = 6 * sizeof(float);
        private const int BatchSize = 96;
        // The longest authored rifle range is 480m, including on the lowest
        // graphics tier. Scopes and distance caps for grass cannot remove cover.
        private const float CoverDistance = 600f;
        private const float GridCellMetres = 160f;
        private const float QueryTravelMetres = 32f;
        private const float WindMargin = 0.50f;

        [SerializeField] private TextAsset placements;
        [SerializeField] private Mesh mesh;
        [SerializeField] private Material material;

        private readonly Plane[] planes = new Plane[6];
        private readonly Matrix4x4[] visible = new Matrix4x4[BatchSize];
        private MaterialPropertyBlock coverProperties;
        private Bush[] bushes;
        private AarisChunkSpatialIndex spatialIndex;
        private Vector2 queryOrigin;
        private int candidateCount;
        private bool hasCandidates;

        private readonly struct Bush
        {
            internal readonly Matrix4x4 matrix;
            internal readonly Vector3 centre;
            internal readonly float radius;
            internal readonly float cullDistanceSquared;

            internal Bush(Bounds bounds, Vector3 position, float width, float height, float yaw)
            {
                var scale = new Vector3(width, height, width);
                matrix = Matrix4x4.TRS(position, Quaternion.Euler(0f, yaw, 0f), scale);
                centre = matrix.MultiplyPoint3x4(bounds.center);
                radius = Vector3.Scale(bounds.extents, scale).magnitude + WindMargin;
                float cullDistance = CoverDistance + radius;
                cullDistanceSquared = cullDistance * cullDistance;
            }
        }

        private void OnEnable()
        {
            if (!SystemInfo.supportsInstancing || placements == null || mesh == null ||
                material == null || !material.enableInstancing)
                return;
            byte[] data = placements.bytes;
            using var reader = new BinaryReader(new MemoryStream(data, false));
            if (data.Length < 8 || reader.ReadInt32() != PlacementFormat) return;
            int count = reader.ReadInt32();
            if (count <= 0 || (data.Length - 8) % PlacementStride != 0 ||
                (data.Length - 8) / PlacementStride != count)
                return;

            var loaded = new Bush[count];
            Bounds bounds = mesh.bounds;
            for (int i = 0; i < count; ++i)
            {
                var position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                float width = reader.ReadSingle();
                float height = reader.ReadSingle();
                float yaw = reader.ReadSingle();
                if (!float.IsFinite(position.x) || !float.IsFinite(position.y) ||
                    !float.IsFinite(position.z) || !float.IsFinite(yaw) ||
                    !float.IsFinite(width) || width <= 0f || !float.IsFinite(height) || height <= 0f)
                    return;
                loaded[i] = new Bush(bounds, position, width, height, yaw);
            }
            // A camera can travel 32 m before the expanded XZ query needs rebuilding.
            // Index the wind-expanded sphere footprint so edge bushes stay eligible.
            if (loaded.Length > BatchSize)
            {
                spatialIndex = new AarisChunkSpatialIndex(loaded.Length, GridCellMetres);
                for (int i = 0; i < loaded.Length; i++)
                {
                    ref readonly Bush bush = ref loaded[i];
                    spatialIndex.Add(i, bush.centre.x, bush.centre.z, bush.radius, bush.radius);
                }
            }
            bushes = loaded;
            // This mesh shares the terrain graph but is never represented
            // in the painted detail layer. Keep rifle cover at full size.
            coverProperties ??= new MaterialPropertyBlock();
            coverProperties.SetFloat(AarisDistantGrass.CanopyId, 0f);
            RenderPipelineManager.beginCameraRendering += Submit;
        }

        private void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= Submit;
            bushes = null;
            spatialIndex = null;
            hasCandidates = false;
        }

        private void Submit(ScriptableRenderContext context, Camera camera)
        {
            if (bushes == null || camera == null ||
                (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView) ||
                (camera.cullingMask & (1 << gameObject.layer)) == 0)
                return;

            GeometryUtility.CalculateFrustumPlanes(camera, planes);
            Vector3 eye = camera.transform.position;
            var render = new RenderParams(material)
            {
                camera = camera,
                matProps = coverProperties,
                layer = gameObject.layer,
                renderingLayerMask = 257,
                receiveShadows = true,
                shadowCastingMode = ShadowCastingMode.Off,
                motionVectorMode = MotionVectorGenerationMode.ForceNoMotion,
                reflectionProbeUsage = ReflectionProbeUsage.Off,
                lightProbeUsage = LightProbeUsage.Off
            };
            int count = 0;
            Bounds batchBounds = default;
            int candidates = NearbyCandidates(eye);
            int limit = candidates < 0 ? bushes.Length : candidates;
            for (int i = 0; i < limit; i++)
            {
                int index = candidates < 0 ? i : spatialIndex.CandidateAt(i);
                ref readonly Bush bush = ref bushes[index];
                if ((bush.centre - eye).sqrMagnitude > bush.cullDistanceSquared || !InFrustum(bush))
                    continue;
                var bounds = new Bounds(bush.centre, Vector3.one * (2f * bush.radius));
                if (count == 0) batchBounds = bounds;
                else batchBounds.Encapsulate(bounds);
                visible[count++] = bush.matrix;
                if (count == BatchSize)
                {
                    render.worldBounds = batchBounds;
                    Graphics.RenderMeshInstanced(render, mesh, 0, visible, count);
                    count = 0;
                }
            }
            if (count > 0)
            {
                render.worldBounds = batchBounds;
                Graphics.RenderMeshInstanced(render, mesh, 0, visible, count);
            }
        }

        private int NearbyCandidates(Vector3 eye)
        {
            // Small sets (including single-bush Editor previews) are cheaper to scan.
            if (spatialIndex == null || bushes.Length <= BatchSize) return -1;
            Vector2 position = new Vector2(eye.x, eye.z);
            if (!hasCandidates || (position - queryOrigin).sqrMagnitude > QueryTravelMetres * QueryTravelMetres)
            {
                candidateCount = spatialIndex.Query(eye.x, eye.z, CoverDistance + QueryTravelMetres,
                    preserveSourceOrder: true);
                queryOrigin = position;
                hasCandidates = true;
            }
            return candidateCount;
        }

        private bool InFrustum(in Bush bush)
        {
            foreach (Plane plane in planes)
                if (plane.GetDistanceToPoint(bush.centre) < -bush.radius) return false;
            return true;
        }
    }
}
