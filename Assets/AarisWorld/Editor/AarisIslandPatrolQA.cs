#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Reproducible source QA on the saved island, with no generated replacement
    /// terrain/buildings. Run only in a disposable, hydrated batch project. The
    /// synchronous Edit Mode driver measures logic and native geometry queries;
    /// it does not measure Android frames, animation or the live scheduler.
    /// </summary>
    public static class AarisIslandPatrolQA
    {
        private const string ScenePath = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const int Slot = 99, MaximumTurns = 180;
        private const float Clearance = .08f, PatrolSpeed = 4.2f, ArrivalRadius = 3.05f;
        private static readonly Type BotType = typeof(AarisOfflineBRDirector).Assembly.GetType("Aaris.MapReview.AarisOfflineRival", true);
        private static readonly string[] ProfileNames = { "steady_350ms", "variable_250_to_440ms", "hitches_700_to_1200ms" };
        private static readonly float[][] Intervals = {
            new[] { .35f }, new[] { .25f, .4f, .31f, .44f, .35f, .29f },
            new[] { .35f, .35f, 1.2f, .35f, .7f, .35f, .35f, .35f }
        };

        private delegate void ProbeCover(int index, Ray ray, bool includeActive, ref float closest);
        private delegate bool BoxQuery(Ray ray, float distance, bool filter, out float hit);
        private delegate bool CornerQuery(Vector3 feet, Vector3 goal, float hand,
            out Vector3 first, out Vector3 last);
        private delegate bool CornerSelection(Vector3 feet, Vector3 goal, float hand,
            Vector3 min, Vector3 max, out Vector3 first, out Vector3 last);
        private delegate bool CastCover(Ray ray, float range, bool includeActive, out float closest, bool pending);
        private delegate bool GroundQuery(float x, float z, out float height);
        private delegate bool MoveQuery(Vector3 from, Vector3 displacement, out Vector3 result);
        private delegate bool PathQuery(Vector3 from, Vector3 displacement, Vector3[] points, out int pointCount, out Vector3 result);
        private delegate float DeltaQuery(float now, float previous, float frameDelta, bool abstractBody);
        private delegate bool SupportQuery(Vector3 feet, float maximumRise, float maximumDrop, out float height);
        private delegate bool CapsuleQuery(Vector3 feet, float radius, float height);

        [Serializable]
        private sealed class NativePoseDiagnostic
        {
            public Vector3 feet, supportPoint, supportNormal;
            public bool supportFound;
            public string supportCollider;
            public int supportTriangle;
            public List<string> fullRadiusContacts, oracleRadiusContacts;
        }

        [Serializable]
        private sealed class CandidateDiagnostic
        {
            public string collider;
            public int index;
            public Vector3 boundsMin, boundsMax;
            public bool hasCover, preparedCover, supportFound, middleBlocked, endpointBlocked, genericBoundsBlocked;
            public float supportHeight;
        }

        [Serializable]
        private sealed class SupportFailureDiagnostic
        {
            public string scope = "Failure-only evidence after restoring saved colliders; it never changes movement acceptance or route outcome.";
            public Vector3 from, requestedNext, resolvedNext, middle, replayResult;
            public bool terrainFound, cachedSupportFound, replayAccepted, architecturePath, pierPath;
            public float terrainHeight, cachedSupportHeight;
            public int candidateCount;
            public string reconstructedRejectionStage, firstRejectingCollider;
            public int firstRejectingIndex = -1;
            public NativePoseDiagnostic startNative, requestedNative, middleNative, endpointNative;
            public List<CandidateDiagnostic> candidates = new List<CandidateDiagnostic>();
        }

        [Serializable]
        private sealed class Result
        {
            public string kind, building, route, residency, profile, outcome, firstCollision;
            public Vector3 start, goal, finish;
            public bool arrived;
            public int turns, blockedTurns, vaultTurns, collisionSamples, speedViolations;
            public int endpointCollisionSamples, interpolatedCollisionSamples, initialCollisionSamples;
            public int rawChordCollisionSamples, replayedPathCollisionSamples, architecturalReplayIntervals, replayMismatches;
            public string firstRawChordCollision, firstReplayMismatch;
            public float maximumReplayEndpointError;
            public bool supportRejected;
            public Vector3 rejectedFrom, rejectedDisplacement;
            public SupportFailureDiagnostic supportDiagnostic;
            public float simulatedSeconds, remainingMetres, travelledMetres, maximumMetresPerSecond;
            public double brainMilliseconds;
        }

        [Serializable]
        private sealed class Report
        {
            public string status = "FAIL", reason, unity, sourceRevision, runtimeSourceSha256, fixtureSha256, scene, sceneSha256, createdUtc, scope;
            public int coverQueries, coverHits, nearestChecks, nearestHits;
            public int boxComparisons, boxHits;
            public int cornerChecks, cornerPlans, initialPlanDelayMs;
            public int terrainTiles, indexedObstacles, nativeBuildings, selectedBuildings, skippedPatrolEndpoints;
            public int patrolCases, patrolArrived, patrolUnresolved, authoredCases, authoredArrived, authoredBlocked;
            public int collisionSamples, speedViolations, nativeQuerySamples, nativeQueryOverflow, vaultTurns;
            public int endpointCollisionSamples, interpolatedCollisionSamples, initialCollisionSamples;
            public int rawChordCollisionSamples, replayedPathCollisionSamples, architecturalReplayIntervals, replayMismatches;
            public float maximumReplayEndpointError;
            public int supportDiagnosticCases, supportDiagnosticsOmitted, diagnosticNativeQueries;
            public bool safetyPassed, allAuthoredRoutesArrived;
            public double totalSeconds, brainMilliseconds, meanBrainMicroseconds, p95BrainMicroseconds, maxBrainMicroseconds;
            public int brainTurns;
            public List<string> skippedEndpoints = new List<string>();
            public List<Result> results = new List<Result>();
        }

        private sealed class Trace
        {
            internal Result result;
            internal readonly List<Vector3> positions = new List<Vector3>(MaximumTurns + 1);
            // Vaults follow a curve. A straight interpolation of their endpoints
            // would falsely hit the sill. These intervals receive endpoint-only
            // checks; the existing native vault fixture owns swept arc coverage.
            internal readonly List<bool> curvedIntervals = new List<bool>(MaximumTurns);
        }

        private sealed class PatrolCase
        {
            internal string building, route;
            internal Vector3 start, goal;
            internal float hand;
            internal bool planned;
            internal Vector3 first, last;
        }

        private sealed class Fixture : IDisposable
        {
            internal readonly Report report;
            internal readonly Stopwatch clock = Stopwatch.StartNew();
            internal readonly List<double> tickMicroseconds = new List<double>(30000);
            internal readonly List<Trace> traces = new List<Trace>();
            internal readonly List<PatrolCase> patrolCases = new List<PatrolCase>();
            internal readonly Collider[] hits = new Collider[256];
            internal readonly Vector3[] supportedPath = new Vector3[27];
            internal readonly HashSet<Collider> nativeObstacles = new HashSet<Collider>();
            internal readonly List<MeshCollider> buildings = new List<MeshCollider>();
            internal GameObject root, player;
            internal AarisOfflineBRDirector director;
            internal AarisNearbyColliders grid;
            internal Collider[] obstacles;
            internal bool[] originalEnabled, streamed, disabled;
            internal GroundQuery ground;
            internal MoveQuery move;
            internal PathQuery path;
            internal Func<Vector3, Vector3, bool> hasArchitecture;
            internal DeltaQuery movementDelta;
            internal readonly int deadlineSeconds;

            internal Fixture(Report report)
            {
                this.report = report;
                deadlineSeconds = BoundedEnvironmentInt("AARIS_ISLAND_QA_SECONDS", 240, 30, 600);
            }

            internal void CheckDeadline()
            {
                if (clock.Elapsed.TotalSeconds > deadlineSeconds)
                    throw new TimeoutException("ISLAND_ROUTE_WORKLOAD_DEADLINE_" + deadlineSeconds);
            }

            internal void Prepare(Scene scene)
            {
                var terrains = Components<Terrain>(scene);
                Require(terrains.Count == 4, "EXPECTED_FOUR_NATIVE_TERRAIN_TILES");
                foreach (Terrain terrain in terrains)
                    Require(terrain.enabled && terrain.gameObject.activeInHierarchy && terrain.terrainData != null &&
                        terrain.terrainData.heightmapResolution > 32 &&
                        !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(terrain.terrainData)), "NATIVE_TERRAIN_NOT_HYDRATED");
                report.terrainTiles = terrains.Count;
                var savedGrids = Components<AarisNearbyColliders>(scene);
                Require(savedGrids.Count == 1, "EXPECTED_ONE_SAVED_COLLIDER_INDEX");
                var savedObstacles = Get<Collider[]>(savedGrids[0], "obstacles");
                Require(savedObstacles != null && savedObstacles.Length > 0, "SAVED_OBSTACLE_REFERENCES_MISSING");
                obstacles = (Collider[])savedObstacles.Clone();
                originalEnabled = new bool[obstacles.Length];
                // Capture the complete state before any hydration assertion can
                // throw. Cleanup must also restore trailing, unvisited entries.
                for (int i = 0; i < obstacles.Length; i++)
                    originalEnabled[i] = obstacles[i] != null && obstacles[i].enabled;
                for (int i = 0; i < obstacles.Length; i++)
                {
                    Collider obstacle = obstacles[i];
                    if (obstacle == null) continue;
                    if (!obstacle.enabled || !obstacle.gameObject.activeInHierarchy || obstacle.isTrigger) continue;
                    nativeObstacles.Add(obstacle);
                    if (!(obstacle is MeshCollider mesh) || obstacle.GetComponent<AarisArchitecturalCover>() == null) continue;
                    Require(mesh.sharedMesh != null && mesh.sharedMesh.vertexCount > 0 &&
                        obstacle.GetComponent<AarisArchitecturalTraversal>() != null, "NATIVE_BUILDING_NOT_HYDRATED_" + PathOf(obstacle.transform));
                    buildings.Add(mesh);
                }
                // The canonical scene contains 83 saved houses. Do not silently
                // validate a partially hydrated or substitute scene.
                Require(buildings.Count >= 83, "EXPECTED_AT_LEAST_83_SAVED_BUILDINGS");
                buildings.Sort((a, b) => string.CompareOrdinal(PathOf(a.transform), PathOf(b.transform)));
                report.nativeBuildings = buildings.Count;
                root = new GameObject("Temporary native island route QA") { hideFlags = HideFlags.DontSave };
                player = new GameObject("Distant QA player", typeof(AarisOfflineHealth));
                player.transform.SetParent(root.transform, false);
                player.transform.position = new Vector3(10000f, 10000f, 10000f);
                Set(player.GetComponent<AarisOfflineHealth>(), "current", 200f);
                director = root.AddComponent<AarisOfflineBRDirector>();
                director.enabled = false;
                Set(director, "player", player.transform);
                Set(director, "playerHealth", player.GetComponent<AarisOfflineHealth>());
                Set(director, "terrains", terrains.ToArray());
                Call(director, "CacheTerrainProbeMetadata");
                ground = Bind<GroundQuery>(director, "TryVirtualGround");
                move = Bind<MoveQuery>(director, "TryVirtualSupportedMove");
                path = Bind<PathQuery>(director, "TryVirtualMotionPath");
                movementDelta = (DeltaQuery)Delegate.CreateDelegate(typeof(DeltaQuery),
                    BotType.GetMethod("MovementDelta", BindingFlags.Static | BindingFlags.NonPublic));

                var gridObject = new GameObject("Temporary native geometry cache");
                gridObject.transform.SetParent(root.transform, false);
                grid = gridObject.AddComponent<AarisNearbyColliders>();
                // Edit Mode does not invoke this component's runtime Awake.
                // Build its production index without FinishIndexBuild, which
                // would start player-centric residency work during the fixture.
                int count = obstacles.Length;
                Set(grid, "cellSize", Get<float>(savedGrids[0], "cellSize"));
                Set(grid, "target", player.transform); Set(grid, "obstacles", obstacles);
                Set(grid, "worldBounds", new Bounds[count]); Set(grid, "localBoxBounds", new Bounds[count]);
                Set(grid, "worldToBox", new Matrix4x4[count]);
                streamed = new bool[count]; disabled = new bool[count];
                Set(grid, "streamed", streamed); Set(grid, "disabledByStreaming", disabled);
                Set(grid, "visited", new int[count]); Set(grid, "wanted", new int[count]);
                Set(grid, "probeVisited", new int[count]); Set(grid, "colliderReleaseQueued", new bool[count]);
                Set(grid, "active", new List<int>()); Set(grid, "nextActive", new List<int>());
                var index = Bind<Action<int>>(grid, "IndexCollider");
                for (int i = 0; i < count; i++) { CheckDeadline(); index(i); if (streamed[i]) report.indexedObstacles++; }
                Set(grid, "indexReady", true);
                hasArchitecture = Bind<Func<Vector3, Vector3, bool>>(grid, "HasArchitecturalGeometryAlong");
                Set(director, "nearbyColliders", grid);
                Require(report.indexedObstacles >= buildings.Count, "NATIVE_COLLIDER_INDEX_INCOMPLETE");
                CheckShapeFiltering();
                CheckCornerSelection();
                Physics.SyncTransforms();
                int selected = Math.Min(buildings.Count, BoundedEnvironmentInt("AARIS_ISLAND_QA_HOUSES", 24, 1, 83));
                var sample = new List<MeshCollider>(selected);
                for (int i = 0; i < selected; i++) sample.Add(buildings[selected == 1 ? 0 : i * (buildings.Count - 1) / (selected - 1)]);
                buildings.Clear(); buildings.AddRange(sample);
                report.selectedBuildings = buildings.Count;
                PreparePatrolCases();
            }

            private void PreparePatrolCases()
            {
                bool oblique = BoundedEnvironmentInt("AARIS_ISLAND_QA_OBLIQUE", 0, 0, 1) == 1;
                report.initialPlanDelayMs = BoundedEnvironmentInt("AARIS_ISLAND_QA_PLAN_DELAY_MS", 0, 0, 5500);
                foreach (MeshCollider building in buildings)
                {
                    Bounds bounds = building.bounds;
                    for (int axis = 0; axis < (oblique ? 4 : 2); axis++)
                    for (int reverse = 0; reverse < 2; reverse++)
                    {
                        CheckDeadline();
                        Vector3 across = Vector3.right * (bounds.extents.x + 4f);
                        Vector3 along = Vector3.forward * (bounds.extents.z + 4f);
                        Vector3 offset = axis == 0 ? across : axis == 1 ? along :
                            axis == 2 ? across + along * .55f : along - across * .67f;
                        string axisName = axis == 0 ? "east_west" : axis == 1 ? "north_south" :
                            axis == 2 ? "southwest_northeast" : "southeast_northwest";
                        if (reverse != 0) offset = -offset;
                        Vector3 start = bounds.center - offset, goal = bounds.center + offset;
                        string label = PathOf(building.transform) + "/" + axisName + "/" + reverse;
                        if (!ground(start.x, start.z, out float startHeight) || !ground(goal.x, goal.z, out float goalHeight))
                        { Skip(label + ": unsupported endpoint terrain"); continue; }
                        start.y = startHeight + Clearance; goal.y = goalHeight + Clearance;
                        if (CollisionAt(start) != null || CollisionAt(goal) != null)
                        { Skip(label + ": endpoint overlaps saved cover"); continue; }
                        patrolCases.Add(new PatrolCase { building = PathOf(building.transform), route = axisName + "_" + reverse,
                            start = start, goal = goal, hand = reverse == 0 ? 1f : -1f });
                    }
                }
                Require(patrolCases.Count > 0, "NO_VALID_NATIVE_PATROL_ENDPOINTS");
            }

            private void Skip(string reason)
            { report.skippedPatrolEndpoints++; report.skippedEndpoints.Add(reason); }

            internal void Residency(bool cached)
            {
                for (int i = 0; i < obstacles.Length; i++)
                {
                    Collider obstacle = obstacles[i];
                    if (obstacle == null) continue;
                    disabled[i] = cached && originalEnabled[i] && streamed[i];
                    obstacle.enabled = originalEnabled[i] && !disabled[i];
                }
                Physics.SyncTransforms();
            }

            internal void RunMode(bool cached)
            {
                Residency(cached);
                VerifyCoverGrid(cached);
                string mode = cached ? "streamed_cache" : "native_active";
                foreach (MeshCollider building in buildings) RunAuthored(building, mode);
                var plan = Bind<CornerQuery>(grid, "TryPatrolCorners");
                foreach (PatrolCase route in patrolCases)
                {
                    bool planned = plan(route.start, route.goal, route.hand, out Vector3 first, out Vector3 last);
                    if (!cached) { route.planned = planned; route.first = first; route.last = last; }
                    else Require(planned == route.planned && first == route.first && last == route.last,
                        "CORNER_PLAN_CHANGED_WITH_COLLIDER_RESIDENCY");
                    report.cornerChecks++;
                    if (planned) report.cornerPlans++;
                    for (int profile = 0; profile < Intervals.Length; profile++) RunPatrol(route, mode, profile);
                }
            }

            // A transit path may only join corners along the perimeter.
            // Indoor approaches and exits stay with the authored routes.
            private static void CheckCornerSelection()
            {
                var choose = (CornerSelection)Delegate.CreateDelegate(typeof(CornerSelection),
                    typeof(AarisNearbyColliders).GetMethod("SelectPatrolCorners", BindingFlags.Static | BindingFlags.NonPublic));
                var min = new Vector3(-6f, 0f, -4f);
                var max = new Vector3(6f, 5f, 4f);
                Vector3 left = Vector3.left * 10f, right = Vector3.right * 10f;
                Require(!choose(Vector3.zero, right, 1, min, max, out _, out _) &&
                    !choose(left, Vector3.zero, 1, min, max, out _, out _) &&
                    !choose(left, left + Vector3.forward, 1, min, max, out _, out _),
                    "CORNER_OVERRIDES_INDOOR_OR_SAME_SIDE_ROUTE");
                foreach (int hand in new[] { -1, 1 })
                {
                    Require(choose(left, right, hand, min, max, out Vector3 a, out Vector3 b) &&
                        a.x == min.x && b.x == max.x && a.z == b.z && a.z == -hand * 4f,
                        "CORNER_CROSSES_FOOTPRINT_OR_IGNORES_SIDE");
                    Require(choose(left, Vector3.forward * 8f, hand, min, max, out a, out b) &&
                        a == b && a.x == min.x && a.z == max.z, "CORNER_MISSED_SINGLE_TURN");
                    Require(choose(left + Vector3.forward * 2f, right, hand, min, max, out a, out b) &&
                        a.z == max.z && b.z == max.z, "CORNER_TOOK_LONGER_SIDE");
                }
            }

            // Compare the broad phase to every original oriented box. Include
            // interior starts, nearly parallel directions and grazing rays.
            private void CheckShapeFiltering()
            {
                var random = new System.Random(241);
                foreach (MeshCollider building in buildings)
                {
                    var query = Bind<BoxQuery>(building.GetComponent<AarisArchitecturalCover>(), "RaycastBoxes");
                    Bounds limits = building.bounds;
                    for (int k = 0; k < 512; k++)
                    {
                        Vector3 RandomPoint() => new Vector3((float)random.NextDouble() * 2f - 1f,
                            (float)random.NextDouble() * 2f - 1f, (float)random.NextDouble() * 2f - 1f);
                        Vector3 offset = RandomPoint(), direction = RandomPoint().normalized;
                        if (k % 4 == 0) direction = Vector3.forward;
                        if (k % 4 == 1) direction = new Vector3(1f, 1e-8f, 0f);
                        if (k % 8 == 0) offset.x = (k & 8) == 0 ? 1f : -1f;
                        float distance = k % 3 == 0 ? 480f : 60f;
                        Vector3 start = limits.center + Vector3.Scale(offset, limits.extents);
                        if ((k & 2) == 0) start -= direction * (distance * .5f);
                        Ray ray = new Ray(start, direction);
                        bool expected = query(ray, distance, false, out float exact);
                        bool actual = query(ray, distance, true, out float filtered);
                        Require(expected == actual && exact == filtered, "SHAPE_FILTER_MISMATCH");
                        report.boxComparisons++;
                        if (actual) report.boxHits++;
                    }
                }
                Require(report.boxHits > 0 && report.boxHits < report.boxComparisons, "EMPTY_SHAPE_TEST");
            }

            // Use the exact narrow phase as an independent exhaustive oracle.
            // A virtual sight check can stop at any hit. For streamed-out
            // geometry the player needs the nearest distance in either direction.
            private void VerifyCoverGrid(bool cached)
            {
                var probe = Bind<ProbeCover>(grid, "ProbeStreamedCover");
                var cast = Bind<CastCover>(grid, "TryGetStreamedCoverHit");
                var visibleCover = Bind<Func<Ray, float, bool>>(grid, "HasStreamedShotCover");
                Bounds[] bounds = Get<Bounds[]>(grid, "worldBounds");
                float cell = Get<float>(grid, "cellSize");
                var random = new System.Random(841);
                int hitsBefore = report.coverHits;
                for (int i = 0; i < obstacles.Length; i++)
                {
                    if (!streamed[i]) continue;
                    CheckDeadline();
                    Vector3 center = bounds[i].center;
                    center.y = bounds[i].min.y + .9f;
                    for (int k = 0; k < 20; k++)
                    {
                        float range = k == 19 ? 4096f : k < 16 ? 480f : 70f;
                        Vector3 point = center, direction;
                        if (k < 8)
                        {
                            // Exact and just-off corners in all four quadrants.
                            point.x = Mathf.Round(point.x / cell) * cell + (k < 4 ? 0f : .001f);
                            point.z = Mathf.Round(point.z / cell) * cell;
                            direction = new Vector3((k & 1) == 0 ? -1f : 1f, 0, (k & 2) == 0 ? -1f : 1f);
                        }
                        else if (k == 8 || k == 9)
                            direction = k == 8 ? Vector3.right : Vector3.back;
                        else
                            direction = new Vector3((float)random.NextDouble() - .5f, 0,
                                (float)random.NextDouble() - .5f);
                        direction.Normalize();
                        var ray = new Ray(point - direction * (range * .5f), direction);
                        float nearest = range;
                        for (int j = 0; j < obstacles.Length; j++) probe(j, ray, true, ref nearest);
                        bool expected = nearest < range;
                        int stamp = Get<int>(grid, "probeQuery");
                        bool found = visibleCover(ray, range);
                        Require(found == expected, $"GRID_COVER_{i}_{k}_{cached}");
                        if (range <= 480f)
                            Require(stamp != Get<int>(grid, "probeQuery"), $"GRID_SCAN_{i}_{k}");
                        report.coverQueries++;
                        if (found) report.coverHits++;
                        if (!cached) continue;
                        // Residency(true) disables every originally active indexed solid.
                        bool hit = cast(ray, range, false, out float actual, true);
                        Require(hit == expected && Mathf.Abs(actual - nearest) <= .0001f,
                            $"GRID_NEAREST_{i}_{k}_{actual}_{nearest}");
                        report.nearestChecks++;
                        if (hit) report.nearestHits++;
                    }
                }
                Require(report.coverHits > hitsBefore, "NO_REAL_GRID_COVER_HITS");
            }

            internal void VerifyTraces()
            {
                // Validate every recorded pose against the original real PhysX
                // geometry, even when its runtime colliders were streamed out.
                // All brains in both modes have finished first. A production
                // replay may refresh geometry-query bookkeeping or pier pins;
                // that state must never influence a later measured bot turn.
                Residency(false);
                foreach (Trace trace in traces) CheckTrace(trace);
                traces.Clear();
            }

            private void RunAuthored(MeshCollider building, string mode)
            {
                var traversal = building.GetComponent<AarisArchitecturalTraversal>();
                var routes = Get<AarisArchitecturalTraversal.Route[]>(traversal, "routes");
                Require(routes != null && routes.Length > 0 && routes.Length <= 12, "SAVED_TRAVERSAL_ROUTES_MISSING");
                foreach (var route in routes)
                for (int reverse = 0; reverse < 2; reverse++)
                {
                    CheckDeadline();
                    Require(route.points != null && route.points.Length >= 2 && route.points.Length <= 24, "UNBOUNDED_SAVED_TRAVERSAL_ROUTE");
                    int direction = reverse == 0 ? 1 : -1, begin = reverse == 0 ? 0 : route.points.Length - 1;
                    int end = reverse == 0 ? route.points.Length - 1 : 0;
                    Vector3 current = building.transform.TransformPoint(route.points[begin]) + Vector3.up * Clearance;
                    var result = new Result { kind = "authored_support", building = PathOf(building.transform),
                        route = route.kind + (reverse == 0 ? "_forward" : "_reverse"), residency = mode, profile = "200mm_segments",
                        start = current, goal = building.transform.TransformPoint(route.points[end]) + Vector3.up * Clearance };
                    var trace = new Trace { result = result }; trace.positions.Add(current);
                    bool clear = true;
                    for (int point = begin + direction; point >= 0 && point < route.points.Length && clear; point += direction)
                    {
                        Vector3 waypoint = building.transform.TransformPoint(route.points[point]) + Vector3.up * Clearance;
                        Vector3 travel = waypoint - current; travel.y = 0f;
                        int divisions = Mathf.Max(1, Mathf.CeilToInt(travel.magnitude / .2f));
                        Require(divisions <= 300, "UNBOUNDED_AUTHORED_SEGMENT");
                        Vector3 increment = travel / divisions;
                        for (int n = 0; n < divisions; n++)
                        {
                            CheckDeadline(); result.turns++;
                            if (!move(current, increment, out Vector3 next))
                            {
                                result.supportRejected = true;
                                result.rejectedFrom = current; result.rejectedDisplacement = increment;
                                result.blockedTurns++; result.outcome = "production_support_rejected_segment_" + point;
                                clear = false; break;
                            }
                            Require(Finite(next), "NONFINITE_AUTHORED_POSITION");
                            result.travelledMetres += Horizontal(next - current);
                            current = next; trace.positions.Add(current); trace.curvedIntervals.Add(false);
                        }
                        if (clear && Mathf.Abs(current.y - waypoint.y) > .18f)
                        { clear = false; result.outcome = "incorrect_authored_floor_at_" + point; }
                    }
                    result.finish = current; result.remainingMetres = Vector3.Distance(current, result.goal);
                    result.arrived = clear && result.remainingMetres <= .2f;
                    if (result.arrived) result.outcome = "arrived";
                    else if (string.IsNullOrEmpty(result.outcome)) result.outcome = "authored_endpoint_not_reached";
                    report.authoredCases++; if (result.arrived) report.authoredArrived++; else report.authoredBlocked++;
                    traces.Add(trace); report.results.Add(result);
                }
            }

            private void RunPatrol(PatrolCase route, string mode, int profile)
            {
                CheckDeadline();
                var actor = new GameObject("QA dormant patrol", typeof(AarisOfflineHealth));
                actor.transform.SetParent(root.transform, false); actor.transform.position = route.start;
                Set(actor.GetComponent<AarisOfflineHealth>(), "current", 200f);
                Component bot = actor.AddComponent(BotType);
                var result = new Result { kind = "dormant_patrol", building = route.building, route = route.route,
                    residency = mode, profile = ProfileNames[profile], start = route.start, goal = route.goal };
                var trace = new Trace { result = result }; trace.positions.Add(route.start);
                try
                {
                    UnityEngine.Random.InitState(74171 + profile);
                    Call(bot, "Initialize", director, actor.GetComponent<AarisOfflineHealth>(),
                        player.transform, player.GetComponent<AarisOfflineHealth>(), Slot);
                    ((Behaviour)bot).enabled = false;
                    Set(bot, "avoidanceHandedness", route.hand);
                    // An order can also arrive between the bot's staggered searches.
                    const float initial = 1f;
                    Set(bot, "nextArchitecturalRouteAt", report.initialPlanDelayMs == 0
                        ? 0f : initial + report.initialPlanDelayMs * .001f);
                    // A real strategic destination remains subject to normal
                    // blocked-order release. Never reapply it every turn to hide
                    // a production decision to abandon an unreachable order.
                    Get<Vector3[]>(director, "strategicWaypoints")[Slot] = route.goal;
                    Get<float[]>(director, "strategicUntil")[Slot] = 10000f;
                    Get<byte[]>(director, "strategicKinds")[Slot] = 1;
                    var tick = Bind<Action<float, float, Vector3>>(bot, "TickVirtualCombat");
                    float now = initial, lastProgress = now;
                    Vector3 progress = route.start;
                    for (int turn = 0; turn < MaximumTurns; turn++)
                    {
                        CheckDeadline();
                        float elapsed = Intervals[profile][turn % Intervals[profile].Length], previous = now;
                        now += elapsed;
                        float dt = movementDelta(now, previous, elapsed, true);
                        Vector3 before = actor.transform.position;
                        bool vaultBefore = Get<bool>(bot, "groundWindowVaultActive");
                        long begun = Stopwatch.GetTimestamp();
                        tick(now, dt, player.transform.position);
                        double micros = (Stopwatch.GetTimestamp() - begun) * (1000000.0 / Stopwatch.Frequency);
                        tickMicroseconds.Add(micros); result.brainMilliseconds += micros / 1000.0;
                        report.brainMilliseconds += micros / 1000.0;
                        Vector3 after = actor.transform.position;
                        Require(Finite(after), "NONFINITE_PATROL_POSITION");
                        bool curved = vaultBefore || Get<bool>(bot, "groundWindowVaultActive");
                        float travel = Horizontal(after - before), speed = dt > 0f ? travel / dt : 0f;
                        result.maximumMetresPerSecond = Mathf.Max(result.maximumMetresPerSecond, speed);
                        // Authored window arcs have their existing 5.2m/s cap.
                        // Ordinary patrol must retain the director's 4.2m/s jog.
                        if (speed > (curved ? 5.2f : PatrolSpeed) + .025f) result.speedViolations++;
                        if (curved) result.vaultTurns++;
                        if (travel < .01f) result.blockedTurns++;
                        result.travelledMetres += travel; result.turns++;
                        trace.positions.Add(after); trace.curvedIntervals.Add(curved);
                        if (Horizontal(after - progress) >= .45f) { progress = after; lastProgress = now; }
                        if (Horizontal(after - route.goal) <= ArrivalRadius && Mathf.Abs(after.y - route.goal.y) <= 1f)
                        { result.arrived = true; result.outcome = "arrived"; break; }
                        if (!director.TryGetStrategicWaypoint(Slot, now, out _))
                        { result.outcome = "production_released_blocked_order"; break; }
                        if (now - lastProgress > 12f) { result.outcome = "no_progress_for_12_seconds"; break; }
                    }
                    result.finish = actor.transform.position; result.simulatedSeconds = now - initial;
                    result.remainingMetres = Horizontal(result.finish - route.goal);
                    if (string.IsNullOrEmpty(result.outcome)) result.outcome = "bounded_turn_limit";
                }
                finally { Object.DestroyImmediate(actor); }
                report.patrolCases++; if (result.arrived) report.patrolArrived++; else report.patrolUnresolved++;
                report.speedViolations += result.speedViolations; report.vaultTurns += result.vaultTurns;
                traces.Add(trace); report.results.Add(result);
            }

            private string CollisionAt(Vector3 feet)
            {
                report.nativeQuerySamples++;
                // The production capsule is .31m. A 5mm radial tolerance avoids
                // treating native contact rounding as penetration; floor clearance
                // stays at the production .08m. Query only saved indexed cover.
                int count = Physics.OverlapCapsuleNonAlloc(feet + Vector3.up * .31f,
                    feet + Vector3.up * 1.49f, .305f, hits, ~0, QueryTriggerInteraction.Ignore);
                if (count == hits.Length)
                { report.nativeQueryOverflow++; throw new InvalidOperationException("NATIVE_QUERY_BUFFER_SATURATED"); }
                for (int i = 0; i < count; i++)
                    if (hits[i] != null && nativeObstacles.Contains(hits[i])) return PathOf(hits[i].transform);
                return null;
            }

            private void CheckTrace(Trace trace)
            {
                for (int i = 0; i < trace.positions.Count; i++)
                {
                    CheckDeadline();
                    Vector3 end = trace.positions[i], start = i == 0 ? end : trace.positions[i - 1];
                    bool curved = i > 0 && trace.curvedIntervals[i - 1];
                    int supportedCount = 0;
                    bool replay = i > 0 && !curved && trace.result.kind == "dormant_patrol" &&
                        TryReplayArchitecture(trace.result, start, end, out supportedCount);
                    int divisions = curved ? 1 : Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(start, end) / .12f));
                    Require(divisions <= 100, "UNBOUNDED_NATIVE_TRACE_SEGMENT");
                    for (int point = 1; point <= divisions; point++)
                    {
                        Vector3 feet = point == divisions ? end : Vector3.Lerp(start, end, (float)point / divisions);
                        string collision = CollisionAt(feet);
                        if (collision == null) continue;
                        trace.result.rawChordCollisionSamples++; report.rawChordCollisionSamples++;
                        string label = point == divisions ? "endpoint" : "interpolated";
                        if (string.IsNullOrEmpty(trace.result.firstRawChordCollision))
                            trace.result.firstRawChordCollision = collision + " at " + feet.ToString("F4") +
                                " turn=" + i + " " + label;
                        // Every actual brain/authored endpoint remains an
                        // independent mandatory check. Only a verified replay
                        // replaces the fictitious straight chord's interior.
                        if (!replay || point == divisions)
                            RecordCollision(trace.result, collision, feet, i, point == divisions, i == 0, false, label);
                    }
                    if (replay) CheckReplayedPath(trace.result, supportedCount, end, i);
                }
                if (trace.result.supportRejected)
                {
                    if (report.supportDiagnosticCases < 32) DiagnoseSupportFailure(trace.result);
                    else report.supportDiagnosticsOmitted++;
                }
            }

            private bool TryReplayArchitecture(Result result, Vector3 from, Vector3 to, out int count)
            {
                count = 0;
                Vector3 displacement = to - from; displacement.y = 0f;
                if (displacement.sqrMagnitude <= .24f * .24f || !hasArchitecture(from, displacement)) return false;
                // In the architecture branch these two production entrypoints
                // execute the same <=.24m support loop; the path form merely
                // records it. Ordinary outdoor motion uses a different fast
                // branch, and pier-only replay can pin native residency, so
                // neither may replace an original chord here.
                bool accepted = path(from, displacement, supportedPath, out count, out Vector3 replayEnd);
                string problem = null;
                const float roundingTolerance = .001f;
                const float roundingSquared = roundingTolerance * roundingTolerance;
                if (!accepted) problem = "production_path_rejected";
                else if (count < 2 || count > supportedPath.Length || !Finite(replayEnd)) problem = "invalid_path_result";
                else
                {
                    float error = Vector3.Distance(replayEnd, to);
                    result.maximumReplayEndpointError = Mathf.Max(result.maximumReplayEndpointError, error);
                    report.maximumReplayEndpointError = Mathf.Max(report.maximumReplayEndpointError, error);
                    if ((supportedPath[0] - from).sqrMagnitude > roundingSquared ||
                        error > roundingTolerance || (supportedPath[count - 1] - replayEnd).sqrMagnitude > roundingSquared)
                        problem = "actual_endpoint_mismatch";
                    for (int p = 0; p < count && problem == null; p++)
                    {
                        Vector3 point = supportedPath[p];
                        if (!Finite(point)) { problem = "nonfinite_path_point"; break; }
                        Vector3 expected = Vector3.Lerp(from, to, p / (float)(count - 1));
                        Vector3 lateral = point - expected; lateral.y = 0f;
                        if (lateral.sqrMagnitude > roundingSquared) { problem = "original_xz_segment_mismatch"; break; }
                        if (p == 0) continue;
                        Vector3 step = point - supportedPath[p - 1];
                        if (Horizontal(step) > .24f + roundingTolerance ||
                            step.y > .28f + roundingTolerance || step.y < -.42f - roundingTolerance)
                            problem = "production_substep_limits_mismatch";
                    }
                }
                if (problem != null)
                {
                    result.replayMismatches++; report.replayMismatches++;
                    if (string.IsNullOrEmpty(result.firstReplayMismatch))
                        result.firstReplayMismatch = problem + " from=" + from.ToString("F6") + " to=" + to.ToString("F6");
                    count = 0;
                    return false; // Preserve the complete original chord guard.
                }
                result.architecturalReplayIntervals++; report.architecturalReplayIntervals++;
                return true;
            }

            private void CheckReplayedPath(Result result, int count, Vector3 actualEnd, int turn)
            {
                for (int segment = 1; segment < count; segment++)
                {
                    CheckDeadline();
                    Vector3 from = supportedPath[segment - 1], to = supportedPath[segment];
                    int divisions = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(from, to) / .12f));
                    Require(divisions <= 100, "UNBOUNDED_REPLAYED_NATIVE_TRACE_SEGMENT");
                    for (int point = 1; point <= divisions; point++)
                    {
                        Vector3 feet = point == divisions ? to : Vector3.Lerp(from, to, point / (float)divisions);
                        // The exact actual endpoint was checked above. If
                        // replay rounding differs at all, check both poses.
                        if (segment == count - 1 && point == divisions && (feet - actualEnd).sqrMagnitude == 0f) continue;
                        string collision = CollisionAt(feet);
                        if (collision != null)
                            RecordCollision(result, collision, feet, turn, false, false, true,
                                "supported_substep=" + segment + "/" + (count - 1));
                    }
                }
            }

            private void RecordCollision(Result result, string collision, Vector3 feet, int turn,
                bool actualEndpoint, bool initial, bool replayed, string label)
            {
                result.collisionSamples++; report.collisionSamples++;
                if (actualEndpoint) { result.endpointCollisionSamples++; report.endpointCollisionSamples++; }
                else { result.interpolatedCollisionSamples++; report.interpolatedCollisionSamples++; }
                if (initial) { result.initialCollisionSamples++; report.initialCollisionSamples++; }
                if (replayed) { result.replayedPathCollisionSamples++; report.replayedPathCollisionSamples++; }
                if (string.IsNullOrEmpty(result.firstCollision))
                    result.firstCollision = collision + " at " + feet.ToString("F4") + " turn=" + turn + " " + label;
            }

            private void DiagnoseSupportFailure(Result result)
            {
                CheckDeadline();
                report.supportDiagnosticCases++;
                var evidence = new SupportFailureDiagnostic { from = result.rejectedFrom };
                result.supportDiagnostic = evidence;
                Vector3 step = result.rejectedDisplacement; step.y = 0f;
                evidence.requestedNext = evidence.from + step;
                evidence.architecturePath = Bind<Func<Vector3, Vector3, bool>>(grid, "HasArchitecturalGeometryAlong")(evidence.from, step);
                evidence.pierPath = Bind<Func<Vector3, Vector3, bool>>(grid, "HasRivalPierAlong")(evidence.from, step);
                evidence.replayAccepted = move(evidence.from, step, out evidence.replayResult);
                evidence.terrainFound = ground(evidence.requestedNext.x, evidence.requestedNext.z, out float terrain);
                // Match the actual movement resolver's missing-terrain input.
                evidence.terrainHeight = evidence.terrainFound ? terrain : evidence.from.y - 100f;
                Bounds probe = new Bounds(evidence.from + step * .5f + Vector3.up * .75f,
                    new Vector3(.9f + Mathf.Abs(step.x), 2.8f, .9f + Mathf.Abs(step.z)));
                evidence.candidateCount = Bind<Func<Bounds, int>>(grid, "CollectArchitecturalMovementCandidates")(probe);
                const float footOffset = .08f, maximumRise = .28f, maximumDrop = .42f;
                float support = float.NegativeInfinity;
                float terrainFeet = evidence.terrainHeight + footOffset;
                if (terrainFeet <= evidence.from.y + maximumRise && terrainFeet >= evidence.from.y - maximumDrop)
                    support = evidence.terrainHeight;
                var indices = Get<int[]>(grid, "architecturalMovementCandidates");
                var covers = Get<AarisArchitecturalCover[]>(grid, "architecturalCover");
                var bounds = Get<Bounds[]>(grid, "worldBounds");
                Require(evidence.candidateCount <= obstacles.Length, "UNBOUNDED_SUPPORT_DIAGNOSTIC_CANDIDATES");
                for (int p = 0; p < evidence.candidateCount; p++)
                {
                    int index = indices[p];
                    AarisArchitecturalCover cover = covers[index];
                    var row = new CandidateDiagnostic { index = index,
                        collider = obstacles[index] != null ? PathOf(obstacles[index].transform) : "null",
                        boundsMin = bounds[index].min, boundsMax = bounds[index].max, hasCover = cover != null };
                    if (cover != null)
                    {
                        row.preparedCover = (bool)cover.GetType().GetProperty("HasPreparedShapes", Hidden).GetValue(cover);
                        row.supportFound = Bind<SupportQuery>(cover, "TrySupportHeightPrepared")(
                            evidence.requestedNext, maximumRise - footOffset, maximumDrop + footOffset, out float height);
                        if (row.supportFound) { row.supportHeight = height; support = Mathf.Max(support, height); }
                    }
                    evidence.candidates.Add(row);
                }
                evidence.cachedSupportFound = !float.IsNegativeInfinity(support);
                if (!evidence.architecturePath) evidence.reconstructedRejectionStage = "non_architectural_resolver_path";
                else if (evidence.candidateCount < 0) evidence.reconstructedRejectionStage = "candidate_collection_rejected";
                else if (!evidence.cachedSupportFound) evidence.reconstructedRejectionStage = "no_support_in_existing_height_limits";
                evidence.resolvedNext = evidence.requestedNext;
                if (evidence.cachedSupportFound)
                { evidence.cachedSupportHeight = support; evidence.resolvedNext.y = support + footOffset; }
                evidence.middle = (evidence.from + evidence.resolvedNext) * .5f;
                Vector3 actual = evidence.resolvedNext - evidence.from;
                Bounds sweep = new Bounds(evidence.middle + Vector3.up * .9f,
                    new Vector3(.62f + Mathf.Abs(actual.x), 1.8f + Mathf.Abs(actual.y), .62f + Mathf.Abs(actual.z)));
                foreach (CandidateDiagnostic row in evidence.candidates)
                {
                    if (row.preparedCover)
                    {
                        var capsule = Bind<CapsuleQuery>(covers[row.index], "OverlapsCapsulePrepared");
                        row.middleBlocked = capsule(evidence.middle, .31f, 1.8f);
                        row.endpointBlocked = capsule(evidence.resolvedNext, .31f, 1.8f);
                    }
                    else row.genericBoundsBlocked = bounds[row.index].Intersects(sweep);
                    if (evidence.architecturePath && evidence.cachedSupportFound && evidence.firstRejectingIndex < 0 &&
                        (row.middleBlocked || row.endpointBlocked || row.genericBoundsBlocked))
                    {
                        evidence.firstRejectingIndex = row.index; evidence.firstRejectingCollider = row.collider;
                        evidence.reconstructedRejectionStage = row.genericBoundsBlocked ? "generic_bounds_overlap" :
                            row.middleBlocked ? "cached_capsule_midpoint" : "cached_capsule_endpoint";
                    }
                }
                evidence.startNative = NativePose(evidence.from);
                evidence.requestedNative = NativePose(evidence.requestedNext);
                evidence.middleNative = NativePose(evidence.middle);
                evidence.endpointNative = NativePose(evidence.resolvedNext);
            }

            private NativePoseDiagnostic NativePose(Vector3 feet)
            {
                var evidence = new NativePoseDiagnostic { feet = feet };
                report.diagnosticNativeQueries++;
                evidence.supportFound = Physics.Raycast(feet + Vector3.up * .55f, Vector3.down,
                    out RaycastHit hit, 1.05f, ~0, QueryTriggerInteraction.Ignore);
                if (evidence.supportFound)
                {
                    evidence.supportPoint = hit.point; evidence.supportNormal = hit.normal;
                    evidence.supportCollider = PathOf(hit.collider.transform); evidence.supportTriangle = hit.triangleIndex;
                }
                evidence.fullRadiusContacts = NativeContacts(feet, .31f);
                evidence.oracleRadiusContacts = NativeContacts(feet, .305f);
                return evidence;
            }

            private List<string> NativeContacts(Vector3 feet, float radius)
            {
                report.diagnosticNativeQueries++;
                int count = Physics.OverlapCapsuleNonAlloc(feet + Vector3.up * .31f,
                    feet + Vector3.up * 1.49f, radius, hits, ~0, QueryTriggerInteraction.Ignore);
                Require(count < hits.Length, "DIAGNOSTIC_NATIVE_QUERY_BUFFER_SATURATED");
                var contacts = new List<string>();
                for (int i = 0; i < count; i++)
                    if (hits[i] != null)
                        contacts.Add((nativeObstacles.Contains(hits[i]) ? "indexed:" : "other:") + PathOf(hits[i].transform));
                contacts.Sort(StringComparer.Ordinal);
                return contacts;
            }

            public void Dispose()
            {
                if (obstacles != null && originalEnabled != null)
                    for (int i = 0; i < obstacles.Length; i++)
                        if (obstacles[i] != null) obstacles[i].enabled = originalEnabled[i];
                if (root != null) Object.DestroyImmediate(root);
                Physics.SyncTransforms();
            }
        }

        public static void RunBatch()
        {
            // A mistaken invocation must never close an interactive editor.
            if (!Application.isBatchMode) throw new InvalidOperationException("BATCH_EDITOR_REQUIRED");
            var report = new Report { unity = Application.unityVersion, scene = ScenePath,
                sourceRevision = Environment.GetEnvironmentVariable("AARIS_QA_SOURCE_REVISION") ?? "unspecified",
                createdUtc = DateTime.UtcNow.ToString("O"),
                scope = "Saved native island; production hidden virtual brain and architectural supported movement in synchronous Edit Mode. " +
                    "Native capsule samples every <=.12m check restored saved indexed cover, with 5mm radial contact tolerance. " +
                    "Every actual endpoint is checked. Only architectural dormant-walk interiors may use the identical production support-substep replay, " +
                    "requiring <=1mm endpoint/XZ agreement; replay mismatch retains the original chord. Raw chord contacts remain diagnostic. " +
                    "Oracle replay runs after both simulations and may touch isolated query/pin bookkeeping, never measured bot behavior. " +
                    "Curved vault intervals receive endpoint checks only; use the separate native vault fixture for swept arcs. " +
                    "Patrol arrivals are observational: real terrain/adjacent buildings can make an order unreachable. " +
                    "CPU timings exclude oracle/setup and are Editor host measurements, not Android FPS, live scheduler, controller, rendering or art acceptance." };
            string folder = Path.GetFullPath(Environment.GetEnvironmentVariable("AARIS_ISLAND_QA_OUT") ??
                Path.Combine(Path.GetTempPath(), "aaris-island-patrol-qa"));
            SceneSetup[] originalScenes = null;
            var random = UnityEngine.Random.state;
            Fixture fixture = null;
            try
            {
                Require(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode &&
                    !EditorApplication.isCompiling, "ISOLATED_IDLE_BATCH_EDITOR_REQUIRED");
                Require(Environment.GetEnvironmentVariable("AARIS_ISLAND_PATROL_QA_ISOLATED") == "1", "EXPLICIT_DISPOSABLE_PROJECT_REQUIRED");
                Require(report.sourceRevision.Length == 40 && IsHex(report.sourceRevision), "EXACT_40_HEX_SOURCE_REVISION_REQUIRED");
                for (int i = 0; i < SceneManager.sceneCount; i++)
                    Require(!SceneManager.GetSceneAt(i).isDirty, "UNSAVED_SCENE_REQUIRES_PRESERVATION");
                Require(File.Exists(ScenePath), "NATIVE_SCENE_MISSING");
                report.sceneSha256 = FileHash(ScenePath);
                report.fixtureSha256 = FileHash("Assets/AarisWorld/Editor/AarisIslandPatrolQA.cs");
                // Revision is supplied by the runner; the source digest also
                // identifies a candidate overlaid before its final commit.
                string[] sources = Directory.GetFiles("Assets/AarisWorld/Scripts", "*.cs", SearchOption.AllDirectories);
                Array.Sort(sources, StringComparer.Ordinal);
                var manifest = new StringBuilder();
                foreach (string source in sources) manifest.Append(source.Replace('\\', '/')).Append('\t').Append(FileHash(source)).Append('\n');
                using (var sha = SHA256.Create()) report.runtimeSourceSha256 = Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(manifest.ToString())));
                originalScenes = EditorSceneManager.GetSceneManagerSetup();
                fixture = new Fixture(report);
                Scene scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
                fixture.Prepare(scene);
                fixture.RunMode(false); fixture.RunMode(true); fixture.VerifyTraces();
                Require(report.cornerPlans > 0 && report.cornerChecks * Intervals.Length == report.patrolCases,
                    "NATIVE_PATROL_CORNER_COVERAGE_MISSING");
                Require(report.authoredCases > 0 && report.patrolCases > 0, "NO_EXECUTED_NATIVE_ROUTE_CASES");
                report.safetyPassed = report.collisionSamples == 0 && report.speedViolations == 0 && report.nativeQueryOverflow == 0;
                report.allAuthoredRoutesArrived = report.authoredBlocked == 0;
                report.status = report.safetyPassed && report.allAuthoredRoutesArrived ? "PASS" : "FAIL";
                report.reason = "Patrol " + report.patrolArrived + "/" + report.patrolCases + "; authored " +
                    report.authoredArrived + "/" + report.authoredCases + "; collision samples " + report.collisionSamples +
                    "; speed violations " + report.speedViolations + ". Unresolved patrols remain visible in individual results.";
            }
            catch (Exception exception)
            { report.status = "FAIL"; report.reason = exception.GetBaseException().ToString(); }
            finally
            {
                try { fixture?.Dispose(); }
                catch (Exception exception) { report.status = "FAIL"; report.reason += "\nCLEANUP: " + exception.GetBaseException(); }
                UnityEngine.Random.state = random;
                try
                {
                    if (originalScenes != null)
                    {
                        bool hasSavedScene = false;
                        foreach (SceneSetup setup in originalScenes) if (!string.IsNullOrEmpty(setup.path)) hasSavedScene = true;
                        if (hasSavedScene) EditorSceneManager.RestoreSceneManagerSetup(originalScenes);
                        else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                    }
                }
                catch (Exception exception) { report.status = "FAIL"; report.reason += "\nRESTORE: " + exception.GetBaseException(); }
                if (fixture != null)
                {
                    report.totalSeconds = fixture.clock.Elapsed.TotalSeconds;
                    fixture.tickMicroseconds.Sort(); report.brainTurns = fixture.tickMicroseconds.Count;
                    if (report.brainTurns > 0)
                    {
                        report.meanBrainMicroseconds = report.brainMilliseconds * 1000.0 / report.brainTurns;
                        report.p95BrainMicroseconds = fixture.tickMicroseconds[Math.Min(report.brainTurns - 1, (int)Math.Ceiling(report.brainTurns * .95) - 1)];
                        report.maxBrainMicroseconds = fixture.tickMicroseconds[report.brainTurns - 1];
                    }
                }
            }
            try
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "report.json"), JsonUtility.ToJson(report, true));
                File.WriteAllText(Path.Combine(folder, "summary.txt"), report.status + "\n" + report.reason + "\n" + report.scope +
                    "\nsource=" + report.sourceRevision + "\nruntimeSourceSha256=" + report.runtimeSourceSha256 +
                    "\nfixtureSha256=" + report.fixtureSha256 + "\nsceneSha256=" + report.sceneSha256 + "\n");
            }
            catch (Exception exception) { report.status = "FAIL"; report.reason += "\nWRITE_REPORT: " + exception; }
            Debug.Log("ISLAND_PATROL_QA_" + report.status + " " + folder + " " + report.reason);
            EditorApplication.Exit(report.status == "PASS" ? 0 : 1);
        }

        private static List<T> Components<T>(Scene scene) where T : Component
        {
            var result = new List<T>();
            foreach (GameObject root in scene.GetRootGameObjects()) result.AddRange(root.GetComponentsInChildren<T>(true));
            return result;
        }

        private static int BoundedEnvironmentInt(string name, int fallback, int min, int max)
        {
            string text = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrEmpty(text)) return fallback;
            Require(int.TryParse(text, out int value) && value >= min && value <= max, "INVALID_BOUNDED_SETTING_" + name);
            return value;
        }

        private static bool IsHex(string value)
        {
            foreach (char c in value) if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f' || c >= 'A' && c <= 'F')) return false;
            return true;
        }
        private static string FileHash(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path)) return Hex(sha.ComputeHash(stream));
        }
        private static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        private static bool Finite(Vector3 value) => !(float.IsNaN(value.x) || float.IsNaN(value.y) || float.IsNaN(value.z) ||
            float.IsInfinity(value.x) || float.IsInfinity(value.y) || float.IsInfinity(value.z));
        private static float Horizontal(Vector3 value) => Mathf.Sqrt(value.x * value.x + value.z * value.z);
        private static string PathOf(Transform transform)
        {
            string result = transform.name;
            while (transform.parent != null) { transform = transform.parent; result = transform.name + "/" + result; }
            return result;
        }
        private static FieldInfo Field(object target, string name) => target.GetType().GetField(name, Hidden) ??
            throw new MissingFieldException(target.GetType().Name, name);
        private static void Set(object target, string name, object value) => Field(target, name).SetValue(target, value);
        private static T Get<T>(object target, string name) => (T)Field(target, name).GetValue(target);
        private static object Call(object target, string name, params object[] args) =>
            (target.GetType().GetMethod(name, Hidden) ?? throw new MissingMethodException(target.GetType().Name, name)).Invoke(target, args);
        private static T Bind<T>(object target, string name) where T : Delegate =>
            (T)Delegate.CreateDelegate(typeof(T), target, target.GetType().GetMethod(name, Hidden) ??
                throw new MissingMethodException(target.GetType().Name, name));
        private static void Require(bool valid, string reason) { if (!valid) throw new InvalidOperationException(reason); }
    }
}
#endif
