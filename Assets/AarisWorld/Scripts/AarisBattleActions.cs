using System.Collections.Generic;
using UnityEngine;

namespace Aaris.MapReview
{
    // A player probe can hit a single triangle while the rest of a boot,
    // sleeve or coat panel spans its edge. Reuse only the confirmed tile.
    // Mesh floors, outside points and holes retain the physics plane.
    internal struct AarisContactTile
    {
        private TerrainCollider tile;
        private TerrainData data;
        private Vector3 origin;
        private float inverseX, inverseZ;
        private int cells;

        internal void Bind(Collider hit)
        {
            var terrain = hit as TerrainCollider;
            if (terrain == null) { this = default; return; }
            if (tile == terrain && data != null) return;
            tile = terrain;
            data = terrain.terrainData;
            if (data == null) return;
            origin = terrain.transform.position;
            Vector3 size = data.size;
            inverseX = 1f / size.x;
            inverseZ = 1f / size.z;
            cells = data.holesResolution;
        }

        internal float Rise(Vector3 p, Vector3 reference, Vector3 normal, float limit = .085f)
        {
            if (data == null) return 0f;
            float u = (p.x - origin.x) * inverseX;
            float v = (p.z - origin.z) * inverseZ;
            if (u < 0f || v < 0f || u >= 1f || v >= 1f) return 0f;
            float y = data.GetInterpolatedHeight(u, v) + origin.y;
            float rise = Vector3.Dot(new Vector3(p.x, y, p.z) - reference, normal);
            if (rise <= 0f) return 0f;
            if (data.IsHole((int)(u * cells), (int)(v * cells))) return 0f;
            return Mathf.Min(limit, rise);
        }
    }

    /// <summary>
    /// Player intent/state; DOES NOT move the CharacterController.
    /// AarisThirdPersonPlayer remains the sole physics/terrain authority.
    /// A weapon slot is optional: empty hands make Fire invoke a melee punch.
    /// </summary>
    [DisallowMultipleComponent, RequireComponent(typeof(AarisThirdPersonPlayer))]
    [RequireComponent(typeof(CharacterController))]
    [DefaultExecutionOrder(-120)]
    public sealed class AarisBattleActions : MonoBehaviour
    {
        public enum PlayerStance { Standing, Crouching, Prone }

        internal const float PunchVisualDuration = 0.48f;
        // KayKit's authored punch reaches full extension at frame 12 of 28.
        private const float PunchContactDelay = PunchVisualDuration * (12f / 28f);

        [SerializeField, Min(0.56f)] private float crouchHeight = 1.14f;
        [SerializeField, Min(0.56f)] private float proneHeight = 0.62f;
        [SerializeField, Min(0.3f)] private float punchReach = 1.45f;
        [SerializeField, Min(0.1f)] private float punchInterval = 0.56f;
        [SerializeField, Min(0f)] private float punchDamage = 20f;
        [SerializeField] private AarisEquippedGun equippedGun;

        private CharacterController capsule;
        private AarisThirdPersonPlayer motor;
        private Vector3 standingCenter;
        private float standingHeight, standingStepOffset, nextAttack;
        private readonly Collider[] nearHits = new Collider[32];
        // A second reusable buffer handles dense forests/settlements without
        // allocating a Collider[] on every prone movement frame.
        private readonly Collider[] crowdedHits = new Collider[128];
        // Contact-time melee rays reuse one buffer, independently of the
        // overlap candidates which remain live throughout target selection.
        private RaycastHit[] punchRayHits = new RaycastHit[32];
        // Reuse one component list for damage-receiver lookup on rare melee attacks.
        private readonly List<Component> punchComponents = new List<Component>(8);
        private PlayerStance stance;
        private PlayerStance movementStance, transitionFromStance;
        private float stanceStartHeight, stanceTargetHeight, stanceElapsed, stanceDuration;
        private bool stanceTransitioning;
        private readonly RaycastHit[] proneSupportHits = new RaycastHit[32];
        private Vector3 proneGroundNormal = Vector3.up, proneSupportPosition, proneGroundPoint;
        private bool proneSupportValid, visualSupportValid;
        private AarisContactTile proneTile;
        internal float ProneSurfaceRise(Vector3 p, float limit = .085f) => visualSupportValid
            ? proneTile.Rise(p, proneGroundPoint, proneGroundNormal, limit) : 0f;
        private float nextProneSupportSample;
        private bool fireHeld;
        private bool semiShotQueued, touchShotQueued;
        private int touchReleaseFrame = -1, tacticalTouchFrame = -1;
        private AarisEquippedGun tacticalTouchGun;
        // Short trigger edges survive a cooldown / slow Android input frame,
        // but must not manufacture a delayed shot after a long reload.
        private const float SemiTapBufferSeconds = 0.16f;
        private const int MaximumAutomaticShotsPerFrame = 2;
        private float fireBufferUntil;
        private int attackSequence;
        private int automaticShotFrame = -1, automaticShotsThisFrame;
        private float lastPunchTime = -10f;
        private float punchContactTime = -1f;
        private float lastShootTime = -10f;

        public PlayerStance Stance => stance;
        // During a rise, retain the lower gait until the real capsule has
        // clearance and reaches its target. A short capsule cannot sprint.
        public PlayerStance MovementStance => movementStance;
        public bool IsStanceTransitioning => stanceTransitioning;
        public bool FireHeld => fireHeld;
        internal bool HasCommittedTacticalTouch => tacticalTouchFrame >= 0 &&
            tacticalTouchFrame == Time.frameCount && tacticalTouchGun != null && tacticalTouchGun == equippedGun;
        internal bool HasDueFireInput
        {
            get
            {
                if (!fireHeld && !semiShotQueued && !HasCommittedTacticalTouch) return false;
                float now = Time.time;
                if (now < nextAttack || !IsArmed) return false;
                bool due = HasCommittedTacticalTouch || (equippedGun.Automatic && fireHeld) ||
                    semiShotQueued && now <= fireBufferUntil;
                return due && equippedGun.CanFireThisFrame(now) && AcceptsCombatInput;
            }
        }
        public bool IsArmed => equippedGun != null &&
            equippedGun.isActiveAndEnabled && equippedGun.Configured;
        // Flight, vehicle seats and application pauses disable the sole on-foot
        // motor. Never let a stale touch press or queued melee hit bypass it.
        private bool AcceptsCombatInput =>
            isActiveAndEnabled && Time.timeScale > 0f &&
            !AarisTacticalAwareness.BlocksPlayerInput(transform) &&
            motor != null && motor.isActiveAndEnabled;
        public float CameraEyeHeight
        {
            get
            {
                if (capsule == null) return 1.45f;
                float crouch = StanceHeight(PlayerStance.Crouching);
                float height = capsule.height;
                float eye = height >= crouch
                    ? Mathf.Lerp(0.94f, 1.45f,
                        Mathf.InverseLerp(crouch, standingHeight, height))
                    : Mathf.Lerp(0.54f, 0.94f,
                        Mathf.InverseLerp(StanceHeight(PlayerStance.Prone), crouch, height));
                return Mathf.Min(eye, MaximumCameraEyeHeight);
            }
        }
        public float MaximumCameraEyeHeight => capsule != null
            ? standingCenter.y - standingHeight * 0.5f + capsule.height - 0.08f
            : 1.45f;
        internal Vector3 ProneGroundNormal => visualSupportValid ? proneGroundNormal : Vector3.up;
        internal bool TryGetProneSupportPlane(out Vector3 point, out Vector3 normal)
        {
            point = proneGroundPoint;
            normal = proneGroundNormal;
            return visualSupportValid;
        }
        internal float ProneGroundHeightOffset(Vector3 worldPosition)
        {
            if (!visualSupportValid || proneGroundNormal.y < 0.5f) return 0f;
            Vector3 delta = worldPosition - transform.position;
            return -(proneGroundNormal.x * delta.x + proneGroundNormal.z * delta.z) /
                proneGroundNormal.y;
        }
        public float WeaponRecoilMultiplier => StanceStability(0.82f, 0.62f);
        public float WeaponSpreadMultiplier => StanceStability(0.78f, 0.55f);

        private float StanceStability(float crouch, float prone)
        {
            if (capsule == null || !capsule.enabled || !capsule.isGrounded ||
                motor == null || !motor.isActiveAndEnabled) return 1f;
            float crouchHeightNow = StanceHeight(PlayerStance.Crouching);
            float multiplier = capsule.height >= crouchHeightNow
                ? Mathf.Lerp(1f, crouch, Mathf.InverseLerp(
                    standingHeight, crouchHeightNow, capsule.height))
                : Mathf.Lerp(crouch, prone, Mathf.InverseLerp(
                    crouchHeightNow, StanceHeight(PlayerStance.Prone), capsule.height));
            Vector3 velocity = capsule.velocity;
            float planarSquared = velocity.x * velocity.x + velocity.z * velocity.z;
            // Braced stationary fire earns the full benefit. Crawling or
            // moving crouched progressively releases it, without new probes.
            return Mathf.Lerp(multiplier, 1f,
                Mathf.InverseLerp(0.01f, 2.25f, planarSquared));
        }
        public int AttackSequence => attackSequence;
        public float LastPunchTime => lastPunchTime;
        public float LastShootTime => lastShootTime;

        // Preserve standing stairs, but limit crouched stepping to 18 cm and
        // prone auto-stepping to 7.5 cm. Higher steps visibly float the chest
        // above the ground and allow crawling over low cover without a vault.
        // This is independent from the temporary stepOffset=0 in the air.
        public float GroundStepOffset => movementStance == PlayerStance.Standing
            ? standingStepOffset : Mathf.Min(standingStepOffset,
                movementStance == PlayerStance.Crouching ? 0.18f : 0.075f);

        private void Awake()
        {
            capsule = GetComponent<CharacterController>();
            motor = GetComponent<AarisThirdPersonPlayer>();
            standingCenter = capsule.center;
            standingHeight = capsule.height;
            standingStepOffset = capsule.stepOffset;
            stance = PlayerStance.Standing;
            movementStance = transitionFromStance = stance;
            stanceStartHeight = stanceTargetHeight = standingHeight;
        }

        public void Equip(AarisEquippedGun gun)
        {
            if (equippedGun != null) equippedGun.BreakAutomaticCadence();
            equippedGun = gun;
            CancelCommittedTacticalTouch();
            touchReleaseFrame = -1;
            // A weapon transition invalidates the previous unarmed wind-up.
            // Releasing Fire still permits contact; changing equipment does not.
            punchContactTime = -1f;
            lastPunchTime = -10f;
            // A stowed gun keeps its shot deadline. Starting the trigger at
            // zero would poll TryFire early and add a 40 ms failed-shot delay
            // that can outlive a valid tap. Fists still start immediately.
            nextAttack = gun != null ? gun.NextFireTime : 0f;
            semiShotQueued = touchShotQueued = false;
            fireBufferUntil = 0f;
        }

        public void SetFireHeld(bool held) => SetFireHeldCore(held, false);
        internal void SetTouchFireHeld(bool held) => SetFireHeldCore(held, true);

        private void SetFireHeldCore(bool held, bool touch)
        {
            if (!AcceptsCombatInput)
            {
                CancelPendingCombatInput();
                return;
            }
            // Unity can process Down and Up before the next frame. Direct
            // callers retain immediate semantics; touch preserves the edge
            // until the same frame's final camera pose.
            bool newPress = held && !fireHeld;
            if (newPress)
            {
                CancelCommittedTacticalTouch();
                touchReleaseFrame = -1;
                var tactical = GetComponent<AarisOfflineTacticalHUD>();
                if (tactical != null) tactical.CancelForWeaponAction();
            }
            if (!held && fireHeld && touch && touchShotQueued)
                touchReleaseFrame = Time.frameCount;
            fireHeld = held;
            // A released trigger edge retains its brief buffer until it
            // fires or expires. Continuous automatic cadence stops on lift.
            if (!held && (!IsArmed || equippedGun.Automatic))
            {
                if (equippedGun != null) equippedGun.BreakAutomaticCadence();
                if (!touch || !touchShotQueued || !IsArmed)
                {
                    semiShotQueued = touchShotQueued = false;
                    touchReleaseFrame = -1;
                    fireBufferUntil = 0f;
                }
            }
            // The single player motor owns sprint cancellation. Clearing it
            // here would erase jump-shot momentum before its Update runs when
            // Jump and Fire arrive during the same mobile input frame.
            if (!newPress) return;
            semiShotQueued = true;
            fireBufferUntil = Time.time + SemiTapBufferSeconds;
            // Do not bypass the gun's ammo, reload, cooldown or cover checks.
            // An unarmed tap must also begin its punch wind-up immediately,
            // otherwise a short Down/Up pair is lost before the next Update.
            // Touch shots resolve against the final camera after all pointer
            // callbacks and the jump motor. Preserve a complete quick tap.
            touchShotQueued = touch && IsArmed;
            if (Time.time < nextAttack || touchShotQueued) return;
            if (IsArmed) ShootEquippedWeapon();
            else QueuePunch();
        }

        // A completed touch tap which is already eligible to shoot belongs
        // to this camera frame, even if the player immediately starts WALL
        // or FRAG. This is not permission to replay a held or cooling-down
        // trigger later: those are still cancelled by the tactical takeover.
        internal AarisEquippedGun CaptureReadyReleasedTouch()
        {
            if (!AcceptsCombatInput || !IsArmed || fireHeld ||
                Time.time < nextAttack || equippedGun.Reloading ||
                !equippedGun.CanFireThisFrame(Time.time)) return null;
            if (HasCommittedTacticalTouch) return tacticalTouchGun;
            return touchReleaseFrame == Time.frameCount && touchShotQueued && semiShotQueued &&
                Time.time <= fireBufferUntil ? equippedGun : null;
        }

        internal void RestoreReadyReleasedTouch(AarisEquippedGun gun)
        {
            if (gun == null || gun != equippedGun || !AcceptsCombatInput || !IsArmed) return;
            tacticalTouchGun = gun;
            tacticalTouchFrame = Time.frameCount;
        }

        internal void CancelCommittedTacticalTouch()
        {
            tacticalTouchFrame = -1;
            tacticalTouchGun = null;
        }

        public bool ToggleCrouch() =>
            TrySetStance(stance == PlayerStance.Crouching
                ? PlayerStance.Standing : PlayerStance.Crouching);

        public bool ToggleProne() =>
            TrySetStance(stance == PlayerStance.Prone
                ? PlayerStance.Standing : PlayerStance.Prone);

        public bool TryStand() => TrySetStance(PlayerStance.Standing);

        // Jump must launch from a fully checked standing capsule in the same
        // input action. Ordinary stance changes retain their smooth timing.
        internal bool TryStandForJump()
        {
            if (!TrySetStance(PlayerStance.Standing)) return false;
            if (capsule.height < standingHeight && !HasRoomAbove(standingHeight)) return false;
            ApplyStanceHeight(standingHeight);
            stanceTransitioning = false;
            movementStance = stance = PlayerStance.Standing;
            capsule.stepOffset = GroundStepOffset;
            return true;
        }

        private float StanceHeight(PlayerStance target)
        {
            float height = target == PlayerStance.Standing ? standingHeight :
                target == PlayerStance.Crouching ? crouchHeight : proneHeight;
            return Mathf.Max(height, capsule.radius * 2f + 0.015f);
        }

        public bool TrySetStance(PlayerStance target)
        {
            if ((int)target < (int)PlayerStance.Standing || (int)target > (int)PlayerStance.Prone ||
                capsule == null || !capsule.enabled || !isActiveAndEnabled) return false;
            if (target == stance) return true;
            // Going fully prone during a jump/fall instantaneously shrinks the
            // capsule and lets the visual head/feet pass through geometry.
            // Crouch remains permitted in the air; prone needs real ground
            // contact from the motor's most recent CharacterController.Move.
            if (target == PlayerStance.Prone && !capsule.isGrounded) return false;
            float height = StanceHeight(target);
            if (height > capsule.height && !HasRoomAbove(height)) return false;
            if (target == PlayerStance.Prone)
            {
                nextProneSupportSample = -1f;
                if (!HasProneClearance(transform.position, transform.forward)) return false;
            }

            transitionFromStance = movementStance;
            stanceStartHeight = capsule.height;
            stanceTargetHeight = height;
            stanceElapsed = 0f;
            // A quick second tap reverses from the actual capsule height.
            // A few centimetres of travel should not cost a full rise.
            if (target == PlayerStance.Prone || movementStance == PlayerStance.Prone)
                stanceDuration = 0.38f;
            else
            {
                float fullTravel = standingHeight - StanceHeight(PlayerStance.Crouching);
                float fraction = Mathf.InverseLerp(0f, fullTravel, Mathf.Abs(height - stanceStartHeight));
                stanceDuration = Mathf.Max(0.08f, 0.20f * fraction);
            }
            stanceTransitioning = Mathf.Abs(height - capsule.height) > 0.0001f;
            stance = target;
            if ((int)target > (int)movementStance || !stanceTransitioning)
                movementStance = target;
            // A stance can also be selected by editor automation or other gameplay
            // scripts, not only the HUD. Stop latent auto-run AFTER a successful
            // low stance switch, or zero-stick input would keep crawling forward.
            // A rejected change must leave the player's sprint intent untouched.
            if (target != PlayerStance.Standing && motor != null)
                motor.CancelAutoSprint();
            capsule.stepOffset = GroundStepOffset;
            return true;
        }

        private void ApplyStanceHeight(float height)
        {
            float floorRelative = standingCenter.y - standingHeight * 0.5f;
            Vector3 center = new Vector3(standingCenter.x,
                floorRelative + height * 0.5f, standingCenter.z);
            if (!Mathf.Approximately(capsule.height, height)) capsule.height = height;
            if (capsule.center != center) capsule.center = center;
        }

        private void AdvanceStanceTransition(float deltaTime)
        {
            if (capsule == null || !capsule.enabled) return;
            if ((stance == PlayerStance.Prone || movementStance == PlayerStance.Prone) && capsule.isGrounded)
                TrySampleProneSupport(transform.position);
            if (!stanceTransitioning || deltaTime <= 0f) return;
            stanceElapsed = Mathf.Min(stanceElapsed + Mathf.Min(deltaTime, 0.15f), stanceDuration);
            float t = Mathf.SmoothStep(0f, 1f, stanceElapsed / stanceDuration);
            float height = Mathf.Lerp(stanceStartHeight, stanceTargetHeight, t);
            if (height > capsule.height + 0.0001f && !HasRoomAbove(height))
            {
                // A new roof/vehicle can arrive after the initial request.
                // Return to the original safe low stance without an upwards
                // capsule/camera step or a stuck Standing intent.
                stance = movementStance = transitionFromStance;
                stanceStartHeight = capsule.height;
                stanceTargetHeight = StanceHeight(stance);
                stanceElapsed = 0f;
                stanceDuration = 0.18f;
                return;
            }
            ApplyStanceHeight(height);
            if (stanceElapsed >= stanceDuration)
            {
                stanceTransitioning = false;
                movementStance = stance;
                capsule.stepOffset = GroundStepOffset;
            }
        }

        // Probe from inside the body so a low roof cannot become the floor.
        // Prospective steps and seam probes must never move the live plane.
        private bool TryFloorHit(Vector3 origin, float depth, out RaycastHit support)
        {
            support = default;
            int count = Physics.RaycastNonAlloc(origin, Vector3.down, proneSupportHits,
                depth, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (count >= proneSupportHits.Length) return false;
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = proneSupportHits[i];
                if (hit.collider == null || hit.collider.transform.IsChildOf(transform) ||
                    hit.distance >= nearest) continue;
                nearest = hit.distance;
                support = hit;
            }
            return nearest < float.PositiveInfinity;
        }

        private bool CanLieOn(Vector3 normal) =>
            normal.y >= Mathf.Cos(Mathf.Min(28f, capsule.slopeLimit) * Mathf.Deg2Rad);

        private bool TrySampleProneSupport(Vector3 position)
        {
            // One local player's small support ray, cached for 80 ms/10 cm.
            // It serves clearance AND presentation; no per-bone ray fanout.
            if (Time.unscaledTime < nextProneSupportSample &&
                (position - proneSupportPosition).sqrMagnitude < 0.01f)
                return proneSupportValid;
            proneSupportPosition = position;
            nextProneSupportSample = Time.unscaledTime + 0.08f;
            bool found = TryFloorHit(position + Vector3.up * 0.31f, 0.91f, out RaycastHit support);
            proneGroundNormal = found ? support.normal : Vector3.up;
            proneGroundPoint = support.point;
            proneTile.Bind(support.collider);
            proneSupportValid = found && CanLieOn(proneGroundNormal);
            // A crawl may cross the 28 degree entry limit after admission.
            // Keep the clothing on a real walkable surface throughout the
            // rise, without relaxing the clearance rule for entering prone.
            visualSupportValid = found &&
                proneGroundNormal.y >= Mathf.Cos(Mathf.Min(49f, capsule.slopeLimit + 3f) * Mathf.Deg2Rad);
            if (!visualSupportValid) proneGroundNormal = Vector3.up;
            return proneSupportValid;
        }

        private bool HasRoomAbove(float proposedHeight)
        {
            // Query only the *newly occupied headroom*, never the full
            // expanded standing capsule. A full-body overlap intersects the
            // ground TerrainCollider when the player stands on a slope and
            // can incorrectly lock crouch/prone forever.
            float floor = standingCenter.y - standingHeight * 0.5f;
            float currentTop = floor + capsule.height;
            float targetTop = floor + proposedHeight;
            float radius = Mathf.Max(0.05f, capsule.radius - capsule.skinWidth);
            // A tiny smooth-resize step still uses a sphere of full radius.
            // Clamp its lower centre to its upper centre so that sphere can
            // NEVER protrude above the proposed top and invent a low ceiling.
            float to = Mathf.Max(floor + radius, targetTop - radius);
            float from = Mathf.Min(to,
                Mathf.Max(floor + radius, currentTop - radius * 0.35f));
            Vector3 low = transform.TransformPoint(
                new Vector3(standingCenter.x, from, standingCenter.z));
            Vector3 high = transform.TransformPoint(
                new Vector3(standingCenter.x, to, standingCenter.z));
            // Mask the saved player layer, never mask real ceilings/branches.
            // Include other players even if they share the saved player's layer;
            // skip ONLY colliders belonging to this player in the hit loop.
            int mask = Physics.DefaultRaycastLayers;
            int count = Physics.OverlapCapsuleNonAlloc(low, high, radius, nearHits,
                mask, QueryTriggerInteraction.Ignore);
            Collider[] headroomHits = nearHits;
            if (count >= nearHits.Length)
            {
                // A filled NonAlloc result is incomplete, not proof of a wall.
                // In dense settlements resolve ALL contacts, then still reject
                // every real ceiling while ignoring only our own colliders.
                headroomHits = crowdedHits;
                count = Physics.OverlapCapsuleNonAlloc(low, high, radius,
                    crowdedHits, mask, QueryTriggerInteraction.Ignore);
                if (count >= crowdedHits.Length)
                {
                    headroomHits = Physics.OverlapCapsule(low, high, radius, mask,
                        QueryTriggerInteraction.Ignore);
                    count = headroomHits.Length;
                }
            }
            for (int i = 0; i < count; i++)
            {
                Collider hit = headroomHits[i];
                if (hit != null && !hit.transform.IsChildOf(transform)) return false;
            }
            return true;
        }

        // The upright controller capsule does not cover a prone character's
        // horizontal head/feet footprint while rotating beside cover.
        // Perform this check only for actual prone-facing changes.
        public bool CanFaceProne(Vector3 forward)
        {
            return movementStance != PlayerStance.Prone ||
                HasProneClearance(transform.position, forward);
        }

        // Called after Move so each sample uses the capsule's resolved position.
        // Limit how far the torso can turn in a low stance. When prone, keep
        // the last clear heading along the arc, including on long frames.
        public Quaternion LimitStanceTurn(Quaternion requested, float deltaTime)
        {
            if (movementStance == PlayerStance.Standing) return requested;
            Quaternion current = transform.rotation;
            if (movementStance == PlayerStance.Crouching)
                return capsule.isGrounded
                    ? Quaternion.RotateTowards(current, requested, 240f * deltaTime)
                    : requested;

            float delta = Mathf.DeltaAngle(current.eulerAngles.y, requested.eulerAngles.y);
            float travel = Mathf.Min(Mathf.Abs(delta), 100f * deltaTime);
            if (travel < 0.001f) return current;

            // A 3-degree interval moves each 55 cm footprint endpoint by
            // under 3 cm. At the motor's 150 ms cap this takes at most five
            // existing non-allocating clearance checks in an unobstructed turn.
            int samples = Mathf.CeilToInt(travel / 3f);
            float step = Mathf.Sign(delta) * travel / samples;
            Quaternion clear = current;
            for (int i = 1; i <= samples; i++)
            {
                Quaternion sample = Quaternion.AngleAxis(i * step, Vector3.up) * current;
                if (!CanFaceProne(sample * Vector3.forward)) break;
                clear = sample;
            }
            return clear;
        }

        public bool CanAdvanceProne(Vector3 worldPosition, Vector3 travelDirection)
        {
            if (movementStance != PlayerStance.Prone) return true;
            // The horizontal footprint belongs to the actual facing body,
            // not the travel vector: armed prone strafing can move sideways.
            // Keep travelDirection in the public signature for existing callers.
            return HasProneClearance(worldPosition, transform.forward);
        }

        private bool HasProneClearance(Vector3 position, Vector3 forward)
        {
            if (position == transform.position)
                return TrySampleProneSupport(transform.position) &&
                    CheckProneFootprint(position, forward, proneGroundNormal);
            if (!TryFloorHit(position + Vector3.up * 0.31f, 0.91f, out RaycastHit candidate) ||
                !CanLieOn(candidate.normal)) return false;
            return CheckProneFootprint(position, forward, candidate.normal);
        }

        private bool CheckProneFootprint(Vector3 position, Vector3 forward, Vector3 proneGroundNormal)
        {
            // The built-in CharacterController is vertical; its short prone
            // height alone would let the visual body's head pass through
            // house walls. Check an approximate *horizontal* body footprint
            // before lying down and before each prone movement.
            Vector3 fwd = Vector3.ProjectOnPlane(forward, proneGroundNormal).normalized;
            if (fwd.sqrMagnitude < 0.9f) fwd = transform.forward;
            Vector3 center = position + Vector3.up * 0.31f;
            Vector3 head = center + fwd * 0.55f;
            Vector3 legs = center - fwd * 0.55f;
            // Include other players even if they share the saved player's layer;
            // skip ONLY colliders belonging to this player in the hit loop.
            int mask = Physics.DefaultRaycastLayers;
            int count = Physics.OverlapCapsuleNonAlloc(head, legs, 0.245f, nearHits,
                mask, QueryTriggerInteraction.Ignore);
            Collider[] proneHits = nearHits;
            if (count >= nearHits.Length)
            {
                // Crowded terrain can fill the reusable buffer with floors and
                // the player's own colliders. Query every hit on overflow so
                // real walls still block crawling without falsely locking pose.
                proneHits = crowdedHits;
                count = Physics.OverlapCapsuleNonAlloc(head, legs, 0.245f,
                    crowdedHits, mask, QueryTriggerInteraction.Ignore);
                if (count >= crowdedHits.Length)
                {
                    proneHits = Physics.OverlapCapsule(head, legs, 0.245f, mask,
                        QueryTriggerInteraction.Ignore);
                    count = proneHits.Length;
                }
            }
            bool grazesSupport = false;
            for (int i = 0; i < count; i++)
            {
                Collider obstacle = proneHits[i];
                if (obstacle == null || obstacle.transform.IsChildOf(transform)) continue;
                grazesSupport = true;
                bool supportsEnd = false;
                // The character rests ON terrain or paved bridges/steps.
                // The horizontal prone footprint must not interpret a flat
                // MeshCollider floor as a wall when crossing a bridge.
                // Only ignore real support below the chest; an upright wall,
                // overhead slab or steeper face still blocks crawling.
                if (obstacle is TerrainCollider terrain)
                {
                    // Terrain is normally support, but an uphill bank can
                    // intersect the prone head or feet. Never ignore such a
                    // contact unconditionally: both ends must have low,
                    // walkable support before permitting the pose or crawl.
                    // A neighboring tile can carry the opposite end. Never
                    // forgive an unrelated obstruction that supports neither.
                    float minWalkableNormal =
                        Mathf.Cos(capsule.slopeLimit * Mathf.Deg2Rad);
                    for (int end = 0; end < 2; end++)
                    {
                        Vector3 sample = end == 0 ? head : legs;
                        if (!terrain.Raycast(
                                new Ray(sample + Vector3.up * 1.2f, Vector3.down),
                                out RaycastHit sampleHit, 2.5f))
                        {
                            if (!TryFloorHit(sample, 1.3f, out sampleHit)) return false;
                        }
                        else supportsEnd = true;
                        if (sampleHit.point.y > sample.y - 0.10f ||
                            sampleHit.normal.y < minWalkableNormal)
                            return false;
                    }
                    if (!supportsEnd) return false;
                    continue;
                }
                // An unobstructed centre point on a bridge or mesh ramp does
                // not guarantee that its higher end clears a prone head/foot.
                // Probe only a collider already overlapping the prone body,
                // reusing collider-local raycasts without allocations.
                bool walkableAlongBody = true;
                float minMeshNormal = Mathf.Cos(capsule.slopeLimit * Mathf.Deg2Rad);
                for (int end = 0; end < 2; end++)
                {
                    Vector3 sample = end == 0 ? head : legs;
                    Ray floorProbe = new Ray(sample + Vector3.up * 0.45f, Vector3.down);
                    if (obstacle.Raycast(floorProbe, out RaycastHit floorHit, 1.1f))
                        supportsEnd = true;
                    else if (!TryFloorHit(sample, 0.65f, out floorHit)) return false;
                    if (floorHit.point.y > sample.y - 0.11f ||
                        floorHit.normal.y < minMeshNormal)
                    {
                        walkableAlongBody = false;
                        break;
                    }
                }
                if (!supportsEnd) return false;
                if (walkableAlongBody) continue;
                return false;
            }
            if (!grazesSupport) return true;
            // A single mesh can contain a floor, a wall between the probes
            // and a low ceiling. Check the torso above the tolerated floor
            // contact, reusing the overlap buffer once all endpoints are done.
            Vector3 lift = proneGroundNormal * 0.08f;
            count = Physics.OverlapCapsuleNonAlloc(head + lift, legs + lift, 0.165f,
                nearHits, mask, QueryTriggerInteraction.Ignore);
            if (count >= nearHits.Length) return false;
            for (int i = 0; i < count; i++)
                if (nearHits[i] != null && !nearHits[i].transform.IsChildOf(transform)) return false;
            return true;
        }

        private void Update()
        {
            if (!AcceptsCombatInput)
            {
                CancelPendingCombatInput();
                return;
            }
            AdvanceStanceTransition(Time.deltaTime);
            if (punchContactTime >= 0f && Time.time >= punchContactTime)
            {
                punchContactTime = -1f;
                Punch();
            }
            if (fireHeld && !IsArmed && Time.time >= nextAttack) QueuePunch();
        }

        // Resolve touch edges and held shots after this frame's drag,
        // jump and collision-adjusted camera placement.
        internal void FireAfterCamera()
        {
            bool committedTouch = HasCommittedTacticalTouch;
            if (tacticalTouchFrame >= 0) CancelCommittedTacticalTouch(); // same-frame only, single attempt
            if ((!fireHeld && !semiShotQueued && !committedTouch) ||
                !AcceptsCombatInput || !IsArmed) return;
            if (committedTouch)
            {
                if (Time.time >= nextAttack && equippedGun.CanFireThisFrame(Time.time))
                    ShootEquippedWeapon();
                return;
            }
            // Keep a single edge through a short cooldown, including a fast
            // automatic tap released before this camera update.
            bool bufferedSemi = semiShotQueued && Time.time <= fireBufferUntil;
            if (!bufferedSemi && semiShotQueued)
                semiShotQueued = touchShotQueued = false;
            bool bufferedTouch = touchShotQueued && bufferedSemi;
            if ((!fireHeld && !bufferedSemi) || Time.time < nextAttack) return;
            if (equippedGun.Automatic ? !fireHeld && !bufferedTouch : !bufferedSemi) return;
            if (!ShootEquippedWeapon()) return;
            // Keep catch-up bounded after a long hitch.
            if (IsArmed && equippedGun.Automatic && fireHeld && Time.time >= nextAttack)
                ShootEquippedWeapon();
        }

        private void QueuePunch()
        {
            lastPunchTime = Time.time;
            nextAttack = lastPunchTime + Mathf.Max(punchInterval, PunchVisualDuration);
            punchContactTime = lastPunchTime + PunchContactDelay;
            attackSequence++;
        }

        private bool ShootEquippedWeapon()
        {
            // A failed retry would extend nextAttack past reload completion,
            // delaying held fire or expiring a still-valid buffered tap.
            if (equippedGun.WaitingForEmptyReload) return false;
            if (equippedGun.Automatic)
            {
                if (automaticShotFrame != Time.frameCount)
                {
                    automaticShotFrame = Time.frameCount;
                    automaticShotsThisFrame = 0;
                }
                if (automaticShotsThisFrame >= MaximumAutomaticShotsPerFrame) return false;
            }
            // One trigger edge consumes at most one shot. Shared by the HUD
            // press path and the held-fire Update path, so their cooldown and
            // animation sequencing cannot drift apart.
            if (equippedGun.TryFire(motor.AimCamera, gameObject))
            {
                if (equippedGun.Automatic)
                {
                    automaticShotsThisFrame++;
                    // A buffered tap can fire after PointerUp already ended the burst.
                    // Keep the shot's cooldown without carrying cadence across idle time.
                    if (!fireHeld) equippedGun.BreakAutomaticCadence();
                }
                semiShotQueued = touchShotQueued = false;
                fireBufferUntil = 0f;
                attackSequence++;
                lastShootTime = Time.time;
                nextAttack = equippedGun.NextFireTime;
                return true;
            }
            nextAttack = Time.time + 0.04f;
            return false;
        }

        // A nearby bush/rock/house collider is not a damage target. Select a
        // receiver first, then let the raycast below reject real solid cover.
        // Mirrors AarisEquippedGun.ApplyDamage's parent traversal without
        // allocating GetComponents arrays for each melee candidate.
        private IAarisDamageable FindPunchReceiver(Collider hit)
        {
            if (hit == null) return null;
            for (Transform node = hit.transform; node != null; node = node.parent)
            {
                punchComponents.Clear();
                node.GetComponents(punchComponents);
                for (int i = 0; i < punchComponents.Count; i++)
                {
                    if (punchComponents[i] is IAarisDamageable damageable)
                    {
                        punchComponents.Clear();
                        return damageable;
                    }
                }
            }
            punchComponents.Clear();
            return null;
        }

        private void Punch()
        {
            Vector3 origin = transform.position + Vector3.up *
                (stance == PlayerStance.Prone ? 0.4f : stance == PlayerStance.Crouching ? 0.73f : 1.15f);
            Vector3 forward = transform.forward;
            // Cover the whole swing from contact to maximum reach. Keep the
            // original lateral limit when the configured reach is longer.
            float radius = punchReach * 0.5f;
            Vector3 center = origin + forward * radius;
            // Include other players even if they share the saved player's layer;
            // skip ONLY colliders belonging to this player in the hit loop.
            int mask = Physics.DefaultRaycastLayers;
            int count = Physics.OverlapSphereNonAlloc(center, radius, nearHits, mask,
                QueryTriggerInteraction.Ignore);
            // Full NonAlloc buffers are unordered. A target beyond the first
            // 32 foliage/house colliders must not make a valid punch vanish.
            // Retry with the reusable large buffer, allocating only if even
            // that rare crowd query saturates. Always evaluate complete hits.
            Collider[] punchHits = nearHits;
            if (count >= nearHits.Length)
            {
                punchHits = crowdedHits;
                count = Physics.OverlapSphereNonAlloc(center, radius, crowdedHits,
                    mask, QueryTriggerInteraction.Ignore);
                if (count >= crowdedHits.Length)
                {
                    punchHits = Physics.OverlapSphere(center, radius, mask,
                        QueryTriggerInteraction.Ignore);
                    count = punchHits.Length;
                }
            }
            int best = -1;
            Vector3 point = origin;
            float distance = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                var collider = punchHits[i];
                if (collider == null || collider.transform.IsChildOf(transform)) continue;
                // ClosestPoint does not support non-convex level geometry.
                // Only test actual receivers, and require a real surface hit.
                IAarisDamageable receiver = FindPunchReceiver(collider);
                if (receiver == null) continue;
                Vector3 nearest;
                if (collider is TerrainCollider || collider is MeshCollider mesh && !mesh.convex)
                {
                    if (!collider.Raycast(new Ray(origin, forward), out RaycastHit hit, punchReach) &&
                        !collider.Raycast(new Ray(origin, collider.bounds.center - origin), out hit, punchReach))
                        continue;
                    nearest = hit.point;
                }
                else nearest = collider.ClosestPoint(origin);
                Vector3 candidateOffset = nearest - origin;
                float candidateDistance = candidateOffset.sqrMagnitude;
                if (candidateDistance >= distance || candidateDistance > punchReach * punchReach) continue;
                float ahead = Vector3.Dot(forward, candidateOffset);
                if (candidateDistance < 1e-8f)
                {
                    // An interior ClosestPoint equals the origin. Resolve facing
                    // from the receiver without inventing a distant contact.
                    if (Vector3.Dot(forward, collider.bounds.center - origin) <= 0f) continue;
                }
                else if (ahead <= 0f || ahead * ahead < 0.01f * candidateDistance ||
                    candidateDistance - ahead * ahead > 0.48f * 0.48f) continue;
                // A limb poking through cover must not expose a protected
                // body just because it is now inside the close contact zone.
                if (receiver is AarisOfflineHealth actor && actor.transform != collider.transform &&
                    actor.TryGetComponent(out Collider body) && body.enabled && !body.isTrigger &&
                    !HasPunchLineOfSight(origin, body.bounds.center, receiver, mask)) continue;
                if (HasPunchLineOfSight(origin, nearest, receiver, mask))
                {
                    distance = candidateDistance;
                    best = i;
                    point = nearest;
                }
            }
            if (best < 0) return;
            Collider victim = punchHits[best];
            // An impact sound is not a swing sound: trigger it only if the
            // punch actually passed overlap, reach and wall-occlusion tests.
            AarisAudioDirector.Punch(point);
            AarisEquippedGun.ApplyDamage(victim, punchDamage, gameObject);
        }

        private bool HasPunchLineOfSight(Vector3 origin, Vector3 destination,
            IAarisDamageable receiver, int mask)
        {
            Vector3 delta = destination - origin;
            if (delta.sqrMagnitude < 1e-8f) return true;
            float length = delta.magnitude;
            // Keep the larger scratch after a crowded contact. The shared query
            // still returns all hits when even the retained buffer saturates.
            int count = AarisPhysicsHitBuffer.Raycast(new Ray(origin, delta / length),
                length, mask, ref punchRayHits, 128, out RaycastHit[] hits);
            for (int i = 0; i < count; i++)
            {
                Collider obstacle = hits[i].collider;
                if (obstacle == null || obstacle.transform.IsChildOf(transform) ||
                    FindPunchReceiver(obstacle) == receiver) continue;
                // Skipping an own/target limb must not skip the wall AFTER it.
                return false;
            }
            return true;
        }

        // Releasing the trigger retains a short semi-auto tap buffer. A tactical
        // handoff transfers attack authority and must also cancel that tap and
        // any pending punch, while preserving attack and weapon cooldowns.
        public void InterruptForTacticalAction() => CancelPendingCombatInput();

        private void CancelPendingCombatInput()
        {
            // Android can lose focus through a system overlay/gesture without
            // delivering the same pointer-up or pause sequence as normal app
            // backgrounding. Never let held fire, a buffered semi-auto tap or
            // a queued punch contact survive a control-authority interruption.
            fireHeld = false;
            CancelCommittedTacticalTouch();
            touchReleaseFrame = -1;
            if (equippedGun != null) equippedGun.BreakAutomaticCadence();
            semiShotQueued = touchShotQueued = false;
            fireBufferUntil = 0f;
            punchContactTime = -1f;
        }

        private void OnDisable() => CancelPendingCombatInput();

        private void OnApplicationPause(bool paused)
        {
            if (paused) CancelPendingCombatInput();
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) CancelPendingCombatInput();
        }
    }
}
