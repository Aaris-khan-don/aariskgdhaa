using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview
{
    // The loot world is stationary. Store one strip per nearby weapon in
    // its local space and expand the strips towards the camera in the vertex
    // shader. Camera turns never invalidate the geometry or upload matrices.
    [DisallowMultipleComponent, DefaultExecutionOrder(350)]
    internal sealed class AarisLootBeaconBatch : MonoBehaviour
    {
        private readonly List<AarisWeaponPickup> visible = new List<AarisWeaponPickup>(40);
        private readonly List<Vector3> points = new List<Vector3>(160);
        private readonly List<Vector2> offsets = new List<Vector2>(160);
        private readonly List<int> indices = new List<int>(240);
        private Mesh mesh;
        private Material paint;
        private MeshRenderer display;
        private bool dirty;

        internal static void Install(GameObject world)
        {
            Shader shader = AarisShaderCache.Find("Aaris/Loot Beacons");
            if (shader == null || !shader.isSupported) return;
            var batch = world.AddComponent<AarisLootBeaconBatch>();
            batch.mesh = new Mesh { name = "Nearby loot markers" };
            batch.mesh.MarkDynamic();
            batch.paint = new Material(shader) { name = "Nearby loot glow" };
            world.AddComponent<MeshFilter>().sharedMesh = batch.mesh;
            var renderer = batch.display = world.AddComponent<MeshRenderer>();
            renderer.enabled = false;
            renderer.sharedMaterial = batch.paint;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
        }

        internal void SetVisible(AarisWeaponPickup pickup, bool show)
        {
            if (show)
            {
                if (visible.Contains(pickup)) return;
                visible.Add(pickup);
            }
            else if (!visible.Remove(pickup)) return;
            dirty = true;
        }

        private void LateUpdate()
        {
            if (!dirty) return;
            dirty = false;
            points.Clear();
            offsets.Clear();
            indices.Clear();
            for (int i = 0; i < visible.Count; ++i)
            {
                AarisWeaponPickup pickup = visible[i];
                if (pickup == null || !pickup.isActiveAndEnabled || pickup.IsConsumed) continue;
                // The floor model follows the support normal, including
                // on slopes. Keep the endpoints of the original local line.
                pickup.transform.GetLocalPositionAndRotation(out Vector3 root, out Quaternion rotation);
                Vector3 up = rotation * Vector3.up;
                int start = points.Count;
                Vector3 bottom = root + up * .05f, top = root + up * .32f;
                points.Add(bottom); points.Add(bottom); points.Add(top); points.Add(top);
                offsets.Add(new Vector2(-.020f, 0f)); offsets.Add(new Vector2(.020f, 0f));
                offsets.Add(new Vector2(-.005f, 1f)); offsets.Add(new Vector2(.005f, 1f));
                indices.Add(start); indices.Add(start + 2); indices.Add(start + 1);
                indices.Add(start + 2); indices.Add(start + 3); indices.Add(start + 1);
            }
            display.enabled = points.Count > 0;
            if (!display.enabled) return;
            mesh.Clear();
            mesh.SetVertices(points);
            mesh.SetUVs(0, offsets);
            mesh.SetTriangles(indices, 0);
            Bounds bounds = mesh.bounds;
            bounds.Expand(.05f); // camera-facing width in either direction
            mesh.bounds = bounds;
        }

        private void OnDestroy()
        {
            if (mesh != null) Destroy(mesh);
            if (paint != null) Destroy(paint);
        }
    }
}
