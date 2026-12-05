#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Real saved-world camera evidence, including the native additive detail scenes.
    /// Reads one local request; writes only private /tmp PNG/JSON evidence. Never saves
    /// assets or scenes, changes runtime code, or interprets an image as a gameplay test.
    /// </summary>
    [InitializeOnLoad]
    public static class AarisWorldArtReview
    {
        const string MainScene = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string ChunkFolder = "Assets/AarisWorld/Scenes/Chunks";
        const string Folder = "/tmp/aaris-world-upgrade";
        const string RequestFile = Folder + "/review-request.json";
        const string StatusFile = Folder + "/review-status.json";
        const string OpenMeshGuid = "54220d323b5b8c210a866d77e95144b7";
        const int Width = 1280, Height = 720;
        static readonly string[] Types = {
            "a_frame_cabin", "bungalow_house", "pitched_roof_cottage",
            "detached_two_storey_house", "garage_apartment",
            "two_bedroom_garage_house", "row_three_townhouses", "open_detached"
        };
        static readonly Regex SafeId = new Regex("^[A-Za-z0-9_-]{1,96}$");
        static readonly Regex ChunkName = new Regex("^Aaris_(District_[A-Za-z]+|ForestLookout)_Detail\\.unity$");
        static readonly Regex CompilerError = new Regex(@"\berror\s+CS\d{4}\b");
        static readonly string[] HouseViews = { "front", "rear", "side", "interior", "roof", "street",
            "stairs_lower", "stairs_upper", "district", "wall_detail", "foundation", "entry_interior", "window_view", "upper_room" };

        [Serializable] public sealed class Request
        {
            public string operation = "inventory";
            public string phase = "before";
            public string run = "r01";
            public string baselineRun = "r01";
            public string baselinePhase = "before";
            public string target;
            public string view = "front";
            public string shot;
            public bool includeInteriors = true;
            public CaptureSelection[] selections;
        }
        [Serializable] public sealed class CaptureSelection
        {
            public string target, view;
        }
        [Serializable] public sealed class House
        {
            public string name, type, scene, mesh;
            public Vector3 position, rotation, scale, center, size;
            public int lods, materialSlots;
        }
        [Serializable] public sealed class Shot
        {
            public string id, target, type, view;
            public string supplementalEvidence, sourceRoute;
            public Vector3 supportedFeet, structuralAim;
            public Vector3 position, rotation;
            public float fieldOfView = 58f, orthographicSize, farClipPlane;
            public bool orthographic;
        }
        [Serializable] public sealed class CameraPlan
        {
            public string scene = MainScene;
            public string context = "SAVED_NATIVE_ASSETS_WITH_ALL_ADDITIVE_DETAIL_LOADED";
            public int width = Width, height = Height;
            public Shot[] shots;
        }
        [Serializable] public sealed class Frame
        {
            public string id, file, sha256, validation;
            public float luminanceDeviation, magentaFraction, blackFraction, whiteFraction;
            public int pngBytes;
            public CaptureSettings settingsBefore, settingsAfter;
            public bool settingsStableDuringCapture;
        }
        [Serializable] public sealed class CaptureSettings
        {
            public string actualGraphicsDeviceName, activeQuality, pipelineName;
            public int qualityIndex;
            public bool urpSettingsAvailable;
            public float renderScale, shadowDistance;
        }
        [Serializable] public sealed class SourceFile
        {
            public string path, sha256;
        }
        [Serializable] public sealed class TerrainRenderEnvironment
        {
            public string name, scene, materialName, runtimeShaderName;
            public bool materialAssigned, shaderAssigned, isSupported, drawInstanced;
        }
        [Serializable] public sealed class ShaderSourceEnvironment
        {
            public string path, sha256;
            public bool exists;
        }
        [Serializable] public sealed class RenderEnvironment
        {
            public string observedUtc, pipelineName;
            public string scope = "Read-only observation after Main and all detail scenes load, before inventory/photo planning. " +
                "Terrain shaders are read from their live materialTemplate; an unassigned template is reported, not inferred. " +
                "Shader support and shadow settings do not certify visible shadows or stability across every later frame.";
            public bool urpAvailable, supportsMainLightShadows, supportsSoftShadows;
            public int shadowCascadeCount, mainLightShadowmapResolution;
            public bool sunAssigned, sunEnabled;
            public string sunName, sunShadows;
            public float sunShadowStrength, sunShadowBias, sunShadowNormalBias, sunIntensity;
            public TerrainRenderEnvironment[] terrains;
            public ShaderSourceEnvironment[] shaderSources;
        }
        [Serializable] public sealed class Report
        {
            public string status, reason, operation, phase, run, updatedUtc, unityVersion, graphicsDevice;
            public string sourceFingerprint;
            public string actualGraphicsDeviceName, activeQuality, pipelineName;
            public int qualityIndex;
            public bool urpSettingsAvailable;
            public float renderScale, shadowDistance;
            public CaptureSettings settingsAtStart, settingsAtFinish;
            public RenderEnvironment renderEnvironment;
            public string evidenceScope = "Native saved asset camera review only; not Play Mode, collision, full compile, or target-device performance certification.";
            public int terrainTiles, detailScenes, residentialRoots, completedFrames, plannedFrames;
            public int observedErrors, observedShaderErrors, observedCSharpErrors;
            public int invalidFrames;
            public bool captureSettingsVaried;
            public bool sourceSceneBytesUnchanged, sceneStateRestored;
            public string activeShot, outputDirectory, failureTarget, failureView;
            public House[] houses;
            public Frame[] frames;
            public SourceFile[] sourceFiles;
        }

        static readonly Dictionary<string, GameObject> buildings = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        static Dictionary<string, AarisBattleRoyaleHouseBaker.House> authoredHomes;
        static Request request;
        static Report report;
        static CameraPlan plan;
        static int cursor;
        static double nextPoll, began;
        static bool busy, ownsReloadLock;
        static bool finiteCaptureRunning;
        static readonly HashSet<object> compilationContexts = new HashSet<object>();
        static Scene previousActive;
        static readonly List<Scene> addedScenes = new List<Scene>();
        static readonly List<GameObject> activatedVisuals = new List<GameObject>();
        static readonly Dictionary<Renderer, bool> rendererStates = new Dictionary<Renderer, bool>();
        static readonly Dictionary<string, string> sourceHashes = new Dictionary<string, string>();
        static readonly List<Frame> frames = new List<Frame>();
        static readonly Dictionary<string, GameObject> homes = new Dictionary<string, GameObject>(StringComparer.Ordinal);

        static AarisWorldArtReview()
        {
            EditorApplication.update += Tick;
            Application.logMessageReceived += OnLog;
            AssemblyReloadEvents.beforeAssemblyReload += BeforeReload;
            EditorApplication.quitting += BeforeReload;
            CompilationPipeline.compilationStarted += context => compilationContexts.Add(context);
            CompilationPipeline.compilationFinished += context => compilationContexts.Remove(context);
        }

        // Suitable for -executeMethod; the request remains the only operation input.
        [MenuItem("Aaris/World Art/Process private review request")]
        public static void Begin() { Tick(); }

        [MenuItem("Aaris/World Art/Cancel current native review")]
        public static void Cancel() { if (busy) Finish("failed", "OPERATOR_CANCELLED_CAPTURE"); }

        // Explicit finite batch request. This path is separate from the watched
        // request file, so Editor.update cannot claim it before -executeMethod.
        public static void PrepareSavedMainAndCaptureFinite()
        {
            Require(Application.isBatchMode && Environment.GetCommandLineArgs().Count(a => a == "-quit") == 1,
                "FINITE_CAPTURE_REQUIRES_BATCHMODE_AND_QUIT");
            Require(!finiteCaptureRunning && !busy && !ownsReloadLock && !EditorApplication.isCompiling &&
                !EditorApplication.isUpdating && !EditorApplication.isPlayingOrWillChangePlaymode,
                "FINITE_CAPTURE_REQUIRES_IDLE_EDITOR");
            PrepareSavedMainForReview();
            CaptureFinite();
        }

        public static void CaptureFinite()
        {
            Require(!finiteCaptureRunning && !busy && !ownsReloadLock && !EditorApplication.isCompiling &&
                !EditorApplication.isUpdating && !EditorApplication.isPlayingOrWillChangePlaymode,
                "FINITE_CAPTURE_REQUIRES_IDLE_EDITOR");
            Require(!File.Exists(RequestFile), "WATCHED_CAPTURE_REQUEST_PRESERVED");
            string[] args = Environment.GetCommandLineArgs();
            const string argument = "-aarisWorldReviewRequest";
            Require(args.Count(a => a == argument) == 1, "ONE_FINITE_REQUEST_ARGUMENT_REQUIRED");
            int index = Array.IndexOf(args, argument);
            Require(index + 1 < args.Length, "FINITE_REQUEST_PATH_REQUIRED");
            string requestPath = Path.GetFullPath(args[index + 1]);
            Require(requestPath.StartsWith("/tmp/", StringComparison.Ordinal) && File.Exists(requestPath), "FINITE_REQUEST_MUST_BE_EXISTING_TMP_FILE");
            Request incoming = JsonUtility.FromJson<Request>(File.ReadAllText(requestPath));
            Require(incoming != null && new[] { "repeat", "house", "selection" }.Contains(incoming.operation), "FINITE_PHOTO_OPERATION_REQUIRED");
            Report previousReport = report;
            finiteCaptureRunning = true;
            try
            {
                Start(incoming);
                Require(busy && !ReferenceEquals(report, previousReport) && plan != null && plan.shots != null && plan.shots.Length > 0,
                    "FINITE_CAPTURE_DID_NOT_OWN_PLAN");
                Report ownedReport = report;
                while (cursor < plan.shots.Length)
                {
                    Require(busy && ReferenceEquals(report, ownedReport) && ownsReloadLock && compilationContexts.Count == 0 &&
                        !EditorApplication.isUpdating && !EditorApplication.isPlayingOrWillChangePlaymode,
                        "FINITE_CAPTURE_STATE_INTERRUPTED");
                    Require(EditorApplication.timeSinceStartup - began < 1800, "CAPTURE_DEADLINE_REACHED");
                    Shot shot = plan.shots[cursor];
                    report.activeShot = shot.id; WriteStatus();
                    Frame frame = Capture(shot, report.outputDirectory);
                    frames.Add(frame);
                    if (frame.validation != "valid") report.invalidFrames++;
                    if (!frame.settingsStableDuringCapture || !SameSettings(report.settingsAtStart, frame.settingsBefore))
                        report.captureSettingsVaried = true;
                    report.completedFrames = ++cursor; WriteStatus();
                }
                Require(busy && ReferenceEquals(report, ownedReport) && ownsReloadLock && compilationContexts.Count == 0 &&
                    !EditorApplication.isUpdating && !EditorApplication.isPlayingOrWillChangePlaymode,
                    "FINITE_CAPTURE_STATE_INTERRUPTED");
                Require(EditorApplication.timeSinceStartup - began < 1800, "CAPTURE_DEADLINE_REACHED");
                string status = report.invalidFrames > 0 ? "captured_with_invalid_frames" :
                    report.observedErrors > 0 ? "captured_with_errors" : "captured";
                Finish(status, status == "captured" ? "REAL_NATIVE_CAMERA_IMAGES_READY_FOR_VISUAL_REVIEW" : "FINITE_CAPTURE_DIAGNOSTICS_REQUIRE_REVIEW");
            }
            catch (Exception error)
            {
                if (!ReferenceEquals(report, previousReport) && busy)
                {
                    RecordPrivateException(error);
                    Finish("failed", SafeFailure(error));
                }
                throw;
            }
            finally
            {
                try
                {
                    if (!ReferenceEquals(report, previousReport) && busy)
                        Finish("failed", "FINITE_CAPTURE_DID_NOT_REACH_TERMINAL_STATUS");
                }
                finally { finiteCaptureRunning = false; }
            }
            Require(!ReferenceEquals(report, previousReport) && report != null && report.status == "captured" &&
                report.plannedFrames > 0 && report.completedFrames == report.plannedFrames &&
                report.frames != null && report.frames.Length == report.plannedFrames && report.frames.All(f => f.validation == "valid" && f.settingsStableDuringCapture) &&
                report.invalidFrames == 0 && report.observedErrors == 0 && report.observedShaderErrors == 0 && report.observedCSharpErrors == 0 &&
                report.sourceSceneBytesUnchanged && report.sceneStateRestored && !report.captureSettingsVaried && !ownsReloadLock,
                "FINITE_CAPTURE_FAILED_NATIVE_EVIDENCE_GATES");
        }


        // Finite cold-start entry point for this project's private native review.
        // A software SceneView can hold Editor.update inside a very expensive draw
        // before the request watcher runs. Close only those editor views before
        // loading Main; the actual evidence still uses the unchanged native cameras.
        // No source scene, quality asset, renderer or material is saved here.
        // Claims an already queued, validated house review before other Editor
        // watchers run. No status is invented and every Start guard still applies.
        public static void PrepareSavedMainAndBeginReview()
        {
            PrepareSavedMainForReview();
            Tick();
        }

        public static void PrepareSavedMainForReview()
        {
            Require(!Application.isPlaying && !EditorApplication.isPlayingOrWillChangePlaymode && !busy,
                "COLD_REVIEW_SETUP_REQUIRES_IDLE_EDIT_MODE");
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                Require(!scene.isDirty, "UNSAVED_OPEN_SCENE_BLOCKED");
                if (!scene.isLoaded || scene.rootCount == 0 || scene.path == MainScene || IsChunk(scene.path)) continue;
                GameObject[] roots = scene.GetRootGameObjects();
                bool freshDefault = string.IsNullOrEmpty(scene.path) && roots.Length == 2 &&
                    roots.Any(o => o.name == "Main Camera" && o.GetComponent<Camera>() != null && o.transform.childCount == 0) &&
                    roots.Any(o => o.name == "Directional Light" && o.GetComponent<Light>() != null && o.transform.childCount == 0);
                Require(freshDefault, "UNRELATED_OPEN_SCENE_BLOCKED");
            }
            foreach (SceneView view in SceneView.sceneViews.Cast<SceneView>().ToArray())
                if (view != null) view.Close();
            Selection.activeObject = null;
            Scene main = EditorSceneManager.OpenScene(MainScene, OpenSceneMode.Single);
            Require(main.IsValid() && main.isLoaded && main.path == MainScene && !main.isDirty,
                "SAVED_MAIN_REVIEW_SETUP_FAILED");
            Debug.Log("AARIS_SAVED_MAIN_REVIEW_READY: native camera evidence ready; SceneView windows closed for software rendering.");
        }

        static void OnLog(string message, string trace, LogType type)
        {
            if (!busy || report == null || (type != LogType.Error && type != LogType.Exception && type != LogType.Assert)) return;
            report.observedErrors++;
            if (!string.IsNullOrEmpty(message) && message.IndexOf("shader", StringComparison.OrdinalIgnoreCase) >= 0)
                report.observedShaderErrors++;
            if (!string.IsNullOrEmpty(message) && CompilerError.IsMatch(message)) report.observedCSharpErrors++;
        }
        static void BeforeReload() { if (busy) Finish("failed", "EDITOR_RELOAD_INTERRUPTED_CAPTURE"); }

        static void Tick()
        {
            // A synchronous typed capture owns the same state until its finally cleanup.
            if (finiteCaptureRunning) return;
            // Check the finite deadline even while another change is compiling
            // or importing. Deferred assembly reload must never outlive this task.
            if (busy && EditorApplication.timeSinceStartup - began >= 1800)
            {
                Finish("failed", "CAPTURE_DEADLINE_REACHED");
                return;
            }
            // Start only from the ordinary idle compiler state. Once this task
            // owns the reload lock, use actual pipeline events: isCompiling can
            // include a pending request whose reload this task itself defers.
            // Events only set state; all capture work stays on Editor.update.
            bool compilerBusy = busy && ownsReloadLock ? compilationContexts.Count > 0 : EditorApplication.isCompiling;
            if (compilerBusy || EditorApplication.isUpdating ||
                EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (EditorApplication.timeSinceStartup < nextPoll) return;
            nextPoll = EditorApplication.timeSinceStartup + .5;
            if (!busy)
            {
                if (!File.Exists(RequestFile)) return;
                try
                {
                    Request incoming = JsonUtility.FromJson<Request>(File.ReadAllText(RequestFile));
                    File.Delete(RequestFile);
                    Start(incoming);
                }
                catch (Exception error)
                {
                    RecordPrivateException(error);
                    if (busy) Finish("failed", SafeFailure(error));
                    else WriteRejected(SafeFailure(error));
                }
                return;
            }
            try
            {
                Require(EditorApplication.timeSinceStartup - began < 1800, "CAPTURE_DEADLINE_REACHED");
                if (cursor >= plan.shots.Length)
                {
                    string status = report.invalidFrames > 0 ? "captured_with_invalid_frames" :
                        report.observedErrors > 0 ? "captured_with_errors" : "captured";
                    string reason = report.invalidFrames > 0 ? "INVALID_NATIVE_FRAMES_RETAINED_FOR_REVIEW" :
                        report.observedErrors > 0 ? "ERRORS_OBSERVED_DURING_CAPTURE" : "REAL_NATIVE_CAMERA_IMAGES_READY_FOR_VISUAL_REVIEW";
                    Finish(status, reason);
                    return;
                }
                Shot shot = plan.shots[cursor];
                report.activeShot = shot.id;
                WriteStatus();
                Frame frame = Capture(shot, report.outputDirectory);
                frames.Add(frame);
                if (frame.validation != "valid") report.invalidFrames++;
                if (!frame.settingsStableDuringCapture || !SameSettings(report.settingsAtStart, frame.settingsBefore))
                    report.captureSettingsVaried = true;
                report.completedFrames = ++cursor;
                WriteStatus();
                // An unlit/empty old room is still useful baseline evidence.
                // Keep its failed validation visible and continue the other views.
            }
            catch (Exception error) { RecordPrivateException(error); Finish("failed", SafeFailure(error)); }
        }

        static void Start(Request incoming)
        {
            Require(incoming != null, "INVALID_REQUEST");
            if (string.IsNullOrEmpty(incoming.operation)) incoming.operation = "inventory";
            if (string.IsNullOrEmpty(incoming.phase)) incoming.phase = "before";
            if (string.IsNullOrEmpty(incoming.run)) incoming.run = "r01";
            if (string.IsNullOrEmpty(incoming.baselineRun)) incoming.baselineRun = "r01";
            if (string.IsNullOrEmpty(incoming.baselinePhase)) incoming.baselinePhase = "before";
            if (string.IsNullOrEmpty(incoming.view)) incoming.view = "front";
            Require(incoming.phase == "before" || incoming.phase == "after", "INVALID_PHASE");
            Require(SafeId.IsMatch(incoming.run ?? "") && SafeId.IsMatch(incoming.baselineRun ?? ""), "INVALID_RUN_NAME");
            Require(new[] { "inventory", "survey", "repeat", "house", "selection" }.Contains(incoming.operation), "INVALID_OPERATION");
            Require(incoming.operation != "repeat" || incoming.phase == "after", "REPEAT_REQUIRES_AFTER_PHASE");
            Require(incoming.baselinePhase == "before" || incoming.baselinePhase == "after", "INVALID_BASELINE_PHASE");
            Require(string.IsNullOrEmpty(incoming.shot) || SafeId.IsMatch(incoming.shot), "INVALID_SHOT_NAME");
            if (incoming.operation == "selection")
            {
                Require(incoming.selections != null && incoming.selections.Length >= 1 && incoming.selections.Length <= 16, "SELECTION_REQUIRES_ONE_TO_SIXTEEN_VIEWS");
                var unique = new HashSet<string>(StringComparer.Ordinal);
                foreach (CaptureSelection selection in incoming.selections)
                {
                    Require(selection != null && SafeId.IsMatch(selection.target ?? "") && HouseViews.Contains(selection.view), "INVALID_SELECTION_TARGET_OR_VIEW");
                    string id = selection.target + "_" + selection.view;
                    Require(SafeId.IsMatch(id) && unique.Add(id), "DUPLICATE_OR_INVALID_SELECTION_ID");
                }
            }
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                Require(!scene.isDirty, "UNSAVED_OPEN_SCENE_BLOCKED");
                Require(!scene.isLoaded || scene.path == MainScene || IsChunk(scene.path) || scene.rootCount == 0,
                    "UNRELATED_OPEN_SCENE_BLOCKED");
            }
            string output = Path.Combine(Folder, incoming.phase, incoming.run);
            Require(!Directory.Exists(output) || !Directory.EnumerateFileSystemEntries(output).Any(), "OUTPUT_ALREADY_EXISTS_USE_NEW_RUN");
            request = incoming;
            report = new Report {
                status = "loading", reason = "LOADING_SAVED_NATIVE_DETAIL", operation = request.operation,
                phase = request.phase, run = request.run, outputDirectory = output,
                unityVersion = Application.unityVersion, graphicsDevice = SystemInfo.graphicsDeviceType.ToString()
            };
            report.settingsAtStart = CurrentSettings();
            report.actualGraphicsDeviceName = report.settingsAtStart.actualGraphicsDeviceName;
            report.activeQuality = report.settingsAtStart.activeQuality;
            report.pipelineName = report.settingsAtStart.pipelineName;
            report.qualityIndex = report.settingsAtStart.qualityIndex;
            report.urpSettingsAvailable = report.settingsAtStart.urpSettingsAvailable;
            report.renderScale = report.settingsAtStart.renderScale;
            report.shadowDistance = report.settingsAtStart.shadowDistance;
            previousActive = SceneManager.GetActiveScene();
            sourceHashes.Clear(); rendererStates.Clear(); addedScenes.Clear(); activatedVisuals.Clear(); homes.Clear(); frames.Clear();
            buildings.Clear();
            authoredHomes = null;
            cursor = 0; busy = true; began = EditorApplication.timeSinceStartup;
            if (request.operation != "inventory")
            {
                // One validated finite request owns exactly one reload lock.
                // Other agents may still edit/compile; their changes are neither
                // discarded nor hidden. Loading new assemblies waits for Finish.
                Require(!ownsReloadLock, "CAPTURE_RELOAD_LOCK_ALREADY_OWNED");
                EditorApplication.LockReloadAssemblies();
                ownsReloadLock = true;
            }
            Directory.CreateDirectory(output);
            WriteStatus();
            Require(SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "NO_REAL_GRAPHICS_DEVICE");

            Scene main = SceneManager.GetSceneByPath(MainScene);
            if (!main.IsValid() || !main.isLoaded)
            {
                main = EditorSceneManager.OpenScene(MainScene, OpenSceneMode.Additive);
                addedScenes.Add(main);
            }
            Require(main.IsValid() && main.isLoaded, "MAIN_SCENE_NOT_LOADED");
            SceneManager.SetActiveScene(main);
            sourceHashes.Add(MainScene, HashFile(MainScene));
            string[] chunks = Directory.GetFiles(ChunkFolder, "*.unity").Where(IsChunk).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Require(chunks.Length > 0 && chunks.Length <= 32, "INVALID_NATIVE_CHUNK_COUNT");
            var detailRoots = new HashSet<string>(StringComparer.Ordinal);
            var inventory = new List<House>();
            foreach (string rawPath in chunks)
            {
                string path = rawPath.Replace('\\', '/');
                sourceHashes.Add(path, HashFile(path));
                Scene detail = SceneManager.GetSceneByPath(path);
                if (!detail.IsValid() || !detail.isLoaded)
                {
                    detail = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                    addedScenes.Add(detail);
                }
                Require(detail.IsValid() && detail.isLoaded, "DETAIL_SCENE_NOT_LOADED");
                report.detailScenes++;
                GameObject[] roots = detail.GetRootGameObjects();
                if (request.operation != "inventory")
                    foreach (GameObject root in roots)
                        if (root.TryGetComponent<AarisChunkVisualStage>(out var stage))
                            ActivateStagedVisuals(stage);
                foreach (GameObject root in roots)
                {
                    if (root.activeInHierarchy) detailRoots.Add(root.name);
                    string type = HouseType(root);
                    if (type == null)
                    {
                        if ((request.operation == "selection" || request.operation == "repeat") && root.GetComponent<LODGroup>() != null &&
                            root.GetComponentsInChildren<MeshRenderer>(true).Any(renderer => renderer.GetComponent<MeshFilter>()?.sharedMesh != null))
                            buildings.Add(root.name, root);
                        continue;
                    }
                    Require(!homes.ContainsKey(root.name), "DUPLICATE_HOUSE_NAME");
                    homes.Add(root.name, root);
                    Bounds b = VisualBounds(root);
                    MeshFilter mesh = root.GetComponent<MeshFilter>();
                    LODGroup lod = root.GetComponent<LODGroup>();
                    Renderer renderer = root.GetComponent<Renderer>();
                    inventory.Add(new House {
                        name = root.name, type = type, scene = path,
                        mesh = mesh != null && mesh.sharedMesh != null ? AssetDatabase.GetAssetPath(mesh.sharedMesh) : "",
                        position = root.transform.position, rotation = root.transform.eulerAngles,
                        scale = root.transform.lossyScale, center = b.center, size = b.size,
                        lods = lod != null ? lod.lodCount : 0,
                        materialSlots = renderer != null ? renderer.sharedMaterials.Length : 0
                    });
                }
            }
            SceneManager.SetActiveScene(main);
            report.sourceFiles = sourceHashes.OrderBy(x => x.Key, StringComparer.Ordinal)
                .Select(x => new SourceFile { path = x.Key, sha256 = x.Value }).ToArray();
            report.sourceFingerprint = HashBytes(System.Text.Encoding.UTF8.GetBytes(string.Join("\n",
                report.sourceFiles.Select(x => x.path + "\t" + x.sha256))));
            // Edit mode does not run the runtime fallback visibility component.
            // Hide only copies whose exact full-detail root is now loaded.
            foreach (GameObject root in main.GetRootGameObjects())
                foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
                {
                    const string prefix = "__AarisFarSilhouette_";
                    if (!child.name.StartsWith(prefix, StringComparison.Ordinal) ||
                        !detailRoots.Contains(child.name.Substring(prefix.Length))) continue;
                    foreach (Renderer renderer in child.GetComponentsInChildren<Renderer>(true))
                        HideForReview(renderer);
                }
            // A single HLOD proxy can cover several detailed roots. Only hide
            // it once that full group is present in this review.
            foreach (GameObject root in main.GetRootGameObjects())
                foreach (var group in root.GetComponentsInChildren<AarisChunkHlodGroup>(true))
                {
                    var data = new SerializedObject(group);
                    SerializedProperty members = data.FindProperty("members");
                    if (members == null || members.arraySize == 0) continue;
                    bool covered = true;
                    for (int i = 0; i < members.arraySize && covered; i++)
                    {
                        var member = members.GetArrayElementAtIndex(i).objectReferenceValue;
                        if (member == null) { covered = false; continue; }
                        string visual = new SerializedObject(member).FindProperty("stagedVisualName").stringValue;
                        covered = detailRoots.Contains(visual);
                    }
                    if (covered) HideForReview(data.FindProperty("proxy").objectReferenceValue as Renderer);
                }
            report.terrainTiles = Terrain.activeTerrains.Length;
            Require(report.terrainTiles == 4, "FOUR_NATIVE_TERRAINS_REQUIRED");
            report.renderEnvironment = ReadRenderEnvironment();
            report.houses = inventory.OrderBy(x => x.name, StringComparer.Ordinal).ToArray();
            report.residentialRoots = inventory.Count;
            File.WriteAllText(Path.Combine(output, "inventory.json"), JsonUtility.ToJson(report, true));
            if (request.operation == "inventory") { Finish("inspected", "NATIVE_SAVED_HOUSE_INVENTORY"); return; }
            if (request.operation == "repeat")
            {
                string baseline = Path.Combine(Folder, request.baselinePhase, request.baselineRun, "cameras.json");
                Require(File.Exists(baseline), "BASELINE_CAMERA_PLAN_MISSING");
                plan = JsonUtility.FromJson<CameraPlan>(File.ReadAllText(baseline));
                Require(plan != null && plan.scene == MainScene && plan.width == Width && plan.height == Height &&
                    plan.shots != null && plan.shots.Length > 0 && plan.shots.Length <= 64, "INVALID_BASELINE_CAMERA_PLAN");
                if (!string.IsNullOrEmpty(request.shot))
                    plan.shots = plan.shots.Where(x => x.id == request.shot).ToArray();
                Require(plan.shots.Length > 0, "BASELINE_SHOT_NOT_FOUND");
            }
            else if (request.operation == "house")
            {
                Require(!string.IsNullOrEmpty(request.target) && homes.ContainsKey(request.target), "HOUSE_NOT_FOUND");
                Require(HouseViews.Contains(request.view), "INVALID_HOUSE_VIEW");
                plan = new CameraPlan { shots = new[] { HouseShot(homes[request.target], HouseType(homes[request.target]), request.view) } };
            }
            else if (request.operation == "selection")
            {
                var selectedShots = new List<Shot>(request.selections.Length);
                foreach (CaptureSelection selection in request.selections)
                {
                    string type;
                    if (homes.TryGetValue(selection.target, out GameObject house))
                        type = HouseType(house);
                    else
                    {
                        Require(buildings.TryGetValue(selection.target, out house), "SELECTION_BUILDING_NOT_FOUND");
                        type = "landmark";
                    }
                    Shot shot = HouseShot(house, type, selection.view);
                    // Keep legacy survey IDs unchanged while identifying every selected root exactly.
                    shot.id = house.name + "_" + selection.view;
                    if (!shot.orthographic) shot.farClipPlane = 160f;
                    selectedShots.Add(shot);
                }
                plan = new CameraPlan { shots = selectedShots.ToArray() };
            }
            else plan = SurveyPlan();
            foreach (Shot shot in plan.shots)
            {
                ValidateShot(shot);
                Require(shot.type == "map" || homes.ContainsKey(shot.target ?? "") || buildings.ContainsKey(shot.target ?? ""), "BASELINE_TARGET_MISSING");
                if (shot.view == "stairs_lower" || shot.view == "stairs_upper")
                {
                    StairCameraGeometry geometry = StairGeometry(homes[shot.target]);
                    Require(shot.sourceRoute == geometry.kind &&
                        SupportedStairCamera(shot.position - Vector3.up * 1.55f, shot.position, geometry) &&
                        Finite(shot.structuralAim) && CameraSegmentClear(shot.position, shot.structuralAim, geometry.solids),
                        "SAVED_STAIR_CAMERA_NO_LONGER_SUPPORTED_OR_CLEAR_TO_ITS_AIM");
                }
            }
            report.plannedFrames = plan.shots.Length;
            File.WriteAllText(Path.Combine(output, "cameras.json"), JsonUtility.ToJson(plan, true));
            report.status = "capturing"; report.reason = "NATIVE_CAMERA_READBACK_IN_PROGRESS";
            WriteStatus();
        }

        static void ActivateStagedVisuals(AarisChunkVisualStage stage)
        {
            SerializedProperty roots = new SerializedObject(stage).FindProperty("visualRoots");
            Require(roots != null && roots.isArray, "STAGED_VISUAL_LIST_MISSING");
            for (int i = 0; i < roots.arraySize; i++)
            {
                var root = roots.GetArrayElementAtIndex(i).objectReferenceValue as GameObject;
                Require(root != null && root.scene == stage.gameObject.scene && root.transform.parent == null,
                    "INVALID_STAGED_VISUAL_ROOT");
                if (root.activeSelf) continue;
                activatedVisuals.Add(root);
                root.SetActive(true);
            }
        }
        static void HideForReview(Renderer renderer)
        {
            if (renderer == null || rendererStates.ContainsKey(renderer)) return;
            rendererStates.Add(renderer, renderer.enabled);
            renderer.enabled = false;
        }

        static CameraPlan SurveyPlan()
        {
            var shots = new List<Shot> {
                new Shot { id = "map_overview", target = "whole_2km_map", view = "overhead", type = "map",
                    position = new Vector3(0, 1650, 0), rotation = new Vector3(90, 0, 0),
                    orthographic = true, orthographicSize = 1120f }
            };
            foreach (string type in Types)
            {
                // Prefer Valley/OldVillage where possible, then stable alphabetical choice.
                GameObject house = homes.Values.Where(x => HouseType(x) == type)
                    .OrderBy(x => x.name.StartsWith("ValleySettlement_", StringComparison.Ordinal) ? 0 :
                        x.name.StartsWith("OldVillage_", StringComparison.Ordinal) ? 1 : 2)
                    .ThenBy(x => x.name, StringComparer.Ordinal).FirstOrDefault();
                Require(house != null, "REPRESENTATIVE_HOUSE_TYPE_MISSING_" + type.ToUpperInvariant());
                shots.Add(HouseShot(house, type, "front"));
                if (request.includeInteriors && (type == "detached_two_storey_house" || type == "open_detached"))
                    shots.Add(HouseShot(house, type, "interior"));
            }
            return new CameraPlan { shots = shots.ToArray() };
        }
        static Shot HouseShot(GameObject house, string type, string view)
        {
            try { return BuildHouseShot(house, type, view); }
            catch
            {
                report.failureTarget = house != null ? house.name : "MISSING_TARGET";
                report.failureView = view;
                throw;
            }
        }
        static Shot BuildHouseShot(GameObject house, string type, string view)
        {
            Bounds b = VisualBounds(house);
            Quaternion yaw = Quaternion.Euler(0, house.transform.eulerAngles.y, 0);
            float horizontal = Mathf.Max(b.size.x, b.size.z);
            if (view == "wall_detail" || view == "foundation" || view == "entry_interior" ||
                view == "window_view" || view == "upper_room")
                return ArchitectureDetailShot(house, type, view, b, yaw);
            if (view == "street") return StreetShot(house, type, b, yaw);
            if (view == "stairs_lower" || view == "stairs_upper") return StairShot(house, type, view);
            if (view == "district") return DistrictShot(house, type);
            float distance = Mathf.Max(12f, horizontal * 1.25f, b.size.y * 1.7f);
            Vector3 target = b.center;
            Vector3 local = view == "rear" ? new Vector3(-.75f, .36f, 1f) :
                view == "side" ? new Vector3(1f, .18f, .05f) : new Vector3(.72f, .34f, -1f);
            Vector3 position = target + yaw * local.normalized * distance;
            if (view == "interior")
            {
                position = new Vector3(b.center.x, b.min.y + 1.65f, b.center.z);
                target = position + yaw * new Vector3(0, -.04f, 1f) * 5f;
            }
            else if (view == "roof")
            {
                position = b.center + yaw * new Vector3(.5f, 1.4f, -.8f).normalized * distance;
            }
            return new Shot { id = type + "_" + view, target = house.name, type = type, view = view,
                position = position, rotation = Quaternion.LookRotation(target - position, Vector3.up).eulerAngles };
        }
        static Shot ArchitectureDetailShot(GameObject root, string type, string view, Bounds bounds, Quaternion yaw)
        {
            if (view == "wall_detail" || view == "foundation")
                return FacadeDetailShot(root, type, view, bounds, yaw);

            if (authoredHomes == null)
            {
                const string path = "Assets/AarisWorld/Generated/BattleRoyaleHomes/AuthoringManifest.json";
                var receipt = JsonUtility.FromJson<AarisBattleRoyaleHouseBaker.Manifest>(File.ReadAllText(path));
                Require(receipt != null && receipt.houses != null, "AUTHORED_ROOM_ROUTES_MISSING");
                authoredHomes = receipt.houses.ToDictionary(row => row.name, StringComparer.Ordinal);
            }
            Require(authoredHomes.TryGetValue(root.name, out var recipe), "NO_AUTHORED_ROOM_FOR_VIEW");
            Transform room = root.transform;
            Require(Vector3.Distance(room.position, recipe.position) < .001f &&
                Quaternion.Angle(room.rotation, recipe.rotation) < .01f, "AUTHORED_ROOM_POSE_CHANGED");
            Vector3 feet, eye, aim;
            string routeKind;
            if (view == "window_view")
            {
                var spec = recipe.specification;
                var window = recipe.apertures.Where(x => x.kind == "window" &&
                    (x.center.z - spec.localOrigin.z) * spec.scale < -(spec.depth - .42f) * .49f &&
                    (x.center.y - spec.localOrigin.y) * spec.scale < AarisBattleRoyaleHouseGeometry.FloorHeight)
                    .OrderBy(x => x.center.y).ThenBy(x => x.center.x).FirstOrDefault();
                Require(window.kind == "window", "GROUND_FRONT_WINDOW_MISSING");
                Vector3 sillView = room.TransformPoint(window.center), outside = -(yaw * Vector3.forward);
                eye = sillView - outside * 1.05f;
                aim = sillView + outside * 6f;
                feet = eye;
                feet.y = room.TransformPoint(spec.localOrigin).y;
                routeKind = "ground_front_window_opening";
            }
            else
            {
                bool upper = view == "upper_room";
                var route = recipe.traversalRoutes.FirstOrDefault(x => upper
                    ? x.kind == "interior_L_stairs" || x.kind == "interior_U_stairs" || x.kind == "exterior_stairs"
                    : x.kind == "front_entry");
                Require(route.points != null && route.points.Length >= 2, "AUTHORED_ENTRY_ROUTE_MISSING");
                feet = room.TransformPoint(route.points[route.points.Length - 1]);
                eye = feet + Vector3.up * 1.60f;
                Vector3 forward = room.TransformVector(route.points[route.points.Length - 1] - route.points[route.points.Length - 2]);
                forward.y = 0;
                Require(forward.sqrMagnitude > .001f, "AUTHORED_ENTRY_DIRECTION_MISSING");
                aim = eye + forward.normalized * 4f - Vector3.up * .38f;
                routeKind = route.kind;
            }
            return new Shot { id = type + "_" + view, target = root.name, type = type, view = view,
                position = eye, rotation = Quaternion.LookRotation(aim - eye, Vector3.up).eulerAngles,
                fieldOfView = view == "window_view" ? 61f : 67f, supportedFeet = feet, structuralAim = aim,
                sourceRoute = routeKind, supplementalEvidence = "Camera pose derived from saved authored rooms and apertures." };
        }
        static Shot FacadeDetailShot(GameObject root, string type, string view, Bounds bounds, Quaternion yaw)
        {
            Vector3 right = yaw * Vector3.right, forward = yaw * Vector3.forward;
            MeshFilter close = root.GetComponentsInChildren<MeshFilter>(true).FirstOrDefault(filter => filter.sharedMesh != null);
            Bounds local = close != null && close.sharedMesh != null
                ? close.sharedMesh.bounds : new Bounds(Vector3.zero, bounds.size / root.transform.lossyScale.x);
            Vector3 point = root.transform.TransformPoint(new Vector3(local.center.x, local.center.y, local.min.z));
            if (view == "foundation")
            {
                float height = float.PositiveInfinity;
                foreach (float x in new[] { local.min.x, local.max.x })
                    foreach (float z in new[] { local.min.z, local.max.z })
                    {
                        Vector3 corner = root.transform.TransformPoint(new Vector3(x, local.min.y, z));
                        if (!TryTerrainHeight(corner, out float ground) || ground >= height) continue;
                        height = ground;
                        point = corner;
                    }
                if (!float.IsPositiveInfinity(height)) point.y = height + .29f;
            }
            else
            {
                if (TryTerrainHeight(point, out float height)) point.y = height + Mathf.Min(2.15f, bounds.size.y * .52f);
            }
            Vector3 offset = Vector3.ProjectOnPlane(point - bounds.center, Vector3.up);
            if (offset.sqrMagnitude < .01f) offset = -forward;
            Vector3 direction = view == "foundation" ? offset.normalized : (-forward - .35f * right).normalized;
            Vector3 eye = point + direction * (view == "foundation" ? 4.2f : 3.6f) + Vector3.up * .52f;
            if (TryTerrainHeight(eye, out float eyeGround)) eye.y = Mathf.Max(eye.y, eyeGround + 1.12f);
            return new Shot { id = type + "_" + view, target = root.name, type = type, view = view,
                position = eye, rotation = Quaternion.LookRotation(point - eye, Vector3.up).eulerAngles,
                fieldOfView = 56f, structuralAim = point };
        }

        struct CameraSolid
        {
            internal Matrix4x4 inverse;
            internal Bounds box;
            internal float inverseScale;
        }
        sealed class StairCameraGeometry
        {
            internal string kind;
            internal Vector3[] points;
            internal CameraSolid[] solids;
            internal bool exterior;
        }
        static StairCameraGeometry StairGeometry(GameObject house)
        {
            Scene main = SceneManager.GetSceneByPath(MainScene);
            string name = "__AarisPersistentCover_" + house.name;
            Transform[] owners = main.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Transform>(true))
                .Where(t => t.name == name).ToArray();
            Require(owners.Length == 1, "STAIR_CAMERA_REQUIRES_EXACT_PERSISTENT_OWNER");
            Transform owner = owners[0];
            Require(Vector3.Distance(owner.position, house.transform.position) < .001f &&
                Quaternion.Angle(owner.rotation, house.transform.rotation) < .01f &&
                Vector3.Distance(owner.lossyScale, house.transform.lossyScale) < .001f,
                "STAIR_CAMERA_COLLIDER_AND_VISUAL_POSE_DIFFER");
            var traversal = owner.GetComponent<AarisArchitecturalTraversal>();
            var cover = owner.GetComponent<AarisArchitecturalCover>();
            var collider = owner.GetComponent<MeshCollider>();
            Require(traversal != null && cover != null && collider != null && collider.sharedMesh != null,
                "STAIR_CAMERA_REQUIRES_AUTHORED_COLLISION_AND_ROUTES");
            var routes = new SerializedObject(traversal).FindProperty("routes");
            var result = new StairCameraGeometry();
            for (int i = 0; i < routes.arraySize; i++)
            {
                SerializedProperty route = routes.GetArrayElementAtIndex(i);
                string kind = route.FindPropertyRelative("kind").stringValue;
                if (kind != "interior_L_stairs" && kind != "interior_U_stairs" &&
                    kind != "exterior_stairs" && kind != "roof_stairs") continue;
                Require(result.points == null, "STAIR_CAMERA_AMBIGUOUS_STAIR_ROUTE");
                SerializedProperty points = route.FindPropertyRelative("points");
                Require(points.arraySize >= 3 && points.arraySize <= 32, "STAIR_CAMERA_INVALID_ROUTE_POINTS");
                result.kind = kind; result.points = new Vector3[points.arraySize];
                for (int p = 0; p < points.arraySize; p++)
                {
                    result.points[p] = owner.TransformPoint(points.GetArrayElementAtIndex(p).vector3Value);
                    Require(Finite(result.points[p]), "STAIR_CAMERA_NONFINITE_ROUTE_POINT");
                }
                result.exterior = kind == "exterior_stairs" || kind == "roof_stairs";
            }
            Require(result.points != null && result.points.Last().y - result.points[0].y > .9f,
                "SELECTED_HOUSE_HAS_NO_SUPPORTED_STAIR_REVIEW_ROUTE");
            Vector3 scale = owner.lossyScale;
            Require(scale.x > 0 && Mathf.Abs(scale.y - scale.x) < scale.x * .001f &&
                Mathf.Abs(scale.z - scale.x) < scale.x * .001f, "STAIR_CAMERA_REQUIRES_UNIFORM_HOUSE_SCALE");
            var shapes = new SerializedObject(cover).FindProperty("shapes");
            Require(shapes != null && shapes.arraySize > 0 && shapes.arraySize <= 192, "STAIR_CAMERA_INVALID_COLLISION_SOLIDS");
            result.solids = new CameraSolid[shapes.arraySize];
            for (int i = 0; i < shapes.arraySize; i++)
            {
                SerializedProperty shape = shapes.GetArrayElementAtIndex(i);
                Vector3 center = shape.FindPropertyRelative("center").vector3Value;
                Vector3 size = shape.FindPropertyRelative("size").vector3Value;
                Quaternion rotation = shape.FindPropertyRelative("rotation").quaternionValue;
                float norm = Quaternion.Dot(rotation, rotation);
                Require(Finite(center) && Finite(size) && size.x > 0 && size.y > 0 && size.z > 0 &&
                    IsFinite(norm) && norm > .99f && norm < 1.01f, "STAIR_CAMERA_INVALID_COLLISION_BOX");
                result.solids[i] = new CameraSolid {
                    inverse = Matrix4x4.TRS(center, rotation.normalized, Vector3.one).inverse * owner.worldToLocalMatrix,
                    box = new Bounds(Vector3.zero, size), inverseScale = 1f / scale.x };
            }
            return result;
        }
        static Shot StairShot(GameObject house, string type, string view)
        {
            StairCameraGeometry geometry = StairGeometry(house);
            Vector3[] points = geometry.points;
            bool upper = view == "stairs_upper";
            // Exterior routes end inside the room, after crossing the side wall.
            // Inspect the actual outside landing instead: aiming down the flight
            // from that final indoor waypoint would look through a solid wall.
            int landing = upper ? points.Length - (geometry.exterior ? 2 : 1) : 0;
            Vector3 along = upper ? points[landing] - points[landing - 1] : points[1] - points[0];
            along.y = 0; Require(along.sqrMagnitude > .01f, "STAIR_CAMERA_INVALID_LANDING_DIRECTION");
            along.Normalize();
            Vector3 side = Vector3.Cross(Vector3.up, along);
            Bounds routeBounds = new Bounds(points[0], Vector3.zero);
            foreach (Vector3 point in points) routeBounds.Encapsulate(point);
            Vector3 aim = upper ? Vector3.Lerp(points[0], points[1], .6f) + Vector3.up * .45f :
                routeBounds.center + Vector3.up * .5f;
            // Only these nine deterministic landing compositions are considered.
            // A request cannot set coordinates, eye height, FOV or a route index.
            foreach (float back in upper ? new[] { .35f, 0f, .6f } : new[] { .9f, .4f, 0f })
                foreach (float lateral in new[] { 0f, -.28f, .28f })
                {
                    Vector3 feet = points[landing] +
                        along * (upper ? back : -back) + side * lateral;
                    Vector3 position = feet + Vector3.up * 1.55f;
                    if (!SupportedStairCamera(feet, position, geometry) ||
                        !CameraSegmentClear(position, aim, geometry.solids)) continue;
                    return new Shot { id = type + "_" + view, target = house.name, type = type, view = view,
                        position = position, rotation = Quaternion.LookRotation(aim - position, Vector3.up).eulerAngles,
                        fieldOfView = 68f, sourceRoute = geometry.kind, supportedFeet = feet, structuralAim = aim,
                        supplementalEvidence = "Supplemental stair inspection from a supported landing/ground point; " +
                            "five support samples, a clear 0.18m camera sphere and an unobstructed aim ray against the saved house solids. " +
                            "This is not a movement test or a guarantee that every stair flight is visible." };
                }
            throw new InvalidOperationException("STAIR_CAMERA_NO_SUPPORTED_CLEAR_LANDING_VIEW " + house.name + "/" + view);
        }
        static bool SupportedStairCamera(Vector3 feet, Vector3 position, StairCameraGeometry geometry)
        {
            for (int sample = 0; sample < 5; sample++)
            {
                Vector3 point = feet + (sample == 1 ? Vector3.right * .14f : sample == 2 ? Vector3.left * .14f :
                    sample == 3 ? Vector3.forward * .14f : sample == 4 ? Vector3.back * .14f : Vector3.zero);
                bool supported = false;
                foreach (CameraSolid solid in geometry.solids)
                {
                    Vector3 origin = solid.inverse.MultiplyPoint3x4(point + Vector3.up * .18f);
                    Vector3 direction = solid.inverse.MultiplyVector(Vector3.down);
                    if (!solid.box.IntersectRay(new Ray(origin, direction), out float distance)) continue;
                    float worldDistance = distance / direction.magnitude;
                    if (worldDistance < 0 || worldDistance > .36f || Mathf.Abs(.18f - worldDistance) > .04f) continue;
                    Vector3 hit = origin + direction.normalized * distance, extent = solid.box.extents;
                    Vector3 edge = new Vector3(Mathf.Abs(Mathf.Abs(hit.x) - extent.x),
                        Mathf.Abs(Mathf.Abs(hit.y) - extent.y), Mathf.Abs(Mathf.Abs(hit.z) - extent.z));
                    int axis = edge.x < edge.y && edge.x < edge.z ? 0 : edge.y < edge.z ? 1 : 2;
                    Vector3 normal = Vector3.zero; normal[axis] = hit[axis] >= 0 ? 1f : -1f;
                    if (solid.inverse.transpose.MultiplyVector(normal).normalized.y > .97f) { supported = true; break; }
                }
                if (!supported && geometry.exterior && TryTerrainHeight(point, out float terrain)) supported = Mathf.Abs(terrain - point.y) < .06f;
                if (!supported) return false;
            }
            foreach (CameraSolid solid in geometry.solids)
            {
                Vector3 local = solid.inverse.MultiplyPoint3x4(position);
                float radius = .18f * solid.inverseScale;
                if ((local - solid.box.ClosestPoint(local)).sqrMagnitude <= radius * radius) return false;
            }
            return true;
        }
        static bool CameraSegmentClear(Vector3 from, Vector3 to, CameraSolid[] solids)
        {
            if ((to - from).sqrMagnitude < .01f) return false;
            foreach (CameraSolid solid in solids)
            {
                Vector3 origin = solid.inverse.MultiplyPoint3x4(from), destination = solid.inverse.MultiplyPoint3x4(to);
                Vector3 travel = destination - origin;
                if (solid.box.IntersectRay(new Ray(origin, travel), out float distance) && distance >= 0 &&
                    distance < travel.magnitude - .02f * solid.inverseScale) return false;
            }
            return true;
        }
        static Shot DistrictShot(GameObject house, string type)
        {
            GameObject[] district = homes.Values.Where(h => h.scene == house.scene).ToArray();
            Require(district.Length > 0, "DISTRICT_CAMERA_HAS_NO_RESIDENTIAL_ROOTS");
            Bounds bounds = VisualBounds(district[0]);
            for (int i = 1; i < district.Length; i++) bounds.Encapsulate(VisualBounds(district[i]));
            float aspect = (float)Width / Height;
            float size = Mathf.Max(bounds.extents.z, bounds.extents.x / aspect) * 1.12f + 12f;
            return new Shot { id = type + "_district", target = house.name, type = "district", view = "district",
                position = new Vector3(bounds.center.x, bounds.max.y + Mathf.Max(160f, size), bounds.center.z),
                rotation = new Vector3(90f, 0f, 0f), orthographic = true, orthographicSize = size,
                supplementalEvidence = "Supplemental district inspection: residential bounds of " + house.scene.path +
                    "; roots=" + district.Length + "; ordinary LOD thresholds retained. Existing matched whole-map camera is unchanged." };
        }
        static Shot StreetShot(GameObject house, string type, Bounds bounds, Quaternion yaw)
        {
            Vector3 forward = yaw * Vector3.forward, right = yaw * Vector3.right;
            float frontExtent = Mathf.Abs(forward.x) * bounds.extents.x + Mathf.Abs(forward.z) * bounds.extents.z;
            float frontage = Mathf.Abs(right.x) * bounds.size.x + Mathf.Abs(right.z) * bounds.size.z;
            Vector3 facade = bounds.center - forward * frontExtent;
            float gap = Mathf.Max(7f, frontage * .55f, bounds.size.y * 1.6f);
            // Six fixed composition candidates, always outside the front facade. The request
            // cannot supply a camera position, angle, height, FOV, or executable camera code.
            foreach (float multiplier in new[] { 1f, 1.25f })
                foreach (float side in new[] { 0f, .32f, -.32f })
                {
                    Vector3 position = facade - forward * gap * multiplier + right * frontage * side;
                    if (!TryTerrainHeight(position, out float ground)) continue;
                    position.y = ground + 1.65f;
                    Vector3 target = new Vector3(facade.x, position.y, facade.z);
                    Vector3 direction = target - position; float distance = direction.magnitude;
                    var ray = new Ray(position, direction.normalized); bool blocked = false;
                    foreach (GameObject other in homes.Values)
                    {
                        if (other == house) continue;
                        Bounds obstacle = VisualBounds(other); obstacle.Expand(.3f);
                        if (obstacle.Contains(position) || (obstacle.IntersectRay(ray, out float hit) && hit >= 0 && hit < distance))
                        { blocked = true; break; }
                    }
                    if (blocked) continue;
                    return new Shot { id = type + "_street", target = house.name, type = type, view = "street",
                        position = position, rotation = Quaternion.LookRotation(direction, Vector3.up).eulerAngles };
                }
            throw new InvalidOperationException("STREET_CAMERA_NO_CLEAR_TERRAIN_POINT");
        }
        static bool TryTerrainHeight(Vector3 point, out float height)
        {
            foreach (Terrain terrain in Terrain.activeTerrains)
            {
                TerrainData data = terrain.terrainData; if (data == null) continue;
                Vector3 local = point - terrain.transform.position;
                if (local.x < 0 || local.z < 0 || local.x >= data.size.x || local.z >= data.size.z) continue;
                height = terrain.transform.position.y + data.GetInterpolatedHeight(local.x / data.size.x, local.z / data.size.z);
                return IsFinite(height);
            }
            height = 0; return false;
        }
        static string HouseType(GameObject root)
        {
            for (int i = 0; i < Types.Length - 1; i++)
                if (Regex.IsMatch(root.name, "_" + Types[i] + @"_\d{2}$")) return Types[i];
            if (root.name.Contains("_OpenDetached_") || root.name.EndsWith("_TownHall_01", StringComparison.Ordinal)) return "open_detached";
            MeshFilter filter = root.GetComponent<MeshFilter>();
            if (filter != null && filter.sharedMesh != null &&
                AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(filter.sharedMesh)) == OpenMeshGuid) return "open_detached";
            return null;
        }
        static Bounds VisualBounds(GameObject root)
        {
            var lod = root.GetComponent<LODGroup>();
            Renderer[] renderers = lod != null && lod.lodCount > 0 ? lod.GetLODs()[0].renderers : root.GetComponentsInChildren<Renderer>(true);
            bool found = false; Bounds result = default(Bounds);
            foreach (Renderer renderer in renderers)
            {
                if (renderer == null) continue;
                if (!found) { result = renderer.bounds; found = true; }
                else result.Encapsulate(renderer.bounds);
            }
            Require(found && result.size.x > .1f && result.size.y > .1f && result.size.z > .1f, "INVALID_HOUSE_RENDER_BOUNDS");
            return result;
        }
        static bool IsChunk(string path)
        {
            return !string.IsNullOrEmpty(path) && path.Replace('\\', '/').StartsWith(ChunkFolder + "/", StringComparison.Ordinal) &&
                ChunkName.IsMatch(Path.GetFileName(path));
        }
        static bool Finite(Vector3 value) { return IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z); }
        static bool IsFinite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }
        static void ValidateShot(Shot shot)
        {
            Require(shot != null && SafeId.IsMatch(shot.id ?? "") && Finite(shot.position) && Finite(shot.rotation) &&
                Mathf.Abs(shot.position.x) <= 2200 && Mathf.Abs(shot.position.z) <= 2200 &&
                shot.position.y >= -500 && shot.position.y <= 4000 && IsFinite(shot.fieldOfView) &&
                shot.fieldOfView >= 20 && shot.fieldOfView <= 100 && IsFinite(shot.orthographicSize) &&
                    IsFinite(shot.farClipPlane) && (shot.farClipPlane == 0f || (shot.farClipPlane >= 40f && shot.farClipPlane <= 5000f)) &&
                (!shot.orthographic || (shot.orthographicSize > 0 && shot.orthographicSize <= 1500)), "INVALID_CAMERA_PARAMETERS");
        }
        static Frame Capture(Shot shot, string output)
        {
            ValidateShot(shot);
            if (homes.TryGetValue(shot.target, out GameObject subject) || buildings.TryGetValue(shot.target, out subject))
                Require(subject.activeInHierarchy && subject.GetComponentsInChildren<MeshRenderer>().Any(meshRenderer =>
                    meshRenderer.enabled && !meshRenderer.forceRenderingOff &&
                    meshRenderer.TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh != null),
                    "CAPTURE_SUBJECT_HAS_NO_ACTIVE_MESH");
            var result = new Frame { id = shot.id, file = shot.id + ".png", validation = "not_evaluated" };
            result.settingsBefore = CurrentSettings();
            string path = Path.Combine(output, result.file);
            Require(!File.Exists(path), "FRAME_ALREADY_EXISTS");
            var go = new GameObject("__AarisPrivateWorldArtCamera");
            go.hideFlags = HideFlags.HideAndDontSave;
            Camera camera = go.AddComponent<Camera>();
            camera.enabled = false; camera.nearClipPlane = .06f;
            camera.farClipPlane = shot.farClipPlane > 0f ? shot.farClipPlane : 5000f;
            camera.clearFlags = CameraClearFlags.Skybox; camera.allowHDR = true;
            camera.fieldOfView = shot.fieldOfView; camera.orthographic = shot.orthographic;
            camera.orthographicSize = shot.orthographicSize;
            camera.transform.SetPositionAndRotation(shot.position, Quaternion.Euler(shot.rotation));
            RenderTexture previous = RenderTexture.active;
            RenderTexture target = RenderTexture.GetTemporary(Width, Height, 24, RenderTextureFormat.ARGB32);
            Texture2D image = null;
            try
            {
                camera.targetTexture = target;
                camera.Render();
                // Rendering can import assets and unload unused native objects.
                // A managed local alone does not keep a Texture2D alive through
                // that cleanup. Allocate readback afterwards and retain it until
                // this capture's finally block releases its native ownership.
                image = new Texture2D(Width, Height, TextureFormat.RGB24, false) {
                    hideFlags = HideFlags.HideAndDontSave
                };
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false); image.Apply(false);
                byte[] png = image.EncodeToPNG();
                File.WriteAllBytes(path, png); // Preserve even a failed frame as genuine diagnostic evidence.
                result.pngBytes = png.Length; result.sha256 = HashBytes(png);
                Color32[] pixels = image.GetPixels32();
                double sum = 0, squared = 0; int count = 0, magenta = 0, black = 0, white = 0;
                int step = Math.Max(1, pixels.Length / 12000);
                for (int i = 0; i < pixels.Length; i += step)
                {
                    Color32 p = pixels[i]; double y = p.r * .2126 + p.g * .7152 + p.b * .0722;
                    sum += y; squared += y * y; count++;
                    if (p.r > 195 && p.g < 95 && p.b > 195) magenta++;
                    if (Mathf.Max(p.r, Mathf.Max(p.g, p.b)) < 18) black++;
                    if (Mathf.Min(p.r, Mathf.Min(p.g, p.b)) > 242) white++;
                }
                result.luminanceDeviation = (float)Math.Sqrt(Math.Max(0, squared / count - (sum / count) * (sum / count)));
                result.magentaFraction = (float)magenta / count;
                result.blackFraction = (float)black / count; result.whiteFraction = (float)white / count;
                result.validation = png.Length < 5000 || result.luminanceDeviation < 6 ? "FRAME_NEARLY_UNIFORM" :
                    result.magentaFraction >= .001f ? "FRAME_MAGENTA_SHADER_FAILURE" :
                    result.blackFraction > .93f ? "FRAME_BLACK" : result.whiteFraction > .93f ? "FRAME_WHITE" : "valid";
                result.settingsAfter = CurrentSettings();
                result.settingsStableDuringCapture = SameSettings(result.settingsBefore, result.settingsAfter);
                return result;
            }
            finally
            {
                if (camera != null) camera.targetTexture = null;
                RenderTexture.active = previous;
                if (image != null) UnityEngine.Object.DestroyImmediate(image);
                RenderTexture.ReleaseTemporary(target);
                if (go != null) UnityEngine.Object.DestroyImmediate(go);
            }
        }

        static void Finish(string status, string reason)
        {
            if (!busy) return;
            try
            {
                report.status = status; report.reason = reason;
                bool restored = true, unchanged = true;
                try
                {
                    foreach (var state in rendererStates) if (state.Key != null) state.Key.enabled = state.Value;
                    for (int i = activatedVisuals.Count - 1; i >= 0; i--)
                    {
                        GameObject root = activatedVisuals[i];
                        if (root == null) { restored = false; continue; }
                        root.SetActive(false);
                        if (root.activeSelf || root.scene.isDirty) restored = false;
                    }
                    for (int i = addedScenes.Count - 1; i >= 0; i--)
                    {
                        Scene scene = addedScenes[i];
                        if (!scene.IsValid() || !scene.isLoaded) continue;
                        // A user could edit during a long capture. Never discard that new work.
                        if (scene.isDirty) { restored = false; continue; }
                        if (!EditorSceneManager.CloseScene(scene, true)) restored = false;
                    }
                    if (previousActive.IsValid() && previousActive.isLoaded) SceneManager.SetActiveScene(previousActive);
                    foreach (var source in sourceHashes)
                        if (!File.Exists(source.Key) || HashFile(source.Key) != source.Value) unchanged = false;
                }
                catch (Exception) { restored = false; unchanged = false; }
                report.sourceSceneBytesUnchanged = unchanged; report.sceneStateRestored = restored;
                if (!unchanged || !restored)
                {
                    report.status = "failed";
                    report.reason = !unchanged ? "SOURCE_SCENE_CHANGE_OBSERVED_REVIEW_REQUIRED" : "SCENE_RESTORE_INCOMPLETE_PRESERVED_UNSAVED_WORK";
                }
                report.activeShot = "";
                report.settingsAtFinish = CurrentSettings();
                if (!SameSettings(report.settingsAtStart, report.settingsAtFinish)) report.captureSettingsVaried = true;
                WriteStatus();
            }
            finally
            {
                // Clear operation state before releasing: a pending domain reload
                // may begin immediately. Release only this request's one lock,
                // even if restoration/settings/readback/report I/O threw.
                busy = false; plan = null;
                rendererStates.Clear(); addedScenes.Clear(); activatedVisuals.Clear(); homes.Clear(); buildings.Clear(); authoredHomes = null; sourceHashes.Clear();
                if (ownsReloadLock)
                {
                    ownsReloadLock = false;
                    EditorApplication.UnlockReloadAssemblies();
                }
            }
        }
        static RenderEnvironment ReadRenderEnvironment()
        {
            RenderPipelineAsset asset = GraphicsSettings.currentRenderPipeline;
            var urp = asset as UniversalRenderPipelineAsset;
            Light sun = RenderSettings.sun;
            var result = new RenderEnvironment {
                observedUtc = DateTime.UtcNow.ToString("O"), pipelineName = asset != null ? asset.name : "BUILT_IN_RENDER_PIPELINE",
                urpAvailable = urp != null,
                supportsMainLightShadows = urp != null && urp.supportsMainLightShadows,
                supportsSoftShadows = urp != null && urp.supportsSoftShadows,
                shadowCascadeCount = urp != null ? urp.shadowCascadeCount : -1,
                mainLightShadowmapResolution = urp != null ? urp.mainLightShadowmapResolution : -1,
                sunAssigned = sun != null, sunEnabled = sun != null && sun.isActiveAndEnabled,
                sunName = sun != null ? sun.name : "UNASSIGNED", sunShadows = sun != null ? sun.shadows.ToString() : "UNASSIGNED",
                sunShadowStrength = sun != null ? sun.shadowStrength : 0f,
                sunShadowBias = sun != null ? sun.shadowBias : 0f,
                sunShadowNormalBias = sun != null ? sun.shadowNormalBias : 0f,
                sunIntensity = sun != null ? sun.intensity : 0f
            };
            result.terrains = Terrain.activeTerrains.Where(t => t != null)
                .OrderBy(t => t.name, StringComparer.Ordinal).Select(t => {
                    Material material = t.materialTemplate;
                    Shader shader = material != null ? material.shader : null;
                    return new TerrainRenderEnvironment { name = t.name, scene = t.gameObject.scene.path,
                        materialAssigned = material != null, materialName = material != null ? material.name : "UNASSIGNED",
                        shaderAssigned = shader != null, runtimeShaderName = shader != null ? shader.name : "UNASSIGNED",
                        isSupported = shader != null && shader.isSupported, drawInstanced = t.drawInstanced };
                }).ToArray();
            result.shaderSources = new[] {
                "Assets/AarisWorld/Surfaces/AarisWeatheredArchitecture.shader",
                "Assets/AarisWorld/Surfaces/AarisGlcoreTerrainPreview.shader"
            }.Select(path => {
                bool exists = File.Exists(path);
                return new ShaderSourceEnvironment { path = path, exists = exists, sha256 = exists ? HashFile(path) : null };
            }).ToArray();
            return result;
        }
        static CaptureSettings CurrentSettings()
        {
            int quality = QualitySettings.GetQualityLevel();
            string[] names = QualitySettings.names;
            RenderPipelineAsset asset = GraphicsSettings.currentRenderPipeline;
            UniversalRenderPipelineAsset urp = asset as UniversalRenderPipelineAsset;
            return new CaptureSettings {
                actualGraphicsDeviceName = SystemInfo.graphicsDeviceName,
                qualityIndex = quality,
                activeQuality = quality >= 0 && quality < names.Length ? names[quality] : "UNKNOWN",
                pipelineName = asset != null ? asset.name : "BUILT_IN_RENDER_PIPELINE",
                urpSettingsAvailable = urp != null,
                renderScale = urp != null ? urp.renderScale : 1f,
                shadowDistance = urp != null ? urp.shadowDistance : QualitySettings.shadowDistance
            };
        }
        static bool SameSettings(CaptureSettings a, CaptureSettings b)
        {
            return a != null && b != null && a.actualGraphicsDeviceName == b.actualGraphicsDeviceName &&
                a.qualityIndex == b.qualityIndex && a.activeQuality == b.activeQuality && a.pipelineName == b.pipelineName &&
                a.urpSettingsAvailable == b.urpSettingsAvailable && Mathf.Approximately(a.renderScale, b.renderScale) &&
                Mathf.Approximately(a.shadowDistance, b.shadowDistance);
        }
        static string HashBytes(byte[] data) { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant(); }
        static string HashFile(string path) { using (var sha = SHA256.Create()) using (var input = File.OpenRead(path)) return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant(); }
        static void Require(bool condition, string reason) { if (!condition) throw new InvalidOperationException(reason); }
        static void RecordPrivateException(Exception error)
        {
            // A bounded private diagnostic preserves the cause without exposing
            // arbitrary exception text in the public-friendly status receipt.
            try
            {
                string output = busy && report != null && !string.IsNullOrEmpty(report.outputDirectory)
                    ? report.outputDirectory : Folder;
                Directory.CreateDirectory(output);
                File.AppendAllText(Path.Combine(output, "capture-exceptions.private.log"),
                    DateTime.UtcNow.ToString("O") + "\n" + error + "\n");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        static string SafeFailure(Exception error)
        {
            // Keep the finite diagnostic code when a private exception also names
            // its house/view. Never copy arbitrary exception text into the receipt.
            string code = (error.Message ?? "").Split(' ')[0];
            return error is InvalidOperationException && Regex.IsMatch(code, "^[A-Z0-9_]{1,160}$") ? code : error.GetType().Name;
        }
        static void WriteRejected(string reason)
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(StatusFile, JsonUtility.ToJson(new Report { status = "rejected", reason = reason, updatedUtc = DateTime.UtcNow.ToString("O") }, true));
        }
        static void WriteStatus()
        {
            report.updatedUtc = DateTime.UtcNow.ToString("O"); report.frames = frames.ToArray();
            string json = JsonUtility.ToJson(report, true);
            File.WriteAllText(StatusFile, json);
            if (!string.IsNullOrEmpty(report.outputDirectory)) File.WriteAllText(Path.Combine(report.outputDirectory, "report.json"), json);
        }
    }
}
#endif
