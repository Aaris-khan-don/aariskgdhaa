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
        private const float HudInterval = 1f / 12f, RadarRadius = 48f;
        private const float DamageFlashSeconds = .8f;
        private static readonly ProfilerMarker PublishMarker = new ProfilerMarker("Aaris.TacticalSound.Publish");
        private static readonly ProfilerMarker TickMarker = new ProfilerMarker("Aaris.TacticalHUD.Tick");
        private static readonly string[] Headings = BuildHeadings();
        private static readonly string[] Bearings = { "N", "30", "60", "E", "120", "150", "S", "210", "240", "W", "300", "330" };
        private static readonly string[] RivalLabels = BuildRivalLabels();
        private static readonly string[] EliminationCounts = BuildEliminationCounts();
        private static readonly string[] SoundDistanceLabels = BuildSoundDistanceLabels();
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
        private readonly Text[] feedKillers = new Text[3], feedVictims = new Text[3], feedKinds = new Text[3];
        private readonly RectTransform[] feedRows = new RectTransform[3];
        private readonly float[] feedUntil = new float[3];
        private AarisThirdPersonPlayer motor;
        private AarisOfflineHealth health;
        private AarisOfflineDrop drop;
        private AarisOfflineMatchEnd matchEnd;
        private Canvas canvas;
        private Canvas radarCanvas;
        private GraphicRaycaster awarenessRaycaster, radarRaycaster;
        private RectTransform safeRoot, compassRoot, radarRoot;
        private AarisTacticalMinimap minimap;
        private Image zoneMarker, airdropMarker, radarZone, radarAirdrop;
        private Text zoneMarkerLabel, airdropMarkerLabel;
        private Text headingLabel, headshotLabel, eliminationLabel, eliminationCount;
        private RectTransform eliminationBadge;
        private AarisTacticalArcGraphic zoneDamage, zoneBoundaryDamage;
        private Vector3 zonePosition, airdropPosition, zoneDamageCenter;
        private bool hasZone, hasAirdrop, hasSafeArea;
        private bool compassMarkersSeparated;
        private bool zoneLabelRight, airdropLabelRight;
        private Rect previousSafeArea;
        private Vector2 previousScreen;
        private float nextHudAt, nextSoundAt, nextSafeAreaAt, nextComponentRefreshAt;
        private float feedSafeHeight = -1f;
        private float compassSafeWidth = -1f, compassPixelsPerDegree = 1.9f;
        private float compassLabelSideDeadband;
        private float headshotUntil, eliminationUntil, zoneDamageUntil, zoneRadius;
        private bool directionalZoneDamage;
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
                int count = instance.zoneDamageUntil > Time.time ? 1 : 0;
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

        public static void PublishSafeZone(Vector3 center, float radius)
        {
            if (instance == null) return;
            instance.hasZone = AarisTacticalSoundQueue.Finite(center) &&
                AarisTacticalSoundQueue.Finite(radius) && radius > 0f;
            if (instance.hasZone)
            {
                instance.zonePosition = center;
                instance.zoneRadius = radius;
            }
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
                !instance.isActiveAndEnabled) return;
            instance.headshotUntil = Time.time + .65f;
            instance.nextHudAt = 0f;
        }

        // Called by the authoritative director after actual zero HP, never
        // inferred from aim lock, a damage number or a virtual combat estimate.
        public static bool NotifyElimination(GameObject killer, GameObject victim, bool headshot)
        {
            AarisTacticalAwareness hud = instance;
            if (hud == null || !hud.isActiveAndEnabled || victim == null || Time.timeScale <= 0f ||
                (hud.matchEnd != null && hud.matchEnd.IsFinished)) return false;
            bool localKill = killer != null &&
                (killer == hud.gameObject || killer.transform.IsChildOf(hud.transform));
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
                hud.playerEliminations = Mathf.Min(100, hud.playerEliminations + 1);
                hud.eliminationLabel.text = headshot ? "HEADSHOT" : "ELIMINATED";
                hud.eliminationCount.text = EliminationCounts[hud.playerEliminations];
                hud.eliminationUntil = Time.time + 1.65f;
                AarisAudioDirector.PlayerElimination(hud.playerEliminations == 1, hud.transform.position);
            }
            hud.nextHudAt = 0f;
            return true;
        }

        private string ActorLabel(GameObject actor)
        {
            if (actor == null) return "ZONE";
            if (actor == gameObject || actor.transform.IsChildOf(transform)) return "YOU";
            if (actor.TryGetComponent<AarisOfflineRival>(out var rival))
                return RivalLabels[Mathf.Clamp(rival.SpatialSlot, 0, RivalLabels.Length - 1)];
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
                zoneDamageUntil = Time.time + DamageFlashSeconds;
                Vector3 toZone = zonePosition - transform.position;
                toZone.y = 0f;
                float safe = Mathf.Max(1f, zoneRadius - 2f);
                directionalZoneDamage = notice.Kind == AarisDamageKind.Zone && hasZone &&
                    toZone.sqrMagnitude > safe * safe;
                if (directionalZoneDamage) zoneDamageCenter = zonePosition;
            }
            nextHudAt = 0f;
        }

        public static void ResetForNewMatch()
        {
            if (instance == null) return;
            instance.ClearTransient();
            instance.ClearMapState();
            instance.playerEliminations = 0;
            instance.hasZone = instance.hasAirdrop = false;
            instance.zoneRadius = 0f;
            instance.zonePosition = instance.airdropPosition = Vector3.zero;
            instance.nextHudAt = instance.nextComponentRefreshAt = 0f;
        }

        private void ClearTransient()
        {
            sounds.ResetForNewMatch();
            Array.Clear(visibleSounds, 0, visibleSounds.Length);
            Array.Clear(damageUntil, 0, damageUntil.Length);
            Array.Clear(damageOrigins, 0, damageOrigins.Length);
            Array.Clear(feedUntil, 0, feedUntil.Length);
            damageCursor = feedCursor = visibleSoundCount = 0;
            nextSoundAt = 0f;
            headshotUntil = eliminationUntil = zoneDamageUntil = 0f;
            directionalZoneDamage = false;
            zoneDamageCenter = Vector3.zero;
            compassMarkersSeparated = false;
            zoneLabelRight = airdropLabelRight = false;
            if (canvas == null) return;
            for (int i = 0; i < SoundDisplayCount; i++) SetActive(radarSounds[i].gameObject, false);
            for (int i = 0; i < EdgeDisplayCount; i++) SetActive(edgeSounds[i].gameObject, false);
            for (int i = 0; i < DamageDisplayCount; i++) SetActive(damageArcs[i].gameObject, false);
            for (int i = 0; i < feedRows.Length; i++) SetActive(feedRows[i].gameObject, false);
            SetActive(zoneDamage.gameObject, false);
            SetActive(zoneBoundaryDamage.gameObject, false);
            SetActive(headshotLabel.gameObject, false);
            SetActive(eliminationBadge.gameObject, false);
            SetActive(zoneMarker.gameObject, false); SetActive(airdropMarker.gameObject, false);
            SetActive(radarZone.gameObject, false); SetActive(radarAirdrop.gameObject, false);
        }

        private void LateUpdate()
        {
            if (canvas == null || Time.unscaledTime < nextHudAt) return;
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
                SetBaseVisibility(show);
                if (!show) { SetPanel(Panel.None); return; }
                RefreshSafeArea();
                RefreshCompassLayout();
                RefreshFeedLayout();
                Camera camera = motor != null ? motor.AimCamera : null;
                Vector3 forward = camera != null ? camera.transform.forward : transform.forward;
                forward.y = 0f;
                if (forward.sqrMagnitude < .0001f) forward = transform.forward;
                float heading = Mathf.Repeat(Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg, 360f);
                float now = Time.time;
                DrawCompass(heading);
                minimap.SetView(transform.position, heading);
                if (Time.unscaledTime >= nextSoundAt)
                {
                    // Hit feedback can wake the compass early without
                    // spending a second sound update in the same interval.
                    nextSoundAt = Time.unscaledTime + HudInterval;
                    DrawSounds(heading, now);
                }
                DrawMarkers(heading);
                DrawMaps(heading);
                for (int i = 0; i < DamageDisplayCount; i++)
                {
                    bool visible = damageUntil[i] > now;
                    SetActive(damageArcs[i].gameObject, visible);
                    if (!visible) continue;
                    damageArcs[i].rectTransform.localRotation = Quaternion.Euler(0f, 0f,
                        -RelativeBearing(transform.position, damageOrigins[i], heading));
                    damageArcs[i].canvasRenderer.SetAlpha(Mathf.Clamp01((damageUntil[i] - now) / .65f));
                }
                bool zoneVisible = zoneDamageUntil > now;
                bool boundaryVisible = zoneVisible && directionalZoneDamage;
                SetActive(zoneDamage.gameObject, zoneVisible && !boundaryVisible);
                SetActive(zoneBoundaryDamage.gameObject, boundaryVisible);
                if (zoneVisible)
                {
                    // The hazard is outside the boundary. The cyan zone
                    // marker points in the opposite, escape direction.
                    if (boundaryVisible)
                        zoneBoundaryDamage.rectTransform.localRotation = Quaternion.Euler(0f, 0f,
                            180f - RelativeBearing(transform.position, zoneDamageCenter, heading));
                    (boundaryVisible ? zoneBoundaryDamage : zoneDamage).canvasRenderer.SetAlpha(
                        Mathf.Clamp01((zoneDamageUntil - now) / DamageFlashSeconds) * .85f);
                }
                SetActive(headshotLabel.gameObject, headshotUntil > now && eliminationUntil <= now);
                SetActive(eliminationBadge.gameObject, eliminationUntil > now);
                for (int i = 0; i < feedRows.Length; i++)
                    SetActive(feedRows[i].gameObject, feedUntil[i] > now);
            }
        }

        internal static float RelativeBearing(Vector3 listener, Vector3 source, float heading)
        {
            Vector3 delta = source - listener;
            return Mathf.DeltaAngle(heading, Mathf.Atan2(delta.x, delta.z) * Mathf.Rad2Deg);
        }

        private void DrawCompass(float heading)
        {
            string value = Headings[Mathf.RoundToInt(heading) % 360];
            if (headingLabel.text != value) headingLabel.text = value;
            int middle = Mathf.RoundToInt(heading / 30f);
            for (int i = 0; i < compassTicks.Length; i++)
            {
                int bearing = ((middle + i - 3) % 12 + 12) % 12;
                Text label = compassTicks[i];
                if (label.text != Bearings[bearing]) label.text = Bearings[bearing];
                float offset = Mathf.DeltaAngle(heading, bearing * 30f);
                SetActive(label.gameObject, Mathf.Abs(offset) <= 91f);
                SetPosition(label.rectTransform, new Vector2(offset * compassPixelsPerDegree, -22f));
            }
        }

        private void DrawSounds(float heading, float now)
        {
            Vector3 listener = transform.position;
            visibleSoundCount = sounds.CopyVisible(listener, now, visibleSounds);
            Vector2 safeSize = safeRoot.rect.size;
            for (int i = 0; i < SoundDisplayCount; i++)
            {
                bool visible = i < visibleSoundCount;
                if (!visible) SetActive(radarSounds[i].gameObject, false);
                if (i < EdgeDisplayCount) SetActive(edgeSounds[i].gameObject, visible);
                if (!visible) continue;
                AarisTacticalSoundEvent sound = visibleSounds[i];
                float angle = RelativeBearing(listener, sound.Position, heading) * Mathf.Deg2Rad;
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
                if (i >= EdgeDisplayCount) continue;
                Image edge = edgeSounds[i];
                if (edge.sprite != sprite) edge.sprite = sprite;
                edge.color = color;
                // The top-edge cue strip stays outside the touch controls.
                // Its arrow, not its slot, conveys the full camera-relative
                // bearing; the radar retains exact relative sound positions.
                SetPosition(edge.rectTransform, new Vector2(Mathf.Max(452f, safeSize.x * .5f - 66f) + i * 66f, -106f));
                edgeDirections[i].rectTransform.localRotation = Quaternion.Euler(0f, 0f, -angle * Mathf.Rad2Deg);
                edgeDirections[i].color = color;
                int metres = Mathf.Clamp(Mathf.RoundToInt(Vector3.Distance(listener, sound.Position)), 0, 120);
                string description = SoundDistanceLabels[(int)sound.Kind * 121 + metres];
                if (edgeLabels[i].text != description) edgeLabels[i].text = description;
                edgeLabels[i].color = color;
            }
        }

        private void DrawMarkers(float heading)
        {
            bool wasSeparated = compassMarkersSeparated;
            float zoneBearing = hasZone ? RelativeBearing(transform.position, zonePosition, heading) : 0f;
            float dropBearing = hasAirdrop ? RelativeBearing(transform.position, airdropPosition, heading) : 0f;
            float separation = Mathf.Abs(Mathf.Clamp(zoneBearing, -89f, 89f) -
                Mathf.Clamp(dropBearing, -89f, 89f)) * compassPixelsPerDegree;
            // Compare displayed positions: two different rear bearings may
            // clamp to the same edge. Hysteresis prevents label-row flicker.
            compassMarkersSeparated = hasZone && hasAirdrop &&
                separation < (compassMarkersSeparated ? 62f : 54f);
            if (!compassMarkersSeparated) zoneLabelRight = airdropLabelRight = false;
            else if (!wasSeparated)
            {
                zoneLabelRight = zoneBearing < 0f;
                airdropLabelRight = dropBearing < 0f;
            }
            DrawMarker(zoneMarker, radarZone, zoneMarkerLabel, zonePosition, hasZone, zoneBearing, false, ref zoneLabelRight);
            DrawMarker(airdropMarker, radarAirdrop, airdropMarkerLabel, airdropPosition, hasAirdrop, dropBearing, true, ref airdropLabelRight);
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
            safeRoot = Rect(root.transform, "Tactical safe area", Vector2.zero, Vector2.zero, Vector2.zero);
            safeRoot.anchorMax = Vector2.one; safeRoot.offsetMin = safeRoot.offsetMax = Vector2.zero;
            compassRoot = Rect(safeRoot, "Compass", new Vector2(.5f, 1f), new Vector2(380f, 60f), new Vector2(0f, -14f));
            headingLabel = Label(compassRoot, "Heading", new Vector2(.5f, .5f), new Vector2(58f, 22f), Vector2.zero, 16);
            headingLabel.fontStyle = FontStyle.Bold;
            for (int i = 0; i < compassTicks.Length; i++)
                compassTicks[i] = Label(compassRoot, "Compass bearing", new Vector2(.5f, .5f), new Vector2(40f, 20f), Vector2.zero, 13);
            zoneMarker = Marker(compassRoot, "ZONE", new Color(.25f, .88f, 1f), true, out zoneMarkerLabel);
            airdropMarker = Marker(compassRoot, "DROP", new Color(1f, .77f, .20f), true, out airdropMarkerLabel);

            radarRoot = Rect(safeRoot, "Sound radar 120 metres", new Vector2(0f, 1f), new Vector2(114f, 114f), new Vector2(75f, -73f));
            radarCanvas = radarRoot.gameObject.AddComponent<Canvas>();
            radarRaycaster = radarRoot.gameObject.AddComponent<GraphicRaycaster>();
            RectTransform relief = Rect(radarRoot, "Terrain minimap", new Vector2(.5f, .5f),
                Vector2.one * (RadarRadius * 2f), Vector2.zero);
            minimap = relief.gameObject.AddComponent<AarisTacticalMinimap>();
            minimap.raycastTarget = false;
            var radarBorder = Arc(radarRoot, "Radar ring", 360f, (RadarRadius + 4f) * 2f);
            radarBorder.color = new Color(.47f, .61f, .69f, .9f);
            radarZone = Marker(radarRoot, "Zone point", new Color(.25f, .88f, 1f), false, out _);
            radarAirdrop = Marker(radarRoot, "Drop point", new Color(1f, .77f, .20f), false, out _);
            for (int i = 0; i < SoundDisplayCount; i++) radarSounds[i] = Icon(radarRoot, "Heard sound", new Vector2(16f, 16f), SoundSprite(AarisTacticalSoundKind.Footstep));
            for (int i = 0; i < EdgeDisplayCount; i++)
            {
                edgeSounds[i] = Icon(safeRoot, "Sound edge cue", new Vector2(20f, 20f), SoundSprite(AarisTacticalSoundKind.Gunfire));
                edgeSounds[i].rectTransform.anchorMin = edgeSounds[i].rectTransform.anchorMax = new Vector2(0f, 1f);
                edgeDirections[i] = Icon(edgeSounds[i].transform, "Sound bearing arrow", new Vector2(14f, 14f), AarisHudGlyphs.VehicleChevrons);
                edgeDirections[i].rectTransform.anchoredPosition = new Vector2(-22f, 0f);
                edgeLabels[i] = Label(edgeSounds[i].transform, "Sound kind and distance", new Vector2(.5f, .5f), new Vector2(56f, 14f), new Vector2(0f, -18f), 10);
            }
            for (int i = 0; i < DamageDisplayCount; i++) damageArcs[i] = Arc(safeRoot, "Incoming damage arc", 46f, 194f);
            zoneDamage = Arc(safeRoot, "Environmental damage ring", 360f, 202f);
            zoneBoundaryDamage = Arc(safeRoot, "Zone boundary damage arc", 46f, 202f);
            headshotLabel = Label(safeRoot, "Headshot confirmation", new Vector2(.5f, .5f), new Vector2(180f, 25f), new Vector2(0f, 76f), 16);
            headshotLabel.text = "HEADSHOT"; headshotLabel.color = new Color(1f, .76f, .28f);
            eliminationBadge = Rect(safeRoot, "Elimination badge", new Vector2(.5f, 0f), new Vector2(240f, 40f), new Vector2(-16f, 76f));
            Image badge = eliminationBadge.gameObject.AddComponent<Image>(); badge.raycastTarget = false;
            badge.color = new Color(.045f, .065f, .08f, .86f);
            Image kill = Icon(eliminationBadge, "Elimination symbol", new Vector2(26f, 26f), AarisHudGlyphs.Get(AarisHudGlyphs.Glyph.Kill));
            kill.rectTransform.anchoredPosition = new Vector2(-100f, 0f); kill.color = new Color(1f, .78f, .26f);
            eliminationLabel = Label(eliminationBadge, "Confirmed elimination", new Vector2(.5f, .5f), new Vector2(190f, 20f), new Vector2(13f, 8f), 15);
            eliminationLabel.fontStyle = FontStyle.Bold;
            eliminationCount = Label(eliminationBadge, "Elimination count", new Vector2(.5f, .5f), new Vector2(190f, 16f), new Vector2(13f, -12f), 11);
            for (int i = 0; i < feedRows.Length; i++)
            {
                // Below health/medical controls, right of the movement thumb,
                // and left of the reticle/damage ring across landscape ratios.
                // The upper-right belongs to the existing weapon controls.
                feedRows[i] = Rect(safeRoot, "Elimination feed row", new Vector2(.5f, 1f), new Vector2(210f, 22f), new Vector2(-221f, -254f - i * 23f));
                feedKillers[i] = Label(feedRows[i], "Killer", new Vector2(.5f, .5f), new Vector2(85f, 22f), new Vector2(-60f, 0f), 12);
                feedKinds[i] = Label(feedRows[i], "Confirmed cause", new Vector2(.5f, .5f), new Vector2(26f, 22f), Vector2.zero, 12);
                feedVictims[i] = Label(feedRows[i], "Victim", new Vector2(.5f, .5f), new Vector2(85f, 22f), new Vector2(60f, 0f), 12);
            }
            BuildMapsAndBag();
            AarisHudGlyphs.ApplyCanvasShader(root.transform);
            RefreshSafeArea();
        }

        private void RefreshFeedLayout()
        {
            float height = safeRoot.rect.height;
            if (height <= 0f || height == feedSafeHeight) return;
            feedSafeHeight = height;
            // Sprint is vertically anchored at .66: taller tablet safe areas
            // need the feed below it as well as below the fixed medkit row.
            float top = Mathf.Max(254f, height * .34f + 62f);
            for (int i = 0; i < feedRows.Length; i++)
                feedRows[i].anchoredPosition = new Vector2(-221f, -top - i * 23f);
        }

        private void RefreshCompassLayout()
        {
            float width = safeRoot.rect.width;
            if (width <= 0f || width == compassSafeWidth) return;
            compassSafeWidth = width;
            if (bagButton != null)
                SetPosition(bagButton, new Vector2(-225f, width < 880f ? -167f : -137f));
            // Reserve the authored radar and ADS touch bounds plus 8 units.
            // This changes only on a safe-area resize, never scans UI objects.
            float left = 140f;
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

        private void RefreshSafeArea()
        {
            if (Screen.width <= 0 || Screen.height <= 0 || Time.unscaledTime < nextSafeAreaAt) return;
            nextSafeAreaAt = Time.unscaledTime + .5f;
            Rect area = Screen.safeArea; Vector2 screen = new Vector2(Screen.width, Screen.height);
            if (hasSafeArea && area == previousSafeArea && screen == previousScreen) return;
            hasSafeArea = true; previousSafeArea = area; previousScreen = screen;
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
        }
        private static string[] BuildHeadings() { var values = new string[360]; for (int i = 0; i < values.Length; i++) values[i] = i.ToString("000") + "°"; return values; }
        private static string[] BuildRivalLabels() { var values = new string[100]; for (int i = 0; i < values.Length; i++) values[i] = "RIVAL " + (i + 1).ToString("00"); return values; }
        private static string[] BuildEliminationCounts() { var values = new string[101]; for (int i = 0; i < values.Length; i++) values[i] = "ELIMINATIONS  " + i; return values; }
        private static string[] BuildSoundDistanceLabels()
        {
            // One bounded startup cache; cue refreshes never format strings.
            var values = new string[3 * 121];
            for (int kind = 0; kind < 3; kind++)
                for (int metres = 0; metres <= 120; metres++)
                    values[kind * 121 + metres] = (kind == 0 ? "STEP " : kind == 1 ? "FIRE " : "CAR ") +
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

    // An annular strip, not a fullscreen transparent quad. Its 24-128 triangles
    // are rebuilt only at the 12 Hz presentation cadence while a hit is live.
    [RequireComponent(typeof(CanvasRenderer))]
    internal sealed class AarisTacticalArcGraphic : MaskableGraphic
    {
        internal float SweepDegrees = 46f;
        protected override void OnPopulateMesh(VertexHelper vertices)
        {
            vertices.Clear();
            float radius = Mathf.Min(rectTransform.rect.width, rectTransform.rect.height) * .5f;
            float inner = radius - 4f;
            int segments = SweepDegrees >= 359f ? 64 : 12;
            Color32 tint = color;
            for (int i = 0; i <= segments; i++)
            {
                float angle = (-SweepDegrees * .5f + SweepDegrees * i / segments) * Mathf.Deg2Rad;
                float x = Mathf.Sin(angle), y = Mathf.Cos(angle);
                vertices.AddVert(new Vector3(x * inner, y * inner, 0f), tint, Vector2.zero);
                vertices.AddVert(new Vector3(x * radius, y * radius, 0f), tint, Vector2.zero);
                if (i == 0) continue;
                int p = i * 2; vertices.AddTriangle(p - 2, p - 1, p); vertices.AddTriangle(p, p - 1, p + 1);
            }
        }
    }
}
