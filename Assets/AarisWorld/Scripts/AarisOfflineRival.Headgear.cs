using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview
{
    public sealed partial class AarisOfflineBRDirector
    {
        private Mesh rivalHelmetMesh;
        private Material rivalHelmetMaterial;
        private Matrix4x4 rivalHelmetHeadMatrix;
        private bool rivalHelmetResourcesPrepared, rivalHelmetFitReady;
        private int[] rivalHelmetEyeVertexIndices;

        private IEnumerator PrewarmRivalHeadgear()
        {
            if (rivalHelmetResourcesPrepared) yield break;
            ResourceRequest request;
            while ((request = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<Mesh>("AarisLootHelmet")) == null)
                yield return null;
            yield return request;
            rivalHelmetMesh = request.asset as Mesh;
            while ((request = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<Material>("AarisGroundSupplies")) == null)
                yield return null;
            yield return request;
            rivalHelmetMaterial = request.asset as Material;
#if UNITY_ANDROID && !UNITY_EDITOR
            while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.RivalRig, due: true)) yield return null;
#endif
            // The existing loot mesh and material are shared. No prefab,
            // renderer, material clone or GPU upload is created on equip/hit.
            if (rivalHelmetMesh != null && rivalHelmetMesh.isReadable) rivalHelmetMesh.UploadMeshData(true);
            rivalHelmetResourcesPrepared = true;
            yield return null;
        }

        private void FitRivalHeadgear(Animator animator, Renderer[] renderers)
        {
            rivalHelmetFitReady = false;
            rivalHeadAnatomyReady = false;
            rivalHelmetEyeVertexIndices = null;
            if (animator == null || !animator.isHuman) return;
            Transform head = animator.GetBoneTransform(HumanBodyBones.Head);
            if (head == null) return;
            SkinnedMeshRenderer headSkin = null;
            for (int i = 0; i < renderers.Length; i++)
                if (renderers[i] is SkinnedMeshRenderer candidate && candidate.name == "HeadAndEyes")
                { headSkin = candidate; break; }
            // The fitted native soldier has a separate authored head. A
            // different fallback rig must not inherit an unmeasured helmet.
            if (headSkin == null || headSkin.sharedMesh == null) return;
            var baked = new Mesh();
            try
            {
                headSkin.BakeMesh(baked, true);
                var vertices = new List<Vector3>(baked.vertexCount);
                baked.GetVertices(vertices);
                if (vertices.Count == 0) return;
                Matrix4x4 skinToWorld = headSkin.localToWorldMatrix;
                Quaternion worldToBody = Quaternion.Inverse(transform.rotation);
                Vector3 bodyOrigin = transform.position;
                Vector3 minimum = Vector3.positiveInfinity, maximum = Vector3.negativeInfinity;
                for (int i = 0; i < vertices.Count; i++)
                {
                    Vector3 vertex = worldToBody * (skinToWorld.MultiplyPoint3x4(vertices[i]) - bodyOrigin);
                    vertices[i] = vertex;
                    minimum = Vector3.Min(minimum, vertex); maximum = Vector3.Max(maximum, vertex);
                }
                Vector3 headSize = maximum - minimum;
                if (headSize.x < .10f || headSize.x > .35f || headSize.z < .10f || headSize.z > .40f) return;
                FitRivalHeadAnatomy(head, minimum, maximum);
                // Anatomical hit authority does not depend on optional armor art.
                if (rivalHelmetMesh == null || rivalHelmetMaterial == null) return;
                Bounds meshBounds = rivalHelmetMesh.bounds;
                if (meshBounds.size.x <= .01f || meshBounds.size.z <= .01f) return;
                if (!TryMeasureRivalHelmetEyes(baked, vertices, minimum, maximum,
                    out float eyeTop)) return;
                // Only the upper cranium belongs inside a helmet. Whole-head
                // bounds include the nose, ears and neck, which made the old
                // shell too deep and placed its dark front rim over the eyes.
                float brow = eyeTop + .010f;
                Vector3 skullMin = Vector3.positiveInfinity, skullMax = Vector3.negativeInfinity;
                int skullVertices = 0;
                for (int i = 0; i < vertices.Count; i++)
                {
                    Vector3 vertex = vertices[i];
                    if (vertex.y < brow) continue;
                    skullMin = Vector3.Min(skullMin, vertex); skullMax = Vector3.Max(skullMax, vertex);
                    skullVertices++;
                }
                if (skullVertices < 32) return;
                Vector3 skullSize = skullMax - skullMin;
                // AppendHelmet's inner rim is .264m wide/.246m deep; hardware
                // extends beyond it. Keep 11mm side clearance and a 30mm crown
                // gap, deriving shell height from actual eye and crown vertices.
                Vector3 scale = new Vector3((skullSize.x + .022f) / .264f,
                    (maximum.y + .030f - brow) / meshBounds.size.y, (skullSize.z + .022f) / .246f);
                if (scale.x < .55f || scale.x > 1.05f || scale.z < .55f || scale.z > 1.05f ||
                    scale.y < .40f || scale.y > .85f) return;
                Vector3 localOrigin = (skullMin + skullMax) * .5f;
                localOrigin.y = brow - meshBounds.min.y * scale.y;
                Matrix4x4 fittedWorld = Matrix4x4.TRS(bodyOrigin + transform.rotation * localOrigin,
                    // The existing mesh's front shroud is authored along -Z.
                    transform.rotation * Quaternion.Euler(0f, 180f, 0f), scale);
                // Head inverse cancels imported bone scale once. The live
                // head matrix then follows the exact idle/run/crouch pose.
                rivalHelmetHeadMatrix = head.worldToLocalMatrix * fittedWorld;
                rivalHelmetFitReady = true;
            }
            finally { Destroy(baked); }
        }

        private bool TryMeasureRivalHelmetEyes(Mesh source, List<Vector3> vertices,
            Vector3 minimum, Vector3 maximum, out float eyeTop)
        {
            eyeTop = 0f;
            // This known HeadAndEyes mesh has two small disconnected eye
            // surfaces; its avatar has no mapped eye bones. Resolve those
            // authored surfaces once during loading, not guessed eye offsets
            // or a broad runtime anatomy search. Weld only importer seam copies.
            int count = vertices.Count;
            if (!source.isReadable || source.vertexCount != count || count < 256 || count > 8192) return false;
            var parent = new int[count];
            var welded = new Dictionary<Vector3Int, int>(count);
            for (int i = 0; i < count; i++)
            {
                parent[i] = i;
                Vector3 v = vertices[i];
                var key = new Vector3Int(Mathf.RoundToInt(v.x * 100000f),
                    Mathf.RoundToInt(v.y * 100000f), Mathf.RoundToInt(v.z * 100000f));
                if (welded.TryGetValue(key, out int existing)) parent[i] = FindRivalHeadIsland(parent, existing);
                else welded.Add(key, i);
            }
            int[] triangles = source.triangles;
            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                int a = FindRivalHeadIsland(parent, triangles[i]);
                parent[FindRivalHeadIsland(parent, triangles[i + 1])] = a;
                parent[FindRivalHeadIsland(parent, triangles[i + 2])] = a;
            }
            var counts = new int[count];
            var minima = new Vector3[count]; var maxima = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                int island = FindRivalHeadIsland(parent, i);
                if (counts[island]++ == 0) minima[island] = maxima[island] = vertices[i];
                else { minima[island] = Vector3.Min(minima[island], vertices[i]); maxima[island] = Vector3.Max(maxima[island], vertices[i]); }
            }
            Vector3 headSize = maximum - minimum, headCenter = (minimum + maximum) * .5f;
            int first = -1, second = -1;
            for (int i = 0; i < count; i++)
            {
                if (counts[i] < 32 || counts[i] > 600) continue;
                Vector3 size = maxima[i] - minima[i], center = (minima[i] + maxima[i]) * .5f;
                if (Mathf.Min(size.x, size.y, size.z) < .012f || Mathf.Max(size.x, size.y, size.z) > .044f ||
                    center.y < minimum.y + headSize.y * .40f || center.y > minimum.y + headSize.y * .80f ||
                    center.z < headCenter.z || Mathf.Abs(center.x - headCenter.x) < .008f) continue;
                if (first < 0) first = i;
                else if (second < 0) second = i;
                else return false;
            }
            if (first < 0 || second < 0) return false;
            Vector3 left = (minima[first] + maxima[first]) * .5f, right = (minima[second] + maxima[second]) * .5f;
            float separation = Mathf.Abs(left.x - right.x);
            if ((left.x - headCenter.x) * (right.x - headCenter.x) >= 0f || separation < .025f || separation > .12f ||
                Mathf.Abs(left.y - right.y) > .025f || Mathf.Abs(left.z - right.z) > .025f ||
                Mathf.Abs((left.x + right.x) * .5f - headCenter.x) > .025f) return false;
            rivalHelmetEyeVertexIndices = new int[counts[first] + counts[second]];
            for (int i = 0, written = 0; i < count; i++)
            {
                int island = FindRivalHeadIsland(parent, i);
                if (island == first || island == second) rivalHelmetEyeVertexIndices[written++] = i;
            }
            eyeTop = Mathf.Max(maxima[first].y, maxima[second].y);
            return true;
        }

        private static int FindRivalHeadIsland(int[] parent, int index)
        {
            while (parent[index] != index)
            {
                parent[index] = parent[parent[index]];
                index = parent[index];
            }
            return index;
        }

        internal bool TryRivalHelmetLayout(out Mesh mesh, out Material material, out Matrix4x4 headMatrix)
        {
            mesh = rivalHelmetMesh; material = rivalHelmetMaterial; headMatrix = rivalHelmetHeadMatrix;
            return rivalHelmetFitReady && mesh != null && material != null;
        }
    }

    internal sealed partial class AarisOfflineRival
    {
        private Transform rivalHead;
        private Mesh rivalFittedHelmetMesh;
        private Material rivalFittedHelmetMaterial;
        private Matrix4x4 rivalHelmetWorldMatrix;
        private bool rivalHelmetVisible;
        private int rivalHelmetRenderLayer;

        private bool TryUpdateRivalHelmetPose()
        {
            rivalHelmetVisible = false;
            if (owner == null || health == null || health.HelmetDurability <= .01f || rivalHead == null ||
                visualRoot == null || !visualRoot.activeInHierarchy || detailedRenderingSuppressed ||
                (rivalDeathFalling ? !rivalDeathPoseVisible : !IsAlive)) return false;
            if (!owner.TryRivalHelmetLayout(out rivalFittedHelmetMesh, out rivalFittedHelmetMaterial,
                out Matrix4x4 headMatrix)) return false;
            rivalHelmetWorldMatrix = rivalHead.localToWorldMatrix * headMatrix;
            rivalHelmetVisible = true;
            return true;
        }

        private void DrawRivalHelmet()
        {
            if (!TryUpdateRivalHelmetPose()) return;
            if (owner != null && owner.QueueRivalGear(null, rivalHelmetWorldMatrix, rivalHelmetRenderLayer))
                return;
            Graphics.DrawMesh(rivalFittedHelmetMesh, rivalHelmetWorldMatrix, rivalFittedHelmetMaterial,
                rivalHelmetRenderLayer, null, 0, null, ShadowCastingMode.On, true);
        }
    }
}
