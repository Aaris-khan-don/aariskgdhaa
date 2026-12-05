#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>Two fixed native close views of the worst measured root rim. Never saves or changes world assets.</summary>
    public static class AarisTreeGroundContactVisualQA
    {
        const string Main = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string AuditFile = "/tmp/aaris-world-upgrade/tree-ground-contact/result.json";
        const string Folder = "/tmp/aaris-world-upgrade/tree-ground-contact/visual";
        const string PlanFile = Folder + "/camera-plan.json";
        const string Passes = "Assets/TerrainDemoScene_URP/ShaderGraphs/CustomFunctions/AarisSpeedTree8MobilePasses.hlsl";
        const string Profile = "software-reference-v1";
        const int Width = 960, Height = 540;
        static bool busy;
        static readonly List<string> errors = new List<string>();

        [Serializable] public sealed class Shot { public string id; public Vector3 position, target; public float fieldOfView = 57f, farClipPlane = 120f; }
        [Serializable] public sealed class Plan
        {
            public int schema = 1, width = Width, height = Height, targetSamples = 1;
            public string captureProfile = Profile, sourceAuditHash, sceneHash, settings, terrain, terrainData, terrainHash, prefab, instanceIdentity;
            public int treeIndex, prototypeIndex, tileInstanceCount;
            public Vector3 baselineRoot, terrainNormal;
            public float measuredRimGap;
            public bool cameraHDR = true, cameraMSAA = true, postProcessing;
            public Shot[] shots;
        }
        [Serializable] public sealed class Frame
        {
            public string id, file, sha256, validation, renderStartedUtc, renderFinishedUtc, targetFormat;
            public int bytes, renderCount, targetSamples;
            public float luminanceDeviation, magentaFraction, blackFraction, whiteFraction;
            public bool settingsUnchanged;
        }
        [Serializable] public sealed class SceneDiagnostic
        {
            public string path, name;
            public int displayHashCode;
            public bool valid, loaded, dirty;
        }
        [Serializable] public sealed class Report
        {
            public string phase, status = "failed", reason = "INCOMPLETE", run, directory, activeShot, startedUtc, finishedUtc, unityVersion, graphicsDevice, graphicsApi, planHash, auditHash;
            public string captureProfile = Profile;
            public string scope = "Two genuine native Main Terrain root close-ups from a fixed worst-rim audit selection. Fresh HDR camera, one render per view, single-sample ARGB32 sRGB target, no additional camera data, no quality/light/LOD/visibility changes. Wind time is unfrozen. Visual evidence only; no phone-performance claim.";
            public bool sourceBytesUnchanged, settingsUnchanged, temporaryStateRestored;
            public bool sceneStateCaptured, scenesUnchanged, activeSceneUnchanged, sceneDirtyFlagsUnchanged;
            public SceneDiagnostic[] scenesBefore = Array.Empty<SceneDiagnostic>(), scenesAfter = Array.Empty<SceneDiagnostic>();
            public SceneDiagnostic activeSceneBefore, activeSceneAfter;
            public bool[] sceneIdentityEqualByIndex = Array.Empty<bool>();
            public Vector3 currentSavedRoot;
            public string currentTerrainHash;
            public Frame[] frames = Array.Empty<Frame>();
            public string[] errors = Array.Empty<string>();
        }
        [Serializable] sealed class TerrainState
        {
            public string name, data, material;
            public Vector3 position, scale; public Quaternion rotation;
            public bool drawHeightmap, drawFoliage, drawInstanced;
            public float treeDistance, billboardDistance, crossFade, detailDistance, detailDensity, pixelError;
            public int fullLods, maximumLod;
        }
        [Serializable] sealed class LightState
        {
            public string identity; public bool enabled; public Vector3 position; public Quaternion rotation;
            public int type, shadows, renderMode, cullingMask; public Color color;
            public float intensity, range, spotAngle, shadowStrength, shadowBias, shadowNormalBias;
        }
        [Serializable] sealed class State
        {
            public string pipeline, pipelineHash, colorSpace, skybox, sun;
            public int quality, qualityMsaa, pipelineMsaa, cascades, shadowAtlas, maximumLod;
            public float renderScale, shadowDistance, lodBias, ambientIntensity, fogDensity, fogStart, fogEnd;
            public bool hdr, softShadows, fog;
            public int fogMode, ambientMode;
            public Color fogColor, ambientSky, ambientEquator, ambientGround;
            public TerrainState[] terrains; public LightState[] lights;
        }

        [MenuItem("Aaris/World Art/Capture worst tree root before")]
        public static void CaptureBefore() => Capture(false);
        [MenuItem("Aaris/World Art/Capture worst tree root after")]
        public static void CaptureAfter() => Capture(true);

        static void Capture(bool after)
        {
            Need(!busy, "ROOT_CAPTURE_ALREADY_RUNNING"); busy = true; errors.Clear();
            var report = new Report { phase = after ? "after" : "before", run = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ"), startedUtc = DateTime.UtcNow.ToString("O"),
                unityVersion = Application.unityVersion, graphicsDevice = SystemInfo.graphicsDeviceName, graphicsApi = SystemInfo.graphicsDeviceType.ToString() };
            report.directory = Folder + "/" + report.phase + "/" + report.run;
            Directory.CreateDirectory(report.directory);
            var files = new Dictionary<string, string>(StringComparer.Ordinal); var frames = new List<Frame>();
            string settings = null; Scene main = default; Terrain[] terrains = null;
            Scene[] scenes = Array.Empty<Scene>(); Scene activeScene = default;
            bool[] sceneDirtyFlags = Array.Empty<bool>(); bool stateCaptured = false;
            Application.logMessageReceived += OnLog;
            try
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling && !EditorApplication.isUpdating, "EDITOR_MUST_BE_IDLE");
                Need(SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "NATIVE_GRAPHICS_REQUIRED");
                CleanScenes(); main = SceneManager.GetSceneByPath(Main);
                Need(main.IsValid() && main.isLoaded && SceneManager.GetActiveScene() == main, "SAVED_MAIN_MUST_ALREADY_BE_ACTIVE");
                activeScene = SceneManager.GetActiveScene(); scenes = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).ToArray();
                sceneDirtyFlags = scenes.Select(s => s.isDirty).ToArray(); stateCaptured = true;
                report.sceneStateCaptured = true; report.scenesBefore = scenes.Select(DescribeScene).ToArray(); report.activeSceneBefore = DescribeScene(activeScene);
                for (int i = 0; i < SceneManager.sceneCount; i++) { string path = SceneManager.GetSceneAt(i).path; Need(!string.IsNullOrEmpty(path), "UNSAVED_LOADED_SCENE_PRESERVED"); Watch(path, files); }
                terrains = main.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Terrain>(true)).OrderBy(t => t.name, StringComparer.Ordinal).ToArray();
                Need(terrains.Length == 4, "FOUR_NATIVE_MAIN_TERRAINS_REQUIRED");
                foreach (Terrain terrain in terrains)
                {
                    Need(terrain.terrainData != null && !EditorUtility.IsDirty(terrain.terrainData) && terrain.transform.rotation == Quaternion.identity && terrain.transform.lossyScale == Vector3.one, "SAVED_NATIVE_TERRAIN_REQUIRED");
                    string path = AssetDatabase.GetAssetPath(terrain.terrainData); Watch(path, files); Watch(path + ".meta", files);
                }
                Watch("ProjectSettings/QualitySettings.asset", files); Watch("ProjectSettings/ProjectSettings.asset", files); Watch(Passes, files); Watch(AuditFile, files);
                settings = Snapshot(terrains);
                var audit = JsonUtility.FromJson<AarisTreeGroundContactAudit.Report>(File.ReadAllText(AuditFile));
                Need(audit != null && audit.status.StartsWith("audited_", StringComparison.Ordinal) && audit.sourceFilesUnchanged && audit.savedScenesRemainClean &&
                    audit.treeInstances > 0 && audit.measuredTrees == audit.treeInstances && audit.unmeasuredTrees == 0 && audit.tiles != null && audit.tiles.Length == 4 &&
                    audit.sceneHash == HashFile(Main) && audit.shaderHash == HashFile(Passes), "CURRENT_COMPLETE_NATIVE_ROOT_AUDIT_REQUIRED");
                foreach (Terrain terrain in terrains)
                {
                    string path = AssetDatabase.GetAssetPath(terrain.terrainData);
                    var rows = audit.tiles.Where(t => t.data == path && t.terrain == terrain.name).ToArray();
                    Need(rows.Length == 1 && rows[0].afterHash == HashFile(path) && rows[0].nativeInstances == terrain.terrainData.treeInstanceCount, "STALE_AUDIT_TERRAIN_IDENTITY");
                }
                report.auditHash = files[AuditFile];
                Plan plan;
                if (File.Exists(PlanFile)) plan = JsonUtility.FromJson<Plan>(File.ReadAllText(PlanFile));
                else
                {
                    Need(!after, "MATCHED_BEFORE_PLAN_REQUIRED");
                    Need(audit.worstExposedRims != null && audit.worstExposedRims.Length > 0, "AUDIT_HAS_NO_EXPOSED_RIM_TO_CAPTURE");
                    plan = MakePlan(audit.worstExposedRims[0], terrains, settings, report.auditHash);
                    File.WriteAllText(PlanFile, JsonUtility.ToJson(plan, true));
                }
                ValidatePlan(plan, settings); Watch(PlanFile, files); report.planHash = files[PlanFile];
                Terrain selected = terrains.Single(t => t.name == plan.terrain && AssetDatabase.GetAssetPath(t.terrainData) == plan.terrainData);
                TerrainData selectedData = selected.terrainData;
                Need(selectedData.treeInstanceCount == plan.tileInstanceCount && plan.treeIndex >= 0 && plan.treeIndex < selectedData.treeInstanceCount, "TARGET_TREE_COUNT_OR_INDEX_CHANGED");
                TreeInstance tree = selectedData.GetTreeInstance(plan.treeIndex);
                Need(tree.prototypeIndex == plan.prototypeIndex && AssetDatabase.GetAssetPath(selectedData.treePrototypes[tree.prototypeIndex].prefab) == plan.prefab && Identity(tree) == plan.instanceIdentity, "TARGET_TREE_IDENTITY_CHANGED");
                report.currentSavedRoot = selected.GetPosition() + Vector3.Scale(tree.position, selectedData.size);
                report.currentTerrainHash = HashFile(plan.terrainData);
                Need(Finite(report.currentSavedRoot), "TARGET_ROOT_NONFINITE");
                if (!after) Need(report.currentTerrainHash == plan.terrainHash && (report.currentSavedRoot - plan.baselineRoot).sqrMagnitude <= .000001f, "BEFORE_TARGET_CHANGED_USE_EXISTING_EVIDENCE");
                // After keeps the original cameras and identity. Saved Y may change in an explicitly authored correction.
                Need(Mathf.Abs(report.currentSavedRoot.x - plan.baselineRoot.x) < .001f && Mathf.Abs(report.currentSavedRoot.z - plan.baselineRoot.z) < .001f, "TARGET_TREE_XZ_CHANGED");
                GameObject prefab = selectedData.treePrototypes[tree.prototypeIndex].prefab;
                string dependency = AssetDatabase.GetAssetDependencyHash(plan.prefab).ToString(); Watch(plan.prefab, files); Watch(plan.prefab + ".meta", files);
                Need(!EditorUtility.IsDirty(prefab), "TARGET_PREFAB_HAS_UNSAVED_CHANGES");
                File.WriteAllText(report.directory + "/camera-plan.json", JsonUtility.ToJson(plan, true));
                report.status = "capturing"; Write(report);
                foreach (Shot shot in plan.shots)
                {
                    Need(shot.position.y >= Ground(shot.position, terrains) + .3f, "FIXED_ROOT_CAMERA_NO_LONGER_CLEARS_TERRAIN");
                    report.activeShot = shot.id; Write(report);
                    Frame frame = Take(shot, report.directory, terrains, settings); frames.Add(frame); report.frames = frames.ToArray(); Write(report);
                    Need(frame.validation == "valid" && frame.settingsUnchanged && errors.Count == 0, "INVALID_ROOT_FRAME_OR_SETTINGS_CHANGE");
                }
                Need(AssetDatabase.GetAssetDependencyHash(plan.prefab).ToString() == dependency, "TARGET_PREFAB_DEPENDENCIES_CHANGED");
                report.status = "captured_pending_visual_review"; report.reason = "FIXED_NATIVE_WORST_RIM_DOWNHILL_AND_SIDE";
            }
            catch (Exception error) { report.status = "failed"; report.reason = error.GetType().Name + ":" + error.Message; throw; }
            finally
            {
                try
                {
                    report.sourceBytesUnchanged = files.All(p => File.Exists(Absolute(p.Key)) && HashFile(p.Key) == p.Value);
                    report.settingsUnchanged = settings != null && terrains != null && settings == Snapshot(terrains);
                    Scene[] currentScenes = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).ToArray();
                    Scene currentActive = SceneManager.GetActiveScene();
                    report.scenesAfter = currentScenes.Select(DescribeScene).ToArray(); report.activeSceneAfter = DescribeScene(currentActive);
                    report.scenesUnchanged = stateCaptured && scenes.SequenceEqual(currentScenes);
                    report.activeSceneUnchanged = stateCaptured && activeScene.Equals(currentActive);
                    report.sceneDirtyFlagsUnchanged = stateCaptured && sceneDirtyFlags.SequenceEqual(currentScenes.Select(s => s.isDirty));
                    report.sceneIdentityEqualByIndex = Enumerable.Range(0, Math.Max(scenes.Length, currentScenes.Length)).Select(i => i < scenes.Length && i < currentScenes.Length && scenes[i].Equals(currentScenes[i])).ToArray();
                    report.temporaryStateRestored = report.scenesUnchanged && report.activeSceneUnchanged && report.sceneDirtyFlagsUnchanged &&
                        !Resources.FindObjectsOfTypeAll<Camera>().Any(c => c != null && c.name == "__AarisTreeGroundContactCamera");
                    if (!report.sourceBytesUnchanged || !report.settingsUnchanged || !report.temporaryStateRestored) { report.status = "failed"; report.reason += "|SOURCE_SETTINGS_OR_TEMP_STATE_CHANGED"; }
                }
                catch (Exception error) { report.status = "failed"; report.reason += "|RESTORATION_CHECK:" + error.Message; }
                report.frames = frames.ToArray(); report.errors = errors.ToArray(); report.finishedUtc = DateTime.UtcNow.ToString("O");
                Application.logMessageReceived -= OnLog; busy = false; Write(report);
            }
            Need(report.status == "captured_pending_visual_review", report.reason);
            Debug.Log("AARIS_TREE_ROOT_VISUAL_CAPTURED " + report.directory);
        }

        static SceneDiagnostic DescribeScene(Scene scene)
        {
            bool valid = scene.IsValid();
            // GetHashCode is diagnostic display only; identity checks above use complete Scene values.
            return new SceneDiagnostic { path = valid ? scene.path : "", name = valid ? scene.name : "", displayHashCode = scene.GetHashCode(),
                valid = valid, loaded = valid && scene.isLoaded, dirty = valid && scene.isDirty };
        }

        static Plan MakePlan(AarisTreeGroundContactAudit.Finding worst, Terrain[] terrains, string settings, string auditHash)
        {
            Need(worst != null && worst.exposedRimSamples > 0 && worst.maximumShapedRimGap > worst.tolerance, "INVALID_WORST_RIM_SELECTION");
            Terrain terrain = terrains.Single(t => t.name == worst.terrain); TerrainData data = terrain.terrainData;
            Need(worst.index >= 0 && worst.index < data.treeInstanceCount, "AUDIT_TREE_INDEX_OUT_OF_RANGE");
            TreeInstance tree = data.GetTreeInstance(worst.index); Vector3 root = terrain.GetPosition() + Vector3.Scale(tree.position, data.size);
            Need(tree.prototypeIndex == worst.prototypeIndex && tree.prototypeIndex >= 0 && tree.prototypeIndex < data.treePrototypes.Length &&
                AssetDatabase.GetAssetPath(data.treePrototypes[tree.prototypeIndex].prefab) == worst.prefab && (root - worst.position).sqrMagnitude <= .000001f, "AUDIT_SAVED_TREE_POSITION_OR_PREFAB_MISMATCH");
            Vector3 normal = data.GetInterpolatedNormal(tree.position.x, tree.position.z).normalized;
            Vector3 downhill = new Vector3(normal.x, 0, normal.z);
            Need(Finite(normal) && downhill.sqrMagnitude > .0001f && normal.y > 0, "MEASURED_SLOPE_HAS_NO_STABLE_DOWNHILL_DIRECTION");
            downhill.Normalize(); Vector3 side = Vector3.Cross(Vector3.up, downhill).normalized;
            float width = tree.widthScale * data.treePrototypes[tree.prototypeIndex].prefab.transform.localScale.x;
            float distance = Mathf.Clamp(2.2f + .8f * width, 3.4f, 6.5f);
            Vector3 target = root + Vector3.up * .25f;
            Vector3 lowEye = root + downhill * distance, sideEye = root + side * distance;
            lowEye.y = Ground(lowEye, terrains) + 1.05f; sideEye.y = Ground(sideEye, terrains) + 1.05f;
            string dataPath = AssetDatabase.GetAssetPath(data);
            return new Plan { sourceAuditHash = auditHash, sceneHash = HashFile(Main), settings = settings, terrain = terrain.name, terrainData = dataPath,
                terrainHash = HashFile(dataPath), prefab = worst.prefab, treeIndex = worst.index, prototypeIndex = tree.prototypeIndex, tileInstanceCount = data.treeInstanceCount,
                instanceIdentity = Identity(tree), baselineRoot = root, terrainNormal = normal, measuredRimGap = worst.maximumShapedRimGap,
                shots = new[] { new Shot { id = "root-downhill", position = lowEye, target = target }, new Shot { id = "root-side", position = sideEye, target = target } } };
        }
        static void ValidatePlan(Plan plan, string settings)
        {
            Need(plan != null && plan.schema == 1 && plan.width == Width && plan.height == Height && plan.targetSamples == 1 && plan.captureProfile == Profile &&
                plan.cameraHDR && plan.cameraMSAA && !plan.postProcessing && plan.sceneHash == HashFile(Main) && plan.settings == settings && plan.shots != null &&
                plan.shots.Length == 2 && plan.shots[0].id == "root-downhill" && plan.shots[1].id == "root-side", "FIXED_ROOT_PLAN_OR_SETTINGS_MISMATCH");
            foreach (Shot shot in plan.shots) Need(Finite(shot.position) && Finite(shot.target) && shot.fieldOfView == 57f && shot.farClipPlane == 120f &&
                Vector3.Distance(shot.position, shot.target) >= 1 && Vector3.Distance(shot.position, shot.target) <= 12 &&
                (shot.target - (plan.baselineRoot + Vector3.up * .25f)).sqrMagnitude < .000001f, "INVALID_FIXED_ROOT_CAMERA");
        }
        static Frame Take(Shot shot, string directory, Terrain[] terrains, string settings)
        {
            var frame = new Frame { id = shot.id, file = shot.id + ".png" };
            GameObject go = null; Camera camera = null; RenderTexture target = null; Texture2D image = null;
            RenderTexture previous = RenderTexture.active; bool previousSrgb = GL.sRGBWrite;
            try
            {
                go = new GameObject("__AarisTreeGroundContactCamera") { hideFlags = HideFlags.HideAndDontSave }; camera = go.AddComponent<Camera>();
                camera.allowHDR = true; camera.allowMSAA = true; camera.enabled = false; camera.clearFlags = CameraClearFlags.Skybox;
                camera.nearClipPlane = .06f; camera.farClipPlane = shot.farClipPlane; camera.fieldOfView = shot.fieldOfView;
                camera.orthographic = false; camera.aspect = (float)Width / Height; camera.rect = new Rect(0, 0, 1, 1);
                camera.transform.SetPositionAndRotation(shot.position, Quaternion.LookRotation(shot.target - shot.position, Vector3.up));
                target = RenderTexture.GetTemporary(Width, Height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB, 1);
                frame.targetSamples = target.antiAliasing; frame.targetFormat = target.graphicsFormat.ToString();
                Need(target.antiAliasing == 1 && camera.GetComponent<UniversalAdditionalCameraData>() == null, "SOFTWARE_REFERENCE_CAMERA_PROFILE_CHANGED");
                camera.targetTexture = target; frame.renderStartedUtc = DateTime.UtcNow.ToString("O"); camera.Render(); frame.renderCount = 1; frame.renderFinishedUtc = DateTime.UtcNow.ToString("O");
                image = new Texture2D(Width, Height, TextureFormat.RGB24, false) { hideFlags = HideFlags.HideAndDontSave };
                RenderTexture.active = target; image.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false); image.Apply(false);
                byte[] png = image.EncodeToPNG(); File.WriteAllBytes(directory + "/" + frame.file, png); frame.bytes = png.Length; frame.sha256 = Hash(png);
                Color32[] pixels = image.GetPixels32(); double sum = 0, square = 0; int n = 0, magenta = 0, black = 0, white = 0;
                for (int i = 0; i < pixels.Length; i += Math.Max(1, pixels.Length / 12000))
                {
                    Color32 p = pixels[i]; double y = .2126 * p.r + .7152 * p.g + .0722 * p.b; sum += y; square += y * y; n++;
                    if (p.r > 195 && p.g < 95 && p.b > 195) magenta++; if (Math.Max(p.r, Math.Max(p.g, p.b)) < 18) black++; if (Math.Min(p.r, Math.Min(p.g, p.b)) > 242) white++;
                }
                frame.luminanceDeviation = (float)Math.Sqrt(Math.Max(0, square / n - sum * sum / (n * n))); frame.magentaFraction = (float)magenta / n; frame.blackFraction = (float)black / n; frame.whiteFraction = (float)white / n;
                frame.validation = png.Length < 5000 || frame.luminanceDeviation < 6 ? "NEARLY_UNIFORM" : frame.magentaFraction >= .001f ? "MAGENTA" : frame.blackFraction > .93f ? "BLACK" : frame.whiteFraction > .93f ? "WHITE" : "valid";
                frame.settingsUnchanged = Snapshot(terrains) == settings; return frame;
            }
            finally
            {
                if (camera != null) camera.targetTexture = null; RenderTexture.active = previous; GL.sRGBWrite = previousSrgb;
                if (image != null) Object.DestroyImmediate(image); if (target != null) RenderTexture.ReleaseTemporary(target); if (go != null) Object.DestroyImmediate(go);
            }
        }
        static string Snapshot(Terrain[] terrains)
        {
            var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset; Need(urp != null, "AUTHORED_URP_PIPELINE_REQUIRED"); string pipeline = AssetDatabase.GetAssetPath(urp);
            var state = new State { pipeline = pipeline, pipelineHash = AssetDatabase.GetAssetDependencyHash(pipeline).ToString(), colorSpace = QualitySettings.activeColorSpace.ToString(),
                quality = QualitySettings.GetQualityLevel(), qualityMsaa = QualitySettings.antiAliasing, pipelineMsaa = urp.msaaSampleCount, cascades = urp.shadowCascadeCount, shadowAtlas = urp.mainLightShadowmapResolution,
                maximumLod = QualitySettings.maximumLODLevel, renderScale = urp.renderScale, shadowDistance = urp.shadowDistance, lodBias = QualitySettings.lodBias, hdr = urp.supportsHDR, softShadows = urp.supportsSoftShadows,
                fog = RenderSettings.fog, fogMode = (int)RenderSettings.fogMode, fogDensity = RenderSettings.fogDensity, fogStart = RenderSettings.fogStartDistance, fogEnd = RenderSettings.fogEndDistance, fogColor = RenderSettings.fogColor,
                ambientMode = (int)RenderSettings.ambientMode, ambientIntensity = RenderSettings.ambientIntensity, ambientSky = RenderSettings.ambientSkyColor, ambientEquator = RenderSettings.ambientEquatorColor, ambientGround = RenderSettings.ambientGroundColor,
                skybox = AssetDatabase.GetAssetPath(RenderSettings.skybox), sun = RenderSettings.sun != null ? GlobalObjectId.GetGlobalObjectIdSlow(RenderSettings.sun).ToString() : "none",
                terrains = terrains.Select(t => new TerrainState { name = t.name, data = AssetDatabase.GetAssetPath(t.terrainData), material = AssetDatabase.GetAssetPath(t.materialTemplate), position = t.transform.position, rotation = t.transform.rotation, scale = t.transform.lossyScale,
                    drawHeightmap = t.drawHeightmap, drawFoliage = t.drawTreesAndFoliage, drawInstanced = t.drawInstanced, treeDistance = t.treeDistance, billboardDistance = t.treeBillboardDistance, crossFade = t.treeCrossFadeLength,
                    detailDistance = t.detailObjectDistance, detailDensity = t.detailObjectDensity, pixelError = t.heightmapPixelError, fullLods = t.treeMaximumFullLODCount, maximumLod = t.heightmapMaximumLOD }).ToArray(),
                lights = Object.FindObjectsByType<Light>(FindObjectsInactive.Include, FindObjectsSortMode.None).Where(l => l.gameObject.scene.IsValid()).OrderBy(l => GlobalObjectId.GetGlobalObjectIdSlow(l).ToString(), StringComparer.Ordinal).Select(l => new LightState {
                    identity = GlobalObjectId.GetGlobalObjectIdSlow(l).ToString(), enabled = l.enabled, position = l.transform.position, rotation = l.transform.rotation, type = (int)l.type, shadows = (int)l.shadows, renderMode = (int)l.renderMode,
                    cullingMask = l.cullingMask, color = l.color, intensity = l.intensity, range = l.range, spotAngle = l.spotAngle, shadowStrength = l.shadowStrength, shadowBias = l.shadowBias, shadowNormalBias = l.shadowNormalBias }).ToArray() };
            return JsonUtility.ToJson(state);
        }
        static string Identity(TreeInstance tree) { tree.position.y = 0; return JsonUtility.ToJson(tree); }
        static float Ground(Vector3 point, Terrain[] terrains)
        {
            foreach (Terrain terrain in terrains) { Vector3 p = point - terrain.GetPosition(), size = terrain.terrainData.size;
                if (p.x >= 0 && p.z >= 0 && p.x <= size.x && p.z <= size.z) return terrain.GetPosition().y + terrain.terrainData.GetInterpolatedHeight(p.x / size.x, p.z / size.z); }
            throw new InvalidOperationException("FIXED_ROOT_CAMERA_OUTSIDE_NATIVE_TERRAIN");
        }
        static void CleanScenes() { for (int i = 0; i < SceneManager.sceneCount; i++) Need(!SceneManager.GetSceneAt(i).isDirty, "UNSAVED_SCENE_PRESERVED"); }
        static bool Finite(Vector3 p) => !float.IsNaN(p.x) && !float.IsInfinity(p.x) && !float.IsNaN(p.y) && !float.IsInfinity(p.y) && !float.IsNaN(p.z) && !float.IsInfinity(p.z);
        static void Watch(string path, Dictionary<string, string> files) { Need(File.Exists(Absolute(path)), "REQUIRED_SAVED_SOURCE_MISSING:" + path); if (!files.ContainsKey(path)) files.Add(path, HashFile(path)); }
        static string Absolute(string path) => Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(Application.dataPath, "..", path));
        static string HashFile(string path) { using (var sha = SHA256.Create()) using (var stream = File.OpenRead(Absolute(path))) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant(); }
        static string Hash(byte[] bytes) { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        static void Need(bool condition, string reason) { if (!condition) throw new InvalidOperationException(reason); }
        static void OnLog(string message, string stack, LogType type) { if ((type == LogType.Error || type == LogType.Exception || type == LogType.Assert) && errors.Count < 64) errors.Add(type + ":" + message); }
        static void Write(Report report) { string json = JsonUtility.ToJson(report, true); File.WriteAllText(report.directory + "/report.json", json); File.WriteAllText(Folder + "/status.json", json); }
    }
}
#endif
