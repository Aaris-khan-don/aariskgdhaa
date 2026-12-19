#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Unity.Profiling;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Dedicated native Play Mode acceptance on the exported production scene.
    /// Test fixtures exist only in Play Mode. No source scene or asset is saved.
    /// </summary>
    [InitializeOnLoad]
    public static partial class AarisTacticalSystemsAcceptanceQA
    {
        private const string Key = "AarisTacticalSystemsAcceptanceQA";
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.Public | BindingFlags.NonPublic;
        private const int FrameCapacity = 32768;
        private static readonly double[] frameSamples = new double[FrameCapacity];
        private static readonly double[] mainSamples = new double[FrameCapacity];
        private static readonly double[] gcSamples = new double[FrameCapacity];
        private static readonly Vector3[] rivalOrigins = new Vector3[100];
        private static readonly Component[] seenRivals = new Component[100];
        private static readonly AarisOfflineHealth[] rivalHealth = new AarisOfflineHealth[100];
        private static byte[] measuredStrategicKinds;
        private static float[] measuredStrategicUntil;
        private static int inspectedPacingTick, peakPressureReservations;
        private static readonly Object[] retiredObjects = new Object[10];
        private static Evidence report;
        private static string folder;
        private static string startupFailure, startupFailureStack;
        private static bool active, finishing, runtimeError, noticesBound, editorSearchStartupDisabled;
        private static int phase, lastFrame = -1, initialFrame, frameCount, nativeTicksAtStart;
        private static int progressPhase = -1;
        private static double bootWallStarted, nextReadinessHeartbeat, lastNativeFrameAt;
        private static int queuedNativeFrameRequests;
        private static bool previousRunInBackground;
        private static bool HeadlessSimulation => Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_RENDERING") == "headless";
        private static string pendingScreenshot;
        private static bool screenshotCaptureIssued;
        private static float screenshotCaptureIssuedAt;
        private static int screenshotCaptureIssuedFrame;
        private static string screenshotRequestUtc, screenshotCaptureUtc;
        private static float screenshotRequestedAt;
        private static int screenshotRequestedFrame, resultScreenshotMatch, tacticalActionStep, wallsBeforeDeployment;
        private static readonly string[] PhaseNames = { "world_boot", "freefall", "canopy", "native_touchdown",
            "sound_damage", "sound_expiry", "100_rival_population", "profile_warmup", "measured_profile",
            "supply_flight", "supply_pickup", "native_movement", "grenade_gloo", "result_screen", "scene_reload", "rival_supply_arrival",
            "sound_producers", "compound_pickup_samples", "buffered_action_cancellation", "stance_weapon_transitions", "presentation_supply", "medical_pool_admission", "map_hud", "map_hud_restart" };
        private static float phaseStarted, sampleStarted, nextSound, sampleSeconds;
        private static float priorTimeScale, priorFixedDelta, previousDropHeight, descentTravel;
        private static int descentFrames, worldLoads, launchLoads, worldUnloads;
        private static int lastSpawned, playerIdBeforeRestart, directorIdBeforeRestart;
        private static float movementStarted, movementLastProgress, movementBestZ;
        private static bool movementCorner;
        private static GameObject landingSupport, fixture, soundActor, damageActor;
        private static Vector3 naturalGroundPosition, movementOrigin;
        private static AarisThirdPersonPlayer motor;
        private static CharacterController capsule;
        private static AarisOfflineBRDirector director;
        private static AarisTacticalAirdrop supply;
        private static AarisOfflineDrop drop;
        private static AarisOfflineHealth health;
        private static AarisOfflineTacticalHUD tactical;
        private static AarisTacticalAwareness awareness;
        private static AarisGrenadeTrajectory trajectory;
        private static AarisOfflineGlooWall gloo;
        private static AarisWeaponInventory inventory;
        private static AarisBattleActions battle;
        private static AarisOfflineMatchEnd matchEnd;
        private static Array rivals;
        private static Component supplyRival;
        private static Vector3 supplyRivalStart;
        private static int supplyRivalFrames, supplyRivalSlot, supplyRivalExpectedMedkits;
        private static AarisDamageNotice lastNotice;
        private static int noticeCount;
        private static ProfilerRecorder mainRecorder, gcRecorder, directorRecorder, soundRecorder, publishRecorder;

        [Serializable] private sealed class Case
        {
            public string name, detail;
            public bool passed;
        }

        [Serializable] private sealed class Distribution
        {
            public int samples;
            public double mean, p95, p99, maximum;
        }

        [Serializable] private sealed class Evidence
        {
            public string result = "RUNNING", unity, sourceCommit, utcStarted, utcFinished, failure, failureStack;
            public string environment, graphicsDevice, graphicsAPI;
            public string renderingScope;
            public string scope = "Actual Unity Linux Editor Play Mode on the saved production world and native PhysX fixtures. " +
                "A drop deadline is requested through the production scheduler without waiting 105 seconds; " +
                "aircraft and supply descent then advance through real Update frames. " +
                "Movement fixture relocation is test setup, never Match Director behavior. " +
                "After actual player cargo pickup, a production supply receipt at the same validated landing point tests " +
                "an assigned rival walking its last six metres with target selection held quiet for the isolated arrival fixture. " +
                "Frame/GC measurements include Editor overhead; renderingScope states whether rasterization was enabled. No Android device or player build.";
            public string workload = "Controlled stress window: all 100 genuinely spawned rival slots remain alive at 1,000,000 fixture HP each. " +
                "One-time health changes are applied as each real actor spawns, outside the sample; original maximum/current values restore afterward. " +
                "No per-frame rival healing, synthetic actor, suppressed damage, disabled AI, altered LOS/ammo/cadence or modified movement method. " +
                "Health-dependent survival choices may differ because of the disclosed durability fixture; this is not a natural-match pacing result. " +
                "Normal distance virtualization is retained, so this is 100 logical rivals, not 100 full PhysX/rendered bodies. " +
                "one audible synthetic event every 0.2 seconds keeps the pooled tactical HUD working. " +
                "Active marker invocations are measured separately from their amortized per-frame cost. " +
                "The automation restores observer health below 70%; fixtureHealthRestores exposes those ordinary API calls.";
            public bool actualPlayMode, androidDeviceTested, androidPlayerBuilt, editorSearchStartupDisabled, presentationOnly;
            public string editorEnvironment = "Dedicated batch process only: Editor Search startup indexing disabled in memory; " +
                "GameView is configured only for graphics runs. No EditorPrefs or Search/GameView settings are saved. " +
                "All runtime Error, Exception and Assert messages remain fatal.";
            public int matchesObserved, completedRestarts, worldLoads, launchLoads, worldUnloads;
            public int spawnedRivals, aliveAtSampleStart, aliveAtSampleEnd, strategicOrders, peakPressureReservations;
            public int measuredFrames, actualPacingTicks, actualSoundTicks, supplyDescentFrames, fixtureHealthRestores;
            public int screenWidth, screenHeight;
            public float matchElapsedAtSampleStart, matchElapsedAtSampleEnd;
            public float timeScaleDuringSample;
            public Vector3 observerAtSampleStart, observerAtSampleEnd;
            public int measuredObserverHealthRestores, measuredDeaths, measuredBulletDeaths, measuredEnvironmentDeaths;
            public int measuredExplosionDeaths, measuredImpactDeaths, measuredUnclassifiedDeaths, measuredRivalAttributedDeaths;
            public int supplyAudioDispatches, supplyAudioTrackedPositions, supplyAudioVoiceSlot;
            public int stressRivalHealthFixtures, stressRivalHealthRestored;
            public int virtualBodiesAtSampleStart, virtualBodiesAtSampleEnd, dormantAtSampleStart, dormantAtSampleEnd;
            public int cameraVisibleBodiesAtSampleStart, cameraVisibleBodiesAtSampleEnd, enabledCapsulesAtSampleStart, enabledCapsulesAtSampleEnd;
            public string measurementSources = "Frame ms: Time.unscaledDeltaTime*1000. Main Thread ms: Unity Internal/Main Thread " +
                "ProfilerRecorder.LastValue nanoseconds/1e6, includes Editor pacing/waits. GC bytes/frame: Unity Memory/GC Allocated In Frame " +
                "ProfilerRecorder.LastValue, whole Editor/Unity/world/fixture, not an isolated-system allocation counter. " +
                "Script markers: current-thread individual invocations, without idle-frame zeros; nanoseconds/1e6. " +
                "Death classification uses the production immutable DamageReceived.Kind; generic virtual rival hits may be Impact. " +
                "Measured rival-attributed deaths independently use KillingAttacker identity. " +
                "Death-observer callbacks and the observer's ordinary healing API are included in whole-scene CPU/GC costs.";
            public string markerObservationSources = "Marker CSV observation columns record the first QA poll at which each " +
                "sample index was available: Time.frameCount and the associated zero-based frame CSV row. " +
                "pre_frame uses row -1 before frame recording; sample polls immediately before its row; after_stop marks a final drain " +
                "and references the last recorded row. These are first-observed frames, not invocation timestamps. " +
                "ProfilerRecorder flushes and LastValue counters can be delayed; a shared observed row does not prove execution-frame " +
                "alignment, causation or a GC pause (gc_bytes measures allocated bytes). Values and percentiles retain every sample. " +
                "Fixed observation arrays are initialized before sampling; polling is included in whole-Editor CPU timings.";
            public int queuedNativeFrameRequests;
            public string lastReadiness;
            public List<string> screenshots = new List<string>();
            public List<string> renderedChecksNotExecuted = new List<string>();
            public List<CompoundEvidence> physicalCompoundSamples = new List<CompoundEvidence>();
            public List<CompoundGenerationEvidence> compoundGenerations = new List<CompoundGenerationEvidence>();
            public int authoredResidentialRoots, staticCompoundPacks, runtimeCompoundPacks;
            public int fullPoolTargetCandidate;
            public float fullPoolTargetMetres, fullPoolOldFarthestMetres, fullPoolAdmissionSeconds;
            public Vector3 fullPoolStart, fullPoolApproach;
            public double sampleSeconds, directorCpuMsPerFrame, soundCpuMsPerFrame, soundPublishGcTotalBytes;
            public Distribution frameMs, mainThreadMs, gcBytesPerFrame, directorTickMs, soundTickMs, publishTickMs;
            public List<Case> cases = new List<Case>();
        }

        static AarisTacticalSystemsAcceptanceQA()
        {
            // Unity 6000.3 SearchInit schedules its startup indexer after
            // InitializeOnLoad classes. Disable that existing Editor option
            // only inside this explicitly requested native QA process. Its
            // default-index lookup throws in an exported headless project;
            // no gameplay exception is filtered or downgraded.
            if (Application.isBatchMode && !string.IsNullOrEmpty(
                Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_DIR")))
                DisableEditorStartupIndexing();
            EditorApplication.update += Tick;
            Application.logMessageReceived += Log;
            InstallPresentationHooks();
        }

        public static void Run()
        {
            Require(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode &&
                !EditorApplication.isCompiling, "DEDICATED_IDLE_BATCH_EDITOR_REQUIRED");
            Require(Application.unityVersion == "6000.3.26f1", "EXACT_UNITY_VERSION_REQUIRED");
            Require(editorSearchStartupDisabled, "DEDICATED_QA_EDITOR_ENVIRONMENT_NOT_CONFIGURED");
            string requested = Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_DIR");
            folder = Path.GetFullPath(string.IsNullOrWhiteSpace(requested) ? "/tmp/aaris-tactical-systems-qa" : requested);
            Require(folder.StartsWith("/tmp/", StringComparison.Ordinal), "OUTPUT_MUST_REMAIN_UNDER_TMP");
            Directory.CreateDirectory(folder);
            WritePrePlayProgress("preplay_setup");
            if (PresentationOnly) AarisNativePresentationIsolation.PrepareBeforeSceneOpen(folder);
            if (MobileHudRequested)
                foreach (var view in Resources.FindObjectsOfTypeAll<SceneView>())
                    if (view != null) view.Close();
            if (!HeadlessSimulation) ConfigureLandscapeGameView();
            SessionState.SetString(Key + ".folder", folder);
            SessionState.SetBool(Key + ".start", true);
            SessionState.SetBool(Key + ".running", false);
            SessionState.SetBool(Key + ".finish", false);
            SessionState.SetInt(Key + ".exit", 1);
            SessionState.SetFloat(Key + ".deadline", (float)EditorApplication.timeSinceStartup + 1000f);
        }

        private static void WritePrePlayProgress(string stage)
        {
            // This sentinel exists before any GameView or loaded-scene repaint.
            // The outer process watchdog can therefore diagnose a native render
            // fence even when managed EditorApplication.update cannot resume.
            File.AppendAllText(Path.Combine(folder, "progress.txt"), DateTime.UtcNow.ToString("O") +
                " phase=" + stage + " match=0 cases=0\n");
            File.AppendAllText(Path.Combine(folder, "readiness.txt"), DateTime.UtcNow.ToString("O") +
                " phase=" + stage + " frame=" + Time.frameCount + " playing=" + EditorApplication.isPlaying +
                " paused=" + EditorApplication.isPaused + " scene=" + SceneManager.GetActiveScene().path + "\n");
        }

        private static Type EditorType(string name)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type type = assembly.GetType(name, false);
                if (type != null) return type;
            }
            throw new TypeLoadException(name);
        }

        private static void DisableEditorStartupIndexing()
        {
            // API verified against the matching 6000.3 reference source:
            // https://github.com/Unity-Technologies/UnityCsReference/blob/6000.3/Modules/QuickSearch/Editor/SearchInit.cs
            // SearchSettings.Save is deliberately never called.
            var settings = EditorType("UnityEditor.Search.SearchSettings");
            var setting = settings.GetProperty("indexOnEditorStartup", Members);
            Require(setting != null && setting.CanWrite, "EDITOR_SEARCH_STARTUP_SETTING_UNAVAILABLE");
            setting.SetValue(null, false);
            editorSearchStartupDisabled = !(bool)setting.GetValue(null);
        }

        internal static void ConfigureLandscapeGameView()
        {
            // Fixed render resolution is distinct from Xvfb desktop dimensions.
            // These Editor objects survive the one Play Mode domain reload;
            // choosing an existing size prevents duplicate temporary entries.
            Type sizesType = EditorType("UnityEditor.GameViewSizes");
            var instance = sizesType.BaseType.GetProperty("instance", BindingFlags.Public | BindingFlags.Static);
            Require(instance != null, "GAMEVIEW_SIZE_SINGLETON_UNAVAILABLE");
            object sizes = instance.GetValue(null);
            object group = sizesType.GetProperty("currentGroup", Members).GetValue(sizes);
            int total = (int)Call(group, "GetTotalCount"), selected = -1;
            for (int i = 0; i < total; i++)
            {
                object size = Call(group, "GetGameViewSize", i);
                if ((int)Read(size, "width") == LandscapeWidth && (int)Read(size, "height") == 720 &&
                    Read(size, "sizeType").ToString() == "FixedResolution") { selected = i; break; }
            }
            if (selected < 0)
            {
                Type sizeType = EditorType("UnityEditor.GameViewSize");
                object kind = Enum.Parse(EditorType("UnityEditor.GameViewSizeType"), "FixedResolution");
                object fixedSize = Activator.CreateInstance(sizeType, Members, null,
                    new object[] { kind, LandscapeWidth, 720, "Aaris native QA landscape" }, CultureInfo.InvariantCulture);
                Call(group, "AddCustomSize", fixedSize);
                selected = (int)Call(group, "GetTotalCount") - 1;
            }
            Type gameViewType = EditorType("UnityEditor.GameView");
            EditorWindow view = EditorWindow.GetWindow(gameViewType, false, "Aaris native QA", false);
            view.position = new Rect(0f, 0f, 1100f, 650f);
            Call(view, "SizeSelectionCallback", selected, null);
            view.Focus(); view.Repaint();
        }

        private static void Require(bool pass, string reason)
        {
            if (!pass) throw new InvalidOperationException(reason);
        }

        private static object Read(object target, string member)
        {
            Type type = target as Type ?? target.GetType();
            var field = type.GetField(member, Members);
            if (field != null) return field.GetValue(target is Type ? null : target);
            var property = type.GetProperty(member, Members);
            if (property != null) return property.GetValue(target is Type ? null : target);
            throw new MissingMemberException(type.FullName, member);
        }

        private static void Set(object target, string member, object value)
        {
            var field = target.GetType().GetField(member, Members);
            Require(field != null, "FIXTURE_FIELD_MISSING_" + member);
            field.SetValue(target, value);
        }

        private static object Call(object target, string method, params object[] args)
        {
            Type type = target as Type ?? target.GetType();
            var member = type.GetMethod(method, Members);
            Require(member != null, "FIXTURE_METHOD_MISSING_" + method);
            return member.Invoke(target is Type ? null : target, args);
        }

        private static void Check(bool pass, string name, string detail = "")
        {
            report.cases.Add(new Case { name = name, passed = pass, detail = detail });
            if (!pass) throw new InvalidOperationException(name + ": " + detail);
        }

        private static void Log(string message, string stack, LogType kind)
        {
            if (finishing || (!active && !SessionState.GetBool(Key + ".running", false)) ||
                (kind != LogType.Error && kind != LogType.Exception && kind != LogType.Assert)) return;
            runtimeError = true;
            if (report == null && string.IsNullOrEmpty(startupFailure))
            {
                startupFailure = kind + ": " + message;
                startupFailureStack = stack;
            }
            if (report != null && string.IsNullOrEmpty(report.failure))
            {
                report.failure = kind + ": " + message;
                report.failureStack = stack;
            }
        }

        private static void Loaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.path == AarisMatchLoading.WorldScenePath) worldLoads++;
            if (scene.path == AarisMatchLoading.LaunchScenePath) launchLoads++;
        }

        private static void Unloaded(Scene scene)
        {
            if (scene.path == AarisMatchLoading.WorldScenePath) worldUnloads++;
        }

        private static void Tick()
        {
            if (SessionState.GetBool(Key + ".finish", false))
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Key + ".finish", false);
                SessionState.SetBool(Key + ".running", false);
                if (PresentationOnly && !AarisNativePresentationIsolation.FinalizeAfterPlayMode())
                    SessionState.SetInt(Key + ".exit", 1);
                EditorApplication.Exit(SessionState.GetInt(Key + ".exit", 1));
                return;
            }
            if (SessionState.GetBool(Key + ".start", false))
            {
                if (EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Key + ".start", false);
                WritePrePlayProgress("preplay_scene");
                if (PresentationOnly) AarisNativePresentationIsolation.CloseBackgroundViews();
                EditorSceneManager.OpenScene(AarisMatchLoading.WorldScenePath, OpenSceneMode.Single);
                WritePrePlayProgress("preplay_enter");
                SessionState.SetBool(Key + ".running", true);
                EditorApplication.isPlaying = true;
                return;
            }
            if (finishing || !SessionState.GetBool(Key + ".running", false) || !EditorApplication.isPlaying) return;
            try
            {
                if (!active) BeginRuntime();
                // Wall-clock liveness checks precede every native-frame and
                // component early return. A batch Editor cannot silently wait
                // forever with a frozen frame counter or an absent camera.
                Require(EditorApplication.timeSinceStartup <= SessionState.GetFloat(Key + ".deadline", 0f), "ACCEPTANCE_DEADLINE");
                Require(!runtimeError, report.failure ?? "RUNTIME_ERROR");
                if (phase != 7 && phase != 8 && EditorApplication.timeSinceStartup >= nextReadinessHeartbeat)
                    WriteReadinessHeartbeat();
                Require(!EditorApplication.isPaused, "NATIVE_EDITOR_UNEXPECTEDLY_PAUSED");
                if (phase == 0 && EditorApplication.timeSinceStartup - bootWallStarted >= 100d)
                    throw new InvalidOperationException("WORLD_COMPONENT_BOOT_WALL_TIMEOUT " + report.lastReadiness);
                if (lastFrame == Time.frameCount)
                {
                    // Request one ordinary player loop only after a real wall
                    // second without a frame; never manually invoke gameplay.
                    // Profiling records this environment fact if it is needed.
                    if (EditorApplication.timeSinceStartup - lastNativeFrameAt >= 1d)
                    {
                        EditorApplication.QueuePlayerLoopUpdate();
                        queuedNativeFrameRequests++;
                        lastNativeFrameAt = EditorApplication.timeSinceStartup;
                    }
                    return;
                }
                lastFrame = Time.frameCount;
                lastNativeFrameAt = EditorApplication.timeSinceStartup;
                if (!ScreenshotReady()) return;
                if (phase != progressPhase)
                {
                    progressPhase = phase;
                    File.AppendAllText(Path.Combine(folder, "progress.txt"), DateTime.UtcNow.ToString("O") +
                        " phase=" + PhaseNames[phase] + " match=" + report.matchesObserved + " cases=" + report.cases.Count + "\n");
                }
                // Automated endurance has no human evasion input. Keep its
                // observer alive through the ordinary healing API and expose
                // the count; whole-scene timing still includes those callbacks.
                if ((phase >= 6 && phase <= 12 || phase >= 15 && phase <= 21) && health != null && !health.IsDead &&
                    health.CurrentHealth < health.MaximumHealth * .70f)
                {
                    health.RestoreHealth(health.MaximumHealth);
                    report.fixtureHealthRestores++;
                }
                if (!PresentationOnly && !HuntRequested) PreserveNativeStressPopulation();
                switch (phase)
                {
                    case 0: AwaitWorld(); break;
                    case 1: Freefall(); break;
                    case 2: Canopy(); break;
                    case 3: Touchdown(); break;
                    case 4: GroundFeatures(); break;
                    case 5: ExpireSounds(); break;
                    case 6: AwaitPopulation(); break;
                    case 7: Warmup(); break;
                    case 8: Sample(); break;
                    case 9: SupplyFlight(); break;
                    case 10: SupplyLootAndMovement(); break;
                    case 11: Movement(); break;
                    case 12: TacticalActions(); break;
                    case 13: ResultScreen(); break;
                    case 14: AwaitReload(); break;
                    case 15: RivalSupplyArrival(); break;
                    case 16: SoundProducerIntegration(); break;
                    case 17: CompoundPickupSamples(); break;
                    case 18: BufferedActionCancellation(); break;
                    case 19: StanceWeaponTransitions(); break;
                    case 20: PresentationSupply(); break;
                    case 21: MedicalPoolAdmission(); break;
                    case 22: MapHud(); break;
                    case 23: MapHudRestart(); break;
                    default: throw new InvalidOperationException("UNKNOWN_TEST_PHASE");
                }
            }
            catch (Exception error)
            {
                Exception cause = error.GetBaseException();
                if (report == null) report = new Evidence { unity = Application.unityVersion,
                    sourceCommit = Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_COMMIT") ?? "unrecorded" };
                if (string.IsNullOrEmpty(report.failureStack)) report.failureStack = cause.ToString();
                Finish(false, cause.GetType().Name + ": " + cause.Message);
            }
        }

        private static void BeginRuntime()
        {
            active = true;
            finishing = false;
            folder = SessionState.GetString(Key + ".folder", "");
            Require(folder.StartsWith("/tmp/", StringComparison.Ordinal), "MISSING_OUTPUT_PATH");
            report = new Evidence { unity = Application.unityVersion, actualPlayMode = Application.isPlaying,
                sourceCommit = Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_COMMIT") ?? "unrecorded",
                utcStarted = DateTime.UtcNow.ToString("O"), environment = SystemInfo.operatingSystem,
                graphicsDevice = SystemInfo.graphicsDeviceName, graphicsAPI = SystemInfo.graphicsDeviceType.ToString(),
                screenWidth = Screen.width, screenHeight = Screen.height,
                editorSearchStartupDisabled = editorSearchStartupDisabled,
                failure = startupFailure, failureStack = startupFailureStack };
            report.renderingScope = HeadlessSimulation ?
                "NO GRAPHICS: actual production Play Mode simulation, PhysX, input, AI, loot and lifecycle; " +
                "frame timings exclude rasterization. Rendered screenshots and landscape clearance require a separate graphics run." :
                "Full production scene rendered in an actual 1280x720 Editor GameView on the reported graphics device.";
            Require(HeadlessSimulation == (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null),
                "REQUESTED_GRAPHICS_SCOPE_DOES_NOT_MATCH_ACTUAL_NATIVE_DEVICE");
            InitializePresentationReport();
            float requested;
            sampleSeconds = float.TryParse(Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_SAMPLE_SECONDS"),
                NumberStyles.Float, CultureInfo.InvariantCulture, out requested) ? Mathf.Clamp(requested, 15f, 120f) : 45f;
            priorTimeScale = Time.timeScale;
            priorFixedDelta = Time.fixedDeltaTime;
            previousRunInBackground = Application.runInBackground;
            Application.runInBackground = true;
            Time.timeScale = 1f;
            worldLoads = 1;
            launchLoads = worldUnloads = 0;
            SceneManager.sceneLoaded += Loaded;
            SceneManager.sceneUnloaded += Unloaded;
            phase = 0;
            progressPhase = -1;
            phaseStarted = Time.unscaledTime;
            bootWallStarted = lastNativeFrameAt = EditorApplication.timeSinceStartup;
            nextReadinessHeartbeat = 0d;
            WriteReadinessHeartbeat();
            if (!HeadlessSimulation) ConfigureLandscapeGameView();
        }

        private static void WriteReadinessHeartbeat()
        {
            nextReadinessHeartbeat = EditorApplication.timeSinceStartup + 10d;
            var observedMotor = Object.FindFirstObjectByType<AarisThirdPersonPlayer>();
            var observedDirector = Object.FindFirstObjectByType<AarisOfflineBRDirector>();
            var observedHud = observedMotor != null ? observedMotor.GetComponent<AarisOfflineTacticalHUD>() : null;
            var observedDrop = observedMotor != null ? observedMotor.GetComponent<AarisOfflineDrop>() : null;
            string missing = "";
            if (observedMotor != null)
            {
                Type[] expected = { typeof(AarisOfflineHealth), typeof(AarisTacticalAwareness),
                    typeof(AarisGrenadeTrajectory), typeof(AarisOfflineGlooWall), typeof(AarisWeaponInventory),
                    typeof(AarisBattleActions), typeof(AarisOfflineMatchEnd), typeof(CharacterController) };
                for (int i = 0; i < expected.Length; i++)
                    if (observedMotor.GetComponent(expected[i]) == null) missing += expected[i].Name + ",";
            }
            report.lastReadiness = "frame=" + Time.frameCount + " timeScale=" + Time.timeScale.ToString("R", CultureInfo.InvariantCulture) +
                " paused=" + EditorApplication.isPaused + " scene=" + SceneManager.GetActiveScene().path +
                " motor=" + (observedMotor != null) + " director=" + (observedDirector != null) +
                " camera=" + (observedMotor != null && observedMotor.AimCamera != null) +
                " tactical=" + (observedHud != null) + " initialized=" + (observedHud != null && (bool)Read(observedHud, "initialized")) +
                " drop=" + (observedDrop != null) + " planeReady=" + (observedDrop != null && (bool)Read(observedDrop, "planeReady")) +
                " supply=" + (observedDirector != null && observedDirector.SupplyDrop != null) +
                " background=" + Application.runInBackground + " focused=" + Application.isFocused +
                " size=" + Screen.width + "x" + Screen.height + " missing=" + missing;
            File.AppendAllText(Path.Combine(folder, "readiness.txt"), DateTime.UtcNow.ToString("O") +
                " phase=" + PhaseNames[phase] + " " + report.lastReadiness + "\n");
        }

        private static void AwaitWorld()
        {
            if (SceneManager.GetActiveScene().path != AarisMatchLoading.WorldScenePath || Time.frameCount < 8) return;
            motor = Object.FindFirstObjectByType<AarisThirdPersonPlayer>();
            director = Object.FindFirstObjectByType<AarisOfflineBRDirector>();
            if (motor == null || director == null || motor.AimCamera == null) return;
            drop = motor.GetComponent<AarisOfflineDrop>();
            health = motor.GetComponent<AarisOfflineHealth>();
            tactical = motor.GetComponent<AarisOfflineTacticalHUD>();
            awareness = motor.GetComponent<AarisTacticalAwareness>();
            trajectory = motor.GetComponent<AarisGrenadeTrajectory>();
            gloo = motor.GetComponent<AarisOfflineGlooWall>();
            inventory = motor.GetComponent<AarisWeaponInventory>();
            battle = motor.GetComponent<AarisBattleActions>();
            matchEnd = motor.GetComponent<AarisOfflineMatchEnd>();
            capsule = motor.GetComponent<CharacterController>();
            supply = director.SupplyDrop;
            if (drop == null || health == null || tactical == null || awareness == null || trajectory == null ||
                gloo == null || inventory == null || battle == null || matchEnd == null || capsule == null || supply == null ||
                !(bool)Read(tactical, "initialized") || !(bool)Read(drop, "planeReady"))
            {
                Require(Time.unscaledTime - phaseStarted < 80f, "WORLD_COMPONENT_BOOT_TIMEOUT");
                return;
            }
            Require(HeadlessSimulation || Screen.width == LandscapeWidth && Screen.height == 720,
                "NATIVE_GAMEVIEW_WRONG_LANDSCAPE_SIZE");
            report.screenWidth = Screen.width; report.screenHeight = Screen.height;
            var dropHud = (AarisOfflineDropHud)Read(drop, "hud");
            if (dropHud == null || !(bool)Read(dropHud, "hasTelemetry")) return;
            if (PresentationBeforePlaneAction()) return;
            report.matchesObserved++;
            var flightStick = (RectTransform)Read(dropHud, "stickHitRect");
            if (report.matchesObserved == 1)
            {
                var telemetry = (Text)Read(dropHud, "altitude");
                var flightStatus = (Text)Read(dropHud, "flightStatus");
                var background = telemetry.transform.parent.GetComponent<Image>();
                var compactAltitude = (Text)Read(dropHud, "actionAltitude");
                bool readable = CompactHudRequested
                    ? compactAltitude != null && compactAltitude.text.EndsWith(" m", StringComparison.Ordinal) &&
                        !telemetry.gameObject.activeInHierarchy
                    : flightStatus.text == "ON BOARD" && !flightStatus.raycastTarget &&
                        telemetry.text.StartsWith("ALT", StringComparison.Ordinal) &&
                        telemetry.text.Contains("\nSPD") && !telemetry.text.Contains("--");
                Check(readable &&
                    background != null && !background.raycastTarget && !flightStick.gameObject.activeInHierarchy,
                    "Boarding displays readable telemetry without an inactive movement control");
            }
            Check(Object.FindObjectsByType<AarisOfflineBRDirector>(FindObjectsSortMode.None).Length == 1 &&
                Object.FindObjectsByType<AarisTacticalAwareness>(FindObjectsSortMode.None).Length == 1 &&
                Object.FindObjectsByType<AarisTacticalAirdrop>(FindObjectsSortMode.None).Length == 1,
                "One director, awareness HUD and supply event in match " + report.matchesObserved);
            Check(AarisTacticalAwareness.LiveSoundCount == 0 && AarisTacticalAwareness.PlayerEliminations == 0 &&
                AarisTacticalAwareness.ActiveDamageArcs == 0 && !trajectory.Visible && !gloo.Aiming &&
                supply.DropRevision == 0 && supply.Phase == AarisTacticalAirdrop.AirdropPhase.Waiting,
                "Fresh match transient buffers and event state " + report.matchesObserved);
            Check(Time.timeScale > 0f && !AudioListener.pause && !matchEnd.IsFinished,
                "Restart restores simulation and audio " + report.matchesObserved);
            if (report.completedRestarts > 0)
            {
                Check(motor.gameObject.GetInstanceID() != playerIdBeforeRestart &&
                    director.GetInstanceID() != directorIdBeforeRestart, "New scene owns new player/director instances");
                for (int i = 0; i < retiredObjects.Length; i++)
                    Check(retiredObjects[i] == null, "Previous match object released " + i);
            }
            ObserveFreshCompoundGeneration();
            naturalGroundPosition = (Vector3)Read(drop, "preFlightGroundPosition");
            CheckEjectRelease(dropHud);
            Check(drop.IsFreefall && flightStick.gameObject.activeInHierarchy,
                "Real plane action enters freefall and shows movement in match " + report.matchesObserved);
            previousDropHeight = motor.transform.position.y;
            phaseStarted = Time.time;
            phase = 1;
        }

        private static void CheckEjectRelease(AarisOfflineDropHud hud)
        {
            var eject = hud.GetComponentInChildren<Button>();
            Require(eject != null && eject.IsInteractable(), "EJECT_BUTTON_UNAVAILABLE");
            Call(awareness, "HandleBack");
            eject.onClick.Invoke();
            Check(MapBlocksInput() && !hud.gameObject.activeInHierarchy &&
                drop.Phase == AarisOfflineDrop.DropPhase.InPlane && !AarisTacticalAwareness.IsVisible,
                "Back during flight blocks a queued EJECT without enabling the ground HUD");
            Call(awareness, "HandleBack");
            Check(!MapBlocksInput() && eject.isActiveAndEnabled, "Cancelling restores the aircraft action");
            var held = new PointerEventData(EventSystem.current) { pointerId = 21 };
            ExecuteEvents.Execute(eject.gameObject, held, ExecuteEvents.pointerDownHandler);
            if (report.matchesObserved == 1)
            {
                var other = new PointerEventData(EventSystem.current) { pointerId = 22 };
                ExecuteEvents.Execute(eject.gameObject, other, ExecuteEvents.pointerDownHandler);
                ExecuteEvents.Execute(eject.gameObject, other, ExecuteEvents.pointerUpHandler);
                ExecuteEvents.Execute(eject.gameObject, other, ExecuteEvents.pointerClickHandler);
            }
            else drop.OnAction(); // Ejection while a touch is still held over the old action.
            Check(drop.IsFreefall, "Eject command advances exactly one phase");
            ExecuteEvents.Execute(eject.gameObject, held, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(eject.gameObject, held, ExecuteEvents.pointerClickHandler);
            Check(!(bool)Read(drop, "canopyRequested"), "An old EJECT press cannot queue OPEN");
            Call(awareness, "HandleBack");
            drop.OnAction();
            Check(MapBlocksInput() && !(bool)Read(drop, "canopyRequested") && drop.IsFreefall,
                "The leave dialog cannot deploy the parachute");
            Call(awareness, "OnApplicationPause", true);
            Call(awareness, "OnApplicationPause", false);
            Check(!MapBlocksInput() && hud.gameObject.activeInHierarchy,
                "A suspended confirmation releases the flight controls on resume");
        }

        private static void Freefall()
        {
            if (PresentationDuringFreefall()) return;
            if (Time.time - phaseStarted < .55f) return;
            Check(motor.transform.position.y < previousDropHeight - .2f, "Freefall advances through native movement frames");
            Check(drop.IsFreefall, "Parachute stays packed until a fresh OPEN press");
            Tap(((AarisOfflineDropHud)Read(drop, "hud")).GetComponentInChildren<Button>());
            Check(drop.IsUnderCanopy, "Parachute action accepted after real airborne interval");
            phaseStarted = Time.time;
            phase = 2;
        }

        private static void Canopy()
        {
            if (drop.Phase != AarisOfflineDrop.DropPhase.Gliding)
            {
                Require(Time.time - phaseStarted < 5f, "PARACHUTE_OPENING_TIMEOUT");
                return;
            }
            Check(drop.IsUnderCanopy && !motor.enabled, "Opening blends into gliding while aerial controller owns movement");
            if (PresentationBeforeLandingSupport()) return;
            // A temporary native support below the current canopy exercises
            // the real touchdown path quickly; no authored terrain is changed.
            landingSupport = new GameObject("QA temporary canopy touchdown support", typeof(BoxCollider));
            landingSupport.transform.position = motor.transform.position + Vector3.down * 4f;
            landingSupport.GetComponent<BoxCollider>().size = new Vector3(80f, .5f, 80f);
            Physics.SyncTransforms();
            phaseStarted = Time.time;
            phase = 3;
        }

        private static void Touchdown()
        {
            if (!drop.HasLanded)
            {
                Require(Time.time - phaseStarted < 8f, "NATIVE_TOUCHDOWN_TIMEOUT");
                return;
            }
            Check(motor.enabled && capsule.enabled && capsule.stepOffset > 0f,
                "Actual capsule touchdown restores ground controls and step offset");
            Check(motor.LastLandingImpactSpeed > 0f &&
                (float)Read(motor, "aerialCameraHandoffUntil") >= Time.unscaledTime,
                "Touchdown retains physical impact while the chase camera eases into ground framing");
            landingSupport.SetActive(false);
            Object.Destroy(landingSupport);
            landingSupport = null;
            PlacePlayer(naturalGroundPosition + Vector3.up * .1f);
            if (HuntRequested)
            {
                phaseStarted = Time.time;
                phase = 22;
                huntStep = 0;
                return;
            }
            if (report.matchesObserved >= 3)
            {
                Check(report.completedRestarts == 2 && launchLoads >= 2 && worldLoads >= 3 && worldUnloads >= 2,
                    "Three production matches via two result-button launcher/world reloads");
                if (MapHudOnly) { phase = 23; return; }
                Finish(true, "");
                return;
            }
            phaseStarted = Time.time;
            phase = report.matchesObserved == 1 ? (MapHudRequested ? 22 : 4) : 13;
        }

        private static void PlacePlayer(Vector3 position)
        {
            capsule.enabled = false;
            motor.transform.SetPositionAndRotation(position, Quaternion.identity);
            capsule.enabled = true;
            Set(motor, "horizontalVelocity", Vector3.zero);
            Set(motor, "verticalVelocity", -1f);
            Set(motor, "yaw", 0f);
            Set(motor, "pitch", 12f);
            motor.CancelAutoSprint();
            motor.SetEditorLocomotionQAInput(Vector2.zero);
            motor.ResetCameraAfterVehicle();
            Physics.SyncTransforms();
        }

        private static void ObserveNotice(AarisOfflineHealth receiver, AarisDamageNotice notice)
        {
            if (receiver != health) return;
            lastNotice = notice;
            noticeCount++;
        }

        private static void ResultScreen()
        {
            if (!matchEnd.IsFinished)
            {
                AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Gunfire,
                    motor.transform.position + Vector3.right * 10f, -4242);
                tactical.SetGrenadeAim(true);
                trajectory.RefreshPreview();
                gloo.BeginAim();
                health.ApplyExplosionDamage(1f, motor.gameObject, motor.transform.position + Vector3.back * 5f);
                AarisTacticalAwareness.NotifyElimination(motor.gameObject, damageActor != null ? damageActor : director.gameObject, true);
                if (supply.Prepared && supply.Phase != AarisTacticalAirdrop.AirdropPhase.Flyover &&
                    supply.Phase != AarisTacticalAirdrop.AirdropPhase.Descending)
                    supply.TryScheduleDrop((float)Read(supply, "nextDropElapsed"));
                retiredObjects[0] = motor; retiredObjects[1] = director; retiredObjects[2] = awareness;
                retiredObjects[3] = trajectory; retiredObjects[4] = supply; retiredObjects[5] = gloo;
                retiredObjects[6] = tactical; retiredObjects[7] = matchEnd;
                RetainCompoundGenerationForRestart();
                playerIdBeforeRestart = motor.gameObject.GetInstanceID();
                directorIdBeforeRestart = director.GetInstanceID();
                if (report.matchesObserved == 1) matchEnd.WinMatch();
                else health.ApplyDamage(10000f, null);
                Check(matchEnd.IsFinished && Time.timeScale == 0f, report.matchesObserved == 1 ?
                    "Victory screen owns paused match input" : "Elimination screen owns paused match input");
                phaseStarted = Time.unscaledTime;
                return;
            }
            if (Time.unscaledTime - phaseStarted < .35f) return;
            if (resultScreenshotMatch != report.matchesObserved)
            {
                resultScreenshotMatch = report.matchesObserved;
                RequestScreenshot(report.matchesObserved == 1 ? "victory-result" : "elimination-result");
                return;
            }
            if (!HuntRequested && !MapHudOnly && PresentationResultComplete()) return;
            var button = (Button)Read(matchEnd, "restartButton");
            Check(button != null && button.gameObject.activeInHierarchy && button.interactable,
                "Production result exposes an enabled return button");
            if (noticesBound) { health.DamageReceived -= ObserveNotice; noticesBound = false; }
            button.onClick.Invoke();
            Check(!button.interactable, "Restart button accepts once and disables duplicate requests");
            phaseStarted = Time.unscaledTime;
            phase = 14;
        }

        private static void AwaitReload()
        {
            Require(Time.unscaledTime - phaseStarted < 120f, "PRODUCTION_MATCH_RELOAD_TIMEOUT");
            if (SceneManager.GetActiveScene().path == AarisMatchLoading.LaunchScenePath)
            {
                AarisLobbyQA.PressStartIfReady();
                return;
            }
            if (retiredObjects[0] != null || SceneManager.GetActiveScene().path != AarisMatchLoading.WorldScenePath) return;
            report.completedRestarts++;
            phaseStarted = Time.unscaledTime;
            bootWallStarted = EditorApplication.timeSinceStartup;
            phase = 0;
        }


        private static void RequestScreenshot(string name)
        {
            if (HeadlessSimulation)
            {
                report.renderedChecksNotExecuted.Add(name + ": no graphics device in this simulation gate");
                return;
            }
            Require(phase != 7 && phase != 8 && pendingScreenshot == null, "SCREENSHOT_MUST_REMAIN_OUTSIDE_PROFILE");
            pendingScreenshot = Path.Combine(folder, name + ".png");
            Require(!File.Exists(pendingScreenshot), "SCREENSHOT_OUTPUT_ALREADY_EXISTS");
            screenshotRequestedAt = Time.unscaledTime;
            screenshotRequestedFrame = Time.frameCount;
            screenshotRequestUtc = DateTime.UtcNow.ToString("O");
            screenshotCaptureIssued = false;
            screenshotCaptureIssuedFrame = -1;
            screenshotCaptureIssuedAt = 0f;
            screenshotCaptureUtc = null;
            if (IsMapHudCapture(pendingScreenshot)) return;
            if (TrySchedulePresentationFrameCapture(name)) return;
            Canvas.ForceUpdateCanvases();
            MarkScreenshotCaptureIssued();
            ScreenCapture.CaptureScreenshot(pendingScreenshot);
        }

        private static void MarkScreenshotCaptureIssued()
        {
            Require(pendingScreenshot != null && !screenshotCaptureIssued, "SCREENSHOT_CAPTURE_ISSUED_MORE_THAN_ONCE");
            screenshotCaptureIssued = true;
            screenshotCaptureIssuedFrame = Time.frameCount;
            screenshotCaptureIssuedAt = Time.unscaledTime;
            screenshotCaptureUtc = DateTime.UtcNow.ToString("O");
        }

        private static bool WaitForScreenshotFile()
        {
            // The scheduled real-frame callback may issue ScreenCapture after
            // readiness/asset work. Its asynchronous file-write budget begins
            // at that actual call; pre-capture readiness remains bounded too.
            float since = screenshotCaptureIssued ? screenshotCaptureIssuedAt : screenshotRequestedAt;
            float limit = !screenshotCaptureIssued && IsMapHudCapture(pendingScreenshot) ? 45f : 15f;
            Require(Time.unscaledTime - since < limit, screenshotCaptureIssued ?
                "RENDERED_SCREENSHOT_FILE_WRITE_TIMEOUT" : "RENDERED_SCREENSHOT_NATIVE_READINESS_TIMEOUT");
            return false;
        }

        private static bool ScreenshotReady()
        {
            if (pendingScreenshot == null) return true;
            Require(phase != 7 && phase != 8, "SCREENSHOT_IO_ENTERED_PROFILE_WINDOW");
            if (!screenshotCaptureIssued && IsMapHudCapture(pendingScreenshot))
            {
                // Render the new Canvas and shader variants before capture.
                // The Editor can show a cyan placeholder on the first frame.
                if (Time.frameCount <= screenshotRequestedFrame + 2 || ShaderUtil.anythingCompiling)
                    return WaitForScreenshotFile();
                Canvas.ForceUpdateCanvases();
                MarkScreenshotCaptureIssued();
                ScreenCapture.CaptureScreenshot(pendingScreenshot);
                return false;
            }
            // Completion wins a polling deadline race. Unique filenames plus
            // PNG signature/IHDR/IEND prove an actual complete native output;
            // an arbitrary three-frame delay from the earlier request does not.
            if (!File.Exists(pendingScreenshot)) return WaitForScreenshotFile();
            using (var input = File.OpenRead(pendingScreenshot))
            {
                if (input.Length < 8) return WaitForScreenshotFile();
                Require(input.ReadByte() == 137 && input.ReadByte() == 80 && input.ReadByte() == 78 &&
                    input.ReadByte() == 71 && input.ReadByte() == 13 && input.ReadByte() == 10 &&
                    input.ReadByte() == 26 && input.ReadByte() == 10, "SCREENSHOT_IS_NOT_A_NATIVE_PNG");
                if (input.Length < 33) return WaitForScreenshotFile();
                input.Position = 12;
                Require(input.ReadByte() == 73 && input.ReadByte() == 72 && input.ReadByte() == 68 &&
                    input.ReadByte() == 82, "SCREENSHOT_PNG_IHDR_IS_INVALID");
                input.Seek(-12, SeekOrigin.End);
                if (input.ReadByte() != 0 || input.ReadByte() != 0 || input.ReadByte() != 0 || input.ReadByte() != 0 ||
                    input.ReadByte() != 73 || input.ReadByte() != 69 || input.ReadByte() != 78 || input.ReadByte() != 68 ||
                    input.ReadByte() != 174 || input.ReadByte() != 66 || input.ReadByte() != 96 || input.ReadByte() != 130)
                    return WaitForScreenshotFile();
                Require(input.Length > 1024 && screenshotCaptureIssued,
                    "SCREENSHOT_COMPLETE_OUTPUT_MISSING_OWN_NATIVE_CAPTURE_REQUEST");
            }
            RecordPresentationScreenshotComplete(pendingScreenshot);
            VerifyPresentationFrameCapture(pendingScreenshot);
            if (IsMapHudCapture(pendingScreenshot)) VerifyMapHudPixels(pendingScreenshot);
            ConfirmPresentationScreenshotVerified();
            report.screenshots.Add(Path.GetFileName(pendingScreenshot));
            Check(true, "Rendered UI capture completed outside measured profiling", Path.GetFileName(pendingScreenshot));
            pendingScreenshot = null;
            return true;
        }

        private static Distribution Summarize(double[] source, int count)
        {
            Require(count > 0, "NO_MEASURED_SAMPLES");
            var sorted = new double[count];
            Array.Copy(source, sorted, count);
            Array.Sort(sorted);
            double total = 0d;
            for (int i = 0; i < count; i++) { Require(!double.IsNaN(sorted[i]) && !double.IsInfinity(sorted[i]) && sorted[i] >= 0d, "INVALID_PROFILE_SAMPLE"); total += sorted[i]; }
            return new Distribution { samples = count, mean = total / count,
                p95 = sorted[Mathf.Clamp(Mathf.CeilToInt(count * .95f) - 1, 0, count - 1)],
                p99 = sorted[Mathf.Clamp(Mathf.CeilToInt(count * .99f) - 1, 0, count - 1)], maximum = sorted[count - 1] };
        }

        private static Distribution SummarizeRecorder(ProfilerRecorder recorder, out double total)
        {
            int count = recorder.Count;
            Require(count > 0 && !recorder.WrappedAround, "MISSING_OR_OVERWRITTEN_MARKER_SAMPLES");
            var values = new double[count];
            total = 0d;
            for (int i = 0; i < count; i++) { values[i] = recorder.GetSample(i).Value / 1000000d; total += values[i]; }
            return Summarize(values, count);
        }

        private static void WriteSamples()
        {
            using (var writer = new StreamWriter(Path.Combine(folder, "frame-samples.csv")))
            {
                writer.WriteLine("sample,frame_ms,main_thread_ms,gc_bytes");
                for (int i = 0; i < frameCount; i++)
                    writer.WriteLine(i.ToString(CultureInfo.InvariantCulture) + "," +
                        frameSamples[i].ToString("R", CultureInfo.InvariantCulture) + "," +
                        mainSamples[i].ToString("R", CultureInfo.InvariantCulture) + "," +
                        gcSamples[i].ToString("R", CultureInfo.InvariantCulture));
            }
            using (var writer = new StreamWriter(Path.Combine(folder, "marker-samples.csv")))
            {
                writer.WriteLine("marker,sample,milliseconds,observed_native_frame,observed_frame_sample,observation_pass");
                WriteMarker(writer, "Aaris.MatchDirector.Pacing", directorRecorder, directorObservations);
                WriteMarker(writer, "Aaris.TacticalHUD.Tick", soundRecorder, soundObservations);
                WriteMarker(writer, "Aaris.TacticalSound.Publish", publishRecorder, publishObservations);
            }
        }

        private static void WriteMarker(StreamWriter writer, string name, ProfilerRecorder recorder, MarkerObservationBuffer observations)
        {
            Require(!recorder.WrappedAround && observations.Count == recorder.Count,
                "MARKER_SAMPLE_OBSERVATIONS_INCOMPLETE_OR_OVERWRITTEN");
            for (int i = 0; i < recorder.Count; i++)
            {
                Require(observations.FrameSamples[i] >= -1 && observations.FrameSamples[i] < frameCount,
                    "MARKER_OBSERVATION_FRAME_ROW_OUT_OF_RANGE");
                writer.WriteLine(name + "," + i.ToString(CultureInfo.InvariantCulture) + "," +
                    (recorder.GetSample(i).Value / 1000000d).ToString("R", CultureInfo.InvariantCulture) + "," +
                    observations.NativeFrames[i].ToString(CultureInfo.InvariantCulture) + "," +
                    observations.FrameSamples[i].ToString(CultureInfo.InvariantCulture) + "," +
                    (observations.Passes[i] == 0 ? "pre_frame" : observations.Passes[i] == 1 ? "sample" : "after_stop"));
            }
        }

        private static void DisposeRecorders()
        {
            if (mainRecorder.Valid) mainRecorder.Dispose();
            if (gcRecorder.Valid) gcRecorder.Dispose();
            if (directorRecorder.Valid) directorRecorder.Dispose();
            if (soundRecorder.Valid) soundRecorder.Dispose();
            if (publishRecorder.Valid) publishRecorder.Dispose();
        }

        private static void Finish(bool success, string failure)
        {
            if (finishing) return;
            finishing = true;
            try { CleanupSoundProducerIntegration(); }
            catch (Exception error)
            {
                success = false;
                failure = (failure ?? "") + "\nProducer fixture cleanup: " + error;
            }
            try { CleanupBufferedActionCancellation(); }
            catch (Exception error)
            {
                success = false;
                failure = (failure ?? "") + "\nBuffered action fixture cleanup: " + error;
            }
            try { CleanupMedicalPoolAdmission(); }
            catch (Exception error)
            {
                success = false;
                failure = (failure ?? "") + "\nMedical pool fixture cleanup: " + error;
            }
            try { CleanupStanceWeaponTransitions(); }
            catch (Exception error)
            {
                success = false;
                failure = (failure ?? "") + "\nStance weapon fixture cleanup: " + error;
            }
            try { CleanupPresentation(success); }
            catch (Exception error)
            {
                success = false;
                failure = (failure ?? "") + "\nPresentation fixture cleanup: " + error;
            }
            UnbindMeasuredRivalDeaths();
            RestoreNativeStressPopulation();
            DisposeRecorders();
            SceneManager.sceneLoaded -= Loaded;
            SceneManager.sceneUnloaded -= Unloaded;
            if (noticesBound && health != null) health.DamageReceived -= ObserveNotice;
            noticesBound = false;
            if (motor != null) motor.ClearEditorLocomotionQAInput();
            Time.timeScale = priorTimeScale;
            Time.fixedDeltaTime = priorFixedDelta;
            Application.runInBackground = previousRunInBackground;
            report.queuedNativeFrameRequests = queuedNativeFrameRequests;
            report.result = success ? "PASS" : "FAIL";
            report.failure = failure;
            report.utcFinished = DateTime.UtcNow.ToString("O");
            report.worldLoads = worldLoads; report.launchLoads = launchLoads; report.worldUnloads = worldUnloads;
            File.AppendAllText(Path.Combine(folder, "progress.txt"), DateTime.UtcNow.ToString("O") +
                " result=" + report.result + " failure=" + failure + "\n");
            File.WriteAllText(Path.Combine(folder, "acceptance-evidence.json"), JsonUtility.ToJson(report, true));
            using (var writer = new StreamWriter(Path.Combine(folder, "report.txt")))
            {
                writer.WriteLine("UNITY=" + report.unity);
                writer.WriteLine("REAL_PLAY_MODE=true");
                foreach (var item in report.cases) writer.WriteLine((item.passed ? "PASS " : "FAIL ") + item.name + " " + item.detail);
                writer.WriteLine("MATCHES=" + report.matchesObserved + " RESTARTS=" + report.completedRestarts);
                if (!string.IsNullOrEmpty(failure)) writer.WriteLine("FAIL " + failure);
                writer.WriteLine("RESULT=" + report.result);
            }
            Debug.Log("AARIS_TACTICAL_SYSTEMS_ACCEPTANCE_" + report.result + " cases=" + report.cases.Count + " " + failure);
            SessionState.SetInt(Key + ".exit", success ? 0 : 1);
            SessionState.SetBool(Key + ".finish", true);
            EditorApplication.isPlaying = false;
        }
    }
}
#endif
