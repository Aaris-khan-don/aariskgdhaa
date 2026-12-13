#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>Editor-only measurement of actual skinned vertices against native culling bounds.</summary>
    internal static class AarisSkinBoundsQA
    {
        // Five millimetres allows fitted-sole/float roundoff, not a missing
        // limb or a new, arbitrarily enlarged production visibility volume.
        private const float ToleranceMetres = .005f;

        [Serializable] internal sealed class Receipt
        {
            public string pose;
            public int frame, vertices, outsideVertices;
            public float toleranceMetres = ToleranceMetres, maximumEscapeMetres;
            public List<Surface> surfaces = new List<Surface>();
        }

        [Serializable] internal sealed class Surface
        {
            public string name, boundsRoot;
            public int vertices, outsideVertices;
            public float maximumEscapeMetres;
            public Vector3 boundsCenter, boundsSize, worstVertex;
        }

        internal static Receipt MeasureAndRequire(GameObject model, string pose)
        {
            var receipt = new Receipt { pose = pose, frame = Time.frameCount };
            var baked = new Mesh();
            var vertices = new List<Vector3>(16384);
            try
            {
                foreach (SkinnedMeshRenderer skin in model.GetComponentsInChildren<SkinnedMeshRenderer>())
                {
                    if (skin.sharedMesh == null || !skin.enabled || skin.forceRenderingOff ||
                        !skin.gameObject.activeInHierarchy) continue;
                    // Compensation makes the following local-to-world matrix
                    // apply the renderer's scale exactly once (Unity 6000.3).
                    skin.BakeMesh(baked, true);
                    baked.GetVertices(vertices);
                    Observe(receipt, skin, vertices, skin.transform.localToWorldMatrix);
                }
            }
            finally { Object.Destroy(baked); }
            Require(receipt);
            return receipt;
        }

        internal static void Observe(Receipt receipt, SkinnedMeshRenderer skin, List<Vector3> vertices, Matrix4x4 toWorld)
        {
            if (!skin.enabled || skin.forceRenderingOff || !skin.gameObject.activeInHierarchy) return;
            Bounds bounds = skin.bounds;
            Vector3 min = bounds.min, max = bounds.max;
            // Mathf.Max uses comparisons: a NaN on an earlier axis can be
            // discarded by a later finite axis. Validate native coordinates
            // before computing escape distances, including overflowed bounds.
            if (!Finite(bounds.center) || !Finite(bounds.extents) || !Finite(bounds.size) ||
                !Finite(min) || !Finite(max))
                throw new InvalidOperationException("NON_FINITE_SKIN_BOUNDS_MEASUREMENT " +
                    receipt.pose + " " + skin.name + " bounds");
            var surface = new Surface { name = skin.name, vertices = vertices.Count,
                boundsRoot = skin.rootBone != null ? skin.rootBone.name : "renderer",
                boundsCenter = bounds.center, boundsSize = bounds.size };
            for (int i = 0; i < vertices.Count; i++)
            {
                Vector3 point = toWorld.MultiplyPoint3x4(vertices[i]);
                if (!Finite(point))
                    throw new InvalidOperationException("NON_FINITE_SKIN_BOUNDS_MEASUREMENT " +
                        receipt.pose + " " + skin.name + " vertex=" + i);
                float x = Mathf.Max(0f, Mathf.Max(min.x - point.x, point.x - max.x));
                float y = Mathf.Max(0f, Mathf.Max(min.y - point.y, point.y - max.y));
                float z = Mathf.Max(0f, Mathf.Max(min.z - point.z, point.z - max.z));
                float escape = Mathf.Max(x, Mathf.Max(y, z));
                if (float.IsNaN(escape) || float.IsInfinity(escape))
                    throw new InvalidOperationException("NON_FINITE_SKIN_BOUNDS_MEASUREMENT " + receipt.pose + " " + skin.name);
                if (escape > surface.maximumEscapeMetres)
                { surface.maximumEscapeMetres = escape; surface.worstVertex = point; }
                if (escape > ToleranceMetres) surface.outsideVertices++;
            }
            receipt.vertices += vertices.Count;
            receipt.outsideVertices += surface.outsideVertices;
            receipt.maximumEscapeMetres = Mathf.Max(receipt.maximumEscapeMetres, surface.maximumEscapeMetres);
            receipt.surfaces.Add(surface);
        }

        private static bool Finite(Vector3 value) =>
            !float.IsNaN(value.x) && !float.IsInfinity(value.x) &&
            !float.IsNaN(value.y) && !float.IsInfinity(value.y) &&
            !float.IsNaN(value.z) && !float.IsInfinity(value.z);

        internal static void Require(Receipt receipt)
        {
            Debug.Log("AARIS_SKIN_BOUNDS " + JsonUtility.ToJson(receipt));
            if (receipt.vertices == 0 || receipt.outsideVertices != 0)
                throw new InvalidOperationException("ACTUAL_SKIN_OUTSIDE_NATIVE_CULLING_BOUNDS " + receipt.pose +
                    " vertices=" + receipt.vertices + " outside=" + receipt.outsideVertices +
                    " maximumEscapeMetres=" + receipt.maximumEscapeMetres.ToString("F5"));
        }
    }
}
#endif
