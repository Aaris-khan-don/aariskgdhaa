#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    /// <summary>Read-only comparison of saved district proxies with their current source silhouettes.</summary>
    public static class AarisArchitectureHlodAudit
    {
        const string MainScene = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string Output = "/tmp/aaris-world-upgrade/hlod-audit.json";

        [Serializable] public sealed class Group
        {
            public string name, proxyMesh, proxyDependencyHash;
            public string[] members, memberMeshes, proxyMaterials, currentMaterials;
            public int proxyVertices, currentVertices, proxyDraws, currentDraws;
            public long proxyTriangles, currentTriangles;
            public bool materialSetMatches, geometryMatches, boundsMatch, indexedRenderMatches;
            public Vector3 proxyCenter, currentCenter, proxySize, currentSize;
            public string difference;
            public IndexedComparison indexed;
        }
        [Serializable] public sealed class IndexedComparison
        {
            public bool topologyMatches = true, positionsMatch = true, normalsMatch = true, tangentsMatch = true, uvsMatch = true;
            public bool colorLayoutMatches = true, colorsMatch = true, colorsMatchWithinOneByte = true;
            public string savedColorFormat, rebuiltColorFormat;
            public int savedUnreferencedVertices, rebuiltUnreferencedVertices;
            public long corners, changedColorCorners, changedColorCornersAboveOneByte;
            public float maximumColorDifference, maximumRgbDifference, maximumAlphaDifference, meanColorDifference;
            public float maximumPositionDifference, maximumNormalDifference, maximumTangentDifference, maximumUvDifference;
            public string largestColorMaterial;
            public Vector3 largestColorPosition;
            public Color savedLargestColor, rebuiltLargestColor;
        }
        [Serializable] public sealed class Report
        {
            public string status, reason, observedUtc, scene;
            public string evidenceScope = "Indexed render-attribute identity and raw mesh-layout diagnostics. matchingGroups/geometryMismatchGroups retain raw comparisons; indexedMatchingGroups requires indexed attributes, materials and bounds. No assets or scenes changed, no FPS claim.";
            public int groups, matchingGroups, materialMismatchGroups, geometryMismatchGroups, boundsMismatchGroups;
            public int indexedMatchingGroups, indexedMismatchGroups, rawLayoutOnlyMismatchGroups;
            public long proxyTriangles, currentTriangles;
            public int proxyDraws, currentDraws, proxyVertices, currentVertices;
            public Group[] items;
        }
        sealed class Source
        {
            internal string name;
            internal Mesh mesh;
            internal MeshRenderer renderer;
            internal Material[] materials;
        }

        [MenuItem("Aaris/World Art/Audit saved HLOD source identity")]
        public static void Run()
        {
            var report = new Report { status = "failed", observedUtc = DateTime.UtcNow.ToString("O"), scene = MainScene };
            try
            {
                Scene main = SceneManager.GetSceneByPath(MainScene);
                if (!main.IsValid() || !main.isLoaded || main.isDirty ||
                    EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                    throw new InvalidOperationException("Open the saved main scene in idle Edit Mode.");
                var groups = main.GetRootGameObjects().SelectMany(root =>
                    root.GetComponentsInChildren<AarisChunkHlodGroup>(true))
                    .OrderBy(group => group.name, StringComparer.Ordinal).ToArray();
                if (groups.Length == 0) throw new InvalidOperationException("No saved district HLOD groups found.");
                var rows = new List<Group>();
                foreach (var group in groups) rows.Add(Inspect(group));
                report.items = rows.ToArray(); report.groups = rows.Count;
                report.matchingGroups = rows.Count(row => row.materialSetMatches && row.geometryMatches && row.boundsMatch);
                report.materialMismatchGroups = rows.Count(row => !row.materialSetMatches);
                report.geometryMismatchGroups = rows.Count(row => !row.geometryMatches);
                report.boundsMismatchGroups = rows.Count(row => !row.boundsMatch);
                report.indexedMatchingGroups = rows.Count(row => row.indexedRenderMatches);
                report.indexedMismatchGroups = rows.Count(row => !row.indexedRenderMatches);
                report.rawLayoutOnlyMismatchGroups = rows.Count(row => row.indexedRenderMatches && !row.geometryMatches);
                report.proxyTriangles = rows.Sum(row => row.proxyTriangles);
                report.currentTriangles = rows.Sum(row => row.currentTriangles);
                report.proxyDraws = rows.Sum(row => row.proxyDraws);
                report.currentDraws = rows.Sum(row => row.currentDraws);
                report.proxyVertices = rows.Sum(row => row.proxyVertices);
                report.currentVertices = rows.Sum(row => row.currentVertices);
                report.status = "audited";
                report.reason = report.matchingGroups == report.groups ? "CURRENT_SOURCES_MATCH_SAVED_PROXIES" :
                    report.indexedMatchingGroups == report.groups ? "CURRENT_INDEXED_RENDER_ATTRIBUTES_MATCH_RAW_LAYOUT_DIFFERS" : "SAVED_PROXY_SOURCE_MISMATCH";
                Debug.Log("AARIS_HLOD_SOURCE_AUDIT " + report.reason + " groups=" + report.groups +
                    " raw_current=" + report.matchingGroups + " indexed_current=" + report.indexedMatchingGroups + " triangles=" + report.proxyTriangles + "->" + report.currentTriangles +
                    " material_slots=" + report.proxyDraws + "->" + report.currentDraws);
            }
            catch (Exception error)
            {
                report.reason = error.GetType().Name + ": " + error.Message;
                Debug.LogError("AARIS_HLOD_SOURCE_AUDIT_FAILED " + report.reason);
                throw;
            }
            finally
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Output));
                File.WriteAllText(Output, JsonUtility.ToJson(report, true));
            }
        }

        static Group Inspect(AarisChunkHlodGroup group)
        {
            var serialized = new SerializedObject(group);
            var proxy = serialized.FindProperty("proxy").objectReferenceValue as MeshRenderer;
            var members = serialized.FindProperty("members");
            if (proxy == null || !proxy.TryGetComponent<MeshFilter>(out var filter) || filter.sharedMesh == null ||
                proxy.transform.rotation != Quaternion.identity || proxy.transform.lossyScale != Vector3.one || members.arraySize < 2)
                throw new InvalidOperationException("Invalid proxy layout: " + group.name);
            var sources = new List<Source>(members.arraySize);
            for (int i = 0; i < members.arraySize; i++)
            {
                var member = members.GetArrayElementAtIndex(i).objectReferenceValue as AarisChunkFallbackVisibility;
                if (member == null) throw new InvalidOperationException("Missing HLOD member: " + group.name);
                var state = new SerializedObject(member);
                var silhouettes = state.FindProperty("silhouetteRenderers");
                var renderer = silhouettes.arraySize == 1 ? silhouettes.GetArrayElementAtIndex(0).objectReferenceValue as MeshRenderer : null;
                if (renderer == null || !renderer.TryGetComponent<MeshFilter>(out var sourceFilter) || sourceFilter.sharedMesh == null ||
                    (renderer.lightmapIndex < 0xFFFE && renderer.lightmapIndex >= 0) ||
                    renderer.transform.localToWorldMatrix.determinant <= 0f)
                    throw new InvalidOperationException("Invalid silhouette: " + member.name);
                Material[] materials = renderer.sharedMaterials;
                if (materials.Length == 0 || materials.Length != sourceFilter.sharedMesh.subMeshCount ||
                    materials.Any(material => material == null || material.renderQueue > (int)RenderQueue.GeometryLast))
                    throw new InvalidOperationException("Invalid source materials: " + member.name);
                sources.Add(new Source { name = state.FindProperty("stagedVisualName").stringValue,
                    renderer = renderer, mesh = sourceFilter.sharedMesh, materials = materials });
            }
            Mesh saved = filter.sharedMesh;
            Material[] assigned = proxy.sharedMaterials;
            var used = sources.SelectMany(source => source.materials).Distinct().ToArray();
            bool sameMaterials = assigned.Length == saved.subMeshCount &&
                assigned.Length == used.Length && new HashSet<Material>(assigned).SetEquals(used);
            // Retain existing submesh order for an exact comparison whenever it is compatible.
            Material[] current = sameMaterials ? assigned : used;
            Mesh rebuilt = Combine(sources, current, proxy.transform.position);
            try
            {
                string path = AssetDatabase.GetAssetPath(saved);
                var row = new Group {
                    name = group.name, proxyMesh = path, proxyDependencyHash = AssetDatabase.GetAssetDependencyHash(path).ToString(),
                    members = sources.Select(source => source.name).ToArray(),
                    memberMeshes = sources.Select(source => AssetDatabase.GetAssetPath(source.mesh)).ToArray(),
                    proxyMaterials = assigned.Select(material => material == null ? "null" : AssetDatabase.GetAssetPath(material)).ToArray(),
                    currentMaterials = current.Select(material => AssetDatabase.GetAssetPath(material)).ToArray(),
                    proxyVertices = saved.vertexCount, currentVertices = rebuilt.vertexCount,
                    proxyDraws = assigned.Length, currentDraws = current.Length,
                    proxyTriangles = Triangles(saved), currentTriangles = Triangles(rebuilt),
                    materialSetMatches = sameMaterials,
                    proxyCenter = saved.bounds.center, currentCenter = rebuilt.bounds.center,
                    proxySize = saved.bounds.size, currentSize = rebuilt.bounds.size,
                    boundsMatch = (saved.bounds.center - rebuilt.bounds.center).sqrMagnitude <= .000001f &&
                        (saved.bounds.size - rebuilt.bounds.size).sqrMagnitude <= .000001f
                };
                row.geometryMatches = Equivalent(saved, rebuilt, out row.difference);
                row.indexed = CompareIndexed(saved, rebuilt, assigned);
                row.indexedRenderMatches = row.materialSetMatches && row.boundsMatch && row.indexed.topologyMatches &&
                    row.indexed.positionsMatch && row.indexed.normalsMatch && row.indexed.tangentsMatch && row.indexed.uvsMatch &&
                    row.indexed.colorLayoutMatches && row.indexed.colorsMatch;
                return row;
            }
            finally { UnityEngine.Object.DestroyImmediate(rebuilt); }
        }

        static long Triangles(Mesh mesh)
        {
            long count = 0;
            for (int i = 0; i < mesh.subMeshCount; i++) count += (long)mesh.GetIndexCount(i) / 3;
            return count;
        }
        static Mesh Combine(List<Source> sources, Material[] materials, Vector3 origin)
        {
            var segments = new Mesh[materials.Length];
            try
            {
                var final = new CombineInstance[materials.Length];
                for (int i = 0; i < materials.Length; i++)
                {
                    var parts = new List<CombineInstance>();
                    foreach (Source source in sources)
                        for (int j = 0; j < source.materials.Length; j++)
                            if (source.materials[j] == materials[i]) parts.Add(new CombineInstance {
                                mesh = source.mesh, subMeshIndex = j,
                                transform = Matrix4x4.Translate(-origin) * source.renderer.localToWorldMatrix });
                    var segment = new Mesh { indexFormat = IndexFormat.UInt32 };
                    segments[i] = segment;
                    segment.CombineMeshes(parts.ToArray(), true, true);
                    final[i] = new CombineInstance { mesh = segment };
                }
                var combined = new Mesh { indexFormat = IndexFormat.UInt32 };
                combined.CombineMeshes(final, false, false);
                combined.RecalculateBounds();
                return combined;
            }
            finally
            {
                foreach (Mesh segment in segments) if (segment != null) UnityEngine.Object.DestroyImmediate(segment);
            }
        }
        // Rendering reads indexed corners. A changed vertex layout, or unused duplicated
        // vertices copied by CombineMeshes, does not by itself establish a visual difference.
        static IndexedComparison CompareIndexed(Mesh saved, Mesh rebuilt, Material[] materials)
        {
            var result = new IndexedComparison();
            var ap = saved.vertices; var bp = rebuilt.vertices;
            var an = saved.normals; var bn = rebuilt.normals;
            var at = saved.tangents; var bt = rebuilt.tangents;
            var ac = saved.colors; var bc = rebuilt.colors;
            result.savedColorFormat = saved.HasVertexAttribute(VertexAttribute.Color) ?
                saved.GetVertexAttributeFormat(VertexAttribute.Color).ToString() + "x" + saved.GetVertexAttributeDimension(VertexAttribute.Color) : "absent";
            result.rebuiltColorFormat = rebuilt.HasVertexAttribute(VertexAttribute.Color) ?
                rebuilt.GetVertexAttributeFormat(VertexAttribute.Color).ToString() + "x" + rebuilt.GetVertexAttributeDimension(VertexAttribute.Color) : "absent";
            var au = new List<Vector4>[8]; var bu = new List<Vector4>[8];
            for (int channel = 0; channel < 8; channel++)
            {
                au[channel] = new List<Vector4>(); bu[channel] = new List<Vector4>();
                saved.GetUVs(channel, au[channel]); rebuilt.GetUVs(channel, bu[channel]);
            }
            var usedA = new HashSet<int>(); var usedB = new HashSet<int>();
            result.topologyMatches = saved.subMeshCount == rebuilt.subMeshCount;
            result.normalsMatch = (an.Length == 0) == (bn.Length == 0);
            result.tangentsMatch = (at.Length == 0) == (bt.Length == 0);
            result.colorLayoutMatches = (ac.Length == 0) == (bc.Length == 0);
            result.colorsMatch = result.colorsMatchWithinOneByte = result.colorLayoutMatches;
            double colorDifferenceSum = 0;
            for (int submesh = 0; submesh < Math.Min(saved.subMeshCount, rebuilt.subMeshCount); submesh++)
            {
                int[] ai = saved.GetIndices(submesh), bi = rebuilt.GetIndices(submesh);
                foreach (int index in ai) usedA.Add(index);
                foreach (int index in bi) usedB.Add(index);
                if (ai.Length != bi.Length || saved.GetTopology(submesh) != rebuilt.GetTopology(submesh))
                { result.topologyMatches = false; continue; }
                for (int corner = 0; corner < ai.Length; corner++)
                {
                    int a = ai[corner], b = bi[corner]; result.corners++;
                    float delta = Vector3.Distance(ap[a], bp[b]);
                    result.maximumPositionDifference = Mathf.Max(result.maximumPositionDifference, delta);
                    result.positionsMatch &= delta <= .0001f;
                    if (an.Length != 0 && bn.Length != 0)
                    {
                        delta = Vector3.Distance(an[a], bn[b]);
                        result.maximumNormalDifference = Mathf.Max(result.maximumNormalDifference, delta);
                        result.normalsMatch &= delta <= .0001f;
                    }
                    if (at.Length != 0 && bt.Length != 0)
                    {
                        delta = Vector4.Distance(at[a], bt[b]);
                        result.maximumTangentDifference = Mathf.Max(result.maximumTangentDifference, delta);
                        result.tangentsMatch &= delta <= .0001f;
                    }
                    if (ac.Length != 0 && bc.Length != 0)
                    {
                        Color change = ac[a] - bc[b];
                        float rgb = Mathf.Max(Mathf.Abs(change.r), Mathf.Abs(change.g), Mathf.Abs(change.b));
                        float alpha = Mathf.Abs(change.a); delta = Mathf.Max(rgb, alpha);
                        result.maximumRgbDifference = Mathf.Max(result.maximumRgbDifference, rgb);
                        result.maximumAlphaDifference = Mathf.Max(result.maximumAlphaDifference, alpha);
                        colorDifferenceSum += delta;
                        if (delta > .0001f) { result.colorsMatch = false; result.changedColorCorners++; }
                        if (delta > 1.01f / 255f) { result.colorsMatchWithinOneByte = false; result.changedColorCornersAboveOneByte++; }
                        if (delta > result.maximumColorDifference)
                        {
                            result.maximumColorDifference = delta;
                            result.savedLargestColor = ac[a]; result.rebuiltLargestColor = bc[b];
                            result.largestColorPosition = ap[a];
                            result.largestColorMaterial = submesh < materials.Length ? AssetDatabase.GetAssetPath(materials[submesh]) : "unknown";
                        }
                    }
                    for (int channel = 0; channel < 8; channel++)
                    {
                        result.uvsMatch &= (au[channel].Count == 0) == (bu[channel].Count == 0);
                        if (au[channel].Count == 0 || bu[channel].Count == 0) continue;
                        delta = Vector4.Distance(au[channel][a], bu[channel][b]);
                        result.maximumUvDifference = Mathf.Max(result.maximumUvDifference, delta);
                        result.uvsMatch &= delta <= .0001f;
                    }
                }
            }
            result.savedUnreferencedVertices = saved.vertexCount - usedA.Count;
            result.rebuiltUnreferencedVertices = rebuilt.vertexCount - usedB.Count;
            result.meanColorDifference = result.corners > 0 ? (float)(colorDifferenceSum / result.corners) : 0;
            return result;
        }
        static bool Equivalent(Mesh a, Mesh b, out string difference)
        {
            difference = "";
            if (a.vertexCount != b.vertexCount) { difference = "vertex_count"; return false; }
            if (a.subMeshCount != b.subMeshCount) { difference = "submesh_count"; return false; }
            for (int i = 0; i < a.subMeshCount; i++)
                if (!a.GetIndices(i).SequenceEqual(b.GetIndices(i))) { difference = "indices_" + i; return false; }
            var av = a.vertices; var bv = b.vertices;
            var an = a.normals; var bn = b.normals;
            var at = a.tangents; var bt = b.tangents;
            var ac = a.colors; var bc = b.colors;
            if (an.Length != bn.Length || at.Length != bt.Length || ac.Length != bc.Length)
            { difference = "vertex_channel_layout"; return false; }
            for (int i = 0; i < av.Length; i++)
                if ((av[i] - bv[i]).sqrMagnitude > .00000001f) { difference = "position"; return false; }
            for (int i = 0; i < an.Length; i++)
                if ((an[i] - bn[i]).sqrMagnitude > .00000001f) { difference = "normal"; return false; }
            for (int i = 0; i < at.Length; i++)
                if ((at[i] - bt[i]).sqrMagnitude > .00000001f) { difference = "tangent"; return false; }
            for (int i = 0; i < ac.Length; i++)
            {
                Color delta = ac[i] - bc[i];
                if (Mathf.Abs(delta.r) + Mathf.Abs(delta.g) + Mathf.Abs(delta.b) + Mathf.Abs(delta.a) > .0001f)
                { difference = "vertex_color"; return false; }
            }
            var au = new List<Vector4>(); var bu = new List<Vector4>();
            for (int channel = 0; channel < 8; channel++)
            {
                a.GetUVs(channel, au); b.GetUVs(channel, bu);
                if (au.Count != bu.Count) { difference = "uv_layout_" + channel; return false; }
                for (int i = 0; i < au.Count; i++)
                    if ((au[i] - bu[i]).sqrMagnitude > .00000001f) { difference = "uv_" + channel; return false; }
            }
            return true;
        }
    }
}
#endif
