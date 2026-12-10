#if UNITY_EDITOR
using System;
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
        private static readonly string Folder = Path.Combine(Path.GetTempPath(), "aaris-encounter-pacing-play");
        private static AarisOfflineBRDirector director;
        private static GameObject root, player;
        private static Camera camera;
        private static CharacterController playerBody;
        private static TerrainData terrainData;
        private static Component[] actors;
        private static Vector3[] previous, openingPositions, pacingPositions, previousOrders;
        private static float started;
        private static int lastFrame = -1, lastPacingTick;
        private static Report report;

        [Serializable] private sealed class ActorTrace
        {
            public Vector3 opening, final, firstPressureGoal, finalGoal;
            public float minimumPlayerDistance = float.MaxValue, minimumDistanceAt,
                travelledMetres, firstPressureAt = -1f, firstInViewportAt = -1f;
            public int inViewportFrames, visibleFrames, finalKind;
            public bool finalVirtual, finalNativeReceiver, finalVisualActive;
            public Vector3[] positions = new Vector3[6], goals = new Vector3[6];
            public int[] kinds = new int[6];
        }

        [Serializable] private sealed class Report
        {
            public string status = "running", reason, unity;
            public string scope = "Production rival movement and bounded director in actual Editor Play Mode, synthetic flat terrain and a 4.2m/s straight player route. Placeholder capsules are only QA actor markers. No on-device performance or native-world encounter guarantee is inferred.";
            public int checks, frames, pacingTicks, maximumCandidates, peakReservations, maximumWaypointChanges,
                wallBlockedContacts, cornerBlockedContacts;
            public float wallRecoverySeconds, cornerRecoverySeconds;
            public bool physicalWallRecovered, physicalCornerRecovered;
            public float routeSeconds, playerMetres, firstVisibleEncounterSeconds = -1f,
                firstSightRangeSeconds = -1f, maximumBotStep, maximumVisibleBotStep;
            public bool openingViewportClear, originalRosterPreserved, threeOccludedBotsDoNotSuppressPacing,
                noDirectorTeleport = true, yawRateBounded, yawWrapShortestArc, zeroTimeYawUnchanged;
            public float[] firstVisibleByActor = { -1f, -1f, -1f };
            public ActorTrace[] actors = new ActorTrace[3];
            public Vector3[] playerPositions = new Vector3[6];
        }

        private delegate float YawStep(float current, float target, ref float velocity, float dt);
        private delegate void RecoveryStep(float now, Vector3 feet, ref Vector3 desired);
        static AarisEncounterPacingPlayQA() { EditorApplication.update += Tick; }

        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new InvalidOperationException("BATCHMODE_IDLE_EDITOR_REQUIRED");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty)
                    throw new InvalidOperationException("UNSAVED_SCENE_REQUIRES_PRESERVATION");
            Directory.CreateDirectory(Folder);
            SessionState.SetBool(Key, true);
            SessionState.SetBool(Key + "Finish", false);
            SessionState.SetFloat(Key + "Deadline", (float)EditorApplication.timeSinceStartup + 150f);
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
                Sample();
            }
            catch (Exception ex)
            {
                if (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
                Finish(false, ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void Begin()
        {
            report = new Report { unity = Application.unityVersion };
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
            playerBody.height = 1.75f; playerBody.radius = .30f; playerBody.center = Vector3.up * .875f;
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
            Set(director, "zonePlanReady", true); Set(director, "radius", 1000f);
            Set(director, "random", new System.Random(731));
            terrainData = new TerrainData { heightmapResolution = 33, size = new Vector3(2000f, 20f, 2000f) };
            GameObject terrainNode = Terrain.CreateTerrainGameObject(terrainData);
            terrainNode.transform.SetParent(root.transform, false);
            terrainNode.transform.position = new Vector3(-1000f, 0f, -1000f);
            Terrain terrain = terrainNode.GetComponent<Terrain>();
            terrain.drawHeightmap = terrain.drawTreesAndFoliage = false;
            Set(director, "terrains", new[] { terrain }); Call(director, "CacheTerrainProbeMetadata");
            director.ResetTacticalForNewMatch();
            actors = new Component[3]; previous = new Vector3[3]; openingPositions = new Vector3[3];
            pacingPositions = new Vector3[3]; previousOrders = new Vector3[100];
            var roster = Get<Array>(director, "rivals");
            Physics.SyncTransforms();
            for (int slot = 0; slot < 3; slot++)
            {
                Call(director, "TrySpawnSlot", slot);
                actors[slot] = roster.GetValue(slot) as Component;
                Check(actors[slot] != null, "OPENING_SLOT_NOT_SPAWNED_" + slot);
                Vector3 at = actors[slot].transform.position;
                openingPositions[slot] = previous[slot] = at;
                report.actors[slot] = new ActorTrace { opening = at };
                float band = new Vector2(at.x, at.z).magnitude;
                Check(band >= 134.9f && band <= 185.1f, "OPENING_BAND_CHANGED_" + slot);
                Check(!(bool)Call(director, "IsDistantRivalOnScreen", at), "OPENING_RIVAL_POPPED_IN_VIEW_" + slot);
                // Keep this movement fixture independent of character imports.
                // The real bot still owns its native receiver and movement.
                var marker = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                marker.name = "QA capsule marker, not character art";
                marker.transform.SetParent(actors[slot].transform, false);
                marker.transform.localPosition = Vector3.up * .875f;
                marker.transform.localScale = new Vector3(.55f, .875f, .55f);
                marker.GetComponent<Collider>().enabled = false;
                Object.Destroy(marker.GetComponent<Collider>());
                Set(actors[slot], "visualRoot", marker); Set(actors[slot], "visualBuilt", true);
                Set(actors[slot], "nextThink", float.MaxValue);
                Set(actors[slot], "nextLootAt", float.MaxValue);
                Set(actors[slot], "nextSupplyLootAt", float.MaxValue);
            }
            report.openingViewportClear = true;
            VerifyOccludedCensus();
            VerifyBlockedTravel();
            VerifyYaw();
            director.ResetTacticalForNewMatch();
            for (int slot = 0; slot < 3; slot++)
            {
                actors[slot].transform.position = openingPositions[slot];
                Call(director, "TrackRivalPosition", slot, actors[slot], openingPositions[slot]);
                Set(actors[slot], "lastMovementTime", Time.time);
                Set(actors[slot], "lastSimulationTime", Time.time);
            }
            Physics.SyncTransforms();
            started = Time.time;
        }

        private static void VerifyOccludedCensus()
        {
            Vector3[] sites = { new Vector3(-90f, .08f, 0f), new Vector3(90f, .08f, 0f), new Vector3(0f, .08f, -90f) };
            var walls = new GameObject[3];
            for (int slot = 0; slot < 3; slot++)
            {
                actors[slot].transform.position = sites[slot];
                Call(director, "TrackRivalPosition", slot, actors[slot], sites[slot]);
                Set(actors[slot], "canSee", false); Set(actors[slot], "engagedOpponent", null);
                walls[slot] = new GameObject("Temporary census occluder", typeof(BoxCollider));
                walls[slot].transform.SetParent(root.transform, false);
                walls[slot].transform.position = sites[slot] * .5f + Vector3.up * 1.5f;
                walls[slot].GetComponent<BoxCollider>().size = slot < 2
                    ? new Vector3(2f, 4f, 30f) : new Vector3(30f, 4f, 2f);
            }
            Physics.SyncTransforms();
            for (int slot = 0; slot < 3; slot++)
                Check(Physics.Linecast(player.transform.position + Vector3.up * 1.4f,
                    sites[slot] + Vector3.up * 1.4f, out RaycastHit hit) && hit.collider.gameObject == walls[slot],
                    "OCCLUSION_FIXTURE_NOT_BLOCKED_" + slot);
            Check((int)Call(director, "CountRivalsAround", player.transform.position, 95f, 6) == 3,
                "OCCLUDED_CENSUS_DID_NOT_CONTAIN_THREE_RIVALS");
            Check((int)Call(director, "CountRivalsAroundCore", player.transform.position, 95f, 6, true) == 0,
                "OCCLUDED_RIVALS_COUNTED_AS_REAL_ENCOUNTERS");
            Set(director, "lastPlayerCombatAt", Time.time - 20f);
            Set(director, "lastPlayerEncounterAt", Time.time - 20f);
            director.TickMatchPacing(Time.time);
            Check(director.ActivePlayerBandReservations > 0 && director.ActivePlayerBandReservations <= 3,
                "OCCLUDED_RIVALS_SUPPRESSED_APPROACH_ORDERS");
            for (int slot = 0; slot < 3; slot++)
            {
                Check(actors[slot].transform.position == sites[slot], "PACING_TELEPORTED_OCCLUDED_RIVAL");
                walls[slot].SetActive(false); Object.Destroy(walls[slot]);
            }
            report.threeOccludedBotsDoNotSuppressPacing = true;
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

        private static void Sample()
        {
            float dt = Mathf.Clamp(Time.deltaTime, 0f, .12f);
            Vector3 beforePlayer = player.transform.position;
            playerBody.Move(Vector3.forward * (4.2f * dt) + Vector3.down * (1.5f * dt));
            report.playerMetres += Vector3.Distance(beforePlayer, player.transform.position);
            Vector3[] goals = Get<Vector3[]>(director, "strategicWaypoints");
            Array.Copy(goals, previousOrders, goals.Length);
            for (int slot = 0; slot < actors.Length; slot++) pacingPositions[slot] = actors[slot].transform.position;
            director.TickMatchPacing(Time.time);
            if (director.PacingTickCount != lastPacingTick)
            {
                int changes = 0;
                for (int slot = 0; slot < goals.Length; slot++) if (goals[slot] != previousOrders[slot]) changes++;
                report.maximumWaypointChanges = Mathf.Max(report.maximumWaypointChanges, changes);
                report.maximumCandidates = Mathf.Max(report.maximumCandidates, director.LastPacingCandidateCount);
                Check(changes <= 2 && director.LastPacingCandidateCount <= 8, "PACING_FRAME_BUDGET_EXCEEDED");
                lastPacingTick = director.PacingTickCount;
            }
            for (int slot = 0; slot < actors.Length; slot++)
                Check(actors[slot].transform.position == pacingPositions[slot], "DIRECTOR_TELEPORTED_ROUTE_RIVAL");
            director.TickDormantRivals(Time.time);
            report.peakReservations = Mathf.Max(report.peakReservations, director.ActivePlayerBandReservations);
            Check(report.peakReservations <= 3, "PRESSURE_RESERVATION_CAP_EXCEEDED");
            float elapsed = Time.time - started;
            int observation = Mathf.Clamp(Mathf.FloorToInt(elapsed / 10f), 0, 5);
            report.playerPositions[observation] = player.transform.position;
            byte[] kinds = Get<byte[]>(director, "strategicKinds");
            for (int slot = 0; slot < actors.Length; slot++)
            {
                Vector3 at = actors[slot].transform.position;
                float step = Vector3.Distance(at, previous[slot]);
                report.maximumBotStep = Mathf.Max(report.maximumBotStep, step);
                Check(step < 2.8f, "RIVAL_POSITION_DISCONTINUITY_" + slot);
                bool visible = Get<bool>(actors[slot], "lastCameraRelevant");
                if (visible)
                {
                    report.maximumVisibleBotStep = Mathf.Max(report.maximumVisibleBotStep, step);
                    Check(step < .76f, "VISIBLE_RIVAL_POSITION_DISCONTINUITY_" + slot);
                }
                previous[slot] = at;
                Vector3 viewport = camera.WorldToViewportPoint(at + Vector3.up * 1.25f);
                bool inView = viewport.z > 0f && viewport.x > 0f && viewport.x < 1f && viewport.y > 0f && viewport.y < 1f;
                float distance = Vector3.Distance(at, player.transform.position);
                ActorTrace trace = report.actors[slot];
                trace.final = at; trace.finalGoal = goals[slot]; trace.finalKind = kinds[slot];
                trace.positions[observation] = at; trace.goals[observation] = goals[slot];
                trace.kinds[observation] = kinds[slot]; trace.travelledMetres += step;
                trace.finalVirtual = Get<bool>(actors[slot], "virtualBody");
                var native = Get<CharacterController>(actors[slot], "capsule");
                trace.finalNativeReceiver = native != null && native.enabled;
                var visual = Get<GameObject>(actors[slot], "visualRoot");
                trace.finalVisualActive = visual != null && visual.activeInHierarchy;
                if (visible) trace.visibleFrames++;
                if (distance < trace.minimumPlayerDistance)
                { trace.minimumPlayerDistance = distance; trace.minimumDistanceAt = elapsed; }
                if (kinds[slot] == 1 && trace.firstPressureAt < 0f)
                { trace.firstPressureAt = elapsed; trace.firstPressureGoal = goals[slot]; }
                if (inView)
                {
                    trace.inViewportFrames++;
                    if (trace.firstInViewportAt < 0f) trace.firstInViewportAt = elapsed;
                }
                if (!inView || distance > 180f) continue;
                Ray ray = new Ray(camera.transform.position, at + Vector3.up * 1.25f - camera.transform.position);
                if (!Physics.Raycast(ray, out RaycastHit hit, distance + 2f) || !hit.collider.transform.IsChildOf(actors[slot].transform)) continue;
                if (report.firstVisibleEncounterSeconds < 0f) report.firstVisibleEncounterSeconds = elapsed;
                if (report.firstVisibleByActor[slot] < 0f) report.firstVisibleByActor[slot] = elapsed;
                if (distance <= 86f && report.firstSightRangeSeconds < 0f) report.firstSightRangeSeconds = elapsed;
            }
            report.frames++;
            if (elapsed < 50f) return;
            report.routeSeconds = elapsed; report.pacingTicks = director.PacingTickCount;
            report.originalRosterPreserved = Get<int>(director, "spawnedRivals") == 3;
            Check(report.frames >= 60 && report.originalRosterPreserved, "ORIGINAL_ROSTER_OR_PLAY_FRAMES_CHANGED");
            Check(report.firstVisibleEncounterSeconds >= 0f && report.firstVisibleEncounterSeconds <= 45f,
                "NO_REAL_VISIBLE_ROUTE_ENCOUNTER_WITHIN45_SECONDS");
            Check(report.firstSightRangeSeconds >= 0f, "ROUTE_RIVALS_NEVER_ENTERED_REAL_SIGHT_RANGE");
            Finish(true, "Original rivals walked into the route; no pacing teleport or extra spawn.");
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
