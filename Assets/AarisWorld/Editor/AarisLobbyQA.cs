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
    // Dedicated batch Play Mode. Exercise the lobby controls,
    // then visit the actual island and return via the result or map controls.
    public static class AarisLobbyQA
    {
        const string Key = "Aaris.LobbyQA";
        const string Pref = "aaris.hero.outfit.v1";
        const string LoadPref = "aaris.graphics.lowLoad.v1";
        static int lastFrame, step, afterFrame, loads;
        static long fullIndices;
        static int selectedLook;
        static bool failed;
        static string pending;
        static float ejectedAt;
        static bool ExitViaMap => Environment.GetEnvironmentVariable("AARIS_LOBBY_EXIT_VIA_MAP") == "1";
        static bool ExitInFlight => Environment.GetEnvironmentVariable("AARIS_LOBBY_EXIT_IN_FLIGHT") == "1";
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
            foreach (var view in Resources.FindObjectsOfTypeAll<SceneView>())
                if (view != null) view.Close();
            AarisTacticalSystemsAcceptanceQA.ConfigureLandscapeGameView();
            EditorSceneManager.OpenScene(AarisMatchLoading.LaunchScenePath);
            SessionState.SetBool(Key + "saved", PlayerPrefs.HasKey(Pref));
            SessionState.SetInt(Key + "prior", PlayerPrefs.GetInt(Pref, 0));
            SessionState.SetBool(Key + "loadSaved", PlayerPrefs.HasKey(LoadPref));
            SessionState.SetInt(Key + "loadPrior", PlayerPrefs.GetInt(LoadPref, 0));
            PlayerPrefs.DeleteKey(LoadPref);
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
            if (SessionState.GetBool(Key + "loadSaved", false))
                PlayerPrefs.SetInt(LoadPref, SessionState.GetInt(Key + "loadPrior", 0));
            else PlayerPrefs.DeleteKey(LoadPref);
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
                    if (step <= 4) CheckBackdrop(pending);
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
            Canvas.ForceUpdateCanvases();
            var pos = RectTransformUtility.WorldToScreenPoint(null, b.transform.position);
            var pointer = new PointerEventData(EventSystem.current) { position = pos };
            var hits = new System.Collections.Generic.List<RaycastResult>();
            EventSystem.current.RaycastAll(pointer, hits);
            Check(Screen.safeArea.Contains(pos) && hits.Count > 0 && hits[0].gameObject.GetComponentInParent<Button>() == b,
                $"Button unreachable {b.name} at {pos}, first hit {(hits.Count > 0 ? hits[0].gameObject.name : "none")}");
            ExecuteEvents.Execute(b.gameObject, pointer, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(b.gameObject, pointer, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(b.gameObject, pointer, ExecuteEvents.pointerClickHandler);
        }

        static void CheckInterruptedDrag(GameObject turn, Transform actor)
        {
            var first = new PointerEventData(EventSystem.current) { pointerId = 11, delta = Vector2.right * 90f };
            var second = new PointerEventData(EventSystem.current) { pointerId = 12, delta = Vector2.left * 90f };
            var before = actor.rotation;
            ExecuteEvents.Execute(turn, first, ExecuteEvents.beginDragHandler);
            ExecuteEvents.Execute(turn, second, ExecuteEvents.beginDragHandler);
            ExecuteEvents.Execute(turn, second, ExecuteEvents.dragHandler);
            Check(Quaternion.Angle(before, actor.rotation) < .01f, "Second finger stole the active rotation");
            ExecuteEvents.Execute(turn, first, ExecuteEvents.endDragHandler);
            ExecuteEvents.Execute(turn, second, ExecuteEvents.dragHandler);
            bool transferred = Quaternion.Angle(before, actor.rotation) > 10f;
            ExecuteEvents.Execute(turn, second, ExecuteEvents.endDragHandler);

            ExecuteEvents.Execute(turn, first, ExecuteEvents.beginDragHandler);
            turn.SendMessage("OnApplicationPause", true, SendMessageOptions.DontRequireReceiver);
            turn.SendMessage("OnApplicationPause", false, SendMessageOptions.DontRequireReceiver);
            before = actor.rotation;
            ExecuteEvents.Execute(turn, first, ExecuteEvents.dragHandler);
            bool ignoredStale = Quaternion.Angle(before, actor.rotation) < .01f;
            before = actor.rotation;
            ExecuteEvents.Execute(turn, second, ExecuteEvents.beginDragHandler);
            ExecuteEvents.Execute(turn, second, ExecuteEvents.dragHandler);
            bool recovered = Quaternion.Angle(before, actor.rotation) > 10f;
            ExecuteEvents.Execute(turn, second, ExecuteEvents.endDragHandler);
            Debug.Log($"AARIS_LOBBY_DRAG transfer={transferred} ignoredStale={ignoredStale} recovered={recovered}");
            Check(transferred && ignoredStale && recovered, "Interrupted lobby rotation did not recover");
            before = actor.rotation;
            ExecuteEvents.Execute(turn, first, ExecuteEvents.beginDragHandler);
            turn.SendMessage("OnApplicationFocus", false);
            turn.SendMessage("OnApplicationFocus", true);
            ExecuteEvents.Execute(turn, first, ExecuteEvents.dragHandler);
            Check(Quaternion.Angle(before, actor.rotation) < .01f, "Lost focus retained a drag");
            ExecuteEvents.Execute(turn, second, ExecuteEvents.beginDragHandler);
            ExecuteEvents.Execute(turn, second, ExecuteEvents.cancelHandler);
            ExecuteEvents.Execute(turn, second, ExecuteEvents.dragHandler);
            Check(Quaternion.Angle(before, actor.rotation) < .01f, "Cancelled drag rotated the hero");
        }

        static void CheckScore(string name, string maximum)
        {
            var counter = GameObject.Find(name).GetComponent<Text>();
            string live = counter.text;
            // Exercise the actual font, Canvas scale and mesh even on a run
            // where the player hasn't made any eliminations.
            counter.text = maximum;
            Canvas.ForceUpdateCanvases();
            var glyphs = counter.cachedTextGenerator;
            Debug.Log($"AARIS_LOBBY_SCORE {name} live={live} maximum={maximum} vertices={glyphs.vertexCount} " +
                $"lines={glyphs.lineCount} preferred={counter.preferredWidth} width={counter.rectTransform.rect.width}");
            Check(glyphs.lineCount == 1 && counter.preferredWidth <= counter.rectTransform.rect.width &&
                glyphs.vertexCount >= 4 * maximum.Length, "Clipped score " + name);
            counter.text = live;
        }

        static void ExitLiveMatch()
        {
            var drop = Object.FindFirstObjectByType<AarisOfflineDrop>();
            if (step == 9)
            {
                if (Time.time - ejectedAt < .45f) return;
                Check(drop.IsFreefall, "A single tap also opened the canopy");
                Click(ButtonNamed("Open parachute"));
                Check(drop.IsUnderCanopy, "Parachute touch did not deploy");
                if (ExitInFlight)
                {
                    drop.GetComponent<AarisTacticalAwareness>().SendMessage("HandleBack");
                    afterFrame = Time.frameCount + 6;
                    step = 15;
                    return;
                }
                // As in the tactical suite, use a temporary landing surface.
                // No scene data is saved by this batch Editor.
                var floor = new GameObject("QA landing support", typeof(BoxCollider));
                floor.transform.position = drop.transform.position + Vector3.down * 9f;
                floor.GetComponent<BoxCollider>().size = new Vector3(80f, .5f, 80f);
                Physics.SyncTransforms();
                step++;
                return;
            }
            if (step == 10)
            {
                if (!drop.HasLanded || !AarisTacticalAwareness.IsVisible) return;
                Click(ButtonNamed("Open map"));
                pending = Path.Combine(Folder, "map.png");
                Check(!File.Exists(pending), "Use a new output path");
                ScreenCapture.CaptureScreenshot(pending);
                step++;
                afterFrame = Time.frameCount + 3;
                return;
            }
            if (step == 11)
            {
                Click(ButtonNamed("Leave match"));
                pending = Path.Combine(Folder, "leave.png");
                Check(!File.Exists(pending), "Use a new output path");
                ScreenCapture.CaptureScreenshot(pending);
                afterFrame = Time.frameCount + 3;
                step++;
                return;
            }
            if (step == 12)
            {
                CheckScore("ALIVE count", "101");
                CheckScore("KILLS count", "100");
                Click(ButtonNamed("Stay"));
                step++;
                return;
            }
            // A newly enabled canvas needs a render before the next raycast.
            if (step == 13) { Click(ButtonNamed("Open map")); step++; return; }
            if (step == 14) { Click(ButtonNamed("Leave match")); step++; return; }
            if (ExitInFlight)
                Check(drop.IsUnderCanopy && GameObject.Find("Drop Canvas") == null,
                    "Flight controls still own the leave prompt");
            Click(ButtonNamed("Confirm leave"));
            Check(GameObject.Find("Returning to lobby") != null, "Departure was not accepted");
            Debug.Log(ExitInFlight ? "AARIS_LOBBY_AIR_RETURN" : "AARIS_LOBBY_MAP_RETURN");
            step = 8;
        }

        static void Advance()
        {
            var path = SceneManager.GetActiveScene().path;
            if (step >= 9) { ExitLiveMatch(); return; }
            if (step == 6)
            {
                if (path != AarisMatchLoading.WorldScenePath) return;
                var motor = Object.FindFirstObjectByType<AarisThirdPersonPlayer>();
                if (motor == null) return;
                var coat = motor.GetComponentInChildren<AarisVanguardCoat>(true);
                var end = motor.GetComponent<AarisOfflineMatchEnd>();
                if (coat == null || end == null) return;
                Check(loads == 1 && GameObject.Find("Aaris Lobby") == null, "Duplicate world or retained preview");
                var equipped = typeof(AarisVanguardCoat).GetProperty("Equipped",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Check(equipped != null && Convert.ToInt32(equipped.GetValue(coat)) == selectedLook,
                    "World player has a different outfit from the lobby");
                Check((coat.GetComponent<SkinnedMeshRenderer>().sharedMesh.GetIndexCount(0) < fullIndices) ==
                    (selectedLook == 1), "Incorrect player jacket cut");
                if (ExitViaMap || ExitInFlight)
                {
                    if (GameObject.Find("Eject") == null) return;
                    Click(ButtonNamed("Eject"));
                    Check(motor.GetComponent<AarisOfflineDrop>().IsFreefall, "Eject touch did not enter freefall");
                    Check(coat.GetComponent<SkinnedMeshRenderer>().enabled == (selectedLook != 2),
                        "Eject restored the wrong garment");
                    ejectedAt = Time.time;
                    step = 9;
                    return;
                }
                Debug.Log("AARIS_LOBBY_WORLD_SELECTED");
                end.WinMatch();
                var result = ButtonNamed("Play Again");
                Check(!result.IsInteractable(), "Invisible result accepted a combat tap");
                result.onClick.Invoke();
                Check(result.interactable, "A queued callback started an early restart");
                Check(!motor.GetComponent<AarisOfflineDrop>().isActiveAndEnabled &&
                    GameObject.Find("Drop Canvas") == null, "Flight HUD retained input on the result");
                afterFrame = Time.frameCount + 4;
                step++;
                return;
            }
            if (step == 7)
            {
                var result = ButtonNamed("Play Again");
                var card = result.GetComponentInParent<AarisMatchResultPolish>();
                if (card == null || !card.PresentationComplete) return;
                Check(result.IsInteractable(), "Completed result cannot return to the lobby");
                Debug.Log("AARIS_LOBBY_RETURN");
                Click(result);
                result.onClick.Invoke();
                Check(!result.interactable, "Return started more than once");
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
            Check(Object.FindObjectsByType<Button>(FindObjectsSortMode.None).Length == 4, "Expected four controls");
            var load = ButtonNamed("Low load");
            var label = Array.Find(load.GetComponentsInChildren<Text>(), t => t.text == "ON" || t.text == "OFF");
            Check(label != null && label.text == (step <= 1 ? "OFF" : "ON"), "Incorrect low load label");
            if (step == 1)
            {
                Click(load);
                Check(label.text == "ON" && PlayerPrefs.GetInt(LoadPref) == 1, "Low load was not selected");
                Click(load);
                Check(label.text == "OFF" && PlayerPrefs.GetInt(LoadPref) == 0, "Low load did not turn off");
                Click(load);
                Canvas.ForceUpdateCanvases();
                foreach (var text in load.GetComponentsInChildren<Text>())
                    Check(text.cachedTextGenerator.lineCount == 1 && text.preferredWidth <= text.rectTransform.rect.width,
                        "Clipped low load text " + text.text);
            }
            var skin = preview.GetComponentInChildren<AarisVanguardCoat>(true).GetComponent<SkinnedMeshRenderer>();
            long indices = skin.sharedMesh.GetIndexCount(0);
            if (step == 8)
            {
                Check(PlayerPrefs.GetInt(LoadPref, 0) == 1, "Round trip lost low load preference");
                Check(Time.timeScale > 0f && !AudioListener.pause && loads == 1 &&
                    (indices < fullIndices) == (selectedLook == 1) && skin.enabled == (selectedLook != 2) &&
                    PlayerPrefs.GetInt(Pref) == selectedLook, "Round trip lost outfit or pause state");
                Debug.Log("AARIS_LOBBY_ROUND_TRIP look=" + selectedLook);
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
            CheckInterruptedDrag(turn, preview.transform);
            Click(ButtonNamed("Next outfit"));
            Check(PlayerPrefs.GetInt(Pref) == 0, "Next did not wrap");
            Click(ButtonNamed("Previous outfit"));
            Check(PlayerPrefs.GetInt(Pref) == 3, "Previous did not wrap");
            selectedLook = int.Parse(Environment.GetEnvironmentVariable("AARIS_LOBBY_LOOK") ?? "1");
            Check(selectedLook >= 0 && selectedLook < 4, "Look must be 0 to 3");
            Click(ButtonNamed("Next outfit"));
            for (int i = 0; i < selectedLook; i++) Click(ButtonNamed("Next outfit"));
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
