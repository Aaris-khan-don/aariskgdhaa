#if UNITY_EDITOR
using System;
using System.IO;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Real Play Mode CharacterController stepping at the physical/AI LOD
    /// boundary, plus the real survival-channel and investigation decision methods.
    /// The temporary flat/ramp fixture is never saved as an authored asset.
    /// This is correctness evidence, not a Snapdragon GPU/FPS benchmark.
    /// </summary>
    [InitializeOnLoad]
    public static class AarisBotSurvivalPlayQA
    {
        private const string Key = "AarisBotSurvivalPlayQA";
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly Type Bot = typeof(AarisOfflineBRDirector).Assembly.GetType(
            "Aaris.MapReview.AarisOfflineRival", true);
        private static readonly string Folder = Path.Combine(Path.GetTempPath(), "aaris-bot-survival-play");
        private static GameObject root, actor, player;
        private static Component bot;
        private static AarisOfflineBRDirector director;
        private static AarisOfflineHealth health;
        private static CharacterController capsule;
        private static CapsuleCollider queryCapsule;
        private static int authoredActorLayer;
        private static TerrainData terrainData;
        private static GameObject farProxy;
        private static Component[] crowd;
        private static bool[] crossedDoor;
        private static Vector3[] crowdPreviousPositions;
        private static float crowdNextTraceAt, crowdDoorHalfWidth;
        private static GameObject crowdArchitecture;
        private static MeshCollider crowdHouseCollider;
        private static AarisArchitecturalTraversal crowdTraversal;
        private static AarisBattleRoyaleHouseGeometry.Result crowdGeometry;
        private static readonly Collider[] crowdClearanceHits = new Collider[16];
        private static AarisBattleRoyaleHouseGeometry.Result vaultGeometry;
        private static GameObject vaultFixture;
        private static AarisArchitecturalTraversal vaultTraversal;
        private static Vector3 vaultDestination;
        private static float vaultLaunchTime, vaultDuration, carryBrainDeadline;
        private static int vaultFrames, vaultMovedFrames;
        private static float previousVaultElapsed;
        private static Report report;
        private static int phase, lastFrame = -1, sampleFrames, movingFrames, brainTicks;
        private static float began, previousTime, travelled, availableTravel, lastBrainTime;
        private static Vector3 previousPosition;
        private static float receiverRayBaseline, sampledSeconds;
        private static readonly RaycastHit[] vaultReceiverHits = new RaycastHit[32];

        [Serializable] private sealed class Stage
        {
            public string name;
            public int sampledFrames, movingFrames, brainTicks;
            public float metres, availableMetres, maximumFrameStep, maximumGroundGap, meanFrameSeconds;
        }
        [Serializable] private sealed class CrowdObservation
        {
            public float elapsed, roamUntil, escapeUntil, measureProgressAt;
            public Vector3 position, goal, velocity, separation;
        }
        [Serializable] private sealed class CrowdTrace
        {
            public Vector3 initialGoal, lastGoal;
            public int recoveryStarts, goalChanges;
            public bool architecturalRouteAcquired;
            public float firstRouteAcquiredAt = -1f;
            public float firstRecoveryAt = -1f, firstGoalChangeAt = -1f,
                reachedInitialGoalAt = -1f, firstPlaneCrossingAt = -1f,
                firstPlaneCrossingX, lastEscapeUntil;
            public bool goalChangedBeforeArrival, crossedOpening, bypassedOpening;
            public List<CrowdObservation> observations = new List<CrowdObservation>();
        }
        [Serializable] private sealed class Report
        {
            public string status = "running", reason, unity;
            public string scope = "Native Editor Play Mode actual rival Update and CharacterController; synthetic flat/uphill/downhill fixtures. Separate deterministic calls exercise production healing/investigation decisions. Not on-device performance or full-map visual certification.";
            public bool medkitWaits, interruptedWithoutConsumption, resumesAfterQuiet,
                quietOnly, positionCancellation,
                presentationDoesNotSpendBrainTick, duplicateMovementTimeRejected,
                duplicateNativeStepRejected, enabledMeshRay, disabledMeshRay,
                farReceiverAligned = true, farPromotedWithoutPoseJump,
                pierReactivatedForExactSupport, pierRejectsRailAndBeam, pierRejectsGap,
                pierPinExpires, pierKeepsAuthoredOff, actualHumanoidPoseResumed,
                humanoidStrideMatchesActualTravel, humanoidReversePhaseVerified,
                humanoidRunClockFrozen, humanoidStoppedPhasePreserved, humanoidStoppedBlendIdle,
                doorwayCrowdCleared, visibleVaultLaunchHasNoDebt, visibleVaultDebtDiscarded,
                visibleVaultFrameBudget = true, visibleVaultBrainClockPreserved = true,
                visibleVaultCompleted, cameraEntryCarriesWithoutBrainTick,
                cameraEntryNoDebtAtNextTick, physicalToVirtualCarriesWithoutHold, tenHzPacePreserved,
                visibleVehicleDeathStopsTick, visibleVaultReceiverAligned = true,
                currentPoseReceiverAligned = true, receiverVolumePreserved = true,
                receiverHiddenAndLayerRestored, receiverReactivatedWithoutMove,
                receiverRetiredCleanly, lethalReceiverDisabledAndLayerRestored;
            public int lethalVehicleControllerContacts;
            public float minimumCrowdClearance = float.MaxValue;
            public float initialCrowdClearance, authoredDoorWidth;
            public float humanoidMeasuredTravelMetres, humanoidMaximumThighChange;
            public bool initialCrowdOverlapWitnessed, crowdNativeHouseClearance = true;
            public CrowdTrace[] crowdTrace;
            public Stage[] stages = new Stage[12];
        }

        static AarisBotSurvivalPlayQA() { EditorApplication.update += Tick; }

        [MenuItem("Aaris/CI/Verify bot movement and survival in Play Mode")]
        public static void Run() => RunConfiguration(false);

        public static void RunCrowdAndHandoffs() => RunConfiguration(true);

        private static void RunConfiguration(bool crowdAndHandoffs)
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("CI_BATCHMODE_ONLY");
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new InvalidOperationException("EDITOR_BUSY");
            Directory.CreateDirectory(Folder);
            SessionState.SetBool(Key + "CrowdAndHandoffs", crowdAndHandoffs);
            SessionState.SetBool(Key, true);
            SessionState.SetBool(Key + "Finish", false);
            SessionState.SetFloat(Key + "Deadline", (float)EditorApplication.timeSinceStartup + 180f);
            SessionState.SetInt(Key + "Exit", 1);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorApplication.isPlaying = true;
        }

        private static FieldInfo Field(object value, string name)
        {
            FieldInfo f = value.GetType().GetField(name, Hidden);
            if (f == null) throw new MissingFieldException(value.GetType().Name, name);
            return f;
        }
        private static void Set(object value, string name, object data) => Field(value, name).SetValue(value, data);
        private static T Get<T>(object value, string name) => (T)Field(value, name).GetValue(value);
        private static object Call(object value, string name, params object[] args)
        {
            MethodInfo method = value.GetType().GetMethod(name, Hidden);
            if (method == null) throw new MissingMethodException(value.GetType().Name, name);
            return method.Invoke(value, args);
        }
        private static void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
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
                if (phase == 0) { Begin(); return; }
                // Mirror the production director's dormant dispatcher. Actual
                // actor.Update moves every awake physical/visible proxy body;
                // the isolated director stays disabled to avoid new spawns.
                if (director != null) director.TickDormantRivals(Time.time);
                Sample();
            }
            catch (Exception ex)
            {
                Exception cause = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                Finish(false, cause.GetType().Name + ": " + cause.Message);
            }
        }

        private static void Begin()
        {
            report = new Report { unity = Application.unityVersion };
            Time.timeScale = 1f;
            Application.targetFrameRate = 60;
            QualitySettings.vSyncCount = 0;
            root = new GameObject("Temporary bot survival Play fixture");
            var floor = new GameObject("Flat floor", typeof(BoxCollider));
            floor.transform.SetParent(root.transform, false);
            floor.transform.position = new Vector3(0f, -.5f, 160f);
            floor.GetComponent<BoxCollider>().size = new Vector3(80f, 1f, 180f);
            var ramp = new GameObject("Native 24-degree ramp", typeof(BoxCollider));
            ramp.transform.SetParent(root.transform, false);
            ramp.transform.SetPositionAndRotation(new Vector3(20f, 7f, 150f), Quaternion.Euler(-24f, 0f, 0f));
            ramp.GetComponent<BoxCollider>().size = new Vector3(12f, 1f, 40f);

            player = new GameObject("QA reference player", typeof(AarisOfflineHealth), typeof(AarisOfflineMatchEnd));
            player.transform.SetParent(root.transform, false);
            var cameraRoot = new GameObject("QA camera", typeof(Camera));
            cameraRoot.transform.SetParent(player.transform, false);
            cameraRoot.transform.localPosition = Vector3.up * 1.65f;
            cameraRoot.tag = "MainCamera";
            director = root.AddComponent<AarisOfflineBRDirector>();
            director.enabled = false;
            Set(director, "player", player.transform);
            Set(director, "playerHealth", player.GetComponent<AarisOfflineHealth>());
            Set(director, "matchEnd", player.GetComponent<AarisOfflineMatchEnd>());
            Set(director, "started", true);
            terrainData = new TerrainData { heightmapResolution = 257, size = new Vector3(500f, 6f, 500f) };
            // Exact triangular ridge at z=295 exercises the intermediate
            // cached support samples when one 350ms plan crosses a crest.
            var heights = new float[257, 257];
            for (int z = 0; z < 257; z++)
            {
                float worldZ = -80f + z * (500f / 256f);
                float elevation = Mathf.Max(0f, 3f - Mathf.Abs(worldZ - 295f) * .45f);
                for (int x = 0; x < 257; x++) heights[z, x] = elevation / 6f;
            }
            terrainData.SetHeights(0, 0, heights);
            GameObject terrainNode = Terrain.CreateTerrainGameObject(terrainData);
            terrainNode.transform.SetParent(root.transform, false);
            terrainNode.transform.position = new Vector3(-250f, 0f, -80f);
            Terrain terrain = terrainNode.GetComponent<Terrain>();
            terrain.drawHeightmap = terrain.drawTreesAndFoliage = false;
            Set(director, "terrains", new[] { terrain });
            Call(director, "CacheTerrainProbeMetadata");
            actor = new GameObject("Native physical rival at 120m", typeof(AarisOfflineHealth));
            actor.transform.SetParent(root.transform, false);
            actor.transform.position = new Vector3(0f, .08f, 120f);
            bot = actor.AddComponent(Bot);
            health = actor.GetComponent<AarisOfflineHealth>();
            ((Array)Get<object>(director, "rivals")).SetValue(bot, 0);
            Call(bot, "Initialize", director, health, player.transform,
                player.GetComponent<AarisOfflineHealth>(), 0);
            capsule = actor.GetComponent<CharacterController>();
            Check(capsule != null && capsule.enabled, "Physical receiver not admitted");
            queryCapsule = QueryCapsule(bot);
            authoredActorLayer = queryCapsule.gameObject.layer;
            Set(bot, "nextThink", float.MaxValue);
            Set(bot, "nextLootAt", float.MaxValue);
            Set(bot, "nextVisualCheck", float.MaxValue);
            Set(bot, "staggeredVisualDelay", float.MaxValue);
            Set(bot, "nextCameraProbe", float.MaxValue);
            Set(bot, "lastCameraRelevant", true);
            Set(bot, "nextArchitecturalRouteAt", float.MaxValue);
            Set(bot, "nextSeparationAt", float.MaxValue);
            Physics.SyncTransforms();
            if (SessionState.GetBool(Key + "CrowdAndHandoffs", false))
            {
                report.scope = "Native Play Mode focused three-bot authored-house doorway, visible vault, camera entry, physical-to-virtual and low-rate handoffs. Earlier movement/survival phases are not run by this entry point.";
                BeginDoorwayCrowd(); return;
            }
            VerifyMeshSupportQuery();
            VerifySurvivalDecisions();
            VerifyPierSupport();
            VerifyActualHumanoidPose();
            ConfigureStage(1, new Vector3(0f, .08f, 120f), Vector3.forward, "visible-120m-flat");
        }

        private static void ConfigureStage(int next, Vector3 feet, Vector3 heading, string name)
        {
            phase = next;
            Call(bot, "SetNativeReceiverEnabled", false);
            actor.transform.position = feet;
            actor.transform.rotation = Quaternion.LookRotation(heading);
            Call(bot, "SetNativeReceiverEnabled", true);
            Physics.SyncTransforms(); // Fixture teleport only, before the actual Update samples.
            CalibrateQueryReceiver(feet);
            Set(bot, "virtualBody", false);
            Set(bot, "virtualMotionActive", false);
            Set(bot, "smoothVirtualMotion", false);
            Set(bot, "virtualTravelSinceThink", Vector3.zero);
            Call(bot, "SetCentralDormancy", false);
            Set(bot, "horizontalVelocity", Vector3.zero);
            Set(bot, "verticalSpeed", -1.5f);
            Set(bot, "lastMovementTime", Time.time);
            Set(bot, "lastSimulationTime", Time.time);
            Set(bot, "nextFarSimulation", Time.time + .35f);
            Set(bot, "lastCameraRelevant", true);
            Set(bot, "roamPoint", feet + heading * 40f);
            Set(bot, "roamPace", 4.2f);
            Set(bot, "roamUntil", float.MaxValue);
            Set(bot, "roamPauseUntil", 0f);
            Set(bot, "measureProgressAt", float.MaxValue);
            Set(bot, "escapeUntil", 0f);
            if (next == 5 || next == 7 || next == 9 || next == 10 || next == 12)
            {
                if (farProxy == null)
                {
                    farProxy = new GameObject("QA visible far representation");
                    farProxy.transform.SetParent(actor.transform, false);
                    Set(bot, "farVisualRoot", farProxy);
                }
                farProxy.SetActive(true);
                Call(bot, "SetSimulationBody", true);
            }
            else if (next == 6)
            {
                // Ordinary distance logic must promote this body next frame.
                Call(bot, "SetSimulationBody", true);
            }
            report.stages[next - 1] = new Stage { name = name };
            began = previousTime = Time.time;
            previousPosition = feet;
            lastBrainTime = Time.time;
            sampleFrames = movingFrames = brainTicks = 0;
            travelled = availableTravel = sampledSeconds = 0f;
            if (next == 5 || next == 7 || next == 9) Call(bot, "SetNativeReceiverEnabled", true);
            Physics.SyncTransforms();
        }

        private static CapsuleCollider QueryCapsule(Component rival)
        {
            object receiver = Get<object>(rival, "hitReceiver");
            Check(receiver != null, "Current-pose hit receiver was not admitted with its native controller");
            var query = receiver.GetType().GetProperty("QueryCollider", Hidden).GetValue(receiver) as CapsuleCollider;
            var source = receiver.GetType().GetProperty("SourceCapsule", Hidden).GetValue(receiver) as CharacterController;
            Check(query != null && source == rival.GetComponent<CharacterController>() && query.transform.parent == rival.transform,
                "Hit receiver is not the exact registered companion of this actor");
            return query;
        }

        private static void CalibrateQueryReceiver(Vector3 feet)
        {
            queryCapsule = QueryCapsule(bot);
            Check(queryCapsule.enabled && !queryCapsule.isTrigger && queryCapsule.attachedRigidbody != null &&
                queryCapsule.attachedRigidbody.isKinematic && queryCapsule.excludeLayers.value == -1 &&
                actor.layer == 2 && queryCapsule.gameObject.layer == authoredActorLayer,
                "Current-pose receiver changed physical contact or authored ray layer ownership");
            // Measure all four native surfaces once at a stationary admitted
            // pose. The query companion must preserve the CCT's actual shrunken
            // ray silhouette, including top/bottom, not silently widen gun hits.
            Vector3 center = actor.transform.TransformPoint(capsule.center);
            Vector3[] directions = { Vector3.forward, Vector3.back, Vector3.up, Vector3.down };
            for (int i = 0; i < directions.Length; i++)
            {
                Ray probe = new Ray(center + directions[i] * 2.5f, -directions[i]);
                bool nativeHit = capsule.Raycast(probe, out RaycastHit original, 5f);
                bool queryHit = queryCapsule.Raycast(probe, out RaycastHit current, 5f);
                report.receiverVolumePreserved &= nativeHit && queryHit &&
                    Mathf.Abs(original.distance - current.distance) < .003f;
            }
            Check(report.receiverVolumePreserved, "Current-pose receiver widened or shifted the native query volume");
            receiverRayBaseline = VaultReceiverDistance(feet);
            // A 12cm relative displacement must still fail the unchanged 6mm
            // moving-pose gate. No moving sample synchronizes or recalibrates.
            float offset = VaultReceiverDistance(feet + Vector3.forward * .12f);
            Check(Mathf.Abs(receiverRayBaseline - offset - .12f) < .003f &&
                Mathf.Abs(receiverRayBaseline - offset) > .006f,
                "Current-pose receiver gate cannot detect real longitudinal displacement");
        }

        private static void Sample()
        {
            if (phase == 8) { SampleDoorwayCrowd(); return; }
            if (phase == 9) { SampleVisibleVault(); return; }
            if (phase == 10 || phase == 11) { SampleCameraCarry(); return; }
            float now = Time.time;
            float seconds = now - previousTime;
            if (seconds <= 0f) return;
            Vector3 current = actor.transform.position;
            Vector3 delta = current - previousPosition;
            delta.y = 0f;
            float step = delta.magnitude;
            Stage stage = report.stages[phase - 1];
            if (now - began > .65f)
            {
                // This bound detects the old 350ms lump even when total
                // metres/second averaged over a whole second looked normal.
                Check(step <= 5.8f * seconds + .025f,
                    stage.name + " frame speed spike: " + step + "m / " + seconds + "s");
                sampleFrames++; sampledSeconds += seconds;
                if (phase == 1 && sampleFrames == 10)
                {
                    // Reproduce a scheduler-to-MonoBehaviour handoff in the
                    // very same rendered frame, after ordinary Update moved.
                    Vector3 beforeDuplicate = actor.transform.position;
                    Call(bot, "TickRival", now, player.transform.position);
                    Call(bot, "TickRival", now, player.transform.position);
                    report.duplicateNativeStepRejected =
                        (actor.transform.position - beforeDuplicate).sqrMagnitude < .000001f;
                    Check(report.duplicateNativeStepRejected, "Duplicate same-time native motion");
                }
                if (step > .0001f) movingFrames++;
                travelled += step;
                availableTravel += 4.2f * Mathf.Min(seconds, .12f);
                stage.maximumFrameStep = Mathf.Max(stage.maximumFrameStep, step);
                float brain = Get<float>(bot, "lastSimulationTime");
                if (brain != lastBrainTime) { brainTicks++; lastBrainTime = brain; }
                bool supported = Physics.Raycast(current + Vector3.up * .3f, Vector3.down,
                    out RaycastHit hit, 1.2f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                Check(supported, stage.name + " lost native floor support");
                float gap = current.y - hit.point.y;
                Check(gap >= -.08f, stage.name + " feet sank below native floor");
                stage.maximumGroundGap = Mathf.Max(stage.maximumGroundGap, gap);
                if (queryCapsule != null)
                {
                    // Probe before any manual Physics.SyncTransforms: stale
                    // native hit geometry behind a mesh is a real failure.
                    Ray ray = new Ray(current + Vector3.up * .9f + Vector3.back * .9f, Vector3.forward);
                    bool struck = Physics.Raycast(ray, out RaycastHit receiverHit, 1.8f,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                    float expected = receiverRayBaseline;
                    bool aligned = struck && receiverHit.collider == queryCapsule &&
                        Mathf.Abs(receiverHit.distance - expected) < .006f;
                    report.currentPoseReceiverAligned &= aligned;
                    if (phase == 5 || phase == 7 || phase == 12) report.farReceiverAligned &= aligned;
                    if (!aligned)
                        Check(false, "Current-pose receiver out of sync: observed=" +
                            receiverHit.distance + ", stationary native=" + expected +
                            ", query radius=" + queryCapsule.radius + ", query height=" + queryCapsule.height +
                            ", source radius=" + capsule.radius + ", skin=" + capsule.skinWidth +
                            ", scale=" + actor.transform.lossyScale + ", bounds=" + capsule.bounds +
                            ", hit=" + (receiverHit.collider == null ? "none" : receiverHit.collider.name));
                }
            }
            previousPosition = current;
            previousTime = now;
            if (now - began < (phase == 12 ? 3.65f : 2.65f)) return;
            Check(sampleFrames >= 20, stage.name + " insufficient Play frames");
            Check(movingFrames >= sampleFrames * .85f, stage.name + " movement freezes between AI ticks");
            float minimumPace = phase == 1 || phase == 4 || phase == 5 || phase == 12 ? .94f : .72f;
            Check(travelled >= availableTravel * minimumPace && travelled <= availableTravel * 1.08f + .08f,
                stage.name + " travel pace outside normal slope/flat range");
            Check(stage.maximumGroundGap <= .28f, stage.name + " feet floating above support");
            if (phase != 4)
                Check(brainTicks >= 4 && brainTicks <= (phase == 12 ? 11 : 8), stage.name + " changed far AI cadence");
            stage.sampledFrames = sampleFrames; stage.movingFrames = movingFrames;
            stage.brainTicks = brainTicks; stage.metres = travelled; stage.availableMetres = availableTravel;
            if (phase == 12)
            {
                stage.meanFrameSeconds = sampledSeconds / sampleFrames;
                Check(stage.meanFrameSeconds >= .075f && stage.meanFrameSeconds < .15f,
                    "Low-rate native fixture did not actually produce approximately 10Hz Update frames");
                report.tenHzPacePreserved = travelled >= availableTravel * .94f;
                VerifyLethalVehicleMove();
                VerifyReceiverRetirement();
                Finish(true, null); return;
            }
            if (phase == 1)
            {
                Vector3 feet = SupportedFeet(new Vector3(20f, 30f, 141f));
                ConfigureStage(2, feet, Vector3.forward, "visible-uphill-24-degrees");
            }
            else if (phase == 2)
                ConfigureStage(3, SupportedFeet(new Vector3(20f, 30f, 150f)), Vector3.back,
                    "visible-downhill-24-degrees");
            else if (phase == 3)
            {
                player.transform.position = new Vector3(0f, 0f, 40f);
                ConfigureStage(4, new Vector3(0f, .08f, 120f), Vector3.forward, "near-80m-frame-motion");
            }
            else if (phase == 4)
            {
                player.transform.position = Vector3.zero;
                ConfigureStage(5, new Vector3(0f, .08f, 250f), Vector3.forward,
                    "visible-250m-proxy-motion-and-receiver");
            }
            else if (phase == 5)
            {
                Vector3 before = actor.transform.position;
                player.transform.position = before - Vector3.forward * 140f;
                ConfigureStage(6, before, Vector3.forward, "far-to-physical-140m-handoff");
                report.farPromotedWithoutPoseJump = (actor.transform.position - before).sqrMagnitude < .000001f;
                Check(report.farPromotedWithoutPoseJump, "Proxy handoff relocated actor");
            }
            else
            {
                if (phase == 6)
                {
                    report.farPromotedWithoutPoseJump &= !Get<bool>(bot, "virtualBody");
                    Check(report.farPromotedWithoutPoseJump, "Near proxy never restored physical body");
                }
                if (phase == 6)
                {
                    player.transform.position = new Vector3(0f, 0f, 40f);
                    ConfigureStage(7, SupportedFeet(new Vector3(0f, 20f, 289.5f)),
                        Vector3.forward, "visible-250m-ridge-crest-support");
                }
                else BeginDoorwayCrowd();
            }
        }

        private static Vector3 SupportedFeet(Vector3 above)
        {
            Check(Physics.Raycast(above, Vector3.down, out RaycastHit hit, 60f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore), "Missing native ramp");
            return hit.point + Vector3.up * .08f;
        }

        private static void VerifyMeshSupportQuery()
        {
            var deck = new GameObject("Temporary exact mesh support query", typeof(MeshCollider));
            deck.transform.SetParent(root.transform, false);
            deck.transform.position = new Vector3(-20f, 6f, 120f);
            var mesh = new Mesh { name = "Temporary support plane" };
            mesh.vertices = new[] { new Vector3(-2f, 0f, -2f), new Vector3(-2f, 0f, 2f),
                new Vector3(2f, 0f, 2f), new Vector3(2f, 0f, -2f) };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.RecalculateBounds();
            MeshCollider collider = deck.GetComponent<MeshCollider>();
            collider.sharedMesh = mesh;
            Physics.SyncTransforms();
            var ray = new Ray(deck.transform.position + Vector3.up, Vector3.down);
            report.enabledMeshRay = collider.Raycast(ray, out RaycastHit hit, 2f) && hit.normal.y > .9f;
            collider.enabled = false;
            report.disabledMeshRay = collider.Raycast(ray, out hit, 2f) && hit.normal.y > .9f;
            Check(report.enabledMeshRay, "Native MeshCollider.Raycast support unavailable");
            // Disabled support is reported rather than assumed across Editor
            // versions. No runtime collision flag is silently toggled to query.
            Object.Destroy(deck); Object.Destroy(mesh);
        }

        private static void VerifyPierSupport()
        {
            var parent = new GameObject("EasternPort");
            parent.transform.SetParent(root.transform, false);
            var node = new GameObject("Port_Sea_Pier", typeof(MeshCollider));
            node.transform.SetParent(parent.transform, false);
            node.transform.SetPositionAndRotation(new Vector3(-65f, 6f, 250f), Quaternion.Euler(0f, 23f, 0f));
            node.transform.localScale = new Vector3(1.2f, 1f, .8f);
            var vertices = new List<Vector3>(); var triangles = new List<int>();
            AppendBox(vertices, triangles, new Vector3(0f, -.1f, 0f), new Vector3(6f, .2f, 12f));
            AppendBox(vertices, triangles, new Vector3(-2.8f, 1f, 0f), new Vector3(.2f, 2f, 12f));
            AppendBox(vertices, triangles, new Vector3(2.8f, 1f, 0f), new Vector3(.2f, 2f, 12f));
            AppendBox(vertices, triangles, new Vector3(0f, 1.4f, 3f), new Vector3(6f, .2f, .2f));
            var mesh = new Mesh { name = "Temporary exact pier deck rails overhead" };
            mesh.SetVertices(vertices); mesh.SetTriangles(triangles, 0); mesh.RecalculateBounds();
            var pier = node.GetComponent<MeshCollider>(); pier.sharedMesh = mesh;
            Physics.SyncTransforms();
            var indexRoot = new GameObject("Temporary pier stream index");
            indexRoot.transform.SetParent(root.transform, false); indexRoot.SetActive(false);
            var nearby = indexRoot.AddComponent<AarisNearbyColliders>();
            Set(nearby, "target", player.transform); Set(nearby, "obstacles", new Collider[] { pier });
            indexRoot.SetActive(true);
            Check(Get<int>(nearby, "rivalPierIndex") == 0, "Exact pier source identity was not indexed");
            Check(!pier.enabled && Get<bool[]>(nearby, "disabledByStreaming")[0], "Distant fixture was not streamed out");
            Set(director, "nearbyColliders", nearby);
            Vector3 feet = node.transform.TransformPoint(new Vector3(0f, .08f, -3f));
            object[] height = { feet, 0f };
            // Intentionally no SyncTransforms after enabling: exact native
            // collider queries must work immediately on the already indexed mesh.
            report.pierReactivatedForExactSupport = (bool)Call(nearby, "TryRivalPierHeight", height) &&
                pier.enabled && Mathf.Abs((float)height[1] - 6f) < .001f;
            Check(report.pierReactivatedForExactSupport, "Distant pier support could not be restored exactly");
            Vector3[] path = new Vector3[27];
            object[] move = { feet, node.transform.TransformVector(Vector3.forward * 1.2f), path, 0, Vector3.zero };
            Check((bool)Call(director, "TryVirtualMotionPath", move) && (int)move[3] >= 5 &&
                Mathf.Abs(((Vector3)move[4]).y - feet.y) < .002f, "Virtual actor could not walk the supported pier");
            Vector3 railFrom = node.transform.TransformPoint(new Vector3(2.3f, .08f, -2f));
            Vector3 railTo = node.transform.TransformPoint(new Vector3(2.55f, .08f, -2f));
            Vector3 beamFrom = node.transform.TransformPoint(new Vector3(0f, .08f, 2.4f));
            Vector3 beamTo = node.transform.TransformPoint(new Vector3(0f, .08f, 2.7f));
            report.pierRejectsRailAndBeam = !(bool)Call(nearby, "IsRivalPierStepClear", railFrom, railTo) &&
                !(bool)Call(nearby, "IsRivalPierStepClear", beamFrom, beamTo);
            Check(report.pierRejectsRailAndBeam, "Pier whole-mesh exception admitted rail or overhead collision");
            feet = node.transform.TransformPoint(new Vector3(0f, .08f, 5.9f));
            move = new object[] { feet, node.transform.TransformVector(Vector3.forward * .4f), path, 0, Vector3.zero };
            report.pierRejectsGap = !(bool)Call(director, "TryVirtualMotionPath", move);
            Check(report.pierRejectsGap, "Pier edge snapped an unsupported actor onto terrain");
            Get<float[]>(nearby, "architecturalSupportUntil")[0] = Time.unscaledTime - 1f;
            nearby.RefreshNow();
            report.pierPinExpires = !pier.enabled && Get<bool[]>(nearby, "disabledByStreaming")[0];
            Check(report.pierPinExpires, "Departed rival leaked permanent pier residency");
            Get<bool[]>(nearby, "disabledByStreaming")[0] = false;
            height = new object[] { node.transform.TransformPoint(new Vector3(0f, .08f, -3f)), 0f };
            report.pierKeepsAuthoredOff = !(bool)Call(nearby, "TryRivalPierHeight", height) && !pier.enabled;
            Check(report.pierKeepsAuthoredOff, "Pier support revived an authored-off collider");
            Set(director, "nearbyColliders", null);
            indexRoot.SetActive(false); parent.SetActive(false);
            Object.Destroy(indexRoot); Object.Destroy(parent); Object.Destroy(mesh);
        }

        private static void AppendBox(List<Vector3> vertices, List<int> triangles, Vector3 center, Vector3 size)
        {
            int start = vertices.Count; Vector3 e = size * .5f;
            vertices.Add(center + new Vector3(-e.x, -e.y, -e.z)); vertices.Add(center + new Vector3(e.x, -e.y, -e.z));
            vertices.Add(center + new Vector3(e.x, e.y, -e.z)); vertices.Add(center + new Vector3(-e.x, e.y, -e.z));
            vertices.Add(center + new Vector3(-e.x, -e.y, e.z)); vertices.Add(center + new Vector3(e.x, -e.y, e.z));
            vertices.Add(center + new Vector3(e.x, e.y, e.z)); vertices.Add(center + new Vector3(-e.x, e.y, e.z));
            int[] faces = { 0,2,1, 0,3,2, 4,5,6, 4,6,7, 0,1,5, 0,5,4,
                3,7,6, 3,6,2, 1,2,6, 1,6,5, 0,4,7, 0,7,3 };
            for (int i = 0; i < faces.Length; i++) triangles.Add(start + faces[i]);
        }

        private static void VerifyActualHumanoidPose()
        {
            float jog = (float)typeof(AarisOfflineBRDirector).GetProperty("RivalJogSpeed", Hidden).GetValue(director);
            Set(bot, "horizontalVelocity", Vector3.forward * jog);
            Call(bot, "BuildVisual");
            Animator animator = Get<Animator>(bot, "detailedAnimator");
            var graph = Get<PlayableGraph>(bot, "graph");
            var mixer = Get<AnimationMixerPlayable>(bot, "animations");
            var run = Get<AnimationClipPlayable>(bot, "runPlayable");
            Check(animator != null && animator.isHuman && graph.IsValid() && mixer.IsValid() && run.IsValid(),
                "Authored Humanoid or real animation mixer unavailable");
            Transform thigh = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            Check(thigh != null, "Authored Humanoid has no leg bone");
            float stride = Get<float>(bot, "rivalStrideMetres");
            float cycle = Get<float>(bot, "rivalRunSeconds");
            Check(stride >= 1.2f && stride <= 3.6f && cycle >= .1f,
                "Actual run clip stride calibration is invalid");
            Call(bot, "SetDetailedRenderVisibility", true);
            AnimatorCullingMode culling = animator.cullingMode;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            graph.Evaluate(0f);
            Quaternion initialPose = thigh.localRotation;
            report.humanoidStrideMatchesActualTravel = true;
            // The controller's measured displacement is the production input.
            // Equal path lengths at different elapsed times must advance equal
            // stride fractions; elapsed graph time alone must advance none.
            for (int sample = 0; sample < 4; sample++)
            {
                float dt = (sample & 1) == 0 ? .04f : .08f;
                float phaseBefore = Get<float>(bot, "rivalTravelPhase");
                Vector3 before = actor.transform.position;
                capsule.Move(actor.transform.forward * (jog * .05f));
                Vector3 actual = actor.transform.position - before;
                actual.y = 0f;
                Check(actual.magnitude > .01f, "Native stride fixture did not really move");
                Call(bot, "UpdateAnimationBlend", Mathf.Clamp01(actual.magnitude / dt / 1.4f), dt);
                Call(bot, "TickRivalLocomotion", actual, dt);
                float expected = Mathf.Repeat(phaseBefore + actual.magnitude / stride, 1f);
                graph.Evaluate(0f);
                report.humanoidStrideMatchesActualTravel &=
                    Mathf.Abs(Mathf.DeltaAngle(Get<float>(bot, "rivalTravelPhase") * 360f, expected * 360f)) < .01f &&
                    Math.Abs(run.GetTime() - expected * cycle) < .0001d &&
                    Mathf.Abs(Get<float>(bot, "rivalActualSpeed") - actual.magnitude / dt) < .001f;
                report.humanoidMeasuredTravelMetres += actual.magnitude;
                report.humanoidMaximumThighChange = Mathf.Max(report.humanoidMaximumThighChange,
                    Quaternion.Angle(initialPose, thigh.localRotation));
            }
            Check(report.humanoidStrideMatchesActualTravel && report.humanoidMaximumThighChange > 2f,
                "Native measured travel did not advance the actual Humanoid stride and pose");

            // A full-speed pivot keeps the run moving forwards. Verify that
            // transition separately from a deliberate slow backward step.
            float pivotPhase = Get<float>(bot, "rivalTravelPhase");
            Vector3 beforePivot = actor.transform.position;
            capsule.Move(-actor.transform.forward * (jog * .05f));
            Vector3 pivot = actor.transform.position - beforePivot; pivot.y = 0f;
            Check(Vector3.Dot(pivot, actor.transform.forward) < -jog * .9f * .05f,
                "Native pivot fixture did not attain running speed");
            Call(bot, "TickRivalLocomotion", pivot, .05f);
            float expectedPivot = Mathf.Repeat(pivotPhase + pivot.magnitude / stride, 1f);
            graph.Evaluate(0f);
            Check(!Get<bool>(bot, "rivalBackpedalling") &&
                Mathf.Abs(Mathf.DeltaAngle(Get<float>(bot, "rivalTravelPhase") * 360f, expectedPivot * 360f)) < .01f &&
                Math.Abs(run.GetTime() - expectedPivot * cycle) < .0001d,
                "Fast direction change reversed the run clip");
            float reversePhase = Get<float>(bot, "rivalTravelPhase");
            Vector3 beforeReverse = actor.transform.position;
            capsule.Move(-actor.transform.forward * (jog * .6f * .05f));
            Vector3 reverse = actor.transform.position - beforeReverse; reverse.y = 0f;
            Check(reverse.magnitude > .01f && Vector3.Dot(reverse, actor.transform.forward) < 0f,
                "Native reverse-stride fixture did not really move backwards");
            Call(bot, "TickRivalLocomotion", reverse, .05f);
            float expectedReverse = Mathf.Repeat(reversePhase - reverse.magnitude / stride, 1f);
            graph.Evaluate(0f);
            report.humanoidReversePhaseVerified = Get<bool>(bot, "rivalBackpedalling") &&
                Mathf.Abs(Mathf.DeltaAngle(Get<float>(bot, "rivalTravelPhase") * 360f, expectedReverse * 360f)) < .01f &&
                Math.Abs(run.GetTime() - expectedReverse * cycle) < .0001d;
            Check(report.humanoidReversePhaseVerified, "Backward controller travel did not reverse the run phase");

            float stoppedPhase = Get<float>(bot, "rivalTravelPhase");
            double stoppedTime = run.GetTime();
            Call(bot, "TickRivalLocomotion", Vector3.zero, .1f);
            Call(bot, "UpdateAnimationBlend", 0f, .1f);
            graph.Evaluate(.37f);
            // Ground height changes also cannot spend horizontal stride.
            Call(bot, "TickRivalLocomotion", Vector3.up * .2f, .1f);
            graph.Evaluate(.11f);
            report.humanoidRunClockFrozen = Math.Abs(run.GetSpeed()) < .000001d &&
                Mathf.Abs(Get<float>(bot, "runPlaybackSpeed")) < .000001f;
            report.humanoidStoppedPhasePreserved =
                Mathf.Abs(Get<float>(bot, "rivalTravelPhase") - stoppedPhase) < .000001f &&
                Math.Abs(run.GetTime() - stoppedTime) < .0001d &&
                Get<float>(bot, "rivalActualSpeed") < .000001f;
            report.humanoidStoppedBlendIdle = mixer.GetInputWeight(0) > .999f && mixer.GetInputWeight(1) < .001f;
            Check(report.humanoidRunClockFrozen && report.humanoidStoppedPhasePreserved && report.humanoidStoppedBlendIdle,
                "Stopped or vertical-only travel continued the run clock or failed to settle into idle");

            // Match the live order. The gait sampler consumes the blend set
            // earlier in the tick. Compare two settled running poses, not an
            // idle sample from before the blend against a newly promoted rig.
            for (int sample = 0; sample < 5; sample++)
            {
                Vector3 beforeResume = actor.transform.position;
                capsule.Move(actor.transform.forward * (jog * .05f));
                Vector3 resumeTravel = actor.transform.position - beforeResume; resumeTravel.y = 0f;
                Check(resumeTravel.magnitude > .01f, "Native resume fixture did not travel");
                Call(bot, "UpdateAnimationBlend", Mathf.Clamp01(resumeTravel.magnitude / .05f / 1.4f), .05f);
                Call(bot, "TickRivalLocomotion", resumeTravel, .05f);
            }
            graph.Evaluate(0f);
            Check(mixer.GetInputWeight(1) > .999f, "Running pose did not settle before culling");
            Quaternion runningPose = thigh.localRotation;
            float resumedPhase = Get<float>(bot, "rivalTravelPhase");
            double resumedTime = run.GetTime();
            animator.cullingMode = culling;
            Vector3 rootBefore = actor.transform.position;
            Call(bot, "SetDetailedRenderVisibility", false);
            thigh.localRotation = runningPose * Quaternion.Euler(42f, 0f, 0f);
            Call(bot, "SetDetailedRenderVisibility", true);
            report.actualHumanoidPoseResumed = mixer.GetInputWeight(1) > .999f &&
                Quaternion.Angle(thigh.localRotation, runningPose) < .5f &&
                (actor.transform.position - rootBefore).sqrMagnitude < .000001f &&
                Mathf.Abs(Get<float>(bot, "rivalTravelPhase") - resumedPhase) < .000001f &&
                Math.Abs(run.GetTime() - resumedTime) < .0001d && Math.Abs(run.GetSpeed()) < .000001d;
            Check(report.actualHumanoidPoseResumed, "Rig promotion/resume displayed stale pose, phase or wrong running weight");
        }

        private static void BeginDoorwayCrowd()
        {
            player.transform.position = Vector3.zero;
            ConfigureStage(8, new Vector3(-.4f, .08f, 112f), Vector3.forward,
                "three-native-bots-authored-house-doorway");
            // Use the same generated collision mesh, analytical solids and
            // doorway routes as a real house. Naked finite walls have no route
            // metadata, and passing their outer ends is legitimate navigation.
            crowdArchitecture = new GameObject("Temporary actual authored doorway Play fixture");
            crowdArchitecture.transform.SetParent(root.transform, false);
            var spec = new AarisBattleRoyaleHouseGeometry.Specification {
                style = 1, width = 8.6f, depth = 8.6f, scale = 1.25f,
                frontGround = -.15f, backGround = -.15f, stairGround = -.15f };
            crowdGeometry = AarisBattleRoyaleHouseGeometry.Build(spec);
            int frontAperture = -1;
            for (int i = 0; i < crowdGeometry.apertures.Length; i++)
                if (crowdGeometry.apertures[i].kind == "doorway" && (frontAperture < 0 ||
                    crowdGeometry.apertures[i].center.z < crowdGeometry.apertures[frontAperture].center.z))
                    frontAperture = i;
            Check(frontAperture >= 0, "Generated house has no front doorway");
            var aperture = crowdGeometry.apertures[frontAperture];
            var house = new GameObject("Actual generated GabledFarmhouse doorway", typeof(MeshCollider));
            house.transform.SetParent(crowdArchitecture.transform, false);
            house.transform.position = new Vector3(-aperture.center.x * spec.scale, .15f,
                118f - aperture.center.z * spec.scale);
            house.transform.localScale = Vector3.one * spec.scale;
            crowdHouseCollider = house.GetComponent<MeshCollider>();
            crowdHouseCollider.sharedMesh = crowdGeometry.collision;
            var cover = house.AddComponent<AarisArchitecturalCover>();
            var shapes = new AarisArchitecturalCover.BoxShape[crowdGeometry.solids.Length];
            for (int i = 0; i < shapes.Length; i++)
                shapes[i] = new AarisArchitecturalCover.BoxShape(crowdGeometry.solids[i].center,
                    crowdGeometry.solids[i].size, crowdGeometry.solids[i].rotation);
            cover.SetShapes(shapes);
            crowdTraversal = house.AddComponent<AarisArchitecturalTraversal>();
            var routes = new AarisArchitecturalTraversal.Route[crowdGeometry.traversalRoutes.Length];
            bool frontRoute = false;
            for (int i = 0; i < routes.Length; i++)
            {
                routes[i] = new AarisArchitecturalTraversal.Route {
                    kind = crowdGeometry.traversalRoutes[i].kind,
                    points = crowdGeometry.traversalRoutes[i].points,
                    clearWidth = crowdGeometry.traversalRoutes[i].clearWidth };
                frontRoute |= routes[i].kind == "front_entry";
            }
            Check(frontRoute, "Generated house has no front-entry route");
            crowdTraversal.SetRoutes(routes);
            crowdDoorHalfWidth = aperture.size.x * spec.scale * .5f;
            report.authoredDoorWidth = crowdDoorHalfWidth * 2f;
            Check(Mathf.Abs(report.authoredDoorWidth - 1.28f) < .001f,
                "Door fixture did not retain the authored 1.28m opening");
            var gridRoot = new GameObject("Temporary authored doorway index");
            gridRoot.transform.SetParent(crowdArchitecture.transform, false); gridRoot.SetActive(false);
            var grid = gridRoot.AddComponent<AarisNearbyColliders>();
            Set(grid, "target", player.transform); Set(grid, "obstacles", new Collider[] { crowdHouseCollider });
            Physics.SyncTransforms(); gridRoot.SetActive(true); Set(director, "nearbyColliders", grid);

            crowd = new Component[3]; crossedDoor = new bool[3]; crowd[0] = bot;
            crowdPreviousPositions = new Vector3[3]; report.crowdTrace = new CrowdTrace[3];
            crowdNextTraceAt = 0f;
            for (int i = 1; i < crowd.Length; i++)
            {
                var go = new GameObject("QA crowd rival " + i, typeof(AarisOfflineHealth));
                go.transform.SetParent(root.transform, false);
                go.transform.position = new Vector3((i - 1) * .4f, .08f, 112f);
                crowd[i] = go.AddComponent(Bot);
                ((Array)Get<object>(director, "rivals")).SetValue(crowd[i], i);
                Call(crowd[i], "Initialize", director, go.GetComponent<AarisOfflineHealth>(), player.transform,
                    player.GetComponent<AarisOfflineHealth>(), i);
            }
            foreach (Component rival in crowd)
            {
                Set(rival, "nextThink", float.MaxValue); Set(rival, "nextLootAt", float.MaxValue);
                Set(rival, "nextVisualCheck", float.MaxValue); Set(rival, "staggeredVisualDelay", float.MaxValue);
                Set(rival, "nextCameraProbe", float.MaxValue); Set(rival, "lastCameraRelevant", true);
                // Route selection and blocked-travel recovery run in the actual
                // rival Update. No direct route injection or waypoint teleport.
                Set(rival, "nextArchitecturalRouteAt", 0f);
                Set(rival, "architecturalRoute", null); Set(rival, "pendingWindowVault", null);
                Set(rival, "nextSeparationAt", 0f);
                Set(rival, "separationVelocity", Vector3.zero); Set(rival, "contactSeparationVelocity", Vector3.zero);
                Set(rival, "roamPoint", new Vector3(0f, .23f, 122f)); Set(rival, "roamPace", 4.2f);
                Set(rival, "roamUntil", float.MaxValue); Set(rival, "roamPauseUntil", 0f);
                Set(rival, "measureProgressAt", 0f); Set(rival, "escapeUntil", 0f);
                Set(rival, "avoidanceHandedness", 1f);
                Call(director, "TrackRivalPosition", Get<int>(rival, "spatialSlot"), rival, rival.transform.position);
            }
            for (int i = 0; i < crowd.Length; i++)
            {
                Vector3 goal = Get<Vector3>(crowd[i], "roamPoint");
                crowdPreviousPositions[i] = crowd[i].transform.position;
                report.crowdTrace[i] = new CrowdTrace { initialGoal = goal, lastGoal = goal };
            }
            report.initialCrowdClearance = Vector3.Distance(crowd[0].transform.position, crowd[1].transform.position);
            report.initialCrowdOverlapWitnessed = report.initialCrowdClearance < capsule.radius * 2f;
            Check(report.initialCrowdOverlapWitnessed, "Crowd fixture did not start with overlapping native capsules");
            Physics.SyncTransforms();
        }

        private static void SampleDoorwayCrowd()
        {
            float elapsed = Time.time - began;
            for (int i = 0; i < crowd.Length; i++)
            {
                Vector3 feet = crowd[i].transform.position;
                CrowdTrace trace = report.crowdTrace[i];
                if (Get<AarisArchitecturalTraversal>(crowd[i], "architecturalRoute") == crowdTraversal)
                {
                    trace.architecturalRouteAcquired = true;
                    if (trace.firstRouteAcquiredAt < 0f) trace.firstRouteAcquiredAt = elapsed;
                }
                // Ignore only the controller's permitted 5cm skin shell. The
                // remaining native capsule must not intersect any house solid.
                var body = crowd[i].GetComponent<CharacterController>();
                float bodyRadius = Mathf.Max(.1f, body.radius - body.skinWidth);
                Vector3 bodyCenter = feet + body.center;
                float halfSegment = body.height * .5f - body.radius;
                int blockers = Physics.OverlapCapsuleNonAlloc(bodyCenter - Vector3.up * halfSegment,
                    bodyCenter + Vector3.up * halfSegment, bodyRadius, crowdClearanceHits,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                Check(blockers < crowdClearanceHits.Length, "Crowd clearance query saturated");
                for (int hit = 0; hit < blockers; hit++)
                    if (crowdClearanceHits[hit] == crowdHouseCollider)
                        report.crowdNativeHouseClearance = false;
                Check(report.crowdNativeHouseClearance, "Native rival capsule penetrated generated house geometry");
                Vector3 initialOffset = trace.initialGoal - feet; initialOffset.y = 0f;
                Vector3 previousOffset = trace.initialGoal - crowdPreviousPositions[i]; previousOffset.y = 0f;
                // Patrol may legitimately replace a goal on arrival. Record the
                // prior frame too so the diagnostic distinguishes that from recovery.
                if (trace.reachedInitialGoalAt < 0f &&
                    Mathf.Min(initialOffset.sqrMagnitude, previousOffset.sqrMagnitude) < 1.55f * 1.55f)
                    trace.reachedInitialGoalAt = elapsed;
                Vector3 goal = Get<Vector3>(crowd[i], "roamPoint");
                float escape = Get<float>(crowd[i], "escapeUntil");
                if (escape > trace.lastEscapeUntil + .1f && escape > Time.time)
                {
                    trace.recoveryStarts++;
                    if (trace.firstRecoveryAt < 0f) trace.firstRecoveryAt = elapsed;
                }
                trace.lastEscapeUntil = escape;
                if ((goal - trace.lastGoal).sqrMagnitude > .0001f)
                {
                    trace.goalChanges++;
                    if (trace.firstGoalChangeAt < 0f) trace.firstGoalChangeAt = elapsed;
                    trace.goalChangedBeforeArrival |= trace.reachedInitialGoalAt < 0f;
                    trace.lastGoal = goal;
                }
                Vector3 before = crowdPreviousPositions[i];
                if (before.z < 118f && feet.z >= 118f)
                {
                    float crossX = Mathf.Lerp(before.x, feet.x, (118f - before.z) / (feet.z - before.z));
                    if (trace.firstPlaneCrossingAt < 0f)
                    { trace.firstPlaneCrossingAt = elapsed; trace.firstPlaneCrossingX = crossX; }
                    trace.crossedOpening |= Mathf.Abs(crossX) < crowdDoorHalfWidth;
                    trace.bypassedOpening |= Mathf.Abs(crossX) >= crowdDoorHalfWidth;
                }
                crowdPreviousPositions[i] = feet;
                if (elapsed >= crowdNextTraceAt)
                    trace.observations.Add(new CrowdObservation {
                        elapsed = elapsed, position = feet, goal = goal,
                        velocity = Get<Vector3>(crowd[i], "horizontalVelocity"),
                        separation = Get<Vector3>(crowd[i], "separationVelocity"),
                        roamUntil = Get<float>(crowd[i], "roamUntil"), escapeUntil = escape,
                        measureProgressAt = Get<float>(crowd[i], "measureProgressAt") });
                crossedDoor[i] |= trace.crossedOpening && feet.z > 119f && Mathf.Abs(feet.x) < crowdDoorHalfWidth;
                Check(feet.y > -.08f && feet.y < .3f, "Crowded doorway lost floor contact");
                if (elapsed < 1f) continue;
                for (int j = 0; j < i; j++)
                {
                    Vector3 spacing = feet - crowd[j].transform.position; spacing.y = 0f;
                    report.minimumCrowdClearance = Mathf.Min(report.minimumCrowdClearance, spacing.magnitude);
                    Check(spacing.sqrMagnitude >= .48f * .48f, "Native bots remained interpenetrating after separation");
                }
            }
            if (elapsed >= crowdNextTraceAt) crowdNextTraceAt = elapsed + .5f;
            if (elapsed < 9f) return;
            for (int i = 0; i < crowd.Length; i++)
                Check(report.crowdTrace[i].architecturalRouteAcquired,
                    "Rival " + i + " never acquired a real generated-house doorway route");
            report.doorwayCrowdCleared = crossedDoor[0] && crossedDoor[1] && crossedDoor[2];
            Check(report.doorwayCrowdCleared, "Three bots did not clear the authored doorway: " +
                crowd[0].transform.position + ", " + crowd[1].transform.position + ", " + crowd[2].transform.position);
            report.stages[7].sampledFrames = Time.frameCount;
            BeginVisibleVault();
        }

        private static void BeginVisibleVault()
        {
            // End the preceding fixture's route ownership before replacing
            // its house. A fresh window scenario must not inherit a live arc
            // or narrow doorway route from the nine-second crowd run.
            if (Get<bool>(bot, "groundWindowVaultActive"))
                Call(bot, "FinishGroundWindowVault", Time.time);
            Set(bot, "architecturalRoute", null); Set(bot, "pendingWindowVault", null);
            if (crowdArchitecture != null)
            {
                Set(director, "nearbyColliders", null);
                crowdArchitecture.SetActive(false); Object.Destroy(crowdArchitecture);
            }
            for (int i = 1; i < crowd.Length; i++)
            {
                ((Behaviour)crowd[i]).enabled = false;
                ((Array)Get<object>(director, "rivals")).SetValue(null, i);
                Call(director, "RemoveRivalSpatialSlot", i);
                Object.Destroy(crowd[i].gameObject);
            }
            vaultFixture = new GameObject("Temporary actual authored window Play fixture");
            vaultFixture.transform.SetParent(root.transform, false);
            var spec = new AarisBattleRoyaleHouseGeometry.Specification {
                style = 0, width = 8.6f, depth = 8.6f, scale = 1.25f,
                frontGround = -.15f, backGround = -.15f, stairGround = -.15f };
            vaultGeometry = AarisBattleRoyaleHouseGeometry.Build(spec);
            var house = new GameObject("Actual generated house and window links", typeof(MeshCollider));
            house.transform.SetParent(vaultFixture.transform, false);
            house.transform.SetPositionAndRotation(new Vector3(-70f, .15f, 350f), Quaternion.Euler(0f, 37f, 0f));
            house.transform.localScale = Vector3.one * spec.scale;
            var collision = house.GetComponent<MeshCollider>(); collision.sharedMesh = vaultGeometry.collision;
            var cover = house.AddComponent<AarisArchitecturalCover>();
            var shapes = new AarisArchitecturalCover.BoxShape[vaultGeometry.solids.Length];
            for (int i = 0; i < shapes.Length; i++)
                shapes[i] = new AarisArchitecturalCover.BoxShape(vaultGeometry.solids[i].center,
                    vaultGeometry.solids[i].size, vaultGeometry.solids[i].rotation);
            cover.SetShapes(shapes);
            vaultTraversal = house.AddComponent<AarisArchitecturalTraversal>();
            var routes = new AarisArchitecturalTraversal.Route[vaultGeometry.traversalRoutes.Length];
            for (int i = 0; i < routes.Length; i++)
                routes[i] = new AarisArchitecturalTraversal.Route {
                    kind = vaultGeometry.traversalRoutes[i].kind, points = vaultGeometry.traversalRoutes[i].points,
                    clearWidth = vaultGeometry.traversalRoutes[i].clearWidth };
            vaultTraversal.SetRoutes(routes);
            var links = AarisArchitecturalVaultBaker.BuildLinks(AarisBattleRoyaleHouseGeometry.Styles[0],
                house.transform.localToWorldMatrix, spec, vaultGeometry, out string authoring);
            Check(links.Length > 0, "No authored native Play window: " + authoring);
            vaultTraversal.SetVaultLinks(links);
            Vector3 start = house.transform.TransformPoint(links[0].insideFeet);
            vaultDestination = house.transform.TransformPoint(links[0].outsideFeet);
            var gridRoot = new GameObject("Temporary authored window index");
            gridRoot.transform.SetParent(vaultFixture.transform, false); gridRoot.SetActive(false);
            var grid = gridRoot.AddComponent<AarisNearbyColliders>();
            Set(grid, "target", player.transform); Set(grid, "obstacles", new Collider[] { collision });
            Physics.SyncTransforms(); gridRoot.SetActive(true); Set(director, "nearbyColliders", grid);
            Vector3 heading = vaultDestination - start; heading.y = 0f; heading.Normalize();
            float frame = Mathf.Clamp(Time.deltaTime, .001f, .12f);
            float walk = Mathf.Min(.04f, 4.2f * frame);
            Vector3 before = start - heading * walk;
            // Configure the pre-step pose while the receiver is disabled,
            // then admit once. Do not teleport an already admitted CCT just
            // before claiming to test its ordinary collision-resolved step.
            ConfigureStage(9, before, heading, "visible-350m-authored-window-per-frame");
            Set(bot, "roamPauseUntil", float.MaxValue);
            Set(bot, "nextFarSimulation", Time.time + .35f);
            // Match the production-owned buffer capacity; pointCount limits
            // this injected pre-vault segment to its first two samples.
            // Later camera entry must still be able to reuse all 27 slots.
            var groundPath = new Vector3[27]; groundPath[0] = before; groundPath[1] = start;
            Set(bot, "virtualMotionPath", groundPath);
            Set(bot, "virtualMotionPoint", 1); Set(bot, "virtualMotionPointCount", 2);
            Set(bot, "virtualMotionSpeed", walk / frame); Set(bot, "virtualMotionFacing", heading);
            Set(bot, "virtualMotionActive", true); Set(bot, "lastMovementTime", Time.time - 1f);
            Call(bot, "AdvanceVisibleVirtualMotion", Time.time);
            // The baked path includes clearance. A visible controller spends
            // it in the native Move and launches from the actual floor.
            Vector3 launch = new Vector3(start.x, house.transform.position.y, start.z);
            Check((actor.transform.position - launch).magnitude < .002f,
                "Ground step before vault admission did not run: before=" + before.ToString("F5") +
                ", expected=" + launch.ToString("F5") + ", actual=" + actor.transform.position.ToString("F5") +
                ", frame=" + Time.deltaTime + ", activeVault=" + Get<bool>(bot, "groundWindowVaultActive") +
                ", virtual=" + Get<bool>(bot, "virtualBody") + ", enabledCC=" + capsule.enabled);
            Check((bool)Call(bot, "BeginGroundWindowVault", vaultTraversal, 0, true, Time.time),
                "Visible authored window vault admission failed");
            var arc = Get<AarisArchitecturalTraversal.VaultArc>(bot, "groundWindowArc");
            vaultDuration = arc.duration; vaultLaunchTime = Time.time;
            Call(bot, "AdvanceGroundWindowVault", Time.time, .35f, 350f * 350f);
            arc = Get<AarisArchitecturalTraversal.VaultArc>(bot, "groundWindowArc");
            report.visibleVaultLaunchHasNoDebt = arc.elapsed == 0f &&
                (actor.transform.position - launch).sqrMagnitude < .000001f;
            Check(report.visibleVaultLaunchHasNoDebt, "Same-frame ground movement plus vault spent time twice");
            // A temporarily unavailable physical receiver must not accumulate
            // time that is dumped on a visible virtual/body handoff.
            Call(bot, "SetSimulationBody", false); Call(bot, "SetNativeReceiverEnabled", false);
            Set(bot, "groundWindowVaultDebt", .6f);
            Call(bot, "AdvanceGroundWindowVault", Time.time, .035f, 350f * 350f);
            Check(Mathf.Abs(Get<float>(bot, "groundWindowVaultDebt") - .035f) < .00001f,
                "Missing physical receiver retained previous vault debt");
            Call(bot, "AdvanceGroundWindowVault", Time.time, .035f, 350f * 350f);
            Check(Mathf.Abs(Get<float>(bot, "groundWindowVaultDebt") - .035f) < .00001f,
                "Repeated blocked physical receiver accumulated visible vault debt");
            Check((actor.transform.position - launch).sqrMagnitude < .000001f,
                "Missing receiver moved an unsupported physical vault");
            Call(bot, "SetSimulationBody", true); Call(bot, "SetNativeReceiverEnabled", true);
            Call(bot, "AdvanceGroundWindowVault", Time.time, .35f, 350f * 350f);
            report.visibleVaultDebtDiscarded = Get<float>(bot, "groundWindowVaultDebt") == 0f &&
                Get<AarisArchitecturalTraversal.VaultArc>(bot, "groundWindowArc").elapsed == 0f;
            Check(report.visibleVaultDebtDiscarded, "Receiver handoff retained unspent visible vault debt");
            // Also seed an offscreen backlog before the next actual Update.
            Set(bot, "groundWindowVaultDebt", .6f);
            previousPosition = actor.transform.position; previousTime = Time.time;
            previousVaultElapsed = 0f; vaultFrames = vaultMovedFrames = 0;
            carryBrainDeadline = Get<float>(bot, "nextFarSimulation");
            lastBrainTime = Get<float>(bot, "lastSimulationTime");
        }

        private static void SampleVisibleVault()
        {
            float now = Time.time, seconds = now - previousTime;
            if (seconds <= 0f) return;
            var arc = Get<AarisArchitecturalTraversal.VaultArc>(bot, "groundWindowArc");
            bool active = Get<bool>(bot, "groundWindowVaultActive");
            Vector3 travel = actor.transform.position - previousPosition; travel.y = 0f;
            float nativeReceiver = VaultReceiverDistance(actor.transform.position);
            report.visibleVaultReceiverAligned &= Mathf.Abs(nativeReceiver - receiverRayBaseline) < .006f;
            Check(report.visibleVaultReceiverAligned, "Visible vault native receiver lag: " + nativeReceiver +
                " stationary=" + receiverRayBaseline);
            if (active && !Get<bool>(bot, "groundWindowVaultFalling"))
            {
                vaultFrames++; if (travel.sqrMagnitude > .00000001f) vaultMovedFrames++;
                float elapsed = arc.elapsed - previousVaultElapsed;
                bool bounded = elapsed <= Mathf.Min(seconds, .12f) + .0001f &&
                    travel.magnitude <= arc.horizontalVelocity.magnitude * Mathf.Min(seconds, .12f) + .015f;
                report.visibleVaultFrameBudget &= bounded;
                Check(bounded, "Visible vault caught up time in one rendered frame");
                Check((actor.transform.position - arc.FeetAt(arc.elapsed)).magnitude < .06f,
                    "Visible vault left its collision-checked trajectory");
                if (now < carryBrainDeadline)
                {
                    report.visibleVaultBrainClockPreserved &= Get<float>(bot, "lastSimulationTime") == lastBrainTime &&
                        Get<float>(bot, "nextFarSimulation") == carryBrainDeadline;
                    Check(report.visibleVaultBrainClockPreserved, "Visible vault advanced AI before its deadline");
                }
            }
            previousVaultElapsed = arc.elapsed; previousPosition = actor.transform.position; previousTime = now;
            if (active)
            {
                Check(now - vaultLaunchTime <= vaultDuration + 2f, "Visible vault stalled beyond expected landing");
                return;
            }
            report.visibleVaultCompleted = vaultFrames >= 8 && vaultMovedFrames >= vaultFrames * .85f &&
                !Get<bool>(bot, "groundWindowVaultAborted") &&
                (actor.transform.position - vaultDestination).magnitude < .18f;
            Check(report.visibleVaultCompleted, "Visible vault did not move continuously and land normally");
            report.stages[8].sampledFrames = vaultFrames; report.stages[8].movingFrames = vaultMovedFrames;
            Set(director, "nearbyColliders", null); vaultFixture.SetActive(false);
            BeginCameraCarry(false);
        }

        private static void BeginCameraCarry(bool fromPhysical)
        {
            player.transform.position = Vector3.zero;
            ConfigureStage(fromPhysical ? 11 : 10,
                new Vector3(0f, .08f, fromPhysical ? 154.6f : 250f), Vector3.forward,
                fromPhysical ? "physical-to-virtual-moving-boundary" : "camera-entry-carry-without-brain-debt");
            Set(bot, "horizontalVelocity", Vector3.forward * 4.2f);
            Set(bot, "nextFarSimulation", Time.time + .30f);
            Set(bot, "lastSimulationTime", Time.time - .05f);
            Set(bot, "nextVisualCheck", Time.time);
            Set(bot, "staggeredVisualDelay", 0f);
            Set(bot, "nextCameraProbe", Time.time);
            carryBrainDeadline = Get<float>(bot, "nextFarSimulation");
            lastBrainTime = Get<float>(bot, "lastSimulationTime");
            if (!fromPhysical)
            {
                Set(bot, "lastCameraRelevant", false); Set(bot, "lastMovementTime", Time.time - .35f);
                Set(bot, "smoothVirtualMotion", false); Set(bot, "virtualMotionActive", false);
                farProxy.SetActive(false); Call(bot, "SetNativeReceiverEnabled", false);
                report.receiverHiddenAndLayerRestored = !queryCapsule.enabled && actor.layer == authoredActorLayer;
                Check(report.receiverHiddenAndLayerRestored, "Hidden receiver kept its query shape or changed the authored layer");
                float attack = Get<float>(bot, "nextAttack"), think = Get<float>(bot, "nextThink");
                Vector3 before = actor.transform.position;
                Call(bot, "TickRival", Time.time, player.transform.position);
                report.cameraEntryCarriesWithoutBrainTick = Get<bool>(bot, "virtualMotionActive") &&
                    Get<float>(bot, "lastSimulationTime") == lastBrainTime &&
                    Get<float>(bot, "nextFarSimulation") == carryBrainDeadline &&
                    Get<float>(bot, "nextThink") == think && Get<float>(bot, "nextAttack") == attack &&
                    (actor.transform.position - before).sqrMagnitude < .000001f;
                if (!report.cameraEntryCarriesWithoutBrainTick)
                    Check(false, "Camera entry spent AI or failed to carry valid movement: path=" +
                        Get<bool>(bot, "virtualMotionActive") + ", smooth=" + Get<bool>(bot, "smoothVirtualMotion") +
                        ", camera=" + Get<bool>(bot, "lastCameraRelevant") +
                        ", capacity=" + (Get<Vector3[]>(bot, "virtualMotionPath")?.Length ?? 0) +
                        ", velocity=" + Get<Vector3>(bot, "horizontalVelocity") +
                        ", brain=" + Get<float>(bot, "lastSimulationTime") + "/" + lastBrainTime +
                        ", due=" + Get<float>(bot, "nextFarSimulation") + "/" + carryBrainDeadline +
                        ", think=" + Get<float>(bot, "nextThink") + "/" + think +
                        ", attack=" + Get<float>(bot, "nextAttack") + "/" + attack +
                        ", displacement=" + (actor.transform.position - before).ToString("F6"));
                report.receiverReactivatedWithoutMove = queryCapsule.enabled && actor.layer == 2 &&
                    Mathf.Abs(VaultReceiverDistance(actor.transform.position) - receiverRayBaseline) < .006f;
                Check(report.receiverReactivatedWithoutMove, "Camera entry failed to republish the retained hit receiver at its unchanged pose");
            }
            previousPosition = actor.transform.position; previousTime = began = Time.time;
            sampleFrames = movingFrames = 0; travelled = availableTravel = 0f;
        }

        private static void SampleCameraCarry()
        {
            float seconds = Time.time - previousTime;
            if (seconds <= 0f) return;
            Vector3 travel = actor.transform.position - previousPosition; travel.y = 0f;
            float step = travel.magnitude;
            Check(step <= 4.2f * Mathf.Min(seconds, .12f) + .015f,
                "Visibility/physical handoff spent carried movement again at the next AI tick");
            sampleFrames++; if (step > .0001f) movingFrames++;
            travelled += step; availableTravel += 4.2f * Mathf.Min(seconds, .12f);
            if (Time.time < carryBrainDeadline)
                Check(Get<float>(bot, "lastSimulationTime") == lastBrainTime &&
                    Get<float>(bot, "nextFarSimulation") == carryBrainDeadline,
                    "Movement entry changed the unchanged AI deadline");
            previousPosition = actor.transform.position; previousTime = Time.time;
            if (Time.time - began < 1.2f) return;
            bool continuous = movingFrames >= sampleFrames * .90f &&
                travelled >= availableTravel * .90f && travelled <= availableTravel * 1.04f + .02f;
            Check(continuous, "Camera/body transition stalled or double-spent elapsed movement");
            report.stages[phase - 1].sampledFrames = sampleFrames;
            report.stages[phase - 1].movingFrames = movingFrames;
            report.stages[phase - 1].metres = travelled;
            report.stages[phase - 1].availableMetres = availableTravel;
            if (phase == 10)
            {
                report.cameraEntryNoDebtAtNextTick = true;
                BeginCameraCarry(true);
            }
            else
            {
                report.physicalToVirtualCarriesWithoutHold = Get<bool>(bot, "virtualBody");
                Check(report.physicalToVirtualCarriesWithoutHold, "Physical boundary fixture did not become virtual");
                Application.targetFrameRate = 10;
                ConfigureStage(12, new Vector3(0f, .08f, 250f), Vector3.forward,
                    "visible-250m-ten-Hz-authored-flat-pace");
                Set(bot, "horizontalVelocity", Vector3.forward * 4.2f);
                Set(bot, "nextFarSimulation", Time.time);
            }
        }

        private static float VaultReceiverDistance(Vector3 feet)
        {
            // Ignore authored wall occlusion in this shape-publication probe;
            // preserve the same global native physics query and longitudinal
            // distance measurement, with no transform synchronization.
            Ray ray = new Ray(feet + Vector3.up * .9f + Vector3.back * .9f, Vector3.forward);
            int count = Physics.RaycastNonAlloc(ray, vaultReceiverHits, 1.8f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            Check(count < vaultReceiverHits.Length, "Saturated native vault receiver probe");
            for (int i = 0; i < count; i++)
                if (vaultReceiverHits[i].collider == queryCapsule) return vaultReceiverHits[i].distance;
            throw new InvalidOperationException("Native vault receiver missing at displayed pose");
        }

        private static void VerifyReceiverRetirement()
        {
            Call(bot, "SetNativeReceiverEnabled", false);
            Set(bot, "virtualBody", true);
            Set(bot, "receiverUnusedSince", Time.time);
            Call(bot, "RetireUnusedPhysicalReceiver", Time.time + 1f, 200f * 200f, false);
            Check(Get<CharacterController>(bot, "capsule") == capsule,
                "Retired the native receiver before its quiet dwell");
            Call(bot, "RetireUnusedPhysicalReceiver", Time.time + 7f, 200f * 200f, false);
            report.receiverRetiredCleanly = Get<CharacterController>(bot, "capsule") == null &&
                Get<object>(bot, "hitReceiver") == null && !queryCapsule.enabled && actor.layer == authoredActorLayer;
            Check(report.receiverRetiredCleanly, "Native receiver retirement retained a query body or changed the authored layer");
        }

        private static void VerifyLethalVehicleMove()
        {
            var fixture = new GameObject("Temporary lethal visible-rival contact");
            fixture.transform.SetParent(root.transform, false);
            var carRoot = new GameObject("Actual moving car"); carRoot.transform.SetParent(fixture.transform, false);
            Vector3 origin = new Vector3(-30f, 0f, 250f);
            carRoot.transform.position = origin + Vector3.up * .71f;
            var car = carRoot.AddComponent<AarisVehicleMotor>(); car.Configure("QA", 20f, 1250f);
            var body = carRoot.GetComponent<Rigidbody>(); body.useGravity = false;
            body.linearDamping = 0f; body.constraints = RigidbodyConstraints.FreezeRotation | RigidbodyConstraints.FreezePositionY;
            var victim = new GameObject("Real rival killed inside native Move", typeof(AarisOfflineHealth), typeof(CharacterController));
            victim.transform.SetParent(fixture.transform, false); victim.transform.position = origin + new Vector3(0f, .08f, 2.248f);
            var cc = victim.GetComponent<CharacterController>();
            cc.enabled = false;
            cc.height = 1.8f; cc.center = Vector3.up * .9f; cc.radius = .31f; cc.skinWidth = .05f;
            Component rival = victim.AddComponent(Bot);
            var hp = victim.GetComponent<AarisOfflineHealth>();
            ((Array)Get<object>(director, "rivals")).SetValue(rival, 1);
            Set(director, "activeRivals", Get<int>(director, "activeRivals") + 1);
            Call(rival, "Initialize", director, hp, player.transform, player.GetComponent<AarisOfflineHealth>(), 1);
            Set(hp, "current", 1f);
            var visible = new GameObject("Visible proxy signal"); visible.transform.SetParent(victim.transform, false);
            Set(rival, "farVisualRoot", visible); Set(rival, "lastCameraRelevant", true);
            Set(rival, "virtualBody", true); Call(rival, "EnsurePhysicalReceiver");
            CapsuleCollider lethalQuery = QueryCapsule(rival);
            int lethalAuthoredLayer = lethalQuery.gameObject.layer;
            Check(lethalQuery.enabled && victim.layer == 2, "Lethal vehicle fixture did not exercise the active query companion");
            Set(rival, "nextCameraProbe", float.MaxValue); Set(rival, "nextVisualCheck", float.MaxValue);
            Set(rival, "staggeredVisualDelay", float.MaxValue); Set(rival, "nextLootAt", float.MaxValue);
            Set(rival, "lastSimulationTime", Time.time - .35f); Set(rival, "nextFarSimulation", Time.time);
            Set(rival, "lastMovementTime", Time.time - .12f);
            Vector3 start = victim.transform.position;
            Set(rival, "virtualMotionPath", new[] { start, start + Vector3.back * .6f });
            Set(rival, "virtualMotionPoint", 1); Set(rival, "virtualMotionPointCount", 2);
            Set(rival, "virtualMotionSpeed", 4.2f); Set(rival, "virtualMotionFacing", Vector3.back);
            Set(rival, "virtualMotionActive", true);
            Call(director, "TrackRivalPosition", 1, rival, start);
            var witness = victim.AddComponent<AarisVehicleContactProbe>();
            float brain = Get<float>(rival, "lastSimulationTime"), due = Get<float>(rival, "nextFarSimulation");
            // ReceiveVehicleStrike applies the 420 ms attack lock before
            // ApplyImpactDamage publishes death inside CharacterController.Move.
            // Snapshot that callback separately from any later brain tick.
            float think = Get<float>(rival, "nextThink");
            float strikeEnd = Time.time + .42f;
            float expectedAttack = Mathf.Max(Get<float>(rival, "nextAttack"), strikeEnd);
            float attackAtDeath = float.NaN;
            hp.Died += _ => attackAtDeath = Get<float>(rival, "nextAttack");
            Physics.SyncTransforms(); body.linearVelocity = Vector3.forward * 10f;
            Call(rival, "TickRival", Time.time, player.transform.position);
            Vector3 deathPose = victim.transform.position;
            report.lethalVehicleControllerContacts = witness.ControllerContacts;
            Check(Get<float>(rival, "strikeUntil") == strikeEnd && attackAtDeath == expectedAttack,
                "Vehicle strike did not apply the expected attack lock before death");
            report.visibleVehicleDeathStopsTick = hp.IsDead && witness.ControllerContacts > 0 &&
                !((Behaviour)rival).enabled && !cc.enabled &&
                ((Array)Get<object>(director, "rivals")).GetValue(1) == null &&
                !Get<bool[]>(director, "rivalSpatialRegistered")[1] &&
                Get<float>(rival, "lastSimulationTime") == brain &&
                Get<float>(rival, "nextFarSimulation") == due && Get<float>(rival, "nextThink") == think &&
                Get<float>(rival, "nextAttack") == attackAtDeath;
            Check(report.visibleVehicleDeathStopsTick, "Lethal native vehicle contact continued the rival brain/motion");
            report.lethalReceiverDisabledAndLayerRestored = !lethalQuery.enabled && victim.layer == lethalAuthoredLayer;
            Check(report.lethalReceiverDisabledAndLayerRestored, "Lethal native vehicle contact left an active query receiver or wrong layer");
            Call(rival, "TickRival", Time.time, player.transform.position);
            Check(Get<float>(rival, "lastSimulationTime") == brain && Get<float>(rival, "nextFarSimulation") == due &&
                Get<float>(rival, "nextThink") == think && Get<float>(rival, "nextAttack") == attackAtDeath,
                "Dead rival advanced combat clocks on a subsequent tick");
            Check((victim.transform.position - deathPose).sqrMagnitude < .000001f,
                "Dead rival moved or re-entered its cached path");
            fixture.SetActive(false); Object.Destroy(fixture);
        }

        private static void VerifySurvivalDecisions()
        {
            bool savedVirtual = Get<bool>(bot, "virtualBody");
            Set(bot, "virtualBody", true); // Same production channel, deterministic clock inputs.
            Set(health, "current", 70f);
            float start = Time.time + 10f;
            Check((bool)Call(bot, "UpdateSurvivalHealing", start, actor.transform.position, false, false, false), "Heal did not begin");
            Call(bot, "UpdateSurvivalHealing", start + 3.9f, actor.transform.position, false, false, false);
            report.medkitWaits = health.CurrentHealth == 70f && Get<int>(bot, "medkits") == 1;
            Check(report.medkitWaits, "Medkit completed before four seconds");
            // Real health event must cancel, even when no attacker is supplied
            // (environmental damage); inventory remains available for a later attempt.
            health.ApplyDamage(5f, null);
            report.interruptedWithoutConsumption = Get<float>(bot, "healingUntil") == 0f && Get<int>(bot, "medkits") == 1;
            Check(report.interruptedWithoutConsumption, "Damage failed to cancel heal");
            report.quietOnly = !(bool)Call(bot, "UpdateSurvivalHealing", Time.time + 1f,
                actor.transform.position, false, false, false);
            Check(report.quietOnly, "Heal restarted under recent fire");
            start = Time.time + 3f;
            Call(bot, "UpdateSurvivalHealing", start, actor.transform.position, false, false, false);
            Call(bot, "UpdateSurvivalHealing", start + 4.01f, actor.transform.position, false, false, false);
            report.resumesAfterQuiet = health.CurrentHealth == 110f && Get<int>(bot, "medkits") == 0;
            Check(report.resumesAfterQuiet, "Successful heal consumed/restored incorrect amount");
            Set(health, "current", 70f); Set(bot, "medkits", 1);
            Call(bot, "UpdateSurvivalHealing", start + 5f, actor.transform.position, false, false, false);
            bool moved = (bool)Call(bot, "UpdateSurvivalHealing", start + 9.1f,
                actor.transform.position + Vector3.right, false, false, false);
            report.positionCancellation = !moved && health.CurrentHealth == 70f && Get<int>(bot, "medkits") == 1;
            Check(report.positionCancellation, "Movement completed a stale heal");
            Call(bot, "UpdateSurvivalHealing", start + 10f, actor.transform.position, true, false, false);
            Check(Get<float>(bot, "healingUntil") == 0f, "Investigation kept a heal active");

            float due = Get<float>(bot, "nextFarSimulation");
            Call(bot, "SetSimulationBody", false);
            report.presentationDoesNotSpendBrainTick = Get<float>(bot, "nextFarSimulation") == due;
            Check(report.presentationDoesNotSpendBrainTick, "Body handoff changed far brain clock");
            MethodInfo movement = Bot.GetMethod("MovementDelta", BindingFlags.Static | BindingFlags.NonPublic);
            report.duplicateMovementTimeRejected = (float)movement.Invoke(null, new object[] { 4f, 4f, .033f, false }) == 0f &&
                (float)movement.Invoke(null, new object[] { 4f, 3f, .033f, false }) <= .03301f;
            Check(report.duplicateMovementTimeRejected, "Movement debt leaked into physical frame");
            Set(bot, "virtualBody", savedVirtual); Set(bot, "healingUntil", 0f);
            Set(bot, "lastThreatAt", -1000f); Set(bot, "medkits", 1); Set(health, "current", 200f);
        }

        private static void Finish(bool ok, string reason)
        {
            if (SessionState.GetBool(Key + "Finish", false)) return;
            if (report == null) report = new Report { unity = Application.unityVersion };
            report.status = ok ? "passed" : "failed"; report.reason = reason;
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, "report.json"), JsonUtility.ToJson(report, true));
            SessionState.SetInt(Key + "Exit", ok ? 0 : 1);
            SessionState.SetBool(Key + "Finish", true);
            if (root != null) Object.Destroy(root);
            if (terrainData != null) Object.Destroy(terrainData);
            if (vaultGeometry != null) AarisBattleRoyaleHouseGeometry.Destroy(vaultGeometry);
            if (crowdGeometry != null) AarisBattleRoyaleHouseGeometry.Destroy(crowdGeometry);
            Debug.Log(ok ? "AARIS_BOT_SURVIVAL_PLAY_PASS" : "AARIS_BOT_SURVIVAL_PLAY_FAIL: " + reason);
            EditorApplication.isPlaying = false;
        }
    }
}
#endif
