using UnityEngine;

namespace Aaris.MapReview
{
    /// <summary>
    /// Original imported part bounds in this baked renderer's local space.
    /// Keeping the part corners preserves equip sizing and floor clearance after
    /// any rotation; rotating a single merged AABB would enlarge those bounds.
    /// Passive data, queried only by the existing cold equip/spawn bounds pass.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public sealed class AarisBakedWeaponBounds : MonoBehaviour
    {
        [SerializeField, HideInInspector] private Mesh bakedMesh;
        [SerializeField, HideInInspector] private Vector3[] sourceBoundsCorners;

        internal bool TryMeasure(Transform measurementRoot, Mesh actualMesh,
            out Bounds bounds)
        {
            bounds = default(Bounds);
            if (measurementRoot == null || bakedMesh == null || actualMesh != bakedMesh ||
                sourceBoundsCorners == null || sourceBoundsCorners.Length < 8 ||
                sourceBoundsCorners.Length > 4096 || (sourceBoundsCorners.Length & 7) != 0)
                return false;

            for (int i = 0; i < sourceBoundsCorners.Length; i++)
            {
                Vector3 corner = sourceBoundsCorners[i];
                if (!Finite(corner)) return false;
                Vector3 point = measurementRoot.InverseTransformPoint(
                    transform.TransformPoint(corner));
                if (!Finite(point)) return false;
                if (i == 0) bounds = new Bounds(point, Vector3.zero);
                else bounds.Encapsulate(point);
            }
            return bounds.size.sqrMagnitude > 0.000001f;
        }

        private static bool Finite(Vector3 value) =>
            !float.IsNaN(value.x) && !float.IsInfinity(value.x) &&
            !float.IsNaN(value.y) && !float.IsInfinity(value.y) &&
            !float.IsNaN(value.z) && !float.IsInfinity(value.z);
    }
}
