#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Finite, isolated Play Mode test of the existing player motor against four
    /// actual saved house collision meshes. This does not run normal game startup,
    /// render an art review, test animation, or establish Android performance.
    /// </summary>
    [InitializeOnLoad]
    public static class AarisPlayerHouseMotorQA
    {
        const string MainScene = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string AssetsRoot = "Assets/AarisWorld/Generated/BattleRoyaleHomes";
        const string Folder = "/tmp/aaris-world-upgrade/player-house-motor-qa";
        const string Session = "Aaris.PlayerHouseMotorQA.";
        const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        const int WorldMask = Physics.DefaultRaycastLayers & ~(1 << 8);
        const double DeadlineSeconds = 600;
        static readonly string[] Styles = { "GabledFarmhouse", "ExternalStairHouse", "InternalLStairHouse", "InternalUStairHouse" };

        [Serializable] sealed class Source { public string path, sha256; }
        [Serializable] sealed class SavedScene { public string path; public bool loaded, active; }
        [Serializable] sealed class Scalar { public string name; public float value; }
        [Serializable] sealed class PlayerProfile
        {
            public string globalId, scriptPath, assemblyModuleId;
            public float height, radius, skinWidth, stepOffset, slopeLimit, minMoveDistance, cameraFov;
            public Vector3 centre;
            public Scalar[] serializedFloats, effectiveFloats;
        }
        [Serializable] sealed class HouseRecord
        {
            public AarisBattleRoyaleHouseBaker.House authored;
            public string meshPath, nativeMeshFingerprint;
            public int nativeDomesticApertureChecks;
        }
        [Serializable] sealed class Case
        {
            public int house;
            public string kind, direction;
            public bool sprintIntent, blockedControl;
            public Vector3[] points;
        }
        [Serializable] sealed class Result
        {
            public string house, kind, direction, status = "running", reason;
            public bool sprintIntent, nativeStartSupported, nativeEndSupported;
            public int frames, firstFrame, lastFrame, checkpoints, aboveContacts, sideContacts, settlingCorrectionFrames;
            public float elapsedSeconds, peakPlanarSpeed, maxRawDeltaTime, maxEndpointHeightError;
            public float maxSettlingPlanarError, maxSettlingCommandedSpeed;
            public Vector3 actualStart, actualEnd;
        }
        [Serializable] sealed class Report
        {
            public string status, reason, run, reportPath, beganUtc, finishedUtc, unity, previewFingerprint;
            public string scope = "Actual AarisThirdPersonPlayer.Awake/Update/Look, real Unity frame time and native CharacterController, copied saved player settings, four saved house meshes. Motor remains disabled so automatic Start/LateUpdate/OnGUI cannot boot HUD, loot, vehicles, drop or character visuals. Existing Editor input hook supplies intent. Real motor methods alone advance the body after each independent case reset. Camera Look supplies steering; joystick braking and bounded low-speed jog corrections are allowed at landings and endpoints. No full-game startup, character animation, window jump, 83-house coverage, art or device-FPS claim.";
            public double beganEditorTime;
            public int originalTargetFrameRate, originalCursorLock, observedErrors, completedCases, motorInvocations, distinctMotorFrames;
            public bool originalCursorVisible, originalSimulateMouse, playStopped, sceneSetupRestored, sourcesUnchanged, isolationVerified;
            public SavedScene[] originalScenes;
            public Source[] sources;
            public PlayerProfile player;
            public HouseRecord[] houses;
            public Case[] plan;
            public List<Result> results = new List<Result>();
            public List<string> failures = new List<string>();
        }
        [Serializable] sealed class Status { public string status; }

        static Report report;
        static AarisThirdPersonPlayer motor;
        static CharacterController capsule;
        static GameObject actor, houseRoot;
        static Camera camera;
        static Action updateMotor;
        static Action<Vector2> look;
        static FieldInfo yawField, sensitivityField;
        static PropertyInfo aimScaleProperty;
        static int lastFrame = -1, caseIndex = -1, houseIndex = int.MinValue, targetIndex, groundedFrames;
        static string phase;
        static float caseBegan, phaseBegan, bestDistance, lastProgress;
        static Vector3 previousPosition;
        static double nextSave;
        static readonly HashSet<int> motorFrames = new HashSet<int>();
        static bool Active => SessionState.GetString(Session + "state", "").Length != 0;
        static string State => SessionState.GetString(Session + "state", "");

        static AarisPlayerHouseMotorQA()
        {
            EditorApplication.update += Tick;
            EditorApplication.playModeStateChanged += ModeChanged;
            AssemblyReloadEvents.beforeAssemblyReload += BeforeReload;
            EditorApplication.quitting += Quitting;
            Application.logMessageReceived += Logged;
        }

        [MenuItem("Aaris/CI/Verify saved houses with actual player motor")]
        public static void Begin()
        {
            if (Active) throw new InvalidOperationException("PLAYER_HOUSE_MOTOR_QA_ALREADY_ACTIVE");
            string run = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ");
            report = new Report { run = run, reportPath = Folder + "/" + run + "/report.json", status = "preflight",
                beganUtc = DateTime.UtcNow.ToString("O"), beganEditorTime = EditorApplication.timeSinceStartup,
                unity = Application.unityVersion, originalTargetFrameRate = Application.targetFrameRate,
                originalCursorLock = (int)Cursor.lockState, originalCursorVisible = Cursor.visible,
                originalSimulateMouse = Input.simulateMouseWithTouches };
            Save(); // A rejected start must never leave an old successful receipt as latest.
            try
            {
                Require(!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling && !EditorApplication.isUpdating,
                    "EDITOR_BUSY");
                Require(!BusyReview("/tmp/aaris-world-upgrade/review-status.json", "capturing", "loading") &&
                    !BusyReview("/tmp/aaris-world-upgrade/mobile-audit/status.json", "inspecting_native_assets", "compiling_native_gles3_programs"),
                    "OTHER_NATIVE_REVIEW_ACTIVE");
                Require(!EditorSettings.enterPlayModeOptionsEnabled ||
                    (EditorSettings.enterPlayModeOptions & EnterPlayModeOptions.DisableSceneReload) == 0, "SCENE_RELOAD_REQUIRED");
                Require(OpenScenes().All(s => !s.isDirty), "PRESERVE_UNSAVED_SCENES");
                SceneSetup[] setup = EditorSceneManager.GetSceneManagerSetup();
                Require(setup.Length > 0 && setup.All(s => !string.IsNullOrEmpty(s.path)), "SAVED_ORIGINAL_SCENE_SETUP_REQUIRED");
                report.originalScenes = setup.Select(s => new SavedScene { path = s.path, loaded = s.isLoaded, active = s.isActive }).ToArray();
                Preflight();
                Require(OpenScenes().All(s => !s.isDirty), "SCENE_CHANGED_DURING_PREFLIGHT");
                SessionState.SetString(Session + "path", report.reportPath);
                SessionState.SetString(Session + "state", "starting");
                SessionState.SetBool(Session + "editReady", false);
                SessionState.SetBool(Session + "exitRequested", false);
                report.status = "starting_empty_play_scene"; Save();
                // The real motor uses global Physics queries, so a private preview
                // PhysicsScene would give it the wrong world. Replace only the
                // clean in-memory scene setup; no saved scene or asset is written.
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                EditorApplication.isPlaying = true;
            }
            catch (Exception error)
            {
                Fail("START: " + error.GetType().Name + ": " + error.Message);
                if (Active)
                {
                    SessionState.SetBool(Session + "editReady", !EditorApplication.isPlayingOrWillChangePlaymode);
                    Stop("failed");
                }
                else
                {
                    RestoreScenes(); report.status = "failed"; report.finishedUtc = DateTime.UtcNow.ToString("O"); Save();
                }
                throw;
            }
        }

        [MenuItem("Aaris/CI/Cancel actual player house motor test")]
        public static void Cancel()
        {
            if (!Active) return;
            Load(); Fail("CANCELLED"); Stop("cancelled");
        }

        static void Preflight()
        {
            string receiptPath = File.Exists("/tmp/aaris-world-upgrade/house-apply-receipt.json")
                ? "/tmp/aaris-world-upgrade/house-apply-receipt.json" : AssetsRoot + "/AuthoringManifest.json";
            Require(File.Exists(receiptPath), "CURRENT_SAVED_HOUSE_RECEIPT_REQUIRED");
            var manifest = JsonUtility.FromJson<AarisBattleRoyaleHouseBaker.Manifest>(File.ReadAllText(receiptPath));
            Require(manifest != null && manifest.status == "authored_pending_native_visual_and_traversal_review" &&
                manifest.revision == AarisBattleRoyaleHouseGeometry.Revision && manifest.houses != null && manifest.houses.Length == 83 &&
                manifest.residentialRoots == 83 && ValidHash(manifest.previewFingerprint), "CURRENT_APPLIED_83_HOUSE_REVISION_REQUIRED");
            report.previewFingerprint = manifest.previewFingerprint;
            Scene main = OpenScenes().FirstOrDefault(s => s.path == MainScene);
            if (!main.IsValid()) main = EditorSceneManager.OpenScene(MainScene, OpenSceneMode.Additive);
            var players = main.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<AarisThirdPersonPlayer>(true)).ToArray();
            Require(players.Length == 1, "ONE_SAVED_PLAYER_REQUIRED");
            AarisThirdPersonPlayer source = players[0];
            CharacterController body = source.GetComponent<CharacterController>();
            Require(body != null && body.detectCollisions && source.gameObject.layer == 8 &&
                (source.transform.lossyScale - Vector3.one).sqrMagnitude < .000001f &&
                Mathf.Abs(body.center.x) < .0001f && Mathf.Abs(body.center.z) < .0001f,
                "SAVED_UPRIGHT_UNIT_SCALE_PLAYER_CAPSULE_REQUIRED");
            Camera savedCamera = (Camera)Field("followCamera").GetValue(source);
            Require(savedCamera != null, "SAVED_PLAYER_CAMERA_REQUIRED");
            report.player = new PlayerProfile { globalId = GlobalObjectId.GetGlobalObjectIdSlow(source).ToString(),
                scriptPath = AssetDatabase.GetAssetPath(MonoScript.FromMonoBehaviour(source)),
                assemblyModuleId = source.GetType().Module.ModuleVersionId.ToString(),
                height = body.height, radius = body.radius, skinWidth = body.skinWidth, stepOffset = body.stepOffset,
                slopeLimit = body.slopeLimit, minMoveDistance = body.minMoveDistance, centre = body.center,
                cameraFov = savedCamera.fieldOfView, serializedFloats = FloatSettings(source) };
            var files = new HashSet<string>(StringComparer.Ordinal) { receiptPath, MainScene, report.player.scriptPath,
                "Assets/AarisWorld/Editor/AarisPlayerHouseMotorQA.cs", "Assets/AarisWorld/Editor/AarisBattleRoyaleHouseGeometry.cs",
                "Assets/AarisWorld/Editor/AarisBattleRoyaleHouseBaker.cs", "Assets/AarisWorld/Scripts/AarisArchitecturalTraversal.cs",
                "ProjectSettings/TimeManager.asset", "ProjectSettings/TagManager.asset", "ProjectSettings/DynamicsManager.asset" };
            var houses = new List<HouseRecord>();
            var plan = new List<Case> { new Case { house = -1, kind = "solid_wall_negative_control", direction = "blocked",
                blockedControl = true, points = new[] { Vector3.zero, new Vector3(0,0,3) } } };
            foreach (string style in Styles)
            {
                // The smallest stair styles exercise constrained actual layouts.
                // The farmhouse must also contain an interior passage so that
                // this fourth representative covers the requested domestic route.
                var row = manifest.houses.Where(h => h.style == style && h.specification != null &&
                    (style != "GabledFarmhouse" || h.apertures != null && h.apertures.Any(a => a.kind == "interior_passage")))
                    .OrderBy(h => h.specification.width * h.specification.depth).ThenBy(h => h.name, StringComparer.Ordinal).FirstOrDefault();
                Require(row != null, "MISSING_SAVED_STYLE " + style);
                Require(GlobalObjectId.TryParse(row.colliderId, out GlobalObjectId id), "INVALID_SAVED_COLLIDER_ID " + style);
                var collider = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as MeshCollider;
                Require(collider != null && collider.sharedMesh != null && collider.enabled && !collider.isTrigger &&
                    !collider.convex && collider.gameObject.scene.path == MainScene, "SAVED_HOUSE_COLLIDER_UNAVAILABLE " + style);
                float scale = row.specification.scale;
                Require((collider.transform.position - row.position).sqrMagnitude < .0000001f &&
                    Quaternion.Angle(collider.transform.rotation,row.rotation) < .001f &&
                    (collider.transform.lossyScale - row.scale).sqrMagnitude < .0000001f &&
                    (row.scale - Vector3.one * scale).sqrMagnitude < .0000001f, "SAVED_COLLIDER_POSE_MISMATCH " + row.name);
                string path = AssetDatabase.GetAssetPath(collider.sharedMesh);
                Require(path == AssetsRoot + "/Geometry_" + manifest.previewFingerprint.Substring(0,12) + "/" +
                    row.style + "_" + row.geometryKey + "_Collision.asset", "SAVED_COLLIDER_RECIPE_PATH_MISMATCH");
                var traversal = collider.GetComponent<AarisArchitecturalTraversal>();
                Require(traversal != null && row.traversalRoutes != null && row.apertures != null, "SAVED_ROUTES_REQUIRED");
                SerializedProperty routes = new SerializedObject(traversal).FindProperty("routes");
                Require(routes != null && routes.arraySize == row.traversalRoutes.Length, "RECEIPT_ROUTE_COUNT_MISMATCH");
                int house = houses.Count;
                for (int r = 0; r < routes.arraySize; r++)
                {
                    var actual = routes.GetArrayElementAtIndex(r); var route = row.traversalRoutes[r];
                    var points = actual.FindPropertyRelative("points");
                    Require(actual.FindPropertyRelative("kind").stringValue == route.kind && points.arraySize == route.points.Length &&
                        Mathf.Abs(actual.FindPropertyRelative("clearWidth").floatValue - route.clearWidth) < .00001f,
                        "RECEIPT_ROUTE_FIELDS_MISMATCH");
                    for (int p = 0; p < points.arraySize; p++)
                        Require((points.GetArrayElementAtIndex(p).vector3Value - route.points[p]).sqrMagnitude < .0000001f,
                            "RECEIPT_ROUTE_POINT_MISMATCH");
                    AddDirections(plan, house, route.kind, route.points.Select(p => NormalizedWorld(row,p)).ToArray());
                }
                int portal = 0;
                foreach (var aperture in row.apertures)
                {
                    if (aperture.kind != "interior_passage" && aperture.kind != "balcony_exit") continue;
                    Vector3 foot = NormalizedWorld(row,aperture.center) - Vector3.up * aperture.size.y * scale * .5f;
                    Vector3 normal = row.rotation * aperture.rotation * Vector3.forward;
                    AddDirections(plan,house,aperture.kind + "_" + portal++, new[] {
                        foot + normal * .85f, foot - normal * (aperture.kind == "balcony_exit" ? .65f : .85f) });
                }
                houses.Add(new HouseRecord { authored = row, meshPath = path,
                    nativeMeshFingerprint = AarisArchitectureAmbientVisibility.Fingerprint(collider.sharedMesh,true) });
                files.Add(path); files.Add(row.scene);
            }
            foreach (string kind in new[] { "front_entry", "back_entry", "interior_passage_", "balcony_exit_",
                "exterior_stairs", "interior_L_stairs", "interior_U_stairs" })
                Require(plan.Count(c => c.kind.StartsWith(kind,StringComparison.Ordinal)) >= 2, "REQUIRED_MOTOR_ROUTE_NOT_COVERED " + kind);
            foreach (string path in files.ToArray()) if (File.Exists(path + ".meta")) files.Add(path + ".meta");
            report.houses = houses.ToArray(); report.plan = plan.ToArray();
            report.sources = files.OrderBy(p => p,StringComparer.Ordinal).Select(p => new Source { path = p, sha256 = HashFile(p) }).ToArray();
        }

        static void AddDirections(List<Case> plan, int house, string kind, Vector3[] points)
        {
            Require(points != null && points.Length >= 2 && points.All(p => Mathf.Abs(p.x) < 100 && Mathf.Abs(p.z) < 100), "INVALID_NORMALIZED_ROUTE");
            plan.Add(new Case { house = house, kind = kind, direction = "forward_walk", points = points });
            plan.Add(new Case { house = house, kind = kind, direction = "reverse_sprint_intent", sprintIntent = true, points = points.Reverse().ToArray() });
        }
        static Vector3 NormalizedWorld(AarisBattleRoyaleHouseBaker.House row, Vector3 local)
            => row.rotation * ((local - row.specification.localOrigin) * row.specification.scale);

        static void Tick()
        {
            if (!Active) return;
            try
            {
                Load();
                if (State == "stopping")
                {
                    RequestExit();
                    if (!EditorApplication.isPlayingOrWillChangePlaymode && SessionState.GetBool(Session + "editReady",false) &&
                        !EditorApplication.isCompiling && !EditorApplication.isUpdating) Restore();
                    return;
                }
                Require(EditorApplication.timeSinceStartup - report.beganEditorTime < DeadlineSeconds, "BOUNDED_MOTOR_QA_TIMEOUT");
                if (State != "running" || !EditorApplication.isPlaying || Time.frameCount < 2) return;
                Require(!EditorApplication.isCompiling && !EditorApplication.isUpdating, "IMPORT_OR_COMPILATION_INTERRUPTED_MOTOR_QA");
                Require(report.observedErrors == 0, "NATIVE_ERROR_DURING_MOTOR_QA");
                if (Time.frameCount == lastFrame) return;
                lastFrame = Time.frameCount;
                Require(!Input.anyKey && Input.touchCount == 0 && !Input.GetMouseButton(0) && !Input.GetMouseButton(1),
                    "REAL_INPUT_CONTAMINATED_AUTOMATED_MOTOR_TEST");
                Require(Mathf.Approximately(Time.timeScale,1f) && Time.captureDeltaTime == 0f && !EditorApplication.isPaused,
                    "REAL_UNSCALED_NATIVE_FRAMES_REQUIRED");
                if (motor == null) CreatePlayer();
                VerifyIsolation();
                if (caseIndex < 0) StartCase(0);
                StepCase();
                if (EditorApplication.timeSinceStartup >= nextSave)
                { nextSave = EditorApplication.timeSinceStartup + 1; Save(); }
            }
            catch (Exception error) { Fail(error.GetType().Name + ": " + error.Message); Stop("failed"); }
        }

        static void CreatePlayer()
        {
            Require(Terrain.activeTerrains.Length == 0 && Object.FindObjectsByType<AarisThirdPersonPlayer>(FindObjectsInactive.Include,
                FindObjectsSortMode.None).Length == 0, "EMPTY_PLAY_FIXTURE_REQUIRED");
            camera = new GameObject("Motor QA camera (disabled, no rendering)").AddComponent<Camera>();
            camera.enabled = false; camera.cullingMask = 0; camera.fieldOfView = report.player.cameraFov;
            actor = new GameObject("Actual saved player motor, isolated house fixture");
            actor.SetActive(false); actor.layer = 8;
            capsule = actor.AddComponent<CharacterController>();
            PlayerProfile p = report.player;
            capsule.height = p.height; capsule.radius = p.radius; capsule.center = p.centre;
            capsule.skinWidth = p.skinWidth; capsule.stepOffset = p.stepOffset; capsule.slopeLimit = p.slopeLimit;
            capsule.minMoveDistance = p.minMoveDistance; capsule.detectCollisions = true;
            motor = actor.AddComponent<AarisThirdPersonPlayer>(); motor.enabled = false;
            foreach (Scalar field in p.serializedFloats) Field(field.name).SetValue(motor,field.value);
            Field("followCamera").SetValue(motor,camera);
            actor.SetActive(true); // Real Awake, with all copied fields already present.
            Require(!motor.enabled && (CharacterController)Field("controller").GetValue(motor) == capsule, "ACTUAL_MOTOR_AWAKE_REQUIRED");
            // Awake's small audio setup is allowed to initialize normally. Disable
            // its per-frame work; no replacement or edited character script is used.
            var audio = actor.GetComponent<AarisAudioDirector>(); if (audio != null) audio.enabled = false;
            updateMotor = Bind<Action>(motor,"Update"); look = Bind<Action<Vector2>>(motor,"Look");
            yawField = Field("yaw"); sensitivityField = Field("lookSensitivity");
            aimScaleProperty = typeof(AarisThirdPersonPlayer).GetProperty("AimLookScale",PrivateInstance);
            Require(aimScaleProperty != null && p.assemblyModuleId == motor.GetType().Module.ModuleVersionId.ToString(), "TESTED_MOTOR_ASSEMBLY_CHANGED");
            p.effectiveFloats = FloatSettings(motor);
        }

        static void BuildHouse(int index)
        {
            if (houseRoot != null) Object.DestroyImmediate(houseRoot);
            houseRoot = new GameObject("Temporary saved house collision fixture"); houseIndex = index;
            if (index < 0)
            {
                Box("Control floor", new Vector3(0,-.125f,0), Quaternion.identity, new Vector3(8,.25f,8));
                Box("Negative solid wall", new Vector3(0,1.5f,1.4f), Quaternion.identity, new Vector3(4,3,.2f));
            }
            else
            {
                HouseRecord h = report.houses[index]; var row = h.authored;
                Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>(h.meshPath);
                Require(mesh != null && AarisArchitectureAmbientVisibility.Fingerprint(mesh,true) == h.nativeMeshFingerprint,
                    "SAVED_MESH_CHANGED_BEFORE_FIXTURE");
                var solid = new GameObject("Actual saved collision asset"); solid.transform.SetParent(houseRoot.transform,false);
                solid.transform.localScale = Vector3.one * row.specification.scale;
                solid.transform.SetPositionAndRotation(-(row.rotation * row.specification.localOrigin * row.specification.scale),row.rotation);
                MeshCollider native = solid.AddComponent<MeshCollider>(); native.sharedMesh = mesh;
                foreach (var route in row.traversalRoutes)
                {
                    if (route.kind != "front_entry" && route.kind != "back_entry" && route.kind != "exterior_stairs" && route.kind != "roof_stairs") continue;
                    Vector3 start = NormalizedWorld(row,route.points[0]), direction = Flat(NormalizedWorld(row,route.points[1])-start).normalized;
                    // Only the absent outdoor terrain approach is represented by a
                    // pad. No pad can substitute for an interior floor/stair/landing.
                    Box("Outdoor approach only: " + route.kind, start-direction*.7f-Vector3.up*.125f,
                        Quaternion.LookRotation(direction),new Vector3(Mathf.Max(2.3f,route.clearWidth*row.specification.scale),.25f,1.8f));
                }
                Physics.SyncTransforms();
                foreach (var aperture in row.apertures)
                {
                    if (aperture.kind != "doorway" && aperture.kind != "interior_passage" && aperture.kind != "balcony_exit") continue;
                    float scale = row.specification.scale;
                    Vector3 size = aperture.size * scale, centre = NormalizedWorld(row,aperture.center);
                    Quaternion rotation = row.rotation * aperture.rotation;
                    Vector3 normal = rotation * Vector3.forward, side = rotation * Vector3.right;
                    float expectedWidth = aperture.kind == "interior_passage" ? 1.35f : 1.28f;
                    Require(Mathf.Abs(size.x-expectedWidth) < .001f && Mathf.Abs(size.y-2.25f) < .001f,
                        "NORMAL_DOMESTIC_APERTURE_DIMENSIONS_REQUIRED " + row.name + "/" + aperture.kind);
                    float depth = size.z + .5f;
                    Func<Vector3,bool> hit = point => native.Raycast(new Ray(point-normal*depth*.5f,normal),out RaycastHit _,depth);
                    Require(!hit(centre) && hit(centre+side*(size.x*.5f+.04f)) && hit(centre-side*(size.x*.5f+.04f)) &&
                        hit(centre+Vector3.up*(size.y*.5f+.04f)), "ACTUAL_DOMESTIC_JAMBS_OR_LINTEL_MISMATCH " + row.name);
                    h.nativeDomesticApertureChecks++;
                }
                Require(h.nativeDomesticApertureChecks >= 2,"FRONT_AND_BACK_DOMESTIC_PORTALS_REQUIRED");
            }
            Physics.SyncTransforms();
        }
        static void Box(string name, Vector3 position, Quaternion rotation, Vector3 size)
        {
            var go = new GameObject(name); go.transform.SetParent(houseRoot.transform,false);
            go.transform.SetPositionAndRotation(position,rotation); go.AddComponent<BoxCollider>().size = size;
        }

        static void StartCase(int index)
        {
            if (index == report.plan.Length)
            {
                Require(report.results.Count == report.plan.Length && report.results.All(r => r.status == "passed") &&
                    report.motorInvocations == report.distinctMotorFrames, "MOTOR_CASES_NOT_ALL_PASSED");
                Stop("passed"); return;
            }
            caseIndex = index; Case c = report.plan[index];
            if (houseIndex != c.house) BuildHouse(c.house);
            motor.CancelAutoSprint(); motor.SetEditorLocomotionQAInput(Vector2.zero);
            capsule.enabled = false;
            Vector3 forward = Flat(c.points[1]-c.points[0]).normalized;
            actor.transform.SetPositionAndRotation(c.points[0] - Vector3.up * (capsule.center.y-capsule.height*.5f) + Vector3.up*.08f,
                Quaternion.LookRotation(forward));
            capsule.enabled = true; Physics.SyncTransforms();
            motor.ResumeFromAerialDrop(); // Existing public reset, only BEFORE an independent case.
            phase = "settling_start"; groundedFrames = 0; targetIndex = 1;
            caseBegan = phaseBegan = lastProgress = Time.unscaledTime; bestDistance = float.PositiveInfinity;
            previousPosition = actor.transform.position;
            report.results.Add(new Result { house = c.house < 0 ? "synthetic_native_control" : report.houses[c.house].authored.name,
                kind = c.kind, direction = c.direction, sprintIntent = c.sprintIntent, firstFrame = Time.frameCount });
            Save();
        }
        static void StepCase()
        {
            if (State != "running") return;
            Case c = report.plan[caseIndex]; Result r = report.results[caseIndex];
            float now = Time.unscaledTime, dt = Mathf.Clamp(Time.deltaTime,0,.15f);
            Require(dt > 0, "ZERO_NATIVE_FRAME_DELTA");
            if (now-caseBegan > 25f + PathLength(c.points)/2f) { EndCase(false,"ROUTE_TIMEOUT"); return; }
            Vector2 intent = Vector2.zero;
            if (phase == "moving" || phase == "control")
            {
                Vector3 delta = Flat(c.points[targetIndex]-Feet()); float distance = delta.magnitude;
                if (phase == "moving" && CanPassStraight(c,targetIndex) &&
                    (distance < Mathf.Max(.16f,r.peakPlanarSpeed*dt*1.1f) ||
                    Vector3.Dot(delta,Flat(c.points[targetIndex]-c.points[targetIndex-1])) < 0f && distance < .35f))
                { r.checkpoints++; targetIndex++; bestDistance = float.PositiveInfinity; lastProgress = now; delta = Flat(c.points[targetIndex]-Feet()); distance = delta.magnitude; }
                bool stopHere = !CanPassStraight(c,targetIndex);
                if (phase == "moving" && stopHere && distance < .16f)
                { phase = "settling_point"; phaseBegan = now; groundedFrames = 0; }
                else
                {
                    if (distance < bestDistance-.005f) { bestDistance = distance; lastProgress = now; }
                    if (phase != "control" && now-lastProgress > 1.5f) { EndCase(false,"NATIVE_MOTOR_STALLED"); return; }
                    Steer(delta);
                    float speed = c.sprintIntent ? motor.UnarmedSprintSpeedMetresPerSecond : motor.JogSpeedMetresPerSecond;
                    float desiredSpeed = stopHere && phase != "control"
                        ? Mathf.Min(speed,Mathf.Sqrt(2f*motor.HorizontalAccelerationMetresPerSecondSquared*Mathf.Max(0,distance-.07f))) : speed;
                    // Auto-sprint substitutes forward input below a .2 stick dead
                    // zone. Cancel it before endpoint braking and use real jog input.
                    bool sprint = c.sprintIntent && desiredSpeed > motor.JogSpeedMetresPerSecond;
                    if (sprint && !motor.IsAutoSprinting) motor.ToggleAutoSprint();
                    if (!sprint) motor.CancelAutoSprint();
                    float ceiling = sprint ? motor.UnarmedSprintSpeedMetresPerSecond : motor.JogSpeedMetresPerSecond;
                    intent = Vector2.up * Mathf.Clamp01(desiredSpeed/ceiling);
                }
            }
            if (phase == "settling_start" || phase == "settling_point") motor.CancelAutoSprint();
            if (phase == "settling_point")
            {
                Vector3 correction = Flat(c.points[targetIndex]-Feet());
                float distance = correction.magnitude;
                r.maxSettlingPlanarError = Mathf.Max(r.maxSettlingPlanarError,distance);
                // Sprint descent can retain momentum after input release. A human
                // re-centres with the stick; zero input forever cannot recover an
                // overshot landing. Use the unchanged Look/Update input path only.
                // Keep the existing 1.5s deadline, .23m arrival tolerance, native
                // support, low actual speed and three-frame stability requirements.
                if (distance > .16f)
                {
                    Steer(correction);
                    float commandedSpeed = Mathf.Min(.75f,Mathf.Max(0f,distance-.10f)*4f);
                    intent = Vector2.up * Mathf.Clamp01(commandedSpeed/motor.JogSpeedMetresPerSecond);
                    r.settlingCorrectionFrames++;
                    r.maxSettlingCommandedSpeed = Mathf.Max(r.maxSettlingCommandedSpeed,commandedSpeed);
                }
            }
            motor.SetEditorLocomotionQAInput(intent);
            Require(motorFrames.Add(Time.frameCount), "DUPLICATED_MOTOR_INVOCATION_IN_ONE_NATIVE_FRAME");
            if (r.frames == 0) r.firstFrame = Time.frameCount;
            updateMotor(); // ONLY body movement during a case is the unchanged real motor.
            report.motorInvocations++; report.distinctMotorFrames = motorFrames.Count;
            r.frames++; r.lastFrame = Time.frameCount; r.elapsedSeconds = now-caseBegan;
            r.maxRawDeltaTime = Mathf.Max(r.maxRawDeltaTime,Time.deltaTime);
            float actualSpeed = Flat(actor.transform.position-previousPosition).magnitude/dt;
            r.peakPlanarSpeed = Mathf.Max(r.peakPlanarSpeed,actualSpeed); previousPosition = actor.transform.position;
            if ((capsule.collisionFlags & CollisionFlags.Above) != 0) { r.aboveContacts++; EndCase(false,"NATIVE_HEAD_CONTACT"); return; }
            if ((capsule.collisionFlags & CollisionFlags.Sides) != 0) r.sideContacts++;
            Vector3 feet = Feet(); r.actualEnd = feet;
            if (feet.y < Mathf.Min(c.points[targetIndex-1].y,c.points[targetIndex].y)-.40f)
            { EndCase(false,"FELL_BELOW_AUTHORED_ROUTE"); return; }
            if (phase == "settling_start")
            {
                if (Supported(c.points[0],out float error)) groundedFrames++; else groundedFrames = 0;
                r.maxEndpointHeightError = Mathf.Max(r.maxEndpointHeightError,error);
                if (groundedFrames >= 3)
                {
                    r.nativeStartSupported = true; r.actualStart = feet; phase = c.blockedControl ? "control" : "moving";
                    phaseBegan = lastProgress = now; bestDistance = float.PositiveInfinity;
                }
                else if (now-phaseBegan > 1.5f) EndCase(false,"UNSUPPORTED_START");
            }
            else if (phase == "control" && now-phaseBegan >= 1.5f)
            {
                bool support = Supported(new Vector3(0,0,feet.z),out float error);
                r.nativeEndSupported = support; r.maxEndpointHeightError = Mathf.Max(r.maxEndpointHeightError,error);
                EndCase(support && r.sideContacts > 0 && feet.z > .65f && feet.z < 1.18f && r.peakPlanarSpeed > 2f,
                    "SOLID_WALL_MUST_BLOCK_ACTUAL_PLAYER_MOTOR");
            }
            else if (phase == "settling_point")
            {
                bool support = Supported(c.points[targetIndex],out float error);
                r.maxEndpointHeightError = Mathf.Max(r.maxEndpointHeightError,error);
                float distance = Flat(feet-c.points[targetIndex]).magnitude;
                r.maxSettlingPlanarError = Mathf.Max(r.maxSettlingPlanarError,distance);
                if (support && actualSpeed < .18f && distance < .23f) groundedFrames++; else groundedFrames = 0;
                if (groundedFrames >= 3)
                {
                    r.checkpoints++;
                    if (targetIndex == c.points.Length-1) { r.nativeEndSupported = true; EndCase(true,null); }
                    else { targetIndex++; phase = "moving"; bestDistance = float.PositiveInfinity; lastProgress = now; }
                }
                else if (now-phaseBegan > 1.5f) EndCase(false,"UNSUPPORTED_OR_UNREACHED_ROUTE_POINT");
            }
        }
        static void EndCase(bool passed, string reason)
        {
            Result result = report.results[caseIndex]; result.status = passed ? "passed" : "failed"; result.reason = passed ? null : reason;
            result.actualEnd = Feet(); report.completedCases++;
            if (!passed) Fail(result.house + "/" + result.kind + "/" + result.direction + ": " + reason);
            motor.CancelAutoSprint(); motor.SetEditorLocomotionQAInput(Vector2.zero);
            StartCase(caseIndex+1);
        }
        static bool CanPassStraight(Case c, int point)
            => point < c.points.Length-1 && Vector3.Dot(Flat(c.points[point]-c.points[point-1]).normalized,
                Flat(c.points[point+1]-c.points[point]).normalized) > .995f;
        static void Steer(Vector3 direction)
        {
            if (direction.sqrMagnitude < .00001f) return;
            float desired = Mathf.Atan2(direction.x,direction.z)*Mathf.Rad2Deg;
            float scale = Mathf.Clamp(720f/Mathf.Max(360f,Screen.height),.75f,1.5f);
            float gain = .18f*scale*((float)sensitivityField.GetValue(motor)/.12f)*(float)aimScaleProperty.GetValue(motor);
            Require(gain > 0 && !float.IsNaN(gain),"INVALID_SAVED_LOOK_GAIN");
            look(new Vector2(Mathf.DeltaAngle((float)yawField.GetValue(motor),desired)/gain,0));
        }
        static bool Supported(Vector3 expected, out float error)
        {
            Vector3 feet = Feet(); error = Mathf.Abs(feet.y-expected.y);
            // Native controller contact is required, together with a short real
            // support sweep. The small sweep avoids ray/triangle-edge ambiguity.
            return capsule.isGrounded && error <= .21f && Physics.SphereCast(feet+Vector3.up*.30f,.04f,Vector3.down,
                out RaycastHit hit,.55f,WorldMask,QueryTriggerInteraction.Ignore) &&
                Mathf.Abs(hit.point.y-expected.y) <= .21f && hit.normal.y >= Mathf.Cos(capsule.slopeLimit*Mathf.Deg2Rad);
        }
        static void VerifyIsolation()
        {
            Require(motor != null && !motor.enabled && camera != null && !camera.enabled && Terrain.activeTerrains.Length == 0 &&
                Object.FindObjectsByType<Camera>(FindObjectsSortMode.None).All(c => !c.enabled) &&
                Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None).Length == 0 &&
                Object.FindObjectsByType<AarisOfflineBRDirector>(FindObjectsSortMode.None).Length == 0 &&
                Object.FindObjectsByType<AarisOfflineDrop>(FindObjectsSortMode.None).Length == 0,
                "UNEXPECTED_WORLD_OR_RENDER_STARTUP");
            report.isolationVerified = true;
        }

        static void ModeChanged(PlayModeStateChange state)
        {
            if (!Active) return;
            Load();
            if (state == PlayModeStateChange.EnteredPlayMode && State == "starting")
            {
                motor = null; actor = houseRoot = null; camera = null; updateMotor = null; look = null;
                caseIndex = lastFrame = -1; houseIndex = int.MinValue;
                motorFrames.Clear();
                report.status = "running_actual_motor"; SessionState.SetString(Session+"state","running"); Save();
            }
            else if (state == PlayModeStateChange.ExitingPlayMode && State != "stopping")
            { Fail("PLAY_STOPPED_EXTERNALLY"); Stop("failed"); }
            else if (state == PlayModeStateChange.EnteredEditMode)
            {
                SessionState.SetBool(Session+"editReady",true);
                if (State != "stopping") { Fail("PLAY_ENTRY_OR_TEST_INTERRUPTED"); Stop("failed"); }
            }
        }
        static void BeforeReload()
        {
            if (State != "running") return;
            Load(); Fail("ASSEMBLY_RELOAD_INTERRUPTED_MOTOR_QA"); Stop("failed");
        }
        static void Quitting()
        {
            if (!Active) return;
            Load(); Fail("EDITOR_QUIT_BEFORE_TEST_AND_RESTORE_COMPLETED"); report.status = "interrupted";
            report.finishedUtc = DateTime.UtcNow.ToString("O"); try { Save(); } finally { Clear(); }
        }
        static void Logged(string message, string trace, LogType type)
        {
            if (!Active || type != LogType.Error && type != LogType.Exception && type != LogType.Assert) return;
            Load(); report.observedErrors++; Fail("NATIVE_LOG_" + type); // Never suppress or relabel native errors.
        }
        static void Stop(string outcome)
        {
            if (!Active) return;
            report.status = "stopping"; report.reason = outcome;
            SessionState.SetString(Session+"outcome",outcome); SessionState.SetString(Session+"state","stopping");
            try { Save(); } finally { RequestExit(); }
        }
        static void RequestExit()
        {
            if (!EditorApplication.isPlayingOrWillChangePlaymode || SessionState.GetBool(Session+"exitRequested",false)) return;
            SessionState.SetBool(Session+"exitRequested",true); EditorApplication.isPlaying = false;
        }
        static void Restore()
        {
            report.playStopped = !EditorApplication.isPlayingOrWillChangePlaymode;
            RestoreScenes();
            try
            {
                Application.targetFrameRate = report.originalTargetFrameRate;
                Input.simulateMouseWithTouches = report.originalSimulateMouse;
                Cursor.lockState = (CursorLockMode)report.originalCursorLock; Cursor.visible = report.originalCursorVisible;
                report.sourcesUnchanged = report.sources != null && report.sources.All(s => File.Exists(s.path) && HashFile(s.path) == s.sha256);
                if (!report.sourcesUnchanged) Fail("SAVED_SOURCE_OR_ASSET_BYTES_CHANGED_DURING_MOTOR_QA");
                if (report.houses != null)
                    foreach (HouseRecord h in report.houses)
                    {
                        Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>(h.meshPath);
                        if (mesh == null || AarisArchitectureAmbientVisibility.Fingerprint(mesh,true) != h.nativeMeshFingerprint)
                            Fail("NATIVE_SAVED_MESH_CHANGED " + h.authored.name);
                    }
            }
            catch (Exception error) { Fail("RESTORE_VALIDATION: " + error.GetType().Name + ": " + error.Message); }
            string intended = SessionState.GetString(Session+"outcome","failed");
            report.status = intended == "cancelled" ? "cancelled" : intended == "passed" && report.failures.Count == 0 &&
                report.observedErrors == 0 && report.playStopped && report.sceneSetupRestored && report.sourcesUnchanged &&
                report.isolationVerified && report.completedCases == report.plan.Length ? "passed" : "failed";
            report.reason = report.status == "passed" ? "REAL_PLAYER_MOTOR_REPRESENTATIVE_SAVED_HOUSE_ROUTES_VERIFIED" : "SEE_CASES_FAILURES_AND_SCOPE";
            report.finishedUtc = DateTime.UtcNow.ToString("O");
            try { Save(); } finally { Clear(); }
            Debug.Log("AARIS_PLAYER_HOUSE_MOTOR_QA_" + report.status.ToUpperInvariant() + " " + report.reportPath);
        }
        static void RestoreScenes()
        {
            if (report.originalScenes == null) return;
            try
            {
                Require(OpenScenes().All(s => !s.isDirty),"UNEXPECTED_DIRTY_SCENE_PRESERVED");
                EditorSceneManager.RestoreSceneManagerSetup(report.originalScenes.Select(s => new SceneSetup
                    { path = s.path, isLoaded = s.loaded, isActive = s.active }).ToArray());
                SceneSetup[] actual = EditorSceneManager.GetSceneManagerSetup();
                report.sceneSetupRestored = actual.Length == report.originalScenes.Length && actual.Select((s,i) =>
                    s.path == report.originalScenes[i].path && s.isLoaded == report.originalScenes[i].loaded && s.isActive == report.originalScenes[i].active).All(v => v);
                if (!report.sceneSetupRestored) Fail("ORIGINAL_SCENE_SETUP_NOT_RESTORED");
            }
            catch (Exception error) { Fail("SCENE_RESTORE: " + error.GetType().Name + ": " + error.Message); }
        }
        static void Clear()
        {
            SessionState.EraseString(Session+"state"); SessionState.EraseString(Session+"path");
            SessionState.EraseString(Session+"checkpoint"); SessionState.EraseString(Session+"outcome");
            SessionState.SetBool(Session+"editReady",false); SessionState.SetBool(Session+"exitRequested",false);
        }
        static void Load()
        {
            string path = SessionState.GetString(Session+"path","");
            if (report != null && report.reportPath == path) return;
            string checkpoint = SessionState.GetString(Session+"checkpoint","");
            report = JsonUtility.FromJson<Report>(checkpoint.Length > 0 ? checkpoint : File.ReadAllText(path));
            if (report == null) throw new InvalidOperationException("MOTOR_QA_REPORT_UNAVAILABLE");
        }
        static void Save()
        {
            string json = JsonUtility.ToJson(report,true);
            if (Active) SessionState.SetString(Session+"checkpoint",json);
            Directory.CreateDirectory(Path.GetDirectoryName(report.reportPath));
            File.WriteAllText(report.reportPath,json); File.WriteAllText(Folder+"/latest-report-path.txt",report.reportPath+"\n");
        }
        static void Fail(string reason) { if (report != null && !report.failures.Contains(reason)) report.failures.Add(reason); }
        static bool BusyReview(string path, params string[] values)
        { if (!File.Exists(path)) return false; var status = JsonUtility.FromJson<Status>(File.ReadAllText(path)); return status != null && values.Contains(status.status); }
        static void Require(bool condition, string reason) { if (!condition) throw new InvalidOperationException(reason); }
        static FieldInfo Field(string name)
            => typeof(AarisThirdPersonPlayer).GetField(name,PrivateInstance) ?? throw new MissingFieldException(typeof(AarisThirdPersonPlayer).FullName,name);
        static T Bind<T>(object target, string name) where T : class
        {
            MethodInfo method = target.GetType().GetMethod(name,PrivateInstance);
            Require(method != null,"ACTUAL_PLAYER_METHOD_MISSING " + name);
            return (T)(object)Delegate.CreateDelegate(typeof(T),target,method,true);
        }
        static Scalar[] FloatSettings(AarisThirdPersonPlayer player)
        {
            FieldInfo[] fields = typeof(AarisThirdPersonPlayer).GetFields(PrivateInstance)
                .Where(f => Attribute.IsDefined(f,typeof(SerializeField))).ToArray();
            Require(fields.All(f => f.FieldType == typeof(float) || f.FieldType == typeof(Transform) ||
                f.FieldType == typeof(Camera) || f.FieldType == typeof(AarisNearbyColliders)), "UNHANDLED_SERIALIZED_MOTOR_SETTING");
            return fields.Where(f => f.FieldType == typeof(float)).OrderBy(f => f.Name,StringComparer.Ordinal)
                .Select(f => new Scalar { name = f.Name, value = (float)f.GetValue(player) }).ToArray();
        }
        static Vector3 Feet() => actor.transform.TransformPoint(capsule.center-Vector3.up*capsule.height*.5f);
        static Vector3 Flat(Vector3 value) => new Vector3(value.x,0,value.z);
        static float PathLength(Vector3[] points) { float length = 0; for (int i=1;i<points.Length;i++) length += Vector3.Distance(points[i-1],points[i]); return length; }
        static IEnumerable<Scene> OpenScenes() { for (int i=0;i<SceneManager.sceneCount;i++) { Scene s = SceneManager.GetSceneAt(i); if (s.isLoaded) yield return s; } }
        static bool ValidHash(string value) => value != null && value.Length == 64 && value.All(c => c >= '0' && c <= '9' || c >= 'a' && c <= 'f');
        static string HashFile(string path)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-","").ToLowerInvariant(); }
    }
}
#endif
