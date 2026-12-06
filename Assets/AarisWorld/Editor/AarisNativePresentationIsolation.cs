#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Explicit, dedicated-process visual QA only. This changes rendering
    // selection, never world simulation, source assets or collision masks.
    [InitializeOnLoad]
    public static class AarisNativePresentationIsolation
    {
        private const string Key = "AarisNativePresentationIsolation";
        // URP's production opaque/transparent filters exclude arbitrary high
        // layers. Borrow the admitted builtin TransparentFX layer only after
        // proving it has no unrelated scene renderers. Physics layers remain
        // untouched; IncludeVisualHierarchy refuses active Collider owners.
        public const int VisualLayer = 1;
        public const int AllowedMask = (1 << 8) | (1 << VisualLayer);
        public static event Action BeforeGameCameraRender;
        public static bool Requested =>
            Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_RENDERING") == "isolated" ||
            Environment.GetEnvironmentVariable("AARIS_POSE_QA_RENDERING") == "isolated";
        private static bool Active => Requested && !SessionState.GetBool(Key + ".quiescing", false);
        private static readonly Dictionary<int, CameraState> runtimeCameras = new Dictionary<int, CameraState>();
        private static readonly Dictionary<GameObject, int> layers = new Dictionary<GameObject, int>();
        private static readonly HashSet<int> includedRoots = new HashSet<int>();
        private static readonly Dictionary<int, int> rendererCheckedCameraPipelines = new Dictionary<int, int>();

        [Serializable] private sealed class CameraState
        {
            public string globalId, name, scenePath;
            public int mask, clear, depth, color, volume;
            public Color background;
            public bool enabled, occlusion, hasUrp, shadows, post;
            [NonSerialized] public Camera camera;
        }
        [Serializable] private sealed class EditStates { public List<CameraState> cameras = new List<CameraState>(); }
        [Serializable] private sealed class IsolationEvidence
        {
            public string scope = "PRESENTATION ONLY: real Unity player/tactical/HUD assets; terrain/world rasterization excluded. " +
                "Original scene simulation and colliders remain active. Per-camera shadows/post-processing/depth/opaque copies " +
                "are disabled only in this dedicated QA session. No full-scene or handset performance claim.";
            public string unity, sourceCommit, graphicsApi, failure;
            public int allowedMask = AllowedMask, qaVisualLayer = VisualLayer, closedSceneViews;
            public int runtimeCamerasObserved, rendererLayerOverrides, rendererLayersRestored, destroyedVisualObjects;
            public int savedSceneCameras, restoredSceneCameras, unloadedOriginalSceneCameras;
            public bool runtimeRestoreCompleted, editRestoreCompleted;
            public int rendererAdmissionChecks, lastOpaqueMask, lastTransparentMask, lastPrepassMask;
            public string lastVerifiedRenderer;
        }

        static AarisNativePresentationIsolation()
        {
            if (!Requested || !Application.isBatchMode) return;
            // Register before executeMethod: an Editor can restore its prior
            // scene/layout before that method runs. The render callback also
            // prevents a late-created SceneView from drawing the full world.
            RenderPipelineManager.beginCameraRendering += BeforeCamera;
            EditorSceneManager.sceneOpened += SceneOpened;
            SceneManager.sceneLoaded += RuntimeSceneLoaded;
            EditorApplication.playModeStateChanged += PlayModeChanged;
            EditorApplication.update += CloseBackgroundViews;
            if (Active)
            {
                CloseBackgroundViews();
                for (int i = 0; i < SceneManager.sceneCount; i++) ApplyToLoadedScene(SceneManager.GetSceneAt(i));
            }
        }

        public static void PrepareBeforeSceneOpen(string outputDirectory)
        {
            if (!Requested || !Application.isBatchMode) throw new InvalidOperationException("ISOLATED_BATCH_MODE_REQUIRED");
            string path = Path.GetFullPath(outputDirectory);
            if (!path.StartsWith("/tmp/", StringComparison.Ordinal)) throw new InvalidOperationException("VISUAL_OUTPUT_MUST_BE_TMP");
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) throw new InvalidOperationException("REAL_GRAPHICS_DEVICE_REQUIRED");
            Directory.CreateDirectory(path);
            SessionState.SetString(Key + ".folder", path);
            SessionState.SetBool(Key + ".quiescing", false);
            CloseBackgroundViews();
            for (int i = 0; i < SceneManager.sceneCount; i++) ApplyToLoadedScene(SceneManager.GetSceneAt(i));
        }

        public static void CloseBackgroundViews()
        {
            if (!Active) return;
            var views = Resources.FindObjectsOfTypeAll<SceneView>();
            for (int i = 0; i < views.Length; i++)
                if (views[i] != null) { views[i].Close(); SessionState.SetInt(Key + ".views", SessionState.GetInt(Key + ".views", 0) + 1); }
        }

        private static void SceneOpened(Scene scene, OpenSceneMode mode)
        {
            if (!Active) return;
            CloseBackgroundViews();
            ApplyToLoadedScene(scene);
        }
        private static void RuntimeSceneLoaded(Scene scene, LoadSceneMode mode) { if (Active) ApplyToLoadedScene(scene); }

        public static void ApplyToLoadedScene(Scene scene)
        {
            if (!Active || !scene.IsValid() || !scene.isLoaded) return;
            foreach (var root in scene.GetRootGameObjects())
                foreach (var camera in root.GetComponentsInChildren<Camera>(true)) Constrain(camera);
        }

        private static CameraState Capture(Camera camera)
        {
            var data = camera.GetComponent<UniversalAdditionalCameraData>();
            return new CameraState {
                camera = camera, name = camera.name, scenePath = camera.gameObject.scene.path,
                enabled = camera.enabled, mask = camera.cullingMask,
                clear = (int)camera.clearFlags, background = camera.backgroundColor, occlusion = camera.useOcclusionCulling,
                hasUrp = data != null, shadows = data != null && data.renderShadows,
                post = data != null && data.renderPostProcessing,
                depth = data != null ? (int)data.requiresDepthOption : 0,
                color = data != null ? (int)data.requiresColorOption : 0,
                volume = data != null ? data.volumeLayerMask.value : 0
            };
        }

        private static EditStates ReadEditStates()
        {
            string json = SessionState.GetString(Key + ".edit", "");
            return string.IsNullOrEmpty(json) ? new EditStates() : JsonUtility.FromJson<EditStates>(json);
        }

        private static void Remember(Camera camera)
        {
            int id = camera.GetInstanceID();
            if (runtimeCameras.ContainsKey(id)) return;
            var state = Capture(camera);
            runtimeCameras.Add(id, state);
            SessionState.SetInt(Key + ".cameraCount", SessionState.GetInt(Key + ".cameraCount", 0) + 1);
            // Keep original saved-scene settings across the Play domain reload.
            // A repeat capture must not replace them with an already masked value.
            if (!Application.isPlaying && !EditorApplication.isPlayingOrWillChangePlaymode &&
                camera.gameObject.scene.IsValid() && !string.IsNullOrEmpty(camera.gameObject.scene.path))
            {
                state.globalId = GlobalObjectId.GetGlobalObjectIdSlow(camera).ToString();
                var edit = ReadEditStates();
                bool exists = false;
                foreach (var old in edit.cameras) if (old.globalId == state.globalId) { exists = true; break; }
                if (!exists) { edit.cameras.Add(state); SessionState.SetString(Key + ".edit", JsonUtility.ToJson(edit)); }
            }
        }

        private static void Constrain(Camera camera)
        {
            if (camera == null) return;
            Remember(camera);
            if (Application.isPlaying && camera.cameraType == CameraType.Game)
                VerifyRendererAdmission(camera);
            // A photograph can narrow the mask further (e.g. pose layer 8).
            // Never widen that caller's selection during its manual Render.
            camera.cullingMask &= camera.cameraType == CameraType.Game ? AllowedMask : 0;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(.11f, .15f, .19f, 1f);
            camera.useOcclusionCulling = false;
            var data = camera.GetComponent<UniversalAdditionalCameraData>();
            if (data != null)
            {
                data.renderShadows = false; data.renderPostProcessing = false;
                data.requiresDepthOption = CameraOverrideOption.Off;
                data.requiresColorOption = CameraOverrideOption.Off;
                data.volumeLayerMask = 0;
            }
        }

        private static void VerifyRendererAdmission(Camera camera)
        {
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (pipeline == null) throw new InvalidOperationException("QA_PRESENTATION_REQUIRES_ACTIVE_URP");
            int cameraId = camera.GetInstanceID(), pipelineId = pipeline.GetInstanceID();
            if (rendererCheckedCameraPipelines.TryGetValue(cameraId, out int checkedPipeline) &&
                checkedPipeline == pipelineId) return;
            int selected = -1;
            var additional = camera.GetComponent<UniversalAdditionalCameraData>();
            if (additional != null)
                using (var serializedCamera = new SerializedObject(additional))
                {
                    var index = serializedCamera.FindProperty("m_RendererIndex");
                    if (index == null) throw new InvalidOperationException("QA_CAMERA_RENDERER_INDEX_UNAVAILABLE");
                    selected = index.intValue;
                }
            // Read the exact active camera/default selection. These serialized
            // properties are never assigned or ApplyModifiedProperties'd.
            using (var serializedPipeline = new SerializedObject(pipeline))
            {
                var defaultIndex = serializedPipeline.FindProperty("m_DefaultRendererIndex");
                var renderers = serializedPipeline.FindProperty("m_RendererDataList");
                if (defaultIndex == null || renderers == null || !renderers.isArray)
                    throw new InvalidOperationException("QA_URP_RENDERER_SELECTION_UNAVAILABLE");
                if (selected < 0) selected = defaultIndex.intValue;
                if (selected < 0 || selected >= renderers.arraySize)
                    throw new InvalidOperationException("QA_URP_RENDERER_INDEX_OUT_OF_RANGE");
                var data = renderers.GetArrayElementAtIndex(selected).objectReferenceValue as UniversalRendererData;
                if (data == null) throw new InvalidOperationException("QA_URP_FORWARD_RENDERER_DATA_UNAVAILABLE");
                int opaque = data.opaqueLayerMask.value, transparent = data.transparentLayerMask.value;
                if ((opaque & AllowedMask) != AllowedMask || (transparent & AllowedMask) != AllowedMask)
                    throw new InvalidOperationException("QA_URP_FILTER_EXCLUDES_VISUAL_LAYER camera=" + camera.name +
                        " renderer=" + data.name + " opaque=" + opaque + " transparent=" + transparent);
                SessionState.SetInt(Key + ".rendererChecks", SessionState.GetInt(Key + ".rendererChecks", 0) + 1);
                SessionState.SetInt(Key + ".opaqueMask", opaque);
                SessionState.SetInt(Key + ".transparentMask", transparent);
                SessionState.SetInt(Key + ".prepassMask", data.prepassLayerMask.value);
                SessionState.SetString(Key + ".verifiedRenderer", pipeline.name + "/" + selected + "/" + data.name);
            }
            rendererCheckedCameraPipelines[cameraId] = pipelineId;
        }

        private static void BeforeCamera(ScriptableRenderContext context, Camera camera)
        {
            if (Requested && SessionState.GetBool(Key + ".quiescing", false))
            {
                // A Play-exit scene reload may briefly expose another camera
                // before the harness's final Editor tick. Keep that interval
                // blank; exact saved settings restore synchronously at Exit.
                Constrain(camera);
                if (camera != null) { camera.cullingMask = 0; camera.enabled = false; }
                return;
            }
            if (!Active) return;
            Constrain(camera); // This callback precedes URP native culling.
            if (Application.isPlaying && camera != null && camera.cameraType == CameraType.Game)
                BeforeGameCameraRender?.Invoke();
        }

        public static void AssertReservedLayerUnused(Scene scene)
        {
            if (LayerMask.LayerToName(VisualLayer) != "TransparentFX")
                throw new InvalidOperationException("QA_VISUAL_LAYER_NAME_MISMATCH");
            foreach (var root in scene.GetRootGameObjects())
                foreach (var item in root.GetComponentsInChildren<Renderer>(true))
                    if (item.gameObject.layer == VisualLayer && !layers.ContainsKey(item.gameObject))
                        throw new InvalidOperationException("QA_VISUAL_LAYER_ALREADY_USED_" + item.name);
        }

        public static void IncludeVisualHierarchy(GameObject root)
        {
            if (!Active || root == null || includedRoots.Contains(root.GetInstanceID())) return;
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0) return;
            foreach (var renderer in renderers)
            {
                GameObject visual = renderer.gameObject;
                foreach (var collider in visual.GetComponents<Collider>())
                    if (collider.enabled) throw new InvalidOperationException("REFUSE_TO_RELAYER_ACTIVE_COLLIDER_" + visual.name);
                if (!layers.ContainsKey(visual)) layers.Add(visual, visual.layer);
                visual.layer = VisualLayer;
            }
            includedRoots.Add(root.GetInstanceID());
            SessionState.SetInt(Key + ".layerCount", layers.Count);
        }

        private static void Restore(Camera camera, CameraState state)
        {
            camera.cullingMask = state.mask; camera.clearFlags = (CameraClearFlags)state.clear;
            camera.backgroundColor = state.background; camera.useOcclusionCulling = state.occlusion;
            var data = camera.GetComponent<UniversalAdditionalCameraData>();
            if (state.hasUrp && data != null)
            {
                data.renderShadows = state.shadows; data.renderPostProcessing = state.post;
                data.requiresDepthOption = (CameraOverrideOption)state.depth;
                data.requiresColorOption = (CameraOverrideOption)state.color;
                data.volumeLayerMask = state.volume;
            }
        }

        public static void QuiesceAndRestoreBeforeLeavingPlay()
        {
            if (!Requested || SessionState.GetBool(Key + ".quiescing", false)) return;
            SessionState.SetBool(Key + ".quiescing", true);
            int restored = 0, destroyed = 0;
            foreach (var pair in runtimeCameras)
            {
                var camera = pair.Value.camera;
                if (camera == null) continue;
                // Stop automatic drawing before restoring masks. Runtime
                // camera objects are about to be destroyed by normal Play exit;
                // the saved Edit-mode enabled state restores after Play exits.
                if (Application.isPlaying) camera.enabled = false;
                Restore(camera, pair.Value);
            }
            foreach (var pair in layers)
            {
                if (pair.Key == null) { destroyed++; continue; }
                pair.Key.layer = pair.Value; restored++;
            }
            layers.Clear(); includedRoots.Clear(); rendererCheckedCameraPipelines.Clear();
            SessionState.SetInt(Key + ".restoredLayers", restored);
            SessionState.SetInt(Key + ".destroyedLayers", destroyed);
            SessionState.SetBool(Key + ".runtimeRestored", true);
        }

        private static void PlayModeChanged(PlayModeStateChange state)
        {
            if (Requested && state == PlayModeStateChange.EnteredEditMode &&
                SessionState.GetBool(Key + ".quiescing", false))
                SessionState.SetBool(Key + ".editEntered", true);
            // The harness calls FinalizeAfterPlayMode immediately before Exit.
            // Restoring a full mask earlier in this event would permit another
            // ordinary GameView repaint between EnteredEditMode and that exit.
        }

        public static bool FinalizeAfterPlayMode()
        {
            if (!Requested) return true;
            if (EditorApplication.isPlayingOrWillChangePlaymode) return false;
            string failure = ""; int restored = 0, unloaded = 0;
            var edit = ReadEditStates();
            try
            {
                foreach (var state in edit.cameras)
                {
                    if (!GlobalObjectId.TryParse(state.globalId, out var id)) throw new InvalidOperationException("CAMERA_ID_INVALID");
                    Camera camera = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as Camera;
                    if (camera == null)
                    {
                        // OpenScene(Single) can unload the Editor's original
                        // scene before this run. Its asset was never saved or
                        // rewritten, so report that case separately rather
                        // than falsely counting an in-memory restoration.
                        Scene original = SceneManager.GetSceneByPath(state.scenePath);
                        if (!original.IsValid() || !original.isLoaded) { unloaded++; continue; }
                        throw new InvalidOperationException("SAVED_SCENE_CAMERA_NOT_RESTORED_" + state.name);
                    }
                    Restore(camera, state);
                    camera.enabled = state.enabled;
                    if (camera.cullingMask != state.mask || camera.clearFlags != (CameraClearFlags)state.clear ||
                        camera.enabled != state.enabled)
                        throw new InvalidOperationException("CAMERA_SETTINGS_RESTORE_MISMATCH");
                    restored++;
                }
                if (!SessionState.GetBool(Key + ".runtimeRestored", false)) throw new InvalidOperationException("RUNTIME_RESTORE_NOT_OBSERVED");
            }
            catch (Exception error) { failure = error.ToString(); }
            string folder = SessionState.GetString(Key + ".folder", "");
            if (folder.StartsWith("/tmp/", StringComparison.Ordinal))
            {
                var evidence = new IsolationEvidence {
                    unity = Application.unityVersion, sourceCommit = Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_COMMIT"),
                    graphicsApi = SystemInfo.graphicsDeviceType.ToString(), failure = failure,
                    rendererAdmissionChecks = SessionState.GetInt(Key + ".rendererChecks", 0),
                    lastOpaqueMask = SessionState.GetInt(Key + ".opaqueMask", 0),
                    lastTransparentMask = SessionState.GetInt(Key + ".transparentMask", 0),
                    lastPrepassMask = SessionState.GetInt(Key + ".prepassMask", 0),
                    lastVerifiedRenderer = SessionState.GetString(Key + ".verifiedRenderer", ""),
                    closedSceneViews = SessionState.GetInt(Key + ".views", 0),
                    runtimeCamerasObserved = SessionState.GetInt(Key + ".cameraCount", 0),
                    rendererLayerOverrides = SessionState.GetInt(Key + ".layerCount", 0),
                    rendererLayersRestored = SessionState.GetInt(Key + ".restoredLayers", 0),
                    destroyedVisualObjects = SessionState.GetInt(Key + ".destroyedLayers", 0),
                    savedSceneCameras = edit.cameras.Count, restoredSceneCameras = restored,
                    unloadedOriginalSceneCameras = unloaded,
                    runtimeRestoreCompleted = SessionState.GetBool(Key + ".runtimeRestored", false),
                    editRestoreCompleted = string.IsNullOrEmpty(failure)
                };
                File.WriteAllText(Path.Combine(folder, "presentation-isolation.json"), JsonUtility.ToJson(evidence, true));
            }
            else failure += "\nMISSING_PRESENTATION_OUTPUT_PATH";
            SessionState.SetString(Key + ".failure", failure);
            return string.IsNullOrEmpty(failure);
        }
    }
}
#endif
