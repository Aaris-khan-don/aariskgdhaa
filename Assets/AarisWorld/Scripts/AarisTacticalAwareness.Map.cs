using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    public sealed partial class AarisTacticalAwareness
    {
        private enum Panel { None, Map, Bag, Leave }

        private const int VehicleMarkerCount = 10;
        private static readonly Color MapInk = new Color(.91f, .95f, .98f);
        private static readonly Color VehicleInk = new Color(.38f, .92f, .73f);
        private static readonly Color DropInk = new Color(1f, .77f, .20f);
        private static readonly Color PinInk = new Color(.92f, .55f, 1f);
        private readonly Vector3[] mapVehicles = new Vector3[VehicleMarkerCount];
        private readonly Image[] miniVehicles = new Image[VehicleMarkerCount];
        private readonly Image[] overviewVehicles = new Image[VehicleMarkerCount];
        private static readonly Color AttackerInk = new Color(1f, .13f, .20f);
        private readonly Image[] miniAttackers = new Image[2];
        private readonly Image[] attackerBearings = new Image[2];
        private readonly Image[] overviewAttackers = new Image[2];
        private Image overviewBounty;
        private readonly AarisTacticalSoundEvent[] overviewEvents = new AarisTacticalSoundEvent[SoundDisplayCount];
        private readonly Image[] overviewSounds = new Image[SoundDisplayCount];
        private readonly BagWeapon[] bagWeapons = new BagWeapon[2];
        private readonly Text[] bagValues = new Text[7];
        private readonly Button[] bagDrops = new Button[6];
        private static readonly AarisSupplyKind[] BagKinds =
        {
            AarisSupplyKind.Backpack, AarisSupplyKind.Helmet, AarisSupplyKind.VestKit,
            AarisSupplyKind.Medkit, AarisSupplyKind.GlooCanister, AarisSupplyKind.FragPickup
        };

        private sealed class BagWeapon
        {
            internal Image plate, silhouette;
            internal Text magazine, reserve;
            internal Button drop, dropAmmo;
        }

        private Image miniPlayer, overviewPlayer, miniPin, overviewPin, overviewDrop;
        private Text miniNorth;
        private RectTransform mapButton, bagButton, overlaySafe, mapPage, bagPage, overview;
        private RawImage overviewTerrain;
        private Canvas overlayCanvas;
        private Image overlayShade;
        private RectTransform leavePage;
        private Text leaveMessage;
        private const string LeaveNotice = "The match is still live. Leaving ends this round.";
        private AarisWeaponInventory panelInventory;
        private AarisOfflineTacticalHUD panelSupplies;
        private AarisVehicleSession panelVehicle;
        private Panel openPanel;
        private bool hasWaypoint;
        private Vector3 waypoint;
        private float nextMapVehiclePoll;
        private int mapVehicleCount;
        private Image overviewGarage, overviewShoulder;
        private Vector3 garageHint, shoulderHint;
        private bool showGarage, showShoulder;

        internal static bool BlocksPlayerInput(Transform actor) =>
            instance != null && instance.transform == actor && instance.openPanel != Panel.None;

        internal static bool IsBagOpen(Transform actor) =>
            instance != null && instance.transform == actor && instance.openPanel == Panel.Bag;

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
            for (int i = 0; i < VehicleMarkerCount; i++)
                miniVehicles[i] = MapMarker(radarRoot, "Nearby vehicle", 7f, VehicleInk);
            miniPin = MapMarker(radarRoot, "Waypoint", 9f, PinInk);
            miniPlayer = Icon(radarRoot, "You", new Vector2(22f, 22f),
                AarisMobileHudStyle.SpriteFor(AarisMobileHudStyle.Icon.Compass));
            for (int i = 0; i < miniAttackers.Length; i++)
            {
                miniAttackers[i] = MapMarker(radarRoot, "Engaged rival", 8f, AttackerInk);
                Image arrow = Icon(radarRoot, "Attacker direction", Vector2.one * 14f,
                    AarisHudGlyphs.VehicleChevrons);
                arrow.color = AttackerInk;
                arrow.gameObject.AddComponent<Outline>().effectColor = new Color(.12f, .02f, .03f, .9f);
                arrow.gameObject.SetActive(false);
                attackerBearings[i] = arrow;
            }
            miniNorth = Label(radarRoot, "North", new Vector2(.5f, .5f), new Vector2(14f, 14f),
                new Vector2(0f, 46f), 12);
            miniNorth.text = "N";
            miniNorth.fontStyle = FontStyle.Bold;

            mapButton = Rect(radarRoot, "Open map", Vector2.one * .5f, new Vector2(124f, 124f), Vector2.zero);
            var hit = mapButton.gameObject.AddComponent<Image>();
            hit.color = Color.clear;
            var tap = mapButton.gameObject.AddComponent<Button>();
            tap.targetGraphic = hit;
            tap.transition = Selectable.Transition.None;
            tap.onClick.AddListener(() => SetPanel(Panel.Map));
            bagButton = PanelButton(safeRoot, "BAG", Vector2.one, new Vector2(52f, 52f),
                new Vector2(-226f, -54f), AarisMobileHudStyle.Icon.Bag,
                () => SetPanel(Panel.Bag)).GetComponent<RectTransform>();

            var overlayObject = new GameObject("Match panels", typeof(RectTransform),
                typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster), typeof(Image));
            // The panel starts closed. Attach its pages without enabling
            // their text, buttons and raycast targets during world activation.
            overlayObject.SetActive(false);
            overlayObject.transform.SetParent(transform, false);
            overlayCanvas = overlayObject.GetComponent<Canvas>();
            overlayCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            overlayCanvas.sortingOrder = 300;
            var scaler = overlayObject.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(960f, 540f);
            scaler.matchWidthOrHeight = .5f;
            overlayShade = overlayObject.GetComponent<Image>();
            overlayShade.color = new Color(.026f, .041f, .06f);
            overlaySafe = Rect(overlayObject.transform, "Panel safe area", Vector2.zero, Vector2.zero, Vector2.zero);
            Stretch(overlaySafe);
            BuildOverview(CreatePage("Island map", "MAP"));
            BuildBag(CreatePage("Inventory", "BAG"));
            if (gameObject.scene.path == AarisMatchLoading.WorldScenePath &&
                SceneUtility.GetBuildIndexByScenePath(AarisMatchLoading.LaunchScenePath) >= 0)
                BuildLeaveControls();
            AarisHudGlyphs.ApplyCanvasShader(overlayObject.transform);
        }

        private void BuildLeaveControls()
        {
            var center = Vector2.one * .5f;
            var slate = new Color(.11f, .21f, .28f);
            var amber = new Color(1f, .76f, .24f);
            var ink = new Color(.045f, .06f, .085f);
            Choice(mapPage, "Leave match", "LEAVE MATCH", Vector2.up,
                new Vector2(185f, -34f), new Vector2(148f, 48f), slate, Color.white,
                () => SetPanel(Panel.Leave));

            leavePage = Rect(overlaySafe, "Leave confirmation", center, new Vector2(510f, 220f), Vector2.zero);
            var panel = leavePage.gameObject.AddComponent<Image>();
            panel.color = new Color(.045f, .084f, .12f);
            panel.raycastTarget = false;
            AarisMobileHudStyle.Graphic(leavePage, "Accent", new Vector2(.5f, 1f),
                new Vector2(0f, -2f), new Vector2(510f, 4f), null, amber);
            var title = Label(leavePage, "Question", center, new Vector2(470f, 48f), new Vector2(0f, 55f), 30);
            title.fontStyle = FontStyle.Bold;
            title.text = "LEAVE MATCH?";
            leaveMessage = Label(leavePage, "Notice", center, new Vector2(470f, 46f), Vector2.zero, 18);
            leaveMessage.color = new Color(.78f, .87f, .92f);
            Choice(leavePage, "Confirm leave", "LEAVE", center, new Vector2(-116f, -61f),
                new Vector2(214f, 56f), slate, Color.white, ConfirmLeave);
            Choice(leavePage, "Stay", "KEEP PLAYING", center, new Vector2(116f, -61f),
                new Vector2(214f, 56f), amber, ink, () => SetPanel(Panel.None));
            leavePage.gameObject.SetActive(false);
        }

        private static void Choice(Transform parent, string name, string caption, Vector2 anchor,
            Vector2 offset, Vector2 size, Color fill, Color ink, UnityEngine.Events.UnityAction click)
        {
            var hit = AarisMobileHudStyle.Graphic(parent, name, anchor, offset, size, null, fill);
            hit.raycastTarget = true;
            AarisMobileHudStyle.BindButton(hit, click);
            var label = AarisMobileHudStyle.Number(hit.transform, "Caption", Vector2.zero, size, 17);
            label.text = caption;
            label.color = ink;
        }

        private void ConfirmLeave()
        {
            if (openPanel != Panel.Leave || !CanOpenPanel(Panel.Leave)) return;
            if (matchEnd == null) matchEnd = GetComponent<AarisOfflineMatchEnd>();
            if (matchEnd == null || !matchEnd.TryLeaveToLobby())
                leaveMessage.text = "Lobby unavailable. Keep playing or try again.";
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
            PanelButton(page, "CLOSE", Vector2.one, new Vector2(58f, 58f),
                new Vector2(-46f, -42f), AarisMobileHudStyle.Icon.Close, () => SetPanel(Panel.None));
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
            Color parkingInk = new Color(.44f, .74f, 1f);
            overviewGarage = MapMarker(overview, "Planned garage", 7f, parkingInk);
            overviewShoulder = MapMarker(overview, "Planned roadside parking", 7f, parkingInk);
            for (int i = 0; i < VehicleMarkerCount; i++)
                overviewVehicles[i] = MapMarker(overview, "Nearby vehicle", 8f, VehicleInk);
            for (int i = 0; i < SoundDisplayCount; i++)
                overviewSounds[i] = Icon(overview, "Recent sound", new Vector2(13f, 13f), null);
            overviewDrop = MapMarker(overview, "Airdrop", 11f, DropInk);
            overviewPin = MapMarker(overview, "Waypoint", 12f, PinInk);
            overviewPlayer = Icon(overview, "Player pointer", new Vector2(17f, 17f), AarisHudGlyphs.VehicleChevrons);
            overviewBounty = HuntPin(overview, 14f);
            for (int i = 0; i < overviewAttackers.Length; i++)
                overviewAttackers[i] = MapMarker(overview, "Engaged rival", 8f, AttackerInk);

            AddCardinal(page, "N", new Vector2(.5f, 1f), new Vector2(0f, -52f));
            AddCardinal(page, "S", new Vector2(.5f, 0f), new Vector2(0f, 50f));
            AddCardinal(page, "W", new Vector2(0f, .5f), new Vector2(36f, 0f));
            AddCardinal(page, "E", new Vector2(1f, .5f), new Vector2(-36f, 0f));
            var legend = Label(page, "Map legend", new Vector2(.5f, 0f), new Vector2(570f, 24f),
                new Vector2(0f, 24f), 14);
            legend.supportRichText = true;
            legend.text = "<color=#FF2133>Attacker</color>   <color=#FF521C>Live target</color>   " +
                "<color=#FFC433>Airdrop</color>   <color=#61EBBA>Vehicle</color>   <color=#70BDFF>Parking</color>   <color=#EB8CFF>Waypoint</color>";
            PanelButton(page, "CLEAR PIN", Vector2.zero, new Vector2(56f, 56f),
                new Vector2(47f, 46f), AarisMobileHudStyle.Icon.ClearPin, () => hasWaypoint = false);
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
            var weaponColumn = Rect(page, "Carried weapons", Vector2.one * .5f,
                new Vector2(228f, 306f), new Vector2(-140f, -11f));
            for (int i = 0; i < bagWeapons.Length; i++)
            {
                int slot = i;
                var card = AarisMobileHudStyle.Backing(weaponColumn, "Weapon " + (i + 1),
                    Vector2.one * .5f, new Vector2(0f, 78f - i * 154f),
                    new Vector2(228f, 140f), true, AarisMobileHudStyle.Inactive);
                card.raycastTarget = false;
                var item = bagWeapons[i] = new BagWeapon { plate = card };
                item.silhouette = AarisMobileHudStyle.Symbol(card.transform,
                    AarisMobileHudStyle.Weapon(null), new Vector2(-29f, 36f),
                    new Vector2(100f, 100f), Color.white);
                item.drop = PanelButton(card.transform, "Drop gun", Vector2.one * .5f,
                    new Vector2(49f, 49f), new Vector2(78f, 36f), AarisMobileHudStyle.Icon.Drop,
                    () =>
                    {
                        if (panelInventory != null && panelInventory.DropSlotFromBag(slot)) DrawBag();
                    }, AarisMobileHudStyle.Danger);
                AarisMobileHudStyle.Symbol(card.transform, AarisMobileHudStyle.SpriteFor(AarisMobileHudStyle.Icon.Ammo),
                    new Vector2(-82f, -36f), new Vector2(34f, 34f), AarisMobileHudStyle.Cool);
                item.magazine = AarisMobileHudStyle.Number(card.transform, "Magazine", new Vector2(-40f, -36f),
                    new Vector2(42f, 26f), 19);
                var divider = AarisMobileHudStyle.Number(card.transform, "Separator", new Vector2(-9f, -36f),
                    new Vector2(19f, 26f), 14);
                divider.text = "/";
                item.reserve = AarisMobileHudStyle.Number(card.transform, "Reserve", new Vector2(23f, -36f),
                    new Vector2(44f, 26f), 17);
                item.reserve.color = AarisMobileHudStyle.Cool;
                item.dropAmmo = PanelButton(card.transform, "Drop reserve ammo", Vector2.one * .5f,
                    new Vector2(49f, 49f), new Vector2(78f, -36f), AarisMobileHudStyle.Icon.Drop,
                    () =>
                    {
                        if (panelInventory != null && panelSupplies != null &&
                            panelSupplies.DropBagAmmo(panelInventory.GunInSlot(slot))) DrawBag();
                    }, AarisMobileHudStyle.Danger);
            }

            var supplyColumn = Rect(page, "Carried supplies", Vector2.one * .5f,
                new Vector2(250f, 350f), new Vector2(128f, -11f));
            for (int i = 0; i < bagValues.Length; i++)
            {
                var symbol = i < BagKinds.Length ? AarisMobileHudStyle.Supply(BagKinds[i]) : AarisMobileHudStyle.Icon.Medkit;
                float y = 153f - 51f * i;
                var row = AarisMobileHudStyle.Backing(supplyColumn, i < BagKinds.Length ? BagKinds[i].ToString() : "Health",
                    Vector2.one * .5f, new Vector2(0f, y), new Vector2(248f, 44f), true, AarisMobileHudStyle.Inactive);
                row.raycastTarget = false;
                AarisMobileHudStyle.Symbol(row.transform, AarisMobileHudStyle.SpriteFor(symbol),
                    new Vector2(-90f, 0f), Vector2.one * 33f, Color.white);
                bagValues[i] = AarisMobileHudStyle.Number(row.transform, "Quantity", new Vector2(-3f, 0f),
                    new Vector2(99f, 34f), 19);
                if (i >= BagKinds.Length)
                {
                    row.color = AarisMobileHudStyle.Mint;
                    bagValues[i].color = AarisMobileHudStyle.Mint;
                    continue;
                }
                AarisSupplyKind kind = BagKinds[i];
                bagDrops[i] = PanelButton(row.transform, "Drop " + kind, Vector2.one * .5f,
                    new Vector2(47f, 45f), new Vector2(91f, 0f), AarisMobileHudStyle.Icon.Drop,
                    () =>
                    {
                        if (panelSupplies != null && panelSupplies.DropBagSupply(kind)) DrawBag();
                    }, AarisMobileHudStyle.Danger);
            }
        }

        private static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }

        private static Button PanelButton(Transform parent, string name, Vector2 anchor,
            Vector2 size, Vector2 position, AarisMobileHudStyle.Icon icon, UnityEngine.Events.UnityAction action,
            Color? tint = null)
        {
            var fill = AarisMobileHudStyle.Backing(parent, name, anchor, position, size, false,
                tint ?? AarisMobileHudStyle.Cool);
            AarisMobileHudStyle.Symbol(fill.transform, AarisMobileHudStyle.SpriteFor(icon),
                Vector2.zero, Vector2.one * (Mathf.Min(size.x, size.y) * .78f), Color.white);
            return AarisMobileHudStyle.BindButton(fill, action);
        }

        private static Image HuntPin(Transform parent, float diameter)
        {
            var marker = MapMarker(parent, "Live target", diameter, HuntInk);
            marker.gameObject.AddComponent<Canvas>();
            var core = Icon(marker.transform, "Pin centre", Vector2.one * (diameter * .42f), AarisHudGlyphs.Knob);
            core.color = new Color(1f, .93f, .77f);
            return marker;
        }

        private static Image MapMarker(Transform parent, string name, float side, Color color)
        {
            Image marker = Icon(parent, name, Vector2.one * side, AarisHudGlyphs.Knob);
            marker.color = color;
            marker.gameObject.SetActive(false);
            return marker;
        }

        private bool CanOpenPanel(Panel panel) =>
            isActiveAndEnabled && Time.timeScale > 0f && (health == null || !health.IsDead) &&
            (matchEnd == null || !matchEnd.IsFinished) &&
            (drop == null || drop.HasLanded || (panel == Panel.Leave && drop.RouteReady));

        private void HandleBack()
        {
            if (openPanel != Panel.None) SetPanel(Panel.None);
            else if (leavePage != null) SetPanel(Panel.Leave);
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.Escape)) { HandleBack(); return; }
            if (openPanel != Panel.None && !CanOpenPanel(openPanel))
            {
                SetPanel(Panel.None);
                return;
            }
            if (openPanel == Panel.Leave || !CanOpenPanel(Panel.Map)) return;
            if (Input.GetKeyDown(KeyCode.Tab)) SetPanel(openPanel == Panel.Bag ? Panel.None : Panel.Bag);
            if (Input.GetKeyDown(KeyCode.F1)) SetPanel(openPanel == Panel.Map ? Panel.None : Panel.Map);
        }

        private void SetPanel(Panel panel)
        {
            if (panel == openPanel || overlayCanvas == null) return;
            if (panel != Panel.None)
            {
                if (drop == null) drop = GetComponent<AarisOfflineDrop>();
                if (!CanOpenPanel(panel) || openPanel == Panel.Leave) return;
                if (panel == Panel.Leave && leavePage == null) return;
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
            if (drop != null && !drop.HasLanded)
                drop.SetExitPrompt(panel == Panel.Leave);
            openPanel = panel;
            SetActive(overlayCanvas.gameObject, panel != Panel.None);
            SetActive(mapPage.gameObject, panel == Panel.Map);
            SetActive(bagPage.gameObject, panel == Panel.Bag);
            if (leavePage != null)
            {
                overlayShade.color = new Color(.026f, .041f, .06f, panel == Panel.Leave ? .62f : 1f);
                SetActive(leavePage.gameObject, panel == Panel.Leave);
                if (panel == Panel.Leave) leaveMessage.text = LeaveNotice;
            }
            if (panel == Panel.Bag) DrawBag();
            nextHudAt = 0f;
        }

        private void DrawBag()
        {
            for (int i = 0; i < bagWeapons.Length; i++)
            {
                BagWeapon slot = bagWeapons[i];
                AarisEquippedGun gun = panelInventory != null ? panelInventory.GunInSlot(i) : null;
                Sprite sprite = AarisMobileHudStyle.Weapon(gun != null ? gun.Spec : null);
                if (slot.silhouette.sprite != sprite) slot.silhouette.sprite = sprite;
                Color tint = panelInventory != null && panelInventory.SelectedSlot == i
                    ? AarisMobileHudStyle.Warm : AarisMobileHudStyle.Inactive;
                if (slot.plate.color != tint) slot.plate.color = tint;
                SetText(slot.magazine, gun != null ? AarisWeaponHUD.AmmoNumber(gun.Magazine) : "–");
                SetText(slot.reserve, gun != null ? AarisWeaponHUD.AmmoNumber(gun.Reserve) : "–");
                SetActive(slot.drop.gameObject, gun != null);
                SetActive(slot.dropAmmo.gameObject, gun != null && gun.Reserve > 0);
            }

            int pack = panelSupplies != null ? panelSupplies.BackpackLevel : 0;
            int helmet = health != null ? Mathf.CeilToInt(health.HelmetDurability) : 0;
            int vest = health != null ? Mathf.CeilToInt(health.VestDurability) : 0;
            int kits = panelSupplies != null ? panelSupplies.MedkitCount : 0;
            int walls = panelSupplies != null ? panelSupplies.WallCount : 0;
            int grenades = panelSupplies != null ? panelSupplies.GrenadeCount : 0;
            BagQuantity(0, pack, panelSupplies != null && panelSupplies.CanDropBackpack);
            BagQuantity(1, helmet, helmet > 0);
            BagQuantity(2, vest, vest > 0);
            BagQuantity(3, kits, kits > 0);
            BagQuantity(4, walls, walls > 0);
            BagQuantity(5, grenades, grenades > 0);
            SetText(bagValues[6], AarisWeaponHUD.AmmoNumber(health != null ? Mathf.CeilToInt(health.CurrentHealth) : 0));
        }

        private void BagQuantity(int row, int quantity, bool canDrop)
        {
            SetText(bagValues[row], AarisWeaponHUD.AmmoNumber(quantity));
            SetActive(bagDrops[row].gameObject, canDrop);
        }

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
            SetActive(bagButton.gameObject, CanOpenPanel(Panel.Bag) && (panelVehicle == null || !panelVehicle.IsDriving));
            Vector3 playerPosition = transform.position;
            Transform actor = panelVehicle != null && panelVehicle.DrivenCar != null
                ? panelVehicle.DrivenCar.transform : transform;
            float facing = actor.eulerAngles.y;
            SetHeading(miniPlayer, Mathf.DeltaAngle(heading, facing));

            Vector2 north = minimap.WorldToView(playerPosition + Vector3.forward * AarisTacticalMinimap.ViewMetres);
            SetPosition(miniNorth.rectTransform, north.normalized * 45f);

            bool full = openPanel == Panel.Map && minimap.HasTerrain;
            int previousVehicleCount = mapVehicleCount;
            if (Time.unscaledTime >= nextMapVehiclePoll)
            {
                nextMapVehiclePoll = Time.unscaledTime + .2f;
                AarisVehicleWorld world = AarisVehicleWorld.ActiveWorld;
                mapVehicleCount = world != null && world.isActiveAndEnabled
                    ? world.CopyMapVehicles(playerPosition, AarisTacticalMinimap.ViewMetres, mapVehicles) : 0;
                bool hints = full && world != null && world.isActiveAndEnabled;
                showGarage = hints && world.TryParkingHint(playerPosition, false, out garageHint);
                showShoulder = hints && world.TryParkingHint(playerPosition, true, out shoulderHint);
            }
            if (full) DrawOverview(playerPosition, facing);
            if (openPanel == Panel.Bag) DrawBag();

            PlaceMini(miniPin, hasWaypoint, waypoint, true);
            // Confirmed encounters win the two map slots. The compact HUD
            // can fill empty slots from the existing shortlist of gunshots.
            var director = AarisOfflineBRDirector.ForPlayer(transform);
            Camera view = motor != null ? motor.AimCamera : null;
            float now = Time.time;
            int shotIndex = 0;
            Vector2 firstBearing = default;
            for (int i = 0; i < miniAttackers.Length; i++)
            {
                Vector3 enemy = default;
                bool live = director != null && director.TryGetEngagedRival(i, out enemy);
                bool heard = false;
                if (!live && !AarisMobileHudStyle.DetailedHud && director != null)
                {
                    while (shotIndex < sounds.ShotSlots)
                    {
                        AarisTacticalSoundEvent shot = sounds.ShotAt(shotIndex++);
                        if (shot.ExpiresAt <= now) break;
                        if ((shot.Position - playerPosition).sqrMagnitude > shot.Range * shot.Range ||
                            !director.TryGetSeparateShooter(shot.SourceId, out var rival)) continue;
                        live = view != null && view.isActiveAndEnabled &&
                            VisibleShooter(i, true, view, playerPosition, rival, director, shot.Range, out enemy);
                        heard = !live;
                        if (heard) enemy = shot.Position;
                        break;
                    }
                }
                PlaceMini(miniAttackers[i], live, enemy);
                // At ten metres the exact dot is only 4.4 UI units from the
                // centre of the 22-unit player icon. Keep the dot in place
                // and show the attacker's camera-relative bearing on the rim.
                Vector2 direction = live || heard ? minimap.WorldToView(enemy).normalized : Vector2.zero;
                DrawAttackerBearing(attackerBearings[i], direction, firstBearing);
                if (i == 0) firstBearing = direction;
                if (full) PlaceOverview(overviewAttackers[i], live, enemy);
            }
            DrawVehicleMarkers(full, previousVehicleCount);
        }

        private void DrawVehicleMarkers(bool full, int previousCount)
        {
            // MapMarker starts hidden. CopyMapVehicles fills a dense prefix.
            // Retire its old tail once, even if the overview is closed.
            for (int i = mapVehicleCount; i < previousCount; i++)
            {
                SetActive(miniVehicles[i].gameObject, false);
                SetActive(overviewVehicles[i].gameObject, false);
            }
            // Keep projecting every live slot between polls as the camera turns.
            for (int i = 0; i < mapVehicleCount; i++)
            {
                PlaceMini(miniVehicles[i], true, mapVehicles[i]);
                if (full) PlaceOverview(overviewVehicles[i], true, mapVehicles[i]);
            }
        }

        private static void DrawAttackerBearing(Image arrow, Vector2 direction, Vector2 first)
        {
            bool visible = direction.sqrMagnitude > .5f;
            SetActive(arrow.gameObject, visible);
            if (!visible) return;
            // Keep collinear attackers distinct without rotating either cue
            // away from its real bearing. The angular gap is about 16 degrees.
            float radius = Vector2.Dot(first, direction) > .96f ? 41f : 57f;
            SetPosition(arrow.rectTransform, direction * radius);
            SetHeading(arrow, Mathf.Atan2(direction.x, direction.y) * Mathf.Rad2Deg);
        }

        private void DrawOverview(Vector3 playerPosition, float facing)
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
            PlaceOverview(overviewGarage, showGarage, garageHint);
            PlaceOverview(overviewShoulder, showShoulder, shoulderHint);
            PlaceOverview(overviewPlayer, true, playerPosition);
            SetHeading(overviewPlayer, facing);
            PlaceOverview(overviewPin, hasWaypoint, waypoint);
            PlaceOverview(overviewDrop, hasAirdrop, airdropPosition);

            // The full map still shows shots. Only rank its separate list
            // while open, and reuse the detailed HUD list when available.
            bool detailed = AarisMobileHudStyle.DetailedHud;
            var events = detailed ? visibleSounds : overviewEvents;
            int count = detailed ? visibleSoundCount : sounds.CopyVisible(playerPosition, Time.time, events);
            for (int i = 0; i < SoundDisplayCount; i++)
            {
                var sound = events[i];
                Image marker = overviewSounds[i];
                bool live = i < count && sound.ExpiresAt > Time.time;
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
            showGarage = showShoulder = false;
            if (overviewGarage != null) SetActive(overviewGarage.gameObject, false);
            if (overviewShoulder != null) SetActive(overviewShoulder.gameObject, false);
            nextMapVehiclePoll = 0f;
            if (overviewBounty != null) SetActive(overviewBounty.gameObject, false);
            if (miniPin != null) SetActive(miniPin.gameObject, false);
            if (overviewPin != null) SetActive(overviewPin.gameObject, false);
            if (overviewDrop != null) SetActive(overviewDrop.gameObject, false);
            foreach (Image marker in miniVehicles) if (marker != null) SetActive(marker.gameObject, false);
            foreach (Image marker in overviewVehicles) if (marker != null) SetActive(marker.gameObject, false);
            foreach (Image marker in miniAttackers) if (marker != null) SetActive(marker.gameObject, false);
            foreach (Image marker in attackerBearings) if (marker != null) SetActive(marker.gameObject, false);
            foreach (Image marker in overviewAttackers) if (marker != null) SetActive(marker.gameObject, false);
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
