using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    // Only the build copy receives these records. Repainting a terrain
    // automatically changes its distant grass on the next scene build.
    public sealed class AarisDistantGrassBake : IProcessSceneWithReport
    {
        public int callbackOrder => 0;
        private const string MaterialPath = "Assets/AarisWorld/Generated/DistantGrass.mat";

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            if (report == null || report.summary.platform != BuildTarget.Android ||
                scene.path != AarisMatchLoading.WorldScenePath) return;
            Prepare(scene);
        }

        public static AarisDistantGrass Prepare(Scene scene)
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            if (!material || !material.enableInstancing || !material.shader)
                throw new BuildFailedException("Missing instanced distant grass material");
            var tiles = new List<AarisDistantGrass.Tile>();
            foreach (var root in scene.GetRootGameObjects())
            foreach (var terrain in root.GetComponentsInChildren<Terrain>())
            {
                var data = terrain.terrainData;
                if (!data || !terrain.drawTreesAndFoliage || data.detailResolution == 0) continue;
                var tile = Bake(terrain);
                if (tile.roots.Length != 0) tiles.Add(tile);
            }
            if (tiles.Count == 0) return null;
            var host = new GameObject("Aaris distant grass");
            SceneManager.MoveGameObjectToScene(host, scene);
            host.layer = tiles[0].terrain.gameObject.layer;
            var result = host.AddComponent<AarisDistantGrass>();
            result.Configure(tiles.ToArray(), material);
            return result;
        }

        private struct Candidate
        {
            public float x, z, elevation, width, height;
            public bool shrub, diagonal, alternate;
        }

        private static AarisDistantGrass.Tile Bake(Terrain terrain)
        {
            var data = terrain.terrainData;
            int columns = data.detailResolution / data.detailResolutionPerPatch;
            float step = data.size.x / columns;
            // The rolling cache covers up to seven patches each way.
            if (step < 12f || !Mathf.Approximately(data.size.x, data.size.z))
                throw new BuildFailedException("Unsupported distant grass patch size on " + terrain.name);
            var offsets = new int[columns * columns + 1];
            var roots = new List<byte>();
            var heightBands = new byte[columns * columns * 2];
            var scopePadding = new byte[columns * columns];
            const int cells = AarisDistantGrass.Cells;
            var best = new Candidate[cells * cells];
            var prototypes = data.detailPrototypes;
            var extents = new Vector2[prototypes.Length];
            var alternate = new bool[prototypes.Length];
            var shrub = new bool[prototypes.Length];
            var diagonal = new bool[prototypes.Length];
            for (int i = 0; i < prototypes.Length; ++i)
            {
                var p = prototypes[i];
                if (!p.useInstancing || !p.prototype) continue;
                string name = p.prototype.name;
                // Each pair shares a shape code. The high width bit picks
                // dry grass, bare branches or heather within that pair.
                bool heather = name.StartsWith("Heather_", StringComparison.Ordinal);
                bool twig = name == "Bush_Twig";
                alternate[i] = name.StartsWith("GrassDry_", StringComparison.Ordinal) ||
                    name.StartsWith("BushDry_", StringComparison.Ordinal) || twig || heather;
                diagonal[i] = name == "Bush_Red" || heather;
                shrub[i] = name.StartsWith("Bush_", StringComparison.Ordinal) ||
                    name.StartsWith("BushDry_", StringComparison.Ordinal) ||
                    name.StartsWith("Fern_", StringComparison.Ordinal) ||
                    heather || name == "Shrub";
                if (!shrub[i] && !alternate[i] && !name.StartsWith("Grass_", StringComparison.Ordinal)) continue;
                var filter = p.prototype.GetComponentInChildren<MeshFilter>();
                if (!filter || !filter.sharedMesh) continue;
                Bounds bounds = filter.sharedMesh.bounds;
                extents[i] = new Vector2(Mathf.Max(bounds.size.x, bounds.size.z), bounds.max.y);
                // Mesh bounds include empty space on the cutout cards.
                // Account for the sparser leaf coverage of dry branches.
                if (shrub[i] && alternate[i] && !twig && !heather) extents[i] *= .52f;
                else if (name == "Bush_A" || name == "Bush_B") extents[i].x *= .74f;
            }

            for (int z = 0; z < columns; ++z)
            for (int x = 0; x < columns; ++x)
            {
                Array.Clear(best, 0, best.Length);
                for (int layer = 0; layer < prototypes.Length; ++layer)
                {
                    Vector2 size = extents[layer];
                    if (size.y <= 0f) continue;
                    var instances = data.ComputeDetailInstanceTransforms(x, z, layer,
                        terrain.detailObjectDensity, out _);
                    foreach (var instance in instances)
                    {
                        // Use a real root, never the centroid of a cell that
                        // could include a road, a path or a cleared doorway.
                        float u = Mathf.Clamp01(instance.posX / step - x);
                        float v = Mathf.Clamp01(instance.posZ / step - z);
                        int index = Mathf.Min(cells - 1, (int)(u * cells)) +
                            cells * Mathf.Min(cells - 1, (int)(v * cells));
                        float height = size.y * instance.scaleY;
                        if (height <= best[index].height) continue;
                        best[index] = new Candidate { x = u, z = v, elevation = instance.posY,
                            width = size.x * instance.scaleXZ, height = height,
                            shrub = shrub[layer], diagonal = diagonal[layer], alternate = alternate[layer] };
                    }
                }

                int band = (z * columns + x) * 2;
                heightBands[band] = byte.MaxValue;
                float radiusSq = 0f;
                foreach (Candidate root in best)
                {
                    if (root.height <= 0f) continue;
                    int elevation = Mathf.RoundToInt(Mathf.Clamp01(root.elevation / data.size.y) * 65535f);
                    roots.Add((byte)Mathf.Min(255, (int)(256f * root.x)));
                    roots.Add((byte)Mathf.Min(255, (int)(256f * root.z)));
                    roots.Add((byte)(elevation & 255));
                    byte high = (byte)(elevation >> 8);
                    roots.Add(high);
                    heightBands[band] = Math.Min(heightBands[band], high);
                    heightBands[band + 1] = Math.Max(heightBands[band + 1], high);
                    // Keep the six-byte record and one representative per cell.
                    // The high bits select the silhouette and its colour family.
                    float span = root.shrub ? 6.4f : 1.6f;
                    int width = Mathf.Clamp(Mathf.RoundToInt(root.width * (127f / span)), 1, 127);
                    int height = root.shrub
                        ? 128 | (root.diagonal ? 64 : 0) | Mathf.Clamp(Mathf.RoundToInt(root.height * 20f), 1, 63)
                        : Mathf.Clamp(Mathf.RoundToInt(root.height * (127f / .72f)), 1, 127);
                    roots.Add((byte)(width | (root.alternate ? 128 : 0)));
                    roots.Add((byte)height);
                    // Bound the decoded sizes used by Fill, including quantization.
                    float reach = width * (span / 127f) * .55f;
                    float rise = root.shrub ? (height & 63) * .05f : height * (.72f / 127f);
                    radiusSq = Mathf.Max(radiusSq, reach * reach + rise * rise);
                }
                // The original 4 m box already contains even the largest shrub
                // on each axis. Retain it when the sphere would be larger.
                scopePadding[band / 2] = (byte)Mathf.Min(128,
                    Mathf.CeilToInt((Mathf.Sqrt(radiusSq) + .02f) * 32f));
                offsets[z * columns + x + 1] = roots.Count;
            }
            Debug.Log($"AARIS_DISTANT_GRASS {terrain.name} roots={roots.Count / AarisDistantGrass.RootBytes} " +
                $"bytes={roots.Count + offsets.Length * sizeof(int) + heightBands.Length + scopePadding.Length}");
            return new AarisDistantGrass.Tile { terrain = terrain, columns = columns,
                patchSize = step, height = data.size.y, offsets = offsets, roots = roots.ToArray(), heightBands = heightBands, scopePadding = scopePadding };
        }
    }
}
