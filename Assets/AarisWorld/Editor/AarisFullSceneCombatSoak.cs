#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Linq.Expressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using CapturePhase = Aaris.MapReview.Editor.AarisCombatSoakFrameCapture.Phase;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Tests actual authored terrain and authored runtime spawn logic in Play Mode.
    /// Reports headless Editor timings; never claims Android FPS.
    /// Run ONLY in a dedicated batchmode session; no authored scene is saved.
    /// </summary>
    [InitializeOnLoad]
    public static class AarisFullSceneCombatSoak
    {
        private const string Scene = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        private const string Session = "AarisFullSceneCombatSoakV1";
        private const string SessionStart = Session + "Start", SessionFinish = Session + "Finish";
        private const string SessionExit = Session + "Exit", SessionDeadline = Session + "Deadline";
        private static bool runActive, startRequested, finishRequested;
        private static double runDeadline, failedDrainDeadline;
        private static int pendingExit, finishAfterFrame;
        private static readonly string DirectoryPath =
            Path.Combine(Path.GetTempPath(), "aaris-full-scene-combat-soak");
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private const int BaselineSamples = 200;
        private const int SpawnPollFrameInterval = 20;
        private static int nextSpawnPollFrame;
        private static double nextSetupProgressAt;
        private static AarisOfflineMatchEnd setupMatchEnd;
        private static AarisOfflineHealth spawnReserveHealth;
        private static FieldInfo spawnMaximumField, spawnCurrentField;
        private static float spawnOriginalMaximum, spawnOriginalCurrent;
        private static bool spawnReserveApplied;
        // Keep the usual CI smoke fast. Use AARIS_FULLSCENE_SOAK_SECONDS=180
        // to cross the first supply event and several diagnostics intervals.
        // Read once per Editor domain load, not per PlayMode frame.
        private static readonly float LoadedSecondsMinimum = ReadLoadedSecondsMinimum();
        private static readonly string RequestedHudMode =
            Environment.GetEnvironmentVariable("AARIS_FULLSCENE_HUD_MODE") ?? "detailed";
        private static bool CompactHud => RequestedHudMode == "compact";
        private static readonly int LoadedSamplesMinimum =
            Mathf.Max(200, Mathf.CeilToInt(LoadedSecondsMinimum * 48f));
        // The short run retains its original rig-retirement fixture. Endurance
        // runs also measure real outgoing player combat in the same Loaded
        // frames, with the production director and all raw counters intact.
        private static bool MeasurePlayerFire => LoadedSecondsMinimum > 5f;
        private const int MinimumPlayerShots = 12, MinimumPlayerHits = 8;
        private static AarisWeaponInventory loadedInventory;
        private static AarisEquippedGun loadedGun;
        private static AarisCombatFeedbackHUD loadedHud;
        private static Camera loadedCamera;
        private static Transform loadedCameraPose;
        private static GameObject loadedPlayerObject;
        private static Func<int> loadedNumberIndex, loadedNumberCount, loadedCrateExhaustions;
        private static Func<Text[]> loadedNumbers;
        private static Text[] preparedLoadedNumbers;
        private static AarisWeaponHUD playerWeaponHud;
        private static Func<RectTransform> playerMarker;
        private static Func<Image[]> playerMarkerStrokes;
        private static Func<float> playerMarkerUntil;
        private static RectTransform preparedPlayerMarker;
        private static Image[] preparedPlayerMarkerStrokes;
        private static Canvas playerWeaponCanvas, loadedTacticalCanvas;
        private static Func<Image> loadedHealthRing;
        private static Image preparedLoadedHealthRing;
        private static float previousObservedHealth;
        private static uint previousObservedDamageRevision;
        private static int playerMarkerEvents, playerMarkerFrames, compactHealthFrames, compactDamagedHealthFrames;
        private static System.Collections.IList loadedCrates;
        private static Func<object, GameObject> loadedCrateVisual;
        private static Func<object, Vector3> loadedCratePosition;
        private static HashSet<object> preparedLoadedCrates;
        private static HashSet<GameObject> preparedLoadedCrateVisuals;
        private static object[] measuredPlayerCrates;
        private static bool[] measuredPlayerCrateSeen;
        private static Vector3[] measuredPlayerCratePositions;
        private static int playerShotVersion, playerHitEvents, playerKillEvents, playerPopupEvents;
        private static int playerPooledCrateVisuals, playerFireAttempts, playerTargetCursor, playerCrateCursor;
        private static int loadedTarget = -1, playerLastShotFrame = -1;
        private static float playerNextShotAt, playerTargetReadyAt, playerTargetExpiresAt, playerFirstShotAt, playerLastShotAt;

        private static float ReadLoadedSecondsMinimum()
        {
            string value = Environment.GetEnvironmentVariable("AARIS_FULLSCENE_SOAK_SECONDS");
            if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture,
                    out float seconds) || float.IsNaN(seconds) || float.IsInfinity(seconds))
                return 1.30f;
            return Mathf.Clamp(seconds, 1.30f, 300f);
        }
        private static AarisOfflineBRDirector director;
        private static AarisOfflineDrop drop;
        private static AarisOfflineHealth health;
        private static AarisThirdPersonPlayer player;
        private static AarisCombatSoakFrameCapture capture;
        private static AarisCombatSoakAllocationScope controllerAllocationScope, rosterAllocationScope;
        private static Func<bool> prewarmComplete;
        private struct RivalObservation
        {
            internal Component actor;
            internal GameObject source;
            internal Transform pose;
            internal AarisOfflineHealth health;
            internal Func<bool> visible;
        }
        private static RivalObservation[] rivalObservations;
        private static Func<object, GameObject> rivalVisualRoot;
        private static Func<object, CharacterController> rivalCapsule;
        private static long rosterObservationGc, rosterObservationAllocations;
        private static Array rivals;
        private static int stage, lastFrame = -1, warmup, loadedFrames, damageEvents;
        private static int ignoredLoadedDamageEvents, incomingDamageFrame = -1;
        private static uint incomingDamageRevision;
        private static float incomingDamageAmount;
        private static GameObject incomingDamageSource;
        private static float sampleStarted, movementStarted, previousTimeScale, previousFixedDelta;
        private static bool hadRuntimeError;
        private static int peakSpawned, peakActive;
        private static Vector3[] movementOrigins;
        private static int peakCloseRigs, peakVisibleBodies, peakNearbyAlive, visualSampleFrames;
        private static Component rigRebuildTarget;
        private static int rigsBeforeTravel, originalRigRenderers;
        private static string errorFirst = "";
        static AarisFullSceneCombatSoak()
        {
            // SessionState persists across entering/exiting Play Mode. Read it
            // once per domain, not in the measured per-frame observer.
            runActive = SessionState.GetBool(Session, false);
            startRequested = SessionState.GetBool(SessionStart, false);
            finishRequested = SessionState.GetBool(SessionFinish, false);
            runDeadline = SessionState.GetFloat(SessionDeadline, float.MaxValue);
            EditorApplication.update += Tick;
            Application.logMessageReceived += RuntimeLog;
        }

        [MenuItem("Aaris/CI/Soak real scene with 100 spawned rivals")]
        public static void Run()
        {
            if (!Application.isBatchMode)
                throw new InvalidOperationException("CI_BATCHMODE_ONLY");
            if (EditorApplication.isPlayingOrWillChangePlaymode ||
                EditorApplication.isCompiling)
                throw new InvalidOperationException("EDITOR_BUSY");
            System.IO.Directory.CreateDirectory(DirectoryPath);
            File.WriteAllText(Path.Combine(DirectoryPath, "result.txt"),
                "UNITY " + Application.unityVersion +
                "\nSCENE " + Scene +
                "\nTARGET_LOADED_SECONDS=" + LoadedSecondsMinimum.ToString("F2", CultureInfo.InvariantCulture) +
                "\nTARGET_LOADED_MIN_FRAMES=" + LoadedSamplesMinimum +
                "\nLIMIT=Linux headless Editor only; not Android device FPS\n");
            RequireConfiguredHudMode();
            VerifySpawnPollControls();
            AarisCombatSoakCaptureQA.VerifyBufferContracts();
            Note("PASS bounded capture/history retention and warmed storage allocation checks");
            runActive = false; startRequested = true; finishRequested = false;
            // Retain the original timeout for normal CI. Long runs still
            // require 48 completed samples per requested second and use the
            // fixed-capacity recorder, including its overflow failure.
            runDeadline = EditorApplication.timeSinceStartup + 360f +
                2f * Mathf.Max(0f, LoadedSecondsMinimum - 60f);
            SessionState.SetBool(Session, runActive);
            SessionState.SetBool(SessionStart, startRequested);
            SessionState.SetBool(SessionFinish, finishRequested);
            SessionState.SetInt(SessionExit, 1);
            SessionState.SetFloat(SessionDeadline, (float)runDeadline);
            stage = 0;
            nextSpawnPollFrame = 0;
            nextSetupProgressAt = failedDrainDeadline = 0d;
            setupMatchEnd = null;
            spawnReserveHealth = null;
            spawnReserveApplied = false;
            peakSpawned = peakActive = 0;
            rigRebuildTarget = null;
            rigsBeforeTravel = originalRigRenderers = 0;
            peakCloseRigs = peakVisibleBodies = peakNearbyAlive = visualSampleFrames = 0;
            hadRuntimeError = false;
            errorFirst = "";
            rosterObservationGc = rosterObservationAllocations = 0;
            lastFrame = -1; warmup = loadedFrames = damageEvents = 0;
            ignoredLoadedDamageEvents = 0;
            incomingDamageFrame = -1; incomingDamageSource = null;
            playerShotVersion = playerHitEvents = playerKillEvents = playerPopupEvents = 0;
            playerMarkerEvents = playerMarkerFrames = compactHealthFrames = compactDamagedHealthFrames = 0;
            playerWeaponHud = null;
            previousObservedHealth = float.NaN;
            previousObservedDamageRevision = 0;
            playerPooledCrateVisuals = playerFireAttempts = playerTargetCursor = playerCrateCursor = 0;
            loadedTarget = playerLastShotFrame = -1;
            playerNextShotAt = playerTargetReadyAt = playerTargetExpiresAt = playerFirstShotAt = playerLastShotAt = 0f;
        }

        private static object Read(object instance, string field)
        {
            var member = instance.GetType().GetField(field, Private);
            if (member == null)
                throw new InvalidOperationException("MISSING_FIELD_" + field);
            return member.GetValue(instance);
        }
        private static void Note(string line) =>
            File.AppendAllText(Path.Combine(DirectoryPath, "result.txt"), line + "\n");

        private static void RequireConfiguredHudMode()
        {
            Type style = typeof(AarisCombatFeedbackHUD).Assembly.GetType("Aaris.MapReview.AarisMobileHudStyle", true);
            bool detailed = (bool)style.GetField("DetailedHud", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            string actual = detailed ? "detailed" : "compact";
            Note("HUD_MODE=" + RequestedHudMode + " RUNTIME=" + actual +
                " TACTICAL_QA_CONFIGURED=" + !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_DIR")) +
                " COMPACT_ENV=" + (Environment.GetEnvironmentVariable("AARIS_COMPACT_HUD_QA") ?? "unset"));
            if ((RequestedHudMode != "compact" && RequestedHudMode != "detailed") || RequestedHudMode != actual)
            {
                Note("RESULT=FAIL HUD_MODE_MISMATCH");
                throw new InvalidOperationException("HUD_MODE_MISMATCH requested=" + RequestedHudMode + " runtime=" + actual +
                    "; configure AARIS_FULLSCENE_HUD_MODE, AARIS_TACTICAL_QA_DIR and AARIS_COMPACT_HUD_QA before launching Unity");
            }
            Note(CompactHud
                ? "HUD_SCOPE=shipping compact HUD with pooled numbers, hit marker, HP bar, medkit ring and damage arcs"
                : "HUD_SCOPE=Editor diagnostic HUD: pooled floating labels, HP text/bar and directional arcs; separate from shipping compact capture");
        }

        private static void RuntimeLog(string message, string stack, LogType type)
        {
            if (!runActive) return;
            if (type != LogType.Exception && type != LogType.Error &&
                type != LogType.Assert) return;
            // Unity's background Search indexer is unrelated to gameplay.
            if (stack != null && stack.Contains("UnityEditor.Search.")) return;
            if (!hadRuntimeError)
            {
                hadRuntimeError = true;
                errorFirst = message.Split('\n')[0];
                Note("RUNTIME_ERROR " + errorFirst);
            }
        }

        private static void Tick()
        {
            if (finishRequested)
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                runActive = finishRequested = false;
                SessionState.SetBool(Session, false);
                SessionState.SetBool(SessionFinish, false);
                int code = SessionState.GetInt(SessionExit, 1);
                if (Application.isBatchMode) EditorApplication.Exit(code);
                return;
            }
            if (!runActive)
            {
                if (!startRequested ||
                    EditorApplication.isPlayingOrWillChangePlaymode ||
                    EditorApplication.isCompiling || EditorApplication.isUpdating) return;
                try
                {
                    startRequested = false; SessionState.SetBool(SessionStart, false);
                    for (int i = 0; i < SceneManager.sceneCount; i++)
                        if (SceneManager.GetSceneAt(i).isDirty)
                            throw new InvalidOperationException("UNSAVED_SCENE");
                    EditorSceneManager.OpenScene(Scene, OpenSceneMode.Single);
                    runActive = true; SessionState.SetBool(Session, true);
                    EditorApplication.isPlaying = true;
                }
                catch (Exception ex) { Fail(ex.GetType().Name + " " + ex.Message); }
                return;
            }
            if (stage != 6 && EditorApplication.timeSinceStartup > runDeadline)
            { Fail("TIMEOUT " + SetupState()); return; }
            // A failed paused match must still export its failure if no more
            // game frames arrive. Successful captures retain the full drain.
            if (stage == 6 && pendingExit != 0 &&
                EditorApplication.timeSinceStartup >= failedDrainDeadline)
            { FinishNow(); return; }
            if (!EditorApplication.isPlaying) return;
            int frame = Time.frameCount;
            if (frame == lastFrame || frame == 0) return;
            lastFrame = frame;
            AarisCombatSoakFrameCapture controllerCapture = capture;
            AarisCombatSoakAllocationScope controllerMeter = controllerAllocationScope;
            bool controllerStarted = false, finishAfterController = false;
            long playerFireTicks = -1, tryFireTicks = -1;
            long controllerStart = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                if (controllerMeter != null) { controllerMeter.Start(); controllerStarted = true; }
                if (capture != null && stage != 6) capture.AssertObserverHealthy();
                // Only the later resource-lifecycle fixture pauses the director.
                // Production Update/LateUpdate remain enabled throughout the
                // loaded combat measurement; never double-tick their queue.
                if ((stage == 4 || stage == 5) && director != null && !director.enabled)
                    director.TickDormantRivals(Time.time);
                if (stage == 0) { Setup(); return; }
                if (stage == 1) { PrewarmAndBaseline(); return; }
                if (stage == 2) { SpawnAll(); return; }
                if (stage == 3) { MoveToCombatAndMeasure(out playerFireTicks, out tryFireTicks); return; }
                if (stage == 4) { VerifyRigRetirement(); return; }
                if (stage == 5) { VerifyRigRebuild(); return; }
                if (stage == 6)
                {
                    if (capture != null) capture.CurrentPhase = CapturePhase.Drain;
                    if (frame >= finishAfterFrame) finishAfterController = true;
                    return;
                }
            }
            catch (Exception ex)
            {
                if (!controllerStarted && controllerMeter != null)
                {
                    controllerMeter.Abort();
                    controllerAllocationScope = null;
                }
                Fail(ex.GetType().Name + " " + ex.Message +
                    (ex.InnerException == null ? "" :
                        " => " + ex.InnerException.Message));
            }
            finally
            {
                if (controllerStarted)
                {
                    try
                    {
                        AarisCombatSoakAllocationScope.Measurement observed = controllerMeter.Stop();
                        if (controllerCapture != null)
                            controllerCapture.RecordController(frame,
                                controllerMeter.ByteCounterSupported ? observed.bytes : -1, observed.events,
                                System.Diagnostics.Stopwatch.GetTimestamp() - controllerStart, playerFireTicks, tryFireTicks);
                    }
                    catch (Exception ex)
                    {
                        controllerMeter.Abort();
                        controllerAllocationScope = null;
                        hadRuntimeError = true;
                        Fail("CONTROLLER_ALLOCATION_SCOPE_FAILED " + ex.Message);
                    }
                }
                // Export/Dispose can only happen after the active control
                // scope has stopped. A late failure therefore still selects
                // the failing process exit code and cannot follow a PASS file.
                if (finishAfterController) FinishNow();
                else if (finishRequested && controllerMeter != null)
                {
                    controllerMeter.Dispose();
                    controllerAllocationScope = null;
                }
            }
        }

        private static void Setup()
        {
            if (Time.frameCount < 6) return;
            player = Object.FindFirstObjectByType<AarisThirdPersonPlayer>();
            director = Object.FindFirstObjectByType<AarisOfflineBRDirector>();
            if (player == null || director == null || player.AimCamera == null) return;
            RequireConfiguredHudMode();
            // Wait for MonoBehaviour.Start to schedule the real async visual prewarm.
            drop = player.GetComponent<AarisOfflineDrop>();
            health = player.GetComponent<AarisOfflineHealth>();
            if (drop == null || health == null)
                throw new InvalidOperationException("SAVED_PLAYER_MISSING_DROP_OR_HEALTH");
            setupMatchEnd = player.GetComponent<AarisOfflineMatchEnd>();
            RequireSetupAlive();
            director.enabled = false;
            if (!drop.HasLanded)
            {
                // OnAction hands off from the aircraft; private Land uses the
                // same player renderer/capsule restoration path as real landing.
                drop.OnAction();
                var land = typeof(AarisOfflineDrop).GetMethod("Land", Private);
                if (land == null) throw new InvalidOperationException("LAND_METHOD_MISSING");
                land.Invoke(drop, null);
            }
            if (!drop.HasLanded) throw new InvalidOperationException("LAND_FAILED");
            previousTimeScale = Time.timeScale;
            previousFixedDelta = Time.fixedDeltaTime;
            prewarmComplete = FieldReader<bool>(director, "rivalVisualPrewarmComplete");
            AarisCombatFeedbackHUD hud = player.GetComponent<AarisCombatFeedbackHUD>();
            if (hud == null) throw new InvalidOperationException("CAPTURE_COMBAT_HUD_MISSING");
            Type gate = typeof(AarisOfflineBRDirector).Assembly.GetType(
                "Aaris.MapReview.AarisMobileStreamingFrameGate", true);
            capture = new AarisCombatSoakFrameCapture(
                StaticFieldReader<int>(gate, "timingFrame"),
                StaticFieldReader<int>(gate, "activity"),
                StaticFieldReader<int>(gate, "currentWorkMask"),
                FieldReader<int>(hud, "activeNumberCount"),
                () => director != null && director.isActiveAndEnabled);
            capture.CurrentPhase = CapturePhase.Prewarm;
            controllerAllocationScope = new AarisCombatSoakAllocationScope();
            rosterAllocationScope = new AarisCombatSoakAllocationScope();
            AarisCombatSoakAllocationScope.VerifyNestedControls(controllerAllocationScope, rosterAllocationScope);
            if (!rosterAllocationScope.ByteCounterSupported) rosterObservationGc = -1;
            health.Damaged += TrackDamage;
            health.DamageReceived += TrackDamageNotice;
            stage = 1;
            Note("PASS scene loaded, original player landed, director temporarily paused");
        }

        private static void PrewarmAndBaseline()
        {
            RequireSetupAlive();
            // Keep naturally scheduled async Resources prewarm; a disabled
            // MonoBehaviour still runs an already-started Coroutine in Unity.
            if (!prewarmComplete()) return;
            if (warmup++ < 40) return;
            capture.CurrentPhase = CapturePhase.Baseline;
            if (capture.Samples.CountIn(CapturePhase.Baseline) < BaselineSamples) return;
            capture.CurrentPhase = CapturePhase.Spawn;
            Note("PASS 0-bot prestart reference captured; director paused only for this reference");
            Note("COMPARISON_SCOPE=prestart reference versus production-enabled loaded combat; not a matched AI-only delta");
            BeginSpawnHealthReserve();
            nextSpawnPollFrame = Time.frameCount;
            nextSetupProgressAt = 0d;
            director.enabled = true;
            Time.timeScale = 8f;
            Time.fixedDeltaTime = previousFixedDelta * 8f;
            stage = 2;
        }

        private static string SetupState() =>
            "stage=" + stage + " frame=" + Time.frameCount +
            " spawned=" + peakSpawned + " active=" + peakActive +
            " health=" + (health == null ? "missing" :
                health.CurrentHealth.ToString("R", CultureInfo.InvariantCulture) + "/" +
                health.MaximumHealth.ToString("R", CultureInfo.InvariantCulture)) +
            " dead=" + (health != null && health.IsDead) +
            " matchFinished=" + (setupMatchEnd != null && setupMatchEnd.IsFinished) +
            " timeScale=" + Time.timeScale.ToString("R", CultureInfo.InvariantCulture);

        private static void RequireSetupAlive()
        {
            if (player == null || health == null || director == null ||
                health.gameObject != player.gameObject || setupMatchEnd == null ||
                setupMatchEnd.gameObject != player.gameObject ||
                (spawnReserveApplied && health != spawnReserveHealth))
                throw new InvalidOperationException("SETUP_ACTOR_IDENTITY_INVALID " + SetupState());
            if (health.IsDead || !(health.CurrentHealth > 0f) ||
                float.IsInfinity(health.CurrentHealth) || setupMatchEnd.IsFinished ||
                !(Time.timeScale > 0f) || float.IsInfinity(Time.timeScale))
                throw new InvalidOperationException("SETUP_PLAYER_OR_MATCH_STOPPED " + SetupState());
        }

        private static void BeginSpawnHealthReserve()
        {
            RequireSetupAlive();
            if (spawnReserveApplied)
                throw new InvalidOperationException("SPAWN_HEALTH_RESERVE_ALREADY_ACTIVE");
            spawnMaximumField = typeof(AarisOfflineHealth).GetField("maximumHealth", Private);
            spawnCurrentField = typeof(AarisOfflineHealth).GetField("current", Private);
            if (spawnMaximumField == null || spawnCurrentField == null)
                throw new InvalidOperationException("SPAWN_HEALTH_FIELDS_MISSING");
            spawnOriginalMaximum = health.MaximumHealth;
            spawnOriginalCurrent = health.CurrentHealth;
            if (!(spawnOriginalMaximum > 0f) || !(spawnOriginalCurrent > 0f) ||
                float.IsInfinity(spawnOriginalMaximum) || float.IsInfinity(spawnOriginalCurrent) ||
                spawnOriginalCurrent > spawnOriginalMaximum)
                throw new InvalidOperationException("SPAWN_ORIGINAL_HEALTH_INVALID " + SetupState());
            // This reserve is only for the accelerated setup. Real incoming
            // damage and death semantics are restored before ordinary warmup.
            spawnReserveHealth = health;
            spawnReserveApplied = true;
            spawnMaximumField.SetValue(health, Mathf.Max(100000f, spawnOriginalMaximum));
            health.RestoreHealth(100000f);
            Note("SPAWN_SETUP_HEALTH_RESERVE " + SetupState());
        }

        private static void RestoreSpawnHealth(bool requireLiveSetup)
        {
            if (!spawnReserveApplied) return;
            if (requireLiveSetup) RequireSetupAlive();
            if (spawnReserveHealth != null)
            {
                spawnMaximumField.SetValue(spawnReserveHealth, spawnOriginalMaximum);
                // Cleanup must never revive an already-dead component. The
                // ordinary success path requires an alive, identical player.
                if (!spawnReserveHealth.IsDead)
                    spawnCurrentField.SetValue(spawnReserveHealth, spawnOriginalCurrent);
            }
            spawnReserveApplied = false;
            if (requireLiveSetup)
            {
                if (health.MaximumHealth != spawnOriginalMaximum ||
                    health.CurrentHealth != spawnOriginalCurrent || health.IsDead)
                    throw new InvalidOperationException("SPAWN_HEALTH_NOT_RESTORED " + SetupState());
                // Existing incoming-damage/HUD controls below publish the
                // restored health through real hits/healing before warmup.
                Note("PASS spawn setup health restored before normal warmup " + SetupState());
            }
        }

        private static bool SpawnPollDue(int frame)
        {
            // EditorApplication.update need not observe every game frame.
            // An exact modulo can permanently miss all even multiples when
            // callbacks see only odd frames; elapsed admission cannot alias.
            if (frame < nextSpawnPollFrame) return false;
            nextSpawnPollFrame = frame + SpawnPollFrameInterval;
            return true;
        }

        private static void VerifySpawnPollControls()
        {
            int savedNext = nextSpawnPollFrame;
            try
            {
                nextSpawnPollFrame = 0;
                int admitted = 0, legacyModuloAdmissions = 0, previous = -20;
                for (int frame = 1; frame <= 101; frame += 2)
                {
                    if ((frame % SpawnPollFrameInterval) == 0) legacyModuloAdmissions++;
                    if (!SpawnPollDue(frame)) continue;
                    if (frame - previous < SpawnPollFrameInterval)
                        throw new InvalidOperationException("SPAWN_POLL_OVERSCHEDULED");
                    previous = frame;
                    admitted++;
                }
                if (legacyModuloAdmissions != 0 || admitted != 6)
                    throw new InvalidOperationException("SPAWN_POLL_ODD_FRAME_STARVATION");
                nextSpawnPollFrame = 0;
                if (!SpawnPollDue(3) || SpawnPollDue(22) || !SpawnPollDue(43) ||
                    SpawnPollDue(43) || !SpawnPollDue(103))
                    throw new InvalidOperationException("SPAWN_POLL_SKIPPED_OR_DUPLICATE_FRAME");
            }
            finally { nextSpawnPollFrame = savedNext; }
            Note("PASS spawn polling progresses on odd-only and skipped frames; modulo negative control starves");
        }

        // The authored terrain can rise/fall sharply over a few metres. The
        // six real rivals in this temporary QA encounter must remain above
        // actual ground instead of spawning underneath a nearby slope.
        // This only relocates Play Mode actors, never edits terrain assets.
        private static Vector3 OnTestTerrain(Vector3 worldPosition)
        {
            foreach (Terrain terrain in Terrain.activeTerrains)
            {
                if (terrain == null || terrain.terrainData == null) continue;
                Vector3 origin = terrain.transform.position;
                Vector3 size = terrain.terrainData.size;
                if (worldPosition.x < origin.x || worldPosition.z < origin.z ||
                    worldPosition.x > origin.x + size.x ||
                    worldPosition.z > origin.z + size.z) continue;
                worldPosition.y = origin.y + terrain.SampleHeight(worldPosition) + 0.20f;
                return worldPosition;
            }
            return worldPosition;
        }

        private static void SpawnAll()
        {
            RequireSetupAlive();
            if (!director.isActiveAndEnabled)
                throw new InvalidOperationException("SPAWN_PRODUCTION_DIRECTOR_DISABLED " + SetupState());
            if (!SpawnPollDue(Time.frameCount)) return;
            int spawned = (int)Read(director, "spawnedRivals");
            int active = (int)Read(director, "activeRivals");
            if (spawned > peakSpawned) peakSpawned = spawned;
            if (active > peakActive) peakActive = active;
            if (EditorApplication.timeSinceStartup >= nextSetupProgressAt)
            {
                nextSetupProgressAt = EditorApplication.timeSinceStartup + 5d;
                Note("SPAWN_PROGRESS " + SetupState() +
                    " planned_flights=" + Read(director, "plannedFlights"));
            }
            if (!(bool)Read(director, "spawnComplete")) return;
            rivals = (Array)Read(director, "rivals");
            Note("SPAWNED_REAL_SCENE=" + spawned + "/100" +
                " ACTIVE=" + active + " PLANNED_FLIGHTS=" + Read(director, "plannedFlights"));
            RestoreSpawnHealth(true);
            Time.timeScale = 1f;
            Time.fixedDeltaTime = previousFixedDelta;
            // Real model import happens naturally on the next visual update.
            // Move the player to the first valid spawn and 5 other genuine
            // rivals into nearby sight range. This is transient Play Mode only.
            Component first = null;
            for (int i = 0; i < rivals.Length; i++)
            {
                first = rivals.GetValue(i) as Component;
                if (first != null && IsAlive(first)) break;
            }
            if (first == null) throw new InvalidOperationException("NO_ALIVE_RIVAL");
            Vector3 center = first.transform.position;
            player.transform.position = OnTestTerrain(
                center + new Vector3(0f, 0f, -11f));
            int near = 0;
            for (int i = 0; i < rivals.Length && near < 6; i++)
            {
                var bot = rivals.GetValue(i) as Component;
                if (bot == null || !IsAlive(bot)) continue;
                if (near > 0)
                {
                    float angle = near * Mathf.PI * 2f / 6f;
                    bot.transform.position = OnTestTerrain(center +
                        new Vector3(Mathf.Sin(angle) * 8f, 0f,
                            Mathf.Cos(angle) * 8f));
                }
                // 12-42m AI vision requires its frontal cone. The runtime
                // originally spawns these six actors facing unrelated roads;
                // looking away at the only local player is not a combat QA.
                Vector3 facing = player.transform.position - bot.transform.position;
                facing.y = 0f;
                if (facing.sqrMagnitude > 0.01f)
                    bot.transform.rotation = Quaternion.LookRotation(facing);
                near++;
            }
            Physics.SyncTransforms();
            Note("NEARBY_ACTUAL_RIVALS=" + near);
            movementOrigins = new Vector3[rivals.Length];
            for (int i = 0; i < rivals.Length; i++)
                if (rivals.GetValue(i) is Component moving && moving != null)
                    movementOrigins[i] = moving.transform.position;
            movementStarted = Time.time;
            sampleStarted = -1f;
            CacheRivalObservations();
            VerifyIncomingDamageControls();
            if (MeasurePlayerFire) PrepareLoadedPlayerFire();
            capture.CurrentPhase = CapturePhase.LoadedWarmup;
            warmup = 0;
            stage = 3;
        }

        private static void MoveToCombatAndMeasure(out long playerFireTicks, out long tryFireTicks)
        {
            playerFireTicks = tryFireTicks = -1;
            if (spawnReserveApplied)
                throw new InvalidOperationException("SPAWN_HEALTH_RESERVE_LEAKED_INTO_PROFILE");
            if (health.IsDead)
                throw new InvalidOperationException("PLAYER_DIED_BEFORE_PROFILE");
            if (health.CurrentHealth < 130f) health.RestoreHealth(150f);
            if (!director.isActiveAndEnabled)
                throw new InvalidOperationException("LOADED_PRODUCTION_DIRECTOR_DISABLED");
            // Warm the same cached roster accessors before measuring. No
            // PropertyInfo.GetValue/boxing enters a measured observation.
            if (warmup++ <= 80)
            { if ((warmup % 20) == 0) TrackLoadedVisualPeaks(false); return; }
            if (sampleStarted < 0f)
            {
                // Only damage inside the measured Loaded window qualifies.
                // Airborne setup, accelerated spawning and warmup cannot
                // supply a combat pass through falling, environmental damage or earlier hits.
                damageEvents = ignoredLoadedDamageEvents = 0;
                incomingDamageFrame = -1; incomingDamageSource = null;
                sampleStarted = Time.time;
            }
            capture.CurrentPhase = CapturePhase.Loaded;
            loadedFrames = capture.Samples.CountIn(CapturePhase.Loaded);
            if (MeasurePlayerFire)
            {
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                TickLoadedPlayerFire(out tryFireTicks);
                playerFireTicks = System.Diagnostics.Stopwatch.GetTimestamp() - start;
            }
            // The 25-second endurance run legitimately ends with zero close
            // humanoids after rival-vs-rival kills and LOD retirement. Sample
            // genuine loaded rigs throughout combat, not only at its last frame.
            if ((Time.frameCount % 20) == 0) TrackLoadedVisualPeaks(true);
            // Native visual imports and 0.55 sec staggered checks must get
            // game-time to run, not just many ultra-fast Editor frames.
            if (Time.time - sampleStarted < LoadedSecondsMinimum ||
                loadedFrames < LoadedSamplesMinimum) return;
            // Formatting, screenshots and deterministic functional probes
            // are exported under their own phase, outside measured combat.
            capture.CurrentPhase = CapturePhase.Fixture;
            capture.AssertMeasurementIntegrity();
            if (rosterObservationAllocations != 0 || rosterObservationGc > 0)
                throw new InvalidOperationException("ROSTER_OBSERVER_ALLOCATED");
            if (MeasurePlayerFire) VerifyLoadedPlayerFire();
            Note("LOADED_DIRECTOR=production Update/LateUpdate enabled");
            Note("ROSTER_OBSERVER_GC_ALLOC_EVENTS=" + rosterObservationAllocations);
            Note("ROSTER_OBSERVER_GC_BYTES=" + ScopeBytes(rosterObservationGc));
            int humanoids = 0, far = 0, visible = 0;
            for (int i = 0; i < rivals.Length; i++)
            {
                var bot = rivals.GetValue(i) as Component;
                if (bot == null || !IsAlive(bot)) continue;
                if (HasVisibleBody(bot)) visible++;
                var close = (GameObject)Read(bot, "visualRoot");
                if (!ReferenceEquals(close, rivalVisualRoot(bot)) ||
                    (MeasurePlayerFire && !ReferenceEquals(Read(bot, "capsule"), rivalCapsule(bot))))
                    throw new InvalidOperationException("ROSTER_OBSERVER_FIELD_MISMATCH");
                var distant = (GameObject)Read(bot, "farVisualRoot");
                if (close != null && close.activeInHierarchy) humanoids++;
                if (distant != null && distant.activeInHierarchy) far++;
            }
            Note("RUNTIME_ALIVE=" + Read(director, "activeRivals") +
                " VISIBLE=" + visible + " CLOSE_RIGS=" + humanoids +
                " FAR_LODS=" + far + " PLAYER_DAMAGE_EVENTS=" + damageEvents);
            Note("BASELINE_MAIN_THREAD=" + Stats(CapturePhase.Baseline, false));
            Note("100_BOT_MAIN_THREAD=" + Stats(CapturePhase.Loaded, false));
            Note("BASELINE_GC=" + GcStats(CapturePhase.Baseline));
            Note("100_BOT_GC=" + GcStats(CapturePhase.Loaded));
            Note("BASELINE_FRAME=" + Stats(CapturePhase.Baseline, true));
            Note("100_BOT_FRAME=" + Stats(CapturePhase.Loaded, true));
            Note("LOADED_SECONDS=" + (Time.time - sampleStarted).ToString("F3"));
            Note("LOADED_PEAK_NEARBY_ALIVE=" + peakNearbyAlive +
                " PEAK_CLOSE_RIGS=" + peakCloseRigs +
                " PEAK_VISIBLE=" + peakVisibleBodies +
                " VISUAL_SAMPLES=" + visualSampleFrames);
            // Preserve measured incoming rival fire before the deterministic
            // overlay fixture below adds its own synthetic damage.
            int realEncounterDamageEvents = damageEvents;
            Note("LIVE_ENCOUNTER_PLAYER_DAMAGE_EVENTS=" + realEncounterDamageEvents);
            Note("INCOMING_DAMAGE_SCOPE=Loaded-only actual original-roster Bullet/Explosion HP loss; source/notice paired by frame and revision");
            Note("IGNORED_LOADED_DAMAGE_EVENTS=" + ignoredLoadedDamageEvents);
            int movers = 0;
            float fastest = 0f;
            for (int i = 0; i < rivals.Length; i++)
            {
                var bot = rivals.GetValue(i) as Component;
                if (bot == null || !IsAlive(bot)) continue;
                Vector3 travel = bot.transform.position - movementOrigins[i];
                travel.y = 0f;
                if (travel.sqrMagnitude > 1f) movers++;
                fastest = Mathf.Max(fastest, travel.magnitude / (Time.time - movementStarted));
            }
            Note($"RIVAL_TRAVEL_OVER_1M={movers} MAX_NET_METRES_PER_SECOND={fastest:F2}");
            if (movers == 0 || fastest > 6.2f)
                throw new InvalidOperationException("RIVAL_TRAVEL_OUT_OF_BOUNDS");
            ObserveActualWorldLootQueries();
            VerifyPatrolRecovery();
            VerifyScopedCombatHudOnRealActors();
            // A high-quality actor that is visible but never fights is not
            // an end-to-end combat smoke pass. At least one genuine player
            // HP-loss event must come through the authoritative receiver.
            bool pass = peakSpawned == 100 && (humanoids > 0 || peakCloseRigs > 0) &&
                (visible > 0 || peakVisibleBodies > 0) &&
                realEncounterDamageEvents > 0 && !hadRuntimeError;
            if (!pass)
            {
                Note("RESULT=FAIL expected_100_spawns_visible_rigs_and_incoming_damage");
                Complete(1);
                return;
            }
            // The ordinary short smoke separately checks distant rig retirement
            // and bit-for-bit humanoid reconstruction. During a long endurance
            // run those rigs can naturally retire before sampling ends, so do
            // not require a physically impossible long-lived retention fixture.
            if (LoadedSecondsMinimum > 5f)
            {
                Note("PASS sustained 100-bot combat, native scopes, HP, damage and earlier close rigs");
                Note("RIG_REBUILD_QA=run_default_short_soak_separately");
                Complete(0);
                return;
            }
            PrepareRigRetentionCheck();
        }

        private static void ObserveActualWorldLootQueries()
        {
            // Run after the Loaded capture closes. Reuse actual streamed floor
            // records and original living fighters; no generated pickups, actor
            // teleports, forced consumption or changes to their scheduled brain.
            if (capture == null || capture.CurrentPhase != CapturePhase.Fixture)
                throw new InvalidOperationException("LOOT_QUERY_PROBE_REQUIRES_FIXTURE_PHASE");
            AarisWeaponLootWorld world = Object.FindFirstObjectByType<AarisWeaponLootWorld>();
            if (world == null)
            { Note("ACTUAL_LOOT_QUERY_COVERAGE=not_observed reason=no_active_loot_world"); return; }
            var active = (System.Collections.Generic.List<AarisWeaponPickup>)Read(world, "active");
            var actors = new Transform[rivals.Length];
            int actorCount = 0;
            for (int i = 0; i < rivals.Length; i++)
                if (rivals.GetValue(i) is Component bot && bot != null && IsAlive(bot))
                    actors[actorCount++] = bot.transform;
            if (actorCount == 0 || active == null || active.Count == 0)
            {
                Note("ACTUAL_LOOT_QUERY_COVERAGE=not_observed reason=no_live_actors_or_floor_records actors=" +
                    actorCount + " active_records=" + (active != null ? active.Count : 0));
                return;
            }
            MethodInfo method = typeof(AarisWeaponLootWorld).GetMethod("FindScavengeTarget", Private);
            if (method == null) throw new InvalidOperationException("LOOT_QUERY_METHOD_MISSING");
            var query = (Func<Transform, AarisWeaponPickup>)Delegate.CreateDelegate(
                typeof(Func<Transform, AarisWeaponPickup>), world, method);
            AarisWeaponPickup[] records = active.ToArray();
            var states = new AarisWeaponState[records.Length];
            var consumed = new bool[records.Length];
            for (int i = 0; i < records.Length; i++)
                if (records[i] != null) { states[i] = records[i].State; consumed[i] = records[i].IsConsumed; }
            const int WarmPasses = 16, MeasuredPasses = 64;
            const double MaximumProbeSeconds = 5d;
            long warmStart = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int pass = 0; pass < WarmPasses; pass++)
            {
                for (int i = 0; i < actorCount; i++) query(actors[i]);
                if ((System.Diagnostics.Stopwatch.GetTimestamp() - warmStart) /
                    (double)System.Diagnostics.Stopwatch.Frequency > MaximumProbeSeconds)
                    throw new TimeoutException("ACTUAL_LOOT_QUERY_WARMUP_BUDGET_EXCEEDED");
            }
            int calls = 0, found = 0, completedPasses = 0;
            long longestBatch = 0;
            bool budgetReached = false;
            AarisCombatSoakAllocationScope.Measurement measured;
            double milliseconds;
            bool bytesSupported;
            using (var allocations = new AarisCombatSoakAllocationScope())
            {
                // The constructor requires a known allocating positive control
                // and a quiet control. CLR byte counts are optional on Mono.
                bytesSupported = allocations.ByteCounterSupported;
                allocations.Start();
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                for (int pass = 0; pass < MeasuredPasses; pass++)
                {
                    long batchStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                    for (int i = 0; i < actorCount; i++)
                    {
                        if (!ReferenceEquals(query(actors[i]), null)) found++;
                        calls++;
                    }
                    completedPasses++;
                    long ended = System.Diagnostics.Stopwatch.GetTimestamp();
                    longestBatch = Math.Max(longestBatch, ended - batchStarted);
                    if ((ended - started) / (double)System.Diagnostics.Stopwatch.Frequency > MaximumProbeSeconds)
                    { budgetReached = true; break; }
                }
                milliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - started) *
                    (1000d / System.Diagnostics.Stopwatch.Frequency);
                measured = allocations.Stop();
            }
            if (active.Count != records.Length) throw new InvalidOperationException("LOOT_QUERY_MUTATED_ACTIVE_RECORDS");
            for (int i = 0; i < records.Length; i++)
                if (!ReferenceEquals(active[i], records[i]) || records[i] != null &&
                    (!ReferenceEquals(records[i].State, states[i]) || records[i].IsConsumed != consumed[i]))
                    throw new InvalidOperationException("LOOT_QUERY_MUTATED_FLOOR_STATE");
            Note("ACTUAL_LOOT_QUERY_SCOPE=nonmutating production FindScavengeTarget on saved-world live records; " +
                "Fixture phase only; synchronous warmed query CPU, not scheduler cadence, pickup transfer cost or phone FPS");
            Note("ACTUAL_LOOT_QUERY_COVERAGE=" + (found > 0 ? "observed_reachable_targets" : "not_observed") +
                " actors=" + actorCount + " active_records=" + records.Length + " calls=" + calls +
                " target_returns=" + found + " passes=" + completedPasses + " budget_reached=" + budgetReached);
            Note("ACTUAL_LOOT_QUERY_CONTROL=native_GC.Alloc_allocating_positive_and_quiet_controls_passed");
            Note("ACTUAL_LOOT_QUERY_GC_ALLOC_EVENTS=" + measured.events + " MANAGED_BYTES=" +
                ScopeBytes(bytesSupported ? measured.bytes : -1));
            Note("ACTUAL_LOOT_QUERY_CPU_TOTAL_MS=" + milliseconds.ToString("F4", CultureInfo.InvariantCulture) +
                " MEAN_QUERY_US=" + (milliseconds * 1000d / calls).ToString("F4", CultureInfo.InvariantCulture) +
                " MAX_ROSTER_BATCH_MS=" + (longestBatch * (1000d / System.Diagnostics.Stopwatch.Frequency)).ToString("F4", CultureInfo.InvariantCulture));
        }

        private static Func<T> FieldReader<T>(object target, string name)
        {
            FieldInfo field = target.GetType().GetField(name, Private);
            if (field == null) throw new InvalidOperationException("MISSING_CAPTURE_FIELD_" + name);
            Expression body = Expression.Field(Expression.Constant(target, target.GetType()), field);
            if (body.Type != typeof(T)) body = Expression.Convert(body, typeof(T));
            return Expression.Lambda<Func<T>>(body).Compile();
        }

        private static Func<T> StaticFieldReader<T>(Type type, string name)
        {
            FieldInfo field = type.GetField(name, BindingFlags.Static | BindingFlags.NonPublic);
            if (field == null) throw new InvalidOperationException("MISSING_CAPTURE_FIELD_" + name);
            Expression body = Expression.Field(null, field);
            if (body.Type != typeof(T)) body = Expression.Convert(body, typeof(T));
            return Expression.Lambda<Func<T>>(body).Compile();
        }

        private static void CacheRivalObservations()
        {
            // Compile once for the typed roster. Read the current rig from each actor as LOD changes.
            Type type = rivals.GetType().GetElementType();
            rivalVisualRoot = ObjectFieldReader<GameObject>(type, "visualRoot");
            rivalCapsule = MeasurePlayerFire ? ObjectFieldReader<CharacterController>(type, "capsule") : null;
            MethodInfo visible = type.GetProperty("HasVisibleBody", Private)?.GetGetMethod(true);
            rivalObservations = new RivalObservation[rivals.Length];
            for (int i = 0; i < rivals.Length; i++)
            {
                Component bot = rivals.GetValue(i) as Component;
                if (bot == null) continue;
                AarisOfflineHealth hp = bot.GetComponent<AarisOfflineHealth>();
                if (visible == null || hp == null)
                    throw new InvalidOperationException("CAPTURE_RIVAL_ACCESSOR_MISSING");
                rivalObservations[i] = new RivalObservation {
                    actor = bot, source = bot.gameObject, pose = bot.transform, health = hp,
                    visible = (Func<bool>)visible.CreateDelegate(typeof(Func<bool>), bot)
                };
            }
        }

        private static Func<object, T> ObjectFieldReader<T>(Type type, string name)
        {
            FieldInfo field = type.GetField(name, Private | BindingFlags.Public);
            if (field == null) throw new InvalidOperationException("MISSING_PLAYER_FIRE_FIELD_" + name);
            ParameterExpression value = Expression.Parameter(typeof(object), "value");
            Expression body = Expression.Field(Expression.Convert(value, type), field);
            if (body.Type != typeof(T)) body = Expression.Convert(body, typeof(T));
            return Expression.Lambda<Func<object, T>>(body, value).Compile();
        }

        private static void PrepareLoadedPlayerFire()
        {
            loadedInventory = player.GetComponent<AarisWeaponInventory>();
            loadedHud = player.GetComponent<AarisCombatFeedbackHUD>();
            loadedCamera = player.AimCamera;
            loadedPlayerObject = player.gameObject;
            if (loadedInventory == null || loadedHud == null || loadedCamera == null)
                throw new InvalidOperationException("LOADED_PLAYER_FIRE_COMPONENTS_MISSING");
            AarisWeaponSpec spec = AarisWeaponCatalog.Get("SMG");
            if (spec == null || spec.pellets != 1 ||
                !loadedInventory.TryPickup(new AarisWeaponState(spec, 0x51A7u), out _) ||
                !loadedInventory.HasGun)
                throw new InvalidOperationException("LOADED_REAL_SMG_EQUIP_FAILED");
            loadedGun = loadedInventory.Current;
            if (!loadedInventory.Aiming) loadedInventory.ToggleAim();
            loadedCameraPose = loadedCamera.transform;
            loadedNumberIndex = FieldReader<int>(loadedHud, "numberIndex");
            loadedNumberCount = FieldReader<int>(loadedHud, "activeNumberCount");
            loadedNumbers = FieldReader<Text[]>(loadedHud, "numbers");
            preparedLoadedNumbers = (Text[])loadedNumbers().Clone();
            if (preparedLoadedNumbers.Length != 16)
                throw new InvalidOperationException("LOADED_DAMAGE_POOL_CAPACITY_CHANGED");
            loadedNumberIndex(); loadedNumberCount(); loadedNumbers();
            PreparePlayerHitMarker(loadedInventory);
            if (CompactHud)
            {
                var tactical = player.GetComponent<AarisOfflineTacticalHUD>();
                if (tactical == null) throw new InvalidOperationException("LOADED_COMPACT_TACTICAL_HUD_MISSING");
                loadedHealthRing = FieldReader<Image>(tactical, "healthRing");
                preparedLoadedHealthRing = loadedHealthRing();
                loadedTacticalCanvas = (Canvas)Read(tactical, "canvas");
                if (preparedLoadedHealthRing == null || loadedTacticalCanvas == null ||
                    !preparedLoadedHealthRing.transform.IsChildOf((RectTransform)Read(tactical, "medkitButton")) ||
                    preparedLoadedHealthRing.raycastTarget)
                    throw new InvalidOperationException("LOADED_COMPACT_HEALTH_RING_MISSING_OR_BLOCKS_TOUCH");
            }

            AarisDeathCrateWorld crates = Object.FindFirstObjectByType<AarisDeathCrateWorld>();
            if (crates == null) throw new InvalidOperationException("LOADED_DEATH_CRATE_WORLD_MISSING");
            loadedCrates = (System.Collections.IList)Read(crates, "drops");
            Type recordType = typeof(AarisDeathCrateWorld).GetNestedType("Drop", BindingFlags.NonPublic);
            loadedCrateVisual = ObjectFieldReader<GameObject>(recordType, "visual");
            loadedCratePosition = ObjectFieldReader<Vector3>(recordType, "position");
            MethodInfo exhaustions = typeof(AarisDeathCrateWorld).GetProperty("PoolExhaustions", Private)?.GetGetMethod(true);
            if (exhaustions == null) throw new InvalidOperationException("LOADED_CRATE_POOL_COUNTER_MISSING");
            loadedCrateExhaustions = (Func<int>)exhaustions.CreateDelegate(typeof(Func<int>), crates);
            preparedLoadedCrates = new HashSet<object>();
            preparedLoadedCrateVisuals = new HashSet<GameObject>();
            foreach (object record in (System.Collections.IEnumerable)Read(crates, "unusedDrops"))
            {
                preparedLoadedCrates.Add(record);
                loadedCrateVisual(record); loadedCratePosition(record);
            }
            foreach (GameObject visual in (System.Collections.IEnumerable)Read(crates, "unusedVisuals"))
                preparedLoadedCrateVisuals.Add(visual);
            foreach (object record in loadedCrates)
            {
                preparedLoadedCrates.Add(record);
                GameObject visual = loadedCrateVisual(record);
                if (visual != null) preparedLoadedCrateVisuals.Add(visual);
                loadedCratePosition(record);
            }
            if (preparedLoadedCrates.Count != 102 || preparedLoadedCrateVisuals.Count != 16 ||
                loadedCrateExhaustions() != 0)
                throw new InvalidOperationException("LOADED_DEATH_POOLS_NOT_PREWARMED");
            measuredPlayerCrates = new object[100];
            measuredPlayerCrateSeen = new bool[100];
            measuredPlayerCratePositions = new Vector3[100];
            for (int i = 0; i < rivalObservations.Length; i++)
            {
                RivalObservation rival = rivalObservations[i];
                if (rival.health == null) continue;
                rival.health.Damaged += TrackPlayerOutgoingDamage;
                rival.health.Died += TrackPlayerOutgoingDeath;
                rivalCapsule(rival.actor);
            }
            Note("PLAYER_FIRE_SETUP=real SMG equipped before 80-frame warmup; original rivals, health, muzzle/camera rays, HUD and crate pools");
            Note("PLAYER_FIRE_SCOPE=spaced player fire inside unchanged production-enabled Loaded; no target healing, damage injection or measured relocation");
        }

        private static void TickLoadedPlayerFire(out long tryFireTicks)
        {
            tryFireTicks = -1;
            float now = Time.time;
            ObserveLoadedHud();
            // Keep every delayed UI/casing/crate frame in Loaded, including
            // at least 0.9s after the last possible accepted round.
            bool mayFire = now - sampleStarted < LoadedSecondsMinimum - .9f;
            if (loadedInventory.Current != loadedGun || !loadedInventory.HasGun)
                throw new InvalidOperationException("LOADED_MEASURED_GUN_CHANGED");
            ObservePlayerCrates();
            if (!mayFire) return;
            if (loadedTarget >= 0)
            {
                RivalObservation current = rivalObservations[loadedTarget];
                if (current.actor == null || current.health.IsDead || now > playerTargetExpiresAt ||
                    (current.pose.position - player.transform.position).sqrMagnitude > 65f * 65f)
                    loadedTarget = -1;
            }
            if (loadedTarget < 0)
            {
                // A fixed eight-slot scan cannot concentrate 100 lookups in a
                // shot frame. Native AI continues to move/fight every rival.
                for (int examined = 0; examined < 8; examined++)
                {
                    int slot = playerTargetCursor++ % rivalObservations.Length;
                    RivalObservation candidate = rivalObservations[slot];
                    if (candidate.actor == null || candidate.health.IsDead ||
                        (candidate.pose.position - player.transform.position).sqrMagnitude > 65f * 65f)
                        continue;
                    CharacterController body = rivalCapsule(candidate.actor);
                    if (body == null || !body.enabled) continue;
                    loadedTarget = slot;
                    playerTargetReadyAt = now + .25f;
                    // At four rounds per second the old two-second switch
                    // never finished a full-health opponent. Track long enough
                    // for one real magazine, still dropping lost/dead targets.
                    playerTargetExpiresAt = now + 6f;
                    break;
                }
            }
            if (loadedTarget < 0) return;
            RivalObservation target = rivalObservations[loadedTarget];
            CharacterController capsule = rivalCapsule(target.actor);
            if (capsule == null || !capsule.enabled) { loadedTarget = -1; return; }
            // Aim the existing camera only; real native muzzle obstruction,
            // streamed cover, spread, ammo and authoritative HP decide success.
            Vector3 aim = capsule.transform.TransformPoint(capsule.center);
            loadedCameraPose.LookAt(aim);
            if (now < playerTargetReadyAt || now < playerNextShotAt ||
                !target.visible() || loadedGun.Reloading) return;
            // Stay below the stock automatic rate and keep several frames
            // between measured rounds for hit, HUD and crate observations.
            playerNextShotAt = now + .15f;
            int ammo = loadedGun.Magazine, hits = playerHitEvents;
            int popup = loadedNumberIndex();
            float markerBefore = playerMarkerUntil();
            playerFireAttempts++;
            // Time every production attempt, including empty magazines. Only
            // confirmed discharges below may mark the shot event.
            long tintCount = AarisGlooWallHealth.DamageTintCount;
            long tintTicks = AarisGlooWallHealth.DamageTintTicks;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            bool accepted = loadedGun.TryFire(loadedCamera, loadedPlayerObject);
            tryFireTicks = System.Diagnostics.Stopwatch.GetTimestamp() - started;
            if (!accepted) return;
            if (loadedGun.Magazine != ammo - 1 || Time.frameCount == playerLastShotFrame)
                throw new InvalidOperationException("LOADED_ACCEPTED_SHOT_AMMO_OR_SPACING_INVALID");
            // This version advances only after the production accepted-shot
            // return AND its real cartridge decrement, never from an attempt.
            playerShotVersion++;
            playerLastShotFrame = Time.frameCount;
            if (playerShotVersion == 1) playerFirstShotAt = now;
            playerLastShotAt = now;
            capture.RecordAcceptedPlayerShot(Time.frameCount, playerShotVersion,
                AarisGlooWallHealth.DamageTintCount - tintCount,
                AarisGlooWallHealth.DamageTintTicks - tintTicks);
            if (playerHitEvents > hits)
            {
                VerifyPlayerHitMarker(markerBefore, "LOADED");
                playerMarkerEvents++;
                Text[] currentNumbers = loadedNumbers();
                if (loadedNumberIndex() == popup || loadedNumberCount() <= 0 ||
                    !ReferenceEquals(currentNumbers[popup], preparedLoadedNumbers[popup]) ||
                    !currentNumbers[popup].gameObject.activeInHierarchy || currentNumbers[popup].raycastTarget)
                    throw new InvalidOperationException("LOADED_REAL_HIT_DID_NOT_REUSE_ACTIVE_DAMAGE_LABEL");
                playerPopupEvents++;
                // A productive SMG engagement can take longer than 2s against
                // actual 200-HP/armored rivals. Only genuine HP loss renews it.
                playerTargetExpiresAt = now + 2f;
            }
            else
            {
                // Cover/misses remain in the raw profile. Select another
                // original rival instead of awarding damage through cover.
                loadedTarget = -1;
            }
        }

        private static void PreparePlayerHitMarker(AarisWeaponInventory inventory)
        {
            if (playerWeaponHud != null) return;
            playerWeaponHud = Object.FindFirstObjectByType<AarisWeaponHUD>();
            if (playerWeaponHud == null || !ReferenceEquals(Read(playerWeaponHud, "inventory"), inventory))
                throw new InvalidOperationException("PLAYER_HIT_MARKER_OWNER_MISSING");
            playerMarker = FieldReader<RectTransform>(playerWeaponHud, "hitMarker");
            playerMarkerStrokes = FieldReader<Image[]>(playerWeaponHud, "hitMarkerStrokes");
            playerMarkerUntil = FieldReader<float>(playerWeaponHud, "hitMarkerUntil");
            preparedPlayerMarker = playerMarker();
            preparedPlayerMarkerStrokes = (Image[])playerMarkerStrokes().Clone();
            playerWeaponCanvas = (Canvas)Read(playerWeaponHud, "canvas");
            if (preparedPlayerMarker == null || preparedPlayerMarkerStrokes.Length != 2 || playerWeaponCanvas == null)
                throw new InvalidOperationException("PLAYER_HIT_MARKER_POOL_MISSING");
            playerMarkerUntil();
        }

        private static void VerifyPlayerHitMarker(float before, string context)
        {
            RectTransform marker = playerMarker();
            Image[] strokes = playerMarkerStrokes();
            float until = playerMarkerUntil(), remaining = until - Time.unscaledTime;
            if (!ReferenceEquals(marker, preparedPlayerMarker) || !marker.gameObject.activeInHierarchy ||
                !playerWeaponCanvas.enabled || until <= before || remaining < .129f || remaining > .211f ||
                strokes.Length != preparedPlayerMarkerStrokes.Length)
                throw new InvalidOperationException("REAL_HIT_MARKER_REUSE_OR_DEADLINE_" + context);
            for (int i = 0; i < strokes.Length; i++)
                if (!ReferenceEquals(strokes[i], preparedPlayerMarkerStrokes[i]) || strokes[i] == null ||
                    !strokes[i].gameObject.activeInHierarchy || strokes[i].color.a <= 0f || strokes[i].raycastTarget)
                    throw new InvalidOperationException("REAL_HIT_MARKER_STROKE_" + context);
        }

        private static void ObserveLoadedHud()
        {
            if (playerMarkerUntil() > Time.unscaledTime && preparedPlayerMarker.gameObject.activeInHierarchy)
                playerMarkerFrames++;
            if (!CompactHud) return;
            Image ring = loadedHealthRing();
            if (!ReferenceEquals(ring, preparedLoadedHealthRing) || !ring.gameObject.activeInHierarchy ||
                !loadedTacticalCanvas.enabled || ring.raycastTarget)
                throw new InvalidOperationException("LOADED_COMPACT_HEALTH_RING_LOST");
            float hp = health.CurrentHealth;
            uint revision = health.DamageRevision;
            // The QA can restore HP and real rivals can hit after the HUD's
            // Update. Require exact display once a complete stable frame has
            // elapsed; do not assume the medkit ring updates inside damage.
            if (hp == previousObservedHealth && revision == previousObservedDamageRevision)
            {
                float expected = Mathf.Round(Mathf.Clamp01(hp / Mathf.Max(1f, health.MaximumHealth)) * 50f) / 50f;
                if (Mathf.Abs(ring.fillAmount - expected) > .001f)
                    throw new InvalidOperationException("LOADED_COMPACT_HEALTH_RING_STALE");
                compactHealthFrames++;
                if (expected < 1f) compactDamagedHealthFrames++;
            }
            previousObservedHealth = hp;
            previousObservedDamageRevision = revision;
        }

        private static void TrackPlayerOutgoingDamage(AarisOfflineHealth receiver, float amount, GameObject source)
        {
            if (capture != null && capture.CurrentPhase == CapturePhase.Loaded &&
                source == loadedPlayerObject && amount > 0f) playerHitEvents++;
        }

        private static void TrackPlayerOutgoingDeath(AarisOfflineHealth receiver)
        {
            if (capture == null || capture.CurrentPhase != CapturePhase.Loaded ||
                receiver.KillingAttacker != loadedPlayerObject) return;
            if (playerKillEvents >= measuredPlayerCrates.Length || loadedCrates.Count == 0)
                throw new InvalidOperationException("LOADED_PLAYER_DEATH_EVIDENCE_OVERFLOW_OR_MISSING_LOOT");
            object record = loadedCrates[loadedCrates.Count - 1];
            Vector3 offset = loadedCratePosition(record) - receiver.transform.position;
            offset.y = 0f;
            if (!preparedLoadedCrates.Contains(record) || offset.sqrMagnitude > .01f ||
                loadedCrateExhaustions() != 0)
                throw new InvalidOperationException("LOADED_PLAYER_KILL_DID_NOT_USE_OWN_PREWARMED_LOOT_RECORD");
            measuredPlayerCratePositions[playerKillEvents] = loadedCratePosition(record);
            measuredPlayerCrates[playerKillEvents++] = record;
        }

        private static void ObservePlayerCrates()
        {
            if (playerKillEvents == 0) return;
            for (int visited = 0; visited < Mathf.Min(4, playerKillEvents); visited++)
            {
                int slot = playerCrateCursor++ % playerKillEvents;
                if (measuredPlayerCrateSeen[slot]) continue;
                if ((loadedCratePosition(measuredPlayerCrates[slot]) - measuredPlayerCratePositions[slot]).sqrMagnitude > .01f)
                    throw new InvalidOperationException("LOADED_PLAYER_LOOT_RECORD_RECYCLED_BEFORE_VISUAL_EVIDENCE");
                GameObject visual = loadedCrateVisual(measuredPlayerCrates[slot]);
                if (visual == null || !visual.activeInHierarchy) continue;
                if (!preparedLoadedCrateVisuals.Contains(visual))
                    throw new InvalidOperationException("LOADED_PLAYER_CRATE_CREATED_UNPREWARMED_VISUAL");
                measuredPlayerCrateSeen[slot] = true;
                playerPooledCrateVisuals++;
            }
        }

        private static void VerifyLoadedPlayerFire()
        {
            int shots = 0, hits = 0, labels = 0, timedAttempts = 0, tintedShots = 0;
            for (int i = 0; i < capture.Samples.Count; i++)
            {
                var row = capture.Samples[i];
                if (row.phase != CapturePhase.Loaded) continue;
                if (row.tryFireWallMs >= 0f) timedAttempts++;
                if (row.tryFireWallMs > row.playerFireWallMs || row.playerFireWallMs > row.controllerWallMs ||
                    ((row.events & 2) != 0 && row.tryFireWallMs < 0f))
                    throw new InvalidOperationException("PLAYER_FIRE_TIMING_MISALIGNED");
                if (row.glooTintMs > row.tryFireWallMs ||
                    (row.glooTintPasses > 0) != (row.glooTintMs >= 0f) ||
                    (row.glooTintPasses > 0 && (row.events & 2) == 0))
                    throw new InvalidOperationException("PLAYER_GLOO_TINT_TIMING_MISALIGNED");
                if (row.glooTintPasses > 0) tintedShots++;
                if ((row.events & 2) != 0) shots++;
                if ((row.events & 128) != 0) hits++;
                if (row.damageLabels > 0) labels++;
            }
            Note("PLAYER_FIRE_REAL accepted=" + playerShotVersion + " attempts=" + playerFireAttempts +
                " hp_loss_events=" + playerHitEvents + " reused_damage_popups=" + playerPopupEvents +
                " attributed_kills=" + playerKillEvents + " pooled_visible_crates=" + playerPooledCrateVisuals +
                " first_to_last_seconds=" + (playerLastShotAt - playerFirstShotAt).ToString("F3", CultureInfo.InvariantCulture));
            if (timedAttempts != playerFireAttempts)
                throw new InvalidOperationException("PLAYER_FIRE_ATTEMPT_TIMING_LOST");
            Note("PLAYER_FIRE_TIMING=controller_wall_ms includes player_fire_wall_ms (targeting, HUD and crate checks), which includes try_fire_wall_ms (gun and synchronous callbacks). Missing scopes are UNAVAILABLE.");
            Note("PLAYER_GLOO_TINT shot_frames=" + tintedShots +
                " scope=synchronous damage tint inside accepted TryFire only. A lethal hit can skip tint.");
            Note("PLAYER_FIRE_CAPTURE shot_frames=" + shots + " hit_frames=" + hits + " active_label_frames=" + labels);
            Note("PLAYER_FIRE_HUD mode=" + RequestedHudMode + " reused_hit_markers=" + playerMarkerEvents +
                " active_marker_observations=" + playerMarkerFrames + " stable_health_ring_frames=" + compactHealthFrames +
                " damaged_health_ring_frames=" + compactDamagedHealthFrames +
                " scope=QA observations; raw capture retains separate damage-label columns");
            Note("PLAYER_FIRE_EVENT_MAIN_THREAD=" + PlayerFireStats(false));
            Note("PLAYER_FIRE_EVENT_FRAME=" + PlayerFireStats(true));
            if (playerShotVersion < MinimumPlayerShots || playerHitEvents < MinimumPlayerHits ||
                playerMarkerEvents < MinimumPlayerHits || playerMarkerFrames < MinimumPlayerHits ||
                playerPopupEvents < MinimumPlayerHits || labels < MinimumPlayerHits ||
                (CompactHud && (compactHealthFrames < 1 || compactDamagedHealthFrames < 1)) ||
                playerKillEvents < 1 || playerPooledCrateVisuals < 1 ||
                shots != playerShotVersion || hits < MinimumPlayerHits ||
                playerLastShotAt - playerFirstShotAt < 2.5f)
                throw new InvalidOperationException("LOADED_PLAYER_FIRE_HIT_UI_KILL_LOOT_COVERAGE_INSUFFICIENT");
        }

        private static string PlayerFireStats(bool intervals)
        {
            // Summarize after leaving Loaded. Every raw frame remains in the
            // main Loaded metrics and CSV, including misses and aftermath.
            const int mask = 2 | 128 | AarisCombatSoakFrameCapture.DamageTextActive;
            var values = new List<float>();
            long totalGc = 0, peakGc = 0;
            for (int i = 0; i < capture.Samples.Count; i++)
            {
                var row = capture.Samples[i];
                if (row.phase != CapturePhase.Loaded || ((row.events | row.precedingEvents) & mask) == 0) continue;
                float value = intervals ? row.intervalMs : row.cpuMs;
                if (value <= 0f || row.totalGc < 0) throw new InvalidOperationException("PLAYER_FIRE_RAW_COUNTER_UNAVAILABLE");
                values.Add(value); totalGc += row.totalGc; peakGc = Math.Max(peakGc, row.totalGc);
            }
            if (values.Count == 0) return "UNAVAILABLE";
            values.Sort();
            int p99 = Mathf.Clamp(Mathf.CeilToInt(values.Count * .99f) - 1, 0, values.Count - 1);
            return "frames=" + values.Count + " p99=" + values[p99].ToString("F3", CultureInfo.InvariantCulture) +
                "ms max=" + values[values.Count - 1].ToString("F3", CultureInfo.InvariantCulture) +
                "ms raw_gc_mean=" + (totalGc / (double)values.Count).ToString("F1", CultureInfo.InvariantCulture) +
                "B raw_gc_max=" + peakGc + "B scope=real_player_event_and_three_frame_aftermath_subset;all_Loaded_rows_retained";
        }

        private static void TrackLoadedVisualPeaks(bool measured)
        {
            rosterAllocationScope.Start();
            try
            {
                int near = 0, close = 0, visible = 0;
                Vector3 playerPosition = player.transform.position;
                for (int i = 0; i < rivalObservations.Length; i++)
                {
                    RivalObservation probe = rivalObservations[i];
                    if (probe.actor == null || probe.health.IsDead) continue;
                    if ((probe.pose.position - playerPosition).sqrMagnitude < 155f * 155f) near++;
                    if (probe.visible()) visible++;
                    GameObject rig = rivalVisualRoot(probe.actor);
                    if (rig != null && rig.activeInHierarchy) close++;
                }
                peakNearbyAlive = Mathf.Max(peakNearbyAlive, near);
                peakCloseRigs = Mathf.Max(peakCloseRigs, close);
                peakVisibleBodies = Mathf.Max(peakVisibleBodies, visible);
                visualSampleFrames++;
            }
            catch
            {
                // Preserve the original failed getter/roster exception while
                // ensuring its native allocation recorder cannot stay active.
                rosterAllocationScope.Abort();
                throw;
            }
            finally
            {
                if (rosterAllocationScope.IsRunning)
                {
                    AarisCombatSoakAllocationScope.Measurement observed = rosterAllocationScope.Stop();
                    if (measured)
                    {
                        rosterObservationAllocations += observed.events;
                        if (rosterAllocationScope.ByteCounterSupported) rosterObservationGc += observed.bytes;
                    }
                }
            }
        }

        private static void PrepareRigRetentionCheck()
        {
            rigsBeforeTravel = 0;
            rigRebuildTarget = null;
            for (int i = 0; i < rivals.Length; i++)
            {
                var bot = rivals.GetValue(i) as Component;
                if (bot == null || !IsAlive(bot)) continue;
                var rig = (GameObject)Read(bot, "visualRoot");
                if (rig == null) continue;
                rigsBeforeTravel++;
                if (rigRebuildTarget != null ||
                    (bot.transform.position - player.transform.position).sqrMagnitude <
                    210f * 210f) continue;
                rigRebuildTarget = bot;
                originalRigRenderers = rig.GetComponentsInChildren<Renderer>(true).Length;
            }
            if (rigRebuildTarget == null || rigsBeforeTravel < 2 ||
                originalRigRenderers == 0)
                throw new InvalidOperationException("RIG_RETIRE_FIXTURE_MISSING");
            // Reproduce a real long-range scoped glance that allocated a
            // native receiver, followed by leaving the area. The existing
            // runtime update must retire this disabled native component.
            CharacterController retained = rigRebuildTarget.GetComponent<CharacterController>();
            if (retained == null)
            {
                MethodInfo factory = rigRebuildTarget.GetType().GetMethod(
                    "EnsurePhysicalReceiver", Private);
                if (factory == null)
                    throw new InvalidOperationException("RECEIVER_FACTORY_MISSING");
                retained = factory.Invoke(rigRebuildTarget, null) as CharacterController;
            }
            if (retained == null)
                throw new InvalidOperationException("RECEIVER_RETIRE_FIXTURE_MISSING");
            retained.enabled = false;
            // The 100-bot combat assertion has already completed. Isolate
            // this Editor-only resource-lifecycle fixture from randomized
            // remote PvP kills during its mandatory 7.5s retirement dwell.
            // The rival still moves, takes damage and runs its real AI.
            AarisOfflineHealth fixtureHealth =
                rigRebuildTarget.GetComponent<AarisOfflineHealth>();
            if (fixtureHealth == null || fixtureHealth.IsDead)
                throw new InvalidOperationException("RIG_RETIRE_FIXTURE_HEALTH_MISSING");
            FieldInfo fixtureMaximum = typeof(AarisOfflineHealth)
                .GetField("maximumHealth", Private);
            FieldInfo fixtureCurrent = typeof(AarisOfflineHealth)
                .GetField("current", Private);
            if (fixtureMaximum == null || fixtureCurrent == null)
                throw new InvalidOperationException("RIG_RETIRE_FIXTURE_HP_FIELDS_MISSING");
            const float fixtureHealthReserve = 100000f;
            fixtureMaximum.SetValue(fixtureHealth, fixtureHealthReserve);
            fixtureCurrent.SetValue(fixtureHealth, fixtureHealthReserve);
            Note("RIG_LIFECYCLE_FIXTURE_PVP_DAMAGE_ISOLATED=1");
            director.enabled = false;
            capture.CurrentPhase = CapturePhase.Rig;
            health.RestoreHealth(200f);
            sampleStarted = Time.time;
            stage = 4;
            Note("RIG_INSTANCES_BEFORE_TRAVEL=" + rigsBeforeTravel);
        }

        private static void VerifyRigRetirement()
        {
            if (Time.time - sampleStarted < 7.5f) return;
            if (rigRebuildTarget == null || !IsAlive(rigRebuildTarget))
                throw new InvalidOperationException("RIG_RETIRE_TEST_ACTOR_LOST");
            if ((GameObject)Read(rigRebuildTarget, "visualRoot") != null ||
                (bool)Read(rigRebuildTarget, "visualBuilt") ||
                (bool)Read(rigRebuildTarget, "hasAnimations"))
                throw new InvalidOperationException("DISTANT_HUMANOID_STILL_RETAINED");
            int remaining = 0;
            for (int i = 0; i < rivals.Length; i++)
            {
                var bot = rivals.GetValue(i) as Component;
                if (bot != null && IsAlive(bot) &&
                    (GameObject)Read(bot, "visualRoot") != null) remaining++;
            }
            if (remaining >= rigsBeforeTravel)
                throw new InvalidOperationException("NO_RIG_RETIREMENT_OBSERVED");
            Note("PASS distant rig and PlayableGraph retired: " +
                rigsBeforeTravel + " -> " + remaining);
            if (rigRebuildTarget.GetComponent<CharacterController>() != null)
                throw new InvalidOperationException("DISTANT_NATIVE_RECEIVER_STILL_RETAINED");
            Note("PASS distant disabled native receiver retired after idle dwell");
            var capsule = player.GetComponent<CharacterController>();
            capsule.enabled = false;
            player.transform.position = rigRebuildTarget.transform.position +
                new Vector3(0f, 0.3f, -16f);
            capsule.enabled = true;
            Physics.SyncTransforms();
            sampleStarted = Time.time;
            stage = 5;
        }

        private static void VerifyRigRebuild()
        {
            GameObject rebuilt = (GameObject)Read(rigRebuildTarget, "visualRoot");
            if (rebuilt != null && rebuilt.activeInHierarchy &&
                (bool)Read(rigRebuildTarget, "visualBuilt"))
            {
                int renderers = rebuilt.GetComponentsInChildren<Renderer>(true).Length;
                if (renderers != originalRigRenderers)
                    throw new InvalidOperationException("RIG_VISUAL_QUALITY_CHANGED");
                CharacterController restored =
                    rigRebuildTarget.GetComponent<CharacterController>();
                if (restored == null || !restored.enabled)
                    throw new InvalidOperationException("NATIVE_RECEIVER_NOT_RESTORED");
                Note("PASS original native hit receiver restored on player return");
                Note("PASS original humanoid rig restored with " +
                    renderers + " renderers");
                Complete(hadRuntimeError ? 1 : 0);
                return;
            }
            if (Time.time - sampleStarted > 4f)
                throw new InvalidOperationException("RIG_NOT_REBUILT_ON_RETURN");
        }

        // Runs against the live saved player, its real inventory, HUD, camera
        // and one of the actual 100 rival health/capsule instances. Relocate
        // temporarily above empty world space so map foliage cannot make a
        // scope smoke test depend on random spawn geometry. This is Play Mode
        // only: neither terrain nor authored scene is modified or saved.
        private static void VerifyScopedCombatHudOnRealActors()
        {
            var inventory = player.GetComponent<AarisWeaponInventory>();
            var hud = player.GetComponent<AarisCombatFeedbackHUD>();
            Camera camera = player.AimCamera;
            if (inventory == null || hud == null || camera == null)
                throw new InvalidOperationException("LIVE_SCOPE_PLAYER_HUD_MISSING");
            PreparePlayerHitMarker(inventory);
            Component victim = null, survivingFallback = null;
            for (int i = 0; i < rivals.Length; i++)
            {
                var candidate = rivals.GetValue(i) as Component;
                if (candidate == null || !IsAlive(candidate)) continue;
                if (survivingFallback == null) survivingFallback = candidate;
                if (HasVisibleBody(candidate)) { victim = candidate; break; }
            }
            if (victim == null) victim = survivingFallback;
            if (victim == null)
                throw new InvalidOperationException("NO_LIVE_RIVAL_FOR_SCOPE");
            var victimHp = victim.GetComponent<AarisOfflineHealth>();
            var victimCapsule = victim.GetComponent<CharacterController>();
            var playerCapsule = player.GetComponent<CharacterController>();
            if (victimHp == null || playerCapsule == null)
                throw new InvalidOperationException("LIVE_COMBAT_CAPSULE_MISSING");
            // The real distant rival is math-only until its first physical hit.
            if (victimCapsule == null)
            {
                MethodInfo factory = victim.GetType().GetMethod(
                    "EnsurePhysicalReceiver", Private);
                if (factory == null)
                    throw new InvalidOperationException("RIVAL_RECEIVER_FACTORY_MISSING");
                victimCapsule = factory.Invoke(victim, null) as CharacterController;
                if (victimCapsule == null)
                    throw new InvalidOperationException("RIVAL_RECEIVER_CREATION_FAILED");
                Note("PASS distant rival physical hit receiver materialized on demand");
            }
            Vector3 calibration = new Vector3(2600f, 1500f, 2600f);
            playerCapsule.enabled = false;
            player.transform.SetPositionAndRotation(calibration, Quaternion.identity);
            playerCapsule.enabled = true;
            victimCapsule.enabled = false;
            victim.transform.SetPositionAndRotation(
                calibration + new Vector3(0f, 0f, 16f), Quaternion.identity);
            victimCapsule.enabled = true;
            // A manual relocation skips the normal movement tick. Publish
            // the same spatial update the live rival makes after moving.
            typeof(AarisOfflineBRDirector).GetMethod("TrackRivalPosition", Private).Invoke(director,
                new object[] { Read(victim, "spatialSlot"), victim, victim.transform.position });
            // The real 100-bot roam may naturally retire every nearby rig by
            // the end of a 15-25s soak. Recover an original surviving bot's
            // authored visual in this temporary open-air calibration scene;
            // do not let an unrelated LOD tick make scopes untestable.
            GameObject victimVisual = (GameObject)Read(victim, "visualRoot");
            if (victimVisual == null)
            {
                MethodInfo build = victim.GetType().GetMethod("BuildVisual", Private);
                if (build == null)
                    throw new InvalidOperationException("REAL_RIVAL_VISUAL_BUILDER_MISSING");
                build.Invoke(victim, null);
                victimVisual = (GameObject)Read(victim, "visualRoot");
            }
            if (victimVisual != null && !victimVisual.activeSelf)
                victimVisual.SetActive(true);
            if (!HasVisibleBody(victim))
                throw new InvalidOperationException("REAL_RIVAL_VISUAL_RESTORE_FAILED");
            camera.transform.position = calibration + Vector3.up * 1.45f;
            camera.transform.LookAt(victim.transform.position + Vector3.up * 1.12f);
            Physics.SyncTransforms();
            health.RestoreHealth(200f);
            victimHp.RestoreHealth(200f);
            AdvanceHealthFill(hud, .5f);
            var healthLabel = (Text)Read(hud, "healthText");
            var fill = (Image)Read(hud, "healthFill");
            var scopeLabel = (Text)Read(hud, "scopeText");
            var optic = (Image)Read(hud, "opticalRing");
            var reticle = (Image[])Read(hud, "crosshair");
            if (healthLabel == null || fill == null || scopeLabel == null ||
                optic == null || reticle.Length != 4)
                throw new InvalidOperationException("LIVE_COMBAT_HUD_WIDGET_MISSING");
            // The shipped HUD track is 160 units wide. The older fixture
            // still asserted its retired 220-unit layout. Validate the real
            // track first, then verify fill ratios against that exact geometry.
            var healthTrack = fill.rectTransform.parent as RectTransform;
            if (healthTrack == null || healthTrack.name != "HP track" ||
                Mathf.Abs(healthTrack.sizeDelta.x - 160f) > .01f)
                throw new InvalidOperationException("HP_TRACK_GEOMETRY_CHANGED width=" +
                    (healthTrack != null ? healthTrack.sizeDelta.x : -1f));
            float fullHealthWidth = healthTrack.sizeDelta.x;
            float damagedHealthWidth = fullHealthWidth * (175f / 200f);
            var damageNumberPool = (Text[])Read(hud, "numbers");
            var preparedDamageNumbers = (Text[])damageNumberPool.Clone();
            if (preparedDamageNumbers.Length != 16)
                throw new InvalidOperationException("DAMAGE_NUMBER_POOL_CAPACITY_CHANGED count=" + preparedDamageNumbers.Length);
            if (CompactHud) VerifyCompactHealth(hud, 200f, "full health");
            else
            {
                if (healthLabel.text != "HP 200 / 200" ||
                    Mathf.Abs(fill.rectTransform.sizeDelta.x - fullHealthWidth) > .1f)
                    throw new InvalidOperationException("HP200_LABEL_OR_BAR_NOT_FULL label=" +
                        healthLabel.text + " width=" + fill.rectTransform.sizeDelta.x);
                Note("PASS native player HP 200 text and full-width bar");
            }

            // Includes every authored optical category: no scope, normal,
            // 2x, 4x and 6x. Real gun model must equip, actual reticle turn red,
            // ammo decrease, and enemy HP decrease via a physical bullet.
            string[] guns = {
                "Shotgun", "SMG", "AssaultRifle", "BattleRifle", "Sniper", "DMR", "Pistol"
            };
            int[] powers = { 0, 1, 2, 2, 6, 4, 1 };
            string[] expected = {
                "NO SCOPE ADS", "NORMAL ADS", "2X ADS", "2X ADS", "6X ADS",
                "4X ADS", "NORMAL ADS"
            };
            float hipFov = (float)Read(player, "normalCameraFov");
            int verified = 0;
            for (int i = 0; i < guns.Length; i++)
            {
                var spec = AarisWeaponCatalog.Get(guns[i]);
                if (spec == null || spec.scopePower != powers[i])
                    throw new InvalidOperationException("AUTHORED_SCOPE_MISSING_" + guns[i]);
                AarisWeaponState dropped;
                if (!inventory.TryPickup(new AarisWeaponState(spec, (uint)(100 + i)), out dropped) ||
                    inventory.Current == null || !inventory.HasGun)
                    throw new InvalidOperationException("REAL_GUN_EQUIP_FAILED_" + guns[i]);
                camera.transform.SetPositionAndRotation(calibration + Vector3.up * 1.45f, Quaternion.identity);
                camera.transform.LookAt(victim.transform.position + Vector3.up * 1.12f);
                Physics.SyncTransforms();
                ForceHudAimRefresh(hud);
                playerWeaponHud.GetType().GetMethod("RefreshControls", Private).Invoke(playerWeaponHud, null);
                var power = (Text)Read(playerWeaponHud, "opticPower");
                if (!power.isActiveAndEnabled || power.raycastTarget ||
                    power.text != (powers[i] > 0 ? powers[i] + "X" : ""))
                    throw new InvalidOperationException("EQUIPPED_OPTIC_POWER_FAILED_" + guns[i]);
                var readySight = (Image)Read(hud, "readySight");
                var aimPoint = (Image)Read(hud, "aimPoint");
                if (readySight.isActiveAndEnabled != (powers[i] > 0) ||
                    (!aimPoint.isActiveAndEnabled && !((Image)Read(hud, "lockDot")).isActiveAndEnabled) ||
                    readySight.raycastTarget || aimPoint.raycastTarget)
                    throw new InvalidOperationException("EQUIPPED_SIGHT_BEFORE_FIRE_FAILED_" + guns[i]);
                if (CompactHud && (!(bool)Read(hud, "lastLock") ||
                    !((Image)Read(hud, "lockDot")).isActiveAndEnabled))
                    throw new InvalidOperationException("DRAWN_SIGHT_MISSING_DIRECT_CONTACT_" + guns[i]);
                if (CompactHud)
                {
                    // No forced deadlines here. A fast sweep off the body and
                    // back within one scan must track the actual sight ray.
                    var updateSight = hud.GetType().GetMethod("LateUpdate", Private);
                    Quaternion centered = camera.transform.rotation;
                    camera.transform.rotation = Quaternion.Euler(0f, 32f, 0f);
                    updateSight.Invoke(hud, null);
                    if ((bool)Read(hud, "lastLock") || !aimPoint.isActiveAndEnabled)
                        throw new InvalidOperationException("DRAWN_SIGHT_STICKY_SWIPE_" + guns[i]);
                    int magazine = inventory.Current.Magazine;
                    camera.transform.rotation = centered;
                    updateSight.Invoke(hud, null);
                    if (!(bool)Read(hud, "lastLock") || !((Image)Read(hud, "lockDot")).isActiveAndEnabled ||
                        inventory.Current.Magazine != magazine || inventory.Aiming)
                        throw new InvalidOperationException("DRAWN_SIGHT_LATE_SWIPE_" + guns[i]);
                }
                if ((int)Read(hud, "lastReticleTier") != 0 || optic.gameObject.activeSelf)
                    throw new InvalidOperationException("HIP_FIRE_USED_SCOPE_GEOMETRY_" + guns[i]);
                foreach (Image stroke in reticle)
                    if (!stroke.isActiveAndEnabled)
                        throw new InvalidOperationException("MISSING_EQUIPPED_RETICLE_" + guns[i]);
                if (inventory.Aiming) inventory.ToggleAim();
                inventory.ToggleAim();
                float adsFov = (float)Read(player, "weaponAimFov");
                camera.fieldOfView = adsFov;
                float scale = (float)player.GetType().GetProperty("AimLookScale", Private)
                    .GetValue(player);
                float expectedScale = Mathf.Tan(adsFov * .5f * Mathf.Deg2Rad) /
                    Mathf.Tan(hipFov * .5f * Mathf.Deg2Rad);
                if (!Mathf.Approximately(scale, expectedScale))
                    throw new InvalidOperationException("SCOPE_LOOK_SENSITIVITY_FAILED_" + guns[i]);
                camera.transform.position = calibration + Vector3.up * 1.45f;
                camera.transform.LookAt(victim.transform.position + Vector3.up * 1.12f);
                Physics.SyncTransforms();
                ForceHudAimRefresh(hud);
                if (!ScopeCaptionMatches(scopeLabel, expected[i]) || !inventory.Aiming ||
                    (int)Read(hud, "lastReticleTier") != powers[i] ||
                    readySight.isActiveAndEnabled != (powers[i] == 1) ||
                    optic.gameObject.activeSelf != (spec.scopePower >= 2))
                    throw new InvalidOperationException("HUD_SCOPE_LABEL_OR_OPTIC_FAILED_" + guns[i] +
                        " label=" + scopeLabel.text);
                bool locked = (bool)Read(hud, "lastLock");
                if (!locked || reticle[0].color.r < .85f ||
                    reticle[0].color.g > .4f)
                    throw new InvalidOperationException("RED_LOCK_NOT_CONFIRMED_" + guns[i]);
                victimHp.RestoreHealth(200f);
                float before = victimHp.CurrentHealth;
                int ammo = inventory.Current.Magazine;
                int popupIndex = (int)Read(hud, "numberIndex");
                ResetFixturePlayerMarker();
                bool fired = inventory.Current.TryFire(camera, player.gameObject);
                if (!fired || inventory.Current.Magazine != ammo - 1 ||
                    victimHp.CurrentHealth >= before)
                    throw new InvalidOperationException("REAL_SCOPE_SHOT_NOT_DAMAGING_" + guns[i] +
                        " fired=" + fired + " ammo=" + inventory.Current.Magazine +
                        " hp=" + victimHp.CurrentHealth);
                // This fixture has exactly one victim. Even a multi-pellet
                // shot must display one label for its actual total HP loss.
                int displayedLoss = Mathf.Max(1, Mathf.CeilToInt(before - victimHp.CurrentHealth - .0001f));
                VerifyFixtureOutgoingHud(hud, preparedDamageNumbers, popupIndex, 1,
                    "SCOPE_" + guns[i], displayedLoss.ToString(CultureInfo.InvariantCulture));
                Note("SHOT " + guns[i] + " pellets=" + spec.pellets + " lost=" +
                    (before - victimHp.CurrentHealth).ToString("F3", CultureInfo.InvariantCulture) +
                    " shown=" + preparedDamageNumbers[popupIndex].text);
                Note("PASS " + guns[i] + " scope=" + spec.scopePower +
                    " Red-Lock, " + expected[i] + ", physical bullet, " +
                    (CompactHud ? "reused compact hit marker and damage labels" : "HUD damage popup"));
                if (inventory.Current.TryFire(camera, player.gameObject) || !inventory.Reload() ||
                    inventory.Current.TryFire(camera, player.gameObject))
                    throw new InvalidOperationException("COOLDOWN_OR_RELOAD_GATE_" + guns[i]);
                int reserve = inventory.Current.Reserve;
                // Advance the weapon deadline without advancing other actors in this fixture.
                inventory.Current.GetType().GetField("reloadUntil", Private).SetValue(inventory.Current, Time.time);
                inventory.Current.RefreshReload();
                if (inventory.Current.Magazine != ammo || inventory.Current.Reserve != reserve - 1 ||
                    inventory.Current.Reloading)
                    throw new InvalidOperationException("RELOAD_TRANSFER_" + guns[i]);
                Note($"SHOT_HP_LOSS {guns[i]}={before - victimHp.CurrentHealth:F1} RELOAD=PASS");
                verified++;
            }
            camera.fieldOfView = hipFov;

            // Stance-specific camera/muzzle parity. The real on-foot
            // CharacterController needs a physical support before prone.
            // The fixture floor is temporary and never saved to the scene.
            var stanceFloor = new GameObject("Temporary stance QA support");
            stanceFloor.transform.position = calibration + Vector3.down * .5f;
            stanceFloor.AddComponent<BoxCollider>().size =
                new Vector3(60f, 1f, 60f);
            Physics.SyncTransforms();
            playerCapsule.Move(Vector3.down * .12f);
            victimCapsule.Move(Vector3.down * .12f);
            var actions = player.GetComponent<AarisBattleActions>();
            if (actions == null || !playerCapsule.isGrounded)
                throw new InvalidOperationException("STANCE_QA_PLAYER_NOT_GROUNDED");
            var arSpec = AarisWeaponCatalog.Get("AssaultRifle");
            var poses = new[] {
                AarisBattleActions.PlayerStance.Crouching,
                AarisBattleActions.PlayerStance.Prone,
                AarisBattleActions.PlayerStance.Standing
            };
            foreach (var pose in poses)
            {
                if (!actions.TrySetStance(pose) || actions.Stance != pose)
                    throw new InvalidOperationException("STANCE_TRANSITION_REJECTED_" + pose);
                // After resizing the capsule the next Move resolves the
                // grounded flag before a crouch-to-prone transition.
                playerCapsule.Move(Vector3.down * .08f);
                AarisWeaponState outgoing;
                if (!inventory.TryPickup(new AarisWeaponState(arSpec,
                    (uint)(550 + (int)pose)), out outgoing))
                    throw new InvalidOperationException("STANCE_RIFLE_EQUIP_FAILED_" + pose);
                inventory.ToggleAim();
                victimHp.RestoreHealth(200f);
                camera.transform.position = player.transform.position +
                    Vector3.up * actions.CameraEyeHeight;
                camera.transform.LookAt(victim.transform.position + Vector3.up * 1.12f);
                Physics.SyncTransforms();
                ForceHudAimRefresh(hud);
                if (!(bool)Read(hud, "lastLock") ||
                    !ScopeCaptionMatches(scopeLabel, "2X ADS"))
                    throw new InvalidOperationException("STANCE_RED_LOCK_FAILED_" + pose);
                int beforeAmmo = inventory.Current.Magazine;
                float priorHealth = victimHp.CurrentHealth;
                if (!inventory.Current.TryFire(camera, player.gameObject) ||
                    inventory.Current.Magazine != beforeAmmo - 1 ||
                    victimHp.CurrentHealth >= priorHealth)
                    throw new InvalidOperationException("STANCE_REAL_SHOT_FAILED_" + pose);
                Note("PASS " + pose + " 2X Red-Lock plus real physical shot");
            }
            if (actions.Stance != AarisBattleActions.PlayerStance.Standing)
                throw new InvalidOperationException("STANCE_NOT_RESTORED");
            Object.Destroy(stanceFloor);

            // Reticle must never offer a red lock through solid cover; the
            // real camera and gun must not damage the now-occluded rival.
            var wall = new GameObject("Temporary real-scope LOS blocker");
            wall.transform.position = calibration + new Vector3(0f, 1.20f, 8f);
            wall.AddComponent<BoxCollider>().size = new Vector3(2.5f, 2.2f, .20f);
            Physics.SyncTransforms();
            var ar = AarisWeaponCatalog.Get("AssaultRifle");
            AarisWeaponState ignored;
            if (!inventory.TryPickup(new AarisWeaponState(ar, 878u), out ignored))
                throw new InvalidOperationException("BLOCKED_SCOPE_EQUIP_FAILED");
            camera.transform.position = calibration + Vector3.up * 1.45f;
            camera.transform.LookAt(victim.transform.position + Vector3.up * 1.12f);
            ForceHudAimRefresh(hud);
            if ((bool)Read(hud, "lastLock") || ((Image)Read(hud, "lockDot")).isActiveAndEnabled)
                throw new InvalidOperationException("DRAWN_SIGHT_THROUGH_SOLID_WALL");
            inventory.ToggleAim();
            camera.transform.position = calibration + Vector3.up * 1.45f;
            camera.transform.LookAt(victim.transform.position + Vector3.up * 1.12f);
            ForceHudAimRefresh(hud);
            if ((bool)Read(hud, "lastLock") ||
                reticle[0].color.g < .75f)
                throw new InvalidOperationException("RED_LOCK_THROUGH_SOLID_WALL");
            victimHp.RestoreHealth(200f);
            float beforeWallShot = victimHp.CurrentHealth;
            int beforeWallAmmo = inventory.Current.Magazine;
            ResetFixturePlayerMarker();
            bool wallShot = inventory.Current.TryFire(camera, player.gameObject);
            if (!wallShot || inventory.Current.Magazine != beforeWallAmmo - 1 ||
                Mathf.Abs(victimHp.CurrentHealth - beforeWallShot) > .001f ||
                playerMarkerUntil() != 0f || preparedPlayerMarker.gameObject.activeSelf)
                throw new InvalidOperationException("REAL_WALL_SHOT_PASSED_COVER");
            Note("PASS real AssaultRifle no red-lock and no HP damage through wall");
            wall.SetActive(false);
            Object.Destroy(wall);
            VerifyStreamedScopeCover(hud, inventory, camera, victimCapsule, victimHp, calibration, ar);
            // A surviving rival can have looted a vest during a long match.
            // Exercise both damage paths after the loaded capture has closed.
            if (capture == null || capture.CurrentPhase != CapturePhase.Fixture)
                throw new InvalidOperationException("MELEE_REQUIRES_FIXTURE_PHASE");
            var meleeRoute = typeof(AarisEquippedGun).GetMethod("ApplyDamage",
                BindingFlags.Static | BindingFlags.NonPublic, null,
                new[] { typeof(Collider), typeof(float), typeof(GameObject) }, null);
            if (meleeRoute == null)
                throw new InvalidOperationException("MELEE_DAMAGE_ROUTE_MISSING");
            Note("MELEE_PRIOR_VEST=" + victimHp.VestDurability);
            victimHp.RestoreHealth(200f);
            if (victimHp.CanEquipSupplyVest && !victimHp.TryEquipSupplyVest())
                throw new InvalidOperationException("MELEE_VEST_SETUP_FAILED");
            float initialVest = victimHp.VestDurability;
            ResetFixturePlayerMarker();
            meleeRoute.Invoke(null, new object[] { victimCapsule, 10f, player.gameObject });
            if (Mathf.Abs(victimHp.CurrentHealth - 194.5f) > .001f ||
                Mathf.Abs(initialVest - victimHp.VestDurability - 4.5f) > .001f)
                throw new InvalidOperationException("MELEE_SUPPLY_VEST_DAMAGE_FAILED");
            VerifyPlayerHitMarker(0f, "MELEE_VEST");
            Note("PASS supply vest absorbs 4.5 damage and melee removes 5.5 HP");

            // Preserve the exact unarmored hit and feedback checks.
            typeof(AarisOfflineHealth).GetMethod("RemoveArmor", Private)
                .Invoke(victimHp, new object[] { false });
            if (victimHp.VestDurability != 0f)
                throw new InvalidOperationException("MELEE_VEST_REMOVAL_FAILED");
            victimHp.RestoreHealth(200f);
            int meleePopupBefore = (int)Read(hud, "numberIndex");
            ResetFixturePlayerMarker();
            meleeRoute.Invoke(null, new object[] { victimCapsule, 10f, player.gameObject });
            if (Mathf.Abs(victimHp.CurrentHealth - 190f) > .001f)
                throw new InvalidOperationException("MELEE_BODY_DAMAGE_FAILED hp=" + victimHp.CurrentHealth);
            VerifyPlayerHitMarker(0f, "MELEE");
            VerifyPooledDamagePopup(hud, preparedDamageNumbers, meleePopupBefore, 1, "MELEE", "10");
            Note("PASS unpositioned melee hits body HP and shows the active reused damage label for 10");

            if (CompactHud) VerifyCompactIncomingFeedback(hud, victim.gameObject);
            else
            {

                // The production tactical overlay owns incoming-hit feedback.
                // Check its actual camera-relative arc and immutable source, while
                // the legacy full-screen flash/text remain suppressed to avoid
                // duplicate feedback. No runtime overlay is disabled for this QA.
                var awareness = player.GetComponent<AarisTacticalAwareness>();
                if (awareness == null || !AarisTacticalAwareness.IsVisible)
                    throw new InvalidOperationException("LIVE_TACTICAL_DAMAGE_OVERLAY_NOT_VISIBLE");
                var damageArcs = (Array)Read(awareness, "damageArcs");
                var damageOrigins = (Vector3[])Read(awareness, "damageOrigins");
                var damageUntil = (float[])Read(awareness, "damageUntil");
                int damageCursorBefore = (int)Read(awareness, "damageCursor");
                int incomingSlot = damageCursorBefore % damageArcs.Length;
                var incomingArc = (MaskableGraphic)damageArcs.GetValue(incomingSlot);
                Vector3 incomingOrigin = victim.transform.position;
                health.ApplyDamage(25f, victim.gameObject);
                awareness.GetType().GetMethod("LateUpdate", Private).Invoke(awareness, null);
                var directionLabel = (Text)Read(hud, "hitDirection");
                var legacyFlash = (Image)Read(hud, "hitFlash");
                Vector3 incomingDirection = incomingOrigin - player.transform.position;
                Vector3 viewDirection = camera.transform.forward;
                float expectedBearing = -Mathf.DeltaAngle(
                    Mathf.Atan2(viewDirection.x, viewDirection.z) * Mathf.Rad2Deg,
                    Mathf.Atan2(incomingDirection.x, incomingDirection.z) * Mathf.Rad2Deg);
                float actualBearing = incomingArc.rectTransform.localEulerAngles.z;
                float incomingLifetime = damageUntil[incomingSlot] - Time.time;
                if (health.CurrentHealth != 175f || healthLabel.text != "HP 175 / 200" ||
                    Mathf.Abs(fill.rectTransform.sizeDelta.x - fullHealthWidth) > .1f ||
                    (int)Read(awareness, "damageCursor") != damageCursorBefore + 1 ||
                    damageOrigins[incomingSlot] != incomingOrigin ||
                    !ReferenceEquals(incomingArc, ((Array)Read(awareness, "damageArcs")).GetValue(incomingSlot)) ||
                    !incomingArc.gameObject.activeInHierarchy || incomingArc.canvasRenderer.GetAlpha() < .99f ||
                    Mathf.Abs(Mathf.DeltaAngle(expectedBearing, actualBearing)) > 1f ||
                    Mathf.Abs(incomingLifetime - .8f) > .002f ||
                    legacyFlash == null || legacyFlash.gameObject.activeSelf ||
                    directionLabel == null || directionLabel.gameObject.activeSelf)
                    throw new InvalidOperationException("HP175_POOLED_INCOMING_ARC_FAILED hp=" + health.CurrentHealth +
                        " label=" + healthLabel.text + " width=" + fill.rectTransform.sizeDelta.x +
                        " slot=" + incomingSlot + " cursor=" + Read(awareness, "damageCursor") +
                        " expectedBearing=" + expectedBearing + " actualBearing=" + actualBearing +
                        " lifetime=" + incomingLifetime + " active=" + incomingArc.gameObject.activeInHierarchy +
                        " alpha=" + incomingArc.canvasRenderer.GetAlpha());
                AdvanceHealthFill(hud, .04f);
                if (fill.rectTransform.sizeDelta.x <= damagedHealthWidth || fill.rectTransform.sizeDelta.x >= fullHealthWidth)
                    throw new InvalidOperationException("HP_BAR_DID_NOT_ANIMATE_DOWN width=" + fill.rectTransform.sizeDelta.x +
                        " target=" + damagedHealthWidth + " full=" + fullHealthWidth);
                AdvanceHealthFill(hud, .5f);
                if (Mathf.Abs(fill.rectTransform.sizeDelta.x - damagedHealthWidth) > .1f)
                    throw new InvalidOperationException("HP_BAR_DID_NOT_SETTLE_AT_87_5 width=" + fill.rectTransform.sizeDelta.x +
                        " expected=" + damagedHealthWidth);
                Note("PASS native HP 175 / 200, 87.5% bar and visible camera-relative pooled damage arc with .8s lifetime");
                // A self impact must not invent or renew an enemy bearing. The
                // prior real arc may finish its own lifetime; the new self hit
                // receives the existing nondirectional environmental ring.
                int directionalCursor = (int)Read(awareness, "damageCursor");
                float priorEnemyDeadline = damageUntil[incomingSlot];
                health.ApplyDamage(1f, player.gameObject);
                awareness.GetType().GetMethod("LateUpdate", Private).Invoke(awareness, null);
                var selfRing = (MaskableGraphic)Read(awareness, "environmentDamage");
                if (health.CurrentHealth != 174f || healthLabel.text != "HP 174 / 200" ||
                    (int)Read(awareness, "damageCursor") != directionalCursor ||
                    damageOrigins[incomingSlot] != incomingOrigin || damageUntil[incomingSlot] != priorEnemyDeadline ||
                    !selfRing.gameObject.activeInHierarchy ||
                    Mathf.Abs((float)Read(awareness, "environmentDamageUntil") - Time.time - .8f) > .002f ||
                    legacyFlash.gameObject.activeSelf || directionLabel.gameObject.activeSelf)
                    throw new InvalidOperationException("SELF_DAMAGE_CREATED_ENEMY_BEARING hp=" + health.CurrentHealth +
                        " label=" + healthLabel.text + " cursor=" + Read(awareness, "damageCursor") +
                        " ringActive=" + selfRing.gameObject.activeInHierarchy);
                Note("PASS self impact uses nondirectional ring without creating or refreshing enemy direction");
                health.RestoreHealth(26f);
                AdvanceHealthFill(hud, .04f);
                if (healthLabel.text != "HP 200 / 200" ||
                    fill.rectTransform.sizeDelta.x <= damagedHealthWidth || fill.rectTransform.sizeDelta.x >= fullHealthWidth)
                    throw new InvalidOperationException("HP_BAR_DID_NOT_ANIMATE_HEAL label=" + healthLabel.text +
                        " width=" + fill.rectTransform.sizeDelta.x + " lower=" + damagedHealthWidth + " full=" + fullHealthWidth);
                AdvanceHealthFill(hud, .5f);
                if (Mathf.Abs(fill.rectTransform.sizeDelta.x - fullHealthWidth) > .1f)
                    throw new InvalidOperationException("HEALED_HP_BAR_NOT_FULL width=" + fill.rectTransform.sizeDelta.x +
                        " expected=" + fullHealthWidth);
                Note("PASS authoritative HP text and smooth damage/heal fill");
            }
            VerifyClusteredSupplies(inventory);
            Note("SCOPE_TIERS_VERIFIED=5/5");
            Note("WEAPON_SCOPE_SHOTS_VERIFIED=" + verified + "/" + guns.Length);
        }

        private static void VerifyPatrolRecovery()
        {
            var fixture = new GameObject("Temporary blocked rival");
            fixture.SetActive(false);
            try
            {
                var type = typeof(AarisOfflineBRDirector).Assembly.GetType("Aaris.MapReview.AarisOfflineRival", true);
                Component bot = fixture.AddComponent(type);
                type.GetField("owner", Private).SetValue(bot, director);
                type.GetField("avoidanceHandedness", Private).SetValue(bot, 1f);
                // Patrol now chooses a landmark relative to the rival's feet.
                // Use the open-ground locomotion survey point and hold it
                // still for the whole progress window to simulate a blocker.
                Vector3 feet = OnTestTerrain(new Vector3(-765.31f, 0f, 80.87f));
                fixture.transform.position = feet;
                object[] patrol = { 10f, feet, Vector3.zero, 0f, false };
                var choose = type.GetMethod("Patrol", Private);
                choose.Invoke(bot, patrol);
                if ((float)patrol[3] != 0f) throw new InvalidOperationException("PATROL_PAUSE_MISSING");
                Vector3 first = (Vector3)Read(bot, "roamPoint");
                patrol[0] = 12f;
                choose.Invoke(bot, patrol);
                if (first != (Vector3)Read(bot, "roamPoint") || (float)patrol[3] <= 0f ||
                    (float)patrol[3] > player.JogSpeedMetresPerSecond)
                    throw new InvalidOperationException("PATROL_DESTINATION_OR_PACE");
                Vector3 ahead = (Vector3)patrol[2];
                object[] blocked = { 12f, feet, ahead };
                var recover = type.GetMethod("RecoverBlockedTravel", Private);
                recover.Invoke(bot, blocked);
                blocked[0] = 13.8f;
                recover.Invoke(bot, blocked);
                if (Vector3.Dot(((Vector3)blocked[2]).normalized, ahead.normalized) > .1f ||
                    Mathf.Abs(((Vector3)blocked[2]).magnitude - ahead.magnitude) > .01f)
                    throw new InvalidOperationException("BLOCKED_RIVAL_NO_SIDESTEP");
                Note("PASS rival holds a world-space patrol goal and sidesteps when blocked for 1.8s");
            }
            finally { Object.Destroy(fixture); }
        }

        private static void VerifySupplyStorage(Type siteType, AarisWeaponSpec spec)
        {
            // Hundreds of map sites are created during flight. Only a player's
            // discarded items need a source weapon, pose, durability and lock.
            foreach (string name in new[] { "ammoSource", "dropRotation", "recoveredDurability", "ownerLock" })
                if (siteType.GetField(name, Private | BindingFlags.Public) != null)
                    throw new InvalidOperationException("MAP_SITE_CARRIES_DROP_PAYLOAD_" + name);
            var ownerType = typeof(AarisOfflineTacticalHUD).GetNestedType("OwnerSupply", BindingFlags.NonPublic);
            object ordinary = Activator.CreateInstance(siteType, true);
            object discarded = Activator.CreateInstance(ownerType, true);
            var state = ownerType.GetField("ownerLock");
            state.SetValue(discarded, Activator.CreateInstance(state.FieldType,
                Private | BindingFlags.Public, null, new object[] { 10f }, null));
            ownerType.GetField("ammoSource").SetValue(discarded, spec);
            var source = siteType.GetProperty("AmmoSource");
            var allows = siteType.GetMethod("AllowsAutoPickup");
            bool CanTake(object item, float squared, float now) =>
                (bool)allows.Invoke(item, new object[] { squared, now });
            if (spec == null || source.GetValue(ordinary) != null ||
                !ReferenceEquals(source.GetValue(discarded), spec) ||
                !CanTake(ordinary, 1f, 10f) || CanTake(discarded, 1f, 14f) ||
                !CanTake(discarded, 9f, 14f) || !CanTake(discarded, 1f, 14f))
                throw new InvalidOperationException("SUPPLY_SOURCE_OR_EXIT_LOCK");
            Note("PASS map supplies omit owner state and dropped ammo retains its source and exit lock");
        }

        private static void VerifyClusteredSupplies(AarisWeaponInventory inventory)
        {
            if (capture == null || capture.CurrentPhase != CapturePhase.Fixture)
                throw new InvalidOperationException("SUPPLY_PROBE_OUTSIDE_FIXTURE");
            var tactical = player.GetComponent<AarisOfflineTacticalHUD>();
            var type = tactical.GetType();
            var sites = (System.Collections.IList)Read(tactical, "activeMedicalSites");
            Type siteType = type.GetNestedType("MedicalSite", BindingFlags.NonPublic);
            VerifySupplyStorage(siteType, inventory.Current.Spec);
            var kind = siteType.GetField("kind");
            var geometry = type.Assembly.GetType("Aaris.MapReview.AarisSupplyGeometry", true);
            var create = geometry.GetMethod("Create", BindingFlags.Static | BindingFlags.NonPublic);
            object Ground(string name, float distance)
            {
                object site = Activator.CreateInstance(siteType, true);
                // Collected cases enter the real reuse pool. Contact registration needs their mesh bounds.
                object supplyKind = Enum.Parse(kind.FieldType, name);
                var visual = (GameObject)create.Invoke(null, new[] { supplyKind });
                if (visual == null || !visual.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null)
                    throw new InvalidOperationException("SUPPLY_FIXTURE_MESH_MISSING_" + name);
                visual.transform.position = player.transform.position + Vector3.right * distance;
                siteType.GetField("visual").SetValue(site, visual);
                siteType.GetField("position").SetValue(site, visual.transform.position);
                kind.SetValue(site, supplyKind);
                sites.Add(site);
                return site;
            }
            bool Taken(object site) => (bool)siteType.GetField("taken").GetValue(site);

            // The live encounter may already have equipped a bag or armor.
            // Only initialize the transfer fixture after measurement has ended.
            // A normal helmet must never replace a better one in real play.
            var gloo = player.GetComponent<AarisOfflineGlooWall>();
            Note($"SUPPLY_PRIOR bag={Read(tactical, "backpackLevel")} walls={gloo.Count} " +
                $"helmet={health.HelmetDurability} vest={health.VestDurability}");
            type.GetField("backpackLevel", Private).SetValue(tactical, 0);
            var removeArmor = typeof(AarisOfflineHealth).GetMethod("RemoveArmor", Private);
            if (health.HelmetDurability > 0f) removeArmor.Invoke(health, new object[] { true });
            if (health.VestDurability > 0f) removeArmor.Invoke(health, new object[] { false });
            if (!(bool)typeof(AarisOfflineGlooWall).GetProperty("CanReceiveWall", Private).GetValue(gloo))
                typeof(AarisOfflineGlooWall).GetMethod("RemoveWall", Private).Invoke(gloo, null);
            int capacity = (int)Read(tactical, "maxMedkits");
            type.GetField("medkits", Private).SetValue(tactical, capacity);
            object medkit = Ground("Medkit", .5f);
            object backpack = Ground("Backpack", .7f);
            object vest = Ground("VestKit", .9f);
            object helmet = Ground("Helmet", 1.1f);
            object ammo = Ground("Ammo", 1.3f);
            object wall = Ground("GlooCanister", 1.5f);
            // Saturate the original 24-hit buffer with real blockers. The cue
            // fails closed, the pickup retries, and another pickup must reuse
            // the expanded scratch. Remove the wall before testing transfer.
            var obstruction = new GameObject("Temporary dense supply cover");
            try
            {
                obstruction.transform.position = player.transform.position + new Vector3(.8f, .6f, 0f);
                for (int i = 0; i < 32; i++)
                    obstruction.AddComponent<BoxCollider>().size = new Vector3(.1f, 1.2f, .3f);
                Physics.SyncTransforms();
                var collect = type.GetMethod("CanCollectMedical", Private);
                bool Reachable(bool retry) => (bool)collect.Invoke(tactical, new object[] { wall, retry });
                if (Reachable(false) || Reachable(true))
                    throw new InvalidOperationException("SUPPLY_THROUGH_DENSE_COVER");
                var scratch = (RaycastHit[])Read(tactical, "medicalSightHits");
                if (scratch.Length <= 32 || Reachable(true) ||
                    !ReferenceEquals(scratch, Read(tactical, "medicalSightHits")))
                    throw new InvalidOperationException("SUPPLY_OVERFLOW_BUFFER_NOT_REUSED");
                Note("PASS dense supply cover rejected and retained physics buffer reused");
            }
            finally
            {
                obstruction.SetActive(false);
                Object.Destroy(obstruction);
            }
            int wallsBefore = gloo.Count;
            int reserve = inventory.Current.Reserve;
            inventory.RequestPickup();
            if (!Taken(backpack) || Taken(medkit) || (int)Read(tactical, "medkits") != capacity)
                throw new InvalidOperationException("MANUAL_PICK_BLOCKED_BY_FULL_MEDKITS");
            type.GetField("nextMedicalPickup", Private).SetValue(tactical, 0f);
            type.GetMethod("StreamMedicalSites", Private).Invoke(tactical, null);
            if (!Taken(medkit) || !Taken(vest) || !Taken(helmet) || !Taken(ammo) ||
                !Taken(wall) || gloo.Count != wallsBefore + 1 ||
                (int)Read(tactical, "medkits") != capacity + 1 ||
                inventory.Current.Reserve <= reserve)
                throw new InvalidOperationException($"AUTO_PICK_CLUSTER_TRANSFER medkit={Taken(medkit)} " +
                    $"vest={Taken(vest)} helmet={Taken(helmet)} ammo={Taken(ammo)} gloo={Taken(wall)} " +
                    $"reserve={reserve}->{inventory.Current.Reserve} walls={wallsBefore}->{gloo.Count}");
            float hp = health.CurrentHealth;
            float helmetBefore = health.HelmetDurability, vestBefore = health.VestDurability;
            health.ApplyHitDamage(20f, null, false);
            if (Mathf.Abs(health.CurrentHealth - (hp - 14f)) > .001f ||
                health.HelmetDurability != helmetBefore || health.VestDurability != vestBefore - 6f)
                throw new InvalidOperationException("VEST_BODY_ABSORPTION");
            hp = health.CurrentHealth;
            health.ApplyHitDamage(20f, null, true);
            if (Mathf.Abs(health.CurrentHealth - (hp - 13f)) > .001f ||
                health.HelmetDurability != helmetBefore - 7f || health.VestDurability != vestBefore - 6f)
                throw new InvalidOperationException("HELMET_HEAD_ABSORPTION");
            health.RestoreHealth(200f);
            Note("PASS clustered manual backpack and automatic medkit, vest, helmet, ammo and gloo; independent armor durability");
        }

        private static void VerifyStreamedScopeCover(AarisCombatFeedbackHUD hud,
            AarisWeaponInventory inventory, Camera camera,
            CharacterController victimCapsule, AarisOfflineHealth victimHp,
            Vector3 calibration, AarisWeaponSpec spec)
        {
            var fixture = new GameObject("Long-range streamed cover test");
            fixture.SetActive(false);
            var streamer = fixture.AddComponent<AarisNearbyColliders>();
            var cover = new GameObject("Streamed house wall");
            cover.transform.SetParent(fixture.transform);
            cover.transform.position = calibration + new Vector3(0f, 1.25f, 75f);
            var box = cover.AddComponent<BoxCollider>();
            box.size = new Vector3(12f, 3f, .3f);
            var fields = typeof(AarisNearbyColliders);
            fields.GetField("obstacles", Private).SetValue(streamer, new Collider[] { box });
            fields.GetField("target", Private).SetValue(streamer, player.transform);
            var motorCover = player.GetType().GetField("nearbyColliders", Private);
            var directorCover = director.GetType().GetField("nearbyColliders", Private);
            object oldMotorCover = motorCover.GetValue(player);
            object oldDirectorCover = directorCover.GetValue(director);
            Vector3 previousPosition = victimCapsule.transform.position;
            try
            {
                victimCapsule.enabled = false;
                victimCapsule.transform.position = calibration + Vector3.forward * 120f;
                victimCapsule.enabled = true;
                camera.transform.LookAt(victimCapsule.transform.position + Vector3.up * 1.12f);
                if (!inventory.TryPickup(new AarisWeaponState(spec, 411u), out _))
                    throw new InvalidOperationException("STREAMED_COVER_RIFLE_MISSING");
                inventory.ToggleAim();
                Physics.SyncTransforms();
                ForceHudAimRefresh(hud);
                if (!(bool)Read(hud, "lastLock"))
                    throw new InvalidOperationException("CLEAR_LONG_RANGE_RED_LOCK_MISSING");

                motorCover.SetValue(player, streamer);
                directorCover.SetValue(director, streamer);
                fixture.SetActive(true);
                Physics.SyncTransforms();
                if (box.enabled)
                    throw new InvalidOperationException("STREAMED_WALL_COLLIDER_STILL_ACTIVE");
                // The fixture changes cover within the same Editor tick.
                // Make the scheduled sight check due while keeping the full
                // roster scan in the future. The real HUD must clear the lock.
                float now = Time.unscaledTime;
                float nextSight = (float)Read(hud, "nextLockedSightCheck");
                float nextScan = (float)Read(hud, "nextAimCheck");
                if (nextSight < now || nextSight - now > .046f || nextSight >= nextScan)
                    throw new InvalidOperationException("LOCKED_SIGHT_CHECK_BUDGET_INVALID");
                hud.GetType().GetField("nextLockedSightCheck", Private).SetValue(hud, now);
                hud.GetType().GetMethod("LateUpdate", Private).Invoke(hud, null);
                if ((bool)Read(hud, "lastLock"))
                    throw new InvalidOperationException("STREAMED_OUT_WALL_DID_NOT_BREAK_RED_LOCK");
                victimHp.RestoreHealth(200f);
                int ammo = inventory.Current.Magazine;
                if (!inventory.Current.TryFire(camera, player.gameObject) ||
                    inventory.Current.Magazine != ammo - 1 || victimHp.CurrentHealth != 200f)
                    throw new InvalidOperationException("STREAMED_OUT_WALL_ALLOWED_DAMAGE");
                Note("PASS streamed-out wall clears Red-Lock at the scheduled sight check and stops damage");
            }
            finally
            {
                motorCover.SetValue(player, oldMotorCover);
                directorCover.SetValue(director, oldDirectorCover);
                fixture.SetActive(false);
                Object.Destroy(fixture);
                victimCapsule.enabled = false;
                victimCapsule.transform.position = previousPosition;
                victimCapsule.enabled = true;
                camera.transform.LookAt(previousPosition + Vector3.up * 1.12f);
                Physics.SyncTransforms();
            }
        }

        private static bool ScopeCaptionMatches(Text caption, string expected) => CompactHud
            ? caption.text == string.Empty && !caption.gameObject.activeInHierarchy
            : caption.text == expected && caption.gameObject.activeInHierarchy;

        private static void ResetFixturePlayerMarker()
        {
            // Deterministic fixture shots share one Unity timestamp. Clear
            // only their prior presentation deadline so each real shot must
            // independently renew the original marker. Never used in Loaded.
            playerWeaponHud.GetType().GetField("hitMarkerUntil", Private).SetValue(playerWeaponHud, 0f);
            playerWeaponHud.GetType().GetField("criticalHitMarkerUntil", Private).SetValue(playerWeaponHud, 0f);
            preparedPlayerMarker.gameObject.SetActive(false);
        }

        private static void VerifyFixtureOutgoingHud(AarisCombatFeedbackHUD hud, Text[] prepared,
            int before, int maximumEvents, string context, string exactText = null)
        {
            VerifyPlayerHitMarker(0f, context);
            VerifyPooledDamagePopup(hud, prepared, before, maximumEvents, context, exactText);
        }

        private static void VerifyCompactHealth(AarisCombatFeedbackHUD hud, float expectedHp, string context)
        {
            var tactical = player.GetComponent<AarisOfflineTacticalHUD>();
            if (tactical == null || !tactical.isActiveAndEnabled)
                throw new InvalidOperationException("COMPACT_TACTICAL_HUD_MISSING_" + context);
            // Health events are authoritative immediately; the shipping ring
            // is drawn by Update. Invoke that production presentation phase
            // only in this deterministic Fixture, outside the Loaded capture.
            tactical.GetType().GetMethod("Update", Private).Invoke(tactical, null);
            var ring = (Image)Read(tactical, "healthRing");
            float expectedFill = Mathf.Round((expectedHp / health.MaximumHealth) * 50f) / 50f;
            if (health.CurrentHealth != expectedHp || ring == null || !ring.gameObject.activeInHierarchy ||
                !((Canvas)Read(tactical, "canvas")).enabled || ring.raycastTarget ||
                !ring.transform.IsChildOf((RectTransform)Read(tactical, "medkitButton")) ||
                ring.type != Image.Type.Filled || ring.fillMethod != Image.FillMethod.Radial360 ||
                Mathf.Abs(ring.fillAmount - expectedFill) > .001f)
                throw new InvalidOperationException("COMPACT_MEDKIT_HEALTH_RING_FAILED_" + context);
            var fill = (Image)Read(hud, "healthFill");
            var text = (Text)Read(hud, "healthText");
            float expectedWidth = 160f * expectedHp / health.MaximumHealth;
            float initialWidth = fill.rectTransform.sizeDelta.x;
            AdvanceHealthFill(hud, .04f);
            float interim = fill.rectTransform.sizeDelta.x;
            if (Mathf.Abs(initialWidth - expectedWidth) > .5f &&
                (interim <= Mathf.Min(initialWidth, expectedWidth) || interim >= Mathf.Max(initialWidth, expectedWidth)))
                throw new InvalidOperationException("COMPACT_HP_MISSING_ANIMATION_" + context);
            AdvanceHealthFill(hud, .5f);
            if (!((RectTransform)Read(hud, "healthSafeRoot")).gameObject.activeInHierarchy ||
                !text.isActiveAndEnabled || !fill.isActiveAndEnabled || fill.raycastTarget || text.raycastTarget ||
                text.text != "HP " + Mathf.CeilToInt(expectedHp) + " / 200" ||
                Mathf.Abs(fill.rectTransform.sizeDelta.x - expectedWidth) > .1f ||
                ((Text)Read(hud, "scopeText")).gameObject.activeInHierarchy ||
                ((Text)Read(hud, "hitDirection")).gameObject.activeSelf ||
                ((Image)Read(hud, "hitFlash")).gameObject.activeSelf)
                throw new InvalidOperationException("COMPACT_HP_OR_HUD_FAILED_" + context);
            var awareness = player.GetComponent<AarisTacticalAwareness>();
            if (awareness == null || !AarisTacticalAwareness.IsVisible ||
                !((RectTransform)Read(awareness, "radarRoot")).gameObject.activeInHierarchy)
                throw new InvalidOperationException("COMPACT_MINIMAP_NOT_VISIBLE_" + context);
            if (((Component)Read(awareness, "environmentDamage")).gameObject.activeInHierarchy)
                throw new InvalidOperationException("COMPACT_DIAGNOSTIC_TACTICAL_VISIBLE_environmentDamage");
            foreach (string name in new[] { "compassRoot", "enemyLayer", "huntGuide", "eliminationBadge", "headshotLabel", "bearingCanvas" })
                if (!ReferenceEquals(Read(awareness, name), null))
                    throw new InvalidOperationException("COMPACT_DIAGNOSTIC_TACTICAL_BUILT_" + name);
            foreach (string name in new[] { "edgeSounds", "feedRows", "compassTicks", "enemyCues" })
                foreach (Component item in (Array)Read(awareness, name))
                    if (!ReferenceEquals(item, null))
                        throw new InvalidOperationException("COMPACT_DIAGNOSTIC_POOL_BUILT_" + name);
            foreach (MaskableGraphic arc in (Array)Read(awareness, "damageArcs"))
                if (arc.raycastTarget)
                    throw new InvalidOperationException("COMPACT_ARC_BLOCKS_INPUT_" + context);
            Note("PASS shipping compact HP " + expectedHp.ToString("F0", CultureInfo.InvariantCulture) +
                " medkit ring=" + expectedFill.ToString("F2", CultureInfo.InvariantCulture) +
                " nonblocking, minimap visible, diagnostic overlays hidden; " + context);
        }

        private static void VerifyCompactIncomingFeedback(AarisCombatFeedbackHUD hud, GameObject attacker)
        {
            var awareness = player.GetComponent<AarisTacticalAwareness>();
            if (awareness == null) throw new InvalidOperationException("COMPACT_INCOMING_OWNER_MISSING");
            var arcs = (Array)Read(awareness, "damageArcs");
            var origins = (Vector3[])Read(awareness, "damageOrigins");
            var deadlines = (float[])Read(awareness, "damageUntil");
            int before = (int)Read(awareness, "damageCursor"), slot = before % arcs.Length;
            object originalArc = arcs.GetValue(slot);
            Vector3 origin = attacker.transform.position;
            health.ApplyDamage(25f, attacker);
            awareness.GetType().GetMethod("LateUpdate", Private).Invoke(awareness, null);
            if ((int)Read(awareness, "damageCursor") != before + 1 || origins[slot] != origin ||
                !ReferenceEquals(originalArc, ((Array)Read(awareness, "damageArcs")).GetValue(slot)) ||
                Mathf.Abs(deadlines[slot] - Time.time - .8f) > .002f)
                throw new InvalidOperationException("COMPACT_INCOMING_DAMAGE_STATE_FAILED");
            var arc = (MaskableGraphic)originalArc;
            Camera camera = player.AimCamera;
            Quaternion facing = camera.transform.rotation;
            Vector3 ray = origin - player.transform.position;
            float bearing = Mathf.Atan2(ray.x, ray.z) * Mathf.Rad2Deg;
            // A camera turn and its return within one map tick must both
            // change the same indicator, without another damage event.
            foreach (float yaw in new[] { 0f, 90f, -90f, 180f, 0f })
            {
                camera.transform.rotation = Quaternion.Euler(0f, yaw, 0f) * facing;
                awareness.GetType().GetMethod("LateUpdate", Private).Invoke(awareness, null);
                Vector3 view = camera.transform.forward;
                float angle = Mathf.Atan2(view.x, view.z) * Mathf.Rad2Deg - bearing;
                if (!arc.gameObject.activeInHierarchy || arc.canvasRenderer.GetAlpha() < .99f ||
                    Mathf.Abs(Mathf.DeltaAngle(angle, arc.rectTransform.localEulerAngles.z)) > 1f)
                    throw new InvalidOperationException("COMPACT_ARC_DID_NOT_TRACK_CAMERA_" + yaw);
            }
            VerifyCompactHealth(hud, 175f, "real incoming damage");
            float previousDeadline = deadlines[slot];
            health.ApplyDamage(1f, player.gameObject);
            awareness.GetType().GetMethod("LateUpdate", Private).Invoke(awareness, null);
            if ((int)Read(awareness, "damageCursor") != before + 1 || origins[slot] != origin ||
                deadlines[slot] != previousDeadline ||
                Mathf.Abs((float)Read(awareness, "environmentDamageUntil") - Time.time - .8f) > .002f)
                throw new InvalidOperationException("COMPACT_SELF_DAMAGE_CREATED_ENEMY_BEARING");
            VerifyCompactHealth(hud, 174f, "self damage preserves directional state");
            health.RestoreHealth(26f);
            VerifyCompactHealth(hud, 200f, "authoritative healing");
            health.ApplyDamage(151f, player.gameObject);
            VerifyCompactHealth(hud, 49f, "low health");
            if (!(bool)Read(hud, "lowHealth") || ((Image)Read(hud, "healthFill")).color.g > .3f)
                throw new InvalidOperationException("COMPACT_LOW_HP_WARNING_MISSING");
            health.RestoreHealth(151f);
            VerifyCompactHealth(hud, 200f, "recovery");
            if ((bool)Read(hud, "lowHealth") || ((Image)Read(hud, "healthFill")).canvasRenderer.GetAlpha() < .99f)
                throw new InvalidOperationException("COMPACT_LOW_HP_WARNING_STUCK");
            Note("PASS compact HP bar, medkit ring, low HP recovery and camera-relative damage arc");
        }

        private static void VerifyPooledDamagePopup(AarisCombatFeedbackHUD hud, Text[] prepared,
            int before, int maximumEvents, string context, string exactText = null)
        {
            var numbers = (Text[])Read(hud, "numbers");
            var deadlines = (float[])Read(hud, "numberUntil");
            int after = (int)Read(hud, "numberIndex");
            int capacity = prepared.Length;
            if (numbers.Length != capacity || deadlines.Length != capacity ||
                before < 0 || before >= capacity || after < 0 || after >= capacity ||
                maximumEvents >= capacity)
                throw new InvalidOperationException("DAMAGE_POPUP_POOL_CONTRACT_" + context +
                    " before=" + before + " after=" + after + " capacity=" + capacity + " maxEvents=" + maximumEvents);
            // The cursor identifies the next reusable slot and wraps at the
            // fixed capacity. Each authored gun emits fewer than 16 pellets.
            int advanced = (after - before + capacity) % capacity;
            if (advanced < 1 || advanced > maximumEvents)
                throw new InvalidOperationException("DAMAGE_POPUP_RING_DID_NOT_ADVANCE_" + context +
                    " before=" + before + " after=" + after + " advanced=" + advanced);
            for (int i = 0; i < advanced; i++)
            {
                int slot = (before + i) % capacity;
                Text label = numbers[slot];
                float lifetime = deadlines[slot] - Time.unscaledTime;
                if (!ReferenceEquals(label, prepared[slot]) || label == null ||
                    !label.gameObject.activeInHierarchy || label.canvasRenderer.GetAlpha() < .99f ||
                    Mathf.Abs(lifetime - .78f) > .002f ||
                    !int.TryParse(label.text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ||
                    value < 1 || value > 500 || exactText != null && label.text != exactText)
                    throw new InvalidOperationException("DAMAGE_POPUP_REUSE_OR_LIFETIME_" + context +
                        " slot=" + slot + " text=" + (label != null ? label.text : "<missing>") +
                        " lifetime=" + lifetime + " reused=" + ReferenceEquals(label, prepared[slot]));
            }
        }

        private static void AdvanceHealthFill(AarisCombatFeedbackHUD hud, float seconds)
        {
            hud.GetType().GetMethod("UpdateHealthFill", Private).Invoke(hud,
                new object[] { seconds });
        }

        private static void ForceHudAimRefresh(AarisCombatFeedbackHUD hud)
        {
            var field = hud.GetType().GetField("nextAimCheck", Private);
            var update = hud.GetType().GetMethod("LateUpdate", Private);
            if (field == null || update == null)
                throw new InvalidOperationException("COMBAT_HUD_AIM_REFRESH_MISSING");
            field.SetValue(hud, -1f);
            update.Invoke(hud, null);
        }

        private static bool IsAlive(Component bot)
        {
            var property = bot.GetType().GetProperty("IsAlive",
                BindingFlags.Instance | BindingFlags.Public);
            return property != null && (bool)property.GetValue(bot);
        }

        private static bool HasVisibleBody(Component bot)
        {
            var property = bot.GetType().GetProperty("HasVisibleBody",
                BindingFlags.Instance | BindingFlags.NonPublic);
            return property != null && (bool)property.GetValue(bot);
        }

        private static void TrackDamage(AarisOfflineHealth receiver,
            float amount, GameObject source)
        {
            incomingDamageFrame = -1;
            incomingDamageSource = null;
            if (capture == null || capture.CurrentPhase != CapturePhase.Loaded ||
                receiver != health || amount <= 0f) return;
            incomingDamageFrame = Time.frameCount;
            incomingDamageRevision = receiver.DamageRevision;
            incomingDamageAmount = amount;
            incomingDamageSource = source;
        }

        private static void TrackDamageNotice(AarisOfflineHealth receiver, AarisDamageNotice notice)
        {
            if (capture == null || capture.CurrentPhase != CapturePhase.Loaded ||
                receiver != health || notice.Amount <= 0f) return;
            bool paired = incomingDamageFrame == Time.frameCount &&
                incomingDamageRevision == receiver.DamageRevision &&
                Mathf.Approximately(incomingDamageAmount, notice.Amount);
            if (paired && IsMeasuredRivalDamage(capture.CurrentPhase, notice.Kind, incomingDamageSource))
                damageEvents++;
            else ignoredLoadedDamageEvents++;
            incomingDamageFrame = -1;
            incomingDamageSource = null;
        }

        private static bool IsMeasuredRivalDamage(CapturePhase phase, AarisDamageKind kind, GameObject source)
        {
            if (phase != CapturePhase.Loaded || source == null || rivalObservations == null ||
                (kind != AarisDamageKind.Bullet && kind != AarisDamageKind.Explosion)) return false;
            for (int i = 0; i < rivalObservations.Length; i++)
                if (rivalObservations[i].source == source) return true;
            return false;
        }

        private static void VerifyIncomingDamageControls()
        {
            GameObject original = null;
            for (int i = 0; i < rivalObservations.Length && original == null; i++)
                original = rivalObservations[i].source;
            if (original == null ||
                !IsMeasuredRivalDamage(CapturePhase.Loaded, AarisDamageKind.Bullet, original) ||
                !IsMeasuredRivalDamage(CapturePhase.Loaded, AarisDamageKind.Explosion, original) ||
                IsMeasuredRivalDamage(CapturePhase.LoadedWarmup, AarisDamageKind.Bullet, original) ||
                IsMeasuredRivalDamage(CapturePhase.Spawn, AarisDamageKind.Bullet, original) ||
                IsMeasuredRivalDamage(CapturePhase.Fixture, AarisDamageKind.Bullet, original) ||
                IsMeasuredRivalDamage(CapturePhase.Drain, AarisDamageKind.Bullet, original) ||
                IsMeasuredRivalDamage(CapturePhase.Loaded, AarisDamageKind.Environment, original) ||
                IsMeasuredRivalDamage(CapturePhase.Loaded, AarisDamageKind.Impact, original) ||
                IsMeasuredRivalDamage(CapturePhase.Loaded, AarisDamageKind.Bullet, null) ||
                IsMeasuredRivalDamage(CapturePhase.Loaded, AarisDamageKind.Bullet, player.gameObject) ||
                IsMeasuredRivalDamage(CapturePhase.Loaded, AarisDamageKind.Bullet, director.gameObject))
                throw new InvalidOperationException("INCOMING_DAMAGE_SOURCE_OR_WINDOW_NEGATIVE_CONTROL_FAILED");
            Note("PASS incoming-damage original-roster, source, kind and measurement-window controls; no HP injected");
        }

        private static string Stats(CapturePhase phase, bool intervals)
        {
            // Only called after leaving the measured phase. Raw samples stay
            // intact; sorting a copied summary cannot create a capture spike.
            var values = new List<float>(capture.Samples.CountIn(phase));
            for (int i = 0; i < capture.Samples.Count; i++)
            {
                var row = capture.Samples[i];
                float value = intervals ? row.intervalMs : row.cpuMs;
                if (row.phase == phase && value > 0f) values.Add(value);
            }
            if (values.Count == 0) return "UNAVAILABLE";
            values.Sort();
            double total = 0;
            foreach (float value in values) total += value;
            int p95 = Mathf.Clamp(Mathf.CeilToInt(values.Count * .95f) - 1, 0, values.Count - 1);
            int p99 = Mathf.Clamp(Mathf.CeilToInt(values.Count * .99f) - 1, 0, values.Count - 1);
            return "frames=" + values.Count + " mean=" +
                (total / values.Count).ToString("F3", CultureInfo.InvariantCulture) +
                "ms p95=" + values[p95].ToString("F3", CultureInfo.InvariantCulture) +
                "ms p99=" + values[p99].ToString("F3", CultureInfo.InvariantCulture) +
                "ms max=" + values[values.Count - 1].ToString("F3", CultureInfo.InvariantCulture) + "ms";
        }

        private static string GcStats(CapturePhase phase)
        {
            long total = 0, peak = 0;
            int count = 0;
            for (int i = 0; i < capture.Samples.Count; i++)
            {
                var row = capture.Samples[i];
                if (row.phase != phase || row.totalGc < 0) continue;
                count++; total += row.totalGc; peak = Math.Max(peak, row.totalGc);
            }
            return count == 0 ? "UNAVAILABLE" : "frames=" + count + " mean=" +
                (total / (double)count).ToString("F1", CultureInfo.InvariantCulture) +
                "B/frame max=" + peak + "B/frame";
        }

        private static string ScopeBytes(long bytes) =>
            bytes < 0 ? "UNAVAILABLE" : bytes.ToString(CultureInfo.InvariantCulture);

        private static void ReportCapture()
        {
            Note("CAPTURE_SCOPE=unadjusted complete Editor frame counters; includes Editor, game and QA control");
            Note("CAPTURE_ALIGNMENT=previous PostLateUpdate footprint plus same-frame late Editor marks paired with next EarlyUpdate last-complete counters");
            Note("CAPTURE_EVENT_BITS=SHOT:2 HIT:128 KILL:256 LOOT:512 BOT_WAKE:1024 DAMAGE_TEXT_ACTIVE:2048");
            Note("CAPTURE_NARROW_COUNTER=positively-calibrated-native-GC.Alloc-events; unsupported CLR byte counter is UNAVAILABLE");
            Note("CAPTURE_OBSERVER_GC_ALLOC_EVENTS=" + capture.TotalObserverAllocations +
                " PEAK=" + capture.PeakObserverAllocations + " SAMPLES=" + capture.ObserverSamples);
            Note("CAPTURE_OBSERVER_GC_BYTES=" + ScopeBytes(capture.ScopeByteCounterSupported ? capture.TotalObserverGc : -1) +
                " PEAK=" + ScopeBytes(capture.ScopeByteCounterSupported ? capture.PeakObserverGc : -1));
            Note("CAPTURE_CONTROLLER_PEAK_GC_ALLOC_EVENTS=" + capture.PeakControllerAllocations +
                " BYTES=" + ScopeBytes(capture.ScopeByteCounterSupported ? capture.PeakControllerGc : -1) +
                " LIMIT=QA control callbacks including production TryFire, synchronous hit/kill callbacks, healing and fixtures; not subtracted from frame totals");
            Note("CONTROLLER_WALL_MS=elapsed callback including synchronous gameplay and allocation meter; " +
                "UNAVAILABLE when no matching callback was recorded; raw timings unchanged");
            Note("CAPTURE_ROWS=" + capture.Samples.Count + " CAPACITY=" + capture.Samples.Capacity +
                " OVERFLOW=" + capture.Samples.Overflowed + " FRAME_GAPS=" + capture.FrameGaps +
                " MEASURED_FRAME_GAPS=" + capture.MeasuredFrameGaps +
                " COUNTER_UNAVAILABLE=" + capture.CounterUnavailableFrames);
            int[] bits = { 2, 128, 256, 512, 1024, AarisCombatSoakFrameCapture.DamageTextActive };
            string[] names = { "SHOT", "HIT", "KILL", "LOOT", "BOT_WAKE", "DAMAGE_TEXT_ACTIVE" };
            foreach (CapturePhase phase in new[] { CapturePhase.Spawn, CapturePhase.Loaded, CapturePhase.Fixture, CapturePhase.Drain })
                for (int index = 0; index < bits.Length; index++)
                {
                    int eventFrames = 0, followingFrames = 0, spikes = 0;
                    long peak = 0;
                    for (int i = 0; i < capture.Samples.Count; i++)
                    {
                        var row = capture.Samples[i];
                        if (row.phase != phase) continue;
                        bool happened = (row.events & bits[index]) != 0;
                        bool following = (row.precedingEvents & bits[index]) != 0;
                        if (happened) eventFrames++;
                        if (following) followingFrames++;
                        if (!happened && !following) continue;
                        peak = Math.Max(peak, row.totalGc);
                        if (row.cpuMs > 20f || row.intervalMs > 20f) spikes++;
                    }
                    Note("EVENT_CAPTURE " + phase + " " + names[index] + " event_frames=" + eventFrames +
                        " following_frames=" + followingFrames + " raw_gc_peak=" + peak +
                        " over_20ms=" + spikes + " coverage=" +
                        (eventFrames + followingFrames > 0 ? "observed" : "not_observed"));
                }
        }

        private static void Fail(string failure)
        {
            Note("RESULT=FAIL " + failure);
            Complete(1);
        }

        private static void Complete(int code)
        {
            // Let current-frame UI/native work and three following frames be
            // observed before exporting. No artificial GC subtraction or
            // immediate process exit can hide the aftermath of the last hit.
            if (stage == 6) pendingExit = Math.Max(pendingExit, code);
            else
            {
                pendingExit = code;
                finishAfterFrame = Time.frameCount + 5;
                stage = 6;
            }
            if (code != 0 && failedDrainDeadline <= 0d)
                failedDrainDeadline = EditorApplication.timeSinceStartup + 5d;
            if (!EditorApplication.isPlaying || capture == null) FinishNow();
        }

        private static void FinishNow()
        {
            int code = hadRuntimeError ? 1 : pendingExit;
            try { RestoreSpawnHealth(false); }
            catch (Exception ex)
            {
                code = 1;
                Note("SPAWN_HEALTH_CLEANUP=FAIL " + ex.GetType().Name + " " + ex.Message);
            }
            if (capture != null)
            {
                capture.Dispose();
                try
                {
                    ReportCapture();
                    capture.WriteCsv(Path.Combine(DirectoryPath, "frame-capture.csv"));
                    capture.AssertMeasurementIntegrity();
                    if (rosterObservationAllocations != 0 || rosterObservationGc > 0)
                        throw new InvalidOperationException("ROSTER_OBSERVER_ALLOCATED");
                }
                catch (Exception ex)
                {
                    code = 1;
                    Note("CAPTURE_VALIDATION=FAIL " + ex.GetType().Name + " " + ex.Message);
                }
                capture = null;
            }
            if (rosterAllocationScope != null) { rosterAllocationScope.Dispose(); rosterAllocationScope = null; }
            // FinishNow may run inside the measured controller callback. Its
            // finally block stops/disposes that scope after its last recording.
            if (controllerAllocationScope != null && !controllerAllocationScope.IsRunning)
            { controllerAllocationScope.Dispose(); controllerAllocationScope = null; }
            if (health != null)
            {
                health.Damaged -= TrackDamage;
                health.DamageReceived -= TrackDamageNotice;
            }
            if (rivalObservations != null)
                for (int i = 0; i < rivalObservations.Length; i++)
                    if (rivalObservations[i].health != null)
                    {
                        rivalObservations[i].health.Damaged -= TrackPlayerOutgoingDamage;
                        rivalObservations[i].health.Died -= TrackPlayerOutgoingDeath;
                    }
            // Do not unpause an ended/dead match while reporting a setup
            // failure. Exit Play Mode with its terminal state still intact.
            if ((health == null || !health.IsDead) &&
                (setupMatchEnd == null || !setupMatchEnd.IsFinished))
                Time.timeScale = previousTimeScale > 0 ? previousTimeScale : 1f;
            if (previousFixedDelta > 0) Time.fixedDeltaTime = previousFixedDelta;
            Note("RESULT=" + (code == 0 ? "PASS" : "FAIL"));
            SessionState.SetInt(SessionExit, code);
            finishRequested = true;
            SessionState.SetBool(SessionFinish, true);
            if (EditorApplication.isPlaying) EditorApplication.isPlaying = false;
        }
    }
}
#endif
