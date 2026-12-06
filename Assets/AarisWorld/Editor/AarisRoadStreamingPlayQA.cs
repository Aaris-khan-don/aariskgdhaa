#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using Unity.Profiling;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Dedicated batch Editor only. One setup placement; all sampled foot/drive
    // travel uses the existing motor input APIs. No scene or asset is saved.
    [InitializeOnLoad]
    public static class AarisRoadStreamingPlayQA
    {
        private const string Session = "AarisRoadStreamingPlayQA";
        private const string World = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        private const int Capacity = 30000;
        // Explicit short CPU attribution run; the default full road QA is unchanged.
        private static readonly bool FootOnlyCpuTrace =
            Environment.GetEnvironmentVariable("AARIS_ROAD_CPU_FOOT_ONLY") == "1";
        private const int FootCpuFrameLimit = 3500;
        private static int footCpuStartFrame = -1;
        private static int activeTurnCorner = -1;
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly string Output = Path.Combine(Path.GetTempPath(), "aaris-road-streaming-play-qa");
        private static readonly string[] MarkerNames = { "Aaris.Streaming.ActivateVisual", "Aaris.Streaming.RetireVisual", "Aaris.Streaming.VehicleBuild", "Aaris.Streaming.VehicleReuse" };
        private static readonly FieldInfo RootField = typeof(AarisChunkVisualStage).GetField("visualRoots", Private);
        private static readonly List<GameObject> sceneRoots = new List<GameObject>(128);
        private static readonly List<AarisChunkVisualStage> sceneStages = new List<AarisChunkVisualStage>(16);
        private static readonly GameObject[][] groups = new GameObject[32][];
        private static readonly int[] groupScenes = new int[32];
        private static readonly HashSet<string> observedScenePaths = new HashSet<string>(32, StringComparer.Ordinal);
        private static readonly HashSet<string> observedRootKeys = new HashSet<string>(128, StringComparer.Ordinal);
        private static ProfilerRecorder main, gc, draws, setPass;
        private static ProfilerRecorder[] markers;
        private static Sample[] samples;
        private static int count, stage, lastFrame, waypoint, spawned, authoredRoots, authoredScenes, loadedEvents, unloadedEvents;
        private static float startTime, stageStart, driveStart, oldScale, oldFixed, duration, lookSensitivity;
        private static float walked, driven, maxSpeed, maximumStep, bestProgress, lastProgressAt;
        private static Vector3 lastPosition, driveOrigin, approachTarget;
        private static AarisThirdPersonPlayer player;
        private static AarisOfflineBRDirector director;
        private static AarisOfflineHealth health;
        private static AarisVehicleWorld world;
        private static AarisVehicleSession session;
        private static AarisVehicleMotor car;
        private static Terrain[] terrains;
        private static Vector3[] terrainOrigins, terrainSizes, route;
        private static float[] routeDistance;
        private static string firstError;
        private static bool capturing, initialized;

        [Serializable] private sealed class Road { public string name; public float width; public Vector3[] points; }
        [Serializable] private sealed class RoadFile { public Road[] roads; }
        [Serializable] private sealed class HubSpawn
        {
            public string name, district;
            public float[] position_m, exit_world_xz_m;
        }
        [Serializable] private sealed class HubLayout { public HubSpawn[] vehicle_spawns; }
        private static Road[] authoredRoads;
        private static HubSpawn[] authoredSpawns;
        private static readonly string RequestedVehiclePoint =
            (Environment.GetEnvironmentVariable("AARIS_ROAD_VEHICLE_POINT") ?? "").Trim();
        private static readonly string RequestedVehicleDistrict =
            (Environment.GetEnvironmentVariable("AARIS_ROAD_DISTRICT") ?? "").Trim();
        private static readonly bool HasVehicleFilter = !string.IsNullOrEmpty(RequestedVehiclePoint) ||
            !string.IsNullOrEmpty(RequestedVehicleDistrict);
        private static readonly List<object> filteredVehiclePlans = new List<object>(8);
        private static FieldInfo filteredVisibleField;
        private static float nextFilteredVehicleQuery;
        private static float minimumRoadHalfWidth = float.PositiveInfinity;
        private static float nextObstacleQuery, laneOffset, desiredLaneOffset, obstacleSpeedLimit = 13f;
        private static BoxCollider drivenShell;
        private static float drivenHalfWidth, drivenHalfLength;
        private static FieldInfo obstacleVisibleField;
        private static RoadObstacle[] roadObstacles;
        private sealed class RoadObstacle
        {
            public object plan;
            public string pointId, vehicleId;
            public AarisVehicleMotor motor;
            public BoxCollider shell;
            public bool observed, passed;
            public Vector3 firstPosition, firstSize, firstForward;
            public float progress, lateral, halfAcross, halfAlong;
            public float firstDriverProgress, passedDriverProgress, chosenOffset;
            public float minimumPassingGap = float.PositiveInfinity, maximumRoadExtent;
        }
        private struct Sample
        {
            public int frame, phase, residentScenes, residentRoots, activeRoots, activeTerrains, terrainIndex;
            public long mainNs, gcBytes, drawCalls, setPassCalls, activateNs, retireNs, buildNs, reuseNs;
            public float elapsed, deltaMs, x, y, z, speed, distance, progress;
        }

        static AarisRoadStreamingPlayQA()
        {
            EditorApplication.update += Tick;
            SceneManager.sceneLoaded += Loaded;
            SceneManager.sceneUnloaded += Unloaded;
            Application.logMessageReceived += Log;
        }

        [MenuItem("Aaris/CI/Trace continuous road driving and detail streaming")]
        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new InvalidOperationException("DEDICATED_IDLE_BATCH_EDITOR_REQUIRED");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("UNSAVED_SCENE");
            if (FootOnlyCpuTrace && string.IsNullOrWhiteSpace(
                    Environment.GetEnvironmentVariable("AARIS_CPU_TRACE_DIR")))
                throw new InvalidOperationException("FOOT_CPU_TRACE_REQUIRES_AARIS_CPU_TRACE_DIR");
            if (!string.IsNullOrEmpty(RequestedVehiclePoint) && !string.IsNullOrEmpty(RequestedVehicleDistrict))
                throw new InvalidOperationException("USE_ONE_ROAD_VEHICLE_FILTER");
            if (HasVehicleFilter && FootOnlyCpuTrace)
                throw new InvalidOperationException("ROAD_VEHICLE_FILTER_REQUIRES_DRIVING_MODE");
            Directory.CreateDirectory(Output);
            File.WriteAllText(Path.Combine(Output, "result.txt"), "RUNNING\nUNITY=" + Application.unityVersion +
                "\nSCOPE=Saved-world Linux Editor, production player/vehicle input; not Android GPU or handset frame pacing.\n");
            if (FootOnlyCpuTrace)
                Note("MODE=FOOT_ONLY_CPU_TRACE; 15-second physical walk; no vehicle approach/drive; 3 setup/calibration frames excluded from road samples; frame limit=" + FootCpuFrameLimit);
            SessionState.SetBool(Session, false);
            SessionState.EraseString(Session + "ObservedError");
            SessionState.EraseString(Session + "FinishReason");
            SessionState.SetBool(Session + "Start", true);
            SessionState.SetBool(Session + "Finish", false);
            SessionState.SetFloat(Session + "Deadline", (float)EditorApplication.timeSinceStartup + 660f);
            SessionState.SetFloat(Session + "Scale", Time.timeScale);
            SessionState.SetFloat(Session + "Fixed", Time.fixedDeltaTime);
        }

        private static object Read(object owner, string field) => owner.GetType().GetField(field, Private).GetValue(owner);
        private static void Note(string text) => File.AppendAllText(Path.Combine(Output, "result.txt"), text + "\n");
        private static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static void Log(string text, string stack, LogType kind)
        {
            if (!SessionState.GetBool(Session, false) || firstError != null ||
                kind != LogType.Error && kind != LogType.Exception && kind != LogType.Assert) return;
            firstError = text;
            // Preserve an observed error through the Play Mode exit domain
            // reload, including errors raised while finalizing native evidence.
            SessionState.SetString(Session + "ObservedError", text);
        }

        private static void Tick()
        {
            if (SessionState.GetBool(Session + "Finish", false))
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                // Keep the error latch active through Play Mode teardown and
                // restoration, then emit the single canonical terminal result.
                Time.timeScale = SessionState.GetFloat(Session + "Scale", 1f);
                Time.fixedDeltaTime = SessionState.GetFloat(Session + "Fixed", .02f);
                string observedError = SessionState.GetString(Session + "ObservedError", "");
                bool success = SessionState.GetInt(Session + "Exit", 1) == 0 &&
                    string.IsNullOrEmpty(observedError);
                string reason = SessionState.GetString(Session + "FinishReason", "MISSING_PROVISIONAL_REASON");
                if (!string.IsNullOrEmpty(observedError))
                    reason += " OBSERVED_UNITY_ERROR " + observedError;
                Note("RESULT=" + (success ? "PASS" : "FAIL") + "\nREASON=" + reason);
                SessionState.SetBool(Session + "Finish", false);
                SessionState.SetBool(Session, false);
                EditorApplication.Exit(success ? 0 : 1);
                return;
            }
            if (SessionState.GetBool(Session + "Start", false))
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isUpdating || EditorApplication.isCompiling) return;
                SessionState.SetBool(Session + "Start", false);
                EditorSceneManager.OpenScene(World, OpenSceneMode.Single);
                SessionState.SetBool(Session, true);
                EditorApplication.isPlaying = true;
                return;
            }
            if (!SessionState.GetBool(Session, false)) return;
            if (EditorApplication.timeSinceStartup > SessionState.GetFloat(Session + "Deadline", float.MaxValue))
            { Finish(false, "TIMEOUT stage=" + stage); return; }
            if (!EditorApplication.isPlaying || Time.frameCount < 8 || lastFrame == Time.frameCount) return;
            lastFrame = Time.frameCount;
            try
            {
                if (firstError != null) throw new InvalidOperationException("RUNTIME_ERROR " + firstError);
                if (!initialized) { Setup(); return; }
                if (health.IsDead) throw new InvalidOperationException("PLAYER_DIED");
                if (health.CurrentHealth < 130f) health.RestoreHealth(150f);
                if (stage == 0) { WaitForPopulation(); return; }
                if (FootOnlyCpuTrace && footCpuStartFrame >= 0)
                {
                    Need(Time.frameCount - footCpuStartFrame < FootCpuFrameLimit,
                        "FOOT_CPU_TRACE_FRAME_LIMIT_BEFORE_WALK_COMPLETED");
                    if (!capturing)
                    {
                        // Begin writes metadata; CPU trace calibration runs two
                        // frames later. Keep both outside the road sample window.
                        if (Time.frameCount <= footCpuStartFrame + 2) return;
                        startTime = stageStart = Time.unscaledTime;
                        lastPosition = player.transform.position;
                        AarisCpuFrameTrace.MarkPhase("road-foot");
                        capturing = true;
                        return;
                    }
                }
                if (capturing) Capture();
                if (stage == 1) WalkRoad();
                else if (stage == 2) ApproachAndEnter();
                else if (stage == 3) DriveRoad();
            }
            catch (Exception error) { Finish(false, error.GetBaseException().ToString()); }
        }

        private static void Setup()
        {
            player = Object.FindFirstObjectByType<AarisThirdPersonPlayer>();
            director = Object.FindFirstObjectByType<AarisOfflineBRDirector>();
            world = Object.FindFirstObjectByType<AarisVehicleWorld>();
            if (player == null || director == null || world == null) return;
            var drop = player.GetComponent<AarisOfflineDrop>();
            if (drop == null || !(bool)Read(drop, "planeReady")) return;
            if (!drop.HasLanded)
            {
                drop.OnAction();
                typeof(AarisOfflineDrop).GetMethod("Land", Private).Invoke(drop, null);
            }
            health = player.GetComponent<AarisOfflineHealth>();
            session = player.GetComponent<AarisVehicleSession>();
            Need(health != null && session != null && drop.HasLanded, "WORLD_PLAYER_SETUP");
            LoadRoads();
            // This is the sole fixture placement. No pose writes occur during
            // the captured walk, approach or production-wheel driving phases.
            var capsule = player.GetComponent<CharacterController>();
            capsule.enabled = false;
            Vector3 seed = route[4];
            terrains = Object.FindObjectsByType<Terrain>(FindObjectsSortMode.None);
            terrainOrigins = new Vector3[terrains.Length]; terrainSizes = new Vector3[terrains.Length];
            for (int i = 0; i < terrains.Length; i++)
            {
                terrainOrigins[i] = terrains[i].transform.position;
                terrainSizes[i] = terrains[i].terrainData.size;
                Vector3 origin = terrainOrigins[i], size = terrainSizes[i];
                if (seed.x >= origin.x && seed.z >= origin.z && seed.x <= origin.x + size.x && seed.z <= origin.z + size.z)
                    seed.y = terrains[i].SampleHeight(seed) + origin.y;
            }
            player.transform.position = seed + Vector3.up * .25f;
            capsule.enabled = true;
            Vector3 heading = route[5] - route[4];
            typeof(AarisThirdPersonPlayer).GetField("yaw", Private).SetValue(player, Mathf.Atan2(heading.x, heading.z) * Mathf.Rad2Deg);
            lookSensitivity = (float)Read(player, "lookSensitivity");
            player.SetEditorLocomotionQAInput(Vector2.zero);
            var colliders = Object.FindFirstObjectByType<AarisNearbyColliders>();
            if (colliders != null) colliders.RefreshNow();
            Physics.SyncTransforms();
            InventoryAuthoredRoots();
            for (int i = 0; i < SceneManager.sceneCount; i++) CacheScene(SceneManager.GetSceneAt(i));
            samples = new Sample[Capacity];
            markers = new ProfilerRecorder[MarkerNames.Length];
            oldScale = Time.timeScale; oldFixed = Time.fixedDeltaTime;
            duration = 180f;
            if (float.TryParse(Environment.GetEnvironmentVariable("AARIS_ROAD_TRACE_SECONDS"), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out float requested) && Finite(requested)) duration = Mathf.Clamp(requested, 45f, 360f);
            Time.timeScale = 8f; Time.fixedDeltaTime = oldFixed * 8f;
            waypoint = 5; initialized = true; stage = 0;
            Note("SETUP one placement=" + player.transform.position + " authored_roads=5 route_metres=" + routeDistance[routeDistance.Length - 1].ToString("F2", CultureInfo.InvariantCulture) +
                " authored_detail_scenes=" + authoredScenes + " authored_detail_roots=" + authoredRoots + " terrain_tiles=" + terrains.Length);
            Note("SETUP spawn clock=8x; captured movement/physics clock=1x; health restored only when below130; opponents remain live.");
        }

        private static void LoadRoads()
        {
            string json = File.ReadAllText("Docs/MAP_LAYOUT.json");
            int begin = json.IndexOf('[', json.IndexOf("\"roads\"", StringComparison.Ordinal));
            int depth = 0, end = begin;
            bool quoted = false, escaped = false;
            for (; end < json.Length; end++)
            {
                char c = json[end];
                if (quoted) { if (escaped) escaped = false; else if (c == '\\') escaped = true; else if (c == '"') quoted = false; continue; }
                if (c == '"') { quoted = true; continue; }
                if (c == '[') depth++;
                if (c == ']' && --depth == 0) { end++; break; }
            }
            string roads = json.Substring(begin, end - begin);
            roads = Regex.Replace(roads, @"\[\s*([-+0-9.eE]+)\s*,\s*([-+0-9.eE]+)\s*,\s*([-+0-9.eE]+)\s*\]", "{\"x\":$1,\"y\":$2,\"z\":$3}");
            RoadFile file = JsonUtility.FromJson<RoadFile>("{\"roads\":" + roads + "}");
            authoredRoads = file.roads;
            if (!FootOnlyCpuTrace)
            {
                authoredSpawns = JsonUtility.FromJson<HubLayout>(json).vehicle_spawns;
                Need(authoredSpawns != null && authoredSpawns.Length > 0, "AUTHORED_HUB_EXIT_MANIFEST_MISSING");
            }
            string[] names = { "ClockTowerTown__FreightDistrict", "FreightDistrict__SouthernAirfield", "SouthernAirfield__ValleySettlement", "ValleySettlement__ForestLookout", "ForestLookout__LakesideHamlet" };
            var points = new List<Vector3>(512);
            foreach (string name in names)
            {
                Road found = Array.Find(file.roads, item => item.name == name);
                Need(found != null && found.points != null && found.points.Length > 1, "ROAD_MANIFEST_MISSING " + name);
                Need(Finite(found.width) && found.width > 0f, "ROAD_WIDTH_MISSING " + name);
                minimumRoadHalfWidth = Mathf.Min(minimumRoadHalfWidth, found.width * .5f);
                foreach (Vector3 point in found.points)
                    if (points.Count == 0 || (point - points[points.Count - 1]).sqrMagnitude > .01f) points.Add(point);
            }
            route = points.ToArray(); routeDistance = new float[route.Length];
            for (int i = 1; i < route.Length; i++) routeDistance[i] = routeDistance[i - 1] + Vector2.Distance(new Vector2(route[i].x, route[i].z), new Vector2(route[i - 1].x, route[i - 1].z));
        }

        private static void InventoryAuthoredRoots()
        {
            var streamer = Object.FindFirstObjectByType<AarisAdditiveChunkStreamer>();
            Need(streamer != null, "SAVED_CHUNK_STREAMER_MISSING");
            var chunks = (AarisAdditiveChunkStreamer.Chunk[])Read(streamer, "chunks");
            foreach (var chunk in chunks)
            {
                string text = File.ReadAllText(chunk.scenePath);
                Match block = Regex.Match(text, @"(?m)^  visualRoots:\r?\n((?:  - \{fileID: [^\r\n]+\}\r?\n)+)");
                Need(block.Success, "CHUNK_VISUAL_ROOTS_NOT_SERIALIZED " + chunk.scenePath);
                authoredRoots += Regex.Matches(block.Groups[1].Value, "fileID:").Count;
                authoredScenes++;
            }
            Need(authoredRoots > 0, "NO_AUTHORED_DETAIL_ROOTS");
        }

        private static void Loaded(Scene scene, LoadSceneMode mode)
        { if (SessionState.GetBool(Session, false)) { loadedEvents++; CacheScene(scene); } }
        private static void Unloaded(Scene scene)
        {
            if (!SessionState.GetBool(Session, false)) return;
            unloadedEvents++;
            for (int i = 0; i < groupScenes.Length; i++) if (groupScenes[i] == scene.handle) { groupScenes[i] = 0; groups[i] = null; }
        }
        private static void CacheScene(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded) return;
            int slot = -1;
            for (int i = 0; i < groupScenes.Length; i++)
            { if (groupScenes[i] == scene.handle) return; if (slot < 0 && groupScenes[i] == 0) slot = i; }
            if (slot < 0) return;
            sceneRoots.Clear(); scene.GetRootGameObjects(sceneRoots);
            foreach (GameObject root in sceneRoots)
            {
                sceneStages.Clear(); root.GetComponentsInChildren(true, sceneStages);
                foreach (var item in sceneStages)
                {
                    GameObject[] roots = (GameObject[])RootField.GetValue(item);
                    groups[slot] = roots; groupScenes[slot] = scene.handle;
                    // Names/path bookkeeping runs on the actual scene-load
                    // event, never every sampled frame. Its cost is disclosed.
                    observedScenePaths.Add(scene.path);
                    foreach (var visual in roots) if (visual != null) observedRootKeys.Add(scene.path + "/" + visual.name);
                    return;
                }
            }
        }

        private static void CacheRequestedVehiclePlans()
        {
            if (!HasVehicleFilter) return;
            filteredVehiclePlans.Clear();
            var plans = Read(world, "plans") as System.Collections.IList;
            Need(plans != null, "ROAD_VEHICLE_PLANS_UNAVAILABLE");
            var actual = new List<string>(plans.Count);
            foreach (object plan in plans)
            {
                Type planType = plan.GetType();
                object point = planType.GetField("point").GetValue(plan);
                Type pointType = point.GetType();
                string id = (string)pointType.GetField("id").GetValue(point);
                string kind = (string)pointType.GetField("kind").GetValue(point);
                string district = (string)pointType.GetField("district").GetValue(point);
                actual.Add(id + "(" + kind + "," + district + ")");
                bool selected = !string.IsNullOrEmpty(RequestedVehiclePoint)
                    ? id == RequestedVehiclePoint
                    : kind == "hub" && district == RequestedVehicleDistrict;
                if (!selected) continue;
                filteredVehiclePlans.Add(plan);
                filteredVisibleField = planType.GetField("visible");
            }
            string description = " point=" + RequestedVehiclePoint +
                " district=" + RequestedVehicleDistrict +
                " matched=" + filteredVehiclePlans.Count +
                " actualPlannedIds=" + string.Join(",", actual);
            Note("ROAD_VEHICLE_FILTER" + description +
                " NOTE=existing randomized plans only; ordinary streaming, support, range and public entry remain authoritative");
            Need(filteredVehiclePlans.Count > 0 && filteredVisibleField != null,
                "REQUESTED_ROAD_VEHICLE_PLAN_NOT_PRESENT" + description);
        }

        private static AarisVehicleMotor RequestedAvailableVehicle(Vector3 origin, float maxDistance)
        {
            AarisVehicleMotor nearest = null;
            float best = maxDistance * maxDistance;
            foreach (object plan in filteredVehiclePlans)
            {
                // Records remain owned by the real world; read their current
                // streamed instance, never force a plan to create or retain one.
                var candidate = filteredVisibleField.GetValue(plan) as AarisVehicleMotor;
                if (candidate == null || !candidate.isActiveAndEnabled || candidate.IsOccupied) continue;
                float distance = (candidate.transform.position - origin).sqrMagnitude;
                if (distance >= best || !candidate.IsSafeToExit) continue;
                best = distance; nearest = candidate;
            }
            return nearest;
        }

        private static void WaitForPopulation()
        {
            if (!(bool)Read(director, "spawnComplete") || !(bool)Read(director, "rivalVisualPrewarmComplete")) return;
            spawned = (int)Read(director, "spawnedRivals"); Need(spawned == 100, "NOT_100_SPAWNED");
            CacheRequestedVehiclePlans();
            if (!FootOnlyCpuTrace) CacheRoadObstacles();
            Time.timeScale = 1f; Time.fixedDeltaTime = oldFixed;
            main = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 1);
            gc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 1);
            draws = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count", 1);
            setPass = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count", 1);
            for (int i = 0; i < markers.Length; i++) markers[i] = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, MarkerNames[i], 1,
                ProfilerRecorderOptions.StartImmediately | ProfilerRecorderOptions.WrapAroundWhenCapacityReached | ProfilerRecorderOptions.SumAllSamplesInFrame);
            startTime = stageStart = Time.unscaledTime; lastPosition = player.transform.position;
            stage = 1;
            if (FootOnlyCpuTrace)
            {
                footCpuStartFrame = Time.frameCount;
                AarisCpuFrameTrace.BeginIfRequested("road-foot-only");
            }
            capturing = !FootOnlyCpuTrace;
        }

        private static void PointFootAt(Vector3 target, float move)
        {
            Vector3 direction = target - player.transform.position; direction.y = 0f;
            Vector3 forward = player.AimCamera.transform.forward; forward.y = 0f;
            float angle = Vector3.SignedAngle(forward, direction, Vector3.up);
            float scale = Mathf.Clamp(720f / Mathf.Max(360f, Screen.height), .75f, 1.5f);
            player.ForwardLookDelta(new Vector2(Mathf.Clamp(angle, -2f, 2f) / Mathf.Max(.001f, lookSensitivity * scale), 0f));
            player.SetEditorLocomotionQAInput(new Vector2(0f, Mathf.Abs(angle) < 55f ? move : 0f));
        }
        private static void WalkRoad()
        {
            Vector3 p = player.transform.position;
            AdvanceWaypoint(p, 5f);
            PointFootAt(route[waypoint], 1f);
            if (Time.unscaledTime - stageStart < 15f) return;
            if (FootOnlyCpuTrace)
            {
                Need(count > 0 && walked > 1f, "FOOT_CPU_TRACE_NO_PHYSICAL_TRAVEL");
                Need(maximumStep < 5f, "DISCONTINUOUS_MOVEMENT_OBSERVED");
                Finish(true, "FOOT_ONLY_CPU_TRACE_COMPLETE");
                return;
            }
            if (HasVehicleFilter)
            {
                if (Time.unscaledTime < nextFilteredVehicleQuery) return;
                nextFilteredVehicleQuery = Time.unscaledTime + .3f;
                car = RequestedAvailableVehicle(p, 75f);
            }
            else car = world.NearestAvailable(p, 75f);
            if (car == null)
            {
                if (Time.unscaledTime - stageStart > 75f)
                    throw new InvalidOperationException("NO_REACHABLE_STREAMED_VEHICLE point=" +
                        RequestedVehiclePoint + " district=" + RequestedVehicleDistrict);
                return;
            }
            // Approach the side already nearest the player. Always choosing
            // the right side can put the solid chassis between us and the tap.
            Vector3 right = car.transform.position + car.transform.right * 2.25f;
            Vector3 left = car.transform.position - car.transform.right * 2.25f;
            approachTarget = HorizontalDistance(p, left) < HorizontalDistance(p, right) ? left : right;
            stage = 2; stageStart = Time.unscaledTime;
        }
        private static void ApproachAndEnter()
        {
            Need(car != null && car.isActiveAndEnabled, "CAR_RETIRED_DURING_APPROACH");
            Vector3 delta = approachTarget - player.transform.position; delta.y = 0f;
            if (delta.sqrMagnitude > 1.0f) PointFootAt(approachTarget, 1f);
            else
            {
                player.SetEditorLocomotionQAInput(Vector2.zero);
                // The ordinary entry API still owns range, occlusion, grounded
                // wheels and exclusive input/camera handoff checks.
                typeof(AarisVehicleSession).GetField("nearbyCar", Private).SetValue(session, car);
                if (session.TryEnterOrExit())
                {
                    player.ClearEditorLocomotionQAInput();
                    driveStart = Time.unscaledTime; driveOrigin = lastPosition = car.transform.position;
                    lastProgressAt = driveStart; stage = 3;
                    activeTurnCorner = -1;
                    drivenShell = car.GetComponent<BoxCollider>();
                    Need(drivenShell != null, "DRIVEN_BODY_COLLIDER_MISSING");
                    drivenHalfWidth = drivenShell.size.x * Mathf.Abs(car.transform.lossyScale.x) * .5f;
                    drivenHalfLength = drivenShell.size.z * Mathf.Abs(car.transform.lossyScale.z) * .5f;
                    if (TryUseAuthoredHubAccessRoute()) return;
                    int nearest = waypoint; float best = float.MaxValue;
                    for (int i = Mathf.Max(0, waypoint - 12); i < Mathf.Min(route.Length, waypoint + 30); i++)
                    { float d = (route[i] - driveOrigin).sqrMagnitude; if (d < best) { best = d; nearest = i; } }
                    waypoint = Mathf.Min(route.Length - 1, nearest + 1);
                    bestProgress = routeDistance[Mathf.Max(0, waypoint - 1)];
                    return;
                }
            }
            if (Time.unscaledTime - stageStart > 45f) throw new InvalidOperationException("PRODUCTION_VEHICLE_APPROACH_OR_ENTRY_STALLED");
        }
        // A parked hub car belongs to its actual authored bay. Rejoin the
        // external route through the bay's distributor street and gate, not
        // by steering across terrain/buildings toward an unrelated nearest point.
        private static bool TryUseAuthoredHubAccessRoute()
        {
            var plans = Read(world, "plans") as System.Collections.IList;
            Need(plans != null, "VEHICLE_PLANS_UNAVAILABLE_FOR_ROUTE");
            object point = null;
            foreach (object plan in plans)
            {
                Type type = plan.GetType();
                if ((type.GetField("visible").GetValue(plan) as AarisVehicleMotor) != car) continue;
                point = type.GetField("point").GetValue(plan);
                break;
            }
            Need(point != null, "DRIVEN_VEHICLE_HAS_NO_AUTHORED_POINT");
            Type pointType = point.GetType();
            string kind = (string)pointType.GetField("kind").GetValue(point);
            if (kind != "hub") return false; // Existing roadside join remains unchanged.
            string origin = (string)pointType.GetField("origin").GetValue(point);
            string district = (string)pointType.GetField("district").GetValue(point);
            HubSpawn spawn = Array.Find(authoredSpawns, item => item.name == origin);
            Need(spawn != null && spawn.district == district &&
                spawn.position_m != null && spawn.position_m.Length == 3 &&
                spawn.exit_world_xz_m != null && spawn.exit_world_xz_m.Length == 2,
                "HUB_PARKING_EXIT_MISSING " + origin);
            Road street = Array.Find(authoredRoads, item => item.name == district + "_Street");
            Road entry = Array.Find(authoredRoads, item => item.name == district + "_Entry");
            Need(street != null && street.points != null && street.points.Length >= 2 &&
                entry != null && entry.points != null && entry.points.Length >= 2,
                "HUB_AUTHORED_STREET_OR_ENTRY_MISSING " + district);
            // This bounded fixture supports the current straight distributor.
            // A future bent street needs its vertices, not a diagonal shortcut.
            Need(street.points.Length == 2, "HUB_FIXTURE_REQUIRES_STRAIGHT_AUTHORED_STREET");
            Need(street.width > 0f && entry.width > 0f, "HUB_ROAD_WIDTH_MISSING");
            // Conservatively retain the narrowest authored corridor even after
            // leaving the hub. Never invent extra road width for a passing lane.
            minimumRoadHalfWidth = Mathf.Min(minimumRoadHalfWidth, Mathf.Min(street.width, entry.width) * .5f);
            Vector3 exit = new Vector3(spawn.exit_world_xz_m[0],
                spawn.position_m[1], spawn.exit_world_xz_m[1]);
            Need(DistanceToPolylineXZ(exit, street.points) <= .5f,
                "HUB_PARKING_EXIT_NOT_ON_AUTHORED_STREET");

            int joinSegment = -1;
            Vector3 join = Vector3.zero;
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < entry.points.Length - 1; i++)
            {
                Vector3 projected = ProjectSegmentXZ(exit, entry.points[i], entry.points[i + 1]);
                float distance = HorizontalDistance(exit, projected);
                if (distance >= nearest) continue;
                nearest = distance; join = projected; joinSegment = i;
            }
            Need(joinSegment >= 0 && DistanceToPolylineXZ(join, street.points) <= .5f,
                "HUB_ENTRY_DOES_NOT_JOIN_AUTHORED_STREET");
            // The authored Entry is ordered from its external gate inward.
            Vector3 gate = entry.points[0];
            int gateIndex = -1;
            for (int i = 0; i < route.Length; i++)
                if (HorizontalDistance(route[i], gate) <= .25f) { gateIndex = i; break; }
            Need(gateIndex >= 0 && gateIndex < route.Length - 1,
                "HUB_GATE_NOT_ON_SELECTED_CONTINUING_ROAD_ROUTE");

            var joined = new List<Vector3>(route.Length + 32) { driveOrigin };
            AppendAuthoredSegment(joined, exit);
            AppendAuthoredSegment(joined, join);
            for (int i = joinSegment; i >= 0; i--)
                AppendAuthoredSegment(joined, entry.points[i]);
            int prefixPoints = joined.Count;
            for (int i = gateIndex + 1; i < route.Length; i++) joined.Add(route[i]);
            route = joined.ToArray();
            routeDistance = new float[route.Length];
            for (int i = 1; i < route.Length; i++)
                routeDistance[i] = routeDistance[i - 1] + HorizontalDistance(route[i - 1], route[i]);
            waypoint = 1;
            bestProgress = 0f;
            // Waypoint progress no longer inherits the distance already walked.
            // It still includes controller lookahead; actual physical travel
            // retains its separate unchanged distance/continuity gate.
            Note("AUTHORED_HUB_ROUTE origin=" + origin + " district=" + district +
                " originalGateIndex=" + gateIndex + " prefixPoints=" + prefixPoints +
                " prefixMetres=" + F(routeDistance[prefixPoints - 1]) +
                " totalMetres=" + F(routeDistance[route.Length - 1]) +
                " route=parking-exit,authored-street,authored-entry,external-road" +
                " NOTE=one-time QA route construction; original motor controls and physical pass thresholds unchanged");
            return true;
        }

        private static float HorizontalDistance(Vector3 a, Vector3 b) =>
            Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));

        private static Vector3 ProjectSegmentXZ(Vector3 point, Vector3 a, Vector3 b)
        {
            Vector2 direction = new Vector2(b.x - a.x, b.z - a.z);
            float length = direction.sqrMagnitude;
            float t = length > .000001f ? Mathf.Clamp01(Vector2.Dot(
                new Vector2(point.x - a.x, point.z - a.z), direction) / length) : 0f;
            return Vector3.Lerp(a, b, t);
        }

        private static float DistanceToPolylineXZ(Vector3 point, Vector3[] points)
        {
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < points.Length - 1; i++)
                nearest = Mathf.Min(nearest,
                    HorizontalDistance(point, ProjectSegmentXZ(point, points[i], points[i + 1])));
            return nearest;
        }

        private static void AppendAuthoredSegment(List<Vector3> points, Vector3 end)
        {
            Vector3 start = points[points.Count - 1];
            float distance = HorizontalDistance(start, end);
            if (distance < .01f) return;
            // The manifest's straight hub segments have only endpoints. Match
            // the external road's ~8m spacing to expose intermediate targets
            // instead of aiming directly at a far gate. Lookahead can still
            // cut corners; native physical route adherence must be measured.
            int steps = Mathf.Max(1, Mathf.CeilToInt(distance / 8f));
            for (int i = 1; i <= steps; i++) points.Add(Vector3.Lerp(start, end, (float)i / steps));
        }

        private static void AdvanceWaypoint(Vector3 position, float radius)
        {
            while (waypoint < route.Length - 1)
            {
                Vector3 delta = route[waypoint] - position; delta.y = 0f;
                if (delta.sqrMagnitude > radius * radius) break;
                waypoint++;
            }
        }
        // QA-only speed planning; retain one bend across waypoint skips until
        // the actual car has reached and aligned with its outgoing segment.
        private static float AnticipatedTurnSpeed(Vector3 position, Vector3 heading)
        {
            float limit = 13f;
            int first = Mathf.Max(1, waypoint - 2), last = Mathf.Min(route.Length - 2, waypoint + 4);
            int held = activeTurnCorner;
            for (int scan = -1; scan <= last - first; scan++)
            {
                int i = scan < 0 ? held : first + scan;
                if (i < 1 || i >= route.Length - 1 || (scan >= 0 && i == held)) continue;
                Vector3 incoming = route[i] - route[i - 1], outgoing = route[i + 1] - route[i];
                incoming.y = outgoing.y = 0f;
                if (incoming.sqrMagnitude < .01f || outgoing.sqrMagnitude < .01f) continue;
                float bend = Vector3.Angle(incoming, outgoing);
                if (bend < 45f) continue;
                Vector3 fromCorner = position - route[i]; fromCorner.y = 0f;
                bool passed = i < waypoint;
                float along = Vector3.Dot(fromCorner, outgoing.normalized);
                if (passed && along > 4f && fromCorner.sqrMagnitude - along * along < 9f &&
                    Vector3.Angle(heading, outgoing) < 30f)
                { if (activeTurnCorner == i) activeTurnCorner = -1; continue; }
                if (activeTurnCorner < 0) activeTurnCorner = i;
                float turnSpeed = Mathf.Lerp(8f, 4f, Mathf.InverseLerp(45f, 90f, bend));
                float remaining = passed ? 0f : Mathf.Max(0f, fromCorner.magnitude - 14f);
                limit = Mathf.Min(limit, Mathf.Sqrt(turnSpeed * turnSpeed + 4f * remaining));
            }
            return limit;
        }

        // These are read-only handles to the real world's randomized plans.
        // Streaming still owns every instance; the QA driver cannot create,
        // retain, move, resize or remove a parked obstacle.
        private static void CacheRoadObstacles()
        {
            var plans = Read(world, "plans") as System.Collections.IList;
            Need(plans != null && plans.Count > 0, "ROAD_OBSTACLE_PLANS_MISSING");
            roadObstacles = new RoadObstacle[plans.Count];
            for (int i = 0; i < plans.Count; i++)
            {
                object plan = plans[i];
                Type type = plan.GetType();
                obstacleVisibleField = type.GetField("visible");
                object point = type.GetField("point").GetValue(plan);
                roadObstacles[i] = new RoadObstacle { plan = plan,
                    pointId = (string)point.GetType().GetField("id").GetValue(point) };
            }
            Need(obstacleVisibleField != null, "ROAD_OBSTACLE_VISIBLE_FIELD_MISSING");
        }

        private static int ProjectNearbyRoad(Vector3 position, out float progress,
            out float lateral, out Vector3 tangent)
        {
            int nearest = Mathf.Clamp(waypoint - 1, 0, route.Length - 2);
            Vector3 projection = route[nearest];
            float best = float.PositiveInfinity;
            for (int i = Mathf.Max(0, waypoint - 5); i < Mathf.Min(route.Length - 1, waypoint + 9); i++)
            {
                Vector3 candidate = ProjectSegmentXZ(position, route[i], route[i + 1]);
                float distance = HorizontalDistance(position, candidate);
                if (distance >= best) continue;
                best = distance; nearest = i; projection = candidate;
            }
            tangent = route[nearest + 1] - route[nearest]; tangent.y = 0f; tangent.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, tangent);
            progress = routeDistance[nearest] + HorizontalDistance(route[nearest], projection);
            lateral = Vector3.Dot(position - projection, right);
            return nearest;
        }

        private static float ProjectedHalfSize(BoxCollider shell, Vector3 axis)
        {
            Vector3 size = shell.size * .5f;
            Transform transform = shell.transform;
            return Mathf.Abs(Vector3.Dot(transform.TransformVector(Vector3.right * size.x), axis)) +
                Mathf.Abs(Vector3.Dot(transform.TransformVector(Vector3.up * size.y), axis)) +
                Mathf.Abs(Vector3.Dot(transform.TransformVector(Vector3.forward * size.z), axis));
        }

        private static Vector3 AvoidParkedVehicles(Vector3 position, Vector3 target)
        {
            if (Time.unscaledTime >= nextObstacleQuery)
            {
                nextObstacleQuery = Time.unscaledTime + .25f;
                Vector3 driverCenter = drivenShell.transform.TransformPoint(drivenShell.center);
                ProjectNearbyRoad(driverCenter, out float driverProgress, out float driverLateral, out Vector3 driverTangent);
                RoadObstacle selected = null;
                float nearestAhead = float.PositiveInfinity;
                desiredLaneOffset = 0f; obstacleSpeedLimit = 13f;
                for (int i = 0; i < roadObstacles.Length; i++)
                {
                    RoadObstacle obstacle = roadObstacles[i];
                    var visible = obstacleVisibleField.GetValue(obstacle.plan) as AarisVehicleMotor;
                    if (visible != obstacle.motor)
                    {
                        obstacle.motor = visible;
                        // One lookup only when a streamed record changes instance.
                        obstacle.shell = visible != null ? visible.GetComponent<BoxCollider>() : null;
                    }
                    if (visible == null || visible == car || !visible.isActiveAndEnabled ||
                        obstacle.shell == null || !obstacle.shell.enabled) continue;
                    Vector3 center = obstacle.shell.transform.TransformPoint(obstacle.shell.center);
                    if (HorizontalDistance(position, center) > 60f) continue;
                    ProjectNearbyRoad(center, out obstacle.progress, out obstacle.lateral, out Vector3 tangent);
                    Vector3 right = Vector3.Cross(Vector3.up, tangent);
                    obstacle.halfAcross = ProjectedHalfSize(obstacle.shell, right);
                    obstacle.halfAlong = ProjectedHalfSize(obstacle.shell, tangent);
                    float ahead = obstacle.progress - driverProgress;
                    float lengthClearance = obstacle.halfAlong + drivenHalfLength;
                    if (obstacle.observed && !obstacle.passed)
                    {
                        if (ahead < -lengthClearance - 8f)
                        { obstacle.passed = true; obstacle.passedDriverProgress = driverProgress; }
                        else
                        {
                            float extent = Mathf.Abs(driverLateral) +
                                ProjectedHalfSize(drivenShell, Vector3.Cross(Vector3.up, driverTangent));
                            obstacle.maximumRoadExtent = Mathf.Max(obstacle.maximumRoadExtent, extent);
                            Need(extent <= minimumRoadHalfWidth + .25f, "ROAD_BYPASS_LEFT_AUTHORED_WIDTH");
                            if (Mathf.Abs(ahead) <= lengthClearance)
                            {
                                float separation = Mathf.Abs(Vector3.Dot(driverCenter - center, right));
                                float gap = separation - obstacle.halfAcross - ProjectedHalfSize(drivenShell, right);
                                obstacle.minimumPassingGap = Mathf.Min(obstacle.minimumPassingGap, gap);
                            }
                        }
                    }
                    // A small tracking allowance detects a car intruding into
                    // the centreline controller's corridor before contact.
                    if (ahead > 45f || ahead < -lengthClearance - 8f ||
                        Mathf.Abs(obstacle.lateral) > obstacle.halfAcross + drivenHalfWidth + .9f) continue;
                    if (ahead >= nearestAhead) continue;
                    nearestAhead = ahead; selected = obstacle;
                }
                if (selected != null)
                {
                    float availableOffset = minimumRoadHalfWidth - drivenHalfWidth - .75f;
                    Need(availableOffset > 0f, "ROAD_TOO_NARROW_FOR_DRIVEN_VEHICLE");
                    // Stay on the clear side through the whole passing manoeuvre,
                    // including the driven vehicle's rear overhang.
                    desiredLaneOffset = selected.observed ? selected.chosenOffset :
                        (selected.lateral <= 0f ? availableOffset : -availableOffset);
                    float plannedGap = Mathf.Abs(desiredLaneOffset - selected.lateral) -
                        selected.halfAcross - drivenHalfWidth;
                    Need(plannedGap >= .55f, "NO_CLEAR_PASSAGE_WITHIN_AUTHORED_ROAD");
                    if (!selected.observed)
                    {
                        selected.observed = true;
                        selected.vehicleId = selected.motor.VehicleId;
                        selected.firstPosition = selected.shell.transform.TransformPoint(selected.shell.center);
                        selected.firstSize = selected.shell.size;
                        selected.firstForward = selected.shell.transform.forward;
                        selected.firstDriverProgress = driverProgress;
                        selected.chosenOffset = desiredLaneOffset;
                    }
                    float remaining = Mathf.Max(0f, nearestAhead - selected.halfAlong - drivenHalfLength - 15f);
                    obstacleSpeedLimit = Mathf.Sqrt(5.5f * 5.5f + 4f * remaining);
                }
            }
            laneOffset = Mathf.MoveTowards(laneOffset, desiredLaneOffset, 1.25f * Time.unscaledDeltaTime);
            Vector3 direction = route[Mathf.Min(route.Length - 1, waypoint + 1)] - route[Mathf.Max(0, waypoint - 1)];
            direction.y = 0f; direction.Normalize();
            return target + Vector3.Cross(Vector3.up, direction) * laneOffset;
        }

        // Serialize only after capture stops: no trace-file IO or diagnostic
        // strings in the driver loop. A spawn-point filter does not pin type.
        private static void WriteRoadVehicleEvidence()
        {
            if (car == null || stage != 3) return;
            var body = car.GetComponent<Rigidbody>();
            var shell = car.GetComponent<BoxCollider>();
            var wheels = (WheelCollider[])Read(car, "wheels");
            Note("ROAD_DRIVEN_VEHICLE id=" + car.VehicleId + " instance=" + car.name +
                " massKg=" + F(body.mass) + " bodyLocalSize=" + shell.size.ToString("R") +
                " bodyLocalCenter=" + shell.center.ToString("R") + " rootScale=" + car.transform.lossyScale.ToString("R") +
                " steeringMassFactor=" + F((float)Read(car, "steeringMassFactor")) +
                " steeringResponseMultiplier=" + F((float)Read(car, "steeringResponseMultiplier")) +
                " NOTE=actual existing randomized plan; spawn-point filter does not fix archetype");
            for (int i = 0; i < wheels.Length; i++)
                Note("ROAD_DRIVEN_WHEEL index=" + i + " localPosition=" + wheels[i].transform.localPosition.ToString("R") +
                    " radius=" + F(wheels[i].radius) + " suspension=" + F(wheels[i].suspensionDistance));
            if (roadObstacles == null) return;
            foreach (RoadObstacle obstacle in roadObstacles)
            {
                if (!obstacle.observed) continue;
                Note("ROAD_OBSTACLE_PASS point=" + obstacle.pointId + " vehicle=" + obstacle.vehicleId +
                    " position=" + obstacle.firstPosition.ToString("R") + " localSize=" + obstacle.firstSize.ToString("R") +
                    " forward=" + obstacle.firstForward.ToString("R") + " chosenOffset=" + F(obstacle.chosenOffset) +
                    " firstDriverProgress=" + F(obstacle.firstDriverProgress) + " passed=" + obstacle.passed +
                    " passedDriverProgress=" + F(obstacle.passedDriverProgress) +
                    " minimumProjectedPassingGap=" + (Finite(obstacle.minimumPassingGap) ? F(obstacle.minimumPassingGap) : "unobserved") +
                    " maximumProjectedRoadExtent=" + F(obstacle.maximumRoadExtent) +
                    " minimumAuthoredRoadHalfWidth=" + F(minimumRoadHalfWidth));
            }
        }

        private static void DriveRoad()
        {
            Need(session.IsDriving && session.DrivenCar == car && car.isActiveAndEnabled, "DRIVING_AUTHORITY_LOST");
            Vector3 position = car.transform.position;
            float speed = car.TotalSpeedMetresPerSecond;
            Need(Finite(position.x) && Finite(position.y) && Finite(position.z) && Finite(speed), "NONFINITE_VEHICLE");
            float lookahead = Mathf.Clamp(5f + speed * .6f, 6f, 14f);
            AdvanceWaypoint(position, lookahead);
            Vector3 target = AvoidParkedVehicles(position, route[waypoint]);
            Vector3 delta = target - position; delta.y = 0f;
            Vector3 heading = car.transform.forward; heading.y = 0f;
            float angle = Vector3.SignedAngle(heading, delta, Vector3.up);
            float targetSpeed = Mathf.Lerp(13f, 4f, Mathf.InverseLerp(8f, 55f, Mathf.Abs(angle)));
            targetSpeed = Mathf.Min(Mathf.Min(targetSpeed, AnticipatedTurnSpeed(position, heading)), obstacleSpeedLimit);
            float steer = Mathf.Clamp(Mathf.Atan2(2.7f * 2f * Mathf.Sin(angle * Mathf.Deg2Rad), Mathf.Max(3f, delta.magnitude)) * Mathf.Rad2Deg / 28f, -1f, 1f);
            if (Mathf.Abs(angle) > 110f && speed < 3f) session.SetSteering(-.45f, -Mathf.Sign(angle));
            else session.SetSteering(speed > targetSpeed + 1.5f ? -.22f : speed < targetSpeed ? .9f : .15f, steer);
            float progress = routeDistance[Mathf.Max(0, waypoint - 1)];
            if (progress > bestProgress + 3f) { bestProgress = progress; lastProgressAt = Time.unscaledTime; }
            if (Time.unscaledTime - lastProgressAt > 30f) throw new InvalidOperationException("PHYSICAL_DRIVE_STALLED_NO_ROAD_PROGRESS");
            if (Time.unscaledTime - driveStart >= duration || waypoint == route.Length - 1 && delta.sqrMagnitude < 16f)
            {
                Need(driven >= Mathf.Min(300f, duration * 3f), "INSUFFICIENT_PHYSICAL_DRIVEN_DISTANCE");
                Need(bestProgress >= 200f, "INSUFFICIENT_AUTHORED_ROAD_PROGRESS");
                Need(maximumStep < 5f, "DISCONTINUOUS_MOVEMENT_OBSERVED");
                Finish(true, "CONTINUOUS_PRODUCTION_MOTOR_TRACE_COMPLETE");
            }
        }

        private static long Value(ProfilerRecorder recorder) => recorder.Valid && recorder.Count > 0 ? recorder.LastValue : -1L;
        private static void Capture()
        {
            Need(count < samples.Length, "TRACE_BUFFER_FULL");
            Vector3 position = stage == 3 ? car.transform.position : player.transform.position;
            Vector3 travel = position - lastPosition; travel.y = 0f;
            float step = travel.magnitude;
            maximumStep = Mathf.Max(maximumStep, step);
            if (stage == 3) driven += step; else walked += step;
            lastPosition = position;
            Sample sample = new Sample { frame = Time.frameCount, phase = stage, elapsed = Time.unscaledTime - startTime,
                deltaMs = Time.unscaledDeltaTime * 1000f, mainNs = Value(main), gcBytes = Value(gc), drawCalls = Value(draws), setPassCalls = Value(setPass),
                x = position.x, y = position.y, z = position.z, speed = stage == 3 ? car.TotalSpeedMetresPerSecond : 0f,
                distance = stage == 3 ? driven : walked, progress = bestProgress, terrainIndex = -1 };
            maxSpeed = Mathf.Max(maxSpeed, sample.speed);
            for (int i = 0; i < groups.Length; i++)
            {
                GameObject[] roots = groups[i]; if (roots == null) continue;
                sample.residentScenes++; sample.residentRoots += roots.Length;
                for (int j = 0; j < roots.Length; j++) if (roots[j] != null && roots[j].activeInHierarchy) sample.activeRoots++;
            }
            for (int i = 0; i < terrains.Length; i++)
            {
                if (terrains[i] != null && terrains[i].isActiveAndEnabled) sample.activeTerrains++;
                Vector3 origin = terrainOrigins[i], size = terrainSizes[i];
                if (position.x >= origin.x && position.z >= origin.z && position.x <= origin.x + size.x && position.z <= origin.z + size.z) sample.terrainIndex = i;
            }
            sample.activateNs = Value(markers[0]); sample.retireNs = Value(markers[1]);
            sample.buildNs = Value(markers[2]); sample.reuseNs = Value(markers[3]);
            // Reset custom marker history to avoid attributing a stale prior
            // activation to a later hitch. They cover the interval between
            // sampler ticks; Main Thread is the last completed Editor frame.
            for (int i = 0; i < markers.Length; i++) if (markers[i].Valid) markers[i].Reset();
            samples[count++] = sample;
        }

        private static void Finish(bool success, string reason)
        {
            if (SessionState.GetBool(Session + "Finish", false)) return;
            capturing = false;
            try { WriteRoadVehicleEvidence(); }
            catch (Exception evidenceError)
            { success = false; reason += " ROAD_VEHICLE_EVIDENCE_FAILED " + evidenceError.GetBaseException(); }
            // Stop native capture before cleanup, CSV/report serialization, or
            // Play Mode exit. The ordinary full-road runner never starts it.
            if (FootOnlyCpuTrace && !AarisCpuFrameTrace.Finish())
            {
                success = false;
                reason += " CPU_TRACE_UNAVAILABLE_OR_RESTORATION_FAILED";
            }
            if (firstError != null)
            {
                success = false;
                reason += " RUNTIME_ERROR " + firstError;
            }
            if (player != null) player.ClearEditorLocomotionQAInput();
            if (session != null) session.SetSteering(0f, 0f);
            if (initialized) { Time.timeScale = oldScale; Time.fixedDeltaTime = oldFixed; }
            WriteSamples();
            Note("CAPTURE_END=" + (success ? "PASS" : "FAIL") + "\nCAPTURE_REASON=" + reason);
            Note("SPAWNED=" + spawned + " SAMPLES=" + count + " WALKED_M=" + walked.ToString("F3", CultureInfo.InvariantCulture) +
                " DRIVEN_M=" + driven.ToString("F3", CultureInfo.InvariantCulture) + " ROAD_PROGRESS_M=" + bestProgress.ToString("F3", CultureInfo.InvariantCulture) +
                " MAX_SPEED_MPS=" + maxSpeed.ToString("F3", CultureInfo.InvariantCulture) + " MAX_STEP_M=" + maximumStep.ToString("F3", CultureInfo.InvariantCulture));
            Note("AUTHORED_SCENES=" + authoredScenes + " AUTHORED_ROOTS=" + authoredRoots + " OBSERVED_SCENES=" + observedScenePaths.Count +
                " OBSERVED_UNIQUE_ROOTS=" + observedRootKeys.Count + " LOAD_EVENTS=" + loadedEvents + " UNLOAD_EVENTS=" + unloadedEvents);
            Note("LIMIT=Capture uses cached occupancy references and preallocated samples. Scene-load callbacks cache stage roots and record unique names; event bookkeeping is included in observed frame/GC cost. The driver polls cached vehicle records every 0.25 s and performs one collider lookup when a streamed instance changes; that bounded QA overhead is included. Passing targets stay inside the narrowest authored road width. No screenshot, diagnostic string formatting or file IO occurs in ordinary drive frames; vehicle and obstacle evidence is serialized after capture. Marker values are per sampler interval; not additive proof of all main-thread spike causes. Main Thread may include Editor pacing waits. -1 means unavailable.\nGRAPHICS=" + SystemInfo.graphicsDeviceType);
            Note("PLATFORM_LIMIT=UNITY_ANDROID && !UNITY_EDITOR admission branches are not executed by this runner. It observes real Editor hierarchy/material/physics work and production controls, not Android global streaming fence enforcement, GPU fill rate or thermal behavior. PHASE1=foot road; PHASE2=walk to parked vehicle and ordinary enter; PHASE3=continuous production-wheel drive.\n");
            if (FootOnlyCpuTrace)
                Note("FOOT_CPU_LIMIT=Only PHASE1 ran. Profiler setup/calibration are warmup; CPU parsing and file serialization run after capture stops. CPU trace overhead is present during walking; this is attribution evidence, not an unprofiled before/after performance comparison.");
            if (main.Valid) main.Dispose(); if (gc.Valid) gc.Dispose(); if (draws.Valid) draws.Dispose(); if (setPass.Valid) setPass.Dispose();
            if (markers != null) for (int i = 0; i < markers.Length; i++) if (markers[i].Valid) markers[i].Dispose();
            SessionState.SetString(Session + "FinishReason", reason ?? "");
            SessionState.SetInt(Session + "Exit", success ? 0 : 1);
            SessionState.SetBool(Session + "Finish", true);
            EditorApplication.isPlaying = false;
        }
        private static void WriteSamples()
        {
            if (samples == null) return;
            using (var writer = new StreamWriter(Path.Combine(Output, "frames.csv")))
            {
                writer.WriteLine("frame,phase,elapsed_s,frame_ms,main_thread_ns,gc_bytes,draw_calls,setpass_calls,x,y,z,speed_mps,physical_distance_m,road_progress_m,resident_scenes,resident_roots,active_roots,active_terrain_tiles,terrain_index,activate_visual_ns,retire_visual_ns,vehicle_build_ns,vehicle_reuse_ns");
                for (int i = 0; i < count; i++)
                {
                    Sample s = samples[i];
                    writer.WriteLine(string.Join(",", s.frame, s.phase, F(s.elapsed), F(s.deltaMs), s.mainNs, s.gcBytes, s.drawCalls, s.setPassCalls,
                        F(s.x), F(s.y), F(s.z), F(s.speed), F(s.distance), F(s.progress), s.residentScenes, s.residentRoots, s.activeRoots,
                        s.activeTerrains, s.terrainIndex, s.activateNs, s.retireNs, s.buildNs, s.reuseNs));
                }
            }
            foreach (int phase in new[] { 1, 2, 3 })
            {
                var frame = new List<float>(count); var cpu = new List<float>(count); long gcTotal = 0, gcMaximum = 0; int gcCount = 0, spikes = 0, markedSpikes = 0;
                for (int i = 0; i < count; i++)
                {
                    Sample s = samples[i]; if (s.phase != phase) continue;
                    frame.Add(s.deltaMs); if (s.mainNs >= 0) cpu.Add(s.mainNs * .000001f);
                    if (s.gcBytes >= 0) { gcTotal += s.gcBytes; gcMaximum = Math.Max(gcMaximum, s.gcBytes); gcCount++; }
                    if (s.mainNs > 20000000L) { spikes++; if (s.activateNs > 0 || s.retireNs > 0 || s.buildNs > 0 || s.reuseNs > 0) markedSpikes++; }
                }
                Note("PHASE=" + phase + " FRAME_MS " + Stats(frame) + " MAIN_THREAD_MS " + Stats(cpu) +
                    " GC_MEAN=" + (gcCount == 0 ? "unavailable" : F((float)gcTotal / gcCount)) + " GC_MAX=" + gcMaximum +
                    " MAIN_OVER_20MS=" + spikes + " COINCIDENT_STREAM_MARKERS=" + markedSpikes);
            }
        }
        private static string F(float value) => value.ToString("R", CultureInfo.InvariantCulture);
        private static string Stats(List<float> values)
        {
            if (values.Count == 0) return "unavailable";
            values.Sort(); int n = values.Count;
            return "n=" + n + " p50=" + F(values[Mathf.CeilToInt(n * .5f) - 1]) + " p95=" + F(values[Mathf.CeilToInt(n * .95f) - 1]) +
                " p99=" + F(values[Mathf.CeilToInt(n * .99f) - 1]) + " max=" + F(values[n - 1]);
        }
    }
}
#endif
