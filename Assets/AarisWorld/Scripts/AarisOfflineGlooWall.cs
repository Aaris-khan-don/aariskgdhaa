using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;

namespace Aaris.MapReview
{
    /// <summary>One-player offline deployable cover; uses the existing weapon IAarisDamageable pipeline.</summary>
    [DisallowMultipleComponent, RequireComponent(typeof(AarisThirdPersonPlayer)), DefaultExecutionOrder(285)]
    public sealed class AarisOfflineGlooWall : MonoBehaviour
    {
        [Header("Offline cover balance")]
        private const int MaximumCarriedWalls = 15;
        private const int StarterWalls = 1;
        private int carriedWalls = StarterWalls;
        [SerializeField, Min(1f)] private float minimumDistance = 2.3f;
        [SerializeField, Min(2f)] private float maximumDistance = 10f;
        [SerializeField, Min(1f)] private float wallHealth = 600f;
        [SerializeField, Min(1f)] private float wallLifetime = 50f;
        [SerializeField, Min(0f)] private float deploymentCooldown = 0.6f;
        [SerializeField] private LayerMask groundAndCoverMask = ~0;

        private const float MinimumSupportNormal = 0.766f;
        private const float MaximumSupportStep = 0.45f;
        private const float SupportProbeHeight = 2.5f;

        private readonly RaycastHit[] forwardHits = new RaycastHit[32];
        private readonly RaycastHit[] groundHits = new RaycastHit[32];
        // One shared dense buffer for sequential preview casts; avoid hot-path GC.
        private readonly RaycastHit[] crowdedRayHits = new RaycastHit[128];
        // Shared by player and rival probes. Grow once if dense geometry
        // fills the ordinary buffer, before the exhaustive overflow fallback.
        private Collider[] overlaps = new Collider[128];
        private readonly Collider[] supportSurfaces = new Collider[5];
        private Vector3 supportNormal;
        private AarisThirdPersonPlayer motor;
        private AarisOfflineTacticalHUD tacticalHud;
        private CharacterController playerCapsule;
        private AarisOfflineDrop drop;
        private AarisVehicleSession vehicle;
        private float nextOptionalComponentRefresh;
        private GameObject ghost;
        private Renderer[] ghostRenderers;
        private AarisGlooWallHealth idleWall;
        private float allowWallPoolingAt, prepareCoverUntil;
        private bool coverArtReady;
        private Vector3 proposedPoint;
        private Quaternion proposedRotation;
        private bool aiming, placementValid, releaseAfterLook, sharingFire;
        // Preview tint is either valid (green) or blocked (red). Preserve the
        // renderer property block across frames instead of submitting identical
        // native color updates at 30/60/120 FPS while the wall is held.
        private bool ghostTintInitialized, ghostTintValid;
        private float nextDeployment;
        // Skip identical steady-pose previews for at most 80ms, without
        // changing the original geometry or final deploy collision checks.
        private const float PreviewPhysicsMaxAgeSeconds = 0.08f;
        private bool previewPoseCached;
        private float nextPreviewPhysicsRefresh;
        private Vector3 previewPlayerPosition, previewCameraPosition, previewLook;

        internal void BindTacticalHud(AarisOfflineTacticalHUD hud) => tacticalHud = hud;

        public int Count => carriedWalls;
        internal bool CanReceiveWall => carriedWalls < MaximumCarriedWalls;
        public bool Aiming => aiming;
        public bool PlacementValid => aiming && placementValid;
        public Vector3 PlacementPoint => proposedPoint;
        public void ResetForNewMatch()
        {
            CancelAim();
            carriedWalls = StarterWalls;
            prepareCoverUntil = 0f;
            nextDeployment = 0f;
        }
        public bool CanUse
        {
            get
            {
                if (!isActiveAndEnabled || Time.timeScale <= 0f || carriedWalls <= 0 ||
                    AarisTacticalAwareness.BlocksPlayerInput(transform) ||
                    motor == null || !motor.isActiveAndEnabled) return false;
                RefreshOptionalComponents();
                return (drop == null || drop.HasLanded) &&
                    (vehicle == null || !vehicle.IsDriving);
            }
        }

        // CanUse is polled by mobile HUD and held placement. Avoid repeated
        // native GetComponent calls for optional scripts on stripped prefabs.
        // Force a fresh check immediately before committing a deployment.
        private void RefreshOptionalComponents(bool force = false)
        {
            if (!force && Time.unscaledTime < nextOptionalComponentRefresh) return;
            nextOptionalComponentRefresh = Time.unscaledTime + 1f;
            if (drop == null) drop = GetComponent<AarisOfflineDrop>();
            if (vehicle == null) vehicle = GetComponent<AarisVehicleSession>();
        }

        private void Awake()
        {
            motor = GetComponent<AarisThirdPersonPlayer>();
            tacticalHud = GetComponent<AarisOfflineTacticalHUD>();
            playerCapsule = GetComponent<CharacterController>();
            drop = GetComponent<AarisOfflineDrop>();
            vehicle = GetComponent<AarisVehicleSession>();
        }

        private void Start()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            // Prewarm the original ice art off the first terrain frame, but
            // do not construct an unused preview hierarchy. First valid WALL
            // input still creates the same hologram immediately.
            StartCoroutine(PrepareGhostAcrossFrames());
#else
            EnsureGhostCreated();
            coverArtReady = true;
#endif
        }

        private void EnsureGhostCreated()
        {
            if (ghost != null) return;
            ghost = AarisGlooWallVisuals.Create("GlooWall_Ghost_Local", true);
            ghostRenderers = ghost.GetComponentsInChildren<Renderer>();
            ghost.SetActive(false);
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private IEnumerator PrepareGhostAcrossFrames()
        {
            yield return null;
            yield return AarisGlooWallVisuals.PrewarmAuthoredArt();
            coverArtReady = true;
            // Warm the one reusable preview off the input frame. The gate
            // protects frame-critical combat; a tap still has an immediate fallback.
            while (ghost == null && (!CanUse || !AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                       AarisMobileStreamingFrameGate.Work.General))) yield return null;
            if (ghost == null)
                using (new AarisMobileStreamingFrameGate.WorkTimer(AarisMobileStreamingFrameGate.Work.General))
                    EnsureGhostCreated();
            if (idleWall == null && Time.unscaledTime >= allowWallPoolingAt)
                prepareCoverUntil = Time.time + .65f;
        }
#endif

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.B)) BeginAim();
            if (Input.GetKeyUp(KeyCode.B)) ReleaseAndDeploy();
        }

        private void LateUpdate()
        {
            if (prepareCoverUntil > 0f) TryPrepareCover();
            if (!aiming) return;
            if (!CanUse) { CancelAim(); return; }
            if (releaseAfterLook) { ReleaseAndDeploy(); return; }
            // Preview the latest rendered shoulder pose after the motor moves
            // its camera. The release path still performs fresh clearance.
            UpdatePlacement();
        }

        public void AddWalls(int count)
        {
            carriedWalls += Mathf.Clamp(count, 0, MaximumCarriedWalls - carriedWalls);
        }

        internal void RemoveWall() => carriedWalls = Mathf.Max(0, carriedWalls - 1);

        public void BeginAim()
        {
            if (releaseAfterLook) return;
            if (!CanUse || Time.time < nextDeployment) return;
            // Gameplay controls do not wait for optional async art. Even on
            // the first eligible frame the blue/red hologram remains visible.
            EnsureGhostCreated();
            if (tacticalHud != null) tacticalHud.PrepareGlooAim();
            sharingFire = tacticalHud != null && tacticalHud.HoldingGunFire;
            aiming = true;
            placementValid = false;
            previewPoseCached = false;
            // A live burst can change the view later in this input pass.
            // Solve once in LateUpdate against the rendered camera, including
            // the first preview frame. Standalone previews remain synchronous.
            if (!sharingFire) UpdatePlacement();
            // Use one spare frame while the button is held. A tap still
            // commits immediately even when there was no streaming budget.
            if (idleWall == null && Time.unscaledTime >= allowWallPoolingAt)
                prepareCoverUntil = Time.time + .65f;
        }

        internal void DragAim(Vector2 delta, int pointerId)
        {
            if (!aiming || motor == null) return;
            // A separate look thumb always outranks cover on both axes.
            // Only an actual trigger may share a turn with that thumb.
            if (sharingFire || motor.LookFingerId >= 0) motor.QueueCoverDrag(delta);
            else motor.ForwardLookDelta(delta, pointerId);
        }

        internal void ReleaseDragOwner(int pointerId)
        {
            if (motor != null) motor.ReleaseForwardLookOwner(pointerId);
        }

        public void CancelAim()
        {
            if (motor != null) motor.ClearCoverDrag();
            sharingFire = false;
            releaseAfterLook = false;
            aiming = false;
            placementValid = false;
            previewPoseCached = false;
            if (ghost != null) ghost.SetActive(false);
        }

        internal void ReleaseFromTouch()
        {
            // uGUI dispatches up before the motor's LateUpdate. If a swipe
            // is still in flight commit after the camera, in the same rendered
            // frame. Fire movement may arrive AFTER the wall finger lifts.
            if (aiming && motor != null && (sharingFire || motor.HasPendingLook || motor.LookFingerId >= 0 ||
                motor.HasBufferedJump || (tacticalHud != null && tacticalHud.HasCommittedTacticalTouch)))
                releaseAfterLook = true;
            else ReleaseAndDeploy();
        }

        public void ReleaseAndDeploy()
        {
            if (!aiming) return;
            RefreshOptionalComponents(true); // Newly attached vehicle/drop state must veto deployment.
            // A new actor/vehicle may invalidate the preview before release.
            // Clear the cache and run the original full collision checks.
            previewPoseCached = false;
            UpdatePlacement();
            bool allowed = CanUse && placementValid && Time.time >= nextDeployment;
            Vector3 point = proposedPoint;
            Quaternion rotation = proposedRotation;
            CancelAim();
            if (!allowed) return;
            DeployCover(point, rotation);
            carriedWalls--;
            nextDeployment = Time.time + deploymentCooldown;
        }

        // Spend at most one spare frame during a real rival's reaction delay.
        // No preview, placement probes, inventory changes or active colliders.
        internal void RequestRivalCover(float deadline)
        {
            if (isActiveAndEnabled && idleWall == null && Time.unscaledTime >= allowWallPoolingAt)
                prepareCoverUntil = deadline;
        }

        private void TryPrepareCover()
        {
            if (idleWall != null || Time.time >= prepareCoverUntil || Time.unscaledTime < allowWallPoolingAt)
            {
                prepareCoverUntil = 0f;
                return;
            }
            if (!coverArtReady || Time.timeScale <= 0f ||
                !AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.General))
                return;
            prepareCoverUntil = 0f;
            using (new AarisMobileStreamingFrameGate.WorkTimer(AarisMobileStreamingFrameGate.Work.General))
            {
                idleWall = CreateCover();
                idleWall.Initialize(wallHealth, wallLifetime);
            }
        }

        private AarisGlooWallHealth CreateCover()
        {
            var root = AarisGlooWallVisuals.Create("GlooWall_Deployed", false);
            var cover = root.AddComponent<AarisGlooWallHealth>();
            cover.PoolOwner = this;
            return cover;
        }

        private void DeployCover(Vector3 point, Quaternion rotation)
        {
            prepareCoverUntil = 0f;
            AarisGlooWallHealth cover = idleWall;
            idleWall = null;
            if (cover == null) cover = CreateCover();
            cover.transform.SetPositionAndRotation(point, rotation);
            cover.Initialize(wallHealth, wallLifetime);
            if (!cover.gameObject.activeSelf) cover.gameObject.SetActive(true);
            AarisAudioDirector.GlooDeployed(point);
        }

        // Reuse the five support rays, footprint clearance and pooled wall.
        // This synchronous probe must leave a held player preview untouched.
        // A bot spends its own finite stock only after successful placement.
        internal bool TryDeployRivalCover(Vector3 feet, Vector3 point, Quaternion rotation)
        {
            if (!isActiveAndEnabled || Time.timeScale <= 0f) return false;
            Vector3 savedPoint = proposedPoint;
            Quaternion savedRotation = proposedRotation;
            bool savedValid = placementValid;
            try
            {
                proposedPoint = point;
                proposedRotation = rotation;
                if (!TrySupportedPlacement(feet) || !placementValid) return false;
                point = proposedPoint;
                rotation = proposedRotation;
            }
            finally
            {
                proposedPoint = savedPoint;
                proposedRotation = savedRotation;
                placementValid = savedValid;
            }
            DeployCover(point, rotation);
            // The newly solid wall can change the player's next aim probe.
            previewPoseCached = false;
            return true;
        }

        // NonAlloc buffer saturation loses unordered hits; retry before
        // resorting to an exceptional fully allocated query (>128 hits).
        private int CompleteRayHits(Vector3 origin, Vector3 direction, float distance,
            RaycastHit[] firstHits, out RaycastHit[] selectedHits)
        {
            int count = Physics.RaycastNonAlloc(origin, direction, firstHits,
                distance, groundAndCoverMask, QueryTriggerInteraction.Ignore);
            selectedHits = firstHits;
            if (count < firstHits.Length) return count;
            count = Physics.RaycastNonAlloc(origin, direction, crowdedRayHits,
                distance, groundAndCoverMask, QueryTriggerInteraction.Ignore);
            selectedHits = crowdedRayHits;
            if (count < crowdedRayHits.Length) return count;
            selectedHits = Physics.RaycastAll(origin, direction, distance,
                groundAndCoverMask, QueryTriggerInteraction.Ignore);
            return selectedHits.Length;
        }

        private void UpdatePlacement()
        {
            if (motor == null || motor.AimCamera == null)
            {
                placementValid = false;
                previewPoseCached = false;
                if (ghost != null) ghost.SetActive(false);
                return;
            }

            Transform cameraPose = motor.AimCamera.transform;
            Vector3 look = cameraPose.forward;
            Vector3 cameraPosition = cameraPose.position;
            Vector3 player = transform.position;
            float now = Time.unscaledTime;
            // Camera/player motion refreshes immediately; idle previews still
            // revalidate dynamic cover within 80ms. Release ALWAYS refreshes.
            if (previewPoseCached && ghost != null && ghost.activeSelf &&
                now < nextPreviewPhysicsRefresh &&
                player == previewPlayerPosition &&
                cameraPosition == previewCameraPosition && look == previewLook)
                return;
            previewPoseCached = true;
            previewPlayerPosition = player;
            previewCameraPosition = cameraPosition;
            previewLook = look;
            nextPreviewPhysicsRefresh = now + PreviewPhysicsMaxAgeSeconds;
            placementValid = false;
            Vector3 ahead = Vector3.ProjectOnPlane(look, Vector3.up).normalized;
            if (ahead.sqrMagnitude < 0.5f) ahead = transform.forward;
            // A normal 12-degree shoulder view should place cover nearby.
            // Raising the view smoothly extends reach to the configured max.
            float reach = Mathf.InverseLerp(-.55f, .4f, look.y);
            float reachLimit = Mathf.Lerp(minimumDistance, Mathf.Max(maximumDistance, minimumDistance),
                reach * reach);
            float desired = reachLimit;
            // Only shorten that reach for nearer walkable ground. Dropping
            // the ray below the minimum used to switch to a distant fallback.
            // Measure forward depth independently of the camera's shoulder
            // offset so looking at the player's feet cannot reverse the wall.
            float nearestGround = float.PositiveInfinity;
            RaycastHit[] cameraHitResults;
            int cameraHits = CompleteRayHits(cameraPosition,
                look, maximumDistance + 8f, forwardHits, out cameraHitResults);
            for (int i = 0; i < cameraHits; i++)
            {
                RaycastHit hit = cameraHitResults[i];
                if (hit.distance >= nearestGround || hit.normal.y < MinimumSupportNormal) continue;
                Collider surface = hit.collider;
                if (surface == null ||
                    AarisRivalHitReceiver.IsActiveSourceCollider(surface) ||
                    surface.transform.IsChildOf(transform) || surface.attachedRigidbody != null ||
                    (!(surface is TerrainCollider) &&
                        (surface.TryGetComponent<AarisGlooWallHealth>(out _) ||
                         CanShareFootprint(surface)))) continue;
                Vector3 flat = hit.point - player;
                flat.y = 0f;
                nearestGround = hit.distance;
                float targetDistance = Vector3.Dot(flat, ahead) <= 0f ? 0f : flat.magnitude;
                desired = Mathf.Clamp(targetDistance, minimumDistance, reachLimit);
            }
            // Center the wall on the projected sight line even when the
            // camera ray misses the floor. Limit side travel on camera cuts.
            Vector3 right = Vector3.Cross(Vector3.up, ahead);
            float sideLimit = Mathf.Min(.8f, minimumDistance * .45f);
            float side = Mathf.Clamp(Vector3.Dot(cameraPosition - player, right), -sideLimit, sideLimit);
            float depth = Mathf.Sqrt(Mathf.Max(0f, desired * desired - side * side));
            ahead = (ahead * depth + right * side).normalized;
            float distance = FindOpenDistance(player, ahead, desired);
            // The broad ice crest bows toward +Z, with the concave side
            // facing the player who placed the cover.
            // The fallback segments use that same convention. Point +Z
            // AWAY from the player: the open side then faces the player.
            // Preview and deployed cover must share this exact rotation.
            proposedRotation = Quaternion.LookRotation(ahead, Vector3.up);
            proposedPoint = player + ahead * Mathf.Max(minimumDistance, distance);

            // A root or a bank can leave one corner unsupported. On a bad
            // footprint only, try one nearby depth on the same sight line.
            // Never move through a blocker or retry around a failed overlap.
            if (distance >= minimumDistance && !TrySupportedPlacement(player))
            {
                Vector3 original = proposedPoint;
                float alternate = distance - .65f;
                if (alternate < minimumDistance)
                {
                    float limit = Mathf.Min(maximumDistance, distance + .65f);
                    alternate = limit > distance ? FindOpenDistance(player, ahead, limit) : distance;
                }
                if (alternate >= minimumDistance && Mathf.Abs(alternate - distance) > .1f)
                {
                    proposedPoint = player + ahead * alternate;
                    if (!TrySupportedPlacement(player)) proposedPoint = original;
                }
            }

            // A deferred release needs fresh physics, but this hologram
            // will be hidden before rendering. Avoid a redundant UI update.
            if (ghost == null || releaseAfterLook) return;
            ghost.transform.SetPositionAndRotation(proposedPoint, proposedRotation);
            // The preview's material property block survives SetActive(false).
            // Write it only on first appearance or a valid/blocked transition.
            if (!ghostTintInitialized || ghostTintValid != placementValid)
            {
                AarisGlooWallVisuals.Tint(ghostRenderers, placementValid
                    ? new Color(0.22f, 0.95f, 0.48f, 0.40f)
                    : new Color(1f, 0.2f, 0.2f, 0.45f));
                ghostTintValid = placementValid;
                ghostTintInitialized = true;
            }
            if (!ghost.activeSelf) ghost.SetActive(true);
        }

        private bool TrySupportedPlacement(Vector3 player)
        {
            placementValid = false;
            if (!TryFindSupport(proposedPoint, player.y, out float centerY))
            {
                // A distant uphill/downhill target can exceed the original
                // vertical band. Extend only on a miss, bounded by reach and
                // walkable grade. Reject a detached shelf or ravine halfway.
                Vector3 run = proposedPoint - player;
                run.y = 0f;
                float depth = Mathf.Min(maximumDistance, run.magnitude);
                float span = depth * .84f + MaximumSupportStep;
                if (span <= SupportProbeHeight ||
                    !SampleSupport(proposedPoint, player.y, span, 0, out centerY)) return false;
                Vector3 normal = supportNormal;
                if (!SampleSupport(player + run * .5f, (player.y + centerY) * .5f,
                    1.1f, 1, out float middle) || Mathf.Abs(middle - player.y) > span * .5f ||
                    Mathf.Abs(centerY - middle) > span * .5f) return false;
                supportNormal = normal;
            }
            proposedPoint.y = centerY;
            Quaternion heading = proposedRotation;
            if (!TryFindFootprintSupport(centerY, out float bottom, out float top))
            {
                proposedRotation = heading;
                return false;
            }
            // Sink only the seam. The visual and full-height collider share
            // the fitted pose, including the two wings of the curved asset.
            proposedPoint.y = bottom - .018f;
            if (Mathf.Abs(centerY - player.y) > MaximumSupportStep)
            {
                Vector3 slopePath = proposedPoint - player;
                float length = slopePath.magnitude;
                if (length > .01f && FindOpenDistance(player, slopePath / length, length) < length)
                    return true;
            }
            placementValid = HasCoverClearance(top);
            return true;
        }

        // Keep the static tree exception. Existing ice is solid cover and
        // cannot become a floor or occupy the new wall's volume.
        private static bool CanShareFootprint(Collider other)
        {
            return other.attachedRigidbody == null && AarisFallingLeaves.HasTreeAncestry(other) &&
                !other.TryGetComponent<AarisGlooWallHealth>(out _);
        }

        private bool TryFindFootprintSupport(float centerY,
            out float bottom, out float top)
        {
            bottom = top = centerY;
            Vector3 half = AarisGlooWallVisuals.CoverSize * 0.5f;
            Vector3 center = AarisGlooWallVisuals.CoverCenter;
            Quaternion yaw = proposedRotation;
            Vector3 grade = supportNormal;
            // The old .45 m tolerance was measured across 3.78 m of width,
            // rejecting a perfectly smooth 7 degree hillside. Measure only
            // vertical deviations from the plane at the real tilted corners.
            // A centre terrain triangle may not represent both wings. Permit
            // one wider fit on continuous terrain, never across separate props.
            for (int pass = 0; pass < 2; pass++)
            {
                if (grade.y < MinimumSupportNormal) return false;
                Quaternion pose = Quaternion.FromToRotation(Vector3.up, grade) * yaw;
                bottom = top = centerY;
                float widthRise = 0f, depthRise = 0f;
                bool terrain = supportSurfaces[0] is TerrainCollider;
                for (int corner = 0; corner < 4; corner++)
                {
                    Vector3 local = new Vector3((corner & 1) == 0 ? -half.x : half.x,
                        0f, center.z + ((corner & 2) == 0 ? -half.z : half.z));
                    Vector3 offset = pose * local;
                    if (!SampleSupport(proposedPoint + offset, centerY + offset.y,
                        pass == 0 ? 1.25f : .65f, corner + 1, out float height)) return false;
                    terrain &= supportSurfaces[corner + 1] is TerrainCollider;
                    float residual = height - offset.y;
                    bottom = Mathf.Min(bottom, residual);
                    top = Mathf.Max(top, residual);
                    widthRise += (corner & 1) == 0 ? centerY - height : height - centerY;
                    depthRise += (corner & 2) == 0 ? centerY - height : height - centerY;
                }
                if (pass == 0 && terrain && top - bottom > .18f)
                {
                    Vector3 across = pose * Vector3.right, along = pose * Vector3.forward;
                    across.y = widthRise / (4f * half.x);
                    along.y = depthRise / (4f * half.z);
                    Vector3 fitted = Vector3.Cross(along, across).normalized;
                    if (fitted.y >= MinimumSupportNormal && Vector3.Dot(fitted, grade) > .92f)
                    {
                        grade = fitted;
                        continue;
                    }
                }
                if (top - bottom > MaximumSupportStep) return false;
                proposedRotation = pose;
                return true;
            }
            return false;
        }

        private float FindOpenDistance(Vector3 player, Vector3 ahead, float desired)
        {
            RaycastHit[] blockerHits;
            int count = CompleteRayHits(player + Vector3.up * 1.1f, ahead,
                desired, forwardHits, out blockerHits);
            float nearest = desired;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = blockerHits[i];
                float stop = hit.distance - 0.65f;
                if (stop >= nearest || hit.normal.y >= MinimumSupportNormal) continue;
                Collider obstacle = hit.collider;
                if (obstacle == null || obstacle is TerrainCollider || obstacle.transform.IsChildOf(transform) ||
                    AarisRivalHitReceiver.IsActiveSourceCollider(obstacle) ||
                    CanShareFootprint(obstacle)) continue;
                nearest = stop;
            }
            return nearest;
        }

        private bool TryFindSupport(Vector3 point, float playerY, out float height)
        {
            return SampleSupport(point, playerY, SupportProbeHeight, 0, out height);
        }

        private bool SampleSupport(Vector3 point, float expectedY, float span, int slot, out float height)
        {
            point.y = expectedY + span;
            RaycastHit[] supportHits;
            int count = CompleteRayHits(point, Vector3.down,
                2f * span, groundHits, out supportHits);
            height = float.NegativeInfinity;
            supportSurfaces[slot] = null;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = supportHits[i];
                if (hit.point.y <= height || hit.normal.y < MinimumSupportNormal) continue;
                Collider surface = hit.collider;
                if (surface == null || surface.attachedRigidbody != null || surface.transform.IsChildOf(transform))
                    continue;
                if (!(surface is TerrainCollider) &&
                    ((hit.point.y > expectedY + MaximumSupportStep && hit.normal.y > .995f) ||
                    surface.TryGetComponent<AarisGlooWallHealth>(out _) || CanShareFootprint(surface) ||
                    surface.GetComponentInParent<CharacterController>() != null)) continue;
                height = hit.point.y;
                supportSurfaces[slot] = surface;
                if (slot == 0) supportNormal = hit.normal;
            }
            return height >= -37.7f;
        }

        private bool HasCoverClearance(float supportTop)
        {
            // Physics excludes our own hierarchy. Test the entire upright
            // capsule segment against the tilted wall in its local space.
            Vector3 extent = AarisGlooWallVisuals.CoverSize * .5f;
            if (playerCapsule != null)
            {
                Quaternion inverse = Quaternion.Inverse(proposedRotation);
                Vector3 offset = inverse * (transform.TransformPoint(playerCapsule.center) - proposedPoint)
                    - AarisGlooWallVisuals.CoverCenter;
                Vector3 scale = transform.lossyScale;
                float radius = playerCapsule.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
                float margin = radius + .12f;
                Vector3 segment = inverse * Vector3.up *
                    Mathf.Max(0f, playerCapsule.height * Mathf.Abs(scale.y) * .5f - radius);
                if (Mathf.Abs(offset.x) <= extent.x + margin + Mathf.Abs(segment.x) &&
                    Mathf.Abs(offset.y) <= extent.y + margin + Mathf.Abs(segment.y) &&
                    Mathf.Abs(offset.z) <= extent.z + margin + Mathf.Abs(segment.z))
                    return false;
            }
            // Keep the clearance box aligned with the actual solid. Raising
            // its whole lower edge to the highest wing hid short obstacles.
            const float floorSkin = .055f, topSkin = .04f;
            Vector3 center = proposedPoint + proposedRotation * (AarisGlooWallVisuals.CoverCenter +
                Vector3.up * ((floorSkin + topSkin) * .5f));
            Vector3 halfSize = extent + new Vector3(.04f, (topSkin - floorSkin) * .5f, .04f);
            AarisNearbyColliders streamed = motor != null ? motor.CombatCover : null;
            if (streamed != null && streamed.HasPotentialInactiveObstacle(center, halfSize, proposedRotation))
                return false;
            int count = AarisPhysicsHitBuffer.OverlapBox(center, halfSize, proposedRotation,
                groundAndCoverMask, ref overlaps, 256, out Collider[] nearby);
            try
            {
                for (int i = 0; i < count; i++)
                {
                    Collider other = nearby[i];
                    if (other == null || other is TerrainCollider || other.transform.IsChildOf(transform) ||
                        AarisRivalHitReceiver.IsActiveSourceCollider(other) || CanShareFootprint(other)) continue;
                    // A shallow sampled step may occupy the buried seam. A
                    // nearby unseen low object, player, wall or roof may not.
                    bool support = false;
                    for (int slot = 0; slot < supportSurfaces.Length; slot++)
                        if (other == supportSurfaces[slot]) { support = true; break; }
                    if (!support || other.bounds.max.y > supportTop + .035f) return false;
                }
                return true;
            }
            finally
            {
                System.Array.Clear(overlaps, 0, Mathf.Min(count, overlaps.Length));
            }
        }

        private void OnApplicationPause(bool paused) { if (paused) CancelAim(); }
        private void OnApplicationFocus(bool focused) { if (!focused) CancelAim(); }
        // Keep one inactive hierarchy for a subsequent deploy. Active walls
        // retain their original collision and lifetime independently of the HUD.
        internal bool TryRetainWall(AarisGlooWallHealth wall)
        {
            if (!isActiveAndEnabled || idleWall != null ||
                Time.unscaledTime < allowWallPoolingAt) return false;
            idleWall = wall;
            wall.gameObject.SetActive(false);
            return true;
        }

        private void ReleaseIdleWall()
        {
            prepareCoverUntil = 0f;
            if (idleWall != null) Destroy(idleWall.gameObject);
            idleWall = null;
        }

        private void OnLowMemory()
        {
            allowWallPoolingAt = Time.unscaledTime + 60f;
            ReleaseIdleWall();
        }

        private void OnEnable() { Application.lowMemory += OnLowMemory; }

        private void OnDisable()
        {
            Application.lowMemory -= OnLowMemory;
            CancelAim();
            ReleaseIdleWall();
        }

        private void OnDestroy() { if (ghost != null) Destroy(ghost); }
    }

    [DisallowMultipleComponent]
    public sealed class AarisGlooWallHealth : MonoBehaviour, IAarisDamageableWithHealth
    {
        private float health, maximum, expiry;
#if UNITY_EDITOR
        private int damageTintPasses;
        // The scene soak snapshots these totals on either side of synchronous
        // TryFire. Damage from other frames and pool resets must stay outside.
        public static long DamageTintCount { get; private set; }
        public static long DamageTintTicks { get; private set; }
#endif
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private static readonly Unity.Profiling.ProfilerMarker DamageTintMarker =
            new Unity.Profiling.ProfilerMarker("Aaris.GlooWall.DamageTint");
#endif
        private Transform visual;
        private Renderer[] renderers;
        // The collider is full height immediately. Show the bulk of the ice
        // on that same frame, then settle its crest without a flat flash.
        private const float InitialHeight = .90f;
        private float reveal;
        private bool initialized;

        public float CurrentHealth => health;
        internal AarisOfflineGlooWall PoolOwner { get; set; }

        public void Initialize(float hp, float lifetime)
        {
            if (renderers == null)
            {
                visual = transform.Find("VisualRoot");
                renderers = GetComponentsInChildren<Renderer>(true);
            }
            else if (health < maximum)
            {
                AarisGlooWallVisuals.TintDamage(renderers, 1f);
            }
            maximum = Mathf.Max(1f, hp);
            health = maximum;
            expiry = Time.time + Mathf.Max(0.2f, lifetime);
            reveal = 0f;
            if (visual != null) visual.localScale = new Vector3(1f, InitialHeight, 1f);
            initialized = true;
        }

        private void Update()
        {
            if (!initialized) return;
            if (Time.time >= expiry) { Retire(); return; }
            if (reveal < 1f)
            {
                reveal = Mathf.Min(1f, reveal + Time.deltaTime / .10f);
                float remaining = 1f - reveal;
                float height = 1f - (1f - InitialHeight) * remaining * remaining * remaining;
                if (visual != null) visual.localScale = new Vector3(1f, height, 1f);
            }
        }

        public void ApplyDamage(float amount, GameObject attacker)
        {
            if (ApplyPelletDamage(amount)) FlushDamageTint();
        }

        internal bool ApplyPelletDamage(float amount)
        {
            if (!initialized || health <= 0f || float.IsNaN(amount) ||
                float.IsInfinity(amount) || amount <= 0f) return false;
            health = Mathf.Max(0f, health - amount);
            if (health > 0f) return true;
            Retire();
            return false;
        }

        internal void FlushDamageTint()
        {
            // A later pellet can retire the wall before the discharge ends.
            if (!initialized || health >= maximum) return;
            // Preserve the authored ice and frost submaterials even after damage.
            // Damage shifts each existing layer independently toward cracked ice.
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using var marker = DamageTintMarker.Auto();
#endif
#if UNITY_EDITOR
            damageTintPasses++;
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
            AarisGlooWallVisuals.TintDamage(renderers, health / maximum);
#if UNITY_EDITOR
            DamageTintTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
            DamageTintCount++;
#endif
        }

        private void Retire()
        {
            initialized = false;
            if (PoolOwner == null || !PoolOwner.TryRetainWall(this))
                Destroy(gameObject);
        }
    }

    internal static class AarisGlooWallVisuals
    {
        internal static readonly Vector3 CoverCenter = new Vector3(0f, 1.15f, -0.13f);
        internal static readonly Vector3 CoverSize = new Vector3(3.78f, 2.30f, 0.84f);

        private static Material solid, preview;
        private static GameObject cachedAuthoredPrefab;
        private static bool prefabResolved;
        private static Material cachedIce, cachedFrost;
        private static bool finishesResolved;
        private static readonly MaterialPropertyBlock block = new MaterialPropertyBlock();
        private static readonly List<Material> damageSlots = new List<Material>(2);
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetAuthoredArtCache()
        {
            cachedAuthoredPrefab = null;
            cachedIce = cachedFrost = null;
            prefabResolved = finishesResolved = false;
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        internal static IEnumerator PrewarmAuthoredArt()
        {
            // Use the same admission and import settle budget as other
            // optional Android assets. An immediate deployment can still load
            // its original art through the synchronous first-use fallback.
            ResourceRequest model = null;
            while (!prefabResolved && (model = AarisMobileStreamingFrameGate
                       .TryStartOptionalLoadAsync<GameObject>("AarisCombat/GlooWall")) == null)
                yield return null;
            if (model != null)
            {
                yield return model;
                if (!prefabResolved)
                {
                    cachedAuthoredPrefab = model.asset as GameObject;
                    prefabResolved = true;
                }
            }
            if (cachedAuthoredPrefab == null || finishesResolved) yield break;
            yield return null;
            ResourceRequest ice = null;
            while (!finishesResolved && (ice = AarisMobileStreamingFrameGate
                       .TryStartOptionalLoadAsync<Material>("AarisCombat/Materials/GlooWall-ArcticBlue")) == null)
                yield return null;
            if (ice == null) yield break;
            yield return ice;
            yield return null;
            ResourceRequest frost = null;
            while (!finishesResolved && (frost = AarisMobileStreamingFrameGate
                       .TryStartOptionalLoadAsync<Material>("AarisCombat/Materials/GlooWall-FrostHighlight")) == null)
                yield return null;
            if (frost == null) yield break;
            yield return frost;
            if (!finishesResolved)
            {
                cachedIce = ice.asset as Material;
                cachedFrost = frost.asset as Material;
                finishesResolved = true;
            }
        }
#endif

        private static GameObject AuthoredPrefab()
        {
            if (!prefabResolved)
            {
                cachedAuthoredPrefab = Resources.Load<GameObject>("AarisCombat/GlooWall");
                prefabResolved = true;
            }
            return cachedAuthoredPrefab;
        }

        private static void AuthoredFinishes(out Material ice, out Material frost)
        {
            if (!finishesResolved)
            {
                cachedIce = Resources.Load<Material>("AarisCombat/Materials/GlooWall-ArcticBlue");
                cachedFrost = Resources.Load<Material>("AarisCombat/Materials/GlooWall-FrostHighlight");
                finishesResolved = true;
            }
            ice = cachedIce;
            frost = cachedFrost;
        }

        private static Material Material(bool ghost)
        {
            if (ghost && preview != null) return preview;
            if (!ghost && solid != null) return solid;
            Shader shader = AarisShaderCache.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = AarisShaderCache.Find("Universal Render Pipeline/Simple Lit");
            if (shader == null) shader = AarisShaderCache.Find("Standard");
            if (shader == null) shader = AarisShaderCache.Find("Sprites/Default");
            if (shader == null) shader = AarisShaderCache.Find("Hidden/InternalErrorShader");
            if (shader == null)
                throw new System.InvalidOperationException("AARIS_OFFLINE_URP_SHADER_UNAVAILABLE");
            var mat = new Material(shader) { name = ghost ? "GlooPreviewLocal" : "GlooCoverLocal" };
            mat.SetColor(mat.HasProperty("_BaseColor") ? "_BaseColor" : "_Color",
                new Color(0.13f, 0.60f, 0.92f, ghost ? 0.4f : 1f));
            if (ghost)
            {
                if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
                if (mat.HasProperty("_SrcBlend")) mat.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                if (mat.HasProperty("_DstBlend")) mat.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.SetOverrideTag("RenderType", "Transparent");
                mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            }
            if (ghost) preview = mat; else solid = mat;
            return mat;
        }

        public static GameObject Create(string name, bool ghost)
        {
            var root = new GameObject(name);
            // Position real cover before its first physics registration.
            if (!ghost) root.SetActive(false);
            var visual = new GameObject("VisualRoot");
            visual.transform.SetParent(root.transform, false);
            var authoredModel = AuthoredPrefab();
            using var rendererLease = ListPool<Renderer>.Get(out var parts);
            if (authoredModel != null)
            {
                var art = Object.Instantiate(authoredModel, visual.transform, false);
                art.name = "LocalCurvedIceBarrier";
                using var colliderLease = ListPool<Collider>.Get(out var colliders);
                art.GetComponentsInChildren(true, colliders);
                foreach (var c in colliders)
                {
                    if (c == null) continue;
                    c.enabled = false;
                    Object.Destroy(c);
                }
                // The OBJ contains ArcticBlue and FrostHighlight submeshes.
                // Using one opaque material erased its authored ice contrast.
                // Fully authored walls use neither the preview nor the solid fallback.
                Material material = ghost ? Material(true) : null;
                Material ice = null, frost = null;
                if (!ghost) AuthoredFinishes(out ice, out frost);
                art.GetComponentsInChildren(true, parts);
                using var materialLease = ListPool<Material>.Get(out var slots);
                foreach (var renderer in parts)
                {
                    renderer.GetSharedMaterials(slots);
                    for (int i = 0; i < slots.Count; i++)
                    {
                        if (ghost) { slots[i] = material; continue; }
                        bool highlight = i > 0 || (slots[i] != null &&
                            slots[i].name.IndexOf("Frost", System.StringComparison.OrdinalIgnoreCase) >= 0);
                        Material finish = highlight ? frost : ice;
                        slots[i] = finish != null ? finish : Material(false);
                    }
                    renderer.SetSharedMaterials(slots);
                }
            }
            else
            {
                Material material = Material(ghost);
                Segment(visual.transform, "Center", Vector3.zero, Quaternion.identity,
                    new Vector3(2.55f, 2.30f, 0.37f), material);
                Segment(visual.transform, "LeftCurve", new Vector3(-1.46f, 0f, -0.25f),
                    Quaternion.Euler(0f, 24f, 0f), new Vector3(1.26f, 2.24f, 0.36f), material);
                Segment(visual.transform, "RightCurve", new Vector3(1.46f, 0f, -0.25f),
                    Quaternion.Euler(0f, -24f, 0f), new Vector3(1.26f, 2.24f, 0.36f), material);
                if (ghost) visual.GetComponentsInChildren(true, parts);
            }
            if (ghost)
            {
                // An uncommitted holographic preview is not physical cover.
                // Do not submit its meshes to shadow passes on mobile.
                foreach (var renderer in parts)
                {
                    renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    renderer.receiveShadows = false;
                }
            }
            else
            {
                // Unlike the visual, this collider stays FULL HEIGHT from the first frame.
                var col = root.AddComponent<BoxCollider>();
                col.center = CoverCenter;
                col.size = CoverSize;
            }
            return root;
        }

        private static void Segment(Transform parent, string name, Vector3 local,
            Quaternion rotation, Vector3 dimensions, Material material)
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = name;
            cube.transform.SetParent(parent, false);
            cube.transform.localPosition = local + Vector3.up * (dimensions.y * 0.5f);
            cube.transform.localRotation = rotation;
            cube.transform.localScale = dimensions;
            var collider = cube.GetComponent<Collider>();
            if (collider != null)
            {
                collider.enabled = false;
                Object.Destroy(collider);
            }
            cube.GetComponent<Renderer>().sharedMaterial = material;
        }

        // Reading a cold Material on the first bullet initializes both property
        // tables during TryFire. Mirror the two fixed resource colors here.
        // test_character_pose_and_curved_ice checks them against the .mat files.
        private static readonly Color ArcticBlue = new Color(0.94f, 0.97f, 0.98f, 1f);
        private static readonly Color FrostHighlight = new Color(0.855f, 0.91f, 0.925f, 1f);

        private static Color DamageBaseColor(Material finish)
        {
            if (ReferenceEquals(finish, cachedIce)) return ArcticBlue;
            if (ReferenceEquals(finish, cachedFrost)) return FrostHighlight;
            // Replacement and procedural materials retain their own live color.
            return finish.HasProperty(BaseColorId) ? finish.GetColor(BaseColorId) : finish.color;
        }

        // Damage preserves two authored material tones. Only the preview uses a
        // single color; no duplicated material instances are allocated.
        public static void TintDamage(Renderer[] renderers, float healthFraction)
        {
            if (renderers == null) return;
            bool undamaged = healthFraction >= 1f;
            float cracks = 1f - Mathf.Clamp01(healthFraction);
            Color damage = Color.Lerp(Color.white, new Color(1f, .53f, .48f), cracks);
            foreach (var renderer in renderers)
            {
                if (renderer == null) continue;
                renderer.GetSharedMaterials(damageSlots);
                for (int slot = 0; slot < damageSlots.Count; slot++)
                {
                    if (undamaged)
                    {
                        renderer.SetPropertyBlock(null, slot);
                        continue;
                    }
                    Material finish = damageSlots[slot];
                    if (finish == null) continue;
                    Color authored = DamageBaseColor(finish);
                    Color tint = authored * damage;
                    block.Clear();
                    block.SetColor(BaseColorId, tint);
                    block.SetColor(ColorId, tint);
                    renderer.SetPropertyBlock(block, slot);
                }
                damageSlots.Clear();
            }
        }

        public static void Tint(Renderer[] renderers, Color tint)
        {
            if (renderers == null) return;
            block.Clear();
            block.SetColor("_BaseColor", tint);
            block.SetColor("_Color", tint);
            for (int i = 0; i < renderers.Length; i++)
                if (renderers[i] != null) renderers[i].SetPropertyBlock(block);
        }
    }
}
