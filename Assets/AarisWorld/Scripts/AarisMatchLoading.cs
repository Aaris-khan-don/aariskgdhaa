using System;
using System.Collections;
using System.Globalization;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview
{
    // The first scene owns the lobby and then the loading screen. The island
    // and all gameplay systems stay outside the lobby's scene and lifetime.
    [DisallowMultipleComponent]
    public sealed class AarisMatchLoading : MonoBehaviour
    {
        public const string LaunchScenePath = "Assets/AarisWorld/Scenes/AarisMatchLoading.unity";
        public const string WorldScenePath = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";

        private static double worldLoadStartedAt = -1d;
        private AsyncOperation worldLoad;
        private AarisLobby lobby;
        private bool loading;
        private bool failed;
        private GUIStyle statusStyle;
        private GUIStyle recoveryStyle;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() { worldLoadStartedAt = -1d; }

        private void Awake()
        {
            useGUILayout = false;
            var camera = gameObject.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(.055f, .075f, .095f);
            camera.cullingMask = 0;
            camera.allowHDR = false;
            camera.allowMSAA = false;
            camera.useOcclusionCulling = false;
            var cameraData = camera.GetUniversalAdditionalCameraData();
            cameraData.renderShadows = false;
            cameraData.requiresDepthOption = CameraOverrideOption.Off;
            cameraData.requiresColorOption = CameraOverrideOption.Off;
        }

        private void Start() => OpenLobby();

        private void OpenLobby()
        {
            if (loading || lobby != null) return;
            failed = false;
            lobby = new GameObject("Aaris Lobby").AddComponent<AarisLobby>();
            lobby.Open(GetComponent<Camera>(), StartMatch);
        }

        private void Update()
        {
            if (!failed) return;
            if (Input.GetKeyDown(KeyCode.Escape)) OpenLobby();
            else if (Input.GetKeyDown(KeyCode.Return)) StartMatch();
        }

        private void StartMatch()
        {
            // Latch synchronously. Two taps in the presentation frame must
            // never enqueue two single-scene loads, including on retry.
            if (loading) return;
            loading = true;
            if (lobby != null)
            {
                lobby.Close();
                lobby = null;
            }
            StartCoroutine(LoadWorld());
        }

        private IEnumerator LoadWorld()
        {
            failed = false;
            // Give the loading screen a frame before asking Unity to
            // deserialize and integrate the persistent world.
            yield return null;

            worldLoadStartedAt = Time.realtimeSinceStartupAsDouble;
            Debug.Log("AARIS_BOOT_WORLD_LOAD_BEGIN");
            try
            {
                int index = SceneUtility.GetBuildIndexByScenePath(WorldScenePath);
                if (index >= 0)
                    worldLoad = SceneManager.LoadSceneAsync(index, LoadSceneMode.Single);
            }
            catch (Exception error) when (error is ArgumentException || error is UnityException ||
                error is InvalidOperationException)
            {
                Debug.LogWarning("AARIS_BOOT_WORLD_LOAD_ERROR " + error.GetType().Name);
            }

            // Keep Unity's async queue running. The world owns gameplay
            // only after Unity has activated it as the single active scene.
            if (worldLoad != null)
            {
                // Successful single-scene activation destroys this loader. If
                // Unity finishes the operation but leaves us in the launch
                // scene, the player still needs a way out of the loading UI.
                yield return worldLoad;
                if (SceneManager.GetActiveScene() != gameObject.scene) yield break;
                worldLoad = null;
            }
            worldLoadStartedAt = -1d;
            failed = true;
            loading = false;
            Debug.LogError("AARIS_BOOT_WORLD_NOT_AVAILABLE");
        }

        internal static void ReportWorldAwake()
        {
            if (worldLoadStartedAt < 0d) return;
            double milliseconds = (Time.realtimeSinceStartupAsDouble - worldLoadStartedAt) * 1000d;
            worldLoadStartedAt = -1d;
            Debug.Log("AARIS_BOOT_WORLD_AWAKE elapsed_ms=" +
                milliseconds.ToString("F0", CultureInfo.InvariantCulture));
        }

        private void OnGUI()
        {
            if (!loading && !failed) return;
            float progress = worldLoad == null ? 0f : Mathf.Clamp01(worldLoad.progress / .9f);
            DrawStatus(ref statusStyle, failed, progress);
            if (!failed) return;

            Rect safe = AarisLobby.SafeArea;
            float height = Mathf.Min(safe.height * .12f, safe.width * .16f);
            float width = Mathf.Min(height * 3.6f, safe.width * .42f);
            float top = Screen.height - safe.center.y + height * .2f;
            float gap = height * .14f;
            if (recoveryStyle == null)
                recoveryStyle = new GUIStyle(GUI.skin.label)
                    { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, padding = new RectOffset() };
            recoveryStyle.fontSize = Mathf.Max(1, Mathf.RoundToInt(Mathf.Min(height * .32f, width * .12f)));
            if (RecoveryButton(new Rect(safe.center.x - width - gap, top, width, height), "Back to lobby", false))
                OpenLobby();
            else if (RecoveryButton(new Rect(safe.center.x + gap, top, width, height), "Retry", true))
                StartMatch();
        }

        private bool RecoveryButton(Rect area, string caption, bool primary)
        {
            if (Event.current.type == EventType.Repaint)
            {
                Color saved = GUI.color;
                GUI.color = primary ? new Color(1f, .76f, .24f) : new Color(.11f, .21f, .28f);
                GUI.DrawTexture(area, Texture2D.whiteTexture);
                GUI.color = saved;
                var ink = primary ? new Color(.045f, .06f, .085f) : Color.white;
                recoveryStyle.normal.textColor = recoveryStyle.hover.textColor = ink;
                recoveryStyle.active.textColor = new Color(.55f, .61f, .67f);
            }
            return GUI.Button(area, caption, recoveryStyle);
        }

        internal static void DrawStatus(ref GUIStyle statusStyle, bool failed, float progress, bool boarding = false)
        {
            // Use only the built-in GUI resources. Keep loading UI rendering
            // independent of any world camera, texture or material.
            Rect safe = AarisLobby.SafeArea;
            float centerX = safe.center.x;
            float centerY = Screen.height - safe.center.y;
            float width = Mathf.Min(safe.width * .68f, safe.height * .84f);
            float textHeight = Mathf.Min(width * .15f, Mathf.Max(32f, safe.height * .075f));
            if (statusStyle == null)
                statusStyle = new GUIStyle(GUI.skin.label)
                    { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
            statusStyle.fontSize = Mathf.Max(1, Mathf.RoundToInt(textHeight * .55f));
            statusStyle.normal.textColor = Color.white;

            var text = new Rect(centerX - width * .5f, centerY - textHeight,
                width, textHeight);
            if (Event.current.type == EventType.Repaint)
            {
                Color originalColor = GUI.color;
                GUI.color = Color.white;
                GUI.Label(text, failed ? "Match could not load" : boarding ? "Preparing flight" :
                    progress >= 1f ? "Entering island" : "Loading island", statusStyle);
                if (!failed)
                {
                    var bar = new Rect(text.x, centerY + textHeight * .15f,
                        width, Mathf.Max(4f, safe.height * .01f));
                    GUI.color = new Color(.18f, .23f, .29f);
                    GUI.DrawTexture(bar, Texture2D.whiteTexture);
                    // The aircraft request has no reliable percentage. Don't
                    // leave a completed island bar on screen while it runs.
                    if (boarding)
                    {
                        bar.width = width * .22f;
                        bar.x += (width - bar.width) * (.5f - .5f * Mathf.Cos(Time.unscaledTime * 3f));
                    }
                    else bar.width *= progress;
                    GUI.color = new Color(1f, .76f, .24f);
                    if (bar.width > 0f) GUI.DrawTexture(bar, Texture2D.whiteTexture);
                }
                GUI.color = originalColor;
            }
        }
    }

    // Single-scene loading destroys the launch camera before Android's async
    // aircraft request finishes. Keep the gameplay camera discoverable, but
    // submit no island geometry until the owner publishes the flight pose.
    internal sealed class AarisBoardingScreen : MonoBehaviour
    {
        private Camera view;
        private int mask;
        private Color background;
        private CameraClearFlags clear;
        private GUIStyle style;

        internal void Begin(Camera camera)
        {
            useGUILayout = false;
            view = camera;
            mask = view.cullingMask;
            clear = view.clearFlags;
            background = view.backgroundColor;
            view.cullingMask = 0;
            view.clearFlags = CameraClearFlags.SolidColor;
            view.backgroundColor = new Color(.055f, .075f, .095f);
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint || view == null) return;
            int depth = GUI.depth;
            Color color = GUI.color;
            GUI.depth = -32000;
            GUI.color = view.backgroundColor;
            GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = Color.white;
            AarisMatchLoading.DrawStatus(ref style, false, 0f, boarding: true);
            GUI.color = color;
            GUI.depth = depth;
        }

        private void OnDisable()
        {
            if (view == null) return;
            view.cullingMask = mask;
            view.clearFlags = clear;
            view.backgroundColor = background;
            view = null;
        }
    }
}
