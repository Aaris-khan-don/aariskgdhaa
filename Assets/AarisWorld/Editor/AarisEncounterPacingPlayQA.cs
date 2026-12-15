#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>Real Play Mode production patrol/steering on a deterministic
    /// terrain fixture. Placeholder capsules identify QA actors only; character
    /// art, combat damage and Android frame time have separate acceptance runs.</summary>
    [InitializeOnLoad]
    public static class AarisEncounterPacingPlayQA
    {
        private const string Key = "AarisEncounterPacingPlayQA";
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly Type Bot = typeof(AarisOfflineBRDirector).Assembly.GetType("Aaris.MapReview.AarisOfflineRival", true);
        private static bool WeaponApproachMode => SessionState.GetBool(Key + ".WeaponApproaches", false);
        private static string Folder => Path.Combine(Path.GetTempPath(), WeaponApproachMode
            ? "aaris-weapon-approach-play" : "aaris-encounter-pacing-play");
        private static AarisOfflineBRDirector director;
        private static GameObject root, player;
        private static Camera camera;
        private static CharacterController playerBody;
        private static TerrainData terrainData;
        private static int lastFrame = -1;
        private static float spawnedAt;
        private static Report report;
        [Serializable]
        private sealed class Report
        {
            public string unity, status, reason;
            public int checks, rounds, wallBlockedContacts, cornerBlockedContacts;
            public bool yawRateBounded, yawWrapShortestArc, zeroTimeYawUnchanged, physicalWallRecovered, physicalCornerRecovered;
            public float cornerRecoverySeconds, wallRecoverySeconds;
            public bool virtualWallRecovered, scavengeFallback, scavengeRoutePriority;
            public bool supplyRoutePriority, supplyExitRecovery;
        }

        private delegate float YawStep(float current, float target, ref float velocity, float dt);
        private delegate void RecoveryStep(float now, Vector3 feet, ref Vector3 desired);
        static AarisEncounterPacingPlayQA() { EditorApplication.update += Tick; }

        public static void Run() => RunMode(false);

        public static void RunWeaponApproaches() => RunMode(true);

        private static void RunMode(bool weaponApproaches)
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new InvalidOperationException("BATCHMODE_IDLE_EDITOR_REQUIRED");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty)
                    throw new InvalidOperationException("UNSAVED_SCENE_REQUIRES_PRESERVATION");
            SessionState.SetBool(Key + ".WeaponApproaches", weaponApproaches);
            Directory.CreateDirectory(Folder);
            SessionState.SetBool(Key, true);
            SessionState.SetBool(Key + "Finish", false);
            SessionState.SetFloat(Key + "Deadline", (float)EditorApplication.timeSinceStartup + (weaponApproaches ? 360f : 210f));
            SessionState.SetInt(Key + "Exit", 1);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorApplication.isPlaying = true;
        }

        private static FieldInfo Field(object target, string name) =>
            target.GetType().GetField(name, Hidden) ?? throw new MissingFieldException(target.GetType().Name, name);
        private static void Set(object target, string name, object value) => Field(target, name).SetValue(target, value);
        private static T Get<T>(object target, string name) => (T)Field(target, name).GetValue(target);
        private static object Call(object target, string name, params object[] values) =>
            (target.GetType().GetMethod(name, Hidden) ?? throw new MissingMethodException(target.GetType().Name, name)).Invoke(target, values);
        private static void Check(bool valid, string reason)
        {
            if (!valid) throw new InvalidOperationException(reason);
            report.checks++;
        }

        private static void Tick()
        {
            if (!SessionState.GetBool(Key, false)) return;
            if (SessionState.GetBool(Key + "Finish", false))
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Key, false);
                EditorApplication.Exit(SessionState.GetInt(Key + "Exit", 1));
                return;
            }
            if (EditorApplication.timeSinceStartup > SessionState.GetFloat(Key + "Deadline", 0f))
            { Finish(false, "PLAY_MODE_TIMEOUT"); return; }
            if (!EditorApplication.isPlaying || Time.frameCount <= 0 || Time.frameCount == lastFrame) return;
            lastFrame = Time.frameCount;
            try
            {
                if (root == null) { Begin(); return; }
                if (Time.fixedTime <= spawnedAt) return;
                VerifyHunt();
                if (++report.rounds == 3)
                {
                    Finish(true, "Three independent 100-slot rounds, live lock, elimination, perception and reset passed.");
                    return;
                }
                Call(player.GetComponent<AarisOfflineMatchEnd>(), "ResetForNewMatch");
                Check(Get<int>(director, "bountyNumber") == 0 && !director.TryGetBounty(out _, out _), "RESET_RETAINED_TARGET");
                Object.Destroy(root);
                Object.Destroy(terrainData);
            }
            catch (Exception ex)
            {
                if (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
                Finish(false, ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void Begin()
        {
            if (report == null) report = new Report { unity = Application.unityVersion };
            Time.timeScale = 1f;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 60;
            UnityEngine.Random.InitState(731);
            root = new GameObject("Temporary encounter pacing Play fixture");
            player = new GameObject("QA moving reference player", typeof(AarisOfflineHealth),
                typeof(AarisOfflineMatchEnd), typeof(CharacterController));
            player.transform.SetParent(root.transform, false);
            player.transform.position = Vector3.up * .08f;
            playerBody = player.GetComponent<CharacterController>();
            playerBody.enabled = false;
            playerBody.height = 1.75f; playerBody.radius = .30f; playerBody.center = Vector3.up * .875f;
            playerBody.enabled = true;
            var eye = new GameObject("QA route camera", typeof(Camera));
            eye.transform.SetParent(player.transform, false);
            eye.transform.localPosition = Vector3.up * 1.6f;
            eye.tag = "MainCamera";
            camera = eye.GetComponent<Camera>();
            camera.fieldOfView = 75f; camera.farClipPlane = 600f;
            director = root.AddComponent<AarisOfflineBRDirector>();
            director.enabled = false;
            Set(director, "player", player.transform);
            Set(director, "playerHealth", player.GetComponent<AarisOfflineHealth>());
            Set(director, "matchEnd", player.GetComponent<AarisOfflineMatchEnd>());
            Set(director, "started", true); Set(director, "startedAt", Time.time);
            Set(director, "random", new System.Random(731));
            terrainData = new TerrainData { heightmapResolution = 33, size = new Vector3(2000f, 20f, 2000f) };
            GameObject terrainNode = Terrain.CreateTerrainGameObject(terrainData);
            terrainNode.transform.SetParent(root.transform, false);
            terrainNode.transform.position = new Vector3(-1000f, 0f, -1000f);
            Terrain terrain = terrainNode.GetComponent<Terrain>();
            terrain.drawHeightmap = terrain.drawTreesAndFoliage = false;
            Set(director, "terrains", new[] { terrain }); Call(director, "CacheTerrainProbeMetadata");
            director.ResetTacticalForNewMatch();
            if (report.rounds == 0)
            {
                VerifyYaw();
                VerifyBlockedTravel();
                VerifyVirtualPatrol();
                VerifyScavenging();
                VerifySupplyRoutePriority();
            }
            Physics.SyncTransforms();
            var roster = Get<Array>(director, "rivals");
            // Advance the actual passenger scheduler without waiting a
            // minute for every Editor fixture. Ground AI stays paused here.
            Vector3 start = new Vector3(-920f, 420f, 0f);
            Vector3 end = new Vector3(920f, 420f, 0f);
            for (int frame = 0; frame < 900 && Get<int>(director, "spawnedRivals") < 100; frame++)
            {
                bool due = (bool)Call(director, "AdvanceFlights", start, end, 24f, frame * .1f);
                if (frame < 100) Check(!due, "EARLY_TOUCHDOWN");
                if (due) Call(director, "TrySpawnSlot", Get<int>(director, "landingSlot"));
                int living = (int)director.GetType().GetProperty("LivingContestants", Hidden).GetValue(director);
                Check(living == 101, "PASSENGER_COUNT_CHANGED_ON_TOUCHDOWN");
            }
            Check(Get<int>(director, "spawnedRivals") == 100 && Get<int>(director, "activeRivals") == 100,
                "INCOMPLETE_ROSTER");
            Set(director, "spawnComplete", true);
            foreach (Component rival in roster) rival.transform.SetParent(root.transform, true);
            spawnedAt = Time.fixedTime;
            Call(director, "AcquireBounty");
            Check(director.TryGetBounty(out Vector3 first, out int number) && number == 1, "FIRST_LOCK");
            foreach (Component rival in roster)
                Check((first - player.transform.position).sqrMagnitude <=
                    (rival.transform.position - player.transform.position).sqrMagnitude + .01f, "NEAREST_LOCK");
            Check((bool)director.GetType().GetProperty("AllowRivalDuel", Hidden).GetValue(director), "OPENING_DUELS_DISABLED");
        }

        private static void VerifyHunt()
        {
            playerBody.Move(Vector3.down * .1f);
            var bot = Get<Component>(director, "bounty");
            var roster = Get<Array>(director, "rivals");
            var other = (Component)roster.GetValue(0);
            if (bot == other) other = (Component)roster.GetValue(1);
            other.GetComponent<AarisOfflineHealth>().ApplyHitDamage(10000f, player, false);
            Check(Get<Component>(director, "bounty") == bot && Get<int>(director, "playerEliminations") == 1, "OFF_TARGET_KILL");
            bot.transform.SetPositionAndRotation(player.transform.position - Vector3.forward * 6f, Quaternion.identity);
            Call(director, "TrackRivalPosition", Get<int>(bot, "spatialSlot"), bot, bot.transform.position);
            Check(director.TryGetBounty(out Vector3 moving, out int number) && number == 1 &&
                moving == bot.transform.position, "MOVING_TARGET");
            Call(bot, "SetSimulationBody", false);
            Call(bot, "EnsurePhysicalReceiver");
            var marker = new GameObject("Fixture body");
            marker.transform.SetParent(bot.transform, false);
            Set(bot, "visualRoot", marker);
            Physics.SyncTransforms();
            if (!(bool)Call(bot, "HasPlayerSightForSelection"))
            {
                Vector3 start = bot.transform.position + Vector3.forward * .48f + Vector3.up * 1.42f;
                foreach (var hit in Physics.RaycastAll(start, playerBody.bounds.center - start, 7f))
                    Debug.LogError($"FRONT_BLOCKER {hit.collider.name} {hit.collider.transform.position} at {hit.distance} player={hit.collider == playerBody}");
                Debug.LogError($"FRONT_CONTACT self={bot.transform.position} forward={bot.transform.forward} player={player.transform.position} " +
                    $"body={Bot.GetProperty("HasVisibleBody", Hidden).GetValue(bot)} clear={Call(bot,"MuzzlePathClear",player.transform)} " +
                    $"sight={Call(bot,"HasSightTo",player.transform)} capsule={playerBody.bounds} range={Bot.GetProperty("SightRange", Hidden).GetValue(bot)}");
                throw new InvalidOperationException("CLEAR_FORWARD_CONTACT");
            }
            report.checks++;
            bot.transform.rotation = Quaternion.Euler(0f, 180f, 0f);
            Check(!(bool)Call(bot, "HasPlayerSightForSelection"), "REAR_CONTACT");
            bot.transform.rotation = Quaternion.identity;
            var wall = new GameObject("Solid cover", typeof(BoxCollider));
            wall.transform.SetParent(root.transform, false);
            wall.transform.position = new Vector3(0f, 1.4f, -3f);
            wall.GetComponent<BoxCollider>().size = new Vector3(10f, 3f, .25f);
            Physics.SyncTransforms();
            Check(!(bool)Call(bot, "HasPlayerSightForSelection"), "THROUGH_WALL");
            var sound = player.transform.position;
            Call(director, "ReportPlayerNoise", sound, 65f);
            Check(Get<Vector3>(bot, "lastKnownPosition") == sound && Get<float>(bot, "investigateUntil") > Time.time, "HEARING");
            player.transform.position += Vector3.right * 3f;
            Physics.SyncTransforms();
            Call(director, "TickMatchPacing", Time.time);
            Check(Get<Vector3>(bot, "lastKnownPosition") == sound && !(bool)Call(bot, "HasPlayerSightForSelection"), "HIDDEN_FLANK");
            foreach (byte kind in Get<byte[]>(director, "strategicKinds")) Check(kind != 1, "HIDDEN_PURSUIT");
            var test = Bot.GetMethod("InPlayerView", BindingFlags.Static | BindingFlags.NonPublic);
            foreach (AarisBattleActions.PlayerStance stance in Enum.GetValues(typeof(AarisBattleActions.PlayerStance)))
            {
                bool visible = (bool)test.Invoke(null, new object[] { Vector3.forward, Vector3.forward * 29f, 40f, stance });
                Check(visible == (stance == AarisBattleActions.PlayerStance.Standing), "STANCE_RANGE");
            }
            bot.GetComponent<AarisOfflineHealth>().ApplyHitDamage(10000f, player, false);
            Check(director.TryGetBounty(out _, out number) && number == 2, "SECOND_LOCK");
            var second = Get<Component>(director, "bounty");
            second.GetComponent<AarisOfflineHealth>().ApplyDamage(10000f, null);
            Check(director.TryGetBounty(out _, out number) && number == 3 &&
                Get<int>(director, "playerEliminations") == 2, "UNATTRIBUTED_THIRD_LOCK");
            VerifyNearbyRedirect(roster);
            if (report.rounds == 1)
            {
                player.GetComponent<AarisOfflineHealth>().ApplyDamage(10000f, null);
                Check(player.GetComponent<AarisOfflineMatchEnd>().IsFinished && !director.TryGetBounty(out _, out _), "PLAYER_DEFEAT");
                return;
            }
            foreach (Component rival in roster)
                if (rival != null) rival.GetComponent<AarisOfflineHealth>().ApplyHitDamage(10000f, player, false);
            Call(director, "LateUpdate");
            Check(Get<int>(director, "activeRivals") == 0 && player.GetComponent<AarisOfflineMatchEnd>().IsFinished &&
                !director.TryGetBounty(out _, out _), "LAST_RIVAL_WIN");
        }

        private static void VerifyNearbyRedirect(Array roster)
        {
            Component current = Get<Component>(director, "bounty");
            Component nearer = null, unrelated = null, victim = null;
            foreach (Component rival in roster)
            {
                if (rival == null || rival == current) continue;
                if (nearer == null) nearer = rival;
                else if (unrelated == null) unrelated = rival;
                else { victim = rival; break; }
            }
            nearer.transform.position = player.transform.position + Vector3.right * 4f;
            Call(director, "TrackRivalPosition", Get<int>(nearer, "spatialSlot"), nearer, nearer.transform.position);
            unrelated.GetComponent<AarisOfflineHealth>().ApplyDamage(10000f, null);
            Check(Get<Component>(director, "bounty") == current && Get<int>(director, "bountyNumber") == 3,
                "UNRELATED_DEATH_CHANGED_GUIDE");
            victim.GetComponent<AarisOfflineHealth>().ApplyHitDamage(10000f, player, false);
            Check(director.TryGetBounty(out Vector3 position, out int number) && number == 4 &&
                Get<Component>(director, "bounty") == nearer && position == nearer.transform.position &&
                Get<int>(director, "playerEliminations") == 3, "OFF_TARGET_KILL_NEAREST_SURVIVOR");
        }

        private static void VerifyBlockedTravel()
        {
            // Real native controller contacts against boxes absent from the
            // streamed obstacle index. Synchronous fixed steps isolate the
            // production recovery decision from unrelated aiming/roaming.
            // This verifies collision/escape behavior, never device timing.
            for (int fixtureIndex = 0; fixtureIndex < 2; fixtureIndex++)
            {
                bool corner = fixtureIndex == 1;
                Vector3 origin = new Vector3(corner ? 500f : -500f, .08f, 0f);
                var fixture = new GameObject(corner ? "QA native corner" : "QA native wall");
                fixture.transform.SetParent(root.transform, false);
                var actor = new GameObject("QA recovery actor", typeof(AarisOfflineHealth));
                actor.transform.SetParent(fixture.transform, false);
                actor.transform.position = origin;
                Component bot = actor.AddComponent(Bot);
                Call(bot, "Initialize", director, actor.GetComponent<AarisOfflineHealth>(),
                    player.transform, player.GetComponent<AarisOfflineHealth>(), 99);
                ((Behaviour)bot).enabled = false;
                CharacterController body = (CharacterController)Call(bot, "EnsurePhysicalReceiver");
                Call(bot, "SetSimulationBody", false);
                Set(bot, "avoidanceHandedness", 1f);
                var recover = (RecoveryStep)Delegate.CreateDelegate(typeof(RecoveryStep), bot,
                    Bot.GetMethod("RecoverBlockedTravel", Hidden));
                var wall = new GameObject("Actual blocking wall", typeof(BoxCollider));
                wall.transform.SetParent(fixture.transform, false);
                wall.transform.position = new Vector3(origin.x, 1.5f, .9f);
                wall.GetComponent<BoxCollider>().size = new Vector3(4f, 3f, .2f);
                if (corner)
                {
                    // The preferred (+X) escape is truly blocked. The only
                    // lateral exit is -X, so same-side/back-only probing fails.
                    var side = new GameObject("Actual preferred-side blocker", typeof(BoxCollider));
                    side.transform.SetParent(fixture.transform, false);
                    side.transform.position = new Vector3(origin.x + .7f, 1.5f, -.4f);
                    side.GetComponent<BoxCollider>().size = new Vector3(.2f, 3f, 3f);
                }
                Physics.SyncTransforms();
                int contacts = 0;
                float firstEscapeX = 0f, escapedAt = -1f;
                const float dt = 1f / 30f;
                float clock = Time.time;
                for (int step = 0; step < 240; step++)
                {
                    Vector3 desired = Vector3.forward * 4.2f;
                    recover(clock + step * dt, actor.transform.position, ref desired);
                    if (firstEscapeX == 0f && Mathf.Abs(desired.x) > 1f)
                        firstEscapeX = desired.x;
                    Vector3 before = actor.transform.position;
                    CollisionFlags flags = body.Move(desired * dt + Vector3.down * (1.5f * dt));
                    if ((flags & CollisionFlags.Sides) != 0) contacts++;
                    Vector3 after = actor.transform.position;
                    Check(Vector3.Distance(before, after) < .25f, "RECOVERY_MOVEMENT_TELEPORTED");
                    object receiver = Get<object>(bot, "hitReceiver");
                    if (receiver != null) Call(receiver, "Publish");
                    Physics.SyncTransforms();
                    if (after.z > 1.2f && Mathf.Abs(after.x - origin.x) > 2.3f)
                    { escapedAt = step * dt; break; }
                }
                Check(contacts >= 10, "RECOVERY_FIXTURE_DID_NOT_REALLY_BLOCK");
                Check(escapedAt > 0f && escapedAt < 8f, corner ? "NATIVE_CORNER_STILL_STUCK" : "NATIVE_WALL_STILL_STUCK");
                Check(corner ? firstEscapeX < -1f : firstEscapeX > 1f,
                    "RECOVERY_DID_NOT_SELECT_SUPPORTED_ESCAPE_SIDE");
                if (corner)
                {
                    report.physicalCornerRecovered = true;
                    report.cornerRecoverySeconds = escapedAt; report.cornerBlockedContacts = contacts;
                }
                else
                {
                    report.physicalWallRecovered = true;
                    report.wallRecoverySeconds = escapedAt; report.wallBlockedContacts = contacts;
                }
                fixture.SetActive(false); Object.Destroy(fixture);
            }
        }

        private static Component PatrolActor(Transform parent, Vector3 origin)
        {
            var actor = new GameObject("QA patrol", typeof(AarisOfflineHealth));
            actor.transform.SetParent(parent, false);
            actor.transform.position = origin;
            Component bot = actor.AddComponent(Bot);
            Call(bot, "Initialize", director, actor.GetComponent<AarisOfflineHealth>(),
                player.transform, player.GetComponent<AarisOfflineHealth>(), 99);
            ((Behaviour)bot).enabled = false;
            return bot;
        }

        private static void VerifyVirtualPatrol()
        {
            // Run the real far turn against a wall outside the player's
            // streaming circle. A turn that moves sideways but just keeps
            // reversing used to pass short movement-only checks.
            var fixture = new GameObject("QA virtual patrol");
            fixture.transform.SetParent(root.transform, false);
            var original = Get<AarisNearbyColliders>(director, "nearbyColliders");
            var random = UnityEngine.Random.state;
            try
            {
                Vector3 centre = new Vector3(620f, .08f, 0f);
                BoxCollider Barrier(Vector3 at, float width)
                {
                    var wall = new GameObject("Streamed wall", typeof(BoxCollider)).GetComponent<BoxCollider>();
                    wall.transform.SetParent(fixture.transform, false);
                    wall.transform.position = at + Vector3.up * 1.42f;
                    wall.size = new Vector3(width, 3f, .18f);
                    return wall;
                }
                Vector3 corner = centre + Vector3.right * 40f;
                Collider[] barriers =
                {
                    Barrier(centre, 24f), Barrier(corner + Vector3.forward, 4f),
                    Barrier(corner + Vector3.right * 1.8f, .2f),
                    Barrier(corner - Vector3.right * 1.8f, .2f)
                };
                Physics.SyncTransforms();
                var grid = new GameObject("Patrol index");
                grid.transform.SetParent(fixture.transform, false);
                grid.SetActive(false);
                var index = grid.AddComponent<AarisNearbyColliders>();
                Set(index, "target", player.transform);
                Set(index, "obstacles", barriers);
                grid.SetActive(true);
                Set(director, "nearbyColliders", index);
                Check(Get<bool>(index, "indexReady"), "PATROL_INDEX_NOT_READY");

                Vector3 goal = centre + Vector3.forward * 15f;
                foreach (float side in new[] { -1f, 1f })
                foreach (float offset in new[] { -3f, 0f, 3f })
                {
                    Vector3 last = centre + new Vector3(offset, 0f, -3.6f);
                    Component bot = PatrolActor(fixture.transform, last);
                    Set(bot, "avoidanceHandedness", side);
                    Set(bot, "roamPoint", goal);
                    Set(bot, "roamUntil", Time.time + 50f);
                    Set(bot, "roamPace", 4.2f);
                    Set(bot, "nextArchitecturalRouteAt", Time.time + 50f);
                    var tick = (Action<float, float, Vector3>)Delegate.CreateDelegate(
                        typeof(Action<float, float, Vector3>), bot, Bot.GetMethod("TickVirtualCombat", Hidden));
                    bool reached = false;
                    for (int turn = 0; turn < 38; turn++)
                    {
                        tick(Time.time + 1f + turn * .35f, .35f, player.transform.position);
                        Vector3 next = bot.transform.position;
                        Check((last - next).magnitude <= 1.475f, "PATROL_EXCEEDED_SPEED");
                        if (last.z * next.z <= 0f && last.z != next.z)
                        {
                            float crossX = Mathf.Lerp(last.x, next.x, -last.z / (next.z - last.z));
                            Check(Mathf.Abs(crossX - centre.x) >= 12f, "PATROL_CROSSED_WALL");
                        }
                        last = next;
                        if ((next - goal).sqrMagnitude <= 2.25f) { reached = true; break; }
                    }
                    Check(reached, "PATROL_DID_NOT_CLEAR_WALL_" + side + "_" + offset);
                    bot.gameObject.SetActive(false);
                }
                // The forward and both perpendicular steps hit solid
                // barriers. Back diagonally on the following turn.
                var trapped = PatrolActor(fixture.transform, corner);
                Set(trapped, "roamPoint", corner + Vector3.forward * 15f);
                Set(trapped, "roamUntil", Time.time + 50f);
                Set(trapped, "roamPace", 4.2f);
                Set(trapped, "nextArchitecturalRouteAt", Time.time + 50f);
                Call(trapped, "TickVirtualCombat", Time.time + 1f, .35f, player.transform.position);
                Check(trapped.transform.position == corner, "PATROL_CORNER_WAS_NOT_BLOCKED");
                Call(trapped, "TickVirtualCombat", Time.time + 1.35f, .35f, player.transform.position);
                Vector3 back = trapped.transform.position - corner;
                Check(back.z < -.3f && back.magnitude <= 1.475f, "PATROL_CORNER_RETREAT");
                report.virtualWallRecovered = true;
            }
            finally
            {
                Set(director, "nearbyColliders", original);
                fixture.SetActive(false);
                Object.Destroy(fixture);
                UnityEngine.Random.state = random;
            }
        }

        private static void VerifySupplyRoutePriority()
        {
            var fixture = new GameObject("QA supply route handover");
            fixture.transform.SetParent(root.transform, false);
            var random = UnityEngine.Random.state;
            var kinds = Get<byte[]>(director, "strategicKinds");
            var until = Get<float[]>(director, "strategicUntil");
            var orders = Get<Vector3[]>(director, "strategicWaypoints");
            const int slot = 99;
            var saved = (kinds[slot], until[slot], orders[slot]);
            var originalDrop = Get<AarisTacticalAirdrop>(director, "tacticalAirdrop");
            try
            {
                Vector3 feet = new Vector3(640f, .08f, 110f);
                Vector3 goal = feet + Vector3.back * 30f;
                float now = Time.time;
                var drop = fixture.AddComponent<AarisTacticalAirdrop>();
                drop.enabled = false;
                Set(drop, "<Phase>k__BackingField", AarisTacticalAirdrop.AirdropPhase.Descending);
                Set(drop, "<LandingPosition>k__BackingField", goal);
                Set(director, "tacticalAirdrop", drop);
                var house = new GameObject("Supply route control").AddComponent<AarisArchitecturalTraversal>();
                house.transform.SetParent(fixture.transform, false);
                house.SetRoutes(new[] {
                    new AarisArchitecturalTraversal.Route { kind = "front_entry", clearWidth = 1f,
                        points = new[] { feet + Vector3.left * 6f, feet + Vector3.left * 8f } },
                    new AarisArchitecturalTraversal.Route { kind = "back_entry", clearWidth = 1f,
                        points = new[] { feet, feet + Vector3.right * 4f } }
                });
                Check((bool)Call(house, "PrepareCachedGeometry", house.transform.localToWorldMatrix), "SUPPLY_ROUTE_NOT_PREPARED");
                Component Actor(Vector3 at, byte kind, int route, int point, int direction)
                {
                    Component bot = PatrolActor(fixture.transform, at);
                    kinds[slot] = kind; until[slot] = now + 30f; orders[slot] = goal;
                    Set(bot, "architecturalRoute", house); Set(bot, "architecturalRouteIndex", route);
                    Set(bot, "architecturalRoutePoint", point); Set(bot, "architecturalRouteDirection", direction);
                    Set(bot, "architecturalRouteUntil", now + 30f); Set(bot, "nextArchitecturalRouteAt", now + 30f);
                    Set(bot, "nextThink", now + 30f); Set(bot, "nextLootAt", now + 30f);
                    return bot;
                }
                void Tick(Component bot, float at) => Call(bot, "TickVirtualCombat", at, .35f, player.transform.position);

                Component supply = Actor(feet, 3, 0, 0, 1);
                Check(director.TryGetStrategicWaypoint(slot, now, out Vector3 waypoint) && waypoint == goal,
                    "SUPPLY_CONTROL_ORDER_INACTIVE");
                Tick(supply, now + .01f);
                Vector3 travel = supply.transform.position - feet;
                Check(travel.z < -.3f && Mathf.Abs(travel.x) < .04f &&
                    Get<AarisArchitecturalTraversal>(supply, "architecturalRoute") == null,
                    "EXPLORATION_OVERRODE_SUPPLY_MOVEMENT");

                Component explorer = Actor(feet, 2, 0, 0, 1);
                Tick(explorer, now + .01f);
                Check(explorer.transform.position.x < feet.x - .3f &&
                    Get<AarisArchitecturalTraversal>(explorer, "architecturalRoute") == house,
                    "SUPPLY_POLICY_REMOVED_NORMAL_EXPLORATION");

                // Admit an actual entry segment before the public order
                // arrives. A handover must return along the cleared segment.
                Component middle = Actor(feet, 2, 1, 0, 1);
                Tick(middle, now + .01f);
                Vector3 handover = middle.transform.position;
                Check(handover.x > feet.x + .5f && handover.x < feet.x + 3f &&
                    Get<int>(middle, "architecturalRoutePoint") == 1, "ENTRY_HANDOVER_DID_NOT_REACH_MIDDLE");
                kinds[slot] = 3;
                Tick(middle, now + .36f);
                Check(middle.transform.position.x < handover.x - .3f &&
                    Vector3.Distance(middle.transform.position, feet) < .2f &&
                    Get<int>(middle, "architecturalRouteDirection") == -1,
                    "SUPPLY_HANDOVER_DID_NOT_RETRACE_ENTRY");

                Component exiting = Actor(feet + Vector3.right * 2f, 3, 1, 0, -1);
                Tick(exiting, now + .01f);
                Check(exiting.transform.position.x < feet.x + 1.5f &&
                    Get<AarisArchitecturalTraversal>(exiting, "architecturalRoute") == house &&
                    Get<int>(exiting, "architecturalRouteDirection") == -1 &&
                    Get<float>(exiting, "architecturalRouteUntil") == now + 30f,
                    "SUPPLY_ORDER_DISCARDED_OR_EXTENDED_EXIT");

                Component expired = Actor(feet, 3, 0, 0, 1);
                until[slot] = now - 1f;
                Tick(expired, now + .01f);
                Check(expired.transform.position.x < feet.x - .3f &&
                    Get<AarisArchitecturalTraversal>(expired, "architecturalRoute") == house,
                    "EXPIRED_SUPPLY_SUPPRESSED_EXPLORATION");
                Component exhausted = Actor(feet, 3, 0, 0, 1);
                Set(drop, "<Phase>k__BackingField", AarisTacticalAirdrop.AirdropPhase.Exhausted);
                Tick(exhausted, now + .01f);
                Check(exhausted.transform.position.x < feet.x - .3f &&
                    Get<AarisArchitecturalTraversal>(exhausted, "architecturalRoute") == house,
                    "EXHAUSTED_SUPPLY_SUPPRESSED_EXPLORATION");
                report.supplyRoutePriority = report.supplyExitRecovery = true;
            }
            finally
            {
                kinds[slot] = saved.Item1; until[slot] = saved.Item2; orders[slot] = saved.Item3;
                Set(director, "tacticalAirdrop", originalDrop);
                fixture.SetActive(false); Object.Destroy(fixture);
                UnityEngine.Random.state = random;
            }
        }

        private static void VerifyScavenging()
        {
            var fixture = new GameObject("QA local scavenging");
            fixture.transform.SetParent(root.transform, false);
            var random = UnityEngine.Random.state;
            var kinds = Get<byte[]>(director, "strategicKinds");
            var until = Get<float[]>(director, "strategicUntil");
            var orders = Get<Vector3[]>(director, "strategicWaypoints");
            const int slot = 99;
            var saved = (kinds[slot], until[slot], orders[slot]);
            int livingBefore = Get<int>(director, "activeRivals");
            float scaleBefore = Time.timeScale;
            try
            {
                Vector3 feet = new Vector3(640f, .08f, 90f);
                Component bot = PatrolActor(fixture.transform, feet);
                var world = new GameObject("Floor records");
                world.transform.SetParent(fixture.transform, false);
                world.SetActive(false);
                var loot = world.AddComponent<AarisWeaponLootWorld>();
                var active = Get<List<AarisWeaponPickup>>(loot, "active");
                var spec = new AarisWeaponSpec();
                AarisWeaponPickup Item(Vector3 offset)
                {
                    var item = new GameObject("QA pickup").AddComponent<AarisWeaponPickup>();
                    item.transform.SetParent(fixture.transform, false);
                    item.transform.position = feet + offset;
                    Set(item, "state", new AarisWeaponState(spec, 1u));
                    active.Add(item);
                    return item;
                }

                var wall = new GameObject("Solid wall", typeof(BoxCollider)).GetComponent<BoxCollider>();
                wall.transform.SetParent(fixture.transform, false);
                wall.transform.position = feet + new Vector3(0f, 1f, 2f);
                wall.size = new Vector3(4f, 3f, .25f);
                AarisWeaponPickup open = Item(Vector3.right * 7f);
                AarisWeaponPickup blocked = Item(Vector3.forward * 4f);
                Item(Vector3.up * 3f);
                Item(Vector3.left * 26f);
                Physics.SyncTransforms();
                AarisWeaponPickup Find() => (AarisWeaponPickup)Call(loot, "FindScavengeTarget", bot.transform);
                Check(Find() == open, "MISSED_OPEN_PICKUP");
                active.Reverse();
                Check(Find() == open, "PICKUP_DEPENDS_ON_SCAN_ORDER");
                wall.enabled = false;
                Check(Find() == blocked, "IGNORED_CLOSEST_OPEN_PICKUP");
                wall.enabled = true;
                Check(Find() == open, "PICKUP_THROUGH_WALL");

                float now = Time.time;
                Vector3 waypoint = feet - Vector3.forward * 30f;
                orders[slot] = waypoint;
                until[slot] = now + 10f;
                kinds[slot] = 2;
                Set(bot, "nextLootAt", now + 3.5f);
                Call(bot, "SetScavengeTarget", open);
                bool pursuingPickup = false;
                Vector3 Goal(float at)
                {
                    object[] arguments = { at, feet, Vector3.zero, 0f, false };
                    Vector3 goal = (Vector3)Call(bot, "Patrol", arguments);
                    pursuingPickup = (bool)arguments[4];
                    return goal;
                }
                Check(Goal(now) == open.transform.position && pursuingPickup, "PATROL_IGNORED_LOCAL_PICKUP");

                // A live house route used to replace Patrol's pickup heading
                // later in the same turn. Exercise the actual movement caller,
                // including support checks, with a valid route pointing away.
                var house = new GameObject("Conflicting exploration route").AddComponent<AarisArchitecturalTraversal>();
                house.transform.SetParent(fixture.transform, false);
                house.SetRoutes(new[] { new AarisArchitecturalTraversal.Route {
                    kind = "front_entry", clearWidth = 1f,
                    points = new[] { feet + Vector3.left * 6f, feet + Vector3.left * 8f }
                } });
                Check((bool)Call(house, "PrepareCachedGeometry", house.transform.localToWorldMatrix), "PICKUP_ROUTE_NOT_PREPARED");
                Set(bot, "architecturalRoute", house);
                Set(bot, "architecturalRouteIndex", 0); Set(bot, "architecturalRoutePoint", 0);
                Set(bot, "architecturalRouteDirection", 1); Set(bot, "architecturalRouteUntil", now + 30f);
                Set(bot, "nextArchitecturalRouteAt", now + 30f); Set(bot, "nextThink", now + 30f);
                object[] route = { now, feet, false, Vector3.zero, 0f, 0f, false };
                Check((bool)Call(bot, "PlanArchitecturalTravel", route) && ((Vector3)route[3]).x < -1f,
                    "PICKUP_ROUTE_DID_NOT_CONFLICT");
                Physics.SyncTransforms();
                Call(bot, "TickVirtualCombat", now + .01f, .35f, player.transform.position);
                Vector3 travel = bot.transform.position - feet;
                Check(travel.x > .1f && Mathf.Abs(travel.z) < .04f &&
                    Get<AarisArchitecturalTraversal>(bot, "architecturalRoute") == null,
                    "EXPLORATION_OVERRODE_PICKUP_MOVEMENT");
                bot.transform.position = feet;
                Set(bot, "horizontalVelocity", Vector3.zero);
                report.scavengeRoutePriority = true;

                // A fresh combat turn must not inherit the preceding pickup's
                // priority. No persistent pickup latch is needed or permitted.
                var opponent = new GameObject("Interrupting rival", typeof(AarisOfflineHealth));
                opponent.transform.SetParent(fixture.transform, false);
                opponent.transform.position = feet + Vector3.back * 6f;
                Set(director, "activeRivals", 2);
                Set(bot, "target", opponent.transform);
                Set(bot, "targetHealth", opponent.GetComponent<AarisOfflineHealth>());
                Call(bot, "TickVirtualCombat", now + .02f, .35f, player.transform.position);
                travel = bot.transform.position - feet;
                Check(travel.z < -.1f && Mathf.Abs(travel.x) < .04f, "PICKUP_PRIORITY_LEAKED_INTO_COMBAT");
                Set(director, "activeRivals", livingBefore);
                Set(bot, "target", null); Set(bot, "targetHealth", null);
                bot.transform.position = feet;
                Set(bot, "horizontalVelocity", Vector3.zero);
                Time.timeScale = 0f;
                Call(bot, "Update");
                Check(bot.transform.position == feet, "PICKUP_MOVED_WHILE_PAUSED");
                Time.timeScale = scaleBefore;

                kinds[slot] = 3;
                Check(Goal(now) == waypoint && !pursuingPickup, "PICKUP_OVERRIDES_SUPPLY");
                kinds[slot] = 2;
                Check(Goal(now + 4f) == waypoint && !pursuingPickup &&
                    Get<AarisWeaponPickup>(bot, "scavengeTarget") == null, "PICKUP_ORDER_EXPIRED");
                Call(bot, "SetScavengeTarget", open);
                Set(open, "state", new AarisWeaponState(spec, 2u));
                Check(Goal(now) == waypoint && !pursuingPickup &&
                    Get<AarisWeaponState>(bot, "scavengeState") == null, "FOLLOWED_RECYCLED_PICKUP");
                Call(bot, "SetScavengeTarget", open);
                open.transform.position = feet + Vector3.right * 26f;
                Check(Goal(now) == waypoint && !pursuingPickup &&
                    Get<AarisWeaponPickup>(bot, "scavengeTarget") == null, "FOLLOWED_DISTANT_PICKUP");
                open.transform.position = feet + Vector3.up * 3f;
                Call(bot, "SetScavengeTarget", open);
                Check(Goal(now) == waypoint && !pursuingPickup, "FOLLOWED_OTHER_FLOOR_PICKUP");
                open.transform.position = feet + Vector3.right * 7f;
                Call(bot, "SetScavengeTarget", open);
                open.gameObject.SetActive(false);
                Check(Goal(now) == waypoint && !pursuingPickup, "FOLLOWED_INACTIVE_PICKUP");
                open.gameObject.SetActive(true);
                Call(bot, "SetScavengeTarget", open);
                open.CommitConsumed();
                Check(Goal(now) == waypoint && !pursuingPickup && Find() == null,
                    "FOLLOWED_CONSUMED_OR_BLOCKED_PICKUP");

                AarisWeaponPickup arrival = Item(Vector3.right * 7f);
                var state = arrival.State;
                Call(bot, "SetScavengeTarget", arrival);
                Check(Goal(now) == arrival.transform.position &&
                    Get<float>(bot, "nextLootAt") == now + 3.5f, "DISTANT_ITEM_RUSHED_SCAN");
                feet += Vector3.right * 5.5f;
                bot.transform.position = feet;
                Goal(now + 1f);
                float due = Get<float>(bot, "nextLootAt");
                Check(due > now + 1f && due < now + 1.2f, "ARRIVAL_WAITS_FOR_FULL_SCAN");
                Set(bot, "nextLootAt", now + 4f);
                Goal(now + 1.3f);
                Check(Get<float>(bot, "nextLootAt") == now + 4f, "STANDING_ITEM_REPEATS_SCAN");
                var consumed = new bool[1];
                Set(loot, "consumed", consumed);
                Set(loot, "candidateVisuals", new[] { arrival });
                world.SetActive(true);
                Physics.SyncTransforms();
                object[] request = { bot.transform, null };
                Check((bool)Call(loot, "TryTakeForRival", request) &&
                    ReferenceEquals(request[1], state) && consumed[0], "PICKUP_DID_NOT_TRANSFER_RECORD");
                Check(!(bool)Call(loot, "TryTakeForRival", request), "PICKUP_TRANSFERRED_TWICE");
                Call(bot, "SetScavengeTarget", Item(Vector3.right * 2f));
                bot.GetComponent<AarisOfflineHealth>().ApplyDamage(1000f, null);
                Check(Get<AarisWeaponPickup>(bot, "scavengeTarget") == null &&
                    Get<AarisWeaponState>(bot, "scavengeState") == null, "DEAD_RIVAL_RETAINED_PICKUP");
                report.scavengeFallback = true;
            }
            finally
            {
                (kinds[slot], until[slot], orders[slot]) = saved;
                Set(director, "activeRivals", livingBefore);
                Time.timeScale = scaleBefore;
                fixture.SetActive(false);
                Object.Destroy(fixture);
                UnityEngine.Random.state = random;
            }
        }

        private static void VerifyYaw()
        {
            var step = (YawStep)Delegate.CreateDelegate(typeof(YawStep), Bot.GetMethod("StepFacingYaw", BindingFlags.Static | BindingFlags.NonPublic));
            foreach (int hz in new[] { 15, 30, 60, 120 })
            {
                float yaw = 0f, velocity = 0f, dt = 1f / hz;
                for (int frame = 0; frame < hz * 2; frame++)
                {
                    float next = step(yaw, 179f, ref velocity, dt);
                    Check(Mathf.Abs(Mathf.DeltaAngle(yaw, next)) <= 300f * dt + .01f, "TURN_RATE_EXCEEDED_" + hz);
                    yaw = next;
                }
                Check(Mathf.Abs(Mathf.DeltaAngle(yaw, 179f)) < .2f, "TURN_DID_NOT_SETTLE_" + hz);
            }
            report.yawRateBounded = true;
            float v = 0f;
            report.yawWrapShortestArc = Mathf.Abs(Mathf.DeltaAngle(179f, step(179f, -179f, ref v, 1f / 30f))) < 2f;
            v = 12f;
            report.zeroTimeYawUnchanged = step(45f, 180f, ref v, 0f) == 45f && v == 12f;
            Check(report.yawWrapShortestArc && report.zeroTimeYawUnchanged, "YAW_WRAP_OR_ZERO_TIME_FAILED");
        }

        private static void Finish(bool passed, string reason)
        {
            if (SessionState.GetBool(Key + "Finish", false)) return;
            if (report == null) report = new Report { unity = Application.unityVersion };
            report.status = passed ? "passed" : "failed"; report.reason = reason;
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, "report.json"), JsonUtility.ToJson(report, true));
            SessionState.SetInt(Key + "Exit", passed ? 0 : 1);
            SessionState.SetBool(Key + "Finish", true);
            if (root != null) Object.Destroy(root);
            if (terrainData != null) Object.Destroy(terrainData);
            Debug.Log(passed ? "AARIS_ENCOUNTER_PACING_PLAY_PASS" : "AARIS_ENCOUNTER_PACING_PLAY_FAIL: " + reason);
            EditorApplication.isPlaying = false;
        }
    }
}
#endif
