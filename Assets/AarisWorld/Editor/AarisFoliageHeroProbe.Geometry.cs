#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Unity.Collections;
using UnityEditor;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;
using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview.Editor
{
    public static partial class AarisFoliageHeroProbe
    {
        [Serializable]
        sealed class LeafGeometryReport
        {
            public string status = "incomplete", utc, unity, urp, error;
            public string scope = "Current imported prefab mesh buffers; unique vertices per material submesh. Curl magnitudes are local rest-pose values, before LOD morph and wind; not a rendered displacement measurement.";
            public string decode = "encoded=(int)(TEXCOORD3.w+0.25); type=encoded>3?encoded-2:encoded; fixed leaf is type 2; billboard variant skips curl.";
            public LeafGeometrySection[] sections;
        }

        [Serializable]
        sealed class LeafGeometrySection
        {
            public string prefab, renderer, mesh, material, shader, geometrySkippedReason;
            public int lod, submesh, indices, uniqueVertices;
            public bool billboard;
            public int branch, frond, fixedLeaf, facingLeaf, unknown, alternateLeaf;
            public string[] rawGeometryValues;
            public int nonzeroCurl, clampedCurl;
            public float meanAbsCurlLocal, maxAbsCurlLocal;
        }

        /// <summary>Reads geometry flags without rendering or changing mesh readability/import settings.</summary>
        public static void AuditLeafGeometry()
        {
            const string directory = "/tmp/aaris-foliage-geometry";
            var report = new LeafGeometryReport { utc = DateTime.UtcNow.ToString("O"), unity = Application.unityVersion };
            var rows = new List<LeafGeometrySection>();
            Directory.CreateDirectory(directory);
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                    throw new InvalidOperationException("EDITOR_BUSY");
                const string packageAsset = "Packages/com.unity.render-pipelines.universal/Shaders/Nature/SpeedTree8Input.hlsl";
                PackageInfo package = PackageInfo.FindForAssetPath(packageAsset);
                if (package == null) throw new InvalidOperationException("URP_PACKAGE_MISSING");
                report.urp = package.version;
                string input = File.ReadAllText(Path.Combine(package.resolvedPath, "Shaders/Nature/SpeedTree8Input.hlsl"));
                string[] kinds = { "BRANCH", "FROND", "LEAF", "FACINGLEAF" };
                for (int i = 0; i < kinds.Length; i++)
                    if (!Regex.IsMatch(input, @"(?m)^\s*#define\s+GEOM_TYPE_" + kinds[i] + @"\s+" + i + @"\s*$"))
                        throw new InvalidOperationException("GEOMETRY_CONSTANT_CHANGED " + kinds[i]);

                foreach (string path in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/TerrainDemoScene_URP/Prefabs/Trees" })
                    .Select(AssetDatabase.GUIDToAssetPath).Where(p => p.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(p => p, StringComparer.Ordinal))
                {
                    GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                    LODGroup group = prefab.GetComponentInChildren<LODGroup>(true);
                    if (group == null) throw new InvalidOperationException("LOD_GROUP_MISSING " + path);
                    LOD[] lods = group.GetLODs();
                    for (int lod = 0; lod < lods.Length; lod++)
                    foreach (Renderer renderer in lods[lod].renderers)
                    {
                        MeshFilter filter = renderer.GetComponent<MeshFilter>();
                        Mesh mesh = filter == null ? null : filter.sharedMesh;
                        if (mesh == null) throw new InvalidOperationException("MESH_MISSING " + path);
                        Material[] materials = renderer.sharedMaterials;
                        if (materials.Length != mesh.subMeshCount) throw new InvalidOperationException("SUBMESH_MATERIAL_MISMATCH " + path);
                        using (Mesh.MeshDataArray data = MeshUtility.AcquireReadOnlyMeshData(mesh))
                        {
                            Mesh.MeshData source = data[0];
                            bool hasGeometry = mesh.HasVertexAttribute(VertexAttribute.TexCoord3) && mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord3) == 4;
                            using (var uv1 = new NativeArray<Vector4>(mesh.vertexCount, Allocator.Temp))
                            using (var uv2 = new NativeArray<Vector4>(mesh.vertexCount, Allocator.Temp))
                            using (var uv3 = new NativeArray<Vector4>(mesh.vertexCount, Allocator.Temp))
                            using (var points = new NativeArray<Vector3>(mesh.vertexCount, Allocator.Temp))
                            {
                                if (hasGeometry && materials.Any(m => m != null && !m.IsKeywordEnabled("EFFECT_BILLBOARD")))
                                {
                                    if (mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord1) != 4 || mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord2) != 4)
                                        throw new InvalidOperationException("ANCHOR_CHANNEL_MISSING " + path);
                                    source.GetUVs(1, uv1); source.GetUVs(2, uv2); source.GetUVs(3, uv3); source.GetVertices(points);
                                }
                                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                                {
                                    Material mat = materials[sub];
                                    if (mat == null || mat.shader == null || mat.shader.name != NativeSpeedTreeShader)
                                        throw new InvalidOperationException("TREE_SHADER_MISMATCH " + path);
                                    var row = new LeafGeometrySection { prefab = path, renderer = renderer.name,
                                        mesh = AssetDatabase.GetAssetPath(mesh) + ":" + mesh.name, material = AssetDatabase.GetAssetPath(mat),
                                        shader = mat.shader.name, lod = lod, submesh = sub, billboard = mat.IsKeywordEnabled("EFFECT_BILLBOARD"),
                                        indices = (int)source.GetSubMesh(sub).indexCount };
                                    rows.Add(row);
                                    if (row.billboard)
                                    {
                                        row.geometrySkippedReason = "EFFECT_BILLBOARD excludes 3D leaf curl; geometry counters are not measured for this section.";
                                        row.rawGeometryValues = Array.Empty<string>(); continue;
                                    }
                                    if (!hasGeometry) throw new InvalidOperationException("GEOMETRY_CHANNEL_MISSING " + path);
                                    var unique = new HashSet<int>();
                                    using (var indices = new NativeArray<int>(row.indices, Allocator.Temp))
                                    { source.GetIndices(indices, sub, true); foreach (int index in indices) unique.Add(index); }
                                    var rawValues = new SortedDictionary<float, int>();
                                    double totalAbs = 0;
                                    foreach (int vertex in unique)
                                    {
                                        float raw = uv3[vertex].w;
                                        if (float.IsNaN(raw) || float.IsInfinity(raw)) throw new InvalidOperationException("NONFINITE_GEOMETRY_FLAG");
                                        rawValues[raw] = rawValues.TryGetValue(raw, out int seen) ? seen + 1 : 1;
                                        int kind = (int)(raw + .25f);
                                        bool alternate = kind > 3;
                                        if (alternate) { kind -= 2; row.alternateLeaf++; }
                                        if (kind == 0) row.branch++;
                                        else if (kind == 1) row.frond++;
                                        else if (kind == 3) row.facingLeaf++;
                                        else if (kind != 2) row.unknown++;
                                        else
                                        {
                                            row.fixedLeaf++;
                                            Vector3 anchor = new Vector3(uv1[vertex].z, uv1[vertex].w, uv2[vertex].w);
                                            Vector2 q = new Vector2(points[vertex].x - anchor.x, points[vertex].z - anchor.z);
                                            float seed = Vector3.Dot(anchor, new Vector3(.17f, .29f, .41f));
                                            float phase = seed - Mathf.Floor(seed);
                                            Vector2 tilt = new Vector2((phase - .5f) * .32f, alternate ? -.12f : .12f);
                                            float loft = Vector2.Dot(q, tilt) - (.085f + .065f * phase) * q.sqrMagnitude;
                                            if (float.IsNaN(loft) || float.IsInfinity(loft)) throw new InvalidOperationException("NONFINITE_CURL_INPUT");
                                            float amount = Mathf.Abs(Mathf.Clamp(loft, -.20f, .20f));
                                            if (amount > .000001f) row.nonzeroCurl++;
                                            if (Mathf.Abs(loft) > .20f) row.clampedCurl++;
                                            totalAbs += amount; row.maxAbsCurlLocal = Mathf.Max(row.maxAbsCurlLocal, amount);
                                        }
                                    }
                                    row.uniqueVertices = unique.Count;
                                    row.meanAbsCurlLocal = row.fixedLeaf > 0 ? (float)(totalAbs / row.fixedLeaf) : 0f;
                                    row.rawGeometryValues = rawValues.Select(p => p.Key.ToString("R", CultureInfo.InvariantCulture) + ":" + p.Value).ToArray();
                                    Debug.Log("AARIS_LEAF_GEOMETRY " + prefab.name + "/LOD" + lod + "/" + mat.name +
                                        " fixed=" + row.fixedLeaf + " frond=" + row.frond + " facing=" + row.facingLeaf +
                                        " nonzeroCurl=" + row.nonzeroCurl + " meanAbsLocal=" + row.meanAbsCurlLocal.ToString("R", CultureInfo.InvariantCulture));
                                }
                            }
                        }
                    }
                }
                if (rows.Count == 0) throw new InvalidOperationException("NO_GEOMETRY_SECTIONS");
                report.status = "passed";
                Debug.Log("AARIS_LEAF_GEOMETRY_AUDIT_COMPLETE sections=" + rows.Count);
            }
            catch (Exception error) { report.status = "failed"; report.error = error.ToString(); throw; }
            finally { report.sections = rows.ToArray(); File.WriteAllText(Path.Combine(directory, "leaf-geometry.json"), JsonUtility.ToJson(report, true)); }
        }
    }
}
#endif
