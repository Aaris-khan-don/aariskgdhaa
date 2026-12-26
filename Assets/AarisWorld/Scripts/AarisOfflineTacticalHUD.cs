using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    /// <summary>
    /// Two small, offline tactical actions wired to the existing player and weapon
    /// camera. The regular five-button battle HUD is not replaced or rewritten.
    /// </summary>
    [DisallowMultipleComponent, DefaultExecutionOrder(250)]
    public sealed partial class AarisOfflineTacticalHUD : MonoBehaviour
    {
        private static AarisOfflineTacticalHUD activeHud;
        [SerializeField, Range(0, 10)] private int fragGrenades = 3;
        [SerializeField, Min(0.3f)] private float grenadeCooldown = 1.1f;

        [Header("Medical supplies (streamed offline loot)")]
        [SerializeField, Range(1, 5)] private int maxMedkits = 5;
        [SerializeField, Range(25f, 100f)] private float medicalHealing = 75f;
        private const int MaxMedicalVisuals = 8;
        private const float MedicalActivationMetres = 42f;
        private const float MedicalScanMovementMetres = 8f;
        private const float SupplyCueRange = 11f;
        private const float SupplyCueInterval = 0.24f;
        // Release only inactive cached medical/helmet models on Android
        // memory pressure. Keep the original active pickups untouched.
        private const int MaxMedicalPoolReleasesPerFrame = 2;
        private const int MaxMedicalSpawnProbesPerFrame = 2;
        // Even rejected/distant sites consume CPU. Budget all candidate
        // visits on Android, not only expensive physics/visual spawn probes.
        private const int MaxMobileMedicalCandidateChecksPerFrame = 48;
        private class MedicalSite
        {
            public Vector3 position;
            public GameObject visual;
            public int rounds = 24;
            public AarisSupplyKind kind;
            public int compoundCandidate = -1;
            public bool taken;
            public bool premiumArmor;
            public bool rooftop;
            public AarisArchitecturalTraversal roof;
            public int level = 1;
            public Vector2 compoundOffset;
            public float retry;

            public AarisWeaponSpec AmmoSource => (this as OwnerSupply)?.ammoSource;

            // Mutate the lock on the discarded item itself. A copy would
            // forget that the player already walked out of pickup range.
            public bool AllowsAutoPickup(float squaredDistance, float now) =>
                !(this is OwnerSupply item) || item.ownerLock.AllowsAutoPickup(squaredDistance, now);
        }
        // 88 entry packs, their room canisters, bonus sites and field supplies.
        private readonly List<MedicalSite> medicalSites = new List<MedicalSite>(640);
        private const int RuntimeMedicalCapacity = AarisCompoundLootPlan.MaximumRuntimeHomes * 2;
        private readonly MedicalSite[] runtimeMedicalSites = CreateRuntimeMedicalSlots();
        private readonly MedicalSite[] runtimeGlooSites =
            CreateRuntimeMedicalSlots(AarisCompoundLootPlan.MaximumRuntimeHomes * AarisRoomLoot.MaxRooms);
        private readonly MedicalSite[] runtimeBonusSites =
            CreateRuntimeMedicalSlots(AarisCompoundLootPlan.MaximumRuntimeHomes * 2);
        private int runtimeMedicalSlotsUsed, runtimeGlooSlotsUsed, runtimeBonusSlotsUsed;
        public int RuntimeMedicalCompoundCount => runtimeMedicalSlotsUsed / 2;
        private readonly List<MedicalSite> activeMedicalSites = new List<MedicalSite>(MaxMedicalVisuals);
        private bool medicalSitesLoaded, medicalCandidatesCached;
        // Build the logical pickup list and its buckets during the flight.
        // No pickup, renderer or physics query can see a partial index.
        private int medicalDocumentCursor, medicalIndexCursor;
        private int indexedRoofs;
        private const int RoofCapacity = 32;
        private int medicalSpawnCursor = -1, medicalCandidateCount;
        private int roomSearchCursor, firstCanisterOrdinal;
        private float closestCanisterSquared;
        private int replacementFrame = -1, farthestCase;
        private float farthestCaseSquared;
        private Vector3 replacementOrigin;
        private AarisChunkSpatialIndex medicalSiteIndex;
        private Vector2 medicalScanOrigin;
        private float nextMedicalPickup, nextSupplyCue;
        private LineRenderer supplyCue;
        private Transform supplyCueTarget;

        private struct IdleSupply
        {
            internal AarisSupplyKind kind;
            internal GameObject root;
        }

        // One cap across all variants. Only exact matches bypass the build gate.
        private readonly List<IdleSupply> medicalVisualPool = new List<IdleSupply>(MaxMedicalVisuals);
        private bool lowMemoryPending;
        private float medicalPoolAllowedAt;
        private readonly Collider[] medicalHits = new Collider[20];
        // A grenade release checks two endpoints and the swept path. Reuse
        // scratch per player; ordinary throws do not allocate three hit arrays.
        // Saturated native results still fall back to exhaustive All queries.
        private Collider[] grenadeOverlapHits = new Collider[16];
        private RaycastHit[] grenadeSweepHits = new RaycastHit[16];
        private RaycastHit[] medicalSightHits = new RaycastHit[24];
        private Terrain[] medicalTerrains;
        private AarisNearbyColliders medicalNearbyColliders;
        private AarisOfflineHealth medicalHealth;
        private AarisBattleActions medicalBattle;
        private CharacterController medicalController;
        private Text medicalText;
        private Image medicalBacking, wallBacking, grenadeBacking;
        private Button healButton, grenadeControl;
        private int medkits, shownMedkits = -1, shownSeconds = -1;
        private bool healing;
        internal bool UsingMedkit => healing;
        private int backpackLevel;
        private int MedkitCapacity => maxMedkits + backpackLevel * 3;
        private AarisWeaponInventory inventory;
        private float healEnd, healthAtHealStart, nextMedicalScan;
        private uint damageRevisionAtHealStart;
        private int attackSequenceAtHealStart;
        private AarisThirdPersonPlayer motor;
        private AarisOfflineGlooWall gloo;
        private AarisGlooTouchButton wallTouch;
        private AarisFragTouchPreview fragTouch;
        private AarisGrenadeTrajectory grenadeTrajectory;
        private bool grenadeAimRequested, grenadeReleaseAfterCamera;
        private AarisBattleActions tacticalCombat;
        internal bool HasCommittedTacticalTouch => tacticalCombat != null &&
            tacticalCombat.HasCommittedTacticalTouch;
        internal bool HoldingGunFire => tacticalCombat != null &&
            tacticalCombat.FireHeld && tacticalCombat.IsArmed;
        private AarisWeaponLootWorld compoundLootWorld;
        private bool compoundSuppliesLoaded;
        public int GuaranteedCompoundCount { get; private set; }
        public bool GrenadeAiming => grenadeAimRequested;
        private AarisOfflineDrop drop;
        private AarisVehicleSession vehicle;
        private Canvas canvas;
        private GraphicRaycaster raycaster;
        private RectTransform safe;
        private RectTransform medkitButton, helmetFill, vestFill;
        private Image healthRing;
        private Text wallLabel, grenadeLabel;
        private float nextThrow;
        private float nextOptionalComponentRefresh;
        private int shownWalls = -1, shownGrenades = -1;
        private Rect previousSafeArea;
        private float nextSafeAreaPollAt;
        private Vector2Int previousScreen;
        private bool initialized;

        // Button callbacks and keyboard input share the same control authority.
        // Update still runs while timeScale is zero, and disabled components
        // can still receive a callback from an already-created UI Button.
        private bool HasTacticalAuthority => isActiveAndEnabled && Time.timeScale > 0f &&
            motor != null && motor.isActiveAndEnabled &&
            (medicalHealth == null || !medicalHealth.IsDead);
        private bool AcceptsTacticalInput =>
            HasTacticalAuthority && !AarisTacticalAwareness.BlocksPlayerInput(transform);

        internal int MedkitCount => medkits;
        internal int WallCount => gloo != null ? gloo.Count : 0;
        internal int GrenadeCount => fragGrenades;

        internal static bool TryGetWallDragOrigin(int id, out Vector2 origin)
        {
            origin = default;
            return activeHud != null && activeHud.wallTouch != null &&
                activeHud.wallTouch.TryGetDragOrigin(id, out origin);
        }

        internal static bool CapturesScreenPosition(Vector2 position)
        {
            AarisOfflineTacticalHUD hud = activeHud;
            if (hud == null || hud.canvas == null || !hud.canvas.isActiveAndEnabled) return false;
            return (hud.wallTouch != null && Contains(hud.wallTouch.transform, position)) ||
                (hud.fragTouch != null && Contains(hud.fragTouch.transform, position)) ||
                Contains(hud.medkitButton, position);
        }

        private static bool Contains(Transform control, Vector2 point) => control is RectTransform rect &&
            rect.gameObject.activeInHierarchy && RectTransformUtility.RectangleContainsScreenPoint(rect, point);

        internal bool TryGetHeldSupply(out AarisSupplyKind kind)
        {
            kind = AarisSupplyKind.Medkit;
            if (!initialized) return false;
            if (!healing)
            {
                if (grenadeAimRequested && fragGrenades > 0 &&
                    Time.time >= nextThrow && motor != null && motor.AimCamera != null)
                    kind = AarisSupplyKind.FragPickup;
                else if (gloo != null && gloo.Aiming)
                    kind = AarisSupplyKind.GlooCanister;
                else return false;
            }
            return AcceptsTacticalInput && (drop == null || drop.HasLanded) &&
                (vehicle == null || !vehicle.IsDriving);
        }

        // Crate hints must not offer PICK when medkit storage is full,
        // disabled, or input authority is suspended.
        internal bool CanReceiveDeathCrateMedkits =>
            AcceptsTacticalInput && medkits < MedkitCapacity;

        // Atomic transfer from a bot crate, capped by the player's authored kit capacity.
        internal int AddDeathCrateMedkits(int amount)
        {
            if (!AcceptsTacticalInput || amount <= 0) return 0;
            int received = Mathf.Min(amount, Mathf.Max(0, MedkitCapacity - medkits));
            medkits += received;
            if (received > 0) shownMedkits = -1;
            return received;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            EnsureForPlayer(FindFirstObjectByType<AarisThirdPersonPlayer>());
        }

        internal static void EnsureForPlayer(AarisThirdPersonPlayer player)
        {
            if (player == null) return;
            bool hasDamageReceiver = false;
            foreach (var receiver in player.GetComponents<MonoBehaviour>())
                if (receiver is IAarisDamageable) { hasDamageReceiver = true; break; }
            if (!hasDamageReceiver) player.gameObject.AddComponent<AarisOfflineHealth>();
            if (player.GetComponent<AarisOfflineHealth>() != null &&
                player.GetComponent<AarisOfflineMatchEnd>() == null)
                player.gameObject.AddComponent<AarisOfflineMatchEnd>();
            if (player.GetComponent<AarisOfflineGlooWall>() == null)
                player.gameObject.AddComponent<AarisOfflineGlooWall>();
            if (player.GetComponent<AarisOfflineTacticalHUD>() == null)
                player.gameObject.AddComponent<AarisOfflineTacticalHUD>();
            AarisTacticalAwareness.EnsureForPlayer(player);
        }

        private void Start()
        {
            motor = GetComponent<AarisThirdPersonPlayer>();
            tacticalCombat = GetComponent<AarisBattleActions>();
            compoundLootWorld = FindFirstObjectByType<AarisWeaponLootWorld>();
            grenadeTrajectory = GetComponent<AarisGrenadeTrajectory>();
            if (grenadeTrajectory == null) grenadeTrajectory = gameObject.AddComponent<AarisGrenadeTrajectory>();
            gloo = GetComponent<AarisOfflineGlooWall>();
            if (gloo != null) gloo.BindTacticalHud(this);
            inventory = GetComponent<AarisWeaponInventory>();
            if (inventory != null) inventory.BindTacticalHud(this);
            drop = GetComponent<AarisOfflineDrop>();
            vehicle = GetComponent<AarisVehicleSession>();
            medicalHealth = GetComponent<AarisOfflineHealth>();
            medicalBattle = GetComponent<AarisBattleActions>();
            medicalController = GetComponent<CharacterController>();
            medicalTerrains = Terrain.activeTerrains;
            medicalNearbyColliders = FindFirstObjectByType<AarisNearbyColliders>();
            if (motor == null || gloo == null) { enabled = false; return; }
            // Preprocessor directives cannot split an else branch without
            // confusing C# syntax validation. Keep this guard well formed in
            // Editor and Android configurations while preserving the original
            // flight-only deferred HUD construction behavior.
            bool deferTacticalHud = false;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (drop != null && !drop.HasLanded)
            {
                deferTacticalHud = true;
                StartCoroutine(BuildAfterAndroidFlightFrames());
            }
#endif
            if (!deferTacticalHud)
            {
                Build();
                initialized = true;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            // Stage the original authored grenade prefab/materials before the
            // first throw, without adding visuals or physics to scene startup.
            StartCoroutine(AarisOfflineFragGrenade.PrewarmGrenadeAssets());
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private IEnumerator BuildAfterAndroidFlightFrames()
        {
            // Spread optional UI allocation away from first-frame render setup.
            // In ground-start scenes Build() above stays immediate.
            yield return null;
            yield return null;
            if (!isActiveAndEnabled) yield break;
            RefreshOptionalComponents(true);
            Build();
            // A new overlay must never intercept aircraft/drop controls
            // before its first Update has had a chance to hide it.
            bool onFoot = Time.timeScale > 0f && (drop == null || drop.HasLanded) &&
                          (vehicle == null || !vehicle.IsDriving);
            if (!onFoot)
            {
                canvas.enabled = false;
                raycaster.enabled = false;
            }
            initialized = true;
        }
#endif

        // Stripped player prefabs can omit either optional component. Poll for
        // late additions at most once per second, never on every render frame.
        private void RefreshOptionalComponents(bool force = false)
        {
            if (!force && Time.unscaledTime < nextOptionalComponentRefresh) return;
            nextOptionalComponentRefresh = Time.unscaledTime + 1f;
            if (drop == null) drop = GetComponent<AarisOfflineDrop>();
            if (vehicle == null) vehicle = GetComponent<AarisVehicleSession>();
            if (inventory == null) inventory = GetComponent<AarisWeaponInventory>();
        }

        private void Update()
        {
            // Android lowMemory is an event callback: defer Unity object
            // destruction to Update and amortize it over rendered frames.
            // Even while the tactical HUD is not initialized or is hidden
            // during an aerial/vehicle transition, idle caches can be freed.
            ReleaseInactiveMedicalPoolAcrossFrames();
            if (!initialized) return;
            RefreshOptionalComponents();
            bool onFoot = HasTacticalAuthority && (drop == null || drop.HasLanded) &&
                (vehicle == null || !vehicle.IsDriving);
            if (canvas != null && canvas.enabled != onFoot)
            {
                canvas.enabled = onFoot;
                raycaster.enabled = onFoot;
            }
            if (!onFoot || !AcceptsTacticalInput)
            {
                StopHealing();
                SetSupplyCue(null);
                // Floor and roof cases can appear on the final glide. The
                // same spatial scan and native-work budget apply on approach.
                if (Time.timeScale > 0f && drop != null && drop.isActiveAndEnabled)
                {
                    bool nearGround = drop.IsUnderCanopy && !drop.ShouldDeferGroundLoot;
                    if (nearGround) StreamMedicalSites();
#if UNITY_ANDROID && !UNITY_EDITOR
                    if (!nearGround && !medicalSitesLoaded && !drop.HasLanded)
                        PrepareMedicalSites();
#endif
                }
                // Canvas.enabled=false does not invoke the touch button's OnDisable.
                // Clear its pointer ID so re-entering on-foot mode never locks WALL.
                if (wallTouch != null) wallTouch.CancelHold();
                else if (gloo.Aiming) gloo.CancelAim();
                if (fragTouch != null) fragTouch.Clear();
                else SetGrenadeAim(false);
                return;
            }
            if (Input.GetKeyDown(KeyCode.Q)) SetGrenadeAim(true);
            if (Input.GetKeyUp(KeyCode.Q)) CommitGrenadeAim();
            if (Input.GetKeyDown(KeyCode.M)) StartHealing();
            // Weapon keyboard actions execute at order 310, after this HUD.
            // Resolve the channel in LateUpdate so the expiry frame observes
            // every Update input, including a same-frame weapon switch.
            StreamMedicalSites();
            if (healing)
            {
                int seconds = Mathf.CeilToInt(Mathf.Max(0f, healEnd - Time.time));
                if (seconds != shownSeconds)
                {
                    shownSeconds = seconds;
                    medicalText.text = AarisWeaponHUD.AmmoNumber(seconds);
                }
            }
            else if (shownMedkits != medkits || shownSeconds >= 0)
            {
                shownMedkits = medkits;
                shownSeconds = -1;
                medicalText.text = AarisWeaponHUD.AmmoNumber(medkits);
            }
            if (AarisMobileHudStyle.DetailedHud)
            {
                SetProtectionFill(helmetFill, medicalHealth != null ? medicalHealth.HelmetProtection : 0f);
                SetProtectionFill(vestFill, medicalHealth != null ? medicalHealth.VestProtection : 0f);
            }
            else if (medicalHealth != null)
            {
                float fraction = Mathf.Clamp01(medicalHealth.CurrentHealth /
                    Mathf.Max(1f, medicalHealth.MaximumHealth));
                float fill = Mathf.Round(fraction * 50f) / 50f;
                if (healthRing.fillAmount != fill) healthRing.fillAmount = fill;
                SetActionTint(healthRing, fraction <= .25f ? AarisMobileHudStyle.Danger : AarisMobileHudStyle.Mint);
            }
            SetActionTint(medicalBacking, medkits > 0 ? AarisMobileHudStyle.Mint : AarisMobileHudStyle.Inactive);
            if (healButton.interactable != (medkits > 0)) healButton.interactable = medkits > 0;
            if (shownWalls != gloo.Count)
            {
                shownWalls = gloo.Count;
                wallLabel.text = AarisWeaponHUD.AmmoNumber(shownWalls);
                SetActionTint(wallBacking, shownWalls > 0 ? AarisMobileHudStyle.Cool : AarisMobileHudStyle.Inactive);
            }
            if (shownGrenades != fragGrenades)
            {
                shownGrenades = fragGrenades;
                grenadeLabel.text = AarisWeaponHUD.AmmoNumber(shownGrenades);
                grenadeControl.interactable = shownGrenades > 0;
                SetActionTint(grenadeBacking, shownGrenades > 0 ? AarisMobileHudStyle.Warm : AarisMobileHudStyle.Inactive);
            }
        }

        private static void SetActionTint(Image graphic, Color color)
        {
            if (graphic.color != color) graphic.color = color;
        }

        public bool TryGiveGrenades(int amount)
        {
            // An inventory at capacity must decline the pickup, rather than
            // falsely reporting success and consuming the source item.
            if (amount <= 0 || fragGrenades >= 10) return false;
            // Saturate BEFORE addition: a very large grant must never
            // overflow the integer counter and accidentally clear ammo.
            fragGrenades += Mathf.Min(amount, 10 - fragGrenades);
            return true;
        }

        public void SetGrenadeAim(bool held)
        {
            if (held && (grenadeReleaseAfterCamera || !AcceptsTacticalInput ||
                fragGrenades <= 0 || Time.time < nextThrow)) return;
            grenadeReleaseAfterCamera = false;
            grenadeAimRequested = held;
            if (held)
            {
                if (wallTouch != null) wallTouch.CancelHold();
                else if (gloo != null) gloo.CancelAim();
                // The previous trigger must not stay latched when the
                // grenade takes over; Jump remains an independent action.
                TransferCombatToTactical();
                if (grenadeTrajectory != null) grenadeTrajectory.RefreshPreview();
            }
            else if (grenadeTrajectory != null) grenadeTrajectory.ResetForNewMatch();
        }

        // Only an accepted, uncancelled press owns a release. Fire, weapon swap,
        // gloo, focus loss and pointer exit revoke this latch immediately.
        internal void CommitGrenadeAim()
        {
            if (!grenadeAimRequested || grenadeReleaseAfterCamera) return;
            // Fast swipe/release or jump/release must use the camera and
            // capsule that this same frame will actually display.
            if (motor != null && (motor.HasPendingLook || motor.LookFingerId >= 0 ||
                motor.HasBufferedJump || HasCommittedTacticalTouch))
            {
                grenadeReleaseAfterCamera = true;
                return;
            }
            CompleteGrenadeRelease();
        }

        private void CompleteGrenadeRelease()
        {
            grenadeReleaseAfterCamera = false;
            if (grenadeAimRequested) ThrowFrag();
            SetGrenadeAim(false);
        }

        internal bool TryGetGrenadePreview(out Vector3 hand, out Vector3 origin, out Vector3 velocity)
        {
            hand = origin = velocity = Vector3.zero;
            if (!AcceptsTacticalInput || fragGrenades <= 0 || Time.time < nextThrow ||
                motor.AimCamera == null || (drop != null && !drop.HasLanded) ||
                (vehicle != null && vehicle.IsDriving)) return false;
            Vector3 forward = motor.AimCamera.transform.forward.normalized;
            Vector3 flat = Vector3.ProjectOnPlane(forward, Vector3.up).normalized;
            if (flat.sqrMagnitude < .1f) flat = transform.forward;
            Bounds bounds = medicalController != null && medicalController.enabled
                ? medicalController.bounds
                : new Bounds(transform.position + Vector3.up, new Vector3(.6f, 2f, .6f));
            hand = new Vector3(bounds.center.x, bounds.min.y + bounds.size.y * .70f, bounds.center.z);
            origin = hand + flat * .85f;
            velocity = forward * 16f + Vector3.up * 6f;
            return true;
        }

        internal void CancelForWeaponAction()
        {
            if (tacticalCombat != null) tacticalCombat.CancelCommittedTacticalTouch();
            CancelHealingForAction();
            SetGrenadeAim(false);
            if (fragTouch != null) fragTouch.Clear();
            if (wallTouch != null) wallTouch.CancelHold();
            else if (gloo != null) gloo.CancelAim();
        }

        internal void PrepareGlooAim()
        {
            SetGrenadeAim(false);
            if (fragTouch != null) fragTouch.Clear();
            CancelHealingForAction();
            // A live gun trigger keeps its own pointer, sight, cooldown and
            // reload state. Never synthesize a new press when cover goes up.
            // Released taps and melee still use the usual takeover rules.
            if (tacticalCombat == null) tacticalCombat = GetComponent<AarisBattleActions>();
            if (!HoldingGunFire) TransferCombatToTactical();
        }

        private void TransferCombatToTactical()
        {
            if (tacticalCombat == null) tacticalCombat = GetComponent<AarisBattleActions>();
            AarisEquippedGun released = tacticalCombat != null ?
                tacticalCombat.CaptureReadyReleasedTouch() : null;
            AarisBattleHUD.ReleaseFirePointers();
            if (inventory != null) inventory.InterruptForTacticalAction();
            else if (tacticalCombat != null) tacticalCombat.InterruptForTacticalAction();
            if (tacticalCombat != null) tacticalCombat.RestoreReadyReleasedTouch(released);
        }

        public void ResetForNewMatch()
        {
            CancelTacticalInput();
            grenadeAimRequested = false;
            nextThrow = 0f;
            if (grenadeTrajectory != null) grenadeTrajectory.ResetForNewMatch();
            if (gloo != null) gloo.ResetForNewMatch();
        }

        public void ThrowFrag()
        {
            if (!AcceptsTacticalInput || fragGrenades <= 0 || motor.AimCamera == null ||
                Time.time < nextThrow) return;
            // A throw is rare and irreversible: re-read late-added vehicle/drop
            // before consuming ammunition even inside the one-second poll window.
            RefreshOptionalComponents(true);
            if ((drop != null && !drop.HasLanded) ||
                (vehicle != null && vehicle.IsDriving)) return;
            Camera aim = motor.AimCamera;
            Vector3 forward = aim.transform.forward.normalized;
            Vector3 flat = Vector3.ProjectOnPlane(forward, Vector3.up).normalized;
            if (flat.sqrMagnitude < 0.1f) flat = transform.forward;
            // Use the actual stance capsule, not a standing-height spawn.
            // A blocked release must never teleport the grenade beyond a wall.
            if (!TryGetGrenadeRelease(flat, out Vector3 origin)) return;
            Vector3 velocity = forward * 16f + Vector3.up * 6f;
            if (inventory != null) inventory.InterruptForTacticalAction();
            if (gloo != null) gloo.CancelAim();
            AarisOfflineFragGrenade.Throw(origin, velocity, gameObject);
            SetGrenadeAim(false);
            // A stationary player could previously channel a medkit while
            // throwing a grenade: throwing is combat and cancels that channel.
            // Only cancel after a valid throw; cooldown/empty-ammo taps must
            // not waste or interrupt a medkit already in progress.
            if (healing) StopHealing();
            fragGrenades--;
            nextThrow = Time.time + grenadeCooldown;
        }

        private bool TryGetGrenadeRelease(Vector3 flat, out Vector3 origin)
        {
            const float radius = 0.15f; // 0.13m physical sphere plus clearance.
            Bounds bounds = medicalController != null && medicalController.enabled
                ? medicalController.bounds
                : new Bounds(transform.position + Vector3.up, new Vector3(0.6f, 2f, 0.6f));
            Vector3 hand = new Vector3(bounds.center.x,
                bounds.min.y + bounds.size.y * 0.70f, bounds.center.z);
            origin = hand + flat * 0.85f;

            // Keep all three exact clearance checks. A full NonAlloc buffer is
            // unordered/incomplete, so the shared helper promotes or falls back
            // to exhaustive queries before deciding whether a throw is safe.
            // An active rival companion supplies its current obstacle pose;
            // the old controller query shape must not block a vacated space.
            int count = AarisPhysicsHitBuffer.OverlapSphere(hand, radius, ~0,
                ref grenadeOverlapHits, 128, out Collider[] overlaps);
            for (int i = 0; i < count; i++)
                if (overlaps[i] != null &&
                    !AarisRivalHitReceiver.IsActiveSourceCollider(overlaps[i]) &&
                    !overlaps[i].transform.IsChildOf(transform))
                    return false;
            count = AarisPhysicsHitBuffer.SphereCast(new Ray(hand, flat), radius,
                0.85f, ~0, ref grenadeSweepHits, 128, out RaycastHit[] sweep);
            for (int i = 0; i < count; i++)
                if (sweep[i].collider != null &&
                    !AarisRivalHitReceiver.IsActiveSourceCollider(sweep[i].collider) &&
                    !sweep[i].collider.transform.IsChildOf(transform))
                    return false;
            count = AarisPhysicsHitBuffer.OverlapSphere(origin, radius, ~0,
                ref grenadeOverlapHits, 128, out overlaps);
            for (int i = 0; i < count; i++)
                if (overlaps[i] != null &&
                    !AarisRivalHitReceiver.IsActiveSourceCollider(overlaps[i]) &&
                    !overlaps[i].transform.IsChildOf(transform))
                    return false;
            return true;
        }

        private void Build()
        {
            activeHud = this;
            if (FindFirstObjectByType<EventSystem>() == null)
                new GameObject("Aaris Tactical Event System", typeof(EventSystem),
                    typeof(StandaloneInputModule));
            var canvasObject = new GameObject("Aaris Tactical Canvas", typeof(RectTransform),
                typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasObject.transform.SetParent(transform, false);
            canvas = canvasObject.GetComponent<Canvas>();
            raycaster = canvasObject.GetComponent<GraphicRaycaster>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 200;
            var scaler = canvasObject.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(960f, 540f);
            scaler.matchWidthOrHeight = 0.5f;

            safe = new GameObject("Safe Area", typeof(RectTransform)).GetComponent<RectTransform>();
            safe.SetParent(canvasObject.transform, false);
            safe.offsetMin = safe.offsetMax = Vector2.zero;
            RefreshSafeArea();

            wallLabel = CreateAction("Gloo Wall", new Vector2(1f, .5f),
                new Vector2(-306f, 70f), AarisMobileHudStyle.Icon.Shield, out wallBacking);
            wallTouch = wallBacking.gameObject.AddComponent<AarisGlooTouchButton>();
            wallTouch.Bind(gloo);
            grenadeLabel = CreateAction("Frag Grenade", new Vector2(1f, .5f),
                new Vector2(-337f, -40f), AarisMobileHudStyle.Icon.Grenade, out grenadeBacking);
            grenadeControl = AarisMobileHudStyle.BindButton(grenadeBacking, null);
            fragTouch = grenadeBacking.gameObject.AddComponent<AarisFragTouchPreview>();
            fragTouch.Bind(grenadeControl);
            fragTouch.BindOwner(this);
            medicalText = CreateAction("Medkit", Vector2.zero,
                new Vector2(240f, 170f), AarisMobileHudStyle.Icon.Medkit, out medicalBacking);
            medkitButton = medicalBacking.rectTransform;
            healButton = AarisMobileHudStyle.BindButton(medicalBacking, StartHealing);
            if (!AarisMobileHudStyle.DetailedHud)
            {
                healthRing = AarisMobileHudStyle.Graphic(medkitButton, "Player health",
                    Vector2.one * .5f, Vector2.zero, medkitButton.sizeDelta - Vector2.one * 9f,
                    AarisHudGlyphs.Ring, AarisMobileHudStyle.Mint);
                healthRing.type = Image.Type.Filled;
                healthRing.fillMethod = Image.FillMethod.Radial360;
                healthRing.fillOrigin = (int)Image.Origin360.Top;
                healthRing.rectTransform.SetAsFirstSibling();
                AarisHudGlyphs.ApplyCanvasShader(canvasObject.transform);
                return;
            }

            var plate = AarisMobileHudStyle.Backing(safe, "Protection", Vector2.up,
                new Vector2(80f, -168f), new Vector2(123f, 46f), true, AarisMobileHudStyle.Inactive);
            plate.raycastTarget = false;
            AarisMobileHudStyle.Symbol(plate.transform,
                AarisMobileHudStyle.SpriteFor(AarisMobileHudStyle.Icon.Helmet),
                new Vector2(-39f, 10f), new Vector2(21f, 21f), Color.white);
            AarisMobileHudStyle.Symbol(plate.transform,
                AarisMobileHudStyle.SpriteFor(AarisMobileHudStyle.Icon.Vest),
                new Vector2(-39f, -10f), new Vector2(21f, 21f), Color.white);
            helmetFill = CreateProtectionTrack(plate.rectTransform, "Helmet", 10f);
            vestFill = CreateProtectionTrack(plate.rectTransform, "Armor", -10f);
            AarisHudGlyphs.ApplyCanvasShader(canvasObject.transform);
        }

        private static RectTransform CreateProtectionTrack(RectTransform parent, string name, float y)
        {
            var track = new GameObject(name + " track", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            track.rectTransform.SetParent(parent, false);
            track.rectTransform.anchorMin = track.rectTransform.anchorMax = Vector2.one * .5f;
            track.rectTransform.anchoredPosition = new Vector2(9f, y);
            track.rectTransform.sizeDelta = new Vector2(64f, 5f);
            track.color = new Color(.25f, .32f, .40f);
            track.raycastTarget = false;
            var fill = new GameObject(name + " fill", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            fill.rectTransform.SetParent(track.rectTransform, false);
            fill.rectTransform.anchorMin = Vector2.zero;
            fill.rectTransform.anchorMax = Vector2.up;
            fill.rectTransform.offsetMin = fill.rectTransform.offsetMax = Vector2.zero;
            fill.color = new Color(.39f, .75f, .98f);
            fill.raycastTarget = false;
            return fill.rectTransform;
        }

        private static void SetProtectionFill(RectTransform fill, float percentage)
        {
            if (fill == null) return;
            var maximum = new Vector2(percentage, 1f);
            if (fill.anchorMax != maximum) fill.anchorMax = maximum;
        }

        private Text CreateAction(string name, Vector2 anchor, Vector2 offset,
            AarisMobileHudStyle.Icon icon, out Image backing)
        {
            backing = AarisMobileHudStyle.Backing(safe, name, anchor, offset,
                Vector2.one * 66f, false, AarisMobileHudStyle.Inactive);
            AarisMobileHudStyle.Symbol(backing.transform, AarisMobileHudStyle.SpriteFor(icon),
                new Vector2(-2f, 3f), Vector2.one * 48f, Color.white);
            var counter = AarisMobileHudStyle.Backing(backing.transform, "Quantity badge",
                Vector2.one * .5f, new Vector2(20f, -20f), Vector2.one * 24f, false, Color.white);
            counter.raycastTarget = false;
            counter.gameObject.AddComponent<Canvas>();
            return AarisMobileHudStyle.Number(counter.transform, "Quantity", Vector2.zero,
                new Vector2(22f, 22f), 13);
        }

        private void RefreshSafeArea()
        {
            if (safe == null || Screen.width <= 0 || Screen.height <= 0) return;
            var screen = new Vector2Int(Screen.width, Screen.height);
            if (previousScreen == screen && Time.unscaledTime < nextSafeAreaPollAt)
                return;
            nextSafeAreaPollAt = Time.unscaledTime + 0.4f;
            Rect area = AarisMobileHudStyle.SafeArea;
            if (previousScreen == screen && previousSafeArea == area) return;
            previousScreen = screen;
            previousSafeArea = area;
            safe.anchorMin = new Vector2(area.xMin / Screen.width, area.yMin / Screen.height);
            safe.anchorMax = new Vector2(area.xMax / Screen.width, area.yMax / Screen.height);
            safe.offsetMin = safe.offsetMax = Vector2.zero;
        }

        private bool LoadCompoundSupplies()
        {
            if (compoundLootWorld == null) compoundLootWorld = FindFirstObjectByType<AarisWeaponLootWorld>();
            AarisCompoundLootPlan plan = compoundLootWorld != null ? compoundLootWorld.CompoundPlan : null;
            if (compoundSuppliesLoaded && (plan == null || GuaranteedCompoundCount == plan.HomeCount)) return true;
            if (plan == null)
            {
                // Await a pending weapon import, but keep existing outdoor
                // medical supplies available if that import definitively fails.
                if (compoundLootWorld != null && !compoundLootWorld.CompoundPlanUnavailable) return false;
                compoundSuppliesLoaded = true;
                return true;
            }
            bool addedSites = false;
#if UNITY_ANDROID && !UNITY_EDITOR
            int limit = GuaranteedCompoundCount + 8;
#endif
            for (int i = GuaranteedCompoundCount; i < plan.HomeCount; i++)
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                // Late receipts after publication remain immediate. During
                // initial assembly the index cursor includes every new home.
                if (!medicalSitesLoaded && i == limit) return false;
#endif
                AarisCompoundLootPlan.Home home = plan.GetHome(i);
                int firstSite = medicalSites.Count;
                AarisRoomLoot layout = compoundLootWorld.RoomsFor(home.Origin);
                if (home.IsRuntime)
                {
                    if (!AppendRuntimeCompoundSupplies(home)) return false;
                }
                else
                {
                    if (home.SecondIndex >= 0)
                        medicalSites.Add(new MedicalSite { position = layout?.ammo ?? home.Center,
                            kind = AarisSupplyKind.Ammo, compoundCandidate = home.SecondIndex,
                            rounds = home.IsPremium ? 48 : 30 });
                    if (home.ThirdIndex >= 0)
                        medicalSites.Add(new MedicalSite { position = layout?.medical ?? home.Center,
                            kind = AarisSupplyKind.Medkit, compoundCandidate = home.ThirdIndex });
                    if (home.IsPremium)
                        medicalSites.Add(new MedicalSite { position = layout?.armor ?? home.Center,
                            kind = (i & 1) == 0 ? AarisSupplyKind.VestKit : AarisSupplyKind.Helmet,
                            compoundCandidate = home.FirstIndex, premiumArmor = true,
                            compoundOffset = layout == null ? new Vector2(.70f, .55f) :
                                RoomOffset(layout.armor, layout.rooms[0].gun) });
                }
                if (layout != null)
                {
                    if (layout.hasExtra && !layout.extraWeapon)
                    {
                        var bonus = home.IsRuntime ? runtimeBonusSites[runtimeBonusSlotsUsed++] : new MedicalSite();
                        bonus.position = layout.extra;
                        bonus.kind = layout.extraSupply;
                        bonus.compoundCandidate = home.FirstIndex;
                        bonus.compoundOffset = RoomOffset(layout.extra, layout.rooms[0].gun);
                        medicalSites.Add(bonus);
                    }
                    if (layout.hasRoof && layout.roofIndex >= 0)
                    {
                        var stock = home.IsRuntime ? runtimeBonusSites[runtimeBonusSlotsUsed++] : new MedicalSite();
                        stock.position = layout.roofStock;
                        stock.kind = layout.roofSupply;
                        stock.rooftop = true;
                        stock.compoundCandidate = layout.roofIndex;
                        stock.compoundOffset = RoomOffset(layout.roofStock, layout.roofGun);
                        medicalSites.Add(stock);
                    }
                    foreach (var room in layout.rooms)
                    {
                        var site = home.IsRuntime ? runtimeGlooSites[runtimeGlooSlotsUsed++] : new MedicalSite();
                        site.position = room.gloo;
                        site.kind = AarisSupplyKind.GlooCanister;
                        site.compoundCandidate = room.gunIndex;
                        site.compoundOffset = RoomOffset(room.gloo, room.gun);
                        medicalSites.Add(site);
                    }
                }
                // The index has reserved capacity for all eighteen eventual
                // runtime homes. Insert only this ready pack at its final pose.
                if (medicalSitesLoaded && medicalSiteIndex != null)
                    for (int siteIndex = firstSite; siteIndex < medicalSites.Count; siteIndex++)
                    {
                        Vector3 position = medicalSites[siteIndex].position;
                        medicalSiteIndex.Add(siteIndex, position.x, position.z, 0f, 0f);
                    }
                GuaranteedCompoundCount = i + 1;
                addedSites |= firstSite != medicalSites.Count;
            }
            if (addedSites)
            {
                medicalCandidatesCached = false;
                medicalSpawnCursor = -1;
                nextMedicalScan = 0f;
            }
            compoundSuppliesLoaded = true;
            return true;
        }

        private static Vector2 RoomOffset(Vector3 point, Vector3 gun) =>
            new Vector2(point.x - gun.x, point.z - gun.z);

        private static MedicalSite[] CreateRuntimeMedicalSlots(int capacity = RuntimeMedicalCapacity)
        {
            var slots = new MedicalSite[capacity];
            for (int i = 0; i < slots.Length; i++) slots[i] = new MedicalSite();
            return slots;
        }

        private bool AppendRuntimeCompoundSupplies(AarisCompoundLootPlan.Home home)
        {
            if (runtimeMedicalSlotsUsed + 2 > runtimeMedicalSites.Length ||
                compoundLootWorld == null ||
                !compoundLootWorld.TryGetCompoundCandidatePosition(home.SecondIndex, out Vector3 ammoPosition) ||
                !compoundLootWorld.TryGetCompoundCandidatePosition(home.ThirdIndex, out Vector3 medicalPosition))
                return false;
            MedicalSite ammo = runtimeMedicalSites[runtimeMedicalSlotsUsed++];
            ammo.position = ammoPosition; ammo.kind = AarisSupplyKind.Ammo;
            ammo.compoundCandidate = home.SecondIndex; ammo.rounds = 30;
            MedicalSite medical = runtimeMedicalSites[runtimeMedicalSlotsUsed++];
            medical.position = medicalPosition; medical.kind = AarisSupplyKind.Medkit;
            medical.compoundCandidate = home.ThirdIndex;
            medicalSites.Add(ammo); medicalSites.Add(medical);
            return true;
        }

        internal void NotifyRuntimeCompoundReady(AarisWeaponLootWorld world)
        {
            if (world == null || world.gameObject.scene.handle != gameObject.scene.handle) return;
            compoundLootWorld = world;
            // If HUD initialization has not run yet, its normal initial read
            // includes all ready homes. A late receipt only appends new IDs.
            if (medicalSitesLoaded && medicalSiteIndex != null) LoadCompoundSupplies();
        }

        private bool CanReceiveSite(MedicalSite site)
        {
            if (site.kind == AarisSupplyKind.Backpack) return backpackLevel < site.level;
            if (site.kind == AarisSupplyKind.Ammo)
                return inventory != null && inventory.CanReceiveFieldAmmo(site.AmmoSource);
            if (site.kind == AarisSupplyKind.Helmet || site.kind == AarisSupplyKind.VestKit)
            {
                if (medicalHealth == null) return false;
                bool helmet = site.kind == AarisSupplyKind.Helmet;
                if (site is OwnerSupply item)
                    return medicalHealth.CanEquipRecoveredArmor(helmet, site.premiumArmor, item.recoveredDurability);
                if (site.premiumArmor)
                    return helmet ? medicalHealth.CanEquipSupplyHelmet : medicalHealth.CanEquipSupplyVest;
            }
            return CanReceiveSupply(site.kind);
        }

        private void LoadMedicalSites()
        {
            try
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                // Medical and weapon loot share one prewarmed document. Do
                // not force Resources.Load/JSON parsing during landing.
                var doc = AarisLootDocument.AndroidCached;
#else
                var doc = AarisLootDocument.Load();
#endif
                if (doc == null || doc.schema != 1 || doc.sizeMetres != 2000 ||
                    doc.candidates == null)
                {
                    medicalDocumentCursor = -1;
                    return;
                }
                int end = doc.candidates.Length;
#if UNITY_ANDROID && !UNITY_EDITOR
                end = Mathf.Min(end, medicalDocumentCursor + 96);
#endif
                while (medicalDocumentCursor < end)
                {
                    int i = medicalDocumentCursor++;
                    var c = doc.candidates[i];
                    if (c == null || c.kind != "open" ||
                        !TrySupplyKind(i, out AarisSupplyKind kind) ||
                        float.IsNaN(c.x) || float.IsNaN(c.z) ||
                        float.IsInfinity(c.x) || float.IsInfinity(c.z) ||
                        Mathf.Abs(c.x) > 955f || Mathf.Abs(c.z) > 955f) continue;
                    // Reuse the same authored candidate data and spawn budget.
                    // Reserve the main spot for weapon loot at this candidate.
                    Vector3 position = new Vector3(c.x, 0f, c.z);
                    if (kind == AarisSupplyKind.GlooCanister || kind == AarisSupplyKind.FragPickup)
                        position.x += (i % 40 < 20 ? 1f : -1f) * 1.25f;
                    medicalSites.Add(new MedicalSite
                    {
                        position = position,
                        kind = kind,
                        level = kind == AarisSupplyKind.Backpack && (i / 40 & 1) != 0 ? 2 : 1
                    });
                }
                if (medicalDocumentCursor == doc.candidates.Length) medicalDocumentCursor = -1;
            }
            catch (System.Exception e)
            {
                medicalDocumentCursor = -1;
                Debug.LogWarning("Aaris medkits: " + e.GetType().Name);
            }
        }

        private static bool TrySupplyKind(int index, out AarisSupplyKind kind)
        {
            if (index % 5 == 0)
            {
                switch (index / 5 % 8)
                {
                    case 2: kind = AarisSupplyKind.Backpack; return true;
                    case 3: kind = AarisSupplyKind.VestKit; return true;
                    default:
                        kind = index / 5 % 2 == 0 ? AarisSupplyKind.Medkit : AarisSupplyKind.Helmet;
                        return true;
                }
            }

            switch (index % 20)
            {
                case 11: kind = AarisSupplyKind.Ammo; return true;
                case 7: kind = AarisSupplyKind.GlooCanister; return true;
                case 17: kind = AarisSupplyKind.FragPickup; return true;
                default: kind = default; return false;
            }
        }

        private bool CanReceiveSupply(AarisSupplyKind kind)
        {
            switch (kind)
            {
                case AarisSupplyKind.Medkit: return medkits < MedkitCapacity;
                case AarisSupplyKind.Helmet: return medicalHealth != null && medicalHealth.CanEquipHelmet;
                case AarisSupplyKind.VestKit: return medicalHealth != null && medicalHealth.CanEquipVest;
                case AarisSupplyKind.GlooCanister: return gloo.CanReceiveWall;
                case AarisSupplyKind.FragPickup: return fragGrenades < 10;
                default: return false;
            }
        }

        private bool CollectSupply(AarisSupplyKind kind)
        {
            switch (kind)
            {
                case AarisSupplyKind.Medkit:
                    medkits++;
                    return true;
                case AarisSupplyKind.VestKit:
                    return medicalHealth.TryEquipVest();
                case AarisSupplyKind.Helmet:
                    return medicalHealth.TryEquipHelmet();
                case AarisSupplyKind.GlooCanister:
                    gloo.AddWalls(1);
                    return true;
                case AarisSupplyKind.FragPickup:
                    return TryGiveGrenades(1);
                default: return false;
            }
        }

        private bool HasSupplyAuthority => AcceptsTacticalInput && (drop == null || drop.HasLanded) &&
            (vehicle == null || !vehicle.IsDriving);

        internal bool HasManualSupply => HasSupplyAuthority && manualSupply != null &&
            manualSupply.visual != null && CanReceiveSite(manualSupply) &&
            InSupplyReach(manualSupply.visual.transform.position - transform.position);

        internal AarisSupplyKind? DisplayedSupply => HasManualSupply ? manualSupply.kind : (AarisSupplyKind?)null;

        internal void TryPickDisplayedSupply(AarisSupplyKind kind)
        {
            if (!HasManualSupply || manualSupply.kind != kind || !CanCollectMedical(manualSupply)) return;
            int index = activeMedicalSites.IndexOf(manualSupply);
            if (index >= 0) TransferSupply(index);
        }

        internal bool TryPickNearbySupply()
        {
            if (!HasSupplyAuthority) return false;
            Vector3 feet = transform.position;
            int best = -1;
            float closest = float.PositiveInfinity;
            for (int i = 0; i < activeMedicalSites.Count; i++)
            {
                MedicalSite site = activeMedicalSites[i];
                if (site.visual == null || !CanReceiveSite(site)) continue;
                Vector3 delta = site.visual.transform.position - feet;
                float planar = delta.x * delta.x + delta.z * delta.z;
                if (planar > 2.15f * 2.15f || Mathf.Abs(delta.y) >= 1.25f ||
                    planar >= closest || !CanCollectMedical(site)) continue;
                best = i;
                closest = planar;
            }
            return best >= 0 && TransferSupply(best);
        }

        private bool TransferSupply(int index)
        {
            MedicalSite site = activeMedicalSites[index];
            if (site.kind == AarisSupplyKind.Backpack)
                backpackLevel = site.level;
            else if (site.kind == AarisSupplyKind.Ammo)
            {
                int added = inventory.AddFieldAmmo(site.rounds, site.AmmoSource);
                if (added == 0) return false;
                site.rounds -= added;
                if (site.rounds > 0)
                {
                    ProtectSupplyTransfer();
                    return true;
                }
            }
            else if (site is OwnerSupply armor &&
                (site.kind == AarisSupplyKind.Helmet || site.kind == AarisSupplyKind.VestKit))
            {
                if (!medicalHealth.TryEquipRecoveredArmor(site.kind == AarisSupplyKind.Helmet,
                    site.premiumArmor, armor.recoveredDurability)) return false;
            }
            else if (site.premiumArmor && medicalHealth != null)
            {
                bool equipped = site.kind == AarisSupplyKind.Helmet
                    ? medicalHealth.TryEquipSupplyHelmet() : medicalHealth.TryEquipSupplyVest();
                if (!equipped) return false;
            }
            else if (!CollectSupply(site.kind)) return false;
            ProtectSupplyTransfer();
            site.taken = true;
            RecycleMedicalCase(site);
            activeMedicalSites.RemoveAt(index);
            if (site is OwnerSupply item) ownerDrops.Remove(item);
            if (manualSupply == site) manualSupply = null;
            return true;
        }

        private static void ProtectSupplyTransfer()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            AarisMobileStreamingFrameGate.ProtectInteraction(
                AarisMobileStreamingFrameGate.FrameActivity.Loot, tailFrames: 0);
#endif
        }

        private void StartHealing()
        {
            if (!AcceptsTacticalInput) return;
            RefreshOptionalComponents(true);
            if (healing || medkits <= 0 || medicalHealth == null ||
                medicalHealth.IsDead || medicalHealth.CurrentHealth >=
                medicalHealth.MaximumHealth - 0.5f ||
                (drop != null && !drop.HasLanded) ||
                (vehicle != null && vehicle.IsDriving) || HasHealingConflict()) return;
            healing = true;
            healEnd = Time.time + 3f;
            healthAtHealStart = medicalHealth.CurrentHealth;
            damageRevisionAtHealStart = medicalHealth.DamageRevision;
            attackSequenceAtHealStart = medicalBattle != null ? medicalBattle.AttackSequence : 0;
            shownSeconds = -1;
        }

        // Existing inventory and Gloo input owners call this only after an
        // accepted action. Failed swaps/reloads do not consume or interrupt a kit.
        internal void CancelHealingForAction() => StopHealing();

        private bool HasHealingConflict()
        {
            Vector3 velocity = medicalController != null
                ? medicalController.velocity : Vector3.zero;
            return velocity.x * velocity.x + velocity.z * velocity.z > 0.04f ||
                (motor != null && (motor.HasLocomotionIntent || motor.IsInAir)) ||
                (medicalBattle != null && (medicalBattle.FireHeld ||
                    Time.time < medicalBattle.LastPunchTime + AarisBattleActions.PunchVisualDuration)) ||
                grenadeAimRequested || (gloo != null && gloo.Aiming) ||
                (inventory != null && (inventory.Aiming ||
                    (inventory.HasGun && inventory.Current.Reloading)));
        }

        private void StopHealing()
        {
            if (!healing) return;
            healing = false;
            shownSeconds = shownMedkits = -1;
        }

        private void UpdateHealing()
        {
            if (!healing) return;
            if (!AcceptsTacticalInput)
            {
                StopHealing();
                return;
            }
            if (medicalHealth == null || medicalHealth.IsDead ||
                medicalHealth.DamageRevision != damageRevisionAtHealStart ||
                medicalHealth.CurrentHealth + 0.001f < healthAtHealStart ||
                (medicalBattle != null && medicalBattle.AttackSequence != attackSequenceAtHealStart) ||
                HasHealingConflict())
            {
                StopHealing();
                return;
            }
            if (Time.time < healEnd) return;
            // Clear the completed channel before notifying health observers.
            // A synchronous observer cannot re-enter and consume a second kit.
            StopHealing();
            if (medkits > 0 && medicalHealth.CurrentHealth < medicalHealth.MaximumHealth)
            {
                medkits--;
                medicalHealth.RestoreHealth(medicalHealing);
            }
        }

        private void RefreshSupplyCue(Vector3 playerPosition)
        {
            float now = Time.unscaledTime;
            if (now < nextSupplyCue) return;
            nextSupplyCue = now + SupplyCueInterval;
            Camera observer = motor.AimCamera;
            if (observer == null || !observer.isActiveAndEnabled)
            {
                SetSupplyCue(null);
                return;
            }

            MedicalSite nearest = null, alternate = null;
            float bestDistance = SupplyCueRange * SupplyCueRange;
            float alternateDistance = bestDistance;
            foreach (MedicalSite site in activeMedicalSites)
            {
                if (site.visual == null || !site.visual.activeInHierarchy ||
                    !CanReceiveSite(site)) continue;
                Vector3 origin = site.visual.transform.position;
                float distance = (origin - playerPosition).sqrMagnitude;
                if (distance >= alternateDistance) continue;
                Vector3 point = observer.WorldToViewportPoint(origin + Vector3.up * .4f);
                if (point.z <= 0f || point.x < .04f || point.x > .96f ||
                    point.y < .04f || point.y > .96f) continue;
                if (distance < bestDistance)
                {
                    alternate = nearest;
                    alternateDistance = bestDistance;
                    nearest = site;
                    bestDistance = distance;
                }
                else
                {
                    alternate = site;
                    alternateDistance = distance;
                }
            }

            // Check the second candidate only when the closer one is blocked.
            // Both checks reuse the same buffer and the HUD draws one marker.
            if (nearest != null && CanCollectMedical(nearest, recheckOverflow: false))
                SetSupplyCue(nearest.visual.transform, nearest.kind);
            else
                SetSupplyCue(alternate != null && CanCollectMedical(alternate, recheckOverflow: false)
                    ? alternate.visual.transform : null, alternate?.kind ?? default);
        }

        private void SetSupplyCue(Transform target, AarisSupplyKind kind = default)
        {
            if (target == null)
            {
                if (supplyCue != null) supplyCue.enabled = false;
                supplyCueTarget = null;
                return;
            }
            if (supplyCue == null)
            {
                Material paint = AarisLootBeaconMaterial.Get();
                if (paint == null) return;
                var cue = new GameObject("Nearby supply cue");
                cue.transform.SetParent(transform, false);
                supplyCue = cue.AddComponent<LineRenderer>();
                supplyCue.sharedMaterial = paint;
                supplyCue.useWorldSpace = true;
                supplyCue.alignment = LineAlignment.View;
                supplyCue.positionCount = 2;
                supplyCue.startWidth = .06f;
                supplyCue.endWidth = .016f;
                supplyCue.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                supplyCue.receiveShadows = false;
            }
            if (supplyCueTarget != target)
            {
                Vector3 origin = target.position;
                supplyCue.SetPosition(0, origin + Vector3.up * .27f);
                supplyCue.SetPosition(1, origin + Vector3.up * .88f);
                Color tint = kind == AarisSupplyKind.Medkit
                    ? new Color(.31f, 1f, .72f, .97f) : new Color(1f, .78f, .32f, .94f);
                supplyCue.startColor = tint;
                tint.a = 0f;
                supplyCue.endColor = tint;
                supplyCueTarget = target;
            }
            supplyCue.enabled = true;
        }

        private void RefreshMedicalCandidates(Vector3 playerPosition)
        {
            medicalSpawnCursor = 0;
            roomSearchCursor = 0;
            firstCanisterOrdinal = -1;
            closestCanisterSquared = SupplyCueRange * SupplyCueRange;
            Vector2 position = new Vector2(playerPosition.x, playerPosition.z);
            if (medicalCandidatesCached && (position - medicalScanOrigin).sqrMagnitude <=
                MedicalScanMovementMetres * MedicalScanMovementMetres) return;
            medicalScanOrigin = position;
            medicalCandidateCount = medicalSiteIndex.Query(playerPosition.x, playerPosition.z,
                MedicalActivationMetres + MedicalScanMovementMetres, preserveSourceOrder: true);
            medicalCandidatesCached = true;
        }

        // Promote the room canister or the refill on this roof. Keep the
        // spatial index immutable: retries and a cached query still use
        // source ordinals, including a late expansion home's last item.
        private void PrioritizeRoomCanister(Vector3 playerPosition, float now,
            int scanCount, int limit, ref int visited)
        {
            while (roomSearchCursor < scanCount && visited < limit)
            {
                int ordinal = roomSearchCursor++;
                visited++;
                var site = medicalSites[medicalCandidateCount >= 0 ?
                    medicalSiteIndex.CandidateAt(ordinal) : ordinal];
                if ((!site.rooftop && site.kind != AarisSupplyKind.GlooCanister) || site.compoundCandidate < 0 ||
                    site.taken || now < site.retry || site.visual != null) continue;
                Vector3 delta = site.position - playerPosition;
                if (Mathf.Abs(delta.y) > 1.8f) continue;
                float distance = delta.sqrMagnitude;
                // Only one priority pack belongs to this room. The spawn pass
                // still visits every ordinal and validates the actual floor.
                if (distance < MedicalActivationMetres * MedicalActivationMetres &&
                    IsLocalPack(site, playerPosition))
                {
                    firstCanisterOrdinal = ordinal;
                    roomSearchCursor = scanCount;
                    break;
                }
                if (distance >= closestCanisterSquared) continue;
                firstCanisterOrdinal = ordinal;
                closestCanisterSquared = distance;
            }
        }

        private int SupplyOrdinal(int cursor)
        {
            if (firstCanisterOrdinal <= 0 || cursor > firstCanisterOrdinal) return cursor;
            return cursor == 0 ? firstCanisterOrdinal : cursor - 1;
        }

        private void AppendRoofSupplies()
        {
            if (medicalNearbyColliders == null || medicalSiteIndex == null) return;
            int count = Mathf.Min(RoofCapacity, medicalNearbyColliders.RoofLandingCount);
            if (indexedRoofs >= count) return;
            while (indexedRoofs < count)
            {
                var house = medicalNearbyColliders.RoofLandingAt(indexedRoofs++);
                if (house == null || !house.TryRoofLanding(out Vector3 p)) continue;
                medicalSiteIndex.Add(medicalSites.Count, p.x, p.z, 0f, 0f);
                medicalSites.Add(new MedicalSite { position = p, rooftop = true,
                    roof = house, kind = AarisSupplyKind.Medkit });
            }
            medicalCandidatesCached = false;
            medicalSpawnCursor = -1;
            nextMedicalScan = 0f;
        }

        internal static bool TryRoofFloor(AarisArchitecturalTraversal house, Vector3 landing,
            out Vector3 point, out Vector3 normal)
        {
            point = default;
            normal = Vector3.up;
            if (house == null || !house.isActiveAndEnabled ||
                !Physics.Raycast(landing + Vector3.up * .55f, Vector3.down,
                    out var hit, .9f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ||
                hit.transform != house.transform || hit.normal.y < .96f ||
                Mathf.Abs(hit.point.y - landing.y) > .25f) return false;
            if (Physics.Raycast(hit.point + Vector3.up * .1f, Vector3.up, 2f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) return false;
            point = hit.point;
            normal = hit.normal;
            return true;
        }

        private void PrepareMedicalSites()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            // The loot world owns the async manifest. Wait without doing
            // synchronous resource work or blocking the rest of the HUD.
            if (!AarisLootDocument.AndroidWarmupFinished) return;
#endif
            if (!LoadCompoundSupplies()) return;
            if (medicalDocumentCursor >= 0)
            {
                LoadMedicalSites();
                if (medicalDocumentCursor >= 0) return;
            }
            if (medicalSiteIndex == null)
            {
                int reservedCount = medicalSites.Count + RuntimeMedicalCapacity - runtimeMedicalSlotsUsed +
                    runtimeGlooSites.Length - runtimeGlooSlotsUsed +
                    runtimeBonusSites.Length - runtimeBonusSlotsUsed + RoofCapacity;
                if (medicalSites.Capacity < reservedCount) medicalSites.Capacity = reservedCount;
                medicalSiteIndex = new AarisChunkSpatialIndex(reservedCount, 64d, islandPoints: true);
            }
            int end = medicalSites.Count;
#if UNITY_ANDROID && !UNITY_EDITOR
            end = Mathf.Min(end, medicalIndexCursor + 32);
#endif
            while (medicalIndexCursor < end)
            {
                int i = medicalIndexCursor++;
                Vector3 position = medicalSites[i].position;
                medicalSiteIndex.Add(i, position.x, position.z, 0f, 0f);
            }
            if (medicalIndexCursor == medicalSites.Count) medicalSitesLoaded = true;
        }

        private void StreamMedicalSites()
        {
            if (!medicalSitesLoaded)
            {
                PrepareMedicalSites();
                if (!medicalSitesLoaded) return;
            }
            AppendRoofSupplies();
            float now = Time.unscaledTime;
            if (medicalSiteIndex == null && ownerDrops.Count == 0) return;
            bool refresh = medicalSpawnCursor < 0 && now >= nextMedicalScan;
            bool canCollect = drop == null || drop.HasLanded;
            bool checkPickup = canCollect && activeMedicalSites.Count > 0 && now >= nextMedicalPickup;
            if (!refresh && !checkPickup && medicalSpawnCursor < 0) return;
            Vector3 playerPosition = transform.position;
            if (refresh)
            {
                nextMedicalScan = now + 0.65f;
                if (medicalSiteIndex != null) RefreshMedicalCandidates(playerPosition);
                RefreshDroppedSupplies(playerPosition, now);
            }
            if (checkPickup)
            {
                nextMedicalPickup = now + 0.08f;
                manualSupply = null;
            }

            // On a constrained phone, let a dense pile retire one case per
            // frame. Keep scanning for manual prompts and far retirements.
            // The weapon world runs earlier. Do not retire a second pickup
            // hierarchy on its equip frame. Retry on the next frame, not at
            // the next 80 ms poll. Owner-locked manual prompts stay live.
            bool collectedThisFrame = AarisMobileStreamingFrameGate.PaceOptionalWork &&
                compoundLootWorld != null && compoundLootWorld.PlayerPickedUpThisFrame;
            if (collectedThisFrame && checkPickup) nextMedicalPickup = now;
            // Pickup follows nearby live cases only. At sprint speed a player
            // can cross several metres between the slower streaming scans.
            if (refresh || checkPickup)
            {
                for (int i = 0; i < activeMedicalSites.Count;)
                {
                    var site = activeMedicalSites[i];
                    if (site.visual == null)
                    {
                        if (supplyCueTarget == null) SetSupplyCue(null);
                        activeMedicalSites.RemoveAt(i);
                        continue;
                    }
                    Vector3 liveSitePosition = site.visual.transform.position;
                    float dx = liveSitePosition.x - playerPosition.x;
                    float dz = liveSitePosition.z - playerPosition.z;
                    float distanceSq = dx * dx + dz * dz;
                    bool canAutoTake = site.AllowsAutoPickup(distanceSq, now);
                    if (checkPickup && (!canAutoTake || !collectedThisFrame) &&
                        InSupplyReach(liveSitePosition - playerPosition) &&
                        CanReceiveSite(site) && CanCollectMedical(site))
                    {
                        if (canAutoTake && TransferSupply(i))
                        {
                            if (AarisMobileStreamingFrameGate.PaceOptionalWork)
                            {
                                collectedThisFrame = true;
                                nextMedicalPickup = now;
                            }
                            if (!site.taken) i++;
                            continue;
                        }
                        if (!canAutoTake && (manualSupply == null ||
                            distanceSq < (manualSupply.visual.transform.position - playerPosition).sqrMagnitude))
                            manualSupply = site;
                    }
                    if (refresh && distanceSq > 56f * 56f)
                    {
                        RecycleMedicalCase(site);
                        activeMedicalSites.RemoveAt(i);
                    }
                    else i++;
                }
                if (canCollect) RefreshSupplyCue(playerPosition);
            }

            if (collectedThisFrame || medicalSiteIndex == null || medicalSpawnCursor < 0) return;
            // The extra query margin keeps a resumed scan valid during movement.
            // A larger move (including a teleport) requires a fresh local scan.
            Vector2 playerXZ = new Vector2(playerPosition.x, playerPosition.z);
            if ((playerXZ - medicalScanOrigin).sqrMagnitude >
                MedicalScanMovementMetres * MedicalScanMovementMetres)
                RefreshMedicalCandidates(playerPosition);
            int scanCount = medicalCandidateCount >= 0 ? medicalCandidateCount : medicalSites.Count;
            int probes = 0;
            int candidateChecks = 0;
            bool budgetCandidateChecks = Application.platform == RuntimePlatform.Android;
            // Charge the ranking pass to the same 48 visits. A dense cell
            // resumes here without either a second query or a lost slot.
            if (roomSearchCursor < scanCount)
            {
                PrioritizeRoomCanister(playerPosition, now, scanCount,
                    budgetCandidateChecks ? MaxMobileMedicalCandidateChecksPerFrame : int.MaxValue,
                    ref candidateChecks);
                if (roomSearchCursor < scanCount) return;
            }
            while (medicalSpawnCursor < scanCount)
            {
                // Check BEFORE advancing the cursor: no authored site is lost.
                // Continue the same scan on the next rendered frame, while
                // retaining the separate two-physics-probe budget.
                if (budgetCandidateChecks &&
                    candidateChecks >= MaxMobileMedicalCandidateChecksPerFrame)
                    return;
                int ordinal = medicalSpawnCursor++;
                ordinal = SupplyOrdinal(ordinal);
                int siteIndex = medicalCandidateCount >= 0
                    ? medicalSiteIndex.CandidateAt(ordinal) : ordinal;
                var site = medicalSites[siteIndex];
                candidateChecks++;
                if (site.taken || site.visual != null || now < site.retry) continue;
                float dx = site.position.x - playerPosition.x;
                float dz = site.position.z - playerPosition.z;
                float candidateDistanceSquared = dx * dx + dz * dz;
                if (candidateDistanceSquared > MedicalActivationMetres * MedicalActivationMetres)
                    continue;
                // An upstairs pickup directly overhead must not lock out a
                // usable case on this floor. Leave open-ground Y (unresolved
                // until the physics probe) out of the preliminary ranking.
                if (site.compoundCandidate >= 0 || site.rooftop)
                    candidateDistanceSquared = SupplyRank(site, playerPosition, candidateDistanceSquared,
                        site.position.y - playerPosition.y);
                // A full pool must still admit a materially nearer pack. Far
                // source-order entries can otherwise hide a player's next home
                // indefinitely while remaining inside the 56m retention band.
                if (activeMedicalSites.Count >= MaxMedicalVisuals &&
                    FindMedicalReplacement(playerPosition, candidateDistanceSquared) < 0) continue;
#if UNITY_ANDROID && !UNITY_EDITOR
                // Request cold art before terrain and overlap probes. Other ready
                // kinds remain eligible and this site returns on the next scan.
                if (!AarisSupplyGeometry.Prepare(site.kind)) continue;
#endif
                if (TrySpawnMedicalCase(site, out bool deferredByBudget))
                    activeMedicalSites.Add(site);
                else if (deferredByBudget)
                {
                    // A busy optional model slot is not an invalid location.
                    // Retry this SAME authored site on the next frame rather
                    // than discarding it for five seconds at landing.
                    medicalSpawnCursor--;
                    return;
                }
                // House floors may be waking just as the player enters.
                // Retry them on the next local scan, without increasing the
                // probe budget or polling unreachable outdoor points faster.
                else if (site.compoundCandidate >= 0 || site.rooftop) site.retry = now + .65f;
                else site.retry = now + 5f;
                // Spread floor/overlap queries and new hierarchies across
                // rendered frames. Resume at the same authored slot order.
                if (++probes == MaxMedicalSpawnProbesPerFrame && medicalSpawnCursor < scanCount)
                    return;
            }
            medicalSpawnCursor = -1;
        }

        private static float FloorPenalty(float height) =>
            Mathf.Abs(height) > 1.8f ? 36f : 0f;

        private bool IsLocalPack(MedicalSite site, Vector3 playerPosition) =>
            (site.rooftop || site.kind == AarisSupplyKind.GlooCanister) && site.compoundCandidate >= 0 &&
            compoundLootWorld != null && compoundLootWorld.InPlayerRoom(site.compoundCandidate, playerPosition);

        // Give the room canister or rooftop pack the same retention as a
        // case at the player's feet. Use the same score for admission and
        // eviction so a scan cannot immediately replace the one it promoted.
        private float SupplyRank(MedicalSite site, Vector3 playerPosition, float planar, float height) =>
            Mathf.Abs(height) <= 1.8f && IsLocalPack(site, playerPosition)
                ? 0f : planar + FloorPenalty(height);

        private int FindMedicalReplacement(Vector3 playerPosition, float candidateDistanceSquared)
        {
            // The farthest live case is independent of the proposed site.
            // Read up to eight transforms once per unchanged pool, instead
            // of doing so again for every rejected candidate in a town.
            if (replacementFrame != Time.frameCount || replacementOrigin != playerPosition)
            {
                replacementFrame = Time.frameCount;
                replacementOrigin = playerPosition;
                farthestCaseSquared = 0f;
                farthestCase = -1;
                for (int i = 0; i < activeMedicalSites.Count; i++)
                {
                    MedicalSite retained = activeMedicalSites[i];
                    if (retained.visual == null) continue;
                    Vector3 delta = retained.visual.transform.position - playerPosition;
                    float squared = SupplyRank(retained, playerPosition, delta.x * delta.x + delta.z * delta.z, delta.y);
                    AarisMedicalSupplyAdmission.ConsiderFarthest(squared, i, ref farthestCaseSquared, ref farthestCase);
                }
            }
            return farthestCaseSquared > AarisMedicalSupplyAdmission.ReplacementThresholdSquared(candidateDistanceSquared)
                ? farthestCase : -1;
        }

        private MedicalSite SuspendMedicalReplacement(int index)
        {
            if (index < 0) return null;
            MedicalSite retained = activeMedicalSites[index];
            if (supplyCueTarget == retained.visual.transform) SetSupplyCue(null);
            retained.visual.SetActive(false);
            activeMedicalSites.RemoveAt(index);
            return retained;
        }

        private void RestoreMedicalReplacement(MedicalSite retained, int index)
        {
            if (retained == null || retained.visual == null) return;
            retained.visual.SetActive(true);
            activeMedicalSites.Insert(index, retained);
        }

        private void RecycleMedicalCase(MedicalSite site)
        {
            replacementFrame = -1;
            GameObject visual = site.visual;
            site.visual = null;
            if (visual == null) return;
            if (supplyCueTarget == visual.transform) SetSupplyCue(null);
            AarisSubjectContacts.Unregister(visual.transform);
            visual.SetActive(false);
            // Avoid refilling a memory-pressure cache immediately after it
            // was drained. This never touches other active pickup visuals.
            if (Time.unscaledTime < medicalPoolAllowedAt || medicalVisualPool.Count >= MaxMedicalVisuals)
            {
                Destroy(visual);
                return;
            }
            medicalVisualPool.Add(new IdleSupply { kind = site.kind, root = visual });
        }

        private void OnLowMemory() { lowMemoryPending = true; }

        private void ReleaseInactiveMedicalPoolAcrossFrames()
        {
            if (lowMemoryPending)
            {
                lowMemoryPending = false;
                medicalPoolAllowedAt = Time.unscaledTime + 60f;
            }
            if (Time.unscaledTime >= medicalPoolAllowedAt) return;
            int released = 0;
            while (released < MaxMedicalPoolReleasesPerFrame && medicalVisualPool.Count > 0)
            {
                int last = medicalVisualPool.Count - 1;
                GameObject inactive = medicalVisualPool[last].root;
                medicalVisualPool.RemoveAt(last);
                if (inactive != null) Destroy(inactive);
                released++;
            }
        }

        private bool CanCollectMedical(MedicalSite site, bool recheckOverflow = true)
        {
            // Use the current stance just like floor guns and death crates.
            // A fixed standing-height ray can reach over a low wall while
            // the collector is physically prone behind it.
            float eyeHeight = .95f;
            if (medicalController != null)
            {
                float footOffset = medicalController.center.y -
                    medicalController.height * .5f;
                eyeHeight = Mathf.Clamp(footOffset +
                    medicalController.height * .65f, .33f, .95f);
            }
            Vector3 from = transform.position + Vector3.up * eyeHeight;
            Vector3 to = site.visual.transform.position + Vector3.up * 0.25f - from;
            float distance = to.magnitude;
            if (distance < 0.001f) return true;
            Ray ray = new Ray(from, to / distance);
            int count = Physics.RaycastNonAlloc(ray, medicalSightHits, distance,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            // A speculative HUD cue never justifies another physics query.
            if (count >= medicalSightHits.Length && !recheckOverflow) return false;
            const int retainedLimit = 96;
            if (count >= medicalSightHits.Length && medicalSightHits.Length < retainedLimit)
            {
                // Keep the promoted buffer for the next 80 ms poll, even if
                // this first query already proves the path is blocked.
                var initial = medicalSightHits;
                medicalSightHits = new RaycastHit[retainedLimit];
                if (SupplySightBlocked(initial, count)) return false;
                count = Physics.RaycastNonAlloc(ray, medicalSightHits, distance,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            }
            if (SupplySightBlocked(medicalSightHits, count)) return false;
            if (count >= medicalSightHits.Length)
            {
                // An unordered result containing only self hits cannot prove clearance.
                var all = Physics.RaycastAll(ray, distance, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore);
                if (SupplySightBlocked(all, all.Length)) return false;
            }
            // The same cached authored walls remain solid while streaming
            // has their PhysX colliders disabled. This gate is shared by the
            // nearby medical cue and the actual inventory transfer.
            AarisNearbyColliders cover = motor != null ? motor.CombatCover : null;
            if (cover == null) cover = medicalNearbyColliders;
            return cover == null || !cover.TryGetInactiveCoverHit(ray, distance,
                checkPendingActivation: true, out _);
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private bool CanProbeMedicalPlacement(AarisSupplyKind kind)
        {
            // Only an intact same-kind case bypasses the build slot. Rebinding a
            // different mesh still needs admission after the floor is validated.
            for (int i = medicalVisualPool.Count - 1; i >= 0; i--)
            {
                var idle = medicalVisualPool[i];
                if (idle.kind == kind && idle.root != null) return true;
            }
            return AarisMobileStreamingFrameGate.CanProbePlacement(
                AarisMobileStreamingFrameGate.Work.GroundSupply);
        }
#endif

        private bool TrySpawnMedicalCase(MedicalSite site, out bool deferredByBudget, bool immediateDrop = false)
        {
            deferredByBudget = false;
#if UNITY_ANDROID && !UNITY_EDITOR
            // Both streamed sites and returning owner drops can retry. Keep
            // explicit inventory drops synchronous, even during an import.
            if (!immediateDrop && !CanProbeMedicalPlacement(site.kind))
            {
                deferredByBudget = true;
                return false;
            }
#endif
            if (medicalTerrains == null || medicalTerrains.Length == 0)
                medicalTerrains = Terrain.activeTerrains;
            if (medicalTerrains == null) return false;
            Vector3 p = site.position;
            bool compoundSupply = site.compoundCandidate >= 0;
            var discarded = site as OwnerSupply;
            float ground = discarded != null ? p.y : float.NegativeInfinity;
            bool supported = discarded != null;
            Vector3 normal = discarded != null ? discarded.dropRotation * Vector3.up : Vector3.up;
            // The landing medkit has its own anchor. A roof refill uses the
            // same actual slab and player-safe overlap test as the roof gun.
            if (site.rooftop && !compoundSupply)
            {
                if (!TryRoofFloor(site.roof, p, out Vector3 roofPoint, out normal)) return false;
                p = roofPoint;
                ground = p.y;
                supported = true;
            }
            else if (compoundSupply)
            {
                if (compoundLootWorld == null || !compoundLootWorld.TryResolveCompoundSupply(
                    site.compoundCandidate, site.compoundOffset, out Vector3 floor, out normal)) return false;
                p = floor;
                ground = floor.y;
                supported = true;
            }
            for (int i = 0; !supported && i < medicalTerrains.Length; i++)
            {
                Terrain tile = medicalTerrains[i];
                if (tile == null || tile.terrainData == null) continue;
                Vector3 origin = tile.transform.position;
                Vector3 size = tile.terrainData.size;
                if (p.x < origin.x || p.x > origin.x + size.x ||
                    p.z < origin.z || p.z > origin.z + size.z) continue;
                float u = (p.x - origin.x) / size.x;
                float v = (p.z - origin.z) / size.z;
                normal = tile.terrainData.GetInterpolatedNormal(u, v);
                if (normal.y < 0.87f) return false;
                ground = origin.y + tile.SampleHeight(p);
                supported = true;
                break;
            }
            if (!supported || ground <= -37.35f) return false;
            Vector3 spot = new Vector3(p.x, ground, p.z) + normal * .008f;
            Quaternion rotation = Quaternion.FromToRotation(Vector3.up, normal);
            // Reject loot hidden under sealed houses, including high ceilings.
            if (!site.rooftop && !compoundSupply && discarded == null && Physics.Raycast(spot + Vector3.up * 0.65f, Vector3.up,
                out RaycastHit overhead, 7f, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore) &&
                !(overhead.collider is TerrainCollider) && overhead.normal.y < -0.65f)
                return false;
            Vector3 center = new Vector3(p.x, ground + .34f, p.z);
            Vector3 halfExtents = site.kind == AarisSupplyKind.Backpack || site.kind == AarisSupplyKind.VestKit
                ? new Vector3(.40f, .16f, .34f) : new Vector3(.31f, .16f, .24f);
            // Disabled streamed house colliders are invisible to Physics overlap.
            // A scene teleport or delayed collider refresh must not leave a
            // medkit/helmet trapped inside a sealed building when it streams in.
            // Reuse the existing world-bounds grid: no physics wake-up or alloc.
            if (medicalNearbyColliders == null)
                medicalNearbyColliders = FindFirstObjectByType<AarisNearbyColliders>();
            if (medicalNearbyColliders != null &&
                medicalNearbyColliders.HasPotentialInactiveObstacle(
                    center, halfExtents, Quaternion.identity))
                return false;
            int count = Physics.OverlapBoxNonAlloc(center, halfExtents, medicalHits,
                Quaternion.identity, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);
            // One external obstacle settles a rejection, even in a full
            // unordered buffer. Retry only inconclusive terrain/self overlaps.
            Collider[] nearby = medicalHits;
            if (SupplyPlacementBlocked(nearby, count)) return false;
            if (count >= medicalHits.Length)
            {
                nearby = Physics.OverlapBox(center, halfExtents,
                    Quaternion.identity, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore);
                count = nearby.Length;
                if (SupplyPlacementBlocked(nearby, count)) return false;
            }
            // Resolve and validate before evicting anything. Re-evaluate the
            // actual resolved floor (which may differ from its authored point).
            int replacementIndex = -1;
            if (activeMedicalSites.Count >= MaxMedicalVisuals)
            {
                Vector3 delta = spot - transform.position;
                replacementIndex = FindMedicalReplacement(transform.position,
                    SupplyRank(site, transform.position, delta.x * delta.x + delta.z * delta.z, delta.y));
                if (replacementIndex < 0) return false;
            }
            for (int i = medicalVisualPool.Count - 1; i >= 0; i--)
            {
                IdleSupply idle = medicalVisualPool[i];
                if (idle.kind != site.kind) continue;
                medicalVisualPool.RemoveAt(i);
                if (idle.root == null) continue;
                MedicalSite retained = SuspendMedicalReplacement(replacementIndex);
                idle.root.transform.SetPositionAndRotation(spot, rotation);
                RegisterSupplyContact(idle.root);
                idle.root.SetActive(true);
                site.visual = idle.root;
                if (retained != null) RecycleMedicalCase(retained);
                return true;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            // Reused roots bypass admission. Defer a fresh hierarchy at this
            // same candidate when the shared optional-visual slot is busy.
            if (!immediateDrop && !AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.GroundSupply, due: true))
            {
                deferredByBudget = true;
                return false;
            }
            // Include contact registration and reactivation in the same
            // measurement used for fresh hierarchies, including failures.
            using AarisMobileStreamingFrameGate.WorkTimer? integrationTimer = immediateDrop ? null :
                new AarisMobileStreamingFrameGate.WorkTimer(AarisMobileStreamingFrameGate.Work.GroundSupply);
#endif
            MedicalSite displaced = SuspendMedicalReplacement(replacementIndex);
            int last = medicalVisualPool.Count - 1;
            if (!immediateDrop && last >= 0 && !lowMemoryPending && Time.unscaledTime >= medicalPoolAllowedAt)
            {
                GameObject parked = medicalVisualPool[last].root;
                if (AarisSupplyGeometry.TryRebind(parked, site.kind))
                {
                    medicalVisualPool.RemoveAt(last);
                    BindMedicalVisual(site, parked, spot, rotation, displaced);
                    return true;
                }
            }
            GameObject root = AarisSupplyGeometry.Create(site.kind);
            if (root == null)
            {
                RestoreMedicalReplacement(displaced, replacementIndex);
                return false;
            }
            BindMedicalVisual(site, root, spot, rotation, displaced);
            return true;
        }

        private bool SupplySightBlocked(RaycastHit[] hits, int count)
        {
            for (int i = 0; i < count; i++)
            {
                Collider c = hits[i].collider;
                if (c != null && !c.transform.IsChildOf(transform)) return true;
            }
            return false;
        }

        private bool SupplyPlacementBlocked(Collider[] nearby, int count)
        {
            for (int i = 0; i < count; i++)
            {
                Collider c = nearby[i];
                if (c != null && !(c is TerrainCollider) &&
                    !c.transform.IsChildOf(transform)) return true;
            }
            return false;
        }

        private void BindMedicalVisual(MedicalSite site, GameObject root, Vector3 spot,
            Quaternion rotation, MedicalSite displaced)
        {
            root.transform.SetPositionAndRotation(spot, rotation);
            RegisterSupplyContact(root);
            site.visual = root;
            if (!root.activeSelf) root.SetActive(true);
            if (displaced != null) RecycleMedicalCase(displaced);
        }

        private void RegisterSupplyContact(GameObject root)
        {
            replacementFrame = -1;
            Vector3 meshSize = root.GetComponent<MeshFilter>().sharedMesh.bounds.size;
            AarisSubjectContacts.Register(root.transform, new Vector2(meshSize.x + .09f, meshSize.z + .09f),
                .14f, 22f);
        }

        private static GameObject CreateMedicalVisual(bool helmet) =>
            AarisSupplyGeometry.Create(helmet ? AarisSupplyKind.Helmet : AarisSupplyKind.Medkit);

        private void LateUpdate()
        {
            // Execution order 250 follows the player camera at 20. Keep
            // the same-frame release independent of the next input frame.
            if (grenadeReleaseAfterCamera) CompleteGrenadeRelease();
            UpdateHealing();
            RefreshSafeArea();
        }

        internal void CancelTacticalInput()
        {
            if (tacticalCombat != null) tacticalCombat.CancelCommittedTacticalTouch();
            SetGrenadeAim(false);
            StopHealing();
            SetSupplyCue(null);
            if (wallTouch != null) wallTouch.CancelHold();
            else if (gloo != null) gloo.CancelAim();
            if (fragTouch != null) fragTouch.Clear();
        }

        private void OnEnable()
        {
            Application.lowMemory += OnLowMemory;
            if (canvas != null) activeHud = this;
        }
        private void OnDisable()
        {
            Application.lowMemory -= OnLowMemory;
            CancelTacticalInput();
            if (canvas != null) canvas.enabled = false;
            if (raycaster != null) raycaster.enabled = false;
            if (activeHud == this) activeHud = null;
        }
        private void OnApplicationPause(bool paused) { if (paused) CancelTacticalInput(); }
        private void OnApplicationFocus(bool focused) { if (!focused) CancelTacticalInput(); }

        private void OnDestroy()
        {
            foreach (var site in medicalSites)
                if (site.visual != null) Destroy(site.visual);
            foreach (IdleSupply visual in medicalVisualPool)
                if (visual.root != null) Destroy(visual.root);
            medicalVisualPool.Clear();
            if (canvas != null) Destroy(canvas.gameObject);
            if (grenadeTrajectory != null) grenadeTrajectory.ResetForNewMatch();
        }
    }

    /// <summary>Press-and-hold preview; release to deploy. Pointer cancel never consumes inventory.</summary>
    public sealed class AarisGlooTouchButton : MonoBehaviour,
        IPointerDownHandler, IPointerUpHandler, ICancelHandler,
        IInitializePotentialDragHandler, IDragHandler
    {
        private AarisOfflineGlooWall wall;
        private int holding = int.MinValue;
        private int pressFrame;
        private Vector2 lastAimPosition;

        internal bool TryGetDragOrigin(int id, out Vector2 origin)
        {
            origin = lastAimPosition;
            return holding == id && wall != null && wall.Aiming;
        }

        public void Bind(AarisOfflineGlooWall value) => wall = value;
        public void OnPointerDown(PointerEventData data)
        {
            if (!isActiveAndEnabled || wall == null || data == null ||
                data.button != PointerEventData.InputButton.Left) return;
            if (holding != int.MinValue)
            {
                // Android may recycle the previous contact without sending Up.
                // A different finger or a repeated callback cannot take over.
                if (holding != data.pointerId || holding < 0 || pressFrame == Time.frameCount) return;
                CancelHold();
            }
            wall.BeginAim();
            if (!wall.Aiming) return;
            holding = data.pointerId;
            pressFrame = Time.frameCount;
            lastAimPosition = data.position;
        }

        public void OnInitializePotentialDrag(PointerEventData data)
        {
            if (data != null && data.pointerId == holding)
                data.useDragThreshold = false;
        }

        public void OnDrag(PointerEventData data)
        {
            if (data == null || data.pointerId != holding || wall == null) return;
            Vector2 travel = data.position - lastAimPosition;
            lastAimPosition = data.position;
            if (travel.sqrMagnitude > 0f) wall.DragAim(travel, data.pointerId);
        }

        public void OnPointerUp(PointerEventData data)
        {
            if (data == null || holding != data.pointerId) return;
            holding = int.MinValue;
            if (wall == null) return;
            if (!CanCommitRelease(data.pointerId, out Touch touch))
            {
                wall.ReleaseDragOwner(data.pointerId);
                wall.CancelAim();
                return;
            }
            if (AarisThirdPersonPlayer.TryFinishLook(touch, lastAimPosition, out Vector2 tail))
                wall.DragAim(tail, data.pointerId);
            else if (data.pointerId < 0 ||
                (EventSystem.current != null && !(EventSystem.current.currentInputModule is StandaloneInputModule)))
            {
                // Mouse/synthetic modules have no native Touch. Consume the
                // same coherent final displacement as the Fire button.
                Vector2 remaining = data.position - lastAimPosition;
                if (remaining.sqrMagnitude > 0f && Vector2.Dot(remaining, data.delta) > 0f)
                    wall.DragAim(remaining, data.pointerId);
            }
            wall.ReleaseDragOwner(data.pointerId);
            wall.ReleaseFromTouch();
        }

        // StandaloneInputModule also sends Up when a touch is cancelled or
        // replaced. An inventory action requires an actual Ended sample.
        // Mouse and other modules have their own pointer IDs and release rules.
        internal static bool CanCommitRelease(int pointerId, out Touch sample)
        {
            sample = default;
            if (pointerId < 0) return true;
            EventSystem events = EventSystem.current;
            if (events == null || events.currentInputModule == null) return false;
            if (!(events.currentInputModule is StandaloneInputModule)) return true;
            int count = Input.touchCount;
            for (int i = 0; i < count; ++i)
            {
                Touch touch = AarisHudButton.FrameTouch(i);
                if (touch.fingerId != pointerId) continue;
                if (touch.phase == TouchPhase.Canceled) return false;
                sample = touch;
                return touch.phase == TouchPhase.Ended;
            }
            return false;
        }

        // Android can lose PointerUp/Cancel while the app remains focused
        // (system gesture, touch snapshot loss, input interruption). A lost
        // hold is never permission to spend a wall: cancel the preview and
        // ownership only after the classic uGUI pointer is no longer physical.
        private void LateUpdate()
        {
            if (holding == int.MinValue) return;
            if (EventSystem.current == null ||
                EventSystem.current.currentInputModule == null)
            {
                CancelHold();
                return;
            }
            if (!(EventSystem.current.currentInputModule is StandaloneInputModule))
            {
                if (Input.touchCount == 0 && !Input.GetMouseButton(0)) CancelHold();
                return;
            }
            if (!AarisHudButton.IsPointerPhysicallyHeld(holding, pressFrame)) CancelHold();
        }

        public void OnCancel(BaseEventData data) => CancelHold();

        public void CancelHold()
        {
            // Canvas can be hidden throughout a drive or skydive. Do not
            // redundantly toggle the inactive Gloo preview every Update.
            // A real pointer or active aim is still cancelled immediately.
            if (holding == int.MinValue && (wall == null || !wall.Aiming))
                return;
            if (wall != null && holding != int.MinValue) wall.ReleaseDragOwner(holding);
            holding = int.MinValue;
            if (wall != null) wall.CancelAim();
        }
        private void OnDisable() => CancelHold();
        private void OnApplicationPause(bool paused) { if (paused) CancelHold(); }
        private void OnApplicationFocus(bool focused) { if (!focused) CancelHold(); }
    }

    // One pointer owns preview and release. uGUI Button.onClick deliberately
    // has no throw listener: it can remain click-eligible after an action cancel.
    internal sealed class AarisFragTouchPreview : MonoBehaviour,
        IPointerDownHandler, IPointerUpHandler, IPointerExitHandler, ICancelHandler
    {
        private const int NoPointer = int.MinValue;
        private int pointer = NoPointer;
        private int pressFrame;
        private Button button;
        private AarisOfflineTacticalHUD owner;
        internal void BindOwner(AarisOfflineTacticalHUD value) => owner = value;

        internal bool Held => pointer != NoPointer && button != null &&
            button.isActiveAndEnabled && button.IsInteractable();
        internal void Bind(Button value) => button = value;

        public void OnPointerDown(PointerEventData data)
        {
            if (!isActiveAndEnabled || data == null || data.button != PointerEventData.InputButton.Left ||
                button == null || !button.isActiveAndEnabled || !button.IsInteractable() || owner == null) return;
            if (pointer != NoPointer)
            {
                if (pointer != data.pointerId || pointer < 0 || pressFrame == Time.frameCount) return;
                Clear();
            }
            owner.SetGrenadeAim(true);
            if (!owner.GrenadeAiming) return;
            pointer = data.pointerId;
            pressFrame = Time.frameCount;
        }

        public void OnPointerUp(PointerEventData data)
        {
            if (data == null || pointer != data.pointerId) return;
            // The legacy input module sends PointerUp for canceled touches
            // with no current raycast, even if the last point is on the button.
            bool commit = Held && owner != null && owner.GrenadeAiming &&
                data.pointerCurrentRaycast.isValid &&
                AarisGlooTouchButton.CanCommitRelease(pointer, out _) &&
                RectTransformUtility.RectangleContainsScreenPoint(
                    (RectTransform)transform, data.position, data.pressEventCamera);
            pointer = NoPointer;
            if (commit) owner.CommitGrenadeAim();
            else if (owner != null) owner.SetGrenadeAim(false);
        }

        public void OnPointerExit(PointerEventData data)
        {
            if (data != null && pointer == data.pointerId) Clear();
        }

        private void LateUpdate()
        {
            if (pointer == NoPointer) return;
            var events = EventSystem.current;
            if (!Held || events == null || events.currentInputModule == null ||
                (events.currentInputModule is StandaloneInputModule
                    ? !AarisHudButton.IsPointerPhysicallyHeld(pointer, pressFrame)
                    : Input.touchCount == 0 && !Input.GetMouseButton(0)))
                Clear();
        }

        public void OnCancel(BaseEventData data) => Clear();
        internal void Clear()
        {
            pointer = NoPointer;
            if (owner != null) owner.SetGrenadeAim(false);
        }
        private void OnDisable() => Clear();
    }
}
