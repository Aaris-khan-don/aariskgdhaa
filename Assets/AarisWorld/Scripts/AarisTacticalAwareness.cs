using System;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    /// <summary>Camera-relative sound memory and confirmed combat feedback.</summary>
    [DisallowMultipleComponent, DefaultExecutionOrder(950)]
    public sealed partial class AarisTacticalAwareness : MonoBehaviour
    {
        private const int SoundDisplayCount = 6, EdgeDisplayCount = 3, DamageDisplayCount = 4;
        private const float HudInterval = 1f / 12f, RadarRadius = 53f;
        private const float DamageFlashSeconds = .8f;
        private static readonly ProfilerMarker PublishMarker = new ProfilerMarker("Aaris.TacticalSound.Publish");
        private static readonly ProfilerMarker TickMarker = new ProfilerMarker("Aaris.TacticalHUD.Tick");
        private static AarisTacticalAwareness instance;
        private readonly AarisTacticalSoundQueue sounds = new AarisTacticalSoundQueue();
        private readonly AarisTacticalSoundEvent[] visibleSounds = new AarisTacticalSoundEvent[SoundDisplayCount];
        private readonly Image[] radarSounds = new Image[SoundDisplayCount];
        private readonly Image[] edgeSounds = new Image[EdgeDisplayCount];
        private readonly Image[] edgeDirections = new Image[EdgeDisplayCount];
        private readonly Text[] edgeLabels = new Text[EdgeDisplayCount];
        private readonly Text[] compassTicks = new Text[7];
        private readonly AarisTacticalArcGraphic[] damageArcs = new AarisTacticalArcGraphic[DamageDisplayCount];
        private readonly Vector3[] damageOrigins = new Vector3[DamageDisplayCount];
        private readonly float[] damageUntil = new float[DamageDisplayCount];
        private bool damagePending;
        private readonly Text[] feedKillers = new Text[3], feedVictims = new Text[3], feedKinds = new Text[3];
        private readonly RectTransform[] feedRows = new RectTransform[3];
        private readonly float[] feedUntil = new float[3];
        private AarisThirdPersonPlayer motor;
        private AarisOfflineHealth health;
        private AarisOfflineDrop drop;
        private AarisOfflineMatchEnd matchEnd;
        private Canvas canvas;
        private Canvas radarCanvas;
        private Canvas bearingCanvas;
        private GraphicRaycaster awarenessRaycaster, radarRaycaster;
        private RectTransform safeRoot, compassRoot, radarRoot;
        private AarisTacticalMinimap minimap;
        private Text aliveValue, killsValue;
        private static readonly string[] ScoreDigits = BuildScoreDigits();
        private Image bountyMarker, airdropMarker, radarBounty, radarAirdrop;
        private Text bountyMarkerLabel, airdropMarkerLabel;
        private RectTransform huntGuide;
        private Image huntArrow;
        private Text huntDistance;
        private RectTransform huntCaption;
        private Vector2 huntReticle;
        private bool guideBelow, distanceBelow;
        private int guidedNumber;
        private float guideStartedAt;
        private Text headingLabel, headshotLabel, eliminationLabel, eliminationCount;
        private RectTransform eliminationBadge;
        private Image eliminationIcon;
        private CanvasGroup eliminationGroup;
        private Sprite eliminationSymbol, headshotSymbol;
        private float eliminationStartedAt;
        private AarisTacticalArcGraphic environmentDamage;
        private Vector3 bountyPosition, airdropPosition;
        private bool hasBounty, hasAirdrop, hasSafeArea;
        private bool compassMarkersSeparated;
        private bool bountyLabelRight, airdropLabelRight;
        private Rect previousSafeArea;
        private Vector2 previousScreen;
        private float nextHudAt, nextSoundAt, nextSafeAreaAt, nextComponentRefreshAt;
        private float compassSafeWidth = -1f, compassPixelsPerDegree = 1.9f;
        private float compassLabelSideDeadband;
        private float headshotUntil, eliminationUntil, environmentDamageUntil;
        private int shownMetres = -1;
        private static readonly Color HuntInk = new Color(1f, .32f, .11f);

        // Only the capture HUD and explicit Editor cue probes use these tables.
        // Keep initialization precise so booting the compact radar never formats
        // thousands of strings. Detailed captures still warm them before combat.
        private static class DetailedLabels
        {
            static DetailedLabels() { }
            internal static void Warm() { }
            internal static readonly string[] Headings = BuildHeadings();
            internal static readonly string[] Bearings = { "N", "30", "60", "E", "120", "150", "S", "210", "240", "W", "300", "330" };
            internal static readonly string[] RivalLabels = BuildRivalLabels();
            internal static readonly string[] EliminationCounts = BuildEliminationCounts();
            internal static readonly string[] SoundDistanceLabels = BuildSoundDistanceLabels();
            internal static readonly string[] HuntMetres = BuildHuntMetres();
        }

        private static string[] HuntMetres => DetailedLabels.HuntMetres;

        private static string[] BuildHuntMetres()
        {
            // Entire 2 km square including the diagonal and terrain relief.
            var labels = new string[3001];
            for (int i = 0; i < labels.Length; i++) labels[i] = i.ToString() + "m";
            return labels;
        }

        private int damageCursor, feedCursor, playerEliminations, visibleSoundCount;

        public static bool IsVisible => instance != null && instance.isActiveAndEnabled &&
            instance.canvas != null && instance.canvas.enabled;
        public static int LiveSoundCount => instance != null ? instance.sounds.Count : 0;
        public static int VisibleSoundCount => instance != null ? instance.visibleSoundCount : 0;
        public static int PlayerEliminations => instance != null ? instance.playerEliminations : 0;
        internal static bool IsLocalActor(GameObject actor) => instance != null && actor == instance.gameObject;
        public static int ActiveDamageArcs
        {
            get
            {
                if (instance == null) return 0;
                int count = instance.environmentDamageUntil > Time.time ? 1 : 0;
                for (int i = 0; i < DamageDisplayCount; i++)
                    if (instance.damageUntil[i] > Time.time) count++;
                return count;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot() => EnsureForPlayer(FindFirstObjectByType<AarisThirdPersonPlayer>());

        internal static void EnsureForPlayer(AarisThirdPersonPlayer player)
        {
            if (player == null || player.GetComponent<AarisTacticalAwareness>() != null) return;
            if (player.GetComponent<AarisOfflineHealth>() == null)
                player.gameObject.AddComponent<AarisOfflineHealth>();
            player.gameObject.AddComponent<AarisTacticalAwareness>();
        }

        private void Awake()
        {
            if (instance != null && instance != this) { enabled = false; return; }
            instance = this;
            motor = GetComponent<AarisThirdPersonPlayer>();
            drop = GetComponent<AarisOfflineDrop>();
            matchEnd = GetComponent<AarisOfflineMatchEnd>();
            Build();
            ResetForNewMatch();
            if (!AarisMobileHudStyle.DetailedHud)
            {
                canvas.gameObject.SetActive(true);
                // Read the restored CanvasScaler scale for off-centre cutouts.
                RefreshSafeArea();
            }
            BindHealth();
        }

        private void BindHealth()
        {
            AarisOfflineHealth candidate = GetComponent<AarisOfflineHealth>();
            if (candidate == health) return;
            if (health != null) health.DamageReceived -= Damaged;
            health = candidate;
            if (health != null) health.DamageReceived += Damaged;
        }

        public static bool PublishSound(AarisTacticalSoundKind kind, Vector3 position,
            int sourceId = 0, bool local = false)
        {
            AarisTacticalAwareness hud = instance;
            if (hud == null || !hud.isActiveAndEnabled || Time.timeScale <= 0f ||
                (hud.health != null && hud.health.IsDead) ||
                (hud.matchEnd != null && hud.matchEnd.IsFinished)) return false;
            using (PublishMarker.Auto())
                return hud.sounds.TryPush(kind, position, hud.transform.position, sourceId,
                    local || sourceId == hud.gameObject.GetInstanceID(), Time.time);
        }

        internal static void WakeBountyDisplay()
        {
            if (instance != null) instance.nextHudAt = 0f;
        }

#if UNITY_EDITOR
        // Existing compass layout QA injects edge bearings on a synthetic HUD.
        private bool fixtureBounty = false;
#endif
        private void ReadBounty()
        {
#if UNITY_EDITOR
            if (fixtureBounty) return;
#endif
            var director = AarisOfflineBRDirector.ForPlayer(transform);
            int number = 0;
            hasBounty = director != null && director.TryGetBounty(out bountyPosition, out number);
            if (hasBounty && number != guidedNumber)
            {
                guideStartedAt = Time.time;
                guideBelow = distanceBelow = false;
            }
            guidedNumber = hasBounty ? number : 0;
        }


        public static void PublishAirdrop(Vector3 position, bool active)
        {
            if (instance == null) return;
            instance.hasAirdrop = active && AarisTacticalSoundQueue.Finite(position);
            if (instance.hasAirdrop) instance.airdropPosition = position;
        }

        public static void NotifyHit(GameObject owner, bool headshot)
        {
            if (!headshot || instance == null || owner != instance.gameObject ||
                !instance.isActiveAndEnabled || !AarisMobileHudStyle.DetailedHud) return;
            instance.headshotUntil = Time.time + .65f;
            if (instance.eliminationUntil <= Time.time)
                SetActive(instance.headshotLabel.gameObject, true);
        }

        // Called by the authoritative director after actual zero HP, never
        // inferred from aim lock, a damage number or a virtual combat estimate.
        public static bool NotifyElimination(GameObject killer, GameObject victim, bool headshot)
        {
            AarisTacticalAwareness hud = instance;
            if (hud == null || !hud.isActiveAndEnabled || victim == null || Time.timeScale <= 0f ||
                (hud.matchEnd != null && hud.matchEnd.IsFinished)) return false;
            AarisMobileStreamingFrameGate.MarkActivity(AarisMobileStreamingFrameGate.FrameActivity.Kill);
            bool localKill = killer != null &&
                (killer == hud.gameObject || killer.transform.IsChildOf(hud.transform));
            if (localKill)
            {
                hud.playerEliminations = Mathf.Min(100, hud.playerEliminations + 1);
                AarisAudioDirector.PlayerElimination(hud.playerEliminations == 1, hud.transform.position);
            }
            if (!AarisMobileHudStyle.DetailedHud) return true;
            int row = hud.feedCursor++ % hud.feedRows.Length;
            hud.feedKillers[row].text = hud.ActorLabel(killer);
            hud.feedVictims[row].text = hud.ActorLabel(victim);
            hud.feedKinds[row].text = headshot ? "HS" : ">";
            Color ink = localKill ? new Color(1f, .86f, .38f, 1f) : new Color(.83f, .88f, .92f, .92f);
            hud.feedKillers[row].color = hud.feedVictims[row].color = ink;
            hud.feedUntil[row] = Time.time + 5f;
            SetActive(hud.feedRows[row].gameObject, true);
            if (localKill)
            {
                hud.eliminationLabel.text = headshot ? "HEADSHOT" : "ELIMINATED";
                Color accent = headshot ? new Color(1f, .08f, .065f) : new Color(1f, .86f, .38f);
                hud.eliminationLabel.color = hud.eliminationIcon.color = accent;
                hud.eliminationIcon.sprite = headshot ? hud.headshotSymbol : hud.eliminationSymbol;
                hud.eliminationCount.text = DetailedLabels.EliminationCounts[hud.playerEliminations];
                hud.eliminationStartedAt = Time.time;
                hud.eliminationUntil = Time.time + 1.65f;
                hud.eliminationGroup.alpha = 1f;
                hud.eliminationBadge.localScale = Vector3.one * .86f;
                SetActive(hud.headshotLabel.gameObject, false);
                SetActive(hud.eliminationBadge.gameObject, true);
            }
            return true;
        }

        private string ActorLabel(GameObject actor)
        {
            if (actor == null) return "WORLD";
            if (actor == gameObject || actor.transform.IsChildOf(transform)) return "YOU";
            if (actor.TryGetComponent<AarisOfflineRival>(out var rival))
                return DetailedLabels.RivalLabels[Mathf.Clamp(rival.SpatialSlot, 0, DetailedLabels.RivalLabels.Length - 1)];
            return "RIVAL";
        }

        private void Damaged(AarisOfflineHealth receiver, AarisDamageNotice notice)
        {
            if (receiver != health || notice.Amount <= 0f) return;
            if (notice.HasDirection)
            {
                int slot = damageCursor++ % DamageDisplayCount;
                damageOrigins[slot] = notice.Origin;
                damageUntil[slot] = Time.time + DamageFlashSeconds;
            }
            else
            {
                environmentDamageUntil = Time.time + DamageFlashSeconds;
            }
            damagePending = true;
            // A bullet while the HUD is visible need not refresh the whole
            // map. The four pooled indicators follow the camera separately.
            if (!canvas.enabled || receiver.IsDead) nextHudAt = 0f;
        }

        public static void ResetForNewMatch()
        {
            if (instance == null) return;
            instance.ClearTransient();
            instance.ClearMapState();
            instance.playerEliminations = 0;
            instance.hasBounty = instance.hasAirdrop = false;
            instance.shownMetres = -1;
            instance.guidedNumber = 0;
            instance.bountyPosition = instance.airdropPosition = Vector3.zero;
            instance.nextHudAt = instance.nextComponentRefreshAt = 0f;
        }

        private void ClearTransient()
        {
            sounds.ResetForNewMatch();
            Array.Clear(visibleSounds, 0, visibleSounds.Length);
            Array.Clear(damageUntil, 0, damageUntil.Length);
            Array.Clear(damageOrigins, 0, damageOrigins.Length);
            damagePending = false;
            Array.Clear(feedUntil, 0, feedUntil.Length);
            damageCursor = feedCursor = visibleSoundCount = 0;
            nextSoundAt = 0f;
            headshotUntil = eliminationUntil = environmentDamageUntil = 0f;
            compassMarkersSeparated = false;
            bountyLabelRight = airdropLabelRight = false;
            if (canvas == null) return;
            for (int i = 0; i < SoundDisplayCount; i++) SetActive(radarSounds[i].gameObject, false);
            for (int i = 0; i < DamageDisplayCount; i++) SetActive(damageArcs[i].gameObject, false);
            SetActive(environmentDamage.gameObject, false);
            SetActive(radarBounty.gameObject, false); SetActive(radarAirdrop.gameObject, false);
            HideEnemyCues();
            if (!AarisMobileHudStyle.DetailedHud) return;
            for (int i = 0; i < EdgeDisplayCount; i++) SetActive(edgeSounds[i].gameObject, false);
            for (int i = 0; i < feedRows.Length; i++) SetActive(feedRows[i].gameObject, false);
            SetActive(headshotLabel.gameObject, false);
            SetActive(eliminationBadge.gameObject, false);
            SetActive(huntGuide.gameObject, false);
            SetActive(bountyMarker.gameObject, false); SetActive(airdropMarker.gameObject, false);
        }

        private void LateUpdate()
        {
            if (canvas == null) return;
            // The small combat canvas animates at display cadence. Confirmed
            // hits no longer wake compass/map/sound scans on every bullet.
            bool detailed = AarisMobileHudStyle.DetailedHud;
            if (detailed) AnimateEliminationBadge();
            if (damagePending && canvas.enabled && Time.timeScale > 0f)
                DrawDamage(CameraHeading(), Time.time, detailed);
            // Follow the actor at render cadence without waking the vehicle,
            // sound, compass tick or inventory paths between HUD samples.
            if (detailed && Time.unscaledTime < nextHudAt && canvas.enabled && Time.timeScale > 0f)
            {
                bool hadBounty = hasBounty;
                ReadBounty();
                float heading = CameraHeading();
                DrawEnemyCues(heading);
                if (hasBounty || hadBounty) DrawMarkers(heading);
            }
            if (Time.unscaledTime < nextHudAt) return;
            nextHudAt = Time.unscaledTime + HudInterval;
            using (TickMarker.Auto())
            {
                if (Time.unscaledTime >= nextComponentRefreshAt)
                {
                    nextComponentRefreshAt = Time.unscaledTime + 1f;
                    if (drop == null) drop = GetComponent<AarisOfflineDrop>();
                    if (matchEnd == null) matchEnd = GetComponent<AarisOfflineMatchEnd>();
                    if (health == null) BindHealth();
                    if (panelVehicle == null) panelVehicle = GetComponent<AarisVehicleSession>();
                }
                bool show = Time.timeScale > 0f && (health == null || !health.IsDead) &&
                    (matchEnd == null || !matchEnd.IsFinished) && (drop == null || drop.HasLanded);
                bool justShown = show && !canvas.enabled;
                SetBaseVisibility(show);
                if (!show)
                {
                    // A player can leave a live flight before the ground HUD
                    // becomes visible. Only the confirmation owns input then.
                    if (openPanel == Panel.Leave && CanOpenPanel(Panel.Leave)) RefreshSafeArea();
                    else SetPanel(Panel.None);
                    return;
                }
                RefreshSafeArea();
                if (detailed) RefreshCompassLayout();
                float heading = CameraHeading();
                ReadBounty();
                float now = Time.time;
                if (justShown && damagePending) DrawDamage(heading, now, detailed);
                if (detailed) DrawCompass(heading);
                RefreshScore();
                minimap.SetView(transform.position, heading);
                if (Time.unscaledTime >= nextSoundAt)
                {
                    nextSoundAt = Time.unscaledTime + HudInterval;
                    // Keep the poll cadence while quiet. A drained queue can
                    // still have icons from the previous sample to retire.
                    if (sounds.Count != 0 || visibleSoundCount != 0)
                        DrawSounds(heading, now);
                }
                else if (visibleSoundCount > 0)
                {
                    // A bounty change or panel transition can turn the map
                    // before the next poll. Reproject only the sampled cues.
                    DrawSampledSounds(transform.position, heading, now, detailed, cached: true);
                }
                // Resolve the live overview size before projecting a pin on
                // the first frame after opening or rotating the map.
                DrawMaps(heading);
                if (!detailed)
                {
                    PlaceMini(radarBounty, hasBounty, bountyPosition, true);
                    PlaceMini(radarAirdrop, hasAirdrop, airdropPosition, true);
                    PlaceOverview(overviewBounty, openPanel == Panel.Map && minimap.HasTerrain && hasBounty, bountyPosition);
                    return;
                }
                DrawEnemyCues(heading);
                DrawMarkers(heading);
                SetActive(headshotLabel.gameObject, headshotUntil > now && eliminationUntil <= now);
                SetActive(eliminationBadge.gameObject, eliminationUntil > now);
                for (int i = 0; i < feedRows.Length; i++)
                    SetActive(feedRows[i].gameObject, feedUntil[i] > now);
            }
        }

        private void DrawDamage(float heading, float now, bool detailed)
        {
            Vector3 listener = transform.position;
            damagePending = false;
            for (int i = 0; i < DamageDisplayCount; i++)
            {
                bool visible = damageUntil[i] > now;
                var arc = damageArcs[i];
                SetActive(arc.gameObject, visible);
                if (!visible) continue;
                damagePending = true;
                arc.rectTransform.localRotation = Quaternion.Euler(0f, 0f,
                    -RelativeBearing(listener, damageOrigins[i], heading));
                arc.canvasRenderer.SetAlpha(Mathf.Clamp01((damageUntil[i] - now) / .65f));
            }
            // Self/environmental damage has no shooter. Keep the optional
            // diagnostic ring out of the compact mobile sight picture.
            bool environmentVisible = detailed && environmentDamageUntil > now;
            SetActive(environmentDamage.gameObject, environmentVisible);
            if (environmentVisible)
            {
                damagePending = true;
                environmentDamage.canvasRenderer.SetAlpha(
                    Mathf.Clamp01((environmentDamageUntil - now) / DamageFlashSeconds) * .85f);
            }
        }

        private void AnimateEliminationBadge()
        {
            if (eliminationBadge == null || !eliminationBadge.gameObject.activeSelf ||
                Time.timeScale <= 0f) return;
            float age = Time.time - eliminationStartedAt;
            float scale = age < .075f ? Mathf.Lerp(.86f, 1.08f, age / .075f) :
                Mathf.Lerp(1.08f, 1f, Mathf.Clamp01((age - .075f) / .14f));
            Vector3 size = Vector3.one * scale;
            if (eliminationBadge.localScale != size) eliminationBadge.localScale = size;
            float alpha = 1f - Mathf.Clamp01((age - 1.26f) / .39f);
            if (eliminationGroup.alpha != alpha) eliminationGroup.alpha = alpha;
            if (Time.time >= eliminationUntil) SetActive(eliminationBadge.gameObject, false);
        }

        internal static float RelativeBearing(Vector3 listener, Vector3 source, float heading)
        {
            Vector3 delta = source - listener;
            return Mathf.DeltaAngle(heading, Mathf.Atan2(delta.x, delta.z) * Mathf.Rad2Deg);
        }

        private void DrawCompass(float heading)
        {
            string value = DetailedLabels.Headings[Mathf.RoundToInt(heading) % 360];
            if (headingLabel.text != value) headingLabel.text = value;
            int middle = Mathf.RoundToInt(heading / 30f);
            for (int i = 0; i < compassTicks.Length; i++)
            {
                int bearing = ((middle + i - 3) % 12 + 12) % 12;
                Text label = compassTicks[i];
                if (label.text != DetailedLabels.Bearings[bearing]) label.text = DetailedLabels.Bearings[bearing];
                float offset = Mathf.DeltaAngle(heading, bearing * 30f);
                SetActive(label.gameObject, Mathf.Abs(offset) <= 91f);
                SetPosition(label.rectTransform, new Vector2(offset * compassPixelsPerDegree, -22f));
            }
        }

        private void DrawSounds(float heading, float now)
        {
            Vector3 listener = transform.position;
            bool detailed = AarisMobileHudStyle.DetailedHud;
            visibleSoundCount = sounds.CopyVisible(listener, now, visibleSounds, includeGunfire: detailed);
            DrawSampledSounds(listener, heading, now, detailed, cached: false);
        }

        private void DrawSampledSounds(Vector3 listener, float heading, float now, bool detailed, bool cached)
        {
            Vector2 safeSize = detailed ? safeRoot.rect.size : Vector2.zero;
            int slots = cached ? visibleSoundCount : SoundDisplayCount;
            for (int i = 0; i < slots; i++)
            {
                bool visible = i < visibleSoundCount;
                AarisTacticalSoundEvent sound = visibleSounds[i];
                if (visible && cached)
                    visible = sound.ExpiresAt > now &&
                        (sound.Position - listener).sqrMagnitude <= sound.Range * sound.Range;
                if (!visible) SetActive(radarSounds[i].gameObject, false);
                if (detailed && i < EdgeDisplayCount) SetActive(edgeSounds[i].gameObject, visible);
                if (!visible) continue;
                Vector3 delta = sound.Position - listener;
                delta.y = 0f;
                float distance = delta.magnitude;
                Image radar = radarSounds[i];
                Sprite sprite = SoundSprite(sound.Kind);
                if (radar.sprite != sprite) radar.sprite = sprite;
                float fade = Mathf.Clamp01((sound.ExpiresAt - now) / .3f);
                Color color = SoundColor(sound.Kind); color.a *= fade;
                radar.color = color;
                float size = Mathf.Lerp(18f, 11f, Mathf.Clamp01(distance / sound.Range));
                Vector2 dimensions = new Vector2(size, size);
                if (radar.rectTransform.sizeDelta != dimensions) radar.rectTransform.sizeDelta = dimensions;
                PlaceMini(radar, true, sound.Position);
                if (!detailed || i >= EdgeDisplayCount) continue;
                float angle = RelativeBearing(listener, sound.Position, heading) * Mathf.Deg2Rad;
                Image edge = edgeSounds[i];
                if (edge.sprite != sprite) edge.sprite = sprite;
                edge.color = color;
                // The top-edge cue strip stays outside the touch controls.
                // Its arrow, not its slot, conveys the full camera-relative
                // bearing; the radar retains exact relative sound positions.
                SetPosition(edge.rectTransform, new Vector2(Mathf.Max(390f, safeSize.x * .5f - 40f) + i * 66f, -106f));
                edgeDirections[i].rectTransform.localRotation = Quaternion.Euler(0f, 0f, -angle * Mathf.Rad2Deg);
                edgeDirections[i].color = color;
                int metres = Mathf.Clamp(Mathf.RoundToInt(Vector3.Distance(listener, sound.Position)), 0, 180);
                string description = DetailedLabels.SoundDistanceLabels[(int)sound.Kind * 181 + metres];
                if (edgeLabels[i].text != description) edgeLabels[i].text = description;
                edgeLabels[i].color = color;
            }
        }

        private float CameraHeading()
        {
            Camera camera = motor != null ? motor.AimCamera : null;
            Vector3 forward = camera != null ? camera.transform.forward : transform.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < .0001f) forward = transform.forward;
            return Mathf.Repeat(Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg, 360f);
        }

        private void DrawMarkers(float heading)
        {
            bool wasSeparated = compassMarkersSeparated;
            float bountyBearing = hasBounty ? RelativeBearing(transform.position, bountyPosition, heading) : 0f;
            float dropBearing = hasAirdrop ? RelativeBearing(transform.position, airdropPosition, heading) : 0f;
            float separation = Mathf.Abs(Mathf.Clamp(bountyBearing, -89f, 89f) -
                Mathf.Clamp(dropBearing, -89f, 89f)) * compassPixelsPerDegree;
            // Compare displayed positions: two different rear bearings may
            // clamp to the same edge. Hysteresis prevents label-row flicker.
            compassMarkersSeparated = hasBounty && hasAirdrop &&
                separation < (compassMarkersSeparated ? 62f : 54f);
            if (!compassMarkersSeparated) bountyLabelRight = airdropLabelRight = false;
            else if (!wasSeparated)
            {
                bountyLabelRight = bountyBearing < 0f;
                airdropLabelRight = dropBearing < 0f;
            }
            DrawMarker(bountyMarker, radarBounty, bountyMarkerLabel, bountyPosition, hasBounty, bountyBearing, false, ref bountyLabelRight);
            DrawMarker(airdropMarker, radarAirdrop, airdropMarkerLabel, airdropPosition, hasAirdrop, dropBearing, true, ref airdropLabelRight);
            bool full = openPanel == Panel.Map && minimap.HasTerrain;
            PlaceOverview(overviewBounty, full && hasBounty, bountyPosition);
            DrawHuntGuide(bountyBearing);
            if (!hasBounty) return;
            int metres = Mathf.Clamp(Mathf.RoundToInt(Vector3.Distance(transform.position, bountyPosition)), 0, HuntMetres.Length - 1);
            if (metres != shownMetres)
            {
                shownMetres = metres;
                bountyMarkerLabel.text = HuntMetres[metres];
                SetText(huntDistance, HuntMetres[metres]);
            }
            float pulse = 1f + .18f * Mathf.Sin(Time.unscaledTime * 6.28f);
            radarBounty.rectTransform.localScale = Vector3.one * pulse;
            if (full) overviewBounty.rectTransform.localScale = Vector3.one * pulse;
        }

        // This orange guide follows one live map position, even behind cover.
        // It has no role in deciding whether the combat reticle can turn red.
        private void DrawHuntGuide(float bearing)
        {
            Camera view = motor != null ? motor.AimCamera : null;
            bool show = hasBounty && !bountyInEnemyCues && openPanel == Panel.None && view != null && view.isActiveAndEnabled;
            if (!show)
            {
                SetActive(huntGuide.gameObject, false);
                return;
            }

            Rect area = safeRoot.rect;
            Vector2 limit = EnemyLimits(area);
            Vector3 screen = view.WorldToScreenPoint(bountyPosition + Vector3.up * 2f);
            Vector2 position;
            Vector2 direction;
            if (screen.z <= view.nearClipPlane)
            {
                // Behind the camera a projected world point is mirrored.
                // Use the horizontal bearing instead, including straight back.
                float radians = bearing * Mathf.Deg2Rad;
                direction = new Vector2(Mathf.Sin(radians), Mathf.Cos(radians));
                position = direction / Mathf.Max(Mathf.Abs(direction.x) / limit.x,
                    Mathf.Abs(direction.y) / limit.y);
            }
            else
            {
                RectTransformUtility.ScreenPointToLocalPointInRectangle(safeRoot, screen, null, out Vector2 head);
                position = PlaceHuntGuide(head, huntReticle, limit, ref guideBelow);
                direction = head - position;
            }
            Vector2 unclamped = position;
            position = ClearActionButtons(position, area);
            if (screen.z > view.nearClipPlane) direction += unclamped - position;
            // Keep the persistent guide behind higher priority combat cues.
            // The orange map/compass pin remains available in a crowded fight.
            if (enemyLayer != null && enemyLayer.gameObject.activeSelf)
                for (int i = 0; i < enemyCues.Length; i++)
                {
                    var live = enemyCues[i];
                    if (live == null || !live.gameObject.activeSelf) continue;
                    Vector2 gap = live.anchoredPosition - position;
                    if (Mathf.Abs(gap.x) < 124f && Mathf.Abs(gap.y) < 56f)
                    {
                        SetActive(huntGuide.gameObject, false);
                        return;
                    }
                }
            SetActive(huntGuide.gameObject, true);
            SetPosition(huntGuide, position);
            SetHeading(huntArrow, direction.sqrMagnitude < .0001f ? 180f :
                Mathf.Atan2(direction.x, direction.y) * Mathf.Rad2Deg);
            // Put the metres behind the arrowhead, including at the top edge.
            distanceBelow = PlaceDistanceBelow(direction, distanceBelow);
            SetPosition(huntCaption, new Vector2(0f, distanceBelow ? -27f : 27f));
            // One brief accent when a different target is assigned. A moving
            // target or an unrelated kill must not continually restart it.
            float remaining = Mathf.Clamp01(1f - (Time.time - guideStartedAt) / .45f);
            Vector3 scale = Vector3.one * (1f + .4f * remaining * remaining);
            if (huntArrow.rectTransform.localScale != scale) huntArrow.rectTransform.localScale = scale;
        }

        internal static bool PlaceDistanceBelow(Vector2 direction, bool wasBelow)
        {
            // Hold the last side while the arrow is nearly horizontal.
            float threshold = .2f * Mathf.Abs(direction.x);
            if (direction.y > threshold) return true;
            if (direction.y < -threshold) return false;
            return wasBelow;
        }

        internal static Vector2 PlaceHuntGuide(Vector2 head, Vector2 centre, Vector2 limit, ref bool below)
        {
            // Walking bob must not bounce a marker across the sight line.
            if (head.y < centre.y - 54f) below = true;
            else if (head.y > centre.y - 30f) below = false;
            if (Mathf.Abs(head.x) > limit.x || Mathf.Abs(head.y) > limit.y)
            {
                // Intersect the line of sight with the first safe edge. Two
                // independent clamps bunch off-screen targets into corners.
                Vector2 delta = head - centre;
                float t = 1f;
                if (head.x > limit.x) t = (limit.x - centre.x) / delta.x;
                else if (head.x < -limit.x) t = (-limit.x - centre.x) / delta.x;
                if (head.y > limit.y) t = Mathf.Min(t, (limit.y - centre.y) / delta.y);
                else if (head.y < -limit.y) t = Mathf.Min(t, (-limit.y - centre.y) / delta.y);
                return centre + delta * t;
            }

            // Leave the central crosshair and the bot's head unobstructed.
            // The reticle is centred on the display, even with a side notch.
            float weight = 1f - Mathf.InverseLerp(62f, 104f, Mathf.Abs(head.x - centre.x));
            float above = head.y + 24f;
            float clear = below ? Mathf.Min(head.y - 24f, centre.y - 68f) :
                Mathf.Max(above, centre.y + 68f);
            float y = Mathf.Lerp(above, clear, weight);
            return new Vector2(head.x, Mathf.Clamp(y, -limit.y, limit.y));
        }

        private void DrawMarker(Image compass, Image radar, Text label, Vector3 position,
            bool active, float bearing, bool lowerLane, ref bool labelRight)
        {
            SetActive(compass.gameObject, active); SetActive(radar.gameObject, active);
            if (!active) return;
            float x = Mathf.Clamp(bearing, -89f, 89f) * compassPixelsPerDegree;
            float y = compassMarkersSeparated ? (lowerLane ? -62.5f : -43.5f) : -43f;
            SetPosition(compass.rectTransform, new Vector2(x, y));
            // A small centre deadband keeps text stable while the player aims
            // through a marker. Outside it, labels face inward toward heading.
            if (compassMarkersSeparated)
            {
                if (x < -compassLabelSideDeadband) labelRight = true;
                else if (x > compassLabelSideDeadband) labelRight = false;
            }
            SetPosition(label.rectTransform, compassMarkersSeparated ?
                new Vector2(labelRight ? 32f : -32f, 0f) : new Vector2(0f, -14f));
            PlaceMini(radar, true, position, true);
        }

        private static Sprite SoundSprite(AarisTacticalSoundKind kind) =>
            kind == AarisTacticalSoundKind.Footstep ? AarisHudGlyphs.Get(AarisHudGlyphs.Glyph.Sprint) :
            kind == AarisTacticalSoundKind.Gunfire ? AarisHudGlyphs.Get(AarisHudGlyphs.Glyph.Fire) : AarisHudGlyphs.VehicleChevrons;
        private static Color SoundColor(AarisTacticalSoundKind kind) =>
            kind == AarisTacticalSoundKind.Footstep ? new Color(1f, .77f, .20f, 1f) :
            kind == AarisTacticalSoundKind.Gunfire ? new Color(1f, .28f, .16f, 1f) : new Color(.24f, .85f, 1f, 1f);

        private void Build()
        {
            var root = new GameObject("Aaris Tactical Awareness", typeof(RectTransform), typeof(Canvas),
                typeof(CanvasScaler), typeof(GraphicRaycaster));
            if (root.scene != gameObject.scene && gameObject.scene.isLoaded)
                SceneManager.MoveGameObjectToScene(root, gameObject.scene);
            canvas = root.GetComponent<Canvas>();
            awarenessRaycaster = root.GetComponent<GraphicRaycaster>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay; canvas.sortingOrder = 187;
            CanvasScaler scaler = root.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(960f, 540f); scaler.matchWidthOrHeight = .5f;
            // Build the compact pool off-screen. ResetForNewMatch hides unused
            // cues before their graphics can register with the canvas. Keep
            // the detailed HUD active for its explicit text mesh warmup.
            if (!AarisMobileHudStyle.DetailedHud) root.SetActive(false);
            safeRoot = Rect(root.transform, "Tactical safe area", Vector2.zero, Vector2.zero, Vector2.zero);
            safeRoot.anchorMax = Vector2.one; safeRoot.offsetMin = safeRoot.offsetMax = Vector2.zero;
            if (AarisMobileHudStyle.DetailedHud) BuildDetailedCompass();
            radarRoot = Rect(safeRoot, "Sound radar 180 metres", new Vector2(0f, 1f), new Vector2(128f, 128f), new Vector2(77f, -76f));
            radarCanvas = radarRoot.gameObject.AddComponent<Canvas>();
            radarRaycaster = radarRoot.gameObject.AddComponent<GraphicRaycaster>();
            var mapBacking = AarisMobileHudStyle.Backing(radarRoot, "Minimap bezel", Vector2.one * .5f,
                Vector2.zero, Vector2.one * 126f, false, Color.white);
            mapBacking.raycastTarget = false;
            RectTransform relief = Rect(radarRoot, "Terrain minimap", new Vector2(.5f, .5f),
                Vector2.one * (RadarRadius * 2f), Vector2.zero);
            minimap = relief.gameObject.AddComponent<AarisTacticalMinimap>();
            minimap.raycastTarget = false;
            var radarBorder = Arc(radarRoot, "Radar ring", 360f, (RadarRadius + 4f) * 2f);
            radarBorder.color = new Color(.82f, .93f, .99f, .95f);
            radarBounty = HuntPin(radarRoot, 11f);
            radarAirdrop = Marker(radarRoot, "Drop point", new Color(1f, .77f, .20f), false, out _);
            for (int i = 0; i < SoundDisplayCount; i++) radarSounds[i] = Icon(radarRoot, "Heard sound", new Vector2(16f, 16f), SoundSprite(AarisTacticalSoundKind.Footstep));
            if (AarisMobileHudStyle.DetailedHud) BuildDetailedSoundCues();
            // Centre on the actual camera, even with an asymmetric safe area.
            // Isolate rotations from the static, raycastable minimap canvas.
            var hitLayer = Rect(root.transform, "Damage bearings", Vector2.one * .5f,
                Vector2.zero, Vector2.zero);
            hitLayer.gameObject.AddComponent<Canvas>();
            for (int i = 0; i < DamageDisplayCount; i++) damageArcs[i] = Arc(hitLayer, "Incoming damage arc", 46f, 194f);
            environmentDamage = Arc(hitLayer, "Environmental damage ring", 360f, 202f);
            if (AarisMobileHudStyle.DetailedHud) BuildDetailedCombat();
            BuildMapsAndBag();
            BuildScore();
            AarisHudGlyphs.ApplyCanvasShader(root.transform);
            if (!AarisMobileHudStyle.DetailedHud) return;
            RefreshSafeArea();
            // Warm every cached confirmation/feed string's glyph repertoire
            // and longest mesh while loading, before Reset hides the pool.
            WarmCombatText(bountyMarkerLabel, "0123456789m");
            WarmCombatText(huntDistance, "0123456789m");
            WarmCombatText(headshotLabel, "HEADSHOT");
            WarmCombatText(eliminationLabel, "HEADSHOT ELIMINATED");
            WarmCombatText(eliminationCount, "ELIMINATIONS  0123456789");
            for (int i = 0; i < feedRows.Length; i++)
            {
                WarmCombatText(feedKillers[i], "RIVAL 0123456789 YOU WORLD");
                WarmCombatText(feedVictims[i], "RIVAL 0123456789 YOU");
                WarmCombatText(feedKinds[i], "HS>");
            }
            Canvas.ForceUpdateCanvases();
        }

        private void BuildDetailedCompass()
        {
            DetailedLabels.Warm();
            compassRoot = Rect(safeRoot, "Compass", new Vector2(.5f, 1f), new Vector2(380f, 60f), new Vector2(0f, -14f));
            headingLabel = Label(compassRoot, "Heading", new Vector2(.5f, .5f), new Vector2(58f, 22f), Vector2.zero, 16);
            headingLabel.fontStyle = FontStyle.Bold;
            for (int i = 0; i < compassTicks.Length; i++)
                compassTicks[i] = Label(compassRoot, "Compass bearing", new Vector2(.5f, .5f), new Vector2(40f, 20f), Vector2.zero, 13);
            // After the first supply flight both bearings move on the fast
            // target path between HUD ticks. Share one isolated canvas so a
            // moving DROP cannot invalidate the compass ticks and combat feed.
            var bearings = Rect(compassRoot, "Live bearings", Vector2.zero, Vector2.zero, Vector2.zero);
            bearings.anchorMax = Vector2.one;
            bearings.offsetMin = bearings.offsetMax = Vector2.zero;
            bearingCanvas = bearings.gameObject.AddComponent<Canvas>();
            bountyMarker = Marker(bearings, "TARGET", HuntInk, true, out bountyMarkerLabel);
            bountyMarkerLabel.color = new Color(1f, .78f, .51f);
            bountyMarkerLabel.fontStyle = FontStyle.Bold;
            bountyMarkerLabel.fontSize = 12;
            airdropMarker = Marker(bearings, "DROP", new Color(1f, .77f, .20f), true, out airdropMarkerLabel);

            huntGuide = Rect(safeRoot, "Live target direction", Vector2.one * .5f,
                new Vector2(52f, 42f), Vector2.zero);
            huntGuide.gameObject.AddComponent<Canvas>();
            huntArrow = Icon(huntGuide, "Target chevrons", Vector2.one * 32f, AarisHudGlyphs.VehicleChevrons);
            huntArrow.color = AttackerInk;
            huntArrow.gameObject.AddComponent<Outline>().effectColor = new Color(.06f, .03f, .01f, .9f);
            // A single assigned rival stays locatable even between shots.
            // The map pin remains orange. A confirmed combat label takes
            // precedence over this caption when it is the same actor.
            huntCaption = Rect(huntGuide, "Enemy distance", Vector2.one * .5f,
                new Vector2(110f, 23f), new Vector2(0f, 27f));
            var plate = huntCaption.gameObject.AddComponent<Image>();
            plate.color = new Color(.24f, .015f, .032f, .92f);
            plate.raycastTarget = false;
            Text enemy = Label(huntCaption, "Tracked rival", Vector2.one * .5f,
                new Vector2(61f, 22f), new Vector2(-21f, 0f), 15);
            enemy.fontStyle = FontStyle.Bold;
            enemy.color = new Color(1f, .40f, .36f);
            enemy.text = "ENEMY";
            huntDistance = Label(huntCaption, "Target distance", Vector2.one * .5f,
                new Vector2(45f, 22f), new Vector2(31f, 0f), 13);
            huntDistance.fontStyle = FontStyle.Bold;
        }

        private void BuildDetailedSoundCues()
        {
            for (int i = 0; i < EdgeDisplayCount; i++)
            {
                edgeSounds[i] = Icon(safeRoot, "Sound edge cue", new Vector2(20f, 20f), SoundSprite(AarisTacticalSoundKind.Gunfire));
                edgeSounds[i].rectTransform.anchorMin = edgeSounds[i].rectTransform.anchorMax = new Vector2(0f, 1f);
                edgeDirections[i] = Icon(edgeSounds[i].transform, "Sound bearing arrow", new Vector2(14f, 14f), AarisHudGlyphs.VehicleChevrons);
                edgeDirections[i].rectTransform.anchoredPosition = new Vector2(-22f, 0f);
                edgeLabels[i] = Label(edgeSounds[i].transform, "Sound kind and distance", new Vector2(.5f, .5f), new Vector2(56f, 14f), new Vector2(0f, -18f), 10);
            }
        }

        private void BuildDetailedCombat()
        {
            headshotLabel = Label(safeRoot, "Headshot confirmation", new Vector2(.5f, .5f), new Vector2(180f, 25f), new Vector2(0f, 76f), 16);
            headshotLabel.text = "HEADSHOT"; headshotLabel.color = new Color(1f, .08f, .065f);
            eliminationBadge = Rect(safeRoot, "Elimination badge", new Vector2(0f, 1f), new Vector2(164f, 40f), new Vector2(255f, -188f));
            eliminationBadge.gameObject.AddComponent<Canvas>();
            eliminationGroup = eliminationBadge.gameObject.AddComponent<CanvasGroup>();
            eliminationGroup.interactable = false;
            eliminationGroup.blocksRaycasts = false;
            Image badge = eliminationBadge.gameObject.AddComponent<Image>(); badge.raycastTarget = false;
            badge.color = new Color(.045f, .065f, .08f, .86f);
            eliminationSymbol = AarisHudGlyphs.Get(AarisHudGlyphs.Glyph.Kill);
            headshotSymbol = AarisHudGlyphs.Optic;
            eliminationIcon = Icon(eliminationBadge, "Elimination symbol", new Vector2(26f, 26f), eliminationSymbol);
            eliminationIcon.rectTransform.anchoredPosition = new Vector2(-61f, 0f);
            eliminationIcon.color = new Color(1f, .78f, .26f);
            eliminationLabel = Label(eliminationBadge, "Confirmed elimination", new Vector2(.5f, .5f), new Vector2(119f, 20f), new Vector2(14f, 8f), 15);
            eliminationLabel.fontStyle = FontStyle.Bold;
            eliminationCount = Label(eliminationBadge, "Elimination count", new Vector2(.5f, .5f), new Vector2(119f, 16f), new Vector2(14f, -12f), 11);
            for (int i = 0; i < feedRows.Length; i++)
            {
                // Under the compass, clear of both thumb clusters.
                feedRows[i] = Rect(safeRoot, "Elimination feed row", new Vector2(0f, 1f), new Vector2(210f, 22f), new Vector2(249f, -111f - i * 23f));
                feedKillers[i] = Label(feedRows[i], "Killer", new Vector2(.5f, .5f), new Vector2(85f, 22f), new Vector2(-60f, 0f), 12);
                feedKinds[i] = Label(feedRows[i], "Confirmed cause", new Vector2(.5f, .5f), new Vector2(26f, 22f), Vector2.zero, 12);
                feedVictims[i] = Label(feedRows[i], "Victim", new Vector2(.5f, .5f), new Vector2(85f, 22f), new Vector2(60f, 0f), 12);
            }
            BuildEnemyCues();
        }

        private static void WarmCombatText(Text label, string glyphs)
        {
            label.font.RequestCharactersInTexture(glyphs, label.fontSize, label.fontStyle);
            label.text = glyphs;
            label.cachedTextGenerator.Populate(glyphs,
                label.GetGenerationSettings(new Vector2(640f, 40f)));
        }

        private void RefreshCompassLayout()
        {
            float width = safeRoot.rect.width;
            if (width <= 0f || width == compassSafeWidth) return;
            compassSafeWidth = width;
            // Leave room for the radar on the left and the weapon cards on the right.
            // This changes only on a safe-area resize, never scans UI objects.
            float left = 149f;
            float right = Mathf.Max(left + 128f, width - 350f);
            float halfSpan = Mathf.Min(190f, (right - left) * .5f);
            float center = Mathf.Clamp(width * .5f, left + halfSpan, right - halfSpan);
            compassRoot.anchoredPosition = new Vector2(center - width * .5f, -14f);
            compassRoot.sizeDelta = new Vector2(halfSpan * 2f, 60f);
            // All ticks and markers use the same angular scale. The 46-unit
            // marker labels, not just icon centres, fit inside the free band.
            compassPixelsPerDegree = (halfSpan - 23f) / 91f;
            // A side label extends 55 units from its marker. Even the narrowest
            // reserved band retains one unit of clearance inside this deadband.
            compassLabelSideDeadband = Mathf.Min(12f, Mathf.Max(0f, halfSpan - 56f));
        }

        private static string[] BuildScoreDigits()
        {
            var digits = new string[AarisOfflineBRDirector.ContestantCapacity + 1];
            for (int i = 0; i < digits.Length; i++) digits[i] = i.ToString();
            return digits;
        }

        // The child anchor follows the map bezel through safe-area changes.
        // Its left edge is 6 units beyond the map's touch target.
        private void BuildScore()
        {
            const float cellWidth = 88f;
            var row = Rect(radarRoot, "Match score", Vector2.one, new Vector2(cellWidth * 2f, 25f),
                new Vector2(cellWidth + 6f, AarisMobileHudStyle.DetailedHud ? -66f : -13f));
            var plate = row.gameObject.AddComponent<Image>();
            plate.raycastTarget = false;
            plate.color = new Color(.035f, .065f, .088f, .83f);
            var divider = Rect(row, "Divider", Vector2.one * .5f, new Vector2(1f, 14f),
                Vector2.zero).gameObject.AddComponent<Image>();
            divider.color = new Color(1f, 1f, 1f, .32f);
            divider.raycastTarget = false;
            aliveValue = ScoreCell(row, "ALIVE", -cellWidth * .5f, AarisMobileHudStyle.Mint);
            killsValue = ScoreCell(row, "KILLS", cellWidth * .5f, AarisMobileHudStyle.Warm);
        }

        private static Text ScoreCell(RectTransform row, string name, float x, Color tint)
        {
            Text caption = Label(row, name, Vector2.one * .5f, new Vector2(39f, 21f),
                new Vector2(x - 20f, 0f), 11);
            caption.text = name;
            caption.color = tint;
            caption.fontStyle = FontStyle.Bold;
            // 101 players and up to 100 eliminations. At 720p the bold
            // digits can occupy 31.5 units before pixel rounding.
            Text value = Label(row, name + " count", Vector2.one * .5f, new Vector2(38f, 23f),
                new Vector2(x + 21f, 0f), 15);
            value.horizontalOverflow = HorizontalWrapMode.Overflow;
            value.fontStyle = FontStyle.Bold;
            value.text = "–";
            return value;
        }

        private void RefreshScore()
        {
            var director = AarisOfflineBRDirector.ForPlayer(transform);
            if (director == null) return;
            // No formatting or rebuilding of static labels on map updates.
            string alive = ScoreDigits[director.LivingContestants];
            string kills = ScoreDigits[director.LocalKills];
            if (aliveValue.text != alive) aliveValue.text = alive;
            if (killsValue.text != kills) killsValue.text = kills;
        }

        private void RefreshSafeArea()
        {
            if (Screen.width <= 0 || Screen.height <= 0 || Time.unscaledTime < nextSafeAreaAt) return;
            nextSafeAreaAt = Time.unscaledTime + .5f;
            Rect area = AarisMobileHudStyle.SafeArea; Vector2 screen = new Vector2(Screen.width, Screen.height);
            if (hasSafeArea && area == previousSafeArea && screen == previousScreen) return;
            hasSafeArea = true; previousSafeArea = area; previousScreen = screen;
            huntReticle = (screen * .5f - area.center) / Mathf.Max(.01f, canvas.scaleFactor);
            safeRoot.anchorMin = new Vector2(area.xMin / screen.x, area.yMin / screen.y);
            safeRoot.anchorMax = new Vector2(area.xMax / screen.x, area.yMax / screen.y);
            safeRoot.offsetMin = safeRoot.offsetMax = Vector2.zero;
            AlignOverlaySafeArea();
        }

        private static Image Marker(Transform parent, string name, Color color, bool label, out Text text)
        {
            Image marker = Icon(parent, name, new Vector2(10f, 10f), AarisHudGlyphs.Knob);
            marker.color = color;
            text = null;
            if (label) { text = Label(marker.transform, name, new Vector2(.5f, .5f), new Vector2(46f, 15f), new Vector2(0f, -14f), 10); text.text = name; text.color = color; }
            return marker;
        }

        private static RectTransform Rect(Transform parent, string name, Vector2 anchor, Vector2 size, Vector2 offset)
        {
            var node = new GameObject(name, typeof(RectTransform));
            var rect = (RectTransform)node.transform; rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = anchor; rect.sizeDelta = size; rect.anchoredPosition = offset;
            return rect;
        }
        private static Image Icon(Transform parent, string name, Vector2 size, Sprite sprite)
        {
            RectTransform rect = Rect(parent, name, new Vector2(.5f, .5f), size, Vector2.zero);
            Image graphic = rect.gameObject.AddComponent<Image>(); graphic.sprite = sprite;
            graphic.raycastTarget = false; graphic.preserveAspect = true; return graphic;
        }
        private static Text Label(Transform parent, string name, Vector2 anchor, Vector2 size, Vector2 offset, int fontSize)
        {
            RectTransform rect = Rect(parent, name, anchor, size, offset);
            Text text = rect.gameObject.AddComponent<Text>(); text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = fontSize; text.alignment = TextAnchor.MiddleCenter; text.raycastTarget = false;
            text.color = Color.white; return text;
        }
        private static AarisTacticalArcGraphic Arc(Transform parent, string name, float sweep, float diameter)
        {
            RectTransform rect = Rect(parent, name, new Vector2(.5f, .5f), new Vector2(diameter, diameter), Vector2.zero);
            AarisTacticalArcGraphic arc = rect.gameObject.AddComponent<AarisTacticalArcGraphic>();
            arc.SweepDegrees = sweep; arc.raycastTarget = false; arc.color = new Color(1f, .08f, .04f); return arc;
        }
        private static void SetActive(GameObject target, bool active) { if (target.activeSelf != active) target.SetActive(active); }
        private static void SetPosition(RectTransform rect, Vector2 position) { if (rect.anchoredPosition != position) rect.anchoredPosition = position; }

        private void SetBaseVisibility(bool visible)
        {
            if (canvas == null || canvas.enabled == visible) return;
            canvas.enabled = visible;
            awarenessRaycaster.enabled = visible;
            radarCanvas.enabled = visible;
            radarRaycaster.enabled = visible;
            // The compact map shares the shooter visibility samples.
            if (!visible) HideEnemyCues();
            if (!AarisMobileHudStyle.DetailedHud) return;
            bearingCanvas.enabled = visible;
            if (!visible) SetActive(huntGuide.gameObject, false);
        }
        private static string[] BuildHeadings() { var values = new string[360]; for (int i = 0; i < values.Length; i++) values[i] = i.ToString("000") + "°"; return values; }
        private static string[] BuildRivalLabels() { var values = new string[100]; for (int i = 0; i < values.Length; i++) values[i] = "RIVAL " + (i + 1).ToString("00"); return values; }
        private static string[] BuildEliminationCounts() { var values = new string[101]; for (int i = 0; i < values.Length; i++) values[i] = "ELIMINATIONS  " + i; return values; }
        private static string[] BuildSoundDistanceLabels()
        {
            // One bounded startup cache; cue refreshes never format strings.
            var values = new string[3 * 181];
            for (int kind = 0; kind < 3; kind++)
                for (int metres = 0; metres <= 180; metres++)
                    values[kind * 181 + metres] = (kind == 0 ? "STEP " : kind == 1 ? "FIRE " : "CAR ") +
                        (metres == 0 ? "<1m" : metres.ToString() + "m");
            return values;
        }

        private void OnApplicationPause(bool paused)
        {
            if (!paused) return;
            SetPanel(Panel.None);
            ClearTransient();
        }

        private void OnDisable()
        {
            SetPanel(Panel.None);
            ClearTransient();
            SetBaseVisibility(false);
        }
        private void OnDestroy()
        {
            if (health != null) health.DamageReceived -= Damaged;
            ClearTransient();
            if (instance == this) instance = null;
            if (canvas != null) Destroy(canvas.gameObject);
        }
    }

    // Rotation and alpha use retained geometry. Only the directional strip
    // tapers to a point. The radar and environmental circles stay uniform.
    [RequireComponent(typeof(CanvasRenderer))]
    internal sealed class AarisTacticalArcGraphic : MaskableGraphic
    {
        internal float SweepDegrees = 46f;
        protected override void OnPopulateMesh(VertexHelper vertices)
        {
            vertices.Clear();
            float radius = Mathf.Min(rectTransform.rect.width, rectTransform.rect.height) * .5f;
            int segments = SweepDegrees >= 359f ? 64 : 12;
            Color32 tint = color;
            for (int i = 0; i <= segments; i++)
            {
                float angle = (-SweepDegrees * .5f + SweepDegrees * i / segments) * Mathf.Deg2Rad;
                float x = Mathf.Sin(angle), y = Mathf.Cos(angle);
                float strength = segments == 12 ? 1f - Mathf.Abs(i - 6f) / 6f : 0f;
                float inner = radius - (segments == 12 ? 1.5f + strength * 6f : 4f);
                float outer = radius + (segments == 12 && i == 6 ? 6f : 0f);
                vertices.AddVert(new Vector3(x * inner, y * inner, 0f), tint, Vector2.zero);
                vertices.AddVert(new Vector3(x * outer, y * outer, 0f), tint, Vector2.zero);
                if (i == 0) continue;
                int p = i * 2; vertices.AddTriangle(p - 2, p - 1, p); vertices.AddTriangle(p, p - 1, p + 1);
            }
        }
    }
}
