using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Art = Aaris.MapReview.AarisLobbyGraphic.Art;

namespace Aaris.MapReview
{
    // Entirely scene-local. No gameplay prefab, second camera, audio listener
    // or persistent preview object survives the handoff to AarisMatchLoading.
    [DefaultExecutionOrder(240)]
    internal sealed class AarisLobby : MonoBehaviour
    {
        private static readonly Vector2 Centre = new Vector2(.5f, .5f);
        private static readonly Color Amber = new Color32(255, 206, 88, 255);
        private Camera view;
        private AudioSource lobbyMusic;
        private AudioListener ownedListener;
        private Coroutine lobbyMusicLoad;
        private bool lobbyOpened, applicationPaused;
        private AarisCharacterVisual hero;
        private RectTransform controls;
        private Button previous, next;
        private Text nameLabel, counter;
#if UNITY_ANDROID || UNITY_EDITOR
        private Text loadState;
#endif
        private AarisOutfit selection;
        private Transform hangar;
        private Canvas canvas;
        private static readonly int Boots = Shader.PropertyToID("_Boots");
        private Vector4 lastBoots;
        private Mesh backdrop;
        private Material finish;
        private Rect lastArea;
        private int width, height;
        private bool changed, waitingForRig;
        internal Button StartButton { get; private set; }

        internal static Rect SafeArea
        {
            get
            {
                Rect safe = AarisMobileHudStyle.SafeArea;
                return safe.width > 0 && safe.height > 0 ? safe :
                    new Rect(0f, 0f, Mathf.Max(1, Screen.width), Mathf.Max(1, Screen.height));
            }
        }

        internal void Open(Camera camera, UnityAction start)
        {
            view = camera;
            view.orthographic = false;
            view.nearClipPlane = .05f;
            view.farClipPlane = 10f;
            view.cullingMask = 1; // The launch scene contains only the default-layer stage.
            RenderSettings.fog = false;
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(.47f, .56f, .68f);
            var key = new GameObject("Runway key light").AddComponent<Light>();
            key.transform.SetParent(transform, false);
            key.transform.rotation = Quaternion.Euler(27f, 42f, 0f);
            key.type = LightType.Directional;
            key.shadows = LightShadows.None;
            key.color = new Color(1f, .87f, .74f);
            key.intensity = 1.48f;

            selection = AarisOutfits.Current;
            var actor = new GameObject("Outfit preview");
            actor.transform.SetParent(transform, false);
            actor.transform.rotation = Quaternion.Euler(0f, 162f, 0f);
            hero = AarisCharacterVisual.CreateLobbyPreview(actor);
            AarisBattleHUD.CreateEventSystemIfMissing(transform);
            BuildControls(start);
            Layout();
            StartCoroutine(LoadBackdrop());
            lobbyOpened = true;
            ResumeLobbyMusic();
        }

        private IEnumerator LoadLobbyMusic()
        {
            ResourceRequest request = Resources.LoadAsync<AudioClip>("SFX/lobby_ambience_loop");
            yield return request;
            lobbyMusicLoad = null;
            var clip = request.asset as AudioClip;
            if (clip == null || !isActiveAndEnabled) yield break;
            InstallLobbyMusic(clip);
        }

        private void InstallLobbyMusic(AudioClip clip)
        {
            if (lobbyMusic == null)
            {
                lobbyMusic = gameObject.AddComponent<AudioSource>();
                lobbyMusic.playOnAwake = false;
                lobbyMusic.spatialBlend = 0f;
                lobbyMusic.loop = true;
                lobbyMusic.volume = .36f;
            }
            lobbyMusic.clip = clip;
            ResumeLobbyMusic();
        }

        private void ResumeLobbyMusic()
        {
            if (!lobbyOpened || !isActiveAndEnabled || applicationPaused) return;
            if (lobbyMusic == null)
            {
                if (lobbyMusicLoad == null) lobbyMusicLoad = StartCoroutine(LoadLobbyMusic());
                return;
            }

            // FindFirstObjectByType also finds disabled listeners. Only a
            // live listener can hear the lobby, and the one we own must
            // never coexist with another active listener after resume.
            bool externalListener = false;
            foreach (var listener in FindObjectsByType<AudioListener>(FindObjectsSortMode.None))
                if (listener != ownedListener && listener.isActiveAndEnabled)
                { externalListener = true; break; }
            if (ownedListener != null) ownedListener.enabled = !externalListener;
            else if (!externalListener) ownedListener = gameObject.AddComponent<AudioListener>();
            if (!lobbyMusic.isPlaying && lobbyMusic.clip != null) lobbyMusic.Play();
        }

        private void OnEnable() => ResumeLobbyMusic();

        private void OnDisable()
        {
            if (lobbyMusicLoad != null)
            {
                StopCoroutine(lobbyMusicLoad);
                lobbyMusicLoad = null;
            }
            if (lobbyMusic != null) lobbyMusic.Stop();
            if (ownedListener != null) ownedListener.enabled = false;
        }

        private void OnApplicationFocus(bool focused)
        {
            if (focused) ResumeLobbyMusic();
        }

        private IEnumerator LoadBackdrop()
        {
            ResourceRequest request = Resources.LoadAsync<Texture2D>("AarisRunway");
            yield return request;
            var texture = request.asset as Texture2D;
            Shader shader = Resources.Load<Shader>("AarisRunwayBackdrop");
            if (texture == null || shader == null || !shader.isSupported) yield break;

            finish = new Material(shader) { mainTexture = texture };
            backdrop = new Mesh { name = "Runway backdrop" };
            backdrop.vertices = new Vector3[] { new(-.5f, -.5f), new(-.5f, .5f), new(.5f, .5f), new(.5f, -.5f) };
            backdrop.uv = new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right };
            backdrop.triangles = new[] { 0, 1, 2, 2, 3, 0 };
            backdrop.UploadMeshData(true);
            var plate = new GameObject("Hangar", typeof(MeshFilter), typeof(MeshRenderer));
            plate.transform.SetParent(transform, false);
            plate.transform.localPosition = Vector3.forward * 8f;
            plate.GetComponent<MeshFilter>().sharedMesh = backdrop;
            var surface = plate.GetComponent<MeshRenderer>();
            surface.sharedMaterial = finish;
            surface.shadowCastingMode = ShadowCastingMode.Off;
            surface.receiveShadows = false;
            surface.lightProbeUsage = LightProbeUsage.Off;
            surface.reflectionProbeUsage = ReflectionProbeUsage.Off;
            hangar = plate.transform;
            Layout();
        }

        private void Layout()
        {
            lastArea = SafeArea;
            width = Mathf.Max(1, Screen.width);
            height = Mathf.Max(1, Screen.height);
            float scale = Mathf.Min(lastArea.height / 600f, lastArea.width / 900f);
            controls.sizeDelta = lastArea.size / scale;
            canvas.scaleFactor = scale;
            controls.anchoredPosition = (lastArea.center - new Vector2(width, height) * .5f) / scale;

            // Pixel-space centre and boot line stay inside asymmetric cutouts.
            float aspect = width / (float)height;
            const float distance = 4f;
            float pixelsPerMetre = 261f * scale;
            float feet = lastArea.yMin + lastArea.height * .132f;
            view.fieldOfView = 2f * Mathf.Atan(height * .5f / (distance * pixelsPerMetre)) * Mathf.Rad2Deg;
            hero.transform.localPosition = new Vector3((lastArea.center.x - width * .5f) / pixelsPerMetre,
                (feet - height * .5f) / pixelsPerMetre, distance);
            if (hangar == null) return;
            float panelScale = hangar.localPosition.z / (distance * pixelsPerMetre);
            hangar.localScale = new Vector3(width * panelScale, height * panelScale, 1f);
            float artAspect = finish.mainTexture.width / (float)finish.mainTexture.height;
            var crop = new Vector2(Mathf.Min(1f, aspect / artAspect), Mathf.Min(1f, artAspect / aspect));
            finish.mainTextureScale = crop;
            finish.mainTextureOffset = (Vector2.one - crop) * .5f;
            finish.SetVector("_Foot", new Vector4(lastArea.center.x / width, feet / height, aspect,
                height / (600f * scale)));
        }

        private void LateUpdate()
        {
            if (finish == null || !hero.TryGetLobbyFootprints(out Vector3 left, out Vector3 right)) return;
            Vector3 a = view.WorldToViewportPoint(left);
            Vector3 b = view.WorldToViewportPoint(right);
            var boots = new Vector4(a.x, a.y, b.x, b.y);
            if ((lastBoots - boots).sqrMagnitude < .000001f) return;
            finish.SetVector(Boots, boots);
            lastBoots = boots;
        }

        private void BuildControls(UnityAction start)
        {
            var overlay = new GameObject("Lobby Canvas", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
            overlay.transform.SetParent(transform, false);
            canvas = overlay.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            controls = AarisMobileHudStyle.Place(overlay.transform, "Safe Area", Centre, Vector2.zero, Vector2.zero);
            var turn = AarisMobileHudStyle.Graphic(controls, "Rotate character", Centre, Vector2.zero,
                new Vector2(290, 570), null, Color.clear);
            turn.raycastTarget = true;
            turn.gameObject.AddComponent<AarisLobbyTurntable>().Actor = hero.transform;

            var brand = AarisMobileHudStyle.Place(controls, "Aaris", Vector2.up, new Vector2(148, -65), new Vector2(240, 78));
            Graphic(brand, "Delta", Art.Insignia, Centre, new Vector2(-80, 4), new Vector2(80, 56));
            var title = Label(brand, "AARIS", 46, new Vector2(44, 12), 162, 56, Color.white);
            title.fontStyle = FontStyle.BoldAndItalic;
            Label(brand, "B A T T L E   R O Y A L E", 12, new Vector2(44, -19), 175, 22, Amber);

            var wardrobe = Graphic(controls, "Outfit", Art.Wardrobe, Vector2.zero,
                new Vector2(197, 74), new Vector2(188, 80));
            counter = Label(wardrobe.transform, "", 14, new Vector2(0, 15), 184, 24, Amber);
            nameLabel = Label(wardrobe.transform, "", 23, new Vector2(0, -10), 184, 36, Color.white);
            previous = Control("Previous outfit", Art.Previous, Vector2.zero, new Vector2(65, 74),
                new Vector2(70, 80), () => Change(-1));
            next = Control("Next outfit", Art.Next, Vector2.zero, new Vector2(329, 74),
                new Vector2(70, 80), () => Change(1));
            waitingForRig = true;
            previous.interactable = next.interactable = false;
            nameLabel.text = "FITTING";
            counter.text = "O U T F I T";

#if UNITY_ANDROID || UNITY_EDITOR
            var load = Control("Low load", Art.Wardrobe, Vector2.right, new Vector2(-164, 169),
                new Vector2(266, 66), ToggleLowLoad);
            Label(load.transform, "LOW LOAD", 21, new Vector2(-44, 10), 154, 28, Color.white);
            loadState = Label(load.transform, "", 21, new Vector2(80, 10), 76, 28, Amber);
            Label(load.transform, "For screen recording", 16, new Vector2(0, -14), 242, 24, Color.white);
            RefreshLoadState();
#endif
            StartButton = Control("Start match", Art.Start, Vector2.right, new Vector2(-164, 77),
                new Vector2(266, 86), start);
            var caption = Label(StartButton.transform, "START", 46, new Vector2(-22, 1), 185, 72,
                new Color32(18, 25, 31, 255));
            caption.fontStyle = FontStyle.BoldAndItalic;
            AarisHudGlyphs.ApplyCanvasShader(overlay.transform);
        }

#if UNITY_ANDROID || UNITY_EDITOR
        private void ToggleLowLoad()
        {
            if (!isActiveAndEnabled) return;
            AarisMobileRuntime.LowLoadSelected = !AarisMobileRuntime.LowLoadSelected;
            changed = true;
            RefreshLoadState();
        }

        private void RefreshLoadState()
        {
            bool on = AarisMobileRuntime.LowLoadSelected;
            loadState.text = on ? "ON" : "OFF";
            loadState.color = on ? Amber : new Color32(188, 203, 214, 255);
        }
#endif

        private static Text Label(Transform parent, string text, int size, Vector2 at, float w, float h, Color colour)
        {
            var label = AarisMobileHudStyle.Number(parent, "Caption", at, new Vector2(w, h), size);
            label.color = colour;
            label.text = text;
            return label;
        }

        private static AarisLobbyGraphic Graphic(Transform parent, string name, Art art, Vector2 anchor,
            Vector2 offset, Vector2 size)
        {
            var graphic = AarisMobileHudStyle.Place(parent, name, anchor, offset, size)
                .gameObject.AddComponent<AarisLobbyGraphic>();
            graphic.Shape = art;
            graphic.raycastTarget = false;
            return graphic;
        }

        private Button Control(string name, Art art, Vector2 anchor, Vector2 at, Vector2 size, UnityAction click)
        {
            var graphic = Graphic(controls, name, art, anchor, at, size);
            graphic.raycastTarget = true;
            var button = graphic.gameObject.AddComponent<Button>();
            button.targetGraphic = graphic;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            var colours = button.colors;
            colours.pressedColor = new Color(.68f, .75f, .86f);
            colours.fadeDuration = .065f;
            button.colors = colours;
            button.onClick.AddListener(click);
            return button;
        }

        private void Change(int direction)
        {
            if (!isActiveAndEnabled || hero.Wardrobe == null) return;
            selection = AarisOutfits.Step(selection, direction);
            hero.Wardrobe.Preview(selection);
            AarisOutfits.Select(selection);
            changed = true;
            RefreshLabels();
        }

        private void RefreshLabels()
        {
            counter.text = $"OUTFIT    {1 + (int)selection:00} / {AarisOutfits.Count:00}";
            nameLabel.text = AarisOutfits.Name(selection);
        }

        private void Update()
        {
            if (width != Screen.width || height != Screen.height || lastArea != SafeArea) Layout();
            if (waitingForRig && (hero.HasWorkingHumanoid || !hero.enabled))
            {
                waitingForRig = false;
                if (hero.Wardrobe != null)
                {
                    previous.interactable = next.interactable = true;
                    RefreshLabels();
                }
                else
                {
                    counter.text = "OUTFIT";
                    nameLabel.text = hero.HasWorkingHumanoid ? "DEFAULT" : "UNAVAILABLE";
                }
            }
            if (Input.GetKeyDown(KeyCode.LeftArrow)) Change(-1);
            if (Input.GetKeyDown(KeyCode.RightArrow)) Change(1);
            if (Input.GetKeyDown(KeyCode.Return)) StartButton.onClick.Invoke();
        }

        private void SaveSelection()
        {
            if (!changed) return;
            PlayerPrefs.Save();
            changed = false;
        }

        private void OnApplicationPause(bool paused)
        {
            applicationPaused = paused;
            if (paused)
            {
                SaveSelection();
                if (lobbyMusic != null) lobbyMusic.Pause();
            }
            else
            {
                if (lobbyMusic != null && isActiveAndEnabled) lobbyMusic.UnPause();
                ResumeLobbyMusic();
            }
        }

        internal void Close()
        {
            StartButton.interactable = false;
            view.cullingMask = 0;
            gameObject.SetActive(false);
            SaveSelection();
            Destroy(gameObject);
        }

        private void OnDestroy()
        {
            if (finish != null) Destroy(finish);
            if (backdrop != null) Destroy(backdrop);
        }
    }

    internal sealed class AarisLobbyTurntable : MonoBehaviour, IDragHandler, IBeginDragHandler,
        IEndDragHandler, ICancelHandler
    {
        internal Transform Actor;
        // Only contacts whose drag actually began on the preview can own it.
        // A second thumb may already be moving when the first one lifts.
        private readonly List<int> drags = new List<int>(2);

        public void OnBeginDrag(PointerEventData e)
        {
            if (e.button == PointerEventData.InputButton.Left && !drags.Contains(e.pointerId))
                drags.Add(e.pointerId);
        }

        public void OnDrag(PointerEventData e)
        {
            if (Actor == null || drags.Count == 0 || drags[0] != e.pointerId) return;
            Actor.Rotate(Vector3.up, -e.delta.x * 310f / AarisLobby.SafeArea.height, Space.World);
        }

        public void OnEndDrag(PointerEventData e) => drags.Remove(e.pointerId);
        public void OnCancel(BaseEventData e) => drags.Clear();
        private void OnApplicationFocus(bool focused) { if (!focused) drags.Clear(); }
        private void OnApplicationPause(bool paused) { if (paused) drags.Clear(); }
        private void OnDisable() => drags.Clear();

        private void LateUpdate()
        {
            if (drags.Count == 0) return;
            var system = EventSystem.current;
            if (system == null || system.currentInputModule == null)
            {
                drags.Clear();
                return;
            }
            // A system gesture can swallow EndDrag. Only the classic module
            // uses the same touch IDs as Input.GetTouch.
            if (!(system.currentInputModule is StandaloneInputModule)) return;
            for (int i = drags.Count - 1; i >= 0; i--)
                if (!StillDragging(drags[i])) drags.RemoveAt(i);
        }

        private static bool StillDragging(int id)
        {
            if (id == PointerInputModule.kMouseLeftId) return Input.GetMouseButton(0);
            for (int i = 0; i < Input.touchCount; i++)
            {
                var touch = Input.GetTouch(i);
                if (touch.fingerId == id)
                    return touch.phase == TouchPhase.Moved || touch.phase == TouchPhase.Stationary;
            }
            return false;
        }
    }
}
