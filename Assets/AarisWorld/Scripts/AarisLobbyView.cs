using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    // Retained mobile UI: only the small status canvas changes during loading.
    // The lobby is destroyed on departure, so it adds no gameplay UI rebuilds.
    internal sealed class AarisLobbyView : MonoBehaviour
    {
        private static readonly Color Ink = new Color(.035f, .054f, .077f);
        private static readonly Color Panel = new Color(.065f, .090f, .12f);
        private static readonly Color Muted = new Color(.53f, .63f, .68f);
        private static readonly Color Accent = new Color(.69f, .91f, .42f);
        private RectTransform safeRoot;
        private Rect previousSafe;
        private Vector2 previousScreen;
        private Font font;
        private Text statusText, actionText, outfitName, readinessText;
        private Image progressFill;
        private Button startButton;
        private readonly Image[] outfitCards = new Image[3];
        private readonly Text[] outfitLabels = new Text[3];
        private CanvasGroup group;
        private Texture2D cornerTexture;
        private Sprite cornerSprite;
        private string lastStatus;
        private bool lastReady;
        internal RawImage Avatar { get; private set; }
        internal float Opacity { set { if (group != null) group.alpha = value; } }

        internal static AarisLobbyView Create(Transform parent, Action start,
            Action<int> chooseOutfit, Action<float> rotate)
        {
            var root = new GameObject("Aaris Lobby", typeof(RectTransform));
            root.transform.SetParent(parent, false);
            var view = root.AddComponent<AarisLobbyView>();
            view.Build(start, chooseOutfit, rotate);
            return view;
        }

        private void Build(Action start, Action<int> chooseOutfit, Action<float> rotate)
        {
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32760;
            var scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280f, 720f);
            scaler.matchWidthOrHeight = .5f;
            gameObject.AddComponent<GraphicRaycaster>();
            group = gameObject.AddComponent<CanvasGroup>();
            MakeCornerSprite();

            var background = Image("Backdrop", transform, Ink);
            Stretch(background.rectTransform);
            background.raycastTarget = true; // Own input while the match prepares.
            // An opaque right stage gives the character a clear silhouette
            // without a full-screen blur, post processing, or downloaded art.
            var stage = Image("Character stage", transform, new Color(.075f,.105f,.135f));
            Place(stage.rectTransform, new Vector2(.36f, 0f), Vector2.one, Vector2.zero, Vector2.zero);
            var stageEdge = Image("Stage edge", transform, new Color(.15f,.21f,.25f));
            Place(stageEdge.rectTransform, new Vector2(.36f,0f), new Vector2(.36f,1f), Vector2.zero, new Vector2(1f,0f));

            safeRoot = new GameObject("Safe area", typeof(RectTransform)).GetComponent<RectTransform>();
            safeRoot.SetParent(transform, false);
            RefreshSafeArea();

            Text("Brand", safeRoot, "aaris", 56, Color.white,
                new Vector2(.045f,.825f), new Vector2(.30f,.965f), FontStyle.Bold);
            Text("Brand subtitle", safeRoot, "BATTLE GROUNDS", 12, Muted,
                new Vector2(.05f,.80f), new Vector2(.31f,.84f));
            var rule = Image("Brand rule", safeRoot, Accent);
            Place(rule.rectTransform, new Vector2(.05f,.78f), new Vector2(.105f,.782f), Vector2.zero, Vector2.zero);

            Text("Session type", safeRoot, "SOLO  /  OFFLINE", 13, Accent,
                new Vector2(.73f,.91f), new Vector2(.96f,.96f), alignment: TextAnchor.MiddleRight);
            Text("Session subtitle", safeRoot, "YOUR ISLAND. YOUR SURVIVAL.", 11, Muted,
                new Vector2(.63f,.865f), new Vector2(.96f,.91f), alignment: TextAnchor.MiddleRight);

            Text("Wardrobe eyebrow", safeRoot, "YOUR LOADOUT", 12, Muted,
                new Vector2(.05f,.66f), new Vector2(.30f,.71f));
            Text("Outfit title", safeRoot, "VANGUARD", 27, Color.white,
                new Vector2(.05f,.605f), new Vector2(.32f,.67f), FontStyle.Bold);
            Text("Outfit description", safeRoot, "Tailored field outfit", 15, Muted,
                new Vector2(.05f,.55f), new Vector2(.32f,.60f));

            for (int i = 0; i < 3; i++)
            {
                int index = i;
                float top = .51f - i * .102f;
                Image card = Image("Outfit " + i, safeRoot, Panel, true);
                Place(card.rectTransform, new Vector2(.05f, top - .082f), new Vector2(.315f, top), Vector2.zero, Vector2.zero);
                card.raycastTarget = true;
                var button = card.gameObject.AddComponent<Button>();
                button.targetGraphic = card;
                SetButtonColours(button, Panel, new Color(.14f,.20f,.24f));
                button.onClick.AddListener(() => chooseOutfit(index));
                outfitCards[i] = card;
                Image swatch = Image("Fabric", card.transform, AarisWardrobe.Swatch(i), true);
                Place(swatch.rectTransform, new Vector2(.04f,.22f), new Vector2(.17f,.78f), Vector2.zero, Vector2.zero);
                outfitLabels[i] = Text("Name", card.transform, AarisWardrobe.Name(i), 15, Color.white,
                    new Vector2(.23f,.14f), new Vector2(.89f,.86f), FontStyle.Bold);
            }

            Text("Preview instruction", safeRoot, "DRAG TO ROTATE", 10, Muted,
                new Vector2(.415f,.22f), new Vector2(.785f,.26f), alignment: TextAnchor.MiddleCenter);
            var portrait = new GameObject("Portrait region", typeof(RectTransform)).GetComponent<RectTransform>();
            portrait.SetParent(safeRoot, false);
            Place(portrait, new Vector2(.35f,.245f), new Vector2(.83f,.91f), Vector2.zero, Vector2.zero);
            Avatar = new GameObject("Character preview", typeof(RectTransform)).AddComponent<RawImage>();
            Avatar.transform.SetParent(portrait, false);
            Avatar.color = Color.white;
            Avatar.raycastTarget = true;
            Stretch(Avatar.rectTransform);
            var aspect = Avatar.gameObject.AddComponent<AspectRatioFitter>();
            aspect.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            aspect.aspectRatio = .8f;
            Avatar.gameObject.AddComponent<AarisLobbyAvatarDrag>().Rotate = rotate;
            outfitName = Text("Selected outfit", safeRoot, "", 12, Color.white,
                new Vector2(.425f,.16f), new Vector2(.775f,.21f), alignment: TextAnchor.MiddleCenter);

            var separator = Image("Footer separator", safeRoot, new Color(.16f,.21f,.24f));
            Place(separator.rectTransform, new Vector2(.05f,.145f), new Vector2(.96f,.147f), Vector2.zero, Vector2.zero);
            // Updating progress/text cannot rebuild all of the static menu.
            var statusRoot = new GameObject("Preparation status", typeof(RectTransform));
            statusRoot.transform.SetParent(safeRoot, false);
            Stretch(statusRoot.GetComponent<RectTransform>());
            statusRoot.AddComponent<Canvas>();
            statusText = Text("Status", statusRoot.transform, "Preparing your operator", 14, Color.white,
                new Vector2(.05f,.072f), new Vector2(.54f,.13f));
            readinessText = Text("Readiness", statusRoot.transform, "START WHEN YOU ARE READY", 10, Muted,
                new Vector2(.05f,.025f), new Vector2(.54f,.068f));
            var track = Image("Preparation track", statusRoot.transform, new Color(.14f,.19f,.22f));
            Place(track.rectTransform, new Vector2(.05f,.019f), new Vector2(.54f,.022f), Vector2.zero, Vector2.zero);
            progressFill = Image("Preparation progress", track.transform, Accent);
            Place(progressFill.rectTransform, Vector2.zero, new Vector2(0f,1f), Vector2.zero, Vector2.zero);

            var startFace = Image("Start", safeRoot, Accent, true);
            Place(startFace.rectTransform, new Vector2(.67f,.035f), new Vector2(.96f,.13f), Vector2.zero, Vector2.zero);
            startFace.raycastTarget = true;
            startButton = startFace.gameObject.AddComponent<Button>();
            startButton.targetGraphic = startFace;
            SetButtonColours(startButton, Accent, new Color(.80f,.98f,.57f));
            startButton.onClick.AddListener(() => start());
            actionText = Text("Action", startFace.transform, "START", 27, Ink,
                new Vector2(.05f,.08f), new Vector2(.91f,.92f), FontStyle.Bold, TextAnchor.MiddleCenter);
            SelectOutfit(AarisWardrobe.SelectedIndex);
        }

        internal void SelectOutfit(int selected)
        {
            for (int i = 0; i < outfitCards.Length; i++)
            {
                bool active = i == selected;
                outfitCards[i].color = active ? new Color(.15f,.22f,.24f) : Panel;
                outfitLabels[i].color = active ? Accent : Color.white;
                var button = outfitCards[i].GetComponent<Button>();
                SetButtonColours(button, outfitCards[i].color, new Color(.20f,.28f,.29f));
            }
            outfitName.text = "VANGUARD  /  " + AarisWardrobe.Name(selected);
        }

        internal void SetStatus(string status, float progress, bool ready, bool requested, bool failed)
        {
            if (lastStatus != status) { lastStatus = status; statusText.text = status; }
            Vector2 max = progressFill.rectTransform.anchorMax;
            float fraction = Mathf.Clamp01(progress);
            if (Mathf.Abs(max.x - fraction) > .002f)
                progressFill.rectTransform.anchorMax = new Vector2(fraction, 1f);
            if (lastReady != ready)
            {
                lastReady = ready;
                readinessText.text = ready ? "READY TO DEPLOY" : "START WHEN YOU ARE READY";
                readinessText.color = ready ? Accent : Muted;
            }
            string action = failed ? "RETRY" : requested ? (ready ? "DEPLOYING" : "PREPARING") : "START";
            if (actionText.text != action) actionText.text = action;
            startButton.interactable = failed || !requested;
        }

        internal void DisableInteraction()
        {
            group.interactable = false;
            // Still block taps until the prepared flight is visibly revealed.
            group.blocksRaycasts = true;
        }

        private void Update() { RefreshSafeArea(); }

        private void RefreshSafeArea()
        {
            if (safeRoot == null) return;
            Rect safe = Screen.safeArea;
            Vector2 size = new Vector2(Screen.width, Screen.height);
            if (safe == previousSafe && size == previousScreen) return;
            previousSafe = safe;
            previousScreen = size;
            float width = Mathf.Max(1f, size.x), height = Mathf.Max(1f, size.y);
            safeRoot.anchorMin = new Vector2(safe.xMin / width, safe.yMin / height);
            safeRoot.anchorMax = new Vector2(safe.xMax / width, safe.yMax / height);
            safeRoot.offsetMin = safeRoot.offsetMax = Vector2.zero;
        }

        private Text Text(string name, Transform parent, string value, int size, Color colour,
            Vector2 min, Vector2 max, FontStyle weight = FontStyle.Normal,
            TextAnchor alignment = TextAnchor.MiddleLeft)
        {
            var text = new GameObject(name, typeof(RectTransform)).AddComponent<Text>();
            text.transform.SetParent(parent, false);
            text.font = font;
            text.text = value;
            text.fontSize = size;
            text.fontStyle = weight;
            text.alignment = alignment;
            text.color = colour;
            text.raycastTarget = false;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            Place(text.rectTransform, min, max, Vector2.zero, Vector2.zero);
            return text;
        }

        private Image Image(string name, Transform parent, Color colour, bool rounded = false)
        {
            var image = new GameObject(name, typeof(RectTransform)).AddComponent<Image>();
            image.transform.SetParent(parent, false);
            image.color = colour;
            image.raycastTarget = false;
            if (rounded) { image.sprite = cornerSprite; image.type = UnityEngine.UI.Image.Type.Sliced; }
            return image;
        }

        private static void Place(RectTransform rect, Vector2 min, Vector2 max, Vector2 insetMin, Vector2 insetMax)
        {
            rect.anchorMin = min;
            rect.anchorMax = max;
            rect.offsetMin = insetMin;
            rect.offsetMax = insetMax;
            rect.localScale = Vector3.one;
        }

        private static void Stretch(RectTransform rect) { Place(rect, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero); }

        private static void SetButtonColours(Button button, Color normal, Color hover)
        {
            ColorBlock colours = button.colors;
            colours.normalColor = Color.white;
            colours.highlightedColor = Color.white * 1.12f;
            colours.selectedColor = Color.white;
            colours.pressedColor = Color.white * .80f;
            colours.disabledColor = new Color(.65f,.65f,.65f,1f);
            colours.fadeDuration = .10f;
            button.colors = colours;
        }

        private void MakeCornerSprite()
        {
            const int size = 32;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float dx = Mathf.Max(8f - (x + .5f), 0f) + Mathf.Max((x + .5f) - 24f, 0f);
                    float dy = Mathf.Max(8f - (y + .5f), 0f) + Mathf.Max((y + .5f) - 24f, 0f);
                    byte alpha = (byte)Mathf.RoundToInt(Mathf.Clamp01(8f - Mathf.Sqrt(dx * dx + dy * dy)) * 255f);
                    pixels[y * size + x] = new Color32(255,255,255,alpha);
                }
            cornerTexture = new Texture2D(size, size, TextureFormat.RGBA32, false)
                { name = "Aaris lobby corners", filterMode = FilterMode.Bilinear };
            cornerTexture.SetPixels32(pixels);
            cornerTexture.Apply(false, true);
            cornerSprite = Sprite.Create(cornerTexture, new Rect(0f,0f,size,size),
                new Vector2(.5f,.5f), 100f, 0, SpriteMeshType.FullRect, new Vector4(9f,9f,9f,9f));
        }

        private void OnDestroy()
        {
            if (cornerSprite != null) Destroy(cornerSprite);
            if (cornerTexture != null) Destroy(cornerTexture);
        }
    }

    internal sealed class AarisLobbyAvatarDrag : MonoBehaviour, IDragHandler
    {
        internal Action<float> Rotate;
        public void OnDrag(PointerEventData data) { Rotate?.Invoke(-data.delta.x * .30f); }
    }
}
