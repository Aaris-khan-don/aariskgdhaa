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
        private const float WindMargin = 0.50f;

        [SerializeField] private TextAsset placements;
        [SerializeField] private Mesh mesh;
        [SerializeField] private Material material;

        private readonly Plane[] planes = new Plane[6];
        private readonly Matrix4x4[] visible = new Matrix4x4[BatchSize];
        private Bush[] bushes;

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
            bushes = loaded;
            RenderPipelineManager.beginCameraRendering += Submit;
        }

        private void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= Submit;
            bushes = null;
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
            for (int i = 0; i < bushes.Length; i++)
            {
                ref readonly Bush bush = ref bushes[i];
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

        private bool InFrustum(in Bush bush)
        {
            foreach (Plane plane in planes)
                if (plane.GetDistanceToPoint(bush.centre) < -bush.radius) return false;
            return true;
        }
    }
}
