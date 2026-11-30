#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Optional, offline soil wear around twelve reviewed homes. Uses an existing TerrainLayer;
    /// never changes height, vegetation, roads, scene objects, layer order or runtime code.
    /// Preview records native terrain hashes because a scene hash cannot detect TerrainData edits.
    /// </summary>
    public static class AarisArchitectureGroundingBaker
    {
        const string Main = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string Chunks = "Assets/AarisWorld/Scenes/Chunks";
        const string LayoutPath = "Docs/MAP_LAYOUT.json";
        const string SoilLayer = "Assets/TerrainDemoScene_URP/Terrain/Layers/Grass_Soil_A.terrainlayer";
        const string Work = "/tmp/aaris-world-upgrade/grounding";
        const string RequestPath = Work + "/request.json";
        const string HouseReceipt = "/tmp/aaris-world-upgrade/house-apply-receipt.json";
        const string HouseAssets = "Assets/AarisWorld/Generated/BattleRoyaleHomes";
        static readonly string[] Districts = { "CanalMarket", "NorthernRidgeTown", "CoastalHamlet", "ClockTowerTown" };
        static readonly Regex SafeName = new Regex("^[A-Za-z0-9_-]{1,64}$");
        static readonly Regex ChunkName = new Regex("^Aaris_(District_[A-Za-z]+|ForestLookout)_Detail\\.unity$");
        static bool busy;

        [Serializable] public sealed class Request
        {
            public string run, reviewedAfterReport, expectedSceneFingerprint, previewFingerprint, expectedTerrainFingerprint;
            public bool principalReviewedHouseAfter, criticReviewedHouseAfter;
            public bool principalReviewedGroundingPreview, criticReviewedGroundingPreview;
            public float maximumSoilWeight = .52f, featherMetres = 1.4f;
        }
        [Serializable] public sealed class Source { public string path, sha256, metaSha256; }
        [Serializable] public sealed class Window
        {
            public string house, district, terrainAsset, road, approachReason;
            public int x, y, width, height, predictedChangedPixels, nativeChangedPixels;
            public bool hasApproach;
            public Vector3 doorway, outward, right, yardCentre, roadEdge;
            public float radiusAcross, radiusOutward, noisePhase, nearestRoadEdgeMetres, maximumSoilWeight, featherMetres;
            public float maximumNativeChannelError;
            public string beforeWindowSha256, proposedWindowSha256, savedWindowSha256;
        }
        [Serializable] public sealed class TerrainRecord
        {
            public string path, guid, sourceSha256, metaSha256, savedSha256, shader;
            public Vector3 position, size;
            public int alphaWidth, alphaHeight, layerCount, alphaTextureCount, soilLayerIndex;
            public float existingSoilMaximum;
            public bool drawInstanced, affected;
            public string[] layerGuids;
            public string alphaSha256, outsideWindowsSha256, invariantSha256;
            public string heightSha256, holesSha256, treesSha256, prototypesSha256, detailsSha256;
            public string savedAlphaSha256, savedOutsideWindowsSha256, savedInvariantSha256;
        }
        [Serializable] public sealed class Road
        {
            public string name, meshAsset, meshSha256;
            public float width;
            public Vector3[] points;
            public Bounds nativeWorldBounds;
        }
        [Serializable] sealed class Layout { public Road[] roads; }
        [Serializable] public sealed class Manifest
        {
            public string status, reason, run, createdUtc, previewFingerprint, sceneFingerprint, terrainFingerprint;
            public string houseReceiptSha256, reviewedAfterSha256, mapLayoutSha256, soilDependencyHash, backupFolder;
            public string evidenceScope = "Editor-only terrain texture authoring; native After review and target-device performance remain separate gates.";
            public bool scenesUnchanged, outsideWindowsUnchanged, heightsTreesDetailsLayersUnchanged;
            public int selectedHomes, changedPixels;
            public Source[] sceneSources;
            public TerrainRecord[] terrains;
            public Road[] roads;
            public Window[] windows;
        }
        [Serializable] sealed class TreeArray { public TreeInstance[] values; }
        sealed class Context : IDisposable
        {
            internal readonly Scene previous;
            internal Scene main;
            internal bool opened;
            internal Terrain[] terrains;
            internal readonly Dictionary<string, Transform> objects = new Dictionary<string, Transform>(StringComparer.Ordinal);
            internal Context()
            {
                previous = SceneManager.GetActiveScene();
                try
                {
                    CleanEditor(); main = SceneManager.GetSceneByPath(Main);
                    if (!main.IsValid() || !main.isLoaded) { main = EditorSceneManager.OpenScene(Main, OpenSceneMode.Additive); opened = true; }
                    SceneManager.SetActiveScene(main);
                    foreach (GameObject root in main.GetRootGameObjects())
                        foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
                            if (!objects.ContainsKey(tr.name)) objects.Add(tr.name, tr);
                    terrains = main.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Terrain>(true))
                        .OrderBy(t => AssetDatabase.GetAssetPath(t.terrainData), StringComparer.Ordinal).ToArray();
                    Check(terrains.Length == 4 && terrains.Select(t => t.terrainData).Distinct().Count() == 4, "EXPECTED_FOUR_DISTINCT_TERRAINS");
                    foreach (Terrain terrain in terrains)
                    {
                        TerrainData data = terrain.terrainData;
                        Check(data != null && !TerrainDirty(data), "PRESERVE_DIRTY_TERRAIN_DATA");
                        Check(data.alphamapTextures.All(texture => AssetDatabase.GetAssetPath(texture) == AssetDatabase.GetAssetPath(data)), "ALPHAMAP_TEXTURE_OUTSIDE_BACKED_UP_ASSET");
                        Check(Quaternion.Angle(terrain.transform.rotation, Quaternion.identity) < .001f && Vector3.Distance(terrain.transform.lossyScale, Vector3.one) < .001f, "UNSUPPORTED_TERRAIN_TRANSFORM");
                        Check(terrain.GetComponent<TerrainCollider>()?.terrainData == data, "TERRAIN_COLLISION_DATA_MISMATCH");
                    }
                }
                catch { Dispose(); throw; }
            }
            public void Dispose()
            {
                // A failed edit leaves dirty native assets loaded for diagnosis; never discard them.
                Terrain[] loaded = terrains ?? (main.IsValid() && main.isLoaded ? main.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Terrain>(true)).ToArray() : Array.Empty<Terrain>());
                bool dirtyAsset = loaded.Any(t => t != null && t.terrainData != null && TerrainDirty(t.terrainData));
                if (opened && main.IsValid() && main.isLoaded && !main.isDirty && !dirtyAsset) EditorSceneManager.CloseScene(main, true);
                if (previous.IsValid() && previous.isLoaded) SceneManager.SetActiveScene(previous);
            }
        }
        static void Check(bool value, string reason)
        { if (!value) throw new InvalidOperationException("AARIS_GROUNDING_" + reason); }
        static bool Finite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }
        static bool Finite(Vector3 value) { return Finite(value.x) && Finite(value.y) && Finite(value.z); }
        static string Hex(byte[] value) { return BitConverter.ToString(value).Replace("-", "").ToLowerInvariant(); }
        static string Hash(byte[] bytes) { using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(bytes)); }
        static string HashText(string value) { return Hash(Encoding.UTF8.GetBytes(value)); }
        static string HashFile(string path) { using (var sha = SHA256.Create()) using (var stream = File.OpenRead(path)) return Hex(sha.ComputeHash(stream)); }
        static string GuidOf(Object value) { return value == null ? "null" : AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(value)); }
        static string F(float value) { return value.ToString("R", CultureInfo.InvariantCulture); }
        static uint StableHash(string value)
        { unchecked { uint h = 2166136261; foreach (char c in value) { h ^= c; h *= 16777619; } return h; } }
        static Vector3 Flat(Vector3 value) { value.y = 0; return value; }
        static bool TerrainDirty(TerrainData data)
        { return EditorUtility.IsDirty(data) || data.alphamapTextures.Any(texture => EditorUtility.IsDirty(texture)); }
        static void CleanEditor()
        {
            Check(!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling && !StaticOcclusionCulling.isRunning, "EDITOR_BUSY");
            for (int i = 0; i < SceneManager.sceneCount; i++) Check(!SceneManager.GetSceneAt(i).isDirty, "PRESERVE_UNSAVED_SCENE");
        }
        static Source[] SceneSources()
        {
            string[] chunks = Directory.GetFiles(Chunks, "*.unity").Where(p => ChunkName.IsMatch(Path.GetFileName(p))).ToArray();
            Check(chunks.Length == 13, "EXPECTED_THIRTEEN_CHUNKS");
            return chunks.Concat(new[] { Main }).Select(p => p.Replace('\\', '/')).OrderBy(p => p, StringComparer.Ordinal)
                .Select(p => new Source { path = p, sha256 = HashFile(p), metaSha256 = HashFile(p + ".meta") }).ToArray();
        }
        static string SceneFingerprint(Source[] sources)
        { return HashText(string.Join("\n", sources.Select(s => s.path + "\t" + s.sha256))); }
        static string TerrainFingerprint(TerrainRecord[] terrains)
        { return HashText(string.Join("\n", terrains.Select(t => t.path + "\t" + t.sourceSha256 + "\t" + t.metaSha256))); }
        static Request ReadRequest()
        {
            Check(File.Exists(RequestPath), "REQUEST_REQUIRED");
            var request = JsonUtility.FromJson<Request>(File.ReadAllText(RequestPath));
            Check(request != null && SafeName.IsMatch(request.run ?? ""), "INVALID_RUN");
            Check(Finite(request.maximumSoilWeight) && request.maximumSoilWeight >= .35f && request.maximumSoilWeight <= .65f &&
                Finite(request.featherMetres) && request.featherMetres >= 1 && request.featherMetres <= 2, "INVALID_PAINT_LIMITS");
            return request;
        }
        static void ReviewEvidence(Request request, string fingerprint)
        {
            Check(!string.IsNullOrEmpty(request.reviewedAfterReport) && File.Exists(request.reviewedAfterReport), "NATIVE_HOUSE_AFTER_REQUIRED");
            var report = JsonUtility.FromJson<AarisWorldArtReview.Report>(File.ReadAllText(request.reviewedAfterReport));
            Check(report != null && report.phase == "after" && report.status == "captured" && report.sourceSceneBytesUnchanged &&
                report.completedFrames >= 11 && report.completedFrames == report.plannedFrames && report.frames != null && report.frames.Length == report.completedFrames &&
                report.invalidFrames == 0 && report.observedErrors == 0 && report.observedCSharpErrors == 0 && report.observedShaderErrors == 0 &&
                report.sourceFingerprint == fingerprint && request.expectedSceneFingerprint == fingerprint, "AFTER_RECEIPT_OR_SCENE_MISMATCH");
            foreach (AarisWorldArtReview.Frame frame in report.frames)
            {
                string path = Path.IsPathRooted(frame.file) ? frame.file : Path.Combine(report.outputDirectory, frame.file);
                Check(frame.validation == "valid" && File.Exists(path) && new FileInfo(path).Length == frame.pngBytes && HashFile(path) == frame.sha256, "AFTER_IMAGE_CHANGED");
            }
        }
        static Road[] Roads(Context context)
        {
            // JsonUtility does not support jagged numeric arrays. Adapt only three-number vectors;
            // the source file is never rewritten and is included in the Preview fingerprint.
            const string number = @"-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][+-]?\d+)?";
            string raw = Regex.Replace(File.ReadAllText(LayoutPath), @"\[\s*(" + number + @")\s*,\s*(" + number + @")\s*,\s*(" + number + @")\s*\]",
                m => "{\"x\":" + m.Groups[1].Value + ",\"y\":" + m.Groups[2].Value + ",\"z\":" + m.Groups[3].Value + "}");
            var layout = JsonUtility.FromJson<Layout>(raw);
            Check(layout?.roads != null && layout.roads.Length >= 8 && layout.roads.Length <= 128, "ROAD_BLUEPRINT_INVALID");
            foreach (Road road in layout.roads)
            {
                Check(!string.IsNullOrEmpty(road.name) && Finite(road.width) && road.width >= 3 && road.width <= 20 && road.points != null && road.points.Length >= 2 && road.points.All(Finite), "ROAD_DIMENSIONS_INVALID");
                Check(context.objects.TryGetValue(road.name, out Transform tr), "SAVED_ROAD_MISSING_" + road.name);
                MeshFilter filter = tr.GetComponent<MeshFilter>(); MeshRenderer renderer = tr.GetComponent<MeshRenderer>();
                Check(filter != null && filter.sharedMesh != null && renderer != null, "SAVED_ROAD_MESH_MISSING");
                road.nativeWorldBounds = renderer.bounds; road.meshAsset = AssetDatabase.GetAssetPath(filter.sharedMesh);
                Check(File.Exists(road.meshAsset) && !EditorUtility.IsDirty(filter.sharedMesh), "ROAD_ASSET_NOT_SAVED"); road.meshSha256 = HashFile(road.meshAsset);
                foreach (Vector3 point in road.points)
                    Check(point.x >= renderer.bounds.min.x - .15f && point.x <= renderer.bounds.max.x + .15f && point.z >= renderer.bounds.min.z - .15f && point.z <= renderer.bounds.max.z + .15f, "ROAD_BLUEPRINT_OUTSIDE_NATIVE_MESH");
                if (Districts.Any(d => road.name == d + "_Street" || road.name == d + "_Entry"))
                {
                    Check(road.points.Length == 2, "DISTRICT_ROAD_NO_LONGER_STRAIGHT");
                    Vector3 direction = Flat(road.points[1] - road.points[0]).normalized;
                    float nativeWidth = Mathf.Abs(direction.z) * renderer.bounds.size.x + Mathf.Abs(direction.x) * renderer.bounds.size.z;
                    Check(Mathf.Abs(nativeWidth - road.width) < .4f, "DISTRICT_ROAD_WIDTH_MISMATCH");
                }
            }
            return layout.roads.OrderBy(r => r.name, StringComparer.Ordinal).ToArray();
        }
        static Vector3 Closest(Vector3 point, Vector3 a, Vector3 b)
        {
            Vector3 d = Flat(b - a); float t = Mathf.Clamp01(Vector3.Dot(Flat(point - a), d) / Mathf.Max(.0001f, d.sqrMagnitude));
            return a + (b - a) * t;
        }
        static Terrain TerrainAt(Context context, Vector3 point)
        {
            return context.terrains.FirstOrDefault(t => point.x >= t.transform.position.x && point.z >= t.transform.position.z &&
                point.x < t.transform.position.x + t.terrainData.size.x && point.z < t.transform.position.z + t.terrainData.size.z);
        }
        static bool Gentle(Terrain terrain, Vector3 point)
        {
            Vector3 p = point - terrain.transform.position; TerrainData d = terrain.terrainData;
            return p.x >= 0 && p.z >= 0 && p.x < d.size.x && p.z < d.size.z && d.GetSteepness(p.x / d.size.x, p.z / d.size.z) <= 18f;
        }
        static bool OtherCoverClear(Context context, Transform ownCover, Vector3 a, Vector3 b, float margin)
        {
            foreach (var pair in context.objects)
            {
                if (!pair.Key.StartsWith("__AarisPersistentCover_", StringComparison.Ordinal) || pair.Value == ownCover) continue;
                MeshCollider collider = pair.Value.GetComponent<MeshCollider>(); if (collider?.sharedMesh == null) continue;
                Bounds local = collider.sharedMesh.bounds;
                Bounds world = new Bounds(pair.Value.TransformPoint(local.center), Vector3.zero);
                for (int i = 0; i < 8; i++) world.Encapsulate(pair.Value.TransformPoint(local.center + Vector3.Scale(local.extents,
                    new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1))));
                world.Expand(new Vector3(margin * 2, 0, margin * 2));
                for (int i = 0; i <= 32; i++)
                {
                    Vector3 point = Vector3.Lerp(a, b, i / 32f);
                    if (point.x >= world.min.x && point.x <= world.max.x && point.z >= world.min.z && point.z <= world.max.z) return false;
                }
            }
            return true;
        }
        static bool Overlap(Window a, Window b)
        { return a.terrainAsset == b.terrainAsset && a.x < b.x + b.width && b.x < a.x + a.width && a.y < b.y + b.height && b.y < a.y + a.height; }
        static Window Candidate(Context context, AarisBattleRoyaleHouseBaker.House house, string geometryFolder, Road[] roads, Request request)
        {
            Check(house.traversalRoutes != null, "AUTHORED_ROUTES_MISSING");
            var route = house.traversalRoutes.FirstOrDefault(r => r.kind == "front_entry");
            Check(route.points != null && route.points.Length >= 3, "AUTHORED_FRONT_ROUTE_MISSING");
            Check(context.objects.TryGetValue("__AarisPersistentCover_" + house.name, out Transform cover), "AUTHORED_COVER_MISSING");
            var collider = cover.GetComponent<MeshCollider>();
            string collisionPath = geometryFolder + "/" + house.style + "_" + house.geometryKey + "_Collision.asset";
            // Asset names may be normalized on import; require the exact mesh
            // path and collider identity from the successful saved apply receipt.
            Check(Vector3.Distance(cover.position, house.position) < .001f && Quaternion.Angle(cover.rotation, house.rotation) < .01f &&
                Vector3.Distance(cover.lossyScale, house.scale) < .001f && collider != null && collider.sharedMesh != null &&
                GlobalObjectId.GetGlobalObjectIdSlow(collider).ToString() == house.colliderId &&
                AssetDatabase.GetAssetPath(collider.sharedMesh) == collisionPath, "AUTHORED_HOUSE_CHANGED");
            Vector3 doorway = cover.TransformPoint(route.points[0]);
            Vector3 outward = Flat(doorway - cover.TransformPoint(route.points[route.points.Length - 1])).normalized;
            Check(outward.sqrMagnitude > .99f, "FRONT_ROUTE_DIRECTION_INVALID");
            Terrain terrain = TerrainAt(context, doorway); if (terrain == null || !Gentle(terrain, doorway)) return null;
            int soil = Array.FindIndex(terrain.terrainData.terrainLayers, l => AssetDatabase.GetAssetPath(l) == SoilLayer);
            if (soil < 0) return null;
            string district = Districts.Single(d => house.name.StartsWith(d + "_", StringComparison.Ordinal));
            Vector3 right = new Vector3(outward.z, 0, -outward.x); uint hash = StableHash(house.name);
            var window = new Window { house = house.name, district = district, terrainAsset = AssetDatabase.GetAssetPath(terrain.terrainData), doorway = doorway,
                outward = outward, right = right, yardCentre = doorway + outward * 1.15f + right * (((hash & 1) == 0 ? -1 : 1) * .65f),
                radiusAcross = 3.2f + (hash % 7) * .16f, radiusOutward = 2.3f + ((hash >> 4) % 5) * .15f,
                noisePhase = (hash % 997) * .013f, nearestRoadEdgeMetres = float.MaxValue, maximumSoilWeight = request.maximumSoilWeight, featherMetres = request.featherMetres };
            foreach (Road road in roads.Where(r => r.name == district + "_Street" || r.name == district + "_Entry"))
            {
                Vector3 centre = Closest(doorway, road.points[0], road.points[1]); Vector3 away = Flat(doorway - centre);
                if (away.magnitude <= road.width * .5f + .6f) continue;
                Vector3 edge = centre + away.normalized * (road.width * .5f + .6f); float distance = Flat(edge - doorway).magnitude;
                if (distance < window.nearestRoadEdgeMetres) { window.nearestRoadEdgeMetres = distance; window.road = road.name; window.roadEdge = edge; }
            }
            Check(Finite(window.nearestRoadEdgeMetres) && window.road != null, "NEAREST_ROAD_UNRESOLVED");
            window.hasApproach = window.nearestRoadEdgeMetres <= 16 && Vector3.Dot(Flat(window.roadEdge - doorway).normalized, outward) >= .15f;
            window.approachReason = window.hasApproach ? "verified_street_edge_within_16m" : window.nearestRoadEdgeMetres > 16 ? "yard_only_street_too_far" : "yard_only_street_behind_facade";
            if (window.hasApproach && !OtherCoverClear(context, cover, doorway, window.roadEdge, 1.1f + window.featherMetres))
            { window.hasApproach = false; window.approachReason = "yard_only_another_building_in_approach"; }
            if (window.hasApproach)
                for (int i = 0; i <= 16; i++)
                    if (!Gentle(terrain, Vector3.Lerp(doorway, window.roadEdge, i / 16f)))
                    { window.hasApproach = false; window.approachReason = "yard_only_slope_or_terrain_edge"; break; }
            float radius = Mathf.Max(window.radiusAcross, window.radiusOutward) * 1.18f;
            Vector3 minimum = window.yardCentre - new Vector3(radius, 0, radius), maximum = window.yardCentre + new Vector3(radius, 0, radius);
            if (window.hasApproach)
            {
                float pad = 1.1f + window.featherMetres;
                minimum = Vector3.Min(minimum, Vector3.Min(doorway, window.roadEdge) - new Vector3(pad, 0, pad));
                maximum = Vector3.Max(maximum, Vector3.Max(doorway, window.roadEdge) + new Vector3(pad, 0, pad));
            }
            TerrainData data = terrain.terrainData; Vector3 origin = terrain.transform.position;
            if (minimum.x <= origin.x + 1 || minimum.z <= origin.z + 1 || maximum.x >= origin.x + data.size.x - 1 || maximum.z >= origin.z + data.size.z - 1) return null;
            window.x = Mathf.FloorToInt((minimum.x - origin.x) / data.size.x * (data.alphamapWidth - 1));
            window.y = Mathf.FloorToInt((minimum.z - origin.z) / data.size.z * (data.alphamapHeight - 1));
            window.width = Mathf.CeilToInt((maximum.x - origin.x) / data.size.x * (data.alphamapWidth - 1)) - window.x + 1;
            window.height = Mathf.CeilToInt((maximum.z - origin.z) / data.size.z * (data.alphamapHeight - 1)) - window.y + 1;
            Check(window.width > 1 && window.height > 1 && window.width <= 256 && window.height <= 256, "ALPHAMAP_WINDOW_EXCEEDS_BUDGET");
            return window;
        }
        static float Weight(Window window, Vector3 point, Road[] roads)
        {
            Vector3 q = Flat(point - window.yardCentre); float x = Vector3.Dot(q, window.right), z = Vector3.Dot(q, window.outward);
            float angle = Mathf.Atan2(z / window.radiusOutward, x / window.radiusAcross);
            float irregular = .10f * Mathf.Sin(angle * 3 + window.noisePhase) + .05f * Mathf.Sin(angle * 5 - window.noisePhase);
            float distance = (Mathf.Sqrt(x * x / (window.radiusAcross * window.radiusAcross) + z * z / (window.radiusOutward * window.radiusOutward)) - 1 - irregular) * window.radiusOutward;
            float weight = Mathf.SmoothStep(0, 1, Mathf.Clamp01(-distance / window.featherMetres));
            if (window.hasApproach)
            {
                Vector3 line = Flat(window.roadEdge - window.doorway); float t = Mathf.Clamp01(Vector3.Dot(Flat(point - window.doorway), line) / Mathf.Max(.001f, line.sqrMagnitude));
                float lateral = Flat(point - Vector3.Lerp(window.doorway, window.roadEdge, t)).magnitude;
                float path = Mathf.SmoothStep(0, 1, Mathf.Clamp01((Mathf.Lerp(1.1f, .8f, t) + window.featherMetres - lateral) / window.featherMetres));
                weight = Mathf.Max(weight, path);
            }
            if (weight <= 0) return 0;
            float roadMargin = float.MaxValue;
            foreach (Road road in roads)
                for (int i = 1; i < road.points.Length; i++)
                    roadMargin = Mathf.Min(roadMargin, Flat(point - Closest(point, road.points[i - 1], road.points[i])).magnitude - road.width * .5f);
            // Preserve asphalt and its immediate edge; the soil approach fades into the existing verge.
            return weight * Mathf.SmoothStep(0, 1, Mathf.Clamp01((roadMargin - .35f) / .75f));
        }
        static float[,,] Proposed(Terrain terrain, Window window, Road[] roads, out int changed)
        {
            TerrainData data = terrain.terrainData; int soil = Array.FindIndex(data.terrainLayers, l => AssetDatabase.GetAssetPath(l) == SoilLayer);
            Check(soil >= 0, "EXISTING_SOIL_LAYER_REQUIRED");
            float[,,] map = data.GetAlphamaps(window.x, window.y, window.width, window.height); changed = 0;
            window.beforeWindowSha256 = HashArray(map);
            for (int y = 0; y < window.height; y++)
                for (int x = 0; x < window.width; x++)
                {
                    Vector3 point = terrain.transform.position + new Vector3((window.x + x) * data.size.x / (data.alphamapWidth - 1), 0, (window.y + y) * data.size.z / (data.alphamapHeight - 1));
                    float mask = Weight(window, point, roads); if (mask <= 0 || !Gentle(terrain, point)) continue;
                    float current = map[y, x, soil], target = Mathf.Max(current, mask * window.maximumSoilWeight);
                    Check(Finite(current) && current >= 0 && current <= 1 && Finite(target), "INVALID_SOIL_WEIGHT");
                    if (target - current < 1f / 255f) continue;
                    float other = 0; for (int l = 0; l < data.alphamapLayers; l++) if (l != soil) other += map[y, x, l];
                    Check(Finite(other) && other > .0001f, "NONFINITE_OR_EMPTY_LAYER_WEIGHTS");
                    for (int l = 0; l < data.alphamapLayers; l++) map[y, x, l] = l == soil ? target : map[y, x, l] * (1 - target) / other;
                    changed++;
                }
            window.proposedWindowSha256 = HashArray(map); return map;
        }
        static string HashArray(Array array)
        {
            using (var sha = SHA256.Create())
            {
                int total = Buffer.ByteLength(array); byte[] block = new byte[Math.Min(65536, Math.Max(1, total))];
                for (int offset = 0; offset < total; offset += block.Length)
                { int count = Math.Min(block.Length, total - offset); Buffer.BlockCopy(array, offset, block, 0, count); sha.TransformBlock(block, 0, count, block, 0); }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0); return Hex(sha.Hash);
            }
        }
        static void VerifyNativeWindow(Window window, float[,,] original, float[,,] proposed, float[,,] saved)
        {
            int layers = proposed.GetLength(2); float sumTolerance = Mathf.Max(2f / 255f, layers * .5f / 255f + .001f);
            Check(saved.GetLength(0) == window.height && saved.GetLength(1) == window.width && saved.GetLength(2) == layers, "NATIVE_WINDOW_DIMENSIONS_CHANGED");
            window.nativeChangedPixels = 0; window.maximumNativeChannelError = 0;
            for (int y = 0; y < window.height; y++) for (int x = 0; x < window.width; x++)
            {
                float sum = 0; bool changed = false;
                for (int layer = 0; layer < layers; layer++)
                {
                    float value = saved[y, x, layer], error = Mathf.Abs(value - proposed[y, x, layer]);
                    Check(Finite(value) && value >= 0 && value <= 1 && error <= 2f / 255f + .00001f, "NATIVE_ALPHAMAP_DIFFERS_FROM_REVIEWED_PIXELS");
                    sum += value; window.maximumNativeChannelError = Mathf.Max(window.maximumNativeChannelError, error);
                    changed |= Mathf.Abs(value - original[y, x, layer]) > .000001f;
                }
                Check(Mathf.Abs(sum - 1) <= sumTolerance, "NATIVE_ALPHAMAP_NOT_NORMALIZED");
                if (changed) window.nativeChangedPixels++;
            }
            Check(window.nativeChangedPixels > 0, "NATIVE_PAINT_WINDOW_DID_NOT_CHANGE");
            window.savedWindowSha256 = HashArray(saved);
        }
        static string OutsideHash(float[,,] alpha, Window[] windows)
        {
            int height = alpha.GetLength(0), width = alpha.GetLength(1), stride = alpha.GetLength(2) * sizeof(float);
            using (var sha = SHA256.Create())
            {
                byte[] row = new byte[width * stride];
                for (int y = 0; y < height; y++)
                {
                    Buffer.BlockCopy(alpha, y * row.Length, row, 0, row.Length);
                    foreach (Window window in windows) if (y >= window.y && y < window.y + window.height) Array.Clear(row, window.x * stride, window.width * stride);
                    sha.TransformBlock(row, 0, row.Length, row, 0);
                }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0); return Hex(sha.Hash);
            }
        }
        static string Prototypes(TerrainData data)
        {
            var text = new StringBuilder();
            foreach (TreePrototype p in data.treePrototypes) text.Append(GuidOf(p.prefab)).Append('|').Append(F(p.bendFactor)).Append('|').Append(p.navMeshLod).Append('\n');
            text.Append("DETAILS\n");
            foreach (DetailPrototype p in data.detailPrototypes)
                text.Append(GuidOf(p.prototype)).Append('|').Append(GuidOf(p.prototypeTexture)).Append('|')
                    .Append(string.Join(",", new[] { p.minWidth, p.maxWidth, p.minHeight, p.maxHeight, p.noiseSpread, p.holeEdgePadding, p.density, p.alignToGround, p.positionJitter, p.targetCoverage }.Select(F)))
                    .Append('|').Append(JsonUtility.ToJson(p.healthyColor)).Append('|').Append(JsonUtility.ToJson(p.dryColor)).Append('|').Append(p.noiseSeed)
                    .Append('|').Append((int)p.renderMode).Append('|').Append(p.useDensityScaling).Append('|').Append(p.useInstancing).Append('|').Append(p.usePrototypeMesh).Append('\n');
            return HashText(text.ToString());
        }
        static void Snapshot(Terrain terrain, TerrainRecord row, Window[] windows, bool after)
        {
            TerrainData data = terrain.terrainData;
            string heights = HashArray(data.GetHeights(0, 0, data.heightmapResolution, data.heightmapResolution));
            string holes = HashArray(data.GetHoles(0, 0, data.holesResolution, data.holesResolution));
            string trees = HashText(JsonUtility.ToJson(new TreeArray { values = data.treeInstances })); string prototypes = Prototypes(data);
            var detailHashes = new List<string>();
            for (int i = 0; i < data.detailPrototypes.Length; i++) detailHashes.Add(HashArray(data.GetDetailLayer(0, 0, data.detailWidth, data.detailHeight, i)));
            string details = HashText(string.Join("\n", detailHashes));
            string[] layers = data.terrainLayers.Select(GuidOf).ToArray();
            string invariant = HashText(string.Join("\n", new[] { heights, holes, trees, prototypes, details, string.Join(",", layers),
                JsonUtility.ToJson(data.size), data.heightmapResolution.ToString(), data.alphamapWidth.ToString(), data.alphamapHeight.ToString(),
                data.detailWidth.ToString(), data.detailHeight.ToString(), data.detailResolutionPerPatch.ToString(), data.alphamapTextureCount.ToString() }));
            float[,,] alpha = data.GetAlphamaps(0, 0, data.alphamapWidth, data.alphamapHeight);
            string alphaHash = HashArray(alpha), outside = OutsideHash(alpha, windows);
            if (after) { row.savedAlphaSha256 = alphaHash; row.savedOutsideWindowsSha256 = outside; row.savedInvariantSha256 = invariant; }
            else
            {
                Check(row.soilLayerIndex >= 0, "SOIL_LAYER_NOT_ALREADY_ASSIGNED");
                for (int y = 0; y < data.alphamapHeight; y++) for (int x = 0; x < data.alphamapWidth; x++)
                    row.existingSoilMaximum = Mathf.Max(row.existingSoilMaximum, alpha[y, x, row.soilLayerIndex]);
                Check(row.existingSoilMaximum >= 1f / 255f, "SOIL_LAYER_ASSIGNED_BUT_UNUSED_NO_NEW_LAYER_WORKLOAD_ALLOWED");
                row.heightSha256 = heights; row.holesSha256 = holes; row.treesSha256 = trees; row.prototypesSha256 = prototypes; row.detailsSha256 = details;
                row.invariantSha256 = invariant; row.alphaSha256 = alphaHash; row.outsideWindowsSha256 = outside;
            }
        }
        static Manifest Prepare(Context context, Request request)
        {
            Source[] sources = SceneSources(); string sceneFingerprint = SceneFingerprint(sources); ReviewEvidence(request, sceneFingerprint);
            Check(File.Exists(HouseReceipt), "APPLIED_HOUSE_RECEIPT_REQUIRED");
            var homes = JsonUtility.FromJson<AarisBattleRoyaleHouseBaker.Manifest>(File.ReadAllText(HouseReceipt));
            Check(homes?.houses != null && homes.houses.Length == 83 && homes.status == "authored_pending_native_visual_and_traversal_review", "EXPECTED_APPLIED_83_HOMES");
            Check(Regex.IsMatch(homes.previewFingerprint ?? "", "^[0-9a-f]{64}$") &&
                homes.houses.All(h => h != null && h.specification != null &&
                    h.specification.style >= 0 && h.specification.style < AarisBattleRoyaleHouseGeometry.Styles.Length &&
                    h.style == AarisBattleRoyaleHouseGeometry.Styles[h.specification.style] &&
                    Regex.IsMatch(h.geometryKey ?? "", "^[0-9a-f]{20}$")) &&
                homes.houses.Select(h => h.scene + "/" + h.name).Distinct(StringComparer.Ordinal).Count() == 83,
                "APPLIED_HOUSE_IDENTITIES_INVALID");
            string geometryFolder = HouseAssets + "/Geometry_" + homes.previewFingerprint.Substring(0, 12);
            TerrainLayer layer = AssetDatabase.LoadAssetAtPath<TerrainLayer>(SoilLayer); Check(layer != null && !EditorUtility.IsDirty(layer), "PRESERVE_EXISTING_SOIL_LAYER");
            Road[] roads = Roads(context); var chosen = new List<Window>();
            foreach (string district in Districts)
            {
                Window[] candidates = homes.houses.Where(h => h.name.StartsWith(district + "_", StringComparison.Ordinal))
                    .Select(h => Candidate(context, h, geometryFolder, roads, request)).Where(w => w != null)
                    .OrderByDescending(w => w.hasApproach).ThenBy(w => StableHash(w.house)).ToArray();
                var districtChosen = new List<Window>();
                foreach (Window candidate in candidates)
                {
                    if (districtChosen.Any(w => Flat(w.doorway - candidate.doorway).magnitude < 16 || Overlap(w, candidate))) continue;
                    Terrain terrain = context.terrains.Single(t => AssetDatabase.GetAssetPath(t.terrainData) == candidate.terrainAsset);
                    Proposed(terrain, candidate, roads, out int changed); if (changed < 4) continue;
                    candidate.predictedChangedPixels = changed; districtChosen.Add(candidate); if (districtChosen.Count == 3) break;
                }
                Check(districtChosen.Count == 3, "THREE_SAFE_SOIL_YARDS_UNAVAILABLE_" + district); chosen.AddRange(districtChosen);
            }
            Window[] windows = chosen.OrderBy(w => w.district, StringComparer.Ordinal).ThenBy(w => w.house, StringComparer.Ordinal).ToArray();
            // Separate windows must not overlap: each reviewed proposed hash is applied once, from its own original pixels.
            for (int i = 0; i < windows.Length; i++) for (int j = i + 1; j < windows.Length; j++)
                Check(!Overlap(windows[i], windows[j]), "PAINT_WINDOWS_OVERLAP_REQUIRES_RESELECTION");
            TerrainRecord[] terrains = context.terrains.Select(t =>
            {
                TerrainData d = t.terrainData; string path = AssetDatabase.GetAssetPath(d); Check(File.Exists(path) && File.Exists(path + ".meta"), "TERRAIN_NATIVE_ASSET_MISSING");
                return new TerrainRecord { path = path, guid = GuidOf(d), sourceSha256 = HashFile(path), metaSha256 = HashFile(path + ".meta"),
                    position = t.transform.position, size = d.size, alphaWidth = d.alphamapWidth, alphaHeight = d.alphamapHeight, layerCount = d.alphamapLayers,
                    layerGuids = d.terrainLayers.Select(GuidOf).ToArray(), alphaTextureCount = d.alphamapTextureCount,
                    soilLayerIndex = Array.FindIndex(d.terrainLayers, l => AssetDatabase.GetAssetPath(l) == SoilLayer), drawInstanced = t.drawInstanced,
                    shader = t.materialTemplate?.shader?.name ?? "terrain_default", affected = windows.Any(w => w.terrainAsset == path) };
            }).ToArray();
            foreach (TerrainRecord terrain in terrains.Where(t => t.affected))
                Snapshot(context.terrains.Single(t => AssetDatabase.GetAssetPath(t.terrainData) == terrain.path), terrain, windows.Where(w => w.terrainAsset == terrain.path).ToArray(), false);
            var manifest = new Manifest { status = "preview_only_no_terrain_changed", run = request.run, sceneFingerprint = sceneFingerprint, terrainFingerprint = TerrainFingerprint(terrains),
                sceneSources = sources, terrains = terrains, windows = windows, roads = roads, selectedHomes = windows.Length, houseReceiptSha256 = HashFile(HouseReceipt),
                reviewedAfterSha256 = HashFile(request.reviewedAfterReport), mapLayoutSha256 = HashFile(LayoutPath), soilDependencyHash = AssetDatabase.GetAssetDependencyHash(SoilLayer).ToString() };
            Check(SceneFingerprint(SceneSources()) == manifest.sceneFingerprint && terrains.All(t => HashFile(t.path) == t.sourceSha256 && HashFile(t.path + ".meta") == t.metaSha256), "PREVIEW_SOURCE_BYTES_CHANGED");
            manifest.previewFingerprint = HashText(JsonUtility.ToJson(manifest)); manifest.createdUtc = DateTime.UtcNow.ToString("O"); return manifest;
        }
        static void Write(string path, Manifest manifest)
        { Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, JsonUtility.ToJson(manifest, true)); }
        static string RunFolder(Request request) { return Work + "/" + request.run; }
        [MenuItem("Aaris/World/Residential Upgrade/7 Preview Modest Ground Wear")]
        public static void Preview()
        {
            Check(!busy, "ALREADY_RUNNING"); busy = true;
            try
            {
                Request request = ReadRequest(); using (var context = new Context())
                {
                    Manifest manifest = Prepare(context, request);
                    Write(RunFolder(request) + "/preview_" + manifest.previewFingerprint + ".json", manifest);
                    Write(RunFolder(request) + "/preview.json", manifest);
                    Debug.Log("AARIS_GROUNDING_PREVIEW homes=12; native assets unchanged; fingerprint=" + manifest.previewFingerprint);
                }
            }
            finally { busy = false; }
        }
        [MenuItem("Aaris/World/Residential Upgrade/8 Apply Reviewed Ground Wear")]
        public static void Apply()
        {
            Check(!busy, "ALREADY_RUNNING"); busy = true; Manifest current = null; string receiptPath = null;
            try
            {
                Request request = ReadRequest(); string folder = RunFolder(request); receiptPath = folder + "/receipt.json";
                Check(request.principalReviewedHouseAfter && request.criticReviewedHouseAfter && request.principalReviewedGroundingPreview && request.criticReviewedGroundingPreview, "BOTH_REVIEWERS_REQUIRED");
                Check(File.Exists(folder + "/preview.json"), "SAVED_PREVIEW_REQUIRED");
                if (File.Exists(receiptPath))
                {
                    var old = JsonUtility.FromJson<Manifest>(File.ReadAllText(receiptPath));
                    Check(old != null && old.status == "painted_pending_native_visual_review" && old.previewFingerprint == request.previewFingerprint &&
                        old.sceneFingerprint == SceneFingerprint(SceneSources()) && old.terrains.All(t => HashFile(t.path) == t.savedSha256 && HashFile(t.path + ".meta") == t.metaSha256), "EXISTING_RECEIPT_REQUIRES_DIAGNOSIS");
                    Debug.Log("AARIS_GROUNDING_ALREADY_APPLIED; no second paint"); return;
                }
                var reviewed = JsonUtility.FromJson<Manifest>(File.ReadAllText(folder + "/preview.json"));
                using (var context = new Context())
                {
                    current = Prepare(context, request);
                    Check(reviewed != null && current.previewFingerprint == reviewed.previewFingerprint && current.previewFingerprint == request.previewFingerprint && current.terrainFingerprint == request.expectedTerrainFingerprint, "FRESH_PREVIEW_OR_TERRAIN_MISMATCH");
                    current.backupFolder = folder + "/backup_" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ");
                    foreach (TerrainRecord terrain in current.terrains)
                        foreach (string path in new[] { terrain.path, terrain.path + ".meta" })
                        {
                            string target = Path.Combine(current.backupFolder, path); Directory.CreateDirectory(Path.GetDirectoryName(target)); File.Copy(path, target, false);
                            Check(HashFile(path) == HashFile(target), "TERRAIN_BACKUP_HASH_MISMATCH");
                        }
                    current.status = "backed_up_before_first_alphamap_write"; Write(receiptPath, current);
                    foreach (Window window in current.windows)
                    {
                        Terrain terrain = context.terrains.Single(t => AssetDatabase.GetAssetPath(t.terrainData) == window.terrainAsset);
                        string original = window.beforeWindowSha256, proposed = window.proposedWindowSha256;
                        float[,,] alpha = Proposed(terrain, window, current.roads, out int changed);
                        Check(window.beforeWindowSha256 == original && window.proposedWindowSha256 == proposed && changed == window.predictedChangedPixels, "PAINT_PIXELS_CHANGED_SINCE_PREVIEW");
                        float[,,] before = terrain.terrainData.GetAlphamaps(window.x, window.y, window.width, window.height);
                        terrain.terrainData.SetAlphamaps(window.x, window.y, alpha);
                        VerifyNativeWindow(window, before, alpha, terrain.terrainData.GetAlphamaps(window.x, window.y, window.width, window.height));
                        current.changedPixels += window.nativeChangedPixels;
                    }
                    foreach (TerrainRecord row in current.terrains.Where(t => t.affected))
                    {
                        Terrain terrain = context.terrains.Single(t => AssetDatabase.GetAssetPath(t.terrainData) == row.path);
                        terrain.terrainData.SetBaseMapDirty(); terrain.Flush();
                        Snapshot(terrain, row, current.windows.Where(w => w.terrainAsset == row.path).ToArray(), true);
                        Check(row.outsideWindowsSha256 == row.savedOutsideWindowsSha256 && row.invariantSha256 == row.savedInvariantSha256, "NATIVE_TERRAIN_PRESERVATION_FAILED");
                        Check(row.alphaSha256 != row.savedAlphaSha256, "NO_NATIVE_ALPHAMAP_CHANGE");
                    }
                    current.outsideWindowsUnchanged = true; current.heightsTreesDetailsLayersUnchanged = true;
                    CleanEditor();
                    Check(SceneFingerprint(SceneSources()) == current.sceneFingerprint && AssetDatabase.GetAssetDependencyHash(SoilLayer).ToString() == current.soilDependencyHash, "SCENE_OR_SOIL_LAYER_CHANGED");
                    foreach (TerrainRecord row in current.terrains)
                    {
                        TerrainData data = context.terrains.Single(t => AssetDatabase.GetAssetPath(t.terrainData) == row.path).terrainData;
                        if (row.affected)
                        {
                            EditorUtility.SetDirty(data); AssetDatabase.SaveAssetIfDirty(data);
                            foreach (Texture2D alpha in data.alphamapTextures) if (EditorUtility.IsDirty(alpha)) AssetDatabase.SaveAssetIfDirty(alpha);
                        }
                        row.savedSha256 = HashFile(row.path);
                        Check(!TerrainDirty(data) && HashFile(row.path + ".meta") == row.metaSha256 &&
                            (row.affected ? row.savedSha256 != row.sourceSha256 : row.savedSha256 == row.sourceSha256), "SAVED_TERRAIN_OR_META_MISMATCH");
                    }
                    current.scenesUnchanged = SceneFingerprint(SceneSources()) == current.sceneFingerprint && current.sceneSources.All(s => HashFile(s.path + ".meta") == s.metaSha256);
                    Check(current.scenesUnchanged, "SCENE_BYTES_CHANGED");
                    current.status = "painted_pending_native_visual_review"; Write(receiptPath, current);
                    Debug.Log("AARIS_GROUNDING_SAVED homes=12; heights/vegetation/layers/outside windows unchanged; matching native photographs required");
                }
            }
            catch (Exception error)
            {
                if (current != null && receiptPath != null) { current.status = "interrupted_preserve_dirty_terrain_and_private_backup"; current.reason = error.Message; Write(receiptPath, current); }
                throw;
            }
            finally { busy = false; }
        }
    }
}
#endif
