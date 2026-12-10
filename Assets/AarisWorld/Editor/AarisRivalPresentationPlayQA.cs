#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Playables;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>Photographs the production rival in real Play Mode. The disposable
    /// daylight floor isolates rig proportions and weapon/contact pose; it is not
    /// a saved-map render or an Android performance measurement.</summary>
    [InitializeOnLoad]
    public static class AarisRivalPresentationPlayQA
    {
        private const string Key = "AarisRivalPresentationPlayQA";
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        private static readonly Type Bot = typeof(AarisOfflineBRDirector).Assembly.GetType("Aaris.MapReview.AarisOfflineRival", true);
        private static GameObject root, actor, player;
        private static Component bot;
        private static AarisOfflineBRDirector director;
        private static Animator animator;
        private static Camera camera;
        private static int phase, lastFrame = -1, stageFrames;
        private static float began, sampledDistance, sampledSeconds;
        private static Vector3 previousPosition;
        private static Quaternion firstThigh;
        private static float maximumThighChange;
        private static bool leftWasPlanted, rightWasPlanted;
        private static Vector3 leftPlantGoal, rightPlantGoal, leftPlantStart, rightPlantStart;
        private static uint observedRunBins;
        private static uint diagnosticRunBins;
        private static Report report;
        private static readonly List<Material> ownedMaterials = new List<Material>();
        private static readonly Stack<System.Collections.IEnumerator> prewarmStack = new Stack<System.Collections.IEnumerator>();
        private static AsyncOperation prewarmOperation;

        [Serializable] private sealed class Pose
        {
            public string name;
            public Vector3 actorPosition, leftFoot, rightFoot, head, leftHand, rightHand;
            public Vector3 modelLocalScale, modelLocalPosition, actorForward, weaponForward;
            public Vector3 leftGripPosition, rightGripPosition;
            public float humanScale, skinHeight, skinLowestY;
            public float headAboveAnkles, leftGripError = -1f, rightGripError = -1f;
            public bool actualPlayMode, heldWeapon, poseReady, weaponRootExists;
            public string carriedGun;
            public int heldGunParts, heldGunDraws, heldGunTriangles;
            public int contactDrawCount;
            public float smallestContactWidth;
        }
        [Serializable] private sealed class Report
        {
            public string status = "RUNNING", reason, unity;
            public string scope = "Actual production AarisOfflineRival Initialize/Update and Humanoid graph in Editor Play Mode, controlled daylight floor. No authored scene changes. Not Android timing or full-map evidence.";
            public int movingFrames;
            public float travelledMetres, sampledSeconds, measuredSpeed, maximumThighChangeDegrees;
            public float muzzleFlashError = -1f, casingPortError = -1f;
            public bool corpseFalls, corpseLegsSettled, corpseGraphReleased;
            public bool supportedRunningPose;
            public float runningSupportGap, runningInstantaneousSpeed, runningPhaseAtCapture;
            public float lowestObservedRunningSoleGap = 999f, corpseHighestAnkleAboveGround;
            public float highestObservedRunningSoleGap = -999f;
            public float calibratedRunGroundOffset, loadingRunCycleMinimumGap, loadingRunCycleMaximumGap;
            public float loadingRunRawMinimumGap, loadingRunRawMaximumGap;
            public float calibratedLeftAnkle, calibratedRightAnkle;
            public int loadingRunSamples, observedRunPhaseBins, plantedFootSamples;
            public float maximumPlantedFootDrift;
            public float maximumLockedPlantOverreach, maximumLockedPlantResidual;
            public int completedProductionPoseFrames;
            public bool weaponLayoutsReady;
            public int weaponLayoutCount, weaponPartCapacity;
            public string runClip;
            public float runSeconds, strideMetres;
            public List<ArtProfile> art = new List<ArtProfile>();
            public List<Pose> poses = new List<Pose>();
            public List<string> poseFailures = new List<string>();
            public List<PhaseSample> completedRunPhases = new List<PhaseSample>(32);
        }
        [Serializable] private sealed class PhaseSample
        {
            public float phase, blend, speed, rawGap, fittedGap, completedGap, rawRootY, fittedRootY;
            public Vector3 hips, leftFoot, rightFoot;
            public float leftReach, rightReach, leftLength, rightLength, leftResidual, rightResidual;
            public bool leftLocked, rightLocked;
        }
        [Serializable] private sealed class ArtProfile
        {
            public string resource;
            public int vertices, triangles, renderers, materialSlots, distinctMaterials;
            public List<string> parts = new List<string>();
        }
        private static bool ExpectUpgrade => Environment.GetEnvironmentVariable("AARIS_RIVAL_QA_EXPECT_UPGRADE") == "1";
        private static string DirectoryPath
        {
            get
            {
                string path = Environment.GetEnvironmentVariable("AARIS_GAMEPLAY_QA_OUT");
                path = Path.GetFullPath(string.IsNullOrEmpty(path)
                    ? Path.Combine(Path.GetTempPath(), "aaris-rival-presentation-play") : path);
                if (!path.StartsWith("/tmp/", StringComparison.Ordinal))
                    throw new InvalidOperationException("QA_OUTPUT_MUST_BE_UNDER_TMP");
                return path;
            }
        }
        static AarisRivalPresentationPlayQA() { EditorApplication.update += Tick; }
        public static void Capture()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new InvalidOperationException("IDLE_BATCH_EDITOR_REQUIRED");
            Directory.CreateDirectory(DirectoryPath);
            SessionState.SetBool(Key, true); SessionState.SetBool(Key + "Finish", false);
            SessionState.SetInt(Key + "Exit", 1);
            SessionState.SetFloat(Key + "Deadline", (float)EditorApplication.timeSinceStartup + 180f);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorApplication.isPlaying = true;
        }
        private static FieldInfo Field(object value, string name) => value.GetType().GetField(name, Hidden) ?? throw new MissingFieldException(value.GetType().Name, name);
        private static void Set(object value, string name, object data) => Field(value, name).SetValue(value, data);
        private static T Get<T>(object value, string name) => (T)Field(value, name).GetValue(value);
        private static object Call(object value, string name, params object[] args) => (value.GetType().GetMethod(name, Hidden) ?? throw new MissingMethodException(value.GetType().Name, name)).Invoke(value, args);
        private static void Require(bool pass, string reason) { if (!pass) throw new InvalidOperationException(reason); }

        private static void Tick() => Advance(false);
        private static void SampleCompletedFrame() => Advance(true);

        private static void Advance(bool completedFrame)
        {
            if (!SessionState.GetBool(Key, false)) return;
            if (SessionState.GetBool(Key + "Finish", false))
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Key, false);
                EditorApplication.Exit(SessionState.GetInt(Key + "Exit", 1)); return;
            }
            if (EditorApplication.timeSinceStartup > SessionState.GetFloat(Key + "Deadline", 0f)) { Finish(false, "PLAY_MODE_TIMEOUT"); return; }
            if (!EditorApplication.isPlaying || Time.frameCount <= 0) return;
            // Editor update owns loading/session transitions only. The late
            // observer runs after the real rival's pose and foot solver, not
            // after a second artificial production solve just for the test.
            if ((phase >= 1) != completedFrame || Time.frameCount == lastFrame) return;
            lastFrame = Time.frameCount;
            try
            {
                if (phase == 0) { Begin(); return; }
                if (phase == -1) { AdvancePrewarm(); return; }
                Require(actor != null && (phase >= 4 || animator != null), "PRODUCTION_RIG_MISSING");
                if (ExpectUpgrade && phase <= 2)
                {
                    Require(Get<int>(bot, "rivalPoseAppliedFrame") == Time.frameCount,
                        "POSE_SAMPLE_MUST_FOLLOW_THIS_FRAMES_PRODUCTION_LATEUPDATE");
                    report.completedProductionPoseFrames++;
                }
                // Keep the actual production actor camera-visible while its real
                // Update follows the fixed route. No direct Transform movement.
                camera.transform.position = actor.transform.position + new Vector3(2.1f, 1.35f, 3.5f);
                camera.transform.LookAt(actor.transform.position + Vector3.up * .95f);
                director.TickDormantRivals(Time.time);
                stageFrames++;
                if (phase == 1 && stageFrames >= 45)
                {
                    CapturePose("front-held", new Vector3(0f, 1.5f, 3.9f), .95f);
                    CapturePose("three-quarter-held", new Vector3(2.1f, 1.6f, 3.6f), .95f);
                    CapturePose("side-held", new Vector3(3.4f, 1.05f, .1f), .95f);
                    CapturePose("close-held", new Vector3(1.45f, 1.48f, 2.05f), 1.18f);
                    Set(bot, "roamPoint", actor.transform.position + Vector3.forward * 60f);
                    Set(bot, "roamPauseUntil", 0f);
                    Set(bot, "roamPace", 4.2f);
                    Set(bot, "horizontalVelocity", Vector3.zero);
                    firstThigh = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg).localRotation;
                    previousPosition = actor.transform.position; began = Time.time;
                    stageFrames = 0; phase = 2; return;
                }
                if (phase == 2)
                {
                    Vector3 travel = actor.transform.position - previousPosition; travel.y = 0f;
                    sampledDistance += travel.magnitude;
                    if (travel.sqrMagnitude > .000001f) report.movingFrames++;
                    previousPosition = actor.transform.position;
                    report.travelledMetres = sampledDistance; report.sampledSeconds = Time.time - began;
                    report.measuredSpeed = sampledDistance / Mathf.Max(.001f, report.sampledSeconds);
                    maximumThighChange = Mathf.Max(maximumThighChange, Quaternion.Angle(firstThigh,
                        animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg).localRotation));
                    float supportGap = 0f, instantaneousSpeed = travel.magnitude / Mathf.Max(.0001f, Time.deltaTime);
                    if (ExpectUpgrade)
                    {
                        supportGap = Mathf.Min(
                            animator.GetBoneTransform(HumanBodyBones.LeftFoot).position.y - Get<float>(bot, "rivalLeftAnkleClearance"),
                            animator.GetBoneTransform(HumanBodyBones.RightFoot).position.y - Get<float>(bot, "rivalRightAnkleClearance"));
                        report.lowestObservedRunningSoleGap = Mathf.Min(report.lowestObservedRunningSoleGap, supportGap);
                        report.highestObservedRunningSoleGap = Mathf.Max(report.highestObservedRunningSoleGap, supportGap);
                        int bin = Mathf.Clamp((int)(Get<float>(bot, "rivalTravelPhase") * 32f), 0, 31);
                        uint bit = 1u << bin;
                        if ((observedRunBins & bit) == 0u) { observedRunBins |= bit; report.observedRunPhaseBins++; }
                        MeasurePlantedFoot("rivalLeftPlantLocked", "rivalLeftPlant", HumanBodyBones.LeftFoot,
                            HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg,
                            ref leftWasPlanted, ref leftPlantGoal, ref leftPlantStart);
                        MeasurePlantedFoot("rivalRightPlantLocked", "rivalRightPlant", HumanBodyBones.RightFoot,
                            HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg,
                            ref rightWasPlanted, ref rightPlantGoal, ref rightPlantStart);
                        if (Time.time - began > 1.1f && (diagnosticRunBins & bit) == 0u)
                        { diagnosticRunBins |= bit; RecordCompletedPhase(supportGap); }
                        if (Time.time - began > 3.2f)
                            throw new InvalidOperationException("REAL_RUNNING_SUPPORT_PHASE_NOT_OBSERVED");
                    }
                    // Keep the production actor moving until an actual stance
                    // phase passes the camera. Do not freeze/pose its limbs to
                    // make a photograph: travel and stride continue to advance.
                    bool supportPhase = !ExpectUpgrade || (supportGap < .03f && supportGap > -.08f && instantaneousSpeed > 2f);
                    if (Time.time - began > 1.1f && stageFrames >= 30 && supportPhase)
                    {
                        sampledSeconds = Time.time - began;
                        report.supportedRunningPose = supportPhase;
                        report.runningSupportGap = supportGap;
                        report.runningInstantaneousSpeed = instantaneousSpeed;
                        if (ExpectUpgrade) report.runningPhaseAtCapture = Get<float>(bot, "rivalTravelPhase");
                        CapturePose("running-front", new Vector3(2.2f, 1.3f, 4.0f), 1.0f);
                        CapturePose("running-side", new Vector3(4.3f, 1.5f, .65f), 1.0f);
                        report.travelledMetres = sampledDistance; report.sampledSeconds = sampledSeconds;
                        report.measuredSpeed = sampledDistance / Mathf.Max(.001f, sampledSeconds);
                        report.maximumThighChangeDegrees = maximumThighChange;
                        Require(report.movingFrames >= 20 && sampledDistance > 1f && maximumThighChange > 8f, "REAL_RUNNING_POSE_NOT_OBSERVED");
                        if (!ExpectUpgrade) { Finish(true, "ACTUAL_RIVAL_PLAYMODE_PHOTOS"); return; }
                        Require(report.plantedFootSamples >= 2 && report.maximumPlantedFootDrift < .035f,
                            "PLANTED_RUNNING_FOOT_MUST_REMAIN_STILL_IN_WORLD_SPACE");
                        Require(report.poseFailures.Count == 0, string.Join("; ", report.poseFailures));
                        VerifyHeldGunfire();
                        actor.GetComponent<AarisOfflineHealth>().ApplyDamage(10000f, null);
                        Require(actor.GetComponent<AarisOfflineHealth>().IsDead && !((Behaviour)bot).enabled,
                            "DEATH_MUST_STOP_AI_IMMEDIATELY");
                        began = Time.time; stageFrames = 0; phase = 3; return;
                    }
                }
                if (phase == 3 && Time.time - began > .9f)
                {
                    Transform hips = animator.GetBoneTransform(HumanBodyBones.Hips);
                    report.corpseFalls = hips.position.y < actor.transform.position.y + .4f;
                    Require(report.corpseFalls, "CORPSE_DID_NOT_REACH_GROUND");
                    report.corpseHighestAnkleAboveGround = Mathf.Max(
                        animator.GetBoneTransform(HumanBodyBones.LeftFoot).position.y,
                        animator.GetBoneTransform(HumanBodyBones.RightFoot).position.y) - Get<Vector3>(bot, "rivalDeathGround").y;
                    report.corpseLegsSettled = report.corpseHighestAnkleAboveGround < .30f;
                    if (!report.corpseLegsSettled) report.poseFailures.Add("CORPSE_RUNNING_LEGS_DID_NOT_SETTLE");
                    CapturePose("fallen-side", new Vector3(2.7f, 1.7f, 3f), .4f);
                    phase = 4;
                }
                if (phase == 4 && Time.time - began > 3.4f)
                {
                    PlayableGraph retiredGraph = Get<PlayableGraph>(bot, "graph");
                    report.corpseGraphReleased = !retiredGraph.IsValid() &&
                        Get<Animator>(bot, "detailedAnimator") == null && !actor.activeSelf;
                    Require(report.corpseGraphReleased, "CORPSE_GRAPH_STILL_OWNS_RECYCLED_ANIMATOR");
                    Require(report.poseFailures.Count == 0, string.Join("; ", report.poseFailures));
                    Finish(true, "ACTUAL_RIVAL_PLAYMODE_PHOTOS_AND_POSE_LIFECYCLE");
                }
            }
            catch (Exception ex)
            {
                Exception cause = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                Finish(false, cause.GetType().Name + ": " + cause.Message);
            }
        }

        private static void MeasurePlantedFoot(string lockField, string goalField, HumanBodyBones bone,
            HumanBodyBones thighBone, HumanBodyBones shinBone,
            ref bool previouslyLocked, ref Vector3 previousGoal, ref Vector3 start)
        {
            bool locked = Get<bool>(bot, lockField);
            Vector3 goal = Get<Vector3>(bot, goalField);
            Vector3 position = animator.GetBoneTransform(bone).position;
            if (locked)
            {
                Vector3 hip = animator.GetBoneTransform(thighBone).position;
                Vector3 knee = animator.GetBoneTransform(shinBone).position;
                float reach = Vector3.Distance(hip, knee) + Vector3.Distance(knee, position) - .008f;
                report.maximumLockedPlantOverreach = Mathf.Max(report.maximumLockedPlantOverreach,
                    Vector3.Distance(hip, goal) - reach);
                report.maximumLockedPlantResidual = Mathf.Max(report.maximumLockedPlantResidual,
                    Vector3.Distance(position, goal));
            }
            if (locked && previouslyLocked && (goal - previousGoal).sqrMagnitude < .000001f)
            {
                Vector3 drift = position - start; drift.y = 0f;
                report.maximumPlantedFootDrift = Mathf.Max(report.maximumPlantedFootDrift, drift.magnitude);
                report.plantedFootSamples++;
            }
            else start = position;
            previouslyLocked = locked; previousGoal = goal;
        }

        private static void RecordCompletedPhase(float gap)
        {
            Vector3 left = animator.GetBoneTransform(HumanBodyBones.LeftFoot).position;
            Vector3 right = animator.GetBoneTransform(HumanBodyBones.RightFoot).position;
            Vector3 leftHip = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg).position;
            Vector3 rightHip = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg).position;
            Vector3 leftKnee = animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg).position;
            Vector3 rightKnee = animator.GetBoneTransform(HumanBodyBones.RightLowerLeg).position;
            Vector3 leftGoal = Get<Vector3>(bot, "rivalLeftPlant"), rightGoal = Get<Vector3>(bot, "rivalRightPlant");
            report.completedRunPhases.Add(new PhaseSample
            {
                phase = Get<float>(bot, "rivalTravelPhase"), blend = Get<float>(bot, "visualBlend"), speed = Get<float>(bot, "rivalActualSpeed"),
                rawGap = Get<float>(bot, "rivalPoseRawFootGap"), fittedGap = Get<float>(bot, "rivalPoseFittedFootGap"), completedGap = gap,
                rawRootY = Get<Vector3>(bot, "rivalPoseRawRootPosition").y,
                fittedRootY = Get<Vector3>(bot, "rivalPoseFittedRootPosition").y,
                hips = animator.GetBoneTransform(HumanBodyBones.Hips).position, leftFoot = left, rightFoot = right,
                leftLocked = Get<bool>(bot, "rivalLeftPlantLocked"), rightLocked = Get<bool>(bot, "rivalRightPlantLocked"),
                leftReach = Vector3.Distance(leftHip, leftGoal), rightReach = Vector3.Distance(rightHip, rightGoal),
                leftLength = Vector3.Distance(leftHip, leftKnee) + Vector3.Distance(leftKnee, left),
                rightLength = Vector3.Distance(rightHip, rightKnee) + Vector3.Distance(rightKnee, right),
                leftResidual = Vector3.Distance(left, leftGoal), rightResidual = Vector3.Distance(right, rightGoal)
            });
        }

        private static void Begin()
        {
            Require(SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "NATIVE_GRAPHICS_REQUIRED");
            report = new Report { unity = Application.unityVersion };
            Time.timeScale = 1f; QualitySettings.vSyncCount = 0; Application.targetFrameRate = 60;
            root = new GameObject("Temporary actual rival portrait fixture");
            root.AddComponent<AarisRivalPoseFrameObserver>().Completed = SampleCompletedFrame;
            var ground = GameObject.CreatePrimitive(PrimitiveType.Cube);
            ground.name = "Neutral native support"; ground.transform.SetParent(root.transform, false);
            ground.transform.position = new Vector3(0f, -.1f, 25f); ground.transform.localScale = new Vector3(50f, .2f, 120f);
            var material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            material.SetColor("_BaseColor", new Color(.29f, .32f, .29f)); material.SetFloat("_Smoothness", .1f);
            ownedMaterials.Add(material); ground.GetComponent<Renderer>().sharedMaterial = material;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(.58f, .65f, .73f);
            RenderSettings.ambientEquatorColor = new Color(.38f, .42f, .46f);
            RenderSettings.ambientGroundColor = new Color(.23f, .24f, .23f);
            RenderSettings.ambientIntensity = 1f; RenderSettings.fog = false;
            var sun = new GameObject("Neutral daylight").AddComponent<Light>();
            sun.transform.SetParent(root.transform, false); sun.type = LightType.Directional;
            sun.color = new Color(1f, .97f, .91f); sun.intensity = 1.25f;
            sun.shadows = LightShadows.Soft; sun.transform.rotation = Quaternion.Euler(42f, -32f, 0f); RenderSettings.sun = sun;
            player = new GameObject("QA reference player", typeof(AarisOfflineHealth), typeof(AarisOfflineMatchEnd));
            player.transform.SetParent(root.transform, false); player.transform.position = new Vector3(0f, 0f, -20f);
            camera = new GameObject("Actual rival portrait camera").AddComponent<Camera>();
            camera.transform.SetParent(root.transform, false); camera.tag = "MainCamera";
            camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.18f, .23f, .29f);
            camera.nearClipPlane = .04f; camera.farClipPlane = 150f; camera.fieldOfView = 34f;
            camera.aspect = 1f; camera.allowHDR = false;
            camera.transform.position = new Vector3(0f, 1.1f, 3.4f); camera.transform.LookAt(Vector3.up * .95f);
            director = root.AddComponent<AarisOfflineBRDirector>(); director.enabled = false;
            Set(director, "player", player.transform); Set(director, "playerHealth", player.GetComponent<AarisOfflineHealth>());
            Set(director, "matchEnd", player.GetComponent<AarisOfflineMatchEnd>());
            Set(director, "started", true); Set(director, "radius", 100000f); Set(director, "center", Vector2.zero);
            Set(director, "cachedRivalCamera", camera);
            Require(AarisWeaponCatalog.TryLoad(), "WEAPON_CATALOG_UNAVAILABLE");
            ProfileArt("AarisCharacters/Primary/RealisticSoldier/RealisticSoldier");
            ProfileArt("AarisCharacters/Primary/TacticalSoldier/TacticalSoldier");
            // Compatible with the pre-fix production source as well. The
            // upgraded helper performs this work during real match loading;
            // here preparation is outside the running-pose sampling window.
            MethodInfo prewarmMethod = typeof(AarisOfflineBRDirector).GetMethod("PrewarmRivalHeldWeapons", Hidden);
            if (prewarmMethod != null)
            {
                prewarmStack.Push((System.Collections.IEnumerator)prewarmMethod.Invoke(director, null));
                phase = -1;
                return;
            }
            CreateActor();
        }

        private static void AdvancePrewarm()
        {
            if (prewarmOperation != null && !prewarmOperation.isDone) return;
            prewarmOperation = null;
            // Execute nested coroutine work, preserving each genuine frame
            // yield. Native teardown and streaming slots get their frame;
            // loading cannot become an unbounded synchronous polling loop.
            for (int transition = 0; transition < 16; transition++)
            {
                if (prewarmStack.Count == 0) { CreateActor(); return; }
                System.Collections.IEnumerator current = prewarmStack.Peek();
                if (!current.MoveNext()) { prewarmStack.Pop(); continue; }
                if (current.Current is System.Collections.IEnumerator nested)
                { prewarmStack.Push(nested); continue; }
                prewarmOperation = current.Current as AsyncOperation;
                if (current.Current != null && prewarmOperation == null)
                    throw new InvalidOperationException("UNSUPPORTED_PREWARM_YIELD");
                return;
            }
        }

        private static void CreateActor()
        {
            FieldInfo ready = typeof(AarisOfflineBRDirector).GetField("rivalWeaponLayoutsReady", Hidden);
            if (ready != null)
            {
                report.weaponLayoutsReady = (bool)ready.GetValue(director);
                report.weaponPartCapacity = Get<int>(director, "rivalWeaponPartCapacity");
                report.weaponLayoutCount = ((System.Collections.IDictionary)Get<object>(director, "rivalWeaponLayouts")).Count;
            }
            if (director.GetType().GetField("rivalRunCalibrationSamples", Hidden) != null)
            {
                report.loadingRunSamples = Get<int>(director, "rivalRunCalibrationSamples");
                report.loadingRunCycleMinimumGap = Get<float>(director, "rivalRunCycleMinimumGap");
                report.loadingRunCycleMaximumGap = Get<float>(director, "rivalRunCycleMaximumGap");
                if (director.GetType().GetField("rivalRunRawCycleMinimumGap", Hidden) != null)
                {
                    report.loadingRunRawMinimumGap = Get<float>(director, "rivalRunRawCycleMinimumGap");
                    report.loadingRunRawMaximumGap = Get<float>(director, "rivalRunRawCycleMaximumGap");
                }
                report.calibratedLeftAnkle = Get<float>(director, "rivalIdleLeftAnkle");
                report.calibratedRightAnkle = Get<float>(director, "rivalIdleRightAnkle");
                report.calibratedRunGroundOffset = Get<float>(director, "rivalRunGroundOffset");
                if (ExpectUpgrade) Require(report.loadingRunSamples == 32, "COMPLETE_NATIVE_RUN_CALIBRATION_REQUIRED");
            }
            actor = new GameObject("Actual production rival", typeof(AarisOfflineHealth));
            actor.transform.SetParent(root.transform, false); actor.transform.position = Vector3.up * .06f;
            bot = actor.AddComponent(Bot);
            ((Array)Get<object>(director, "rivals")).SetValue(bot, 0);
            Call(bot, "Initialize", director, actor.GetComponent<AarisOfflineHealth>(), player.transform, player.GetComponent<AarisOfflineHealth>(), 0);
            Set(bot, "carriedGun", AarisWeaponCatalog.Get("AssaultRifle")); Set(bot, "carriedMagazine", 30); Set(bot, "carriedReserve", 90);
            Set(bot, "nextThink", float.MaxValue); Set(bot, "nextLootAt", float.MaxValue);
            Set(bot, "nextVisualCheck", float.MaxValue); Set(bot, "staggeredVisualDelay", float.MaxValue);
            Set(bot, "nextCameraProbe", float.MaxValue); Set(bot, "lastCameraRelevant", true);
            Set(bot, "nextArchitecturalRouteAt", float.MaxValue); Set(bot, "nextSeparationAt", float.MaxValue);
            Set(bot, "roamPoint", Vector3.zero); Set(bot, "roamPauseUntil", float.MaxValue);
            Set(bot, "roamUntil", float.MaxValue); Set(bot, "measureProgressAt", float.MaxValue);
            Call(bot, "SetDetailedRenderVisibility", true);
            animator = Get<Animator>(bot, "detailedAnimator");
            Require(animator != null && animator.isHuman, "NATIVE_HUMANOID_UNAVAILABLE");
            AnimationClip run = Get<AnimationClip>(director, "rivalRun");
            report.runClip = run != null ? run.name : "none";
            if (Bot.GetField("rivalStrideMetres", Hidden) != null)
            {
                report.strideMetres = Get<float>(bot, "rivalStrideMetres");
                report.runSeconds = Get<float>(bot, "rivalRunSeconds");
            }
            Set(director, "activeRivals", 1);
            Physics.SyncTransforms(); phase = 1; stageFrames = 0;
        }

        private static void CapturePose(string name, Vector3 eyeOffset, float targetHeight)
        {
            Vector3 origin = actor.transform.position;
            camera.transform.position = origin + eyeOffset; camera.transform.LookAt(origin + Vector3.up * targetHeight);
            var pose = new Pose { name = name, actorPosition = origin, actualPlayMode = Application.isPlaying };
            pose.leftFoot = animator.GetBoneTransform(HumanBodyBones.LeftFoot).position;
            pose.rightFoot = animator.GetBoneTransform(HumanBodyBones.RightFoot).position;
            pose.leftHand = animator.GetBoneTransform(HumanBodyBones.LeftHand).position;
            pose.rightHand = animator.GetBoneTransform(HumanBodyBones.RightHand).position;
            pose.head = animator.GetBoneTransform(HumanBodyBones.Head).position;
            pose.headAboveAnkles = pose.head.y - Mathf.Min(pose.leftFoot.y, pose.rightFoot.y);
            GameObject model = Get<GameObject>(bot, "visualRoot");
            pose.actorForward = actor.transform.forward;
            pose.modelLocalScale = model.transform.localScale;
            pose.modelLocalPosition = model.transform.localPosition;
            pose.humanScale = animator.humanScale;
            MeasureSkin(model, out pose.skinHeight, out pose.skinLowestY);
            Transform weapon = actor.transform.Find("Rival held weapon");
            pose.heldWeapon = weapon != null && weapon.gameObject.activeInHierarchy;
            pose.weaponRootExists = weapon != null;
            FieldInfo readyPose = Bot.GetField("rivalPoseReady", Hidden);
            pose.poseReady = readyPose != null && (bool)readyPose.GetValue(bot);
            AarisWeaponSpec carried = Get<AarisWeaponSpec>(bot, "carriedGun");
            pose.carriedGun = carried != null ? carried.id : "none";
            if (pose.heldWeapon)
            {
                Transform left = weapon.Find("Support grip"), right = weapon.Find("Trigger grip");
                pose.weaponForward = weapon.forward;
                if (left != null) { pose.leftGripPosition = left.position; pose.leftGripError = Vector3.Distance(pose.leftHand, left.position); }
                if (right != null) { pose.rightGripPosition = right.position; pose.rightGripError = Vector3.Distance(pose.rightHand, right.position); }
                object layout = Get<object>(bot, "rivalWeaponLayout");
                Mesh[] meshes = Get<Mesh[]>(layout, "meshes");
                Material[][] materials = Get<Material[][]>(layout, "materials");
                pose.heldGunParts = meshes.Length;
                for (int part = 0; part < meshes.Length; part++)
                {
                    int count = Mathf.Min(meshes[part].subMeshCount, materials[part].Length);
                    for (int submesh = 0; submesh < count; submesh++)
                    {
                        if (materials[part][submesh] == null) continue;
                        pose.heldGunDraws++; pose.heldGunTriangles += (int)meshes[part].GetIndexCount(submesh) / 3;
                    }
                }
            }
            if (ExpectUpgrade)
            {
                if (!pose.heldWeapon) report.poseFailures.Add(name + ": VISIBLE_HELD_WEAPON_REQUIRED");
                if (!(pose.leftGripError >= 0f && pose.leftGripError < .09f && pose.rightGripError >= 0f && pose.rightGripError < .09f))
                    report.poseFailures.Add(name + ": TWO_HAND_GRIP_MISALIGNED");
                if (name == "front-held" || name == "side-held" || name == "three-quarter-held")
                {
                    if (!(pose.skinHeight > 1.65f && pose.skinHeight < 1.92f))
                        report.poseFailures.Add(name + ": ACTUAL_IDLE_SKIN_HEIGHT_NOT_HUMAN_SCALE");
                    if (!(Mathf.Min(pose.leftFoot.y, pose.rightFoot.y) - origin.y < .19f))
                        report.poseFailures.Add(name + ": IDLE_BOOTS_FLOATING");
                }
                if (name.StartsWith("running-", StringComparison.Ordinal) &&
                    !(pose.skinLowestY > -.04f && pose.skinLowestY < .085f))
                    report.poseFailures.Add(name + ": CAPTURED_RUNNING_BOOT_NOT_ON_SUPPORT");
            }
            var target = RenderTexture.GetTemporary(960, 960, 24, RenderTextureFormat.ARGB32);
            var previous = RenderTexture.active; var previousTarget = camera.targetTexture;
            var pixels = new Texture2D(960, 960, TextureFormat.RGB24, false);
            // Snapshot the actual completed Play Mode pose. A render request
            // may invoke native Animator culling: freeze evaluation during
            // this single snapshot so the second camera sees the same bones.
            PlayableGraph poseGraph = Get<PlayableGraph>(bot, "graph");
            bool graphWasPlaying = poseGraph.IsValid() && poseGraph.IsPlaying();
            bool animatorWasEnabled = animator.enabled;
            if (graphWasPlaying) poseGraph.Stop();
            animator.enabled = false;
            try
            {
                camera.targetTexture = target;
                // Direct mesh submissions are frame-local. Re-submit the
                // real production gun/contact draw at this current pose for
                // the offscreen camera; no animation/position is manufactured.
                MethodInfo drawWeapon = Bot.GetMethod("DrawRivalHeldWeapon", Hidden);
                if (drawWeapon != null) drawWeapon.Invoke(bot, null);
                object contacts = Get<object>(director, "rivalPresentation");
                if (contacts != null)
                {
                    Call(contacts, "Draw", camera, Time.time);
                    pose.contactDrawCount = (int)contacts.GetType().GetProperty("LastDrawCount", Hidden).GetValue(contacts);
                    Matrix4x4[] matrices = Get<Matrix4x4[]>(contacts, "drawMatrices");
                    pose.smallestContactWidth = pose.contactDrawCount > 0 ? float.PositiveInfinity : 0f;
                    for (int i = 0; i < pose.contactDrawCount; i++)
                        pose.smallestContactWidth = Mathf.Min(pose.smallestContactWidth, matrices[i].lossyScale.x);
                }
                if (ExpectUpgrade && (name == "front-held" || name == "three-quarter-held") &&
                    (pose.contactDrawCount < 2 || pose.smallestContactWidth < .15f))
                    report.poseFailures.Add(name + ": PLANTED_BOOT_CONTACT_SHADOW_MISSING");
                var request = new RenderPipeline.StandardRequest { destination = target };
                if (GraphicsSettings.currentRenderPipeline != null)
                {
                    Require(RenderPipeline.SupportsRenderRequest(camera, request), "PIPELINE_RENDER_REQUEST_UNSUPPORTED");
                    RenderPipeline.SubmitRenderRequest(camera, request);
                }
                else camera.Render();
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, 960, 960), 0, 0); pixels.Apply();
                File.WriteAllBytes(Path.Combine(DirectoryPath, name + ".png"), pixels.EncodeToPNG());
                report.poses.Add(pose);
            }
            finally
            {
                animator.enabled = animatorWasEnabled;
                if (graphWasPlaying && poseGraph.IsValid()) poseGraph.Play();
                camera.targetTexture = previousTarget; RenderTexture.active = previous;
                Object.Destroy(pixels); RenderTexture.ReleaseTemporary(target);
            }
        }

        private static void ProfileArt(string resource)
        {
            GameObject prefab = Resources.Load<GameObject>(resource);
            var profile = new ArtProfile { resource = resource };
            if (prefab == null) { profile.parts.Add("MISSING"); report.art.Add(profile); return; }
            var materials = new HashSet<Material>();
            foreach (Renderer renderer in prefab.GetComponentsInChildren<Renderer>(true))
            {
                Mesh mesh = renderer is SkinnedMeshRenderer skin ? skin.sharedMesh : renderer.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null) continue;
                int triangles = 0;
                for (int submesh = 0; submesh < mesh.subMeshCount; submesh++) triangles += (int)mesh.GetIndexCount(submesh) / 3;
                profile.vertices += mesh.vertexCount; profile.triangles += triangles; profile.renderers++;
                Material[] slots = renderer.sharedMaterials; profile.materialSlots += slots.Length;
                string names = string.Empty;
                foreach (Material material in slots)
                {
                    if (material == null) continue;
                    materials.Add(material);
                    Texture map = material.HasProperty("_BaseMap") ? material.GetTexture("_BaseMap") :
                        material.HasProperty("_MainTex") ? material.GetTexture("_MainTex") : null;
                    names += material.name + "/" + (material.shader != null ? material.shader.name : "no shader") +
                        "/" + (map != null ? map.name : "no albedo") + "; ";
                }
                profile.parts.Add(renderer.name + ": vertices=" + mesh.vertexCount + ", triangles=" + triangles +
                    ", enabled=" + renderer.enabled + ", materials=" + names);
            }
            profile.distinctMaterials = materials.Count; report.art.Add(profile);
        }

        private static void MeasureSkin(GameObject model, out float height, out float lowest)
        {
            var baked = new Mesh(); lowest = float.PositiveInfinity; float highest = float.NegativeInfinity;
            try
            {
                foreach (SkinnedMeshRenderer skin in model.GetComponentsInChildren<SkinnedMeshRenderer>())
                {
                    if (skin.sharedMesh == null || !skin.enabled) continue;
                    skin.BakeMesh(baked, true);
                    Bounds bounds = baked.bounds;
                    for (int corner = 0; corner < 8; corner++)
                    {
                        Vector3 point = bounds.center + Vector3.Scale(bounds.extents, new Vector3(
                            (corner & 1) == 0 ? -1f : 1f, (corner & 2) == 0 ? -1f : 1f, (corner & 4) == 0 ? -1f : 1f));
                        float y = skin.transform.TransformPoint(point).y;
                        lowest = Mathf.Min(lowest, y); highest = Mathf.Max(highest, y);
                    }
                }
            }
            finally { Object.Destroy(baked); }
            height = highest - lowest;
        }

        private static void VerifyHeldGunfire()
        {
            object[] muzzleArgs = { Vector3.zero }, portArgs = { Vector3.zero };
            Require((bool)Call(bot, "TryGetHeldGunMuzzle", muzzleArgs), "FITTED_MUZZLE_MISSING");
            Require((bool)Call(bot, "TryGetHeldGunEjectionPort", portArgs), "FITTED_EJECTION_PORT_MISSING");
            Vector3 muzzle = (Vector3)muzzleArgs[0], port = (Vector3)portArgs[0];
            var vfx = new GameObject("Temporary production muzzle fixture").AddComponent<AarisRivalGunfireVfx>();
            vfx.transform.SetParent(root.transform, false);
            Call(vfx, "Bind", player.transform);
            Call(vfx, "EmitForGun", actor.transform, muzzle + actor.transform.forward * 12f,
                AarisWeaponCatalog.Get("AssaultRifle"));
            Require(Get<int>(vfx, "nextSlot") == 1 && Get<int>(vfx, "nextCasingSlot") == 1,
                "REAL_FITTED_SHOT_NOT_EMITTED");
            object flash = ((Array)Get<object>(vfx, "slots")).GetValue(0);
            object casing = ((Array)Get<object>(vfx, "casings")).GetValue(0);
            report.muzzleFlashError = Vector3.Distance(Get<Transform>(flash, "flashPose").position, muzzle);
            report.casingPortError = Vector3.Distance(Get<Transform>(casing, "pose").position, port);
            Require(report.muzzleFlashError < .001f && report.casingPortError < .001f,
                "GUNFIRE_DOES_NOT_MATCH_FITTED_WEAPON");
        }

        private static void Finish(bool success, string reason)
        {
            if (SessionState.GetBool(Key + "Finish", false)) return;
            if (report == null) report = new Report { unity = Application.unityVersion };
            report.status = success ? "PASS" : "FAIL"; report.reason = reason;
            Directory.CreateDirectory(DirectoryPath);
            File.WriteAllText(Path.Combine(DirectoryPath, "rival-presentation-play.json"), JsonUtility.ToJson(report, true));
            Debug.Log("AARIS_RIVAL_PRESENTATION_PLAY_" + report.status + " " + reason);
            foreach (Material material in ownedMaterials) if (material != null) Object.Destroy(material);
            ownedMaterials.Clear(); if (root != null) Object.Destroy(root);
            SessionState.SetBool(Key + "Finish", true); SessionState.SetInt(Key + "Exit", success ? 0 : 1);
            EditorApplication.isPlaying = false;
        }
    }
}
#endif
