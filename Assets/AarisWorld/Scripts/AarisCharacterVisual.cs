using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Unity.Profiling;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace Aaris.MapReview
{
    /// <summary>
    /// Presentation-only adapter. The saved AarisThirdPersonPlayer continues to own
    /// input, camera, physics and terrain traversal. Imported characters never add
    /// another collider, rigidbody or movement controller.
    /// </summary>
    [DisallowMultipleComponent, RequireComponent(typeof(CharacterController))]
    [DefaultExecutionOrder(200)]
    public sealed class AarisCharacterVisual : MonoBehaviour
    {
#if UNITY_EDITOR && ENABLE_MONO
        // First ground frame after a drop. Keep private member names compiler checked.
        internal static readonly string[] GroundEntryMethods =
        {
            nameof(PlantUprightContact), nameof(PlantLegToTarget), nameof(SupportedAnkleY),
            nameof(SupportedFootRotation), nameof(HeroSoleSupportY), nameof(PrepareHeroSoleSupport),
            nameof(CorrectReversedSwingKnee), nameof(MatchSupportTravel), nameof(SupportHeroStance),
            nameof(PolishUnarmedPosture), nameof(ExtendRelaxedIdleLegs), nameof(RelaxedLegPelvisRise),
            nameof(RelaxFreeGaitFingers), nameof(SampleFreeGaitFingerIdle), nameof(PlantHeroLeg),
            nameof(SupportFreeArm), nameof(ReadSole), nameof(BootEdgeRise), nameof(SwingFreeArm), nameof(EaseBoneDirection)
        };
#endif

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private static readonly ProfilerMarker k_CharacterRig =
            new ProfilerMarker("Aaris.Startup.CharacterRigInstantiate");
#endif
        private const string PrimaryModel = "AarisCharacters/Primary/TacticalSoldier/TacticalSoldier";
        private const string PrimaryAvatar = "AarisCharacters/Primary/TacticalSoldier/AarisHeroAvatar";
        private const string PreviousPrimaryModel = "AarisCharacters/Primary/RealisticSoldier/RealisticSoldier";
        private const string LegacyPrimaryModel = "AarisCharacters/Primary/Player";
        private const string FallbackModel = "AarisCharacters/Kenney/characterMedium";
        private const string KenneyClips = "AarisCharacters/Kenney/";
        private const string PrimaryClips = "AarisCharacters/Primary/Animations/";
        private const string MocapLocomotion = "AarisMocap/mocap_locomotion";
        // CC0 Quaternius crouch clips extracted from MIT ALS-Unity's UAL1
        // source: compact standalone Humanoid motion, no extra character mesh.
        private const string AlsCrouchIdlePath =
            "AarisCharacters/Primary/ALS/als_crouch_idle";
        private const string AlsCrouchForwardPath =
            "AarisCharacters/Primary/ALS/als_crouch_forward";
        internal const float TargetHeightMetres = 1.78f;
        // On TacticalSoldier the dressed boot and crown extend a combined
        // 21 cm beyond the standing ankle-to-head bone span. The generic
        // 14 cm allowance makes this specific outfit about 1.86 m tall.
        private const float TacticalEndAllowance = .21f;
#if UNITY_ANDROID && !UNITY_EDITOR || (UNITY_EDITOR && AARIS_ASYNC_FLIGHT_QA)
        // One imported FBX clip group per frame, never all 14 on the same
        // rig-integration frame. Preserve every original AnimationClip.
        private static readonly string[] AndroidAnimationNames =
        {
            "idle", "run", "walk", "sprint", "prone", "crawl", "jump",
            "jump_start", "jump_land", "fall", "crouch", "crouch_walk",
            "punch", "shoot"
        };
        private readonly Dictionary<string, AnimationClip[]> androidClipGroups =
            new Dictionary<string, AnimationClip[]>(StringComparer.Ordinal);
        private AnimationClip[] androidNaturalClips;
        // One-time diagnostic observations for synchronous LoadAll subasset
        // hydration. They cannot be replaced by LoadAsync<AnimationClip>
        // without risking loss of multi-clip FBX animation variants.
        internal static float AndroidMocapGroupLoadMs { get; private set; } = -1f;
        internal static float AndroidMaxClipGroupLoadMs { get; private set; } = -1f;
        internal static int AndroidClipGroupLoadCount { get; private set; }
        internal static float AndroidRigInstantiateMs { get; private set; } = -1f;
        internal static float AndroidRigGraphSetupMs { get; private set; } = -1f;
        internal static float AndroidRigBakeMeshMs { get; private set; } = -1f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetAndroidClipLoadEvidence()
        {
            AndroidMocapGroupLoadMs = AndroidMaxClipGroupLoadMs = -1f;
            AndroidClipGroupLoadCount = 0;
            AndroidRigInstantiateMs = AndroidRigGraphSetupMs = AndroidRigBakeMeshMs = -1f;
        }
#endif

        [SerializeField, Range(-180f, 180f)] private float modelYawOffset;
        [SerializeField, Range(0.1f, 0.8f)] private float blendResponseSeconds = 0.2f;
        [SerializeField] private float fullRunSpeed = 6.5f;
        [SerializeField, Range(0f, 8f)] private float sprintForwardLeanDegrees = 4f;
        [SerializeField, Range(0f, 6f)] private float strafeBankDegrees = 3f;
        [SerializeField, Range(0f, 0.12f)] private float landingCompressionMetres = 0.055f;

        private CharacterController controller;
        private GameObject visual;
        private MeshRenderer[] placeholderRenderers;
        private Animator animator;
        private Material runtimeSkin;
        // One local player, one authored material conversion per source slot.
        // These are shared by all submeshes of this character and destroyed
        // with the visual adapter; no per-frame or per-renderer material churn.
        private readonly Dictionary<Material, Material> realisticSkinMaterials =
            new Dictionary<Material, Material>();
        private PlayableGraph graph;
        private AnimationMixerPlayable mixer;
        private AnimationMixerPlayable weaponUpperMixer;
        private AnimationLayerMixerPlayable layered;
        private AvatarMask upperBodyMask;
        private AnimationClipPlayable readyHoldPlayable;
        private AarisWeaponInventory weaponInventory;
        private float readyPoseBlend;
        private bool graphReady;
        private bool presentationPaused;
        internal bool IsLobbyPreview { get; private set; }
        internal AarisVanguardCoat Wardrobe { get; private set; }

        internal static AarisCharacterVisual CreateLobbyPreview(GameObject actor)
        {
            // Reuse the real fitting pipeline without a player, input, combat
            // or terrain. The required capsule contributes only its dimensions.
            var capsule = actor.AddComponent<CharacterController>();
            capsule.enabled = false;
            var preview = actor.AddComponent<AarisCharacterVisual>();
            preview.IsLobbyPreview = true;
            return preview;
        }
        public bool HasWorkingHumanoid => graphReady && visual != null && animator != null;
        private float runBlend;
        private float airborneBlend;
        // Ignore one-frame grounded loss across terrain seams without delaying a deliberate jump.
        private float lastReliableGroundContact;
        private float walkRunBlend;
        private float runPhaseOffset, sprintPhaseOffset;
        private float sprintBlend;
        private AnimationClipPlayable idlePlayable, walkPlayable, runPlayable, jumpPlayable,
            fallPlayable, crouchPlayable, crouchWalkPlayable, jumpStartPlayable,
            jumpLandPlayable, punchPlayable, shootPlayable, sprintPlayable, pronePlayable, crawlPlayable;
        private AnimationClip crouchClip, crouchWalkClip, punchClip, shootClip;
        private AnimationClip sprintClip, proneClip, crawlClip;
        // MIT VRCEasyLoco humanoid pose clips; existing FBX remains safe fallback.
        private bool communityStanceClipsLoaded;
        // Quaternius CC0 Humanoid motion family: real crouch/crawl clips.
        private bool cc0CrouchLoaded, cc0CrawlLoaded;
        public bool UsingCommunityStanceClips => communityStanceClipsLoaded;
        private int lastVisualAttackSequence;
        private float seenTakeoff = -10f, seenTouchdown = -10f;
        private AarisBattleActions actions;
        private AarisThirdPersonPlayer playerMotor;
        private AarisOfflineDrop aerialDrop;
        // Optional scripts can join after Start, but never probe every animation frame.
        private float nextOptionalComponentRefresh;
        private Transform punchArm;
        private Transform leftThigh, leftShin, leftFootBone;
        private Transform rightThigh, rightShin, rightFootBone;
        private Transform proneChestBone, proneHeadBone;
        private Transform proneLeftHandBone, proneRightHandBone;
        private Transform balanceSpineBone, locomotionHipsBone;
        private Transform stanceNeckBone;
        private AarisHeroFace heroFace;
        // The new boots register their actual rigid sole footprint once when
        // built. Its support against the existing foot ray's plane is analytic;
        // no per-frame mesh baking, hierarchy search or extra ray is required.
        private struct HeroBootSole
        {
            public bool valid;
            public Vector3 centre, lengthAxis, widthAxis;
        }
        private HeroBootSole leftHeroSole, rightHeroSole;
        private float relaxedIdleExtensionWeight;
        private float relaxedIdleAnchorSettleSeconds;
        private bool relaxedIdleBalanceApplied;
#if UNITY_EDITOR
        // Native pose QA can distinguish a rejected reach from a transient
        // authored footprint; these fields are absent from player builds.
        private Vector3 relaxedIdleBalanceRequested;
        private Vector3 relaxedIdleLeftAuthoredAnkle, relaxedIdleRightAuthoredAnkle;
        private int relaxedIdleBalanceRejectReason;
#endif
        private Transform leftUpperArmBone, leftForearmBone, leftMiddleBone, leftToeBone;
        private Transform rightUpperArmBone, rightForearmBone, rightMiddleBone, rightToeBone;
        private Transform leftIndexBone, leftLittleBone, rightIndexBone, rightLittleBone;
        private readonly Transform[] freeGaitFingerBones = new Transform[16];
        private readonly Quaternion[] freeGaitFingerIdle = new Quaternion[16];
        private float freeGaitFingerSampleSeconds;
        private bool freeGaitFingerSampleReady;
        private const float ProneChestCorrectionMaxDegrees = 24f;
        private const float ProneHeadColliderInset = 0.10f;
        // The imported soldier's animated standing bounds are shorter than
        // its static FBX bounds. Calibrate once against the ACTUAL idle mesh.
        private SkinnedMeshRenderer bodySkin;
        private bool groundedRigCalibrated;
        private float standingShoeOffset;
        private float smoothedProneSupportDrop;
        private AarisContactTile bootTile;
        private RaycastHit[] ankleSupportHits = new RaycastHit[12];
        // Stance-foot world locks remove visible contact-foot skating while
        // preserving authored swing motion and CharacterController authority.
        private Vector3 leftUprightPlantWorld, rightUprightPlantWorld;
        private bool leftUprightPlantLocked, rightUprightPlantLocked;
        // Visual-only low-stance shoe anchors; release immediately for walking.
        private Vector3 leftLowPlantWorld, rightLowPlantWorld;
        private bool leftLowPlantLocked, rightLowPlantLocked;
        // Upright and low contact are mutually exclusive for each boot.
        private float leftPlantYaw, rightPlantYaw;
        private const float UprightPlantEnterGapMetres = 0.065f;
        private const float UprightPlantReleaseGapMetres = 0.115f;
        private const float UprightPlantBreakDistanceMetres = 0.18f;
        private const float CrouchRigLowering = 0.50f;
        // New rig's crouched Humanoid head was 1.34m above terrain against
        // a 1.14m capsule. Extra 23cm retains headroom; the existing two-bone
        // knee IK preserves shoe/ground contact after lowering the hip.
        private const float RealisticSoldierCrouchRigLowering = 0.73f;
        private const float ProneRigLowering = 0.22f;
        // The Bamen tactical rig retargets its crawling pose ~42 cm higher
        // than the previous superhero rig. Native hand/foot bone measurements
        // confirm this additional visual-only lowering keeps feet above ground.
        private const float RealisticSoldierProneRigLowering = 0.64f;
        // Upright Humanoid ankle is much closer to the sole than the retargeted
        // crouch ankle. Keeping both at 13cm visibly floats standing boots.
        private const float UprightAnkleClearanceMetres = 0.075f;
        // The TacticalSoldier's real boot sole sits 4–5 cm deeper below the
        // ankle pivot than the fallback shoe on the same flat runway.
        private const float TacticalUprightAnkleClearanceMetres = 0.119f;
        private float UprightAnkleClearance(float planarSpeed) => tacticalSoldierLoaded
            ? Mathf.Lerp(TacticalUprightAnkleClearanceMetres, 0.093f,
                Mathf.InverseLerp(.18f, 1.55f, planarSpeed))
            : UprightAnkleClearanceMetres;
        private const float PlantedAnkleMetres = 0.13f;
        private const float ProneAnkleClearanceMetres = 0.105f;
        private Vector3 restingLocalPosition;
        private Quaternion restingLocalRotation;
        private float crouchBlend, proneBlend;
        private Quaternion proneGroundRotation = Quaternion.identity;
        // ALS-Unity uses independent crouch-idle and moving states with a
        // 0.25s stance crossfade and smooth direction weights.
        private float alsCrouchMovingWeight;
        private float smoothedStrafeBank;
        // Small, presentation-only anticipation for starts, stops and direction pivots.
        // No physics probes, animation allocations or root-motion ownership changes.
        private float smoothedAccelerationPitch;
        private float smoothedTurnBank;
        // Lightweight orientation warping: turn the pelvis toward real capsule
        // travel while the upper body keeps weapon/camera-facing authority.
        private float smoothedOrientationWarpYaw;
        private Vector3 lastPlanarVelocity;
        private float lastFacingYaw;
        private bool motionHistoryReady;
        private Vector3 lastMotorPosition;
        private AnimationClip idleClip, walkClip, runClip;
        private float locomotionPhase, crouchPhase, crawlPhase;
        private float crawlMotion, lowAimPitch;
        private float sampledStride;
        private float gaitDirection = 1f; // Stable contact phase for backpedal.
        // Avoid repeated managed-to-native Playables calls for settled poses.
        // Each cached value mirrors the weight last sent to the native graph.
        private const float WeightWriteEpsilon = 0.00025f;
        private readonly float[] lastBaseWeights = new float[12];
        private readonly float[] lastUpperWeights = new float[3];
        private float lastLayerWeight;
        // NaN forces the first gait time sample after graph initialization.
        private float lastLocomotionPhase = float.NaN;
        private float lastCrouchPhase = float.NaN;
        private float lastCrawlPhase = float.NaN;
        private bool primaryLoaded;
        private bool tacticalSoldierLoaded;
        private bool realisticSoldierLoaded;
        private bool naturalMocapLoaded;
        private bool alsCrouchLoaded;
        internal bool UsingNaturalMocap => naturalMocapLoaded;
        private bool CalibratedSoldierLoaded =>
            tacticalSoldierLoaded || realisticSoldierLoaded;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AttachToExistingPlayer()
        {
            EnsureForPlayer(FindFirstObjectByType<AarisThirdPersonPlayer>());
        }

        internal static void EnsureForPlayer(AarisThirdPersonPlayer player)
        {
            // Preserve the checked-in scene and player prefab, including all original
            // camera references and controller tuning. No scene editor drag-and-drop.
            if (player != null && player.GetComponent<AarisCharacterVisual>() == null)
                player.gameObject.AddComponent<AarisCharacterVisual>();
        }

        private void Awake()
        {
            controller = GetComponent<CharacterController>();
            // Keep a sane fallback for scenes whose motor is attached later.
            // Start() replaces this with the motor's authoritative sprint cap.
            fullRunSpeed = Mathf.Clamp(fullRunSpeed, 4.0f, 6.5f);
            lastReliableGroundContact = Time.unscaledTime;
        }

        private void Start()
        {
#if UNITY_ANDROID && !UNITY_EDITOR || (UNITY_EDITOR && AARIS_ASYNC_FLIGHT_QA)
            // Keep the original player visible while Unity asynchronously
            // deserializes the large, unchanged full-quality character mesh.
            StartCoroutine(LoadCharacterAsynchronously());
#else
            if (IsLobbyPreview)
            {
                StartCoroutine(LoadCharacterAsynchronously());
                return;
            }
            if (!TryInstantiateCharacter(PrimaryModel) &&
                !TryInstantiateCharacter(PreviousPrimaryModel) &&
                !TryInstantiateCharacter(LegacyPrimaryModel) &&
                !TryInstantiateCharacter(FallbackModel))
            {
                Debug.LogWarning("Aaris: no usable imported humanoid. Keeping original player visible.");
                enabled = false;
                return;
            }
            FinishVisualSetup();
#endif
        }

        private IEnumerator LoadCharacterAsynchronously()
        {
            // One request at a time: do not load all fallback rigs into RAM.
            string[] candidates = { PrimaryModel, PreviousPrimaryModel,
                LegacyPrimaryModel, FallbackModel };
            foreach (string candidate in candidates)
            {
                ResourceRequest request = Resources.LoadAsync<GameObject>(candidate);
                yield return request;
                if (!isActiveAndEnabled) yield break;
                GameObject source = request.asset as GameObject;
                if (source == null) continue;
#if UNITY_ANDROID && !UNITY_EDITOR || (UNITY_EDITOR && AARIS_ASYNC_FLIGHT_QA)
                if (!IsLobbyPreview)
                {
                    // The model is already resident; spread subasset hydration
                    // over frames before creating its animation PlayableGraph.
                    yield return PrewarmAndroidAnimationGroups(candidate);
                    if (!isActiveAndEnabled) yield break;
                    // Reserve a frame for the essential player rig so optional
                    // buildings, car imports and Foley cannot *start* a native
                    // integration on its costly Instantiate/PlayableGraph/BakeMesh
                    // frame. Already-running imports remain untouched.
                    if (AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialRig())
                        yield return null;
                    if (!isActiveAndEnabled) yield break;
                }
#endif
                if (TryInstantiateCharacter(candidate, source))
                {
                    FinishVisualSetup();
#if UNITY_ANDROID && !UNITY_EDITOR || (UNITY_EDITOR && AARIS_ASYNC_FLIGHT_QA)
                    androidClipGroups.Clear();
                    androidNaturalClips = null;
#endif
                    yield break;
                }
            }
#if UNITY_ANDROID && !UNITY_EDITOR || (UNITY_EDITOR && AARIS_ASYNC_FLIGHT_QA)
            androidClipGroups.Clear();
            androidNaturalClips = null;
#endif
            Debug.LogWarning("Aaris: no usable imported humanoid.");
            enabled = false;
        }

#if UNITY_ANDROID && !UNITY_EDITOR || (UNITY_EDITOR && AARIS_ASYNC_FLIGHT_QA)
        private IEnumerator PrewarmAndroidAnimationGroups(string candidate)
        {
            androidClipGroups.Clear();
            androidNaturalClips = null;
            string prefix = candidate == FallbackModel ? KenneyClips : PrimaryClips;
            // Separate completed model-asset integration from clip hydration.
            yield return null;
            // The two calibrated rigs can use the complete 100STYLE group.
            // Probe it first so we do not retain five unused legacy FBXs on
            // memory-constrained devices when all four natural motions exist.
            bool naturalSetComplete = false;
            if (candidate == PrimaryModel || candidate == PreviousPrimaryModel)
            {
                if (!isActiveAndEnabled) yield break;
                double mocapStarted = Time.realtimeSinceStartupAsDouble;
                androidNaturalClips =
                    Resources.LoadAll<AnimationClip>(MocapLocomotion);
                float mocapMs = (float)((Time.realtimeSinceStartupAsDouble -
                    mocapStarted) * 1000d);
                AndroidMocapGroupLoadMs = Mathf.Max(AndroidMocapGroupLoadMs, mocapMs);
                AndroidClipGroupLoadCount++;
                naturalSetComplete =
                    FindMocapClip(androidNaturalClips, "mocap_walk") != null &&
                    FindMocapClip(androidNaturalClips, "mocap_jog") != null &&
                    FindMocapClip(androidNaturalClips, "mocap_run") != null &&
                    FindMocapClip(androidNaturalClips, "mocap_crouch") != null;
                yield return null;
            }
            foreach (string clipName in AndroidAnimationNames)
            {
                if (!isActiveAndEnabled) yield break;
                if (naturalSetComplete &&
                    (clipName == "run" || clipName == "walk" ||
                     clipName == "sprint" || clipName == "crouch" ||
                     clipName == "crouch_walk"))
                    continue; // SetupAnimations selects original natural clips.
                string location = prefix + clipName;
                double clipStarted = Time.realtimeSinceStartupAsDouble;
                androidClipGroups[location] =
                    Resources.LoadAll<AnimationClip>(location);
                float clipMs = (float)((Time.realtimeSinceStartupAsDouble -
                    clipStarted) * 1000d);
                AndroidMaxClipGroupLoadMs = Mathf.Max(AndroidMaxClipGroupLoadMs, clipMs);
                AndroidClipGroupLoadCount++;
                yield return null;
            }
        }
#endif

        private void FinishVisualSetup()
        {
            TryApplySkin();
            actions = GetComponent<AarisBattleActions>();
            playerMotor = GetComponent<AarisThirdPersonPlayer>();
            if (playerMotor != null)
                fullRunSpeed = playerMotor.UnarmedSprintSpeedMetresPerSecond;
            weaponInventory = GetComponent<AarisWeaponInventory>();
            aerialDrop = GetComponent<AarisOfflineDrop>();
            if (aerialDrop != null && aerialDrop.IsRidingAircraft)
                presentationPaused = true;
            restingLocalPosition = visual.transform.localPosition;
            restingLocalRotation = visual.transform.localRotation;
            punchArm = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
            leftThigh = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            leftShin = animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
            leftFootBone = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
            rightThigh = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            rightShin = animator.GetBoneTransform(HumanBodyBones.RightLowerLeg);
            rightFootBone = animator.GetBoneTransform(HumanBodyBones.RightFoot);
            if (!IsLobbyPreview && (tacticalSoldierLoaded || realisticSoldierLoaded))
                AarisSubjectContacts.Register(transform, new Vector2(.85f, .75f),
                    .20f, 18f, controller, visual.transform,
                    leftFoot: leftFootBone, rightFoot: rightFootBone);
            proneChestBone = animator.GetBoneTransform(HumanBodyBones.Chest);
            proneHeadBone = animator.GetBoneTransform(HumanBodyBones.Head);
            proneLeftHandBone = animator.GetBoneTransform(HumanBodyBones.LeftHand);
            proneRightHandBone = animator.GetBoneTransform(HumanBodyBones.RightHand);
            balanceSpineBone = animator.GetBoneTransform(HumanBodyBones.Spine);
            locomotionHipsBone = animator.GetBoneTransform(HumanBodyBones.Hips);
            if (tacticalSoldierLoaded)
            {
                stanceNeckBone = animator.GetBoneTransform(HumanBodyBones.Neck);
                leftUpperArmBone = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
                rightUpperArmBone = punchArm;
                leftToeBone = animator.GetBoneTransform(HumanBodyBones.LeftToes);
                rightToeBone = animator.GetBoneTransform(HumanBodyBones.RightToes);
                leftForearmBone = animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
                rightForearmBone = animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
                leftMiddleBone = animator.GetBoneTransform(HumanBodyBones.LeftMiddleProximal);
                rightMiddleBone = animator.GetBoneTransform(HumanBodyBones.RightMiddleProximal);
                leftIndexBone = animator.GetBoneTransform(HumanBodyBones.LeftIndexProximal);
                leftLittleBone = animator.GetBoneTransform(HumanBodyBones.LeftLittleProximal);
                rightIndexBone = animator.GetBoneTransform(HumanBodyBones.RightIndexProximal);
                rightLittleBone = animator.GetBoneTransform(HumanBodyBones.RightLittleProximal);
                CacheFreeGaitFingerBones();
                Wardrobe = AarisVanguardCoat.Attach(animator, transform);
                heroFace = AarisHeroFace.Attach(animator, transform);
            }
            // Hide the saved player only after a candidate has a usable
            // animation graph and its evaluated body is beside the capsule.
            // Collision and camera ownership stay with the original player.
            placeholderRenderers = GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < placeholderRenderers.Length; i++)
                if (IsLegacyPlaceholderRenderer(placeholderRenderers[i]) &&
                    !placeholderRenderers[i].transform.IsChildOf(visual.transform))
                    placeholderRenderers[i].enabled = false;
            // A flight can hide the primitive avatar before this rig exists.
            // Honor its pending hide before the first rendered game frame.
            if (presentationPaused && graphReady) graph.Stop();
            if (presentationPaused) visual.SetActive(false);
            Debug.Log("Aaris: locally rigged Humanoid locomotion ready.");
        }

        // Only the saved primitive player pieces are placeholders. A weapon
        // equipped before this Start() can already be a child of the player;
        // hiding all child MeshRenderers makes that real weapon invisible.
        private static bool IsLegacyPlaceholderRenderer(MeshRenderer renderer)
        {
            return renderer != null &&
                renderer.gameObject.name.StartsWith("AarisPlayer_", StringComparison.Ordinal);
        }

        private bool TryInstantiateCharacter(string resourcePath, GameObject preloaded = null)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using var profilerScope = k_CharacterRig.Auto();
#endif
            GameObject source = preloaded;
#if !UNITY_ANDROID || UNITY_EDITOR
            // Editor tooling keeps its existing immediate scene-preview path.
            // On Android only the completed async request may create the rig.
            if (source == null) source = Resources.Load<GameObject>(resourcePath);
#endif
            if (source == null) return false;

#if UNITY_ANDROID && !UNITY_EDITOR || (UNITY_EDITOR && AARIS_ASYNC_FLIGHT_QA)
            double rigInstantiateStarted = Time.realtimeSinceStartupAsDouble;
#endif
            visual = Instantiate(source, transform, false);
#if UNITY_ANDROID && !UNITY_EDITOR || (UNITY_EDITOR && AARIS_ASYNC_FLIGHT_QA)
            AndroidRigInstantiateMs = Mathf.Max(AndroidRigInstantiateMs,
                (float)((Time.realtimeSinceStartupAsDouble - rigInstantiateStarted) * 1000d));
#endif
            visual.name = "AarisRiggedCharacterVisual";
            visual.transform.localPosition = Vector3.zero;
            visual.transform.localRotation = Quaternion.Euler(0f, modelYawOffset, 0f);
            SetLayerRecursively(visual.transform, gameObject.layer);
            DisablePrimaryImportHelpers(resourcePath);

            animator = visual.GetComponentInChildren<Animator>(true);
            if (animator == null)
                animator = visual.AddComponent<Animator>();

            if (resourcePath == PrimaryModel)
            {
                // The normalized rig's authored pose also works with older
                // serialized Humanoid settings on existing checkouts.
                Avatar normalizedAvatar = Resources.Load<Avatar>(PrimaryAvatar);
                if (normalizedAvatar != null && normalizedAvatar.isValid && normalizedAvatar.isHuman)
                    animator.avatar = normalizedAvatar;
            }

            if (animator.avatar == null || !animator.avatar.isValid || !animator.avatar.isHuman)
            {
                Avatar[] avatars = Resources.LoadAll<Avatar>(resourcePath);
                for (int i = 0; i < avatars.Length; i++)
                {
                    if (avatars[i] != null && avatars[i].isValid && avatars[i].isHuman)
                    {
                        animator.avatar = avatars[i];
                        break;
                    }
                }
            }
            if (animator.avatar != null && animator.avatar.isValid && animator.avatar.isHuman &&
                FitVisualToController(resourcePath) && ConfigureDrawableSkin(resourcePath))
            {
                primaryLoaded = resourcePath != FallbackModel;
                tacticalSoldierLoaded = resourcePath == PrimaryModel;
                realisticSoldierLoaded = resourcePath == PreviousPrimaryModel;
                try
                {
                    if (TryPrepareAnimatedBody()) return true;
                    Debug.LogWarning("Aaris: unusable posed body for " + resourcePath);
                }
                catch (Exception e)
                {
                    Debug.LogWarning("Aaris: player rig failed initial evaluation for " +
                        resourcePath + " (" + e.GetType().Name + ")");
                }
            }
            ReleaseAnimationGraph();
            visual.SetActive(false);
            Destroy(visual);
            visual = null;
            animator = null;
            bodySkin = null;
            return false;
        }

        private bool TryPrepareAnimatedBody()
        {
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            // Keep clip-level foot stabilization below the terrain-aware solve.
            animator.stabilizeFeet = true;
#if UNITY_ANDROID && !UNITY_EDITOR || (UNITY_EDITOR && AARIS_ASYNC_FLIGHT_QA)
            double graphStarted = Time.realtimeSinceStartupAsDouble;
#endif
            SetupAnimations();
            if (!graphReady) return false;
            graph.Evaluate(0f);
#if UNITY_ANDROID && !UNITY_EDITOR || (UNITY_EDITOR && AARIS_ASYNC_FLIGHT_QA)
            AndroidRigGraphSetupMs = Mathf.Max(AndroidRigGraphSetupMs,
                (float)((Time.realtimeSinceStartupAsDouble - graphStarted) * 1000d));
#endif

            // Import bounds can be centered correctly while the evaluated
            // geometry is still kilometres away. Check actual vertices once
            // per candidate, before using it to replace the saved body.
            var posed = new Mesh();
            try
            {
#if UNITY_ANDROID && !UNITY_EDITOR || (UNITY_EDITOR && AARIS_ASYNC_FLIGHT_QA)
                double bakeStarted = Time.realtimeSinceStartupAsDouble;
#endif
                bodySkin.BakeMesh(posed);
#if UNITY_ANDROID && !UNITY_EDITOR || (UNITY_EDITOR && AARIS_ASYNC_FLIGHT_QA)
                AndroidRigBakeMeshMs = Mathf.Max(AndroidRigBakeMeshMs,
                    (float)((Time.realtimeSinceStartupAsDouble - bakeStarted) * 1000d));
#endif
                if (posed.vertexCount == 0) return false;
                Transform skinTransform = bodySkin.transform;
                Vector3 actorCentre = transform.position + Vector3.up * (TargetHeightMetres * 0.5f);
                Vector3 meshCentre = skinTransform.TransformPoint(posed.bounds.center);
                Vector3 extents = posed.bounds.extents;
                float maxExtent = Mathf.Max(
                    skinTransform.TransformVector(Vector3.right * extents.x).magnitude,
                    Mathf.Max(skinTransform.TransformVector(Vector3.up * extents.y).magnitude,
                        skinTransform.TransformVector(Vector3.forward * extents.z).magnitude));
                return (meshCentre - actorCentre).sqrMagnitude <= 4f &&
                    maxExtent >= 0.03f && maxExtent <= 2.5f &&
                    bodySkin.bounds.Intersects(new Bounds(actorCentre, Vector3.one * 4f));
            }
            finally
            {
                Destroy(posed);
            }
        }

        internal static Bounds PlayerPoseBounds(CharacterController motor)
        {
            // Walking raised the head 44 mm above idle. A tucked boot
            // extended 165 mm below the airborne capsule in the native
            // sweep. Include both excursions without widening the rig.
            const float headMargin = .10f, footMargin = .20f;
            float sole = motor != null ? motor.skinWidth : .035f;
            float height = TargetHeightMetres + headMargin + footMargin;
            return new Bounds(Vector3.up * (height * .5f - footMargin - sole),
                new Vector3(2.9f, height, 2.9f));
        }

        internal static Bounds TransformPoseBounds(Bounds source, Matrix4x4 transform)
        {
            // The absolute linear matrix maps AABB extents exactly, including
            // yaw, corpse roll and imported model scale. No corner array or
            // renderer/mesh read is needed on a presentation frame.
            Vector3 extent = source.extents;
            Vector3 mapped = new Vector3(
                Mathf.Abs(transform.m00) * extent.x + Mathf.Abs(transform.m01) * extent.y + Mathf.Abs(transform.m02) * extent.z,
                Mathf.Abs(transform.m10) * extent.x + Mathf.Abs(transform.m11) * extent.y + Mathf.Abs(transform.m12) * extent.z,
                Mathf.Abs(transform.m20) * extent.x + Mathf.Abs(transform.m21) * extent.y + Mathf.Abs(transform.m22) * extent.z);
            return new Bounds(transform.MultiplyPoint3x4(source.center), mapped * 2f);
        }

        private bool ConfigureDrawableSkin(string resourcePath)
        {
            bodySkin = null;
            foreach (var skin in visual.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (!skin.enabled || skin.forceRenderingOff || !skin.gameObject.activeInHierarchy ||
                    skin.sharedMesh == null || skin.sharedMesh.vertexCount == 0)
                    continue;

                if (bodySkin == null || skin.sharedMesh.vertexCount > bodySkin.sharedMesh.vertexCount)
                    bodySkin = skin;
                if (resourcePath != PrimaryModel) continue;

                // The skeleton and its bind poses still drive skinning. Use
                // the upright actor as the culling reference so a leaning
                // hip cannot rotate a wide local envelope into the vertical.
                Bounds poseBounds = PlayerPoseBounds(controller);
                skin.rootBone = transform;
                skin.updateWhenOffscreen = false;
                skin.localBounds = poseBounds;
            }
            return bodySkin != null;
        }

        private void DisablePrimaryImportHelpers(string resourcePath)
        {
            if (resourcePath != PrimaryModel || visual == null) return;

            // The licensed TacticalSoldier FBX contains a root-level Icosphere
            // import helper that is not part of the skinned Humanoid. Keeping it
            // active stretches presentation bounds between the prefab origin and
            // the real skinned mesh thousands of bind-space units away.
            Transform helper = visual.transform.Find("Icosphere");
            if (helper == null) return;

            Renderer helperRenderer = helper.GetComponent<Renderer>();
            if (helperRenderer != null) helperRenderer.enabled = false;
            helper.gameObject.SetActive(false);
        }

        private bool TryFitHumanoidBonesToController(float endAllowance = .14f)
        {
            // Some valid skinned GLB/FBX rigs carry extreme bind-space vertex
            // coordinates even though their Humanoid skeleton is normal metric
            // scale. Renderer.bounds can therefore be unusable before the first
            // Animator evaluation. Measure a tightly-guarded Human skeleton
            // instead of accepting an arbitrary AABB.
            if (visual == null || animator == null || animator.avatar == null ||
                !animator.avatar.isValid || !animator.avatar.isHuman)
                return false;

            Transform head = animator.GetBoneTransform(HumanBodyBones.Head);
            Transform leftFoot = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
            Transform rightFoot = animator.GetBoneTransform(HumanBodyBones.RightFoot);
            if (head == null || leftFoot == null || rightFoot == null)
                return false;

            float feetY = Mathf.Min(leftFoot.position.y, rightFoot.position.y);
            float boneSpan = head.position.y - feetY;
            if (float.IsNaN(boneSpan) || float.IsInfinity(boneSpan) ||
                boneSpan < 0.80f || boneSpan > 2.50f)
                return false;

            float targetBoneSpan = TargetHeightMetres - endAllowance;
            float scale = Mathf.Clamp(targetBoneSpan / boneSpan, 0.50f, 2.00f);
            visual.transform.localScale *= scale;

            // Re-evaluate after scaling and align the full foot anchor. The
            // TacticalSoldier's Humanoid bones are metric, but its authored
            // skinned root is also offset in X/Z. Vertical-only correction can
            // leave the visible actor tens of metres beside/behind the capsule.
            Vector3 footAnchor = (leftFoot.position + rightFoot.position) * 0.5f;
            footAnchor.y = Mathf.Min(leftFoot.position.y, rightFoot.position.y);
            Vector3 targetFootAnchor = transform.position +
                Vector3.up * UprightAnkleClearanceMetres;
            visual.transform.position += targetFootAnchor - footAnchor;
            return true;
        }

        private bool FitVisualToController(string resourcePath)
        {
            // TacticalSoldier's authored skinned AABBs are not a reliable scale
            // source even after its root helper is hidden (one skin still spans
            // roughly 113 bind-space units). A valid Human skeleton is the
            // authoritative metric source for this known primary asset.
            if (resourcePath == PrimaryModel && TryFitHumanoidBonesToController(TacticalEndAllowance))
                return true;

            var renderers = visual.GetComponentsInChildren<Renderer>(true);
            Bounds combined = new Bounds();
            bool hasBounds = false;
            foreach (var renderer in renderers)
            {
                if (renderer == null || !renderer.enabled ||
                    !renderer.gameObject.activeInHierarchy) continue;
                if (!hasBounds) { combined = renderer.bounds; hasBounds = true; }
                else combined.Encapsulate(renderer.bounds);
            }
            if (!hasBounds || float.IsNaN(combined.size.y) ||
                float.IsInfinity(combined.size.y) ||
                combined.size.y < 0.01f || combined.size.y > 1000f)
                return TryFitHumanoidBonesToController();

            float scale = Mathf.Clamp(TargetHeightMetres / combined.size.y, 0.01f, 100f);
            // Bounds already include the imported root scale.
            visual.transform.localScale *= scale;
            // FBX pivots vary between packages. Align the bottom of the mesh with
            // the CharacterController's ground point, without moving the collider.
            // Renderer bounds follow the visual Transform directly; no physics
            // shape moved, so a global Physics.SyncTransforms() would be wasted.
            combined = new Bounds();
            hasBounds = false;
            foreach (var renderer in renderers)
            {
                if (renderer == null || !renderer.enabled ||
                    !renderer.gameObject.activeInHierarchy) continue;
                if (!hasBounds) { combined = renderer.bounds; hasBounds = true; }
                else combined.Encapsulate(renderer.bounds);
            }
            if (hasBounds)
                visual.transform.position += Vector3.up * (transform.position.y - combined.min.y);
            return true;
        }

        private Material BuildRealisticSoldierMaterial(Material source)
        {
            if (source == null) return null;
            if (realisticSkinMaterials.TryGetValue(source, out Material cached) &&
                cached != null) return cached;
            Shader shader = AarisShaderCache.Find("Universal Render Pipeline/Lit");
            if (shader == null) return source;

            Color sourceColor = Color.white;
            if (source.HasProperty("_BaseColor"))
                sourceColor = source.GetColor("_BaseColor");
            else if (source.HasProperty("_Color"))
                sourceColor = source.GetColor("_Color");
            Texture baseMap = source.HasProperty("_BaseMap")
                ? source.GetTexture("_BaseMap")
                : source.HasProperty("_MainTex") ? source.GetTexture("_MainTex") : null;
            Texture normal = source.HasProperty("_BumpMap")
                ? source.GetTexture("_BumpMap") : null;
            Texture metallicMap = source.HasProperty("_MetallicGlossMap")
                ? source.GetTexture("_MetallicGlossMap") : null;
            Texture occlusionMap = source.HasProperty("_OcclusionMap")
                ? source.GetTexture("_OcclusionMap") : null;
            Texture emissionMap = source.HasProperty("_EmissionMap")
                ? source.GetTexture("_EmissionMap") : null;
            bool hasAuthoredBase = baseMap != null && baseMap != Texture2D.whiteTexture;
            // Preserve imported maps and keywords on opaque local-player finishes.
            Shader subject = AarisShaderCache.Find("Aaris/Mobile Subject Lit");
            if (tacticalSoldierLoaded && subject != null && subject.isSupported && source.shader == subject)
                return source;
            if (hasAuthoredBase && source.shader == shader)
            {
                // One cached local tactical material per authored slot.
                if (subject == null || !subject.isSupported ||
                    source.GetFloat("_Surface") > .5f) return source;
                var finish = new Material(source) { name = "Aaris Hero " + source.name };
                finish.shader = subject;
                finish.shaderKeywords = source.shaderKeywords;
                string slot = source.name;
                float smooth = slot.IndexOf("Plate", StringComparison.OrdinalIgnoreCase) >= 0 ? .46f :
                    slot.IndexOf("Head", StringComparison.OrdinalIgnoreCase) >= 0 ? .40f :
                    slot.IndexOf("Pads", StringComparison.OrdinalIgnoreCase) >= 0 ? .32f :
                    slot.IndexOf("Puches", StringComparison.OrdinalIgnoreCase) >= 0 ? .24f : .18f;
                finish.SetFloat("_Smoothness", smooth);
                finish.SetFloat("_Metallic", 0f);
                realisticSkinMaterials[source] = finish;
                return finish;
            }

            string label = source.name ?? string.Empty;
            Color colour = sourceColor;
            float metallic = source.HasProperty("_Metallic")
                ? source.GetFloat("_Metallic") : 0.02f;
            float smoothness = source.HasProperty("_Smoothness")
                ? source.GetFloat("_Smoothness")
                : source.HasProperty("_Glossiness")
                    ? source.GetFloat("_Glossiness") : 0.18f;
            bool glass = false;
            bool fallbackCloth = !hasAuthoredBase &&
                (label.IndexOf("Clothes", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 label.IndexOf("Fabric", StringComparison.OrdinalIgnoreCase) >= 0);

            if (!hasAuthoredBase && label.IndexOf("Clothes", StringComparison.OrdinalIgnoreCase) >= 0)
            { colour = new Color(.16f,.205f,.165f,sourceColor.a); metallic = 0f; smoothness = .14f; }
            else if (!hasAuthoredBase && label.IndexOf("Fabric", StringComparison.OrdinalIgnoreCase) >= 0)
            { colour = new Color(.35f,.283f,.184f,sourceColor.a); metallic = 0f; smoothness = .10f; }
            else if (!hasAuthoredBase && label.IndexOf("Armor", StringComparison.OrdinalIgnoreCase) >= 0)
            { colour = new Color(.242f,.268f,.254f,sourceColor.a); metallic = .13f; smoothness = .47f; }
            else if (!hasAuthoredBase && label.IndexOf("Elements", StringComparison.OrdinalIgnoreCase) >= 0)
            { colour = new Color(.163f,.175f,.155f,sourceColor.a); metallic = .04f; smoothness = .27f; }
            else if (!hasAuthoredBase && label.IndexOf("Iron", StringComparison.OrdinalIgnoreCase) >= 0)
            { colour = new Color(.177f,.204f,.205f,sourceColor.a); metallic = .62f; smoothness = .48f; }
            else if (!hasAuthoredBase && label.IndexOf("Metal", StringComparison.OrdinalIgnoreCase) >= 0)
            { colour = new Color(.24f,.25f,.24f,sourceColor.a); metallic = .75f; smoothness = .55f; }
            else if (!hasAuthoredBase && label.IndexOf("Flesh", StringComparison.OrdinalIgnoreCase) >= 0)
            { colour = new Color(.42f,.29f,.20f,sourceColor.a); metallic = 0f; smoothness = .35f; }
            else if (!hasAuthoredBase && label.IndexOf("Shoes", StringComparison.OrdinalIgnoreCase) >= 0)
            { colour = new Color(.05f,.045f,.04f,sourceColor.a); metallic = 0f; smoothness = .18f; }
            else if (!hasAuthoredBase && label.IndexOf("Boots", StringComparison.OrdinalIgnoreCase) >= 0)
            { colour = new Color(.085f,.073f,.059f,sourceColor.a); metallic = 0f; smoothness = .20f; }
            else if (!hasAuthoredBase && label.IndexOf("Glass", StringComparison.OrdinalIgnoreCase) >= 0)
            { colour = new Color(.02f,.03f,.035f,.52f); metallic = .12f; smoothness = .88f; glass = true; }
            else if (!hasAuthoredBase && label.IndexOf("Skin", StringComparison.OrdinalIgnoreCase) >= 0)
            { colour = new Color(.04f,.045f,.04f,sourceColor.a); metallic = 0f; smoothness = .16f; }
            else if (baseMap == null && Mathf.Min(sourceColor.r,
                Mathf.Min(sourceColor.g, sourceColor.b)) > .72f)
            { colour = new Color(.14f,.15f,.13f,sourceColor.a); metallic = .03f; smoothness = .24f; }

            // The backup rig uses material colours for cloth, armour and boots.
            // Keep its separate transparent visor on the authored URP surface path.
            if (!glass && subject != null && subject.isSupported) shader = subject;
            var result = new Material(shader)
            {
                name = "Aaris Soldier PBR " + source.name,
                enableInstancing = true
            };
            // A small shared weave replaces the white albedo on the
            // untextured fallback cloth. Lit already samples this slot.
            Texture2D weave = fallbackCloth ? Resources.Load<Texture2D>(
                "AarisCharacters/Primary/Textures/AarisFallbackWovenCloth") : null;
            if (weave != null && result.HasProperty("_BaseMap"))
            {
                result.SetTexture("_BaseMap", weave);
                result.SetTextureScale("_BaseMap", new Vector2(2f, 2f));
                colour = new Color(colour.r * 1.09f, colour.g * 1.09f, colour.b * 1.09f, colour.a);
            }
            else if (baseMap != null && result.HasProperty("_BaseMap"))
            {
                result.SetTexture("_BaseMap", baseMap);
                string sourceMapProperty = source.HasProperty("_BaseMap")
                    ? "_BaseMap" : "_MainTex";
                result.SetTextureScale("_BaseMap", source.GetTextureScale(sourceMapProperty));
                result.SetTextureOffset("_BaseMap", source.GetTextureOffset(sourceMapProperty));
            }
            if (result.HasProperty("_BaseColor")) result.SetColor("_BaseColor", colour);
            if (normal != null && result.HasProperty("_BumpMap"))
            {
                result.SetTexture("_BumpMap", normal);
                if (source.HasProperty("_BumpScale") && result.HasProperty("_BumpScale"))
                    result.SetFloat("_BumpScale", source.GetFloat("_BumpScale"));
                result.EnableKeyword("_NORMALMAP");
            }
            if (metallicMap != null && result.HasProperty("_MetallicGlossMap"))
            {
                result.SetTexture("_MetallicGlossMap", metallicMap);
                result.EnableKeyword("_METALLICSPECGLOSSMAP");
            }
            if (occlusionMap != null && result.HasProperty("_OcclusionMap"))
            {
                result.SetTexture("_OcclusionMap", occlusionMap);
                result.EnableKeyword("_OCCLUSIONMAP");
            }
            if (emissionMap != null && result.HasProperty("_EmissionMap"))
            {
                result.SetTexture("_EmissionMap", emissionMap);
                if (source.HasProperty("_EmissionColor") &&
                    result.HasProperty("_EmissionColor"))
                    result.SetColor("_EmissionColor", source.GetColor("_EmissionColor"));
                result.EnableKeyword("_EMISSION");
            }
            if (result.HasProperty("_Metallic")) result.SetFloat("_Metallic", Mathf.Clamp01(metallic));
            if (result.HasProperty("_Smoothness")) result.SetFloat("_Smoothness", Mathf.Clamp01(smoothness));
            if (glass)
            {
                result.SetOverrideTag("RenderType", "Transparent");
                if (result.HasProperty("_Surface")) result.SetFloat("_Surface", 1f);
                if (result.HasProperty("_SrcBlend"))
                    result.SetFloat("_SrcBlend",
                        (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                if (result.HasProperty("_DstBlend"))
                    result.SetFloat("_DstBlend",
                        (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                if (result.HasProperty("_ZWrite")) result.SetFloat("_ZWrite", 0f);
                result.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                result.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            }
            realisticSkinMaterials[source] = result;
            return result;
        }

        private void ApplyRealisticSoldierMaterials()
        {
            foreach (var renderer in visual.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                Material[] source = renderer.sharedMaterials;
                if (source == null || source.Length == 0) continue;
                Material[] converted = new Material[source.Length];
                bool changed = false;
                for (int i = 0; i < source.Length; i++)
                {
                    converted[i] = BuildRealisticSoldierMaterial(source[i]);
                    if (converted[i] == null) converted[i] = source[i];
                    changed |= converted[i] != source[i];
                }
                if (changed) renderer.sharedMaterials = converted;
            }
        }

        private void TryApplySkin()
        {
            if (tacticalSoldierLoaded || realisticSoldierLoaded)
            {
                ApplyRealisticSoldierMaterials();
                return;
            }
            if (primaryLoaded)
            {
                // The bundled character includes normals, but its untextured body and hair
                // import in flat white. Keep authored colors/textures on replacement models.
                int baseMapId = Shader.PropertyToID("_BaseMap");
                int baseColorId = Shader.PropertyToID("_BaseColor");
                var properties = new MaterialPropertyBlock();
                foreach (var renderer in visual.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    var materials = renderer.sharedMaterials;
                    for (int i = 0; i < materials.Length; i++)
                    {
                        var material = materials[i];
                        if (material == null || !material.HasProperty(baseColorId) || !material.HasProperty(baseMapId)) continue;
                        var texture = material.GetTexture(baseMapId);
                        if (texture != null && texture != Texture2D.whiteTexture) continue;
                        var original = material.GetColor(baseColorId);
                        if (Mathf.Min(original.r, Mathf.Min(original.g, original.b)) < 0.75f) continue;

                        Color tint;
                        if (material.name.IndexOf("Superhero_Male", StringComparison.OrdinalIgnoreCase) >= 0)
                            tint = new Color(0.20f, 0.29f, 0.39f, original.a);
                        else if (material.name.IndexOf("MI_Hair", StringComparison.OrdinalIgnoreCase) >= 0)
                            tint = new Color(0.14f, 0.12f, 0.11f, original.a);
                        else continue;

                        renderer.GetPropertyBlock(properties, i);
                        properties.SetColor(baseColorId, tint);
                        renderer.SetPropertyBlock(properties, i);
                    }
                }
                return;
            }
            var skins = Resources.LoadAll<Texture2D>(KenneyClips);
            Texture2D chosen = null;
            int bestScore = int.MinValue;
            foreach (var tex in skins)
            {
                if (tex == null) continue;
                string n = tex.name.ToLowerInvariant();
                int score = (n.Contains("human") ? 8 : 0)
                    + (n.Contains("male") ? 3 : 0)
                    + (n.Contains("casual") ? 2 : 0)
                    - (n.Contains("zombie") ? 20 : 0);
                if (score > bestScore) { chosen = tex; bestScore = score; }
            }
            if (chosen == null || bestScore < 0) return;
            Shader shader = AarisShaderCache.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = AarisShaderCache.Find("Standard");
            if (shader == null) return;
            runtimeSkin = new Material(shader) { name = "AarisKenneyRuntimeSkin" };
            if (runtimeSkin.HasProperty("_BaseMap")) runtimeSkin.SetTexture("_BaseMap", chosen);
            else runtimeSkin.mainTexture = chosen;
            foreach (var skinned in visual.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                skinned.sharedMaterial = runtimeSkin;
        }

        private static void SetLayerRecursively(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            for (int i = 0; i < t.childCount; i++)
                SetLayerRecursively(t.GetChild(i), layer);
        }

        private AnimationClip FindClip(string name, string preferred)
        {
            // Unity imports each local FBX as an AnimationClip subasset.
            string location = primaryLoaded ? PrimaryClips + name : KenneyClips + name;
#if UNITY_ANDROID && !UNITY_EDITOR || (UNITY_EDITOR && AARIS_ASYNC_FLIGHT_QA)
            // This is already resident on the normal Android startup path.
            // Preserve synchronous fallback only for a future alternate
            // setup route that did not run the prewarm coroutine.
            AnimationClip[] clips = androidClipGroups.TryGetValue(
                location, out AnimationClip[] staged)
                ? staged : Resources.LoadAll<AnimationClip>(location);
#else
            var clips = Resources.LoadAll<AnimationClip>(location);
#endif
            AnimationClip fallback = null;
            foreach (var clip in clips)
            {
                if (clip == null || clip.legacy || !clip.humanMotion || clip.length < 0.02f) continue;
                string label = clip.name.ToLowerInvariant();
                if (label.Contains("preview") || label.Contains("pose")) continue;
                if (label.Contains(preferred)) return clip;
                if (fallback == null) fallback = clip;
            }
            return fallback;
        }

        private static bool MatchesMocapClipName(string importedName,
            string exactName)
        {
            if (string.IsNullOrEmpty(importedName) || string.IsNullOrEmpty(exactName))
                return false;
            if (string.Equals(importedName, exactName,
                StringComparison.OrdinalIgnoreCase)) return true;

            // Unity FBX imports can expose authored actions as
            // "Armature|clip". Match only the final namespace component:
            // broad EndsWith/Contains would accept unrelated look-alike clips.
            int separator = importedName.LastIndexOf('|');
            int leafLength = importedName.Length - separator - 1;
            return separator >= 0 && leafLength == exactName.Length &&
                string.Compare(importedName, separator + 1, exactName, 0,
                    exactName.Length, StringComparison.OrdinalIgnoreCase) == 0;
        }

        internal static AnimationClip FindMocapClip(AnimationClip[] clips,
            string exactName)
        {
            if (clips == null || clips.Length == 0) return null;
            foreach (var clip in clips)
            {
                if (clip == null || clip.legacy || !clip.humanMotion ||
                    clip.length < 0.02f) continue;
                if (MatchesMocapClipName(clip.name, exactName)) return clip;
            }
            return null;
        }

        private void SetupAnimations()
        {
            idleClip = FindClip("idle", "idle");
            if (IsLobbyPreview)
            {
                if (idleClip == null) return;
                graph = PlayableGraph.Create("AarisLobbyIdle");
                graph.SetTimeUpdateMode(DirectorUpdateMode.UnscaledGameTime);
                idlePlayable = AnimationClipPlayable.Create(graph, idleClip);
                idlePlayable.SetApplyFootIK(true);
                idlePlayable.SetSpeed(0d);
                var idleOutput = AnimationPlayableOutput.Create(graph, "Lobby", animator);
                idleOutput.SetSourcePlayable(idlePlayable);
                graphReady = true;
                graph.Play();
                return;
            }

            // Use the single local 100STYLE container only as a complete
            // locomotion set. Mixing one or two mocap clips with older KayKit
            // gait clips produces mismatched contacts/arm cadence, so any
            // missing or invalid Humanoid clip falls back to the reviewed set.
#if UNITY_ANDROID && !UNITY_EDITOR || (UNITY_EDITOR && AARIS_ASYNC_FLIGHT_QA)
            AnimationClip[] naturalClips = CalibratedSoldierLoaded
                ? androidNaturalClips ?? Resources.LoadAll<AnimationClip>(MocapLocomotion)
                : Array.Empty<AnimationClip>();
#else
            AnimationClip[] naturalClips = CalibratedSoldierLoaded
                ? Resources.LoadAll<AnimationClip>(MocapLocomotion)
                : Array.Empty<AnimationClip>();
#endif
            AnimationClip naturalWalk = FindMocapClip(naturalClips, "mocap_walk");
            AnimationClip naturalJog = FindMocapClip(naturalClips, "mocap_jog");
            AnimationClip naturalRun = FindMocapClip(naturalClips, "mocap_run");
            AnimationClip naturalCrouch = FindMocapClip(naturalClips, "mocap_crouch");
            naturalMocapLoaded = naturalWalk != null && naturalJog != null &&
                naturalRun != null && naturalCrouch != null;
            // Use the ready-made CC0 ALS crouch set as a pair: never blend
            // a new static stance against an unrelated old moving-crouch rig.
            // Their humanoid clips retarget through the existing Animator.
            AnimationClip alsCrouchIdle = CalibratedSoldierLoaded
                ? Resources.Load<AnimationClip>(AlsCrouchIdlePath) : null;
            AnimationClip alsCrouchForward = CalibratedSoldierLoaded
                ? Resources.Load<AnimationClip>(AlsCrouchForwardPath) : null;
            alsCrouchLoaded = alsCrouchIdle != null && alsCrouchForward != null &&
                !alsCrouchIdle.legacy && !alsCrouchForward.legacy &&
                alsCrouchIdle.humanMotion && alsCrouchForward.humanMotion;
            alsCrouchMovingWeight = 0f;

            runPhaseOffset = sprintPhaseOffset = 0f;
            runClip = naturalMocapLoaded ? naturalJog : FindClip("run", "run");
            walkClip = naturalMocapLoaded ? naturalWalk :
                (FindClip("walk", "walk") ?? runClip);
            sprintClip = naturalMocapLoaded ? naturalRun :
                (FindClip("sprint", "sprint") ?? runClip);
            // KayKit Running_A starts two preview samples later than walk.
            // The 100STYLE actions share one authored dataset/container, so
            // they must not inherit this source-specific phase correction.
            if (!naturalMocapLoaded && primaryLoaded && walkClip != runClip)
            {
                runPhaseOffset = -2f / 60f;
                sprintPhaseOffset = sprintClip == runClip ? runPhaseOffset : 0f;
            }
            proneClip = FindClip("prone", "prone");
            crawlClip = FindClip("crawl", "crawl");
            if (proneClip == null || crawlClip == null)
                Debug.LogWarning("Aaris: authored prone/crawl motion unavailable; using a low crouch fallback instead of tilting the entire character.");
            // Each FBX has one reviewed humanoid motion: never use the
            // Jump_Land clip for takeoff or airborne looping.
            AnimationClip jump = FindClip("jump", "jump");
            AnimationClip jumpStart = FindClip("jump_start", "jump") ?? jump;
            AnimationClip jumpLand = FindClip("jump_land", "jump") ?? jump;
            AnimationClip fall = FindClip("fall", "fall");
            crouchClip = alsCrouchLoaded ? alsCrouchIdle :
                (naturalMocapLoaded ? naturalCrouch :
                (FindClip("crouch", "crouch") ?? idleClip));
            crouchWalkClip = alsCrouchLoaded ? alsCrouchForward :
                (naturalMocapLoaded ? naturalCrouch :
                (FindClip("crouch_walk", "crouch") ?? crouchClip));
            // Use the developer-authored Human-muscle pose clips from
            // VRCEasyLoco (MIT), instead of our old FBX transition samples
            // and hardcoded "hold at frame 10" crouch/prone trick. Keep all
            // authored crawl and moving-crouch cycles; only static idle
            // stance poses change. The standalone .anim clips have no VRC SDK
            // dependency. A missing/non-human clip silently falls back.
            AnimationClip communityCrouch = CalibratedSoldierLoaded
                ? Resources.Load<AnimationClip>(
                    "AarisCharacters/CommunityStances/IdleCrouchDefault") : null;
            // EasyLoco's simpler authored lying-down idle has fewer root
            // muscle channels than its VR avatar default prone preset; keep
            // the original preset in Resources for an exact A/B fallback.
            AnimationClip communityProne = CalibratedSoldierLoaded
                ? Resources.Load<AnimationClip>(
                    "AarisCharacters/CommunityStances/IdleProneLyingDown") : null;
            communityStanceClipsLoaded = communityCrouch != null &&
                communityProne != null && communityCrouch.humanMotion &&
                communityProne.humanMotion;
            if (communityStanceClipsLoaded)
            {
                if (!alsCrouchLoaded)
                    crouchClip = communityCrouch;
                proneClip = communityProne;
                Debug.Log("AARIS_MIT_STANCE_CLIPS_ACTIVE EasyLoco prone with crouch fallback");
            }
            else if (CalibratedSoldierLoaded)
                Debug.LogWarning("AARIS_MIT_STANCE_CLIPS_FALLBACK old clips");
            // CC0 animation pack is imported once by Unity and its Humanoid
            // clips are extracted to lightweight Resources assets.
            AnimationClip cc0CrouchIdle = CalibratedSoldierLoaded
                ? Resources.Load<AnimationClip>("AarisCharacters/CC0Locomotion/Crouch_Idle_Loop") : null;
            AnimationClip cc0CrouchForward = CalibratedSoldierLoaded
                ? Resources.Load<AnimationClip>("AarisCharacters/CC0Locomotion/Crouch_Fwd_Loop") : null;
            AnimationClip cc0CrawlIdle = CalibratedSoldierLoaded
                ? Resources.Load<AnimationClip>("AarisCharacters/CC0Locomotion/Crawl_Idle_Symmetric") : null;
            AnimationClip cc0CrawlForward = CalibratedSoldierLoaded
                ? Resources.Load<AnimationClip>("AarisCharacters/CC0Locomotion/Crawl_Fwd_Loop") : null;
            cc0CrouchLoaded = cc0CrouchIdle != null && cc0CrouchForward != null &&
                cc0CrouchIdle.humanMotion && cc0CrouchForward.humanMotion &&
                !cc0CrouchIdle.legacy && !cc0CrouchForward.legacy &&
                !alsCrouchLoaded;
            cc0CrawlLoaded = cc0CrawlIdle != null && cc0CrawlForward != null &&
                cc0CrawlIdle.humanMotion && cc0CrawlForward.humanMotion &&
                !cc0CrawlIdle.legacy && !cc0CrawlForward.legacy;
            if (cc0CrouchLoaded)
            {
                crouchClip = cc0CrouchIdle;
                crouchWalkClip = cc0CrouchForward;
                Debug.Log("AARIS_CC0_CROUCH_SOURCE_ACTIVE Quaternius");
            }
            if (cc0CrawlLoaded)
            {
                proneClip = cc0CrawlIdle;
                crawlClip = cc0CrawlForward;
                Debug.Log("AARIS_CC0_PRONE_SOURCE_ACTIVE Quaternius");
            }
            punchClip = FindClip("punch", "punch");
            shootClip = FindClip("shoot", "shoot");
            if (punchClip == null) punchClip = idleClip;
            if (shootClip == null) shootClip = idleClip;
            if (idleClip == null || walkClip == null || runClip == null)
                return;
            if (jump == null) jump = idleClip;
            if (jumpStart == null) jumpStart = jump;
            if (jumpLand == null) jumpLand = jump;
            if (fall == null) fall = jump;

            graph = PlayableGraph.Create("AarisHumanoidLocomotion");
            graph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);
            // The upper-body attack layer preserves the independently blended gait.
            mixer = AnimationMixerPlayable.Create(graph, 12);
            weaponUpperMixer = AnimationMixerPlayable.Create(graph, 3);
            layered = AnimationLayerMixerPlayable.Create(graph, 2);
            idlePlayable = AnimationClipPlayable.Create(graph, idleClip);
            walkPlayable = AnimationClipPlayable.Create(graph, walkClip);
            runPlayable = AnimationClipPlayable.Create(graph, runClip);
            jumpPlayable = AnimationClipPlayable.Create(graph, jump);
            fallPlayable = AnimationClipPlayable.Create(graph, fall);
            crouchPlayable = AnimationClipPlayable.Create(graph, crouchClip);
            crouchWalkPlayable = AnimationClipPlayable.Create(graph, crouchWalkClip);
            jumpStartPlayable = AnimationClipPlayable.Create(graph, jumpStart);
            jumpLandPlayable = AnimationClipPlayable.Create(graph, jumpLand);
            punchPlayable = AnimationClipPlayable.Create(graph, punchClip);
            shootPlayable = AnimationClipPlayable.Create(graph, shootClip);
            sprintPlayable = AnimationClipPlayable.Create(graph, sprintClip);
            pronePlayable = AnimationClipPlayable.Create(graph, proneClip ?? crouchClip);
            crawlPlayable = AnimationClipPlayable.Create(graph, crawlClip ?? crouchWalkClip);
            // Do not contaminate rifle carry with a frozen Pistol_Shoot
            // shoulder pose. The analytic two-arm solver runs after this graph
            // and already places both hands on the real weapon. Use a neutral
            // authored idle sample only to steady the upper body; the actual
            // shoot clip remains isolated to real shot events below.
            readyHoldPlayable = AnimationClipPlayable.Create(graph, idleClip);
            readyHoldPlayable.SetSpeed(0d);
            readyHoldPlayable.SetTime(0d);
            // Keep one-shot clips short enough to react promptly to attacks
            // without blending over multiple shots in the same hold.
            punchPlayable.SetSpeed(0d);
            shootPlayable.SetSpeed(Mathf.Clamp(shootClip.length / 0.2f, 0.7f, 4.0f));
            jumpLandPlayable.SetSpeed(Mathf.Clamp(jumpLand.length / 0.3f, 0.7f, 3.0f));
            jumpStartPlayable.SetSpeed(Mathf.Clamp(jumpStart.length / 0.23f, 0.7f, 4.0f));
            // Stance FBX clips are transitions into a pose, not continuous gaits.
            // Freeze on the settled position: frame zero can still be standing.
            crouchPlayable.SetSpeed(0d);
            // 100STYLE crouch is an actual crouched locomotion cycle, so its
            // cycle boundary is a valid feet-down hold instead of KayKit's
            // kneeling transition frame. Legacy clips keep their reviewed hold.
            crouchPlayable.SetTime(cc0CrouchLoaded || naturalMocapLoaded ||
                alsCrouchLoaded || communityStanceClipsLoaded
                ? 0d : crouchClip.length * (10d / 24d));
            // The 24-frame KayKit Crawling source uses frame 0 as its prone
            // hold. Do not freeze a mid-crawl pose as the player's prone idle.
            // Only the missing-clip crouch fallback uses the crouch hold frame.
            pronePlayable.SetSpeed(0d);
            pronePlayable.SetTime(proneClip != null
                ? 0d : crouchClip.length * (10d / 24d));
            // Airborne looping is especially distracting when the jump clip
            // contains landing frames. Hold distinct ascent/descent samples.
            jumpPlayable.SetSpeed(0d);
            jumpPlayable.SetTime(jump.length * 0.39d);
            fallPlayable.SetSpeed(0d);
            fallPlayable.SetTime(fall.length * 0.72d);
            idlePlayable.SetApplyFootIK(true);
            walkPlayable.SetApplyFootIK(true);
            runPlayable.SetApplyFootIK(true);
            sprintPlayable.SetApplyFootIK(true);
            crouchWalkPlayable.SetApplyFootIK(true);
            // All gait clips use distance-driven SetTime in LateUpdate.
            // Freeze their independent clocks so the graph cannot advance
            // them a second time and introduce foot-slide at variable FPS.
            idlePlayable.SetSpeed(0d);
            walkPlayable.SetSpeed(0d);
            runPlayable.SetSpeed(0d);
            crouchWalkPlayable.SetSpeed(0d);
            sprintPlayable.SetSpeed(0d);
            pronePlayable.SetSpeed(0d);
            crawlPlayable.SetSpeed(0d);
            var baseInputs = new[]
            {
                idlePlayable, walkPlayable, runPlayable,
                jumpPlayable, fallPlayable, crouchPlayable,
                crouchWalkPlayable, jumpStartPlayable, jumpLandPlayable,
                sprintPlayable, pronePlayable, crawlPlayable
            };
            for (int i = 0; i < baseInputs.Length; i++)
            {
                graph.Connect(baseInputs[i], 0, mixer, i);
                float startingWeight = i == 0 ? 1f : 0f;
                mixer.SetInputWeight(i, startingWeight);
                lastBaseWeights[i] = startingWeight;
            }
            graph.Connect(readyHoldPlayable, 0, weaponUpperMixer, 0);
            graph.Connect(punchPlayable, 0, weaponUpperMixer, 1);
            graph.Connect(shootPlayable, 0, weaponUpperMixer, 2);
            weaponUpperMixer.SetInputWeight(0, 1f);
            weaponUpperMixer.SetInputWeight(1, 0f);
            weaponUpperMixer.SetInputWeight(2, 0f);
            lastUpperWeights[0] = 1f;
            lastUpperWeights[1] = lastUpperWeights[2] = 0f;

            // Explicitly mask root/legs and ALL foot IK, preserving running
            // and jumping foot cycles beneath firing/punching upper body.
            upperBodyMask = new AvatarMask();
            for (int i = 0; i < (int)AvatarMaskBodyPart.LastBodyPart; i++)
            {
                AvatarMaskBodyPart part = (AvatarMaskBodyPart)i;
                bool active = part == AvatarMaskBodyPart.Body ||
                    part == AvatarMaskBodyPart.LeftArm ||
                    part == AvatarMaskBodyPart.RightArm ||
                    part == AvatarMaskBodyPart.LeftFingers ||
                    part == AvatarMaskBodyPart.RightFingers;
                upperBodyMask.SetHumanoidBodyPartActive(part, active);
            }
            graph.Connect(mixer, 0, layered, 0);
            graph.Connect(weaponUpperMixer, 0, layered, 1);
            layered.SetInputWeight(0, 1f);
            layered.SetInputWeight(1, 0f);
            lastLayerWeight = 0f;
            lastLocomotionPhase = lastCrouchPhase = lastCrawlPhase = float.NaN;
            layered.SetLayerMaskFromAvatarMask(1, upperBodyMask);
            var output = AnimationPlayableOutput.Create(graph, "AarisHumanoidOutput", animator);
            output.SetSourcePlayable(layered);
            graphReady = true;
            graph.Play();
        }

        // Do not cross the Unity native boundary to set an unchanged mixer weight.
        // Tiny residual blend tails snap to zero; the threshold is 0.025% and
        // therefore does not alter visible gait, recoil, or stance transitions.
        private static void WriteWeightIfChanged(AnimationMixerPlayable output,
            float[] previous, int index, float requested)
        {
            if (!output.IsValid() || previous == null || index < 0 ||
                index >= previous.Length || index >= output.GetInputCount()) return;
            float weight = requested <= WeightWriteEpsilon ? 0f : Mathf.Clamp01(requested);
            if (Mathf.Abs(previous[index] - weight) <= WeightWriteEpsilon) return;
            output.SetInputWeight(index, weight);
            previous[index] = weight;
        }

        private void WriteLayerWeightIfChanged(float requested)
        {
            if (!layered.IsValid() || layered.GetInputCount() <= 1) return;
            float weight = requested <= WeightWriteEpsilon ? 0f : Mathf.Clamp01(requested);
            if (Mathf.Abs(lastLayerWeight - weight) <= WeightWriteEpsilon) return;
            layered.SetInputWeight(1, weight);
            lastLayerWeight = weight;
        }

        // Analytical two-bone knee solve shared by vertical planting and
        // bounded world-space stance-foot locking. No collision queries or heap allocation.
        private static void PlantLegToTarget(Transform thigh, Transform shin,
            Transform foot, Vector3 desiredFootWorld, Vector3 forward, float weight,
            float minimumKneeWorldY = -10000f, float kneePoleStrength = 0.90f,
            Vector3 anatomicalSideAxis = default(Vector3),
            float maximumKneeSideMetres = 0f, float maximumSideTurnDegrees = 0f,
            float forwardKneeWeight = 0f, Vector3 supportNormal = default(Vector3),
            float minimumKneeSupportDistance = 0f,
            bool enforceFootSupport = false, float minimumFootSupportDistance = 0f,
            Vector3 jointPlaneNormal = default, float jointPlaneDistance = 0f)
        {
            if (thigh == null || shin == null || foot == null || weight <= 0f) return;
            Vector3 hip = thigh.position;
            Vector3 knee = shin.position;
            Vector3 ankle = foot.position;
            float upper = (knee - hip).magnitude;
            float lower = (ankle - knee).magnitude;
            if (upper < 0.05f || lower < 0.05f) return;
            Vector3 targetFoot = Vector3.Lerp(
                ankle, desiredFootWorld, Mathf.Clamp01(weight));
            if (enforceFootSupport && supportNormal.y > .4f)
            {
                // Preserve the authored/locked XZ blend while giving the sole
                // floor priority during a stand-up or touchdown. Promoting the
                // entire solve to weight 1 would snap feet sideways mid-blend.
                float belowPlane = minimumFootSupportDistance -
                    Vector3.Dot(targetFoot, supportNormal);
                if (belowPlane > 0f) targetFoot.y += belowPlane / supportNormal.y;
            }
            Vector3 line = targetFoot - hip;
            float actualDistance = line.magnitude;
            if (actualDistance < 0.01f) return;
            float distance = Mathf.Clamp(actualDistance,
                Mathf.Abs(upper - lower) + 0.005f, upper + lower - 0.005f);
            Vector3 axis = line / actualDistance;
            targetFoot = hip + axis * distance;
            // During the roll onto the toe the ankle can be higher than
            // the hip. Clamping along the reach axis then buries the toe.
            // Stay on the same reach sphere and shorten only tangential travel.
            if (enforceFootSupport && supportNormal.y > .4f &&
                Vector3.Dot(targetFoot, supportNormal) < minimumFootSupportDistance - .0001f)
            {
                float rise = Mathf.Clamp((minimumFootSupportDistance -
                    Vector3.Dot(hip, supportNormal)) / distance, -1f, 1f);
                Vector3 tangent = Vector3.ProjectOnPlane(axis, supportNormal);
                if (tangent.sqrMagnitude > .000001f)
                {
                    axis = tangent.normalized * Mathf.Sqrt(Mathf.Max(0f, 1f - rise * rise)) +
                        supportNormal * rise;
                    targetFoot = hip + axis * distance;
                }
            }
            // Transport the animated bend plane with the ankle axis. Projecting
            // the old knee directly onto the new axis can flip a nearly straight
            // knee to the back when ground contact moves the ankle.
            Vector3 animatedAxis = (ankle - hip).normalized;
            Vector3 currentKnee = knee - hip;
            Vector3 bend = Vector3.ProjectOnPlane(currentKnee, animatedAxis);
            bend = Quaternion.FromToRotation(animatedAxis, axis) * bend;
            Vector3 forwardBend = Vector3.ProjectOnPlane(forward, axis);
            if (bend.sqrMagnitude < 0.0001f ||
                (kneePoleStrength >= 0.89f &&
                 Vector3.Dot(bend, forwardBend) < 0f))
                bend = forwardBend;
            if (bend.sqrMagnitude < 0.0001f)
                bend = Vector3.ProjectOnPlane(Vector3.up, axis);
            if (bend.sqrMagnitude < 0.0001f) return;
            bend.Normalize();
            // Keep crouch's existing 90% pole bias, and let settled prone
            // blend toward its upward pole. A linear vector blend between
            // antiparallel directions can collapse to (0,0,0) at 50%,
            // making a nearly straight knee snap or fold. Rotate along the
            // hip-to-ankle plane instead: this stays unit-length for every
            // intermediate stance weight and needs no extra allocations.
            if (minimumKneeWorldY > -1000f &&
                forwardBend.sqrMagnitude > 0.0001f &&
                kneePoleStrength > 0.001f)
            {
                Vector3 pole = forwardBend.normalized;
                float poleSin = Vector3.Dot(axis, Vector3.Cross(bend, pole));
                float poleCos = Mathf.Clamp(Vector3.Dot(bend, pole), -1f, 1f);
                float poleAngle = Mathf.Atan2(poleSin, poleCos) * Mathf.Rad2Deg;
                bend = Quaternion.AngleAxis(
                    poleAngle * Mathf.Clamp01(kneePoleStrength), axis) * bend;
            }
            float along = (upper * upper - lower * lower + distance * distance) /
                (2f * distance);
            float across = Mathf.Sqrt(Mathf.Max(
                0f, upper * upper - along * along));
            // Ground-safe knee correction without a nonlinear interpolation
            // mismatch. The previous code computed a *linear* y fraction and
            // fed it to Vector3.Slerp. That can miss the floor and snap all
            // the way to the upward pole on consecutive animation frames.
            // Solve the minimum upward component directly on the knee's
            // exact two-bone bend circle, retaining the existing side-plane.
            // A real support plane is solved below. A second, horizontal
            // floor at the boot height can tip a cross-slope knee sideways.
            if (minimumKneeWorldY > -1000f && across > 0.005f && jointPlaneNormal.y <= .4f)
            {
                float kneeY = hip.y + axis.y * along + bend.y * across;
                if (kneeY < minimumKneeWorldY)
                {
                    Vector3 upwardBend = Vector3.ProjectOnPlane(Vector3.up, axis);
                    if (upwardBend.sqrMagnitude > 0.0001f)
                    {
                        upwardBend.Normalize();
                        float requiredY = (minimumKneeWorldY -
                            hip.y - axis.y * along) / across;
                        float requiredUp = Mathf.Clamp(
                            requiredY / Mathf.Max(upwardBend.y, 0.0001f), -1f, 1f);
                        float currentUp = Mathf.Clamp(
                            Vector3.Dot(bend, upwardBend), -1f, 1f);
                        if (requiredUp > currentUp)
                        {
                            Vector3 tangent = bend - upwardBend * currentUp;
                            // At an exactly downward pole the tangent
                            // vanishes. Use the existing animated forward
                            // hint to choose a deterministic bend plane.
                            if (tangent.sqrMagnitude < 0.000001f)
                                tangent = Vector3.ProjectOnPlane(
                                    forwardBend, upwardBend);
                            if (tangent.sqrMagnitude < 0.000001f)
                                tangent = Vector3.Cross(axis, upwardBend);
                            tangent.Normalize();
                            bend = upwardBend * requiredUp + tangent *
                                Mathf.Sqrt(Mathf.Max(
                                    0f, 1f - requiredUp * requiredUp));
                        }
                    }
                }
            }
            Vector3 kneeGoal = hip + axis * along + bend * across;
            // Native PlayMode revealed a 52.6cm sideways knee excursion in
            // the *entering-prone* crossfade. Keep the precise two-bone
            // lengths/ankle contact, and trim only the excess knee lateral
            // component on that bend circle. This leaves upright, settled
            // crouch/prone, turning, running and prone->stand untouched.
            // Rotation is limited per solve; no extra raycast or allocation.
            if (maximumSideTurnDegrees > 0.001f &&
                maximumKneeSideMetres > 0.05f && across > 0.01f &&
                anatomicalSideAxis.sqrMagnitude > 0.25f)
            {
                float kneeSide = Vector3.Dot(kneeGoal - hip, anatomicalSideAxis);
                if (Mathf.Abs(kneeSide) > maximumKneeSideMetres)
                {
                    Vector3 lateralBasis = Vector3.ProjectOnPlane(
                        anatomicalSideAxis, axis);
                    float sideAxisLength = lateralBasis.magnitude;
                    if (sideAxisLength > 0.10f)
                    {
                        lateralBasis /= sideAxisLength;
                        float oldSide = Vector3.Dot(bend, lateralBasis);
                        float desiredSide = Mathf.Clamp(
                            (Mathf.Clamp(kneeSide, -maximumKneeSideMetres,
                                maximumKneeSideMetres) -
                             along * Vector3.Dot(axis, anatomicalSideAxis)) /
                            (across * sideAxisLength), -0.995f, 0.995f);
                        Vector3 otherBend = bend - lateralBasis * oldSide;
                        if (otherBend.sqrMagnitude < 0.0001f)
                        {
                            // Deterministic tangent for a knee exactly on
                            // the lateral axis; prefer the already-safe up.
                            otherBend = Vector3.ProjectOnPlane(
                                Vector3.up, axis);
                            otherBend -= lateralBasis *
                                Vector3.Dot(otherBend, lateralBasis);
                        }
                        if (otherBend.sqrMagnitude > 0.0001f)
                        {
                            Vector3 desiredBend = lateralBasis * desiredSide +
                                otherBend.normalized * Mathf.Sqrt(Mathf.Max(
                                    0f, 1f - desiredSide * desiredSide));
                            Vector3 candidateBend = Vector3.RotateTowards(
                                bend, desiredBend,
                                maximumSideTurnDegrees * Mathf.Deg2Rad, 0f);
                            Vector3 candidateKnee = hip + axis * along +
                                candidateBend * across;
                            // When the lateral trim wants to lower an already
                            // ground-level crouch knee, rejecting it entirely
                            // leaves a 50cm sideways bend. Choose the upward
                            // branch of the SAME exact-length bend circle:
                            // preserve the desired side value and maximize
                            // upward reach in the remaining tangent plane.
                            // No new IK pass, allocations or collision probe.
                            if (candidateKnee.y < minimumKneeWorldY - 0.002f)
                            {
                                Vector3 safeUp = Vector3.ProjectOnPlane(
                                    Vector3.up, axis);
                                safeUp -= lateralBasis *
                                    Vector3.Dot(safeUp, lateralBasis);
                                if (safeUp.sqrMagnitude > 0.0001f)
                                {
                                    Vector3 raisedBend =
                                        lateralBasis * desiredSide +
                                        safeUp.normalized * Mathf.Sqrt(
                                            Mathf.Max(0f, 1f -
                                                desiredSide * desiredSide));
                                    candidateBend = Vector3.RotateTowards(
                                        bend, raisedBend,
                                        maximumSideTurnDegrees * Mathf.Deg2Rad,
                                        0f);
                                    candidateKnee = hip + axis * along +
                                        candidateBend * across;
                                }
                            }
                            // Never trade ground clearance for a cosmetic
                            // side constraint if the upward solution cannot
                            // reach the valid floor-safe sector this frame.
                            if (candidateKnee.y >= minimumKneeWorldY - 0.002f)
                            {
                                bend = candidateBend;
                                kneeGoal = candidateKnee;
                            }
                        }
                    }
                }
            }
            if (forwardKneeWeight > .001f && across > .005f &&
                forwardBend.sqrMagnitude > .0001f && Vector3.Dot(bend, forwardBend) < 0f)
            {
                // After the clearance and side limits, the standing-to-crouch
                // blend can still pick the rear half of the bend circle.
                // Find the closest forward bend that clears the actual
                // support plane, without moving the foot or stretching bones.
                Vector3 centre = hip + axis * along;
                Vector3 pole = forwardBend.normalized;
                Vector3 raisedSide = Vector3.Cross(axis, pole);
                if (Vector3.Dot(raisedSide, supportNormal) < 0f) raisedSide = -raisedSide;
                float poleHeight = Vector3.Dot(pole, supportNormal);
                float sideHeight = Vector3.Dot(raisedSide, supportNormal);
                float requiredHeight = (minimumKneeSupportDistance -
                    Vector3.Dot(centre, supportNormal)) / across;
                float angle = 0f;
                if (poleHeight < requiredHeight)
                {
                    float maxHeight = Mathf.Sqrt(poleHeight * poleHeight + sideHeight * sideHeight);
                    float highestAngle = Mathf.Atan2(sideHeight, poleHeight);
                    angle = highestAngle - Mathf.Acos(Mathf.Clamp(
                        requiredHeight / Mathf.Max(.0001f, maxHeight), -1f, 1f));
                }
                angle = Mathf.Clamp(angle, 0f, 75f * Mathf.Deg2Rad);
                Vector3 forwardSector = pole * Mathf.Cos(angle) + raisedSide * Mathf.Sin(angle);
                float turn = Vector3.SignedAngle(bend, forwardSector, axis) * forwardKneeWeight;
                Vector3 preferredKnee = centre + (Quaternion.AngleAxis(turn, axis) * bend) * across;
                if (Vector3.Dot(preferredKnee, supportNormal) >= minimumKneeSupportDistance - .002f)
                    kneeGoal = preferredKnee;
            }
            // Side slopes change the floor height as a joint swings outward.
            // Solve the actual normal constraint on the remaining bend circle.
            if (jointPlaneNormal.y > .4f && across > .0001f &&
                Vector3.Dot(kneeGoal, jointPlaneNormal) < jointPlaneDistance)
            {
                Vector3 centre = hip + axis * along;
                Vector3 raised = Vector3.ProjectOnPlane(jointPlaneNormal, axis);
                float span = raised.magnitude;
                if (span > .0001f)
                {
                    raised /= span;
                    float lift = Mathf.Clamp((jointPlaneDistance - Vector3.Dot(centre, jointPlaneNormal)) /
                        (span * across), -1f, 1f);
                    Vector3 side = Vector3.Cross(axis, raised);
                    if (Vector3.Dot(side, kneeGoal - centre) < 0f) side = -side;
                    kneeGoal = centre + (raised * lift + side *
                        Mathf.Sqrt(Mathf.Max(0f, 1f - lift * lift))) * across;
                }
            }
            Vector3 oldUpper = shin.position - thigh.position;
            Vector3 newUpper = kneeGoal - thigh.position;
            if (oldUpper.sqrMagnitude < 0.0001f ||
                newUpper.sqrMagnitude < 0.0001f) return;
            Quaternion footRotation = foot.rotation;
            thigh.rotation = Quaternion.FromToRotation(oldUpper, newUpper) *
                thigh.rotation;
            Vector3 oldLower = foot.position - shin.position;
            Vector3 newLower = targetFoot - shin.position;
            if (oldLower.sqrMagnitude > 0.0001f &&
                newLower.sqrMagnitude > 0.0001f)
                shin.rotation = Quaternion.FromToRotation(oldLower, newLower) *
                    shin.rotation;
            foot.rotation = footRotation;
        }

        // Humanoid FBXs are not guaranteed to face the CharacterController's
        // local forward. Use the actual left/right hip axis for the knee pole,
        // matching the anatomical basis already used by low stances. This
        // prevents a sideways imported pelvis from flipping standing knees
        // when a shoe loses support at a ledge or during a swing.
        private Vector3 AnatomicalKneeForward()
        {
            if (leftThigh != null && rightThigh != null)
            {
                Vector3 hipRight = Vector3.ProjectOnPlane(
                    rightThigh.position - leftThigh.position, Vector3.up);
                if (hipRight.sqrMagnitude > 0.02f)
                    return Vector3.Cross(hipRight.normalized, Vector3.up).normalized;
            }
            return transform.forward;
        }

        private void CorrectReversedSwingKnee(Transform thigh, Transform shin,
            Transform foot, Vector3 kneeForward)
        {
            Vector3 axis = (foot.position - thigh.position).normalized;
            Vector3 forwardBend = Vector3.ProjectOnPlane(kneeForward, axis);
            if (forwardBend.sqrMagnitude < 0.01f) return;
            Vector3 bend = Vector3.ProjectOnPlane(shin.position - thigh.position, axis);
            if (Vector3.Dot(bend, forwardBend.normalized) < -0.015f)
                PlantLegToTarget(thigh, shin, foot, foot.position, kneeForward, 1f);
        }

        // Fade the positional lock as the body turns away from the heading
        // at touchdown. A slow pivot can accumulate twist below the rate gate.
        private static float FootAnchorTurnWeight(float plantedYaw, float currentYaw)
        {
            float twist = Mathf.Abs(Mathf.DeltaAngle(plantedYaw, currentYaw));
            return 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(12f, 32f, twist));
        }

        // Calculate the eventual low-stance X/Z contact BEFORE sampling the
        // floor. Previously the support ray hit the planned shoe location,
        // then a world-locked shoe shifted up to 10 cm elsewhere; on stairs
        // and ramps its Y belonged to the WRONG ground point.
        // This value-type helper runs once per boot and adds zero raycasts.
        private static Vector3 ResolveLowStanceFootContact(Vector3 goal,
            float planarSpeed, float turnDegreesPerSecond, float weight,
            bool transitioningStance,
            float currentYaw, ref float plantedYaw, ref bool contactLocked, ref Vector3 contactWorld)
        {
            bool turningFast = Mathf.Abs(turnDegreesPerSecond) > 110f;
            // Changing hip positions must not inherit yesterday's world
            // anchor: early crouch/prone/standing and quick turns unlock.
            if (planarSpeed >= 0.18f || weight < 0.30f ||
                turningFast || transitioningStance)
            {
                contactLocked = false;
            }
            else if (!contactLocked)
            {
                contactWorld = goal;
                plantedYaw = currentYaw;
                contactLocked = true;
            }
            else
            {
                Vector3 drift = new Vector3(contactWorld.x - goal.x,
                    0f, contactWorld.z - goal.z);
                float twistWeight = FootAnchorTurnWeight(plantedYaw, currentYaw);
                if (drift.sqrMagnitude > 0.20f * 0.20f || twistWeight <= 0f)
                    contactLocked = false;
                else
                    goal += Vector3.ClampMagnitude(drift, 0.10f) * twistWeight;
            }
            return goal;
        }

        private static void PlantCrouchLeg(Transform thigh, Transform shin,
            Transform foot, float ankleWorldY, Vector3 forward, float weight,
            Vector3 resolvedFootWorld, float kneeClearance,
            float kneePoleStrength, Vector3 anatomicalSideAxis,
            float kneeLateralMaxMetres, float maxKneeSideTurnDegrees,
            float forwardKneeWeight, Vector3 supportNormal, float ankleClearance,
            bool enforceSoleSupport = false)
        {
            if (foot == null || float.IsNaN(ankleWorldY) || weight <= 0.005f)
                return;
            // The planned X/Z already includes the bounded world-foot lock.
            // Support was sampled at that EXACT resolved X/Z this frame.
            Vector3 targetFoot = resolvedFootWorld;
            targetFoot.y = ankleWorldY;
            float kneeFloor = ankleWorldY + kneeClearance;
            Vector3 supportPoint = targetFoot - Vector3.up * ankleClearance;
            float kneePadClearance = Vector3.Dot(supportPoint, supportNormal) + .12f;
            PlantLegToTarget(thigh, shin, foot, targetFoot, forward, weight,
                kneeFloor, kneePoleStrength, anatomicalSideAxis,
                kneeLateralMaxMetres, maxKneeSideTurnDegrees,
                forwardKneeWeight, supportNormal, kneePadClearance,
                enforceSoleSupport, Vector3.Dot(targetFoot, supportNormal));
        }

        // Crouching should keep feet within a compact, balanced footprint;
        // prone legs should extend behind the hips instead of frog-splaying
        // sideways. Preserve authored locomotion, but gently clamp excessive
        // stationary transition spread; full heel retargeting remains settled-only.
        // No additional physics queries, allocations or collision changes.
        private void PlanBalancedLowStanceFeet(float proneShare,
            float lowPose, float dominantRigWeight, float planarSpeed,
            out Vector3 leftGoal, out Vector3 rightGoal,
            out Vector3 crouchKneeForward)
        {
            leftGoal = leftFootBone != null ? leftFootBone.position : Vector3.zero;
            rightGoal = rightFootBone != null ? rightFootBone.position : Vector3.zero;
            crouchKneeForward = transform.forward;
            if (leftFootBone == null || rightFootBone == null ||
                leftThigh == null || rightThigh == null ||
                leftShin == null || rightShin == null ||
                locomotionHipsBone == null) return;

            // Always derive the crouch knee pole from the *current thighs*.
            // The old early return used transform.forward on moving crouch,
            // even though the imported FBX pelvis faces almost 90 degrees
            // away from the capsule. This could twist knees on crawl/pivots.
            Vector3 anatomicalRight = Vector3.ProjectOnPlane(
                rightThigh.position - leftThigh.position, Vector3.up);
            bool validAnatomicalRight = anatomicalRight.sqrMagnitude > 0.02f;
            if (validAnatomicalRight)
            {
                anatomicalRight.Normalize();
                crouchKneeForward = Vector3.Cross(anatomicalRight,
                    Vector3.up).normalized;
            }

            float settledPose = Mathf.SmoothStep(0f, 1f,
                Mathf.InverseLerp(0.68f, 0.96f, lowPose));
            float stationary = 1f - Mathf.SmoothStep(0f, 1f,
                Mathf.InverseLerp(0.07f, 0.38f, planarSpeed));
            // Native four-step Play Mode capture exposed 70.2cm ankle
            // separation while entering prone, and 76.9cm when standing up.
            // The late-only full stance solver does not constrain those
            // brief crossfades. Symmetrically trim ONLY excess horizontal
            // splay, by <=16cm per shoe, before the existing ground rays
            // sample those resolved target positions. At speed, in air or
            // at upright idle the correction vanishes naturally.
            Vector3 stanceSeparation = Vector3.ProjectOnPlane(
                rightGoal - leftGoal, Vector3.up);
            float stanceSpread = stanceSeparation.magnitude;
            float guard = stationary * Mathf.SmoothStep(0f, 1f,
                Mathf.InverseLerp(0.025f, 0.11f, lowPose));
            if (stanceSpread > 0.50f && guard > 0.001f)
            {
                float eachShoeMetres = Mathf.Min(
                    (stanceSpread - 0.50f) * 0.5f, 0.16f) * guard;
                Vector3 inward = stanceSeparation *
                    (eachShoeMetres / stanceSpread);
                leftGoal += inward;
                rightGoal -= inward;
            }
            // Native 30-frame Play Mode measurement of an ACTUALLY moving
            // prone actor found 0.66-0.81m lateral shoe separation even though
            // the grounded knees were guarded. The stationary-only spread
            // correction above fades out during movement, so shoe targets
            // remain wider than the hips throughout crawl strides.
            //
            // Trim ONLY the excess hip-side component while a predominantly
            // prone actor is moving and settled. Leave the sagittal stride
            // completely authored: moving both feet towards the hip midline
            // along the current anatomical right axis does not shorten steps.
            // Smoothly gate entry/exit and cap each shoe's shift to 17.5cm.
            // Support Y is still sampled at the *corrected* X/Z below, with
            // the existing 2-bone reach and terrain guard as final authority.
            // This is value-type math; no new physics query or allocation.
            float movingProneGuard =
                Mathf.SmoothStep(0f, 1f,
                    Mathf.InverseLerp(0.48f, 0.94f, proneShare)) *
                Mathf.SmoothStep(0f, 1f,
                    Mathf.InverseLerp(0.12f, 0.48f, planarSpeed)) *
                Mathf.SmoothStep(0f, 1f,
                    Mathf.InverseLerp(0.78f, 0.98f, dominantRigWeight));
            if (validAnatomicalRight && movingProneGuard > 0.001f)
            {
                float lateralSeparation = Vector3.Dot(
                    rightGoal - leftGoal, anatomicalRight);
                float excessLateral = Mathf.Abs(lateralSeparation) - 0.47f;
                if (excessLateral > 0f)
                {
                    float eachShoe = Mathf.Min(excessLateral * 0.5f,
                        0.175f) * movingProneGuard;
                    Vector3 inward = anatomicalRight *
                        (Mathf.Sign(lateralSeparation) * eachShoe);
                    leftGoal += inward;
                    rightGoal -= inward;
                }
            }

            // A crouch->prone crossfade can have lowPose=1 with BOTH
            // individual stance weights around 0.5. That is not settled:
            // a full reach correction there can yank heels by 52-74cm and
            // fold the knees. Trust the dominant individual stance weight,
            // not the sum, and fade foot retargeting in only near completion.
            float dominantSettled = Mathf.SmoothStep(0f, 1f,
                Mathf.InverseLerp(0.90f, 0.995f, dominantRigWeight));
            float correction = settledPose * stationary * dominantSettled;
            if (correction < 0.001f) return;

            float prone = Mathf.SmoothStep(0f, 1f,
                Mathf.InverseLerp(0.35f, 0.85f, proneShare));
            Vector3 facing = transform.forward;
            if (prone > 0.001f && proneHeadBone != null)
            {
                // The root yaw is not necessarily the crawling torso yaw after
                // Humanoid retargeting. Use the REAL hip-to-head direction.
                Vector3 torso = Vector3.ProjectOnPlane(
                    proneHeadBone.position - locomotionHipsBone.position,
                    Vector3.up);
                if (torso.sqrMagnitude > 0.04f)
                    facing = Vector3.Slerp(facing, torso.normalized, prone);
            }
            facing = Vector3.ProjectOnPlane(facing, Vector3.up).normalized;
            if (facing.sqrMagnitude < 0.25f) return;

            Vector3 right = Vector3.Cross(Vector3.up, facing).normalized;
            // Match left/right to the imported skeleton, not a guessed FBX yaw.
            if (Vector3.Dot(right, rightThigh.position - leftThigh.position) < 0f)
                right = -right;
            Vector3 hipMid = (leftThigh.position + rightThigh.position) * 0.5f;
            // Keep the original skeleton-specific fallback for rigs
            // without a reliable left/right thigh separation.
            if (!validAnatomicalRight)
            {
                anatomicalRight = right;
                crouchKneeForward = Vector3.Cross(anatomicalRight,
                    Vector3.up).normalized;
            }
            // Preserve the native-validated crouch foot stagger on this
            // humanoid; the fully symmetric candidate caused a 25.5 cm
            // left/right knee-height difference in real Unity Play Mode.
            // Derive a small width-only extension on unusually broad rigs.
            // For this soldier's normal hip width the goals remain exactly
            // the reviewed crouch baseline, not a new knee-pole guess.
            float hipWidth = Mathf.Abs(Vector3.Dot(
                rightThigh.position - leftThigh.position, anatomicalRight));
            float extraCrouchHalfWidth = Mathf.Clamp(
                (hipWidth - 0.38f) * 0.33f, 0f, 0.035f);
            float crouchHalfWidth = 0.19f + extraCrouchHalfWidth;
            Vector3 crouchLeft = hipMid -
                anatomicalRight * crouchHalfWidth +
                crouchKneeForward * 0.14f;
            Vector3 crouchRight = hipMid +
                anatomicalRight * crouchHalfWidth +
                crouchKneeForward * 0.22f;
            // Scale the prone extension to EACH leg's actual segment lengths.
            // A hardcoded 1.055m target is unreachable on shorter retargeted
            // avatars and can make a knee fold while the foot is ground-locked.
            float leftLegReach = (leftShin.position -
                leftThigh.position).magnitude +
                (leftFootBone.position - leftShin.position).magnitude;
            float rightLegReach = (rightShin.position -
                rightThigh.position).magnitude +
                (rightFootBone.position - rightShin.position).magnitude;
            float leftExtension = Mathf.Clamp(
                leftLegReach - 0.045f, 0.35f, 1.055f);
            float rightExtension = Mathf.Clamp(
                rightLegReach - 0.045f, 0.35f, 1.055f);
            Vector3 proneLeft = leftThigh.position -
                facing * leftExtension - right * 0.035f;
            Vector3 proneRight = rightThigh.position -
                facing * rightExtension + right * 0.035f;
            Vector3 requestedLeft = Vector3.Lerp(crouchLeft, proneLeft, prone);
            Vector3 requestedRight = Vector3.Lerp(crouchRight, proneRight, prone);
            // Never teleport boots: cap retargeting within one footstep and
            // use existing analytic leg lengths as the final reach authority.
            Vector3 leftDelta = Vector3.ProjectOnPlane(
                requestedLeft - leftGoal, Vector3.up);
            Vector3 rightDelta = Vector3.ProjectOnPlane(
                requestedRight - rightGoal, Vector3.up);
            // Keep crouch's authored small step, but let the stationary
            // settled prone heels reach the extension they actually need.
            // Movement and transition correction still fade to zero.
            float reachBudget = Mathf.Lerp(0.52f, 0.74f, prone);
            leftGoal += Vector3.ClampMagnitude(leftDelta, reachBudget) * correction;
            rightGoal += Vector3.ClampMagnitude(rightDelta, reachBudget) * correction;
        }

        // One non-allocating ground sample per foot on low stances; unlike
        // motor-bottom height this works on bridges and sloped terrain.
        private float SupportedAnkleY(Transform foot, float clearance,
            out Vector3 supportNormal)
        {
            return SupportedAnkleY(foot, clearance, out supportNormal,
                foot != null ? foot.position : Vector3.zero);
        }

        // Reuse the SAME one-ray-per-foot budget at the planned position:
        // a candidate unsupported over an edge is rejected, never planted.
        private float SupportedAnkleY(Transform foot, float clearance,
            out Vector3 supportNormal, Vector3 sampleWorld)
        {
            supportNormal = Vector3.up;
            // A ray miss is not a floor. At ledges, gaps or non-walkable
            // surfaces, preserve the authored unsupported foot instead of
            // inventing a support plane at the motor origin.
            if (foot == null) return float.NaN;
            Vector3 origin = sampleWorld + Vector3.up * 0.70f;
            // Do not exclude the whole player layer: terrain, bridges and the
            // actor are often all Default (layer 0). The hit loop below
            // filters only colliders belonging to this character.
            int worldMask = Physics.DefaultRaycastLayers;
            Ray ray = new Ray(origin, Vector3.down);
            int count = AarisPhysicsHitBuffer.Raycast(ray, 1.70f, worldMask,
                ref ankleSupportHits, 128, out RaycastHit[] hits);
            float closest = float.PositiveInfinity;
            float floor = float.NaN;
            Collider support = null;
            // Plant only on surfaces the authoritative CharacterController can
            // actually stand/walk on. The old fixed normal.y >= 0.55 gate
            // accepted ~57-degree faces even though the saved player capsule
            // uses a 46-degree slope limit, making boots stick to steep rock
            // sides while the body correctly slid away. A small tolerance
            // absorbs triangle-normal noise at road/terrain seams.
            float slopeLimit = controller != null ? controller.slopeLimit : 46f;
            float minWalkableNormalY = Mathf.Cos(
                Mathf.Clamp(slopeLimit + 3f, 0f, 89f) * Mathf.Deg2Rad);
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = hits[i];
                if (hit.collider == null || hit.normal.y < minWalkableNormalY ||
                    hit.collider.transform.IsChildOf(transform) ||
                    hit.distance >= closest) continue;
                closest = hit.distance;
                floor = hit.point.y + clearance;
                supportNormal = hit.normal;
                support = hit.collider;
            }
            if (clearance == 0f || leftHeroSole.valid || rightHeroSole.valid) bootTile.Bind(support);
            return floor;
        }

        internal void CacheHeroBootSole(Transform foot, Vector3 heelWorld,
            Vector3 toeWorld, Vector3 leftWorld, Vector3 rightWorld)
        {
            if (foot == null || (foot != leftFootBone && foot != rightFootBone)) return;
            HeroBootSole sole = new HeroBootSole
            {
                valid = true,
                centre = foot.InverseTransformPoint((heelWorld + toeWorld) * .5f),
                lengthAxis = foot.InverseTransformVector((toeWorld - heelWorld) * .5f),
                widthAxis = foot.InverseTransformVector((rightWorld - leftWorld) * .5f)
            };
            if (foot == leftFootBone) leftHeroSole = sole;
            else rightHeroSole = sole;
        }

        // Capture only across one contact solve. The pelvis or leg may move
        // before the next solve, even for the same foot in the same frame.
        private readonly struct WorldBootSole
        {
            public readonly bool valid;
            public readonly Quaternion rotation;
            public readonly Vector3 centre, lengthAxis, widthAxis;

            public WorldBootSole(Transform foot, HeroBootSole sole)
            {
                rotation = foot.rotation;
                valid = sole.valid;
                if (!sole.valid)
                {
                    centre = lengthAxis = widthAxis = default;
                    return;
                }
                // TransformVector includes scale from the imported hierarchy.
                centre = foot.TransformVector(sole.centre);
                lengthAxis = foot.TransformVector(sole.lengthAxis);
                widthAxis = foot.TransformVector(sole.widthAxis);
            }
        }

        private WorldBootSole ReadSole(Transform foot) =>
            new WorldBootSole(foot, foot == leftFootBone ? leftHeroSole :
                foot == rightFootBone ? rightHeroSole : default);

        private float HeroSoleSupportY(in WorldBootSole pose, Vector3 sampleWorld,
            float sampledAnkleY, float sampledClearance, Vector3 supportNormal,
            Quaternion finalRotation)
        {
            if (!pose.valid || float.IsNaN(sampledAnkleY) ||
                supportNormal.y < .4f) return sampledAnkleY;
            Quaternion delta = finalRotation * Quaternion.Inverse(pose.rotation);
            Vector3 centre = delta * pose.centre;
            Vector3 length = delta * pose.lengthAxis;
            Vector3 width = delta * pose.widthAxis;
            float along = Vector3.Dot(length, supportNormal);
            float across = Vector3.Dot(width, supportNormal);
            // Exact support of the boot's 24-sided rounded-square sole.
            // The shared tailoring perimeter uses signed sin/cos ^ .65.
            // Its symmetric quadrant has only seven unique candidates, so
            // no per-frame trigonometry, powers or temporary array is needed.
            float a = Mathf.Abs(along), b = Mathf.Abs(across);
            float radius = Mathf.Max(a, b);
            radius = Mathf.Max(radius, .9777176512f * a + .4153818822f * b);
            radius = Mathf.Max(radius, .4153818822f * a + .9777176512f * b);
            radius = Mathf.Max(radius, .9107410470f * a + .6372803137f * b);
            radius = Mathf.Max(radius, .6372803137f * a + .9107410470f * b);
            radius = Mathf.Max(radius, .7982983864f * (a + b));
            float soleOffset = Vector3.Dot(centre, supportNormal) -
                radius;
            Vector3 supportPoint = sampleWorld;
            supportPoint.y = sampledAnkleY - sampledClearance;
            // A sole spans both sides of a height-field triangle boundary.
            // Allow a small seam margin only on sloping ground.
            supportPoint.y += Mathf.InverseLerp(.995f, .935f, supportNormal.y) * .007f;
            return supportPoint.y + (.002f - soleOffset) / supportNormal.y;
        }

        private Quaternion PrepareHeroSoleSupport(in WorldBootSole pose, Vector3 goal,
            Vector3 normal, ref float ankleY, ref float clearance,
            float weight, float maxDegrees, float blendScale)
        {
            Quaternion rotation = SupportedFootRotation(pose, normal,
                weight, maxDegrees, blendScale);
            float originalY = ankleY;
            float originalClearance = clearance;
            ankleY = HeroSoleSupportY(pose, goal, originalY,
                originalClearance, normal, rotation);
            clearance += ankleY - originalY;
            return rotation;
        }

        private static float RelaxedLegReach(Transform thigh, Transform shin,
            Transform foot)
        {
            float upper = (shin.position - thigh.position).magnitude;
            float lower = (foot.position - shin.position).magnitude;
            // A 12-degree bend remains visibly relaxed. Keep additional reach
            // margin under the analytical solver's existing 5mm extension cap.
            return Mathf.Min(upper + lower - .006f, Mathf.Sqrt(
                upper * upper + lower * lower +
                2f * upper * lower * .9781476f));
        }

        private static float RelaxedLegPelvisRise(Vector3 span, float reach)
        {
            float horizontalSqr = span.x * span.x + span.z * span.z;
            if (reach <= .2f || horizontalSqr >= reach * reach) return float.NaN;
            return Mathf.Sqrt(reach * reach - horizontalSqr) - span.y;
        }

        private Vector3 RelaxedIdlePelvisBalance()
        {
            Vector3 left = leftThigh.position - leftUprightPlantWorld;
            Vector3 right = rightThigh.position - rightUprightPlantWorld;
            float leftReach = RelaxedLegReach(leftThigh, leftShin, leftFootBone);
            float rightReach = RelaxedLegReach(rightThigh, rightShin, rightFootBone);
            Vector3 difference = right - left;
            Vector3 planar = Vector3.ProjectOnPlane(difference, Vector3.up);
            Vector3 shift = Vector3.zero;
            if (planar.sqrMagnitude > .0025f)
            {
                // The imported rig's right leg is 3.6cm longer. A shared Y
                // lift alone leaves that knee bent after the left is straight.
                // Intersect both reach spheres while retaining both ankle
                // goals: the difference of their squared lengths is a plane.
                float rhs = (rightReach * rightReach - leftReach * leftReach -
                    right.sqrMagnitude + left.sqrMagnitude) * .5f;
                Vector3 origin = planar * (rhs / planar.sqrMagnitude);
                Vector3 direction = Vector3.up - planar *
                    (difference.y / planar.sqrMagnitude);
                Vector3 span = left + origin;
                float a = direction.sqrMagnitude;
                float b = Vector3.Dot(span, direction);
                float c = span.sqrMagnitude - leftReach * leftReach;
                float discriminant = b * b - a * c;
                if (discriminant >= 0f)
                {
                    Vector3 solution = origin + direction *
                        ((-b + Mathf.Sqrt(discriminant)) / a);
                    shift = Vector3.ClampMagnitude(
                        Vector3.ProjectOnPlane(solution, Vector3.up), .10f);
                }
            }
            float leftRise = RelaxedLegPelvisRise(left + shift, leftReach);
            float rightRise = RelaxedLegPelvisRise(right + shift, rightReach);
            if (float.IsNaN(leftRise) || float.IsNaN(rightRise)) return Vector3.zero;
            float rise = Mathf.Min(leftRise, rightRise);
            // Limit this cosmetic recenter to a settled hero stance. If a
            // footprint would need a substantial drop, retain its authored XZ.
            if (rise < -.015f)
            {
                shift = Vector3.zero;
                leftRise = RelaxedLegPelvisRise(left, leftReach);
                rightRise = RelaxedLegPelvisRise(right, rightReach);
                if (float.IsNaN(leftRise) || float.IsNaN(rightRise)) return Vector3.zero;
                rise = Mathf.Min(leftRise, rightRise);
            }
            // A clamped negative solution can still be unreachable. Reject it
            // instead of forcing an old ankle goal and lifting both boots.
            if (rise < -.015f) return Vector3.zero;
            shift.y = Mathf.Min(rise, .075f);
            if ((left + shift).sqrMagnitude > (leftReach + .0005f) * (leftReach + .0005f) ||
                (right + shift).sqrMagnitude > (rightReach + .0005f) * (rightReach + .0005f))
                return Vector3.zero;
            return shift;
        }

        private float ExtendRelaxedIdleLegs(float speed, float turnRate,
            float lowPose, float dt)
        {
            relaxedIdleBalanceApplied = false;
#if UNITY_EDITOR
            relaxedIdleBalanceRequested = Vector3.zero;
            relaxedIdleBalanceRejectReason = 1;
#endif
            if (!leftHeroSole.valid || !rightHeroSole.valid ||
                locomotionHipsBone == null || leftThigh == null || leftShin == null ||
                rightThigh == null || rightShin == null ||
                leftFootBone == null || rightFootBone == null ||
                (actions != null && (actions.IsArmed ||
                    actions.Stance != AarisBattleActions.PlayerStance.Standing)) ||
                lowPose >= .025f || speed >= .22f ||
                Mathf.Abs(turnRate) >= 55f)
            {
                relaxedIdleExtensionWeight = 0f;
                relaxedIdleAnchorSettleSeconds = 0f;
                return 0f;
            }
#if UNITY_EDITOR
            relaxedIdleLeftAuthoredAnkle = leftFootBone.position;
            relaxedIdleRightAuthoredAnkle = rightFootBone.position;
#endif
            // Landing and locomotion blends still change the authored ankle
            // footprint after the capsule has become stationary. Do not keep
            // a world lock acquired from those transient poses: the existing
            // support solver follows the current animated XZ during this short
            // acquisition window, then the settled footprint is retained.
            // No synthetic step target, offsets or additional rays are used.
            if (airborneBlend > .035f || runBlend > .035f)
                relaxedIdleAnchorSettleSeconds = 0f;
            else
                relaxedIdleAnchorSettleSeconds = Mathf.Min(.14f,
                    relaxedIdleAnchorSettleSeconds + dt);
            if (relaxedIdleAnchorSettleSeconds < .14f)
            {
                leftUprightPlantLocked = false;
                rightUprightPlantLocked = false;
                relaxedIdleExtensionWeight = 0f;
#if UNITY_EDITOR
                relaxedIdleBalanceRejectReason = 2;
#endif
                return 0f;
            }
            if (!leftUprightPlantLocked || !rightUprightPlantLocked ||
                Mathf.Abs(leftUprightPlantWorld.y - rightUprightPlantWorld.y) > .10f)
            {
                relaxedIdleExtensionWeight = 0f;
#if UNITY_EDITOR
                relaxedIdleBalanceRejectReason = 3;
#endif
                return 0f;
            }
            Vector3 leftAnchorError = Vector3.ProjectOnPlane(
                leftUprightPlantWorld - leftFootBone.position, Vector3.up);
            Vector3 rightAnchorError = Vector3.ProjectOnPlane(
                rightUprightPlantWorld - rightFootBone.position, Vector3.up);
            if (leftAnchorError.sqrMagnitude > .20f * .20f ||
                rightAnchorError.sqrMagnitude > .20f * .20f)
            {
                // Idle cosmetics never authorize an old footprint after a
                // spawn/teleport or a large authored stance change.
                leftUprightPlantLocked = false;
                rightUprightPlantLocked = false;
                relaxedIdleExtensionWeight = 0f;
                relaxedIdleAnchorSettleSeconds = 0f;
#if UNITY_EDITOR
                relaxedIdleBalanceRejectReason = 4;
#endif
                return 0f;
            }
            float stillness = 1f - Mathf.SmoothStep(0f, 1f,
                Mathf.InverseLerp(.025f, .22f, speed));
            float settled = 1f - Mathf.SmoothStep(0f, 1f,
                Mathf.InverseLerp(.002f, .025f, lowPose));
            float stableTurn = 1f - Mathf.SmoothStep(0f, 1f,
                Mathf.InverseLerp(10f, 55f, Mathf.Abs(turnRate)));
            relaxedIdleExtensionWeight = Mathf.Lerp(relaxedIdleExtensionWeight,
                stillness * settled * stableTurn, 1f - Mathf.Exp(-dt * 12f));
            Vector3 shift = RelaxedIdlePelvisBalance() *
                relaxedIdleExtensionWeight * stillness * settled * stableTurn;
#if UNITY_EDITOR
            relaxedIdleBalanceRequested = shift;
            relaxedIdleBalanceRejectReason = shift.sqrMagnitude <= .000001f ? 5 : 0;
#endif
            Vector3 planarShift = Vector3.ProjectOnPlane(shift, Vector3.up);
            float safeAnchorDistance = UprightPlantBreakDistanceMetres - .005f;
            if ((leftAnchorError - planarShift).sqrMagnitude > safeAnchorDistance * safeAnchorDistance ||
                (rightAnchorError - planarShift).sqrMagnitude > safeAnchorDistance * safeAnchorDistance)
            {
#if UNITY_EDITOR
                relaxedIdleBalanceRejectReason = 6;
#endif
                return 0f;
            }
            relaxedIdleBalanceApplied = shift.sqrMagnitude > .000001f;
            if (relaxedIdleBalanceApplied) locomotionHipsBone.position += shift;
            return shift.y;
        }

        // Upright locomotion previously relied only on clip Foot IK. Keep a
        // bounded world-space stance-foot lock near real support so the planted
        // boot does not skate while the root advances; release for swing/teleport.
        // Existing support hits are reused, so this adds no new physics queries.
        private struct AnkleSupportSample
        {
            public Transform foot;
            public Vector3 footPosition, normal;
            public AarisContactTile tile;
            public float height;
        }

        // The retargeted 100STYLE clips have asymmetric contact timing.
        // In the middle of each measured support window the boot must move
        // back relative to the actor by exactly the distance travelled.
        // Fade back to mocap on either side, during pivots and for strafes.
        private float MatchSupportTravel(Transform foot, float turnRate, ref Vector3 sample)
        {
            if (!naturalMocapLoaded || !leftHeroSole.valid || !rightHeroSole.valid) return 0f;
            float moving = lastBaseWeights[1] + lastBaseWeights[2] + lastBaseWeights[9];
            if (sampledStride <= 0f || moving <= .01f || Mathf.Abs(turnRate) >= 100f) return 0f;
            Vector3 forward = transform.forward;
            float drive = Vector3.Dot(controller.velocity, forward) * gaitDirection;
            float straight = Mathf.InverseLerp(.35f, 1.4f, drive) *
                (1f - Mathf.InverseLerp(25f, 100f, Mathf.Abs(turnRate))) *
                (1f - Mathf.InverseLerp(.12f, .52f, Mathf.Abs(Vector3.Dot(
                    controller.velocity, transform.right)) / Mathf.Max(.1f, drive)));
            if (straight <= .001f) return 0f;
            bool left = foot == leftFootBone;
            float mid = left ? Mathf.Lerp(.19f, Mathf.Lerp(.14f, .045f, sprintBlend), walkRunBlend)
                : Mathf.Lerp(.77f, .735f, walkRunBlend);
            float relative = Mathf.Repeat(mid - locomotionPhase + .5f, 1f) - .5f;
            float distance = relative * sampledStride;
            float contact = moving * straight * (1f - Mathf.SmoothStep(0f, 1f,
                Mathf.InverseLerp(.21f, .46f, Mathf.Abs(distance))));
            float offset = distance - Vector3.Dot(sample - transform.position, forward);
            sample += forward * (Mathf.Clamp(offset, -.16f, .16f) * contact);
            return contact;
        }

        private void PlantUprightContact(Transform thigh, Transform shin,
            Transform foot, float planarSpeed, float turnDegreesPerSecond,
            float uprightWeight, Vector3 kneeForward,
            AnkleSupportSample coarseSupport,
            ref float plantedYaw, ref bool plantLocked, ref Vector3 plantWorld,
            float idleExtension = 0f)
        {
            if (thigh == null || shin == null || foot == null ||
                uprightWeight <= 0.001f)
            {
                plantLocked = false;
                return;
            }

            // At a stair edge, the locked X/Z can be over a different tread
            // from the animated ankle. Sample height and normal at the actual goal.
            bool turningFast = Mathf.Abs(turnDegreesPerSecond) > 140f;
            Vector3 sampleWorld = foot.position;
            if (!plantLocked && !turningFast && leftHeroSole.valid && rightHeroSole.valid &&
                actions != null && !actions.IsArmed && planarSpeed < .22f && lastBaseWeights[0] > .8f)
            {
                // Set the relaxed footprint once, before sampling its floor.
                // Preserve authored stagger and the existing planted yaw lock.
                Vector3 side = transform.right;
                float width = Vector3.Dot(sampleWorld - thigh.position, side);
                float excess = width - Mathf.Clamp(width, -.108f, .108f);
                sampleWorld -= side * Mathf.Clamp(excess, -.07f, .07f);
            }
            if (plantLocked)
            {
                Vector3 horizontalError = Vector3.ProjectOnPlane(
                    plantWorld - foot.position, transform.up);
                float twistWeight = FootAnchorTurnWeight(plantedYaw, lastFacingYaw);
                if (turningFast || horizontalError.magnitude > UprightPlantBreakDistanceMetres ||
                    twistWeight <= 0f)
                {
                    plantLocked = false;
                }
                else
                {
                    float speed01 = Mathf.InverseLerp(2.8f, fullRunSpeed, planarSpeed);
                    float maxCorrection = Mathf.Lerp(0.105f, 0.072f, speed01);
                    sampleWorld += Vector3.ClampMagnitude(horizontalError, maxCorrection) * twistWeight;
                }
            }
            if (relaxedIdleBalanceApplied && plantLocked)
            {
                // Recentring the pelvis must not move the settled boot goals.
                sampleWorld.x = plantWorld.x;
                sampleWorld.z = plantWorld.z;
            }

            float travelContact = MatchSupportTravel(foot, turnDegreesPerSecond, ref sampleWorld);
            Vector3 supportNormal = coarseSupport.normal;
            // Restore the cached tile together with its normal. A new
            // ray binds its own tile whenever the support position changed.
            bootTile = coarseSupport.tile;
            float supportY = coarseSupport.foot == foot &&
                coarseSupport.footPosition.Equals(sampleWorld)
                ? coarseSupport.height
                : SupportedAnkleY(foot, UprightAnkleClearance(planarSpeed),
                    out supportNormal, sampleWorld);
            if (float.IsNaN(supportY))
            {
                plantLocked = false;
                CorrectReversedSwingKnee(thigh, shin, foot, kneeForward);
                return;
            }

            float sampledSupportY = supportY;
            float sampledClearance = UprightAnkleClearance(planarSpeed);
            var pose = ReadSole(foot);
            supportY = HeroSoleSupportY(pose, sampleWorld, sampledSupportY,
                sampledClearance, supportNormal, pose.rotation);
            float gap = foot.position.y - supportY;
            float contactWeight = gap <= 0f ? 1f :
                1f - Mathf.SmoothStep(0f, 1f,
                    Mathf.InverseLerp(0.025f, 0.14f, gap));
            if (relaxedIdleBalanceApplied && plantLocked) contactWeight = 1f;
            if (contactWeight <= 0.001f)
            {
                plantLocked = false;
                CorrectReversedSwingKnee(thigh, shin, foot, kneeForward);
                return;
            }

            float speedWeight = Mathf.Lerp(0.95f, 0.62f,
                Mathf.InverseLerp(0.8f, fullRunSpeed, planarSpeed));
            float solveWeight = gap <= 0f ? 1f : speedWeight;
            float finalWeight = contactWeight * solveWeight * Mathf.Clamp01(uprightWeight);
            finalWeight = Mathf.Lerp(finalWeight, uprightWeight, travelContact * contactWeight);
            // The pelvis can rise in a settled idle while both already locked
            // boots stay planted. This branch is absent from gait/low stances.
            if (relaxedIdleBalanceApplied && plantLocked) finalWeight = 1f;
            float finalClearance = sampledClearance;
            supportY = sampledSupportY;
            Quaternion supportedRotation = PrepareHeroSoleSupport(pose,
                sampleWorld, supportNormal, ref supportY, ref finalClearance,
                finalWeight, 32f, .85f);
            bool fittedSole = pose.valid;
            if (fittedSole)
            {
                Vector3 floor = sampleWorld;
                floor.y = sampledSupportY - sampledClearance;
                Quaternion delta = supportedRotation * Quaternion.Inverse(pose.rotation);
                supportY += BootEdgeRise(pose, delta, floor, supportNormal) / supportNormal.y;
            }
            gap = foot.position.y - supportY;
            if (turningFast || (!relaxedIdleBalanceApplied &&
                gap > UprightPlantReleaseGapMetres) || finalWeight < 0.16f)
                plantLocked = false;
            if (!turningFast && !plantLocked && gap <= UprightPlantEnterGapMetres && finalWeight >= 0.58f)
            {
                plantWorld = sampleWorld;
                plantWorld.y = supportY;
                plantedYaw = lastFacingYaw;
                plantLocked = true;
            }
            else if (plantLocked)
            {
                plantWorld.y = supportY;
            }

            // Complete this frame at the sampled goal. A released lock uses
            // the authored ankle again on the following frame.
            Vector3 targetFoot = sampleWorld;
            targetFoot.y = supportY;
            PlantLegToTarget(thigh, shin, foot, targetFoot, kneeForward, finalWeight,
                supportNormal: supportNormal, enforceFootSupport: fittedSole,
                minimumFootSupportDistance: Vector3.Dot(targetFoot, supportNormal));
            foot.rotation = supportedRotation;
        }

        // The toe and heel can cross a terrain edge while the ankle
        // is still on the previous triangle. Use its cached height field.
        private float BootEdgeRise(in WorldBootSole pose, Quaternion delta,
            Vector3 floor, Vector3 normal)
        {
            Vector3 mid = floor + delta * pose.centre;
            Vector3 length = delta * pose.lengthAxis;
            float heel = bootTile.Rise(mid - length, floor, normal);
            float toe = bootTile.Rise(mid + length, floor, normal);
            float rise = Mathf.Max(heel, toe);
            if (rise <= .002f) return rise;
            // An oblique ridge first meets the rounded corner of the boot.
            Vector3 edge = mid + length * (heel > toe ? -.91f : .91f);
            Vector3 side = delta * pose.widthAxis * .637f;
            return Mathf.Max(rise, Mathf.Max(bootTile.Rise(edge - side, floor, normal),
                bootTile.Rise(edge + side, floor, normal)));
        }

        private Quaternion SupportedFootRotation(in WorldBootSole pose, Vector3 supportNormal,
            float solveWeight, float maxDegrees, float blendScale)
        {
            if (solveWeight <= 0.001f)
                return pose.rotation;
            if (pose.valid && supportNormal.y > .4f && proneBlend < .05f &&
                (actions == null || actions.Stance != AarisBattleActions.PlayerStance.Prone))
            {
                // The imported foot's local up/forward are not the new boot's
                // sole axes. Align the actual registered sole plane, including
                // on flat ground: clearing its lowest edge alone leaves the
                // opposite heel or toe visibly suspended.
                Vector3 soleNormal = Vector3.Cross(pose.lengthAxis, pose.widthAxis);
                if (soleNormal.sqrMagnitude > .000001f)
                {
                    Quaternion soleTilt = Quaternion.FromToRotation(
                        soleNormal.normalized, supportNormal);
                    float blend = Mathf.Clamp01(solveWeight * blendScale);
                    if (relaxedIdleBalanceApplied)
                    {
                        // Both idle footprints are already locked. Settle the
                        // complete sole using the existing idle fade; its exact
                        // final rotation also feeds the analytic height solve.
                        blend = Mathf.Lerp(blend, 1f,
                            Mathf.Clamp01(relaxedIdleExtensionWeight));
                    }
                    else
                    {
                        // Retain the contact solver's authored toe-off/swing
                        // weighting and angular cap during locomotion/crouch.
                        soleTilt = Quaternion.RotateTowards(
                            Quaternion.identity, soleTilt, maxDegrees);
                    }
                    return Quaternion.Slerp(pose.rotation,
                        soleTilt * pose.rotation, blend);
                }
            }
            if (supportNormal.y >= 0.999f) return pose.rotation;
            Quaternion slopeTilt = Quaternion.FromToRotation(
                transform.up, supportNormal);
            slopeTilt = Quaternion.RotateTowards(
                Quaternion.identity, slopeTilt, maxDegrees);
            return Quaternion.Slerp(pose.rotation, slopeTilt * pose.rotation,
                Mathf.Clamp01(solveWeight * blendScale));
        }

        private void AlignFootToSupport(Transform foot, Vector3 supportNormal,
            float solveWeight, float maxDegrees, float blendScale)
        {
            if (foot == null) return;
            // The prone fallback uses only the bone rotation.
            var pose = proneBlend >= .05f ? new WorldBootSole(foot, default) : ReadSole(foot);
            foot.rotation = SupportedFootRotation(pose, supportNormal, solveWeight, maxDegrees, blendScale);
        }

        private static void LoopPlayable(AnimationClipPlayable playable, AnimationClip clip, double cycle)
        {
            if (!playable.IsValid() || clip == null || clip.length < 0.02f) return;
            double seconds = cycle * clip.length;
            playable.SetTime(seconds - Math.Floor(seconds / clip.length) * clip.length);
        }

        private void HideLegacyPlaceholders()
        {
            if (visual == null || placeholderRenderers == null) return;
            for (int i = 0; i < placeholderRenderers.Length; i++)
                if (IsLegacyPlaceholderRenderer(placeholderRenderers[i]) &&
                    !placeholderRenderers[i].transform.IsChildOf(visual.transform))
                    placeholderRenderers[i].enabled = false;
        }

        internal void SetPresentationPaused(bool paused)
        {
            // Preserve flight/vehicle state even before graph initialization.
            if (presentationPaused != paused)
            {
                presentationPaused = paused;
                motionHistoryReady = false;
                proneGroundRotation = Quaternion.identity;
                smoothedProneSupportDrop = 0f;
                // World-space shoe locks cannot survive a vehicle/flight hand-off.
                leftUprightPlantLocked = false;
                rightUprightPlantLocked = false;
                leftLowPlantLocked = false;
                rightLowPlantLocked = false;
                relaxedIdleAnchorSettleSeconds = 0f;
                relaxedIdleExtensionWeight = 0f;
                relaxedIdleBalanceApplied = false;
                if (graphReady)
                {
                    if (paused) graph.Stop();
                    else graph.Play();
                }
            }
            // Only the imported child model is toggled; never disable the
            // walking motor or the saved player physics/camera hierarchy.
            if (visual != null && visual.activeSelf == paused)
                visual.SetActive(!paused);
            if (!paused) HideLegacyPlaceholders();
        }

        // These weights describe the pose already sampled by the GameTime
        // graph. The blend targets written at the end of LateUpdate are for
        // the NEXT frame. Using stance intent here snaps the feet and hem
        // back to a standing solution one frame before the pelvis moves.
        internal float SampledProne { get; private set; }
        internal float SampledCrouch { get; private set; }
#if UNITY_EDITOR
        public Vector3 EditorGazeDirection => heroFace != null ? heroFace.GazeForward : Vector3.zero;
#endif

        // A low reaching hand should not jack up the entire pelvis. Keep
        // the authored stroke except during transfer of body weight.
        // Armed hands belong to the weapon pass and are never driven here.
        private void SupportFreeArm(Transform arm, Transform elbow, Transform hand,
            Transform middle, Vector3 point, Vector3 normal, float flat, float brace)
        {
            if (arm == null || elbow == null || hand == null) return;
            // A reaching hand can be almost a metre ahead of the body
            // contact. Allow twice the local seam rise for the arms only.
            const float reachRise = .17f;
            float floorRise = Mathf.Max(actions.ProneSurfaceRise(hand.position, reachRise),
                actions.ProneSurfaceRise(elbow.position, reachRise));
            point += normal * floorRise;
            float wrist = Vector3.Dot(hand.position - point, normal);
            float forearm = Vector3.Dot(elbow.position - point, normal);
            const float elbowClearance = .080f;
            if (wrist >= .058f && forearm >= elbowClearance && brace <= .001f) return;
            Vector3 target = hand.position + normal * (Mathf.Max(0f, .064f - wrist) * flat);
            if (brace > .001f)
            {
                // Catch the descent and push up just below the shoulder.
                // The two-bone reach naturally releases the palm when the
                // shoulder is too high for a straight arm to touch.
                Vector3 reach = Vector3.ProjectOnPlane(hand.position - arm.position, normal);
                float height = Vector3.Dot(arm.position - point, normal);
                Vector3 palm = arm.position + Vector3.ClampMagnitude(reach, .115f) +
                    normal * (.066f - height);
                target = Vector3.Lerp(target, palm, brace);
            }
            float gap = Vector3.Dot(target - point, normal);
            if (gap < .062f) target += normal * (.062f - gap);
            float minimum = elbow.position.y + (elbowClearance - forearm) / normal.y;
            Vector3 pole = Vector3.ProjectOnPlane(elbow.position - arm.position, normal);
            PlantLegToTarget(arm, elbow, hand, target, pole, 1f, minimum, .65f * brace,
                jointPlaneNormal: normal, jointPlaneDistance: Vector3.Dot(point, normal) + elbowClearance);
            if (middle != null && brace > .001f)
            {
                Vector3 fingers = middle.position - hand.position;
                Vector3 level = Vector3.ProjectOnPlane(fingers, normal);
                if (level.sqrMagnitude > .0001f)
                    hand.rotation = Quaternion.Slerp(Quaternion.identity,
                        Quaternion.FromToRotation(fingers, level), brace) * hand.rotation;
            }
        }

        private static float HeroLegExtension(float prone) =>
            Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.02f, .82f, prone));

        private void SupportHeroStance(Vector3 surface, Vector3 normal, float crouch, float prone)
        {
            float squat = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.18f, .88f, crouch));
            float flat = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.58f, .96f, prone));
            // Leave enough room below the seat for the thighs to rotate
            // through kneeling, then transfer weight onto the chest and hips.
            float hip = Vector3.Dot(locomotionHipsBone.position - surface, normal);
            float room = transform.TransformPoint(controller.center +
                Vector3.up * (.5f * controller.height)).y - .105f - proneHeadBone.position.y;
            float raise = Mathf.Min(Mathf.Max(0f, room), Mathf.Max(0f, .625f - hip) * squat);
            float transfer = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.05f, .38f, prone)) *
                (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.5f, .9f, prone)));
            raise = Mathf.Max(raise, Mathf.Min(Mathf.Max(0f, room),
                Mathf.Max(0f, .615f - hip) * transfer));
            // A tilted pelvis puts the uphill thigh lower than the central
            // hip. Measure both hip sockets before the legs take weight.
            float socket = Mathf.Min(Vector3.Dot(leftThigh.position - surface, normal),
                Vector3.Dot(rightThigh.position - surface, normal));
            // Kneel before lying flat. With the boot behind the hip and
            // the pelvis already low, an IK solver can only turn the knee
            // sideways to fit both segments above the bank. Reserve the
            // height of the thigh as the lower leg passes under the body.
            float extension = HeroLegExtension(prone);
            if (extension > .001f && extension < .999f)
            {
                float thigh = Vector3.Distance(leftThigh.position, leftShin.position);
                float kneel = 4f * extension * (1f - extension);
                float knee = .112f + thigh * kneel * (1f + .42f * (1f - kneel));
                raise = Mathf.Max(raise, knee - socket);
            }
            float hipSupport = Mathf.Max(.165f - hip, .112f - socket);
            // On a crest the centre plane can be below just one hip
            // socket. Use the same terrain as the knees before solving
            // the legs, and leave room for the fitted trouser seam.
            if (flat > .001f)
            {
                Vector3 left = leftThigh.position, right = rightThigh.position;
                hipSupport = Mathf.Max(hipSupport, .174f + actions.ProneSurfaceRise(locomotionHipsBone.position) - hip);
                hipSupport = Mathf.Max(hipSupport, .122f + actions.ProneSurfaceRise(left) -
                    Vector3.Dot(left - surface, normal));
                hipSupport = Mathf.Max(hipSupport, .122f + actions.ProneSurfaceRise(right) -
                    Vector3.Dot(right - surface, normal));
            }
            if (flat > .001f && proneChestBone != null)
            {
                Vector3 chest = proneChestBone.position;
                Vector3 head = proneHeadBone.position;
                hipSupport = Mathf.Max(hipSupport, .148f + actions.ProneSurfaceRise(chest) -
                    Vector3.Dot(chest - surface, normal));
                hipSupport = Mathf.Max(hipSupport, .185f + actions.ProneSurfaceRise(head) -
                    Vector3.Dot(head - surface, normal));
            }
            raise = Mathf.Max(raise, Mathf.Clamp(hipSupport, 0f, .135f) * flat);
            if (raise > .0001f) visual.transform.position += normal * raise;
        }

        // Solve in the sagittal plane of EACH leg. A world-up bend pole
        // when lying flat folds the knees backwards. Rotate the pole with
        // the hip-to-ankle line, then open it outwards for a crawl stroke.
        private void PlantHeroLeg(Transform thigh, Transform shin, Transform foot,
            HeroBootSole sole, float sign, Vector3 normal, float prone, float weight)
        {
            Vector3 forward = Vector3.ProjectOnPlane(transform.forward, normal).normalized;
            Vector3 side = Vector3.Cross(normal, forward);
            Vector3 hip = thigh.position;
            float upper = Vector3.Distance(hip, shin.position);
            float lower = Vector3.Distance(shin.position, foot.position);
            float span = upper + lower;
            // Keep the feet behind a low pelvis until it has lifted far
            // enough to bring the knees underneath when rising to a squat.
            float extension = HeroLegExtension(prone);
            float animated = Vector3.Dot(foot.position - hip, forward);
            float step = lastBaseWeights[6];
            float tuck = lastBaseWeights[11] * Mathf.InverseLerp(.05f, .41f, span + animated);
            // ALS's looping crouch clip has a discontinuous ankle at
            // its seam. Travel 0.70 m during the planted half of a 1.40 m
            // cycle. Only the returning foot clears the ground.
            float phase = Mathf.Repeat(crouchPhase + (sign < 0f ? 0f : .5f), 1f);
            float recovery = Mathf.Clamp01(phase * 2f - 1f);
            float travel = phase < .5f ? .45f - 1.40f * phase :
                Mathf.SmoothStep(-.25f, .45f, recovery);
            float stride = Mathf.Lerp(.14f + sign * .038f, travel, step);
            float lateral = Mathf.Lerp(.087f - .039f * step, .068f + .02f * tuck, extension);
            // The endpoint is just short of full extension at rest. At
            // mid-stroke only the recovering knee comes out to the side.
            float behind = span - .009f - .077f * tuck;
            Vector3 offset = forward * Mathf.Lerp(stride, -behind, extension) + side * (sign * lateral);
            Vector3 goal = hip + offset;
            Vector3 probe = Vector3.Lerp(foot.position, goal, weight);
            float ground = SupportedAnkleY(foot, 0f, out Vector3 up, probe);
            if (float.IsNaN(ground) || up.y < .4f) return;
            probe.y = ground;

            // Construct a frame from the tailored sole's actual axes, not
            // from the FBX foot's local rotation. Roll over the toe during
            // descent and leave the instep resting on the floor in prone.
            var pose = new WorldBootSole(foot, sole);
            Vector3 bootForward = pose.lengthAxis.normalized;
            Vector3 bootUp = Vector3.Cross(bootForward, pose.widthAxis);
            Quaternion source = Quaternion.LookRotation(bootForward, bootUp);
            float pitch = extension * (136f - 19f * tuck);
            Quaternion orientation = Quaternion.LookRotation(Vector3.ProjectOnPlane(forward, up), up) *
                Quaternion.Euler(pitch, sign * Mathf.Lerp(12f, 21f, extension), 0f);
            Quaternion rotation = Quaternion.Slerp(pose.rotation,
                orientation * Quaternion.Inverse(source) * pose.rotation, weight);
            float ankle = HeroSoleSupportY(pose, probe, ground, 0f, up, rotation);
            // Once the boot rolls beyond vertical, the raised seam and
            // the next two toe rings (BuildBoot) can lead the outsole.
            // Project their forward and vertical extents onto the support.
            Quaternion delta = rotation * Quaternion.Inverse(pose.rotation);
            float down = -Vector3.Dot(delta * bootForward, up);
            float vertical = Vector3.Dot(delta * bootUp.normalized, up);
            float seam = .201f * down + .091f * vertical;
            float toe = Mathf.Max(.194f * down + .052f * vertical, .168f * down + .015f * vertical);
            ankle = Mathf.Max(ankle, ground + (Mathf.Max(seam, toe) + .004f) / up.y);
            ankle += BootEdgeRise(pose, delta, probe, up) / up.y;
            float swing = Mathf.Sin(Mathf.PI * recovery);
            float lift = .068f * swing * swing * step * (1f - extension);
            probe.y = goal.y = ankle + lift;
            Vector3 line = (probe - hip).normalized;
            Vector3 pole = Vector3.Cross(line, side) +
                side * sign * Mathf.Lerp(.15f, .42f + tuck * 1.6f, extension);
            Vector3 floorPoint = new Vector3(probe.x, ground, probe.z);
            if (SampledCrouch > .02f && Wardrobe != null)
                Wardrobe.SetStepSupport(sign < 0f, floorPoint, up, bootTile);
            // A bent lower leg presents the thicker front of the trouser
            // knee to the ground as the shin rotates into prone.
            float kneePad = .084f + .012f * extension;
            float kneeFloor = ground + kneePad;
            float kneeRise = 0f;
            if (extension > .01f)
            {
                // Anchor the knee guard at the knee, not the boot. An uphill
                // foot can be a full shin-length away from the knee sample.
                Vector3 middle = Vector3.Lerp(hip, probe, upper / span);
                kneeRise = bootTile.Rise(middle, floorPoint, up);
                kneeFloor = middle.y + (kneePad - Vector3.Dot(middle - floorPoint, normal)) / normal.y;
            }
            PlantLegToTarget(thigh, shin, foot, goal, pole, weight,
                kneeFloor, 1f, supportNormal: up, enforceFootSupport: true,
                minimumFootSupportDistance: Vector3.Dot(probe, up),
                jointPlaneNormal: up, jointPlaneDistance: Vector3.Dot(floorPoint, up) + kneePad + kneeRise);
            foot.rotation = rotation;
        }

        private static float TravelWarp(float travelForward, float travelSide, float sampledDirection)
        {
            // The feet in a backwards clip push in the opposite direction.
            // Use the phase actually sampled by this graph, before advancing
            // the clock for the next frame. A rear-right step needs the hips
            // to point left, while a normal right strafe still points right.
            float travelAngle = Mathf.Atan2(travelSide * sampledDirection,
                travelForward * sampledDirection) * Mathf.Rad2Deg;
            float absTravelAngle = Mathf.Abs(travelAngle);
            float backwardFade = 1f - Mathf.SmoothStep(0f, 1f,
                Mathf.InverseLerp(110f, 170f, absTravelAngle));
            return Mathf.Clamp(travelAngle * 0.50f, -44f, 44f) * backwardFade;
        }

        // Project the fitted sole centres, including the toe offset, onto
        // the floor. The runway keeps both shadows under a rotating hero.
        internal bool TryGetLobbyFootprints(out Vector3 left, out Vector3 right)
        {
            left = right = default;
            if (!IsLobbyPreview || !leftHeroSole.valid || !rightHeroSole.valid ||
                leftFootBone == null || rightFootBone == null) return false;
            left = leftFootBone.TransformPoint(leftHeroSole.centre);
            right = rightFootBone.TransformPoint(rightHeroSole.centre);
            left.y = right.y = transform.position.y;
            return true;
        }

        private void LateUpdate()
        {
            if (presentationPaused || visual == null || controller == null) return;
            if (IsLobbyPreview)
            {
                if (!graphReady) return;
                LoopPlayable(idlePlayable, idleClip, Time.unscaledTimeAsDouble / idleClip.length);
                if (tacticalSoldierLoaded)
                {
                    PolishUnarmedPosture(0f, 1f, 0f, 0f);
                    // Anchor the lower boot at the runway plane. An inactive
                    // CharacterController never reports a grounded state.
                    float sole = leftHeroSole.valid && rightHeroSole.valid ?
                        Mathf.Min(leftFootBone.TransformPoint(leftHeroSole.centre).y,
                            rightFootBone.TransformPoint(rightHeroSole.centre).y) :
                        Mathf.Min(leftFootBone.position.y, rightFootBone.position.y) -
                            TacticalUprightAnkleClearanceMetres;
                    visual.transform.position += Vector3.up * (transform.position.y - sole);
                }
                return;
            }
            // Missing optional components are retried at most once per second,
            // instead of issuing native GetComponent calls at 60/120 Hz.
            if ((actions == null || aerialDrop == null ||
                 (weaponInventory == null && actions != null && actions.IsArmed)) &&
                Time.unscaledTime >= nextOptionalComponentRefresh)
            {
                nextOptionalComponentRefresh = Time.unscaledTime + 1f;
                if (actions == null) actions = GetComponent<AarisBattleActions>();
                if (aerialDrop == null) aerialDrop = GetComponent<AarisOfflineDrop>();
                if (weaponInventory == null && actions != null && actions.IsArmed)
                    weaponInventory = GetComponent<AarisWeaponInventory>();
            }

            float dt = Mathf.Min(Time.deltaTime, 0.15f);
            float alpha = 1f - Mathf.Exp(-dt / Mathf.Max(0.04f, blendResponseSeconds));
            bool crouching = actions != null &&
                actions.Stance == AarisBattleActions.PlayerStance.Crouching;
            bool prone = actions != null &&
                actions.Stance == AarisBattleActions.PlayerStance.Prone;
            // The collision capsule responds immediately for safety, while
            // the rendered body changes stance on human-scale timing. A prone
            // body needs appreciably longer than a crouch so lying down/getting
            // up reads as weight transfer instead of an 85 ms pose morph.
            // Exponential time constants preserve the same feel from 10-120 FPS.
            // The MIT ALS-Unity InterpTo implementation drives the stance
            // mixer weights instead of a second homegrown alpha equation.
            // Blend speeds are tuned to the same existing response envelopes.
            // Feed ALS's MIT InterpTo the exact exponential per-frame
            // fraction, preserving consistent 10/30/60/120 FPS stance timing.
            // Raw deltaTime * speed otherwise makes low-FPS blends too fast.
            float priorCrouch = crouchBlend, priorProne = proneBlend;
            float crouchTau = crouching ? 0.11f : 0.16f;
            float proneTau = prone ? 0.17f : 0.24f;
            crouchBlend = ALSUnity.ALSMath.InterpTo(
                crouchBlend, crouching ? 1f : 0f,
                1f - Mathf.Exp(-dt / crouchTau), 1f);
            proneBlend = ALSUnity.ALSMath.InterpTo(
                proneBlend, prone ? 1f : 0f,
                1f - Mathf.Exp(-dt / proneTau), 1f);
            // On the fitted rig the same weight drives the boots, pelvis
            // and coat. The exponential drove both legs through kneeling
            // in just two frames. Traverse the clip at a bounded rate and
            // preserve the source posture through interrupted transitions.
            bool fittedStances = tacticalSoldierLoaded && cc0CrawlLoaded && alsCrouchLoaded &&
                leftHeroSole.valid && rightHeroSole.valid;
            // While walking, an exponential first sample can transfer a
            // quarter of the weight to a bent leg before the other foot lands.
            if (fittedStances && crouching && priorProne <= 0f)
                crouchBlend = Mathf.Min(crouchBlend, priorCrouch + dt * 4f);
            if (fittedStances && (prone || priorProne > 0f))
            {
                proneBlend = Mathf.MoveTowards(priorProne, prone ? 1f : 0f, dt / .48f);
                float upright = 1f - proneBlend;
                if (prone)
                    crouchBlend = upright * Mathf.Clamp01(priorCrouch / Mathf.Max(.0001f, 1f - priorProne));
                else if (crouching)
                    crouchBlend = Mathf.Min(upright, crouchBlend);
            }

            bool authoredProne = proneClip != null && crawlClip != null;
            Vector3 velocity = controller.velocity;
            // Share the existing 130 ms terrain-contact grace between foot
            // timing and balance. A one-frame stair seam is not a jump and
            // must not abruptly drop strafe/turn lean. A real takeoff bypasses
            // the grace immediately through the motor's takeoff timestamp.
            bool groundedNow = controller.isGrounded;
            float now = Time.unscaledTime;
            if (groundedNow) lastReliableGroundContact = now;
            float jumpAge = playerMotor != null ? now - playerMotor.LastJumpStartedTime : 10f;
            bool deliberateJump = jumpAge >= 0f && jumpAge < 0.65f;
            bool visuallyAirborne = !groundedNow &&
                (deliberateJump || now - lastReliableGroundContact > 0.13f);
            // A crouch-to-jump action stands the capsule instantly, but its
            // old animation blends linger. Release that pose during takeoff
            // to avoid crouched limbs mixing with the airborne jump cycle.
            float takeoffStanceSuppression = deliberateJump &&
                actions != null &&
                actions.Stance == AarisBattleActions.PlayerStance.Standing
                ? Mathf.Clamp01(jumpAge / 0.12f) : 0f;
            float effectiveCrouchBlend = crouchBlend * (1f - takeoffStanceSuppression);
            float effectiveProneBlend = proneBlend * (1f - takeoffStanceSuppression);
            float planar = new Vector2(velocity.x, velocity.z).magnitude;
            float leaning = Mathf.InverseLerp(3.4f, fullRunSpeed, planar) *
                sprintForwardLeanDegrees * (primaryLoaded ? 0.8f : 1f) * (1f - proneBlend);
            // The upper body shifts its centre of mass into lateral strafes.
            // This is visual-only; weapon aim and the physical capsule keep
            // their authoritative yaw and position. Fade it out while prone
            // or airborne so the body never rolls through nearby cover.
            float strafeSpeed = Vector3.Dot(velocity, transform.right);
            float bankTarget = !visuallyAirborne
                ? -Mathf.Clamp(strafeSpeed / Mathf.Max(1f, fullRunSpeed), -1f, 1f) *
                    strafeBankDegrees * (1f - proneBlend)
                : 0f;
            smoothedStrafeBank = Mathf.Lerp(smoothedStrafeBank, bankTarget, alpha);

            // A speed-only lean cannot convey the weight transfer at takeoff,
            // braking or while changing direction. Sample real capsule motion,
            // never joystick intention: rejected wall movement cannot fake a lean.
            // Initialise the history first so scene spawn/teleport has no yaw spike.
            Vector3 planarVelocity = new Vector3(velocity.x, 0f, velocity.z);
            // Teleport, respawn and vehicle hand-off are NOT acceleration or a
            // human-scale pivot. Reset the sampled gait balance before drawing;
            // a normal 4.8 m/s frame (even at 10 FPS) is far below two metres.
            Vector3 motorPosition = transform.position;
            Vector3 frameTravel = motorPosition - lastMotorPosition;
            bool movementDiscontinuity = !controller.enabled ||
                (motionHistoryReady && frameTravel.sqrMagnitude > 4f);
            // Sample actual capsule displacement BEFORE updating motion history.
            // A long Android frame may exceed the capped blend delta, but the
            // feet still have to cover the entire collision-resolved distance.
            // Teleports/vehicle handoffs must never wind the gait forward.
            float resolvedGroundTravelMetres = motionHistoryReady && !movementDiscontinuity
                ? Mathf.Sqrt(frameTravel.x * frameTravel.x + frameTravel.z * frameTravel.z)
                : 0f;
            if (movementDiscontinuity)
            {
                motionHistoryReady = false;
                relaxedIdleAnchorSettleSeconds = 0f;
                relaxedIdleExtensionWeight = 0f;
                leftUprightPlantLocked = false;
                rightUprightPlantLocked = false;
                leftLowPlantLocked = false;
                rightLowPlantLocked = false;
                smoothedAccelerationPitch = 0f;
                smoothedTurnBank = 0f;
                smoothedOrientationWarpYaw = 0f;
                gaitDirection = 1f;
                // A respawn or vehicle hand-off must also drop the previous
                // lateral strafe lean. Otherwise the new stationary pose can
                // remain banked for several frames despite zero local motion.
                smoothedStrafeBank = 0f;
                proneGroundRotation = Quaternion.identity;
                smoothedProneSupportDrop = 0f;
                crawlMotion = lowAimPitch = 0f;
            }
            float currentYaw = transform.eulerAngles.y;
            float forwardAcceleration = 0f;
            float yawRate = 0f;
            // dt is deliberately capped for stable visual blend smoothing,
            // but acceleration and yaw samples require the REAL frame interval.
            float motionDt = Time.deltaTime;
            if (motionHistoryReady && motionDt > 0.0001f)
            {
                forwardAcceleration = Vector3.Dot(
                    (planarVelocity - lastPlanarVelocity) / motionDt, transform.forward);
                yawRate = Mathf.DeltaAngle(lastFacingYaw, currentYaw) / motionDt;
            }
            motionHistoryReady = controller.enabled;
            lastPlanarVelocity = planarVelocity;
            lastFacingYaw = currentYaw;
            lastMotorPosition = motorPosition;
            // Suppress standing balance corrections while crouched, prone or
            // airborne: these poses already have authored limb/body alignment.
            float standingShare = !visuallyAirborne
                ? 1f - Mathf.Clamp01(crouchBlend + proneBlend) : 0f;
            float accelerationPitchTarget =
                Mathf.Clamp(forwardAcceleration / 13f, -1f, 1f) *
                2.2f * standingShare;
            float turnBankTarget =
                -Mathf.Clamp(yawRate / 240f, -1f, 1f) * 2.5f *
                Mathf.InverseLerp(0.8f, 3.4f, planar) * standingShare;
            smoothedAccelerationPitch = Mathf.Lerp(smoothedAccelerationPitch,
                accelerationPitchTarget, 1f - Mathf.Exp(-dt / 0.10f));
            smoothedTurnBank = Mathf.Lerp(smoothedTurnBank,
                turnBankTarget, 1f - Mathf.Exp(-dt / 0.13f));

            // Orientation warping fills the largest remaining gap of a
            // forward-only locomotion set: sideways combat movement. Bend the
            // lower body toward the ACTUAL capsule velocity, not stick intent.
            // Backpedal keeps the existing reversed gait instead of twisting
            // the pelvis nearly 180 degrees. Sprint is already forward-only.
            float orientationWarpTarget = 0f;
            if (standingShare > 0.001f && planar > 0.15f)
            {
                float travelForward = Vector3.Dot(planarVelocity, transform.forward);
                float travelSide = Vector3.Dot(planarVelocity, transform.right);
                orientationWarpTarget = TravelWarp(travelForward, travelSide, gaitDirection) * standingShare;
            }
            smoothedOrientationWarpYaw = Mathf.Lerp(
                smoothedOrientationWarpYaw, orientationWarpTarget,
                1f - Mathf.Exp(-dt / 0.085f));
            // Standing/crouch retain their upright root and analytic foot IK.
            // An authored prone body follows the SAME bounded support plane
            // that admitted its head/feet footprint, with no additional ray.
            Quaternion groundTarget = !visuallyAirborne && authoredProne &&
                actions != null && (aerialDrop == null || aerialDrop.HasLanded)
                ? Quaternion.Slerp(Quaternion.identity,
                    Quaternion.FromToRotation(Vector3.up, actions.ProneGroundNormal),
                    Mathf.Clamp01(effectiveProneBlend))
                : Quaternion.identity;
            proneGroundRotation = Quaternion.Slerp(proneGroundRotation,
                groundTarget, 1f - Mathf.Exp(-dt / 0.12f));
            Quaternion localGroundRotation = Quaternion.Inverse(transform.rotation) *
                proneGroundRotation * transform.rotation;
            Quaternion desiredRotation = localGroundRotation * restingLocalRotation;
            // Visual-only skydiving pose; never tilt the physical CharacterController.
            // Choose the final rotation before touching the hierarchy: the
            // aerial override previously caused two native Transform writes.
            if (aerialDrop != null && !aerialDrop.HasLanded)
            {
                float aerialPitch = aerialDrop.IsFreefall ? 64f :
                    aerialDrop.IsUnderCanopy ? 6f : 0f;
                desiredRotation = restingLocalRotation *
                    Quaternion.Euler(aerialPitch, 0f, 0f);
            }
            Transform visualRoot = visual.transform;
            // An unchanged standing or idle pose should not dirty the
            // character hierarchy on every mobile render frame.
            if (visualRoot.localRotation != desiredRotation)
                visualRoot.localRotation = desiredRotation;

            float landingAge = playerMotor != null
                ? Time.unscaledTime - playerMotor.LastLandingTime
                : 10f;
            // Smaller steps compress less than a hard landing. Keep the visual
            // offset under 7 cm, without extra physics queries or allocations.
            float landingImpact = playerMotor != null ? playerMotor.LastLandingImpactSpeed : 0f;
            float impactBlend = Mathf.Clamp01((landingImpact - 1f) / 9f);
            float landingDip = landingAge >= 0f && landingAge <= 0.2f
                ? Mathf.Sin(Mathf.PI * landingAge / 0.2f) * landingCompressionMetres *
                    Mathf.Lerp(0.55f, 1.15f, impactBlend)
                : 0f;
            // Real 6000.3.26f1 PlayMode measurement: standing soldier shoes
            // floated 0.75m while capsule bottom was only 0.035m above the
            // terrain. The static import fit cannot calibrate animated poses.
            // The normalized tactical rig fits once during Humanoid setup.
            // A native four-frame get-up capture found the lower shoe
            // 0.41/0.66/0.70m above terrain while the prone weight decayed.
            // The one-foot whole-rig ground recovery was disabled until BOTH
            // stance weights fell below 0.01; its upright foot IK deliberately
            // ignores a shoe this far from the floor. Let the existing sampled
            // coarse ground correction hand off to the upright rig while the
            // player is actually standing up, rather than waiting for the
            // residual prone blend to vanish. It reuses the same one raycast,
            // retains the existing small per-frame offset cap and does not
            // alter the CharacterController, jump or grounded authority.
            bool returningFromProne = !prone && !crouching &&
                effectiveCrouchBlend < 0.05f &&
                effectiveProneBlend > 0.02f &&
                effectiveProneBlend < 0.70f;
            bool uprightGroundedSoldier = CalibratedSoldierLoaded && graphReady &&
                groundedNow && !visuallyAirborne &&
                (aerialDrop == null || aerialDrop.HasLanded) &&
                actions != null &&
                actions.Stance == AarisBattleActions.PlayerStance.Standing &&
                ((effectiveCrouchBlend < 0.01f &&
                  effectiveProneBlend < 0.01f) || returningFromProne);
            // Bone-span scale calibration still waits for a true idle pose.
            // Vertical shoe grounding below is safe while moving because it
            // samples the lower (stance) foot against the actual world floor.
            bool stableSoldier = uprightGroundedSoldier && planar < 0.15f;
            if (!tacticalSoldierLoaded && !groundedRigCalibrated && stableSoldier && bodySkin != null &&
                proneHeadBone != null && leftFootBone != null &&
                rightFootBone != null)
            {
                // A SkinnedMeshRenderer.bounds AABB can include unused
                // animation extremes (native prone bounds even crossed the
                // ground by 0.6m). Calibrate against measured HEAD/ANKLES,
                // not an inaccurate mesh AABB or unanimated T-pose bounds.
                float boneSpan = proneHeadBone.position.y -
                    Mathf.Min(leftFootBone.position.y, rightFootBone.position.y);
                if (boneSpan > 0.80f && boneSpan < 2.50f)
                {
                    // 1.78m humanoid includes footwear/helmet; the head-to-
                    // ankle bone span should be slightly shorter (1.64m).
                    float scaleFactor = Mathf.Clamp(
                        (TargetHeightMetres - 0.14f) / boneSpan, 0.85f, 1.5f);
                    if (Mathf.Abs(scaleFactor - 1f) > 0.025f)
                        visualRoot.localScale *= scaleFactor;
                    groundedRigCalibrated = true;
                }
            }
            // The imported crouch clip leaves the head above the short collision
            // capsule. Replant the knees after lowering this visual-only rig.
            // Missing prone clips must not activate the old 80-degree root-tilt
            // illusion; use a lowered crouch until the actual FBX imports work.
            float crouchRigWeight = authoredProne
                ? effectiveCrouchBlend * (1f - effectiveProneBlend)
                : Mathf.Clamp01(effectiveCrouchBlend + effectiveProneBlend);
            // Legacy clips needed a large visual root drop because their
            // retargeted crouch stayed too tall. The natural mocap is already
            // physically crouched; applying that legacy drop would bury the
            // hips. Capsule headroom + real foot support remain authoritative.
            float crouchLowering = cc0CrouchLoaded || naturalMocapLoaded ||
                alsCrouchLoaded || communityStanceClipsLoaded ? 0f :
                (realisticSoldierLoaded ? RealisticSoldierCrouchRigLowering :
                    CrouchRigLowering) * crouchRigWeight;
            // Source crawling hips/ankles float above the floor by about 22 cm.
            // Imported Humanoid muscle poses still require THIS avatar's
            // established root-to-ground calibration. The VRChat clip has
            // no guaranteed soldier-specific foot/world origin.
            float proneLowering = primaryLoaded && !cc0CrawlLoaded &&
                proneClip != null && crawlClip != null ?
                (realisticSoldierLoaded ? RealisticSoldierProneRigLowering : ProneRigLowering) * effectiveProneBlend : 0f;
            // Preserve calibrated standing-ground offset through takeoff:
            // switching it off in the air would instantly teleport the model
            // upwards by the original ~0.75m shoe gap.
            // FBX rig-origin calibration persists through crouch and prone.
            // Fading it during low stances raised the whole imported body.
            Vector3 desiredPosition = restingLocalPosition +
                new Vector3(0f, -landingDip - crouchLowering -
                    proneLowering + standingShoeOffset, 0f);
            // Rotate the calibrated origin around the capsule's foot, not
            // around an arbitrary FBX origin above/below the terrain.
            desiredPosition = localGroundRotation * desiredPosition;
            if (visualRoot.localPosition != desiredPosition)
                visualRoot.localPosition = desiredPosition;
            // The CC0 crawl supplies its own spine, knee and ankle motion.
            // The old VRChat correction is excluded at settled idle.
            bool cc0SettledProne = cc0CrawlLoaded && prone && graphReady &&
                groundedNow && !visuallyAirborne && planar < 0.20f &&
                effectiveProneBlend > 0.90f;
            AnkleSupportSample coarseSupport = default;
            if (uprightGroundedSoldier &&
                leftFootBone != null && rightFootBone != null)
            {
                // Coarse whole-rig recovery must not wait for an idle frame.
                // A player who runs immediately after landing can otherwise
                // keep a 20-40cm floating Humanoid forever. Use the lower
                // stance foot, sample the real Terrain/MeshCollider beneath
                // it, and only move the whole rig for a clearly global error.
                Transform stanceFoot = leftFootBone.position.y <= rightFootBone.position.y
                    ? leftFootBone : rightFootBone;
                float supportY = SupportedAnkleY(stanceFoot,
                    UprightAnkleClearance(planar), out Vector3 supportNormal);
                coarseSupport = new AnkleSupportSample
                {
                    foot = stanceFoot, footPosition = stanceFoot.position,
                    height = supportY, normal = supportNormal, tile = bootTile
                };
                var stancePose = float.IsNaN(supportY) ? default : ReadSole(stanceFoot);
                float soleSupportY = HeroSoleSupportY(stancePose,
                    stanceFoot.position, supportY, UprightAnkleClearance(planar),
                    supportNormal, stancePose.rotation);
                float stanceGap = stanceFoot.position.y - soleSupportY;
                if (!float.IsNaN(stanceGap) && Mathf.Abs(stanceGap) > 0.07f)
                {
                    float error = -stanceGap;
                    float adjustment = Mathf.Clamp(error, -0.35f, 0.18f) *
                        Mathf.Clamp01(dt * 14f);
                    float corrected = Mathf.Clamp(
                        standingShoeOffset + adjustment, -1.4f, 0.30f);
                    if (Mathf.Abs(corrected - standingShoeOffset) > 0.00025f)
                    {
                        visualRoot.localPosition += Vector3.up *
                            (corrected - standingShoeOffset);
                        standingShoeOffset = corrected;
                    }
                }
                // Reach the floor with a flexed supporting leg, especially
                // at heel strike. The pelvis offset is local to this sample.
                // Preserve the flight between contacts when running.
                if (naturalMocapLoaded && leftHeroSole.valid && rightHeroSole.valid &&
                    leftThigh != null && leftShin != null && rightThigh != null && rightShin != null &&
                    !returningFromProne && Mathf.Abs(stanceGap) < .16f)
                {
                    bool left = stanceFoot == leftFootBone;
                    Transform thigh = left ? leftThigh : rightThigh;
                    Transform shin = left ? leftShin : rightShin;
                    float walk = lastBaseWeights[1];
                    float run = lastBaseWeights[2] + lastBaseWeights[9];
                    float load = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.01f, .085f, stanceGap));
                    float support = Mathf.Clamp01(lastBaseWeights[0] + walk + run * load);
                    Vector3 goal = stanceFoot.position;
                    // At walking speed the support pass levels the sole.
                    // Allow for that roll before measuring the leg's reach.
                    float flatAnkle = supportY - UprightAnkleClearance(planar) + .11f / supportNormal.y;
                    goal.y = Mathf.Lerp(soleSupportY, flatAnkle, walk);
                    float reach = RelaxedLegReach(thigh, shin, stanceFoot);
                    float margin = RelaxedLegPelvisRise(thigh.position - goal, reach);
                    if (float.IsFinite(margin) && support > .001f)
                    {
                        float flex = .013f * walk + .029f * run;
                        float down = Mathf.Clamp(flex - margin, 0f, .115f) * support;
                        visualRoot.position -= Vector3.up * down;
                        coarseSupport.footPosition = stanceFoot.position;
                    }
                }
            }
            // Match the stance headroom to the physical 1.14m/0.62m
            // capsule after any retargeting scale adjustment. Never move
            // collisions/camera; the skeleton and its IK are visual-only.
            float lowPose = Mathf.Clamp01(effectiveCrouchBlend + effectiveProneBlend);
            if (!cc0SettledProne && !visuallyAirborne && graphReady &&
                lowPose > 0.01f && proneHeadBone != null)
            {
                float capsuleTop = transform.TransformPoint(controller.center +
                    Vector3.up * controller.height * 0.5f).y;
                if (actions != null)
                    capsuleTop += actions.ProneGroundHeightOffset(proneHeadBone.position) *
                        effectiveProneBlend;
                float headInset = Mathf.Lerp(0.10f, 0.20f,
                    Mathf.Clamp01(effectiveProneBlend));
                float excess = proneHeadBone.position.y -
                    (capsuleTop - headInset);
                if (excess > 0.005f)
                {
                    float headroomDrop = Mathf.Min(excess, 1.00f) * lowPose;
                    // The physical capsule shrinks immediately but the
                    // imported prone FBX blends over several real frames.
                    // Forcing the partially-upright skeleton under its final
                    // 0.62m ceiling previously buried both shoes by ~0.8m
                    // during the first crouch-to-prone frame. During that
                    // brief blend, ground clearance wins over forced visual
                    // headroom: the final settled pose retains the existing
                    // full headroom correction and collision authority.
                    if (groundedNow && effectiveProneBlend > 0.03f &&
                        effectiveProneBlend < 0.96f &&
                        leftFootBone != null && rightFootBone != null)
                    {
                        float capsuleFloor = transform.TransformPoint(
                            controller.center - Vector3.up *
                            (controller.height * 0.5f)).y;
                        float lowestShoeY = Mathf.Min(
                            leftFootBone.position.y, rightFootBone.position.y);
                        float safeDown = Mathf.Max(0f,
                            lowestShoeY - (capsuleFloor + 0.02f));
                        headroomDrop = Mathf.Min(headroomDrop, safeDown);
                    }
                    visualRoot.localPosition += Vector3.down * headroomDrop;
                }
            }
            // Prone may satisfy headroom yet sink its pelvis below the floor.
            // Use the authoritative capsule bottom as a conservative visual
            // support proxy. Limit lift by helmet headroom and replant shoes
            // using the existing low-stance IK; no extra physics queries.
            if (!visuallyAirborne && graphReady && groundedNow &&
                effectiveProneBlend > 0.02f &&
                locomotionHipsBone != null && proneHeadBone != null)
            {
                float capsuleFloor = transform.TransformPoint(controller.center -
                    Vector3.up * (controller.height * 0.5f)).y;
                float capsuleCeiling = transform.TransformPoint(controller.center +
                    Vector3.up * (controller.height * 0.5f)).y;
                if (actions != null)
                {
                    capsuleFloor += actions.ProneGroundHeightOffset(locomotionHipsBone.position) *
                        effectiveProneBlend;
                    capsuleCeiling += actions.ProneGroundHeightOffset(proneHeadBone.position) *
                        effectiveProneBlend;
                }
                // The settled clip can sink below support after stopping
                // from a crouch. Its boot solve below only moves the legs.
                // Keep the hips above the floor while leaving enough room
                // for the final cached support-plane correction.
                float pelvisShortfall = capsuleFloor + (cc0SettledProne ? 0.10f : 0.16f) -
                    locomotionHipsBone.position.y;
                float helmetRoom = capsuleCeiling - 0.20f -
                    proneHeadBone.position.y - 0.03f;
                // The settled tactical soldier's authored prone pelvis rests
                // around 4-5 cm below real terrain even after the old 21 cm
                // lift cap. Grant up to 12 cm more only after the prone clip
                // has fully settled; the existing helmet ceiling remains an
                // independent hard upper bound. Transition frames keep their
                // original support and shoe contact, avoiding entry/exit pops.
                // This is a visual-only root correction: no extra raycasts,
                // allocations, colliders or changes to the motor.
                float settledProneLift = Mathf.SmoothStep(0f, 1f,
                    Mathf.InverseLerp(0.90f, 0.99f, effectiveProneBlend));
                float maxPelvisLift = Mathf.Lerp(0.21f, 0.33f, settledProneLift);
                float pelvisLift = Mathf.Clamp(
                    Mathf.Min(pelvisShortfall, helmetRoom), 0f, maxPelvisLift) *
                    Mathf.Clamp01(effectiveProneBlend);
                if (pelvisLift > 0.001f)
                    visualRoot.localPosition += Vector3.up * pelvisLift;
            }
            // During prone-to-stand the capsule expands ahead of the crawl
            // clip; recover ground contact without moving the collider/camera.
            // The fitted boots already have individual floor contacts.
            // Lifting their whole rig to match the lowest ankle would
            // pop the hips by up to 24 cm when the feet are downhill.
            if (!fittedStances && !visuallyAirborne && graphReady && groundedNow &&
                !prone && !crouching && effectiveProneBlend > 0.03f &&
                leftFootBone != null && rightFootBone != null)
            {
                float standingFloor = transform.TransformPoint(controller.center -
                    Vector3.up * (controller.height * 0.5f)).y;
                float lowestAnkle = Mathf.Min(leftFootBone.position.y,
                    rightFootBone.position.y);
                float lift = standingFloor + UprightAnkleClearanceMetres -
                    lowestAnkle;
                if (lift > 0.005f)
                    visualRoot.localPosition += Vector3.up *
                        Mathf.Min(lift, 0.24f) * Mathf.SmoothStep(0f, 1f,
                            Mathf.InverseLerp(0.03f, 0.35f,
                                effectiveProneBlend));
            }
            // A rotated CC0 prone pose can retain an upright rig's terrain
            // calibration and hover while its boots alone are replanted.
            // Bound only excess settled pelvis clearance against the ACTUAL
            // cached support hit, not the capsule's skin-expanded floor.
            // Hip width supplies a conservative body-thickness envelope;
            // head/chest and free hands independently limit every downwards
            // correction. The final weapon solver owns armed hand contact.
            Vector3 proneSupportPoint = Vector3.zero, proneSupportNormal = Vector3.up;
            bool hasProneBodySupport = cc0CrawlLoaded && !visuallyAirborne &&
                graphReady && groundedNow && actions != null &&
                locomotionHipsBone != null && proneHeadBone != null &&
                actions.TryGetProneSupportPlane(out proneSupportPoint, out proneSupportNormal);
            float supportDropTarget = 0f, safeSupportDrop = 0f;
            if (hasProneBodySupport)
            {
                float pelvisGap = Vector3.Dot(locomotionHipsBone.position -
                    proneSupportPoint, proneSupportNormal);
                float headGap = Vector3.Dot(proneHeadBone.position -
                    proneSupportPoint, proneSupportNormal);
                safeSupportDrop = Mathf.Max(0f, Mathf.Min(pelvisGap - 0.085f, headGap - 0.14f));
                if (proneChestBone != null)
                    safeSupportDrop = Mathf.Min(safeSupportDrop, Mathf.Max(0f,
                        Vector3.Dot(proneChestBone.position - proneSupportPoint,
                            proneSupportNormal) - 0.095f));
                if (!actions.IsArmed)
                {
                    if (proneLeftHandBone != null)
                        safeSupportDrop = Mathf.Min(safeSupportDrop, Mathf.Max(0f,
                            Vector3.Dot(proneLeftHandBone.position - proneSupportPoint,
                                proneSupportNormal) - 0.02f));
                    if (proneRightHandBone != null)
                        safeSupportDrop = Mathf.Min(safeSupportDrop, Mathf.Max(0f,
                            Vector3.Dot(proneRightHandBone.position - proneSupportPoint,
                                proneSupportNormal) - 0.02f));
                }
                if (cc0SettledProne && leftThigh != null && rightThigh != null)
                {
                    float hipWidth = Vector3.Distance(leftThigh.position, rightThigh.position);
                    float pelvisEnvelope = Mathf.Clamp(hipWidth * 0.42f, 0.13f, 0.17f);
                    float settle = Mathf.SmoothStep(0f, 1f,
                        Mathf.InverseLerp(0.90f, 0.995f, effectiveProneBlend));
                    supportDropTarget = Mathf.Min(safeSupportDrop,
                        Mathf.Clamp(pelvisGap - pelvisEnvelope, 0f, 0.16f)) * settle;
                }
            }
            // Recompute from the uncorrected animated root every frame, so
            // the correction cannot accumulate. Ease it out as stance/motion
            // resumes; the existing foot solver still runs afterwards.
            smoothedProneSupportDrop = Mathf.Lerp(smoothedProneSupportDrop,
                supportDropTarget, 1f - Mathf.Exp(-dt / 0.12f));
            float supportDrop = Mathf.Min(smoothedProneSupportDrop, safeSupportDrop) *
                Mathf.Clamp01(effectiveProneBlend);
            if (hasProneBodySupport && supportDrop > 0.0001f)
                visualRoot.position -= proneSupportNormal * supportDrop;

            // Rotate the lower-body parent before terrain planting. The
            // existing analytic leg solve then restores exact shoe contact on
            // slopes/steps, so orientation compensation cannot introduce float.
            if (!visuallyAirborne && graphReady && locomotionHipsBone != null &&
                Mathf.Abs(smoothedOrientationWarpYaw) > 0.01f)
            {
                locomotionHipsBone.rotation =
                    Quaternion.AngleAxis(smoothedOrientationWarpYaw, transform.up) *
                    locomotionHipsBone.rotation;
            }

            // Resolve each knee once when crouch and prone blend together.
            // Previously the second pass twisted an already-solved lower leg,
            // causing foot jitter and bent knees during rapid stance switching.
            // The per-frame collision queries and allocations cannot increase.
            float proneRigWeight = authoredProne ? effectiveProneBlend : 0f;
            float totalRigWeight = crouchRigWeight + proneRigWeight;
            float ankleRigWeight = !visuallyAirborne && graphReady
                ? Mathf.Clamp01(totalRigWeight) : 0f;
            float groundedRise = tacticalSoldierLoaded && groundedNow &&
                !crouching && !prone && effectiveProneBlend < .02f
                ? (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.08f, .62f, planar))) *
                  Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.025f, .12f, effectiveCrouchBlend))
                : 0f;
            // Retain shoe support through the quiet rise until the upright
            // solver regains full authority. Moving swings use native weighting.
            ankleRigWeight = Mathf.Lerp(ankleRigWeight, 1f, groundedRise * .76f);
            if (cc0SettledProne)
                ankleRigWeight = 0f; // Do not override authored CC0 knee bends.
            // Each low-stance animation has a continuous human-scale blend.
            // Do not inherit world-space foot anchors across a changing
            // crouch/prone capsule pose (including interrupted transitions).
            bool transitioningLowStance =
                (crouchRigWeight > 0.03f && crouchRigWeight < 0.96f) ||
                (proneRigWeight > 0.03f && proneRigWeight < 0.96f);
            // Exclusive early return-to-stand handoff: the last residual
            // prone frames must not leave both terrain solvers disabled.
            // The motor can briefly report !isGrounded on a stair or terrain
            // seam even though the 130ms contact grace keeps locomotion grounded.
            // Use that same visual grace here; PlantUprightContact still requires
            // a real walkable raycast hit per foot and releases locks on misses.
            // Deliberate takeoff remains gated by visuallyAirborne.
            bool useUprightContact = !visuallyAirborne && graphReady &&
                (lowPose < 0.02f ||
                    (!crouching && !prone && lowPose < 0.18f));
            SampledProne = lastBaseWeights[10] + lastBaseWeights[11];
            SampledCrouch = lastBaseWeights[5] + lastBaseWeights[6];
            float sampledLow = SampledCrouch + SampledProne;
            bool tailored = fittedStances &&
                !visuallyAirborne && graphReady && actions != null &&
                locomotionHipsBone != null &&
                leftThigh != null && leftShin != null && rightThigh != null && rightShin != null &&
                proneHeadBone != null && (aerialDrop == null || aerialDrop.HasLanded);
            // The graph still shows the walking stride on the first input
            // frame. Do not run the legacy squat solver on that stride.
            Vector3 stanceSurface = default, stanceNormal = Vector3.up;
            if (tailored) useUprightContact = sampledLow <= .02f;
            if (tailored && sampledLow > .02f)
            {
                stanceSurface = hasProneBodySupport && SampledProne > .01f ? proneSupportPoint :
                    transform.TransformPoint(controller.center - Vector3.up * (controller.height * .5f)) -
                    Vector3.up * controller.skinWidth;
                stanceNormal = hasProneBodySupport && SampledProne > .01f ? proneSupportNormal : Vector3.up;
                SupportHeroStance(stanceSurface, stanceNormal, SampledCrouch, SampledProne);
                float weight = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.02f, .68f, sampledLow));
                PlantHeroLeg(leftThigh, leftShin, leftFootBone, leftHeroSole, -1f,
                    stanceNormal, SampledProne, weight);
                PlantHeroLeg(rightThigh, rightShin, rightFootBone, rightHeroSole, 1f,
                    stanceNormal, SampledProne, weight);
                leftLowPlantLocked = rightLowPlantLocked = false;
            }
            else if (!useUprightContact && ankleRigWeight > 0.005f)
            {
                float proneShare = proneRigWeight / Mathf.Max(totalRigWeight, 0.0001f);
                float lowClearance = Mathf.Lerp(PlantedAnkleMetres,
                    ProneAnkleClearanceMetres, proneShare);
                // The low poses tilt the ankle relative to the sole. Blend
                // that offset along with the stance so changing solvers is smooth.
                float clearanceBlend = Mathf.SmoothStep(0f, 1f,
                    Mathf.InverseLerp(0.17f, 0.90f, lowPose));
                float ankleClearance = Mathf.Lerp(UprightAnkleClearance(planar),
                    lowClearance, clearanceBlend);
                // Crouch knees face forward and stay above the shoe; extended
                // prone retains the authored near-ground knee plane once feet align.
                float kneeClearance = Mathf.Lerp(0.21f, 0.045f, proneShare);
                // Native 30-frame crouch-walk QA measured a 41.8cm lateral
                // knee flare with both shoes at the real 13cm ground clearance.
                // At a 21cm knee floor the exact-length bend circle contains
                // no forward, <=23cm lateral knee solution. Moving the pelvis
                // upward instead made this worse (50.4cm), so retain the
                // authored body and reduce only the MOVING CROUCH knee floor.
                // Static crouch, airborne, crawling, prone and stance
                // transitions keep their existing support/bend plane.
                float movingCrouchKneeRelax = crouching && !prone
                    ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(
                        0.20f, 0.88f, planar)) *
                      Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(
                        0.78f, 0.98f, effectiveCrouchBlend))
                    : 0f;
                kneeClearance -= 0.06f * movingCrouchKneeRelax *
                    (1f - proneShare);
                Vector3 leftFootGoal, rightFootGoal, crouchKneeForward;
                if (communityStanceClipsLoaded && !alsCrouchLoaded && proneShare < 0.05f)
                {
                    // The imported crouch pose passed native knee QA without
                    // manual stance X/Z. Prone still needs the measured
                    // anatomical foot support targets to adapt VR avatar
                    // clip coordinates to this soldier's rig and terrain.
                    leftFootGoal = leftFootBone != null
                        ? leftFootBone.position : Vector3.zero;
                    rightFootGoal = rightFootBone != null
                        ? rightFootBone.position : Vector3.zero;
                    crouchKneeForward = AnatomicalKneeForward();
                }
                else
                {
                    PlanBalancedLowStanceFeet(proneShare, lowPose,
                        Mathf.Max(crouchRigWeight, proneRigWeight), planar,
                        out leftFootGoal, out rightFootGoal,
                        out crouchKneeForward);

                    // The Quaternius crouch pair has an authored boot
                    // footprint. During settled crouch, retain that X/Z
                    // instead of forcing the legacy FBX's knee/foot stagger
                    // onto a different Humanoid clip. Ease in so interrupted
                    // stance transitions do not teleport either shoe.
                    // The existing ground sampling and two-bone IK below
                    // remain authoritative for boot height and knee reach.
                    if (cc0CrouchLoaded && crouching && !visuallyAirborne &&
                        leftFootBone != null && rightFootBone != null &&
                        leftThigh != null && rightThigh != null)
                    {
                        float clipContact = Mathf.SmoothStep(0f, 1f,
                            Mathf.InverseLerp(0.82f, 0.99f, effectiveCrouchBlend));
                        float proneFade = 1f - Mathf.SmoothStep(0f, 1f,
                            Mathf.InverseLerp(0.02f, 0.18f, proneShare));
                        float authoredFootShare = clipContact * proneFade;
                        // Keep authored crouch foot detail, but never allow
                        // a retargeted CC0 clip to pull a boot beyond the
                        // pelvis-scaled reach of the vetted stance footprint.
                        // The terrain ray and two-bone solver below still
                        // own final contact and knee bend.
                        Vector3 pelvisRight = Vector3.ProjectOnPlane(
                            rightThigh.position - leftThigh.position,
                            Vector3.up);
                        float footAllowance = Mathf.Clamp(
                            pelvisRight.magnitude * 0.28f, 0.035f, 0.11f);
                        Vector3 authoredLeftDelta = Vector3.ProjectOnPlane(
                            leftFootBone.position - leftFootGoal, Vector3.up);
                        Vector3 authoredRightDelta = Vector3.ProjectOnPlane(
                            rightFootBone.position - rightFootGoal, Vector3.up);
                        leftFootGoal += Vector3.ClampMagnitude(
                            authoredLeftDelta, footAllowance) * authoredFootShare;
                        rightFootGoal += Vector3.ClampMagnitude(
                            authoredRightDelta, footAllowance) * authoredFootShare;
                    }
                }
                // The old <0.5 binary knee pole snapped from forward to none
                // during crouch->prone. Fade the crouch hint away, then
                // introduce an upward, sagittal-plane prone bend ONLY when
                // the actual prone clip is settled and the player is still.
                // Yaw fades it out for pivots, avoiding a rigid knee twist.
                float proneKneeShare = Mathf.SmoothStep(0f, 1f,
                    Mathf.InverseLerp(0.35f, 0.85f, proneShare));
                float proneKneeSettle = Mathf.SmoothStep(0f, 1f,
                    Mathf.InverseLerp(0.78f, 0.98f, effectiveProneBlend));
                float kneeStillness = 1f - Mathf.SmoothStep(0f, 1f,
                    Mathf.InverseLerp(0.07f, 0.38f, planar));
                float kneeTurnStability = 1f - Mathf.SmoothStep(0f, 1f,
                    Mathf.InverseLerp(65f, 140f, Mathf.Abs(yawRate)));
                float quietCrouchEntry = tacticalSoldierLoaded && groundedNow &&
                    crouching && !prone && effectiveProneBlend < .02f
                    ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.14f, .50f,
                        effectiveCrouchBlend)) *
                      (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.89f, .985f,
                        effectiveCrouchBlend))) * kneeStillness * kneeTurnStability
                    : 0f;
                float crouchPoleStrength = (1f - proneKneeShare) * 0.90f;
                if (quietCrouchEntry > .001f)
                {
                    // The upright-to-crouch clip briefly rotates its hip axis
                    // behind the nearer knee. Keep the bend facing the actor
                    // and retain the original ankle targets and segment lengths.
                    crouchKneeForward = Vector3.Slerp(crouchKneeForward,
                        transform.forward, quietCrouchEntry);
                    crouchPoleStrength = Mathf.Lerp(crouchPoleStrength, 1f, quietCrouchEntry);
                    kneeClearance -= .035f * quietCrouchEntry;
                }
                // Native before/after frames showed that forcing a prone
                // pole early improved no entry-prone knee lateral offset,
                // but made return-to-standing knees up to 23cm more lateral.
                // Keep the original settled-only pole. The independent
                // symmetric foot-spread guard handles the real splay safely.
                float pronePoleStrength = proneKneeShare * proneKneeSettle *
                    kneeStillness * kneeTurnStability;
                // The previous upward prone hint formed a raised triangle
                // even when both shoes were grounded. Use the official
                // TwoBoneIK target/hint principle: crouch bends anatomically
                // forward; settled prone aims its knees toward the support
                // plane. The existing analytic knee-circle floor constraint
                // prevents penetration. Slerp avoids a zero-length hint
                // across stance crossfades. Keep moving clips unmodified.
                Vector3 kneeForward = Vector3.Slerp(
                    crouchKneeForward, Vector3.down,
                    pronePoleStrength).normalized;
                float kneePoleStrength = Mathf.Clamp01(
                    crouchPoleStrength + pronePoleStrength);
                // An early prone knee can flare sideways while its clip
                // retargets the previous crouch leg axis. Do not force an
                // early pole in both directions: PlayMode proved that harms
                // prone->standing. Constrain the knee circle only while the
                // requested stance is Prone, at very low speed, while the
                // actual prone pose enters. Fade in and out across the blend.
                Vector3 kneeSideAxis = leftThigh != null && rightThigh != null
                    ? Vector3.ProjectOnPlane(
                        rightThigh.position - leftThigh.position, Vector3.up)
                    : Vector3.zero;
                // Always normalize the imported hip-right axis before using
                // its projection in a world-metre knee offset constraint.
                // Settled low-stance movement used to skip normalization,
                // leaving the optional circle guard inactive.
                if (kneeSideAxis.sqrMagnitude > 0.02f)
                    kneeSideAxis.Normalize();
                float transitionKneeSideTurn = 0f;
                if (groundedNow && !visuallyAirborne &&
                    transitioningLowStance && authoredProne &&
                    kneeSideAxis.sqrMagnitude > 0.02f)
                {
                    // The same crossing-knee defect occurs in crouch entry
                    // and prone exit, not just during prone entry.
                    float crouchEntry = crouching
                        ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(
                            0.20f, 0.65f, effectiveCrouchBlend)) *
                          (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(
                            0.96f, 0.995f, effectiveCrouchBlend)))
                        : 0f;
                    float proneTransition = Mathf.SmoothStep(0f, 1f,
                        Mathf.InverseLerp(0.18f, 0.60f, effectiveProneBlend)) *
                        (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(
                            0.96f, 0.995f, effectiveProneBlend)));
                    // Large retargeted legs need more bend-circle rotation
                    // during the *entering* prone crossfade. Scale from the
                    // ACTUAL thigh length squared, not an FBX-specific angle;
                    // the validated shorter rig retains the original 80deg.
                    // Do not change settled prone, return-to-stand or pivots.
                    float enteringProneLongRig = prone && !crouching &&
                        effectiveProneBlend > 0.20f &&
                        effectiveProneBlend < 0.82f &&
                        leftThigh != null && leftShin != null
                        ? Mathf.SmoothStep(0f, 1f,
                            Mathf.InverseLerp(0.18f, 0.24f,
                                (leftShin.position -
                                 leftThigh.position).sqrMagnitude))
                        : 0f;
                    float transitionEnvelope =
                        Mathf.Max(crouchEntry, proneTransition) *
                        kneeStillness * kneeTurnStability;
                    transitionKneeSideTurn = 80f * transitionEnvelope;
                    transitionKneeSideTurn += 90f * enteringProneLongRig *
                        transitionEnvelope;
                }
                if (quietCrouchEntry > .001f)
                {
                    // Use the same forward basis for the lateral bound while
                    // the blended hip axis is crossing the stationary pose.
                    kneeSideAxis = Vector3.Cross(Vector3.up, crouchKneeForward).normalized;
                    transitionKneeSideTurn = Mathf.Max(
                        transitionKneeSideTurn, 110f * quietCrouchEntry);
                }
                // Native 30-frame motor QA found 0.53m crouch-walk and 0.43m
                // crawl knee excursions, although stationary low stances
                // remained aligned. The transition-only circle guard stops
                // once those authored clips fully settle. Give the existing
                // analytical solver a bounded lateral correction while the
                // grounded low-stance actor actually moves. Fade it with
                // resolved motor speed and turn stability: do not force a
                // knee pole during stance switches, airborne poses or pivots.
                // Existing ankle targets and floor-safe bend limits remain
                // authoritative. No additional raycasts or allocations.
                if (groundedNow && !visuallyAirborne && authoredProne &&
                    (crouching || prone) && kneeSideAxis.sqrMagnitude > 0.25f)
                {
                    float movingLowStance = Mathf.SmoothStep(0f, 1f,
                        Mathf.InverseLerp(0.20f, 0.88f, planar)) *
                        Mathf.Clamp01(Mathf.Max(crouchRigWeight, proneRigWeight));
                    // The same native limb-circle sample requires ~86 degrees
                    // of bend-plane travel to reach the forward, floor-safe
                    // sector. The old 75 degree per-solve cap could not reach
                    // it. Only moving crouch receives 110 degrees; settled
                    // crouch and all prone/crawl modes retain the old cap.
                    float movingCrouchPoleCap = crouching && !prone &&
                        proneShare < 0.05f ? 110f : 75f;
                    transitionKneeSideTurn = Mathf.Max(
                        transitionKneeSideTurn,
                        movingCrouchPoleCap * movingLowStance *
                        kneeTurnStability);
                }
                // Resolve X/Z BEFORE sampling Y. This keeps the one existing
                // Physics query per foot on the actual locked point, rather
                // than on a different goal across a ramp or stair lip.
                leftFootGoal = ResolveLowStanceFootContact(leftFootGoal,
                    planar, yawRate, ankleRigWeight, transitioningLowStance,
                    currentYaw, ref leftPlantYaw,
                    ref leftLowPlantLocked, ref leftLowPlantWorld);
                rightFootGoal = ResolveLowStanceFootContact(rightFootGoal,
                    planar, yawRate, ankleRigWeight, transitioningLowStance,
                    currentYaw, ref rightPlantYaw,
                    ref rightLowPlantLocked, ref rightLowPlantWorld);
                // The static crouch clip tips one boot farther downward.
                // Account for its animated ankle-to-toe drop while keeping
                // the same two support rays and the full walking toe-off.
                float toeSupportWeight = tacticalSoldierLoaded
                    ? (1f - Mathf.InverseLerp(.12f, .7f, planar)) *
                      Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.13f, .75f, crouchRigWeight))
                    : 0f;
                float leftClearance = ankleClearance +
                    CrouchToeClearance(leftFootBone, leftToeBone, .101f, toeSupportWeight);
                float rightClearance = ankleClearance +
                    CrouchToeClearance(rightFootBone, rightToeBone, .048f, toeSupportWeight);
                float leftAnkleY = SupportedAnkleY(leftFootBone,
                    leftClearance, out Vector3 leftSupportNormal, leftFootGoal);
                float rightAnkleY = SupportedAnkleY(rightFootBone,
                    rightClearance, out Vector3 rightSupportNormal, rightFootGoal);
                if (!float.IsNaN(leftAnkleY))
                {
                    float leftWeight = ankleRigWeight;
                    Quaternion leftRotation = PrepareHeroSoleSupport(
                        new WorldBootSole(leftFootBone, leftHeroSole),
                        leftFootGoal, leftSupportNormal, ref leftAnkleY,
                        ref leftClearance, leftWeight, 26f, .72f);
                    PlantCrouchLeg(leftThigh, leftShin, leftFootBone,
                        leftAnkleY, kneeForward, leftWeight,
                        leftFootGoal, kneeClearance, kneePoleStrength,
                        kneeSideAxis, 0.23f, transitionKneeSideTurn,
                        quietCrouchEntry, leftSupportNormal, leftClearance,
                        leftHeroSole.valid);
                    leftFootBone.rotation = leftRotation;
                }
                else leftLowPlantLocked = false;
                if (!float.IsNaN(rightAnkleY))
                {
                    float rightWeight = ankleRigWeight;
                    Quaternion rightRotation = PrepareHeroSoleSupport(
                        new WorldBootSole(rightFootBone, rightHeroSole),
                        rightFootGoal, rightSupportNormal, ref rightAnkleY,
                        ref rightClearance, rightWeight, 26f, .72f);
                    PlantCrouchLeg(rightThigh, rightShin, rightFootBone,
                        rightAnkleY, kneeForward, rightWeight,
                        rightFootGoal, kneeClearance, kneePoleStrength,
                        kneeSideAxis, 0.23f, transitionKneeSideTurn,
                        quietCrouchEntry, rightSupportNormal, rightClearance,
                        rightHeroSole.valid);
                    rightFootBone.rotation = rightRotation;
                }
                else rightLowPlantLocked = false;
            }
            else
            {
                // Standing, takeoff and unsupported low poses drop stale anchors.
                leftLowPlantLocked = false;
                rightLowPlantLocked = false;
            }
            // Standing/walk/run need world-space contact too. Apply the same
            // analytic leg solve only to a near-ground stance foot; high swing
            // feet remain untouched, so stride length and cadence stay authored.
            // Give upright contact priority near standing so both modes
            // never rotate the same knee in one frame.
            if (useUprightContact)
            {
                float uprightBlend = tailored ? sampledLow : lowPose;
                float uprightContactWeight = Mathf.Lerp(Mathf.Clamp01(1f - uprightBlend * 4f),
                    1f, groundedRise * .76f);
                float idleExtension = ExtendRelaxedIdleLegs(planar, yawRate, lowPose, dt);
                if (Mathf.Abs(idleExtension) > .0001f && coarseSupport.foot != null)
                {
                    // Only Y moved. The cached vertical ray still describes
                    // this exact XZ, so retain its reuse after lifting the rig.
                    coarseSupport.footPosition += Vector3.up * idleExtension;
                }
                // One cached hip-axis evaluation serves both legs. No extra
                // raycasts, allocations or additional Transform writes.
                Vector3 uprightKneeForward = AnatomicalKneeForward();
                PlantUprightContact(leftThigh, leftShin, leftFootBone,
                    planar, yawRate, uprightContactWeight, uprightKneeForward,
                    coarseSupport, ref leftPlantYaw, ref leftUprightPlantLocked, ref leftUprightPlantWorld,
                    idleExtension);
                PlantUprightContact(rightThigh, rightShin, rightFootBone,
                    planar, yawRate, uprightContactWeight, uprightKneeForward,
                    coarseSupport, ref rightPlantYaw, ref rightUprightPlantLocked, ref rightUprightPlantWorld,
                    idleExtension);
            }
            else
            {
                leftUprightPlantLocked = false;
                rightUprightPlantLocked = false;
                relaxedIdleExtensionWeight = 0f;
                relaxedIdleAnchorSettleSeconds = 0f;
                relaxedIdleBalanceApplied = false;
            }

            // The CC0 Humanoid crawl keeps the spine flat. Its two authored
            // legs have different reach, so a knee-only upward correction
            // creates a high "hump" on the shorter side. Resolve both boots
            // at the same proportion of their actual two-bone reach, behind
            // the measured head-to-pelvis axis. No per-rig metre offsets.
            // Ground probes use the FINAL proposed X/Z on each ankle.
            if (!tailored && cc0SettledProne && leftThigh != null && rightThigh != null &&
                leftShin != null && rightShin != null &&
                leftFootBone != null && rightFootBone != null &&
                locomotionHipsBone != null && proneHeadBone != null)
            {
                Vector3 hipSide = Vector3.ProjectOnPlane(
                    rightThigh.position - leftThigh.position, Vector3.up);
                Vector3 bodyBack = Vector3.ProjectOnPlane(
                    locomotionHipsBone.position - proneHeadBone.position,
                    Vector3.up);
                float hipWidth = hipSide.magnitude;
                if (hipWidth > 0.01f && bodyBack.sqrMagnitude > 0.01f)
                {
                    hipSide /= hipWidth;
                    bodyBack.Normalize();
                    float leftReach = Vector3.Distance(leftThigh.position,
                        leftShin.position) +
                        Vector3.Distance(leftShin.position, leftFootBone.position);
                    float rightReach = Vector3.Distance(rightThigh.position,
                        rightShin.position) +
                        Vector3.Distance(rightShin.position, rightFootBone.position);
                    float commonExtension = Mathf.Min(leftReach, rightReach) * 0.985f;
                    Vector3 leftGoal = leftThigh.position + bodyBack * commonExtension;
                    Vector3 rightGoal = rightThigh.position + bodyBack * commonExtension;
                    float leftGround = SupportedAnkleY(leftFootBone, UprightAnkleClearanceMetres,
                        out Vector3 leftGroundNormal, leftGoal);
                    float rightGround = SupportedAnkleY(rightFootBone, UprightAnkleClearanceMetres,
                        out Vector3 rightGroundNormal, rightGoal);
                    float safeKneeInset = hipWidth * 0.12f;
                    float allowedSide = hipWidth * 0.48f;
                    if (!float.IsNaN(leftGround))
                    {
                        leftGoal.y = leftGround;
                        PlantLegToTarget(leftThigh, leftShin, leftFootBone,
                            leftGoal, Vector3.up, 1f,
                            leftGround + safeKneeInset, 1f,
                            hipSide, allowedSide, 85f);
                        AlignFootToSupport(leftFootBone, leftGroundNormal,
                            1f, 28f, 0.72f);
                    }
                    if (!float.IsNaN(rightGround))
                    {
                        rightGoal.y = rightGround;
                        PlantLegToTarget(rightThigh, rightShin, rightFootBone,
                            rightGoal, Vector3.up, 1f,
                            rightGround + safeKneeInset, 1f,
                            hipSide, allowedSide, 85f);
                        AlignFootToSupport(rightFootBone, rightGroundNormal,
                            1f, 28f, 0.72f);
                    }
                }
            }

            // The authored crawling clip places the head higher than the
            // 62cm prone capsule while its ankles already touch the terrain.
            // Pivot the chest gently forward instead of sinking the entire
            // humanoid rig and burying the shoes. Only animation transforms
            // change; this never adjusts collisions or camera authority.
            if (!cc0SettledProne && !visuallyAirborne && graphReady &&
                authoredProne && effectiveProneBlend > 0.01f &&
                proneChestBone != null && proneHeadBone != null)
            {
                Vector3 headFromChest = proneHeadBone.position - proneChestBone.position;
                Vector3 horizontal = Vector3.ProjectOnPlane(headFromChest, Vector3.up);
                if (horizontal.sqrMagnitude > 0.0144f && headFromChest.y > 0f)
                {
                    float capTop = transform.TransformPoint(controller.center +
                        Vector3.up * controller.height * 0.5f).y;
                    if (actions != null)
                        capTop += actions.ProneGroundHeightOffset(proneHeadBone.position) *
                            effectiveProneBlend;
                    float desiredHeadY = capTop - ProneHeadColliderInset;
                    float desiredDeltaY = Mathf.Min(headFromChest.y,
                        desiredHeadY - proneChestBone.position.y);
                    Vector3 wanted = horizontal + Vector3.up * desiredDeltaY;
                    if (wanted.sqrMagnitude > 0.0144f)
                    {
                        Quaternion tilt = Quaternion.FromToRotation(headFromChest, wanted);
                        tilt = Quaternion.Slerp(Quaternion.identity, tilt,
                            effectiveProneBlend);
                        tilt = Quaternion.RotateTowards(Quaternion.identity, tilt,
                            ProneChestCorrectionMaxDegrees);
                        proneChestBone.rotation = tilt * proneChestBone.rotation;
                    }
                }
            }

            // Additive spine balance keeps shoes and hips fixed under the
            // locomotion animation. Never apply this in crouch, prone or air.
            if (!visuallyAirborne && graphReady && balanceSpineBone != null &&
                standingShare > 0.001f)
            {
                float bodyPitch = Mathf.Clamp(leaning + smoothedAccelerationPitch,
                    -8f, 8f) * standingShare;
                float bodyRoll = Mathf.Clamp(smoothedStrafeBank + smoothedTurnBank,
                    -6f, 6f) * standingShare;
                // Counter most pelvis yaw in world-up space so rifle/ADS and
                // camera-facing torso stay stable while legs travel laterally.
                if (Mathf.Abs(smoothedOrientationWarpYaw) > 0.01f)
                    balanceSpineBone.rotation =
                        Quaternion.AngleAxis(-smoothedOrientationWarpYaw * 0.78f,
                            transform.up) * balanceSpineBone.rotation;
                // The standing idle already animates. Add one small chest
                // expansion cue, masked out by movement, weapon aim and stance.
                if (tacticalSoldierLoaded && planar < .24f &&
                    (actions == null || !actions.IsArmed))
                {
                    float stillness = 1f - Mathf.InverseLerp(.035f, .24f, planar);
                    bodyPitch += Mathf.Sin(Time.time * 1.85f) * .34f * standingShare * stillness;
                }
                balanceSpineBone.localRotation *= Quaternion.Euler(bodyPitch, 0f, bodyRoll);
                if (tacticalSoldierLoaded && actions != null && actions.IsArmed &&
                    actions.Stance == AarisBattleActions.PlayerStance.Standing &&
                    stanceNeckBone != null && locomotionHipsBone != null)
                {
                    // The retargeted rifle carry leans back at speed. Bring
                    // the shoulders over the supporting leg while keeping
                    // the view level. Inventory solves both grips afterwards.
                    Vector3 trunk = stanceNeckBone.position - locomotionHipsBone.position;
                    float ready = Mathf.Lerp(3f, 12f, Mathf.InverseLerp(.3f, 5.7f, planar));
                    float pitch = Mathf.Clamp((ready - ForwardPitch(trunk)) * 1.25f, 0f, 24f) *
                        Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.6f, .99f, standingShare));
                    Quaternion correction = Quaternion.AngleAxis(pitch, transform.right);
                    balanceSpineBone.rotation = correction * balanceSpineBone.rotation;
                    stanceNeckBone.rotation = Quaternion.Inverse(correction) * stanceNeckBone.rotation;
                }
            }

            if (tacticalSoldierLoaded && !visuallyAirborne && graphReady &&
                effectiveProneBlend < .08f && (actions == null ||
                    (!actions.IsArmed && Time.time - actions.LastPunchTime > .45f)))
            {
                PolishUnarmedPosture(planar, standingShare, effectiveCrouchBlend, effectiveProneBlend);
            }
            if (tailored && sampledLow > .02f)
            {
                if (actions.IsArmed)
                    RedistributeCrouchedTorso(SampledCrouch, SampledProne);
                // Shoulder tilt changes the entire arm chain. Brace the bare
                // hands only after the last spine and chest adjustments.
                else if (SampledProne > .26f)
                {
                    float flat = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.58f, .96f, SampledProne));
                    float brace = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.26f, .57f, SampledProne)) *
                        (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.88f, .99f, SampledProne)));
                    SupportFreeArm(leftUpperArmBone, leftForearmBone, proneLeftHandBone,
                        leftMiddleBone, stanceSurface, stanceNormal, flat, brace);
                    SupportFreeArm(rightUpperArmBone, rightForearmBone, proneRightHandBone,
                        rightMiddleBone, stanceSurface, stanceNormal, flat, brace);
                }
                AlignLowStanceGaze(hasProneBodySupport ? proneSupportNormal : Vector3.up, dt);
            }
            else lowAimPitch = 0f;

            // The same support decision now drives gait phase, airborne pose,
            // acceleration pitch and lateral bank without extra physics probes.

            if (graphReady)
            {
                float horizontal = planar;
                // Hide the pistol-ready upper-body pose when the real rifle is
                // sprint-holstered, so both arms retain their natural run cycle.
                bool armed = actions != null && actions.IsArmed;
                bool carrying = armed &&
                    (weaponInventory == null || !weaponInventory.IsSprintHolstered);
                float movementTarget = Mathf.InverseLerp(0.08f, 1.2f, horizontal);
                // Read the real motor ceilings instead of inferring sprint speed
                // from whether the gun is visually holstered. Holstering used to
                // flip an armed runner to the unarmed animation threshold, so the
                // sprint clip could never reach full weight at the armed speed cap.
                float jogCeiling = playerMotor != null
                    ? playerMotor.JogSpeedMetresPerSecond : 4.2f;
                float sprintCeiling = playerMotor != null
                    ? (armed ? playerMotor.ArmedSprintSpeedMetresPerSecond :
                        playerMotor.UnarmedSprintSpeedMetresPerSecond)
                    : (armed ? 5.7f : 6.5f);
                float runStart = Mathf.Max(1.8f, jogCeiling * 0.55f);
                float sprintStart = Mathf.Max(jogCeiling * 0.95f,
                    sprintCeiling * 0.72f);
                float runTarget = Mathf.InverseLerp(runStart, jogCeiling, horizontal);
                float sprintTarget = Mathf.InverseLerp(
                    sprintStart, sprintCeiling, horizontal);
                float airTarget = visuallyAirborne ? 1f : 0f;
                // The capsule already accelerates and brakes gradually. A
                // second long filter held a running stride after coming to
                // rest and left the idle boots dragging during push-off.
                float stepAlpha = 1f - Mathf.Exp(-dt / Mathf.Min(.095f,
                    Mathf.Max(.04f, blendResponseSeconds)));
                runBlend = Mathf.Lerp(runBlend, movementTarget, stepAlpha);
                walkRunBlend = Mathf.Lerp(walkRunBlend, runTarget, stepAlpha);
                sprintBlend = Mathf.Lerp(sprintBlend, sprintTarget, stepAlpha);
                airborneBlend = Mathf.Lerp(airborneBlend, airTarget, alpha);

                // Rapid crouch/prone changes can overlap during exponential
                // smoothing. Normalize to one stance share, including during
                // an interrupted transition; never exceed the base mixer sum.
                float stanceTotal = effectiveCrouchBlend + effectiveProneBlend;
                float pose = Mathf.Clamp01(stanceTotal);
                float stanceScale = stanceTotal > 1f ? pose / stanceTotal : 1f;
                float crouchWeight = authoredProne ? effectiveCrouchBlend * stanceScale : pose;
                float proneWeight = authoredProne ? effectiveProneBlend * stanceScale : 0f;
                // ALS-Unity CrouchIdle / CrouchMove: interpolate the
                // movement-state share instead of snapping between source
                // stances. The CC0 moving clip is authored at about 0.72m/s.
                float crouchMoving = alsCrouchLoaded
                    ? (alsCrouchMovingWeight =
                        AarisAlsCrouchBlend.MovingWeight(
                            alsCrouchMovingWeight, horizontal, dt))
                    : Mathf.InverseLerp(0.06f, 0.85f, horizontal);
                float crawlMoving = Mathf.InverseLerp(0.05f, 0.55f, horizontal);
                if (tailored && proneWeight > .001f)
                {
                    // The crawl asset ends on the opposite shoulder from
                    // its first key. Pass through symmetric prone at the
                    // wrap instead of flipping the spine from side to side.
                    crawlMotion = Mathf.MoveTowards(crawlMotion, crawlMoving, dt * 6f);
                    crawlMoving = crawlMotion;
                }
                else crawlMotion = 0f;
                float grounded = (1f - airborneBlend) * (1f - pose);
                // The old binary velocity cut snapped between the frozen
                // ascent and fall poses near the jump apex. Blend both poses
                // continuously over the apex to preserve limbs and balance.
                float risingPose = Mathf.SmoothStep(0f, 1f,
                    Mathf.InverseLerp(-1.75f, 0.75f, velocity.y));

                float takeoffAge = playerMotor != null
                    ? Time.unscaledTime - playerMotor.LastJumpStartedTime : 10f;
                float touchdownAge = playerMotor != null
                    ? Time.unscaledTime - playerMotor.LastLandingTime : 10f;
                float startWeight = airborneBlend > 0.02f && takeoffAge >= 0f &&
                    takeoffAge < 0.23f
                    ? Mathf.Clamp01((0.23f - takeoffAge) / 0.14f) : 0f;
                float touchdownSpeed = playerMotor != null
                    ? playerMotor.LastLandingImpactSpeed : 0f;
                float touchdownStrength = Mathf.InverseLerp(1.5f, 6.5f, touchdownSpeed);
                // Blend knee compression into contact and scale it by actual
                // descent speed. Brief terrain recontacts should stay subtle.
                float landWeight = controller.isGrounded && touchdownAge >= 0f &&
                    touchdownAge < 0.28f
                    ? touchdownStrength * Mathf.Min(Mathf.Clamp01(touchdownAge / 0.055f),
                        Mathf.Clamp01((0.28f - touchdownAge) / 0.18f)) : 0f;
                float lastPunchAge = actions != null ? Time.time - actions.LastPunchTime : 10f;
                float lastShootAge = actions != null ? Time.time - actions.LastShootTime : 10f;
                float punchDuration = AarisBattleActions.PunchVisualDuration;
                float punchWeight = lastPunchAge >= 0f && lastPunchAge < punchDuration
                    ? Mathf.Min(Mathf.Clamp01(lastPunchAge / 0.07f),
                                Mathf.Clamp01((punchDuration - lastPunchAge) / 0.14f)) *
                        Mathf.Lerp(0.96f, 0.45f, proneBlend) : 0f;
                if (punchWeight > 0f)
                    punchPlayable.SetTime(punchClip.length * Mathf.Clamp01(lastPunchAge / punchDuration));
                float shootWeight = lastShootAge >= 0f && lastShootAge < 0.2f
                    ? 0.65f * Mathf.Min(Mathf.Clamp01(lastShootAge / 0.035f),
                                       Mathf.Clamp01((0.2f - lastShootAge) / 0.07f)) : 0f;

                // Strictly normalize mutually exclusive animation priorities.
                // Landing and a newly queued jump can overlap in the same
                // 0.28s window. Their weights must NOT sum above 1.
                if (startWeight > 0f) landWeight = 0f; // New takeoff wins.
                float primary = Mathf.Clamp01(startWeight + landWeight);
                float baseWeight = 1f - primary;
                if (shootWeight > 0f) punchWeight = 0f;
                // Upper body is an independent override layer; firing does
                // not steal weight from any locomotion/feet clips.
                float punchUpper = punchWeight * (1f - primary);
                float shootUpper = shootWeight * (1f - primary);
                float attackUpper = Mathf.Max(punchUpper, shootUpper);
                bool aim = weaponInventory != null && weaponInventory.Aiming;
                // Release the ready pose progressively through the fast jog;
                // sprint holstering still removes the layer entirely.
                float releaseArms = Mathf.SmoothStep(0f, 1f,
                    Mathf.InverseLerp(Mathf.Max(2.8f, jogCeiling * 0.75f),
                        jogCeiling, horizontal));
                float carryTarget = !carrying ? 0f : aim ? 0.63f :
                    Mathf.Lerp(0.36f, 0.15f, releaseArms);
                if (prone) carryTarget *= 0.6f;
                // Preserve the authored shoulder/arm cadence at fast sprint.
                // Otherwise a residual frozen upper-body ready pose can hold
                // both elbows stiff against the chest after the legs switch
                // into a full running cycle. Aim and attack overrides remain
                // authoritative; only non-aiming passive pose fades away.
                float sprintArmRelease = !aim
                    ? Mathf.SmoothStep(0f, 1f,
                        Mathf.InverseLerp(0.20f, 0.85f, sprintBlend))
                    : 0f;
                carryTarget *= 1f - sprintArmRelease;
                // Let go of the old ready pose promptly when accelerating,
                // but restore it at the normal smooth rate when slowing down
                // to avoid a pop during jog-to-idle.
                float armReleaseAlpha = Mathf.Clamp01(alpha *
                    (carryTarget < readyPoseBlend ? 1.65f : 1f));
                readyPoseBlend = Mathf.Lerp(readyPoseBlend,
                    carryTarget, armReleaseAlpha);
                float layerWeight = Mathf.Clamp01(Mathf.Max(readyPoseBlend, attackUpper));
                float attackRatio = layerWeight > 0.0001f
                    ? attackUpper / layerWeight : 0f;
                WriteWeightIfChanged(mixer, lastBaseWeights, 0, baseWeight * grounded * (1f - runBlend));
                WriteWeightIfChanged(mixer, lastBaseWeights, 1, baseWeight * grounded * runBlend * (1f - walkRunBlend));
                WriteWeightIfChanged(mixer, lastBaseWeights, 2, baseWeight * grounded * runBlend * walkRunBlend * (1f - sprintBlend));
                WriteWeightIfChanged(mixer, lastBaseWeights, 3, baseWeight * airborneBlend * risingPose * (1f - pose));
                WriteWeightIfChanged(mixer, lastBaseWeights, 4, baseWeight * airborneBlend * (1f - risingPose) * (1f - pose));
                WriteWeightIfChanged(mixer, lastBaseWeights, 5, baseWeight * crouchWeight * (1f - crouchMoving));
                WriteWeightIfChanged(mixer, lastBaseWeights, 6, baseWeight * crouchWeight * crouchMoving);
                WriteWeightIfChanged(mixer, lastBaseWeights, 7, startWeight);
                WriteWeightIfChanged(mixer, lastBaseWeights, 8, landWeight);
                WriteWeightIfChanged(mixer, lastBaseWeights, 9, baseWeight * grounded * runBlend * walkRunBlend * sprintBlend);
                WriteWeightIfChanged(weaponUpperMixer, lastUpperWeights, 0, 1f - attackRatio);
                WriteWeightIfChanged(weaponUpperMixer, lastUpperWeights, 1,
                    layerWeight > 0.0001f ? punchUpper / layerWeight : 0f);
                WriteWeightIfChanged(weaponUpperMixer, lastUpperWeights, 2,
                    layerWeight > 0.0001f ? shootUpper / layerWeight : 0f);
                WriteLayerWeightIfChanged(layerWeight);

                if (playerMotor != null && takeoffAge >= 0f &&
                    playerMotor.LastJumpStartedTime != seenTakeoff)
                {
                    seenTakeoff = playerMotor.LastJumpStartedTime;
                    jumpStartPlayable.SetTime(0d);
                }
                if (playerMotor != null && touchdownAge >= 0f &&
                    playerMotor.LastLandingTime != seenTouchdown)
                {
                    seenTouchdown = playerMotor.LastLandingTime;
                    jumpLandPlayable.SetTime(0d);
                }
                if (actions != null && actions.AttackSequence != lastVisualAttackSequence)
                {
                    lastVisualAttackSequence = actions.AttackSequence;
                    shootPlayable.SetTime(0d);
                }

                // Keep standing gait contacts in phase across walk, run and sprint.
                // Stance gaits use their own stride distances at the same motor speed.
                // The airborne presentation already tolerates 130ms of transient
                // ground loss at terrain seams and stair lips. Use that SAME
                // decision for foot timing: a one-frame isGrounded drop must
                // not freeze a moving foot, but a real jump must stop the gait.
                if (!visuallyAirborne)
                {
                    float standStride = Mathf.Lerp(1.25f,
                        Mathf.Lerp(2.55f, 3.65f, sprintBlend), walkRunBlend);
                    sampledStride = standStride;
                    float distance = resolvedGroundTravelMetres;
                    // Camera-facing combat allows real backpedalling. A forward
                    // walk clip played in forward time while travelling backwards
                    // makes the feet visibly skate. Reverse the continuous phase,
                    // never jump the sample time, so contact remains continuous
                    // through a direction change, including crouch and crawl.
                    float forwardSpeed = Vector3.Dot(velocity, transform.forward);
                    // Hysteresis prevents backward feet switching on analogue noise,
                    // strafe blends and shallow wall slides.
                    float sideSpeed = Mathf.Abs(strafeSpeed);
                    // During a sharp sprint pivot, camera/root yaw can turn
                    // faster than the capsule's world velocity. For a moment
                    // that old velocity projects behind the newly facing
                    // character: treating it as a genuine backpedal reverses
                    // the gait clock mid-stride and visibly snaps the feet.
                    // Real slow backpedalling still uses reverse animation.
                    // Only high-speed sustained sprints keep the stride
                    // phase forward; there is no extra physics or allocation.
                    bool sustainedSprint = sprintBlend >= 0.35f &&
                        horizontal >= Mathf.Max(2.8f, jogCeiling * 0.92f);
                    if (horizontal < 0.06f || sustainedSprint)
                        gaitDirection = 1f;
                    else if (forwardSpeed < -0.32f &&
                             -forwardSpeed > sideSpeed * 0.75f)
                        gaitDirection = -1f;
                    else if (forwardSpeed > -0.08f ||
                             sideSpeed > -forwardSpeed * 1.40f)
                        gaitDirection = 1f;
                    float phaseDirection = gaitDirection;
                    if (pose < 0.999f)
                        locomotionPhase = Mathf.Repeat(locomotionPhase +
                            phaseDirection * distance / standStride, 1f);
                    if (crouchWeight > 0.001f)
                        crouchPhase = Mathf.Repeat(crouchPhase +
                            phaseDirection * distance / 1.40f, 1f);
                    if (proneWeight > 0.001f)
                        crawlPhase = Mathf.Repeat(crawlPhase +
                            phaseDirection * distance / 0.90f, 1f);
                }
                // After a complete stop, resume the next step at a consistent
                // gait-contact sample instead of an arbitrary mid-stride pose.
                // Only re-phase an effectively invisible gait while grounded:
                // resetting an active clip would jerk the visible feet.
                if (!visuallyAirborne && horizontal < 0.045f)
                {
                    if (pose < 0.01f && runBlend < 0.01f)
                        locomotionPhase = 0f;
                    if (crouchWeight > 0.99f && crouchMoving < 0.01f)
                        crouchPhase = 0f;
                    if (proneWeight > 0.99f && crawlMoving < 0.01f)
                        crawlPhase = 0f;
                }
                // Use the same phase for the two weights and SetTime, in
                // either travel direction. Never re-phase during a stroke.
                if (tailored && crawlMoving > 0f)
                {
                    float seam = Mathf.Min(crawlPhase, 1f - crawlPhase);
                    crawlMoving *= Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(seam / .20f));
                }
                WriteWeightIfChanged(mixer, lastBaseWeights, 10, baseWeight * proneWeight * (1f - crawlMoving));
                WriteWeightIfChanged(mixer, lastBaseWeights, 11, baseWeight * proneWeight * crawlMoving);
                // Breathing/idle must keep animating at all frame rates.
                LoopPlayable(idlePlayable, idleClip, Time.timeAsDouble / Math.Max(0.02, idleClip.length));
                // ALS-Unity CrouchIdle is a genuine looping pose, unlike the
                // old crouch-transition FBX. Advance only while visible.
                if (alsCrouchLoaded && crouchWeight > 0.001f)
                    LoopPlayable(crouchPlayable, crouchClip,
                        Time.timeAsDouble / Math.Max(0.02, crouchClip.length));
                // Distance-driven clips are frozen while stationary: their
                // phases do not advance, so SetTime would be identical.
                if (lastLocomotionPhase != locomotionPhase)
                {
                    LoopPlayable(walkPlayable, walkClip, locomotionPhase);
                    LoopPlayable(runPlayable, runClip, locomotionPhase + runPhaseOffset);
                    LoopPlayable(sprintPlayable, sprintClip, locomotionPhase + sprintPhaseOffset);
                    lastLocomotionPhase = locomotionPhase;
                }
                if (lastCrouchPhase != crouchPhase)
                {
                    LoopPlayable(crouchWalkPlayable, crouchWalkClip, crouchPhase);
                    lastCrouchPhase = crouchPhase;
                }
                if (lastCrawlPhase != crawlPhase)
                {
                    LoopPlayable(crawlPlayable, crawlClip, crawlPhase);
                    lastCrawlPhase = crawlPhase;
                }
            }

            // In-place upper-arm punch pulse. Only the animation skeleton is
            // affected; hit registration lives in AarisBattleActions.
            if (punchArm != null && actions != null && punchClip == idleClip)
            {
                float t = (Time.time - actions.LastPunchTime) / 0.36f;
                if (t >= 0f && t <= 1f)
                    punchArm.localRotation *= Quaternion.Euler(
                        -72f * Mathf.Sin(t * Mathf.PI), 0f, 0f);
            }
        }

        private void PolishUnarmedPosture(float speed, float standingShare,
            float crouchAmount, float proneAmount)
        {
            SampleFreeGaitFingerIdle(speed, standingShare, crouchAmount, proneAmount);
            float speedShare = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.10f, 4.2f, speed));
            float stillness = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.08f, .55f, speed));
            Vector3 right = transform.right;
            if (standingShare > .001f && balanceSpineBone != null &&
                locomotionHipsBone != null && proneChestBone != null)
            {
                Vector3 torso = proneChestBone.position - locomotionHipsBone.position;
                float torsoPart = (proneChestBone.position - balanceSpineBone.position).magnitude;
                float lever = Mathf.Clamp(torso.magnitude / Mathf.Max(.05f, torsoPart), 1f, 2f);
                float lean = ForwardPitch(torso);
                float target = Mathf.Lerp(4f, 11f, speedShare);
                float comfortable = Mathf.Clamp(lean, target - 2f, target + 3f);
                float maxPitch = Mathf.Lerp(64f, 48f, stillness);
                float pitchCorrection = Mathf.Clamp((comfortable - lean) * lever, -18f, maxPitch) *
                    standingShare;
                balanceSpineBone.rotation = Quaternion.AngleAxis(pitchCorrection, right) *
                    balanceSpineBone.rotation;
            }

            if (stanceNeckBone != null && proneHeadBone != null)
            {
                if (proneChestBone != null)
                {
                    // Keep the lower trunk stacked while opening the upper
                    // chest. The short neck span alone misses a shoulder hunch.
                    float upperLean = ForwardPitch(stanceNeckBone.position - proneChestBone.position);
                    float shoulderLimit = Mathf.Lerp(6f, 25f, speedShare);
                    float maximumUpperCorrection = Mathf.Lerp(19f, 36f, stillness);
                    float upperTilt = Mathf.Clamp(shoulderLimit - upperLean,
                        -maximumUpperCorrection, 0f) * standingShare;
                    proneChestBone.rotation = Quaternion.AngleAxis(upperTilt, right) * proneChestBone.rotation;
                }
                Vector3 headOffset = proneHeadBone.position - stanceNeckBone.position;
                float headPitch = ForwardPitch(headOffset);
                float forwardLimit = Mathf.Lerp(Mathf.Lerp(6f, 22f, speedShare), 46f, crouchAmount);
                float headCorrection = Mathf.Clamp(Mathf.Clamp(headPitch, -7f, forwardLimit) -
                    headPitch, -50f, 15f);
                Quaternion neckTilt = Quaternion.AngleAxis(headCorrection, right);
                // A low stance can already be at its visual headroom limit.
                // The corrected neck must fit under the same capsule ceiling.
                if (crouchAmount > .2f && actions != null &&
                    actions.Stance == AarisBattleActions.PlayerStance.Crouching)
                {
                    float headLimit = transform.TransformPoint(controller.center +
                        Vector3.up * (controller.height * .5f)).y - .015f;
                    float lift = (neckTilt * headOffset).y - headOffset.y;
                    if (lift > .001f)
                        neckTilt = Quaternion.Slerp(Quaternion.identity, neckTilt,
                            Mathf.Clamp01((headLimit - proneHeadBone.position.y) / lift));
                }
                stanceNeckBone.rotation = neckTilt * stanceNeckBone.rotation;
            }

            if (heroFace != null && heroFace.HeadBone != null)
            {
                // Read the measured face normal, not an FBX head-bone axis or
                // the neck-to-head positional span. Keep animated yaw/roll and
                // only remove the upward chin tilt in an upright unarmed pose.
                Vector3 gaze = heroFace.GazeForward;
                Vector3 level = Vector3.ProjectOnPlane(gaze, transform.up);
                float gazeWeight = Mathf.SmoothStep(0f, 1f,
                    Mathf.InverseLerp(.78f, .99f, standingShare));
                if (gazeWeight > .001f && level.sqrMagnitude > .05f)
                {
                    level.Normalize();
                    Vector3 gazeRight = Vector3.Cross(transform.up, level).normalized;
                    float pitch = Mathf.Atan2(Vector3.Dot(gaze, transform.up),
                        Vector3.Dot(gaze, level)) * Mathf.Rad2Deg;
                    float neutralPitch = Mathf.Lerp(-1f, -3f, speedShare);
                    float correction = Mathf.Clamp(pitch - neutralPitch, -22f, 22f) * gazeWeight;
                    heroFace.HeadBone.rotation = Quaternion.AngleAxis(correction,
                        gazeRight) * heroFace.HeadBone.rotation;
                }
            }

            float armRest = stillness * Mathf.SmoothStep(0f, 1f,
                Mathf.InverseLerp(.56f, .99f, standingShare));
            if (armRest > .001f)
            {
                RelaxRestArm(leftUpperArmBone, leftForearmBone, proneLeftHandBone, -right, armRest);
                RelaxRestArm(rightUpperArmBone, rightForearmBone, proneRightHandBone, right, armRest);
            }

            float gaitArmShare = (1f - stillness) * Mathf.SmoothStep(0f, 1f,
                Mathf.InverseLerp(.68f, .98f, standingShare));
            if (gaitArmShare > .001f && leftFootBone != null && rightFootBone != null)
            {
                // The source gait came from an FPS rig with a sustained hand
                // guard. A lead foot now drives the opposite relaxed arm.
                float length = Mathf.Lerp(.35f, .64f, speedShare);
                float swing = Mathf.Clamp(Vector3.Dot(rightFootBone.position - leftFootBone.position,
                    transform.forward) / length, -1f, 1f);
                SwingFreeArm(leftUpperArmBone, leftForearmBone, proneLeftHandBone,
                    -right, swing, speedShare, gaitArmShare);
                SwingFreeArm(rightUpperArmBone, rightForearmBone, proneRightHandBone,
                    right, -swing, speedShare, gaitArmShare);
            }

            // Bend and roll are independent, and both leave the finger curl intact.
            float neutralLimit = Mathf.Lerp(Mathf.Lerp(32f, 26f, gaitArmShare), 17f, stillness);
            float wristWeight = Mathf.Lerp(Mathf.Lerp(.90f, .96f, gaitArmShare), .94f, stillness) *
                (1f - Mathf.InverseLerp(0f, .08f, proneAmount));
            RelaxWrist(leftForearmBone, proneLeftHandBone, leftMiddleBone, neutralLimit, wristWeight);
            RelaxWrist(rightForearmBone, proneRightHandBone, rightMiddleBone, neutralLimit, wristWeight);
            if (gaitArmShare > .001f)
            {
                // The large retargeted FPS wrist bend can exhaust the first
                // pass's bounded correction. Finish only the free gait pose:
                // a relaxed 16-degree bend follows the swinging forearm instead
                // of leaving the support hand level like a carried tray. The
                // gait weight fades this wrist-only pass in continuously; the
                // separate finger pass below borrows a partial idle curl. Idle,
                // crouch and weapon IK do not enter this branch.
                RelaxWrist(leftForearmBone, proneLeftHandBone, leftMiddleBone, 16f, gaitArmShare);
                RelaxWrist(rightForearmBone, proneRightHandBone, rightMiddleBone, 16f, gaitArmShare);
                RollGaitPalm(proneLeftHandBone, leftMiddleBone, leftIndexBone, leftLittleBone,
                    -right, gaitArmShare);
                RollGaitPalm(proneRightHandBone, rightMiddleBone, rightIndexBone, rightLittleBone,
                    right, gaitArmShare);
                RelaxFreeGaitFingers(gaitArmShare);
            }
            RedistributeCrouchedTorso(crouchAmount, proneAmount);
        }

        private void CacheFreeGaitFingerBones()
        {
            freeGaitFingerSampleReady = false;
            freeGaitFingerSampleSeconds = 0f;
            // Resolve once, never search the humanoid hierarchy during gait.
            // MCP joints and thumbs retain their authored movement throughout.
            HumanBodyBones[] ids = {
                HumanBodyBones.LeftIndexIntermediate, HumanBodyBones.LeftIndexDistal,
                HumanBodyBones.LeftMiddleIntermediate, HumanBodyBones.LeftMiddleDistal,
                HumanBodyBones.LeftRingIntermediate, HumanBodyBones.LeftRingDistal,
                HumanBodyBones.LeftLittleIntermediate, HumanBodyBones.LeftLittleDistal,
                HumanBodyBones.RightIndexIntermediate, HumanBodyBones.RightIndexDistal,
                HumanBodyBones.RightMiddleIntermediate, HumanBodyBones.RightMiddleDistal,
                HumanBodyBones.RightRingIntermediate, HumanBodyBones.RightRingDistal,
                HumanBodyBones.RightLittleIntermediate, HumanBodyBones.RightLittleDistal
            };
            for (int i = 0; i < ids.Length; i++)
                freeGaitFingerBones[i] = animator.GetBoneTransform(ids[i]);
        }

        private void SampleFreeGaitFingerIdle(float speed, float standingShare,
            float crouchAmount, float proneAmount)
        {
            if (freeGaitFingerSampleReady) return;
            // This method is reached only by the existing grounded, unarmed,
            // non-punch posture guard. Never treat a startup T-pose or a moving
            // support-hand pose as the sample. A character spawned in motion
            // safely keeps its source fingers until a real quiet idle occurs.
            bool quiet = speed < .035f && standingShare > .999f &&
                crouchAmount < .001f && proneAmount < .001f &&
                lastBaseWeights[0] > .995f && lastLayerWeight < .005f;
            if (!quiet) { freeGaitFingerSampleSeconds = 0f; return; }
            freeGaitFingerSampleSeconds += Time.deltaTime;
            if (freeGaitFingerSampleSeconds < .18f) return;
            for (int i = 0; i < freeGaitFingerBones.Length; i++)
                if (freeGaitFingerBones[i] == null) return;
            for (int i = 0; i < freeGaitFingerBones.Length; i++)
                freeGaitFingerIdle[i] = freeGaitFingerBones[i].localRotation;
            freeGaitFingerSampleReady = true;
        }

        private void RelaxFreeGaitFingers(float gaitWeight)
        {
            if (!freeGaitFingerSampleReady) return;
            // The imported running clip straightens the middle joints almost
            // completely (native right PIP <1 degree). Borrow part of the rig's
            // real idle curl for a loose running hand, without making a fist or
            // replacing finger geometry. The gait weight fades both ends.
            float weight = .76f * gaitWeight;
            for (int i = 0; i < freeGaitFingerBones.Length; i++)
            {
                Transform finger = freeGaitFingerBones[i];
                if (finger != null)
                    finger.localRotation = Quaternion.Slerp(finger.localRotation,
                        freeGaitFingerIdle[i], weight);
            }
        }

        // Read the eye axis from the actual skinned face. Retargeted head
        // axes differ from the camera, especially under the rifle layer.
        // Rotate only the neck chain, leaving the grip and leg IK intact.
        private void AlignLowStanceGaze(Vector3 normal, float dt)
        {
            if (heroFace == null || stanceNeckBone == null || heroFace.HeadBone == null) return;
            float weight = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.05f, .72f,
                SampledCrouch + SampledProne));
            if (weight < .001f) return;
            Vector3 forward = transform.forward;
            Vector3 along = Vector3.ProjectOnPlane(forward, normal).normalized;
            Vector3 up = Vector3.Slerp(Vector3.up, normal, SampledProne);
            Vector3 level = Vector3.Slerp(forward, along, SampledProne);
            float rest = Mathf.Lerp(4f, 8f, SampledProne);
            float angle = rest;
            if ((actions.FireHeld || (weaponInventory != null && weaponInventory.Aiming)) &&
                playerMotor != null && playerMotor.AimCamera != null)
            {
                Vector3 aim = playerMotor.AimCamera.transform.forward;
                angle = Mathf.Clamp(-Mathf.Asin(Mathf.Clamp(Vector3.Dot(aim, up), -1f, 1f)) *
                    Mathf.Rad2Deg, -16f, 20f);
            }
            lowAimPitch = Mathf.MoveTowards(lowAimPitch, angle - rest, dt * 140f);
            angle = rest + lowAimPitch;
            Vector3 gaze = heroFace.GazeForward;
            if (gaze.sqrMagnitude < .5f) return;
            Vector3 target = Quaternion.AngleAxis(angle, Vector3.Cross(up, level)) * level;
            Quaternion correction = Quaternion.RotateTowards(Quaternion.identity,
                Quaternion.FromToRotation(gaze, target), 48f);
            Quaternion desired = Quaternion.Slerp(Quaternion.identity, correction, weight) *
                proneHeadBone.rotation;
            Quaternion neck = Quaternion.Slerp(Quaternion.identity, correction, .46f * weight);
            Vector3 span = proneHeadBone.position - stanceNeckBone.position;
            float lift = (neck * span).y - span.y;
            if (lift > .001f)
            {
                float limit = transform.TransformPoint(controller.center + Vector3.up *
                    (.5f * controller.height)).y - .085f +
                    actions.ProneGroundHeightOffset(proneHeadBone.position) * SampledProne;
                neck = Quaternion.Slerp(Quaternion.identity, neck,
                    Mathf.Clamp01((limit - proneHeadBone.position.y) / lift));
            }
            stanceNeckBone.rotation = neck * stanceNeckBone.rotation;
            proneHeadBone.rotation = desired;
        }

        private void RedistributeCrouchedTorso(float crouchAmount, float proneAmount)
        {
            if (locomotionHipsBone == null || balanceSpineBone == null ||
                proneChestBone == null || stanceNeckBone == null || proneHeadBone == null)
                return;
            float weight = Mathf.SmoothStep(0f, 1f,
                Mathf.InverseLerp(.30f, .96f, crouchAmount)) *
                (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, .12f, proneAmount)));
            if (weight <= .001f) return;
            Vector3 up = transform.up, forward = transform.forward, right = transform.right;
            Vector3 hip = locomotionHipsBone.position;
            Vector3 lower = proneChestBone.position - hip;
            Vector3 headSpan = proneHeadBone.position - proneChestBone.position;
            float upperPitch = ForwardPitch(stanceNeckBone.position - proneChestBone.position);
            float requested = Mathf.Clamp(40f - upperPitch, -28f, 0f) * weight;
            if (requested >= -.01f) return;
            float lowerUp = Vector3.Dot(lower, up), lowerForward = Vector3.Dot(lower, forward);
            float spanUp = Vector3.Dot(headSpan, up), spanForward = Vector3.Dot(headSpan, forward);
            float lowerRadius = Mathf.Sqrt(lowerUp * lowerUp + lowerForward * lowerForward);
            float spanRadius = Mathf.Sqrt(spanUp * spanUp + spanForward * spanForward);
            if (lowerRadius < .08f || spanRadius < .12f || spanForward <= 0f) return;
            float lowerPitch = Mathf.Atan2(lowerForward, lowerUp) * Mathf.Rad2Deg;
            if (lowerPitch < 0f) return;
            float maximumLowerChange = Mathf.Clamp(62f - lowerPitch, 0f, 55f);
            if (maximumLowerChange < .01f) return;

            // Opening the upper back must not raise the crouched head through
            // its existing capsule ceiling. Spend an equal amount of height by
            // leaning the lower trunk, preserving every bone-span length.
            float maxRadians = maximumLowerChange * Mathf.Deg2Rad;
            float lowestChestUp = lowerUp * Mathf.Cos(maxRadians) -
                lowerForward * Mathf.Sin(maxRadians);
            float maximumSpanUp = lowerUp + spanUp - lowestChestUp;
            float smallestSpanPitch = Mathf.Acos(Mathf.Clamp(maximumSpanUp / spanRadius, -1f, 1f));
            float currentSpanPitch = Mathf.Atan2(spanForward, spanUp);
            float allowedCorrection = (smallestSpanPitch - currentSpanPitch) * Mathf.Rad2Deg;
            float upperCorrection = Mathf.Max(requested, Mathf.Min(0f, allowedCorrection));
            if (upperCorrection >= -.01f) return;
            Quaternion upperRotation = Quaternion.AngleAxis(upperCorrection, right);
            float requiredLowerUp = lowerUp + spanUp - Vector3.Dot(upperRotation * headSpan, up);
            float desiredLowerPitch = Mathf.Acos(Mathf.Clamp(requiredLowerUp / lowerRadius, -1f, 1f)) * Mathf.Rad2Deg;
            float lowerCorrection = Mathf.Clamp(desiredLowerPitch - lowerPitch, 0f, maximumLowerChange);
            if (lowerCorrection < .01f) return;

            Quaternion headRotation = proneHeadBone.rotation;
            Quaternion lowerRotation = Quaternion.AngleAxis(lowerCorrection, right);
            // Rotate the upper-body branch about the pelvis. Legs and their
            // solved ankle goals stay untouched; hip-to-spine length is fixed.
            balanceSpineBone.position = hip + lowerRotation * (balanceSpineBone.position - hip);
            balanceSpineBone.rotation = lowerRotation * balanceSpineBone.rotation;
            proneChestBone.rotation = Quaternion.AngleAxis(upperCorrection - lowerCorrection, right) *
                proneChestBone.rotation;
            // Keep the existing world-space gaze, including animated yaw/roll.
            proneHeadBone.rotation = headRotation;
        }

        private static float CrouchToeClearance(Transform ankle, Transform toe,
            float neutralDrop, float weight)
        {
            if (weight <= .001f || ankle == null || toe == null) return 0f;
            // The retargeted crouch plants the two soles at different angles.
            // Each offset is calibrated to the corresponding TacticalSoldier boot.
            return Mathf.Clamp(ankle.position.y - toe.position.y - neutralDrop, 0f, .060f) * weight;
        }

        private void RelaxRestArm(Transform upper, Transform forearm, Transform wrist,
            Vector3 outward, float weight)
        {
            if (upper == null || forearm == null || wrist == null) return;
            Vector3 upperTarget = -transform.up + outward * .13f + transform.forward * .045f;
            Vector3 forearmTarget = -transform.up + outward * .07f + transform.forward * .20f;
            EaseBoneDirection(upper, forearm, upperTarget, 29f * weight);
            EaseBoneDirection(forearm, wrist, forearmTarget, 30f * weight);
        }

        private void SwingFreeArm(Transform upper, Transform forearm, Transform wrist,
            Vector3 outward, float swing, float speedShare, float weight)
        {
            if (upper == null || forearm == null || wrist == null) return;
            float reach = Mathf.Lerp(.30f, .67f, speedShare);
            Vector3 forward = transform.forward;
            Vector3 down = -transform.up;
            Vector3 upperTarget = down + outward * .12f + forward * (swing * reach);
            float elbowFlex = Mathf.Lerp(.22f, .76f, speedShare) + swing * .21f;
            Vector3 forearmTarget = down * Mathf.Lerp(.88f, .49f, speedShare) +
                outward * .11f + forward * elbowFlex;
            EaseBoneDirection(upper, forearm, upperTarget, 65f * weight);
            EaseBoneDirection(forearm, wrist, forearmTarget, 76f * weight);
        }

        private static void EaseBoneDirection(Transform bone, Transform child,
            Vector3 desired, float maxAngle)
        {
            Vector3 direction = child.position - bone.position;
            if (direction.sqrMagnitude < .0001f) return;
            Quaternion delta = Quaternion.FromToRotation(direction, desired);
            bone.rotation = Quaternion.RotateTowards(Quaternion.identity, delta, maxAngle) * bone.rotation;
        }

        private float ForwardPitch(Vector3 boneSpan)
        {
            return Mathf.Atan2(Vector3.Dot(boneSpan, transform.forward),
                Vector3.Dot(boneSpan, transform.up)) * Mathf.Rad2Deg;
        }

        private static void RelaxWrist(Transform elbow, Transform wrist, Transform middle,
            float limit, float weight)
        {
            if (elbow == null || wrist == null || middle == null) return;
            Vector3 forearm = wrist.position - elbow.position;
            Vector3 palm = middle.position - wrist.position;
            if (forearm.sqrMagnitude < .0001f || palm.sqrMagnitude < .0001f) return;

            float excess = Vector3.Angle(forearm, palm) - limit;
            if (excess <= 0f) return;
            float correction = Mathf.Min(excess, 106f) * weight * Mathf.Deg2Rad;
            Vector3 aligned = Vector3.RotateTowards(palm.normalized, forearm.normalized,
                correction, 0f);
            wrist.rotation = Quaternion.FromToRotation(palm, aligned) * wrist.rotation;
        }

        private void RollGaitPalm(Transform wrist, Transform middle, Transform index,
            Transform little, Vector3 outward, float weight)
        {
            if (wrist == null || middle == null || index == null || little == null) return;
            Vector3 palmAxis = middle.position - wrist.position;
            if (palmAxis.sqrMagnitude < .0001f) return;
            palmAxis.Normalize();

            // Give both hands a small inward-facing palm roll as their arms
            // swing. Use the opposite outward vector for each hand.
            Vector3 thumbSide = Vector3.ProjectOnPlane(index.position - little.position, palmAxis);
            Vector3 target = Vector3.ProjectOnPlane(transform.up - outward * .38f, palmAxis);
            if (thumbSide.sqrMagnitude < .0001f || target.sqrMagnitude < .02f) return;
            float roll = Vector3.SignedAngle(thumbSide, target, palmAxis);
            wrist.rotation = Quaternion.AngleAxis(roll * weight, palmAxis) * wrist.rotation;
        }

        private void ReleaseAnimationGraph()
        {
            if (graph.IsValid()) graph.Destroy();
            graphReady = false;
            if (upperBodyMask != null) Destroy(upperBodyMask);
            upperBodyMask = null;
        }

        private void OnDestroy()
        {
#if UNITY_ANDROID && !UNITY_EDITOR || (UNITY_EDITOR && AARIS_ASYNC_FLIGHT_QA)
            androidClipGroups.Clear();
            androidNaturalClips = null;
#endif
            ReleaseAnimationGraph();
            if (runtimeSkin != null) Destroy(runtimeSkin);
            foreach (var material in realisticSkinMaterials.Values)
                if (material != null) Destroy(material);
            realisticSkinMaterials.Clear();
            if (placeholderRenderers != null)
                foreach (var renderer in placeholderRenderers)
                    if (IsLegacyPlaceholderRenderer(renderer)) renderer.enabled = true;
        }
    }
}
