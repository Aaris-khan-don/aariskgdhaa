using UnityEngine;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    /// <summary>One result card, animated with unscaled time after combat has already stopped.</summary>
    [DisallowMultipleComponent]
    public sealed class AarisMatchResultPolish : MonoBehaviour
    {
        private CanvasGroup group;
        private RectTransform card;
        private float started;
        public bool PresentationComplete { get; private set; }

        public void Initialize(bool victory, bool showSummary)
        {
            Transform shade = transform.Find("Shade");
            if (shade == null) { enabled = false; return; }
            Image backdrop = shade.GetComponent<Image>();
            if (backdrop != null) backdrop.color = new Color(.025f, .04f, .06f, .90f);
            card = shade.Find("Result card") as RectTransform;
            if (card == null)
            {
                var panel = new GameObject("Result card", typeof(RectTransform), typeof(Image));
                card = panel.GetComponent<RectTransform>();
                card.SetParent(shade, false);
                card.sizeDelta = new Vector2(720f, 350f);
                panel.GetComponent<Image>().color = new Color(.045f, .065f, .09f, .98f);
                // Reparent the original title/button; preserve their listener,
                // error-state copy and the established restart authority.
                for (int i = shade.childCount - 1; i >= 0; i--)
                {
                    Transform child = shade.GetChild(i);
                    if (child == card) continue;
                    child.SetParent(card, false);
                    RectTransform rect = child as RectTransform;
                    if (rect == null) continue;
                    if (child.TryGetComponent(out Button button))
                    {
                        rect.anchoredPosition = new Vector2(0f, -116f);
                        rect.sizeDelta = new Vector2(280f, 62f);
                        if (button.targetGraphic != null)
                            button.targetGraphic.color = new Color(.19f, .43f, .49f);
                    }
                    else if (child.TryGetComponent(out Text title))
                    {
                        rect.anchoredPosition = new Vector2(0f, 64f);
                        rect.sizeDelta = new Vector2(680f, 90f);
                        title.fontSize = showSummary ? 60 : 38;
                        title.fontStyle = FontStyle.Bold;
                        title.color = victory ? new Color(1f, .78f, .29f) : new Color(.72f, .82f, .89f);
                    }
                }
                Label("AARIS  /  MATCH RESULT", 15, 138f, new Color(.68f, .77f, .84f));
                Label(victory ? "LAST SURVIVOR" : showSummary ? "READY FOR YOUR NEXT MATCH" : "TRY AGAIN", 18, 6f, Color.white);
                if (showSummary)
                    Label("ELIMINATIONS  " + AarisTacticalAwareness.PlayerEliminations, 21, -39f,
                        new Color(.76f, .88f, .91f));
            }
            group = card.GetComponent<CanvasGroup>();
            if (group == null) group = card.gameObject.AddComponent<CanvasGroup>();
            // The existing full-screen shade continues blocking lower HUD input.
            group.alpha = 0f;
            card.localScale = Vector3.one * .94f;
            started = Time.unscaledTime;
        }

        private void Label(string text, int size, float y, Color color)
        {
            var obj = new GameObject("Result detail", typeof(RectTransform), typeof(Text));
            RectTransform rect = obj.GetComponent<RectTransform>();
            rect.SetParent(card, false); rect.sizeDelta = new Vector2(660f, 36f);
            rect.anchoredPosition = new Vector2(0f, y);
            Text label = obj.GetComponent<Text>();
            label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.fontSize = size; label.alignment = TextAnchor.MiddleCenter;
            label.text = text; label.color = color; label.raycastTarget = false;
        }

        private void Update()
        {
            if (group == null || card == null) return;
            float t = Mathf.Clamp01((Time.unscaledTime - started) / .32f);
            float eased = 1f - (1f - t) * (1f - t) * (1f - t);
            group.alpha = eased;
            card.localScale = Vector3.one * Mathf.Lerp(.94f, 1f, eased);
            if (t < 1f) return;
            PresentationComplete = true;
            enabled = false;
        }
    }
}
