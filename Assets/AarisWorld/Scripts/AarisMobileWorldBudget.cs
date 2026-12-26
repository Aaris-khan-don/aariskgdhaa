using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Aaris.MapReview
{
    // The aircraft, ordinary ground view and sustained misses use distinct
    // budgets. Ground relief requires sustained misses or recurring thermal pressure.
    internal sealed class AarisMobileWorldBudget
    {
        internal const float WideTrees = 360f;
        // A 12/16 m cap exposed the edge of the next 15.625 m patch.
        // Keep at least two patches in every direction even on descent.
        internal const float WideDetails = 48f;
        internal const float PressureDetails = 40f;
        internal const float CompactDetails = 32f; // Still covers two 15.625 m patches.
        private float wideGrassEnd = PressureDetails;
        internal bool CompactGrassReady => wideGrassEnd == CompactDetails;
        internal const float MaxScopeMultiplier = 850f / 600f;

        internal const float BusyTrees = 240f;
        internal const float HighTrees = 280f;
        private const float GroundLod = .68f;
        private const float ReliefLod = .50f;
        private static readonly int GrassRangeId = Shader.PropertyToID("_AarisGrassInvRangeSq");
        private float savedGrassRange, appliedGrassRange, appliedGrassEnd;
        private int grassStepFrame = -1;
        private bool ownsGrassRange;

        // A fast target that never worked should not recur. A sustained
        // fast run can earn a recovery attempt. A retry must sustain a
        // full minute before it can earn another one, to prevent cycling.
        internal struct FramePacing
        {
            private float elapsed, fastSeconds, lastFastBudgetMs;
            private int frames, missed, consecutive, attempts;
            internal bool Fast { get; private set; }
            internal bool Finished => !Fast && (attempts >= 2 || attempts == 1 && fastSeconds < 15f);

            internal void Observe(float dt, float budget, bool ready, bool hot,
                bool roomToRaise = true, bool quiet = true, float fastBudgetMs = 1000f / 60f)
            {
                if (Finished) return;
                // A change of display divisor can leave the current 30 FPS
                // limit unchanged. Count a fresh window at the proposed rate.
                if (System.Math.Abs(fastBudgetMs - lastFastBudgetMs) > .25f)
                    ResetWindow();
                lastFastBudgetMs = fastBudgetMs;
                if (hot || !ready || !(fastBudgetMs > 0f && fastBudgetMs <= 25f))
                {
                    Fast = false;
                    ResetWindow();
                    return;
                }
                // A suspended app supplies no evidence about presentation.
                // Keep the trial count and discard the partial sample window.
                if (!(dt > 0f && dt < 1f) || (!Fast && !roomToRaise))
                {
                    ResetWindow();
                    return;
                }
                elapsed += dt;
                frames++;
                if (dt > budget * 1.20f)
                {
                    missed++;
                    consecutive++;
                }
                else consecutive = 0;

                if (Fast)
                {
                    // A single load or GC spike cannot end a good run.
                    if (consecutive >= 5 || (elapsed >= 1f && missed * 10 >= frames))
                        Fast = false;
                    else
                    {
                        fastSeconds += dt;
                        if (attempts > 1 && fastSeconds >= 60f) attempts = 1;
                    }
                    if (!Fast || elapsed >= 1f) ResetWindow();
                    return;
                }
                if (elapsed < (attempts == 0 ? 12f : 30f)) return;
                if (missed * 100 <= frames)
                {
                    // Do not change presentation timing during a shot,
                    // camera gesture or the frame of a missed present.
                    if (!quiet || consecutive > 0) return;
                    Fast = true;
                    fastSeconds = 0f;
                    attempts++;
                }
                ResetWindow();
            }

            internal void ResetWindow()
            {
                elapsed = 0f;
                frames = missed = consecutive = 0;
            }
        }

        internal struct Pressure
        {
            private float elapsed, cappedElapsed, burstElapsed, pacedBudget, stallRemainder;
            private const float LongHitchSeconds = .250f;
            private float presentElapsed, lastExcess, secondExcess, thirdExcess;
            private int longFrames, clusteredWindows, consecutiveStalls;
            private int frames, onTime, longPresents, misses, slowFrames, severeMisses;
            private int cadenceChanges;
            private bool previousLongPresent;
            private int recurringWindows, slowWindows, healthyWindows, severeHistory, severeSamples;
            private int hotMissWindows, slowGroundWindows, lowThroughputWindows, groundTargetWindows;
            private bool groundTargetHeld, cpuVeto;
            // Eight one-second samples, one byte of slow time per sample.
            // Advance only at the window boundary, without a per-frame list.
            private ulong slowShares;
            private float slowSeconds;
            private int shareWindows, rangeDwell, targetDwell;
            private bool repeatingSlow;
            private float lastBurst, secondBurst, thirdBurst;
            private int burstWindows;
            private bool repeatingBursts;

            private void ResetSlowShares()
            {
                slowShares = 0;
                slowSeconds = 0f;
                shareWindows = rangeDwell = targetDwell = 0;
                repeatingSlow = false;
                // A refresh change can split an open window. Do not
                // count that mixed window toward four fresh samples.
                burstWindows = frames > 0 ? -1 : 0;
                repeatingBursts = false;
            }

            // Two 33 ms frames and a 100 ms frame average 18 FPS. Most
            // frames meet the deadline, but most time is spent waiting.
            // Require repeated double presents in *each* of four windows.
            // presentElapsed already replaces isolated 250+ ms loads with
            // one normal interval. Sum excess seconds so a burst crossing
            // a window boundary cannot give a short window extra weight.
            private void ObserveGroundBursts(float budget)
            {
                bool uneven = longFrames >= 2 && longFrames * 2 < frames &&
                    presentElapsed >= frames * System.Math.Max(.040f, budget * 1.10f);
                burstWindows = uneven ? System.Math.Min(4, burstWindows + 1) : 0;
                float excess = presentElapsed - frames * System.Math.Max(.048f, budget * 1.20f);
                repeatingBursts = burstWindows == 4 && excess + lastBurst + secondBurst + thirdBurst >= 0f;
                thirdBurst = secondBurst;
                secondBurst = lastBurst;
                lastBurst = excess;
            }

            private void ObserveSlowShare(bool groundProfileActive)
            {
                // Use time, not frame count. Three seconds at 20 FPS and
                // one at 30 FPS spend 75% of the time slow but only 67%
                // of the frames. Ignore isolated loads and require fresh
                // evidence under each installed tier before escalating.
                int share = (int)(255f * System.Math.Min(1f, slowSeconds / elapsed) + .5f);
                slowSeconds = 0f;
                slowShares = (slowShares << 8) | (byte)share;
                shareWindows = System.Math.Min(8, shareWindows + 1);
                rangeDwell = LimitDistantWork && groundProfileActive ? System.Math.Min(8, rangeDwell + 1) : 0;
                targetDwell = groundTargetHeld && groundProfileActive ? System.Math.Min(8, targetDwell + 1) : 0;
                int total = 0;
                for (ulong samples = slowShares; samples != 0; samples >>= 8)
                    total += (byte)samples;
                // A good latest window may postpone entry but cannot erase
                // a repeating load. Recovery still uses the normal cool-down.
                repeatingSlow = shareWindows == 8 && share >= 128 && total * 10 >= 7 * 8 * 255;
            }

            // A single CPU timing sample may veto entry, but must not grow
            // and shrink render targets within the same overload episode.
            internal bool LimitGroundTarget(bool cpuBusy, bool measuredGpuLoad, bool cpuOnly, bool timingReady)
            {
                // A sample report clears the paired timers. Keep the last
                // CPU veto until fresh evidence arrives in either mode.
                if (timingReady) cpuVeto = cpuBusy;
                // With frame timing disabled a GPU vote never arrives. Allow
                // the intermediate target only on sustained low throughput.
                // A timer reset during a normal GPU report is not CPU-only mode.
                bool timingSupportsRelief = measuredGpuLoad || (cpuOnly && timingReady);
                if (!cpuBusy && !cpuVeto && (HeatLimited || (slowGroundWindows >= 4 && measuredGpuLoad) ||
                    ((repeatingSlow || repeatingBursts) && timingSupportsRelief) ||
                    (cpuOnly && lowThroughputWindows >= 4)))
                {
                    groundTargetHeld = true;
                    // A second reduction needs a real timing signal. A missing
                    // CPU counter is not evidence of spare CPU time.
                    if (CompactGround && timingSupportsRelief &&
                        (groundTargetWindows == 4 || (repeatingSlow && targetDwell == 8) ||
                         (repeatingBursts && targetDwell >= 4)))
                        CompactTarget = true;
                }
                return groundTargetHeld;
            }
            internal bool HeatLimited { get; private set; }
            private int windowsAfterResize;
            private int recentHitchWindows, busyHistory;
            private int lateWindows, sparseSamples;
            private float displayPeriod;
            private bool missedPresent;
            internal bool SpaceBackgroundWork { get; private set; }
            private int trialWindows, recoveryDelay, delayRemaining;
            private bool recoveryDeferred;
            internal bool RecoveryBlocked { get; private set; }
            internal bool PaceRecovery { get; private set; }
            internal bool Severe { get; private set; }
            internal bool LimitDistantWork { get; private set; }
            internal bool CompactGround { get; private set; }
            internal bool CompactTarget { get; private set; }
            internal bool Critical { get; private set; }
            internal bool Heavy { get; private set; }
            internal bool PeriodicStalls { get; private set; }
            // Only the original sustained sub-22 FPS condition may switch
            // a monitored phone to the 30 FPS profile for the whole match.
            internal bool Sustained => slowWindows >= 2;

            // A quality tier is only a proposal until Update and LateUpdate
            // can apply it. Never bank the next tier's healthy windows while
            // the previous one is still waiting on native work or input.
            internal void DeferRecovery() => recoveryDeferred = true;

            internal void ResetWindow()
            {
                elapsed = cappedElapsed = burstElapsed = 0f;
                presentElapsed = lastExcess = secondExcess = thirdExcess = 0f;
                longFrames = clusteredWindows = consecutiveStalls = 0;
                stallRemainder = 0f;
                frames = onTime = longPresents = misses = slowFrames = severeMisses = 0;
                cadenceChanges = 0;
                recurringWindows = slowWindows = healthyWindows = hotMissWindows = slowGroundWindows = 0;
                groundTargetWindows = lowThroughputWindows = 0;
                ResetSlowShares();
                // Discard an unadmitted thermal request along with its CPU
                // evidence. An applied target still needs normal cooldown.
                if (!groundTargetHeld) HeatLimited = false;
                cpuVeto = false;
                severeHistory = severeSamples = windowsAfterResize = 0;
                recentHitchWindows = busyHistory = lateWindows = sparseSamples = 0;
                SpaceBackgroundWork = missedPresent = false;
                PeriodicStalls = false;
                RecoveryBlocked = true;
                trialWindows = recoveryDelay = delayRemaining = 0;
            }

            // Three 33 ms frames followed by 167 ms, or four followed by
            // 200 ms, average 15 FPS. Capping each stall at 133 ms hides
            // that cost. Sum excess time over four whole windows so a
            // stall crossing a boundary cannot skew the frame average.
            private bool HasClusteredOverload(float slowWindow)
            {
                float excess = presentElapsed - slowWindow;
                // Do not carry a few very slow windows through a return
                // to 20+ FPS, even if an occasional long frame remains.
                bool clustered = longFrames >= 2 && presentElapsed > frames * .050f;
                clusteredWindows = clustered ? System.Math.Min(4, clusteredWindows + 1) : 0;
                bool overloaded = clusteredWindows == 4 &&
                    excess + lastExcess + secondExcess + thirdExcess >= 0f;
                thirdExcess = secondExcess;
                secondExcess = lastExcess;
                lastExcess = excess;
                presentElapsed = 0f;
                longFrames = 0;
                return overloaded;
            }

            private static bool AtLeastTwo(int bits) => (bits & (bits - 1)) != 0;

            // Count misses and bound the influence of outliers. One loading
            // hitch must not select a lower tier. Ignore pause/resume gaps.
            internal void Observe(float dt, float pacedSeconds = 1f / 30f, bool hot = false,
                float refreshSeconds = 0f, bool groundProfileActive = false)
            {
                // Pause, focus and time-scale changes explicitly reset this history.
                // A live one-second present must not erase every previous sample.
                if (!(dt > 0f && dt < 2f)) { ResetWindow(); return; }
                // The world should still sustain 30 FPS when 60 is requested.
                // Respect slower display divisors (e.g. 50 Hz paced at 25).
                float target = pacedSeconds >= .001f && pacedSeconds < 1f ? pacedSeconds : 1f / 30f;
                if (System.Math.Abs(target - pacedBudget) > .001f)
                {
                    ResetWindow();
                    pacedBudget = target;
                }
                // A 90 -> 120 Hz switch leaves the 30 FPS target unchanged.
                // Discard intermittent votes without lifting active quality caps.
                if (System.Math.Abs(displayPeriod - refreshSeconds) > .00025f)
                {
                    displayPeriod = refreshSeconds;
                    ResetSlowShares();
                    busyHistory = lateWindows = sparseSamples = 0;
                    SpaceBackgroundWork = missedPresent = false;
                }
                float budget = System.Math.Max(1f / 30f, pacedBudget);
                bool deferred = recoveryDeferred;
                recoveryDeferred = false;
                RecoveryBlocked = hot || dt > budget * 1.15f;
                // The final restore can itself be deferred. Keep gesture
                // sampling and import pacing until it has actually run.
                if (!Heavy && !deferred) PaceRecovery = false;
                elapsed += dt;
                cappedElapsed += System.Math.Min(dt, .100f);
                if (dt < LongHitchSeconds && dt >= System.Math.Max(.048f, budget * 1.20f))
                    slowSeconds += System.Math.Min(dt, .100f);
                burstElapsed += System.Math.Min(dt, 4f / 30f);
                frames++;
                if (dt <= pacedBudget * 1.15f) onTime++;
                if (dt > budget * 1.15f) misses++;
                // At 45 FPS on 90 Hz, 22.2 -> 33.3 ms loses a refresh.
                // A strict >1.5x test misses this and the smaller steps on
                // faster panels. Count the same tick as the streaming gate
                // only for fast targets spanning multiple display refreshes.
                bool late = dt >= AarisMobileStreamingFrameGate.LateInterval(pacedBudget, displayPeriod);
                // Use the midpoint between integer divisors. The two clock
                // readings can round in opposite directions near 2:1.
                bool multiTick = displayPeriod > 0f && pacedBudget > displayPeriod * 1.5f;
                bool longPresent = dt > pacedBudget * 1.5f || (late && multiTick && pacedBudget < budget);
                if (longPresent) longPresents++;
                if (frames > 1 && longPresent != previousLongPresent) cadenceChanges++;
                previousLongPresent = longPresent;
                if (late && dt < LongHitchSeconds) missedPresent = true;
                if (dt > budget * 1.35f) slowFrames++;
                // Count a long load as one ordinary frame for the clustered
                // test. Keep the outlier-resistant counters independent.
                bool hitch = dt >= LongHitchSeconds;
                presentElapsed += hitch ? budget : dt;
                if (dt > budget * 1.95f)
                {
                    severeMisses++;
                    if (!hitch) longFrames++;
                }
                // At 1-2 FPS a six-frame minimum turns four seconds of evidence
                // into 12-24 seconds. Allow a smaller window only during a run
                // of consecutive stalls. Keep the full dwell time and all
                // existing recovery thresholds. No single stall can qualify.
                consecutiveStalls = hitch ? System.Math.Min(2, consecutiveStalls + 1) : 0;
                // Two 750 ms presents leave half a second toward the next
                // window. Keep only that fractional time, never extra votes
                // or credit toward a healthy window after the run ends.
                if (consecutiveStalls < 2) stallRemainder = 0f;
                float observed = elapsed + stallRemainder;
                if (observed < 1f || (frames < 6 && consecutiveStalls < 2)) return;
                stallRemainder = consecutiveStalls >= 2 && observed < 2f ? observed - 1f : 0f;
                // A 60 Hz frame alternating between 16 and 33 ms can stutter
                // even above 30 FPS. Ignore a steady 30 on a faster display.
                // In an odd window either half of an alternating pair may
                // arrive first. A steady lower divisor still has no on-time frames.
                // A 16/33/33 ms sequence has only one on-time frame in three.
                // Count repeated switches even when the slower interval wins
                // the majority. A steady lower divisor or a single transition
                // must not reduce detail. Keep the normal three-window dwell.
                bool unevenFastCadence = pacedBudget < budget && cadenceChanges >= 6 &&
                    onTime * 5 >= frames && longPresents * 2 >= frames;
                if (onTime >= frames / 2 || unevenFastCadence)
                    misses = System.Math.Max(misses, longPresents);
                // Frequent small misses and occasional long stalls feel different.
                // At 30 Hz, one 100 ms frame each second still leaves over 95%
                // of frames on time. Keep one bit per completed window. Require
                // a double-length frame in four of the last five windows so a
                // single burst never qualifies, even across a sample boundary.
                const int historyMask = (1 << 5) - 1;
                recentHitchWindows = ((recentHitchWindows << 1) |
                    (severeMisses > 0 ? 1 : 0)) & historyMask;
                int clearWindows = historyMask ^ recentHitchWindows;
                PeriodicStalls = (clearWindows & (clearWindows - 1)) == 0;
                // Require recurring misses in both halves of an eight-window
                // history. A single loading burst must not lower image quality.
                // A stable lower divisor is not an intermittent stall.
                bool sparseMiss = missedPresent && (pacedBudget >= budget || onTime * 2 >= frames);
                lateWindows = ((lateWindows << 1) | (sparseMiss ? 1 : 0)) & 255;
                missedPresent = false;
                sparseSamples = System.Math.Min(8, sparseSamples + 1);
                SpaceBackgroundWork = sparseSamples == 8 &&
                    AtLeastTwo(lateWindows >> 4) && AtLeastTwo(lateWindows & 15);
                recurringWindows = misses >= 3 && misses * 10 >= frames ? recurringWindows + 1 : 0;
                slowWindows = slowFrames * 2 >= frames ? slowWindows + 1 : 0;
                healthyWindows = !hot && misses * 20 <= frames && !(PeriodicStalls && severeMisses > 0)
                    ? healthyWindows + (deferred ? 0 : 1) : 0;
                // A warm 610 can sustain 20-25 FPS indefinitely without ever
                // meeting the 16 FPS emergency threshold. Require heat AND
                // repeated misses. Never react to a solitary import or pause.
                hotMissWindows = hot && misses >= 3 && misses * 4 >= frames
                    ? System.Math.Min(3, hotMissWindows + 1) : 0;
                // A GPU-limited scene can miss the ground target for minutes
                // even with no sensor warning. Require widespread misses in
                // four consecutive windows plus independent GPU evidence.
                slowGroundWindows = misses * 2 >= frames
                    ? System.Math.Min(4, slowGroundWindows + 1) : 0;
                // At 17-20 FPS most presents miss 30 Hz without reaching
                // the emergency 16 FPS tier. Count four whole windows with
                // widespread misses AND a slow average. Cap isolated stalls
                // at 100 ms and respect slower display divisors.
                // Require four more slow windows on the ground with the
                // first profile actually installed. A long flight or an
                // unadmitted profile cannot consume the second dwell time.
                lowThroughputWindows = misses * 2 >= frames &&
                    cappedElapsed >= frames * System.Math.Max(.048f, budget * 1.20f)
                    ? System.Math.Min(groundProfileActive ? 8 : 4, lowThroughputWindows + 1) : 0;
                // A CPU veto can postpone the first change. Even then,
                // measure the intermediate target before reducing it again.
                groundTargetWindows = groundTargetHeld && groundProfileActive && lowThroughputWindows >= 4
                    ? System.Math.Min(4, groundTargetWindows + 1) : 0;
                if (hotMissWindows == 3) HeatLimited = true;
                if (!hot && healthyWindows >= 5 && delayRemaining == 0) HeatLimited = false;
                // 50/50/100 ms averages 15 FPS, yet only one frame in three
                // crosses the double-present threshold. Require widespread
                // misses as well as low throughput, even on a 25 Hz divisor.
                float slowWindow = frames * System.Math.Max(1f / 16f, budget * 1.5f);
                // Two good presents followed by a 133 ms frame also average
                // 15 FPS. Count up to four 30 Hz intervals only for repeated
                // stalls spread across the window. A single long load or an
                // occasional GC pause cannot satisfy this density test.
                bool burstOverload = severeMisses >= 3 && severeMisses * 4 >= frames &&
                    burstElapsed >= slowWindow;
                bool overloaded = severeMisses * 2 >= frames || burstOverload ||
                    (misses * 3 >= frames * 2 && cappedElapsed >= slowWindow);
                severeHistory = ((severeHistory << 1) | (overloaded ? 1 : 0)) & historyMask;
                severeSamples = System.Math.Min(4, severeSamples + 1);
                // Either four windows of clustered stalls or the latest
                // overloaded window and at least two of the preceding three.
                int prior = (severeHistory >> 1) & 7;
                ObserveGroundBursts(budget);
                bool clustered = HasClusteredOverload(slowWindow);
                bool resize = clustered || (severeSamples == 4 && overloaded && (prior & (prior - 1)) != 0);
                // Alternating 20 and 30 FPS never reaches the resize threshold
                // or three consecutive slow windows. Count dense misses for
                // reversible relief only. Require two affected endpoints four
                // windows apart and at least one more in between. A short
                // burst or occasional lost refresh cannot start this profile.
                bool busy = overloaded || (misses >= 3 && misses * 3 >= frames);
                busyHistory = ((busyHistory << 1) | (busy ? 1 : 0)) & historyMask;
                bool intermittent = busy && (busyHistory & (1 << 4)) != 0 &&
                    ((busyHistory >> 1) & 7) != 0;
                bool trim = Sustained || recurringWindows >= 3 || PeriodicStalls || resize || intermittent;
                // Wait for four fresh windows at the lower scale. Apply the
                // same tests there, without reusing any pre-resize time.
                windowsAfterResize = Severe ? System.Math.Min(4, windowsAfterResize + 1) : 0;
                bool critical = windowsAfterResize == 4 && resize;

                // If restoring detail immediately brings the stalls back, wait
                // longer before retrying. Count elapsed windows separately so
                // an isolated hitch cannot restart the entire cooldown.
                if (delayRemaining > 0) delayRemaining--;
                ObserveSlowShare(groundProfileActive);
                bool limitDistance = resize || lowThroughputWindows >= 4 || repeatingSlow || repeatingBursts;
                bool compact = lowThroughputWindows == 8 || (repeatingSlow && rangeDwell == 8) ||
                    (repeatingBursts && rangeDwell >= 4);
                trim |= repeatingSlow || repeatingBursts;
                if (trialWindows > 0 && ((trim && !Heavy) || (limitDistance && !LimitDistantWork) ||
                    (compact && !CompactGround) ||
                    (resize && !Severe) || (critical && !Critical)))
                {
                    recoveryDelay = System.Math.Min(90, recoveryDelay * 2 + 15);
                    delayRemaining = recoveryDelay;
                    trialWindows = 0;
                }
                // A delayed restore must not age out its relapse protection.
                // A partial restore (scale without MSAA) can already relapse.
                if (!deferred && trialWindows > 0) trialWindows--;
                if (trim) Heavy = true;
                if (resize) Severe = true;
                if (limitDistance) LimitDistantWork = true;
                if (compact) CompactGround = true;
                // Space optional work as soon as three consecutive windows
                // qualify, without waiting for the five-window alternating
                // pattern or the eight-window sparse-miss detector.
                if (LimitDistantWork || recurringWindows >= 3 || intermittent || PeriodicStalls) PaceRecovery = true;
                if (critical) Critical = true;
                if (delayRemaining == 0 && (Critical || CompactGround) && healthyWindows >= 4)
                {
                    Critical = CompactGround = CompactTarget = false;
                    trialWindows = 10;
                    healthyWindows = 4;
                }
                else if (delayRemaining == 0 && LimitDistantWork && healthyWindows >= 7)
                {
                    LimitDistantWork = Severe = false;
                    trialWindows = 10;
                    healthyWindows = 7; // Restore range at least three windows later.
                }
                else if (delayRemaining == 0 && Heavy && healthyWindows >= 10)
                {
                    Heavy = false;
                    trialWindows = 10;
                    healthyWindows = 0;
                }
                if (!Heavy && !HeatLimited) groundTargetHeld = cpuVeto = false;
                if (!Heavy && healthyWindows >= 30) recoveryDelay = 0;
                elapsed = cappedElapsed = burstElapsed = 0f;
                frames = onTime = longPresents = misses = slowFrames = severeMisses = 0;
                cadenceChanges = 0;
            }
        }

        private struct Tile
        {
            internal Terrain terrain;
            internal float baseDistance, pixelError;
            internal float trees, details, billboards, appliedTrees, appliedDetails, appliedBillboards;
            internal float appliedBase, appliedError, treeLod, appliedTreeLod;
        }

        private readonly UniversalRenderPipelineAsset pipeline;
        private readonly Tile[] tiles;
        private readonly float savedLod, savedShadows;
        private readonly float normalBaseDistance, normalPixelError, flightScale;
        private readonly int savedMsaa;
        private bool reducedMsaa;
        private const float TargetSettleSeconds = .25f;
        private float msaaSettleRemaining;
        private float appliedLod, appliedShadows, appliedScale, baseScale;
        private float sprintScale = 1f;
        private bool heavy, criticalTerrain, vegetationLimited;
        private bool ownsTemporaryGround, releasingVegetation, groundRangePending;
        internal bool TerrainRecoveryPending { get; private set; }
        private int lastExpansionFrame = -1;
        // A single island-wide camera sees several terrain tiles. A grant in
        // Update is still held in LateUpdate, even on the last tile's frame.
        internal bool ExpandedThisFrame => tiles.Length > 1 && lastExpansionFrame == Time.frameCount;
        internal bool TargetSettling => msaaSettleRemaining > 0f;
        internal int GroundRangeTier { get; private set; }
        internal bool GroundGrassPending => ownsTemporaryGround && !releasingVegetation &&
            GroundRangeTier == 0 && ownsGrassRange && appliedGrassEnd < GrassEndFor(WideDetails * MaxScopeMultiplier);

        internal AarisMobileWorldBudget(UniversalRenderPipelineAsset asset, Terrain[] terrain,
            bool preview = false, bool adreno610 = false)
            : this(asset, terrain, preview, adreno610, reducedTarget: adreno610) { }

        internal AarisMobileWorldBudget(UniversalRenderPipelineAsset asset, Terrain[] terrain,
            bool preview, bool adreno610, bool reducedTarget)
        {
            pipeline = asset;
            // Bound extra splat passes and patch subdivision on the 610
            // before it overheats. Keep the same terrain, collision data,
            // foliage ranges and near materials through every transition.
            normalBaseDistance = adreno610 ? 85f : 150f;
            normalPixelError = adreno610 ? 10f : 7f;
            // Permanent low-end profiles reuse the same intermediate target
            // for flight and sustained ground pressure. A temporary preview
            // on an unclassified GPU keeps its original 0.80 target.
            flightScale = .80f;
            if (reducedTarget)
            {
                int edge = Mathf.Min(Screen.width, Screen.height);
                if (edge > 0) flightScale = Mathf.Clamp(540f / edge, .72f, .80f);
            }
            savedLod = QualitySettings.lodBias;
            savedShadows = pipeline.shadowDistance;
            savedMsaa = pipeline.msaaSampleCount;
            baseScale = appliedScale = pipeline.renderScale;
            appliedLod = Mathf.Min(savedLod, GroundLod);
            appliedShadows = Mathf.Min(savedShadows, 48f);
            QualitySettings.lodBias = appliedLod;
            pipeline.shadowDistance = appliedShadows;

            tiles = new Tile[terrain == null ? 0 : terrain.Length];
            for (int i = 0; i < tiles.Length; i++)
            {
                Terrain t = terrain[i];
                if (t == null) continue;
                tiles[i] = new Tile { terrain = t, baseDistance = t.basemapDistance, pixelError = t.heightmapPixelError };
                tiles[i].treeLod = tiles[i].appliedTreeLod = t.treeLODBiasMultiplier;
                // Far terrain uses the pre-composited basemap. This is a
                // renderer setting and cannot change the sampled collision surface.
                tiles[i].appliedBase = t.basemapDistance = Mathf.Min(tiles[i].baseDistance, normalBaseDistance);
                tiles[i].appliedError = t.heightmapPixelError = Mathf.Max(tiles[i].pixelError, normalPixelError);
            }
            if (preview) LimitVegetation(HighTrees, PressureDetails, float.PositiveInfinity);
        }

        // Both shaders use the same root-distance fade. Move it inward over
        // half a second before dropping native patches. On recovery, expand
        // the native range on every tile before widening the fade again.
        internal void BlendWideGrass(bool compact, bool holdGrowth)
        {
            float target = compact ? CompactDetails : PressureDetails;
            if (wideGrassEnd == target || (!compact && holdGrowth)) return;
            float step = 16f * Mathf.Clamp(Time.unscaledDeltaTime, 0f, .1f);
            wideGrassEnd = compact ? Mathf.Max(target, wideGrassEnd - step) :
                Mathf.Min(target, wideGrassEnd + step);
            SetGrassRange(WideDetails);
        }

        private float GrassEndFor(float metres) => metres > WideDetails ? metres - 4f : wideGrassEnd;

        // Bound a single step even after a long frame or resume.
        private static float ScopeGrassStep(float previous, float target, float dt) =>
            Mathf.Min(target, previous + 100f * Mathf.Clamp(dt, 0f, .05f));

        // A prepared scope can reveal up to 32 m of denser detail. Move
        // both shaders together without re-opening the native tile queue.
        // Contractions must fit the new native range in this very frame.
        internal void AdvanceGrassRange(float metres, bool allowGrowth = true)
        {
            float end = GrassEndFor(metres);
            if (ownsGrassRange && end == appliedGrassEnd) return;
            // A released lens can cross into a lower tier whose target is
            // still above the unfinished fade. Keep contractions immediate.
            if (!allowGrowth && ownsGrassRange && end > appliedGrassEnd) return;
            if (metres > WideDetails && ownsGrassRange && end > appliedGrassEnd &&
                AarisDistantGrass.Available)
            {
                // A cancelled profile release and the camera can both
                // reapply the same tier during one frame.
                if (grassStepFrame == Time.frameCount) return;
                grassStepFrame = Time.frameCount;
                end = ScopeGrassStep(appliedGrassEnd, end, Time.unscaledDeltaTime);
            }
            ApplyGrassEnd(end);
        }

        internal void SetGrassRange(float metres) =>
            ApplyGrassEnd(GrassEndFor(metres));

        private void ApplyGrassEnd(float end)
        {
            float next = 1f / (end * end);
            if (tiles.Length == 0 || (ownsGrassRange && next == appliedGrassRange)) return;
            float current = Shader.GetGlobalFloat(GrassRangeId);
            if (ownsGrassRange && current != appliedGrassRange) return;
            if (!ownsGrassRange) savedGrassRange = current;
            ownsGrassRange = true;
            appliedGrassEnd = end;
            appliedGrassRange = next;
            if (current != next) Shader.SetGlobalFloat(GrassRangeId, next);
        }

        // An unknown or narrow lens always gets the largest mobile range.
        internal void LimitGroundVegetation() => SetGroundRangeTier(0);

        // A slow descent can leave this temporary profile active after
        // landing. Transfer its original tile snapshots to the ground lens
        // without a full restore or a second capture of the reduced ranges.
        internal void EndFlightPreview()
        {
            if (!vegetationLimited || ownsTemporaryGround || releasingVegetation) return;
            ownsTemporaryGround = true;
            GroundRangeTier = 2;
            groundRangePending = true;
        }

        // Ground-only phones start at authored distances. A flight preview
        // and the permanent profile must keep their own vegetation settings.
        internal void SetGroundRangeTier(int tier, bool paceGrowth = false)
        {
            if (vegetationLimited && !ownsTemporaryGround) return;
            if (vegetationLimited && tier == GroundRangeTier && !groundRangePending)
            {
                if (tier == 0) AdvanceGrassRange(WideDetails * MaxScopeMultiplier);
                return;
            }
            float trees = tier == 2 ? BusyTrees : tier == 1 ? WideTrees : WideTrees * MaxScopeMultiplier;
            float details = tier == 0 ? WideDetails * MaxScopeMultiplier : PressureDetails;
            float billboards = tier == 2 ? 40f : tier == 1 ? 55f : 85f;
            if (!vegetationLimited)
            {
                // Write each property at most once even on first admission.
                LimitVegetation(trees, details, billboards);
                ownsTemporaryGround = true;
                GroundRangeTier = tier;
                return;
            }
            // Keep the old tier until the entire transition is complete.
            // Renewed pressure must also contract any tiles grown so far.
            groundRangePending = SetVegetation(trees, details, billboards,
                paceGrowth && tier < GroundRangeTier && tiles.Length > 1);
            if (!groundRangePending)
            {
                GroundRangeTier = tier;
                AdvanceGrassRange(details);
            }
        }

        // Return true if this step grew a tile. A separate final step
        // restores the render target, shadows and global quality settings.
        private bool SetVegetation(float trees, float details, float billboards, bool paceGrowth,
            bool releaseTile = false)
        {
            for (int i = 0; i < tiles.Length; ++i)
            {
                ref Tile tile = ref tiles[i];
                Terrain t = tile.terrain;
                if (t == null) continue;
                bool grew = releaseTile && RestoreGeometry(ref tile, t);
                // Each property has its own owner. A newer value on one
                // property cannot prevent the rest of this tile recovering.
                float range = Mathf.Min(tile.trees, trees);
                if (range != tile.appliedTrees && Mathf.Approximately(t.treeDistance, tile.appliedTrees))
                {
                    grew |= range > tile.appliedTrees;
                    t.treeDistance = tile.appliedTrees = range;
                }
                range = Mathf.Min(tile.details, details);
                if (range != tile.appliedDetails && Mathf.Approximately(t.detailObjectDistance, tile.appliedDetails))
                {
                    grew |= range > tile.appliedDetails;
                    t.detailObjectDistance = tile.appliedDetails = range;
                }
                range = Mathf.Min(tile.billboards, billboards);
                if (range != tile.appliedBillboards && Mathf.Approximately(t.treeBillboardDistance, tile.appliedBillboards))
                {
                    grew |= range > tile.appliedBillboards;
                    t.treeBillboardDistance = tile.appliedBillboards = range;
                }
                if (paceGrowth && grew) return true;
            }
            return false;
        }

        // Temporary flight and ground profiles own their own vegetation.
        // Retire that range a tile at a time after the landing grace period.
        // Teardown and a forced switch to the permanent profile use Restore.
        internal bool TryFinishTemporaryProfile()
        {
            if (tiles.Length > 1 && SetVegetation(float.PositiveInfinity,
                float.PositiveInfinity, float.PositiveInfinity, true, releaseTile: true))
            {
                releasingVegetation = true;
                return false;
            }
            // The temporary profile used to jump straight to Restore here,
            // growing the render target, MSAA, shadows and global LOD on the
            // same frame. Use the live recovery path for the target first.
            // A new overload can still interrupt this release at any stage.
            if (tiles.Length > 1)
            {
                SetResolutionPressureWithRecovery(false, false, true);
                if (ExpandedThisFrame) return false;
            }
            Restore();
            return true;
        }

        private void LimitVegetation(float trees, float details, float billboards)
        {
            // An existing flight preview owns its stricter limits. Never
            // expand those or overwrite the original values on repeated calls.
            if (vegetationLimited) return;
            vegetationLimited = true;
            SetGrassRange(details);
            for (int i = 0; i < tiles.Length; i++)
            {
                ref Tile tile = ref tiles[i];
                Terrain t = tile.terrain;
                if (t == null) continue;
                tile.trees = t.treeDistance;
                tile.details = t.detailObjectDistance;
                tile.billboards = t.treeBillboardDistance;
                tile.appliedTrees = Mathf.Min(tile.trees, trees);
                tile.appliedDetails = Mathf.Min(tile.details, details);
                tile.appliedBillboards = Mathf.Min(tile.billboards, billboards);
                if (tile.appliedTrees < tile.trees) t.treeDistance = tile.appliedTrees;
                if (tile.appliedDetails < tile.details) t.detailObjectDistance = tile.appliedDetails;
                if (tile.appliedBillboards < tile.billboards) t.treeBillboardDistance = tile.appliedBillboards;
            }
        }

        internal bool HasThermalTarget => flightScale < .80f;

        internal bool NeedsRecovery(bool pressure, bool severe, bool flight, float severeScale = .65f,
            bool critical = false)
        {
            if (TerrainRecoveryPending || (heavy && !pressure) || (criticalTerrain && !critical)) return true;
            if (!severe && reducedMsaa && pipeline != null && pipeline.msaaSampleCount == 1) return true;
            float scale = ResolutionFor(severe, flight, severeScale);
            // A newer controller owns a mismatched target. Do not reserve
            // every frame forever trying to recover a setting we no longer own.
            return scale > appliedScale && pipeline != null &&
                Mathf.Approximately(pipeline.renderScale, appliedScale);
        }

        internal void SetPressure(bool value) => SetPressureWithRecovery(value, true, false);

        internal void SetPressureWithRecovery(bool value, bool allowRecovery, bool critical)
        {
            if (releasingVegetation)
            {
                // Pressure returned halfway through a release. Reapply the
                // original cap without recapturing partially restored ranges.
                releasingVegetation = false;
                TerrainRecoveryPending = true;
                if (ownsTemporaryGround)
                {
                    groundRangePending = true;
                    SetGroundRangeTier(GroundRangeTier);
                }
                else if (vegetationLimited) SetVegetation(HighTrees, PressureDetails, float.PositiveInfinity, false);
            }
            if (heavy == value && criticalTerrain == critical && !TerrainRecoveryPending) return;
            if (!allowRecovery && ((heavy && !value) || (criticalTerrain && !critical))) return;
            bool changePasses = heavy != value;
            criticalTerrain = critical;
            float baseLimit = critical ? 48f : value ? 72f : normalBaseDistance;
            float errorFloor = critical ? 16f : value ? 12f : normalPixelError;
            TerrainRecoveryPending = false;
            // The basemap and patch density are native changes too. Reduce
            // all tiles immediately under load. Admit only one tile's growth,
            // including after interrupted recovery.
            bool grew = false;
            for (int i = 0; i < tiles.Length; i++)
            {
                ref Tile tile = ref tiles[i];
                Terrain terrain = tile.terrain;
                if (terrain == null) continue;
                float distance = Mathf.Min(tile.baseDistance, baseLimit);
                float error = Mathf.Max(tile.pixelError, errorFloor);
                // On a blocked frame, a tile that can only grow needs no
                // native property reads. Keep the retry and check ownership
                // against live values on admission. A pressure reversal can
                // still shrink already restored tiles in this same pass.
                if (!allowRecovery && distance >= tile.appliedBase && error <= tile.appliedError)
                {
                    TerrainRecoveryPending |= distance > tile.appliedBase || error < tile.appliedError;
                    continue;
                }
                bool setBase = distance != tile.appliedBase &&
                    Mathf.Approximately(terrain.basemapDistance, tile.appliedBase);
                bool setError = error != tile.appliedError &&
                    Mathf.Approximately(terrain.heightmapPixelError, tile.appliedError);
                bool growth = (setBase && distance > tile.appliedBase) || (setError && error < tile.appliedError);
                if (growth && (!allowRecovery || grew))
                {
                    TerrainRecoveryPending = true;
                    continue;
                }
                if (setBase) tile.appliedBase = terrain.basemapDistance = distance;
                if (setError) tile.appliedError = terrain.heightmapPixelError = error;
                grew |= growth;
            }
            if (grew) lastExpansionFrame = Time.frameCount;
            if (!changePasses) return;
            // When the canopy crosses the altitude threshold, restoring
            // global LOD and shadow passes on the first tile used to affect
            // all four tiles immediately. Keep the actual pass state until
            // a separate grant. Returning pressure cancels the pending rise.
            if (!value && ExpandedThisFrame)
            {
                TerrainRecoveryPending = true;
                return;
            }
            heavy = value;
            if (!heavy) lastExpansionFrame = Time.frameCount;
            SetSceneLod(Mathf.Min(savedLod, heavy ? ReliefLod : GroundLod));
            if (pipeline != null && Mathf.Approximately(pipeline.shadowDistance, appliedShadows))
            {
                appliedShadows = heavy ? 0f : Mathf.Min(savedShadows, 48f);
                pipeline.shadowDistance = appliedShadows;
            }
        }

        // The temporary budget may outlive several GPU tuning windows.
        // Keep its recovery target in sync with ordinary adaptive changes.
        // Never adopt a flight/severe cap or a different controller's write.
        internal bool TrySetAdaptiveScale(float scale)
        {
            if (pipeline == null || appliedScale != baseScale ||
                !Mathf.Approximately(pipeline.renderScale, appliedScale)) return false;
            pipeline.renderScale = appliedScale = baseScale = scale;
            return true;
        }

        private float ResolutionFor(bool severe, bool flight, float severeScale)
        {
            return severe ? Mathf.Min(baseScale, severeScale) :
                flight ? Mathf.Min(baseScale, flightScale) : baseScale;
        }

        // After growing the target, require a short run of on-time frames
        // before bringing back multisampling. Waiting must cost no work slot.
        internal bool SettlingTarget(float dt, bool blocked)
        {
            if (msaaSettleRemaining <= 0f) return false;
            if (pipeline == null || pipeline.msaaSampleCount != 1)
            {
                msaaSettleRemaining = 0f;
                return false;
            }
            msaaSettleRemaining = blocked ? TargetSettleSeconds : msaaSettleRemaining - dt;
            return msaaSettleRemaining > 0f;
        }

        internal void SetResolutionPressure(bool severe, bool flight) =>
            ApplyResolution(severe, flight, true, .65f, stageMsaa: false);

        internal void SetResolutionPressureWithRecovery(bool severe, bool flight, bool allowRecovery,
            float severeScale = .65f) =>
            ApplyResolution(severe, flight, allowRecovery, severeScale, stageMsaa: true);

        private void ApplyResolution(bool severe, bool flight, bool allowRecovery, float severeScale, bool stageMsaa)
        {
            float target = ResolutionFor(severe, flight, severeScale);
            if (target == appliedScale && (savedMsaa <= 1 || severe == reducedMsaa)) return;
            if (pipeline == null) return;
            bool resize = target != appliedScale && (allowRecovery || target < appliedScale) &&
                Mathf.Approximately(pipeline.renderScale, appliedScale);
            // Drop samples immediately under load. On recovery keep the
            // lighter target until the new resolution has proved stable.
            // Teardown always restores both owned settings synchronously.
            if (severe && !reducedMsaa && savedMsaa > 1 && pipeline.msaaSampleCount == savedMsaa)
            {
                pipeline.msaaSampleCount = 1;
                reducedMsaa = true;
            }
            else if (!severe && reducedMsaa && allowRecovery)
            {
                if (stageMsaa && resize && target > appliedScale && pipeline.msaaSampleCount == 1)
                    msaaSettleRemaining = TargetSettleSeconds;
                else
                {
                    msaaSettleRemaining = 0f;
                    if (pipeline.msaaSampleCount == 1)
                    {
                        pipeline.msaaSampleCount = savedMsaa;
                        lastExpansionFrame = Time.frameCount;
                    }
                    reducedMsaa = false;
                }
            }
            if (resize)
            {
                if (target > appliedScale) lastExpansionFrame = Time.frameCount;
                pipeline.renderScale = appliedScale = target;
            }
        }

        // Relative screen height varies as 1/tan(vertical FOV / 2).
        // Only the walking motor's three-degree cosmetic kick is eligible.
        internal static float SprintScale(float baseline, float tangent, float rendered)
        {
            if (!(baseline >= 30f && baseline <= 100f && tangent > 0f &&
                rendered > baseline && rendered <= baseline + 3.01f)) return 1f;
            return Mathf.Tan(rendered * (.5f * Mathf.Deg2Rad)) / tangent;
        }

        internal void SetSprintScale(float scale)
        {
            if (scale == sprintScale || !Mathf.Approximately(QualitySettings.lodBias, appliedLod)) return;
            sprintScale = scale;
            ApplyTreeLod(appliedLod, false);
        }

        // SpeedTree selects its mesh using screen size multiplied by BOTH
        // biases. Dropping .68 to .50 and then multiplying by .75 moved
        // every tree boundary almost halfway towards the camera. Pair the
        // inverse adjustment with the global write, even across tile seams.
        // Other LOD groups still get the cheaper pressure setting.
        private void SetSceneLod(float target, bool restoring = false)
        {
            if (Mathf.Approximately(QualitySettings.lodBias, appliedLod))
                QualitySettings.lodBias = appliedLod = target;
            else if (!restoring) return;
            ApplyTreeLod(target, restoring);
        }

        private void ApplyTreeLod(float target, bool restoring)
        {
            float factor = restoring || target <= 0f ? 1f : Mathf.Min(savedLod, GroundLod) / target;
            if (!restoring) factor *= sprintScale;
            for (int i = 0; i < tiles.Length; ++i)
            {
                ref Tile tile = ref tiles[i];
                float next = tile.treeLod * factor;
                if (next == tile.appliedTreeLod || tile.terrain == null ||
                    !Mathf.Approximately(tile.terrain.treeLODBiasMultiplier, tile.appliedTreeLod)) continue;
                tile.terrain.treeLODBiasMultiplier = tile.appliedTreeLod = next;
            }
        }

        private static bool RestoreGeometry(ref Tile tile, Terrain t)
        {
            bool changed = false;
            if (tile.appliedBase != tile.baseDistance && Mathf.Approximately(t.basemapDistance, tile.appliedBase))
            {
                t.basemapDistance = tile.appliedBase = tile.baseDistance;
                changed = true;
            }
            if (tile.appliedError != tile.pixelError && Mathf.Approximately(t.heightmapPixelError, tile.appliedError))
            {
                t.heightmapPixelError = tile.appliedError = tile.pixelError;
                changed = true;
            }
            return changed;
        }

        internal void Restore()
        {
            SetResolutionPressure(false, false);
            SetSceneLod(savedLod, restoring: true);
            if (ownsGrassRange && Shader.GetGlobalFloat(GrassRangeId) == appliedGrassRange)
                Shader.SetGlobalFloat(GrassRangeId, savedGrassRange);
            ownsGrassRange = false;
            if (pipeline != null && Mathf.Approximately(pipeline.shadowDistance, appliedShadows))
                pipeline.shadowDistance = savedShadows;
            for (int i = 0; i < tiles.Length; ++i)
            {
                ref Tile tile = ref tiles[i];
                Terrain t = tile.terrain;
                if (t == null) continue;
                RestoreGeometry(ref tile, t);
                if (tile.appliedTrees < tile.trees && Mathf.Approximately(t.treeDistance, tile.appliedTrees))
                    t.treeDistance = tile.trees;
                if (tile.appliedDetails < tile.details && Mathf.Approximately(t.detailObjectDistance, tile.appliedDetails))
                    t.detailObjectDistance = tile.details;
                if (tile.appliedBillboards < tile.billboards &&
                    Mathf.Approximately(t.treeBillboardDistance, tile.appliedBillboards))
                    t.treeBillboardDistance = tile.billboards;
            }
        }
    }
}
