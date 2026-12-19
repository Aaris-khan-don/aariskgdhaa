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

        private void Start()
        {
            lobby = new GameObject("Aaris Lobby").AddComponent<AarisLobby>();
            lobby.Open(GetComponent<Camera>(), StartMatch);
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
            if (worldLoad != null) yield break;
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
            if (DrawStatus(ref statusStyle, failed, progress)) StartMatch();
        }

        internal static bool DrawStatus(ref GUIStyle statusStyle, bool failed, float progress)
        {
            // Use only the built-in GUI resources. Keep loading UI rendering
            // independent of any world camera, texture or material.
            Rect safe = AarisLobby.SafeArea;
            float centerX = safe.center.x;
            float centerY = Screen.height - safe.center.y;
            float width = Mathf.Min(safe.width * .68f, safe.height * .84f);
            float textHeight = Mathf.Max(32f, safe.height * .075f);
            if (statusStyle == null)
                statusStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter };
            statusStyle.fontSize = Mathf.RoundToInt(textHeight * .55f);
            statusStyle.normal.textColor = Color.white;

            var text = new Rect(centerX - width * .5f, centerY - textHeight,
                width, textHeight);
            if (Event.current.type == EventType.Repaint)
            {
                Color originalColor = GUI.color;
                GUI.color = Color.white;
                GUI.Label(text, failed ? "Match could not load" : "Loading match", statusStyle);
                if (!failed)
                {
                    var bar = new Rect(text.x, centerY + textHeight * .15f,
                        width, Mathf.Max(4f, safe.height * .01f));
                    GUI.color = new Color(.18f, .23f, .29f);
                    GUI.DrawTexture(bar, Texture2D.whiteTexture);
                    bar.width *= progress;
                    GUI.color = new Color(.34f, .76f, .77f);
                    if (bar.width > 0f) GUI.DrawTexture(bar, Texture2D.whiteTexture);
                }
                GUI.color = originalColor;
            }
            return failed && GUI.Button(new Rect(centerX - width * .25f,
                centerY + textHeight * .25f, width * .5f, textHeight), "Retry");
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
            AarisMatchLoading.DrawStatus(ref style, false, 1f);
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
