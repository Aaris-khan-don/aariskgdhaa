#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    public static class AarisArchitectureExpansionBaker
    {
        const string Root = AarisArchitectureMaterials.Root;
        const string CatalogPath = "Assets/Resources/AarisExpansion/AarisExpansionCatalog.asset";
        const string MainScene = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string ForestCabinStyle = "forest_cabin";
        [Serializable] sealed class Plan { public Site[] sites; }
        [Serializable] sealed class Site
        {
            public string name, prefabKey, style;
            public float width, depth, x, z, yaw;
        }
        [Serializable] sealed class Receipt
        {
            public string status, revision, createdUtc, codeFingerprint;
            public int houses, singleStorey, twoStorey;
            public string[] sites;
        }

        [MenuItem("Aaris/World Art/Bake open expansion houses")]
        public static void Bake() => BakeSites(false);

        [MenuItem("Aaris/World Art/Bake forest cabins")]
        public static void BakeForestShelters() => BakeSites(true);

        static void BakeSites(bool forestOnly)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Stop Play Mode first.");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Preserve unsaved scene changes before expansion authoring.");
            var catalog = AssetDatabase.LoadAssetAtPath<AarisExpansionCatalog>(CatalogPath);
            if (catalog == null) throw new InvalidOperationException("Existing expansion catalog missing.");
            var plan = JsonUtility.FromJson<Plan>(File.ReadAllText("Assets/Resources/AarisExpansion/WorldExpansionPlan.json"));
            Site[] residential = plan.sites.Where(s => s.prefabKey != "watchtower").ToArray();
            var original = residential.Where(s => s.style != ForestCabinStyle).ToArray();
            var forest = residential.Where(s => s.style == ForestCabinStyle).ToArray();
            if (original.Length != 16 || forest.Length != 2 ||
                residential.Select(s => s.name).Distinct(StringComparer.Ordinal).Count() != residential.Length)
                throw new InvalidOperationException("Expected sixteen existing residences and two distinct forest cabins.");
            if (forestOnly && original.Any(s => catalog.ResolveArchitectureSite(s.name)?.prefab == null))
                throw new InvalidOperationException("All existing residences must remain in the expansion catalog.");
            Site[] sites = forestOnly ? forest : residential;
            string codeFingerprint = CodeFingerprint();
            string stamp = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ");
            string backup = "/tmp/aaris-world-upgrade/expansion-backups/" + stamp;
            Directory.CreateDirectory(backup);
            File.Copy(CatalogPath, backup + "/AarisExpansionCatalog.asset", false);
            File.Copy(CatalogPath + ".meta", backup + "/AarisExpansionCatalog.asset.meta", false);
            string folder = Root + "/Expansion_" + stamp;
            AssetDatabase.CreateFolder(Root, "Expansion_" + stamp);
            Scene previous = SceneManager.GetActiveScene();
            Scene main = SceneManager.GetSceneByPath(MainScene);
            bool opened = !main.IsValid() || !main.isLoaded;
            if (opened)
            {
                // A dedicated batch Editor starts with an empty untitled scene.
                // Unity cannot create another untitled scene additively beside it.
                // Replace only that verified empty batch shell, never user content.
                bool emptyBatchShell = Application.isBatchMode && previous.IsValid() &&
                    string.IsNullOrEmpty(previous.path) && previous.rootCount == 0 && !previous.isDirty;
                main = EditorSceneManager.OpenScene(MainScene,
                    emptyBatchShell ? OpenSceneMode.Single : OpenSceneMode.Additive);
                if (emptyBatchShell) opened = false;
            }
            Scene temporary = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            SceneManager.SetActiveScene(temporary);
            var entries = new List<AarisExpansionCatalog.ArchitectureSite>(sites.Length);
            int single = 0, two = 0;
            try
            {
                for (int index = 0; index < sites.Length; index++)
                {
                    Site site = sites[index];
                    // The original residential order keeps its existing silhouettes.
                    bool woodland = site.style == ForestCabinStyle;
                    int style = woodland ? 2 : index % 8;
                    float width = Mathf.Max(6f, site.width - .30f);
                    // Porch/entry projections stay inside the validated original site footprint.
                    float depth = Mathf.Max(8.15f, site.depth - 2.30f);
                    if (style == 5 && width < 8f) style = 7;
                    if (style == 0 && width < 8f) style = 1;
                    if (style < 5) single++; else two++;
                    Quaternion yaw = Quaternion.Euler(0, site.yaw, 0);
                    bool exterior = style == 0 || style == 5;
                    float w = width - .42f - (exterior ? 1.92f : 0), d = depth - .42f, cx = exterior ? -.96f : 0;
                    Vector3 center = new Vector3(site.x, 0, site.z);
                    Vector3 front = center + yaw * new Vector3(cx - w * .215f, 0, -d * .5f - 1.10f);
                    float backDoorX = cx + w * (style == 6 || style == 7 ? -.215f : .215f);
                    Vector3 back = center + yaw * new Vector3(backDoorX, 0, d * .5f + 1.10f);
                    float centerY = Ground(center), frontY = Ground(front), backY = Ground(back);
                    float floorY = Mathf.Max(centerY, Mathf.Max(frontY, backY)) + .035f;
                    for (int ix = -1; ix <= 1; ix += 2)
                        for (int iz = -1; iz <= 1; iz += 2)
                        {
                            float cornerY = Ground(center + yaw * new Vector3(ix * width * .5f, 0, iz * depth * .5f));
                            floorY = Mathf.Max(floorY, cornerY + .035f);
                        }
                    if (floorY - frontY > .60f || floorY - backY > .60f)
                        throw new InvalidOperationException("Expansion entry needs terrain review: " + site.name);
                    float stairGround = exterior ? Ground(center + yaw * AarisBattleRoyaleHouseGeometry.StairFoot(width, depth, style)) + .02f - floorY : 0f;
                    if (exterior && (stairGround < -.34f || stairGround > .25f))
                        throw new InvalidOperationException("Expansion stair foot needs terrain review: " + site.name);
                    var spec = new AarisBattleRoyaleHouseGeometry.Specification {
                        style = style, variant = woodland ? Array.IndexOf(forest, site) : 0,
                        width = width, depth = depth, scale = 1,
                        localOrigin = new Vector3(0, floorY - centerY + .025f, 0),
                        frontGround = frontY - floorY, backGround = backY - floorY, stairGround = stairGround
                    };
                    var geometry = AarisBattleRoyaleHouseGeometry.Build(spec);
                    GameObject root = null;
                    try
                    {
                        string prefix = folder + "/" + site.name;
                        for (int lod = 0; lod < 3; lod++) AssetDatabase.CreateAsset(geometry.levels[lod], prefix + "_LOD" + lod + ".asset");
                        AssetDatabase.CreateAsset(geometry.collision, prefix + "_Collision.asset");
                        root = new GameObject("BRH_" + site.name);
                        Material[] materials = Materials(style);
                        var lods = new LOD[3];
                        for (int lod = 0; lod < 3; lod++)
                        {
                            GameObject visual = lod == 0 ? root : new GameObject("LOD" + lod);
                            if (lod != 0) visual.transform.SetParent(root.transform, false);
                            visual.AddComponent<MeshFilter>().sharedMesh = geometry.levels[lod];
                            MeshRenderer renderer = visual.AddComponent<MeshRenderer>();
                            renderer.sharedMaterials = materials;
                            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                            lods[lod] = new LOD(lod == 0 ? .11f : lod == 1 ? .045f : .008f, new Renderer[] { renderer });
                        }
                        LODGroup group = root.AddComponent<LODGroup>(); group.SetLODs(lods); group.RecalculateBounds();
                        root.AddComponent<MeshCollider>().sharedMesh = geometry.collision;
                        root.AddComponent<AarisArchitecturalCover>().SetShapes(geometry.solids.Select(s => new AarisArchitecturalCover.BoxShape(s.center, s.size, s.rotation)).ToArray());
                        var traversal = root.AddComponent<AarisArchitecturalTraversal>();
                        traversal.SetRoutes(geometry.traversalRoutes.Select(r => new AarisArchitecturalTraversal.Route { kind = r.kind, points = r.points, clearWidth = r.clearWidth }).ToArray());
                        // Runtime places the root .025m below the sampled centre;
                        // match that final world pose while authoring terrain-safe links.
                        var placement = Matrix4x4.TRS(new Vector3(site.x,centerY-.025f,site.z),yaw,Vector3.one);
                        traversal.SetVaultLinks(AarisArchitecturalVaultBaker.BuildLinks(site.name,placement,spec,geometry,out string vaultReport));
                        Debug.Log("AARIS_EXPANSION_VAULTS " + vaultReport);
                        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, prefix + ".prefab");
                        if (prefab == null) throw new InvalidOperationException("Expansion prefab save failed: " + site.name);
                        var localSamples = new List<Vector3>(8) {
                            new Vector3(cx - w * .215f, 0, -d * .5f - 1.10f),
                            new Vector3(backDoorX, 0, d * .5f + 1.10f)
                        };
                        for (int ix = -1; ix <= 1; ix += 2)
                            for (int iz = -1; iz <= 1; iz += 2)
                                localSamples.Add(new Vector3(ix * width * .5f, 0, iz * depth * .5f));
                        if (exterior) localSamples.Add(AarisBattleRoyaleHouseGeometry.StairFoot(width, depth, style));
                        Vector3[] profile = localSamples.Select(p => new Vector3(p.x, Ground(center + yaw * p) - centerY, p.z)).ToArray();
                        entries.Add(new AarisExpansionCatalog.ArchitectureSite { siteName = site.name, prefab = prefab, groundProfile = profile });
                    }
                    finally
                    {
                        if (root != null) UnityEngine.Object.DestroyImmediate(root);
                        AarisBattleRoyaleHouseGeometry.Destroy(geometry);
                    }
                }
                // Scene loading may unload Resources assets that are referenced
                // only by this editor stack. Reacquire the saved catalog at commit.
                catalog = AssetDatabase.LoadAssetAtPath<AarisExpansionCatalog>(CatalogPath);
                if (catalog == null) throw new InvalidOperationException("Expansion catalog disappeared before commit.");
                if (forestOnly)
                {
                    var rebuilt = new HashSet<string>(entries.Select(site => site.siteName), StringComparer.Ordinal);
                    catalog.architectureSites = catalog.architectureSites.Where(site => !rebuilt.Contains(site.siteName))
                        .Concat(entries).ToArray();
                }
                else catalog.architectureSites = entries.ToArray();
                // Keep original assets in the project, but avoid eagerly importing
                // their unused vendor textures through this runtime catalog.
                catalog.cottage = catalog.bungalow = catalog.detached = null;
                catalog.openCottage = catalog.openBungalow = catalog.openDetached = null;
                EditorUtility.SetDirty(catalog); AssetDatabase.SaveAssets();
                var receipt = new Receipt { status = "baked_pending_runtime_placement_review", revision = AarisBattleRoyaleHouseGeometry.Revision,
                    codeFingerprint = codeFingerprint,
                    createdUtc = DateTime.UtcNow.ToString("o"), houses = entries.Count, singleStorey = single, twoStorey = two, sites = sites.Select(s => s.name).ToArray() };
                File.WriteAllText("/tmp/aaris-world-upgrade/expansion-receipt.json", JsonUtility.ToJson(receipt, true));
                Debug.Log($"AARIS_OPEN_EXPANSION_BAKED houses={entries.Count} single={single} two={two}; runtime terrain/placement review remains required.");
            }
            finally
            {
                if (temporary.IsValid() && temporary.isLoaded) EditorSceneManager.CloseScene(temporary, true);
                if (opened && main.IsValid() && main.isLoaded && !main.isDirty) EditorSceneManager.CloseScene(main, true);
                if (previous.IsValid() && previous.isLoaded) SceneManager.SetActiveScene(previous);
            }
        }

        static string CodeFingerprint()
        {
            string[] paths = {
                "Assets/AarisWorld/Editor/AarisArchitectureExpansionBaker.cs",
                "Assets/AarisWorld/Editor/AarisBattleRoyaleHouseGeometry.cs",
                "Assets/AarisWorld/Editor/AarisArchitectureAmbientVisibility.cs",
                "Assets/AarisWorld/Surfaces/AarisWeatheredArchitecture.shader",
                "Assets/AarisWorld/Editor/AarisArchitecturalVaultBaker.cs"
            };
            var inputs = new StringBuilder();
            using (var sha = SHA256.Create())
            {
                foreach (string path in paths)
                    inputs.Append(path).Append('\t').Append(BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant()).Append('\n');
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(inputs.ToString()))).Replace("-", "").ToLowerInvariant();
            }
        }

        static Material[] Materials(int style)
        {
            string[] names = { style == 2 ? "Timber" : style == 3 ? "Brick" : "Wall", style == 3 ? "Brick" : "Roof", "Trim" };
            Material[] materials = names.Select(n => AssetDatabase.LoadAssetAtPath<Material>(Root + "/" + n + ".mat")).ToArray();
            if (materials.Any(m => m == null)) throw new InvalidOperationException("Prepare shared architecture materials first.");
            return materials;
        }
        static float Ground(Vector3 p)
        {
            foreach (Terrain terrain in Terrain.activeTerrains)
            {
                if (terrain.terrainData == null) continue;
                Vector3 local = p - terrain.transform.position, size = terrain.terrainData.size;
                if (local.x >= 0 && local.z >= 0 && local.x <= size.x && local.z <= size.z)
                    return terrain.SampleHeight(p) + terrain.transform.position.y;
            }
            throw new InvalidOperationException("Expansion site has no native terrain support.");
        }
    }
}
#endif
