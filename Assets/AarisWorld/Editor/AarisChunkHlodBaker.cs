#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    public static class AarisChunkHlodBaker
    {
        private const string MainScene = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        private const string Folder = "Assets/AarisWorld/Surfaces/MobileHlod";
        private const string ParentName = "Aaris Baked District HLOD";
        private const int GameplayCellMeters = 100;
        private const int MacroRegionMeters = 400;

        internal sealed class Source
        {
            public AarisChunkFallbackVisibility member;
            public MeshRenderer renderer;
            public Mesh mesh;
            public Material[] materials;
        }

        [MenuItem("Aaris/World/Bake District Mobile HLOD")]
        public static void Bake()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new InvalidOperationException("HLOD baker requires an idle Editor.");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty)
                    throw new InvalidOperationException("Save open scenes before baking HLOD.");
            Scene scene = EditorSceneManager.OpenScene(MainScene, OpenSceneMode.Single);
            if (GameObject.Find(ParentName) != null || AssetDatabase.IsValidFolder(Folder))
                throw new InvalidOperationException("A district HLOD bake already exists.");

            var sources = new SortedDictionary<string, List<Source>>(StringComparer.Ordinal);
            var members = UnityEngine.Object.FindObjectsByType<AarisChunkFallbackVisibility>(
                FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (AarisChunkFallbackVisibility member in members.OrderBy(m => m.name, StringComparer.Ordinal))
            {
                if (!TryReadSilhouette(member, out Source source)) continue;
                MeshRenderer renderer = source.renderer;
                SerializedObject state = new SerializedObject(member);
                Vector3 p = renderer.bounds.center;
                string path = state.FindProperty("chunkScenePath").stringValue;
                // Spatial grouping and matching renderer state preserve
                // culling granularity and material/shadow semantics.
                string key = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "{0}:{1}:{2}:{3}:{4}:{5}:{6}:{7}:{8}:{9}:{10}",
                    path, Mathf.FloorToInt((p.x + 1000f) / GameplayCellMeters),
                    Mathf.FloorToInt((p.z + 1000f) / GameplayCellMeters), renderer.gameObject.layer,
                    renderer.renderingLayerMask, renderer.shadowCastingMode, renderer.receiveShadows,
                    renderer.lightProbeUsage, renderer.reflectionProbeUsage, renderer.sortingLayerID,
                    renderer.sortingOrder);
                if (!sources.TryGetValue(key, out List<Source> group))
                {
                    group = new List<Source>();
                    sources.Add(key, group);
                }
                group.Add(source);
            }

            int groupCount = 0, inputDraws = 0, outputDraws = 0;
            GameObject parent = null;
            var regions = new Dictionary<Vector2Int, Transform>();
            foreach (List<Source> group in sources.Values)
            {
                if (group.Count < 2) continue;
                int sourceDraws = group.Sum(g => g.materials.Length);
                Material[] materials = group.SelectMany(g => g.materials).Distinct().ToArray();
                if (materials.Length >= sourceDraws) continue;

                Vector3 center = group[0].renderer.bounds.center;
                var macro = new Vector2Int(Mathf.FloorToInt((center.x + 1000f) / MacroRegionMeters),
                    Mathf.FloorToInt((center.z + 1000f) / MacroRegionMeters));
                var position = new Vector3(
                    Mathf.Floor((center.x + 1000f) / GameplayCellMeters) * GameplayCellMeters - 950f,
                    0f, Mathf.Floor((center.z + 1000f) / GameplayCellMeters) * GameplayCellMeters - 950f);
                Mesh proxyMesh = Combine(group, materials, position);
                if (proxyMesh == null) continue;

                if (parent == null)
                {
                    parent = new GameObject(ParentName);
                    AssetDatabase.CreateFolder("Assets/AarisWorld/Surfaces", "MobileHlod");
                }
                if (!regions.TryGetValue(macro, out Transform region))
                {
                    region = new GameObject("Region " + macro.x + " " + macro.y).transform;
                    region.SetParent(parent.transform, false);
                    regions.Add(macro, region);
                }
                string label = "DistrictHlod_" + (groupCount + 1).ToString("D2");
                proxyMesh.name = label;
                AssetDatabase.CreateAsset(proxyMesh, Folder + "/" + label + ".asset");

                var cell = new GameObject(label);
                cell.transform.SetParent(region, false);
                cell.transform.position = position;
                cell.layer = group[0].renderer.gameObject.layer;
                cell.AddComponent<MeshFilter>().sharedMesh = proxyMesh;
                MeshRenderer proxy = cell.AddComponent<MeshRenderer>();
                MeshRenderer template = group[0].renderer;
                proxy.sharedMaterials = materials;
                proxy.renderingLayerMask = template.renderingLayerMask;
                proxy.shadowCastingMode = template.shadowCastingMode;
                proxy.receiveShadows = template.receiveShadows;
                proxy.lightProbeUsage = template.lightProbeUsage;
                proxy.reflectionProbeUsage = template.reflectionProbeUsage;
                proxy.sortingLayerID = template.sortingLayerID;
                proxy.sortingOrder = template.sortingOrder;
                proxy.enabled = false; // Runtime only, so Editor views can edit the original proxies.
                SerializedObject setup = new SerializedObject(cell.AddComponent<AarisChunkHlodGroup>());
                setup.FindProperty("proxy").objectReferenceValue = proxy;
                SerializedProperty slots = setup.FindProperty("members");
                slots.arraySize = group.Count;
                for (int i = 0; i < group.Count; i++)
                    slots.GetArrayElementAtIndex(i).objectReferenceValue = group[i].member;
                setup.ApplyModifiedPropertiesWithoutUndo();
                groupCount++;
                inputDraws += sourceDraws;
                outputDraws += materials.Length;
            }

            if (groupCount == 0) throw new InvalidOperationException("No eligible HLOD groups.");
            AssetDatabase.SaveAssets();
            if (!EditorSceneManager.SaveScene(scene)) throw new InvalidOperationException("HLOD scene save failed.");
            Debug.Log($"AARIS_HLOD_BAKED groups={groupCount} regions={regions.Count} " +
                $"source_material_slots={inputDraws} proxy_material_slots={outputDraws}");
        }

        [MenuItem("Aaris/World/Refresh Saved District HLOD Meshes")]
        public static void RefreshSavedMeshes()
        {
            Scene main = SceneManager.GetSceneByPath(MainScene);
            if (!main.IsValid() || !main.isLoaded || main.isDirty ||
                EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new InvalidOperationException("Open the saved main scene in idle Edit Mode.");

            var changes = new List<(Mesh saved, Mesh updated)>();
            try
            {
                var groups = main.GetRootGameObjects().SelectMany(root =>
                    root.GetComponentsInChildren<AarisChunkHlodGroup>(true)).ToArray();
                if (groups.Length == 0) throw new InvalidOperationException("Saved district HLOD groups are missing.");
                foreach (AarisChunkHlodGroup group in groups)
                {
                    var data = new SerializedObject(group);
                    var proxy = data.FindProperty("proxy").objectReferenceValue as MeshRenderer;
                    var members = data.FindProperty("members");
                    if (proxy == null || proxy.transform.rotation != Quaternion.identity ||
                        proxy.transform.lossyScale != Vector3.one ||
                        !proxy.TryGetComponent<MeshFilter>(out var filter) || filter.sharedMesh == null ||
                        !AssetDatabase.GetAssetPath(filter.sharedMesh).StartsWith(Folder + "/", StringComparison.Ordinal) ||
                        members.arraySize < 2)
                        throw new InvalidOperationException("Invalid saved HLOD layout for " + group.name);

                    var sources = new List<Source>(members.arraySize);
                    for (int i = 0; i < members.arraySize; i++)
                    {
                        var member = members.GetArrayElementAtIndex(i).objectReferenceValue as AarisChunkFallbackVisibility;
                        if (!TryReadSilhouette(member, out Source source))
                            throw new InvalidOperationException("Invalid saved HLOD member for " + group.name);
                        sources.Add(source);
                    }
                    Material[] materials = proxy.sharedMaterials;
                    Mesh saved = filter.sharedMesh;
                    var usedMaterials = sources.SelectMany(source => source.materials).ToHashSet();
                    if (materials.Length != saved.subMeshCount || !usedMaterials.SetEquals(materials))
                        throw new InvalidOperationException("Saved HLOD material layout changed for " + group.name);

                    Mesh updated = Combine(sources, materials, proxy.transform.position);
                    if (updated == null) throw new InvalidOperationException("Rebuild failed for " + group.name);
                    // A source can carry unused per-submesh vertex padding. Remove only
                    // unreferenced bytes before the existing strict budget checks; every
                    // submitted attribute, material slot and triangle remains identical.
                    if (updated.vertexCount > saved.vertexCount)
                    {
                        Mesh compact = null;
                        try { compact = AarisArchitectureHlodRefresh.CompactUnused(updated); }
                        finally { UnityEngine.Object.DestroyImmediate(updated); }
                        updated = compact;
                    }
                    changes.Add((saved, updated));
                    if (updated.subMeshCount != saved.subMeshCount || updated.vertexCount > saved.vertexCount ||
                        (updated.bounds.center - saved.bounds.center).sqrMagnitude > .0016f ||
                        (updated.bounds.size - saved.bounds.size).sqrMagnitude > .0064f)
                        throw new InvalidOperationException("Saved HLOD budget or bounds changed for " + group.name);
                    for (int i = 0; i < saved.subMeshCount; i++)
                        if (updated.GetIndexCount(i) > saved.GetIndexCount(i))
                            throw new InvalidOperationException("Saved HLOD triangle budget grew for " + group.name);
                }

                foreach (var change in changes)
                {
                    change.updated.name = change.saved.name;
                    EditorUtility.CopySerialized(change.updated, change.saved);
                    EditorUtility.SetDirty(change.saved);
                    AssetDatabase.SaveAssetIfDirty(change.saved);
                }
                Debug.Log($"Aaris refreshed {changes.Count} district HLOD mesh assets.");
            }
            finally
            {
                foreach (var change in changes) UnityEngine.Object.DestroyImmediate(change.updated);
            }
        }

        internal static bool TryReadSilhouette(AarisChunkFallbackVisibility member, out Source source)
        {
            source = null;
            if (member == null) return false;
            SerializedProperty silhouettes = new SerializedObject(member).FindProperty("silhouetteRenderers");
            if (silhouettes.arraySize != 1 ||
                !(silhouettes.GetArrayElementAtIndex(0).objectReferenceValue is MeshRenderer renderer) ||
                !renderer.TryGetComponent<MeshFilter>(out MeshFilter filter) || filter.sharedMesh == null ||
                (renderer.lightmapIndex < 0xFFFE && renderer.lightmapIndex >= 0) ||
                renderer.transform.localToWorldMatrix.determinant <= 0f)
                return false;

            Mesh mesh = filter.sharedMesh;
            Material[] materials = renderer.sharedMaterials;
            if (materials.Length != mesh.subMeshCount || materials.Length == 0 ||
                materials.Any(m => m == null || m.renderQueue > (int)RenderQueue.GeometryLast))
                return false;

            source = new Source { member = member, renderer = renderer, mesh = mesh, materials = materials };
            return true;
        }

        internal static Mesh Combine(List<Source> sources, Material[] materials, Vector3 origin)
        {
            var segments = new Mesh[materials.Length];
            Matrix4x4 toLocal = Matrix4x4.Translate(-origin);
            try
            {
                var finalParts = new CombineInstance[materials.Length];
                for (int i = 0; i < materials.Length; i++)
                {
                    var pieces = new List<CombineInstance>();
                    foreach (Source source in sources)
                        for (int j = 0; j < source.materials.Length; j++)
                            if (source.materials[j] == materials[i])
                                pieces.Add(new CombineInstance { mesh = source.mesh, subMeshIndex = j,
                                    transform = toLocal * source.renderer.localToWorldMatrix });
                    var segment = new Mesh { indexFormat = IndexFormat.UInt32 };
                    segments[i] = segment;
                    segment.CombineMeshes(pieces.ToArray(), true, true);
                    if (segment.vertexCount == 0) return null;
                    finalParts[i] = new CombineInstance { mesh = segment };
                }

                var combined = new Mesh { indexFormat = IndexFormat.UInt32 };
                combined.CombineMeshes(finalParts, false, false);
                combined.RecalculateBounds();
                if (combined.vertexCount > 0) return combined;
                UnityEngine.Object.DestroyImmediate(combined);
                return null;
            }
            finally
            {
                foreach (Mesh segment in segments)
                    if (segment != null) UnityEngine.Object.DestroyImmediate(segment);
            }
        }
    }
}
#endif
