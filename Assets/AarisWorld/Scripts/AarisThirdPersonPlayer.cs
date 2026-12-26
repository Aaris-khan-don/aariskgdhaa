using UnityEngine;

namespace Aaris.MapReview
{
    /// <summary>Grounded map inspection: saved human, terrain collisions and a shoulder view.</summary>
    // The default-order EventSystem delivers Jump before the motor consumes
    // it. Character presentation and the aerial camera still run afterwards.
    [DefaultExecutionOrder(20), DisallowMultipleComponent, RequireComponent(typeof(CharacterController))]
    public sealed class AarisThirdPersonPlayer : MonoBehaviour
    {
#if UNITY_EDITOR && ENABLE_MONO
        // First ground frame after a drop. Keep private member names compiler checked.
        internal static readonly string[] GroundEntryMethods =
        {
            nameof(ReadInput), nameof(IntegratePlanarStep), nameof(CheckFooting),
            nameof(HasWalkableGroundWithinStep)
        };
#endif

        [SerializeField] private Camera followCamera;
        [SerializeField] private Transform leftArm, rightArm, leftLeg, rightLeg;
        [SerializeField] private float walkSpeed = 4.2f, runSpeed = 6.5f;
        [Header("Battle Royale locomotion — metres per second")]
        [SerializeField, Min(0f)] private float unarmedSprintSpeed = 6.5f;
        [SerializeField, Min(0f)] private float armedSprintSpeed = 5.7f;
        [SerializeField, Min(0f)] private float crouchMoveSpeed = 2.4f;
        [SerializeField, Min(0f)] private float proneMoveSpeed = 1.1f;
        [SerializeField, Min(0f)] private float combatMoveSpeed = 2.0f;
        [SerializeField, Min(0f)] private float adsMoveSpeed = 2.2f;
        [SerializeField, Min(1f)] private float weaponTurnResponse = 17f;
        [SerializeField, Min(0.01f)] private float horizontalAcceleration = 13f;
        [SerializeField, Min(0.01f)] private float horizontalBraking = 19f;
        [Header("Jump, slope and third-person camera feel")]
        [SerializeField, Min(1.1f)] private float earlyJumpReleaseGravity = 1.65f;
        [SerializeField, Range(0.0f, 0.18f)] private float minimumJumpAscentSeconds = 0.09f;
        [SerializeField, Range(0f, 0.6f)] private float downhillProbeDistance = 0.32f;
        [SerializeField, Min(0.1f)] private float groundedDownVelocity = 5.5f;
        [SerializeField, Range(0.2f, 1f)] private float airborneSteering = 0.78f;
        [SerializeField, Range(0.05f, 0.6f)] private float stanceCameraBlendSeconds = 0.15f;
        [SerializeField] private float jumpHeight = 0.90f, gravity = 21.5f;
        [SerializeField] private float followDistance = 4.2f, pivotHeight = 1.45f;
        [SerializeField] private float lookSensitivity = 0.12f;
        [SerializeField] private float minLookPitch = -70f, maxLookPitch = 70f;
        [SerializeField] private float seaLevel = -38.07552f;
        [SerializeField] private AarisNearbyColliders nearbyColliders;
        private CharacterController controller;
        private struct TerrainTile
        {
            public Terrain terrain;
            public Vector3 origin, size;
        }
        private TerrainTile[] terrainTiles;
        // Layer 8 is reserved for the saved review player in TagManager and its prefab.
        private const int PlayerVisualLayer = 1 << 8;
        private const int WorldMask = Physics.DefaultRaycastLayers & ~PlayerVisualLayer;
        private Vector3 spawn, cameraVelocity, cameraTravel;
        private Vector3 inwardCameraStep;
        private float centeredUntil, treeRecoveryUntil;
        private Vector3 priorViewArm;
        private float treeStep;
        internal int TerrainSideHitFrame { get; private set; } = -1;
        private Quaternion spawnRotation;
        private Quaternion leftArmRest, rightArmRest, leftLegRest, rightLegRest;
        private float yaw, pitch = 12f, verticalVelocity, gait, lastGrounded = -10f, jumpUntil = -10f;
        private float pendingAerialYaw, pendingAerialPitch;
        private bool hasPendingAerialLook;
        private float uiScale = 1f, travelSpeed;
        private bool running, previousSimulateMouse, inputConfigured;
        private int moveFinger = -1, lookFinger = -1;
        internal int MoveFingerId => moveFinger;
        internal int LookFingerId => lookFinger;
        internal Vector2 LastLookPosition => lastLookPosition;
        internal AarisOfflineDrop Flight { get; set; }
        private Vector2 moveInput, lastLookPosition;
        private float pendingOrbitYaw, pendingOrbitPitch;
        internal bool HasPendingLook => pendingOrbitYaw != 0f || pendingOrbitPitch != 0f ||
            (fireDragFrame == Time.frameCount && pendingFireDrag.sqrMagnitude > 0f);
        private int fireDragFrame = -1, fireDragPointer = int.MinValue;
        private bool fireDragOwned;
        private Vector2 pendingFireDrag;
        private int coverDragFrame = -1;
        private Vector2 pendingCoverDrag;
        private bool backingUp;
#if UNITY_EDITOR
        // An Editor-only override drives the REAL CharacterController for
        // screenshot QA; it is absent from Android builds and normal input.
        private bool editorLocomotionQAEnabled;
        private Vector2 editorLocomotionQAInput;
        public void SetEditorLocomotionQAInput(Vector2 intent)
        {
            editorLocomotionQAInput = Vector2.ClampMagnitude(intent, 1f);
            editorLocomotionQAEnabled = true;
        }
        public void ClearEditorLocomotionQAInput()
        {
            editorLocomotionQAEnabled = false;
            editorLocomotionQAInput = Vector2.zero;
        }
#endif
        private Vector3 lastMouse;
        private Rect jumpButton, runButton, homeButton, reportButton, fpsButton;
        private bool showDiagnostics;
        private bool ShowDiagnostics => Debug.isDebugBuild && (showDiagnostics || !AarisBattleHUD.IsVisible);
        private float reportCopiedUntil;
        private Vector2 stickCenter, stickOrigin;
        private Rect stickZone;
        private GUIStyle buttonStyle, labelStyle;
        private Texture2D disc;
        private AarisBattleActions battle;
        private AarisWeaponInventory weaponInventory;
        private AarisCharacterVisual characterVisual;
        private float nextOptionalComponentRefresh;
        private Vector3 horizontalVelocity;
        private AarisWallContact wallContact;
        private float aerialCameraHandoffUntil = -10f;
        private float normalCameraFov;
        private float normalCameraFovTangent;
        // Cache only the player-visual bit: other camera layers may change during ADS.
        private int originalPlayerVisualMask;
        private bool playerVisualsHiddenForCamera;
        private float weaponAimFov = -1f;
        private float weaponCameraBlend, lensVelocity;
        // At 30 cm the raised hand covers a centred rival around 25 m.
        // Leave the reticle clear while retaining the same wall sweep.
        private const float HipShoulderOffset = 0.55f;
        private const float AdsShoulderOffset = 0.60f;
        private const float AdsFollowDistance = 1.55f;
        private const float CameraAimReferenceDistance = 40f;
        // Both offsets stay inside the player's capsule. The centre of the
        // optic follows the stance eye, including a steep uphill/downhill aim.
        private const float OpticForward = .12f, OpticRight = .06f;
        private Vector3 opticFocus;
        private Quaternion priorOrbit = Quaternion.identity;
        private Vector3 priorPivot;
        private bool usingOptic;
        // Camera recoil is a transient presentation offset, not a permanent
        // mutation of the player's base aim. Automatic fire can accumulate
        // climb while the same spring settles smoothly between bursts.
        private float recoilPitchOffset, recoilYawOffset;
        private float recoilPitchVelocity, recoilYawVelocity;
        private float recoilRecovery = 20f;
        private int recoilStepFrame = -1;
        private float sniperBreathPhase, sniperBreathBlend;
        private const float MaxRecoilPitchOffset = 10f;
        private const float MaxRecoilYawOffset = 4f;
        internal float PlanarSpeed => travelSpeed;
        internal float WeaponAimFov(AarisWeaponSpec weapon) =>
            AarisCombatFeel.AimFov(normalCameraFov, weapon);

        /// <summary>Single camera authority: scopes cannot fight sprint FOV.</summary>
        public void SetWeaponAimFov(float fov)
        {
            float nextFov = fov > 0f ? Mathf.Clamp(fov, 1f, normalCameraFov) : -1f;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!Mathf.Approximately(weaponAimFov, nextFov))
                AarisMobileStreamingFrameGate.ProtectInteraction(
                    AarisMobileStreamingFrameGate.FrameActivity.Scope, 2);
#endif
            if (nextFov > 0f && weaponAimFov <= 0f)
            {
                usingOptic = weaponInventory != null && weaponInventory.ActiveScopePower > 0;
                opticFocus = new Vector3(HipShoulderOffset, 0f, CameraAimReferenceDistance);
                if (usingOptic && followCamera != null)
                {
                    // Measure depth once while raising the sight. Preserve the
                    // point beneath the reticle as the view crosses the shoulder.
                    // No target reference, steering or repeated tracking ray.
                    Transform view = followCamera.transform;
                    var sight = new Ray(view.position, view.forward);
                    float reach = Mathf.Max(CameraAimReferenceDistance,
                        weaponInventory.Current.Spec.rangeMetres) + followDistance;
                    // Use the last rendered arm, even when a wall pushed it
                    // inward or the previous scope was still being lowered.
                    // A fixed 40 m convergence shifts a 480 m shot by >5 m.
                    Vector3 point = Physics.Raycast(sight, out RaycastHit hit, reach, WorldMask,
                        QueryTriggerInteraction.Ignore) ? hit.point : sight.GetPoint(reach);
                    Vector3 local = Quaternion.Inverse(priorOrbit) * (point - priorPivot);
                    if (local.z > 0f)
                    {
                        local.z = Mathf.Max(3f, local.z);
                        opticFocus = local;
                    }
                }
            }
            weaponAimFov = nextFov;
            if (nextFov <= 0f)
            {
                ResetScopeBreath();
                RestorePlayerCameraVisibility();
            }
        }

        public void ApplyWeaponRecoil(float pitchKick, float yawKick) =>
            ApplyWeaponRecoil(pitchKick, yawKick, 20f);

        internal void ApplyWeaponRecoil(float pitchKick, float yawKick, float recovery)
        {
            if (!isActiveAndEnabled || Time.timeScale <= 0f) return;
            // deltaTime belongs to the interval BEFORE this input. Settle
            // the previous impulse first, including after a long frame.
            AdvanceCameraRecovery(Mathf.Clamp(Time.deltaTime, 0f, .15f));
            // Kick is applied after the current shot trace, so the first
            // bullet follows the sight while subsequent automatic shots climb.
            // The player can still counter-steer because base pitch/yaw remain
            // independent from this transient camera offset.
            recoilPitchOffset = Mathf.Clamp(recoilPitchOffset +
                Mathf.Clamp(pitchKick, 0f, 20f), 0f, MaxRecoilPitchOffset);
            recoilYawOffset = Mathf.Clamp(recoilYawOffset +
                Mathf.Clamp(yawKick, -5f, 5f),
                -MaxRecoilYawOffset, MaxRecoilYawOffset);
            recoilRecovery = Mathf.Clamp(recovery, 8f, 40f);
            // A fresh shot interrupts the return stroke without touching
            // player-controlled base pitch/yaw.
            recoilPitchVelocity = Mathf.Max(0f, recoilPitchVelocity);
            recoilYawVelocity = 0f;
        }

        private void AdvanceCameraRecovery(float recoilDt)
        {
            int frame = Time.frameCount;
            if (recoilStepFrame == frame || recoilDt <= 0f) return;
            recoilStepFrame = frame;
            if (recoilPitchOffset == 0f && recoilYawOffset == 0f &&
                recoilPitchVelocity == 0f && recoilYawVelocity == 0f) return;
            AarisCombatFeel.StepSpring(ref recoilPitchOffset,
                ref recoilPitchVelocity, recoilRecovery, recoilDt);
            AarisCombatFeel.StepSpring(ref recoilYawOffset,
                ref recoilYawVelocity, recoilRecovery, recoilDt);
        }

        private void ResetScopeBreath()
        {
            sniperBreathPhase = sniperBreathBlend = 0f;
        }

        internal void ResetWeaponPresentation()
        {
            recoilPitchOffset = recoilYawOffset = 0f;
            recoilPitchVelocity = recoilYawVelocity = 0f;
            recoilRecovery = 20f;
            ResetScopeBreath();
        }
        // Skip repeated native limb Transform writes once the legacy fallback
        // has reached a grounded idle pose; motion and punch edges re-arm it.
        private bool legacyIdlePoseApplied;
        private float savedGroundStepOffset;
        private float smoothedEyeHeight, eyeHeightVelocity;
        private bool jumpButtonHeld;
        private float lastJumpStarted = -10f, protectedAscent;
        private float lastLanding = -10f;
        private float lastLandingImpactSpeed;
        // Only actual motor contact defines a meaningful landing.
        private float lastPhysicalGroundContact = -10f;
        public bool IsInAir => controller != null && !controller.isGrounded;
        public float LastLandingTime => lastLanding;
        public float LastLandingImpactSpeed => lastLandingImpactSpeed;
        public float LastJumpStartedTime => lastJumpStarted;
        internal bool HasBufferedJump => Time.unscaledTime <= jumpUntil;
        public Camera AimCamera => followCamera;
        internal float SprintTreeScale { get; private set; } = 1f;
        internal bool AimRequested => weaponAimFov > 0f;
        internal float AimPresentation => weaponCameraBlend;
        internal AarisNearbyColliders CombatCover => nearbyColliders;
        internal float AimLookScale
        {
            get
            {
                if (followCamera == null || normalCameraFovTangent <= 0f) return 1f;
                float currentFov = followCamera.fieldOfView;
                if (currentFov >= normalCameraFov) return 1f;
                // Translate the same swipe into similar screen-space motion
                // while the vertical field of view animates in or out.
                return Mathf.Tan(currentFov * .5f * Mathf.Deg2Rad) /
                    normalCameraFovTangent;
            }
        }
        // Presentation systems read the real motor ceilings instead of
        // duplicating magic speed constants that can drift out of sync.
        public float JogSpeedMetresPerSecond => walkSpeed;
        public float UnarmedSprintSpeedMetresPerSecond => unarmedSprintSpeed;
        public float ArmedSprintSpeedMetresPerSecond => armedSprintSpeed;
        public float HorizontalAccelerationMetresPerSecondSquared => horizontalAcceleration;
        public float HorizontalBrakingMetresPerSecondSquared => horizontalBraking;
        public float CombatMoveSpeedMetresPerSecond => combatMoveSpeed;

        // The original lightweight placeholder has articulated arm/leg pivots.
        // If an Android build cannot initialize the optional Humanoid rig,
        // never leave this visible fallback frozen in a horizontal T-pose
        // during the airplane / parachute sequence. Visuals only: no physics.
        internal void SetLegacyAerialPose(bool beneathCanopy)
        {
            // The aerial visual can change the limbs while the foot motor is off.
            // The next grounded Update must restore the idle pose once.
            legacyIdlePoseApplied = false;
            // Angles fold a horizontal legacy T-pose into a suspended,
            // riser-holding pose (or a slightly spread freefall posture).
            float armAngle = beneathCanopy ? 48f : -38f;
            if (leftArm != null)
                leftArm.localRotation = leftArmRest *
                    Quaternion.Euler(-10f, 0f, -armAngle);
            if (rightArm != null)
                rightArm.localRotation = rightArmRest *
                    Quaternion.Euler(-10f, 0f, armAngle);
            if (leftLeg != null)
                leftLeg.localRotation = leftLegRest * Quaternion.Euler(13f, 0f, -6f);
            if (rightLeg != null)
                rightLeg.localRotation = rightLegRest * Quaternion.Euler(-9f, 0f, 6f);
        }

        internal void RestoreLegacyAerialPose()
        {
            legacyIdlePoseApplied = false;
            if (leftArm != null) leftArm.localRotation = leftArmRest;
            if (rightArm != null) rightArm.localRotation = rightArmRest;
            if (leftLeg != null) leftLeg.localRotation = leftLegRest;
            if (rightLeg != null) rightLeg.localRotation = rightLegRest;
        }
        public bool IsAutoSprinting => running;
        // Healing must observe the sampled intent even when a wall prevents
        // displacement, or before the first sprint/jump Move resolves.
        internal bool HasLocomotionIntent => running || moveInput.sqrMagnitude > 0.04f ||
            jumpButtonHeld || Time.unscaledTime <= jumpUntil;

        public void CancelAutoSprint() => running = false;

        public void ToggleAutoSprint()
        {
            if (battle == null) battle = GetComponent<AarisBattleActions>();
            if (weaponInventory == null) weaponInventory = GetComponent<AarisWeaponInventory>();
            if (!running && weaponInventory != null && weaponInventory.Aiming) return;
            if (!running && battle != null && !battle.TryStand()) return;
            running = !running;
        }

        public void RequestJump()
        {
            if (battle == null) battle = GetComponent<AarisBattleActions>();
            // A crouched jump is one action, not two taps. Retain a valid
            // grounded timestamp across the CharacterController resize,
            // without granting an extra mid-air jump when there's no floor.
            if (battle != null && battle.Stance != AarisBattleActions.PlayerStance.Standing)
            {
                bool groundedBeforeStand = controller != null && controller.isGrounded;
                if (!battle.TryStandForJump()) return; // Closed ceilings still block.
                if (groundedBeforeStand) lastGrounded = Time.unscaledTime;
            }
            // Buffered jump survives a short resize/landing transition.
            jumpUntil = Time.unscaledTime + 0.20f;
            AarisMobileStreamingFrameGate.ProtectInteraction(
                AarisMobileStreamingFrameGate.FrameActivity.Input, 1);
        }

        public void SetJumpHeld(bool held)
        {
            jumpButtonHeld = held;
            if (held) RequestJump();
        }

        // A lost/cancelled finger is not a deliberate quick tap. Preserve the
        // normal release buffer, but revoke an unconsumed orphaned jump.
        internal void CancelJumpInput()
        {
            jumpButtonHeld = false;
            jumpUntil = -10f;
        }

        // Saved scenes may retain the previous slower serialized values.
        // Runtime gameplay uses one reviewed BR profile so motor speed,
        // animation cadence and traversal timing cannot drift by scene age.
        private void EnforceNaturalLocomotionPace()
        {
            walkSpeed = 4.2f;
            runSpeed = 6.5f;
            unarmedSprintSpeed = 6.5f;
            armedSprintSpeed = 5.7f;
            crouchMoveSpeed = 2.4f;
            proneMoveSpeed = 1.1f;
            combatMoveSpeed = 2.0f;
            adsMoveSpeed = 2.2f;
            // The old serialized 1.35m arc reads like an arcade hop on a
            // geared soldier. Keep enough clearance for BR traversal while
            // enforcing a compact, weighty ballistic profile in old scenes.
            jumpHeight = 0.90f;
            gravity = 21.5f;
            earlyJumpReleaseGravity = 1.65f;
            minimumJumpAscentSeconds = 0.09f;
        }

        private void Awake()
        {
            // The immediate-mode controls use explicit rectangles.
            useGUILayout = false;
            EnforceNaturalLocomotionPace();
            controller = GetComponent<CharacterController>();
            controller.minMoveDistance = 0f;
            controller.enableOverlapRecovery = true;
            controller.skinWidth = Mathf.Max(controller.skinWidth,
                Mathf.Clamp(controller.radius * .1f, .03f, .06f));
            // Resolve normal gameplay components once. Optional components added
            // later are still discovered by a bounded retry in Update.
            battle = GetComponent<AarisBattleActions>();
            weaponInventory = GetComponent<AarisWeaponInventory>();
            savedGroundStepOffset = controller.stepOffset;
            // The saved island has fixed tile bounds. Keep the native height
            // sample live, but avoid reading every tile's Transform and data
            // on every step and every alternative prone slide.
            Terrain[] terrains = Terrain.activeTerrains;
            terrainTiles = new TerrainTile[terrains.Length];
            for (int i = 0; i < terrains.Length; i++)
            {
                Terrain tile = terrains[i];
                TerrainData data = tile != null ? tile.terrainData : null;
                if (data == null) continue;
                terrainTiles[i] = new TerrainTile
                {
                    terrain = tile, origin = tile.transform.position, size = data.size
                };
            }
            if (followCamera == null) followCamera = Camera.main;
            if (followCamera == null) { enabled = false; Debug.LogError("Saved player camera is missing."); return; }
            normalCameraFov = followCamera.fieldOfView;
            normalCameraFovTangent = Mathf.Tan(normalCameraFov * .5f * Mathf.Deg2Rad);
            originalPlayerVisualMask = followCamera.cullingMask & PlayerVisualLayer;
            smoothedEyeHeight = pivotHeight;
            previousSimulateMouse = Input.simulateMouseWithTouches;
            Input.simulateMouseWithTouches = false;
            inputConfigured = true;
            // AarisMobileRuntime is the FPS authority when present (execution order -300).
            // Do not override a 30/60 FPS device setting from another Awake().
            if (FindFirstObjectByType<AarisMobileRuntime>() == null)
                Application.targetFrameRate = 60;
            if (nearbyColliders == null) nearbyColliders = FindFirstObjectByType<AarisNearbyColliders>();
            spawn = transform.position;
            spawnRotation = transform.rotation;
            lastPhysicalGroundContact = Time.unscaledTime;
            spawn.y = GroundHeight(spawn) + controller.skinWidth + 0.05f;
            controller.enabled = false;
            transform.position = spawn;
            controller.enabled = true;
            yaw = transform.eulerAngles.y;
            leftArmRest = leftArm != null ? leftArm.localRotation : Quaternion.identity;
            rightArmRest = rightArm != null ? rightArm.localRotation : Quaternion.identity;
            leftLegRest = leftLeg != null ? leftLeg.localRotation : Quaternion.identity;
            rightLegRest = rightLeg != null ? rightLeg.localRotation : Quaternion.identity;
            lastMouse = Input.mousePosition;
            PlaceCamera(true);
            // The saved player and any later player spawn use the same audio setup.
            if (GetComponent<AarisAudioDirector>() == null)
                gameObject.AddComponent<AarisAudioDirector>();
#if UNITY_ANDROID && !UNITY_EDITOR || (UNITY_EDITOR && AARIS_ASYNC_FLIGHT_QA)
            // AfterSceneLoad ran on the loading scene. Publish the aircraft
            // and its camera mask before the island's sceneLoaded callbacks
            // and the mobile renderer's early Start. Leave preview rigs alone.
            if (isActiveAndEnabled && gameObject.scene.path == AarisMatchLoading.WorldScenePath)
                AarisOfflineDrop.EnsureForPlayer(this);
#endif
        }

        // Recover gameplay systems when a player is added after the scene-load
        // callbacks. Reuse original components, motor, camera and map assets.
        private void Start()
        {
            if (!enabled) return;
            AarisBattleHUD.EnsureForPlayer(this);
            AarisWeaponHUD.EnsureForPlayer(this);
            AarisCombatFeedbackHUD.EnsureForPlayer(this);
            AarisWeaponLootWorld.EnsureForPlayer(this);
            AarisVehicleWorld.EnsureForPlayer(this);
            AarisRoadsideBikeScenery.EnsureForPlayer(this);
            AarisSettlementExpansion.EnsureForScene(gameObject.scene);
            AarisCharacterVisual.EnsureForPlayer(this);
            characterVisual = GetComponent<AarisCharacterVisual>();
            AarisOfflineDrop.EnsureForPlayer(this);
            AarisOfflineBRDirector.EnsureForPlayer(this);
            AarisTacticalAwareness.EnsureForPlayer(this);
            AarisOfflineTacticalHUD.EnsureForPlayer(this);
        }

        private void OnDestroy()
        {
            if (inputConfigured) Input.simulateMouseWithTouches = previousSimulateMouse;
            if (disc != null) Destroy(disc);
        }
        private void OnApplicationFocus(bool focus) { ClearInput(); lastMouse = Input.mousePosition; }
        private void OnApplicationPause(bool paused) { if (paused) ClearInput(); }
        private void ClearInput()
        {
            pendingOrbitYaw = pendingOrbitPitch = lensVelocity = 0f;
            pendingFireDrag = Vector2.zero;
            fireDragFrame = -1;
            fireDragOwned = false;
            ClearCoverDrag();
            backingUp = false;
            moveFinger = lookFinger = -1;
            moveInput = Vector2.zero;
            jumpUntil = -10f;
            jumpButtonHeld = false;
            running = false;
            horizontalVelocity = Vector3.zero;
            ResetWeaponPresentation();
            if (battle != null) battle.SetFireHeld(false);
        }

        internal void ClearInputForPanel()
        {
            ClearInput();
            if (battle != null) battle.InterruptForTacticalAction();
            CancelAutoSprint();
            lastMouse = Input.mousePosition;
        }

        private void Layout()
        {
            uiScale = Mathf.Clamp(Mathf.Min(Screen.width / 960f, Screen.height / 540f), 0.5f, 3f);
            Rect safe = AarisMobileHudStyle.SafeArea;
            float left = safe.xMin / uiScale + 12f;
            float right = safe.xMax / uiScale - 12f;
            float bottom = (Screen.height - safe.yMin) / uiScale - 12f;
            float top = (Screen.height - safe.yMax) / uiScale + 12f;
            stickCenter = new Vector2(left + 88f, bottom - 90f);
            stickZone = new Rect(left - 12f, bottom - 184f, 200f, 196f);
            jumpButton = new Rect(right - 76f, bottom - 78f, 76f, 72f);
            runButton = new Rect(right - 162f, bottom - 78f, 76f, 72f);
            homeButton = new Rect(left, top, 92f, 36f);
            reportButton = new Rect(right - 100f, top, 100f, 36f);
            fpsButton = new Rect(right - 212f, top, 100f, 36f);
        }
        // Keep the ring clear of the safe edges and nearby buttons even
        // when the real finger travels outside the original touch region.
        private Vector2 StickDisplayCenter => moveFinger < 0 ? stickCenter :
            new Vector2(Mathf.Clamp(stickOrigin.x, stickCenter.x - 20f, stickCenter.x + 24f),
                Mathf.Clamp(stickOrigin.y, stickCenter.y - 18f, stickCenter.y + 22f));
        internal Vector2 MoveStickScreenCenter
        {
            get
            {
                Vector2 center = StickDisplayCenter;
                return new Vector2(center.x * uiScale, Screen.height - center.y * uiScale);
            }
        }
        internal float MoveStickScreenScale => uiScale;
        internal Vector2 MoveStickInput => moveInput;

        private Vector2 ToGUI(Vector2 p) => new Vector2(p.x / uiScale, (Screen.height - p.y) / uiScale);
        private bool OverButton(Vector2 p) =>
            (!AarisBattleHUD.IsVisible && (jumpButton.Contains(p) || runButton.Contains(p))) ||
            (ShowDiagnostics && (homeButton.Contains(p) ||
                reportButton.Contains(p) || fpsButton.Contains(p)));
        private void PressButton(Vector2 p)
        {
            if (!AarisBattleHUD.IsVisible && jumpButton.Contains(p)) RequestJump();
            else if (!AarisBattleHUD.IsVisible && runButton.Contains(p)) ToggleAutoSprint();
            else if (homeButton.Contains(p)) ResetPlayer();
            else if (reportButton.Contains(p))
            {
                GUIUtility.systemCopyBuffer = AarisMobileRuntime.LatestReport;
                reportCopiedUntil = Time.unscaledTime + 2;
            }
            else if (fpsButton.Contains(p)) Application.targetFrameRate = Application.targetFrameRate == 60 ? 30 : 60;
        }
        // Rebase only the excess travel. After a long drag the first
        // reverse sample already slows the player. No frame-based filtering.
        internal static Vector2 FloatingStick(Vector2 point, ref Vector2 origin)
        {
            const float reach = 60f;
            Vector2 displacement = point - origin;
            if (displacement.sqrMagnitude > reach * reach)
            {
                displacement = Vector2.ClampMagnitude(displacement, reach);
                origin = point - displacement;
            }
            return StickIntent(displacement * (1f / reach));
        }

        // Suppress small thumb drift without filtering time or reducing the
        // usable range of the outer stick. Rejoin the original curve at 25%.
        internal static Vector2 StickIntent(Vector2 raw)
        {
            const float dead = 0.06f, inner = 0.25f;
            float squared = raw.sqrMagnitude;
            if (squared <= dead * dead) return Vector2.zero;
            if (squared >= inner * inner) return Vector2.ClampMagnitude(raw, 1f);
            float radius = Mathf.Sqrt(squared);
            return raw * ((radius - dead) * inner / ((inner - dead) * radius));
        }

        // Android can coalesce moves or repeat the last native delta. The
        // last position belongs to this finger only, so consume each pixel
        // once even if the packet reports zero displacement.
        internal static Vector2 MoveLook(Touch sample, ref Vector2 previous)
        {
            if (sample.phase != TouchPhase.Moved) return Vector2.zero;
            Vector2 travel = sample.position - previous;
            previous = sample.position;
            return travel;
        }

        // A short swipe may go straight from Began to Ended on a slow frame.
        // Only the previous owner may consume its final displacement. Some
        // devices repeat the last delta on lift at an unchanged position.
        internal static bool TryFinishLook(Touch sample, Vector2 previous, out Vector2 delta)
        {
            delta = sample.position - previous;
            // A coalesced lift can have a new absolute position and a zero
            // native delta. Consume only new travel from the owning finger.
            return sample.phase == TouchPhase.Ended && delta.sqrMagnitude > 0f &&
                (sample.deltaPosition.sqrMagnitude == 0f || Vector2.Dot(delta, sample.deltaPosition) > 0f);
        }

        // Displacement, not velocity. Identical fractions of a landscape screen
        // produce identical turns regardless of frame rate or render density.
        public static Vector2 SwipeDegrees(Vector2 pixels, int screenHeight)
        {
            float fraction = 1f / Mathf.Max(360, screenHeight);
            return new Vector2(pixels.x * (86.4f * fraction), pixels.y * (72f * fraction));
        }

        // Input (including a fire-button drag) arrives before Update commits
        // the lens change. Use the FOV this frame will display. Sampling last
        // frame's angle makes a drag jump during a 6x raise at low frame rates.
        private float SwipeLookScale(float dt)
        {
            if (followCamera == null || normalCameraFovTangent <= 0f) return 1f;
            float current = followCamera.fieldOfView;
            bool aiming = weaponAimFov > 0f;
            float target = aiming ? weaponAimFov : normalCameraFov;
            if (!aiming && current >= target) return 1f;
            float previewVelocity = lensVelocity;
            float rendered = StepLens(current, target, aiming, dt, ref previewVelocity);
            return Mathf.Min(1f, Mathf.Tan(rendered * .5f * Mathf.Deg2Rad) / normalCameraFovTangent);
        }

        private void Look(Vector2 delta)
        {
            // Match the airborne camera's device-independent drag response.
            // Keep the serialized sensitivity as a user-tunable multiplier.
            // Upward touch movement looks up in both gameplay phases.
            Vector2 turn = SwipeDegrees(delta, Screen.height) * (lookSensitivity / 0.12f);
            float scale = SwipeLookScale(Mathf.Clamp(Time.deltaTime, 0f, .15f));
            float yawStep = turn.x * scale;
            float pitchStep = turn.y * scale;
#if UNITY_ANDROID && !UNITY_EDITOR
            // Protect an equally fast on-screen turn at every magnification.
            if (turn.sqrMagnitude >= 36f)
                AarisMobileStreamingFrameGate.ProtectInteraction(
                    AarisMobileStreamingFrameGate.FrameActivity.Turn, 2);
#endif
            yaw += yawStep;
            if (Mathf.Abs(yaw) > 720f) yaw %= 360f;
            pendingOrbitYaw += yawStep;
            float previousPitch = pitch;
            pitch = Mathf.Clamp(pitch - pitchStep,
                minLookPitch, maxLookPitch);
            pendingOrbitPitch += pitch - previousPitch;
        }
        // A horizontal pan (or a one-pixel wobble) must not swallow a
        // vertical correction on Fire. Pick one displacement per axis,
        // favouring the dedicated look finger on ties. Never add two turns.
        internal static Vector2 ResolveAimDrag(Vector2 look, Vector2 fire)
        {
            if (Mathf.Abs(fire.x) > Mathf.Abs(look.x)) look.x = fire.x;
            if (Mathf.Abs(fire.y) > Mathf.Abs(look.y)) look.y = fire.y;
            return look;
        }

        // EventSystem runs before this motor. Wait for this frame's look
        // sample only when there is another camera finger to reconcile.
        public void ForwardLookDelta(Vector2 pixels) => ForwardLookDelta(pixels, int.MinValue);
        internal void ForwardLookDelta(Vector2 pixels, int pointerId)
        {
            if (!isActiveAndEnabled || pixels.sqrMagnitude < 0.0001f ||
                AarisTacticalAwareness.BlocksPlayerInput(transform)) return;
            if (fireDragFrame != Time.frameCount)
            {
                fireDragFrame = Time.frameCount;
                fireDragOwned = false;
                pendingFireDrag = Vector2.zero;
            }
            // One active owner at a time, not one owner for the entire
            // frame. A valid release may hand off to a second Fire thumb
            // or WALL without discarding the first owner's real travel.
            if (fireDragOwned && fireDragPointer != pointerId) return;
            fireDragOwned = true;
            fireDragPointer = pointerId;
            if (lookFinger >= 0) pendingFireDrag += pixels;
            else Look(pixels);
        }

        internal void ReleaseForwardLookOwner(int pointerId)
        {
            if (fireDragFrame == Time.frameCount && fireDragOwned &&
                fireDragPointer == pointerId) fireDragOwned = false;
        }

        // While shooting, let a wall finger aim only if the other look
        // controls rested. uGUI can dispatch these fingers in either order.
        internal void QueueCoverDrag(Vector2 pixels)
        {
            if (coverDragFrame != Time.frameCount) pendingCoverDrag = Vector2.zero;
            coverDragFrame = Time.frameCount;
            pendingCoverDrag += pixels;
        }

        internal void ClearCoverDrag() => coverDragFrame = -1;

        private void ApplyTouchLook(Vector2 travel)
        {
            int frame = Time.frameCount;
            if (fireDragFrame == frame)
            {
                travel = ResolveAimDrag(travel, pendingFireDrag);
                pendingFireDrag = Vector2.zero;
            }
            if (coverDragFrame == frame)
            {
                if (travel.sqrMagnitude == 0f && fireDragFrame != frame)
                    travel = pendingCoverDrag;
                ClearCoverDrag();
            }
            if (travel.sqrMagnitude > 0f) Look(travel);
        }

        private void ReadInput()
        {
            Layout();
            if (AarisTacticalAwareness.BlocksPlayerInput(transform))
            {
                lastMouse = Input.mousePosition;
                return;
            }
            if (Debug.isDebugBuild && Input.GetKeyDown(KeyCode.F10)) showDiagnostics = !showDiagnostics;
            ReadPointerInput(Input.touchCount);
            if (Input.GetKeyDown(KeyCode.Space)) RequestJump();
            // TrySetStance alone cancels auto-run after a successful low-stance change.
            // Rejected transitions (e.g. prone while airborne) preserve sprint intent.
            if (Input.GetKeyDown(KeyCode.C) && battle != null) battle.ToggleCrouch();
            if (Input.GetKeyDown(KeyCode.Z) && battle != null) battle.ToggleProne();
            // E belongs to weapon pickup. Auto-sprint uses T, avoiding a
            // simultaneous sprint toggle when exchanging guns.
            if (Input.GetKeyDown(KeyCode.T)) ToggleAutoSprint();
            if (battle != null && Input.GetKeyDown(KeyCode.LeftControl)) battle.SetFireHeld(true);
            if (battle != null && Input.GetKeyUp(KeyCode.LeftControl)) battle.SetFireHeld(false);
            // F belongs exclusively to vehicle DRIVE (never reset player).
            if (Input.GetKeyDown(KeyCode.H)) ResetPlayer();
        }

        private void ReadPointerInput(int touchCount)
        {
            Vector2 freeLook = Vector2.zero;
            // On some Android devices a finger can disappear from the touch
            // snapshot without a delivered Ended event (navigation gesture,
            // app interruption, multi-finger cancel). Recover each authority
            // independently; an absent joystick must not keep the player
            // moving and an absent look finger must not freeze camera swipes.
            if (touchCount > 0 && (moveFinger >= 0 || lookFinger >= 0))
            {
                bool movePresent = moveFinger < 0;
                bool lookPresent = lookFinger < 0;
                for (int i = 0; i < touchCount; i++)
                {
                    Touch finger = AarisHudButton.FrameTouch(i);
                    if (lookFinger >= 0 && finger.fingerId == lookFinger &&
                        TryFinishLook(finger, lastLookPosition, out Vector2 finalDelta))
                    {
                        freeLook = finalDelta;
                    }
                    // A new contact reusing a lost finger ID must pass HUD
                    // capture again instead of inheriting the old gesture.
                    if (finger.phase == TouchPhase.Began || finger.phase == TouchPhase.Ended ||
                        finger.phase == TouchPhase.Canceled) continue;
                    if (finger.fingerId == moveFinger) movePresent = true;
                    if (finger.fingerId == lookFinger) lookPresent = true;
                }
                if (!movePresent) { moveFinger = -1; moveInput = Vector2.zero; }
                if (!lookPresent) lookFinger = -1;
            }
            for (int i = 0; i < touchCount; i++)
            {
                Touch t = AarisHudButton.FrameTouch(i);
                // Ended contacts were reconciled above, before this frame's
                // acquisitions, regardless of the order of the touch array.
                if (t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled) continue;
                if (t.phase != TouchPhase.Began && t.fingerId != moveFinger && t.fingerId != lookFinger)
                    continue;
                Vector2 p = ToGUI(t.position);
                if (t.phase == TouchPhase.Began)
                {
                    // Test real buttons before the floating activation area.
                    // The decorative ring itself never owns a pointer.
                    if (AarisBattleHUD.CapturesScreenPosition(t.position, includeStick: false) ||
                        AarisWeaponHUD.CapturesScreenPosition(t.position) ||
                        AarisTacticalAwareness.CapturesScreenPosition(t.position) ||
                        AarisOfflineTacticalHUD.CapturesScreenPosition(t.position) ||
                        AarisVehicleHUD.CapturesEnter(t.position)) continue;
                    if (OverButton(p)) { PressButton(p); continue; }
                    if (stickZone.Contains(p) || (p - stickCenter).sqrMagnitude < 110f * 110f)
                    {
                        if (moveFinger != -1) continue;
                        moveFinger = t.fingerId;
                        stickOrigin = p;
                    }
                    else
                    {
                        if (lookFinger == -1 && p.x > Screen.width / uiScale * 0.4f)
                        {
                            lookFinger = t.fingerId;
                            lastLookPosition = t.position;
                        }
                    }
                }
                if (moveFinger == t.fingerId)
                {
                    Vector2 intent = FloatingStick(p, ref stickOrigin);
                    moveInput = new Vector2(intent.x, -intent.y);
                }
                else if (lookFinger == t.fingerId && t.phase == TouchPhase.Moved)
                {
                    Vector2 travel = MoveLook(t, ref lastLookPosition);
                    freeLook += travel;
                }
            }
            if (touchCount == 0)
            {
                moveFinger = lookFinger = -1;
                moveInput = new Vector2((Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow) ? 1f : 0f)
                    - (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow) ? 1f : 0f),
                    (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow) ? 1f : 0f)
                    - (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow) ? 1f : 0f));
                Vector3 mouse = Input.mousePosition;
                Vector2 gui = ToGUI(mouse);
                if (Input.GetMouseButtonDown(0) && OverButton(gui)) PressButton(gui);
                else if (Input.GetMouseButton(0) && (gui - stickCenter).sqrMagnitude < 110f * 110f)
                    moveInput = Vector2.ClampMagnitude(new Vector2(gui.x - stickCenter.x, stickCenter.y - gui.y) / 68f, 1f);
                if (Input.GetMouseButton(1)) Look(mouse - lastMouse);
                lastMouse = mouse;
            }
            ApplyTouchLook(freeLook);
        }

        // Integrate extra release gravity over only the part of this frame
        // between minimum take-off time and apex. The rest of the frame has
        // ordinary gravity, including on a slow phone. Return mean speed
        // correction so the controller still performs just one Move.
        internal static float ShortJumpCorrection(float speed, float gravity, float multiplier,
            float remaining, float dt, ref float endSpeed)
        {
            bool minimumAscentElapsed = remaining < dt;
            if (!minimumAscentElapsed || speed <= gravity * remaining) return 0f;
            float duration = Mathf.Min(dt - remaining,
                (speed - gravity * remaining) / (gravity * multiplier));
            float extraLoss = gravity * (multiplier - 1f) * duration;
            endSpeed -= extraLoss;
            return -extraLoss * (dt - remaining - .5f * duration) / dt;
        }

        private void Update()
        {
            // Avoid native component searches on every Android frame when
            // optional battle/weapon scripts are absent in a map-only scene.
            // Late-added components still become available within one second.
            if ((battle == null || weaponInventory == null) &&
                Time.unscaledTime >= nextOptionalComponentRefresh)
            {
                nextOptionalComponentRefresh = Time.unscaledTime + 1f;
                if (battle == null) battle = GetComponent<AarisBattleActions>();
                if (weaponInventory == null) weaponInventory = GetComponent<AarisWeaponInventory>();
            }
            AarisBattleHUD.ReconcileBeforeMotor(this);
            ReadInput();
#if UNITY_EDITOR
            if (editorLocomotionQAEnabled) moveInput = editorLocomotionQAInput;
#endif
            // Do not silently discard elapsed time on 10–20 FPS phones.
            // A 50ms cap previously made a character at 10 FPS move at
            // HALF speed. Cap only exceptional >150ms hitches for safety.
            float dt = Mathf.Clamp(Time.deltaTime, 0f, 0.15f);
            if (dt <= 0f) return;
            float now = Time.unscaledTime;
            // CharacterController.isGrounded reflects the PREVIOUS Move.
            // Single movement authority retains short coyote/buffer windows.
            // Keep the prior Move's real contact separate from the predictive
            // downhill support probe. A near-ground probe can assist walking,
            // but it must not suppress the first actual landing event.
            bool previousMoveGrounded = controller.isGrounded;
            // Sliding off a step can report Below and upward travel together.
            // Only real support on the way down can re-arm a launch.
            if (verticalVelocity > 0f) previousMoveGrounded = false;
            if (previousMoveGrounded) lastPhysicalGroundContact = now;
            // A downhill support prediction can reduce the motor's falling speed
            // before Move reports actual contact. Keep the pre-probe descent
            // speed for the one-shot visual/audio landing impact only.
            float preSupportFallSpeed = Mathf.Max(0f, -verticalVelocity);
            bool wasGrounded = previousMoveGrounded;
            // Both downhill checks run before Move, so a missed support sweep
            // cannot acquire different geometry later in this same frame.
            // Reuse the negative result instead of repeating an expensive
            // Physics.SphereCast on every airborne frame.
            bool downhillProbeChecked = false;
            if (!wasGrounded && verticalVelocity <= 0f &&
                now - lastJumpStarted > 0.18f)
            {
                downhillProbeChecked = true;
                wasGrounded = HasWalkableGroundWithinStep();
            }
            if (wasGrounded)
            {
                // A speculative downhill sweep helps the capsule follow steps,
                // but cannot refresh coyote time or authorize a buffered jump
                // until a real CharacterController.Move touches the floor.
                if (previousMoveGrounded) lastGrounded = now;
                if (verticalVelocity < 0f) verticalVelocity = -groundedDownVelocity;
            }
            bool launchJump = now <= jumpUntil && now - lastGrounded <= 0.15f;
            // A prone/crouched capsule must not jump through walls or ceilings.
            // Stand only when clearance permits; keep a single motor authority.
            if (launchJump && battle != null && !battle.TryStandForJump())
            {
                launchJump = false;
                jumpUntil = -10f;
            }
            if (launchJump)
            {
                verticalVelocity = Mathf.Sqrt(2f * gravity * jumpHeight);
                lastJumpStarted = now;
                protectedAscent = minimumJumpAscentSeconds;
                AarisMobileStreamingFrameGate.ProtectInteraction(
                    AarisMobileStreamingFrameGate.FrameActivity.Input, 1);
                jumpUntil = lastGrounded = -10f;
            }

            // CharacterController.stepOffset is for grounded stair traversal.
            // Applying it while rising in a jump may snap the capsule up
            // the edge of a wall. Restore the selected stance's step height
            // as soon as a grounded Move succeeds.
            float groundedStep = battle != null
                ? battle.GroundStepOffset : savedGroundStepOffset;
            // Falling is not grounded: a downward velocity by itself must NOT
            // enable stair climbing in mid-air. Predictive support is already
            // included in wasGrounded; real contact restores stepOffset below.
            float requestedStep = !launchJump && wasGrounded
                ? groundedStep : 0f;
            // Stance and jump transitions still apply immediately; stable
            // frames avoid reconfiguring the native CharacterController.
            if (!Mathf.Approximately(controller.stepOffset, requestedStep))
                controller.stepOffset = requestedStep;

            // Sole controller motor: no extra movement component or double
            // gravity. Touch, keyboard and auto-sprint use one intent pipeline.
            if (running && moveInput.y < -0.25f) running = false;
            // Shooting while grounded switches to combat gait. In a jump the
            // previous running momentum is already in horizontalVelocity;
            // do not erase sprint intent merely because Fire is held mid-air.
            // Landing restores the standard slower grounded combat gait.
            bool airborneIntent = launchJump || !wasGrounded;
            if (battle != null && battle.FireHeld && !airborneIntent) running = false;
            bool isAiming = weaponInventory != null && weaponInventory.Aiming;
            if (isAiming) running = false;
            bool sprinting = (running || Input.GetKey(KeyCode.LeftShift)) &&
                !isAiming && (battle == null || !battle.FireHeld || airborneIntent);
            // Holding Shift while crouched/prone must not silently force
            // a stand transition or apply sprint speed under low ceilings.
            if (sprinting && battle != null &&
                battle.MovementStance != AarisBattleActions.PlayerStance.Standing)
                sprinting = false;
            Vector2 intent = moveInput;
            if (running && intent.sqrMagnitude < 0.04f) intent = Vector2.up;
            // Sprint requires forward intent: strafe/backpedal must not run
            // at full forward pace even when Shift is held on Android/desktop.
            if (sprinting && (intent.y <= 0.25f ||
                intent.y < Mathf.Abs(intent.x) * 0.5f))
                sprinting = false;

            Quaternion heading = Quaternion.Euler(0f, yaw, 0f);
            Vector3 wish = heading *
                new Vector3(intent.x, 0f, intent.y);
            wish = Vector3.ClampMagnitude(wish, 1f);

            float speed = sprinting
                ? (battle != null && battle.IsArmed ? armedSprintSpeed : unarmedSprintSpeed)
                : walkSpeed;
            if (battle != null && !sprinting)
            {
                if (battle.MovementStance == AarisBattleActions.PlayerStance.Crouching) speed = crouchMoveSpeed;
                else if (battle.MovementStance == AarisBattleActions.PlayerStance.Prone) speed = proneMoveSpeed;
                else if (battle.FireHeld) speed = combatMoveSpeed;
            }
            // ADS is deliberate combat movement, not a sprint. Crouch and
            // prone stay slower; no hidden second transform/movement motor.
            if (isAiming) speed = Mathf.Min(speed, adsMoveSpeed);
            // Backpedalling is deliberately shorter/steadier than forward
            // motion in every stance; retain analogue stick magnitude.
            if (intent.y < 0f)
                speed *= Mathf.Lerp(1f, 0.78f, Mathf.Clamp01(-intent.y));

            Vector3 desiredVelocity = wish * speed;
            Vector3 stepVelocity = IntegratePlanarStep(desiredVelocity, airborneIntent, dt);
            // On a stance change, do not let sprint inertia carry a prone or
            // crouched capsule faster than its authored movement ceiling.
            if (battle != null && battle.MovementStance != AarisBattleActions.PlayerStance.Standing)
            {
                horizontalVelocity = Vector3.ClampMagnitude(horizontalVelocity, speed);
                stepVelocity = Vector3.ClampMagnitude(stepVelocity, speed);
            }
            // Reuse an actual native side contact, with no speculative cast or
            // second Move. Remove only intent into a tall wall; the remaining
            // tangent keeps open corners responsive. Low stair risers never
            // enter this path and keep the normal stepOffset behavior.
            if (wasGrounded && !launchJump && wallContact.TryNormal(stepVelocity, out Vector3 wallNormal))
            {
                stepVelocity = Vector3.ProjectOnPlane(stepVelocity, wallNormal);
                if (Vector3.Dot(horizontalVelocity, wallNormal) < 0f)
                    horizontalVelocity = Vector3.ProjectOnPlane(horizontalVelocity, wallNormal);
            }
            Vector3 moveStart = transform.position;
            Vector3 allowed = CheckFooting(moveStart, stepVelocity, dt);
            if (!allowed.Equals(stepVelocity)) horizontalVelocity = allowed;

            // Resolve the intended facing now, but do not apply it until
            // CharacterController.Move has settled the actual position.
            // When prone, checking a turn at the OLD position before moving
            // can let the horizontal head/feet footprint enter a wall corner.
            bool combatFacing = battle != null && battle.IsArmed &&
                (isAiming || battle.FireHeld);
            Quaternion nextFacing = transform.rotation;
            bool turnAfterMove = false;
            if (combatFacing)
            {
                nextFacing = Quaternion.Slerp(transform.rotation, heading,
                    1f - Mathf.Exp(-weaponTurnResponse * dt));
                turnAfterMove = true;
            }

            // Releasing Jump early shortens the arc; holding it gives the
            // designed full height without any second gravity controller.
            bool jumpingHeld = jumpButtonHeld || Input.GetKey(KeyCode.Space);
            float previousVerticalVelocity = verticalVelocity;
            verticalVelocity = Mathf.Max(verticalVelocity - gravity * dt, -40f);

            // A short support sweep reduces floating when downhill terrain
            // drops away between frames. Skip while ascending from a jump.
            if (!downhillProbeChecked && !wasGrounded && !launchJump &&
                verticalVelocity <= 0f && now - lastJumpStarted > 0.16f &&
                downhillProbeDistance > 0f)
            {
                float radius = Mathf.Max(0.07f, controller.radius - controller.skinWidth);
                Vector3 feet = transform.TransformPoint(
                    controller.center + Vector3.down * (controller.height * 0.5f - radius));
                Vector3 start = feet + Vector3.up * 0.04f;
                if (Physics.SphereCast(start, radius, Vector3.down,
                    out RaycastHit support, downhillProbeDistance + 0.04f,
                    WorldMask, QueryTriggerInteraction.Ignore) &&
                    support.normal.y >= Mathf.Cos(controller.slopeLimit * Mathf.Deg2Rad))
                {
                    verticalVelocity = Mathf.Min(verticalVelocity, -groundedDownVelocity);
                }
            }

            // Trapezoidal displacement integration yields the same jump
            // apex at 10, 30 and 120 FPS under constant acceleration,
            // unlike end-velocity Euler which lost ~1/3 jump height at 10 FPS.
            float verticalStepSpeed = (previousVerticalVelocity + verticalVelocity) * 0.5f;
            if (previousVerticalVelocity > 0f && !jumpingHeld)
                verticalStepSpeed += ShortJumpCorrection(previousVerticalVelocity, gravity,
                    earlyJumpReleaseGravity, protectedAscent, dt, ref verticalVelocity);
            protectedAscent = Mathf.Max(0f, protectedAscent - dt);
            CollisionFlags flags = controller.Move(
                (allowed + Vector3.up * verticalStepSpeed) * dt);
            cameraTravel = transform.position - moveStart;
            cameraTravel.y = 0f;
            if ((flags & CollisionFlags.Above) != 0 && verticalVelocity > 0f)
                verticalVelocity = 0f;
            if (verticalVelocity > 0f) flags &= ~CollisionFlags.Below;
            if ((flags & CollisionFlags.Below) != 0)
            {
                // Record touchdown only when Move really contacts ground.
                // The downhill probe may have set wasGrounded=true *before*
                // Move; using that prediction hid land poses and impact audio.
                if (!previousMoveGrounded && !launchJump &&
                    now - lastPhysicalGroundContact >= 0.12f)
                {
                    lastLanding = now;
                    // Real contact, not a downhill support prediction, drives the pose.
                    lastLandingImpactSpeed = Mathf.Max(preSupportFallSpeed,
                        Mathf.Max(0f, -verticalVelocity));
                }
                lastPhysicalGroundContact = now;
                lastGrounded = now;
                if (verticalVelocity < 0f) verticalVelocity = -groundedDownVelocity;
                if (!Mathf.Approximately(controller.stepOffset, groundedStep))
                    controller.stepOffset = groundedStep;
            }
            // Use resolved movement rather than input intent for body facing.
            // A capsule sliding sideways along a wall must face that actual
            // travel direction, and a blocked player must not pivot into cover.
            // Keep camera-facing aim/fire as its separate, authoritative path.
            Vector3 velocity = controller.velocity;
            // Retain reverse through the braking part of a step. Otherwise
            // releasing the stick turns a retreating body around at rest.
            if (intent.y < -.05f) backingUp = true;
            else if (backingUp && (sprinting || velocity.x * velocity.x + velocity.z * velocity.z <= .0025f ||
                     Vector3.Dot(velocity, heading * Vector3.forward) >= 0f))
                backingUp = false;
            if (!combatFacing)
            {
                Vector3 resolvedPlanarVelocity = new Vector3(velocity.x, 0f, velocity.z);
                if (resolvedPlanarVelocity.sqrMagnitude > 0.0025f)
                {
                    nextFacing = Quaternion.Slerp(transform.rotation,
                        TravelFacing(resolvedPlanarVelocity, heading, backingUp),
                        1f - Mathf.Exp(-14f * dt));
                    turnAfterMove = true;
                }
            }
            // Test prone clearance at the position the capsule actually reached
            // after sliding, collisions and landing—not the prior frame's origin.
            // Standing and crouched turns do not incur any extra physics query.
            if (turnAfterMove)
            {
                if (battle != null) nextFacing = battle.LimitStanceTurn(nextFacing, dt);
                transform.rotation = nextFacing;
            }
            travelSpeed = new Vector2(velocity.x, velocity.z).magnitude;
            AnimateWalk(dt);

            float targetFov = weaponAimFov > 0f ? weaponAimFov :
                normalCameraFov + (sprinting && travelSpeed > 3.7f ? 3f : 0f);
            if (followCamera != null)
            {
                float currentFov = followCamera.fieldOfView;
                float nextFov = StepLens(currentFov, targetFov, weaponAimFov > 0f, dt, ref lensVelocity);
                if (nextFov != currentFov) followCamera.fieldOfView = nextFov;
                // Use this frame's actual lens, including the return from sprint
                // into ADS. Never compensate the magnified part of that move.
                SprintTreeScale = AarisMobileWorldBudget.SprintScale(
                    normalCameraFov, normalCameraFovTangent, nextFov);
            }
        }

        private static float StepLens(float currentFov, float targetFov, bool aiming,
            float dt, ref float velocity)
        {
            float fovError = targetFov - currentFov;
            if (Mathf.Abs(fovError) > 0.001f)
            {
                // Keep the final step below a tenth of a percent even at 6x.
                if (Mathf.Abs(fovError) <= 0.1f && Mathf.Abs(fovError) <= targetFov * .001f)
                {
                    velocity = 0f;
                    return targetFov;
                }
                return AarisCombatFeel.AdvanceLens(currentFov, targetFov, aiming, dt, ref velocity);
            }
            velocity = 0f;
            return currentFov;
        }

        private static Quaternion TravelFacing(Vector3 resolvedPlanarVelocity, Quaternion heading, bool reverse)
        {
            Quaternion along = Quaternion.LookRotation(resolvedPlanarVelocity);
            if (!reverse) return along;
            // A backwards stick should play the reversed walk/crawl, not
            // spin the character 180 degrees. Retain tangent facing on a
            // wall slide and blend into a camera-facing retreat on diagonals.
            float retreat = -Vector3.Dot(along * Vector3.forward, heading * Vector3.forward);
            float weight = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.15f, .64f, retreat));
            return Quaternion.Slerp(along, heading, weight);
        }

        private Vector3 IntegratePlanarStep(Vector3 desiredVelocity, bool airborneIntent, float dt)
        {
            float response = desiredVelocity.sqrMagnitude < 0.001f
                ? horizontalBraking : horizontalAcceleration;
            float brakingSeconds = 0f;
            // A grounded 180-degree direction change is a braking pivot,
            // not a full-speed run through the opposite gait. Decelerate
            // before accelerating back; preserve existing air steering.
            if (!airborneIntent && desiredVelocity.sqrMagnitude > 0.001f &&
                Vector3.Dot(horizontalVelocity, desiredVelocity) < -0.05f)
            {
                response = Mathf.Max(response, horizontalBraking);
                // Split the step where motion stops opposing the new input.
                // A long reversal frame must not use braking strength to
                // accelerate in the new direction for the rest of the frame.
                Vector3 change = desiredVelocity - horizontalVelocity;
                float fraction = -Vector3.Dot(horizontalVelocity, desiredVelocity) /
                    Vector3.Dot(change, desiredVelocity);
                brakingSeconds = change.magnitude * fraction / response;
            }
            // Takeoff already uses airborne intent even when the previous
            // CharacterController.Move was grounded. Preserve launch momentum
            // from the very first jump frame, including low-FPS touch release.
            if (airborneIntent)
            {
                // Ground braking is intentionally strong for precise mobile
                // controls, but applying it in mid-air erases a sprint-jump's
                // momentum as soon as the joystick is released. Air steering
                // remains responsive without allowing a mid-air instant stop.
                float airResponseScale = desiredVelocity.sqrMagnitude < 0.001f
                    ? Mathf.Min(airborneSteering, 0.18f)
                    : Mathf.Min(airborneSteering, 0.45f);
                response *= airResponseScale;
            }
            if (brakingSeconds > 0f && brakingSeconds < dt)
            {
                Vector3 braking = AdvanceVelocity(desiredVelocity, response, brakingSeconds);
                Vector3 accelerating = AdvanceVelocity(desiredVelocity, horizontalAcceleration, dt - brakingSeconds);
                return Vector3.Lerp(accelerating, braking, brakingSeconds / dt);
            }
            return AdvanceVelocity(desiredVelocity, response, dt);
        }

        // Store the end velocity for the next frame. Move the capsule at the
        // mean velocity, integrating only the ramp up to the target and then
        // cruising (or resting) for the remaining fraction of the step.
        private Vector3 AdvanceVelocity(Vector3 target, float response, float dt)
        {
            return IntegrateVelocity(ref horizontalVelocity, target, response, dt);
        }

        // Share the same start/ramp/cruise integral with canopy steering.
        internal static Vector3 IntegrateVelocity(ref Vector3 horizontalVelocity,
            Vector3 target, float response, float dt)
        {
            Vector3 start = horizontalVelocity;
            if (dt <= 0f || response <= 0f) return start;
            float changeSquared = (target - start).sqrMagnitude;
            if (changeSquared == 0f) return start;
            float maxChange = response * dt;
            if (changeSquared < maxChange * maxChange)
            {
                horizontalVelocity = target;
                float rampFraction = Mathf.Sqrt(changeSquared) / maxChange;
                return target + (start - target) * (.5f * rampFraction);
            }
            horizontalVelocity = Vector3.MoveTowards(start, target, maxChange);
            return (start + horizontalVelocity) * .5f;
        }

        // Test the exact displacement sent to Move, including the last
        // fraction of a braking step when the terminal velocity is zero.
        private Vector3 CheckFooting(Vector3 start, Vector3 horizontalVelocity, float dt)
        {
            if (horizontalVelocity.sqrMagnitude > 0.000001f)
            {
                Vector3 candidate = start + horizontalVelocity * dt;
                if (Mathf.Abs(candidate.x) > 975f || Mathf.Abs(candidate.z) > 975f ||
                    !SafeFooting(candidate)) return Vector3.zero;
                if (battle != null && !battle.CanAdvanceProne(candidate, horizontalVelocity))
                    return ProneWallSlide(horizontalVelocity, dt);
            }
            return horizontalVelocity;
        }

        private void AnimateWalk(float dt)
        {
            // The imported Humanoid already owns visible limb animation. Avoid
            // rotating four hidden placeholder limbs every frame on 2 GB phones.
            // Keep the native fallback fully animated if the rig import fails.
            if (characterVisual != null && characterVisual.HasWorkingHumanoid)
            {
                legacyIdlePoseApplied = false; // Re-arm fallback if the rig unloads.
                return;
            }
            // A fully stationary fallback rig needs ONE final rest-pose write,
            // not four Transform writes every frame for minutes at 60 FPS.
            // Keep walking, airborne limbs and the full punch envelope live.
            float secondsSincePunch = battle != null
                ? Time.time - battle.LastPunchTime : float.PositiveInfinity;
            bool punchAnimating = secondsSincePunch >= 0f && secondsSincePunch <= 0.36f;
            bool settled = travelSpeed < 0.01f && controller.isGrounded && !punchAnimating;
            if (settled && legacyIdlePoseApplied) return;
            legacyIdlePoseApplied = settled;
            gait += travelSpeed * dt * 2.8f;
            float amplitude = Mathf.Clamp01(travelSpeed / runSpeed) * 36f;
            if (!controller.isGrounded) amplitude *= 0.2f;
            float angle = Mathf.Sin(gait) * amplitude;
            if (leftArm != null) leftArm.localRotation = leftArmRest * Quaternion.Euler(-angle, 0f, 0f);
            if (rightArm != null)
            {
                float punch = 0f;
                if (battle != null)
                {
                    float t = (Time.time - battle.LastPunchTime) / 0.36f;
                    if (t >= 0f && t <= 1f) punch = Mathf.Sin(t * Mathf.PI) * 78f;
                }
                rightArm.localRotation = rightArmRest * Quaternion.Euler(angle - punch, 0f, 0f);
            }
            if (leftLeg != null) leftLeg.localRotation = leftLegRest * Quaternion.Euler(angle, 0f, 0f);
            if (rightLeg != null) rightLeg.localRotation = rightLegRest * Quaternion.Euler(-angle, 0f, 0f);
        }
        private void OnControllerColliderHit(ControllerColliderHit hit)
        {
            float step = battle != null ? battle.GroundStepOffset : savedGroundStepOffset;
            wallContact.Record(hit, controller, step);
        }

        private bool HasWalkableGroundWithinStep()
        {
            if (downhillProbeDistance <= 0f || controller == null) return false;
            float radius = Mathf.Max(.07f, controller.radius - controller.skinWidth);
            Vector3 footSphere = transform.TransformPoint(
                controller.center + Vector3.down * (controller.height * .5f - radius));
            Vector3 start = footSphere + Vector3.up * .04f;
            if (!Physics.SphereCast(start, radius, Vector3.down, out RaycastHit hit,
                downhillProbeDistance + .04f, WorldMask, QueryTriggerInteraction.Ignore))
                return false;
            return hit.normal.y >= Mathf.Cos(controller.slopeLimit * Mathf.Deg2Rad) &&
                hit.distance <= downhillProbeDistance + .04f;
        }

        // Slide only along already requested movement, never drift sideways
        // without input. Prone clearance and terrain are rechecked for each
        // alternative; solid doors/walls and shorelines remain impassable.
        private Vector3 ProneWallSlide(Vector3 velocity, float dt)
        {
            Vector3 side = transform.right * Vector3.Dot(velocity, transform.right);
            Vector3 ahead = transform.forward * Vector3.Dot(velocity, transform.forward);
            Vector3 first = side.sqrMagnitude >= ahead.sqrMagnitude ? side : ahead;
            Vector3 second = side.sqrMagnitude >= ahead.sqrMagnitude ? ahead : side;
            for (int i = 0; i < 2; i++)
            {
                Vector3 test = (i == 0 ? first : second) * .8f;
                if (test.sqrMagnitude < .0001f) continue;
                Vector3 next = transform.position + test * dt;
                if (Mathf.Abs(next.x) <= 975f && Mathf.Abs(next.z) <= 975f &&
                    SafeFooting(next) && battle.CanAdvanceProne(next, test))
                    return test;
            }
            return Vector3.zero;
        }

        private float GroundHeight(Vector3 position)
        {
            float ground = seaLevel - 10f;
            foreach (TerrainTile tile in terrainTiles)
            {
                Vector3 origin = tile.origin, size = tile.size;
                if (position.x < origin.x || position.x > origin.x + size.x ||
                    position.z < origin.z || position.z > origin.z + size.z) continue;
                Terrain t = tile.terrain;
                if (t != null && t.terrainData != null)
                    // Terrain.SampleHeight returns the sampled height relative to
                    // the tile's transform. All native tiles start at Y=-120;
                    // use absolute world Y for ocean and safe-footing tests.
                    ground = Mathf.Max(ground, origin.y + t.SampleHeight(position));
            }
            return ground;
        }
        private bool SafeFooting(Vector3 position)
        {
            if (GroundHeight(position) >= seaLevel + 0.35f) return true;
            // Terrain may be underwater beneath a solid quay, ramp or bridge.
            // Query only near the feet so a roof overhead cannot masquerade as support.
            // The stepOffset is temporarily zero during jumps. Keep the
            // original ground-probe range when moving over bridge steps.
            float rise = savedGroundStepOffset + 0.1f;
            if (!Physics.Raycast(position + Vector3.up * rise, Vector3.down, out RaycastHit support,
                rise + jumpHeight + 0.5f, WorldMask, QueryTriggerInteraction.Ignore)) return false;
            return support.point.y >= seaLevel + 0.35f
                && support.normal.y >= Mathf.Cos(controller.slopeLimit * Mathf.Deg2Rad);
        }
        private Vector3 CameraClearanceStep(Vector3 travel, Vector3 arm, Vector3 shoulderAxis, float dt)
        {
            // A free-look turn can sweep the shoulder into a trunk even with
            // the stick released. Include the spring settling after a swipe,
            // while leaving a stationary view and vertical bob alone.
            if (travel.sqrMagnitude <= .000001f &&
                Mathf.Abs(Vector3.Dot(cameraVelocity, shoulderAxis)) <= .01f)
                return Vector3.zero;
            float offset = Vector3.Dot(arm, shoulderAxis);
            if (offset <= .05f || offset > HipShoulderOffset + .1f) return Vector3.zero;
            return -shoulderAxis * Mathf.Min(offset, 12f * dt);
        }

        private Vector3 ObstructionSafe(Vector3 pivot, Vector3 target)
        {
            Vector3 delta = target - pivot;
            float length = delta.magnitude;
            if (length < 0.01f) return target;
            if (!CameraBlocked(pivot, delta, length, out RaycastHit hit)) return target;
            float allowed = Mathf.Clamp(hit.distance - wallGap, 0f, length);
            bool terrainSide = Mathf.Abs(hit.normal.y) < .35f && hit.collider is TerrainCollider;
            if (terrainSide) TerrainSideHitFrame = Time.frameCount;
            // A trunk grazing the shoulder can pull the view forward by
            // several metres in one frame. Only on a large, sideways terrain
            // hit while walking or turning, try one step towards the centre.
            // The alternate arm must clear the same full sweep and padding.
            // A second graze on the way back to the shoulder can cost only
            // 86 cm, still a visible snap even after avoiding the first hit.
            if (length - allowed > .5f && inwardCameraStep.sqrMagnitude > .0001f &&
                Vector3.Dot(inwardCameraStep, hit.normal) > .05f && terrainSide)
            {
                Vector3 shifted = delta + inwardCameraStep;
                if (!CameraBlocked(pivot, shifted, shifted.magnitude, out _))
                {
                    centeredUntil = Time.unscaledTime + ShoulderRetrySeconds;
                    return pivot + shifted;
                }
            }
            // Continuing a turn can sweep the entire centreline into a
            // trunk. Pull in along the previous view while the new ray is
            // blocked. Test that shorter arm from the CURRENT pivot too.
            // The old camera position is never assumed safe after movement.
            if (treeStep > 0f && terrainSide)
            {
                treeRecoveryUntil = Time.unscaledTime + .45f;
                float oldLength = priorViewArm.magnitude;
                float shorter = oldLength - treeStep;
                if (shorter > allowed && oldLength <= followDistance + 1f)
                {
                    Vector3 retreat = priorViewArm * (shorter / oldLength);
                    if (!CameraBlocked(pivot, retreat, shorter, out _))
                        return pivot + retreat;
                }
            }
            return pivot + delta * (allowed / length);
        }

        private const float wallGap = 0.08f;
        private const float ShoulderRetrySeconds = .8f;

        private bool KeepCameraCentered(Vector3 pivot, Vector3 wanted, float now)
        {
            if (centeredUntil <= 0f) return false;
            if (now < centeredUntil) return true;

            // The player can stop beside the tree before the hold expires.
            // Test the complete shoulder path once before releasing the
            // spring. The rendered arm still gets its own sweep every frame.
            Vector3 arm = wanted - pivot;
            float length = arm.magnitude;
            if (length > .5f && CameraBlocked(pivot, arm, length, out RaycastHit hit) &&
                length - hit.distance + wallGap > .5f && hit.collider is TerrainCollider)
            {
                centeredUntil = now + ShoulderRetrySeconds;
                return true;
            }
            centeredUntil = 0f;
            return false;
        }

        private static bool CameraBlocked(Vector3 pivot, Vector3 delta, float length, out RaycastHit hit)
        {
            // Closest-hit query avoids a full, unordered hit buffer in dense forest.
            // A 12-cm minimum can place the camera BEHIND a wall whose
            // nearest contact is only a few centimetres from the pivot.
            // Zero is safe: the near-clip player layer already hides itself.
            Vector3 direction = delta / length;
            // Test through the padding ahead of the smoothed point. If the
            // hit is just past that point but inside the gap, omitting it lets
            // the spring advance and then snap back on alternating frames.
            return Physics.SphereCast(pivot, 0.18f, direction, out hit,
                length + wallGap, WorldMask, QueryTriggerInteraction.Ignore);
        }
        // Prone/crouched cameras can be forced inside the player's own mesh by
        // nearby terrain or walls. Hide only the local player layer while the
        // obstruction actually compresses the camera, without modifying the
        // FBX, materials, world LODs or the normal third-person appearance.
        private void UpdatePlayerNearClipVisibility(Vector3 pivot, Vector3 cameraPosition)
        {
            if (followCamera == null || originalPlayerVisualMask == 0) return;
            // Magnified ADS uses this camera's world image and a thin UI rim.
            // Hide the local gun/body layer so it cannot obscure that opening;
            // restore only its saved bit, preserving other camera-layer owners.
            bool magnifiedAds = weaponInventory != null &&
                weaponInventory.Aiming && weaponInventory.ActiveScopePower >= 2;
            float hideDistance = magnifiedAds ? 1.15f : 0.85f;
            float restoreDistance = magnifiedAds ? 1.35f : 1.25f;
            float boundary = playerVisualsHiddenForCamera ? restoreDistance : hideDistance;
            bool hide = magnifiedAds || (usingOptic && weaponAimFov > 0f) ||
                (cameraPosition - pivot).sqrMagnitude < boundary * boundary;
            if (hide == playerVisualsHiddenForCamera) return;
            int mask = followCamera.cullingMask;
            followCamera.cullingMask = hide
                ? mask & ~PlayerVisualLayer
                : (mask & ~PlayerVisualLayer) | originalPlayerVisualMask;
            playerVisualsHiddenForCamera = hide;
        }

        internal void RestorePlayerCameraVisibility()
        {
            if (!playerVisualsHiddenForCamera || followCamera == null) return;
            // The aerial and vehicle systems share this Camera. Never leave
            // the player's visual layer hidden after walking control stops.
            followCamera.cullingMask =
                (followCamera.cullingMask & ~PlayerVisualLayer) | originalPlayerVisualMask;
            playerVisualsHiddenForCamera = false;
        }

        private void OnDisable()
        {
            SprintTreeScale = 1f;
            // Flight, vehicles, scene transitions and unexpected component
            // deactivation all relinquish the same movement/touch authority.
            // Otherwise a held jump or old joystick finger can survive while
            // Update is disabled and reactivate after control returns.
            ClearInput();
            RestorePlayerCameraVisibility();
            cameraTravel = Vector3.zero;
            centeredUntil = treeRecoveryUntil = 0f;
            weaponCameraBlend = 0f;
            usingOptic = false;
            lensVelocity = 0f;
            wallContact = default;
            aerialCameraHandoffUntil = -10f;
        }

        // Looking up by 14 degrees on the full 4.2 m orbit put a standing
        // camera just 43 cm above level ground, inside the grass. Move along
        // the same sight line so the reticle and shoulder share their origin.
        // Ease into the limit with a continuous slope before the wall sweep.
        internal static float UpwardOrbitDistance(float distance, float forwardY)
        {
            const float onset = .40f, band = .15f;
            float excess = forwardY * distance - onset;
            if (excess <= 0f) return distance;
            return (onset + band * excess / (band + excess)) / forwardY;
        }

        private void PlaceCamera(bool instant)
        {
            Vector3 travel = cameraTravel;
            cameraTravel = Vector3.zero;
            float swipe = pendingOrbitYaw;
            float verticalSwipe = pendingOrbitPitch;
            pendingOrbitYaw = pendingOrbitPitch = 0f;
            if (followCamera == null) return;
            float recoilDt = Mathf.Clamp(Time.deltaTime, 0f, 0.15f);
            // SmoothDamp with zero delta can poison its velocity with NaN.
            // Pause freezes the rendered pose; explicit handoffs can still snap.
            if (!instant && (Time.timeScale <= 0f || recoilDt <= 0f)) return;
            float targetEyeHeight = battle != null ? battle.CameraEyeHeight : pivotHeight;
            if (instant)
            {
                smoothedEyeHeight = targetEyeHeight;
                eyeHeightVelocity = 0f;
            }
            else
            {
                smoothedEyeHeight = Mathf.SmoothDamp(smoothedEyeHeight,
                    targetEyeHeight, ref eyeHeightVelocity, stanceCameraBlendSeconds,
                    // Match the motor's bounded real frame time. Capping at 50 ms
                    // made stance camera transitions take twice as long at 10 FPS,
                    // leaving the view above the crouched/prone player's head.
                    Mathf.Infinity, recoilDt);
            }
            // A downward camera spring must not leave its pivot above the
            // real shrinking capsule while the player enters low cover.
            if (battle != null && smoothedEyeHeight > battle.MaximumCameraEyeHeight)
            {
                smoothedEyeHeight = battle.MaximumCameraEyeHeight;
                eyeHeightVelocity = Mathf.Min(0f, eyeHeightVelocity);
            }
            Vector3 pivot = transform.position + Vector3.up * smoothedEyeHeight;
            // Give real landings a tiny sense of body weight without adding
            // procedural shake, another physics probe or any aim-authority
            // change. The camera follows the same impact event already used
            // by animation/audio and recovers within a quarter second.
            if (!instant)
            {
                float landingAge = Time.unscaledTime - lastLanding;
                if (landingAge >= 0f && landingAge < 0.24f)
                {
                    float landingWeight = Mathf.InverseLerp(
                        1.5f, 10f, lastLandingImpactSpeed);
                    if (landingWeight > 0.001f)
                    {
                        float landingPhase = landingAge / 0.24f;
                        float cameraDip = Mathf.Sin(Mathf.PI * landingPhase) *
                            Mathf.Lerp(0.008f, 0.05f, landingWeight);
                        pivot += Vector3.down * cameraDip;
                    }
                }
            }
            // Exact damped springs retain category-specific settling without
            // frame-dependent Euler steps or an extra camera/update component.
            if (!instant) AdvanceCameraRecovery(recoilDt);
            bool sniperAim = weaponInventory != null &&
                weaponInventory.CanShowCombatReticle && weaponInventory.Aiming &&
                weaponInventory.Current.Spec.category == "Sniper";
            float breathPitch = 0f, breathYaw = 0f;
            if (sniperAim && !instant)
            {
                sniperBreathBlend = Mathf.Lerp(sniperBreathBlend,
                    1f, 1f - Mathf.Exp(-8f * recoilDt));
                sniperBreathPhase = (sniperBreathPhase + recoilDt * 2.2f) % (Mathf.PI * 2f);
                float stability = battle != null ? battle.WeaponRecoilMultiplier : 1f;
                float breath = .045f * stability * sniperBreathBlend;
                breathPitch = Mathf.Sin(sniperBreathPhase) * breath;
                breathYaw = Mathf.Sin(sniperBreathPhase + .7f) * breath * .65f;
            }
            else ResetScopeBreath();
            float cameraPitch = Mathf.Clamp(pitch - recoilPitchOffset + breathPitch,
                minLookPitch, maxLookPitch);
            float cameraYaw = yaw + recoilYawOffset + breathYaw;
            Quaternion orbit = Quaternion.Euler(cameraPitch, cameraYaw, 0f);
            // ADS changes the shoulder framing as well as its existing FOV.
            // Use the explicit aim state: iron sights also need a clear
            // shoulder view even though they do not show an optical ring.
            float targetCameraBlend = weaponAimFov > 0f ? 1f : 0f;
            weaponCameraBlend = instant ? targetCameraBlend : Mathf.Lerp(
                weaponCameraBlend, targetCameraBlend, 1f - Mathf.Exp(-12f * recoilDt));
            if (Mathf.Abs(weaponCameraBlend - targetCameraBlend) < 0.0005f)
                weaponCameraBlend = targetCameraBlend;
            float distance = Mathf.Lerp(followDistance,
                Mathf.Min(followDistance, AdsFollowDistance), weaponCameraBlend);
            float shoulderOffset = Mathf.Lerp(HipShoulderOffset,
                AdsShoulderOffset, weaponCameraBlend);
            Vector3 shoulderAxis = orbit * Vector3.right;
            Vector3 shoulder = pivot + shoulderAxis * shoulderOffset;
            Vector3 sightLine = orbit * Vector3.forward;
            distance = UpwardOrbitDistance(distance, sightLine.y);
            Vector3 wanted = shoulder - sightLine * distance;
            Vector3 aimReference = shoulder +
                sightLine * CameraAimReferenceDistance;
            if (usingOptic)
            {
                // Let the existing position spring carry the whole raise.
                // Cascading the shoulder blend and that spring would leave
                // the camera behind the actor after the lens has zoomed.
                if (weaponAimFov > 0f)
                    wanted = pivot + sightLine * OpticForward + shoulderAxis * OpticRight;
                aimReference = pivot + orbit * opticFocus;
                if (weaponAimFov <= 0f && weaponCameraBlend == 0f) usingOptic = false;
            }
            // The follow spring must not integrate a whole multi-second Android
            // app hitch in one rendered frame. Use the same bounded delta as
            // stance/character presentation; instant camera handoffs still
            // bypass smoothing and snap to their verified location.
            bool landingHandoff = !instant && Time.unscaledTime < aerialCameraHandoffUntil &&
                weaponAimFov <= 0f && (battle == null || !battle.FireHeld);
            // Iron sights shorten the shoulder arm but still sweep past
            // trunks. Only the forward optic pose leaves that orbit.
            bool shoulderView = !instant && !landingHandoff && !usingOptic;
            if (!shoulderView) centeredUntil = treeRecoveryUntil = 0f;
            // Let the existing spring finish the move past the trunk. The
            // sight reference remains at the intended shoulder throughout.
            if (KeepCameraCentered(pivot, wanted, Time.unscaledTime))
                wanted -= shoulderAxis * shoulderOffset;
            // Carry both axes through the same frame. Otherwise vertical
            // swipes leave the boom behind the sight and it drifts on lift.
            // Keep the original arm for the blocked-tree retreat below.
            Vector3 carried = followCamera.transform.position + travel;
            priorViewArm = carried - pivot;
            Vector3 orbitTravel = Vector3.zero;
            // A swipe rotates the current arm immediately. Keep the landing
            // spring for the remaining distance back from the canopy.
            Quaternion turn = Quaternion.identity;
            if (!instant && (swipe != 0f || verticalSwipe != 0f))
            {
                turn = Quaternion.Euler(0f, swipe, 0f);
                if (verticalSwipe != 0f)
                    turn = Quaternion.AngleAxis(verticalSwipe, shoulderAxis) * turn;
                Vector3 rotatedArm = turn * priorViewArm;
                orbitTravel = rotatedArm - priorViewArm;
                carried = pivot + rotatedArm;
                cameraVelocity = turn * cameraVelocity;
            }
            Vector3 next = instant ? wanted : Vector3.SmoothDamp(
                carried, wanted, ref cameraVelocity,
                landingHandoff ? .21f : 0.07f, Mathf.Infinity, recoilDt);
            // At touchdown the glide rig is several metres behind the hip
            // orbit. Bound only its recentering, before the wall sweep. Never
            // cap player travel, collision avoidance or an active aim input.
            if (landingHandoff)
                next = Vector3.MoveTowards(carried, next, 21f * Mathf.Min(.05f, recoilDt));
            // Sweep the position this frame will actually render. A clear
            // orbit target can still leave the smoothed camera behind a wall
            // during a turn. A collision also stops the spring pushing into it.
            treeStep = shoulderView ? 14f * recoilDt : 0f;
            // Limit the rebound as the trunk leaves the orbit. Clamp before
            // the final sweep so a new obstacle always wins immediately.
            if (shoulderView && Time.unscaledTime < treeRecoveryUntil)
                next = Vector3.MoveTowards(carried, next, treeStep);
            Vector3 preCollision = next;
            inwardCameraStep = shoulderView
                ? CameraClearanceStep(travel + orbitTravel, next - pivot, shoulderAxis, recoilDt)
                : Vector3.zero;
            next = ObstructionSafe(pivot, next);
            treeStep = 0f;
            if ((next - preCollision).sqrMagnitude > 0.00000001f)
                cameraVelocity = Vector3.zero;
            UpdatePlayerNearClipVisibility(pivot, next);
            Quaternion rotation = Quaternion.LookRotation(aimReference - next, Vector3.up);
            if (landingHandoff)
                rotation = Quaternion.Slerp(turn * followCamera.transform.rotation, rotation,
                    1f - Mathf.Exp(-17f * recoilDt));
            priorOrbit = orbit;
            priorPivot = pivot;
            followCamera.transform.SetPositionAndRotation(next, rotation);
        }
        private void LateUpdate()
        {
            PlaceCamera(false);
            if (battle != null) battle.FireAfterCamera();
        }

        /// <summary>
        /// Restore sole on-foot movement authority after a real aerial touchdown.
        /// Refresh cached yaw/gravity/camera AND reset the HOME point to the landing spot.
        /// This is deliberately not an extra motor and never teleports the player.
        /// </summary>
        /// <summary>
        /// Preserve flight camera direction across motor ownership changes.
        /// Keeping the original no-argument touchdown API also lets older
        /// scene/controller callers continue using their default look.
        /// </summary>
        public void PrepareAerialCameraHandoff(float lookYaw, float lookPitch)
        {
            pendingAerialYaw = lookYaw;
            pendingAerialPitch = lookPitch;
            hasPendingAerialLook = true;
        }

        internal void CarryLandingSwipe(float yawDelta, float previousPitch)
        {
            // Resume already set the target angles. Only rotate the carried
            // camera arm and aim, using ground-space pitch at both endpoints.
            pendingOrbitYaw = yawDelta;
            pendingOrbitPitch = pitch - Mathf.Clamp(previousPitch, minLookPitch, maxLookPitch);
        }

        internal void ContinueAerialMove(Touch steering, Vector2 offset)
        {
            // Flight uses local Y-up units. Ground uses scaled GUI Y-down
            // units. Reconcile this ID in ReadInput before applying movement.
            Layout();
            moveFinger = steering.fingerId;
            stickOrigin = ToGUI(steering.position) - new Vector2(offset.x, -offset.y);
        }

        internal void ContinueAerialLook(int fingerId, Vector2 lastPosition)
        {
            // Resume from the last consumed pixel. ReadInput still checks
            // for missing, canceled and reused finger IDs before moving.
            lookFinger = fingerId;
            lastLookPosition = lastPosition;
        }

        public void ResumeFromAerialDrop() => ResumeFromAerialDrop(0f);

        internal void ResumeFromAerialDrop(float landingImpactSpeed)
        {
            if (controller == null) controller = GetComponent<CharacterController>();
            if (controller == null) return;
            bool blendLandingCamera = hasPendingAerialLook && landingImpactSpeed > 0f;
            yaw = hasPendingAerialLook ? pendingAerialYaw : transform.eulerAngles.y;
            pitch = hasPendingAerialLook
                ? Mathf.Clamp(pendingAerialPitch, minLookPitch, maxLookPitch) : 12f;
            hasPendingAerialLook = false;
            spawn = transform.position;
            spawnRotation = transform.rotation;
            horizontalVelocity = Vector3.zero;
            verticalVelocity = -groundedDownVelocity;
            lastPhysicalGroundContact = lastGrounded = Time.unscaledTime;
            // Keep the air motor's impact through the first grounded Move,
            // which usually reports a much slower support recontact.
            lastLanding = landingImpactSpeed > 0f ? lastGrounded : -10f;
            lastLandingImpactSpeed = landingImpactSpeed;
            lastJumpStarted = jumpUntil = -10f;
            travelSpeed = gait = 0f;
            legacyIdlePoseApplied = false;
            backingUp = false;
            running = jumpButtonHeld = false;
            moveFinger = lookFinger = -1;
            moveInput = Vector2.zero;
            wallContact = default;
            controller.stepOffset = battle != null ? battle.GroundStepOffset : savedGroundStepOffset;
            cameraVelocity = Vector3.zero;
            if (followCamera != null) followCamera.fieldOfView = normalCameraFov;
            SprintTreeScale = 1f;
            weaponAimFov = -1f;
            weaponCameraBlend = 0f;
            usingOptic = false;
            lensVelocity = 0f;
            ResetWeaponPresentation();
            lastMouse = Input.mousePosition;
            // Start the normal locomotion immediately. Only the shared camera
            // eases out of the wider glide framing on a real touchdown.
            aerialCameraHandoffUntil = blendLandingCamera ? Time.unscaledTime + .48f : -10f;
            if (!blendLandingCamera) PlaceCamera(true);
        }

        /// <summary>
        /// Release the previous weapon scope before the vehicle camera takes
        /// ownership. Also reuse on exit so there is no zoomed chase/orbit
        /// frame even when the ADS target was already cleared by inventory.
        /// </summary>
        public void PrepareVehicleCameraHandoff()
        {
            SprintTreeScale = 1f;
            ResetWeaponPresentation();
            weaponAimFov = -1f;
            weaponCameraBlend = 0f;
            usingOptic = false;
            lensVelocity = 0f;
            if (followCamera != null &&
                !Mathf.Approximately(followCamera.fieldOfView, normalCameraFov))
                followCamera.fieldOfView = normalCameraFov;
        }

        /// <summary>Release the vehicle chase camera back to the walking motor.</summary>
        public void ResetCameraAfterVehicle()
        {
            wallContact = default;
            aerialCameraHandoffUntil = -10f;
            // Clear any stale left/right finger IDs captured before entering
            // the car; a held arrow must not turn into an on-foot joystick.
            ClearInput();
            // The disabled foot motor retains its pre-drive vertical speed.
            // Restore a grounded baseline only AFTER the vehicle controller
            // has verified a real floor and enabled the CharacterController.
            horizontalVelocity = Vector3.zero;
            verticalVelocity = -groundedDownVelocity;
            lastPhysicalGroundContact = lastGrounded = Time.unscaledTime;
            lastLanding = -10f;
            lastLandingImpactSpeed = 0f;
            lastJumpStarted = jumpUntil = -10f;
            travelSpeed = gait = 0f;
            legacyIdlePoseApplied = false;
            yaw = transform.eulerAngles.y;
            controller.stepOffset = battle != null
                ? battle.GroundStepOffset : savedGroundStepOffset;
            cameraVelocity = Vector3.zero;
            PrepareVehicleCameraHandoff();
            lastMouse = Input.mousePosition;
            PlaceCamera(true);
        }
        private void ResetPlayer()
        {
            controller.enabled = false;
            transform.SetPositionAndRotation(spawn, spawnRotation);
            if (nearbyColliders != null) nearbyColliders.RefreshNow();
            controller.enabled = true;
            verticalVelocity = -2f; yaw = spawnRotation.eulerAngles.y; pitch = 12f;
            horizontalVelocity = Vector3.zero;
            running = false;
            if (battle != null) { battle.SetFireHeld(false); battle.TryStand(); }
            if (weaponInventory != null) weaponInventory.CancelAim();
            controller.stepOffset = battle != null
                ? battle.GroundStepOffset : savedGroundStepOffset;
            lastGrounded = -10f; gait = travelSpeed = 0f;
            legacyIdlePoseApplied = false;
            lastJumpStarted = lastLanding = -10f;
            lastLandingImpactSpeed = 0f;
            if (followCamera != null) followCamera.fieldOfView = normalCameraFov;
            SprintTreeScale = 1f;
            weaponAimFov = -1f;
            weaponCameraBlend = 0f;
            usingOptic = false;
            lensVelocity = 0f;
            cameraVelocity = Vector3.zero;
            ClearInput(); PlaceCamera(true);
        }

        private void OnGUI()
        {
            if (AarisTacticalAwareness.BlocksPlayerInput(transform)) return;
            bool fallback = !AarisBattleHUD.IsVisible;
            if (Event.current.type != EventType.Repaint || (!fallback && !ShowDiagnostics)) return;
            if (buttonStyle == null)
            {
                buttonStyle = new GUIStyle(GUI.skin.box) { fontSize = 17, alignment = TextAnchor.MiddleCenter };
                labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true };
                disc = new Texture2D(64, 64, TextureFormat.RGBA32, false);
                Color[] pixels = new Color[64 * 64];
                for (int y = 0; y < 64; y++) for (int x = 0; x < 64; x++)
                    pixels[y * 64 + x] = (new Vector2(x - 31.5f, y - 31.5f)).sqrMagnitude < 31f * 31f ? Color.white : Color.clear;
                disc.SetPixels(pixels); disc.Apply(false, true);
            }
            Matrix4x4 matrix = GUI.matrix; Color oldColor = GUI.color;
            GUI.matrix = Matrix4x4.Scale(new Vector3(uiScale, uiScale, 1f));
            if (fallback)
            {
                GUI.color = new Color(0.13f, 0.13f, 0.13f, 0.48f);
                Vector2 center = StickDisplayCenter;
                GUI.DrawTexture(new Rect(center.x - 76f, center.y - 76f, 152f, 152f), disc);
                GUI.color = new Color(0.94f, 0.94f, 0.94f, 0.88f);
                Vector2 knob = center + new Vector2(moveInput.x, -moveInput.y) * 44f;
                GUI.DrawTexture(new Rect(knob.x - 28f, knob.y - 28f, 56f, 56f), disc);
                GUI.color = Color.white;
                GUI.Box(jumpButton, "JUMP", buttonStyle);
                GUI.Box(runButton, running ? "RUN: ON" : "WALK", buttonStyle);
            }
            if (ShowDiagnostics)
            {
                GUI.Box(homeButton, "HOME", buttonStyle);
                GUI.Box(reportButton, Time.unscaledTime < reportCopiedUntil ? "COPIED" : "REPORT", buttonStyle);
                GUI.Box(fpsButton, Application.targetFrameRate == 60 ? "60 FPS" : "30 FPS", buttonStyle);
                GUI.Label(new Rect(homeButton.xMax + 12f, homeButton.y, 420f, 44f),
                    "Move: left stick  |  Look: drag right  |  Human height: 1.78 m", labelStyle);
            }
            GUI.matrix = matrix; GUI.color = oldColor;
        }
    }
}
