#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace Aaris.MapReview.Editor
{
    // Read actual imported meshes and prefab transforms. No mesh, material,
    // transform, prefab, scene, or importer is changed by this fixture.
    public static class AarisGTWheelFaceQA
    {
        [Serializable] sealed class Wheel
        {
            public string name;
            public int nativeOutboardXSign, visibleSpokeRuns;
            public float spokeRotorSeparation, capRotorSeparation, scale;
            public Vector3 nativeMeshCenter, prefabCenter;
        }
        [Serializable] sealed class Report
        {
            public string result, unity;
            public string scope = "Native Unity imported GT wheel mesh visibility from the actual prefab outboard side. CPU triangle rays use real imported positions/normals and prefab transforms; this is geometry evidence, not a GPU render or driving test.";
            public List<Wheel> wheels = new List<Wheel>();
            public List<string> errors = new List<string>();
        }
        static void Need(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }

        static float Nearest(Vector3[] vertices, Vector3[] normals, int[] indices, int side, float y, float z)
        {
            float nearest = float.NegativeInfinity;
            for (int i = 0; i < indices.Length; i += 3)
            {
                int ia = indices[i], ib = indices[i + 1], ic = indices[i + 2];
                if (side * (normals[ia].x + normals[ib].x + normals[ic].x) <= 0f) continue;
                Vector3 a = vertices[ia], b = vertices[ib], c = vertices[ic];
                float d = (b.z - c.z) * (a.y - c.y) + (c.y - b.y) * (a.z - c.z);
                if (Mathf.Abs(d) < 1e-10f) continue;
                float u = ((b.z - c.z) * (y - c.y) + (c.y - b.y) * (z - c.z)) / d;
                float v = ((c.z - a.z) * (y - c.y) + (a.y - c.y) * (z - c.z)) / d;
                if (Mathf.Min(u, Mathf.Min(v, 1f - u - v)) < -1e-5f) continue;
                nearest = Mathf.Max(nearest, side * (u * a.x + v * b.x + (1f - u - v) * c.x));
            }
            Need(!float.IsInfinity(nearest) && !float.IsNaN(nearest), "Native outboard ray missed a front-facing Chrome surface");
            return nearest;
        }

        static void Inspect(Report report)
        {
            var source = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Resources/AarisVehicles/PremiumRoadGT/AarisRoadGT.prefab");
            Need(source != null, "GT prefab is missing");
            foreach (string suffix in new[] { "fl", "fr", "rl", "rr" })
            {
                Transform wheel = null;
                foreach (Transform child in source.GetComponentsInChildren<Transform>(true))
                    if (child.name == "wheel_" + suffix) { wheel = child; break; }
                Need(wheel != null, "Native wheel transform is missing: " + suffix);
                MeshFilter[] filters = wheel.GetComponentsInChildren<MeshFilter>(true);
                Need(filters.Length == 1 && filters[0].sharedMesh != null, "Unexpected native GT wheel mesh layout");
                MeshFilter filter = filters[0]; Mesh mesh = filter.sharedMesh;
                Need(mesh.subMeshCount == 2, "GT wheel material contract changed");
                Matrix4x4 toRoot = source.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                Matrix4x4 normalMatrix = toRoot.inverse.transpose;
                Need(Mathf.Abs(toRoot.MultiplyVector(Vector3.right).normalized.x) > .999f, "Native axle is not parallel to the prefab X axis");
                Vector3[] vertices = new Vector3[mesh.vertexCount], normals = new Vector3[mesh.vertexCount];
                int[] indices;
                using (Mesh.MeshDataArray snapshot = MeshUtility.AcquireReadOnlyMeshData(mesh))
                using (var points = new NativeArray<Vector3>(mesh.vertexCount, Allocator.Temp))
                using (var directions = new NativeArray<Vector3>(mesh.vertexCount, Allocator.Temp))
                using (var triangles = new NativeArray<int>(snapshot[0].GetSubMesh(0).indexCount, Allocator.Temp))
                {
                    snapshot[0].GetVertices(points); snapshot[0].GetNormals(directions); snapshot[0].GetIndices(triangles, 0, true);
                    for (int i = 0; i < mesh.vertexCount; i++)
                    { vertices[i] = toRoot.MultiplyPoint3x4(points[i]); normals[i] = normalMatrix.MultiplyVector(directions[i]).normalized; }
                    indices = triangles.ToArray();
                }
                Bounds bounds = new Bounds(vertices[0], Vector3.zero);
                foreach (Vector3 vertex in vertices) bounds.Encapsulate(vertex);
                int side = bounds.center.x < 0f ? -1 : 1;
                Need((suffix.EndsWith("l") ? -1 : 1) == side, "Wheel semantic side disagrees with its actual native prefab position");
                float sourceRadius = suffix.StartsWith("r") ? .361f : .343f;
                float scale = (bounds.size.y + bounds.size.z) * .25f / sourceRadius;
                var samples = new float[180]; float minimum = float.PositiveInfinity, maximum = float.NegativeInfinity;
                for (int i = 0; i < samples.Length; i++)
                {
                    float angle = i * Mathf.PI * 2f / samples.Length;
                    samples[i] = Nearest(vertices, normals, indices, side,
                        bounds.center.y + .150f * scale * Mathf.Cos(angle), bounds.center.z + .150f * scale * Mathf.Sin(angle));
                    minimum = Mathf.Min(minimum, samples[i]); maximum = Mathf.Max(maximum, samples[i]);
                }
                float cutoff = (minimum + maximum) * .5f; int runs = 0;
                for (int i = 0; i < samples.Length; i++)
                    if (samples[i] > cutoff && samples[(i + samples.Length - 1) % samples.Length] <= cutoff) runs++;
                float cap = Nearest(vertices, normals, indices, side, bounds.center.y, bounds.center.z);
                var row = new Wheel { name = suffix, nativeOutboardXSign = side, visibleSpokeRuns = runs,
                    spokeRotorSeparation = maximum - minimum, capRotorSeparation = cap - minimum,
                    scale = scale, nativeMeshCenter = mesh.bounds.center, prefabCenter = bounds.center };
                report.wheels.Add(row);
                Need(maximum - minimum > .030f * scale && runs == 10,
                    "Native outboard brake face hides the ten spokes: " + suffix + "; clearance=" + (maximum - minimum) + "; visible runs=" + runs);
                Need(cap - minimum > .025f * scale, "Native center cap is hidden behind the brake rotor: " + suffix);
            }
        }

        public static void RunBatch()
        {
            Need(Application.isBatchMode, "Use a separate native batch Editor for wheel evidence");
            string folder = Environment.GetEnvironmentVariable("AARIS_GT_WHEEL_QA_DIR");
            Need(!string.IsNullOrEmpty(folder) && Path.GetFullPath(folder).StartsWith("/tmp/", StringComparison.Ordinal), "Set a private /tmp evidence directory");
            var report = new Report { unity = Application.unityVersion, result = "FAIL" }; int exit = 1;
            try { Inspect(report); report.result = "PASS"; exit = 0; }
            catch (Exception error) { report.errors.Add(error.ToString()); }
            Directory.CreateDirectory(folder); File.WriteAllText(Path.Combine(folder, "gt-wheel-native-face-evidence.json"), JsonUtility.ToJson(report, true));
            Debug.Log("AARIS_GT_WHEEL_NATIVE_FACE_" + report.result + " wheels=" + report.wheels.Count);
            EditorApplication.Exit(exit);
        }
    }
}
#endif
