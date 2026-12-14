using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Aaris.MapReview
{
    // A fixed world target for the match avoids repeated render-target allocations.
    // The pressure step only touches caster range and LOD. UI stays at display size.
    internal sealed class AarisMobileWorldBudget
    {
        internal const float WideTrees = 360f;
        internal const float WideDetails = 48f;

        internal struct Pressure
        {
            private float elapsed;
            private int frames, misses, slowWindows, healthyWindows;
            internal bool Heavy { get; private set; }

            internal void ResetWindow()
            {
                elapsed = 0f;
                frames = misses = slowWindows = healthyWindows = 0;
            }

            // Count missed frames rather than averaging duration. One loading
            // hitch must not select a lower tier. Ignore pause/resume gaps.
            internal void Observe(float dt)
            {
                if (!(dt > 0f && dt < 1f)) { ResetWindow(); return; }
                elapsed += dt;
                frames++;
                if (dt > .045f) misses++;
                if (elapsed < 1f || frames < 6) return;
                slowWindows = misses * 2 >= frames ? slowWindows + 1 : 0;
                healthyWindows = misses * 20 <= frames ? healthyWindows + 1 : 0;
                if (slowWindows >= 2) Heavy = true;
                else if (healthyWindows >= 10) Heavy = false;
                elapsed = 0f;
                frames = misses = 0;
            }
        }

        private struct Tile
        {
            internal Terrain terrain;
            internal float baseDistance, pixelError;
        }

        private readonly UniversalRenderPipelineAsset pipeline;
        private readonly Tile[] tiles;
        private readonly float savedLod, savedShadows;
        private float appliedLod, appliedShadows;
        private bool heavy;

        internal AarisMobileWorldBudget(UniversalRenderPipelineAsset asset, Terrain[] terrain)
        {
            pipeline = asset;
            savedLod = QualitySettings.lodBias;
            savedShadows = pipeline.shadowDistance;
            appliedLod = Mathf.Min(savedLod, .68f);
            appliedShadows = Mathf.Min(savedShadows, 48f);
            QualitySettings.lodBias = appliedLod;
            pipeline.shadowDistance = appliedShadows;

            tiles = new Tile[terrain.Length];
            for (int i = 0; i < tiles.Length; i++)
            {
                Terrain t = terrain[i];
                if (t == null) continue;
                tiles[i] = new Tile { terrain = t, baseDistance = t.basemapDistance, pixelError = t.heightmapPixelError };
                // Far terrain uses the pre-composited basemap. This is a
                // renderer setting and cannot change the sampled collision surface.
                t.basemapDistance = Mathf.Min(tiles[i].baseDistance, 150f);
                t.heightmapPixelError = Mathf.Max(tiles[i].pixelError, 7f);
            }
        }

        internal void SetPressure(bool value)
        {
            if (heavy == value) return;
            heavy = value;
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

        internal void Restore()
        {
            if (Mathf.Approximately(QualitySettings.lodBias, appliedLod)) QualitySettings.lodBias = savedLod;
            if (pipeline != null && Mathf.Approximately(pipeline.shadowDistance, appliedShadows))
                pipeline.shadowDistance = savedShadows;
            foreach (Tile tile in tiles)
            {
                Terrain t = tile.terrain;
                if (t == null) continue;
                if (Mathf.Approximately(t.basemapDistance, Mathf.Min(tile.baseDistance, 150f)))
                    t.basemapDistance = tile.baseDistance;
                if (Mathf.Approximately(t.heightmapPixelError, Mathf.Max(tile.pixelError, 7f)))
                    t.heightmapPixelError = tile.pixelError;
            }
        }
    }
}
