using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Aaris.MapReview
{
    [Serializable]
    internal sealed class AarisLootCandidate
    {
        public string kind, origin;
        public float x, y, z;
        public int slot;
        [NonSerialized] internal Collider roomFloor;
        [NonSerialized] internal bool rooftop;
    }

    [Serializable]
    internal sealed class AarisLootDocument
    {
        public int schema, sizeMetres;
        public AarisLootCandidate[] candidates;

        private static AarisLootDocument cached;
        internal static AarisLootDocument AndroidCached => cached;
        internal static bool AndroidWarmupFinished { get; private set; }
        internal static float AndroidParseMs { get; private set; } = -1f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetCache()
        {
            cached = null;
            AndroidWarmupFinished = false;
            AndroidParseMs = -1f;
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        internal static IEnumerator LoadForAndroidAsync()
        {
            if (cached != null)
            {
                AndroidWarmupFinished = true;
                yield break;
            }
            // The tactical medical HUD and gun loot share these same authored
            // candidates. Load them once off the opening-frame synchronous
            // Resources.Load path, then publish the complete immutable document.
            ResourceRequest request = Resources.LoadAsync<TextAsset>(
                "AarisWeapons/loot_candidates");
            // Authored loot is gameplay-critical, unlike optional scenery.
            // Do not downgrade this small JSON import below model streams.
            request.priority = 0;
            AarisMobileStreamingFrameGate.TrackEssentialLootManifestLoad(request);
            yield return request;
            // Avoid parsing JSON in the same rendered frame as native
            // ResourceRequest completion or the weapon catalog import.
            AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialJsonParse();
            yield return null;
            TextAsset source = request.asset as TextAsset;
            if (source != null)
            {
                double parsingStarted = Time.realtimeSinceStartupAsDouble;
                try { cached = JsonUtility.FromJson<AarisLootDocument>(source.text); }
                catch (Exception e)
                {
                    Debug.LogError("Aaris: invalid loot candidates JSON: " + e.Message);
                }
                finally
                {
                    // This is only the one-time JSON decode on the main thread,
                    // not native Resources import time or ongoing streaming.
                    AndroidParseMs = (float)((Time.realtimeSinceStartupAsDouble -
                        parsingStarted) * 1000d);
                }
            }
            else Debug.LogError("Aaris: missing embedded AarisWeapons/loot_candidates.json.");
            // Even a failed import finishes: HUD stops retrying on every frame,
            // while the weapon world fails closed on its original schema checks.
            AndroidWarmupFinished = true;
        }
#endif

        internal static AarisLootDocument Load()
        {
            if (cached != null) return cached;
            TextAsset source = Resources.Load<TextAsset>("AarisWeapons/loot_candidates");
            if (source != null) cached = JsonUtility.FromJson<AarisLootDocument>(source.text);
            return cached;
        }
    }

    internal struct AarisOwnerDropLock
    {
        internal const float PickupRadius = 2.15f;
        internal const float Cooldown = 3.5f;
        private float readyAt;
        private bool waitingForExit;

        internal AarisOwnerDropLock(float now)
        {
            readyAt = now + Cooldown;
            waitingForExit = true;
        }

        internal bool AllowsAutoPickup(float distanceSquared, float now)
        {
            if (distanceSquared > PickupRadius * PickupRadius) waitingForExit = false;
            return !waitingForExit && now >= readyAt;
        }
    }

    /// <summary>
    /// A physical dropped gun retains magazine/reload state even when its
    /// mesh is streamed out at distance. Negative indices never overlap
    /// with authored world candidates.
    /// </summary>
    internal sealed class AarisDroppedWeapon
    {
        public int id;
        public AarisWeaponState state;
        public Vector3 position;
        public Quaternion rotation;
        public AarisOwnerDropLock ownerLock;
        public float nextVisualAttemptAt;
        public AarisWeaponPickup visible;
    }

    /// <summary>
    /// Author-baked points + match-seeded, weighted loot. Only nearby areas
    /// become actual GameObjects, AFTER AarisNearbyColliders has enabled local
    /// building floors and walls. This avoids a 2x2km physics scan on boot.
    /// </summary>
    [DisallowMultipleComponent, DefaultExecutionOrder(-80)]
    public sealed class AarisWeaponLootWorld : MonoBehaviour
    {
#if UNITY_EDITOR && ENABLE_MONO
        // The first reachable starter may arrive while the player is already
        // turning. Prepare the code, leaving all real physics queries live.
        internal static readonly string[] GroundEntryMethods =
        {
            nameof(StreamNearby), nameof(EnsureStarterLoot), nameof(TryFindDropSpot),
            nameof(HasClearPickupPath), nameof(ReserveDrop), nameof(CommitPickup)
        };
#endif

        // Stay inside the 55m authored collider activation range, so loot
        // floors and occluding walls are live before pickup validation.
        private const float ActivationMetres = 50f;
        private const float ReleaseMetres = 69f;
        private const int MaximumActiveLoot = 40;
        private const int StreamFramesPerRefresh = 3;
        private const int MaximumBuildAttemptsPerFrame = 2;
        // Destroying up to 40 streamed weapon meshes in one teleport frame
        // can spike frame time on 2 GB Android devices. Retire them in batches.
        private const int MaximumUnloadsPerRefresh = 6;
        private const int MaximumCandidateProbesPerFrame = 6;
        private const float RetryDelaySeconds = 3f;
        private const int MaximumDroppedLoot = 320;
        private const float PickupDistance = AarisOwnerDropLock.PickupRadius;
        private const float LootRootFloorClearance = 0.005f;
        private const float SeaLevel = -38.07552f;
        private const float CandidateCellMetres = 64f;

        private readonly List<AarisWeaponPickup> active = new List<AarisWeaponPickup>(MaximumActiveLoot);
        // At most MaximumActiveLoot references, released before any inventory callback.
        private readonly List<(AarisWeaponPickup pickup, float d2, bool manual)> pickupChecks =
            new List<(AarisWeaponPickup, float, bool)>(MaximumActiveLoot);
#if UNITY_ANDROID && !UNITY_EDITOR
        // A tiny, lazy, exact-spec idle pool: never preinstantiate guns on boot.
        // 2 GB phones hold no spare native models; even 4/6 GB retain at most
        // two/four idle models. Expiration and OS low-memory flush prevent
        // retained FBX hierarchies accumulating across a 2 km world traversal.
        private const int MaximumIdleLootVisuals = 4;
        private const float IdleLootLifetimeSeconds = 18f;
        private const float LowMemoryPoolCooldownSeconds = 45f;
        private struct IdleLootVisual
        {
            internal AarisWeaponPickup pickup;
            internal float expiresAt;
        }
        private readonly List<IdleLootVisual> idleLootVisuals =
            new List<IdleLootVisual>(MaximumIdleLootVisuals);
        private int idleLootCapacity;
        private bool idlePoolTrimPending;
        private float poolSuppressedUntil, nextIdlePoolTrimAt;
#endif
        private readonly List<AarisDroppedWeapon> dropped = new List<AarisDroppedWeapon>(MaximumDroppedLoot);
        private readonly RaycastHit[] pickupObstructions = new RaycastHit[24];
        private readonly RaycastHit[] dropFloorHits = new RaycastHit[32];
        private readonly RaycastHit[] candidateFloorHits = new RaycastHit[32];
        private readonly Collider[] dropBlockers = new Collider[32];
        // Shared overflow scratch keeps crowded-house collision retries GC-free.
        private readonly RaycastHit[] overflowRayHits = new RaycastHit[128];
        private readonly Collider[] overflowBlockers = new Collider[128];
        // Immutable map candidate slots stay indexed, while only nearby cells
        // are considered for instantiation each 330ms. No world/loot state is
        // discarded when the player moves out of range.
        // The island spans 30 x 30 cells inside the 957 m play bounds.
        // Store endpoints in the grid and one link per already reserved
        // candidate. No List and backing array allocation per occupied cell.
        private readonly Dictionary<long, (int first, int last)> candidateCells =
            new Dictionary<long, (int first, int last)>(900, AarisSpatialCellComparer.Instance);
        private int[] nextInCell;
        private readonly List<int> nearbyCandidateIndices = new List<int>(32);
        // The four persistent terrain tiles do not change on ordinary loot polls.
        // Cache the native active-terrain array; refresh if the world was not ready.
        private Terrain[] cachedTerrains;
        // Authored/tree slots are immutable after Initialize. At most eighteen
        // successful expansion receipts fill their reserved tail exactly once.
        // Do not rebuild/sort this list during every one of the stream frames
        // while the player stays inside the same 64m cell search rectangle.
        private bool nearbyCandidateCellsCached;
        private int cachedFirstCellX, cachedLastCellX, cachedFirstCellZ, cachedLastCellZ;
        private AarisLootCandidate[] candidates;
        private AarisWeaponSpec[] choices;
        public AarisCompoundLootPlan CompoundPlan { get; private set; }
        public bool CompoundPlanUnavailable { get; private set; }
        private int authoredCandidateCount, nextRoomIndex, additionalRoomCount;
        private readonly Dictionary<string, AarisRoomLoot> roomPlans =
            new Dictionary<string, AarisRoomLoot>(112, StringComparer.Ordinal);
        internal AarisRoomLoot RoomsFor(string origin) =>
            roomPlans.TryGetValue(origin, out var result) ? result : null;
        private AarisSettlementExpansion runtimeCompoundSource;
        public int RuntimeCompoundCapacity => AarisCompoundLootPlan.MaximumRuntimeHomes;
        public int RuntimeCompoundCount => CompoundPlan != null ? CompoundPlan.RuntimeHomeCount : 0;
        public int RuntimeCompoundPendingCount => runtimeCompoundSource != null ? runtimeCompoundSource.RuntimeLootPendingCount : 0;
        public int RuntimeCompoundGeneration => gameObject.scene.handle;
        private bool[] consumed;
        // Only nonnegative authored/tree slots own an indexed visual. Player drops
        // keep their separate record and an externally destroyed visual compares null.
        private AarisWeaponPickup[] candidateVisuals;
        private float[] nextCandidateProbeAt;
        // Rotate blocked slots between retry windows; do not repeat the same
        // two blocked positions for the whole match.
        private byte[] alternateProbeSweep;
        private AarisWeaponInventory inventory;
        private Transform player;
        // Both player and nearby rivals loot through the same static world.
        // Cache the player's shared collider index once, not per pickup/bot.
        private AarisThirdPersonPlayer playerMotor;
        private AarisOfflineDrop drop;
        private float nextRefresh, nextPickupScan, requestPickupUntil, nextStarterRetryAt;
        private AarisWeaponPickup manualPickup;
        private float starterUnarmedSince = -1f;
        private int streamFramesRemaining;
        private int playerPickupFrame = -1;
        internal bool PlayerPickedUpThisFrame => playerPickupFrame == Time.frameCount;
#if UNITY_ANDROID && !UNITY_EDITOR
        // GPU/RAM classification is checked once during match initialization;
        // never allocate device-name strings from the streaming hot path.
        private bool budgetAndroidLootStreaming;
        private readonly AarisWeaponPickup[] farPickups = new AarisWeaponPickup[MaximumUnloadsPerRefresh];
        private int farCount;
        private int nextRetirementFrame, lastPickupFrame = -1;
#endif
        private int nextDropId = -1;
        // This gate controls the one-shot landing fallback.
        private int starterLootId;
        private bool allowInitialAutoPickup = true;
        private bool starterLootSettled;
        private uint rng, matchSeed;
        // Lives across offline scene restarts, never across app sessions.
        // Keep just the previous catalog ID and two positions per address.
        private static AarisCompoundLootPlan.RoomHistory roomHistory;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRoomHistory() => roomHistory = null;
        public bool HasPickupInRange => ManualPickup != null;
        internal AarisWeaponPickup ManualPickup => InPickupRange(manualPickup) ? manualPickup : null;

        private bool InPickupRange(AarisWeaponPickup pickup) =>
            pickup != null && pickup.isActiveAndEnabled && !pickup.IsConsumed && player != null &&
            (pickup.transform.position - player.position).sqrMagnitude <= PickupDistance * PickupDistance;

        // Near-ground prestream may show loot before touchdown, but visibility
        // must never grant pickup authority while an active aerial drop is
        // still in progress. An absent/disabled drop is an ordinary foot scene.
        private bool HasLandingAuthority =>
            drop == null || !drop.isActiveAndEnabled || drop.HasLanded;

        /// <summary>Explicit pickup may replace the active gun in a full inventory.</summary>
        public void RequestPickup()
        {
            // UI callbacks can arrive while the game is paused or the
            // on-foot inventory is disabled by a vehicle transition.
            if (!isActiveAndEnabled || Time.timeScale <= 0f ||
                inventory == null || !inventory.isActiveAndEnabled ||
                !HasLandingAuthority)
                return;
            // A deliberate tap must not wait for the normal 330 ms refresh:
            // on a low-FPS phone the next routine poll may arrive too late.
            // Defer physics to the next Update, retaining all LOS/range checks.
            requestPickupUntil = Time.unscaledTime + 1.5f;
            nextPickupScan = 0f;
        }

        internal void TakeDisplayedPickup(AarisWeaponPickup target, int candidateIndex)
        {
            // A pooled visual can be reassigned between drawing the card and
            // processing the tap. Check its candidate ID as well as reach.
            if (InPickupRange(target) && target.CandidateIndex == candidateIndex && CanReachPickup(target))
                TryTake(target);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            EnsureForPlayer(FindFirstObjectByType<AarisThirdPersonPlayer>());
        }

        internal static void EnsureForPlayer(AarisThirdPersonPlayer motor)
        {
            if (motor == null || FindFirstObjectByType<AarisWeaponLootWorld>() != null) return;
            var inventory = motor.GetComponent<AarisWeaponInventory>();
            if (inventory == null) inventory = motor.gameObject.AddComponent<AarisWeaponInventory>();
            var root = new GameObject("Aaris Match Weapon Loot (offline, streamed)");
            if (root.scene != motor.gameObject.scene)
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, motor.gameObject.scene);
            var world = root.AddComponent<AarisWeaponLootWorld>();
            world.player = motor.transform;
            world.playerMotor = motor;
            world.inventory = inventory;
#if UNITY_ANDROID && !UNITY_EDITOR
            world.StartCoroutine(world.InitializeAndroid());
#else
            if (AarisWeaponCatalog.TryLoad()) world.Initialize();
            else world.enabled = false;
#endif
            if (world.enabled) inventory.BindLootWorld(world);
        }

        private void Start()
        {
            if (player != null) drop = player.GetComponent<AarisOfflineDrop>();
#if UNITY_ANDROID && !UNITY_EDITOR
            // Compute the hardware capacity once, not in loot-stream hot paths.
            int ramMb = SystemInfo.systemMemorySize;
            idleLootCapacity = ramMb <= 0 || ramMb <= 3072 ? 0 :
                ramMb < 6144 ? 2 : MaximumIdleLootVisuals;
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private void OnEnable() { Application.lowMemory += OnLowMemory; }

        private void OnDisable()
        {
            Application.lowMemory -= OnLowMemory;
            DrainIdleLootVisuals();
        }

        private void OnDestroy()
        {
            Application.lowMemory -= OnLowMemory;
            DrainIdleLootVisuals();
        }

        private void OnLowMemory()
        {
            // Signal only. Do not destroy native renderer hierarchies inside
            // an OS callback; let Update amortize actual teardown.
            idlePoolTrimPending = true;
            poolSuppressedUntil = Time.unscaledTime + LowMemoryPoolCooldownSeconds;
        }

        private void DrainIdleLootVisuals()
        {
            for (int i = idleLootVisuals.Count - 1; i >= 0; i--)
            {
                AarisWeaponPickup pickup = idleLootVisuals[i].pickup;
                DestroyIdleLootVisual(pickup);
            }
            idleLootVisuals.Clear();
            idlePoolTrimPending = false;
        }

        private void TrimIdleLootVisuals(float now)
        {
            // Normal TTL expiration is at most one Destroy per half-second.
            // A low-memory signal doubles that budget without a teardown burst.
            int destroyBudget = idlePoolTrimPending ? 2 : 1;
            for (int i = idleLootVisuals.Count - 1; i >= 0 &&
                 destroyBudget > 0; i--)
            {
                IdleLootVisual idle = idleLootVisuals[i];
                if (!idlePoolTrimPending && idle.pickup != null &&
                    now < idle.expiresAt) continue;
                // Timer expiry waits for a native slot. Critical OS pressure
                // keeps its two-item drain, even while asset cleanup is busy.
                bool ordinaryExpiry = !idlePoolTrimPending && idle.pickup != null;
                const AarisMobileStreamingFrameGate.Work work = AarisMobileStreamingFrameGate.Work.LootRetirement;
                if (ordinaryExpiry && !AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, due: true))
                {
                    nextIdlePoolTrimAt = now; // Retry on the next frame, outside the 500 ms poll.
                    return;
                }
                long startedAt = ordinaryExpiry ? AarisMobileStreamingFrameGate.Timestamp() : 0;
                idleLootVisuals.RemoveAt(i);
                DestroyIdleLootVisual(idle.pickup);
                if (ordinaryExpiry) AarisMobileStreamingFrameGate.RecordMeasuredWork(work, startedAt);
                destroyBudget--;
            }
            if (idleLootVisuals.Count == 0) idlePoolTrimPending = false;
        }

        private static void DestroyIdleLootVisual(AarisWeaponPickup pickup)
        {
            if (pickup == null) return;
            // Expiry can occur long after the original streaming retirement.
            // Fence this actual native teardown and its following settle frame.
            AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
            Destroy(pickup.gameObject);
        }

        private bool TryRecycleFarVisualAndroid(AarisWeaponPickup pickup, float now)
        {
            if (pickup == null || pickup.IsConsumed) return false;
            return TryRecycleLootVisualAndroid(pickup, now);
        }

        private bool TryRecycleLootVisualAndroid(AarisWeaponPickup pickup, float now)
        {
            if (pickup == null || idleLootCapacity == 0 ||
                idleLootVisuals.Count >= idleLootCapacity ||
                idlePoolTrimPending || now < poolSuppressedUntil)
                return false;

            // A hidden pooled object no longer participates in active pickup
            // discovery, beacon rendering or spin updates: OnDisable removes it
            // from the global live registry. Real record state stays in plans.
            pickup.gameObject.SetActive(false);
            idleLootVisuals.Add(new IdleLootVisual {
                pickup = pickup, expiresAt = now + IdleLootLifetimeSeconds
            });
            return true;
        }

        private AarisWeaponPickup TryRentIdleVisual(AarisWeaponState gunState,
            int candidateIndex, Vector3 position, Quaternion rotation, string rootName)
        {
            if (gunState == null || gunState.Spec == null ||
                idleLootCapacity == 0 || idlePoolTrimPending ||
                Time.unscaledTime < poolSuppressedUntil) return null;

            // Tiny bounded scan; exact weapon identity prevents a sniper
            // renderer/material from being reassigned to another gun type.
            for (int i = idleLootVisuals.Count - 1; i >= 0; i--)
            {
                IdleLootVisual idle = idleLootVisuals[i];
                AarisWeaponPickup pickup = idle.pickup;
                if (pickup == null)
                {
                    idleLootVisuals.RemoveAt(i);
                    continue;
                }
                if (Time.unscaledTime >= idle.expiresAt ||
                    pickup.Spec == null ||
                    pickup.Spec.id != gunState.Spec.id) continue;
                idleLootVisuals.RemoveAt(i);
                if (!pickup.RebindForStreaming(gunState, candidateIndex))
                {
                    DestroyIdleLootVisual(pickup);
                    // The failed hierarchy now owns this native-work frame.
                    // Leave other idle entries for the next admitted attempt.
                    return null;
                }
                pickup.transform.SetPositionAndRotation(position, rotation);
                pickup.gameObject.name = rootName;
                pickup.gameObject.SetActive(true);
                return pickup;
            }
            return null;
        }
#endif

        // Full-platform wrapper keeps the C# preprocessor outside the caller's
        // if/Destroy statement, including under Unity 6 and static parsers.
        private bool TryRecycleFarVisual(AarisWeaponPickup pickup, float now)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return TryRecycleFarVisualAndroid(pickup, now);
#else
            return false;
#endif
        }

        // Only the visual is retained after a successful inventory transaction.
        // The old candidate/drop stays consumed, and this inactive object stays
        // unreservable until the streamer binds a different same-spec record.
        private bool TryRecycleConsumedVisual(AarisWeaponPickup pickup)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return pickup != null && pickup.IsConsumed && pickup.HasFloorModel &&
                TryRecycleLootVisualAndroid(pickup, Time.unscaledTime);
#else
            return false;
#endif
        }

        // On all non-Android platforms, original new-prefab path is unchanged.
        private AarisWeaponPickup TryReuseLootVisual(AarisWeaponState gunState,
            int candidateIndex, Vector3 position, Quaternion rotation, string rootName)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return TryRentIdleVisual(gunState, candidateIndex,
                position, rotation, rootName);
#else
            return null;
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private bool CanPrepareAndroidLoot()
        {
            // Driving suspends loot streaming and input by disabling this
            // component. The match still needs its placement plan on exit.
            return player != null &&
                (!player.TryGetComponent(out AarisOfflineMatchEnd match) || !match.IsFinished);
        }

        private IEnumerator InitializeAndroid()
        {
            yield return null; // Render the aircraft before loading ground-only models.
            if (!CanPrepareAndroidLoot()) yield break;
            // Prewarm the single authored candidate document before either
            // weapon placement or medical-site discovery needs to inspect it.
            yield return AarisLootDocument.LoadForAndroidAsync();
            if (!CanPrepareAndroidLoot()) yield break;
            yield return AarisWeaponCatalog.LoadForMatchAsync();
            if (!CanPrepareAndroidLoot()) yield break;
            Initialize();
        }
#endif

        private void Initialize()
        {
            if (!AarisWeaponCatalog.Ready)
            {
                CompoundPlanUnavailable = true;
                enabled = false;
                return;
            }
            AarisLootDocument doc;
#if UNITY_ANDROID && !UNITY_EDITOR
            // A missing/bad async document must never force a synchronous
            // retry in the first gameplay frame. The original validation
            // below disables loot safely if the cached document is absent.
            doc = AarisLootDocument.AndroidCached;
#else
            try { doc = AarisLootDocument.Load(); }
            catch (Exception e)
            {
                Debug.LogError("Aaris: invalid loot JSON: " + e.Message);
                CompoundPlanUnavailable = true;
                enabled = false;
                return;
            }
#endif
            if (doc == null || doc.schema != 1 || doc.sizeMetres != 2000 ||
                doc.candidates == null || doc.candidates.Length < 50)
            {
                Debug.LogError("Aaris: loot candidates do not describe the 2km map.");
                CompoundPlanUnavailable = true;
                enabled = false;
                return;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            // Match the low-memory/budget-GPU policy used for vehicles.
            // A slow frame should not instantiate two separate full-quality
            // weapon models before the next screen update.
            int ramMB = SystemInfo.systemMemorySize;
            budgetAndroidLootStreaming =
                (ramMB > 0 && ramMB <= 4096) ||
                AarisMobileRuntime.UseConstrainedGpuStreamingBudget();
#endif
            // Defer the single beacon material and mesh until the loot
            // resources are ready, off the first aircraft frame on Android.
            AarisLootBeaconBatch.Install(gameObject);
            // Different each match; deterministic once seed is chosen. A
            // future authoritative server can provide this seed to clients.
            matchSeed = unchecked((uint)DateTime.UtcNow.Ticks) ^
                unchecked((uint)Environment.TickCount) ^ 0x59371FA3u;
            rng = matchSeed;

            // 4 tiles hold around 7,500 native trees. Sampling stays seeded
            // and bounded. On Android, spread the native tree probes over
            // several rendered frames instead of one post-model-load frame.
            var allCandidates = new List<AarisLootCandidate>(doc.candidates);
#if UNITY_ANDROID && !UNITY_EDITOR
            StartCoroutine(CompleteAndroidInitialization(allCandidates));
#else
            AppendNativeTreeCover(allCandidates);
            var rooms = PrepareRoomLayouts(false);
            while (rooms.MoveNext()) { }
            CompleteInitialization(allCandidates);
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private IEnumerator CompleteAndroidInitialization(List<AarisLootCandidate> allCandidates)
        {
            // Exactly the same candidate order/RNG as desktop; only when
            // each native Terrain tree query runs is different. Do not
            // publish half-populated candidates or cell indexes to Update.
            yield return AppendNativeTreeCoverBatched(allCandidates, true);
            if (!CanPrepareAndroidLoot()) yield break;
            yield return PrepareRoomLayouts(true);
            if (!CanPrepareAndroidLoot()) yield break;
            CompleteInitialization(allCandidates);
        }
#endif

        private IEnumerator PrepareRoomLayouts(bool timeSlice)
        {
            // Persistent colliders are available before any district visuals.
            // Snapshot once, then spread layout math over aircraft frames.
            const string prefix = "__AarisPersistentCover_";
            // The persistent roots include both traversable houses and
            // landmarks. Share one snapshot for the two.
            var routes = FindObjectsByType<AarisChunkFallbackVisibility>(FindObjectsSortMode.None);
            if (timeSlice) yield return null;
            for (int i = 0; i < routes.Length; i++)
            {
                if (timeSlice && i > 0 && i % 8 == 0) yield return null;
                var route = routes[i];
                if (route == null || route.gameObject.scene != gameObject.scene) continue;
                string key = route.name;
                if (!key.StartsWith(prefix, StringComparison.Ordinal)) continue;
                string origin = key.Substring(prefix.Length);
                AarisRoomLoot layout;
                if (route.TryGetComponent(out AarisArchitecturalTraversal traversal))
                    layout = AarisRoomLoot.Create(traversal, origin, matchSeed, roomHistory);
                else
                {
                    if (cachedTerrains == null || cachedTerrains.Length == 0) cachedTerrains = Terrain.activeTerrains;
                    Vector3 pivot = route.transform.position;
                    layout = AarisRoomLoot.CreateLandmark(route.GetComponent<MeshCollider>(),
                        TerrainAt(pivot.x, pivot.z, cachedTerrains), origin, matchSeed, roomHistory);
                }
                if (layout == null || roomPlans.ContainsKey(origin)) continue;
                roomPlans.Add(origin, layout);
                additionalRoomCount += layout.AdditionalWeapons;
            }
        }

        private void ApplyRoomPlan(AarisCompoundLootPlan.Home home, AarisRoomLoot layout,
            AarisLootCandidate[] candidates, AarisWeaponSpec[] choices)
        {
            if (layout == null || home.SecondIndex < 0 || home.ThirdIndex < 0) return;
            // Copy the three shared JSON anchors into this match. Keep home
            // identity, premium classification and minimap/rally centres fixed.
            SetRoomCandidate(home.FirstIndex, 0, layout.rooms[0].gun);
            SetRoomCandidate(home.SecondIndex, 1, layout.ammo);
            SetRoomCandidate(home.ThirdIndex, 2, layout.medical);
            layout.rooms[0].gunIndex = home.FirstIndex;
            roomHistory.RememberSpots(home.Origin, 0, layout.rooms[0].gun, layout.rooms[0].gloo);
            uint seed = layout.weaponSeed;
            AarisWeaponSpec first = choices[home.FirstIndex], second = null, previous = first;
            for (int i = 1; i < layout.rooms.Length; i++)
            {
                int slot = nextRoomIndex++;
                SetRoomCandidate(slot, i + 2, layout.rooms[i].gun);
                layout.rooms[i].gunIndex = slot;
                var gun = AarisCompoundLootPlan.SelectRoomPrimary(first, second, previous, ref seed,
                    roomHistory.Previous(home.Origin, i));
                roomHistory.Remember(home.Origin, i, gun);
                roomHistory.RememberSpots(home.Origin, i, layout.rooms[i].gun, layout.rooms[i].gloo);
                if (i == 1) second = gun;
                choices[slot] = previous = gun;
            }

            // Reserve separate history keys even when the ground bonus
            // changed to a supply on this roll. Never replace a room primary.
            if (layout.extraWeapon) layout.extraIndex = AddBonus(layout.extra, false);
            if (layout.hasRoof) layout.roofIndex = AddBonus(layout.roofGun, true);

            int AddBonus(Vector3 point, bool rooftop)
            {
                int key = AarisRoomLoot.MaxRooms + (rooftop ? 1 : 0);
                string last = roomHistory.Previous(home.Origin, key);
                var specs = AarisWeaponCatalog.LoadedSpecs;
                if (specs == null || specs.Count == 0) return -1;
                // Choosing the next unused item after a random catalogue
                // index biases the first gun after a long run of duplicates.
                // Reservoir sampling gives each eligible model equal odds.
                int eligible = 0;
                AarisWeaponSpec gun = null, repeat = null;
                for (int j = 0; j < specs.Count; j++)
                {
                    var candidate = specs[j];
                    if (candidate == null || (layout.extraIndex >= 0 && choices[layout.extraIndex] == candidate))
                        continue;
                    bool duplicate = false;
                    for (int k = 0; k < layout.rooms.Length; k++)
                        if (choices[layout.rooms[k].gunIndex] == candidate) { duplicate = true; break; }
                    if (duplicate) continue;
                    if (candidate.id == last) { repeat = candidate; continue; }
                    if (AarisWeaponRandom.Next01(ref seed) * ++eligible < 1f) gun = candidate;
                }
                gun = gun ?? repeat;
                if (gun == null) return -1;
                int index = nextRoomIndex++;
                SetRoomCandidate(index, AarisRoomLoot.EntryBonusSlot + (rooftop ? 1 : 0), point);
                candidates[index].rooftop = rooftop;
                choices[index] = gun;
                roomHistory.Remember(home.Origin, key, gun);
                return index;
            }

            void SetRoomCandidate(int index, int slot, Vector3 point)
            {
                if (index < authoredCandidateCount) candidates[index] = new AarisLootCandidate();
                FillRuntimeCandidate(candidates[index], home.Origin, slot, point);
                candidates[index].roomFloor = layout.floor;
            }
        }

        private void CompleteInitialization(List<AarisLootCandidate> allCandidates)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            StartCoroutine(PlanMatch(allCandidates, true));
#else
            var plan = PlanMatch(allCandidates, false);
            while (plan.MoveNext()) { }
#endif
        }

        // Run the same rolls in the same order on every platform. Leave the
        // public plan and streaming arrays unpublished across every yield.
        private IEnumerator PlanMatch(List<AarisLootCandidate> allCandidates, bool timeSlice)
        {
            const int RollsPerFrame = 192;
            if (timeSlice) yield return null;
            authoredCandidateCount = allCandidates.Count;
            nextRoomIndex = authoredCandidateCount + AarisCompoundLootPlan.MaximumRuntimeHomes * 3;
            int extraRooms = additionalRoomCount +
                AarisCompoundLootPlan.MaximumRuntimeHomes * (AarisRoomLoot.MaxRooms - 1 + 2);
            var candidates = new AarisLootCandidate[authoredCandidateCount + extraRooms +
                AarisCompoundLootPlan.MaximumRuntimeHomes * 3];
            allCandidates.CopyTo(candidates, 0);
            // Reserve the small mutable tail once. No resize or new candidate
            // object is needed when a later settlement finishes safe placement.
            for (int i = authoredCandidateCount; i < candidates.Length; i++)
                candidates[i] = new AarisLootCandidate();
            consumed = new bool[candidates.Length];
            candidateVisuals = new AarisWeaponPickup[candidates.Length];
            nextCandidateProbeAt = new float[candidates.Length];
            alternateProbeSweep = new byte[candidates.Length];
            var choices = new AarisWeaponSpec[candidates.Length];
            // The authored indoor points have a stable per-house origin key.
            // Track which homes actually receive a planned gun, and retain one
            // fallback slot for each home. This is match data, not extra meshes.
            var indoorHomesCovered = new HashSet<string>(StringComparer.Ordinal);
            var fallbackSlotByHome = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < authoredCandidateCount; i++)
            {
                if (timeSlice && i % RollsPerFrame == 0)
                {
                    yield return null;
#if UNITY_ANDROID && !UNITY_EDITOR
                    if (!CanPrepareAndroidLoot()) yield break;
                    // Give ejection, deployment or an incoming model one
                    // clear frame. This essential plan never waits unboundedly.
                    if (AarisMobileStreamingFrameGate.LateFrameBusy) yield return null;
#endif
                }
                var c = candidates[i];
                // Apply the probability to ALL sectors. An early cap on
                // sorted candidates unfairly stocked the west side first
                // and left the east half of the 2km map with no outdoor loot.
                // Spawned GameObjects remain separately capped at MaximumActiveLoot.
                if (!WithinMap(c)) continue;
                bool indoor = c.kind == "indoor";
                if (indoor && !string.IsNullOrEmpty(c.origin) &&
                    !fallbackSlotByHome.ContainsKey(c.origin))
                    fallbackSlotByHome.Add(c.origin, i);
                // The old 32% open-ground chance made most outdoor landing
                // spots look empty. Plan more existing candidates without
                // increasing the active mesh or per-frame physics budgets.
                // Sparse-sector fallback points fill measured 50m map gaps.
                // Always PLAN these candidates; actual visibility still
                // requires real Terrain, floor clearance and collision checks.
                // This changes no live-FBX, build-per-frame or physics budgets.
                float chance = indoor ? 0.72f :
                    c.kind == "tree" ? 0.92f :
                    c.kind == "open" && c.slot >= 200000 ? 1f : 0.78f;
                if (AarisWeaponRandom.Next01(ref rng) > chance) continue;
                var spec = AarisWeaponCatalog.Select(ref rng, indoor);
                if (spec == null) continue;
                choices[i] = spec;
                if (indoor && !string.IsNullOrEmpty(c.origin))
                    indoorHomesCovered.Add(c.origin);
            }
            // Independent 72% rolls can leave all three slots of a home empty.
            // Guarantee one logical slot in each authored indoor house, but do
            // not create another GameObject, widen streaming, or bypass physical
            // floor/reachability checks. Closed/blocked buildings still use
            // TryResolveNearCandidate's existing safe exterior relocation.
            int guaranteedHomes = 0;
            foreach (var home in fallbackSlotByHome)
            {
                if (indoorHomesCovered.Contains(home.Key)) continue;
                var guaranteedSpec = AarisWeaponCatalog.Select(ref rng, true);
                if (guaranteedSpec == null) continue;
                choices[home.Value] = guaranteedSpec;
                indoorHomesCovered.Add(home.Key);
                guaranteedHomes++;
            }
            if (timeSlice) yield return null;
            var compound = new AarisCompoundLootPlan(candidates);
            if (timeSlice) yield return null;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!CanPrepareAndroidLoot()) yield break;
#endif
            // Keep the plan private while distributing the room work.
            // Otherwise the HUD or a late expansion receipt could observe
            // a house before its weapon and canister indices exist.
            roomHistory ??= new AarisCompoundLootPlan.RoomHistory();
            compound.ApplyWeapons(choices, ref rng, roomHistory);
            for (int i = 0; i < compound.AuthoredHomeCount; i++)
            {
                if (timeSlice && i % 12 == 0) yield return null;
                var home = compound.GetHome(i);
                ApplyRoomPlan(home, RoomsFor(home.Origin), candidates, choices);
            }
            if (timeSlice) yield return null;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!CanPrepareAndroidLoot()) yield break;
#endif
            // Even after the rolls were spread out, all 2,000+ addresses
            // used to be hashed on the same frame as the expansion flush.
            // Preserve insertion order and keep both readers gated until
            // the last link is in place. The desktop path never suspends.
            nearbyCandidateCellsCached = false;
            nearbyCandidateIndices.Clear();
            candidateCells.Clear();
            nextInCell = new int[candidates.Length];
            int selected = 0, cursor = 0;
            while (cursor < candidates.Length)
            {
                IndexPlannedCandidates();
                if (!timeSlice) break;
                yield return null;
#if UNITY_ANDROID && !UNITY_EDITOR
                if (!CanPrepareAndroidLoot()) yield break;
#endif
            }

            void IndexPlannedCandidates()
            {
                int end = candidates.Length;
                if (timeSlice)
                {
                    int count = AarisMobileStreamingFrameGate.LateFrameBusy ? 128 : 256;
                    end = Mathf.Min(end, cursor + count);
                }
                for (; cursor < end; cursor++)
                {
                    if (choices[cursor] == null) continue;
                    IndexWeapon(cursor, candidates[cursor]);
                    selected++;
                }
            }

            // Publish the completed grid before accepting queued houses.
            this.candidates = candidates;
            this.choices = choices;
            CompoundPlan = compound;
            runtimeCompoundSource = FindFirstObjectByType<AarisSettlementExpansion>();
            if (runtimeCompoundSource != null) runtimeCompoundSource.FlushRuntimeLoot(this);
            Debug.Log("Aaris: match seed " + matchSeed + ", planned " + selected +
                " offline pickups; covered indoor homes " + indoorHomesCovered.Count +
                "/" + fallbackSlotByHome.Count + " (added " + guaranteedHomes +
                " home fallback plans; actual ground/collision validated near player).");
        }

        private static int CandidateCell(float coordinate) =>
            Mathf.FloorToInt(coordinate / CandidateCellMetres);
        private static long CandidateCellKey(int x, int z) =>
            ((long)x << 32) ^ (uint)z;

        private void IndexWeapon(int i) => IndexWeapon(i, candidates[i]);

        private void IndexWeapon(int i, AarisLootCandidate c)
        {
            long key = CandidateCellKey(CandidateCell(c.x), CandidateCell(c.z));
            nextInCell[i] = -1;
            if (candidateCells.TryGetValue(key, out var cell))
            {
                nextInCell[cell.last] = i;
                candidateCells[key] = (cell.first, i);
            }
            else candidateCells.Add(key, (i, i));
        }

        internal bool TryRegisterRuntimeCompound(AarisSettlementExpansion source, int receiptIndex)
        {
            if (source == null || source.gameObject.scene.handle != gameObject.scene.handle ||
                candidates == null || CompoundPlan == null ||
                !source.TryGetRuntimeLootReceipt(receiptIndex, out AarisCompoundLootReceipt receipt) ||
                receipt.Generation != gameObject.scene.handle) return false;
            runtimeCompoundSource = source;
            if (CompoundPlan.TryFindHome(receipt.Origin, out int existing))
                return CompoundPlan.GetHome(existing).IsRuntime; // Never restock an accepted/consumed pack.
            int first = authoredCandidateCount + CompoundPlan.RuntimeHomeCount * 3;
            if (first < 0 || first + 2 >= candidates.Length) return false;
            uint homeSeed = AarisRoomLoot.HouseSeed(receipt.Origin, matchSeed) ^ 0xA341316Cu;
            AarisWeaponSpec primary = AarisCompoundLootPlan.SelectPrimary(default, ref homeSeed,
                roomHistory.Previous(receipt.Origin, 0));
            if (primary == null || !CompoundPlan.TryAppendRuntimeHome(receipt,
                first, first + 1, first + 2, out int homeIndex)) return false;
            roomHistory.Remember(receipt.Origin, 0, primary);
            FillRuntimeCandidate(candidates[first], receipt.Origin, 0, receipt.Primary);
            FillRuntimeCandidate(candidates[first + 1], receipt.Origin, 1, receipt.Ammo);
            FillRuntimeCandidate(candidates[first + 2], receipt.Origin, 2, receipt.Medical);
            choices[first] = primary;
            Transform placed = source.transform.Find(receipt.Origin);
            if (placed != null && placed.TryGetComponent(out AarisArchitecturalTraversal traversal))
            {
                var layout = AarisRoomLoot.Create(traversal, receipt.Origin, matchSeed, roomHistory);
                if (layout != null)
                {
                    roomPlans[receipt.Origin] = layout;
                    ApplyRoomPlan(CompoundPlan.GetHome(homeIndex), layout, candidates, choices);
                    for (int i = 1; i < layout.rooms.Length; i++)
                        IndexWeapon(layout.rooms[i].gunIndex);
                    if (layout.extraIndex >= 0) IndexWeapon(layout.extraIndex);
                    if (layout.roofIndex >= 0) IndexWeapon(layout.roofIndex);
                }
            }
            IndexWeapon(first);
            nearbyCandidateCellsCached = false;
            nextRefresh = 0f;
            if (player != null && player.TryGetComponent<AarisOfflineTacticalHUD>(out var tactical))
                tactical.NotifyRuntimeCompoundReady(this);
            return true;
        }

        private static void FillRuntimeCandidate(AarisLootCandidate candidate, string origin,
            int slot, Vector3 point)
        {
            candidate.kind = "indoor"; candidate.origin = origin; candidate.slot = slot;
            candidate.x = point.x; candidate.y = point.y; candidate.z = point.z;
        }

        internal bool TryGetCompoundCandidatePosition(int index, out Vector3 position)
        {
            position = default;
            if (candidates == null || index < 0 || index >= candidates.Length) return false;
            AarisLootCandidate candidate = candidates[index];
            if (candidate == null || candidate.kind != "indoor" || !WithinMap(candidate)) return false;
            position = new Vector3(candidate.x, candidate.y, candidate.z);
            return true;
        }

        // Sample the existing loot grid around the destination without touching
        // the player's cached streaming cursor or waking a distant pickup.
        internal bool TryRoamLandmark(Vector3 proposed, out Vector3 point)
        {
            point = proposed;
            if (candidates == null) return false;
            float best = 48f * 48f;
            bool found = false;
            for (int x = CandidateCell(proposed.x - 48f); x <= CandidateCell(proposed.x + 48f); x++)
                for (int z = CandidateCell(proposed.z - 48f); z <= CandidateCell(proposed.z + 48f); z++)
                {
                    if (!candidateCells.TryGetValue(CandidateCellKey(x, z), out var cell)) continue;
                    for (int i = cell.first; i >= 0; i = nextInCell[i])
                    {
                        if (consumed[i]) continue;
                        var c = candidates[i];
                        float dx = c.x - proposed.x, dz = c.z - proposed.z;
                        float square = dx * dx + dz * dz;
                        if (square >= best) continue;
                        best = square;
                        point = new Vector3(c.x, proposed.y, c.z);
                        found = true;
                    }
                }
            return found;
        }

        private void CollectNearbyCandidateIndices(Vector3 center)
        {
            // Expanded cell range includes points in all adjacent cells near
            // boundaries. The precise 50m circle is STILL checked separately
            // for each candidate at its current player distance.
            int firstX = CandidateCell(center.x - ActivationMetres);
            int lastX = CandidateCell(center.x + ActivationMetres);
            int firstZ = CandidateCell(center.z - ActivationMetres);
            int lastZ = CandidateCell(center.z + ActivationMetres);
            if (nearbyCandidateCellsCached &&
                firstX == cachedFirstCellX && lastX == cachedLastCellX &&
                firstZ == cachedFirstCellZ && lastZ == cachedLastCellZ)
                return;
            nearbyCandidateCellsCached = true;
            cachedFirstCellX = firstX; cachedLastCellX = lastX;
            cachedFirstCellZ = firstZ; cachedLastCellZ = lastZ;
            nearbyCandidateIndices.Clear();
            for (int x = firstX; x <= lastX; x++)
                for (int z = firstZ; z <= lastZ; z++)
                    if (candidateCells.TryGetValue(CandidateCellKey(x, z), out var cell))
                        for (int i = cell.first; i >= 0; i = nextInCell[i])
                            nearbyCandidateIndices.Add(i);
            // Stable baseline for all cells before giving the closest room priority.
            nearbyCandidateIndices.Sort();
        }

        private void AppendNativeTreeCover(List<AarisLootCandidate> result)
        {
            // Editor/Desktop preserve synchronous initialization exactly.
            // Execute the shared iterator to completion without frame yields.
            IEnumerator iterator = AppendNativeTreeCoverBatched(result, false);
            while (iterator.MoveNext()) { }
        }

        // The 2 km loot plan uses 64 m cells. Keep one flat head table and one
        // growable point buffer during setup, with no per-cell lists to collect.
        private sealed class TreeLootSpacing
        {
            private const int Side = 32;
            private const float Radius = 32f;
            private readonly int[] heads = new int[Side * Side];
            private readonly List<(Vector2 point, int next)> entries =
                new List<(Vector2, int)>(192);

            private static int Bin(float value) =>
                Mathf.Clamp(CandidateCell(value) + Side / 2, 0, Side - 1);

            internal void Add(float x, float z)
            {
                int bin = Bin(z) * Side + Bin(x);
                entries.Add((new Vector2(x, z), heads[bin]));
                heads[bin] = entries.Count;
            }

            internal bool HasNeighbour(float x, float z)
            {
                int minX = Bin(x - Radius), maxX = Bin(x + Radius);
                int minZ = Bin(z - Radius), maxZ = Bin(z + Radius);
                for (int row = minZ; row <= maxZ; row++)
                    for (int col = minX; col <= maxX; col++)
                    {
                        int link = heads[row * Side + col];
                        while (link != 0)
                        {
                            var entry = entries[link - 1];
                            float dx = entry.point.x - x, dz = entry.point.y - z;
                            if (dx * dx + dz * dz < Radius * Radius) return true;
                            link = entry.next;
                        }
                    }
                return false;
            }
        }

        private IEnumerator AppendNativeTreeCoverBatched(
            List<AarisLootCandidate> result, bool timeSlice)
        {
            // Only tree slots participate in the spacing rule. Keep the same
            // sampled order and RNG; only scheduling changes on Android.
            var treePoints = new TreeLootSpacing();
            foreach (var candidate in result)
                if (candidate != null && candidate.kind == "tree")
                    treePoints.Add(candidate.x, candidate.z);

            foreach (var terrain in Terrain.activeTerrains)
            {
                if (terrain == null || terrain.terrainData == null) continue;
                var data = terrain.terrainData;
                // Read only the sampled native tree indices. Copying every
                // TreeInstance into a new managed array merely to inspect a
                // bounded set of random trees spikes cold-start allocations
                // on phones with limited RAM. Unity 6 GetTreeInstance avoids
                // materializing the complete array; no trees are modified.
                int treeCount = data.treeInstanceCount;
                if (treeCount <= 0) continue;
                int accepted = 0, attempts = 0;
                int examinedThisFrame = 0;
                Vector3 origin = terrain.transform.position;
                Vector3 size = data.size;
                while (accepted < 48 && attempts++ < 240)
                {
                    // A failed spacing/water candidate still costs a native
                    // TerrainData.GetTreeInstance call. Budget attempts, not
                    // accepted sites, to avoid a dense 240-probe single frame.
                    if (timeSlice && examinedThisFrame++ >= 32)
                    {
                        examinedThisFrame = 1;
                        yield return null;
                    }
                    int idx = (int)(AarisWeaponRandom.Next(ref rng) % (uint)treeCount);
                    TreeInstance instance = data.GetTreeInstance(idx);
                    Vector3 tree = origin + Vector3.Scale(instance.position, size);
                    float angle = AarisWeaponRandom.Next01(ref rng) * Mathf.PI * 2f;
                    float distance = 2f + AarisWeaponRandom.Next01(ref rng) * 7f;
                    float x = tree.x + Mathf.Cos(angle) * distance;
                    float z = tree.z + Mathf.Sin(angle) * distance;
                    if (x < -955f || x > 955f || z < -955f || z > 955f) continue;
                    if (treePoints.HasNeighbour(x, z)) continue;
                    result.Add(new AarisLootCandidate
                    {
                        kind = "tree", x = x, y = 0f, z = z,
                        origin = "native Terrain tree", slot = idx
                    });
                    treePoints.Add(x, z);
                    accepted++;
                }
                // Even an unusually sparse tile with few/no accepted trees
                // must not integrate the next tile in the same Android frame.
                if (timeSlice) yield return null;
            }
        }

        private static bool WithinMap(AarisLootCandidate c) =>
            c != null && c.x >= -957f && c.x <= 957f &&
            c.z >= -957f && c.z <= 957f;

        private static Terrain TerrainAt(float x, float z, Terrain[] terrains)
        {
            foreach (var t in terrains)
            {
                if (t == null || t.terrainData == null) continue;
                Vector3 p = t.transform.position;
                Vector3 s = t.terrainData.size;
                if (x >= p.x && x <= p.x + s.x && z >= p.z && z <= p.z + s.z)
                    return t;
            }
            return null;
        }

        // Never trust saturated, unordered NonAlloc hit lists. Only allocate
        // when even a larger reusable buffer is incomplete.
        private int CompleteRaycastOverflow(Ray ray, float distance, out RaycastHit[] results)
        {
            results = overflowRayHits;
            int count = Physics.RaycastNonAlloc(ray, overflowRayHits, distance,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (count >= overflowRayHits.Length)
            {
                results = Physics.RaycastAll(ray, distance,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                count = results.Length;
            }
            return count;
        }

        private bool TryResolve(AarisLootCandidate c, Terrain[] terrains,
            out Vector3 spot, out Vector3 normal, float offsetX = 0f,
            float offsetZ = 0f, bool forceOutdoor = false)
        {
            spot = default;
            normal = Vector3.up;
            float x = c.x + offsetX, z = c.z + offsetZ;
            var terrain = TerrainAt(x, z, terrains);
            if (terrain == null) return false;
            forceOutdoor |= c.roomFloor is TerrainCollider;
            bool indoor = c.kind == "indoor" && !forceOutdoor;
            // For outdoor positions use the native Terrain surface, NOT
            // the first arbitrary roof encountered from the sky.
            // Terrain.SampleHeight samples world XZ but returns the height relative
            // to the Terrain transform. These tiles start at world Y = -120;
            // omitting that offset makes all floor rays start 120m too high.
            // Indoor locations retain the authored floor height.
            float expectedGround = indoor ? c.y :
                terrain.transform.position.y +
                terrain.SampleHeight(new Vector3(x, 0f, z));
            if (expectedGround <= SeaLevel + 0.7f) return false;
            Vector3 start = new Vector3(x, expectedGround + 1.9f, z);
            // A single down-ray can stop on the roof of a low house before
            // reaching its floor. Inspect ALL bounded hits and select the
            // supporting surface nearest the authored ground elevation.
            Ray groundRay = new Ray(start, Vector3.down);
            int hits = Physics.RaycastNonAlloc(groundRay,
                candidateFloorHits, 3.3f, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);
            RaycastHit[] floorHits = candidateFloorHits;
            // A saturated unsorted buffer is NOT a complete set of floor
            // candidates. Query all hits only on overflow, so the nearest
            // usable ground can still win without accepting rooftop loot.
            if (hits >= candidateFloorHits.Length)
            {
                hits = CompleteRaycastOverflow(groundRay, 3.3f, out floorHits);
            }
            RaycastHit floor = default(RaycastHit);
            bool foundFloor = false;
            float closestHeight = .85f;
            for (int i = 0; i < hits; i++)
            {
                RaycastHit candidate = floorHits[i];
                if (candidate.collider == null ||
                    candidate.normal.y < (indoor ? .94f : .90f))
                    continue;
                // A road or porch slightly above the native ground can
                // support outdoor loot. Require stationary, nearly ground-
                // level geometry; never accept a moving car or elevated roof.
                if (!indoor && !(candidate.collider is TerrainCollider) &&
                    (candidate.collider.attachedRigidbody != null ||
                     Mathf.Abs(candidate.point.y - expectedGround) > 0.38f))
                    continue;
                float difference = Mathf.Abs(candidate.point.y - expectedGround);
                if (difference >= closestHeight) continue;
                // Wait for the real house collider. Terrain, a player or a
                // staircase near this point cannot impersonate the room slab.
                if (c.roomFloor != null && (candidate.collider != c.roomFloor || difference > .10f)) continue;
                floor = candidate;
                closestHeight = difference;
                foundFloor = true;
            }
            if (!foundFloor) return false;

            if (c.rooftop)
            {
                // Only an authored stair landing can create this slot.
                // Verify the exact supporting mesh, flatness and headroom
                // even if the collider was streamed out between visits.
                if (!indoor || !c.roomFloor || floor.collider != c.roomFloor ||
                    floor.normal.y < .96f || c.roomFloor.Raycast(
                        new Ray(floor.point + Vector3.up * .1f, Vector3.up), out _, 2f)) return false;
            }
            else if (indoor)
            {
                // AABB alone NEVER proves that an area has an interior.
                // Require a physical ceiling and a flat solid support.
                Vector3 above = floor.point + Vector3.up * 0.78f;
                if (!Physics.Raycast(above, Vector3.up, out RaycastHit roof, 15f,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    return false;
                if (roof.collider is TerrainCollider) return false;
                if (c.roomFloor != null && roof.collider != c.roomFloor) return false;
                if (roof.distance < 1.05f) return false; // unusably low roof
            }
            else if (!(floor.collider is TerrainCollider))
            {
                // Defence in depth against a roof/vehicle when an outdoor
                // candidate resolves onto a built floor near terrain.
                if (floor.collider.attachedRigidbody != null ||
                    Mathf.Abs(floor.point.y - expectedGround) > 0.38f)
                    return false;
            }

            // A sealed replacement house can invalidate authored indoor loot.
            // Exterior retries must reject terrain hidden below a solid roof.
            if (forceOutdoor)
            {
                Vector3 above = floor.point + Vector3.up * 0.8f;
                if (Physics.Raycast(above, Vector3.up, out RaycastHit roof, 4.5f,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                    !(roof.collider is TerrainCollider))
                    return false;
            }

            Vector3 center = floor.point + Vector3.up * 0.43f;
            if (c.roomFloor != null && player != null)
            {
                // A player can land on a room slot before its turn to stream.
                // Exclude only that player's body, as for dropped supplies.
                // A saturated buffer cannot prove that the space is clear.
                int count = Physics.OverlapCapsuleNonAlloc(center + Vector3.down * .05f,
                    center + Vector3.up * .25f, .19f, dropBlockers,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                if (count >= dropBlockers.Length) return false;
                for (int i = 0; i < count; i++)
                    if (dropBlockers[i] != null && !dropBlockers[i].transform.IsChildOf(player))
                        return false;
            }
            else if (Physics.CheckCapsule(center + Vector3.down * .05f,
                center + Vector3.up * .25f, .19f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                return false; // no inside-wall or furniture placement

            normal = floor.normal;
            spot = floor.point + normal * LootRootFloorClearance;
            return true;
        }

        // A newly authored rock, tree trunk or building can occupy a planned
        // outdoor slot. Retrying that identical blocked slot forever leaves
        // an area empty even though clear ground is a few metres away.
        // Test only two deterministic neighbours and share a strict physics
        // query budget across the entire mobile streaming frame. Invalid
        // indoor floors may fall back to safe uncovered ground outside houses.
        private bool TryResolveNearCandidate(AarisLootCandidate candidate,
            int index, Terrain[] terrains, ref int alternateProbeBudget,
            out Vector3 spot, out Vector3 normal)
        {
            if (TryResolve(candidate, terrains, out spot, out normal)) return true;
            // Room loot retains its exact spot when blocked temporarily.
            // Never relocate an upstairs weapon to a courtyard or another room.
            if (candidate.roomFloor != null || candidate.rooftop) return false;
            bool relocateIndoor = candidate.kind == "indoor";

            uint hash = matchSeed ^ (unchecked((uint)(index + 1)) * 2654435761u);
            // The old deterministic offsets never changed: a rock or wall at
            // both probes permanently emptied the slot. Sweep eight headings
            // on successive 3s retries without raising the per-frame query cap.
            int sweep = alternateProbeSweep[index] & 7;
            if (alternateProbeBudget > 0)
                alternateProbeSweep[index] = (byte)((sweep + 1) & 7);
            float angle = (hash & 65535u) * (Mathf.PI * 2f / 65536f) +
                sweep * (Mathf.PI * 0.25f);
            for (int alternative = 0; alternative < 2 && alternateProbeBudget > 0; alternative++)
            {
                alternateProbeBudget--;
                float heading = angle + (alternative == 0 ? 0f : Mathf.PI * 0.75f);
                float distance = relocateIndoor
                    ? (alternative == 0 ? 5.5f : 9.0f)
                    : (alternative == 0 ? 2.5f : 4.5f);
                float x = candidate.x + Mathf.Cos(heading) * distance;
                float z = candidate.z + Mathf.Sin(heading) * distance;
                if (x < -957f || x > 957f || z < -957f || z > 957f)
                    continue;
                if (TryResolve(candidate, terrains, out spot, out normal,
                    x - candidate.x, z - candidate.z,
                    forceOutdoor: relocateIndoor))
                    return true;
            }
            return false;
        }

        internal bool TryResolveCompoundSupply(int candidateIndex, Vector2 offset,
            out Vector3 spot, out Vector3 normal)
        {
            spot = Vector3.zero; normal = Vector3.up;
            if (candidates == null || candidateIndex < 0 || candidateIndex >= candidates.Length)
                return false;
            if (cachedTerrains == null || cachedTerrains.Length == 0) cachedTerrains = Terrain.activeTerrains;
            AarisLootCandidate candidate = candidates[candidateIndex];
            if (offset.sqrMagnitude > .001f)
                return TryResolve(candidate, cachedTerrains, out spot, out normal, offset.x, offset.y);
            int budget = 1;
            return TryResolveNearCandidate(candidate, candidateIndex, cachedTerrains, ref budget,
                out spot, out normal);
        }

        private bool CanReachPickup(AarisWeaponPickup pickup) => CanReachPoint(pickup.transform.position);

        private bool CanReachPoint(Vector3 position) =>
            HasClearPickupPath(player, position);

        // Shared player/bot LOS. Only the looter's own body is excluded.
        // Bot loot attempts are already staggered on the AI think tick.
        private bool HasClearPickupPath(Transform looter, Vector3 position)
        {
            if (looter == null) return false;
            // Match the death-crate pickup gate: a fixed standing-height
            // ray can pass OVER low cover when the player is actually
            // crouching or crawling. Read the current collision capsule on
            // each nearby attempt, including a newly changed stance. Bots
            // without a CharacterController retain the original fallback.
            // Only the requesting looter's colliders are ignored.
            float eyeHeight = .95f;
            if (looter.TryGetComponent(out CharacterController body))
            {
                float footOffset = body.center.y - body.height * .5f;
                eyeHeight = Mathf.Clamp(footOffset +
                    body.height * .65f, .33f, .95f);
            }
            Vector3 eye = looter.position + Vector3.up * eyeHeight;
            Vector3 target = position + Vector3.up * .24f;
            Vector3 toTarget = target - eye;
            float distance = toTarget.magnitude;
            if (distance <= 0.001f) return true;
            Ray sightLine = new Ray(eye, toTarget / distance);
            int hits = Physics.RaycastNonAlloc(sightLine, pickupObstructions, distance,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            RaycastHit[] sightHits = pickupObstructions;
            // The non-allocating buffer can be saturated by the player's own
            // colliders before it includes a wall. Never accept incomplete
            // occlusion data; inspect every hit only on this rare overflow.
            if (hits >= pickupObstructions.Length)
            {
                // A known blocker is already conclusive even in an unordered,
                // incomplete result. Avoid a larger ray and eventual RaycastAll
                // allocation when crowded cover has already closed this lane.
                // All-self/null results still require the complete fallback.
                for (int i = 0; i < hits; i++)
                {
                    var collider = pickupObstructions[i].collider;
                    if (collider == null || collider.transform.IsChildOf(looter)) continue;
                    return false;
                }
                hits = CompleteRaycastOverflow(sightLine, distance, out sightHits);
            }
            for (int i = 0; i < hits; i++)
            {
                var collider = sightHits[i].collider;
                if (collider == null || collider.transform.IsChildOf(looter)) continue;
                return false;
            }
            // Streaming can disable solid house colliders while keeping their
            // cached bounds in the player's authored cover index. PhysX alone
            // then reports a false clear path. Use the SAME stance-aware ray
            // for player and rival floor-loot attempts, as for death crates.
            if (playerMotor == null && player != null)
                player.TryGetComponent(out playerMotor);
            AarisNearbyColliders cover = playerMotor != null
                ? playerMotor.CombatCover : null;
            return cover == null ||
                !cover.TryGetInactiveCoverHit(sightLine, distance, out _);
        }

        private AarisDroppedWeapon FindDrop(int id)
        {
            int index = DropIndex(id);
            return index >= 0 ? dropped[index] : null;
        }

        // CreateDropped appends strictly decreasing IDs. RemoveAt preserves
        // that order even when failed exchanges leave gaps. The 10 Hz pickup
        // pass must not walk the entire match history for every visible drop.
        private int DropIndex(int id)
        {
            int lo = 0, hi = dropped.Count - 1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                int key = dropped[mid].id;
                if (key == id) return mid;
                if (key > id) lo = mid + 1;
                else hi = mid - 1;
            }
            return -1;
        }

        private void DeleteDrop(int id)
        {
            int index = DropIndex(id);
            if (index >= 0) dropped.RemoveAt(index);
        }

        private AarisDroppedWeapon CreateDropped(AarisWeaponState state,
            Vector3 point, Quaternion rotation, bool protectOwner, bool deferVisual = false) =>
            ReserveDrop(state, point, rotation, protectOwner, deferVisual, immediateTransfer: false);

        private AarisDroppedWeapon ReserveDrop(AarisWeaponState state, Vector3 point,
            Quaternion rotation, bool protectOwner, bool deferVisual, bool immediateTransfer)
        {
            if (state == null || state.Spec == null ||
                dropped.Count >= MaximumDroppedLoot) return null;
            // Player-initiated drops bypass the nearby stream builder. Cap
            // their immediate 3D visuals too, or repeated drops can create
            // hundreds of pickups around the player on a 2 GB phone.
            // Deferred weapon swaps keep their persistent records and are
            // visualized later by the same capped streamer.
            if (!deferVisual && active.Count >= MaximumActiveLoot) return null;
            int id = nextDropId--;
            var record = new AarisDroppedWeapon
            {
                id = id, state = state, position = point, rotation = rotation,
                ownerLock = protectOwner ? new AarisOwnerDropLock(Time.unscaledTime) : default
            };
            // During an exchange, defer the previous gun mesh to the next
            // bounded loot-stream tick. This avoids two FBX Instantiates
            // during the same mobile frame as the new equipped model.
            if (!deferVisual)
            {
                var root = new GameObject("Dropped " + state.Spec.displayName + " #" + (-id));
                root.transform.SetParent(transform, false);
                root.transform.SetPositionAndRotation(point, rotation);
                var pickup = root.AddComponent<AarisWeaponPickup>();
                // The verified starter only exists for the duration of this
                // synchronous transaction. Other drops need full visuals.
                bool ready = immediateTransfer ? pickup.BindNewPickup(state, id) : pickup.Initialize(state, id);
                if (!ready)
                {
                    Destroy(root);
                    return null;
                }
                record.visible = pickup;
                active.Add(pickup);
            }
            dropped.Add(record);
            if (Debug.isDebugBuild)
                Debug.Log("AARIS_LOOT_DROPPED " + state.Spec.id +
                    " pos=" + point.ToString("F2"));
            return record;
        }

        private void UndoDrop(AarisDroppedWeapon record)
        {
            if (record == null) return;
            if (record.visible != null)
            {
                active.Remove(record.visible);
                Destroy(record.visible.gameObject);
            }
            DeleteDrop(record.id);
        }

        internal bool TryFindDropSpot(out Vector3 position, out Quaternion rotation,
            bool requireReachable = false)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;
            if (player == null) return false;
            Vector3 forward = player.forward;
            Vector3 right = player.right;
            // Preserve the original twelve probes for voluntary weapon drops.
            // After a parachute landing only, eight interleaved directions
            // explore the remaining close ground before resorting to an
            // invisible emergency equip. All probes stay within 2.15m pickup
            // reach and retain floor, clearance and line-of-sight validation.
            // This runs only on the bounded loot tick, not every frame.
            for (int attempt = 0; attempt < (requireReachable ? 20 : 12); attempt++)
            {
                Vector3 direction;
                float distance;
                if (attempt < 4)
                {
                    direction = attempt == 0 ? forward :
                        attempt == 1 ? -forward : attempt == 2 ? right : -right;
                    distance = .65f;
                }
                else if (attempt < 8)
                {
                    float f = (attempt & 1) == 0 ? 1f : -1f;
                    float r = (attempt & 2) == 0 ? 1f : -1f;
                    direction = (forward * f + right * r).normalized;
                    distance = 1.12f;
                }
                else if (attempt < 12)
                {
                    direction = attempt == 8 ? forward :
                        attempt == 9 ? -forward : attempt == 10 ? right : -right;
                    distance = 1.55f;
                }
                else
                {
                    // Landing starter only: diagonally staggered outer ring.
                    // 1.80m plus pickup-height difference remains in reach.
                    float angle = (attempt - 12) * (Mathf.PI / 4f) + Mathf.PI / 8f;
                    direction = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                    distance = 1.80f;
                }
                Vector3 place = player.position + direction * distance;
                if (place.x < -957f || place.x > 957f ||
                    place.z < -957f || place.z > 957f) continue;
                Ray ray = new Ray(place + Vector3.up * 1.6f, Vector3.down);
                int count = Physics.RaycastNonAlloc(ray, dropFloorHits, 3.5f,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                RaycastHit[] resolvedFloors = dropFloorHits;
                if (count >= dropFloorHits.Length)
                {
                    count = CompleteRaycastOverflow(ray, 3.5f, out resolvedFloors);
                }
                float best = float.PositiveInfinity;
                Collider floor = null;
                Vector3 hitPoint = Vector3.zero;
                Vector3 floorNormal = Vector3.up;
                for (int i = 0; i < count; i++)
                {
                    var hit = resolvedFloors[i];
                    if (hit.collider == null ||
                        hit.collider.transform.IsChildOf(player) ||
                        hit.normal.y < 0.83f || hit.distance >= best ||
                        hit.point.y <= SeaLevel + .7f ||
                        Mathf.Abs(hit.point.y - player.position.y) > .75f)
                        continue; // Do not throw a gun off a roof/cliff below the player.
                    floor = hit.collider;
                    hitPoint = hit.point;
                    floorNormal = hit.normal;
                    best = hit.distance;
                }
                if (floor == null) continue;
                Vector3 middle = hitPoint + Vector3.up * .44f;
                Vector3 capsuleBottom = middle + Vector3.down * .06f;
                Vector3 capsuleTop = middle + Vector3.up * .19f;
                int blockers = Physics.OverlapCapsuleNonAlloc(
                    capsuleBottom, capsuleTop, .22f, dropBlockers,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                Collider[] nearbyBlockers = dropBlockers;
                if (blockers >= dropBlockers.Length)
                {
                    // Never treat a partial collider set as an empty space.
                    // Preserve the complete floor/player exclusion checks.
                    nearbyBlockers = overflowBlockers;
                    blockers = Physics.OverlapCapsuleNonAlloc(
                        capsuleBottom, capsuleTop, .22f, overflowBlockers,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                    if (blockers >= overflowBlockers.Length)
                    {
                        nearbyBlockers = Physics.OverlapCapsule(
                            capsuleBottom, capsuleTop, .22f,
                            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                        blockers = nearbyBlockers.Length;
                    }
                }
                bool clear = true;
                for (int i = 0; i < blockers; i++)
                {
                    var obstacle = nearbyBlockers[i];
                    if (obstacle == null || obstacle == floor ||
                        obstacle.transform.IsChildOf(player)) continue;
                    clear = false;
                    break;
                }
                if (!clear) continue;
                Vector3 candidate = hitPoint + floorNormal * LootRootFloorClearance;
                if (requireReachable && !CanReachPoint(candidate)) continue;
                position = candidate;
                rotation = Quaternion.LookRotation(
                    Vector3.ProjectOnPlane(direction, floorNormal), floorNormal);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Reserve a genuine streamed floor drop before replacing the hand gun
        /// with a death-crate gun when both weapon slots are occupied.
        /// The outgoing gun is not destroyed if terrain, capacity or model
        /// preload fails. One optional visual is deferred to another frame.
        /// </summary>
        internal bool TryExchangeDeathCrateGun(AarisWeaponState incoming)
        {
            if (!isActiveAndEnabled || Time.timeScale <= 0f ||
                inventory == null || !inventory.isActiveAndEnabled ||
                player == null || player != inventory.transform ||
                !HasLandingAuthority || !inventory.RequiresExchangeDrop ||
                inventory.Current == null || incoming == null ||
                incoming.Spec == null || !incoming.Spec.Valid ||
                !TryFindDropSpot(out Vector3 point, out Quaternion rotation, requireReachable: true))
                return false;

            AarisWeaponState outgoing = inventory.Current.CaptureState();
            AarisDroppedWeapon reserved = CreateDropped(outgoing, point, rotation, protectOwner: true,
                deferVisual: true);
            if (reserved == null) return false;
            if (!inventory.TryPickup(incoming, out AarisWeaponState displaced))
            {
                UndoDrop(reserved);
                return false;
            }
            // The saved record contains the complete outgoing magazine,
            // reserve and reload state. Incoming crate ammo is consumed only
            // after this method reports a successful replacement.
            requestPickupUntil = 0f;
            nextRefresh = 0f;
            return true;
        }

        /// <summary>
        /// Preserve the equipped gun on validated ground before removing it.
        /// If no safe floor is found, keep the gun in hand; never delete it.
        /// </summary>
        public bool TryDropEquipped() =>
            inventory != null && inventory.HasGun && inventory.ShowWeaponControls && TryDropGun(inventory.Current);

        internal bool TryDropGun(AarisEquippedGun gun)
        {
            // Reserve a real floor object before removing state from either slot.
            if (!isActiveAndEnabled || Time.timeScale <= 0f || inventory == null ||
                !inventory.isActiveAndEnabled || player == null || !HasLandingAuthority ||
                gun == null || (gun != inventory.Current && gun != inventory.Stowed) ||
                active.Count >= MaximumActiveLoot ||
                !TryFindDropSpot(out Vector3 point, out Quaternion rotation)) return false;
            var state = gun.CaptureState();
            var record = CreateDropped(state, point, rotation, protectOwner: true);
            if (record == null) return false;
            if (!inventory.TryRemoveGun(gun, out _))
            {
                UndoDrop(record);
                return false;
            }
            requestPickupUntil = 0f;
            nextPickupScan = 0f;
            allowInitialAutoPickup = false;
            return true;
        }

        private bool TryTake(AarisWeaponPickup pickup) => CommitPickup(pickup, false);

        private bool CommitPickup(AarisWeaponPickup pickup, bool automatic)
        {
            if (!HasLandingAuthority || Time.timeScale <= 0f ||
                pickup == null || pickup.State == null || inventory == null ||
                !inventory.ShowWeaponControls || !pickup.TryReserve()) return false;

            // Reserve the previous gun at the location already proven to be
            // a reachable, clear loot spot. This prevents inventing a second
            // floor position inside a wall while switching weapons.
            // A spare back slot absorbs the previous gun without creating a
            // phantom ground pickup. Reserve a replacement only when both
            // physical carried slots are already full.
            var outgoing = !automatic && inventory.RequiresExchangeDrop && inventory.Current != null
                ? inventory.Current.CaptureState() : null;
            var replacement = outgoing != null
                ? CreateDropped(outgoing, pickup.transform.position, pickup.transform.rotation, protectOwner: true,
                    deferVisual: true) : null;
            if (outgoing != null && replacement == null)
            {
                pickup.ReleaseReservation();
                return false;
            }

            // A pickup instantiates or rebinds a held weapon. Keep other
            // optional integrations off this frame, even on a pool hit.
            AarisMobileStreamingFrameGate.ProtectInteraction(
                AarisMobileStreamingFrameGate.FrameActivity.Loot, tailFrames: 0);
            AarisWeaponState exchanged = null;
            bool installed = pickup.HasFloorModel
                ? inventory.TryEquipFloorWeapon(pickup, automatic, out exchanged)
                : automatic ? inventory.TryAutoPickup(pickup.State)
                            : inventory.TryPickup(pickup.State, out exchanged);
            if (!installed)
            {
                UndoDrop(replacement);
                pickup.ReleaseReservation();
                return false;
            }

            // Commit the loot transaction only after the new gun is held.
            int id = pickup.CandidateIndex;
            if (id >= 0)
            {
                consumed[id] = true;
                candidateVisuals[id] = null;
            }
            else
                DeleteDrop(id);
            pickup.CommitConsumed();
            playerPickupFrame = Time.frameCount;
#if UNITY_ANDROID && !UNITY_EDITOR
            lastPickupFrame = Time.frameCount;
#endif
            active.Remove(pickup);
            if (!TryRecycleConsumedVisual(pickup))
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                // The pickup transaction is already committed. Defer only
                // other OPTIONAL native models/snapshots during a real Destroy
                // frame; pooled visuals have no native reclamation work.
                AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
#endif
                Destroy(pickup.gameObject);
            }
            requestPickupUntil = 0f;
            manualPickup = null;
            if (Debug.isDebugBuild)
                Debug.Log("AARIS_LOOT_COLLECTED " + pickup.Spec.displayName +
                    " from=" + id + " saved_old=" + (exchanged != null));
            return true;
        }

        internal AarisWeaponPickup FindScavengeTarget(Transform rival)
        {
            if (rival == null) return null;
            Vector3 feet = rival.position;
            // Keep one alternative during the existing scan. An item on
            // the other side of a wall shouldn't hide one in the open.
            // Fall back at most once, regardless of how dense the loot is.
            float best = 25f * 25f, second = best;
            AarisWeaponPickup nearest = null, alternate = null;
            foreach (var pickup in active)
            {
                if (pickup == null || pickup.IsConsumed || pickup.State == null ||
                    !pickup.gameObject.activeInHierarchy) continue;
                Vector3 delta = pickup.transform.position - feet;
                float square = delta.sqrMagnitude;
                if (square >= second || Mathf.Abs(delta.y) > 2.5f) continue;
                if (square < best)
                {
                    second = best;
                    alternate = nearest;
                    best = square;
                    nearest = pickup;
                }
                else
                {
                    second = square;
                    alternate = pickup;
                }
            }
            if (nearest != null && HasClearPickupPath(rival, nearest.transform.position)) return nearest;
            return alternate != null && HasClearPickupPath(rival, alternate.transform.position) ? alternate : null;
        }

        // Bot pickup uses the exact same floor weapon record as player pickup.
        // It never clones a gun, invents ammunition or desynchronizes the
        // candidate-consumed registry. Bot callers are already time-sliced.
        internal bool TryTakeForRival(Transform rival, out AarisWeaponState acquired)
        {
            acquired = null;
            if (!isActiveAndEnabled || rival == null || !HasLandingAuthority ||
                Time.timeScale <= 0f) return false;
            Vector3 position = rival.position;
            for (int i = active.Count - 1; i >= 0; i--)
            {
                AarisWeaponPickup pickup = active[i];
                if (pickup == null || pickup.IsConsumed || pickup.State == null ||
                    !pickup.gameObject.activeInHierarchy)
                    continue;
                if ((pickup.transform.position - position).sqrMagnitude >
                    PickupDistance * PickupDistance) continue;
                // Never consume or reserve a floor gun through solid cover.
                if (!HasClearPickupPath(rival, pickup.transform.position)) continue;
                if (!pickup.TryReserve()) continue;
                int id = pickup.CandidateIndex;
                if (id >= 0)
                {
                    if (consumed == null || id >= consumed.Length)
                    {
                        pickup.ReleaseReservation();
                        continue;
                    }
                    consumed[id] = true;
                    candidateVisuals[id] = null;
                }
                else DeleteDrop(id);
                // Transfer the actual immutable floor state, not merely its
                // weapon ID. A rival must not refill an already-spent magazine
                // or create reserve rounds that never existed on the ground.
                acquired = pickup.State;
                pickup.CommitConsumed();
#if UNITY_ANDROID && !UNITY_EDITOR
                lastPickupFrame = Time.frameCount;
#endif
                active.RemoveAt(i);
                if (!TryRecycleConsumedVisual(pickup))
                {
#if UNITY_ANDROID && !UNITY_EDITOR
                    AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
#endif
                    Destroy(pickup.gameObject);
                }
                if (Debug.isDebugBuild)
                    Debug.Log("AARIS_BOT_GROUND_LOOT id=" + id +
                        " gun=" + acquired.Spec.id);
                return true;
            }
            return false;
        }

        private void Update()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            // Reclaim expired/low-memory idle models even when airborne or
            // gameplay is paused. Zero native work on ordinary frames.
            if (idlePoolTrimPending || Time.unscaledTime >= nextIdlePoolTrimAt)
            {
                nextIdlePoolTrimAt = Time.unscaledTime + 0.5f;
                TrimIdleLootVisuals(Time.unscaledTime);
            }
#endif
            if (player == null || inventory == null || candidates == null) return;
            // Streamed loot uses unscaled time, so a game pause otherwise still
            // completes pickup/drop transactions while the character is frozen.
            // Clear latched taps and force one fresh range/LOS poll on resume.
            // The foot motor and combat HUD are deliberately disabled in
            // flight. Let the final glide prepare visuals, never transactions.
            bool approach = !HasLandingAuthority && drop.IsUnderCanopy &&
                !drop.ShouldDeferGroundLoot;
            if (Time.timeScale <= 0f || (!approach && !inventory.ShowWeaponControls))
            {
                requestPickupUntil = 0f;
                manualPickup = null;
                nextRefresh = 0f;
                streamFramesRemaining = 0;
                return;
            }
            if (drop != null && drop.ShouldDeferGroundLoot)
            {
                requestPickupUntil = 0f;
                manualPickup = null;
                nextRefresh = 0f; // Resume the normal budget on the first near-ground frame.
                streamFramesRemaining = 0;
                return;
            }
            float now = Time.unscaledTime;
            Vector3 playerPosition = player.position;
            bool refresh = now >= nextRefresh;
            if (refresh)
            {
                nextRefresh = now + .33f;
                streamFramesRemaining = StreamFramesPerRefresh;
            }
            if (refresh || now >= nextPickupScan)
            {
                nextPickupScan = now + .10f;
                if (RefreshPickups(playerPosition, now, refresh)) streamFramesRemaining = 0;
            }

            // Give ordinary nearby pickups the first chance. After that, a
            // busy stream or teardown batch cannot starve the landing fallback.
            if (!starterLootSettled && HasLandingAuthority && now >= nextStarterRetryAt)
            {
                nextStarterRetryAt = now + 0.5f;
                EnsureStarterLoot(playerPosition);
                if (starterLootSettled) return;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            if (farCount > 0 && RetireDeferredPickup(playerPosition, now))
            {
                // Keep the build window open through the settle frame, even
                // when all 40 visible slots were occupied before this pass.
                streamFramesRemaining = StreamFramesPerRefresh;
                return;
            }
#endif
            if (streamFramesRemaining > 0)
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                // A 330 ms poll can repeat every 10 or 20 frames, always
                // missing the fifth-frame slot during a sustained turn.
                // Keep the three attempts for frames where the gate could
                // admit them. Never bank more than one refresh window.
                if (AarisMobileStreamingFrameGate.PaceOptionalWork &&
                    AarisMobileStreamingFrameGate.WorldWorkReserved) return;
#endif
                streamFramesRemaining--;
                if (StreamNearby(playerPosition, now)) return;
                streamFramesRemaining = 0;
            }
        }

        private bool RefreshPickups(Vector3 playerPosition, float now, bool unloadFar)
        {
            float releaseSquared = ReleaseMetres * ReleaseMetres;
            float bestDistance = PickupDistance * PickupDistance;
            bool mayPickup = HasLandingAuthority && Time.timeScale > 0f &&
                inventory != null && inventory.ShowWeaponControls;
            bool explicitPickup = mayPickup && requestPickupUntil > 0f &&
                now <= requestPickupUntil;
            bool automaticPickup = mayPickup && !explicitPickup &&
                !inventory.RequiresExchangeDrop;
            AarisWeaponPickup bestPickup = null;
            AarisWeaponPickup bestAutomaticPickup = null;
            int unloaded = 0;

#if UNITY_ANDROID && !UNITY_EDITOR
            // Keep the six-item allowance across slow polls. Replacing a
            // partial batch would starve the build opportunity at its end.
            if (farCount > 0) unloadFar = false;
#endif
            // Unload far visuals, never their planned match state.
            for (int i = active.Count - 1; i >= 0; i--)
            {
                var pickup = active[i];
                if (pickup == null)
                {
                    active.RemoveAt(i);
                    continue;
                }
                float d2 = (pickup.transform.position - playerPosition).sqrMagnitude;
                var dropRecord = pickup.CandidateIndex < 0 ? FindDrop(pickup.CandidateIndex) : null;
                bool unlocked = dropRecord == null || dropRecord.ownerLock.AllowsAutoPickup(d2, now);
                if (unloadFar && d2 > releaseSquared)
                {
                    // Already too far for interaction. Delay excess visual
                    // teardown to later 330 ms polls instead of stalling a frame.
                    if (unloaded >= MaximumUnloadsPerRefresh) continue;
#if UNITY_ANDROID && !UNITY_EDITOR
                    // A larger phone can also enter temporary pacing mid-match.
                    if (budgetAndroidLootStreaming || AarisMobileStreamingFrameGate.PaceOptionalWork)
                    {
                        farPickups[farCount++] = pickup;
                        unloaded++;
                        continue;
                    }
#endif
                    RetireFarPickupAt(i, pickup, now, unloaded);
                    unloaded++;
                    continue;
                }
                // Always sample owner exit above, even outside pickup range.
                // Only nearby items need ordering. Insert ahead of equal distances
                // so the lower active index still wins the reverse scan's ties.
                bool nearest = mayPickup && d2 <= bestDistance &&
                    (!automaticPickup || !unlocked);
                bool nearestAutomatic = automaticPickup && unlocked && d2 <= bestDistance;
                if (!nearest && !nearestAutomatic) continue;
                int slot = pickupChecks.Count;
                while (slot > 0 && d2 <= pickupChecks[slot - 1].d2) slot--;
                pickupChecks.Insert(slot, (pickup, d2, nearest));
            }

            // Stop at the first reachable gun in each independent group.
            // A locked owner drop can still offer a manual tap while a
            // different, unlocked gun fills a free slot automatically.
            for (int i = 0; i < pickupChecks.Count; i++)
            {
                var check = pickupChecks[i];
                var pickup = check.pickup;
                bool nearest = check.manual && bestPickup == null;
                bool nearestAutomatic = !check.manual && bestAutomaticPickup == null;
                if ((!nearest && !nearestAutomatic) ||
                    !CanReachPickup(pickup)) continue;
                if (nearest) bestPickup = pickup;
                else bestAutomaticPickup = pickup;
                if (bestPickup != null && (!automaticPickup || bestAutomaticPickup != null)) break;
            }
            pickupChecks.Clear();
            manualPickup = bestPickup;
            if (explicitPickup) return bestPickup != null && TryTake(bestPickup);
            return bestAutomaticPickup != null && CommitPickup(bestAutomaticPickup, true);
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private bool RetireDeferredPickup(Vector3 playerPosition, float now)
        {
            int frame = Time.frameCount;
            if (frame == lastPickupFrame || frame < nextRetirementFrame) return false;
            while (farCount > 0)
            {
                var pickup = farPickups[farCount - 1];
                // Recheck distance and live ownership after every denial.
                // Discard stale entries without spending a native slot.
                int index = pickup == null || pickup.IsConsumed ||
                    (pickup.transform.position - playerPosition).sqrMagnitude <= ReleaseMetres * ReleaseMetres
                    ? -1 : active.IndexOf(pickup);
                if (index < 0)
                {
                    farPickups[--farCount] = null;
                    continue;
                }
                // ReserveNativeTeardownFrame protects later callers only.
                // Acquire admission before releasing a renderer or its record.
                const AarisMobileStreamingFrameGate.Work work = AarisMobileStreamingFrameGate.Work.LootRetirement;
                if (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, due: true)) return false;
                long startedAt = AarisMobileStreamingFrameGate.Timestamp();
                farPickups[--farCount] = null;
                RetireFarPickupAt(index, pickup, now, 0);
                AarisMobileStreamingFrameGate.RecordMeasuredWork(work, startedAt);
                // On paced frames leave n+1 for teardown and n+2 for a
                // newly freed slot to show loot in the player's current room.
                nextRetirementFrame = frame + (farCount == 0 || AarisMobileStreamingFrameGate.PaceOptionalWork ? 3 : 1);
                return true;
            }
            return false;
        }
#endif

        private void RetireFarPickupAt(int i, AarisWeaponPickup pickup, float now, int unloaded)
        {
            if (pickup.CandidateIndex >= 0) candidateVisuals[pickup.CandidateIndex] = null;
            else
            {
                var dropRecord = FindDrop(pickup.CandidateIndex);
                if (dropRecord != null) dropRecord.visible = null;
            }
            active.RemoveAt(i);
#if UNITY_ANDROID && !UNITY_EDITOR
            if (unloaded == 0)
                AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
#endif
            if (!TryRecycleFarVisual(pickup, now))
                Destroy(pickup.gameObject);
        }

        internal bool InPlayerRoom(int index, Vector3 position)
        {
            if (candidates == null || (uint)index >= (uint)candidates.Length) return false;
            string origin = candidates[index]?.origin;
            return origin != null && roomPlans.TryGetValue(origin, out var layout) &&
                layout.ContainsPlayer(index, position);
        }

        // A weapon just through a wall or directly overhead can be closer
        // than the one across this room. Prefer this room, then this floor.
        // Crossing a partition need not change the cached 64 m cells.
        private int PrioritizeRoom(Vector3 position, float now)
        {
            int best = -1;
            float nearest = 12f * 12f;
            int bestRank = -1;
            for (int j = 0; j < nearbyCandidateIndices.Count; ++j)
            {
                int index = nearbyCandidateIndices[j];
                var c = candidates[index];
                if (c.roomFloor is null || consumed[index] || now < nextCandidateProbeAt[index]) continue;
                float dx = c.x - position.x, dz = c.z - position.z, dy = c.y - position.y;
                float distance = dx * dx + dz * dz + dy * dy;
                if (distance >= ActivationMetres * ActivationMetres) continue;
                bool sameFloor = Mathf.Abs(dy) <= 1.8f;
                if (!sameFloor && bestRank >= 1) continue;
                bool here = sameFloor && InPlayerRoom(index, position);
                // Keep the primary first even when the previous ordering
                // promoted its bonus. A second weapon in this room beats
                // a closer gun behind a partition or on a different level.
                int rank = here ? (c.slot == AarisRoomLoot.EntryBonusSlot ? 2 : 3) :
                    (sameFloor ? 1 : 0);
                if (rank < bestRank || (!here && distance >= 12f * 12f) ||
                    (rank == bestRank && distance >= nearest)) continue;
                if (IsCurrentlyActive(index) || !c.roomFloor || !c.roomFloor.enabled) continue;
                best = j;
                if (rank == 3) break;
                nearest = distance;
                bestRank = rank;
            }
            if (best < 0) return -1;
            int selected = nearbyCandidateIndices[best];
            if (best != 0)
            {
                nearbyCandidateIndices.RemoveAt(best);
                nearbyCandidateIndices.Insert(0, selected);
            }
            return selected;
        }

        // Release at most one distant planned visual for a physically valid
        // room. Never displace a dropped gun, an inventory transaction or a
        // nearby model. The 12/24 m split prevents bouncing at the threshold.
        private int FindRoomReplacement(Vector3 position)
        {
            int victim = -1;
            float farthest = 24f * 24f;
            for (int j = 0; j < active.Count; ++j)
            {
                var pickup = active[j];
                if (pickup == null || pickup == manualPickup || !pickup.CanRetireForRoom) continue;
                float distance = (pickup.transform.position - position).sqrMagnitude;
                if (distance <= farthest) continue;
                farthest = distance;
                victim = j;
            }
            return victim;
        }

        private bool FreeRoomSlot(Vector3 position, float now)
        {
            int victim = FindRoomReplacement(position);
            if (victim < 0) return false;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                AarisMobileStreamingFrameGate.Work.GroundLoot, due: true)) return true;
#endif
            RetireFarPickupAt(victim, active[victim], now, 0);
            return true; // Build on a later frame, after the native teardown fence.
        }

        private bool StreamNearby(Vector3 playerPosition, float now)
        {
            // Reserve one of the existing 40 live-model slots for a reachable
            // starter when natural loot cannot be picked up at the landing
            // location. This prevents nearby streamed meshes starving the
            // fallback entirely on dense settlements.
            int streamLimit = MaximumActiveLoot -
                (!starterLootSettled && allowInitialAutoPickup && !inventory.HasAnyGun ? 1 : 0);
            CollectNearbyCandidateIndices(playerPosition);
            int priorityRoom = PrioritizeRoom(playerPosition, now);
            if (active.Count >= streamLimit && priorityRoom < 0) return false;
            float loadSquared = ActivationMetres * ActivationMetres;
            int buildAttempts = 0;
            int modelBuildBudget = MaximumBuildAttemptsPerFrame;
            // On the final glide a cold FBX, its finish and colliders can
            // consume the whole frame. Do not integrate a second model then.
            if (!HasLandingAuthority) modelBuildBudget = 1;
#if UNITY_ANDROID && !UNITY_EDITOR
            // Keep both build slots on healthy frames; when Android is already
            // CPU/GPU pressured, use at most one native model integration per
            // frame to avoid back-to-back render/rig initialization spikes.
            // Never use zero: existing drops, planned pickup visuals and the
            // reserved starter path must keep progressing after landing.
            // Match the actual display/target pacing (30/45/60/90 Hz),
            // not a hardcoded 45 FPS number. A healthy 30 FPS phone must
            // not be considered overloaded during every loot stream tick.
            // Global native-model admission remains the final one-per-frame
            // safety fence on constrained Android devices.
            if (budgetAndroidLootStreaming &&
                Time.smoothDeltaTime >
                    AarisMobileStreamingFrameGate.CurrentPacedFrameBudgetSeconds() * 1.08f)
                modelBuildBudget = 1;
#endif

            // Stream dropped guns first; they retain ammo and do not reroll.
            foreach (var record in dropped)
            {
                if (record.visible != null) continue;
                if (now < record.nextVisualAttemptAt) continue;
                float dist = (record.position - playerPosition).sqrMagnitude;
                if (dist > loadSquared) continue;
                if (active.Count >= streamLimit) break;
                if (buildAttempts >= modelBuildBudget) return true;
#if UNITY_ANDROID && !UNITY_EDITOR
                if (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.GroundLoot, due: true)) return true;
#endif
                buildAttempts++;
                string visualName = "Dropped " + record.state.Spec.displayName;
                AarisWeaponPickup pickup = TryReuseLootVisual(record.state,
                    record.id, record.position, record.rotation, visualName);
                if (pickup == null)
                {
#if UNITY_ANDROID && !UNITY_EDITOR
                    if (!AarisMobileStreamingFrameGate.CanContinueMeasuredWork(
                        AarisMobileStreamingFrameGate.Work.GroundLoot)) return true;
#endif
                    var root = new GameObject(visualName);
                    root.transform.SetParent(transform, false);
                    root.transform.SetPositionAndRotation(record.position, record.rotation);
                    pickup = root.AddComponent<AarisWeaponPickup>();
                    if (!InitializeStreamedPickup(pickup, record.state, record.id))
                    {
                        record.nextVisualAttemptAt = now + RetryDelaySeconds;
                        Destroy(root);
                        continue;
                    }
                }
                record.visible = pickup;
                active.Add(pickup);
            }

            int probes = 0;
            // At most 3 extra ground probes per streaming frame on any device,
            // even when all nearby candidates overlap new scenery.
            int alternateProbeBudget = 3;
            Terrain[] terrains = cachedTerrains;
            foreach (int i in nearbyCandidateIndices)
            {
                if (active.Count >= streamLimit && i != priorityRoom) return false;
                if (choices[i] == null || consumed[i] || now < nextCandidateProbeAt[i]) continue;
                var c = candidates[i];
                float dx = c.x - playerPosition.x, dz = c.z - playerPosition.z;
                if (dx * dx + dz * dz >= loadSquared) continue;
                if (IsCurrentlyActive(i)) continue;
                if (buildAttempts >= modelBuildBudget ||
                    probes == MaximumCandidateProbesPerFrame) return true;

                if (!AarisMobileStreamingFrameGate.CanProbePlacement(
                    AarisMobileStreamingFrameGate.Work.GroundLoot)) return true;
                probes++;
                if (terrains == null || terrains.Length == 0)
                {
                    terrains = Terrain.activeTerrains;
                    cachedTerrains = terrains;
                }
                if (!TryResolveNearCandidate(c, i, terrains,
                    ref alternateProbeBudget, out Vector3 spot, out Vector3 normal))
                {
                    // A local room can still be waiting for its collider or
                    // another actor to step away. Keep the exact floor point.
                    nextCandidateProbeAt[i] = now + (c.roomFloor != null ? .65f : RetryDelaySeconds);
                    continue;
                }
                // Skip a resolved floor that RefreshPickups would immediately
                // unload again, including tall cliffs and low-altitude fly-bys.
                if ((spot - playerPosition).sqrMagnitude > ReleaseMetres * ReleaseMetres)
                {
                    nextCandidateProbeAt[i] = now + 0.33f;
                    continue;
                }
                if (active.Count >= streamLimit && i == priorityRoom && buildAttempts == 0)
                    return FreeRoomSlot(playerPosition, now);
                if (active.Count >= streamLimit) return false;
#if UNITY_ANDROID && !UNITY_EDITOR
                // Preserve planned pickup and starter state if admission
                // is deferred to a later render frame.
                if (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.GroundLoot, due: true)) return true;
#endif
                buildAttempts++;
                var state = new AarisWeaponState(choices[i],
                    matchSeed ^ (uint)(i + 1));
                string visualName = "Loot " + choices[i].displayName + " #" + i;
                // Use a stable heading so unloading/reloading a cell never moves its loot.
                float heading = ((matchSeed ^ unchecked((uint)i * 2654435761u)) & 1023u) *
                    (360f / 1024f);
                Quaternion rotation = Quaternion.FromToRotation(Vector3.up, normal) *
                    Quaternion.Euler(0f, heading, 0f);
                AarisWeaponPickup pickup = TryReuseLootVisual(state, i, spot,
                    rotation, visualName);
                if (pickup == null)
                {
#if UNITY_ANDROID && !UNITY_EDITOR
                    if (!AarisMobileStreamingFrameGate.CanContinueMeasuredWork(
                        AarisMobileStreamingFrameGate.Work.GroundLoot)) return true;
#endif
                    var root = new GameObject(visualName);
                    root.transform.SetParent(transform, false);
                    root.transform.SetPositionAndRotation(spot, rotation);
                    pickup = root.AddComponent<AarisWeaponPickup>();
                    if (!InitializeStreamedPickup(pickup, state, i))
                    {
                        nextCandidateProbeAt[i] = now + RetryDelaySeconds;
                        Destroy(root);
                        continue;
                    }
                }
                active.Add(pickup);
                candidateVisuals[i] = pickup;
                if (Debug.isDebugBuild)
                    Debug.Log("AARIS_LOOT_PLACED " + choices[i].id +
                        " kind=" + c.kind + " origin=" + c.origin +
                        " index=" + i + " pos=" + spot.ToString("F2"));
            }

            // Leave a starter fallback for a frame with a construction slot.
            return buildAttempts >= modelBuildBudget;
        }

        private static bool InitializeStreamedPickup(AarisWeaponPickup pickup, AarisWeaponState state, int index)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            long started = AarisMobileStreamingFrameGate.Timestamp();
#endif
            bool initialized = pickup.Initialize(state, index);
#if UNITY_ANDROID && !UNITY_EDITOR
            AarisMobileStreamingFrameGate.RecordMeasuredWork(AarisMobileStreamingFrameGate.Work.GroundLoot, started);
#endif
            return initialized;
        }

        private void EnsureStarterLoot(Vector3 playerPosition)
        {
            if (starterLootSettled || !allowInitialAutoPickup)
                return;
            // Fist mode hides the hand weapon but leaves owned guns in the
            // inventory. Never create an emergency third gun for a fist user.
            if (inventory.HasAnyGun)
            {
                starterLootSettled = true;
                return;
            }
            if (player.TryGetComponent(out AarisOfflineDrop flight) && flight.isActiveAndEnabled && !flight.HasLanded) return;
            // Unity's isGrounded reports the previous capsule Move and can
            // briefly go false on a bridge seam or the first landing frame.
            // The real floor ray, obstruction capsule and pickup line-of-sight
            // checks in TryFindDropSpot provide the ground truth here.
            if (!player.TryGetComponent(out CharacterController controller) || !controller.enabled) return;
            if (starterUnarmedSince < 0f)
            {
                starterUnarmedSince = Time.unscaledTime;
                // Allow one normal stream window before constructing a fallback.
                return;
            }

            // A visible gun within range is not the same as an equipped gun.
            // If the character moves away before the next 330ms pickup poll,
            // marking the starter settled here can permanently strand them
            // unarmed. Complete the existing atomic pickup transaction now.
            // Use an index loop because TryTake removes a successful pickup.
            for (int i = 0; i < active.Count; i++)
            {
                var pickup = active[i];
                if (pickup == null ||
                    (pickup.CandidateIndex < 0 && pickup.CandidateIndex != starterLootId) ||
                    (pickup.transform.position - playerPosition).sqrMagnitude > PickupDistance * PickupDistance ||
                    !CanReachPickup(pickup))
                    continue;
                if (TryTake(pickup))
                {
                    starterLootSettled = true;
                    return;
                }
            }

            // A saturated 40-model pool must not prevent the emergency
            // inventory fallback after a real on-foot landing. Never spawn
            // a 41st mesh; retry the existing validated inventory route.
            if (active.Count >= MaximumActiveLoot)
            {
                TryLastResortStarterEquip();
                return;
            }

            // One fallback per match. Use the existing safe floor and pickup path.
            if (!TryFindDropSpot(out Vector3 point, out Quaternion rotation, requireReachable: true))
            {
                TryLastResortStarterEquip();
                return;
            }
            var spec = AarisWeaponCatalog.Select(ref rng, false);
            if (spec == null) return;
            var state = new AarisWeaponState(spec, matchSeed ^ 0x4F67A2C1u);
            var starter = ReserveDrop(state, point, rotation, protectOwner: false,
                deferVisual: false, immediateTransfer: true);
            if (starter == null)
            {
                TryLastResortStarterEquip();
                return;
            }
            starterLootId = starter.id;
            // The backup must really reach the inventory before this one-shot
            // fallback is exhausted. At sprint speed the player can leave the
            // 2.15 m radius before the next 330 ms streaming/pickup poll.
            // This one-time landing pickup uses the same reserve/commit path
            // as authored guns, never a separate weapon controller.
            if (starter.visible != null && TryTake(starter.visible))
            {
                starterLootSettled = true;
            }
            else
            {
                // Roll back the failed floor object and retry later. Never
                // permanently consume the fallback or leak duplicate guns.
                UndoDrop(starter);
                starterLootId = 0;
                TryLastResortStarterEquip();
            }
        }

        // A valid touchdown must not strand a player unarmed forever when
        // streamed/disabled floor colliders make every safe drop position fail.
        // Retry normal visible loot for three seconds first; this emergency
        // path uses the SAME inventory/FBX validation and runs once per match.
        // It does not create fake world loot or touch terrain/render settings.
        private void TryLastResortStarterEquip()
        {
            if (starterLootSettled || inventory == null || inventory.HasAnyGun ||
                starterUnarmedSince < 0f ||
                Time.unscaledTime - starterUnarmedSince < 3f) return;
            var spec = AarisWeaponCatalog.Select(ref rng, false);
            if (spec == null) return;
            var state = new AarisWeaponState(spec, matchSeed ^ 0xC2A2EF11u);
            if (!inventory.TryPickup(state, out AarisWeaponState previous)) return;
            // No floor object goes through CommitPickup here. Give the model
            // fit and first hand pose the same frame as a regular pickup,
            // without reserving every retry when installation fails.
            playerPickupFrame = Time.frameCount;
            AarisMobileStreamingFrameGate.ProtectInteraction(
                AarisMobileStreamingFrameGate.FrameActivity.Loot, tailFrames: 0);
            starterLootSettled = true;
            Debug.LogWarning("Aaris: emergency starter equipped after no reachable ground pickup; check local floor collider streaming.");
        }

        private bool IsCurrentlyActive(int candidateIndex)
        {
            return candidateVisuals[candidateIndex] != null;
        }
    }
}
