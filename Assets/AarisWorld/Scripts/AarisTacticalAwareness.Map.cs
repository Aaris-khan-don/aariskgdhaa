using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    public sealed partial class AarisTacticalAwareness
    {
        private enum Panel { None, Map, Bag }

        private const int VehicleMarkerCount = 10, ThreatMarkerCount = 2;
        private static readonly Color MapInk = new Color(.91f, .95f, .98f);
        private static readonly Color VehicleInk = new Color(.38f, .92f, .73f);
        private static readonly Color DropInk = new Color(1f, .77f, .20f);
        private static readonly Color PinInk = new Color(.92f, .55f, 1f);
        private readonly Vector3[] mapVehicles = new Vector3[VehicleMarkerCount];
        private readonly Image[] miniVehicles = new Image[VehicleMarkerCount];
        private readonly Image[] overviewVehicles = new Image[VehicleMarkerCount];
        private readonly Image[] miniThreats = new Image[ThreatMarkerCount];
        private readonly Image[] overviewThreats = new Image[ThreatMarkerCount];
        private readonly Image[] overviewSounds = new Image[SoundDisplayCount];
        private readonly Text[] bagValues = new Text[10];

        private AarisMapZoneGraphic miniZones, overviewZones;
        private Image miniPlayer, overviewPlayer, miniPin, overviewPin, overviewDrop;
        private Text miniNorth;
        private RectTransform mapButton, bagButton, overlaySafe, mapPage, bagPage, overview;
        private RawImage overviewTerrain;
        private Canvas overlayCanvas;
        private AarisWeaponInventory panelInventory;
        private AarisOfflineTacticalHUD panelSupplies;
        private AarisVehicleSession panelVehicle;
        private Panel openPanel;
        private bool hasWaypoint;
        private Vector3 waypoint;
        private float nextMapVehiclePoll;
        private int mapVehicleCount;

        internal static bool BlocksPlayerInput(Transform actor) =>
            instance != null && instance.transform == actor && instance.openPanel != Panel.None;

        internal static bool CapturesScreenPosition(Vector2 screenPosition)
        {
            if (!IsVisible) return false;
            return instance.openPanel != Panel.None || Contains(instance.mapButton, screenPosition) ||
                Contains(instance.bagButton, screenPosition);
        }

        private static bool Contains(RectTransform rect, Vector2 screenPosition) =>
            rect != null && rect.gameObject.activeInHierarchy &&
            RectTransformUtility.RectangleContainsScreenPoint(rect, screenPosition);

        private void BuildMapsAndBag()
        {
            miniZones = CreateZones(minimap.transform, true);
            for (int i = 0; i < VehicleMarkerCount; i++)
                miniVehicles[i] = MapMarker(radarRoot, "Nearby vehicle", 7f, VehicleInk);
            for (int i = 0; i < ThreatMarkerCount; i++)
                miniThreats[i] = MapMarker(radarRoot, "Nearby rival", 7f, new Color(1f, .34f, .3f));
            miniPin = MapMarker(radarRoot, "Waypoint", 9f, PinInk);
            miniPlayer = Icon(radarRoot, "You", new Vector2(15f, 15f), AarisHudGlyphs.VehicleChevrons);
            miniNorth = Label(radarRoot, "North", new Vector2(.5f, .5f), new Vector2(14f, 14f),
                new Vector2(0f, 39f), 10);
            miniNorth.text = "N";
            miniNorth.fontStyle = FontStyle.Bold;

            mapButton = Rect(radarRoot, "Open map", Vector2.one * .5f, new Vector2(114f, 132f), new Vector2(0f, -6f));
            var hit = mapButton.gameObject.AddComponent<Image>();
            hit.color = Color.clear;
            var tap = mapButton.gameObject.AddComponent<Button>();
            tap.targetGraphic = hit;
            tap.transition = Selectable.Transition.None;
            tap.onClick.AddListener(() => SetPanel(Panel.Map));
            Label(mapButton, "Map caption", Vector2.one * .5f, new Vector2(104f, 18f), new Vector2(0f, -57f), 12)
                .text = "MAP  ·  120 m";

            bagButton = PanelButton(safeRoot, "BAG", Vector2.one, new Vector2(66f, 60f),
                new Vector2(-225f, -137f), () => SetPanel(Panel.Bag));

            var overlayObject = new GameObject("Match panels", typeof(RectTransform),
                typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster), typeof(Image));
            overlayObject.transform.SetParent(transform, false);
            overlayCanvas = overlayObject.GetComponent<Canvas>();
            overlayCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            overlayCanvas.sortingOrder = 300;
            var scaler = overlayObject.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(960f, 540f);
            scaler.matchWidthOrHeight = .5f;
            overlayObject.GetComponent<Image>().color = new Color(.026f, .041f, .06f);
            overlaySafe = Rect(overlayObject.transform, "Panel safe area", Vector2.zero, Vector2.zero, Vector2.zero);
            Stretch(overlaySafe);
            BuildOverview(CreatePage("Island map", "MAP"));
            BuildBag(CreatePage("Inventory", "BAG"));
            AarisHudGlyphs.ApplyCanvasShader(overlayObject.transform);
            overlayObject.SetActive(false);
        }

        private RectTransform CreatePage(string name, string title)
        {
            RectTransform page = Rect(overlaySafe, name, Vector2.zero, Vector2.zero, Vector2.zero);
            Stretch(page);
            Text heading = Label(page, "Panel title", new Vector2(0f, 1f), new Vector2(150f, 40f),
                new Vector2(92f, -32f), 22);
            heading.alignment = TextAnchor.MiddleLeft;
            heading.fontStyle = FontStyle.Bold;
            heading.text = title;
            PanelButton(page, "CLOSE", Vector2.one, new Vector2(108f, 52f),
                new Vector2(-70f, -36f), () => SetPanel(Panel.None));
            page.gameObject.SetActive(false);
            return page;
        }

        private void BuildOverview(RectTransform page)
        {
            mapPage = page;
            overview = Rect(page, "Overview XZ bounds", Vector2.one * .5f, new Vector2(360f, 360f), new Vector2(0f, 1f));
            overview.gameObject.AddComponent<RectMask2D>();
            overviewTerrain = overview.gameObject.AddComponent<RawImage>();
            overviewTerrain.color = new Color(.13f, .22f, .30f);
            var input = overview.gameObject.AddComponent<AarisMapWaypointInput>();
            input.Bind(this);
            overviewZones = CreateZones(overview, false);
            for (int i = 0; i < VehicleMarkerCount; i++)
                overviewVehicles[i] = MapMarker(overview, "Nearby vehicle", 8f, VehicleInk);
            for (int i = 0; i < ThreatMarkerCount; i++)
                overviewThreats[i] = MapMarker(overview, "Nearby rival", 8f, new Color(1f, .34f, .3f));
            for (int i = 0; i < SoundDisplayCount; i++)
                overviewSounds[i] = Icon(overview, "Recent sound", new Vector2(13f, 13f), null);
            overviewDrop = MapMarker(overview, "Airdrop", 11f, DropInk);
            overviewPin = MapMarker(overview, "Waypoint", 12f, PinInk);
            overviewPlayer = Icon(overview, "Player pointer", new Vector2(17f, 17f), AarisHudGlyphs.VehicleChevrons);

            AddCardinal(page, "N", new Vector2(.5f, 1f), new Vector2(0f, -52f));
            AddCardinal(page, "S", new Vector2(.5f, 0f), new Vector2(0f, 50f));
            AddCardinal(page, "W", new Vector2(0f, .5f), new Vector2(36f, 0f));
            AddCardinal(page, "E", new Vector2(1f, .5f), new Vector2(-36f, 0f));
            var legend = Label(page, "Map legend", new Vector2(.5f, 0f), new Vector2(570f, 24f),
                new Vector2(0f, 24f), 14);
            legend.supportRichText = true;
            legend.text = "<color=#44BFFF>Blue boundary</color>   <color=#FFFAE7>Safe zone</color>   " +
                "<color=#FFC433>Airdrop</color>   <color=#61EBBA>Vehicle</color>   <color=#EB8CFF>Waypoint</color>";
            PanelButton(page, "CLEAR PIN", new Vector2(0f, 0f), new Vector2(118f, 50f),
                new Vector2(83f, 46f), () => hasWaypoint = false);
        }

        private static void AddCardinal(RectTransform page, string direction, Vector2 anchor, Vector2 offset)
        {
            Text text = Label(page, "Cardinal " + direction, anchor, new Vector2(30f, 24f), offset, 16);
            text.text = direction;
            text.color = MapInk;
        }

        private void BuildBag(RectTransform page)
        {
            bagPage = page;
            var card = Rect(page, "Inventory contents", Vector2.one * .5f, new Vector2(392f, 352f), Vector2.zero);
            var background = card.gameObject.AddComponent<Image>();
            background.color = new Color(.08f, .13f, .18f);
            background.raycastTarget = false;
            string[] names = { "Active slot", "Magazine / reserve", "Back slot", "Back-slot reserve",
                "Health", "Helmet", "Armor", "Medkits", "Gloo walls", "Grenades" };
            for (int i = 0; i < names.Length; i++)
            {
                float y = 150f - i * 33f;
                var name = Label(card, names[i], new Vector2(0f, .5f), new Vector2(168f, 29f),
                    new Vector2(104f, y), 16);
                name.alignment = TextAnchor.MiddleLeft;
                name.color = new Color(.66f, .77f, .85f);
                name.text = names[i];
                bagValues[i] = Label(card, "Value", new Vector2(1f, .5f), new Vector2(205f, 29f),
                    new Vector2(-122f, y), 16);
                bagValues[i].alignment = TextAnchor.MiddleRight;
                bagValues[i].fontStyle = FontStyle.Bold;
            }
        }

        private static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }

        private static RectTransform PanelButton(Transform parent, string text, Vector2 anchor,
            Vector2 size, Vector2 position, UnityEngine.Events.UnityAction action)
        {
            RectTransform bounds = Rect(parent, text, anchor, size, position);
            var fill = bounds.gameObject.AddComponent<Image>();
            fill.color = new Color(.15f, .24f, .32f, .98f);
            var button = bounds.gameObject.AddComponent<Button>();
            button.targetGraphic = fill;
            button.onClick.AddListener(action);
            Text caption = Label(bounds, "Button label", Vector2.one * .5f, size, Vector2.zero, 15);
            caption.fontStyle = FontStyle.Bold;
            caption.text = text;
            return bounds;
        }

        private static AarisMapZoneGraphic CreateZones(Transform parent, bool circular)
        {
            var rect = Rect(parent, "Blue boundary and safe zone", Vector2.zero, Vector2.zero, Vector2.zero);
            Stretch(rect);
            var zones = rect.gameObject.AddComponent<AarisMapZoneGraphic>();
            zones.CircularViewport = circular;
            zones.raycastTarget = false;
            return zones;
        }

        private static Image MapMarker(Transform parent, string name, float side, Color color)
        {
            Image marker = Icon(parent, name, Vector2.one * side, AarisHudGlyphs.Knob);
            marker.color = color;
            marker.gameObject.SetActive(false);
            return marker;
        }

        private bool CanOpenPanel() =>
            isActiveAndEnabled && Time.timeScale > 0f && (health == null || !health.IsDead) &&
            (matchEnd == null || !matchEnd.IsFinished) && (drop == null || drop.HasLanded);

        private void Update()
        {
            if (openPanel != Panel.None && (!CanOpenPanel() || Input.GetKeyDown(KeyCode.Escape)))
            {
                SetPanel(Panel.None);
                return;
            }
            if (!CanOpenPanel()) return;
            if (Input.GetKeyDown(KeyCode.Tab)) SetPanel(openPanel == Panel.Bag ? Panel.None : Panel.Bag);
            if (Input.GetKeyDown(KeyCode.F1)) SetPanel(openPanel == Panel.Map ? Panel.None : Panel.Map);
        }

        private void SetPanel(Panel panel)
        {
            if (panel == openPanel || overlayCanvas == null) return;
            if (panel != Panel.None)
            {
                if (!CanOpenPanel()) return;
                if (panelVehicle == null) panelVehicle = GetComponent<AarisVehicleSession>();
                if (panel == Panel.Bag && panelVehicle != null && panelVehicle.IsDriving) return;

                if (openPanel == Panel.None)
                {
                    AarisBattleHUD.ReleasePlayerPointers();
                    if (motor != null) motor.ClearInputForPanel();
                    if (panelInventory == null) panelInventory = GetComponent<AarisWeaponInventory>();
                    if (panelInventory != null) panelInventory.CancelAim();
                    if (panelSupplies == null) panelSupplies = GetComponent<AarisOfflineTacticalHUD>();
                    if (panelSupplies != null) panelSupplies.CancelTacticalInput();
                    if (panelVehicle != null) panelVehicle.CancelDrivingInput();
                }
            }
            openPanel = panel;
            SetActive(overlayCanvas.gameObject, panel != Panel.None);
            SetActive(mapPage.gameObject, panel == Panel.Map);
            SetActive(bagPage.gameObject, panel == Panel.Bag);
            if (panel == Panel.Bag) DrawBag();
            nextHudAt = 0f;
        }

        private void DrawBag()
        {
            AarisEquippedGun active = panelInventory != null ? panelInventory.Current : null;
            AarisEquippedGun stowed = panelInventory != null ? panelInventory.Stowed : null;
            SetText(bagValues[0], active != null ? active.DisplayName : "Empty");
            if (active == null) SetText(bagValues[1], "—");
            else
            {
                int mag = active.Magazine, reserve = active.Reserve;
                if (mag != bagMagazine || reserve != bagReserve)
                {
                    bagMagazine = mag;
                    bagReserve = reserve;
                    SetText(bagValues[1], AarisWeaponHUD.AmmoNumber(mag) + " / " + AarisWeaponHUD.AmmoNumber(reserve));
                }
            }
            if (active == null) bagMagazine = bagReserve = -1;
            SetText(bagValues[2], stowed != null ? stowed.DisplayName : "Empty");
            SetText(bagValues[3], stowed != null ? AarisWeaponHUD.AmmoNumber(stowed.Reserve) : "—");
            SetText(bagValues[4], AarisWeaponHUD.AmmoNumber(health != null ? Mathf.CeilToInt(health.CurrentHealth) : 0));
            SetText(bagValues[5], AarisWeaponHUD.AmmoNumber(health != null ? Mathf.CeilToInt(health.HelmetDurability) : 0));
            SetText(bagValues[6], AarisWeaponHUD.AmmoNumber(health != null ? Mathf.CeilToInt(health.VestDurability) : 0));
            SetText(bagValues[7], AarisWeaponHUD.AmmoNumber(panelSupplies != null ? panelSupplies.MedkitCount : 0));
            SetText(bagValues[8], AarisWeaponHUD.AmmoNumber(panelSupplies != null ? panelSupplies.WallCount : 0));
            SetText(bagValues[9], AarisWeaponHUD.AmmoNumber(panelSupplies != null ? panelSupplies.GrenadeCount : 0));
        }

        private int bagMagazine = -1, bagReserve = -1;

        private static void SetText(Text text, string value)
        {
            if (text.text != value) text.text = value;
        }

        internal void PlaceMapWaypoint(Vector2 screenPoint, Camera eventCamera)
        {
            if (openPanel != Panel.Map || !minimap.HasTerrain ||
                !RectTransformUtility.ScreenPointToLocalPointInRectangle(overview, screenPoint, eventCamera, out Vector2 local) ||
                !overview.rect.Contains(local)) return;
            Rect rect = overview.rect;
            Rect bounds = minimap.WorldBounds;
            waypoint = new Vector3(bounds.xMin + (local.x - rect.xMin) * bounds.width / rect.width, 0f,
                bounds.yMin + (local.y - rect.yMin) * bounds.height / rect.height);
            hasWaypoint = true;
            nextHudAt = 0f;
        }

        private void AlignOverlaySafeArea()
        {
            if (overlaySafe == null) return;
            overlaySafe.anchorMin = safeRoot.anchorMin;
            overlaySafe.anchorMax = safeRoot.anchorMax;
        }

        private void DrawMaps(float heading)
        {
            SetActive(bagButton.gameObject, panelVehicle == null || !panelVehicle.IsDriving);
            Vector3 playerPosition = transform.position;
            Transform actor = panelVehicle != null && panelVehicle.DrivenCar != null
                ? panelVehicle.DrivenCar.transform : transform;
            float facing = actor.eulerAngles.y;
            SetHeading(miniPlayer, Mathf.DeltaAngle(heading, facing));

            Vector2 north = minimap.WorldToView(playerPosition + Vector3.forward * AarisTacticalMinimap.ViewMetres);
            SetPosition(miniNorth.rectTransform, north.normalized * 38f);

            AarisOfflineBRDirector director = AarisOfflineBRDirector.ForPlayer(transform);
            Vector3 current = Vector3.zero, forecast = Vector3.zero;
            float currentRadius = 0f, forecastRadius = 0f;
            bool zones = director != null &&
                director.TryGetMapZones(out current, out currentRadius, out forecast, out forecastRadius);
            miniZones.SetZones(zones ? MiniZone(current, currentRadius) : Vector3.zero,
                zones ? MiniZone(forecast, forecastRadius) : Vector3.zero);

            if (Time.unscaledTime >= nextMapVehiclePoll)
            {
                nextMapVehiclePoll = Time.unscaledTime + .2f;
                AarisVehicleWorld world = AarisVehicleWorld.ActiveWorld;
                mapVehicleCount = world != null && world.isActiveAndEnabled
                    ? world.CopyMapVehicles(playerPosition, AarisTacticalMinimap.ViewMetres, mapVehicles) : 0;
            }
            bool full = openPanel == Panel.Map && minimap.HasTerrain;
            if (full) DrawOverview(playerPosition, facing, current, currentRadius, forecast, forecastRadius);
            if (openPanel == Panel.Bag) DrawBag();

            PlaceMini(miniPin, hasWaypoint, waypoint, true);
            for (int i = 0; i < ThreatMarkerCount; i++)
            {
                Vector3 p = Vector3.zero;
                bool live = director != null && director.TryGetMapThreat(i, out p);
                PlaceMini(miniThreats[i], live, p);
                if (full) PlaceOverview(overviewThreats[i], live, p);
            }
            for (int i = 0; i < VehicleMarkerCount; i++)
            {
                bool live = i < mapVehicleCount;
                PlaceMini(miniVehicles[i], live, mapVehicles[i]);
                if (full) PlaceOverview(overviewVehicles[i], live, mapVehicles[i]);
            }
        }

        private Vector3 MiniZone(Vector3 center, float radius)
        {
            Vector2 point = minimap.WorldToView(center) * RadarRadius;
            return new Vector3(point.x, point.y, radius * (RadarRadius / AarisTacticalMinimap.ViewMetres));
        }

        private void DrawOverview(Vector3 playerPosition, float facing, Vector3 current,
            float currentRadius, Vector3 forecast, float forecastRadius)
        {
            Rect world = minimap.WorldBounds;
            Vector2 safeSize = overlaySafe.rect.size;
            float scale = Mathf.Max(1f, Mathf.Min(safeSize.x - 160f, safeSize.y - 132f)) /
                Mathf.Max(world.width, world.height);
            Vector2 size = world.size * scale;
            if (overview.sizeDelta != size) overview.sizeDelta = size;
            if (overviewTerrain.texture != minimap.mainTexture)
            {
                overviewTerrain.texture = minimap.mainTexture;
                overviewTerrain.uvRect = minimap.OverviewUv;
                overviewTerrain.color = Color.white;
            }
            Vector2 a = OverviewPosition(current), b = OverviewPosition(forecast);
            overviewZones.SetZones(new Vector3(a.x, a.y, scale * currentRadius),
                new Vector3(b.x, b.y, scale * forecastRadius));
            PlaceOverview(overviewPlayer, true, playerPosition);
            SetHeading(overviewPlayer, facing);
            PlaceOverview(overviewPin, hasWaypoint, waypoint);
            PlaceOverview(overviewDrop, hasAirdrop, airdropPosition);

            for (int i = 0; i < SoundDisplayCount; i++)
            {
                var sound = visibleSounds[i];
                Image marker = overviewSounds[i];
                bool live = i < visibleSoundCount && sound.ExpiresAt > Time.time;
                PlaceOverview(marker, live, sound.Position);
                if (!live) continue;
                Sprite sprite = SoundSprite(sound.Kind);
                if (marker.sprite != sprite) marker.sprite = sprite;
                Color tint = SoundColor(sound.Kind);
                if (marker.color != tint) marker.color = tint;
            }
        }

        private Vector2 OverviewPosition(Vector3 world)
        {
            Rect bounds = minimap.WorldBounds;
            Vector2 offset = AarisTacticalMinimap.Horizontal(world) - bounds.center;
            return Vector2.Scale(offset, new Vector2(overview.rect.width / bounds.width, overview.rect.height / bounds.height));
        }

        private void PlaceOverview(Image marker, bool visible, Vector3 position)
        {
            visible &= minimap.WorldBounds.Contains(AarisTacticalMinimap.Horizontal(position));
            SetActive(marker.gameObject, visible);
            if (!visible) return;
            Rect rect = overview.rect;
            Vector2 p = OverviewPosition(position);
            // Clip the glyph at the full-map boundary while leaving its pivot
            // at the true X/Z coordinate, even along the shoreline.
            p.x = Mathf.Clamp(p.x, rect.xMin, rect.xMax);
            p.y = Mathf.Clamp(p.y, rect.yMin, rect.yMax);
            SetPosition(marker.rectTransform, p);
        }

        private void PlaceMini(Image marker, bool visible, Vector3 position, bool pinToEdge = false)
        {
            Vector2 local = minimap.WorldToView(position);
            visible &= pinToEdge || local.sqrMagnitude <= 1f;
            SetActive(marker.gameObject, visible);
            if (!visible) return;
            float margin = marker.rectTransform.sizeDelta.x * .72f;
            SetPosition(marker.rectTransform, Vector2.ClampMagnitude(local * RadarRadius, RadarRadius - margin));
        }

        private static void SetHeading(Image arrow, float degrees)
        {
            Quaternion rotated = Quaternion.Euler(0f, 0f, -degrees);
            if (arrow.rectTransform.localRotation != rotated) arrow.rectTransform.localRotation = rotated;
        }

        private void ClearMapState()
        {
            SetPanel(Panel.None);
            hasWaypoint = false;
            mapVehicleCount = 0;
            nextMapVehiclePoll = 0f;
            if (miniZones != null) miniZones.SetZones(Vector3.zero, Vector3.zero);
            if (overviewZones != null) overviewZones.SetZones(Vector3.zero, Vector3.zero);
            if (miniPin != null) SetActive(miniPin.gameObject, false);
            if (overviewPin != null) SetActive(overviewPin.gameObject, false);
            if (overviewDrop != null) SetActive(overviewDrop.gameObject, false);
            foreach (Image marker in miniVehicles) if (marker != null) SetActive(marker.gameObject, false);
            foreach (Image marker in miniThreats) if (marker != null) SetActive(marker.gameObject, false);
            foreach (Image marker in overviewVehicles) if (marker != null) SetActive(marker.gameObject, false);
            foreach (Image marker in overviewThreats) if (marker != null) SetActive(marker.gameObject, false);
            foreach (Image marker in overviewSounds) if (marker != null) SetActive(marker.gameObject, false);
        }
    }

    internal sealed class AarisMapWaypointInput : MonoBehaviour, IPointerClickHandler
    {
        private AarisTacticalAwareness owner;
        internal void Bind(AarisTacticalAwareness awareness) => owner = awareness;
        public void OnPointerClick(PointerEventData data)
        {
            if (owner != null && data != null && data.button == PointerEventData.InputButton.Left)
                owner.PlaceMapWaypoint(data.position, data.pressEventCamera);
        }
    }
}
