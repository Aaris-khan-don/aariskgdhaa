#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Native MeshCollider oracle plus streamed-query integration in a disposable
    /// scene. Does not save scenes, change authored geometry or enter Play Mode.
    /// </summary>
    public static class AarisArchitecturalCoverQA
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private delegate bool Cast(Ray ray, float maximum, out float distance);
        private static readonly Vector3 Origin = new Vector3(10000f, 10000f, 10000f);
        private static StringBuilder report;
        private static int failures;

        [MenuItem("Aaris/CI/Verify architectural apertures and distant cover")]
        public static void Run()
        {
            report = new StringBuilder("UNITY=" + Application.unityVersion + "\n");
            failures = 0;
            Scene original = SceneManager.GetActiveScene(), temporary = default(Scene);
            bool originalBackfaces = Physics.queriesHitBackfaces;
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                    throw new InvalidOperationException("EDITOR_BUSY");
                bool emptyBatch = Application.isBatchMode && string.IsNullOrEmpty(original.path) &&
                    original.rootCount == 0;
                if (!emptyBatch)
                {
                    temporary = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                    SceneManager.SetActiveScene(temporary);
                }
                Physics.queriesHitBackfaces = true;
                AarisArchitecturalCover.BoxShape[] house = House();
                CheckFixture("identity", house, Quaternion.identity, Vector3.one);
                CheckFixture("yaw", house, Quaternion.Euler(0f, 37f, 0f), Vector3.one);
                CheckFixture("nonuniform", house, Quaternion.Euler(0f, 127f, 0f),
                    new Vector3(1.7f, .8f, .6f));
                CheckFixture("mirrored", house, Quaternion.Euler(0f, 63f, 0f),
                    new Vector3(-1.4f, 1.1f, .7f));
                CheckRamp();
                CheckFallbacks();
            }
            catch (Exception ex)
            {
                failures++;
                report.AppendLine("FAIL exception " + ex.GetType().Name + " " + ex.Message);
            }
            finally
            {
                Physics.queriesHitBackfaces = originalBackfaces;
                if (original.IsValid() && original.isLoaded) SceneManager.SetActiveScene(original);
                if (temporary.IsValid() && temporary.isLoaded)
                    EditorSceneManager.CloseScene(temporary, true);
            }
            report.AppendLine("RESULT=" + (failures == 0 ? "PASS" : "FAIL"));
            string folder = Path.Combine(Path.GetTempPath(), "aaris-architectural-cover-qa");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "report.txt"), report.ToString());
            Debug.Log(report.ToString());
        }

        // Explicit CLI entry point; Run remains safe in a persistent Editor.
        public static void RunBatch() { Run(); EditorApplication.Exit(failures == 0 ? 0 : 1); }

        private static AarisArchitecturalCover.BoxShape B(Vector3 center, Vector3 size) =>
            new AarisArchitecturalCover.BoxShape(center, size, Quaternion.identity);

        private static AarisArchitecturalCover.BoxShape[] House() => new[]
        {
            B(new Vector3(-1.5f, 1.5f, 0f), new Vector3(1f, 3f, .3f)),
            B(new Vector3(1.5f, 1.5f, 0f), new Vector3(1f, 3f, .3f)),
            B(new Vector3(0f, 2.65f, 0f), new Vector3(2f, .7f, .3f)),
            B(new Vector3(-1.5f, 1.5f, 6f), new Vector3(1f, 3f, .3f)),
            B(new Vector3(1.5f, 1.5f, 6f), new Vector3(1f, 3f, .3f)),
            B(new Vector3(0f, 2.65f, 6f), new Vector3(2f, .7f, .3f)),
            B(new Vector3(-2.05f, 1.5f, 3f), new Vector3(.3f, 3f, 6f)),
            B(new Vector3(2.05f, 1.5f, 3f), new Vector3(.3f, 3f, 6f)),
            B(new Vector3(0f, -.1f, 3f), new Vector3(4.4f, .2f, 6.3f)),
            B(new Vector3(0f, 3.1f, 3f), new Vector3(4.4f, .2f, 6.3f))
        };

        private static GameObject Fixture(AarisArchitecturalCover.BoxShape[] shapes,
            Quaternion rotation, Vector3 scale, out MeshCollider native,
            out AarisArchitecturalCover cover, out Mesh mesh)
        {
            var go = new GameObject("Temporary architectural cover QA");
            go.transform.SetPositionAndRotation(Origin, rotation);
            go.transform.localScale = scale;
            mesh = SolidMesh(shapes);
            native = go.AddComponent<MeshCollider>();
            native.sharedMesh = mesh;
            native.convex = false;
            cover = go.AddComponent<AarisArchitecturalCover>();
            cover.SetShapes(shapes);
            Physics.SyncTransforms();
            return go;
        }

        private static Cast Prepare(AarisArchitecturalCover cover, MeshCollider native)
        {
            bool valid = (bool)typeof(AarisArchitecturalCover).GetMethod("PrepareCachedGeometry", Private)
                .Invoke(cover, new object[] { native.transform.worldToLocalMatrix, native.sharedMesh.bounds });
            if (!valid) throw new InvalidOperationException("VALID_FIXTURE_REJECTED");
            return (Cast)Delegate.CreateDelegate(typeof(Cast), cover,
                typeof(AarisArchitecturalCover).GetMethod("RaycastPrepared", Private));
        }

        private static Ray WorldRay(Transform root, Vector3 start, Vector3 direction) =>
            new Ray(root.TransformPoint(start), root.TransformVector(direction));

        private static void CheckFixture(string label, AarisArchitecturalCover.BoxShape[] shapes,
            Quaternion rotation, Vector3 scale)
        {
            GameObject root = Fixture(shapes, rotation, scale, out MeshCollider native,
                out AarisArchitecturalCover cover, out Mesh mesh);
            try
            {
                Cast cast = Prepare(cover, native);
                Ray open = WorldRay(root.transform, new Vector3(0f, 1f, -4f), Vector3.forward);
                Ray jamb = WorldRay(root.transform, new Vector3(1.5f, 1f, -4f), Vector3.forward);
                Ray lintel = WorldRay(root.transform, new Vector3(0f, 2.65f, -4f), Vector3.forward);
                Ray emptyRoom = WorldRay(root.transform, new Vector3(0f, 1f, 3f), Vector3.forward);
                Ray sideWall = WorldRay(root.transform, new Vector3(0f, 1f, 3f), Vector3.right);
                Ray insideSolid = WorldRay(root.transform, new Vector3(-1.5f, 1f, 0f), Vector3.forward);
                Check(!cast(open, 50f, out _), label + " open doorway and opposite exit");
                Check(!cast(emptyRoom, 50f, out _), label + " room origin is not solid");
                CompareNative(label + " jamb", native, cast, jamb);
                CompareNative(label + " lintel", native, cast, lintel);
                CompareNative(label + " side wall", native, cast, sideWall);
                Check(cast(insideSolid, 50f, out float inside) && inside == 0f,
                    label + " solid origin blocks at zero");
                float jambDistance = Vector3.Distance(jamb.origin,
                    root.transform.TransformPoint(new Vector3(1.5f, 1f, -.15f)));
                Check(cast(jamb, 50f, out float exact) && Mathf.Abs(exact - jambDistance) < .01f,
                    label + " transformed world distance");
                Check(!cast(jamb, jambDistance * .5f, out _), label + " finite ray limit");
                AarisNearbyColliders grid = IndexFixture(root, native);
                native.enabled = false;
                Set(grid, "disabledByStreaming", new[] { true });
                Check(!Probe(grid, open, 50f, out _), label + " streamed opening");
                Check(Probe(grid, jamb, 50f, out float streamedHit) &&
                    Mathf.Abs(streamedHit - jambDistance) < .01f && !native.enabled,
                    label + " streamed solid without waking PhysX");
                if (label == "identity")
                {
                    for (int i = 0; i < 100; i++) cast(open, 50f, out _);
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    for (int i = 0; i < 5000; i++) cast(open, 50f, out _);
                    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                    Check(allocated == 0, "5000 warmed cover queries allocate " + allocated + " bytes");
                }
            }
            finally { Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); }
        }

        private static void CheckRamp()
        {
            var shapes = new[] { new AarisArchitecturalCover.BoxShape(new Vector3(0f, 1.5f, 0f),
                new Vector3(1.8f, .18f, 6f), Quaternion.Euler(-30f, 18f, 0f)) };
            GameObject root = Fixture(shapes, Quaternion.Euler(0f, 61f, 0f),
                new Vector3(-1.2f, .8f, 1.6f), out MeshCollider native,
                out AarisArchitecturalCover cover, out Mesh mesh);
            try
            {
                Cast cast = Prepare(cover, native);
                CompareNative("rotated ramp under mirrored nonuniform scale", native, cast,
                    WorldRay(root.transform, new Vector3(0f, 8f, 0f), Vector3.down));
            }
            finally { Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); }
        }

        private static void CheckFallbacks()
        {
            AarisArchitecturalCover.BoxShape[] shapes = House();
            GameObject root = Fixture(shapes, Quaternion.identity, Vector3.one,
                out MeshCollider native, out AarisArchitecturalCover cover, out Mesh mesh);
            try
            {
                Ray aperture = WorldRay(root.transform, new Vector3(0f, 1f, -4f), Vector3.forward);
                // Serialized corruption bypasses the validating public baker API.
                var bad = new[] { B(new Vector3(float.NaN, 0f, 0f), Vector3.one) };
                typeof(AarisArchitecturalCover).GetField("shapes", Private).SetValue(cover, bad);
                AarisNearbyColliders grid = IndexFixture(root, native);
                native.enabled = false;
                Set(grid, "disabledByStreaming", new[] { true });
                Check(Probe(grid, aperture, 50f, out _), "invalid metadata retains conservative cover");
                Object.DestroyImmediate(cover);
                Check(Probe(grid, aperture, 50f, out _), "absent metadata retains conservative cover");
                cover = root.AddComponent<AarisArchitecturalCover>();
                bool rejected = false;
                try { cover.SetShapes(new AarisArchitecturalCover.BoxShape[193]); }
                catch (ArgumentException) { rejected = true; }
                Check(rejected, "unbounded shape count rejected");
                rejected = false;
                try { cover.SetShapes(new[] { B(Vector3.zero, Vector3.zero) }); }
                catch (ArgumentException) { rejected = true; }
                Check(rejected, "nonpositive box size rejected");
                rejected = false;
                try { cover.SetShapes(new[] { new AarisArchitecturalCover.BoxShape(
                    Vector3.zero, Vector3.one, new Quaternion(0f, 0f, 0f, 0f)) }); }
                catch (ArgumentException) { rejected = true; }
                Check(rejected, "degenerate rotation rejected");
                cover.SetShapes(new[] { B(new Vector3(100f, 0f, 0f), Vector3.one) });
                bool prepared = (bool)typeof(AarisArchitecturalCover).GetMethod("PrepareCachedGeometry", Private)
                    .Invoke(cover, new object[] { root.transform.worldToLocalMatrix, mesh.bounds });
                Check(!prepared, "metadata outside collider bounds rejected");
            }
            finally { Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); }
        }

        private static AarisNearbyColliders IndexFixture(GameObject root, MeshCollider native)
        {
            var grid = root.AddComponent<AarisNearbyColliders>();
            Set(grid, "obstacles", new Collider[] { native });
            Set(grid, "worldBounds", new Bounds[1]);
            Set(grid, "localBoxBounds", new Bounds[1]);
            Set(grid, "worldToBox", new Matrix4x4[1]);
            Set(grid, "architecturalCover", new AarisArchitecturalCover[1]);
            Set(grid, "streamed", new bool[1]);
            Set(grid, "disabledByStreaming", new bool[1]);
            typeof(AarisNearbyColliders).GetMethod("IndexCollider", Private).Invoke(grid, new object[] { 0 });
            return grid;
        }

        private static void Set(object owner, string field, object value) =>
            owner.GetType().GetField(field, Private).SetValue(owner, value);

        private static bool Probe(AarisNearbyColliders grid, Ray ray, float range, out float hit)
        {
            object[] args = { 0, ray, false, range };
            typeof(AarisNearbyColliders).GetMethod("ProbeStreamedCover", Private).Invoke(grid, args);
            hit = (float)args[3];
            return hit < range;
        }

        private static void CompareNative(string label, MeshCollider collider, Cast cast, Ray ray)
        {
            bool actual = cast(ray, 50f, out float distance);
            bool expected = collider.Raycast(ray, out RaycastHit native, 50f);
            Check(expected && actual && Mathf.Abs(distance - native.distance) < .015f,
                label + " native=" + expected + " cached=" + actual +
                " error=" + Mathf.Abs(distance - native.distance).ToString("F5"));
        }

        private static void Check(bool pass, string label)
        {
            report.AppendLine((pass ? "PASS " : "FAIL ") + label);
            if (!pass) failures++;
        }

        private static Mesh SolidMesh(AarisArchitecturalCover.BoxShape[] shapes)
        {
            var vertices = new List<Vector3>(shapes.Length * 8);
            var triangles = new List<int>(shapes.Length * 36);
            int[] faces = { 0,2,1, 0,3,2, 4,5,6, 4,6,7, 0,4,7, 0,7,3,
                1,2,6, 1,6,5, 0,1,5, 0,5,4, 3,7,6, 3,6,2 };
            foreach (var shape in shapes)
            {
                Vector3 e = shape.size * .5f;
                var corners = new[] { new Vector3(-e.x,-e.y,-e.z), new Vector3(e.x,-e.y,-e.z),
                    new Vector3(e.x,e.y,-e.z), new Vector3(-e.x,e.y,-e.z),
                    new Vector3(-e.x,-e.y,e.z), new Vector3(e.x,-e.y,e.z),
                    new Vector3(e.x,e.y,e.z), new Vector3(-e.x,e.y,e.z) };
                int first = vertices.Count;
                foreach (Vector3 corner in corners) vertices.Add(shape.center + shape.rotation * corner);
                foreach (int index in faces) triangles.Add(first + index);
            }
            var mesh = new Mesh { name = "Temporary independent solid mesh oracle" };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
#endif
