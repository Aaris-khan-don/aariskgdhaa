using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
using Unity.Profiling;
#endif
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    /// <summary>
    /// Offline hunt authority. One persistent live bounty, a complete local
    /// roster and an end-of-frame result after all combat callbacks.
    /// No network, NavMesh bake, asset download or scene authoring required.
    /// </summary>
    [DisallowMultipleComponent, DefaultExecutionOrder(280)]
    public sealed partial class AarisOfflineBRDirector : MonoBehaviour
    {
        private const int RivalCount = 100;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        // CPU attribution for the real Android Development Build. In a release
        // player these markers and scopes are stripped by the preprocessor.
        private static readonly ProfilerMarker k_DormantScan =
            new ProfilerMarker("Aaris.AI.DormantScheduler");
        private static readonly ProfilerMarker k_SpatialHunt =
            new ProfilerMarker("Aaris.AI.SpatialOpponentLookup");
        private static readonly ProfilerMarker k_PlayerThreat =
            new ProfilerMarker("Aaris.AI.PlayerAttackerSelection");
        private static readonly ProfilerMarker k_AimSelection =
            new ProfilerMarker("Aaris.AI.AimTargetCandidates");
#endif
        internal const float OceanCutoff = -37.35f;
        private readonly AarisOfflineRival[] rivals = new AarisOfflineRival[RivalCount];
        private static AarisOfflineBRDirector activeDirector;
        private AarisDeathCrateWorld deathCrates;
        private AarisRivalGunfireVfx rivalGunfire;
        private AarisRivalPresentation rivalPresentation;
        // Read the same enforced profile as the real player once on binding.
        // Headless QA uses the same capped defaults.
        internal float RivalJogSpeed { get; private set; } = 4.2f;
        internal float RivalUnarmedSprintSpeed { get; private set; } = 5.8f;
        internal float RivalArmedSprintSpeed { get; private set; } = 5.7f;
        internal float RivalCombatSpeed { get; private set; } = 2f;
        internal float RivalAcceleration { get; private set; } = 13f;
        internal float RivalBraking { get; private set; } = 19f;
        private float nextProactiveCoverAt;
        // Hearing and damage can request several 128-collider searches from
        // inside one player input callback. Keep at most one roster's worth
        // of requests, with no allocations while the match is running.
        private readonly Queue<(AarisOfflineRival actor, Vector3 origin, float at, int frame)>
            coverSearches = new Queue<(AarisOfflineRival, Vector3, float, int)>(RivalCount);

        internal void QueueCoverSearch(AarisOfflineRival actor, Vector3 origin, float now)
        {
            if (coverSearches.Count < RivalCount)
                coverSearches.Enqueue((actor, origin, now, Time.frameCount));
        }

        private void ProcessCoverSearch(float now, int frame, bool interacting)
        {
            while (coverSearches.Count > 0)
            {
                var request = coverSearches.Peek();
                if (request.frame == frame) return;
                float age = now - request.at;
                // Prefer a quiet frame. Continuous firing must still allow
                // a reaction, even when every frame has an interaction.
                if (interacting && age < .12f) return;
                coverSearches.Dequeue();
                if (age > .5f || request.actor == null || !request.actor.CanSearchCover) continue;
                request.actor.ResolveTacticalCover(request.origin, now);
                break;
            }
        }

        private int vaultAdmissionFrame = -1, vaultAdmissionsThisFrame;
        private readonly Collider[] vaultLandingHits = new Collider[24];

        private void CacheRivalLocomotionProfile()
        {
            if (playerMotor == null) return;
            RivalJogSpeed = playerMotor.JogSpeedMetresPerSecond;
            RivalUnarmedSprintSpeed = Mathf.Min(5.8f, playerMotor.UnarmedSprintSpeedMetresPerSecond);
            RivalArmedSprintSpeed = Mathf.Min(5.8f, playerMotor.ArmedSprintSpeedMetresPerSecond);
            RivalCombatSpeed = playerMotor.CombatMoveSpeedMetresPerSecond;
            RivalAcceleration = playerMotor.HorizontalAccelerationMetresPerSecondSquared;
            RivalBraking = playerMotor.HorizontalBrakingMetresPerSecondSquared;
        }

        internal bool TryClaimProactiveCover(float now)
        {
            if (now < nextProactiveCoverAt) return false;
            nextProactiveCoverAt = now + 0.125f;
            return true;
        }

        internal void UpdateRivalContact(int slot, Transform actor, Vector3 position,
            bool grounded, bool visible, float playerDistanceSqr, float now)
        {
            AarisAudioDirector.RivalFootstep(slot, actor, position, grounded, playerDistanceSqr, now);
            if (rivalPresentation == null)
            {
                if (!visible || !grounded || playerDistanceSqr >= 65f * 65f) return;
                rivalPresentation = new AarisRivalPresentation(RivalCount);
            }
            rivalPresentation.UpdateContact(slot, actor, position,
                grounded && visible && playerDistanceSqr < 65f * 65f,
                playerDistanceSqr, now);
        }

        internal void ClearRivalContact(int slot)
        {
            if (rivalPresentation != null) rivalPresentation.Clear(slot);
        }

        private void LateUpdate()
        {
            // Paused actors still submit their last pose.
            SubmitRivalGear();
            // Flight visuals follow the drop camera's LateUpdate, including
            // the part of the flight before the first ground encounter.
            if (matchEnd != null && !matchEnd.IsFinished) DrawFlights();
            if (!CanEngage) return;

            // A single explosion can defeat multiple actors.
            // Resolve victory after the frame's combat callbacks have completed.
            if (spawnComplete && spawnedRivals == RivalCount && activeRivals == 0)
            {
                matchEnd.WinMatch();
                return;
            }

            if (rivalPresentation != null)
                rivalPresentation.Draw(RivalCameraForFrame(), Time.time);
        }

        // Opt-in 1Hz phone diagnostics only. No extra work in normal play.
        internal struct RivalPerfSample
        {
            internal int spawned, alive, dormant, virtualBodies;
            internal int detailedRigs, farMeshes, physicalReceivers, attackers;
        }

        internal static bool TrySampleRivalPerf(out RivalPerfSample sample)
        {
            sample = default;
            AarisOfflineBRDirector director = activeDirector;
            if (director == null || !director.started) return false;
            sample.spawned = director.spawnedRivals;
            for (int i = 0; i < RivalCount; i++)
            {
                AarisOfflineRival rival = director.rivals[i];
                if (rival == null || !rival.IsAlive) continue;
                sample.alive++;
                rival.AccumulatePerfSample(ref sample);
            }
            if (director.attackerOne != null && director.attackerOne.IsAlive)
                sample.attackers++;
            if (director.attackerTwo != null &&
                director.attackerTwo != director.attackerOne &&
                director.attackerTwo.IsAlive)
                sample.attackers++;
            return true;
        }

        private static RaycastHit[] assistHits = new RaycastHit[32];
        private static RaycastHit[] muzzleAssistHits = new RaycastHit[48];
        // Preallocated main-thread Red-Lock shortlist: never scan PhysX for all 100 actors.
        private const int AimBudget = 3;
        // Synchronous scratch like aimBots. Only the current scan's prefix
        // is valid. Store roster indices, never poses or scene references.
        private static readonly int[] aimEligibleSlots = new int[RivalCount];
        private static readonly AarisOfflineRival[] aimBots = new AarisOfflineRival[AimBudget];
        private static readonly Vector3[] aimDirs = new Vector3[AimBudget];
        private static readonly float[] aimRanges = new float[AimBudget];
        private static readonly float[] aimDots = new float[AimBudget];
        private AarisOfflineRival attackerOne, attackerTwo;
        private AarisOfflineRival scanAttackerOne, scanAttackerTwo;
        private const int AttackerSelectionPerFrame = 12;
        private struct ThreatCandidate
        {
            internal int slot;
            internal float distanceSquared;
        }
        private readonly ThreatCandidate[] threatCandidates = new ThreatCandidate[AttackerSelectionPerFrame];
        private int attackerScanCursor = -1, attackerScanFrame = -1;
        private float attackerScanFirst, attackerScanSecond;
        private float nextAttackerSelection;
        // A seat is consumed permanently on touchdown, even after elimination.
        private readonly bool[] populatedSlots = new bool[RivalCount];
        // One central queue replaces per-frame native Update dispatch for
        // far/unseen agents, without changing their AI combat deadlines.
        private readonly bool[] dormantRivalSlots = new bool[RivalCount];
        // The queue is a fixed-capacity binary min-heap. The previous central
        // scheduler still walked all 100 slots whenever one rival became due;
        // phased 100/160/350ms deadlines could therefore cause thousands of
        // managed candidate checks per second. Heap positions are stored +1 so
        // zero-initialized arrays mean "not queued" with no Awake-time fill.
        private readonly int[] dormantRivalHeap = new int[RivalCount];
        private readonly int[] dormantRivalHeapPositions = new int[RivalCount];
        private readonly float[] dormantRivalWakeTimes = new float[RivalCount];
        // Only simultaneous close arrivals use this tie-breaker. Keep the
        // distances fixed until the next relocation so the heap stays ordered.
        private readonly float[] arrivalDistanceSq = new float[RivalCount];
        private int dormantRivalHeapCount;
        private int dormantRivalCount;
        // Keep the scheduler asleep between the earliest actual combat,
        // camera or proximity deadline. No extra timers or allocations.
        private float nextDormantSweepAt = float.PositiveInfinity;
        private Vector3 lastDirectorPlayerPosition;
        private bool hasDirectorPlayerPosition;

        private bool DormantHeapComesBefore(int leftSlot, int rightSlot)
        {
            float left = dormantRivalWakeTimes[leftSlot];
            float right = dormantRivalWakeTimes[rightSlot];
            if (left == float.NegativeInfinity && right == left &&
                arrivalDistanceSq[leftSlot] != arrivalDistanceSq[rightSlot])
                return arrivalDistanceSq[leftSlot] < arrivalDistanceSq[rightSlot];
            return left < right || (left == right && leftSlot < rightSlot);
        }

        private void SwapDormantHeapEntries(int left, int right)
        {
            int leftSlot = dormantRivalHeap[left];
            int rightSlot = dormantRivalHeap[right];
            dormantRivalHeap[left] = rightSlot;
            dormantRivalHeap[right] = leftSlot;
            dormantRivalHeapPositions[leftSlot] = right + 1;
            dormantRivalHeapPositions[rightSlot] = left + 1;
        }

        private int SiftDormantHeapUp(int index)
        {
            while (index > 0)
            {
                int parent = (index - 1) >> 1;
                if (!DormantHeapComesBefore(dormantRivalHeap[index],
                    dormantRivalHeap[parent])) break;
                SwapDormantHeapEntries(index, parent);
                index = parent;
            }
            return index;
        }

        private void SiftDormantHeapDown(int index)
        {
            while (true)
            {
                int left = index * 2 + 1;
                if (left >= dormantRivalHeapCount) return;
                int right = left + 1;
                int earliest = right < dormantRivalHeapCount &&
                    DormantHeapComesBefore(dormantRivalHeap[right],
                        dormantRivalHeap[left]) ? right : left;
                if (!DormantHeapComesBefore(dormantRivalHeap[earliest],
                    dormantRivalHeap[index])) return;
                SwapDormantHeapEntries(index, earliest);
                index = earliest;
            }
        }

        private void RefreshDormantHeapDeadline()
        {
            nextDormantSweepAt = dormantRivalHeapCount == 0
                ? float.PositiveInfinity
                : dormantRivalWakeTimes[dormantRivalHeap[0]];
        }

        private void ScheduleDormantRival(int slot, float wakeAt)
        {
            if (slot < 0 || slot >= RivalCount || !dormantRivalSlots[slot])
                return;
            float previous = dormantRivalWakeTimes[slot];
            int index = dormantRivalHeapPositions[slot] - 1;
            if (index >= 0 && previous == wakeAt) return;
            dormantRivalWakeTimes[slot] = wakeAt;
            if (index < 0)
            {
                index = dormantRivalHeapCount++;
                dormantRivalHeap[index] = slot;
                dormantRivalHeapPositions[slot] = index + 1;
                SiftDormantHeapUp(index);
            }
            else if (wakeAt < previous)
                SiftDormantHeapUp(index);
            else
                SiftDormantHeapDown(index);
            RefreshDormantHeapDeadline();
        }

        private int RemoveDormantHeapAt(int index)
        {
            int removedSlot = dormantRivalHeap[index];
            int finalIndex = --dormantRivalHeapCount;
            dormantRivalHeapPositions[removedSlot] = 0;
            if (index != finalIndex)
            {
                int replacement = dormantRivalHeap[finalIndex];
                dormantRivalHeap[index] = replacement;
                dormantRivalHeapPositions[replacement] = index + 1;
                index = SiftDormantHeapUp(index);
                SiftDormantHeapDown(index);
            }
            return removedSlot;
        }

        private void RemoveDormantRivalFromHeap(int slot)
        {
            int index = dormantRivalHeapPositions[slot] - 1;
            if (index >= 0) RemoveDormantHeapAt(index);
            RefreshDormantHeapDeadline();
        }

        private void ForgetDormantRival(int slot)
        {
            if (!dormantRivalSlots[slot]) return;
            dormantRivalSlots[slot] = false;
            dormantRivalCount--;
            RemoveDormantRivalFromHeap(slot);
        }

        // A vehicle warp/teleport may cross a virtual actor's whole LOD band.
        // Wake only candidates near the new player location, not all 100 bots.
        private void WakeDormantRivalsNearPlayer(Vector3 position, float now)
        {
            for (int i = 0; i < RivalCount; i++)
            {
                if (!dormantRivalSlots[i] || !rivalSpatialRegistered[i]) continue;
                // On a second warp, keep the old probe due but release its
                // priority before changing its distance or leaving the area.
                if (dormantRivalWakeTimes[i] == float.NegativeInfinity)
                    ScheduleDormantRival(i, 0f);
                float square = (rivalSpatialPositions[i] - position).sqrMagnitude;
                if (square >= 530f * 530f) continue;
                AarisOfflineRival bot = rivals[i];
                if (bot == null || !bot.IsAlive) continue;
                bot.ForceDormantProximityProbe();
                // After a warp, resolve new close contacts ahead of any
                // overdue distant work. The actual tick still uses now.
                if (AarisOfflineRival.RequiresFrameMotion(square))
                {
                    arrivalDistanceSq[i] = square;
                    ScheduleDormantRival(i, float.NegativeInfinity);
                }
                else if (NeedsEarlierWake(i, now)) ScheduleDormantRival(i, now);
            }
        }

        // A new pan or warp can promote a sleeper, but must never move an
        // overdue turn to the back of a busy queue on every rendered frame.
        private bool NeedsEarlierWake(int slot, float now) =>
            dormantRivalHeapPositions[slot] == 0 || now < dormantRivalWakeTimes[slot];

        internal void RegisterDormantRival(int slot, AarisOfflineRival bot, bool dormant)
        {
            if (slot < 0 || slot >= RivalCount || rivals[slot] != bot) return;
            if (dormantRivalSlots[slot] == dormant)
            {
                if (dormant) ScheduleDormantRival(slot,
                    bot.NextDormantWakeTime);
                return;
            }
            dormantRivalSlots[slot] = dormant;
            dormantRivalCount += dormant ? 1 : -1;
            if (dormant)
                ScheduleDormantRival(slot, bot.NextDormantWakeTime);
            else
                RemoveDormantRivalFromHeap(slot);
        }

        public void TickDormantRivals(float now)
        {
            if (dormantRivalCount != 0 && now >= nextDormantSweepAt &&
                player != null && CanEngage)
                TickDormantRivals(now, player.position);
        }

        private void TickDormantRivals(float now, Vector3 playerPosition)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using var aiProfilerScope = k_DormantScan.Auto();
#endif
            if (dormantRivalCount == 0 || now < nextDormantSweepAt) return;
            // Pop only due actors. Every rival keeps its original deadline;
            // the heap replaces a full 100-slot roster scan with O(log 100)
            // rescheduling and performs no allocation or Unity search.
            int processed = 0, turns = 0;
            // A fast phone can become overloaded mid-match. Share the same
            // frame-stable signal as streaming while keeping roster size and
            // the deadlines for active fighters independent of presentation.
            // The first encounter can precede the pressure detector. A new
            // group of close contacts gets a time slice on every device.
            bool budgeted = AarisMobileStreamingFrameGate.PaceOptionalWork ||
                nextDormantSweepAt == float.NegativeInfinity;
            int turnLimit = RivalCount;
            float catchupMs = 5f, normalMs = 1f;
#if UNITY_ANDROID && !UNITY_EDITOR
            // A single late present should not be followed by a burst of
            // 30 full AI turns, even on phones outside the low-memory profile.
            float frameSeconds = Time.smoothDeltaTime;
            turnLimit = AarisOfflineRival.DormantTurnLimit(RivalCount, frameSeconds);
            // Give late sleepers up to 15% of a frame for catch-up, capped at
            // 5 ms even after a large stall. Never stretch the budget to match
            // the hitch itself. A started simulation step runs to completion.
            catchupMs = Mathf.Clamp(frameSeconds * 150f, 1f, 5f);
            // Swipes and drop transitions share their frame with camera
            // sweeps. Keep overdue distant actors in the same fair heap, but
            // avoid borrowing a full catch-up slice during the gesture.
            bool checkedCatchup = budgeted && AarisMobileStreamingFrameGate.IsInteractionFrame;
            if (checkedCatchup)
            {
                normalMs = .65f;
                catchupMs = Mathf.Clamp(catchupMs, normalMs, 1.2f);
            }
#endif
            long start = budgeted ? AarisMobileStreamingFrameGate.Timestamp() : 0;
            while (dormantRivalHeapCount != 0 && processed < RivalCount)
            {
                // Camera cuts and late frames can make all sleepers due together.
                // Leave overdue entries in deadline order. Active combatants run separately.
                int slot = dormantRivalHeap[0];
                float wakeAt = dormantRivalWakeTimes[slot];
                if (wakeAt > now) break;
                if (turns >= turnLimit && !ReferenceEquals(rivals[slot], null) &&
                    rivals[slot].DormantSimulationDue(now)) break;
                // A camera probe can reactivate a visual without advancing
                // simulation. Charge its elapsed time too, while keeping the
                // turn quota separate and close warp contacts first.
                if (budgeted)
                {
                    if (processed >= 32) break;
                    // A promoted contact still goes first and gets the
                    // catch-up allowance. Charge its actual cost before
                    // waking the next controller, including during a warp.
                    if (processed != 0)
                    {
                        bool canCatchUp = processed < 8 && now - wakeAt >= .12f;
                        float spent = AarisMobileStreamingFrameGate.ElapsedMs(start);
#if UNITY_ANDROID && !UNITY_EDITOR
                        // Streamers run first. Check contention only when an
                        // overdue turn would actually spend extra time. Use
                        // one third of the extra allowance on each busy frame
                        // so a long input or loading burst still makes steady
                        // progress without a periodic full catch-up spike.
                        if (canCatchUp && !checkedCatchup && spent >= 1f && spent < catchupMs)
                        {
                            checkedCatchup = true;
                            if (AarisMobileStreamingFrameGate.LateFrameBusy)
                                catchupMs = 1f + (catchupMs - 1f) / 3f;
                        }
#endif
                        if (spent >= (canCatchUp ? catchupMs : normalMs)) break;
                    }
                }
                RemoveDormantHeapAt(0);
                processed++;
                if (!dormantRivalSlots[slot]) continue;
                AarisOfflineRival bot = rivals[slot];
                // A sleeping slot's deadline is managed state. Avoid Unity's
                // native object-liveness checks (including Health) until due.
                // OnDied/OnDestroy unregister normally; a missed teardown is
                // still cleaned at the existing wake deadline.
                if (ReferenceEquals(bot, null))
                {
                    ForgetDormantRival(slot);
                    continue;
                }
                // An external transition may have postponed a deadline after
                // its heap snapshot. Do not touch native liveness until the
                // rival's current managed deadline is actually due.
                if (now < bot.NextDormantWakeTime)
                {
                    ScheduleDormantRival(slot, bot.NextDormantWakeTime);
                    continue;
                }
                if (now >= bot.NextDormantWakeTime)
                {
                    if (bot == null || !bot.IsAlive)
                    {
                        ForgetDormantRival(slot);
                        continue;
                    }
                }
                if (bot.DormantSimulationDue(now)) turns++;
                bot.TickDormantFromDirector(now, playerPosition);
                if (dormantRivalSlots[slot])
                    ScheduleDormantRival(slot, bot.NextDormantWakeTime);
            }
            RefreshDormantHeapDeadline();
        }
        private readonly Collider[] spawnHits = new Collider[24];
        // Only used when dense authored cover saturates the normal overlap
        // query; an exhaustive allocating fallback remains for >96 hits.
        private readonly Collider[] crowdedSpawnHits = new Collider[96];
        private readonly System.Random random = new System.Random();
        private Transform player;
        private AarisThirdPersonPlayer playerMotor;
        private Camera cachedRivalCamera;
        private float nextRivalCameraLookup;
        private Camera rivalCameraThisFrame, lastRivalWakeCamera;
        private readonly Plane[] rivalFrustum = new Plane[6];
        private int rivalCameraFrame = -1, rivalFrustumFrame = -1;
        // A sweep can reveal several nearby rivals together. Even when the
        // shared Android budget is idle, spread detailed rig creation across
        // frames. This belongs to the match, not the lifetime of the process.
        private int lastDetailedRigFrame = -1;
        internal bool TryBeginDetailedRig(int frame)
        {
            if (lastDetailedRigFrame == frame) return false;
            lastDetailedRigFrame = frame;
            return true;
        }

        private Quaternion lastRivalWakeRotation;
        private Vector3 lastRivalWakeEye;
        private Matrix4x4 lastRivalWakeProjection;
        private float lastRivalWakeTime;
        private AarisOfflineHealth playerHealth;
        private AarisOfflineDrop drop;
        // Flight component may be attached after this director starts. Limit
        // missing-component native lookups during the cold-start render path.
        private float nextDropComponentRefresh;
        private AarisOfflineMatchEnd matchEnd;
        private AarisNearbyColliders nearbyColliders;
        private AarisWeaponLootWorld rivalLootWorld;
        private float nextLootWorldLookup;
        private Terrain[] terrains;
        // Map tiles are static within a match. Cache their native metadata.
        private struct TerrainProbeMeta
        {
            internal Terrain tile;
            internal TerrainData data;
            internal Vector3 origin, size;
        }
        private TerrainProbeMeta[] terrainProbeMeta;
        private int activeRivals, spawnedRivals;
        private float startedAt, nextSpawn, nextStatusTick;
        private bool started, spawnComplete;
        private Canvas statusCanvas;
        private RectTransform statusSafeRoot;
        private Rect statusSafeArea;
        private Vector2 statusScreenSize;
        private Text status;
        private readonly StringBuilder statusText = new StringBuilder(64);
        private (bool complete, int count, int kills, int target)? shownStatus;
        private Text recentKillFeed;
        private float killFeedClearAt;
        private GameObject playerKillBanner;
        private Text playerKillAnnouncement, playerKillCountLabel;
        private float playerKillBannerClearAt;
        private int playerEliminations;
        private AarisOfflineRival bounty;
        private int bountyNumber;
        private float nextSprintSound, nextShotSound;
        // Only registered, grounded opponents can duel. Damage still goes
        // through the physical or distance-budgeted combat path and real HP.
        internal bool AllowRivalDuel => activeRivals >= 2;
        // One bounded resource lookup per match, not per opponent.
        private bool rivalAssetsResolved;
        private GameObject rivalPrefab;
        private Avatar rivalAvatar;
        private AnimationClip rivalIdle, rivalRun;
        private readonly Dictionary<Material, Material> rivalMaterialCache =
            new Dictionary<Material, Material>();
        // One unused high-quality rig on 3-6 GB Android phones; at most two
        // above 6 GB. A 2 GB phone deliberately keeps the existing destroy
        // path so it does not reserve costly dormant skinning memory.
        private readonly GameObject[] retiredRivalRigPool = new GameObject[2];
        private int retiredRivalRigCount;
        private bool retiredRigPoolingDisabledByMemoryPressure;

        private int RetiredRivalRigCapacity
        {
            get
            {
                if (retiredRigPoolingDisabledByMemoryPressure) return 0;
                int memoryMB = SystemInfo.systemMemorySize;
                return memoryMB >= 6144 ? 2 : memoryMB >= 3072 ? 1 : 0;
            }
        }

        internal GameObject TakeRetiredRivalRig(Transform newParent)
        {
            if (newParent == null) return null;
            while (retiredRivalRigCount > 0)
            {
                int index = --retiredRivalRigCount;
                GameObject rig = retiredRivalRigPool[index];
                retiredRivalRigPool[index] = null;
                if (rig == null) continue;
                // A reused rig retains its fitted LOCAL pose and imported
                // materials; never rescale the same skeleton a second time.
                rig.transform.SetParent(newParent, false);
                rig.SetActive(true);
                return rig;
            }
            return null;
        }

        internal bool RecycleRetiredRivalRig(GameObject rig)
        {
            if (rig == null || retiredRivalRigCount >= RetiredRivalRigCapacity)
                return false;
            // Pool only passive imported FBX visuals. Scripts, physical bodies
            // and active colliders may retain ownership or native simulation
            // state and must follow the old Destroy path instead.
            if (rig.GetComponentInChildren<SkinnedMeshRenderer>(true) == null ||
                rig.GetComponentInChildren<MonoBehaviour>(true) != null ||
                rig.GetComponentInChildren<Rigidbody>(true) != null ||
                rig.GetComponentInChildren<Collider>(true) != null)
                return false;
            rig.SetActive(false);
            rig.transform.SetParent(transform, false);
            retiredRivalRigPool[retiredRivalRigCount++] = rig;
            return true;
        }

        private void ClearRetiredRivalRigPool()
        {
            // A low-memory signal turns off this optional cache until the next
            // match; repeated retirement cannot immediately refill it.
            retiredRigPoolingDisabledByMemoryPressure = true;
            for (int i = 0; i < retiredRivalRigCount; i++)
            {
                GameObject rig = retiredRivalRigPool[i];
                retiredRivalRigPool[i] = null;
                if (rig == null) continue;
                if (Application.isPlaying) Destroy(rig);
                else DestroyImmediate(rig);
            }
            retiredRivalRigCount = 0;
        }
        // Begin visual loading away from the first terrain frames. Only one
        // ResourceRequest is active; no models, materials, LODs or tree counts change.
        private static readonly string[] RivalVisualResourcePaths =
        {
            "AarisCharacters/Primary/TacticalSoldier/TacticalSoldier",
            "AarisCharacters/Primary/RealisticSoldier/RealisticSoldier",
            "AarisCharacters/Primary/Player",
            "AarisCharacters/Kenney/characterMedium"
        };
        private GameObject prewarmedRivalPrefab;
        private string prewarmedRivalPath;
        private bool rivalVisualPrewarmComplete;
        // Android imports only the candidate clip subassets that can be read
        // asynchronously. If a bundled FBX exposes clips only via LoadAll,
        // ResolveRivalAssets retains the exact original fallback behavior.
        private AnimationClip prewarmedRivalIdle, prewarmedRivalRun;

        private IEnumerator PrewarmRivalVisuals()
        {
            // Defer CPU/asset integration until the initial map is visible.
            yield return new WaitForSecondsRealtime(2f);
            for (int i = 0; i < RivalVisualResourcePaths.Length; i++)
            {
                ResourceRequest request;
                while ((request = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<GameObject>(
                           RivalVisualResourcePaths[i], AarisMobileStreamingFrameGate.Work.RivalRig, due: true)) == null)
                    yield return null;
                yield return request;
                GameObject candidate = request.asset as GameObject;
#if UNITY_ANDROID && !UNITY_EDITOR
                // Async completion is NOT the same as a free native frame.
                // Renderer hierarchy inspection can still coincide with a
                // car, settlement or pickup build. Do not throw away a
                // successfully loaded rival while that slot is occupied.
                if (candidate != null)
                    while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.RivalRig, due: true))
                        yield return null;
#endif
                if (HasRenderableRivalPrefab(candidate))
                {
                    prewarmedRivalPrefab = candidate;
                    prewarmedRivalPath = RivalVisualResourcePaths[i];
                    break;
                }
                // Failed fallback attempts also yield a frame.
                yield return null;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            // Keep animation imports off the first rival's spawn frame.
            // The two requests are sequential and low-priority; neither
            // instantiates an Animator nor replaces the original clip fallback.
            const string idlePath = "AarisCharacters/Primary/Animations/idle";
            const string runPath = "AarisCharacters/Primary/Animations/run";
            ResourceRequest idleRequest;
            while ((idleRequest = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<AnimationClip>(idlePath, AarisMobileStreamingFrameGate.Work.RivalRig, due: true)) == null)
                yield return null;
            yield return idleRequest;
            var idle = idleRequest.asset as AnimationClip;
            if (IsUsableRivalClip(idle)) prewarmedRivalIdle = idle;
            yield return null;
            ResourceRequest runRequest;
            while ((runRequest = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<AnimationClip>(runPath, AarisMobileStreamingFrameGate.Work.RivalRig, due: true)) == null)
                yield return null;
            yield return runRequest;
            var run = runRequest.asset as AnimationClip;
            if (IsUsableRivalClip(run)) prewarmedRivalRun = run;
            yield return null;

            if (!rivalAssetsResolved)
            {
                // The async search has already checked every fallback prefab.
                // Cache its result even when none were valid. Resolve detached
                // Avatars and missing FBX clip subassets in separate slots,
                // before the first native rig or a combat frame can need them.
                rivalPrefab = prewarmedRivalPrefab;
                if (rivalPrefab != null)
                {
                    while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.RivalRig, due: true))
                        yield return null;
                    ResolveRivalAvatar(prewarmedRivalPath);
                    yield return null;
                }
                else WarnMissingRivalPrefab();

                if (prewarmedRivalIdle == null)
                    while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.RivalRig, due: true))
                        yield return null;
                rivalIdle = ResolveRivalClip(prewarmedRivalIdle, idlePath,
                    "AarisCharacters/Kenney/idle");
                yield return null;

                if (prewarmedRivalRun == null)
                    while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.RivalRig, due: true))
                        yield return null;
                rivalRun = ResolveRivalClip(prewarmedRivalRun, runPath,
                    "AarisCharacters/Kenney/run");
                rivalAssetsResolved = true;
            }
#endif
            yield return PrewarmRivalCombatQueries();
            yield return PrewarmRivalHeldWeapons();
            // The first distant contact otherwise pays for both the shared
            // mesh/material and its own renderer during a camera turn.
            yield return null;
#if UNITY_ANDROID && !UNITY_EDITOR
            while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.RivalRig, due: true))
                yield return null;
#endif
            AarisOfflineRival.PrewarmDistantVisual();
            rivalVisualPrewarmComplete = true;
        }

        private static bool IsUsableRivalClip(AnimationClip clip)
        {
            return clip != null && !clip.legacy && clip.humanMotion && clip.length > .02f;
        }

        internal void ResolveRivalAssets(out GameObject prefab, out Avatar avatar,
            out AnimationClip idle, out AnimationClip run)
        {
            if (!rivalAssetsResolved)
            {
                rivalAssetsResolved = true;
                const string primary = "AarisCharacters/Primary/TacticalSoldier/TacticalSoldier";
                string path = prewarmedRivalPrefab != null
                    ? prewarmedRivalPath : primary;
                rivalPrefab = prewarmedRivalPrefab != null
                    ? prewarmedRivalPrefab : Resources.Load<GameObject>(path);
                if (!HasRenderableRivalPrefab(rivalPrefab))
                {
                    path = "AarisCharacters/Primary/RealisticSoldier/RealisticSoldier";
                    rivalPrefab = Resources.Load<GameObject>(path);
                }
                if (!HasRenderableRivalPrefab(rivalPrefab))
                {
                    path = "AarisCharacters/Primary/Player";
                    rivalPrefab = Resources.Load<GameObject>(path);
                }
                if (!HasRenderableRivalPrefab(rivalPrefab))
                {
                    path = "AarisCharacters/Kenney/characterMedium";
                    rivalPrefab = Resources.Load<GameObject>(path);
                }
                if (!HasRenderableRivalPrefab(rivalPrefab))
                    rivalPrefab = null;
                if (rivalPrefab != null) ResolveRivalAvatar(path);
                else WarnMissingRivalPrefab();
                rivalIdle = ResolveRivalClip(prewarmedRivalIdle,
                    "AarisCharacters/Primary/Animations/idle", "AarisCharacters/Kenney/idle");
                rivalRun = ResolveRivalClip(prewarmedRivalRun,
                    "AarisCharacters/Primary/Animations/run", "AarisCharacters/Kenney/run");
            }
            prefab = rivalPrefab;
            avatar = rivalAvatar;
            idle = rivalIdle;
            run = rivalRun;
        }

        private void ResolveRivalAvatar(string path)
        {
            if (path == "AarisCharacters/Primary/TacticalSoldier/TacticalSoldier")
            {
                Avatar normalized = Resources.Load<Avatar>("AarisCharacters/Primary/TacticalSoldier/AarisHeroAvatar");
                if (normalized != null && normalized.isValid && normalized.isHuman)
                { rivalAvatar = normalized; return; }
            }
            Animator animator = rivalPrefab.GetComponentInChildren<Animator>(true);
            Avatar attachedAvatar = animator != null ? animator.avatar : null;
            if (attachedAvatar != null && attachedAvatar.isValid && attachedAvatar.isHuman)
            {
                rivalAvatar = attachedAvatar;
                return;
            }
            foreach (Avatar available in Resources.LoadAll<Avatar>(path))
            {
                if (available == null || !available.isValid || !available.isHuman) continue;
                rivalAvatar = available;
                return;
            }
        }

        private static AnimationClip ResolveRivalClip(AnimationClip prewarmed, string primary, string fallback)
        {
            if (IsUsableRivalClip(prewarmed)) return prewarmed;
            AnimationClip clip = LoadRivalClip(primary);
            return clip != null ? clip : LoadRivalClip(fallback);
        }

        private static void WarnMissingRivalPrefab()
        {
            Debug.LogWarning("Aaris BR: no bundled humanoid model was found.");
        }

        // Prefab assets are not necessarily activeInHierarchy before spawning.
        // Check authored activeSelf ancestry and mesh content only on setup.
        internal static bool HasRenderableRivalPrefab(GameObject source) =>
            TryGetRivalRenderers(source, out _);

        internal static bool TryGetRivalRenderers(GameObject source, out Renderer[] renderers)
        {
            renderers = null;
            if (source == null || !source.activeSelf) return false;
            renderers = source.GetComponentsInChildren<Renderer>(true);
            Transform root = source.transform;
            foreach (Renderer renderer in renderers)
            {
                if (renderer == null || !renderer.enabled ||
                    renderer.forceRenderingOff) continue;
                bool active = true;
                Transform node = renderer.transform;
                while (node != null)
                {
                    if (!node.gameObject.activeSelf) { active = false; break; }
                    if (node == root) break;
                    node = node.parent;
                }
                if (!active) continue;
                if (renderer is SkinnedMeshRenderer skinned &&
                    skinned.sharedMesh != null &&
                    skinned.sharedMesh.vertexCount > 0) return true;
                if (renderer is MeshRenderer meshRenderer)
                {
                    MeshFilter filter = meshRenderer.GetComponent<MeshFilter>();
                    if (filter != null && filter.sharedMesh != null &&
                        filter.sharedMesh.vertexCount > 0) return true;
                }
            }
            return false;
        }

        // Reuse the same main-thread scratch storage for loading and later
        // camera admissions. Only each rig's persistent renderer cache escapes.
        private readonly List<Collider> rigColliders = new List<Collider>(8);
        private readonly List<Rigidbody> rigBodies = new List<Rigidbody>(8);
        private readonly List<Material> rigMaterials = new List<Material>(8);

        internal void PrepareImportedRival(GameObject rig, Renderer[] renderers)
        {
            rig.GetComponentsInChildren(true, rigColliders);
            foreach (Collider collider in rigColliders)
            { collider.enabled = false; Destroy(collider); }
            rigColliders.Clear();
            rig.GetComponentsInChildren(true, rigBodies);
            foreach (Rigidbody body in rigBodies)
            { body.isKinematic = true; body.detectCollisions = false; }
            rigBodies.Clear();
            foreach (Renderer renderer in renderers)
                ApplyRivalMaterials(this, renderer, rigMaterials);
            rigMaterials.Clear();
        }

        private static void ApplyRivalMaterials(AarisOfflineBRDirector owner, Renderer renderer,
            List<Material> materials)
        {
            renderer.GetSharedMaterials(materials);
            bool changed = false;
            for (int i = 0; i < materials.Count; i++)
            {
                Material replacement = owner.CompatibleRivalMaterial(materials[i]);
                if (replacement == materials[i]) continue;
                materials[i] = replacement;
                changed = true;
            }
            if (changed) renderer.SetSharedMaterials(materials);
        }

        private static AnimationClip LoadRivalClip(string path)
        {
            foreach (AnimationClip clip in Resources.LoadAll<AnimationClip>(path))
                if (IsUsableRivalClip(clip))
                    return clip;
            return null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            EnsureForPlayer(FindFirstObjectByType<AarisThirdPersonPlayer>());
        }

        internal static void EnsureForPlayer(AarisThirdPersonPlayer actor)
        {
            if (actor == null) return;
            var director = FindFirstObjectByType<AarisOfflineBRDirector>();
            if (director == null)
            {
                var root = new GameObject("Aaris Offline Battle Royale Director");
                var playerScene = actor.gameObject.scene;
                if (root.scene != playerScene)
                    SceneManager.MoveGameObjectToScene(root, playerScene);
                director = root.AddComponent<AarisOfflineBRDirector>();
            }
            if (director.player == null) director.player = actor.transform;
        }

        private void Awake()
        {
            activeDirector = this;
            Application.lowMemory += ClearRetiredRivalRigPool;
        }

        private void Start()
        {
            if (player == null) { enabled = false; return; }
            playerMotor = player.GetComponent<AarisThirdPersonPlayer>();
            CacheRivalLocomotionProfile();
            playerHealth = player.GetComponent<AarisOfflineHealth>();
            if (playerHealth == null)
                playerHealth = player.gameObject.AddComponent<AarisOfflineHealth>();
            matchEnd = player.GetComponent<AarisOfflineMatchEnd>();
            if (matchEnd == null)
                matchEnd = player.gameObject.AddComponent<AarisOfflineMatchEnd>();
            drop = player.GetComponent<AarisOfflineDrop>();
            terrains = Terrain.activeTerrains;
            CacheTerrainProbeMetadata();
            nearbyColliders = FindFirstObjectByType<AarisNearbyColliders>();
            deathCrates = GetComponent<AarisDeathCrateWorld>();
            if (deathCrates == null) deathCrates = gameObject.AddComponent<AarisDeathCrateWorld>();
            deathCrates.Bind(player);
            rivalGunfire = GetComponent<AarisRivalGunfireVfx>();
            if (rivalGunfire == null) rivalGunfire = gameObject.AddComponent<AarisRivalGunfireVfx>();
            rivalGunfire.Bind(player);
            InitializeTacticalDirector();
            encounterInventory = player.GetComponent<AarisWeaponInventory>();
            encounterHud = player.GetComponent<AarisOfflineTacticalHUD>();
            // One scene scan shared by footsteps and both kinds of bullet impact.
            // Classify the player's existing colliders only after adding health.
            AarisCombatSurfaceResolver.Prewarm(refresh: true);
            AarisCombatImpactPool.Prewarm(player);
            StartCoroutine(PrewarmPassengerModels());
            StartCoroutine(PrewarmRivalVisuals());
        }

        private void Update()
        {
            if (Time.timeScale <= 0f || player == null || playerHealth == null || playerHealth.IsDead ||
                matchEnd == null || matchEnd.IsFinished) return;
            if (drop == null && Time.unscaledTime >= nextDropComponentRefresh)
            {
                nextDropComponentRefresh = Time.unscaledTime + 1f;
                drop = player.GetComponent<AarisOfflineDrop>();
            }
            if (drop == null || !drop.RouteReady) return;
            bool touchdownDue = !spawnComplete && AdvanceFlights(drop.RouteStart, drop.RouteEnd,
                drop.RouteSeconds, drop.TransportSeconds);
            if (!started)
            {
                if (!touchdownDue) return;
                // Don't start the match clock while the first character
                // resource is integrating into Unity on constrained phones.
                if (!rivalVisualPrewarmComplete) return;
                if (deathCrates != null && !deathCrates.Prewarmed) return;
                if (rivalGunfire != null && !rivalGunfire.Prewarmed) return;
                if (!AarisCombatImpactPool.Prewarmed) return;
                Begin();
            }

            float now = Time.time;
            Vector3 playerPosition = player.position;
            if (hasDirectorPlayerPosition &&
                (playerPosition - lastDirectorPlayerPosition).sqrMagnitude >
                    25f * 25f)
                WakeDormantRivalsNearPlayer(playerPosition, now);
            lastDirectorPlayerPosition = playerPosition;
            hasDirectorPlayerPosition = true;
            WakeRivalsOnCameraChange(playerPosition, now);
            // Combat cadence is independent from presentation wake-ups.
            TickDormantRivals(now, playerPosition);
            if (coverSearches.Count != 0)
                ProcessCoverSearch(now, Time.frameCount, AarisMobileStreamingFrameGate.IsInteractionFrame);
            // Drive staged player-attacker selection once per rendered frame.
            // Do not rely on individual bots' staggered 0.35s think ticks.
            if (drop.HasLanded)
            {
                RefreshPlayerAttackers();
                RefreshPriority(now);
            }
            TickMatchPacing(now);
            if (drop.HasLanded && now >= nextSprintSound && playerMotor != null && !playerMotor.IsInAir &&
                playerMotor.PlanarSpeed > playerMotor.JogSpeedMetresPerSecond + .25f &&
                (pacingPlayerCombat == null || pacingPlayerCombat.MovementStance == AarisBattleActions.PlayerStance.Standing))
            {
                nextSprintSound = now + .34f;
                ReportPlayerNoise(playerPosition, 5.5f);
            }
            if (!spawnComplete && Time.time >= nextSpawn && touchdownDue &&
                CanAttemptRivalSpawn())
            {
                int slot = landingSlot;
                if (!populatedSlots[slot]) TrySpawnSlot(slot);
                spawnComplete = spawnedRivals == RivalCount;
            }

            if (!drop.HasLanded) return;
            if (bounty == null && activeRivals > 0) AcquireBounty();
            if (Time.time >= nextStatusTick)
            {
                nextStatusTick = Time.time + .25f;
                RefreshStatus();
                if (recentKillFeed != null && recentKillFeed.gameObject.activeSelf &&
                    Time.time >= killFeedClearAt)
                    recentKillFeed.gameObject.SetActive(false);
                if (playerKillBanner != null && playerKillBanner.activeSelf &&
                    Time.time >= playerKillBannerClearAt)
                    playerKillBanner.SetActive(false);
            }
        }

        // Admit at most one touchdown per frame. Keep the displayed pilot
        // at the same pad until its native resources have a budget slot.
        private bool CanAttemptRivalSpawn()
        {
            if ((uint)landingSlot >= RivalCount || populatedSlots[landingSlot]) return false;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (rivalHeadQueries[landingSlot] == null)
            {
                // Reserve a separate frame for the query. A denial retries
                // the same index. Even a successful allocation must yield
                // before the actor and its receiver can be constructed.
                PrepareRivalQuery(landingSlot);
                return false;
            }
            if (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                    AarisMobileStreamingFrameGate.Work.RivalProxy, due: true))
            {
                nextSpawn = Time.time + .04f;
                return false;
            }
#endif
            return true;
        }

        private void Begin()
        {
            started = true;
            startedAt = Time.time;
            ResetTacticalForNewMatch();
            nextSpawn = nextStatusTick = Time.time;
            terrains = Terrain.activeTerrains;
            CacheTerrainProbeMetadata();
            CreateStatus();
            RefreshStatus();
        }

        private void TrySpawnSlot(int index)
        {
            if (index < 0 || index >= RivalCount || populatedSlots[index]) return;
            if (index >= plannedFlights || transportClock < flights[index].landAt ||
                !CheckLanding(index)) return;
            Vector3 point = flights[index].destination;
#if UNITY_ANDROID && !UNITY_EDITOR
            long admissionStarted = AarisMobileStreamingFrameGate.Timestamp();
#endif
            var actor = new GameObject("Aaris Offline Rival " + (index + 1));
            actor.transform.SetPositionAndRotation(point, flights[index].heading);
            var health = actor.AddComponent<AarisOfflineHealth>();
            var rival = actor.AddComponent<AarisOfflineRival>();
            rival.Initialize(this, health, player, playerHealth, index);
            rivals[index] = rival;
            TrackRivalPosition(index, rival, point);
            populatedSlots[index] = true;
            activeRivals++;
            spawnedRivals++;
#if UNITY_ANDROID && !UNITY_EDITOR
            AarisMobileStreamingFrameGate.RecordMeasuredWork(
                AarisMobileStreamingFrameGate.Work.RivalProxy, admissionStarted);
#endif
        }

        private void CacheTerrainProbeMetadata()
        {
            if (terrains == null)
            {
                terrainProbeMeta = null;
                return;
            }
            terrainProbeMeta = new TerrainProbeMeta[terrains.Length];
            for (int i = 0; i < terrains.Length; i++)
            {
                Terrain tile = terrains[i];
                if (tile == null) continue;
                TerrainData data = tile.terrainData;
                if (data == null) continue;
                terrainProbeMeta[i] = new TerrainProbeMeta
                {
                    tile = tile, data = data,
                    origin = tile.transform.position, size = data.size
                };
            }
        }

        private bool TryGetGround(float x, float z, out float height, float margin = 2f) =>
            TrySampleIsland(x, z, out height, margin, true);

        private bool TrySampleIsland(float x, float z, out float height, float margin, bool walkable)
        {
            height = 0f;
            if (terrainProbeMeta == null || terrainProbeMeta.Length == 0)
                return false;
            for (int i = 0; i < terrainProbeMeta.Length; i++)
            {
                TerrainProbeMeta meta = terrainProbeMeta[i];
                Vector3 origin = meta.origin, size = meta.size;
                if (x < origin.x + margin || x > origin.x + size.x - margin ||
                    z < origin.z + margin || z > origin.z + size.z - margin) continue;
                Terrain tile = meta.tile;
                TerrainData data = meta.data;
                if (tile == null || data == null) continue;
                float u = (x - origin.x) / size.x;
                float v = (z - origin.z) / size.z;
                // Slope, ocean and native height sampling stay authoritative.
                if (walkable && data.GetInterpolatedNormal(u, v).y < 0.78f) continue;
                height = origin.y + tile.SampleHeight(new Vector3(x, 0f, z));
                if (!walkable || height > OceanCutoff) return true;
            }
            return false;
        }

        private bool SpawnClear(Vector3 point)
        {
            Vector3 low = point + Vector3.up * 0.36f;
            Vector3 high = point + Vector3.up * 1.50f;
            if (nearbyColliders != null &&
                nearbyColliders.HasPotentialInactiveObstacle(
                    point + Vector3.up * 0.90f,
                    new Vector3(0.38f, 0.90f, 0.38f), Quaternion.identity))
                return false;
            int count = Physics.OverlapCapsuleNonAlloc(low, high, 0.34f,
                spawnHits, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            Collider[] hits = spawnHits;
            if (count >= spawnHits.Length)
            {
                // NonAlloc returns an unordered, potentially incomplete set
                // at capacity. A larger reusable query avoids allocating in
                // ordinary crowded settlements but never ignores blockers.
                if (AarisPhysicsHitBuffer.ContainsNonTerrain(hits, count)) return false;
                hits = crowdedSpawnHits;
                count = Physics.OverlapCapsuleNonAlloc(low, high, 0.34f,
                    crowdedSpawnHits, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore);
                if (count >= crowdedSpawnHits.Length)
                {
                    if (AarisPhysicsHitBuffer.ContainsNonTerrain(hits, count)) return false;
                    hits = Physics.OverlapCapsule(low, high, 0.34f,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                    count = hits.Length;
                }
            }
            return !AarisPhysicsHitBuffer.ContainsNonTerrain(hits, count);
        }

        private Camera RivalCameraForFrame()
        {
            int frame = Time.frameCount;
#if UNITY_EDITOR
            // Edit-mode QA can set a camera pose between synchronous calls.
            if (!Application.isPlaying)
            {
                rivalCameraFrame = -1;
                rivalFrustumFrame = -1;
            }
#endif
            if (rivalCameraFrame == frame)
                return rivalCameraThisFrame;
            rivalCameraFrame = frame;
            if (playerMotor != null)
                cachedRivalCamera = playerMotor.AimCamera;
            else if (Time.unscaledTime >= nextRivalCameraLookup)
            {
                nextRivalCameraLookup = Time.unscaledTime + 0.5f;
                Camera liveMain = Camera.main;
                if (liveMain != null && liveMain.isActiveAndEnabled)
                    cachedRivalCamera = liveMain;
                else if (cachedRivalCamera == null || !cachedRivalCamera.isActiveAndEnabled)
                    cachedRivalCamera = player != null
                        ? player.GetComponentInChildren<Camera>(true) : null;
            }
            rivalCameraThisFrame = cachedRivalCamera != null &&
                cachedRivalCamera.isActiveAndEnabled ? cachedRivalCamera : null;
            return rivalCameraThisFrame;
        }

        internal bool IsDistantRivalOnScreen(Vector3 position)
        {
            Camera camera = RivalCameraForFrame();
            if (ReferenceEquals(camera, null)) return false;
            if (rivalFrustumFrame != rivalCameraFrame)
            {
                GeometryUtility.CalculateFrustumPlanes(camera, rivalFrustum);
                rivalFrustumFrame = rivalCameraFrame;
            }
            return RivalIntersectsFrustum(position);
        }

        private bool RivalIntersectsFrustum(Vector3 position)
        {
            // Use world-space padding for the actual silhouette. A percentage
            // of the viewport previously admitted meters of empty space at 485m.
            Vector3 center = position + Vector3.up * 0.95f;
            for (int i = 0; i < rivalFrustum.Length; i++)
            {
                Plane plane = rivalFrustum[i];
                float margin = i == 5 ? 2f : 1.2f; // Unity orders the far plane last.
                if (Vector3.Dot(plane.normal, center) + plane.distance < -margin)
                    return false;
            }
            return true;
        }


        // The normal eight-degree pan threshold covers most of a 6x lens.
        // Wake sooner in a narrow view, including when the opponent was just
        // off screen. Use the projection already fetched for this frame.
        internal static float WakeRotationDot(float verticalScale)
        {
            if (verticalScale >= 9f) return .9999756f; // 0.8 degrees on a 6x
            if (verticalScale >= 6f) return .9999356f; // 1.3 degrees on a 4x
            if (verticalScale >= 3f) return .9996573f; // three degrees
            return .997564f;
        }

        internal static bool ScopedEyeMoved(float verticalScale, Vector3 eye, Vector3 previous)
        {
            // A sidestep or shoulder retraction can expose a target without
            // changing either orientation or lens. Stay inside the existing
            // 1.2 m frustum padding while ignoring breathing and tiny jitter.
            return verticalScale >= 3f && (eye - previous).sqrMagnitude >= 1f;
        }

        // Coalesce small lens changes for 50 ms after a scan. A turn, a camera
        // swap, a projection cut or a change to another matrix entry still
        // invalidates it. Every requested actor tests the live frustum.
        internal static bool SameWakeProjection(Matrix4x4 view, Matrix4x4 scheduled, float elapsed)
        {
            float tolerance = elapsed >= 0f && elapsed < .05f ? .4f : .01f;
            if (Mathf.Abs(view.m00 - scheduled.m00) > tolerance * Mathf.Abs(scheduled.m00) ||
                Mathf.Abs(view.m11 - scheduled.m11) > tolerance * Mathf.Abs(scheduled.m11))
                return false;
            view.m00 = scheduled.m00;
            view.m11 = scheduled.m11;
            return view == scheduled;
        }

        private void WakeRivalsOnCameraChange(Vector3 playerPosition, float now)
        {
            if (activeRivals == 0) return;
            Camera camera = RivalCameraForFrame();
            bool hasCamera = !ReferenceEquals(camera, null);
            Quaternion rotation = Quaternion.identity;
            Vector3 eye = default;
            if (hasCamera) camera.transform.GetPositionAndRotation(out eye, out rotation);
            Matrix4x4 projection = hasCamera ? camera.projectionMatrix : default;
            bool sameView = ReferenceEquals(camera, lastRivalWakeCamera) &&
                (!hasCamera || (SameWakeProjection(projection, lastRivalWakeProjection, now - lastRivalWakeTime) &&
                 !ScopedEyeMoved(projection.m11, eye, lastRivalWakeEye) &&
                 Mathf.Abs(Quaternion.Dot(rotation, lastRivalWakeRotation)) >= WakeRotationDot(projection.m11)));
            if (sameView) return;

            long started = AarisMobilePerfOverlay.BeginSection();
            // Compare with the last scan so small lens changes and pans accumulate.
            lastRivalWakeTime = now;
            lastRivalWakeCamera = camera;
            lastRivalWakeEye = eye;
            lastRivalWakeRotation = rotation;
            lastRivalWakeProjection = projection;
            if (hasCamera)
            {
                GeometryUtility.CalculateFrustumPlanes(camera, rivalFrustum);
                rivalFrustumFrame = rivalCameraFrame;
            }
            // At most 100 cached points, no native Transform reads. Process
            // the current view immediately. A queued job for the previous
            // view could be discarded on every frame of a fast pan.
            const float rangeSqr = AarisOfflineRival.FarVisualDistance *
                AarisOfflineRival.FarVisualDistance;
            for (int i = 0; i < RivalCount; i++)
            {
                if (!rivalSpatialRegistered[i]) continue;
                Vector3 position = rivalSpatialPositions[i];
                if ((position - playerPosition).sqrMagnitude >= rangeSqr) continue;
                bool relevant = hasCamera && RivalIntersectsFrustum(position);
                if (rivals[i].RequestCameraProbe(relevant, now) && NeedsEarlierWake(i, now))
                    ScheduleDormantRival(i, now);
            }
            AarisMobilePerfOverlay.EndSection(started, AarisMobilePerfOverlay.Section.CameraWake);
        }

        internal bool TryVirtualGround(float x, float z, out float height)
        {
            // The spawn margin must not become a four-metre gap between tiles.
            return TryGetGround(x, z, out height, margin: 0f);
        }

        internal void EnsureRivalArchitecturalSupport(Vector3 feet, Vector3 travel)
        {
            if (nearbyColliders == null) return;
            nearbyColliders.EnsureArchitecturalSupport(feet, travel);
            nearbyColliders.EnsureRivalPierSupport(feet, travel);
        }

        internal bool TryPatrolCorners(Vector3 feet, Vector3 goal, float hand,
            out Vector3 first, out Vector3 last)
        {
            first = last = default;
            return nearbyColliders != null &&
                nearbyColliders.TryPatrolCorners(feet, goal, hand, out first, out last);
        }

        internal bool TryRivalArchitecturalRoute(Vector3 feet, bool preferUpperFloor,
            out AarisArchitecturalTraversal traversal, out int route, out int point, out int direction)
        {
            traversal = null; route = point = -1; direction = 0;
            if (nearbyColliders == null) return false;
            AarisArchitecturalTraversal rejected = null;
            int rejectedRoute = -1, rejectedPoint = -1;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (!nearbyColliders.TryFindArchitecturalRoute(feet, preferUpperFloor,
                    out traversal, out route, out point, out direction,
                    rejected, rejectedRoute, rejectedPoint)) break;
                Vector3 approach = traversal.Point(route, point) - feet;
                approach.y = 0f;
                // A nearby waypoint on the opposite side of a wall is not a
                // route. Try one alternate endpoint before the bounded search
                // gives way to ordinary cover avoidance for this think cycle.
                if (approach.sqrMagnitude <= .01f ||
                    TryVirtualSupportedMove(feet, approach, out _)) return true;
                rejected = traversal; rejectedRoute = route; rejectedPoint = point;
            }
            traversal = null;
            return false;
        }

        internal bool TryRivalArchitecturalVault(Vector3 feet, Vector3 heading, int slot, float now,
            out AarisArchitecturalTraversal traversal, out int link, out bool fromInside)
        {
            traversal = null; link = -1; fromInside = false;
            if (nearbyColliders == null) return false;
            AarisArchitecturalTraversal rejected = null; int rejectedLink = -1; bool rejectedInside = false;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (!nearbyColliders.TryFindArchitecturalVault(feet, heading, slot, now,
                    out traversal, out link, out fromInside, rejected, rejectedLink, rejectedInside)) break;
                if (traversal.TryGetPreparedVault(link, fromInside, out Vector3 start, out _, out _))
                {
                    Vector3 approach = start - feet; approach.y = 0;
                    if (approach.sqrMagnitude <= .01f || TryVirtualSupportedMove(feet, approach, out _)) return true;
                }
                rejected = traversal; rejectedLink = link; rejectedInside = fromInside;
            }
            traversal = null; link = -1; return false;
        }

        internal bool TryClaimGroundVaultAdmission()
        {
#if UNITY_EDITOR
            // The isolated native fixture runs synchronously without rendered frames.
            if (!Application.isPlaying) return true;
#endif
            if (vaultAdmissionFrame != Time.frameCount)
            { vaultAdmissionFrame = Time.frameCount; vaultAdmissionsThisFrame = 0; }
            if (vaultAdmissionsThisFrame >= 2) return false;
            vaultAdmissionsThisFrame++; return true;
        }

        internal bool TryRivalVaultSupport(Vector3 feet, out float support, bool wholeFootprint = false,
            float maximumDrop = .30f)
        {
            support = float.NegativeInfinity;
            if (nearbyColliders == null) return false;
            for (int i = 0; i < (wholeFootprint ? 5 : 1); i++)
            {
                Vector3 point = feet + VaultFootprintOffset(i);
                float terrain = TryVirtualGround(point.x, point.z, out float sampled) ? sampled : float.NegativeInfinity;
                if (!nearbyColliders.TryArchitecturalVaultSupport(point, terrain, out float current, .16f, maximumDrop)) return false;
                if (i == 0) support = current;
                else if (Mathf.Abs(current - support) > .09f) return false;
            }
            return true;
        }

        internal bool RivalVaultSegmentClear(Vector3 from, Vector3 to, float stepSeconds,
            float supportContactY = float.NegativeInfinity)
        {
            if (nearbyColliders == null || stepSeconds < 0 || stepSeconds > .0201f ||
                !nearbyColliders.ArchitecturalVaultSegmentClear(from, to,
                    21.5f * stepSeconds * stepSeconds * .125f, supportContactY)) return false;
            // The authored links have already sampled this fixed terrain in the Editor.
            // Runtime checks still reject ocean, holes in the terrain index and changed
            // ground beneath the real capsule footprint; they never snap an airborne bot.
            for (int i = 0; i < 5; i++)
            {
                Vector3 sample = to + VaultFootprintOffset(i);
                if (!TryVirtualGround(sample.x, sample.z, out float ground) || ground > Mathf.Min(from.y, to.y) + .055f)
                    return false;
            }
            return true;
        }

        internal bool RivalVaultArcClear(AarisArchitecturalTraversal.VaultArc arc, int slot,
            out float launchSupport, out float landingSupport)
        {
            launchSupport = landingSupport = float.NegativeInfinity;
            if (!TryRivalVaultSupport(arc.origin, out launchSupport, true) ||
                !TryRivalVaultSupport(arc.destination, out landingSupport, true) ||
                Mathf.Abs(launchSupport - landingSupport) > .251f ||
                arc.origin.y < launchSupport - .055f || arc.origin.y > launchSupport + .15f ||
                Mathf.Abs(arc.destination.y - landingSupport - .08f) > .04f ||
                !IsRivalSpaceClear(arc.destination, slot, .80f)) return false;
            Vector3 previous = arc.origin; float elapsed = 0f;
            for (int segment = 0; segment < 80 && elapsed < arc.duration; segment++)
            {
                float upward = arc.UpSpeedAt(elapsed);
                float speed = Mathf.Sqrt(arc.horizontalVelocity.sqrMagnitude + upward * upward);
                float seconds = Mathf.Min(.02f, .105f / (speed + arc.gravity * .02f));
                float nextTime = Mathf.Min(arc.duration, elapsed + seconds);
                Vector3 next = arc.FeetAt(nextTime);
                float contact = elapsed < arc.duration * .5f ? launchSupport : landingSupport;
                if (!RivalVaultSegmentClear(previous, next, nextTime - elapsed, contact)) return false;
                elapsed = nextTime; previous = next;
            }
            return elapsed >= arc.duration;
        }

        internal bool NativeRivalVaultLandingClear(CharacterController receiver, Vector3 feet)
        {
            if (receiver == null) return false;
            PhysicsScene physics = receiver.gameObject.scene.GetPhysicsScene();
            if (!physics.IsValid()) return false;
            int count = physics.OverlapCapsule(feet + Vector3.up * .31f, feet + Vector3.up * 1.49f,
                .31f, vaultLandingHits, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (count >= vaultLandingHits.Length) return false;
            for (int i = 0; i < count; i++)
            {
                Collider hit = vaultLandingHits[i];
                if (hit == null || hit == receiver) continue;
                if (AarisRivalHitReceiver.TryGetCanonicalSource(hit, out var source) && source == receiver)
                    continue;
                return false;
            }
            return true;
        }

        private static Vector3 VaultFootprintOffset(int i) => i == 1 ? Vector3.right * .27f :
            i == 2 ? Vector3.left * .27f : i == 3 ? Vector3.forward * .27f :
            i == 4 ? Vector3.back * .27f : Vector3.zero;

        internal const float VirtualGroundClearance = .08f;

        internal bool TryVirtualSupportedMove(Vector3 from, Vector3 displacement, out Vector3 result)
            => ResolveVirtualSupportedMove(from, displacement, out result, null, out _);

        internal bool TryVirtualMotionPath(Vector3 from, Vector3 displacement,
            Vector3[] points, out int pointCount, out Vector3 result)
            => ResolveVirtualSupportedMove(from, displacement, out result, points, out pointCount);

        private bool ResolveVirtualSupportedMove(Vector3 from, Vector3 displacement,
            out Vector3 result, Vector3[] points, out int pointCount)
        {
            result = from;
            pointCount = 0;
            displacement.y = 0f;
            float distance = displacement.magnitude;
            if (distance > 17f * .36f || float.IsNaN(distance)) return false;
            bool empty = false;
            bool architecture = nearbyColliders != null &&
                nearbyColliders.ProbeArchitecturalGeometryAlong(from, displacement, out empty);
            bool pier = nearbyColliders != null && nearbyColliders.HasRivalPierAlong(from, displacement);
            if (!architecture && !pier && points == null)
            {
                // For horizontal steps >= .72 m the steering box stops at
                // the endpoint. The empty architecture probe encloses both
                // it and the sweep (.45 vs .36/.31 m, Y -.65..2.15 vs 0..1.8).
                // Bound coordinates well beyond the island so float rounding
                // stays inside that margin. Short steps can look past the end.
                bool covered = empty && distance >= .72f && Mathf.Abs(from.x) <= 4096f &&
                    Mathf.Abs(from.z) <= 4096f && Mathf.Abs(from.y) <= 4096f;
                if (!covered)
                {
                    if (WouldCrossInactiveCover(from, displacement, includeActive: true)) return false;
                }
                // Ground, slope and intermediate support still apply.
                Vector3 next = from + displacement;
                if (!TryVirtualGround(next.x, next.z, out float ground)) return false;
                next.y = ground + VirtualGroundClearance;
                if (Mathf.Abs(next.y - from.y) > .28f + distance * .90f) return false;
                if (distance > .72f)
                {
                    Vector3 middle = from + displacement * .5f;
                    if (!TryVirtualGround(middle.x, middle.z, out float middleGround) ||
                        Mathf.Abs(middleGround + VirtualGroundClearance - from.y) > .28f + distance * .45f ||
                        Mathf.Abs(next.y - middleGround - VirtualGroundClearance) > .28f + distance * .45f) return false;
                }
                result = next;
                return true;
            }
            int steps = Mathf.Max(1, Mathf.CeilToInt(distance / .24f));
            if (steps > 26 || points != null && points.Length < steps + 1) return false;
            // A visible runner can visit the same grid cell twice per sample.
            // Prove the whole outdoor corridor empty once. Any possible hit
            // retains the exact per-step sweeps, including padded steering.
            bool openCorridor = !architecture && !pier && steps >= 3 &&
                VirtualCorridorEmpty(from, displacement, steps);
            bool shareGrid = architecture && steps >= 3;
            var corridor = shareGrid
                ? nearbyColliders.CollectMovementCorridor(from, displacement, steps) : default;
            if (points != null) points[pointCount++] = from;
            Vector3 step = displacement / steps;
            Vector3 current = from;
            for (int i = 0; i < steps; i++)
            {
                Vector3 desired = current + step;
                if (!TryVirtualGround(desired.x, desired.z, out float ground))
                    ground = current.y - 100f;
                if (architecture)
                {
                    bool supported = shareGrid
                        ? nearbyColliders.ResolveCorridorStep(current, desired, ground, in corridor, out current)
                        : nearbyColliders.TryResolveArchitecturalStep(current, desired, ground, out current);
                    if (!supported) return false;
                }
                else
                {
                    bool atPier = pier && nearbyColliders.HasRivalPierAlong(current, step);
                    if (atPier && nearbyColliders.TryRivalPierHeight(desired, out float deck))
                        ground = Mathf.Max(ground, deck);
                    desired.y = ground + VirtualGroundClearance;
                    if (desired.y > current.y + .28f || desired.y < current.y - .42f) return false;
                    if (atPier)
                    {
                        if (!nearbyColliders.IsRivalPierStepClear(current, desired)) return false;
                    }
                    else if (!openCorridor &&
                        WouldCrossInactiveCover(current, desired - current, includeActive: true)) return false;
                    current = desired;
                }
                if (points != null) points[pointCount++] = current;
            }
            result = current;
            return true;
        }

        private bool VirtualCorridorEmpty(Vector3 from, Vector3 travel, int steps)
        {
            if (nearbyColliders == null) return true;
            // Each accepted outdoor sample rises <= .28 m or drops <= .42 m.
            // Enclose every possible chest, .72 m look-ahead in any direction,
            // and the larger .36 x .90 x .36 steering half-box. Add 2 cm for
            // accumulated coordinate rounding at the island boundary.
            const float padding = .72f + .02f;
            Vector3 halfTravel = travel * .5f;
            Vector3 extent = new Vector3(Mathf.Abs(halfTravel.x) + padding + .36f,
                .42f * steps + padding + .90f, Mathf.Abs(halfTravel.z) + padding + .36f);
            return !nearbyColliders.HasPotentialInactiveObstacle(
                from + halfTravel + Vector3.up * .9f, extent, Quaternion.identity, includeActive: true);
        }

        internal bool WouldCrossInactiveCover(Vector3 from, Vector3 displacement,
            bool includeActive = false)
        {
            if (nearbyColliders == null || displacement.sqrMagnitude < 0.000001f)
                return false;
            // Vector3.normalized and Vector3.magnitude each compute a
            // square root. Reuse one magnitude while retaining the exact
            // Normalize epsilon and 0.72m look-ahead policy.
            float distance = displacement.magnitude;
            Vector3 heading = distance > 0.00001f
                ? displacement / distance : Vector3.zero;
            Vector3 lookAhead = heading * Mathf.Max(distance, 0.72f);
            Vector3 half = new Vector3(0.36f, 0.90f, 0.36f);
            Vector3 chest = Vector3.up * 0.9f;
            if (includeActive)
            {
                // A .72m look-ahead box alone misses thin walls immediately
                // beyond the starting capsule on a short time-sliced step.
                // Cover the whole ACTUAL movement volume before retaining the
                // original padded steering probes below. Match the physical
                // receiver's .31m radius: using the extra .05m steering padding
                // at the start would trap an otherwise clear capsule beside a
                // wall, including when its chosen tangent moves away from it.
                if (distance > 17f * 0.36f) return true;
                Vector3 halfTravel = displacement * 0.5f;
                Vector3 sweptHalf = new Vector3(
                    0.31f + Mathf.Abs(halfTravel.x),
                    0.90f + Mathf.Abs(halfTravel.y),
                    0.31f + Mathf.Abs(halfTravel.z));
                if (nearbyColliders.HasPotentialInactiveObstacle(
                    from + halfTravel + chest, sweptHalf, Quaternion.identity,
                    includeActive: true)) return true;
            }
            if (nearbyColliders.HasPotentialInactiveObstacle(from + lookAhead + chest,
                half, Quaternion.identity, includeActive)) return true;
            // Virtual movement already checked the entire swept .31m footprint
            // above and the padded endpoint. An extra .36m intermediate probe
            // rejects a valid tangent when a bot starts beside a thin wall.
            if (includeActive) return false;
            // Long time-sliced steps must not tunnel through disabled thin cover.
            // Probe the indexed obstacle grid, never allocate or wake PhysX.
            if (distance <= 0.72f) return false;
            const float stride = 0.36f;
            int steps = Mathf.CeilToInt(distance / stride);
            if (steps > 17) return true; // An untested teleport is unsafe.
            for (int step = 1; step < steps; step++)
                if (nearbyColliders.HasPotentialInactiveObstacle(
                    from + heading * (distance * step / steps) + chest,
                    half, Quaternion.identity, includeActive)) return true;
            return false;
        }

        // Real PhysX rays cannot see static cover disabled by the Android
        // collider streamer. Query the existing indexed geometry only when
        // a physical target is otherwise clear; no extra Raycast or allocation.
        internal bool TryRivalCoverDistance(Ray ray, float distance, out float hitDistance)
        {
            hitDistance = 0f;
            return nearbyColliders != null && nearbyColliders.TryGetInactiveCoverHit(ray, distance,
                checkPendingActivation: true, out hitDistance);
        }

        internal bool HasInactiveRivalShotCover(Ray ray, float distance)
        {
            return nearbyColliders != null && distance > 0f &&
                nearbyColliders.TryGetInactiveCoverHit(ray, distance, out _);
        }

        // Distant math combat cannot rely on PhysX TerrainColliders: remote
        // actors have no physics bodies, and the static obstacle grid tracks
        // authored building cover rather than sculpted ground. Sample terrain
        // only on scheduled virtual shot attempts, never on frame updates.
        // The 3m spacing resolves normal terrain heightmap features across
        // <=80m tactical firing range with at most 31 interior probes.
        private bool HasTerrainCoverOnVirtualShot(
            Vector3 origin, Vector3 path, float length)
        {
            if (terrainProbeMeta == null || terrainProbeMeta.Length == 0)
                return false;
            int segments = Mathf.Max(1, Mathf.CeilToInt(length / 3f));
            // Preserve <=3m terrain sampling at the longer rifle range. Very
            // steep/long rays fail closed instead of silently coarsening cover.
            if (segments > 32) return true;
            for (int step = 1; step < segments; step++)
            {
                float fraction = (float)step / segments;
                float x = origin.x + path.x * fraction;
                float z = origin.z + path.z * fraction;
                float shotY = origin.y + path.y * fraction;
                for (int i = 0; i < terrainProbeMeta.Length; i++)
                {
                    TerrainProbeMeta meta = terrainProbeMeta[i];
                    // Reject non-overlapping tiles before Unity object
                    // liveness checks on each of up to 31 interior samples.
                    if (x < meta.origin.x || x > meta.origin.x + meta.size.x ||
                        z < meta.origin.z || z > meta.origin.z + meta.size.z ||
                        meta.size.x <= 0f || meta.size.z <= 0f ||
                        meta.tile == null || meta.data == null)
                        continue;
                    float u = (x - meta.origin.x) / meta.size.x;
                    float v = (z - meta.origin.z) / meta.size.z;
                    // Include steep ridges: TryGetGround excludes those for
                    // walking, but a hill must still stop a virtual bullet.
                    float groundY = meta.origin.y +
                        meta.data.GetInterpolatedHeight(u, v);
                    if (groundY > shotY + 0.12f) return true;
                    break;
                }
            }
            return false;
        }

        internal bool IsVirtualShotBlocked(Vector3 from, Vector3 to)
        {
            Vector3 origin = from + Vector3.up * 1.28f;
            Vector3 path = to + Vector3.up * 1.07f - origin;
            float length = path.magnitude;
            // Degenerate rays cannot authorize remote damage.
            if (length <= 0.001f) return true;
            if (nearbyColliders != null && nearbyColliders.HasStreamedShotCover(
                new Ray(origin, path / length), length)) return true;
            return HasTerrainCoverOnVirtualShot(origin, path, length);
        }

        public bool TryGetBounty(out Vector3 position, out int number)
        {
            position = default;
            number = 0;
            if (!CanEngage || bounty == null || !bounty.IsAlive) return false;
            position = bounty.transform.position;
            number = bountyNumber;
            return true;
        }

        private void AcquireBounty()
        {
            if (bounty != null) return;
            // Compare real arrivals, even when they land out of seat order.
            if (!spawnComplete && bountyNumber == 0 && spawnedRivals < OpeningEncounterRivals) return;
            SelectNearestBounty();
        }

        private void SelectNearestBounty()
        {
            if (!CanEngage || player == null) return;
            // Only reconsider a living target on a player kill. A crossing
            // patrol must not pull the marker away between eliminations.
            Vector3 here = player.position;
            float best = float.PositiveInfinity;
            AarisOfflineRival nearest = null;
            for (int i = 0; i < rivals.Length; i++)
            {
                var candidate = rivals[i];
                if (candidate == null || !candidate.IsAlive) continue;
                float score = (candidate.transform.position - here).sqrMagnitude;
                if (score >= best) continue;
                best = score;
                nearest = candidate;
            }
            if (nearest == null || nearest == bounty) return;
            bounty = nearest;
            bountyNumber++;
            nextStatusTick = 0f;
            AarisTacticalAwareness.WakeBountyDisplay();
            AarisAudioDirector.TargetAcquired(here);
        }

        internal void ReportPlayerNoise(Vector3 origin, float range)
        {
            if (!CanEngage || !rivalBucketsInitialized) return;
            float now = Time.time;
            bool loud = range > 6f;
            if (loud)
            {
                if (now < nextShotSound) return;
                nextShotSound = now + .12f;
            }
            float rangeSquared = range * range;
            int endX = RivalCell(origin.x + range), endZ = RivalCell(origin.z + range);
            for (int x = RivalCell(origin.x - range); x <= endX; x++)
                for (int z = RivalCell(origin.z - range); z <= endZ; z++)
                {
                    long key = RivalCellKey(x, z);
                    for (int i = rivalBucketHeads[RivalBucket(x, z)]; i >= 0; i = rivalSpatialNext[i])
                    {
                        if (rivalSpatialKeys[i] != key || !rivalSpatialRegistered[i]) continue;
                        // A sprint reaches only 5.5 m inside a 110 m cell. Reject by
                        // the managed snapshot before touching Unity objects. HearPlayer
                        // checks health itself, including for other sources of noise.
                        if ((rivalSpatialPositions[i] - origin).sqrMagnitude <= rangeSquared)
                        {
                            var bot = rivals[i];
                            if (bot != null) bot.HearPlayer(origin, now, loud);
                        }
                    }
                }
        }

        private bool IsPlayerKill(GameObject killer)
        {
            return killer != null && player != null &&
                (killer.transform == player || killer.transform.IsChildOf(player));
        }

        internal void ReportRivalElimination(GameObject killer, GameObject victim)
        {
            if (victim == null) return;
            bool localKill = IsPlayerKill(killer);
            bool headshot = victim.TryGetComponent(out AarisOfflineHealth killedHealth) &&
                killedHealth.KillingHeadshot;
            if (AarisTacticalAwareness.NotifyElimination(killer, victim, headshot))
            {
                // Keep the authoritative match summary count; awareness owns
                // the pooled presentation and elimination audio exactly once.
                if (localKill) playerEliminations++;
                return;
            }
            PublishFallbackElimination(killer, victim, localKill, headshot);
        }

        private void EnsureRecentKillFeed()
        {
            if (recentKillFeed == null && statusCanvas != null && status != null)
            {
                var node = new GameObject("Recent elimination",
                    typeof(RectTransform), typeof(Text));
                node.transform.SetParent(statusCanvas.transform, false);
                RectTransform rect = node.GetComponent<RectTransform>();
                rect.anchorMin = rect.anchorMax = new Vector2(.97f, .84f);
                rect.pivot = new Vector2(1f, .5f);
                rect.sizeDelta = new Vector2(520f, 42f);
                recentKillFeed = node.GetComponent<Text>();
                recentKillFeed.font = status.font;
                recentKillFeed.fontSize = 17;
                recentKillFeed.alignment = TextAnchor.MiddleCenter;
                recentKillFeed.color = Color.white;
                recentKillFeed.raycastTarget = false;
                PrewarmFallbackKillFeed();
                recentKillFeed.gameObject.SetActive(false);
            }
        }

        private void ShowPlayerKillConfirmation()
        {
            playerEliminations++;
            bool firstKill = playerEliminations == 1;
            if (playerKillAnnouncement != null)
                playerKillAnnouncement.text = firstKill ? "FIRST KILL" : "ONE MORE KILL";
            if (playerKillCountLabel != null)
                playerKillCountLabel.text = FallbackKillCounts[Mathf.Clamp(playerEliminations, 0, RivalCount)];
            playerKillBannerClearAt = Time.time + 2.35f;
            if (playerKillBanner != null)
            {
                playerKillBanner.SetActive(true);
                playerKillBanner.transform.SetAsLastSibling();
            }
            AarisAudioDirector.PlayerElimination(firstKill,
                player != null ? player.position : Vector3.zero);
        }

        private void EnsurePlayerKillBanner()
        {
            if (playerKillBanner != null || statusCanvas == null || status == null) return;
            playerKillBanner = new GameObject("Player kill confirmation",
                typeof(RectTransform), typeof(Image));
            playerKillBanner.transform.SetParent(statusCanvas.transform, false);
            RectTransform root = playerKillBanner.GetComponent<RectTransform>();
            root.anchorMin = root.anchorMax = new Vector2(.5f, .78f);
            root.pivot = new Vector2(.5f, .5f);
            root.sizeDelta = new Vector2(340f, 74f);
            Image background = playerKillBanner.GetComponent<Image>();
            background.color = new Color(.10f, .015f, .015f, .86f);
            background.raycastTarget = false;

            var iconNode = new GameObject("Kill symbol",
                typeof(RectTransform), typeof(Image));
            iconNode.transform.SetParent(playerKillBanner.transform, false);
            RectTransform iconRect = iconNode.GetComponent<RectTransform>();
            iconRect.anchorMin = new Vector2(0f, .5f);
            iconRect.anchorMax = new Vector2(0f, .5f);
            iconRect.pivot = new Vector2(0f, .5f);
            iconRect.anchoredPosition = new Vector2(11f, 0f);
            iconRect.sizeDelta = new Vector2(62f, 62f);
            Image icon = iconNode.GetComponent<Image>();
            icon.sprite = AarisHudGlyphs.Get(AarisHudGlyphs.Glyph.Kill);
            icon.preserveAspect = true;
            icon.color = new Color(1f, .20f, .13f, 1f);
            icon.raycastTarget = false;

            var headlineNode = new GameObject("Kill announcement",
                typeof(RectTransform), typeof(Text));
            headlineNode.transform.SetParent(playerKillBanner.transform, false);
            RectTransform headlineRect = headlineNode.GetComponent<RectTransform>();
            headlineRect.anchorMin = new Vector2(.23f, .40f);
            headlineRect.anchorMax = new Vector2(.98f, .98f);
            headlineRect.offsetMin = headlineRect.offsetMax = Vector2.zero;
            playerKillAnnouncement = headlineNode.GetComponent<Text>();
            playerKillAnnouncement.font = status.font;
            playerKillAnnouncement.fontSize = 23;
            playerKillAnnouncement.fontStyle = FontStyle.Bold;
            playerKillAnnouncement.alignment = TextAnchor.MiddleLeft;
            playerKillAnnouncement.color = new Color(1f, .83f, .31f, 1f);
            playerKillAnnouncement.raycastTarget = false;

            var countNode = new GameObject("Player kill count",
                typeof(RectTransform), typeof(Text));
            countNode.transform.SetParent(playerKillBanner.transform, false);
            RectTransform countRect = countNode.GetComponent<RectTransform>();
            countRect.anchorMin = new Vector2(.23f, .05f);
            countRect.anchorMax = new Vector2(.98f, .43f);
            countRect.offsetMin = countRect.offsetMax = Vector2.zero;
            playerKillCountLabel = countNode.GetComponent<Text>();
            playerKillCountLabel.font = status.font;
            playerKillCountLabel.fontSize = 15;
            playerKillCountLabel.alignment = TextAnchor.MiddleLeft;
            playerKillCountLabel.color = new Color(1f, 1f, 1f, .88f);
            playerKillCountLabel.raycastTarget = false;
            PrewarmFallbackKillBanner();
            playerKillBanner.SetActive(false);
        }

        internal void ShowRivalGunfire(Transform shooter, Vector3 impact,
            AarisWeaponSpec gun)
        {
            if (rivalGunfire != null && gun != null)
                rivalGunfire.EmitForGun(shooter, impact, gun);
        }

        internal void ShowRivalImpact(Collider collider, Vector3 point, Vector3 normal)
        {
            AarisCombatSurface surface = AarisCombatSurfaceResolver.Resolve(collider);
            AarisCombatImpactPool.Emit(point, normal, surface, playerShot: false);
            AarisAudioDirector.BulletImpact(point, surface);
        }

        internal void DropRivalLoot(Vector3 position, AarisWeaponSpec gun,
            int magazine, int reserve, int medkits, uint seed)
        {
            if (deathCrates != null)
                deathCrates.Spawn(position, gun, magazine, reserve, medkits, seed);
        }

        internal void RemoveRival(AarisOfflineRival rival)
        {
            int slot = rival.SpatialSlot;
            // The registered instance owns one live count and all slot state.
            // Unity's object equality during teardown is unsuitable for this check.
            if ((uint)slot >= RivalCount || !ReferenceEquals(rivals[slot], rival)) return;

            if (ReferenceEquals(preferredRival, rival))
            {
                preferredRival = null;
                preferUntil = confirmedUntil = 0f;
            }
            if (ReferenceEquals(attackerTwo, rival)) attackerTwo = null;
            if (ReferenceEquals(attackerOne, rival))
            {
                attackerOne = attackerTwo;
                attackerTwo = null;
                nextAttackerSelection = 0f;
            }
            ForgetDormantRival(slot);
            RemoveRivalSpacingSlot(slot);
            RemoveRivalSpatialSlot(slot);
            ClearRivalContact(slot);
            rivals[slot] = null;
            activeRivals--;
            if (ReferenceEquals(bounty, rival))
            {
                bounty = null;
                nextStatusTick = 0f;
                AarisTacticalAwareness.WakeBountyDisplay();
            }
            // Removal also runs during teardown. Only a registered death
            // credited to the player can redirect a still-live target.
            else if (!IsPlayerKill(rival.KillingAttacker)) return;
            SelectNearestBounty();
        }

        internal bool CanEngage => Time.timeScale > 0f && started && playerHealth != null &&
            !playerHealth.IsDead && matchEnd != null && !matchEnd.IsFinished;

        // Skip the 100-slot attack scan when no live, visible rival is within
        // the maximum 86m tactical sight band. The existing spatial grid is kept
        // updated by physical AND time-sliced virtual movement.
        private bool HasPotentialPlayerAttacker()
        {
            if (player == null) return false;
            BootstrapRivalSpatialIndex();
            Vector3 pos = player.position;
            int cx = RivalCell(pos.x), cz = RivalCell(pos.z);
            const float rangeSqr = AarisOfflineRival.MaximumSightRange *
                AarisOfflineRival.MaximumSightRange;
            for (int x = cx - 1; x <= cx + 1; x++)
                for (int z = cz - 1; z <= cz + 1; z++)
                {
                    long key = RivalCellKey(x, z);
                    for (int i = rivalBucketHeads[RivalBucket(x, z)]; i >= 0;
                         i = rivalSpatialNext[i])
                    {
                        if (rivalSpatialKeys[i] != key) continue;
                        AarisOfflineRival rival = rivals[i];
                        if ((rivalSpatialPositions[i] - pos).sqrMagnitude >=
                            AarisOfflineRival.PlayerThreatBroadphaseRange *
                            AarisOfflineRival.PlayerThreatBroadphaseRange) continue;
                        if (rival != null && rival.IsAlive && rival.HasVisibleBody &&
                            (rival.transform.position - pos).sqrMagnitude < rangeSqr)
                            return true;
                    }
                }
            return false;
        }

        private void RefreshPlayerAttackers()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using var aiProfilerScope = k_PlayerThreat.Auto();
#endif
            if (attackerScanCursor < 0)
            {
                if (Time.time < nextAttackerSelection) return;
                if (!HasPotentialPlayerAttacker())
                {
                    // No valid local player threat. Invalidate old slots;
                    // remote rival-vs-rival combat is completely independent.
                    attackerOne = attackerTwo = null;
                    nextAttackerSelection = Time.time + .3f;
                    return;
                }
                // Build the new two-attacker set incrementally. Keep the last
                // complete selection active until this sweep finishes.
                attackerScanCursor = 0;
                scanAttackerOne = scanAttackerTwo = null;
                attackerScanFirst = attackerScanSecond =
                    AarisOfflineRival.MaximumSightRange * AarisOfflineRival.MaximumSightRange;
            }
            // Multiple bots can ask for permission in the same Update frame.
            // Run only one bounded LOS slice, regardless of caller count.
            if (attackerScanFrame == Time.frameCount) return;
            attackerScanFrame = Time.frameCount;
            float first = attackerScanFirst, second = attackerScanSecond;
            Vector3 playerPosition = player.position;
            int end = Mathf.Min(attackerScanCursor + AttackerSelectionPerFrame,
                rivals.Length);
            int candidates = 0;
            for (int i = attackerScanCursor; i < end; i++)
            {
                // A rival's tracked world position changes on every movement,
                // including same-cell movement. Keep a 6m broadphase margin
                // beyond the maximum tactical sight range, covering frame-level
                // displacement without reading native Transform positions
                // for the other ~100 distant rivals each selection sweep.
                // Live position, camera/visual gate, exact LOS, roster-order ties
                // and the existing 12-slot/frame deadline remain authoritative.
                if (rivalSpatialRegistered[i] &&
                    (rivalSpatialPositions[i] - playerPosition).sqrMagnitude >=
                        AarisOfflineRival.PlayerThreatBroadphaseRange *
                        AarisOfflineRival.PlayerThreatBroadphaseRange) continue;
                AarisOfflineRival bot = rivals[i];
                if (bot == null || !bot.IsAlive) continue;
                if (!bot.HasVisibleBody) continue;
                float distance = (bot.transform.position - playerPosition).sqrMagnitude;
                if (!(distance < second)) continue;

                // Sample the same twelve seats, then test the closest threats
                // first. Equal distances keep roster order across slices too.
                int at = candidates++;
                while (at > 0 && threatCandidates[at - 1].distanceSquared > distance)
                {
                    threatCandidates[at] = threatCandidates[at - 1];
                    at--;
                }
                threatCandidates[at] = new ThreatCandidate { slot = i, distanceSquared = distance };
            }
            for (int i = 0; i < candidates; i++)
            {
                float distance = threatCandidates[i].distanceSquared;
                AarisOfflineRival bot = rivals[threatCandidates[i].slot];
                if (distance >= second || !bot.HasPlayerSightForSelection())
                    continue;
                if (distance < first)
                {
                    scanAttackerTwo = scanAttackerOne; second = first;
                    scanAttackerOne = bot; first = distance;
                }
                else if (distance < second)
                {
                    scanAttackerTwo = bot; second = distance;
                }
            }
            attackerScanFirst = first;
            attackerScanSecond = second;
            attackerScanCursor = end;
            if (attackerScanCursor != rivals.Length) return;
            // Commit both slots atomically; no partially-scanned rival can
            // become a third player attacker while the scan is underway.
            AarisOfflineRival priorOne = attackerOne, priorTwo = attackerTwo;
            attackerOne = scanAttackerOne != null && scanAttackerOne.IsAlive
                ? scanAttackerOne : null;
            attackerTwo = scanAttackerTwo != null && scanAttackerTwo.IsAlive
                ? scanAttackerTwo : null;
            attackerScanCursor = -1;
            nextAttackerSelection = Time.time + .3f;
            // An actor may have just missed its ordinary patrol think. Bring
            // forward only its next sight check, never its attack deadline.
            if (attackerOne != null && attackerOne != priorOne && attackerOne != priorTwo)
                attackerOne.RecheckPlayerSoon(Time.time);
            if (attackerTwo != null && attackerTwo != priorOne && attackerTwo != priorTwo)
                attackerTwo.RecheckPlayerSoon(Time.time);
        }

        internal bool TryGetEngagedRival(int slot, out Vector3 position)
        {
            position = default;
            AarisOfflineRival bot = slot == 0 ? attackerOne : slot == 1 ? attackerTwo : null;
            if (bot == null || !CanEngage || !bot.HasLivePlayerEncounter) return false;
            position = bot.transform.position;
            return true;
        }

        // Audio uses slot + 1. Only the HUD visibility test may promote a
        // recent gunshot to a moving label. Never duplicate an engaged actor.
        internal bool TryGetSeparateShooter(int sourceId, out AarisOfflineRival source)
        {
            source = null;
            if (!CanEngage || sourceId < 1 || sourceId > rivals.Length) return false;
            source = rivals[sourceId - 1];
            return source != null && source.IsAlive &&
                ((source != attackerOne && source != attackerTwo) || !source.HasLivePlayerEncounter);
        }

        internal bool MayAttackPlayer(AarisOfflineRival bot)
        {
            // The staged selection is intentionally reused for up to a few
            // frames; it must not grant a now-dead or streamed-out rival
            // permission to deal invisible damage in that interval.
            if ((drop != null && !drop.HasLanded) || !CanEngage || bot == null || !bot.IsAlive || !bot.HasVisibleBody)
                return false;
            RefreshPlayerAttackers();
            return bot == attackerOne || bot == attackerTwo;
        }

        internal Vector3 SelectRoamPoint(Vector3 feet, float angle, float length)
        {
            Vector3 point = feet + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * length;
            if (rivalLootWorld != null && rivalLootWorld.TryRoamLandmark(point, out Vector3 landmark))
                point = landmark;
            point.x = Mathf.Clamp(point.x, -955f, 955f);
            point.z = Mathf.Clamp(point.z, -955f, 955f);
            return point;
        }

        internal AarisWeaponPickup FindScavengeTarget(Transform rival) =>
            rivalLootWorld != null ? rivalLootWorld.FindScavengeTarget(rival) : null;

        internal bool TryLootForRival(Transform rival, out AarisWeaponState weapon)
        {
            weapon = null;
            if (rivalLootWorld == null && Time.time >= nextLootWorldLookup)
            {
                nextLootWorldLookup = Time.time + 5f;
                rivalLootWorld = FindFirstObjectByType<AarisWeaponLootWorld>();
            }
            return rivalLootWorld != null &&
                rivalLootWorld.TryTakeForRival(rival, out weapon);
        }

        // Distant opponents are strategic hunt targets, not shooting targets.
        // Per-weapon physical LOS and tactical firing ranges alone permit damage.
        private const float RivalHuntRadius = 110f;
        // 110m spatial cells: any rival within hunt range is in the current
        // cell or one of eight neighbours. Preallocated arrays + hash buckets
        // avoid scanning 100 native Transforms for every distant hunt.
        private const int RivalSpatialBuckets = 256;
        private readonly int[] rivalBucketHeads = new int[RivalSpatialBuckets];
        private readonly int[] rivalSpatialNext = new int[RivalCount];
        private readonly int[] rivalSpatialPrevious = new int[RivalCount];
        private readonly int[] rivalSpatialBuckets = new int[RivalCount];
        private readonly long[] rivalSpatialKeys = new long[RivalCount];
        // Last authoritative rival locations, updated on every movement tick,
        // including moves that stay inside a 110m cell. Remote candidate
        // selection reads these structs instead of crossing into native
        // Transform.position for every spatial-index collision/neighbor.
        private readonly Vector3[] rivalSpatialPositions = new Vector3[RivalCount];
        // Cell bounds are stable through thousands of physical/virtual moves.
        // Cache them so intra-cell movements avoid two FloorToInt conversions,
        // a packed key and a hash lookup. Four floats per rival, no tick GC.
        private readonly Vector2[] rivalCellMin = new Vector2[RivalCount];
        private readonly Vector2[] rivalCellMax = new Vector2[RivalCount];
        private const float RivalCellBoundaryGuard = 0.01f;
        private readonly bool[] rivalSpatialRegistered = new bool[RivalCount];
        private bool rivalBucketsInitialized;
        private int indexedRivals;

        private static int RivalCell(float coordinate) =>
            Mathf.FloorToInt(coordinate / RivalHuntRadius);

        private static long RivalCellKey(int x, int z) =>
            ((long)x << 32) | (uint)z;

        private static int RivalBucket(int x, int z) =>
            unchecked((x * 73856093) ^ (z * 19349663)) &
            (RivalSpatialBuckets - 1);

        private void PrepareRivalBuckets()
        {
            if (rivalBucketsInitialized) return;
            for (int i = 0; i < rivalBucketHeads.Length; i++)
                rivalBucketHeads[i] = -1;
            rivalBucketsInitialized = true;
        }

        private void RemoveRivalSpatialSlot(int slot)
        {
            if (slot < 0 || slot >= RivalCount || !rivalSpatialRegistered[slot])
                return;
            int previous = rivalSpatialPrevious[slot];
            int next = rivalSpatialNext[slot];
            if (previous < 0) rivalBucketHeads[rivalSpatialBuckets[slot]] = next;
            else rivalSpatialNext[previous] = next;
            if (next >= 0) rivalSpatialPrevious[next] = previous;
            rivalSpatialRegistered[slot] = false;
            indexedRivals--;
        }

        internal void TrackRivalPosition(int slot, AarisOfflineRival bot,
            Vector3 position)
        {
            if (slot < 0 || slot >= RivalCount || rivals[slot] != bot) return;
            rivalSpatialPositions[slot] = position;
            TrackRivalSpacingSlot(slot, position);
            // Preserve exact FloorToInt semantics at cell seams (including
            // negative coordinates): the 1cm seam guard takes the original
            // slow path. Teleports to another cell always reindex normally.
            if (rivalSpatialRegistered[slot])
            {
                Vector2 low = rivalCellMin[slot], high = rivalCellMax[slot];
                if (position.x >= low.x + RivalCellBoundaryGuard &&
                    position.x < high.x - RivalCellBoundaryGuard &&
                    position.z >= low.y + RivalCellBoundaryGuard &&
                    position.z < high.y - RivalCellBoundaryGuard)
                    return;
            }
            PrepareRivalBuckets();
            int x = RivalCell(position.x), z = RivalCell(position.z);
            long key = RivalCellKey(x, z);
            if (rivalSpatialRegistered[slot] && rivalSpatialKeys[slot] == key)
                return;
            RemoveRivalSpatialSlot(slot);
            int bucket = RivalBucket(x, z);
            int head = rivalBucketHeads[bucket];
            rivalSpatialNext[slot] = head;
            rivalSpatialPrevious[slot] = -1;
            if (head >= 0) rivalSpatialPrevious[head] = slot;
            rivalBucketHeads[bucket] = slot;
            rivalSpatialKeys[slot] = key;
            rivalSpatialBuckets[slot] = bucket;
            rivalCellMin[slot] = new Vector2(x * RivalHuntRadius,
                z * RivalHuntRadius);
            rivalCellMax[slot] = new Vector2((x + 1f) * RivalHuntRadius,
                (z + 1f) * RivalHuntRadius);
            rivalSpatialRegistered[slot] = true;
            indexedRivals++;
        }

        private void BootstrapRivalSpatialIndex()
        {
            PrepareRivalBuckets();
            // Supports Editor harnesses that populate rivals by reflection.
            if (indexedRivals != 0) return;
            for (int i = 0; i < rivals.Length; i++)
            {
                AarisOfflineRival bot = rivals[i];
                if (bot != null && bot.IsAlive)
                    TrackRivalPosition(i, bot, bot.transform.position);
            }
        }

        // Separate 8m cells keep local spacing independent of the 110m hunt
        // grid. Arrays are fixed for the 100-actor roster. At most 32 managed
        // candidates are considered on a staggered 180/350ms spacing tick.
        private const float RivalSpacingCellSize = 8f;
        private const float RivalSeparationRadius = 6f;
        internal const int SeparationCandidateBudget = 32;
        private readonly int[] spacingHeads = new int[RivalSpatialBuckets];
        private readonly int[] spacingNext = new int[RivalCount];
        private readonly int[] spacingPrevious = new int[RivalCount];
        private readonly int[] spacingBuckets = new int[RivalCount];
        private readonly long[] spacingKeys = new long[RivalCount];
        private readonly bool[] spacingRegistered = new bool[RivalCount];
        private bool spacingInitialized;

        private void PrepareSpacingBuckets()
        {
            if (spacingInitialized) return;
            for (int i = 0; i < spacingHeads.Length; i++) spacingHeads[i] = -1;
            spacingInitialized = true;
        }

        private void RemoveRivalSpacingSlot(int slot)
        {
            if (slot < 0 || slot >= RivalCount || !spacingRegistered[slot]) return;
            int previous = spacingPrevious[slot], next = spacingNext[slot];
            if (previous < 0) spacingHeads[spacingBuckets[slot]] = next;
            else spacingNext[previous] = next;
            if (next >= 0) spacingPrevious[next] = previous;
            spacingRegistered[slot] = false;
        }

        private void TrackRivalSpacingSlot(int slot, Vector3 position)
        {
            PrepareSpacingBuckets();
            int x = Mathf.FloorToInt(position.x / RivalSpacingCellSize);
            int z = Mathf.FloorToInt(position.z / RivalSpacingCellSize);
            long key = RivalCellKey(x, z);
            if (spacingRegistered[slot] && spacingKeys[slot] == key) return;
            RemoveRivalSpacingSlot(slot);
            int bucket = RivalBucket(x, z), head = spacingHeads[bucket];
            spacingPrevious[slot] = -1;
            spacingNext[slot] = head;
            if (head >= 0) spacingPrevious[head] = slot;
            spacingHeads[bucket] = slot;
            spacingKeys[slot] = key;
            spacingBuckets[slot] = bucket;
            spacingRegistered[slot] = true;
        }

        internal bool IsRivalSpaceClear(Vector3 origin, int exceptSlot, float minimumDistance)
        {
            BootstrapRivalSpatialIndex();
            PrepareSpacingBuckets();
            int minX = Mathf.FloorToInt((origin.x - minimumDistance) / RivalSpacingCellSize);
            int maxX = Mathf.FloorToInt((origin.x + minimumDistance) / RivalSpacingCellSize);
            int minZ = Mathf.FloorToInt((origin.z - minimumDistance) / RivalSpacingCellSize);
            int maxZ = Mathf.FloorToInt((origin.z + minimumDistance) / RivalSpacingCellSize);
            float limit = minimumDistance * minimumDistance;
            // Only spawn/cover admissions use this complete conservative scan.
            // A crowded cell is bounded by the fixed 100-actor roster, never
            // a partial query that accidentally permits an occupied location.
            for (int x = minX; x <= maxX; x++)
                for (int z = minZ; z <= maxZ; z++)
                {
                    long key = RivalCellKey(x, z);
                    for (int i = spacingHeads[RivalBucket(x, z)]; i >= 0; i = spacingNext[i])
                    {
                        if (i == exceptSlot || spacingKeys[i] != key) continue;
                        Vector3 away = origin - rivalSpatialPositions[i];
                        if (Mathf.Abs(away.y) > 2.5f) continue;
                        away.y = 0f;
                        if (away.sqrMagnitude < limit && rivals[i] != null && rivals[i].IsAlive)
                            return false;
                    }
                }
            return true;
        }

        internal bool IsRivalCoverAvailable(Vector3 destination, int exceptSlot, float now)
        {
            if (!IsRivalSpaceClear(destination, exceptSlot, 4f)) return false;
            // Cover is chosen only on the existing slow search admission. A
            // complete fixed100 managed scan prevents two approaching actors
            // from claiming the same still-empty shelter. No Transform reads,
            // allocation, collider query or per-frame reservation maintenance.
            for (int i = 0; i < rivals.Length; i++)
            {
                AarisOfflineRival bot = rivals[i];
                if (i != exceptSlot && !ReferenceEquals(bot, null) &&
                    bot.ReservesCoverNear(destination, now)) return false;
            }
            return true;
        }

        internal bool HasInactiveCoverAtRivalFeet(Vector3 feet) =>
            nearbyColliders != null && nearbyColliders.HasPotentialInactiveObstacle(
                feet + Vector3.up * .9f, new Vector3(.31f, .9f, .31f), Quaternion.identity);

        internal static Vector3 CoincidentSeparationDirection(int selfSlot, int otherSlot)
        {
            // Pair-symmetric fallback: coincident actors receive opposite
            // directions, avoiding both zero-normalization and shared drift.
            int low = Mathf.Min(selfSlot, otherSlot), high = Mathf.Max(selfSlot, otherSlot);
            uint hash = unchecked((uint)((low + 1) * 73856093 ^ (high + 1) * 19349663));
            float angle = (hash & 1023u) * (Mathf.PI * 2f / 1024f);
            float sign = selfSlot < otherSlot ? 1f : -1f;
            return new Vector3(Mathf.Cos(angle) * sign, 0f, Mathf.Sin(angle) * sign);
        }

        private void AccumulateSpacingCell(int x, int z, int selfSlot, Vector3 origin,
            ref Vector3 separation, ref Vector3 contactSeparation, ref int visited)
        {
            long key = RivalCellKey(x, z);
            for (int i = spacingHeads[RivalBucket(x, z)];
                i >= 0 && visited < SeparationCandidateBudget; i = spacingNext[i])
            {
                visited++;
                if (i == selfSlot || spacingKeys[i] != key) continue;
                Vector3 away = origin - rivalSpatialPositions[i];
                if (Mathf.Abs(away.y) > 2.5f) continue;
                away.y = 0f;
                float distanceSqr = away.sqrMagnitude;
                if (distanceSqr >= RivalSeparationRadius * RivalSeparationRadius ||
                    rivals[i] == null || !rivals[i].IsAlive) continue;
                float distance = Mathf.Sqrt(distanceSqr);
                Vector3 direction = distance > 0.001f ? away / distance :
                    CoincidentSeparationDirection(selfSlot, i);
                float pressure = 1f - distance / RivalSeparationRadius;
                separation += direction * (pressure * pressure);
                // A 1.05m personal space leaves clearance around two .31m
                // capsules without repelling actors across a whole doorway.
                if (distance < 1.05f)
                {
                    float contact = 1f - distance / 1.05f;
                    contactSeparation += direction * (contact * contact);
                }
            }
        }

        internal Vector3 ComputeRivalSeparation(int selfSlot, Vector3 origin)
        {
            ComputeRivalSpacing(selfSlot, origin, out Vector3 separation, out _);
            return separation;
        }

        internal void ComputeRivalSpacing(int selfSlot, Vector3 origin,
            out Vector3 separation, out Vector3 contactSeparation)
        {
            PrepareSpacingBuckets();
            int x = Mathf.FloorToInt(origin.x / RivalSpacingCellSize);
            int z = Mathf.FloorToInt(origin.z / RivalSpacingCellSize);
            separation = contactSeparation = Vector3.zero;
            int visited = 0;
            // Own cell first, so a dense unrelated neighbouring bucket cannot
            // exhaust the budget before actual overlapping actors are tested.
            AccumulateSpacingCell(x, z, selfSlot, origin, ref separation, ref contactSeparation, ref visited);
            for (int dx = -1; dx <= 1 && visited < SeparationCandidateBudget; dx++)
                for (int dz = -1; dz <= 1 && visited < SeparationCandidateBudget; dz++)
                    if (dx != 0 || dz != 0)
                        AccumulateSpacingCell(x + dx, z + dz, selfSlot, origin,
                            ref separation, ref contactSeparation, ref visited);
            separation = Vector3.ClampMagnitude(separation, 1f);
            contactSeparation = Vector3.ClampMagnitude(contactSeparation, 1f);
        }

        private const int AlternativeBudget = 6;
        private readonly AarisOfflineRival[] alternativeBots = new AarisOfflineRival[AlternativeBudget];
        private readonly float[] alternativeDistSq = new float[AlternativeBudget];
        private readonly int[] alternativeSlots = new int[AlternativeBudget];

        internal bool FindRivalOpponent(AarisOfflineRival self,
            out Transform victim, out AarisOfflineHealth victimHealth)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using var aiProfilerScope = k_SpatialHunt.Auto();
#endif
            victim = null; victimHealth = null;
            if (self == null) return false;
            BootstrapRivalSpatialIndex();
            Vector3 origin = self.transform.position;
            // The requester can have been teleported by an external script.
            TrackRivalPosition(self.SpatialSlot, self, origin);
            int cx = RivalCell(origin.x), cz = RivalCell(origin.z);
            float nearest = RivalHuntRadius * RivalHuntRadius;
            int nearestIndex = RivalCount;
            for (int x = cx - 1; x <= cx + 1; x++)
                for (int z = cz - 1; z <= cz + 1; z++)
                {
                    long key = RivalCellKey(x, z);
                    int bucket = RivalBucket(x, z);
                    for (int i = rivalBucketHeads[bucket]; i >= 0;
                         i = rivalSpatialNext[i])
                    {
                        if (rivalSpatialKeys[i] != key) continue;
                        float d = (rivalSpatialPositions[i] - origin).sqrMagnitude;
                        // Reject noncompetitive slots using managed positions before
                        // native Unity object liveness/Transform access. Exact
                        // 110m cutoff and roster-order tie handling are unchanged.
                        if (d >= RivalHuntRadius * RivalHuntRadius ||
                            d > nearest || (d == nearest && i >= nearestIndex))
                            continue;
                        AarisOfflineRival bot = rivals[i];
                        if (bot == null || bot == self || !bot.IsAlive) continue;
                        nearest = d;
                        nearestIndex = i;
                    }
                }
            // Resolve the native Transform only for the final winner, not
            // every progressively nearer candidate in the spatial buckets.
            if (nearestIndex == RivalCount) return false;
            AarisOfflineRival winner = rivals[nearestIndex];
            victim = winner.transform;
            victimHealth = winner.Health;
            return victim != null;
        }

        // The closest rival may be behind cover while another is visible.
        // Only a bot whose first target already failed a combat-range LOS
        // check asks for an alternative. Scan positions once without GC;
        // then try at most six nearest alternate LOS paths. This avoids
        // 100 expensive raycasts per thinking bot on 2 GB Android devices.
        internal bool TryFindVisibleRivalAlternative(AarisOfflineRival hunter,
            Transform blocked, out Transform victim, out AarisOfflineHealth victimHealth)
        {
            victim = null; victimHealth = null;
            if (hunter == null) return false;
            // The <=86m LOS band is entirely inside the hunter's 110m hash
            // cell and its eight neighbours. Never scan the entire 100-bot
            // roster on each blocked-shot think tick.
            BootstrapRivalSpatialIndex();
            float maxSqr = hunter.SightRange * hunter.SightRange;
            int used = 0;
            Vector3 origin = hunter.transform.position;
            TrackRivalPosition(hunter.SpatialSlot, hunter, origin);
            int cx = RivalCell(origin.x), cz = RivalCell(origin.z);
            for (int x = cx - 1; x <= cx + 1; x++)
                for (int z = cz - 1; z <= cz + 1; z++)
                {
                    long key = RivalCellKey(x, z);
                    int bucket = RivalBucket(x, z);
                    for (int i = rivalBucketHeads[bucket]; i >= 0;
                         i = rivalSpatialNext[i])
                    {
                        // Hash collisions must never import remote cells.
                        if (rivalSpatialKeys[i] != key) continue;
                        AarisOfflineRival bot = rivals[i];
                        if (ReferenceEquals(bot, null)) continue;
                        // Remote dormant fighters cannot have a physical LOS
                        // target until their live rig/receiver is admitted.
                        // Reject obviously distant hidden entries using the
                        // 92m spatial snapshot (86m maximum LOS plus 6m slack),
                        // but never trust stale snapshots for visible/active
                        // or unregistered actors, including teleported rivals.
                        if (rivalSpatialRegistered[i] && bot.IsDormantAimInvisible &&
                            (rivalSpatialPositions[i] - origin).sqrMagnitude >=
                                AarisOfflineRival.PlayerThreatBroadphaseRange *
                                AarisOfflineRival.PlayerThreatBroadphaseRange)
                            continue;
                        // The dormant test reads managed fields only. Check destroyed
                        // objects before resolving the live pose of each survivor.
                        if (bot == null || bot == hunter || !bot.IsAlive) continue;
                        Transform target = bot.transform;
                        if (target == blocked) continue;
                        float sqr = (target.position - origin).sqrMagnitude;
                        if (sqr >= maxSqr) continue;
                        // Hash chains are not slot-ordered. Preserve the
                        // previous distance then roster-index tie ordering.
                        int slot = 0;
                        while (slot < used &&
                            (sqr > alternativeDistSq[slot] ||
                             (sqr == alternativeDistSq[slot] &&
                              i >= alternativeSlots[slot]))) slot++;
                        if (slot >= AlternativeBudget) continue;
                        for (int j = Mathf.Min(used, AlternativeBudget - 1);
                             j > slot; j--)
                        {
                            alternativeBots[j] = alternativeBots[j - 1];
                            alternativeDistSq[j] = alternativeDistSq[j - 1];
                            alternativeSlots[j] = alternativeSlots[j - 1];
                        }
                        alternativeBots[slot] = bot;
                        alternativeDistSq[slot] = sqr;
                        alternativeSlots[slot] = i;
                        if (used < AlternativeBudget) used++;
                    }
                }
            // Six closest candidates at most; only the survivors get real LOS.
            // The hunter cannot move during this synchronous scan. Only an
            // empty muzzle segment can be shared across different targets.
            bool openMuzzle = false;
            for (int i = 0; i < used; i++)
            {
                AarisOfflineRival bot = alternativeBots[i];
                if (bot == null || !bot.IsAlive ||
                    !hunter.HasAlternativeSight(bot.transform, ref openMuzzle)) continue;
                victim = bot.transform; victimHealth = bot.Health;
                return true;
            }
            return false;
        }

        // A camera-visible enemy is not red-locked through a barrel-side wall.
        // Match TryFire's stance eye-height and near-muzzle obstruction probe.
        private static bool MuzzlePathOpenTo(Transform shooter, Transform victim,
            Vector3 cameraImpact)
        {
            AarisBattleActions actions = shooter.GetComponent<AarisBattleActions>();
            float height = actions != null
                ? Mathf.Max(0.28f, actions.CameraEyeHeight - 0.15f) : 1.3f;
            Vector3 anchor = shooter.position + Vector3.up * height;
            if (FirstMuzzleExternalHit(new Ray(anchor, shooter.forward), 0.24f,
                shooter, out RaycastHit shortBlocker))
            {
                // At contact range the first muzzle hit can be the visible
                // target itself. Reject real cover, not the enemy the shot
                // will physically hit; the camera LOS was checked separately.
                return shortBlocker.collider.transform.IsChildOf(victim);
            }
            Vector3 muzzle = anchor + shooter.forward * 0.24f;
            Vector3 to = cameraImpact - muzzle;
            float distance = to.magnitude;
            if (distance <= 0.025f) return false;
            Ray ray = new Ray(muzzle, to / distance);
            return FirstMuzzleExternalHit(ray, distance + 0.05f, shooter,
                out RaycastHit first) && first.collider.transform.IsChildOf(victim) &&
                !StreamedCoverBlocks(ray, first.distance);
        }

        private static bool StreamedCoverBlocks(Ray ray, float distance)
        {
            AarisNearbyColliders cover = activeDirector.nearbyColliders;
            return cover != null && cover.TryGetInactiveCoverHit(ray, distance, out _);
        }

        private static bool FirstMuzzleExternalHit(Ray ray, float range,
            Transform shooter, out RaycastHit closest)
        {
            if (!Physics.Raycast(ray, out closest, range,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) return false;
            if (!closest.collider.transform.IsChildOf(shooter)) return true;
            closest = default;
            int count = AarisPhysicsHitBuffer.Raycast(ray, range,
                Physics.DefaultRaycastLayers, ref muzzleAssistHits, 256,
                out RaycastHit[] hits);
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                if (hits[i].distance >= nearest) continue;
                Collider collider = hits[i].collider;
                if (collider == null || collider.transform.IsChildOf(shooter)) continue;
                nearest = hits[i].distance;
                closest = hits[i];
            }
            return nearest < float.PositiveInfinity;
        }

        // Only the extra between-scan HUD probe uses these cached positions.
        // Empty sky and distant scenery should not add a PhysX query every
        // frame. A generous sphere encloses the capsule and moving head.
        internal static bool MayCrossReticle(Ray ray, float range)
        {
            var world = activeDirector;
            if (world == null) return false;
            if (world.indexedRivals != world.activeRivals) return true;
            const float radius = 1.25f;
            for (int i = 0; i < RivalCount; i++)
            {
                if (!world.rivalSpatialRegistered[i]) continue;
                Vector3 delta = world.rivalSpatialPositions[i] - ray.origin;
                delta.y += .9f;
                float along = Vector3.Dot(ray.direction, delta);
                if (along < -radius || along > range + radius) continue;
                if (delta.sqrMagnitude - along * along <= radius * radius) return true;
            }
            return false;
        }

        // The HUD can check a direct crossing between scheduled cone scans.
        // Reuse the exact same first-contact and cover rules as a real shot.
        internal static bool TryDirectAimLock(Ray ray, Transform shooter, float range,
            out AarisOfflineRival rival)
        {
            rival = null;
            if (activeDirector == null || shooter == null ||
                !FirstMuzzleExternalHit(ray, range, shooter, out RaycastHit hit)) return false;
            var direct = hit.collider.GetComponentInParent<AarisOfflineRival>();
            if (direct == null || !direct.IsAlive || !direct.HasVisibleBody ||
                !AarisCombatFeel.InFrontOfShooter(ray.direction, hit.point - shooter.position) ||
                StreamedCoverBlocks(ray, hit.distance) ||
                !MuzzlePathOpenTo(shooter, direct.transform, hit.point)) return false;
            rival = direct;
            return true;
        }

        internal static bool TryAcquireAimTarget(Camera camera, Transform shooter,
            float range, float coneDegrees, out Vector3 aimedDirection)
        {
            if (!TryAcquireAimLock(camera, shooter, range, coneDegrees,
                out aimedDirection, out AarisOfflineRival rival)) return false;
            ForPlayer(shooter)?.Prioritize(rival, true);
            return true;
        }

        internal static bool TryAcquireAimLock(Camera camera, Transform shooter,
            float range, float coneDegrees, out Vector3 aimedDirection,
            out AarisOfflineRival lockedRival)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using var aiProfilerScope = k_AimSelection.Auto();
#endif
            aimedDirection = Vector3.zero;
            lockedRival = null;
            if (camera == null || shooter == null || activeDirector == null) return false;
            Vector3 origin = camera.transform.position;
            Vector3 cameraForward = camera.transform.forward;
            var centerRay = new Ray(origin, cameraForward);
            // A physical hit under the crosshair takes priority over snapping
            // to a rival's torso. This also handles intentionally aimed headshots.
            if (TryDirectAimLock(centerRay, shooter, range, out lockedRival))
            {
                aimedDirection = cameraForward;
                return true;
            }
            float maximumRangeSqr = range * range;
            float minimumDot = Mathf.Cos(coneDegrees * Mathf.Deg2Rad);
            Vector3 shooterOffset = origin - shooter.position;
            // Find the three most centered visible bodies in ONE scan, not
            // three full 100-rival scans per HUD update/shot.
            AarisOfflineRival first = null, second = null, third = null;
            Vector3 d1 = Vector3.zero, d2 = Vector3.zero, d3 = Vector3.zero;
            float r1 = 0f, r2 = 0f, r3 = 0f;
            float a1 = minimumDot, a2 = minimumDot, a3 = minimumDot;
            int eligibleCount = 0;
            for (int i = 0; i < activeDirector.rivals.Length; i++)
            {
                AarisOfflineRival bot = activeDirector.rivals[i];
                // A centrally dormant, hidden fighter has no aimable body.
                // These managed checks avoid Unity liveness and pose queries.
                if (ReferenceEquals(bot, null) || bot.IsDormantAimInvisible) continue;
                if (bot == null || !bot.IsAlive) continue;
                Vector3 delta = bot.transform.position + Vector3.up * 1.12f - origin;
                float sqrDistance = delta.sqrMagnitude;
                if (sqrDistance < .0625f || sqrDistance > maximumRangeSqr) continue;
                float projected = Vector3.Dot(cameraForward, delta);
                if (projected <= 0f || !AarisCombatFeel.WithinAssistRadius(sqrDistance, projected))
                    continue;
                // A blocked shortlist can need a less centered rival. Record
                // before the tightening cutoff, in roster order for equal scores.
                aimEligibleSlots[eligibleCount++] = i;
                float threshold = a3;
                if (projected * projected <= threshold * threshold * sqrDistance ||
                    !AarisCombatFeel.InFrontOfShooter(cameraForward, delta + shooterOffset)) continue;
                // Query renderer visibility only after cheap range and cone rejection.
                if (!bot.HasVisibleBody) continue;
                float distance = Mathf.Sqrt(sqrDistance);
                float alignment = projected / distance;
                if (alignment <= threshold) continue;
                Vector3 direction = delta / distance;
                if (alignment > a1)
                {
                    third = second; d3 = d2; r3 = r2; a3 = a2;
                    second = first; d2 = d1; r2 = r1; a2 = a1;
                    first = bot; d1 = direction; r1 = distance; a1 = alignment;
                }
                else if (alignment > a2)
                {
                    third = second; d3 = d2; r3 = r2; a3 = a2;
                    second = bot; d2 = direction; r2 = distance; a2 = alignment;
                }
                else
                {
                    third = bot; d3 = direction; r3 = distance; a3 = alignment;
                }
            }
            // Best-first physical camera AND muzzle tests. An occluded first
            // or second candidate must not block the next visible target.
            for (int attempt = 0; attempt < 3; attempt++)
            {
                AarisOfflineRival candidate = attempt == 0 ? first :
                    attempt == 1 ? second : third;
                if (candidate == null) break;
                Vector3 direction = attempt == 0 ? d1 : attempt == 1 ? d2 : d3;
                float distance = attempt == 0 ? r1 : attempt == 1 ? r2 : r3;
                Ray candidateRay = new Ray(origin, direction);
                int count = AarisPhysicsHitBuffer.Raycast(candidateRay,
                    distance + .5f, Physics.DefaultRaycastLayers, ref assistHits, 256,
                    out RaycastHit[] hits);
                float nearest = float.PositiveInfinity;
                Collider closest = null;
                Vector3 closestPoint = Vector3.zero;
                for (int i = 0; i < count; i++)
                {
                    if (!(hits[i].distance < nearest)) continue;
                    Collider collider = hits[i].collider;
                    if (collider == null || collider.transform.IsChildOf(shooter)) continue;
                    nearest = hits[i].distance;
                    closest = collider;
                    closestPoint = hits[i].point;
                }
                if (closest != null && closest.transform.IsChildOf(candidate.transform) &&
                    AarisCombatFeel.InFrontOfShooter(direction, closestPoint - shooter.position) &&
                    !StreamedCoverBlocks(candidateRay, nearest) &&
                    MuzzlePathOpenTo(shooter, candidate.transform, closestPoint))
                {
                    aimedDirection = direction;
                    lockedRival = candidate;
                    return true;
                }
            }
            // Fewer than three candidates means this scan already tried
            // every eligible body. Only a full shortlist can have reserves.
            if (third == null) return false;
            if (eligibleCount <= AimBudget) return false;
            return TryAcquireAimFallback(origin, cameraForward, shooter, eligibleCount,
                maximumRangeSqr, minimumDot, first, second, third, out aimedDirection,
                out lockedRival);
        }

        internal static bool CanKeepAimLock(Camera camera, Transform shooter,
            AarisOfflineRival rival, float range, float coneDegrees)
        {
            if (camera == null || activeDirector == null || rival == null ||
                !rival.IsAlive || !rival.HasVisibleBody) return false;
            Vector3 origin = camera.transform.position;
            Vector3 forward = camera.transform.forward;
            var centerRay = new Ray(origin, forward);
            if (AimRayReachesRival(centerRay, range, shooter, rival.transform)) return true;
            Vector3 to = rival.transform.position + Vector3.up * 1.12f - origin;
            float lengthSquared = to.sqrMagnitude;
            float projected = Vector3.Dot(forward, to);
            float minimum = Mathf.Cos(coneDegrees * Mathf.Deg2Rad);
            if (lengthSquared > range * range || projected <= 0f ||
                !AarisCombatFeel.WithinAssistRadius(lengthSquared, projected) ||
                projected * projected <= minimum * minimum * lengthSquared) return false;
            var candidateRay = new Ray(origin, to);
            return AimRayReachesRival(candidateRay, Mathf.Min(range, to.magnitude + .5f),
                shooter, rival.transform);
        }

        private static bool AimRayReachesRival(Ray ray, float distance, Transform shooter,
            Transform rival)
        {
            return FirstMuzzleExternalHit(ray, distance, shooter, out RaycastHit hit) &&
                hit.collider.transform.IsChildOf(rival) &&
                AarisCombatFeel.InFrontOfShooter(ray.direction, hit.point - shooter.position) &&
                !StreamedCoverBlocks(ray, hit.distance) &&
                MuzzlePathOpenTo(shooter, rival, hit.point);
        }

        private void RefreshStatus()
        {
            if (status == null) return;
            RefreshStatusSafeArea();
            int count = LivingContestants;
            int targetNumber = bounty != null ? bountyNumber : 0;
            var snapshot = (spawnComplete, count, playerEliminations, targetNumber);
            if (shownStatus.HasValue && shownStatus.Value.Equals(snapshot)) return;
            shownStatus = snapshot;
            statusText.Clear();
            // The minimap owns the score. This optional diagnostic canvas
            // carries only the hunt identifier and the fallback feedback pool.
            if (targetNumber > 0) statusText.Append("TARGET #").Append(targetNumber);
            status.text = statusText.ToString();
        }

        private static bool TryAcquireAimFallback(Vector3 origin, Vector3 forward,
            Transform shooter, int eligibleCount, float maxRangeSqr, float minimumDot,
            AarisOfflineRival first, AarisOfflineRival second,
            AarisOfflineRival third, out Vector3 aimedDirection, out AarisOfflineRival lockedRival)
        {
            aimedDirection = Vector3.zero;
            lockedRival = null;
            // This is synchronous scratch, not a target cache. A retained
            // rival also retains its managed owner/roster after native scene
            // teardown, including when the selected rival returns early.
            try
            {
                int used = 0;
                Vector3 shooterOffset = origin - shooter.position;
                for (int slotIndex = 0; slotIndex < eligibleCount; slotIndex++)
                {
                    AarisOfflineRival bot = activeDirector.rivals[aimEligibleSlots[slotIndex]];
                    if (ReferenceEquals(bot, null) || bot.IsDormantAimInvisible) continue;
                    if (bot == null || bot == first || bot == second || bot == third ||
                        !bot.IsAlive) continue;
                    Vector3 delta = bot.transform.position + Vector3.up * 1.12f - origin;
                    float sqr = delta.sqrMagnitude;
                    if (sqr < .0625f || sqr > maxRangeSqr) continue;
                    float projected = Vector3.Dot(forward, delta);
                    float cutoff = used < AimBudget ? minimumDot : aimDots[AimBudget - 1];
                    if (projected <= 0f || projected * projected <= cutoff * cutoff * sqr)
                        continue;
                    if (!AarisCombatFeel.WithinAssistRadius(sqr, projected) ||
                        !AarisCombatFeel.InFrontOfShooter(forward, delta + shooterOffset)) continue;
                    if (!bot.HasVisibleBody) continue;
                    float distance = Mathf.Sqrt(sqr);
                    float score = projected / distance;
                    if (score <= cutoff) continue;
                    int slot = 0;
                    while (slot < used && score <= aimDots[slot]) slot++;
                    if (slot >= AimBudget) continue;
                    for (int j = Mathf.Min(used, AimBudget - 1); j > slot; j--)
                    {
                        aimBots[j] = aimBots[j - 1];
                        aimDirs[j] = aimDirs[j - 1];
                        aimRanges[j] = aimRanges[j - 1];
                        aimDots[j] = aimDots[j - 1];
                    }
                    aimBots[slot] = bot;
                    aimDirs[slot] = delta / distance;
                    aimRanges[slot] = distance;
                    aimDots[slot] = score;
                    if (used < AimBudget) used++;
                }
                // Only after the original three fail: up to three more true
                // camera AND muzzle LOS checks; never fire through cover.
                for (int attempt = 0; attempt < used; attempt++)
                {
                    AarisOfflineRival bot = aimBots[attempt];
                    if (bot == null || !bot.IsAlive || !bot.HasVisibleBody) continue;
                    Vector3 direction = aimDirs[attempt];
                    Ray candidateRay = new Ray(origin, direction);
                    int count = AarisPhysicsHitBuffer.Raycast(candidateRay,
                        aimRanges[attempt] + .5f, Physics.DefaultRaycastLayers,
                        ref assistHits, 256, out RaycastHit[] hits);
                    float nearest = float.PositiveInfinity;
                    Collider closest = null;
                    Vector3 point = Vector3.zero;
                    for (int i = 0; i < count; i++)
                    {
                        if (hits[i].distance >= nearest) continue;
                        Collider hit = hits[i].collider;
                        if (hit == null || hit.transform.IsChildOf(shooter)) continue;
                        nearest = hits[i].distance;
                        closest = hit;
                        point = hits[i].point;
                    }
                    if (closest != null && closest.transform.IsChildOf(bot.transform) &&
                        AarisCombatFeel.InFrontOfShooter(direction, point - shooter.position) &&
                        !StreamedCoverBlocks(candidateRay, nearest) &&
                        MuzzlePathOpenTo(shooter, bot.transform, point))
                    {
                        aimedDirection = direction;
                        lockedRival = bot;
                        return true;
                    }
                }
                return false;
            }
            finally
            {
                Array.Clear(aimBots, 0, aimBots.Length);
            }
        }

        private void RefreshStatusSafeArea()
        {
            if (statusSafeRoot == null || Screen.width <= 0 || Screen.height <= 0) return;
            Rect safe = AarisMobileHudStyle.SafeArea;
            Vector2 size = new Vector2(Screen.width, Screen.height);
            if (safe == statusSafeArea && size == statusScreenSize) return;
            statusSafeArea = safe; statusScreenSize = size;
            statusSafeRoot.anchorMin = new Vector2(safe.xMin / size.x, safe.yMin / size.y);
            statusSafeRoot.anchorMax = new Vector2(safe.xMax / size.x, safe.yMax / size.y);
            statusSafeRoot.offsetMin = statusSafeRoot.offsetMax = Vector2.zero;
        }

        internal void HideMatchStatus()
        {
            if (statusCanvas != null) statusCanvas.enabled = false;
        }

        private void CreateStatus()
        {
            if (!AarisMobileHudStyle.DetailedHud) return;
            var canvasRoot = new GameObject("Aaris BR Status", typeof(RectTransform),
                typeof(Canvas), typeof(CanvasScaler));
            canvasRoot.transform.SetParent(transform, false);
            statusCanvas = canvasRoot.GetComponent<Canvas>();
            statusCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            statusCanvas.sortingOrder = 165; // Below the five real action buttons.
            var scaler = canvasRoot.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(960f, 540f);
            scaler.matchWidthOrHeight = .5f;
            var safeAreaRoot = new GameObject("BR status safe area", typeof(RectTransform));
            safeAreaRoot.transform.SetParent(canvasRoot.transform, false);
            statusSafeRoot = safeAreaRoot.GetComponent<RectTransform>();
            RefreshStatusSafeArea();
            var labelRoot = new GameObject("Hunt status", typeof(RectTransform), typeof(Text));
            labelRoot.transform.SetParent(statusSafeRoot, false);
            var rect = labelRoot.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = Vector2.one;
            // One compact line ends above the utility buttons' top edge.
            rect.anchoredPosition = new Vector2(-170f, -12f);
            rect.sizeDelta = new Vector2(320f, 20f);
            status = labelRoot.GetComponent<Text>();
            shownStatus = null;
            status.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            status.fontSize = 12;
            status.alignment = TextAnchor.MiddleRight;
            status.horizontalOverflow = HorizontalWrapMode.Overflow;
            status.verticalOverflow = VerticalWrapMode.Truncate;
            status.color = Color.white;
            status.raycastTarget = false;
            // Prebuild feedback before the first elimination, not on its damage frame.
            EnsureRecentKillFeed();
            EnsurePlayerKillBanner();
        }

        // Source rig uses some legacy shaders. Never modify imported materials:
        // share one optional URP conversion per authored material across rivals.
        internal Material CompatibleRivalMaterial(Material source)
        {
            if (source == null) return null;
            if (source.shader != null && (source.shader.name.StartsWith(
                "Universal Render Pipeline/", StringComparison.Ordinal) ||
                source.shader.name == "Aaris/Mobile Subject Lit")) return source;
            if (rivalMaterialCache.TryGetValue(source, out Material cached))
                return cached;
            Shader lit = AarisShaderCache.Find("Universal Render Pipeline/Lit");
            if (lit == null) return source;
            var result = new Material(lit) { name = "Aaris rival URP " + source.name };
            Color color = source.HasProperty("_BaseColor") ? source.GetColor("_BaseColor") :
                source.HasProperty("_Color") ? source.GetColor("_Color") : Color.white;
            result.SetColor("_BaseColor", color);
            string baseProp = source.HasProperty("_BaseMap") ? "_BaseMap" :
                source.HasProperty("_MainTex") ? "_MainTex" : null;
            if (baseProp != null)
            {
                result.SetTexture("_BaseMap", source.GetTexture(baseProp));
                result.SetTextureScale("_BaseMap", source.GetTextureScale(baseProp));
                result.SetTextureOffset("_BaseMap", source.GetTextureOffset(baseProp));
            }
            if (source.HasProperty("_Metallic"))
                result.SetFloat("_Metallic", source.GetFloat("_Metallic"));
            if (source.HasProperty("_Smoothness"))
                result.SetFloat("_Smoothness", source.GetFloat("_Smoothness"));
            else if (source.HasProperty("_Glossiness"))
                result.SetFloat("_Smoothness", source.GetFloat("_Glossiness"));
            if (source.HasProperty("_BumpMap") && source.GetTexture("_BumpMap") != null)
            {
                result.SetTexture("_BumpMap", source.GetTexture("_BumpMap"));
                if (source.HasProperty("_BumpScale"))
                    result.SetFloat("_BumpScale", source.GetFloat("_BumpScale"));
                result.EnableKeyword("_NORMALMAP");
            }
            if (source.HasProperty("_OcclusionMap") &&
                source.GetTexture("_OcclusionMap") != null)
            {
                result.SetTexture("_OcclusionMap", source.GetTexture("_OcclusionMap"));
                result.EnableKeyword("_OCCLUSIONMAP");
            }
            rivalMaterialCache.Add(source, result);
            return result;
        }

        private void OnDestroy()
        {
            ResetTacticalForNewMatch();
            Application.lowMemory -= ClearRetiredRivalRigPool;
            ClearRetiredRivalRigPool();
            if (activeDirector == this) activeDirector = null;
            foreach (Material converted in rivalMaterialCache.Values)
                if (converted != null) Destroy(converted);
            rivalMaterialCache.Clear();
            if (wingMesh != null) Destroy(wingMesh);
            if (flightPaint != null) Destroy(flightPaint);
            DisposeRivalHeadQueries();
            if (rivalPresentation != null) rivalPresentation.Dispose();
            rivalPresentation = null;
            // Child HUD and rivals are scene-local.
            // The scene manager handles their cleanup on restart.
        }
    }

    /// <summary>
    /// Cheap local rival: capsule collision, terrain-aware pursuit, bounded
    /// perception, genuine cover-occluded hits and a reused local Humanoid.
    /// The player's controller is never duplicated or modified.
    /// </summary>
    [DisallowMultipleComponent]
    internal sealed partial class AarisOfflineRival : MonoBehaviour
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private static readonly ProfilerMarker k_RemoteCombat =
            new ProfilerMarker("Aaris.AI.RemoteCombatTick");
#endif
        private AarisOfflineBRDirector owner;
        private AarisOfflineHealth health, targetHealth;
        private bool deathHandled;
        private Transform target;
        private CharacterController capsule;
        private AarisRivalHitReceiver hitReceiver;
#if UNITY_ANDROID && !UNITY_EDITOR
        // Avoid bulk native PhysX allocations when the camera turns.
        private static int lastReceiverBuildFrame = -1;
#endif
        // Receivers admitted for one scoped glimpse must not accumulate
        // for the entire two-kilometre match after their native body is idle.
        private const float ReceiverRetireDistance = 190f;
        private const float ReceiverRetireAfterSeconds = 6f;
        private float receiverUnusedSince = -1f;
        private static int lastReceiverRetireFrame = -1;
        private RaycastHit[] sightHits;
        // Kept per rival: retain correct closest-visible-target selection
        // without RaycastAll allocations when >20 cover hits overlap.
        private RaycastHit[] crowdedSightHits;
        private float nextThink, nextAttack, verticalSpeed, turnOffset, visualBlend;
        private bool physicalThinkPending, alternativePending;
        private float facingYawVelocity;
        private Vector3 horizontalVelocity, separationVelocity, contactSeparationVelocity;
        private float nextSeparationAt;
        private float nextArchitecturalSupportAt, nextArchitecturalRouteAt, architecturalRouteUntil;
        private AarisArchitecturalTraversal architecturalRoute;
        private int architecturalRouteIndex, architecturalRoutePoint, architecturalRouteDirection;
        private float architecturalProgressAt, architecturalClosestPointSquared;
        private AarisArchitecturalTraversal pendingWindowVault, activeWindowVault;
        private int pendingWindowVaultLink = -1, activeWindowVaultLink = -1;
        private bool pendingWindowVaultInside, groundWindowVaultActive, groundWindowVaultAborted, groundWindowVaultFalling;
        private float pendingWindowVaultUntil, groundWindowVaultDebt, groundWindowLaunchSupport, groundWindowLandingSupport;
        private float groundWindowSavedStepOffset;
        private bool groundWindowStepOffsetChanged;
        private AarisArchitecturalTraversal.VaultArc groundWindowArc;
        private Vector3 groundWindowRecoveryTarget;
        internal bool GroundWindowVaultActive => groundWindowVaultActive;
        internal float GroundWindowVaultElapsed => groundWindowArc.elapsed;
        internal bool GroundWindowVaultAborted => groundWindowVaultAborted;
        private bool holdingEngagementRange;
        private float aimHoldUntil, nextAimHoldAt, aimSettledSince = -1f;
        private AnimationClipPlayable runPlayable;
        private float runPlaybackSpeed = -1f;
        internal const float MaximumFireRange = 80f;
        internal const float MaximumSightRange = MaximumFireRange + 6f;
        internal const float PlayerThreatBroadphaseRange = MaximumSightRange + 6f;
        internal float FireRange => TacticalFireRange(carriedGun);
        internal float SightRange => carriedGun == null ? 42f : FireRange + 6f;

        internal static float TacticalFireRange(AarisWeaponSpec gun)
        {
            if (gun == null) return 2.25f;
            float tactical = gun.category == "Shotgun" ? 22f :
                gun.category == "Pistol" ? 30f : gun.category == "SMG" ? 40f :
                gun.category == "Sniper" || gun.category == "DMR" ? 80f : 65f;
            // Never turn a short-range authored weapon into a sniper rifle.
            return Mathf.Min(tactical, Mathf.Max(2.25f, gun.rangeMetres));
        }

        internal static Vector3 StepLocomotionVelocity(Vector3 current,
            Vector3 desired, float dt, float acceleration, float braking)
        {
            current.y = desired.y = 0f;
            bool slowing = desired.sqrMagnitude < current.sqrMagnitude ||
                Vector3.Dot(current, desired) < 0f;
            return Vector3.MoveTowards(current, desired,
                Mathf.Max(0f, dt) * (slowing ? braking : acceleration));
        }

        private Vector3 ApplyLocomotion(Vector3 desired, Vector3 position,
            float maximumSpeed, float now, float dt)
        {
            if (now >= nextSeparationAt)
            {
                nextSeparationAt = now + (virtualBody ? 0.35f : 0.18f);
                owner.ComputeRivalSpacing(spatialSlot, position,
                    out separationVelocity, out contactSeparationVelocity);
                separationVelocity *= owner.RivalJogSpeed;
                contactSeparationVelocity *= owner.RivalCombatSpeed;
            }
            Vector3 spacing = desired.sqrMagnitude > .01f
                ? separationVelocity : contactSeparationVelocity;
            float speedLimit = Mathf.Max(owner.RivalCombatSpeed, maximumSpeed);
            if (rivalCrouchAmount > .05f) speedLimit = Mathf.Min(speedLimit, 1.1f);
            desired = Vector3.ClampMagnitude(desired + spacing, speedLimit);
            // The distant brain stores speed for a checked future path. For
            // a live capsule integrate the actual acceleration interval, so a
            // long frame can't start or stop a stride at the final speed.
            if (!virtualBody)
            {
                bool slowing = desired.sqrMagnitude < horizontalVelocity.sqrMagnitude ||
                    Vector3.Dot(horizontalVelocity, desired) < 0f;
                return AarisThirdPersonPlayer.IntegrateVelocity(ref horizontalVelocity, desired,
                    slowing ? owner.RivalBraking : owner.RivalAcceleration, dt) * dt;
            }
            horizontalVelocity = StepLocomotionVelocity(horizontalVelocity, desired,
                dt, owner.RivalAcceleration, owner.RivalBraking);
            return horizontalVelocity * dt;
        }

        private Vector3 roamPoint, progressOrigin, escapeDirection;
        private float roamUntil, roamPauseUntil, roamPace, measureProgressAt, escapeUntil;
        private int blockedTravelWindows;
        private int burstRemaining;
        private Transform engagedOpponent, recentlyLostOpponent;
        private float rememberOpponentUntil;
        private const float RivalGroundStep = .28f;
        private AarisWallContact wallContact;

        internal bool CanAcceptStrategicOrder(float now) =>
            IsAlive && !canSee && now >= investigateUntil && engagedOpponent == null && now >= coverUntil &&
            healingUntil <= 0f && now >= recentRivalAttackerUntil && !groundWindowVaultActive;

        internal bool HasLivePlayerEncounter => IsAlive && !virtualBody &&
            canSee && playerTarget != null && target == playerTarget && HasVisibleBody;

        internal void RecheckPlayerSoon(float now)
        {
            if (!virtualBody && target != playerTarget)
                nextThink = Mathf.Min(nextThink, now + .08f);
        }

        private Vector3 Patrol(float now, Vector3 feet, ref Vector3 desired, ref float speed,
            out bool pursuingPickup)
        {
            pursuingPickup = false;
            // The director changes intent only. Existing acceleration, terrain,
            // cover, spacing and capsule/virtual movement remain authoritative.
            bool ordered = owner.TryGetStrategicWaypoint(spatialSlot, now, out Vector3 waypoint);
            // A local pickup can interrupt a routine patrol until the next
            // scan. Supply responders retain their assignment. A pooled
            // visual can be rebound elsewhere between turns, so compare
            // the exact floor record as well as the visual.
            if (!ReferenceEquals(scavengeTarget, null) && (scavengeTarget == null || carriedGun != null || now >= nextLootAt ||
                scavengeTarget.IsConsumed || scavengeState == null ||
                !ReferenceEquals(scavengeTarget.State, scavengeState) || !scavengeTarget.gameObject.activeInHierarchy))
                SetScavengeTarget(null);
            if (scavengeTarget != null)
            {
                Vector3 pickup = scavengeTarget.transform.position;
                Vector3 approach = pickup - feet;
                float square = approach.sqrMagnitude;
                // Use the floor scan's original range/height limits again:
                // a moved item or teleported actor must not keep an old goal.
                if (!(square < 25f * 25f) || Mathf.Abs(approach.y) > 2.5f)
                    SetScavengeTarget(null);
                else if (!ordered || !owner.HasSupplyOrder(spatialSlot))
                {
                    // Carry priority only through this movement turn. A house
                    // exploration route must not overwrite a real nearby gun;
                    // combat, healing and supply orders still take precedence.
                    pursuingPickup = true;
                    patrolProgress = default;
                    // Shorten the existing scan deadline only on arrival.
                    // A failed pickup at our feet must not cause a scan every
                    // frame. The normal simulation turn still owns all checks.
                    const float reach = AarisOwnerDropLock.PickupRadius;
                    if (square > reach * reach) approachingPickup = true;
                    else if (approachingPickup)
                    {
                        approachingPickup = false;
                        nextLootAt = Mathf.Min(nextLootAt, now + .08f + (spatialSlot % 5) * .02f);
                    }
                    approach.y = 0f;
                    speed = approach.sqrMagnitude > 1f ? owner.RivalJogSpeed : 0f;
                    desired = approach.normalized * speed;
                    return pickup;
                }
            }
            if (ordered)
            {
                Vector3 approach = waypoint - feet;
                approach.y = 0f;
                float arrival = owner.StrategicArrivalDistance(spatialSlot);
                speed = approach.sqrMagnitude > arrival * arrival ? owner.StrategicTravelSpeed(spatialSlot) : 0f;
                if (speed > 0f)
                    patrolProgress.Observe(waypoint, approach.magnitude, now);
                else patrolProgress = default;
                desired = approach.normalized * speed;
                return waypoint;
            }
            patrolProgress = default;
            Vector3 offset = roamPoint - feet;
            offset.y = 0f;
            if (now >= roamUntil || (now >= roamPauseUntil && offset.sqrMagnitude < 2.25f))
            {
                roamPoint = owner.SelectRoamPoint(feet, NextVirtualRandom() * Mathf.PI * 2f,
                    Mathf.Lerp(25f, 100f, NextVirtualRandom()));
                roamUntil = now + 35f;
                roamPauseUntil = now + .35f + NextVirtualRandom() * 1.1f;
                roamPace = NextVirtualRandom() < .35f ? owner.RivalCombatSpeed : owner.RivalJogSpeed;
                offset = roamPoint - feet;
                offset.y = 0f;
            }
            speed = now < roamPauseUntil ? 0f : roamPace;
            desired = offset.normalized * speed;
            return roamPoint;
        }

        // Walking a circuit can satisfy the short stuck check every turn
        // without ever closing on an order. Give exploration time to work.
        // Once progress stalls, keep available exits and finish the approach
        // before volunteering for another detour through the same building.
        private struct PatrolProgress
        {
            private Vector3 goal;
            private float closest, retryAt, lastSample;
            private Vector3 corner, finalCorner;
            private float cornerBest, cornerDeadline;
            private int corners;
            private bool newGoal;
            internal bool PreferExit { get; private set; }

            internal void Observe(Vector3 destination, float remaining, float now)
            {
                newGoal = retryAt == 0f || (goal - destination).sqrMagnitude >= .01f;
                // A long frame invalidates stale progress, but must not make
                // every returning bot request a fresh path at once.
                bool reset = newGoal || now - lastSample > 2f;
                if (reset) corners = 0;
                if (reset || remaining <= closest - 1f)
                {
                    goal = destination;
                    closest = remaining;
                    retryAt = now + 10f;
                }
                lastSample = now;
                PreferExit = now >= retryAt;
            }

            internal void CancelCorners() => corners = 0;

            internal bool Guide(AarisOfflineBRDirector director, Vector3 feet, float now,
                float hand, bool canPlan, float speed, ref Vector3 desired, out float remaining)
            {
                remaining = float.PositiveInfinity;
                if (lastSample != now || retryAt == 0f || speed <= 0f)
                {
                    corners = 0;
                    return false;
                }
                if (corners == 0)
                {
                    // Orders are already staggered by the director. Check a
                    // new destination before the first step, even if the last
                    // exploration search was recent. Retries stay staggered.
                    if (!(newGoal || canPlan) ||
                        !director.TryPatrolCorners(feet, goal, hand, out corner, out finalCorner))
                        return false;
                    corners = corner == finalCorner ? 1 : 2;
                    cornerBest = float.PositiveInfinity;
                }
                while (corners > 0)
                {
                    Vector3 offset = corner - feet;
                    offset.y = 0f;
                    float distance = offset.magnitude;
                    if (distance < .18f)
                    {
                        --corners;
                        corner = finalCorner;
                        cornerBest = float.PositiveInfinity;
                        continue;
                    }
                    if (distance < cornerBest - .3f)
                    {
                        cornerBest = distance;
                        cornerDeadline = now + 1.7f;
                    }
                    if (now >= cornerDeadline)
                    {
                        corners = 0;
                        return false;
                    }
                    remaining = distance;
                    desired = offset * (speed / distance);
                    return true;
                }
                return false;
            }
        }

        private PatrolProgress patrolProgress;

        // Rotating the goal vector afresh at each blocked step points back
        // into long walls. Remember the successful direction in world space,
        // never a clearance result. Each step still needs the full floor,
        // obstruction and slope checks. Only ordinary virtual patrols use it.
        private struct PatrolDetour
        {
            private Vector3 goal, tangent, firstContact;
            private float hand, expiresAt, retryAt;
            internal bool BackingOut { get; private set; }

            internal bool Continue(Vector3 destination, float now) =>
                now < expiresAt && (destination - goal).sqrMagnitude < .01f;

            internal int DirectAttempt(float now) => now < retryAt ? 1 : 0;

            internal Vector3 AlongWall(float distance, bool turnOut) =>
                (turnOut ? Quaternion.Euler(0f, hand * 12f, 0f) * tangent : tangent) * distance;

            internal void Start(Vector3 destination, Vector3 feet, Vector3 step, float side, float now,
                bool backOut = false)
            {
                goal = destination;
                firstContact = feet;
                hand = side;
                tangent = step.normalized;
                BackingOut = backOut;
                retryAt = now + .55f;
                expiresAt = backOut ? retryAt : now + 9f;
            }

            internal void DirectBlocked(Vector3 feet)
            {
                // Two blocked approaches give a better wall direction than
                // rotating an oblique approach by 90 degrees. Ignore short or
                // backwards samples. This is only a hint for the next sweep.
                Vector3 along = feet - firstContact;
                along.y = 0f;
                if (along.sqrMagnitude <= 2.25f || Vector3.Dot(tangent, along) <= 0f) return;
                tangent = along.normalized;
                if (along.sqrMagnitude > 12f * 12f) firstContact = feet;
            }

            internal void Advance(int attempt, int direct, Vector3 step, float now)
            {
                if (attempt == direct)
                {
                    // A shallow approach can get one clear step before
                    // touching the same wall. Drop the backup after two
                    // direct steps. Neither path extends the detour deadline.
                    if (retryAt == 0f) expiresAt = 0f;
                    retryAt = 0f;
                    return;
                }
                if (attempt == 2) tangent = step.normalized;
                if (now >= retryAt) retryAt = now + .85f;
            }
        }

        private PatrolDetour patrolDetour;

        private void RecoverBlockedTravel(float now, Vector3 feet, ref Vector3 desired)
        {
            if (desired.sqrMagnitude < .25f)
            {
                measureProgressAt = escapeUntil = 0f;
                blockedTravelWindows = 0;
                return;
            }
            if (now < escapeUntil)
            {
                desired = escapeDirection * desired.magnitude;
                return;
            }
            if (measureProgressAt > now) return;
            Vector3 progress = feet - progressOrigin;
            progress.y = 0f;
            if (measureProgressAt > 0f && progress.sqrMagnitude < .45f * .45f)
            {
                blockedTravelWindows++;
                // Probe supported exits only after real progress failed.
                // Keep one wall side when it works, but test the opposite
                // side before retreating into the same blocked corner again.
                if (blockedTravelWindows > 1 && (blockedTravelWindows & 1) == 0)
                    avoidanceHandedness = -avoidanceHandedness;
                escapeDirection = Quaternion.Euler(0f, avoidanceHandedness * 105f, 0f) * desired.normalized;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    float hand = attempt == 1 ? -avoidanceHandedness : avoidanceHandedness;
                    float angle = attempt < 2 ? hand * 100f : 180f;
                    Vector3 candidate = Quaternion.Euler(0f, angle, 0f) * desired.normalized;
                    if (owner == null || !owner.TryVirtualSupportedMove(feet, candidate * 1.1f, out Vector3 escaped) ||
                        !owner.IsRivalSpaceClear(escaped, spatialSlot, .70f)) continue;
                    // The streamed obstacle index cannot include every native
                    // temporary blocker. Physical actors check the same short
                    // body sweep, at most three times after a1.7s real stall.
                    // Virtual actors keep their index-only movement budget.
                    if (!virtualBody && Physics.CapsuleCast(feet + Vector3.up * .36f,
                        feet + Vector3.up * 1.46f, .28f, candidate, out _, 1.1f,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) continue;
                    escapeDirection = candidate;
                    if (attempt < 2) avoidanceHandedness = hand;
                    break;
                }
                desired = escapeDirection * desired.magnitude;
                escapeUntil = now + 1.1f + Mathf.Min(2, blockedTravelWindows - 1) * .3f;
                roamUntil = escapeUntil;
                architecturalRoute = null;
                pendingWindowVault = null;
                nextArchitecturalRouteAt = now + 3f;
                if (blockedTravelWindows >= 3 && owner != null)
                    owner.ReleaseBlockedStrategicOrder(spatialSlot);
            }
            else blockedTravelWindows = 0;
            progressOrigin = feet;
            measureProgressAt = now + 1.7f;
        }

        internal static float StepFacingYaw(float current, float targetYaw,
            ref float velocity, float dt)
        {
            if (dt <= 0f) return current;
            return Mathf.SmoothDampAngle(current, targetYaw, ref velocity,
                .14f, 300f, Mathf.Min(dt, .46f));
        }

        private void TurnTowardsTravel(Vector3 facing, float dt)
        {
            facing.y = 0f;
            if (facing.sqrMagnitude < .000001f || dt <= 0f) return;
            float wanted = Mathf.Atan2(facing.x, facing.z) * Mathf.Rad2Deg;
            float yaw = StepFacingYaw(transform.eulerAngles.y, wanted, ref facingYawVelocity, dt);
            transform.rotation = Quaternion.Euler(0f, yaw, 0f);
        }

        private void ObserveOpponent(Transform visibleOpponent, float now)
        {
            if (engagedOpponent == visibleOpponent) return;
            combatStep = default;
            aimSettledSince = -1f;
            burstRemaining = 0;
            roundsOnTarget = 0;
            if (visibleOpponent == null)
            {
                // A short break at a doorway or tree interrupts the shot,
                // but the rival still remembers who was there.
                recentlyLostOpponent = engagedOpponent;
                rememberOpponentUntil = now + .65f;
            }
            else
            {
                bool recognized = visibleOpponent == recentlyLostOpponent && now < rememberOpponentUntil;
                recentlyLostOpponent = null;
                if (!recognized && carriedGun != null)
                    nextAttack = Mathf.Max(nextAttack, now + .25f + NextVirtualRandom() * .3f);
            }
            engagedOpponent = visibleOpponent;
        }

        private float NextRangedInterval()
        {
            if (burstRemaining == 0)
                burstRemaining = carriedGun.automatic ? 2 + (NextVirtualRandom() < .5f ? 1 : 0) : 1;
            burstRemaining--;
            float interval = carriedGun.ShotInterval;
            return burstRemaining > 0 ? Mathf.Max(.13f, interval) :
                Mathf.Max(interval, .55f + NextVirtualRandom() * .5f);
        }

        private Vector3 breakawayHeading;
        private float breakawayUntil, nextBreakaway, cornerHoldUntil;

        // Commit to one short diagonal run from a confirmed close encounter.
        // After the turn breaks sight, keep the sampled heading. Do not read
        // the player's new position to steer a bot with its back turned.
        private bool TryBreakContact(float now, Vector3 toward, float distance,
            bool seesPlayer, bool interrupted)
        {
            if (interrupted || carriedGun == null)
            {
                cornerHoldUntil = breakawayUntil = 0f;
                return false;
            }
            if (now < breakawayUntil) return true;
            if (!seesPlayer || now < nextBreakaway || distance > 7f || distance < .05f)
                return false;
            // A loaded close-range weapon can contest a doorway. Only
            // create space at point blank or when the reload is vulnerable.
            if (carriedMagazine > 0 && now >= reloadUntil &&
                ((carriedGun.category == "Shotgun" && distance > 2.8f) ||
                 (carriedGun.category == "SMG" && approach == Approach.Push && distance > 4f)))
                return false;
            Vector3 feet = transform.position;
            float side = contactSearch.RetreatSide(avoidanceHandedness);
            Vector3 lateral = (.6f * side) * Vector3.Cross(Vector3.up, toward);
            breakawayHeading = -.8f * toward + lateral;
            float duration = RetreatDuration(feet, breakawayHeading);
            if (duration < 1f)
            {
                Vector3 alternate = -.8f * toward - lateral;
                float other = RetreatDuration(feet, alternate);
                if (other > duration)
                {
                    breakawayHeading = alternate;
                    duration = other;
                }
            }
            if (duration <= 0f)
            {
                // Both lanes blocked. Face the threat instead of repeatedly
                // running into the corner. Never grant a shot or skip reload.
                cornerHoldUntil = nextBreakaway = now + .65f;
                return false;
            }
            breakawayUntil = now + duration;
            nextBreakaway = now + 4.5f;
            holdingEngagementRange = false;
            escapeUntil = measureProgressAt = 0f;
            return true;
        }

        private bool HoldToAim(float now, float distance, bool sight,
            bool retreat, bool seekingCover)
        {
            if (carriedGun == null || carriedMagazine <= 0 || !sight ||
                retreat || seekingCover || now < breakawayUntil || distance > FireRange)
            {
                aimHoldUntil = 0f;
                rivalCrouchUntil = 0f;
                return false;
            }
            // Stop briefly at a useful firing position even before reaching
            // the preferred hold band. Retreat and cover movement always win.
            if (now >= nextAimHoldAt && now + .12f >= nextAttack)
            {
                bool crouchHold = BeginRivalCombatCrouch(now);
                aimHoldUntil = now + (crouchHold ? 1.35f : .65f);
                nextAimHoldAt = aimHoldUntil + (crouchHold ? .45f : .30f);
            }
            return now < aimHoldUntil;
        }

        internal static bool IsRangedShotSettled(float actualSpeedSquared, float stableSeconds)
        {
            return actualSpeedSquared <= .45f * .45f && stableSeconds >= .12f;
        }

        private bool UpdateFireSettling(float now, Vector3 actualTravel, float dt, bool canAim)
        {
            actualTravel.y = 0f;
            float speedSquared = dt > .000001f ? actualTravel.sqrMagnitude / (dt * dt) : 0f;
            if (!canAim || speedSquared > .45f * .45f)
            {
                aimSettledSince = -1f;
                return false;
            }
            if (aimSettledSince < 0f) aimSettledSince = now;
            return IsRangedShotSettled(speedSquared, now - aimSettledSince);
        }

        private float TacticalAdvanceSpeed(float distance, bool sight,
            bool retreat, bool cover)
        {
            if (retreat || cover)
                return carriedGun != null ? owner.RivalArmedSprintSpeed :
                    owner.RivalUnarmedSprintSpeed;
            if (carriedGun == null)
                return distance > 1.7f ? owner.RivalJogSpeed : 0f;
            float preferred = FireRange * 0.62f;
            if (!virtualBody && target == playerTarget && sight && owner.HasPriority(this, Time.time))
            {
                if (approach == Approach.Push)
                    preferred = FireRange * (owner.VisibleRecovery ? .22f : .44f);
                else if (approach == Approach.Patient) preferred = FireRange * .78f;
            }
            if (carriedGun.category == "Shotgun" && carriedMagazine > 0 && Time.time >= reloadUntil)
                preferred = approach == Approach.Cautious ? 11f : 8f;
            float near = Mathf.Max(5f, preferred - 4f);
            float far = Mathf.Max(near + 4f, preferred + 4f);
            if (holdingEngagementRange)
            {
                if (!sight || distance < near - 2f || distance > far + 2f)
                    holdingEngagementRange = false;
            }
            else if (sight && distance >= near && distance <= far)
                holdingEngagementRange = true;
            if (sight && distance < near)
                return -owner.RivalCombatSpeed;
            if (holdingEngagementRange) return 0f;
            return sight ? owner.RivalCombatSpeed : owner.RivalJogSpeed;
        }

        private bool PlanArchitecturalTravel(float now, Vector3 feet, bool urgent,
            ref Vector3 desired, ref float speed, out float distanceToPoint, bool preferExit)
        {
            distanceToPoint = float.PositiveInfinity;
            if (urgent || architecturalRoute != null &&
                (now > architecturalRouteUntil || !architecturalRoute.isActiveAndEnabled))
            {
                architecturalRoute = null;
                nextArchitecturalRouteAt = Mathf.Max(nextArchitecturalRouteAt, now + 2f);
            }
            if (urgent) { patrolProgress.CancelCorners(); pendingWindowVault = null; return false; }
            if (preferExit) PreserveGroundExit(now);
            if (pendingWindowVault != null &&
                (now > pendingWindowVaultUntil || !pendingWindowVault.isActiveAndEnabled ||
                 preferExit && !pendingWindowVaultInside)) pendingWindowVault = null;
            if (now < escapeUntil) patrolProgress.CancelCorners();
            else if (architecturalRoute == null && pendingWindowVault == null &&
                patrolProgress.Guide(owner, feet, now, avoidanceHandedness,
                    now >= nextArchitecturalRouteAt, speed, ref desired, out distanceToPoint))
            {
                // Keep the normal search interval after the last turn. A
                // diagonal exit can run beside an entrance for several more
                // metres. An early search there can send the bot back inside.
                nextArchitecturalRouteAt = Mathf.Max(nextArchitecturalRouteAt, now + 4f);
                return true;
            }
            if (architecturalRoute == null && pendingWindowVault == null && now >= nextArchitecturalRouteAt)
            {
                // Deterministic staggering; search only every few seconds, not
                // for all 100 rivals every rendered frame. A rotating third
                // explores upper floors; any rival can follow a nearby target
                // upstairs, and every rival can use open entry/exit routes.
                nextArchitecturalRouteAt = now + 4f + (Mathf.Abs(spatialSlot) % 7) * .23f;
                bool seekUpper = !preferExit && (Mathf.Abs(spatialSlot) + (int)(now / 18f)) % 3 == 0;
                if (target != null && canSee)
                {
                    Vector3 targetDelta = target.position - feet;
                    if (targetDelta.y > 1.1f &&
                        targetDelta.x * targetDelta.x + targetDelta.z * targetDelta.z < 196f)
                        seekUpper = true;
                }
                bool tryWindow = desired.sqrMagnitude > .04f &&
                    (Mathf.Abs(spatialSlot) + (int)(now / 12f)) % 3 == 1;
                if (tryWindow && owner.TryRivalArchitecturalVault(feet, desired, spatialSlot, now,
                    out pendingWindowVault, out pendingWindowVaultLink, out pendingWindowVaultInside))
                {
                    if (preferExit && !pendingWindowVaultInside) pendingWindowVault = null;
                    else
                    {
                        pendingWindowVaultUntil = now + 4f;
                        architecturalProgressAt = now;
                        architecturalClosestPointSquared = float.PositiveInfinity;
                    }
                }
                else if (owner.TryRivalArchitecturalRoute(feet, seekUpper,
                    out architecturalRoute, out architecturalRouteIndex,
                    out architecturalRoutePoint, out architecturalRouteDirection))
                {
                    if (preferExit && architecturalRoute.GroundExitDirection(architecturalRouteIndex) != architecturalRouteDirection)
                        architecturalRoute = null;
                    else
                    {
                        architecturalRouteUntil = now + 30f;
                        architecturalProgressAt = now;
                        architecturalClosestPointSquared = float.PositiveInfinity;
                    }
                }
            }
            if (pendingWindowVault != null)
            {
                if (!pendingWindowVault.TryGetPreparedVault(pendingWindowVaultLink, pendingWindowVaultInside,
                    out Vector3 start, out _, out _)) { pendingWindowVault = null; return false; }
                Vector3 approach = start - feet; approach.y = 0;
                float square = approach.sqrMagnitude;
                if (square < .10f * .10f)
                {
                    bool began = BeginGroundWindowVault(pendingWindowVault, pendingWindowVaultLink, pendingWindowVaultInside, now);
                    pendingWindowVault = null; nextArchitecturalRouteAt = now + (began ? 4f : 1f);
                    if (began) { desired = Vector3.zero; speed = 0f; distanceToPoint = 0f; }
                    return began;
                }
                if (square + .01f < architecturalClosestPointSquared)
                { architecturalClosestPointSquared = square; architecturalProgressAt = now; }
                if (now - architecturalProgressAt > 2.5f) { pendingWindowVault = null; return false; }
                distanceToPoint = Mathf.Sqrt(square);
                speed = Mathf.Min(owner.RivalJogSpeed, 3.2f);
                desired = approach * (speed / distanceToPoint);
                return true;
            }
            if (architecturalRoute == null) return false;
            int count = architecturalRoute.PointCount(architecturalRouteIndex);
            for (int checkedPoints = 0; checkedPoints < 24; checkedPoints++)
            {
                if (architecturalRoutePoint < 0 || architecturalRoutePoint >= count)
                {
                    architecturalRoute = null;
                    nextArchitecturalRouteAt = now + 2f;
                    return false;
                }
                Vector3 toPoint = architecturalRoute.Point(architecturalRouteIndex,
                    architecturalRoutePoint) - feet;
                float heightDelta = Mathf.Abs(toPoint.y);
                toPoint.y = 0f;
                float square = toPoint.sqrMagnitude;
                if (square < .14f * .14f && heightDelta < .35f)
                {
                    architecturalRoutePoint += architecturalRouteDirection;
                    architecturalClosestPointSquared = float.PositiveInfinity;
                    architecturalProgressAt = now;
                    continue;
                }
                if (square + .01f < architecturalClosestPointSquared)
                {
                    architecturalClosestPointSquared = square;
                    architecturalProgressAt = now;
                }
                if (now - architecturalProgressAt > 2.5f)
                {
                    architecturalRoute = null;
                    nextArchitecturalRouteAt = now + 5f;
                    return false;
                }
                distanceToPoint = Mathf.Sqrt(square);
                if (distanceToPoint < .001f) return false;
                speed = Mathf.Min(owner.RivalJogSpeed, 3.5f);
                desired = toPoint * (speed / distanceToPoint);
                return true;
            }
            architecturalRoute = null;
            return false;
        }

        private void PreserveGroundExit(float now)
        {
            if (architecturalRoute == null) return;
            int count = architecturalRoute.PointCount(architecturalRouteIndex);
            int exit = architecturalRoute.GroundExitDirection(architecturalRouteIndex);
            if (exit != 0 && architecturalRouteDirection == exit) return;
            int previous = architecturalRoutePoint - architecturalRouteDirection;
            if (exit != 0 && (architecturalRouteDirection == 1 || architecturalRouteDirection == -1) &&
                previous >= 0 && previous < count)
            {
                // An order can arrive halfway up a stair or through a doorway.
                // Retrace the admitted segment before taking the exit route;
                // discarding it here could strand an actor between floors.
                architecturalRouteDirection = exit;
                architecturalRoutePoint = previous;
                architecturalRouteUntil = now + 30f;
                architecturalClosestPointSquared = float.PositiveInfinity;
                architecturalProgressAt = now;
                return;
            }
            architecturalRoute = null;
            nextArchitecturalRouteAt = Mathf.Max(nextArchitecturalRouteAt, now + 2f);
        }

        // This is the same state transition used by normal camera/distance LOD.
        // Neither an ongoing arc nor its falling recovery is restarted on entry.
        private void SetSimulationBody(bool virtualized)
        {
            if (virtualBody == virtualized) return;
            virtualBody = virtualized;
            contactSearch = default;
            combatStep = default;
            lastConfirmedSightAt = -1f;
            if (virtualized) deployAfter = peekAfter = peekingUntil = nextTrackingProbe = 0f;
            physicalThinkPending = alternativePending = false;
            patrolDetour = default;
            virtualMotionActive = smoothVirtualMotion = false;
            virtualTravelSinceThink = Vector3.zero;
            if (!virtualized && !groundWindowVaultActive) verticalSpeed = -1.5f;
            if (capsule != null)
            {
                SetNativeReceiverEnabled(!virtualized);
                if (virtualized) ResetRivalCombatStance();
                if (!virtualized && groundWindowVaultActive) UseAirborneStepOffset();
            }
        }

        private void UseAirborneStepOffset()
        {
            if (capsule == null) return;
            if (!groundWindowStepOffsetChanged)
            { groundWindowSavedStepOffset = capsule.stepOffset; groundWindowStepOffsetChanged = true; }
            capsule.stepOffset = 0f;
        }

        private bool BeginGroundWindowVault(AarisArchitecturalTraversal traversal, int link, bool fromInside, float now)
        {
            if (groundWindowVaultActive || rivalCrouchAmount > .01f || owner == null || spatialSlot < 0 || spatialSlot >= 100 ||
                traversal == null || !traversal.isActiveAndEnabled ||
                !traversal.VaultStartAligned(link, fromInside, transform.position) ||
                !traversal.TryGetPreparedVault(link, fromInside, out _, out Vector3 end, out float top) ||
                !owner.TryClaimGroundVaultAdmission() || (!virtualBody && (capsule == null || !capsule.enabled))) return false;
            Vector3 start = transform.position;
            if (!AarisArchitecturalTraversal.TryCreateVaultArc(start, end, top, out var arc) ||
                !traversal.TryReserveVault(link, spatialSlot, now, 1.5f)) return false;
            bool valid = owner.RivalVaultArcClear(arc, spatialSlot, out float launch, out float landing);
            if (valid && !virtualBody)
            {
                owner.EnsureRivalArchitecturalSupport(start, end - start);
                valid = owner.NativeRivalVaultLandingClear(capsule, end);
            }
            if (!valid) { traversal.ReleaseVault(link, spatialSlot); return false; }
            activeWindowVault = traversal; activeWindowVaultLink = link;
            groundWindowArc = arc; groundWindowLaunchSupport = launch; groundWindowLandingSupport = landing;
            groundWindowVaultDebt = 0f; groundWindowVaultActive = true;
            lastVaultMovementTime = now;
            virtualMotionActive = false;
            groundWindowVaultAborted = groundWindowVaultFalling = false;
            groundWindowRecoveryTarget = end;
            architecturalRoute = null; pendingWindowVault = null;
            horizontalVelocity = separationVelocity = Vector3.zero;
            verticalSpeed = arc.initialUpSpeed; aimSettledSince = -1f;
            if (!virtualBody) UseAirborneStepOffset();
            return true;
        }

        private void AbortGroundWindowArc()
        {
            groundWindowVaultAborted = groundWindowVaultFalling = true;
            Vector3 position = transform.position;
            Vector3 toStart = groundWindowArc.origin - position, toEnd = groundWindowArc.destination - position;
            toStart.y = toEnd.y = 0;
            groundWindowRecoveryTarget = toStart.sqrMagnitude < toEnd.sqrMagnitude ? groundWindowArc.origin : groundWindowArc.destination;
            // A ceiling strike cannot retain positive takeoff velocity.
            verticalSpeed = Mathf.Min(verticalSpeed, 0f);
        }

        private void FinishGroundWindowVault(float now)
        {
            if (activeWindowVault != null) activeWindowVault.ReleaseVault(activeWindowVaultLink, spatialSlot);
            activeWindowVault = null; activeWindowVaultLink = -1;
            groundWindowVaultActive = groundWindowVaultFalling = false;
            groundWindowVaultDebt = 0f;
            if (capsule != null && groundWindowStepOffsetChanged) capsule.stepOffset = groundWindowSavedStepOffset;
            groundWindowStepOffsetChanged = false;
            horizontalVelocity = separationVelocity = Vector3.zero;
            verticalSpeed = -1.5f; nextArchitecturalRouteAt = now + 3f;
        }

        private bool AdvanceGroundWindowVault(float now, float dt, float playerDistanceSquared)
        {
            if (!groundWindowVaultActive) return false;
            if (owner == null) return true;
            bool visibleVirtual = virtualBody && lastCameraRelevant && HasVisibleBody;
            if (visibleVirtual)
            {
                // Admission can occur after the ground path already spent
                // this frame. Its own timestamp starts at admission, so a
                // new vault receives zero time rather than a second .35s turn.
                dt = MovementDelta(now, lastVaultMovementTime, Time.deltaTime, false);
            }
            lastVaultMovementTime = now;
            // Physical/visible integration cannot catch up an invisible
            // backlog in one frame on a camera/body handoff.
            if (visibleVirtual || !virtualBody) groundWindowVaultDebt = 0f;
            if (float.IsNaN(dt) || float.IsInfinity(dt) || dt <= 0f) return true;
            groundWindowVaultDebt = Mathf.Min(.75f, groundWindowVaultDebt + Mathf.Min(dt, .46f));
            bool nativeReceiver = !virtualBody || visibleVirtual;
            if (nativeReceiver && (capsule == null || !capsule.enabled)) return true;
            if (nativeReceiver) UseAirborneStepOffset();
            if (activeWindowVault == null || !activeWindowVault.isActiveAndEnabled ||
                !activeWindowVault.TryReserveVault(activeWindowVaultLink, spatialSlot, now, 1.5f)) AbortGroundWindowArc();
            Vector3 before = transform.position;
            if (nativeReceiver) owner.EnsureRivalArchitecturalSupport(before, groundWindowArc.horizontalVelocity);
            bool grounded = false;
            // At most 64 short segments per scheduled turn. Excess time is
            // retained as debt; it can never become an unchecked long teleport.
            for (int i = 0; i < 64 && groundWindowVaultActive && groundWindowVaultDebt > .00001f; i++)
            {
                Vector3 current = transform.position;
                if (!groundWindowVaultFalling && groundWindowArc.elapsed >= groundWindowArc.duration - .00001f)
                {
                    groundWindowVaultFalling = true;
                    verticalSpeed = groundWindowArc.UpSpeedAt(groundWindowArc.duration);
                    if (virtualBody && owner.TryRivalVaultSupport(current, out float endSupport, true) &&
                        Mathf.Abs(current.y - endSupport - .08f) < .045f &&
                        owner.IsRivalSpaceClear(current, spatialSlot, .7f))
                    { grounded = true; FinishGroundWindowVault(now); break; }
                }
                Vector3 travel; float seconds, contact;
                if (!groundWindowVaultFalling)
                {
                    float upward = groundWindowArc.UpSpeedAt(groundWindowArc.elapsed);
                    float speed = Mathf.Sqrt(groundWindowArc.horizontalVelocity.sqrMagnitude + upward * upward);
                    seconds = Mathf.Min(groundWindowVaultDebt, Mathf.Min(.02f, .105f / (speed + 21.5f * .02f)));
                    seconds = Mathf.Min(seconds, groundWindowArc.duration - groundWindowArc.elapsed);
                    travel = groundWindowArc.FeetAt(groundWindowArc.elapsed + seconds) - groundWindowArc.FeetAt(groundWindowArc.elapsed);
                    contact = groundWindowArc.elapsed < groundWindowArc.duration * .5f ? groundWindowLaunchSupport : groundWindowLandingSupport;
                }
                else
                {
                    seconds = Mathf.Min(groundWindowVaultDebt, Mathf.Min(.02f, .10f / (Mathf.Abs(verticalSpeed) + 1.5f)));
                    Vector3 escape = groundWindowVaultAborted ? groundWindowRecoveryTarget - current : Vector3.zero;
                    escape.y = 0;
                    escape = Vector3.ClampMagnitude(escape, 1.1f);
                    travel = escape * seconds + Vector3.up * (verticalSpeed * seconds - .5f * 21.5f * seconds * seconds);
                    contact = owner.TryRivalVaultSupport(current, out float support, false, .60f) ? support : float.NegativeInfinity;
                    if (!float.IsNegativeInfinity(contact) && verticalSpeed <= 0f)
                    {
                        float soleLimit = contact + (virtualBody ? .08f : -.05f);
                        // Clamp only the requested downward move. A mode switch
                        // never lifts the actual Transform to a preferred offset.
                        travel.y = Mathf.Max(travel.y, Mathf.Min(0f, soleLimit - current.y));
                    }
                }
                Vector3 proposed = current + travel;
                if (!owner.RivalVaultSegmentClear(current, proposed, seconds, contact) ||
                    !owner.IsRivalSpaceClear(proposed, spatialSlot, .64f))
                {
                    if (!groundWindowVaultFalling) { AbortGroundWindowArc(); continue; }
                    if (!groundWindowVaultAborted) AbortGroundWindowArc();
                    // A rival may enter the landing after admission. Try at most
                    // two lateral escapes, a retreat, then a vertical-only move.
                    // Every option retains BOTH solid and rival occupancy gates.
                    Vector3 forward = groundWindowArc.horizontalVelocity.normalized;
                    Vector3 side = Vector3.Cross(Vector3.up, forward) * ((spatialSlot & 1) == 0 ? 1f : -1f);
                    bool recovered = false;
                    for (int attempt = 0; attempt < 4; attempt++)
                    {
                        Vector3 direction = attempt == 0 ? side : attempt == 1 ? -side :
                            attempt == 2 ? -forward : Vector3.zero;
                        Vector3 candidate = current + direction * (1.1f * seconds) + Vector3.up * travel.y;
                        if (!owner.RivalVaultSegmentClear(current, candidate, seconds, contact) ||
                            !owner.IsRivalSpaceClear(candidate, spatialSlot, .64f)) continue;
                        proposed = candidate; recovered = true; break;
                    }
                    if (!recovered)
                    {
                        // Collision-resolved waiting at the last admitted pose
                        // is preferable to occupying another fighter's capsule.
                        // No landing is declared until a free support exists.
                        groundWindowVaultDebt -= seconds;
                        verticalSpeed = Mathf.Max(-12f, verticalSpeed - 21.5f * seconds);
                        continue;
                    }
                    travel = proposed - current;
                }
                CollisionFlags flags = CollisionFlags.None;
                if (!nativeReceiver) transform.position = proposed;
                else
                {
                    flags = capsule.Move(travel);
                    if (!IsAlive) return true;
                }
                Vector3 actual = transform.position;
                groundWindowVaultDebt -= seconds;
                if (!groundWindowVaultFalling)
                {
                    groundWindowArc.elapsed = Mathf.Min(groundWindowArc.duration, groundWindowArc.elapsed + seconds);
                    verticalSpeed = groundWindowArc.UpSpeedAt(groundWindowArc.elapsed);
                    if ((flags & (CollisionFlags.Sides | CollisionFlags.Above)) != 0 ||
                        (actual - proposed).sqrMagnitude > .055f * .055f ||
                        (flags & CollisionFlags.Below) != 0 && verticalSpeed < 0f &&
                        groundWindowArc.elapsed < groundWindowArc.duration - .025f)
                        AbortGroundWindowArc();
                }
                else
                {
                    verticalSpeed = Mathf.Max(-12f, verticalSpeed - 21.5f * seconds);
                    if (owner.TryRivalVaultSupport(actual, out float actualSupport, false, .60f))
                    {
                        bool touching = virtualBody ? actual.y >= actualSupport - .055f && actual.y <= actualSupport + .085f :
                            capsule.isGrounded || (flags & CollisionFlags.Below) != 0;
                        if (touching)
                        {
                            verticalSpeed = -1.5f;
                            // A half-metre sill is not a completed ground landing.
                            // Continue the small checked escape until real floor.
                            if (actualSupport <= Mathf.Max(groundWindowLaunchSupport, groundWindowLandingSupport) + .27f &&
                                owner.IsRivalSpaceClear(actual, spatialSlot, .64f))
                            { grounded = true; FinishGroundWindowVault(now); }
                        }
                    }
                }
            }
            Vector3 after = transform.position;
            owner.TrackRivalPosition(spatialSlot, this, after);
            if (virtualBody) owner.ClearRivalContact(spatialSlot);
            else owner.UpdateRivalContact(spatialSlot, transform, after, grounded,
                lastCameraRelevant && HasVisibleBody, playerDistanceSquared, now);
            Vector3 actualTravel = after - before; actualTravel.y = 0f;
            UpdateFireSettling(now, actualTravel, dt, false);
            if (actualTravel.sqrMagnitude > .000001f)
                TurnTowardsTravel(actualTravel, dt);
            if (hitReceiver != null) hitReceiver.Publish();
            if (hasAnimations && visualRoot != null && visualRoot.activeSelf && !detailedRenderingSuppressed)
            {
                UpdateAnimationBlend(Mathf.Clamp01(actualTravel.magnitude / Mathf.Max(.001f, dt) / 1.4f), dt);
                TickRivalLocomotion(actualTravel, dt);
            }
            return true;
        }

        private Transform playerTarget;
        private AarisOfflineHealth playerTargetHealth;
        private AarisBattleActions playerActions;
        // Cache stance-aware collision bodies; do not GetComponent in LOS ray hot paths.
        private CharacterController playerTargetCapsule, targetCapsule;
        private Transform cachedTargetCapsuleOwner;
        // The same hidden rival may receive multiple abstract shots. Cache
        // its managed component after the first native TryGetComponent, but
        // invalidate on target, health or destroyed-component changes.
        private Transform cachedVirtualDamageTarget;
        private AarisOfflineHealth cachedVirtualDamageHealth;
        private AarisOfflineRival cachedVirtualDamageRival;
        private GameObject visualRoot;
        // Near attackers must remain physical/targetable behind the camera.
        // Renderer-only culling removes their skinning/shadow submissions
        // without disabling their gameplay transform or physical capsule.
        private Renderer[] detailedRenderers;
        private bool[] authoredRendererForcedOff;
        private Animator detailedAnimator;
        private bool authoredAnimatorEnabled;
        private bool detailedRenderingSuppressed;
        private bool virtualBody;
        private bool lastCameraRelevant;
        private bool wasWithinDetailedDistance;
        private float nextCameraProbe;
        private bool spreadNextCameraProbe;

        // A pan or a slow frame can wake a whole group together. Distribute
        // just their next distance/visibility checks across the next 120 ms.
        // Adjacent spawn slots use different phases. No change to AI clocks.
        internal static float CameraProbeRecoveryDelay(int slot)
        {
            return .021f + (Mathf.Max(0, slot) * 37 % 100) * .001f;
        }
        // Beyond 485m the bot has no render/receiver. Check proximity at
        // 10Hz rather than fetching two Transforms on every rendered frame.
        // Simulation ticks still take priority; no AI/kill-feed tick is lost.
        private bool dormantOutOfVisualRange;
        // Off-camera virtual rivals need no per-render-frame transform reads.
        private bool dormantOffscreenVirtual;
        private bool centrallyDormant;
        internal float NextDormantWakeTime => dormantOutOfVisualRange
            ? Mathf.Min(nextFarSimulation, nextDormantProximityProbe)
            : Mathf.Min(nextFarSimulation,
                Mathf.Min(nextDormantProximityProbe, nextCameraProbe));

        internal static bool RequiresFrameMotion(float square) =>
            square < FarSimulationDistance * FarSimulationDistance;

        internal bool DormantSimulationDue(float now) => now >= nextFarSimulation;

        // Distribute a full roster over its existing 350 ms phases, with two
        // extra turns for rounding and backlog recovery. Cheap visibility-only
        // wakes do not spend this quota. At a steady 60/30/10 Hz allow 7/12/31.
        internal static int DormantTurnLimit(int population, float frameSeconds)
        {
            float interval = Mathf.Clamp(frameSeconds, 1f / 120f, .1f);
            return Mathf.CeilToInt(population * interval / FarSimulationInterval) + 2;
        }

        internal void TickDormantFromDirector(float now, Vector3 playerPosition)
        {
            // The director already verified the match and this rival's HP.
            // Use its sampled player position and time across the whole batch.
            TickRival(now, playerPosition);
        }

        internal void ForceDormantProximityProbe()
        {
            // Teleports wake presentation only; never advance combat clocks.
            nextDormantProximityProbe = 0f;
            spreadNextCameraProbe = true;
            nextCameraProbe = 0f;
        }

        internal bool RequestCameraProbe(bool relevant, float now)
        {
            if (lastCameraRelevant == relevant) return false;
            spreadNextCameraProbe = true;
            nextCameraProbe = now;
            if (dormantOutOfVisualRange) nextDormantProximityProbe = now;
            return centrallyDormant;
        }

        private void SetCentralDormancy(bool dormant)
        {
            if (centrallyDormant == dormant) return;
            centrallyDormant = dormant;
            if (owner != null)
                owner.RegisterDormantRival(spatialSlot, this, dormant);
            enabled = !dormant;
        }

        private float nextDormantProximityProbe;
        // A separate low-triangle visual keeps 4x targets visible beyond 155 m
        // without loading distant Humanoid rigs or changing close-up quality.
        private GameObject farVisualRoot;
        private static Mesh sharedFarVisualMesh;
        private static Material sharedFarVisualMaterial;
        private static MaterialPropertyBlock distantPalette;
        private static readonly int OutfitTint = Shader.PropertyToID("_OutfitTint");
        internal const float FarVisualDistance = 485f;
        private const float DetailedDistance = 155f;
        private const float PhysicalReturnDistance = 145f;
        private bool visualBuilt;
        private float nextVisualCheck, staggeredVisualDelay;
#if UNITY_ANDROID && !UNITY_EDITOR
        private float rigAdmissionDeadline = -1f;
        private float proxyAdmissionDeadline = -1f;
#endif
        // A hidden close Humanoid still retains its skinned meshes and
        // PlayableGraph. Retire it after sustained distance and rebuild the
        // SAME authored rig on return; the shared far LOD stays visible.
        private const float RigRetireDistance = 190f;
        private const float RigRetireAfterSeconds = 5f;
        private float rigFarSince = -1f;
        private static int lastRigRetireFrame = -1;
        private int medkits = 1;
        internal const float MedkitUseSeconds = 4f;
        private const float HealQuietSeconds = 2.5f;
        private float healingUntil, reloadUntil, lastThreatAt = -1000f;
        private Vector3 healStartPosition;

        private bool UpdateSurvivalHealing(float now, Vector3 position,
            bool retreating, bool exposed, bool movingToCover)
        {
            if (exposed) lastThreatAt = now;
            bool unsafeToHeal = health == null || health.IsDead || medkits <= 0 ||
                retreating || exposed || movingToCover || groundWindowVaultActive || now < reloadUntil ||
                now - lastThreatAt < HealQuietSeconds ||
                !virtualBody && (capsule == null || !capsule.isGrounded);
            if (unsafeToHeal)
            {
                healingUntil = 0f;
                return false;
            }
            if (healingUntil > 0f)
            {
                // A push, falling support or state transition cannot complete
                // a medkit begun at another position.
                if ((position - healStartPosition).sqrMagnitude > .12f * .12f)
                {
                    healingUntil = 0f;
                    return false;
                }
                if (now >= healingUntil)
                {
                    healingUntil = 0f;
                    if (health.CurrentHealth < health.MaximumHealth)
                    {
                        medkits--;
                        health.RestoreHealth(45f);
                    }
                }
                return true;
            }
            if (health.CurrentHealth >= health.MaximumHealth * .5f) return false;
            healingUntil = now + MedkitUseSeconds;
            healStartPosition = position;
            // Stop the stored movement intent as soon as channeling begins;
            // no stale sprint or separation impulse moves a healing actor.
            horizontalVelocity = Vector3.zero;
            return true;
        }
        private float nextLootAt, nextSupplyLootAt, landingKitAt;
        private AarisWeaponPickup scavengeTarget;
        private AarisWeaponState scavengeState;
        private bool approachingPickup;

        private void SetScavengeTarget(AarisWeaponPickup pickup)
        {
            scavengeTarget = pickup;
            scavengeState = pickup != null ? pickup.State : null;
            approachingPickup = false;
        }
        private AarisWeaponSpec carriedGun;
        private int carriedMagazine, carriedReserve;
        private uint remoteLootSeed;
        private bool remoteLoadoutGiven;
        private Collider[] coverCandidates;
        // Nearby settlements can fill the small unordered NonAlloc result.
        // Retry only saturated damage-triggered searches in a reusable buffer.
        private Collider[] crowdedCoverCandidates;
        private Vector3 coverDestination;
        private float coverUntil, nextCoverQuery, nextHitReaction;
        private Transform virtualCoverTarget;
        private float virtualCoverUntil;
        // Briefly remember the real rival who landed damage. This is bot-vs-bot
        // awareness only; player attack reservations still require the director.
        private AarisOfflineRival recentRivalAttacker;
        private float recentRivalAttackerUntil;
        internal AarisOfflineHealth Health => health;
        // Outside the combat range, save mobile CPU with a roughly 3 Hz brain.
        // Camera-visible movement remains at the gameplay frame rate.
        private const float FarSimulationDistance = 90f;
        private const float FarSimulationInterval = 0.35f;
        // Sparse far ticks can span two frames on a 15 FPS phone; do not
        // truncate ordinary 133 ms travel, but cap extreme app-resume hitches.
        private float nextFarSimulation, lastSimulationTime, lastMovementTime, lastVaultMovementTime;
        // Visible abstract actors follow one already checked ground segment.
        // Their real root, receiver and aim point stay at the same pose.
        // The brain chooses new intent; presentation entry may validate the
        // existing velocity once. The small ordinary frame step has no
        // perception, terrain/cover ray or allocation.
        private bool smoothVirtualMotion, virtualMotionActive, virtualMotionUsesTravelFacing;
        private Vector3 virtualMotionFacing, virtualTravelSinceThink;
        private float virtualMotionSpeed;
        // Component construction follows the director's staggered roster
        // spawn. Reserve the bounded route for real and synthetic actors
        // before first visibility; no camera-wake allocation or mode change.
        private readonly Vector3[] virtualMotionPath = new Vector3[27];
        private int virtualMotionPoint, virtualMotionPointCount;

        internal static float MovementDelta(float now, float previous,
            float frameDelta, bool abstractBody)
        {
            float elapsed = Mathf.Max(0f, now - previous);
            return Mathf.Min(elapsed, abstractBody ? 0.46f :
                Mathf.Clamp(frameDelta, 0f, 0.12f));
        }

        private float ConsumeMovementDelta(float now)
        {
            float dt = MovementDelta(now, lastMovementTime, Time.deltaTime, virtualBody);
            lastMovementTime = now;
            return dt;
        }

        private void CarryVisibleVirtualMotion(float now)
        {
            // Only presentation entry may carry the existing velocity to
            // the UNCHANGED next brain deadline plus one checked frame. No overdue motion, new
            // tactical intent, perception, firing or loot is processed here.
            if (!smoothVirtualMotion || virtualMotionActive || groundWindowVaultActive ||
                virtualMotionPath == null || healingUntil > 0f || horizontalVelocity.sqrMagnitude < .0001f) return;
            float seconds = Mathf.Clamp(nextFarSimulation - now, 0f, FarSimulationInterval);
            if (seconds <= .00001f) return;
            // A due turn is serviced on a rendered frame, which can arrive
            // up to one capped movement frame after its nominal deadline.
            // Check that small headroom now; never enlarge the actual frame dt.
            seconds += .12f;
            Vector3 velocity = Vector3.ClampMagnitude(horizontalVelocity, owner.RivalUnarmedSprintSpeed);
            if (!owner.TryVirtualMotionPath(transform.position, velocity * seconds,
                virtualMotionPath, out int count, out _)) return;
            virtualMotionPoint = 1;
            virtualMotionPointCount = count;
            virtualMotionSpeed = velocity.magnitude;
            virtualMotionFacing = velocity;
            virtualMotionUsesTravelFacing = true;
            virtualMotionActive = true;
            // Discard invisible time before admission. At the next AI tick
            // simulationDelta changes intent only; it never translates this
            // carried interval a second time.
            lastMovementTime = now;
            SetCentralDormancy(false);
        }

        private void AdvanceVisibleVirtualMotion(float now)
        {
            if (!virtualMotionActive)
            {
                // A retained detailed rig can be virtual in the 145-155m
                // return band. Its idle blend and aim turn must still settle
                // every rendered frame after a checked segment ends.
                if (smoothVirtualMotion && virtualBody && lastCameraRelevant &&
                    visualRoot != null && visualRoot.activeSelf &&
                    !detailedRenderingSuppressed && !groundWindowVaultActive)
                {
                    float stillDelta = Mathf.Clamp(Time.deltaTime, 0f, .12f);
                    AnimateVisibleVirtualTravel(Vector3.zero, stillDelta);
                    if (!virtualMotionUsesTravelFacing)
                        TurnTowardsTravel(virtualMotionFacing, stillDelta);
                }
                return;
            }
            if (!virtualBody || !lastCameraRelevant || groundWindowVaultActive || virtualMotionPath == null)
            {
                virtualMotionActive = false;
                return;
            }
            float dt = MovementDelta(now, lastMovementTime, Time.deltaTime, false);
            lastMovementTime = now;
            if (dt <= 0f) return;
            Vector3 before = transform.position, after = before;
            float remaining = virtualMotionSpeed * dt;
            // At ordinary capped speed/frame time this crosses at most three
            // or four .24m samples. Every floor/cover sample was validated on
            // the brain tick; no ray, allocation or extra AI work occurs here.
            for (int n = 0; n < 27 && remaining > .00001f &&
                virtualMotionPoint < virtualMotionPointCount; n++)
            {
                Vector3 delta = virtualMotionPath[virtualMotionPoint] - after;
                float horizontal = Mathf.Sqrt(delta.x * delta.x + delta.z * delta.z);
                if (horizontal <= .00001f) { virtualMotionPoint++; continue; }
                float travel = Mathf.Min(horizontal, remaining);
                after += delta * (travel / horizontal);
                remaining -= travel;
                if (travel >= horizontal) virtualMotionPoint++;
            }
            // One bounded native Move preserves contact/obstacle authority.
            // PhysX publishes the CCT's hidden query actor on its fixed clock;
            // the exact companion query shape is published after the final pose.
            // Hidden actors retain their scheduled transform-only simulation.
            if (capsule == null || !capsule.enabled)
            {
                virtualMotionActive = false;
                return;
            }
            Vector3 requested = after;
            // Abstract paths deliberately stay above their support surface.
            // A visible native body must spend that clearance in its single
            // collision-resolved Move; otherwise horizontal travel lifts the
            // capsule off the floor and disables the detailed foot solver.
            // Keep the planned points and horizontal step unchanged. PhysX
            // resolves the actual floor/obstacle, never a Transform snap.
            capsule.Move(requested - before -
                Vector3.up * AarisOfflineBRDirector.VirtualGroundClearance);
            // Vehicle contact can kill synchronously inside native Move.
            // OnDied already removed the roster and disabled the receiver.
            if (!IsAlive) { virtualMotionActive = false; return; }
            after = transform.position;
            owner.TrackRivalPosition(spatialSlot, this, after);
            Vector3 actual = after - before;
            virtualTravelSinceThink += actual;
            Vector3 actualPlanar = actual; actualPlanar.y = 0f;
            horizontalVelocity = actualPlanar / dt;
            Vector3 disagreement = after - requested; disagreement.y = 0f;
            if (disagreement.sqrMagnitude > .025f * .025f || Mathf.Abs(after.y - requested.y) > .16f)
            {
                // Never retain support points that native collision stopped
                // us from reaching. The next ordinary brain turn replans.
                virtualMotionActive = false;
                horizontalVelocity = Vector3.zero;
            }
            Vector3 facing = virtualMotionUsesTravelFacing && actualPlanar.sqrMagnitude > .000001f
                ? actualPlanar : virtualMotionFacing;
            if (facing.sqrMagnitude > .000001f)
                TurnTowardsTravel(facing, dt);
            AnimateVisibleVirtualTravel(actualPlanar, dt);
            if (hitReceiver != null) hitReceiver.Publish();
            if (virtualMotionPoint >= virtualMotionPointCount) virtualMotionActive = false;
        }

        private void AnimateVisibleVirtualTravel(Vector3 actualTravel, float dt)
        {
            if (dt <= 0f || !hasAnimations || visualRoot == null ||
                !visualRoot.activeSelf || detailedRenderingSuppressed) return;
            actualTravel.y = 0f;
            float groundSpeed = actualTravel.magnitude / dt;
            UpdateAnimationBlend(Mathf.Clamp01(groundSpeed / 1.4f), dt);
            TickRivalLocomotion(actualTravel, dt);
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        // Six 10Hz phases distribute distant capsules across rendered frames.
        private float farSimulationPhase;
#endif
        private float avoidanceHandedness;
        private int spatialSlot = -1;
        internal int SpatialSlot => spatialSlot;
        private bool canSee;
        private PlayableGraph graph;
        private AnimationMixerPlayable animations;
        private bool hasAnimations;
        public bool IsAlive => health != null && !health.IsDead;
        internal GameObject KillingAttacker => health != null && health.IsDead ? health.KillingAttacker : null;
        // The physical collider may spawn before its streamed visual. Do not
        // permit invisible opponents to claim player attack slots or Red-Lock.
        internal bool HasVisibleBody =>
            (visualRoot != null && visualRoot.activeInHierarchy) ||
            (farVisualRoot != null && farVisualRoot.activeInHierarchy);
        // Only centrally dormant, off-camera bots can trust their cached
        // coordinates for early aim rejection. Live/visible actors may be
        // teleported by gameplay or QA and must use their actual Transform.
        internal bool IsDormantAimInvisible => centrallyDormant && !lastCameraRelevant;

        // Called only by the opt-in performance overlay, never per AI frame.
        internal void AccumulatePerfSample(ref AarisOfflineBRDirector.RivalPerfSample sample)
        {
            if (centrallyDormant) sample.dormant++;
            if (virtualBody) sample.virtualBodies++;
            if (visualRoot != null && visualRoot.activeInHierarchy)
                sample.detailedRigs++;
            if (farVisualRoot != null && farVisualRoot.activeInHierarchy)
                sample.farMeshes++;
            if (capsule != null && capsule.enabled)
                sample.physicalReceivers++;
        }

        internal void Initialize(AarisOfflineBRDirector director, AarisOfflineHealth self,
            Transform victim, AarisOfflineHealth victimHealth, int encounterSlot)
        {
            owner = director;
            spatialSlot = encounterSlot;
            approach = StyleFor(encounterSlot);
            remainingWalls = approach == Approach.Push ? 2 : 1;
            deployAfter = peekAfter = peekingUntil = nextExposureProbe = nextShelterAttempt = 0f;
            retryCloser = false;
            swingSign = (encounterSlot & 1) == 0 ? 1f : -1f;
            physicalThinkPending = alternativePending = false;
            patrolProgress = default;
            patrolDetour = default;
            rivalNextCrouchAt = Time.time + .8f + (encounterSlot % 7) * .19f;
            rivalLastStanceShapeAt = Time.time;
            health = self;
            deathHandled = false;
            strikeVelocity = dodgeDirection = Vector3.zero;
            strikeUntil = strikeRemaining = dodgeUntil = nextDodgeCheck = 0f;
            observedDriver = null;
            target = null;
            targetHealth = null;
            cachedVirtualDamageTarget = null;
            cachedVirtualDamageHealth = null;
            cachedVirtualDamageRival = null;
            investigateUntil = reactionAt = 0f;
            lastConfirmedSightAt = -1f;
            contactSearch = default;
            combatStep = default;
            engagedOpponent = recentlyLostOpponent = null;
            rememberOpponentUntil = 0f;
            aimSettledSince = -1f;
            burstRemaining = 0;
            cornerHoldUntil = breakawayUntil = nextBreakaway = 0f;
            lastKnownPosition = default;
            playerTarget = victim;
            playerTargetHealth = victimHealth;
            playerTargetCapsule = victim != null ? victim.GetComponent<CharacterController>() : null;
            playerActions = victim != null ? victim.GetComponent<AarisBattleActions>() : null;
            TryGetComponent(out capsule);
            health.Died += OnDied;
            health.Damaged += OnDamaged;
            turnOffset = UnityEngine.Random.Range(-12f, 12f);
            avoidanceHandedness = UnityEngine.Random.value < 0.5f ? 1f : -1f;
            lastMovementTime = lastSimulationTime = Time.time;
            nextFarSimulation = Time.time; // First distant update remains immediate.
#if UNITY_ANDROID && !UNITY_EDITOR
            // Each of the 100 seats owns a phase of the same 350 ms cycle.
            farSimulationPhase = encounterSlot * (FarSimulationInterval / 100f);
#endif
            // Touchdowns already arrive on separate frames. A high seat
            // number must not hide a visible fighter for another 1.5 seconds.
            staggeredVisualDelay = Time.time + (encounterSlot % 5) * .015f;
            nextCameraProbe = Time.time;
            SetScavengeTarget(null);
            nextLootAt = Time.time + encounterSlot * 0.035f + 1f;
            landingKitAt = Time.time + 6f + (encounterSlot % 5) * .55f;
            remoteLootSeed = 0x9E3779B9u ^ ((uint)encounterSlot + 1u);
            // Register distant rivals as logical fighters from the first frame.
            // Do not register 100 expensive PhysX character capsules briefly
            // only to turn them off on the next scheduled simulation tick.
            float spawnDistanceSqr = (transform.position - victim.position).sqrMagnitude;
            wasWithinDetailedDistance = spawnDistanceSqr < DetailedDistance * DetailedDistance;
            // Offscreen 90-155m rivals spawn math-only; nearby visible
            // rivals keep a real collision receiver for hitscan and cover.
            bool spawnCameraRelevant = spawnDistanceSqr >=
                FarSimulationDistance * FarSimulationDistance &&
                wasWithinDetailedDistance &&
                owner.IsDistantRivalOnScreen(transform.position);
            lastCameraRelevant = spawnCameraRelevant;
            if (spawnDistanceSqr >= DetailedDistance * DetailedDistance ||
                (spawnDistanceSqr >= FarSimulationDistance * FarSimulationDistance &&
                 !spawnCameraRelevant))
            {
                virtualBody = true;
                SetNativeReceiverEnabled(false);
            }
            else
            {
                EnsurePhysicalReceiver();
                EnsurePhysicalCombatBuffers();
            }
            // Keep an on-screen silhouette at touchdown. The regular rig
            // budget admits the animator on a separate frame on Android.
            bool visibleOnLanding = spawnDistanceSqr < FarVisualDistance * FarVisualDistance &&
                owner.IsDistantRivalOnScreen(transform.position);
#if !UNITY_ANDROID || UNITY_EDITOR
            if (spawnDistanceSqr < 55f * 55f ||
                (spawnDistanceSqr < 100f * 100f && visibleOnLanding))
                BuildVisual();
#endif
            if (visibleOnLanding && visualRoot == null) BuildDistantVisual();
            // A close rival can physically fight behind the player, but its
            // newly instantiated renderer must not emit hidden shadow draws.
            if (visualRoot != null)
                SetDetailedRenderVisibility(visibleOnLanding);
        }

        // Retain a native collision body only once an actor is physically
        // nearby or camera-visible within the scoped rifle hit range.
        private CharacterController EnsurePhysicalReceiver()
        {
            if (capsule == null)
            {
                capsule = gameObject.AddComponent<CharacterController>();
                // Configure before the one native admission. Measuring a
                // freshly resized, already-enabled CCT sees its old query shape.
                capsule.enabled = false;
                capsule.height = 1.8f;
                capsule.radius = 0.31f;
                capsule.center = new Vector3(0f, 0.9f, 0f);
                capsule.stepOffset = RivalGroundStep;
                capsule.skinWidth = 0.05f;
                capsule.slopeLimit = 43f;
            }
            if (!capsule.enabled) capsule.enabled = true;
            if (hitReceiver == null)
                hitReceiver = AarisRivalHitReceiver.Create(capsule);
            if (hitReceiver != null)
            {
                BindRivalHeadQuery();
                hitReceiver.SetActive(true);
                PublishRivalFarHeadQuery();
            }
            return capsule;
        }

        private void SetNativeReceiverEnabled(bool value)
        {
            if (!value)
            {
                // Restore the authored layer before unregistering the CCT.
                // A sleeping MonoBehaviour alone does not disable a stationary
                // visible hit receiver; camera/body ownership does.
                if (hitReceiver != null) hitReceiver.SetActive(false);
                if (capsule != null && capsule.enabled) capsule.enabled = false;
                return;
            }
            if (capsule == null) return;
            bool admitted = !capsule.enabled;
            if (admitted) capsule.enabled = true;
            if (hitReceiver == null && admitted)
                hitReceiver = AarisRivalHitReceiver.Create(capsule);
            if (hitReceiver != null)
            {
                BindRivalHeadQuery();
                hitReceiver.SetActive(true);
                PublishRivalFarHeadQuery();
            }
        }

        // Destroy only a disabled, distant, off-camera hit receiver after
        // a quiet dwell. Never retire local movement or camera-visible hits.
        // One teardown per frame bounds native destruction spikes.
        private void RetireUnusedPhysicalReceiver(float now, float playerDistanceSqr,
            bool needsPhysicalReceiver)
        {
            if (capsule == null || needsPhysicalReceiver || !virtualBody ||
                playerDistanceSqr < ReceiverRetireDistance * ReceiverRetireDistance)
            {
                receiverUnusedSince = -1f;
                return;
            }
            if (capsule.enabled) { receiverUnusedSince = -1f; return; }
            if (receiverUnusedSince < 0f) receiverUnusedSince = now;
            if (now - receiverUnusedSince < ReceiverRetireAfterSeconds ||
                lastReceiverRetireFrame == Time.frameCount) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            // Disposal releases the query Rigidbody/collider hierarchy as well
            // as the movement capsule. Admit it before changing retry state so
            // an earlier model/scene import cannot share this teardown frame.
            if (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                AarisMobileStreamingFrameGate.Work.RivalReceiver, true)) return;
            long retirementStarted = AarisMobileStreamingFrameGate.Timestamp();
#endif
            lastReceiverRetireFrame = Time.frameCount;
            CharacterController retired = capsule;
            if (hitReceiver != null) { hitReceiver.Dispose(); hitReceiver = null; }
            capsule = null;
            receiverUnusedSince = -1f;
#if UNITY_ANDROID && !UNITY_EDITOR
            AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
#endif
            Destroy(retired);
#if UNITY_ANDROID && !UNITY_EDITOR
            AarisMobileStreamingFrameGate.RecordMeasuredWork(
                AarisMobileStreamingFrameGate.Work.RivalReceiver, retirementStarted);
#endif
        }

        private void EnsurePhysicalCombatBuffers()
        {
            if (sightHits != null) return;
            // Normal matches bind prewarmed slot-owned scratch arrays. A nearby
            // actor does not allocate these four arrays on its arrival frame.
            if (owner != null && owner.TryGetRivalCombatQueries(spatialSlot,
                out sightHits, out crowdedSightHits, out coverCandidates,
                out crowdedCoverCandidates)) return;
            // Isolated editor fixtures and unsupported external actors can
            // initialize without the director loading lifecycle. Keep their
            // safe one-time fallback; ordinary Begin waits for prewarming.
            sightHits = new RaycastHit[20];
            crowdedSightHits = new RaycastHit[128];
            coverCandidates = new Collider[24];
            crowdedCoverCandidates = new Collider[128];
        }

        // Cache once at rig creation: never traverse the Humanoid hierarchy
        // on a camera tick. Preserve authored forceRenderingOff flags.
        private void CacheDetailedRenderers()
        {
            if (visualRoot == null) return;
            detailedRenderers = visualRoot.GetComponentsInChildren<Renderer>(true);
            RememberRendererDefaults();
        }

        private void RememberRendererDefaults()
        {
            authoredRendererForcedOff = new bool[detailedRenderers.Length];
            for (int i = 0; i < detailedRenderers.Length; i++)
                authoredRendererForcedOff[i] = detailedRenderers[i] != null &&
                    detailedRenderers[i].forceRenderingOff;
            detailedRenderingSuppressed = false;
        }

        // Called at most on the existing camera/visual transition ticks.
        // No new allocations, shader changes, material swaps or colliders.
        private void SetDetailedRenderVisibility(bool cameraRelevant)
        {
            if (visualRoot == null || !visualRoot.activeSelf ||
                detailedRenderers == null) return;
            bool suppress = !cameraRelevant;
            if (detailedRenderingSuppressed != suppress)
            {
                detailedRenderingSuppressed = suppress;
                if (suppress && hitReceiver != null) hitReceiver.ClearHeadPose();
                for (int i = 0; i < detailedRenderers.Length; i++)
                {
                    Renderer renderer = detailedRenderers[i];
                    if (renderer != null)
                        renderer.forceRenderingOff = suppress ||
                            authoredRendererForcedOff[i];
                }
                if (detailedAnimator != null && authoredAnimatorEnabled)
                    detailedAnimator.enabled = !suppress;
            }
            if (hasAnimations && graph.IsValid() && graph.IsPlaying() == suppress)
            {
                if (suppress) graph.Stop();
                else
                {
                    SynchronizeAnimationPose();
                    graph.Play();
                }
            }
        }

        private void BuildVisual()
        {
            // Reuse the existing textured tactical body and five material
            // slots. Rival presentation omits the player's coat/face add-ons;
            // distance/camera culling and bounded rig reuse stay unchanged.
            if (owner == null || visualBuilt) return;
            visualBuilt = true;
            PrepareRivalHeldWeaponSlot();
            owner.ResolveRivalAssets(out GameObject prefab, out Avatar cachedAvatar,
                out AnimationClip idle, out AnimationClip run);
            if (prefab == null)
            {
                BuildFallbackSilhouette();
                return;
            }
            GameObject visual = owner.TakeRetiredRivalRig(transform);
            bool reusedRig = visual != null;
            if (!reusedRig) visual = Instantiate(prefab, transform, false);
            // Use the validation snapshot for this rig's lifetime. Scanning
            // a second time here traversed every bone and allocated another
            // renderer array even for an already fitted, recycled rig.
            if (!AarisOfflineBRDirector.TryGetRivalRenderers(visual, out Renderer[] renderers))
            {
                Destroy(visual);
                BuildFallbackSilhouette();
                return;
            }
            visual.name = "Rival humanoid visual";
            visualRoot = visual;
            detailedRenderers = renderers;
            RememberRendererDefaults();
            if (!reusedRig) owner.PrepareImportedRival(visual, detailedRenderers);
            var animator = visual.GetComponentInChildren<Animator>(true);
            if (animator == null) animator = visual.AddComponent<Animator>();
            detailedAnimator = animator;
            authoredAnimatorEnabled = animator.enabled;
            if (cachedAvatar != null && cachedAvatar.isValid && cachedAvatar.isHuman)
                animator.avatar = cachedAvatar;
            // Native skinning must not continue while the rig is off-screen.
            // Keep the original high-quality close mesh and its materials.
            foreach (Renderer renderer in detailedRenderers)
                if (renderer is SkinnedMeshRenderer skin)
                    skin.updateWhenOffscreen = false;
            // Recycled rigs already have their exact authored skeleton fitted
            // and cached LOCAL transform. Applying the scale again would
            // shrink the model each time a bot returns from 190 metres away.
            bool boneFitted = reusedRig || TryFitHumanoidModel(visual.transform, animator);
            if (!boneFitted)
            {
                Bounds bounds = new Bounds();
                bool found = false;
                foreach (var render in detailedRenderers)
                {
                    if (!render.enabled || !render.gameObject.activeInHierarchy) continue;
                    if (!found) { bounds = render.bounds; found = true; }
                    else bounds.Encapsulate(render.bounds);
                }
                if (found && bounds.size.y > .01f && bounds.size.y < 1000f)
                {
                    float scale = Mathf.Clamp(RivalBodyHeight / bounds.size.y, .02f, 25f);
                    visual.transform.localScale *= scale;
                    float low = float.PositiveInfinity;
                    foreach (var render in detailedRenderers)
                        if (render.enabled && render.gameObject.activeInHierarchy)
                            low = Mathf.Min(low, render.bounds.min.y);
                    if (!float.IsInfinity(low))
                        visual.transform.position += Vector3.up * (transform.position.y - low);
                }

            }
            // A failed Avatar/clip import must not disable native culling:
            // the prefab may still have its authored Animator controller.
            // Apply culling before the graph-only early exit as well.
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.CullCompletely;
            if (reusedRig && animator.enabled) animator.Rebind();
            if (animator.avatar == null || !animator.avatar.isValid ||
                !animator.avatar.isHuman || idle == null || run == null) return;
            graph = PlayableGraph.Create("Aaris Offline Rival");
            graph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);
            AnimationClip walk = owner.RivalWalk;
            AnimationClip sprint = walk != null ? owner.RivalSprint : null;
            animations = walk != null ? AnimationMixerPlayable.Create(graph, sprint != null ? 4 : 3)
                : AnimationMixerPlayable.Create(graph, 2);
            graph.Connect(AnimationClipPlayable.Create(graph, idle), 0, animations, 0);
            runPlayable = AnimationClipPlayable.Create(graph, run);
            graph.Connect(runPlayable, 0, animations, 1);
            if (walk != null)
            {
                walkPlayable = AnimationClipPlayable.Create(graph, walk);
                walkPlayable.SetSpeed(0d);
                walkPlayable.SetApplyFootIK(false);
                graph.Connect(walkPlayable, 0, animations, 2);
            }
            rivalWalkSeconds = walk != null ? walk.length : 0f;
            if (sprint != null)
            {
                sprintPlayable = AnimationClipPlayable.Create(graph, sprint);
                sprintPlayable.SetSpeed(0d);
                sprintPlayable.SetApplyFootIK(false);
                graph.Connect(sprintPlayable, 0, animations, 3);
            }
            rivalSprintSeconds = sprint != null ? sprint.length : 0f;
            runPlaybackSpeed = -1f;
            AnimationPlayableOutput.Create(graph, "Local rival animation", animator)
                .SetSourcePlayable(animations);
            hasAnimations = true;
            ConfigureRivalStride(run);
            SynchronizeAnimationPose();
            owner.FitAnimatedRivalBody(visual.transform, animator, detailedRenderers);
            CacheRivalPoseBones();
            graph.Play();
        }

        private void SynchronizeAnimationPose()
        {
            if (!hasAnimations || !graph.IsValid() || !animations.IsValid() ||
                detailedAnimator == null || owner == null) return;
            RestoreRivalNativePose();
            if (rivalPoseReady) RestoreRivalBodyScale(visualRoot.transform);
            float speed = rivalMotionSampled ? rivalActualSpeed : horizontalVelocity.magnitude;
            rivalCrouchPose = rivalCrouchAmount;
            visualBlend = Mathf.Clamp01(speed / 1.4f);
            ApplyRivalGait(speed, 0f, true);
            // The pose clock is actual travelled distance. Reappearing after
            // culling restores the current phase without running in place.
            runPlaybackSpeed = 0f;
            if (runPlayable.IsValid())
            {
                runPlayable.SetSpeed(0d);
                SampleRivalGait();
            }
            // A pooled off-screen rig may still be marked culled. Evaluate
            // its initial pose once before restoring ordinary native culling.
            AnimatorCullingMode culling = detailedAnimator.cullingMode;
            detailedAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            graph.Evaluate(0f);
            detailedAnimator.cullingMode = culling;
        }

        // Called only on the existing 0.55s staggered visual tick.
        // Never retire a visible rig, or one lacking its far LOD in the
        // 155-485m visual band. At most one native hierarchy per frame.
        private void RetireHiddenRig(float now, float playerDistanceSqr)
        {
            if (visualRoot == null || visualRoot.activeSelf ||
                playerDistanceSqr < RigRetireDistance * RigRetireDistance)
            {
                rigFarSince = -1f;
                return;
            }
            if (rigFarSince < 0f) rigFarSince = now;
            if (now - rigFarSince < RigRetireAfterSeconds ||
                lastRigRetireFrame == Time.frameCount) return;
            if (playerDistanceSqr < FarVisualDistance * FarVisualDistance &&
                owner != null && owner.IsDistantRivalOnScreen(transform.position) &&
                (farVisualRoot == null || !farVisualRoot.activeInHierarchy))
                return;
#if UNITY_ANDROID && !UNITY_EDITOR
            // Retirement competes with a different bot's rig admission and
            // other native streamers just as corpse retirement does. A fence
            // installed after Destroy cannot prevent earlier work this frame.
            if (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.RivalRig, true)) return;
            long retirementStarted = AarisMobileStreamingFrameGate.Timestamp();
#endif
            lastRigRetireFrame = Time.frameCount;
            if (graph.IsValid()) graph.Destroy();
            hasAnimations = false;
            visualBlend = 0f;
            GameObject retired = visualRoot;
            // On camera exit forceRenderingOff and Animator.enabled may differ
            // from authored values. Restore them BEFORE caching this rig:
            // otherwise the next owner would inherit a permanently hidden mesh.
            if (detailedRenderers != null && authoredRendererForcedOff != null)
                for (int i = 0; i < detailedRenderers.Length; i++)
                {
                    Renderer renderer = detailedRenderers[i];
                    if (renderer != null) renderer.forceRenderingOff =
                        authoredRendererForcedOff[i];
                }
            if (detailedAnimator != null)
                detailedAnimator.enabled = authoredAnimatorEnabled;
            visualRoot = null;
            visualBuilt = false;
            detailedRenderers = null;
            authoredRendererForcedOff = null;
            detailedAnimator = null;
            detailedRenderingSuppressed = false;
            ClearRivalPoseReferences();
            rigFarSince = -1f;
            if (owner == null || !owner.RecycleRetiredRivalRig(retired))
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
#endif
                Destroy(retired);
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            AarisMobileStreamingFrameGate.RecordMeasuredWork(AarisMobileStreamingFrameGate.Work.RivalRig, retirementStarted);
#endif
        }

        // Built only once per domain and shared across all roster slots.
        // Elliptical sections are in actor metres, from the sole up. A small
        // stagger keeps the boot gap readable in both front and side views.
        internal const float RivalBodyHeight = AarisCharacterVisual.TargetHeightMetres;
        internal static Mesh DistantRivalMesh()
        {
            if (sharedFarVisualMesh != null) return sharedFarVisualMesh;
            var vertices = new List<Vector3>(150);
            var indices = new List<int>(828);
            var colors = new List<Color32>(150);
            var cloth = new Color32(105, 143, 201, 255);
            var gear = new Color32(78, 90, 101, 255);
            var leather = new Color32(58, 63, 66, 255);
            var skin = new Color32(243, 181, 148, 255);
            var cap = new Color32(142, 161, 88, 255);

            void Ring(float x, float y, float z, float width, float depth, Color32 tint,
                bool first = false, bool last = false, byte ambient = 255)
            {
                const int sides = 6;
                int start = vertices.Count;
                // Bake soft contact into the opaque mesh's unused alpha.
                // Shade under the vest, cap and cuffs, leaving RGB available
                // for fabric classification and instance colours.
                tint.a = ambient;
                for (int i = 0; i < sides; ++i)
                {
                    float theta = i * (2f * Mathf.PI / sides);
                    vertices.Add(new Vector3(x + width * Mathf.Cos(theta), y, z + depth * Mathf.Sin(theta)));
                    colors.Add(tint);
                    if (first) continue;
                    int a = start + i, b = start + (i + 1) % sides;
                    indices.Add(a - sides); indices.Add(a); indices.Add(b - sides);
                    indices.Add(b - sides); indices.Add(a); indices.Add(b);
                }
                if (!first && !last) return;
                for (int i = 1; i < sides - 1; ++i)
                {
                    indices.Add(start);
                    indices.Add(start + (first ? i : i + 1));
                    indices.Add(start + (first ? i + 1 : i));
                }
            }

            Ring(0, .85f, 0, .175f, .14f, cloth, first: true, ambient: 192);
            Ring(0, 1.02f, 0, .20f, .16f, leather, ambient: 228);
            Ring(0, 1.32f, 0, .235f, .18f, gear);
            Ring(0, 1.45f, -.02f, .21f, .14f, cloth);
            Ring(0, 1.54f, -.025f, .076f, .085f, cloth, last: true, ambient: 197);
            Ring(0, 1.51f, -.015f, .066f, .09f, skin, first: true, ambient: 179);
            Ring(0, 1.61f, -.025f, .103f, .14f, skin);
            Ring(0, 1.705f, -.03f, .115f, .15f, cap, ambient: 216);
            Ring(0, RivalBodyHeight, -.035f, .077f, .105f, cap, last: true);
            for (int side = -1; side <= 1; side += 2)
            {
                float step = -.095f * side;
                Ring(side * .18f, 0, step + .045f, .075f, .166f, leather, first: true, ambient: 149);
                Ring(side * .18f, .15f, step, .073f, .098f, leather);
                Ring(side * .15f, .45f, step * .6f + .045f, .085f, .108f, cloth);
                Ring(side * .10f, .93f, 0, .112f, .137f, cloth, last: true, ambient: 195);
                // Hands held in front, bent elbows clear of the waist.
                Ring(side * .092f, 1.135f, .225f, .064f, .095f, leather, first: true, ambient: 210);
                Ring(side * .248f, 1.18f, .042f, .071f, .112f, cloth);
                Ring(side * .212f, 1.402f, -.025f, .079f, .096f, cloth);
                Ring(side * .18f, 1.46f, -.025f, .047f, .07f, cloth, last: true);
            }
            var mesh = new Mesh { name = "Aaris shared distant humanoid" };
            mesh.SetVertices(vertices);
            mesh.SetColors(colors);
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mesh.UploadMeshData(true);
            sharedFarVisualMesh = mesh;
            return mesh;
        }

        internal static Material DistantRivalMaterial(Material template = null)
        {
            if (sharedFarVisualMaterial != null) return sharedFarVisualMaterial;
            // Keep instancing variants in player builds without broadening the
            // project's global shader stripping policy or editing authored art.
            if (template == null) template = Resources.Load<Material>("AarisRivalReadabilityMaterial");
            Shader shader = template != null ? template.shader : Resources.Load<Shader>("AarisRivalReadability");
            if (shader == null) shader = AarisShaderCache.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = AarisShaderCache.Find("Unlit/Color");
            if (shader == null) return null;
            var material = template != null && template.shader == shader
                ? new Material(template) : new Material(shader);
            material.name = "Aaris shared distant rival olive";
            material.enableInstancing = true;
            Color color = new Color(.35f, .41f, .33f, 1f);
            if (material.HasProperty("_BaseColor"))
                material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Color"))
                material.SetColor("_Color", color);
            sharedFarVisualMaterial = material;
            return material;
        }

        internal static void PrewarmDistantVisual()
        {
            if (DistantRivalMaterial() != null) DistantRivalMesh();
        }

        private void BuildDistantVisual()
        {
            if (farVisualRoot != null) return;
            Material material = DistantRivalMaterial();
            if (material == null) return;
            var distant = new GameObject("Shared distant rival LOD",
                typeof(MeshFilter), typeof(MeshRenderer));
            // Only the movement controller uses Ignore Raycast while its
            // current-pose query companion is active. Keep visual admission
            // on the actor's authored layer across subsequent LOD changes.
            distant.layer = hitReceiver != null && hitReceiver.IsActive
                ? hitReceiver.QueryCollider.gameObject.layer : gameObject.layer;
            distant.transform.SetParent(transform, false);
            // The capsule's origin hovers by its skin width above the floor.
            distant.transform.localPosition = Vector3.down * (capsule != null ? capsule.skinWidth : .05f);
            distant.GetComponent<MeshFilter>().sharedMesh = DistantRivalMesh();
            var renderer = distant.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            // A block containing only instanced properties allows repeated
            // meshes to instance instead of taking individual SRP Batcher
            // draws. Unity copies the block. No per-frame or per-bot material.
            if (SystemInfo.supportsInstancing && material.HasProperty(OutfitTint))
            {
                if (distantPalette == null) distantPalette = new MaterialPropertyBlock();
                Vector4 fabric = (spatialSlot & 3) switch
                {
                    0 => new Vector4(1.65f, 1.20f, .84f, 1f),
                    1 => new Vector4(1.08f, 1.17f, 1.42f, 1f),
                    2 => new Vector4(1.32f, 1.44f, .93f, 1f),
                    _ => new Vector4(1.56f, 1.29f, 1.13f, 1f)
                };
                distantPalette.SetVector(OutfitTint, fabric);
                renderer.SetPropertyBlock(distantPalette);
            }
            farVisualRoot = distant;
        }

        private void BuildFallbackSilhouette()
        {
            // A missing import must retain the humanoid silhouette and
            // renderer budget. Reuse an already admitted proxy if present.
            BuildDistantVisual();
            if (farVisualRoot == null) { visualBuilt = false; return; }
            visualRoot = farVisualRoot;
            farVisualRoot = null;
            visualRoot.SetActive(true);
            CacheDetailedRenderers();
        }

        // Rigs may contain enormous import/bind-pose renderer bounds.
        // Fit on the actual Humanoid skeleton before falling back to AABBs.
        private static bool TryFitHumanoidModel(Transform model, Animator animator)
        {
            if (animator == null || animator.avatar == null ||
                !animator.avatar.isValid || !animator.avatar.isHuman) return false;
            Transform head = animator.GetBoneTransform(HumanBodyBones.Head);
            Transform left = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
            Transform right = animator.GetBoneTransform(HumanBodyBones.RightFoot);
            if (head == null || left == null || right == null) return false;
            float low = Mathf.Min(left.position.y, right.position.y);
            float span = head.position.y - low;
            if (float.IsNaN(span) || float.IsInfinity(span) ||
                span < .80f || span > 2.50f) return false;
            model.localScale *= Mathf.Clamp(1.64f / span, .50f, 2f);
            Vector3 feet = (left.position + right.position) * .5f;
            feet.y = Mathf.Min(left.position.y, right.position.y);
            model.position += model.parent.position + Vector3.up * .075f - feet;
            return true;
        }

        private void Update()
        {
            RestoreRivalNativePose();
            float now = Time.time;
            // A bot previously confirmed beyond the maximum visual distance
            // has no visible body or hit receiver. Wake for its scheduled AI
            // tick OR an earlier 100ms proximity check (including teleports).
            // Close and potentially visible bots never enter this fast path.
            if (dormantOutOfVisualRange && now < nextFarSimulation &&
                now < nextDormantProximityProbe) return;
            // Proximity, camera and combat deadlines wake independently.
            if (dormantOffscreenVirtual && now < nextFarSimulation &&
                now < nextDormantProximityProbe && now < nextCameraProbe) return;
            if (owner == null || !owner.CanEngage || !IsAlive ||
                playerTarget == null || playerTargetHealth == null || playerTargetHealth.IsDead)
                return;
            TickRival(now, playerTarget.position);
        }

        private void TickRival(float now, Vector3 playerPosition)
        {
            bool wasSmoothVirtualMotion = smoothVirtualMotion;
            bool wasVirtualBody = virtualBody;
            AdvanceVisibleVirtualMotion(now);
            if (!IsAlive) return;
            // Avoid 100 square roots each rendered frame on mobile. All
            // thresholds below are distances squared; the 90m policy is unchanged.
            Vector3 probePosition = transform.position;
            float playerDistanceSqr = (playerPosition - probePosition).sqrMagnitude;
            // A scheduled visibility probe can find the very same hidden
            // body. Only skip redundant native teardown after confirming
            // distance and visibility. Simulation and moving actors still
            // follow the full path, including every representation change.
            bool hiddenProbe = centrallyDormant && now < nextFarSimulation &&
                virtualBody && !lastCameraRelevant && !virtualMotionActive && !groundWindowVaultActive;
            bool wasOutOfRange = dormantOutOfVisualRange;
            dormantOutOfVisualRange =
                playerDistanceSqr >= FarVisualDistance * FarVisualDistance;
            if (dormantOutOfVisualRange)
            {
                // 485-650m: check vehicle approach between fight ticks.
                // Beyond 650m the 350ms math-combat tick already probes
                // distance; do not separately poll 10x/sec at 1km.
                // 90-485m retains the existing fast camera/proximity probes.
                nextDormantProximityProbe = now +
                    (playerDistanceSqr >= 650f * 650f
                        ? FarSimulationInterval : 0.16f);
                if (hiddenProbe && wasOutOfRange) return;
            }
            bool wasCameraRelevant = lastCameraRelevant;
            bool cameraRelevant = wasCameraRelevant;
            if (playerDistanceSqr < FarVisualDistance * FarVisualDistance)
            {
                if (now >= nextCameraProbe)
                {
                    // Keep camera entry immediate, including the existing
                    // close-range path. Avoid a recurring wave on every probe.
                    bool reschedule = spreadNextCameraProbe || now - nextCameraProbe > .08f;
                    spreadNextCameraProbe = false;
                    if (reschedule && playerDistanceSqr >= FarSimulationDistance * FarSimulationDistance)
                        nextCameraProbe = now + CameraProbeRecoveryDelay(spatialSlot);
                    else nextCameraProbe = now + 0.12f;
                    cameraRelevant = owner.IsDistantRivalOnScreen(probePosition);
                    if (hiddenProbe && dormantOffscreenVirtual && !cameraRelevant &&
                        playerDistanceSqr >= FarSimulationDistance * FarSimulationDistance &&
                        wasWithinDetailedDistance == (playerDistanceSqr < DetailedDistance * DetailedDistance))
                    {
                        nextDormantProximityProbe = nextCameraProbe;
                        return;
                    }
                    // Entering OR leaving the viewport changes expensive visual/receiver
                    // admission immediately rather than waiting for a second 0.55s tick.
                    if (cameraRelevant != lastCameraRelevant) nextVisualCheck = now;
                    // Under 55m the attacker stays alive, targetable and
                    // physically simulated even behind the camera; only
                    // renderer/shadow and animation submissions go to zero.
                    if (playerDistanceSqr < 55f * 55f)
                        SetDetailedRenderVisibility(cameraRelevant);
                    if (!cameraRelevant && playerDistanceSqr >= 55f * 55f)
                    {
                        // Evict offscreen visuals and remote hit receivers on
                        // this 120ms camera probe, NOT the slower 350ms AI tick.
                        // Keep close (<55m) enemies fully simulated and visible.
                        if (playerDistanceSqr >= 55f * 55f &&
                            visualRoot != null && visualRoot.activeSelf)
                        {
                            if (hitReceiver != null) hitReceiver.ClearHeadPose();
                            visualRoot.SetActive(false);
                            if (hasAnimations && graph.IsValid()) graph.Stop();
                        }
                        if (farVisualRoot != null && farVisualRoot.activeSelf)
                            farVisualRoot.SetActive(false);
                        // Offscreen midrange AI no longer needs a PhysX body.
                        if (playerDistanceSqr >=
                            FarSimulationDistance * FarSimulationDistance)
                            SetSimulationBody(true);
                        if (virtualBody) SetNativeReceiverEnabled(false);
                    }
                    lastCameraRelevant = cameraRelevant;
                }
            }
            else
            {
                // Exiting the 485m representation band must evict immediately.
                // Otherwise a camera-visible distant mesh and its stationary
                // PhysX receiver survive until the next 350ms simulation or
                // 550ms visual tick after a vehicle move or player teleport.
                cameraRelevant = false;
                if (lastCameraRelevant) nextVisualCheck = now;
                if (visualRoot != null && visualRoot.activeSelf)
                {
                    if (hitReceiver != null) hitReceiver.ClearHeadPose();
                    visualRoot.SetActive(false);
                    if (hasAnimations && graph.IsValid()) graph.Stop();
                }
                if (farVisualRoot != null && farVisualRoot.activeSelf)
                    farVisualRoot.SetActive(false);
                // Enter abstract-body mode without executing an extra AI or
                // damage tick, and unregister a stale far bullet receiver.
                SetSimulationBody(true);
                SetNativeReceiverEnabled(false);
                lastCameraRelevant = false;
            }
            // Throttle 90-485m hidden, virtual, receiver-free rivals only.
            dormantOffscreenVirtual = !dormantOutOfVisualRange &&
                playerDistanceSqr >= FarSimulationDistance * FarSimulationDistance &&
                !lastCameraRelevant && virtualBody &&
                (visualRoot == null || !visualRoot.activeSelf) &&
                (farVisualRoot == null || !farVisualRoot.activeSelf) &&
                (capsule == null || !capsule.enabled);
            // On-camera actors beyond the detailed band are still abstract fighters.
            // Their shared unskinned LOD and stationary bullet receiver do
            // not require a MonoBehaviour.Update every rendered frame.
            // Reuse the existing 120ms camera/proximity and 350ms AI clocks.
            // Nearby physical combat remains fully frame-driven.
            bool dormantVisibleFarVirtual = !dormantOutOfVisualRange &&
                lastCameraRelevant && virtualBody &&
                playerDistanceSqr >= DetailedDistance * DetailedDistance &&
                (visualRoot == null || !visualRoot.activeSelf) && !virtualMotionActive && !groundWindowVaultActive;
            // One in-range probe checks both distance and camera. Independent
            // repeating clocks previously woke the same body twice in 120ms.
            if (dormantOffscreenVirtual || dormantVisibleFarVirtual)
                nextDormantProximityProbe = nextCameraProbe;
            SetCentralDormancy(dormantOutOfVisualRange || dormantOffscreenVirtual ||
                dormantVisibleFarVirtual);
            // Camera visibility controls rendering/physical hit receivers,
            // not AI tick frequency: 4x scoped enemies must not turn 100
            // distant AI brains into full-rate Update/PhysX processing.
            bool farSimulation = playerDistanceSqr >=
                FarSimulationDistance * FarSimulationDistance;
            bool justEnteredCamera = cameraRelevant && !wasCameraRelevant;
            bool withinDetailedDistance = playerDistanceSqr < DetailedDistance * DetailedDistance;
            bool crossedDetailedBand = withinDetailedDistance != wasWithinDetailedDistance;
            wasWithinDetailedDistance = withinDetailedDistance;
            if (crossedDetailedBand) nextVisualCheck = now;
            // A camera-entry event may admit a render mesh and hit receiver,
            // but must never advance the independent abstract combat clock.
            bool simulationDue = !farSimulation || now >= nextFarSimulation;
            float simulationDelta = Mathf.Clamp(now - lastSimulationTime, 0f, .46f);
            // Physical 90-155m rivals keep the staggered brain/shot clock,
            // but their real capsule and locomotion advance every frame.
            // Predict the existing hysteresis transition before the early
            // presentation return; no remote abstract brain is promoted.
            bool frameMotion = !farSimulation || cameraRelevant && (virtualBody
                ? playerDistanceSqr <= PhysicalReturnDistance * PhysicalReturnDistance
                : playerDistanceSqr < DetailedDistance * DetailedDistance) ||
                cameraRelevant && virtualBody && groundWindowVaultActive;
            // A denied native model/receiver admission must retry on the
            // presentation clock, not wait for another 350ms combat tick.
            // The independent simulationDue gate below still owns all AI.
            bool presentationRetryDue = cameraRelevant &&
                now >= nextVisualCheck && now >= staggeredVisualDelay &&
                (!HasVisibleBody || capsule == null || !capsule.enabled ||
                 (!withinDetailedDistance && farVisualRoot == null));
            if (farSimulation && !frameMotion && now < nextFarSimulation && !justEnteredCamera &&
                !crossedDetailedBand && !presentationRetryDue) return;
            // Near the player use the actual shared floor pickup record.
            // Off-screen guns are not streamed: simulate ONE bounded scavenge
            // from the ready catalog without creating any distant gun meshes.
            // Camera-only presentation must not advance scavenging state.
            if (simulationDue && now >= nextSupplyLootAt && owner.HasLandedSupply)
            {
                nextSupplyLootAt = now + .65f + (spatialSlot % 5) * .07f;
                // The floor snap can only change Y. Reuse this turn's position
                // to reject distant actors before any native component lookup.
                // Keep the real 3D range and reachability checks at pickup.
                if (owner.WithinSupplyRadius(probePosition) &&
                    owner.TryTakeSupplyForRival(transform, out AarisWeaponState supply,
                    out int supplyMedkits, out bool supplyHelmet, out bool supplyVest))
                {
                    if (supply != null)
                    {
                        carriedGun = supply.Spec;
                        carriedMagazine = supply.Magazine;
                        carriedReserve = supply.Reserve;
                        remoteLoadoutGiven = true;
                        SetScavengeTarget(null);
                    }
                    medkits = Mathf.Min(4, medkits + supplyMedkits);
                    if (supplyHelmet) health.TryEquipSupplyHelmet();
                    if (supplyVest) health.TryEquipSupplyVest();
                }
            }
            if (simulationDue && carriedGun == null && now >= nextLootAt)
            {
                nextLootAt = now + 3.5f;
                AarisWeaponSpec found = null;
                AarisWeaponState scavenged = null;
                bool waitingForLoot = false;
                SetScavengeTarget(null);
                if (playerDistanceSqr < 76f * 76f)
                {
                    owner.TryLootForRival(transform, out scavenged);
                    if (scavenged == null) SetScavengeTarget(owner.FindScavengeTarget(transform));
                    waitingForLoot = now < landingKitAt + (scavengeTarget != null ? 6f : 0f);
                }
                if (scavenged != null && scavenged.Spec != null)
                {
                    // Nearby bots inherit the actual physical pickup's rounds.
                    // OnDied will therefore return only genuinely unspent ammo
                    // to the player's death crate, never a free full reload.
                    remoteLoadoutGiven = true;
                    carriedGun = scavenged.Spec;
                    carriedMagazine = Mathf.Clamp(scavenged.Magazine, 0,
                        carriedGun.magazineSize);
                    carriedReserve = Mathf.Max(0, scavenged.Reserve);
                }
                else if (!remoteLoadoutGiven && AarisWeaponCatalog.Ready)
                {
                    // Allow nearby fighters to loot first, with a longer
                    // grace period for a pickup they may be unable to reach.
                    if (!waitingForLoot)
                    {
                        found = AarisWeaponCatalog.Select(ref remoteLootSeed, false);
                        remoteLoadoutGiven = found != null;
                        if (found != null) SetScavengeTarget(null);
                    }
                }
                if (found != null)
                {
                    // Each fighter gets at most one seeded loadout;
                    // unlike an existing physical floor pickup, it has no
                    // previously authored magazine state to preserve.
                    carriedGun = found;
                    carriedMagazine = found.magazineSize;
                    carriedReserve = found.reserveAmmo;
                }
            }
            if (simulationDue)
            {
                lastSimulationTime = now;
                if (farSimulation)
                {
#if UNITY_ANDROID && !UNITY_EDITOR
                    float nextTick = (Mathf.Floor((now - farSimulationPhase) /
                        FarSimulationInterval) + 1f) * FarSimulationInterval + farSimulationPhase;
                    if (nextTick <= now + 0.0001f) nextTick += FarSimulationInterval;
                    nextFarSimulation = nextTick;
#else
                    nextFarSimulation = now + FarSimulationInterval;
#endif
                }
            }
            // Only instantiate expensive humanoids for local encounters.
            // Keep remote logical fighters alive and avoid imported visual spikes.
            if (now >= nextVisualCheck && now >= staggeredVisualDelay)
            {
                nextVisualCheck = now + .55f;
                if (!visualBuilt && playerDistanceSqr < 105f * 105f)
                {
                    // An unseen 55-105 m opponent needs no resident Humanoid,
                    // PlayableGraph, skinning buffers or native import yet.
                    // When the camera turns, the lightweight shared LOD can
                    // appear while the high-quality rig is admitted safely.
                    if (playerDistanceSqr < 55f * 55f || cameraRelevant)
                    {
                        bool permitted = true;
#if UNITY_ANDROID && !UNITY_EDITOR
                        if (rigAdmissionDeadline < 0f) rigAdmissionDeadline = now + 0.50f;
                        permitted = AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                            AarisMobileStreamingFrameGate.Work.RivalRig,
                            playerDistanceSqr < 55f * 55f || now >= rigAdmissionDeadline);
                        if (permitted) rigAdmissionDeadline = -1f;
                        // A visible proxy must not postpone a close model's
                        // retry for a full 550 ms after one busy frame.
                        else nextVisualCheck = now + 0.12f;
#endif
                        // Gate only the detailed model. Keep the proxy, hit
                        // receiver and simulation paths below active on this frame.
                        if (permitted && !owner.TryBeginDetailedRig(Time.frameCount))
                        {
                            permitted = false;
                            nextVisualCheck = now;
                        }
                        if (permitted)
                        {
                            long startedAt = AarisMobileStreamingFrameGate.Timestamp();
                            AarisMobileStreamingFrameGate.MarkActivity(AarisMobileStreamingFrameGate.FrameActivity.BotWake);
                            BuildVisual();
                            AarisMobileStreamingFrameGate.RecordMeasuredWork(
                                AarisMobileStreamingFrameGate.Work.RivalRig, startedAt);
                        }
                    }
                }
                // Request the replacement before retiring the current renderer.
                // On Android the shared build budget can defer the first proxy.
                bool visible = withinDetailedDistance &&
                    (playerDistanceSqr < 55f * 55f || cameraRelevant);
                bool farBand = cameraRelevant &&
                    playerDistanceSqr < FarVisualDistance * FarVisualDistance &&
                    (visualRoot == null || !visible);
                if (farBand && farVisualRoot == null)
                {
#if UNITY_ANDROID && !UNITY_EDITOR
                    // Never contend with an essential loot/player native build.
                    if (proxyAdmissionDeadline < 0f) proxyAdmissionDeadline = now + 0.36f;
                    if (AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                        AarisMobileStreamingFrameGate.Work.RivalProxy, now >= proxyAdmissionDeadline))
                    {
                        proxyAdmissionDeadline = -1f;
                        long startedAt = AarisMobileStreamingFrameGate.Timestamp();
                        BuildDistantVisual();
                        AarisMobileStreamingFrameGate.RecordMeasuredWork(
                            AarisMobileStreamingFrameGate.Work.RivalProxy, startedAt);
                    }
#else
                    BuildDistantVisual();
#endif
                }
                ApplyRivalVisualBand(visible, farBand, cameraRelevant, now);
                RetireHiddenRig(now, playerDistanceSqr);
            }
            // Simulation LOD must be independent of camera visibility.
            // Beyond the detailed band, even on-screen 4x targets use abstract movement/combat,
            // without per-rival physical sight rays. A camera-visible moving
            // proxy keeps native collision with one frame Move; the exact
            // current-pose query companion is published after movement. The
            // brain and cover planning keep their independent distant cadence.
            // Outside the view the native receiver is unregistered.
            // A 10m return margin prevents repeated physics transitions.
            bool shouldVirtualize = playerDistanceSqr >= DetailedDistance * DetailedDistance ||
                (playerDistanceSqr >= FarSimulationDistance * FarSimulationDistance &&
                 !cameraRelevant);
            bool shouldRestorePhysics = playerDistanceSqr <=
                PhysicalReturnDistance * PhysicalReturnDistance &&
                (playerDistanceSqr < FarSimulationDistance * FarSimulationDistance ||
                 cameraRelevant);
            if (!virtualBody && shouldVirtualize)
                SetSimulationBody(true);
            else if (virtualBody && shouldRestorePhysics)
                SetSimulationBody(false);
            bool needsPhysicalReceiver = !virtualBody ||
                (cameraRelevant && HasVisibleBody &&
                 playerDistanceSqr < FarVisualDistance * FarVisualDistance);
            if (needsPhysicalReceiver && capsule == null)
            {
                AarisMobileStreamingFrameGate.MarkActivity(AarisMobileStreamingFrameGate.FrameActivity.BotWake);
#if UNITY_ANDROID && !UNITY_EDITOR
                // One new native receiver per frame; remote math still ticks.
                if (lastReceiverBuildFrame != Time.frameCount)
                {
                    lastReceiverBuildFrame = Time.frameCount;
                    // This gameplay collider cannot wait for an optional slot.
                    // Fence later terrain growth, including a claim from early Update.
                    AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
                    long startedAt = AarisMobileStreamingFrameGate.Timestamp();
                    EnsurePhysicalReceiver();
                    AarisMobileStreamingFrameGate.RecordMeasuredWork(
                        AarisMobileStreamingFrameGate.Work.RivalReceiver, startedAt);
                }
#else
                EnsurePhysicalReceiver();
#endif
            }
            if (capsule != null && (capsule.enabled != needsPhysicalReceiver ||
                hitReceiver != null && hitReceiver.IsActive != needsPhysicalReceiver))
                SetNativeReceiverEnabled(needsPhysicalReceiver);
            // The one-per-frame native receiver budget may also be denied
            // on camera entry. Do not leave a visible model unhittable
            // until the normal 550ms presentation deadline.
            if (cameraRelevant && needsPhysicalReceiver && capsule == null)
                nextVisualCheck = Mathf.Min(nextVisualCheck, now + 0.12f);
            RetireUnusedPhysicalReceiver(now, playerDistanceSqr, needsPhysicalReceiver);
            // A returning actor can retain its detailed rig while it crosses
            // the 145-155m physics hysteresis band. Both representations use
            // the checked per-frame path; a detailed rig must never fall back
            // to the distant brain's 350ms Transform jumps.
            smoothVirtualMotion = virtualBody && cameraRelevant &&
                HasVisibleBody && !groundWindowVaultActive;
            if (!smoothVirtualMotion) virtualMotionActive = false;
            // Camera entry cannot spend an extra abstract-combat turn. An
            // admitted real capsule consumes only this frame's movement time.
            if (!simulationDue && smoothVirtualMotion &&
                (justEnteredCamera || !wasSmoothVirtualMotion || !wasVirtualBody))
                CarryVisibleVirtualMotion(now);
            if (!simulationDue && virtualBody &&
                !(groundWindowVaultActive && cameraRelevant && HasVisibleBody)) return;
            float dt = ConsumeMovementDelta(now);
            if (virtualBody && smoothVirtualMotion) dt = simulationDelta;
            if (dt <= 0f && groundWindowVaultActive) return;
            if (AdvanceGroundWindowVault(now, dt, playerDistanceSqr)) return;
            if (virtualBody)
            {
                TickVirtualCombat(now, dt, playerPosition);
                return;
            }
            // A new on-camera actor may wait one frame for native admission.
            if (capsule == null) return;
            // Prewarm physical arrays on physical re-entry, before LOS.
            EnsurePhysicalCombatBuffers();
            // Snapshot physical pose before movement. Targets, stance-aware LOS
            // and post-Move travel remain authoritative native observations.
            Vector3 selfPosition = transform.position;
            Vector3 selfForward = transform.forward;
            if (deployAfter > 0f || peekAfter > 0f) RespondToHit(now, selfPosition);
            bool acquiredPlayer = false;
            // Only a due simulation turn can request a decision. A physical
            // actor in the 90–155 m band retries the pending perception alone
            // between its 350 ms ticks. Never advance its fire or loot clock.
            if (simulationDue && now >= nextThink)
                physicalThinkPending = true;
            bool decided = physicalThinkPending && owner.TryBeginSightSearch(spatialSlot);
            if (decided)
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                bool measurePrimary = AarisMobileStreamingFrameGate.PaceOptionalWork;
                long primaryStarted = measurePrimary ? AarisMobileStreamingFrameGate.Timestamp() : 0L;
#endif
                physicalThinkPending = false;
                if (owner.HasPriority(this, now))
                    nextThink = now + (approach == Approach.Cautious ? .29f : .16f);
                else
                    nextThink = now + .35f + UnityEngine.Random.Range(0f, .14f);
                if (owner.MayAttackPlayer(this) && HasPlayerSightForSelection())
                {
                    acquiredPlayer = true;
                    RememberSight(now, selfPosition, playerPosition);
                    target = playerTarget;
                    targetHealth = playerTargetHealth;
                }
                else if (owner.AllowRivalDuel && recentRivalAttacker != null && recentRivalAttacker.IsAlive &&
                    now < recentRivalAttackerUntil &&
                    (recentRivalAttacker.transform.position - selfPosition).sqrMagnitude <
                        110f * 110f)
                {
                    // A hit from another bot briefly overrides nearest-bot hunting.
                    // Never assign the player here: the two-slot cap has priority.
                    target = recentRivalAttacker.transform;
                    targetHealth = recentRivalAttacker.Health;
                }
                else if (!owner.AllowRivalDuel || now < investigateUntil || !owner.FindRivalOpponent(this, out target, out targetHealth))
                {
                    target = null;
                    targetHealth = null;
                }
                // Only target changes refresh this reference; stance center/height
                // remain live so prone and crouch affect sight immediately.
                if (target != cachedTargetCapsuleOwner)
                {
                    cachedTargetCapsuleOwner = target;
                    targetCapsule = target == playerTarget ? playerTargetCapsule :
                        target != null ? target.GetComponent<CharacterController>() : null;
                }
                canSee = acquiredPlayer ||
                    target != null && targetHealth != null && !targetHealth.IsDead &&
                    (target.position - selfPosition).sqrMagnitude < SightRange * SightRange && HasSight();
                if (canSee && target == playerTarget) owner.RecordPlayerEncounter(now);
                alternativePending = !canSee && target != null && target != playerTarget &&
                    (target.position - selfPosition).sqrMagnitude < SightRange * SightRange;
#if UNITY_ANDROID && !UNITY_EDITOR
                if (measurePrimary)
                    owner.RecordPrimaryCost(AarisMobileStreamingFrameGate.ElapsedMs(primaryStarted));
#endif
            }
            // Retry only the expensive fallback. Never advance the hunt,
            // reload or attack clock. A new primary decision supersedes it.
            if (alternativePending && owner.TryBeginAlternativeSearch(spatialSlot))
            {
                alternativePending = false;
                bool valid = !canSee && owner.AllowRivalDuel && target != null && target != playerTarget &&
                    targetHealth != null && !targetHealth.IsDead &&
                    (target.position - selfPosition).sqrMagnitude < SightRange * SightRange;
#if UNITY_ANDROID && !UNITY_EDITOR
                bool measureSearch = valid && AarisMobileStreamingFrameGate.PaceOptionalWork;
                long searchStarted = measureSearch ? AarisMobileStreamingFrameGate.Timestamp() : 0L;
#endif
                // Cover may have moved since our turn was requested.
                if (valid && !decided) canSee = HasSight();
                if (valid && !canSee && owner.TryFindVisibleRivalAlternative(this, target,
                        out Transform clearRival, out AarisOfflineHealth clearHealth))
                {
                    target = clearRival;
                    targetHealth = clearHealth;
                    cachedTargetCapsuleOwner = target;
                    targetCapsule = target.GetComponent<CharacterController>();
                    // Revalidate after adopting the real target capsule.
                    canSee = HasSight();
                }
#if UNITY_ANDROID && !UNITY_EDITOR
                if (measureSearch)
                    owner.RecordAlternativeCost(AarisMobileStreamingFrameGate.ElapsedMs(searchStarted));
#endif
            }
            if (decided)
            {
                if (!canSee)
                {
                    turnOffset += UnityEngine.Random.Range(-35f, 35f);
                    // Escape close cover on the scheduled think tick.
                    // The old second think check ran after nextThink advanced,
                    // so this near-obstacle branch was never reached.
                    if (target != null &&
                        (target.position - transform.position).sqrMagnitude < 81f)
                        turnOffset = UnityEngine.Random.Range(-55f, 55f);
                }
                if (carriedGun != null && canSee && target != null &&
                    now >= nextCoverQuery && now >= coverUntil &&
                    (health.CurrentHealth < 125f || carriedMagazine <= 3) &&
                    owner.TryClaimProactiveCover(now))
                    TrySeekTacticalCover(target.position, now);
            }
            // Attacker reservations span several frames. Validate again before
            // steering, route selection or firing can read a moving player.
            if (!acquiredPlayer && target != null && (target == playerTarget
                ? !owner.MayAttackPlayer(this) || !MaintainPlayerSight(now, selfPosition, playerPosition)
                : !owner.AllowRivalDuel))
            {
                target = cachedTargetCapsuleOwner = null;
                targetCapsule = null;
                targetHealth = null;
                canSee = false;
            }
            bool hasTarget = target != null && targetHealth != null && !targetHealth.IsDead;
            if (!hasTarget) canSee = false;
            // A cached tracking result must not refresh memory through a
            // door or wall that closed since the last real sight check.
            if (canSee && target == playerTarget && lastConfirmedSightAt == now)
            {
                lastKnownPosition = target.position;
                investigateUntil = now + 5f;
                reactionAt = now;
            }
            bool searching = !canSee && now < investigateUntil;
            Vector3 diff = searching ? lastKnownPosition - selfPosition :
                hasTarget ? (target == playerTarget ? lastSightPlayer : target.position) - selfPosition :
                selfForward * 25f;
            diff.y = 0f;
            float distance = diff.magnitude;
            Vector3 toward = distance > .01f ? diff / distance : selfForward;
            bool holdingCover = now < coverUntil;
            Vector3 coverHeading = coverDestination - selfPosition;
            coverHeading.y = 0f;
            // The usual 60 cm stop radius can leave a peek behind the
            // corner we just checked. Ignore the ground height difference.
            bool peeking = holdingCover && now < peekingUntil;
            bool seekingCover = holdingCover && coverHeading.sqrMagnitude > (peeking ? .12f * .12f : .36f);
            bool exposed = UnsafeShelter(now, holdingCover, seekingCover, hasTarget && canSee);
            bool healing = UpdateSurvivalHealing(now, selfPosition,
                searching && !holdingCover, exposed, seekingCover);
            // Cover and healing have priority. Resolve this committed turn
            // before choosing the usual strafe, backstep or firing hold.
            bool breakingContact = TryBreakContact(now, toward, distance,
                canSee && target == playerTarget, healing || holdingCover ||
                (canSee && target != playerTarget) || groundWindowVaultActive);
            Vector3 travelDirection = seekingCover ? coverHeading.normalized : toward;
            // Unarmed rivals close to contact range; no imaginary SMG shots.
            ObserveOpponent(hasTarget && canSee ? target : null, now);
            // Move off the last firing line during a burst pause. A
            // shelter, reload, lost sight or a new target cancels the step.
            bool shifting = combatStep.Shifting(now, canSee && !breakingContact &&
                !holdingCover && !healing && !groundWindowVaultActive && carriedGun != null &&
                carriedMagazine > 0 && now >= reloadUntil && now >= rivalCrouchUntil);
            bool cornered = now < cornerHoldUntil && canSee && target == playerTarget && distance <= 7f;
            bool aimingHold = cornered || !shifting && HoldToAim(now, distance, canSee, searching, seekingCover);
            bool inspecting = searching && !holdingCover && !healing && !breakingContact &&
                now >= reactionAt && contactSearch.AtContact(distance);
            // Repeated hit reactions and time spent roaming can accumulate
            // well over 90 degrees of turn. Keep a brief dodge, then turn
            // back toward the intended approach or retreat direction.
            if (canSee && !seekingCover)
                turnOffset = Mathf.MoveTowards(Mathf.Clamp(turnOffset, -55f, 55f), 0f, dt * 85f);
            float moveSpeed = (holdingCover && !seekingCover) || aimingHold ? 0f :
                searching && !seekingCover ? (!inspecting && now >= reactionAt ? owner.RivalJogSpeed : 0f) :
                TacticalAdvanceSpeed(distance, canSee, false, seekingCover);
            if (searching && distance < 6f && !holdingCover && !healing && !breakingContact &&
                !inspecting && !groundWindowVaultActive && carriedGun != null)
                moveSpeed = ContactSearch.ApproachSpeed(moveSpeed, distance, approach == Approach.Push,
                    approach == Approach.Cautious || approach == Approach.Patient);
            if (peeking && seekingCover)
                moveSpeed = Mathf.Min(moveSpeed, Mathf.Sqrt(2f * owner.RivalBraking * coverHeading.magnitude));
            Vector3 steering = seekingCover || searching ? travelDirection :
                Quaternion.Euler(0f, turnOffset, 0f) * travelDirection;
            Vector3 desired = steering * moveSpeed;
            Vector3 searchLook = toward;
            bool checkingSide = false;
            if (inspecting)
            {
                searchLook = contactSearch.Look(now, toward, avoidanceHandedness);
                if (carriedGun != null && now >= reloadUntil && !groundWindowVaultActive &&
                    approach != Approach.Patient && capsule.isGrounded)
                {
                    desired = contactSearch.CheckSide(now, spatialSlot, approach == Approach.Cautious);
                    checkingSide = desired.sqrMagnitude > .01f;
                    moveSpeed = desired.magnitude;
                }
            }
            // Reposition between short firing holds without tracking the
            // opponent sideways at sprint speed. The existing settled-fire
            // gate still requires a real stop before a ranged shot.
            bool strafing = !breakingContact && !healing && !holdingCover && !aimingHold &&
                canSee && carriedGun != null && (holdingEngagementRange || shifting) &&
                !combatStep.Pinned(now);
            if (strafing)
            {
                moveSpeed = Mathf.Min(shifting ? 2.35f : 1.1f, owner.RivalCombatSpeed);
                Vector3 lateral = Vector3.Cross(Vector3.up, toward) *
                    combatStep.Choose(now, spatialSlot, avoidanceHandedness);
                // Pushers close diagonally, cautious rivals give ground.
                // Keep the normal collision, acceleration and settling tests.
                float advance = !shifting ? 0f : distance < 5f ? -.55f :
                    approach == Approach.Push ? .55f : approach == Approach.Cautious ? -.35f : 0f;
                desired = (lateral + toward * advance).normalized * moveSpeed;
            }
            if (canSee && !seekingCover && carriedGun != null)
                desired = Vector3.ClampMagnitude(desired, owner.RivalCombatSpeed);
            bool pursuingPickup = false;
            bool patrolling = !breakingContact && !healing && !searching && !holdingCover && !canSee &&
                (target == null || target != recentRivalAttacker || now >= recentRivalAttackerUntil);
            if (breakingContact)
            {
                // Take a short step during the pivot, then accelerate into
                // the jog. Collision, slope and spacing still own the step.
                float aligned = Vector3.Dot(selfForward, breakawayHeading);
                moveSpeed = Mathf.Lerp(1.05f, owner.RivalJogSpeed, Mathf.InverseLerp(-.3f, .8f, aligned));
                desired = breakawayHeading * moveSpeed;
            }
            else if (patrolling)
                Patrol(now, selfPosition, ref desired, ref moveSpeed, out pursuingPickup);
            bool struck = strikeRemaining > 0f && now < strikeUntil + .15f;
            float routeRemaining = 0f;
            bool followingArchitecture = !struck && PlanArchitecturalTravel(now, selfPosition,
                healing || searching || holdingCover || breakingContact || pursuingPickup ||
                canSee && distance < FireRange * 1.2f,
                ref desired, ref moveSpeed, out routeRemaining,
                patrolling && (patrolProgress.PreferExit || owner.HasActiveSupplyOrder(spatialSlot, now)));
            if (AdvanceGroundWindowVault(now, dt, playerDistanceSqr)) return;
            if (!healing && !breakingContact && (!canSee || seekingCover) &&
                (!searching || now >= reactionAt && !inspecting && distance > 2f))
                RecoverBlockedTravel(now, selfPosition, ref desired);
            if (now < escapeUntil) followingArchitecture = false;
            bool dodging = !struck && !followingArchitecture && !healing &&
                EvadeVehicle(now, selfPosition, playerDistanceSqr);
            if (dodging)
            {
                moveSpeed = owner.RivalJogSpeed;
                desired = dodgeDirection * moveSpeed;
            }
            UpdateRivalCombatStance(now, dt, !struck && !dodging && aimingHold && now < rivalCrouchUntil &&
                !healing && !seekingCover && canSee);
            Vector3 displacement = healing || struck ? Vector3.zero : ApplyLocomotion(desired, selfPosition,
                Mathf.Abs(moveSpeed), now, dt);
            if (followingArchitecture && desired.sqrMagnitude > .000001f)
                displacement = desired.normalized * Mathf.Min(displacement.magnitude, routeRemaining);
            else if (peeking && seekingCover && displacement.sqrMagnitude > coverHeading.sqrMagnitude)
                displacement = Vector3.ClampMagnitude(displacement, coverHeading.magnitude);
            if (struck)
            {
                displacement = StrikeTravel(dt);
                horizontalVelocity = Vector3.zero;
            }
            bool groundedBeforeMove = capsule.isGrounded;
            if (!struck && groundedBeforeMove && !followingArchitecture &&
                wallContact.TryNormal(displacement, out Vector3 wallNormal))
            {
                Vector3 slide = Vector3.ProjectOnPlane(displacement, wallNormal);
                if (strafing && Vector3.Dot(desired, wallNormal) < -.7f * moveSpeed)
                    combatStep.Blocked(now);
                if (checkingSide && Vector3.Dot(desired, wallNormal) < 0f) contactSearch.BlockStep();
                // Defer to the authored passage when following one. For open
                // roaming, step around a head-on wall immediately instead of
                // waiting for the blocked-travel timeout.
                if (!inspecting && (!canSee || breakingContact || seekingCover) &&
                    slide.sqrMagnitude < displacement.sqrMagnitude * .12f)
                    slide = Vector3.Cross(Vector3.up, wallNormal) *
                        (avoidanceHandedness * displacement.magnitude * .80f);
                displacement = slide;
            }
            if (now >= nextArchitecturalSupportAt)
            {
                nextArchitecturalSupportAt = now + .2f;
                owner.EnsureRivalArchitecturalSupport(selfPosition, displacement);
            }
            if (displacement.sqrMagnitude > 0.000001f &&
                owner.WouldCrossInactiveCover(transform.position, displacement))
            {
                if (strafing && Vector3.Dot(desired, displacement) > 0f)
                    combatStep.Blocked(now);
                // Choose a consistent tangent around remote house geometry,
                // instead of walking invisibly through a disabled collider.
                Vector3 first = Quaternion.Euler(0f, avoidanceHandedness * 80f, 0f)
                    * displacement;
                Vector3 second = Quaternion.Euler(0f, -avoidanceHandedness * 80f, 0f)
                    * displacement;
                if (struck || inspecting)
                {
                    if (inspecting) contactSearch.BlockStep();
                    displacement = Vector3.zero;
                }
                else if (!owner.WouldCrossInactiveCover(selfPosition, first))
                    displacement = first;
                else if (!owner.WouldCrossInactiveCover(selfPosition, second))
                    displacement = second;
                else
                    displacement = Vector3.zero;
                horizontalVelocity = dt > 0f ? displacement / dt : Vector3.zero;
            }
            // A sound rotates the guard toward the sampled location once.
            // Subsequent silent motion cannot update the search heading.
            Vector3 facing = canSee && distance > .05f ? toward : selfForward;
            // Sidestep out of a wall facing the sampled threat. Facing
            // sideways here used to put the opponent outside the sight cone.
            if (seekingCover && now < peekingUntil)
                facing = toward;
            else if (breakingContact || seekingCover)
                facing = displacement.sqrMagnitude > .000001f ? displacement.normalized :
                    (breakingContact ? breakawayHeading : travelDirection);
            else if (inspecting)
                facing = searchLook;
            else if (searching && now >= reactionAt && distance > .2f)
                facing = holdingCover || healing ? toward :
                    contactSearch.WatchExit(now, now - lastConfirmedSightAt, toward, distance, spatialSlot);
            else if (!canSee && !searching && displacement.sqrMagnitude > 0.000001f)
                facing = displacement.normalized;
            if (facing.sqrMagnitude > .01f)
                TurnTowardsTravel(facing, dt);
            // Enough downward contact velocity for a normal downhill sprint;
            // CharacterController resolves the floor, with no Transform snap
            // or second horizontal displacement on slopes.
            float stepHeight = groundedBeforeMove ? RivalGroundStep : 0f;
            if (capsule.stepOffset != stepHeight) capsule.stepOffset = stepHeight;
            verticalSpeed = groundedBeforeMove
                ? -Mathf.Min(7f, 1.5f + horizontalVelocity.magnitude) :
                Mathf.Max(-24f, verticalSpeed - 19.6f * dt);
            Vector3 beforeMove = transform.position;
            CollisionFlags hit = capsule.Move(displacement +
                Vector3.up * (verticalSpeed * dt));
            if (!IsAlive) return;
            if ((hit & CollisionFlags.Below) != 0 && stepHeight == 0f)
                capsule.stepOffset = RivalGroundStep;
            if (hitReceiver != null) hitReceiver.Publish();
            // Snapshot the authoritative post-collision pose ONCE for spatial
            // registration, animation travel and real firing admission.
            Vector3 afterMove = transform.position;
            owner.TrackRivalPosition(spatialSlot, this, afterMove);
            // Native collision may stop the capsule before its desired step.
            // Do not retain full sprint velocity while pressed into a wall.
            if ((hit & CollisionFlags.Sides) != 0 && dt > 0f)
            {
                if (checkingSide) contactSearch.BlockStep();
                horizontalVelocity = (afterMove - beforeMove) / dt;
                horizontalVelocity.y = 0f;
            }
            owner.UpdateRivalContact(spatialSlot, transform, afterMove,
                capsule.isGrounded || (hit & CollisionFlags.Below) != 0,
                lastCameraRelevant && HasVisibleBody, playerDistanceSqr, now);
            if ((hit & CollisionFlags.Sides) != 0 && !canSee)
                turnOffset = -turnOffset + UnityEngine.Random.Range(-28f, 28f);

            Vector3 realTravel = afterMove - beforeMove;
            realTravel.y = 0f;
            bool settledForShot = UpdateFireSettling(now, realTravel, dt,
                hasTarget && canSee && !seekingCover && !breakingContact);
            if (hasAnimations && visualRoot != null && visualRoot.activeSelf &&
                !detailedRenderingSuppressed)
            {
                // Animate based on *actual* capsule travel. Against a house
                // or blocked corner the rival must not sprint in place.
                float groundSpeed = realTravel.magnitude / Mathf.Max(0.001f, dt);
                // Blend out of idle rapidly, then retime the run cycle to
                // actual travel. At 4.2m/s this is the player's jogging pace.
                float wanted = Mathf.Clamp01(groundSpeed / 1.4f);
                UpdateAnimationBlend(wanted, dt);
                TickRivalLocomotion(realTravel, dt);
            }
            // Reload outside the line-of-sight gate: a rival taking cover
            // should refill while sheltered, not wait until an opponent steps
            // into a clear firing lane. nextAttack is the existing reload
            // cooldown, so this cannot refill repeatedly on consecutive frames.
            if (!healing && carriedGun != null && carriedMagazine == 0 && now >= nextAttack)
            {
                if (carriedReserve <= 0)
                {
                    // Finite reserve ammo: fall back to real melee/scavenging.
                    carriedGun = null;
                    nextLootAt = now + 1f;
                    nextAttack = now + 0.7f;
                }
                else
                {
                    int refill = Mathf.Min(carriedGun.magazineSize, carriedReserve);
                    carriedMagazine = refill;
                    carriedReserve -= refill;
                    nextAttack = now + carriedGun.reloadSeconds;
                    reloadUntil = nextAttack;
                }
            }

            // Punch only within contact range if no firearm is equipped.
            // CharacterController.Move above may cross the attack-range edge
            // during this very frame. Use the actual POST-move positions and
            // facing for shot admission; the pre-move distance and 'toward'
            // remain appropriate only for steering. Keep the original
            // two-attacker, cooldown, LOS and muzzle obstruction checks.
            if (simulationDue && !healing && hasTarget && canSee &&
                (carriedGun == null || settledForShot) &&
                IsPostMoveShotInRangeAndFacing(afterMove, transform.forward,
                    target.position, FireRange) &&
                (target == playerTarget ? owner.MayAttackPlayer(this) : owner.AllowRivalDuel) &&
                Time.time >= nextAttack &&
                (target != playerTarget || InReachAndView(afterMove, playerTarget.position)) &&
                TryGetSightHitAndOrigin(target, out RaycastHit shotHit, out Vector3 shotOrigin) &&
                MuzzlePathClear(target))
            {
                // Physical loot changes the bot's magazine, fire interval,
                // damage and gunshot sound; no runtime gun model clone required.
                float fireInterval = carriedGun != null
                    ? NextRangedInterval()
                    : 1.15f;
                nextAttack = Time.time + fireInterval;
                if (carriedGun != null)
                {
                    carriedMagazine--;
                    if (burstRemaining == 0 && carriedMagazine > 0 && now >= coverUntil &&
                        now >= rivalCrouchUntil && approach != Approach.Patient &&
                        combatStep.AfterBurst(now, fireInterval, spatialSlot, approach == Approach.Push))
                    {
                        aimHoldUntil = 0f;
                        nextAimHoldAt = nextAttack - .12f;
                    }
                    // Enemy fire must be directional world audio, not an
                    // unattenuated local player gunshot in the 4-voice mix.
                    AarisAudioDirector.GunShot(carriedGun.category, carriedGun.id,
                        transform.position + Vector3.up, isPlayerShot: false, sourceId: spatialSlot + 1);
                }
                else
                    AarisAudioDirector.Punch(transform.position + Vector3.up);

                // Keep the same physical LOS for guns and punches. Melee has no
                // hit coordinate. Every gun uses its own damage and pellet count.
                float damage = carriedGun != null ? carriedGun.damage : 6f;
                Vector3 aim = (shotHit.point - shotOrigin).normalized;
                int pellets = carriedGun != null ? carriedGun.pellets : 1;
                bool roundImpactShown = false;
                if (target == playerTarget && carriedGun != null)
                {
                    roundsOnTarget++;
                    if (carriedMagazine == 0)
                        ConsiderShelter(target.position, now, true);
                }
                for (int pellet = 0; pellet < pellets; pellet++)
                {
                    if (carriedGun != null && !ResolveRivalPellet(shotOrigin, aim, pellet == 0,
                        out shotHit, ref roundImpactShown))
                        continue;
                    if (carriedGun != null && target != playerTarget)
                        AarisEquippedGun.ApplyDamage(shotHit.collider, damage,
                            gameObject, shotHit.point, carriedGun, carriedGun.headshotMultiplier);
                    else if (carriedGun != null)
                        AarisEquippedGun.ApplyDamage(shotHit.collider, damage,
                            gameObject, shotHit.point, carriedGun.headshotMultiplier);
                    else
                        AarisEquippedGun.ApplyDamage(shotHit.collider, damage,
                            gameObject);
                }
            }
        }

        private void ApplyRivalVisualBand(bool visible, bool farBand, bool cameraRelevant, float now)
        {
            if (farBand && farVisualRoot == null)
            {
                // Keep only an already visible rig during a deferred handoff.
                // Never awaken an off-screen rig to cover a missing proxy.
                if (visualRoot != null && visualRoot.activeSelf && !detailedRenderingSuppressed)
                    visible = true;
                farBand = false;
                nextVisualCheck = now + 0.12f;
            }
            if (visualRoot != null)
            {
                if (visualRoot.activeSelf != visible)
                {
                    if (!visible && hitReceiver != null) hitReceiver.ClearHeadPose();
                    visualRoot.SetActive(visible);
                    if (!visible && hasAnimations && graph.IsValid()) graph.Stop();
                }
                if (visible) SetDetailedRenderVisibility(cameraRelevant);
            }
            if (farVisualRoot != null && farVisualRoot.activeSelf != farBand)
            {
                if (hitReceiver != null) hitReceiver.ClearHeadPose();
                farVisualRoot.SetActive(farBand);
            }
            // Sleeping actors cannot rely on a subsequent LateUpdate.
            if (farBand) PublishRivalFarHeadQuery();
            if (cameraRelevant && !HasVisibleBody)
                nextVisualCheck = now + 0.12f;
        }

        private void OnControllerColliderHit(ControllerColliderHit hit) =>
            wallContact.Record(hit, capsule, RivalGroundStep);

        private bool ResolveRivalPellet(Vector3 shotOrigin, Vector3 aim, bool showPath,
            out RaycastHit shotHit, ref bool roundImpactShown)
        {
            float spread = Mathf.Clamp(carriedGun.spreadDegrees + .45f, .8f, 8f);
            if (target == playerTarget)
            {
                if (roundsOnTarget <= 2) spread *= roundsOnTarget == 1 ? 1.35f : 1.15f;
                if (approach == Approach.Cautious) spread *= 1.18f;
                // A settled rival learns the lane over consecutive rounds.
                // Losing sight or changing opponents resets roundsOnTarget.
                if (roundsOnTarget >= 3 && carriedGun.pellets == 1)
                    spread *= Mathf.Lerp(1f, .72f, Mathf.Clamp01((roundsOnTarget - 2) * .25f));
            }
            Vector3 direction = Quaternion.AngleAxis((NextVirtualRandom() * 2f - 1f) * spread, Vector3.up) *
                Quaternion.AngleAxis((NextVirtualRandom() * 2f - 1f) * spread, transform.right) * aim;
            Ray firedRay = new Ray(shotOrigin, direction);
            bool hitSurface = Physics.Raycast(firedRay, out shotHit, FireRange,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float length = hitSurface ? shotHit.distance : FireRange;
            Vector3 end = firedRay.GetPoint(length);
            bool hitStreamedCover = false;
            if (owner.TryRivalCoverDistance(firedRay, length, out float blockedAt))
            {
                end = firedRay.GetPoint(blockedAt);
                hitSurface = false;
                hitStreamedCover = true;
            }
            if (showPath)
            {
                AarisAudioDirector.BulletPassby(shotOrigin, end, transform);
                AarisFallingLeaves.RivalBulletPath(shotOrigin, end);
                owner.ShowRivalGunfire(transform, end, carriedGun);
            }
            if (!roundImpactShown && (hitSurface || hitStreamedCover))
            {
                // One real impact per cartridge, including a later shotgun
                // pellet after the first missed. A hidden streamed blocker
                // emits concrete feedback at its true endpoint; never damage.
                owner.ShowRivalImpact(hitSurface ? shotHit.collider : null, end,
                    hitSurface ? shotHit.normal : -direction);
                roundImpactShown = true;
            }
            return hitSurface && target != null && shotHit.collider.transform.IsChildOf(target);
        }

        // Distant bots stay fully alive as logical actors without per-bot
        // PhysX movement, projectiles, animation, IK or weapon models.
        private void TickVirtualCombat(float now, float dt, Vector3 playerPosition)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using var aiProfilerScope = k_RemoteCombat.Auto();
#endif
            // Snapshot the native pose once per time-sliced math combat turn,
            // instead of repeatedly crossing into Unity's Transform getter.
            Vector3 selfPosition = transform.position;
            Vector3 selfForward = transform.forward;
            if (target == playerTarget || !owner.AllowRivalDuel)
            {
                target = null;
                targetHealth = null;
            }
            if (now >= nextThink)
            {
                nextThink = now + 0.55f + NextVirtualRandom() * 0.15f;
                if (owner.AllowRivalDuel && recentRivalAttacker != null && recentRivalAttacker.IsAlive &&
                    now < recentRivalAttackerUntil &&
                    (recentRivalAttacker.transform.position - selfPosition)
                        .sqrMagnitude < 110f * 110f)
                {
                    target = recentRivalAttacker.transform;
                    targetHealth = recentRivalAttacker.Health;
                }
                else if (!owner.AllowRivalDuel || !owner.FindRivalOpponent(this, out target, out targetHealth))
                {
                    target = null;
                    targetHealth = null;
                }
                targetCapsule = null;
                cachedTargetCapsuleOwner = null;
            }
            bool hasTarget = target != null && targetHealth != null &&
                !targetHealth.IsDead && target != playerTarget;
            Vector3 targetPosition = hasTarget ? target.position : Vector3.zero;
            Vector3 diff = hasTarget
                ? targetPosition - selfPosition : selfForward * 18f;
            diff.y = 0f;
            float distance = diff.magnitude;
            Vector3 toward = distance > 0.001f ? diff / distance : selfForward;
            Vector3 direction = toward;
            bool flanking = hasTarget && target == virtualCoverTarget &&
                now < virtualCoverUntil;
            if (flanking)
                direction = Quaternion.Euler(0f, avoidanceHandedness * 70f, 0f) * toward;
            bool clearEngagement = hasTarget && !flanking && distance <= SightRange;
            // Physical sight cannot survive a switch to the virtual brain.
            // A stale true flag otherwise rejects strategic orders forever
            // after an opponent has left or a previous fight has ended.
            canSee = clearEngagement;
            // The virtual brain uses the same quiet/channel clocks. A nearby
            // enemy is conservatively unsafe without extra distant PhysX rays.
            bool healing = UpdateSurvivalHealing(now, selfPosition,
                false, hasTarget && distance <= SightRange, false);
            ObserveOpponent(clearEngagement ? target : null, now);
            bool aimingHold = HoldToAim(now, distance, clearEngagement, false, false);
            float speed = aimingHold ? 0f : TacticalAdvanceSpeed(distance, clearEngagement, false, false);
            Vector3 beforeVirtualMove = selfPosition;
            Vector3 measuredTravel = virtualTravelSinceThink;
            virtualTravelSinceThink = Vector3.zero;
            virtualMotionActive = false;
            Vector3 desired = direction * speed;
            bool patrolling = !healing && !clearEngagement && !flanking;
            bool pursuingPickup = false;
            Vector3 patrolGoal = patrolling
                ? Patrol(now, selfPosition, ref desired, ref speed, out pursuingPickup) : default;
            bool followingArchitecture = PlanArchitecturalTravel(now, selfPosition,
                healing || pursuingPickup || clearEngagement && distance < FireRange * 1.2f,
                ref desired, ref speed, out float routeRemaining,
                patrolling && (patrolProgress.PreferExit || owner.HasActiveSupplyOrder(spatialSlot, now)));
            if (AdvanceGroundWindowVault(now, dt, (playerPosition - selfPosition).sqrMagnitude)) return;
            if (!healing && !clearEngagement)
                RecoverBlockedTravel(now, selfPosition, ref desired);
            if (now < escapeUntil) followingArchitecture = false;
            // The visible segment spends FUTURE time at ordinary speed. It
            // must not spend the previous .35s again after frames already moved.
            float movementSeconds = smoothVirtualMotion
                ? Mathf.Clamp(nextFarSimulation - now, .02f, FarSimulationInterval) : dt;
            Vector3 movement = healing ? Vector3.zero : ApplyLocomotion(desired, selfPosition,
                Mathf.Abs(speed), now, movementSeconds);
            if (smoothVirtualMotion)
            {
                // At 10/15fps a .35s deadline falls between rendered frames.
                // Preserve ordinary metres/second on that last partial frame
                // with one prechecked .12s of lookahead. The brain deadline,
                // acceleration interval and per-frame time cap are unchanged.
                float checkedSeconds = movementSeconds + .12f;
                movement *= checkedSeconds / Mathf.Max(.001f, movementSeconds);
                movementSeconds = checkedSeconds;
            }
            if (followingArchitecture && desired.sqrMagnitude > .000001f)
                movement = desired.normalized * Mathf.Min(movement.magnitude, routeRemaining);
            bool moved = false;
            bool steerPatrol = patrolling && !followingArchitecture && now >= escapeUntil &&
                desired.sqrMagnitude > .01f;
            bool detouring = steerPatrol && patrolDetour.Continue(patrolGoal, now);
            int direct = detouring ? patrolDetour.DirectAttempt(now) : 0;
            if (movement.sqrMagnitude > 0.000001f)
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    float side = attempt == 1 ? avoidanceHandedness : -avoidanceHandedness;
                    Vector3 step = movement;
                    if (attempt != direct)
                    {
                        if (detouring) step = patrolDetour.AlongWall(movement.magnitude, attempt == 2);
                        else if (steerPatrol) step = Vector3.Cross(Vector3.up, movement) * side;
                        else step = Quaternion.Euler(0f, side * 95f, 0f) * movement;
                    }
                    // This actor moves by Transform, not CharacterController.
                    // Live cover must participate too: a large wall may remain
                    // active near the player while this rival is virtual.
                    int checkedPoints = 0;
                    Vector3 next;
                    bool clearStep = smoothVirtualMotion
                        ? owner.TryVirtualMotionPath(selfPosition, step, virtualMotionPath, out checkedPoints, out next)
                        : owner.TryVirtualSupportedMove(selfPosition, step, out next);
                    if (detouring && attempt == direct && !clearStep)
                        patrolDetour.DirectBlocked(selfPosition);
                    if (!clearStep) continue;
                    if (detouring) patrolDetour.Advance(attempt, direct, step, now);
                    else if (steerPatrol && attempt != direct)
                        patrolDetour.Start(patrolGoal, selfPosition, step, side, now);
                    else patrolDetour = default;
                    Vector3 facing = clearEngagement ? toward : step;
                    if (smoothVirtualMotion)
                    {
                        virtualMotionPoint = 1;
                        virtualMotionPointCount = checkedPoints;
                        virtualMotionFacing = facing;
                        virtualMotionUsesTravelFacing = !clearEngagement;
                        virtualMotionSpeed = step.magnitude / Mathf.Max(.001f, movementSeconds);
                        virtualMotionActive = true;
                        // Wake only a camera-visible moving proxy. Standing
                        // and all hidden virtual actors retain central sleep.
                        SetCentralDormancy(false);
                    }
                    else
                    {
                        transform.position = next;
                        owner.TrackRivalPosition(spatialSlot, this, next);
                        TurnTowardsTravel(facing, dt);
                        selfPosition = next;
                    }
                    horizontalVelocity = movementSeconds > 0f ? step / movementSeconds : Vector3.zero;
                    moved = true;
                    break;
                }
                if (!moved) horizontalVelocity = Vector3.zero;
            }
            if (!moved)
            {
                // At a concave corner all three sweeps can fail. Try one
                // short diagonal retreat on the next scheduled turn, then
                // resume normal steering. Never add a fourth sweep here.
                if (steerPatrol && movement.sqrMagnitude > .001f &&
                    !(detouring && patrolDetour.BackingOut))
                {
                    Vector3 retreat = Quaternion.Euler(0f, avoidanceHandedness * 120f, 0f) * movement;
                    patrolDetour.Start(patrolGoal, selfPosition, retreat, avoidanceHandedness, now,
                        backOut: true);
                }
                else patrolDetour = default;
            }
            if (!moved && clearEngagement && toward.sqrMagnitude > .001f)
            {
                if (smoothVirtualMotion && visualRoot != null && visualRoot.activeSelf &&
                    !detailedRenderingSuppressed)
                {
                    // Cache strategic facing here; the visible actor turns
                    // with frame time even when its firing hold is stationary.
                    virtualMotionFacing = toward;
                    virtualMotionUsesTravelFacing = false;
                }
                else TurnTowardsTravel(toward, dt);
            }
            // A returning virtual rival can retain a detailed rig in the
            // 145-155m hysteresis band. Its run clock still needs actual
            // travelled distance; far proxy interpolation and vaulting own
            // their separate presentation paths and must not spend it twice.
            if (!smoothVirtualMotion && hasAnimations && visualRoot != null &&
                visualRoot.activeSelf && !detailedRenderingSuppressed)
            {
                Vector3 actualTravel = selfPosition - beforeVirtualMove;
                actualTravel.y = 0f;
                float groundSpeed = actualTravel.magnitude / Mathf.Max(.001f, dt);
                UpdateAnimationBlend(Mathf.Clamp01(groundSpeed / 1.4f), dt);
                TickRivalLocomotion(actualTravel, dt);
            }
            if (hitReceiver != null) hitReceiver.Publish();
            owner.ClearRivalContact(spatialSlot);
            bool settledForShot = UpdateFireSettling(now,
                smoothVirtualMotion ? measuredTravel : selfPosition - beforeVirtualMove, dt,
                clearEngagement);
            if (!healing && carriedGun != null && carriedMagazine == 0 && now >= nextAttack)
            {
                if (carriedReserve > 0)
                {
                    int refill = Mathf.Min(carriedGun.magazineSize, carriedReserve);
                    carriedMagazine = refill;
                    carriedReserve -= refill;
                    nextAttack = now + carriedGun.reloadSeconds;
                    reloadUntil = nextAttack;
                }
                else
                {
                    carriedGun = null;
                    nextLootAt = now + 1f;
                    nextAttack = now + 0.7f;
                }
            }
            // Never synthesize damage to the player or near-player rivals:
            // those interactions require actual colliders and clear muzzle LOS.
            // A far bot can move one metre between scheduled combat ticks.
            // The original pre-move pursuit distance could authorize a shot
            // AFTER the bot retreated outside gun range (or 2.25m melee reach), or
            // deny one after approaching into range. Recheck against the
            // updated selfPosition without another native Transform read.
            if (healing || !owner.AllowRivalDuel || !hasTarget || now < nextAttack ||
                (carriedGun != null && !settledForShot)) return;
            float shotDistanceSqr =
                HorizontalShotDistanceSquared(selfPosition, targetPosition);
            float shotReach = FireRange;
            if (shotDistanceSqr > shotReach * shotReach ||
                (targetPosition - playerPosition).sqrMagnitude <
                    FarSimulationDistance * FarSimulationDistance)
                return;
            // Camera visibility affects presentation only. A distant LOD with
            // a stationary scope receiver still participates in remote combat.
            // Check the victim's simulation mode on each shot; this cached
            // component identity does not confer permission to deal damage.
            if (cachedVirtualDamageTarget != target ||
                cachedVirtualDamageHealth != targetHealth ||
                cachedVirtualDamageRival == null)
            {
                cachedVirtualDamageTarget = target;
                cachedVirtualDamageHealth = targetHealth;
                if (!target.TryGetComponent<AarisOfflineRival>(
                        out cachedVirtualDamageRival))
                    return;
            }
            if (!cachedVirtualDamageRival.virtualBody)
                return;
            if (owner.IsVirtualShotBlocked(selfPosition, targetPosition))
            {
                // Keep the encounter moving when static cover separates the
                // actors, including inside the normal stand-and-fight range.
                virtualCoverTarget = target;
                virtualCoverUntil = now + 0.9f;
                return;
            }
            virtualCoverTarget = null;
            float interval = carriedGun != null
                ? NextRangedInterval()
                : 1.15f;
            nextAttack = now + interval * owner.RemoteCombatIntervalScale(selfPosition, targetPosition);
            if (carriedGun != null) carriedMagazine--;
            if (carriedGun != null &&
                (selfPosition - playerPosition).sqrMagnitude <= 180f * 180f)
            {
                // Only actual ammo-spending shots produce cues. Previously
                // a real fight90-180m away could kill both participants in
                // silence because virtual combat never reached world audio.
                AarisAudioDirector.GunShot(carriedGun.category, carriedGun.id,
                    selfPosition + Vector3.up, isPlayerShot: false, sourceId: spatialSlot + 1);
                owner.ShowRivalGunfire(transform, targetPosition + Vector3.up, carriedGun);
            }
            float hitChance = carriedGun != null
                ? Mathf.Lerp(0.72f, 0.30f,
                    Mathf.Sqrt(shotDistanceSqr) / Mathf.Max(1f, shotReach)) : 0.58f;
            int hits = 0;
            int pellets = carriedGun != null ? carriedGun.pellets : 1;
            for (int i = 0; i < pellets; i++)
                if (NextVirtualRandom() < hitChance) hits++;
            if (hits == 0) return;
            // One distant turn spends one cartridge, including partial
            // pellet hits. Resolve the same vest absorption as a local hit.
            float damage = carriedGun != null
                ? carriedGun.RivalPelletDamage(false, carriedGun.damage) * hits : 6f;
            if (carriedGun != null) targetHealth.ApplyHitDamage(damage, gameObject, false);
            else targetHealth.ApplyDamage(damage, gameObject);
        }

        // Horizontal range is intentional: stance and terrain elevation are
        // handled by the separate physical LOS / virtual terrain-cover gate.
        // These helpers allocate nothing and never touch native Unity objects.
        private static float HorizontalShotDistanceSquared(Vector3 from, Vector3 to)
        {
            float dx = to.x - from.x, dz = to.z - from.z;
            return dx * dx + dz * dz;
        }

        private static bool IsPostMoveShotInRangeAndFacing(
            Vector3 from, Vector3 forward, Vector3 to, float reach)
        {
            Vector3 delta = to - from;
            delta.y = 0f;
            float distanceSqr = delta.sqrMagnitude;
            // Squared-distance rejection avoids a square root for out-of-range
            // shots. At near-zero separation the muzzle ray itself remains
            // authoritative, as in the original physical firing path.
            return distanceSqr <= reach * reach &&
                (distanceSqr <= 0.0001f ||
                 Vector3.Dot(forward, delta) > 0.84f * Mathf.Sqrt(distanceSqr));
        }

        private float NextVirtualRandom()
        {
            remoteLootSeed = remoteLootSeed * 1664525u + 1013904223u;
            return (remoteLootSeed & 0x00FFFFFFu) * (1f / 16777216f);
        }

        private void UpdateAnimationBlend(float wanted, float dt)
        {
            // Actual travel owns the run phase; a blocked bot's feet stop
            // immediately and its pose settles quickly into a quiet idle.
            visualBlend = Mathf.MoveTowards(visualBlend, wanted, dt * (wanted < .025f ? 12f : 6f));
        }

        private Vector3 lastKnownPosition;
        private float investigateUntil, reactionAt;
        private const float UnarmedPlayerInterestRadius = 12f;

        internal void HearPlayer(Vector3 origin, float now, bool loud)
        {
            if (!IsAlive || !AarisTacticalSoundQueue.Finite(origin)) return;
            if (now >= investigateUntil) reactionAt = now + (loud ? .18f : .28f);
            contactSearch.Hear(origin, now < investigateUntil, now);
            lastKnownPosition = origin;
            investigateUntil = Mathf.Max(investigateUntil, now + (loud ? 5f : 2.5f));
            lastThreatAt = now;
            if (loud && !virtualBody && deployAfter <= 0f && now >= nextCoverQuery && owner.TryClaimProactiveCover(now))
                TrySeekTacticalCover(origin, now);
        }

        internal static bool InPlayerView(Vector3 forward, Vector3 delta, float sight, AarisBattleActions.PlayerStance stance)
        {
            float scale = stance == AarisBattleActions.PlayerStance.Prone ? .38f :
                stance == AarisBattleActions.PlayerStance.Crouching ? .64f : 1f;
            float range = sight * scale;
            if (delta.sqrMagnitude >= range * range) return false;
            delta.y = 0f;
            float facing = Vector3.Dot(forward, delta);
            // 110 degree horizontal cone, including at point blank.
            return facing > 0f && facing * facing >= delta.sqrMagnitude * .329f;
        }

        internal bool HasPlayerSightForSelection()
        {
            if (!HasVisibleBody || playerTarget == null || playerTargetHealth == null ||
                playerTargetHealth.IsDead) return false;
            Vector3 towardPlayer = playerTarget.position - transform.position;
            float reach = carriedGun == null || (carriedMagazine <= 0 && carriedReserve <= 0)
                ? UnarmedPlayerInterestRadius : SightRange;
            var stance = playerActions != null ? playerActions.MovementStance : AarisBattleActions.PlayerStance.Standing;
            return InPlayerView(transform.forward, towardPlayer, reach, stance) && HasSightTo(playerTarget);
        }

        private bool HasSight() { return HasSightTo(target); }

        internal bool HasSightToRival(Transform victim)
        {
            bool openMuzzle = false;
            return HasAlternativeSight(victim, ref openMuzzle);
        }

        // The flag is local to one search. Never retain a clearance across
        // movement, a callback, or the separate authoritative firing check.
        internal bool HasAlternativeSight(Transform victim, ref bool openMuzzle)
        {
            if (victim == null) return false;
            if (!openMuzzle)
            {
                EnsurePhysicalCombatBuffers();
                if (!CheckMuzzleSegment(victim, out openMuzzle)) return false;
            }
            return TryGetSightHit(victim, out _);
        }

        private bool HasSightTo(Transform victim)
        {
            // The long eye ray starts 48 cm in front of the rival. A thin
            // nearby wall can sit completely behind that ray origin. Apply
            // the same short muzzle obstruction to target acquisition, not
            // only to the final shot: otherwise an occluded bot can reserve
            // one of just two player-attack slots and freeze behind cover.
            // The short RaycastNonAlloc reuses this bot's existing hit array.
            return victim != null && MuzzlePathClear(victim) &&
                TryGetSightHit(victim, out RaycastHit ignored);
        }

        private bool TryGetSightHit(Transform victim, out RaycastHit shotHit)
        {
            return TryGetSightHitAndOrigin(victim, out shotHit, out _);
        }

        private bool TryGetSightHitAndOrigin(Transform victim, out RaycastHit shotHit,
            out Vector3 shotOrigin)
        {
            shotHit = default(RaycastHit);
            shotOrigin = Vector3.zero;
            if (victim == null) return false;
            EnsurePhysicalCombatBuffers();
            Transform shooter = transform;
            Vector3 eye = shooter.position + shooter.forward * .48f + Vector3.up * RivalShotHeight;
            // Return the actual admitted segment for pass-by audio, without
            // another pair of native Transform reads after the physics query.
            shotOrigin = eye;
            CharacterController body = victim == playerTarget ? playerTargetCapsule :
                victim == target ? targetCapsule : null;
            // Aim inside the live collision capsule, never at a fixed standing
            // 1.07m point above a crouched/prone player. The physics ray still
            // requires the victim to be the FIRST unobstructed collider.
            Vector3 aimPoint = body != null
                ? victim.TransformPoint(body.center) : victim.position + Vector3.up * 1.07f;
            Vector3 to = aimPoint - eye;
            float distance = to.magnitude;
            if (distance < .1f) return false;
            Ray ray = new Ray(eye, to / distance);
            // Most sight lines have no self contact. A closest-hit query
            // can prune everything behind a wall instead of returning all
            // overlapping bodies, foliage and walls to managed code.
            if (!Physics.Raycast(ray, out RaycastHit nearestHit, distance,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) return false;
            Collider firstCollider = nearestHit.collider;
            if (firstCollider == null) return false;
            Transform firstContact = firstCollider.transform;
            if (!firstContact.IsChildOf(shooter))
            {
                shotHit = nearestHit;
                return firstContact.IsChildOf(victim) &&
                    (owner == null || !owner.HasInactiveRivalShotCover(ray, nearestHit.distance));
            }

            // A shoulder or another child collider in front of the eye
            // requires the original ordered external-contact resolution.
            int count = Physics.RaycastNonAlloc(ray, sightHits, distance,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            RaycastHit[] hits = sightHits;
            if (count >= sightHits.Length)
            {
                // Saturated NonAlloc hits are unordered and may not contain
                // the closest obstacle. Retry in a reusable larger buffer.
                hits = crowdedSightHits;
                count = Physics.RaycastNonAlloc(ray, crowdedSightHits, distance,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                // The closest collider was ours and the full external set
                // is unknown. Fail closed without repeating the same ray.
                if (count >= crowdedSightHits.Length) return false;
            }
            float first = distance + 1f;
            Collider closest = null;
            for (int i = 0; i < count; i++)
            {
                var hit = hits[i];
                // Only a nearer external hit can change the result. Keep the
                // first valid hit on ties, even when the buffer is unordered.
                if (!(hit.distance < first)) continue;
                Collider contact = hit.collider;
                if (contact == null || contact.transform.IsChildOf(shooter)) continue;
                first = hit.distance;
                closest = contact;
                shotHit = hit;
            }
            return closest != null && closest.transform.IsChildOf(victim) &&
                (owner == null ||
                 !owner.HasInactiveRivalShotCover(ray, shotHit.distance));
        }

        // The LOS origin may lie beyond a thin nearby wall. A scheduled shot
        // must also clear the short body-to-muzzle path, not just the long ray.
        // Reuse the per-bot hit buffer; no per-shot managed allocations.
        private bool MuzzlePathClear(Transform intendedVictim)
        {
            EnsurePhysicalCombatBuffers();
            return CheckMuzzleSegment(intendedVictim, out _);
        }

        private bool CheckMuzzleSegment(Transform intendedVictim, out bool openForAnyVictim)
        {
            openForAnyVictim = false;
            Transform shooter = transform;
            Vector3 bodyEye = shooter.position + Vector3.up * RivalShotHeight;
            Ray ray = new Ray(bodyEye, shooter.forward);
            int count = Physics.RaycastNonAlloc(ray, sightHits, .48f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            RaycastHit[] hits = sightHits;
            if (count >= sightHits.Length)
            {
                // A full NonAlloc result is unordered, not necessarily blocked:
                // it can contain only the shooter's own weapon/rig colliders.
                // Retry with the already-owned larger buffer on rare dense rays.
                hits = crowdedSightHits;
                count = Physics.RaycastNonAlloc(ray, crowdedSightHits, .48f,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                // Still saturated? Fail closed; do not let any missing wall
                // permit damage or reserve a player attacker slot.
                if (count >= crowdedSightHits.Length) return false;
            }
            bool touchedVictim = false;
            for (int i = 0; i < count; i++)
            {
                Collider hit = hits[i].collider;
                if (hit == null) continue;
                Transform contact = hit.transform;
                if (contact.IsChildOf(shooter)) continue;
                if (intendedVictim == null || !contact.IsChildOf(intendedVictim)) return false;
                touchedVictim = true;
            }
            // The first 48cm can contain streamed-out thin cover that a
            // long ray starting at the muzzle never intersects.
            bool clear = owner == null || !owner.HasInactiveRivalShotCover(ray, .48f);
            openForAnyVictim = clear && !touchedVictim;
            return clear;
        }

        private void OnDamaged(AarisOfflineHealth victim, float loss, GameObject attacker)
        {
            if (victim == null || loss <= 0f) return;
            healingUntil = 0f;
            lastThreatAt = Time.time;
            RecordRivalHitVisual();
            if (victim.IsDead || attacker == null || attacker == gameObject) return;
            Vector3 damageOrigin = attacker.transform.position;
            if (playerTarget != null && (attacker.transform == playerTarget || attacker.transform.IsChildOf(playerTarget)))
            {
                NotePlayerHit(damageOrigin, Time.time);
                HearPlayer(damageOrigin, Time.time, true);
            }
            // Damage callbacks only arrive on real HP loss. Prefer a recent
            // living rival aggressor over a random nearby rival for four seconds.
            // This must never let a player bypass MayAttackPlayer's two slots.
            if (attacker.TryGetComponent<AarisOfflineRival>(out AarisOfflineRival rivalAttacker) &&
                rivalAttacker != this && rivalAttacker.IsAlive)
            {
                recentRivalAttacker = rivalAttacker;
                recentRivalAttackerUntil = Time.time + 4f;
            }
            // Shotguns may report eight damage events in one frame. React to
            // the burst once instead of accumulating 8 * 65 degrees of
            // wandering and an unbounded turnOffset on successive pellets.
            // Subsequent genuine bursts can still provoke another reaction.
            if (Time.time >= nextHitReaction)
            {
                nextHitReaction = Time.time + 0.22f;
                turnOffset += avoidanceHandedness * 65f;
                nextThink = 0f;
            }
            // A cover search is more expensive: retain its 1.5 s cadence.
            // Remote abstract damage must never trigger a physics cover query.
            if (virtualBody || Time.time < nextCoverQuery) return;
            if (deployAfter > 0f) return;
            TrySeekTacticalCover(damageOrigin, Time.time);
        }

        internal bool ReservesCoverNear(Vector3 destination, float now)
        {
            if (now >= coverUntil || Mathf.Abs(destination.y - coverDestination.y) > 2.5f)
                return false;
            Vector3 delta = destination - coverDestination;
            delta.y = 0f;
            return delta.sqrMagnitude < 4f * 4f && IsAlive;
        }

        private void TrySeekTacticalCover(Vector3 attackerPosition, float now)
        {
            EnsurePhysicalCombatBuffers();
            nextCoverQuery = now + 1.5f;
            if (AarisMobileStreamingFrameGate.PaceOptionalWork)
            {
                owner.QueueCoverSearch(this, attackerPosition, now);
                return;
            }
            ResolveTacticalCover(attackerPosition, now);
        }

        internal bool CanSearchCover => !virtualBody && deployAfter <= 0f && peekAfter <= 0f && IsAlive && gameObject.activeInHierarchy;

        internal static bool TryTacticalCoverPoint(Bounds bounds, Vector3 attackerPosition,
            Vector3 selfPosition, out Vector3 candidate)
        {
            candidate = default;
            Vector3 center = bounds.center, extent = bounds.extents;
            if (!AarisTacticalSoundQueue.Finite(center) || !AarisTacticalSoundQueue.Finite(extent) ||
                !AarisTacticalSoundQueue.Finite(attackerPosition) || !AarisTacticalSoundQueue.Finite(selfPosition) ||
                extent.x < 0f || extent.z < 0f) return false;
            Vector3 axis = center - attackerPosition;
            axis.y = 0f;
            if (axis.sqrMagnitude < .01f) return false;
            axis.Normalize();
            // Distance to the box edge along the actual threat direction.
            // max(x,z) projected a 40m-wide, 30cm-deep wall's shelter 20m
            // behind it, outside the cover search even at its thin rear face.
            float x = Mathf.Abs(axis.x), z = Mathf.Abs(axis.z);
            float edge = Mathf.Min(x > .00001f ? extent.x / x : float.PositiveInfinity,
                z > .00001f ? extent.z / z : float.PositiveInfinity);
            candidate = center + axis * (edge + 1.1f);
            candidate.y = selfPosition.y;
            return AarisTacticalSoundQueue.Finite(candidate);
        }

        // A sphere query includes floors above and below this one. A cover
        // ray ends 1 m above a supported point. Support lies between -0.8
        // and +0.6 m from the feet, plus 8 cm of clearance and at most
        // 12 cm of slope lift. Round outward to tolerate contact error.
        // Keep elevated attackers in the interval, including stair fights.
        internal static bool CanBlockCoverRay(Bounds obstacle, float muzzleY, float feetY)
        {
            return obstacle.max.y >= Mathf.Min(muzzleY, feetY + .25f) - .01f &&
                obstacle.min.y <= Mathf.Max(muzzleY, feetY + 1.85f) + .01f;
        }

        private bool TryGroundedCoverPoint(Vector3 candidate, out Vector3 grounded)
        {
            grounded = candidate;
            // A cover goal is a nearby place to stand on this floor, not a
            // request to jump to a roof or into a ravine. The real closest
            // support and full standing capsule must both be valid. These
            // queries run only for an improved candidate on the 1.5s search.
            if (!Physics.Raycast(candidate + Vector3.up * .6f, Vector3.down,
                out RaycastHit support, 1.4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                return false;
            Collider floor = support.collider;
            if (floor == null || floor is CharacterController ||
                AarisRivalHitReceiver.IsQueryReceiver(floor) ||
                support.normal.y < .731354f || support.point.y <= AarisOfflineBRDirector.OceanCutoff)
                return false;
            Rigidbody body = support.rigidbody;
            if (body != null && !body.isKinematic) return false;
            const float radius = .31f;
            // On a slope the centre-line ground point is lower than the
            // capsule's actual contact. Lift the probe by the sphere/plane
            // contact offset instead of shrinking away foot clearance.
            grounded.y = support.point.y + AarisOfflineBRDirector.VirtualGroundClearance +
                radius * (1f / support.normal.y - 1f);
            if (owner != null && owner.HasInactiveCoverAtRivalFeet(grounded)) return false;
            return !Physics.CheckCapsule(grounded + Vector3.up * radius,
                grounded + Vector3.up * (1.8f - radius), radius,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        }

        internal void ResolveTacticalCover(Vector3 attackerPosition, float now)
        {
            // Cover candidates are evaluated in one synchronous physics
            // callback. Snapshot both live poses before the overlap; retain
            // the same collider filtering, costs and native cover raycasts.
            Transform selfTransform = transform;
            Vector3 selfPosition = selfTransform.position;
            Vector3 away = selfPosition - attackerPosition;
            away.y = 0f;
            if (away.sqrMagnitude < .01f) return;
            // Only the squared near-zero guard needs 'away'. Its normalized
            // vector was never consumed by cover ranking or raycast.
            Vector3 coverSearchCenter = selfPosition + Vector3.up;
            int count = Physics.OverlapSphereNonAlloc(coverSearchCenter,
                11f, coverCandidates, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);
            Collider[] candidates = coverCandidates;
            if (count >= coverCandidates.Length)
            {
                // NonAlloc overlap hits are unordered. The first 24 may
                // contain only foliage, missing useful building cover.
                candidates = crowdedCoverCandidates;
                count = Physics.OverlapSphereNonAlloc(coverSearchCenter,
                    11f, crowdedCoverCandidates, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore);
            }
            if (count == 0 || owner == null) return;
            var options = owner.coverOptions;
            Vector3 coverFrom = attackerPosition + Vector3.up * 1.25f;
            int optionCount = 0;
            for (int i = 0; i < count; i++)
            {
                Collider obstacle = candidates[i];
                if (obstacle == null || obstacle is TerrainCollider ||
                    obstacle is CharacterController || AarisRivalHitReceiver.IsQueryReceiver(obstacle)) continue;
                Bounds bounds = obstacle.bounds;
                if (bounds.size.y < .9f || bounds.size.y > 18f) continue;
                if (!CanBlockCoverRay(bounds, coverFrom.y, selfPosition.y)) continue;
                // Only the far side relative to the sampled shooter is valid.
                if (!TryTacticalCoverPoint(bounds, attackerPosition, selfPosition, out Vector3 candidate))
                    continue;
                float cost = (candidate - selfPosition).sqrMagnitude;
                if (cost < 2f || cost > 160f) continue;
                AarisOfflineBRDirector.CoverOption.Push(options, optionCount++,
                    new AarisOfflineBRDirector.CoverOption { index = i, point = candidate, cost = cost });
            }
            // OverlapSphere results are unordered. Try nearer options first.
            // Adding vertical displacement cannot improve the XZ lower
            // bound. Equal final costs keep the original overlap order.
            float best = float.PositiveInfinity;
            int bestIndex = int.MaxValue;
            while (optionCount > 0)
            {
                var option = AarisOfflineBRDirector.CoverOption.Pop(options, --optionCount);
                if (option.cost > best || (option.cost == best && option.index >= bestIndex)) break;
                Collider obstacle = candidates[option.index];
                // A self collider can never win. Check its hierarchy only when
                // the lower bound still permits a win, before any ground probe.
                if (obstacle.transform.IsChildOf(selfTransform)) continue;
                Vector3 candidate = option.point;
                if (!TryGroundedCoverPoint(candidate, out candidate)) continue;
                float cost = (candidate - selfPosition).sqrMagnitude;
                if (cost < 2f || cost > 160f || cost > best ||
                    (cost == best && option.index >= bestIndex)) continue;
                // A low obstacle must really stop a standing-height shot.
                Vector3 coverRay = candidate + Vector3.up - coverFrom;
                float coverDistance = coverRay.magnitude;
                if (coverDistance < .2f ||
                    !obstacle.Raycast(new Ray(coverFrom, coverRay / coverDistance),
                        out RaycastHit blocker, coverDistance)) continue;
                // Native support/occlusion rejects most foliage and unusable
                // shelter. Only a genuinely useful improvement scans the
                // shared 100-rival reservation roster.
                if (!owner.IsRivalCoverAvailable(candidate, spatialSlot, now)) continue;
                best = cost;
                bestIndex = option.index;
                coverDestination = candidate;
            }
            if (best < float.PositiveInfinity)
                coverUntil = now + Mathf.Max(
                    medkits > 0 && health.CurrentHealth < health.MaximumHealth * .5f
                        ? HealQuietSeconds + MedkitUseSeconds + .75f : 2f,
                    carriedGun != null && carriedMagazine <= 3
                        ? carriedGun.reloadSeconds + .35f : 2f);
        }

        private void OnDied(AarisOfflineHealth defeated)
        {
            if (deathHandled || defeated == null || !defeated.IsDead) return;
            deathHandled = true;
            SetScavengeTarget(null);
            if (groundWindowVaultActive) FinishGroundWindowVault(Time.unscaledTime);
            SetNativeReceiverEnabled(false);
            if (owner != null)
            {
                owner.RemoveRival(this);
                // The health component records the actual lethal attacker
                // before any nested Damage or Died observer can run.
                GameObject attacker = defeated.KillingAttacker;
                owner.ReportRivalElimination(attacker, gameObject);
                owner.DropRivalLoot(transform.position, carriedGun,
                    carriedMagazine, carriedReserve, medkits, remoteLootSeed);
            }
            // Logical/physical elimination is immediate. The prewarmed
            // presentation component finishes a short gravity-shaped fall;
            // the kill callback never instantiates or destroys native objects.
            if (graph.IsValid()) graph.Stop();
            enabled = false;
            BeginRivalDeathPresentation();
        }

        private void OnDestroy()
        {
            if (groundWindowVaultActive) FinishGroundWindowVault(Time.unscaledTime);
            if (hitReceiver != null) { hitReceiver.Dispose(); hitReceiver = null; }
            if (owner != null) owner.RemoveRival(this);
            if (health != null)
            {
                health.Died -= OnDied;
                health.Damaged -= OnDamaged;
            }
            if (graph.IsValid()) graph.Destroy();
        }
    }
}
