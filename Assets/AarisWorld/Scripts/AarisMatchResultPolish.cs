using UnityEngine;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    /// <summary>One result card, animated with unscaled time after combat stops.</summary>
    [DisallowMultipleComponent]
    public sealed class AarisMatchResultPolish : MonoBehaviour
    {
        private CanvasGroup group;
        private RectTransform card, shadeBounds, crest, headline;
        private float started, nextSafeCheck;
        private Rect previousSafeArea;
        private Vector2 previousScreen, previousCanvasSize;
        private float safeScale;
        public bool PresentationComplete { get; private set; }

        public void Initialize(bool victory, bool showSummary, int place, float survived)
        {
            shadeBounds = transform.Find("Shade") as RectTransform;
            if (shadeBounds == null) { enabled = false; return; }
            Image backdrop = shadeBounds.GetComponent<Image>();
            if (backdrop != null) backdrop.color = new Color(.016f, .026f, .05f, victory ? .69f : .89f);
            Color accent = victory ? new Color(.99f, .76f, .30f) : new Color(.43f, .75f, .81f);
            card = shadeBounds.Find("Result card") as RectTransform;
            if (card == null)
            {
                var panel = new GameObject("Result card", typeof(RectTransform), typeof(Image));
                card = panel.GetComponent<RectTransform>();
                card.SetParent(shadeBounds, false);
                card.sizeDelta = new Vector2(720f, 350f);
                var finish = panel.GetComponent<Image>();
                finish.color = new Color(.035f, .065f, .095f, .97f);
                finish.raycastTarget = false;

                // Keep the original button and its single restart listener.
                for (int i = shadeBounds.childCount - 1; i >= 0; i--)
                {
                    Transform child = shadeBounds.GetChild(i);
                    if (child == card) continue;
                    child.SetParent(card, false);
                    if (!(child is RectTransform rect)) continue;
                    if (child.TryGetComponent(out Button button))
                    {
                        rect.anchoredPosition = new Vector2(0f, -116f);
                        rect.sizeDelta = new Vector2(280f, 62f);
                        if (button.targetGraphic != null)
                            button.targetGraphic.color = victory ? new Color(1f, .76f, .24f)
                                : new Color(.12f, .28f, .34f);
                        var caption = button.GetComponentInChildren<Text>();
                        if (caption != null)
                        {
                            caption.fontStyle = FontStyle.Bold;
                            if (victory) caption.color = new Color(.045f, .06f, .085f);
                        }
                    }
                    else if (child.TryGetComponent(out Text title))
                    {
                        rect.anchoredPosition = new Vector2(0f, victory ? 38f : 60f);
                        rect.sizeDelta = new Vector2(680f, 90f);
                        title.fontSize = victory ? 68 : showSummary ? 60 : 38;
                        title.fontStyle = FontStyle.Bold;
                        title.color = victory ? new Color(1f, .84f, .40f) : new Color(.95f, .96f, .97f);
                        if (victory) headline = rect;
                    }
                }
                if (victory)
                {
                    crest = AarisMobileHudStyle.Place(card, "Aaris crown", Vector2.one * .5f,
                        new Vector2(0f, 131f), new Vector2(720f, 84f));
                    crest.gameObject.AddComponent<AarisVictoryCrest>().raycastTarget = false;
                }
                else Rule(accent);
                if (showSummary)
                {
                    if (victory) Label("WINNER    /    #1", 16, new Vector2(0f, 88f), Color.white);
                    else if (place > 0) Label("PLACEMENT  #" + place, 17, new Vector2(0f, 115f), accent);
                    int seconds = Mathf.Max(0, Mathf.FloorToInt(survived));
                    Color ink = new Color(.76f, .88f, .91f);
                    Label("ELIMINATIONS  " + AarisTacticalAwareness.PlayerEliminations, 20, new Vector2(-152f, -31f), ink);
                    Label("SURVIVED  " + (seconds / 60) + ":" + (seconds % 60).ToString("00"), 20, new Vector2(152f, -31f), ink);
                }
            }
            group = card.GetComponent<CanvasGroup>();
            if (group == null) group = card.gameObject.AddComponent<CanvasGroup>();
            PresentationComplete = false;
            group.alpha = 0f;
            // A transparent CanvasGroup can still accept a combat tap.
            // The full-screen shade underneath keeps swallowing touches.
            group.blocksRaycasts = group.interactable = false;
            started = Time.unscaledTime;
            ApplySafeArea(0f);
        }

        private void Rule(Color accent)
        {
            var obj = new GameObject("Result accent", typeof(RectTransform), typeof(Image));
            RectTransform rect = obj.GetComponent<RectTransform>();
            rect.SetParent(card, false);
            rect.sizeDelta = new Vector2(440f, 2f);
            rect.anchoredPosition = new Vector2(0f, 140f);
            var image = obj.GetComponent<Image>();
            image.raycastTarget = false;
            image.color = accent;
        }

        private void Label(string text, int size, Vector2 position, Color color)
        {
            var obj = new GameObject("Result detail", typeof(RectTransform), typeof(Text));
            RectTransform rect = obj.GetComponent<RectTransform>();
            rect.SetParent(card, false);
            rect.sizeDelta = new Vector2(286f, 36f);
            rect.anchoredPosition = position;
            Text label = obj.GetComponent<Text>();
            label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.fontSize = size;
            label.alignment = TextAnchor.MiddleCenter;
            label.text = text;
            label.color = color;
            label.raycastTarget = false;
        }

        private void Update()
        {
            if (group == null || card == null) return;
            float t = Mathf.Clamp01((Time.unscaledTime - started) / .32f);
            float eased = 1f - (1f - t) * (1f - t) * (1f - t);
            if (!PresentationComplete)
            {
                group.alpha = eased;
                if (crest != null)
                {
                    // Expand the wings and settle the title on the paused
                    // match clock. No particle simulation or extra camera.
                    crest.localScale = new Vector3(.22f + .78f * eased, .85f + .15f * eased, 1f);
                    if (headline != null) headline.localScale = Vector3.one *
                        (1f + .33f * (1f - eased) + .035f * Mathf.Sin(t * Mathf.PI));
                }
            }
            ApplySafeArea(eased);
            if (!PresentationComplete && t >= 1f)
                group.blocksRaycasts = group.interactable = true;
            PresentationComplete = t >= 1f;
        }

        private void ApplySafeArea(float progress)
        {
            Vector2 screen = new Vector2(Screen.width, Screen.height);
            if (screen.x <= 0f || screen.y <= 0f) return;
            if (previousScreen == screen && PresentationComplete &&
                previousCanvasSize == shadeBounds.rect.size && Time.unscaledTime < nextSafeCheck) return;
            nextSafeCheck = Time.unscaledTime + .4f;
            Rect safe = AarisMobileHudStyle.SafeArea;
            Vector2 canvasSize = shadeBounds.rect.size;
            if (safe != previousSafeArea || screen != previousScreen || canvasSize != previousCanvasSize)
            {
                previousSafeArea = safe;
                previousScreen = screen;
                previousCanvasSize = canvasSize;
                Vector2 inverseScreen = new Vector2(1f / screen.x, 1f / screen.y);
                Vector2 size = Vector2.Scale(safe.size, Vector2.Scale(inverseScreen, canvasSize));
                safeScale = Mathf.Min(1f, Mathf.Min(size.x / 752f, size.y / 382f));
                Vector2 relative = Vector2.Scale(safe.center, inverseScreen) - Vector2.one * .5f;
                card.anchoredPosition = Vector2.Scale(relative, canvasSize);
            }
            if (safeScale <= 0f) return;
            Vector3 scale = Vector3.one * (safeScale * Mathf.Lerp(.94f, 1f, progress));
            if (card.localScale != scale) card.localScale = scale;
        }
    }
}
