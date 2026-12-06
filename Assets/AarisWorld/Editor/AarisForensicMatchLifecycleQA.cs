#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Real authored world, real 100-rival spawn path, actual PLAY AGAIN button
    // and loading scene. Outcome/landing fixtures accelerate the test; this is
    // not three human-played matches, an Android memory trace, or an audio recording.
    [InitializeOnLoad]
    public static class AarisForensicMatchLifecycleQA
    {
        private const string Session = "AarisForensicMatchLifecycleQA";
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly string Output = Path.Combine(Path.GetTempPath(), "aaris-forensic-match-lifecycle-qa");

        [Serializable]
        private sealed class RoundSnapshot
        {
            public int round, sceneHandle, spawned, alive, gameObjects, activeGameObjects;
            public int behaviours, renderers, audioSources, audioRoots, bots, vehicles;
            public int directors, players, matchEnds, audioDirectors, impactPools, deathCrateWorlds;
            public int meshes, materials, textures, clips;
            public int lowMemorySubscribers, logSubscribers, sceneLoadedSubscribers, staleSubscribers;
            public long allocatedBytes, reservedBytes, monoUsedBytes, managedAfterCollectionBytes;
            public bool pauseRestored, previousNativeObjectsRetired, staticAimScratchClean;
            public bool actualPlaneObserved, actualFreefallObserved, actualOpeningObserved;
            public bool actualGlidingObserved, actualLandingObserved;
            public string outcome;
            public string observedResultScreen;
            public bool resultScreenMatchesOutcome, listenerPausedOnResult;
            public bool duplicateOutcomeIgnored, restartButtonAccepted, resultScreenshotRequested;
        }

        [Serializable]
        private sealed class Report
        {
            public string result = "RUNNING", unityVersion, graphicsDevice, failure;
            public string evidence = "Linux Editor real-world reloads; accelerated landing, spawn clock and forced outcomes. No handset, acoustic, thermal or continuous gameplay frame-time measurement.";
            public string subscriberScope = "Counts and destroyed direct Unity-object targets of observed static event delegates. Missing reflection fields report -1. Managed closure ownership and Android native callbacks are not measured.";
            public string memoryScope = "Totals include the Editor, caches and retained QA reports. Forced managed collection is used only for settled snapshots. Byte and object deltas are observations; AudioSource equality and unique match authorities are assertions.";
            public int completedRestarts, worldLoads, launchLoads, worldUnloads, runtimeErrors;
            public long allocatedDelta, managedDelta;
            public int gameObjectDelta, audioSourceDelta, materialDelta, meshDelta;
            public long warmedAllocatedDelta, warmedManagedDelta;
            public int warmedGameObjectDelta, warmedAudioSourceDelta, warmedMaterialDelta, warmedMeshDelta;
            public List<RoundSnapshot> rounds = new List<RoundSnapshot>();
        }

        [Serializable]
        private sealed class TextureRecord
        {
            public int instanceId, width, height, volumeDepth = 1, mipCount, antiAliasing = 1;
            public int loadedMipmapLevel = -1;
            public string name, path, type, dimension, graphicsFormat, textureFormat, hideFlags;
            public bool persistent, readable, streamingMipmaps;
            public long estimatedRuntimeMemorySizeLong;
        }

        [Serializable]
        private sealed class TextureInventory
        {
            public int round, frame;
            public string unityVersion, graphicsDevice;
            public string scope = "Already-loaded native texture objects, read after the round memory metrics. Runtime object byte estimates include Editor/cache objects and are not unique GPU allocation, process PSS or Android residency. Zero bytes may mean the Profiler estimate is unavailable. Inventory is written separately and not retained by the lifecycle report.";
            public long estimatedRuntimeMemoryBytes;
            public List<TextureRecord> textures = new List<TextureRecord>();
        }

        private static Report report;
        private static AarisThirdPersonPlayer player;
        private static AarisOfflineBRDirector director;
        private static AarisOfflineDrop drop;
        private static AarisOfflineHealth health;
        private static AarisOfflineMatchEnd matchEnd;
        private static AarisAudioDirector audio;
        private static Component finalRival;
        private static RoundSnapshot snapshot;
        private static int stage, frame = -1, settledFrames, previousPlayerId, previousDirectorId, previousAudioId;
        private static float resultStartedAt;
        private static float oldScale, oldFixedDelta;
        private static bool oldAudioPause, oldRunInBackground;
        private static int nextSpawnProgress;
        private static bool actualPlane, actualFreefall, actualOpening, actualGliding, actualLanding;
        private static double nextHeartbeatAt;
        private static string waitingFor = "first native player-loop frames";

        static AarisForensicMatchLifecycleQA()
        {
            EditorApplication.update += Tick;
            Application.logMessageReceived += Log;
            SceneManager.sceneLoaded += Loaded;
            SceneManager.sceneUnloaded += Unloaded;
        }

        [MenuItem("Aaris/CI/Verify three forensic match restarts")]
        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new InvalidOperationException("DEDICATED_IDLE_BATCH_EDITOR_REQUIRED");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty)
                    throw new InvalidOperationException("UNSAVED_SCENE");
            Directory.CreateDirectory(Output);
            File.WriteAllText(Path.Combine(Output, "progress.txt"), "START three production restarts\n");
            SessionState.SetBool(Session + "Start", true);
            SessionState.SetBool(Session + "Finish", false);
            SessionState.SetBool(Session, false);
            SessionState.SetFloat(Session + "Deadline", (float)EditorApplication.timeSinceStartup + 1500f);
            SessionState.SetInt(Session + "Exit", 1);
            SessionState.SetInt(Session + "RuntimeErrors", 0);
            SessionState.SetFloat(Session + "Scale", Time.timeScale);
            SessionState.SetFloat(Session + "FixedDelta", Time.fixedDeltaTime);
            SessionState.SetBool(Session + "AudioPause", AudioListener.pause);
            SessionState.SetBool(Session + "RunInBackground", Application.runInBackground);
        }

        private static void Note(string text) => File.AppendAllText(Path.Combine(Output, "progress.txt"), text + "\n");
        private static object Read(object owner, string field)
        {
            var member = owner.GetType().GetField(field, Instance);
            if (member == null) throw new InvalidOperationException("MISSING_FIELD " + field);
            return member.GetValue(owner);
        }
        private static void Set(object owner, string field, object value)
        {
            var member = owner.GetType().GetField(field, Instance);
            if (member == null) throw new InvalidOperationException("MISSING_FIELD " + field);
            member.SetValue(owner, value);
        }
        private static void Call(object owner, string method, params object[] args)
        {
            var member = owner.GetType().GetMethod(method, Instance);
            if (member == null) throw new InvalidOperationException("MISSING_METHOD " + method);
            member.Invoke(owner, args);
        }
        private static void Require(bool valid, string reason)
        {
            if (!valid) throw new InvalidOperationException(reason);
        }
        private static void Save()
        {
            if (report != null) File.WriteAllText(Path.Combine(Output, "report.json"), JsonUtility.ToJson(report, true));
        }

        private static void Loaded(Scene scene, LoadSceneMode mode)
        {
            if (!SessionState.GetBool(Session, false) || report == null) return;
            if (scene.path == AarisMatchLoading.WorldScenePath) report.worldLoads++;
            if (scene.path == AarisMatchLoading.LaunchScenePath) report.launchLoads++;
        }
        private static void Unloaded(Scene scene)
        {
            if (!SessionState.GetBool(Session, false) || report == null) return;
            if (scene.path == AarisMatchLoading.WorldScenePath) report.worldUnloads++;
        }
        private static void Log(string text, string stack, LogType kind)
        {
            if (!SessionState.GetBool(Session, false) ||
                kind != LogType.Error && kind != LogType.Exception && kind != LogType.Assert) return;
            // Start/Awake may log before the first Editor tick after the Play
            // Mode domain reload. Preserve those errors even without a report,
            // and across any subsequent domain reload during this invocation.
            int errors = SessionState.GetInt(Session + "RuntimeErrors", 0) + 1;
            SessionState.SetInt(Session + "RuntimeErrors", errors);
            if (report != null) report.runtimeErrors = errors;
            Note("RUNTIME_ERROR " + text + "\n" + stack);
        }

        private static void Heartbeat()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now < nextHeartbeatAt) return;
            nextHeartbeatAt = now + 10d;
            Note("WAIT stage=" + stage + " reason=" + waitingFor +
                " frame=" + Time.frameCount + " timeScale=" + Time.timeScale +
                " playing=" + EditorApplication.isPlaying +
                " transitioning=" + EditorApplication.isPlayingOrWillChangePlaymode +
                " paused=" + EditorApplication.isPaused +
                " compiling=" + EditorApplication.isCompiling +
                " importing=" + EditorApplication.isUpdating +
                " scene=" + SceneManager.GetActiveScene().path);
        }

        private static void FinalizeTerminalReport()
        {
            // Finish saved the measured worlds before stopping Play Mode.
            // Read that snapshot even after domain reload: the live report may
            // now include the final Editor-only world unload, which is not a
            // fourth production restart. Only reconcile the durable error latch.
            try
            {
                string path = Path.Combine(Output, "report.json");
                if (!File.Exists(path)) throw new InvalidOperationException("TERMINAL_REPORT_MISSING");
                Report terminal = JsonUtility.FromJson<Report>(File.ReadAllText(path));
                if (terminal == null || terminal.result != "PASS" && terminal.result != "FAIL")
                    throw new InvalidOperationException("TERMINAL_REPORT_INCOMPLETE");
                terminal.runtimeErrors = Math.Max(terminal.runtimeErrors,
                    SessionState.GetInt(Session + "RuntimeErrors", 0));
                if (terminal.result == "PASS" && terminal.runtimeErrors != 0)
                {
                    terminal.result = "FAIL";
                    terminal.failure = "LATE_RUNTIME_ERROR_OBSERVED count=" + terminal.runtimeErrors;
                }
                // An existing failure keeps its original cause; shutdown
                // errors remain visible in the count and progress transcript.
                if (terminal.result != "PASS") SessionState.SetInt(Session + "Exit", 1);
                File.WriteAllText(path, JsonUtility.ToJson(terminal, true));
                Note("FINALIZED_RESULT=" + terminal.result + " runtimeErrors=" + terminal.runtimeErrors);
            }
            catch (Exception error)
            {
                SessionState.SetInt(Session + "Exit", 1);
                Note("TERMINAL_REPORT_FINALIZATION_FAILED " + error);
            }
        }

        private static void Tick()
        {
            if (SessionState.GetBool(Session + "Finish", false))
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                FinalizeTerminalReport();
                SessionState.SetBool(Session + "Finish", false);
                SessionState.SetBool(Session, false);
                Time.timeScale = SessionState.GetFloat(Session + "Scale", 1f);
                Time.fixedDeltaTime = SessionState.GetFloat(Session + "FixedDelta", .02f);
                AudioListener.pause = SessionState.GetBool(Session + "AudioPause", false);
                Application.runInBackground = SessionState.GetBool(Session + "RunInBackground", false);
                EditorApplication.Exit(SessionState.GetInt(Session + "Exit", 1));
                return;
            }
            if (SessionState.GetBool(Session + "Start", false))
            {
                if (EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Session + "Start", false);
                EditorSceneManager.OpenScene(AarisMatchLoading.WorldScenePath, OpenSceneMode.Single);
                SessionState.SetBool(Session, true);
                Application.runInBackground = true;
                EditorApplication.isPlaying = true;
                return;
            }
            if (!SessionState.GetBool(Session, false)) return;
            if (report == null)
            {
                report = new Report { unityVersion = Application.unityVersion,
                    graphicsDevice = SystemInfo.graphicsDeviceType.ToString(),
                    runtimeErrors = SessionState.GetInt(Session + "RuntimeErrors", 0) };
                oldScale = SessionState.GetFloat(Session + "Scale", 1f);
                oldFixedDelta = SessionState.GetFloat(Session + "FixedDelta", .02f);
                oldAudioPause = SessionState.GetBool(Session + "AudioPause", false);
                oldRunInBackground = SessionState.GetBool(Session + "RunInBackground", false);
                stage = 0;
            }
            if (EditorApplication.timeSinceStartup > SessionState.GetFloat(Session + "Deadline", float.MaxValue))
            { Finish(false, "TIMEOUT stage=" + stage + " waiting=" + waitingFor); return; }
            // Startup errors remain fatal even when the player loop has not
            // reached frame five, or a paused/stalled Editor repeats a frame.
            if (report.runtimeErrors != 0)
            { Finish(false, "RUNTIME_ERROR_OBSERVED"); return; }
            Heartbeat();
            // Batch/headless Editors can otherwise await a Game view repaint.
            // Request an actual native player-loop tick; never advance a fake
            // frame counter or treat EditorApplication.update as gameplay.
            if (EditorApplication.isPlaying) EditorApplication.QueuePlayerLoopUpdate();
            if (!EditorApplication.isPlaying || Time.frameCount < 5 || frame == Time.frameCount) return;
            frame = Time.frameCount;
            try
            {
                switch (stage)
                {
                    case 0: BeginRound(); break;
                    case 1: WaitForPopulation(); break;
                    case 2: SettleAndSample(); break;
                    case 3: DefeatAllButOne(); break;
                    case 4: VerifyFinalSurvivor(); break;
                    case 5: WaitForResult(); break;
                    case 6: RestartThroughButton(); break;
                    case 7: WaitForReload(); break;
                    case 8: WaitForCanopyAndLand(); break;
                }
            }
            catch (Exception error)
            {
                Finish(false, error + (error.InnerException == null ? "" : "\n" + error.InnerException));
            }
        }

        private static void BeginRound()
        {
            var nextPlayer = Object.FindFirstObjectByType<AarisThirdPersonPlayer>();
            var nextDirector = Object.FindFirstObjectByType<AarisOfflineBRDirector>();
            if (nextPlayer == null || nextDirector == null || nextPlayer.gameObject.scene.path != AarisMatchLoading.WorldScenePath)
            { waitingFor = "authored world player/director"; return; }
            if (nextPlayer.GetInstanceID() == previousPlayerId)
            { waitingFor = "new player after world reload"; return; }
            var nextDrop = nextPlayer.GetComponent<AarisOfflineDrop>();
            var nextHealth = nextPlayer.GetComponent<AarisOfflineHealth>();
            var nextMatch = nextPlayer.GetComponent<AarisOfflineMatchEnd>();
            var nextAudio = nextPlayer.GetComponent<AarisAudioDirector>();
            if (nextDrop == null || nextHealth == null || nextMatch == null || nextAudio == null)
            { waitingFor = "drop/health/match/audio components"; return; }
            if (!(bool)Read(nextDrop, "planeReady"))
            { waitingFor = nextDrop.isActiveAndEnabled ? "aircraft setup" : "disabled drop before aircraft setup"; return; }
            waitingFor = "production lifecycle stage";
            player = nextPlayer; director = nextDirector; drop = nextDrop; health = nextHealth; matchEnd = nextMatch; audio = nextAudio;
            // The first world was opened before entering Play Mode; a domain
            // reload can precede this observer's first sceneLoaded callback.
            if (report.rounds.Count == 0 && report.worldLoads == 0) report.worldLoads = 1;
            Require(Time.timeScale > 0f && !AudioListener.pause, "NEW_MATCH_GLOBALS_STILL_PAUSED");
            Require(!matchEnd.IsFinished && !health.IsDead && health.CurrentHealth > 0f, "NEW_MATCH_HAS_OLD_RESULT_OR_HEALTH");
            Require(director.GetInstanceID() != previousDirectorId && audio.GetInstanceID() != previousAudioId,
                "PREVIOUS_MATCH_AUTHORITY_REUSED");
            CheckStaticAimScratch();
            // Preserve the player until this test's designated outcome. Bots
            // still use their actual health, AI, loot and zone simulation.
            Set(health, "maximumHealth", 1000000f);
            Set(health, "current", 1000000f);
            actualPlane = drop.Phase == AarisOfflineDrop.DropPhase.InPlane;
            actualFreefall = actualOpening = actualGliding = actualLanding = false;
            Require(actualPlane, "FLIGHT_DID_NOT_BEGIN_WITH_ACTUAL_PLANE");
            drop.OnAction();
            actualFreefall = drop.Phase == AarisOfflineDrop.DropPhase.Freefall;
            Require(actualFreefall, "ACTUAL_PLANE_EJECTION_FAILED");
            // The real canopy has a .35s airborne gate. Observe its actual
            // Opening -> Gliding progression before accelerating touchdown.
            stage = 8;
            Note("ROUND " + (report.rounds.Count + 1) + " actual plane -> freefall observed");
        }

        private static void WaitForCanopyAndLand()
        {
            Require(drop != null && !matchEnd.IsFinished, "DROP_INTERRUPTED_BEFORE_CANOPY");
            if (drop.Phase == AarisOfflineDrop.DropPhase.Freefall)
            {
                drop.OnAction();
                if (drop.Phase == AarisOfflineDrop.DropPhase.Opening) actualOpening = true;
                return;
            }
            if (drop.Phase == AarisOfflineDrop.DropPhase.Opening)
            {
                actualOpening = true;
                Require((GameObject)Read(drop, "canopy") != null, "OPENING_HAS_NO_CANOPY_VISUAL");
                return;
            }
            actualGliding = drop.Phase == AarisOfflineDrop.DropPhase.Gliding;
            Require(actualOpening && actualGliding && (GameObject)Read(drop, "canopy") != null,
                "ACTUAL_CANOPY_GLIDE_NOT_OBSERVED");
            // Only the descent distance is accelerated. Land is the production
            // capsule, renderer, HUD and camera ownership hand-off routine.
            var capsule = player.GetComponent<CharacterController>();
            if (capsule != null) capsule.enabled = false;
            player.transform.position = (Vector3)Read(drop, "preFlightGroundPosition");
            Call(drop, "Land");
            actualLanding = drop.HasLanded && player.enabled;
            Require(actualLanding, "PRODUCTION_LANDING_HANDOFF_FAILED");
            Time.timeScale = 8f;
            Time.fixedDeltaTime = oldFixedDelta * 8f;
            nextSpawnProgress = 20;
            stage = 1;
            Note("ROUND " + (report.rounds.Count + 1) + " actual canopy opening -> glide -> landing observed; production spawn starting");
        }

        private static void WaitForPopulation()
        {
            Require(matchEnd != null && !matchEnd.IsFinished, "MATCH_FINISHED_DURING_POPULATION");
            int spawned = (int)Read(director, "spawnedRivals");
            if (spawned >= nextSpawnProgress)
            { Note("SPAWN " + spawned); nextSpawnProgress += 20; }
            if (!(bool)Read(director, "spawnComplete")) return;
            Require(spawned == 100, "PRODUCTION_POPULATION_NOT_100 count=" + spawned);
            Time.timeScale = 1f;
            Time.fixedDeltaTime = oldFixedDelta;
            settledFrames = 0;
            stage = 2;
        }

        private static void SettleAndSample()
        {
            if (++settledFrames < 60) return;
            snapshot = Snapshot();
            // Diagnostic work is deliberately after all memory measurements,
            // outside frame profiling, and leaves no retained texture handles.
            WriteTextureInventory(snapshot.round);
            report.rounds.Add(snapshot);
            Save();
            Note("ROUND " + snapshot.round + " snapshot objects=" + snapshot.gameObjects +
                " audio=" + snapshot.audioSources + " allocated=" + snapshot.allocatedBytes);
            if (report.completedRestarts == 3)
            {
                Require(report.rounds.Count == 4 && report.worldLoads == 4 &&
                    report.launchLoads == 3 && report.worldUnloads == 3,
                    "EXPECTED_FOUR_WORLDS_AND_THREE_LOADING_SCENE_TRANSITIONS");
                var first = report.rounds[0];
                report.allocatedDelta = snapshot.allocatedBytes - first.allocatedBytes;
                report.managedDelta = snapshot.managedAfterCollectionBytes - first.managedAfterCollectionBytes;
                report.gameObjectDelta = snapshot.gameObjects - first.gameObjects;
                report.audioSourceDelta = snapshot.audioSources - first.audioSources;
                report.materialDelta = snapshot.materials - first.materials;
                report.meshDelta = snapshot.meshes - first.meshes;
                var warmed = report.rounds[1];
                report.warmedAllocatedDelta = snapshot.allocatedBytes - warmed.allocatedBytes;
                report.warmedManagedDelta = snapshot.managedAfterCollectionBytes - warmed.managedAfterCollectionBytes;
                report.warmedGameObjectDelta = snapshot.gameObjects - warmed.gameObjects;
                report.warmedAudioSourceDelta = snapshot.audioSources - warmed.audioSources;
                report.warmedMaterialDelta = snapshot.materials - warmed.materials;
                report.warmedMeshDelta = snapshot.meshes - warmed.meshes;
                Require(report.audioSourceDelta == 0 && report.warmedAudioSourceDelta == 0,
                    "AUDIO_SOURCES_GREW_ACROSS_RESTARTS");
                Finish(true, null);
                return;
            }
            if (report.completedRestarts == 1)
            {
                snapshot.outcome = "defeat";
                health.ApplyDamage(2000000f, null);
                stage = 5;
            }
            else
            {
                snapshot.outcome = "victory";
                stage = 3;
            }
        }

        private static void DefeatAllButOne()
        {
            var rivals = (Array)Read(director, "rivals");
            finalRival = null;
            int alive = 0;
            for (int i = 0; i < rivals.Length; i++)
            {
                var rival = rivals.GetValue(i) as Component;
                if (rival == null) continue;
                var hp = rival.GetComponent<AarisOfflineHealth>();
                if (hp == null || hp.IsDead) continue;
                alive++;
                if (finalRival == null)
                { finalRival = rival; hp.RestoreHealth(hp.MaximumHealth); continue; }
                hp.ApplyDamage(100000f, player.gameObject);
            }
            Require(alive > 0 && finalRival != null, "NO_FINAL_RIVAL_FOR_VICTORY_TEST");
            Require((int)Read(director, "activeRivals") == 1 && !matchEnd.IsFinished,
                "VICTORY_DECLARED_BEFORE_FINAL_ELIMINATION");
            // The fallback owns managed references in normal play. Prime one
            // slot with a real current rival to exercise its teardown explicitly.
            var scratch = (Array)typeof(AarisOfflineBRDirector).GetField("aimBots", Static).GetValue(null);
            scratch.SetValue(finalRival, 0);
            stage = 4;
        }

        private static void VerifyFinalSurvivor()
        {
            Require(!matchEnd.IsFinished && finalRival != null, "LAST_LIVE_RIVAL_DID_NOT_BLOCK_VICTORY");
            finalRival.GetComponent<AarisOfflineHealth>().ApplyDamage(100000f, player.gameObject);
            finalRival = null;
            Require((int)Read(director, "activeRivals") == 0, "FINAL_DEATH_DID_NOT_RETIRE_RIVAL_COUNT");
            stage = 5;
        }

        private static Canvas ResultCanvas()
        {
            Canvas result = null;
            int count = 0;
            foreach (var canvas in player.GetComponentsInChildren<Canvas>(true))
            {
                if (canvas.sortingOrder != 500 || !canvas.gameObject.activeInHierarchy || !canvas.enabled) continue;
                result = canvas;
                count++;
            }
            Require(count == 1 && result != null, "RESULT_SCREEN_NOT_UNIQUE_AND_VISIBLE");
            return result;
        }

        private static bool ResultMatches(Canvas result, bool victory)
        {
            if (result.gameObject.name != (victory ? "Victory Screen" : "Defeat Screen")) return false;
            string expected = victory ? "VICTORY" : "DEFEATED";
            foreach (var label in result.GetComponentsInChildren<Text>(true))
                if (label.isActiveAndEnabled && label.text == expected) return true;
            return false;
        }

        private static void WaitForResult()
        {
            if (!matchEnd.IsFinished) return;
            Require(Time.timeScale == 0f && AudioListener.pause, "MATCH_RESULT_DID_NOT_PAUSE_GAMEPLAY");
            Require(!player.enabled && !player.GetComponent<AarisBattleActions>().enabled &&
                !player.GetComponent<AarisWeaponInventory>().enabled &&
                !player.GetComponent<AarisVehicleSession>().enabled, "RESULT_LEFT_PLAYER_INPUT_ENABLED");
            bool victory = snapshot.outcome == "victory";
            Canvas result = ResultCanvas();
            Require(ResultMatches(result, victory), "RESULT_UI_DOES_NOT_MATCH_FORCED_OUTCOME");
            int resultId = result.GetInstanceID();

            // Existing main exposes IsFinished and the actual result UI. Use
            // those authorities instead of requiring a new outcome property
            // or an announcement feature that this audit does not add.
            matchEnd.WinMatch();
            Call(matchEnd, "FinishMatch", !victory, null);
            Canvas repeated = ResultCanvas();
            Require(matchEnd.IsFinished && repeated.GetInstanceID() == resultId &&
                ResultMatches(repeated, victory) && Time.timeScale == 0f && AudioListener.pause,
                "DUPLICATE_OUTCOME_CHANGED_RESULT");
            snapshot.observedResultScreen = result.gameObject.name;
            snapshot.resultScreenMatchesOutcome = true;
            snapshot.listenerPausedOnResult = AudioListener.pause;
            snapshot.duplicateOutcomeIgnored = true;
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
            {
                ScreenCapture.CaptureScreenshot(Path.Combine(Output, "round-" + snapshot.round + "-" + snapshot.outcome + ".png"));
                snapshot.resultScreenshotRequested = true;
            }
            resultStartedAt = Time.realtimeSinceStartup;
            stage = 6;
            Save();
        }

        private static void RestartThroughButton()
        {
            if (Time.realtimeSinceStartup - resultStartedAt < .6f) return;
            var button = (Button)Read(matchEnd, "restartButton");
            Require(button != null && button.isActiveAndEnabled && button.interactable, "PLAY_AGAIN_NOT_ACTIONABLE");
            previousPlayerId = player.GetInstanceID();
            previousDirectorId = director.GetInstanceID();
            previousAudioId = audio.GetInstanceID();
            button.onClick.Invoke();
            Require(!button.interactable, "PLAY_AGAIN_LOAD_NOT_ACCEPTED");
            button.onClick.Invoke(); // double tap must not enqueue a second load
            snapshot.restartButtonAccepted = true;
            stage = 7;
            Save();
            Note("PLAY_AGAIN accepted round=" + snapshot.round);
        }

        private static void WaitForReload()
        {
            // Old native authorities must die before the next world owns input.
            if (player != null || director != null || audio != null) return;
            player = null; director = null; audio = null; drop = null; health = null; matchEnd = null;
            Require(Time.timeScale > 0f && !AudioListener.pause, "GLOBAL_PAUSE_NOT_RELEASED_ON_UNLOAD");
            CheckStaticAimScratch();
            report.completedRestarts++;
            stage = 0;
            Save();
        }

        private static void CheckStaticAimScratch()
        {
            var scratch = (Array)typeof(AarisOfflineBRDirector).GetField("aimBots", Static).GetValue(null);
            foreach (object value in scratch)
            {
                if (ReferenceEquals(value, null)) continue;
                var native = value as Object;
                Require(native != null, "STATIC_AIM_RETAINS_DESTROYED_RIVAL");
            }
        }

        private static int Count<T>() where T : Object =>
            Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length;

        private static int Subscribers(Type owner, string fieldName, out int stale)
        {
            stale = 0;
            var fieldInfo = owner.GetField(fieldName, Static);
            if (fieldInfo == null) return -1; // explicitly unobserved on a different Unity backend
            var handlers = fieldInfo.GetValue(null) as Delegate;
            if (handlers == null) return 0;
            Delegate[] subscribers = handlers.GetInvocationList();
            foreach (Delegate callback in subscribers)
                if (callback.Target is Object target && target == null) stale++;
            return subscribers.Length;
        }

        private static RoundSnapshot Snapshot()
        {
            var result = new RoundSnapshot { round = report.rounds.Count + 1,
                sceneHandle = player.gameObject.scene.handle, spawned = (int)Read(director, "spawnedRivals"),
                alive = (int)Read(director, "activeRivals"), pauseRestored = Time.timeScale > 0f && !AudioListener.pause,
                actualPlaneObserved = actualPlane, actualFreefallObserved = actualFreefall,
                actualOpeningObserved = actualOpening, actualGlidingObserved = actualGliding,
                actualLandingObserved = actualLanding,
                previousNativeObjectsRetired = player.GetInstanceID() != previousPlayerId &&
                    director.GetInstanceID() != previousDirectorId && audio.GetInstanceID() != previousAudioId };
            CheckStaticAimScratch(); result.staticAimScratchClean = true;
            var all = Object.FindObjectsByType<GameObject>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            result.gameObjects = all.Length;
            foreach (var item in all)
            {
                if (item.activeInHierarchy) result.activeGameObjects++;
                if (item.name == "Aaris Audio Voices (16 pooled)") result.audioRoots++;
            }
            result.players = Count<AarisThirdPersonPlayer>(); result.directors = Count<AarisOfflineBRDirector>();
            result.matchEnds = Count<AarisOfflineMatchEnd>(); result.audioDirectors = Count<AarisAudioDirector>();
            result.deathCrateWorlds = Count<AarisDeathCrateWorld>(); result.impactPools = Count<AarisCombatImpactPool>();
            result.behaviours = Count<MonoBehaviour>(); result.renderers = Count<Renderer>();
            result.audioSources = Count<AudioSource>(); result.vehicles = Count<AarisVehicleMotor>();
            var rivalType = typeof(AarisOfflineBRDirector).Assembly.GetType("Aaris.MapReview.AarisOfflineRival", true);
            result.bots = Object.FindObjectsByType(rivalType, FindObjectsInactive.Include, FindObjectsSortMode.None).Length;
            result.meshes = Resources.FindObjectsOfTypeAll<Mesh>().Length;
            result.materials = Resources.FindObjectsOfTypeAll<Material>().Length;
            result.textures = Resources.FindObjectsOfTypeAll<Texture>().Length;
            result.clips = Resources.FindObjectsOfTypeAll<AudioClip>().Length;
            result.lowMemorySubscribers = Subscribers(typeof(Application), "lowMemory", out int lowStale);
            result.logSubscribers = Subscribers(typeof(Application), "s_LogCallbackHandler", out int logStale);
            result.sceneLoadedSubscribers = Subscribers(typeof(SceneManager), "sceneLoaded", out int sceneStale);
            result.staleSubscribers = lowStale + logStale + sceneStale;
            // Collection is measurement-only, after population/settling, outside
            // any frame-time sample. Native totals include the Linux Editor.
            result.managedAfterCollectionBytes = GC.GetTotalMemory(true);
            result.allocatedBytes = Profiler.GetTotalAllocatedMemoryLong();
            result.reservedBytes = Profiler.GetTotalReservedMemoryLong();
            result.monoUsedBytes = Profiler.GetMonoUsedSizeLong();
            Require(result.players == 1 && result.directors == 1 && result.matchEnds == 1 &&
                result.audioDirectors == 1 && result.audioRoots == 1 && result.deathCrateWorlds == 1 && result.impactPools == 1,
                "DUPLICATE_OR_MISSING_MATCH_AUTHORITY");
            Require(result.bots <= 100 && result.alive <= 100 && result.spawned == 100, "DUPLICATE_RIVAL_POPULATION");
            Require(result.staleSubscribers == 0, "DESTROYED_OBJECT_STATIC_EVENT_SUBSCRIBER");
            return result;
        }

        private static void WriteTextureInventory(int round)
        {
            var inventory = new TextureInventory { round = round, frame = Time.frameCount,
                unityVersion = Application.unityVersion, graphicsDevice = SystemInfo.graphicsDeviceType.ToString() };
            foreach (Texture texture in Resources.FindObjectsOfTypeAll<Texture>())
            {
                if (texture == null) continue;
                var record = new TextureRecord { instanceId = texture.GetInstanceID(), name = texture.name,
                    path = AssetDatabase.GetAssetPath(texture), type = texture.GetType().Name,
                    dimension = texture.dimension.ToString(), width = texture.width, height = texture.height,
                    graphicsFormat = texture.graphicsFormat.ToString(), mipCount = texture.mipmapCount,
                    persistent = EditorUtility.IsPersistent(texture), readable = texture.isReadable,
                    hideFlags = texture.hideFlags.ToString(),
                    estimatedRuntimeMemorySizeLong = Profiler.GetRuntimeMemorySizeLong(texture) };
                if (texture is Texture2D texture2D)
                {
                    record.textureFormat = texture2D.format.ToString();
                    record.streamingMipmaps = texture2D.streamingMipmaps;
                    if (record.streamingMipmaps) record.loadedMipmapLevel = texture2D.loadedMipmapLevel;
                }
                else if (texture is RenderTexture renderTexture)
                {
                    record.textureFormat = renderTexture.format.ToString();
                    record.volumeDepth = renderTexture.volumeDepth;
                    record.antiAliasing = renderTexture.antiAliasing;
                }
                else if (texture is Texture3D texture3D) record.volumeDepth = texture3D.depth;
                else if (texture is Texture2DArray textureArray) record.volumeDepth = textureArray.depth;
                else if (texture is CubemapArray cubemapArray) record.volumeDepth = cubemapArray.cubemapCount * 6;
                else if (texture is Cubemap) record.volumeDepth = 6;
                inventory.estimatedRuntimeMemoryBytes += record.estimatedRuntimeMemorySizeLong;
                inventory.textures.Add(record);
            }
            inventory.textures.Sort((a, b) => a.instanceId.CompareTo(b.instanceId));
            File.WriteAllText(Path.Combine(Output, "round-" + round + "-textures.json"),
                JsonUtility.ToJson(inventory, true));
            Note("TEXTURES round=" + round + " count=" + inventory.textures.Count +
                " estimatedRuntimeBytes=" + inventory.estimatedRuntimeMemoryBytes);
        }

        private static void Finish(bool success, string failure)
        {
            if (SessionState.GetBool(Session + "Finish", false)) return;
            if (report == null) report = new Report();
            report.result = success ? "PASS" : "FAIL";
            report.failure = failure;
            Save();
            Note("RESULT=" + report.result + (failure == null ? "" : "\n" + failure));
            Time.timeScale = oldScale > 0f ? oldScale : 1f;
            Time.fixedDeltaTime = oldFixedDelta;
            AudioListener.pause = oldAudioPause;
            Application.runInBackground = oldRunInBackground;
            SessionState.SetInt(Session + "Exit", success ? 0 : 1);
            SessionState.SetBool(Session + "Finish", true);
            if (EditorApplication.isPlayingOrWillChangePlaymode) EditorApplication.isPlaying = false;
        }
    }
}
#endif
