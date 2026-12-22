#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Executes the real health callbacks, rival death chain and medkit channel
    // in one temporary Play Mode scene. No native project scene is saved.
    [InitializeOnLoad]
    public static class AarisCombatHealthConsistencyQA
    {
        private const string Session = "AarisCombatHealthConsistencyQA";
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        private static readonly string Output = Path.Combine(Path.GetTempPath(), "aaris-combat-health-qa");
        private static StringBuilder report;
        private static bool runtimeError;
        private static int defeatMessages, defeatStacks;
        private delegate void Elimination(GameObject killer, GameObject victim);

        static AarisCombatHealthConsistencyQA() { EditorApplication.update += Tick; }

        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("DEDICATED_BATCH_EDITOR_REQUIRED");
            Directory.CreateDirectory(Output);
            SessionState.SetBool(Session + "Start", true);
            SessionState.SetBool(Session + "Active", false);
            SessionState.SetBool(Session + "Tested", false);
            SessionState.SetBool(Session + "Finish", false);
            SessionState.SetInt(Session + "Exit", 1);
        }

        private static void Tick()
        {
            if (SessionState.GetBool(Session + "Finish", false))
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Session + "Finish", false);
                SessionState.SetBool(Session + "Active", false);
                EditorApplication.Exit(SessionState.GetInt(Session + "Exit", 1));
                return;
            }
            if (SessionState.GetBool(Session + "Start", false))
            {
                if (EditorApplication.isCompiling || EditorApplication.isUpdating ||
                    EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Session + "Start", false);
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                SessionState.SetBool(Session + "Active", true);
                EditorApplication.isPlaying = true;
                return;
            }
            if (!SessionState.GetBool(Session + "Active", false) || !EditorApplication.isPlaying ||
                Time.frameCount < 3 || SessionState.GetBool(Session + "Tested", false)) return;
            SessionState.SetBool(Session + "Tested", true);
            Test();
        }

        private static void Set(object target, string name, object value) =>
            target.GetType().GetField(name, Private).SetValue(target, value);
        private static T Read<T>(object target, string name) =>
            (T)target.GetType().GetField(name, Private).GetValue(target);
        private static object Call(object target, string name, params object[] args) =>
            target.GetType().GetMethod(name, Private).Invoke(target, args);
        private static GameObject Child(Transform root, string name)
        {
            var actor = new GameObject(name);
            actor.transform.SetParent(root, false);
            return actor;
        }
        private static AarisOfflineHealth Health(GameObject actor, float hp = 200f)
        {
            var health = actor.AddComponent<AarisOfflineHealth>();
            Set(health, "current", hp);
            return health;
        }
        private static float Hit(AarisOfflineHealth target, float amount, GameObject attacker,
            bool headshot = false) =>
            (float)Call(target, "ApplyHitDamageAndGetLoss", amount, attacker, headshot);
        private static void Check(bool pass, string label)
        {
            if (!pass) throw new InvalidOperationException(label);
            report.AppendLine("PASS " + label);
        }
        private static void Log(string message, string stack, LogType type)
        {
            if (type == LogType.Log && message == "Aaris offline combat: combatant defeated.")
            {
                defeatMessages++;
                if (!string.IsNullOrEmpty(stack)) defeatStacks++;
            }
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                runtimeError = true;
        }

        private static void Test()
        {
            report = new StringBuilder("UNITY=" + Application.unityVersion + "\nPLAY_MODE=true\n");
            runtimeError = false;
            Application.logMessageReceived += Log;
            var root = new GameObject("Temporary health consistency QA");
            float savedScale = Time.timeScale;
            int exit = 1;
            try
            {
                Time.timeScale = 1f;
                CheckNestedFatality(root.transform);
                CheckHealthAndArmor(root.transform);
                CheckRivalRounds(root.transform);
                CheckGearBatch(root.transform);
                CheckLootBeacons(root.transform);
                CheckRivalShelter(root.transform);
                RunMatchBoundaryChecks(root.transform);
                CheckFallbackEliminationPool(root.transform);
                CheckMedkit(root.transform);
                Check(!runtimeError, "No Unity error or exception in runtime fixtures");
                report.AppendLine("RESULT=PASS");
                exit = 0;
            }
            catch (Exception error)
            {
                report.AppendLine("RESULT=FAIL\n" + error.GetBaseException());
            }
            finally
            {
                Object.DestroyImmediate(root);
                Time.timeScale = savedScale;
                Application.logMessageReceived -= Log;
                File.WriteAllText(Path.Combine(Output, "report.txt"), report.ToString());
                SessionState.SetInt(Session + "Exit", exit);
                SessionState.SetBool(Session + "Finish", true);
                EditorApplication.isPlaying = false;
            }
        }

        private static void CheckRivalRounds(Transform root)
        {
            GameObject player = Child(root, "Round test player");
            Type botType = typeof(AarisOfflineBRDirector).Assembly.GetType("Aaris.MapReview.AarisOfflineRival", true);
            MethodInfo apply = typeof(AarisEquippedGun).GetMethod("ApplyDamage",
                BindingFlags.Static | BindingFlags.NonPublic, null, new[]
                {
                    typeof(Collider), typeof(float), typeof(GameObject), typeof(Vector3?),
                    typeof(AarisWeaponSpec), typeof(float)
                }, null);
            foreach (string id in new[] { "SMG", "AssaultRifle", "BattleRifle", "Sniper", "Shotgun", "DMR", "Pistol" })
            {
                var spec = AarisWeaponCatalog.Get(id);
                Check(spec != null && spec.rivalRoundDamage > 0f &&
                    spec.rivalHeadshotRoundDamage > spec.rivalRoundDamage &&
                    spec.rivalHeadshotRoundDamage <= 14f, id + " authored rival damage");
                foreach (bool head in new[] { false, true })
                {
                    var actor = Child(root, id + " health fixture");
                    var health = actor.AddComponent<AarisOfflineHealth>();
                    var shape = actor.AddComponent<BoxCollider>();
                    shape.size = new Vector3(.5f, 1.8f, .5f);
                    actor.AddComponent(botType);
                    Check(health.CurrentHealth == 200f, id + " initial HP");
                    Vector3 point = shape.bounds.center + Vector3.up * (head ? .8f : 0f);
                    float amount = head ? spec.rivalHeadshotRoundDamage : spec.rivalRoundDamage;
                    int rounds = Mathf.CeilToInt(200f / amount);
                    for (int shot = 1; shot <= rounds; shot++)
                    {
                        for (int pellet = 0; pellet < spec.pellets && !health.IsDead; pellet++)
                            apply.Invoke(null, new object[] { shape, spec.damage, player, point, spec, spec.headshotMultiplier });
                        if (Mathf.Abs(health.CurrentHealth - Mathf.Max(0f, 200f - shot * amount)) > .01f)
                            throw new InvalidOperationException(id + " incorrect HP on round " + shot);
                    }
                    Check(rounds >= 15 && health.IsDead && health.KillingAttacker == player &&
                        health.KillingHeadshot == head, id + (head ? " head " : " body ") + rounds + " rounds");
                    Object.DestroyImmediate(actor);
                }
            }
        }

        private static void CheckLootBeacons(Transform root)
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            {
                report.AppendLine("LOOT_BEACONS=NO_GRAPHICS");
                return;
            }
            var scene = Child(root, "Loot beacon fixture");
            var previous = RenderTexture.active;
            var target = new RenderTexture(128, 64, 24);
            var pixels = new Texture2D(128, 64, TextureFormat.RGB24, false);
            try
            {
                var world = Child(scene.transform, "Stationary pickup parent");
                world.layer = 0;
                world.transform.position = new Vector3(38f, 28f, 44f);
                Type type = typeof(AarisWeaponPickup).Assembly.GetType("Aaris.MapReview.AarisLootBeaconBatch", true);
                type.GetMethod("Install", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { world });
                Component batch = world.GetComponent(type);
                var display = world.GetComponent<MeshRenderer>();
                var filter = world.GetComponent<MeshFilter>();
                Check(batch != null && display != null && filter != null && !display.enabled &&
                    display.sharedMaterial.passCount == 1, "Supported one-pass loot renderer starts idle");
                var camera = Child(scene.transform, "Beacon observer").AddComponent<Camera>();
                camera.transform.position = world.transform.position + new Vector3(0f, .17f, -2f);
                camera.cullingMask = 1 << world.layer;
                camera.orthographic = true;
                camera.orthographicSize = .25f;
                camera.aspect = 2f;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                camera.targetTexture = target;
                var pickups = new AarisWeaponPickup[2];
                for (int i = 0; i < pickups.Length; i++)
                {
                    var pickup = pickups[i] = Child(world.transform, "Floor loot").AddComponent<AarisWeaponPickup>();
                    pickup.transform.localPosition = Vector3.right * (i == 0 ? -.2f : .2f);
                    if (i == 1) pickup.transform.localRotation = Quaternion.Euler(0f, 0f, 18f);
                    Check(pickup.Initialize(new AarisWeaponState(AarisWeaponCatalog.Get("SMG"), 15u), i) &&
                        Read<LineRenderer>(pickup, "beacon") == null, "Batched pickup has no individual line");
                    foreach (var child in pickup.GetComponentsInChildren<Transform>(true)) child.gameObject.layer = 2;
                    Set(pickup, "beaconObserver", camera);
                    Set(pickup, "nextBeaconVisibilityCheck", 0f);
                    Call(pickup, "Update");
                }
                Call(batch, "LateUpdate");
                Check(display.enabled && filter.sharedMesh.vertexCount == 8 && filter.sharedMesh.subMeshCount == 1,
                    "Two visible loot markers share one mesh and submesh");
                Vector3 tip = world.transform.TransformPoint(filter.sharedMesh.vertices[6]);
                Check(Vector3.Distance(tip, pickups[1].transform.TransformPoint(Vector3.up * .32f)) < .0001f,
                    "Tilted loot retains the original local beam tip on slopes");
                camera.Render();
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, 128, 64), 0, 0, false);
                pixels.Apply(false);
                int left = 0, right = 0;
                Color brightest = Color.black;
                for (int y = 0; y < 64; y++)
                    for (int x = 0; x < 128; x++)
                    {
                        var color = pixels.GetPixel(x, y);
                        if (color.maxColorComponent > brightest.maxColorComponent) brightest = color;
                        if (color.b < .2f || color.g < .15f || color.b <= color.r) continue;
                        if (x < 64) left++; else right++;
                    }
                report.AppendLine($"CYAN_PIXELS={left},{right} peak={brightest} bounds={display.bounds}");
                Check(left > 8 && right > 8, "Both cyan markers render into separate halves of the camera target");
                pickups[0].gameObject.SetActive(false);
                Call(batch, "LateUpdate");
                Check(display.enabled && filter.sharedMesh.vertexCount == 4, "Pooled pickup leaves the shared mesh");
                pickups[1].CommitConsumed();
                Call(batch, "LateUpdate");
                Check(!display.enabled, "Consuming the last pickup hides the batch immediately");
                CheckCrateBeacons(scene.transform);
                camera.targetTexture = null;
            }
            finally
            {
                RenderTexture.active = previous;
                Object.DestroyImmediate(scene);
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(pixels);
            }
        }

        private static void CheckCrateBeacons(Transform root)
        {
            var world = Child(root, "Stationary death crate parent");
            world.transform.position = new Vector3(128f, 52f, 244f);
            var observer = Child(root, "Crate observer").transform;
            observer.position = world.transform.position;
            var crates = world.AddComponent<AarisDeathCrateWorld>();
            Set(crates, "player", observer);
            // Load the two test resources before advancing the normal pool
            // setup synchronously. Never wait for an async import in a loop.
            Type geometry = typeof(AarisDeathCrateWorld).Assembly.GetType("Aaris.MapReview.AarisSupplyGeometry", true);
            foreach (string name in new[] { "Finish", "Crate" })
                Check(geometry.GetProperty(name, BindingFlags.Static | BindingFlags.NonPublic)
                    .GetValue(null) != null, "Supply resource loaded " + name);
            var prepare = (System.Collections.IEnumerator)Call(crates, "PrewarmVisuals");
            for (int i = 0; i < 16; ++i) Check(prepare.MoveNext(), "Prepared crate shell " + i);
            for (int i = 0; i < 16; ++i)
                Call(crates, "Spawn", world.transform.position + new Vector3(i, 0f, 40f),
                    null, 0, 0, i == 0 ? 0 : 1, 7u);
            Call(crates, "LateUpdate");
            var display = world.GetComponent<MeshRenderer>();
            Mesh strips = world.GetComponent<MeshFilter>().sharedMesh;
            Check(display.enabled && world.GetComponentsInChildren<MeshRenderer>().Length == 17 &&
                strips.vertexCount == 64 && strips.subMeshCount == 1 && strips.GetIndexCount(0) == 96 &&
                strips.bounds.min.x < -.19f && strips.bounds.max.x > 15.19f,
                "Sixteen real crate shells share a single bounded marker mesh with two triangles per beam");
            Check(strips.vertices[2].y < 2.4f && strips.vertices[6].y > 4.4f,
                "The spent marker stays short beside a full crate");
            observer.position += Vector3.forward * 40f;
            Call(crates, "Update");
            Call(crates, "LateUpdate");
            Check(strips.vertices[6].y < .7f, "Approaching the crate keeps the beam below the sight");
            observer.position += Vector3.forward * 160f;
            Set(crates, "nextPoll", 0f);
            Call(crates, "Update");
            Call(crates, "LateUpdate");
            Check(!display.enabled && Read<int>(crates, "liveVisuals") == 0, "Recycling all crates hides the batch");
        }

        private static void CheckGearBatch(Transform root)
        {
            Type directorType = typeof(AarisOfflineBRDirector);
            Type presenter = directorType.Assembly.GetType("Aaris.MapReview.AarisRivalCorpsePresentation", true);
            int order = presenter.GetCustomAttribute<DefaultExecutionOrder>().order;
            Check(typeof(AarisThirdPersonPlayer).GetCustomAttribute<DefaultExecutionOrder>().order < order &&
                order < directorType.GetCustomAttribute<DefaultExecutionOrder>().order,
                "Falling gear reaches the batch after camera fire and before director submission");
            if (!SystemInfo.supportsInstancing)
            {
                report.AppendLine("GEAR_BATCH=UNSUPPORTED");
                return;
            }
            var scene = Child(root, "Shared gear fixture");
            try
            {
                var director = scene.AddComponent<AarisOfflineBRDirector>();
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.transform.SetParent(scene.transform, false);
                var material = Resources.Load<Material>("AarisGroundSupplies");
                Set(director, "rivalHelmetMesh", cube.GetComponent<MeshFilter>().sharedMesh);
                Set(director, "rivalHelmetMaterial", material);
                Set(director, "canInstanceGear", true);
                Check((bool)Call(director, "QueueRivalGear", null, Matrix4x4.identity, 0) &&
                    (bool)Call(director, "QueueRivalGear", null, Matrix4x4.Translate(Vector3.right), 0) &&
                    !(bool)Call(director, "QueueRivalGear", null, Matrix4x4.identity, 1),
                    "Only matching render layers share a gear batch");
                Call(director, "SubmitRivalGear");
                int saved = (int)typeof(AarisOfflineBRDirector).GetProperty("GearDrawsSaved", Private).GetValue(director);
                Check(saved == 1 && !(bool)Call(director, "QueueRivalGear", null, Matrix4x4.identity, 0),
                    "Two gear poses use one submission and late poses keep their immediate path");
            }
            finally { Object.DestroyImmediate(scene); }
        }

        private static void CheckRivalShelter(Transform root)
        {
            var scene = Child(root, "Rival shelter fixture");
            var origin = new Vector3(225f, 90f, 425f);
            AarisGlooWallHealth wall = null;
            try
            {
                var floor = Child(scene.transform, "Support").AddComponent<BoxCollider>();
                floor.transform.position = origin - Vector3.up * .5f;
                floor.size = new Vector3(24f, 1f, 48f);
                var camera = Child(scene.transform, "Fixture camera").AddComponent<Camera>();
                camera.tag = "MainCamera";
                var player = Child(scene.transform, "Player");
                player.transform.position = origin + Vector3.forward * 18f + Vector3.up * .12f;
                var human = Health(player);
                var service = player.AddComponent<AarisOfflineGlooWall>();
                player.transform.position = origin + Vector3.forward * 18f + Vector3.up * .12f;
                var body = player.GetComponent<CharacterController>();
                body.center = Vector3.up * .9f;
                body.height = 1.8f;
                body.radius = .31f;
                int stock = service.Count;
                var director = Child(scene.transform, "Director").AddComponent<AarisOfflineBRDirector>();
                director.enabled = false;
                Set(director, "player", player.transform);
                Set(director, "playerHealth", human);
                Set(director, "matchEnd", player.AddComponent<AarisOfflineMatchEnd>());
                Set(director, "started", true);
                var actor = Child(scene.transform, "Rival");
                actor.transform.position = origin + Vector3.up * .12f;
                var capsule = actor.AddComponent<CharacterController>();
                capsule.height = 1.8f; capsule.radius = .31f; capsule.center = Vector3.up * .9f;
                var bot = actor.AddComponent(typeof(AarisOfflineBRDirector).Assembly.GetType(
                    "Aaris.MapReview.AarisOfflineRival", true));
                Set(bot, "capsule", capsule);
                Set(bot, "owner", director);
                Set(bot, "health", Health(actor, 176f));
                Set(bot, "playerTarget", player.transform);
                Set(bot, "playerTargetCapsule", body);
                Set(bot, "playerTargetHealth", human);
                Set(bot, "spatialSlot", 0);
                Set(bot, "remainingWalls", 1);
                Set(bot, "swingSign", 1f);
                Set(bot, "carriedGun", AarisWeaponCatalog.Get("AssaultRifle"));
                Set(bot, "carriedMagazine", 3);
                Set(bot, "carriedReserve", 12);
                Read<Array>(director, "rivals").SetValue(bot, 0);
                Physics.SyncTransforms();
                capsule.Move(Vector3.down * .3f);
                body.Move(Vector3.down * .3f);
                Physics.SyncTransforms();
                // Newly teleported character queries must complete one
                // simulation step before the initial line-of-sight check.
                SimulationMode previous = Physics.simulationMode;
                try
                {
                    Physics.simulationMode = SimulationMode.Script;
                    Physics.Simulate(Time.fixedDeltaTime);
                }
                finally { Physics.simulationMode = previous; }
                Vector3 feet = actor.transform.position;
                Call(director, "TrackRivalPosition", 0, bot, feet);
                Check(capsule.isGrounded, "Rival is supported at " + feet);
                Check((bool)Call(bot, "MuzzlePathClear", player.transform), "No near obstruction");
                Check((bool)Call(bot, "HasSightTo", player.transform),
                    "Grounded rival sees player before shelter at " + body.bounds.center);
                float now = Time.time;
                Call(director, "Prioritize", bot, true);
                Set(bot, "carriedMagazine", 0);
                Set(bot, "carriedReserve", 0);
                Call(bot, "ConsiderShelter", player.transform.position, now, true);
                Check(Read<float>(bot, "deployAfter") == 0f, "No reload wall without spare rounds");
                Set(bot, "carriedReserve", 12);
                Call(bot, "ConsiderShelter", player.transform.position, now, true);
                Check(Read<float>(bot, "deployAfter") > now && Read<int>(bot, "remainingWalls") == 1,
                    "A contested empty magazine schedules shelter before taking a hit");
                Set(bot, "deployAfter", 0f);
                Set(bot, "carriedMagazine", 3);
                Call(bot, "NotePlayerHit", player.transform.position, now);
                float due = Read<float>(bot, "deployAfter");
                Check(due > now && due < now + 1f, "Low magazine starts a delayed reaction");
                Set(service, "coverArtReady", true);
                Call(service, "LateUpdate");
                var staged = Read<AarisGlooWallHealth>(service, "idleWall");
                Check(staged != null && !staged.gameObject.activeInHierarchy &&
                    (bool)Call(bot, "HasSightTo", player.transform) && service.Count == stock,
                    "Staging cover leaves sight, physics and player stock untouched");
                // The centre line is clear, but the outer corner of the
                // original footprint clips an obstacle. Keep stock until the
                // later, independently supported placement succeeds.
                var post = Child(scene.transform, "Blocked wall corner").AddComponent<BoxCollider>();
                post.size = new Vector3(.15f, 1.2f, .15f);
                post.transform.position = origin + new Vector3(1.38f, .6f, 2.66f);
                Physics.SyncTransforms();
                Call(bot, "RespondToHit", due + .01f, feet);
                float retry = Read<float>(bot, "deployAfter");
                Check(retry > due && Read<int>(bot, "remainingWalls") == 1 && !staged.gameObject.activeSelf,
                    "Blocked first footprint schedules a different frame without spending a wall");
                Call(bot, "RespondToHit", retry + .01f, feet);
                Physics.SyncTransforms();
                wall = Object.FindFirstObjectByType<AarisGlooWallHealth>();
                Check(wall != null && wall == staged && service.Count == stock && Read<int>(bot, "remainingWalls") == 0 &&
                    !(bool)Call(bot, "HasSightTo", player.transform), "Real rival wall blocks sight and uses only rival stock");
                float ready = Read<float>(bot, "peekAfter");
                Check(Read<int>(bot, "carriedMagazine") == 15 && Read<int>(bot, "carriedReserve") == 0 &&
                    Read<float>(bot, "reloadUntil") > due && ready > Read<float>(bot, "reloadUntil"),
                    "Sheltered reload conserves ammo and delays peek");
                Call(bot, "RespondToHit", ready + .01f, feet);
                Check(Read<float>(bot, "peekingUntil") > ready &&
                    Mathf.Abs((Read<Vector3>(bot, "coverDestination") - feet).x) > 2f,
                    "Released rival selects a supported route around the actual wall");

                // Replay the same real cover with an injured actor. A later
                // threat shifts the quiet interval and the medkit completion.
                var injured = Read<AarisOfflineHealth>(bot, "health");
                Set(injured, "current", 68f);
                Set(bot, "medkits", 1);
                Set(bot, "peekingUntil", 0f);
                Set(bot, "coverDestination", feet);
                Set(bot, "lastThreatAt", ready + .25f);
                float treatment = ready + 3f;
                float originalPeek = treatment + 2.5f;
                Set(bot, "peekAfter", originalPeek);
                Set(bot, "coverUntil", originalPeek);
                Check((bool)Call(bot, "UpdateSurvivalHealing", treatment, feet, false, false, false),
                    "An injured rival starts a real medkit in quiet shelter");
                Call(bot, "RespondToHit", originalPeek, feet);
                float resumed = Read<float>(bot, "peekAfter");
                float finish = Read<float>(bot, "healingUntil");
                Check(finish > originalPeek && resumed > finish && Read<float>(bot, "coverUntil") == resumed &&
                    Read<int>(bot, "medkits") == 1 && injured.CurrentHealth == 68f,
                    "A delayed medkit keeps cover and cannot grant health early");
                Call(bot, "UpdateSurvivalHealing", finish, feet, false, false, false);
                Call(bot, "RespondToHit", resumed, feet);
                Check(injured.CurrentHealth == 113f && Read<int>(bot, "medkits") == 0 &&
                    Read<float>(bot, "peekingUntil") > resumed &&
                    Mathf.Abs((Read<Vector3>(bot, "coverDestination") - feet).x) > 2f,
                    "A completed medkit consumes one charge then the rival resumes its supported peek");

                post.enabled = false;
                wall.transform.position = origin + Vector3.forward * 2.55f;
                player.transform.position = origin + Vector3.forward * 7.2f;
                Physics.SyncTransforms();
                Set(bot, "lastKnownPosition", player.transform.position);
                Set(bot, "retryCloser", false);
                Set(bot, "coverDestination", feet);
                Set(bot, "peekAfter", resumed + 2f);
                Set(bot, "peekingUntil", 0f);
                Call(bot, "RespondToHit", resumed + 2.01f, feet);
                Vector3 planned = Read<Vector3>(bot, "coverDestination");
                Check(Mathf.Abs((planned - feet).x) > 3.3f && Read<float>(bot, "peekingUntil") > resumed + 3f,
                    "A 7.2 m threat needs a wider supported step to clear the far corner");
                Vector3 stopped = Vector3.MoveTowards(planned, feet, .12f) + Vector3.up * 1.3f;
                Check(!Physics.Linecast(stopped, player.transform.position + Vector3.up * 1.07f,
                    out RaycastHit sight, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ||
                    sight.transform == player.transform, "Peek stop tolerance preserves actual sight around the wall");
            }
            finally
            {
                if (wall != null) Object.DestroyImmediate(wall.gameObject);
                Object.DestroyImmediate(scene);
            }
        }

        private static void CheckNestedFatality(Transform root)
        {
            var firstAttacker = Child(root, "Outer nonfatal attacker");
            var killer = Child(root, "Nested lethal attacker");
            var director = Child(root, "Director").AddComponent<AarisOfflineBRDirector>();
            director.enabled = false;
            Set(director, "player", killer.transform);
            Set(director, "activeRivals", 2);
            var crate = director.gameObject.AddComponent<AarisDeathCrateWorld>();
            Set(director, "deathCrates", crate);
            var actor = Child(root, "Reentrant victim");
            var health = Health(actor);
            Type rivalType = typeof(AarisOfflineBRDirector).Assembly.GetType(
                "Aaris.MapReview.AarisOfflineRival", true);
            Component rival = actor.AddComponent(rivalType);
            Read<Array>(director, "rivals").SetValue(rival, 0);
            Set(rival, "owner", director);
            Set(rival, "health", health);
            Set(rival, "spatialSlot", 0);
            Set(rival, "carriedGun", AarisWeaponCatalog.Get("DMR"));
            Set(rival, "carriedMagazine", 3);
            Set(rival, "carriedReserve", 17);
            Set(rival, "medkits", 0);
            health.Died += (Action<AarisOfflineHealth>)Delegate.CreateDelegate(
                typeof(Action<AarisOfflineHealth>), rival, rivalType.GetMethod("OnDied", Private));
            health.Damaged += (Action<AarisOfflineHealth, float, GameObject>)Delegate.CreateDelegate(
                typeof(Action<AarisOfflineHealth, float, GameObject>), rival,
                rivalType.GetMethod("OnDamaged", Private));
            bool entered = false, fatalHealthWasDead = false;
            int deaths = 0, hits = 0;
            float totalLoss = 0f, innerLoss = 0f;
            health.HealthChanged += changed =>
            {
                if (changed.CurrentHealth == 0f) fatalHealthWasDead = changed.IsDead;
                if (entered) return;
                entered = true;
                innerLoss = Hit(changed, 195f, killer);
            };
            health.Damaged += (changed, loss, attacker) => { hits++; totalLoss += loss; };
            health.Died += changed => deaths++;

            defeatMessages = defeatStacks = 0;
            var previousTrace = Application.GetStackTraceLogType(LogType.Log);
            float outerLoss;
            try
            {
                Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.ScriptOnly);
                outerLoss = Hit(health, 10f, firstAttacker);
                Check(defeatMessages == 1 && defeatStacks == 0 &&
                    Application.GetStackTraceLogType(LogType.Log) == StackTraceLogType.ScriptOnly,
                    "Nested lethal hit logs once without a stack or changing other log traces");
            }
            finally { Application.SetStackTraceLogType(LogType.Log, previousTrace); }
            Check(Mathf.Approximately(outerLoss, 10f) && Mathf.Approximately(innerLoss, 190f) &&
                Mathf.Approximately(totalLoss, 200f) && hits == 2,
                "Nested hits each return and publish only their own accepted HP loss");
            Check(deaths == 1 && health.IsDead && health.CurrentHealth == 0f && fatalHealthWasDead &&
                health.KillingAttacker == killer && health.DamageRevision == 2u,
                "One terminal death preserves the actual nested lethal attacker");
            var records = Read<IList>(crate, "drops");
            Check(Read<int>(director, "playerEliminations") == 1 &&
                Read<int>(director, "activeRivals") == 1 && records.Count == 1,
                "Production Died subscription credits one kill and one loot crate");
            object record = records[0];
            var gun = Read<AarisWeaponSpec>(record, "gun");
            Check(gun != null && gun.id == "DMR" && Read<int>(record, "magazine") == 3 &&
                Read<int>(record, "looseAmmo") == 17 && Read<int>(record, "medkits") == 0,
                "Nested fatality preserves the bot's actual unspent inventory");
            Call(rival, "OnDied", health);
            Check(records.Count == 1 && Read<int>(director, "playerEliminations") == 1 &&
                Read<int>(director, "activeRivals") == 1,
                "Repeated death notification cannot duplicate loot, kill credit or alive decrement");
            health.RestoreHealth(200f);
            Check(Hit(health, 250f, firstAttacker) == 0f && deaths == 1 &&
                health.CurrentHealth == 0f && health.KillingAttacker == killer,
                "Post-death damage and healing cannot revive or reattribute the victim");
        }

        private static void RunMatchBoundaryChecks(Transform root)
        {
            bool passed = true;
            passed &= CheckCase("Rival-first simultaneous fatal hits resolve as defeat",
                () => CheckFinalResult(root, false, true, false));
            passed &= CheckCase("Player-first simultaneous fatal hits resolve as defeat",
                () => CheckFinalResult(root, false, true, true));
            passed &= CheckCase("Last rival death finishes a live player's match once",
                () => CheckFinalResult(root, false, false, false));
            passed &= CheckCase("Destroyed live rival leaves no phantom roster or kill credit",
                () => CheckFinalResult(root, true, false, false));
            passed &= CheckCase("An incomplete initial roster cannot award victory",
                () => CheckFinalResult(root, false, false, false, completeRoster: false));
            passed &= CheckCase("Manual ejection uses the route after aircraft destruction",
                () => CheckFlightWithoutVisual(root, false));
            passed &= CheckCase("Automatic ejection uses the route after aircraft destruction",
                () => CheckFlightWithoutVisual(root, true));
            passed &= CheckCase("Driving suspends player pickup while a rival can take the floor gun",
                () => CheckVehicleLootWhileDriving(root));
            Check(passed, "All match, aircraft and vehicle lifecycle cases");
        }

        private static bool CheckCase(string label, Action test)
        {
            try
            {
                test();
                report.AppendLine("PASS " + label);
                return true;
            }
            catch (Exception error)
            {
                report.AppendLine("FAIL " + label + ": " + error.GetBaseException().Message);
                return false;
            }
        }

        private static void CheckFinalResult(Transform root, bool destroyRival,
            bool killPlayer, bool playerFirst, bool completeRoster = true)
        {
            var scenario = Child(root, "Match boundary fixture");
            try
            {
                var player = Child(scenario.transform, "Player");
                var playerHealth = Health(player);
                var end = player.AddComponent<AarisOfflineMatchEnd>();
                var director = Child(scenario.transform, "Director")
                    .AddComponent<AarisOfflineBRDirector>();
                director.enabled = false;
                Set(director, "player", player.transform);
                Set(director, "playerHealth", playerHealth);
                Set(director, "matchEnd", end);
                Set(director, "started", true);
                Set(director, "spawnComplete", true);
                // This fixture starts at the last survivor of an already
                // admitted roster. The other slots have finished their match.
                var roster = Read<Array>(director, "rivals");
                Set(director, "spawnedRivals", completeRoster ? roster.Length : 1);
                Set(director, "activeRivals", 1);

                var actor = Child(scenario.transform, "Final rival");
                actor.transform.position = new Vector3(500f, 0f, 500f);
                var rivalHealth = Health(actor);
                Type rivalType = typeof(AarisOfflineBRDirector).Assembly.GetType(
                    "Aaris.MapReview.AarisOfflineRival", true);
                Component rival = actor.AddComponent(rivalType);
                Call(rival, "Initialize", director, rivalHealth, player.transform, playerHealth, 0);
                roster.SetValue(rival, 0);
                Call(director, "TrackRivalPosition", 0, rival, actor.transform.position);
                Call(rival, "SetCentralDormancy", true);

                if (killPlayer && playerFirst) playerHealth.ApplyDamage(250f, actor);
                if (destroyRival) Object.DestroyImmediate(actor);
                else rivalHealth.ApplyDamage(250f, player);
                if (killPlayer && !playerFirst) playerHealth.ApplyDamage(250f, actor);
                Call(director, "LateUpdate");

                bool victory = player.transform.Find("Victory Screen") != null;
                bool defeat = player.transform.Find("Defeat Screen") != null;
                int alive = Read<int>(director, "activeRivals");
                if (victory != (!killPlayer && completeRoster) || defeat != killPlayer)
                    throw new InvalidOperationException(
                        $"Victory={victory}, defeat={defeat}, live rivals={alive}");
                if (actor != null) Object.DestroyImmediate(actor);
                if (alive != 0 || Read<int>(director, "activeRivals") != 0 ||
                    Read<int>(director, "dormantRivalCount") != 0 ||
                    Read<bool[]>(director, "rivalSpatialRegistered")[0] ||
                    (destroyRival && Read<int>(director, "playerEliminations") != 0))
                    throw new InvalidOperationException("Removal was not a single roster transition.");
            }
            finally
            {
                Object.DestroyImmediate(scenario);
            }
        }

        private static void CheckFlightWithoutVisual(Transform root, bool autoEject)
        {
            var scenario = Child(root, "Aircraft boundary fixture");
            int previousFrameRate = Application.targetFrameRate;
            try
            {
                var camera = Child(scenario.transform, "Flight camera").AddComponent<Camera>();
                camera.enabled = false;
                var actor = Child(scenario.transform, "Aerial player");
                actor.SetActive(false);
                var drop = actor.AddComponent<AarisOfflineDrop>();
                // OnAction rejects inactive players. Let the required motor finish
                // Awake with this fixture's camera before installing flight state.
                Set(actor.GetComponent<AarisThirdPersonPlayer>(), "followCamera", camera);
                actor.SetActive(true);
                var capsule = actor.GetComponent<CharacterController>();
                capsule.enabled = false;
                var aircraft = Child(scenario.transform, "Cosmetic aircraft");
                var start = new Vector3(0f, 500f, 10f);
                var end = new Vector3(200f, 500f, 10f);
                Set(drop, "capsule", capsule);
                Set(drop, "view", camera);
                Set(drop, "plane", aircraft);
                Set(drop, "pathStart", start);
                Set(drop, "pathEnd", end);
                Set(drop, "pathDuration", 6f);
                Set(drop, "flightProgress", autoEject ? 0.96f : 0.35f);
                Set(drop, "phase", AarisOfflineDrop.DropPhase.InPlane);
                Set(drop, "planeReady", true);
                Object.DestroyImmediate(aircraft);

                Call(drop, "Update");
                Vector3 route = Vector3.Lerp(start, end, Read<float>(drop, "flightProgress"));
                Vector3 ridePosition = actor.transform.position;
                if (!autoEject) drop.OnAction();
                var phase = Read<AarisOfflineDrop.DropPhase>(drop, "phase");
                if (phase != AarisOfflineDrop.DropPhase.Freefall || !capsule.enabled ||
                    (actor.transform.position - (route - Vector3.up * 7f)).sqrMagnitude > 0.0001f ||
                    (!autoEject && (ridePosition - (route - Vector3.up * 6f)).sqrMagnitude > 0.0001f))
                    throw new InvalidOperationException($"Phase={phase}, position={actor.transform.position}.");
            }
            finally
            {
                Object.DestroyImmediate(scenario);
                Application.targetFrameRate = previousFrameRate;
            }
        }

        private static void CheckVehicleLootWhileDriving(Transform root)
        {
            var scenario = Child(root, "Driving and loot fixture");
            SimulationMode originalMode = Physics.simulationMode;
            float originalTimeScale = Time.timeScale;
            try
            {
                Vector3 origin = new Vector3(1000f, 1000f, 1000f);
                var ground = Child(scenario.transform, "Parking surface");
                ground.transform.position = origin - Vector3.up * .5f;
                ground.AddComponent<BoxCollider>().size = new Vector3(20f, 1f, 20f);

                var vehicle = Child(scenario.transform, "Parked rival-loot test car");
                vehicle.transform.position = origin + Vector3.up * .5f;
                var car = vehicle.AddComponent<AarisVehicleMotor>();
                car.Configure("fixture_car", 22f, 1200f);
                Physics.simulationMode = SimulationMode.Script;
                Physics.SyncTransforms();
                for (int i = 0; i < 150; i++) Physics.Simulate(.02f);
                if (!car.IsSafeToExit)
                    throw new InvalidOperationException("The fixture car never reached a safe parked state.");

                var camera = Child(scenario.transform, "Driving camera").AddComponent<Camera>();
                camera.gameObject.tag = "MainCamera";
                var player = Child(scenario.transform, "Driver");
                player.transform.position = origin + Vector3.right * 2.6f;
                var motor = player.AddComponent<AarisThirdPersonPlayer>();
                Set(motor, "followCamera", camera);
                motor.enabled = true;
                Vector3 carPosition = vehicle.transform.position;
                player.transform.position = new Vector3(carPosition.x + 2.4f, origin.y, carPosition.z);
                var inventory = player.AddComponent<AarisWeaponInventory>();
                var loot = Child(scenario.transform, "Shared loot").AddComponent<AarisWeaponLootWorld>();
                Set(loot, "player", player.transform);
                Set(loot, "inventory", inventory);

                var rival = Child(scenario.transform, "Nearby rival");
                rival.transform.position = origin + Vector3.back * 5f;
                var state = new AarisWeaponState(AarisWeaponCatalog.Get("DMR"), 17u);
                object record = Call(loot, "CreateDropped", state,
                    rival.transform.position + Vector3.right, Quaternion.identity, false, false);
                if (record == null) throw new InvalidOperationException("Floor weapon fixture could not load.");
                var pickup = Read<AarisWeaponPickup>(record, "visible");

                var session = player.AddComponent<AarisVehicleSession>();
                session.Configure(null, motor);
                Set(session, "nearbyCar", car);
                Physics.SyncTransforms();
                bool ready = session.CanEnter;
                float distance = Vector3.Distance(vehicle.transform.position, player.transform.position);
                bool entered = session.TryEnterOrExit();
                if (!entered || !session.IsDriving || inventory.isActiveAndEnabled)
                    throw new InvalidOperationException(
                        $"Car entry ready={ready}, entered={entered}, occupied={car.IsOccupied}, " +
                        $"footActive={motor.isActiveAndEnabled}, inventoryActive={inventory.isActiveAndEnabled}, distance={distance:F2}.");

                loot.RequestPickup();
                if (Read<float>(loot, "requestPickupUntil") > 0f ||
                    (bool)Call(loot, "TryTake", pickup))
                    throw new InvalidOperationException("The driver could still pick up a floor weapon.");

                Time.timeScale = 0f;
                object[] attempt = { rival.transform, null };
                if ((bool)Call(loot, "TryTakeForRival", attempt))
                    throw new InvalidOperationException("A paused rival consumed a floor weapon.");
                Time.timeScale = originalTimeScale;
                if (!(bool)Call(loot, "TryTakeForRival", attempt) ||
                    !ReferenceEquals(attempt[1], state))
                    throw new InvalidOperationException("Successful vehicle entry blocked rival floor-gun pickup.");
                attempt[1] = null;
                if ((bool)Call(loot, "TryTakeForRival", attempt))
                    throw new InvalidOperationException("The same floor weapon was transferred twice.");
            }
            finally
            {
                Physics.simulationMode = originalMode;
                Time.timeScale = originalTimeScale;
                Object.DestroyImmediate(scenario);
            }
        }

        private static void CheckFallbackEliminationPool(Transform root)
        {
            var scenario = Child(root, "Terminal fallback elimination fixture");
            float priorScale = Time.timeScale;
            try
            {
                var player = Child(scenario.transform, "Fallback local actor");
                var health = Health(player);
                var end = player.AddComponent<AarisOfflineMatchEnd>();
                var awareness = player.AddComponent<AarisTacticalAwareness>();
                var director = Child(scenario.transform, "Fallback director").AddComponent<AarisOfflineBRDirector>();
                director.enabled = false;
                Set(director, "player", player.transform);
                Set(director, "playerHealth", health);
                Set(director, "matchEnd", end);
                Call(director, "CreateStatus");
                Type rivalType = typeof(AarisOfflineBRDirector).Assembly.GetType("Aaris.MapReview.AarisOfflineRival", true);
                var victim = Child(scenario.transform, "Distinct victim object name");
                Component victimBot = victim.AddComponent(rivalType);
                Set(victimBot, "spatialSlot", 7);
                var victimHealth = Health(victim);
                Hit(victimHealth, 250f, player, true);
                var opponent = Child(scenario.transform, "Distinct killer object name");
                Component opponentBot = opponent.AddComponent(rivalType);
                Set(opponentBot, "spatialSlot", 3);
                end.WinMatch();
                Time.timeScale = 1f;
                Check(end.IsFinished &&
                    !AarisTacticalAwareness.NotifyElimination(player, victim, true),
                    "Finished match rejects normal awareness presentation and reaches the real fallback");
                var publish = (Elimination)Delegate.CreateDelegate(typeof(Elimination), director,
                    typeof(AarisOfflineBRDirector).GetMethod("ReportRivalElimination", Private));
                bool detailed = (bool)typeof(AarisOfflineBRDirector).Assembly
                    .GetType("Aaris.MapReview.AarisMobileHudStyle", true)
                    .GetField("DetailedHud", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                Text killer = Read<Text>(director, "fallbackKillKiller");
                Text target = Read<Text>(director, "fallbackKillVictim");
                Text kind = Read<Text>(director, "recentKillFeed");
                Text count = Read<Text>(director, "playerKillCountLabel");
                Check(detailed ? killer != null && target != null && kind != null && count != null :
                    killer == null && target == null && kind == null && count == null,
                    "Only the detailed HUD prebuilds the diagnostic elimination labels");
                int objects = scenario.GetComponentsInChildren<Transform>(true).Length;
                Canvas.ForceUpdateCanvases();
                long before = GC.GetAllocatedBytesForCurrentThread();
                publish(player, victim);
                long firstBytes = GC.GetAllocatedBytesForCurrentThread() - before;
                report.AppendLine("FIRST_FALLBACK_KILL_DISPATCH_GC_BYTES=" + firstBytes);
                Check(firstBytes == 0 && (!detailed || (killer.text == "YOU" && target.text == "RIVAL 08" &&
                    kind.text == "HS" && count.text == "KILLS  1")) &&
                    Read<int>(director, "playerEliminations") == 1,
                    "First terminal headshot fallback uses prewarmed actor labels and count without allocation");
                publish(opponent, victim);
                Check((!detailed || (killer.text == "RIVAL 04" && target.text == "RIVAL 08")) &&
                    Read<int>(director, "playerEliminations") == 1,
                    "Fallback preserves both cached rival identities without local kill credit");
                publish(null, victim);
                Check((!detailed || (killer.text == "WORLD" && target.text == "RIVAL 08")) &&
                    Read<int>(director, "playerEliminations") == 1,
                    "Fallback preserves the environmental attribution without local kill credit");
                before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 256; i++)
                    publish(i % 3 == 0 ? player : i % 3 == 1 ? opponent : null, victim);
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                report.AppendLine("TERMINAL_FALLBACK_KILL_DISPATCH_GC_BYTES=" + bytes);
                Check(bytes == 0 && scenario.GetComponentsInChildren<Transform>(true).Length == objects &&
                    Read<int>(director, "playerEliminations") == 87 && (!detailed || count.text == "KILLS  87"),
                    "Repeated terminal fallback dispatch allocates zero bytes and keeps the same native UI pool");
                Check(AarisTacticalAwareness.PlayerEliminations == 0,
                    "Terminal fallback cannot duplicate awareness kill credit");
            }
            finally
            {
                Time.timeScale = priorScale;
                Object.DestroyImmediate(scenario);
            }
        }

        private static void CheckHealthAndArmor(Transform root)
        {
            var health = Health(Child(root, "Healing observer victim"), 100f);
            bool restored = false;
            float damageEventLoss = 0f;
            health.HealthChanged += changed =>
            {
                if (restored) return;
                restored = true;
                changed.RestoreHealth(10f);
            };
            health.Damaged += (changed, loss, attacker) => damageEventLoss += loss;
            Check(Hit(health, 10f, null) == 10f && health.CurrentHealth == 100f &&
                damageEventLoss == 10f && health.DamageRevision == 1u,
                "Healing inside HealthChanged cannot erase a real damage notification");
            uint revision = health.DamageRevision;
            Check(Hit(health, float.NaN, null) == 0f && Hit(health, float.PositiveInfinity, null) == 0f &&
                Hit(health, -10f, null) == 0f && Hit(health, 0f, null) == 0f &&
                health.DamageRevision == revision && health.CurrentHealth == 100f,
                "Rejected damage does not change health, feedback or interruption revision");
            var armor = Health(Child(root, "Helmet victim"));
            Check(armor.TryEquipHelmet(), "Helmet equip starts with available durability");
            float bodyLoss = Hit(armor, 20f, null);
            float beforeHelmet = armor.HelmetDurability;
            float headLoss = Hit(armor, 20f, null, true);
            Check(bodyLoss == 20f && beforeHelmet == 75f && Mathf.Approximately(headLoss, 13f) &&
                Mathf.Approximately(armor.HelmetDurability, 68f),
                "Body hits preserve helmet and head hits return armor-reduced HP loss");
        }

        private static void CheckMedkit(Transform root)
        {
            var camera = Child(root, "Temporary medical camera");
            camera.tag = "MainCamera";
            var medicalCamera = camera.AddComponent<Camera>();
            var actor = Child(root, "Medical channel actor");
            var motor = actor.AddComponent<AarisThirdPersonPlayer>();
            medicalCamera.enabled = false;
            // Isolate channel interruption from unrelated ground movement.
            // The actual public input/health gates still run on live components.
            Set(motor, "controller", null);
            motor.enabled = true;
            var health = Health(actor, 100f);
            var hud = actor.AddComponent<AarisOfflineTacticalHUD>();
            Set(hud, "motor", motor);
            Set(hud, "medicalHealth", health);
            Set(hud, "medkits", 1);
            Call(hud, "StartHealing");
            Check(Read<bool>(hud, "healing"), "A live wounded actor can begin a medkit channel");
            health.RestoreHealth(40f);
            health.ApplyDamage(10f, null);
            Set(hud, "healEnd", Time.time - 1f);
            Call(hud, "UpdateHealing");
            Check(!Read<bool>(hud, "healing") && Read<int>(hud, "medkits") == 1 &&
                health.CurrentHealth == 130f,
                "A hit interrupts healing even when HP stays above the channel's starting HP");

            Set(health, "current", 100f);
            Call(hud, "StartHealing");
            health.TryEquipHelmet();
            Set(hud, "healEnd", Time.time - 1f);
            Call(hud, "UpdateHealing");
            Check(!Read<bool>(hud, "healing") && Read<int>(hud, "medkits") == 0 &&
                health.CurrentHealth == 175f,
                "A new uninterrupted channel consumes exactly one medkit and heals once");
            int granted = (int)Call(hud, "AddDeathCrateMedkits", int.MaxValue);
            int repeated = (int)Call(hud, "AddDeathCrateMedkits", 1);
            Check(granted == 5 && repeated == 0 && Read<int>(hud, "medkits") == 5,
                "Crate medkit grants saturate authored capacity without overflow or duplication");
            CheckMedicalReach(root, actor, motor, hud);
        }

        private static void CheckMedicalReach(Transform root, GameObject actor,
            AarisThirdPersonPlayer motor, AarisOfflineTacticalHUD hud)
        {
            Vector3 origin = new Vector3(1000f, 1000f, 1000f);
            actor.transform.position = origin;
            var capsule = actor.GetComponent<CharacterController>();
            capsule.radius = .2f;
            Set(hud, "medicalController", capsule);
            var visual = Child(root, "Temporary medical pickup");
            visual.transform.position = origin + Vector3.right * 1.8f;
            Type siteType = typeof(AarisOfflineTacticalHUD).GetNestedType("MedicalSite",
                BindingFlags.NonPublic);
            object site = Activator.CreateInstance(siteType, true);
            Set(site, "visual", visual);
            Set(site, "position", visual.transform.position);
            FieldInfo kind = siteType.GetField("kind", Private);
            kind.SetValue(site, Enum.Parse(kind.FieldType, "Medkit"));
            var wall = Child(root, "Low medical pickup divider");
            // Across this .12m thickness the standing ray stays above .576m,
            // while the crouched ray enters below .533m. Keep a real gap for
            // standing without allowing the lower stance through the divider.
            wall.transform.position = origin + new Vector3(.9f, .28f, 0f);
            var box = wall.AddComponent<BoxCollider>();
            box.size = new Vector3(.12f, .56f, 1.2f);
            foreach (float height in new[] { 1.8f, 1.2f, .5f, 1.8f })
            {
                capsule.height = height;
                capsule.center = Vector3.up * height * .5f;
                Physics.SyncTransforms();
                bool reachable = (bool)Call(hud, "CanCollectMedical", site, true);
                bool expectedReachable = height > 1.6f;
                Check(reachable == expectedReachable,
                    "Medical pickup uses current standing/crouch/prone eye height=" + height +
                    " expectedReachable=" + expectedReachable + " actualReachable=" + reachable);
            }
            wall.transform.position = origin + new Vector3(.9f, .8f, 0f);
            box.size = new Vector3(.12f, 1.6f, 1.2f);
            Physics.SyncTransforms();
            var cover = Child(root, "Medical authored cover index").AddComponent<AarisNearbyColliders>();
            Set(cover, "obstacles", new Collider[] { box });
            Set(cover, "worldBounds", new Bounds[1]);
            Set(cover, "localBoxBounds", new Bounds[1]);
            Set(cover, "worldToBox", new Matrix4x4[1]);
            Set(cover, "streamed", new bool[1]);
            Set(cover, "disabledByStreaming", new bool[1]);
            Set(cover, "probeVisited", new int[1]);
            Set(cover, "target", actor.transform);
            Call(cover, "IndexCollider", 0);
            Set(cover, "indexReady", true);
            Set(cover, "query", 1);
            Set(cover, "lastPosition", origin);
            Set(motor, "nearbyColliders", cover);
            // Awake disables an unbound streamer. The fixture has now
            // installed its real target and authored index, so admit queries.
            cover.enabled = true;
            Check(cover.isActiveAndEnabled, "Medical pickup cover index is active");
            Check(!(bool)Call(hud, "CanCollectMedical", site, true),
                "Active wall blocks actual medical pickup ray");
            box.enabled = false;
            Read<bool[]>(cover, "disabledByStreaming")[0] = true;
            Physics.SyncTransforms();
            Check(!(bool)Call(hud, "CanCollectMedical", site, true),
                "Streamed-out wall still blocks medical pickup");
            Set(hud, "medkits", 0);
            Set(hud, "medicalSitesLoaded", true);
            Read<IList>(hud, "medicalSites").Add(site);
            Read<IList>(hud, "activeMedicalSites").Add(site);
            // Match the production loaded-state invariant: a loaded compound
            // list owns a spatial index. Otherwise StreamMedicalSites returns
            // before exercising either the denied or successful pickup path.
            Type indexType = typeof(AarisOfflineTacticalHUD).GetField("medicalSiteIndex", Private).FieldType;
            // Reflection needs the full signature, including the same island-point mode as PrepareMedicalSites.
            object medicalIndex = Activator.CreateInstance(indexType, Private, null, new object[] { 1, 64d, true }, null);
            Call(medicalIndex, "Add", 0, visual.transform.position.x,
                visual.transform.position.z, 0f, 0f);
            Set(hud, "medicalSiteIndex", medicalIndex);
            Set(hud, "nextMedicalScan", Time.unscaledTime + 60f);
            Set(hud, "nextMedicalPickup", Time.unscaledTime - 1f);
            Call(hud, "StreamMedicalSites");
            Check(Read<int>(hud, "medkits") == 0 && !Read<bool>(site, "taken"),
                "Denied streamed-wall pickup neither grants medkit nor consumes its record");
            box.enabled = true;
            Read<bool[]>(cover, "disabledByStreaming")[0] = false;
            Physics.SyncTransforms();
            Check(!(bool)Call(hud, "CanCollectMedical", site, true),
                "Re-enabled wall remains a medical pickup barrier");
            wall.SetActive(false);
            Physics.SyncTransforms();
            Check((bool)Call(hud, "CanCollectMedical", site, true),
                "Removing wall restores medical reach while own capsule is ignored");
            var drop = actor.GetComponent<AarisOfflineDrop>();
            if (drop == null) drop = actor.AddComponent<AarisOfflineDrop>();
            Set(hud, "drop", drop);
            Set(drop, "phase", AarisOfflineDrop.DropPhase.Gliding);
            Call(hud, "StreamMedicalSites");
            Check(visual.activeSelf && Read<int>(hud, "medkits") == 0 && !Read<bool>(site, "taken"),
                "A visible medkit can stream before touchdown without being collected");
            Set(drop, "phase", AarisOfflineDrop.DropPhase.Landed);
            Set(hud, "nextMedicalPickup", Time.unscaledTime - 1f);
            Call(hud, "StreamMedicalSites");
            Check(Read<int>(hud, "medkits") == 1 && Read<bool>(site, "taken"),
                "Reachable medical pickup grants exactly one medkit and consumes its record");
        }
    }
}
#endif
