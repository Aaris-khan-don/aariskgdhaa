#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Real production player/equip/ADS/pickup visual evidence. This is an
    /// Editor-only staged inspection, not a handset benchmark or a new FPP
    /// game mode. All photographs and reports stay under an explicit /tmp path.
    /// Run graphically with -executeMethod ...AarisWeaponVisualAudit.Run,
    /// without -nographics or -quit. RunQuick captures all catalogue entries
    /// under daylight before the full sun/shade inspection.
    /// </summary>
    [InitializeOnLoad]
    public static class AarisWeaponVisualAudit
    {
        private const string Key = "AarisWeaponVisualAudit20261201";
        private const string NativeScene = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static IEnumerator sequence;
        private static AarisThirdPersonPlayer player;
        private static AarisWeaponInventory inventory;
        private static Camera view;
        private static Light keyLight;
        private static GameObject station;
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
            public string weapon, model_resource, visual_resource, view, lighting, file;
            public int width, height, bytes, scope_power, camera_culling_mask;
            public bool production_camera_pose, production_aim_state, production_optic_active;
            public bool overlay_canvases_reprojected, first_person_gameplay;
            public float camera_fov, luminance_range, luminance_variance;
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
            public int schema = 1;
            public string status = "running", label, unity, graphics_api, graphics_device;
            public string catalog_filter;
            public string scene = NativeScene;
            public string fixture = "Actual production player and pickup factories on a temporary elevated QA floor in Play Mode; far clip 80m excludes the native terrain below.";
            public string camera_ui_method = "Actual TPP/ADS camera pose and FOV. ScreenSpaceOverlay canvases are temporarily reprojected to this camera for render-texture readback, then restored.";
            public string scope_note = "The current game provides shoulder-camera ADS and production HUD optics. It has no FPP game mode. Near-eye images are inspection views only.";
            public string measurement_scope = "Renderer/material/index counts are subject inventory, not measured draw calls or Android performance.";
            public bool first_person_gameplay = false, quick;
            public int expected_weapons, completed_weapons, runtime_error_count, shader_error_count;
            public int expected_acceptance_frames, completed_acceptance_frames;
            public List<string> errors = new List<string>();
            public List<Frame> frames = new List<Frame>();
        }

        [Serializable] private sealed class PixelDiagnostic
        {
            public int quantized_colors, magenta_samples;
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

        private static void Begin(bool quick)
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
            sequence = null;
            SessionState.SetInt(Key + "ExitCode", passed ? 0 : 1);
            SessionState.SetInt(Key, 4);
            if (EditorApplication.isPlaying) EditorApplication.isPlaying = false;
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
                    sequence = Photographs();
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
            // A high QA platform avoids repeatedly software-rendering the
            // four native terrain tiles. The real character, animator, hands,
            // weapon factories, camera authority and HUD continue to run.
            station = new GameObject("Weapon visual audit temporary floor");
            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
            floor.name = "Temporary neutral receiver and loot floor";
            floor.transform.SetParent(station.transform, false);
            floor.transform.position = new Vector3(0f, 1000f, 0f);
            floor.transform.localScale = Vector3.one * 3f;
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            Require(shader != null, "WEAPON_AUDIT_FLOOR_SHADER");
            var paint = new Material(shader) { hideFlags = HideFlags.DontSave };
            paint.SetColor("_BaseColor", new Color(.25f, .27f, .28f, 1f));
            paint.SetFloat("_Smoothness", .16f);
            floor.GetComponent<Renderer>().sharedMaterial = paint;
            // Pose the unmodified gameplay camera over a fixed test surface
            // with both lighter and darker details behind the reticle.
            var backdrop = GameObject.CreatePrimitive(PrimitiveType.Cube);
            backdrop.name = "Weapon audit matte sight backdrop";
            backdrop.transform.SetParent(station.transform, false);
            backdrop.transform.position = new Vector3(.60f, 1001.05f, 8.5f);
            backdrop.transform.localScale = new Vector3(3.1f, 2.10f, .12f);
            backdrop.GetComponent<Collider>().enabled = false;
            backdrop.GetComponent<Renderer>().sharedMaterial = paint;
            var stripe = GameObject.CreatePrimitive(PrimitiveType.Cube);
            stripe.name = "Weapon audit dark sight reference";
            stripe.transform.SetParent(station.transform, false);
            stripe.transform.position = new Vector3(.60f, 1000.99f, 8.42f);
            stripe.transform.localScale = new Vector3(.54f, .54f, .025f);
            stripe.GetComponent<Collider>().enabled = false;
            var darkPaint = new Material(paint) { hideFlags = HideFlags.DontSave };
            darkPaint.SetColor("_BaseColor", new Color(.075f, .082f, .087f, 1f));
            stripe.GetComponent<Renderer>().sharedMaterial = darkPaint;
            var capsule = player.GetComponent<CharacterController>();
            if (capsule != null) capsule.enabled = false;
            player.transform.SetPositionAndRotation(new Vector3(0f, 1000.10f, 0f), Quaternion.identity);
            if (capsule != null) capsule.enabled = true;
            Physics.SyncTransforms();
            player.SetEditorLocomotionQAInput(Vector2.zero);
            var yaw = typeof(AarisThirdPersonPlayer).GetField("yaw", Private);
            var pitch = typeof(AarisThirdPersonPlayer).GetField("pitch", Private);
            var place = typeof(AarisThirdPersonPlayer).GetMethod("PlaceCamera", Private);
            Require(yaw != null && pitch != null && place != null, "WEAPON_AUDIT_CAMERA_ENTRYPOINTS");
            yaw.SetValue(player, 0f); pitch.SetValue(player, 8f);
            place.Invoke(player, new object[] { true });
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
                if (string.IsNullOrEmpty(report.catalog_filter) || definition.id == report.catalog_filter)
                    report.expected_weapons++;
            Require(report.expected_weapons > 0, "WEAPON_AUDIT_UNKNOWN_FILTER");
            if (!report.quick)
                foreach (var definition in doc.weapons)
                {
                    if (!string.IsNullOrEmpty(report.catalog_filter) && definition.id != report.catalog_filter) continue;
                    if (NeedsStowedAcceptance(definition.id)) report.expected_acceptance_frames++;
                    if (definition.id == "DMR") report.expected_acceptance_frames += 5;
                }
            var ids = new HashSet<string>();
            foreach (var definition in doc.weapons)
            {
                if (!string.IsNullOrEmpty(report.catalog_filter) && definition.id != report.catalog_filter) continue;
                Require(definition != null && !string.IsNullOrEmpty(definition.id) && ids.Add(definition.id), "WEAPON_AUDIT_DUPLICATE_ID");
                var spec = AarisWeaponCatalog.Get(definition.id);
                Require(spec != null && spec.Valid, "WEAPON_AUDIT_MISSING_" + definition.id);
                for (int old = 0; old < 3 && inventory.HasAnyGun; old++) inventory.TryRemove(out _);
                Require(inventory.TryPickup(new AarisWeaponState(spec, (uint)(60001 + ids.Count)), out _), "WEAPON_AUDIT_EQUIP_" + spec.id);
                for (int i = 0; i < 12; i++) yield return null;
                Require(inventory.Current != null && inventory.Current.Spec.id == spec.id, "WEAPON_AUDIT_EQUIP_NOT_CURRENT");
                var held = inventory.Current.gameObject;
                var pickupRoot = new GameObject("Weapon audit real pickup " + spec.id);
                pickupRoot.transform.position = new Vector3(2.5f, 1000.02f, 2.5f);
                var pickup = pickupRoot.AddComponent<AarisWeaponPickup>();
                Require(pickup.Initialize(new AarisWeaponState(spec, (uint)(70001 + ids.Count)), -6000 - ids.Count), "WEAPON_AUDIT_PICKUP_" + spec.id);
                // Freeze only the QA item's idle rotation, preserving the
                // production mesh pose/materials and real initialization path.
                pickup.enabled = false;
                foreach (var line in pickupRoot.GetComponentsInChildren<LineRenderer>(true)) line.enabled = false;
                for (int i = 0; i < 3; i++) yield return null;
                foreach (string light in report.quick ? new[] { "sun" } : new[] { "sun", "shade" })
                {
                    Lighting(light);
                    for (int i = 0; i < 4; i++) yield return null;
                    if (inventory.Aiming) inventory.ToggleAim();
                    for (int i = 0; i < 16; i++) yield return null;
                    Capture(spec, held, "tpp", light, true, true, null, null, 0f);
                    inventory.ToggleAim();
                    for (int i = 0; i < 20; i++) yield return null;
                    Require(inventory.Aiming, "WEAPON_AUDIT_ADS_NOT_ACTIVE_" + spec.id);
                    Capture(spec, held, "ads", light, true, true, null, null, 0f);
                    inventory.ToggleAim();
                    for (int i = 0; i < 20; i++) yield return null;
                    Bounds heldBounds = BoundsOf(held);
                    float length = Mathf.Max(heldBounds.size.x, heldBounds.size.y, heldBounds.size.z);
                    Vector3 front = heldBounds.center + new Vector3(-1f, .42f, 1.35f).normalized * Mathf.Max(.6f, length * 1.65f);
                    Capture(spec, held, "held_front_inspection", light, false, false, front, heldBounds.center, 38f);
                    if (!report.quick)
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
                    Bounds lootBounds = BoundsOf(pickupRoot);
                    float lootLength = Mathf.Max(lootBounds.size.x, lootBounds.size.y, lootBounds.size.z);
                    Vector3 top = lootBounds.center + new Vector3(-.45f, 1.4f, -.8f).normalized * Mathf.Max(.55f, lootLength * 1.8f);
                    Capture(spec, pickupRoot, "loot_top", light, false, false, top, lootBounds.center, 38f);
                    if (!report.quick)
                    {
                        Vector3 side = lootBounds.center + new Vector3(1f, .48f, .6f).normalized * Mathf.Max(.55f, lootLength * 1.8f);
                        Capture(spec, pickupRoot, "loot_side", light, false, false, side, lootBounds.center, 38f);
                    }
                    CheckShaderErrors();
                }
                if (!report.quick)
                {
                    // Advance in this guarded iterator so exceptions still
                    // reach DriveSequence and the normal failed report path.
                    IEnumerator acceptance = AcceptanceViews(spec, held);
                    while (acceptance.MoveNext()) yield return acceptance.Current;
                }
                Object.Destroy(pickupRoot);
                report.completed_weapons++;
                WriteReport();
                for (int i = 0; i < 2; i++) yield return null;
            }
            Require(report.completed_weapons == report.expected_weapons, "WEAPON_AUDIT_INCOMPLETE_CATALOG");
            Require(report.completed_acceptance_frames == report.expected_acceptance_frames,
                "WEAPON_AUDIT_INCOMPLETE_ACCEPTANCE_MATRIX");
            int expectedFrames = report.expected_weapons * (report.quick ? 4 : 14) + report.expected_acceptance_frames;
            Require(report.frames.Count == expectedFrames, "WEAPON_AUDIT_INCOMPLETE_VIEW_MATRIX");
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
            Lighting(light);
            const int width = 1280, height = 720;
            string filename = spec.id + "_" + light + "_" + label + ".png";
            string path = Path.Combine(Output, filename);
            Require(!File.Exists(path), "WEAPON_AUDIT_REFUSE_REPLACE_FRAME");
            var oldTarget = view.targetTexture;
            var oldActive = RenderTexture.active;
            var oldPosition = view.transform.position;
            var oldRotation = view.transform.rotation;
            float oldFov = view.fieldOfView, oldAspect = view.aspect;
            int oldMask = view.cullingMask;
            var canvasStates = new List<CanvasState>();
            var output = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
            Texture2D pixels = null;
            try
            {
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
                view.Render();
                RenderTexture.active = output;
                pixels = new Texture2D(width, height, TextureFormat.RGB24, false);
                pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                pixels.Apply(false);
                Color32[] colors = pixels.GetPixels32();
                int magenta = 0, sampled = 0;
                double luminanceSum = 0d, luminanceSquareSum = 0d;
                float minimumLuminance = 255f, maximumLuminance = 0f;
                var palette = new HashSet<int>();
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
                }
                float luminanceRange = maximumLuminance - minimumLuminance;
                double meanLuminance = luminanceSum / sampled;
                float luminanceVariance = (float)Math.Max(0d, luminanceSquareSum / sampled - meanLuminance * meanLuminance);
                // A dark, two-material firearm can be a valid detailed image
                // with few quantized colors. Reject uniform/near-uniform pixels
                // by measured contrast instead of assuming a colorful subject.
                bool hasPixelContrast = luminanceRange > 12f && luminanceVariance > 4f;
                Metrics subjectMetrics = Measure(subject);
                byte[] bytes = pixels.EncodeToPNG();
                File.WriteAllBytes(path, bytes);
                // Keep rejected pixels and subject coverage so a failed image
                // gate can be diagnosed without guessing or hiding the failure.
                if (magenta >= 30 || !hasPixelContrast || !gameplayPose && subjectMetrics.frustum_renderers == 0)
                    File.WriteAllText(path + ".diagnostic.json", JsonUtility.ToJson(new PixelDiagnostic
                    {
                        quantized_colors = palette.Count, magenta_samples = magenta,
                        luminance_range = luminanceRange, luminance_variance = luminanceVariance,
                        world_bounds = BoundsOf(subject), subject = Measure(subject)
                    }, true));
                if (!gameplayPose)
                    Require(subjectMetrics.frustum_renderers > 0, "WEAPON_AUDIT_SUBJECT_OUTSIDE_VIEW_" + filename);
                Require(magenta < 30, "WEAPON_AUDIT_ERROR_MAGENTA_" + filename);
                Require(hasPixelContrast, "WEAPON_AUDIT_BLANK_FRAME_" + filename);
                bool optic = OpticActive();
                if (label == "ads" && spec.scopePower >= 2)
                    Require(optic, "WEAPON_AUDIT_PRODUCTION_OPTIC_MISSING_" + spec.id);
                Require(bytes.Length > 4096, "WEAPON_AUDIT_EMPTY_PNG");
                report.frames.Add(new Frame
                {
                    weapon = spec.id, model_resource = spec.modelResource, visual_resource = spec.VisualResource, view = label,
                    lighting = light == "shade" ? "controlled open shade: direct sun zero, cooler ambient" : "controlled neutral daylight",
                    file = filename, width = width, height = height, bytes = bytes.Length,
                    scope_power = spec.scopePower, production_camera_pose = gameplayPose,
                    production_aim_state = inventory.Aiming, production_optic_active = optic,
                    overlay_canvases_reprojected = includeHud, first_person_gameplay = false,
                    camera_fov = view.fieldOfView, luminance_range = luminanceRange, luminance_variance = luminanceVariance,
                    camera_position = view.transform.position,
                    camera_euler = view.transform.eulerAngles, camera_culling_mask = view.cullingMask,
                    subject = Measure(subject),
                    context = gameplayPose ? "Production shoulder camera / ADS pose and actual runtime HUD on temporary QA floor." :
                        label.StartsWith("loot", StringComparison.Ordinal) ? "Production AarisWeaponPickup factory; QA floor and inspection camera; beacon hidden and idle spin frozen for comparison." :
                        "Production equipped gun and real animated hands; diagnostic camera only, not a gameplay camera mode."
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
