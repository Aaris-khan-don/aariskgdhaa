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
        private static StringBuilder report;
        private static int failures;

        [MenuItem("Aaris/CI/Verify architectural movement and stair support")]
        public static void Run()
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
                for (int style = 0; style < AarisBattleRoyaleHouseGeometry.Styles.Length; style++)
                {
                    try { VerifyStyle(style); }
                    catch (Exception ex)
                    {
                        failures++;
                        report.AppendLine("FAIL style=" + style + " " + ex.GetBaseException().Message);
                    }
                }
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
                grid.RefreshNow();
                Check(collider.enabled, label + " player refresh preserves live rival floor pin");
                ((float[])Get(grid, "architecturalSupportUntil"))[0] = -1f;
                grid.RefreshNow();
                Check(!collider.enabled, label + " expired rival pin retires from active set");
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
