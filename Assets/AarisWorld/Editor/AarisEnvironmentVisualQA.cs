#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>Finite native saved-world captures. Never saves source assets or changes quality settings.</summary>
    [InitializeOnLoad]
    public static class AarisEnvironmentVisualQA
    {
        const string MainScene = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string ChunkFolder = "Assets/AarisWorld/Scenes/Chunks";
        const string Folder = "/tmp/aaris-environment-visual";
        const int Width = 960, Height = 540;
        const string CaptureProfile = "software-reference-v1";
        const int CaptureTargetSamples = 1;
        static bool busy;
        static double nextPoll;
        static Report report;
        static string phaseDirectory;
        static readonly List<Scene> added = new List<Scene>();
        static readonly List<GameObject> activated = new List<GameObject>();
        static readonly Dictionary<Renderer, bool> hidden = new Dictionary<Renderer, bool>();
        static readonly Dictionary<string, string> sources = new Dictionary<string, string>(StringComparer.Ordinal);
        static readonly List<string> errors = new List<string>();

        [Serializable] sealed class Request { public string phase, captureProfile; public int targetSamples; }
        [Serializable] public sealed class Shot
        {
            public string id, subject, stage;
            public Vector3 position, target;
            public float fieldOfView = 58f;
            public float farClipPlane;
        }
        [Serializable] public sealed class Plan
        {
            public int schema, targetSamples;
            public string captureProfile, postAntialiasing;
            public bool cameraHDR, cameraMSAA, postProcessing;
            public Settings authoredSettings;
            public Shot[] shots;
            public int width = Width, height = Height;
        }
        [Serializable] public sealed class MaterialInfo
        {
            public string path, name, shader, shaderPath, baseMap, normalMap;
            public bool instancing, supported;
            public Vector2 baseMapScale;
            public Color baseColor;
            public string[] keywords;
        }
        [Serializable] public sealed class TerrainInfo
        {
            public string name, data, material, shader;
            public Vector3 origin, size;
            public bool drawInstanced;
            public int treeCount, detailResolution;
            public int alphaWidth, alphaHeight, alphaChannels;
            public float maximumByteQuantizationError;
            public int pixelsWhoseRoundedBytesDoNotSumTo255, minimumRoundedByteSum, maximumRoundedByteSum;
            public string[] alphaTextureFormats, alphaTextureGraphicsFormats;
            public float treeDistance, billboardDistance, detailDistance;
            public LayerInfo[] layers;
            public AlphaChannelInfo[] alphaChannelStatistics;
            public AlphaGroupInfo[] alphaGroupStatistics;
        }
        [Serializable] public sealed class AlphaChannelInfo
        {
            public int index, nonzeroPixels, occupiedPixels;
            public float mean, minimum, maximum;
        }
        [Serializable] public sealed class AlphaGroupInfo
        {
            public int index, firstLayer, layerCount, occupiedPixels;
            public float meanMass, minimumMass, maximumMass, occupancyThreshold = .005f;
            public int minimumRoundedByteMass, maximumRoundedByteMass;
        }
        [Serializable] public sealed class LayerInfo
        {
            public string path, guid, diffuse, normal, mask;
            public int index;
            public bool missing;
            public Vector2 tileSize, tileOffset;
            public float normalScale, smoothness;
            public Vector4 diffuseRemapMin, diffuseRemapMax;
            public Color shaderLinearPigment;
            public bool pigmentSampled;
        }
        [Serializable] public sealed class FamilyInfo
        {
            public string kind, path, name, texture;
            public int instances, lods;
            public MaterialInfo[] materials;
        }
        [Serializable] public sealed class RendererInfo
        {
            public string name, hierarchy, scene, mesh;
            public bool enabled, active, castsShadows;
            public Vector3 center, size;
            public MaterialInfo[] materials;
        }
        [Serializable] public sealed class Settings
        {
            public string gpu, graphicsApi, quality, pipeline, sun, colorSpace;
            public int qualityIndex, msaa, cascades, shadowAtlas;
            public float renderScale, shadowDistance, lodBias, sunIntensity;
            public bool hdr, softShadows, fog;
            public Color fogColor, ambientSky;
        }
        [Serializable] public sealed class Frame
        {
            public Shot camera;
            public string file, sha256, validation;
            public int pngBytes;
            public float luminanceDeviation, magentaFraction, blackFraction, whiteFraction;
            public long drawCalls, batches, setPassCalls, triangles, vertices;
            public string counterScope = "Global Editor counters after one diagnostic render, without a warmup pass; may include other Editor views or a prior frame. No GPU timing, device performance or Android FPS claim.";
            public Settings before, after;
            public bool settingsUnchanged, cameraHDR, cameraMSAA;
            public bool postProcessing;
            public int targetMSAA;
            public string targetFormat, postAntialiasing;
            public string captureProfile, cameraConfiguration, renderStartedUtc, renderFinishedUtc, readbackFinishedUtc;
            public int renderCount, warmupRenders, cullingMask;
        }
        [Serializable] public sealed class Report
        {
            public string phase, status, reason, run, outputDirectory, activeShot, unity, startedUtc, finishedUtc;
            public string activeOperation, lastProgressUtc;
            public string captureProfile;
            public int targetSamples;
            public string scope = "Genuine native saved-scene software-reference-v1 images: fresh camera, one render, single-sample sRGB display target, HDR camera lighting allowed. Authored URP quality, native lights, materials and terrain remain unchanged. Main fallback first then native additive detail. No Play Mode, 100-bot workload, device antialiasing/performance/FPS/thermal certification. Wind time is unfrozen; fixed-camera A/B is qualitative.";
            public int terrainTiles, detailScenes, completedFrames;
            public bool sourceSceneBytesUnchanged, temporaryStateRestored;
            public Settings settings;
            public TerrainInfo[] terrains;
            public FamilyInfo[] vegetation;
            public RendererInfo[] roads;
            public MaterialInfo[] worldMaterials;
            public Frame[] frames;
            public Frame activeFrame;
            public string[] observedErrors;
            public string[] sourceScenePaths;
        }

        static AarisEnvironmentVisualQA() { EditorApplication.update += Poll; }

        static void Poll()
        {
            if (busy || EditorApplication.isCompiling || EditorApplication.isUpdating ||
                EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.timeSinceStartup < nextPoll) return;
            nextPoll = EditorApplication.timeSinceStartup + 1;
            string requestPath = Folder + "/request.json";
            if (!File.Exists(requestPath)) return;
            Report previousReport = report;
            Request request = null;
            string requestStartedUtc = DateTime.UtcNow.ToString("O");
            try
            {
                string payload = File.ReadAllText(requestPath);
                File.Delete(requestPath);
                request = JsonUtility.FromJson<Request>(payload);
                Need(request != null && (string.IsNullOrEmpty(request.captureProfile) || request.captureProfile == CaptureProfile) &&
                    (request.targetSamples == 0 || request.targetSamples == CaptureTargetSamples), "UNSUPPORTED_CAPTURE_PROFILE");
                RunCore(request != null ? request.phase : null);
            }
            catch (Exception exception)
            {
                // RunCore writes its own failure evidence once a run starts. A rejected request
                // needs a fresh global status but must not overwrite prior phase/run evidence.
                if (ReferenceEquals(report, previousReport))
                {
                    var failure = new Report { phase = request != null ? request.phase : "request", status = "failed",
                        run = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ"), unity = Application.unityVersion,
                        startedUtc = requestStartedUtc, finishedUtc = DateTime.UtcNow.ToString("O"),
                        reason = "REQUEST_REJECTED: " + exception.GetType().Name + ": " + exception.Message,
                        scope = "Rejected one-shot capture request; no capture run began. Existing phase camera plans, images and completed run reports are preserved." };
                    Directory.CreateDirectory(Folder);
                    File.WriteAllText(Folder + "/status.json", JsonUtility.ToJson(failure, true));
                }
                Debug.LogError("AARIS_ENVIRONMENT_VISUAL_FAILED " + exception.Message);
            }
        }

        // Synchronous command-line entry: -executeMethod ...Run -aarisEnvironmentPhase before|after -quit.
        public static void Run()
        {
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "-aarisEnvironmentPhase");
            Need(index >= 0 && index + 1 < args.Length, "EXPLICIT_BEFORE_OR_AFTER_PHASE_REQUIRED");
            int profileIndex = Array.IndexOf(args, "-aarisEnvironmentProfile");
            Need(profileIndex < 0 || (profileIndex + 1 < args.Length && args[profileIndex + 1] == CaptureProfile), "UNSUPPORTED_CAPTURE_PROFILE");
            RunCore(args[index + 1]);
        }

        // Independent read-only inventory for the existing command bridge; no camera rendering.
        public static void InventorySavedWorld()
        {
            Need(!busy && !EditorApplication.isPlayingOrWillChangePlaymode &&
                !EditorApplication.isCompiling && !EditorApplication.isUpdating, "EDITOR_BUSY");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                Need(!SceneManager.GetSceneAt(i).isDirty, "UNSAVED_SCENE_PRESERVED");
            busy = true; errors.Clear();
            report = new Report { phase = "inventory", status = "loading", unity = Application.unityVersion,
                startedUtc = DateTime.UtcNow.ToString("O"), outputDirectory = Folder,
                scope = "Read-only native saved-Main inventory; no Camera.Render, Play Mode or source saves. Layer pigments use 32x32 linear texture readbacks only when real graphics and Linear color space are available. No performance/FPS claim." };
            Application.logMessageReceived += OnLog;
            try
            {
                AarisWorldArtReview.PrepareSavedMainForReview();
                string before = HashFile(MainScene);
                Need(Terrain.activeTerrains.Length == 4, "FOUR_NATIVE_TERRAIN_TILES_REQUIRED");
                report.terrainTiles = Terrain.activeTerrains.Length; report.settings = CurrentSettings();
                Inventory();
                report.sourceSceneBytesUnchanged = HashFile(MainScene) == before;
                report.sourceScenePaths = new[] { MainScene }; report.temporaryStateRestored = true;
                Need(report.sourceSceneBytesUnchanged && errors.Count == 0, "INVENTORY_SOURCE_CHANGE_OR_UNITY_ERROR");
                report.status = "passed"; report.reason = "SAVED_NATIVE_WORLD_INVENTORIED_WITHOUT_CAMERA_RENDER";
            }
            catch (Exception exception) { report.status = "failed"; report.reason = exception.GetType().Name + ": " + exception.Message; throw; }
            finally
            {
                report.observedErrors = errors.ToArray(); report.finishedUtc = DateTime.UtcNow.ToString("O");
                Directory.CreateDirectory(Folder); File.WriteAllText(Folder + "/inventory.json", JsonUtility.ToJson(report, true));
                Application.logMessageReceived -= OnLog; busy = false;
            }
            Debug.Log("AARIS_ENVIRONMENT_INVENTORY_PASS " + Folder + "/inventory.json");
        }

        static void RunCore(string phase)
        {
            Need(phase == "before" || phase == "after", "INVALID_CAPTURE_PHASE");
            Need(!busy && !EditorApplication.isPlayingOrWillChangePlaymode &&
                !EditorApplication.isCompiling && !EditorApplication.isUpdating, "EDITOR_BUSY");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                Need(!SceneManager.GetSceneAt(i).isDirty, "UNSAVED_SCENE_PRESERVED");
            Need(SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "REAL_GRAPHICS_DEVICE_REQUIRED");
            busy = true; added.Clear(); activated.Clear(); hidden.Clear(); sources.Clear(); errors.Clear();
            var frames = new List<Frame>();
            string run = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ");
            phaseDirectory = Folder + "/" + phase;
            report = new Report { phase = phase, status = "loading", run = run,
                captureProfile = CaptureProfile, targetSamples = CaptureTargetSamples,
                unity = Application.unityVersion, startedUtc = DateTime.UtcNow.ToString("O"),
                outputDirectory = phaseDirectory + "/" + run };
            Directory.CreateDirectory(report.outputDirectory);
            Application.logMessageReceived += OnLog;
            try
            {
                Write();
                // Same guarded cold-start path as the existing world review; closes expensive SceneViews.
                AarisWorldArtReview.PrepareSavedMainForReview();
                Scene main = SceneManager.GetSceneByPath(MainScene);
                sources.Add(MainScene, HashFile(MainScene));
                Need(Terrain.activeTerrains.Length == 4, "FOUR_NATIVE_TERRAIN_TILES_REQUIRED");
                report.terrainTiles = Terrain.activeTerrains.Length;
                report.settings = CurrentSettings();
                Plan plan;
                string planPath = Folder + "/before/camera-plan.json";
                if (phase == "after")
                {
                    Need(File.Exists(planPath), "MATCHED_BEFORE_CAMERA_PLAN_REQUIRED");
                    plan = JsonUtility.FromJson<Plan>(File.ReadAllText(planPath));
                    Need(plan != null && plan.schema == 2 && plan.captureProfile == CaptureProfile &&
                        plan.targetSamples == CaptureTargetSamples && plan.cameraHDR && plan.cameraMSAA &&
                        !plan.postProcessing && plan.postAntialiasing == "None" && plan.authoredSettings != null &&
                        JsonUtility.ToJson(plan.authoredSettings) == JsonUtility.ToJson(report.settings) &&
                        plan.width == Width && plan.height == Height &&
                        plan.shots != null && plan.shots.Length == 5 && plan.shots.All(s => s.farClipPlane >= 100f),
                        "BASELINE_CAPTURE_PROFILE_OR_AUTHORED_SETTINGS_MISMATCH");
                }
                else
                {
                    plan = MakePlan(main);
                    File.WriteAllText(planPath, JsonUtility.ToJson(plan, true));
                }
                File.WriteAllText(report.outputDirectory + "/camera-plan.json", JsonUtility.ToJson(plan, true));
                report.status = "capturing";
                Inventory(); Write();
                // Deliberately preserve the shipped Main fallback for the first image.
                Take(plan.shots[0], frames);
                LoadDetails(main);
                Inventory(); Write();
                for (int i = 1; i < plan.shots.Length; i++) Take(plan.shots[i], frames);
                bool valid = frames.All(f => f.validation == "valid" && f.settingsUnchanged);
                Need(valid && errors.Count == 0, "INVALID_FRAME_SETTINGS_CHANGE_OR_UNITY_ERROR");
                report.status = "passed";
                report.reason = "NATIVE_FIXED_CAMERA_FRAMES_CAPTURED_REQUIRES_VISUAL_REVIEW";
            }
            catch (Exception exception)
            {
                report.status = "failed"; report.reason = exception.GetType().Name + ": " + exception.Message;
                throw;
            }
            finally
            {
                bool restored = true;
                foreach (var entry in hidden) if (entry.Key != null) entry.Key.enabled = entry.Value;
                for (int i = activated.Count - 1; i >= 0; i--) if (activated[i] != null) activated[i].SetActive(false);
                for (int i = added.Count - 1; i >= 0; i--)
                {
                    Scene scene = added[i];
                    if (!scene.IsValid() || !scene.isLoaded) continue;
                    if (scene.isDirty || !EditorSceneManager.CloseScene(scene, true)) restored = false;
                }
                report.temporaryStateRestored = restored;
                report.sourceSceneBytesUnchanged = sources.All(pair => File.Exists(pair.Key) && HashFile(pair.Key) == pair.Value);
                report.sourceScenePaths = sources.Keys.OrderBy(p => p, StringComparer.Ordinal).ToArray();
                if (!restored || !report.sourceSceneBytesUnchanged)
                { report.status = "failed"; report.reason = "SOURCE_OR_TEMPORARY_STATE_RESTORATION_FAILED"; }
                report.frames = frames.ToArray(); report.observedErrors = errors.ToArray();
                report.finishedUtc = DateTime.UtcNow.ToString("O"); Write();
                Application.logMessageReceived -= OnLog; busy = false;
            }
            Need(report.status == "passed", report.reason);
            Debug.Log("AARIS_ENVIRONMENT_VISUAL_PASS " + report.outputDirectory);
        }

        static Plan MakePlan(Scene main)
        {
            Transform cover = main.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Transform>(true))
                .Where(t => t.name.StartsWith("__AarisPersistentCover_", StringComparison.Ordinal) &&
                    t.TryGetComponent<MeshCollider>(out var collider) && collider != null && collider.sharedMesh != null)
                .OrderBy(t => t.name.Contains("ValleySettlement_") ? 0 : t.name.Contains("OldVillage_") ? 1 : 2)
                .ThenBy(t => t.name, StringComparer.Ordinal).FirstOrDefault();
            Need(cover != null, "SAVED_RESIDENTIAL_COVER_REQUIRED_FOR_TOWN_CAMERA");
            Need(cover.TryGetComponent<MeshCollider>(out var coverCollider) && coverCollider != null, "PERSISTENT_COVER_COLLIDER_REQUIRED");
            Bounds bounds = WorldBounds(cover, coverCollider.sharedMesh.bounds);
            float distance = Mathf.Max(21f, Mathf.Max(bounds.size.x, bounds.size.z) * 1.65f, bounds.size.y * 2f);
            Vector3 townEye = bounds.center + Quaternion.Euler(0, cover.eulerAngles.y, 0) *
                new Vector3(.72f, .30f, -1f).normalized * distance;
            townEye.y = Mathf.Max(townEye.y, Ground(townEye) + 2.4f);
            Vector3 root = new Vector3(417.577f, 0, -350.023f); root.y = Ground(root);
            string subject = cover.name.Substring("__AarisPersistentCover_".Length);
            return new Plan { schema = 2, captureProfile = CaptureProfile, targetSamples = CaptureTargetSamples,
                cameraHDR = true, cameraMSAA = true, postProcessing = false, postAntialiasing = "None",
                authoredSettings = CurrentSettings(), shots = new[] {
                new Shot { id = "town-main-fallback", stage = "Main saved fallback only", subject = subject,
                    position = townEye, target = bounds.center, fieldOfView = 64f, farClipPlane = 200f },
                new Shot { id = "native-tree-leaf", stage = "Native additive detail", subject = "native tree at 417.577,-350.023",
                    position = root + new Vector3(4f, 14.2f, -8f), target = root + Vector3.up * 12.6f, fieldOfView = 50f, farClipPlane = 140f },
                new Shot { id = "native-tree-root", stage = "Native additive detail", subject = "native root and ground",
                    position = root + new Vector3(2.2f, 1.2f, -3.2f), target = root + Vector3.up * .26f, fieldOfView = 57f, farClipPlane = 140f },
                new Shot { id = "forest-field-wide", stage = "Native additive detail", subject = "native forest, hills and ground",
                    position = root + new Vector3(-46f, 33f, -61f), target = root + Vector3.up * 8f, fieldOfView = 62f, farClipPlane = 1000f },
                new Shot { id = "town-native-detail", stage = "Native additive detail; duplicate fallbacks hidden", subject = subject,
                    position = townEye, target = bounds.center, fieldOfView = 64f, farClipPlane = 200f }
            }};
        }

        static void LoadDetails(Scene main)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            string[] paths = Directory.GetFiles(ChunkFolder, "Aaris_*_Detail.unity").OrderBy(p => p, StringComparer.Ordinal).ToArray();
            Need(paths.Length > 0 && paths.Length <= 32, "NATIVE_DETAIL_SCENES_REQUIRED");
            foreach (string raw in paths)
            {
                string path = raw.Replace('\\', '/'); sources.Add(path, HashFile(path));
                Scene detail = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive); added.Add(detail);
                foreach (GameObject root in detail.GetRootGameObjects())
                    if (root.TryGetComponent<AarisChunkVisualStage>(out var stage))
                    {
                        SerializedProperty list = new SerializedObject(stage).FindProperty("visualRoots");
                        Need(list != null && list.isArray, "STAGED_VISUAL_LIST_REQUIRED");
                        for (int i = 0; i < list.arraySize; i++)
                        {
                            var visual = list.GetArrayElementAtIndex(i).objectReferenceValue as GameObject;
                            Need(visual != null && visual.scene == detail && visual.transform.parent == null, "INVALID_STAGED_VISUAL");
                            if (!visual.activeSelf) { activated.Add(visual); visual.SetActive(true); }
                        }
                    }
                foreach (GameObject root in detail.GetRootGameObjects()) if (root.activeInHierarchy) names.Add(root.name);
            }
            report.detailScenes = paths.Length;
            foreach (GameObject root in main.GetRootGameObjects())
            {
                foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
                {
                    const string prefix = "__AarisFarSilhouette_";
                    if (child.name.StartsWith(prefix, StringComparison.Ordinal) && names.Contains(child.name.Substring(prefix.Length)))
                        foreach (Renderer renderer in child.GetComponentsInChildren<Renderer>(true)) Hide(renderer);
                }
                foreach (var group in root.GetComponentsInChildren<AarisChunkHlodGroup>(true))
                {
                    var serialized = new SerializedObject(group); var members = serialized.FindProperty("members");
                    bool covered = members != null && members.isArray && members.arraySize > 0;
                    for (int i = 0; covered && i < members.arraySize; i++)
                    {
                        Object member = members.GetArrayElementAtIndex(i).objectReferenceValue;
                        var name = member != null ? new SerializedObject(member).FindProperty("stagedVisualName") : null;
                        covered = name != null && names.Contains(name.stringValue);
                    }
                    if (covered) Hide(serialized.FindProperty("proxy")?.objectReferenceValue as Renderer);
                }
            }
            SceneManager.SetActiveScene(main);
        }

        static void Inventory()
        {
            var families = new Dictionary<string, FamilyInfo>(StringComparer.Ordinal);
            var pigments = new Dictionary<Texture2D, Color>();
            var tiles = new List<TerrainInfo>();
            Terrain[] terrains = Terrain.activeTerrains.OrderBy(t => t.name, StringComparer.Ordinal).ToArray();
            // Finish and persist all four tile records before inspecting optional prefab components.
            foreach (Terrain terrain in terrains)
            {
                TerrainData data = terrain.terrainData;
                Need(data != null, "NATIVE_TERRAIN_DATA_REQUIRED");
                Material template = terrain.materialTemplate; Shader terrainShader = template != null ? template.shader : null;
                var tile = new TerrainInfo { name = terrain.name, data = AssetDatabase.GetAssetPath(data),
                    origin = terrain.transform.position, size = data.size, drawInstanced = terrain.drawInstanced,
                    material = AssetDatabase.GetAssetPath(template), shader = terrainShader != null ? terrainShader.name : "unassigned",
                    treeCount = data.treeInstanceCount, detailResolution = data.detailResolution, treeDistance = terrain.treeDistance,
                    billboardDistance = terrain.treeBillboardDistance, detailDistance = terrain.detailObjectDistance,
                    layers = data.terrainLayers.Select((l, index) => Layer(l, pigments, index)).ToArray() };
                AlphaStatistics(tile, data); tiles.Add(tile);
                report.terrains = tiles.ToArray(); PersistInventoryProgress();
            }
            foreach (Terrain terrain in terrains)
            {
                TerrainData data = terrain.terrainData;
                int[] counts = new int[data.treePrototypes.Length];
                foreach (TreeInstance tree in data.treeInstances) if (tree.prototypeIndex >= 0 && tree.prototypeIndex < counts.Length) counts[tree.prototypeIndex]++;
                for (int i = 0; i < counts.Length; i++) AddFamily(families, "tree", data.treePrototypes[i].prefab, null, counts[i]);
                foreach (DetailPrototype detail in data.detailPrototypes)
                    AddFamily(families, "terrain-detail", detail.prototype, detail.prototypeTexture, -1);
                report.vegetation = families.Values.OrderBy(f => f.path, StringComparer.Ordinal).ToArray();
            }
            PersistInventoryProgress();
            Renderer[] renderers = LoadedRoots().SelectMany(root => root.GetComponentsInChildren<Renderer>(true)).ToArray();
            report.roads = renderers.Where(r => Hierarchy(r.transform).Contains("RoadNetwork") ||
                r.sharedMaterials.Any(m => m != null && (m.name.IndexOf("Asphalt", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    m.name.StartsWith("Road", StringComparison.Ordinal)))).Select(r => new RendererInfo {
                        name = r.name, hierarchy = Hierarchy(r.transform), scene = r.gameObject.scene.path,
                        mesh = AssetDatabase.GetAssetPath(RendererMesh(r)), enabled = r.enabled,
                        active = r.gameObject.activeInHierarchy, castsShadows = r.shadowCastingMode != ShadowCastingMode.Off,
                        center = r.bounds.center, size = r.bounds.size,
                        materials = r.sharedMaterials.Where(m => m != null).Select(Material).ToArray() }).ToArray();
            report.worldMaterials = renderers.SelectMany(r => r.sharedMaterials).Where(m => m != null).Distinct()
                .OrderBy(m => AssetDatabase.GetAssetPath(m), StringComparer.Ordinal).Select(Material).ToArray();
        }

        static void PersistInventoryProgress()
        {
            report.lastProgressUtc = DateTime.UtcNow.ToString("O");
            if (report.phase == "inventory")
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(Folder + "/inventory.json", JsonUtility.ToJson(report, true));
            }
            else Write();
        }

        static Mesh RendererMesh(Renderer renderer)
        {
            return renderer != null && renderer.TryGetComponent<MeshFilter>(out var filter) && filter != null ? filter.sharedMesh : null;
        }

        static void AlphaStatistics(TerrainInfo tile, TerrainData data)
        {
            float[,,] weights = data.GetAlphamaps(0, 0, data.alphamapWidth, data.alphamapHeight);
            tile.alphaHeight = weights.GetLength(0); tile.alphaWidth = weights.GetLength(1); tile.alphaChannels = weights.GetLength(2);
            Texture2D[] controls = data.alphamapTextures;
            tile.alphaTextureFormats = controls.Select(texture => texture != null ? texture.format.ToString() : "missing").ToArray();
            tile.alphaTextureGraphicsFormats = controls.Select(texture => texture != null ? texture.graphicsFormat.ToString() : "missing").ToArray();
            tile.minimumRoundedByteSum = int.MaxValue; tile.maximumRoundedByteSum = int.MinValue;
            int count = tile.alphaWidth * tile.alphaHeight;
            tile.alphaChannelStatistics = Enumerable.Range(0, tile.alphaChannels)
                .Select(index => new AlphaChannelInfo { index = index, minimum = float.PositiveInfinity, maximum = float.NegativeInfinity }).ToArray();
            tile.alphaGroupStatistics = Enumerable.Range(0, (tile.alphaChannels + 3) / 4)
                .Select(index => new AlphaGroupInfo { index = index, firstLayer = index * 4, layerCount = Math.Min(4, tile.alphaChannels - index * 4),
                    minimumMass = float.PositiveInfinity, maximumMass = float.NegativeInfinity,
                    minimumRoundedByteMass = int.MaxValue, maximumRoundedByteMass = int.MinValue }).ToArray();
            var sums = new double[tile.alphaChannels]; var groupSums = new double[tile.alphaGroupStatistics.Length];
            for (int y = 0; y < tile.alphaHeight; y++) for (int x = 0; x < tile.alphaWidth; x++)
            {
                int pixelByteSum = 0;
                for (int group = 0; group < tile.alphaGroupStatistics.Length; group++)
                {
                    AlphaGroupInfo g = tile.alphaGroupStatistics[group]; float mass = 0; int groupByteSum = 0;
                    for (int layer = g.firstLayer; layer < g.firstLayer + g.layerCount; layer++)
                    {
                        float weight = weights[y, x, layer]; AlphaChannelInfo channel = tile.alphaChannelStatistics[layer];
                        sums[layer] += weight; mass += weight;
                        int quantized = Mathf.RoundToInt(weight * 255f); groupByteSum += quantized;
                        tile.maximumByteQuantizationError = Mathf.Max(tile.maximumByteQuantizationError, Mathf.Abs(weight - quantized / 255f));
                        channel.minimum = Mathf.Min(channel.minimum, weight); channel.maximum = Mathf.Max(channel.maximum, weight);
                        if (weight > 0) channel.nonzeroPixels++; if (weight > .005f) channel.occupiedPixels++;
                    }
                    groupSums[group] += mass; g.minimumMass = Mathf.Min(g.minimumMass, mass); g.maximumMass = Mathf.Max(g.maximumMass, mass);
                    g.minimumRoundedByteMass = Math.Min(g.minimumRoundedByteMass, groupByteSum);
                    g.maximumRoundedByteMass = Math.Max(g.maximumRoundedByteMass, groupByteSum); pixelByteSum += groupByteSum;
                    if (mass > g.occupancyThreshold) g.occupiedPixels++;
                }
                tile.minimumRoundedByteSum = Math.Min(tile.minimumRoundedByteSum, pixelByteSum);
                tile.maximumRoundedByteSum = Math.Max(tile.maximumRoundedByteSum, pixelByteSum);
                if (pixelByteSum != 255) tile.pixelsWhoseRoundedBytesDoNotSumTo255++;
            }
            for (int i = 0; i < sums.Length; i++) tile.alphaChannelStatistics[i].mean = (float)(sums[i] / count);
            for (int i = 0; i < groupSums.Length; i++) tile.alphaGroupStatistics[i].meanMass = (float)(groupSums[i] / count);
        }

        static LayerInfo Layer(TerrainLayer layer, Dictionary<Texture2D, Color> cache, int index)
        {
            if (layer == null) return new LayerInfo { index = index, missing = true, path = "", guid = "" };
            string path = AssetDatabase.GetAssetPath(layer);
            var result = new LayerInfo { index = index, path = path, guid = AssetDatabase.AssetPathToGUID(path), diffuse = AssetDatabase.GetAssetPath(layer.diffuseTexture),
                normal = AssetDatabase.GetAssetPath(layer.normalMapTexture), mask = AssetDatabase.GetAssetPath(layer.maskMapTexture),
                tileSize = layer.tileSize, tileOffset = layer.tileOffset, normalScale = layer.normalScale, smoothness = layer.smoothness,
                diffuseRemapMin = layer.diffuseRemapMin, diffuseRemapMax = layer.diffuseRemapMax };
            if (layer.diffuseTexture == null || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null ||
                QualitySettings.activeColorSpace != ColorSpace.Linear) return result;
            if (!cache.TryGetValue(layer.diffuseTexture, out Color average))
            {
                RenderTexture previous = RenderTexture.active; bool previousSrgb = GL.sRGBWrite;
                RenderTexture target = RenderTexture.GetTemporary(32, 32, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                Texture2D pixels = null;
                try
                {
                    GL.sRGBWrite = false; Graphics.Blit(layer.diffuseTexture, target); RenderTexture.active = target;
                    pixels = new Texture2D(32, 32, TextureFormat.RGB24, false, true) { hideFlags = HideFlags.HideAndDontSave };
                    pixels.ReadPixels(new Rect(0, 0, 32, 32), 0, 0, false); pixels.Apply(false);
                    Color[] colors = pixels.GetPixels(); average = Color.clear;
                    foreach (Color color in colors) average += color;
                    average /= colors.Length; average.a = 1; cache.Add(layer.diffuseTexture, average);
                }
                finally
                {
                    GL.sRGBWrite = previousSrgb; RenderTexture.active = previous;
                    if (pixels != null) Object.DestroyImmediate(pixels); RenderTexture.ReleaseTemporary(target);
                }
            }
            Vector4 scale = layer.diffuseRemapMax - layer.diffuseRemapMin;
            result.shaderLinearPigment = new Color(average.r * scale.x, average.g * scale.y, average.b * scale.z, 1);
            result.pigmentSampled = true; return result;
        }

        static void AddFamily(Dictionary<string, FamilyInfo> all, string kind, GameObject prefab, Texture2D texture, int count)
        {
            string path = AssetDatabase.GetAssetPath(prefab != null ? (Object)prefab : texture);
            string key = kind + ":" + path;
            if (all.TryGetValue(key, out FamilyInfo item)) { if (count >= 0) item.instances += count; return; }
            int lodCount = 0;
            if (prefab != null && prefab.TryGetComponent<LODGroup>(out var lod) && lod != null) lodCount = lod.lodCount;
            all[key] = new FamilyInfo { kind = kind, path = path, name = prefab != null ? prefab.name : texture != null ? texture.name : "missing",
                texture = AssetDatabase.GetAssetPath(texture), instances = count,
                lods = lodCount,
                materials = prefab != null ? prefab.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials)
                    .Where(m => m != null).Distinct().Select(Material).ToArray() : Array.Empty<MaterialInfo>() };
        }

        static MaterialInfo Material(Material material)
        {
            string map = material.HasProperty("_BaseMap") ? "_BaseMap" : material.HasProperty("_MainTex") ? "_MainTex" : null;
            return new MaterialInfo { path = AssetDatabase.GetAssetPath(material), name = material.name,
                shader = material.shader != null ? material.shader.name : "missing", shaderPath = AssetDatabase.GetAssetPath(material.shader),
                supported = material.shader != null && material.shader.isSupported, instancing = material.enableInstancing,
                baseMap = map != null ? AssetDatabase.GetAssetPath(material.GetTexture(map)) : "",
                normalMap = material.HasProperty("_BumpMap") ? AssetDatabase.GetAssetPath(material.GetTexture("_BumpMap")) : "",
                baseMapScale = map != null ? material.GetTextureScale(map) : Vector2.one,
                baseColor = material.HasProperty("_BaseColor") ? material.GetColor("_BaseColor") : material.HasProperty("_Color") ? material.GetColor("_Color") : Color.white,
                keywords = material.shaderKeywords.OrderBy(k => k, StringComparer.Ordinal).ToArray() };
        }

        static void Take(Shot shot, List<Frame> frames)
        {
            Need(shot.farClipPlane >= 100f && shot.farClipPlane <= 2500f &&
                shot.farClipPlane > Vector3.Distance(shot.position, shot.target) + 20f, "INVALID_CAPTURE_CLIP_DISTANCE");
            report.activeShot = shot.id; Write();
            var frame = new Frame { camera = shot, file = shot.id + ".png", before = CurrentSettings(),
                captureProfile = CaptureProfile, warmupRenders = 0,
                cameraConfiguration = "Fresh private Camera, no CopyFrom or UniversalAdditionalCameraData; default URP base renderer, native shadows, no postprocessing/post AA; HDR and MSAA allowed but diagnostic output target is explicitly one sample." };
            var go = new GameObject("__AarisEnvironmentEvidenceCamera") { hideFlags = HideFlags.HideAndDontSave };
            Camera camera = go.AddComponent<Camera>();
            // Same fresh-camera path as the proven AarisWorldArtReview capture.
            // This explicit software reference profile does not change any authored camera or quality asset.
            camera.allowHDR = true; camera.allowMSAA = true;
            camera.enabled = false; camera.targetTexture = null; camera.clearFlags = CameraClearFlags.Skybox;
            camera.nearClipPlane = .06f; camera.farClipPlane = shot.farClipPlane; camera.orthographic = false;
            camera.fieldOfView = shot.fieldOfView; camera.aspect = (float)Width / Height; camera.rect = new Rect(0, 0, 1, 1);
            camera.transform.SetPositionAndRotation(shot.position, Quaternion.LookRotation(shot.target - shot.position, Vector3.up));
            frame.cameraHDR = camera.allowHDR; frame.cameraMSAA = camera.allowMSAA;
            frame.cullingMask = camera.cullingMask; frame.postProcessing = false; frame.postAntialiasing = "None";
            RenderTexture previous = RenderTexture.active;
            // Match an ordinary sRGB display output. HDR camera lighting remains allowed;
            // a floating linear target would need explicit display encoding
            // before PNG readback and would otherwise make the evidence appear too dark.
            RenderTexture target = RenderTexture.GetTemporary(Width, Height, 24, RenderTextureFormat.ARGB32,
                RenderTextureReadWrite.sRGB, CaptureTargetSamples);
            frame.targetMSAA = target.antiAliasing; frame.targetFormat = target.graphicsFormat.ToString();
            Texture2D image = null;
            try
            {
                camera.targetTexture = target;
                report.activeFrame = frame;
                Need(target.antiAliasing == CaptureTargetSamples, "SOFTWARE_REFERENCE_TARGET_SAMPLE_COUNT_CHANGED");
                frame.renderStartedUtc = DateTime.UtcNow.ToString("O"); Progress("capture_render");
                camera.Render();
                frame.renderCount = 1;
                frame.renderFinishedUtc = DateTime.UtcNow.ToString("O"); Progress("resolve_and_readback");
                frame.drawCalls = Stat("drawCalls"); frame.batches = Stat("batches"); frame.setPassCalls = Stat("setPassCalls");
                frame.triangles = Stat("triangles"); frame.vertices = Stat("vertices");
                image = new Texture2D(Width, Height, TextureFormat.RGB24, false) { hideFlags = HideFlags.HideAndDontSave };
                RenderTexture.active = target; image.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false); image.Apply(false);
                byte[] png = image.EncodeToPNG(); File.WriteAllBytes(report.outputDirectory + "/" + frame.file, png);
                frame.readbackFinishedUtc = DateTime.UtcNow.ToString("O");
                frame.pngBytes = png.Length; frame.sha256 = Hash(png);
                Color32[] pixels = image.GetPixels32(); double sum = 0, square = 0; int n = 0, magenta = 0, black = 0, white = 0;
                for (int i = 0; i < pixels.Length; i += Math.Max(1, pixels.Length / 12000))
                {
                    Color32 p = pixels[i]; double y = .2126 * p.r + .7152 * p.g + .0722 * p.b; sum += y; square += y * y; n++;
                    if (p.r > 195 && p.g < 95 && p.b > 195) magenta++;
                    if (Math.Max(p.r, Math.Max(p.g, p.b)) < 18) black++;
                    if (Math.Min(p.r, Math.Min(p.g, p.b)) > 242) white++;
                }
                frame.luminanceDeviation = (float)Math.Sqrt(Math.Max(0, square / n - sum * sum / (n * n)));
                frame.magentaFraction = (float)magenta / n; frame.blackFraction = (float)black / n; frame.whiteFraction = (float)white / n;
                frame.validation = png.Length < 5000 || frame.luminanceDeviation < 6 ? "NEARLY_UNIFORM" :
                    frame.magentaFraction >= .001f ? "MAGENTA_SHADER_FAILURE" : frame.blackFraction > .93f ? "BLACK" : frame.whiteFraction > .93f ? "WHITE" : "valid";
                frame.after = CurrentSettings(); frame.settingsUnchanged = JsonUtility.ToJson(frame.before) == JsonUtility.ToJson(frame.after);
                frames.Add(frame); report.frames = frames.ToArray(); report.completedFrames = frames.Count; Write();
                Progress("frame_completed");
                Debug.Log("AARIS_ENVIRONMENT_FRAME " + shot.id + " " + frame.validation);
            }
            finally
            {
                camera.targetTexture = null; RenderTexture.active = previous;
                if (image != null) Object.DestroyImmediate(image); RenderTexture.ReleaseTemporary(target); Object.DestroyImmediate(go);
            }
        }

        static Settings CurrentSettings()
        {
            var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            int index = QualitySettings.GetQualityLevel(); Light sun = RenderSettings.sun;
            return new Settings { gpu = SystemInfo.graphicsDeviceName, graphicsApi = SystemInfo.graphicsDeviceType.ToString(),
                colorSpace = QualitySettings.activeColorSpace.ToString(),
                qualityIndex = index, quality = QualitySettings.names[index], pipeline = urp != null ? urp.name : "builtin",
                msaa = urp != null ? urp.msaaSampleCount : QualitySettings.antiAliasing,
                cascades = urp != null ? urp.shadowCascadeCount : QualitySettings.shadowCascades,
                shadowAtlas = urp != null ? urp.mainLightShadowmapResolution : -1,
                renderScale = urp != null ? urp.renderScale : 1f, shadowDistance = urp != null ? urp.shadowDistance : QualitySettings.shadowDistance,
                hdr = urp != null && urp.supportsHDR, softShadows = urp != null && urp.supportsSoftShadows,
                lodBias = QualitySettings.lodBias, fog = RenderSettings.fog, fogColor = RenderSettings.fogColor,
                ambientSky = RenderSettings.ambientSkyColor, sun = sun != null ? sun.name : "missing", sunIntensity = sun != null ? sun.intensity : 0 };
        }
        static IEnumerable<GameObject> LoadedRoots()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            { Scene scene = SceneManager.GetSceneAt(i); if (scene.isLoaded) foreach (GameObject root in scene.GetRootGameObjects()) yield return root; }
        }
        static float Ground(Vector3 point)
        {
            foreach (Terrain terrain in Terrain.activeTerrains)
            {
                Vector3 local = point - terrain.transform.position; Vector3 size = terrain.terrainData.size;
                if (local.x >= 0 && local.z >= 0 && local.x <= size.x && local.z <= size.z)
                    return terrain.transform.position.y + terrain.terrainData.GetInterpolatedHeight(local.x / size.x, local.z / size.z);
            }
            throw new InvalidOperationException("CAPTURE_POINT_OUTSIDE_NATIVE_TERRAIN");
        }
        static Bounds WorldBounds(Transform transform, Bounds bounds)
        {
            var result = new Bounds(transform.TransformPoint(bounds.center), Vector3.zero);
            for (int x = -1; x <= 1; x += 2) for (int y = -1; y <= 1; y += 2) for (int z = -1; z <= 1; z += 2)
                result.Encapsulate(transform.TransformPoint(bounds.center + Vector3.Scale(bounds.extents, new Vector3(x, y, z))));
            return result;
        }
        static void Hide(Renderer renderer) { if (renderer != null && !hidden.ContainsKey(renderer)) { hidden.Add(renderer, renderer.enabled); renderer.enabled = false; } }
        static string Hierarchy(Transform t) { string path = t.name; while (t.parent != null) { t = t.parent; path = t.name + "/" + path; } return path; }
        static long Stat(string name) { try { object value = typeof(UnityStats).GetProperty(name, BindingFlags.Public | BindingFlags.Static)?.GetValue(null); return value != null ? Convert.ToInt64(value) : -1; } catch { return -1; } }
        static string HashFile(string path) { return Hash(File.ReadAllBytes(path)); }
        static string Hash(byte[] bytes) { using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        static void Need(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
        static void OnLog(string message, string stack, LogType type) { if ((type == LogType.Error || type == LogType.Exception || type == LogType.Assert) && errors.Count < 128) errors.Add(type + ": " + message); }
        static void Progress(string operation)
        {
            report.activeOperation = operation; report.lastProgressUtc = DateTime.UtcNow.ToString("O"); Write();
            Debug.Log("AARIS_ENVIRONMENT_CAPTURE_PROGRESS " + report.activeShot + " " + operation + " " + report.lastProgressUtc);
        }
        static void Write()
        {
            string json = JsonUtility.ToJson(report, true);
            File.WriteAllText(report.outputDirectory + "/report.json", json);
            File.WriteAllText(phaseDirectory + "/status.json", json);
            File.WriteAllText(Folder + "/status.json", json);
        }
    }
}
#endif
