using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview
{
    /// <summary>
    /// One match-wide, distance-streamed death-crate store. All 100 defeated
    /// rivals retain their actual loot without 100 active render hierarchies.
    /// A single 0.25s scan manages interaction and at most 16 pooled visuals.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class AarisDeathCrateWorld : MonoBehaviour
    {
        internal const float PickupRadius = 2.55f;
        private const float VisualRadius = 95f;
        private const int MaxVisuals = 16;
        private const int RecordCapacity = 102; // 100 rivals plus two scheduled supplies.
        private sealed class Drop
        {
            internal Vector3 position;
            internal int creationOrder;
            // Store the immutable weapon payload inline until PICK transfers
            // ownership. Constructing AarisWeaponState here allocated per kill.
            internal AarisWeaponSpec gun;
            internal int magazine;
            internal uint spreadSeed;
            internal int looseAmmo, medkits, supplyId;
            internal bool supplyHelmet, supplyVest, externalVisual;
            internal GameObject visual;
            internal Transform beamPose;
            internal float beamHeight;
            internal bool beamFull;
            internal bool pendingGroundSnap, insidePickupRadius;
            // Depleted bots leave an honest, briefly visible empty marker.
            internal float markerUntil;
            // One PICK interaction can bypass an uncollectable closer crate
            // without allocating temporary candidate collections.
            internal int lastPickupProbe;
            internal bool HasContent => gun != null || medkits > 0 || supplyHelmet || supplyVest;
        }

        private static AarisDeathCrateWorld instance;
        private static Material beamMaterial;
        private static Mesh beamMesh;
        private readonly List<Drop> drops = new List<Drop>(RecordCapacity);
        private readonly Stack<Drop> unusedDrops = new Stack<Drop>(RecordCapacity);
        private readonly Stack<GameObject> unusedVisuals = new Stack<GameObject>(MaxVisuals);
        private Transform player;
        private Drop latestSupply;
        private int nextSupplyId;
        // The authoritative capsule changes height during standing, crouch
        // and prone transitions. Cache the component, not its old height.
        private CharacterController playerCapsule;
        // Reuse the player's authored collider-streaming index. It already
        // contains solid buildings whose PhysX colliders were unloaded.
        private AarisThirdPersonPlayer playerMotor;
        private float nextPoll;
        private Drop cachedPickupNear;
        private readonly List<Drop> nearbyPickups = new List<Drop>(RecordCapacity);
        private Vector3 lastApproachPoint;
        private float approachSlackSquared;
        private int pickupProbeSerial;
        // A death can arrive with all shells busy and 100 logical drops.
        // Keep only the shell owners here, in the same order as drops so
        // distance ties and transparent beam submission stay deterministic.
        private readonly Drop[] visualOwners = new Drop[MaxVisuals];
        private int liveVisuals, nextCreationOrder;
        private bool prewarmStarted;
        private int prewarmedVisuals;
        private AarisLootBeaconBatch crateBeams;
        private bool beamsDirty;
        private int initialVisuals = MaxVisuals;
        internal bool Prewarmed => prewarmedVisuals >= initialVisuals;
        internal int PoolExhaustions { get; private set; }
        internal int GroundQuerySaturations { get; private set; }
        private readonly RaycastHit[] pickupHits = new RaycastHit[256];
        // Death-time only: retain the probe buffer across all 100 bot deaths.
        // Never let a live rival capsule or moving vehicle become crate floor.
        private readonly RaycastHit[] spawnGroundHits = new RaycastHit[256];

        private void Awake()
        {
            instance = this;
            // One logical record per rival; no Drop allocation on normal deaths.
            for (int i = 0; i < RecordCapacity; i++) unusedDrops.Push(new Drop());
        }

        private void RecycleDrop(Drop drop)
        {
            Release(drop);
            nearbyPickups.Remove(drop);
            if (ReferenceEquals(cachedPickupNear, drop)) cachedPickupNear = null;
            if (ReferenceEquals(latestSupply, drop)) latestSupply = null;
            drop.supplyId = 0;
            drop.supplyHelmet = drop.supplyVest = drop.externalVisual = false;
            drop.gun = null;
            drop.magazine = 0;
            drop.spreadSeed = 0u;
            drop.looseAmmo = drop.medkits = drop.lastPickupProbe = 0;
            drop.pendingGroundSnap = drop.insidePickupRadius = false;
            drop.markerUntil = 0f;
            drop.position = Vector3.zero;
            if (unusedDrops.Count < RecordCapacity) unusedDrops.Push(drop);
        }
        internal void Bind(Transform target)
        {
            nearbyPickups.Clear();
            cachedPickupNear = null;
            player = target;
            playerCapsule = target != null
                ? target.GetComponent<CharacterController>() : null;
            playerMotor = target != null
                ? target.GetComponent<AarisThirdPersonPlayer>() : null;
            nextPoll = 0f;
            if (!prewarmStarted && target != null)
            {
                prewarmStarted = true;
                // The existing nearest-crate recycling works at any nonzero
                // capacity. Finish the remaining shells in admitted slices.
                initialVisuals = AarisMobileStreamingFrameGate.IsConstrainedDevice() ? 4 : MaxVisuals;
                StartCoroutine(PrewarmVisuals());
            }
        }

        // The director waits for Prewarmed before starting the ground match.
        // One shell per frame spreads native renderer preparation
        // across the existing drop/loading window, never a lethal hit frame.
        private IEnumerator PrewarmVisuals()
        {
            while (!AarisSupplyGeometry.PrepareCrate()) yield return null;
            while (prewarmedVisuals < MaxVisuals)
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                // Loading still shares a rendered frame with terrain, rigs
                // and other streamers. One local shell per frame alone did
                // not prevent those native integrations from stacking up.
                while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                    AarisMobileStreamingFrameGate.Work.VisualIn, !Prewarmed)) yield return null;
                long startedAt = AarisMobileStreamingFrameGate.Timestamp();
#endif
                if (prewarmedVisuals == 0) crateBeams = AarisLootBeaconBatch.Install(gameObject);
                GameObject visual = CreateVisual();
                visual.SetActive(false);
                unusedVisuals.Push(visual);
                prewarmedVisuals++;
#if UNITY_ANDROID && !UNITY_EDITOR
                AarisMobileStreamingFrameGate.RecordMeasuredWork(
                    AarisMobileStreamingFrameGate.Work.VisualIn, startedAt);
#endif
                yield return null;
            }
        }

        internal void Spawn(Vector3 position, AarisWeaponSpec gun,
            int magazine, int reserve, int medkits, uint seed)
        {
            CreateDrop(position, gun, magazine, reserve, medkits, seed, false);
        }

        private Drop CreateDrop(Vector3 position, AarisWeaponSpec gun,
            int magazine, int reserve, int medkits, uint seed, bool externalVisual)
        {
            // Every real match has at most 100 rivals plus two supply events.
            // A corrupt/repeated producer cannot grow the pool in combat or
            // evict existing authoritative loot. QA checks this diagnostic.
            if (unusedDrops.Count == 0) { PoolExhaustions++; return null; }
            bool hasGun = gun != null && gun.Valid;
            bool emptyMarker = !hasGun && medkits <= 0;
            bool deferGroundSnap = player != null &&
                (position - player.position).sqrMagnitude >
                    (VisualRadius + 20f) * (VisualRadius + 20f);
            if (!deferGroundSnap)
                position = SnapToStationaryGround(position);
            Drop record = unusedDrops.Pop();
            record.position = position;
            record.externalVisual = externalVisual;
            record.pendingGroundSnap = deferGroundSnap && !externalVisual;
            record.gun = hasGun ? gun : null;
            record.magazine = hasGun ? Mathf.Clamp(magazine, 0, gun.magazineSize) : 0;
            record.spreadSeed = seed;
            record.looseAmmo = hasGun ? Mathf.Max(0, reserve) : 0;
            record.medkits = Mathf.Max(0, medkits);
            record.markerUntil = emptyMarker ? Time.time + 18f : 0f;
            record.creationOrder = nextCreationOrder++;
            drops.Add(record);
            AarisMobileStreamingFrameGate.MarkActivity(AarisMobileStreamingFrameGate.FrameActivity.Loot);
            // Show an already-built shell on the same accepted death. Keep all
            // logical loot even when the bounded visual pool is saturated.
            if (!externalVisual && !deferGroundSnap && player != null &&
                (position - player.position).sqrMagnitude <= VisualRadius * VisualRadius)
                AdmitVisual(record);
            // Remote deaths cannot change the local PICK hint or shell set.
            // Waking the scan here also pushes the next due poll back by
            // up to 250 ms when the player is approaching existing loot.
            if (!deferGroundSnap) nextPoll = 0f;
            return record;
        }

        // The supply event owns one far-visible crate and smoke renderer. The
        // same authoritative loot store services PICK and actual rival arrival.
        internal int SpawnSupply(Vector3 position, AarisWeaponSpec gun, uint seed)
        {
            if (gun == null || !gun.Valid) return 0;
            // The event has already placed its validated crate. Never activate
            // a second pooled shell just to release it on the landing frame.
            Drop supply = CreateDrop(position, gun, gun.magazineSize, Mathf.Max(gun.reserveAmmo,
                gun.magazineSize * 4), 3, seed, true);
            if (supply == null) return 0;
            supply.supplyId = ++nextSupplyId;
            supply.supplyHelmet = supply.supplyVest = true;
            latestSupply = supply;
            return supply.supplyId;
        }

        private Drop FindSupply(int id)
        {
            if (id == 0) return null;
            if (latestSupply != null && latestSupply.supplyId == id) return latestSupply;
            for (int i = 0; i < drops.Count; i++)
                if (drops[i].supplyId == id) return drops[i];
            return null;
        }

        internal bool HasSupply(int id)
        {
            Drop supply = FindSupply(id);
            return supply != null && supply.HasContent;
        }

        internal void ReleaseSupplyVisual(int id)
        {
            Drop supply = FindSupply(id);
            if (supply == null) return;
            supply.externalVisual = false;
            nextPoll = 0f;
        }

        internal void RemoveSupply(int id)
        {
            Drop supply = FindSupply(id);
            if (supply == null) return;
            drops.Remove(supply);
            RecycleDrop(supply);
            cachedPickupNear = null;
            nextPoll = 0f;
        }

        internal bool TryTakeSupplyForRival(int id, Transform rival,
            out AarisWeaponState gun, out int medkits, out bool helmet, out bool vest)
        {
            gun = null; medkits = 0; helmet = vest = false;
            if (rival == null || Time.timeScale <= 0f ||
                !rival.TryGetComponent(out AarisOfflineHealth health) || health.IsDead) return false;
            Drop supply = FindSupply(id);
            if (supply == null || !supply.HasContent ||
                (supply.position - rival.position).sqrMagnitude > PickupRadius * PickupRadius ||
                !ReachableForActor(rival.position, supply.position, rival)) return false;
            if (supply.gun != null)
                gun = new AarisWeaponState(supply.gun, supply.magazine,
                    supply.looseAmmo, 0f, 0f, false, supply.spreadSeed);
            medkits = supply.medkits;
            helmet = supply.supplyHelmet;
            vest = supply.supplyVest;
            drops.Remove(supply);
            RecycleDrop(supply);
            cachedPickupNear = null;
            nextPoll = 0f;
            return true;
        }

        private Vector3 SnapToStationaryGround(Vector3 position)
        {
            // Ignore moving actors and use highest stationary support.
            Vector3 probe = position + Vector3.up * 1.85f;
            int groundCount = Physics.RaycastNonAlloc(new Ray(probe, Vector3.down),
                spawnGroundHits, 5.5f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            // With a saturated unordered query, the actor's already-grounded
            // foot position is safer than selecting an incomplete higher floor.
            if (groundCount >= spawnGroundHits.Length)
            { GroundQuerySaturations++; return position; }
            RaycastHit[] supportHits = spawnGroundHits;
            float bestSupportY = float.NegativeInfinity;
            for (int i = 0; i < groundCount; i++)
            {
                RaycastHit hit = supportHits[i];
                // Reject losing geometry before walking the support hierarchy.
                // A moving actor must never raise the accepted floor.
                if (hit.normal.y <= 0.45f ||
                    hit.point.y > position.y + 0.35f ||
                    hit.point.y <= bestSupportY)
                    continue;
                Collider surface = hit.collider;
                if (surface == null ||
                    surface.attachedRigidbody != null ||
                    HasActorCapsule(surface.transform))
                    continue;
                bestSupportY = hit.point.y;
            }
            if (bestSupportY > float.NegativeInfinity)
                position.y = bestSupportY;
            return position;
        }

        private static bool HasActorCapsule(Transform node)
        {
            // Unlike a failed GetComponent lookup in the Editor, the Try path
            // does not manufacture a missing-component diagnostic object.
            // Child colliders still inherit their actor's moving-body status.
            for (; node != null; node = node.parent)
                if (node.TryGetComponent<CharacterController>(out _)) return true;
            return false;
        }

        internal static bool HasPickupNear(Transform seeker)
        {
            if (instance == null || seeker == null || instance.player != seeker) return false;
            Drop current = instance.cachedPickupNear;
            var approaches = instance.nearbyPickups;
            if (current == null && approaches.Count == 0) return false;
            Vector3 point = seeker.position;
            const float reachSquared = PickupRadius * PickupRadius;
            if (current != null)
            {
                if ((current.position - point).sqrMagnitude < reachSquared) return true;
                // A fast move can select an alternate beyond the old watch band.
                if (!approaches.Contains(current)) approaches.Add(current);
            }
            else if (approaches.Count > 1 &&
                (point - instance.lastApproachPoint).sqrMagnitude <= instance.approachSlackSquared)
                return false;

            // The motor can cross more than one edge between world polls.
            // Keep both sides of each edge. Two crates can start inside,
            // leave together, then be approached in the opposite order.
            bool entered = false;
            float nearestOutside = 4f * reachSquared, farthestInside = 0f;
            for (int i = 0; i < approaches.Count; ++i)
            {
                Drop drop = approaches[i];
                float squared = (drop.position - point).sqrMagnitude;
                bool inside = squared < reachSquared;
                if (inside != drop.insidePickupRadius)
                {
                    drop.insidePickupRadius = inside;
                    entered |= inside;
                }
                if (inside)
                {
                    if (squared > farthestInside) farthestInside = squared;
                }
                else if (squared < nearestOutside) nearestOutside = squared;
            }
            if (approaches.Count > 1)
            {
                // Neither entry nor exit is possible before travelling the
                // smallest gap. Round down by 1 mm for float error.
                float gap = Mathf.Sqrt(nearestOutside) - PickupRadius;
                if (farthestInside > 0f)
                    gap = Mathf.Min(gap, PickupRadius - Mathf.Sqrt(farthestInside));
                gap = Mathf.Max(0f, gap - .001f);
                instance.lastApproachPoint = point;
                instance.approachSlackSquared = gap * gap;
            }
            if (!entered && current == null) return false;
            // Preserve distance order, inventory eligibility and cover checks
            // in the authoritative selector. An exit can uncover other loot.
            instance.cachedPickupNear = !entered && instance.drops.Count == 1 ? null :
                instance.Nearest(point, PickupRadius, true, 0, true);
            return instance.cachedPickupNear != null;
        }

        internal static bool TryGetNearbyHint(Transform seeker,
            out string weapon, out float distance, out bool canPick)
        {
            weapon = null;
            distance = 0f;
            canPick = false;
            if (instance == null || instance.player != seeker) return false;
            // Use the same reachable target as the PICK button. Proximity
            // labels for farther crates must not promise an instant pickup.
            Drop inReach = instance.cachedPickupNear != null
                ? instance.Nearest(seeker.position, PickupRadius, true, 0, true) : null;
            Drop drop = inReach ?? instance.Nearest(seeker.position, 48f, false);
            if (drop == null) return false;
            canPick = inReach != null;
            weapon = drop.gun != null ? drop.gun.displayName :
                drop.supplyHelmet || drop.supplyVest ? "LEVEL 3 ARMOR" : "MEDKIT";
            // Label the resource the button can ACTUALLY receive: a full
            // inventory without a floor-exchange world may take ammo or meds,
            // but cannot swap its gun through the crate.
            if (inReach != null && drop.gun != null &&
                seeker.TryGetComponent(out AarisWeaponInventory inventory) &&
                !inventory.CanPickupDeathCrateGun)
            {
                bool canReceiveArmor = seeker.TryGetComponent(out AarisOfflineHealth armorHealth) &&
                    ((drop.supplyHelmet && armorHealth.CanEquipSupplyHelmet) ||
                     (drop.supplyVest && armorHealth.CanEquipSupplyVest));
                weapon = drop.looseAmmo > 0 &&
                    inventory.CanReceiveDeathCrateAmmo(drop.gun)
                    ? drop.gun.AmmoHintLabel :
                    canReceiveArmor ? "LEVEL 3 ARMOR" : "MEDKIT";
            }
            distance = Vector3.Distance(seeker.position, drop.position);
            return true;
        }

        internal static bool TryLootNearest(Transform seeker, AarisWeaponInventory inventory)
        {
            if (instance == null || instance.player != seeker || inventory == null ||
                Time.timeScale <= 0f) return false;
            // A nearer medkit-only crate can be uncollectable when supplies
            // are full (or medical UI is absent). Do not let it permanently
            // block a reachable gun/medkit in the same pickup radius.
            int probe = ++instance.pickupProbeSerial;
            if (probe <= 0)
            {
                // Handle unlikely integer rollover without stale exclusions.
                probe = instance.pickupProbeSerial = 1;
                for (int i = 0; i < instance.drops.Count; i++)
                    instance.drops[i].lastPickupProbe = 0;
            }
            int attempts = instance.drops.Count;
            for (int i = 0; i < attempts; i++)
            {
                Drop drop = instance.Nearest(seeker.position, PickupRadius,
                    true, probe, true);
                if (drop == null) break;
                drop.lastPickupProbe = probe;

                bool taken = false;
                // A full two-slot inventory needs a reserved, reachable floor
                // record for the outgoing hand gun BEFORE changing ownership.
                // The inventory routes that case through its normal loot world.
                if (drop.gun != null && inventory.CanPickupDeathCrateGun)
                {
                    AarisWeaponState transfer = new AarisWeaponState(drop.gun,
                        drop.magazine, drop.looseAmmo, 0f, 0f, false,
                        drop.spreadSeed);
                    if (inventory.TryPickupDeathCrateGun(transfer))
                    {
                        drop.gun = null;
                        drop.looseAmmo = 0;
                        taken = true;
                    }
                }
                // If both gun slots are full, loose ammo can still be collected.
                // Unused rounds remain in the crate until there is reserve space.
                if (drop.gun != null && drop.looseAmmo > 0)
                {
                    int added = inventory.AddDeathCrateAmmo(drop.gun,
                        drop.looseAmmo);
                    drop.looseAmmo -= added;
                    taken |= added > 0;
                }
                if (drop.medkits > 0 &&
                    seeker.TryGetComponent(out AarisOfflineTacticalHUD medical))
                {
                    int added = medical.AddDeathCrateMedkits(drop.medkits);
                    drop.medkits -= added;
                    taken |= added > 0;
                }
                if ((drop.supplyHelmet || drop.supplyVest) &&
                    seeker.TryGetComponent(out AarisOfflineHealth armorHealth))
                {
                    if (drop.supplyHelmet && armorHealth.TryEquipSupplyHelmet())
                    { drop.supplyHelmet = false; taken = true; }
                    if (drop.supplyVest && armorHealth.TryEquipSupplyVest())
                    { drop.supplyVest = false; taken = true; }
                }
                if (!drop.HasContent)
                {
                    instance.drops.Remove(drop);
                    instance.RecycleDrop(drop);
                }
                if (taken)
                {
                    // The HUD's reachability cache must not advertise consumed
                    // loot before the next quarter-second world poll.
                    instance.cachedPickupNear = null;
                    instance.nextPoll = 0f;
                    return true;
                }
            }
            return false;
        }

        // Check line of sight only for crates within pickup reach. A nearby
        // box across a solid building wall must not be looted through it.
        // Preserve the two-argument player contract used by native pickup QA.
        // A distinct actor helper also avoids ambiguous reflection overloads.
        private bool Reachable(Vector3 from, Vector3 to) => ReachableForActor(from, to, null);

        private bool ReachableForActor(Vector3 from, Vector3 to, Transform seeker)
        {
            Transform actor = seeker != null ? seeker : player;
            // A standing-height eye ray previously cleared low cover even
            // while the player was physically prone behind it. Use the LIVE
            // CharacterController dimensions (also during stance transitions).
            // Never cache its height across a crouch/prone resize.
            if (playerCapsule == null && player != null)
                player.TryGetComponent(out playerCapsule);
            CharacterController actorCapsule = playerCapsule;
            if (seeker != null) seeker.TryGetComponent(out actorCapsule);
            float rayLift = 1.02f;
            if (actorCapsule != null)
            {
                float footOffset = actorCapsule.center.y - actorCapsule.height * .5f;
                rayLift = Mathf.Clamp(footOffset + actorCapsule.height * .65f, .33f, 1.02f);
            }
            Vector3 origin = from + Vector3.up * rayLift;
            Vector3 delta = to + Vector3.up * .32f - origin;
            float distance = delta.magnitude;
            if (distance < .001f) return true;
            Ray pickupRay = new Ray(origin, delta / distance);
            int count = Physics.RaycastNonAlloc(pickupRay, pickupHits,
                distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            // Fail closed rather than allocating RaycastAll or allowing PICK
            // through a wall omitted by a saturated unordered result.
            if (count >= pickupHits.Length) return false;
            RaycastHit[] hits = pickupHits;
            // At prone/stance transitions the pickup ray may begin above the
            // capsule and cross it. Own bodies and held-gun attachments must
            // not be mistaken for a wall between the player and the crate.
            for (int i = 0; i < count; i++)
            {
                Collider hit = hits[i].collider;
                if (hit == null || (actor != null &&
                    hit.transform.IsChildOf(actor))) continue;
                return false;
            }
            // A streamed-out wall has no native ray hit. Consult the existing
            // indexed authored boxes/meshes without re-enabling PhysX; the
            // short-reach probe preserves the LIVE stance-dependent ray.
            AarisNearbyColliders cover = playerMotor != null
                ? playerMotor.CombatCover : null;
            return cover == null ||
                !cover.TryGetInactiveCoverHit(pickupRay, distance, out _);
        }

        // One stack entry per pooled record at most. Never retain Drop references
        // across a pickup, recycle or Play Again. Equal distances keep list order.
        private struct PickupCandidate
        {
            internal float distanceSquared;
            internal int index;

            internal bool Before(PickupCandidate other) =>
                distanceSquared < other.distanceSquared ||
                (distanceSquared == other.distanceSquared && index < other.index);
        }

        private static void SiftPickupDown(System.Span<PickupCandidate> heap, int root)
        {
            PickupCandidate item = heap[root];
            for (int child = root * 2 + 1; child < heap.Length; child = root * 2 + 1)
            {
                if (child + 1 < heap.Length && heap[child + 1].Before(heap[child])) child++;
                if (!heap[child].Before(item)) break;
                heap[root] = heap[child];
                root = child;
            }
            heap[root] = item;
        }

        private Drop Nearest(Vector3 point, float radius, bool mustReach,
            int excludeProbe = 0, bool actionableOnly = false)
        {
            if (drops.Count == 0) return null;
            // Once per lookup, not once per candidate; avoid a false PICK
            // prompt for medkit-only crates when no medkit can be stored.
            bool canTakeMedkits = !actionableOnly ||
                (player != null &&
                 player.TryGetComponent(out AarisOfflineTacticalHUD medical) &&
                 medical.CanReceiveDeathCrateMedkits);
            AarisWeaponInventory inventory = null;
            if (actionableOnly && player != null)
                player.TryGetComponent(out inventory);
            bool canTakeGun = inventory != null &&
                inventory.CanPickupDeathCrateGun;
            AarisOfflineHealth armorHealth = null;
            if (actionableOnly && player != null) player.TryGetComponent(out armorHealth);
            bool proximityOnly = !mustReach && !actionableOnly;
            System.Span<PickupCandidate> candidates = stackalloc PickupCandidate[proximityOnly ? 0 : drops.Count];
            int count = 0;
            float best = radius * radius;
            Drop selected = null;
            for (int i = 0; i < drops.Count; i++)
            {
                Drop drop = drops[i];
                if (drop.pendingGroundSnap ||
                    !drop.HasContent || (excludeProbe != 0 &&
                    drop.lastPickupProbe == excludeProbe) ||
                    Mathf.Abs(drop.position.y - point.y) > 3f)
                    continue;
                float d2 = (drop.position - point).sqrMagnitude;
                if (d2 >= best) continue;
                if (proximityOnly)
                {
                    best = d2;
                    selected = drop;
                    continue;
                }
                candidates[count++] = new PickupCandidate { distanceSquared = d2, index = i };
            }
            // The distance-only hint needs no physics. For PICK, heapify once
            // and stop at the first reachable crate. A nearer blocked crate
            // must not hide another, even at exactly the same distance.
            if (proximityOnly) return selected;
            var heap = candidates.Slice(0, count);
            for (int i = count / 2 - 1; i >= 0; i--) SiftPickupDown(heap, i);
            for (int remaining = count; remaining > 0; remaining--)
            {
                if (remaining < count)
                {
                    // Only repair the heap after a rejected candidate.
                    heap[0] = heap[remaining];
                    SiftPickupDown(heap.Slice(0, remaining), 0);
                }
                Drop drop = drops[heap[0].index];
                if (actionableOnly)
                {
                    bool takeGun = drop.gun != null && canTakeGun;
                    bool takeAmmo = drop.gun != null && drop.looseAmmo > 0 &&
                        !takeGun && inventory != null &&
                        inventory.CanReceiveDeathCrateAmmo(drop.gun);
                    bool takeMedkits = drop.medkits > 0 && canTakeMedkits;
                    bool takeArmor = armorHealth != null &&
                        ((drop.supplyHelmet && armorHealth.CanEquipSupplyHelmet) ||
                         (drop.supplyVest && armorHealth.CanEquipSupplyVest));
                    if (!takeGun && !takeAmmo && !takeMedkits && !takeArmor) continue;
                }
                if (mustReach && !Reachable(point, drop.position)) continue;
                return drop;
            }
            return null;
        }

        // A full 4.1 m beam on a nearby kill crossed the centre of the
        // scope. Keep a small glow above the crate inside 10 m and bring
        // back the distant marker by 30 m. Use the same height on the first
        // pooled frame and subsequent polls, including for empty markers.
        private static float LootBeamHeight(float distanceSquared, bool hasContent)
        {
            float t = Mathf.InverseLerp(10f * 10f, 30f * 30f, distanceSquared);
            return Mathf.Lerp(.06f, 1f, t) * (hasContent ? 1f : .48f);
        }

        private void Update()
        {
            if (player == null || Time.timeScale <= 0f) return;
            if (Time.time < nextPoll) return;
            nextPoll = Time.time + 0.25f;
            Vector3 here = player.position;
            // At most two formerly-distant floor probes per 250ms scan.
            int groundSnapBudget = 2;
            // Keep the closest two during the existing scan. Otherwise an
            // entire distant fight can block loot at the driver's feet.
            int firstPending = -1, secondPending = -1;
            float firstDistance = (VisualRadius + 20f) * (VisualRadius + 20f);
            float secondDistance = firstDistance;
            bool contentWithinReach = false;
            // Any nearby approach can cross first, regardless of the
            // player's direction. Build the short list during this scan.
            nearbyPickups.Clear();
            lastApproachPoint = here;
            approachSlackSquared = 0f;
            void ConsiderPickup(Drop candidate, float squared)
            {
                if (squared >= 4f * PickupRadius * PickupRadius || !candidate.HasContent) return;
                candidate.insidePickupRadius = squared < PickupRadius * PickupRadius;
                contentWithinReach |= candidate.insidePickupRadius;
                nearbyPickups.Add(candidate);
            }
            int bestIndex = -1;
            float bestDistance = VisualRadius * VisualRadius;
            float furthestVisualDistance = -1f;
            Drop furthestVisible = null;
            for (int i = 0; i < drops.Count; i++)
            {
                Drop drop = drops[i];
                bool showMarker = drop.HasContent || Time.time < drop.markerUntil;
                if (!showMarker)
                {
                    drops.RemoveAt(i--);
                    RecycleDrop(drop);
                    continue;
                }
                float distance = (drop.position - here).sqrMagnitude;
                if (drop.pendingGroundSnap && distance < secondDistance)
                {
                    if (distance < firstDistance)
                    {
                        secondPending = firstPending;
                        secondDistance = firstDistance;
                        firstPending = i;
                        firstDistance = distance;
                    }
                    else
                    {
                        secondPending = i;
                        secondDistance = distance;
                    }
                }
                // Until floor admission finishes, never draw or let the
                // player take a crate at stale vertical coordinates.
                if (drop.pendingGroundSnap) continue;
                ConsiderPickup(drop, distance);
                // The scheduled event already owns this exact physical crate.
                // Never overlap it with a second pooled death-crate renderer.
                if (drop.externalVisual) continue;
                if (drop.visual != null)
                {
                    if (crateBeams != null)
                    {
                        float height = LootBeamHeight(distance, drop.HasContent);
                        if (height != drop.beamHeight || drop.HasContent != drop.beamFull)
                        {
                            drop.beamHeight = height;
                            drop.beamFull = drop.HasContent;
                            beamsDirty = true;
                        }
                    }
                    else if (drop.beamPose != null)
                    {
                        float pulse = drop.HasContent
                            ? 1f + .06f * Mathf.Sin(Time.time * 2.8f) : .48f;
                        drop.beamPose.localScale = new Vector3(pulse,
                            LootBeamHeight(distance, drop.HasContent), pulse);
                    }
                    if (distance > VisualRadius * VisualRadius || !showMarker)
                    {
                        Release(drop);
                        continue;
                    }
                    if (distance > furthestVisualDistance)
                    {
                        furthestVisualDistance = distance;
                        furthestVisible = drop;
                    }
                    continue;
                }
                if (distance < bestDistance && showMarker)
                {
                    bestIndex = i;
                    bestDistance = distance;
                }
            }
            // Removal only touches the current or later indices. Pending
            // deaths have no shell yet. Recheck distance at the actual floor
            // and preserve the earlier record on an exact visual tie.
            for (int i = firstPending; i >= 0 && groundSnapBudget > 0; i = secondPending)
            {
                Drop drop = drops[i];
                drop.position = SnapToStationaryGround(drop.position);
                drop.pendingGroundSnap = false;
                groundSnapBudget--;
                float distance = (drop.position - here).sqrMagnitude;
                ConsiderPickup(drop, distance);
                if (distance < bestDistance || (distance == bestDistance && i < bestIndex))
                {
                    bestIndex = i;
                    bestDistance = distance;
                }
            }
            // PICK cache must observe newly snapped floors on the same poll.
            if (contentWithinReach)
                cachedPickupNear = Nearest(here, PickupRadius, true, 0, true);
            else
                cachedPickupNear = null;
            if (bestIndex < 0) return;
            // When all 16 visuals are in use, recycle the farthest one for
            // a nearer unseen crate. A single swap per 0.25s poll keeps the
            // closest firefight loot visible without building extra models.
            if (liveVisuals >= MaxVisuals)
            {
                if (furthestVisible == null ||
                    bestDistance + 0.25f >= furthestVisualDistance) return;
                Release(furthestVisible);
            }
            AdmitVisual(drops[bestIndex]);
        }

        private void AdmitVisual(Drop chosen)
        {
            if (chosen.visual != null || chosen.externalVisual || !Prewarmed) return;
            Vector3 here = player.position;
            float distanceSquared = (chosen.position - here).sqrMagnitude;
            if (unusedVisuals.Count == 0)
            {
                Drop furthest = null;
                float distance = distanceSquared;
                for (int i = 0; i < liveVisuals; i++)
                {
                    Drop candidate = visualOwners[i];
                    float other = (candidate.position - here).sqrMagnitude;
                    if (other <= distance + .25f) continue;
                    furthest = candidate;
                    distance = other;
                }
                if (furthest == null) return;
                Release(furthest);
            }
            if (unusedVisuals.Count == 0) return;
            GameObject view = unusedVisuals.Pop();
            chosen.visual = view;
            if (crateBeams != null)
            {
                chosen.beamHeight = LootBeamHeight(distanceSquared, chosen.HasContent);
                chosen.beamFull = chosen.HasContent;
                beamsDirty = true;
            }
            else chosen.beamPose = view.transform.Find("Vertical loot marker");
            if (chosen.beamPose != null)
            {
                float width = chosen.HasContent ? 1f : .48f;
                chosen.beamPose.localScale = new Vector3(width,
                    LootBeamHeight(distanceSquared, chosen.HasContent), width);
            }
            view.transform.position = chosen.position;
            AarisSubjectContacts.Register(view.transform, new Vector2(.84f, .66f), .4f, 28f);
            // New kills append. A poll can bring an older drop back into range.
            int slot = liveVisuals++;
            while (slot > 0 && visualOwners[slot - 1].creationOrder > chosen.creationOrder)
            {
                visualOwners[slot] = visualOwners[slot - 1];
                slot--;
            }
            visualOwners[slot] = chosen;
            view.SetActive(true);
        }

        private void Release(Drop drop)
        {
            if (drop.visual == null) return;
            if (crateBeams != null) beamsDirty = true;
            AarisSubjectContacts.Unregister(drop.visual.transform);
            drop.visual.SetActive(false);
            if (unusedVisuals.Count < MaxVisuals)
                unusedVisuals.Push(drop.visual);
            drop.visual = null;
            drop.beamPose = null;
            for (int i = 0; i < liveVisuals; i++)
            {
                if (!ReferenceEquals(visualOwners[i], drop)) continue;
                for (int j = i + 1; j < liveVisuals; j++)
                    visualOwners[j - 1] = visualOwners[j];
                visualOwners[--liveVisuals] = null;
                break;
            }
        }

        // Coalesce pool churn, including releasing and reusing a shell in
        // the same poll. Camera motion and the pulse need no CPU updates.
        private void LateUpdate()
        {
            if (!beamsDirty || crateBeams == null) return;
            beamsDirty = false;
            crateBeams.BeginStrips();
            for (int i = 0; i < liveVisuals; ++i)
            {
                Drop drop = visualOwners[i];
                if (drop.visual == null) continue;
                crateBeams.AddCrate(drop.visual.transform.localPosition, drop.beamHeight, drop.beamFull);
            }
            crateBeams.Upload(.20f);
        }

        private static Material Paint(ref Material cached, Color color,
            string name, bool transparent)
        {
            if (cached != null) return cached;
            Shader shader = AarisShaderCache.Find(transparent
                ? "Universal Render Pipeline/Particles/Unlit"
                : "Universal Render Pipeline/Lit");
            if (shader == null) shader = AarisShaderCache.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = AarisShaderCache.Find("Unlit/Color");
            if (shader == null) return null;
            cached = new Material(shader) { name = name, enableInstancing = true };
            if (cached.HasProperty("_BaseColor")) cached.SetColor("_BaseColor", color);
            if (cached.HasProperty("_Color")) cached.SetColor("_Color", color);
            if (cached.HasProperty("_EmissionColor"))
            {
                cached.EnableKeyword("_EMISSION");
                cached.SetColor("_EmissionColor", color * (transparent ? 1.2f : 0.035f));
            }
            if (!transparent)
            {
                if (cached.HasProperty("_Metallic")) cached.SetFloat("_Metallic", .32f);
                if (cached.HasProperty("_Smoothness")) cached.SetFloat("_Smoothness", .48f);
            }
            if (transparent)
            {
                if (cached.HasProperty("_Surface")) cached.SetFloat("_Surface", 1f);
                if (cached.HasProperty("_SrcBlend")) cached.SetFloat("_SrcBlend", 5f);
                if (cached.HasProperty("_DstBlend")) cached.SetFloat("_DstBlend", 10f);
                if (cached.HasProperty("_ZWrite")) cached.SetFloat("_ZWrite", 0f);
                cached.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                cached.renderQueue = (int)RenderQueue.Transparent;
            }
            return cached;
        }

        private static Mesh BeamGeometry()
        {
            if (beamMesh != null) return beamMesh;
            var mesh = new Mesh { name = "Aaris Shared Death Crate Beam" };
            mesh.vertices = new[]
            {
                new Vector3(-.18f, 0f, 0f), new Vector3(.18f, 0f, 0f),
                new Vector3(-.06f, 4.1f, 0f), new Vector3(.06f, 4.1f, 0f),
                new Vector3(0f, 0f, -.18f), new Vector3(0f, 0f, .18f),
                new Vector3(0f, 4.1f, -.06f), new Vector3(0f, 4.1f, .06f)
            };
            mesh.colors32 = new[]
            {
                new Color32(70, 218, 255, 100), new Color32(70, 218, 255, 100),
                new Color32(70, 218, 255, 0), new Color32(70, 218, 255, 0),
                new Color32(70, 218, 255, 100), new Color32(70, 218, 255, 100),
                new Color32(70, 218, 255, 0), new Color32(70, 218, 255, 0)
            };
            mesh.triangles = new[] { 0, 2, 1, 1, 2, 3, 4, 6, 5, 5, 6, 7,
                1, 2, 0, 3, 2, 1, 5, 6, 4, 7, 6, 5 };
            mesh.RecalculateBounds();
            beamMesh = mesh;
            return mesh;
        }

        private GameObject CreateVisual()
        {
            var glow = crateBeams != null ? null : Paint(ref beamMaterial,
                new Color(.28f, .76f, 1f, .30f), "Aaris Crate Vertical Glow", true);
            var root = new GameObject("Aaris Pooled Bot Death Crate");
            root.transform.SetParent(transform, false);
            root.AddComponent<MeshFilter>().sharedMesh = AarisSupplyGeometry.Crate;
            var shellRenderer = root.AddComponent<MeshRenderer>();
            shellRenderer.sharedMaterial = AarisSupplyGeometry.Finish;
            shellRenderer.shadowCastingMode = ShadowCastingMode.Off;
            if (glow != null)
            {
                var beam = new GameObject("Vertical loot marker",
                    typeof(MeshFilter), typeof(MeshRenderer));
                beam.transform.SetParent(root.transform, false);
                beam.transform.localPosition = new Vector3(0f, .37f, 0f);
                beam.GetComponent<MeshFilter>().sharedMesh = BeamGeometry();
                var render = beam.GetComponent<MeshRenderer>();
                render.sharedMaterial = glow;
                render.shadowCastingMode = ShadowCastingMode.Off;
                render.receiveShadows = false;
            }
            AarisSubjectContacts.Prepare();
            return root;
        }

        private void OnDestroy()
        {
            if (instance == this) instance = null;
        }
    }
}
