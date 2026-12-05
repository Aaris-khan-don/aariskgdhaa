#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using Unity.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Offline native control-map variation. Never changes layers, group weights, heights,
    /// vegetation, geometry, materials or runtime shaders. Every proposed write is first
    /// round-tripped on an unsaved TerrainData clone and checked at the stored byte level.
    /// </summary>
    public static class AarisTerrainCohesionBaker
    {
        const string Main = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string Work = "/tmp/aaris-environment-visual/terrain-cohesion";
        const string SteepSoilRecipe = "steep-soil-v1";
        static string WorkFor(bool steepSoilOnly) => steepSoilOnly ? Work + "/" + SteepSoilRecipe : Work;
        const float ByteScale = 1f / 255f;
        const float QuantizationTolerance = .00001f;
        static bool busy;

        [Serializable] public sealed class Request
        {
            public string expectedSourceFingerprint;
            // These must be copied from the observed native inventory, never inferred indices.
            public string primaryGrassGuid, secondaryGrassGuid, soilGuid, rockGuid;
            public float maximumSecondaryGrassShare = .58f;
            public float maximumSoilShare = .26f;
            public float maximumRockShare = .68f;
            public float rockSlopeStart = 28f, rockSlopeEnd = 52f;
            public float roadKeepMetres = 1.5f, roadFeatherMetres = 4f;
            public float edgeFeatherMetres = 10f;
            // Separate opt-in follow-up: existing broad grass/soil variation is not repeated.
            public bool steepSoilOnly;
            public float steepSoilSlopeStart = 35f, steepSoilSlopeEnd = 55f;
            public float maximumSteepSoilShare = .60f;
        }
        [Serializable] public sealed class Layer
        {
            public int index, group;
            public string guid, path, dependencyHash;
            public double mean;
            public float maximum;
        }
        [Serializable] public sealed class Tile
        {
            public string name, path, guid, fileHash, metaHash, invariantHash, alphaHash, candidateHash, savedHash;
            public Vector3 origin, size;
            public int width, height, layers, controlTextures;
            public string[] controlFormats;
            public Layer[] slots;
            public float maximumQuantizationError;
            public int minByteSum = int.MaxValue, maxByteSum;
            public long nonUnitBytePixels, changedPixels, protectedPixels, candidateByteTransfers;
            public long secondaryGrassPixels, soilPixels, rockPixels;
            public int[] grassIndices;
            public int soilIndex = -1, rockIndex = -1;
            public bool grassExchangeAvailable, soilTransferAvailable, rockTransferAvailable;
            public bool cloneRoundTripPassed, nativeReadbackPassed, steepSoilScopePassed;
            public float minimumChangedSlope = 90f, maximumChangedSlope;
        }
        [Serializable] public sealed class Report
        {
            public string status, reason, observedUtc, sourceFingerprint, requestFingerprint, previewFingerprint, backupFolder;
            public string recipe;
            public string scope = "Native TerrainData control bytes only; no extra layers, control groups, shader samples, geometry or runtime scripts. Device FPS is not measured by this bake.";
            public string sceneHash;
            public Tile[] tiles;
            public int protectedSurfaceMeshes, protectedSurfaceTriangles;
            public long changedPixels;
            public bool scenesUnchanged, heightsTreesDetailsLayersUnchanged, packedGroupByteSumsUnchanged;
        }
        [Serializable] sealed class TreeArray { public TreeInstance[] values; }
        sealed class Footprint
        {
            internal string path, dependency, transform;
            internal Vector3[] positions;
            internal int[] indices;
        }
        sealed class Context
        {
            internal Scene scene;
            internal Terrain[] terrains;
            internal Footprint[] footprints;
            internal Context()
            {
                Check(!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling && !StaticOcclusionCulling.isRunning, "EDITOR_BUSY");
                for (int i = 0; i < SceneManager.sceneCount; i++) Check(!SceneManager.GetSceneAt(i).isDirty, "PRESERVE_UNSAVED_SCENE");
                scene = SceneManager.GetSceneByPath(Main);
                Check(scene.IsValid() && scene.isLoaded, "OPEN_SAVED_NATIVE_MAIN_SCENE");
                terrains = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Terrain>(true))
                    .OrderBy(t => AssetDatabase.GetAssetPath(t.terrainData), StringComparer.Ordinal).ToArray();
                Check(terrains.Length == 4 && terrains.Select(t => t.terrainData).Distinct().Count() == 4, "EXPECTED_FOUR_DISTINCT_TERRAINS");
                foreach (Terrain terrain in terrains)
                {
                    TerrainData data = terrain.terrainData;
                    Check(data != null && !EditorUtility.IsDirty(data) && data.alphamapTextures.All(t => !EditorUtility.IsDirty(t)), "PRESERVE_DIRTY_TERRAIN");
                    string path = AssetDatabase.GetAssetPath(data);
                    Check(File.Exists(path) && File.Exists(path + ".meta"), "NATIVE_TERRAIN_ASSET_REQUIRED");
                    Check(data.alphamapTextures.All(t => AssetDatabase.GetAssetPath(t) == path), "CONTROL_TEXTURE_NOT_EMBEDDED");
                    Check(Quaternion.Angle(terrain.transform.rotation, Quaternion.identity) < .001f && Vector3.Distance(terrain.transform.lossyScale, Vector3.one) < .001f, "UNSUPPORTED_TERRAIN_TRANSFORM");
                    Check(terrain.GetComponent<TerrainCollider>()?.terrainData == data, "TERRAIN_COLLIDER_MISMATCH");
                    Check(data.terrainLayers.Length == data.alphamapLayers && data.terrainLayers.All(l => l != null && !EditorUtility.IsDirty(l)), "PRESERVE_NATIVE_LAYER_ORDER");
                    Check(data.alphamapLayers > 4, "DENSITY_OR_HEIGHT_BLEND_NEEDS_SEPARATE_REVIEW");
                }
                footprints = SurfaceFootprints(scene);
                Check(footprints.Select(f => f.path).Distinct(StringComparer.Ordinal).Count(p =>
                    System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(p), @"^Road_\d{2}\.asset$")) == 39, "EXPECTED_39_NATIVE_ROAD_FOOTPRINTS");
            }
        }
        static void Check(bool ok, string message)
        { if (!ok) throw new InvalidOperationException("AARIS_TERRAIN_COHESION_" + message); }
        static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        static string Hash(byte[] bytes) { using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(bytes)); }
        static string HashText(string text) => Hash(Encoding.UTF8.GetBytes(text));
        static string HashFile(string path) { using (var sha = SHA256.Create()) using (var stream = File.OpenRead(path)) return Hex(sha.ComputeHash(stream)); }
        static string GuidOf(Object value) => value == null ? "null" : AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(value));
        static string F(float value) => value.ToString("R", CultureInfo.InvariantCulture);
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static string HashArray(Array values)
        {
            using (var sha = SHA256.Create())
            {
                int length = Buffer.ByteLength(values); var buffer = new byte[Math.Min(65536, Math.Max(1, length))];
                for (int start = 0; start < length; start += buffer.Length)
                {
                    int count = Math.Min(buffer.Length, length - start);
                    Buffer.BlockCopy(values, start, buffer, 0, count); sha.TransformBlock(buffer, 0, count, buffer, 0);
                }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0); return Hex(sha.Hash);
            }
        }
        static void Write(string name, Report report)
        {
            string folder = WorkFor(report.recipe == SteepSoilRecipe);
            Directory.CreateDirectory(folder); File.WriteAllText(Path.Combine(folder, name), JsonUtility.ToJson(report, true));
        }
        static string Invariants(TerrainData data)
        {
            var text = new StringBuilder();
            text.AppendLine(HashArray(data.GetHeights(0, 0, data.heightmapResolution, data.heightmapResolution)));
            text.AppendLine(HashArray(data.GetHoles(0, 0, data.holesResolution, data.holesResolution)));
            text.AppendLine(JsonUtility.ToJson(new TreeArray { values = data.treeInstances }));
            foreach (TreePrototype p in data.treePrototypes) text.AppendLine(GuidOf(p.prefab) + "|" + F(p.bendFactor) + "|" + p.navMeshLod);
            foreach (DetailPrototype p in data.detailPrototypes)
                text.AppendLine(GuidOf(p.prototype) + "|" + GuidOf(p.prototypeTexture) + "|" +
                    string.Join(",", new[] { p.minWidth, p.maxWidth, p.minHeight, p.maxHeight, p.noiseSpread, p.holeEdgePadding, p.density, p.alignToGround, p.positionJitter, p.targetCoverage }.Select(F)) + "|" +
                    JsonUtility.ToJson(p.healthyColor) + "|" + JsonUtility.ToJson(p.dryColor) + "|" + p.noiseSeed + "|" +
                    (int)p.renderMode + "|" + p.useDensityScaling + "|" + p.useInstancing + "|" + p.usePrototypeMesh);
            for (int i = 0; i < data.detailPrototypes.Length; i++)
                text.AppendLine(HashArray(data.GetDetailLayer(0, 0, data.detailWidth, data.detailHeight, i)));
            foreach (TerrainLayer layer in data.terrainLayers)
                text.AppendLine(GuidOf(layer) + "|" + AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(layer)));
            text.AppendLine(JsonUtility.ToJson(data.size));
            text.AppendLine(data.heightmapResolution + "," + data.holesResolution + "," + data.alphamapWidth + "," + data.alphamapHeight + "," + data.alphamapLayers + "," + data.alphamapTextureCount);
            text.AppendLine(data.detailWidth + "," + data.detailHeight + "," + data.detailResolutionPerPatch + "," + data.wavingGrassAmount + "," + data.wavingGrassSpeed + "," + data.wavingGrassStrength + "," + JsonUtility.ToJson(data.wavingGrassTint));
            return HashText(text.ToString());
        }
        static Footprint[] SurfaceFootprints(Scene scene)
        {
            var result = new List<Footprint>();
            foreach (MeshFilter filter in scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<MeshFilter>(true)))
            {
                Mesh mesh = filter.sharedMesh; string path = AssetDatabase.GetAssetPath(mesh);
                if (mesh == null || !path.StartsWith("Assets/AarisWorld/Surfaces/", StringComparison.Ordinal) || !filter.TryGetComponent<MeshRenderer>(out var renderer)) continue;
                if (!renderer.sharedMaterials.Any(m => { string p = AssetDatabase.GetAssetPath(m); return p == "Assets/AarisWorld/Surfaces/Asphalt.mat" || p == "Assets/AarisWorld/Surfaces/Concrete.mat"; })) continue;
                Matrix4x4 matrix = filter.transform.localToWorldMatrix;
                ReadGroundGeometry(mesh, out Vector3[] vertices, out int[] indices);
                var footprint = new Footprint { path = path, dependency = AssetDatabase.GetAssetDependencyHash(path).ToString(),
                    transform = string.Join(",", Enumerable.Range(0, 16).Select(i => F(matrix[i]))), positions = vertices.Select(v => matrix.MultiplyPoint3x4(v)).ToArray(), indices = indices };
                Check(footprint.positions.All(p => Finite(p.x) && Finite(p.y) && Finite(p.z)), "NONFINITE_FOOTPRINT");
                result.Add(footprint);
            }
            return result.OrderBy(f => f.path, StringComparer.Ordinal).ThenBy(f => f.transform, StringComparer.Ordinal).ToArray();
        }
        static void ReadGroundGeometry(Mesh mesh, out Vector3[] vertices, out int[] indices)
        {
            // Native surface assets deliberately disable CPU readability for the device build.
            // Editor read-only access does not change that import/runtime memory setting.
            using (Mesh.MeshDataArray data = MeshUtility.AcquireReadOnlyMeshData(mesh))
            {
                Mesh.MeshData source = data[0];
                using (var positions = new NativeArray<Vector3>(source.vertexCount, Allocator.Temp))
                {
                    source.GetVertices(positions); vertices = positions.ToArray();
                }
                int total = 0;
                for (int submesh = 0; submesh < source.subMeshCount; submesh++)
                {
                    var descriptor = source.GetSubMesh(submesh);
                    Check(descriptor.topology == MeshTopology.Triangles, "GROUND_FOOTPRINT_MUST_BE_TRIANGLES");
                    total += descriptor.indexCount;
                }
                indices = new int[total]; int at = 0;
                for (int submesh = 0; submesh < source.subMeshCount; submesh++)
                    using (var part = new NativeArray<int>(source.GetSubMesh(submesh).indexCount, Allocator.Temp))
                    {
                        source.GetIndices(part, submesh, true);
                        for (int i = 0; i < part.Length; i++) indices[at++] = part[i];
                    }
            }
        }
        static byte[] Bytes(float[,,] alpha, Tile row)
        {
            int h = alpha.GetLength(0), w = alpha.GetLength(1), layers = alpha.GetLength(2);
            var bytes = new byte[h * w * layers]; int at = 0;
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                int sum = 0;
                for (int layer = 0; layer < layers; layer++)
                {
                    float value = alpha[y, x, layer]; Check(Finite(value) && value >= 0 && value <= 1.00001f, "INVALID_ALPHA");
                    int b = Mathf.Clamp(Mathf.RoundToInt(value * 255f), 0, 255);
                    float error = Mathf.Abs(value - b * ByteScale);
                    if (row != null) row.maximumQuantizationError = Mathf.Max(row.maximumQuantizationError, error);
                    Check(error <= QuantizationTolerance, "CONTROL_API_NOT_UNORM8_QUANTIZED");
                    bytes[at++] = (byte)b; sum += b;
                    if (row != null) { row.slots[layer].mean += value; row.slots[layer].maximum = Mathf.Max(row.slots[layer].maximum, value); }
                }
                if (row != null) { row.minByteSum = Math.Min(row.minByteSum, sum); row.maxByteSum = Math.Max(row.maxByteSum, sum); if (sum != 255) row.nonUnitBytePixels++; }
            }
            if (row != null) foreach (Layer layer in row.slots) layer.mean /= (double)w * h;
            return bytes;
        }
        static float[,,] Floats(byte[] bytes, int width, int height, int layers)
        {
            var alpha = new float[height, width, layers]; int at = 0;
            for (int y = 0; y < height; y++) for (int x = 0; x < width; x++) for (int l = 0; l < layers; l++) alpha[y, x, l] = bytes[at++] * ByteScale;
            return alpha;
        }
        static Report Inspect(Context context, bool steepSoilOnly = false)
        {
            var report = new Report { status = "inventory_only", recipe = steepSoilOnly ? SteepSoilRecipe : "cohesion-v1", observedUtc = DateTime.UtcNow.ToString("O"), sceneHash = HashFile(Main),
                protectedSurfaceMeshes = context.footprints.Length, protectedSurfaceTriangles = context.footprints.Sum(f => f.indices.Length / 3) };
            report.tiles = context.terrains.Select(terrain =>
            {
                TerrainData data = terrain.terrainData; string path = AssetDatabase.GetAssetPath(data);
                var row = new Tile { name = terrain.name, path = path, guid = GuidOf(data), origin = terrain.transform.position, size = data.size,
                    fileHash = HashFile(path), metaHash = HashFile(path + ".meta"), invariantHash = Invariants(data),
                    width = data.alphamapWidth, height = data.alphamapHeight, layers = data.alphamapLayers, controlTextures = data.alphamapTextureCount,
                    controlFormats = data.alphamapTextures.Select(t => t.format.ToString()).ToArray(),
                    slots = data.terrainLayers.Select((l, i) => new Layer { index = i, group = i / 4, guid = GuidOf(l), path = AssetDatabase.GetAssetPath(l),
                        dependencyHash = AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(l)).ToString() }).ToArray() };
                byte[] bytes = Bytes(data.GetAlphamaps(0, 0, row.width, row.height), row); row.alphaHash = Hash(bytes); return row;
            }).ToArray();
            var fingerprint = new StringBuilder(report.sceneHash);
            foreach (Tile tile in report.tiles) fingerprint.AppendLine(JsonUtility.ToJson(tile));
            foreach (Footprint footprint in context.footprints) fingerprint.AppendLine(footprint.path + "|" + footprint.dependency + "|" + footprint.transform);
            report.sourceFingerprint = HashText(fingerprint.ToString()); return report;
        }
        [MenuItem("Aaris/World Art/Inspect native terrain paint constraints")]
        public static void Inspect() => InspectRecipe(false);
        [MenuItem("Aaris/World Art/Inspect native steep soil constraints")]
        public static void InspectSteepSoil() => InspectRecipe(true);
        static void InspectRecipe(bool steepSoilOnly)
        {
            Check(!busy, "ALREADY_RUNNING"); busy = true;
            try { var report = Inspect(new Context(), steepSoilOnly); Write("inventory.json", report); Debug.Log("AARIS_TERRAIN_COHESION_INVENTORY recipe=" + report.recipe + " " + report.sourceFingerprint); }
            finally { busy = false; }
        }
        static Request ReadRequest(bool steepSoilOnly)
        {
            string folder = WorkFor(steepSoilOnly);
            Check(File.Exists(folder + "/request.json"), "INVENTORY_AND_EXPLICIT_ROLE_REQUEST_REQUIRED");
            var request = JsonUtility.FromJson<Request>(File.ReadAllText(folder + "/request.json"));
            Check(request != null && !string.IsNullOrEmpty(request.expectedSourceFingerprint), "SOURCE_FINGERPRINT_REQUIRED");
            Check(!string.IsNullOrEmpty(request.primaryGrassGuid) && !string.IsNullOrEmpty(request.secondaryGrassGuid), "OBSERVED_GRASS_LAYER_GUIDS_REQUIRED");
            string[] roles = new[] { request.primaryGrassGuid, request.secondaryGrassGuid, request.soilGuid, request.rockGuid }.Where(s => !string.IsNullOrEmpty(s)).ToArray();
            Check(roles.Distinct(StringComparer.Ordinal).Count() == roles.Length, "ROLE_GUIDS_MUST_BE_DISTINCT");
            Check(Finite(request.maximumSecondaryGrassShare) && request.maximumSecondaryGrassShare >= 0 && request.maximumSecondaryGrassShare <= .7f &&
                Finite(request.maximumSoilShare) && request.maximumSoilShare >= 0 && request.maximumSoilShare <= .35f &&
                Finite(request.maximumRockShare) && request.maximumRockShare >= 0 && request.maximumRockShare <= .8f, "UNBOUNDED_TRANSFER_STRENGTH");
            Check(Finite(request.rockSlopeStart) && Finite(request.rockSlopeEnd) && request.rockSlopeStart >= 25 && request.rockSlopeEnd >= request.rockSlopeStart + 10 && request.rockSlopeEnd <= 70, "UNBOUNDED_SLOPE_RANGE");
            Check(request.roadKeepMetres >= 1 && request.roadKeepMetres <= 4 && request.roadFeatherMetres >= 2 && request.roadFeatherMetres <= 8 && request.edgeFeatherMetres >= 6 && request.edgeFeatherMetres <= 20, "UNBOUNDED_PRESERVATION_MARGIN");
            Check(request.steepSoilOnly == steepSoilOnly, "REQUEST_RECIPE_DOES_NOT_MATCH_ENTRY_POINT");
            if (steepSoilOnly)
            {
                Check(!string.IsNullOrEmpty(request.soilGuid) && string.IsNullOrEmpty(request.rockGuid) &&
                    request.maximumSecondaryGrassShare == 0 && request.maximumSoilShare == 0 && request.maximumRockShare == 0,
                    "STEEP_SOIL_REQUIRES_EXPLICITLY_DISABLED_BROAD_VARIATION");
                Check(Finite(request.steepSoilSlopeStart) && Finite(request.steepSoilSlopeEnd) &&
                    request.steepSoilSlopeStart >= 32 && request.steepSoilSlopeStart <= 45 &&
                    request.steepSoilSlopeEnd >= request.steepSoilSlopeStart + 10 && request.steepSoilSlopeEnd <= 65 &&
                    Finite(request.maximumSteepSoilShare) && request.maximumSteepSoilShare > 0 && request.maximumSteepSoilShare <= .65f,
                    "UNBOUNDED_STEEP_SOIL_RECIPE");
            }
            return request;
        }
        static int Role(Tile row, string guid) => string.IsNullOrEmpty(guid) ? -1 : Array.FindIndex(row.slots, l => l.guid == guid);
        static bool SameGroup(int a, int b) => a >= 0 && b >= 0 && a / 4 == b / 4;
        static void Bind(Tile row, Request request)
        {
            int a = Role(row, request.primaryGrassGuid), b = Role(row, request.secondaryGrassGuid);
            Check(a >= 0 && b >= 0, "REQUEST_GRASS_GUID_NOT_IN_NATIVE_TILE_" + row.path);
            row.grassIndices = new[] { a, b }; row.soilIndex = Role(row, request.soilGuid); row.rockIndex = Role(row, request.rockGuid);
            if (!string.IsNullOrEmpty(request.soilGuid)) Check(row.soilIndex >= 0, "REQUEST_SOIL_GUID_NOT_IN_NATIVE_TILE");
            if (!string.IsNullOrEmpty(request.rockGuid)) Check(row.rockIndex >= 0, "REQUEST_ROCK_GUID_NOT_IN_NATIVE_TILE");
            row.grassExchangeAvailable = SameGroup(a, b);
            row.soilTransferAvailable = SameGroup(a, row.soilIndex) || SameGroup(b, row.soilIndex);
            row.rockTransferAvailable = SameGroup(a, row.rockIndex) || SameGroup(b, row.rockIndex) || SameGroup(row.soilIndex, row.rockIndex);
            Check(row.grassExchangeAvailable || row.soilTransferAvailable || row.rockTransferAvailable, "NO_COMPATIBLE_EXISTING_PACKED_GROUP");
            if (request.steepSoilOnly)
                Check(SameGroup(a, row.soilIndex) && SameGroup(b, row.soilIndex), "STEEP_SOIL_MUST_SHARE_BOTH_GRASS_PACKED_GROUPS");
        }
        static float Ease(float value) { value = Mathf.Clamp01(value); return value * value * (3 - 2 * value); }
        static float Noise(float x, float z)
        {
            // Fixed world coordinates, no per-tile seed/reset. The field has visible 25-90m patches
            // carried by a slower moisture envelope; it adds no runtime shader work.
            float a = Mathf.PerlinNoise((x + 1699.25f) / 37f, (z + 2753.75f) / 37f);
            float b = Mathf.PerlinNoise((x + 4012.5f) / 89f, (z + 1366.5f) / 89f);
            float c = Mathf.PerlinNoise((x + 7319.75f) / 211f, (z + 5911.25f) / 211f);
            return Mathf.Clamp01(a * .46f + b * .34f + c * .20f);
        }
        static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b)
        { Vector2 d = b - a; float t = d.sqrMagnitude > .000001f ? Mathf.Clamp01(Vector2.Dot(p - a, d) / d.sqrMagnitude) : 0; return Vector2.Distance(p, a + d * t); }
        static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
        static float TriangleDistance(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float s0 = Cross(b - a, p - a), s1 = Cross(c - b, p - b), s2 = Cross(a - c, p - c);
            if ((s0 >= 0 && s1 >= 0 && s2 >= 0) || (s0 <= 0 && s1 <= 0 && s2 <= 0)) return 0;
            return Mathf.Min(SegmentDistance(p, a, b), Mathf.Min(SegmentDistance(p, b, c), SegmentDistance(p, c, a)));
        }
        static float[] Protection(Tile row, Footprint[] footprints, Request request)
        {
            var mask = Enumerable.Repeat(1f, row.width * row.height).ToArray();
            float dx = row.size.x / (row.width - 1), dz = row.size.z / (row.height - 1);
            float radius = request.roadKeepMetres + request.roadFeatherMetres;
            foreach (Footprint footprint in footprints) for (int triangle = 0; triangle < footprint.indices.Length; triangle += 3)
            {
                Vector3 va = footprint.positions[footprint.indices[triangle]], vb = footprint.positions[footprint.indices[triangle + 1]], vc = footprint.positions[footprint.indices[triangle + 2]];
                Vector2 a = new Vector2(va.x, va.z), b = new Vector2(vb.x, vb.z), c = new Vector2(vc.x, vc.z);
                if (Mathf.Abs(Cross(b - a, c - a)) < .00001f) continue;
                float minX = Mathf.Min(a.x, Mathf.Min(b.x, c.x)) - radius, maxX = Mathf.Max(a.x, Mathf.Max(b.x, c.x)) + radius;
                float minZ = Mathf.Min(a.y, Mathf.Min(b.y, c.y)) - radius, maxZ = Mathf.Max(a.y, Mathf.Max(b.y, c.y)) + radius;
                if (maxX < row.origin.x || minX > row.origin.x + row.size.x || maxZ < row.origin.z || minZ > row.origin.z + row.size.z) continue;
                int x0 = Mathf.Clamp(Mathf.FloorToInt((minX - row.origin.x) / dx), 0, row.width - 1), x1 = Mathf.Clamp(Mathf.CeilToInt((maxX - row.origin.x) / dx), 0, row.width - 1);
                int y0 = Mathf.Clamp(Mathf.FloorToInt((minZ - row.origin.z) / dz), 0, row.height - 1), y1 = Mathf.Clamp(Mathf.CeilToInt((maxZ - row.origin.z) / dz), 0, row.height - 1);
                for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
                {
                    int index = y * row.width + x; if (mask[index] == 0) continue;
                    float distance = TriangleDistance(new Vector2(row.origin.x + x * dx, row.origin.z + y * dz), a, b, c);
                    mask[index] = Mathf.Min(mask[index], Ease((distance - request.roadKeepMetres) / request.roadFeatherMetres));
                }
            }
            // Preserve two complete native edge samples and smoothly meet the existing seam.
            // World-space noise is common to both tiles; unchanged edges cannot create a new seam.
            for (int y = 0; y < row.height; y++) for (int x = 0; x < row.width; x++)
            {
                float edge = Mathf.Min(Mathf.Min(x * dx, (row.width - 1 - x) * dx), Mathf.Min(y * dz, (row.height - 1 - y) * dz));
                int i = y * row.width + x;
                mask[i] *= Ease((edge - 2 * Mathf.Max(dx, dz)) / request.edgeFeatherMetres);
                if (mask[i] == 0) row.protectedPixels++;
            }
            return mask;
        }
        static float HeightAt(float[,] heights, float u, float v)
        {
            int h = heights.GetLength(0), w = heights.GetLength(1);
            float px = Mathf.Clamp01(u) * (w - 1), py = Mathf.Clamp01(v) * (h - 1);
            int x = Mathf.FloorToInt(px), y = Mathf.FloorToInt(py), nx = Math.Min(x + 1, w - 1), ny = Math.Min(y + 1, h - 1);
            return Mathf.Lerp(Mathf.Lerp(heights[y, x], heights[y, nx], px - x), Mathf.Lerp(heights[ny, x], heights[ny, nx], px - x), py - y);
        }
        static float Slope(float[,] heights, Tile row, int x, int y)
        {
            float u = (float)x / (row.width - 1), v = (float)y / (row.height - 1);
            float du = 1f / (heights.GetLength(1) - 1), dv = 1f / (heights.GetLength(0) - 1);
            float sx = (HeightAt(heights, u + du, v) - HeightAt(heights, u - du, v)) * row.size.y / (2 * du * row.size.x);
            float sz = (HeightAt(heights, u, v + dv) - HeightAt(heights, u, v - dv)) * row.size.y / (2 * dv * row.size.z);
            return Mathf.Atan(Mathf.Sqrt(sx * sx + sz * sz)) * Mathf.Rad2Deg;
        }
        static int Transfer(byte[] bytes, int pixel, int source, int target, int requested)
        {
            if (!SameGroup(source, target) || requested <= 0) return 0;
            int amount = Math.Min(requested, Math.Min(bytes[pixel + source], 255 - bytes[pixel + target]));
            bytes[pixel + source] -= (byte)amount; bytes[pixel + target] += (byte)amount; return amount;
        }
        static int Raise(byte[] bytes, int pixel, int target, int[] donors, float fraction, float mask)
        {
            if (target < 0 || mask <= 0 || fraction <= 0) return 0;
            int total = bytes[pixel + target];
            foreach (int source in donors) if (SameGroup(source, target) && source != target) total += bytes[pixel + source];
            int desired = Mathf.RoundToInt(total * fraction), current = bytes[pixel + target];
            int needed = Mathf.RoundToInt(Math.Max(0, desired - current) * mask), moved = 0;
            // Explicit ordered donors; no unknown layer or other packed group is rescaled.
            foreach (int source in donors) if (source != target) moved += Transfer(bytes, pixel, source, target, needed - moved);
            return moved;
        }
        static byte[] Proposed(Terrain terrain, Tile row, Footprint[] footprints, Request request, byte[] original)
        {
            var candidate = (byte[])original.Clone(); float[] mask = Protection(row, footprints, request);
            float[,] heights = terrain.terrainData.GetHeights(0, 0, terrain.terrainData.heightmapResolution, terrain.terrainData.heightmapResolution);
            int a = row.grassIndices[0], b = row.grassIndices[1]; int[] rockDonors = new[] { a, b, row.soilIndex }; int[] grassDonor = new[] { a };
            for (int y = 0; y < row.height; y++) for (int x = 0; x < row.width; x++)
            {
                int p = (y * row.width + x) * row.layers; float protection = mask[y * row.width + x]; if (protection <= 0) continue;
                float slope = Slope(heights, row, x, y);
                if (request.steepSoilOnly)
                {
                    // No moisture/grass exchange or rock transfer in this follow-up recipe.
                    // Soil rises toward a target share of the existing grass+soil pool.
                    // Planar terrain mapping is unchanged; this only reduces stretched grass pigment.
                    float bank = Ease((slope - request.steepSoilSlopeStart) /
                        (request.steepSoilSlopeEnd - request.steepSoilSlopeStart));
                    int moved = Raise(candidate, p, row.soilIndex, row.grassIndices,
                        request.maximumSteepSoilShare * bank, protection);
                    if (moved > 0)
                    {
                        row.soilPixels++; row.changedPixels++; row.candidateByteTransfers += moved;
                        row.minimumChangedSlope = Mathf.Min(row.minimumChangedSlope, slope);
                        row.maximumChangedSlope = Mathf.Max(row.maximumChangedSlope, slope);
                    }
                    continue;
                }
                float wx = row.origin.x + x * row.size.x / (row.width - 1), wz = row.origin.z + y * row.size.z / (row.height - 1);
                float moisture = Noise(wx, wz), patch = Ease((moisture - .30f) / .38f);
                int grass = row.grassExchangeAvailable ? Raise(candidate, p, b, grassDonor, request.maximumSecondaryGrassShare * patch, protection) : 0;
                // Keep authored soil: only increase dry patches, and retain grass on steep faces until a compatible rock role exists.
                float dry = Ease((.62f - moisture) / .30f) * (1 - Ease((slope - 20f) / 15f));
                int soil = row.soilTransferAvailable ? Raise(candidate, p, row.soilIndex, row.grassIndices, request.maximumSoilShare * dry, protection) : 0;
                float cliff = Ease((slope - request.rockSlopeStart) / (request.rockSlopeEnd - request.rockSlopeStart));
                int rock = row.rockTransferAvailable ? Raise(candidate, p, row.rockIndex, rockDonors, request.maximumRockShare * cliff, protection) : 0;
                if (grass > 0) row.secondaryGrassPixels++; if (soil > 0) row.soilPixels++; if (rock > 0) row.rockPixels++;
                row.candidateByteTransfers += grass + soil + rock;
                if (grass + soil + rock > 0) row.changedPixels++;
            }
            ValidateGroups(row, original, candidate, mask);
            if (request.steepSoilOnly) ValidateSteepSoilScope(row, original, candidate, heights, request);
            return candidate;
        }
        static void ValidateSteepSoilScope(Tile row, byte[] original, byte[] candidate, float[,] heights, Request request)
        {
            int a = row.grassIndices[0], b = row.grassIndices[1], soil = row.soilIndex;
            for (int y = 0; y < row.height; y++) for (int x = 0; x < row.width; x++)
            {
                int p = (y * row.width + x) * row.layers; bool changed = false;
                for (int layer = 0; layer < row.layers; layer++)
                {
                    bool same = original[p + layer] == candidate[p + layer]; changed |= !same;
                    if (layer != a && layer != b && layer != soil) Check(same, "STEEP_SOIL_CHANGED_OTHER_PAINT");
                }
                Check(candidate[p + a] <= original[p + a] && candidate[p + b] <= original[p + b] &&
                    candidate[p + soil] >= original[p + soil], "STEEP_SOIL_TRANSFER_DIRECTION_CHANGED");
                if (!changed) continue;
                float slope = Slope(heights, row, x, y);
                Check(slope > request.steepSoilSlopeStart, "STEEP_SOIL_CHANGED_LOW_SLOPE");
                int pool = original[p + a] + original[p + b] + original[p + soil];
                Check(candidate[p + soil] <= Math.Max(original[p + soil], Mathf.RoundToInt(pool * request.maximumSteepSoilShare)),
                    "STEEP_SOIL_EXCEEDED_POOL_CAP");
            }
            Check(row.secondaryGrassPixels == 0 && row.rockPixels == 0 && row.changedPixels == row.soilPixels,
                "STEEP_SOIL_RAN_BROAD_VARIATION");
            row.steepSoilScopePassed = true;
        }
        static void ValidateGroups(Tile row, byte[] original, byte[] candidate, float[] protection = null)
        {
            Check(candidate.Length == original.Length && candidate.Length == row.width * row.height * row.layers, "CONTROL_DIMENSIONS_CHANGED");
            for (int pixel = 0, index = 0; index < original.Length; pixel++, index += row.layers)
            {
                for (int group = 0; group < row.layers; group += 4)
                {
                    int before = 0, after = 0;
                    for (int l = group; l < Math.Min(group + 4, row.layers); l++) { before += original[index + l]; after += candidate[index + l]; }
                    Check(before == after, "PACKED_GROUP_BYTE_SUM_CHANGED");
                    // Thus every group’s bilinear weight and .005 add-pass occupancy is unchanged too.
                }
                if (protection != null && protection[pixel] == 0)
                    for (int l = 0; l < row.layers; l++) Check(original[index + l] == candidate[index + l], "PROTECTED_FOOTPRINT_OR_EDGE_CHANGED");
            }
        }
        static void CloneRoundTrip(TerrainData source, Tile row, byte[] original, byte[] candidate)
        {
            TerrainData copy = Object.Instantiate(source); copy.hideFlags = HideFlags.HideAndDontSave;
            try
            {
                Texture2D[] sourceControls = source.alphamapTextures;
                Texture2D[] cloneControls = copy.alphamapTextures;
                Check(cloneControls.Length == sourceControls.Length && cloneControls.All(t => !sourceControls.Contains(t)), "CLONE_MUST_OWN_SEPARATE_CONTROL_TEXTURES");
                copy.SetAlphamaps(0, 0, Floats(candidate, row.width, row.height, row.layers));
                byte[] readback = Bytes(copy.GetAlphamaps(0, 0, row.width, row.height), null);
                Check(candidate.SequenceEqual(readback), "NATIVE_CLONE_CONTROL_QUANTIZATION_CHANGED_BYTES");
                ValidateGroups(row, original, readback);
                Check(original.SequenceEqual(Bytes(source.GetAlphamaps(0, 0, row.width, row.height), null)) &&
                    !EditorUtility.IsDirty(source) && sourceControls.All(t => !EditorUtility.IsDirty(t)), "CLONE_PREVIEW_TOUCHED_NATIVE_SOURCE");
                row.cloneRoundTripPassed = true;
            }
            finally { Object.DestroyImmediate(copy); }
        }
        static Report Prepare(Context context, Request request)
        {
            Report report = Inspect(context, request.steepSoilOnly);
            Check(report.sourceFingerprint == request.expectedSourceFingerprint, "NATIVE_SOURCE_CHANGED_SINCE_INVENTORY");
            report.requestFingerprint = HashText(JsonUtility.ToJson(request));
            for (int i = 0; i < report.tiles.Length; i++)
            {
                Tile row = report.tiles[i]; Bind(row, request); TerrainData data = context.terrains[i].terrainData;
                byte[] original = Bytes(data.GetAlphamaps(0, 0, row.width, row.height), null);
                byte[] candidate = Proposed(context.terrains[i], row, context.footprints, request, original);
                if (!request.steepSoilOnly) Check(row.changedPixels > 0, "NO_ELIGIBLE_VISIBLE_CHANGE_" + row.path);
                CloneRoundTrip(data, row, original, candidate); row.candidateHash = Hash(candidate);
                report.changedPixels += row.changedPixels;
            }
            Check(report.changedPixels > 0, "NO_ELIGIBLE_VISIBLE_CHANGE");
            Check(report.tiles.All(t => HashFile(t.path) == t.fileHash && HashFile(t.path + ".meta") == t.metaHash) && HashFile(Main) == report.sceneHash, "PREVIEW_SOURCE_BYTES_CHANGED");
            report.status = "preview_only_no_native_assets_changed";
            report.packedGroupByteSumsUnchanged = true;
            report.previewFingerprint = HashText(report.sourceFingerprint + "|" + report.requestFingerprint + "|" + string.Join("|", report.tiles.Select(t => t.candidateHash)));
            return report;
        }
        [MenuItem("Aaris/World Art/Preview native terrain cohesion")]
        public static void Preview() => PreviewRecipe(false);
        [MenuItem("Aaris/World Art/Preview native steep soil")]
        public static void PreviewSteepSoil() => PreviewRecipe(true);
        static void PreviewRecipe(bool steepSoilOnly)
        {
            Check(!busy, "ALREADY_RUNNING"); busy = true;
            try { Report report = Prepare(new Context(), ReadRequest(steepSoilOnly)); Write("preview.json", report); Debug.Log("AARIS_TERRAIN_COHESION_PREVIEW recipe=" + report.recipe + " " + report.previewFingerprint + " changed_pixels=" + report.changedPixels); }
            finally { busy = false; }
        }
        [MenuItem("Aaris/World Art/Apply native terrain cohesion")]
        public static void Apply() => ApplyRecipe(false);
        [MenuItem("Aaris/World Art/Apply native steep soil")]
        public static void ApplySteepSoil() => ApplyRecipe(true);
        static void ApplyRecipe(bool steepSoilOnly)
        {
            Check(!busy, "ALREADY_RUNNING"); busy = true; Report report = null;
            try
            {
                string folder = WorkFor(steepSoilOnly);
                Check(!File.Exists(folder + "/receipt.json"), "EXISTING_RECEIPT_REQUIRES_REVIEW_NOT_SECOND_PAINT");
                Check(File.Exists(folder + "/preview.json"), "SAVED_PREVIEW_REQUIRED");
                var preview = JsonUtility.FromJson<Report>(File.ReadAllText(folder + "/preview.json"));
                var context = new Context(); Request request = ReadRequest(steepSoilOnly); report = Prepare(context, request);
                Check(preview != null && preview.previewFingerprint == report.previewFingerprint && preview.sourceFingerprint == report.sourceFingerprint, "FRESH_PREVIEW_MISMATCH");
                report.backupFolder = folder + "/backup_" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ");
                foreach (Tile row in report.tiles) foreach (string path in new[] { row.path, row.path + ".meta" })
                {
                    string backup = Path.Combine(report.backupFolder, path); Directory.CreateDirectory(Path.GetDirectoryName(backup)); File.Copy(path, backup, false);
                    Check(HashFile(backup) == HashFile(path), "BACKUP_HASH_MISMATCH");
                }
                report.status = "backed_up_before_first_native_write"; Write("receipt.json", report);
                for (int i = 0; i < report.tiles.Length; i++)
                {
                    Tile row = report.tiles[i]; Terrain terrain = context.terrains[i]; TerrainData data = terrain.terrainData;
                    byte[] original = Bytes(data.GetAlphamaps(0, 0, row.width, row.height), null);
                    // Recompute into a separate statistics row so the receipt counts stay those of the preview.
                    var stats = JsonUtility.FromJson<Tile>(JsonUtility.ToJson(row)); stats.changedPixels = stats.protectedPixels = stats.candidateByteTransfers = stats.secondaryGrassPixels = stats.soilPixels = stats.rockPixels = 0;
                    byte[] candidate = Proposed(terrain, stats, context.footprints, request, original);
                    Check(Hash(candidate) == row.candidateHash && Hash(original) == row.alphaHash, "CANDIDATE_OR_SOURCE_CHANGED");
                    if (request.steepSoilOnly && row.changedPixels == 0)
                    {
                        Check(Invariants(data) == row.invariantHash && HashFile(row.path) == row.fileHash &&
                            HashFile(row.path + ".meta") == row.metaHash, "UNTOUCHED_TILE_CHANGED");
                        row.nativeReadbackPassed = true; row.savedHash = row.fileHash;
                        Write("receipt.json", report); continue;
                    }
                    data.SetAlphamaps(0, 0, Floats(candidate, row.width, row.height, row.layers));
                    byte[] saved = Bytes(data.GetAlphamaps(0, 0, row.width, row.height), null);
                    Check(candidate.SequenceEqual(saved), "NATIVE_READBACK_BYTES_DIFFER"); ValidateGroups(row, original, saved);
                    Check(Invariants(data) == row.invariantHash, "HEIGHT_VEGETATION_LAYER_OR_CONTROL_COUNT_CHANGED");
                    row.nativeReadbackPassed = true; data.SetBaseMapDirty(); terrain.Flush();
                    EditorUtility.SetDirty(data); AssetDatabase.SaveAssetIfDirty(data);
                    foreach (Texture2D texture in data.alphamapTextures) if (EditorUtility.IsDirty(texture)) AssetDatabase.SaveAssetIfDirty(texture);
                    row.savedHash = HashFile(row.path); Check(HashFile(row.path + ".meta") == row.metaHash, "TERRAIN_GUID_CHANGED");
                    Write("receipt.json", report);
                }
                Check(HashFile(Main) == report.sceneHash && !context.scene.isDirty, "SCENE_CHANGED");
                report.scenesUnchanged = report.heightsTreesDetailsLayersUnchanged = report.packedGroupByteSumsUnchanged = true;
                report.status = "painted_pending_native_visual_review"; Write("receipt.json", report);
                Debug.Log("AARIS_TERRAIN_COHESION_APPLIED changed_pixels=" + report.changedPixels + " packed_group_byte_sums_unchanged=true");
            }
            catch (Exception error)
            {
                if (report != null) { report.status = "failed_requires_diagnosis_backups_preserved"; report.reason = error.GetType().Name + ": " + error.Message; Write("failure.json", report); }
                throw;
            }
            finally { busy = false; }
        }
    }
}
#endif
