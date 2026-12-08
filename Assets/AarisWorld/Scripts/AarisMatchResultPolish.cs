using UnityEngine;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    /// <summary>One result card, animated with unscaled time after combat stops.</summary>
    [DisallowMultipleComponent]
    public sealed class AarisMatchResultPolish : MonoBehaviour
    {
        private CanvasGroup group;
        private RectTransform card, shadeBounds;
        private float started;
        private Rect previousSafeArea;
        private Vector2 previousScreen, previousCanvasSize;
        private float safeScale;
        public bool PresentationComplete { get; private set; }

        public void Initialize(bool victory, bool showSummary, int place, float survived)
        {
            shadeBounds = transform.Find("Shade") as RectTransform;
            if (shadeBounds == null) { enabled = false; return; }
            Image backdrop = shadeBounds.GetComponent<Image>();
            if (backdrop != null) backdrop.color = new Color(.025f, .035f, .050f, .89f);
            Color accent = victory ? new Color(.99f, .76f, .30f) : new Color(.43f, .75f, .81f);
            card = shadeBounds.Find("Result card") as RectTransform;
            if (card == null)
            {
                var panel = new GameObject("Result card", typeof(RectTransform), typeof(Image));
                card = panel.GetComponent<RectTransform>();
                card.SetParent(shadeBounds, false);
                card.sizeDelta = new Vector2(720f, 350f);
                var finish = panel.GetComponent<Image>();
                finish.color = new Color(.055f, .078f, .105f, .99f);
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
                            button.targetGraphic.color = victory ? new Color(.28f, .20f, .095f)
                                : new Color(.12f, .28f, .34f);
                    }
                    else if (child.TryGetComponent(out Text title))
                    {
                        rect.anchoredPosition = new Vector2(0f, 60f);
                        rect.sizeDelta = new Vector2(680f, 90f);
                        title.fontSize = showSummary ? 60 : 38;
                        title.fontStyle = FontStyle.Bold;
                        title.color = new Color(.95f, .96f, .97f);
                    }
                }
                Rule(accent);
                if (showSummary)
                {
                    if (place > 0) Label("PLACEMENT  #" + place, 17, new Vector2(0f, 115f), accent);
                    int seconds = Mathf.Max(0, Mathf.FloorToInt(survived));
                    Color ink = new Color(.76f, .88f, .91f);
                    Label("ELIMINATIONS  " + AarisTacticalAwareness.PlayerEliminations, 20, new Vector2(-152f, -31f), ink);
                    Label("SURVIVED  " + (seconds / 60) + ":" + (seconds % 60).ToString("00"), 20, new Vector2(152f, -31f), ink);
                }
            }
            group = card.GetComponent<CanvasGroup>();
            if (group == null) group = card.gameObject.AddComponent<CanvasGroup>();
            group.alpha = 0f;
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
            if (!PresentationComplete) group.alpha = eased;
            ApplySafeArea(eased);
            PresentationComplete = t >= 1f;
        }

        private void ApplySafeArea(float progress)
        {
            Vector2 screen = new Vector2(Screen.width, Screen.height);
            if (screen.x <= 0f || screen.y <= 0f) return;
            Rect safe = Screen.safeArea;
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
