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
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    /// <summary>Read native saved placements and lower bark; never snap, instantiate, save or change a renderer.</summary>
    public static class AarisTreeGroundContactAudit
    {
        const string Main = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string TreeFolder = "Assets/TerrainDemoScene_URP/Prefabs/Trees/";
        const string TreeShader = "Aaris/Nature/SpeedTree8Mobile";
        const string Passes = "Assets/TerrainDemoScene_URP/ShaderGraphs/CustomFunctions/AarisSpeedTree8MobilePasses.hlsl";
        const string RootFunctionHash = "014ee588bf42a034a39b99c12810015ed291d68e6c19b0fa1b1a0006e2fb2129";
        const string Output = "/tmp/aaris-world-upgrade/tree-ground-contact";
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        [Serializable] public sealed class Family
        {
            public string prefab, classification, modelReason;
            public string[] shaders, meshes;
            public Vector3 prefabRootPosition, prefabRootScale;
            public Quaternion prefabRootRotation;
            public Bounds lod0Bounds;
            public int instances, measured, lowerBarkSamples, bottomRimSamples, potentialAirGaps, exposedRims, terrainHolePivots, unmeasured;
            public bool tree, modelAvailable;
            public float minimumPivotOffset, maximumPivotOffset, maximumMinimumRootGap;
        }
        [Serializable] public sealed class Tile
        {
            public string terrain, data, beforeHash, afterHash;
            public Vector3 origin, size;
            public int nativeInstances, nativeTrees, otherInstances;
            public float gapTolerance;
        }
        [Serializable] public sealed class Finding
        {
            public string terrain, prefab, reason;
            public int index, prototypeIndex, samples, samplesAtOrBelowGround, rimSamples, exposedRimSamples;
            public Vector3 position;
            public float pivotOffset, boundsBottomAtPivot, minimumRawRootGap, minimumShapedRootGap;
            public float maximumShapedRootGap, maximumShapedRimGap, maximumRootSinkReach, tolerance, slope;
            public bool terrainHole, potentialAirGap;
        }
        [Serializable] public sealed class Report
        {
            public string status = "failed", reason = "INCOMPLETE", utc, unityVersion, sceneHash, shaderHash, rootFunctionHash;
            public string scope = "Saved Main TerrainData TreeInstances only; LOD0 lower bark in rest pose and current pinned root shader deformation. No placement changes. All lower-bark sample vertices above terrain is a review finding, not proof of every triangle, animated frame, billboard or terrain LOD. Other native prototypes are inventoried separately.";
            public string toleranceReason = "Maximum of 5 mm and one 16-bit terrain height step. The existing shader sink, up to 0.092 object-space metres times the actual renderer/prefab/instance vertical scale, is applied before measuring each root gap; it is not counted twice as tolerance.";
            public int nativeInstances, treeInstances, otherInstances, measuredTrees, potentialAirGaps, exposedRims, holePivots, unmeasuredTrees;
            public int treeFamilies, otherFamilies;
            public bool sourceFilesUnchanged, savedScenesRemainClean;
            public Tile[] tiles = Array.Empty<Tile>();
            public Family[] families = Array.Empty<Family>();
            public Finding[] findings = Array.Empty<Finding>();
            public Finding[] worstExposedRims = Array.Empty<Finding>();
        }
        sealed class RootPoint { internal Vector3 raw, shaped; internal float maximumSink; internal bool rim; }
        sealed class Model { internal Family row; internal RootPoint[] points = Array.Empty<RootPoint>(); }

        [MenuItem("Aaris/World Art/Audit saved native tree ground contact")]
        public static void Run()
        {
            Directory.CreateDirectory(Output);
            var report = new Report { utc = DateTime.UtcNow.ToString("O"), unityVersion = Application.unityVersion };
            var models = new Dictionary<GameObject, Model>();
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            var tileRows = new List<Tile>(); var findings = new List<Finding>(); var rimFindings = new List<Finding>();
            var csv = new StringBuilder("terrain,index,prototype,prefab,class,x,y,z,pivot_offset,bounds_bottom_at_pivot,min_raw_root_gap,min_shaped_root_gap,max_shaped_root_gap,root_sink_reach,tolerance,slope,samples,contact_samples,rim_samples,exposed_rim_samples,max_shaped_rim_gap,hole,reason\n");
            try
            {
                Check(!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling && !EditorApplication.isUpdating, "EDITOR_MUST_BE_IDLE");
                RequireCleanScenes();
                Scene main = SceneManager.GetSceneByPath(Main);
                Check(main.IsValid() && main.isLoaded, "SAVED_MAIN_MUST_ALREADY_BE_LOADED");
                Watch(Main, files); Watch(Passes, files); report.sceneHash = files[Main]; report.shaderHash = files[Passes];
                string shader = File.ReadAllText(Absolute(Passes)).Replace("\r\n", "\n");
                int first = shader.IndexOf("void AarisShapeTreeRoot(", StringComparison.Ordinal);
                Check(first >= 0, "ROOT_SHADER_FUNCTION_MISSING");
                int end = shader.IndexOf("\n}", first, StringComparison.Ordinal);
                Check(end > first, "ROOT_SHADER_FUNCTION_INCOMPLETE");
                report.rootFunctionHash = Hash(Encoding.UTF8.GetBytes(shader.Substring(first, end + 2 - first)));
                Check(report.rootFunctionHash == RootFunctionHash, "ROOT_SHADER_CHANGED_REVIEW_MODEL_FIRST");
                Terrain[] terrains = main.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Terrain>(true)).OrderBy(t => t.name, StringComparer.Ordinal).ToArray();
                Check(terrains.Length == 4, "EXPECTED_FOUR_SAVED_MAIN_TERRAINS");
                Check(terrains.Sum(t => t.terrainData == null ? 0 : t.terrainData.treeInstanceCount) <= 200000, "NATIVE_TREE_AUDIT_BOUND_EXCEEDED");
                foreach (Terrain terrain in terrains)
                {
                    TerrainData data = terrain.terrainData;
                    Check(data != null && !EditorUtility.IsDirty(data) && terrain.transform.rotation == Quaternion.identity && terrain.transform.lossyScale == Vector3.one, "SAVED_UNTRANSFORMED_TERRAIN_REQUIRED");
                    string path = AssetDatabase.GetAssetPath(data); Watch(path, files); Watch(path + ".meta", files);
                    TreePrototype[] prototypes = data.treePrototypes; TreeInstance[] instances = data.treeInstances;
                    var tile = new Tile { terrain = terrain.name, data = path, beforeHash = files[path], origin = terrain.GetPosition(), size = data.size,
                        nativeInstances = instances.Length, gapTolerance = Mathf.Max(.005f, data.size.y / 65535f) };
                    tileRows.Add(tile);
                    var lookup = new Model[prototypes.Length];
                    for (int p = 0; p < prototypes.Length; p++)
                    {
                        GameObject prefab = prototypes[p].prefab;
                        Check(prefab != null, "NATIVE_PROTOTYPE_PREFAB_MISSING");
                        if (!models.TryGetValue(prefab, out Model model)) { model = ReadModel(prefab, files); models.Add(prefab, model); }
                        lookup[p] = model;
                    }
                    for (int i = 0; i < instances.Length; i++)
                    {
                        TreeInstance instance = instances[i]; report.nativeInstances++;
                        if (instance.prototypeIndex < 0 || instance.prototypeIndex >= lookup.Length)
                        { report.unmeasuredTrees++; findings.Add(new Finding { terrain = terrain.name, index = i, prototypeIndex = instance.prototypeIndex, reason = "INVALID_PROTOTYPE_INDEX" }); continue; }
                        Model model = lookup[instance.prototypeIndex]; Family family = model.row; family.instances++;
                        Vector3 position = tile.origin + Vector3.Scale(instance.position, tile.size);
                        var row = new Finding { terrain = terrain.name, index = i, prototypeIndex = instance.prototypeIndex, prefab = family.prefab, position = position, tolerance = tile.gapTolerance };
                        if (family.tree) { report.treeInstances++; tile.nativeTrees++; } else { report.otherInstances++; tile.otherInstances++; }
                        try
                        {
                            Check(Finite(instance.position) && Finite(position) && Finite(instance.widthScale) && Finite(instance.heightScale) && Finite(instance.rotation) && instance.widthScale > 0 && instance.heightScale > 0 &&
                                instance.position.x >= 0 && instance.position.x <= 1 && instance.position.y >= 0 && instance.position.y <= 1 && instance.position.z >= 0 && instance.position.z <= 1, "INVALID_SAVED_PLACEMENT");
                            float ground = tile.origin.y + data.GetInterpolatedHeight(instance.position.x, instance.position.z);
                            row.pivotOffset = position.y - ground;
                            row.slope = data.GetSteepness(instance.position.x, instance.position.z);
                            row.terrainHole = Hole(data, instance.position.x, instance.position.z);
                            row.boundsBottomAtPivot = row.pivotOffset + family.lod0Bounds.min.y * instance.heightScale;
                            if (!family.tree) row.reason = "NON_TREE_NATIVE_PROTOTYPE_PIVOT_ONLY";
                            else
                            {
                                Check(model.row.modelAvailable, "ROOT_MODEL_UNAVAILABLE:" + model.row.modelReason);
                                Matrix4x4 matrix = Matrix4x4.TRS(position, Quaternion.Euler(0, instance.rotation * Mathf.Rad2Deg, 0), new Vector3(instance.widthScale, instance.heightScale, instance.widthScale));
                                float minRaw = float.PositiveInfinity, minShaped = float.PositiveInfinity, maxShaped = float.NegativeInfinity, maxRim = float.NegativeInfinity;
                                foreach (RootPoint point in model.points)
                                {
                                    Vector3 raw = matrix.MultiplyPoint3x4(point.raw), shaped = matrix.MultiplyPoint3x4(point.shaped);
                                    float rawGap = raw.y - HeightAt(raw, terrains, out bool rawHole), shapedGap = shaped.y - HeightAt(shaped, terrains, out bool shapedHole);
                                    Check(!rawHole && !shapedHole, "LOWER_BARK_OVER_TERRAIN_HOLE");
                                    minRaw = Mathf.Min(minRaw, rawGap); minShaped = Mathf.Min(minShaped, shapedGap); maxShaped = Mathf.Max(maxShaped, shapedGap);
                                    row.maximumRootSinkReach = Mathf.Max(row.maximumRootSinkReach, point.maximumSink * instance.heightScale);
                                    row.samples++; if (shapedGap <= row.tolerance) row.samplesAtOrBelowGround++;
                                    if (point.rim) { row.rimSamples++; maxRim = Mathf.Max(maxRim, shapedGap); if (shapedGap > row.tolerance) row.exposedRimSamples++; }
                                }
                                row.minimumRawRootGap = minRaw; row.minimumShapedRootGap = minShaped; row.maximumShapedRootGap = maxShaped; row.maximumShapedRimGap = maxRim;
                                row.potentialAirGap = minShaped > row.tolerance;
                                row.reason = row.terrainHole ? "TREE_PIVOT_OVER_TERRAIN_HOLE" : row.potentialAirGap ? "ALL_SAMPLED_LOWER_BARK_ABOVE_TERRAIN" : "SAMPLED_LOWER_BARK_CONTACTS_TERRAIN";
                                if (family.measured == 0) { family.minimumPivotOffset = family.maximumPivotOffset = row.pivotOffset; family.maximumMinimumRootGap = minShaped; }
                                else { family.minimumPivotOffset = Mathf.Min(family.minimumPivotOffset, row.pivotOffset); family.maximumPivotOffset = Mathf.Max(family.maximumPivotOffset, row.pivotOffset); family.maximumMinimumRootGap = Mathf.Max(family.maximumMinimumRootGap, minShaped); }
                                family.measured++; report.measuredTrees++;
                                if (row.potentialAirGap) { family.potentialAirGaps++; report.potentialAirGaps++; }
                                if (row.exposedRimSamples > 0) { family.exposedRims++; report.exposedRims++; }
                                if (row.terrainHole) { family.terrainHolePivots++; report.holePivots++; }
                            }
                        }
                        catch (Exception error)
                        {
                            row.reason = error.Message;
                            if (family.tree) { family.unmeasured++; report.unmeasuredTrees++; }
                        }
                        if (family.tree && (row.potentialAirGap || row.terrainHole || row.samples == 0 || row.reason != "SAMPLED_LOWER_BARK_CONTACTS_TERRAIN")) findings.Add(row);
                        if (family.tree && row.exposedRimSamples > 0) rimFindings.Add(row);
                        csv.AppendLine(string.Join(",", Q(row.terrain), i.ToString(Invariant), instance.prototypeIndex.ToString(Invariant), Q(family.prefab), Q(family.classification), F(position.x), F(position.y), F(position.z),
                            F(row.pivotOffset), F(row.boundsBottomAtPivot), F(row.minimumRawRootGap), F(row.minimumShapedRootGap), F(row.maximumShapedRootGap), F(row.maximumRootSinkReach), F(row.tolerance), F(row.slope),
                            row.samples.ToString(Invariant), row.samplesAtOrBelowGround.ToString(Invariant), row.rimSamples.ToString(Invariant), row.exposedRimSamples.ToString(Invariant), F(row.maximumShapedRimGap), row.terrainHole ? "1" : "0", Q(row.reason)));
                    }
                    Check(!EditorUtility.IsDirty(data), "AUDIT_DIRTIED_TERRAIN_DATA");
                }
                foreach (var file in files) Check(HashFile(file.Key) == file.Value, "SOURCE_FILE_CHANGED:" + file.Key);
                foreach (Tile tile in tileRows) tile.afterHash = HashFile(tile.data);
                report.sourceFilesUnchanged = true; RequireCleanScenes(); report.savedScenesRemainClean = true;
                Check(report.treeInstances > 0, "NO_NATIVE_TREE_FAMILIES_FOUND");
                report.status = report.potentialAirGaps == 0 && report.holePivots == 0 && report.unmeasuredTrees == 0 ? "audited_no_sampled_root_airgaps" : "audited_contact_findings_require_review";
                report.reason = "REST_POSE_NATIVE_PLACEMENTS_RECORDED_NO_ASSETS_CHANGED";
                Debug.Log("AARIS_TREE_GROUND_CONTACT " + report.status + " trees=" + report.treeInstances + " measured=" + report.measuredTrees + " possible_air_gaps=" + report.potentialAirGaps + " unmeasured=" + report.unmeasuredTrees);
            }
            catch (Exception error) { report.status = "failed"; report.reason = error.GetType().Name + ":" + error.Message; throw; }
            finally
            {
                report.tiles = tileRows.ToArray(); report.families = models.Values.Select(m => m.row).OrderBy(r => r.prefab, StringComparer.Ordinal).ToArray();
                report.treeFamilies = report.families.Count(f => f.tree); report.otherFamilies = report.families.Length - report.treeFamilies;
                report.findings = findings.ToArray();
                report.worstExposedRims = rimFindings.OrderByDescending(r => r.maximumShapedRimGap).Take(32).ToArray();
                File.WriteAllText(Output + "/instances.csv", csv.ToString());
                File.WriteAllText(Output + "/result.json", JsonUtility.ToJson(report, true));
            }
        }

        static Model ReadModel(GameObject prefab, Dictionary<string, string> files)
        {
            string path = AssetDatabase.GetAssetPath(prefab); Watch(path, files); Watch(path + ".meta", files);
            string[] shaders = prefab.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials).Where(m => m != null).Select(m => m.shader == null ? "MISSING" : m.shader.name).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToArray();
            bool tree = path.StartsWith(TreeFolder, StringComparison.Ordinal) || shaders.Any(s => s.IndexOf("SpeedTree", StringComparison.OrdinalIgnoreCase) >= 0);
            string kind = tree ? "native_tree_family" : path.IndexOf("rock", StringComparison.OrdinalIgnoreCase) >= 0 ? "native_rock_path" :
                path.IndexOf("bush", StringComparison.OrdinalIgnoreCase) >= 0 || path.IndexOf("shrub", StringComparison.OrdinalIgnoreCase) >= 0 ? "native_bush_shrub_path" : "native_other_prototype";
            var model = new Model { row = new Family { prefab = path, shaders = shaders, tree = tree, classification = kind, prefabRootPosition = prefab.transform.localPosition,
                prefabRootRotation = prefab.transform.localRotation, prefabRootScale = prefab.transform.localScale } };
            if (!tree) { model.row.modelReason = "EXCLUDED_FROM_TREE_GROUND_CONTACT"; return model; }
            try
            {
                Check(!EditorUtility.IsDirty(prefab), "PREFAB_HAS_UNSAVED_CHANGES");
                // Terrain's saved TreeInstance supplies the root position/yaw, while prefab scale remains effective.
                // Primary contracts: TreeInstance.position; UnityCsReference PaintTreesTool.GetTreeWidth.
                // Native corroboration: the before native-tree-root/leaf frames target Terrain_2_1 instance 401
                // (Pine_B) at (417.576996, 27.008682, -350.022949), within 0.000051 m of the saved camera target.
                // Its visible trunk is there, despite prefab authoring translation (200.796692, -2.807770, 42.558487).
                // Apply the same root-relative model to these six upright families; do not add authoring translation.
                Check(Finite(prefab.transform.localPosition) && prefab.transform.localRotation == Quaternion.identity && Finite(prefab.transform.localScale) &&
                    prefab.transform.localScale.x > 0 && prefab.transform.localScale.y > 0 && prefab.transform.localScale.z > 0, "NONSTANDARD_PREFAB_ROOT_TRANSFORM_REQUIRES_REVIEW");
                var group = prefab.GetComponent<LODGroup>();
                Check(group != null && group.lodCount > 0, "TREE_LOD0_MISSING");
                var points = new List<RootPoint>(); var meshPaths = new List<string>(); bool boundsSet = false;
                foreach (Renderer renderer in group.GetLODs()[0].renderers)
                {
                    Check(renderer is MeshRenderer && renderer.TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh != null, "UNSUPPORTED_LOD0_RENDERER");
                    Mesh mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
                    Check(!EditorUtility.IsDirty(mesh), "MESH_HAS_UNSAVED_CHANGES");
                    string meshPath = AssetDatabase.GetAssetPath(mesh); Watch(meshPath, files); Watch(meshPath + ".meta", files); meshPaths.Add(meshPath);
                    Matrix4x4 toPrefab = Matrix4x4.Scale(prefab.transform.localScale) * prefab.transform.worldToLocalMatrix * renderer.localToWorldMatrix;
                    // Reject tilted/scaled Y axes whose terrain-instance transform needs separate native confirmation.
                    Check(Mathf.Abs(toPrefab.m01) < .00001f && Mathf.Abs(toPrefab.m21) < .00001f && Mathf.Abs(toPrefab.m10) < .00001f && Mathf.Abs(toPrefab.m12) < .00001f && toPrefab.m11 > 0, "NON_UPRIGHT_CHILD_TRANSFORM");
                    Bounds bounds = TransformBounds(mesh.bounds, toPrefab);
                    if (!boundsSet) { model.row.lod0Bounds = bounds; boundsSet = true; } else { Bounds union = model.row.lod0Bounds; union.Encapsulate(bounds); model.row.lod0Bounds = union; }
                    Check(mesh.HasVertexAttribute(VertexAttribute.TexCoord3) && mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord3) == 4, "SPEEDTREE_GEOMETRY_TAGS_MISSING");
                    Material[] materials = renderer.sharedMaterials; Check(materials.Length == mesh.subMeshCount, "SUBMESH_MATERIAL_MISMATCH");
                    using (var read = MeshUtility.AcquireReadOnlyMeshData(mesh))
                    using (var positions = new NativeArray<Vector3>(mesh.vertexCount, Allocator.Temp))
                    using (var tags = new NativeArray<Vector4>(mesh.vertexCount, Allocator.Temp))
                    {
                        read[0].GetVertices(positions); read[0].GetUVs(3, tags);
                        var bark = new bool[mesh.vertexCount];
                        for (int s = 0; s < materials.Length; s++)
                        {
                            Material material = materials[s];
                            Check(material != null && material.shader != null, "TREE_MATERIAL_MISSING");
                            if (material.shader.name != TreeShader || material.IsKeywordEnabled("EFFECT_SUBSURFACE") || material.IsKeywordEnabled("EFFECT_BILLBOARD")) continue;
                            Check(!EditorUtility.IsDirty(material), "MATERIAL_HAS_UNSAVED_CHANGES");
                            Watch(AssetDatabase.GetAssetPath(material), files);
                            var sub = read[0].GetSubMesh(s); Check(sub.topology == MeshTopology.Triangles, "UNSUPPORTED_BARK_TOPOLOGY");
                            using (var indices = new NativeArray<int>(sub.indexCount, Allocator.Temp))
                            { read[0].GetIndices(indices, s, true); foreach (int index in indices) bark[index] = true; }
                        }
                        float lowest = float.PositiveInfinity;
                        for (int v = 0; v < mesh.vertexCount; v++) if (bark[v] && Geometry(tags[v].w) == 0) lowest = Mathf.Min(lowest, positions[v].y);
                        // Include the complete lowest 0.9 object-space metres, not only a few convenient vertices.
                        for (int v = 0; v < mesh.vertexCount; v++) if (bark[v] && Geometry(tags[v].w) == 0 && positions[v].y <= lowest + .90f)
                        {
                            Vector3 raw = positions[v]; Check(Finite(raw), "NONFINITE_BARK_VERTEX");
                            points.Add(new RootPoint { raw = toPrefab.MultiplyPoint3x4(raw), shaped = toPrefab.MultiplyPoint3x4(ShapeRoot(raw)), maximumSink = .092f * toPrefab.m11 });
                        }
                    }
                }
                model.row.meshes = meshPaths.Distinct().ToArray();
                model.points = points.GroupBy(p => new { p.raw, p.shaped }).Select(g => g.First()).ToArray();
                Check(boundsSet && model.points.Length >= 3 && model.points.Length <= 1024, "LOWER_BARK_SAMPLE_COUNT_UNSUPPORTED");
                float baseY = model.points.Min(p => p.raw.y);
                foreach (RootPoint point in model.points) point.rim = point.raw.y <= baseY + .002f;
                model.row.bottomRimSamples = model.points.Count(p => p.rim);
                model.row.lowerBarkSamples = model.points.Length; model.row.modelAvailable = true; model.row.modelReason = "PINNED_ROOT_SHADER_REST_POSE_LOD0";
            }
            catch (Exception error) { model.row.modelReason = error.Message; model.row.modelAvailable = false; }
            return model;
        }

        static int Geometry(float value) { int kind = (int)(value + .25f); return kind > 3 ? kind - 2 : kind; }
        static Vector3 ShapeRoot(Vector3 p)
        {
            if (p.y >= .90f) return p;
            float radius = Mathf.Max(Mathf.Abs(p.x), Mathf.Abs(p.z)); if (radius >= .65f) return p;
            float shaft = Mathf.Clamp01((.65f - radius) * 5.555556f); shaft = shaft * shaft * (3 - 2 * shaft);
            float inverse = 1 / Mathf.Max(radius, .01f), ridge = Mathf.Min(Mathf.Abs(p.x), Mathf.Abs(p.z)) * inverse;
            float taper = Mathf.Clamp01(1 - p.y * 1.111111f), contact = taper * taper;
            float spread = Mathf.Min((.12f + .24f * ridge * ridge) * contact, .078f * inverse) * shaft;
            return new Vector3(p.x * (1 + spread), p.y - .092f * contact * shaft, p.z * (1 + spread));
        }
        static float HeightAt(Vector3 point, Terrain[] terrains, out bool hole)
        {
            foreach (Terrain terrain in terrains)
            {
                Vector3 local = point - terrain.GetPosition(), size = terrain.terrainData.size;
                if (local.x < 0 || local.z < 0 || local.x > size.x || local.z > size.z) continue;
                float u = local.x / size.x, v = local.z / size.z; hole = Hole(terrain.terrainData, u, v);
                return terrain.GetPosition().y + terrain.terrainData.GetInterpolatedHeight(u, v);
            }
            throw new InvalidOperationException("LOWER_BARK_SAMPLE_OUTSIDE_SAVED_TERRAINS");
        }
        static bool Hole(TerrainData data, float u, float v)
        {
            int n = data.holesResolution; Check(n > 0, "TERRAIN_HOLES_RESOLUTION_UNAVAILABLE");
            return data.IsHole(Mathf.Clamp(Mathf.FloorToInt(u * n), 0, n - 1), Mathf.Clamp(Mathf.FloorToInt(v * n), 0, n - 1));
        }
        static Bounds TransformBounds(Bounds bounds, Matrix4x4 matrix)
        {
            Bounds result = new Bounds(matrix.MultiplyPoint3x4(bounds.center), Vector3.zero);
            for (int i = 0; i < 8; i++) result.Encapsulate(matrix.MultiplyPoint3x4(bounds.center + Vector3.Scale(bounds.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1))));
            return result;
        }
        static void RequireCleanScenes() { for (int i = 0; i < SceneManager.sceneCount; i++) Check(!SceneManager.GetSceneAt(i).isDirty, "UNSAVED_SCENE_PRESERVED"); }
        static void Watch(string path, Dictionary<string, string> files) { Check(!string.IsNullOrEmpty(path) && File.Exists(Absolute(path)), "SAVED_SOURCE_MISSING:" + path); if (!files.ContainsKey(path)) files.Add(path, HashFile(path)); }
        static string Absolute(string path) => Path.GetFullPath(Path.Combine(Application.dataPath, "..", path));
        static string HashFile(string path) { using (var sha = SHA256.Create()) using (var stream = File.OpenRead(Absolute(path))) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant(); }
        static string Hash(byte[] bytes) { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        static bool Finite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);
        static bool Finite(Vector3 p) => Finite(p.x) && Finite(p.y) && Finite(p.z);
        static string F(float f) => f.ToString("R", Invariant);
        static string Q(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        static void Check(bool condition, string reason) { if (!condition) throw new InvalidOperationException(reason); }
    }
}
#endif
