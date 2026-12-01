#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Staged Play Mode photographs of the production player, weapon and
    /// tactical item factories. Run graphically with -executeMethod
    /// ...AarisWeaponVisualAudit.RunGroundLoot, without -nographics or -quit.
    /// The output directory must be under /tmp.
    /// </summary>
    [InitializeOnLoad]
    public static class AarisWeaponVisualAudit
    {
        private const string Key = "AarisWeaponVisualAudit20261201";
        private const string NativeScene = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private const float FloorY = 1000f;
        private static readonly string[] Equipment =
        {
            "Medkit", "Helmet", "AmmoCrate", "FragGrenade", "GlooWall",
            "Backpack", "VestKit", "GlooCanister", "FragPickup"
        };
        private static readonly string[] GroundSurfaces = { "terrain", "grass", "room" };
        private static readonly string[] LightModes = { "sun", "shade" };
        private static readonly string[] QuickSurfaces = { "terrain" };
        private static readonly string[] GrassSurfaces = { "grass" };
        private static readonly string[] QuickLights = { "sun" };
        private static IEnumerator sequence;
        private static AarisThirdPersonPlayer player;
        private static AarisWeaponInventory inventory;
        private static Camera view;
        private static Light keyLight;
        private static GameObject station, aimStage, roomStage, terrainStage, grassStage;
        private static FieldInfo yawField, pitchField;
        private static MethodInfo placeCameraMethod;
        private static Report report;
        private static readonly HashSet<Shader> shaders = new HashSet<Shader>();

        [Serializable] private sealed class Document { public AarisWeaponSpec[] weapons; }
        [Serializable] private sealed class SceneRecord { public string path; public bool loaded, active; }
        [Serializable] private sealed class SceneRecords { public SceneRecord[] scenes; }
        [Serializable] private sealed class Metrics
        {
            public int enabled_renderers, frustum_renderers, material_slots, unique_materials, vertices;
            public long triangles;
            public string[] shader_names;
            public Vector2 viewport_min, viewport_max;
        }
        [Serializable] private sealed class Frame
        {
            public string item, weapon, model_resource, visual_resource, view, surface, lighting, file;
            public int width, height, bytes, scope_power, camera_culling_mask, visible_subject_samples;
            public bool production_camera_pose, production_aim_state, production_optic_active;
            public bool overlay_canvases_reprojected, first_person_gameplay;
            public float camera_fov, luminance_range, luminance_variance, clearance_metres;
            public Vector3 camera_position, camera_euler;
            public Metrics subject;
            public string context;
            public AcceptanceMetrics acceptance;
        }
        [Serializable] private sealed class AcceptanceMetrics
        {
            public string inventory_role, stance;
            public float camera_distance_from_stance_pivot, requested_wall_camera_radius;
            public bool player_visual_layer_hidden, owned_wall_present;
        }
        [Serializable] private sealed class Report
        {
            public int schema = 2;
            public string status = "running", label, unity, graphics_api, graphics_device;
            public string catalog_filter;
            public string scene = NativeScene;
            public string fixture = "Production Play Mode item factories and player on elevated fixtures. Soil and grass use the project's Grass_Soil_A and Grass_A layers. The grass fixture includes the project detail meshes. The room uses the project concrete material. Positions and illumination are staged.";
            public string camera_ui_method = "Ground TPP uses the actual shoulder camera with a staged look direction and its gameplay FOV. Close views reframe the scene. Held TPP/ADS temporarily reproject overlay canvases for readback.";
            public string scope_note = "The current game provides shoulder-camera ADS and production HUD optics. It has no FPP game mode. Near-eye images are inspection views only.";
            public string measurement_scope = "Renderer/material/index counts measure the inspected models. The visible subject sample count compares frames with and without the subject. Device performance requires a phone capture.";
            public bool first_person_gameplay = false, quick, ground_loot, grass_only, held_tactical;
            public int expected_weapons, completed_weapons, runtime_error_count, shader_error_count;
            public int expected_acceptance_frames, completed_acceptance_frames;
            public int expected_equipment, completed_equipment, expected_frames;
            public List<string> errors = new List<string>();
            public List<Frame> frames = new List<Frame>();
        }

        [Serializable] private sealed class PixelDiagnostic
        {
            public int quantized_colors, magenta_samples, visible_subject_samples;
            public float luminance_range, luminance_variance;
            public Bounds world_bounds;
            public Metrics subject;
        }

        static AarisWeaponVisualAudit()
        {
            EditorApplication.update += Tick;
            Application.logMessageReceived += OnLog;
            if (SessionState.GetInt(Key, 0) == 5)
                EditorApplication.delayCall += DeferPlayUntilStartupCallbacksComplete;
        }

        public static void RunQuick() { Begin(true); }
        public static void Run() { Begin(false); }
        public static void RunGroundLoot() { Begin(false, true); }
        public static void RunGroundGrass() { Begin(false, true, true); }
        public static void RunHeldTactical() { Begin(false, heldTactical: true); }

        [MenuItem("Aaris/QA/All weapon player-view visual audit (tmp only)")]
        private static void MenuRun() { Begin(false); }

        private static string Argument(string name)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i] == name) return args[i + 1];
            return null;
        }

        private static string Output
        {
            get { return SessionState.GetString(Key + "Output", ""); }
        }

        private static void Begin(bool quick, bool groundLoot = false, bool grassOnly = false,
            bool heldTactical = false)
        {
            if (SessionState.GetInt(Key, 0) != 0 || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new InvalidOperationException("WEAPON_AUDIT_EDITOR_BUSY");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty)
                    throw new InvalidOperationException("WEAPON_AUDIT_PRESERVE_UNSAVED_SCENE");

            string selected = Argument("-aarisWeaponAuditOutput") ?? Environment.GetEnvironmentVariable("AARIS_WEAPON_AUDIT_OUTPUT");
            if (string.IsNullOrEmpty(selected))
                throw new InvalidOperationException("WEAPON_AUDIT_EXPLICIT_TMP_OUTPUT_REQUIRED");
            string path = Path.GetFullPath(selected);
            if (!path.StartsWith("/tmp/", StringComparison.Ordinal) || path.IndexOf('\0') >= 0)
                throw new InvalidOperationException("WEAPON_AUDIT_OUTPUT_MUST_BE_TMP");
            Directory.CreateDirectory(path);
            if (File.Exists(Path.Combine(path, "report.json")))
                throw new InvalidOperationException("WEAPON_AUDIT_PRESERVE_EXISTING_REPORT");

            var setup = EditorSceneManager.GetSceneManagerSetup();
            var records = new SceneRecords { scenes = new SceneRecord[setup.Length] };
            for (int i = 0; i < setup.Length; i++)
                records.scenes[i] = new SceneRecord { path = setup[i].path, loaded = setup[i].isLoaded, active = setup[i].isActive };
            SessionState.SetString(Key + "Scenes", JsonUtility.ToJson(records));
            SessionState.SetString(Key + "Output", path);
            SessionState.SetBool(Key + "Quick", quick);
            SessionState.SetBool(Key + "GroundLoot", groundLoot);
            SessionState.SetBool(Key + "GrassOnly", grassOnly);
            SessionState.SetBool(Key + "HeldTactical", heldTactical);
            SessionState.SetString(Key + "Label", Environment.GetEnvironmentVariable("AARIS_WEAPON_AUDIT_LABEL") ?? "current");
            SessionState.SetString(Key + "Filter", Environment.GetEnvironmentVariable("AARIS_WEAPON_AUDIT_FILTER") ?? "");
            SessionState.SetString(Key + "Errors", "");
            SessionState.SetInt(Key + "RuntimeErrors", 0);
            SessionState.SetFloat(Key + "Deadline", (float)EditorApplication.timeSinceStartup + (quick ? 600f : 1200f));
            SessionState.SetInt(Key, 5);
            // Unity 6000.3 queues its first-use Search index creation on
            // delayCall. Entering Play here races that initialization: the
            // index cannot be created once a Play transition has begun.
            // Let the existing startup callbacks run in Edit Mode first.
            EditorApplication.delayCall += DeferPlayUntilStartupCallbacksComplete;
        }

        private static void DeferPlayUntilStartupCallbacksComplete()
        {
            if (SessionState.GetInt(Key, 0) == 5)
                EditorApplication.delayCall += EnterPlayWhenEditorIsIdle;
        }

        private static void EnterPlayWhenEditorIsIdle()
        {
            if (SessionState.GetInt(Key, 0) != 5) return;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                EditorApplication.delayCall += EnterPlayWhenEditorIsIdle;
                return;
            }
            try
            {
                Require(!EditorApplication.isPlayingOrWillChangePlaymode, "WEAPON_AUDIT_EDITOR_BECAME_BUSY");
                int databases = 0;
                foreach (var database in UnityEditor.Search.SearchService.EnumerateDatabases())
                {
                    Require(database != null, "WEAPON_AUDIT_SEARCH_DATABASE_NULL");
                    databases++;
                }
                Require(databases > 0, "WEAPON_AUDIT_SEARCH_DATABASE_MISSING");
                Require(SessionState.GetInt(Key + "RuntimeErrors", 0) == 0, "WEAPON_AUDIT_STARTUP_ERROR");
                EditorSceneManager.OpenScene(NativeScene, OpenSceneMode.Single);
                SessionState.SetInt(Key, 1);
                EditorApplication.isPlaying = true;
            }
            catch (Exception ex) { Fail("PREFLIGHT_" + ex.GetType().Name + ": " + ex.Message); }
        }

        private static void OnLog(string condition, string trace, LogType type)
        {
            int state = SessionState.GetInt(Key, 0);
            if (state == 0 || state == 4 || (type != LogType.Error && type != LogType.Exception && type != LogType.Assert)) return;
            SessionState.SetInt(Key + "RuntimeErrors", SessionState.GetInt(Key + "RuntimeErrors", 0) + 1);
            string text = condition ?? type.ToString();
            if (text.Length > 800) text = text.Substring(0, 800);
            SessionState.SetString(Key + "Errors", SessionState.GetString(Key + "Errors", "") + type + ": " + text + "\n");
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void WriteReport()
        {
            if (report == null || string.IsNullOrEmpty(Output)) return;
            report.runtime_error_count = SessionState.GetInt(Key + "RuntimeErrors", 0);
            File.WriteAllText(Path.Combine(Output, "report.json"), JsonUtility.ToJson(report, true));
        }

        private static void Fail(string reason)
        {
            if (report == null) report = NewReport();
            report.errors.Add(reason);
            Finish(false);
        }

        private static Report NewReport()
        {
            return new Report
            {
                label = SessionState.GetString(Key + "Label", "current"),
                catalog_filter = SessionState.GetString(Key + "Filter", ""),
                quick = SessionState.GetBool(Key + "Quick", false),
                ground_loot = SessionState.GetBool(Key + "GroundLoot", false),
                grass_only = SessionState.GetBool(Key + "GrassOnly", false),
                held_tactical = SessionState.GetBool(Key + "HeldTactical", false),
                unity = Application.unityVersion,
                graphics_api = SystemInfo.graphicsDeviceType.ToString(),
                graphics_device = SystemInfo.graphicsDeviceName
            };
        }

        private static void Finish(bool passed)
        {
            if (report == null) report = NewReport();
            string errors = SessionState.GetString(Key + "Errors", "");
            if (!string.IsNullOrEmpty(errors)) report.errors.Add(errors);
            report.runtime_error_count = SessionState.GetInt(Key + "RuntimeErrors", 0);
            passed &= report.runtime_error_count == 0 && report.shader_error_count == 0;
            report.status = passed ? "passed" : "failed";
            WriteReport();
            WriteCaptureMatrix();
            sequence = null;
            SessionState.SetInt(Key + "ExitCode", passed ? 0 : 1);
            SessionState.SetInt(Key, 4);
            if (EditorApplication.isPlaying) EditorApplication.isPlaying = false;
        }

        private static void WriteCaptureMatrix()
        {
            if (string.IsNullOrEmpty(Output)) return;
            var matrix = new StringBuilder("item\tsurface\tlight\tview\tproduction_pose\tclearance_m\tvisible_subject_samples\trenderers\tmaterial_slots\ttriangles\tpng\n");
            foreach (var frame in report.frames)
            {
                matrix.Append(frame.item).Append('\t')
                    .Append(frame.surface).Append('\t')
                    .Append(frame.lighting).Append('\t')
                    .Append(frame.view).Append('\t')
                    .Append(frame.production_camera_pose).Append('\t')
                    .Append(frame.clearance_metres.ToString("F4", CultureInfo.InvariantCulture)).Append('\t')
                    .Append(frame.visible_subject_samples).Append('\t')
                    .Append(frame.subject.enabled_renderers).Append('\t')
                    .Append(frame.subject.material_slots).Append('\t')
                    .Append(frame.subject.triangles).Append('\t')
                    .Append(frame.file).Append('\n');
            }
            File.WriteAllText(Path.Combine(Output, "capture-matrix.tsv"), matrix.ToString());
        }

        private static void RestoreEditor()
        {
            var records = JsonUtility.FromJson<SceneRecords>(SessionState.GetString(Key + "Scenes", "{}"));
            var setup = new List<SceneSetup>();
            if (records != null && records.scenes != null)
                foreach (var record in records.scenes)
                    if (!string.IsNullOrEmpty(record.path))
                        setup.Add(new SceneSetup { path = record.path, isLoaded = record.loaded, isActive = record.active });
            if (setup.Count != 0) EditorSceneManager.RestoreSceneManagerSetup(setup.ToArray());
            else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        private static void Tick()
        {
            int stage = SessionState.GetInt(Key, 0);
            if (stage == 0) return;
            if (stage == 4)
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                int exit = SessionState.GetInt(Key + "ExitCode", 1);
                SessionState.SetInt(Key, 0);
                try { RestoreEditor(); }
                catch (Exception ex) { Debug.LogError("WEAPON_AUDIT_SCENE_RESTORE: " + ex.Message); exit = 1; }
                if (Application.isBatchMode) EditorApplication.Exit(exit);
                return;
            }
            if (EditorApplication.timeSinceStartup > SessionState.GetFloat(Key + "Deadline", 0))
            { Fail("WEAPON_AUDIT_DEADLINE"); return; }
            if (SessionState.GetInt(Key + "RuntimeErrors", 0) > 0)
            { Fail("WEAPON_AUDIT_RUNTIME_ERROR"); return; }
            if (!EditorApplication.isPlaying) return;
            try
            {
                if (stage == 1)
                {
                    player = Object.FindFirstObjectByType<AarisThirdPersonPlayer>();
                    if (player == null) return;
                    inventory = player.GetComponent<AarisWeaponInventory>();
                    var visual = player.GetComponent<AarisCharacterVisual>();
                    view = player.AimCamera;
                    if (inventory == null || visual == null || !visual.HasWorkingHumanoid || view == null) return;
                    report = NewReport();
                    shaders.Clear();
                    var drop = player.GetComponent<AarisOfflineDrop>();
                    if (drop != null && !drop.HasLanded)
                    {
                        var land = typeof(AarisOfflineDrop).GetMethod("Land", Private);
                        Require(land != null, "WEAPON_AUDIT_LANDING_ENTRYPOINT");
                        land.Invoke(drop, null);
                    }
                    var world = Object.FindFirstObjectByType<AarisWeaponLootWorld>();
                    if (world != null)
                    {
                        var initial = typeof(AarisWeaponLootWorld).GetField("allowInitialAutoPickup", Private);
                        Require(initial != null, "WEAPON_AUDIT_STARTER_PICKUP_GUARD");
                        initial.SetValue(world, false);
                    }
                    SetupStation();
                    sequence = report.held_tactical ? PhotographHeldTactical() : Photographs();
                    SessionState.SetInt(Key, 2);
                    // A coroutine on the actual player advances with genuine
                    // PlayerLoop frames, animation and production LateUpdate.
                    player.StartCoroutine(DriveSequence());
                }
            }
            catch (Exception ex) { Fail(ex.GetType().Name + ": " + ex.Message); }
        }

        private static IEnumerator DriveSequence()
        {
            while (sequence != null)
            {
                bool next = false;
                object value = null;
                Exception failure = null;
                try
                {
                    next = sequence.MoveNext();
                    if (next) value = sequence.Current;
                }
                catch (Exception ex) { failure = ex; }
                if (failure != null) { Fail(failure.GetType().Name + ": " + failure.Message); yield break; }
                if (!next) { Finish(true); yield break; }
                yield return value;
            }
        }

        private static void SetupStation()
        {
            // Only the camera test surfaces occupy this elevation. The
            // production player, factories, and original scene stay loaded.
            station = new GameObject("Loot visual audit fixtures");
            aimStage = NewStage("Neutral held-weapon floor");
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            Require(shader != null, "WEAPON_AUDIT_FLOOR_SHADER");
            var paint = new Material(shader) { hideFlags = HideFlags.DontSave };
            paint.SetColor("_BaseColor", new Color(.25f, .27f, .28f, 1f));
            paint.SetFloat("_Smoothness", .16f);
            StagePrimitive(aimStage, PrimitiveType.Plane, "Aim floor",
                new Vector3(0f, FloorY, 0f), Vector3.one * 3f, paint, true);
            StagePrimitive(aimStage, PrimitiveType.Cube, "Matte sight backdrop",
                new Vector3(.60f, FloorY + 1.05f, 8.5f), new Vector3(3.1f, 2.10f, .12f), paint);
            var darkPaint = new Material(paint) { hideFlags = HideFlags.DontSave };
            darkPaint.SetColor("_BaseColor", new Color(.075f, .082f, .087f, 1f));
            StagePrimitive(aimStage, PrimitiveType.Cube, "Dark sight reference",
                new Vector3(.60f, FloorY + .99f, 8.42f), new Vector3(.54f, .54f, .025f), darkPaint);

            PrepareGroundStages();
            var capsule = player.GetComponent<CharacterController>();
            if (capsule != null) capsule.enabled = false;
            player.transform.SetPositionAndRotation(new Vector3(0f, FloorY + .10f, 0f), Quaternion.identity);
            if (capsule != null) capsule.enabled = true;
            Physics.SyncTransforms();
            player.SetEditorLocomotionQAInput(Vector2.zero);
            yawField = typeof(AarisThirdPersonPlayer).GetField("yaw", Private);
            pitchField = typeof(AarisThirdPersonPlayer).GetField("pitch", Private);
            placeCameraMethod = typeof(AarisThirdPersonPlayer).GetMethod("PlaceCamera", Private);
            Require(yawField != null && pitchField != null && placeCameraMethod != null, "WEAPON_AUDIT_CAMERA_ENTRYPOINTS");
            StageCamera(0f, 8f);
            view.farClipPlane = 80f;
            view.nearClipPlane = .025f;
            view.clearFlags = CameraClearFlags.SolidColor;
            view.backgroundColor = new Color(.32f, .38f, .44f);
            keyLight = RenderSettings.sun;
            if (keyLight == null)
            {
                keyLight = new GameObject("Weapon audit temporary directional light").AddComponent<Light>();
                keyLight.transform.SetParent(station.transform, false);
                keyLight.type = LightType.Directional;
            }
            RenderSettings.sun = keyLight;
            RenderSettings.fog = false;
            UnityEngine.Random.InitState(20261201);
        }

        private static GameObject NewStage(string name)
        {
            var root = new GameObject(name);
            root.transform.SetParent(station.transform, false);
            return root;
        }

        private static void StagePrimitive(GameObject stage, PrimitiveType primitive, string name,
            Vector3 position, Vector3 scale, Material material, bool support = false)
        {
            var objectWithMesh = GameObject.CreatePrimitive(primitive);
            objectWithMesh.name = name;
            objectWithMesh.transform.SetParent(stage.transform, false);
            objectWithMesh.transform.position = position;
            objectWithMesh.transform.localScale = scale;
            objectWithMesh.GetComponent<Collider>().enabled = support;
            objectWithMesh.GetComponent<Renderer>().sharedMaterial = material;
        }

        private static void PrepareGroundStages()
        {
            roomStage = NewStage("Concrete room fixture");
            var concrete = AssetDatabase.LoadAssetAtPath<Material>("Assets/AarisWorld/Surfaces/Concrete.mat");
            Require(concrete != null && concrete.mainTexture != null, "WEAPON_AUDIT_CONCRETE_MATERIAL");
            var floorPaint = new Material(concrete) { hideFlags = HideFlags.DontSave };
            floorPaint.SetTextureScale("_BaseMap", Vector2.one * 5f);
            StagePrimitive(roomStage, PrimitiveType.Plane, "Concrete floor",
                new Vector3(0f, FloorY, 1.5f), new Vector3(.83f, 1f, 1.35f), floorPaint, true);
            StagePrimitive(roomStage, PrimitiveType.Cube, "Back wall",
                new Vector3(0f, FloorY + 1.5f, 7.5f), new Vector3(8f, 3f, .16f), concrete);
            StagePrimitive(roomStage, PrimitiveType.Cube, "Left wall",
                new Vector3(-4f, FloorY + 1.5f, 1f), new Vector3(.16f, 3f, 13f), concrete);
            StagePrimitive(roomStage, PrimitiveType.Cube, "Right wall",
                new Vector3(4f, FloorY + 1.5f, 1f), new Vector3(.16f, 3f, 13f), concrete);
            roomStage.SetActive(false);

            Material terrainPaint = Terrain.activeTerrain != null ? Terrain.activeTerrain.materialTemplate : null;
            terrainStage = CreateTerrainFixture("Grass_Soil_A", terrainPaint);
            grassStage = CreateTerrainFixture("Grass_A", terrainPaint);
            var grass = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/TerrainDemoScene_URP/Prefabs/Details/Grass_A.prefab");
            Require(grass != null, "WEAPON_AUDIT_GRASS_DETAIL");
            for (int i = 0; i < 21; i++)
            {
                var tuft = Object.Instantiate(grass, grassStage.transform);
                float angle = i * 2.399963f;
                float radius = .41f + .082f * i;
                tuft.transform.SetPositionAndRotation(
                    GroundPosition("Grass") + new Vector3(Mathf.Cos(angle) * radius, .002f, Mathf.Sin(angle) * radius),
                    Quaternion.Euler(0f, i * 53f, 0f));
                tuft.transform.localScale = Vector3.one * (.73f + .1f * (i % 5));
            }
        }

        private static GameObject CreateTerrainFixture(string layerName, Material paint)
        {
            string path = "Assets/TerrainDemoScene_URP/Terrain/Layers/" + layerName + ".terrainlayer";
            var layer = AssetDatabase.LoadAssetAtPath<TerrainLayer>(path);
            Require(layer != null && layer.diffuseTexture != null, "WEAPON_AUDIT_TERRAIN_LAYER_" + layerName);
            var data = new TerrainData
            {
                hideFlags = HideFlags.DontSave, heightmapResolution = 33,
                alphamapResolution = 32, size = new Vector3(60f, 1f, 60f),
                terrainLayers = new[] { layer }
            };
            var weights = new float[32, 32, 1];
            for (int y = 0; y < 32; y++)
                for (int x = 0; x < 32; x++)
                    weights[y, x, 0] = 1f;
            data.SetAlphamaps(0, 0, weights);
            GameObject root = Terrain.CreateTerrainGameObject(data);
            root.name = "Audit ground with native " + layerName;
            root.transform.SetParent(station.transform, false);
            root.transform.position = new Vector3(-30f, FloorY, -30f);
            var terrain = root.GetComponent<Terrain>();
            if (paint != null) terrain.materialTemplate = paint;
            terrain.allowAutoConnect = false;
            root.SetActive(false);
            return root;
        }

        private static string[] ActiveSurfaces =>
            report.grass_only ? GrassSurfaces : report.quick ? QuickSurfaces : GroundSurfaces;

        private static void SelectSurface(string surface)
        {
            aimStage.SetActive(surface == null);
            roomStage.SetActive(surface == "room");
            terrainStage.SetActive(surface == "terrain");
            grassStage.SetActive(surface == "grass");
            Physics.SyncTransforms();
        }

        private static void StageCamera(float yaw, float pitch)
        {
            yawField.SetValue(player, yaw);
            pitchField.SetValue(player, pitch);
            placeCameraMethod.Invoke(player, new object[] { true });
        }

        private static void Lighting(string mode)
        {
            bool sun = mode == "sun";
            keyLight.enabled = true;
            keyLight.type = LightType.Directional;
            keyLight.transform.rotation = Quaternion.Euler(42f, -32f, 0f);
            keyLight.color = new Color(1f, .96f, .89f);
            keyLight.intensity = sun ? 1.15f : 0f;
            keyLight.shadows = LightShadows.Soft;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = sun ? new Color(.62f, .68f, .76f) : new Color(.37f, .43f, .53f);
            RenderSettings.ambientEquatorColor = sun ? new Color(.34f, .38f, .42f) : new Color(.23f, .27f, .33f);
            RenderSettings.ambientGroundColor = sun ? new Color(.18f, .19f, .18f) : new Color(.12f, .14f, .17f);
            RenderSettings.ambientIntensity = 1f;
            RenderSettings.fog = false;
        }

        private static IEnumerator PhotographHeldTactical()
        {
            SelectSurface("terrain");
            for (int i = 0; i < 12; i++) yield return null;
            var hud = player.GetComponent<AarisOfflineTacticalHUD>();
            var health = player.GetComponent<AarisOfflineHealth>();
            var wall = player.GetComponent<AarisOfflineGlooWall>();
            var battle = player.GetComponent<AarisBattleActions>();
            var held = typeof(AarisWeaponInventory).GetField("heldSupplyModel", Private);
            var settleHands = typeof(AarisWeaponInventory).GetMethod("LateUpdate", Private);
            var healCount = typeof(AarisOfflineTacticalHUD).GetField("medkits", Private);
            var grenadeCount = typeof(AarisOfflineTacticalHUD).GetField("fragGrenades", Private);
            var weapon = AarisWeaponCatalog.Get("AssaultRifle");
            var healButton = GameObject.Find("Medkit")?.GetComponent<Button>();
            var grenadeButton = GameObject.Find("Frag Grenade")?.GetComponent<Button>();
            Require(hud != null && battle != null && health != null && wall != null &&
                held != null && settleHands != null && healCount != null &&
                grenadeCount != null && healButton != null && grenadeButton != null &&
                EventSystem.current != null && weapon != null && !player.IsInAir,
                "HELD_TACTICAL_FIXTURE_NOT_READY");
            for (int old = 0; old < 3 && inventory.HasAnyGun; old++) inventory.TryRemove(out _);
            Require(inventory.TryPickup(new AarisWeaponState(weapon, 61113), out _), "HELD_TACTICAL_EQUIP");
            var gun = inventory.Current.transform;
            var gunModel = gun.GetChild(0);
            Vector3 originalGunOffset = gunModel.localPosition;
            Quaternion originalGunRotation = gunModel.localRotation;
            float wounded = health.MaximumHealth * .5f;
            int grenades = (int)grenadeCount.GetValue(hud);
            var pointer = new PointerEventData(EventSystem.current)
            {
                pointerId = 23,
                button = PointerEventData.InputButton.Left
            };
            report.expected_equipment = 3;
            report.expected_frames = 13;

            foreach (string light in LightModes)
            {
                string surface = light == "sun" ? "terrain" : "room";
                SelectSurface(surface);
                StageCamera(0f, 11f);
                health.RestoreHealth(health.MaximumHealth);
                health.ApplyDamage(health.MaximumHealth - wounded, null);
                // Photograph the lighting after the live hit flash has faded.
                yield return new WaitForSecondsRealtime(.45f);
                for (int i = 0; i < 8; i++) yield return null;
                healCount.SetValue(hud, 1);
                healButton.onClick.Invoke();
                yield return null;
                yield return null;
                GameObject medical = held.GetValue(inventory) as GameObject;
                PhotographHeldSupply(medical, "Medkit", light, surface);
                Require(Vector3.Distance(originalGunOffset, gunModel.localPosition) > .15f,
                    "HELD_TACTICAL_GUN_STAYED_IN_HAND");
                Require((int)healCount.GetValue(hud) == 1 && health.CurrentHealth == wounded,
                    "HELD_TACTICAL_HEAL_WAS_IMMEDIATE");
                if (light == "sun")
                {
                    health.ApplyDamage(2f, null);
                    yield return null;
                    yield return null;
                    Require((int)healCount.GetValue(hud) == 1 && held.GetValue(inventory) == null,
                        "HELD_TACTICAL_DAMAGE_KEPT_CASE");
                    yield return new WaitForSecondsRealtime(.45f);
                }
                else
                {
                    yield return new WaitForSeconds(3.15f);
                    Require((int)healCount.GetValue(hud) == 0 && health.CurrentHealth > wounded &&
                        held.GetValue(inventory) == null, "HELD_TACTICAL_HEAL_COMPLETION");
                }
                Require(Vector3.Distance(originalGunOffset, gunModel.localPosition) < .0001f &&
                    Quaternion.Angle(originalGunRotation, gunModel.localRotation) < .05f,
                    "HELD_TACTICAL_GUN_NOT_RESTORED");

                // Test the real uGUI handlers. The batch fixture emits the
                // events inside one frame because it has no physical pointer.
                Vector3 referenceGunPosition = gun.position;
                Quaternion referenceGunRotation = gun.rotation;
                ExecuteEvents.Execute(grenadeButton.gameObject, pointer, ExecuteEvents.pointerDownHandler);
                settleHands.Invoke(inventory, null);
                Require((int)grenadeCount.GetValue(hud) == grenades &&
                    Vector3.Distance(gun.position, referenceGunPosition) < .04f &&
                    Quaternion.Angle(gun.rotation, referenceGunRotation) < 6f,
                    "HELD_TACTICAL_PREVIEW_CHANGED_COMBAT");
                PhotographHeldSupply(held.GetValue(inventory) as GameObject, "FragPickup", light, surface);
                if (light == "sun")
                    ExecuteEvents.Execute(grenadeButton.gameObject, pointer, ExecuteEvents.pointerExitHandler);
                else
                    ExecuteEvents.Execute(grenadeButton.gameObject, pointer, ExecuteEvents.cancelHandler);
                ExecuteEvents.Execute(grenadeButton.gameObject, pointer, ExecuteEvents.pointerUpHandler);
                settleHands.Invoke(inventory, null);
                Require(held.GetValue(inventory) == null && (int)grenadeCount.GetValue(hud) == grenades,
                    "HELD_TACTICAL_CANCEL_SPENT_GRENADE");

                int walls = wall.Count;
                wall.BeginAim();
                yield return null;
                yield return null;
                PhotographHeldSupply(held.GetValue(inventory) as GameObject, "GlooCanister", light, surface);
                wall.CancelAim();
                yield return null;
                yield return null;
                Require(!wall.Aiming && wall.Count == walls && held.GetValue(inventory) == null,
                    "HELD_TACTICAL_CANCEL_SPENT_WALL");
            }

            Require(battle.TrySetStance(AarisBattleActions.PlayerStance.Crouching),
                "HELD_TACTICAL_CROUCH_BLOCKED");
            health.RestoreHealth(health.MaximumHealth);
            health.ApplyDamage(health.MaximumHealth - wounded, null);
            yield return new WaitForSecondsRealtime(.45f);
            for (int i = 0; i < 10; i++) yield return null;
            StageCamera(0f, 10f);
            healCount.SetValue(hud, 1);
            healButton.onClick.Invoke();
            yield return null;
            yield return null;
            GameObject crouchedCase = held.GetValue(inventory) as GameObject;
            Require(crouchedCase != null && crouchedCase.activeInHierarchy, "HELD_TACTICAL_CROUCHED_CASE");
            CaptureFrame("Medkit", null, crouchedCase, "crouch_shoulder", "shade",
                true, true, null, null, 0f, "room", heldSupply: true);
            inventory.ToggleAim();
            yield return null;
            yield return null;
            Require(inventory.Aiming && held.GetValue(inventory) == null && (int)healCount.GetValue(hud) == 1,
                "HELD_TACTICAL_ADS_CONFLICT");
            inventory.ToggleAim();
            health.ApplyDamage(3f, null);
            yield return null;
            yield return null;

            Require(battle.TryStand(), "HELD_TACTICAL_STAND_BLOCKED");
            for (int i = 0; i < 8; i++) yield return null;
            StageCamera(0f, 4f);
            ExecuteEvents.Execute(grenadeButton.gameObject, pointer, ExecuteEvents.pointerDownHandler);
            settleHands.Invoke(inventory, null);
            Require(held.GetValue(inventory) != null, "HELD_TACTICAL_PRE_RELEASE");
            ExecuteEvents.Execute(grenadeButton.gameObject, pointer, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(grenadeButton.gameObject, pointer, ExecuteEvents.pointerClickHandler);
            settleHands.Invoke(inventory, null);
            Require(held.GetValue(inventory) == null && (int)grenadeCount.GetValue(hud) == grenades - 1,
                "HELD_TACTICAL_RELEASE_NOT_SINGLE_IMMEDIATE_THROW");
            report.completed_equipment = 3;
            Require(report.frames.Count == report.expected_frames, "HELD_TACTICAL_INCOMPLETE_PHOTOS");
        }

        private static void PhotographHeldSupply(GameObject model, string item, string light, string surface)
        {
            Require(model != null && model.activeInHierarchy && model.name == "Aaris Supply " + item &&
                model.GetComponentsInChildren<Renderer>().Length == 1 &&
                model.GetComponentsInChildren<Collider>().Length == 0,
                "HELD_TACTICAL_BAD_PROP_" + item);
            CaptureFrame(item, null, model, "shoulder", light, true, true,
                null, null, 0f, surface, heldSupply: true);
            var shoulder = report.frames[report.frames.Count - 1];
            int minimumReadability = item == "Medkit" ? 200 : item == "GlooCanister" ? 100 : 60;
            Require(shoulder.visible_subject_samples >= minimumReadability,
                "HELD_TACTICAL_SHOULDER_OCCLUSION_" + item + "_" + light);
            Vector3 centre = BoundsOf(model).center;
            Vector3 right = player.transform.right;
            Vector3 forward = player.transform.forward;
            Vector3 offset = item == "Medkit"
                ? right * .78f - forward * .50f + Vector3.up * .43f
                : right * .67f + forward * .49f + Vector3.up * .24f;
            CaptureFrame(item, null, model, "hands", light, false, false,
                centre + offset, centre + Vector3.up * .04f, 40f, surface, heldSupply: true);
        }

        private static IEnumerator Photographs()
        {
            for (int i = 0; i < 12; i++) yield return null;
            var definitions = Resources.Load<TextAsset>("AarisWeapons/weapon_catalog");
            Require(definitions != null, "WEAPON_AUDIT_CATALOG_ASSET");
            var doc = JsonUtility.FromJson<Document>(definitions.text);
            Require(doc != null && doc.weapons != null && doc.weapons.Length > 0, "WEAPON_AUDIT_CATALOG_EMPTY");
            Require(AarisWeaponCatalog.TryLoad(), "WEAPON_AUDIT_CATALOG_LOAD");
            report.expected_weapons = 0;
            foreach (var definition in doc.weapons)
            {
                Require(definition != null && !string.IsNullOrEmpty(definition.id), "WEAPON_AUDIT_CATALOG_ENTRY");
                if (Selected(definition.id)) report.expected_weapons++;
            }
            foreach (string item in Equipment)
                if (Selected(item)) report.expected_equipment++;
            Require(report.expected_weapons + report.expected_equipment > 0, "WEAPON_AUDIT_UNKNOWN_FILTER");
            bool fullWeaponAudit = !report.quick && !report.ground_loot;
            if (fullWeaponAudit)
                foreach (var definition in doc.weapons)
                {
                    if (!Selected(definition.id)) continue;
                    if (NeedsStowedAcceptance(definition.id)) report.expected_acceptance_frames++;
                    if (definition.id == "DMR") report.expected_acceptance_frames += 5;
                }
            string[] lights = report.quick ? QuickLights : LightModes;
            int groundViewsPerLight = 2 * ActiveSurfaces.Length;
            int heldViewsPerLight = report.grass_only ? 0 : fullWeaponAudit ? 5 : report.quick ? 3 : 2;
            report.expected_frames = report.expected_weapons * lights.Length * (groundViewsPerLight + heldViewsPerLight) +
                report.expected_equipment * lights.Length * groundViewsPerLight + report.expected_acceptance_frames;
            if (!report.quick && Selected("GlooWall")) report.expected_frames += lights.Length * ActiveSurfaces.Length;
            var ids = new HashSet<string>();
            foreach (var definition in doc.weapons)
            {
                if (!Selected(definition.id)) continue;
                Require(ids.Add(definition.id), "WEAPON_AUDIT_DUPLICATE_ID");
                var spec = AarisWeaponCatalog.Get(definition.id);
                Require(spec != null && spec.Valid, "WEAPON_AUDIT_MISSING_" + definition.id);
                for (int old = 0; old < 3 && inventory.HasAnyGun; old++) inventory.TryRemove(out _);
                Require(inventory.TryPickup(new AarisWeaponState(spec, (uint)(60001 + ids.Count)), out _), "WEAPON_AUDIT_EQUIP_" + spec.id);
                for (int i = 0; i < 12; i++) yield return null;
                Require(inventory.Current != null && inventory.Current.Spec.id == spec.id, "WEAPON_AUDIT_EQUIP_NOT_CURRENT");
                var held = inventory.Current.gameObject;
                var pickupRoot = new GameObject("Weapon audit real pickup " + spec.id);
                pickupRoot.transform.SetPositionAndRotation(GroundPosition(spec.id),
                    Quaternion.Euler(0f, 62f, 0f));
                var pickup = pickupRoot.AddComponent<AarisWeaponPickup>();
                Require(pickup.Initialize(new AarisWeaponState(spec, (uint)(70001 + ids.Count)), -6000 - ids.Count), "WEAPON_AUDIT_PICKUP_" + spec.id);
                // Leave the production pickup active while hiding its helper marker
                // for a clear readback of the mesh and its floor contact.
                foreach (var line in pickupRoot.GetComponentsInChildren<LineRenderer>(true)) line.forceRenderingOff = true;
                for (int i = 0; i < 3; i++) yield return null;
                foreach (string light in lights)
                {
                    if (report.grass_only)
                    {
                        IEnumerator grass = GroundFrames(spec.id, spec, pickupRoot, light);
                        while (grass.MoveNext()) yield return grass.Current;
                        CheckShaderErrors();
                        continue;
                    }
                    SelectSurface(null);
                    StageCamera(0f, 8f);
                    Lighting(light);
                    for (int i = 0; i < 4; i++) yield return null;
                    if (inventory.Aiming) inventory.ToggleAim();
                    for (int i = 0; i < 16; i++) yield return null;
                    Capture(spec, held, "tpp", light, true, true, null, null, 0f);
                    if (!report.ground_loot)
                    {
                        inventory.ToggleAim();
                        for (int i = 0; i < 20; i++) yield return null;
                        Require(inventory.Aiming, "WEAPON_AUDIT_ADS_NOT_ACTIVE_" + spec.id);
                        Capture(spec, held, "ads", light, true, true, null, null, 0f);
                        inventory.ToggleAim();
                        for (int i = 0; i < 20; i++) yield return null;
                    }
                    Bounds heldBounds = BoundsOf(held);
                    float length = Mathf.Max(heldBounds.size.x, heldBounds.size.y, heldBounds.size.z);
                    Vector3 front = heldBounds.center + new Vector3(-1f, .42f, 1.35f).normalized * Mathf.Max(.6f, length * 1.65f);
                    Capture(spec, held, "held_front_inspection", light, false, false, front, heldBounds.center, 38f);
                    if (fullWeaponAudit)
                    {
                        Vector3 side = heldBounds.center + new Vector3(1f, .25f, -.12f).normalized * Mathf.Max(.6f, length * 1.65f);
                        Capture(spec, held, "held_side_inspection", light, false, false, side, heldBounds.center, 38f);
                        // Put the audit camera ahead of the real animated head.
                        // A point behind the shoulder only photographs the coat.
                        var animator = player.GetComponentInChildren<Animator>();
                        Transform head = animator != null && animator.isHuman && animator.avatar != null &&
                            animator.avatar.isValid ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
                        Vector3 headBase = head != null ? head.position :
                            player.transform.position + player.transform.up * 1.55f;
                        Vector3 eye = headBase + player.transform.up * .075f +
                            player.transform.forward * .16f + player.transform.right * .045f;
                        // A compact handgun sits close to the torso. Move the
                        // inspection camera ahead of the coat at eye height.
                        if (spec.category == "Pistol")
                            eye = headBase + player.transform.up * .055f +
                                player.transform.right * .26f + player.transform.forward * .36f;
                        Capture(spec, held, "near_eye_inspection_NOT_FPP", light, false, false,
                            eye, heldBounds.center, 70f);
                    }
                    IEnumerator ground = GroundFrames(spec.id, spec, pickupRoot, light);
                    while (ground.MoveNext()) yield return ground.Current;
                    CheckShaderErrors();
                }
                SelectSurface(null);
                StageCamera(0f, 8f);
                if (fullWeaponAudit)
                {
                    IEnumerator acceptance = AcceptanceViews(spec, held);
                    while (acceptance.MoveNext()) yield return acceptance.Current;
                }
                pickupRoot.SetActive(false);
                Object.Destroy(pickupRoot);
                report.completed_weapons++;
                WriteReport();
                for (int i = 0; i < 2; i++) yield return null;
            }
            for (int old = 0; old < 3 && inventory.HasAnyGun; old++) inventory.TryRemove(out _);
            foreach (string item in Equipment)
            {
                if (!Selected(item)) continue;
                GameObject subject = CreateEquipment(item);
                subject.transform.SetParent(station.transform, true);
                subject.transform.position = GroundPosition(item);
                if (item == "FragGrenade")
                    subject.transform.rotation = Quaternion.Euler(35f, 18f, -72f);
                var wall = subject.GetComponent<AarisGlooWallHealth>();
                if (wall != null)
                {
                    float deadline = Time.realtimeSinceStartup + 5f;
                    Transform visual = subject.transform.Find("VisualRoot");
                    Require(visual != null, "WEAPON_AUDIT_GLOO_VISUAL_ROOT");
                    while (visual.localScale.y < .999f && Time.realtimeSinceStartup < deadline)
                        yield return null;
                    Require(visual.localScale.y >= .999f, "WEAPON_AUDIT_GLOO_REVEAL_INCOMPLETE");
                }
                var bounds = BoundsOf(subject);
                subject.transform.position += Vector3.up * (FloorY + .005f - bounds.min.y);
                if (item != "AmmoCrate" && item != "FragGrenade" && item != "GlooWall")
                    RegisterMedicalContact(subject, bounds);
                foreach (string light in lights)
                {
                    IEnumerator ground = GroundFrames(item, null, subject, light);
                    while (ground.MoveNext()) yield return ground.Current;
                }
                subject.SetActive(false);
                Object.Destroy(subject);
                report.completed_equipment++;
                CheckShaderErrors();
                WriteReport();
                yield return null;
            }
            Require(report.completed_weapons == report.expected_weapons, "WEAPON_AUDIT_INCOMPLETE_CATALOG");
            Require(report.completed_equipment == report.expected_equipment, "WEAPON_AUDIT_INCOMPLETE_EQUIPMENT");
            Require(report.completed_acceptance_frames == report.expected_acceptance_frames,
                "WEAPON_AUDIT_INCOMPLETE_ACCEPTANCE_MATRIX");
            Require(report.frames.Count == report.expected_frames, "WEAPON_AUDIT_INCOMPLETE_VIEW_MATRIX");
        }

        private static bool Selected(string id) =>
            string.IsNullOrEmpty(report.catalog_filter) || report.catalog_filter == id;

        private static Vector3 GroundPosition(string item) =>
            item == "GlooWall" ? new Vector3(.5f, FloorY, 4.8f) : new Vector3(1.32f, FloorY, 1.50f);

        private static IEnumerator GroundFrames(string id, AarisWeaponSpec spec, GameObject subject, string light)
        {
            foreach (string surface in ActiveSurfaces)
            {
                SelectSurface(surface);
                Lighting(light);
                Bounds bounds = BoundsOf(subject);
                Vector3 offset = bounds.center - StanceCameraPivot();
                // Keep small loot visibly to the right of the player in the
                // actual shoulder-camera frame at roughly 2m pickup distance.
                float heading = Mathf.Atan2(offset.x - .30f, offset.z) * Mathf.Rad2Deg;
                if (id != "GlooWall") heading -= 25f;
                float supportDistance = new Vector2(offset.x, offset.z).magnitude;
                StageCamera(heading, Mathf.Atan2(-offset.y, supportDistance) * Mathf.Rad2Deg);
                LineRenderer marker = report.grass_only && spec != null
                    ? subject.GetComponentInChildren<LineRenderer>(true) : null;
                if (marker != null) marker.forceRenderingOff = false;
                for (int frame = 0; frame < 4; frame++) yield return null;
                // Show the same cue as the runtime, once in the shoulder view.
                // These fixture items are not part of the live supply stream.
                var supplyCue = spec == null && id != "AmmoCrate" &&
                    id != "FragGrenade" && id != "GlooWall"
                    ? typeof(AarisOfflineTacticalHUD).GetMethod("SetSupplyCue", Private) : null;
                var tactical = supplyCue == null ? null : player.GetComponent<AarisOfflineTacticalHUD>();
                if (tactical != null) supplyCue.Invoke(tactical, new object[] { subject.transform });
                try
                {
                    CaptureFrame(id, spec, subject, "loot_tpp", light, true, false, null, null, 0f,
                        surface, stagedSupplyCue: tactical != null);
                }
                finally
                {
                    if (tactical != null) supplyCue.Invoke(tactical, new object[] { null });
                    if (marker != null) marker.forceRenderingOff = true;
                }
                float size = Mathf.Max(bounds.size.x, bounds.size.y, bounds.size.z);
                Vector3 angle = new Vector3(1f, .88f, -.92f);
                if (id == "Pistol") angle = new Vector3(.52f, 1.30f, -.32f);
                else if (id == "Backpack") angle = new Vector3(.55f, .95f, -1.25f);
                else if (id == "VestKit") angle = new Vector3(-.66f, 1.15f, .90f);
                Vector3 eye = bounds.center + angle.normalized * Mathf.Max(.42f, size * 1.55f);
                CaptureFrame(id, spec, subject, "loot_close", light, false, false, eye, bounds.center, 38f, surface);
                if (id == "GlooWall" && !report.quick)
                {
                    Vector3 rear = bounds.center + new Vector3(2.83f, 1.13f, 1.97f);
                    CaptureFrame(id, null, subject, "wall_rear", light, false, false, rear, bounds.center, 47f, surface);
                }
            }
        }

        private static GameObject CreateEquipment(string id)
        {
            switch (id)
            {
                case "Medkit":
                case "Helmet":
                    var medical = typeof(AarisOfflineTacticalHUD).GetMethod("CreateMedicalVisual", Static);
                    Require(medical != null, "WEAPON_AUDIT_MEDICAL_FACTORY");
                    return (GameObject)medical.Invoke(null, new object[] { id == "Helmet" });
                case "Backpack":
                case "VestKit":
                case "GlooCanister":
                case "FragPickup":
                    var geometry = typeof(AarisWeaponPickup).Assembly.GetType("Aaris.MapReview.AarisSupplyGeometry");
                    var create = geometry?.GetMethod("Create", Static);
                    Require(create != null, "WEAPON_AUDIT_SUPPLY_FACTORY");
                    var kind = Enum.Parse(create.GetParameters()[0].ParameterType, id);
                    var gear = (GameObject)create.Invoke(null, new[] { kind });
                    Require(gear != null, "WEAPON_AUDIT_SUPPLY_ASSET_" + id);
                    return gear;
                case "AmmoCrate":
                    var host = new GameObject("Loot audit inactive crate factory");
                    host.SetActive(false);
                    var world = host.AddComponent<AarisDeathCrateWorld>();
                    var crateFactory = typeof(AarisDeathCrateWorld).GetMethod("CreateVisual", Private);
                    Require(crateFactory != null, "WEAPON_AUDIT_CRATE_FACTORY");
                    var crate = (GameObject)crateFactory.Invoke(world, null);
                    crate.transform.SetParent(null, false);
                    var marker = crate.transform.Find("Vertical loot marker");
                    if (marker != null) marker.gameObject.SetActive(false);
                    Object.Destroy(host);
                    return crate;
                case "FragGrenade":
                    Require(Resources.Load<GameObject>("AarisCombat/FragGrenade") != null,
                        "WEAPON_AUDIT_FRAG_AUTHORED_ASSET");
                    var frag = AarisOfflineFragGrenade.Throw(GroundPosition(id) + Vector3.up, Vector3.zero, player.gameObject);
                    frag.enabled = false;
                    var body = frag.GetComponent<Rigidbody>();
                    body.isKinematic = true;
                    body.detectCollisions = false;
                    return frag.gameObject;
                case "GlooWall":
                    Require(Resources.Load<GameObject>("AarisCombat/GlooWall") != null,
                        "WEAPON_AUDIT_GLOO_AUTHORED_ASSET");
                    var visuals = typeof(AarisWeaponPickup).Assembly.GetType("Aaris.MapReview.AarisGlooWallVisuals");
                    var wallFactory = visuals?.GetMethod("Create", Static);
                    Require(wallFactory != null, "WEAPON_AUDIT_GLOO_FACTORY");
                    var wall = (GameObject)wallFactory.Invoke(null, new object[] { "Loot audit deployed Gloo Wall", false });
                    wall.AddComponent<AarisGlooWallHealth>().Initialize(100f, 1200f);
                    return wall;
                default:
                    throw new InvalidOperationException("WEAPON_AUDIT_UNKNOWN_ITEM_" + id);
            }
        }

        private static void RegisterMedicalContact(GameObject subject, Bounds bounds)
        {
            var contacts = typeof(AarisWeaponPickup).Assembly.GetType("Aaris.MapReview.AarisSubjectContacts");
            var register = contacts?.GetMethod("Register", Static);
            Require(register != null, "WEAPON_AUDIT_CONTACT_ENTRYPOINT");
            var footprint = new Vector2(bounds.size.x + .08f, bounds.size.z + .08f);
            register.Invoke(null, new object[] { subject.transform, footprint, .14f, 22f, null, null, 0f, null, null, null });
        }

        private static bool NeedsStowedAcceptance(string id) =>
            id == "AssaultRifle" || id == "BattleRifle" || id == "DMR";

        private static Vector3 StanceCameraPivot()
        {
            var eye = typeof(AarisThirdPersonPlayer).GetField("smoothedEyeHeight", Private);
            Require(eye != null, "WEAPON_AUDIT_STANCE_CAMERA_ENTRYPOINT");
            // Fixtures settle after touchdown, so there is no landing dip.
            return player.transform.position + Vector3.up * (float)eye.GetValue(player);
        }

        private static IEnumerator SettleAcceptanceCamera(AarisBattleActions battle)
        {
            float deadline = Time.realtimeSinceStartup + 8f;
            Vector3 initialPlayer = player.transform.position;
            Vector3 previous = view.transform.position - initialPlayer;
            int stillFrames = 0;
            bool zoomSettled = false;
            // A batch Editor may advance hundreds of frames before a
            // time-based stance blend finishes. Bound the real wait instead.
            for (int frame = 0; Time.realtimeSinceStartup <= deadline; frame++)
            {
                yield return null;
                Vector3 offset = view.transform.position - player.transform.position;
                bool still = (offset - previous).sqrMagnitude < .000004f;
                previous = offset;
                stillFrames = still ? stillFrames + 1 : 0;
                zoomSettled = !inventory.Aiming || inventory.Current != null &&
                    Mathf.Abs(view.fieldOfView - inventory.Current.ScopeFov) < .15f;
                if (frame >= 12 && !battle.IsStanceTransitioning && zoomSettled && stillFrames >= 3)
                    yield break;
            }
            throw new InvalidOperationException("WEAPON_AUDIT_ACCEPTANCE_CAMERA_TIMEOUT" +
                " stance=" + battle.Stance + " transitioning=" + battle.IsStanceTransitioning +
                " zoomSettled=" + zoomSettled + " stillFrames=" + stillFrames +
                " playerTravel=" + (player.transform.position - initialPlayer).ToString("F3") +
                " cameraOffset=" + previous.ToString("F3"));
        }

        private static void CaptureAcceptance(AarisWeaponSpec spec, GameObject subject,
            string label, bool gameplayPose, Vector3? position, Vector3? target, float fov,
            string context, float wallRadius = 0f)
        {
            if (gameplayPose)
            {
                Require(inventory.Aiming && inventory.Current != null && inventory.Current.Spec.id == spec.id,
                    "WEAPON_AUDIT_ACCEPTANCE_AIM_STATE");
                Require(OpticActive(), "WEAPON_AUDIT_ACCEPTANCE_OPTIC_MISSING");
            }
            Capture(spec, subject, label, "sun", gameplayPose, gameplayPose, position, target, fov);
            Frame result = report.frames[report.frames.Count - 1];
            result.context = context;
            result.acceptance = new AcceptanceMetrics
            {
                inventory_role = gameplayPose ? "equipped" : "real spare/back slot",
                stance = player.GetComponent<AarisBattleActions>().Stance.ToString(),
                camera_distance_from_stance_pivot = Vector3.Distance(result.camera_position, StanceCameraPivot()),
                requested_wall_camera_radius = wallRadius, owned_wall_present = wallRadius > 0f,
                player_visual_layer_hidden = (result.camera_culling_mask & (1 << 8)) == 0
            };
            report.completed_acceptance_frames++;
            WriteReport();
        }

        private static IEnumerator AcceptanceViews(AarisWeaponSpec spec, GameObject held)
        {
            if (!NeedsStowedAcceptance(spec.id)) yield break;
            var battle = player.GetComponent<AarisBattleActions>();
            Require(battle != null && inventory.Current != null && inventory.Current.Spec.id == spec.id,
                "WEAPON_AUDIT_ACCEPTANCE_PLAYER_STATE");
            AarisBattleActions.PlayerStance originalStance = battle.Stance;
            bool originalAim = inventory.Aiming;
            int originalPlayerLayer = view.cullingMask & (1 << 8);
            GameObject wall = null;
            bool addedPistol = false;
            try
            {
                if (spec.id == "DMR")
                {
                    if (!inventory.Aiming) inventory.ToggleAim();
                    var stances = new[] { AarisBattleActions.PlayerStance.Crouching, AarisBattleActions.PlayerStance.Prone };
                    foreach (var stance in stances)
                    {
                        Require(battle.TrySetStance(stance), "WEAPON_AUDIT_ACCEPTANCE_STANCE_REJECTED_" + stance);
                        IEnumerator settling = SettleAcceptanceCamera(battle);
                        while (settling.MoveNext()) yield return settling.Current;
                        Require(battle.Stance == stance && battle.MovementStance == stance,
                            "WEAPON_AUDIT_ACCEPTANCE_STANCE_INCOMPLETE");
                        CaptureAcceptance(spec, held, stance == AarisBattleActions.PlayerStance.Crouching ? "ads_crouch" : "ads_prone",
                            true, null, null, 0f,
                            "Production TrySetStance, animated player, ADS camera, collision and actual HUD; no camera pose override.");
                    }
                    Require(battle.TryStand(), "WEAPON_AUDIT_ACCEPTANCE_STAND_REJECTED");
                    IEnumerator standing = SettleAcceptanceCamera(battle);
                    while (standing.MoveNext()) yield return standing.Current;
                    Vector3 freePivot = StanceCameraPivot();
                    Vector3 freeOffset = view.transform.position - freePivot;
                    Require(freeOffset.magnitude > 1.65f, "WEAPON_AUDIT_ACCEPTANCE_CAMERA_ALREADY_COMPRESSED");
                    Vector3 wallDirection = freeOffset.normalized;
                    wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    wall.name = "Weapon audit owned camera obstruction";
                    wall.transform.SetParent(station.transform, false);
                    wall.transform.rotation = Quaternion.LookRotation(wallDirection, Vector3.up);
                    wall.transform.localScale = new Vector3(4f, 4f, .12f);
                    wall.GetComponent<Renderer>().sharedMaterial = station.GetComponentInChildren<Renderer>().sharedMaterial;
                    float[] radii = { 1.50f, 1.00f, .75f };
                    string[] labels = { "ads_wall_150cm", "ads_wall_100cm", "ads_wall_075cm" };
                    for (int i = 0; i < radii.Length; i++)
                    {
                        // Existing ObstructionSafe uses a .18m sphere and
                        // .08m gap. Put the actual box face that far beyond
                        // the desired camera radius; do not bypass its sweep.
                        wall.transform.position = StanceCameraPivot() + wallDirection * (radii[i] + .18f + .08f + .06f);
                        Physics.SyncTransforms();
                        IEnumerator settling = SettleAcceptanceCamera(battle);
                        while (settling.MoveNext()) yield return settling.Current;
                        float actual = Vector3.Distance(view.transform.position, StanceCameraPivot());
                        Require(Mathf.Abs(actual - radii[i]) < .12f, "WEAPON_AUDIT_ACCEPTANCE_WALL_DID_NOT_COMPRESS");
                        // Centred scope text alone cannot prove a clear view.
                        // At 1 m and closer the near shoulder must be culled.
                        bool actorHidden = (view.cullingMask & (1 << 8)) == 0;
                        Require(actorHidden == (i > 0), "WEAPON_AUDIT_ACCEPTANCE_SCOPE_BODY_OCCLUSION_" + labels[i]);
                        CaptureAcceptance(spec, held, labels[i], true, null, null, 0f,
                            "Production standing ADS with owned QA wall collider; native camera sweep chooses final position and player-layer visibility. No collision or culling override.", radii[i]);
                    }
                    wall.SetActive(false);
                    Object.Destroy(wall); wall = null;
                    Physics.SyncTransforms();
                    IEnumerator cleared = SettleAcceptanceCamera(battle);
                    while (cleared.MoveNext()) yield return cleared.Current;
                    Require((view.cullingMask & (1 << 8)) == originalPlayerLayer,
                        "WEAPON_AUDIT_ACCEPTANCE_PLAYER_LAYER_NOT_RESTORED");
                }
                if (inventory.Aiming) inventory.ToggleAim();
                var pistol = AarisWeaponCatalog.Get("Pistol");
                Require(pistol != null && pistol.Valid && !inventory.HasStowedGun,
                    "WEAPON_AUDIT_ACCEPTANCE_SPARE_SLOT_NOT_EMPTY");
                Require(inventory.TryPickup(new AarisWeaponState(pistol, 91007u), out var dropped) && dropped == null,
                    "WEAPON_AUDIT_ACCEPTANCE_STOW_PICKUP");
                addedPistol = true;
                IEnumerator stowedSettle = SettleAcceptanceCamera(battle);
                while (stowedSettle.MoveNext()) yield return stowedSettle.Current;
                var backField = typeof(AarisWeaponInventory).GetField("stowedRoot", Private);
                Require(backField != null, "WEAPON_AUDIT_ACCEPTANCE_STOW_ENTRYPOINT");
                var back = backField.GetValue(inventory) as Transform;
                Require(back != null && back.gameObject == held && inventory.HasStowedGun &&
                    inventory.Current != null && inventory.Current.Spec.id == "Pistol",
                    "WEAPON_AUDIT_ACCEPTANCE_STOW_STATE");
                Bounds bounds = BoundsOf(back.gameObject);
                float length = Mathf.Max(bounds.size.x, bounds.size.y, bounds.size.z);
                Vector3 camera = bounds.center + (player.transform.right * .60f - player.transform.forward * 1.2f + Vector3.up * .22f).normalized * Mathf.Max(1.1f, length * 1.65f);
                CaptureAcceptance(spec, back.gameObject, "stowed_back_inspection", false, camera, bounds.center, 38f,
                    "Production spare/back slot after real TryPickup(Pistol), original weapon instance and sling fitting; diagnostic rear camera only. Pistol remains in the hands.");
            }
            finally
            {
                if (wall != null) { wall.SetActive(false); Object.Destroy(wall); Physics.SyncTransforms(); }
                if (addedPistol && inventory.Current != null && inventory.Current.Spec.id == "Pistol")
                    inventory.TryRemove(out _);
                if (inventory.Aiming != originalAim) inventory.ToggleAim();
                if (battle.Stance != originalStance) battle.TrySetStance(originalStance);
            }
            Require(inventory.Current != null && inventory.Current.Spec.id == spec.id,
                "WEAPON_AUDIT_ACCEPTANCE_ORIGINAL_WEAPON_NOT_RESTORED");
            IEnumerator restored = SettleAcceptanceCamera(battle);
            while (restored.MoveNext()) yield return restored.Current;
            Require(battle.Stance == originalStance && (view.cullingMask & (1 << 8)) == originalPlayerLayer,
                "WEAPON_AUDIT_ACCEPTANCE_ORIGINAL_CAMERA_NOT_RESTORED");
            CheckShaderErrors();
        }

        private static Bounds BoundsOf(GameObject root)
        {
            Bounds bounds = default;
            bool found = false;
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null || renderer is LineRenderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy || renderer.bounds.size.sqrMagnitude < .000001f) continue;
                if (!found) { bounds = renderer.bounds; found = true; }
                else bounds.Encapsulate(renderer.bounds);
            }
            Require(found, "WEAPON_AUDIT_NO_VISIBLE_BOUNDS_" + root.name);
            return bounds;
        }

        private static Metrics Measure(GameObject root)
        {
            var result = new Metrics();
            var materials = new HashSet<Material>();
            var names = new HashSet<string>();
            Plane[] planes = GeometryUtility.CalculateFrustumPlanes(view);
            Vector2 minimum = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            Vector2 maximum = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null || renderer is LineRenderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                Mesh mesh = null;
                if (renderer is SkinnedMeshRenderer skinned) mesh = skinned.sharedMesh;
                else
                {
                    var filter = renderer.GetComponent<MeshFilter>();
                    if (filter != null) mesh = filter.sharedMesh;
                }
                if (mesh == null) continue;
                result.enabled_renderers++;
                if ((view.cullingMask & (1 << renderer.gameObject.layer)) != 0 && GeometryUtility.TestPlanesAABB(planes, renderer.bounds))
                    result.frustum_renderers++;
                Bounds bounds = renderer.bounds;
                for (int corner = 0; corner < 8; corner++)
                {
                    Vector3 point = bounds.center + Vector3.Scale(bounds.extents,
                        new Vector3((corner & 1) == 0 ? -1f : 1f, (corner & 2) == 0 ? -1f : 1f, (corner & 4) == 0 ? -1f : 1f));
                    Vector3 projected = view.WorldToViewportPoint(point);
                    if (projected.z <= view.nearClipPlane) continue;
                    minimum = Vector2.Min(minimum, new Vector2(projected.x, projected.y));
                    maximum = Vector2.Max(maximum, new Vector2(projected.x, projected.y));
                }
                result.vertices += mesh.vertexCount;
                for (int i = 0; i < mesh.subMeshCount; i++)
                    if (mesh.GetTopology(i) == MeshTopology.Triangles) result.triangles += mesh.GetIndexCount(i) / 3;
                foreach (var material in renderer.sharedMaterials)
                {
                    if (material == null) continue;
                    result.material_slots++;
                    materials.Add(material);
                    if (material.shader != null) { shaders.Add(material.shader); names.Add(material.shader.name); }
                }
            }
            result.unique_materials = materials.Count;
            result.shader_names = new string[names.Count];
            names.CopyTo(result.shader_names);
            result.viewport_min = float.IsInfinity(minimum.x) ? Vector2.zero : minimum;
            result.viewport_max = float.IsInfinity(maximum.x) ? Vector2.zero : maximum;
            Require(result.enabled_renderers > 0 && result.triangles > 0, "WEAPON_AUDIT_EMPTY_SUBJECT");
            return result;
        }

        private static bool OpticActive()
        {
            var hud = player.GetComponent<AarisCombatFeedbackHUD>();
            if (hud == null) return false;
            var field = typeof(AarisCombatFeedbackHUD).GetField("opticalRing", Private);
            var component = field != null ? field.GetValue(hud) as Component : null;
            return component != null && component.gameObject.activeInHierarchy;
        }

        private struct CanvasState
        {
            public Canvas canvas;
            public bool enabled;
            public RenderMode mode;
            public Camera camera;
            public float distance;
        }

        private static void Capture(AarisWeaponSpec spec, GameObject subject, string label, string light,
            bool gameplayPose, bool includeHud, Vector3? position, Vector3? target, float fov)
        {
            CaptureFrame(spec.id, spec, subject, label, light, gameplayPose, includeHud, position, target, fov, null);
        }

        private static Color32[] BackgroundWithoutSubject(GameObject subject, RenderTexture output, Texture2D pixels)
        {
            var renderers = subject.GetComponentsInChildren<Renderer>();
            var originalVisibility = new bool[renderers.Length];
            for (int i = 0; i < renderers.Length; i++)
            {
                originalVisibility[i] = renderers[i].forceRenderingOff;
                renderers[i].forceRenderingOff = true;
            }
            try
            {
                view.Render();
                RenderTexture.active = output;
                pixels.ReadPixels(new Rect(0, 0, output.width, output.height), 0, 0, false);
                return pixels.GetPixels32();
            }
            finally
            {
                for (int i = 0; i < renderers.Length; i++) renderers[i].forceRenderingOff = originalVisibility[i];
            }
        }

        private static void CaptureFrame(string item, AarisWeaponSpec spec, GameObject subject, string label,
            string light, bool gameplayPose, bool includeHud, Vector3? position, Vector3? target,
            float fov, string surface, bool stagedSupplyCue = false, bool heldSupply = false)
        {
            Lighting(light);
            const int width = 1280, height = 720;
            bool ground = surface != null && !heldSupply;
            bool measureSubject = ground || heldSupply;
            string filename = item + "_" + (surface != null ? surface + "_" : "") + light + "_" + label + ".png";
            string path = Path.Combine(Output, filename);
            Require(!File.Exists(path), "WEAPON_AUDIT_REFUSE_REPLACE_FRAME");
            var oldTarget = view.targetTexture;
            var oldActive = RenderTexture.active;
            var oldPosition = view.transform.position;
            var oldRotation = view.transform.rotation;
            float oldFov = view.fieldOfView, oldAspect = view.aspect;
            int oldMask = view.cullingMask;
            bool asyncCompilation = ShaderUtil.allowAsyncCompilation;
            var canvasStates = new List<CanvasState>();
            var output = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
            Texture2D pixels = null;
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                view.targetTexture = output;
                view.aspect = (float)width / height;
                if (position.HasValue && target.HasValue)
                    view.transform.SetPositionAndRotation(position.Value, Quaternion.LookRotation(target.Value - position.Value, Vector3.up));
                if (fov > 0f) view.fieldOfView = fov;
                foreach (var canvas in Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None))
                {
                    if (!canvas.isRootCanvas) continue;
                    canvasStates.Add(new CanvasState { canvas = canvas, enabled = canvas.enabled, mode = canvas.renderMode, camera = canvas.worldCamera, distance = canvas.planeDistance });
                    if (!includeHud) canvas.enabled = false;
                    else if (canvas.renderMode == RenderMode.ScreenSpaceOverlay)
                    {
                        canvas.renderMode = RenderMode.ScreenSpaceCamera;
                        canvas.worldCamera = view;
                        canvas.planeDistance = .2f;
                        view.cullingMask |= 1 << canvas.gameObject.layer;
                    }
                }
                Canvas.ForceUpdateCanvases();
                view.Render();
                pixels = new Texture2D(width, height, TextureFormat.RGB24, false);
                Color32[] background = measureSubject ? BackgroundWithoutSubject(subject, output, pixels) : null;
                view.Render();
                RenderTexture.active = output;
                pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                pixels.Apply(false);
                Color32[] colors = pixels.GetPixels32();
                int magenta = 0, sampled = 0, visibleSubjectSamples = 0;
                double luminanceSum = 0d, luminanceSquareSum = 0d;
                float minimumLuminance = 255f, maximumLuminance = 0f;
                var palette = new HashSet<int>();
                Metrics subjectMetrics = Measure(subject);
                int xmin = Mathf.FloorToInt(Mathf.Clamp01(subjectMetrics.viewport_min.x) * width);
                int ymin = Mathf.FloorToInt(Mathf.Clamp01(subjectMetrics.viewport_min.y) * height);
                int xmax = Mathf.CeilToInt(Mathf.Clamp01(subjectMetrics.viewport_max.x) * width);
                int ymax = Mathf.CeilToInt(Mathf.Clamp01(subjectMetrics.viewport_max.y) * height);
                for (int i = 0; i < colors.Length; i += 3)
                {
                    Color32 c = colors[i];
                    float luminance = (54 * c.r + 183 * c.g + 19 * c.b) / 256f;
                    sampled++;
                    luminanceSum += luminance;
                    luminanceSquareSum += luminance * luminance;
                    minimumLuminance = Mathf.Min(minimumLuminance, luminance);
                    maximumLuminance = Mathf.Max(maximumLuminance, luminance);
                    if (c.r > 225 && c.b > 225 && c.g < 40) magenta++;
                    palette.Add((c.r >> 4) << 8 | (c.g >> 4) << 4 | c.b >> 4);
                    if (background == null) continue;
                    int x = i % width, y = i / width;
                    if (x < xmin || x >= xmax || y < ymin || y >= ymax) continue;
                    Color32 other = background[i];
                    int difference = Mathf.Abs(c.r - other.r) + Mathf.Abs(c.g - other.g) + Mathf.Abs(c.b - other.b);
                    if (difference >= 30) visibleSubjectSamples++;
                }
                float luminanceRange = maximumLuminance - minimumLuminance;
                double meanLuminance = luminanceSum / sampled;
                float luminanceVariance = (float)Math.Max(0d, luminanceSquareSum / sampled - meanLuminance * meanLuminance);
                // A dark, two-material firearm can be a valid detailed image
                // with few quantized colors. Reject uniform/near-uniform pixels
                // by measured contrast instead of assuming a colorful subject.
                bool hasPixelContrast = luminanceRange > 12f && luminanceVariance > 4f;
                bool subjectPresent = measureSubject ? subjectMetrics.frustum_renderers > 0 && visibleSubjectSamples >= 12 :
                    gameplayPose || subjectMetrics.frustum_renderers > 0;
                byte[] bytes = pixels.EncodeToPNG();
                File.WriteAllBytes(path, bytes);
                // Keep rejected pixels and subject coverage so a failed image
                // gate can be diagnosed without guessing or hiding the failure.
                if (magenta >= 30 || !hasPixelContrast || !subjectPresent)
                    File.WriteAllText(path + ".diagnostic.json", JsonUtility.ToJson(new PixelDiagnostic
                    {
                        quantized_colors = palette.Count, magenta_samples = magenta,
                        visible_subject_samples = visibleSubjectSamples,
                        luminance_range = luminanceRange, luminance_variance = luminanceVariance,
                        world_bounds = BoundsOf(subject), subject = subjectMetrics
                    }, true));
                Require(subjectPresent, "WEAPON_AUDIT_SUBJECT_NOT_VISIBLE_" + filename);
                Require(magenta < 30, "WEAPON_AUDIT_ERROR_MAGENTA_" + filename);
                Require(hasPixelContrast, "WEAPON_AUDIT_BLANK_FRAME_" + filename);
                bool optic = OpticActive();
                if (label == "ads" && spec != null && spec.scopePower >= 2)
                    Require(optic, "WEAPON_AUDIT_PRODUCTION_OPTIC_MISSING_" + spec.id);
                Require(bytes.Length > 4096, "WEAPON_AUDIT_EMPTY_PNG");
                report.frames.Add(new Frame
                {
                    item = item, weapon = spec?.id, model_resource = spec?.modelResource, visual_resource = spec?.VisualResource,
                    view = label, surface = surface ?? "neutral",
                    lighting = light == "shade" ? "controlled open shade: direct sun zero, cooler ambient" : "controlled neutral daylight",
                    file = filename, width = width, height = height, bytes = bytes.Length,
                    scope_power = spec?.scopePower ?? 0, production_camera_pose = gameplayPose,
                    production_aim_state = inventory.Aiming, production_optic_active = optic,
                    overlay_canvases_reprojected = includeHud, first_person_gameplay = false,
                    camera_fov = view.fieldOfView, luminance_range = luminanceRange, luminance_variance = luminanceVariance,
                    camera_position = view.transform.position,
                    camera_euler = view.transform.eulerAngles, camera_culling_mask = view.cullingMask,
                    clearance_metres = ground ? BoundsOf(subject).min.y - FloorY : 0f,
                    visible_subject_samples = visibleSubjectSamples,
                    subject = subjectMetrics,
                    context = heldSupply
                        ? "Production tactical action, humanoid grip and visual sling at a staged pose."
                        : ground
                        ? stagedSupplyCue
                            ? "Production supply and range cue at a staged pose. Live selection and occlusion are checked by the tactical input audit."
                            : report.grass_only && spec != null && gameplayPose
                                ? "Production item factory and loot marker on the grass fixture with the shoulder camera."
                                : "Production item factory at a staged pose. Loot markers are hidden and the grenade fuse is disabled for inspection."
                        : gameplayPose ? "Production shoulder camera and runtime HUD on the neutral fixture."
                        : "Production equipped gun and animated hands in a close inspection view."
                });
                WriteReport();
            }
            finally
            {
                foreach (var state in canvasStates)
                {
                    if (state.canvas == null) continue;
                    state.canvas.renderMode = state.mode;
                    state.canvas.worldCamera = state.camera;
                    state.canvas.planeDistance = state.distance;
                    state.canvas.enabled = state.enabled;
                }
                view.transform.SetPositionAndRotation(oldPosition, oldRotation);
                view.fieldOfView = oldFov; view.aspect = oldAspect; view.cullingMask = oldMask;
                view.targetTexture = oldTarget; RenderTexture.active = oldActive;
                ShaderUtil.allowAsyncCompilation = asyncCompilation;
                Canvas.ForceUpdateCanvases();
                if (pixels != null) Object.DestroyImmediate(pixels);
                RenderTexture.ReleaseTemporary(output);
            }
        }

        private static void CheckShaderErrors()
        {
            foreach (Shader shader in shaders)
            {
                Require(shader != null && shader.isSupported, "WEAPON_AUDIT_SHADER_UNSUPPORTED");
                foreach (var message in ShaderUtil.GetShaderMessages(shader))
                    if (message.severity == ShaderCompilerMessageSeverity.Error)
                    {
                        report.shader_error_count++;
                        report.errors.Add(shader.name + ": " + message.message);
                    }
            }
            Require(report.shader_error_count == 0, "WEAPON_AUDIT_SHADER_ERRORS");
        }
    }
}
#endif
