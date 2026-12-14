using UnityEngine;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    public sealed partial class AarisTacticalAwareness
    {
        // Two labels. Track confirmed encounters and recent visible shooters.
        // A hidden shooter only gets a bearing to its last sound.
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
                    new Vector2(124f, 28f), Vector2.zero);
                Image backing = cue.gameObject.AddComponent<Image>();
                backing.raycastTarget = false;
                backing.color = new Color(.20f, .012f, .025f, .94f);
                Image arrow = enemyArrows[i] = Icon(cue, "Direction", Vector2.one * 22f, AarisHudGlyphs.VehicleChevrons);
                arrow.color = AttackerInk;
                SetPosition(arrow.rectTransform, new Vector2(-47f, 0f));
                Text name = Label(cue, "Enemy", Vector2.one * .5f, new Vector2(62f, 25f), new Vector2(-4f, 0f), 16);
                name.color = new Color(1f, .32f, .32f);
                name.fontStyle = FontStyle.Bold;
                name.text = "ENEMY";
                enemyRanges[i] = Label(cue, "Range or gunfire", Vector2.one * .5f,
                    new Vector2(36f, 22f), new Vector2(43f, 0f), 13);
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

            // Most recent shots remain eligible even if the radar is full.
            // Reuse their slot IDs. No roster scan, sorting or scene search.
            float now = Time.time;
            for (int i = 0; i < sounds.ShotSlots && used < enemyCues.Length; i++)
            {
                AarisTacticalSoundEvent sound = sounds.ShotAt(i);
                if (sound.ExpiresAt <= now) break;
                if ((sound.Position - listener).sqrMagnitude > sound.Range * sound.Range ||
                    !director.TryGetSeparateShooter(sound.SourceId, out var bot)) continue;
                bool live = VisibleShooter(view, listener, bot, sound.Range, out Vector3 feet);
                PlaceEnemyCue(used++, view, listener, live ? feet : sound.Position, heading, live);
            }
            SetActive(enemyLayer.gameObject, used > 0);
            for (int i = 0; i < enemyCues.Length; i++)
                SetActive(enemyCues[i].gameObject, i < used);
        }

        // A rival can be firing at a different bot. A loaded body alone is
        // insufficient evidence of visibility. Test at most two on-screen
        // sources and never reveal a moving position through a wall.
        private static bool VisibleShooter(Camera view, Vector3 listener, AarisOfflineRival bot,
            float range, out Vector3 feet)
        {
            feet = default;
            if (!bot.HasVisibleBody) return false;
            Transform actor = bot.transform;
            Vector3 position = actor.position;
            if ((position - listener).sqrMagnitude > range * range) return false;
            Vector3 chest = position + Vector3.up;
            Vector3 screen = view.WorldToViewportPoint(chest);
            if (screen.z <= view.nearClipPlane || screen.x < 0f || screen.x > 1f ||
                screen.y < 0f || screen.y > 1f) return false;
            if (Physics.Linecast(view.transform.position, chest, out RaycastHit hit,
                Physics.DefaultRaycastLayers & ~(1 << 8), QueryTriggerInteraction.Ignore) &&
                !hit.transform.IsChildOf(actor)) return false;
            feet = position;
            return true;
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
            Vector2 target = default;
            bool projected = false;
            if (live)
            {
                // Only project in front of the lens. Rear projection mirrors
                // left and right. Keep the sight and the actor's head clear.
                Vector3 screen = view.WorldToScreenPoint(source + Vector3.up * 2f);
                if (screen.z > view.nearClipPlane &&
                    RectTransformUtility.ScreenPointToLocalPointInRectangle(safeRoot, screen, null, out Vector2 head))
                {
                    Vector2 delta = head - huntReticle;
                    target = head;
                    projected = true;
                    if (Mathf.Abs(delta.x) <= limit.x && Mathf.Abs(delta.y) <= limit.y)
                    {
                        float labelY = Mathf.Max(delta.y + 28f, 68f);
                        if (delta.y < -88f) labelY = delta.y + 28f;
                        at = new Vector2(delta.x, labelY);
                    }
                    else
                    {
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
            // Recompute after separation so overlapping labels still point
            // at their own actor. Rear bearings never use mirrored projection.
            at.x = Mathf.Clamp(at.x, -limit.x, limit.x);
            at.y = Mathf.Clamp(at.y, -limit.y, limit.y);
            if (projected && (target - at).sqrMagnitude > 1f) direction = target - at;
            SetPosition(enemyCues[index], at);
            SetHeading(enemyArrows[index], Mathf.Atan2(direction.x, direction.y) * Mathf.Rad2Deg);
            string detail = live ? HuntMetres[Mathf.Clamp(Mathf.RoundToInt(Vector3.Distance(listener, source)),
                0, HuntMetres.Length - 1)] : "FIRE";
            if (enemyRanges[index].text != detail) enemyRanges[index].text = detail;
        }

        internal static Vector2 SeparateEnemyCues(Vector2 at, Vector2 first, Vector2 centre)
        {
            if (Mathf.Abs(first.x - at.x) < 128f && Mathf.Abs(first.y - at.y) < 32f)
                at.y = first.y + (first.y >= centre.y ? -32f : 32f);
            return at;
        }
    }
}
