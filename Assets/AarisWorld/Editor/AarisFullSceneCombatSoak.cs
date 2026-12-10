#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Unity.Profiling;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Object = UnityEngine.Object;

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
        private static readonly string DirectoryPath =
            Path.Combine(Path.GetTempPath(), "aaris-full-scene-combat-soak");
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private const int BaselineSamples = 200;
        // Keep the usual CI smoke fast. Set AARIS_FULLSCENE_SOAK_SECONDS=25
        // to sample sustained real-scene combat without editing scene assets.
        // Read once per Editor domain load, not per PlayMode frame.
        private static readonly float LoadedSecondsMinimum = ReadLoadedSecondsMinimum();
        private static readonly int LoadedSamplesMinimum =
            Mathf.Max(200, Mathf.CeilToInt(LoadedSecondsMinimum * 48f));

        private static float ReadLoadedSecondsMinimum()
        {
            string value = Environment.GetEnvironmentVariable("AARIS_FULLSCENE_SOAK_SECONDS");
            if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture,
                    out float seconds) || float.IsNaN(seconds) || float.IsInfinity(seconds))
                return 1.30f;
            return Mathf.Clamp(seconds, 1.30f, 60f);
        }
        private static AarisOfflineBRDirector director;
        private static AarisOfflineDrop drop;
        private static AarisOfflineHealth health;
        private static AarisThirdPersonPlayer player;
        private static ProfilerRecorder mainThread, gcFrame;
        private static Array rivals;
        private static readonly List<float> baselineMain = new List<float>(250);
        private static readonly List<float> loadedMain = new List<float>(3500);
        private static readonly List<long> baselineGc = new List<long>(250);
        private static readonly List<long> loadedGc = new List<long>(3500);
        private static readonly List<float> baselineDelta = new List<float>(250);
        private static readonly List<float> loadedDelta = new List<float>(3500);
        private static int stage, lastFrame = -1, warmup, loadedFrames, damageEvents;
        private static float sampleStarted, previousTimeScale, previousFixedDelta;
        private static bool hadRuntimeError;
        private static int peakSpawned, peakActive;
        private static Vector3[] movementOrigins;
        private static int peakCloseRigs, peakVisibleBodies, peakNearbyAlive, visualSampleFrames;
        private static Component rigRebuildTarget;
        private static int rigsBeforeTravel, originalRigRenderers;
        private static string errorFirst = "";
        static AarisFullSceneCombatSoak()
        {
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
            SessionState.SetBool(Session, false);
            SessionState.SetBool(Session + "Start", true);
            SessionState.SetBool(Session + "Finish", false);
            SessionState.SetInt(Session + "Exit", 1);
            SessionState.SetFloat(Session + "Deadline",
                (float)EditorApplication.timeSinceStartup + 360f);
            stage = 0;
            rigRebuildTarget = null;
            rigsBeforeTravel = originalRigRenderers = 0;
            peakCloseRigs = peakVisibleBodies = peakNearbyAlive = visualSampleFrames = 0;
            hadRuntimeError = false;
            errorFirst = "";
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

        private static void RuntimeLog(string message, string stack, LogType type)
        {
            if (!SessionState.GetBool(Session, false)) return;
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
            if (SessionState.GetBool(Session + "Finish", false))
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Session, false);
                SessionState.SetBool(Session + "Finish", false);
                int code = SessionState.GetInt(Session + "Exit", 1);
                if (Application.isBatchMode) EditorApplication.Exit(code);
                return;
            }
            if (!SessionState.GetBool(Session, false))
            {
                if (!SessionState.GetBool(Session + "Start", false) ||
                    EditorApplication.isPlayingOrWillChangePlaymode ||
                    EditorApplication.isCompiling || EditorApplication.isUpdating) return;
                try
                {
                    SessionState.SetBool(Session + "Start", false);
                    for (int i = 0; i < SceneManager.sceneCount; i++)
                        if (SceneManager.GetSceneAt(i).isDirty)
                            throw new InvalidOperationException("UNSAVED_SCENE");
                    EditorSceneManager.OpenScene(Scene, OpenSceneMode.Single);
                    SessionState.SetBool(Session, true);
                    EditorApplication.isPlaying = true;
                }
                catch (Exception ex) { Fail(ex.GetType().Name + " " + ex.Message); }
                return;
            }
            if (EditorApplication.timeSinceStartup >
                SessionState.GetFloat(Session + "Deadline", float.MaxValue))
            { Fail("TIMEOUT stage=" + stage + " spawned=" + peakSpawned); return; }
            if (!EditorApplication.isPlaying) return;
            int frame = Time.frameCount;
            if (frame == lastFrame || frame == 0) return;
            lastFrame = frame;
            try
            {
                // This QA harness deliberately disables Director.Update to
                // control spawning. Drive its dormant queue exactly once per
                // sampled frame so far bots retain their real combat, 100ms
                // proximity checks and delayed rig retirement in the fixture.
                if (stage >= 3 && director != null && !director.enabled)
                    director.TickDormantRivals(Time.time);
                if (stage == 0) { Setup(); return; }
                if (stage == 1) { PrewarmAndBaseline(); return; }
                if (stage == 2) { SpawnAll(); return; }
                if (stage == 3) { MoveToCombatAndMeasure(); return; }
                if (stage == 4) { VerifyRigRetirement(); return; }
                if (stage == 5) { VerifyRigRebuild(); return; }
            }
            catch (Exception ex)
            {
                Fail(ex.GetType().Name + " " + ex.Message +
                    (ex.InnerException == null ? "" :
                        " => " + ex.InnerException.Message));
            }
        }

        private static void Setup()
        {
            if (Time.frameCount < 6) return;
            player = Object.FindFirstObjectByType<AarisThirdPersonPlayer>();
            director = Object.FindFirstObjectByType<AarisOfflineBRDirector>();
            if (player == null || director == null || player.AimCamera == null) return;
            // Wait for MonoBehaviour.Start to schedule the real async visual prewarm.
            drop = player.GetComponent<AarisOfflineDrop>();
            health = player.GetComponent<AarisOfflineHealth>();
            if (drop == null || health == null)
                throw new InvalidOperationException("SAVED_PLAYER_MISSING_DROP_OR_HEALTH");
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
            baselineMain.Clear(); baselineGc.Clear(); baselineDelta.Clear();
            loadedMain.Clear(); loadedGc.Clear(); loadedDelta.Clear();
            mainThread = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 16);
            gcFrame = ProfilerRecorder.StartNew(ProfilerCategory.Memory,
                "GC Allocated In Frame", 16);
            health.Damaged += TrackDamage;
            stage = 1;
            Note("PASS scene loaded, original player landed, director temporarily paused");
        }

        private static void PrewarmAndBaseline()
        {
            // Keep naturally scheduled async Resources prewarm; a disabled
            // MonoBehaviour still runs an already-started Coroutine in Unity.
            if (!(bool)Read(director, "rivalVisualPrewarmComplete")) return;
            if (warmup++ < 40) return;
            Capture(baselineMain, baselineGc, baselineDelta);
            if (baselineMain.Count < BaselineSamples) return;
            Note("PASS 0-bot real-scene baseline captured; prewarm complete");
            director.enabled = true;
            Time.timeScale = 8f;
            Time.fixedDeltaTime = previousFixedDelta * 8f;
            stage = 2;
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
                worldPosition.y = terrain.SampleHeight(worldPosition) + 0.20f;
                return worldPosition;
            }
            return worldPosition;
        }

        private static void SpawnAll()
        {
            if ((Time.frameCount % 20) != 0) return;
            int spawned = (int)Read(director, "spawnedRivals");
            int active = (int)Read(director, "activeRivals");
            if (spawned > peakSpawned) peakSpawned = spawned;
            if (active > peakActive) peakActive = active;
            if (!(bool)Read(director, "spawnComplete")) return;
            rivals = (Array)Read(director, "rivals");
            Note("SPAWNED_REAL_SCENE=" + spawned + "/100" +
                " ACTIVE=" + active + " ATTEMPTED_PASSES=" + Read(director, "spawnPasses"));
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
            sampleStarted = Time.time;
            warmup = 0;
            stage = 3;
        }

        private static void MoveToCombatAndMeasure()
        {
            if (health.IsDead)
                throw new InvalidOperationException("PLAYER_DIED_BEFORE_PROFILE");
            if (health.CurrentHealth < 130f) health.RestoreHealth(150f);
            if (warmup++ <= 80) return;
            Capture(loadedMain, loadedGc, loadedDelta);
            loadedFrames++;
            // The 25-second endurance run legitimately ends with zero close
            // humanoids after rival-vs-rival kills and LOD retirement. Sample
            // genuine loaded rigs throughout combat, not only at its last frame.
            if ((loadedFrames % 20) == 0) TrackLoadedVisualPeaks();
            // Native visual imports and 0.55 sec staggered checks must get
            // game-time to run, not just many ultra-fast Editor frames.
            if (Time.time - sampleStarted < LoadedSecondsMinimum ||
                loadedFrames < LoadedSamplesMinimum) return;
            int humanoids = 0, far = 0, visible = 0;
            for (int i = 0; i < rivals.Length; i++)
            {
                var bot = rivals.GetValue(i) as Component;
                if (bot == null || !IsAlive(bot)) continue;
                if (HasVisibleBody(bot)) visible++;
                var close = (GameObject)Read(bot, "visualRoot");
                var distant = (GameObject)Read(bot, "farVisualRoot");
                if (close != null && close.activeInHierarchy) humanoids++;
                if (distant != null && distant.activeInHierarchy) far++;
            }
            Note("RUNTIME_ALIVE=" + Read(director, "activeRivals") +
                " VISIBLE=" + visible + " CLOSE_RIGS=" + humanoids +
                " FAR_LODS=" + far + " PLAYER_DAMAGE_EVENTS=" + damageEvents);
            Note("BASELINE_MAIN_THREAD=" + Stats(baselineMain));
            Note("100_BOT_MAIN_THREAD=" + Stats(loadedMain));
            Note("BASELINE_GC=" + GcStats(baselineGc));
            Note("100_BOT_GC=" + GcStats(loadedGc));
            Note("BASELINE_FRAME=" + Stats(baselineDelta));
            Note("100_BOT_FRAME=" + Stats(loadedDelta));
            Note("LOADED_SECONDS=" + (Time.time - sampleStarted).ToString("F3"));
            Note("LOADED_PEAK_NEARBY_ALIVE=" + peakNearbyAlive +
                " PEAK_CLOSE_RIGS=" + peakCloseRigs +
                " PEAK_VISIBLE=" + peakVisibleBodies +
                " VISUAL_SAMPLES=" + visualSampleFrames);
            // Capture the organic encounter before the deterministic damage
            // overlay test below adds its own synthetic 25-HP demonstration.
            int realEncounterDamageEvents = damageEvents;
            Note("LIVE_ENCOUNTER_PLAYER_DAMAGE_EVENTS=" + realEncounterDamageEvents);
            int movers = 0;
            float fastest = 0f;
            for (int i = 0; i < rivals.Length; i++)
            {
                var bot = rivals.GetValue(i) as Component;
                if (bot == null || !IsAlive(bot)) continue;
                Vector3 travel = bot.transform.position - movementOrigins[i];
                travel.y = 0f;
                if (travel.sqrMagnitude > 1f) movers++;
                fastest = Mathf.Max(fastest, travel.magnitude / (Time.time - sampleStarted));
            }
            Note($"RIVAL_TRAVEL_OVER_1M={movers} MAX_NET_METRES_PER_SECOND={fastest:F2}");
            if (movers == 0 || fastest > 6.2f)
                throw new InvalidOperationException("RIVAL_TRAVEL_OUT_OF_BOUNDS");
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
                Note("RESULT=PASS");
                Complete(0);
                return;
            }
            PrepareRigRetentionCheck();
        }

        private static void TrackLoadedVisualPeaks()
        {
            int near = 0, close = 0, visible = 0;
            for (int i = 0; i < rivals.Length; i++)
            {
                var bot = rivals.GetValue(i) as Component;
                if (bot == null || !IsAlive(bot)) continue;
                if ((bot.transform.position - player.transform.position).sqrMagnitude <
                    155f * 155f) near++;
                if (HasVisibleBody(bot)) visible++;
                var rig = (GameObject)Read(bot, "visualRoot");
                if (rig != null && rig.activeInHierarchy) close++;
            }
            peakNearbyAlive = Mathf.Max(peakNearbyAlive, near);
            peakCloseRigs = Mathf.Max(peakCloseRigs, close);
            peakVisibleBodies = Mathf.Max(peakVisibleBodies, visible);
            visualSampleFrames++;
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
                Note("RESULT=" + (hadRuntimeError ? "FAIL runtime_error" : "PASS"));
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
            if (healthLabel.text != "HP 200 / 200" ||
                Mathf.Abs(fill.rectTransform.sizeDelta.x - fullHealthWidth) > .1f)
                throw new InvalidOperationException("HP200_LABEL_OR_BAR_NOT_FULL label=" +
                    healthLabel.text + " width=" + fill.rectTransform.sizeDelta.x);
            Note("PASS native player HP 200 text and full-width bar");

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
                ForceHudAimRefresh(hud);
                if ((int)Read(hud, "lastReticleTier") != 0 || optic.gameObject.activeSelf)
                    throw new InvalidOperationException("HIP_FIRE_USED_SCOPE_GEOMETRY_" + guns[i]);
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
                if (scopeLabel.text != expected[i] || !inventory.Aiming ||
                    (int)Read(hud, "lastReticleTier") != powers[i] ||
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
                bool fired = inventory.Current.TryFire(camera, player.gameObject);
                if (!fired || inventory.Current.Magazine != ammo - 1 ||
                    victimHp.CurrentHealth >= before)
                    throw new InvalidOperationException("REAL_SCOPE_SHOT_NOT_DAMAGING_" + guns[i] +
                        " fired=" + fired + " ammo=" + inventory.Current.Magazine +
                        " hp=" + victimHp.CurrentHealth);
                VerifyPooledDamagePopup(hud, preparedDamageNumbers, popupIndex,
                    Mathf.Max(1, spec.pellets), "SCOPE_" + guns[i]);
                Note("PASS " + guns[i] + " scope=" + spec.scopePower +
                    " Red-Lock, " + expected[i] + ", physical bullet, HUD damage popup");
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
                    scopeLabel.text != "2X ADS")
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
            bool wallShot = inventory.Current.TryFire(camera, player.gameObject);
            if (!wallShot || inventory.Current.Magazine != beforeWallAmmo - 1 ||
                Mathf.Abs(victimHp.CurrentHealth - beforeWallShot) > .001f)
                throw new InvalidOperationException("REAL_WALL_SHOT_PASSED_COVER");
            Note("PASS real AssaultRifle no red-lock and no HP damage through wall");
            wall.SetActive(false);
            Object.Destroy(wall);
            VerifyStreamedScopeCover(hud, inventory, camera, victimCapsule, victimHp, calibration, ar);
            // A punch has no hit coordinate: validate actual 10 HP body damage
            // and the reusable floating damage-number feedback in Play Mode.
            victimHp.RestoreHealth(200f);
            int meleePopupBefore = (int)Read(hud, "numberIndex");
            var meleeRoute = typeof(AarisEquippedGun).GetMethod("ApplyDamage",
                BindingFlags.Static | BindingFlags.NonPublic, null,
                new[] { typeof(Collider), typeof(float), typeof(GameObject) }, null);
            if (meleeRoute == null)
                throw new InvalidOperationException("MELEE_DAMAGE_ROUTE_MISSING");
            meleeRoute.Invoke(null, new object[] { victimCapsule, 10f, player.gameObject });
            if (Mathf.Abs(victimHp.CurrentHealth - 190f) > .001f)
                throw new InvalidOperationException("MELEE_BODY_DAMAGE_FAILED hp=" + victimHp.CurrentHealth);
            VerifyPooledDamagePopup(hud, preparedDamageNumbers, meleePopupBefore, 1, "MELEE", "10");
            Note("PASS unpositioned melee hits body HP and shows the active reused damage label for 10");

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
            var selfRing = (MaskableGraphic)Read(awareness, "zoneDamage");
            if (health.CurrentHealth != 174f || healthLabel.text != "HP 174 / 200" ||
                (int)Read(awareness, "damageCursor") != directionalCursor ||
                damageOrigins[incomingSlot] != incomingOrigin || damageUntil[incomingSlot] != priorEnemyDeadline ||
                !selfRing.gameObject.activeInHierarchy ||
                Mathf.Abs((float)Read(awareness, "zoneDamageUntil") - Time.time - .8f) > .002f ||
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
                // Place the fixture inside the current circle, then hold its feet still
                // across a complete progress window as a solid obstacle would.
                Vector2 center = (Vector2)Read(director, "center");
                Vector3 feet = new Vector3(center.x, 0f, center.y);
                object[] patrol = { 10f, feet, Vector3.zero, 0f };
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

        private static void VerifyClusteredSupplies(AarisWeaponInventory inventory)
        {
            var tactical = player.GetComponent<AarisOfflineTacticalHUD>();
            var type = tactical.GetType();
            var sites = (System.Collections.IList)Read(tactical, "activeMedicalSites");
            Type siteType = type.GetNestedType("MedicalSite", BindingFlags.NonPublic);
            var kind = siteType.GetField("kind");
            object Ground(string name, float distance)
            {
                object site = Activator.CreateInstance(siteType, true);
                var visual = new GameObject("Temporary " + name);
                visual.transform.position = player.transform.position + Vector3.right * distance;
                siteType.GetField("visual").SetValue(site, visual);
                siteType.GetField("position").SetValue(site, visual.transform.position);
                kind.SetValue(site, Enum.Parse(kind.FieldType, name));
                sites.Add(site);
                return site;
            }
            bool Taken(object site) => (bool)siteType.GetField("taken").GetValue(site);

            int capacity = (int)Read(tactical, "maxMedkits");
            type.GetField("medkits", Private).SetValue(tactical, capacity);
            object medkit = Ground("Medkit", .5f);
            object backpack = Ground("Backpack", .7f);
            object vest = Ground("VestKit", .9f);
            object helmet = Ground("Helmet", 1.1f);
            object ammo = Ground("Ammo", 1.3f);
            object wall = Ground("GlooCanister", 1.5f);
            var gloo = player.GetComponent<AarisOfflineGlooWall>();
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
                throw new InvalidOperationException("AUTO_PICK_CLUSTER_TRANSFER");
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
            if (amount > 0f) damageEvents++;
        }

        private static void Capture(List<float> cpu, List<long> gc,
            List<float> frames)
        {
            if (mainThread.Valid && mainThread.Count > 0 &&
                mainThread.UnitType == ProfilerMarkerDataUnit.TimeNanoseconds && mainThread.LastValue > 0)
                cpu.Add(mainThread.LastValue / 1000000f);
            if (gcFrame.Valid && gcFrame.Count > 0 &&
                gcFrame.UnitType == ProfilerMarkerDataUnit.Bytes && gcFrame.LastValue >= 0)
                gc.Add(gcFrame.LastValue);
            float elapsed = Time.unscaledDeltaTime * 1000f;
            if (elapsed > 0f && elapsed < 3000f) frames.Add(elapsed);
        }

        private static string Stats(List<float> values)
        {
            if (values.Count == 0) return "UNAVAILABLE";
            float[] sorted = values.ToArray();
            Array.Sort(sorted);
            double total = 0;
            foreach (float v in sorted) total += v;
            int index = Mathf.Clamp(Mathf.CeilToInt(sorted.Length * .95f) - 1,
                0, sorted.Length - 1);
            return "frames=" + sorted.Length + " mean=" +
                (total / sorted.Length).ToString("F3") +
                "ms p95=" + sorted[index].ToString("F3") +
                "ms p99=" + sorted[Mathf.Clamp(Mathf.CeilToInt(sorted.Length * .99f) - 1, 0, sorted.Length - 1)].ToString("F3") +
                "ms max=" + sorted[sorted.Length - 1].ToString("F3") + "ms";
        }

        private static string GcStats(List<long> values)
        {
            if (values.Count == 0) return "UNAVAILABLE";
            long total = 0, peak = 0;
            foreach (long value in values)
            {
                total += value;
                peak = Math.Max(peak, value);
            }
            return "frames=" + values.Count + " mean=" +
                (total / (double)values.Count).ToString("F1") +
                "B/frame max=" + peak + "B/frame";
        }

        private static void Fail(string failure)
        {
            Note("RESULT=FAIL " + failure);
            Complete(1);
        }

        private static void Complete(int code)
        {
            if (mainThread.Valid) mainThread.Dispose();
            if (gcFrame.Valid) gcFrame.Dispose();
            if (health != null) health.Damaged -= TrackDamage;
            Time.timeScale = previousTimeScale > 0 ? previousTimeScale : 1f;
            if (previousFixedDelta > 0) Time.fixedDeltaTime = previousFixedDelta;
            SessionState.SetInt(Session + "Exit", code);
            SessionState.SetBool(Session + "Finish", true);
            if (EditorApplication.isPlaying) EditorApplication.isPlaying = false;
        }
    }
}
#endif
