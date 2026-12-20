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
    /// Tests actual generated collider meshes with native capsule queries, then
    /// tests the streamed-out math mover on every complete authored route.
    /// An Editor query test does not certify Play Mode controller motion/FPS.
    /// </summary>
    public static class AarisArchitecturalMovementQA
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly Vector3 Origin = new Vector3(10000f, 10000f, 10000f);
        private delegate bool CapsuleQuery(Vector3 feet, float radius, float height);
        private delegate bool StepQuery(Vector3 from, Vector3 desired, float terrainHeight, out Vector3 result);
        private delegate bool BoundsQuery(Vector3 center, Vector3 half, Quaternion rotation, bool includeActive);
        private delegate void PinQuery(Vector3 feet, Vector3 travel);
        private delegate bool SupportQuery(Vector3 feet, float maximumRise, float maximumDrop, out float height);
        private delegate bool RoomQuery(out Vector3 center, out float width, out float depth, out float partition);
        private delegate float UpperQuery(out bool insideStairs);
        private static StringBuilder report;
        private static int failures;

        [MenuItem("Aaris/CI/Verify architectural movement and stair support")]
        public static void Run() => RunCases(false);

        public static void RunPierBatch() { RunCases(true); EditorApplication.Exit(failures == 0 ? 0 : 1); }

        private static void RunCases(bool pierOnly)
        {
            report = new StringBuilder("UNITY=" + Application.unityVersion + "\n");
            failures = 0;
            Scene original = SceneManager.GetActiveScene(), temporary = default(Scene);
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                    throw new InvalidOperationException("EDITOR_BUSY");
                if (!(Application.isBatchMode && string.IsNullOrEmpty(original.path) && original.rootCount == 0))
                {
                    temporary = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                    SceneManager.SetActiveScene(temporary);
                }
                if (!pierOnly) VerifyRoomFootprint();
                for (int style = 0; !pierOnly && style < AarisBattleRoyaleHouseGeometry.Styles.Length; style++)
                {
                    try { VerifyStyle(style); }
                    catch (Exception ex)
                    {
                        failures++;
                        report.AppendLine("FAIL style=" + style + " " + ex.GetBaseException().Message);
                    }
                }
                VerifyPierAdjacentArchitecture();
            }
            catch (Exception ex)
            {
                failures++;
                report.AppendLine("FAIL " + ex.GetBaseException().Message);
            }
            finally
            {
                if (original.IsValid() && original.isLoaded) SceneManager.SetActiveScene(original);
                if (temporary.IsValid() && temporary.isLoaded) EditorSceneManager.CloseScene(temporary, true);
            }
            report.AppendLine("RESULT=" + (failures == 0 ? "PASS" : "FAIL"));
            report.AppendLine("Scope: native capsule overlap and deterministic math movement in Edit Mode; not a device FPS or full Play Mode certificate.");
            string directory = Path.Combine(Path.GetTempPath(), "aaris-architectural-movement-qa");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "report.txt"), report.ToString());
            if (failures == 0) Debug.Log("ARCHITECTURAL_MOVEMENT_QA_PASS " + directory);
            else Debug.LogError("ARCHITECTURAL_MOVEMENT_QA_FAIL " + failures + " " + directory);
        }

        public static void RunBatch() { Run(); EditorApplication.Exit(failures == 0 ? 0 : 1); }

        private static void VerifyRoomFootprint()
        {
            var room = new GameObject("Temporary covered floor");
            try
            {
                var cover = room.AddComponent<AarisArchitecturalCover>();
                RoomQuery floor = Bind<RoomQuery>(cover, "TryGetRoomFloor");
                var slab = new AarisArchitecturalCover.BoxShape(Vector3.zero,
                    new Vector3(10f, .7f, 10f), Quaternion.identity);
                var divider = new AarisArchitecturalCover.BoxShape(new Vector3(0f, 1.8f, 1.2f),
                    new Vector3(6f, 3f, .2f), Quaternion.identity);
                var ceiling = new AarisArchitecturalCover.BoxShape(new Vector3(1f, 3.47f, 0f),
                    new Vector3(8f, .2f, 10f), Quaternion.identity);
                foreach (float x in new[] { 1f, -1f })
                foreach (bool dividerFirst in new[] { false, true })
                {
                    room.transform.localScale = new Vector3(x, 1f, 1f);
                    cover.SetShapes(dividerFirst ? new[] { slab, divider, ceiling, ceiling } :
                        new[] { slab, ceiling, ceiling, divider });
                    Check(floor(out Vector3 center, out float width, out float depth, out float partition) &&
                        (center - new Vector3(x, .35f, 0f)).sqrMagnitude < 1e-6f &&
                        width == 8f && depth == 10f && Mathf.Abs(partition - 1.2f) < .0001f,
                        "Room loot footprint follows the covered strip exactly once");
                }
                room.transform.localScale = Vector3.one * .1f;
                Check(!floor(out Vector3 unused, out float w, out float d, out float p) &&
                    unused == Vector3.zero && w == 0f && d == 0f && p == 0f,
                    "Invalid room leaked a partial footprint");
                room.transform.localScale = Vector3.one;
                var routes = room.AddComponent<AarisArchitecturalTraversal>();
                routes.SetRoutes(new[] {
                    new AarisArchitecturalTraversal.Route { kind = "front_entry", clearWidth = 1f,
                        points = new[] { Vector3.back, Vector3.zero, Vector3.forward } },
                    new AarisArchitecturalTraversal.Route { kind = "exterior_stairs", clearWidth = 1f,
                        points = new[] { Vector3.zero, Vector3.up * 6f } },
                    new AarisArchitecturalTraversal.Route { kind = "interior_L_stairs", clearWidth = 1f,
                        points = new[] { Vector3.up * 3f, Vector3.forward } }
                });
                var upper = Bind<UpperQuery>(routes, "UpperRoomRise");
                Check(upper(out bool interior) == 3f && interior,
                    "Later descending stairs still identify the reachable upper room");
            }
            finally { Object.DestroyImmediate(room); }
        }

        private static void VerifyPierAdjacentArchitecture()
        {
            GameObject root = null;
            Mesh pierMesh = null, rampMesh = null;
            try
            {
                root = new GameObject("Temporary pier architectural clearance");
                root.transform.position = Origin;
                var port = new GameObject("EasternPort");
                port.transform.SetParent(root.transform, false);
                var pierObject = new GameObject("Port_Sea_Pier");
                pierObject.transform.SetParent(port.transform, false);
                var vertices = new List<Vector3>();
                var triangles = new List<int>();
                AppendFixtureBox(vertices, triangles, new Vector3(0f, -2f, 0f), new Vector3(12f, .2f, 12f), Quaternion.identity);
                AppendFixtureBox(vertices, triangles, new Vector3(-5.8f, 1f, 0f), new Vector3(.2f, 2f, 12f), Quaternion.identity);
                AppendFixtureBox(vertices, triangles, new Vector3(5.8f, 1f, 0f), new Vector3(.2f, 2f, 12f), Quaternion.identity);
                AppendFixtureBox(vertices, triangles, new Vector3(2f, .9f, 0f), new Vector3(.2f, 1.8f, .2f), Quaternion.identity);
                AppendFixtureBox(vertices, triangles, new Vector3(0f, 1.6f, 3f), new Vector3(6f, .2f, .2f), Quaternion.identity);
                pierMesh = FixtureMesh("Pier deck rails post and low beam", vertices, triangles);
                var pier = pierObject.AddComponent<MeshCollider>();
                pier.sharedMesh = pierMesh;

                var rampObject = new GameObject("Authored ramp inside empty pier bounds");
                rampObject.transform.SetParent(root.transform, false);
                Vector3 rampCenter = new Vector3(0f, -.1f, 0f), rampSize = new Vector3(4f, .2f, 4f);
                Quaternion slope = Quaternion.Euler(-12f, 0f, 0f);
                vertices.Clear(); triangles.Clear();
                AppendFixtureBox(vertices, triangles, rampCenter, rampSize, slope);
                rampMesh = FixtureMesh("Exact authored slope", vertices, triangles);
                var ramp = rampObject.AddComponent<MeshCollider>();
                ramp.sharedMesh = rampMesh;
                var cover = rampObject.AddComponent<AarisArchitecturalCover>();
                cover.SetShapes(new[] { new AarisArchitecturalCover.BoxShape(rampCenter, rampSize, slope) });
                var wallObject = new GameObject("Unrelated generic thin wall");
                wallObject.transform.SetParent(root.transform, false);
                var wall = wallObject.AddComponent<BoxCollider>();
                wall.center = new Vector3(0f, 1f, 1f); wall.size = new Vector3(4f, 2f, .04f);
                var target = new GameObject("Distant fixture player");
                target.transform.SetParent(root.transform, false);
                target.transform.position = Origin + Vector3.right * 1000f;
                var gridObject = new GameObject("Temporary pier and house index");
                gridObject.transform.SetParent(root.transform, false);
                var grid = gridObject.AddComponent<AarisNearbyColliders>();
                Collider[] obstacles = { pier, ramp, wall };
                Set(grid, "target", target.transform); Set(grid, "obstacles", obstacles);
                Set(grid, "worldBounds", new Bounds[3]); Set(grid, "localBoxBounds", new Bounds[3]);
                Set(grid, "worldToBox", new Matrix4x4[3]); Set(grid, "architecturalCover", new AarisArchitecturalCover[3]);
                Set(grid, "streamed", new bool[3]); Set(grid, "disabledByStreaming", new bool[3]);
                Set(grid, "visited", new int[3]); Set(grid, "wanted", new int[3]); Set(grid, "probeVisited", new int[3]);
                Set(grid, "colliderReleaseQueued", new bool[3]); Set(grid, "active", new List<int>());
                Set(grid, "nextActive", new List<int>()); Set(grid, "query", 1);
                for (int i = 0; i < obstacles.Length; i++) Call(grid, "IndexCollider", i);
                Set(grid, "indexReady", true); grid.enabled = true;
                Physics.SyncTransforms();
                var step = Bind<StepQuery>(grid, "TryResolveArchitecturalStep");
                var support = Bind<SupportQuery>(cover, "TrySupportHeightPrepared");
                var pierStep = Bind<Func<int, Vector3, Vector3, bool>>(grid, "IsRivalPierArchitecturalStepClear");
                Check((int)Get(grid, "rivalPierIndex") == 0, "Only exact EasternPort/Port_Sea_Pier is selected");
                Vector3 from = Origin;
                Check(support(from, .20f, .50f, out float height), "Native fixture has authored ramp support");
                from.y = height + .08f;
                Vector3 desired = from + Vector3.forward * .20f;
                Check(support(desired, .20f, .50f, out float nextHeight), "Ramp destination retains real support");
                Vector3 expected = desired; expected.y = nextHeight + .08f;
                Check(!Physics.CheckCapsule(from + Vector3.up * .31f, from + Vector3.up * 1.49f,
                    .31f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                    !Physics.CheckCapsule(expected + Vector3.up * .31f, expected + Vector3.up * 1.49f,
                    .31f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore),
                    "Full native capsules clear the ramp inside the pier AABB");
                Check(!(bool)Call(grid, "IsRivalPierStepClear", from, expected),
                    "Fixture exposes the old pier sweep-AABB false rejection on an authored slope");

                var disabled = (bool[])Get(grid, "disabledByStreaming");
                for (int i = 0; i < obstacles.Length; i++) { obstacles[i].enabled = false; disabled[i] = true; }
                // No SyncTransforms after reactivation: the indexed static
                // pier must participate in the immediate production query.
                bool accepted = step(from, desired, Origin.y - 1f, out Vector3 next);
                Check(accepted && (next - expected).sqrMagnitude < .00001f,
                    "Architectural step crosses empty pier bounds without losing ramp height");
                Check(pier.enabled && !ramp.enabled && !wall.enabled,
                    "Refinement wakes only the known pier, preserving other streamed geometry");
                Check(((float[])Get(grid, "architecturalSupportUntil"))[0] > Time.unscaledTime &&
                    ((List<int>)Get(grid, "active")).Contains(0),
                    "Pier query retains the existing expiring support pin and active ownership");

                Check(!step(Origin + new Vector3(5.35f, .08f, -2f),
                    Origin + new Vector3(5.55f, .08f, -2f), Origin.y, out _),
                    "Exact pier railing blocks the full-width architectural capsule");
                Check(!step(from + Vector3.right * 1.5f, from + Vector3.right * 1.7f,
                    Origin.y - 1f, out _), "Exact pier post blocks an otherwise supported architectural step");
                Check(!step(Origin + new Vector3(0f, .08f, 2.5f),
                    Origin + new Vector3(0f, .08f, 2.7f), Origin.y, out _),
                    "Exact pier overhead beam retains full standing headroom");
                Check(!pierStep(0, from + Vector3.right * 2f, from + Vector3.right * 2.2f),
                    "Initial native pier overlap cannot escape a cast-only query");
                Vector3 wallFrom = from + Vector3.forward * .55f;
                Check(support(wallFrom, .20f, .50f, out float wallHeight), "Generic wall approach has ramp support");
                wallFrom.y = wallHeight + .08f;
                Check(!step(wallFrom, wallFrom + Vector3.forward * .20f, Origin.y - 1f, out _),
                    "Unrelated streamed generic wall retains its conservative continuous guard");
                Check(!pierStep(1, from, expected), "Another indexed collider cannot inherit the pier exception");

                var crowded = new GameObject("Native overlap saturation control");
                crowded.transform.SetParent(root.transform, false);
                for (int i = 0; i < 17; i++)
                {
                    var item = new GameObject("Overlap " + i);
                    item.transform.SetParent(crowded.transform, false);
                    item.transform.position = from + Vector3.up * .9f;
                    item.AddComponent<BoxCollider>().size = Vector3.one * .1f;
                }
                Physics.SyncTransforms();
                Check(!step(from, desired, Origin.y - 1f, out _),
                    "Saturated unordered native buffer fails closed even without a returned pier hit");
                for (int i = 0; i < crowded.transform.childCount; i++)
                    crowded.transform.GetChild(i).position = from + Vector3.up * .9f + Vector3.forward * .48f;
                Physics.SyncTransforms();
                Check(!step(from, desired, Origin.y - 1f, out _),
                    "Saturated native sweep also fails closed after a clear initial capsule");
                Object.DestroyImmediate(crowded);
                grid.RefreshNow();
                Check(pier.enabled, "Player refresh preserves a current pier support pin");
                ((float[])Get(grid, "architecturalSupportUntil"))[0] = Time.unscaledTime - 1f;
                grid.RefreshNow();
                Check(!pier.enabled && disabled[0], "Expired pier pin releases native residency");
                disabled[0] = false;
                Check(!pierStep(0, from, expected) && !pier.enabled,
                    "Precise query never reactivates an authored-off pier");
            }
            finally
            {
                if (root != null) Object.DestroyImmediate(root);
                if (pierMesh != null) Object.DestroyImmediate(pierMesh);
                if (rampMesh != null) Object.DestroyImmediate(rampMesh);
            }
        }

        private static Mesh FixtureMesh(string name, List<Vector3> vertices, List<int> triangles)
        {
            var mesh = new Mesh { name = name };
            mesh.SetVertices(vertices); mesh.SetTriangles(triangles, 0); mesh.RecalculateBounds();
            return mesh;
        }

        private static void AppendFixtureBox(List<Vector3> vertices, List<int> triangles,
            Vector3 center, Vector3 size, Quaternion rotation)
        {
            int start = vertices.Count;
            Vector3 e = size * .5f;
            Vector3[] corners = { new Vector3(-e.x, -e.y, -e.z), new Vector3(e.x, -e.y, -e.z),
                new Vector3(e.x, e.y, -e.z), new Vector3(-e.x, e.y, -e.z),
                new Vector3(-e.x, -e.y, e.z), new Vector3(e.x, -e.y, e.z),
                new Vector3(e.x, e.y, e.z), new Vector3(-e.x, e.y, e.z) };
            for (int i = 0; i < corners.Length; i++) vertices.Add(center + rotation * corners[i]);
            int[] faces = { 0,2,1, 0,3,2, 4,5,6, 4,6,7, 0,1,5, 0,5,4,
                3,7,6, 3,6,2, 1,2,6, 1,6,5, 0,4,7, 0,7,3 };
            for (int i = 0; i < faces.Length; i++) triangles.Add(start + faces[i]);
        }

        // Compare identical probes on the same baked geometry with and without
        // the optional candidate index. Timings are diagnostic, never a CI gate.
        private static void VerifyFootprints(AarisArchitecturalCover cover, CapsuleQuery capsule,
            SupportQuery support, string label)
        {
            var overlaps = Bind<Func<Bounds, bool>>(cover, "OverlapsBoundsPrepared");
            Vector3 outside = cover.transform.position + Vector3.right * 50f;
            Check(capsule(outside, float.NaN, 1.8f) && capsule(outside, .31f, float.PositiveInfinity) &&
                capsule(outside, .31f, .4f) && capsule(outside, -.1f, 1.8f),
                label + " invalid capsule cannot admit movement");
            Check(!support(outside, float.NaN, .4f, out _) && !support(outside, .2f, -1f, out _) &&
                !support(outside, .2f, float.PositiveInfinity, out _),
                label + " invalid support limits rejected");
            object index = Get(cover, "footprints");
            Check(index != null, label + " built the movement index for " + cover.ShapeCount + " solids");
            const int count = 4096;
            var feet = new Vector3[count];
            var probes = new Bounds[count];
            var expected = new int[count];
            var heights = new float[count];
            var random = new System.Random(3701);
            for (int i = 0; i < count; i++)
            {
                float x = (float)random.NextDouble() * 14f - 7f;
                float z = (float)random.NextDouble() * 14f - 7f;
                float y = i % 3 == 0 ? .08f : (float)random.NextDouble() * 8f - 1f;
                feet[i] = cover.transform.TransformPoint(new Vector3(x, y, z));
                // Include point, normal capsule, exact cell padding, and
                // oversized sweep footprints that require the linear path.
                float width = i % 8 == 0 ? 0f : i % 8 == 1 ? .75f : i % 8 == 2 ? 2.2f : .62f;
                probes[i] = new Bounds(feet[i] + Vector3.up * .90f, new Vector3(width, 1.8f, width));
            }

            long Sample(bool reference)
            {
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                for (int i = 0; i < count; i++)
                {
                    int flags = (capsule(feet[i], .31f, 1.8f) ? 1 : 0) |
                        (overlaps(probes[i]) ? 2 : 0) |
                        (support(feet[i], .20f, .50f, out float height) ? 4 : 0);
                    if (reference) { expected[i] = flags; heights[i] = height; }
                    else if (expected[i] != flags || heights[i] != height)
                        throw new InvalidOperationException(label + " changed overlap or height at probe " + i);
                }
                return System.Diagnostics.Stopwatch.GetTimestamp() - start;
            }

            long full = 0, indexed = 0;
            try
            {
                Set(cover, "footprints", null);
                Sample(true);
                Set(cover, "footprints", index);
                Sample(false);
                for (int pass = 0; pass < 4; pass++)
                {
                    bool linear = pass == 0 || pass == 3;
                    Set(cover, "footprints", linear ? null : index);
                    long ticks = Sample(false);
                    if (linear) full += ticks;
                    else indexed += ticks;
                }
            }
            finally { Set(cover, "footprints", index); }
            int hits = 0, misses = 0;
            foreach (int flags in expected) { hits |= flags; misses |= ~flags; }
            Check((hits & misses & 7) == 7, label + " has hits and misses for all three probe types");
            report.AppendLine($"FOOTPRINT {label} probes={count * 3} fullTicks={full} indexedTicks={indexed}");
        }

        private static void VerifyStyle(int style)
        {
            string label = AarisBattleRoyaleHouseGeometry.Styles[style];
            var spec = new AarisBattleRoyaleHouseGeometry.Specification {
                style = style, width = 8.6f, depth = 8.6f, scale = 1.25f,
                frontGround = -.18f, backGround = -.12f, stairGround = -.1f };
            AarisBattleRoyaleHouseGeometry.Result geometry = null;
            GameObject root = null;
            try
            {
                geometry = AarisBattleRoyaleHouseGeometry.Build(spec);
                root = new GameObject("Temporary architectural movement " + label);
                root.transform.SetPositionAndRotation(Origin, Quaternion.Euler(0f, 37f, 0f));
                root.transform.localScale = Vector3.one * spec.scale;
                var collider = root.AddComponent<MeshCollider>();
                collider.sharedMesh = geometry.collision;
                var cover = root.AddComponent<AarisArchitecturalCover>();
                var shapes = new AarisArchitecturalCover.BoxShape[geometry.solids.Length];
                for (int i = 0; i < shapes.Length; i++)
                    shapes[i] = new AarisArchitecturalCover.BoxShape(geometry.solids[i].center,
                        geometry.solids[i].size, geometry.solids[i].rotation);
                cover.SetShapes(shapes);
                var traversal = root.AddComponent<AarisArchitecturalTraversal>();
                var routes = new AarisArchitecturalTraversal.Route[geometry.traversalRoutes.Length];
                for (int i = 0; i < routes.Length; i++)
                    routes[i] = new AarisArchitecturalTraversal.Route { kind = geometry.traversalRoutes[i].kind,
                        clearWidth = geometry.traversalRoutes[i].clearWidth, points = geometry.traversalRoutes[i].points };
                traversal.SetRoutes(routes);
                var gridObject = new GameObject("Temporary movement index");
                gridObject.transform.SetParent(root.transform, false);
                var target = new GameObject("Distant player");
                target.transform.SetParent(root.transform, false);
                target.transform.position = Origin + Vector3.right * 1000f;
                var grid = gridObject.AddComponent<AarisNearbyColliders>();
                Set(grid, "target", target.transform);
                Set(grid, "obstacles", new Collider[] { collider });
                Set(grid, "worldBounds", new Bounds[1]);
                Set(grid, "localBoxBounds", new Bounds[1]);
                Set(grid, "worldToBox", new Matrix4x4[1]);
                Set(grid, "streamed", new bool[1]);
                Set(grid, "disabledByStreaming", new bool[1]);
                Set(grid, "visited", new int[1]);
                Set(grid, "wanted", new int[1]);
                Set(grid, "probeVisited", new int[1]);
                Set(grid, "colliderReleaseQueued", new bool[1]);
                Set(grid, "active", new List<int>());
                Set(grid, "nextActive", new List<int>());
                Call(grid, "IndexCollider", 0);
                Set(grid, "indexReady", true);
                Physics.SyncTransforms();
                CapsuleQuery capsule = Bind<CapsuleQuery>(cover, "OverlapsCapsulePrepared");
                StepQuery step = Bind<StepQuery>(grid, "TryResolveArchitecturalStep");
                BoundsQuery bounds = Bind<BoundsQuery>(grid, "HasPotentialInactiveObstacle");
                PinQuery pin = Bind<PinQuery>(grid, "EnsureArchitecturalSupport");
                SupportQuery support = Bind<SupportQuery>(cover, "TrySupportHeightPrepared");
                VerifyFootprints(cover, capsule, support, label);

                int nativeSamples = 0, nativeBlocked = 0, mathBlocked = 0;
                string firstFailure = string.Empty;
                foreach (AarisArchitecturalTraversal.Route route in routes)
                {
                    for (int segment = 1; segment < route.points.Length; segment++)
                    {
                        Vector3 a = root.transform.TransformPoint(route.points[segment - 1]);
                        Vector3 b = root.transform.TransformPoint(route.points[segment]);
                        int divisions = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(a, b) / .12f));
                        for (int point = 0; point <= divisions; point++)
                        {
                            Vector3 feet = Vector3.Lerp(a, b, (float)point / divisions) + Vector3.up * .08f;
                            bool native = Physics.CheckCapsule(feet + Vector3.up * .31f,
                                feet + Vector3.up * 1.49f, .31f, ~0, QueryTriggerInteraction.Ignore);
                            bool cached = capsule(feet, .31f, 1.8f);
                            nativeSamples++;
                            if (native) nativeBlocked++;
                            if (cached) mathBlocked++;
                            if ((native || cached) && string.IsNullOrEmpty(firstFailure))
                                firstFailure = route.kind + " segment=" + segment + " point=" + point +
                                    " local=" + root.transform.InverseTransformPoint(feet).ToString("F3");
                        }
                    }
                }
                Check(nativeBlocked == 0, label + " actual MeshCollider capsule clearance " +
                    nativeSamples + " samples; blocked=" + nativeBlocked + " " + firstFailure);
                Check(mathBlocked == 0, label + " cached capsule clearance; blocked=" + mathBlocked);
                Vector3 entry = root.transform.TransformPoint(routes[0].points[1]) + Vector3.up * .08f;
                Check(!bounds(entry + Vector3.up * .9f, new Vector3(.31f, .9f, .31f),
                    Quaternion.identity, true), label + " open doorway is not whole-house AABB cover");

                collider.enabled = false;
                ((bool[])Get(grid, "disabledByStreaming"))[0] = true;
                foreach (AarisArchitecturalTraversal.Route route in routes)
                {
                    VerifyMathRoute(label, route, root.transform, step, support, capsule, false);
                    VerifyMathRoute(label, route, root.transform, step, support, capsule, true);
                }
                Check(!collider.enabled, label + " virtual stair/entry traversal never wakes PhysX");
                Vector3 supportPoint = root.transform.TransformPoint(routes[0].points[2]) + Vector3.up * .08f;
                pin(supportPoint, Vector3.zero);
                Check(collider.enabled, label + " physical rival pins its house beyond 55m");
                pin(supportPoint, Vector3.zero);
                var retained = (List<int>)Get(grid, "active");
                Check(retained.Count == 1 && retained[0] == 0, label + " repeated pins before first refresh retain one entry");
                grid.RefreshNow();
                Check(collider.enabled, label + " player refresh preserves live rival floor pin");
                pin(supportPoint, Vector3.zero);
                Check(((List<int>)Get(grid, "active")).Count == 1, label + " later pins keep one active entry");
                ((float[])Get(grid, "architecturalSupportUntil"))[0] = -1f;
                grid.RefreshNow();
                Check(!collider.enabled, label + " expired rival pin retires from active set");
                Check(((List<int>)Get(grid, "active")).Count == 0, label + " expired pin leaves no stale active entry");
                ((bool[])Get(grid, "disabledByStreaming"))[0] = false;
                pin(supportPoint, Vector3.zero);
                Check(!collider.enabled, label + " authored-off colliders are never revived");
                if (style == 0) VerifyExpansionRegistration(root, collider, shapes, routes, grid);
            }
            finally
            {
                if (root != null) Object.DestroyImmediate(root);
                if (geometry != null) AarisBattleRoyaleHouseGeometry.Destroy(geometry);
            }
        }

        private static void VerifyMathRoute(string label, AarisArchitecturalTraversal.Route route,
            Transform root, StepQuery step, SupportQuery support, CapsuleQuery capsule, bool reverse)
        {
            int index = reverse ? route.points.Length - 1 : 0, direction = reverse ? -1 : 1;
            Vector3 current = root.TransformPoint(route.points[index]) + Vector3.up * .08f;
            while (index + direction >= 0 && index + direction < route.points.Length)
            {
                index += direction;
                Vector3 end = root.TransformPoint(route.points[index]) + Vector3.up * .08f;
                Vector3 travel = end - current;
                travel.y = 0f;
                int divisions = Mathf.Max(1, Mathf.CeilToInt(travel.magnitude / .20f));
                Vector3 increment = travel / divisions;
                for (int p = 0; p < divisions; p++)
                {
                    if (!step(current, current + increment, Origin.y - .20f, out Vector3 next))
                    {
                        Vector3 desired = current + increment;
                        bool found = support(desired, .20f, .50f, out float supportHeight);
                        Vector3 resolved = desired;
                        if (found) resolved.y = supportHeight + .08f;
                        bool midBlocked = found && capsule((current + resolved) * .5f, .31f, 1.8f);
                        bool endBlocked = found && capsule(resolved, .31f, 1.8f);
                        report.AppendLine("STEP_DIAGNOSTIC style=" + label + " route=" + route.kind +
                            " fromLocal=" + root.InverseTransformPoint(current).ToString("F6") +
                            " desiredLocal=" + root.InverseTransformPoint(desired).ToString("F6") +
                            " supportFound=" + found + " supportWorld=" + supportHeight.ToString("F6") +
                            " resolvedLocal=" + root.InverseTransformPoint(resolved).ToString("F6") +
                            " midpointBlocked=" + midBlocked + " endpointBlocked=" + endBlocked +
                            " horizontalStep=" + increment.magnitude.ToString("F6"));
                        Check(false, label + " " + route.kind + (reverse ? " down/out" : " up/in") +
                            " virtual step blocked at " + root.InverseTransformPoint(current).ToString("F3"));
                        return;
                    }
                    current = next;
                }
                if (Mathf.Abs(current.y - end.y) > .16f)
                {
                    Check(false, label + " " + route.kind + " wrong floor at " + index +
                        " actual=" + current.y.ToString("F3") + " expected=" + end.y.ToString("F3"));
                    return;
                }
            }
            Check(true, label + " " + route.kind + (reverse ? " down/out" : " up/in") +
                " keeps actual floor/ramp height");
        }

        private static void VerifyExpansionRegistration(GameObject root, MeshCollider original,
            AarisArchitecturalCover.BoxShape[] shapes, AarisArchitecturalTraversal.Route[] routes,
            AarisNearbyColliders grid)
        {
            var expansion = new GameObject("Paced expansion registration fixture");
            expansion.transform.SetParent(root.transform, false);
            expansion.transform.localPosition = Vector3.right * 30f;
            var collider = expansion.AddComponent<MeshCollider>();
            collider.sharedMesh = original.sharedMesh;
            expansion.AddComponent<AarisArchitecturalCover>().SetShapes(shapes);
            expansion.AddComponent<AarisArchitecturalTraversal>().SetRoutes(routes);
            bool registered = grid.RegisterRuntimeArchitecture(collider);
            Collider[] entries = (Collider[])Get(grid, "obstacles");
            Check(registered && entries[0] == original && entries.Length == 33,
                "Runtime expansion joins existing grid without replacing original collider indices");
            Check(grid.RegisterRuntimeArchitecture(collider) &&
                ((int)Get(grid, "runtimeArchitectureCursor")) == 2,
                "Repeated runtime expansion registration is idempotent");
        }

        private static T Bind<T>(object target, string name) where T : Delegate =>
            (T)Delegate.CreateDelegate(typeof(T), target, target.GetType().GetMethod(name, Private));
        private static object Get(object target, string name) => target.GetType().GetField(name, Private).GetValue(target);
        private static void Set(object target, string name, object value) => target.GetType().GetField(name, Private).SetValue(target, value);
        private static object Call(object target, string name, params object[] args) =>
            target.GetType().GetMethod(name, Private).Invoke(target, args);
        private static void Check(bool value, string label)
        {
            report.AppendLine((value ? "PASS " : "FAIL ") + label);
            if (!value) failures++;
        }
    }
}
#endif
