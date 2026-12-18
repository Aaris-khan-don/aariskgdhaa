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
        private const int OpeningEncounterRivals = 3;
        private const int CompoundSectorCount = 4;
        private const int CompoundHomeProbeBudget = 32;
        private const int CompoundCapacity = 6;
        private const float CompoundCrowdRadius = 65f;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private static readonly ProfilerMarker k_MatchPacing =
            new ProfilerMarker("Aaris.MatchDirector.Pacing");
#endif
        private readonly Vector3[] strategicWaypoints = new Vector3[RivalCount];
        private readonly float[] strategicUntil = new float[RivalCount];
        private readonly byte[] strategicKinds = new byte[RivalCount];
        private struct CompoundPatrol
        {
            internal Vector3 anchor;
            internal float resumeAt;
            internal int leg;
        }
        private readonly CompoundPatrol[] compoundPatrols = new CompoundPatrol[RivalCount];
        private int lastPatrolProbeFrame = -1;
        private readonly int[] supplyResponders = new int[MaximumSupplyResponders];
        private readonly Vector3[] compoundRallyPoints = new Vector3[CompoundSectorCount];
        private readonly bool[] compoundRallyReady = new bool[CompoundSectorCount];
        private readonly bool[] compoundRallyHasHome = new bool[CompoundSectorCount];
        private readonly int[] compoundHomeCursors = new int[CompoundSectorCount];
        private float nextMatchPacingAt, lastPlayerEncounterAt;
        private uint pacingRandom = 0x41617269u;
        private int pacingCursor, compoundSectorCursor, supplyResponderCount, strategicSupplyRevision;
        private AarisTacticalAirdrop tacticalAirdrop;
        private AarisBattleActions pacingPlayerCombat;

        // Physical rivals keep moving and reacting between decisions. A late
        // frame may make many independent sight searches due at once. Reserve
        // the next frame for the oldest requests before admitting new ones,
        // regardless of the order in which Unity calls the actors' Updates.
        private struct SightTurn
        {
            internal int requested, reserved, served;
            internal bool queued;
        }
        private readonly SightTurn[] sightTurns = new SightTurn[RivalCount];
        private readonly System.Collections.Generic.Queue<int> sightWaiters =
            new System.Collections.Generic.Queue<int>(RivalCount);
        private int sightFrame, sightAvailable;
        // A blocked primary can cost another six pairs of rays. Keep separate
        // reservations so that a crowd behind cover cannot use the entire
        // frame or delay the first check for a newly visible player.
        private readonly SightTurn[] alternativeTurns = new SightTurn[RivalCount];
        private readonly System.Collections.Generic.Queue<int> alternativeWaiters =
            new System.Collections.Generic.Queue<int>(RivalCount);
        private int alternativeFrame, alternativesAvailable;
        private SearchBudget primaryCost, alternativeCost;

        private void ResetSightTurns()
        {
            sightWaiters.Clear();
            Array.Clear(sightTurns, 0, sightTurns.Length);
            sightFrame = sightAvailable = 0;
            alternativeWaiters.Clear();
            Array.Clear(alternativeTurns, 0, alternativeTurns.Length);
            alternativeFrame = alternativesAvailable = 0;
            primaryCost = alternativeCost = default;
        }

        internal bool TryBeginSightSearch(int slot) =>
            TryReserveSearch(slot, sightTurns, sightWaiters, ref sightFrame, ref sightAvailable, false);

        internal bool TryBeginAlternativeSearch(int slot) =>
            TryReserveSearch(slot, alternativeTurns, alternativeWaiters,
                ref alternativeFrame, ref alternativesAvailable, true);

        // The nearest-opponent scan can itself get expensive in a crowd.
        // Estimate primary and fallback work independently so a blocked
        // stairwell never spends the time reserved for the first sight check.
        private struct SearchBudget
        {
            private int sampled;
            private float peakMs, remainingMs;

            internal int Begin(int frame, int seats, float budgetMs)
            {
                peakMs = frame - sampled > 3 ? 0f : peakMs * .8f;
                remainingMs = budgetMs;
                // The oldest waiter always gets a turn, even after an outlier.
                while (seats > 1 && seats * peakMs > remainingMs) seats--;
                return seats;
            }

            internal void Record(int scheduled, float elapsedMs, ref int available)
            {
                if (scheduled != Time.frameCount + 1 || !(elapsedMs >= 0f)) return;
                sampled = scheduled;
                peakMs = Math.Max(peakMs, Math.Min(1.5f, elapsedMs));
                remainingMs -= elapsedMs;
                // Never take away a reservation already made for this frame.
                if (remainingMs < peakMs) available = 0;
            }
        }

        internal void RecordPrimaryCost(float elapsedMs) =>
            primaryCost.Record(sightFrame, elapsedMs, ref sightAvailable);

        internal void RecordAlternativeCost(float elapsedMs) =>
            alternativeCost.Record(alternativeFrame, elapsedMs, ref alternativesAvailable);

        private bool TryReserveSearch(int slot, SightTurn[] turns,
            System.Collections.Generic.Queue<int> waiters, ref int frameStamp, ref int seats, bool alternative)
        {
            if ((uint)slot >= RivalCount) return true;
            int frame = Time.frameCount + 1; // zero is the unused seat stamp
            // When temporary pacing ends, finish the outstanding FIFO over
            // bounded frames. Dropping the limit on its last reservation
            // would let every remaining caller search in that same frame.
            if (!AarisMobileStreamingFrameGate.PaceOptionalWork && waiters.Count == 0 &&
                frameStamp != frame) return true;
            if (frameStamp != frame)
            {
                frameStamp = frame;
                float dt = Time.smoothDeltaTime;
                seats = alternative ? (dt < .025f ? 1 : dt < .05f ? 2 : 3) :
                    (dt < .025f ? 4 : dt < .05f ? 6 : 8);
                // A blocked rival can test up to six more sight lines.
                // During sustained physics catch-up keep two such turns,
                // leaving the primary decision and attack clocks alone.
                if (alternative && seats > 2 && AarisMobileStreamingFrameGate.SeverePhysicsCatchup)
                    seats = 2;
                // A fallback can trace six enemies. Keep one FIFO turn
                // during a swipe or ejection, with primary sight untouched.
                if (alternative && AarisMobileStreamingFrameGate.IsInteractionFrame)
                    seats = 1;
                bool busy = seats > 1 && AarisMobileStreamingFrameGate.LateFrameBusy;
                seats = alternative
                    ? alternativeCost.Begin(frame, seats, busy ? .6f : .9f)
                    : primaryCost.Begin(frame, seats, busy ? .9f : 1.5f);
                while (seats > 0 && waiters.Count > 0)
                {
                    int next = waiters.Dequeue();
                    ref SightTurn waiting = ref turns[next];
                    waiting.queued = false;
                    // Dead, virtual or suspended actors stop asking. A stale
                    // slot must not block the next group behind it.
                    if (waiting.requested != frame - 1) continue;
                    waiting.reserved = frame;
                    seats--;
                }
            }
            ref SightTurn turn = ref turns[slot];
            if (turn.served == frame) return false;
            turn.requested = frame;
            if (turn.reserved != frame)
            {
                if (turn.queued) return false;
                if (seats == 0)
                {
                    waiters.Enqueue(slot);
                    turn.queued = true;
                    return false;
                }
                seats--;
            }
            turn.served = frame;
            return true;
        }

        public int PacingTickCount { get; private set; }
        public int StrategicOrderCount { get; private set; }
        public int LastPacingCandidateCount { get; private set; }
        public int LastPacingHomeProbeCount { get; private set; }
        public int PlayerEncounterCount { get; private set; }
        public float LongestEncounterGap { get; private set; }
        public float MatchElapsed => started ? Mathf.Max(0f, Time.time - startedAt) : 0f;
        public AarisTacticalAirdrop SupplyDrop => tacticalAirdrop;
        internal bool HasLandedSupply => tacticalAirdrop != null && tacticalAirdrop.HasLoot;
        internal bool WithinSupplyRadius(Vector3 feet) =>
            HorizontalDistanceSquared(feet, tacticalAirdrop.LandingPosition) <=
                AarisDeathCrateWorld.PickupRadius * AarisDeathCrateWorld.PickupRadius;
        // At defeat the player has already lost HP; include their finishing place.
        internal int CurrentPlacement => RivalCount - spawnedRivals + activeRivals + 1;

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
            ResetSightTurns();
            coverSearches.Clear();
            preferredRival = null;
            preferUntil = confirmedUntil = nextPriorityProbe = nextRivalWall = nextProactiveCoverAt = 0f;
            Array.Clear(strategicWaypoints, 0, strategicWaypoints.Length);
            Array.Clear(strategicUntil, 0, strategicUntil.Length);
            Array.Clear(strategicKinds, 0, strategicKinds.Length);
            Array.Clear(compoundPatrols, 0, compoundPatrols.Length);
            lastPatrolProbeFrame = -1;
            bounty = null;
            bountyNumber = 0;
            nextSprintSound = nextShotSound = 0f;
            Array.Clear(supplyResponders, 0, supplyResponders.Length);
            Array.Clear(compoundRallyPoints, 0, compoundRallyPoints.Length);
            Array.Clear(compoundRallyReady, 0, compoundRallyReady.Length);
            Array.Clear(compoundRallyHasHome, 0, compoundRallyHasHome.Length);
            Array.Clear(compoundHomeCursors, 0, compoundHomeCursors.Length);
            pacingCursor = compoundSectorCursor = supplyResponderCount = strategicSupplyRevision = 0;
            PacingTickCount = StrategicOrderCount = LastPacingCandidateCount = 0;
            LastPacingHomeProbeCount = 0;
            PlayerEncounterCount = 0;
            LongestEncounterGap = 0f;
            nextMatchPacingAt = 0f;
            lastPlayerEncounterAt = Time.time;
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
            if (!CanEngage || now < nextMatchPacingAt) return;
            nextMatchPacingAt = now + MatchPacingInterval;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using var scope = k_MatchPacing.Auto();
#endif
            PacingTickCount++;
            LastPacingCandidateCount = 0;
            RefreshCompoundRallyPoint();
            // Only public world events and authored compounds can redirect patrols.
            // Never repath around a hidden player, even after a long quiet interval.
            int assigned = 0;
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
            for (int n = 0; n < PacingCandidateBudget && assigned < 2; n++)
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
                if (!supplyCandidate && now < strategicUntil[slot]) continue;
                byte kind = supplyCandidate ? (byte)3 : (byte)2;
                Vector3 goal;
                Vector3 rally = default;
                if (kind == 3)
                {
                    float angle = slot * 2.399963f;
                    float band = 14f + slot % 3 * 6f;
                    goal = tacticalAirdrop.LandingPosition +
                        new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * band;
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
                }
                goal.x = Mathf.Clamp(goal.x, -950f, 950f);
                goal.z = Mathf.Clamp(goal.z, -950f, 950f);
                if (!TryGetGround(goal.x, goal.z, out float ground)) continue;
                goal.y = ground + .08f;
                if (HorizontalDistanceSquared(goal, feet) < 20f * 20f) continue;
                if (kind == 2 && HorizontalDistanceSquared(goal, rally) >= CompoundCrowdRadius * CompoundCrowdRadius)
                    continue;
                strategicWaypoints[slot] = goal;
                strategicKinds[slot] = kind;
                strategicUntil[slot] = now + (kind == 3 ? 95f : 45f);
                if (kind == 2) compoundPatrols[slot] = new CompoundPatrol { anchor = goal };
                if (kind == 3) supplyResponders[supplyResponderCount++] = slot;
                StrategicOrderCount++;
                if (++assigned == 2) break;
            }
        }

        internal void RecordPlayerEncounter(float now)
        {
            if (PlayerEncounterCount == 0 || now - lastPlayerEncounterAt > 8f)
                PlayerEncounterCount++;
            LongestEncounterGap = Mathf.Max(LongestEncounterGap, now - lastPlayerEncounterAt);
            lastPlayerEncounterAt = now;
        }

        internal void ReleaseBlockedStrategicOrder(int slot)
        {
            if ((uint)slot >= RivalCount || strategicKinds[slot] == 3) return;
            strategicUntil[slot] = 0f;
        }

        internal float RemoteCombatIntervalScale(Vector3 shooter, Vector3 victim)
        {
            if (player == null || HorizontalDistanceSquared(shooter, player.position) < 250f * 250f ||
                HorizontalDistanceSquared(victim, player.position) < 250f * 250f) return 1f;
            // Distant encounters remain real and lethal, but early-world
            // automatic bursts no longer consume the entire roster offscreen.
            return Mathf.Lerp(2.25f, 1f, Mathf.Clamp01(MatchElapsed / 360f));
        }

        internal float StrategicTravelSpeed(int slot) =>
            HasSupplyOrder(slot) ? RivalArmedSprintSpeed : RivalJogSpeed;

        private void RefreshCompoundRallyPoint()
        {
            // Visit a fixed slice of homes for one sector. A full catalog scan
            // every .75s made pacing cost scale with the entire city even when
            // no rival needed an order. Each sector owns its cursor so no home
            // is permanently skipped when the catalog size shares a divisor
            // with the slice size. Keep the best valid prior compound while
            // later slices search; normal steering never waits for a full pass.
            int sector = compoundSectorCursor;
            compoundSectorCursor = (sector + 1) % CompoundSectorCount;
            float angle = sector * Mathf.PI * 2f / CompoundSectorCount + Mathf.Floor(MatchElapsed / 65f) * .54f;
            Vector3 aim = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * 350f;
            AarisCompoundLootPlan plan = rivalLootWorld != null ? rivalLootWorld.CompoundPlan : null;
            Vector3 chosen = aim;
            float best = 270f * 270f;
            bool hasHome = false;
            if (compoundRallyReady[sector] && compoundRallyHasHome[sector] &&
                !OverlapsCompoundRally(sector, compoundRallyPoints[sector]))
            {
                float previousScore = HorizontalDistanceSquared(compoundRallyPoints[sector], aim);
                if (previousScore < best)
                {
                    chosen = compoundRallyPoints[sector];
                    best = previousScore;
                    hasHome = true;
                }
            }
            int homeCount = plan != null ? plan.AuthoredHomeCount : 0;
            int probes = Mathf.Min(CompoundHomeProbeBudget, homeCount);
            int cursor = compoundHomeCursors[sector];
            LastPacingHomeProbeCount = 0;
            if (plan != null)
                for (int n = 0; n < probes; n++)
                {
                    if (cursor >= homeCount) cursor = 0;
                    var home = plan.GetHome(cursor++);
                    LastPacingHomeProbeCount++;
                    if (home.NearbyHomeCount < 3 || Mathf.Abs(home.Center.x) > 910f || Mathf.Abs(home.Center.z) > 910f)
                        continue;
                    float score = HorizontalDistanceSquared(home.Center, aim);
                    if (score >= best) continue;
                    // Avoid making adjacent sectors fight over one compound.
                    if (OverlapsCompoundRally(sector, home.Center)) continue;
                    best = score;
                    chosen = home.Center;
                    hasHome = true;
                }
            compoundHomeCursors[sector] = cursor;
            chosen.x = Mathf.Clamp(chosen.x, -910f, 910f);
            chosen.z = Mathf.Clamp(chosen.z, -910f, 910f);
            compoundRallyPoints[sector] = chosen;
            compoundRallyReady[sector] = true;
            compoundRallyHasHome[sector] = hasHome;
        }

        private bool OverlapsCompoundRally(int sector, Vector3 point)
        {
            for (int other = 0; other < CompoundSectorCount; other++)
                if (other != sector && compoundRallyReady[other] &&
                    HorizontalDistanceSquared(point, compoundRallyPoints[other]) < 120f * 120f)
                    return true;
            return false;
        }

        private bool HasCompoundCapacity(Vector3 destination, float now)
        {
            int count = CountRivalsAround(destination, CompoundCrowdRadius, CompoundCapacity);
            if (count >= CompoundCapacity) return false;
            const float rangeSquared = CompoundCrowdRadius * CompoundCrowdRadius;
            for (int i = 0; i < RivalCount; i++)
                if (strategicKinds[i] == 2 && strategicUntil[i] > now &&
                    rivalSpatialRegistered[i] &&
                    HorizontalDistanceSquared(strategicWaypoints[i], destination) < rangeSquared &&
                    HorizontalDistanceSquared(rivalSpatialPositions[i], destination) >= rangeSquared &&
                    rivals[i] != null && rivals[i].IsAlive &&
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
        private int CountRivalsAround(Vector3 position, float range, int stopAt) =>
            CountRivalsAroundCore(position, range, stopAt, false);

        private int CountRivalsAroundCore(Vector3 position, float range, int stopAt,
            bool requirePlayerEncounter)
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
                        if (!(HorizontalDistanceSquared(rivalSpatialPositions[i], position) < square)) continue;
                        if (requirePlayerEncounter && (rivals[i] == null || !rivals[i].HasLivePlayerEncounter))
                            continue;
                        if (++found >= stopAt) return found;
                    }
                }
            return found;
        }

        public bool TryGetStrategicWaypoint(int slot, float now, out Vector3 waypoint)
        {
            waypoint = Vector3.zero;
            if (slot < 0 || slot >= RivalCount || now >= strategicUntil[slot]) return false;
            waypoint = strategicWaypoints[slot];
            if (strategicKinds[slot] == 2 && rivalSpatialRegistered[slot])
                AdvanceCompoundPatrol(slot, now, ref waypoint);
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

        // Reaching a compound used to leave a rival standing at the first
        // waypoint for the rest of a 45 s order. Pause, then explore a short
        // leg around the original approach. No player position or pursuit.
        private void AdvanceCompoundPatrol(int slot, float now, ref Vector3 waypoint)
        {
            ref CompoundPatrol patrol = ref compoundPatrols[slot];
            Vector3 feet = rivalSpatialPositions[slot];
            float arrival = StrategicArrivalDistance(slot);
            if (HorizontalDistanceSquared(feet, waypoint) > arrival * arrival)
            {
                patrol.resumeAt = 0f;
                return;
            }
            float pause = 1.1f + (slot + patrol.leg) % 5 * .23f;
            if (patrol.resumeAt == 0f) patrol.resumeAt = now + pause;
            if (now < patrol.resumeAt || lastPatrolProbeFrame == Time.frameCount) return;

            // One candidate across the roster per frame. Even a rejected
            // destination waits before trying another bearing. Keep the
            // original expiry, crowd limit and normal movement checks.
            lastPatrolProbeFrame = Time.frameCount;
            patrol.resumeAt = now + pause;
            patrol.leg++;
            float angle = (slot + patrol.leg) * 2.399963f;
            Vector3 next = patrol.anchor +
                new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * (9f + slot % 4);
            if (Mathf.Abs(next.x) > 950f || Mathf.Abs(next.z) > 950f ||
                !TryVirtualGround(next.x, next.z, out float ground)) return;
            next.y = ground + VirtualGroundClearance;
            if (!IsRivalSpaceClear(next, slot, 2f)) return;
            if (nearbyColliders != null && nearbyColliders.HasPotentialInactiveObstacle(
                next + Vector3.up * .9f, new Vector3(.31f, .9f, .31f),
                Quaternion.identity, includeActive: true)) return;
            strategicWaypoints[slot] = waypoint = next;
            patrol.resumeAt = 0f;
        }

        internal bool HasSupplyOrder(int slot) =>
            slot >= 0 && slot < RivalCount && strategicKinds[slot] == 3;

        internal bool HasActiveSupplyOrder(int slot, float now) =>
            HasSupplyOrder(slot) && now < strategicUntil[slot] &&
            (tacticalAirdrop == null || tacticalAirdrop.AttractsRivals);

        internal float StrategicArrivalDistance(int slot) => HasSupplyOrder(slot) ? 1.75f : 3f;

        internal bool TryTakeSupplyForRival(Transform rival, out AarisWeaponState weapon,
            out int medkits, out bool helmet, out bool vest)
        {
            weapon = null; medkits = 0; helmet = vest = false;
            return tacticalAirdrop != null && tacticalAirdrop.TryTakeForRival(rival,
                out weapon, out medkits, out helmet, out vest);
        }

        internal bool TryChooseAirdropSite(int attempts, out Vector3 position)
        {
            position = Vector3.zero;
            if (!CanEngage) return false;
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                float angle = AarisWeaponRandom.Next01(ref pacingRandom) * Mathf.PI * 2f;
                float band = 130f + AarisWeaponRandom.Next01(ref pacingRandom) * 580f;
                float x = Mathf.Cos(angle) * band;
                float z = Mathf.Sin(angle) * band;
                if (!TryGetGround(x, z, out float ground)) continue;
                Vector3 candidate = new Vector3(x, ground + .08f, z);
                if (HorizontalDistanceSquared(candidate, player.position) < 80f * 80f ||
                    !SupplySiteClear(candidate)) continue;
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
