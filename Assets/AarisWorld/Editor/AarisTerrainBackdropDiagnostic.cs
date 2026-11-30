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

namespace Aaris.MapReview.Editor
{
    /// <summary>Finite read-only terrain profiles/photos or three controlled interior shadow photos.</summary>
    [InitializeOnLoad]
    public static class AarisTerrainBackdropDiagnostic
    {
        const string Main = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string Chunks = "Assets/AarisWorld/Scenes/Chunks";
        const string Baseline = "/tmp/aaris-world-upgrade/after/r03";
        const string Output = "/tmp/aaris-world-upgrade/terrain-backdrop-audit";
        const string ShadowOutput = "/tmp/aaris-world-upgrade/shadow-band-audit";
        const string ShadowShot = "open_detached_interior";
        const double Deadline = 600;
        const int ProfileLength = 350;
        static readonly string[] ShotIds = { "a_frame_cabin_front", "bungalow_house_front", "garage_apartment_front" };
        static readonly float[] Offsets = { -24f, -12f, 0f, 12f, 24f };

        [Serializable] public sealed class TerrainRecord
        {
            public string name, asset, guid, material, shader, heightHashBefore, heightHashAfter,
                treeHashBefore, treeHashAfter, materialHashBefore, materialHashAfter;
            public Vector3 position, size;
            public int resolution;
            public float heightmapPixelError;
            public bool originalDrawInstanced, restoredDrawInstanced, contentUnchanged;
        }
        [Serializable] public sealed class Point
        {
            public float distance, dataHeight, colliderHeight, absoluteHeightDifference, nativeSteepness,
                colliderSteepness, normalAngleDifference;
            public Vector3 position, dataNormal, colliderNormal;
            public string terrain, failure;
            public bool colliderHit;
        }
        [Serializable] public sealed class Profile
        {
            public string id, target, file, sha256;
            public Vector3 origin, direction;
            public float lateralOffset, sampleSpacing = 1f, maximumNativeSteepness, maximumColliderSteepness,
                maximumSampledGrade, maximumHeightDifference, maximumNormalAngleDifference;
            public int samples, missingTerrain, missingCollider, differencesAbove5cm;
        }
        [Serializable] sealed class ProfileFile { public Profile summary; public Point[] points; }
        [Serializable] public sealed class Photo
        {
            public string id, target, failure, materialSignatureBefore, materialSignatureAfter, beganUtc, variant;
            public Settings settingsBefore, settingsAfter;
            public bool drawInstanced, stateMatched, settingsStable;
            public int errorsBefore, errorsAfter;
            public double wallSeconds, beganEditorTime;
            public AarisWorldArtReview.Shot camera;
            public AarisWorldArtReview.Frame frame;
        }
        [Serializable] public sealed class Settings
        {
            public string device, api, quality, pipeline, sunShadows;
            public int pipelineInstanceId, qualityIndex, msaa, shadowCascades, shadowResolution;
            public float renderScale, shadowDistance, lodBias, ambientIntensity, sunIntensity, shadowStrength, shadowBias, normalBias;
            public bool mainLightShadows, softShadows;
            public Color ambientSky, ambientEquator, ambientGround, sunColour;
        }
        [Serializable] public sealed class Report
        {
            public string status, reason, reportPath, beganUtc, finishedUtc, unity, sourceFingerprint,
                cameraPlanHash, baselineReportHash, activeItem, operation, originalPipelineHash, originalSunHash;
            public bool shadowStateRestored, temporaryPipelineOnlyAllowedFields;
            public string scope = "Native saved-main diagnostic only. Fifteen fixed 350 m backdrop profiles sample at 1 m spacing; maxima apply only to those lines. TerrainData interpolation and TerrainCollider triangles can differ between heightmap vertices. Six photos reuse the r03 cameras and the existing native review renderer; only the four Terrain.drawInstanced flags are intentionally varied within each pair. Shader time/wind may advance naturally; this is a terrain-contour comparison, not pixel identity. No terrain smoothing, art approval, Android performance claim or universal shader certification.";
            public string deadlineScope = "600-second total wall budget checked between stages and before/after each synchronous render. A hung native Camera.Render still requires the external Editor watchdog.";
            public double beganEditorTime, elapsedSeconds, deadlineSeconds = Deadline;
            public int detailScenes, profilesCompleted, photosCompleted, invalidPhotos, observedErrors,
                observedShaderErrors, observedCSharpErrors;
            public bool sourceFilesUnchanged, nativeTerrainContentUnchanged, sceneSetupRestored,
                rendererFlagsRestored, terrainFlagsRestored, settingsUnchanged;
            public Settings settingsAtStart, settingsAtFinish;
            public TerrainRecord[] terrains;
            public Profile[] profiles = Array.Empty<Profile>();
            public Photo[] photos = Array.Empty<Photo>();
            public AarisWorldArtReview.SourceFile[] sourceFiles;
            public string[] errors = Array.Empty<string>(), failures = Array.Empty<string>();
        }

        static bool busy, finishing, preparingPhoto, shadowMode, shadowStateCaptured;
        static Light originalSun;
        static LightShadows originalSunShadows;
        static RenderPipelineAsset originalQualityPipeline;
        static UniversalRenderPipelineAsset originalCurrentPipeline, shadowPipeline;
        static string originalPipelineJson, originalSunJson, expectedSunJson, expectedCloneJson;
        static string ActiveOutput => shadowMode ? ShadowOutput : Output;
        static int loadIndex, profileIndex, photoIndex, settleUpdates;
        static double readyAt;
        static string stage;
        static Report report;
        static Scene main, originalActive;
        static SceneSetup[] originalSetup;
        static string[] chunkPaths;
        static Terrain[] terrains;
        static TerrainData[] originalData;
        static Material[] originalMaterials;
        static AarisWorldArtReview.Shot[] shots;
        static AarisWorldArtReview.House[] subjects;
        static MethodInfo capture;
        static readonly List<Scene> added = new List<Scene>();
        static readonly Dictionary<Renderer, bool> farStates = new Dictionary<Renderer, bool>();
        static readonly Dictionary<string, string> hashes = new Dictionary<string, string>(StringComparer.Ordinal);

        static AarisTerrainBackdropDiagnostic()
        {
            EditorApplication.update += Tick;
            Application.logMessageReceived += OnLog;
            AssemblyReloadEvents.beforeAssemblyReload += Interrupted;
            EditorApplication.quitting += Interrupted;
            EditorApplication.playModeStateChanged += mode => { if (busy) Finish("failed", "PLAY_MODE_INTERRUPTED_DIAGNOSTIC"); };
        }

        public static void Run() => Begin();
        [MenuItem("Aaris/World Art/Diagnose r03 terrain backdrops")]
        public static void Begin() => BeginOperation(false);
        public static void RunShadowBand() => BeginShadowBand();
        [MenuItem("Aaris/World Art/Diagnose r03 interior shadow bands")]
        public static void BeginShadowBand() => BeginOperation(true);

        static void BeginOperation(bool diagnoseShadows)
        {
            Require(!busy && !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling && !EditorApplication.isUpdating,
                "EDITOR_BUSY");
            Require(SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "REAL_GRAPHICS_REQUIRED_FOR_A_B");
            main = SceneManager.GetSceneByPath(Main);
            Require(main.IsValid() && main.isLoaded, "OPEN_SAVED_MAIN_FIRST");
            Require(!File.Exists("/tmp/aaris-world-upgrade/review-request.json") &&
                !BusyStatus("/tmp/aaris-world-upgrade/review-status.json", "capturing", "loading") &&
                !BusyStatus("/tmp/aaris-world-upgrade/mobile-audit/status.json", "inspecting_native_assets", "compiling_native_gles3_programs") &&
                SessionState.GetString("Aaris.ArchitecturePlayQA.state", "").Length == 0, "ANOTHER_REVIEW_ACTIVE");
            chunkPaths = Directory.GetFiles(Chunks, "*.unity").Select(p => p.Replace('\\', '/'))
                .Where(p => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(p), "^Aaris_(District_[A-Za-z]+|ForestLookout)_Detail\\.unity$"))
                .OrderBy(p => p, StringComparer.Ordinal).ToArray();
            Require(chunkPaths.Length == 13, "EXACT_THIRTEEN_DETAIL_SCENES_REQUIRED");
            foreach (Scene scene in Scenes()) Require(!scene.isDirty && scene.isLoaded && (scene.path == Main || chunkPaths.Contains(scene.path)),
                "PRESERVE_DIRTY_UNLOADED_OR_UNRELATED_SCENE");
            originalSetup = EditorSceneManager.GetSceneManagerSetup(); originalActive = SceneManager.GetActiveScene();
            shadowMode = diagnoseShadows; shadowStateCaptured = false; shadowPipeline = null;
            originalSun = null; originalCurrentPipeline = null; originalQualityPipeline = null;
            added.Clear(); farStates.Clear(); hashes.Clear(); terrains = null; originalData = null; originalMaterials = null;
            loadIndex = profileIndex = photoIndex = 0; preparingPhoto = false; stage = "loading";
            string folder = ActiveOutput + "/" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ"); Directory.CreateDirectory(folder);
            report = new Report { status = "loading", beganUtc = DateTime.UtcNow.ToString("O"),
                beganEditorTime = EditorApplication.timeSinceStartup, unity = Application.unityVersion, reportPath = folder + "/report.json",
                operation = shadowMode ? "r03_interior_shadow_band" : "r03_terrain_backdrops" };
            if (shadowMode) report.scope = "Three native renders of the exact r03 open_detached_interior camera, with all thirteen detail scenes loaded and matching far silhouettes hidden. Variants are baseline, only assigned Sun.shadows=None, and only a temporary clone of the current URP asset with mainLightShadowmapResolution=2048 while Sun is original. No height profiles or terrain flag changes. Camera, materials, other recorded render settings and saved assets remain fixed; shader time/wind may advance naturally. Original live Sun and pipeline references/content are checked after restoration. This diagnoses the current desktop renderer; it does not certify visual quality, main-light selection or Android performance.";
            busy = true;
            try
            {
                Save();
                ReadBaseline();
                // This is the same finite Capture(Shot,string) implementation used for r03.
                // It has no authoring or scene-loading side effects; no arbitrary method name is accepted.
                capture = typeof(AarisWorldArtReview).GetMethod("Capture", BindingFlags.Static | BindingFlags.NonPublic,
                    null, new[] { typeof(AarisWorldArtReview.Shot), typeof(string) }, null);
                Require(capture != null && capture.ReturnType == typeof(AarisWorldArtReview.Frame), "NATIVE_REVIEW_CAPTURE_CONTRACT_CHANGED");
                SnapshotSources(); SceneManager.SetActiveScene(main); Save();
            }
            catch (Exception error) { AddFailure(error); Finish("failed", "PREFLIGHT_FAILED"); }
        }

        public static void Cancel() { if (busy) Finish("cancelled", "CANCELLED"); }
        static void Interrupted() { if (busy) Finish("interrupted", "EDITOR_RELOAD_OR_QUIT"); }

        static void ReadBaseline()
        {
            string cameraPath = Baseline + "/cameras.json", reportPath = Baseline + "/report.json";
            Require(File.Exists(cameraPath) && File.Exists(reportPath), "FIXED_R03_CAMERA_AND_REPORT_REQUIRED");
            var plan = JsonUtility.FromJson<AarisWorldArtReview.CameraPlan>(File.ReadAllText(cameraPath));
            var receipt = JsonUtility.FromJson<AarisWorldArtReview.Report>(File.ReadAllText(reportPath));
            Require(plan != null && plan.scene == Main && plan.width == 1280 && plan.height == 720 && plan.shots != null &&
                receipt != null && receipt.status == "captured" && receipt.phase == "after" && receipt.run == "r03" &&
                receipt.outputDirectory == Baseline && receipt.observedErrors == 0 && receipt.invalidFrames == 0 &&
                receipt.observedShaderErrors == 0 && receipt.observedCSharpErrors == 0 && receipt.completedFrames == 11 && receipt.plannedFrames == 11 &&
                receipt.sourceSceneBytesUnchanged && receipt.sceneStateRestored && receipt.houses != null && receipt.frames != null,
                "CLEAN_NATIVE_R03_RECEIPT_REQUIRED");
            shots = (shadowMode ? new[] { ShadowShot } : ShotIds).Select(id => plan.shots.Single(s => s.id == id)).ToArray();
            subjects = shots.Select(s => receipt.houses.Single(h => h.name == s.target)).ToArray();
            foreach (AarisWorldArtReview.Shot shot in shots)
            {
                Require(shot.view == (shadowMode ? "interior" : "front") && !shot.orthographic && Finite(shot.position) && Finite(shot.rotation) &&
                    shot.fieldOfView >= 20 && shot.fieldOfView <= 100 && Finite(shot.fieldOfView), "INVALID_FIXED_R03_CAMERA");
                AarisWorldArtReview.Frame frame = receipt.frames.Single(f => f.id == shot.id);
                Require(frame.file == shot.id + ".png" && frame.validation == "valid" &&
                    File.Exists(Baseline + "/" + frame.file) && Hash(Baseline + "/" + frame.file) == frame.sha256,
                    "R03_IMAGE_HASH_MISMATCH");
                AddHash(Baseline + "/" + frame.file);
            }
            string[] scenes = new[] { Main }.Concat(chunkPaths).OrderBy(p => p, StringComparer.Ordinal).ToArray();
            Require(receipt.sourceFiles != null && receipt.sourceFiles.Length == scenes.Length &&
                receipt.sourceFiles.Select(s => s.path).OrderBy(p => p, StringComparer.Ordinal).SequenceEqual(scenes), "R03_SCENE_SET_MISMATCH");
            foreach (var source in receipt.sourceFiles) Require(Hash(source.path) == source.sha256, "SAVED_SCENE_CHANGED_SINCE_R03");
            report.sourceFingerprint = Hash(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", receipt.sourceFiles
                .OrderBy(s => s.path, StringComparer.Ordinal).Select(s => s.path + "\t" + s.sha256))));
            Require(report.sourceFingerprint == receipt.sourceFingerprint, "R03_SOURCE_FINGERPRINT_MISMATCH");
            report.cameraPlanHash = Hash(cameraPath); report.baselineReportHash = Hash(reportPath);
            AddHash(cameraPath); AddHash(reportPath);
        }

        static void SnapshotSources()
        {
            var paths = new HashSet<string>(new[] { Main }.Concat(chunkPaths), StringComparer.Ordinal);
            paths.Add("ProjectSettings/QualitySettings.asset"); paths.Add("ProjectSettings/GraphicsSettings.asset");
            foreach (string settings in new[] { "ProjectSettings/QualitySettings.asset", "ProjectSettings/GraphicsSettings.asset" })
                foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(settings), @"guid:\s*([0-9a-f]{32})"))
                {
                    string asset = AssetDatabase.GUIDToAssetPath(match.Groups[1].Value);
                    if (asset.StartsWith("Assets/", StringComparison.Ordinal) && File.Exists(asset)) paths.Add(asset);
                }
            foreach (string path in AssetDatabase.GetDependencies(paths.Where(p => p.StartsWith("Assets/", StringComparison.Ordinal)).ToArray(), true))
                if (path.StartsWith("Assets/", StringComparison.Ordinal) && File.Exists(path)) paths.Add(path);
            paths.Add("Assets/AarisWorld/Editor/AarisWorldArtReview.cs");
            paths.Add("Assets/AarisWorld/Editor/AarisTerrainBackdropDiagnostic.cs");
            foreach (string path in paths.ToArray()) if (File.Exists(path + ".meta")) paths.Add(path + ".meta");
            foreach (string path in paths) AddHash(path);
            report.sourceFiles = hashes.OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => new AarisWorldArtReview.SourceFile { path = p.Key, sha256 = p.Value }).ToArray();
        }

        static void Tick()
        {
            if (!busy || finishing) return;
            try
            {
                if (EditorApplication.timeSinceStartup - report.beganEditorTime > Deadline) { Finish("failed", "WALL_CLOCK_TIMEOUT"); return; }
                Require(!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling, "EDITOR_STATE_CHANGED");
                if (EditorApplication.isUpdating) return;
                if (stage == "loading")
                {
                    if (loadIndex < chunkPaths.Length)
                    {
                        Scene scene = SceneManager.GetSceneByPath(chunkPaths[loadIndex++]);
                        if (!scene.IsValid() || !scene.isLoaded)
                        { scene = EditorSceneManager.OpenScene(chunkPaths[loadIndex - 1], OpenSceneMode.Additive); added.Add(scene); }
                        Require(scene.IsValid() && scene.isLoaded, "DETAIL_LOAD_FAILED"); report.detailScenes++; Save(); return;
                    }
                    PrepareWorld(); stage = shadowMode ? "photos" : "profiles";
                    report.status = shadowMode ? "capturing_shadow_variants" : "profiling_native_terrain"; Save(); return;
                }
                if (stage == "profiles")
                {
                    if (profileIndex < ShotIds.Length * Offsets.Length) { ProfileLine(profileIndex++); Save(); return; }
                    stage = "photos"; report.status = "capturing_instancing_pairs"; Save(); return;
                }
                if (photoIndex == (shadowMode ? 3 : 6))
                { Finish("captured", shadowMode ? "SHADOW_VARIANTS_COMPLETE_REQUIRES_IMAGE_REVIEW" : "DIAGNOSTIC_COMPLETE_REQUIRES_IMAGE_AND_PROFILE_REVIEW"); return; }
                if (!preparingPhoto)
                {
                    AssertTerrainReferences(); bool flag = photoIndex % 2 == 0;
                    if (shadowMode) PrepareShadowVariant(photoIndex);
                    else foreach (Terrain terrain in terrains) terrain.drawInstanced = flag;
                    preparingPhoto = true; settleUpdates = 0; readyAt = EditorApplication.timeSinceStartup + .25;
                    report.activeItem = shadowMode ? ShadowShot + "_" + ShadowVariant(photoIndex) :
                        ShotIds[photoIndex / 2] + (flag ? "_instanced" : "_non_instanced"); Save(); return;
                }
                if (++settleUpdates < 2 || EditorApplication.timeSinceStartup < readyAt) return;
                if (shadowMode) CaptureShadowFrame(photoIndex++); else CapturePairFrame(photoIndex++);
                preparingPhoto = false; Save();
                if (EditorApplication.timeSinceStartup - report.beganEditorTime > Deadline) Finish("failed", "WALL_CLOCK_TIMEOUT");
            }
            catch (Exception error) { AddFailure(error); Finish("failed", "NATIVE_DIAGNOSTIC_FAILED"); }
        }

        static void PrepareWorld()
        {
            SceneManager.SetActiveScene(main);
            var roots = new List<GameObject>();
            foreach (string path in chunkPaths)
                roots.AddRange(SceneManager.GetSceneByPath(path).GetRootGameObjects());
            var names = new HashSet<string>(roots.Select(r => r.name), StringComparer.Ordinal);
            for (int i = 0; i < subjects.Length; i++)
            {
                AarisWorldArtReview.House subject = subjects[i]; GameObject[] matches = roots.Where(r => r.name == subject.name).ToArray();
                Require(matches.Length == 1, "NATIVE_TARGET_MISSING_OR_AMBIGUOUS"); GameObject live = matches[0];
                var mesh = live.GetComponent<MeshFilter>();
                Require(live.scene.path == subject.scene && Vector3.Distance(live.transform.position, subject.position) < .003f &&
                    Quaternion.Angle(live.transform.rotation, Quaternion.Euler(subject.rotation)) < .02f &&
                    Vector3.Distance(live.transform.lossyScale, subject.scale) < .003f && mesh != null && mesh.sharedMesh != null &&
                    AssetDatabase.GetAssetPath(mesh.sharedMesh) == subject.mesh, "NATIVE_TARGET_DIFFERS_FROM_R03");
                Require((shadowMode || Flat(subject.center - shots[i].position).magnitude > 2f) && Flat(subject.center - shots[i].position).magnitude < 100f,
                    "R03_CAMERA_TARGET_DISTANCE_UNEXPECTED");
            }
            foreach (GameObject root in main.GetRootGameObjects())
                foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
                {
                    const string prefix = "__AarisFarSilhouette_";
                    if (!child.name.StartsWith(prefix, StringComparison.Ordinal) || !names.Contains(child.name.Substring(prefix.Length))) continue;
                    foreach (Renderer renderer in child.GetComponentsInChildren<Renderer>(true))
                        if (!farStates.ContainsKey(renderer)) { farStates.Add(renderer, renderer.enabled); renderer.enabled = false; }
                }
            terrains = Terrain.activeTerrains.OrderBy(t => t.name, StringComparer.Ordinal).ToArray();
            Require(terrains.Length == 4 && terrains.All(t => t.gameObject.scene == main), "FOUR_MAIN_TERRAINS_REQUIRED");
            originalData = terrains.Select(t => t.terrainData).ToArray(); originalMaterials = terrains.Select(t => t.materialTemplate).ToArray();
            report.terrains = new TerrainRecord[terrains.Length];
            for (int i = 0; i < terrains.Length; i++)
            {
                Terrain terrain = terrains[i]; TerrainData data = originalData[i]; Material material = originalMaterials[i];
                Require(data != null && material != null && material.shader != null && material.shader.name == "Universal Render Pipeline/Terrain/Lit" &&
                    material.shader.isSupported && !EditorUtility.IsDirty(data) && !EditorUtility.IsDirty(material) &&
                    data.heightmapResolution == 2049 && Vector3.Distance(data.size, new Vector3(1000, 800, 1000)) < .001f &&
                    terrain.transform.rotation == Quaternion.identity && Vector3.Distance(terrain.transform.lossyScale, Vector3.one) < .0001f,
                    "SAVED_UNMODIFIED_URP_TERRAIN_REQUIRED");
                var collider = terrain.GetComponent<TerrainCollider>();
                Require(collider != null && collider.enabled && collider.terrainData == data, "MATCHING_ENABLED_TERRAIN_COLLIDER_REQUIRED");
                string path = AssetDatabase.GetAssetPath(data);
                Require(hashes.ContainsKey(path), "TERRAIN_NOT_IN_SOURCE_SNAPSHOT");
                report.terrains[i] = new TerrainRecord { name = terrain.name, asset = path, guid = AssetDatabase.AssetPathToGUID(path),
                    material = AssetDatabase.GetAssetPath(material), shader = material.shader.name, position = terrain.transform.position, size = data.size,
                    resolution = data.heightmapResolution, heightmapPixelError = terrain.heightmapPixelError, originalDrawInstanced = terrain.drawInstanced,
                    heightHashBefore = HeightHash(data), treeHashBefore = TreeHash(data), materialHashBefore = MaterialHash(material) };
            }
            report.settingsAtStart = CurrentSettings();
            if (shadowMode)
            {
                originalSun = RenderSettings.sun;
                originalCurrentPipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                originalQualityPipeline = QualitySettings.renderPipeline;
                Require(originalSun != null && originalSun.type == LightType.Directional && originalSun.enabled &&
                    originalSun.shadows != LightShadows.None && originalCurrentPipeline != null && originalCurrentPipeline.supportsMainLightShadows,
                    "ASSIGNED_DIRECTIONAL_SHADOW_SUN_AND_URP_REQUIRED");
                originalSunShadows = originalSun.shadows;
                originalPipelineJson = EditorJsonUtility.ToJson(originalCurrentPipeline);
                originalSunJson = EditorJsonUtility.ToJson(originalSun);
                report.originalPipelineHash = Hash(System.Text.Encoding.UTF8.GetBytes(originalPipelineJson));
                report.originalSunHash = Hash(System.Text.Encoding.UTF8.GetBytes(originalSunJson));
                shadowStateCaptured = true;
            }
        }

        static void ProfileLine(int index)
        {
            int shotIndex = index / Offsets.Length; AarisWorldArtReview.House subject = subjects[shotIndex];
            Vector3 direction = Flat(Quaternion.Euler(shots[shotIndex].rotation) * Vector3.forward).normalized;
            Vector3 right = Vector3.Cross(Vector3.up, direction);
            float farExtent = Mathf.Abs(direction.x) * subject.size.x * .5f + Mathf.Abs(direction.z) * subject.size.z * .5f;
            Vector3 origin = Flat(subject.center) + direction * (farExtent + 1f) + right * Offsets[index % Offsets.Length];
            var summary = new Profile { id = ShotIds[shotIndex] + "_line_" + (index % Offsets.Length), target = subject.name,
                origin = origin, direction = direction, lateralOffset = Offsets[index % Offsets.Length] };
            var points = new Point[ProfileLength + 1];
            for (int k = 0; k < points.Length; k++)
            {
                Vector3 position = origin + direction * k; var point = new Point { distance = k, position = position }; points[k] = point;
                Terrain terrain = terrains.FirstOrDefault(t => Contains(t, position));
                if (terrain == null) { point.failure = "outside_native_tiles"; summary.missingTerrain++; continue; }
                TerrainData data = terrain.terrainData; Vector3 local = position - terrain.transform.position;
                float u = local.x / data.size.x, v = local.z / data.size.z;
                point.terrain = terrain.name; point.dataHeight = terrain.transform.position.y + data.GetInterpolatedHeight(u, v);
                point.position.y = point.dataHeight; point.dataNormal = data.GetInterpolatedNormal(u, v).normalized;
                point.nativeSteepness = data.GetSteepness(u, v); summary.samples++;
                summary.maximumNativeSteepness = Mathf.Max(summary.maximumNativeSteepness, point.nativeSteepness);
                if (k > 0 && points[k - 1].terrain != null) summary.maximumSampledGrade = Mathf.Max(summary.maximumSampledGrade,
                    Mathf.Atan(Mathf.Abs(point.dataHeight - points[k - 1].dataHeight)) * Mathf.Rad2Deg);
                var collider = terrain.GetComponent<TerrainCollider>();
                var ray = new Ray(new Vector3(position.x, terrain.transform.position.y + data.size.y + 10, position.z), Vector3.down);
                if (collider == null || !collider.enabled || collider.terrainData != data || !collider.Raycast(ray, out RaycastHit hit, data.size.y + 30))
                { point.failure = "matching_native_terrain_collider_missed"; summary.missingCollider++; continue; }
                point.colliderHit = true; point.colliderHeight = hit.point.y; point.colliderNormal = hit.normal;
                point.colliderSteepness = Vector3.Angle(Vector3.up, hit.normal);
                point.absoluteHeightDifference = Mathf.Abs(point.colliderHeight - point.dataHeight);
                point.normalAngleDifference = Vector3.Angle(point.dataNormal, hit.normal);
                summary.maximumColliderSteepness = Mathf.Max(summary.maximumColliderSteepness, point.colliderSteepness);
                summary.maximumHeightDifference = Mathf.Max(summary.maximumHeightDifference, point.absoluteHeightDifference);
                summary.maximumNormalAngleDifference = Mathf.Max(summary.maximumNormalAngleDifference, point.normalAngleDifference);
                if (point.absoluteHeightDifference > .05f) summary.differencesAbove5cm++;
            }
            summary.file = summary.id + ".json";
            string path = Path.Combine(Path.GetDirectoryName(report.reportPath), summary.file);
            File.WriteAllText(path, JsonUtility.ToJson(new ProfileFile { summary = summary, points = points }, true)); summary.sha256 = Hash(path);
            Append(ref report.profiles, summary); report.profilesCompleted = report.profiles.Length;
        }

        static void CapturePairFrame(int index)
        {
            bool flag = index % 2 == 0; AarisWorldArtReview.Shot shot = JsonUtility.FromJson<AarisWorldArtReview.Shot>(JsonUtility.ToJson(shots[index / 2]));
            shot.id += flag ? "_instanced" : "_non_instanced";
            var photo = new Photo { id = shot.id, target = shot.target, camera = shot, drawInstanced = flag, errorsBefore = report.observedErrors,
                beganUtc = DateTime.UtcNow.ToString("O"), beganEditorTime = EditorApplication.timeSinceStartup };
            double began = EditorApplication.timeSinceStartup; Settings before = CurrentSettings();
            try
            {
                AssertTerrainReferences(); photo.stateMatched = terrains.All(t => t.drawInstanced == flag);
                Require(photo.stateMatched && SameSettings(report.settingsAtStart, before), "A_B_CONTEXT_CHANGED");
                photo.materialSignatureBefore = MaterialsSignature();
                Require(photo.materialSignatureBefore == string.Join("|", report.terrains.Select(t => t.materialHashBefore)), "A_B_MATERIAL_DIFFERS_FROM_INITIAL_STATE");
                photo.frame = (AarisWorldArtReview.Frame)capture.Invoke(null, new object[] { shot, Path.GetDirectoryName(report.reportPath) });
                AssertTerrainReferences(); photo.stateMatched &= terrains.All(t => t.drawInstanced == flag);
                photo.materialSignatureAfter = MaterialsSignature();
                photo.settingsStable = SameSettings(before, CurrentSettings()) && photo.frame.settingsStableDuringCapture;
                Require(photo.stateMatched && photo.settingsStable && photo.materialSignatureBefore == photo.materialSignatureAfter,
                    "A_B_STATE_OR_MATERIAL_CHANGED_DURING_CAPTURE");
                if (photo.frame.validation != "valid") photo.failure = photo.frame.validation;
            }
            catch (Exception error)
            {
                Exception detail = error is TargetInvocationException && error.InnerException != null ? error.InnerException : error;
                photo.failure = detail.GetType().Name + ": " + detail.Message;
            }
            finally
            {
                RestoreTerrainFlags(); photo.errorsAfter = report.observedErrors; photo.wallSeconds = EditorApplication.timeSinceStartup - began;
                if (photo.errorsAfter != photo.errorsBefore) photo.failure = "NATIVE_ERRORS_DURING_CAPTURE";
                if (photo.failure != null) { report.invalidPhotos++; Append(ref report.failures, photo.id + ": " + photo.failure); }
                Append(ref report.photos, photo); report.photosCompleted = report.photos.Length;
            }
        }

        static string ShadowVariant(int index) => index == 0 ? "baseline" : index == 1 ? "sun_shadows_none" : "main_shadow_atlas_2048";

        static void PrepareShadowVariant(int index)
        {
            Require(index >= 0 && index < 3 && shadowStateCaptured && originalSun != null && originalCurrentPipeline != null &&
                RenderSettings.sun == originalSun && QualitySettings.renderPipeline == originalQualityPipeline &&
                GraphicsSettings.currentRenderPipeline == originalCurrentPipeline && SameSettings(report.settingsAtStart, CurrentSettings()) &&
                EditorJsonUtility.ToJson(originalSun) == originalSunJson && EditorJsonUtility.ToJson(originalCurrentPipeline) == originalPipelineJson,
                "SHADOW_BASELINE_CONTEXT_CHANGED");
            if (index == 1) originalSun.shadows = LightShadows.None;
            if (index == 2)
            {
                shadowPipeline = UnityEngine.Object.Instantiate(originalCurrentPipeline);
                shadowPipeline.name = "Aaris shadow-band atlas diagnostic (temporary; not saved)";
                shadowPipeline.hideFlags = HideFlags.HideAndDontSave;
                shadowPipeline.mainLightShadowmapResolution = 2048;
                expectedCloneJson = EditorJsonUtility.ToJson(shadowPipeline);
                report.temporaryPipelineOnlyAllowedFields = shadowPipeline.mainLightShadowmapResolution == 2048 &&
                    NormalizedPipelineJson(originalPipelineJson) == NormalizedPipelineJson(expectedCloneJson);
                Require(report.temporaryPipelineOnlyAllowedFields, "CLONE_CHANGED_NON_ALLOWLISTED_PIPELINE_FIELDS");
                QualitySettings.renderPipeline = shadowPipeline;
            }
            expectedSunJson = EditorJsonUtility.ToJson(originalSun);
        }

        static void AssertShadowVariant(int index)
        {
            AssertTerrainReferences();
            Require(terrains.Select((t, i) => t.drawInstanced == report.terrains[i].originalDrawInstanced).All(v => v),
                "SHADOW_DIAGNOSTIC_TERRAIN_FLAGS_CHANGED");
            Settings expected = JsonUtility.FromJson<Settings>(JsonUtility.ToJson(report.settingsAtStart));
            if (index == 1) expected.sunShadows = LightShadows.None.ToString();
            if (index == 2)
            {
                Require(report.temporaryPipelineOnlyAllowedFields && shadowPipeline != null &&
                    EditorJsonUtility.ToJson(shadowPipeline) == expectedCloneJson,
                    "TEMPORARY_PIPELINE_CONTENT_CHANGED");
                expected.pipeline = shadowPipeline.name; expected.pipelineInstanceId = shadowPipeline.GetInstanceID(); expected.shadowResolution = 2048;
            }
            Require(RenderSettings.sun == originalSun && originalSun != null && EditorJsonUtility.ToJson(originalSun) == expectedSunJson &&
                originalCurrentPipeline != null && EditorJsonUtility.ToJson(originalCurrentPipeline) == originalPipelineJson &&
                QualitySettings.renderPipeline == (index == 2 ? shadowPipeline : originalQualityPipeline) &&
                GraphicsSettings.currentRenderPipeline == (index == 2 ? shadowPipeline : originalCurrentPipeline) &&
                SameSettings(expected, CurrentSettings()), "UNEXPECTED_SHADOW_VARIANT_STATE");
        }

        static void CaptureShadowFrame(int index)
        {
            var shot = JsonUtility.FromJson<AarisWorldArtReview.Shot>(JsonUtility.ToJson(shots[0]));
            shot.id += "_" + ShadowVariant(index);
            var photo = new Photo { id = shot.id, target = shot.target, camera = shot, variant = ShadowVariant(index),
                drawInstanced = terrains.All(t => t.drawInstanced), errorsBefore = report.observedErrors, beganUtc = DateTime.UtcNow.ToString("O"), beganEditorTime = EditorApplication.timeSinceStartup };
            try
            {
                AssertShadowVariant(index); photo.stateMatched = true; photo.settingsBefore = CurrentSettings();
                photo.materialSignatureBefore = MaterialsSignature();
                Require(photo.materialSignatureBefore == string.Join("|", report.terrains.Select(t => t.materialHashBefore)),
                    "SHADOW_MATERIAL_DIFFERS_FROM_INITIAL_STATE");
                photo.frame = (AarisWorldArtReview.Frame)capture.Invoke(null, new object[] { shot, Path.GetDirectoryName(report.reportPath) });
                AssertShadowVariant(index); photo.settingsAfter = CurrentSettings(); photo.materialSignatureAfter = MaterialsSignature();
                photo.settingsStable = SameSettings(photo.settingsBefore, photo.settingsAfter) && photo.frame.settingsStableDuringCapture;
                Require(photo.settingsStable && photo.materialSignatureBefore == photo.materialSignatureAfter, "SHADOW_STATE_CHANGED_DURING_CAPTURE");
                if (photo.frame.validation != "valid") photo.failure = photo.frame.validation;
            }
            catch (Exception error)
            {
                Exception detail = error is TargetInvocationException && error.InnerException != null ? error.InnerException : error;
                photo.failure = detail.GetType().Name + ": " + detail.Message;
            }
            finally
            {
                RestoreShadowState(); photo.errorsAfter = report.observedErrors;
                photo.wallSeconds = EditorApplication.timeSinceStartup - photo.beganEditorTime;
                if (photo.errorsAfter != photo.errorsBefore) photo.failure = "NATIVE_ERRORS_DURING_CAPTURE";
                if (photo.failure != null) { report.invalidPhotos++; Append(ref report.failures, photo.id + ": " + photo.failure); }
                Append(ref report.photos, photo); report.photosCompleted = report.photos.Length;
            }
        }

        // EditorJsonUtility serializes these three scalar fields once on a URP asset.
        // All other serialized content, including renderer references, must match exactly.
        static string NormalizedPipelineJson(string json)
        {
            const string pattern = @"""(m_Name|m_ObjectHideFlags|m_MainLightShadowmapResolution)""\s*:\s*(""(?:\\.|[^""\\])*""|-?\d+)";
            var matches = System.Text.RegularExpressions.Regex.Matches(json, pattern);
            Require(matches.Count == 3 && matches.Cast<System.Text.RegularExpressions.Match>()
                .Select(m => m.Groups[1].Value).Distinct().Count() == 3, "URP_SERIALIZED_SHADOW_FIELD_CONTRACT_CHANGED");
            return System.Text.RegularExpressions.Regex.Replace(json, pattern, m => "\"" + m.Groups[1].Value + "\":null");
        }

        static void RestoreShadowState()
        {
            if (!shadowStateCaptured) return;
            bool restored = true;
            try { if (originalSun != null) originalSun.shadows = originalSunShadows; else restored = false; }
            catch (Exception error) { AddFailure(error); restored = false; }
            try { QualitySettings.renderPipeline = originalQualityPipeline; }
            catch (Exception error) { AddFailure(error); restored = false; }
            try
            {
                if (shadowPipeline != null && QualitySettings.renderPipeline != shadowPipeline &&
                    GraphicsSettings.currentRenderPipeline != shadowPipeline)
                { UnityEngine.Object.DestroyImmediate(shadowPipeline); shadowPipeline = null; }
            }
            catch (Exception error) { AddFailure(error); restored = false; }
            try
            {
                restored &= originalSun != null && RenderSettings.sun == originalSun && EditorJsonUtility.ToJson(originalSun) == originalSunJson &&
                    originalCurrentPipeline != null && EditorJsonUtility.ToJson(originalCurrentPipeline) == originalPipelineJson &&
                    QualitySettings.renderPipeline == originalQualityPipeline && GraphicsSettings.currentRenderPipeline == originalCurrentPipeline &&
                    shadowPipeline == null && SameSettings(report.settingsAtStart, CurrentSettings());
            }
            catch (Exception error) { AddFailure(error); restored = false; }
            report.shadowStateRestored = restored;
            if (!restored) Append(ref report.failures, "SHADOW_STATE_RESTORATION_FAILED");
        }

        static void AssertTerrainReferences()
        {
            Require(terrains != null && terrains.Length == 4, "TERRAIN_SET_LOST");
            for (int i = 0; i < terrains.Length; i++) Require(terrains[i] != null && terrains[i].terrainData == originalData[i] &&
                terrains[i].materialTemplate == originalMaterials[i] && originalMaterials[i] != null && originalMaterials[i].shader != null &&
                originalMaterials[i].shader.name == "Universal Render Pipeline/Terrain/Lit" &&
                Vector3.Distance(terrains[i].transform.position, report.terrains[i].position) < .0001f &&
                terrains[i].transform.rotation == Quaternion.identity && Vector3.Distance(terrains[i].transform.lossyScale, Vector3.one) < .0001f &&
                originalData[i].heightmapResolution == report.terrains[i].resolution && originalData[i].size == report.terrains[i].size &&
                terrains[i].heightmapPixelError == report.terrains[i].heightmapPixelError, "TERRAIN_REFERENCE_POSE_OR_LOD_CHANGED");
        }
        static void RestoreTerrainFlags()
        {
            if (terrains == null || report.terrains == null) return;
            for (int i = 0; i < terrains.Length; i++) if (terrains[i] != null && report.terrains[i] != null)
            {
                try { terrains[i].drawInstanced = report.terrains[i].originalDrawInstanced; }
                catch (Exception error) { AddFailure(error); }
            }
        }

        static void Finish(string outcome, string reason)
        {
            if (!busy || finishing) return; finishing = true;
            report.status = outcome; report.reason = reason;
            RestoreShadowState();
            try
            {
                RestoreTerrainFlags(); report.terrainFlagsRestored = true;
                report.nativeTerrainContentUnchanged = terrains != null && report.terrains != null && report.terrains.Length == 4;
                if (report.nativeTerrainContentUnchanged && report.terrains.All(t => t != null)) AssertTerrainReferences();
                if (terrains != null && report.terrains != null)
                    for (int i = 0; i < terrains.Length; i++)
                    {
                        TerrainRecord row = report.terrains[i]; if (row == null) { report.nativeTerrainContentUnchanged = false; continue; }
                        row.restoredDrawInstanced = terrains[i] != null && terrains[i].drawInstanced == row.originalDrawInstanced;
                        report.terrainFlagsRestored &= row.restoredDrawInstanced;
                        if (originalData[i] == null || originalMaterials[i] == null) { report.nativeTerrainContentUnchanged = false; continue; }
                        row.heightHashAfter = HeightHash(originalData[i]); row.treeHashAfter = TreeHash(originalData[i]);
                        row.materialHashAfter = MaterialHash(originalMaterials[i]);
                        row.contentUnchanged = row.heightHashBefore == row.heightHashAfter && row.treeHashBefore == row.treeHashAfter &&
                            row.materialHashBefore == row.materialHashAfter;
                        report.nativeTerrainContentUnchanged &= row.contentUnchanged;
                    }
            }
            catch (Exception error) { AddFailure(error); report.terrainFlagsRestored = report.nativeTerrainContentUnchanged = false; }
            try
            {
                report.rendererFlagsRestored = true;
                foreach (var state in farStates)
                {
                    if (state.Key == null) { report.rendererFlagsRestored = false; continue; }
                    try { state.Key.enabled = state.Value; report.rendererFlagsRestored &= state.Key.enabled == state.Value; }
                    catch (Exception error) { AddFailure(error); report.rendererFlagsRestored = false; }
                }
                bool preservedDirty = Scenes().Any(s => s.isDirty);
                for (int i = added.Count - 1; i >= 0; i--)
                    if (added[i].IsValid() && added[i].isLoaded && !added[i].isDirty) EditorSceneManager.CloseScene(added[i], true);
                if (originalActive.IsValid() && originalActive.isLoaded) SceneManager.SetActiveScene(originalActive);
                SceneSetup[] now = EditorSceneManager.GetSceneManagerSetup();
                report.sceneSetupRestored = !preservedDirty && now.Length == originalSetup.Length && now.Select((s, i) =>
                    s.path == originalSetup[i].path && s.isLoaded == originalSetup[i].isLoaded && s.isActive == originalSetup[i].isActive).All(v => v);
            }
            catch (Exception error) { AddFailure(error); report.sceneSetupRestored = false; }
            try { report.sourceFilesUnchanged = hashes.All(h => File.Exists(h.Key) && Hash(h.Key) == h.Value); }
            catch (Exception error) { AddFailure(error); report.sourceFilesUnchanged = false; }
            try
            {
                report.settingsAtFinish = CurrentSettings();
                report.settingsUnchanged = report.settingsAtStart == null || SameSettings(report.settingsAtStart, report.settingsAtFinish);
            }
            catch (Exception error) { AddFailure(error); report.settingsUnchanged = false; }
            report.elapsedSeconds = EditorApplication.timeSinceStartup - report.beganEditorTime; report.finishedUtc = DateTime.UtcNow.ToString("O");
            if (report.elapsedSeconds > Deadline) { Append(ref report.failures, "WALL_CLOCK_TIMEOUT"); report.status = "failed"; }
            if (!report.sourceFilesUnchanged || !report.nativeTerrainContentUnchanged || !report.terrainFlagsRestored ||
                !report.rendererFlagsRestored || !report.sceneSetupRestored || !report.settingsUnchanged ||
                (shadowMode && !report.shadowStateRestored) || report.observedErrors > 0 || report.failures.Length > 0)
                report.status = "failed";
            if (report.status == "captured" && (report.profilesCompleted != (shadowMode ? 0 : 15) || report.photosCompleted != (shadowMode ? 3 : 6) || report.invalidPhotos > 0 ||
                report.profiles.Any(p => p.missingTerrain > 0 || p.missingCollider > 0))) report.status = "captured_with_incomplete_or_invalid_evidence";
            try { Save(); }
            finally { busy = false; finishing = false; stage = ""; added.Clear(); farStates.Clear(); }
        }

        static string HeightHash(TerrainData data)
        {
            float[,] values = data.GetHeights(0, 0, data.heightmapResolution, data.heightmapResolution);
            var bytes = new byte[values.Length * sizeof(float)]; Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length); return Hash(bytes);
        }
        static string TreeHash(TerrainData data)
        {
            using (var stream = new MemoryStream()) using (var writer = new BinaryWriter(stream))
            {
                foreach (TreeInstance tree in data.treeInstances)
                {
                    writer.Write(tree.position.x); writer.Write(tree.position.y); writer.Write(tree.position.z);
                    writer.Write(tree.widthScale); writer.Write(tree.heightScale); writer.Write(tree.rotation); writer.Write(tree.prototypeIndex);
                    writer.Write(tree.color.r); writer.Write(tree.color.g); writer.Write(tree.color.b); writer.Write(tree.color.a);
                    writer.Write(tree.lightmapColor.r); writer.Write(tree.lightmapColor.g); writer.Write(tree.lightmapColor.b); writer.Write(tree.lightmapColor.a);
                }
                writer.Flush(); return Hash(stream.ToArray());
            }
        }
        static string MaterialHash(Material material) => Hash(System.Text.Encoding.UTF8.GetBytes(EditorJsonUtility.ToJson(material)));
        static string MaterialsSignature() => string.Join("|", originalMaterials.Select(MaterialHash));
        static Settings CurrentSettings()
        {
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset; int quality = QualitySettings.GetQualityLevel(); Light sun = RenderSettings.sun;
            return new Settings { device = SystemInfo.graphicsDeviceName, api = SystemInfo.graphicsDeviceType.ToString(), qualityIndex = quality,
                quality = quality >= 0 && quality < QualitySettings.names.Length ? QualitySettings.names[quality] : "unknown",
                pipeline = pipeline != null ? pipeline.name : "unassigned", pipelineInstanceId = pipeline != null ? pipeline.GetInstanceID() : 0,
                renderScale = pipeline != null ? pipeline.renderScale : 1, msaa = pipeline != null ? pipeline.msaaSampleCount : QualitySettings.antiAliasing,
                shadowDistance = pipeline != null ? pipeline.shadowDistance : QualitySettings.shadowDistance,
                shadowCascades = pipeline != null ? pipeline.shadowCascadeCount : QualitySettings.shadowCascades,
                shadowResolution = pipeline != null ? pipeline.mainLightShadowmapResolution : -1, mainLightShadows = pipeline != null && pipeline.supportsMainLightShadows,
                softShadows = pipeline != null && pipeline.supportsSoftShadows, lodBias = QualitySettings.lodBias,
                ambientIntensity = RenderSettings.ambientIntensity, ambientSky = RenderSettings.ambientSkyColor,
                ambientEquator = RenderSettings.ambientEquatorColor, ambientGround = RenderSettings.ambientGroundColor,
                sunIntensity = sun != null ? sun.intensity : 0, sunColour = sun != null ? sun.color : Color.black,
                sunShadows = sun != null ? sun.shadows.ToString() : "unassigned", shadowStrength = sun != null ? sun.shadowStrength : 0,
                shadowBias = sun != null ? sun.shadowBias : 0, normalBias = sun != null ? sun.shadowNormalBias : 0 };
        }
        static bool SameSettings(Settings a, Settings b) => a != null && b != null && JsonUtility.ToJson(a) == JsonUtility.ToJson(b);
        static bool Contains(Terrain terrain, Vector3 point)
        {
            Vector3 p = point - terrain.transform.position, size = terrain.terrainData.size;
            return p.x >= 0 && p.z >= 0 && p.x <= size.x && p.z <= size.z;
        }
        static Vector3 Flat(Vector3 value) => new Vector3(value.x, 0, value.z);
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
        static IEnumerable<Scene> Scenes() { for (int i = 0; i < SceneManager.sceneCount; i++) yield return SceneManager.GetSceneAt(i); }
        static void Require(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
        static void AddHash(string path) { Require(File.Exists(path), "SOURCE_FILE_MISSING"); if (!hashes.ContainsKey(path)) hashes.Add(path, Hash(path)); }
        static string Hash(string path) { using (var input = File.OpenRead(path)) using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(input)); }
        static string Hash(byte[] bytes) { using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(bytes)); }
        static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        static void Append<T>(ref T[] values, T value) { int n = values.Length; Array.Resize(ref values, n + 1); values[n] = value; }
        static void AddFailure(Exception error) { if (report != null && report.failures.Length < 64) Append(ref report.failures, error.GetType().Name + ": " + error.Message); }
        static bool BusyStatus(string path, params string[] states) => File.Exists(path) && states.Any(s => File.ReadAllText(path).Contains("\"status\": \"" + s + "\""));
        static void Save()
        {
            string json = JsonUtility.ToJson(report, true); File.WriteAllText(report.reportPath, json); File.WriteAllText(ActiveOutput + "/status.json", json);
        }
        static void OnLog(string message, string stack, LogType kind)
        {
            if (!busy || (kind != LogType.Error && kind != LogType.Exception && kind != LogType.Assert)) return;
            report.observedErrors++;
            if (System.Text.RegularExpressions.Regex.IsMatch(message ?? "", @"\berror\s+CS\d{4}\b")) report.observedCSharpErrors++;
            if ((message ?? "").IndexOf("shader", StringComparison.OrdinalIgnoreCase) >= 0) report.observedShaderErrors++;
            if (report.errors.Length < 64) Append(ref report.errors, message);
        }
    }
}
#endif
