#if UNITY_EDITOR
using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Dedicated batch Play Mode. Exercise the same three controls that ship,
    // then visit the actual island and return via the production result screen.
    public static class AarisLobbyQA
    {
        const string Key = "Aaris.LobbyQA";
        const string Pref = "aaris.hero.outfit.v1";
        static int lastFrame, step, afterFrame, loads;
        static long fullIndices;
        static bool failed;
        static string pending;
        static string Folder => Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_DIR");

        internal static void PressStartIfReady()
        {
            var start = GameObject.Find("Start match")?.GetComponent<Button>();
            if (start != null && start.isActiveAndEnabled && start.interactable)
                start.onClick.Invoke();
        }

        public static void Run()
        {
            Check(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode &&
                !EditorApplication.isCompiling, "Dedicated batch Editor required");
            Check(!string.IsNullOrEmpty(Folder) && Path.GetFullPath(Folder).StartsWith("/tmp/",
                StringComparison.Ordinal), "Choose a fresh output directory under /tmp");
            Directory.CreateDirectory(Folder);
            for (int i = 0; i < SceneManager.sceneCount; i++)
                Check(!SceneManager.GetSceneAt(i).isDirty, "Unsaved scene");
            AarisTacticalSystemsAcceptanceQA.ConfigureLandscapeGameView();
            EditorSceneManager.OpenScene(AarisMatchLoading.LaunchScenePath);
            SessionState.SetBool(Key + "saved", PlayerPrefs.HasKey(Pref));
            SessionState.SetInt(Key + "prior", PlayerPrefs.GetInt(Pref, 0));
            PlayerPrefs.SetInt(Pref, -273); // Damaged preferences fall back to Vanguard.
            SessionState.SetFloat(Key + "end", (float)EditorApplication.timeSinceStartup + 360f);
            SessionState.SetBool(Key, true);
            Attach();
            EditorApplication.isPlaying = true;
        }

        [InitializeOnLoadMethod]
        static void Attach()
        {
            if (!Application.isBatchMode || !SessionState.GetBool(Key, false)) return;
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
            Application.logMessageReceived -= Log;
            Application.logMessageReceived += Log;
            SceneManager.sceneLoaded -= Loaded;
            SceneManager.sceneLoaded += Loaded;
        }

        static void Loaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.path != AarisMatchLoading.WorldScenePath) return;
            loads++;
            // Opt in only on the software rasterizer. Keep the actual island,
            // match lifecycle and result UI running, and every lobby draw intact.
            if (Environment.GetEnvironmentVariable("AARIS_LOBBY_SKIP_ISLAND_DRAW") == "1")
            {
                Debug.Log("AARIS_LOBBY_QA_SKIP_ISLAND_DRAW");
                RenderPipelineManager.beginCameraRendering += SkipIslandDraw;
            }
        }

        static void SkipIslandDraw(ScriptableRenderContext context, Camera camera)
        {
            if (camera.gameObject.scene.path == AarisMatchLoading.WorldScenePath) camera.cullingMask = 0;
        }

        static void Log(string message, string trace, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) failed = true;
        }

        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        static void Finish(bool pass)
        {
            EditorApplication.update -= Tick;
            RenderPipelineManager.beginCameraRendering -= SkipIslandDraw;
            SessionState.SetBool(Key, false);
            if (SessionState.GetBool(Key + "saved", false))
                PlayerPrefs.SetInt(Pref, SessionState.GetInt(Key + "prior", 0));
            else PlayerPrefs.DeleteKey(Pref);
            PlayerPrefs.Save();
            Debug.Log(pass ? "AARIS_LOBBY_PASSED" : "AARIS_LOBBY_FAILED");
            EditorApplication.Exit(pass ? 0 : 1);
        }

        static void Tick()
        {
            try
            {
                Check(!failed && EditorApplication.timeSinceStartup < SessionState.GetFloat(Key + "end", 0),
                    "Editor error or timeout at step " + step);
                if (!EditorApplication.isPlaying || Time.frameCount <= afterFrame || Time.frameCount == lastFrame) return;
                lastFrame = Time.frameCount;
                if (pending != null)
                {
                    if (!File.Exists(pending) || new FileInfo(pending).Length < 1024) return;
                    CheckBackdrop(pending);
                    pending = null;
                }
                Advance();
            }
            catch (Exception error)
            {
                Debug.LogError("AARIS_LOBBY_ERROR " + error);
                Finish(false);
            }
        }

        static void CheckBackdrop(string path)
        {
            var frame = new Texture2D(2, 2, TextureFormat.RGB24, false);
            try
            {
                Check(frame.LoadImage(File.ReadAllBytes(path)), "Unreadable lobby capture");
                // Inspect an open section of the sky away from UI and the
                // character. A missing depth pass can leave a valid black PNG.
                int lit = 0;
                for (int y = 0; y < 9; y++)
                    for (int x = 0; x < 9; x++)
                    {
                        Color sky = frame.GetPixelBilinear(.26f + x * .015f, .44f + y * .025f);
                        if (sky.r > .35f && sky.g > .18f && sky.b < sky.r) lit++;
                    }
                Check(lit > 15, "Runway sunset missing");
            }
            finally { Object.Destroy(frame); }
        }

        static Button ButtonNamed(string name)
        {
            var b = GameObject.Find(name)?.GetComponent<Button>();
            Check(b && b.interactable && b.isActiveAndEnabled, "Missing button " + name);
            return b;
        }

        static void Click(Button b)
        {
            var pos = RectTransformUtility.WorldToScreenPoint(null, b.transform.position);
            var pointer = new PointerEventData(EventSystem.current) { position = pos };
            var hits = new System.Collections.Generic.List<RaycastResult>();
            EventSystem.current.RaycastAll(pointer, hits);
            Check(Screen.safeArea.Contains(pos) && hits.Count > 0 && hits[0].gameObject.GetComponentInParent<Button>() == b,
                "Button unreachable " + b.name);
            ExecuteEvents.Execute(b.gameObject, pointer, ExecuteEvents.pointerClickHandler);
        }

        static void Advance()
        {
            var path = SceneManager.GetActiveScene().path;
            if (step == 6)
            {
                if (path != AarisMatchLoading.WorldScenePath) return;
                var motor = Object.FindFirstObjectByType<AarisThirdPersonPlayer>();
                if (motor == null) return;
                var coat = motor.GetComponentInChildren<AarisVanguardCoat>(true);
                var end = motor.GetComponent<AarisOfflineMatchEnd>();
                if (coat == null || end == null) return;
                Check(loads == 1 && GameObject.Find("Aaris Lobby") == null, "Duplicate world or retained preview");
                Check(coat.GetComponent<SkinnedMeshRenderer>().sharedMesh.GetIndexCount(0) < fullIndices,
                    "Selected jacket missing on player");
                Debug.Log("AARIS_LOBBY_WORLD_SELECTED");
                end.WinMatch();
                afterFrame = Time.frameCount + 4;
                step++;
                return;
            }
            if (step == 7)
            {
                Debug.Log("AARIS_LOBBY_RETURN");
                Click(ButtonNamed("Play Again"));
                step++;
                return;
            }
            if (step == 8 && path != AarisMatchLoading.LaunchScenePath) return;
            Check(path == AarisMatchLoading.LaunchScenePath, "Unrequested world launch");
            if (step == 5)
            {
                var button = ButtonNamed("Start match");
                Click(button);
                button.onClick.Invoke(); // Second callback in the same frame.
                Check(!button.interactable, "Start accepted twice");
                step++;
                return;
            }
            if (ShaderUtil.anythingCompiling || GameObject.Find("Hangar") == null) return;
            var preview = Object.FindFirstObjectByType<AarisCharacterVisual>();
            if (preview == null || !preview.HasWorkingHumanoid || !ButtonNamedReady()) return;
            Check(!Object.FindFirstObjectByType<AarisThirdPersonPlayer>() &&
                !Object.FindFirstObjectByType<AarisOfflineBRDirector>() && Terrain.activeTerrains.Length == 0,
                "Gameplay running in lobby");
            Check(Object.FindObjectsByType<Button>(FindObjectsSortMode.None).Length == 3, "Expected three controls");
            var skin = preview.GetComponentInChildren<AarisVanguardCoat>(true).GetComponent<SkinnedMeshRenderer>();
            long indices = skin.sharedMesh.GetIndexCount(0);
            if (step == 8)
            {
                Check(Time.timeScale > 0f && !AudioListener.pause && loads == 1 && indices < fullIndices &&
                    PlayerPrefs.GetInt(Pref) == 1, "Round trip lost outfit or pause state");
                Finish(true);
                return;
            }
            if (step == 0 && fullIndices == 0)
            {
                fullIndices = indices;
                afterFrame = Time.frameCount + 5;
                return;
            }
            if (step < 4)
            {
                Check(skin.enabled == (step != 2) && (step == 2 || (indices < fullIndices) == (step == 1)),
                    "Incorrect clothing silhouette");
                if (step > 0) Check(PlayerPrefs.GetInt(Pref) == step, "Outfit selection failed");
                pending = Path.Combine(Folder, "look-" + step + ".png");
                Check(!File.Exists(pending), "Use a new output path");
                Debug.Log($"AARIS_LOBBY_CAPTURE {step} {Screen.width}x{Screen.height} indices={indices}");
                ScreenCapture.CaptureScreenshot(pending);
                afterFrame = Time.frameCount + 3;
                step++;
                return;
            }
            var turn = GameObject.Find("Rotate character");
            var drag = new PointerEventData(EventSystem.current) { pointerId = 9, delta = new Vector2(140f, 0f) };
            var initial = preview.transform.rotation;
            ExecuteEvents.Execute(turn, drag, ExecuteEvents.beginDragHandler);
            ExecuteEvents.Execute(turn, drag, ExecuteEvents.dragHandler);
            ExecuteEvents.Execute(turn, drag, ExecuteEvents.endDragHandler);
            Check(Quaternion.Angle(initial, preview.transform.rotation) > 20f, "Drag failed to rotate the hero");
            Click(ButtonNamed("Next outfit"));
            Check(PlayerPrefs.GetInt(Pref) == 0, "Next did not wrap");
            Click(ButtonNamed("Previous outfit"));
            Check(PlayerPrefs.GetInt(Pref) == 3, "Previous did not wrap");
            Click(ButtonNamed("Next outfit"));
            Click(ButtonNamed("Next outfit"));
            step++;
        }

        static bool ButtonNamedReady()
        {
            var next = GameObject.Find("Next outfit")?.GetComponent<Button>();
            if (next == null || !next.interactable) return false;
            if (step > 0 && step < 4 && PlayerPrefs.GetInt(Pref, -1) != step)
            {
                Click(next);
                afterFrame = Time.frameCount + 3;
                return false;
            }
            return true;
        }
    }
}
#endif
