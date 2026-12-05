using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview
{
    /// <summary>
    /// One-time, metric tailoring of the local hero's face and opaque swept hair.
    /// The imported skin/rig and photographic face atlas remain the source. No
    /// update loop, transparent hair cards, simulation or per-frame mesh baking.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class AarisHeroFace : MonoBehaviour
    {
        static Material hairFinish;
        static int finishUsers;
        SkinnedMeshRenderer faceSkin;
        Mesh originalFace, tailoredFace, hairMesh;
        Transform head;
        Vector3 gazeInHead;
        bool ownsFinish;
        int hairTriangles, eyeRimVertices;

        public bool EyesRebuilt => tailoredFace != null;
        public int HairTriangleCount => hairTriangles;
        public int EyeRimVertexCount => eyeRimVertices;

        internal Transform HeadBone => head;
        internal Vector3 GazeForward => head == null
            ? transform.forward : head.TransformDirection(gazeInHead).normalized;

        internal static AarisHeroFace Attach(Animator animator, Transform actor)
        {
            if (animator == null || !animator.isHuman || actor == null) return null;
            var prior = animator.GetComponentInChildren<AarisHeroFace>(true);
            if (prior != null) return prior;
            Transform head = animator.GetBoneTransform(HumanBodyBones.Head);
            if (head == null)
            {
#if UNITY_EDITOR
                Debug.LogWarning("Hero face setup stopped: humanoid head bone is missing.", animator);
#endif
                return null;
            }
            SkinnedMeshRenderer skin = null;
            foreach (var candidate in animator.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (candidate.sharedMesh == null || !candidate.enabled) continue;
                foreach (var material in candidate.sharedMaterials)
                    if (material != null && (material.IsKeywordEnabled("_AARIS_HERO_FACE") ||
                        material.name.IndexOf("Head", StringComparison.OrdinalIgnoreCase) >= 0))
                    { skin = candidate; break; }
                if (skin != null) break;
            }
            if (skin == null)
            {
#if UNITY_EDITOR
                Debug.LogWarning("Hero face setup stopped: no enabled renderer uses the head material.", animator);
#endif
                return null;
            }
            var go = new GameObject("Vanguard Hero Face and Swept Hair");
            go.layer = actor.gameObject.layer;
            go.transform.SetParent(head, false);
            var result = go.AddComponent<AarisHeroFace>();
            if (result.Build(skin, head, actor)) return result;
            Destroy(go);
            return null;
        }

        bool Build(SkinnedMeshRenderer skin, Transform headBone, Transform actor)
        {
            faceSkin = skin;
            head = headBone;
            originalFace = skin.sharedMesh;
            if (!originalFace.isReadable)
            {
#if UNITY_EDITOR
                Debug.LogWarning("Hero face setup requires the TacticalSoldier model importer Read/Write Enabled flag; original mesh is not readable.", this);
#endif
                return false;
            }
            {
                var sourcePositions = originalFace.vertices;
                var sourceUV = originalFace.uv;
                var sourceNormals = originalFace.normals;
                var weights = originalFace.boneWeights;
                var binds = originalFace.bindposes;
                var bones = skin.bones;
                if (!CaptureSkinPose(skin, sourcePositions, sourceNormals, weights, binds, bones,
                    out Vector3[] posed, out Vector3[] posedNormals, out string poseError))
                {
#if UNITY_EDITOR
                    Debug.LogWarning("Hero face setup stopped: " + poseError, this);
#endif
                    return false;
                }
                if (posed.Length != sourcePositions.Length || sourceUV.Length != posed.Length ||
                    posedNormals.Length != posed.Length)
                {
#if UNITY_EDITOR
                    Debug.LogWarning("Hero face setup stopped: vertex attributes disagree; source=" +
                        sourcePositions.Length + " posed=" + posed.Length + " uv=" + sourceUV.Length +
                        " normals=" + posedNormals.Length, this);
#endif
                    return false;
                }
                var frame = new FaceFrame(skin, actor, head, posed, posedNormals, sourceUV);
                if (!frame.Valid)
                {
#if UNITY_EDITOR
                    Debug.LogWarning("Hero face setup stopped: " + frame.Reason +
                        "; crown=" + frame.Top.ToString("F5") + " skinScale=" + skin.transform.lossyScale +
                        " headScale=" + head.lossyScale, this);
#endif
                    return false;
                }
                gazeInHead = head.InverseTransformDirection(frame.Forward).normalized;

                // Correct only the known head, preserving the authored original
                // asset and its animation bind poses. All work happens once.
                tailoredFace = BuildFace(frame, sourcePositions, sourceNormals, weights, binds, bones);
                if (tailoredFace == null)
                {
#if UNITY_EDITOR
                Debug.LogWarning("Hero face: original eyes retained because the imported orbital boundary did not match; visual review remains required.", this);
#endif
                }
                hairMesh = BuildHair(frame);
                if (hairMesh == null)
                {
#if UNITY_EDITOR
                    Debug.LogWarning("Hero face setup stopped: scalp produced no hair vertices.", this);
#endif
                    return false;
                }
                if (tailoredFace != null) skin.sharedMesh = tailoredFace;
                hairTriangles = (int)hairMesh.GetIndexCount(0) / 3;
                var filter = gameObject.AddComponent<MeshFilter>();
                filter.sharedMesh = hairMesh;
                var renderer = gameObject.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = GetHairFinish();
                if (renderer.sharedMaterial == null)
                {
#if UNITY_EDITOR
                    Debug.LogWarning("Hero face setup stopped: opaque hair and fallback Lit shaders are unavailable.", this);
#endif
                    return false;
                }
                finishUsers++;
                ownsFinish = true;
                renderer.shadowCastingMode = ShadowCastingMode.On;
                renderer.receiveShadows = true;
                renderer.lightProbeUsage = LightProbeUsage.BlendProbes;
                renderer.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
                return true;
            }
        }

        static bool CaptureSkinPose(SkinnedMeshRenderer skin, Vector3[] source,
            Vector3[] sourceNormals, BoneWeight[] weights, Matrix4x4[] binds, Transform[] bones,
            out Vector3[] positions, out Vector3[] normals, out string reason)
        {
            positions = null; normals = null; reason = null;
            if (weights.Length != source.Length || sourceNormals.Length != source.Length ||
                binds.Length != bones.Length || bones.Length == 0)
            { reason = "skin snapshot attribute or bind-pose lengths disagree"; return false; }
            // BakeMesh can still expose the previous render's pose during
            // FinishVisualSetup. Evaluate the current skeleton once instead.
            // Renderer-local matrices apply the imported scale exactly once.
            var matrices = new Matrix4x4[bones.Length];
            Matrix4x4 worldToSkin = skin.transform.worldToLocalMatrix;
            for (int i = 0; i < matrices.Length; i++)
            {
                if (bones[i] == null)
                { reason = "skin snapshot missing bone " + i; return false; }
                matrices[i] = worldToSkin * bones[i].localToWorldMatrix * binds[i];
            }
            positions = new Vector3[source.Length]; normals = new Vector3[source.Length];
            for (int i = 0; i < source.Length; i++)
            {
                BoneWeight w = weights[i];
                if ((w.weight0 > 0 && (uint)w.boneIndex0 >= matrices.Length) ||
                    (w.weight1 > 0 && (uint)w.boneIndex1 >= matrices.Length) ||
                    (w.weight2 > 0 && (uint)w.boneIndex2 >= matrices.Length) ||
                    (w.weight3 > 0 && (uint)w.boneIndex3 >= matrices.Length))
                { reason = "skin snapshot vertex has an invalid bone index"; return false; }
                Vector3 p = Vector3.zero, n = Vector3.zero;
                SkinInfluence(matrices, w.boneIndex0, w.weight0, source[i], sourceNormals[i], ref p, ref n);
                SkinInfluence(matrices, w.boneIndex1, w.weight1, source[i], sourceNormals[i], ref p, ref n);
                SkinInfluence(matrices, w.boneIndex2, w.weight2, source[i], sourceNormals[i], ref p, ref n);
                SkinInfluence(matrices, w.boneIndex3, w.weight3, source[i], sourceNormals[i], ref p, ref n);
                positions[i] = p; normals[i] = n.normalized;
            }
            return true;
        }
        static void SkinInfluence(Matrix4x4[] matrices, int bone, float weight,
            Vector3 source, Vector3 normal, ref Vector3 position, ref Vector3 direction)
        {
            if (weight <= 0) return;
            position += matrices[bone].MultiplyPoint3x4(source) * weight;
            direction += matrices[bone].MultiplyVector(normal) * weight;
        }

        sealed class FaceFrame
        {
            public readonly SkinnedMeshRenderer Skin;
            public readonly Transform Actor, Head;
            public readonly Vector3[] World, Normals, Metric;
            public readonly Vector2[] UV;
            public readonly bool[] Eye, Surface;
            public readonly int[] SourceTriangles;
            public Vector3 Origin, Right, Up, Forward;
            public Vector3 LeftEye, RightEye;
            public float Top, Back, Front, HalfWidth;
            public bool Valid;
            public string Reason;

            public FaceFrame(SkinnedMeshRenderer skin, Transform actor, Transform head,
                Vector3[] posed, Vector3[] normals, Vector2[] uv)
            {
                Skin = skin; Actor = actor; Head = head; UV = uv;
                SourceTriangles = skin.sharedMesh.triangles;
                World = new Vector3[posed.Length]; Normals = new Vector3[posed.Length];
                Metric = new Vector3[posed.Length]; Eye = new bool[posed.Length];
                Surface = new bool[posed.Length];
                Vector3 eyeTotal = Vector3.zero;
                int eyeCount = 0;
                float front = float.NegativeInfinity, rear = float.PositiveInfinity;
                for (int i = 0; i < posed.Length; i++)
                {
                    World[i] = skin.transform.TransformPoint(posed[i]);
                    Normals[i] = skin.transform.TransformDirection(normals[i]).normalized;
                    Eye[i] = uv[i].x < .2901f && uv[i].y < .2451f;
                    if (!Eye[i]) continue;
                    eyeTotal += World[i]; eyeCount++;
                    float depth = Vector3.Dot(World[i], actor.forward);
                    front = Mathf.Max(front, depth); rear = Mathf.Min(rear, depth);
                }
                if (eyeCount < 6) { Reason = "eye atlas vertices=" + eyeCount; return; }
                Origin = eyeTotal / eyeCount;
                Vector3 facing = Vector3.zero;
                for (int i = 0; i < World.Length; i++)
                {
                    float irisDistance = (uv[i] - new Vector2(.14258f, .12109f)).sqrMagnitude;
                    // Both hemispheres reuse the iris UV. The forward-facing
                    // iris pole, rather than a world-facing sphere hemisphere,
                    // records the imported head's actual gaze direction.
                    if (Eye[i] && irisDistance < .0016f &&
                        Vector3.Dot(World[i], actor.forward) >= Mathf.Lerp(rear, front, .60f) &&
                        Vector3.Dot(Normals[i], actor.forward) > .25f)
                        facing += Normals[i] * (1f - irisDistance / .0016f);
                }
                Forward = facing.sqrMagnitude > .01f ? facing.normalized : actor.forward;
                Right = Vector3.ProjectOnPlane(actor.right, Forward).normalized;
                Up = Vector3.Cross(Forward, Right).normalized;
                Vector3 l = Vector3.zero, r = Vector3.zero;
                int lc = 0, rc = 0;
                Top = float.NegativeInfinity; Back = float.PositiveInfinity;
                Front = float.NegativeInfinity; HalfWidth = 0;
                for (int i = 0; i < World.Length; i++)
                {
                    Metric[i] = ToMetric(World[i]);
                    if (Eye[i])
                    {
                        if (Metric[i].x < 0) { l += Metric[i]; lc++; }
                        else { r += Metric[i]; rc++; }
                    }
                }
                FindMainSurface(this);
                for (int i = 0; i < World.Length; i++)
                    if (Surface[i] && uv[i].y > .78f)
                    {
                        Top = Mathf.Max(Top, Metric[i].y);
                        Back = Mathf.Min(Back, Metric[i].z);
                        Front = Mathf.Max(Front, Metric[i].z);
                        HalfWidth = Mathf.Max(HalfWidth, Mathf.Abs(Metric[i].x));
                    }
                if (lc < 3 || rc < 3 || Top < .035f || Top > .25f)
                { Reason = "metric frame invalid; leftEye=" + lc + " rightEye=" + rc; return; }
                LeftEye = l / lc; RightEye = r / rc;
                Valid = true;
            }
            public Vector3 ToMetric(Vector3 p)
            {
                Vector3 d = p - Origin;
                return new Vector3(Vector3.Dot(d, Right), Vector3.Dot(d, Up), Vector3.Dot(d, Forward));
            }
            public Vector3 ToWorld(Vector3 p) => Origin + Right * p.x + Up * p.y + Forward * p.z;
            public Vector3 Direction(Vector3 p) => Right * p.x + Up * p.y + Forward * p.z;
        }

        struct Edge
        {
            public int A, B, Count;
            public Edge(int a, int b) { A = a; B = b; Count = 1; }
        }

        // The imported head also contains two detached inner socket inserts.
        // Their UVs extend into the hair strip, so UV-only filtering would put
        // dark hair over the eyes. Keep the actual connected head surface and
        // replace the separate socket inserts together with the oversized eyes.
        static void FindMainSurface(FaceFrame f)
        {
            int length = f.Metric.Length;
            var parent = new int[length];
            for (int i = 0; i < length; i++) parent[i] = i;
            var weld = new Dictionary<Vector3Int, int>();
            for (int i = 0; i < length; i++)
            {
                if (f.Eye[i]) continue;
                Vector3 p = f.Metric[i] * 100000f;
                var key = new Vector3Int(Mathf.RoundToInt(p.x), Mathf.RoundToInt(p.y), Mathf.RoundToInt(p.z));
                if (weld.TryGetValue(key, out int other)) Union(parent, i, other);
                else weld.Add(key, i);
            }
            int[] triangles = f.SourceTriangles;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                if (f.Eye[a] || f.Eye[b] || f.Eye[c]) continue;
                Union(parent, a, b); Union(parent, a, c);
            }
            var counts = new int[length];
            int largest = -1;
            for (int i = 0; i < length; i++)
            {
                if (f.Eye[i]) continue;
                int root = Root(parent, i);
                counts[root]++;
                if (largest < 0 || counts[root] > counts[largest]) largest = root;
            }
            for (int i = 0; i < length; i++)
                f.Surface[i] = !f.Eye[i] && Root(parent, i) == largest;
        }
        static int Root(int[] parent, int i)
        {
            while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; }
            return i;
        }
        static void Union(int[] parent, int a, int b)
        {
            a = Root(parent, a); b = Root(parent, b);
            if (a != b) parent[b] = a;
        }
        struct RimVertex
        {
            public Vector3 Position, Normal;
            public Vector2 UV;
            public float Angle;
        }

        Mesh BuildFace(FaceFrame frame, Vector3[] sourceVertices, Vector3[] sourceNormals,
            BoneWeight[] sourceWeights, Matrix4x4[] binds, Transform[] bones)
        {
            var original = frame.Skin.sharedMesh;
            int headIndex = Array.IndexOf(bones, head);
            if (headIndex < 0 || binds.Length != bones.Length) return null;
            var headBind = bones[headIndex].localToWorldMatrix * binds[headIndex];
            var inverseHeadBind = headBind.inverse;
            var vertices = new List<Vector3>(sourceVertices);
            var normals = new List<Vector3>(sourceNormals);
            var uv = new List<Vector2>(frame.UV);
            var weights = new List<BoneWeight>(sourceWeights);
            var all = new List<int>[original.subMeshCount];
            var weld = new Dictionary<Vector3Int, int>();
            var welded = new int[sourceVertices.Length];
            for (int i = 0; i < frame.Metric.Length; i++)
            {
                Vector3 p = frame.Metric[i] * 100000f;
                var key = new Vector3Int(Mathf.RoundToInt(p.x), Mathf.RoundToInt(p.y), Mathf.RoundToInt(p.z));
                if (!weld.TryGetValue(key, out int representative)) { representative = i; weld.Add(key, i); }
                welded[i] = representative;
            }
            var edges = new Dictionary<Vector2Int, Edge>();
            int eyeSubmesh = 0, removed = 0;
            for (int s = 0; s < all.Length; s++)
            {
                int[] indices = original.GetTriangles(s);
                all[s] = new List<int>(indices.Length + 2600);
                for (int i = 0; i < indices.Length; i += 3)
                {
                    int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                    if (frame.Eye[a] && frame.Eye[b] && frame.Eye[c])
                    { eyeSubmesh = s; removed++; continue; }
                    if (!frame.Surface[a] || !frame.Surface[b] || !frame.Surface[c]) continue;
                    // Detect eyes against the complete original head boundary.
                    // Scalp trimming must not introduce false orbital edges.
                    AddEdge(edges, welded[a], welded[b]);
                    AddEdge(edges, welded[b], welded[c]);
                    AddEdge(edges, welded[c], welded[a]);
                    AddVisibleSkinTriangle(a, b, c, headIndex, vertices, normals,
                        uv, weights, all[s]);
                }
            }
            if (removed == 0) return null;
            var left = FindEyeRim(frame, edges, frame.LeftEye);
            var right = FindEyeRim(frame, edges, frame.RightEye);
            eyeRimVertices = left.Count + right.Count;
            // Do not remove eyes when an unknown imported mesh has no matching
            // closed orbital boundaries. The known asset is verified in Editor.
            if (left.Count < 6 || right.Count < 6) return null;
            AddEye(frame, left, frame.LeftEye, inverseHeadBind, headIndex,
                vertices, normals, uv, weights, all[eyeSubmesh]);
            AddEye(frame, right, frame.RightEye, inverseHeadBind, headIndex,
                vertices, normals, uv, weights, all[eyeSubmesh]);
            var mesh = Instantiate(original);
            mesh.name = "Vanguard Hero Sculpted Eyes and Eyelids";
            mesh.SetVertices(vertices); mesh.SetNormals(normals); mesh.SetUVs(0, uv);
            mesh.boneWeights = weights.ToArray();
            for (int s = 0; s < all.Length; s++) mesh.SetTriangles(all[s], s, false);
            mesh.RecalculateTangents(); mesh.RecalculateBounds();
            return mesh;
        }

        static void AddEdge(Dictionary<Vector2Int, Edge> edges, int a, int b)
        {
            if (a == b) return;
            if (a > b) { int t = a; a = b; b = t; }
            // Nearby vertex indices frequently collide under the XOR hash of packed UInt64s.
            var key = new Vector2Int(a, b);
            if (edges.TryGetValue(key, out Edge edge)) { edge.Count++; edges[key] = edge; }
            else edges.Add(key, new Edge(a, b));
        }

        static List<RimVertex> FindEyeRim(FaceFrame f, Dictionary<Vector2Int, Edge> edges, Vector3 eye)
        {
            var ids = new HashSet<int>();
            foreach (var pair in edges)
            {
                Edge e = pair.Value;
                if (e.Count != 1) continue;
                for (int endpoint = 0; endpoint < 2; endpoint++)
                {
                    int index = endpoint == 0 ? e.A : e.B;
                    Vector3 p = f.Metric[index] - eye;
                    if (f.Surface[index] && Mathf.Abs(p.x) < .030f && Mathf.Abs(p.y) < .023f &&
                        p.z > -.019f && p.z < .070f) ids.Add(index);
                }
            }
            var result = new List<RimVertex>(ids.Count);
            foreach (int i in ids)
            {
                Vector3 p = f.Metric[i];
                result.Add(new RimVertex { Position = p, Normal = f.Normals[i], UV = f.UV[i],
                    Angle = Mathf.Atan2(p.y - eye.y, p.x - eye.x) });
            }
            result.Sort((a, b) => a.Angle.CompareTo(b.Angle));
            return result;
        }

        static RimVertex SampleRim(List<RimVertex> rim, float angle)
        {
            while (angle > Mathf.PI) angle -= Mathf.PI * 2f;
            while (angle < -Mathf.PI) angle += Mathf.PI * 2f;
            for (int i = 0; i < rim.Count; i++)
            {
                int j = (i + 1) % rim.Count;
                float a = rim[i].Angle, b = j == 0 ? rim[0].Angle + Mathf.PI * 2f : rim[j].Angle;
                float test = angle < a && j == 0 ? angle + Mathf.PI * 2f : angle;
                if (test < a || test > b) continue;
                float t = Mathf.InverseLerp(a, b, test);
                return new RimVertex { Position = Vector3.Lerp(rim[i].Position, rim[j].Position, t),
                    Normal = Vector3.Lerp(rim[i].Normal, rim[j].Normal, t).normalized,
                    UV = Vector2.Lerp(rim[i].UV, rim[j].UV, t), Angle = angle };
            }
            return rim[0];
        }

        static float GlobeRadius(float width) => Mathf.Max(.016f, width * 1.24f);
        const float UpperLidOpening = .00345f;
        const float LowerLidOpening = .00305f;

        static float GlobeDepth(Vector3 centre, float width, float x, float y)
        {
            float radius = GlobeRadius(width), dx = x - centre.x, dy = y - centre.y;
            return centre.z - radius + Mathf.Sqrt(Mathf.Max(.00000001f,
                radius * radius - dx * dx - dy * dy));
        }

        // The visible eye is a smooth physical globe. The orbital rim is a
        // skin boundary, not a per-angle depth control for the whole cornea:
        // the latter produced an anisotropic folded plate and striped light.
        static Vector3 InnerLid(Vector3 centre, float width, float angle)
        {
            float sine = Mathf.Sin(angle), cosine = Mathf.Cos(angle);
            float height = sine >= 0f ? UpperLidOpening : LowerLidOpening;
            float x = centre.x + cosine * width, y = centre.y + sine * height;
            return new Vector3(x, y, GlobeDepth(centre, width, x, y) + .00035f);
        }

        static RimVertex OuterLid(List<RimVertex> rim, Vector3 centre, float width, float angle)
        {
            Vector3 inner = InnerLid(centre, width, angle);
            // Ellipse parameter angle is NOT the physical polar angle. Use
            // the actual ray so the nasal/temporal lip stays in its socket.
            float polar = Mathf.Atan2(inner.y - centre.y, inner.x - centre.x);
            return SampleRim(rim, polar);
        }

        static Vector3 LidPatch(List<RimVertex> rim, Vector3 centre, float width, float angle, float t)
        {
            Vector3 inner = InnerLid(centre, width, angle);
            Vector3 outer = OuterLid(rim, centre, width, angle).Position;
            Vector3 p = Vector3.Lerp(outer, inner, t);
            p.z += Mathf.Sin(t * Mathf.PI) * (Mathf.Sin(angle) > 0f ? .00085f : .00035f);
            return p;
        }

        static Vector3 EyePatch(Vector3 centre, float width, float angle, float radial)
        {
            Vector3 edge = InnerLid(centre, width, angle);
            // A tiny overlap remains under the lid. There is no complete
            // hidden eyeball hemisphere that can escape the facial outline.
            edge.x = centre.x + (edge.x - centre.x) * 1.018f;
            edge.y = centre.y + (edge.y - centre.y) * 1.035f;
            Vector3 p = Vector3.Lerp(centre, edge, radial);
            p.z = GlobeDepth(centre, width, p.x, p.y);
            return p;
        }

        static List<float> EyeAngles(List<RimVertex> rim, Vector3 centre, float width)
        {
            const int regularSamples = 40;
            var result = new List<float>(regularSamples + rim.Count);
            for (int i = 0; i < regularSamples; i++) result.Add(i * Mathf.PI * 2f / regularSamples);
            foreach (var vertex in rim)
            {
                float dy = vertex.Position.y - centre.y;
                float angle = Mathf.Atan2(dy / (dy >= 0f ? UpperLidOpening : LowerLidOpening),
                    (vertex.Position.x - centre.x) / width);
                if (angle < 0f) angle += Mathf.PI * 2f;
                bool duplicate = false;
                foreach (float existing in result)
                    if (Mathf.Abs(Mathf.DeltaAngle(existing * Mathf.Rad2Deg, angle * Mathf.Rad2Deg)) < .0005f)
                    { duplicate = true; break; }
                if (!duplicate) result.Add(angle);
            }
            result.Sort();
            return result;
        }

        static void AddEye(FaceFrame f, List<RimVertex> rim, Vector3 eye,
            Matrix4x4 inverseBind, int bone, List<Vector3> vertices, List<Vector3> normals,
            List<Vector2> uv, List<BoneWeight> weights, List<int> indices)
        {
            const int rows = 5;
            float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
            float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
            foreach (var p in rim)
            {
                minX = Mathf.Min(minX, p.Position.x); maxX = Mathf.Max(maxX, p.Position.x);
                minY = Mathf.Min(minY, p.Position.y); maxY = Mathf.Max(maxY, p.Position.y);
            }
            Vector3 centre = new Vector3((minX + maxX) * .5f, (minY + maxY) * .5f, 0f);
            for (int i = 0; i < rim.Count; i++)
            {
                RimVertex point = rim[i];
                point.Angle = Mathf.Atan2(point.Position.y - centre.y, point.Position.x - centre.x);
                rim[i] = point;
            }
            rim.Sort((a, b) => a.Angle.CompareTo(b.Angle));
            // Anchor the apex between the measured upper/lower orbital rim.
            // The previous maximum-rim rule pushed it about 2.1 mm too far
            // forward. The upper hood now sits ahead of the exposed globe.
            float upper = SampleRim(rim, Mathf.PI * .5f).Position.z;
            float lower = SampleRim(rim, -Mathf.PI * .5f).Position.z;
            centre.z = (upper + lower) * .5f + .0004f;
            float width = Mathf.Clamp((maxX - minX) * .405f, .0128f, .0146f);
            List<float> angles = EyeAngles(rim, centre, width);
            int segments = angles.Count;
            int start = vertices.Count;
            BoneWeight weight = new BoneWeight { boneIndex0 = bone, weight0 = 1f };
            for (int row = 0; row < rows; row++)
            {
                float t = row / (float)(rows - 1);
                for (int segment = 0; segment <= segments; segment++)
                {
                    float a = angles[segment % segments];
                    RimVertex outer = OuterLid(rim, centre, width, a);
                    Vector3 p = LidPatch(rim, centre, width, a, t);
                    Vector3 across = LidPatch(rim, centre, width, a + .015f, t) -
                        LidPatch(rim, centre, width, a - .015f, t);
                    Vector3 inward = LidPatch(rim, centre, width, a, Mathf.Min(1f, t + .015f)) -
                        LidPatch(rim, centre, width, a, Mathf.Max(0f, t - .015f));
                    // Normalize finite-difference directions before crossing:
                    // tiny metric cross products normalize to zero in Unity.
                    Vector3 n = Vector3.Cross(across.normalized, inward.normalized).normalized;
                    if (n.sqrMagnitude < .5f) n = Vector3.forward;
                    if (n.z < 0f) n = -n;
                    Vector3 normal = Vector3.Lerp(outer.Normal, f.Direction(n),
                        Mathf.Clamp01(t / .20f)).normalized;
                    AddBoundVertex(f.ToWorld(p), normal, outer.UV, inverseBind, weight,
                        vertices, normals, uv, weights);
                }
            }
            for (int row = 0; row < rows - 1; row++)
                for (int segment = 0; segment < segments; segment++)
                {
                    int a = start + row * (segments + 1) + segment;
                    Quad(indices, a, a + 1, a + segments + 2, a + segments + 1, false);
                }

            const int domeRows = 8;
            start = vertices.Count;
            float radius = GlobeRadius(width);
            Vector3 globeCentre = centre - Vector3.forward * radius;
            for (int row = 0; row <= domeRows; row++)
            {
                float radial = row / (float)domeRows;
                for (int segment = 0; segment <= segments; segment++)
                {
                    float a = angles[segment % segments];
                    Vector3 p = EyePatch(centre, width, a, radial);
                    // Analytic sphere normal is continuous at the centre,
                    // seam and lid. It cannot inherit orbital rim kinks.
                    Vector3 n = (p - globeCentre).normalized;
                    Vector2 eyeUV = new Vector2(.14258f + (p.x - centre.x) * 5.10f,
                        .12109f + (p.y - centre.y - .00038f) * 5.10f);
                    AddBoundVertex(f.ToWorld(p), f.Direction(n), eyeUV, inverseBind, weight,
                        vertices, normals, uv, weights);
                }
            }
            for (int row = 0; row < domeRows; row++)
                for (int segment = 0; segment < segments; segment++)
                {
                    int a = start + row * (segments + 1) + segment;
                    Quad(indices, a, a + 1, a + segments + 2, a + segments + 1, true);
                }
        }

        static void AddBoundVertex(Vector3 world, Vector3 normal, Vector2 tex,
            Matrix4x4 inverseBind, BoneWeight weight, List<Vector3> vertices,
            List<Vector3> normals, List<Vector2> uv, List<BoneWeight> weights)
        {
            vertices.Add(inverseBind.MultiplyPoint3x4(world));
            normals.Add(inverseBind.MultiplyVector(normal).normalized);
            uv.Add(tex); weights.Add(weight);
        }
        static void Quad(List<int> list, int a, int b, int c, int d, bool reverse)
        {
            list.Add(a); list.Add(reverse ? c : b); list.Add(reverse ? b : c);
            list.Add(a); list.Add(reverse ? d : c); list.Add(reverse ? c : d);
        }

        // Both replacement hair and preserved skin use this exact signed
        // atlas boundary. Their small overlap has no uncovered source region.
        static float ScalpHairline(Vector2 tex)
        {
            float around = Mathf.Abs(tex.x - .5f) * 2f;
            float side = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.14f, .58f, around));
            float back = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.62f, .96f, around));
            float fringe = (1f - side) * (.5f + .5f * Mathf.Sin(tex.x * 96f + 1.1f));
            return .836f - side * .039f - back * .024f - fringe * .004f +
                Mathf.Sin(tex.x * 113f) * .0012f;
        }

        struct PreservedSkinVertex
        {
            public int Index;
            public Vector3 P, N;
            public Vector2 UV;
        }

        static void AddVisibleSkinTriangle(int a, int b, int c, int headIndex,
            List<Vector3> vertices, List<Vector3> normals, List<Vector2> uv,
            List<BoneWeight> weights, List<int> indices)
        {
            // Keep a narrow strip of original skin beneath the hairline;
            // remove only painted scalp that the closed opaque hair replaces.
            // This is source geometry replacement, not a depth-bias trick.
            const float underlapUV = .004f;
            float da = uv[a].y - ScalpHairline(uv[a]) - underlapUV;
            float db = uv[b].y - ScalpHairline(uv[b]) - underlapUV;
            float dc = uv[c].y - ScalpHairline(uv[c]) - underlapUV;
            if (da <= 0f && db <= 0f && dc <= 0f)
            { indices.Add(a); indices.Add(b); indices.Add(c); return; }
            // The audited scalp is rigidly bound to Head. An unfamiliar mesh
            // must keep its original skin rather than alter mixed neck weights.
            bool HeadBound(BoneWeight weight) => weight.boneIndex0 == headIndex && weight.weight0 >= .9999f;
            if (!HeadBound(weights[a]) || !HeadBound(weights[b]) || !HeadBound(weights[c]))
            { indices.Add(a); indices.Add(b); indices.Add(c); return; }
            if (da > 0f && db > 0f && dc > 0f) return;
            Span<PreservedSkinVertex> polygon = stackalloc PreservedSkinVertex[3] {
                new PreservedSkinVertex { Index = a, P = vertices[a], N = normals[a], UV = uv[a] },
                new PreservedSkinVertex { Index = b, P = vertices[b], N = normals[b], UV = uv[b] },
                new PreservedSkinVertex { Index = c, P = vertices[c], N = normals[c], UV = uv[c] }
            };
            Span<PreservedSkinVertex> clipped = stackalloc PreservedSkinVertex[4];
            int clippedCount = 0;
            for (int i = 0; i < 3; i++)
            {
                PreservedSkinVertex p = polygon[i], q = polygon[(i + 1) % 3];
                float dp = p.UV.y - ScalpHairline(p.UV) - underlapUV;
                float dq = q.UV.y - ScalpHairline(q.UV) - underlapUV;
                bool insideP = dp <= 0f, insideQ = dq <= 0f;
                if (insideP) clipped[clippedCount++] = p;
                if (insideP != insideQ)
                {
                    float t = dp / (dp - dq);
                    clipped[clippedCount++] = new PreservedSkinVertex { Index = -1,
                        P = Vector3.Lerp(p.P, q.P, t), N = Vector3.Lerp(p.N, q.N, t).normalized,
                        UV = Vector2.Lerp(p.UV, q.UV, t) };
                }
            }
            if (clippedCount < 3) return;
            Span<int> polygonIndices = stackalloc int[4];
            BoneWeight headWeight = new BoneWeight { boneIndex0 = headIndex, weight0 = 1f };
            for (int i = 0; i < clippedCount; i++)
            {
                PreservedSkinVertex vertex = clipped[i];
                if (vertex.Index >= 0) { polygonIndices[i] = vertex.Index; continue; }
                polygonIndices[i] = vertices.Count;
                vertices.Add(vertex.P); normals.Add(vertex.N); uv.Add(vertex.UV); weights.Add(headWeight);
            }
            for (int i = 1; i < clippedCount - 1; i++)
            { indices.Add(polygonIndices[0]); indices.Add(polygonIndices[i]); indices.Add(polygonIndices[i + 1]); }
        }

        Mesh BuildHair(FaceFrame f)
        {
            var hair = new HairBuilder(head, f);
            // Copy the actual scalp surface, clipped along its photographed
            // hairline. The opaque shell covers the old painted striped scalp
            // without placing a generic sphere above the existing skull.
            int[] triangles = f.SourceTriangles;
            for (int i = 0; i < triangles.Length; i += 3)
                hair.ScalpTriangle(triangles[i], triangles[i + 1], triangles[i + 2]);
            // Every narrow clump follows the same projected comb field.
            // There is no second, opposing family of broad forelock straps.
            float[] levels = { .10f, .48f, 1.10f, 2.50f };
            for (int ring = 0; ring < levels.Length; ring++)
                for (int i = 0; i < 24; i++)
                {
                    float angle = (i + ring * .37f) * Mathf.PI * 2f / 24f;
                    int id = ring * 24 + i;
                    Vector3 direction = new Vector3(Mathf.Sin(angle), levels[ring], Mathf.Cos(angle));
                    float variation = .5f + .5f * Mathf.Sin(id * 2.39996f);
                    float length = Mathf.Lerp(.036f, .068f, ring / 3f) * Mathf.Lerp(.87f, 1.10f, variation);
                    hair.FlowClump(direction.normalized, length, .0025f + variation * .0020f, 8, id);
                }
            for (int i = 0; i < 12; i++)
            {
                float angle = Mathf.Lerp(105f, 255f, i / 11f) * Mathf.Deg2Rad;
                hair.FlowClump(new Vector3(Mathf.Sin(angle), -.35f, Mathf.Cos(angle)).normalized,
                    .022f, .0025f + (i % 3) * .00035f, 4, 96 + i);
            }
            return hair.Finish();
        }

        sealed class HairBuilder
        {
            readonly Transform head;
            readonly FaceFrame f;
            readonly List<Vector3> vertices = new List<Vector3>(7500);
            readonly List<Vector3> normals = new List<Vector3>(7500);
            readonly List<Vector4> tangents = new List<Vector4>(7500);
            readonly List<Vector2> uv = new List<Vector2>(7500);
            readonly List<Color> colors = new List<Color>(7500);
            readonly List<int> triangles = new List<int>(24000);
            // Rays share one origin. The signs and descending magnitudes of XYZ
            // divide directions into 48 sectors. A triangle belongs to every
            // sector whose three bounding half-spaces it may intersect.
            const int SectorCount = 48;
            readonly List<int>[] scalpSectors = new List<int>[SectorCount];
            readonly List<ScalpRayTriangle> scalpTriangles = new List<ScalpRayTriangle>();

            // All clump rays start at skullCentre. Compute the direction-independent
            // parts of the ray/triangle test once for each source triangle.
            struct ScalpRayTriangle
            {
                internal Vector3Int indices;
                internal Vector3 edge1, edge2, fromVertex, cross;
                internal float distanceNumerator;
            }
            readonly List<ScalpVertex> clipInput = new List<ScalpVertex>(3);
            readonly List<ScalpVertex> clipOutput = new List<ScalpVertex>(4);
            readonly List<Vector3> points = new List<Vector3>(9);
            readonly List<Vector3> outwardNormals = new List<Vector3>(9);

            static int RaySector(Vector3 direction)
            {
                int signs = (direction.x < 0f ? 1 : 0) | (direction.y < 0f ? 2 : 0) |
                    (direction.z < 0f ? 4 : 0);
                Vector3 magnitudes = new Vector3(Mathf.Abs(direction.x), Mathf.Abs(direction.y), Mathf.Abs(direction.z));
                int first = magnitudes.x >= magnitudes.y ? 0 : 1;
                if (magnitudes.z > magnitudes[first]) first = 2;
                int next = (first + 1) % 3, other = (first + 2) % 3;
                return signs * 6 + first * 2 + (magnitudes[next] >= magnitudes[other] ? 0 : 1);
            }

            static bool OutsidePlane(float a, float b, float c)
            {
                // Include shared boundaries even after position subtraction.
                const float tolerance = .00001f;
                return a < -tolerance && b < -tolerance && c < -tolerance;
            }

            void IndexScalpTriangle(int a, int b, int c)
            {
                Vector3 pa = f.Metric[a] - skullCentre, pb = f.Metric[b] - skullCentre,
                    pc = f.Metric[c] - skullCentre;
                Vector3 edge1 = f.Metric[b] - f.Metric[a], edge2 = f.Metric[c] - f.Metric[a];
                Vector3 fromVertex = skullCentre - f.Metric[a];
                Vector3 cross = Vector3.Cross(fromVertex, edge1);
                int triangleIndex = scalpTriangles.Count;
                scalpTriangles.Add(new ScalpRayTriangle {
                    indices = new Vector3Int(a, b, c), edge1 = edge1, edge2 = edge2,
                    fromVertex = fromVertex, cross = cross, distanceNumerator = Vector3.Dot(edge2, cross)
                });
                for (int signs = 0; signs < 8; signs++)
                {
                    var sign = new Vector3((signs & 1) == 0 ? 1f : -1f,
                        (signs & 2) == 0 ? 1f : -1f, (signs & 4) == 0 ? 1f : -1f);
                    Vector3 p = Vector3.Scale(pa, sign), q = Vector3.Scale(pb, sign), r = Vector3.Scale(pc, sign);
                    if (OutsidePlane(p.x, q.x, r.x) || OutsidePlane(p.y, q.y, r.y) ||
                        OutsidePlane(p.z, q.z, r.z)) continue;
                    for (int order = 0; order < 6; order++)
                    {
                        int first = order / 2;
                        int second = (first + 1 + (order & 1)) % 3;
                        int third = 3 - first - second;
                        if (OutsidePlane(p[first] - p[second], q[first] - q[second], r[first] - r[second]) ||
                            OutsidePlane(p[second] - p[third], q[second] - q[third], r[second] - r[third])) continue;
                        int sector = signs * 6 + order;
                        if (scalpSectors[sector] == null) scalpSectors[sector] = new List<int>();
                        scalpSectors[sector].Add(triangleIndex);
                    }
                }
            }
            readonly Vector3 skullCentre, combDirection;
            readonly Vector3[] scalpNormals;
            // The atlas wraps front at U=.5 and nape at U=0/1. A shaped
            // lower edge follows the forehead, temples and neck separately.
            static float Hairline(Vector2 tex) => ScalpHairline(tex);
            struct ScalpVertex { public Vector3 P, N; public Vector2 UV; }

            public HairBuilder(Transform head, FaceFrame frame)
            {
                this.head = head; f = frame;
                skullCentre = new Vector3(0f, f.Top * .31f, (f.Back + f.Front) * .5f);
                combDirection = f.Direction(new Vector3(.92f, -.27f, .55f).normalized);
                scalpNormals = BuildScalpNormals();
            }
            Vector3[] BuildScalpNormals()
            {
                var sums = new Dictionary<Vector3Int, Vector3>();
                var keys = new Vector3Int[f.World.Length];
                for (int i = 0; i < keys.Length; i++)
                {
                    Vector3 p = f.Metric[i] * 100000f;
                    keys[i] = new Vector3Int(Mathf.RoundToInt(p.x), Mathf.RoundToInt(p.y), Mathf.RoundToInt(p.z));
                }
                Vector3 centre = f.ToWorld(skullCentre);
                int[] source = f.SourceTriangles;
                for (int i = 0; i < source.Length; i += 3)
                {
                    int a = source[i], b = source[i + 1], c = source[i + 2];
                    if (a >= keys.Length || b >= keys.Length || c >= keys.Length ||
                        !f.Surface[a] || !f.Surface[b] || !f.Surface[c]) continue;
                    Vector3 ab = (f.World[b] - f.World[a]).normalized;
                    Vector3 ac = (f.World[c] - f.World[a]).normalized;
                    Vector3 n = Vector3.Cross(ab, ac).normalized;
                    if (Vector3.Dot(n, (f.World[a] + f.World[b] + f.World[c]) / 3f - centre) < 0f) n = -n;
                    AccumulateNormal(sums, keys[a], n);
                    AccumulateNormal(sums, keys[b], n);
                    AccumulateNormal(sums, keys[c], n);
                }
                var result = new Vector3[keys.Length];
                for (int i = 0; i < result.Length; i++)
                {
                    Vector3 radial = f.World[i] - centre;
                    Vector3 n = sums.TryGetValue(keys[i], out Vector3 sum) ? sum.normalized : radial.normalized;
                    if (n.sqrMagnitude < .5f) n = radial.normalized;
                    if (Vector3.Dot(n, radial) < 0f) n = -n;
                    result[i] = n;
                }
                return result;
            }
            static void AccumulateNormal(Dictionary<Vector3Int, Vector3> sums, Vector3Int key, Vector3 normal)
            {
                sums.TryGetValue(key, out Vector3 prior);
                sums[key] = prior + normal;
            }
            public void ScalpTriangle(int a, int b, int c)
            {
                if (!f.Surface[a] || !f.Surface[b] || !f.Surface[c]) return;
                // Retain nearby forehead/temple faces for ray fitting as well
                // as visible hair faces. A root below the clipped cap must be
                // located on the real head, not an ellipsoid fallback.
                if (f.UV[a].y >= .67f || f.UV[b].y >= .67f || f.UV[c].y >= .67f)
                    IndexScalpTriangle(a, b, c);
                if (f.UV[a].y < Hairline(f.UV[a]) && f.UV[b].y < Hairline(f.UV[b]) &&
                    f.UV[c].y < Hairline(f.UV[c])) return;
                var polygon = clipInput;
                polygon.Clear();
                polygon.Add(new ScalpVertex { P = f.World[a], N = scalpNormals[a], UV = f.UV[a] });
                polygon.Add(new ScalpVertex { P = f.World[b], N = scalpNormals[b], UV = f.UV[b] });
                polygon.Add(new ScalpVertex { P = f.World[c], N = scalpNormals[c], UV = f.UV[c] });
                var clipped = clipOutput;
                clipped.Clear();
                for (int i = 0; i < polygon.Count; i++)
                {
                    ScalpVertex p = polygon[i], q = polygon[(i + 1) % polygon.Count];
                    float distanceP = p.UV.y - Hairline(p.UV), distanceQ = q.UV.y - Hairline(q.UV);
                    bool insideP = distanceP >= 0f, insideQ = distanceQ >= 0f;
                    if (insideP) clipped.Add(p);
                    if (insideP != insideQ)
                    {
                        float t = distanceP / (distanceP - distanceQ);
                        clipped.Add(new ScalpVertex { P = Vector3.Lerp(p.P, q.P, t),
                            N = Vector3.Lerp(p.N, q.N, t).normalized, UV = Vector2.Lerp(p.UV, q.UV, t) });
                    }
                }
                if (clipped.Count < 3) return;
                int start = vertices.Count;
                foreach (var p in clipped)
                {
                    float growth = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, .034f, p.UV.y - Hairline(p.UV)));
                    float relief = Mathf.Lerp(.00025f, BulkVolume(p.P), growth);
                    Vector3 tangent = FlowTangent(p.N);
                    Vector3 metric = f.ToMetric(p.P);
                    Vector2 strandUV = new Vector2((metric.x * -.513f + metric.z * .858f) * 90f,
                        (metric.x * .858f + metric.z * .513f) * 15f);
                    Add(p.P + p.N * relief, p.N, tangent, strandUV, .80f + growth * .06f);
                }
                for (int i = 1; i < clipped.Count - 1; i++)
                { triangles.Add(start); triangles.Add(start + i); triangles.Add(start + i + 1); }
            }
            Vector3 Surface(Vector3 direction, out Vector3 normal)
                => Surface(direction, out normal, out _);

            Vector3 Surface(Vector3 direction, out Vector3 normal, out Vector2 tex)
            {
                float best = float.PositiveInfinity;
                Vector3 answer = skullCentre, foundNormal = direction;
                Vector2 foundUV = new Vector2(.5f, 0f);
                var candidates = scalpSectors[RaySector(direction)];
                int count = candidates == null ? 0 : candidates.Count;
                for (int i = 0; i < count; i++)
                {
                    ScalpRayTriangle fit = scalpTriangles[candidates[i]];
                    Vector3 h = Vector3.Cross(direction, fit.edge2);
                    float det = Vector3.Dot(fit.edge1, h);
                    if (Mathf.Abs(det) < 1e-8f) continue;
                    float inverse = 1f / det;
                    float u = inverse * Vector3.Dot(fit.fromVertex, h);
                    if (u < 0 || u > 1) continue;
                    float v = inverse * Vector3.Dot(direction, fit.cross);
                    if (v < 0 || u + v > 1) continue;
                    float t = inverse * fit.distanceNumerator;
                    if (t < .002f || t >= best) continue;
                    best = t; answer = skullCentre + direction * t;
                    Vector3Int triangle = fit.indices;
                    foundUV = f.UV[triangle.x] * (1f - u - v) + f.UV[triangle.y] * u + f.UV[triangle.z] * v;
                    foundNormal = (scalpNormals[triangle.x] * (1f - u - v) + scalpNormals[triangle.y] * u +
                        scalpNormals[triangle.z] * v).normalized;
                }
                if (float.IsInfinity(best))
                {
                    float rx = Mathf.Clamp(f.HalfWidth, .065f, .12f);
                    float ry = Mathf.Max(.055f, f.Top - skullCentre.y);
                    float rz = Mathf.Clamp((f.Front - f.Back) * .5f, .070f, .12f);
                    float distance = 1f / Mathf.Sqrt(direction.x * direction.x / (rx * rx) +
                        direction.y * direction.y / (ry * ry) + direction.z * direction.z / (rz * rz));
                    answer = skullCentre + direction * distance;
                    foundNormal = f.Direction(new Vector3(direction.x / rx, direction.y / ry, direction.z / rz).normalized);
                }
                normal = foundNormal; tex = foundUV;
                return f.ToWorld(answer);
            }
            Vector3 FitRootToCap(Vector3 direction)
            {
                Surface(direction, out _, out Vector2 tex);
                if (tex.y >= Hairline(tex) + .003f) return direction;
                Vector3 horizontal = new Vector3(direction.x, 0f, direction.z).normalized;
                float low = direction.y / Mathf.Max(.001f, new Vector2(direction.x, direction.z).magnitude);
                float high = Mathf.Max(.9f, low + .4f);
                for (int iteration = 0; iteration < 10; iteration++)
                {
                    float elevation = (low + high) * .5f;
                    Vector3 trial = (horizontal + Vector3.up * elevation).normalized;
                    Surface(trial, out _, out tex);
                    if (tex.y >= Hairline(tex) + .003f) high = elevation;
                    else low = elevation;
                }
                return (horizontal + Vector3.up * high).normalized;
            }
            float BulkVolume(Vector3 world)
            {
                Vector3 metric = f.ToMetric(world);
                float crown = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.040f, .084f, metric.y));
                float middle = 1f - Mathf.Clamp01(Mathf.Abs(metric.x) / .10f);
                float sweepX = (metric.x + .032f) / .045f;
                float sweepZ = (metric.z - .008f) / .065f;
                float sweptCrest = Mathf.Exp(-sweepX * sweepX - sweepZ * sweepZ) * .013f;
                // The closed mass has one broad asymmetric swept crest, not
                // a uniform spherical cap. Fine locks share this envelope.
                return .0008f + crown * (.0090f + middle * .0030f + sweptCrest);
            }
            Vector3 FlowTangent(Vector3 normal)
            {
                Vector3 tangent = Vector3.ProjectOnPlane(combDirection, normal);
                if (tangent.sqrMagnitude < .0001f)
                    tangent = Vector3.ProjectOnPlane(-f.Up + f.Forward * .1f, normal);
                return tangent.normalized;
            }
            public void FlowClump(Vector3 direction, float length, float width, int steps, int strand)
            {
                direction = FitRootToCap(direction);
                points.Clear();
                outwardNormals.Clear();
                Vector3 surface = Surface(direction, out Vector3 normal, out Vector2 tex);
                float step = length / steps;
                for (int i = 0; i <= steps; i++)
                {
                    Vector3 metric = f.ToMetric(surface);
                    float front = Mathf.SmoothStep(0f, 1f,
                        Mathf.InverseLerp(f.Front - .060f, f.Front - .020f, metric.z));
                    // Only the front fringe can end a few millimetres below
                    // the cap. Nape/side strands stop inside it, so no detached
                    // dark fragments can hang on the animated neck.
                    float minimumCoverage = Mathf.Lerp(.001f, -.014f, front);
                    if (i > 0 && tex.y - Hairline(tex) < minimumCoverage) break;
                    points.Add(surface + normal * (BulkVolume(surface) + .00015f + (strand % 3) * .00004f));
                    outwardNormals.Add(normal);
                    if (i == steps) break;
                    Vector3 probe = surface + FlowTangent(normal) * step;
                    direction = (f.ToMetric(probe) - skullCentre).normalized;
                    surface = Surface(direction, out normal, out tex);
                }
                if (points.Count < 3) return;
                const int sides = 4;
                int start = vertices.Count;
                for (int i = 0; i < points.Count; i++)
                {
                    float t = i / (float)(points.Count - 1);
                    Vector3 tangent = (points[Mathf.Min(i + 1, points.Count - 1)] -
                        points[Mathf.Max(i - 1, 0)]).normalized;
                    Vector3 across = Vector3.Cross(tangent, outwardNormals[i]).normalized;
                    Vector3 outward = Vector3.Cross(across, tangent).normalized;
                    if (Vector3.Dot(outward, outwardNormals[i]) < 0f) { outward = -outward; across = -across; }
                    float root = Mathf.Lerp(.25f, 1f, Mathf.SmoothStep(0f, 1f, t / .15f));
                    float taper = Mathf.Lerp(1f, .012f, Mathf.Pow(t, 1.75f));
                    float sectionWidth = width * root * taper;
                    float thickness = (.00065f + (strand % 3) * .00008f) * taper;
                    for (int side = 0; side <= sides; side++)
                    {
                        float angle = side / (float)sides * Mathf.PI;
                        float cosine = Mathf.Cos(angle), sine = Mathf.Sin(angle);
                        Vector3 p = points[i] + across * (cosine * sectionWidth * .5f) +
                            outward * (sine * thickness * .5f);
                        Vector3 n = (across * (cosine / Mathf.Max(.00001f, sectionWidth)) +
                            outward * (sine / Mathf.Max(.00001f, thickness))).normalized;
                        float shade = .88f + .035f * Mathf.Sin(strand * 2.17f) + .04f * t;
                        Add(p, n, tangent, new Vector2(side / (float)sides, t), shade);
                    }
                }
                for (int i = 0; i < points.Count - 1; i++)
                    for (int side = 0; side < sides; side++)
                    {
                        int a = start + i * (sides + 1) + side;
                        Quad(triangles, a, a + 1, a + sides + 2, a + sides + 1, true);
                    }
            }
            void Add(Vector3 p, Vector3 n, Vector3 tangent, Vector2 tex, float shade)
            {
                vertices.Add(head.InverseTransformPoint(p));
                normals.Add(head.InverseTransformDirection(n).normalized);
                Vector3 t = head.InverseTransformDirection(tangent).normalized;
                tangents.Add(new Vector4(t.x, t.y, t.z, 1f));
                uv.Add(tex); colors.Add(new Color(shade, shade, shade, 1));
            }
            public Mesh Finish()
            {
                if (vertices.Count == 0) return null;
                var mesh = new Mesh { name = "Vanguard Layered Swept Hair" };
                mesh.SetVertices(vertices); mesh.SetNormals(normals); mesh.SetTangents(tangents);
                mesh.SetUVs(0, uv); mesh.SetColors(colors); mesh.SetTriangles(triangles, 0);
                mesh.RecalculateBounds(); mesh.UploadMeshData(false);
                return mesh;
            }
        }

        static Material GetHairFinish()
        {
            if (hairFinish != null) return hairFinish;
            Shader shader = Resources.Load<Shader>("AarisHeroHair");
            if (shader == null || !shader.isSupported)
                shader = AarisShaderCache.Find("Universal Render Pipeline/Lit");
            if (shader == null) return null;
            hairFinish = new Material(shader) { name = "Vanguard Dark Espresso Hair", enableInstancing = true };
            hairFinish.SetColor("_BaseColor", new Color(.047f, .029f, .018f, 1));
            hairFinish.SetFloat("_Smoothness", .22f);
            hairFinish.SetFloat("_Metallic", 0f);
            return hairFinish;
        }

        void OnDestroy()
        {
            if (faceSkin != null && faceSkin.sharedMesh == tailoredFace) faceSkin.sharedMesh = originalFace;
            if (tailoredFace != null) Destroy(tailoredFace);
            if (hairMesh != null) Destroy(hairMesh);
            if (ownsFinish && --finishUsers == 0 && hairFinish != null)
            { Destroy(hairFinish); hairFinish = null; }
        }
    }
}
