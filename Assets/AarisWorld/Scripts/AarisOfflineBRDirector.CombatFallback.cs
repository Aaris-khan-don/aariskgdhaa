using UnityEngine;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    public sealed partial class AarisOfflineBRDirector
    {
        private static readonly string[] FallbackRivalLabels = CreateFallbackRivalLabels();
        private static readonly string[] FallbackKillCounts = CreateFallbackKillCounts();
        private Text fallbackKillKiller, fallbackKillVictim;

        private static string[] CreateFallbackRivalLabels()
        {
            var labels = new string[RivalCount];
            for (int i = 0; i < labels.Length; i++) labels[i] = "RIVAL " + (i + 1).ToString("00");
            return labels;
        }

        private static string[] CreateFallbackKillCounts()
        {
            var labels = new string[RivalCount + 1];
            for (int i = 0; i < labels.Length; i++) labels[i] = "KILLS  " + i;
            return labels;
        }

        private string FallbackActorLabel(GameObject actor)
        {
            if (actor == null) return "WORLD";
            if (player != null && (actor.transform == player || actor.transform.IsChildOf(player))) return "YOU";
            if (actor.TryGetComponent(out AarisOfflineRival rival))
                return FallbackRivalLabels[Mathf.Clamp(rival.SpatialSlot, 0, RivalCount - 1)];
            return "RIVAL";
        }

        private void PublishFallbackElimination(GameObject killer, GameObject victim, bool localKill, bool headshot)
        {
            // Awareness can reject a late notification after the match has
            // finished. That legitimate fallback must also remain pooled.
            AarisMobileStreamingFrameGate.MarkActivity(AarisMobileStreamingFrameGate.FrameActivity.Kill);
            if (localKill) ShowPlayerKillConfirmation();
            if (recentKillFeed == null || fallbackKillKiller == null || fallbackKillVictim == null) return;
            fallbackKillKiller.text = FallbackActorLabel(killer);
            fallbackKillVictim.text = FallbackActorLabel(victim);
            recentKillFeed.text = headshot ? "HS" : ">";
            killFeedClearAt = Time.time + 5.5f;
            if (!recentKillFeed.gameObject.activeSelf) recentKillFeed.gameObject.SetActive(true);
        }

        private Text CreateFallbackKillActor(bool killer)
        {
            var node = new GameObject(killer ? "Killer label" : "Victim label", typeof(RectTransform), typeof(Text));
            node.transform.SetParent(recentKillFeed.transform, false);
            RectTransform rect = node.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = new Vector2(killer ? 0f : 1f, .5f);
            rect.pivot = new Vector2(killer ? 0f : 1f, .5f);
            rect.sizeDelta = new Vector2(232f, 42f);
            rect.anchoredPosition = Vector2.zero;
            Text label = node.GetComponent<Text>();
            label.font = status.font;
            label.fontSize = 17;
            label.alignment = killer ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft;
            label.color = Color.white;
            label.raycastTarget = false;
            label.supportRichText = false;
            return label;
        }

        private static void WarmFallbackKillText(Text label, string glyphs)
        {
            label.supportRichText = false;
            label.font.RequestCharactersInTexture(glyphs, label.fontSize, label.fontStyle);
            label.text = glyphs;
            label.cachedTextGenerator.Populate(glyphs, label.GetGenerationSettings(new Vector2(640f, 80f)));
        }

        private void PrewarmFallbackKillFeed()
        {
            fallbackKillKiller = CreateFallbackKillActor(true);
            fallbackKillVictim = CreateFallbackKillActor(false);
            WarmFallbackKillText(recentKillFeed, "HS>");
            WarmFallbackKillText(fallbackKillKiller, "RIVAL 0123456789 YOU WORLD");
            WarmFallbackKillText(fallbackKillVictim, "RIVAL 0123456789 YOU WORLD");
            Canvas.ForceUpdateCanvases();
            recentKillFeed.text = ">";
            fallbackKillKiller.text = fallbackKillVictim.text = FallbackRivalLabels[0];
        }

        private void PrewarmFallbackKillBanner()
        {
            WarmFallbackKillText(playerKillAnnouncement, "FIRST KILL ONE MORE KILL");
            WarmFallbackKillText(playerKillCountLabel, "KILLS  0123456789");
            Canvas.ForceUpdateCanvases();
            playerKillAnnouncement.text = "FIRST KILL";
            playerKillCountLabel.text = FallbackKillCounts[0];
        }
    }
}
