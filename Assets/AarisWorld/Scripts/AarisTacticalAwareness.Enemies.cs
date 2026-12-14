using UnityEngine;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    public sealed partial class AarisTacticalAwareness
    {
        // Same two slots as the minimap. Only confirmed encounters track a
        // moving body. FIRE uses the last heard position until that sound ends.
        private readonly RectTransform[] enemyCues = new RectTransform[2];
        private readonly Image[] enemyArrows = new Image[2];
        private readonly Text[] enemyRanges = new Text[2];
        private RectTransform enemyLayer;
        private bool bountyInEnemyCues;

        private void BuildEnemyCues()
        {
            enemyLayer = Rect(safeRoot, "Enemy directions", Vector2.one * .5f, Vector2.zero, Vector2.zero);
            enemyLayer.gameObject.AddComponent<Canvas>();
            for (int i = 0; i < enemyCues.Length; i++)
            {
                RectTransform cue = enemyCues[i] = Rect(enemyLayer, "Enemy bearing", Vector2.one * .5f,
                    new Vector2(104f, 24f), Vector2.zero);
                Image backing = cue.gameObject.AddComponent<Image>();
                backing.raycastTarget = false;
                backing.color = new Color(.085f, .015f, .022f, .88f);
                Image arrow = enemyArrows[i] = Icon(cue, "Direction", Vector2.one * 18f, AarisHudGlyphs.VehicleChevrons);
                arrow.color = AttackerInk;
                SetPosition(arrow.rectTransform, new Vector2(-40f, 0f));
                Text name = Label(cue, "Enemy", Vector2.one * .5f, new Vector2(54f, 22f), new Vector2(-3f, 0f), 13);
                name.color = new Color(1f, .26f, .26f);
                name.fontStyle = FontStyle.Bold;
                name.text = "ENEMY";
                enemyRanges[i] = Label(cue, "Range or gunfire", Vector2.one * .5f,
                    new Vector2(31f, 20f), new Vector2(35f, 0f), 11);
                enemyRanges[i].text = "FIRE";
            }
        }

        private void HideEnemyCues()
        {
            if (enemyLayer != null) SetActive(enemyLayer.gameObject, false);
        }

        private void DrawEnemyCues(float heading)
        {
            bountyInEnemyCues = false;
            Camera view = motor != null ? motor.AimCamera : null;
            var director = AarisOfflineBRDirector.ForPlayer(transform);
            if (view == null || !view.isActiveAndEnabled || director == null || openPanel != Panel.None ||
                Time.timeScale <= 0f || (health != null && health.IsDead) ||
                (matchEnd != null && matchEnd.IsFinished) || (drop != null && !drop.HasLanded))
            {
                HideEnemyCues();
                return;
            }

            int used = 0;
            Vector3 listener = transform.position;
            for (int i = 0; i < enemyCues.Length; i++)
                if (director.TryGetEngagedRival(i, out Vector3 feet))
                    PlaceEnemyCue(used++, view, listener, feet, heading, true);

            // Reuse the six already-ranked sounds. No extra scene searches,
            // raycasts, roster scans or sound sorting between HUD ticks.
            for (int i = 0; i < visibleSoundCount && used < enemyCues.Length; i++)
            {
                AarisTacticalSoundEvent sound = visibleSounds[i];
                if (sound.Kind != AarisTacticalSoundKind.Gunfire || sound.ExpiresAt <= Time.time ||
                    !director.IsSeparateGunfireSource(sound.SourceId) ||
                    (sound.Position - listener).sqrMagnitude > sound.Range * sound.Range) continue;
                PlaceEnemyCue(used++, view, listener, sound.Position, heading, false);
            }
            SetActive(enemyLayer.gameObject, used > 0);
            for (int i = 0; i < enemyCues.Length; i++)
                SetActive(enemyCues[i].gameObject, i < used);
        }

        private void PlaceEnemyCue(int index, Camera view, Vector3 listener, Vector3 source,
            float heading, bool live)
        {
            float bearing = RelativeBearing(listener, source, heading);
            float radians = bearing * Mathf.Deg2Rad;
            Vector2 direction = new Vector2(Mathf.Sin(radians), Mathf.Cos(radians));
            Rect area = safeRoot.rect;
            Vector2 limit = new Vector2(Mathf.Max(1f, area.width * .5f - 152f),
                Mathf.Max(1f, area.height * .5f - 148f));
            Vector2 at = direction * limit;
            if (live)
            {
                // Only project in front of the lens. Rear projection mirrors
                // left and right. Keep the sight and the actor's head clear.
                Vector3 screen = view.WorldToScreenPoint(source + Vector3.up * 2f);
                if (screen.z > view.nearClipPlane &&
                    RectTransformUtility.ScreenPointToLocalPointInRectangle(safeRoot, screen, null, out Vector2 head))
                {
                    Vector2 delta = head - huntReticle;
                    if (Mathf.Abs(delta.x) <= limit.x && Mathf.Abs(delta.y) <= limit.y)
                    {
                        float labelY = Mathf.Max(delta.y + 28f, 68f);
                        if (delta.y < -88f) labelY = delta.y + 28f;
                        at = new Vector2(delta.x, labelY);
                        direction = delta - at;
                    }
                    else
                    {
                        direction = delta;
                        at = delta / Mathf.Max(Mathf.Abs(delta.x) / limit.x, Mathf.Abs(delta.y) / limit.y);
                    }
                }
                // The orange bounty pin stays on the map. Don't stack two
                // guides over the same actor in the world.
                if (hasBounty && (source - bountyPosition).sqrMagnitude < .01f)
                    bountyInEnemyCues = true;
            }
            at += huntReticle;
            if (index > 0) at = SeparateEnemyCues(at, enemyCues[0].anchoredPosition, huntReticle);
            SetPosition(enemyCues[index], at);
            SetHeading(enemyArrows[index], Mathf.Atan2(direction.x, direction.y) * Mathf.Rad2Deg);
            string detail = live ? HuntMetres[Mathf.Clamp(Mathf.RoundToInt(Vector3.Distance(listener, source)),
                0, HuntMetres.Length - 1)] : "FIRE";
            if (enemyRanges[index].text != detail) enemyRanges[index].text = detail;
        }

        internal static Vector2 SeparateEnemyCues(Vector2 at, Vector2 first, Vector2 centre)
        {
            if (Mathf.Abs(first.x - at.x) < 108f && Mathf.Abs(first.y - at.y) < 28f)
                at.y = first.y + (first.y >= centre.y ? -28f : 28f);
            return at;
        }
    }
}
