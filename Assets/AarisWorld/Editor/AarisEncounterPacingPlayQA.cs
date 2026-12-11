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
        // All nine are members of the original roster. The second cohort is
        // held idle until the opening three are killed; no replacement spawns.
        private static readonly int[] RosterSlots = { 0, 1, 2, 3, 4, 5, 80, 81, 82 };
        private static Component[] actors;
        private static Vector3[] previous, openingPositions, pacingPositions, previousOrders;
        private static float started, secondWaveStarted = -1f;
        private static int lastFrame = -1, lastPacingTick;
        private static Report report;
        private static readonly int[] WeaponSlots = { 0, 1, 2, 80, 81 };
        private static readonly string[] WeaponIds = { "SMG", "Pistol", "Shotgun", "AssaultRifle", "DMR" };
        private static readonly string[] WeaponCategories = { "SMG", "Pistol", "Shotgun", "AR", "DMR" };
        private static readonly float[] WeaponRanges = { 85f, 70f, 45f, 240f, 360f };
        private static readonly Vector3[] WeaponCaseCenters = {
            new Vector3(-550f, .08f, -550f), new Vector3(0f, .08f, -550f),
            new Vector3(550f, .08f, -550f), new Vector3(-300f, .08f, 300f),
            new Vector3(300f, .08f, 300f)
        };
        private static int weaponCase, consecutiveWeaponSightFrames;
        private static float weaponCaseStarted;

        [Serializable] private sealed class WeaponApproachTrace
        {
            public string weapon;
            public int rosterSlot, originalInstanceId, finalInstanceId, noRetreatChecks;
            public int ownSightFrames;
            public float sightRange, fireRange, seconds, travelledMetres, playerMetres, measuredPlayerSpeed;
            public float firstStagingRadius, maximumAdmittedStagingRadius, firstFinalRadius,
                stationaryFinalRadius, maximumStep, minimumPlayerDistance = float.MaxValue;
            public Vector3 originalPosition, firstStagingGoal, firstFinalGoal, finalPosition;
            public bool observedStaging, observedFinalApproach, nativePlayerSight, actualPlayerTarget;
        }

        [Serializable] private sealed class ActorTrace
        {
            public Vector3 opening, final, firstPressureGoal, finalGoal;
            public float minimumPlayerDistance = float.MaxValue, minimumDistanceAt,
                travelledMetres, firstPressureAt = -1f, firstInViewportAt = -1f;
            public int inViewportFrames, visibleFrames, finalKind, originalRosterSlot, originalInstanceId;
            public bool finalVirtual, finalNativeReceiver, finalVisualActive, deathObserved, retiredAfterDeath;
            public Vector3[] positions = new Vector3[10], goals = new Vector3[10];
            public int[] kinds = new int[10];
        }

        [Serializable] private sealed class Report
        {
            public string status = "running", reason, unity;
            public string scope = "Production rival movement and bounded director in actual Editor Play Mode, synthetic flat terrain and a 4.2m/s straight route. Nine original actors include distant low-slot and nearby high-slot candidates; real opening-cohort deaths precede the second approach. Controlled lease checks use explicit clock steps and native capsule progress. Placeholder capsules are QA markers, not character art. No handset or authored-world timing guarantee is inferred.";
            public int checks, frames, pacingTicks, maximumCandidates, peakReservations, maximumWaypointChanges,
                wallBlockedContacts, cornerBlockedContacts;
            public float wallRecoverySeconds, cornerRecoverySeconds;
            public bool physicalWallRecovered, physicalCornerRecovered;
            public int maximumHomeProbes, shortRangeContactChecks;
            public int movingToStoppedForecastChecks;
            public bool unarmedApproachInsideInterest;
            public bool retainedHomeOverlapRejectedAfterZoneShrink;
            public bool boundedHomeScanCompleted, existingCompoundRetained,
                shortRangeArrivalTurns, shortRangeCoverRespected, finalFlanksSeparated,
                firstEncounterCounted, encounterCountDebounced;
            public float routeSeconds, playerMetres, firstVisibleEncounterSeconds = -1f,
                firstSightRangeSeconds = -1f, maximumBotStep, maximumVisibleBotStep;
            public float secondWaveStartedSeconds = -1f, secondVisibleEncounterSeconds = -1f,
                secondSightRangeSeconds = -1f, productiveCapsuleProgressMetres;
            public int originalRosterSize = 9, openingDeaths, selectedNearReservations;
            public bool nearerCandidatesBeatDistantSlots, stationaryReservationReleased,
                productiveReservationRetained, pressureDeadlineNotRenewed, secondWaveUsesOriginalSurvivors;
            public bool openingViewportClear, originalRosterPreserved, threeOccludedBotsDoNotSuppressPacing,
                noDirectorTeleport = true, yawRateBounded, yawWrapShortestArc, zeroTimeYawUnchanged;
            public float[] firstVisibleByActor = { -1f, -1f, -1f, -1f, -1f, -1f, -1f, -1f, -1f };
            public ActorTrace[] actors = new ActorTrace[9];
            public Vector3[] playerPositions = new Vector3[10];
            public List<WeaponApproachTrace> weaponApproaches = new List<WeaponApproachTrace>();
            public bool weaponAwareFinalApproaches, pressureLaneNativeBoundsVerified;
            public float fittedHomeBoundaryRadius, rejectedHomeCandidateRadius,
                fittedHomeFallbackRadius, outsideZoneProjectionRadius;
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
                if (WeaponApproachMode) SampleWeaponApproach();
                else Sample();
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
            if (WeaponApproachMode) { BeginWeaponApproachActors(); return; }
            actors = new Component[RosterSlots.Length]; previous = new Vector3[RosterSlots.Length];
            openingPositions = new Vector3[RosterSlots.Length]; pacingPositions = new Vector3[RosterSlots.Length];
            previousOrders = new Vector3[100];
            var roster = Get<Array>(director, "rivals");
            Physics.SyncTransforms();
            for (int slot = 0; slot < actors.Length; slot++)
            {
                int rosterSlot = RosterSlots[slot];
                Call(director, "TrySpawnSlot", rosterSlot);
                actors[slot] = roster.GetValue(rosterSlot) as Component;
                Check(actors[slot] != null, "ORIGINAL_SLOT_NOT_SPAWNED_" + rosterSlot);
                Vector3 at = actors[slot].transform.position;
                if (slot < 3)
                {
                    float band = new Vector2(at.x, at.z).magnitude;
                    Check(band >= 134.9f && band <= 185.1f, "OPENING_BAND_CHANGED_" + slot);
                    Check(!(bool)Call(director, "IsDistantRivalOnScreen", at), "OPENING_RIVAL_POPPED_IN_VIEW_" + slot);
                }
                else
                {
                    // Authored fixture positions are established before the
                    // route begins. The director never moves these transforms.
                    at = slot == 3 ? new Vector3(-550f, .08f, -100f) :
                        slot == 4 ? new Vector3(550f, .08f, 0f) :
                        slot == 5 ? new Vector3(-500f, .08f, 100f) :
                        new Vector3(slot == 7 ? -130f : 120f + (slot - 6) * 8f, .08f, 450f + (slot - 6) * 15f);
                    actors[slot].transform.position = at;
                    Call(director, "TrackRivalPosition", rosterSlot, actors[slot], at);
                }
                openingPositions[slot] = previous[slot] = at;
                report.actors[slot] = new ActorTrace { opening = at,
                    originalRosterSlot = rosterSlot, originalInstanceId = actors[slot].GetInstanceID() };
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
                if (slot >= 3) Set(actors[slot], "coverUntil", float.MaxValue);
            }
            report.openingViewportClear = true;
            VerifyOccludedCensus();
            VerifyBlockedTravel();
            VerifyYaw();
            VerifyReservationChoiceAndProgress();
            VerifyBoundedCompoundSearch();
            VerifyShortRangePressureArrival();
            director.ResetTacticalForNewMatch();
            Set(director, "startedAt", Time.time);
            for (int slot = 0; slot < actors.Length; slot++)
            {
                actors[slot].transform.position = openingPositions[slot];
                Call(director, "TrackRivalPosition", RosterSlots[slot], actors[slot], openingPositions[slot]);
                Set(actors[slot], "lastMovementTime", Time.time);
                Set(actors[slot], "lastSimulationTime", Time.time);
                Set(actors[slot], "nextFarSimulation", Time.time);
                Set(actors[slot], "canSee", false);
                Set(actors[slot], "engagedOpponent", null);
                Set(actors[slot], "coverUntil", slot < 3 ? 0f : float.MaxValue);
                if (slot >= 3)
                {
                    Call(actors[slot], "SetSimulationBody", true);
                    Call(actors[slot], "SetCentralDormancy", false);
                    ((Behaviour)actors[slot]).enabled = false;
                }
                else ((Behaviour)actors[slot]).enabled = true;
            }
            Physics.SyncTransforms();
            secondWaveStarted = -1f;
            started = Time.time;
        }

        private static void BeginWeaponApproachActors()
        {
            report.scope = "Five original production rivals in native Editor Play Mode, isolated flat-terrain weapon cases at 1x. Actual director intent, native movement, facing cone, LOS, attacker selection and target acquisition run normally. Explicit fixture loadouts cover SMG/pistol/shotgun/AR/DMR; firing is held by an initial cooldown so damage cannot terminate a movement case. Only the reference player moves between isolated case origins. Actor positions are established once before measurement and are never relocated during a case. This is a perception-entry regression, not authored-world combat or handset timing evidence.";
            VerifyPressureLaneNativeBounds();
            report.originalRosterSize = WeaponSlots.Length;
            actors = new Component[WeaponSlots.Length];
            previous = new Vector3[WeaponSlots.Length];
            openingPositions = new Vector3[WeaponSlots.Length];
            pacingPositions = new Vector3[WeaponSlots.Length];
            previousOrders = new Vector3[100];
            var roster = Get<Array>(director, "rivals");
            Physics.SyncTransforms();
            for (int i = 0; i < WeaponSlots.Length; i++)
            {
                Call(director, "TrySpawnSlot", WeaponSlots[i]);
                Component actor = roster.GetValue(WeaponSlots[i]) as Component;
                Check(actor != null, "WEAPON_CASE_ORIGINAL_ROSTER_SLOT_MISSING_" + WeaponIds[i]);
                actors[i] = actor;
                Vector3 at = WeaponCaseCenters[i] + new Vector3((i & 1) == 0 ? -145f : 145f, 0f, 90f);
                actor.transform.SetPositionAndRotation(at, Quaternion.identity);
                Call(director, "TrackRivalPosition", WeaponSlots[i], actor, at);
                openingPositions[i] = previous[i] = at;
                var marker = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                marker.name = "QA weapon-approach marker, not character art";
                marker.transform.SetParent(actor.transform, false);
                marker.transform.localPosition = Vector3.up * .875f;
                marker.transform.localScale = new Vector3(.55f, .875f, .55f);
                marker.GetComponent<Collider>().enabled = false;
                Object.Destroy(marker.GetComponent<Collider>());
                Set(actor, "visualRoot", marker); Set(actor, "visualBuilt", true);
                Set(actor, "carriedGun", new AarisWeaponSpec {
                    id = WeaponIds[i], category = WeaponCategories[i], rangeMetres = WeaponRanges[i],
                    magazineSize = 30, reserveAmmo = 90
                });
                Set(actor, "carriedMagazine", 30); Set(actor, "carriedReserve", 90);
                Set(actor, "remoteLoadoutGiven", true);
                Set(actor, "nextLootAt", float.MaxValue); Set(actor, "nextSupplyLootAt", float.MaxValue);
                Set(actor, "nextAttack", float.MaxValue); Set(actor, "coverUntil", float.MaxValue);
                Call(actor, "SetSimulationBody", true); Call(actor, "SetCentralDormancy", false);
                ((Behaviour)actor).enabled = false;
                report.weaponApproaches.Add(new WeaponApproachTrace {
                    weapon = WeaponIds[i], rosterSlot = WeaponSlots[i], originalInstanceId = actor.GetInstanceID(),
                    originalPosition = at,
                    sightRange = (float)Bot.GetProperty("SightRange", Hidden).GetValue(actor),
                    fireRange = (float)Bot.GetProperty("FireRange", Hidden).GetValue(actor)
                });
            }
            Physics.SyncTransforms();
            weaponCase = 0;
            BeginWeaponApproachCase();
        }

        private static void VerifyPressureLaneNativeBounds()
        {
            // Exercise the actual authored-home fitting and final zone clamp,
            // before the movement actors exist. A real CompoundPlan and native
            // terrain query are used; no replacement lane formula is tested.
            var worldNode = new GameObject("Temporary pressure home boundary fixture");
            worldNode.SetActive(false);
            worldNode.transform.SetParent(root.transform, false);
            var world = worldNode.AddComponent<AarisWeaponLootWorld>();
            AarisWeaponLootWorld savedWorld = Get<AarisWeaponLootWorld>(director, "rivalLootWorld");
            Vector2 savedCenter = Get<Vector2>(director, "center");
            float savedRadius = Get<float>(director, "radius");
            float savedSpeed = Get<float>(director, "pacingTravelSpeed");
            Vector3 savedDirection = Get<Vector3>(director, "pacingTravelDirection");
            int savedCursor = Get<int>(director, "pressureHomeCursor");
            try
            {
                Set(director, "rivalLootWorld", world);
                Set(director, "center", Vector2.zero); Set(director, "radius", 1000f);
                Set(director, "pacingTravelDirection", Vector3.forward);
                Set(director, "pacingTravelSpeed", 3f);
                Vector3 here = Vector3.zero, feet = new Vector3(-500f, .08f, 90f);
                Vector3 raw = (Vector3)Call(director, "PressureRoutePoint", 0, feet, here, false);
                Vector3 lane = raw; lane.y = 0f; lane.Normalize();
                Vector3 homeDirection = Quaternion.AngleAxis(8f, Vector3.up) * lane;
                Physics.SyncTransforms();

                // An authored home146m away has a160m outside edge. Native
                // float roundoff at that exact edge must not reject the lane.
                SetPressureFixtureHome(world, homeDirection * 146f);
                Check(TryPressureFixtureWaypoint(feet, here, out Vector3 boundary),
                    "FITTED_HOME_AT160_METRES_MUST_BE_ADMITTED");
                Vector3 horizontal = boundary - here; horizontal.y = 0f;
                report.fittedHomeBoundaryRadius = horizontal.magnitude;
                Check((horizontal - homeDirection * 160f).magnitude < .01f &&
                    (horizontal - raw).magnitude > 10f &&
                    report.fittedHomeBoundaryRadius <= 160.001f,
                    "EXACT_FITTED_HOME_EDGE_DID_NOT_STAY_WITHIN160_METRES");

                // The old180m admission chose this170m outside edge. It must
                // now keep the valid raw lane instead of widening the band.
                SetPressureFixtureHome(world, homeDirection * 156f);
                report.rejectedHomeCandidateRadius = (homeDirection * 170f).magnitude;
                Check(TryPressureFixtureWaypoint(feet, here, out Vector3 fallback),
                    "OUTSIDE_HOME_MUST_NOT_DISCARD_A_VALID_RAW_STAGING_LANE");
                horizontal = fallback - here; horizontal.y = 0f;
                report.fittedHomeFallbackRadius = horizontal.magnitude;
                Check(report.rejectedHomeCandidateRadius > 169.9f &&
                    report.fittedHomeFallbackRadius >= 80f && report.fittedHomeFallbackRadius <= 160.001f,
                    "AUTHORED_HOME_FITTING_EXPANDED_STAGING_BEYOND160_METRES");

                Set(director, "rivalLootWorld", null);
                Set(director, "center", new Vector2(300f, 0f)); Set(director, "radius", 150f);
                bool admitted = TryPressureFixtureWaypoint(feet, here, out Vector3 projected);
                horizontal = projected - here; horizontal.y = 0f;
                report.outsideZoneProjectionRadius = horizontal.magnitude;
                Check(!admitted && report.outsideZoneProjectionRadius > 160.01f,
                    "ZONE_CLAMP_MUST_NOT_ADMIT_AN_OUTSIDE160_METRE_STAGING_LANE");
                report.pressureLaneNativeBoundsVerified = true;
            }
            finally
            {
                Set(director, "rivalLootWorld", savedWorld);
                Set(director, "center", savedCenter); Set(director, "radius", savedRadius);
                Set(director, "pacingTravelSpeed", savedSpeed);
                Set(director, "pacingTravelDirection", savedDirection);
                Set(director, "pressureHomeCursor", savedCursor);
                Object.Destroy(worldNode);
            }
        }

        private static void SetPressureFixtureHome(AarisWeaponLootWorld world, Vector3 position)
        {
            Type candidateType = typeof(AarisOfflineBRDirector).Assembly.GetType("Aaris.MapReview.AarisLootCandidate", true);
            object home = Activator.CreateInstance(candidateType, true);
            Set(home, "kind", "indoor"); Set(home, "origin", "QA_pressure_lane_home");
            Set(home, "x", position.x); Set(home, "y", position.y); Set(home, "z", position.z);
            Array candidates = Array.CreateInstance(candidateType, 1); candidates.SetValue(home, 0);
            ConstructorInfo constructor = typeof(AarisCompoundLootPlan).GetConstructor(Hidden, null,
                new[] { candidates.GetType() }, null) ?? throw new MissingMethodException("AarisCompoundLootPlan native constructor");
            object plan = constructor.Invoke(new object[] { candidates });
            Set(world, "<CompoundPlan>k__BackingField", plan);
            Set(director, "pressureHomeCursor", 0);
        }

        private static bool TryPressureFixtureWaypoint(Vector3 feet, Vector3 here, out Vector3 goal)
        {
            object[] args = { 0, feet, here, false, Vector3.zero };
            bool admitted = (bool)Call(director, "TryPressureWaypoint", args);
            goal = (Vector3)args[4];
            return admitted;
        }

        private static void BeginWeaponApproachCase()
        {
            // Fixture setup moves only the reference player between isolated
            // case districts. Every bot retains its original roster identity
            // and the position established before any case began.
            playerBody.enabled = false;
            player.transform.SetPositionAndRotation(WeaponCaseCenters[weaponCase], Quaternion.identity);
            playerBody.enabled = true;
            Set(director, "rivalCameraFrame", -1); Set(director, "rivalFrustumFrame", -1);
            director.ResetTacticalForNewMatch();
            Set(director, "startedAt", Time.time - 13f);
            Set(director, "lastPlayerCombatAt", Time.time - 13f);
            Set(director, "lastPlayerEncounterAt", Time.time - 13f);
            // Fair candidate ordering/lease ageing has a separate regression.
            // Start this isolated actor's ordinary eight-candidate batch now.
            Set(director, "pacingCursor", WeaponSlots[weaponCase]);
            Set(director, "nextAttackerSelection", 0f); Set(director, "attackerScanCursor", -1);
            Set(director, "attackerOne", null); Set(director, "attackerTwo", null);
            Component actor = actors[weaponCase];
            Check(actor.GetInstanceID() == report.weaponApproaches[weaponCase].originalInstanceId &&
                actor.transform.position == openingPositions[weaponCase], "WEAPON_CASE_ORIGINAL_ACTOR_MOVED_BEFORE_ADMISSION");
            Set(actor, "coverUntil", 0f); Set(actor, "nextThink", 0f);
            Set(actor, "roamPoint", actor.transform.position);
            Set(actor, "roamUntil", Time.time + 60f); Set(actor, "roamPauseUntil", Time.time + 60f);
            Set(actor, "lastMovementTime", Time.time); Set(actor, "lastSimulationTime", Time.time);
            Set(actor, "nextFarSimulation", Time.time);
            WeaponApproachTrace trace = report.weaponApproaches[weaponCase];
            Vector3 stationaryGoal = (Vector3)Call(director, "PressureRoutePoint",
                WeaponSlots[weaponCase], actor.transform.position, player.transform.position, true);
            Vector3 stationaryOffset = stationaryGoal - player.transform.position; stationaryOffset.y = 0f;
            trace.stationaryFinalRadius = stationaryOffset.magnitude;
            Check(trace.stationaryFinalRadius >= 16f && trace.stationaryFinalRadius < trace.sightRange * .85f &&
                trace.stationaryFinalRadius + 3f < trace.fireRange,
                "STATIONARY_FINAL_APPROACH_MUST_FIT_OWN_WEAPON_SIGHT_" + trace.weapon);
            Call(actor, "SetCentralDormancy", false);
            ((Behaviour)actor).enabled = true;
            Physics.SyncTransforms();
            Check(!(bool)Call(director, "IsDistantRivalOnScreen", actor.transform.position),
                "WEAPON_CASE_MUST_BEGIN_OUTSIDE_VIEW_AND_OUTSIDE_CLOSE_RANGE");
            Check(Vector3.Distance(actor.transform.position, player.transform.position) > 160f,
                "WEAPON_CASE_MUST_WALK_IN_FROM_ORIGINAL_STAGING_APPROACH");
            previous[weaponCase] = actor.transform.position;
            consecutiveWeaponSightFrames = 0; lastPacingTick = 0;
            weaponCaseStarted = Time.time;
        }

        private static void SampleWeaponApproach()
        {
            WeaponApproachTrace trace = report.weaponApproaches[weaponCase];
            Component actor = actors[weaponCase];
            int slot = WeaponSlots[weaponCase];
            float dt = Mathf.Clamp(Time.deltaTime, 0f, .12f);
            Vector3 beforePlayer = player.transform.position;
            // Same ordinary walking speed as the natural-match route. The
            // original 4.2m/s multi-cohort regression still runs independently.
            playerBody.Move(Vector3.forward * (2.94f * dt) + Vector3.down * (1.5f * dt));
            Vector3 playerTravel = player.transform.position - beforePlayer; playerTravel.y = 0f;
            trace.playerMetres += playerTravel.magnitude;
            Vector3[] goals = Get<Vector3[]>(director, "strategicWaypoints");
            byte[] kinds = Get<byte[]>(director, "strategicKinds");
            byte[] stages = Get<byte[]>(director, "pressureApproachStages");
            float[] until = Get<float[]>(director, "strategicUntil");
            Vector3 previousGoal = goals[slot];
            bool wasInner = kinds[slot] == 1 && stages[slot] == 1 && until[slot] > Time.time;
            Vector3 goalOffset = previousGoal - player.transform.position; goalOffset.y = 0f;
            bool innerGoalInsideSight = goalOffset.sqrMagnitude <= trace.sightRange * trace.sightRange;
            float distanceBefore = Vector3.Distance(actor.transform.position, player.transform.position);
            Array.Copy(goals, previousOrders, goals.Length);
            for (int i = 0; i < actors.Length; i++) pacingPositions[i] = actors[i].transform.position;
            director.TickMatchPacing(Time.time);
            for (int i = 0; i < actors.Length; i++)
                Check(actors[i].transform.position == pacingPositions[i] &&
                    actors[i].GetInstanceID() == report.weaponApproaches[i].originalInstanceId &&
                    ReferenceEquals(Get<Array>(director, "rivals").GetValue(WeaponSlots[i]), actors[i]),
                    "WEAPON_APPROACH_DIRECTOR_RELOCATED_OR_REPLACED_ORIGINAL_RIVAL");
            if (director.PacingTickCount != lastPacingTick)
            {
                int changes = 0;
                for (int i = 0; i < goals.Length; i++) if (goals[i] != previousOrders[i]) changes++;
                report.maximumWaypointChanges = Mathf.Max(report.maximumWaypointChanges, changes);
                report.maximumCandidates = Mathf.Max(report.maximumCandidates, director.LastPacingCandidateCount);
                report.maximumHomeProbes = Mathf.Max(report.maximumHomeProbes, director.LastPacingHomeProbeCount);
                Check(changes <= 2 && director.LastPacingCandidateCount <= 8 &&
                    director.LastPacingHomeProbeCount <= 32, "WEAPON_APPROACH_PACING_BUDGET_EXCEEDED");
                if (goals[slot] != previousGoal && kinds[slot] == 1 && stages[slot] == 0)
                {
                    Vector3 admittedOffset = goals[slot] - player.transform.position; admittedOffset.y = 0f;
                    float admittedRadius = admittedOffset.magnitude;
                    trace.maximumAdmittedStagingRadius = Mathf.Max(trace.maximumAdmittedStagingRadius, admittedRadius);
                    Check(admittedRadius >= 70f && admittedRadius <= 160.001f,
                        "NATIVE_STAGING_ADMISSION_LEFT_THE70_TO160_METRE_BAND_" + trace.weapon);
                }
                if (wasInner && innerGoalInsideSight && distanceBefore > trace.sightRange && kinds[slot] == 1)
                {
                    trace.noRetreatChecks++;
                    Check(goals[slot] == previousGoal, "INNER_GOAL_RETREATED_BEFORE_OWN_WEAPON_SIGHT_" + trace.weapon);
                }
                lastPacingTick = director.PacingTickCount;
            }
            director.TickDormantRivals(Time.time);
            report.peakReservations = Mathf.Max(report.peakReservations, director.ActivePlayerBandReservations);
            Check(report.peakReservations <= 3, "WEAPON_APPROACH_PRESSURE_RESERVATION_CAP_EXCEEDED");
            Vector3 at = actor.transform.position;
            float step = Vector3.Distance(at, previous[weaponCase]);
            trace.travelledMetres += step; trace.maximumStep = Mathf.Max(trace.maximumStep, step);
            bool visible = Get<bool>(actor, "lastCameraRelevant");
            Check(step < (visible ? .76f : 2.8f), "WEAPON_APPROACH_MOVEMENT_DISCONTINUITY_" + trace.weapon);
            previous[weaponCase] = at;
            float distance = Vector3.Distance(at, player.transform.position);
            trace.minimumPlayerDistance = Mathf.Min(trace.minimumPlayerDistance, distance);
            trace.seconds = Time.time - weaponCaseStarted;
            if (kinds[slot] == 1)
            {
                Vector3 offset = goals[slot] - player.transform.position; offset.y = 0f;
                if (stages[slot] == 0 && !trace.observedStaging)
                {
                    trace.observedStaging = true; trace.firstStagingGoal = goals[slot]; trace.firstStagingRadius = offset.magnitude;
                    Check(trace.firstStagingRadius >= 70f && trace.firstStagingRadius <= 160.001f,
                        "ORIGINAL_APPROACH_MUST_FIRST_USE_SAFE_STAGING_BAND_" + trace.weapon);
                }
                if (stages[slot] == 1 && !trace.observedFinalApproach)
                {
                    trace.observedFinalApproach = true; trace.firstFinalGoal = goals[slot]; trace.firstFinalRadius = offset.magnitude;
                    Check(trace.firstFinalRadius >= 16f && trace.firstFinalRadius < trace.sightRange * .85f &&
                        trace.firstFinalRadius + 3f < trace.fireRange,
                        "FINAL_APPROACH_MUST_FIT_ACTUAL_WEAPON_SIGHT_" + trace.weapon);
                }
            }
            CharacterController native = Get<CharacterController>(actor, "capsule");
            trace.nativePlayerSight = native != null && native.enabled && !Get<bool>(actor, "virtualBody") &&
                distance < trace.sightRange && (bool)Call(actor, "HasPlayerSightForSelection");
            trace.actualPlayerTarget = Get<Transform>(actor, "target") == player.transform && Get<bool>(actor, "canSee");
            if (trace.nativePlayerSight && trace.actualPlayerTarget)
            { trace.ownSightFrames++; consecutiveWeaponSightFrames++; }
            else consecutiveWeaponSightFrames = 0;
            report.frames++;
            Check(trace.seconds < 45f, "WEAPON_APPROACH_DID_NOT_ACQUIRE_REAL_PLAYER_SIGHT_IN45_SECONDS_" + trace.weapon);
            if (consecutiveWeaponSightFrames < 3) return;
            trace.finalPosition = at; trace.finalInstanceId = actor.GetInstanceID();
            trace.measuredPlayerSpeed = trace.playerMetres / Mathf.Max(.001f, trace.seconds);
            Check(trace.measuredPlayerSpeed >= 2.7f && trace.measuredPlayerSpeed <= 3.1f,
                "WEAPON_APPROACH_REFERENCE_ROUTE_WAS_NOT_SAMPLED_AT_ITS_REAL_WALKING_RATE_" + trace.weapon);
            // A rifle may lawfully acquire the player directly from its
            // outer lane. Short-range weapons must exercise the formerly
            // broken inner stage and at least one eligible no-retreat tick.
            bool shortRange = trace.sightRange < 60f;
            Check(trace.observedStaging && (!shortRange || trace.observedFinalApproach && trace.noRetreatChecks >= 1) &&
                trace.travelledMetres > 25f && trace.finalInstanceId == trace.originalInstanceId,
                "WEAPON_APPROACH_LACKS_REAL_STAGED_TRAVEL_OR_IDENTITY_EVIDENCE_" + trace.weapon);
            // No death, replacement, healing or actor relocation is used to
            // advance this fixture. Completed actors stay in their district.
            Set(actor, "coverUntil", float.MaxValue);
            Call(actor, "SetSimulationBody", true); Call(actor, "SetCentralDormancy", false);
            ((Behaviour)actor).enabled = false;
            if (++weaponCase < WeaponSlots.Length) { BeginWeaponApproachCase(); return; }
            report.weaponAwareFinalApproaches = true;
            report.originalRosterPreserved = Get<int>(director, "spawnedRivals") == WeaponSlots.Length;
            Check(report.originalRosterPreserved, "WEAPON_APPROACH_CREATED_REPLACEMENT_SPAWNS");
            Finish(true, "All five original weapon classes walked from safe staging into their own real native player sight and acquired the player through ordinary bounded selection; no director relocation or premature final-goal retreat.");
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

        private static void VerifyReservationChoiceAndProgress()
        {
            director.ResetTacticalForNewMatch();
            float clock = Time.time;
            Set(director, "startedAt", clock - 60f);
            Set(director, "lastPlayerCombatAt", clock - 20f);
            Set(director, "lastPlayerEncounterAt", clock - 20f);
            for (int i = 0; i < actors.Length; i++)
            {
                Set(actors[i], "canSee", false);
                Set(actors[i], "engagedOpponent", null);
                Set(actors[i], "coverUntil", i < 3 ? float.MaxValue : 0f);
                if (i >= 6)
                {
                    Vector3 at = new Vector3(i == 7 ? -115f : 110f + (i - 6) * 4f, .08f, 140f + (i - 6) * 10f);
                    actors[i].transform.position = at;
                    Call(director, "TrackRivalPosition", RosterSlots[i], actors[i], at);
                }
            }
            Physics.SyncTransforms();
            // A complete amortized roster sweep. The old first-eligible
            // selection fills all three reservations with slots3/4/5 and
            // never admits nearby slots80/81/82: this is the regression.
            for (int tick = 0; tick < 14; tick++)
            {
                director.TickMatchPacing(clock + tick * .76f);
                Check(director.LastPacingCandidateCount <= 8, "LEASE_SELECTION_SCAN_BUDGET_EXCEEDED");
            }
            clock += 13f * .76f;
            byte[] kinds = Get<byte[]>(director, "strategicKinds");
            float[] until = Get<float[]>(director, "strategicUntil");
            Vector3[] goals = Get<Vector3[]>(director, "strategicWaypoints");
            int productive = -1, stationary = -1;
            for (int i = 3; i < 6; i++)
                Check(kinds[RosterSlots[i]] != 1 || until[RosterSlots[i]] <= clock,
                    "DISTANT_FIRST_SLOTS_CONSUMED_PRESSURE_RESERVATIONS");
            for (int i = 6; i < actors.Length; i++)
            {
                int slot = RosterSlots[i];
                if (kinds[slot] != 1 || until[slot] <= clock) continue;
                report.selectedNearReservations++;
                if (productive < 0) productive = i;
                else if (stationary < 0) stationary = i;
            }
            Check(productive >= 0 && stationary >= 0,
                "NEARER_SECOND_WAVE_STARVED_BY_DISTANT_RESERVATIONS");
            report.nearerCandidatesBeatDistantSlots = true;
            int movingSlot = RosterSlots[productive], stuckSlot = RosterSlots[stationary];
            float originalDeadline = until[movingSlot];
            CharacterController body = (CharacterController)Call(actors[productive], "EnsurePhysicalReceiver");
            Call(actors[productive], "SetSimulationBody", false);
            Vector3 before = actors[productive].transform.position;
            Vector3 toward = goals[movingSlot] - before; toward.y = 0f;
            body.Move(toward.normalized * 5f + Vector3.down * .2f);
            Vector3 after = actors[productive].transform.position;
            report.productiveCapsuleProgressMetres = Vector3.Distance(before, after);
            Check(report.productiveCapsuleProgressMetres > 4f, "LEASE_PROGRESS_FIXTURE_DID_NOT_MOVE_CAPSULE");
            Call(director, "TrackRivalPosition", movingSlot, actors[productive], after);
            clock += 9.25f;
            director.TickMatchPacing(clock);
            float[] retryAfter = Get<float[]>(director, "pressureRetryAfter");
            report.stationaryReservationReleased = (kinds[stuckSlot] != 1 || until[stuckSlot] <= clock) && retryAfter[stuckSlot] > clock;
            report.productiveReservationRetained = kinds[movingSlot] == 1 && until[movingSlot] > clock;
            Check(report.stationaryReservationReleased, "STATIONARY_RESERVATION_NEVER_RELEASED");
            Check(report.productiveReservationRetained, "MEASURED_PROGRESS_LOST_ITS_RESERVATION");
            // Request an actual valid route refresh before expiry. It may
            // change intent, but it cannot turn one reservation into an endless
            // pursuit. This is fixture setup, never a director position write.
            Vector3 savedPlayer = player.transform.position;
            Vector3 previousGoal = goals[movingSlot];
            player.transform.position += Vector3.forward * 20f;
            clock += .76f;
            director.TickMatchPacing(clock);
            Check(goals[movingSlot] != previousGoal && kinds[movingSlot] == 1,
                "DEADLINE_FIXTURE_DID_NOT_REALLY_REPATH");
            Check(until[movingSlot] <= originalDeadline, "REPATH_EXTENDED_ABSOLUTE_PRESSURE_DEADLINE");
            clock = originalDeadline + .1f;
            director.TickMatchPacing(clock);
            report.pressureDeadlineNotRenewed = (kinds[movingSlot] != 1 || until[movingSlot] <= clock) && retryAfter[movingSlot] > clock;
            Check(report.pressureDeadlineNotRenewed, "EXPIRED_PRESSURE_WAS_IMMEDIATELY_REACQUIRED");
            player.transform.position = savedPlayer;
            Physics.SyncTransforms();
        }

        private static void VerifyBoundedCompoundSearch()
        {
            // Put the useful compounds in the LAST slice of a catalog whose
            // size is divisible by the budget and the four sectors. A shared
            // cursor or a zero-score fallback would leave some sectors unable
            // to discover them. Run the real production search, not a copy.
            director.ResetTacticalForNewMatch();
            Set(director, "startedAt", Time.time);
            Type candidateType = typeof(AarisOfflineBRDirector).Assembly.GetType(
                "Aaris.MapReview.AarisLootCandidate", true);
            Array candidates = Array.CreateInstance(candidateType, 128);
            Vector3[] anchors = { Vector3.right * 350f, Vector3.forward * 350f,
                Vector3.left * 350f, Vector3.back * 350f };
            for (int i = 0; i < candidates.Length; i++)
            {
                object candidate = Activator.CreateInstance(candidateType, true);
                Vector3 position = i < 116 ? new Vector3(-800f, 0f, -800f) :
                    anchors[(i - 116) / 3] + Vector3.right * ((i - 116) % 3);
                Set(candidate, "kind", "indoor"); Set(candidate, "origin", "QA_HOME_" + i);
                Set(candidate, "x", position.x); Set(candidate, "y", position.y); Set(candidate, "z", position.z);
                candidates.SetValue(candidate, i);
            }
            var plan = (AarisCompoundLootPlan)Activator.CreateInstance(typeof(AarisCompoundLootPlan),
                BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { candidates }, null);
            var fixture = new GameObject("Temporary bounded compound catalog", typeof(AarisWeaponLootWorld));
            fixture.transform.SetParent(root.transform, false);
            AarisWeaponLootWorld loot = fixture.GetComponent<AarisWeaponLootWorld>();
            loot.enabled = false;
            AarisWeaponLootWorld previousLoot = Get<AarisWeaponLootWorld>(director, "rivalLootWorld");
            float previousRadius = director.SafeZoneRadius;
            try
            {
                Set(loot, "<CompoundPlan>k__BackingField", plan);
                Set(director, "rivalLootWorld", loot);
                for (int tick = 0; tick < 16; tick++)
                {
                    Call(director, "RefreshCompoundRallyPoint");
                    report.maximumHomeProbes = Mathf.Max(report.maximumHomeProbes, director.LastPacingHomeProbeCount);
                    Check(director.LastPacingHomeProbeCount == 32, "COMPOUND_HOME_SLICE_BUDGET_CHANGED");
                }
                bool[] hasHome = Get<bool[]>(director, "compoundRallyHasHome");
                Vector3[] rally = Get<Vector3[]>(director, "compoundRallyPoints");
                var retained = (Vector3[])rally.Clone();
                for (int sector = 0; sector < 4; sector++)
                    Check(hasHome[sector] && Vector3.Distance(rally[sector], anchors[sector]) < 3f,
                        "COMPOUND_SEARCH_SKIPPED_LATE_HOME_SECTOR_" + sector);
                report.boundedHomeScanCompleted = true;
                // The next slice contains only unusable homes. Keep each
                // discovered compound rather than replacing it with an aim.
                for (int tick = 0; tick < 4; tick++) Call(director, "RefreshCompoundRallyPoint");
                for (int sector = 0; sector < 4; sector++)
                    Check(rally[sector] == retained[sector] && hasHome[sector],
                        "PARTIAL_SEARCH_DISCARDED_VALID_COMPOUND_" + sector);
                report.existingCompoundRetained = true;
                // A newly clamped fallback aim may now overlap another
                // sector's old home. Retention must obey the same home-choice
                // guard as a fresh scan; fallback aims are still allowed.
                for (int i = 116; i < candidates.Length; i++)
                {
                    object candidate = candidates.GetValue(i);
                    Vector3 position = i < 119 ? new Vector3(264f + i - 116, 0f, 0f) :
                        i < 122 ? new Vector3(i - 119, 0f, 50f) : new Vector3(-800f, 0f, -800f);
                    Set(candidate, "x", position.x); Set(candidate, "z", position.z);
                }
                plan = (AarisCompoundLootPlan)Activator.CreateInstance(typeof(AarisCompoundLootPlan),
                    BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { candidates }, null);
                Set(loot, "<CompoundPlan>k__BackingField", plan);
                director.ResetTacticalForNewMatch(); Set(director, "startedAt", Time.time);
                Set(director, "radius", 600f);
                for (int tick = 0; tick < 16; tick++) Call(director, "RefreshCompoundRallyPoint");
                Check(hasHome[0] && hasHome[1] &&
                    Vector3.Distance(rally[0], Vector3.right * 264f) < .01f &&
                    Vector3.Distance(rally[1], Vector3.forward * 50f) < .01f,
                    "ZONE_SHRINK_CONTROL_MUST_BEGIN_WITH_REAL_SEPARATED_HOMES");
                Set(director, "radius", 200f);
                Call(director, "RefreshCompoundRallyPoint");
                Check(!hasHome[0] && Vector3.Distance(rally[0], Vector3.right * 88f) < .01f,
                    "SHRUNK_SECTOR_MUST_FALL_BACK_WHEN_ITS_OLD_HOME_IS_UNSAFE");
                Call(director, "RefreshCompoundRallyPoint");
                Check(!hasHome[1] && Vector3.Distance(rally[1], Vector3.forward * 88f) < .01f,
                    "RETAINED_HOME_MUST_NOT_BYPASS_CURRENT_SECTOR_OVERLAP_GUARD");
                report.retainedHomeOverlapRejectedAfterZoneShrink = true;
            }
            finally
            {
                Set(director, "radius", previousRadius);
                Set(director, "rivalLootWorld", previousLoot);
                fixture.SetActive(false); Object.Destroy(fixture);
                director.ResetTacticalForNewMatch();
            }
        }

        private static void VerifyShortRangePressureArrival()
        {
            // A separate controlled actor tests the production pressure goal,
            // stationary Update branch, smooth turn and real native LOS. It is
            // removed before the nine-member route/roster acceptance begins.
            const int slot = 99;
            Array roster = Get<Array>(director, "rivals");
            Check(roster.GetValue(slot) == null && roster.GetValue(slot - 1) == null &&
                roster.GetValue(slot - 2) == null, "PRESSURE_CONTACT_FIXTURE_SLOT_OCCUPIED");
            var fixture = new GameObject("Temporary short-range pressure actor", typeof(AarisOfflineHealth));
            fixture.transform.SetParent(root.transform, false);
            fixture.transform.position = player.transform.position + Vector3.right * 130f;
            Component bot = fixture.AddComponent(Bot);
            Call(bot, "Initialize", director, fixture.GetComponent<AarisOfflineHealth>(),
                player.transform, player.GetComponent<AarisOfflineHealth>(), slot);
            ((Behaviour)bot).enabled = false;
            roster.SetValue(bot, slot);
            Set(director, "activeRivals", Get<int>(director, "activeRivals") + 1);
            Call(director, "TrackRivalPosition", slot, bot, fixture.transform.position);
            var marker = new GameObject("Temporary visible actor identity");
            marker.transform.SetParent(fixture.transform, false);
            Set(bot, "visualRoot", marker); Set(bot, "visualBuilt", true);
            Set(bot, "nextThink", float.MaxValue); Set(bot, "nextAttack", float.MaxValue);
            Set(bot, "nextLootAt", float.MaxValue); Set(bot, "nextSupplyLootAt", float.MaxValue);
            Set(bot, "nextVisualCheck", float.MaxValue); Set(bot, "nextCameraProbe", float.MaxValue);
            Set(bot, "lastCameraRelevant", true);
            Set(bot, "nextArchitecturalRouteAt", float.MaxValue);
            Set(bot, "nextArchitecturalSupportAt", float.MaxValue);
            Call(bot, "EnsurePhysicalReceiver"); Call(bot, "SetSimulationBody", false);
            try
            {
                foreach (string category in new[] { "Shotgun", "Pistol", "SMG" })
                {
                    director.ResetTacticalForNewMatch();
                    var gun = new AarisWeaponSpec { id = "QA_PRESSURE_" + category, category = category,
                        rangeMetres = 100f, magazineSize = 30, reserveAmmo = 60, damage = 1f, pellets = 1, rpm = 300 };
                    Set(bot, "carriedGun", gun); Set(bot, "carriedMagazine", 30); Set(bot, "carriedReserve", 60);
                    VerifyMovingToStoppedForecast(bot, slot, category);
                    director.ResetTacticalForNewMatch();
                    Vector3 here = player.transform.position;
                    Vector3 flank = here + Vector3.right * 130f;
                    Vector3 goal = (Vector3)Call(director, "PressureRoutePoint", slot, flank, here, true);
                    float range = (float)Bot.GetProperty("FireRange", Hidden).GetValue(bot);
                    Check(Vector3.Distance(goal, here) + 3f < range,
                        "FINAL_PRESSURE_GOAL_OUTSIDE_ACTUAL_WEAPON_RANGE_" + category);
                    Vector3 staging = (Vector3)Call(director, "PressureRoutePoint", slot, flank, here, false);
                    Check(Vector3.Distance(staging, here) >= 80f, "WIDE_PRESSURE_STAGE_COLLAPSED_" + category);
                    // Compare real goals for the same weapon and flank. These
                    // temporary aliases are removed before any actor tick.
                    roster.SetValue(bot, slot - 1); roster.SetValue(bot, slot - 2);
                    Vector3 second = (Vector3)Call(director, "PressureRoutePoint", slot - 1, flank, here, true);
                    Vector3 third = (Vector3)Call(director, "PressureRoutePoint", slot - 2, flank, here, true);
                    roster.SetValue(null, slot - 1); roster.SetValue(null, slot - 2);
                    Check(Vector3.Distance(goal, second) > 1f && Vector3.Distance(goal, third) > 1f &&
                        Vector3.Distance(second, third) > 1f, "FINAL_PRESSURE_FLANKS_COLLAPSED_" + category);
                    report.finalFlanksSeparated = true;
                    fixture.transform.position = goal;
                    fixture.transform.rotation = Quaternion.LookRotation(goal - here);
                    Set(bot, "horizontalVelocity", Vector3.zero); Set(bot, "facingYawVelocity", 0f);
                    Set(bot, "lastMovementTime", Time.time - .12f);
                    Get<byte[]>(director, "strategicKinds")[slot] = 1;
                    Get<byte[]>(director, "pressureApproachStages")[slot] = 1;
                    Get<float[]>(director, "strategicUntil")[slot] = Time.time + 30f;
                    Get<Vector3[]>(director, "strategicWaypoints")[slot] = goal;
                    Call(director, "TrackRivalPosition", slot, bot, goal);
                    Physics.SyncTransforms();
                    Check(!(bool)Call(bot, "HasPlayerSightForSelection"),
                        "PRESSURE_ARRIVAL_FIXTURE_DID_NOT_BEGIN_FACING_AWAY_" + category);
                    Vector3 beforeForward = fixture.transform.forward;
                    Call(bot, "TickRival", Time.time, here);
                    Check(fixture.transform.forward != beforeForward,
                        "STOPPED_PRESSURE_ACTOR_NEVER_TURNS_TOWARD_ROUTE_" + category);
                    // The full yaw helper is also exercised independently at
                    // 15/30/60/120 Hz in VerifyYaw; settle this native LOS probe.
                    for (int turn = 0; turn < 60; turn++)
                        Call(bot, "TurnTowardsTravel", here - fixture.transform.position, 1f / 30f);
                    Check((bool)Call(bot, "HasPlayerSightForSelection"),
                        "SHORT_RANGE_PRESSURE_ARRIVAL_CANNOT_ACQUIRE_PLAYER_" + category);
                    report.shortRangeArrivalTurns = true;
                    var wall = new GameObject("Temporary pressure arrival occluder", typeof(BoxCollider));
                    wall.transform.SetParent(root.transform, false);
                    wall.transform.position = (here + fixture.transform.position) * .5f + Vector3.up * 1.5f;
                    wall.transform.rotation = Quaternion.LookRotation(here - fixture.transform.position);
                    wall.GetComponent<BoxCollider>().size = new Vector3(8f, 4f, .5f);
                    Physics.SyncTransforms();
                    Check(!(bool)Call(bot, "HasPlayerSightForSelection"),
                        "PRESSURE_ARRIVAL_BYPASSED_NATIVE_COVER_" + category);
                    wall.SetActive(false); Object.Destroy(wall); Physics.SyncTransforms();
                    report.shortRangeCoverRespected = true;
                    report.shortRangeContactChecks++;
                }
                VerifyUnarmedPressureInterest(bot, slot);
                director.ResetTacticalForNewMatch();
                float first = Time.time + .1f;
                Call(director, "RecordPlayerEncounter", first);
                Check(director.PlayerEncounterCount == 1, "EARLY_FIRST_ENCOUNTER_NOT_COUNTED");
                report.firstEncounterCounted = true;
                Call(director, "RecordPlayerEncounter", first + .2f);
                Check(director.PlayerEncounterCount == 1, "CONTINUOUS_ENCOUNTER_OVERCOUNTED");
                Call(director, "RecordPlayerEncounter", first + 8.3f);
                Check(director.PlayerEncounterCount == 2, "NEW_ENCOUNTER_AFTER_QUIET_GAP_NOT_COUNTED");
                report.encounterCountDebounced = true;
            }
            finally
            {
                roster.SetValue(null, slot - 1); roster.SetValue(null, slot - 2);
                Call(director, "RemoveRival", bot);
                fixture.SetActive(false); Object.Destroy(fixture);
                director.ResetTacticalForNewMatch();
            }
        }

        private static void VerifyUnarmedPressureInterest(Component bot, int slot)
        {
            director.ResetTacticalForNewMatch();
            Set(bot, "carriedGun", null); Set(bot, "carriedMagazine", 0); Set(bot, "carriedReserve", 0);
            Vector3 savedPlayer = player.transform.position;
            bool playerBodyWasEnabled = playerBody.enabled;
            Vector3 flank = savedPlayer + Vector3.right * 100f;
            bot.transform.position = flank;
            Call(director, "TrackRivalPosition", slot, bot, flank);
            Physics.SyncTransforms();
            object[] arguments = { slot, flank, savedPlayer, true, Vector3.zero };
            Check((bool)Call(director, "TryPressureWaypoint", arguments),
                "UNARMED_FINAL_APPROACH_MUST_PASS_REAL_GROUND_ADMISSION");
            Vector3 goal = (Vector3)arguments[4];
            Check(Vector3.Distance(goal, savedPlayer) >= 8f &&
                Vector3.Distance(goal, savedPlayer) + 3f <= 12.01f,
                "UNARMED_APPROACH_MUST_FIT_12_METRE_INTEREST_WITH_ARRIVAL_TOLERANCE");
            float now = Time.time, deadline = now + 30f;
            Get<byte[]>(director, "strategicKinds")[slot] = 1;
            Get<byte[]>(director, "pressureApproachStages")[slot] = 1;
            Get<Vector3[]>(director, "strategicWaypoints")[slot] = goal;
            Get<float[]>(director, "strategicUntil")[slot] = deadline;
            Get<float[]>(director, "pressureRepathAt")[slot] = now + 3f;
            Vector3 beforePosition = bot.transform.position;
            Quaternion beforeRotation = bot.transform.rotation;
            try
            {
                playerBody.Move(Vector3.forward * 30f);
                Vector3 here = player.transform.position;
                float nominalSight = (float)Bot.GetProperty("SightRange", Hidden).GetValue(bot);
                Check(Vector3.Distance(goal, here) > 12f && Vector3.Distance(goal, here) < nominalSight,
                    "UNARMED_MOVING_REFERENCE_MUST_LEAVE_INTEREST_BUT_REMAIN_INSIDE_NOMINAL_SIGHT");
                Check((int)Call(director, "RefreshPressureApproaches", now + 3.1f, here, true) == 1,
                    "UNARMED_APPROACH_MUST_FOLLOW_12_METRE_PLAYER_INTEREST");
                Vector3 followed = Get<Vector3[]>(director, "strategicWaypoints")[slot];
                Check(Vector3.Distance(followed, here) + 3f <= 12.01f &&
                    Get<float[]>(director, "strategicUntil")[slot] == deadline &&
                    bot.transform.position == beforePosition && bot.transform.rotation == beforeRotation,
                    "UNARMED_REPATH_MUST_KEEP_ITS_LEASE_AND_NATIVE_ACTOR_POSE");
                report.unarmedApproachInsideInterest = true;
            }
            finally
            {
                playerBody.enabled = false;
                player.transform.position = savedPlayer;
                playerBody.enabled = playerBodyWasEnabled;
                Physics.SyncTransforms();
            }
        }

        private static void VerifyMovingToStoppedForecast(Component bot, int slot, string category)
        {
            Vector3 savedPlayer = player.transform.position;
            bool playerBodyWasEnabled = playerBody.enabled;
            Vector3 flank = savedPlayer + Vector3.right * 100f;
            bot.transform.position = flank;
            Call(director, "TrackRivalPosition", slot, bot, flank);
            Physics.SyncTransforms();
            Set(director, "pacingTravelDirection", Vector3.forward);
            Set(director, "pacingTravelSpeed", 5f);
            Vector3 movingGoal = (Vector3)Call(director, "PressureRoutePoint", slot, flank, savedPlayer, true);
            float range = (float)Bot.GetProperty("FireRange", Hidden).GetValue(bot);
            float sight = (float)Bot.GetProperty("SightRange", Hidden).GetValue(bot);
            Check(Vector3.Distance(movingGoal, savedPlayer) + 3f < range,
                "MOVING_FINAL_APPROACH_MUST_NOT_FORECAST_OUTSIDE_WEAPON_RANGE_" + category);
            Set(director, "pacingTravelSpeed", 0f);
            Check((Vector3)Call(director, "PressureRoutePoint", slot, flank, savedPlayer, true) == movingGoal,
                "STOPPING_MUST_NOT_CHANGE_A_NEW_FINAL_APPROACH_GOAL_" + category);
            Set(director, "pacingTravelSpeed", 5f);
            float now = Time.time, deadline = now + 30f;
            Get<byte[]>(director, "strategicKinds")[slot] = 1;
            Get<byte[]>(director, "pressureApproachStages")[slot] = 1;
            Get<Vector3[]>(director, "strategicWaypoints")[slot] = movingGoal;
            Get<float[]>(director, "strategicUntil")[slot] = deadline;
            Get<float[]>(director, "pressureRepathAt")[slot] = now + 3f;
            Vector3 beforePosition = bot.transform.position;
            Quaternion beforeRotation = bot.transform.rotation;
            try
            {
                // Move the real reference capsule, never the rival. The
                // controlled clock isolates strategic revalidation from normal
                // frame AI; the five-weapon mode separately measures real-time
                // travel, physical sight and actual player acquisition.
                playerBody.Move(Vector3.forward * 5f);
                Vector3 here = player.transform.position;
                Check(Vector3.Distance(here, savedPlayer) > 4.9f &&
                    Vector3.Distance(movingGoal, here) < sight,
                    "MOVING_FINAL_APPROACH_CONTROL_MUST_STAY_INSIDE_SIGHT_" + category);
                Check((int)Call(director, "RefreshPressureApproaches", now + 3.1f, here, true) == 0 &&
                    Get<Vector3[]>(director, "strategicWaypoints")[slot] == movingGoal,
                    "VALID_FINAL_GOAL_MUST_NOT_RETREAT_AFTER_REPATH_COOLDOWN_" + category);

                playerBody.Move(Vector3.forward * (sight + range + 20f));
                here = player.transform.position;
                Check(Vector3.Distance(movingGoal, here) > sight,
                    "MOVING_PLAYER_MUST_REALLY_LEAVE_OLD_FINAL_SIGHT_" + category);
                Check((int)Call(director, "RefreshPressureApproaches", now + 3.2f, here, true) == 1,
                    "OLD_FINAL_APPROACH_MUST_FOLLOW_PLAYER_AFTER_ACTUAL_SIGHT_EXIT_" + category);
                Vector3 followed = Get<Vector3[]>(director, "strategicWaypoints")[slot];
                Check(Vector3.Distance(followed, here) + 3f < range,
                    "REVALIDATED_MOVING_APPROACH_MUST_FIT_CURRENT_WEAPON_RANGE_" + category);
                Set(director, "pacingTravelSpeed", 0f);
                Check((int)Call(director, "RefreshPressureApproaches", now + 3.3f, here, true) == 0 &&
                    Get<Vector3[]>(director, "strategicWaypoints")[slot] == followed,
                    "STOPPED_PLAYER_MUST_NOT_LEAVE_A_FORECAST_CHASE_" + category);

                // A second real displacement makes the existing goal stale
                // while its new three-second cooldown is still in force.
                playerBody.Move(Vector3.forward * (sight + range + 20f));
                here = player.transform.position;
                Check(Vector3.Distance(followed, here) > sight,
                    "SECOND_REFERENCE_MOVE_MUST_REALLY_INVALIDATE_FINAL_GOAL_" + category);
                Check((int)Call(director, "RefreshPressureApproaches", now + 6.1f, here, true) == 0 &&
                    Get<Vector3[]>(director, "strategicWaypoints")[slot] == followed,
                    "STALE_FINAL_APPROACH_MUST_RESPECT_REPATH_COOLDOWN_" + category);
                Check((int)Call(director, "RefreshPressureApproaches", now + 6.3f, here, true) == 1,
                    "STOPPED_FINAL_APPROACH_MUST_REVALIDATE_AFTER_COOLDOWN_" + category);
                Vector3 settled = Get<Vector3[]>(director, "strategicWaypoints")[slot];
                Check(Vector3.Distance(settled, here) + 3f < range &&
                    Get<float[]>(director, "strategicUntil")[slot] == deadline &&
                    bot.transform.position == beforePosition && bot.transform.rotation == beforeRotation,
                    "FINAL_REVALIDATION_MUST_KEEP_LEASE_AND_NATIVE_ACTOR_POSE_" + category);
                Check((int)Call(director, "RefreshPressureApproaches", now + 9.4f, here, true) == 0 &&
                    Get<Vector3[]>(director, "strategicWaypoints")[slot] == settled,
                    "SETTLED_FINAL_APPROACH_MUST_NOT_CHASE_A_STATIONARY_PLAYER_" + category);
                report.movingToStoppedForecastChecks++;
            }
            finally
            {
                playerBody.enabled = false;
                player.transform.position = savedPlayer;
                playerBody.enabled = playerBodyWasEnabled;
                Physics.SyncTransforms();
            }
        }

        private static void BeginSecondWave(float elapsed)
        {
            Check(report.firstVisibleEncounterSeconds >= 0f && report.firstVisibleEncounterSeconds <= 40f,
                "NO_REAL_OPENING_ROUTE_ENCOUNTER_WITHIN40_SECONDS");
            Check(report.firstSightRangeSeconds >= 0f && report.firstSightRangeSeconds <= 40f,
                "OPENING_RIVALS_DID_NOT_ENTER_SIGHT_BAND_WITHIN40_SECONDS");
            for (int i = 0; i < 3; i++)
            {
                Check(CanSampleOriginalActor(i), "OPENING_ACTOR_MISSING_BEFORE_VERIFIED_DEATH");
                AarisOfflineHealth health = actors[i].GetComponent<AarisOfflineHealth>();
                health.ApplyDamage(10000f, player);
                Check(health.IsDead, "OPENING_COHORT_DEATH_NOT_ACCEPTED");
                ActorTrace trace = report.actors[i];
                trace.final = actors[i].transform.position;
                trace.deathObserved = true;
                trace.finalKind = Get<byte[]>(director, "strategicKinds")[RosterSlots[i]];
                var native = Get<CharacterController>(actors[i], "capsule");
                trace.finalNativeReceiver = native != null && native.enabled;
                var visual = Get<GameObject>(actors[i], "visualRoot");
                trace.finalVisualActive = visual != null && visual.activeInHierarchy;
                report.openingDeaths++;
            }
            Call(director, "RecordPlayerEncounter", Time.time);
            for (int i = 3; i < actors.Length; i++)
            {
                Set(actors[i], "coverUntil", 0f);
                Set(actors[i], "lastMovementTime", Time.time);
                Set(actors[i], "lastSimulationTime", Time.time);
                Set(actors[i], "nextFarSimulation", Time.time);
                ((Behaviour)actors[i]).enabled = true;
            }
            secondWaveStarted = elapsed;
            report.secondWaveStartedSeconds = elapsed;
            report.secondWaveUsesOriginalSurvivors = OriginalSurvivorsPreserved();
            Check(report.secondWaveUsesOriginalSurvivors, "SECOND_WAVE_CREATED_REPLACEMENT_RIVALS");
        }

        private static bool CanSampleOriginalActor(int index)
        {
            Component actor = actors[index];
            ActorTrace trace = report.actors[index];
            // Death presentation may deactivate or retire its original root
            // after the final trace. Keep that death evidence and never read a
            // destroyed Unity object while measuring the surviving cohort.
            if (index < 3 && trace.deathObserved)
            {
                if (actor == null || !actor.gameObject.activeInHierarchy)
                {
                    trace.retiredAfterDeath = true;
                    trace.finalNativeReceiver = trace.finalVisualActive = false;
                }
                return false;
            }
            Check(actor != null && actor.GetInstanceID() == trace.originalInstanceId,
                "ORIGINAL_RIVAL_IDENTITY_LOST_" + RosterSlots[index]);
            Check(actor.gameObject.activeInHierarchy && !actor.GetComponent<AarisOfflineHealth>().IsDead,
                "UNEXPECTED_SURVIVOR_DEATH_OR_RETIREMENT_" + RosterSlots[index]);
            return true;
        }

        private static bool OriginalSurvivorsPreserved()
        {
            if (Get<int>(director, "spawnedRivals") != RosterSlots.Length) return false;
            Array roster = Get<Array>(director, "rivals");
            for (int index = 3; index < actors.Length; index++)
            {
                Component actor = actors[index];
                if (actor == null || actor.GetInstanceID() != report.actors[index].originalInstanceId ||
                    (roster.GetValue(RosterSlots[index]) as Component) != actor ||
                    !actor.gameObject.activeInHierarchy || actor.GetComponent<AarisOfflineHealth>().IsDead)
                    return false;
            }
            return true;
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
            for (int slot = 0; slot < actors.Length; slot++)
                if (CanSampleOriginalActor(slot)) pacingPositions[slot] = actors[slot].transform.position;
            director.TickMatchPacing(Time.time);
            if (director.PacingTickCount != lastPacingTick)
            {
                int changes = 0;
                for (int slot = 0; slot < goals.Length; slot++) if (goals[slot] != previousOrders[slot]) changes++;
                report.maximumWaypointChanges = Mathf.Max(report.maximumWaypointChanges, changes);
                report.maximumCandidates = Mathf.Max(report.maximumCandidates, director.LastPacingCandidateCount);
                report.maximumHomeProbes = Mathf.Max(report.maximumHomeProbes, director.LastPacingHomeProbeCount);
                Check(changes <= 2 && director.LastPacingCandidateCount <= 8 &&
                    director.LastPacingHomeProbeCount <= 32, "PACING_FRAME_BUDGET_EXCEEDED");
                lastPacingTick = director.PacingTickCount;
            }
            for (int slot = 0; slot < actors.Length; slot++)
                if (CanSampleOriginalActor(slot))
                    Check(actors[slot].transform.position == pacingPositions[slot], "DIRECTOR_TELEPORTED_ROUTE_RIVAL");
            director.TickDormantRivals(Time.time);
            report.peakReservations = Mathf.Max(report.peakReservations, director.ActivePlayerBandReservations);
            Check(report.peakReservations <= 3, "PRESSURE_RESERVATION_CAP_EXCEEDED");
            float elapsed = Time.time - started;
            int observation = Mathf.Clamp(Mathf.FloorToInt(elapsed / 10f), 0, 9);
            report.playerPositions[observation] = player.transform.position;
            byte[] kinds = Get<byte[]>(director, "strategicKinds");
            for (int slot = 0; slot < actors.Length; slot++)
            {
                if (!CanSampleOriginalActor(slot)) continue;
                int rosterSlot = RosterSlots[slot];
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
                trace.final = at; trace.finalGoal = goals[rosterSlot]; trace.finalKind = kinds[rosterSlot];
                trace.positions[observation] = at; trace.goals[observation] = goals[rosterSlot];
                trace.kinds[observation] = kinds[rosterSlot]; trace.travelledMetres += step;
                trace.finalVirtual = Get<bool>(actors[slot], "virtualBody");
                var native = Get<CharacterController>(actors[slot], "capsule");
                trace.finalNativeReceiver = native != null && native.enabled;
                var visual = Get<GameObject>(actors[slot], "visualRoot");
                trace.finalVisualActive = visual != null && visual.activeInHierarchy;
                if (visible) trace.visibleFrames++;
                if (distance < trace.minimumPlayerDistance)
                { trace.minimumPlayerDistance = distance; trace.minimumDistanceAt = elapsed; }
                if (kinds[rosterSlot] == 1 && trace.firstPressureAt < 0f)
                { trace.firstPressureAt = elapsed; trace.firstPressureGoal = goals[rosterSlot]; }
                if (inView)
                {
                    trace.inViewportFrames++;
                    if (trace.firstInViewportAt < 0f) trace.firstInViewportAt = elapsed;
                }
                if (actors[slot].GetComponent<AarisOfflineHealth>().IsDead || !inView || distance > 180f) continue;
                Ray ray = new Ray(camera.transform.position, at + Vector3.up * 1.25f - camera.transform.position);
                if (!Physics.Raycast(ray, out RaycastHit hit, distance + 2f) || !hit.collider.transform.IsChildOf(actors[slot].transform)) continue;
                if (report.firstVisibleByActor[slot] < 0f) report.firstVisibleByActor[slot] = elapsed;
                if (slot < 3)
                {
                    if (report.firstVisibleEncounterSeconds < 0f) report.firstVisibleEncounterSeconds = elapsed;
                    if (distance <= 86f && report.firstSightRangeSeconds < 0f) report.firstSightRangeSeconds = elapsed;
                }
                else if (slot >= 6 && secondWaveStarted >= 0f)
                {
                    float secondElapsed = elapsed - secondWaveStarted;
                    if (report.secondVisibleEncounterSeconds < 0f) report.secondVisibleEncounterSeconds = secondElapsed;
                    if (distance <= 86f && report.secondSightRangeSeconds < 0f) report.secondSightRangeSeconds = secondElapsed;
                }
                if (distance <= 86f) Call(director, "RecordPlayerEncounter", Time.time);
            }
            report.frames++;
            if (secondWaveStarted < 0f)
            {
                if (elapsed >= 50f) BeginSecondWave(elapsed);
                return;
            }
            if (elapsed - secondWaveStarted < 45f) return;
            report.routeSeconds = elapsed; report.pacingTicks = director.PacingTickCount;
            report.originalRosterPreserved = report.openingDeaths == 3 && OriginalSurvivorsPreserved();
            Check(report.frames >= 60 && report.originalRosterPreserved, "ORIGINAL_ROSTER_OR_PLAY_FRAMES_CHANGED");
            Check(report.secondVisibleEncounterSeconds >= 0f && report.secondVisibleEncounterSeconds <= 40f,
                "NO_REAL_SECOND_WAVE_ENCOUNTER_WITHIN40_SECONDS");
            Check(report.secondSightRangeSeconds >= 0f && report.secondSightRangeSeconds <= 40f,
                "SECOND_WAVE_DID_NOT_ENTER_REAL_SIGHT_BAND_WITHIN40_SECONDS");
            Finish(true, "Opening and surviving second-wave rivals walked into the route; bounded productive reservations, real deaths, no director teleport or replacement spawn.");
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
