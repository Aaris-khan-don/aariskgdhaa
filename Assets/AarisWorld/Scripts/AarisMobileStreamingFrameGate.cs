using UnityEngine;

namespace Aaris.MapReview
{
    /// <summary>
    /// Coordinates optional 3D model and nonessential Foley audio imports across streamers.
    /// Per-streamer budgets alone can still create several heavy hierarchies in
    /// the same rendered frame. This adds one shared budget-device Android admission
    /// slot; essential gameplay and existing collision/visibility stay live.
    /// </summary>
    internal static class AarisMobileStreamingFrameGate
    {
        // One display tick can be much shorter than one game frame. Leave
        // room for clock jitter and retain the caller's existing late-frame
        // threshold on slower displays or when no refresh data is available.
        internal static float LateInterval(float budget, float refresh, float fraction = .42f)
        {
            float slack = budget * fraction;
            if (refresh > 0f)
                slack = System.Math.Min(slack, System.Math.Max(budget * .10f, refresh * .8f));
            return budget + slack;
        }

        internal enum Work
        {
            General, SceneLoad, SceneUnload, VisualIn, VisualOut,
            ShaderDraw, RivalRig, RivalProxy, RivalReceiver, Index,
            RoadVehicle, GroundLoot, GroundSupply, LeafPool, VehicleRetirement, FlightVisual,
            LootRetirement, Count
        }

        [System.Flags]
        internal enum FrameActivity
        {
            None = 0, Turn = 1, Shot = 2, Scope = 4, Physics = 8,
            AssetCleanup = 16, SceneIntegration = 32, Input = 64,
            Hit = 128, Kill = 256, Loot = 512, BotWake = 1024, Drop = 2048
        }

        private static long frameStartTicks;
        private static int timingFrame = -1;
        private static int protectedThroughFrame = -1;
        private const int TurnPeriod = 5;
        private static int turnStart = -1, lastTurn = -1;
#if UNITY_ANDROID && !UNITY_EDITOR
        private static int turnProgressFrame = -1, lastInteractionBlock = -1;
        private static int lastPressureBlock = -1, pressureBlockCount;

        // A hint to re-evaluate a denied district transition, never a claim.
        // Leave shot tails and slots already taken by other systems alone.
        internal static bool DistrictTurnOpening =>
            turnProgressFrame == Time.frameCount && protectedThroughFrame < turnProgressFrame &&
            claimedFrame != turnProgressFrame && currentWorkMask == 0 && PaceOptionalWork;
#endif
        private static FrameActivity protectedActivity;
        private static FrameActivity activity, priorActivity;
        private static int currentWorkMask, priorWorkMask;
        // Keep the largest timed section, not a sum. Some measured scopes
        // contain other scopes, and an admission alone may have no timer.
        private static Work peakWork;
        private static float peakWorkMs;
        internal static Work PreviousPeakWork { get; private set; }
        internal static float PreviousPeakWorkMs { get; private set; }
        private static float recentCpuMs, recentGpuMs;
        // The runtime samples every 15 frames. A driver may stop supplying
        // either timer independently, particularly after pause or a backend reset.
        private const int TimingLifetimeFrames = 45;
        private static int lastCpuTimingFrame, lastGpuTimingFrame;
        private static ulong lastFrameStartTimestamp;
        private static readonly float[] initialCostMs =
            { 1.0f, 1.35f, 1.35f, 0.55f, 0.50f, 1.20f, 1.8f, 0.55f, 0.65f, 0.50f,
              1.8f, 1.2f, 0.65f, 0.50f, 0.65f, 1.2f, 0.50f };
        private static readonly float[] typicalCostMs = new float[(int)Work.Count];
        private static readonly float[] tailCostMs = new float[(int)Work.Count];
        // Historical CPU/GPU pressure may remain above the target for an
        // entire slow-device match. It must not strand sliced startup pools
        // or original scene assets indefinitely. Each work kind retains its
        // own wait, so another cheap/successful job cannot erase that wait.
        private const int DueMeasuredProgressFrames = 8;
        private const int SpeculativeMeasuredProgressFrames = 32;
        private const int MeasuredProgressSpacingFrames = 4;
        private const int MeasuredWaiterExpiryFrames = 16;
        private static readonly int[] measuredBudgetWaitFramePlusOne = new int[(int)Work.Count * 2];
        private static readonly int[] measuredBudgetRequestFramePlusOne = new int[(int)Work.Count * 2];
        // Reserve a turn for a later Update/coroutine in this frame only.
        // Sparse callers keep their age, but an unused turn must not block
        // every other system until the next poll (or forever under input).
        private static readonly int[] offeredFramePlusOne = new int[(int)Work.Count * 2];
        private static int nextMeasuredProgressIndex;
        private static int uncommittedProbeIndex = -1;
#if UNITY_ANDROID && !UNITY_EDITOR
        private static int lastLateProgressFrame = -1, lateProgressDeferrals;
#endif
        private static int lastMeasuredProgressFrame = -1, lastMeasuredDeferralFrame = -1;
        internal static int MeasuredBudgetDeferredFrames { get; private set; }
        internal static int MeasuredBudgetDueProgressAdmissions { get; private set; }
        internal static int MeasuredBudgetSpeculativeProgressAdmissions { get; private set; }

        // Even a slow swipe changes the visible forest every frame. Hold
        // quality increases without reserving the frame against due pickups.
        internal static bool CameraTurning => timingFrame == Time.frameCount &&
            (activity & FrameActivity.Turn) != 0;
        // A streaming poll sees the last rendered camera. Give it one
        // settled sample after the drag, including gaps between packets.
        internal static bool ViewChanging => timingFrame == Time.frameCount &&
            ((activity | priorActivity) & FrameActivity.Turn) != 0;
        internal static FrameActivity PreviousFrameActivity => priorActivity;
        internal static int PreviousFrameWorkMask => priorWorkMask;

        // An unconstrained phone can skip the optional-work timer entirely.
        // Read a completed frame without starting a budget or borrowing old
        // activity after a gap. The delta observed in Update belongs to N-1.
        internal static void ReadCompletedFrame(out int activityMask, out int workMask)
        {
            int frame = Time.frameCount;
            bool advanced = timingFrame == frame;
            bool pending = timingFrame == frame - 1;
            activityMask = advanced ? (int)priorActivity : pending ? (int)activity : 0;
            workMask = advanced ? priorWorkMask : pending ? currentWorkMask : 0;
        }

        internal static void BeginBudgetFrame()
        {
            int frame = Time.frameCount;
            if (timingFrame == frame) return;
            bool continuous = timingFrame == frame - 1;
#if UNITY_ANDROID && !UNITY_EDITOR
            // The same shot cadence can occupy every opening during a pan.
            // Check at rollover, before new input or duplicate turn reports.
            if (continuous && turnProgressFrame >= 0 && turnProgressFrame == frame - 1 &&
                currentWorkMask == 0)
            {
                bool interaction = protectedThroughFrame >= turnProgressFrame;
                bool evaluated = pressureDecisionFrame == turnProgressFrame;
                // Fixed-step catch-up claims the slot before a due visual
                // reaches the pressure check. Count that missed opening too,
                // but not the third burst that permits streaming progress.
                bool catchupHeld = physicsBurstFrame == turnProgressFrame &&
                    consecutivePhysicsCatchupDeferrals > 0;
                bool pressure = evaluated && pressureBlockedThisFrame;
                bool retry = (interaction || pressure || catchupHeld) && lastInteractionBlock >= 0 &&
                    turnProgressFrame - lastInteractionBlock <= 2 * TurnPeriod;
                if (interaction)
                {
                    // A burst may leave only one free frame after the full
                    // pressure wait. Do not wait another cycle to try it.
                    retry |= evaluated && consecutivePressureDeferrals >= MaximumPressureDeferralFrames;
                    lastInteractionBlock = turnProgressFrame;
                }
                else if (pressure || (catchupHeld && consecutivePressureDeferrals == 0))
                {
                    // Periodic late presents or physics reservations can hit
                    // every fifth frame. Shift after three consecutive misses.
                    // A physics-only miss must not advance a separate, still
                    // pending pressure wait on an already overloaded phone.
                    pressureBlockCount = lastPressureBlock >= 0 &&
                        turnProgressFrame - lastPressureBlock == TurnPeriod ? pressureBlockCount + 1 : 1;
                    lastPressureBlock = turnProgressFrame;
                    retry |= pressureBlockCount >= 3;
                }
                // Move the opportunity, never grant work here. All input,
                // native, measured and pressure checks run again next frame.
                if (retry) turnStart = frame - (TurnPeriod - 1);
            }
#endif
            timingFrame = frame;
            // A denied site cannot keep winning the oldest wait indefinitely.
            // Its turn lasts through the final claim in this frame only.
            if (uncommittedProbeIndex >= 0)
            {
                measuredBudgetWaitFramePlusOne[uncommittedProbeIndex] = 0;
                uncommittedProbeIndex = -1;
            }
            if (frame - lastCpuTimingFrame > TimingLifetimeFrames) recentCpuMs = 0f;
            if (frame - lastGpuTimingFrame > TimingLifetimeFrames) recentGpuMs = 0f;
            frameStartTicks = Timestamp();
            priorActivity = continuous ? activity : FrameActivity.None;
            priorWorkMask = continuous ? currentWorkMask : 0;
            PreviousPeakWork = continuous ? peakWork : default;
            PreviousPeakWorkMs = continuous ? peakWorkMs : 0f;
            peakWork = default;
            peakWorkMs = 0f;
            activity = FrameActivity.None;
            currentWorkMask = 0;
#if UNITY_ANDROID && !UNITY_EDITOR
            // Repeated late presents can be interleaved with a few good
            // frames even when a driver supplies no CPU/GPU timing. Leave
            // breathing room between optional builds until pacing settles.
            if (PaceOptionalWork)
            {
                float budget = CurrentFrameBudgetSeconds(frame);
                float elapsed = Time.unscaledDeltaTime;
                // A busy import or input fence may keep every caller out of
                // ShouldDeferForFramePressure on the actual hitch frame.
                if (elapsed >= LongHitchThresholdSeconds)
                    longHitchRecoveryThroughFrame = frame + LongHitchRecoveryFrames;
                // Isolated double-length frames can recur every 8-12 frames.
                // The ordinary debt is paid off after just three good frames,
                // and a 250 ms stall clears it outright. Track those episodes
                // independently, once per presented frame, including when no
                // streamer asked for a slot. Discard stale or suspended time.
                // Switching 90 <-> 120 Hz can keep the same 30 FPS budget.
                // Start both short histories on the same display sample.
                bool cadenceChanged = budget != observedBudget ||
                    System.Math.Abs(observedRefresh - RefreshSeconds) > .00025f;
                if (!continuous || cadenceChanged || !(elapsed > 0f && elapsed < 2f))
                {
                    recentStalls = 0;
                    lastSpeculativeStall = speculativeHoldThroughFrame = -1;
                }
                else
                {
                    recentStalls = ((recentStalls << 1) | (elapsed >= 1.95f * budget ? 1u : 0u)) & 0x00FFFFFFu;
                    // The interval belongs to the preceding frame. If two
                    // consecutive speculative starts coincide with separate
                    // stall onsets, space the next one six frames from the
                    // last. A successful retry clears the streak. This is a
                    // scheduling hint, not proof that the import was slow.
                    if (lastSpeculativeFrame >= 0 && lastSpeculativeFrame == frame - 1)
                    {
                        bool onset = (recentStalls & 3u) == 1u;
                        if (onset && lastSpeculativeStall >= 0 && frame - lastSpeculativeStall < 24)
                            speculativeHoldThroughFrame = lastSpeculativeFrame + 5;
                        lastSpeculativeStall = onset ? frame : -1;
                    }
                }
                if (cadenceChanged || elapsed >= LongHitchThresholdSeconds)
                {
                    observedBudget = budget;
                    observedRefresh = RefreshSeconds;
                    missedFrameDebt = 0;
                    recentMisses = 0;
                }
                else
                {
                    // Three on-time frames pay off one miss. Keep a short
                    // history too, so a hitch every 4-12 frames is observable
                    // even when debt is zero. Advance once per rendered frame.
                    bool late = elapsed > LateInterval(budget, RefreshSeconds, .25f);
                    recentMisses = ((recentMisses << 1) | (late ? 1u : 0u)) & 0x00FFFFFFu;
                    if (late) missedFrameDebt = System.Math.Min(48, missedFrameDebt + 3);
                    else if (missedFrameDebt > 0) missedFrameDebt--;
                }
            }
#endif
        }

        internal static long Timestamp() => System.Diagnostics.Stopwatch.GetTimestamp();

        internal static float ElapsedMs(long start)
        {
            return (float)((Timestamp() - start) * (1000d / System.Diagnostics.Stopwatch.Frequency));
        }

        internal static void MarkActivity(FrameActivity cause)
        {
            BeginBudgetFrame();
            activity |= cause;
        }

        internal static void ProtectInteraction(FrameActivity cause, int tailFrames = 1)
        {
            MarkActivity(cause);
            // Both touch and camera code can report the same pan. A two-frame
            // tail renewed on every sample starves arrivals until finger-up.
            // Leave one opportunity per five frames of sustained turning for
            // due work. Never shorten input, shot, scope or drop reservations.
            if (cause == FrameActivity.Turn)
            {
                int frame = Time.frameCount;
                if (turnStart < 0 || frame < lastTurn || frame - lastTurn > 3)
                {
                    turnStart = frame;
#if UNITY_ANDROID && !UNITY_EDITOR
                    lastInteractionBlock = lastPressureBlock = -1;
                    pressureBlockCount = 0;
#endif
                }
                lastTurn = frame;
                int phase = (frame - turnStart) % TurnPeriod;
                if (phase == TurnPeriod - 1)
                {
#if UNITY_ANDROID && !UNITY_EDITOR
                    turnProgressFrame = frame;
#endif
                    return;
                }
                tailFrames = System.Math.Min(tailFrames, TurnPeriod - 2 - phase);
            }
            if (Time.frameCount > protectedThroughFrame) protectedActivity = FrameActivity.None;
            protectedActivity |= cause;
            protectedThroughFrame = System.Math.Max(protectedThroughFrame, Time.frameCount + tailFrames);
        }

        // Explicit reservations also protect a first quality claim on
        // devices that do not otherwise serialize optional streaming.
#if UNITY_ANDROID && !UNITY_EDITOR
        internal static bool WorldWorkReserved => nativeReservationFrame == Time.frameCount || IsInteractionFrame;
#else
        internal static bool WorldWorkReserved => false;
#endif

        internal static bool IsInteractionFrame
        {
            get
            {
                if (Time.frameCount > protectedThroughFrame) return false;
                MarkActivity(protectedActivity);
                return true;
            }
        }

        // Pause does not advance frameCount, so the normal 45-frame expiry
        // cannot remove a pre-background pressure sample on resume.
        internal static void ResetObservedFrameTiming()
        {
            peakWork = PreviousPeakWork = default;
            peakWorkMs = PreviousPeakWorkMs = 0f;
            recentCpuMs = recentGpuMs = 0f;
            lastCpuTimingFrame = lastGpuTimingFrame = -TimingLifetimeFrames;
            lastFrameStartTimestamp = 0;
#if UNITY_ANDROID && !UNITY_EDITOR
            // Android may switch display modes in the background.
            nextFrameBudgetRefresh = -1;
#endif
            ResetMeasuredBudgetProgress();
        }

        private static void ResetMeasuredBudgetProgress()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            missedFrameDebt = 0;
            recentMisses = recentStalls = 0;
            lastSpeculativeStall = speculativeHoldThroughFrame = -1;
            measuredRecoveryFrame = -1;
            periodicStallsThroughFrame = districtHoldThroughFrame = -1;
            severeNextFrame = false;
            observedBudget = 0f;
#endif
            System.Array.Clear(measuredBudgetWaitFramePlusOne, 0, measuredBudgetWaitFramePlusOne.Length);
            System.Array.Clear(measuredBudgetRequestFramePlusOne, 0, measuredBudgetRequestFramePlusOne.Length);
            System.Array.Clear(offeredFramePlusOne, 0, offeredFramePlusOne.Length);
            nextMeasuredProgressIndex = 0;
            uncommittedProbeIndex = -1;
#if UNITY_ANDROID && !UNITY_EDITOR
            lastLateProgressFrame = -1;
            lateProgressDeferrals = 0;
#endif
            lastMeasuredProgressFrame = lastMeasuredDeferralFrame = -1;
        }

        internal static bool ObserveFrameTiming(double cpuMs, double gpuMs, ulong frameStartTimestamp = 0)
        {
            // GetLatestTimings may still point at the last completed capture.
            // An unavailable timestamp cannot identify a duplicate.
            if (frameStartTimestamp != 0 && frameStartTimestamp == lastFrameStartTimestamp) return false;
            lastFrameStartTimestamp = frameStartTimestamp;
            if (cpuMs > 0d && cpuMs < 180d)
            {
                recentCpuMs = SmoothTiming(recentCpuMs, (float)cpuMs);
                lastCpuTimingFrame = Time.frameCount;
            }
            if (gpuMs > 0d && gpuMs < 180d)
            {
                recentGpuMs = SmoothTiming(recentGpuMs, (float)gpuMs);
                lastGpuTimingFrame = Time.frameCount;
            }
            return true;
        }

        // Reuse the smoothed active-work samples. BeginBudgetFrame expires
        // stale timers. Missing timers leave the paced-frame trial in charge.
        internal static bool HasCadenceHeadroom(float fastBudgetMs) =>
            recentCpuMs < fastBudgetMs * .90f && recentGpuMs < fastBudgetMs * .90f;

        private static float SmoothTiming(float previous, float observed)
        {
            return previous <= 0f ? observed : previous + (observed - previous) *
                (observed > previous ? 0.36f : 0.18f);
        }

        internal static float EstimateMs(Work work)
        {
            int index = (int)work;
            return System.Math.Max(initialCostMs[index],
                System.Math.Max(typicalCostMs[index] * 1.20f, tailCostMs[index]));
        }

        // Scope one admitted synchronous operation, including early exits
        // after a failed placement. Never hold this timer over a yield.
        internal readonly struct WorkTimer : System.IDisposable
        {
            private readonly Work work;
            private readonly long started;

            internal WorkTimer(Work work)
            {
                this.work = work;
                started = Timestamp();
            }

            public void Dispose() => RecordMeasuredWork(work, started);
        }

        internal static void RecordMeasuredWork(Work work, long startedAt)
        {
            BeginBudgetFrame();
            int index = (int)work;
            currentWorkMask |= 1 << index;
            float ms = ElapsedMs(startedAt);
            // Long outliers remain useful in a hitch trace, even when they
            // are too large to teach the admission cost estimator.
            if (ms > peakWorkMs)
            {
                peakWork = work;
                peakWorkMs = ms;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            // A synchronous import can consume a quarter of a frame without
            // missing a present. Leave one frame for native integration before
            // the next optional job, even when the driver has no timing sample.
            // Only an actual claim can arm this, never a probe or a denied retry.
            if (claimedFrame == timingFrame && PaceOptionalWork &&
                ms >= 0.25f * (1000f * CurrentFrameBudgetSeconds(timingFrame)))
                measuredRecoveryFrame = timingFrame + 1;
#endif
            if (!(ms > 0f) || ms > 250f) return;
            typicalCostMs[index] = SmoothTiming(typicalCostMs[index], ms);
            tailCostMs[index] = System.Math.Max(tailCostMs[index] * 0.90f, ms * 1.10f);
        }

        // The small normal allowance protects work later in Update and rendering.
        // A due visual/native transition can use extra real slack on quiet frames.
        // Neither class spends discretionary CPU on an interaction frame.
        internal static float RemainingWorkMs(bool due)
        {
            if (IsInteractionFrame) return 0f;
            BeginBudgetFrame();
#if UNITY_ANDROID && !UNITY_EDITOR
            float targetMs = CurrentPacedFrameBudgetSeconds() * 1000f;
#else
            const float targetMs = 1000f / 30f;
#endif
            float occupied = System.Math.Max(ElapsedMs(frameStartTicks) + targetMs * RenderReserve,
                System.Math.Max(recentCpuMs, recentGpuMs));
            return System.Math.Max(0f, System.Math.Min(due ? 6f : 2f,
                targetMs - occupied - 2.0f));
        }

        private const float RenderReserve = .24f;

        // A historical CPU/GPU sample may be stale. Time already spent on
        // the main thread this frame is not. Prefer either of the next two
        // eligible frames before forcing a step on a persistently slow phone.
        // Multiple callers, including probes, share a single decision.
        private static bool DeferLateProgress(int frame)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (lastLateProgressFrame == frame) return true;
            if (frame - lastLateProgressFrame > MeasuredWaiterExpiryFrames) lateProgressDeferrals = 0;
            if (lateProgressDeferrals < 2 &&
                ElapsedMs(frameStartTicks) >= CurrentPacedFrameBudgetSeconds() * 1000f * (1f - RenderReserve))
            {
                lastLateProgressFrame = frame;
                lateProgressDeferrals++;
                return true;
            }
#endif
            return false;
        }

        private static void NoteMeasuredBudgetRequest(Work work, bool due)
        {
            // Called before hard fences: a still-retrying request must not
            // look abandoned merely because another import owns that frame.
            int index = (int)work * 2 + (due ? 1 : 0);
            int requested = Time.frameCount + 1;
            if (requested - measuredBudgetRequestFramePlusOne[index] > MeasuredWaiterExpiryFrames)
            {
                measuredBudgetWaitFramePlusOne[index] = 0;
                offeredFramePlusOne[index] = 0;
            }
            measuredBudgetRequestFramePlusOne[index] = requested;
#if UNITY_ANDROID && !UNITY_EDITOR
            // An earlier successful claim can also have started an import.
            // Record contention before checking that fence, without granting
            // permission to bypass it or counting an essential reservation.
            if (timingFrame == Time.frameCount && claimedFrame == timingFrame &&
                currentWorkMask != 0 && (currentWorkMask & (1 << (int)work)) == 0)
                StartMeasuredWait(index, timingFrame);
#endif
        }

        // A later Update can lose the native slot before it ever reaches
        // the cost estimate. Count that wait as well. Otherwise a cheap
        // early streamer can win every quiet frame, even at full frame rate.
        private static void StartMeasuredWait(int index, int frame)
        {
            if (measuredBudgetWaitFramePlusOne[index] == 0)
                measuredBudgetWaitFramePlusOne[index] = frame + 1;
        }

        private static bool IsOldestMeasuredBudgetWaiter(int index, int frame, bool allowUncontested = false)
        {
            int winner = -1, oldest = int.MaxValue;
            int count = measuredBudgetWaitFramePlusOne.Length;
            for (int offset = 0; offset < count; offset++)
            {
                int candidate = (nextMeasuredProgressIndex + offset) % count;
                int since = measuredBudgetWaitFramePlusOne[candidate];
                if (since == 0) continue;
                int requested = measuredBudgetRequestFramePlusOne[candidate];
                if (requested == 0 || frame - (requested - 1) > MeasuredWaiterExpiryFrames)
                {
                    measuredBudgetWaitFramePlusOne[candidate] = 0;
                    measuredBudgetRequestFramePlusOne[candidate] = 0;
                    continue;
                }
                int minimum = (candidate & 1) != 0 ? DueMeasuredProgressFrames : SpeculativeMeasuredProgressFrames;
                if (frame - (since - 1) < minimum) continue;
                // A different job was offered a previous free frame and
                // didn't run. Consider it again when it actually gets here,
                // after all import, input and pressure checks have passed.
                int offer = offeredFramePlusOne[candidate];
                if (candidate != index && offer != 0 && offer != frame + 1) continue;
                // Oldest mature pending work wins; the rotating scan resolves
                // ties without letting stable MonoBehaviour order starve a
                // prefab/index prewarm behind continuously due visual work.
                if (since < oldest) { oldest = since; winner = candidate; }
            }
            if (winner >= 0 && winner != index) offeredFramePlusOne[winner] = frame + 1;
            return winner == index || (allowUncontested && winner < 0);
        }

        private static bool FitsMeasuredBudget(Work work, bool due, bool probeOnly = false)
        {
            NoteMeasuredBudgetRequest(work, due);
            // Tests and pre-PlayerLoop initialization use the existing fences.
            if (timingFrame != Time.frameCount && !IsInteractionFrame) return true;
            // This fallback can relax only the measured-budget estimate.
            // Input and work already performed in this frame remain hard
            // exclusions, including for a request whose wait has matured.
            if (IsInteractionFrame || currentWorkMask != 0) return false;
            float remaining = RemainingWorkMs(due);
            float estimate = EstimateMs(work);
            if (due) estimate = System.Math.Min(6f, estimate);
            int index = (int)work * 2 + (due ? 1 : 0);
            int frame = Time.frameCount;
            bool progressAvailable = lastMeasuredProgressFrame < 0 ||
                frame - lastMeasuredProgressFrame >= MeasuredProgressSpacingFrames;
            if (remaining >= estimate)
            {
                // Offer a mature waiter its turn even when this request fits.
                // During the over-budget cooldown only fitting work can run.
                // A missing caller cannot reserve the next frame as well.
                if (progressAvailable && !IsOldestMeasuredBudgetWaiter(index, frame, allowUncontested: true))
                {
                    StartMeasuredWait(index, frame);
                    return false;
                }
                if (!probeOnly)
                {
                    measuredBudgetWaitFramePlusOne[index] = 0;
                    offeredFramePlusOne[index] = 0;
                }
                return true;
            }
            StartMeasuredWait(index, frame);
            // A real retry through all hard fences restores the caller's
            // eligibility even when this frame is inside the spacing gap.
            offeredFramePlusOne[index] = 0;
            int waited = frame - (measuredBudgetWaitFramePlusOne[index] - 1);
            int waitFrames = due ? DueMeasuredProgressFrames : SpeculativeMeasuredProgressFrames;
            if (waited < waitFrames || !progressAvailable ||
                !IsOldestMeasuredBudgetWaiter(index, frame) || DeferLateProgress(frame))
            {
                if (lastMeasuredDeferralFrame != frame)
                {
                    lastMeasuredDeferralFrame = frame;
                    MeasuredBudgetDeferredFrames++;
                }
                return false;
            }
            // A floor probe can still fail. Retain its turn for revalidation,
            // without spending the shared progress slot until the real build.
            if (probeOnly)
            {
                uncommittedProbeIndex = index;
                return true;
            }
            // All native/import/thermal fences are checked before this call.
            // Admit one existing bounded step, then reserve its shared slot.
            // This is progress under sustained pressure, not free frame time.
            measuredBudgetWaitFramePlusOne[index] = 0;
#if UNITY_ANDROID && !UNITY_EDITOR
            lateProgressDeferrals = 0;
#endif
            nextMeasuredProgressIndex = (index + 1) % measuredBudgetWaitFramePlusOne.Length;
            lastMeasuredProgressFrame = frame;
            currentWorkMask |= 1 << (int)work;
            if (due) MeasuredBudgetDueProgressAdmissions++;
            else MeasuredBudgetSpeculativeProgressAdmissions++;
            return true;
        }

        // Skip optional physics placement probes when admission is already
        // impossible. This does not reserve a slot. A valid floor still
        // needs the normal admission check immediately before integration.
        internal static bool CanProbePlacement(Work work)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            // Reuse admission so a loader, a hot frame or a measured wait
            // cannot make every caller pay for a floor it must discard.
            return !PaceOptionalWork || TryClaimOptionalModelBuild(false, work, due: true, probeOnly: true);
#else
            return true;
#endif
        }

        internal static bool TryClaimMeasuredWork(Work work, bool due = false)
        {
            return TryClaimOptionalModelBuild(false, work, due);
        }

        // Unregistering a parked hierarchy touches PhysX even when the
        // instance is pooled. Acquire the slot before changing ownership.
        // Keep this wait and cost independent of expensive vehicle builds.
        internal static bool TryClaimVehicleRetirement()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return !PaceOptionalWork || TryClaimMeasuredWork(Work.VehicleRetirement, due: true);
#else
            return true;
#endif
        }

        // One controller can finish an admitted transition in LateUpdate.
        // Its own claim remains valid, but essential work/interaction may have
        // arrived since its early Update. Recheck those hard fences without
        // taking a second slot or restarting the measured-budget waiter.
        internal static bool CanContinueMeasuredWork(Work work)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (WorldWorkReserved || IsEssentialJsonParseFrame() || IsEssentialRigFrame() ||
                IsNativeTeardownSettleFrame() || IsAssetCleanupPending() || IsAdditiveSceneBusy())
                return false;
            bool audioBusy = IsEssentialAudioImportBusy();
            bool weaponBusy = IsEssentialWeaponImportBusy();
            bool lootBusy = IsEssentialLootManifestBusy();
            if (audioBusy || weaponBusy || lootBusy) return false;
            if (PaceOptionalWork)
            {
                int frame = Time.frameCount;
                if (IsOptionalImportBusy()) return false;
                return claimedFrame == frame && (currentWorkMask & (1 << (int)work)) != 0;
            }
#endif
            return true;
        }

        // Runtime managers are scene-owned, but a native reclamation request
        // can outlive its scene. Critical admission must observe this process
        // handle as well as its local one. Unlike the optional-work gate, this
        // does not defer critical recovery for completion/aftershock frames.
        internal static bool UnusedAssetCleanupInProgress
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return unusedAssetCleanup != null && !unusedAssetCleanup.isDone;
#else
                return false;
#endif
            }
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private static int claimedFrame = -1;
        // An essential physics/teardown reservation can supersede an earlier
        // optional claim. Keep that distinction after claimedFrame is set.
        private static int nativeReservationFrame = -1;
        // Native model/import admission is spaced during actual OS thermal
        // throttling. The frame gap is bounded; every optional job retries.
        // Gameplay-critical spawn/physics paths never enter this gate.
        private static int lastThermalModelAdmissionFrame = -1;
        private static float observedBudget, observedRefresh;
        private static int missedFrameDebt;
        private static uint recentMisses, recentStalls;
        private static bool RecurringStalls
        {
            get
            {
                // Keep the newest bit of each run. Consecutive late frames
                // from a single load do not count as independent episodes.
                uint runs = recentStalls & ~(recentStalls << 1);
                return (runs & (runs - 1u)) != 0;
            }
        }
        // The runtime's time-based windows see hitches which are farther
        // apart than our 24-frame history. Carry that signal through early
        // work on the next frame only, so a disabled monitor cannot latch it.
        private static int periodicStallsThroughFrame = -1;
        private static int districtHoldThroughFrame = -1;

        // Renew for the rest of this frame and early callbacks next frame.
        // Never latch on a disabled monitor or suppress an actual arrival.
        internal static void HoldDistrictPrefetch() => districtHoldThroughFrame = Time.frameCount + 1;
        internal static bool DistrictPrefetchHeld => Time.frameCount <= districtHoldThroughFrame;

        // RAM and GPU names only predict startup capacity. During sustained
        // misses larger phones share the same slot for optional native work.
        // Keep hardware classification, pool sizes and gameplay unchanged.
        private static bool severeNextFrame, temporaryPacing;
        internal static bool PaceOptionalWork => IsConstrainedDevice() || temporaryPacing;

        internal static void MarkSeverePressure() => severeNextFrame = true;

        // Change modes only at EarlyUpdate. This way input, fixed simulation,
        // streamers and diagnostics always see one policy for the whole frame.
        internal static void BeginOptionalFrame()
        {
            if (!IsConstrainedDevice())
            {
                // Finish a pending request and protect its integration frame
                // even if the monitor recovers or the scene goes away.
                bool pace = severeNextFrame || (temporaryPacing &&
                    (IsOptionalImportBusy() || IsAdditiveSceneBusy()));
                // A district may have started before the first missed frames.
                // Observe those requests once per frame, even on recovery, so
                // we release completed handles without delaying healthy frames.
                if (unpacedSceneOperations.Count != 0)
                {
                    if (RemoveCompletedOperations(unpacedSceneOperations) && (pace || temporaryPacing))
                    {
                        additiveIntegrationFrame = Time.frameCount;
                        pace = true;
                    }
                    if (pace && unpacedSceneOperations.Count != 0)
                        pendingSceneFrame = Time.frameCount;
                }
                // A larger phone can start several parallel imports before
                // pressure is detected. Keep them parallel on healthy frames,
                // but reserve their integration even on the recovery boundary.
                if (parallelImports.Count != 0)
                {
                    if (RemoveCompletedOperations(parallelImports) && (pace || temporaryPacing))
                    {
                        importIntegrationFrame = Time.frameCount;
                        pace = true;
                    }
                    if (pace && parallelImports.Count != 0)
                        pendingModelFrame = Time.frameCount;
                }
                if (!pace && temporaryPacing)
                {
                    ResetMeasuredBudgetProgress();
                    consecutivePhysicsCatchupDeferrals = consecutivePressureDeferrals = 0;
                    consecutiveLongHitchDeferrals = 0;
                    longHitchRecoveryThroughFrame = -1;
                }
                temporaryPacing = pace;
                if (!pace) return;
            }
            severeNextFrame = false;
            BeginBudgetFrame();
            if (additiveIntegrationFrame == Time.frameCount)
                MarkActivity(FrameActivity.SceneIntegration);
        }

        internal static void MarkPeriodicStalls()
        {
            // Keep the first EarlyUpdate covered when a previously unpaced
            // phone has just requested the shared slot for the next frame.
            if (severeNextFrame || PaceOptionalWork) periodicStallsThroughFrame = Time.frameCount + 1;
        }

        // Accumulates three units per missed present. A single hitch cannot
        // suppress the camera prefetch path. On-time frames repay one each.
        internal static bool LimitViewPrefetch => missedFrameDebt >= 16 || RecurringStalls ||
            (periodicStallsThroughFrame >= 0 && Time.frameCount <= periodicStallsThroughFrame);
        private static int lastSpeculativeFrame = -1;
        private static int lastSpeculativeStall = -1, speculativeHoldThroughFrame = -1;
        private static int measuredRecoveryFrame = -1;
        internal static int ThermalSpacingDeferredAttempts { get; private set; }
        // One frame of native retirement after a streamed hierarchy is destroyed.
        private static int nativeTeardownSettleFrame = -1;
        private static bool devicePolicyReady, constrainedDevice;
        private static int importIntegrationFrame = -1;
        private static int pressureDecisionFrame = -1, consecutivePressureDeferrals;
        private static bool pressureBlockedThisFrame;
        // 3+ FixedUpdate ticks before one render indicate a physics catch-up
        // burst. Reserve optional work for at most two such frames in a row
        // so persistent slow physics never starves nearby authored assets.
        private const int PhysicsCatchupStepThreshold = 3;
        private const int MaximumPhysicsCatchupDeferrals = 2;
        private static int lastPhysicsCatchupFrame = -1;
        private static int consecutivePhysicsCatchupDeferrals;
        // Even the third frame that admits a waiting district can have
        // multiple physics steps. Keep the observation separate from admission.
        private static int physicsBurstFrame = -1;
        internal static bool SeverePhysicsCatchup =>
            physicsBurstFrame == Time.frameCount && DistrictPrefetchHeld;
        internal static int PhysicsCatchupDeferredFrames { get; private set; }
        // Optional native imports also contend with 30 FPS frame pacing:
        // a 34-50 ms frame has already missed the 30 FPS budget, even before
        // reaching the old 50 ms severe-stall threshold. Defer one attempt
        // at moderate pressure and at most two at severe pressure. Always
        // admit a later attempt so nearby original-detail models are not lost.
        private const float FallbackFrameBudgetSeconds = 1f / 30f;
        private const int FrameBudgetRefreshFrames = 120;
        private static float effectiveFrameBudgetSeconds = FallbackFrameBudgetSeconds;
        internal static float FastCadenceBudgetMs { get; private set; }
        internal static float RefreshSeconds { get; private set; }
        private static int nextFrameBudgetRefresh = -1;
        private static int cachedTargetFrameRate = int.MinValue;
        private const int ModeratePressureDeferralFrames = 1;
        private const int MaximumPressureDeferralFrames = 2;
        // A multi-hundred-millisecond stall (often Android app resume or
        // native upload) needs a few clean render frames before optional
        // hierarchy construction resumes. Essential gameplay is never gated.
        private const float LongHitchThresholdSeconds = 0.25f;
        private const int LongHitchRecoveryFrames = 3;
        // Repeated 250ms hitches must not permanently suppress original-detail
        // vehicles, houses and loot. After six deferred rendered frames, allow
        // one optional job even if frame pacing has not yet recovered.
        private const int MaximumLongHitchConsecutiveDeferrals = 6;
        private static int longHitchRecoveryThroughFrame = -1;
        private static int consecutiveLongHitchDeferrals;
        internal static int ImportSettleDeferredAttempts { get; private set; }
        internal static int PressureDeferredFrames { get; private set; }
        // Essential player rig construction is one high-cost main-thread
        // operation (Instantiate + PlayableGraph + validation BakeMesh).
        // Reserve its NEXT frame before yielding; optional models/materials
        // must not begin another import or hierarchy build on that frame.
        private static int essentialRigFrame = -1;
        // A second next-frame reservation must not erase a fence that is due
        // on the CURRENT frame. Two slots cover consecutive reservations with
        // no collections, frame-loop work, or permanent optional starvation.
        private static int previousEssentialRigFrame = -1;
        // The high-detail cargo plane has its own unavoidable native
        // Instantiate + material/renderer setup. A separate reservation
        // preserves a simultaneous character-rig fence rather than replacing it.
        private static int essentialAircraftFrame = -1;
        private static int previousEssentialAircraftFrame = -1;
        internal static int RigReservedDeferredAttempts { get; private set; }
        // One shared native import slot across optional model prewarmers.
        // Completed requests release the slot even when a coroutine stops.
        private static ResourceRequest optionalLoadInFlight;
        private static readonly System.Collections.Generic.List<AsyncOperation> parallelImports =
            new System.Collections.Generic.List<AsyncOperation>(4);
        // Cache only a refusal. A pending operation already excludes this
        // entire frame, even if it finishes between two Update callbacks.
        // Fresh requests and subsystem registration invalidate their stamp.
        private static int pendingModelFrame = -1, pendingSceneFrame = -1;
        private static int pendingAudioFrame = -1, pendingWeaponFrame = -1, pendingLootFrame = -1;
        // Essential audio loads are direct and cannot wait for cosmetics.
        // One base sound request at a time, shared with optional native work.
        private static ResourceRequest essentialAudioLoadInFlight;
        private static int essentialAudioCompletionFrame = -1;
        internal static int EssentialAudioDeferredAttempts { get; private set; }
        // Weapon catalog definitions and 3D gun models load directly because
        // gameplay must not wait for decorative vehicles/loot imports.
        private static ResourceRequest essentialWeaponLoadInFlight;
        private static int essentialWeaponCompletionFrame = -1;
        internal static int EssentialWeaponDeferredAttempts { get; private set; }
        // The authored loot manifest is a direct, gameplay-critical async
        // import; its native completion must not collide with optional art.
        private static ResourceRequest essentialLootLoadInFlight;
        private static int essentialLootCompletionFrame = -1;
        internal static int EssentialLootDeferredAttempts { get; private set; }
        // A yield-before-JSON-decode schedules essential CPU work on the NEXT
        // render frame. Reserve through that frame rather than only its start.
        // Consecutive reservations must never overwrite an already-due frame.
        private static int essentialJsonParseReservedThroughFrame = -1;
        internal static int EssentialJsonParseDeferredAttempts { get; private set; }
        // Additive scene activation may consume native main-thread time after
        // asynchronous IO. Never pause allowSceneActivation (Unity's queue).
        // This persistent list allocates once and preserves overlapping streamers.
        private static readonly System.Collections.Generic.List<AsyncOperation> additiveSceneOperations =
            new System.Collections.Generic.List<AsyncOperation>(2);
        // Requests started on a healthy phone only gate optional work during
        // pressure. Requests started under pacing keep their full IO fence.
        private static readonly System.Collections.Generic.List<AsyncOperation> unpacedSceneOperations =
            new System.Collections.Generic.List<AsyncOperation>(2);
        private static int additiveIntegrationFrame = -1;
        internal static int AdditiveSceneDeferredAttempts { get; private set; }
        // Successful owned-scene retirements leave regular assets eligible for
        // later reclamation. Keep this signal in the frame gate so the additive
        // streamer does not depend on the higher-level runtime manager.
        private static int retiredAdditiveScenes;
        private static float lastAdditiveSceneRetirementAt = -1f;
        // Unity's critical-memory asset cleanup can run for many rendered
        // frames. Starting optional imports/hierarchies while it is still
        // unloading competes for native memory and the same main-thread time.
        // The cleanup itself is never blocked; essential scene/gameplay work
        // never enters this optional admission gate.
        private static AsyncOperation unusedAssetCleanup;
        // Only optional callers share this observation. Critical recovery
        // checks the live handle even if it finishes later in the same frame.
        private static int pendingCleanupFrame = -1;
        // Android can signal critical memory between unrelated script Update calls.
        // Reserve the notification frame and the next one even before this
        // component starts Unity's nonblocking unused-asset reclamation.
        private static int lowMemoryNotificationFrame = -1;
        // Fence the native asset cleanup completion frame before optional integration.
        private static int cleanupCompletionFrame = -1;
        // Monotonic attempted-admission counters. Reading these ints only
        // during existing 15-second diagnostics does not allocate, poll native
        // hierarchies, or add logging to the model-streaming hot path.
        internal static int CleanupDeferredAttempts { get; private set; }
        internal static int SameFrameDeferredAttempts { get; private set; }
        internal static int ImportDeferredAttempts { get; private set; }

        internal static void DeferOptionalWorkDuringAssetCleanup(AsyncOperation cleanup)
        {
            if (cleanup == null) return;
            MarkActivity(FrameActivity.AssetCleanup);
            // Unity can finish UnloadUnusedAssets synchronously on the frame
            // that starts it. That frame still belongs to native cleanup and
            // must not accept an optional FBX/material import or hierarchy.
            if (cleanup.isDone)
            {
                unusedAssetCleanup = null;
                cleanupCompletionFrame = Time.frameCount;
                return;
            }
            unusedAssetCleanup = cleanup;
            pendingCleanupFrame = Time.frameCount; // Registration already observed pending.
        }

        internal static void ReserveLowMemoryNotificationFrame()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            lowMemoryNotificationFrame = Time.frameCount;
#endif
        }

        private static bool IsAssetCleanupPending()
        {
            // Most frames have no cleanup work. Avoid a native clock read
            // on every placement, import, scene and diagnostics request.
            if (unusedAssetCleanup == null && lowMemoryNotificationFrame < 0 &&
                cleanupCompletionFrame < 0) return false;
            int frame = Time.frameCount;
            // Notification callbacks may precede this runtime's Update. Hold
            // optional loads/instantiation for two render frames, with no wait
            // or change to essential gameplay and no permanent throttling.
            if (frame == lowMemoryNotificationFrame ||
                (lowMemoryNotificationFrame >= 0 &&
                 frame == lowMemoryNotificationFrame + 1))
                return true;
            if (lowMemoryNotificationFrame >= 0) lowMemoryNotificationFrame = -1;
            if (unusedAssetCleanup != null)
            {
                if (pendingCleanupFrame == frame) return true;
                pendingCleanupFrame = frame;
                if (!unusedAssetCleanup.isDone) return true;
                // The native completion frame may already be saturated.
                unusedAssetCleanup = null;
                cleanupCompletionFrame = frame;
            }
            if (cleanupCompletionFrame == frame) return true;
            // Native texture/mesh resource retirement can spill into the next
            // rendered frame after Unity reports the cleanup as complete.
            // On constrained Android only, avoid combining that aftershock
            // with another optional import or hierarchy build. Essential
            // gameplay and the original assets remain untouched.
            if (cleanupCompletionFrame >= 0 && frame == cleanupCompletionFrame + 1 &&
                IsConstrainedDevice())
                return true;
            cleanupCompletionFrame = -1;
            return false;
        }

        // Fence the real async scene-operation window and observed completion
        // frame against unrelated optional model construction and diagnostics.
        // No per-frame allocation, scene activation hold, or extra gameplay IO.
        private static bool IsAdditiveSceneBusy()
        {
            int frame = Time.frameCount;
            if (pendingSceneFrame == frame) return true;
            if (additiveSceneOperations.Count == 0) return additiveIntegrationFrame == frame;
            if (RemoveCompletedOperations(additiveSceneOperations))
            {
                additiveIntegrationFrame = Time.frameCount;
                MarkActivity(FrameActivity.SceneIntegration);
            }
            if (additiveSceneOperations.Count != 0) pendingSceneFrame = frame;
            return pendingSceneFrame == frame || additiveIntegrationFrame == frame;
        }

        private static bool RemoveCompletedOperations(System.Collections.Generic.List<AsyncOperation> operations)
        {
            int before = operations.Count;
            for (int i = before - 1; i >= 0; i--)
            {
                AsyncOperation op = operations[i];
                if (op == null || op.isDone) operations.RemoveAt(i);
            }
            return before != operations.Count;
        }

        private static bool IsOptionalImportBusy()
        {
            int frame = Time.frameCount;
            if (optionalLoadInFlight != null && pendingModelFrame != frame)
            {
                if (!optionalLoadInFlight.isDone) pendingModelFrame = frame;
                else
                {
                    optionalLoadInFlight = null;
                    // Keep native integration free of another hierarchy/import.
                    importIntegrationFrame = frame;
                }
            }
            if (optionalLoadInFlight != null || pendingModelFrame == frame)
            {
                ImportDeferredAttempts++;
                return true;
            }
            if (importIntegrationFrame != frame) return false;
            ImportSettleDeferredAttempts++;
            return true;
        }

        // A high-memory device may enter temporary pacing during startup.
        // Essential requests start immediately and can overlap each other.
        // Reuse the parallel import observations, including a late request
        // after EarlyUpdate but before an optional controller continues.
        private static bool TrackParallelEssentialImport(ResourceRequest request)
        {
            if (IsConstrainedDevice()) return false;
            parallelImports.Add(request);
            if (temporaryPacing) pendingModelFrame = Time.frameCount;
            return true;
        }

        // Audio retains its direct native load path. Optional model builders
        // respect the ongoing essential sound import and its observed native
        // completion frame, without lowering image or audio quality.
        internal static void TrackEssentialAudioLoad(ResourceRequest request)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (request == null || TrackParallelEssentialImport(request)) return;
            essentialAudioLoadInFlight = request;
            pendingAudioFrame = -1;
            claimedFrame = Time.frameCount;
#endif
        }

        private static bool IsEssentialAudioImportBusy()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!IsConstrainedDevice()) return false;
            int frame = Time.frameCount;
            if (essentialAudioLoadInFlight != null && pendingAudioFrame != frame)
            {
                if (!essentialAudioLoadInFlight.isDone) pendingAudioFrame = frame;
                else
                {
                    essentialAudioLoadInFlight = null;
                    essentialAudioCompletionFrame = Time.frameCount;
                }
            }
            if (essentialAudioLoadInFlight != null || essentialAudioCompletionFrame == frame)
            {
                EssentialAudioDeferredAttempts++;
                return true;
            }
#endif
            return false;
        }

        // The match's sequential essential gun requests remain direct; only
        // optional cosmetic work waits while their native data is integrating.
        // Audio and weapon requests have independent fences when concurrent.
        internal static void TrackEssentialWeaponLoad(ResourceRequest request)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (request == null || TrackParallelEssentialImport(request)) return;
            essentialWeaponLoadInFlight = request;
            pendingWeaponFrame = -1;
            claimedFrame = Time.frameCount;
#endif
        }

        private static bool IsEssentialWeaponImportBusy()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!IsConstrainedDevice()) return false;
            int frame = Time.frameCount;
            if (essentialWeaponLoadInFlight != null && pendingWeaponFrame != frame)
            {
                if (!essentialWeaponLoadInFlight.isDone) pendingWeaponFrame = frame;
                else
                {
                    essentialWeaponLoadInFlight = null;
                    essentialWeaponCompletionFrame = Time.frameCount;
                }
            }
            if (essentialWeaponLoadInFlight != null || essentialWeaponCompletionFrame == frame)
            {
                EssentialWeaponDeferredAttempts++;
                return true;
            }
#endif
            return false;
        }

        // A loot import is direct: never allow cosmetic IO/admission to
        // postpone the essential world/medical spawn manifest.
        internal static void TrackEssentialLootManifestLoad(ResourceRequest request)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (request == null || TrackParallelEssentialImport(request)) return;
            essentialLootLoadInFlight = request;
            pendingLootFrame = -1;
            claimedFrame = Time.frameCount;
#endif
        }

        private static bool IsEssentialLootManifestBusy()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!IsConstrainedDevice()) return false;
            int frame = Time.frameCount;
            if (essentialLootLoadInFlight != null && pendingLootFrame != frame)
            {
                if (!essentialLootLoadInFlight.isDone) pendingLootFrame = frame;
                else
                {
                    essentialLootLoadInFlight = null;
                    essentialLootCompletionFrame = Time.frameCount;
                }
            }
            if (essentialLootLoadInFlight != null || essentialLootCompletionFrame == frame)
            {
                EssentialLootDeferredAttempts++;
                return true;
            }
#endif
            return false;
        }

        // Called before the existing yield between native JSON import and
        // managed decode, so essential parsers retain full speed while
        // optional 3D model imports and snapshots avoid that parse frame.
        internal static bool ReserveNextFrameForEssentialJsonParse()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (IsConstrainedDevice())
            {
                essentialJsonParseReservedThroughFrame =
                    System.Math.Max(essentialJsonParseReservedThroughFrame,
                        Time.frameCount + 1);
                return true;
            }
#endif
            return false;
        }

        private static bool IsEssentialJsonParseFrame()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (IsConstrainedDevice() &&
                Time.frameCount <= essentialJsonParseReservedThroughFrame)
            {
                EssentialJsonParseDeferredAttempts++;
                return true;
            }
#endif
            return false;
        }

        // Unity's Android frame pacing uses integer divisors of display refresh.
        // A 60-FPS request on 90 Hz is effectively 45 FPS, not 60 FPS.
        // Sample display timing only every 120 frames or on a target-FPS change;
        // do not query Screen.currentResolution for every streaming request.
        private static float CurrentFrameBudgetSeconds(int frame)
        {
            int requestedFps = Application.targetFrameRate;
            if (requestedFps == cachedTargetFrameRate &&
                frame < nextFrameBudgetRefresh)
                return effectiveFrameBudgetSeconds;

            cachedTargetFrameRate = requestedFps;
            nextFrameBudgetRefresh = frame + FrameBudgetRefreshFrames;
            if (requestedFps <= 0) requestedFps = 30;
            double refreshHz = Screen.currentResolution.refreshRateRatio.value;
            // A 30 FPS interval spans two, three or four presents on common
            // panels. Share the same display read with the stall detector.
            RefreshSeconds = refreshHz >= 1d && refreshHz <= 1000d ? (float)(1d / refreshHz) : 0f;
            effectiveFrameBudgetSeconds = FrameBudgetAt(refreshHz, requestedFps);
            // Price the proposed 60 FPS request against this same display
            // sample. At 90 Hz we have 22.2 ms, at 60 Hz only 16.7 ms.
            FastCadenceBudgetMs = 1000f * (requestedFps == 60
                ? effectiveFrameBudgetSeconds : FrameBudgetAt(refreshHz, 60));
            return effectiveFrameBudgetSeconds;
        }

        private static float FrameBudgetAt(double refreshHz, int requestedFps)
        {
            double effectiveFps = requestedFps;
            if (refreshHz >= 1d &&
                !double.IsNaN(refreshHz) && !double.IsInfinity(refreshHz))
            {
                double divisor = System.Math.Max(1d,
                    System.Math.Ceiling(refreshHz / requestedFps));
                // Match the runtime quality governor: reject tiny display
                // clock rounding errors from exact requested-FPS divisors.
                // For example, 90.0001 / 30 must use three display refreshes,
                // not four; preserve 59.94-Hz and genuine 90/60 -> 45 FPS.
                double nearestDivisor = System.Math.Round(refreshHz / requestedFps);
                if (nearestDivisor >= 1d &&
                    System.Math.Abs(refreshHz - nearestDivisor * requestedFps) <= 0.05d)
                    divisor = nearestDivisor;
                effectiveFps = refreshHz / divisor;
            }
            return 1f / (float)System.Math.Max(1d, effectiveFps);
        }

        // Share the display-paced Android budget with vehicle spawn admission.
        // A fixed 45 FPS threshold would treat a healthy 30 FPS device as
        // perpetually overloaded, or mistake normal 90 Hz/45 FPS pacing for a
        // hitch. Reuse the cached, nonalloc 120-frame refresh policy.
        internal static float CurrentPacedFrameBudgetSeconds()
        {
            return CurrentFrameBudgetSeconds(Time.frameCount);
        }

        private static bool ShouldDeferForFramePressure(int frame)
        {
            // All optional streamers in the same frame share one decision.
            // Adapt the pressure thresholds to 30/45/60 FPS without changing
            // the authored model, tree, terrain, texture or visibility settings.
            if (pressureDecisionFrame == frame) return pressureBlockedThisFrame;
            pressureDecisionFrame = frame;
            float frameSeconds = Time.unscaledDeltaTime;
            // Do not start cosmetic native integrations immediately after a
            // resume/long hitch. This is a bounded admission delay, not a
            // reduction in map detail, car counts or draw distances.
            if (frameSeconds >= LongHitchThresholdSeconds)
                longHitchRecoveryThroughFrame = frame + LongHitchRecoveryFrames;
            if (frame <= longHitchRecoveryThroughFrame)
            {
                if (consecutiveLongHitchDeferrals < MaximumLongHitchConsecutiveDeferrals)
                {
                    consecutiveLongHitchDeferrals++;
                    pressureBlockedThisFrame = true;
                    consecutivePressureDeferrals = 0;
                    PressureDeferredFrames++;
                    return true;
                }
                // The prior logic extended this cooldown indefinitely when
                // every frame was >=250ms. This single bounded admission is
                // exempt from the ordinary severe-pressure check below; other
                // native import/cleanup/physics fences still take precedence.
                consecutiveLongHitchDeferrals = 0;
                longHitchRecoveryThroughFrame = -1;
                consecutivePressureDeferrals = 0;
                pressureBlockedThisFrame = false;
                return false;
            }
            consecutiveLongHitchDeferrals = 0;
            float budget = CurrentFrameBudgetSeconds(frame);
            // Allow 8% pacing jitter, but protect the next frame when work has
            // already missed the real hardware-specific presentation budget.
            int maxDeferrals = frameSeconds > budget * 1.5f
                ? MaximumPressureDeferralFrames
                : frameSeconds > budget * 1.08f
                    ? ModeratePressureDeferralFrames : 0;
            pressureBlockedThisFrame = maxDeferrals > 0 &&
                consecutivePressureDeferrals < maxDeferrals;
            if (pressureBlockedThisFrame)
            {
                consecutivePressureDeferrals++;
                PressureDeferredFrames++;
            }
            // Input can own every release, even when alternating between
            // moderate and severe pressure. Keep the wait already served
            // until an unprotected frame or recovery. A switch to severe
            // pressure still requires its full two deferred frames.
            else if (maxDeferrals == 0 || frame > protectedThroughFrame)
                consecutivePressureDeferrals = 0;
            return pressureBlockedThisFrame;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            claimedFrame = -1;
            nativeReservationFrame = -1;
            frameStartTicks = 0;
            timingFrame = protectedThroughFrame = -1;
            turnStart = lastTurn = turnProgressFrame = lastInteractionBlock = lastPressureBlock = -1;
            pressureBlockCount = 0;
            protectedActivity = activity = priorActivity = FrameActivity.None;
            currentWorkMask = priorWorkMask = 0;
            peakWork = PreviousPeakWork = default;
            peakWorkMs = PreviousPeakWorkMs = 0f;
            recentCpuMs = recentGpuMs = 0f;
            lastCpuTimingFrame = lastGpuTimingFrame = 0;
            lastFrameStartTimestamp = 0;
            System.Array.Clear(typicalCostMs, 0, typicalCostMs.Length);
            System.Array.Clear(tailCostMs, 0, tailCostMs.Length);
            ResetMeasuredBudgetProgress();
            MeasuredBudgetDeferredFrames = MeasuredBudgetDueProgressAdmissions =
                MeasuredBudgetSpeculativeProgressAdmissions = 0;
            lastThermalModelAdmissionFrame = -1;
            ThermalSpacingDeferredAttempts = 0;
            lastSpeculativeFrame = -1;
            nativeTeardownSettleFrame = -1;
            devicePolicyReady = constrainedDevice = temporaryPacing = false;
            importIntegrationFrame = pressureDecisionFrame = -1;
            pendingModelFrame = pendingSceneFrame = -1;
            pendingAudioFrame = pendingWeaponFrame = pendingLootFrame = -1;
            consecutivePressureDeferrals = 0;
            pressureBlockedThisFrame = false;
            lastPhysicsCatchupFrame = -1;
            physicsBurstFrame = -1;
            consecutivePhysicsCatchupDeferrals = 0;
            PhysicsCatchupDeferredFrames = 0;
            longHitchRecoveryThroughFrame = -1;
            consecutiveLongHitchDeferrals = 0;
            effectiveFrameBudgetSeconds = FallbackFrameBudgetSeconds;
            RefreshSeconds = 0f;
            nextFrameBudgetRefresh = -1;
            cachedTargetFrameRate = int.MinValue;
            ImportSettleDeferredAttempts = PressureDeferredFrames = 0;
            essentialRigFrame = previousEssentialRigFrame = -1;
            essentialAircraftFrame = previousEssentialAircraftFrame = -1;
            RigReservedDeferredAttempts = 0;
            optionalLoadInFlight = null;
            essentialAudioLoadInFlight = null;
            essentialAudioCompletionFrame = -1;
            EssentialAudioDeferredAttempts = 0;
            essentialWeaponLoadInFlight = null;
            essentialWeaponCompletionFrame = -1;
            EssentialWeaponDeferredAttempts = 0;
            essentialLootLoadInFlight = null;
            essentialLootCompletionFrame = -1;
            EssentialLootDeferredAttempts = 0;
            essentialJsonParseReservedThroughFrame = -1;
            EssentialJsonParseDeferredAttempts = 0;
            additiveSceneOperations.Clear();
            unpacedSceneOperations.Clear();
            parallelImports.Clear();
            additiveIntegrationFrame = -1;
            AdditiveSceneDeferredAttempts = 0;
            retiredAdditiveScenes = 0;
            lastAdditiveSceneRetirementAt = -1f;
            unusedAssetCleanup = null;
            lowMemoryNotificationFrame = -1;
            pendingCleanupFrame = -1;
            cleanupCompletionFrame = -1;
            CleanupDeferredAttempts = SameFrameDeferredAttempts = ImportDeferredAttempts = 0;
        }
#else
        internal static bool PaceOptionalWork => false;
        internal static bool SeverePhysicsCatchup => false;
#endif

        // Called when an authored additive scene starts loading or unloading.
        // Essential player/world work remains unblocked.
        internal static void TrackAdditiveSceneOperation(AsyncOperation operation)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (operation == null) return;
            if (!PaceOptionalWork)
            {
                unpacedSceneOperations.Add(operation);
                return;
            }
            additiveSceneOperations.Add(operation);
            pendingSceneFrame = -1;
            claimedFrame = Time.frameCount;
#endif
        }

        internal static void NotifyAdditiveSceneRetired()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (retiredAdditiveScenes < 32) retiredAdditiveScenes++;
            lastAdditiveSceneRetirementAt = Time.unscaledTime;
#endif
        }

        internal static int RetiredAdditiveSceneCount
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return retiredAdditiveScenes;
#else
                return 0;
#endif
            }
        }

        internal static float LastAdditiveSceneRetirementAt
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return lastAdditiveSceneRetirementAt;
#else
                return -1f;
#endif
            }
        }

        internal static void ClearRetiredAdditiveSceneSignals()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            retiredAdditiveScenes = 0;
            lastAdditiveSceneRetirementAt = -1f;
#endif
        }

        /// <summary>
        /// The authored collision grid is essential world physics, not an
        /// optional visual import. A grid/toggle batch can consume costly native
        /// CPU work even when its own item/time budget is respected. Reserve
        /// that rendered frame against additional optional model construction,
        /// imports and diagnostics; preserve exact colliders and every visual.
        /// </summary>
        // Called once from AarisMobileRuntime's early (-300) Update, after
        // Unity has run this rendered frame's physics catch-up FixedUpdates.
        // Avoid coincident optional imports, new model hierarchies and expensive
        // diagnostic snapshots on two busy frames; allow the third so visual
        // streaming continues under sustained load. No physics ticks are skipped.
        internal static void ReservePhysicsCatchupFrame(int fixedSteps)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!PaceOptionalWork) return;
            int frame = Time.frameCount;
            if (lastPhysicsCatchupFrame == frame) return;
            lastPhysicsCatchupFrame = frame;
            if (fixedSteps < PhysicsCatchupStepThreshold)
            {
                consecutivePhysicsCatchupDeferrals = 0;
                return;
            }
            // Attribute all bursts, including those that overlap streaming.
            MarkActivity(FrameActivity.Physics);
            physicsBurstFrame = frame;
            if (consecutivePhysicsCatchupDeferrals >= MaximumPhysicsCatchupDeferrals)
            {
                consecutivePhysicsCatchupDeferrals = 0;
                return;
            }
            consecutivePhysicsCatchupDeferrals++;
            PhysicsCatchupDeferredFrames++;
            nativeReservationFrame = frame;
            claimedFrame = frame;
#endif
        }

        // Coroutines can resume after Update. A reservation here cannot undo
        // work already admitted earlier in the frame. Size any late slice
        // against the actual load without spending another admission.
        internal static bool LateFrameBusy
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                if (!PaceOptionalWork) return false;
                int frame = Time.frameCount;
                return claimedFrame == frame || nativeReservationFrame == frame || measuredRecoveryFrame == frame ||
                    physicsBurstFrame == frame || IsInteractionFrame ||
                    IsNativeTeardownSettleFrame() || IsAssetCleanupPending() ||
                    IsAdditiveSceneBusy() || IsOptionalImportBusy() ||
                    (timingFrame == frame && (currentWorkMask != 0 || RemainingWorkMs(true) < 1f));
#else
                return false;
#endif
            }
        }

        internal static void ReservePhysicsStreamingFrame()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            nativeReservationFrame = Time.frameCount;
            if (PaceOptionalWork)
                claimedFrame = Time.frameCount;
#endif
        }

        /// <summary>Fence optional native imports on the Destroy frame and its
        /// next render frame. Existing visuals and essential gameplay stay live.</summary>
        internal static void ReserveNativeTeardownFrame()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            nativeReservationFrame = Time.frameCount;
            if (!PaceOptionalWork) return;
            claimedFrame = Time.frameCount;
            nativeTeardownSettleFrame = Time.frameCount + 1;
#endif
        }

        private static bool IsNativeTeardownSettleFrame()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return Time.frameCount == nativeTeardownSettleFrame;
#else
            return false;
#endif
        }

        internal static bool IsConstrainedDevice()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!devicePolicyReady)
            {
                int ramMb = SystemInfo.systemMemorySize;
                // More RAM does not make an Adreno 610 or Mali-G52 faster.
                // Reuse the exact driver-aware policy and cache it once,
                // avoiding native device queries/string work in hot paths.
                constrainedDevice = (ramMb > 0 && ramMb <= 4608) ||
                    AarisMobileRuntime.UseConstrainedGpuStreamingBudget();
                devicePolicyReady = true;
            }
            return constrainedDevice;
#else
            return false;
#endif
        }

        // Called by the essential player visual AFTER animation imports,
        // immediately before its final one-frame yield. Fast devices retain
        // their current full-speed behavior.
        internal static bool ReserveNextFrameForEssentialRig()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (IsConstrainedDevice())
            {
                int nextFrame = Time.frameCount + 1;
                if (essentialRigFrame != nextFrame)
                {
                    previousEssentialRigFrame = essentialRigFrame;
                    essentialRigFrame = nextFrame;
                }
                return true;
            }
#endif
            return false;
        }

        // Called before the existing aircraft integration yield, so optional
        // streamers can check the reservation during the NEXT render frame.
        // Does not delay flight, airplane input or the essential model load.
        internal static bool ReserveNextFrameForEssentialAircraft()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (IsConstrainedDevice())
            {
                int nextFrame = Time.frameCount + 1;
                if (essentialAircraftFrame != nextFrame)
                {
                    previousEssentialAircraftFrame = essentialAircraftFrame;
                    essentialAircraftFrame = nextFrame;
                }
                return true;
            }
#endif
            return false;
        }

        private static bool IsEssentialRigFrame()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return Time.frameCount == essentialRigFrame ||
                   Time.frameCount == previousEssentialRigFrame ||
                   Time.frameCount == essentialAircraftFrame ||
                   Time.frameCount == previousEssentialAircraftFrame;
#else
            return false;
#endif
        }

        /// <summary>
        /// A nonessential profiler/JSON snapshot must compete with the same
        /// native-main-thread slot as optional FBX integration. Called only
        /// when a report is actually due, not on every rendered frame.
        /// This does not defer memory cleanup, gameplay or Android visuals.
        /// </summary>
        internal static bool TryClaimNonessentialDiagnosticFrame()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            NoteMeasuredBudgetRequest(Work.General, false);
            if (IsEssentialRigFrame() || IsAssetCleanupPending()) return false;
            if (IsEssentialJsonParseFrame()) return false;
            if (IsNativeTeardownSettleFrame()) return false;
            if (IsAdditiveSceneBusy()) return false;
            // Observe both completion states even if the other is still busy.
            // Short-circuiting here can defer a completed request a second time.
            bool essentialAudioBusy = IsEssentialAudioImportBusy();
            bool essentialWeaponBusy = IsEssentialWeaponImportBusy();
            bool essentialLootBusy = IsEssentialLootManifestBusy();
            if (essentialAudioBusy || essentialWeaponBusy || essentialLootBusy) return false;
            if (!PaceOptionalWork) return true;
            int frame = Time.frameCount;
            // An admitted hierarchy/import or an observed native completion
            // owns this frame. Conversely, a diagnostic claim reserves it
            // against any streamer that runs later in the Unity Update order.
            if (claimedFrame == frame || importIntegrationFrame == frame)
                return false;
            // A pending ResourceRequest can still consume background I/O and
            // native main-thread integration. A nonessential JSON/profiler
            // snapshot must wait for both the import and its completion frame.
            // Reuse the same fence as optional builds (no new hot-path poll).
            if (IsOptionalImportBusy()) return false;
            // Use the existing bounded 2-frame pressure recovery. A long
            // sequence of slow frames must not suppress telemetry forever.
            if (ShouldDeferForFramePressure(frame) || measuredRecoveryFrame == frame ||
                !FitsMeasuredBudget(Work.General, false)) return false;
            claimedFrame = frame;
#endif
            return true;
        }

        // Proactive unused-asset reclamation is nonessential native work.
        // Admit it through the same one-work-per-frame fences as diagnostics so
        // it cannot begin beside additive scene integration, essential imports,
        // physics catch-up, teardown settling, or another optional hierarchy.
        internal static bool TryClaimUnusedAssetCleanupFrame()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            // Only proactive reclamation comes here. Keep it off the aim
            // frame and the first frame presenting the new direction.
            if (ViewChanging) return false;
            return TryClaimNonessentialDiagnosticFrame();
#else
            return true;
#endif
        }

        internal static bool TryClaimOptionalModelBuild()
        {
            return TryClaimOptionalModelBuild(false);
        }

        // Only an independently authored scene whose original position is
        // inside the player's actual load margin may bypass thermal *spacing*.
        // Essential import fences and the one-native-work-per-frame gate
        // remain identical; predicted-only cells must use normal admission.
        internal static bool TryClaimUrgentSceneLoad()
        {
            return TryClaimOptionalModelBuild(true, Work.SceneLoad);
        }

        // Distance-based retirement frees residency. Give it the same native
        // fences and thermal-spacing exemption as a required scene load.
        internal static bool TryClaimSceneRetirement()
        {
            return TryClaimOptionalModelBuild(true, Work.SceneUnload);
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        // At three or more fixed steps per render, two physics deferrals
        // can stack on each pressure deferral. Count the same rendered frame
        // once toward both waits. A reserved frame can never spend a release.
        private static void ObserveRequiredSceneWait(int frame)
        {
            if (lastPhysicsCatchupFrame != frame || consecutivePhysicsCatchupDeferrals == 0 ||
                pressureDecisionFrame == frame) return;
            bool hitch = Time.unscaledDeltaTime >= LongHitchThresholdSeconds ||
                frame <= longHitchRecoveryThroughFrame;
            if (hitch ? consecutiveLongHitchDeferrals < MaximumLongHitchConsecutiveDeferrals :
                consecutivePressureDeferrals < MaximumPressureDeferralFrames)
                ShouldDeferForFramePressure(frame);
        }
#endif

        private static bool TryClaimOptionalModelBuild(bool urgentScene, Work work = Work.General,
            bool due = false, bool probeOnly = false)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (Time.frameCount == turnProgressFrame && !urgentScene && !due) return false;
            // Slow turns leave room for required work. Overdue detail roots
            // can otherwise toggle on *every* frame, including on a reversal
            // from retirement to activation. Share the gap across both paths.
            const int visualChanges = (1 << (int)Work.VisualIn) | (1 << (int)Work.VisualOut);
            if ((work == Work.VisualIn || work == Work.VisualOut) &&
                (priorWorkMask & visualChanges) != 0 && CameraTurning) return false;
            NoteMeasuredBudgetRequest(work, urgentScene || due);
            if (IsEssentialJsonParseFrame()) return false;
            if (IsEssentialRigFrame())
            {
                // Essential player/aircraft frames have priority over optional
                // houses, model imports and Foley. The counter counts both.
                RigReservedDeferredAttempts++;
                return false;
            }
            // Native retirement may still be consuming GPU/physics memory.
            if (IsNativeTeardownSettleFrame()) return false;
            // Even a larger phone can report critical memory: keep all optional
            // native hierarchy construction off the unused-asset cleanup pass.
            if (IsAssetCleanupPending())
            {
                CleanupDeferredAttempts++;
                return false;
            }
            if (IsAdditiveSceneBusy())
            {
                AdditiveSceneDeferredAttempts++;
                return false;
            }
            // Observe both completion states even if the other is still busy.
            // Short-circuiting here can defer a completed request a second time.
            bool essentialAudioBusy = IsEssentialAudioImportBusy();
            bool essentialWeaponBusy = IsEssentialWeaponImportBusy();
            bool essentialLootBusy = IsEssentialLootManifestBusy();
            if (essentialAudioBusy || essentialWeaponBusy || essentialLootBusy) return false;
            if (PaceOptionalWork)
            {
                // Background IO can still finalize native objects on the
                // main thread. Hierarchy builds share its import fence too.
                if (IsOptionalImportBusy()) return false;
                int frame = Time.frameCount;
                if (urgentScene && claimedFrame == frame && DistrictPrefetchHeld)
                    ObserveRequiredSceneWait(frame);
                if (claimedFrame == frame)
                {
                    SameFrameDeferredAttempts++;
                    return false;
                }
                if (ShouldDeferForFramePressure(frame) || (!urgentScene && measuredRecoveryFrame == frame))
                    return false;
                // Android's thermal signal is cached by a separate 5-second
                // sampler: zero JNI, reflection, allocations or OS reads here.
                // A 2/4-frame minimum interval amortizes optional native
                // hierarchy/texture imports across hot rendered frames.
                // This is a spacing limit, not a total work cap or fidelity cut.
                int thermalGap = AarisAndroidThermalGovernor.SuspendSpeculativePrefetch
                    ? 4 : (AarisAndroidThermalGovernor.ModerateThermalPressure ? 2 : 0);
                if (!urgentScene && thermalGap > 0 &&
                    lastThermalModelAdmissionFrame >= 0 &&
                    frame - lastThermalModelAdmissionFrame < thermalGap)
                {
                    ThermalSpacingDeferredAttempts++;
                    return false;
                }
                if (!urgentScene && !due)
                {
                    if (frame <= speculativeHoldThroughFrame) return false;
                    // Two or more late presents in the last 24 frames, or a
                    // steady camera drag. Leave room between model builds
                    // without stopping progress during continuous movement.
                    bool recurring = recentMisses != 0 && (recentMisses & (recentMisses - 1u)) != 0;
                    bool turning = (activity & FrameActivity.Turn) != 0;
                    bool spaceBuilds = missedFrameDebt >= 16 || RecurringStalls;
                    if ((recurring || turning || spaceBuilds || frame <= periodicStallsThroughFrame) &&
                        lastThermalModelAdmissionFrame >= 0 && frame - lastThermalModelAdmissionFrame == 1)
                        return false;
                    // Alternating late/healthy presents can otherwise admit
                    // a new speculative hierarchy on every recovery frame.
                    if (spaceBuilds && lastSpeculativeFrame >= 0 && frame - lastSpeculativeFrame < 3)
                        return false;
                }
                // The measured-pressure fallback is last: it cannot consume
                // a progress slot while an earlier native/thermal fence owns
                // this frame, and cannot bypass any of those fences.
                if (!FitsMeasuredBudget(work, urgentScene || due, probeOnly)) return false;
                if (probeOnly) return true;
                claimedFrame = frame;
                currentWorkMask |= 1 << (int)work;
                lastThermalModelAdmissionFrame = frame;
                if (!urgentScene && !due) lastSpeculativeFrame = frame;
            }
#endif
            return true;
        }

        // Native terrain, tree collision, essential loot and first-use sound
        // cues are never delayed. Optional 3D models, clips and Foley variants
        // share the same admission budget on constrained Android hardware.
        // A near-player request owns its wait independently of speculative
        // imports. Both routes use the same native fences and one global slot.
        internal static ResourceRequest TryStartOptionalLoadAsync<T>(string path,
            Work work = Work.General, bool due = false)
            where T : UnityEngine.Object
        {
            if (string.IsNullOrEmpty(path)) return null;
#if UNITY_ANDROID && !UNITY_EDITOR
            bool paced = PaceOptionalWork;
            if (paced) NoteMeasuredBudgetRequest(work, due);
            if (IsAssetCleanupPending())
            {
                CleanupDeferredAttempts++;
                return null;
            }
            if (IsEssentialRigFrame())
            {
                RigReservedDeferredAttempts++;
                return null;
            }
            if (paced)
            {
                // Model imports and optional hierarchy/material integration
                // share in-flight, completion-frame and pressure admission.
                if (!TryClaimMeasuredWork(work, due)) return null;
            }
#endif
            ResourceRequest request = Resources.LoadAsync<T>(path);
            request.priority = -1;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (paced)
            {
                optionalLoadInFlight = request;
                pendingModelFrame = -1;
            }
            else parallelImports.Add(request);
#endif
            return request;
        }
    }
}
