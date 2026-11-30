#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>Finite Editor tests on temporary meshes, without scene/asset writes or PhysX side effects.</summary>
    public static class AarisArchitectureAmbientVisibilityQA
    {
        [Serializable] sealed class Report
        {
            public string status, unityVersion, revision, geometryRevision, sourceFingerprint, startedUtc, completedUtc;
            public string scope = "Offline vertex-alpha visibility and mesh/physics invariants; no screenshot, lighting-quality, Play Mode or device-performance approval.";
            public int checks, failures, analyticQueries, acceleratorComparisons, sharedLodSamples;
            public double elapsedMilliseconds;
            public string[] failureDetails;
            public StyleReport[] styles;
        }
        [Serializable] sealed class StyleReport
        {
            public string style;
            public int[] triangles;
            public int sharedLodSamples;
            public bool repeatedBakeIdentical, geometryRgbAndPhysicsUnchanged;
            public AarisArchitectureAmbientVisibility.Statistics initialBake, repeatedBake;
        }
        [Serializable] sealed class PhysicsState
        {
            public AarisBattleRoyaleHouseGeometry.Solid[] solids;
            public AarisBattleRoyaleHouseGeometry.Aperture[] apertures;
            public AarisBattleRoyaleHouseGeometry.StairRoute[] stairs;
            public AarisBattleRoyaleHouseGeometry.TraversalRoute[] traversal;
            public Bounds bounds;
        }
        [Serializable] sealed class CaptureStatus { public string status; }
        sealed class Sample { internal float alpha; internal int mask; }
        static Report report;
        static readonly List<string> failures = new List<string>();
        static readonly List<StyleReport> styles = new List<StyleReport>();

        [MenuItem("Aaris/CI/Verify architectural ambient visibility")]
        public static void Run()
        {
            var watch = Stopwatch.StartNew();
            report = new Report { status = "failed", unityVersion = Application.unityVersion,
                revision = AarisArchitectureAmbientVisibility.Revision, geometryRevision = AarisBattleRoyaleHouseGeometry.Revision,
                startedUtc = DateTime.UtcNow.ToString("o") };
            failures.Clear(); styles.Clear();
            string sceneState = SceneState();
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
                    throw new InvalidOperationException("EDITOR_BUSY");
                report.sourceFingerprint = SourceFingerprint();
                const string capture = "/tmp/aaris-world-upgrade/review-status.json";
                if (File.Exists(capture))
                {
                    var state = JsonUtility.FromJson<CaptureStatus>(File.ReadAllText(capture));
                    if (state != null && (state.status == "loading" || state.status == "capturing"))
                        throw new InvalidOperationException("NATIVE_CAPTURE_IN_PROGRESS");
                }
                Case("analytic plane and self-bias", VerifyPlane);
                Case("open aperture and two-sided rays", VerifyAperture);
                Case("closed room and open sky", VerifyRoom);
                Case("physical metre coordinates and invalid inputs", VerifyPhysicalCoordinates);
                for (int style = 0; style < AarisBattleRoyaleHouseGeometry.Styles.Length; style++)
                {
                    int selected = style;
                    Case(AarisBattleRoyaleHouseGeometry.Styles[style], () => VerifyStyle(selected));
                }
                Check(SceneState() == sceneState, "Loaded scenes, active scene and dirty flags changed");
            }
            catch (Exception error) { failures.Add("preflight/final preservation: " + error.GetBaseException().Message); }
            report.failures = failures.Count; report.failureDetails = failures.ToArray(); report.styles = styles.ToArray();
            report.status = failures.Count == 0 ? "passed" : "failed";
            report.completedUtc = DateTime.UtcNow.ToString("o"); report.elapsedMilliseconds = watch.Elapsed.TotalMilliseconds;
            string directory = "/tmp/aaris-world-upgrade/ambient-visibility-qa/" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ");
            Directory.CreateDirectory(directory);
            string result = Path.Combine(directory, "report.json");
            File.WriteAllText(result, JsonUtility.ToJson(report, true));
            File.WriteAllText("/tmp/aaris-world-upgrade/ambient-visibility-qa/latest-report-path.txt", result + "\n");
            if (failures.Count != 0) throw new InvalidOperationException("AMBIENT_VISIBILITY_QA_FAILED " + failures.Count + " " + result);
            UnityEngine.Debug.Log("AMBIENT_VISIBILITY_QA_PASS checks=" + report.checks + " rays=" + report.acceleratorComparisons + " " + result);
        }

        public static void RunBatch()
        {
            try { Run(); EditorApplication.Exit(0); }
            catch (Exception error) { UnityEngine.Debug.LogError(error); EditorApplication.Exit(1); }
        }

        static void Case(string label, Action action)
        {
            try { action(); }
            catch (Exception error) { failures.Add(label + ": " + error.GetBaseException().Message); }
        }
        static void Check(bool value, string reason)
        {
            report.checks++;
            if (!value) throw new InvalidOperationException(reason);
        }
        static string SceneState()
        {
            var state = new System.Text.StringBuilder();
            state.Append(SceneManager.GetActiveScene().handle).Append('|').Append(SceneManager.sceneCount);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                state.Append('|').Append(scene.handle).Append(':').Append(scene.path).Append(':').Append(scene.rootCount).Append(':').Append(scene.isDirty);
            }
            return state.ToString();
        }

        static string SourceFingerprint()
        {
            string[] paths = {
                "Assets/AarisWorld/Editor/AarisArchitectureAmbientVisibilityQA.cs",
                "Assets/AarisWorld/Editor/AarisArchitectureAmbientVisibility.cs",
                "Assets/AarisWorld/Editor/AarisBattleRoyaleHouseGeometry.cs",
                "Assets/AarisWorld/Surfaces/AarisWeatheredArchitecture.shader"
            };
            var inputs = new System.Text.StringBuilder();
            using (var sha = SHA256.Create())
            {
                foreach (string path in paths)
                    inputs.Append(path).Append('\t').Append(BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant()).Append('\n');
                return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(inputs.ToString()))).Replace("-", "").ToLowerInvariant();
            }
        }

        static void VerifyPlane()
        {
            var builder = new Fixture();
            builder.Quad(new Vector3(-3,0,-3), new Vector3(-3,0,3), new Vector3(3,0,3), new Vector3(3,0,-3));
            Mesh mesh = builder.Finish();
            try
            {
                var tree = new AarisArchitectureAmbientVisibility.Occluder(mesh, Vector3.zero, 1);
                Ray(tree, new Vector3(0,1,0), Vector3.down, 2, true, "front face");
                Ray(tree, new Vector3(0,-1,0), Vector3.up, 2, true, "back face");
                Ray(tree, new Vector3(0,1,0), Vector3.down, .5f, false, "bounded ray endpoint");
                Ray(tree, new Vector3(4,1,0), Vector3.down, 2, false, "outside plane bounds");
                Ray(tree, new Vector3(0,1,0), Vector3.right, 2, false, "parallel ray");
                Check(tree.Visibility(Vector3.zero, Vector3.up, out int above) == 1 && above == 0, "Outgoing upper face self-occluded");
                Check(tree.Visibility(Vector3.zero, Vector3.down, out int below) == 1 && below == 0, "Outgoing reverse face self-occluded");
                Quaternion tilt = Quaternion.Euler(23,17,11);
                Vector3[] points = mesh.vertices;
                for (int i = 0; i < points.Length; i++) points[i] = tilt * points[i];
                mesh.vertices = points; mesh.RecalculateNormals(); mesh.RecalculateBounds();
                tree = new AarisArchitectureAmbientVisibility.Occluder(mesh, Vector3.zero, 1);
                Vector3 normal = tilt * Vector3.up;
                Check(tree.Visibility(Vector3.zero, normal, out int tilted) == 1 && tilted == 0, "Tilted outgoing face self-occluded");
                Ray(tree, normal, -normal, 2, true, "tilted face");
                Compare(tree, mesh.bounds, 1024, 0x713d95u);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        static void VerifyAperture()
        {
            var builder = new Fixture();
            builder.Box(new Vector3(-2.025f,1.55f,0), new Vector3(1.95f,3.1f,.26f));
            builder.Box(new Vector3(2.025f,1.55f,0), new Vector3(1.95f,3.1f,.26f));
            builder.Box(new Vector3(0,.25f,0), new Vector3(2.1f,.5f,.26f));
            builder.Box(new Vector3(0,2.95f,0), new Vector3(2.1f,.3f,.26f));
            Mesh mesh = builder.Finish();
            try
            {
                var tree = new AarisArchitectureAmbientVisibility.Occluder(mesh, Vector3.zero, 1);
                foreach (float side in new[] { -1f, 1f })
                {
                    Vector3 direction = Vector3.forward * -side;
                    Ray(tree, new Vector3(0,1.5f,side*2), direction, 4, false, "wide open centre");
                    Ray(tree, new Vector3(1.02f,2.77f,side*2), direction, 4, false, "inside clear jamb/lintel edge");
                    Ray(tree, new Vector3(1.08f,1.5f,side*2), direction, 4, true, "solid jamb");
                    Ray(tree, new Vector3(0,.25f,side*2), direction, 4, true, "solid sill");
                    Ray(tree, new Vector3(0,2.9f,side*2), direction, 4, true, "solid lintel");
                    Ray(tree, new Vector3(0,3.2f,side*2), direction, 4, false, "above wall");
                }
                Compare(tree, mesh.bounds, 2048, 0x183e54u);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        static void VerifyRoom()
        {
            var builder = new Fixture(); builder.Box(new Vector3(0,1.55f,0), new Vector3(8,3.1f,8));
            Mesh mesh = builder.Finish();
            try
            {
                var tree = new AarisArchitectureAmbientVisibility.Occluder(mesh, Vector3.zero, 1);
                Check(tree.Visibility(Vector3.zero, Vector3.up, out int inside) == 0 && inside == 32, "Closed room must block the whole floor hemisphere");
                Check(tree.Visibility(new Vector3(0,3.1f,0), Vector3.up, out int sky) == 1 && sky == 0, "Uncovered roof must see open sky");
                Check(tree.Visibility(new Vector3(0,3.1f,0), Vector3.down, out int ceiling) == 0 && ceiling == 32, "Ceiling must sample the enclosed room, not the sky behind it");
                Compare(tree, mesh.bounds, 1024, 0x6e9a17u);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        static void VerifyPhysicalCoordinates()
        {
            var builder = new Fixture();
            builder.Box(new Vector3(0,1.5f,0), new Vector3(8,3,8));
            Mesh original = builder.Finish();
            Mesh[] a = Copies(original), b = Copies(original);
            try
            {
                Vector3 origin = new Vector3(32,8,-16); const float scale = 2;
                foreach (Mesh mesh in b)
                {
                    Vector3[] points = mesh.vertices;
                    for (int i = 0; i < points.Length; i++) points[i] = origin + points[i] / scale;
                    mesh.vertices = points; mesh.RecalculateBounds();
                }
                AarisArchitectureAmbientVisibility.Bake(a, Vector3.zero, 1);
                AarisArchitectureAmbientVisibility.Bake(b, origin, scale);
                for (int lod = 0; lod < 3; lod++)
                {
                    Color[] first = a[lod].colors, second = b[lod].colors;
                    for (int vertex = 0; vertex < first.Length; vertex++) Check(first[vertex].a == second[vertex].a, "Recipe-metre scale/origin changed alpha");
                }
                string[] before = Fingerprints(a, true);
                bool rejected = false;
                try { AarisArchitectureAmbientVisibility.Bake(a, Vector3.zero, float.NaN); }
                catch (InvalidOperationException) { rejected = true; }
                Check(rejected, "Nonfinite scale was not rejected");
                AssertFingerprints(a, before, true, "Invalid input wrote mesh data");
                rejected = false;
                try { AarisArchitectureAmbientVisibility.Bake(new[] { a[0], a[0], a[2] }, Vector3.zero, 1); }
                catch (InvalidOperationException) { rejected = true; }
                Check(rejected, "Aliased visual LOD meshes were not rejected");
                AssertFingerprints(a, before, true, "Aliased input wrote mesh data");
            }
            finally { Destroy(a); Destroy(b); Object.DestroyImmediate(original); }
        }

        static void VerifyStyle(int style)
        {
            var spec = new AarisBattleRoyaleHouseGeometry.Specification { style = style, width = 8.6f, depth = 8.6f,
                localOrigin = new Vector3(.375f,.25f,-.125f), scale = 1.25f, frontGround = -.18f, backGround = -.12f, stairGround = -.1f };
            AarisBattleRoyaleHouseGeometry.Result geometry = null;
            try
            {
                geometry = AarisBattleRoyaleHouseGeometry.Build(spec);
                var row = new StyleReport { style = AarisBattleRoyaleHouseGeometry.Styles[style], triangles = geometry.triangles,
                    initialBake = geometry.ambientVisibility };
                styles.Add(row);
                Check(row.initialBake != null && row.initialBake.geometryAndRgbUnchanged, "First bake invariant proof missing");
                Check(row.initialBake.rays == row.initialBake.uniqueSamples * 32, "Visibility ray budget disagrees with cache");
                Check(row.initialBake.minimumAlpha >= .25f && row.initialBake.minimumAlpha < .65f && row.initialBake.maximumAlpha > .95f && row.initialBake.maximumAlpha <= 1,
                    "Recipe failed to retain both enclosed and exposed ambient samples");
                string[] before = Fingerprints(geometry.levels, false), alpha = Fingerprints(geometry.levels, true);
                string collision = AarisArchitectureAmbientVisibility.Fingerprint(geometry.collision, true);
                string physics = JsonUtility.ToJson(new PhysicsState { solids = geometry.solids, apertures = geometry.apertures,
                    stairs = geometry.stairs, traversal = geometry.traversalRoutes, bounds = geometry.bounds });
                row.repeatedBake = AarisArchitectureAmbientVisibility.Bake(geometry.levels, spec.localOrigin, spec.scale);
                AssertFingerprints(geometry.levels, before, false, "Position/index/normal/tangent/UV/bounds/RGB changed");
                AssertFingerprints(geometry.levels, alpha, true, "Repeated bake changed alpha");
                Check(collision == AarisArchitectureAmbientVisibility.Fingerprint(geometry.collision, true), "Collision mesh changed");
                Check(physics == JsonUtility.ToJson(new PhysicsState { solids = geometry.solids, apertures = geometry.apertures,
                    stairs = geometry.stairs, traversal = geometry.traversalRoutes, bounds = geometry.bounds }), "Solids/apertures/stair/traversal data changed");
                row.repeatedBakeIdentical = true; row.geometryRgbAndPhysicsUnchanged = true;
                var shared = new Dictionary<AarisArchitectureAmbientVisibility.SampleKey, Sample>();
                for (int lod = 0; lod < 3; lod++)
                {
                    Mesh mesh = geometry.levels[lod]; Vector3[] p = mesh.vertices, n = mesh.normals; Color[] colors = mesh.colors;
                    for (int vertex = 0; vertex < p.Length; vertex++)
                    {
                        var key = new AarisArchitectureAmbientVisibility.SampleKey((p[vertex] - spec.localOrigin) * spec.scale, n[vertex]);
                        if (shared.TryGetValue(key, out Sample sample))
                        {
                            Check(sample.alpha == colors[vertex].a, "Shared position/normal sample differs across vertices/LODs");
                            sample.mask |= 1 << lod;
                        }
                        else shared.Add(key, new Sample { alpha = colors[vertex].a, mask = 1 << lod });
                    }
                }
                foreach (Sample sample in shared.Values) if ((sample.mask & (sample.mask - 1)) != 0) row.sharedLodSamples++;
                report.sharedLodSamples += row.sharedLodSamples;
                Check(row.sharedLodSamples >= 24, "Common LOD sample coverage is too small");
                var tree = new AarisArchitectureAmbientVisibility.Occluder(geometry.levels[2], spec.localOrigin, spec.scale);
                var bounds = new Bounds((geometry.levels[2].bounds.center - spec.localOrigin) * spec.scale, geometry.levels[2].bounds.size * spec.scale);
                Compare(tree, bounds, 512, (uint)(0x4f391du + style * 71));
                if (style == 0 || style == 7)
                {
                    AarisArchitectureAmbientVisibility.Bake(new[] { geometry.levels[1], geometry.levels[0], geometry.levels[2] }, spec.localOrigin, spec.scale);
                    AssertFingerprints(geometry.levels, alpha, true, "LOD visitation order changed alpha");
                }
            }
            finally { AarisBattleRoyaleHouseGeometry.Destroy(geometry); }
        }

        static void Ray(AarisArchitectureAmbientVisibility.Occluder tree, Vector3 origin, Vector3 direction, float distance, bool expected, string label)
        {
            report.analyticQueries++;
            Check(tree.Occluded(origin, direction, distance) == expected, "Analytic ray failed: " + label);
            Check(tree.BruteForce(origin, direction, distance) == expected, "Analytic brute-force ray failed: " + label);
        }
        static void Compare(AarisArchitectureAmbientVisibility.Occluder tree, Bounds bounds, int count, uint seed)
        {
            Vector3 size = bounds.size + Vector3.one * 4;
            for (int i = 0; i < count; i++)
            {
                Vector3 origin = bounds.center + Vector3.Scale(new Vector3(Unit(ref seed)-.5f, Unit(ref seed)-.5f, Unit(ref seed)-.5f), size);
                Vector3 direction = new Vector3(Unit(ref seed)-.5f, Unit(ref seed)-.5f, Unit(ref seed)-.5f);
                if (direction.sqrMagnitude < .0001f) direction = Vector3.up;
                direction.Normalize(); float distance = .05f + Unit(ref seed) * tree.MaximumDistance;
                bool accelerated = tree.Occluded(origin, direction, distance), brute = tree.BruteForce(origin, direction, distance);
                report.acceleratorComparisons++;
                Check(accelerated == brute, "BVH/brute-force disagreement at deterministic ray " + i);
            }
        }
        static float Unit(ref uint state)
        {
            unchecked { state ^= state << 13; state ^= state >> 17; state ^= state << 5; }
            return (state >> 8) * (1f / 16777216f);
        }
        static string[] Fingerprints(Mesh[] meshes, bool alpha)
        {
            var result = new string[meshes.Length];
            for (int i = 0; i < meshes.Length; i++) result[i] = AarisArchitectureAmbientVisibility.Fingerprint(meshes[i], alpha);
            return result;
        }
        static void AssertFingerprints(Mesh[] meshes, string[] values, bool alpha, string reason)
        {
            for (int i = 0; i < meshes.Length; i++) Check(AarisArchitectureAmbientVisibility.Fingerprint(meshes[i], alpha) == values[i], reason + " LOD" + i);
        }
        static Mesh[] Copies(Mesh original) => new[] { Object.Instantiate(original), Object.Instantiate(original), Object.Instantiate(original) };
        static void Destroy(Mesh[] meshes) { foreach (Mesh mesh in meshes) if (mesh != null) Object.DestroyImmediate(mesh); }

        sealed class Fixture
        {
            readonly List<Vector3> vertices = new List<Vector3>();
            readonly List<int> indices = new List<int>();
            internal void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
            {
                int first = vertices.Count; vertices.Add(a); vertices.Add(b); vertices.Add(c); vertices.Add(d);
                indices.AddRange(new[] { first,first+1,first+2,first,first+2,first+3 });
            }
            internal void Box(Vector3 center, Vector3 size)
            {
                Vector3 e = size * .5f;
                Vector3[] p = {
                    center+new Vector3(-e.x,-e.y,-e.z),center+new Vector3(e.x,-e.y,-e.z),center+new Vector3(e.x,e.y,-e.z),center+new Vector3(-e.x,e.y,-e.z),
                    center+new Vector3(-e.x,-e.y,e.z),center+new Vector3(e.x,-e.y,e.z),center+new Vector3(e.x,e.y,e.z),center+new Vector3(-e.x,e.y,e.z)
                };
                Quad(p[1],p[0],p[3],p[2]); Quad(p[4],p[5],p[6],p[7]); Quad(p[0],p[4],p[7],p[3]);
                Quad(p[5],p[1],p[2],p[6]); Quad(p[3],p[7],p[6],p[2]); Quad(p[0],p[1],p[5],p[4]);
            }
            internal Mesh Finish()
            {
                var mesh = new Mesh { name = "Temporary ambient visibility fixture" };
                mesh.SetVertices(vertices); mesh.SetTriangles(indices, 0);
                var uv = new List<Vector2>(); var colors = new List<Color>();
                for (int i = 0; i < vertices.Count; i++)
                { uv.Add(new Vector2(vertices[i].x, vertices[i].z)); colors.Add(new Color(.41f+(i%3)*.03f,.62f,.73f,1)); }
                mesh.SetUVs(0, uv); mesh.SetColors(colors); mesh.RecalculateNormals(); mesh.RecalculateTangents(); mesh.RecalculateBounds();
                return mesh;
            }
        }
    }
}
#endif
