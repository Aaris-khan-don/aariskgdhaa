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
    /// <summary>Native exit geometry and damage-authority regression fixture; no asset saves.</summary>
    [InitializeOnLoad]
    public static class AarisVehicleEdgeCasesQA
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private const string PlayKey = "AarisVehicleEdgeCasesQA.Play";
        private static readonly string PlayFolder = Path.Combine(Path.GetTempPath(), "aaris-vehicle-edge-play");

        static AarisVehicleEdgeCasesQA()
        {
            EditorApplication.update += TickPlay;
            Application.logMessageReceived += OnPlayLog;
        }

        // Omit -quit: completion leaves Play Mode, writes the report and exits.
        public static void RunPlay()
        {
            // Let the default Search database finish startup before Play
            // reloads the domain. Keep all runtime error accounting intact.
            EditorApplication.delayCall += () => EditorApplication.delayCall += BeginNative;
        }

        private static void BeginNative()
        {
            Require(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode &&
                !EditorApplication.isCompiling, "BATCH_IDLE_EDITOR_REQUIRED");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                Require(!SceneManager.GetSceneAt(i).isDirty, "UNSAVED_SCENE");
            Directory.CreateDirectory(PlayFolder);
            File.WriteAllText(Path.Combine(PlayFolder, "report.txt"),
                "UNITY=" + Application.unityVersion + "\nMODE=PLAY_NATIVE_CONTACTS\n");
            SessionState.SetInt(PlayKey + ".errors", 0);
            SessionState.SetInt(PlayKey + ".failures", 0);
            SessionState.SetFloat(PlayKey + ".capture", Time.captureDeltaTime);
            SessionState.SetFloat(PlayKey + ".deadline", (float)EditorApplication.timeSinceStartup + 180f);
            SessionState.SetString(PlayKey, "starting");
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorApplication.EnterPlaymode();
        }

        private static void PlayNote(string line) =>
            File.AppendAllText(Path.Combine(PlayFolder, "report.txt"), line + "\n");

        private static void OnPlayLog(string condition, string trace, LogType type)
        {
            if (string.IsNullOrEmpty(SessionState.GetString(PlayKey, "")) ||
                type != LogType.Error && type != LogType.Exception && type != LogType.Assert) return;
            SessionState.SetInt(PlayKey + ".errors", SessionState.GetInt(PlayKey + ".errors", 0) + 1);
            PlayNote("RUNTIME_ERROR " + type + " " + condition.Split('\n')[0]);
        }

        private static void TickPlay()
        {
            string state = SessionState.GetString(PlayKey, "");
            if (string.IsNullOrEmpty(state)) return;
            try
            {
                if (state == "stopping")
                {
                    if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                    int errors = SessionState.GetInt(PlayKey + ".errors", 0);
                    int failures = SessionState.GetInt(PlayKey + ".failures", 0);
                    Time.captureDeltaTime = SessionState.GetFloat(PlayKey + ".capture", 0f);
                    SessionState.SetString(PlayKey, "");
                    PlayNote("ERRORS=" + errors + " FAILURES=" + failures);
                    PlayNote("RESULT=" + (errors + failures == 0 ? "PASS" : "FAIL"));
                    EditorApplication.Exit(errors + failures == 0 ? 0 : 1);
                    return;
                }
                if (EditorApplication.timeSinceStartup > SessionState.GetFloat(PlayKey + ".deadline", 0f))
                    throw new InvalidOperationException("PLAY_TIMEOUT");
                if (!EditorApplication.isPlaying) return;
                if (state == "starting")
                {
                    // Stable movement delta for controller velocity sampling;
                    // actual contact generation still uses native PhysX below.
                    Time.captureDeltaTime = .02f;
                    SessionState.SetInt(PlayKey + ".startFrame", Time.frameCount);
                    SessionState.SetString(PlayKey, "running");
                    return;
                }
                if (Time.frameCount - SessionState.GetInt(PlayKey + ".startFrame", 0) < 3) return;
                PlayNote("PLAY_FRAMES=" + Time.frameCount);
                string[] cases = { "controller-contact", "controller-stationary", "controller-grazing",
                    "controller-approaching", "rigidbody-contact", "exit-standing", "exit-offset-centre",
                    "exit-slope-35", "exit-slope-45", "route-low-wall", "route-beam",
                    "receiver-controller-contact", "receiver-controller-stationary",
                    "receiver-controller-grazing", "receiver-controller-approaching",
                    "receiver-controller-restored", "bot-front", "bot-reverse", "bot-graze",
                    "bot-away", "bot-lethal", "bot-parked", "bot-miss", "bot-crowded",
                    "bot-crowded-deep", "bot-crowded-overflow", "swipe-density",
                    "vehicle-weapon-health", "vehicle-wreck-blast", "vehicle-parking-support",
                    "bot-drive", "bot-fast", "bot-backup", "bot-dodge", "bot-blind",
                    "bot-overlap-front", "bot-overlap-reverse", "bot-overlap-stale", "bot-overlap-warp",
                    "bot-ledge", "bot-occluded", "bot-opposite-side", "bot-low-rail", "bot-head-beam", "bot-gap" };
                int failed = 0;
                foreach (string kind in cases)
                {
                    try
                    {
                        if (kind.StartsWith("bot-", StringComparison.Ordinal)) CheckBotStrike(kind);
                        else if (kind == "swipe-density") CheckSwipe();
                        else if (kind == "vehicle-weapon-health") CheckVehicleWeaponHealth();
                        else if (kind == "vehicle-wreck-blast") CheckVehicleWreckBlast();
                        else if (kind == "vehicle-parking-support") CheckParkingSupport();
                        else if (kind.StartsWith("controller-", StringComparison.Ordinal) ||
                            kind.StartsWith("receiver-", StringComparison.Ordinal) || kind == "rigidbody-contact")
                            CheckPlayContact(kind);
                        else Check(kind);
                        PlayNote("PASS " + kind);
                    }
                    catch (Exception error)
                    {
                        failed++;
                        Exception cause = error is TargetInvocationException && error.InnerException != null
                            ? error.InnerException : error;
                        PlayNote("FAIL " + kind + " " + cause.GetType().Name + " " + cause.Message);
                    }
                }
                SessionState.SetInt(PlayKey + ".failures", failed);
                SessionState.SetString(PlayKey, "stopping");
                EditorApplication.ExitPlaymode();
            }
            catch (Exception error)
            {
                PlayNote("FAIL PLAY_SETUP " + error.GetType().Name + " " + error.Message);
                SessionState.SetInt(PlayKey + ".failures", SessionState.GetInt(PlayKey + ".failures", 0) + 1);
                SessionState.SetString(PlayKey, "stopping");
                if (EditorApplication.isPlayingOrWillChangePlaymode) EditorApplication.ExitPlaymode();
            }
        }

        private static void CheckVehicleWeaponHealth()
        {
            var root = new GameObject("Weapon health QA vehicle");
            try
            {
                var car = root.AddComponent<AarisVehicleMotor>();
                var hit = root.AddComponent<BoxCollider>();
                var damage = typeof(AarisEquippedGun).GetMethod("ApplyDamage",
                    BindingFlags.Static | BindingFlags.NonPublic, null,
                    new[] { typeof(Collider), typeof(float), typeof(GameObject) }, null);
                Require(damage != null, "VEHICLE_WEAPON_DAMAGE_ROUTE");
                bool Hit(float amount) => (bool)damage.Invoke(null, new object[] { hit, amount, null });
                Require(Mathf.Approximately(car.CurrentHealth, AarisVehicleMotor.MaximumHealth), "VEHICLE_FULL_HP");
                Require(Hit(100f), "VEHICLE_BULLET_RECEIVER");
                Require(Mathf.Abs(car.CurrentHealth - 500f) < .001f, "VEHICLE_BULLET_LOSS");
                car.ApplyDamage(float.NaN, null);
                car.ApplyDamage(-10f, null);
                Require(Mathf.Abs(car.CurrentHealth - 500f) < .001f, "VEHICLE_INVALID_DAMAGE");
                Require(Hit(600f), "VEHICLE_LETHAL_HIT");
                Require(car.IsWrecked && car.CurrentHealth == 0f && root.activeSelf, "VEHICLE_SOLID_WRECK");
                Require(!Hit(20f), "VEHICLE_NO_REPEATED_HIT");
                car.RestoreStreamedDamage(1f);
                Require(car.IsWrecked && car.CurrentHealth == 0f, "VEHICLE_WRECK_STREAM_PERSISTENCE");
            }
            finally { Object.DestroyImmediate(root); }
        }

        private delegate bool ResolveParking<T>(T record, out Vector3 spot, float offsetX, float offsetZ);

        private static void CheckParkingSupport()
        {
            var resolve = typeof(AarisVehicleWorld).GetMethod("TryResolve", Private);
            var verify = typeof(AarisVehicleEdgeCasesQA).GetMethod("VerifyParkingSupport",
                BindingFlags.Static | BindingFlags.NonPublic);
            verify.MakeGenericMethod(resolve.GetParameters()[0].ParameterType).Invoke(null, new object[] { resolve });
        }

        private static void VerifyParkingSupport<T>(MethodInfo resolveMethod)
        {
            const float ground = -8f;
            var root = new GameObject("Parking support QA");
            var data = new TerrainData { heightmapResolution = 33, size = new Vector3(40f, 20f, 40f) };
            try
            {
                Terrain Tile(float x)
                {
                    var obj = Terrain.CreateTerrainGameObject(data);
                    obj.transform.SetParent(root.transform, false);
                    obj.transform.position = new Vector3(x, ground, 160f);
                    return obj.GetComponent<Terrain>();
                }
                Terrain adjacent = Tile(200f);
                Terrain[] tiles = { Tile(0f), Tile(40f), Tile(80f), Tile(160f), adjacent };

                var worldObject = new GameObject("Isolated vehicle queries");
                worldObject.transform.SetParent(root.transform, false);
                worldObject.SetActive(false);
                var world = worldObject.AddComponent<AarisVehicleWorld>();
                Set(world, "terrainCache", tiles);
                var resolve = (ResolveParking<T>)resolveMethod.CreateDelegate(typeof(ResolveParking<T>), world);
                var record = Activator.CreateInstance<T>();
                var recordType = typeof(T);
                var pointField = recordType.GetField("point");
                var point = Activator.CreateInstance(pointField.FieldType);
                var pointType = pointField.FieldType;
                pointType.GetField("x").SetValue(point, 180f);
                pointType.GetField("y").SetValue(point, ground);
                pointType.GetField("z").SetValue(point, 180f);
                pointField.SetValue(record, point);
                var vehicle = recordType.GetField("type");
                vehicle.SetValue(record, Activator.CreateInstance(vehicle.FieldType));
                recordType.GetField("rotation").SetValue(record, Quaternion.identity);

                Physics.SyncTransforms();
                Require(resolve(record, out Vector3 flat, 0f, 0f) &&
                    Mathf.Abs(flat.y - (ground + .71f)) < .002f, "flat-parking-shifted");
                MeasureParking("flat-fourth-tile", resolve, record, flat);

                // Supply real, continuous road physics in both cases. An
                // unloaded neighbour must still reject tyres outside the tile.
                Box(root.transform, "Road across tile seam", new Vector3(200f, ground - .15f, 180f),
                    new Vector3(10f, .3f, 10f));
                pointType.GetField("x").SetValue(point, 199.8f);
                Physics.SyncTransforms();
                Require(resolve(record, out _, 0f, 0f), "adjacent-terrain-rejected");
                adjacent.gameObject.SetActive(false);
                Physics.SyncTransforms();
                Require(!resolve(record, out _, 0f, 0f), "missing-tile-accepted-over-native-road");
                adjacent.gameObject.SetActive(true);
                Set(world, "nextTerrainRefresh", 0f);
                Physics.SyncTransforms();
                Require(resolve(record, out _, 0f, 0f), "restored-neighbour-stayed-missing");

                var deck = new Vector3(180f, ground + 6f, 180f);
                for (int i = 0; i < 12; i++)
                    Box(root.transform, "Deck support layer", deck + Vector3.down * (.05f + i * .16f),
                        new Vector3(8f, .1f, 8f));
                recordType.GetField("previouslySpawned").SetValue(record, true);
                recordType.GetField("position").SetValue(record, deck + Vector3.up * .71f);
                Physics.SyncTransforms();
                Require(Physics.RaycastAll(deck + Vector3.up * 3f, Vector3.down, 5f,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore).Length == 12,
                    "dense-deck-query-control");
                Require(resolve(record, out Vector3 parked, 0f, 0f) &&
                    Mathf.Abs(parked.y - (deck.y + .71f)) < .002f, "raised-deck-parking-shifted");
                MeasureParking("stacked-deck", resolve, record, parked);

                Box(root.transform, "Parked wall", deck + Vector3.up * .8f, Vector3.one);
                Physics.SyncTransforms();
                Require(!resolve(record, out _, 0f, 0f), "vehicle-parking-missed-live-wall");
            }
            finally
            {
                root.SetActive(false);
                Object.Destroy(root);
                Object.Destroy(data);
            }
        }

        private static void MeasureParking<T>(string label, ResolveParking<T> resolve, T record, Vector3 expected)
        {
            for (int i = 0; i < 20; i++) resolve(record, out _, 0f, 0f);
            using var scope = new AarisCombatSoakAllocationScope();
            var times = new double[9];
            const int calls = 384;
            long events = 0;
            bool stable = true;
            for (int sample = 0; sample < times.Length; sample++)
            {
                scope.Start();
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                for (int i = 0; i < calls; i++)
                    stable &= resolve(record, out Vector3 spot, 0f, 0f) &&
                        (spot - expected).sqrMagnitude < .000001f;
                long ticks = System.Diagnostics.Stopwatch.GetTimestamp() - started;
                events += scope.Stop().events;
                times[sample] = ticks * 1000000d / (calls * (double)System.Diagnostics.Stopwatch.Frequency);
            }
            Require(stable, "unstable-parking-probe-results");
            Array.Sort(times);
            PlayNote(FormattableString.Invariant(
                $"PARK_SUPPORT {label} n={calls * times.Length} median_us={times[4]:F3} alloc_events={events}"));
        }

        private static void CheckVehicleWreckBlast()
        {
            var root = new GameObject("Temporary wreck explosion QA");
            try
            {
                var carObject = new GameObject("Wreck");
                carObject.transform.SetParent(root.transform);
                carObject.transform.position = Origin;
                var car = carObject.AddComponent<AarisVehicleMotor>();
                carObject.GetComponent<Rigidbody>().isKinematic = true;
                carObject.AddComponent<BoxCollider>().size = new Vector3(2, 2, 3);
                Vector3 blast = Origin + Vector3.up;
                AarisOfflineHealth Target(string name, Vector3 offset)
                {
                    var health = Victim(root.transform, name);
                    health.transform.position = blast + offset;
                    health.gameObject.AddComponent<BoxCollider>().size = Vector3.one * .5f;
                    return health;
                }
                var near = Target("Exposed", Vector3.right * 2);
                var far = Target("Far exposed", Vector3.left * 4.5f);
                var blocked = Target("Covered", Vector3.back * 4);
                var outside = Target("Outside radius", Vector3.forward * 8);
                Box(root.transform, "Solid cover", blast + Vector3.back * 2.5f,
                    new Vector3(2, 3, .4f));
                Box(near.transform, "Duplicate limb", near.transform.position + Vector3.up * .3f,
                    Vector3.one * .5f);
                var seated = Victim(carObject.transform, "Occupant without active capsule");
                var session = seated.gameObject.AddComponent<AarisVehicleSession>();
                Set(car, "driver", session);
                var attacker = new GameObject("Attacker");
                attacker.transform.SetParent(root.transform);
                // Fill the broad-phase buffers without blocking the target rays.
                for (int i = 0; i < 110; i++)
                    Box(root.transform, "Dense debris " + i, blast + Vector3.up * 3f +
                        new Vector3(i % 11 * .08f, i / 11 * .08f, 1), Vector3.one * .06f);
                int hits = 0;
                bool credit = false, explosion = false;
                near.Damaged += (_, amount, who) => { hits++; credit = who == attacker; };
                near.DamageReceived += (_, notice) => explosion =
                    notice.Kind == AarisDamageKind.Explosion && notice.Origin == blast;
                Physics.SyncTransforms();

                car.ApplyDamage(AarisVehicleMotor.MaximumHealth, attacker);
                float nearLoss = near.MaximumHealth - near.CurrentHealth;
                float farLoss = far.MaximumHealth - far.CurrentHealth;
                Require(car.IsWrecked && nearLoss > farLoss && farLoss > 0f &&
                    nearLoss <= 90f, "WRECK_DISTANCE_FALLOFF");
                Require(blocked.CurrentHealth == blocked.MaximumHealth &&
                    outside.CurrentHealth == outside.MaximumHealth, "WRECK_COVER_AND_RANGE");
                Require(hits == 1 && credit && explosion, "WRECK_ONCE_AND_ATTACKER_CREDIT");
                Require(Mathf.Abs(seated.MaximumHealth - seated.CurrentHealth - 90f) < .001f,
                    "WRECK_OCCUPANT_WITHOUT_COLLIDER");
                car.ApplyDamage(100f, attacker);
                Require(hits == 1 && Mathf.Abs(near.MaximumHealth - near.CurrentHealth - nearLoss) < .001f,
                    "WRECK_IRREVERSIBLE_ONE_BLAST");
            }
            finally { Object.DestroyImmediate(root); }
        }

        private static void CheckSwipe()
        {
            foreach (int height in new[] { 540, 720, 1080, 1440, 2160 })
            foreach (int frames in new[] { 1, 2, 15, 30, 60, 120 })
            {
                Vector2 step = new Vector2(.25f, -.15f) * height / frames;
                Vector2 total = Vector2.zero;
                for (int i = 0; i < frames; i++)
                    total += AarisThirdPersonPlayer.SwipeDegrees(step, height);
                Require(Vector2.Distance(total, new Vector2(21.6f, -10.8f)) < .001f,
                    "SWIPE_DENSITY_OR_RATE");
            }
        }

        private static void CheckBotStrike(string kind)
        {
            var root = new GameObject("Rival bumper QA");
            var mode = Physics.simulationMode;
            try
            {
                var vehicle = new GameObject("Bumper");
                vehicle.transform.SetParent(root.transform);
                vehicle.transform.position = Origin + Vector3.up * .71f;
                var motor = vehicle.AddComponent<AarisVehicleMotor>();
                motor.Configure("QA", 25f, 1250f);
                var body = vehicle.GetComponent<Rigidbody>();
                body.useGravity = false;
                var driver = new GameObject("Driver");
                driver.transform.SetParent(vehicle.transform);
                var session = driver.AddComponent<AarisVehicleSession>();
                Set(motor, "driver", session);
                int crowdCount = kind == "bot-crowded" ? 72 : kind == "bot-crowded-deep" ? 160 :
                    kind == "bot-crowded-overflow" ? 320 : 0;
                // Solid sub-colliders in the bumper query, away from the rival.
                // No simulation step moves the car through this test geometry.
                for (int i = 0; i < crowdCount; i++)
                {
                    var fragment = new GameObject("Bumper query scenery").AddComponent<BoxCollider>();
                    fragment.transform.SetParent(root.transform);
                    fragment.transform.position = Origin + new Vector3(
                        (i % 10 - 5) * .09f, .72f + (i / 10 % 4) * .08f, i / 40 * .08f);
                    fragment.size = Vector3.one * .06f;
                }
                var health = Victim(root.transform, "Offline rival");
                bool moving = kind == "bot-drive" || kind == "bot-fast" || kind == "bot-backup";
                bool changeSide = kind == "bot-opposite-side" || kind == "bot-low-rail" || kind == "bot-head-beam";
                bool evade = kind == "bot-dodge" || kind == "bot-blind" || kind == "bot-ledge" ||
                    kind == "bot-occluded" || changeSide || kind == "bot-gap";
                bool deep = kind.StartsWith("bot-overlap-", StringComparison.Ordinal);
                float sign = kind == "bot-reverse" || kind == "bot-backup" ||
                    kind == "bot-overlap-reverse" ? -1f : 1f;
                health.transform.position = Origin + new Vector3(0f, .08f,
                    sign * (evade ? 9f : moving ? 4.15f : deep ? 2.32f : kind == "bot-miss" ? 2.34f : 2.23f));
                var capsule = health.gameObject.AddComponent<CharacterController>();
                capsule.height = 1.8f; capsule.center = Vector3.up * .9f;
                capsule.radius = .32f; capsule.skinWidth = .02f;
                var rival = health.gameObject.AddComponent(typeof(AarisOfflineHealth).Assembly
                    .GetType("Aaris.MapReview.AarisOfflineRival", true));
                Set(rival, "health", health);
                Set(rival, "capsule", capsule);
                int events = 0;
                health.Damaged += (_, __, attacker) =>
                {
                    Require(attacker == driver, "STRIKE_CREDIT");
                    events++;
                };
                Physics.SyncTransforms();
                body.linearVelocity = kind == "bot-parked" ? Vector3.zero :
                    kind == "bot-graze" ? Vector3.right * 15f :
                    kind == "bot-away" ? Vector3.back * 15f :
                    Vector3.forward * sign * (kind == "bot-lethal" ? 15f : kind == "bot-fast" ? 23f : 10f);
                if (evade)
                {
                    Set(session, "car", motor);
                    Set(rival, "playerTarget", driver.transform);
                    Set(rival, "avoidanceHandedness", 1f);
                    health.transform.forward = kind == "bot-blind" ? Vector3.forward : Vector3.back;
                    void Obstacle(Vector3 location, Vector3 size)
                    {
                        var box = new GameObject("Dodge geometry").AddComponent<BoxCollider>();
                        box.transform.SetParent(root.transform);
                        box.transform.position = Origin + location;
                        box.size = size;
                    }
                    if (kind == "bot-gap")
                    {
                        for (int i = -1; i <= 1; ++i)
                            Obstacle(new Vector3(i * 1.8f, -.5f, 9f), new Vector3(.8f, 1f, 5f));
                    }
                    else if (kind != "bot-ledge") Obstacle(new Vector3(0f, -.5f, 9f), new Vector3(7f, 1f, 5f));
                    if (kind == "bot-low-rail") Obstacle(new Vector3(.75f, .26f, 9f), new Vector3(.15f, .52f, 5f));
                    if (kind == "bot-head-beam") Obstacle(new Vector3(.75f, 1.64f, 9f), new Vector3(.15f, .20f, 5f));
                    if (kind == "bot-occluded") Obstacle(new Vector3(0f, 1f, 5f), new Vector3(7f, 3f, .3f));
                    if (kind == "bot-opposite-side") Obstacle(new Vector3(1f, 1f, 9f), new Vector3(.3f, 3f, 5f));
                    Physics.SyncTransforms();
                    bool dodged = (bool)Call(rival, "EvadeVehicle", Time.time, health.transform.position, 81f);
                    Require(dodged == (kind == "bot-dodge" || changeSide), "DODGE_VISIBILITY_OR_SUPPORT");
                    if (changeSide)
                        Require(((Vector3)rival.GetType().GetField("dodgeDirection", Private).GetValue(rival)).x < 0f,
                            "DODGE_CLEAR_SIDE");
                    return;
                }
                if (deep)
                {
                    // Author successive actual chassis poses without native
                    // collision callbacks. This isolates standing CCT overlap.
                    body.linearVelocity = Vector3.forward * (sign * 24f);
                    Call(motor, "FixedUpdate");
                    Require(events == 0, "STRIKE_BEFORE_CONTACT");
                    body.position += Vector3.forward * (sign * (kind == "bot-overlap-warp" ? 2f : .48f));
                    if (kind == "bot-overlap-stale") Set(motor, "previousBumperTime", Time.fixedTime - 1f);
                    Physics.SyncTransforms();
                    Call(motor, "FixedUpdate");
                    Call(motor, "FixedUpdate");
                    bool valid = kind == "bot-overlap-front" || kind == "bot-overlap-reverse";
                    Require(events == (valid ? 1 : 0) && health.IsDead == valid, "STRIKE_OVERLAP_COUNT");
                    if (valid) Require(health.KillingAttacker == driver &&
                        ((Vector3)Call(rival, "StrikeTravel", .02f)).z * sign > 0f, "STRIKE_OVERLAP_DIRECTION");
                    return;
                }
                if (moving)
                {
                    Physics.simulationMode = SimulationMode.Script;
                    body.linearDamping = 0f;
                    body.constraints = RigidbodyConstraints.FreezeRotation | RigidbodyConstraints.FreezePositionY;
                    for (int i = 0; i < 30 && events == 0; i++)
                    {
                        Call(motor, "FixedUpdate");
                        Physics.Simulate(.02f);
                    }
                }
                Call(motor, "FixedUpdate");
                Call(motor, "FixedUpdate");
                bool strike = crowdCount > 0 || moving || kind == "bot-lethal" ||
                    kind == "bot-front" || kind == "bot-reverse";
                Require(events == (strike ? 1 : 0), "STRIKE_COUNT_" + events);
                if (crowdCount > 0)
                {
                    var buffer = (Collider[])typeof(AarisVehicleMotor)
                        .GetField("impactCandidates", Private).GetValue(motor);
                    Require(buffer.Length == 256, "STRIKE_RETAINED_BUFFER_CAPACITY");
                    foreach (Collider hit in buffer)
                        Require(ReferenceEquals(hit, null), "STRIKE_BUFFER_RETAINED_COLLIDER");
                }
                Require(health.IsDead == (kind == "bot-lethal" || kind == "bot-fast"), "STRIKE_FATALITY");
                if (health.IsDead) Require(health.KillingAttacker == driver, "STRIKE_KILL_CREDIT");
                if (strike && !health.IsDead)
                {
                    Vector3 start = capsule.transform.position;
                    for (int i = 0; i < 24; i++)
                        capsule.Move((Vector3)Call(rival, "StrikeTravel", .02f));
                    float distance = (capsule.transform.position.z - start.z) * sign;
                    PlayNote("STRIKE " + kind + " hp=" + health.CurrentHealth + " distance=" + distance);
                    Require(distance > 1.9f && distance < 2.2f, "STRIKE_TRAVEL");
                }
            }
            finally
            {
                Object.DestroyImmediate(root);
                Physics.simulationMode = mode;
            }
        }

        private static void CheckPlayContact(string kind)
        {
            string label = kind;
            bool receiverCase = kind.StartsWith("receiver-", StringComparison.Ordinal);
            bool restoredReceiver = kind == "receiver-controller-restored";
            if (receiverCase) kind = restoredReceiver ? "controller-contact" : kind.Substring(9);
            var root = new GameObject("Temporary native contact QA");
            SimulationMode simulation = Physics.simulationMode;
            try
            {
                Physics.simulationMode = SimulationMode.Script;
                var carObject = new GameObject("Moving car"); carObject.transform.SetParent(root.transform);
                carObject.transform.position = Origin + Vector3.up * .71f;
                var car = carObject.AddComponent<AarisVehicleMotor>();
                car.Configure("QA", 20f, 1250f);
                var body = carObject.GetComponent<Rigidbody>();
                body.useGravity = false; body.linearDamping = 0f;
                body.constraints = RigidbodyConstraints.FreezeRotation | RigidbodyConstraints.FreezePositionY;
                var carWitness = carObject.AddComponent<AarisVehicleContactProbe>();
                var victim = Victim(root.transform, "Contact victim");
                victim.transform.position = Origin + new Vector3(0f, .08f, 3.2f);
                var witness = victim.gameObject.AddComponent<AarisVehicleContactProbe>();
                int damageEvents = 0;
                victim.Damaged += (_, __, ___) => damageEvents++;
                bool dynamicApproach = kind == "controller-approaching" || kind == "rigidbody-contact";
                CharacterController controller = null;
                AarisRivalHitReceiver receiver = null;
                CapsuleCollider query = null;
                int authoredLayer = victim.gameObject.layer;
                if (kind == "rigidbody-contact")
                {
                    var target = victim.gameObject.AddComponent<CapsuleCollider>();
                    target.height = 1.8f; target.center = Vector3.up * .9f; target.radius = .32f;
                }
                else
                {
                    controller = victim.gameObject.AddComponent<CharacterController>();
                    // Configure the first native admission once while disabled;
                    // never reinsert the controller in a movement sample.
                    if (receiverCase) controller.enabled = false;
                    controller.height = 1.8f; controller.center = Vector3.up * .9f;
                    controller.radius = .32f; controller.skinWidth = .02f; controller.minMoveDistance = 0f;
                    if (!dynamicApproach)
                    {
                        // Actual Move crosses the front panel by millimetres;
                        // low actor speed cannot masquerade as car impact.
                        victim.transform.position = Origin + new Vector3(0f, .08f, 2.248f);
                    }
                    if (receiverCase)
                    {
                        controller.enabled = true;
                        receiver = (AarisRivalHitReceiver)typeof(AarisRivalHitReceiver)
                            .GetMethod("Create", BindingFlags.Static | BindingFlags.NonPublic)
                            .Invoke(null, new object[] { controller });
                        Require(receiver != null, "RECEIVER_ADMISSION_FAILED");
                        Require((bool)Call(receiver, "SetActive", true), "RECEIVER_NOT_ACTIVE");
                        query = (CapsuleCollider)typeof(AarisRivalHitReceiver)
                            .GetProperty("QueryCollider", Private).GetValue(receiver);
                        Require(!Physics.GetIgnoreLayerCollision(2, carObject.layer), "RECEIVER_LAYER_BLOCKS_CAR");
                        CheckPublishedQuery(receiver, controller, query);
                        if (restoredReceiver)
                        {
                            Call(receiver, "SetActive", false);
                            Require(victim.gameObject.layer == authoredLayer && !query.enabled,
                                "RECEIVER_LAYER_OR_QUERY_NOT_RESTORED");
                        }
                    }
                }
                Physics.SyncTransforms();
                body.linearVelocity = kind == "controller-stationary" ? Vector3.zero :
                    kind == "controller-grazing" ? Vector3.right * 10f : Vector3.forward * 10f;
                if (dynamicApproach)
                {
                    // Physics.Simulate dispatches real contact callbacks; it
                    // does not call FixedUpdate, so invoke that real motor step
                    // explicitly before every fixed 10 ms native simulation.
                    for (int i = 0; i < 35; i++)
                    {
                        Call(car, "FixedUpdate");
                        Physics.Simulate(.01f);
                        if (controller != null)
                        {
                            controller.Move(Vector3.down * .002f);
                            if (receiverCase && !restoredReceiver)
                                CheckPublishedQuery(receiver, controller, query);
                        }
                    }
                }
                else
                {
                    for (int i = 0; i < 20; i++)
                    {
                        controller.Move(Vector3.back * .002f);
                        if (receiverCase && !restoredReceiver)
                            CheckPublishedQuery(receiver, controller, query);
                    }
                }
                bool harmless = kind == "controller-stationary" || kind == "controller-grazing";
                // Log before assertions so a missing callback exposes actual
                // native travel, overlap/skin gap and damage, not just its name.
                PlayNote("CONTACT " + label + " controller=" + witness.ControllerContacts +
                    " rigidbody=" + carWitness.VehicleCollisions + " damage_events=" + damageEvents +
                    " controller_body=" + carWitness.ControllerBodyCollisions + " other_body=" + carWitness.OtherBodyCollisions +
                    " hp=" + victim.CurrentHealth.ToString("F3") + " remaining_speed=" + body.linearVelocity.magnitude.ToString("F3") +
                    " body=" + body.position.ToString("F3") + " transform=" + carObject.transform.position.ToString("F3") +
                    " victim=" + victim.transform.position.ToString("F3") +
                    " shellMaxZ=" + carObject.GetComponent<BoxCollider>().bounds.max.z.ToString("F3") +
                    " targetMinZ=" + (controller != null ? controller.bounds.min.z : victim.GetComponent<CapsuleCollider>().bounds.min.z).ToString("F3"));
                // A Rigidbody approaching a controller is resolved by native
                // physics and reports OnCollisionEnter on the car. A purely
                // downward controller Move need not also report a side hit.
                // The direct controller cases above separately require real
                // OnControllerColliderHit; both routes share victim cooldown.
                if (kind == "rigidbody-contact" || kind == "controller-approaching")
                {
                    Require(carWitness.VehicleCollisions > 0, "NO_RIGIDBODY_CALLBACK");
                    Require(carWitness.LargestCollisionSpeed > 3f, "NO_APPROACH_SPEED_AT_CONTACT");
                    Require(body.linearVelocity.magnitude < 3f, "VEHICLE_NOT_STOPPED_BY_TARGET");
                }
                else
                    Require(witness.ControllerContacts > 0, "NO_CONTROLLER_CALLBACK");
                Require(damageEvents == (harmless ? 0 : 1), "CONTACT_DAMAGE_EVENT_COUNT=" + damageEvents);
                Require(harmless ? Mathf.Approximately(victim.CurrentHealth, victim.MaximumHealth) :
                    victim.CurrentHealth < victim.MaximumHealth, "CONTACT_HEALTH_RESULT");
                if (receiverCase)
                {
                    Require(Mathf.Abs(victim.CurrentHealth - (harmless ? 200f : 116f)) < .05f,
                        "RECEIVER_CHANGED_CONTACT_DAMAGE=" + victim.CurrentHealth);
                    Require(carWitness.OtherBodyCollisions == 0, "QUERY_PROXY_CREATED_VEHICLE_CONTACT");
                    if (dynamicApproach)
                        Require(carWitness.ControllerBodyCollisions > 0, "NO_ORIGINAL_CONTROLLER_BODY_CONTACT");
                    Call(receiver, "SetActive", false);
                    Require(victim.gameObject.layer == authoredLayer && !query.enabled,
                        "RECEIVER_RESTORE_AFTER_CONTACT_FAILED");
                }
            }
            finally
            {
                Object.DestroyImmediate(root);
                Physics.simulationMode = simulation;
            }
        }

        private static void CheckPublishedQuery(AarisRivalHitReceiver receiver,
            CharacterController source, CapsuleCollider query)
        {
            Vector3 before = source.transform.position, velocity = source.velocity;
            CollisionFlags flags = source.collisionFlags;
            bool grounded = source.isGrounded;
            Call(receiver, "Publish");
            Require((source.transform.position - before).sqrMagnitude < .00000001f &&
                (source.velocity - velocity).sqrMagnitude < .00000001f &&
                source.collisionFlags == flags && source.isGrounded == grounded,
                "QUERY_PUBLICATION_CHANGED_MOVEMENT_AUTHORITY");
            Require(source.enabled && source.gameObject.layer == 2 && query != null &&
                query.enabled && !query.isTrigger && query.excludeLayers.value == -1 &&
                query.attachedRigidbody != null && query.attachedRigidbody.isKinematic,
                "QUERY_OR_CONTACT_AUTHORITY_CONFIGURATION");
            Vector3 center = source.transform.TransformPoint(source.center);
            Ray ray = new Ray(center + Vector3.right * 1.2f, Vector3.left);
            // All native queries occur immediately after Move/publication,
            // before any manual synchronization or another physics step.
            RaycastHit[] hits = Physics.RaycastAll(ray, 2.4f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            Require(hits.Length == 1 && hits[0].collider == query,
                "RECEIVER_DUPLICATE_OR_MISSING_NATIVE_QUERY");
            float radius = query.radius * Mathf.Max(Mathf.Abs(query.transform.lossyScale.x),
                Mathf.Abs(query.transform.lossyScale.z));
            Require(Mathf.Abs(hits[0].distance - (1.2f - radius)) < .006f,
                "RECEIVER_QUERY_LAGGED_ACTUAL_POSE");
        }

        private static readonly Vector3 Origin = new Vector3(0f, 1000f, 0f);
        private static void Set(object obj, string name, object value) =>
            obj.GetType().GetField(name, Private).SetValue(obj, value);
        private static object Call(object obj, string name, params object[] args) =>
            obj.GetType().GetMethod(name, Private).Invoke(obj, args);
        private static void Require(bool condition, string detail)
        {
            if (!condition) throw new InvalidOperationException(detail);
        }

        [MenuItem("Aaris/CI/Verify full-body vehicle exits and impact damage")]
        public static void Run()
        {
            string[] cases = { "route-clear", "route-low-wall", "route-beam", "route-jamb",
                "route-saturated", "exit-standing", "exit-offset-centre", "exit-scaled",
                "exit-slope-35", "exit-slope-45", "impact-stationary", "impact-slow",
                "impact-relative", "impact-grazing", "impact-away", "impact-speed-scale", "impact-side-run",
                "impact-deduplicated", "impact-self", "impact-stopped-by-contact",
                "impact-stale-velocity", "impact-paused", "impact-disabled" };
            Scene original = SceneManager.GetActiveScene(), temporary = default;
            float scale = Time.timeScale;
            int failures = 0;
            var report = new StringBuilder("UNITY=" + Application.unityVersion + "\n");
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                    throw new InvalidOperationException("EDITOR_BUSY");
                if (!(Application.isBatchMode && string.IsNullOrEmpty(original.path) && original.rootCount == 0))
                {
                    temporary = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                    SceneManager.SetActiveScene(temporary);
                }
                foreach (string kind in cases)
                {
                    try { Check(kind); report.AppendLine("PASS " + kind); }
                    catch (Exception error)
                    {
                        failures++;
                        Exception cause = error is TargetInvocationException && error.InnerException != null
                            ? error.InnerException : error;
                        report.AppendLine("FAIL " + kind + " " + cause.GetType().Name + " " + cause.Message);
                    }
                }
            }
            catch (Exception error) { failures++; report.AppendLine("FAIL " + error.GetType().Name); }
            finally
            {
                Time.timeScale = scale;
                if (original.IsValid() && original.isLoaded) SceneManager.SetActiveScene(original);
                if (temporary.IsValid() && temporary.isLoaded) EditorSceneManager.CloseScene(temporary, true);
            }
            report.AppendLine("RESULT=" + (failures == 0 ? "PASS" : "FAIL"));
            string folder = Path.Combine(Path.GetTempPath(), "aaris-vehicle-edge-cases-qa");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "report.txt"), report.ToString());
            Debug.Log(report.ToString());
            if (Application.isBatchMode) EditorApplication.Exit(failures == 0 ? 0 : 1);
        }

        private static BoxCollider Box(Transform parent, string name, Vector3 position, Vector3 size)
        {
            var obj = new GameObject(name); obj.transform.SetParent(parent, false);
            obj.transform.position = position;
            var box = obj.AddComponent<BoxCollider>(); box.size = size;
            return box;
        }

        private static AarisOfflineHealth Victim(Transform parent, string name)
        {
            var obj = new GameObject(name); obj.transform.SetParent(parent, false);
            var health = obj.AddComponent<AarisOfflineHealth>();
            Call(health, "Awake");
            return health;
        }

        private static void Check(string kind)
        {
            Time.timeScale = 1f;
            var root = new GameObject("Temporary vehicle edge-case QA");
            try
            {
                var carObject = new GameObject("Car"); carObject.transform.SetParent(root.transform);
                carObject.transform.position = Origin + Vector3.up * .71f;
                var car = carObject.AddComponent<AarisVehicleMotor>();
                var body = carObject.GetComponent<Rigidbody>(); body.useGravity = false;
                Set(car, "body", body);
                if (kind.StartsWith("impact-", StringComparison.Ordinal))
                {
                    CheckImpact(kind, root.transform, car, body);
                    return;
                }
                Box(carObject.transform, "Owned chassis", Origin + Vector3.up * .9f,
                    new Vector3(1.9f, 1.1f, 3.8f));
                var actor = new GameObject("Driver"); actor.transform.SetParent(root.transform);
                actor.transform.position = carObject.transform.position;
                var capsule = actor.AddComponent<CharacterController>();
                capsule.height = 1.8f; capsule.center = Vector3.up * .9f;
                capsule.radius = .32f; capsule.skinWidth = .08f; capsule.enabled = false;
                var session = actor.AddComponent<AarisVehicleSession>();
                Set(session, "capsule", capsule); Set(session, "car", car);
                Box(root.transform, "Ground", Origin + Vector3.down * .25f, new Vector3(30f, .5f, 30f));
                if (kind.StartsWith("route-", StringComparison.Ordinal))
                {
                    if (kind == "route-low-wall")
                        Box(root.transform, "Low wall", Origin + new Vector3(1.6f, .25f, 0f), new Vector3(.12f, .5f, 2f));
                    if (kind == "route-beam")
                        Box(root.transform, "Head beam", Origin + new Vector3(1.6f, 1.7f, 0f), new Vector3(.12f, .25f, 2f));
                    if (kind == "route-jamb")
                        Box(root.transform, "Door jamb", Origin + new Vector3(1.6f, 1f, .29f), new Vector3(.12f, 2f, .12f));
                    if (kind == "route-saturated")
                    {
                        for (int i = 0; i < 40; i++)
                            Box(carObject.transform, "Owned compound shape", Origin + new Vector3(.5f + i * .05f, 1f, 0f),
                                new Vector3(.03f, 1f, .2f));
                        Box(root.transform, "Actual wall", Origin + new Vector3(2.7f, 1f, 0f), new Vector3(.12f, 2f, 2f));
                    }
                    Physics.SyncTransforms();
                    bool clear = (bool)Call(session, "HasClearVehicleExit", Origin + Vector3.up,
                        Origin + new Vector3(3.2f, 1f, 0f), 1.8f, .24f, carObject.transform);
                    Require(clear == (kind == "route-clear"), "FULL_BODY_ROUTE");
                    return;
                }
                if (kind == "exit-offset-centre")
                {
                    capsule.center = new Vector3(.07f, .4f, -.04f);
                    carObject.transform.position = Origin + Vector3.up * .35f;
                }
                if (kind == "exit-scaled") actor.transform.localScale = Vector3.one * 1.2f;
                if (kind.StartsWith("exit-slope-", StringComparison.Ordinal))
                {
                    Object.DestroyImmediate(root.transform.Find("Ground").gameObject);
                    float angle = kind == "exit-slope-35" ? 35f : 45f;
                    Box(root.transform, "Sloping ground", Origin, new Vector3(30f, .5f, 30f))
                        .transform.rotation = Quaternion.Euler(0f, 0f, angle);
                }
                Physics.SyncTransforms();
                object[] output = { Vector3.zero };
                Require((bool)Call(session, "TryFindExit", output), "NO_SAFE_EXIT");
                Vector3 exit = (Vector3)output[0];
                Quaternion yaw = Quaternion.Euler(0f, carObject.transform.eulerAngles.y, 0f);
                Vector3 worldCenter = exit + yaw * Vector3.Scale(capsule.center, actor.transform.lossyScale);
                float h = capsule.height * actor.transform.lossyScale.y;
                if (!kind.StartsWith("exit-slope-", StringComparison.Ordinal))
                    Require(Mathf.Abs(worldCenter.y - h * .5f - Origin.y - .08f * actor.transform.lossyScale.y) < .015f,
                        "EXIT_GEOMETRY_MISMATCH");
                Require(Vector3.Distance(new Vector3(exit.x, Origin.y, exit.z), Origin) < 4.1f,
                    "EXIT_TELEPORT_RANGE");
            }
            finally { Object.DestroyImmediate(root); Time.timeScale = 1f; }
        }

        private static void CheckImpact(string kind, Transform root, AarisVehicleMotor car, Rigidbody body)
        {
            var victim = Victim(root, "Victim");
            body.linearVelocity = Vector3.forward * 10f;
            Vector3 targetVelocity = Vector3.zero, normal = Vector3.forward;
            switch (kind)
            {
                case "impact-stationary": body.linearVelocity = Vector3.zero; targetVelocity = Vector3.back * 12f; break;
                case "impact-slow": body.linearVelocity = Vector3.forward * 3f; break;
                case "impact-relative": targetVelocity = Vector3.forward * 8f; break;
                case "impact-grazing": normal = Vector3.right; break;
                case "impact-side-run": normal = Vector3.right; targetVelocity = Vector3.left * 6f; break;
                case "impact-away": body.linearVelocity = Vector3.back * 10f; break;
                case "impact-self": victim.transform.SetParent(car.transform); break;
                case "impact-stopped-by-contact":
                    Set(car, "impactApproachVelocity", body.linearVelocity);
                    Set(car, "impactApproachTime", Time.fixedTime);
                    body.linearVelocity = Vector3.zero; break;
                case "impact-stale-velocity":
                    Set(car, "impactApproachVelocity", body.linearVelocity);
                    Set(car, "impactApproachTime", Time.fixedTime - 1f);
                    body.linearVelocity = Vector3.zero; break;
                case "impact-paused": Time.timeScale = 0f; break;
                case "impact-disabled": car.enabled = false; break;
            }
            if (kind == "impact-speed-scale")
            {
                float[] speeds = { 6f, 10f, 18f, 28f };
                float[] losses = { 36f, 84f, 180f, 200f };
                for (int i = 0; i < speeds.Length; i++)
                {
                    var next = Victim(root, "Speed victim " + i);
                    body.linearVelocity = Vector3.forward * speeds[i];
                    Call(car, "ApplyControllerImpact", next, Vector3.zero, normal, body.worldCenterOfMass);
                    Require(Mathf.Abs(next.MaximumHealth - next.CurrentHealth - losses[i]) < .01f, "SPEED_DAMAGE");
                }
                return;
            }
            Call(car, "ApplyControllerImpact", victim, targetVelocity, normal, body.worldCenterOfMass);
            if (kind == "impact-deduplicated")
            {
                Call(car, "ApplyControllerImpact", victim, targetVelocity, normal, body.worldCenterOfMass);
                Call(car, "TryApplyCharacterImpact", victim, 10f);
                var second = Victim(root, "Second victim");
                Call(car, "ApplyControllerImpact", second, targetVelocity, normal, body.worldCenterOfMass);
                Require(Mathf.Abs(second.CurrentHealth - 116f) < .01f, "SECOND_TARGET_IGNORED");
            }
            float expected = kind == "impact-deduplicated" || kind == "impact-stopped-by-contact" ? 116f : 200f;
            Require(Mathf.Abs(victim.CurrentHealth - expected) < .01f, "IMPACT_GUARD_OR_COOLDOWN");
        }
    }
}
#endif
