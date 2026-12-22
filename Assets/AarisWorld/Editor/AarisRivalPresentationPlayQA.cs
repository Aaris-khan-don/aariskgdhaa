#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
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
        private static GameObject root, actor, player, lowCeiling;
        private static Vector3 motionOrigin, lastMotionPosition;
        private static Quaternion lastMotionRotation;
        private static int lastBreakawayFrame;
        private static float motionBegan, stoppedPhase;
        private static bool stoppedPhaseSaved, extendedCrouchObservation;
        private static Quaternion firstHeldChestRotation;
        private static uint completedPhaseMask;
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
        private static uint observedRunBins, crouchShapeBins;
        private static uint diagnosticRunBins;
        private static Report report;
        private static readonly List<Material> ownedMaterials = new List<Material>();
        private static readonly Stack<System.Collections.IEnumerator> prewarmStack = new Stack<System.Collections.IEnumerator>();
        private static AsyncOperation prewarmOperation;
        private static readonly RaycastHit[] headQueryProbeHits = new RaycastHit[16];
        private static bool probeHeadshot;
        private static int probeDamageEvents;
        private static float probeDamageLoss;
        private static SphereCollider observedHeadAtDeath;
        private static GameObject retainedReentryRig;
        private static Vector3 approachScale, approachForward;
        private static TerrainData reentryTerrainData;
        private static float reentryPreviousPhase, reentryPreviousThink, reentryStoppedPhase;
        private static bool reentryStopSampled;
        private static float previousSlowSupportDrop;
        private static int nativeCameraCompletions, lastNativeCameraFrame = -1;
        private static EditorWindow nativeGameView;
        private static MethodInfo renderNativeGameView;
        private static RenderTexture nativeVisibilityTarget;
        private static int lastVisibilitySubmission = -1, lastReentryCameraFrame = -1;
        private static int reentryPreviousCameraCompletions;
        private static Collider[] destroyedQueryCandidates;
        private static float previousCaptureDeltaTime;
        private static bool captureDeltaTimeOverridden;
        private static int reentryVisibleFrameStreak;
        private static float nextReentryPoseTrace;
        private static Quaternion firstReentryNativeThigh;
        private const int FootProbeCrowdCount = 100, FootProbeCrowdFrames = 180;
        private static Component[] footProbeCrowd;
        private static CharacterController[] footProbeCrowdBodies;
        private static float[] footProbeDeadlines;
        private static int[] footProbeSamples, footProbeLastFrames;
        private static int footProbeObservationFrames;
        private static FieldInfo footProbeDeadlineField, footProbeCounterField, footProbeFrameField;
        private static int corpseBoundsSamples;
        private static GameObject corpsePoolRig, corpsePoolPreviousActor;
        private static SkinnedMeshRenderer[] corpsePoolSkins;
        private static Bounds[] corpsePoolLiveBounds;
        private static Vector3 corpsePoolFittedScale;

        [Serializable] private sealed class Pose
        {
            public string name;
            public Vector3 actorPosition, leftFoot, rightFoot, head, leftHand, rightHand;
            public Vector3 modelLocalScale, modelLocalPosition, actorForward, weaponForward;
            public Vector3 leftGripPosition, rightGripPosition;
            public Vector3 preStanceLeftFoot, preStanceRightFoot;
            public float humanScale, skinHeight, skinLowestY, trunkPitch;
            public float rendererHeight, leftLegRatio, rightLegRatio;
            public float skinBoundsHeight, skinBoundsLowestY;
            public Vector3 lowestSkinVertex, lowestSkinVertexPixel;
            public Vector3 leftSupportPixel, rightSupportPixel;
            public List<SkinSurface> skinSurfaces = new List<SkinSurface>();
            public float headAboveAnkles, leftGripError = -1f, rightGripError = -1f;
            public bool actualPlayMode, heldWeapon, poseReady, weaponRootExists;
            public string carriedGun;
            public int heldGunParts, heldGunDraws, heldGunTriangles;
            public int contactDrawCount;
            public int synchronouslyCompiledPhotoMaterials;
            public bool photoAsyncCompilationDisabled;
            public float smallestContactWidth;
            public bool equippedHelmetDrawn;
            public float helmetDurability, helmetWidth, helmetHeight, helmetDepth, helmetHeadDistance;
            public Vector3 helmetCenter;
            public int helmetTriangles, helmetLayer;
            public int helmetEyeVertexCount;
            public float helmetEyeClearance, helmetCrownGap, helmetFaceAlignment;
            public Vector3 helmetEyeSurfaceTop, helmetFrontRim, helmetCrown, actualHeadCrown;
        }
        [Serializable] private sealed class SkinSurface
        {
            public string name;
            public Vector3 rotation, scale, lowestVertex, lowestVertexPixel;
            public float boundsLowestY, vertexLowestY, vertexHighestY;
        }
        [Serializable] private sealed class Report
        {
            public string status = "RUNNING", reason, unity;
            public string failurePose, failurePoseError;
            public string scope = "Actual production AarisOfflineRival Initialize/Update and Humanoid graph in Editor Play Mode, controlled daylight floor and an explicitly recorded fixed simulation timestep. The real native GameView camera is submitted during observation so ordinary Animator culling sees the actual actor. No authored scene changes. The selected simulation rate is not measured runtime FPS; explicit Editor rendering, photos and reflection are QA overhead, not Android timing or full-map evidence.";
            public int simulationHz, simulationDeltaSamples;
            public float breakawayMetres, breakawayLateralMetres, breakawayPeakSpeed, breakawayPeakYaw;
            public int breakawayFrames;
            public float firstBreakawayYaw, secondBreakawayYaw;
            public int constantScaleSamples;
            public bool reentryScaleRestored;
            public bool footProbeCrowdPassed;
            public int footProbeCrowdActors, footProbeCrowdObservedFrames, footProbeCrowdMinimumSamples;
            public int footProbeCrowdMaximumQueriesPerFrame, footProbeCrowdMaximumGapFrames;
            public int[] footProbeCrowdSamples;
            public int corpseBoundsSamples;
            public float calibratedLegSurfaceRadius;
            public bool corpsePoolSameNativeRig, corpsePoolNewActorRoot, corpsePoolLiveBoundsRestored;
            public bool corpsePoolContainsSkin;
            public int corpsePoolSkins, corpsePoolObservedFrames, corpsePoolRigInstanceId;
            public int corpsePoolOriginalActorInstanceId, corpsePoolNewActorInstanceId;
            public float corpsePoolSettledBoundsChange, corpsePoolMaximumBoundsResetError, corpsePoolIdleHeight;
            public float captureDeltaTime, previousCaptureDeltaTime;
            public float minimumObservedSimulationDelta = 999f, maximumObservedSimulationDelta;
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
            public int completedProductionPoseFrames, fullCyclePhaseBins;
            public float leftLegMetres, rightLegMetres;
            public float completedRunCycles, maximumTurnRate, reversalTravel, strafeTravel;
            public float approachTravel, rangeAtFirstStrafe;
            public float minimumRunPitch = 90f, maximumRunPitch = -90f;
            public int forwardPitchSamples;
            public float stoppedStrideDrift, crouchedHeadHeight, crouchedCapsuleHeight, crouchedQueryHeight, crouchedNativeQueryError;
            public float maximumCrouchQuerySizeError, minimumHeldCrouchHeadHeight = 999f, maximumHeldCrouchHeadHeight = -999f;
            public int heldCrouchFrames;
            public float heldCrouchChestDriftDegrees, cachedPoseHeadRoundtripError, cachedPoseHandRoundtripError;
            public float pauseHeadError, pauseHandError, deathHeadDisplacement, deathLeftGripError, deathRightGripError;
            public float deathProceduralRotationError, deathRootPositionError, deathRootRotationError;
            public float deathRawInputHeadDisplacement, deathRawToCompletedHeadDistance;
            public Vector3 deathCompletedHead, deathRawInputHead, deathRestoredHead;
            public Vector3 deathCompletedVisualRoot, deathRawInputVisualRoot, deathRestoredVisualRoot;
            public Vector3 deathCompletedHipsLocal, deathRawInputHipsLocal, deathRestoredHipsLocal;
            public bool deathRawInputRejectedAsVisibleReference;
            public bool midframePauseRetainedPose, deathEvaluatedNativeGraph;
            public float maximumStandingUnderCeiling, restoredStandingHeight;
            public float restoredNativeHeight, restoredQueryHeight, restoredNativeQueryError, restoredHeadHeight;
            public bool stoppedStride, smoothReversal, actualCombatStrafe, actualCombatCrouch;
            public bool crouchedBodyHit, crouchedOldHeadMiss, crouchedShotOrigin, blockedStand, restoredStand;
            public bool bareHeadUnarmored, equippedHelmetVisible, depletedHelmetHidden, helmetSharedResources;
            public int helmetPoseSamples;
            public long helmetPoseManagedBytes = -1, helmetPoseAllocationEvents;
            public bool helmetCounterPositiveControlPassed, helmetByteCounterSupported;
            public bool weaponLayoutsReady;
            public int weaponLayoutCount, weaponPartCapacity;
            public string runClip;
            public float runSeconds, strideMetres;
            public float peakWalkWeight;
            public List<ArtProfile> art = new List<ArtProfile>();
            public List<Pose> poses = new List<Pose>();
            public List<string> poseFailures = new List<string>();
            public List<PhaseSample> completedRunPhases = new List<PhaseSample>(32);
            public List<CrouchShapeSample> crouchShapeSamples = new List<CrouchShapeSample>(16);
            public List<HeadRaySample> visibleHeadRays = new List<HeadRaySample>(4);
            public List<string> headQueryFailures = new List<string>();
            public bool headBodyDamageUnchanged, headWallWins, registeredLowHeadClassifies;
            public bool headDisableClearsPose, headReentryRequiresPose, headRetirementReusesSlot, headFarPoseFresh, headRigReleaseClearsPose;
            public bool headPublicationControlPassed, headPublicationByteCounterSupported;
            public bool headSuppressionClearsPose, headDeathClearsPose, headCorpseRetirementClearsPose;
            public bool destroyedQueryCandidatesRejected;
            public int destroyedQueryCandidateCount;
            public long headPublicationAllocationEvents, headPublicationBytes = -1;
            public float anatomicalHeadRadius, farHeadRadius;
            public bool retainedDetailedReentry, detailedReentryStopped;
            public int detailedReentryFrames, detailedReentryMovingFrames, detailedReentryThinkTicks;
            public float detailedReentrySeconds, detailedReentryTravel, detailedReentryMaximumStep;
            public float detailedReentryMaximumStepExcess, detailedReentryMaximumStrideError;
            public float detailedReentryMaximumReceiverError, detailedReentryMinimumThinkInterval = 999f;
            public float detailedReentryStoppedStrideDrift;
            public int reentryCameraCompletionsAtStart, reentryCameraCompletionsBeforePhoto, reentryDistinctCameraFrames;
            public int nativeGameplayRenderFrames, reentryCameraCompletionsAtMeasurementStart;
            public int reentryRenderedFrames, reentryVisibleFrames, reentryGroundedFrames, reentrySupportedFrames;
            public float reentrySupportReadySeconds = -1f;
            public int nativeVirtualGroundFrames;
            public bool nativeVirtualZeroTimeStill, nativeVirtualWallBlocked, nativeVirtualWalkableStep;
            public float nativeVirtualMaximumPlanarStep, nativeVirtualPathClearanceError;
            public float reentryMaximumNativeThighChange, reentryMinimumSoleGap = 999f, reentryMaximumSoleGap = -999f;
            public List<ReentryPoseSample> reentryPoses = new List<ReentryPoseSample>(24);
            public float minimumHeldCrouchSoleGap = 999f, maximumHeldCrouchSoleGap = -999f;
            public float maximumSlowStrafeSupportGap = -999f;
            public int slowStrafeSupportSamples;
            public Vector3 slowSupportHip, slowSupportKnee, slowSupportFoot, slowSupportGoal;
            public float slowSupportRequiredReach, slowSupportMaximumReach, slowSupportBlend, slowSupportSpeed;
            public bool slowSupportGrounded, slowSupportSurfaceValid, slowSupportLocked;
            public float maximumSlowSupportDrop, maximumSlowSupportDropStep;
            public float maximumSlowNativeStepExcess, maximumSlowNativeVerticalStep;
            public float maximumSlowPlantDrift, maximumSlowPlantResidual, maximumSlowPlantOverreach;
            public int slowPlantedSamples;
            public bool slowSupportDropReleased;
        }
        [Serializable] private sealed class ReentryPoseSample
        {
            public string stage, animatorCulling, mixerState, runState;
            public int frame, nativeCameraCompletions, lastNativeCameraFrame, visibleSkins, enabledSkins;
            public bool actorEnabled, centrallyDormant, rigActive, animatorEnabled, animatorInitialized, animatorBound;
            public bool graphPlaying, capsuleGrounded, supportValid, leftLocked, rightLocked;
            public float blend, idleWeight, runWeight, speed, phase, leftSoleGap, rightSoleGap;
            public double idleTime, runTime, runSpeed;
            public Vector3 actor, modelLocal, hipsLocal, leftFoot, rightFoot, camera, head;
            public Quaternion nativeLeftThigh, nativeRightThigh;
        }

        [Serializable] private sealed class HeadRaySample
        {
            public string stance;
            public Vector3 head, rayOrigin, rayDirection, nativePoint, receiverPoint, nativeTop, receiverTop;
            public bool nativeHit, receiverHit, nativeTopHit, receiverTopHit, canonicalSceneHit, actualHeadRegion;
            public bool anatomicalHeadHit, canonicalHeadAlias, healthHeadshot;
            public float headRadius, healthLoss;
            public Vector3 anatomicalHeadCenter;
            public float configuredHeight, receiverHeight, sourceHeadThreshold, headAboveReceiverTop;
        }
        [Serializable] private sealed class CrouchShapeSample
        {
            public float configuredHeight, nativeHeight, queryHeight, configuredRadius, nativeRadius, queryRadius, skinWidth;
            public Vector3 actorPosition, nativeTop, queryTop;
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
        private static int SimulationHz
        {
            get
            {
                string value = Environment.GetEnvironmentVariable("AARIS_RIVAL_QA_SIMULATION_HZ");
                if (string.IsNullOrEmpty(value) || value == "60") return 60;
                if (value == "30") return 30;
                if (value == "15" && SessionState.GetBool(Key + "FootProbeFairness", false)) return 15;
                throw new InvalidOperationException("RIVAL_QA_SIMULATION_HZ_MUST_BE_30_OR_60");
            }
        }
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
        public static void Capture() => CaptureConfiguration(false);
        public static void CaptureFootProbeFairness() => CaptureConfiguration(true);
        private static void CaptureConfiguration(bool footProbeFairness)
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new InvalidOperationException("IDLE_BATCH_EDITOR_REQUIRED");
            Directory.CreateDirectory(DirectoryPath);
            SessionState.SetBool(Key + "FootProbeFairness", footProbeFairness);
            SessionState.SetBool(Key, true); SessionState.SetBool(Key + "Finish", false);
            SessionState.SetInt(Key + "Exit", 1);
            SessionState.SetFloat(Key + "Deadline", (float)EditorApplication.timeSinceStartup + 900f);
            // Allow the Editor's pending startup/search callbacks to finish
            // before triggering the Play Mode domain reload in batch mode.
            EditorApplication.delayCall += () => EditorApplication.delayCall += () =>
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                EditorApplication.isPlaying = true;
            };
        }
        private static FieldInfo Field(object value, string name) => value.GetType().GetField(name, Hidden) ?? throw new MissingFieldException(value.GetType().Name, name);
        private static void Set(object value, string name, object data) => Field(value, name).SetValue(value, data);
        private static T Get<T>(object value, string name) => (T)Field(value, name).GetValue(value);
        private static object Call(object value, string name, params object[] args) => (value.GetType().GetMethod(name, Hidden) ?? throw new MissingMethodException(value.GetType().Name, name)).Invoke(value, args);
        private static void Require(bool pass, string reason) { if (!pass) throw new InvalidOperationException(reason); }

        private static void Tick()
        {
            Advance(false);
            if (!SessionState.GetBool(Key, false) || SessionState.GetBool(Key + "Finish", false) ||
                !EditorApplication.isPlaying || phase < 1 || camera == null ||
                Time.frameCount == lastVisibilitySubmission) return;
            try { RenderActualRivalView(); }
            catch (Exception error) { Finish(false, error.GetBaseException().ToString()); }
        }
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
                // Native rendering may be slow on the Editor host. Observe
                // real production updates at the requested simulation cadence
                // instead of aliasing a stride into capped app-resume steps.
                Require(Mathf.Abs(Time.deltaTime - report.captureDeltaTime * Time.timeScale) < .0001f,
                    "NATIVE_RIVAL_CAPTURE_TIMESTEP_REQUIRED");
                report.simulationDeltaSamples++;
                report.minimumObservedSimulationDelta = Mathf.Min(report.minimumObservedSimulationDelta, Time.deltaTime);
                report.maximumObservedSimulationDelta = Mathf.Max(report.maximumObservedSimulationDelta, Time.deltaTime);
                if (phase == 90) { ObserveFootProbeCrowd(); return; }
                if (phase == 91) { ObserveCorpsePoolReturn(); return; }
                if (ExpectUpgrade && (phase <= 2 || phase >= 5 && phase != 12 && phase != 13))
                {
                    Require(Get<int>(bot, "rivalPoseAppliedFrame") == Time.frameCount,
                        "POSE_SAMPLE_MUST_FOLLOW_THIS_FRAMES_PRODUCTION_LATEUPDATE");
                    // A flexed knee reduces the standing projection of the leg.
                    // The lengths of the two segments must stay constant even
                    // during a turn, crouch, suspension or LOD re-entry.
                    CheckLegLengths();
                    Require(Get<GameObject>(bot, "visualRoot").transform.localScale.Equals(approachScale),
                        "RIVAL_SCALE_MUST_STAY_AT_THE_ORIGINAL_FIT");
                    report.constantScaleSamples++;
                    report.completedProductionPoseFrames++;
                }
                // Keep the actual production actor camera-visible while its real
                // Update follows the fixed route. No direct Transform movement.
                camera.transform.position = actor.transform.position + new Vector3(2.1f, 1.35f, 3.5f);
                camera.transform.LookAt(actor.transform.position + Vector3.up * .95f);
                director.TickDormantRivals(Time.time);
                stageFrames++;
                if (ExpectUpgrade && phase == 1 && stageFrames == 1) VerifyEquippedHelmet();
                if (phase == 1 && stageFrames >= 45)
                {
                    CapturePose("front-held", new Vector3(0f, 1.5f, 3.9f), .95f);
                    CapturePose("three-quarter-held", new Vector3(2.1f, 1.6f, 3.6f), .95f);
                    CapturePose("side-held", new Vector3(3.4f, 1.05f, .1f), .95f);
                    CapturePose("close-held", new Vector3(1.45f, 1.48f, 2.05f), 1.18f);
                    if (ExpectUpgrade)
                    {
                        VerifyDeferredFootProbe();
                        VerifyVisibleHeadRay("standing-front", actor.transform.forward);
                        VerifyVisibleHeadRay("standing-side", actor.transform.right);
                    }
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
                    report.maximumThighChangeDegrees = maximumThighChange;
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
                        completedPhaseMask |= 1u << (bin / 2);
                        report.completedRunCycles = sampledDistance / Mathf.Max(.1f, Get<float>(bot, "rivalStrideMetres"));
                        MeasurePlantedFoot("rivalLeftPlantLocked", "rivalLeftPlant", HumanBodyBones.LeftFoot,
                            HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg,
                            ref leftWasPlanted, ref leftPlantGoal, ref leftPlantStart);
                        MeasurePlantedFoot("rivalRightPlantLocked", "rivalRightPlant", HumanBodyBones.RightFoot,
                            HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg,
                            ref rightWasPlanted, ref rightPlantGoal, ref rightPlantStart);
                        if (Time.time - began > .5f && instantaneousSpeed > 2f &&
                            Vector3.Dot(actor.transform.forward, travel.normalized) > .9f)
                        {
                            float pitch = TrunkPitch();
                            report.minimumRunPitch = Mathf.Min(report.minimumRunPitch, pitch);
                            report.maximumRunPitch = Mathf.Max(report.maximumRunPitch, pitch);
                            report.forwardPitchSamples++;
                        }
                        if (Time.time - began > 1.1f && (diagnosticRunBins & bit) == 0u)
                        { diagnosticRunBins |= bit; RecordCompletedPhase(supportGap); }
                        if (Time.time - began > 8f)
                            throw new InvalidOperationException("REAL_RUNNING_SUPPORT_PHASE_NOT_OBSERVED");
                    }
                    // Keep the production actor moving until an actual stance
                    // phase passes the camera. Do not freeze/pose its limbs to
                    // make a photograph: travel and stride continue to advance.
                    bool supportPhase = !ExpectUpgrade || (supportGap < .03f && supportGap > -.08f && instantaneousSpeed > 2f);
                    bool fullCycles = !ExpectUpgrade || (Time.time - began > 2.2f &&
                        report.completedRunCycles >= 3f && completedPhaseMask == 0xFFFFu);
                    if (Time.time - began > 1.1f && stageFrames >= 30 && supportPhase && fullCycles)
                    {
                        sampledSeconds = Time.time - began;
                        report.supportedRunningPose = supportPhase;
                        if (ExpectUpgrade)
                            Require(report.forwardPitchSamples >= 20 && report.minimumRunPitch >= -2f &&
                                report.maximumRunPitch <= 22f, "FORWARD_JOG_TRUNK_PITCH");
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
                        report.fullCyclePhaseBins = 16;
                        Set(bot, "roamPauseUntil", float.MaxValue);
                        Set(bot, "target", null); Set(bot, "targetHealth", null); Set(bot, "canSee", false);
                        motionBegan = Time.time; phase = 5; stageFrames = 0; return;
                    }
                }
                if (phase >= 5) { AdvanceMotionChecks(); return; }
                if (phase == 3 && Time.time - began >= .10f + corpseBoundsSamples * .20f && corpseBoundsSamples < 4)
                {
                    AarisSkinBoundsQA.MeasureAndRequire(Get<GameObject>(bot, "visualRoot"), "corpse-fall-" + corpseBoundsSamples);
                    corpseBoundsSamples++; report.corpseBoundsSamples = corpseBoundsSamples;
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
                    ObserveSettledCorpseBounds();
                    phase = 4;
                }
                if (phase == 4 && Time.time - began > 3.4f)
                {
                    PlayableGraph retiredGraph = Get<PlayableGraph>(bot, "graph");
                    report.corpseGraphReleased = !retiredGraph.IsValid() &&
                        Get<Animator>(bot, "detailedAnimator") == null && !actor.activeSelf;
                    Require(report.corpseGraphReleased, "CORPSE_GRAPH_STILL_OWNS_RECYCLED_ANIMATOR");
                    report.headCorpseRetirementClearsPose = observedHeadAtDeath != null && !observedHeadAtDeath.enabled &&
                        !observedHeadAtDeath.gameObject.activeInHierarchy && !IsRegisteredHead(observedHeadAtDeath);
                    Require(report.headCorpseRetirementClearsPose, "RECYCLED_RIG_MUST_NOT_RETAIN_LIVE_HEAD_QUERY");
                    Require(report.poseFailures.Count == 0, string.Join("; ", report.poseFailures));
                    Require(report.corpseBoundsSamples == 4, "COMPLETE_CORPSE_FALL_BOUNDS_SAMPLES_REQUIRED");
                    BeginCorpsePoolReturn();
                }
            }
            catch (Exception ex)
            {
                Exception cause = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                Finish(false, cause.ToString());
            }
        }

        private static void AdvanceMotionChecks()
        {
            float elapsed = Time.time - motionBegan;
            if (phase == 5)
            {
                if (elapsed > .45f && Get<float>(bot, "rivalActualSpeed") < .05f)
                {
                    float current = Get<float>(bot, "rivalTravelPhase");
                    if (!stoppedPhaseSaved) { stoppedPhase = current; stoppedPhaseSaved = true; }
                    report.stoppedStrideDrift = Mathf.Max(report.stoppedStrideDrift,
                        Mathf.Abs(Mathf.DeltaAngle(stoppedPhase * 360f, current * 360f)) / 360f);
                }
                if (elapsed < 1.1f) return;
                report.stoppedStride = stoppedPhaseSaved && report.stoppedStrideDrift < .001f &&
                    Get<float>(bot, "rivalActualSpeed") < .05f;
                Require(report.stoppedStride, "STOPPED_CAPSULE_MUST_STOP_STRIDE_CLOCK");
                VerifyMidframePausePose();
                motionOrigin = actor.transform.position;
                lastMotionPosition = motionOrigin; lastMotionRotation = actor.transform.rotation;
                Set(bot, "roamPoint", motionOrigin - actor.transform.forward * 45f);
                Set(bot, "roamPauseUntil", 0f); Set(bot, "roamPace", 4.2f);
                motionBegan = Time.time; phase = 6; return;
            }
            if (phase == 6)
            {
                float yawStep = Quaternion.Angle(lastMotionRotation, actor.transform.rotation);
                report.maximumTurnRate = Mathf.Max(report.maximumTurnRate, yawStep / Mathf.Max(.0001f, Time.deltaTime));
                lastMotionRotation = actor.transform.rotation;
                report.reversalTravel += Vector3.Distance(actor.transform.position, lastMotionPosition);
                lastMotionPosition = actor.transform.position;
                if (elapsed < 1.6f) return;
                Vector3 desired = Get<Vector3>(bot, "roamPoint") - actor.transform.position; desired.y = 0f;
                report.smoothReversal = report.maximumTurnRate <= 320f && report.reversalTravel > 1f &&
                    Vector3.Dot(actor.transform.forward, desired.normalized) > .94f;
                Require(report.smoothReversal, "REAL_REVERSAL_MUST_TURN_SMOOTHLY_AND_TRAVEL");
                player.transform.position = actor.transform.position + actor.transform.forward * 40f;
                Set(bot, "nextAimHoldAt", float.MaxValue); Set(bot, "aimHoldUntil", 0f);
                Set(bot, "nextAttack", float.MaxValue);
                Set(bot, "roamPauseUntil", float.MaxValue);
                Physics.SyncTransforms();
                // The director is disabled in this isolated scene. Drive its
                // normal budgeted selection until the visible player is acquired.
                // Injecting target/canSee cannot satisfy per-frame revalidation.
                motionBegan = Time.time; phase = 16; return;
            }
            if (phase == 16)
            {
                Require(elapsed < 3f, "NATIVE_PLAYER_SELECTION_TIMEOUT");
                if (!(bool)Call(director, "MayAttackPlayer", bot)) return;
                if (!Get<bool>(bot, "canSee"))
                {
                    Set(bot, "nextThink", Time.time);
                    return;
                }
                Require(Get<Transform>(bot, "target") == player.transform, "REAL_PLAYER_SELECTION_REQUIRED");
                Set(bot, "nextThink", float.MaxValue);
                motionOrigin = actor.transform.position;
                motionBegan = Time.time; phase = 20; return;
            }
            if (phase == 20)
            {
                // Slot zero is an aggressive rifleman. At 40 metres he must
                // first close to the push band, then reposition sideways.
                // Observe both behaviours with the same stationary target.
                Require(elapsed < 6f && Get<bool>(bot, "canSee") &&
                    Get<Transform>(bot, "target") == player.transform, "RIFLE_PUSH_MUST_KEEP_SIGHT_AND_CLOSE");
                if (!Get<bool>(bot, "holdingEngagementRange")) return;
                report.approachTravel = Vector3.Distance(motionOrigin, actor.transform.position);
                report.rangeAtFirstStrafe = Vector3.Distance(player.transform.position, actor.transform.position);
                Require(report.approachTravel > 6f && report.rangeAtFirstStrafe >= 28f &&
                    report.rangeAtFirstStrafe < 33f, "RIFLE_PUSH_MUST_REACH_THE_HOLD_BAND");
                motionOrigin = actor.transform.position; lastMotionPosition = motionOrigin;
                previousSlowSupportDrop = Get<float>(bot, "rivalSlowSupportDrop");
                leftWasPlanted = rightWasPlanted = false;
                motionBegan = Time.time; phase = 7; return;
            }
            if (phase == 7)
            {
                Vector3 to = player.transform.position - actor.transform.position; to.y = 0f;
                Vector3 side = Vector3.Cross(Vector3.up, to.normalized);
                Vector3 nativeTravel = actor.transform.position - lastMotionPosition;
                report.strafeTravel += Mathf.Abs(Vector3.Dot(nativeTravel, side));
                lastMotionPosition = actor.transform.position;
                float supportDrop = Get<float>(bot, "rivalSlowSupportDrop");
                report.maximumSlowSupportDrop = Mathf.Max(report.maximumSlowSupportDrop, supportDrop);
                report.maximumSlowSupportDropStep = Mathf.Max(report.maximumSlowSupportDropStep,
                    Mathf.Abs(supportDrop - previousSlowSupportDrop));
                previousSlowSupportDrop = supportDrop;
                if (elapsed > .4f)
                {
                    var gait = Get<AnimationMixerPlayable>(bot, "animations");
                    if (gait.GetInputCount() >= 3)
                    {
                        float walk = gait.GetInputWeight(2);
                        float sprint = gait.GetInputCount() == 4 ? gait.GetInputWeight(3) : 0f;
                        report.peakWalkWeight = Mathf.Max(report.peakWalkWeight, walk);
                        Require(Mathf.Abs(gait.GetInputWeight(0) + gait.GetInputWeight(1) + walk + sprint - 1f) < .001f,
                            "IDLE_JOG_WALK_SPRINT_MIXER_NORMALIZATION");
                        Require(sprint < .001f, "NO_SPRINT_DURING_SLOW_STRAFE");
                    }
                    report.maximumSlowNativeVerticalStep = Mathf.Max(report.maximumSlowNativeVerticalStep, Mathf.Abs(nativeTravel.y));
                    nativeTravel.y = 0f;
                    report.maximumSlowNativeStepExcess = Mathf.Max(report.maximumSlowNativeStepExcess,
                        nativeTravel.magnitude - 1.6f * Mathf.Clamp(Time.deltaTime, 0f, .12f) - .006f);
                    MeasurePlantedFoot("rivalLeftPlantLocked", "rivalLeftPlant", HumanBodyBones.LeftFoot,
                        HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg,
                        ref leftWasPlanted, ref leftPlantGoal, ref leftPlantStart, true);
                    MeasurePlantedFoot("rivalRightPlantLocked", "rivalRightPlant", HumanBodyBones.RightFoot,
                        HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg,
                        ref rightWasPlanted, ref rightPlantGoal, ref rightPlantStart, true);
                    Vector3 left = animator.GetBoneTransform(HumanBodyBones.LeftFoot).position;
                    Vector3 right = animator.GetBoneTransform(HumanBodyBones.RightFoot).position;
                    float leftGap = left.y - Get<float>(bot, "rivalLeftAnkleClearance");
                    float rightGap = right.y - Get<float>(bot, "rivalRightAnkleClearance");
                    float gap = Mathf.Min(leftGap, rightGap);
                    if (gap > report.maximumSlowStrafeSupportGap)
                    {
                        bool isLeft = leftGap <= rightGap;
                        report.slowSupportHip = animator.GetBoneTransform(isLeft ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg).position;
                        report.slowSupportKnee = animator.GetBoneTransform(isLeft ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg).position;
                        report.slowSupportFoot = isLeft ? left : right;
                        report.slowSupportGoal = report.slowSupportFoot - Vector3.up * gap;
                        report.slowSupportMaximumReach = Vector3.Distance(report.slowSupportHip, report.slowSupportKnee) +
                            Vector3.Distance(report.slowSupportKnee, report.slowSupportFoot) - .009f;
                        report.slowSupportRequiredReach = Vector3.Distance(report.slowSupportHip, report.slowSupportGoal);
                        report.slowSupportBlend = Get<float>(bot, "visualBlend");
                        report.slowSupportSpeed = Get<float>(bot, "rivalActualSpeed");
                        report.slowSupportGrounded = actor.GetComponent<CharacterController>().isGrounded;
                        report.slowSupportSurfaceValid = Get<bool>(bot, "rivalSupportValid");
                        report.slowSupportLocked = Get<bool>(bot, isLeft ? "rivalLeftPlantLocked" : "rivalRightPlantLocked");
                    }
                    report.maximumSlowStrafeSupportGap = Mathf.Max(report.maximumSlowStrafeSupportGap, gap);
                    report.slowStrafeSupportSamples++;
                }
                if (elapsed < 1.2f) return;
                report.actualCombatStrafe = report.strafeTravel > .45f &&
                    Get<float>(bot, "rivalActualSpeed") < 1.5f && Get<bool>(bot, "canSee");
                Require(report.actualCombatStrafe, "COMBAT_REPOSITION_MUST_USE_REAL_SLOW_SIDE_TRAVEL");
                Require(report.peakWalkWeight > .45f, "SLOW_STEPS_MUST_USE_THE_WALK_CLIP");
                CapturePose("combat-strafe", actor.transform.right * 3.4f + actor.transform.forward * 2.2f + Vector3.up * 1.4f, 1f);
                // Set up an eligible aim deadline, then let the production
                // HoldToAim/stance path choose and animate its real crouch.
                Set(bot, "nextAimHoldAt", Time.time); Set(bot, "nextAttack", Time.time + .1f);
                Set(bot, "rivalNextCrouchAt", Time.time);
                motionBegan = Time.time; phase = 8; return;
            }
            if (phase == 8)
            {
                if (Get<float>(bot, "rivalCrouchUntil") > Time.time)
                {
                    Set(bot, "nextAttack", float.MaxValue);
                    if (!extendedCrouchObservation)
                    {
                        // Production chose this crouch. Extend only its aim
                        // deadlines so one hundred completed frames can expose
                        // accumulating modifiers without forcing a bone pose.
                        extendedCrouchObservation = true;
                        Set(bot, "rivalCrouchUntil", Time.time + 10f);
                        Set(bot, "aimHoldUntil", Time.time + 10f);
                    }
                }
                float amount = Get<float>(bot, "rivalCrouchAmount");
                if (amount > .02f) ObserveCrouchQueryShape(amount);
                if (amount >= .98f)
                {
                    float headHeight = animator.GetBoneTransform(HumanBodyBones.Head).position.y - actor.transform.position.y;
                    report.minimumHeldCrouchHeadHeight = Mathf.Min(report.minimumHeldCrouchHeadHeight, headHeight);
                    report.maximumHeldCrouchHeadHeight = Mathf.Max(report.maximumHeldCrouchHeadHeight, headHeight);
                    Quaternion chest = Get<Transform>(bot, "rivalChest").localRotation;
                    if (report.heldCrouchFrames == 0) firstHeldChestRotation = chest;
                    report.heldCrouchChestDriftDegrees = Mathf.Max(report.heldCrouchChestDriftDegrees,
                        Quaternion.Angle(firstHeldChestRotation, chest));
                    report.heldCrouchFrames++;
                    float leftGap = animator.GetBoneTransform(HumanBodyBones.LeftFoot).position.y -
                        Get<float>(bot, "rivalLeftAnkleClearance");
                    float rightGap = animator.GetBoneTransform(HumanBodyBones.RightFoot).position.y -
                        Get<float>(bot, "rivalRightAnkleClearance");
                    report.minimumHeldCrouchSoleGap = Mathf.Min(report.minimumHeldCrouchSoleGap, Mathf.Min(leftGap, rightGap));
                    report.maximumHeldCrouchSoleGap = Mathf.Max(report.maximumHeldCrouchSoleGap, Mathf.Max(leftGap, rightGap));
                }
                if (elapsed > 9f) throw new InvalidOperationException("PRODUCTION_COMBAT_CROUCH_NOT_OBSERVED");
                if (amount < .98f || report.heldCrouchFrames < 100) return;
                CharacterController body = actor.GetComponent<CharacterController>();
                report.crouchedCapsuleHeight = body.height;
                report.crouchedHeadHeight = animator.GetBoneTransform(HumanBodyBones.Head).position.y - actor.transform.position.y;
                report.actualCombatCrouch = body.height < 1.42f && report.crouchedHeadHeight > 1f && report.crouchedHeadHeight < 1.48f &&
                    Get<float>(bot, "rivalActualSpeed") < .45f;
                Require(report.actualCombatCrouch, "CROUCH_MUST_LOWER_NATIVE_BODY_AND_REAL_HEAD");
                Require(report.heldCrouchFrames >= 100 && report.minimumHeldCrouchHeadHeight > 1f &&
                    report.maximumHeldCrouchHeadHeight - report.minimumHeldCrouchHeadHeight < .08f &&
                    report.heldCrouchChestDriftDegrees < 12f,
                    "HELD_CROUCH_MUST_NOT_ACCUMULATE_PROCEDURAL_POSE");
                VerifyCrouchedQueries();
                CapturePose("crouched-held", actor.transform.right * 2.7f + actor.transform.forward * 3.2f + Vector3.up * 1.2f, .78f);
                Require(report.minimumHeldCrouchSoleGap > -.04f && report.maximumHeldCrouchSoleGap < .05f,
                    "HELD_CROUCH_MUST_KEEP_BOTH_REAL_BOOTS_ON_NATIVE_SUPPORT");
                Require(report.slowStrafeSupportSamples >= 10 && report.maximumSlowStrafeSupportGap < .055f,
                    "SLOW_COMBAT_STRAFE_MUST_KEEP_A_REAL_SUPPORT_FOOT");
                Require(report.maximumSlowSupportDrop > .002f && report.maximumSlowSupportDrop <= .06001f &&
                    report.maximumSlowSupportDropStep < .025f,
                    "SLOW_SUPPORT_REACH_FIT_MUST_BE_OBSERVED_BOUNDED_AND_CONTINUOUS");
                Require(report.maximumSlowNativeStepExcess < .001f && report.maximumSlowNativeVerticalStep < .003f,
                    "VISUAL_SUPPORT_FIT_MUST_NOT_TELEPORT_THE_AUTHORITATIVE_CAPSULE");
                Require(report.slowPlantedSamples >= 4 && report.maximumSlowPlantDrift < .035f &&
                    report.maximumSlowPlantResidual < .01f && report.maximumSlowPlantOverreach < .001f,
                    "SLOW_SUPPORT_FOOT_MUST_HOLD_ITS_WORLD_PLANT_WITHOUT_STRETCHING");
                report.slowSupportDropReleased = Get<float>(bot, "rivalSlowSupportDrop") < .0001f;
                Require(report.slowSupportDropReleased, "SLOW_SUPPORT_FIT_MUST_RELEASE_AFTER_REPOSITION_STOPS");
                VerifyVisibleHeadRay("crouched-front", actor.transform.forward);
                VerifyVisibleHeadRay("crouched-side", actor.transform.right);
                lowCeiling.transform.position = actor.transform.position + Vector3.up * 1.58f;
                lowCeiling.SetActive(true); Physics.SyncTransforms();
                // End the investigation too. A moving capsule gives an off-axis
                // ray against the fixed-step CCT during the standstill check.
                Set(bot, "investigateUntil", 0f);
                Set(bot, "canSee", false); Set(bot, "target", null); Set(bot, "targetHealth", null);
                Set(bot, "rivalCrouchUntil", 0f); Set(bot, "aimHoldUntil", 0f);
                Set(bot, "nextAimHoldAt", float.MaxValue);
                motionBegan = Time.time; phase = 9; return;
            }
            if (phase == 9)
            {
                report.maximumStandingUnderCeiling = Mathf.Max(report.maximumStandingUnderCeiling,
                    actor.GetComponent<CharacterController>().height);
                if (elapsed < .75f) return;
                report.blockedStand = report.maximumStandingUnderCeiling < 1.6f;
                Require(report.blockedStand, "CROUCHED_RIVAL_MUST_NOT_STAND_THROUGH_NATIVE_CEILING");
                lowCeiling.SetActive(false); Physics.SyncTransforms();
                motionBegan = Time.time; phase = 10; return;
            }
            if (phase == 10)
            {
                if (elapsed < .8f) return;
                Require(Get<float>(bot, "rivalActualSpeed") < .05f, "NATIVE_RESTORED_STANCE_MUST_BE_STATIONARY");
                VerifyRestoredStandingQueries();
                VerifyHeadQueryControls();
                // Move the reference player only. Do not inject sight or a
                // movement vector. The actual actor must interrupt its hold.
                motionOrigin = actor.transform.position;
                approachForward = actor.transform.forward;
                player.transform.position = motionOrigin + approachForward * 5f;
                Physics.SyncTransforms();
                Set(bot, "aimHoldUntil", Time.time + 3f);
                lastMotionRotation = actor.transform.rotation;
                lastBreakawayFrame = Time.frameCount;
                motionBegan = Time.time; phase = 17; return;
            }
            // The first turn happens in the frame that acquires the nearby
            // player, before phase 18. Measure every consecutive frame. Using
            // the pre-acquisition pose one frame later charges two turns to
            // one delta and also misses the first speed sample.
            if (phase == 17 || phase == 18)
            {
                Require(Time.frameCount == lastBreakawayFrame + 1 && Time.deltaTime > 0f,
                    "BREAKAWAY_REQUIRES_CONSECUTIVE_FRAMES");
                float turnRate = Quaternion.Angle(lastMotionRotation, actor.transform.rotation) / Time.deltaTime;
                report.breakawayPeakYaw = Mathf.Max(report.breakawayPeakYaw, turnRate);
                report.breakawayPeakSpeed = Mathf.Max(report.breakawayPeakSpeed, Get<float>(bot, "rivalActualSpeed"));
                if (phase == 18 || Get<float>(bot, "breakawayUntil") > Time.time)
                {
                    if (report.breakawayFrames == 0) report.firstBreakawayYaw = turnRate;
                    if (report.breakawayFrames == 1) report.secondBreakawayYaw = turnRate;
                    report.breakawayFrames++;
                }
                lastBreakawayFrame = Time.frameCount;
                lastMotionRotation = actor.transform.rotation;
            }
            if (phase == 17)
            {
                Require(elapsed < 2f, "NEARBY_VISIBLE_PLAYER_NOT_ACQUIRED");
                if (Get<float>(bot, "breakawayUntil") <= Time.time)
                {
                    if ((bool)Call(director, "MayAttackPlayer", bot)) Set(bot, "nextThink", Time.time);
                    return;
                }
                Require(Get<float>(bot, "aimHoldUntil") <= Time.time, "BREAKAWAY_DID_NOT_RELEASE_AIM");
                motionBegan = Time.time; phase = 18; return;
            }
            if (phase == 18)
            {
                if (elapsed < 1.25f) return;
                Require(report.breakawayFrames >= report.simulationHz, "BREAKAWAY_MISSING_SAMPLES");
                Vector3 step = actor.transform.position - motionOrigin;
                report.breakawayMetres = Vector3.Dot(step, -approachForward);
                report.breakawayLateralMetres = Mathf.Abs(Vector3.Dot(step, Vector3.Cross(Vector3.up, approachForward)));
                Require(report.breakawayMetres > 1.8f && report.breakawayLateralMetres > .9f &&
                    report.breakawayPeakSpeed > 3f && report.breakawayPeakSpeed < 4.5f &&
                    report.breakawayPeakYaw < 320f && Vector3.Dot(actor.transform.forward, -approachForward) > .6f,
                    "CLOSE_ENCOUNTER_MUST_TURN_AND_JOG_OUT_DIAGONALLY");
                // Finish the manoeuvre and let the capsule settle before the
                // independent retained-rig test starts from a standing pose.
                Set(bot, "nextThink", float.MaxValue);
                Set(bot, "investigateUntil", 0f);
                Set(bot, "roamPauseUntil", float.MaxValue);
                motionBegan = Time.time; phase = 19; return;
            }
            if (phase == 19)
            {
                if (elapsed < .8f) return;
                Require(Get<float>(bot, "rivalActualSpeed") < .05f, "BREAKAWAY_DID_NOT_FINISH");
                BeginDetailedReentryCheck();
                return;
            }
            if (phase >= 12) { AdvanceDetailedReentryCheck(elapsed); return; }
            if (phase == 11 && elapsed > .8f)
            {
                // Retain the original running-death regression: motion checks
                // must not weaken it into a corpse test from an idle pose.
                Require(Get<float>(bot, "rivalActualSpeed") > 2f, "RUNNING_DEATH_INPUT_REQUIRED");
                Require(report.poseFailures.Count == 0, string.Join("; ", report.poseFailures));
                Require(report.headQueryFailures.Count == 0, string.Join("; ", report.headQueryFailures));
                VerifyHeldGunfire();
                Vector3 completedHead = animator.GetBoneTransform(HumanBodyBones.Head).position;
                Vector3 completedHand = animator.GetBoneTransform(HumanBodyBones.RightHand).position;
                report.deathCompletedHead = completedHead;
                report.deathCompletedVisualRoot = Get<GameObject>(bot, "visualRoot").transform.localPosition;
                report.deathCompletedHipsLocal = animator.GetBoneTransform(HumanBodyBones.Hips).localPosition;
                // First retain the exact no-animation roundtrip control.
                Call(bot, "RestoreRivalNativePose");
                Require(!Get<bool>(bot, "rivalProceduralApplied"), "NATIVE_POSE_RESTORE_REQUIRED_BEFORE_DEATH");
                Call(bot, "RestoreRivalCompletedPose");
                report.cachedPoseHeadRoundtripError = Vector3.Distance(completedHead,
                    animator.GetBoneTransform(HumanBodyBones.Head).position);
                report.cachedPoseHandRoundtripError = Vector3.Distance(completedHand,
                    animator.GetBoneTransform(HumanBodyBones.RightHand).position);
                Require(report.cachedPoseHeadRoundtripError < .001f && report.cachedPoseHandRoundtripError < .001f,
                    "CACHED_PROCEDURAL_POSE_ROUNDTRIP_MUST_BE_EXACT");
                // Then exercise a real native evaluation before the lethal
                // event. RestoreRivalNativePose removes the completed run/root
                // grounding correction before evaluation. This intermediate
                // pose has not passed production LateUpdate and is never the
                // displayed pose. Keep the last completed head as the visual
                // continuity reference; still report the raw native input and
                // retain the same strict 8cm visible continuity/grip checks.
                // Untouched native hips/spine/head may legitimately advance.
                Call(bot, "RestoreRivalNativePose");
                AnimationClipPlayable deathRun = Get<AnimationClipPlayable>(bot, "runPlayable");
                float nativeStep = Mathf.Clamp(Time.deltaTime, .001f, 1f / 30f);
                deathRun.SetTime(deathRun.GetTime() + nativeStep);
                Get<PlayableGraph>(bot, "graph").Evaluate(nativeStep);
                report.deathEvaluatedNativeGraph = true;
                report.deathRawInputHead = animator.GetBoneTransform(HumanBodyBones.Head).position;
                report.deathRawInputVisualRoot = Get<GameObject>(bot, "visualRoot").transform.localPosition;
                report.deathRawInputHipsLocal = animator.GetBoneTransform(HumanBodyBones.Hips).localPosition;
                report.deathRawToCompletedHeadDistance = Vector3.Distance(completedHead, report.deathRawInputHead);
                // This actual native negative control must not accidentally
                // reuse the still-grounded completed pose. The calibrated run
                // input is unsupported until production applies its root fit.
                report.deathRawInputRejectedAsVisibleReference = report.deathRawToCompletedHeadDistance > .08f;
                Require(report.deathRawInputRejectedAsVisibleReference,
                    "RAW_NATIVE_RUN_INPUT_MUST_BE_DISTINCT_FROM_COMPLETED_VISIBLE_POSE");
                observedHeadAtDeath = RivalHeadCollider();
                Require(observedHeadAtDeath != null && observedHeadAtDeath.enabled, "LIVE_HEAD_REQUIRED_BEFORE_REAL_DEATH");
                PrepareCorpsePoolRoundTrip();
                actor.GetComponent<AarisOfflineHealth>().ApplyDamage(10000f, null);
                report.headDeathClearsPose = !observedHeadAtDeath.enabled && !IsRegisteredHead(observedHeadAtDeath);
                Require(report.headDeathClearsPose, "REAL_DEATH_MUST_UNREGISTER_HEAD_IMMEDIATELY");
                VerifyNativeEvaluationDeathPose(completedHead);
                Require(actor.GetComponent<AarisOfflineHealth>().IsDead && !((Behaviour)bot).enabled,
                    "DEATH_MUST_STOP_AI_IMMEDIATELY");
                began = Time.time; stageFrames = 0; phase = 3;
            }
        }

        private static void BeginDetailedReentryCheck()
        {
            // Use real TerrainData for the production virtual support sampler.
            // The existing native floor remains the sole contact surface; this
            // transient metadata is never saved into the project or a scene.
            reentryTerrainData = new TerrainData
            {
                heightmapResolution = 33,
                size = new Vector3(512f, 10f, 512f),
                hideFlags = HideFlags.DontSave
            };
            GameObject terrainObject = Terrain.CreateTerrainGameObject(reentryTerrainData);
            terrainObject.name = "Temporary detailed re-entry support metadata";
            terrainObject.transform.SetParent(root.transform, false);
            terrainObject.transform.position = new Vector3(-256f, 0f, -256f);
            Terrain terrain = terrainObject.GetComponent<Terrain>();
            terrain.drawHeightmap = false; terrain.drawTreesAndFoliage = false;
            terrainObject.GetComponent<TerrainCollider>().enabled = false;
            Set(director, "terrains", new[] { terrain });
            Call(director, "CacheTerrainProbeMetadata");
            VerifyNativeVirtualGroundContact();
            retainedReentryRig = Get<GameObject>(bot, "visualRoot");
            Require(retainedReentryRig != null && retainedReentryRig.activeSelf,
                "DETAILED_REENTRY_MUST_START_WITH_EXISTING_REAL_RIG");
            // Move only the reference player. Production Update must cross the
            // real LOD boundary, retain this same rig and virtualize the actor.
            player.transform.position = actor.transform.position - Vector3.forward * 165f;
            Set(bot, "roamPauseUntil", float.MaxValue);
            Set(bot, "staggeredVisualDelay", 0f); Set(bot, "nextVisualCheck", 0f);
            Set(bot, "nextCameraProbe", float.MaxValue); Set(bot, "lastCameraRelevant", true);
            Physics.SyncTransforms();
            report.reentryCameraCompletionsAtStart = nativeCameraCompletions;
            reentryVisibleFrameStreak = 0;
            reentryPreviousCameraCompletions = nativeCameraCompletions;
            nextReentryPoseTrace = 0f;
            RecordReentryPose("exit-request");
            motionBegan = Time.time; phase = 12;
        }

        private static void AdvanceDetailedReentryCheck(float elapsed)
        {
            if (phase == 12)
            {
                if (!Get<bool>(bot, "virtualBody") || retainedReentryRig.activeSelf)
                {
                    Require(elapsed < 1.5f, "REAL_DETAILED_LOD_EXIT_NOT_OBSERVED");
                    return;
                }
                Require(Get<GameObject>(bot, "visualRoot") == retainedReentryRig &&
                    Get<Animator>(bot, "detailedAnimator") == animator,
                    "SHORT_LOD_EXIT_MUST_RETAIN_THE_SAME_HUMANOID");
                RecordReentryPose("hidden-retained");
                // Negative control for a root-scale reset while culled.
                retainedReentryRig.transform.localScale = approachScale * 1.8f;
                player.transform.position = actor.transform.position - Vector3.forward * 150f;
                Set(bot, "roamPoint", actor.transform.position + actor.transform.forward * 60f);
                Set(bot, "roamPauseUntil", 0f); Set(bot, "roamPace", 4.2f);
                Set(bot, "nextVisualCheck", 0f);
                Physics.SyncTransforms();
                motionBegan = Time.time; phase = 13; return;
            }
            if (phase == 13)
            {
                if (!retainedReentryRig.activeSelf ||
                    Get<int>(bot, "rivalPoseAppliedFrame") != Time.frameCount)
                {
                    reentryVisibleFrameStreak = 0;
                    Require(elapsed < 1.5f, "REAL_DETAILED_LOD_RETURN_NOT_OBSERVED");
                    return;
                }
                Require(Get<bool>(bot, "virtualBody") &&
                    Get<GameObject>(bot, "visualRoot") == retainedReentryRig &&
                    Get<Animator>(bot, "detailedAnimator") == animator,
                    "RETURN_BAND_MUST_EXERCISE_VIRTUAL_ACTOR_WITH_RETAINED_DETAILED_RIG");
                report.reentryScaleRestored = retainedReentryRig.transform.localScale.Equals(approachScale);
                Require(report.reentryScaleRestored, "FIRST_VISIBLE_FRAME_MUST_RESTORE_FITTED_SCALE");
                // The GameView pump runs on Editor update, separately from
                // the late pose observer. Its current or preceding native
                // camera frame must be fresh, then the returned Animator gets
                // another visible frame before measurement begins.
                bool freshCamera = HasFreshReentryCameraObservation();
                reentryPreviousCameraCompletions = nativeCameraCompletions;
                if (!freshCamera || CountVisibleRivalSkins() == 0)
                {
                    reentryVisibleFrameStreak = 0;
                    Require(elapsed < 1.5f, "DETAILED_RETURN_NEEDS_NATIVE_CAMERA_VISIBILITY");
                    return;
                }
                // Returning native grounding can precede the scheduled foot
                // probe by up to its normal budgeted interval. Admit sustained
                // measurement only after both are ready, under the same bound.
                if (!actor.GetComponent<CharacterController>().isGrounded || !Get<bool>(bot, "rivalSupportValid"))
                {
                    reentryVisibleFrameStreak = 0;
                    Require(elapsed < 1.5f, "DETAILED_RETURN_NEEDS_NATIVE_FLOOR_AND_VALID_SUPPORT");
                    return;
                }
                if (reentryVisibleFrameStreak == 0) report.reentrySupportReadySeconds = elapsed;
                if (++reentryVisibleFrameStreak < 2) return;
                report.retainedDetailedReentry = true;
                report.reentryCameraCompletionsAtMeasurementStart = nativeCameraCompletions;
                firstReentryNativeThigh = ReadNativeRivalRotation(animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg));
                RecordReentryPose("visible-return");
                lastMotionPosition = actor.transform.position;
                reentryPreviousPhase = Get<float>(bot, "rivalTravelPhase");
                reentryPreviousThink = Get<float>(bot, "lastSimulationTime");
                report.reentryDistinctCameraFrames = 0; lastReentryCameraFrame = -1;
                motionBegan = Time.time; phase = 14; return;
            }
            if (phase == 14)
            {
                Require(Get<bool>(bot, "virtualBody") && retainedReentryRig.activeSelf &&
                    Get<Animator>(bot, "detailedAnimator") == animator,
                    "DETAILED_RETURN_SAMPLE_MUST_REMAIN_INSIDE_VIRTUAL_HYSTERESIS");
                Require(HasFreshReentryCameraObservation(),
                    "DETAILED_RETURN_MUST_OBSERVE_A_FRESH_NATIVE_RENDER_EVERY_MEASURED_FRAME");
                reentryPreviousCameraCompletions = nativeCameraCompletions;
                report.reentryRenderedFrames++;
                Require(CountVisibleRivalSkins() > 0,
                    "DETAILED_RETURN_MUST_REMAIN_NATIVELY_CAMERA_VISIBLE");
                report.reentryVisibleFrames++;
                if (actor.GetComponent<CharacterController>().isGrounded) report.reentryGroundedFrames++;
                if (Get<bool>(bot, "rivalSupportValid")) report.reentrySupportedFrames++;
                Vector3 travel = actor.transform.position - lastMotionPosition; travel.y = 0f;
                float distance = travel.magnitude;
                lastMotionPosition = actor.transform.position;
                report.detailedReentryFrames++;
                if (distance > .001f) report.detailedReentryMovingFrames++;
                report.detailedReentryTravel += distance;
                report.detailedReentrySeconds = elapsed;
                report.detailedReentryMaximumStep = Mathf.Max(report.detailedReentryMaximumStep, distance);
                report.reentryMaximumNativeThighChange = Mathf.Max(report.reentryMaximumNativeThighChange,
                    Quaternion.Angle(firstReentryNativeThigh, ReadNativeRivalRotation(animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg))));
                float lowerSole = Mathf.Min(
                    animator.GetBoneTransform(HumanBodyBones.LeftFoot).position.y - Get<float>(bot, "rivalLeftAnkleClearance"),
                    animator.GetBoneTransform(HumanBodyBones.RightFoot).position.y - Get<float>(bot, "rivalRightAnkleClearance"));
                report.reentryMinimumSoleGap = Mathf.Min(report.reentryMinimumSoleGap, lowerSole);
                report.reentryMaximumSoleGap = Mathf.Max(report.reentryMaximumSoleGap, lowerSole);
                if (Time.time >= nextReentryPoseTrace)
                {
                    nextReentryPoseTrace = Time.time + .2f;
                    RecordReentryPose("moving-return");
                }
                // Assert observed native movement, not the implementation's
                // smooth-motion flag. A 350ms Transform leap fails this bound.
                float maximumFrameTravel = 5.8f * Mathf.Clamp(Time.deltaTime, 0f, .12f);
                report.detailedReentryMaximumStepExcess = Mathf.Max(report.detailedReentryMaximumStepExcess,
                    distance - maximumFrameTravel);
                float currentPhase = Get<float>(bot, "rivalTravelPhase");
                float travelledPhase = Mathf.Abs(Mathf.DeltaAngle(reentryPreviousPhase * 360f,
                    currentPhase * 360f)) / 360f;
                report.detailedReentryMaximumStrideError = Mathf.Max(report.detailedReentryMaximumStrideError,
                    Mathf.Abs(travelledPhase - distance / Get<float>(bot, "rivalStrideMetres")));
                reentryPreviousPhase = currentPhase;
                float think = Get<float>(bot, "lastSimulationTime");
                if (think > reentryPreviousThink + .0001f)
                {
                    report.detailedReentryThinkTicks++;
                    report.detailedReentryMinimumThinkInterval = Mathf.Min(report.detailedReentryMinimumThinkInterval,
                        think - reentryPreviousThink);
                    reentryPreviousThink = think;
                }
                CapsuleCollider query = RivalQueryCollider();
                CharacterController source = actor.GetComponent<CharacterController>();
                Require(query != null && query.enabled && source.enabled, "DETAILED_RETURN_NATIVE_RECEIVER_REQUIRED");
                Vector3 center = actor.transform.TransformPoint(source.center);
                Ray ray = new Ray(center - actor.transform.right * 3f, actor.transform.right);
                Require(query.Raycast(ray, out RaycastHit hit, 4f), "MOVING_DETAILED_RETURN_MUST_REMAIN_HITTABLE");
                report.detailedReentryMaximumReceiverError = Mathf.Max(report.detailedReentryMaximumReceiverError,
                    Mathf.Abs(hit.distance - (3f - query.radius)));
                Require(report.detailedReentryMaximumStepExcess < .006f,
                    "DETAILED_RETURN_MUST_NOT_SPEND_A_DISTANT_AI_INTERVAL_IN_ONE_FRAME");
                Require(report.detailedReentryMaximumStrideError < .002f,
                    "DETAILED_RETURN_GAIT_MUST_MATCH_EACH_COMPLETED_NATIVE_FRAME");
                Require(report.detailedReentryMaximumReceiverError < .015f,
                    "DETAILED_RETURN_QUERY_MUST_FOLLOW_CURRENT_VISIBLE_NATIVE_POSE");
                // The portrait camera remains close enough to inspect joints;
                // only the fixture player follows at exactly 150m. The bot is
                // never positioned, stepped or animated by this observer.
                player.transform.position = actor.transform.position - Vector3.forward * 150f;
                if (elapsed < 2.4f) return;
                Require(report.detailedReentryMovingFrames >= 20 && report.detailedReentryTravel > 5f &&
                    report.detailedReentryThinkTicks >= 5 && report.detailedReentryThinkTicks <= 9 &&
                    report.detailedReentryMinimumThinkInterval >= .349f,
                    "DETAILED_RETURN_NEEDS_CONTINUOUS_TRAVEL_AND_UNCHANGED_DISTANT_AI_CLOCK");
                report.reentryCameraCompletionsBeforePhoto = nativeCameraCompletions;
                Require(report.reentryRenderedFrames == report.detailedReentryFrames &&
                    report.reentryVisibleFrames == report.detailedReentryFrames &&
                    nativeCameraCompletions - report.reentryCameraCompletionsAtMeasurementStart >= report.detailedReentryFrames,
                    "DETAILED_RETURN_MEASUREMENT_MUST_CONTAIN_CONTINUOUS_NATIVE_RENDERING");
                RecordReentryPose("before-return-photo");
                Require(report.reentryDistinctCameraFrames >= 20,
                    "DETAILED_RETURN_MUST_BE_OBSERVED_IN_TWENTY_DISTINCT_NATIVE_CAMERA_FRAMES");
                CapturePose("detailed-return-running-side", actor.transform.right * 4f + Vector3.up * 1.4f, 1f);
                Require(report.reentryMaximumNativeThighChange > 8f,
                    "DETAILED_RETURN_NATIVE_LEGS_MUST_RUN_WITH_THE_TRAVELLING_ACTOR");
                Require(report.reentryMinimumSoleGap > -.04f && report.reentryMaximumSoleGap < .085f,
                    "DETAILED_RETURN_BOOT_SUPPORT_MUST_NOT_BE_REPLACED_BY_PHASE_ONLY_EVIDENCE");
                Require(report.reentryGroundedFrames == report.detailedReentryFrames &&
                    report.reentrySupportedFrames == report.detailedReentryFrames,
                    "DETAILED_RETURN_MUST_RETAIN_NATIVE_FLOOR_CONTACT_AND_VALID_SUPPORT");
                Require(report.poseFailures.Count == 0, string.Join("; ", report.poseFailures));
                Set(bot, "roamPauseUntil", float.MaxValue);
                motionBegan = Time.time; phase = 15; return;
            }
            if (phase == 15)
            {
                player.transform.position = actor.transform.position - Vector3.forward * 150f;
                if (elapsed > .7f && Get<float>(bot, "rivalActualSpeed") < .05f)
                {
                    float current = Get<float>(bot, "rivalTravelPhase");
                    if (!reentryStopSampled) { reentryStopSampled = true; reentryStoppedPhase = current; }
                    report.detailedReentryStoppedStrideDrift = Mathf.Max(report.detailedReentryStoppedStrideDrift,
                        Mathf.Abs(Mathf.DeltaAngle(reentryStoppedPhase * 360f, current * 360f)) / 360f);
                }
                if (elapsed < 1.5f) return;
                report.detailedReentryStopped = reentryStopSampled &&
                    report.detailedReentryStoppedStrideDrift < .001f &&
                    Get<float>(bot, "rivalActualSpeed") < .05f && Get<float>(bot, "visualBlend") < .05f;
                Require(report.detailedReentryStopped, "STOPPED_DETAILED_RETURN_MUST_SETTLE_GAIT_BETWEEN_AI_TICKS");
                // Re-enter the physical band normally, then retain the original
                // running-death regression with the same actor and Humanoid.
                player.transform.position = actor.transform.position - Vector3.forward * 40f;
                Set(bot, "roamPoint", actor.transform.position + actor.transform.forward * 30f);
                Set(bot, "roamPauseUntil", 0f); Set(bot, "roamPace", 4.2f);
                Physics.SyncTransforms();
                motionBegan = Time.time; phase = 11;
            }
        }

        private static void VerifyNativeVirtualGroundContact()
        {
            // Exercise the actual native Move path with a separate disposable
            // receiver. Its logical path comes from production terrain routing;
            // late-added obstacles must still be resolved by the real CCT.
            GameObject probe = new GameObject("Temporary visible virtual contact control");
            GameObject obstacle = null;
            Component rival = null;
            probe.transform.SetParent(root.transform, false);
            probe.SetActive(false);
            try
            {
                AarisOfflineHealth health = probe.AddComponent<AarisOfflineHealth>();
                CharacterController controller = probe.AddComponent<CharacterController>();
                controller.enabled = false;
                controller.height = 1.8f; controller.radius = .31f;
                controller.center = Vector3.up * .9f; controller.skinWidth = .05f;
                controller.stepOffset = .28f; controller.slopeLimit = 43f;
                rival = probe.AddComponent(Bot); ((Behaviour)rival).enabled = false;
                Set(rival, "owner", director); Set(rival, "health", health); Set(rival, "capsule", controller);
                Set(rival, "virtualBody", true); Set(rival, "lastCameraRelevant", true);
                Set(rival, "smoothVirtualMotion", true); Set(rival, "virtualMotionUsesTravelFacing", true);
                Set(rival, "virtualMotionSpeed", 4.2f);
                probe.SetActive(true);
                Vector3[] path = Get<Vector3[]>(rival, "virtualMotionPath");
                for (int control = 0; control < 3; control++)
                {
                    controller.enabled = false;
                    Vector3 start = new Vector3(15f, .08f, -12f);
                    probe.transform.position = start;
                    controller.enabled = true;
                    Physics.SyncTransforms();
                    object[] arguments = { start, Vector3.forward * 2f, path, 0, Vector3.zero };
                    Require((bool)Call(director, "TryVirtualMotionPath", arguments),
                        "NATIVE_VIRTUAL_CONTACT_NEEDS_A_PRODUCTION_SUPPORTED_PATH");
                    int count = (int)arguments[3];
                    Set(rival, "virtualMotionPoint", 1); Set(rival, "virtualMotionPointCount", count);
                    Set(rival, "virtualMotionActive", true);
                    if (control > 0)
                    {
                        obstacle = GameObject.CreatePrimitive(PrimitiveType.Cube);
                        obstacle.name = control == 1 ? "Late native blocking wall" : "Late native walkable step";
                        obstacle.transform.SetParent(root.transform, false);
                        obstacle.transform.position = start + new Vector3(0f, control == 1 ? .92f : -.02f, .85f);
                        obstacle.transform.localScale = new Vector3(3f, control == 1 ? 2f : .12f, .6f);
                        Physics.SyncTransforms();
                    }
                    Set(rival, "lastMovementTime", Time.time);
                    Call(rival, "AdvanceVisibleVirtualMotion", Time.time);
                    Require((probe.transform.position - start).sqrMagnitude < .00000001f,
                        "ZERO_TIME_VIRTUAL_CONTACT_MUST_NOT_MOVE_OR_SNAP");
                    report.nativeVirtualZeroTimeStill = true;
                    float highest = start.y;
                    for (int frame = 0; frame < (control == 0 ? 8 : 40) && Get<bool>(rival, "virtualMotionActive"); frame++)
                    {
                        Vector3 before = probe.transform.position;
                        Set(rival, "lastMovementTime", Time.time - Time.deltaTime);
                        Call(rival, "AdvanceVisibleVirtualMotion", Time.time);
                        Vector3 actual = probe.transform.position - before; actual.y = 0f;
                        report.nativeVirtualMaximumPlanarStep = Mathf.Max(report.nativeVirtualMaximumPlanarStep, actual.magnitude);
                        Require(actual.magnitude <= 4.2f * Mathf.Clamp(Time.deltaTime, 0f, .12f) + .006f,
                            "NATIVE_VIRTUAL_CONTACT_MUST_KEEP_THE_CAPPED_PLANAR_STEP");
                        highest = Mathf.Max(highest, probe.transform.position.y);
                        if (control == 0)
                        {
                            Require(controller.isGrounded && probe.transform.position.y > -.001f && probe.transform.position.y < .065f,
                                "VISIBLE_VIRTUAL_MOVE_MUST_RESOLVE_REAL_FLOOR_CONTACT");
                            report.nativeVirtualGroundFrames++;
                        }
                    }
                    for (int i = 1; i < count; i++)
                        report.nativeVirtualPathClearanceError = Mathf.Max(report.nativeVirtualPathClearanceError, Mathf.Abs(path[i].y - .08f));
                    Require(report.nativeVirtualPathClearanceError < .00001f,
                        "NATIVE_CONTACT_MUST_PRESERVE_ABSTRACT_PATH_CLEARANCE");
                    if (control == 0)
                        Require(report.nativeVirtualGroundFrames == 8 && probe.transform.position.z > start.z + .4f,
                            "GROUND_CONTACT_CONTROL_MUST_ADVANCE_EIGHT_NATIVE_STEPS");
                    if (control == 1)
                    {
                        float wallNear = obstacle.GetComponent<Collider>().bounds.min.z;
                        report.nativeVirtualWallBlocked = !Get<bool>(rival, "virtualMotionActive") &&
                            probe.transform.position.z < wallNear - controller.radius + controller.skinWidth + .015f && controller.isGrounded;
                        Require(report.nativeVirtualWallBlocked, "LATE_NATIVE_WALL_MUST_STOP_VISIBLE_VIRTUAL_TRAVEL");
                    }
                    if (control == 2)
                    {
                        report.nativeVirtualWalkableStep = highest > .14f &&
                            probe.transform.position.z > start.z + 1.9f && controller.isGrounded && probe.transform.position.y < .065f;
                        Require(report.nativeVirtualWalkableStep, "VISIBLE_VIRTUAL_CONTACT_MUST_CROSS_A_NATIVE_WALKABLE_STEP");
                    }
                    if (obstacle != null) { obstacle.SetActive(false); Object.Destroy(obstacle); obstacle = null; }
                }
            }
            finally
            {
                if (obstacle != null) { obstacle.SetActive(false); Object.Destroy(obstacle); }
                if (rival != null) Set(rival, "owner", null);
                probe.SetActive(false); Object.Destroy(probe);
            }
        }

        private static Quaternion ReadNativeRivalRotation(Transform bone)
        {
            Array poses = Get<Array>(bot, "rivalProceduralBones");
            int count = Get<int>(bot, "rivalProceduralBoneCount");
            for (int i = 0; i < count; i++)
            {
                object pose = poses.GetValue(i);
                if (Get<Transform>(pose, "bone") == bone) return Get<Quaternion>(pose, "nativeRotation");
            }
            throw new InvalidOperationException("NATIVE_RIVAL_BONE_SAMPLE_UNAVAILABLE");
        }

        private static void RecordReentryPose(string stage)
        {
            if (report.reentryPoses.Count >= 24) return;
            PlayableGraph graph = Get<PlayableGraph>(bot, "graph");
            AnimationMixerPlayable mixer = Get<AnimationMixerPlayable>(bot, "animations");
            AnimationClipPlayable run = Get<AnimationClipPlayable>(bot, "runPlayable");
            var row = new ReentryPoseSample
            {
                stage = stage, frame = Time.frameCount, nativeCameraCompletions = nativeCameraCompletions,
                lastNativeCameraFrame = lastNativeCameraFrame, actorEnabled = ((Behaviour)bot).enabled,
                centrallyDormant = Get<bool>(bot, "centrallyDormant"), rigActive = retainedReentryRig.activeInHierarchy,
                animatorEnabled = animator.enabled, animatorInitialized = animator.isInitialized,
                animatorBound = animator.hasBoundPlayables, animatorCulling = animator.cullingMode.ToString(),
                graphPlaying = graph.IsValid() && graph.IsPlaying(), mixerState = mixer.GetPlayState().ToString(),
                runState = run.GetPlayState().ToString(), idleWeight = mixer.GetInputWeight(0), runWeight = mixer.GetInputWeight(1),
                idleTime = mixer.GetInput(0).GetTime(), runTime = run.GetTime(), runSpeed = run.GetSpeed(),
                blend = Get<float>(bot, "visualBlend"), speed = Get<float>(bot, "rivalActualSpeed"),
                phase = Get<float>(bot, "rivalTravelPhase"), actor = actor.transform.position,
                modelLocal = retainedReentryRig.transform.localPosition,
                hipsLocal = animator.GetBoneTransform(HumanBodyBones.Hips).localPosition,
                leftFoot = animator.GetBoneTransform(HumanBodyBones.LeftFoot).position,
                rightFoot = animator.GetBoneTransform(HumanBodyBones.RightFoot).position,
                nativeLeftThigh = ReadNativeRivalRotation(animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg)),
                nativeRightThigh = ReadNativeRivalRotation(animator.GetBoneTransform(HumanBodyBones.RightUpperLeg)),
                head = animator.GetBoneTransform(HumanBodyBones.Head).position, camera = camera.transform.position,
                capsuleGrounded = actor.GetComponent<CharacterController>().isGrounded,
                supportValid = Get<bool>(bot, "rivalSupportValid"), leftLocked = Get<bool>(bot, "rivalLeftPlantLocked"),
                rightLocked = Get<bool>(bot, "rivalRightPlantLocked")
            };
            row.leftSoleGap = row.leftFoot.y - Get<float>(bot, "rivalLeftAnkleClearance");
            row.rightSoleGap = row.rightFoot.y - Get<float>(bot, "rivalRightAnkleClearance");
            foreach (Renderer renderer in Get<Renderer[]>(bot, "detailedRenderers"))
                if (renderer is SkinnedMeshRenderer skin)
                {
                    if (skin.isVisible) row.visibleSkins++;
                    if (skin.enabled && !skin.forceRenderingOff && skin.gameObject.activeInHierarchy) row.enabledSkins++;
                }
            report.reentryPoses.Add(row);
        }

        private static void ObserveNativeCamera(ScriptableRenderContext context, Camera rendered)
        {
            if (rendered != camera) return;
            nativeCameraCompletions++; lastNativeCameraFrame = Time.frameCount;
            // Count only the measured returned actor's observation window.
            // Hidden/activation waiting frames and duplicate native renders
            // in one frame cannot satisfy the twenty-frame visibility gate.
            if (phase == 14 && lastReentryCameraFrame != Time.frameCount)
            {
                lastReentryCameraFrame = Time.frameCount;
                report.reentryDistinctCameraFrames++;
            }
        }

        private static void ObserveBuiltInCamera(Camera rendered)
        {
            if (GraphicsSettings.currentRenderPipeline != null || rendered != camera) return;
            nativeCameraCompletions++; lastNativeCameraFrame = Time.frameCount;
            if (phase == 14 && lastReentryCameraFrame != Time.frameCount)
            {
                lastReentryCameraFrame = Time.frameCount;
                report.reentryDistinctCameraFrames++;
            }
        }

        private static bool HasFreshReentryCameraObservation() =>
            nativeCameraCompletions > reentryPreviousCameraCompletions &&
            lastNativeCameraFrame >= Time.frameCount - 1 && lastNativeCameraFrame <= Time.frameCount;

        private static int CountVisibleRivalSkins()
        {
            int visible = 0;
            foreach (Renderer renderer in Get<Renderer[]>(bot, "detailedRenderers"))
                if (renderer is SkinnedMeshRenderer skin && skin.enabled && !skin.forceRenderingOff &&
                    skin.gameObject.activeInHierarchy && skin.isVisible) visible++;
            return visible;
        }

        private static void RenderActualRivalView()
        {
            if (nativeGameView == null)
            {
                Type gameView = typeof(EditorWindow).Assembly.GetType("UnityEditor.GameView", true);
                nativeGameView = EditorWindow.GetWindow(gameView, false, "Rival native observation", false);
                nativeGameView.position = new Rect(0f, 0f, 384f, 408f);
                Type playView = typeof(EditorWindow).Assembly.GetType("UnityEditor.PlayModeView", true);
                playView.GetProperty("targetSize", Hidden).SetValue(nativeGameView, new Vector2(384f, 384f));
                typeof(EditorWindow).GetMethod("SetPlayModeViewSize", Hidden)
                    .Invoke(nativeGameView, new object[] { new Vector2(384f, 384f) });
            }
            if (renderNativeGameView == null)
                renderNativeGameView = typeof(EditorGUIUtility).GetMethod("RenderPlayModeViewCamerasInternal",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, null,
                    new[] { typeof(RenderTexture), typeof(int), typeof(Vector2), typeof(bool), typeof(bool) }, null);
            Require(renderNativeGameView != null, "NATIVE_RIVAL_GAMEVIEW_ENTRY_REQUIRED");
            if (nativeVisibilityTarget == null)
            {
                nativeVisibilityTarget = new RenderTexture(384, 384, 24, RenderTextureFormat.ARGB32)
                    { name = "Rival QA native visibility", antiAliasing = 1 };
                Require(nativeVisibilityTarget.Create(), "NATIVE_RIVAL_VISIBILITY_TARGET_UNAVAILABLE");
            }
            // An enabled camera in batch mode does not guarantee an actual
            // GameView render. Submit Unity's real camera path so native
            // renderer visibility can wake CullCompletely after LOD re-entry.
            // Never force AlwaysAnimate, change camera masks, move the actor
            // or evaluate its animation graph from this observer.
            lastVisibilitySubmission = Time.frameCount;
            int before = nativeCameraCompletions;
            RenderTexture previous = RenderTexture.active;
            try
            {
                renderNativeGameView.Invoke(null, new object[]
                    { nativeVisibilityTarget, 0, new Vector2(-100f, -100f), false, true });
            }
            finally { RenderTexture.active = previous; }
            Require(nativeCameraCompletions > before && lastNativeCameraFrame == Time.frameCount,
                "QA_NATIVE_GAMEPLAY_CAMERA_MUST_COMPLETE_RENDERING");
            report.nativeGameplayRenderFrames++;
        }

        private static void VerifyMidframePausePose()
        {
            Vector3 head = animator.GetBoneTransform(HumanBodyBones.Head).position;
            Vector3 hand = animator.GetBoneTransform(HumanBodyBones.RightHand).position;
            float previousScale = Time.timeScale;
            Call(bot, "RestoreRivalNativePose");
            try
            {
                Time.timeScale = 0f;
                Call(bot, "LateUpdate");
                report.pauseHeadError = Vector3.Distance(head, animator.GetBoneTransform(HumanBodyBones.Head).position);
                report.pauseHandError = Vector3.Distance(hand, animator.GetBoneTransform(HumanBodyBones.RightHand).position);
                report.midframePauseRetainedPose = report.pauseHeadError < .001f && report.pauseHandError < .001f;
                Require(report.midframePauseRetainedPose, "MIDFRAME_PAUSE_MUST_RESTORE_COMPLETED_HELD_POSE");
            }
            finally { Time.timeScale = previousScale; }
        }

        private static void VerifyNativeEvaluationDeathPose(Vector3 completedHeadBeforeLethal)
        {
            Array poses = Get<Array>(bot, "rivalProceduralBones");
            int count = Get<int>(bot, "rivalProceduralBoneCount");
            var expected = new HashSet<Transform>();
            foreach (HumanBodyBones joint in new[]
            {
                HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.Head,
                HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand,
                HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand,
                HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot,
                HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot
            })
            {
                Transform jointTransform = animator.GetBoneTransform(joint);
                Require(jointTransform != null && expected.Add(jointTransform), "MISSING_OR_DUPLICATE_JOINT_" + joint);
            }
            Require(count == expected.Count, "NATIVE_DEATH_FIXTURE_MUST_EXERCISE_ALL_PROCEDURAL_BONES");
            for (int i = 0; i < count; i++)
            {
                object pose = poses.GetValue(i);
                Transform bone = Get<Transform>(pose, "bone");
                Require(expected.Remove(bone), "UNEXPECTED_OR_REPEATED_PROCEDURAL_BONE");
                report.deathProceduralRotationError = Mathf.Max(report.deathProceduralRotationError,
                    Quaternion.Angle(bone.localRotation, Get<Quaternion>(pose, "completedRotation")));
            }
            Transform model = Get<GameObject>(bot, "visualRoot").transform;
            report.deathRootPositionError = Vector3.Distance(model.localPosition, Get<Vector3>(bot, "rivalCompletedRootPosition"));
            report.deathRootRotationError = Quaternion.Angle(model.localRotation, Get<Quaternion>(bot, "rivalCompletedRootRotation"));
            report.deathRestoredHead = animator.GetBoneTransform(HumanBodyBones.Head).position;
            report.deathRestoredVisualRoot = model.localPosition;
            report.deathRestoredHipsLocal = animator.GetBoneTransform(HumanBodyBones.Hips).localPosition;
            report.deathHeadDisplacement = Vector3.Distance(completedHeadBeforeLethal, report.deathRestoredHead);
            report.deathRawInputHeadDisplacement = Vector3.Distance(report.deathRawInputHead, report.deathRestoredHead);
            report.deathLeftGripError = Vector3.Distance(animator.GetBoneTransform(HumanBodyBones.LeftHand).position,
                Get<Transform>(bot, "rivalSupportGrip").position);
            report.deathRightGripError = Vector3.Distance(animator.GetBoneTransform(HumanBodyBones.RightHand).position,
                Get<Transform>(bot, "rivalTriggerGrip").position);
            Require(report.deathProceduralRotationError < .01f && report.deathRootPositionError < .001f &&
                report.deathRootRotationError < .01f, "NATIVE_EVALUATION_DEATH_MUST_RESTORE_PROCEDURAL_ROTATIONS_AND_ROOT");
            Require(report.deathHeadDisplacement < .08f && report.deathLeftGripError < .09f && report.deathRightGripError < .09f,
                "NATIVE_EVALUATION_DEATH_MUST_KEEP_VISIBLE_HEAD_AND_GRIPS_CONTINUOUS");
        }

        private static CapsuleCollider RivalQueryCollider()
        {
            AarisRivalHitReceiver receiver = actor.GetComponent<AarisRivalHitReceiver>();
            return receiver == null ? null : (CapsuleCollider)typeof(AarisRivalHitReceiver)
                .GetProperty("QueryCollider", Hidden).GetValue(receiver);
        }

        private static void VerifyCrouchedQueries()
        {
            CapsuleCollider receiver = RivalQueryCollider();
            Require(receiver != null && receiver.enabled, "LIVE_CROUCH_QUERY_RECEIVER_REQUIRED");
            report.crouchedQueryHeight = receiver.height;
            Vector3 origin = actor.transform.position - actor.transform.forward * 3f;
            Ray bodyRay = new Ray(origin + Vector3.up * .9f, actor.transform.forward);
            Ray oldHeadRay = new Ray(origin + Vector3.up * 1.65f, actor.transform.forward);
            report.crouchedBodyHit = receiver.Raycast(bodyRay, out _, 5f) &&
                Physics.Raycast(bodyRay, out RaycastHit bodyHit, 5f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                bodyHit.collider == receiver;
            report.crouchedOldHeadMiss = !receiver.Raycast(oldHeadRay, out _, 5f) &&
                !Physics.Raycast(oldHeadRay, 5f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            Require(report.crouchedBodyHit && report.crouchedOldHeadMiss && report.crouchedQueryHeight < 1.42f,
                "CROUCH_QUERY_MUST_KEEP_BODY_AND_REMOVE_OLD_STANDING_HEAD");
            Ray topRay = new Ray(actor.transform.position + Vector3.up * 2.3f, Vector3.down);
            bool nativeFound = actor.GetComponent<CharacterController>().Raycast(topRay, out RaycastHit nativeTop, 3f);
            bool queryFound = receiver.Raycast(topRay, out RaycastHit queryTop, 3f);
            Require(nativeFound && queryFound, "CROUCH_NATIVE_TOP_RAYS_REQUIRED");
            report.crouchedNativeQueryError = Vector3.Distance(nativeTop.point, queryTop.point);
            Require(report.crouchedNativeQueryError < .025f, "CROUCH_QUERY_MUST_MATCH_NATIVE_MOVEMENT_CAPSULE");
            Require(report.crouchShapeSamples.Count >= 3 && report.maximumCrouchQuerySizeError < .025f,
                "TRANSITION_QUERY_SHAPE_MUST_MATCH_NATIVE_SILHOUETTE");
            object[] sightArguments = { player.transform, default(RaycastHit), Vector3.zero };
            bool admitted = (bool)Bot.GetMethod("TryGetSightHitAndOrigin", Hidden).Invoke(bot, sightArguments);
            Vector3 shotOrigin = (Vector3)sightArguments[2];
            report.crouchedShotOrigin = admitted && shotOrigin.y - actor.transform.position.y < .91f;
            Require(report.crouchedShotOrigin, "ACTUAL_CROUCHED_SIGHT_AND_SHOT_ORIGIN_REQUIRED");
        }

        private static void ObserveCrouchQueryShape(float amount)
        {
            int bin = Mathf.Clamp((int)(amount * 15f), 0, 15);
            uint bit = 1u << bin;
            if ((crouchShapeBins & bit) != 0u) return;
            CharacterController body = actor.GetComponent<CharacterController>();
            CapsuleCollider receiver = RivalQueryCollider();
            Require(receiver != null && receiver.enabled, "TRANSITION_QUERY_RECEIVER_REQUIRED");
            Vector3 center = actor.transform.TransformPoint(body.center);
            Ray top = new Ray(center + Vector3.up * 2f, Vector3.down);
            Ray bottom = new Ray(center - Vector3.up * 2f, Vector3.up);
            RaycastHit nativeTop = default, nativeBottom = default, queryTop = default, queryBottom = default;
            Require(body.Raycast(top, out nativeTop, 4f) &&
                body.Raycast(bottom, out nativeBottom, 4f), "TRANSITION_NATIVE_HEIGHT_RAYS_REQUIRED");
            Require(receiver.Raycast(top, out queryTop, 4f) &&
                receiver.Raycast(bottom, out queryBottom, 4f), "TRANSITION_QUERY_HEIGHT_RAYS_REQUIRED");
            // Dimensions are independent of the CCT's fixed-clock query pose.
            // The final held pose separately checks world-space top alignment.
            Vector3 nativeCenter = (nativeTop.point + nativeBottom.point) * .5f;
            Vector3 queryCenter = (queryTop.point + queryBottom.point) * .5f;
            RaycastHit nativeLeft = default, nativeRight = default, queryLeft = default, queryRight = default;
            Require(body.Raycast(new Ray(nativeCenter - Vector3.right * 2f, Vector3.right), out nativeLeft, 4f) &&
                body.Raycast(new Ray(nativeCenter + Vector3.right * 2f, Vector3.left), out nativeRight, 4f),
                "TRANSITION_NATIVE_RADIUS_RAYS_REQUIRED");
            Require(receiver.Raycast(new Ray(queryCenter - Vector3.right * 2f, Vector3.right), out queryLeft, 4f) &&
                receiver.Raycast(new Ray(queryCenter + Vector3.right * 2f, Vector3.left), out queryRight, 4f),
                "TRANSITION_QUERY_RADIUS_RAYS_REQUIRED");
            var sample = new CrouchShapeSample { configuredHeight = body.height, configuredRadius = body.radius,
                nativeHeight = nativeTop.point.y - nativeBottom.point.y, queryHeight = queryTop.point.y - queryBottom.point.y,
                nativeRadius = (nativeRight.point.x - nativeLeft.point.x) * .5f,
                queryRadius = (queryRight.point.x - queryLeft.point.x) * .5f,
                skinWidth = body.skinWidth, actorPosition = actor.transform.position, nativeTop = nativeTop.point, queryTop = queryTop.point };
            report.maximumCrouchQuerySizeError = Mathf.Max(report.maximumCrouchQuerySizeError,
                Mathf.Abs(sample.nativeHeight - sample.queryHeight), Mathf.Abs(sample.nativeRadius - sample.queryRadius));
            report.crouchShapeSamples.Add(sample); crouchShapeBins |= bit;
        }

        private static void VerifyRestoredStandingQueries()
        {
            CharacterController source = actor.GetComponent<CharacterController>();
            CapsuleCollider receiver = RivalQueryCollider();
            Require(receiver != null && receiver.enabled, "RESTORED_BODY_QUERY_REQUIRED");
            report.restoredStandingHeight = source.height;
            Vector3 center = actor.transform.TransformPoint(source.center);
            Ray top = new Ray(center + Vector3.up * 2f, Vector3.down);
            Ray bottom = new Ray(center - Vector3.up * 2f, Vector3.up);
            RaycastHit nativeTop = default, nativeBottom = default, queryTop = default, queryBottom = default;
            Require(source.Raycast(top, out nativeTop, 4f) && source.Raycast(bottom, out nativeBottom, 4f) &&
                receiver.Raycast(top, out queryTop, 4f) && receiver.Raycast(bottom, out queryBottom, 4f),
                "RESTORED_NATIVE_AND_BODY_QUERY_DIMENSIONS_REQUIRED");
            report.restoredNativeHeight = nativeTop.point.y - nativeBottom.point.y;
            report.restoredQueryHeight = queryTop.point.y - queryBottom.point.y;
            report.restoredNativeQueryError = Mathf.Max(Vector3.Distance(nativeTop.point, queryTop.point),
                Vector3.Distance(nativeBottom.point, queryBottom.point));
            report.restoredHeadHeight = animator.GetBoneTransform(HumanBodyBones.Head).position.y - actor.transform.position.y;
            // The native CCT is deliberately preserved: its query top is only
            // 1.62m above this actor root. A fixed 1.65m body ray cannot prove
            // head clearance. Measure the expanded native shape separately,
            // then require the actual restored visible head to be hittable.
            int failuresBefore = report.headQueryFailures.Count;
            VerifyVisibleHeadRay("restored-standing-front", actor.transform.forward);
            VerifyVisibleHeadRay("restored-standing-side", actor.transform.right);
            report.restoredStand = report.restoredStandingHeight > 1.79f && report.restoredNativeHeight > 1.43f &&
                report.restoredQueryHeight > 1.43f && report.restoredNativeQueryError < .025f &&
                report.restoredHeadHeight > 1.55f && report.restoredHeadHeight < 1.90f &&
                report.headQueryFailures.Count == failuresBefore;
            Require(report.restoredStand, "STAND_CLEARANCE_MUST_RESTORE_NATIVE_BODY_AND_VISIBLE_HEAD_RECEIVERS");
        }

        private static void MeasurePlantedFoot(string lockField, string goalField, HumanBodyBones bone,
            HumanBodyBones thighBone, HumanBodyBones shinBone,
            ref bool previouslyLocked, ref Vector3 previousGoal, ref Vector3 start, bool slowSupport = false)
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
                if (slowSupport)
                {
                    report.maximumSlowPlantOverreach = Mathf.Max(report.maximumSlowPlantOverreach,
                        Vector3.Distance(hip, goal) - reach);
                    report.maximumSlowPlantResidual = Mathf.Max(report.maximumSlowPlantResidual,
                        Vector3.Distance(position, goal));
                }
            }
            if (locked && previouslyLocked && (goal - previousGoal).sqrMagnitude < .000001f)
            {
                Vector3 drift = position - start; drift.y = 0f;
                report.maximumPlantedFootDrift = Mathf.Max(report.maximumPlantedFootDrift, drift.magnitude);
                report.plantedFootSamples++;
                if (slowSupport)
                {
                    report.maximumSlowPlantDrift = Mathf.Max(report.maximumSlowPlantDrift, drift.magnitude);
                    report.slowPlantedSamples++;
                }
            }
            else start = position;
            previouslyLocked = locked; previousGoal = goal;
        }

        private static void RecordCompletedPhase(float gap)
        {
            AarisSkinBoundsQA.MeasureAndRequire(Get<GameObject>(bot, "visualRoot"), "running-phase-" + report.completedRunPhases.Count);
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

        private static void VerifyGripFit()
        {
            var fit = Bot.GetMethod("FitRivalGrips", BindingFlags.Static | BindingFlags.NonPublic);
            Require(fit != null, "GRIP_FIT_MISSING");
            var weapon = new GameObject("Grip fit fixture").transform;
            weapon.SetParent(root.transform, false);
            var trigger = new GameObject("Trigger").transform;
            var support = new GameObject("Support").transform;
            trigger.SetParent(weapon, false);
            support.SetParent(weapon, false);
            trigger.localPosition = new Vector3(.015f, -.045f, -.045f);
            support.localPosition = new Vector3(-.04f, -.035f, .265f);

            // The long foregrip must retract three times to reach this palm.
            // Its final local position is already correct. Publishing any
            // intermediate trial would dirty the marker on every stable frame.
            Vector3 left = new Vector3(-.04f, -.035f, -.2f);
            support.hasChanged = false;
            fit.Invoke(null, new object[] { weapon, trigger, support, .43f,
                trigger.position, .4f, left, .48f });
            Require(!support.hasChanged && (support.position - left).magnitude <= .48f,
                "STABLE_FOREGRIP_REWRITTEN");

            // A short reach needs actual receiver translation after retraction.
            fit.Invoke(null, new object[] { weapon, trigger, support, .43f,
                trigger.position, .4f, left, .32f });
            Require(Mathf.Abs(weapon.position.z + .145f) < .0001f &&
                Mathf.Abs(support.position.z - .12f) < .0001f &&
                Mathf.Abs(trigger.position.z + .19f) < .0001f, "GRIP_TRANSLATION_LOST");
        }

        private static void Begin()
        {
            Require(SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "NATIVE_GRAPHICS_REQUIRED");
            report = new Report { unity = Application.unityVersion };
            report.simulationHz = SimulationHz;
            previousCaptureDeltaTime = Time.captureDeltaTime;
            report.previousCaptureDeltaTime = previousCaptureDeltaTime;
            captureDeltaTimeOverridden = true;
            Time.captureDeltaTime = 1f / report.simulationHz;
            report.captureDeltaTime = Time.captureDeltaTime;
            nativeCameraCompletions = 0; lastNativeCameraFrame = -1;
            RenderPipelineManager.endCameraRendering += ObserveNativeCamera;
            Camera.onPostRender += ObserveBuiltInCamera;
            Time.timeScale = 1f; QualitySettings.vSyncCount = 0; Application.targetFrameRate = report.simulationHz;
            root = new GameObject("Temporary actual rival portrait fixture");
            root.AddComponent<AarisRivalPoseFrameObserver>().Completed = SampleCompletedFrame;
            VerifyGripFit();
            PrepareDestroyedQueryCandidates();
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
            var referenceBody = player.AddComponent<CharacterController>();
            referenceBody.height = 1.8f; referenceBody.radius = .31f; referenceBody.center = Vector3.up * .9f;
            lowCeiling = GameObject.CreatePrimitive(PrimitiveType.Cube);
            lowCeiling.name = "Temporary crouch headroom obstacle";
            lowCeiling.transform.SetParent(root.transform, false);
            lowCeiling.transform.localScale = new Vector3(3f, .18f, 3f);
            lowCeiling.SetActive(false);
            camera = new GameObject("Actual rival portrait camera").AddComponent<Camera>();
            camera.transform.SetParent(root.transform, false); camera.tag = "MainCamera";
            camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.18f, .23f, .29f);
            camera.nearClipPlane = .04f; camera.farClipPlane = 150f; camera.fieldOfView = 34f;
            camera.aspect = 1f; camera.allowHDR = false;
            camera.transform.position = new Vector3(0f, 1.1f, 3.4f); camera.transform.LookAt(Vector3.up * .95f);
            director = root.AddComponent<AarisOfflineBRDirector>(); director.enabled = false;
            Set(director, "player", player.transform); Set(director, "playerHealth", player.GetComponent<AarisOfflineHealth>());
            Set(director, "matchEnd", player.GetComponent<AarisOfflineMatchEnd>());
            Set(director, "started", true);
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
            CreatePreparedActors();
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
                if (prewarmStack.Count == 0) { CreatePreparedActors(); return; }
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

        private static void CreatePreparedActors()
        {
            if (SessionState.GetBool(Key + "FootProbeFairness", false)) CreateFootProbeCrowd();
            else CreateActor();
        }

        private static void CreateFootProbeCrowd()
        {
            // These are real initialized production rivals, not a simulated
            // query queue or dummy bone graph. Freeze only their planning
            // deadlines so all one hundred grounded rigs remain detailed for
            // the same bounded observation window. Update, CharacterController
            // movement, native animation and the real LateUpdate foot path run.
            report.scope = "Native Play Mode fairness fixture: 100 initialized production rivals on a native floor, " +
                "normal Update/LateUpdate and CharacterController support. Planning/camera deadlines retain the " +
                "crowded detailed state for 180 frames. Checks real support, bounded service latency and the " +
                "global three-ray ceiling; this is not a full-map or physical-phone performance result.";
            footProbeCrowd = new Component[FootProbeCrowdCount];
            footProbeCrowdBodies = new CharacterController[FootProbeCrowdCount];
            footProbeDeadlines = new float[FootProbeCrowdCount];
            footProbeSamples = new int[FootProbeCrowdCount];
            footProbeLastFrames = new int[FootProbeCrowdCount];
            footProbeObservationFrames = 0;
            footProbeDeadlineField = Bot.GetField("rivalNextFootProbe", Hidden);
            Type queue = Bot.Assembly.GetType("Aaris.MapReview.AarisRivalFootProbeQueue", true);
            footProbeCounterField = queue.GetField("probes", BindingFlags.Static | BindingFlags.NonPublic);
            footProbeFrameField = queue.GetField("probeFrame", BindingFlags.Static | BindingFlags.NonPublic);
            Require(footProbeDeadlineField != null && footProbeCounterField != null && footProbeFrameField != null,
                "PRODUCTION_FOOT_QUERY_OBSERVATION_FIELDS_REQUIRED");
            Array roster = Get<Array>(director, "rivals");
            Require(roster.Length == FootProbeCrowdCount, "FULL_HUNDRED_RIVAL_ROSTER_REQUIRED");
            camera.fieldOfView = 60f;
            camera.transform.position = new Vector3(0f, 15f, -25f);
            camera.transform.LookAt(Vector3.up * .8f);
            for (int i = 0; i < FootProbeCrowdCount; i++)
            {
                GameObject crowdActor = new GameObject("Actual foot-probe rival " + i, typeof(AarisOfflineHealth));
                crowdActor.transform.SetParent(root.transform, false);
                crowdActor.transform.position = new Vector3((i % 10) * 2f - 9f, .06f, (i / 10) * 2f - 9f);
                Component rival = crowdActor.AddComponent(Bot);
                roster.SetValue(rival, i);
                Call(rival, "Initialize", director, crowdActor.GetComponent<AarisOfflineHealth>(),
                    player.transform, player.GetComponent<AarisOfflineHealth>(), i);
                Set(rival, "nextThink", float.MaxValue); Set(rival, "nextLootAt", float.MaxValue);
                Set(rival, "nextVisualCheck", float.MaxValue); Set(rival, "staggeredVisualDelay", float.MaxValue);
                Set(rival, "nextCameraProbe", float.MaxValue); Set(rival, "lastCameraRelevant", true);
                Set(rival, "nextArchitecturalRouteAt", float.MaxValue); Set(rival, "nextSeparationAt", float.MaxValue);
                Set(rival, "roamPoint", crowdActor.transform.position); Set(rival, "roamPauseUntil", float.MaxValue);
                Set(rival, "roamUntil", float.MaxValue); Set(rival, "measureProgressAt", float.MaxValue);
                Call(rival, "SetDetailedRenderVisibility", true);
                Require(Get<bool>(rival, "rivalPoseReady") && Get<GameObject>(rival, "visualRoot").activeInHierarchy,
                    "FULL_NATIVE_HUMANOID_REQUIRED_FOR_EACH_CROWD_SLOT");
                footProbeDeadlineField.SetValue(rival, Time.time);
                footProbeDeadlines[i] = Time.time;
                footProbeCrowd[i] = rival;
                footProbeCrowdBodies[i] = crowdActor.GetComponent<CharacterController>();
            }
            actor = footProbeCrowd[0].gameObject; bot = footProbeCrowd[0];
            animator = Get<Animator>(bot, "detailedAnimator");
            Physics.SyncTransforms();
            report.footProbeCrowdActors = FootProbeCrowdCount;
            phase = 90;
        }

        private static void ObserveFootProbeCrowd()
        {
            footProbeObservationFrames++;
            int queries = (int)footProbeFrameField.GetValue(null) == Time.frameCount
                ? (int)footProbeCounterField.GetValue(null) : 0;
            Require(queries >= 0 && queries <= 3, "NATIVE_FOOT_QUERIES_EXCEEDED_THREE_PER_FRAME");
            report.footProbeCrowdMaximumQueriesPerFrame = Mathf.Max(report.footProbeCrowdMaximumQueriesPerFrame, queries);
            int changed = 0;
            int maximumGap = Mathf.CeilToInt(FootProbeCrowdCount / 3f) + Mathf.CeilToInt(.12f * report.simulationHz) + 6;
            for (int i = 0; i < FootProbeCrowdCount; i++)
            {
                Component rival = footProbeCrowd[i];
                Require(rival != null && ((Behaviour)rival).isActiveAndEnabled &&
                    Get<bool>(rival, "rivalPoseReady") && !Get<bool>(rival, "detailedRenderingSuppressed"),
                    "CROWD_SLOT_LOST_ITS_ACTUAL_DETAILED_RIG");
                if (footProbeObservationFrames > 5)
                    Require(footProbeCrowdBodies[i].enabled && footProbeCrowdBodies[i].isGrounded,
                        "CROWD_SLOT_HAS_NO_NATIVE_GROUNDED_CAPSULE");
                float deadline = (float)footProbeDeadlineField.GetValue(rival);
                if (deadline != footProbeDeadlines[i])
                {
                    Require(deadline > footProbeDeadlines[i] && Get<bool>(rival, "rivalSupportValid"),
                        "CROWD_QUERY_DID_NOT_RESOLVE_REAL_NATIVE_SUPPORT");
                    report.footProbeCrowdMaximumGapFrames = Mathf.Max(report.footProbeCrowdMaximumGapFrames,
                        footProbeObservationFrames - footProbeLastFrames[i]);
                    footProbeLastFrames[i] = footProbeObservationFrames;
                    footProbeSamples[i]++;
                    footProbeDeadlines[i] = deadline;
                    changed++;
                }
                Require(footProbeObservationFrames - footProbeLastFrames[i] <= maximumGap,
                    "CROWD_RIVAL_STARVED_BEHIND_FIXED_LATEUPDATE_ORDER");
            }
            Require(changed == queries, "QUERY_COUNTER_AND_ACTUAL_FLOOR_SAMPLE_CHANGES_DISAGREE");
            report.footProbeCrowdObservedFrames = footProbeObservationFrames;
            if (footProbeObservationFrames < FootProbeCrowdFrames) return;
            int minimum = int.MaxValue;
            for (int i = 0; i < FootProbeCrowdCount; i++) minimum = Mathf.Min(minimum, footProbeSamples[i]);
            Require(minimum >= 4 && report.footProbeCrowdMaximumGapFrames <= maximumGap,
                "EVERY_CROWD_RIVAL_MUST_REPEATEDLY_RECEIVE_BOUNDED_NATIVE_FLOOR_SAMPLES");
            report.footProbeCrowdMinimumSamples = minimum;
            report.footProbeCrowdSamples = footProbeSamples;
            report.footProbeCrowdPassed = true;
            Finish(true, "ACTUAL_HUNDRED_RIVAL_FAIR_FOOT_QUERIES");
        }

        private static void CreateActor()
        {
            report.calibratedLegSurfaceRadius = (float)typeof(AarisOfflineBRDirector)
                .GetProperty("RivalLegSurfaceRadius", Hidden).GetValue(director);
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
            approachScale = Get<GameObject>(bot, "visualRoot").transform.localScale;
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

        private static void PrepareCorpsePoolRoundTrip()
        {
            // Preserve the real first owner's live envelope before its lethal
            // hit. Never manufacture a passive skin or fit a test-only rig.
            corpsePoolPreviousActor = actor;
            corpsePoolRig = Get<GameObject>(bot, "visualRoot");
            Require(corpsePoolRig != null && animator != null && animator.isHuman,
                "CORPSE_POOL_REQUIRES_REAL_PRODUCTION_HUMANOID");
            int capacity = (int)typeof(AarisOfflineBRDirector)
                .GetProperty("RetiredRivalRigCapacity", Hidden).GetValue(director);
            Require(capacity > 0 && Get<int>(director, "retiredRivalRigCount") == 0,
                "CORPSE_POOL_REQUIRES_AN_AVAILABLE_REAL_POOL_SLOT");
            var skins = new List<SkinnedMeshRenderer>();
            var bounds = new List<Bounds>();
            foreach (Renderer renderer in Get<Renderer[]>(bot, "detailedRenderers"))
            {
                if (!(renderer is SkinnedMeshRenderer skin) || skin.sharedMesh == null) continue;
                Require(skin.rootBone == actor.transform, "LIVE_SKIN_MUST_START_IN_FIRST_ACTOR_SPACE");
                skins.Add(skin); bounds.Add(skin.localBounds);
            }
            Require(skins.Count > 0, "CORPSE_POOL_REQUIRES_SKINNED_GEOMETRY");
            corpsePoolSkins = skins.ToArray(); corpsePoolLiveBounds = bounds.ToArray();
            corpsePoolFittedScale = corpsePoolRig.transform.localScale;
            report.corpsePoolSkins = corpsePoolSkins.Length;
            report.corpsePoolRigInstanceId = corpsePoolRig.GetInstanceID();
            report.corpsePoolOriginalActorInstanceId = actor.GetInstanceID();
        }

        private static void ObserveSettledCorpseBounds()
        {
            Require(corpsePoolRig == Get<GameObject>(bot, "visualRoot"),
                "CORPSE_MUST_RETAIN_THE_ORIGINAL_NATIVE_RIG");
            for (int i = 0; i < corpsePoolSkins.Length; i++)
            {
                Bounds bounds = corpsePoolSkins[i].localBounds;
                report.corpsePoolSettledBoundsChange = Mathf.Max(report.corpsePoolSettledBoundsChange,
                    Vector3.Distance(bounds.center, corpsePoolLiveBounds[i].center),
                    Vector3.Distance(bounds.size, corpsePoolLiveBounds[i].size));
            }
            // A reset test is vacuous if its source never left the live box.
            Require(report.corpsePoolSettledBoundsChange > .1f,
                "CORPSE_POOL_CONTROL_REQUIRES_A_CHANGED_FALL_ENVELOPE");
        }

        private static void BeginCorpsePoolReturn()
        {
            Require(corpsePoolRig != null && !corpsePoolRig.activeInHierarchy &&
                corpsePoolRig.transform.parent == director.transform &&
                Get<int>(director, "retiredRivalRigCount") == 1,
                "REAL_CORPSE_RETIREMENT_MUST_ADMIT_THE_SAME_RIG_TO_THE_POOL");
            var roster = (Array)Get<object>(director, "rivals");
            Require(roster.GetValue(0) == null && roster.GetValue(1) == null,
                "DEAD_ROSTER_SLOT_MUST_BE_RELEASED_BEFORE_NEW_ACTOR_INITIALIZATION");
            actor = new GameObject("Actual rival reusing retired corpse Humanoid", typeof(AarisOfflineHealth));
            actor.transform.SetParent(root.transform, false);
            actor.transform.SetPositionAndRotation(new Vector3(3f, .06f, 2f), Quaternion.Euler(0f, 73f, 0f));
            player.transform.position = actor.transform.position - Vector3.forward * 20f;
            camera.transform.position = actor.transform.position + new Vector3(2.1f, 1.35f, 3.5f);
            camera.transform.LookAt(actor.transform.position + Vector3.up * .95f);
            bot = actor.AddComponent(Bot);
            roster.SetValue(bot, 1);
            Set(director, "activeRivals", 1);
            // Initialize owns BuildVisual -> TakeRetiredRivalRig -> graph
            // creation -> fit/culling reset. No test-side Fit/Rebind/bounds
            // assignment may repair a broken production handoff here.
            Call(bot, "Initialize", director, actor.GetComponent<AarisOfflineHealth>(),
                player.transform, player.GetComponent<AarisOfflineHealth>(), 1);
            report.corpsePoolSameNativeRig = ReferenceEquals(Get<GameObject>(bot, "visualRoot"), corpsePoolRig);
            report.corpsePoolNewActorInstanceId = actor.GetInstanceID();
            Require(report.corpsePoolSameNativeRig && actor != corpsePoolPreviousActor &&
                corpsePoolRig.transform.parent == actor.transform && Get<int>(director, "retiredRivalRigCount") == 0,
                "NEW_ACTOR_MUST_TAKE_THE_EXACT_RETIRED_NATIVE_CORPSE_RIG");
            Require(Vector3.Distance(corpsePoolRig.transform.localScale, corpsePoolFittedScale) < .00001f,
                "CORPSE_POOL_RETURN_MUST_NOT_RESCALE_THE_HUMANOID");
            VerifyReturnedSkinBounds();
            Set(bot, "carriedGun", AarisWeaponCatalog.Get("AssaultRifle"));
            Set(bot, "carriedMagazine", 30); Set(bot, "carriedReserve", 90);
            Set(bot, "nextThink", float.MaxValue); Set(bot, "nextLootAt", float.MaxValue);
            Set(bot, "nextVisualCheck", float.MaxValue); Set(bot, "staggeredVisualDelay", float.MaxValue);
            Set(bot, "nextCameraProbe", float.MaxValue); Set(bot, "lastCameraRelevant", true);
            Set(bot, "nextArchitecturalRouteAt", float.MaxValue); Set(bot, "nextSeparationAt", float.MaxValue);
            Set(bot, "roamPoint", actor.transform.position); Set(bot, "roamPauseUntil", float.MaxValue);
            Set(bot, "roamUntil", float.MaxValue); Set(bot, "measureProgressAt", float.MaxValue);
            Call(bot, "SetDetailedRenderVisibility", true);
            animator = Get<Animator>(bot, "detailedAnimator");
            Require(animator != null && animator.isHuman && Get<bool>(bot, "rivalPoseReady"),
                "POOLED_CORPSE_RETURN_REQUIRES_A_NEW_LIVE_PRODUCTION_GRAPH");
            // The pool transfers a passive rig, not the old actor's armor.
            // Equip the new actor through real health authority before the
            // pooled standing photo applies its unchanged helmet-fit checks.
            AarisOfflineHealth pooledHealth = actor.GetComponent<AarisOfflineHealth>();
            Require(pooledHealth.HelmetDurability <= .01f,
                "POOLED_NEW_ACTOR_MUST_START_WITHOUT_HELMET");
            Require(pooledHealth.TryEquipHelmet(), "POOLED_ACTOR_HELMET_EQUIP_REQUIRED");
            Physics.SyncTransforms(); stageFrames = 0; phase = 91;
        }

        private static void VerifyReturnedSkinBounds()
        {
            for (int i = 0; i < corpsePoolSkins.Length; i++)
            {
                SkinnedMeshRenderer skin = corpsePoolSkins[i];
                Require(skin != null && skin.transform.IsChildOf(actor.transform) &&
                    skin.rootBone == actor.transform && !skin.updateWhenOffscreen,
                    "POOLED_SKIN_MUST_USE_NEW_ACTOR_ROOT_AND_RETAIN_NATIVE_CULLING");
                Bounds bounds = skin.localBounds;
                float error = Mathf.Max(Vector3.Distance(bounds.center, corpsePoolLiveBounds[i].center),
                    Vector3.Distance(bounds.size, corpsePoolLiveBounds[i].size));
                report.corpsePoolMaximumBoundsResetError = Mathf.Max(report.corpsePoolMaximumBoundsResetError, error);
                Require(error < .00001f, "POOLED_CORPSE_BOUNDS_MUST_RESET_TO_THE_ORIGINAL_LIVE_ENVELOPE");
            }
            report.corpsePoolNewActorRoot = report.corpsePoolLiveBoundsRestored = true;
        }

        private static void ObserveCorpsePoolReturn()
        {
            stageFrames++; report.corpsePoolObservedFrames = stageFrames;
            Require(Get<int>(bot, "rivalPoseAppliedFrame") == Time.frameCount,
                "POOLED_CORPSE_RETURN_MUST_OBSERVE_REAL_PRODUCTION_LATEUPDATE");
            VerifyReturnedSkinBounds();
            camera.transform.position = actor.transform.position + new Vector3(2.1f, 1.35f, 3.5f);
            camera.transform.LookAt(actor.transform.position + Vector3.up * .95f);
            if (stageFrames != 1 && stageFrames < 45) return;
            AarisSkinBoundsQA.MeasureAndRequire(corpsePoolRig, "pooled-corpse-return-" + stageFrames);
            if (stageFrames < 45) return;
            CapturePose("pooled-corpse-return-standing", actor.transform.right * 3.4f + Vector3.up * 1.4f, .95f);
            Pose pose = report.poses[report.poses.Count - 1];
            Require(pose.name == "pooled-corpse-return-standing", "POOLED_CORPSE_RETURN_PHOTO_REQUIRED");
            report.corpsePoolIdleHeight = pose.skinHeight;
            Require(Mathf.Abs(pose.skinHeight - 1.78f) <= .025f,
                "POOLED_CORPSE_RETURN_MUST_RETAIN_ACTUAL_HUMAN_HEIGHT");
            Require(report.poseFailures.Count == 0, string.Join("; ", report.poseFailures));
            report.corpsePoolContainsSkin = true;

            // Close-range camera rejection leaves the pooled rig active.
            // Kill it before another live LateUpdate could hide the gun.
            Transform weapon = Get<Transform>(bot, "rivalHeldWeapon");
            Require(weapon != null && weapon.gameObject.activeInHierarchy, "LIVE_POOLED_WEAPON_REQUIRED");
            Call(bot, "SetDetailedRenderVisibility", false);
            Require(corpsePoolRig.activeInHierarchy && Get<bool>(bot, "detailedRenderingSuppressed") &&
                weapon.gameObject.activeInHierarchy, "HIDDEN_DEATH_REQUIRES_ACTIVE_SUPPRESSED_RIG");
            actor.GetComponent<AarisOfflineHealth>().ApplyDamage(10000f, null);
            Require(Get<bool>(bot, "rivalDeathFalling") && Get<Behaviour>(bot, "rivalCorpsePresentation").enabled &&
                !Get<bool>(bot, "rivalDeathPoseVisible") && !Get<bool>(bot, "rivalDeathBoundsReady") &&
                !weapon.gameObject.activeSelf, "HIDDEN_DEATH_MUST_RETIRE_WITHOUT_POSE_OR_WEAPON");
            Finish(true, "ACTUAL_RIVAL_PLAYMODE_PHOTOS_AND_POSE_LIFECYCLE");
        }

        private static void VerifyVisibleHeadRay(string stance, Vector3 axis)
        {
            CharacterController source = actor.GetComponent<CharacterController>();
            CapsuleCollider receiver = RivalQueryCollider();
            var sample = new HeadRaySample { stance = stance,
                head = animator.GetBoneTransform(HumanBodyBones.Head).position,
                configuredHeight = source.height, receiverHeight = receiver != null ? receiver.height : 0f };
            // Use the actual completed visible head, including its forward/back
            // offset. Fixed y probes alone cannot validate a freshly fitted rig.
            sample.rayOrigin = sample.head + axis * 3f;
            sample.rayDirection = -axis;
            Ray ray = new Ray(sample.rayOrigin, sample.rayDirection);
            sample.nativeHit = source.Raycast(ray, out RaycastHit native, 6f);
            sample.nativePoint = sample.nativeHit ? native.point : Vector3.zero;
            RaycastHit received = default;
            sample.receiverHit = receiver != null && receiver.Raycast(ray, out received, 6f);
            sample.receiverPoint = sample.receiverHit ? received.point : Vector3.zero;
            SphereCollider anatomicalHead = RivalHeadCollider();
            sample.anatomicalHeadHit = anatomicalHead != null && anatomicalHead.enabled && anatomicalHead.Raycast(ray, out _, 6f);
            if (anatomicalHead != null)
            {
                sample.headRadius = anatomicalHead.radius;
                sample.anatomicalHeadCenter = anatomicalHead.bounds.center;
            }
            Ray topRay = new Ray(actor.transform.position + Vector3.up * 2.5f, Vector3.down);
            sample.nativeTopHit = source.Raycast(topRay, out RaycastHit nativeTop, 3f);
            sample.nativeTop = sample.nativeTopHit ? nativeTop.point : Vector3.zero;
            RaycastHit receivedTop = default;
            sample.receiverTopHit = receiver != null && receiver.Raycast(topRay, out receivedTop, 3f);
            sample.receiverTop = sample.receiverTopHit ? receivedTop.point : Vector3.zero;
            sample.headAboveReceiverTop = sample.receiverTopHit ? sample.head.y - sample.receiverTop.y : 999f;
            Bounds body = source.bounds;
            sample.sourceHeadThreshold = body.min.y + body.size.y * .79f;
            if (Physics.Raycast(ray, out RaycastHit scene, 6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                (scene.collider == receiver || scene.collider == anatomicalHead))
            {
                MethodInfo canonical = typeof(AarisRivalHitReceiver).GetMethod("TryGetCanonicalSource",
                    BindingFlags.Static | BindingFlags.NonPublic);
                object[] args = { scene.collider, null };
                sample.canonicalSceneHit = canonical != null && (bool)canonical.Invoke(null, args) &&
                    (CharacterController)args[1] == source;
                sample.actualHeadRegion = body.size.y > .28f && scene.point.y >= sample.sourceHeadThreshold;
                sample.canonicalHeadAlias = IsRegisteredHead(scene.collider);
                sample.healthHeadshot = ApplyClassificationProbe(scene.collider, scene.point, true, out sample.healthLoss);
            }
            report.visibleHeadRays.Add(sample);
            if (!sample.anatomicalHeadHit || !sample.canonicalSceneHit || !sample.healthHeadshot)
                report.headQueryFailures.Add(stance + ": VISIBLE_HEAD_MUST_BE_HITTABLE_THROUGH_CANONICAL_RECEIVER");
        }

        private static SphereCollider RivalHeadCollider()
        {
            AarisRivalHitReceiver receiver = actor.GetComponent<AarisRivalHitReceiver>();
            return receiver == null ? null : (SphereCollider)typeof(AarisRivalHitReceiver)
                .GetProperty("HeadCollider", Hidden).GetValue(receiver);
        }

        private static bool IsRegisteredHead(Collider candidate) =>
            (bool)typeof(AarisRivalHitReceiver).GetMethod("IsHeadQueryReceiver", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { candidate });

        private static void ObserveHeadProbeDamage(AarisOfflineHealth health, AarisDamageNotice notice)
        { probeDamageEvents++; probeHeadshot = notice.Headshot; probeDamageLoss = notice.Amount; }

        private static bool ApplyClassificationProbe(Collider collider, Vector3 point, bool expectedHeadshot, out float loss)
        {
            AarisOfflineHealth health = actor.GetComponent<AarisOfflineHealth>();
            probeDamageEvents = 0; probeHeadshot = false; probeDamageLoss = 0f;
            health.DamageReceived += ObserveHeadProbeDamage;
            try
            {
                MethodInfo apply = typeof(AarisEquippedGun).GetMethod("ApplyDamage", BindingFlags.Static | BindingFlags.NonPublic,
                    null, new[] { typeof(Collider), typeof(float), typeof(GameObject), typeof(Vector3?), typeof(float) }, null);
                Require(apply != null, "REAL_GUN_DAMAGE_AUTHORITY_REQUIRED");
                bool accepted = (bool)apply.Invoke(null, new object[] { collider, 4f, null, (Vector3?)point, 1.75f });
                loss = probeDamageLoss;
                return accepted && probeDamageEvents == 1 && probeDamageLoss > 0f && probeHeadshot == expectedHeadshot;
            }
            finally
            {
                health.DamageReceived -= ObserveHeadProbeDamage;
                health.RestoreHealth(health.MaximumHealth);
            }
        }

        private static bool SceneContainsHead(Ray ray, SphereCollider head)
        {
            int count = Physics.RaycastNonAlloc(ray, headQueryProbeHits, 6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            Require(count < headQueryProbeHits.Length, "HEAD_QUERY_CONTROL_SATURATED");
            for (int i = 0; i < count; i++) if (headQueryProbeHits[i].collider == head) return true;
            return false;
        }

        private static void VerifyHeadQueryControls()
        {
            VerifyDestroyedQueryCandidates();
            AarisRivalHitReceiver receiver = actor.GetComponent<AarisRivalHitReceiver>();
            SphereCollider head = RivalHeadCollider();
            Require(receiver != null && head != null && head.enabled, "PREWARMED_HEAD_QUERY_REQUIRED");
            Rigidbody preparedBody = head.GetComponent<Rigidbody>();
            Require(preparedBody != null && head.attachedRigidbody == preparedBody,
                "ACTIVE_HEAD_MUST_HAVE_ITS_OWN_PREWARMED_NATIVE_RIGIDBODY");
            int preparedId = head.GetInstanceID(), preparedBodyId = preparedBody.GetInstanceID();
            Vector3 center = head.bounds.center;
            float radius = head.radius;
            report.anatomicalHeadRadius = radius;
            Require(radius >= .085f && radius <= .125f && (int)head.excludeLayers == -1 &&
                head.layerOverridePriority == 1 && !head.isTrigger && preparedBody.isKinematic,
                "ANATOMICAL_HEAD_MUST_BE_BOUNDED_QUERY_ONLY_SHAPE");
            var publish = (Action<Vector3, float>)Delegate.CreateDelegate(typeof(Action<Vector3, float>), receiver,
                typeof(AarisRivalHitReceiver).GetMethod("PublishHeadPose", Hidden));
            Ray headRay = new Ray(center + actor.transform.forward * 3f, -actor.transform.forward);
            Ray bodyRay = new Ray(actor.transform.position + Vector3.up * .9f + actor.transform.forward * 3f,
                -actor.transform.forward);
            CapsuleCollider body = RivalQueryCollider();
            report.headBodyDamageUnchanged = Physics.Raycast(bodyRay, out RaycastHit bodyHit, 6f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) && bodyHit.collider == body &&
                ApplyClassificationProbe(bodyHit.collider, bodyHit.point, false, out _);
            Require(report.headBodyDamageUnchanged, "LOW_BODY_HIT_MUST_REMAIN_SINGLE_BODY_DAMAGE");
            Vector3 wallPosition = lowCeiling.transform.position, wallScale = lowCeiling.transform.localScale;
            Quaternion wallRotation = lowCeiling.transform.rotation;
            try
            {
                lowCeiling.transform.SetPositionAndRotation(center + actor.transform.forward,
                    Quaternion.LookRotation(actor.transform.forward));
                lowCeiling.transform.localScale = new Vector3(1f, 1f, .10f);
                lowCeiling.SetActive(true); Physics.SyncTransforms();
                // Keep the exact production nearest-external-hit selection;
                // an anatomical head must never outrank closer cover.
                AarisEquippedGun gun = player.GetComponentInChildren<AarisEquippedGun>(true);
                if (gun == null) gun = player.AddComponent<AarisEquippedGun>();
                object[] args = { headRay, 6f, player.transform, default(RaycastHit) };
                bool found = (bool)typeof(AarisEquippedGun).GetMethod("FirstExternalHit", Hidden).Invoke(gun, args);
                report.headWallWins = found && ((RaycastHit)args[3]).collider == lowCeiling.GetComponent<Collider>();
                Require(report.headWallWins, "NEARER_NATIVE_WALL_MUST_BLOCK_HEAD_QUERY");
            }
            finally
            {
                lowCeiling.SetActive(false);
                lowCeiling.transform.SetPositionAndRotation(wallPosition, wallRotation);
                lowCeiling.transform.localScale = wallScale;
                Physics.SyncTransforms();
            }
            // An isolated registered-head classification control deliberately
            // lies below the old body threshold. It is restored immediately;
            // no portrait or movement metric uses this diagnostic pose.
            Vector3 lowHead = actor.transform.position + Vector3.up * .9f;
            publish(lowHead, radius);
            report.registeredLowHeadClassifies = IsRegisteredHead(head) &&
                ApplyClassificationProbe(head, lowHead, true, out _);
            Require(report.registeredLowHeadClassifies, "EXACT_REGISTERED_HEAD_MUST_NOT_USE_BODY_HEIGHT_HEURISTIC");
            Call(bot, "PublishRivalHeadQuery");
            Call(bot, "SetSimulationBody", true);
            report.headDisableClearsPose = !head.enabled && !IsRegisteredHead(head) && !SceneContainsHead(headRay, head);
            Require(report.headDisableClearsPose, "BODY_DISABLE_MUST_REMOVE_HEAD_ALIAS_IMMEDIATELY");
            Call(bot, "SetSimulationBody", false);
            report.headReentryRequiresPose = !head.enabled && !SceneContainsHead(headRay, head);
            Require(report.headReentryRequiresPose, "BODY_REENTRY_MUST_WAIT_FOR_FRESH_HEAD_POSE");
            Call(bot, "PublishRivalHeadQuery");
            Require(head.enabled && SceneContainsHead(headRay, head), "FRESH_COMPLETED_POSE_MUST_RESTORE_HEAD_QUERY");
            Call(bot, "SetDetailedRenderVisibility", false);
            report.headSuppressionClearsPose = !head.enabled && !IsRegisteredHead(head);
            Require(report.headSuppressionClearsPose, "REAL_DETAIL_SUPPRESSION_MUST_REMOVE_HEAD_QUERY");
            Call(bot, "SetDetailedRenderVisibility", true);
            Require(!head.enabled, "RESUMED_ANIMATION_INPUT_MUST_WAIT_FOR_COMPLETED_HEAD_POSE");
            Call(bot, "LateUpdate");
            Require(head.enabled, "COMPLETED_RESUMED_POSE_MUST_RESTORE_HEAD_QUERY");
            // Body-query retirement retains the original source controller and
            // slot head pair in this control. The normal receiver constructor
            // must bind that same pair instead of creating another head.
            Call(receiver, "Dispose");
            Require(!head.enabled && !SceneContainsHead(headRay, head), "RETIRED_BODY_QUERY_MUST_NOT_LEAVE_ORPHAN_HEAD");
            Require(head.GetComponent<Rigidbody>() == preparedBody,
                "BODY_RETIREMENT_MUST_RETAIN_SLOT_OWNED_HEAD_RIGIDBODY");
            Set(bot, "hitReceiver", null);
            Call(bot, "EnsurePhysicalReceiver");
            receiver = actor.GetComponent<AarisRivalHitReceiver>();
            Require(receiver != null && Get<AarisRivalHitReceiver>(bot, "hitReceiver") == receiver,
                "BODY_READMISSION_MUST_CREATE_AND_BIND_CANONICAL_RECEIVER");
            SphereCollider restored = RivalHeadCollider();
            Require(restored != null, "BODY_READMISSION_MUST_REBIND_PREWARMED_HEAD_SHAPE");
            // Identity while disabled is an owned-component question. Verify
            // the native collider attachment again after its shape is enabled.
            Rigidbody restoredBody = restored.GetComponent<Rigidbody>();
            report.headRetirementReusesSlot = restored == head && restored.GetInstanceID() == preparedId &&
                restoredBody != null && restoredBody == preparedBody && restoredBody.GetInstanceID() == preparedBodyId && !restored.enabled;
            Require(report.headRetirementReusesSlot, "HEAD_REENTRY_MUST_REUSE_PREWARMED_SLOT_AND_WAIT_FOR_POSE");
            Call(bot, "PublishRivalHeadQuery");
            Require(head.enabled && head.attachedRigidbody == preparedBody,
                "REPUBLISHED_HEAD_MUST_REATTACH_TO_THE_SAME_NATIVE_RIGIDBODY");
            publish = (Action<Vector3, float>)Delegate.CreateDelegate(typeof(Action<Vector3, float>), receiver,
                typeof(AarisRivalHitReceiver).GetMethod("PublishHeadPose", Hidden));
            for (int i = 0; i < 64; i++) publish(center, radius);
            using (var allocation = new AarisCombatSoakAllocationScope())
            {
                report.headPublicationControlPassed = true;
                report.headPublicationByteCounterSupported = allocation.ByteCounterSupported;
                allocation.Start();
                for (int i = 0; i < 1000; i++) publish(center, radius);
                AarisCombatSoakAllocationScope.Measurement observed = allocation.Stop();
                report.headPublicationAllocationEvents = observed.events;
                report.headPublicationBytes = allocation.ByteCounterSupported ? observed.bytes : -1;
                Require(observed.events == 0 && (!allocation.ByteCounterSupported || observed.bytes == 0),
                    "WARM_ANATOMICAL_HEAD_PUBLICATION_MUST_NOT_ALLOCATE");
            }
            VerifyFarHeadTransition(head, radius);
            Call(bot, "PublishRivalHeadQuery");
        }

        private static void PrepareDestroyedQueryCandidates()
        {
            // Keep actual managed wrappers after ordinary native destruction.
            // All shapes are created under an inactive temporary parent so
            // these negative controls never enter the fixture's physics scene.
            var group = new GameObject("Temporary destroyed receiver candidates");
            group.transform.SetParent(root.transform, false); group.SetActive(false);
            var capsule = new GameObject("Destroyed capsule candidate");
            capsule.transform.SetParent(group.transform, false);
            var sphere = new GameObject("Destroyed sphere candidate");
            sphere.transform.SetParent(group.transform, false);
            var controller = new GameObject("Destroyed controller candidate");
            controller.transform.SetParent(group.transform, false);
            destroyedQueryCandidates = new Collider[]
            {
                capsule.AddComponent<CapsuleCollider>(), sphere.AddComponent<SphereCollider>(),
                controller.AddComponent<CharacterController>()
            };
            Object.Destroy(group);
        }

        private static void VerifyDestroyedQueryCandidates()
        {
            Require(destroyedQueryCandidates != null && destroyedQueryCandidates.Length == 3 &&
                destroyedQueryCandidates[0] is CapsuleCollider && destroyedQueryCandidates[1] is SphereCollider &&
                destroyedQueryCandidates[2] is CharacterController,
                "DESTROYED_QUERY_CONTROLS_MUST_RETAIN_THEIR_MANAGED_TYPES");
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            MethodInfo canonical = typeof(AarisRivalHitReceiver).GetMethod("TryGetCanonicalSource", flags);
            MethodInfo query = typeof(AarisRivalHitReceiver).GetMethod("IsQueryReceiver", flags);
            MethodInfo head = typeof(AarisRivalHitReceiver).GetMethod("IsHeadQueryReceiver", flags);
            MethodInfo source = typeof(AarisRivalHitReceiver).GetMethod("IsActiveSourceCollider", flags);
            object[] canonicalArgs = new object[2], predicateArgs = new object[1];
            foreach (Collider candidate in destroyedQueryCandidates)
            {
                Require(candidate == null && !ReferenceEquals(candidate, null),
                    "QUERY_CONTROL_MUST_BE_NATIVELY_DESTROYED_WITH_A_RETAINED_WRAPPER");
                canonicalArgs[0] = predicateArgs[0] = candidate; canonicalArgs[1] = null;
                Require(!(bool)canonical.Invoke(null, canonicalArgs) && canonicalArgs[1] == null,
                    "DESTROYED_QUERY_CANDIDATE_MUST_NOT_RESOLVE_A_SOURCE");
                Require(!(bool)query.Invoke(null, predicateArgs) && !(bool)head.Invoke(null, predicateArgs) &&
                    !(bool)source.Invoke(null, predicateArgs),
                    "DESTROYED_QUERY_CANDIDATE_MUST_NOT_ENTER_NATIVE_COMPONENT_LOOKUPS");
                report.destroyedQueryCandidateCount++;
            }
            report.destroyedQueryCandidatesRejected = true;
        }

        private static void VerifyFarHeadTransition(SphereCollider head, float detailedRadius)
        {
            GameObject model = Get<GameObject>(bot, "visualRoot");
            bool detailedActive = model.activeSelf, cameraRelevant = Get<bool>(bot, "lastCameraRelevant");
            GameObject existingFar = Get<GameObject>(bot, "farVisualRoot");
            bool farActive = existingFar != null && existingFar.activeSelf;
            // Exercise a denied proxy request before the normal successful
            // handoff. The real renderer, graph and actor remain in the scene.
            float savedCheck = Get<float>(bot, "nextVisualCheck");
            try
            {
                Require(detailedActive && !farActive, "DEFERRED_HANDOFF_REQUIRES_VISIBLE_RIG");
                Set(bot, "farVisualRoot", null);
                Call(bot, "ApplyRivalVisualBand", false, true, true, Time.time);
                Require(model.activeInHierarchy && !Get<bool>(bot, "detailedRenderingSuppressed") &&
                    Get<PlayableGraph>(bot, "graph").IsPlaying() && head.enabled &&
                    Mathf.Abs(Get<float>(bot, "nextVisualCheck") - Time.time - .12f) < .001f,
                    "DEFERRED_PROXY_MUST_KEEP_RIG_VISIBLE_AND_RETRY");
            }
            finally
            {
                Set(bot, "farVisualRoot", existingFar);
                Set(bot, "nextVisualCheck", savedCheck);
            }
            Call(bot, "BuildDistantVisual");
            GameObject far = Get<GameObject>(bot, "farVisualRoot");
            PlayableGraph currentGraph = Get<PlayableGraph>(bot, "graph");
            bool graphWasPlaying = currentGraph.IsPlaying();
            Vector3 old = head.bounds.center;
            try
            {
                Set(bot, "lastCameraRelevant", true);
                Call(bot, "ApplyRivalVisualBand", false, true, true, Time.time);
                Require(!model.activeSelf && far.activeInHierarchy && !currentGraph.IsPlaying(),
                    "READY_PROXY_MUST_REPLACE_THE_RIG_IN_ONE_TICK");
                Require((bool)Call(bot, "PublishRivalFarHeadQuery"), "VISIBLE_FAR_LOD_MUST_PUBLISH_AUTHORED_HEAD");
                MeshRenderer proxy = far.GetComponent<MeshRenderer>();
                Mesh geometry = far.GetComponent<MeshFilter>().sharedMesh;
                Require(geometry != null && Mathf.Abs(geometry.bounds.min.y) < .001f &&
                    geometry.vertexCount <= 160 && geometry.GetIndexCount(0) <= 900 &&
                    geometry.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color) &&
                    proxy != null && proxy.sharedMaterial != null && proxy.sharedMaterial.enableInstancing,
                    "FAR_SOLE_OR_INSTANCED_GEOMETRY_BUDGET");
                Require(proxy != null && proxy.enabled && !proxy.forceRenderingOff &&
                    Mathf.Abs(proxy.bounds.size.y - 1.78f) < .005f &&
                    proxy.bounds.size.x < .80f && proxy.bounds.size.z < .80f &&
                    geometry.subMeshCount == 1,
                    "FAR_HUMAN_HEIGHT_WIDTH_AND_SINGLE_SUBMESH_REQUIRED");
                Vector3 expected = far.transform.TransformPoint(new Vector3(0f, 1.65f, 0f));
                report.farHeadRadius = head.radius;
                report.headFarPoseFresh = head.enabled && Mathf.Abs(head.radius - .15f) < .0001f &&
                    Vector3.Distance(head.bounds.center, expected) < .001f;
                Require(report.headFarPoseFresh, "FAR_LOD_MUST_USE_ITS_OWN_HEAD_CENTER_AND_RADIUS");
                Call(actor.GetComponent<AarisRivalHitReceiver>(), "ClearHeadPose");
                far.SetActive(false); Call(bot, "PublishRivalHeadQuery");
                report.headRigReleaseClearsPose = !head.enabled && !IsRegisteredHead(head);
                Require(report.headRigReleaseClearsPose, "HIDDEN_RIG_AND_LOD_MUST_RELEASE_HEAD_QUERY");
                far.SetActive(true); Call(bot, "PublishRivalFarHeadQuery");
                Require(head.enabled && Vector3.Distance(head.bounds.center, expected) < .001f,
                    "VISIBLE_FAR_REENTRY_MUST_PUBLISH_FRESH_POSE");
            }
            finally
            {
                far.SetActive(farActive); model.SetActive(detailedActive);
                Set(bot, "lastCameraRelevant", cameraRelevant);
                if (detailedActive)
                {
                    Call(bot, "SynchronizeAnimationPose");
                    if (graphWasPlaying) currentGraph.Play();
                    Call(bot, "LateUpdate");
                }
                else Call(bot, "PublishRivalHeadQuery");
            }
            Require(Mathf.Abs(head.radius - detailedRadius) < .0001f && Vector3.Distance(head.bounds.center, old) < .001f,
                "DETAILED_REENTRY_MUST_RESTORE_NATIVE_ANATOMY");
        }

        private static void VerifyEquippedHelmet()
        {
            AarisOfflineHealth health = actor.GetComponent<AarisOfflineHealth>();
            MethodInfo update = Bot.GetMethod("TryUpdateRivalHelmetPose", Hidden);
            Require(update != null, "EQUIPPED_HELMET_POSE_PATH_REQUIRED");
            var pose = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), bot, update);
            report.bareHeadUnarmored = health.HelmetDurability <= .01f && !pose();
            Require(report.bareHeadUnarmored, "NO_HELMET_VISUAL_WITHOUT_REAL_ARMOR");
            Require(health.TryEquipHelmet(), "ACTUAL_HELMET_EQUIP_REQUIRED");
            report.equippedHelmetVisible = pose();
            Require(report.equippedHelmetVisible, "EQUIPPED_ARMOR_MUST_HAVE_PREWARMED_HELMET");
            Mesh mesh = Get<Mesh>(bot, "rivalFittedHelmetMesh");
            Material material = Get<Material>(bot, "rivalFittedHelmetMaterial");
            Require(mesh != null && material != null && material.shader.isSupported, "NATIVE_SHARED_HELMET_RESOURCES_REQUIRED");
            for (int i = 0; i < 64; i++) pose();
            using (var allocation = new AarisCombatSoakAllocationScope())
            {
                // Constructor verifies a retained positive allocation and an
                // empty scope. A byte counter returning zero is not evidence
                // on this Mono runtime; calibrated native event count is.
                report.helmetCounterPositiveControlPassed = true;
                report.helmetByteCounterSupported = allocation.ByteCounterSupported;
                int accepted = 0;
                allocation.Start();
                for (int i = 0; i < 1000; i++) if (pose()) accepted++;
                AarisCombatSoakAllocationScope.Measurement observed = allocation.Stop();
                report.helmetPoseAllocationEvents = observed.events;
                report.helmetPoseManagedBytes = allocation.ByteCounterSupported ? observed.bytes : -1;
                report.helmetPoseSamples = accepted;
                Require(accepted == 1000 && observed.events == 0 &&
                    (!allocation.ByteCounterSupported || observed.bytes == 0),
                    "WARM_HELMET_POSE_SELECTION_MUST_NOT_ALLOCATE");
            }
            // Real health authority, including absorption and depletion. This
            // is not a visual-only flag or a grant of armor to every rival.
            health.ApplyHitDamage(220f, null, true);
            Require(!health.IsDead, "HELMET_DEPLETION_FIXTURE_MUST_SURVIVE");
            report.depletedHelmetHidden = health.HelmetDurability <= .01f && !pose();
            Require(report.depletedHelmetHidden, "DEPLETED_HELMET_MUST_DISAPPEAR_IMMEDIATELY");
            health.RestoreHealth(health.MaximumHealth);
            Require(health.TryEquipHelmet() && pose(), "HELMET_REEQUIP_MUST_REUSE_PREWARMED_LAYOUT");
            report.helmetSharedResources = mesh == Get<Mesh>(bot, "rivalFittedHelmetMesh") &&
                material == Get<Material>(bot, "rivalFittedHelmetMaterial");
            Require(report.helmetSharedResources, "HELMET_EQUIP_MUST_REUSE_SHARED_MESH_AND_MATERIAL");
        }

        private static float TrunkPitch()
        {
            Vector3 trunk = animator.GetBoneTransform(HumanBodyBones.Head).position -
                animator.GetBoneTransform(HumanBodyBones.Hips).position;
            return Mathf.Atan2(Vector3.Dot(trunk, actor.transform.forward), trunk.y) * Mathf.Rad2Deg;
        }

        private static void CapturePose(string name, Vector3 eyeOffset, float targetHeight)
        {
            Vector3 origin = actor.transform.position;
            camera.transform.position = origin + eyeOffset; camera.transform.LookAt(origin + Vector3.up * targetHeight);
            var pose = new Pose { name = name, actorPosition = origin, actualPlayMode = Application.isPlaying };
            pose.leftFoot = animator.GetBoneTransform(HumanBodyBones.LeftFoot).position;
            pose.rightFoot = animator.GetBoneTransform(HumanBodyBones.RightFoot).position;
            pose.leftSupportPixel = PhotoPixel(new Vector3(pose.leftFoot.x, 0f, pose.leftFoot.z));
            pose.rightSupportPixel = PhotoPixel(new Vector3(pose.rightFoot.x, 0f, pose.rightFoot.z));
            pose.leftHand = animator.GetBoneTransform(HumanBodyBones.LeftHand).position;
            pose.rightHand = animator.GetBoneTransform(HumanBodyBones.RightHand).position;
            pose.head = animator.GetBoneTransform(HumanBodyBones.Head).position;
            if (ExpectUpgrade)
            {
                pose.preStanceLeftFoot = Get<Vector3>(bot, "rivalPosePreStanceLeftFoot");
                pose.preStanceRightFoot = Get<Vector3>(bot, "rivalPosePreStanceRightFoot");
            }
            pose.headAboveAnkles = pose.head.y - Mathf.Min(pose.leftFoot.y, pose.rightFoot.y);
            GameObject model = Get<GameObject>(bot, "visualRoot");
            pose.actorForward = actor.transform.forward;
            pose.trunkPitch = TrunkPitch();
            pose.modelLocalScale = model.transform.localScale;
            pose.modelLocalPosition = model.transform.localPosition;
            pose.humanScale = animator.humanScale;
            MeasureSkin(model, pose);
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
                    Require(pose.trunkPitch >= -3f && pose.trunkPitch <= 15f, "STANDING_TRUNK_PITCH");
                    pose.leftLegRatio = MeasureLeg(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg,
                        HumanBodyBones.LeftFoot, pose.skinHeight);
                    pose.rightLegRatio = MeasureLeg(HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg,
                        HumanBodyBones.RightFoot, pose.skinHeight);
                    foreach (SkinnedMeshRenderer skin in model.GetComponentsInChildren<SkinnedMeshRenderer>())
                    {
                        if (!skin.enabled || skin.forceRenderingOff) continue;
                        pose.rendererHeight = Mathf.Max(pose.rendererHeight, skin.bounds.size.y);
                        Require(Mathf.Abs(skin.bounds.size.y - 1.78f) <= .08f, "STANDING_SKIN_WORLD_BOUNDS");
                    }
                    if (!(Mathf.Abs(pose.skinHeight - 1.78f) <= .025f))
                        report.poseFailures.Add(name + ": ACTUAL_IDLE_SKIN_HEIGHT_NOT_HUMAN_SCALE");
                    if (!(Mathf.Min(pose.leftFoot.y, pose.rightFoot.y) - origin.y < .19f))
                        report.poseFailures.Add(name + ": IDLE_BOOTS_FLOATING");
                    if (!(pose.skinLowestY > -.025f && pose.skinLowestY < .035f))
                        report.poseFailures.Add(name + ": VISIBLE_IDLE_SOLE_MUST_REACH_SUPPORT");
                }
                if ((name.StartsWith("running-", StringComparison.Ordinal) || name == "detailed-return-running-side") &&
                    !(pose.skinLowestY > -.04f && pose.skinLowestY < .085f))
                    report.poseFailures.Add(name + ": CAPTURED_RUNNING_BOOT_NOT_ON_SUPPORT");
                if ((name == "crouched-held" || name == "combat-strafe") &&
                    !(pose.skinLowestY > -.04f && pose.skinLowestY < .055f))
                    report.poseFailures.Add(name + ": COMBAT_BOOT_SKIN_MUST_REACH_NATIVE_SUPPORT");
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
            bool previousAsyncCompilation = ShaderUtil.allowAsyncCompilation;
            if (graphWasPlaying) poseGraph.Stop();
            animator.enabled = false;
            try
            {
                // Editor asynchronous compilation can render its checker
                // placeholder on the first native photo. Snapshot only real
                // material passes; this scoped setting never changes player
                // shader policy or a saved project/renderer asset.
                ShaderUtil.allowAsyncCompilation = false;
                pose.photoAsyncCompilationDisabled = !ShaderUtil.allowAsyncCompilation;
                PreparePhotoShaders(model, pose);
                camera.targetTexture = target;
                // Direct mesh submissions are frame-local. Re-submit the
                // real production gun/contact draw at this current pose for
                // the offscreen camera; no animation/position is manufactured.
                MethodInfo drawWeapon = Bot.GetMethod("DrawRivalHeldWeapon", Hidden);
                if (drawWeapon != null) drawWeapon.Invoke(bot, null);
                MethodInfo drawHelmet = Bot.GetMethod("DrawRivalHelmet", Hidden);
                if (drawHelmet != null)
                {
                    drawHelmet.Invoke(bot, null);
                    pose.equippedHelmetDrawn = Get<bool>(bot, "rivalHelmetVisible");
                    pose.helmetLayer = Get<int>(bot, "rivalHelmetRenderLayer");
                    pose.helmetDurability = actor.GetComponent<AarisOfflineHealth>().HelmetDurability;
                    if (pose.equippedHelmetDrawn)
                    {
                        Mesh helmet = Get<Mesh>(bot, "rivalFittedHelmetMesh");
                        Matrix4x4 matrix = Get<Matrix4x4>(bot, "rivalHelmetWorldMatrix");
                        Bounds bounds = helmet.bounds;
                        pose.helmetCenter = matrix.MultiplyPoint3x4(bounds.center);
                        pose.helmetWidth = matrix.MultiplyVector(Vector3.right).magnitude * bounds.size.x;
                        pose.helmetHeight = matrix.MultiplyVector(Vector3.up).magnitude * bounds.size.y;
                        pose.helmetDepth = matrix.MultiplyVector(Vector3.forward).magnitude * bounds.size.z;
                        pose.helmetHeadDistance = Vector3.Distance(pose.helmetCenter, pose.head);
                        pose.helmetTriangles = (int)helmet.GetIndexCount(0) / 3;
                        MeasureHelmetLandmarks(model, helmet, matrix, pose);
                    }
                }
                if (ExpectUpgrade && (!pose.equippedHelmetDrawn || pose.helmetDurability <= 0f ||
                    pose.helmetWidth < .20f || pose.helmetWidth > .35f ||
                    pose.helmetHeight < .08f || pose.helmetHeight > .22f ||
                    pose.helmetDepth < .18f || pose.helmetDepth > .34f || pose.helmetHeadDistance > .23f))
                    report.poseFailures.Add(name + ": EQUIPPED_HELMET_MUST_FOLLOW_REAL_HEAD_AT_HUMAN_SCALE");
                if (ExpectUpgrade && (pose.helmetEyeVertexCount < 64 ||
                    pose.helmetEyeClearance < .004f || pose.helmetEyeClearance > .035f ||
                    pose.helmetCrownGap < .004f || pose.helmetCrownGap > .035f || pose.helmetFaceAlignment < .75f))
                    report.poseFailures.Add(name + ": HELMET_RIM_MUST_CLEAR_ACTUAL_EYES_AND_FIT_CROWN_FACING_FORWARD");
                CapsuleCollider helmetReceiver = RivalQueryCollider();
                int authoredLayer = helmetReceiver != null ? helmetReceiver.gameObject.layer : actor.layer;
                if (ExpectUpgrade && pose.helmetLayer != authoredLayer)
                    report.poseFailures.Add(name + ": HELMET_MUST_KEEP_AUTHORED_RENDER_LAYER");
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
                ShaderUtil.allowAsyncCompilation = previousAsyncCompilation;
                animator.enabled = animatorWasEnabled;
                if (graphWasPlaying && poseGraph.IsValid()) poseGraph.Play();
                camera.targetTexture = previousTarget; RenderTexture.active = previous;
                Object.Destroy(pixels); RenderTexture.ReleaseTemporary(target);
            }
        }

        private static void PreparePhotoShaders(GameObject model, Pose pose)
        {
            var prepared = new HashSet<Material>();
            foreach (Renderer renderer in model.GetComponentsInChildren<Renderer>(true))
                foreach (Material material in renderer.sharedMaterials)
                    PreparePhotoMaterial(material, prepared, pose);
            foreach (Material material in ownedMaterials)
                PreparePhotoMaterial(material, prepared, pose);
            object layout = Get<object>(bot, "rivalWeaponLayout");
            if (layout != null)
                foreach (Material[] part in Get<Material[][]>(layout, "materials"))
                    foreach (Material material in part)
                        PreparePhotoMaterial(material, prepared, pose);
            PreparePhotoMaterial(Get<Material>(bot, "rivalFittedHelmetMaterial"), prepared, pose);
            Require(pose.photoAsyncCompilationDisabled && pose.synchronouslyCompiledPhotoMaterials >= 5,
                "PHOTO_MUST_USE_READY_NATIVE_SUBJECT_MATERIALS");
        }

        private static void PreparePhotoMaterial(Material material, HashSet<Material> prepared, Pose pose)
        {
            if (material == null || !prepared.Add(material)) return;
            Require(material.shader != null && material.shader.isSupported && material.passCount > 0,
                "PHOTO_MATERIAL_MUST_HAVE_SUPPORTED_NATIVE_PASS");
            // The shared subject/weapon/helmet materials use their first
            // forward pass. Required shadow variants are also synchronous
            // under the scoped native render request below.
            ShaderUtil.CompilePass(material, 0, true);
            Require(ShaderUtil.IsPassCompiled(material, 0), "PHOTO_FORWARD_PASS_NOT_COMPILED");
            pose.synchronouslyCompiledPhotoMaterials++;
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

        private static void MeasureHelmetLandmarks(GameObject model, Mesh helmet, Matrix4x4 matrix, Pose pose)
        {
            int[] eyeIndices = Get<int[]>(director, "rivalHelmetEyeVertexIndices");
            if (eyeIndices == null || eyeIndices.Length < 64) return;
            SkinnedMeshRenderer headSkin = null;
            foreach (SkinnedMeshRenderer skin in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (skin.name == "HeadAndEyes") { headSkin = skin; break; }
            if (headSkin == null) return;
            var baked = new Mesh();
            try
            {
                headSkin.BakeMesh(baked, true);
                var vertices = new List<Vector3>(baked.vertexCount);
                baked.GetVertices(vertices);
                Matrix4x4 skinToHelmet = matrix.inverse * headSkin.localToWorldMatrix;
                Vector3 minimum = Vector3.positiveInfinity, maximum = Vector3.negativeInfinity, crown = Vector3.zero;
                for (int i = 0; i < vertices.Count; i++)
                {
                    Vector3 point = skinToHelmet.MultiplyPoint3x4(vertices[i]);
                    vertices[i] = point;
                    if (point.y > maximum.y) crown = point;
                    minimum = Vector3.Min(minimum, point); maximum = Vector3.Max(maximum, point);
                }
                Vector3 eyeMinimum = Vector3.positiveInfinity, eyeMaximum = Vector3.negativeInfinity;
                for (int i = 0; i < eyeIndices.Length; i++)
                {
                    if (eyeIndices[i] < 0 || eyeIndices[i] >= vertices.Count) return;
                    Vector3 point = vertices[eyeIndices[i]];
                    eyeMinimum = Vector3.Min(eyeMinimum, point); eyeMaximum = Vector3.Max(eyeMaximum, point);
                }
                Vector3 eyeCenter = (eyeMinimum + eyeMaximum) * .5f;
                float upScale = matrix.MultiplyVector(Vector3.up).magnitude;
                Vector3 up = matrix.MultiplyVector(Vector3.up).normalized;
                Vector3 front = matrix.MultiplyVector(Vector3.back).normalized;
                Vector3 face = matrix.MultiplyVector(eyeCenter - (minimum + maximum) * .5f);
                face -= up * Vector3.Dot(face, up);
                pose.helmetEyeVertexCount = eyeIndices.Length;
                pose.helmetEyeClearance = (helmet.bounds.min.y - eyeMaximum.y) * upScale;
                pose.helmetCrownGap = (helmet.bounds.max.y - maximum.y) * upScale;
                pose.helmetFaceAlignment = Vector3.Dot(front, face.normalized);
                pose.helmetEyeSurfaceTop = matrix.MultiplyPoint3x4(new Vector3(eyeCenter.x, eyeMaximum.y, eyeCenter.z));
                // The existing helmet's lowest front hem is authored at -Z.
                pose.helmetFrontRim = matrix.MultiplyPoint3x4(new Vector3(0f, helmet.bounds.min.y, -.123f));
                pose.helmetCrown = matrix.MultiplyPoint3x4(new Vector3(0f, helmet.bounds.max.y, 0f));
                pose.actualHeadCrown = matrix.MultiplyPoint3x4(crown);
            }
            finally { Object.DestroyImmediate(baked); }
        }

        private static void VerifyDeferredFootProbe()
        {
            var controller = actor.GetComponent<CharacterController>();
            Require(controller.isGrounded, "SOLE_OFFSET_REQUIRES_GROUNDED_CAPSULE");
            Transform rig = Get<GameObject>(bot, "visualRoot").transform;
            Vector3 completed = rig.localPosition;
            float probe = Get<float>(bot, "rivalNextFootProbe");
            float offset = Get<float>(bot, "rivalGroundVisualOffset");
            float drop = Get<float>(bot, "rivalSlowSupportDrop");
            bool valid = Get<bool>(bot, "rivalSupportValid");
            bool left = Get<bool>(bot, "rivalLeftPlantLocked");
            bool right = Get<bool>(bot, "rivalRightPlantLocked");
            try
            {
                // As in LateUpdate, start from the fitted rest transform.
                // A missing support sample may not lift the body by skinWidth.
                rig.localPosition = Get<Vector3>(bot, "rivalVisualRestPosition");
                Vector3 before = rig.position;
                Set(bot, "rivalNextFootProbe", Time.time + 1f);
                Set(bot, "rivalSupportValid", false);
                Call(bot, "UpdateRivalFootContacts");
                Require(Vector3.Distance(rig.position, before - Vector3.up * controller.skinWidth) < .001f &&
                    !Get<bool>(bot, "rivalLeftPlantLocked") && !Get<bool>(bot, "rivalRightPlantLocked"),
                    "DEFERRED_FOOT_PROBE_MUST_RETAIN_SOLE_OFFSET_WITHOUT_STALE_PLANTS");
            }
            finally
            {
                rig.localPosition = completed;
                Set(bot, "rivalNextFootProbe", probe);
                Set(bot, "rivalGroundVisualOffset", offset);
                Set(bot, "rivalSlowSupportDrop", drop);
                Set(bot, "rivalSupportValid", valid);
                Set(bot, "rivalLeftPlantLocked", left);
                Set(bot, "rivalRightPlantLocked", right);
            }
        }

        private static void CheckLegLengths()
        {
            float left = MeasureLeg(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg,
                HumanBodyBones.LeftFoot, 1.78f);
            float right = MeasureLeg(HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg,
                HumanBodyBones.RightFoot, 1.78f);
            if (report.completedProductionPoseFrames == 0)
            {
                report.leftLegMetres = left * 1.78f;
                report.rightLegMetres = right * 1.78f;
            }
            Require(Mathf.Abs(left * 1.78f - report.leftLegMetres) < .002f &&
                Mathf.Abs(right * 1.78f - report.rightLegMetres) < .002f, "LEG_LENGTH_CHANGED_IN_MOTION");
        }

        private static float MeasureLeg(HumanBodyBones thigh, HumanBodyBones shin, HumanBodyBones foot, float height)
        {
            Transform a = animator.GetBoneTransform(thigh), b = animator.GetBoneTransform(shin);
            Transform c = animator.GetBoneTransform(foot);
            Require(a != null && b != null && c != null, "LEG_CHAIN_REQUIRED");
            for (Transform node = c; node != null; node = node.parent)
            {
                Vector3 scale = node.localScale;
                if (!(scale.x > 0f && Mathf.Abs(scale.x - scale.y) < .001f && Mathf.Abs(scale.x - scale.z) < .001f))
                    throw new InvalidOperationException("NON_UNIFORM_LEG_ANCESTOR_" + node.name);
                if ((node == a || node == b || node == c) && (scale - Vector3.one).sqrMagnitude >= .000001f)
                    throw new InvalidOperationException("NON_UNIT_LEG_SCALE_" + node.name);
                if (node == actor.transform) break;
            }
            float ratio = (Vector3.Distance(a.position, b.position) + Vector3.Distance(b.position, c.position)) / height;
            Require(ratio >= .45f && ratio <= .52f, "LEG_TO_HEIGHT_RATIO_OUTSIDE_HUMAN_RANGE");
            return ratio;
        }

        private static void MeasureSkin(GameObject model, Pose pose)
        {
            var baked = new Mesh();
            var vertices = new List<Vector3>(16384);
            var containment = new AarisSkinBoundsQA.Receipt { pose = pose.name, frame = Time.frameCount };
            float lowest = float.PositiveInfinity, highest = float.NegativeInfinity;
            float boundsLow = float.PositiveInfinity, boundsHigh = float.NegativeInfinity;
            try
            {
                foreach (SkinnedMeshRenderer skin in model.GetComponentsInChildren<SkinnedMeshRenderer>())
                {
                    if (skin.sharedMesh == null || !skin.enabled) continue;
                    skin.BakeMesh(baked, true);
                    Matrix4x4 toWorld = skin.transform.localToWorldMatrix;
                    var surface = new SkinSurface { name = skin.name,
                        rotation = skin.transform.eulerAngles, scale = skin.transform.lossyScale,
                        boundsLowestY = float.PositiveInfinity, vertexLowestY = float.PositiveInfinity,
                        vertexHighestY = float.NegativeInfinity };
                    Bounds bounds = baked.bounds;
                    for (int corner = 0; corner < 8; corner++)
                    {
                        Vector3 point = bounds.center + Vector3.Scale(bounds.extents, new Vector3(
                            (corner & 1) == 0 ? -1f : 1f, (corner & 2) == 0 ? -1f : 1f, (corner & 4) == 0 ? -1f : 1f));
                        float y = toWorld.MultiplyPoint3x4(point).y;
                        boundsLow = Mathf.Min(boundsLow, y); boundsHigh = Mathf.Max(boundsHigh, y);
                        surface.boundsLowestY = Mathf.Min(surface.boundsLowestY, y);
                    }
                    // The old scalar used transformed bounds corners. Compare
                    // actual visible vertices independently of ankle clearance
                    // and retain both measurements to expose false grounding.
                    baked.GetVertices(vertices);
                    AarisSkinBoundsQA.Observe(containment, skin, vertices, toWorld);
                    for (int vertex = 0; vertex < vertices.Count; vertex++)
                    {
                        Vector3 point = toWorld.MultiplyPoint3x4(vertices[vertex]);
                        if (point.y < surface.vertexLowestY)
                        { surface.vertexLowestY = point.y; surface.lowestVertex = point; }
                        surface.vertexHighestY = Mathf.Max(surface.vertexHighestY, point.y);
                        if (point.y < lowest) { lowest = point.y; pose.lowestSkinVertex = point; }
                        highest = Mathf.Max(highest, point.y);
                    }
                    surface.lowestVertexPixel = PhotoPixel(surface.lowestVertex);
                    pose.skinSurfaces.Add(surface);
                }
            }
            finally { Object.Destroy(baked); }
            pose.skinHeight = highest - lowest; pose.skinLowestY = lowest;
            pose.skinBoundsHeight = boundsHigh - boundsLow; pose.skinBoundsLowestY = boundsLow;
            pose.lowestSkinVertexPixel = PhotoPixel(pose.lowestSkinVertex);
            AarisSkinBoundsQA.Require(containment);
        }

        private static Vector3 PhotoPixel(Vector3 position)
        {
            Vector3 viewport = camera.WorldToViewportPoint(position);
            // The saved target is 960 square regardless of the Editor window.
            return new Vector3(viewport.x * 960f, (1f - viewport.y) * 960f, viewport.z);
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
            RenderPipelineManager.endCameraRendering -= ObserveNativeCamera;
            Camera.onPostRender -= ObserveBuiltInCamera;
            report.status = success ? "PASS" : "FAIL"; report.reason = reason;
            if (!success && actor != null && camera != null)
            {
                try
                {
                    Directory.CreateDirectory(DirectoryPath);
                    string name = "failure-phase-" + phase;
                    CapturePose(name, actor.transform.right * 3.4f + actor.transform.forward * 2.2f + Vector3.up * 1.4f, .95f);
                    report.failurePose = name + ".png";
                }
                catch (Exception captureError)
                {
                    // A diagnostic photo cannot replace the original strict
                    // failure or prevent the report and fixture cleanup.
                    report.failurePoseError = captureError.GetBaseException().ToString();
                    Debug.LogWarning("AARIS_RIVAL_FAILURE_PHOTO_UNAVAILABLE " + report.failurePoseError);
                }
            }
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                File.WriteAllText(Path.Combine(DirectoryPath, "rival-presentation-play.json"), JsonUtility.ToJson(report, true));
                Debug.Log("AARIS_RIVAL_PRESENTATION_PLAY_" + report.status + " " + reason);
            }
            catch (Exception error)
            {
                success = false;
                Debug.LogError("AARIS_RIVAL_PRESENTATION_PLAY_REPORT_WRITE_FAIL " + error);
            }
            finally
            {
                if (captureDeltaTimeOverridden)
                {
                    Time.captureDeltaTime = previousCaptureDeltaTime;
                    captureDeltaTimeOverridden = false;
                }
                foreach (Material material in ownedMaterials) if (material != null) Object.Destroy(material);
                if (nativeVisibilityTarget != null)
                {
                    nativeVisibilityTarget.Release(); Object.Destroy(nativeVisibilityTarget);
                    nativeVisibilityTarget = null;
                }
                destroyedQueryCandidates = null;
                footProbeCrowd = null; footProbeCrowdBodies = null;
                footProbeDeadlines = null; footProbeSamples = null; footProbeLastFrames = null;
                corpsePoolRig = corpsePoolPreviousActor = null;
                corpsePoolSkins = null; corpsePoolLiveBounds = null;
                ownedMaterials.Clear(); if (root != null) Object.Destroy(root);
                if (reentryTerrainData != null) Object.Destroy(reentryTerrainData);
                SessionState.SetBool(Key + "Finish", true); SessionState.SetInt(Key + "Exit", success ? 0 : 1);
                EditorApplication.isPlaying = false;
            }
        }
    }
}
#endif
