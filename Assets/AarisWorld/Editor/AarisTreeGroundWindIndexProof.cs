#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Pure byte proof for tree-grounding's dependent forest-rustle index.
    /// Reads the existing saved index and native tree placements; never writes,
    /// imports, saves, instantiates, renders or changes any Unity object.
    /// </summary>
    public static class AarisTreeGroundWindIndexProof
    {
        public const string IndexPath = "Assets/Resources/SFX/forest_rustle_trees.bytes";
        const string TreeFolder = "Assets/TerrainDemoScene_URP/Prefabs/Trees/";
        const string ProducerPath = "Assets/AarisWorld/Editor/AarisWindTreeIndexBaker.cs";
        // The exact observed producer whose ordering and codec are reproduced below.
        const string ProducerHash = "0006798cacb15660f3b52ec9821f7efc0ac6a64e2920074bc338873c21e1fc3c";
        const int HeaderBytes = 14, RecordBytes = 12;

        [Serializable] public sealed class Result
        {
            public string path, beforeHash, afterHash, metaHash, producerHash;
            [NonSerialized] public byte[] beforeBytes, afterBytes;
            public int changedYRecords, changedTreeInstances, treeRecords, byteCount;
            public int[] changedRecordIndices;
            public string[] changedTreeIdentities;
            public bool originalMatchesSaved, identityOrderUnchanged, onlyYRecordBytesChange;
        }

        sealed class Emitter
        {
            internal string identity;
            internal Vector3 position;
            internal byte height, spread;
            internal Emitter(string identity, Vector3 position, float height, float spread)
            {
                this.identity = identity; this.position = position;
                this.height = (byte)Mathf.RoundToInt(16f * Mathf.Clamp(height, 2f, 7.5f));
                this.spread = (byte)Mathf.RoundToInt(255f * Mathf.Clamp(spread, 0.45f, 1f));
            }
        }

        struct Grid
        {
            internal int left, bottom, width, depth, cells;
            internal int Key(Emitter value) => checked((AarisWindTreeIndex.Cell(value.position.z) - bottom) * width +
                AarisWindTreeIndex.Cell(value.position.x) - left);
        }

        public static Result Prepare(Terrain[] terrains, Dictionary<TerrainData, TreeInstance[]> proposed)
        {
            Need(terrains != null && terrains.Length == 4 && proposed != null, "FOUR_NATIVE_TERRAINS_AND_CANDIDATES_REQUIRED");
            Need(BitConverter.IsLittleEndian, "LITTLE_ENDIAN_WIND_INDEX_REQUIRED");
            Need(!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling && !EditorApplication.isUpdating,
                "EDITOR_BUSY");
            Need(File.Exists(Absolute(ProducerPath)) && Hash(File.ReadAllBytes(Absolute(ProducerPath))) == ProducerHash,
                "WIND_INDEX_PRODUCER_REQUIRES_REVIEW");
            Need(File.Exists(Absolute(IndexPath)) && File.Exists(Absolute(IndexPath + ".meta")), "SAVED_WIND_INDEX_REQUIRED");
            byte[] saved = File.ReadAllBytes(Absolute(IndexPath));
            string metaHash = Hash(File.ReadAllBytes(Absolute(IndexPath + ".meta")));
            var dataSeen = new HashSet<TerrainData>();
            var identities = new HashSet<string>(StringComparer.Ordinal);
            var moved = new HashSet<string>(StringComparer.Ordinal);
            var original = new List<Emitter>();
            var candidate = new List<Emitter>();
            Need(terrains.All(value => value != null && value.terrainData != null), "MISSING_NATIVE_TERRAIN");
            Terrain[] orderedTerrains = terrains.OrderBy(value => value.name, StringComparer.Ordinal).ToArray();
            Need(orderedTerrains.Select(value => value.name).Distinct(StringComparer.Ordinal).Count() == 4,
                "AMBIGUOUS_TERRAIN_ORDER");
            foreach (Terrain tile in orderedTerrains)
            {
                TerrainData data = tile.terrainData;
                Need(tile.drawTreesAndFoliage && dataSeen.Add(data), "DUPLICATE_OR_DISABLED_NATIVE_TERRAIN");
                string path = AssetDatabase.GetAssetPath(data);
                string guid = AssetDatabase.AssetPathToGUID(path);
                Need(!string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(guid), "SAVED_TERRAIN_IDENTITY_REQUIRED");
                Vector3 origin = tile.GetPosition(), size = data.size;
                Need(Finite(origin) && Finite(size) && size.x > 0 && size.y > 0 && size.z > 0, "INVALID_TERRAIN_EXTENT");
                TreeInstance[] before = data.treeInstances;
                TreeInstance[] after = proposed.TryGetValue(data, out TreeInstance[] replacement) ? replacement : before;
                Need(after != null && before.Length == after.Length, "TREE_COUNT_CHANGED");
                TreePrototype[] prototypes = data.treePrototypes;
                var crowns = new LODGroup[prototypes.Length];
                for (int index = 0; index < prototypes.Length; index++)
                {
                    GameObject prefab = prototypes[index].prefab;
                    if (prefab == null || !AssetDatabase.GetAssetPath(prefab).StartsWith(TreeFolder, StringComparison.Ordinal)) continue;
                    crowns[index] = prefab.GetComponent<LODGroup>();
                    Need(crowns[index] != null, "MISSING_TREE_LODGROUP " + prefab.name);
                }
                for (int index = 0; index < before.Length; index++)
                {
                    TreeInstance a = before[index], b = after[index];
                    Need(SameExceptY(a, b), "NON_Y_TREE_DATA_CHANGED " + path + ":" + index);
                    Need(Finite(a.position) && Finite(b.position), "NONFINITE_TREE_POSITION");
                    bool changed = FloatBits(a.position.y) != FloatBits(b.position.y);
                    Need(!changed || (b.position.y < a.position.y && b.position.y >= 0f && b.position.y <= 1f),
                        "ONLY_DOWNWARD_NORMALIZED_Y_ALLOWED");
                    LODGroup crown = (uint)a.prototypeIndex < (uint)crowns.Length ? crowns[a.prototypeIndex] : null;
                    if (crown == null)
                    {
                        Need(!changed, "NON_WIND_TREE_PLACEMENT_CHANGED");
                        continue;
                    }
                    string identity = guid + ":" + index.ToString(CultureInfo.InvariantCulture);
                    Need(identities.Add(identity), "DUPLICATE_TREE_IDENTITY");
                    Vector3 oldPosition = origin + Vector3.Scale(a.position, size);
                    Vector3 newPosition = origin + Vector3.Scale(b.position, size);
                    float height = crown.localReferencePoint.y * Mathf.Abs(a.heightScale) * 0.82f;
                    float spread = 0.64f * Mathf.Abs(a.widthScale) + 0.16f;
                    Need(Finite(oldPosition) && Finite(newPosition) && Finite(height) && Finite(spread), "NONFINITE_WIND_EMITTER");
                    original.Add(new Emitter(identity, oldPosition, height, spread));
                    candidate.Add(new Emitter(identity, newPosition, height, spread));
                    if (changed) moved.Add(identity);
                }
            }
            Need(proposed.Keys.All(data => data != null && dataSeen.Contains(data)), "UNMATCHED_CANDIDATE_TERRAIN");
            Need(original.Count > 0 && original.Count <= ushort.MaxValue, "INVALID_WIND_TREE_COUNT");
            Grid grid = MakeGrid(original);
            Emitter[] beforeOrdered = Order(original, grid), afterOrdered = Order(candidate, grid);
            Need(beforeOrdered.Select(value => value.identity).SequenceEqual(afterOrdered.Select(value => value.identity)),
                "Y_CHANGE_REORDERS_WIND_RECORD_IDENTITIES");
            byte[] expectedBefore = Encode(beforeOrdered, grid);
            Need(saved.SequenceEqual(expectedBefore), "SAVED_WIND_INDEX_IS_NOT_CURRENT_CANONICAL_BASELINE");
            byte[] expectedAfter = Encode(afterOrdered, grid);
            Need(expectedAfter.Length == saved.Length, "WIND_INDEX_LENGTH_CHANGED");
            int recordsStart = checked(HeaderBytes + 2 * (grid.cells + 1));
            var changedIndices = new List<int>();
            var changedIdentities = new List<string>();
            for (int record = 0; record < beforeOrdered.Length; record++)
            {
                int start = checked(recordsStart + record * RecordBytes);
                short a = BitConverter.ToInt16(saved, start + 8), b = BitConverter.ToInt16(expectedAfter, start + 8);
                if (a != b)
                {
                    Need(moved.Contains(beforeOrdered[record].identity) && b <= a, "UNREQUESTED_WIND_RECORD_Y_CHANGE");
                    changedIndices.Add(record); changedIdentities.Add(beforeOrdered[record].identity);
                }
            }
            for (int index = 0; index < saved.Length; index++)
            {
                if (saved[index] == expectedAfter[index]) continue;
                Need(index >= recordsStart, "WIND_HEADER_OR_CELL_OFFSETS_CHANGED");
                int offset = (index - recordsStart) % RecordBytes;
                Need(offset == 8 || offset == 9, "NON_Y_WIND_RECORD_BYTE_CHANGED");
            }
            Need(File.ReadAllBytes(Absolute(IndexPath)).SequenceEqual(saved) &&
                Hash(File.ReadAllBytes(Absolute(IndexPath + ".meta"))) == metaHash &&
                Hash(File.ReadAllBytes(Absolute(ProducerPath))) == ProducerHash, "WIND_SOURCE_CHANGED_DURING_PROOF");
            return new Result { path = IndexPath, beforeBytes = saved, afterBytes = expectedAfter,
                beforeHash = Hash(saved), afterHash = Hash(expectedAfter), metaHash = metaHash, producerHash = ProducerHash,
                changedYRecords = changedIndices.Count, changedTreeInstances = moved.Count, treeRecords = beforeOrdered.Length,
                byteCount = saved.Length, changedRecordIndices = changedIndices.ToArray(), changedTreeIdentities = changedIdentities.ToArray(),
                originalMatchesSaved = true, identityOrderUnchanged = true, onlyYRecordBytesChange = true };
        }

        static Grid MakeGrid(List<Emitter> emitters)
        {
            int left = emitters.Min(value => AarisWindTreeIndex.Cell(value.position.x));
            int bottom = emitters.Min(value => AarisWindTreeIndex.Cell(value.position.z));
            int width = checked(emitters.Max(value => AarisWindTreeIndex.Cell(value.position.x)) - left + 1);
            int depth = checked(emitters.Max(value => AarisWindTreeIndex.Cell(value.position.z)) - bottom + 1);
            Need(left >= short.MinValue && left <= short.MaxValue && bottom >= short.MinValue && bottom <= short.MaxValue &&
                width > 0 && width <= ushort.MaxValue && depth > 0 && depth <= ushort.MaxValue, "WIND_GRID_FORMAT_OVERFLOW");
            int cells = checked(width * depth);
            Need(cells <= 65536, "WIND_GRID_EXCEEDS_BOUNDED_WORLD");
            return new Grid { left = left, bottom = bottom, width = width, depth = depth, cells = cells };
        }

        static Emitter[] Order(List<Emitter> values, Grid grid)
        {
            Emitter[] ordered = values.OrderBy(value => grid.Key(value)).ThenBy(value => value.position.x)
                .ThenBy(value => value.position.z).ThenBy(value => value.position.y)
                .ThenBy(value => value.height).ThenBy(value => value.spread).ToArray();
            for (int index = 1; index < ordered.Length; index++)
            {
                Emitter a = ordered[index - 1], b = ordered[index];
                bool tie = grid.Key(a) == grid.Key(b) && a.position.x.CompareTo(b.position.x) == 0 &&
                    a.position.z.CompareTo(b.position.z) == 0 && a.position.y.CompareTo(b.position.y) == 0 &&
                    a.height == b.height && a.spread == b.spread;
                Need(!tie, "AMBIGUOUS_IDENTICAL_WIND_RECORDS");
            }
            return ordered;
        }

        static byte[] Encode(Emitter[] ordered, Grid grid)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(AarisWindTreeIndex.Signature);
                writer.Write(checked((short)grid.left)); writer.Write(checked((short)grid.bottom));
                writer.Write(checked((ushort)grid.width)); writer.Write(checked((ushort)grid.depth));
                writer.Write(checked((ushort)ordered.Length));
                int next = 0;
                for (int cell = 0; cell < grid.cells; cell++)
                {
                    writer.Write(checked((ushort)next));
                    while (next < ordered.Length && grid.Key(ordered[next]) == cell) next++;
                }
                writer.Write(checked((ushort)next));
                Need(next == ordered.Length, "WIND_RECORD_OUTSIDE_GRID");
                foreach (Emitter value in ordered)
                {
                    writer.Write(value.position.x); writer.Write(value.position.z);
                    writer.Write(checked((short)Mathf.RoundToInt(value.position.y * 16f)));
                    writer.Write(value.height); writer.Write(value.spread);
                }
                writer.Flush(); return stream.ToArray();
            }
        }

        static bool SameExceptY(TreeInstance a, TreeInstance b) =>
            FloatBits(a.position.x) == FloatBits(b.position.x) && FloatBits(a.position.z) == FloatBits(b.position.z) &&
            FloatBits(a.widthScale) == FloatBits(b.widthScale) && FloatBits(a.heightScale) == FloatBits(b.heightScale) &&
            FloatBits(a.rotation) == FloatBits(b.rotation) && a.prototypeIndex == b.prototypeIndex &&
            SameColor(a.color, b.color) && SameColor(a.lightmapColor, b.lightmapColor);
        static bool SameColor(Color32 a, Color32 b) => a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a;
        static int FloatBits(float value) => BitConverter.ToInt32(BitConverter.GetBytes(value), 0);
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
        static string Absolute(string path) => Path.GetFullPath(Path.Combine(Application.dataPath, "..", path));
        static string Hash(byte[] bytes) { using (SHA256 sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        static void Need(bool condition, string reason) { if (!condition) throw new InvalidOperationException(reason); }
    }
}
#endif
