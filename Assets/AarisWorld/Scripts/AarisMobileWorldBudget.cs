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
            private float elapsed;
            private int frames, misses, severeMisses, slowWindows, severeWindows, healthyWindows;
            internal bool Severe { get; private set; }
            internal bool Heavy { get; private set; }

            internal void ResetWindow()
            {
                elapsed = 0f;
                frames = misses = severeMisses = slowWindows = severeWindows = healthyWindows = 0;
            }

            // Count missed frames rather than averaging duration. One loading
            // hitch must not select a lower tier. Ignore pause/resume gaps.
            internal void Observe(float dt)
            {
                if (!(dt > 0f && dt < 1f)) { ResetWindow(); return; }
                elapsed += dt;
                frames++;
                if (dt > .045f) misses++;
                if (dt > .065f) severeMisses++;
                if (elapsed < 1f || frames < 6) return;
                slowWindows = misses * 2 >= frames ? slowWindows + 1 : 0;
                healthyWindows = misses * 20 <= frames ? healthyWindows + 1 : 0;
                severeWindows = severeMisses * 2 >= frames ? severeWindows + 1 : 0;
                // At 9-10 FPS, first remove overdraw and the caster pass.
                // Only resize once if the lighter scene still misses badly.
                if (severeWindows >= 4) Severe = true;
                else if (healthyWindows >= 7) Severe = false;
                if (slowWindows >= 2) Heavy = true;
                else if (healthyWindows >= 10) Heavy = false;
                elapsed = 0f;
                frames = misses = severeMisses = 0;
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
