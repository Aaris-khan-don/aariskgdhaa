using System;
using System.Collections;
using System.Globalization;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview
{
    /// <summary>
    /// First-scene lobby and explicit presentation handoff. The world is allowed
    /// to activate normally behind the opaque menu; its flight clock and game
    /// camera wait for Start. Never park the global async queue at 90 percent.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class AarisMatchLoading : MonoBehaviour
    {
        public const string LaunchScenePath = "Assets/AarisWorld/Scenes/AarisMatchLoading.unity";
        public const string WorldScenePath = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        // The shipped URP renderer draws Ignore Raycast, but excludes layer 31.
        // Remote placement and the portrait camera's 8 m clip isolate this
        // non-interactive rig without changing shared renderer asset masks.
        private const int PreviewLayer = 2;
        private static AarisMatchLoading instance;
        private static double worldLoadStartedAt = -1d;
        private AsyncOperation worldLoad;
        private AarisLobbyView lobby;
        private AarisCharacterVisual previewVisual;
        private GameObject previewRoot, preparedAircraft;
        private Transform[] preparedPropellers;
        private Camera previewCamera, lobbyCamera, matchCamera;
        private Light previewLight;
        private bool matchCameraWasEnabled;
        private RenderTexture previewTexture;
        private UniversalAdditionalCameraData previewCameraData;
        private UniversalRenderer previewDepthRenderer;
        private DepthPrimingMode previousPreviewDepthPriming;
        private bool previewRenderHooks;
        private EventSystem ownedEvents;
        private AarisOfflineDrop flight;
        private AarisCharacterVisual matchVisual;
        private AarisVanguardCoat previewOutfit;
        private bool preparing, failed, worldActivated, startRequested, departing, departureReleased;
        private bool aircraftWarm, wardrobeWarm;
        private float nextStatusAt;
        private double worldActivatedAt = -1d;
        private string failureMessage;

        internal static bool HoldsFlight => instance != null && !instance.departureReleased;
        internal bool ReadyToDeploy => !preparing && worldActivated && flight != null &&
            flight.PresentationReady && matchVisual != null && matchVisual.HasWorkingHumanoid;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() { instance = null; worldLoadStartedAt = -1d; }

        private void Awake()
        {
            if (instance != null && instance != this) { Destroy(gameObject); return; }
            instance = this;
            DontDestroyOnLoad(gameObject);
            lobby = AarisLobbyView.Create(transform, RequestStart, SelectOutfit, RotatePreview);
            EnsureEventSystem();
            SceneManager.sceneLoaded += SceneLoaded;
            CreatePreviewStage();
        }

        private void OnEnable()
        {
            if (instance != this || previewRenderHooks) return;
            previewRenderHooks = true;
            RenderPipelineManager.beginCameraRendering += BeginPreviewRender;
            RenderPipelineManager.endCameraRendering += EndPreviewRender;
        }

        private void OnDisable() { ReleasePreviewRenderHooks(); }

        private void BeginPreviewRender(ScriptableRenderContext context, Camera camera)
        {
            // Clear a pending scope before any next camera, including after an
            // interrupted render. URP renders its cameras sequentially.
            RestorePreviewDepthPriming();
            if (camera != previewCamera || previewCameraData == null) return;
            var renderer = previewCameraData.scriptableRenderer as UniversalRenderer;
            if (renderer == null) return;
            // This small isolated portrait needs one ordinary opaque pass.
            // URP's Auto priming prepass can fail its offscreen depth-only
            // attachment on GL, then Equal rejects every opaque fragment.
            // Scope the runtime instance, never the shared renderer asset or
            // the next world camera. Reacquire after a pipeline/quality switch.
            previewDepthRenderer = renderer;
            previousPreviewDepthPriming = renderer.depthPrimingMode;
            renderer.depthPrimingMode = DepthPrimingMode.Disabled;
        }

        private void EndPreviewRender(ScriptableRenderContext context, Camera camera)
        {
            if (camera == previewCamera) RestorePreviewDepthPriming();
        }

        private void RestorePreviewDepthPriming()
        {
            var renderer = previewDepthRenderer;
            previewDepthRenderer = null;
            if (renderer != null && renderer.depthPrimingMode == DepthPrimingMode.Disabled)
                renderer.depthPrimingMode = previousPreviewDepthPriming;
        }

        private void ReleasePreviewRenderHooks()
        {
            if (previewRenderHooks)
            {
                RenderPipelineManager.beginCameraRendering -= BeginPreviewRender;
                RenderPipelineManager.endCameraRendering -= EndPreviewRender;
                previewRenderHooks = false;
            }
            RestorePreviewDepthPriming();
        }

        private void Start()
        {
            if (instance == this) StartCoroutine(PrepareLobbyAndWorld());
        }

        private void EnsureEventSystem()
        {
            if (EventSystem.current != null) return;
            var events = new GameObject("Aaris input", typeof(EventSystem), typeof(StandaloneInputModule));
            events.transform.SetParent(transform, false);
            ownedEvents = events.GetComponent<EventSystem>();
        }

        private void CreatePreviewStage()
        {
            // URP still has a display camera for its overlay-UI pass while the
            // separate portrait camera renders into a small texture.
            var backdrop = new GameObject("Lobby display camera");
            backdrop.transform.SetParent(transform, false);
            lobbyCamera = backdrop.AddComponent<Camera>();
            lobbyCamera.clearFlags = CameraClearFlags.SolidColor;
            lobbyCamera.backgroundColor = new Color(.035f,.054f,.077f);
            lobbyCamera.cullingMask = 0;
            lobbyCamera.depth = 100f;
            lobbyCamera.allowHDR = lobbyCamera.allowMSAA = false;
            var backdropData = lobbyCamera.GetUniversalAdditionalCameraData();
            backdropData.renderShadows = false;
            backdropData.renderPostProcessing = false;
            backdropData.requiresDepthOption = CameraOverrideOption.Off;
            backdropData.requiresColorOption = CameraOverrideOption.Off;
            // This actor has no gameplay motor, inventory, combat or input.
            // Its disabled capsule is used only by the existing rig fitter.
            previewRoot = new GameObject("Lobby operator");
            previewRoot.transform.SetParent(transform, false);
            previewRoot.transform.position = new Vector3(0f, -2500f, 0f);
            previewRoot.transform.rotation = Quaternion.Euler(0f, -14f, 0f);
            previewRoot.layer = PreviewLayer;
            var capsule = previewRoot.AddComponent<CharacterController>();
            capsule.height = 1.78f;
            capsule.radius = .28f;
            capsule.center = new Vector3(0f, .89f, 0f);
            capsule.enabled = false;
            previewVisual = previewRoot.AddComponent<AarisCharacterVisual>();
            previewVisual.ConfigureLobbyPreview();

            var cameraObject = new GameObject("Lobby portrait camera");
            cameraObject.transform.SetParent(transform, false);
            previewCamera = cameraObject.AddComponent<Camera>();
            previewCamera.clearFlags = CameraClearFlags.SolidColor;
            previewCamera.backgroundColor = new Color(.075f,.105f,.135f,0f);
            previewCamera.cullingMask = 1 << PreviewLayer;
            previewCamera.allowHDR = false;
            previewCamera.allowMSAA = false;
            previewCamera.useOcclusionCulling = false;
            previewCamera.nearClipPlane = .1f;
            previewCamera.farClipPlane = 8f;
            previewCamera.fieldOfView = 33f;
            previewCamera.transform.position = previewRoot.transform.position + new Vector3(0f,.94f,3.5f);
            previewCamera.transform.LookAt(previewRoot.transform.position + new Vector3(0f,.92f,0f));
            var data = previewCameraData = previewCamera.GetUniversalAdditionalCameraData();
            data.renderShadows = false;
            data.renderPostProcessing = false;
            data.requiresDepthOption = CameraOverrideOption.Off;
            data.requiresColorOption = CameraOverrideOption.Off;
            previewTexture = new RenderTexture(512, 640, 16, RenderTextureFormat.ARGB32)
                { name = "Aaris lobby portrait", antiAliasing = 1, useMipMap = false };
            previewTexture.Create();
            previewCamera.targetTexture = previewTexture;
            lobby.Avatar.texture = previewTexture;

            var key = new GameObject("Lobby soft key");
            key.transform.SetParent(transform, false);
            key.transform.rotation = Quaternion.Euler(28f, -32f, 0f);
            previewLight = key.AddComponent<Light>();
            previewLight.type = LightType.Directional;
            previewLight.color = new Color(.85f,.93f,1f);
            previewLight.intensity = 1.35f;
            previewLight.shadows = LightShadows.None;
            previewLight.cullingMask = 1 << PreviewLayer;
        }

        private IEnumerator PrepareLobbyAndWorld()
        {
            if (preparing) yield break;
            preparing = true;
            failed = false;
            // Present the menu before any large resource integration.
            yield return null;
            yield return AarisWardrobe.Prewarm();
            wardrobeWarm = true;
            SelectOutfit(AarisWardrobe.SelectedIndex);

            // The real preview warms the same character, avatar and animation
            // resources the match will use. Do not overlap its first rig build
            // with aircraft integration or world activation.
            double deadline = Time.realtimeSinceStartupAsDouble + 45d;
            while (previewVisual != null && !previewVisual.HasWorkingHumanoid &&
                previewVisual.enabled && Time.realtimeSinceStartupAsDouble < deadline)
                yield return null;
            if (previewVisual != null && previewVisual.HasWorkingHumanoid)
            {
                previewOutfit = previewRoot.GetComponentInChildren<AarisVanguardCoat>(true);
                if (previewOutfit != null) previewOutfit.RefreshWardrobe();
            }

            yield return PrepareAircraft();
            yield return null;
            BeginWorldLoad();
            preparing = false;
        }

        private IEnumerator PrepareAircraft()
        {
            if (preparedAircraft != null) { aircraftWarm = true; yield break; }
            ResourceRequest request = Resources.LoadAsync<GameObject>("AarisDrop/CargoPlaneRealistic");
            request.priority = -1;
            yield return request;
            GameObject source = request.asset as GameObject;
            bool highDetail = source != null;
            if (source == null)
            {
                request = Resources.LoadAsync<GameObject>("AarisDrop/CargoPlane");
                request.priority = -1;
                yield return request;
                source = request.asset as GameObject;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            yield return AarisOfflineDropVisuals.PrewarmAircraftFinishes();
#endif
            AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialAircraft();
            yield return null;
            // Prepare one aircraft while the menu is showing. Flight claims
            // this same hierarchy instead of instantiating it again at Start.
            try
            {
                preparedAircraft = AarisOfflineDropVisuals.CreatePlane(new Vector3(0f,-3000f,0f),
                    Quaternion.identity, out preparedPropellers, source, highDetail, true);
                if (preparedAircraft != null)
                {
                    preparedAircraft.SetActive(false);
                    preparedAircraft.transform.SetParent(transform, true);
                    aircraftWarm = true;
                }
            }
            catch (Exception error)
            {
                // The existing drop retains its validated fallback path.
                Debug.LogWarning("AARIS_LOBBY_AIRCRAFT_PREWARM " + error.GetType().Name);
            }
        }

        private void BeginWorldLoad()
        {
            if (worldLoad != null && !worldLoad.isDone) return;
            worldActivated = false;
            worldActivatedAt = -1d;
            flight = null;
            matchVisual = null;
            worldLoadStartedAt = Time.realtimeSinceStartupAsDouble;
            Debug.Log("AARIS_BOOT_WORLD_LOAD_BEGIN");
            try
            {
                int index = SceneUtility.GetBuildIndexByScenePath(WorldScenePath);
                if (index >= 0) worldLoad = SceneManager.LoadSceneAsync(index, LoadSceneMode.Single);
            }
            catch (ArgumentException error)
            {
                Debug.LogWarning("AARIS_BOOT_WORLD_LOAD_ERROR " + error.GetType().Name);
            }
            // Activation stays enabled: character, plane and additive asset
            // requests must be able to finish behind the retained lobby.
            if (worldLoad != null) return;
            worldLoadStartedAt = -1d;
            failed = true;
            failureMessage = "Island unavailable. Tap Retry.";
            Debug.LogError("AARIS_BOOT_WORLD_NOT_AVAILABLE");
        }

        private void SceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.path != WorldScenePath) return;
            worldActivated = true;
            worldActivatedAt = Time.realtimeSinceStartupAsDouble;
            // A saved EventSystem may join during scene activation. Retain
            // exactly one; if the world reused ours, transfer it on departure.
            var systems = FindObjectsByType<EventSystem>(FindObjectsSortMode.None);
            for (int i = 0; i < systems.Length; i++)
                if (systems[i] != ownedEvents && systems[i].isActiveAndEnabled)
                {
                    if (ownedEvents != null)
                    {
                        ownedEvents.gameObject.SetActive(false);
                        Destroy(ownedEvents.gameObject);
                    }
                    ownedEvents = null;
                    break;
                }
            EnsureEventSystem();
        }

        internal static bool TryTakePreparedAircraft(Scene scene, Vector3 position,
            Quaternion rotation, out GameObject aircraft, out Transform[] propellers)
        {
            aircraft = null;
            propellers = null;
            if (instance == null || instance.preparedAircraft == null) return false;
            aircraft = instance.preparedAircraft;
            propellers = instance.preparedPropellers;
            instance.preparedAircraft = null;
            instance.preparedPropellers = null;
            aircraft.transform.SetParent(null, false);
            SceneManager.MoveGameObjectToScene(aircraft, scene);
            aircraft.transform.SetPositionAndRotation(position, rotation);
            aircraft.SetActive(true);
            return true;
        }

        internal static void RegisterFlight(AarisOfflineDrop drop, Camera camera)
        {
            if (instance == null || instance.departureReleased) return;
            instance.flight = drop;
            instance.matchVisual = drop.GetComponent<AarisCharacterVisual>();
            instance.matchCamera = camera;
            instance.matchCameraWasEnabled = camera != null && camera.enabled;
            // The opaque lobby owns presentation. Avoid drawing the entire
            // island underneath it while character/aircraft assets prepare.
            if (camera != null) camera.enabled = false;
        }

        internal static void ReportWorldAwake()
        {
            if (worldLoadStartedAt < 0d) return;
            double milliseconds = (Time.realtimeSinceStartupAsDouble - worldLoadStartedAt) * 1000d;
            worldLoadStartedAt = -1d;
            Debug.Log("AARIS_BOOT_WORLD_AWAKE elapsed_ms=" +
                milliseconds.ToString("F0", CultureInfo.InvariantCulture));
        }

        internal static void ReportFlightUnavailable()
        {
            if (instance == null) return;
            instance.FailPreparation("Flight unavailable. Tap Retry.", "AARIS_LOBBY_FLIGHT_UNAVAILABLE");
        }

        private void FailPreparation(string message, string diagnostic)
        {
            if (failed) return;
            failed = true;
            failureMessage = message;
            Debug.LogError(diagnostic);
        }

        private void RequestStart()
        {
            if (departing) return;
            if (failed)
            {
                failed = false;
                worldLoad = null;
                StartCoroutine(PrepareLobbyAndWorld());
            }
            startRequested = true;
            AarisWardrobe.Save();
            nextStatusAt = 0f;
        }

        private void SelectOutfit(int index)
        {
            if (departing) return;
            AarisWardrobe.Select(index);
            if (previewOutfit == null && previewRoot != null && previewVisual.HasWorkingHumanoid)
                previewOutfit = previewRoot.GetComponentInChildren<AarisVanguardCoat>(true);
            if (previewOutfit != null) previewOutfit.RefreshWardrobe();
            // The actual hidden match actor may already have been prepared.
            if (matchVisual != null && matchVisual.HasWorkingHumanoid)
            {
                var outfit = matchVisual.GetComponentInChildren<AarisVanguardCoat>(true);
                if (outfit != null) outfit.RefreshWardrobe();
            }
            lobby.SelectOutfit(AarisWardrobe.SelectedIndex);
        }

        private void RotatePreview(float degrees)
        {
            if (!departing && previewRoot != null)
                previewRoot.transform.Rotate(0f, degrees, 0f, Space.World);
        }

        private void Update()
        {
            if (departing || lobby == null) return;
            if (Time.unscaledTime < nextStatusAt) return;
            nextStatusAt = Time.unscaledTime + .12f;
            if (flight != null && matchVisual == null)
                matchVisual = flight.GetComponent<AarisCharacterVisual>();
            bool ready = ReadyToDeploy;
            if (worldActivated && !ready && !failed)
            {
                if (matchVisual != null && !matchVisual.enabled && !matchVisual.HasWorkingHumanoid)
                    FailPreparation("Operator unavailable. Tap Retry.", "AARIS_LOBBY_CHARACTER_UNAVAILABLE");
                else if (worldActivatedAt >= 0d && Time.realtimeSinceStartupAsDouble - worldActivatedAt > 90d)
                    FailPreparation("Flight preparation timed out. Tap Retry.", "AARIS_LOBBY_READINESS_TIMEOUT");
            }
            string status = failed ? failureMessage : ready ? "Island ready. Choose your moment." :
                !wardrobeWarm || previewVisual == null || !previewVisual.HasWorkingHumanoid
                    ? "Preparing your operator" : !aircraftWarm && worldLoad == null
                    ? "Preparing aircraft" : !worldActivated ? "Preparing the island" : "Preparing your flight";
            float progress = ready ? 1f : worldActivated ? .94f :
                worldLoad != null ? .40f + Mathf.Clamp01(worldLoad.progress / .9f) * .50f :
                aircraftWarm ? .38f : wardrobeWarm ? .20f : .04f;
            lobby.SetStatus(status, progress, ready, startRequested, failed);
            if (ready && startRequested && !failed) StartCoroutine(Depart());
        }

        private IEnumerator Depart()
        {
            if (departing) yield break;
            departing = true;
            lobby.DisableInteraction();
            // Apply the latest choice to a rig that completed after the last
            // wardrobe tap, before it can first appear during the drop.
            if (matchVisual != null)
            {
                var outfit = matchVisual.GetComponentInChildren<AarisVanguardCoat>(true);
                if (outfit != null) outfit.RefreshWardrobe();
            }
            AarisWardrobe.Save();
            // Retire native preview resources under the opaque cover. Their
            // PlayableGraph/mesh/material teardown must not hit the first flight
            // frame. The portrait light must not compete with the island sun.
            ReleasePreviewRenderHooks();
            AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
            if (previewRoot != null) previewRoot.SetActive(false);
            if (previewCamera != null) previewCamera.enabled = false;
            if (previewLight != null) previewLight.enabled = false;
            lobby.Avatar.enabled = false;
            lobby.Avatar.texture = null;
            if (previewCamera != null) previewCamera.targetTexture = null;
            if (previewRoot != null) Destroy(previewRoot);
            if (previewCamera != null) Destroy(previewCamera.gameObject);
            if (previewLight != null) Destroy(previewLight.gameObject);
            if (previewTexture != null) { previewTexture.Release(); Destroy(previewTexture); previewTexture = null; }
            yield return null;
            yield return null;
            departureReleased = true;
            if (lobbyCamera != null) lobbyCamera.enabled = false;
            if (matchCamera != null) matchCamera.enabled = matchCameraWasEnabled;
            // The aircraft camera was positioned before its first render.
            // Keep the opaque cover for two frames, then reveal that view.
            yield return null;
            yield return null;
            float elapsed = 0f;
            while (elapsed < .18f)
            {
                elapsed += Time.unscaledDeltaTime;
                lobby.Opacity = 1f - Mathf.Clamp01(elapsed / .18f);
                yield return null;
            }
            if (ownedEvents != null)
            {
                GameObject events = ownedEvents.gameObject;
                events.transform.SetParent(null, false);
                SceneManager.MoveGameObjectToScene(events, SceneManager.GetActiveScene());
                ownedEvents = null;
            }
            Destroy(gameObject);
        }

        private void OnApplicationPause(bool paused) { if (paused) AarisWardrobe.Save(); }

        private void OnDestroy()
        {
            ReleasePreviewRenderHooks();
            SceneManager.sceneLoaded -= SceneLoaded;
            if (instance == this) instance = null;
            if (matchCamera != null && !departureReleased) matchCamera.enabled = matchCameraWasEnabled;
            if (previewCamera != null) previewCamera.targetTexture = null;
            if (previewTexture != null) { previewTexture.Release(); Destroy(previewTexture); }
        }
    }
}
