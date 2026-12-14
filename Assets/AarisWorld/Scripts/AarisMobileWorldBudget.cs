using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Aaris.MapReview
{
    // The aircraft, ordinary ground view and sustained misses use distinct
    // budgets. Change the world target only for prolonged severe pressure.
    internal sealed class AarisMobileWorldBudget
    {
        internal const float WideTrees = 360f;
        internal const float WideDetails = 48f;

        internal const float BusyTrees = 240f;
        internal const float BusyDetails = 28f;
        internal const float HighTrees = 280f;
        internal const float HighDetails = 12f;

        internal struct Pressure
        {
            private float elapsed, pacedBudget;
            private int frames, onTime, longPresents, misses, slowFrames, severeMisses;
            private int recurringWindows, slowWindows, severeWindows, healthyWindows;
            private int trialWindows, recoveryDelay, delayRemaining;
            internal bool Severe { get; private set; }
            internal bool Heavy { get; private set; }
            // Only the original sustained sub-22 FPS condition may switch
            // a monitored phone to the 30 FPS profile for the whole match.
            internal bool Sustained => slowWindows >= 2;

            internal void ResetWindow()
            {
                elapsed = 0f;
                frames = onTime = longPresents = misses = slowFrames = severeMisses = 0;
                recurringWindows = slowWindows = severeWindows = healthyWindows = 0;
                trialWindows = recoveryDelay = delayRemaining = 0;
            }

            // Count missed frames rather than averaging duration. One loading
            // hitch must not select a lower tier. Ignore pause/resume gaps.
            internal void Observe(float dt, float pacedSeconds = 1f / 30f, bool hot = false)
            {
                if (!(dt > 0f && dt < 1f)) { ResetWindow(); return; }
                // The world should still sustain 30 FPS when 60 is requested.
                // Respect slower display divisors (e.g. 50 Hz paced at 25).
                float target = pacedSeconds >= .001f && pacedSeconds < 1f ? pacedSeconds : 1f / 30f;
                if (System.Math.Abs(target - pacedBudget) > .001f)
                {
                    ResetWindow();
                    pacedBudget = target;
                }
                float budget = System.Math.Max(1f / 30f, pacedBudget);
                elapsed += dt;
                frames++;
                if (dt <= pacedBudget * 1.15f) onTime++;
                if (dt > pacedBudget * 1.5f) longPresents++;
                if (dt > budget * 1.15f) misses++;
                if (dt > budget * 1.35f) slowFrames++;
                if (dt > budget * 1.95f) severeMisses++;
                if (elapsed < 1f || frames < 6) return;
                // A 60 Hz frame alternating between 16 and 33 ms can stutter
                // even above 30 FPS. Ignore a steady 30 on a faster display.
                if (onTime * 2 >= frames) misses = System.Math.Max(misses, longPresents);
                // A hitch every fifth frame never reaches the majority test.
                // Require at least three late presents in each of three windows.
                recurringWindows = misses >= 3 && misses * 10 >= frames ? recurringWindows + 1 : 0;
                slowWindows = slowFrames * 2 >= frames ? slowWindows + 1 : 0;
                healthyWindows = !hot && misses * 20 <= frames ? healthyWindows + 1 : 0;
                severeWindows = severeMisses * 2 >= frames ? severeWindows + 1 : 0;
                bool trim = Sustained || recurringWindows >= 3;
                bool resize = severeWindows >= 4;

                // If restoring detail immediately brings the stalls back, wait
                // longer before retrying. Count elapsed windows separately so
                // an isolated hitch cannot restart the entire cooldown.
                if (delayRemaining > 0) delayRemaining--;
                if (trialWindows > 0 && ((trim && !Heavy) || (resize && !Severe)))
                {
                    recoveryDelay = System.Math.Min(90, recoveryDelay * 2 + 15);
                    delayRemaining = recoveryDelay;
                    trialWindows = 0;
                }
                if (trialWindows > 0) trialWindows--;
                if (trim) Heavy = true;
                if (resize) Severe = true;
                if (delayRemaining == 0 && Severe && healthyWindows >= 7)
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
                elapsed = 0f;
                frames = onTime = longPresents = misses = slowFrames = severeMisses = 0;
            }
        }

        private struct Tile
        {
            internal Terrain terrain;
            internal float baseDistance, pixelError, previewTrees, previewDetails;
            internal float appliedBase, appliedError;
        }

        private readonly UniversalRenderPipelineAsset pipeline;
        private readonly Tile[] tiles;
        private readonly float savedLod, savedShadows, savedScale;
        private float appliedLod, appliedShadows, appliedScale;
        private bool heavy;

        internal AarisMobileWorldBudget(UniversalRenderPipelineAsset asset, Terrain[] terrain, bool preview = false)
        {
            pipeline = asset;
            savedLod = QualitySettings.lodBias;
            savedShadows = pipeline.shadowDistance;
            savedScale = appliedScale = pipeline.renderScale;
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
                if (preview)
                {
                    tiles[i].previewTrees = t.treeDistance;
                    tiles[i].previewDetails = t.detailObjectDistance;
                    t.treeDistance = Mathf.Min(tiles[i].previewTrees, HighTrees);
                    t.detailObjectDistance = Mathf.Min(tiles[i].previewDetails, HighDetails);
                }
                // Far terrain uses the pre-composited basemap. This is a
                // renderer setting and cannot change the sampled collision surface.
                tiles[i].appliedBase = t.basemapDistance = Mathf.Min(tiles[i].baseDistance, 150f);
                tiles[i].appliedError = t.heightmapPixelError = Mathf.Max(tiles[i].pixelError, 7f);
            }
        }

        internal void SetPressure(bool value)
        {
            if (heavy == value) return;
            heavy = value;
            // The first descent sees all four terrain tiles. Switch distant
            // patches to the baked colour and reduce tessellation only at
            // tier boundaries, without modifying the height/collision data.
            for (int i = 0; i < tiles.Length; i++)
            {
                ref Tile tile = ref tiles[i];
                Terrain terrain = tile.terrain;
                if (terrain == null) continue;
                if (Mathf.Approximately(terrain.basemapDistance, tile.appliedBase))
                    tile.appliedBase = terrain.basemapDistance = Mathf.Min(tile.baseDistance, heavy ? 72f : 150f);
                if (Mathf.Approximately(terrain.heightmapPixelError, tile.appliedError))
                    tile.appliedError = terrain.heightmapPixelError = Mathf.Max(tile.pixelError, heavy ? 12f : 7f);
            }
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

        internal void SetResolutionPressure(bool severe, bool flight)
        {
            float target = severe ? Mathf.Min(savedScale, .65f) :
                flight ? Mathf.Min(savedScale, .80f) : savedScale;
            if (target == appliedScale || pipeline == null ||
                !Mathf.Approximately(pipeline.renderScale, appliedScale)) return;
            pipeline.renderScale = appliedScale = target;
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
                if (tile.previewTrees > HighTrees && Mathf.Approximately(t.treeDistance, HighTrees))
                    t.treeDistance = tile.previewTrees;
                if (tile.previewDetails > HighDetails && Mathf.Approximately(t.detailObjectDistance, HighDetails))
                    t.detailObjectDistance = tile.previewDetails;
                if (Mathf.Approximately(t.basemapDistance, tile.appliedBase))
                    t.basemapDistance = tile.baseDistance;
                if (Mathf.Approximately(t.heightmapPixelError, tile.appliedError))
                    t.heightmapPixelError = tile.pixelError;
            }
        }
    }
}
