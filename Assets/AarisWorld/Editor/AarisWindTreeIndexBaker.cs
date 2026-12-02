#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    // Run in batch mode on a hydrated project whenever the terrain tree layout
    // changes. Asset references are resolved by Unity, including native casts.
    public static class AarisWindTreeIndexBaker
    {
        private const string ScenePath = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        private const string TreeFolder = "Assets/TerrainDemoScene_URP/Prefabs/Trees/";
        private const string AssetPath = "Assets/Resources/SFX/forest_rustle_trees.bytes";

        private readonly struct Emitter
        {
            internal readonly Vector3 position;
            internal readonly byte height, spread;

            internal Emitter(Vector3 position, float height, float spread)
            {
                this.position = position;
                this.height = (byte)Mathf.RoundToInt(16f * Mathf.Clamp(height, 2f, 7.5f));
                this.spread = (byte)Mathf.RoundToInt(255f * Mathf.Clamp(spread, 0.45f, 1f));
            }
        }

        public static void Build()
        {
            Scene scene = SceneManager.GetSceneByPath(ScenePath);
            bool opened = !scene.isLoaded;
            if (opened) scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Additive);
            try
            {
                Terrain[] tiles = scene.GetRootGameObjects()
                    .SelectMany(root => root.GetComponentsInChildren<Terrain>())
                    .Where(tile => tile.terrainData != null && tile.drawTreesAndFoliage)
                    .OrderBy(tile => tile.name, StringComparer.Ordinal).ToArray();
                var emitters = new List<Emitter>();
                foreach (Terrain tile in tiles)
                    AddPaintedTrees(tile, emitters);
                if (emitters.Count == 0) throw new InvalidOperationException("No authored wind trees found.");
                Write(emitters);
            }
            finally
            {
                if (opened) EditorSceneManager.CloseScene(scene, true);
            }
        }

        private static void AddPaintedTrees(Terrain tile, List<Emitter> emitters)
        {
            TerrainData terrain = tile.terrainData;
            TreePrototype[] prototypes = terrain.treePrototypes;
            LODGroup[] crowns = new LODGroup[prototypes.Length];
            for (int i = 0; i < prototypes.Length; i++)
            {
                GameObject prefab = prototypes[i].prefab;
                if (prefab == null || !AssetDatabase.GetAssetPath(prefab)
                    .StartsWith(TreeFolder, StringComparison.Ordinal))
                    continue;
                crowns[i] = prefab.GetComponent<LODGroup>();
                if (crowns[i] == null)
                    throw new InvalidOperationException("Missing tree LODGroup on " + prefab.name);
            }

            Vector3 origin = tile.GetPosition();
            Vector3 size = terrain.size;
            foreach (TreeInstance tree in terrain.treeInstances)
            {
                if ((uint)tree.prototypeIndex >= (uint)crowns.Length) continue;
                LODGroup crown = crowns[tree.prototypeIndex];
                if (crown == null) continue;
                Vector3 position = origin + Vector3.Scale(tree.position, size);
                float crownHeight = crown.localReferencePoint.y * Mathf.Abs(tree.heightScale) * 0.82f;
                float spread = 0.64f * Mathf.Abs(tree.widthScale) + 0.16f;
                emitters.Add(new Emitter(position, crownHeight, spread));
            }
        }

        private static void Write(List<Emitter> emitters)
        {
            int left = emitters.Min(e => AarisWindTreeIndex.Cell(e.position.x));
            int bottom = emitters.Min(e => AarisWindTreeIndex.Cell(e.position.z));
            int width = emitters.Max(e => AarisWindTreeIndex.Cell(e.position.x)) - left + 1;
            int depth = emitters.Max(e => AarisWindTreeIndex.Cell(e.position.z)) - bottom + 1;
            int cells = checked(width * depth);
            int Key(Emitter e) => (AarisWindTreeIndex.Cell(e.position.z) - bottom) * width
                + AarisWindTreeIndex.Cell(e.position.x) - left;

            // Stable ordering makes the asset byte-identical for repeated bakes.
            Emitter[] ordered = emitters.OrderBy(Key).ThenBy(e => e.position.x)
                .ThenBy(e => e.position.z).ThenBy(e => e.position.y)
                .ThenBy(e => e.height).ThenBy(e => e.spread).ToArray();
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(AarisWindTreeIndex.Signature);
            writer.Write(checked((short)left));
            writer.Write(checked((short)bottom));
            writer.Write(checked((ushort)width));
            writer.Write(checked((ushort)depth));
            writer.Write(checked((ushort)ordered.Length));
            int next = 0;
            for (int cell = 0; cell < cells; cell++)
            {
                writer.Write((ushort)next);
                while (next < ordered.Length && Key(ordered[next]) == cell) next++;
            }
            writer.Write((ushort)next);
            foreach (Emitter e in ordered)
            {
                writer.Write(e.position.x);
                writer.Write(e.position.z);
                writer.Write(checked((short)Mathf.RoundToInt(e.position.y * 16f)));
                writer.Write(e.height);
                writer.Write(e.spread);
            }
            writer.Flush();
            byte[] bytes = stream.ToArray();
            File.WriteAllBytes(AssetPath, bytes);
            AssetDatabase.ImportAsset(AssetPath, ImportAssetOptions.ForceSynchronousImport);
            if (AarisWindTreeIndex.Read(AssetDatabase.LoadAssetAtPath<TextAsset>(AssetPath)) == null)
                throw new InvalidOperationException("Wind tree index did not round-trip.");
            Debug.Log("AARIS_WIND_TREE_INDEX trees=" + ordered.Length + " width=" + width +
                " depth=" + depth + " bytes=" + bytes.Length);
        }
    }
}
#endif
