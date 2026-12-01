using System;
using System.Collections;
using System.Globalization;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview
{
    // First scene in the player. It has no island, terrain, gameplay or
    // imported art dependencies, so a loading frame can present before IO.
    [DisallowMultipleComponent]
    public sealed class AarisMatchLoading : MonoBehaviour
    {
        public const string LaunchScenePath = "Assets/AarisWorld/Scenes/AarisMatchLoading.unity";
        public const string WorldScenePath = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";

        private static double worldLoadStartedAt = -1d;
        private AsyncOperation worldLoad;
        private bool failed;
        private GUIStyle statusStyle;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() { worldLoadStartedAt = -1d; }

        private void Awake()
        {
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

        private void Start() { StartCoroutine(LoadWorld()); }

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
            catch (ArgumentException error)
            {
                Debug.LogWarning("AARIS_BOOT_WORLD_LOAD_ERROR " + error.GetType().Name);
            }

            // Keep Unity's async queue running. The world owns gameplay
            // only after Unity has activated it as the single active scene.
            if (worldLoad != null) yield break;
            worldLoadStartedAt = -1d;
            failed = true;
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
            // Use only the built-in GUI resources. Keep loading UI rendering
            // independent of any world camera, texture or material.
            Rect safe = Screen.safeArea;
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
                    float progress = worldLoad == null ? 0f : Mathf.Clamp01(worldLoad.progress / .9f);
                    bar.width *= progress;
                    GUI.color = new Color(.34f, .76f, .77f);
                    if (bar.width > 0f) GUI.DrawTexture(bar, Texture2D.whiteTexture);
                }
                GUI.color = originalColor;
            }
            if (failed && GUI.Button(new Rect(centerX - width * .25f,
                centerY + textHeight * .25f, width * .5f, textHeight), "Retry"))
                StartCoroutine(LoadWorld());
        }
    }
}
