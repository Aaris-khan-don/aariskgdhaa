#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    /// <summary>Author road/verge data once; no runtime samplers, renderers, colliders or Update loop.</summary>
    public static class AarisGroundedSurfaceBaker
    {
        const string Main = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string Root = "Assets/AarisWorld/Surfaces";
        const string ShaderName = "Aaris/Mobile Grounded Surface";
        const string Output = "/tmp/aaris-environment-visual/ground-surfaces";
        static readonly Regex RoadName = new Regex(@"^Road_\d{2}\.asset$");
        static readonly Regex PadName = new Regex(@"^(Apron|Foundation)_\d{3}\.asset$");

        [Serializable] sealed class Item
        {
            public string path, beforeHash, afterHash;
            public int vertices, triangles, extraVertexBytes;
            public bool road, geometryUnchanged, attributesPreserved, readFlagsPreserved, readableBefore, readableAfter;
        }
        [Serializable] sealed class Report
        {
            public string status, reason, utc;
            public bool applied;
            public string scope = "Authoring and mesh/material budget check. Same vertices, indices, bounds and renderer count; additional UV1/pigment bytes are reported. No handset frame-time claim.";
            public int roads, pads, vertices, triangles, extraVertexBytes;
            public int eligibleSurfaceAssets, skippedUnreferenced;
            public string[] skippedUnreferencedPaths = Array.Empty<string>();
            public Item[] items;
        }
        sealed class Tile
        {
            internal Terrain terrain;
            internal float[,,] weights;
            internal Color[] pigments;
        }
        sealed class Candidate
        {
            internal Mesh mesh;
            internal Mesh replacement;
            internal MeshSnapshot original;
            internal List<Vector4> data;
            internal Color32[] colors;
            internal Item item;
        }
        sealed class MeshSnapshot
        {
            internal Vector3[] positions, normals;
            internal Vector4[] tangents;
            internal Vector4[] metadata;
            internal Color32[] colors;
            internal Vector2[] uv;
            internal int[] indices;
            internal Bounds bounds;
            internal SubMeshDescriptor submesh;
            internal IndexFormat indexFormat;
            internal bool readable, keepVertices, keepIndices, hasMetadata, hasColors;
            internal int vertexStride;
        }

        [MenuItem("Aaris/World Art/Preview grounded road surfaces")]
        public static void Preview() { Bake(false); }
        [MenuItem("Aaris/World Art/Bake grounded road surfaces")]
        public static void Apply() { Bake(true); }

        static void Bake(bool apply)
        {
            var report = new Report { status = "failed", applied = apply, utc = DateTime.UtcNow.ToString("O") };
            var candidates = new List<Candidate>();
            Directory.CreateDirectory(Output);
            try
            {
                Scene main = SceneManager.GetSceneByPath(Main);
                Require(main.IsValid() && main.isLoaded && !main.isDirty &&
                    !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling &&
                    !EditorApplication.isUpdating, "SAVED_IDLE_MAIN_REQUIRED");
                Require(SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null,
                    "REAL_GRAPHICS_REQUIRED_FOR_TERRAIN_PIGMENT_READBACK");
                Require(QualitySettings.activeColorSpace == ColorSpace.Linear,
                    "LINEAR_COLOR_SPACE_REQUIRED_FOR_SHADER_LINEAR_PIGMENTS");
                Terrain[] terrains = Terrain.activeTerrains.OrderBy(t => t.name, StringComparer.Ordinal).ToArray();
                Require(terrains.Length == 4, "FOUR_NATIVE_TERRAINS_REQUIRED");
                foreach (Terrain terrain in terrains)
                    Require(terrain.gameObject.scene == main && terrain.terrainData != null &&
                        Identity(Matrix4x4.TRS(Vector3.zero, terrain.transform.rotation, terrain.transform.lossyScale)),
                        "NATIVE_UNSCALED_UNROTATED_MAIN_TERRAIN_REQUIRED");
                MeshFilter[] savedFilters = main.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<MeshFilter>(true)).ToArray();
                Shader shader = Shader.Find(ShaderName);
                Require(shader != null, "GROUNDED_SURFACE_SHADER_NOT_IMPORTED");
                Material asphalt = AssetDatabase.LoadAssetAtPath<Material>(Root + "/Asphalt.mat");
                Material concrete = AssetDatabase.LoadAssetAtPath<Material>(Root + "/Concrete.mat");
                foreach (Material material in new[] { asphalt, concrete })
                    Require(material != null && (material.shader.name == "Universal Render Pipeline/Lit" || material.shader.name == ShaderName),
                        "UNEXPECTED_SHARED_GROUND_MATERIAL");
                // These saved surfaces have no baked lightmaps. Do not silently change
                // the lighting contract of a future lightmapped replacement.
                foreach (Renderer renderer in main.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Renderer>(true)))
                    if (renderer.sharedMaterials.Contains(asphalt) || renderer.sharedMaterials.Contains(concrete))
                        Require(renderer.lightmapIndex < 0 || renderer.lightmapIndex >= 65534, "LIGHTMAPPED_SURFACE_REQUIRES_SEPARATE_REVIEW");

                Tile[] tiles = ReadTerrainPigments(terrains);
                string[] eligiblePaths = Directory.GetFiles(ProjectPath(Root), "*.asset")
                    .Where(p => RoadName.IsMatch(Path.GetFileName(p)) || PadName.IsMatch(Path.GetFileName(p)))
                    .Select(p => Root + "/" + Path.GetFileName(p))
                    .OrderBy(p => p, StringComparer.Ordinal).ToArray();
                // The folder also retains legacy authoring outputs. Select only
                // eligible assets referenced by the saved Main scene; leave
                // unused or separately streamed meshes untouched and list them.
                var mainReferences = new HashSet<string>(savedFilters.Where(filter => filter.sharedMesh != null)
                    .Select(filter => AssetDatabase.GetAssetPath(filter.sharedMesh)), StringComparer.Ordinal);
                report.eligibleSurfaceAssets = eligiblePaths.Length;
                report.skippedUnreferencedPaths = eligiblePaths.Where(path => !mainReferences.Contains(path)).ToArray();
                report.skippedUnreferenced = report.skippedUnreferencedPaths.Length;
                string[] paths = eligiblePaths.Where(mainReferences.Contains).ToArray();
                foreach (string rawPath in paths)
                {
                    string path = rawPath.Replace('\\', '/');
                    Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                    Require(mesh != null && mesh.subMeshCount == 1, "UNEXPECTED_GROUND_MESH " + path);
                    Require(!apply || !EditorUtility.IsDirty(mesh), "UNSAVED_GROUND_MESH_PRESERVED " + path);
                    bool road = RoadName.IsMatch(Path.GetFileName(path));
                    Material expected = road ? asphalt : concrete;
                    MeshFilter[] owners = savedFilters.Where(filter => filter.sharedMesh == mesh).ToArray();
                    Require(owners.Length > 0, "GROUND_MESH_HAS_NO_SAVED_MAIN_OWNER " + path);
                    foreach (MeshFilter owner in owners)
                    {
                        Require(Identity(owner.transform.localToWorldMatrix), "GROUND_VERTICES_ARE_NOT_WORLD_COORDINATES " + path);
                        MeshRenderer renderer = owner.GetComponent<MeshRenderer>();
                        Require(renderer != null && renderer.sharedMaterials.Length == 1 && renderer.sharedMaterial == expected,
                            "UNEXPECTED_SHARED_GROUND_MESH_MATERIAL " + path);
                    }
                    MeshSnapshot original = ReadMesh(mesh);
                    Vector3[] positions = original.positions;
                    var data = new List<Vector4>(positions.Length);
                    if (road) RoadCoordinates(positions, data); else PadCoordinates(positions, data);
                    var colors = new Color32[positions.Length];
                    for (int i = 0; i < positions.Length; i++) colors[i] = GroundPigment(positions[i], tiles);
                    Require(expected.shader.name == ShaderName || (!original.hasMetadata && !original.hasColors),
                        "PREEXISTING_UV1_OR_COLOR_DATA_PRESERVED " + path);
                    var item = new Item { path = path, beforeHash = HashFile(path), road = road,
                        vertices = positions.Length, triangles = original.indices.Length / 3, readableBefore = original.readable };
                    var candidate = new Candidate { mesh = mesh, original = original, data = data, colors = colors, item = item };
                    candidates.Add(candidate);
                    candidate.replacement = StageMesh(mesh, original, data, colors);
                    ValidateReplacement(candidate, candidate.replacement);
                    item.extraVertexBytes = positions.Length * (candidate.replacement.GetVertexBufferStride(0) - original.vertexStride);
                }
                Require(candidates.Count(c => c.item.road) == 39 && candidates.Count(c => !c.item.road) > 0,
                    "EXPECTED_39_NATIVE_ROADS_AND_SAVED_PADS");
                // Every candidate is validated before any authored file is changed.
                if (apply)
                {
                    Require(!EditorUtility.IsDirty(asphalt) && !EditorUtility.IsDirty(concrete), "UNSAVED_GROUND_MATERIAL_PRESERVED");
                    foreach (Candidate candidate in candidates)
                    {
                        Mesh mesh = candidate.mesh;
                        Backup(candidate.item.path);
                        Require(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long fileId), "GROUND_ASSET_ID_UNAVAILABLE");
                        EditorUtility.CopySerialized(candidate.replacement, mesh);
                        ValidateReplacement(candidate, mesh);
                        Require(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string afterGuid, out long afterFileId) &&
                            guid == afterGuid && fileId == afterFileId, "GROUND_ASSET_ID_CHANGED");
                        EditorUtility.SetDirty(mesh); AssetDatabase.SaveAssetIfDirty(mesh);
                        candidate.item.afterHash = HashFile(candidate.item.path);
                    }
                    Configure(asphalt, shader, .65f, .76f, .065f, .06f);
                    Configure(concrete, shader, .42f, .58f, 0f, .035f);
                }
                report.roads = candidates.Count(c => c.item.road); report.pads = candidates.Count - report.roads;
                report.vertices = candidates.Sum(c => c.item.vertices); report.triangles = candidates.Sum(c => c.item.triangles);
                report.extraVertexBytes = candidates.Sum(c => c.item.extraVertexBytes);
                report.items = candidates.Select(c => c.item).ToArray(); report.status = apply ? "applied" : "previewed";
                report.reason = "SAME_SHARED_SURFACES_SAME_GEOMETRY_ONE_EXISTING_ALBEDO_SAMPLE";
                Debug.Log("AARIS_GROUNDED_SURFACES " + report.status + " roads=" + report.roads + " pads=" + report.pads +
                    " triangles=" + report.triangles + " extra_vertex_bytes=" + report.extraVertexBytes +
                    " skipped_unreferenced=" + report.skippedUnreferenced);
            }
            catch (Exception error) { report.reason = error.GetType().Name + ": " + error.Message; throw; }
            finally
            {
                foreach (Candidate candidate in candidates)
                    if (candidate.replacement != null) UnityEngine.Object.DestroyImmediate(candidate.replacement);
                File.WriteAllText(Output + (apply ? "/apply.json" : "/preview.json"), JsonUtility.ToJson(report, true));
            }
        }

        static MeshSnapshot ReadMesh(Mesh mesh)
        {
            Require(mesh.subMeshCount == 1 && mesh.vertexBufferCount == 1 && mesh.blendShapeCount == 0 &&
                MeshUtility.GetMeshCompression(mesh) == ModelImporterMeshCompression.Off,
                "UNSUPPORTED_GROUND_MESH_LAYOUT " + mesh.name);
            foreach (VertexAttributeDescriptor attribute in mesh.GetVertexAttributes())
            {
                bool supported = attribute.stream == 0 &&
                    (((attribute.attribute == VertexAttribute.Position || attribute.attribute == VertexAttribute.Normal) &&
                        attribute.format == VertexAttributeFormat.Float32 && attribute.dimension == 3) ||
                     (attribute.attribute == VertexAttribute.Tangent && attribute.format == VertexAttributeFormat.Float32 && attribute.dimension == 4) ||
                     (attribute.attribute == VertexAttribute.TexCoord0 && attribute.format == VertexAttributeFormat.Float32 && attribute.dimension == 2) ||
                     (attribute.attribute == VertexAttribute.TexCoord1 && attribute.format == VertexAttributeFormat.Float32 && attribute.dimension == 4) ||
                     (attribute.attribute == VertexAttribute.Color && attribute.format == VertexAttributeFormat.UNorm8 && attribute.dimension == 4));
                Require(supported, "UNSUPPORTED_GROUND_ATTRIBUTE_PRESERVED " + mesh.name + " " + attribute.attribute);
            }
            Require(mesh.HasVertexAttribute(VertexAttribute.Position) && mesh.HasVertexAttribute(VertexAttribute.Normal) &&
                mesh.HasVertexAttribute(VertexAttribute.TexCoord0), "GROUND_POSITION_NORMAL_UV0_REQUIRED");
            var result = new MeshSnapshot {
                bounds = mesh.bounds, indexFormat = mesh.indexFormat,
                hasMetadata = mesh.HasVertexAttribute(VertexAttribute.TexCoord1),
                hasColors = mesh.HasVertexAttribute(VertexAttribute.Color), vertexStride = mesh.GetVertexBufferStride(0)
            };
            using (var serialized = new SerializedObject(mesh))
            {
                SerializedProperty bindPose = serialized.FindProperty("m_BindPose");
                Require(bindPose != null && bindPose.isArray && bindPose.arraySize == 0, "SKINNED_GROUND_MESH_PRESERVED");
                result.readable = ReadFlag(serialized, "m_IsReadable");
                result.keepVertices = ReadFlag(serialized, "m_KeepVertices");
                result.keepIndices = ReadFlag(serialized, "m_KeepIndices");
                Require(result.readable == mesh.isReadable, "GROUND_READ_FLAG_MISMATCH");
            }
            // The Editor API intentionally bypasses the runtime read/write
            // restriction. No flag on the original mesh is enabled or changed.
            using (Mesh.MeshDataArray array = MeshUtility.AcquireReadOnlyMeshData(mesh))
            {
                Mesh.MeshData data = array[0];
                result.submesh = data.GetSubMesh(0);
                Require(result.submesh.topology == MeshTopology.Triangles && result.submesh.indexStart == 0 &&
                    result.submesh.baseVertex == 0 && result.submesh.firstVertex == 0 &&
                    result.submesh.vertexCount == data.vertexCount, "UNSUPPORTED_GROUND_SUBMESH_PRESERVED");
                int totalIndices = data.indexFormat == IndexFormat.UInt16 ? data.GetIndexData<ushort>().Length : data.GetIndexData<uint>().Length;
                Require(totalIndices == result.submesh.indexCount, "UNREFERENCED_GROUND_INDICES_PRESERVED");
                using (var positions = new NativeArray<Vector3>(data.vertexCount, Allocator.Temp))
                using (var normals = new NativeArray<Vector3>(data.vertexCount, Allocator.Temp))
                using (var uv = new NativeArray<Vector2>(data.vertexCount, Allocator.Temp))
                using (var indices = new NativeArray<int>(result.submesh.indexCount, Allocator.Temp))
                {
                    data.GetVertices(positions); data.GetNormals(normals); data.GetUVs(0, uv); data.GetIndices(indices, 0);
                    result.positions = positions.ToArray(); result.normals = normals.ToArray();
                    result.uv = uv.ToArray(); result.indices = indices.ToArray();
                }
                if (data.HasVertexAttribute(VertexAttribute.Tangent))
                    using (var tangents = new NativeArray<Vector4>(data.vertexCount, Allocator.Temp))
                    { data.GetTangents(tangents); result.tangents = tangents.ToArray(); }
                else result.tangents = Array.Empty<Vector4>();
                if (result.hasMetadata)
                    using (var metadata = new NativeArray<Vector4>(data.vertexCount, Allocator.Temp))
                    { data.GetUVs(1, metadata); result.metadata = metadata.ToArray(); }
                else result.metadata = Array.Empty<Vector4>();
                if (result.hasColors)
                    using (var colors = new NativeArray<Color32>(data.vertexCount, Allocator.Temp))
                    { data.GetColors(colors); result.colors = colors.ToArray(); }
                else result.colors = Array.Empty<Color32>();
            }
            return result;
        }

        static Mesh StageMesh(Mesh source, MeshSnapshot original, List<Vector4> data, Color32[] colors)
        {
            var fresh = new Mesh { name = source.name, hideFlags = source.hideFlags, indexFormat = original.indexFormat };
            try
            {
                fresh.SetVertices(original.positions); fresh.SetNormals(original.normals);
                if (original.tangents.Length > 0) fresh.SetTangents(original.tangents);
                fresh.SetUVs(0, original.uv); fresh.SetUVs(1, data); fresh.SetColors(colors);
                fresh.SetIndices(original.indices, MeshTopology.Triangles, 0, false);
                fresh.SetSubMesh(0, original.submesh, MeshUpdateFlags.DontRecalculateBounds);
                fresh.bounds = original.bounds;
                CopyReadFlags(source, fresh);
                return fresh;
            }
            catch { UnityEngine.Object.DestroyImmediate(fresh); throw; }
        }

        static void ValidateReplacement(Candidate candidate, Mesh replacement)
        {
            MeshSnapshot old = candidate.original, fresh = ReadMesh(replacement);
            candidate.item.geometryUnchanged = old.positions.SequenceEqual(fresh.positions) &&
                old.indices.SequenceEqual(fresh.indices) && old.bounds == fresh.bounds && old.indexFormat == fresh.indexFormat &&
                old.submesh.indexStart == fresh.submesh.indexStart && old.submesh.indexCount == fresh.submesh.indexCount &&
                old.submesh.baseVertex == fresh.submesh.baseVertex && old.submesh.firstVertex == fresh.submesh.firstVertex &&
                old.submesh.vertexCount == fresh.submesh.vertexCount && old.submesh.bounds == fresh.submesh.bounds;
            candidate.item.attributesPreserved = old.normals.SequenceEqual(fresh.normals) &&
                old.tangents.SequenceEqual(fresh.tangents) && old.uv.SequenceEqual(fresh.uv) &&
                candidate.data.SequenceEqual(fresh.metadata) && candidate.colors.SequenceEqual(fresh.colors);
            candidate.item.readableAfter = fresh.readable;
            candidate.item.readFlagsPreserved = old.readable == fresh.readable && old.keepVertices == fresh.keepVertices && old.keepIndices == fresh.keepIndices;
            Require(candidate.item.geometryUnchanged && candidate.item.attributesPreserved && candidate.item.readFlagsPreserved,
                "GROUND_REPLACEMENT_CHANGED_ORIGINAL_DATA " + candidate.item.path);
        }

        static bool ReadFlag(SerializedObject serialized, string name)
        {
            SerializedProperty property = serialized.FindProperty(name);
            Require(property != null && property.propertyType == SerializedPropertyType.Boolean, "MESH_FLAG_UNAVAILABLE " + name);
            return property.boolValue;
        }

        internal static void CopyReadFlags(Mesh source, Mesh destination)
        {
            using (var original = new SerializedObject(source))
            using (var target = new SerializedObject(destination))
            {
                foreach (string name in new[] { "m_IsReadable", "m_KeepVertices", "m_KeepIndices" })
                {
                    bool value = ReadFlag(original, name);
                    SerializedProperty property = target.FindProperty(name);
                    Require(property != null && property.propertyType == SerializedPropertyType.Boolean, "MESH_FLAG_UNAVAILABLE " + name);
                    property.boolValue = value;
                }
                target.ApplyModifiedPropertiesWithoutUndo();
            }
            Require(source.isReadable == destination.isReadable, "MESH_READ_FLAG_NOT_RESTORED");
        }

        // A narrow hook for AarisNativeRoadStabilizer: metadata is prepared on
        // unsaved replacement roads before CopySerialized touches asset data.
        // Keep the old authoring path unchanged until grounded asphalt is in use.
        internal static int AnnotateRegeneratedRoadMeshes(IDictionary<string, Mesh> generated, Terrain[] terrains,
            bool onlyIfEnabled = true)
        {
            Material asphalt = AssetDatabase.LoadAssetAtPath<Material>(Root + "/Asphalt.mat");
            if (onlyIfEnabled && (asphalt == null || asphalt.shader == null || asphalt.shader.name != ShaderName)) return 0;
            Require(!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling &&
                !EditorApplication.isUpdating, "IDLE_EDITOR_REQUIRED_FOR_GROUNDED_ROAD_REBUILD");
            Require(SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null,
                "REAL_GRAPHICS_REQUIRED_FOR_TERRAIN_PIGMENT_READBACK");
            Require(QualitySettings.activeColorSpace == ColorSpace.Linear,
                "LINEAR_COLOR_SPACE_REQUIRED_FOR_SHADER_LINEAR_PIGMENTS");
            Scene main = SceneManager.GetSceneByPath(Main);
            Require(main.IsValid() && main.isLoaded && terrains != null && terrains.Length == 4,
                "FOUR_NATIVE_MAIN_TERRAINS_REQUIRED");
            foreach (Terrain terrain in terrains)
                Require(terrain != null && terrain.gameObject.scene == main && terrain.terrainData != null &&
                    Identity(Matrix4x4.TRS(Vector3.zero, terrain.transform.rotation, terrain.transform.lossyScale)),
                    "NATIVE_UNSCALED_UNROTATED_MAIN_TERRAIN_REQUIRED");

            var roads = generated.Where(pair => pair.Key.StartsWith(Root + "/", StringComparison.Ordinal) &&
                RoadName.IsMatch(Path.GetFileName(pair.Key))).OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
            Require(roads.Length == 39, "EXPECTED_39_REGENERATED_NATIVE_ROADS");
            Tile[] tiles = ReadTerrainPigments(terrains.OrderBy(t => t.name, StringComparer.Ordinal).ToArray());
            var candidates = new List<Candidate>();
            foreach (var pair in roads)
            {
                Mesh mesh = pair.Value;
                Require(mesh != null && mesh.isReadable && mesh.subMeshCount == 1 &&
                    string.IsNullOrEmpty(AssetDatabase.GetAssetPath(mesh)), "EXPECTED_UNSAVED_REPLACEMENT_ROAD " + pair.Key);
                Require(!mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord1) &&
                    !mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color),
                    "REGENERATED_ROAD_METADATA_ALREADY_OWNED " + pair.Key);
                Vector3[] positions = mesh.vertices;
                var data = new List<Vector4>(positions.Length);
                RoadCoordinates(positions, data);
                var colors = new Color32[positions.Length];
                for (int i = 0; i < positions.Length; i++) colors[i] = GroundPigment(positions[i], tiles);
                candidates.Add(new Candidate { mesh = mesh, data = data, colors = colors });
            }
            // Every readback and layout check succeeded. Only fresh meshes are
            // modified here; the caller owns the subsequent asset save.
            foreach (Candidate candidate in candidates)
            {
                candidate.mesh.SetUVs(1, candidate.data);
                candidate.mesh.SetColors(candidate.colors);
            }
            return candidates.Count;
        }

        static Tile[] ReadTerrainPigments(Terrain[] terrains)
        {
            var averages = new Dictionary<Texture2D, Color>();
            return terrains.Select(t => new Tile {
                terrain = t,
                weights = t.terrainData.GetAlphamaps(0, 0, t.terrainData.alphamapWidth, t.terrainData.alphamapHeight),
                pigments = t.terrainData.terrainLayers.Select(l => Pigment(l, averages)).ToArray()
            }).ToArray();
        }

        static void RoadCoordinates(Vector3[] p, List<Vector4> data)
        {
            Require(p.Length >= 8 && p.Length % 4 == 0, "EXPECTED_STABILIZED_FOUR_VERTEX_ROAD_ROWS");
            for (int row = 0; row < p.Length; row += 4)
            {
                Vector3 left = p[row], right = p[row + 3];
                float width = Vector2.Distance(new Vector2(left.x, left.z), new Vector2(right.x, right.z));
                Require(width >= 2f && width <= 40f, "ROAD_WIDTH_OUTSIDE_NATIVE_RANGE");
                for (int j = 0; j < 4; j++)
                {
                    Vector3 expected = Vector3.Lerp(left, right, j / 3f);
                    Require(new Vector2(expected.x - p[row + j].x, expected.z - p[row + j].z).sqrMagnitude < .0004f,
                        "UNEXPECTED_ROAD_VERTEX_ORDER");
                    // Roads fade into verges, not across their connected junction ends.
                    data.Add(new Vector4(j / 3f, .5f, width, 10000f));
                }
            }
        }
        static void PadCoordinates(Vector3[] p, List<Vector4> data)
        {
            Require(p.Length == 4, "EXPECTED_NATIVE_QUAD_PAD");
            Vector2 origin = new Vector2(p[0].x, p[0].z);
            var edges = p.Skip(1).Select(v => new Vector2(v.x, v.z) - origin).OrderBy(v => v.sqrMagnitude).Take(2).ToArray();
            float width = edges[0].magnitude, length = edges[1].magnitude;
            Require(width > .1f && length > .1f && Mathf.Abs(Vector2.Dot(edges[0] / width, edges[1] / length)) < .01f,
                "NON_RECTANGULAR_PAD_REQUIRES_SEPARATE_REVIEW");
            foreach (Vector3 v in p)
            {
                Vector2 delta = new Vector2(v.x, v.z) - origin;
                data.Add(new Vector4(Mathf.Clamp01(Vector2.Dot(delta, edges[0]) / (width * width)),
                    Mathf.Clamp01(Vector2.Dot(delta, edges[1]) / (length * length)), width, length));
            }
        }
        static Color GroundPigment(Vector3 point, Tile[] tiles)
        {
            foreach (Tile tile in tiles)
            {
                TerrainData terrain = tile.terrain.terrainData;
                Vector3 local = point - tile.terrain.transform.position;
                if (local.x < 0 || local.z < 0 || local.x > terrain.size.x || local.z > terrain.size.z) continue;
                float x = local.x / terrain.size.x * (tile.weights.GetLength(1) - 1);
                float z = local.z / terrain.size.z * (tile.weights.GetLength(0) - 1);
                int x0 = Mathf.FloorToInt(x), z0 = Mathf.FloorToInt(z);
                int x1 = Mathf.Min(x0 + 1, tile.weights.GetLength(1) - 1), z1 = Mathf.Min(z0 + 1, tile.weights.GetLength(0) - 1);
                Color color = Color.black; float total = 0;
                for (int layer = 0; layer < tile.pigments.Length; layer++)
                {
                    float weight = Mathf.Lerp(Mathf.Lerp(tile.weights[z0,x0,layer], tile.weights[z0,x1,layer], x - x0),
                        Mathf.Lerp(tile.weights[z1,x0,layer], tile.weights[z1,x1,layer], x - x0), z - z0);
                    color += tile.pigments[layer] * weight; total += weight;
                }
                Require(total > .98f && total < 1.02f, "INVALID_NATIVE_TERRAIN_PIGMENT_WEIGHTS");
                color /= total; color.a = 1;
                return color;
            }
            throw new InvalidOperationException("GROUND_SURFACE_VERTEX_OUTSIDE_TERRAIN");
        }
        static Color Pigment(TerrainLayer layer, Dictionary<Texture2D, Color> cache)
        {
            Require(layer != null && layer.diffuseTexture != null, "NATIVE_TERRAIN_LAYER_TEXTURE_REQUIRED");
            if (!cache.TryGetValue(layer.diffuseTexture, out Color average))
            {
                RenderTexture previous = RenderTexture.active;
                bool previousSrgb = GL.sRGBWrite;
                RenderTexture target = RenderTexture.GetTemporary(32, 32, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                Texture2D pixels = null;
                try
                {
                    GL.sRGBWrite = false; Graphics.Blit(layer.diffuseTexture, target); RenderTexture.active = target;
                    pixels = new Texture2D(32, 32, TextureFormat.RGB24, false, true);
                    pixels.ReadPixels(new Rect(0, 0, 32, 32), 0, 0); pixels.Apply(false);
                    Color[] values = pixels.GetPixels(); average = Color.clear;
                    foreach (Color value in values) average += value;
                    average /= values.Length; average.a = 1; cache.Add(layer.diffuseTexture, average);
                }
                finally
                {
                    GL.sRGBWrite = previousSrgb; RenderTexture.active = previous;
                    RenderTexture.ReleaseTemporary(target); if (pixels != null) UnityEngine.Object.DestroyImmediate(pixels);
                }
            }
            Vector4 scale = layer.diffuseRemapMax - layer.diffuseRemapMin;
            return new Color(average.r * scale.x, average.g * scale.y, average.b * scale.z, 1);
        }
        static void Configure(Material material, Shader shader, float width, float blend, float wear, float variation)
        {
            Backup(AssetDatabase.GetAssetPath(material));
            material.shader = shader;
            material.SetFloat("_DustWidth", width); material.SetFloat("_EdgeBlend", blend);
            material.SetFloat("_WheelWear", wear); material.SetFloat("_SurfaceVariation", variation);
            material.enableInstancing = true;
            EditorUtility.SetDirty(material); AssetDatabase.SaveAssetIfDirty(material);
        }
        static string ProjectPath(string path) => Path.GetFullPath(Path.Combine(Application.dataPath, "..", path));
        static string HashFile(string path) { using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(File.ReadAllBytes(ProjectPath(path)))).Replace("-", "").ToLowerInvariant(); }
        static bool Identity(Matrix4x4 matrix)
        {
            for (int row = 0; row < 4; row++)
                for (int column = 0; column < 4; column++)
                    if (Mathf.Abs(matrix[row, column] - (row == column ? 1f : 0f)) > .000001f) return false;
            return true;
        }
        static void Backup(string path)
        {
            string destination = Output + "/original/" + path;
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            if (!File.Exists(destination)) File.Copy(ProjectPath(path), destination);
        }
        static void Require(bool valid, string reason) { if (!valid) throw new InvalidOperationException(reason); }
    }
}
#endif
