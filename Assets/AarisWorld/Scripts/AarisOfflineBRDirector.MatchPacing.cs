using System;
using UnityEngine;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
using Unity.Profiling;
#endif

namespace Aaris.MapReview
{
    public sealed partial class AarisOfflineBRDirector
    {
        private const float MatchPacingInterval = .75f;
        private const int PacingCandidateBudget = 8;
        private const int MaximumSupplyResponders = 6;
        private const int MaximumPlayerBandReservations = 3;
        private const float PlayerPressureRadius = 180f;
        private const int CompoundSectorCount = 4;
        private const int CompoundCapacity = 6;
        private const float CompoundCrowdRadius = 65f;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private static readonly ProfilerMarker k_MatchPacing =
            new ProfilerMarker("Aaris.MatchDirector.Pacing");
#endif
        private readonly Vector3[] strategicWaypoints = new Vector3[RivalCount];
        private readonly float[] strategicUntil = new float[RivalCount];
        private readonly byte[] strategicKinds = new byte[RivalCount];
        private readonly int[] supplyResponders = new int[MaximumSupplyResponders];
        private readonly Vector3[] compoundRallyPoints = new Vector3[CompoundSectorCount];
        private readonly bool[] compoundRallyReady = new bool[CompoundSectorCount];
        private float nextMatchPacingAt, lastPlayerCombatAt;
        private uint lastPlayerDamageRevision, pacingRandom = 0x41617269u;
        private int pacingCursor, compoundSectorCursor, supplyResponderCount, strategicSupplyRevision;
        private AarisTacticalAirdrop tacticalAirdrop;
        private AarisBattleActions pacingPlayerCombat;
        private int lastPlayerAttackSequence;

        public int PacingTickCount { get; private set; }
        public int StrategicOrderCount { get; private set; }
        public int LastPacingCandidateCount { get; private set; }
        public int ActivePlayerBandReservations => CountPlayerBandReservations(Time.time);
        public Vector3 SafeZoneCenter => new Vector3(center.x, 0f, center.y);
        public float SafeZoneRadius => radius;
        public float MatchElapsed => started ? Mathf.Max(0f, Time.time - startedAt) : 0f;
        public AarisTacticalAirdrop SupplyDrop => tacticalAirdrop;
        internal bool HasLandedSupply => tacticalAirdrop != null && tacticalAirdrop.HasLoot;
        internal int CurrentPlacement => spawnComplete ? activeRivals + 1 : 0;

        internal static AarisOfflineBRDirector ForPlayer(Transform actor) =>
            activeDirector != null && activeDirector.player == actor ? activeDirector : null;

        private void InitializeTacticalDirector()
        {
            pacingPlayerCombat = player != null ? player.GetComponent<AarisBattleActions>() : null;
            tacticalAirdrop = GetComponent<AarisTacticalAirdrop>();
            if (tacticalAirdrop == null)
                tacticalAirdrop = gameObject.AddComponent<AarisTacticalAirdrop>();
            tacticalAirdrop.Bind(this, deathCrates, player);
        }

        /// <summary>Clear match-local intent and event pools before scene reload.</summary>
        public void ResetTacticalForNewMatch()
        {
            Array.Clear(strategicWaypoints, 0, strategicWaypoints.Length);
            Array.Clear(strategicUntil, 0, strategicUntil.Length);
            Array.Clear(strategicKinds, 0, strategicKinds.Length);
            Array.Clear(supplyResponders, 0, supplyResponders.Length);
            Array.Clear(compoundRallyPoints, 0, compoundRallyPoints.Length);
            Array.Clear(compoundRallyReady, 0, compoundRallyReady.Length);
            pacingCursor = compoundSectorCursor = supplyResponderCount = strategicSupplyRevision = 0;
            PacingTickCount = StrategicOrderCount = LastPacingCandidateCount = 0;
            nextMatchPacingAt = 0f;
            lastPlayerCombatAt = Time.time;
            lastPlayerDamageRevision = playerHealth != null ? playerHealth.DamageRevision : 0;
            lastPlayerAttackSequence = pacingPlayerCombat != null ? pacingPlayerCombat.AttackSequence : 0;
            pacingRandom = 0x41617269u;
            if (tacticalAirdrop != null) tacticalAirdrop.ResetForNewMatch();
        }

        public bool TryGetAirdropMarker(out Vector3 position)
        {
            position = tacticalAirdrop != null ? tacticalAirdrop.LandingPosition : Vector3.zero;
            return tacticalAirdrop != null && tacticalAirdrop.HasMarker;
        }

        // This is the only strategic cadence. Never catch up missed ticks after
        // pause/resume: eight candidates and two target changes bound one turn.
        public void TickMatchPacing(float now)
        {
            if (!CanEngage || !zonePlanReady || now < nextMatchPacingAt) return;
            nextMatchPacingAt = now + MatchPacingInterval;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using var scope = k_MatchPacing.Auto();
#endif
            PacingTickCount++;
            LastPacingCandidateCount = 0;
            RefreshCompoundRallyPoint();
            if (playerHealth.DamageRevision != lastPlayerDamageRevision)
            {
                lastPlayerDamageRevision = playerHealth.DamageRevision;
                lastPlayerCombatAt = now;
            }
            int attacks = pacingPlayerCombat != null ? pacingPlayerCombat.AttackSequence : 0;
            if (attacks != lastPlayerAttackSequence)
            {
                // Accepted outgoing shots/punches are real engagement even
                // when the player has not yet taken return fire.
                lastPlayerAttackSequence = attacks;
                lastPlayerCombatAt = now;
            }
            Vector3 here = player.position;
            int localRivals = CountRivalsAround(here, PlayerPressureRadius, 6);
            int pressureReservations = CountPlayerBandReservations(now);
            // The 180m census covers every 115-169m destination. Count live
            // in-flight orders as pressure too: travel time must not admit a
            // new pair every cadence before the previous pair can arrive.
            bool quiet = now - lastPlayerCombatAt >= 18f &&
                localRivals < MaximumPlayerBandReservations;
            bool supplyActive = tacticalAirdrop != null && tacticalAirdrop.AttractsRivals;
            int supplyRevision = tacticalAirdrop != null ? tacticalAirdrop.DropRevision : 0;
            if (!supplyActive || strategicSupplyRevision != supplyRevision)
            {
                for (int i = 0; i < supplyResponderCount; i++)
                {
                    int slot = supplyResponders[i];
                    if (strategicKinds[slot] == 3) strategicUntil[slot] = 0f;
                }
                supplyResponderCount = 0;
                strategicSupplyRevision = supplyRevision;
            }
            for (int i = supplyResponderCount - 1; i >= 0; i--)
            {
                int slot = supplyResponders[i];
                if (rivals[slot] != null && rivals[slot].IsAlive && now < strategicUntil[slot]) continue;
                strategicUntil[slot] = 0f;
                supplyResponders[i] = supplyResponders[--supplyResponderCount];
            }
            int assigned = 0;
            for (int n = 0; n < PacingCandidateBudget; n++)
            {
                int slot = pacingCursor++;
                if (pacingCursor == RivalCount) pacingCursor = 0;
                LastPacingCandidateCount++;
                AarisOfflineRival bot = rivals[slot];
                if (!rivalSpatialRegistered[slot] || bot == null || !bot.IsAlive ||
                    !bot.CanAcceptStrategicOrder(now)) continue;
                Vector3 feet = rivalSpatialPositions[slot];
                bool supplyCandidate = supplyActive && supplyResponderCount < MaximumSupplyResponders &&
                    HorizontalDistanceSquared(feet, tacticalAirdrop.LandingPosition) < 420f * 420f &&
                    !IsSupplyResponder(slot);
                // A fresh drop may replace idle roaming, never a real fight.
                if (now < strategicUntil[slot] && !supplyCandidate) continue;
                float playerDistance = HorizontalDistanceSquared(feet, here);
                // Local combat, cover and zone evacuation retain priority.
                if (playerDistance < 70f * 70f ||
                    TryZoneRetreatDirection(feet, out _)) continue;
                Vector3 goal;
                byte kind;
                Vector3 rally = default;
                if (supplyCandidate)
                {
                    float angle = slot * 2.399963f;
                    float band = 14f + slot % 3 * 6f;
                    goal = tacticalAirdrop.LandingPosition +
                        new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * band;
                    kind = 3;
                }
                else if (quiet && pressureReservations + localRivals < MaximumPlayerBandReservations &&
                    playerDistance > 210f * 210f &&
                    playerDistance < 650f * 650f && slot % 3 == 0)
                {
                    // Staggered approach sectors leave player escape space;
                    // the target is outside immediate gunfight range.
                    float angle = slot * 2.399963f + PacingTickCount * .013f;
                    float band = 115f + slot % 4 * 18f;
                    goal = here + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * band;
                    kind = 1;
                }
                else
                {
                    // Different approach bearings take rivals to the edges of
                    // a compound, where ordinary cover/combat can take over.
                    int sector = (slot + PacingTickCount / CompoundSectorCount) % CompoundSectorCount;
                    if (!compoundRallyReady[sector]) continue;
                    rally = compoundRallyPoints[sector];
                    if (!HasCompoundCapacity(rally, now)) continue;
                    float angle = slot * 2.399963f;
                    float band = 14f + slot % 4 * 4f;
                    goal = rally + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * band;
                    kind = 2;
                }
                Vector2 inside = Vector2.ClampMagnitude(
                    new Vector2(goal.x - center.x, goal.z - center.y), Mathf.Max(4f, radius - 30f));
                goal.x = Mathf.Clamp(center.x + inside.x, -950f, 950f);
                goal.z = Mathf.Clamp(center.y + inside.y, -950f, 950f);
                if (!TryGetGround(goal.x, goal.z, out float ground)) continue;
                goal.y = ground + .08f;
                if (HorizontalDistanceSquared(goal, feet) < 20f * 20f) continue;
                // Do not steer a compound/pressure order into the player's
                // personal bubble when a closing circle clamps its destination.
                if (kind != 3 && HorizontalDistanceSquared(goal, here) < 90f * 90f) continue;
                if (kind == 2 && HorizontalDistanceSquared(goal, rally) >= CompoundCrowdRadius * CompoundCrowdRadius)
                    continue;
                if (strategicKinds[slot] == 1 && now < strategicUntil[slot])
                    pressureReservations--;
                if (kind == 1) pressureReservations++;
                strategicWaypoints[slot] = goal;
                strategicKinds[slot] = kind;
                strategicUntil[slot] = now + (kind == 3 ? 95f : 45f);
                if (kind == 3) supplyResponders[supplyResponderCount++] = slot;
                StrategicOrderCount++;
                if (++assigned == 2) break;
            }
        }

        private int CountPlayerBandReservations(float now)
        {
            int count = 0;
            for (int i = 0; i < RivalCount; i++)
                if (strategicKinds[i] == 1 && strategicUntil[i] > now &&
                    rivals[i] != null && rivals[i].IsAlive) count++;
            return count;
        }

        private void RefreshCompoundRallyPoint()
        {
            // Refresh one sector per turn. Permanent house groups can still
            // draw encounters after their pickup slots have been consumed.
            int sector = compoundSectorCursor;
            compoundSectorCursor = (sector + 1) % CompoundSectorCount;
            float angle = sector * Mathf.PI * 2f / CompoundSectorCount + Mathf.Floor(MatchElapsed / 65f) * .54f;
            Vector3 aim = SafeZoneCenter + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) *
                Mathf.Min(350f, radius * .44f);
            AarisCompoundLootPlan plan = rivalLootWorld != null ? rivalLootWorld.CompoundPlan : null;
            float safe = Mathf.Max(4f, radius - 35f);
            Vector3 chosen = aim;
            float best = 270f * 270f;
            if (plan != null)
                for (int i = 0; i < plan.AuthoredHomeCount; i++)
                {
                    var home = plan.GetHome(i);
                    if (home.NearbyHomeCount < 3 || HorizontalDistanceSquared(home.Center, SafeZoneCenter) > safe * safe)
                        continue;
                    float score = HorizontalDistanceSquared(home.Center, aim);
                    if (score >= best) continue;
                    // Avoid making adjacent sectors fight over one compound.
                    bool overlaps = false;
                    for (int other = 0; other < CompoundSectorCount; other++)
                        if (other != sector && compoundRallyReady[other] &&
                            HorizontalDistanceSquared(home.Center, compoundRallyPoints[other]) < 120f * 120f)
                        { overlaps = true; break; }
                    if (overlaps) continue;
                    best = score;
                    chosen = home.Center;
                }
            chosen.x = Mathf.Clamp(chosen.x, -910f, 910f);
            chosen.z = Mathf.Clamp(chosen.z, -910f, 910f);
            compoundRallyPoints[sector] = chosen;
            compoundRallyReady[sector] = true;
        }

        private bool HasCompoundCapacity(Vector3 destination, float now)
        {
            int count = CountRivalsAround(destination, CompoundCrowdRadius, CompoundCapacity);
            if (count >= CompoundCapacity) return false;
            const float rangeSquared = CompoundCrowdRadius * CompoundCrowdRadius;
            for (int i = 0; i < RivalCount; i++)
                if (strategicKinds[i] == 2 && strategicUntil[i] > now &&
                    rivalSpatialRegistered[i] && rivals[i] != null && rivals[i].IsAlive &&
                    HorizontalDistanceSquared(strategicWaypoints[i], destination) < rangeSquared &&
                    HorizontalDistanceSquared(rivalSpatialPositions[i], destination) >= rangeSquared &&
                    ++count >= CompoundCapacity) return false;
            return true;
        }

        private static float HorizontalDistanceSquared(Vector3 a, Vector3 b)
        {
            float x = a.x - b.x, z = a.z - b.z;
            return x * x + z * z;
        }

        private bool IsSupplyResponder(int slot)
        {
            for (int i = 0; i < supplyResponderCount; i++)
                if (supplyResponders[i] == slot) return true;
            return false;
        }

        // Reuse the authoritative 110m rival grid. Saturation means crowded,
        // never an excuse to send more opponents into an uncounted cluster.
        private int CountRivalsAround(Vector3 position, float range, int stopAt)
        {
            if (!rivalBucketsInitialized) return 0;
            int found = 0, examined = 0;
            float square = range * range;
            int maxX = RivalCell(position.x + range), maxZ = RivalCell(position.z + range);
            for (int x = RivalCell(position.x - range); x <= maxX; x++)
                for (int z = RivalCell(position.z - range); z <= maxZ; z++)
                {
                    long key = RivalCellKey(x, z);
                    for (int i = rivalBucketHeads[RivalBucket(x, z)]; i >= 0; i = rivalSpatialNext[i])
                    {
                        if (++examined > 64) return stopAt;
                        if (rivalSpatialKeys[i] != key || !rivalSpatialRegistered[i]) continue;
                        if (HorizontalDistanceSquared(rivalSpatialPositions[i], position) < square &&
                            ++found >= stopAt) return found;
                    }
                }
            return found;
        }

        public bool TryGetStrategicWaypoint(int slot, float now, out Vector3 waypoint)
        {
            waypoint = Vector3.zero;
            if (slot < 0 || slot >= RivalCount || now >= strategicUntil[slot]) return false;
            waypoint = strategicWaypoints[slot];
            if (strategicKinds[slot] == 3 && tacticalAirdrop != null)
            {
                if (!tacticalAirdrop.AttractsRivals) return false;
                // First approach different cover sectors; only then contest
                // the actual landed crate with ordinary collision-aware travel.
                if (tacticalAirdrop.HasLoot &&
                    (rivalSpatialPositions[slot] - waypoint).sqrMagnitude < 12f * 12f)
                {
                    // Latch the inward approach. A responder from a 20/26m
                    // sector must not turn back after leaving its 12m radius.
                    waypoint = tacticalAirdrop.LandingPosition;
                    strategicWaypoints[slot] = waypoint;
                }
            }
            return true;
        }

        internal float StrategicArrivalDistance(int slot) =>
            slot >= 0 && slot < RivalCount && strategicKinds[slot] == 3 ? 1.75f : 3f;

        internal bool TryTakeSupplyForRival(Transform rival, out AarisWeaponState weapon,
            out int medkits, out bool helmet, out bool vest)
        {
            weapon = null; medkits = 0; helmet = vest = false;
            return tacticalAirdrop != null && tacticalAirdrop.TryTakeForRival(rival,
                out weapon, out medkits, out helmet, out vest);
        }

        internal bool TryChooseAirdropSite(out Vector3 position)
        {
            position = Vector3.zero;
            if (!CanEngage || !zonePlanReady) return false;
            // Pick inside the circle forecast at landing plus looting time.
            float future = MatchElapsed + AarisTacticalAirdrop.FlightSeconds +
                AarisTacticalAirdrop.DescentSeconds + 45f;
            Vector2 futureCenter = centers[centers.Length - 1];
            float futureRadius = ZoneRadii[ZoneRadii.Length - 1];
            for (int i = 0; i < CloseEnds.Length; i++)
            {
                if (future >= CloseEnds[i]) continue;
                float t = Mathf.Clamp01((future - CloseStarts[i]) /
                    (CloseEnds[i] - CloseStarts[i]));
                futureCenter = Vector2.Lerp(centers[i], centers[i + 1], t);
                futureRadius = Mathf.Lerp(ZoneRadii[i], ZoneRadii[i + 1], t);
                break;
            }
            // Sixteen bounded candidate probes happen only at a scheduled event,
            // separately from the .75s pacing marker/CPU budget.
            for (int attempt = 0; attempt < 16; attempt++)
            {
                float angle = AarisWeaponRandom.Next01(ref pacingRandom) * Mathf.PI * 2f;
                float band = Mathf.Max(0f, futureRadius - 35f) *
                    (.12f + AarisWeaponRandom.Next01(ref pacingRandom) * .55f);
                float x = futureCenter.x + Mathf.Cos(angle) * band;
                float z = futureCenter.y + Mathf.Sin(angle) * band;
                if (!TryGetGround(x, z, out float ground)) continue;
                Vector3 candidate = new Vector3(x, ground + .08f, z);
                if (HorizontalDistanceSquared(candidate, player.position) < 80f * 80f ||
                    Outside(candidate) || !SupplySiteClear(candidate)) continue;
                position = candidate;
                return true;
            }
            return false;
        }

        private bool SupplySiteClear(Vector3 point)
        {
            // Check the loaded and streamed geometry along the whole descent
            // corridor. A tiny ground probe alone can accept a crate under a roof.
            float halfHeight = AarisTacticalAirdrop.ReleaseHeight * .5f;
            Vector3 middle = point + Vector3.up * (halfHeight + .2f);
            Vector3 half = new Vector3(3.8f, halfHeight, 3.8f);
            if (nearbyColliders != null && nearbyColliders.HasPotentialInactiveObstacle(
                middle, half, Quaternion.identity)) return false;
            int count = Physics.OverlapBoxNonAlloc(middle, half, spawnHits,
                Quaternion.identity, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (count == spawnHits.Length || AarisPhysicsHitBuffer.ContainsNonTerrain(spawnHits, count))
                return false;
            // Keep the large crate accessible from all four sides and off
            // abrupt shelves even when its centre sampled a legal slope.
            for (int side = 0; side < 4; side++)
            {
                float offset = (side & 1) == 0 ? 1.6f : -1.6f;
                float x = point.x + (side < 2 ? offset : 0f);
                float z = point.z + (side >= 2 ? offset : 0f);
                if (!TryGetGround(x, z, out float height) || Mathf.Abs(height + .08f - point.y) > .55f)
                    return false;
            }
            return true;
        }
    }
}
