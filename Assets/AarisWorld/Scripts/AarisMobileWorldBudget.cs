using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Aaris.MapReview
{
    // The aircraft, ordinary ground view and sustained misses use distinct
    // budgets. Ground relief requires sustained misses or recurring thermal pressure.
    internal sealed class AarisMobileWorldBudget
    {
        internal const float WideTrees = 360f;
        internal const float WideDetails = 48f;
        internal const float MaxScopeMultiplier = 850f / 600f;

        internal const float BusyTrees = 240f;
        internal const float BusyDetails = 28f;
        internal const float HighTrees = 280f;
        internal const float HighDetails = 12f;
        private const float CriticalTreeLod = .75f;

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
            private float stallHoldSeconds;
            internal bool StallRun => stallHoldSeconds > 0f;
            // Pause predictions early. Two overloaded windows already justify
            // saving work on a district the player may never enter. Keep the
            // longer evidence thresholds for changing render targets.
            internal bool HoldPredictions => Severe || StallRun || (severeHistory & 3) == 3;
            private float presentElapsed, lastExcess, secondExcess, thirdExcess;
            private int longFrames, clusteredWindows, consecutiveStalls;
            private int frames, onTime, longPresents, misses, slowFrames, severeMisses;
            private int recurringWindows, slowWindows, healthyWindows, severeHistory, severeSamples;
            private int hotMissWindows, slowGroundWindows;
            private bool groundTargetHeld;

            // A single CPU timing sample may veto entry, but must not grow
            // and shrink render targets within the same overload episode.
            internal bool LimitGroundTarget(bool cpuBusy, bool measuredGpuLoad)
            {
                if (!Heavy && !HeatLimited) groundTargetHeld = false;
                if (!cpuBusy && (HeatLimited || (slowGroundWindows >= 4 && measuredGpuLoad)))
                    groundTargetHeld = true;
                return groundTargetHeld;
            }
            internal bool HeatLimited { get; private set; }
            private int windowsAfterResize;
            private int recentHitchWindows;
            private int lateWindows, sparseSamples;
            private bool missedPresent;
            internal bool SpaceBackgroundWork { get; private set; }
            private int trialWindows, recoveryDelay, delayRemaining;
            private bool recoveryDeferred;
            internal bool RecoveryBlocked { get; private set; }
            internal bool PaceRecovery { get; private set; }
            internal bool Severe { get; private set; }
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
                stallRemainder = stallHoldSeconds = 0f;
                frames = onTime = longPresents = misses = slowFrames = severeMisses = 0;
                recurringWindows = slowWindows = healthyWindows = hotMissWindows = slowGroundWindows = 0;
                severeHistory = severeSamples = windowsAfterResize = 0;
                recentHitchWindows = lateWindows = sparseSamples = 0;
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
            internal void Observe(float dt, float pacedSeconds = 1f / 30f, bool hot = false)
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
                float budget = System.Math.Max(1f / 30f, pacedBudget);
                bool deferred = recoveryDeferred;
                recoveryDeferred = false;
                RecoveryBlocked = hot || dt > budget * 1.15f;
                // The final restore can itself be deferred. Keep gesture
                // sampling and import pacing until it has actually run.
                if (!Heavy && !deferred) PaceRecovery = false;
                elapsed += dt;
                cappedElapsed += System.Math.Min(dt, .100f);
                burstElapsed += System.Math.Min(dt, 4f / 30f);
                frames++;
                if (dt <= pacedBudget * 1.15f) onTime++;
                if (dt > pacedBudget * 1.5f) longPresents++;
                if (dt > budget * 1.15f) misses++;
                // At 30 fps the next missed 60 Hz refresh lasts 50 ms.
                // These misses can be too far apart for the 24-frame gate
                // and too short for the severe-stall detector.
                // Use the actual paced budget for spacing background work.
                // One lost 60 Hz refresh lasts only 33 ms. The 30 Hz quality
                // floor below must not hide those misses on a fast display.
                if (dt >= pacedBudget * 1.42f && dt < LongHitchSeconds) missedPresent = true;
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
                // A pair of live 250+ ms frames can last longer than the
                // entire prefetch lookahead. Start protecting work now and
                // release after half a second without another pair. Neither
                // the hold nor its expiry counts as a quality vote.
                stallHoldSeconds = consecutiveStalls == 2 ? .5f :
                    System.Math.Max(0f, stallHoldSeconds - dt);
                // Two 750 ms presents leave half a second toward the next
                // window. Keep only that fractional time, never extra votes
                // or credit toward a healthy window after the run ends.
                if (consecutiveStalls < 2) stallRemainder = 0f;
                float observed = elapsed + stallRemainder;
                if (observed < 1f || (frames < 6 && consecutiveStalls < 2)) return;
                stallRemainder = consecutiveStalls >= 2 && observed < 2f ? observed - 1f : 0f;
                // A 60 Hz frame alternating between 16 and 33 ms can stutter
                // even above 30 FPS. Ignore a steady 30 on a faster display.
                if (onTime * 2 >= frames) misses = System.Math.Max(misses, longPresents);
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
                bool clustered = HasClusteredOverload(slowWindow);
                bool resize = clustered || (severeSamples == 4 && overloaded && (prior & (prior - 1)) != 0);
                // A slow second alternating with a smooth one can run all
                // match without three misses in four windows. Three in five
                // qualify for reversible detail relief only. The latest four
                // are already covered by resize, so check both endpoints and
                // at least one of the three intervening windows here.
                bool intermittent = overloaded && (severeHistory & (1 << 4)) != 0 && prior != 0;
                bool trim = Sustained || recurringWindows >= 3 || PeriodicStalls || resize || intermittent;
                // Wait for four fresh windows at the lower scale. Apply the
                // same tests there, without reusing any pre-resize time.
                windowsAfterResize = Severe ? System.Math.Min(4, windowsAfterResize + 1) : 0;
                bool critical = windowsAfterResize == 4 && resize;

                // If restoring detail immediately brings the stalls back, wait
                // longer before retrying. Count elapsed windows separately so
                // an isolated hitch cannot restart the entire cooldown.
                if (delayRemaining > 0) delayRemaining--;
                if (trialWindows > 0 && ((trim && !Heavy) || (resize && !Severe) || (critical && !Critical)))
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
                // A slow second alternating with a smooth one still needs
                // input protection and a single optional integration slot.
                // It does not need a smaller render target.
                if (resize || intermittent || PeriodicStalls) PaceRecovery = true;
                if (critical) Critical = true;
                if (delayRemaining == 0 && Critical && healthyWindows >= 4)
                {
                    Critical = false;
                    trialWindows = 10;
                    healthyWindows = 4;
                }
                else if (delayRemaining == 0 && Severe && healthyWindows >= 7)
                {
                    Severe = false;
                    trialWindows = 10;
                    healthyWindows = 7; // Restore range at least three windows later.
                }
                else if (delayRemaining == 0 && Heavy && healthyWindows >= 10)
                {
                    Heavy = false;
                    trialWindows = 10;
                    healthyWindows = 0;
                }
                if (!Heavy && healthyWindows >= 30) recoveryDelay = 0;
                elapsed = cappedElapsed = burstElapsed = 0f;
                frames = onTime = longPresents = misses = slowFrames = severeMisses = 0;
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
        private bool heavy, criticalTerrain, vegetationLimited;
        private bool ownsTemporaryGround;
        internal bool TargetSettling => msaaSettleRemaining > 0f;
        internal int GroundRangeTier { get; private set; }

        internal AarisMobileWorldBudget(UniversalRenderPipelineAsset asset, Terrain[] terrain,
            bool preview = false, bool adreno610 = false)
        {
            pipeline = asset;
            // Bound extra splat passes and patch subdivision on the 610
            // before it overheats. Keep the same terrain, collision data,
            // foliage ranges and near materials through every transition.
            normalBaseDistance = adreno610 ? 85f : 150f;
            normalPixelError = adreno610 ? 10f : 7f;
            // Keep the overlay native. Reuse one intermediate world target
            // for the aerial view and a thermally limited ground view.
            flightScale = .80f;
            if (adreno610)
            {
                int edge = Mathf.Min(Screen.width, Screen.height);
                if (edge > 0) flightScale = Mathf.Clamp(540f / edge, .72f, .80f);
            }
            savedLod = QualitySettings.lodBias;
            savedShadows = pipeline.shadowDistance;
            savedMsaa = pipeline.msaaSampleCount;
            baseScale = appliedScale = pipeline.renderScale;
            appliedLod = Mathf.Min(savedLod, .68f);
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
            if (preview) LimitVegetation(HighTrees, HighDetails, float.PositiveInfinity);
        }

        // An unknown or narrow lens always gets the largest mobile range.
        internal void LimitGroundVegetation() => SetGroundRangeTier(0);

        // Ground-only phones start at authored distances. A flight preview
        // and the permanent profile must keep their own vegetation settings.
        internal void SetGroundRangeTier(int tier)
        {
            if (vegetationLimited && (!ownsTemporaryGround || tier == GroundRangeTier)) return;
            GroundRangeTier = tier;
            float trees = tier == 2 ? BusyTrees : tier == 1 ? WideTrees : WideTrees * MaxScopeMultiplier;
            float details = tier == 2 ? 20f : tier == 1 ? BusyDetails : WideDetails * MaxScopeMultiplier;
            float billboards = tier == 2 ? 40f : tier == 1 ? 55f : 85f;
            if (!vegetationLimited)
            {
                // Write each property at most once even on first admission.
                LimitVegetation(trees, details, billboards);
                ownsTemporaryGround = true;
                return;
            }
            for (int i = 0; i < tiles.Length; ++i)
            {
                ref Tile tile = ref tiles[i];
                Terrain t = tile.terrain;
                if (t == null) continue;
                // A different system can take ownership of one property
                // without preventing the others from following the camera.
                float range = Mathf.Min(tile.trees, trees);
                if (range != tile.appliedTrees && Mathf.Approximately(t.treeDistance, tile.appliedTrees))
                    t.treeDistance = tile.appliedTrees = range;
                range = Mathf.Min(tile.details, details);
                if (range != tile.appliedDetails && Mathf.Approximately(t.detailObjectDistance, tile.appliedDetails))
                    t.detailObjectDistance = tile.appliedDetails = range;
                range = Mathf.Min(tile.billboards, billboards);
                if (range != tile.appliedBillboards && Mathf.Approximately(t.treeBillboardDistance, tile.appliedBillboards))
                    t.treeBillboardDistance = tile.appliedBillboards = range;
            }
        }

        private void LimitVegetation(float trees, float details, float billboards)
        {
            // An existing flight preview owns its stricter limits. Never
            // expand those or overwrite the original values on repeated calls.
            if (vegetationLimited) return;
            vegetationLimited = true;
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
            if ((heavy && !pressure) || (criticalTerrain && !critical)) return true;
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
            if (heavy == value && criticalTerrain == critical) return;
            if (!allowRecovery && ((heavy && !value) || (criticalTerrain && !critical))) return;
            bool changeTreeLod = criticalTerrain != critical;
            bool changePasses = heavy != value;
            heavy = value;
            criticalTerrain = critical;
            // Even a small display already at its resolution floor can shed
            // distant terrain layers and patches. Keep the near surface and
            // simulation data intact. Restore only on an admitted frame.
            float baseLimit = critical ? 48f : heavy ? 72f : normalBaseDistance;
            float errorFloor = critical ? 16f : heavy ? 12f : normalPixelError;
            for (int i = 0; i < tiles.Length; i++)
            {
                ref Tile tile = ref tiles[i];
                Terrain terrain = tile.terrain;
                if (terrain == null) continue;
                // The island's SpeedTrees use LODGroups. Billboard distance
                // alone does not select their lower-poly meshes. Tighten
                // only tree LODs during persistent overload, leaving the
                // camera, buildings, character and collision shapes alone.
                if (changeTreeLod && tile.treeLod > CriticalTreeLod &&
                    Mathf.Approximately(terrain.treeLODBiasMultiplier, tile.appliedTreeLod))
                    tile.appliedTreeLod = terrain.treeLODBiasMultiplier = critical ? CriticalTreeLod : tile.treeLod;
                if (Mathf.Approximately(terrain.basemapDistance, tile.appliedBase))
                    tile.appliedBase = terrain.basemapDistance = Mathf.Min(tile.baseDistance, baseLimit);
                if (Mathf.Approximately(terrain.heightmapPixelError, tile.appliedError))
                    tile.appliedError = terrain.heightmapPixelError = Mathf.Max(tile.pixelError, errorFloor);
            }
            if (!changePasses) return;
            if (Mathf.Approximately(QualitySettings.lodBias, appliedLod))
            {
                appliedLod = Mathf.Min(savedLod, heavy ? .50f : .68f);
                QualitySettings.lodBias = appliedLod;
            }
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
                    if (pipeline.msaaSampleCount == 1) pipeline.msaaSampleCount = savedMsaa;
                    reducedMsaa = false;
                }
            }
            if (resize) pipeline.renderScale = appliedScale = target;
        }

        internal void Restore()
        {
            SetResolutionPressure(false, false);
            if (Mathf.Approximately(QualitySettings.lodBias, appliedLod)) QualitySettings.lodBias = savedLod;
            if (pipeline != null && Mathf.Approximately(pipeline.shadowDistance, appliedShadows))
                pipeline.shadowDistance = savedShadows;
            foreach (Tile tile in tiles)
            {
                Terrain t = tile.terrain;
                if (t == null) continue;
                if (tile.appliedTreeLod < tile.treeLod &&
                    Mathf.Approximately(t.treeLODBiasMultiplier, tile.appliedTreeLod))
                    t.treeLODBiasMultiplier = tile.treeLod;
                if (tile.appliedTrees < tile.trees && Mathf.Approximately(t.treeDistance, tile.appliedTrees))
                    t.treeDistance = tile.trees;
                if (tile.appliedDetails < tile.details && Mathf.Approximately(t.detailObjectDistance, tile.appliedDetails))
                    t.detailObjectDistance = tile.details;
                if (tile.appliedBillboards < tile.billboards &&
                    Mathf.Approximately(t.treeBillboardDistance, tile.appliedBillboards))
                    t.treeBillboardDistance = tile.billboards;
                if (Mathf.Approximately(t.basemapDistance, tile.appliedBase))
                    t.basemapDistance = tile.baseDistance;
                if (Mathf.Approximately(t.heightmapPixelError, tile.appliedError))
                    t.heightmapPixelError = tile.pixelError;
            }
        }
    }
}
