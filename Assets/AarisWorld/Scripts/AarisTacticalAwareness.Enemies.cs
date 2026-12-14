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
        private struct EnemySightSample
        {
            internal AarisOfflineRival Rival;
            internal Camera View;
            internal Vector3 Eye, Feet;
            internal bool Visible;
        }
        private readonly EnemySightSample[] enemySight = new EnemySightSample[2];
        private float nextEnemySightAt;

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
                backing.color = new Color(.30f, .012f, .025f, .96f);
                Image arrow = enemyArrows[i] = Icon(cue, "Direction", Vector2.one * 22f, AarisHudGlyphs.VehicleChevrons);
                arrow.color = AttackerInk;
                SetPosition(arrow.rectTransform, new Vector2(-47f, 0f));
                Text name = Label(cue, "Enemy", Vector2.one * .5f, new Vector2(62f, 25f), new Vector2(-4f, 0f), 16);
                name.color = new Color(1f, .44f, .40f);
                name.fontStyle = FontStyle.Bold;
                name.text = "ENEMY";
                enemyRanges[i] = Label(cue, "Range or gunfire", Vector2.one * .5f,
                    new Vector2(36f, 22f), new Vector2(43f, 0f), 13);
                enemyRanges[i].text = "FIRE";
            }
        }

        // Keep both kinds of enemy label in the play area between the
        // thumb controls. The compass and minimap keep their full spans.
        private static Vector2 EnemyLimits(Rect area) =>
            new Vector2(Mathf.Max(76f, area.width * .5f - 240f),
                Mathf.Max(68f, area.height * .5f - 148f));

        private static Vector2 ClearActionButtons(Vector2 point, Rect area)
        {
            float half = area.width * .5f;
            // The left healing pad and right utility column reach farther
            // into the play area than the primary fire buttons.
            if (point.x < 0f && point.y < 225f - area.height * .5f)
                point.x = Mathf.Max(point.x, Mathf.Min(-72f, 345f - half));
            if (point.x > 0f && point.y < 119f && point.y > -105f)
            {
                // Include the 62-unit half-width of the plate and the
                // full left edge of the grenade pad, even at 16:9.
                point.x = Mathf.Min(point.x, Mathf.Max(24f, half - 442f));
                if (half < 456f) point.y = -118f;
                else if (point.x < 90f && Mathf.Abs(point.y) < 74f)
                    point.y = point.y < 0f ? -74f : 74f;
            }
            return point;
        }

        private void HideEnemyCues()
        {
            if (enemyLayer != null) SetActive(enemyLayer.gameObject, false);
            // A pause, map, death or new match must not reuse old visibility.
            for (int i = 0; i < enemySight.Length; i++) enemySight[i] = default;
            nextEnemySightAt = 0f;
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
            // The whole shortlist shares one deadline. A rapid sequence of
            // different shooters cannot turn this into per-frame physics.
            bool sampleSight = now >= nextEnemySightAt;
            if (sampleSight) nextEnemySightAt = now + HudInterval;
            for (int i = 0; i < sounds.ShotSlots && used < enemyCues.Length; i++)
            {
                AarisTacticalSoundEvent sound = sounds.ShotAt(i);
                if (sound.ExpiresAt <= now) break;
                if ((sound.Position - listener).sqrMagnitude > sound.Range * sound.Range ||
                    !director.TryGetSeparateShooter(sound.SourceId, out var bot)) continue;
                bool live = VisibleShooter(used, sampleSight, view, listener, bot,
                    director, sound.Range, out Vector3 feet);
                PlaceEnemyCue(used++, view, listener, live ? feet : sound.Position, heading, live);
            }
            SetActive(enemyLayer.gameObject, used > 0);
            for (int i = 0; i < enemyCues.Length; i++)
                SetActive(enemyCues[i].gameObject, i < used);
        }

        // A rival can be firing at a different bot. A loaded body alone is
        // insufficient evidence of visibility. Test at most two on-screen
        // sources per HUD sample. Camera/actor motion still updates the label
        // every rendered frame; the expensive sight checks stay at HUD cadence.
        private bool VisibleShooter(int slot, bool sampleSight, Camera view, Vector3 listener,
            AarisOfflineRival bot, AarisOfflineBRDirector director, float range, out Vector3 feet)
        {
            feet = default;
            ref EnemySightSample sample = ref enemySight[slot];
            if (sample.Rival != bot || sample.View != view)
            {
                sample = default;
                sample.Rival = bot;
                sample.View = view;
            }
            if (!bot.HasVisibleBody) { sample.Visible = false; return false; }
            Transform actor = bot.transform;
            Vector3 position = actor.position;
            if ((position - listener).sqrMagnitude > range * range)
            { sample.Visible = false; return false; }
            Vector3 chest = position + Vector3.up;
            Vector3 screen = view.WorldToViewportPoint(chest);
            if (screen.z <= view.nearClipPlane || screen.x < 0f || screen.x > 1f ||
                screen.y < 0f || screen.y > 1f)
            { sample.Visible = false; return false; }
            Vector3 eye = view.transform.position;
            if (sampleSight)
            {
                sample.Visible = HasShooterSight(eye, chest, actor, director);
                sample.Eye = eye;
                sample.Feet = position;
            }
            else if ((eye - sample.Eye).sqrMagnitude > 4f ||
                (position - sample.Feet).sqrMagnitude > 4f)
            {
                // Camera cuts, teleports or unusually fast travel lose live
                // tracking until checked. Keep the last heard FIRE bearing.
                sample.Visible = false;
            }
            if (!sample.Visible) return false;
            feet = position;
            return true;
        }

        private static bool HasShooterSight(Vector3 eye, Vector3 chest, Transform actor,
            AarisOfflineBRDirector director)
        {
            if (Physics.Linecast(eye, chest, out RaycastHit hit,
                Physics.DefaultRaycastLayers & ~(1 << 8), QueryTriggerInteraction.Ignore) &&
                !hit.transform.IsChildOf(actor)) return false;
            Vector3 path = chest - eye;
            float distance = path.magnitude;
            // Android streams distant building colliders out of PhysX. Their
            // indexed geometry, including pending nearby activation, must
            // still block a live cue. This query does not wake any collider.
            return distance > .001f &&
                !director.TryRivalCoverDistance(new Ray(eye, path / distance), distance, out _);
        }

        private void PlaceEnemyCue(int index, Camera view, Vector3 listener, Vector3 source,
            float heading, bool live)
        {
            float bearing = RelativeBearing(listener, source, heading);
            float radians = bearing * Mathf.Deg2Rad;
            Vector2 direction = new Vector2(Mathf.Sin(radians), Mathf.Cos(radians));
            Rect area = safeRoot.rect;
            Vector2 limit = EnemyLimits(area);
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
            at = ClearActionButtons(at + huntReticle, area);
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
