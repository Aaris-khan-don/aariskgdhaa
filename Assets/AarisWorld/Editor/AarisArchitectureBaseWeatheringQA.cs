#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Unity.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>Read-only proof that the opt-in Wall shader receives physical floor UVs, including saved HLODs.</summary>
    public static class AarisArchitectureBaseWeatheringQA
    {
        const string Main = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string Root = "Assets/AarisWorld/Generated/BattleRoyaleHomes";
        const string ShaderPath = "Assets/AarisWorld/Surfaces/AarisWeatheredArchitecture.shader";
        const string OwnPath = "Assets/AarisWorld/Editor/AarisArchitectureBaseWeatheringQA.cs";
        const string Work = "/tmp/aaris-world-upgrade/base-weathering";
        const string Property = "_BaseWeathering";
        const float Strength = .18f;
        static bool busy;

        [Serializable] public sealed class SourceFile { public string path, sha256; }
        [Serializable] public sealed class Surface
        {
            public string house, scene, renderer, mesh;
            public int lod, wallTriangles, affectedCorners;
            public float maximumUvHeightError;
        }
        [Serializable] public sealed class Proxy
        {
            public string group, mesh;
            public int wallCorners;
            public bool indexedUvColorNormalPositionMatch;
        }
        [Serializable] public sealed class Report
        {
            public string status, reason, observedUtc, sourceFingerprint;
            public string scope = "Read-only saved Wall-material UV/normal/RGBA eligibility and copied HLOD inputs. Shader compilation, visual acceptance and device performance are separate gates.";
            public float materialStrength;
            public int authoredHouses, sourceRenderers, wallRenderers, hlodGroups, hlodWallGroups;
            public long affectedCorners;
            public bool sourceFilesUnchanged, sceneStateRestored;
            public Surface[] surfaces;
            public Proxy[] proxies;
            public SourceFile[] files;
        }
        [Serializable] sealed class EnableReceipt
        {
            public string status, inspectionFingerprint, inspectionSha256, beforeWallHash, afterWallHash, backupFolder, observedUtc;
            public float strength;
            public bool nonWallSourcesUnchanged, materialGuidUnchanged;
        }
        sealed class MeshData
        {
            internal Vector3[] positions, normals;
            internal Vector2[] uv;
            internal Color[] colors;
            internal int[][] indices;
            internal MeshData(Mesh mesh)
            {
                Check(mesh != null && (!AssetDatabase.Contains(mesh) || !EditorUtility.IsDirty(mesh)), "PRESERVE_DIRTY_MESH");
                foreach (VertexAttribute channel in new[] { VertexAttribute.Position, VertexAttribute.Normal, VertexAttribute.TexCoord0, VertexAttribute.Color })
                    Check(mesh.HasVertexAttribute(channel), "MISSING_REQUIRED_MESH_CHANNEL_" + mesh.name);
                using (Mesh.MeshDataArray array = MeshUtility.AcquireReadOnlyMeshData(mesh))
                {
                    Mesh.MeshData data = array[0];
                    using (var values = new NativeArray<Vector3>(data.vertexCount, Allocator.Temp)) { data.GetVertices(values); positions = values.ToArray(); }
                    using (var values = new NativeArray<Vector3>(data.vertexCount, Allocator.Temp)) { data.GetNormals(values); normals = values.ToArray(); }
                    using (var values = new NativeArray<Vector2>(data.vertexCount, Allocator.Temp)) { data.GetUVs(0, values); uv = values.ToArray(); }
                    using (var values = new NativeArray<Color>(data.vertexCount, Allocator.Temp)) { data.GetColors(values); colors = values.ToArray(); }
                    indices = new int[data.subMeshCount][];
                    for (int i = 0; i < indices.Length; i++)
                    {
                        var part = data.GetSubMesh(i); Check(part.topology == MeshTopology.Triangles && part.indexCount % 3 == 0, "TRIANGLES_REQUIRED");
                        using (var values = new NativeArray<int>(part.indexCount, Allocator.Temp)) { data.GetIndices(values, i, true); indices[i] = values.ToArray(); }
                    }
                }
            }
        }
        static void Check(bool valid, string message) { if (!valid) throw new InvalidOperationException("AARIS_BASE_WEATHERING_" + message); }
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static string Hash(byte[] bytes) { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        static string HashFile(string path) { using (var sha = SHA256.Create()) using (var stream = File.OpenRead(path)) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant(); }
        static void Track(Dictionary<string, string> files, string path)
        {
            Check(!string.IsNullOrEmpty(path) && path.StartsWith("Assets/", StringComparison.Ordinal) && File.Exists(path), "SAVED_ASSET_REQUIRED_" + path);
            foreach (string item in new[] { path, path + ".meta" })
            {
                Check(File.Exists(item), "SOURCE_OR_META_MISSING_" + item);
                if (!files.ContainsKey(item)) files.Add(item, HashFile(item));
            }
        }
        static bool SamePose(Transform a, Transform b) => Vector3.Distance(a.position, b.position) < .001f &&
            Quaternion.Angle(a.rotation, b.rotation) < .01f && Vector3.Distance(a.lossyScale, b.lossyScale) < .001f;
        static void Write(string name, object value) { Directory.CreateDirectory(Work); File.WriteAllText(Work + "/" + name, JsonUtility.ToJson(value, true)); }

        // Finite cold batch entry; the reusable inspector still preserves its caller's scene setup.
        public static void InspectSavedMain()
        {
            Check(Application.isBatchMode && Environment.GetCommandLineArgs().Count(a => a == "-quit") == 1, "INSPECTION_REQUIRES_BATCHMODE_AND_QUIT");
            Check(!busy && !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling && !EditorApplication.isUpdating, "EDITOR_BUSY");
            AarisWorldArtReview.PrepareSavedMainForReview();
            Inspect();
        }

        [MenuItem("Aaris/World Art/Inspect shared wall base weathering inputs")]
        public static void Inspect()
        {
            Check(!busy && !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling && !EditorApplication.isUpdating, "EDITOR_BUSY");
            busy = true;
            var report = new Report { status = "inspecting", observedUtc = DateTime.UtcNow.ToString("O") };
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            var rows = new List<Surface>(); var proxies = new List<Proxy>();
            var allowed = new HashSet<Renderer>(); var knownFar = new HashSet<Renderer>();
            var meshData = new Dictionary<Mesh, MeshData>(); var opened = new List<Scene>();
            Scene[] originalScenes = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).ToArray();
            Scene active = SceneManager.GetActiveScene(); Exception failure = null;
            try
            {
                Check(originalScenes.All(s => !s.isDirty), "PRESERVE_UNSAVED_SCENES");
                Scene main = SceneManager.GetSceneByPath(Main); Check(main.IsValid() && main.isLoaded, "OPEN_SAVED_MAIN_SCENE");
                var wall = AssetDatabase.LoadAssetAtPath<Material>(Root + "/Wall.mat");
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
                Check(wall != null && shader != null && wall.shader == shader && wall.enableInstancing && !EditorUtility.IsDirty(wall) && wall.HasProperty(Property), "SHARED_WALL_SHADER_REQUIRED");
                report.materialStrength = wall.GetFloat(Property);
                Check(report.materialStrength == 0f || report.materialStrength == Strength, "UNREVIEWED_STRENGTH");
                Vector2 tiling = wall.GetTextureScale("_BaseMap"), offset = wall.GetTextureOffset("_BaseMap");
                Check(Finite(tiling.x) && Finite(tiling.y) && tiling.y > .0001f && Finite(offset.x) && Finite(offset.y), "POSITIVE_FINITE_WALL_UV_TILING_REQUIRED");
                Track(files, ShaderPath); Track(files, OwnPath); Track(files, "Assets/AarisWorld/Editor/AarisArchitectureMaterials.cs");
                Track(files, "Assets/AarisWorld/Editor/AarisBattleRoyaleHouseGeometry.cs");
                Track(files, "Assets/AarisWorld/Editor/AarisChunkHlodBaker.cs");
                foreach (string name in new[] { "Wall", "Roof", "Trim", "Timber", "Brick" })
                {
                    string path = Root + "/" + name + ".mat"; var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                    Check(material != null && material.shader == shader && !EditorUtility.IsDirty(material) && material.HasProperty(Property), "EXPECTED_SHARED_MATERIAL_" + name);
                    if (name != "Wall") Check(material.GetFloat(Property) == 0f, "ONLY_WALL_MAY_ENABLE_WEATHERING");
                    Track(files, path);
                }
                string privateRecipe = "/tmp/aaris-world-upgrade/house-apply-receipt.json";
                string recipePath = File.Exists(privateRecipe) ? privateRecipe : Root + "/AuthoringManifest.json";
                var recipe = AarisBattleRoyaleHouseBaker.PreviousReceipt();
                Check(recipe != null && recipe.status == "authored_pending_native_visual_and_traversal_review" && recipe.houses != null && recipe.houses.Length == 83 &&
                    recipe.detailScenes == 13 && !string.IsNullOrEmpty(recipe.previewFingerprint) && recipe.previewFingerprint.Length == 64, "COMPLETE_CURRENT_HOUSE_RECIPE_REQUIRED");
                // The durable manifest is always source-bound; a present private receipt must agree.
                Track(files, Root + "/AuthoringManifest.json");
                if (recipePath == privateRecipe) Check(HashFile(privateRecipe) == HashFile(Root + "/AuthoringManifest.json"), "PRIVATE_DURABLE_RECIPE_DIFFER");
                // House-bearing chunks are a subset of the saved scene inventory.
                // The recipe source identities include all 13 saved detail scenes.
                // Its source hashes describe pre-Apply scenes; Track below binds current bytes.
                string[] chunks = Directory.GetFiles("Assets/AarisWorld/Scenes/Chunks", "*.unity")
                    .Where(p => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(p), "^Aaris_(District_[A-Za-z]+|ForestLookout)_Detail\\.unity$"))
                    .Select(p => p.Replace('\\', '/')).OrderBy(p => p, StringComparer.Ordinal).ToArray();
                Check(chunks.Length == 13 && recipe.sourceFiles != null && recipe.sourceFiles.Length == 14 &&
                    recipe.sourceFiles.Select(f => f.path).Distinct(StringComparer.Ordinal).Count() == 14 && recipe.sourceFiles.Count(f => f.path == Main) == 1 &&
                    recipe.sourceFiles.Select(f => f.path).Where(p => p != Main).OrderBy(p => p, StringComparer.Ordinal).SequenceEqual(chunks) &&
                    recipe.houses.All(h => chunks.Contains(h.scene)), "THIRTEEN_SAVED_DETAIL_SCENES_REQUIRED");
                foreach (string path in new[] { Main }.Concat(chunks))
                {
                    Track(files, path); Scene scene = SceneManager.GetSceneByPath(path);
                    if (!scene.IsValid() || !scene.isLoaded) opened.Add(EditorSceneManager.OpenScene(path, OpenSceneMode.Additive));
                }
                var owners = main.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Transform>(true)).GroupBy(t => t.name).ToDictionary(g => g.Key, g => g.ToArray());
                var identities = new HashSet<string>(StringComparer.Ordinal);
                string geometry = Root + "/Geometry_" + recipe.previewFingerprint.Substring(0, 12) + "/";
                foreach (var house in recipe.houses)
                {
                    Check(identities.Add(house.scene + "/" + house.name) && house.specification != null && Finite(house.specification.scale) && house.specification.scale > 0, "HOUSE_SPECIFICATION_IDENTITY");
                    GameObject[] roots = SceneManager.GetSceneByPath(house.scene).GetRootGameObjects().Where(r => r.name == house.name).ToArray();
                    Check(roots.Length == 1, "SAVED_HOUSE_ROOT_NOT_UNIQUE_" + house.name); Transform root = roots[0].transform;
                    Check(Vector3.Distance(root.position, house.position) < .001f && Quaternion.Angle(root.rotation, house.rotation) < .01f &&
                        Vector3.Distance(root.lossyScale, house.scale) < .001f && Vector3.Distance(root.lossyScale, Vector3.one * house.specification.scale) < .001f &&
                        Vector3.Dot(root.up, Vector3.up) > .99999f, "HOUSE_PHYSICAL_HEIGHT_TRANSFORM_UNSUPPORTED_" + house.name);
                    var lod = roots[0].GetComponent<LODGroup>(); Check(lod != null && lod.lodCount == 3, "THREE_LODS_REQUIRED_" + house.name);
                    LOD[] levels = lod.GetLODs();
                    for (int l = 0; l < 3; l++)
                    {
                        Check(levels[l].renderers.Length == 1 && levels[l].renderers[0] is MeshRenderer, "ONE_NATIVE_RENDERER_PER_LOD");
                        var renderer = (MeshRenderer)levels[l].renderers[0]; Mesh mesh = renderer.GetComponent<MeshFilter>()?.sharedMesh;
                        Check(mesh != null && SamePose(renderer.transform, root) && AssetDatabase.GetAssetPath(mesh) == geometry + house.style + "_" + house.geometryKey + "_LOD" + l + ".asset", "SAVED_LOD_PROVENANCE_" + house.name);
                        if (renderer.sharedMaterials.Contains(wall)) InspectSurface(renderer, house, l, wall, allowed, meshData, files, rows);
                    }
                    Check(owners.TryGetValue("__AarisPersistentCover_" + house.name, out Transform[] covers) && covers.Length == 1, "MAIN_COVER_NOT_UNIQUE_" + house.name);
                    var member = covers[0].GetComponent<AarisChunkFallbackVisibility>();
                    Check(AarisChunkHlodBaker.TryReadSilhouette(member, out var far), "NATIVE_FALLBACK_REQUIRED_" + house.name);
                    Check(SamePose(far.renderer.transform, root) && AssetDatabase.GetAssetPath(far.mesh) == geometry + house.style + "_" + house.geometryKey + "_LOD2.asset", "FALLBACK_PROVENANCE_" + house.name);
                    if (far.materials.Contains(wall)) { InspectSurface(far.renderer, house, 2, wall, allowed, meshData, files, rows); knownFar.Add(far.renderer); }
                }
                report.authoredHouses = identities.Count;
                var groups = main.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<AarisChunkHlodGroup>(true)).OrderBy(g => g.name, StringComparer.Ordinal).ToArray();
                Check(groups.Length == 22, "EXPECTED_22_NATIVE_HLOD_GROUPS"); report.hlodGroups = groups.Length;
                foreach (var group in groups)
                {
                    var serialized = new SerializedObject(group); var proxy = serialized.FindProperty("proxy")?.objectReferenceValue as MeshRenderer;
                    Check(proxy != null, "HLOD_PROXY_REQUIRED_" + group.name);
                    if (!proxy.sharedMaterials.Contains(wall)) continue;
                    var members = serialized.FindProperty("members");
                    Check(members != null && members.isArray && members.arraySize >= 2 && proxy.transform.rotation == Quaternion.identity && proxy.transform.lossyScale == Vector3.one, "HLOD_TRANSFORM_OR_MEMBERS_UNSUPPORTED");
                    var sources = new List<AarisChunkHlodBaker.Source>();
                    for (int i = 0; i < members.arraySize; i++)
                    {
                        var member = members.GetArrayElementAtIndex(i).objectReferenceValue as AarisChunkFallbackVisibility;
                        Check(AarisChunkHlodBaker.TryReadSilhouette(member, out var source), "HLOD_MEMBER_INVALID");
                        if (source.materials.Contains(wall)) Check(knownFar.Contains(source.renderer), "UNREGISTERED_HLOD_WALL_SOURCE");
                        sources.Add(source);
                    }
                    Mesh saved = proxy.GetComponent<MeshFilter>()?.sharedMesh;
                    Check(saved != null && !EditorUtility.IsDirty(saved) && proxy.sharedMaterials.Length == saved.subMeshCount &&
                        proxy.sharedMaterials.Distinct().Count() == proxy.sharedMaterials.Length &&
                        new HashSet<Material>(sources.SelectMany(s => s.materials)).SetEquals(proxy.sharedMaterials), "HLOD_MATERIAL_LAYOUT_CHANGED");
                    Track(files, AssetDatabase.GetAssetPath(saved));
                    Mesh combined = AarisChunkHlodBaker.Combine(sources, proxy.sharedMaterials, proxy.transform.position);
                    Check(combined != null, "HLOD_RECONSTRUCTION_FAILED");
                    try
                    {
                        var before = new MeshData(saved); var current = new MeshData(combined);
                        var row = new Proxy { group = group.name, mesh = AssetDatabase.GetAssetPath(saved) };
                        for (int s = 0; s < proxy.sharedMaterials.Length; s++) if (proxy.sharedMaterials[s] == wall)
                        {
                            Check(before.indices[s].Length == current.indices[s].Length, "HLOD_WALL_INDEX_COUNT_MISMATCH");
                            for (int i = 0; i < before.indices[s].Length; i++)
                            {
                                int a = before.indices[s][i], b = current.indices[s][i];
                                Check((before.positions[a] - current.positions[b]).sqrMagnitude < 1e-8f &&
                                    (before.normals[a] - current.normals[b]).sqrMagnitude < 1e-8f &&
                                    (before.uv[a] - current.uv[b]).sqrMagnitude < 1e-8f && before.colors[a].Equals(current.colors[b]), "HLOD_WALL_INPUTS_NOT_COPIED");
                                row.wallCorners++;
                            }
                        }
                        Check(row.wallCorners > 0 && allowed.Add(proxy), "EMPTY_OR_DUPLICATE_HLOD_WALL_PROXY");
                        row.indexedUvColorNormalPositionMatch = true; proxies.Add(row);
                    }
                    finally { Object.DestroyImmediate(combined); }
                }
                foreach (Scene scene in Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt))
                {
                    if (!scene.isLoaded) continue;
                    foreach (Renderer renderer in scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Renderer>(true)))
                        if (renderer.sharedMaterials.Contains(wall))
                        {
                            Check(renderer is MeshRenderer && allowed.Contains(renderer), "UNSUPPORTED_WALL_RENDERER_" + scene.path + "/" + renderer.name);
                            report.wallRenderers++;
                        }
                    Check(!scene.isDirty, "AUDIT_DIRTIED_SCENE");
                }
                report.sourceRenderers = rows.Count; report.hlodWallGroups = proxies.Count; report.affectedCorners = rows.Sum(r => (long)r.affectedCorners);
                Check(report.wallRenderers == allowed.Count && report.affectedCorners > 0 && report.hlodWallGroups > 0, "COMPLETE_WALL_CENSUS_REQUIRED");
                report.status = "passed";
            }
            catch (Exception error) { failure = error; report.status = "failed"; report.reason = error.GetType().Name + ": " + error.Message; }
            finally
            {
                try
                {
                    for (int i = opened.Count - 1; i >= 0; i--)
                    {
                        Check(opened[i].IsValid() && opened[i].isLoaded && !opened[i].isDirty, "PRESERVE_CHANGED_AUDIT_SCENE");
                        Check(EditorSceneManager.CloseScene(opened[i], true), "CANNOT_RESTORE_OPEN_SCENES");
                    }
                    // Setting the already active scene can return false. Verify the
                    // actual final identity below instead of treating that no-op as failure.
                    if (active.IsValid() && active.isLoaded && SceneManager.GetActiveScene() != active) SceneManager.SetActiveScene(active);
                    report.sceneStateRestored = SceneManager.sceneCount == originalScenes.Length &&
                        originalScenes.Select((s, i) => s == SceneManager.GetSceneAt(i) && !s.isDirty).All(v => v) && SceneManager.GetActiveScene() == active;
                    report.sourceFilesUnchanged = files.All(f => File.Exists(f.Key) && HashFile(f.Key) == f.Value);
                    Check(report.sceneStateRestored && report.sourceFilesUnchanged, "AUDIT_CHANGED_SOURCE_OR_SCENE_STATE");
                }
                catch (Exception error) { if (failure == null) failure = error; report.status = "failed"; report.reason += " | " + error.Message; }
                report.surfaces = rows.ToArray(); report.proxies = proxies.ToArray();
                report.files = files.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => new SourceFile { path = f.Key, sha256 = f.Value }).ToArray();
                report.sourceFingerprint = Hash(Encoding.UTF8.GetBytes(string.Join("\n", report.files.Select(f => f.path + "|" + f.sha256)) + "|" + report.materialStrength.ToString("R", CultureInfo.InvariantCulture)));
                try { Write("inspection.json", report); } finally { busy = false; }
            }
            if (failure != null) throw new InvalidOperationException(report.reason, failure);
            Debug.Log("AARIS_BASE_WEATHERING_INPUTS_PASS " + report.sourceFingerprint + " wall_renderers=" + report.wallRenderers + " strength=" + report.materialStrength);
        }

        static void InspectSurface(MeshRenderer renderer, AarisBattleRoyaleHouseBaker.House house, int lod, Material wall,
            HashSet<Renderer> allowed, Dictionary<Mesh, MeshData> cache, Dictionary<string, string> files, List<Surface> rows)
        {
            Check(allowed.Add(renderer), "RENDERER_REGISTERED_TWICE"); Mesh mesh = renderer.GetComponent<MeshFilter>()?.sharedMesh;
            Check(mesh != null && renderer.sharedMaterials.Length == mesh.subMeshCount && renderer.sharedMaterials.Count(m => m == wall) == 1, "WALL_MATERIAL_LAYOUT_INVALID");
            Track(files, AssetDatabase.GetAssetPath(mesh));
            if (!cache.TryGetValue(mesh, out MeshData data)) { data = new MeshData(mesh); cache.Add(mesh, data); }
            var row = new Surface { house = house.name, scene = renderer.gameObject.scene.path, renderer = renderer.name, mesh = AssetDatabase.GetAssetPath(mesh), lod = lod };
            int slot = Array.IndexOf(renderer.sharedMaterials, wall); int[] corners = data.indices[slot];
            Matrix4x4 normalMatrix = renderer.worldToLocalMatrix.transpose;
            for (int i = 0; i < corners.Length; i += 3)
            {
                Vector3 firstNormal = normalMatrix.MultiplyVector(data.normals[corners[i]]).normalized;
                for (int k = 0; k < 3; k++)
                {
                    int v = corners[i + k]; Vector3 point = data.positions[v], normal = normalMatrix.MultiplyVector(data.normals[v]).normalized;
                    Color pigment = data.colors[v]; Vector2 uv = data.uv[v];
                    Check(Finite(point.x) && Finite(point.y) && Finite(point.z) && Finite(uv.x) && Finite(uv.y) &&
                        Finite(normal.x) && Finite(normal.y) && Finite(normal.z) && normal.sqrMagnitude > .99f &&
                        Finite(pigment.r) && Finite(pigment.g) && Finite(pigment.b) && Finite(pigment.a) && pigment.a >= 0 && pigment.a <= 1,
                        "NONFINITE_OR_INVALID_WALL_INPUT");
                    // Flat faces ensure a triangle cannot interpolate across the normal gate
                    // even when its three corners would individually be excluded.
                    Check((normal - firstNormal).sqrMagnitude < 1e-8f, "SMOOTH_WALL_NORMAL_FIELD_UNSUPPORTED");
                    if (Mathf.Abs(normal.y) >= .25f) continue;
                    float height = (point.y - house.specification.localOrigin.y) * house.specification.scale;
                    float error = Mathf.Abs(uv.y - height); row.maximumUvHeightError = Mathf.Max(row.maximumUvHeightError, error);
                    Check(error <= .0001f, "WALL_UV_IS_NOT_PHYSICAL_FLOOR_HEIGHT_" + house.name + "/LOD" + lod);
                    row.affectedCorners++;
                }
                row.wallTriangles++;
            }
            Check(row.wallTriangles > 0 && row.affectedCorners > 0, "EMPTY_WALL_SCOPE"); rows.Add(row);
        }

        [MenuItem("Aaris/World Art/Enable wall base weathering after fresh input inspection")]
        public static void EnableAfterInspection()
        {
            Check(!busy && !EditorApplication.isCompiling && !EditorApplication.isUpdating && !EditorApplication.isPlayingOrWillChangePlaymode, "EDITOR_BUSY");
            string path = Work + "/inspection.json";
            Check(File.Exists(path) && !File.Exists(Work + "/enable-receipt.json"), "FRESH_INSPECTION_AND_SINGLE_ENABLE_REQUIRED");
            var report = JsonUtility.FromJson<Report>(File.ReadAllText(path));
            Check(report != null && report.status == "passed" && report.materialStrength == 0f && report.sourceFilesUnchanged && report.sceneStateRestored &&
                report.authoredHouses == 83 && report.hlodGroups == 22 && report.sourceRenderers > 0 && report.hlodWallGroups > 0 &&
                report.wallRenderers == report.sourceRenderers + report.hlodWallGroups && report.affectedCorners > 0 &&
                report.surfaces != null && report.surfaces.Length == report.sourceRenderers && report.surfaces.All(s => s.maximumUvHeightError <= .0001f && s.affectedCorners > 0) &&
                report.proxies != null && report.proxies.Length == report.hlodWallGroups && report.proxies.All(p => p.indexedUvColorNormalPositionMatch && p.wallCorners > 0) &&
                report.files != null && report.files.Length > 0 && report.files.All(f => File.Exists(f.path) && HashFile(f.path) == f.sha256) &&
                new[] { OwnPath, ShaderPath, Root + "/Wall.mat", Root + "/AuthoringManifest.json" }.All(p => report.files.Any(f => f.path == p)), "INSPECTED_SOURCE_CHANGED");
            Check(report.sourceFingerprint == Hash(Encoding.UTF8.GetBytes(string.Join("\n", report.files.Select(f => f.path + "|" + f.sha256)) + "|" +
                report.materialStrength.ToString("R", CultureInfo.InvariantCulture))), "INSPECTION_FINGERPRINT_MISMATCH");
            for (int i = 0; i < SceneManager.sceneCount; i++) Check(!SceneManager.GetSceneAt(i).isDirty, "PRESERVE_UNSAVED_SCENE");
            string materialPath = Root + "/Wall.mat", meta = materialPath + ".meta";
            Material wall = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
            Check(wall != null && !EditorUtility.IsDirty(wall) && wall.HasProperty(Property) && wall.GetFloat(Property) == 0f, "WALL_ALREADY_CHANGED");
            string metadataHash = HashFile(meta);
            var receipt = new EnableReceipt { status = "backed_up_before_material_write", inspectionFingerprint = report.sourceFingerprint,
                inspectionSha256 = HashFile(path), beforeWallHash = HashFile(materialPath), strength = Strength,
                observedUtc = DateTime.UtcNow.ToString("O"), backupFolder = Work + "/backup_" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ") };
            Directory.CreateDirectory(receipt.backupFolder);
            File.Copy(materialPath, receipt.backupFolder + "/Wall.mat", false); File.Copy(meta, receipt.backupFolder + "/Wall.mat.meta", false);
            Check(HashFile(receipt.backupFolder + "/Wall.mat") == receipt.beforeWallHash && HashFile(receipt.backupFolder + "/Wall.mat.meta") == metadataHash, "MATERIAL_BACKUP_HASH_MISMATCH");
            Write("enable-receipt.json", receipt);
            wall.SetFloat(Property, Strength); EditorUtility.SetDirty(wall); AssetDatabase.SaveAssetIfDirty(wall);
            Check(wall.GetFloat(Property) == Strength && !EditorUtility.IsDirty(wall), "MATERIAL_READBACK_FAILED");
            receipt.afterWallHash = HashFile(materialPath); receipt.materialGuidUnchanged = HashFile(meta) == metadataHash;
            receipt.nonWallSourcesUnchanged = report.files.Where(f => f.path != materialPath).All(f => File.Exists(f.path) && HashFile(f.path) == f.sha256);
            Check(receipt.materialGuidUnchanged && receipt.nonWallSourcesUnchanged, "ENABLE_CHANGED_UNRELATED_SOURCE");
            receipt.status = "enabled_pending_fresh_inspection_shader_and_visual_gates"; Write("enable-receipt.json", receipt);
            Debug.Log("AARIS_BASE_WEATHERING_ENABLED strength=0.18; run fresh Inspect, Android shader gate and matched photos before acceptance.");
        }
    }
}
#endif
