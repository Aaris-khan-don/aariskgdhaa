#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Real PhysX combat contract in an isolated temporary scene.
    /// 100 simplified logical rivals, not a device FPS benchmark.
    /// </summary>
    public static class AarisBotCombatIntegrationQA
    {
        private static readonly Vector3 Origin = new Vector3(10000f, 10000f, 10000f);
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
        private static readonly Type BotType = typeof(AarisOfflineBRDirector).Assembly.GetType(
            "Aaris.MapReview.AarisOfflineRival", true);

        private static FieldInfo Field(Type type, string name, BindingFlags flags)
        {
            var field = type.GetField(name, flags);
            if (field == null) throw new InvalidOperationException("Missing field " + name);
            return field;
        }
        private static void Set(object target, string name, object value)
        {
            Field(target.GetType(), name, Instance).SetValue(target, value);
        }
        private static object Get(object target, string name)
        {
            return Field(target.GetType(), name, Instance).GetValue(target);
        }
        private static object Call(object target, string name, params object[] args)
        {
            var method = target.GetType().GetMethod(name, Instance);
            if (method == null) throw new InvalidOperationException("Missing method " + name);
            return method.Invoke(target, args);
        }
        private static void Check(bool pass, string label, StringBuilder result)
        {
            result.AppendLine((pass ? "PASS " : "FAIL ") + label);
            if (!pass) throw new InvalidOperationException(label);
        }
        private static AarisOfflineHealth Health(GameObject actor)
        {
            var hp = actor.AddComponent<AarisOfflineHealth>();
            Field(typeof(AarisOfflineHealth), "current", Instance).SetValue(hp, 200f);
            return hp;
        }
        // In Edit Mode, CharacterController bodies are not reliably registered
        // with PhysX until Play Mode. This query-only collider is an Editor
        // surrogate; the actual game uses its CharacterController.
        private static void QueryBody(GameObject actor)
        {
            var box = actor.AddComponent<BoxCollider>();
            box.center = Vector3.up * .9f;
            box.size = new Vector3(.62f, 1.8f, .62f);
        }
        private static CharacterController Capsule(GameObject actor)
        {
            var c = actor.AddComponent<CharacterController>();
            c.height = 1.8f;
            c.radius = .31f;
            c.center = Vector3.up * .9f;
            return c;
        }

        [MenuItem("Aaris/CI/Verify 100-bot combat selection and real damage")]
        public static void Run()
        {
            var report = new StringBuilder("Unity " + Application.unityVersion + "\n");
            Scene original = SceneManager.GetActiveScene();
            Scene scratch = default(Scene);
            int failures = 0;
            var active = Field(typeof(AarisOfflineBRDirector), "activeDirector", Static);
            object oldDirector = active.GetValue(null);
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                    throw new InvalidOperationException("EDITOR_BUSY");
                // Batchmode can start with an unsaved empty untitled scene.
                // Unity disallows additive scene creation beside that scene.
                bool emptyBatchScene = Application.isBatchMode &&
                    string.IsNullOrEmpty(original.path) && original.rootCount == 0;
                if (!emptyBatchScene)
                {
                    scratch = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,
                        NewSceneMode.Additive);
                    SceneManager.SetActiveScene(scratch);
                }
                VerifyDamage(report);
                VerifyDestructibleHitConfirmation(report);
                VerifyBots(report, active);
                VerifyStreamedOutBotLineOfSight(report);
                VerifyStreamedGroundLootPickup(report);
                VerifyVirtualCombat(report);
                VerifyVirtualMovementCover(report);
                VerifyVirtualTerrainSeam(report);
                VerifyVirtualTerrainShotCover(report);
                VerifyRivalCameraWake(report);
                VerifyNearRivalRendererCulling(report);
                VerifyBotLootCover(report);
            }
            catch (Exception ex)
            {
                failures++;
                report.AppendLine("FAIL " + ex.GetType().Name + ": " + ex.Message);
                if (ex.InnerException != null)
                    report.AppendLine("CAUSE " + ex.InnerException.GetType().Name +
                        ": " + ex.InnerException.Message);
            }
            finally
            {
                active.SetValue(null, oldDirector);
                if (original.IsValid() && original.isLoaded)
                    SceneManager.SetActiveScene(original);
                if (scratch.IsValid() && scratch.isLoaded)
                    EditorSceneManager.CloseScene(scratch, true);
            }
            report.AppendLine("RESULT=" + (failures == 0 ? "PASS" : "FAIL"));
            string directory = Path.Combine(Path.GetTempPath(), "aaris-bot-combat-qa");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "report.txt"), report.ToString());
            Debug.Log(report.ToString());
            if (Application.isBatchMode) EditorApplication.Exit(failures == 0 ? 0 : 1);
        }

        // An isolated, executable native PhysX gate for the exact production
        // rival sight/muzzle methods; can also run in a /tmp source-only project.
        public static void RunStreamedBotCoverQA()
        {
            var report = new StringBuilder("Unity " + Application.unityVersion + "\n");
            var active = Field(typeof(AarisOfflineBRDirector), "activeDirector", Static);
            object previous = active.GetValue(null);
            try
            {
                VerifyStreamedOutBotLineOfSight(report);
                report.AppendLine("RESULT=PASS");
            }
            catch (Exception ex)
            {
                report.AppendLine("RESULT=FAIL " + ex);
                throw;
            }
            finally
            {
                active.SetValue(null, previous);
                string directory = Path.Combine(Path.GetTempPath(), "aaris-bot-streamed-cover-qa");
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, "result.txt"), report.ToString());
                Debug.Log(report.ToString());
            }
        }

        // Executes the actual virtual combat movement on native TerrainData.
        // No scene assets are saved, and the virtual rival has no PhysX body.
        public static void RunVirtualMovementCoverQA()
        {
            var report = new StringBuilder("Unity " + Application.unityVersion + "\n");
            try
            {
                VerifyVirtualMovementCover(report);
                report.AppendLine("RESULT=PASS");
            }
            catch (Exception ex)
            {
                report.AppendLine("RESULT=FAIL " + ex);
                throw;
            }
            finally
            {
                string directory = Path.Combine(Path.GetTempPath(), "aaris-virtual-movement-cover-qa");
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, "result.txt"), report.ToString());
                Debug.Log(report.ToString());
            }
        }

        private static void VerifyVirtualMovementCover(StringBuilder report)
        {
            var previous = Field(typeof(AarisOfflineBRDirector), "activeDirector", Static);
            object original = previous.GetValue(null);
            var root = new GameObject("Temporary virtual movement cover QA");
            var data = new TerrainData {
                heightmapResolution = 33, size = new Vector3(60f, 10f, 60f)
            };
            try
            {
                var tile = Terrain.CreateTerrainGameObject(data);
                tile.transform.SetParent(root.transform);
                tile.transform.position = Origin + new Vector3(-30f, 0f, -10f);
                var director = root.AddComponent<AarisOfflineBRDirector>();
                director.enabled = false;
                Set(director, "terrains", new[] { tile.GetComponent<Terrain>() });
                Call(director, "CacheTerrainProbeMetadata");

                var actor = new GameObject("Math-only movement actor");
                actor.transform.SetParent(root.transform, false);
                var bot = actor.AddComponent(BotType);
                Set(bot, "owner", director);
                Set(bot, "health", Health(actor));
                Set(bot, "virtualBody", true);
                Set(bot, "avoidanceHandedness", 1f);
                Set(bot, "nextThink", 100000f);
                Set(bot, "nextAttack", 100000f);

                var wall = new GameObject("Thin wall shared by physical and virtual movers");
                wall.transform.SetParent(root.transform, false);
                wall.transform.position = Origin + new Vector3(0f, 1f, .70f);
                var box = wall.AddComponent<BoxCollider>();
                box.size = new Vector3(20f, 2f, .15f);
                var cover = root.AddComponent<AarisNearbyColliders>();
                Set(cover, "obstacles", new Collider[] { box });
                Set(cover, "worldBounds", new Bounds[1]);
                Set(cover, "localBoxBounds", new Bounds[1]);
                Set(cover, "worldToBox", new Matrix4x4[1]);
                Set(cover, "streamed", new bool[1]);
                Set(cover, "disabledByStreaming", new bool[1]);
                Set(cover, "probeVisited", new int[1]);
                Call(cover, "IndexCollider", 0);
                Set(cover, "indexReady", true);
                Set(director, "nearbyColliders", cover);
                Vector3 start = Origin + Vector3.up * .08f;
                // Exercise a walking patrol leg directly toward the wall at this
                // out-of-map fixture, after its normal waypoint pause has ended.
                Set(bot, "roamPoint", start + Vector3.forward * 20f);
                Set(bot, "roamUntil", 100f);
                Set(bot, "roamPace", 4.2f);
                void ResetApproach()
                {
                    actor.transform.SetPositionAndRotation(start, Quaternion.identity);
                    // Each wall configuration starts a fresh approach. Teleporting
                    // to the same origin must not accumulate simulated stuck time.
                    Set(bot, "measureProgressAt", 0f);
                    Set(bot, "escapeUntil", 0f);
                    Set(bot, "horizontalVelocity", Vector3.zero);
                }
                Vector3 step = Vector3.forward * 4f;
                Vector3 half = new Vector3(.36f, .90f, .36f);

                Check(!(bool)Call(director, "WouldCrossInactiveCover", start, step, false),
                    "Physical movement still delegates active walls to its native capsule", report);
                for (int mode = 0; mode < 2; mode++)
                {
                    box.enabled = mode == 0;
                    ((bool[])Get(cover, "disabledByStreaming"))[0] = mode == 1;
                    ResetApproach();
                    Check((bool)Call(director, "WouldCrossInactiveCover", start, step, true),
                        "Four-metre virtual sweep cannot tunnel through " +
                        (mode == 0 ? "active" : "streamed-out") + " thin cover", report);
                    Call(bot, "TickVirtualCombat", 20f + mode, .35f,
                        Origin + Vector3.right * 1000f);
                    Vector3 travel = actor.transform.position - start;
                    Check(travel.z < .26f && travel.sqrMagnitude > .01f &&
                        actor.GetComponent<CharacterController>() == null &&
                        box.enabled == (mode == 0),
                        "Virtual actor flanks " + (mode == 0 ? "active" : "streamed-out") +
                        " cover without a PhysX receiver or collider toggles", report);
                }

                // The old short-step guard only tested a box .72m ahead.
                // A 2cm wall immediately beyond the real .31m capsule radius
                // was missed at both .35m and .70m movement distances.
                box.enabled = true;
                ((bool[])Get(cover, "disabledByStreaming"))[0] = false;
                wall.transform.position = Origin + new Vector3(0f, 1f, .325f);
                box.size = new Vector3(20f, 2f, .02f);
                ((System.Collections.IDictionary)Get(cover, "cells")).Clear();
                Call(cover, "IndexCollider", 0);
                foreach (float travelLength in new[] { .35f, .70f })
                {
                    Check((bool)Call(director, "WouldCrossInactiveCover", start,
                        Vector3.forward * travelLength, true),
                        "Continuous virtual sweep catches near-start thin wall at step " +
                        travelLength, report);
                    ResetApproach();
                    Call(bot, "TickVirtualCombat", 22f, travelLength / 2.85f,
                        Origin + Vector3.right * 1000f);
                    Vector3 travel = actor.transform.position - start;
                    Check(travel.z < .02f && travel.sqrMagnitude > .001f,
                        "Near-wall virtual actor takes a clear tangent without padding trap at step " +
                        travelLength, report);
                }
                wall.transform.position = Origin + new Vector3(.40f, 1f, .05f);
                box.size = new Vector3(.02f, 2f, .02f);
                ((System.Collections.IDictionary)Get(cover, "cells")).Clear();
                Call(cover, "IndexCollider", 0);
                Check((bool)Call(director, "WouldCrossInactiveCover", start,
                    new Vector3(.5f, 0f, .5f), true),
                    "Continuous virtual sweep covers diagonal intermediate footprint", report);

                wall.transform.position = Origin + new Vector3(0f, 1f, .70f);
                box.size = new Vector3(20f, 2f, .15f);
                ((System.Collections.IDictionary)Get(cover, "cells")).Clear();
                Call(cover, "IndexCollider", 0);

                box.enabled = false;
                ((bool[])Get(cover, "disabledByStreaming"))[0] = false;
                Check(!(bool)Call(director, "WouldCrossInactiveCover", start, step, true),
                    "Externally disabled wall is not revived as virtual cover", report);
                box.enabled = true;
                box.isTrigger = true;
                Check(!(bool)Call(director, "WouldCrossInactiveCover", start, step, true),
                    "Trigger volumes do not trap virtual fighters", report);
                box.isTrigger = false;
                wall.SetActive(false);
                ResetApproach();
                Call(bot, "TickVirtualCombat", 23f, .35f, Origin + Vector3.right * 1000f);
                Check(actor.transform.position.z > Origin.z + .90f,
                    "Removed cover restores forward movement instead of freezing the bot", report);
                wall.SetActive(true);

                // Rebuild this fixture's same authored bounds as an oversized
                // wall. This bypasses the normal grid buckets in production.
                ((System.Collections.IDictionary)Get(cover, "cells")).Clear();
                box.size = new Vector3(40000f, 2f, .15f);
                Call(cover, "IndexCollider", 0);
                Check((bool)Call(director, "WouldCrossInactiveCover",
                    start + Vector3.right * 3000f, step, true),
                    "Oversized active cover participates in virtual sweeps", report);
                Check((bool)Call(cover, "HasPotentialInactiveObstacle", start,
                    new Vector3(3200000f, 2f, 3200000f), Quaternion.identity, true),
                    "Bounded exhaustive fallback includes active cover for giant probes", report);

                Set(cover, "indexReady", false);
                Check((bool)Call(cover, "HasPotentialInactiveObstacle", start, half,
                    Quaternion.identity, true) &&
                    !(bool)Call(cover, "HasPotentialInactiveObstacle", start, half,
                    Quaternion.identity, false),
                    "Incomplete index holds virtual movement while physical movers keep live collision", report);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(data);
                previous.SetValue(null, original);
            }
        }

        private static void VerifyStreamedOutBotLineOfSight(StringBuilder report)
        {
            var root = new GameObject("Temporary streamed-cover bot sight QA");
            try
            {
                var player = new GameObject("Streamed cover player");
                player.transform.SetParent(root.transform, false);
                player.transform.position = Origin;
                var playerCapsule = Capsule(player);
                QueryBody(player);
                var playerHealth = Health(player);

                var directorObject = new GameObject("Streamed cover director");
                directorObject.transform.SetParent(root.transform, false);
                var director = directorObject.AddComponent<AarisOfflineBRDirector>();
                director.enabled = false;
                Set(director, "player", player.transform);
                Set(director, "playerHealth", playerHealth);

                var shooter = new GameObject("Streamed cover bot");
                shooter.transform.SetParent(root.transform, false);
                shooter.transform.position = Origin + Vector3.forward * 7f;
                shooter.transform.rotation = Quaternion.LookRotation(Vector3.back);
                Capsule(shooter);
                QueryBody(shooter);
                var rival = shooter.AddComponent(BotType);
                Set(rival, "owner", director);
                Set(rival, "playerTarget", player.transform);
                Set(rival, "playerTargetCapsule", playerCapsule);
                Set(rival, "playerTargetHealth", playerHealth);
                Physics.SyncTransforms();
                Check((bool)Call(rival, "HasSightTo", player.transform),
                    "Open real bot-to-player sight is allowed", report);

                var wall = new GameObject("Streamable static wall");
                wall.transform.SetParent(root.transform, false);
                wall.transform.position = Origin + new Vector3(0f, 1.1f, 3f);
                var box = wall.AddComponent<BoxCollider>();
                box.size = new Vector3(1.5f, 2f, 0.14f);
                Physics.SyncTransforms();
                Check(!(bool)Call(rival, "HasSightTo", player.transform),
                    "Live physical wall stops bot sight", report);

                var streamer = directorObject.AddComponent<AarisNearbyColliders>();
                Set(streamer, "obstacles", new Collider[] { box });
                Set(streamer, "worldBounds", new Bounds[1]);
                Set(streamer, "localBoxBounds", new Bounds[1]);
                Set(streamer, "worldToBox", new Matrix4x4[1]);
                Set(streamer, "streamed", new bool[1]);
                Set(streamer, "disabledByStreaming", new bool[1]);
                Set(streamer, "probeVisited", new int[1]);
                Call(streamer, "IndexCollider", 0);
                Set(streamer, "indexReady", true);
                Set(director, "nearbyColliders", streamer);

                box.enabled = false;
                ((bool[])Get(streamer, "disabledByStreaming"))[0] = true;
                Physics.SyncTransforms();
                Check(!(bool)Call(rival, "HasSightTo", player.transform),
                    "Streamed-out wall blocks real bot tactical sight", report);
                object[] ray = { player.transform, default(RaycastHit) };
                Check(!(bool)Call(rival, "TryGetSightHit", ray),
                    "Streamed-out wall blocks real bot shot receiver", report);
                Check(Mathf.Abs(playerHealth.CurrentHealth - 200f) < .01f,
                    "Denied streamed-cover shot leaves player HP at 200", report);

                box.enabled = true;
                ((bool[])Get(streamer, "disabledByStreaming"))[0] = false;
                Physics.SyncTransforms();
                Check(!(bool)Call(rival, "HasSightTo", player.transform),
                    "Re-enabled wall still stops bot sight", report);
                wall.SetActive(false);
                Physics.SyncTransforms();
                Check((bool)Call(rival, "HasSightTo", player.transform),
                    "Bot reacquires player after wall removal", report);
                Check((bool)Call(rival, "TryGetSightHit", ray),
                    "The exposed player is the bot's first hit", report);
                var hit = (RaycastHit)ray[1];
                var apply = typeof(AarisEquippedGun).GetMethod("ApplyDamage", Static, null,
                    new[] { typeof(Collider), typeof(float), typeof(GameObject), typeof(Vector3?), typeof(float) }, null);
                Check(apply != null && (bool)apply.Invoke(null,
                        new object[] { hit.collider, 15f, shooter, hit.point, 1.75f }) &&
                    playerHealth.CurrentHealth < 200f && playerHealth.DamageRevision == 1,
                    "One unobstructed bot shot reduces player HP exactly once", report);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        // Native editor regression for the same stance-aware pickup ray used
        // in gameplay. Cover is intentionally disabled by streaming while its
        // cached bounds remain in the existing authored collider index.
        public static void RunStreamedCratePickupQA()
        {
            var report = new StringBuilder("Unity " + Application.unityVersion + "\n");
            try
            {
                VerifyStreamedCratePickup(report);
                report.AppendLine("RESULT=PASS");
            }
            catch (Exception ex)
            {
                report.AppendLine("RESULT=FAIL " + ex);
                throw;
            }
            finally
            {
                Debug.Log(report.ToString());
            }
        }

        private static void VerifyStreamedCratePickup(StringBuilder report)
        {
            var root = new GameObject("Isolated streamed crate reach QA");
            try
            {
                var camera = new GameObject("QA saved player camera");
                camera.transform.SetParent(root.transform, false);
                camera.tag = "MainCamera";
                camera.AddComponent<Camera>();

                var actor = new GameObject("Stance-aware crate collector");
                actor.transform.SetParent(root.transform, false);
                actor.transform.position = Origin;
                var motor = actor.AddComponent<AarisThirdPersonPlayer>();
                motor.enabled = false;
                actor.transform.position = Origin;
                var capsule = actor.GetComponent<CharacterController>();
                capsule.height = 1.8f;
                capsule.center = Vector3.up * .9f;

                var crate = root.AddComponent<AarisDeathCrateWorld>();
                Call(crate, "Bind", actor.transform);
                Vector3 from = actor.transform.position;
                Vector3 to = from + Vector3.right * 2.0f;
                Physics.SyncTransforms();
                Check((bool)Call(crate, "Reachable", from, to),
                    "Unobstructed two-metre crate is reachable", report);

                var wall = new GameObject("Streamed-out crate divider");
                wall.transform.SetParent(root.transform, false);
                wall.transform.position = from + new Vector3(1f, .7f, 0f);
                var box = wall.AddComponent<BoxCollider>();
                box.size = new Vector3(.14f, 2f, 2f);
                Physics.SyncTransforms();
                Check(!(bool)Call(crate, "Reachable", from, to),
                    "Live wall blocks crate pickup", report);

                var indexObject = new GameObject("Pickup static cover index");
                indexObject.transform.SetParent(root.transform, false);
                var cover = indexObject.AddComponent<AarisNearbyColliders>();
                cover.enabled = false;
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
                // Exercise the real near-player query shortcut. It must NOT
                // incorrectly skip short disabled-cover pickup probes.
                Set(cover, "query", 1);
                Set(cover, "lastPosition", from);
                Set(motor, "nearbyColliders", cover);
                cover.enabled = true;
                Check(cover.isActiveAndEnabled,
                    "Streaming index is active for native pickup QA", report);

                box.enabled = false;
                ((bool[])Get(cover, "disabledByStreaming"))[0] = true;
                float[] stances = { 1.8f, 1.2f, .5f };
                for (int i = 0; i < stances.Length; i++)
                {
                    capsule.height = stances[i];
                    capsule.center = Vector3.up * stances[i] * .5f;
                    Physics.SyncTransforms();
                    Check(!(bool)Call(crate, "Reachable", from, to),
                        "Streamed wall denies crate at stance height=" + stances[i], report);
                }
                box.enabled = true;
                ((bool[])Get(cover, "disabledByStreaming"))[0] = false;
                Physics.SyncTransforms();
                Check(!(bool)Call(crate, "Reachable", from, to),
                    "Re-enabled wall still denies crate pickup", report);
                wall.SetActive(false);
                Physics.SyncTransforms();
                Check((bool)Call(crate, "Reachable", from, to),
                    "Crate becomes reachable after divider removed", report);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        // In a disposable native Unity Editor, confirm real IL/C# schedule
        // semantics with reflection; game scripts live in another assembly.
        // This does not simulate a Snapdragon phone or measure GPU FPS.
        public static void RunHudLockSightBudgetQA()
        {
            var report = new StringBuilder("Unity " + Application.unityVersion + "\n");
            try
            {
                VerifyHudLockSightBudget(report);
                report.AppendLine("RESULT=PASS");
            }
            catch (Exception ex)
            {
                report.AppendLine("RESULT=FAIL " + ex);
                throw;
            }
            finally
            {
                Debug.Log(report.ToString());
            }
        }

        private static void VerifyHudLockSightBudget(StringBuilder report)
        {
            var method = typeof(AarisCombatFeedbackHUD).GetMethod(
                "ScheduleLockedSightCheck", Static);
            Check(method != null,
                "Production HUD lock-sight gate compiles and is reachable", report);
            // 60 rendered frames a second for two seconds. Previously every
            // intermediate frame with a lock spent real cover raycasts.
            float next = 0f;
            int checks = 0;
            for (int frame = 0; frame < 120; frame++)
            {
                float now = frame / 60f;
                object[] args = { now, next };
                if ((bool)method.Invoke(null, args)) checks++;
                next = (float)args[1];
            }
            Check(checks >= 35 && checks <= 42,
                "Locked Red-Lock samples bounded to about 20 per second", report);
            object[] immediate = { 2f, 2f };
            Check((bool)method.Invoke(null, immediate),
                "Changed camera or optic can force immediate sight recheck", report);
            object[] premature = { 2.001f, immediate[1] };
            Check(!(bool)method.Invoke(null, premature),
                "Early frame never repeats the same costly LOS query", report);
            object[] due = { 2.05f, immediate[1] };
            Check((bool)method.Invoke(null, due),
                "Forty-five millisecond lock refresh admits new cover", report);
        }

        // Player and bot ground-gun pickup must obey the same disabled static
        // cover as shots and death crates. Operates on real native BoxColliders
        // inside a disposable Editor scene (no saved scene modification).
        public static void RunStreamedGroundLootQA()
        {
            var report = new StringBuilder("Unity " + Application.unityVersion + "\n");
            try
            {
                VerifyStreamedGroundLootPickup(report);
                report.AppendLine("RESULT=PASS");
            }
            catch (Exception ex)
            {
                report.AppendLine("RESULT=FAIL " + ex);
                throw;
            }
            finally
            {
                Debug.Log(report.ToString());
            }
        }

        private static void VerifyStreamedGroundLootPickup(StringBuilder report)
        {
            var root = new GameObject("Isolated streamed ground-loot reach QA");
            try
            {
                var view = new GameObject("Saved ground-loot QA camera");
                view.transform.SetParent(root.transform, false);
                view.tag = "MainCamera";
                view.AddComponent<Camera>();

                var actor = new GameObject("Ground-loot player");
                actor.transform.SetParent(root.transform, false);
                actor.transform.position = Origin;
                var motor = actor.AddComponent<AarisThirdPersonPlayer>();
                motor.enabled = false;
                actor.transform.position = Origin;
                var playerCapsule = actor.GetComponent<CharacterController>();
                playerCapsule.height = 1.8f;
                playerCapsule.center = Vector3.up * .9f;

                var rival = new GameObject("Ground-loot rival without motor");
                rival.transform.SetParent(root.transform, false);
                rival.transform.position = Origin + Vector3.forward * 6f;
                var rivalCapsule = rival.AddComponent<CharacterController>();
                rivalCapsule.height = 1.8f;
                rivalCapsule.center = Vector3.up * .9f;

                var world = root.AddComponent<AarisWeaponLootWorld>();
                Set(world, "player", actor.transform);
                // Exercise the lazy fixture path as well as the production
                // EnsureForPlayer cache (which assigns playerMotor directly).
                Vector3 playerLoot = actor.transform.position + Vector3.right * 2f;
                Vector3 botLoot = rival.transform.position + Vector3.right * 2f;
                Physics.SyncTransforms();
                Check((bool)Call(world, "HasClearPickupPath", actor.transform, playerLoot) &&
                      (bool)Call(world, "HasClearPickupPath", rival.transform, botLoot),
                    "Open ground-gun lanes allow player and rival pickups", report);
                Check(Get(world, "playerMotor") == motor,
                    "Floor-loot world caches the real player motor without Find", report);

                var wall = new GameObject("Streamed-out ground-gun divider");
                wall.transform.SetParent(root.transform, false);
                wall.transform.position = Origin + new Vector3(1f, .7f, 3f);
                var box = wall.AddComponent<BoxCollider>();
                box.size = new Vector3(.14f, 2f, 13f);
                Physics.SyncTransforms();
                Check(!(bool)Call(world, "HasClearPickupPath", actor.transform, playerLoot) &&
                      !(bool)Call(world, "HasClearPickupPath", rival.transform, botLoot),
                    "Live house divider blocks both floor-gun pickup paths", report);

                var gridObject = new GameObject("Floor-loot static cover grid");
                gridObject.transform.SetParent(root.transform, false);
                var cover = gridObject.AddComponent<AarisNearbyColliders>();
                cover.enabled = false;
                Set(cover, "target", actor.transform);
                Set(cover, "obstacles", new Collider[] { box });
                Set(cover, "worldBounds", new Bounds[1]);
                Set(cover, "localBoxBounds", new Bounds[1]);
                Set(cover, "worldToBox", new Matrix4x4[1]);
                Set(cover, "streamed", new bool[1]);
                Set(cover, "disabledByStreaming", new bool[1]);
                Set(cover, "probeVisited", new int[1]);
                Call(cover, "IndexCollider", 0);
                Set(cover, "indexReady", true);
                Set(cover, "query", 1);
                Set(cover, "lastPosition", actor.transform.position);
                Set(motor, "nearbyColliders", cover);
                cover.enabled = true;

                box.enabled = false;
                ((bool[])Get(cover, "disabledByStreaming"))[0] = true;
                float[] stanceHeights = { 1.8f, 1.2f, .5f };
                for (int i = 0; i < stanceHeights.Length; i++)
                {
                    float h = stanceHeights[i];
                    playerCapsule.height = h;
                    playerCapsule.center = Vector3.up * h * .5f;
                    rivalCapsule.height = h;
                    rivalCapsule.center = Vector3.up * h * .5f;
                    Physics.SyncTransforms();
                    Check(!(bool)Call(world, "HasClearPickupPath",
                              actor.transform, playerLoot) &&
                          !(bool)Call(world, "HasClearPickupPath",
                              rival.transform, botLoot),
                        "Streamed house blocks player and rival gun pickup at stance height=" +
                        h, report);
                }
                box.enabled = true;
                ((bool[])Get(cover, "disabledByStreaming"))[0] = false;
                Physics.SyncTransforms();
                Check(!(bool)Call(world, "HasClearPickupPath",
                          actor.transform, playerLoot) &&
                      !(bool)Call(world, "HasClearPickupPath",
                          rival.transform, botLoot),
                    "Re-enabled wall still blocks both physical pickups", report);
                wall.SetActive(false);
                Physics.SyncTransforms();
                Check((bool)Call(world, "HasClearPickupPath",
                          actor.transform, playerLoot) &&
                      (bool)Call(world, "HasClearPickupPath",
                          rival.transform, botLoot),
                    "Removing house divider restores both pickups", report);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        private static void VerifyRivalCameraWake(StringBuilder report)
        {
            var root = new GameObject("Temporary rival camera wake QA");
            try
            {
                root.transform.position = Origin;
                var playerHP = Health(root);
                var end = root.AddComponent<AarisOfflineMatchEnd>();
                var director = root.AddComponent<AarisOfflineBRDirector>();
                Set(director, "player", root.transform);
                Set(director, "playerHealth", playerHP);
                Set(director, "matchEnd", end);
                Set(director, "started", true);
                Set(director, "activeRivals", 1);

                var cameraNode = new GameObject("Gameplay camera");
                cameraNode.transform.SetParent(root.transform, false);
                cameraNode.transform.localPosition = Vector3.up * 0.95f;
                var camera = cameraNode.AddComponent<Camera>();
                camera.aspect = 1f;
                camera.fieldOfView = 50f;
                camera.farClipPlane = 350f;
                Set(director, "cachedRivalCamera", camera);
                Set(director, "nextRivalCameraLookup", float.MaxValue);
                Check((bool)Call(director, "IsDistantRivalOnScreen",
                          Origin + new Vector3(140f, 0f, 300f)) &&
                      !(bool)Call(director, "IsDistantRivalOnScreen",
                          Origin + new Vector3(145f, 0f, 300f)) &&
                      (bool)Call(director, "IsDistantRivalOnScreen",
                          Origin + Vector3.forward * 351.5f) &&
                      !(bool)Call(director, "IsDistantRivalOnScreen",
                          Origin + Vector3.forward * 354f),
                    "Shared camera frustum keeps silhouette margin and rejects offscreen and far-clipped bodies",
                    report);

                // Touchdown creates a silhouette immediately when in view.
                // Publish the offscreen view before Initialize, including the
                // frustum cached by the checks above in this same Editor frame.
                camera.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
                Call(director, "WakeRivalsOnCameraChange", Origin, Time.time);
                var actor = new GameObject("Sleeping scoped rival");
                actor.transform.SetParent(root.transform, false);
                actor.transform.localPosition = new Vector3(70f, 0f, 300f);
                var health = Health(actor);
                var bot = actor.AddComponent(BotType);
                Call(bot, "Initialize", director, health, root.transform, playerHP, 0);
                var roster = (Array)Get(director, "rivals");
                roster.SetValue(bot, 0);
                Call(director, "TrackRivalPosition", 0, bot, actor.transform.position);
                float now = Time.time;
                float combatDue = now + 10f;
                Set(bot, "nextFarSimulation", combatDue);
                Set(bot, "nextCameraProbe", combatDue);
                Set(bot, "nextDormantProximityProbe", combatDue);
                Set(bot, "dormantOffscreenVirtual", true);
                Call(bot, "SetCentralDormancy", true);
                Call(director, "WakeRivalsOnCameraChange", Origin, now);
                director.TickDormantRivals(now);
                Check(Get(bot, "farVisualRoot") == null &&
                      actor.GetComponent<CharacterController>() == null,
                    "A sleeping off-camera rival keeps no mesh or native hit receiver", report);

                camera.transform.localRotation = Quaternion.identity;
                Call(director, "WakeRivalsOnCameraChange", Origin, now);
                director.TickDormantRivals(now);
                var mesh = (GameObject)Get(bot, "farVisualRoot");
                var body = actor.GetComponent<CharacterController>();
                Check(mesh != null && mesh.activeSelf && body != null && body.enabled &&
                      !((Behaviour)bot).enabled && (bool)Get(bot, "virtualBody") &&
                      (float)Get(bot, "nextFarSimulation") == combatDue,
                    "Camera cut restores distant LOD and hit receiver without an early combat tick", report);

                camera.fieldOfView = 16f;
                Call(director, "WakeRivalsOnCameraChange", Origin, now);
                director.TickDormantRivals(now);
                Check(!mesh.activeSelf && !body.enabled &&
                      (float)Get(bot, "nextFarSimulation") == combatDue,
                    "Scope projection change culls the rival before its next scheduled tick", report);
            }
            finally { Object.DestroyImmediate(root); }
        }

        // A 20m enemy behind the camera must still be targetable and keep
        // its physical AI alive, but submit no mesh or shadow draw. Verify
        // the actual Renderer.forceRenderingOff state and authored overrides.
        private static void VerifyNearRivalRendererCulling(StringBuilder report)
        {
            var root = new GameObject("Temporary rival render-only culling QA");
            PlayableGraph graph = default;
            try
            {
                var botNode = new GameObject("Behind-camera combatant");
                botNode.transform.SetParent(root.transform, false);
                var bot = botNode.AddComponent(BotType);
                var rig = new GameObject("Detailed humanoid visual");
                rig.transform.SetParent(botNode.transform, false);
                var ordinary = new GameObject("Normal skinned part");
                ordinary.transform.SetParent(rig.transform, false);
                var normalRenderer = ordinary.AddComponent<MeshRenderer>();
                var authoredHidden = new GameObject("Intentionally hidden part");
                authoredHidden.transform.SetParent(rig.transform, false);
                var hiddenRenderer = authoredHidden.AddComponent<MeshRenderer>();
                hiddenRenderer.forceRenderingOff = true;
                var animator = rig.AddComponent<Animator>();

                Set(bot, "visualRoot", rig);
                Set(bot, "detailedAnimator", animator);
                Set(bot, "authoredAnimatorEnabled", true);
                Call(bot, "CacheDetailedRenderers");
                Call(bot, "SetDetailedRenderVisibility", false);
                Check(normalRenderer.forceRenderingOff && hiddenRenderer.forceRenderingOff &&
                      !animator.enabled,
                    "near off-camera rival suppresses detailed renderers and fallback Animator", report);
                var body = BotType.GetProperty("HasVisibleBody",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                Check(body != null && (bool)body.GetValue(bot) && ((Behaviour)bot).enabled,
                    "near hidden rival remains a live targetable actor", report);
                graph = PlayableGraph.Create("QA restarted hidden graph");
                var output = AnimationPlayableOutput.Create(graph, "QA rival animator", animator);
                output.SetSourcePlayable(AnimationMixerPlayable.Create(graph, 1));
                graph.Play();
                Set(bot, "graph", graph);
                Set(bot, "hasAnimations", true);
                Call(bot, "SetDetailedRenderVisibility", false);
                Check(normalRenderer.forceRenderingOff && !graph.IsPlaying(),
                    "repeated hidden probe stops a restarted PlayableGraph", report);

                Call(bot, "SetDetailedRenderVisibility", true);
                Check(!normalRenderer.forceRenderingOff &&
                    hiddenRenderer.forceRenderingOff && animator.enabled && graph.IsPlaying(),
                    "camera reentry restores original renderer flags", report);
            }
            finally
            {
                Object.DestroyImmediate(root);
                // Edit-mode fixtures can skip the rival's normal OnDestroy.
                // Release the graph even when an assertion failed before
                // ownership reached the temporary rival.
                if (graph.IsValid()) graph.Destroy();
            }
        }

        // Offscreen opponents use the real health receiver and own ammo
        // logic while both physical colliders stay disabled. This does not
        // claim an Android FPS result or construct a fake gun/rig.
        private static void VerifyVirtualTerrainSeam(StringBuilder report)
        {
            var previous = Field(typeof(AarisOfflineBRDirector), "activeDirector", Static);
            object original = previous.GetValue(null);
            var root = new GameObject("Two adjacent virtual-combat terrain tiles");
            var data = new TerrainData
            {
                heightmapResolution = 33,
                size = new Vector3(50f, 10f, 50f)
            };
            try
            {
                var director = root.AddComponent<AarisOfflineBRDirector>();
                var tiles = new Terrain[2];
                for (int i = 0; i < tiles.Length; i++)
                {
                    var tile = Terrain.CreateTerrainGameObject(data);
                    tile.transform.SetParent(root.transform);
                    tile.transform.position = Origin + Vector3.right * i * data.size.x;
                    tiles[i] = tile.GetComponent<Terrain>();
                }
                Set(director, "terrains", tiles);
                Call(director, "CacheTerrainProbeMetadata");
                var sample = typeof(AarisOfflineBRDirector).GetMethod("TryVirtualGround", Instance);
                for (float offset = 49f; offset <= 51f; offset += .5f)
                {
                    object[] args = { Origin.x + offset, Origin.z + 25f, 0f };
                    Check((bool)sample.Invoke(director, args) &&
                        Mathf.Abs((float)args[2] - Origin.y) < .01f,
                        "Remote bots can cross both sides of the terrain seam at " + offset,
                        report);
                }
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(data);
                previous.SetValue(null, original);
            }
        }

        // Isolated terrain-only QA executable in the disposable native
        // source-compile project. It does not change any shipping scene.
        public static void RunVirtualTerrainCoverQA()
        {
            var report = new StringBuilder("Unity " + Application.unityVersion + "\n");
            try
            {
                VerifyVirtualTerrainShotCover(report);
                report.AppendLine("RESULT=PASS");
            }
            catch (Exception ex)
            {
                report.AppendLine("RESULT=FAIL " + ex);
                throw;
            }
            finally
            {
                Debug.Log(report.ToString());
            }
        }

        private static void VerifyVirtualTerrainShotCover(StringBuilder report)
        {
            var root = new GameObject("Isolated virtual terrain-shot cover QA");
            var data = new TerrainData
            {
                heightmapResolution = 33,
                size = new Vector3(48f, 8f, 48f)
            };
            try
            {
                var tileObject = Terrain.CreateTerrainGameObject(data);
                tileObject.transform.SetParent(root.transform, false);
                tileObject.transform.position = Origin + new Vector3(120f, 0f, 120f);
                var tile = tileObject.GetComponent<Terrain>();
                var terrainCollider = tileObject.GetComponent<TerrainCollider>();

                var director = root.AddComponent<AarisOfflineBRDirector>();
                director.enabled = false;
                Set(director, "terrains", new Terrain[] { tile });
                Call(director, "CacheTerrainProbeMetadata");

                Vector3 from = tileObject.transform.position +
                    new Vector3(24f, 0.08f, 8f);
                Vector3 to = tileObject.transform.position +
                    new Vector3(24f, 0.08f, 40f);
                Check(!(bool)Call(director, "IsVirtualShotBlocked", from, to),
                    "Flat remote terrain allows unobstructed virtual shots", report);

                float[,] heights = new float[33, 33];
                // This thin hill is > eye height, but is inside the original
                // 38m virtual combat range. Sculpt it directly into TerrainData.
                for (int z = 14; z <= 18; z++)
                    for (int x = 0; x < 33; x++)
                        heights[z, x] = .5f;
                data.SetHeights(0, 0, heights);
                terrainCollider.enabled = false;
                Check((bool)Call(director, "IsVirtualShotBlocked", from, to),
                    "Three-metre sampled terrain ridge blocks distant bot damage", report);
                Check((bool)Call(director, "IsVirtualShotBlocked", to, from),
                    "Virtual terrain obstruction works in both firing directions", report);
                Check(!(bool)Call(director, "IsVirtualShotBlocked", 
                    from + Vector3.up * 6f, to + Vector3.up * 6f),
                    "Height clearance allows a genuinely elevated shot", report);
                System.Array.Clear(heights, 0, heights.Length);
                data.SetHeights(0, 0, heights);
                Check(!(bool)Call(director, "IsVirtualShotBlocked", from, to),
                    "Distant virtual shot resumes after terrain ridge removal", report);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(data);
            }
        }

        // Real grounded encounters must work even before the player's
        // first elimination, with the same two-slot cap against the player.
        private static void SetDuelProgress(AarisOfflineBRDirector director, int kills, StringBuilder report)
        {
            Set(director, "spawnedRivals", 100);
            Set(director, "activeRivals", 100 - kills);
            Set(director, "playerEliminations", kills);
            bool allowed = (bool)typeof(AarisOfflineBRDirector).GetProperty("AllowRivalDuel", Instance).GetValue(director);
            Check(allowed == (100 - kills >= 2), "Rival duel policy at player kills=" + kills, report);
        }

        private static void VerifyVirtualCombat(StringBuilder report)
        {
            var root = new GameObject("Temporary remote 100-bot math combat QA");
            try
            {
                var player = new GameObject("Virtual QA player");
                player.transform.SetParent(root.transform, false);
                player.transform.position = Origin;
                var playerHP = Health(player);
                var directorGo = new GameObject("Remote QA director");
                directorGo.transform.SetParent(root.transform, false);
                var director = directorGo.AddComponent<AarisOfflineBRDirector>();
                director.enabled = false;
                Set(director, "player", player.transform);
                Set(director, "playerHealth", playerHP);
                SetDuelProgress(director, 0, report);
                var alpha = new GameObject("Remote Alpha");
                alpha.transform.SetParent(root.transform, false);
                alpha.transform.position = Origin + Vector3.right * 1000f;
                var bravo = new GameObject("Remote Bravo");
                bravo.transform.SetParent(root.transform, false);
                bravo.transform.position = alpha.transform.position + Vector3.forward * 1.6f;
                var alphaBody = Capsule(alpha);
                var bravoBody = Capsule(bravo);
                var alphaHP = Health(alpha);
                var bravoHP = Health(bravo);
                var alphaBot = alpha.AddComponent(BotType);
                var bravoBot = bravo.AddComponent(BotType);
                Set(alphaBot, "owner", director);
                Set(alphaBot, "health", alphaHP);
                Set(alphaBot, "capsule", alphaBody);
                Set(alphaBot, "playerTarget", player.transform);
                Set(alphaBot, "playerTargetHealth", playerHP);
                Set(alphaBot, "target", bravo.transform);
                Set(alphaBot, "targetHealth", bravoHP);
                Set(alphaBot, "nextThink", 100000f);
                Set(alphaBot, "nextAttack", 0f);
                Set(alphaBot, "virtualBody", true);
                Set(bravoBot, "virtualBody", true);
                alphaBody.enabled = false;
                bravoBody.enabled = false;

                // Populate the real streamed-cover grid without running its
                // startup coroutine in this synchronous Edit Mode fixture.
                var wall = new GameObject("Virtual shot cover");
                wall.transform.SetParent(root.transform, false);
                wall.transform.position = alpha.transform.position + new Vector3(0f, 1f, .8f);
                wall.transform.rotation = Quaternion.Euler(0f, 22f, 0f);
                var box = wall.AddComponent<BoxCollider>();
                box.size = new Vector3(3f, 3f, .15f);
                var cover = directorGo.AddComponent<AarisNearbyColliders>();
                Set(cover, "obstacles", new Collider[] { box });
                Set(cover, "worldBounds", new Bounds[1]);
                Set(cover, "localBoxBounds", new Bounds[1]);
                Set(cover, "worldToBox", new Matrix4x4[1]);
                Set(cover, "streamed", new bool[1]);
                Set(cover, "disabledByStreaming", new bool[1]);
                Set(cover, "probeVisited", new int[1]);
                Call(cover, "IndexCollider", 0);
                Set(cover, "indexReady", true);
                Set(director, "nearbyColliders", cover);
                Call(alphaBot, "TickVirtualCombat", 15f, 0.35f, Origin);
                Check(bravoHP.CurrentHealth == 200f && box.enabled &&
                      (float)Get(alphaBot, "virtualCoverUntil") > 15f,
                    "Active authored wall blocks remote damage and prompts flanking", report);
                box.enabled = false;
                ((bool[])Get(cover, "disabledByStreaming"))[0] = true;
                Call(alphaBot, "TickVirtualCombat", 17f, 0.35f, Origin);
                Check(bravoHP.CurrentHealth == 200f && !box.enabled &&
                      (float)Get(alphaBot, "virtualCoverUntil") > 17f,
                    "Streamed-out authored wall blocks remote damage without native physics", report);
                wall.SetActive(false);
                Set(bravoBot, "virtualBody", false);
                for (int i = 0; i < 8; i++)
                    Call(alphaBot, "TickVirtualCombat", 20f + i * 1.5f, 0.35f, Origin);
                Check(bravoHP.CurrentHealth == 200f,
                    "Remote math cannot damage a full-physics rival", report);

                Set(bravoBot, "virtualBody", true);
                for (int i = 0; i < 8 && bravoHP.CurrentHealth == 200f; i++)
                    Call(alphaBot, "TickVirtualCombat", 35f + i * 1.5f, 0.35f, Origin);
                Check(bravoHP.CurrentHealth < 200f && !alphaBody.enabled && !bravoBody.enabled,
                    "Off-camera rivals one kilometre away fight without PhysX receivers", report);
                alpha.transform.position = Origin + Vector3.right * 300f;
                bravo.transform.position = alpha.transform.position + Vector3.forward * 1.6f;

                Set(bravoBot, "lastCameraRelevant", true);
                var lod = new GameObject("On-camera distant LOD");
                lod.transform.SetParent(bravo.transform, false);
                Set(bravoBot, "farVisualRoot", lod);
                int remoteDeaths = 0;
                GameObject lastAttacker = null;
                bravoHP.Died += _ => remoteDeaths++;
                bravoHP.Damaged += (_, loss, attacker) =>
                {
                    if (loss > 0f) lastAttacker = attacker;
                };
                // This synchronous fixture owns a synthetic combat clock;
                // Time.time/MatchElapsed do not advance. Early-match remote
                // pacing therefore remains fully active. Step to the actual
                // nextAttack deadline so 110 attempts still mean up to 110
                // scheduled attacks rather than repeatedly polling cooldown.
                const float remoteStart = 60f, remoteTimeout = 300f;
                float remoteNow = remoteStart;
                int scheduledAttempts = 0;
                for (; scheduledAttempts < 110 && !bravoHP.IsDead; scheduledAttempts++)
                {
                    Call(alphaBot, "TickVirtualCombat", remoteNow, 0.35f, Origin);
                    if (bravoHP.IsDead) break;
                    float nextAttack = (float)Get(alphaBot, "nextAttack");
                    if (float.IsNaN(nextAttack) || float.IsInfinity(nextAttack))
                        throw new InvalidOperationException("Remote combat produced a nonfinite scheduled attack deadline");
                    remoteNow = Mathf.Max(remoteNow + 1.5f, nextAttack + .001f);
                    if (remoteNow - remoteStart > remoteTimeout)
                        throw new InvalidOperationException("Remote combat exceeded the bounded 300-second synthetic fixture window");
                }
                report.AppendLine("REMOTE_COMBAT_FIXTURE_CLOCK=synthetic nextAttack deadlines; early-match pacing retained; elapsed=" +
                    (remoteNow - remoteStart).ToString("F3", System.Globalization.CultureInfo.InvariantCulture) +
                    "s; attempt_limit=110; timeout=300s");
                Check(bravoHP.IsDead && remoteDeaths == 1,
                    "Remote virtual combat eliminates actual rival exactly once", report);
                Check(lastAttacker == alpha,
                    "On-camera distant LOD can be defeated and retains actual rival attacker identity", report);
                Check(!alphaBody.enabled && !bravoBody.enabled,
                    "Both remote combatants fought without physical capsules", report);
                Check(playerHP.CurrentHealth == 200f,
                    "Virtual rival combat never damages distant player", report);
                // No terrain exists under the remote synthetic fixture. A
                // wandering logical rival must not teleport across voids.
                Set(alphaBot, "target", null);
                Set(alphaBot, "targetHealth", null);
                Vector3 beforeVoid = alpha.transform.position;
                Call(alphaBot, "TickVirtualCombat", 500f, 0.35f, Origin);
                Check((alpha.transform.position - beforeVoid).sqrMagnitude < 0.0001f,
                    "Remote rival refuses movement across missing terrain", report);
            }
            finally { Object.DestroyImmediate(root); }
        }

        // Actual PhysX cover validation of the shared bot/player pickup ray.
        private static void VerifyBotLootCover(StringBuilder report)
        {
            var root = new GameObject("Temporary bot ground-loot LOS audit");
            try
            {
                var actor = new GameObject("Looter with own collision");
                actor.transform.SetParent(root.transform, false);
                actor.transform.position = Origin + new Vector3(300f, 0f, 300f);
                QueryBody(actor);
                var world = root.AddComponent<AarisWeaponLootWorld>();
                Vector3 pickup = actor.transform.position + Vector3.forward * 1.8f;
                Physics.SyncTransforms();
                Check((bool)Call(world, "HasClearPickupPath", actor.transform, pickup),
                    "Bot can reach unobstructed nearby ground weapon", report);

                // The same path is used by the local player. A ray from a
                // fixed standing eye could peek above this low wall while
                // the actual crouched/prone capsule cannot. Prove it against
                // real PhysX at five successive stance heights.
                var capsule = Capsule(actor);
                var lowWall = new GameObject("Low cover for stance pickup audit");
                lowWall.transform.SetParent(root.transform, false);
                lowWall.transform.position = actor.transform.position +
                    new Vector3(0f, .26f, .9f);
                lowWall.AddComponent<BoxCollider>().size =
                    new Vector3(1f, .52f, .12f);
                float[] heights = {1.8f, 1.2f, .5f, 1.8f, .5f};
                for (int i = 0; i < heights.Length; i++)
                {
                    capsule.height = heights[i];
                    capsule.center = Vector3.up * heights[i] * .5f;
                    Physics.SyncTransforms();
                    bool clear = (bool)Call(world, "HasClearPickupPath",
                        actor.transform, pickup);
                    Check(clear == (heights[i] > 1.6f),
                        "Ground gun pickup obeys standing/crouch/prone cover " +
                        heights[i] + " case=" + i, report);
                }
                Object.DestroyImmediate(lowWall);
                Physics.SyncTransforms();

                var wall = new GameObject("Physical wall between bot and gun");
                wall.transform.SetParent(root.transform, false);
                wall.transform.position = actor.transform.position +
                    new Vector3(0f, 0.85f, 0.9f);
                wall.AddComponent<BoxCollider>().size = new Vector3(1f, 2f, .15f);
                Physics.SyncTransforms();
                Check(!(bool)Call(world, "HasClearPickupPath", actor.transform, pickup),
                    "Bot cannot loot through solid wall", report);
                Object.DestroyImmediate(wall);
                Physics.SyncTransforms();
                Check((bool)Call(world, "HasClearPickupPath", actor.transform, pickup),
                    "Bot can reacquire ground weapon after cover clears", report);
            }
            finally { Object.DestroyImmediate(root); }
        }

        private static void VerifyDamage(StringBuilder report)
        {
            var root = new GameObject("Temporary two-way damage audit");
            try
            {
                var player = new GameObject("Player");
                var bot = new GameObject("Bot");
                player.transform.SetParent(root.transform, false);
                bot.transform.SetParent(root.transform, false);
                player.transform.position = Origin + new Vector3(0f, 0f, 3f);
                bot.transform.position = Origin;
                var pBody = Capsule(player);
                var bBody = Capsule(bot);
                var pHp = Health(player);
                var bHp = Health(bot);
                int playerHits = 0, botHits = 0;
                pHp.Damaged += (receiver, loss, source) => { if (loss > 0f && source == bot) playerHits++; };
                bHp.Damaged += (receiver, loss, source) => { if (loss > 0f && source == player) botHits++; };
                var route = typeof(AarisEquippedGun).GetMethod("ApplyDamage", Static, null,
                    new[] { typeof(Collider), typeof(float), typeof(GameObject),
                        typeof(Vector3?), typeof(float) }, null);
                Check(route != null, "Shared authoritative collider damage route", report);
                Check(pHp.CurrentHealth == 200f && bHp.CurrentHealth == 200f,
                    "Both actors start with 200 HP", report);
                Physics.SyncTransforms();
                route.Invoke(null, new object[] { bBody, 20f, player,
                    (Vector3?)(Origin + Vector3.up * .6f), 1.75f });
                route.Invoke(null, new object[] { pBody, 20f, bot,
                    (Vector3?)(player.transform.position + Vector3.up * .6f), 1.75f });
                Check(Mathf.Abs(pHp.CurrentHealth - 180f) < .01f &&
                    Mathf.Abs(bHp.CurrentHealth - 180f) < .01f &&
                    playerHits == 1 && botHits == 1,
                    "Player-to-bot and bot-to-player real hit events", report);
                route.Invoke(null, new object[] { bBody, 20f, player,
                    (Vector3?)(Origin + Vector3.up * 1.65f), 1.75f });
                Check(Mathf.Abs(bHp.CurrentHealth - 145f) < .01f && botHits == 2,
                    "Headshot applies 1.75x and notifies victim", report);
            }
            finally { Object.DestroyImmediate(root); }
        }

        private static void VerifyDestructibleHitConfirmation(StringBuilder report)
        {
            var root = new GameObject("Destructible hit feedback audit");
            try
            {
                var shooter = new GameObject("Shooter");
                shooter.transform.SetParent(root.transform, false);
                var wall = new GameObject("Gloo Wall");
                wall.transform.SetParent(root.transform, false);
                var wallCollider = wall.AddComponent<BoxCollider>();
                var wallHealth = wall.AddComponent<AarisGlooWallHealth>();
                var hit = typeof(AarisEquippedGun).GetMethod("ApplyDamage", Static,
                    null, new[] { typeof(Collider), typeof(float), typeof(GameObject) }, null);
                Check(hit != null && hit.ReturnType == typeof(bool),
                    "Authoritative hit result", report);
                Check(!(bool)hit.Invoke(null, new object[] { wallCollider, 10f, shooter }),
                    "Uninitialized Gloo Wall cannot confirm damage", report);
                wallHealth.Initialize(60f, 50f);
                Check((bool)hit.Invoke(null, new object[] { wallCollider, 20f, shooter }) &&
                    Mathf.Abs(wallHealth.CurrentHealth - 40f) < .01f,
                    "Gloo Wall real HP loss confirms hit", report);
                Set(wallHealth, "health", 0f);
                Check(!(bool)hit.Invoke(null, new object[] { wallCollider, 20f, shooter }),
                    "Depleted Gloo Wall rejects duplicate hit marker", report);
                var panel = new GameObject("Window");
                panel.transform.SetParent(root.transform, false);
                var panelCollider = panel.AddComponent<BoxCollider>();
                var panelHealth = panel.AddComponent<AarisBreakablePanel>();
                Check(!(bool)hit.Invoke(null, new object[] { panelCollider, 10f, shooter }),
                    "Unconfigured panel rejects phantom damage", report);
                panelHealth.Configure(panel.transform, panelCollider, null,
                    false, 45f, root.transform);
                Check((bool)hit.Invoke(null, new object[] { panelCollider, 20f, shooter }) &&
                    Mathf.Abs(panelHealth.CurrentHealth - 25f) < .01f,
                    "Configured breakable panel reports real HP loss", report);
                Set(panelHealth, "destroyed", true);
                Check(!(bool)hit.Invoke(null, new object[] { panelCollider, 10f, shooter }),
                    "Broken panel rejects duplicate hit marker", report);
            }
            finally { Object.DestroyImmediate(root); }
        }

        private static void VerifyBots(StringBuilder report, FieldInfo active)
        {
            var root = new GameObject("Temporary 100-bot encounter audit");
            try
            {
                var player = new GameObject("Player target");
                player.transform.SetParent(root.transform, false);
                player.transform.position = Origin;
                var pBody = Capsule(player);
                QueryBody(player);
                var pHp = Health(player);
                var end = player.AddComponent<AarisOfflineMatchEnd>();
                var directorObj = new GameObject("Director");
                directorObj.transform.SetParent(root.transform, false);
                var director = directorObj.AddComponent<AarisOfflineBRDirector>();
                Set(director, "player", player.transform);
                Set(director, "playerHealth", pHp);
                Set(director, "matchEnd", end);
                Set(director, "started", true);
                var roster = (Array)Get(director, "rivals");
                Check(roster.Length == 100, "Exactly 100 rival roster slots", report);
                SetDuelProgress(director, 0, report);
                var bots = new Component[100];
                var health = new AarisOfflineHealth[100];
                Vector3[] nearby = { new Vector3(6f, 0f, 0f),
                    new Vector3(0f, 0f, 7f), new Vector3(-8f, 0f, 0f) };
                for (int i = 0; i < 100; i++)
                {
                    var go = new GameObject("QA rival " + i);
                    go.transform.SetParent(root.transform, false);
                    Vector3 offset;
                    if (i < nearby.Length) offset = nearby[i];
                    else
                    {
                        float angle = (i - nearby.Length) * (Mathf.PI * 2f / 97f);
                        float radius = 500f + (i % 9) * 24f;
                        offset = new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * radius;
                    }
                    go.transform.position = Origin + offset;
                    go.transform.rotation = Quaternion.LookRotation(-offset.normalized);
                    Capsule(go);
                    QueryBody(go);
                    health[i] = Health(go);
                    bots[i] = go.AddComponent(BotType);
                    // The first real discharge wakes nearby bots through the
                    // spatial index. Supply the same owner and slot as Initialize.
                    Set(bots[i], "owner", director);
                    Set(bots[i], "spatialSlot", i);
                    Set(bots[i], "health", health[i]);
                    Set(bots[i], "playerTarget", player.transform);
                    Set(bots[i], "playerTargetHealth", pHp);
                    Set(bots[i], "playerTargetCapsule", pBody);
                    var visual = new GameObject("Visible body signal");
                    visual.transform.SetParent(go.transform, false);
                    Set(bots[i], "visualRoot", visual);
                    roster.SetValue(bots[i], i);
                }
                active.SetValue(null, director);
                Physics.SyncTransforms();
                // The production selection advances only once per actual frame.
                // In edit-mode test explicitly emulate nine successive frames.
                for (int frame = 0; frame < 9; frame++)
                {
                    Set(director, "attackerScanFrame", -1);
                    Call(director, "RefreshPlayerAttackers");
                }
                for (int i = 0; i < 3; i++)
                {
                    object[] ray = { player.transform, default(RaycastHit) };
                    bool los = (bool)Call(bots[i], "TryGetSightHit", ray);
                    bool selected = (bool)Call(bots[i], "HasPlayerSightForSelection");
                    report.AppendLine("DEBUG bot=" + i + " visible=" +
                        ((GameObject)Get(bots[i], "visualRoot")).activeInHierarchy +
                        " los=" + los + " selected=" + selected +
                        " hit=" + (((RaycastHit)ray[1]).collider != null ?
                            ((RaycastHit)ray[1]).collider.name : "null"));
                }
                report.AppendLine("DEBUG cursor=" + Get(director, "attackerScanCursor") +
                    " nearest=" + Get(director, "attackerScanFirst") +
                    " second=" + Get(director, "attackerScanSecond"));
                var first = Get(director, "attackerOne");
                var second = Get(director, "attackerTwo");
                Check(first != null && second != null && first != second,
                    "Two distinct nearby player attackers selected", report);
                int permissions = 0;
                for (int i = 0; i < 100; i++)
                    if ((bool)Call(director, "MayAttackPlayer", bots[i])) permissions++;
                Check(permissions == 2, "100 rivals allow exactly two player attackers", report);
                Check(!(bool)Call(director, "MayAttackPlayer", bots[50]),
                    "Far rival cannot swarm player", report);
                var firstVisible = (GameObject)Get(first, "visualRoot");
                firstVisible.SetActive(false);
                Check(!(bool)Call(director, "MayAttackPlayer", first),
                    "Invisible rival loses attack permission immediately", report);
                firstVisible.SetActive(true);

                var muzzle = BotType.GetMethod("MuzzlePathClear", Instance);
                Check(muzzle != null, "Bot close-muzzle guard present", report);
                Check((bool)muzzle.Invoke(bots[1], new object[] { player.transform }),
                    "Bot muzzle clear in open terrain", report);
                // More than the 20-slot small ray buffer can be filled entirely
                // by harmless colliders owned by this shooter. Full does not
                // mean physically blocked: retry with the retained larger buffer.
                var denseSelf = new GameObject("Dense shooter-owned muzzle fragments");
                denseSelf.transform.SetParent(bots[1].transform, false);
                for (int fragmentIndex = 0; fragmentIndex < 25; fragmentIndex++)
                {
                    var fragment = new GameObject("Shooter-owned attachment");
                    fragment.transform.SetParent(denseSelf.transform, false);
                    fragment.transform.localPosition = new Vector3(
                        0f, 1.28f, 0.04f + fragmentIndex * .017f);
                    fragment.AddComponent<BoxCollider>().size =
                        new Vector3(.05f, .05f, .006f);
                }
                Physics.SyncTransforms();
                Check((bool)muzzle.Invoke(bots[1], new object[] { player.transform }),
                    "Dense own colliders do not fake a blocked bot muzzle", report);
                var denseCover = new GameObject("Real blocker among owned muzzle hits");
                denseCover.transform.SetParent(root.transform, false);
                denseCover.transform.position = bots[1].transform.position +
                    bots[1].transform.forward * .37f + Vector3.up * 1.28f;
                denseCover.AddComponent<BoxCollider>().size =
                    new Vector3(.1f, .1f, .02f);
                Physics.SyncTransforms();
                Check(!(bool)muzzle.Invoke(bots[1], new object[] { player.transform }),
                    "Dense own hits cannot hide a real short-muzzle wall", report);
                Object.DestroyImmediate(denseCover);
                Physics.SyncTransforms();
                Check((bool)muzzle.Invoke(bots[1], new object[] { player.transform }),
                    "Dense muzzle clears again after solid cover removal", report);
                Object.DestroyImmediate(denseSelf);
                Physics.SyncTransforms();
                var cover = new GameObject("Bot muzzle obstruction");
                cover.transform.SetParent(root.transform, false);
                cover.transform.position = Origin + new Vector3(0f, 1.28f, 6.77f);
                cover.AddComponent<BoxCollider>().size = new Vector3(.8f, 1f, .08f);
                Physics.SyncTransforms();
                Check(!(bool)muzzle.Invoke(bots[1], new object[] { player.transform }),
                    "Bot shot blocked by close solid muzzle cover", report);
                Check(!(bool)Call(bots[1], "HasSightTo", player.transform),
                    "Close wall now blocks bot tactical LOS before attack", report);
                Check(!(bool)Call(bots[1], "HasPlayerSightForSelection"),
                    "Covered rival cannot claim one of two attack slots", report);
                // Re-run the actual staged selector while the nearest rival
                // remains behind a 48cm muzzle-origin blind spot. The other
                // two visible rivals must replace the blocked contender.
                Set(director, "nextAttackerSelection", -1f);
                Set(director, "attackerScanCursor", -1);
                for (int frame = 0; frame < 9; frame++)
                {
                    Set(director, "attackerScanFrame", -1);
                    Call(director, "RefreshPlayerAttackers");
                }
                Check(!(bool)Call(director, "MayAttackPlayer", bots[1]) &&
                    (bool)Call(director, "MayAttackPlayer", bots[0]) &&
                    (bool)Call(director, "MayAttackPlayer", bots[2]),
                    "100-bot scheduler replaces thin-wall blocked attacker", report);
                Object.DestroyImmediate(cover);
                Physics.SyncTransforms();
                Check((bool)Call(bots[1], "HasPlayerSightForSelection"),
                    "Bot may reacquire attacker slot after wall removal", report);

                var cameraObj = new GameObject("QA scope camera");
                cameraObj.transform.SetParent(player.transform, false);
                var camera = cameraObj.AddComponent<Camera>();
                camera.enabled = false;
                camera.transform.position = Origin + Vector3.up * 1.35f;
                camera.transform.LookAt(bots[1].transform.position + Vector3.up * 1.12f);
                var acquire = typeof(AarisOfflineBRDirector).GetMethod(
                    "TryAcquireAimTarget", Static);
                Check(acquire != null, "HUD and gun shared Red-Lock query present", report);
                object[] args = { camera, player.transform, 50f, 2.3f, Vector3.zero };
                Check((bool)acquire.Invoke(null, args),
                    "Red-Lock finds physical visible rival in range", report);
                var directQuery = typeof(AarisOfflineBRDirector).GetMethod("TryDirectAimLock", Static);
                object[] directArgs = { new Ray(camera.transform.position, camera.transform.forward),
                    player.transform, 50f, null };
                Check((bool)directQuery.Invoke(null, directArgs) && (Component)directArgs[3] == bots[1],
                    "Between scans a direct crossing immediately finds the same rival", report);
                float hipCone = (float)typeof(AarisEquippedGun).GetMethod("AimAssistCone", Static)
                    .Invoke(null, new object[] { 0 });
                Vector3 bodyDirection = camera.transform.forward;
                camera.transform.Rotate(0f, 4.5f, 0f, Space.World);
                object[] hipArgs = { camera, player.transform, 50f, hipCone, Vector3.zero };
                Check((bool)acquire.Invoke(null, hipArgs) &&
                    Vector3.Dot(bodyDirection, (Vector3)hipArgs[4]) > .99999f,
                    "A thumb drag 4.5 degrees off the exposed body gets hip assist", report);
                camera.transform.Rotate(0f, 2f, 0f, Space.World);
                Check(!(bool)acquire.Invoke(null, hipArgs), "A wider swipe releases hip assist", report);
                camera.transform.LookAt(bots[1].transform.position + Vector3.up * 1.57f);
                Physics.SyncTransforms();
                Check((bool)acquire.Invoke(null, args) &&
                    Vector3.Dot(camera.transform.forward, (Vector3)args[4]) > .99999f,
                    "Red-Lock keeps an intentional head-height aim direction", report);
                camera.transform.LookAt(bots[1].transform.position + Vector3.up * 1.12f);
                var sightWall = new GameObject("QA LOS wall");
                sightWall.transform.SetParent(root.transform, false);
                sightWall.transform.position = Origin + new Vector3(0f, 1.25f, 3f);
                sightWall.AddComponent<BoxCollider>().size = new Vector3(1f, 2f, .15f);
                Physics.SyncTransforms();
                Check(!(bool)acquire.Invoke(null, args),
                    "Red-Lock turns off behind solid wall", report);
                Check(!(bool)directQuery.Invoke(null, directArgs) && directArgs[3] == null,
                    "The immediate centre check rejects cover and clears its previous rival", report);
                Object.DestroyImmediate(sightWall);
                Physics.SyncTransforms();
                // Regression: at contact range the actual rival capsule may
                // enter the first 24 cm of the player's muzzle corridor.
                // This is an enemy impact, not cover; Red-Lock must not
                // silently turn white while the gun can still damage it.
                Vector3 savedNearPosition = bots[1].transform.position;
                bots[1].transform.position = Origin + Vector3.forward * .65f;
                camera.transform.LookAt(bots[1].transform.position + Vector3.up * 1.12f);
                Physics.SyncTransforms();
                Check((bool)acquire.Invoke(null, args),
                    "Point-blank visible rival retains Red-Lock", report);
                bots[1].transform.position = savedNearPosition;
                camera.transform.LookAt(bots[1].transform.position + Vector3.up * 1.12f);
                Physics.SyncTransforms();

                var gunObj = new GameObject("QA equipped gun");
                gunObj.transform.SetParent(player.transform, false);
                var gun = gunObj.AddComponent<AarisEquippedGun>();
                var spec = new AarisWeaponSpec { id = "qa", category = "AR",
                    magazineSize = 30, reserveAmmo = 60, rpm = 600, damage = 20f,
                    rangeMetres = 50f, pellets = 1, spreadDegrees = 0f,
                    recoilPitchDegrees = 0f, reloadSeconds = 1f, scopePower = 2 };
                Set(gun, "spec", spec);
                Set(gun, "magazine", 30);
                Check(gun.TryFire(camera, player) && gun.Magazine == 29 &&
                    health[1].CurrentHealth < 200f,
                    "Real 2x Red-Lock shot consumes ammo and damages bot", report);
                // A hip camera can look through the back of a rival while
                // that rival is still behind the player. Exercise both the
                // assisted and unassisted shot against real receivers.
                Vector3 savedPlayerPosition = player.transform.position;
                Vector3 savedView = camera.transform.position;
                Quaternion savedRotation = camera.transform.rotation;
                Vector3 isolated = Origin + new Vector3(-180f, 0f, -180f);
                player.transform.position = isolated;
                bots[1].transform.position = isolated + new Vector3(.55f, 0f, -1.5f);
                camera.transform.SetPositionAndRotation(isolated + new Vector3(.55f, 1.12f, -4.2f),
                    Quaternion.identity);
                Physics.SyncTransforms();
                float rearHealth = health[1].CurrentHealth;
                directArgs[0] = new Ray(camera.transform.position, camera.transform.forward);
                Check(!(bool)directQuery.Invoke(null, directArgs) && !(bool)acquire.Invoke(null, hipArgs),
                    "Camera-to-back overlap cannot turn the sight red", report);
                Set(gun, "nextFire", 0f);
                Check(gun.TryFire(camera, player) && gun.Magazine == 28 && health[1].CurrentHealth == rearHealth,
                    "Camera-only rear overlap spends one round without shooting backwards", report);
                Quaternion savedFacing = player.transform.rotation;
                // This fixture parents its camera to the capsule. Keep the
                // new world-space sight direction while turning only the hips.
                Vector3 flickEye = camera.transform.position;
                Quaternion flickLook = camera.transform.rotation;
                player.transform.forward = Vector3.back;
                camera.transform.SetPositionAndRotation(flickEye, flickLook);
                bots[1].transform.position = isolated + Vector3.back * .46f;
                Physics.SyncTransforms();
                var rearRay = new Ray(isolated + Vector3.up * 1.3f, player.transform.forward);
                Check(Vector3.Dot(camera.transform.forward, rearRay.direction) < -.99f &&
                    bots[1].GetComponent<CharacterController>().Raycast(rearRay, out _, .24f),
                    "Rear contact is physically inside the old muzzle path and opposite the sight", report);
                Set(gun, "nextFire", 0f);
                Check(gun.TryFire(camera, player) && gun.Magazine == 27 && health[1].CurrentHealth == rearHealth,
                    "A flick cannot damage the rear contact while the hips finish turning", report);
                player.transform.rotation = savedFacing;
                camera.transform.SetPositionAndRotation(flickEye, flickLook);
                bots[1].transform.position = isolated + new Vector3(3.15f, 0f, 38f);
                Physics.SyncTransforms();
                Check(!(bool)acquire.Invoke(null, hipArgs),
                    "Distant rival inside five degrees but metres off-axis gets no snap", report);
                bots[1].transform.position = isolated + new Vector3(1.55f, 0f, 38f);
                Physics.SyncTransforms();
                Check((bool)acquire.Invoke(null, hipArgs),
                    "Distant correction still helps a near miss", report);
                player.transform.position = savedPlayerPosition;
                camera.transform.SetPositionAndRotation(savedView, savedRotation);
                bots[1].transform.position = savedNearPosition;
                Physics.SyncTransforms();
                // Real 100-roster bot-versus-bot combat regression. The
                // closest opponent is hidden by a wall, while another
                // opponent a little farther away is genuinely visible.
                // Use existing rivals and their actual PhysX colliders.
                var hunter = bots[30];
                var blockedRival = bots[31];
                var visibleRival = bots[32];
                Vector3 arena = Origin + new Vector3(100f, 0f, 100f);
                hunter.transform.SetPositionAndRotation(arena, Quaternion.identity);
                blockedRival.transform.position = arena + Vector3.forward * 9f;
                visibleRival.transform.position = arena + Vector3.right * 14f;
                // Register every authored slot before the QA manually moves
                // actors; otherwise the partial index could mask regressions.
                Call(director, "BootstrapRivalSpatialIndex");
                // QA teleports directly; production movement keeps these
                // three spatial entries synchronized after every move.
                for (int slot = 30; slot <= 32; slot++)
                    Call(director, "TrackRivalPosition", slot, bots[slot],
                        bots[slot].transform.position);
                Physics.SyncTransforms();
                object[] nearestArgs = { hunter, null, null };
                Check((bool)Call(director, "FindRivalOpponent", nearestArgs) &&
                    (Transform)nearestArgs[1] == blockedRival.transform,
                    "Nearest rival is initially selected by distance", report);
                var rivalCover = new GameObject("QA bot-versus-bot occlusion wall");
                rivalCover.transform.SetParent(root.transform, false);
                rivalCover.transform.position = arena +
                    new Vector3(0f, 1.20f, 4.5f);
                rivalCover.AddComponent<BoxCollider>().size =
                    new Vector3(2.0f, 2.3f, .25f);
                Physics.SyncTransforms();
                Check(!(bool)Call(hunter, "HasSightToRival", blockedRival.transform),
                    "Nearest bot is physically obscured by real cover", report);
                Check((bool)Call(hunter, "HasSightToRival", visibleRival.transform),
                    "Alternate bot has unobstructed physical LOS", report);
                object[] fallback = { hunter, blockedRival.transform, null, null };
                Check((bool)Call(director, "TryFindVisibleRivalAlternative", fallback) &&
                    (Transform)fallback[2] == visibleRival.transform &&
                    (AarisOfflineHealth)fallback[3] == health[32],
                    "Cover-aware rival hunting chooses the visible second target", report);
                // Verify the actual rival Update decision, not only a direct
                // helper call: the hunter must acquire the second opponent
                // and flag real physical sight in the same think tick.
                SetDuelProgress(director, 15, report);
                Set(hunter, "capsule", hunter.GetComponent<CharacterController>());
                Set(hunter, "nextVisualCheck", float.MaxValue);
                Set(hunter, "staggeredVisualDelay", float.MaxValue);
                Set(hunter, "nextLootAt", float.MaxValue);
                Set(hunter, "nextThink", -1f);
                // At 140m an offscreen fighter is intentionally math-only.
                // Face the real gameplay camera at this hunter to exercise
                // its physical LOS and cover-selection path explicitly.
                camera.transform.LookAt(hunter.transform.position + Vector3.up * .95f);
                camera.enabled = true;
                Set(director, "cachedRivalCamera", camera);
                Set(hunter, "nextCameraProbe", -1f);
                Call(hunter, "Update");
                Check((Transform)Get(hunter, "target") == visibleRival.transform &&
                    (bool)Get(hunter, "canSee"),
                    "Live bot think chooses and sees wall-clear rival", report);
                SetDuelProgress(director, 0, report);
                Object.DestroyImmediate(rivalCover);
                Physics.SyncTransforms();
                Check((bool)Call(hunter, "HasSightToRival", blockedRival.transform),
                    "Nearest rival is visible again after cover removal", report);
                // A previously selected shooter must lose permission as soon
                // as its authoritative HP reaches zero. A new full roster
                // scan may refill the slot, but no intermediate scan slice
                // may ever authorize a third simultaneous player attacker.
                var eliminatedAttacker = Get(director, "attackerOne") as Component;
                int eliminatedIndex = Array.IndexOf(bots, eliminatedAttacker);
                Check(eliminatedIndex >= 0,
                    "Selected attacker still belongs to 100-rival roster", report);
                health[eliminatedIndex].ApplyDamage(250f, player);
                Check(health[eliminatedIndex].IsDead &&
                    !(bool)Call(director, "MayAttackPlayer", eliminatedAttacker),
                    "Eliminated bot immediately loses player attack permission", report);
                // The lightweight QA rivals do not run Initialize, so publish
                // the same authoritative post-fatal notification explicitly.
                // Verify player-only speech/banner/count and ensure a remote
                // rival kill cannot steal or increment that confirmation.
                Call(director, "CreateStatus");
                Call(director, "ReportRivalElimination", player,
                    eliminatedAttacker.gameObject);
                var killBanner = Get(director, "playerKillBanner") as GameObject;
                var killAnnouncement = Get(director, "playerKillAnnouncement") as Text;
                var killCount = Get(director, "playerKillCountLabel") as Text;
                Check((int)Get(director, "playerEliminations") == 1 &&
                    killBanner != null && killBanner.activeSelf &&
                    killAnnouncement != null && killAnnouncement.text == "FIRST KILL" &&
                    killCount != null && killCount.text == "KILLS  1" &&
                    killBanner.transform.Find("Kill symbol") != null,
                    "First player elimination shows spoken kill-symbol confirmation", report);
                Check(Resources.Load<AudioClip>("SFX/first_kill") != null &&
                    Resources.Load<AudioClip>("SFX/one_more_kill") != null,
                    "Both packaged player kill announcement clips load", report);
                Call(director, "ReportRivalElimination", bots[30].gameObject,
                    bots[31].gameObject);
                Check((int)Get(director, "playerEliminations") == 1,
                    "Bot-versus-bot elimination does not announce a player kill", report);
                health[50].ApplyDamage(250f, player);
                Call(director, "ReportRivalElimination", player, bots[50].gameObject);
                Check((int)Get(director, "playerEliminations") == 2 &&
                    killAnnouncement.text == "ONE MORE KILL" &&
                    killCount.text == "KILLS  2",
                    "Later player elimination announces one more kill", report);
                Set(director, "nextAttackerSelection", -1f);
                Set(director, "attackerScanCursor", -1);
                int maximumConcurrent = 0;
                int finalConcurrent = 0;
                for (int frame = 0; frame < 9; frame++)
                {
                    Set(director, "attackerScanFrame", -1);
                    Call(director, "RefreshPlayerAttackers");
                    int concurrent = 0;
                    for (int i = 0; i < bots.Length; i++)
                        if ((bool)Call(director, "MayAttackPlayer", bots[i]))
                            concurrent++;
                    maximumConcurrent = Mathf.Max(maximumConcurrent, concurrent);
                    finalConcurrent = concurrent;
                }
                Check(maximumConcurrent <= 2 && finalConcurrent == 2 &&
                    !(bool)Call(director, "MayAttackPlayer", eliminatedAttacker),
                    "Death replacement remains capped at two through every scan slice", report);
                // Six nearby candidates: nearest hidden by a solid house, four
                // other blocked rivals, and one actually clear side opponent.
                // This was invisible to the old three-alternative fallback.
                Vector3 crowd = Origin + new Vector3(160f, 0f, 160f);
                var crowdHunter = bots[40];
                crowdHunter.transform.SetPositionAndRotation(crowd, Quaternion.identity);
                for (int i = 0; i < 5; i++)
                    bots[41 + i].transform.position = crowd +
                        new Vector3((i - 2) * .5f, 0f, 9f + i);
                bots[46].transform.position = crowd + new Vector3(8f, 0f, 20f);
                for (int slot = 40; slot <= 46; slot++)
                    Call(director, "TrackRivalPosition", slot, bots[slot],
                        bots[slot].transform.position);
                var crowdWall = new GameObject("QA dense rival cover");
                crowdWall.transform.SetParent(root.transform, false);
                crowdWall.transform.position = crowd + new Vector3(0f, 1.2f, 4.5f);
                crowdWall.AddComponent<BoxCollider>().size = new Vector3(3f, 2.3f, .25f);
                Physics.SyncTransforms();
                Check((bool)Call(crowdHunter, "HasSightToRival", bots[46].transform),
                    "Distant flank rival has physically clear LOS", report);
                object[] crowdedAlternative = { crowdHunter, bots[41].transform, null, null };
                Check((bool)Call(director, "TryFindVisibleRivalAlternative", crowdedAlternative) &&
                    (Transform)crowdedAlternative[2] == bots[46].transform,
                    "Six-slot fallback finds open rival past four blocked targets", report);
                Object.DestroyImmediate(crowdWall);
                Physics.SyncTransforms();
                // The hash insertion order is opposite to roster order,
                // so deterministic tie-breaking must be explicit.
                bots[47].transform.position = crowd + new Vector3(12f, 0f, 0f);
                bots[48].transform.position = crowd + new Vector3(-12f, 0f, 0f);
                for (int slot = 47; slot <= 48; slot++)
                    Call(director, "TrackRivalPosition", slot, bots[slot],
                        bots[slot].transform.position);
                Physics.SyncTransforms();
                // Restore the crowd fixture before testing ties: its other
                // opponents would otherwise legitimately rank closer.
                for (int slot = 41; slot <= 46; slot++)
                {
                    bots[slot].transform.position = Origin +
                        new Vector3(900f + slot * 3f, 0f, 900f);
                    Call(director, "TrackRivalPosition", slot, bots[slot],
                        bots[slot].transform.position);
                }
                Physics.SyncTransforms();
                object[] equalDistance = { crowdHunter, null, null, null };
                Check((bool)Call(director, "TryFindVisibleRivalAlternative", equalDistance) &&
                    (Transform)equalDistance[2] == bots[47].transform,
                    "Spatial fallback preserves roster-index tie ordering", report);
                // Three centered scope targets behind thin solid cover may
                // eclipse a less-centered but physically hittable fourth.
                Quaternion oldCameraRotation = camera.transform.rotation;
                for (int i = 0; i < 3; i++)
                    bots[60 + i].transform.position =
                        Origin + new Vector3((i - 1) * .05f, 0f, 15f + i);
                bots[63].transform.position = Origin + new Vector3(1.3f, 0f, 25f);
                camera.transform.position = Origin + Vector3.up * 1.35f;
                camera.transform.LookAt(Origin + Vector3.up * 1.12f +
                    Vector3.forward * 20f);
                var thinWall = new GameObject("QA narrow center-cover wall");
                thinWall.transform.SetParent(root.transform, false);
                thinWall.transform.position = Origin + new Vector3(0f, 1.25f, 6f);
                thinWall.AddComponent<BoxCollider>().size = new Vector3(.35f, 2.2f, .1f);
                Physics.SyncTransforms();
                object[] crowdedAim = { camera, player.transform, 40f, 3.7f, Vector3.zero };
                bool focused = (bool)acquire.Invoke(null, crowdedAim);
                Vector3 expectedAim = (bots[63].transform.position + Vector3.up * 1.12f -
                    camera.transform.position).normalized;
                Check(focused && Vector3.Dot((Vector3)crowdedAim[4], expectedAim) > .9999f,
                    "Red-Lock finds fourth open body after three centered hidden rivals", report);
                Object.DestroyImmediate(thinWall);
                camera.transform.rotation = oldCameraRotation;
                Physics.SyncTransforms();
            }
            finally { Object.DestroyImmediate(root); }
        }
    }
}
#endif
