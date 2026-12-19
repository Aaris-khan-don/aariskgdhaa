#if UNITY_EDITOR
using System;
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
    /// <summary>Native physics and action-state regression cases; never saves a scene.</summary>
    [InitializeOnLoad]
    public static class AarisPlayerActionEdgeCaseQA
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly Vector3 Origin = new Vector3(10000f, 1000f, 10000f);
        private static FieldInfo Field(object target, string field) =>
            target.GetType().GetField(field, Private) ??
                throw new MissingFieldException(target.GetType().Name, field);
        private static void Set(object target, string field, object value) => Field(target, field).SetValue(target, value);
        private static T Get<T>(object target, string field) => (T)Field(target, field).GetValue(target);
        private static object Call(object target, string method, params object[] args) =>
            (target.GetType().GetMethod(method, Private) ??
                throw new MissingMethodException(target.GetType().Name, method)).Invoke(target, args);
        private static void Require(bool pass, string name)
        {
            if (!pass) throw new InvalidOperationException(name);
        }

        [MenuItem("Aaris/CI/Verify healing action races and Gloo footprint")]
        public static void Run()
        {
            string[] cases = {
                "heal-completes-once", "heal-reentrant-observer", "swap-cancels",
                "fists-cancel", "reload-cancels", "aim-cancels", "failed-swap-keeps-heal",
                "failed-reload-keeps-heal", "quick-fire-tap-cancels", "blocked-move-intent-cancels",
                "auto-sprint-intent-cancels", "damage-restored-same-frame-cancels",
                "gloo-aim-cancels", "moving-start-rejected", "reload-start-rejected",
                "footprint-flat", "footprint-ledge", "footprint-gentle-slope", "footprint-steep-step",
                "footprint-12-degrees", "footprint-30-degrees", "footprint-compound",
                "footprint-uphill", "footprint-downhill", "footprint-rough", "footprint-cliff",
                "footprint-solid", "footprint-low-blocker", "footprint-occupied", "footprint-ice",
                "footprint-player", "footprint-roof", "terrain-roll", "terrain-bump", "terrain-hole"
            };
            var report = new StringBuilder("UNITY=" + Application.unityVersion + "\nMODE=EDITOR_NATIVE_PHYSICS\n");
            Scene original = SceneManager.GetActiveScene();
            Scene temporary = default;
            float scale = Time.timeScale;
            int failures = 0;
            try
            {
                Require(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode &&
                    !EditorApplication.isCompiling, "BATCH_IDLE_EDITOR_REQUIRED");
                if (!string.IsNullOrEmpty(original.path) || original.rootCount != 0)
                {
                    temporary = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                    SceneManager.SetActiveScene(temporary);
                }
                foreach (string name in cases)
                {
                    try
                    {
                        Check(name);
                        report.AppendLine("PASS " + name);
                    }
                    catch (Exception ex)
                    {
                        failures++;
                        Exception cause = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                        report.AppendLine("FAIL " + name + " " + cause.GetType().Name + " " + cause.Message);
                    }
                }
            }
            catch (Exception ex) { failures++; report.AppendLine("FAIL setup " + ex.GetType().Name); }
            finally
            {
                Time.timeScale = scale;
                if (original.IsValid() && original.isLoaded) SceneManager.SetActiveScene(original);
                if (temporary.IsValid() && temporary.isLoaded) EditorSceneManager.CloseScene(temporary, true);
            }
            report.AppendLine("RESULT=" + (failures == 0 ? "PASS" : "FAIL"));
            string folder = Path.Combine(Path.GetTempPath(), "aaris-player-action-edge-qa");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "report.txt"), report.ToString());
            Debug.Log(report.ToString());
            EditorApplication.Exit(failures == 0 ? 0 : 1);
        }

        private static void Check(string name)
        {
            Time.timeScale = 1f;
            var root = new GameObject("Temporary player action edge QA");
            AarisOfflineGlooWall gloo = null;
            try
            {
                var floor = new GameObject("Support");
                floor.transform.SetParent(root.transform);
                floor.transform.position = Origin + Vector3.down * .5f;
                var box = floor.AddComponent<BoxCollider>();
                box.size = new Vector3(16f, 1f, 16f);
                var actor = new GameObject("Player");
                actor.transform.SetParent(root.transform);
                actor.transform.position = Origin + new Vector3(0f, .06f, -3f);
                var capsule = actor.AddComponent<CharacterController>();
                capsule.center = Vector3.up;
                capsule.height = 2f;
                capsule.radius = .3f;
                capsule.skinWidth = .02f;
                var motor = actor.AddComponent<AarisThirdPersonPlayer>();
                var cameraObject = new GameObject("Aim camera");
                cameraObject.transform.SetParent(actor.transform, false);
                cameraObject.transform.localPosition = new Vector3(0f, 1.5f, -2f);
                var camera = cameraObject.AddComponent<Camera>();
                camera.enabled = false;
                Set(motor, "followCamera", camera);
                Set(motor, "normalCameraFov", 60f);
                Set(motor, "controller", capsule);
                var battle = actor.AddComponent<AarisBattleActions>();
                Call(battle, "Awake");
                var health = actor.AddComponent<AarisOfflineHealth>();
                Set(health, "current", 100f);
                var inventory = actor.AddComponent<AarisWeaponInventory>();
                Call(inventory, "Awake");
                gloo = actor.AddComponent<AarisOfflineGlooWall>();
                Call(gloo, "Awake");
                var hud = actor.AddComponent<AarisOfflineTacticalHUD>();
                Set(hud, "motor", motor);
                Set(hud, "medicalController", capsule);
                Set(hud, "medicalBattle", battle);
                Set(hud, "medicalHealth", health);
                Set(hud, "gloo", gloo);
                Set(hud, "inventory", inventory);
                Set(hud, "medkits", 2);
                Set(inventory, "tacticalHud", hud);
                Call(gloo, "BindTacticalHud", hud);
                Physics.SyncTransforms();
                capsule.Move(Vector3.down * .2f);
                Require(capsule.isGrounded, "FIXTURE_NOT_GROUNDED");

                if (name.StartsWith("terrain-", StringComparison.Ordinal))
                {
                    actor.SetActive(false);
                    floor.SetActive(false);
                    CheckTerrainSupport(name, gloo, root);
                    return;
                }
                if (name.StartsWith("footprint-", StringComparison.Ordinal))
                {
                    actor.SetActive(false);
                    Set(gloo, "proposedPoint", Origin);
                    Set(gloo, "proposedRotation", Quaternion.identity);
                    if (name == "footprint-ledge") box.size = new Vector3(16f, 1f, .18f);
                    if (name == "footprint-gentle-slope") floor.transform.rotation = Quaternion.Euler(0f, 0f, 5f);
                    if (name == "footprint-12-degrees") floor.transform.rotation = Quaternion.Euler(0f, 0f, 12f);
                    if (name == "footprint-30-degrees") floor.transform.rotation = Quaternion.Euler(0f, 0f, -30f);
                    if (name == "footprint-compound") floor.transform.rotation = Quaternion.Euler(19f, 0f, 26f);
                    if (name == "footprint-cliff") floor.transform.rotation = Quaternion.Euler(0f, 0f, 48f);
                    if (name == "footprint-uphill" || name == "footprint-downhill")
                    {
                        float sign = name == "footprint-uphill" ? 1f : -1f;
                        floor.transform.rotation = Quaternion.Euler(-30f * sign, 0f, 0f);
                        floor.transform.position = Origin + Vector3.up * (sign * 3.4641f) - floor.transform.up * .5f;
                        box.size = new Vector3(20f, 1f, 24f);
                        actor.transform.position = Origin - Vector3.forward * 6f;
                    }
                    if (name == "footprint-steep-step" || name == "footprint-rough")
                    {
                        float height = name == "footprint-rough" ? .23f : .87f;
                        var step = new GameObject("Step", typeof(BoxCollider));
                        step.transform.SetParent(root.transform);
                        step.transform.position = Origin + new Vector3(1.65f, height * .5f, 0f);
                        step.GetComponent<BoxCollider>().size = new Vector3(1.6f, height, 4f);
                    }
                    if (name == "footprint-player") actor.transform.position = Origin + Vector3.back * .75f;
                    if (name == "footprint-solid" || name == "footprint-low-blocker" ||
                        name == "footprint-ice" || name == "footprint-roof" || name == "footprint-occupied")
                    {
                        var obstacle = new GameObject("Blocker");
                        obstacle.transform.SetParent(root.transform);
                        if (name == "footprint-occupied")
                        {
                            obstacle.transform.position = Origin + Vector3.right;
                            obstacle.AddComponent<CharacterController>().center = Vector3.up;
                        }
                        else
                        {
                            bool roof = name == "footprint-roof";
                            float height = name == "footprint-low-blocker" ? .17f : 2.1f;
                            obstacle.transform.position = Origin + new Vector3(roof ? 0f : .74f, height * .5f, 0f);
                            obstacle.AddComponent<BoxCollider>().size = new Vector3(roof ? 7f : .18f, height, 1.4f);
                            if (name == "footprint-ice") obstacle.AddComponent<AarisGlooWallHealth>();
                        }
                    }
                    Physics.SyncTransforms();
                    bool supported = (bool)Call(gloo, "TrySupportedPlacement", actor.transform.position);
                    bool valid = supported && Get<bool>(gloo, "placementValid");
                    bool expected = name == "footprint-flat" || name == "footprint-gentle-slope" ||
                        name == "footprint-12-degrees" || name == "footprint-30-degrees" ||
                        name == "footprint-compound" || name == "footprint-rough" ||
                        name == "footprint-uphill" || name == "footprint-downhill";
                    Require(valid == expected, "FOOTPRINT_ACCEPTANCE_WRONG");
                    if (expected)
                    {
                        Quaternion pose = Get<Quaternion>(gloo, "proposedRotation");
                        Require(Vector3.Dot(pose * Vector3.up, floor.transform.up) > .999f, "GRADE_MISMATCH");
                        for (int i = 0; i < 4; i++)
                        {
                            Vector3 corner = gloo.PlacementPoint + pose *
                                new Vector3((i & 1) == 0 ? -1.89f : 1.89f, 0f, i < 2 ? -.55f : .29f);
                            float gap = Vector3.Dot(floor.transform.up,
                                corner - (floor.transform.position + floor.transform.up * .5f));
                            Require(gap <= .005f && gap > -.07f, "FLOATING_OR_BURIED_ICE");
                        }
                    }
                    return;
                }

                bool gunCase = name == "swap-cancels" || name == "fists-cancel" ||
                    name == "reload-cancels" || name == "aim-cancels" ||
                    name == "failed-swap-keeps-heal" || name == "failed-reload-keeps-heal" ||
                    name == "reload-start-rejected";
                AarisEquippedGun gun = null;
                if (gunCase)
                {
                    gun = CreateGun(actor.transform, "Primary");
                    Set(inventory, "equipped", gun);
                    if (name == "swap-cancels") Set(inventory, "stowed", CreateGun(actor.transform, "Secondary"));
                }
                if (name == "moving-start-rejected") Set(motor, "moveInput", Vector2.up);
                if (name == "reload-start-rejected") Require(inventory.Reload(), "FIXTURE_RELOAD_FAILED");
                Call(hud, "StartHealing");
                if (name.EndsWith("start-rejected", StringComparison.Ordinal))
                {
                    Require(!Get<bool>(hud, "healing") && Get<int>(hud, "medkits") == 2, "START_ACCEPTED");
                    return;
                }
                Require(Get<bool>(hud, "healing"), "CHANNEL_DID_NOT_START");
                Set(hud, "healEnd", Time.time - 1f);
                switch (name)
                {
                    case "swap-cancels": Require(inventory.SwapWeapons(), "SWAP_FAILED"); break;
                    case "fists-cancel": Require(inventory.ToggleFists(), "FISTS_FAILED"); break;
                    case "reload-cancels": Require(inventory.Reload(), "RELOAD_FAILED"); break;
                    case "aim-cancels": inventory.ToggleAim(); Require(inventory.Aiming, "AIM_FAILED"); break;
                    case "failed-swap-keeps-heal": Require(!inventory.SwapWeapons(), "EMPTY_SWAP_ACCEPTED"); break;
                    case "failed-reload-keeps-heal":
                        Set(gun, "magazine", gun.Spec.magazineSize);
                        Require(!inventory.Reload(), "FULL_RELOAD_ACCEPTED");
                        break;
                    case "quick-fire-tap-cancels": battle.SetFireHeld(true); battle.SetFireHeld(false); break;
                    case "blocked-move-intent-cancels": Set(motor, "moveInput", Vector2.up); break;
                    case "auto-sprint-intent-cancels": motor.ToggleAutoSprint(); break;
                    case "damage-restored-same-frame-cancels": health.ApplyDamage(10f, null); health.RestoreHealth(10f); break;
                    case "gloo-aim-cancels":
                        var ghost = new GameObject("Temporary Gloo preview");
                        ghost.transform.SetParent(root.transform);
                        Set(gloo, "ghost", ghost);
                        Set(gloo, "ghostRenderers", new Renderer[0]);
                        gloo.BeginAim();
                        Require(gloo.Aiming, "GLOO_AIM_FAILED");
                        break;
                    case "heal-reentrant-observer": health.HealthChanged += _ => Call(hud, "UpdateHealing"); break;
                }
                // Calling the real completion path after the action also tests
                // an input that arrived on the exact timer-expiry frame.
                Call(hud, "UpdateHealing");
                bool completes = name == "heal-completes-once" || name == "heal-reentrant-observer" ||
                    name == "failed-swap-keeps-heal" || name == "failed-reload-keeps-heal";
                Require(!Get<bool>(hud, "healing"), "CHANNEL_STILL_ACTIVE");
                Require(Get<int>(hud, "medkits") == (completes ? 1 : 2), "MEDKIT_CONSUMPTION_WRONG");
                Require(Mathf.Abs(health.CurrentHealth - (completes ? 175f : 100f)) < .001f, "HEALTH_WRONG");
                Call(hud, "UpdateHealing");
                Require(Get<int>(hud, "medkits") == (completes ? 1 : 2), "STALE_CHANNEL_REPLAYED");
            }
            finally
            {
                // The fixture owns this preview. Avoid the runtime's deferred
                // Destroy from an edit-mode teardown.
                if (gloo != null) Set(gloo, "ghost", null);
                Object.DestroyImmediate(root);
            }
        }

        private const string PlayKey = "AarisPlayerActionEdgeCaseQA.Play";
        private const string NativeScene = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        private static void CheckTerrainSupport(string name, AarisOfflineGlooWall wall, GameObject root)
        {
            var data = new TerrainData { heightmapResolution = 65, size = new Vector3(16f, 12f, 16f) };
            var hill = new GameObject("Temporary rolling hillside");
            hill.transform.SetParent(root.transform);
            hill.transform.position = Origin - new Vector3(8f, 6f, 8f);
            try
            {
                float[,] heights = new float[65, 65];
                for (int z = 0; z <= 64; z++)
                for (int x = 0; x <= 64; x++)
                {
                    float u = (x - 32) * .25f, v = (z - 32) * .25f;
                    float ripple = name == "terrain-bump" ? .09f * Mathf.Sin(2.2f * u + .35f * v) : 0f;
                    heights[z, x] = .5f + (.37f * u + .12f * v + ripple) / 12f;
                }
                data.SetHeights(0, 0, heights);
                if (name == "terrain-hole") data.SetHoles(36, 27, new bool[7, 7]);
                var ground = hill.AddComponent<TerrainCollider>();
                ground.terrainData = data;
                Physics.SyncTransforms();
                for (int heading = 0; heading < 360; heading += 15)
                {
                    Quaternion yaw = Quaternion.Euler(0f, heading, 0f);
                    Vector3 feet = Origin - yaw * Vector3.forward * 3f;
                    feet.y += (feet.x - Origin.x) * .37f + (feet.z - Origin.z) * .12f;
                    Set(wall, "proposedPoint", Origin);
                    Set(wall, "proposedRotation", yaw);
                    bool supported = (bool)Call(wall, "TrySupportedPlacement", feet);
                    if (name == "terrain-hole")
                    {
                        Require(!supported, "TERRAIN_HOLE_BRIDGED");
                        break;
                    }
                    Require(supported && Get<bool>(wall, "placementValid"), "TERRAIN_REJECTED_" + heading);
                    Quaternion pose = Get<Quaternion>(wall, "proposedRotation");
                    // Independently raycast the actual rotated contact points after fitting.
                    for (int i = 0; i < 4; i++)
                    {
                        Vector3 edge = wall.PlacementPoint + pose *
                            new Vector3((i & 1) == 0 ? -1.89f : 1.89f, 0f, i < 2 ? -.55f : .29f);
                        Require(ground.Raycast(new Ray(edge + Vector3.up, Vector3.down), out RaycastHit hit, 2f)
                            && edge.y <= hit.point.y + .005f && edge.y >= hit.point.y - .47f,
                            "TERRAIN_CONTACT_LOST_" + heading);
                    }
                }
            }
            finally
            {
                Object.DestroyImmediate(hill);
                Object.DestroyImmediate(data);
            }
        }

        private static readonly string PlayFolder = Path.Combine(Path.GetTempPath(), "aaris-player-action-edge-play");
        private static readonly string[] PlayCases = {
            "due-frame-swap", "due-frame-reload", "due-frame-quick-fire-tap",
            "sampled-joystick-intent", "due-frame-gloo", "normal-expiry"
        };
        private static AarisThirdPersonPlayer playMotor;
        private static AarisBattleActions playBattle;
        private static AarisWeaponInventory playInventory;
        private static AarisOfflineTacticalHUD playHud;
        private static AarisOfflineGlooWall playGloo;
        private static AarisOfflineHealth playHealth;
        private static CharacterController playCapsule;
        private static AarisPlayerActionEdgeProbe playProbe;
        private static AarisEquippedGun playGunA, playGunB;
        private static GameObject playFixture;
        private static readonly Vector3 PlayOrigin = new Vector3(850f, 200f, 850f);
        private static int playCase, playPhase, playReadyFrame, playActionFrame;
        private static int playLastEditorFrame = -1;
        private static bool playSetup;
        private static readonly string[] MotionCases = {
            "walk", "sprint-unarmed", "sprint-armed", "crouch", "prone", "ads",
            "sprint-jump-held-release", "sprint-jump-tap-release", "blocked-crouch-jump",
            "strafe-15", "strafe-60", "strafe-alternating"
        };
        private static bool pacingActive;
        private static float previousCaptureStep, requestedStep, strafeOrigin, maxCameraError;
        private static float minimumLag, maximumLag;
        private static int strafeFailures;
        private static Vector3 shoulderAtRest;
        private static int strafeLeg;
        private static bool playMotion, motionSawAir;
        private static int motionCase, motionPhase, motionFrames, motionCappedFrames;
        private static float motionElapsed, motionRawElapsed, motionDistance, motionPeakSpeed;
        private static float motionExpectedSpeed, motionStartY, motionHeight, motionHeldHeight;
        private static float motionFirstAirSpeed, motionLastJump, motionMinDt, motionMaxDt;
        private static Vector3 motionPrevious;
        private static GameObject motionCeiling;
        private static bool playFrag, fragReceiverPlaced, fragAttackerMatches;
        private static int fragPhase, fragReadyFrame, fragFlightFrames, fragDamageEvents;
        private static float fragReadyAt, fragThrownAt, fragDeadline, fragDamageAt, fragDamageTotal, fragMaximumTravel;
        private static Vector3 fragLaunchPosition;
        private static AarisOfflineFragGrenade fragProjectile;
        private static Rigidbody fragBody;
        private static AarisOfflineHealth fragVictim;

        static AarisPlayerActionEdgeCaseQA()
        {
            EditorApplication.update += PlayTick;
            Application.logMessageReceived += PlayLog;
        }

        [MenuItem("Aaris/CI/Verify player action races and movement in actual Play Mode")]
        public static void RunPlay()
        {
            Require(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode &&
                !EditorApplication.isCompiling, "BATCH_IDLE_EDITOR_REQUIRED");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                Require(!SceneManager.GetSceneAt(i).isDirty, "UNSAVED_SCENE");
            Directory.CreateDirectory(PlayFolder);
            File.WriteAllText(Path.Combine(PlayFolder, "report.txt"),
                "UNITY=" + Application.unityVersion +
                "\nMODE=REAL_PLAY_MODE_NATIVE_SCENE\n" +
                "SCOPE=Actual Update250/300/310 and LateUpdate250/300 callbacks; " +
                "actual CharacterController displacement across Play frames on an unsaved " +
                "support fixture after native boot. Not Android FPS.\n" +
                "MOTION_TIME=Both raw frame time and motor steps are reported; the production " +
                "motor caps exceptional frame steps at 0.15 seconds.\n");
            playSetup = false;
            playLastEditorFrame = -1;
            playCase = playPhase = 0;
            playMotion = false;
            pacingActive = false;
            strafeFailures = 0;
            motionCase = motionPhase = 0;
            motionHeldHeight = 0f;
            motionCeiling = null;
            playFrag = false;
            fragProjectile = null;
            fragBody = null;
            fragVictim = null;
            playProbe = null;
            SessionState.SetString(PlayKey, "startup");
            SessionState.SetInt(PlayKey + ".errors", 0);
            SessionState.SetInt(PlayKey + ".exit", 1);
            SessionState.SetFloat(PlayKey + ".deadline", (float)EditorApplication.timeSinceStartup + 240f);
            // A fresh Unity 6000.3 project creates the Search database from
            // delayed Editor callbacks. A Play transition before those run
            // leaves SearchDatabase.EnumerateAll with an empty collection.
            EditorApplication.delayCall += () => EditorApplication.delayCall += () =>
            {
                if (SessionState.GetString(PlayKey, "") == "startup")
                    SessionState.SetString(PlayKey, "load");
            };
        }

        private static void PlayNote(string line) =>
            File.AppendAllText(Path.Combine(PlayFolder, "report.txt"), line + "\n");

        private static void PlayLog(string message, string stack, LogType type)
        {
            string state = SessionState.GetString(PlayKey, "");
            if ((state != "startup" && state != "load" && state != "starting" && state != "running") ||
                (type != LogType.Error && type != LogType.Exception && type != LogType.Assert)) return;
            SessionState.SetInt(PlayKey + ".errors", SessionState.GetInt(PlayKey + ".errors", 0) + 1);
            PlayNote("UNITY_ERROR=" + type + " " + message.Replace('\n', ' ').Replace('\r', ' '));
        }

        private static void PlayTick()
        {
            string state = SessionState.GetString(PlayKey, "");
            if (state == "") return;
            if (state == "stopping")
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetString(PlayKey, "");
                EditorApplication.Exit(SessionState.GetInt(PlayKey + ".exit", 1));
                return;
            }
            if (EditorApplication.timeSinceStartup > SessionState.GetFloat(PlayKey + ".deadline", 0f))
            { FinishPlay(false, "PLAY_DEADLINE"); return; }
            try
            {
                if (state == "startup") return;
                if (state == "load")
                {
                    if (EditorApplication.isUpdating || EditorApplication.isCompiling) return;
                    Require(SessionState.GetInt(PlayKey + ".errors", 0) == 0, "EDITOR_STARTUP_ERROR");
                    EditorSceneManager.OpenScene(NativeScene, OpenSceneMode.Single);
                    SessionState.SetString(PlayKey, "starting");
                    EditorApplication.isPlaying = true;
                    return;
                }
                if (!EditorApplication.isPlaying || Time.frameCount < 6 ||
                    playLastEditorFrame == Time.frameCount) return;
                playLastEditorFrame = Time.frameCount;
                if (SessionState.GetInt(PlayKey + ".errors", 0) != 0)
                { FinishPlay(false, "UNITY_ERROR_OBSERVED"); return; }
                if (playSetup) return;
                playMotor = Object.FindFirstObjectByType<AarisThirdPersonPlayer>();
                var director = Object.FindFirstObjectByType<AarisOfflineBRDirector>();
                if (playMotor == null || director == null || playMotor.AimCamera == null) return;
                playHud = playMotor.GetComponent<AarisOfflineTacticalHUD>();
                playInventory = playMotor.GetComponent<AarisWeaponInventory>();
                playBattle = playMotor.GetComponent<AarisBattleActions>();
                playGloo = playMotor.GetComponent<AarisOfflineGlooWall>();
                playHealth = playMotor.GetComponent<AarisOfflineHealth>();
                playCapsule = playMotor.GetComponent<CharacterController>();
                var drop = playMotor.GetComponent<AarisOfflineDrop>();
                if (playHud == null || !Get<bool>(playHud, "initialized") || playInventory == null ||
                    playBattle == null || playGloo == null || playHealth == null || drop == null) return;
                director.enabled = false;
                if (!drop.HasLanded)
                {
                    drop.OnAction();
                    // Seed the state left by the last aerial drag. No physical
                    // touchscreen is required for this ownership transition.
                    var lastTouch = new Vector2(531f, 207f);
                    Set(drop, "lookFinger", 17);
                    Set(drop, "lastLookPosition", lastTouch);
                    Call(drop, "Land");
                    Require(Get<int>(playMotor, "lookFinger") == 17 &&
                        Get<Vector2>(playMotor, "lastLookPosition") == lastTouch &&
                        Get<int>(drop, "lookFinger") == -1 &&
                        Get<int>(playMotor, "moveFinger") == -1, "LANDING_LOST_ACTIVE_LOOK");
                }
                Require(drop.HasLanded && playMotor.enabled, "REAL_LANDING_HANDOFF_FAILED");
                playFixture = new GameObject("Temporary player edge Play fixture");
                var floor = new GameObject("Native grounded support", typeof(BoxCollider));
                floor.transform.SetParent(playFixture.transform);
                floor.transform.position = PlayOrigin + Vector3.down * .5f;
                floor.GetComponent<BoxCollider>().size = new Vector3(16f, 1f, 64f);
                playCapsule.enabled = false;
                playMotor.transform.SetPositionAndRotation(PlayOrigin + Vector3.up * .08f, Quaternion.identity);
                playCapsule.enabled = true;
                Set(playMotor, "horizontalVelocity", Vector3.zero);
                Set(playMotor, "verticalVelocity", -1f);
                Set(playMotor, "yaw", 0f);
                Set(playMotor, "pitch", 12f);
                playMotor.CancelAutoSprint();
                playMotor.SetEditorLocomotionQAInput(Vector2.zero);
                playMotor.ResetCameraAfterVehicle();
                playGunA = CreateGun(playMotor.transform, "QA primary");
                playGunB = CreateGun(playMotor.transform, "QA secondary");
                Set(playInventory, "weaponRoot", null);
                Set(playInventory, "stowedRoot", null);
                Set(playInventory, "tacticalHud", playHud);
                Call(playGloo, "BindTacticalHud", playHud);
                playProbe = playFixture.AddComponent<AarisPlayerActionEdgeProbe>();
                AarisPlayerActionEdgeProbe.FrameUpdate = PlayUpdate;
                AarisPlayerActionEdgeProbe.FrameLateUpdate = PlayLateUpdate;
                playCase = playPhase = 0;
                playReadyFrame = Time.frameCount + 5;
                playSetup = true;
                Physics.SyncTransforms();
                SessionState.SetString(PlayKey, "running");
                PlayNote("PASS native scene initialized, real drop handed control back, frame=" + Time.frameCount);
            }
            catch (Exception ex) { FinishPlay(false, PlayCause(ex)); }
        }

        private static string PlayCause(Exception ex)
        {
            Exception cause = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
            return cause.GetType().Name + ":" + cause.Message;
        }

        private static void PlayUpdate()
        {
            if (SessionState.GetString(PlayKey, "") != "running") return;
            try
            {
                Require(Time.frameCount == playProbe.ObservedUpdateFrame, "REAL_UPDATE_NOT_OBSERVED");
                if (playFrag) return;
                if (playMotion) return; // Actual motor Update has already run; sample it in LateUpdate.
                if (Time.frameCount < playReadyFrame) return;
                if (playPhase == 0)
                {
                    Require(playCapsule.isGrounded, "PLAYER_NOT_GROUNDED");
                    playMotor.SetEditorLocomotionQAInput(Vector2.zero);
                    playMotor.CancelAutoSprint();
                    Set(playMotor, "moveInput", Vector2.zero);
                    Set(playMotor, "horizontalVelocity", Vector3.zero);
                    playBattle.SetFireHeld(false);
                    Set(playBattle, "lastPunchTime", -10f);
                    Set(playBattle, "punchContactTime", -1f);
                    Set(playBattle, "nextAttack", 0f);
                    playGloo.CancelAim();
                    Set(playInventory, "aiming", false);
                    Set(playInventory, "fistMode", false);
                    Set(playInventory, "equipped", playGunA);
                    Set(playInventory, "stowed", playGunB);
                    Set(playGunA, "reloading", false);
                    Set(playGunA, "magazine", 10);
                    Set(playGunA, "reserve", 60);
                    Set(playGunB, "reloading", false);
                    playGunA.enabled = true;
                    playGunB.enabled = false;
                    playBattle.Equip(null); // Quick tap uses a real punch, avoiding weapon-art setup.
                    Set(playHealth, "current", 100f);
                    Set(playHud, "medkits", 2);
                    Call(playHud, "StopHealing");
                    Call(playHud, "StartHealing");
                    Require(Get<bool>(playHud, "healing"), "CHANNEL_NOT_STARTED");
                    Set(playHud, "healEnd", float.MaxValue);
                    if (PlayCases[playCase] == "sampled-joystick-intent")
                        playMotor.SetEditorLocomotionQAInput(Vector2.up);
                    playPhase = 1;
                    return;
                }
                if (playPhase != 2) return;
                // HUD.Update250 has executed. The expired kit must still wait
                // for this frame's input owner before LateUpdate250 resolves it.
                Require(Get<bool>(playHud, "healing") && playHealth.CurrentHealth == 100f,
                    "HEAL_COMPLETED_BEFORE_FRAME_INPUT");
                string name = PlayCases[playCase];
                if (name == "due-frame-swap") Require(playInventory.SwapWeapons(), "SWAP_REJECTED");
                else if (name == "due-frame-reload") Require(playInventory.Reload(), "RELOAD_REJECTED");
                else if (name == "due-frame-quick-fire-tap")
                { playBattle.SetFireHeld(true); playBattle.SetFireHeld(false); }
                else if (name == "sampled-joystick-intent")
                    Require((bool)typeof(AarisThirdPersonPlayer).GetProperty("HasLocomotionIntent", Private)
                        .GetValue(playMotor), "REAL_INPUT_NOT_SAMPLED");
                else if (name == "due-frame-gloo")
                { playGloo.BeginAim(); Require(playGloo.Aiming, "GLOO_REJECTED"); }
                playActionFrame = Time.frameCount;
                playPhase = 3;
            }
            catch (Exception ex) { FinishPlay(false, PlayCause(ex)); }
        }

        private static void PlayLateUpdate()
        {
            if (SessionState.GetString(PlayKey, "") != "running") return;
            try
            {
                Require(playProbe.ObservedLateFrame == Time.frameCount, "REAL_LATE_UPDATE_NOT_OBSERVED");
                if (playFrag) { FragLateUpdate(); return; }
                if (playMotion) { MotionLateUpdate(); return; }
                if (playPhase == 1)
                {
                    // Arm expiry after the current frame's real HUD LateUpdate,
                    // so it is already due when the next HUD.Update250 executes.
                    Set(playHud, "healEnd", Time.time);
                    playPhase = 2;
                    return;
                }
                if (playPhase != 3) return;
                Require(playActionFrame == Time.frameCount, "INPUT_AND_CHECK_DIFFERENT_FRAME");
                bool completes = PlayCases[playCase] == "normal-expiry";
                Require(!Get<bool>(playHud, "healing"), "CHANNEL_DID_NOT_RESOLVE_IN_LATE_UPDATE");
                Require(Get<int>(playHud, "medkits") == (completes ? 1 : 2), "MEDKIT_RESULT_WRONG");
                Require(Mathf.Abs(playHealth.CurrentHealth - (completes ? 175f : 100f)) < .001f, "HEALTH_RESULT_WRONG");
                PlayNote("PASS " + PlayCases[playCase] + " actual-update-and-late-frame=" + Time.frameCount);
                playMotor.SetEditorLocomotionQAInput(Vector2.zero);
                Set(playMotor, "moveInput", Vector2.zero);
                Set(playMotor, "horizontalVelocity", Vector3.zero);
                if (++playCase == PlayCases.Length)
                {
                    // Native Physics is live in this same Play session. The
                    // centre-only ledge has ground but cannot support the wall depth.
                    var ledge = new GameObject("Temporary narrow Gloo support", typeof(BoxCollider));
                    ledge.transform.SetParent(playFixture.transform);
                    Vector3 point = PlayOrigin + Vector3.right * 20f;
                    ledge.transform.position = point + Vector3.down * .5f;
                    ledge.GetComponent<BoxCollider>().size = new Vector3(6f, 1f, .18f);
                    Set(playGloo, "proposedPoint", point);
                    Set(playGloo, "proposedRotation", Quaternion.identity);
                    Physics.SyncTransforms();
                    object[] center = { point, point.y, 0f };
                    Require((bool)Call(playGloo, "TryFindSupport", center), "LEDGE_CENTER_MISSING");
                    object[] footprint = { (float)center[2], 0f, 0f };
                    Require(!(bool)Call(playGloo, "TryFindFootprintSupport", footprint), "LEDGE_ACCEPTED");
                    PlayNote("PASS native-Play-Gloo-ledge-rejection");
                    playMotion = true;
                    motionCase = 0;
                    BeginMotionCase();
                    return;
                }
                playPhase = 0;
                playReadyFrame = Time.frameCount + 3;
            }
            catch (Exception ex) { FinishPlay(false, PlayCause(ex)); }
        }

        // Each sample comes from the saved player's real Update/CharacterController.Move.
        // The Editor-only input override replaces only the joystick value. Movement Update,
        // stance interpolation, jump integration and CharacterController.Move run normally.
        private static void BeginMotionCase()
        {
            if (motionCeiling != null)
            {
                motionCeiling.SetActive(false);
                Object.Destroy(motionCeiling);
                motionCeiling = null;
            }
            playMotor.SetJumpHeld(false);
            playMotor.CancelAutoSprint();
            playMotor.SetEditorLocomotionQAInput(Vector2.zero);
            playBattle.SetFireHeld(false);
            playGloo.CancelAim();
            if (playInventory.Aiming) playInventory.ToggleAim();
            Set(playInventory, "fistMode", false);
            Set(playInventory, "equipped", playGunA);
            Set(playInventory, "stowed", playGunB);
            Set(playGunA, "reloading", false);
            playGunA.enabled = true;
            playGunB.enabled = false;
            playBattle.Equip(playGunA);
            string name = MotionCases[motionCase];
            if (name != "sprint-armed" && name != "ads")
                Require(playInventory.ToggleFists(), "MOTION_FISTS_REJECTED");
            Require(playBattle.TryStand(), "MOTION_RESET_STAND_REJECTED");
            playCapsule.enabled = false;
            playMotor.transform.SetPositionAndRotation(PlayOrigin + Vector3.up * .08f, Quaternion.identity);
            playCapsule.enabled = true;
            playMotor.ResetCameraAfterVehicle();
            Set(playMotor, "yaw", 0f);
            Physics.SyncTransforms();
            motionExpectedSpeed = name == "sprint-unarmed" || name.StartsWith("sprint-jump-", StringComparison.Ordinal)
                ? 6.5f : name == "sprint-armed" ? 5.7f : name == "crouch" ? 2.4f :
                name == "prone" ? 1.1f : name == "ads" ? 2.2f : name == "blocked-crouch-jump" ? 0f : 4.2f;
            motionPhase = 0;
            ResetMotionSample();
        }

        private static void ResetMotionSample()
        {
            motionElapsed = motionRawElapsed = motionDistance = motionPeakSpeed = 0f;
            motionFrames = motionCappedFrames = 0;
            motionMinDt = float.PositiveInfinity;
            motionMaxDt = 0f;
            motionPrevious = playMotor.transform.position;
            motionStartY = motionPrevious.y;
        }

        private static void MotionLateUpdate()
        {
            float rawDt = Time.deltaTime;
            if (rawDt <= 0f) return;
            float motorDt = Mathf.Min(rawDt, .15f);
            Vector3 position = playMotor.transform.position;
            Vector3 delta = position - motionPrevious;
            motionPrevious = position;
            float travel = new Vector2(delta.x, delta.z).magnitude;
            float speed = travel / motorDt;
            motionElapsed += motorDt;
            motionRawElapsed += rawDt;
            motionFrames++;
            motionCappedFrames += rawDt > .15001f ? 1 : 0;
            motionMinDt = Mathf.Min(motionMinDt, rawDt);
            motionMaxDt = Mathf.Max(motionMaxDt, rawDt);
            motionDistance += travel;
            motionPeakSpeed = Mathf.Max(motionPeakSpeed, speed);
            string name = MotionCases[motionCase];
            Require(playMotor.isActiveAndEnabled && playCapsule.enabled, "MOTION_AUTHORITY_LOST");
            Require(!float.IsNaN(position.sqrMagnitude) && !float.IsInfinity(position.sqrMagnitude),
                "MOTION_NONFINITE_POSITION");

            if (motionPhase == 0)
            {
                Require(motionElapsed < 2f, "MOTION_RESET_DID_NOT_SETTLE " + name);
                if (motionFrames < 3 || !playCapsule.isGrounded || playBattle.IsStanceTransitioning) return;
                if (name.StartsWith("strafe-", StringComparison.Ordinal))
                {
                    previousCaptureStep = Time.captureDeltaTime;
                    pacingActive = true;
                    strafeOrigin = position.x;
                    shoulderAtRest = playMotor.AimCamera.transform.position - position;
                    maxCameraError = 0f;
                    minimumLag = float.PositiveInfinity;
                    maximumLag = float.NegativeInfinity;
                    strafeLeg = 0;
                    motionPhase = 6;
                    ResetMotionSample();
                    playMotor.SetEditorLocomotionQAInput(Vector2.right);
                    SetStrafeStep(name);
                    return;
                }
                if (name.StartsWith("sprint-", StringComparison.Ordinal) || name == "ads" ||
                    name == "crouch" || name == "prone")
                    playMotor.ToggleAutoSprint();
                if (name == "crouch" || name == "prone" || name == "blocked-crouch-jump")
                {
                    var stance = name == "prone" ? AarisBattleActions.PlayerStance.Prone :
                        AarisBattleActions.PlayerStance.Crouching;
                    Require(playBattle.TrySetStance(stance), "MOTION_STANCE_REJECTED " + name);
                    Require(!playMotor.IsAutoSprinting, "LOW_STANCE_RETAINED_SPRINT " + name);
                }
                if (name == "ads")
                {
                    Require(playMotor.IsAutoSprinting, "ADS_SPRINT_SETUP_FAILED");
                    playInventory.ToggleAim();
                    Require(playInventory.Aiming && !playMotor.IsAutoSprinting, "ADS_DID_NOT_CANCEL_SPRINT");
                }
                playMotor.SetEditorLocomotionQAInput(name == "blocked-crouch-jump" ? Vector2.zero : Vector2.up);
                motionPhase = 1;
                ResetMotionSample();
                return;
            }

            if (motionPhase == 1)
            {
                Require(motionElapsed < 2f, "MOTION_GAIT_DID_NOT_SETTLE " + name);
                if (motionElapsed < .85f || motionFrames < 6 || playBattle.IsStanceTransitioning) return;
                Require(playCapsule.isGrounded, "MOTION_WARMUP_LEFT_SUPPORT " + name);
                if (name.StartsWith("sprint-jump-", StringComparison.Ordinal))
                {
                    Require(speed >= 6.25f && speed <= 6.75f, "JUMP_TAKEOFF_SPRINT_SPEED_WRONG");
                    motionSawAir = false;
                    motionHeight = motionFirstAirSpeed = 0f;
                    playMotor.SetJumpHeld(true);
                    playMotor.CancelAutoSprint();
                    playMotor.SetEditorLocomotionQAInput(Vector2.zero);
                    motionPhase = 4;
                }
                else if (name == "blocked-crouch-jump")
                {
                    motionCeiling = new GameObject("Temporary low jump ceiling", typeof(BoxCollider));
                    motionCeiling.transform.SetParent(playFixture.transform);
                    motionCeiling.transform.position = new Vector3(position.x, playCapsule.bounds.max.y + .25f, position.z);
                    motionCeiling.GetComponent<BoxCollider>().size = new Vector3(6f, .3f, 6f);
                    Physics.SyncTransforms();
                    motionLastJump = playMotor.LastJumpStartedTime;
                    playMotor.SetJumpHeld(true);
                    motionPhase = 5;
                }
                else motionPhase = 2;
                ResetMotionSample();
                return;
            }

            if (motionPhase == 2)
            {
                Require(playCapsule.isGrounded && Mathf.Abs(position.y - motionStartY) < .08f,
                    "MOTION_FLOATED_OR_LOST_GROUND " + name);
                Require(speed <= motionExpectedSpeed + .25f, "MOTION_FRAME_SPEED_SPIKE " + name);
                if (motionElapsed < .55f || motionFrames < 6) return;
                float mean = motionDistance / motionElapsed;
                Require(Mathf.Abs(mean - motionExpectedSpeed) <= Mathf.Max(.08f, motionExpectedSpeed * .04f),
                    "MOTION_MEAN_SPEED_WRONG " + name + "=" + mean);
                PlayNote("PASS motion-" + name + " mean-mps=" + mean.ToString("F3") +
                    " raw-time-mps=" + (motionDistance / motionRawElapsed).ToString("F3") +
                    " peak-mps=" + motionPeakSpeed.ToString("F3") + " " + MotionTiming());
                BeginReleaseSample();
                return;
            }

            if (motionPhase == 3)
            {
                Require(playCapsule.isGrounded, "RELEASE_LEFT_GROUND " + name);
                Require(speed <= motionExpectedSpeed + .25f, "RELEASE_ACCELERATED " + name);
                if (motionElapsed < .8f || motionFrames < 4) return;
                // Allow for contact resolution around the continuous stopping distance.
                float budget = motionExpectedSpeed * motionExpectedSpeed / (2f * 19f) + .15f;
                Require(travel < .005f && motionDistance <= budget,
                    "RELEASE_KEPT_SLIDING " + name + " drift=" + motionDistance);
                PlayNote("PASS release-" + name + " drift-m=" + motionDistance.ToString("F3") +
                    " final-step-m=" + travel.ToString("F4") + " " + MotionTiming());
                NextMotionCase();
                return;
            }

            if (motionPhase == 4)
            {
                Require(motionElapsed < 2f, "JUMP_DID_NOT_LAND " + name);
                motionHeight = Mathf.Max(motionHeight, position.y - motionStartY);
                Require(motionHeight <= 1.12f && speed <= 6.75f, "JUMP_SPEED_OR_HEIGHT_SPIKE " + name);
                if (!playCapsule.isGrounded && !motionSawAir)
                {
                    motionSawAir = true;
                    motionFirstAirSpeed = speed;
                    Require(speed >= 5f, "JOYSTICK_RELEASE_ERASED_TAKEOFF_MOMENTUM");
                    if (name == "sprint-jump-tap-release") playMotor.SetJumpHeld(false);
                }
                if (!motionSawAir || !playCapsule.isGrounded) return;
                Require(motionHeight >= .45f && motionDistance >= 1.5f, "JUMP_ARC_OR_MOMENTUM_TOO_SMALL " + name);
                if (name == "sprint-jump-held-release")
                {
                    Require(motionHeight >= .72f, "HELD_JUMP_TOO_LOW");
                    motionHeldHeight = motionHeight;
                }
                else Require(motionHeight <= motionHeldHeight + .05f, "EARLY_JUMP_RELEASE_ADDED_HEIGHT");
                PlayNote("PASS motion-" + name + " apex-m=" + motionHeight.ToString("F3") +
                    " first-air-mps=" + motionFirstAirSpeed.ToString("F3") +
                    " travel-m=" + motionDistance.ToString("F3") + " " + MotionTiming());
                BeginReleaseSample();
                return;
            }

            if (motionPhase == 6)
            {
                SampleStrafe(name, position, rawDt);
                return;
            }
            Require(motionPhase == 5, "UNKNOWN_MOTION_PHASE");
            Require(playBattle.Stance == AarisBattleActions.PlayerStance.Crouching &&
                playCapsule.isGrounded && Mathf.Abs(position.y - motionStartY) < .05f &&
                playMotor.LastJumpStartedTime == motionLastJump, "LOW_CEILING_JUMP_ESCAPED");
            if (motionElapsed < .45f || motionFrames < 4) return;
            PlayNote("PASS motion-blocked-crouch-jump " + MotionTiming());
            playMotor.SetJumpHeld(false);
            NextMotionCase();
        }

        // Drive the real motor and camera with identical one-second inputs.
        // A 15 Hz step and a 60 Hz step together divide one second exactly.
        private static void SetStrafeStep(string name)
        {
            bool slow = name == "strafe-15" ||
                (name == "strafe-alternating" && motionFrames % 2 == 0);
            requestedStep = slow ? 1f / 15f : 1f / 60f;
            Time.captureDeltaTime = requestedStep;
        }

        private static void SampleStrafe(string name, Vector3 position, float rawDt)
        {
            Require(playCapsule.isGrounded && Mathf.Abs(rawDt - requestedStep) < .0001f,
                "STRAFE_SUPPORT_OR_CLOCK " + name);
            Vector3 error = playMotor.AimCamera.transform.position - position - shoulderAtRest;
            error.y = 0f;
            maxCameraError = Mathf.Max(maxCameraError, error.magnitude);
            // Isolate oscillation during constant-speed travel from lag at
            // start, reversal and release. All three share the same yaw.
            if (strafeLeg == 0 && motionElapsed >= .5f)
            {
                minimumLag = Mathf.Min(minimumLag, error.x);
                maximumLag = Mathf.Max(maximumLag, error.x);
            }
            if (motionElapsed >= .9999f)
            {
                float speed = playMotor.JogSpeedMetresPerSecond;
                float brakeTime = speed / playMotor.HorizontalBrakingMetresPerSecondSquared;
                float rampTime = speed / playMotor.HorizontalAccelerationMetresPerSecondSquared;
                float expected = strafeLeg == 0 ? speed * (1f - .5f * rampTime) :
                    strafeLeg == 1 ? speed * (1.5f * brakeTime + .5f * rampTime - 1f) :
                    -.5f * speed * brakeTime;
                float actual = position.x - strafeOrigin;
                float spread = maximumLag - minimumLag;
                bool passed = Mathf.Abs(motionElapsed - 1f) < .0002f &&
                    Mathf.Abs(actual - expected) < .006f && maxCameraError < .006f &&
                    spread >= 0f && spread < .003f;
                PlayNote(name + " leg=" + strafeLeg + " travel-m=" + actual.ToString("F4") +
                    " expected-m=" + expected.ToString("F4") + " shoulder-error-m=" +
                    maxCameraError.ToString("F4") + " steady-spread-m=" + spread.ToString("F4") +
                    (passed ? " PASS " : " FAIL ") + MotionTiming());
                // Preserve every timing sample for A/B comparison, then fail
                // the entire run if even a single leg missed its tolerance.
                if (!passed) strafeFailures++;
                if (++strafeLeg == 3)
                {
                    RestoreStrafeClock();
                    NextMotionCase();
                    return;
                }
                strafeOrigin = position.x;
                playMotor.SetEditorLocomotionQAInput(strafeLeg == 1 ? Vector2.left : Vector2.zero);
                ResetMotionSample();
            }
            SetStrafeStep(name);
        }

        private static void RestoreStrafeClock()
        {
            if (!pacingActive) return;
            Time.captureDeltaTime = previousCaptureStep;
            pacingActive = false;
        }

        private static string MotionTiming() => "frames=" + motionFrames +
            " motor-seconds=" + motionElapsed.ToString("F3") +
            " raw-seconds=" + motionRawElapsed.ToString("F3") +
            " raw-dt-min=" + motionMinDt.ToString("F4") +
            " raw-dt-max=" + motionMaxDt.ToString("F4") + " capped-frames=" + motionCappedFrames;

        private static void BeginReleaseSample()
        {
            playMotor.SetJumpHeld(false);
            playMotor.CancelAutoSprint();
            playMotor.SetEditorLocomotionQAInput(Vector2.zero);
            motionPhase = 3;
            ResetMotionSample();
        }

        private static void NextMotionCase()
        {
            if (++motionCase < MotionCases.Length) BeginMotionCase();
            else
            {
                Require(strafeFailures == 0, "STRAFE_TRAVEL_OR_CAMERA_DRIFT legs=" + strafeFailures);
                BeginFragCases();
            }
        }

        private static void BeginFragCases()
        {
            playMotion = false;
            playFrag = true;
            fragPhase = fragDamageEvents = fragFlightFrames = 0;
            fragDamageAt = fragDamageTotal = fragMaximumTravel = 0f;
            fragAttackerMatches = true;
            fragReceiverPlaced = false;
            if (motionCeiling != null)
            {
                motionCeiling.SetActive(false);
                Object.Destroy(motionCeiling);
                motionCeiling = null;
            }
            playMotor.SetJumpHeld(false);
            playMotor.CancelAutoSprint();
            playMotor.SetEditorLocomotionQAInput(Vector2.zero);
            playBattle.SetFireHeld(false);
            if (playInventory.Aiming) playInventory.ToggleAim();
            playGloo.CancelAim();
            Require(playBattle.TryStand(), "FRAG_STAND_REJECTED");
            Set(playHealth, "current", 100f);
            Set(playHud, "medkits", 2);
            Set(playHud, "fragGrenades", 2);
            Set(playHud, "nextThrow", 0f);
            Call(playHud, "StopHealing");
            // Keep the actual projectile above a flat native floor for its
            // complete flight; no transform, velocity or fuse is changed after launch.
            playFixture.transform.Find("Native grounded support").GetComponent<BoxCollider>()
                .size = new Vector3(16f, 1f, 160f);
            Physics.SyncTransforms();
            Require(Object.FindObjectsByType<AarisOfflineFragGrenade>(FindObjectsSortMode.None).Length == 0,
                "FRAG_FIXTURE_HAS_OLD_PROJECTILE");
            fragReadyAt = Time.time + .45f;
        }

        private static void FragLateUpdate()
        {
            if (fragPhase == 0)
            {
                Require(Time.time < fragReadyAt + 2f, "FRAG_STAND_DID_NOT_SETTLE");
                if (Time.time < fragReadyAt || playBattle.IsStanceTransitioning || !playCapsule.isGrounded) return;
                Call(playHud, "StartHealing");
                Require(Get<bool>(playHud, "healing"), "FRAG_BLOCKED_HEAL_DID_NOT_START");
                Vector3 flat = Vector3.ProjectOnPlane(playMotor.AimCamera.transform.forward, Vector3.up).normalized;
                Require(flat.sqrMagnitude > .9f, "FRAG_AIM_SETUP_INVALID");
                Bounds bounds = playCapsule.bounds;
                Vector3 hand = new Vector3(bounds.center.x, bounds.min.y + bounds.size.y * .7f, bounds.center.z);
                var blocker = new GameObject("Temporary blocked grenade release", typeof(BoxCollider));
                blocker.transform.SetParent(playFixture.transform);
                blocker.transform.SetPositionAndRotation(hand + flat * .55f, Quaternion.LookRotation(flat));
                blocker.GetComponent<BoxCollider>().size = new Vector3(.8f, .8f, .12f);
                Physics.SyncTransforms();
                playHud.ThrowFrag();
                Require(Get<int>(playHud, "fragGrenades") == 2 && Get<int>(playHud, "medkits") == 2 &&
                    Get<bool>(playHud, "healing") && Get<float>(playHud, "nextThrow") == 0f &&
                    Object.FindObjectsByType<AarisOfflineFragGrenade>(FindObjectsSortMode.None).Length == 0,
                    "BLOCKED_FRAG_CONSUMED_OR_INTERRUPTED_HEAL");
                PlayNote("PASS grenade-blocked-release-preserves-inventory-and-healing frame=" + Time.frameCount);
                blocker.SetActive(false);
                Object.Destroy(blocker);
                Physics.SyncTransforms();
                fragPhase = 1;
                fragReadyFrame = Time.frameCount + 1;
                return;
            }

            if (fragPhase == 1)
            {
                if (Time.frameCount < fragReadyFrame) return;
                Require(Get<bool>(playHud, "healing"), "FRAG_CHANNEL_LOST_BEFORE_ACCEPTED_THROW");
                playHud.ThrowFrag();
                var grenades = Object.FindObjectsByType<AarisOfflineFragGrenade>(FindObjectsSortMode.None);
                Require(grenades.Length == 1 && Get<int>(playHud, "fragGrenades") == 1 &&
                    Get<int>(playHud, "medkits") == 2 && !Get<bool>(playHud, "healing") &&
                    Mathf.Abs(playHealth.CurrentHealth - 100f) < .001f,
                    "ACCEPTED_FRAG_COUNT_OR_HEAL_CANCELLATION_WRONG");
                fragProjectile = grenades[0];
                fragBody = fragProjectile.GetComponent<Rigidbody>();
                fragThrownAt = Time.time;
                fragDeadline = Get<float>(fragProjectile, "detonateAt");
                Require(fragBody != null && !fragBody.isKinematic && fragBody.linearVelocity.magnitude > 10f &&
                    Get<bool>(fragProjectile, "armed") && !Get<bool>(fragProjectile, "detonated") &&
                    Mathf.Abs(Get<float>(fragProjectile, "fuseSeconds") - 3f) < .001f &&
                    Mathf.Abs(fragDeadline - fragThrownAt - 3f) < .001f,
                    "FRAG_REAL_LAUNCH_OR_THREE_SECOND_FUSE_WRONG");
                fragLaunchPosition = fragBody.position;

                // A rejected cooldown tap is a distinct case: create a fresh
                // valid heal and prove the failed throw leaves it intact.
                Call(playHud, "StartHealing");
                Require(Get<bool>(playHud, "healing"), "FRAG_COOLDOWN_HEAL_DID_NOT_START");
                playHud.ThrowFrag();
                Require(Get<bool>(playHud, "healing") && Get<int>(playHud, "fragGrenades") == 1 &&
                    Get<int>(playHud, "medkits") == 2 &&
                    Object.FindObjectsByType<AarisOfflineFragGrenade>(FindObjectsSortMode.None).Length == 1,
                    "COOLDOWN_FRAG_CONSUMED_OR_INTERRUPTED_HEAL");
                PlayNote("PASS grenade-cooldown-rejection-preserves-inventory-and-healing frame=" + Time.frameCount);
                Call(playHud, "StopHealing");
                fragPhase = 2;
                return;
            }

            if (fragPhase == 2)
            {
                if (fragDamageEvents > 0)
                {
                    Require(fragReceiverPlaced && fragDamageEvents == 1 && fragAttackerMatches,
                        "FRAG_DAMAGE_COUNT_OR_ATTACKER_WRONG");
                    Require(fragDamageAt >= fragDeadline - .0001f &&
                        fragDamageAt - fragDeadline <= Mathf.Max(.15f, Time.deltaTime + .035f),
                        "FRAG_FUSE_EARLY_OR_LATE");
                    Require(fragFlightFrames >= 4 && fragMaximumTravel > 1f &&
                        fragDamageTotal > 0f && fragDamageTotal <= 135.001f &&
                        Mathf.Abs(fragVictim.CurrentHealth - (200f - fragDamageTotal)) < .005f,
                        "FRAG_FLIGHT_OR_DAMAGE_RESULT_WRONG");
                    fragPhase = 3;
                    return;
                }
                Require(Time.time <= fragDeadline + .4f, "FRAG_FUSE_DID_NOT_DAMAGE_CONTROLLED_RECEIVER");
                Require(fragProjectile != null && fragBody != null && !Get<bool>(fragProjectile, "detonated"),
                    "FRAG_DISAPPEARED_WITHOUT_DAMAGE");
                fragFlightFrames++;
                fragMaximumTravel = Mathf.Max(fragMaximumTravel, (fragBody.position - fragLaunchPosition).magnitude);
                float remaining = fragDeadline - Time.time;
                if (!fragReceiverPlaced && remaining <= .55f)
                {
                    Require(remaining > 0f, "FRAG_RECEIVER_SETUP_MISSED_FUSE");
                    // Place this stationary receiver once from the real body's
                    // late-flight position/velocity. The projectile stays under
                    // ordinary PhysX motion and its original Update-owned timer.
                    Vector3 horizontal = fragBody.linearVelocity; horizontal.y = 0f;
                    Vector3 expected = fragBody.position + horizontal * remaining + Vector3.right * 1.5f + Vector3.up * .65f;
                    var receiver = new GameObject("Temporary two-collider grenade victim", typeof(AarisOfflineHealth));
                    receiver.transform.SetParent(playFixture.transform);
                    receiver.transform.position = expected;
                    fragVictim = receiver.GetComponent<AarisOfflineHealth>();
                    for (int i = 0; i < 2; i++)
                    {
                        var shape = new GameObject("Blast receiver " + i, typeof(BoxCollider));
                        shape.transform.SetParent(receiver.transform, false);
                        shape.transform.localPosition = new Vector3(i == 0 ? -.15f : .15f, 0f, i * .1f);
                        shape.GetComponent<BoxCollider>().size = new Vector3(.7f, 1f, .7f);
                    }
                    fragVictim.Damaged += FragVictimDamaged;
                    fragReceiverPlaced = true;
                    Physics.SyncTransforms();
                }
                return;
            }

            Require(fragPhase == 3 && fragDamageEvents == 1 && fragAttackerMatches &&
                Mathf.Abs(fragVictim.CurrentHealth - (200f - fragDamageTotal)) < .005f,
                "FRAG_EXPLOSION_APPLIED_DAMAGE_TWICE");
            if (Time.time < fragDamageAt + .45f) return;
            Require(fragProjectile == null &&
                Object.FindObjectsByType<AarisOfflineFragGrenade>(FindObjectsSortMode.None).Length == 0 &&
                Get<int>(playHud, "fragGrenades") == 1 && Get<int>(playHud, "medkits") == 2,
                "FRAG_PROJECTILE_OR_INVENTORY_NOT_SETTLED");
            PlayNote("PASS grenade-accepted-throw-actual-flight-fuse-and-single-explosion " +
                "flight-frames=" + fragFlightFrames + " travel-m=" + fragMaximumTravel.ToString("F3") +
                " fuse-seconds=" + (fragDamageAt - fragThrownAt).ToString("F4") +
                " fuse-lateness=" + (fragDamageAt - fragDeadline).ToString("F4") +
                " damage=" + fragDamageTotal.ToString("F3") + " damage-events=" + fragDamageEvents);
            FinishPlay(true, "ALL_ACTION_MOTION_AND_GRENADE_CASES_PASSED");
        }

        private static void FragVictimDamaged(AarisOfflineHealth target, float amount, GameObject attacker)
        {
            fragDamageEvents++;
            fragDamageAt = Time.time;
            fragDamageTotal += amount;
            fragAttackerMatches &= target == fragVictim && attacker == playMotor.gameObject;
        }

        private static void FinishPlay(bool passed, string reason)
        {
            if (SessionState.GetString(PlayKey, "") == "stopping") return;
            RestoreStrafeClock();
            bool errors = SessionState.GetInt(PlayKey + ".errors", 0) != 0;
            passed &= !errors;
            AarisPlayerActionEdgeProbe.FrameUpdate = null;
            AarisPlayerActionEdgeProbe.FrameLateUpdate = null;
            if (fragVictim != null) fragVictim.Damaged -= FragVictimDamaged;
            if (playMotor != null) playMotor.ClearEditorLocomotionQAInput();
            PlayNote("RESULT=" + (passed ? "PASS" : "FAIL") + " REASON=" + reason);
            SessionState.SetInt(PlayKey + ".exit", passed ? 0 : 1);
            SessionState.SetString(PlayKey, "stopping");
            if (EditorApplication.isPlaying) EditorApplication.isPlaying = false;
        }

        private static AarisEquippedGun CreateGun(Transform parent, string label)
        {
            var root = new GameObject(label);
            root.transform.SetParent(parent, false);
            var gun = root.AddComponent<AarisEquippedGun>();
            Set(gun, "spec", new AarisWeaponSpec {
                id = label, modelResource = "QA", magazineSize = 30, reserveAmmo = 60,
                rpm = 600, damage = 20f, rangeMetres = 100f, pellets = 1,
                reloadSeconds = 2f, adsFov = 40f, weight = 1f
            });
            Set(gun, "magazine", 10);
            Set(gun, "reserve", 60);
            return gun;
        }
    }
}
#endif
