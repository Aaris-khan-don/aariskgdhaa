#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using Unity.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Offline consolidation of the current static weapon models. Original
    /// models, materials and import settings are never edited. No runtime mesh
    /// combination, geometry simplification, atlas generation or vertex welding.
    /// </summary>
    public static class AarisWeaponPresentationBake
    {
        private const string Folder = "Assets/Resources/AarisWeapons/Presentation";
        private const float Epsilon = 0.00005f;

        [Serializable] private sealed class CatalogDocument { public AarisWeaponSpec[] weapons; }
        [Serializable] private sealed class BakeReport
        {
            public int schema = 1;
            public string status, unity_version, completed_utc, error;
            public bool original_assets_edited = false, runtime_combine = false;
            public bool triangles_reduced = false, pistol_skipped = true;
            public string scope = "Static renderer consolidation only; GPU draw calls and Android performance require a device capture.";
            public List<ModelReport> models = new List<ModelReport>();
            public List<string> created_assets = new List<string>();
        }
        [Serializable] private sealed class ModelReport
        {
            public string id, original_resource, mesh_asset, prefab_asset;
            public string shared_mesh_with;
            public int source_renderers, source_vertices, source_triangles, source_submeshes;
            public int ignored_empty_animation_components;
            public long source_vertex_buffer_bytes, source_index_buffer_bytes;
            public long baked_vertex_buffer_bytes, baked_index_buffer_bytes;
            public int baked_renderers = 1, baked_vertices, baked_triangles, baked_submeshes;
            public int retained_bounds_corners;
            public string[] material_groups, material_asset_paths;
            public Vector3 source_root_scale;
            public Bounds original_root_bounds, baked_root_bounds;
            public float maximum_position_error, maximum_normal_error, maximum_tangent_error;
            public float maximum_uv_error, maximum_color_error, held_bounds_error, loot_bounds_error;
            public bool geometry_verified, source_corners_verified, saved_asset_verified;
            public bool mesh_cpu_readable;
        }
        private sealed class Part
        {
            public MeshRenderer renderer;
            public Mesh mesh;
            public Matrix4x4 matrix;
        }
        private sealed class MaterialGroup
        {
            public string key;
            public Material material;
            public readonly List<int> indices = new List<int>();
        }
        private sealed class Model
        {
            public AarisWeaponSpec spec;
            public GameObject source;
            public Mesh mesh;
            public MeshRenderer referenceRenderer;
            public readonly List<Part> parts = new List<Part>();
            public readonly List<Vector3> positions = new List<Vector3>();
            public readonly List<Vector3> normals = new List<Vector3>();
            public readonly List<Vector4> tangents = new List<Vector4>();
            public readonly List<Color> colors = new List<Color>();
            public readonly List<Vector3> corners = new List<Vector3>();
            public readonly List<MaterialGroup> groups = new List<MaterialGroup>();
            public readonly List<Vector4>[] uv = new List<Vector4>[8];
            public readonly int[] uvDimensions = new int[8];
            public bool hasNormals, hasTangents, hasColors;
            public Bounds bounds;
            public ModelReport report;
        }

        [Serializable] private sealed class SourceInspection
        {
            public string id, resource, importer_animation_type;
            public bool importer_animation_enabled;
            public string[] components, animators, clips;
        }
        [Serializable] private sealed class SourceInspectionReport
        {
            public List<SourceInspection> sources = new List<SourceInspection>();
        }

        public static void InspectSources()
        {
            string output = Environment.GetEnvironmentVariable("AARIS_WEAPON_SOURCE_REPORT");
            Require(!string.IsNullOrEmpty(output) && Path.GetFullPath(output).StartsWith("/tmp/", StringComparison.Ordinal)
                && !File.Exists(output), "Supply a new /tmp source report path.");
            var catalog = JsonUtility.FromJson<CatalogDocument>(Resources.Load<TextAsset>("AarisWeapons/weapon_catalog").text);
            var report = new SourceInspectionReport();
            foreach (var spec in catalog.weapons)
            {
                var source = Resources.Load<GameObject>(spec.modelResource);
                Require(source != null, "Missing source: " + spec.id);
                var components = new List<string>();
                var animators = new List<string>();
                var clips = new List<string>();
                foreach (var c in source.GetComponentsInChildren<Component>(true))
                    components.Add(c == null ? "MISSING_COMPONENT" : c.GetType().FullName + ":" + c.name);
                foreach (var a in source.GetComponentsInChildren<Animator>(true))
                    animators.Add(a.name + ":enabled=" + a.enabled + ":controller=" +
                        (a.runtimeAnimatorController == null ? "none" : a.runtimeAnimatorController.name) +
                        ":avatar=" + (a.avatar == null ? "none" : a.avatar.name) + ":rootMotion=" + a.applyRootMotion);
                string path = AssetDatabase.GetAssetPath(source);
                foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(path))
                    if (asset is AnimationClip clip)
                        clips.Add(clip.name + ":length=" + clip.length + ":curves=" + AnimationUtility.GetCurveBindings(clip).Length);
                var importer = AssetImporter.GetAtPath(path) as ModelImporter;
                report.sources.Add(new SourceInspection { id = spec.id, resource = spec.modelResource,
                    importer_animation_type = importer == null ? "prefab" : importer.animationType.ToString(),
                    importer_animation_enabled = importer != null && importer.importAnimation,
                    components = components.ToArray(), animators = animators.ToArray(), clips = clips.ToArray() });
            }
            File.WriteAllText(output, JsonUtility.ToJson(report, true));
            Debug.Log("AARIS_WEAPON_SOURCE_INSPECTION_PASSED");
        }

        [MenuItem("Aaris/Weapons/Bake and Validate All Presentations")]
        public static void BakeAndValidate()
        {
            Require(!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling,
                "Run the baker in idle Edit Mode.");
            SceneSetup[] originalScenes = EditorSceneManager.GetSceneManagerSetup();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene openScene = SceneManager.GetSceneAt(i);
                Require(!openScene.isDirty, "Save open scene changes before baking weapon presentations.");
                Require(Application.isBatchMode || !string.IsNullOrEmpty(openScene.path),
                    "Save untitled scenes before baking weapon presentations.");
            }
            try
            {
                AarisCompactPistolBake.BakeAssets();
                Bake();
                ValidatePresentations();
                Debug.Log("AARIS_WEAPON_PRESENTATIONS_BAKE_AND_VALIDATE_PASSED");
            }
            finally
            {
                if (!Application.isBatchMode && originalScenes.Length > 0)
                    EditorSceneManager.RestoreSceneManagerSetup(originalScenes);
            }
        }

        [MenuItem("Aaris/Weapons/Validate and Preview Presentations")]
        public static void ValidatePresentations()
        {
            Require(!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling,
                "Validate weapon assets in idle Edit Mode.");
            AarisWeaponImportValidation.ValidateWeaponAssets();
            // These are weapon asset checks, not a whole-map build certificate.
            AarisCompactPistolBake.Preview();
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AARIS_WEAPON_OPTIC_REPORT")))
                AarisWeaponOpticBake.InspectMounts();
            Debug.Log("AARIS_WEAPON_PRESENTATIONS_VALIDATE_PASSED");
        }

        [MenuItem("Aaris/Weapons/Bake Static Presentation Meshes")]
        public static void Bake()
        {
            string reportPath = ResolveReportPath();
            var report = new BakeReport { status = "STARTED", unity_version = Application.unityVersion };
            var unique = new List<Model>();
            Scene preview = default(Scene);
            try
            {
                Require(!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling,
                    "Run the baker in idle Edit Mode.");
                var asset = Resources.Load<TextAsset>("AarisWeapons/weapon_catalog");
                Require(asset != null, "Missing weapon catalog.");
                var catalog = JsonUtility.FromJson<CatalogDocument>(asset.text);
                Require(catalog != null && catalog.weapons != null && catalog.weapons.Length == 7,
                    "The reviewed seven-weapon catalog is required; review new entries before baking.");
                var byResource = new Dictionary<string, Model>(StringComparer.Ordinal);
                var byId = new Dictionary<string, Model>(StringComparer.Ordinal);
                var ids = new HashSet<string>(StringComparer.Ordinal);

                // Complete all geometry construction and checks before writing assets.
                foreach (AarisWeaponSpec spec in catalog.weapons)
                {
                    Require(spec != null && spec.Valid && ids.Add(spec.id), "Invalid/duplicate weapon entry.");
                    Require(SafeId(spec.id), "Unsafe weapon asset identifier.");
                    if (spec.id == "Pistol") continue; // Its authored two-slot mesh is a separate art bake.
                    Require(ExpectedResource(spec.id) == spec.modelResource,
                        "Unreviewed model or finish routing: " + spec.id);
                    Require(!AssetExists(Folder + "/" + spec.id + ".prefab"),
                        "Refusing to overwrite an existing presentation prefab: " + spec.id);
                    Model model;
                    if (!byResource.TryGetValue(spec.modelResource, out model))
                    {
                        Require(!AssetExists(Folder + "/" + spec.id + ".asset"),
                            "Refusing to overwrite an existing presentation mesh: " + spec.id);
                        model = Build(spec);
                        unique.Add(model);
                        byResource.Add(spec.modelResource, model);
                    }
                    byId.Add(spec.id, model);
                }
                Require(ids.Contains("Pistol") && byId.Count == 6 && unique.Count == 5,
                    "Unexpected weapon set; no assets were written.");
                Require(byId["DMR"] == byId["BattleRifle"], "DMR must reuse the current Battle Rifle geometry.");
                // Remove the runtime CPU copy only after full geometry checks.
                // MeshUtility is the Editor-only reader for non-readable meshes.
                // Verify that route before creating any persistent assets.
                foreach (Model model in unique)
                {
                    model.mesh.UploadMeshData(true);
                    Require(!model.mesh.isReadable, "Could not disable baked mesh runtime readback.");
                    VerifyGeometry(model.mesh, model);
                }
                EnsureFolder(Folder);
                preview = EditorSceneManager.NewPreviewScene();

                foreach (Model model in unique)
                {
                    string meshPath = Folder + "/" + model.spec.id + ".asset";
                    AssetDatabase.CreateAsset(model.mesh, meshPath);
                    report.created_assets.Add(meshPath);
                    EditorUtility.SetDirty(model.mesh);
                    AssetDatabase.SaveAssetIfDirty(model.mesh);
                    AssetDatabase.ImportAsset(meshPath, ImportAssetOptions.ForceUpdate);
                    model.mesh = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
                    Require(model.mesh != null && !model.mesh.isReadable,
                        "Persisted mesh lost its non-readable setting.");
                    VerifyGeometry(model.mesh, model);
                    model.report.mesh_asset = meshPath;
                }

                foreach (AarisWeaponSpec spec in catalog.weapons)
                {
                    if (spec.id == "Pistol") continue;
                    Model model = byId[spec.id];
                    string prefabPath = Folder + "/" + spec.id + ".prefab";
                    GameObject root = MakeRoot(model, spec.id, preview);
                    try
                    {
                        bool saved;
                        GameObject savedAsset = PrefabUtility.SaveAsPrefabAsset(root, prefabPath, out saved);
                        Require(saved && savedAsset != null, "Could not save presentation prefab: " + spec.id);
                        report.created_assets.Add(prefabPath);
                        VerifySavedPrefab(savedAsset, model);
                    }
                    finally { Object.DestroyImmediate(root); }
                    var entry = CloneReport(model.report);
                    entry.id = spec.id;
                    entry.prefab_asset = prefabPath;
                    entry.shared_mesh_with = spec.id == model.spec.id ? null : model.spec.id;
                    entry.saved_asset_verified = true;
                    entry.mesh_cpu_readable = model.mesh.isReadable;
                    report.models.Add(entry);
                }
                report.status = "PASS";
                report.completed_utc = DateTime.UtcNow.ToString("O");
                File.WriteAllText(reportPath, JsonUtility.ToJson(report, true));
                Debug.Log("AARIS_WEAPON_PRESENTATION_BAKE_PASSED " + reportPath);
            }
            catch (Exception ex)
            {
                report.status = "FAIL";
                report.error = ex.ToString();
                report.completed_utc = DateTime.UtcNow.ToString("O");
                File.WriteAllText(reportPath, JsonUtility.ToJson(report, true));
                throw;
            }
            finally
            {
                if (preview.IsValid()) EditorSceneManager.ClosePreviewScene(preview);
                foreach (Model model in unique)
                    if (model.mesh != null && !AssetDatabase.Contains(model.mesh))
                        Object.DestroyImmediate(model.mesh);
            }
        }

        private static Model Build(AarisWeaponSpec spec)
        {
            GameObject source = Resources.Load<GameObject>(spec.modelResource);
            Require(source != null, "Missing original model: " + spec.modelResource);
            Require(source.activeSelf, "Inactive source model is unsupported: " + spec.id);
            foreach (Component component in source.GetComponentsInChildren<Component>(true))
                Require(component != null && (component is Transform || component is MeshFilter ||
                    component is MeshRenderer || component is Collider ||
                    component is Animation emptyAnimation && emptyAnimation.gameObject == source &&
                    emptyAnimation.clip == null && emptyAnimation.GetClipCount() == 0),
                    "Only static geometry, colliders and an empty imported root Animation are supported: " + spec.id);
            // These three original legacy FBX imports contain an empty root
            // Animation component, but no clips or animated mesh data. Accept
            // that inert import artifact only; populated animation still fails.
            foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(source)))
                Require(!(asset is AnimationClip), "Animated source clips require a separate bake: " + spec.id);
            Require(source.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length == 0 &&
                source.GetComponentsInChildren<Animator>(true).Length == 0 &&
                source.GetComponentsInChildren<LODGroup>(true).Length == 0,
                "Animated, skinned or LOD-driven weapons require a separate bake: " + spec.id);
            foreach (Transform node in source.GetComponentsInChildren<Transform>(true))
            {
                Vector3 scale = node.localScale;
                Require(Finite(scale) && scale.x > 0f && scale.y > 0f && scale.z > 0f,
                    "Negative, zero or non-finite transform is unsupported: " + node.name);
                Require(node.gameObject.activeSelf, "Inactive source parts are unsupported: " + node.name);
            }
            Renderer[] renderers = source.GetComponentsInChildren<Renderer>(true);
            Require(renderers.Length > 0 && renderers.Length <= 512, "Invalid source renderer count.");
            var model = new Model { spec = spec, source = source,
                report = new ModelReport { id = spec.id, original_resource = spec.modelResource,
                    source_renderers = renderers.Length, source_root_scale = source.transform.localScale,
                    ignored_empty_animation_components = source.GetComponentsInChildren<Animation>(true).Length } };
            for (int i = 0; i < 8; i++) model.uv[i] = new List<Vector4>();
            foreach (Renderer renderer in renderers)
            {
                var meshRenderer = renderer as MeshRenderer;
                Require(meshRenderer != null && renderer.enabled && !renderer.forceRenderingOff,
                    "Only enabled static MeshRenderers can be baked: " + renderer.name);
                Require(meshRenderer.additionalVertexStreams == null && !renderer.HasPropertyBlock(),
                    "Additional vertex streams/property blocks require an explicit bake path.");
                Require(SameRendererState(meshRenderer, meshRenderer),
                    "Lightmapped or custom-probe renderers require an explicit bake path.");
                var filter = renderer.GetComponent<MeshFilter>();
                Require(filter != null && filter.sharedMesh != null, "Missing source mesh.");
                Mesh mesh = filter.sharedMesh;
                Require(mesh.vertexCount > 0 && mesh.blendShapeCount == 0,
                    "Empty or blend-shaped meshes cannot be consolidated.");
                Require(mesh.GetVertexAttributeDimension(VertexAttribute.BlendWeight) == 0 &&
                    mesh.GetVertexAttributeDimension(VertexAttribute.BlendIndices) == 0,
                    "Skinning attributes are unsupported.");
                Require(renderer.sharedMaterials.Length == mesh.subMeshCount,
                    "Extra/missing material slots can imply additional passes: " + renderer.name);
                Matrix4x4 matrix = source.transform.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
                Require(Finite(matrix) && matrix.determinant > 0.0000000001f,
                    "Singular/mirrored source matrix is unsupported.");
                if (model.referenceRenderer == null)
                {
                    model.referenceRenderer = meshRenderer;
                    model.hasNormals = mesh.HasVertexAttribute(VertexAttribute.Normal);
                    model.hasTangents = mesh.HasVertexAttribute(VertexAttribute.Tangent);
                    model.hasColors = mesh.HasVertexAttribute(VertexAttribute.Color);
                    for (int uv = 0; uv < 8; uv++)
                        model.uvDimensions[uv] = mesh.GetVertexAttributeDimension(UvAttribute(uv));
                }
                else
                {
                    Require(SameRendererState(model.referenceRenderer, meshRenderer),
                        "Per-part renderer state differs; a single renderer cannot preserve it.");
                    Require(model.hasNormals == mesh.HasVertexAttribute(VertexAttribute.Normal) &&
                        model.hasTangents == mesh.HasVertexAttribute(VertexAttribute.Tangent) &&
                        model.hasColors == mesh.HasVertexAttribute(VertexAttribute.Color),
                        "Mixed normal/tangent/color layouts require an explicit bake path.");
                    for (int uv = 0; uv < 8; uv++)
                        Require(model.uvDimensions[uv] == mesh.GetVertexAttributeDimension(UvAttribute(uv)),
                            "Mixed UV layouts require an explicit bake path.");
                }
                var part = new Part { renderer = meshRenderer, mesh = mesh, matrix = matrix };
                model.parts.Add(part);
                AppendPart(model, part);
            }
            Require(model.positions.Count > 0 && model.corners.Count <= 4096,
                "Invalid combined geometry/bounds count.");
            model.bounds = Measure(model.corners, Matrix4x4.identity);
            model.report.original_root_bounds = model.bounds;
            model.report.retained_bounds_corners = model.corners.Count;
            model.report.source_vertices = model.positions.Count;

            var result = new Mesh { name = spec.id + "_StaticPresentation",
                indexFormat = model.positions.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            model.mesh = result;
            try
            {
                result.SetVertices(model.positions);
                if (model.hasNormals) result.SetNormals(model.normals);
                if (model.hasTangents) result.SetTangents(model.tangents);
                if (model.hasColors) result.SetColors(model.colors);
                for (int channel = 0; channel < 8; channel++) SetUVs(result, model, channel);
                result.subMeshCount = model.groups.Count;
                for (int group = 0; group < model.groups.Count; group++)
                    result.SetTriangles(model.groups[group].indices, group, false);
                // This is the exact union of old per-part bounds in source-root
                // space. The passive descriptor preserves the un-unioned corners
                // for the different measurement order used during equip/pickup.
                result.bounds = model.bounds;
                VerifyGeometry(result, model);
                VerifyCornerTransforms(model);
                model.report.baked_vertices = result.vertexCount;
                model.report.baked_submeshes = result.subMeshCount;
            var uniqueSourceMeshes = new HashSet<Mesh>();
            foreach (Part part in model.parts)
                if (uniqueSourceMeshes.Add(part.mesh))
                {
                    model.report.source_vertex_buffer_bytes += VertexBufferBytes(part.mesh);
                    model.report.source_index_buffer_bytes += IndexBufferBytes(part.mesh);
                }
            model.report.baked_vertex_buffer_bytes = VertexBufferBytes(result);
            model.report.baked_index_buffer_bytes = IndexBufferBytes(result);
                model.report.baked_root_bounds = result.bounds;
                model.report.baked_triangles = 0;
                model.report.material_groups = new string[model.groups.Count];
                model.report.material_asset_paths = new string[model.groups.Count];
                for (int i = 0; i < model.groups.Count; i++)
                {
                    model.report.baked_triangles += model.groups[i].indices.Count / 3;
                    model.report.material_groups[i] = model.groups[i].key;
                    model.report.material_asset_paths[i] = AssetDatabase.GetAssetPath(model.groups[i].material);
                }
                Require(model.report.source_triangles == model.report.baked_triangles,
                    "Triangle count changed unexpectedly.");
                model.report.geometry_verified = true;
                return model;
            }
            catch
            {
                Object.DestroyImmediate(result);
                throw;
            }
        }

        private static void AppendPart(Model model, Part part)
        {
            Mesh mesh = part.mesh;
            int offset = model.positions.Count;
            Matrix4x4 normalMatrix = part.matrix.inverse.transpose;
            using (Mesh.MeshDataArray snapshots = MeshUtility.AcquireReadOnlyMeshData(mesh))
            {
                Mesh.MeshData data = snapshots[0];
#if UNITY_6000_3_OR_NEWER
                Require(data.lodCount <= 1,
                    "Native mesh LODs require an explicit bake path; only LOD0 must not be copied.");
#endif
                int count = data.vertexCount;
                using (var values = new NativeArray<Vector3>(count, Allocator.Temp))
                {
                    data.GetVertices(values);
                    for (int i = 0; i < count; i++)
                    {
                        Vector3 position = part.matrix.MultiplyPoint3x4(values[i]);
                        Require(Finite(position), "Non-finite vertex in source mesh.");
                        model.positions.Add(position);
                    }
                    if (model.hasNormals)
                    {
                        data.GetNormals(values);
                        for (int i = 0; i < count; i++)
                        {
                            Vector3 normal = normalMatrix.MultiplyVector(values[i]);
                            Require(Finite(normal) && normal.sqrMagnitude > 0.00000001f,
                                "Invalid source normal.");
                            model.normals.Add(normal.normalized);
                        }
                    }
                }
                if (model.hasTangents)
                    using (var values = new NativeArray<Vector4>(count, Allocator.Temp))
                    {
                        data.GetTangents(values);
                        for (int i = 0; i < count; i++)
                        {
                            Vector4 source = values[i];
                            Vector3 direction = part.matrix.MultiplyVector(new Vector3(source.x, source.y, source.z));
                            Require(Finite(direction) && direction.sqrMagnitude > 0.00000001f &&
                                (Mathf.Abs(source.w - 1f) < Epsilon || Mathf.Abs(source.w + 1f) < Epsilon),
                                "Invalid source tangent.");
                            direction.Normalize();
                            model.tangents.Add(new Vector4(direction.x, direction.y, direction.z, source.w));
                        }
                    }
                if (model.hasColors)
                    using (var values = new NativeArray<Color>(count, Allocator.Temp))
                    {
                        data.GetColors(values);
                        for (int i = 0; i < count; i++) model.colors.Add(values[i]);
                    }
                for (int channel = 0; channel < 8; channel++)
                {
                    if (model.uvDimensions[channel] == 0) continue;
                    Require(model.uvDimensions[channel] >= 2 && model.uvDimensions[channel] <= 4,
                        "One-dimensional UV attributes require an explicit bake path.");
                    using (var values = new NativeArray<Vector4>(count, Allocator.Temp))
                    {
                        data.GetUVs(channel, values);
                        for (int i = 0; i < count; i++) model.uv[channel].Add(values[i]);
                    }
                }
                Material[] materials = part.renderer.sharedMaterials;
                for (int submesh = 0; submesh < mesh.subMeshCount; submesh++)
                {
                    Require(mesh.GetTopology(submesh) == MeshTopology.Triangles,
                        "Only triangle topology is supported.");
                    int countIndices = checked((int)mesh.GetIndexCount(submesh));
                    Require(countIndices > 0 && countIndices % 3 == 0 && materials[submesh] != null &&
                        AssetDatabase.Contains(materials[submesh]), "Invalid source material/indices.");
                    MaterialGroup group = GroupFor(model, materials[submesh]);
                    using (var values = new NativeArray<int>(countIndices, Allocator.Temp))
                    {
                        data.GetIndices(values, submesh, true);
                        for (int i = 0; i < values.Length; i++)
                        {
                            int index = values[i];
                            Require(index >= 0 && index < count, "Invalid vertex index.");
                            group.indices.Add(checked(offset + index));
                        }
                    }
                    model.report.source_submeshes++;
                    model.report.source_triangles += countIndices / 3;
                }
            }
            Bounds bounds = mesh.bounds;
            for (int i = 0; i < 8; i++)
                model.corners.Add(part.matrix.MultiplyPoint3x4(Corner(bounds, i)));
        }

        private static MaterialGroup GroupFor(Model model, Material material)
        {
            string materialPath = AssetDatabase.GetAssetPath(material);
            Require(materialPath.EndsWith(".mat", StringComparison.OrdinalIgnoreCase) && AssetDatabase.IsMainAsset(material),
                "An embedded material would retain an original-model dependency; review/extract it before baking: " + materialPath);
            string resource = model.spec.modelResource;
            string key;
            if (resource == "AarisWeapons/PBR/BattleRifle/BattleRifle")
                key = material.name.IndexOf("Drum", StringComparison.OrdinalIgnoreCase) >= 0
                    ? "BattleRifle_Drum" : "BattleRifle_Finish";
            else if (resource == "AarisWeapons/PBR/Sniper/Sniper")
                key = material.name.IndexOf("Optic", StringComparison.OrdinalIgnoreCase) >= 0
                    ? "Sniper_Optic" : "Sniper_Finish";
            else key = model.spec.id + "_Finish";
            foreach (MaterialGroup group in model.groups) if (group.key == key) return group;
            var created = new MaterialGroup { key = key, material = material };
            model.groups.Add(created);
            return created;
        }

        private static void VerifyGeometry(Mesh result, Model model)
        {
            Require(result.vertexCount == model.positions.Count && result.subMeshCount == model.groups.Count,
                "Baked vertex/submesh counts do not match source.");
            using (Mesh.MeshDataArray snapshots = MeshUtility.AcquireReadOnlyMeshData(result))
            {
                Mesh.MeshData data = snapshots[0];
                using (var values = new NativeArray<Vector3>(data.vertexCount, Allocator.Temp))
                {
                    data.GetVertices(values);
                    for (int i = 0; i < values.Length; i++)
                    {
                        float error = Vector3.Distance(values[i], model.positions[i]);
                        model.report.maximum_position_error = Mathf.Max(model.report.maximum_position_error, error);
                        Require(Finite(values[i]) && error <= Epsilon, "Baked vertex changed.");
                        Require(WithinBounds(result.bounds, values[i]), "Baked bounds exclude geometry.");
                    }
                    if (model.hasNormals)
                    {
                        data.GetNormals(values);
                        for (int i = 0; i < values.Length; i++)
                        {
                            float error = Vector3.Distance(values[i], model.normals[i]);
                            model.report.maximum_normal_error = Mathf.Max(model.report.maximum_normal_error, error);
                            Require(error <= Epsilon, "Baked normal changed.");
                        }
                    }
                }
                using (var values = new NativeArray<Vector4>(data.vertexCount, Allocator.Temp))
                {
                    if (model.hasTangents)
                    {
                        data.GetTangents(values);
                        for (int i = 0; i < values.Length; i++)
                        {
                            float error = Vector4.Distance(values[i], model.tangents[i]);
                            model.report.maximum_tangent_error = Mathf.Max(model.report.maximum_tangent_error, error);
                            Require(error <= Epsilon, "Baked tangent changed.");
                        }
                    }
                    for (int channel = 0; channel < 8; channel++)
                    {
                        Require(result.GetVertexAttributeDimension(UvAttribute(channel)) == model.uvDimensions[channel],
                            "Baked UV dimension changed.");
                        if (model.uvDimensions[channel] == 0) continue;
                        data.GetUVs(channel, values);
                        for (int i = 0; i < values.Length; i++)
                        {
                            float error = Vector4.Distance(values[i], model.uv[channel][i]);
                            model.report.maximum_uv_error = Mathf.Max(model.report.maximum_uv_error, error);
                            Require(error <= Epsilon, "Baked UV changed.");
                        }
                    }
                }
                if (model.hasColors)
                    using (var values = new NativeArray<Color>(data.vertexCount, Allocator.Temp))
                    {
                        data.GetColors(values);
                        for (int i = 0; i < values.Length; i++)
                        {
                            float error = Vector4.Distance(values[i], model.colors[i]);
                            model.report.maximum_color_error = Mathf.Max(model.report.maximum_color_error, error);
                            Require(error <= Epsilon, "Baked color changed.");
                        }
                    }
                for (int group = 0; group < model.groups.Count; group++)
                {
                    List<int> expected = model.groups[group].indices;
                    Require(result.GetIndexCount(group) == expected.Count, "Baked triangle count changed.");
                    using (var values = new NativeArray<int>(expected.Count, Allocator.Temp))
                    {
                        data.GetIndices(values, group, true);
                        for (int i = 0; i < values.Length; i++)
                            Require(values[i] == expected[i], "Triangle order/finish assignment changed.");
                    }
                }
            }
            Require(BoundsError(result.bounds, model.bounds) <= Epsilon, "Baked root bounds changed.");
        }

        private static void VerifyCornerTransforms(Model model)
        {
            Quaternion imported = Quaternion.Euler(0f, 180f, 0f);
            Quaternion[] rotations = { imported, Quaternion.Euler(0f, 0f, -75f) * imported,
                Quaternion.Euler(17f, 37f, -22f) * imported };
            for (int turn = 0; turn < rotations.Length; turn++)
            {
                Matrix4x4 outer = Matrix4x4.TRS(Vector3.zero, rotations[turn], model.source.transform.localScale);
                var expected = new List<Vector3>(model.corners.Count);
                foreach (Part part in model.parts)
                    for (int i = 0; i < 8; i++)
                        expected.Add((outer * part.matrix).MultiplyPoint3x4(Corner(part.mesh.bounds, i)));
                Bounds reference = Measure(expected, Matrix4x4.identity);
                Bounds baked = Measure(model.corners, outer);
                float error = BoundsError(reference, baked);
                Require(error <= Epsilon * Mathf.Max(1f, reference.size.magnitude),
                    "Original corner measurement changed after rotation.");
                if (turn == 0) model.report.held_bounds_error = error;
                if (turn == 1) model.report.loot_bounds_error = error;
            }
            model.report.source_corners_verified = true;
        }

        private static GameObject MakeRoot(Model model, string id, Scene preview)
        {
            // Unity's preview utilities use this native constructor so creation
            // does not dirty the user's current scene before the object moves.
            var root = EditorUtility.CreateGameObjectWithHideFlags(id + " Presentation", HideFlags.HideAndDontSave);
            SceneManager.MoveGameObjectToScene(root, preview);
            root.hideFlags = HideFlags.None;
            root.transform.hideFlags = HideFlags.None;
            root.layer = model.referenceRenderer.gameObject.layer;
            root.transform.localPosition = model.source.transform.localPosition;
            root.transform.localRotation = model.source.transform.localRotation;
            root.transform.localScale = model.source.transform.localScale;
            root.AddComponent<MeshFilter>().sharedMesh = model.mesh;
            var renderer = root.AddComponent<MeshRenderer>();
            MeshRenderer source = model.referenceRenderer;
            renderer.shadowCastingMode = source.shadowCastingMode;
            renderer.receiveShadows = source.receiveShadows;
            renderer.lightProbeUsage = source.lightProbeUsage;
            renderer.reflectionProbeUsage = source.reflectionProbeUsage;
            renderer.motionVectorGenerationMode = source.motionVectorGenerationMode;
            renderer.renderingLayerMask = source.renderingLayerMask;
            renderer.allowOcclusionWhenDynamic = source.allowOcclusionWhenDynamic;
            renderer.sortingLayerID = source.sortingLayerID;
            renderer.sortingOrder = source.sortingOrder;
            var materials = new Material[model.groups.Count];
            for (int i = 0; i < materials.Length; i++) materials[i] = model.groups[i].material;
            renderer.sharedMaterials = materials;
            var descriptor = root.AddComponent<AarisBakedWeaponBounds>();
            var serialized = new SerializedObject(descriptor);
            serialized.FindProperty("bakedMesh").objectReferenceValue = model.mesh;
            SerializedProperty corners = serialized.FindProperty("sourceBoundsCorners");
            corners.arraySize = model.corners.Count;
            for (int i = 0; i < model.corners.Count; i++) corners.GetArrayElementAtIndex(i).vector3Value = model.corners[i];
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return root;
        }

        private static void VerifySavedPrefab(GameObject asset, Model model)
        {
            Require(asset.GetComponentsInChildren<Renderer>(true).Length == 1 &&
                asset.GetComponentsInChildren<MeshFilter>(true).Length == 1 &&
                asset.GetComponent<MeshFilter>().sharedMesh == model.mesh,
                "Saved prefab does not reference exactly one baked mesh/renderer.");
            Require(asset.transform.localScale == model.source.transform.localScale &&
                asset.transform.localRotation == model.source.transform.localRotation &&
                asset.transform.localPosition == model.source.transform.localPosition,
                "Saved prefab root pose changed.");
            Material[] materials = asset.GetComponent<MeshRenderer>().sharedMaterials;
            Require(materials.Length == model.groups.Count, "Saved material group count changed.");
            for (int i = 0; i < materials.Length; i++)
                Require(materials[i] == model.groups[i].material, "Saved material semantic changed.");
            var descriptor = asset.GetComponent<AarisBakedWeaponBounds>();
            Require(descriptor != null, "Saved original-bounds descriptor is missing.");
            var serialized = new SerializedObject(descriptor);
            Require(serialized.FindProperty("bakedMesh").objectReferenceValue == model.mesh,
                "Saved bounds descriptor references the wrong mesh.");
            SerializedProperty corners = serialized.FindProperty("sourceBoundsCorners");
            Require(corners.arraySize == model.corners.Count, "Saved source corner count changed.");
            for (int i = 0; i < corners.arraySize; i++)
                Require((corners.GetArrayElementAtIndex(i).vector3Value - model.corners[i]).sqrMagnitude <= Epsilon * Epsilon,
                    "Saved source corner changed.");
            VerifyGeometry(model.mesh, model);
        }

        private static bool SameRendererState(MeshRenderer a, MeshRenderer b) =>
            a.shadowCastingMode == b.shadowCastingMode && a.receiveShadows == b.receiveShadows &&
            a.lightProbeUsage == b.lightProbeUsage && a.reflectionProbeUsage == b.reflectionProbeUsage &&
            a.motionVectorGenerationMode == b.motionVectorGenerationMode && a.renderingLayerMask == b.renderingLayerMask &&
            a.allowOcclusionWhenDynamic == b.allowOcclusionWhenDynamic && a.sortingLayerID == b.sortingLayerID &&
            a.sortingOrder == b.sortingOrder && a.probeAnchor == null && b.probeAnchor == null &&
            a.gameObject.layer == b.gameObject.layer &&
            a.lightProbeProxyVolumeOverride == null && b.lightProbeProxyVolumeOverride == null &&
            (a.lightmapIndex == -1 || a.lightmapIndex == 65535) &&
            (b.lightmapIndex == -1 || b.lightmapIndex == 65535);

        private static void SetUVs(Mesh mesh, Model model, int channel)
        {
            int dimension = model.uvDimensions[channel];
            if (dimension == 0) return;
            List<Vector4> source = model.uv[channel];
            if (dimension == 2)
            {
                var values = new List<Vector2>(source.Count);
                foreach (Vector4 value in source) values.Add(new Vector2(value.x, value.y));
                mesh.SetUVs(channel, values);
            }
            else if (dimension == 3)
            {
                var values = new List<Vector3>(source.Count);
                foreach (Vector4 value in source) values.Add(new Vector3(value.x, value.y, value.z));
                mesh.SetUVs(channel, values);
            }
            else mesh.SetUVs(channel, source);
        }

        private static VertexAttribute UvAttribute(int channel) => (VertexAttribute)((int)VertexAttribute.TexCoord0 + channel);
        private static Vector3 Corner(Bounds bounds, int corner) => bounds.center + new Vector3(
            (corner & 1) == 0 ? -bounds.extents.x : bounds.extents.x,
            (corner & 2) == 0 ? -bounds.extents.y : bounds.extents.y,
            (corner & 4) == 0 ? -bounds.extents.z : bounds.extents.z);
        private static Bounds Measure(List<Vector3> corners, Matrix4x4 transform)
        {
            Require(corners.Count > 0, "No bounds corners.");
            var result = new Bounds(transform.MultiplyPoint3x4(corners[0]), Vector3.zero);
            for (int i = 1; i < corners.Count; i++) result.Encapsulate(transform.MultiplyPoint3x4(corners[i]));
            return result;
        }
        private static float BoundsError(Bounds a, Bounds b) => Mathf.Max(Vector3.Distance(a.min, b.min), Vector3.Distance(a.max, b.max));
        private static bool WithinBounds(Bounds bounds, Vector3 point)
        {
            bounds.Expand(Epsilon * Mathf.Max(1f, bounds.size.magnitude) * 2f);
            return bounds.Contains(point);
        }
        private static bool Finite(Vector3 p) => Finite(p.x) && Finite(p.y) && Finite(p.z);
        private static long VertexBufferBytes(Mesh mesh)
        {
            long bytes = 0;
            for (int stream = 0; stream < mesh.vertexBufferCount; stream++)
                bytes += (long)mesh.GetVertexBufferStride(stream) * mesh.vertexCount;
            return bytes;
        }
        private static long IndexBufferBytes(Mesh mesh)
        {
            long indices = 0;
            for (int submesh = 0; submesh < mesh.subMeshCount; submesh++)
                indices = Math.Max(indices, (long)mesh.GetIndexStart(submesh) + mesh.GetIndexCount(submesh));
            return indices * (mesh.indexFormat == IndexFormat.UInt32 ? 4 : 2);
        }
        private static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        private static bool Finite(Matrix4x4 m)
        {
            for (int i = 0; i < 16; i++) if (!Finite(m[i])) return false;
            return true;
        }
        private static void Require(bool okay, string reason)
        {
            if (!okay) throw new InvalidOperationException("AARIS_PRESENTATION_BAKE: " + reason);
        }
        private static bool SafeId(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            foreach (char c in id) if (!char.IsLetterOrDigit(c) && c != '_') return false;
            return true;
        }
        private static string ExpectedResource(string id)
        {
            switch (id)
            {
                case "SMG": return "AarisWeapons/PBR/GreaseGun/Grease_Gun";
                case "AssaultRifle": return "AarisWeapons/PBR/M4A1/M4A1";
                case "BattleRifle": case "DMR": return "AarisWeapons/PBR/BattleRifle/BattleRifle";
                case "Sniper": return "AarisWeapons/PBR/Sniper/Sniper";
                case "Shotgun": return "AarisWeapons/PBR/Shotgun/Shotgun";
                default: return null;
            }
        }
        private static bool AssetExists(string path) => File.Exists(path) || File.Exists(path + ".meta") || AssetDatabase.LoadMainAssetAtPath(path) != null;
        private static void EnsureFolder(string folder)
        {
            string[] segments = folder.Split('/');
            string current = segments[0];
            for (int i = 1; i < segments.Length; i++)
            {
                string next = current + "/" + segments[i];
                if (!AssetDatabase.IsValidFolder(next))
                    Require(!string.IsNullOrEmpty(AssetDatabase.CreateFolder(current, segments[i])), "Could not create asset folder.");
                current = next;
            }
        }
        private static ModelReport CloneReport(ModelReport source) => JsonUtility.FromJson<ModelReport>(JsonUtility.ToJson(source));
        private static string ResolveReportPath()
        {
            string path = Environment.GetEnvironmentVariable("AARIS_WEAPON_BAKE_REPORT");
            if (string.IsNullOrWhiteSpace(path)) path = "/tmp/aaris-weapon-presentation-bake-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + ".json";
            path = Path.GetFullPath(path);
            Require(path.StartsWith("/tmp/", StringComparison.Ordinal) && path.EndsWith(".json", StringComparison.OrdinalIgnoreCase),
                "Bake report must be a JSON file under /tmp.");
            Require(!File.Exists(path), "Refusing to overwrite a prior bake report.");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            return path;
        }
    }
}
#endif
