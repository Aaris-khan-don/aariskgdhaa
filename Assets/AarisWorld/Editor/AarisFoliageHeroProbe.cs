#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Native, reproducible foliage photographs and their capture conditions.
    /// Outputs stay under /tmp. Captures are evidence for visual review, not a
    /// declaration of visual quality, Android frame time, or device approval.
    /// </summary>
    public static partial class AarisFoliageHeroProbe
    {
        const string ScenePath = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string BushPath = "Assets/TerrainDemoScene_URP/Prefabs/Details/Bush_B.prefab";
        const string Player = "AarisCharacters/Primary/TacticalSoldier/TacticalSoldier";
        const string AvatarPath = "AarisCharacters/Primary/TacticalSoldier/AarisHeroAvatar";
        const string Crouch = "AarisCharacters/Primary/ALS/als_crouch_idle";
        const string NativeSpeedTreeShader = "Aaris/Nature/SpeedTree8Mobile";
        const int ActorLayer = 30;
        static readonly List<PlayableGraph> actorGraphs = new List<PlayableGraph>();
        static readonly List<UnityEngine.Object> probeObjects = new List<UnityEngine.Object>();
        static SceneSetup[] previousSceneSetup;
        static Camera camera;
        static string output;
        static string captureContext = "authored-terrain";
        static string captureProfile = "authored;no-device-emulation";
        static UniversalRenderPipelineAsset emulatedPipeline;
        static RenderPipelineAsset originalQualityPipeline;
        static float originalStreamingBudget;
        static int originalStreamingFileRequests;
        static bool profileApplied;
        static TerrainProfileState[] terrainProfileStates;
        static WindProfileState[] windProfileStates;

        sealed class TerrainProfileState
        {
            internal Terrain terrain;
            internal TerrainData data;
            internal Material material, preview;
            internal float detailDistance, detailDensity, treeDistance, billboardDistance, grassWind;
            internal int fullLods;
            internal bool drawHeightmap, drawFoliage, drawInstanced;
        }

        sealed class WindProfileState
        {
            internal WindZone zone;
            internal float main, turbulence, pulseMagnitude, pulseFrequency;
        }

        [Serializable]
        sealed class CaptureRecord
        {
            public string utc, name, context, profile, unity, device, backend, pipeline, quality;
            public string colourSpace;
            public Vector3 position, forward;
            public int outputWidth, outputHeight, cameraPixelWidth, cameraPixelHeight;
            public int cameraScaledPixelWidth, cameraScaledPixelHeight;
            public int requestedMsaa, targetMsaa, maximumLodLevel, textureMipmapLimit;
            public int shadowCascades, mainShadowAtlas, additionalShadowAtlas, streamingFileRequests;
            public float renderScale, fieldOfView, nearPlane, farPlane, lodBias;
            public float shadowDistance, streamingMipBudgetMb;
            public bool hdr, pipelineHdr, allowMsaa, depthTexture, opaqueTexture;
            public TerrainCaptureRecord[] terrains;
        }

        [Serializable]
        sealed class TerrainCaptureRecord
        {
            public string name, material, shader;
            public float treeDistance, billboardDistance, detailDistance, detailDensity, grassWind;
            public int maximumFullLodCount;
            public bool drawHeightmap, drawFoliage, drawInstanced;
        }

        [Serializable]
        sealed class FamilyRecord
        {
            public string name, prefabPath;
            public int nativeInstances;
            public bool isSpeedTreeFamily, isSourceTreePath;
            public string[] nativeTiles, materialPaths, shaders;
            public float[] lodScreenHeights;
            public long[] lodMeshTriangles;
            public bool[] lodHasBillboardRenderer, lodHasBillboardMaterialKeyword;
            public Vector3 sampleRoot;
            public float sampleSlope, sampleGroundOffset, sampleWorldHeight;
            public string[] frames;
        }

        [Serializable]
        sealed class FamilyInventory
        {
            public string utc, unity, scene, profile, familyFrames, classificationShader;
            public string countScope = "Current native Terrain treeInstances only. nativeTreeInstances counts the exact expected-shader families; source-tree paths are independently checked for missed shader rollout. No historical export counts are used.";
            public int schema = 2;
            public int terrainCount, nativePrototypeSlots, nativePrototypeFamilies, nativePrototypeInstances;
            public int speedTreeFamilies, populatedSpeedTreeFamilies, nativeTreeInstances, nativeOtherInstances;
            public int sourceTreeFamilies, sourceTreeInstances, sourceTreeShaderMismatches;
            public bool capturesComplete;
            public NativePrototypeRecord[] prototypes;
            public FamilyRecord[] families;
        }

        [Serializable]
        sealed class NativePrototypeRecord
        {
            public string terrain, terrainDataPath, prefabPath;
            public string[] shaders;
            public int prototypeIndex, nativeInstances;
            public bool isSpeedTreeFamily, isSourceTreePath;
        }

        sealed class NativeTree
        {
            internal Terrain terrain;
            internal TreeInstance instance;
            internal Vector3 position;
        }

        sealed class TreeFamily
        {
            internal GameObject prefab;
            internal bool isSpeedTree, isSourceTree;
            internal string[] shaders;
            internal readonly HashSet<string> tiles = new HashSet<string>(StringComparer.Ordinal);
            internal readonly List<NativeTree> trees = new List<NativeTree>();
        }

        public static void TreeAngles()
        {
            try
            {
                Open(); SetupCamera();
                foreach (object step in TreeAngleSteps()) { }
            }
            finally { CleanupProbe(); }
        }

        // Synchronous focused A/B entry; use -quit. Camera poses match the
        // original TreeAngles views exactly. Wind/shader time is not frozen,
        // so these are qualitative comparisons, not pixel-identity evidence.
        public static void HeroComparison()
        {
            try
            {
                Open(); SetupCamera();
                var root = new Vector3(417.577f, 0f, -350.023f);
                root.y = Height(TerrainAt(root), root);
                captureContext = "native-hero-comparison;fixed-camera;unfrozen-wind-phase;qualitative-a-b";
                View("hero-leaf", root + new Vector3(4f, 14.2f, -8f), root + Vector3.up * 12.6f, 50f);
                View("hero-side", root + new Vector3(-9f, 12f, .8f), root + Vector3.up * 11.2f, 43f);
                View("hero-bark", root + new Vector3(1.65f, 2.1f, -3.4f), root + Vector3.up * 2.65f, 52f);
                View("hero-root-slope", root + new Vector3(2.2f, 1.2f, -3.2f), root + Vector3.up * .26f, 57f);

                int savedMask = camera.cullingMask;
                CameraClearFlags savedClear = camera.clearFlags;
                string savedContext = captureContext;
                try
                {
                    camera.cullingMask = 0;
                    camera.clearFlags = CameraClearFlags.Skybox;
                    captureContext = "native-hero-under-sky-only-control;geometry-excluded;not-foliage-acceptance";
                    View("hero-under-sky-only", root + new Vector3(2.6f, 1.25f, -1.5f), root + Vector3.up * 15f, 82f);
                }
                finally
                {
                    camera.cullingMask = savedMask;
                    camera.clearFlags = savedClear;
                    captureContext = savedContext;
                }
                Debug.Log("AARIS_HERO_COMPARISON_FRAMES_COMPLETE frames=5 windPhase=unfrozen");
            }
            finally { CleanupProbe(); }
        }

        // Optional update-driven entry: do not pass -quit. The shared capture
        // runner exits batch mode after the iterator and cleanup have completed.
        public static void TreeAnglesAsync()
        {
            try
            {
                Open(); SetupCamera();
                captureSteps = TreeAngleSteps().GetEnumerator();
                nextCapture = EditorApplication.timeSinceStartup + .15;
                EditorApplication.update += CaptureUpdate;
            }
            catch { CleanupProbe(); throw; }
        }

        static IEnumerable<object> TreeAngleSteps()
        {
            var root = new Vector3(417.577f, 0f, -350.023f);
            var tile = TerrainAt(root);
            root.y = Height(tile, root);
            View("hero-leaf", root + new Vector3(4f, 14.2f, -8f), root + Vector3.up * 12.6f, 50f);
            yield return null;
            View("hero-side", root + new Vector3(-9f, 12f, .8f), root + Vector3.up * 11.2f, 43f);
            yield return null;
            View("hero-under", root + new Vector3(2.6f, 1.25f, -1.5f), root + Vector3.up * 15f, 82f);
            yield return null;
            View("hero-mid", root + new Vector3(15f, 5f, -23f), root + Vector3.up * 8f, 56f);
            yield return null;
            View("hero-wide", root + new Vector3(-46f, 33f, -61f), root + Vector3.up * 8f, 62f);
            yield return null;
            View("hero-bark", root + new Vector3(1.65f, 2.1f, -3.4f), root + Vector3.up * 2.65f, 52f);
            yield return null;
            View("hero-root-slope", root + new Vector3(2.2f, 1.2f, -3.2f), root + Vector3.up * .26f, 57f);
            yield return null;
            foreach (object step in HeroLodSteps(root)) yield return step;
            Debug.Log("AARIS_HERO_TREE_FRAMES_COMPLETE slope=" +
                Slope(tile, root).ToString("F2", CultureInfo.InvariantCulture));
        }

        // Retain the public entry point while using the current production
        // scatter/crouch protocol instead of the obsolete Terrain prototype trial.
        public static void BushOnly() => CandidateBushOnly();

        public static void HeroLodSweep()
        {
            try
            {
                Open(); SetupCamera();
                var root = new Vector3(417.577f, 0f, -350.023f);
                root.y = Height(TerrainAt(root), root);
                CaptureHeroLodSweep(root);
            }
            finally { CleanupProbe(); }
        }

        /// <summary>
        /// Synchronous 320x180 isolation sequence for a software graphics host.
        /// Use -quit. These deliberately incomplete views diagnose rendering;
        /// they are not final world photographs or a handset benchmark.
        /// </summary>
        public static void RenderPathDiagnostic()
        {
            Renderer[] worldRenderers = null;
            bool[] rendererOff = null;
            Terrain[] terrains = null;
            bool[] heightmaps = null, foliage = null;
            AarisTacticalBushScatter[] scatters = null;
            bool[] scatterEnabled = null;
            Camera[] nativeCameras = null;
            bool[] cameraEnabled = null;
            GameObject solo = null;
            string skipTerrainSetting = Environment.GetEnvironmentVariable("AARIS_FOLIAGE_DIAGNOSTIC_SKIP_TERRAIN");
            if (!string.IsNullOrWhiteSpace(skipTerrainSetting) && skipTerrainSetting != "0" && skipTerrainSetting != "1")
                throw new InvalidOperationException("AARIS_FOLIAGE_DIAGNOSTIC_SKIP_TERRAIN must be 0 or 1");
            bool skipTerrain = skipTerrainSetting == "1";
            try
            {
                Open(); SetupCamera();
                // Remove other camera submissions from this controlled test.
                // The QA camera itself remains disabled and is rendered only
                // by the explicit Camera.Render call below.
                nativeCameras = UnityEngine.Object.FindObjectsByType<Camera>(
                    FindObjectsInactive.Include, FindObjectsSortMode.None).Where(c => c != camera).ToArray();
                cameraEnabled = nativeCameras.Select(c => c.enabled).ToArray();
                foreach (Camera native in nativeCameras) native.enabled = false;
                worldRenderers = UnityEngine.Object.FindObjectsByType<Renderer>(
                    FindObjectsInactive.Include, FindObjectsSortMode.None);
                rendererOff = worldRenderers.Select(r => r.forceRenderingOff).ToArray();
                foreach (Renderer renderer in worldRenderers) renderer.forceRenderingOff = true;
                terrains = Terrain.activeTerrains;
                heightmaps = terrains.Select(t => t.drawHeightmap).ToArray();
                foliage = terrains.Select(t => t.drawTreesAndFoliage).ToArray();
                foreach (Terrain terrain in terrains)
                {
                    terrain.drawHeightmap = false;
                    terrain.drawTreesAndFoliage = false;
                }
                scatters = UnityEngine.Object.FindObjectsByType<AarisTacticalBushScatter>(
                    FindObjectsInactive.Include, FindObjectsSortMode.None);
                scatterEnabled = scatters.Select(s => s.enabled).ToArray();
                foreach (AarisTacticalBushScatter scatter in scatters) scatter.enabled = false;

                var focus = new Vector3(417.577f, 0f, -350.023f);
                Terrain tile = TerrainAt(focus);
                focus.y = Height(tile, focus);
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(.12f, .15f, .18f, 1f);
                camera.cullingMask = 0;
                captureContext = "software-render-path-diagnostic;stage=empty;not-gameplay";
                Position(focus + new Vector3(0f, 12f, -18f), focus + Vector3.up * .5f, 55f);
                Render(320, 180, "diagnostic-00-empty");

                camera.cullingMask = -1;
                if (!skipTerrain)
                {
                    foreach (Terrain terrain in terrains) terrain.drawHeightmap = true;
                    captureContext = "software-render-path-diagnostic;stage=terrain-only;foliage-and-mesh-renderers-hidden;not-gameplay";
                    Render(320, 180, "diagnostic-01-terrain-only");
                }
                else
                    Debug.Log("AARIS_RENDER_PATH_DIAGNOSTIC_SKIPPED stage=terrain-only explicitFlag=AARIS_FOLIAGE_DIAGNOSTIC_SKIP_TERRAIN");

                foreach (Terrain terrain in terrains) terrain.drawHeightmap = false;
                Vector3 origin = tile.GetPosition();
                TreeInstance painted = tile.terrainData.treeInstances.OrderBy(t =>
                {
                    Vector3 p = origin + Vector3.Scale(t.position, tile.terrainData.size);
                    return new Vector2(p.x - focus.x, p.z - focus.z).sqrMagnitude;
                }).First();
                GameObject prototype = tile.terrainData.treePrototypes[painted.prototypeIndex].prefab;
                if (prototype == null) throw new InvalidOperationException("Native diagnostic tree prototype is missing");
                Vector3 position = origin + Vector3.Scale(painted.position, tile.terrainData.size);
                solo = UnityEngine.Object.Instantiate(prototype, position,
                    Quaternion.Euler(0f, painted.rotation * Mathf.Rad2Deg, 0f));
                solo.name = "Temporary isolated diagnostic native tree";
                solo.hideFlags = HideFlags.HideAndDontSave;
                solo.transform.localScale = Vector3.Scale(solo.transform.localScale,
                    new Vector3(painted.widthScale, painted.heightScale, painted.widthScale));
                var lod = prototype.GetComponentInChildren<LODGroup>(true);
                LOD[] levels = lod == null ? Array.Empty<LOD>() : lod.GetLODs();
                Bounds bounds = TransformBounds(PrefabBounds(prototype,
                    levels.Length > 0 ? levels[0].renderers : prototype.GetComponentsInChildren<Renderer>(true)),
                    solo.transform.localToWorldMatrix);
                float distance = Mathf.Max(5f, bounds.size.y * 1.5f);
                captureContext = "software-render-path-diagnostic;stage=isolated-native-prefab;source=" +
                    AssetDatabase.GetAssetPath(prototype) + ";terrain-hidden;unforced-lod;not-gameplay";
                Position(bounds.center + Direction(305) * distance + Vector3.up * (bounds.size.y * .10f),
                    bounds.center, 50f);
                Render(320, 180, "diagnostic-02-isolated-tree");
                Debug.Log("AARIS_RENDER_PATH_DIAGNOSTIC_COMPLETE stages=" + (skipTerrain ? 2 : 3) +
                    " nativeSource=" + AssetDatabase.GetAssetPath(prototype));
            }
            finally
            {
                if (solo != null) UnityEngine.Object.DestroyImmediate(solo);
                if (worldRenderers != null && rendererOff != null)
                    for (int i = 0; i < worldRenderers.Length; i++)
                        if (worldRenderers[i] != null) worldRenderers[i].forceRenderingOff = rendererOff[i];
                if (terrains != null && heightmaps != null && foliage != null)
                    for (int i = 0; i < terrains.Length; i++)
                        if (terrains[i] != null)
                        {
                            terrains[i].drawHeightmap = heightmaps[i];
                            terrains[i].drawTreesAndFoliage = foliage[i];
                        }
                if (scatters != null && scatterEnabled != null)
                    for (int i = 0; i < scatters.Length; i++)
                        if (scatters[i] != null) scatters[i].enabled = scatterEnabled[i];
                if (nativeCameras != null && cameraEnabled != null)
                    for (int i = 0; i < nativeCameras.Length; i++)
                        if (nativeCameras[i] != null) nativeCameras[i].enabled = cameraEnabled[i];
                CleanupProbe();
            }
        }

        /// <summary>
        /// Inventories every Terrain tree prototype, including unused entries,
        /// and photographs one actual painted instance per populated family.
        /// The photographs do not substitute isolated clones for native trees.
        /// </summary>
        public static void AllTreeFamilies()
        {
            string frameSetting = Environment.GetEnvironmentVariable("AARIS_FOLIAGE_FAMILY_FRAMES");
            if (!string.IsNullOrWhiteSpace(frameSetting) && frameSetting != "mid")
                throw new InvalidOperationException("AARIS_FOLIAGE_FAMILY_FRAMES supports only the explicit mid capture mode");
            bool midOnly = frameSetting == "mid";
            try
            {
                Open(); SetupCamera();
                var families = CollectFamilies(out NativePrototypeRecord[] prototypes);
                var records = new List<FamilyRecord>();
                int allInstances = families.Sum(f => f.trees.Count);
                int treeInstances = families.Where(f => f.isSpeedTree).Sum(f => f.trees.Count);
                if (prototypes.Sum(p => p.nativeInstances) != allInstances)
                    throw new InvalidOperationException("Native prototype slot and prefab counts disagree");
                var inventory = new FamilyInventory
                {
                    utc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                    unity = Application.unityVersion, scene = ScenePath, profile = captureProfile,
                    familyFrames = midOnly ? "mid" : "mid,leaf-side,root-slope",
                    classificationShader = NativeSpeedTreeShader,
                    terrainCount = Terrain.activeTerrains.Length,
                    nativePrototypeSlots = prototypes.Length, nativePrototypeFamilies = families.Count,
                    nativePrototypeInstances = allInstances, nativeTreeInstances = treeInstances,
                    nativeOtherInstances = allInstances - treeInstances,
                    speedTreeFamilies = families.Count(f => f.isSpeedTree),
                    populatedSpeedTreeFamilies = families.Count(f => f.isSpeedTree && f.trees.Count > 0),
                    sourceTreeFamilies = families.Count(f => f.isSourceTree),
                    sourceTreeInstances = families.Where(f => f.isSourceTree).Sum(f => f.trees.Count),
                    sourceTreeShaderMismatches = families.Count(f => f.isSourceTree && !f.isSpeedTree),
                    prototypes = prototypes, families = Array.Empty<FamilyRecord>(), capturesComplete = false
                };
                // Persist every slot/count before any potentially slow render.
                // A partial capture still leaves a complete native count audit.
                string inventoryPath = Path.Combine(output, "tree-family-inventory.json");
                File.WriteAllText(inventoryPath, JsonUtility.ToJson(inventory, true));
                Debug.Log("AARIS_NATIVE_PROTOTYPE_INVENTORY slots=" + inventory.nativePrototypeSlots +
                    " allInstances=" + allInstances + " speedTreeFamilies=" + inventory.speedTreeFamilies +
                    " speedTreeInstances=" + treeInstances + " nonSpeedTreeInstances=" + inventory.nativeOtherInstances);
                if (inventory.sourceTreeShaderMismatches != 0)
                    throw new InvalidOperationException("Native source-tree prefabs missing the expected shader; inspect the complete prototype inventory");
                int ordinal = 0;
                foreach (TreeFamily family in families.OrderBy(f => AssetDatabase.GetAssetPath(f.prefab), StringComparer.Ordinal))
                {
                    var renderers = family.prefab.GetComponentsInChildren<Renderer>(true);
                    var materials = renderers.SelectMany(r => r.sharedMaterials).Where(m => m != null).Distinct().ToArray();
                    var group = family.prefab.GetComponentInChildren<LODGroup>(true);
                    LOD[] lods = group == null ? Array.Empty<LOD>() : group.GetLODs();
                    var record = new FamilyRecord
                    {
                        name = family.prefab.name,
                        prefabPath = AssetDatabase.GetAssetPath(family.prefab),
                        nativeInstances = family.trees.Count,
                        isSpeedTreeFamily = family.isSpeedTree,
                        isSourceTreePath = family.isSourceTree,
                        nativeTiles = family.tiles.OrderBy(n => n, StringComparer.Ordinal).ToArray(),
                        materialPaths = materials.Select(AssetDatabase.GetAssetPath).ToArray(),
                        shaders = materials.Select(m => m.shader == null ? "MISSING" : m.shader.name)
                            .Distinct().OrderBy(n => n, StringComparer.Ordinal).ToArray(),
                        lodScreenHeights = lods.Select(l => l.screenRelativeTransitionHeight).ToArray(),
                        lodMeshTriangles = lods.Select(l => MeshTriangles(l.renderers)).ToArray(),
                        lodHasBillboardRenderer = lods.Select(l => l.renderers.Any(r => r is BillboardRenderer)).ToArray(),
                        // Native LOD3 uses MeshRenderer with this material
                        // keyword; renderer class alone misses those billboards.
                        lodHasBillboardMaterialKeyword = lods.Select(l => l.renderers.Any(r => r != null &&
                            r.sharedMaterials.Any(m => m != null && m.IsKeywordEnabled("EFFECT_BILLBOARD")))).ToArray(),
                        frames = Array.Empty<string>()
                    };
                    if (record.shaders.Contains("MISSING"))
                        throw new InvalidOperationException("Missing tree shader: " + record.prefabPath);
                    if (family.isSpeedTree && family.trees.Count > 0)
                    {
                        Bounds prefabBounds = PrefabBounds(family.prefab, lods.Length > 0 ? lods[0].renderers : renderers);
                        // A moderate slope exposes ground contact. Stable ordering
                        // prevents screenshots moving to a different tree between A/B runs.
                        NativeTree sample = family.trees
                            .OrderBy(t => Mathf.Abs(Slope(t.terrain, t.position) - 8f) +
                                (Mathf.Abs(t.position.x) > 880f || Mathf.Abs(t.position.z) > 880f ? 100f : 0f))
                            .ThenBy(t => t.position.x).ThenBy(t => t.position.z).First();
                        Vector3 scale = Vector3.Scale(family.prefab.transform.localScale,
                            new Vector3(sample.instance.widthScale, sample.instance.heightScale, sample.instance.widthScale));
                        Bounds worldBounds = TransformBounds(prefabBounds,
                            Matrix4x4.TRS(sample.position,
                                Quaternion.Euler(0f, sample.instance.rotation * Mathf.Rad2Deg, 0f), scale));
                        float height = Mathf.Max(.5f, worldBounds.size.y);
                        float radius = Mathf.Max(.4f, Mathf.Max(worldBounds.extents.x, worldBounds.extents.z));
                        string prefix = "family-" + (++ordinal).ToString("D2", CultureInfo.InvariantCulture) + "-" + SafeName(record.name);
                        record.sampleRoot = sample.position;
                        record.sampleSlope = Slope(sample.terrain, sample.position);
                        record.sampleGroundOffset = sample.position.y - Height(sample.terrain, sample.position);
                        record.sampleWorldHeight = height;
                        record.frames = midOnly ? new[] { prefix + "-mid" } :
                            new[] { prefix + "-mid", prefix + "-leaf-side", prefix + "-root-slope" };
                        captureContext = "native-speedtree-family:" + record.prefabPath + ";unforced-lod;frame-mode=" + inventory.familyFrames;
                        Vector3 centre = worldBounds.center;
                        Vector3 midEye = centre + Direction(305) * Mathf.Max(6f, height * 1.9f) + Vector3.up * (height * .12f);
                        View(record.frames[0], AboveGround(midEye), centre, 50f);
                        if (!midOnly)
                        {
                            Vector3 canopy = new Vector3(centre.x, worldBounds.min.y + height * .66f, centre.z);
                            Vector3 sideEye = canopy + Direction(55) * Mathf.Max(2.0f, radius * 1.35f) + Vector3.up * (height * .035f);
                            View(record.frames[1], AboveGround(sideEye), canopy, 48f);
                            Vector3 rootEye = sample.position + Direction(305) * Mathf.Clamp(radius * .55f + 1.2f, 1.4f, 3.8f) + Vector3.up * 1.15f;
                            View(record.frames[2], AboveGround(rootEye, .45f), sample.position + Vector3.up * .28f, 57f);
                        }
                    }
                    records.Add(record);
                }
                inventory.families = records.ToArray();
                inventory.capturesComplete = true;
                File.WriteAllText(inventoryPath, JsonUtility.ToJson(inventory, true));
                Debug.Log("AARIS_TREE_FAMILY_FRAMES_COMPLETE speedTreeFamilies=" + inventory.speedTreeFamilies +
                    " populated=" + inventory.populatedSpeedTreeFamilies + " nativeTreeInstances=" + inventory.nativeTreeInstances +
                    " allPrototypeInstances=" + inventory.nativePrototypeInstances + " frames=" + records.Sum(r => r.frames.Length));
            }
            finally { CleanupProbe(); }
        }

        static List<TreeFamily> CollectFamilies(out NativePrototypeRecord[] prototypeRecords)
        {
            var byPrefab = new Dictionary<GameObject, TreeFamily>();
            var slots = new List<NativePrototypeRecord>();
            foreach (Terrain terrain in Terrain.activeTerrains.OrderBy(t => t.name, StringComparer.Ordinal))
            {
                TreePrototype[] prototypes = terrain.terrainData.treePrototypes;
                TreeInstance[] instances = terrain.terrainData.treeInstances;
                var counts = new int[prototypes.Length];
                foreach (TreeInstance tree in instances)
                {
                    if (tree.prototypeIndex < 0 || tree.prototypeIndex >= prototypes.Length)
                        throw new InvalidOperationException("Native tree prototype index is invalid");
                    counts[tree.prototypeIndex]++;
                }
                for (int index = 0; index < prototypes.Length; index++)
                {
                    TreePrototype prototype = prototypes[index];
                    if (prototype.prefab == null) throw new InvalidOperationException("Missing native tree prototype in " + terrain.name);
                    if (!byPrefab.TryGetValue(prototype.prefab, out TreeFamily family))
                    {
                        string[] shaders = prototype.prefab.GetComponentsInChildren<Renderer>(true)
                            .SelectMany(r => r.sharedMaterials).Where(m => m != null)
                            .Select(m => m.shader == null ? "MISSING" : m.shader.name)
                            .Distinct().OrderBy(n => n, StringComparer.Ordinal).ToArray();
                        family = new TreeFamily
                        {
                            prefab = prototype.prefab,
                            shaders = shaders, isSpeedTree = shaders.Contains(NativeSpeedTreeShader),
                            isSourceTree = AssetDatabase.GetAssetPath(prototype.prefab).StartsWith(
                                "Assets/TerrainDemoScene_URP/Prefabs/Trees/", StringComparison.Ordinal)
                        };
                        byPrefab.Add(prototype.prefab, family);
                    }
                    slots.Add(new NativePrototypeRecord
                    {
                        terrain = terrain.name, terrainDataPath = AssetDatabase.GetAssetPath(terrain.terrainData),
                        prefabPath = AssetDatabase.GetAssetPath(prototype.prefab), prototypeIndex = index,
                        nativeInstances = counts[index], isSpeedTreeFamily = family.isSpeedTree,
                        isSourceTreePath = family.isSourceTree, shaders = family.shaders
                    });
                }
                foreach (TreeInstance tree in instances)
                {
                    TreeFamily family = byPrefab[prototypes[tree.prototypeIndex].prefab];
                    family.tiles.Add(terrain.name);
                    family.trees.Add(new NativeTree
                    {
                        terrain = terrain, instance = tree,
                        position = terrain.GetPosition() + Vector3.Scale(tree.position, terrain.terrainData.size)
                    });
                }
            }
            prototypeRecords = slots.ToArray();
            return byPrefab.Values.ToList();
        }

        static long MeshTriangles(Renderer[] renderers)
        {
            long total = 0;
            foreach (Renderer renderer in renderers)
            {
                if (renderer == null) continue;
                Mesh mesh = renderer is SkinnedMeshRenderer skin ? skin.sharedMesh : renderer.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null) continue; // Billboard renderers are recorded separately.
                for (int i = 0; i < mesh.subMeshCount; i++)
                    if (mesh.GetTopology(i) == MeshTopology.Triangles) total += (long)mesh.GetIndexCount(i) / 3;
            }
            return total;
        }

        static Bounds PrefabBounds(GameObject prefab, Renderer[] renderers)
        {
            Bounds result = default;
            bool found = false;
            foreach (Renderer renderer in renderers)
            {
                if (renderer == null) continue;
                Mesh mesh = renderer is SkinnedMeshRenderer skin ? skin.sharedMesh : renderer.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null) continue;
                Bounds bounds = TransformBounds(mesh.bounds, prefab.transform.worldToLocalMatrix * renderer.localToWorldMatrix);
                if (found) result.Encapsulate(bounds); else { result = bounds; found = true; }
            }
            if (!found || !float.IsFinite(result.size.y) || result.size.y <= 0f)
                throw new InvalidOperationException("Cannot frame native tree bounds: " + prefab.name);
            return result;
        }

        static Bounds TransformBounds(Bounds source, Matrix4x4 matrix)
        {
            Bounds result = new Bounds(matrix.MultiplyPoint3x4(source.center), Vector3.zero);
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = source.center + Vector3.Scale(source.extents,
                    new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
                result.Encapsulate(matrix.MultiplyPoint3x4(corner));
            }
            return result;
        }

        static string SafeName(string value) => new string(value.Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_').ToArray());

        static Vector3 AboveGround(Vector3 point, float clearance = 1.6f)
        {
            foreach (Terrain terrain in Terrain.activeTerrains)
            {
                Vector3 origin = terrain.GetPosition(), size = terrain.terrainData.size;
                if (point.x >= origin.x && point.z >= origin.z && point.x < origin.x + size.x && point.z < origin.z + size.z)
                {
                    point.y = Mathf.Max(point.y, Height(terrain, point) + clearance);
                    break;
                }
            }
            return point;
        }

        static void CaptureHeroLodSweep(Vector3 root)
        {
            foreach (object step in HeroLodSteps(root)) { }
        }

        static IEnumerable<object> HeroLodSteps(Vector3 root)
        {
            Terrain[] terrains = Terrain.activeTerrains;
            float[] distances = terrains.Select(t => t.treeDistance).ToArray();
            float[] billboards = terrains.Select(t => t.treeBillboardDistance).ToArray();
            int[] fullLods = terrains.Select(t => t.treeMaximumFullLODCount).ToArray();
            float[] details = terrains.Select(t => t.detailObjectDistance).ToArray();
            string priorContext = captureContext;
            try
            {
                foreach (Terrain terrain in terrains)
                {
                    terrain.detailObjectDistance = Mathf.Min(terrain.detailObjectDistance, 80f);
                    terrain.treeBillboardDistance = Mathf.Min(terrain.treeBillboardDistance, 85f);
                    terrain.treeDistance = Mathf.Min(terrain.treeDistance, 600f);
                    terrain.treeMaximumFullLODCount = Mathf.Min(terrain.treeMaximumFullLODCount, 50);
                }
                // All four frames use the native painted tree renderer, without
                // ForceLOD, prototype replacement, or a shadow/lighting change.
                // The deterministic world direction is shared; wind time is
                // recorded by the normal capture timestamps, not falsely frozen.
                captureContext = "native-terrain-4-6gb-budget-distance-sweep;unforced-lod;not-device-proof";
                foreach (int metres in new[] { 75, 84, 86, 95 })
                {
                    Vector3 eye = AboveGround(root + Direction(305) * metres + Vector3.up * 1.6f);
                    View("hero-lod-native-" + metres.ToString(CultureInfo.InvariantCulture), eye, root + Vector3.up * 8f, 65f);
                    yield return null;
                }
                Debug.Log("AARIS_NATIVE_TERRAIN_LOD_SWEEP_CAPTURED billboardDistance=85 forceLod=false");
            }
            finally
            {
                for (int i = 0; i < terrains.Length; i++)
                {
                    terrains[i].treeDistance = distances[i];
                    terrains[i].treeBillboardDistance = billboards[i];
                    terrains[i].treeMaximumFullLODCount = fullLods[i];
                    terrains[i].detailObjectDistance = details[i];
                }
                captureContext = priorContext;
            }
        }

        static void Open()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new InvalidOperationException("Editor must be idle for foliage capture");
            CleanupProbe();
            string requested = Environment.GetEnvironmentVariable("AARIS_FOLIAGE_OUTPUT");
            if (string.IsNullOrWhiteSpace(requested)) throw new InvalidOperationException("QA output path missing");
            output = Path.GetFullPath(requested).TrimEnd(Path.DirectorySeparatorChar);
            const string prefix = "/tmp/aaris-foliage-";
            if (!output.StartsWith(prefix, StringComparison.Ordinal) || output.IndexOf('/', prefix.Length) < 0)
                throw new InvalidOperationException("QA output must be a run directory under /tmp/aaris-foliage-*/");
            for (DirectoryInfo directory = new DirectoryInfo(output); directory != null && directory.FullName != "/tmp"; directory = directory.Parent)
                if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("QA output directory cannot redirect outside /tmp");
            Directory.CreateDirectory(output);
            if (!Application.isBatchMode)
                for (int i = 0; i < SceneManager.sceneCount; i++)
                    if (SceneManager.GetSceneAt(i).isDirty)
                        throw new InvalidOperationException("Preserve unsaved Editor scene changes before capture");
            if (!Application.isBatchMode) previousSceneSetup = EditorSceneManager.GetSceneManagerSetup();
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            if (Terrain.activeTerrains.Length != 4 || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                throw new InvalidOperationException("Expected four real terrain tiles and a graphics backend");
            captureContext = "authored-terrain";
            ApplyCaptureProfile();
        }

        static void ApplyCaptureProfile()
        {
            string requested = Environment.GetEnvironmentVariable("AARIS_FOLIAGE_PROFILE");
            string atlasSetting = Environment.GetEnvironmentVariable("AARIS_FOLIAGE_SHADOW_ATLAS");
            string msaaSetting = Environment.GetEnvironmentVariable("AARIS_FOLIAGE_MSAA");
            string terrainInstancingSetting = Environment.GetEnvironmentVariable("AARIS_FOLIAGE_TERRAIN_INSTANCING");
            string terrainPreviewSetting = Environment.GetEnvironmentVariable("AARIS_FOLIAGE_TERRAIN_PREVIEW");
            if (!string.IsNullOrWhiteSpace(msaaSetting) && msaaSetting != "1")
                throw new InvalidOperationException("AARIS_FOLIAGE_MSAA supports only the explicit 1 software diagnostic");
            if (!string.IsNullOrWhiteSpace(terrainInstancingSetting) && terrainInstancingSetting != "0")
                throw new InvalidOperationException("AARIS_FOLIAGE_TERRAIN_INSTANCING supports only the explicit 0 software diagnostic");
            if (!string.IsNullOrWhiteSpace(terrainPreviewSetting) && terrainPreviewSetting != "existing-glcore")
                throw new InvalidOperationException("AARIS_FOLIAGE_TERRAIN_PREVIEW supports only the explicit existing-glcore software diagnostic");
            bool disableTerrainInstancing = terrainInstancingSetting == "0";
            bool useTerrainPreview = terrainPreviewSetting == "existing-glcore";
            bool singleSampleDiagnostic = msaaSetting == "1";
            captureProfile = "authored;no-device-emulation";
            if (string.IsNullOrWhiteSpace(requested))
            {
                if (!string.IsNullOrWhiteSpace(atlasSetting) || disableTerrainInstancing || useTerrainPreview || singleSampleDiagnostic)
                    throw new InvalidOperationException("Render-path diagnosis requires the explicit adreno610 QA profile");
                return;
            }
            if (!requested.Equals("adreno610", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unsupported foliage QA profile: " + requested);
            var source = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (source == null) throw new InvalidOperationException("Adreno610 capture profile requires the authored URP asset");
            int diagnosticAtlas = 0;
            if (!string.IsNullOrWhiteSpace(atlasSetting) &&
                (!int.TryParse(atlasSetting, NumberStyles.None, CultureInfo.InvariantCulture, out diagnosticAtlas) ||
                 diagnosticAtlas < 256 || diagnosticAtlas > 8192 || (diagnosticAtlas & (diagnosticAtlas - 1)) != 0))
                throw new InvalidOperationException("AARIS_FOLIAGE_SHADOW_ATLAS must be a power of two from 256 through 8192");
            Shader terrainPreviewShader = null;
            if (useTerrainPreview)
            {
                if (Application.platform != RuntimePlatform.LinuxEditor ||
                    SystemInfo.graphicsDeviceType != GraphicsDeviceType.OpenGLCore)
                    throw new InvalidOperationException("The existing GLCore terrain preview requires a Linux OpenGLCore Editor host");
                terrainPreviewShader = Shader.Find("Hidden/Aaris/GlcoreTerrainPreview");
                if (terrainPreviewShader == null || !terrainPreviewShader.isSupported)
                    throw new InvalidOperationException("The existing GLCore terrain preview shader is unavailable");
            }

            // Mirror ConfigureAndroidQuality/ConfigureLowMemoryVegetation for
            // an Adreno610 with 4–6GB RAM. This is a visual-policy emulation on
            // the actual host GPU, never a substitute for handset profiling.
            // HDR, render scale, depth/opaque textures, shadow atlas sizes,
            // texture mip limit and every native vegetation instance are kept.
            originalQualityPipeline = QualitySettings.renderPipeline;
            originalStreamingBudget = QualitySettings.streamingMipmapsMemoryBudget;
            originalStreamingFileRequests = QualitySettings.streamingMipmapsMaxFileIORequests;
            terrainProfileStates = Terrain.activeTerrains.Select(t => new TerrainProfileState
            {
                terrain = t, data = t.terrainData, material = t.materialTemplate,
                detailDistance = t.detailObjectDistance, detailDensity = t.detailObjectDensity,
                treeDistance = t.treeDistance, billboardDistance = t.treeBillboardDistance,
                fullLods = t.treeMaximumFullLODCount,
                grassWind = t.terrainData == null ? 0f : t.terrainData.wavingGrassStrength,
                drawHeightmap = t.drawHeightmap, drawFoliage = t.drawTreesAndFoliage, drawInstanced = t.drawInstanced
            }).ToArray();
            WindZone[] zones = UnityEngine.Object.FindObjectsByType<WindZone>(
                FindObjectsInactive.Include, FindObjectsSortMode.None);
            var runtimes = UnityEngine.Object.FindObjectsByType<AarisMobileRuntime>(
                FindObjectsInactive.Include, FindObjectsSortMode.None);
            var preservedWind = new HashSet<WindZone>();
            foreach (AarisMobileRuntime runtime in runtimes)
            {
                var state = new SerializedObject(runtime);
                var property = state.FindProperty("foliageWindZone");
                var assigned = property == null ? null : property.objectReferenceValue as WindZone;
                if (assigned != null && assigned.mode == WindZoneMode.Directional) preservedWind.Add(assigned);
            }
            if (zones.Length > 0 && runtimes.Length == 0)
                throw new InvalidOperationException("Cannot emulate wind policy without the native AarisMobileRuntime foliageWindZone binding");
            windProfileStates = zones.Select(zone => new WindProfileState
            {
                zone = zone, main = zone.windMain, turbulence = zone.windTurbulence,
                pulseMagnitude = zone.windPulseMagnitude, pulseFrequency = zone.windPulseFrequency
            }).ToArray();
            profileApplied = true;
            try
            {
                emulatedPipeline = UnityEngine.Object.Instantiate(source);
                emulatedPipeline.name = source.name + " (Adreno610 QA policy emulation)";
                emulatedPipeline.hideFlags = HideFlags.HideAndDontSave;
                emulatedPipeline.msaaSampleCount = singleSampleDiagnostic ? 1 : Mathf.Min(source.msaaSampleCount, 2);
                emulatedPipeline.shadowDistance = Mathf.Min(source.shadowDistance, 120f);
                emulatedPipeline.shadowCascadeCount = Mathf.Min(source.shadowCascadeCount, 2);
                // Explicit software-renderer diagnosis only. The ordinary
                // adreno610 profile keeps the authored native atlas unchanged.
                if (diagnosticAtlas > 0) emulatedPipeline.mainLightShadowmapResolution = diagnosticAtlas;
                QualitySettings.renderPipeline = emulatedPipeline;
                QualitySettings.streamingMipmapsMemoryBudget = Mathf.Min(originalStreamingBudget, 224f);
                QualitySettings.streamingMipmapsMaxFileIORequests = Mathf.Min(originalStreamingFileRequests, 8);
                foreach (TerrainProfileState saved in terrainProfileStates)
                {
                    Terrain terrain = saved.terrain;
                    terrain.detailObjectDistance = Mathf.Min(saved.detailDistance, 80f);
                    terrain.treeBillboardDistance = Mathf.Min(saved.billboardDistance, 85f);
                    terrain.treeDistance = Mathf.Min(saved.treeDistance, 600f);
                    terrain.treeMaximumFullLODCount = Mathf.Min(saved.fullLods, 50);
                    if (disableTerrainInstancing) terrain.drawInstanced = false;
                    if (useTerrainPreview)
                    {
                        if (saved.material == null || saved.material.shader == null ||
                            saved.material.shader.name != "Universal Render Pipeline/Terrain/Lit")
                            throw new InvalidOperationException("Expected the native Terrain/Lit material on " + terrain.name);
                        saved.preview = new Material(terrainPreviewShader)
                        {
                            name = "Temporary QA GLCore terrain preview " + terrain.name,
                            hideFlags = HideFlags.HideAndDontSave
                        };
                        BindExistingGlcoreExtraLayers(saved.preview, saved.data);
                        terrain.drawInstanced = false;
                        terrain.materialTemplate = saved.preview;
                    }
                    if (saved.data != null && saved.grassWind > 0f) saved.data.wavingGrassStrength = 0f;
                }
                foreach (WindProfileState saved in windProfileStates)
                {
                    if (preservedWind.Contains(saved.zone)) continue;
                    saved.zone.windMain = 0f;
                    saved.zone.windTurbulence = 0f;
                    saved.zone.windPulseMagnitude = 0f;
                    saved.zone.windPulseFrequency = 0f;
                }
                captureProfile = "adreno610-4-6gb-authored-policy-emulation;native-initial-render-scale;unscoped-vegetation;not-device-proof";
                if (singleSampleDiagnostic)
                    captureProfile += ";software-diagnostic-msaa=1;authored-policy-msaa=" +
                        Mathf.Min(source.msaaSampleCount, 2).ToString(CultureInfo.InvariantCulture) +
                        ";not-native-device-antialiasing";
                if (diagnosticAtlas > 0)
                    captureProfile += ";software-diagnostic-main-shadow-atlas=" + diagnosticAtlas.ToString(CultureInfo.InvariantCulture) +
                        ";authored-main-shadow-atlas=" + source.mainLightShadowmapResolution.ToString(CultureInfo.InvariantCulture) +
                        ";not-native-device-shadow-quality";
                if (disableTerrainInstancing && !useTerrainPreview)
                    captureProfile += ";software-diagnostic-terrain-instancing=off;native-terrain-material-unchanged;not-native-device-path";
                if (useTerrainPreview)
                    captureProfile += ";software-diagnostic-terrain-preview=existing-glcore;terrain-instancing=off" +
                        ";native-terrain-geometry-and-paint-preserved;terrain-lighting-normal-shadow-preview-limited" +
                        ";native-foliage-shaders-unchanged;not-android-appearance-proof";
                Debug.Log(string.Format(CultureInfo.InvariantCulture,
                    "AARIS_FOLIAGE_QA_PROFILE {0} actualGpu={1} msaa={2} shadows={3} cascades={4} atlas={5} renderScale={6} preservedWindZones={7}",
                    captureProfile, SystemInfo.graphicsDeviceName, emulatedPipeline.msaaSampleCount,
                    emulatedPipeline.shadowDistance, emulatedPipeline.shadowCascadeCount,
                    emulatedPipeline.mainLightShadowmapResolution, emulatedPipeline.renderScale, preservedWind.Count));
            }
            catch { RestoreCaptureProfile(); throw; }
        }

        // Exact BindExtraLayers logic from the repository's existing
        // Assets/AarisWorld/Editor/AarisGlcoreTerrainPreview.cs (63d3dedd).
        // Unity supplies layers 0-3; this binds the same controls/layers 4-9.
        // This preview changes terrain lighting, not height geometry or paint.
        static void BindExistingGlcoreExtraLayers(Material local, TerrainData data)
        {
            if (data == null) return;
            Texture2D[] controls = data.alphamapTextures;
            for (int i = 1; i < 3 && i < controls.Length; i++)
                if (controls[i] != null)
                    local.SetTexture("_Control" + i, controls[i]);
            TerrainLayer[] layers = data.terrainLayers;
            for (int i = 4; i < Mathf.Min(10, layers.Length); i++)
            {
                TerrainLayer layer = layers[i];
                if (layer == null || layer.diffuseTexture == null) continue;
                string property = "_Splat" + i;
                local.SetTexture(property, layer.diffuseTexture);
                float sx = Mathf.Max(0.01f, Mathf.Abs(layer.tileSize.x));
                float sy = Mathf.Max(0.01f, Mathf.Abs(layer.tileSize.y));
                local.SetTextureScale(property,
                    new Vector2(data.size.x / sx, data.size.z / sy));
                local.SetTextureOffset(property,
                    new Vector2(layer.tileOffset.x / sx, layer.tileOffset.y / sy));
            }
        }

        static void RestoreCaptureProfile()
        {
            if (!profileApplied) return;
            try
            {
                if (terrainProfileStates != null)
                    foreach (TerrainProfileState saved in terrainProfileStates)
                    {
                        if (saved.terrain != null)
                        {
                            saved.terrain.detailObjectDistance = saved.detailDistance;
                            saved.terrain.detailObjectDensity = saved.detailDensity;
                            saved.terrain.treeDistance = saved.treeDistance;
                            saved.terrain.treeBillboardDistance = saved.billboardDistance;
                            saved.terrain.treeMaximumFullLODCount = saved.fullLods;
                            saved.terrain.drawHeightmap = saved.drawHeightmap;
                            saved.terrain.drawTreesAndFoliage = saved.drawFoliage;
                            saved.terrain.drawInstanced = saved.drawInstanced;
                            if (saved.preview != null) saved.terrain.materialTemplate = saved.material;
                        }
                        if (saved.data != null) saved.data.wavingGrassStrength = saved.grassWind;
                    }
                if (windProfileStates != null)
                    foreach (WindProfileState saved in windProfileStates)
                    {
                        if (saved.zone == null) continue;
                        saved.zone.windMain = saved.main;
                        saved.zone.windTurbulence = saved.turbulence;
                        saved.zone.windPulseMagnitude = saved.pulseMagnitude;
                        saved.zone.windPulseFrequency = saved.pulseFrequency;
                    }
                QualitySettings.streamingMipmapsMemoryBudget = originalStreamingBudget;
                QualitySettings.streamingMipmapsMaxFileIORequests = originalStreamingFileRequests;
                QualitySettings.renderPipeline = originalQualityPipeline;
            }
            finally
            {
                if (terrainProfileStates != null)
                    foreach (TerrainProfileState saved in terrainProfileStates)
                        if (saved.preview != null) UnityEngine.Object.DestroyImmediate(saved.preview);
                if (emulatedPipeline != null) UnityEngine.Object.DestroyImmediate(emulatedPipeline);
                emulatedPipeline = null;
                originalQualityPipeline = null;
                terrainProfileStates = null;
                windProfileStates = null;
                profileApplied = false;
                captureProfile = "authored;no-device-emulation";
            }
        }

        static Terrain TerrainAt(Vector3 point)
        {
            return Terrain.activeTerrains.Single(t => point.x >= t.GetPosition().x &&
                point.z >= t.GetPosition().z && point.x < t.GetPosition().x + t.terrainData.size.x &&
                point.z < t.GetPosition().z + t.terrainData.size.z);
        }

        static float Height(Terrain tile, Vector3 point) => tile.SampleHeight(point) + tile.GetPosition().y;

        static float Slope(Terrain tile, Vector3 point)
        {
            Vector3 origin = tile.GetPosition();
            return tile.terrainData.GetSteepness((point.x - origin.x) / tile.terrainData.size.x,
                (point.z - origin.z) / tile.terrainData.size.z);
        }

        static void SetupCamera()
        {
            var owner = new GameObject("Temporary Aaris Foliage QA Camera") { hideFlags = HideFlags.HideAndDontSave };
            probeObjects.Add(owner);
            camera = owner.AddComponent<Camera>();
            camera.enabled = false;
            camera.nearClipPlane = .05f;
            camera.farClipPlane = 900f;
            camera.clearFlags = CameraClearFlags.Skybox;
            camera.allowHDR = true;
            camera.allowMSAA = true;
        }

        static void Position(Vector3 at, Vector3 target, float fieldOfView)
        {
            camera.transform.position = at;
            camera.transform.LookAt(target);
            camera.fieldOfView = fieldOfView;
        }

        static Color32[] Render(int width, int height, string name)
        {
            if (name != null && (name != Path.GetFileName(name) || name == "." || name == ".."))
                throw new InvalidOperationException("Frame name must be a plain filename");
            var frameWatch = name == null ? null : System.Diagnostics.Stopwatch.StartNew();
            if (name != null)
                Debug.Log(FormattableString.Invariant($"AARIS_FOLIAGE_FRAME_BEGIN name={name} width={width} height={height}"));
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            int samples = pipeline == null ? 1 : pipeline.msaaSampleCount;
            var descriptor = new RenderTextureDescriptor(width, height, RenderTextureFormat.ARGB32, 24)
            {
                msaaSamples = Mathf.Max(1, samples),
                sRGB = QualitySettings.activeColorSpace == ColorSpace.Linear,
                useMipMap = false, autoGenerateMips = false
            };
            descriptor.msaaSamples = Mathf.Max(1, SystemInfo.GetRenderTextureSupportedMSAASampleCount(descriptor));
            RenderTexture target = RenderTexture.GetTemporary(descriptor);
            RenderTexture previousTarget = camera.targetTexture;
            RenderTexture active = RenderTexture.active;
            Texture2D pixels = null;
            try
            {
                camera.targetTexture = target;
                double renderStarted = frameWatch == null ? 0d : frameWatch.Elapsed.TotalSeconds;
                camera.Render();
                double renderReturned = frameWatch == null ? 0d : frameWatch.Elapsed.TotalSeconds;
                // Match the repository's AarisWorldArtReview.Capture ownership:
                // rendering may import assets and unload unused native objects.
                // Allocate readback after rendering and retain native ownership
                // until this capture's finally block explicitly destroys it.
                pixels = new Texture2D(width, height, TextureFormat.RGB24, false)
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                pixels.Apply(false);
                double readbackReturned = frameWatch == null ? 0d : frameWatch.Elapsed.TotalSeconds;
                if (name != null)
                {
                    File.WriteAllBytes(Path.Combine(output, name + ".png"), pixels.EncodeToPNG());
                    var record = new CaptureRecord
                    {
                        utc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture), name = name,
                        context = captureContext, profile = captureProfile, unity = Application.unityVersion,
                        device = SystemInfo.graphicsDeviceName, backend = SystemInfo.graphicsDeviceType.ToString(),
                        pipeline = pipeline == null ? "none" : pipeline.name,
                        quality = QualitySettings.names[QualitySettings.GetQualityLevel()],
                        colourSpace = QualitySettings.activeColorSpace.ToString(),
                        position = camera.transform.position, forward = camera.transform.forward,
                        outputWidth = target.width, outputHeight = target.height,
                        cameraPixelWidth = camera.pixelWidth, cameraPixelHeight = camera.pixelHeight,
                        cameraScaledPixelWidth = camera.scaledPixelWidth, cameraScaledPixelHeight = camera.scaledPixelHeight,
                        requestedMsaa = samples, targetMsaa = target.antiAliasing,
                        renderScale = pipeline == null ? 1f : pipeline.renderScale,
                        shadowDistance = pipeline == null ? 0f : pipeline.shadowDistance,
                        shadowCascades = pipeline == null ? 0 : pipeline.shadowCascadeCount,
                        mainShadowAtlas = pipeline == null ? 0 : pipeline.mainLightShadowmapResolution,
                        additionalShadowAtlas = pipeline == null ? 0 : pipeline.additionalLightsShadowmapResolution,
                        streamingMipBudgetMb = QualitySettings.streamingMipmapsMemoryBudget,
                        streamingFileRequests = QualitySettings.streamingMipmapsMaxFileIORequests,
                        pipelineHdr = pipeline != null && pipeline.supportsHDR,
                        depthTexture = pipeline != null && pipeline.supportsCameraDepthTexture,
                        opaqueTexture = pipeline != null && pipeline.supportsCameraOpaqueTexture,
                        fieldOfView = camera.fieldOfView, nearPlane = camera.nearClipPlane, farPlane = camera.farClipPlane,
                        lodBias = QualitySettings.lodBias, maximumLodLevel = QualitySettings.maximumLODLevel,
                        textureMipmapLimit = QualitySettings.globalTextureMipmapLimit,
                        hdr = camera.allowHDR, allowMsaa = camera.allowMSAA,
                        terrains = Terrain.activeTerrains.Select(t => new TerrainCaptureRecord
                        {
                            material = t.materialTemplate == null ? "none" : t.materialTemplate.name,
                            shader = t.materialTemplate == null || t.materialTemplate.shader == null ? "none" : t.materialTemplate.shader.name,
                            name = t.name, treeDistance = t.treeDistance, billboardDistance = t.treeBillboardDistance,
                            detailDistance = t.detailObjectDistance, detailDensity = t.detailObjectDensity,
                            maximumFullLodCount = t.treeMaximumFullLODCount,
                            grassWind = t.terrainData == null ? 0f : t.terrainData.wavingGrassStrength,
                            drawHeightmap = t.drawHeightmap, drawFoliage = t.drawTreesAndFoliage,
                            drawInstanced = t.drawInstanced
                        }).ToArray()
                    };
                    File.AppendAllText(Path.Combine(output, "capture-metadata.jsonl"), JsonUtility.ToJson(record) + "\n");
                    // Capture wall time includes GPU readback and file output;
                    // it is not a handset or live gameplay frame-time result.
                    Debug.Log(FormattableString.Invariant($"AARIS_FOLIAGE_FRAME_END name={name} width={width} height={height} seconds={frameWatch.Elapsed.TotalSeconds:F3} camera_call_seconds={renderReturned - renderStarted:F3} readback_seconds={readbackReturned - renderReturned:F3}"));
                }
                return pixels.GetPixels32();
            }
            finally
            {
                camera.targetTexture = previousTarget;
                RenderTexture.active = active;
                RenderTexture.ReleaseTemporary(target);
                if (pixels != null) UnityEngine.Object.DestroyImmediate(pixels);
            }
        }

        static void View(string name, Vector3 at, Vector3 target, float fieldOfView)
        {
            Position(at, target, fieldOfView);
            Render(1280, 720, name);
            Debug.Log("AARIS_FOLIAGE_FRAME " + name);
        }

        static GameObject MakeActor(Vector3 root)
        {
            var prefab = Resources.Load<GameObject>(Player);
            var pose = Resources.Load<AnimationClip>(Crouch);
            var avatar = Resources.Load<Avatar>(AvatarPath);
            if (prefab == null || avatar == null || !avatar.isHuman || pose == null || !pose.humanMotion)
                throw new InvalidOperationException("Actual imported crouch rig unavailable");
            GameObject actor = UnityEngine.Object.Instantiate(prefab);
            actor.hideFlags = HideFlags.HideAndDontSave;
            probeObjects.Add(actor);
            var animator = actor.GetComponentInChildren<Animator>() ?? actor.AddComponent<Animator>();
            animator.avatar = avatar;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            var renderers = actor.GetComponentsInChildren<SkinnedMeshRenderer>();
            if (renderers.Length == 0) throw new InvalidOperationException("No actor skin");
            Bounds bounds = renderers[0].bounds;
            foreach (var skin in renderers) { skin.updateWhenOffscreen = true; bounds.Encapsulate(skin.bounds); }
            if (!float.IsFinite(bounds.size.y) || bounds.size.y <= .1f)
                throw new InvalidOperationException("Actual imported actor has invalid bounds");
            actor.transform.localScale *= 1.78f / bounds.size.y;
            actor.transform.position = root;
            PlayableGraph graph = PlayableGraph.Create("AarisCrouchQA");
            actorGraphs.Add(graph);
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var clip = AnimationClipPlayable.Create(graph, pose);
            AnimationPlayableOutput.Create(graph, "AarisCrouch", animator).SetSourcePlayable(clip);
            graph.Play(); clip.SetTime(pose.length * .42f); graph.Evaluate(0f);
            float floor = float.PositiveInfinity, head = float.NegativeInfinity;
            foreach (var skin in renderers)
            {
                var mesh = new Mesh();
                try
                {
                    skin.BakeMesh(mesh);
                    foreach (Vector3 vertex in mesh.vertices)
                    {
                        float y = skin.transform.TransformPoint(vertex).y;
                        floor = Mathf.Min(floor, y); head = Mathf.Max(head, y);
                    }
                }
                finally { UnityEngine.Object.DestroyImmediate(mesh); }
            }
            if (!float.IsFinite(floor) || !float.IsFinite(head))
                throw new InvalidOperationException("Crouch animation produced no finite vertices");
            actor.transform.position += Vector3.up * (root.y - floor + .01f);
            Debug.Log("AARIS_CROUCH_POSE_HEIGHT=" + (head - floor).ToString("F3", CultureInfo.InvariantCulture));
            foreach (var node in actor.GetComponentsInChildren<Transform>()) node.gameObject.layer = ActorLayer;
            return actor;
        }

        static void ReleaseActorGraphs()
        {
            foreach (PlayableGraph graph in actorGraphs)
                if (graph.IsValid()) graph.Destroy();
            actorGraphs.Clear();
        }

        static void CleanupProbe()
        {
            ReleaseActorGraphs();
            RestoreCaptureProfile();
            for (int i = probeObjects.Count - 1; i >= 0; i--)
                if (probeObjects[i] != null) UnityEngine.Object.DestroyImmediate(probeObjects[i]);
            probeObjects.Clear();
            camera = null;
            if (previousSceneSetup != null)
            {
                SceneSetup[] restore = previousSceneSetup;
                previousSceneSetup = null;
                EditorSceneManager.RestoreSceneManagerSetup(restore);
            }
        }

        static bool IsActor(Color32 pixel) => pixel.r > 170 && pixel.b > 170 && pixel.g < 80;

        static Vector3 Direction(int degrees)
        {
            float radians = degrees * Mathf.Deg2Rad;
            return new Vector3(Mathf.Cos(radians), 0f, Mathf.Sin(radians));
        }
    }
}
#endif
