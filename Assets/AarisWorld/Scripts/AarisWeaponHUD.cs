using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    /// <summary>Two fixed, directly selectable weapon slots and contextual loot.</summary>
    public sealed class AarisWeaponHUD : MonoBehaviour
    {
        private static AarisWeaponHUD instance;
        private readonly List<RectTransform> hitRects = new List<RectTransform>(8);
        private readonly Image[] hitMarkerStrokes = new Image[2];
        private static readonly Color NormalHitTint = new Color(1f, .98f, .88f, 1f);
        private static readonly Color CriticalHitTint = new Color(1f, .07f, .05f, 1f);
        private static readonly Vector3 CriticalHitScale = Vector3.one * 1.2f;
        private readonly WeaponSlot[] slots = new WeaponSlot[2];
        private AarisWeaponInventory inventory;
        private AarisWeaponPickup shownWeapon;
        private AarisSupplyKind? shownSupply;
        private int shownCandidateIndex;
        private bool shownCrate, shownSwap;
        private Button aimButton, reloadButton, dropButton, fistButton, pickupButton;
        private Text pickupAction, pickupName, opticPower;
        private Image aimBacking, reloadProgress, pickupGlyph, lootPreview;
        private RectTransform hitMarker;
        private float hitMarkerUntil, criticalHitMarkerUntil;
        private Canvas canvas;
        private RectTransform safeRoot;
        private Vector2 previousScreen;
        private Rect previousSafe;
        private float nextSafeAreaPollAt;
        private static readonly string[] AmmoNumbers = CreateAmmoNumbers();

        private sealed class WeaponSlot
        {
            internal Button button;
            internal Image plate, silhouette;
            internal Text magazine, reserve;
            internal GameObject separator;
        }

        private static string[] CreateAmmoNumbers()
        {
            var labels = new string[1000];
            for (int i = 0; i < labels.Length; i++) labels[i] = i.ToString();
            return labels;
        }

        internal static string AmmoNumber(int count) =>
            count >= AmmoNumbers.Length ? "999+" : AmmoNumbers[Mathf.Max(0, count)];

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            EnsureForPlayer(FindFirstObjectByType<AarisThirdPersonPlayer>());
        }

        internal static void EnsureForPlayer(AarisThirdPersonPlayer player)
        {
            if (player == null || FindFirstObjectByType<AarisWeaponHUD>() != null) return;
            var inv = player.GetComponent<AarisWeaponInventory>();
            if (inv == null) inv = player.gameObject.AddComponent<AarisWeaponInventory>();
            var go = new GameObject("Aaris Weapon Utility HUD");
            var ui = go.AddComponent<AarisWeaponHUD>();
            ui.Create(inv);
        }

        private void Create(AarisWeaponInventory inv)
        {
            instance = this;
            inventory = inv;
            if (FindFirstObjectByType<EventSystem>() == null)
            {
                var system = new GameObject("Aaris Input EventSystem");
                system.AddComponent<EventSystem>();
                system.AddComponent<StandaloneInputModule>();
            }
            var go = new GameObject("Weapon Canvas",
                typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler),
                typeof(GraphicRaycaster));
            go.transform.SetParent(transform, false);
            canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 181;
            var scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(960, 540);
            scaler.matchWidthOrHeight = .5f;

            var area = new GameObject("Safe Area", typeof(RectTransform));
            area.transform.SetParent(go.transform, false);
            safeRoot = area.GetComponent<RectTransform>();
            slots[0] = CreateSlot(0, new Vector2(-103f, -54f));
            slots[1] = CreateSlot(1, new Vector2(-103f, -112f));
            fistButton = AddControl("Unarmed", Vector2.one, new Vector2(-226f, -112f),
                52f, AarisMobileHudStyle.Icon.Fist, Color.white, () => inventory.SelectFists(), out _);
            dropButton = AddControl("Drop active weapon", Vector2.one, new Vector2(-287f, -54f),
                52f, AarisMobileHudStyle.Icon.Drop, AarisMobileHudStyle.Danger,
                () => inventory.DropCurrent(), out _);
            aimButton = AddControl("Aim", new Vector2(1f, .5f), new Vector2(-68f, 56f),
                68f, AarisMobileHudStyle.Icon.Aim, Color.white, () => inventory.ToggleAim(), out aimBacking);
            // Show the fitted magnification at draw time, outside the
            // sight line. This shares the existing font and aim button.
            opticPower = AarisMobileHudStyle.Number(aimBacking.transform, "Fitted optic",
                new Vector2(0f, -23f), new Vector2(48f, 18f), 13);
            if (opticPower.font != null)
                opticPower.font.RequestCharactersInTexture("1246X", opticPower.fontSize, opticPower.fontStyle);
            opticPower.color = AarisMobileHudStyle.Cool;
            opticPower.raycastTarget = false;
            reloadButton = AddControl("Reload", new Vector2(1f, .5f), new Vector2(-249f, -94f),
                66f, AarisMobileHudStyle.Icon.Reload, Color.white, () => inventory.Reload(), out Image reloadBacking);

            reloadProgress = AarisMobileHudStyle.Graphic(reloadBacking.transform, "Reload progress",
                Vector2.one * .5f, Vector2.zero, Vector2.one * 64f, AarisHudGlyphs.Optic,
                AarisMobileHudStyle.Cool);
            // The changing non-interactive ring should not rebatch every button.
            reloadProgress.gameObject.AddComponent<Canvas>();
            reloadProgress.type = Image.Type.Filled;
            reloadProgress.fillMethod = Image.FillMethod.Radial360;
            reloadProgress.fillOrigin = (int)Image.Origin360.Top;
            reloadProgress.enabled = false;

            var pickup = AarisMobileHudStyle.Backing(safeRoot, "Ground loot", new Vector2(.5f, 0f),
                new Vector2(-156f, 99f), new Vector2(108f, 61f), true, AarisMobileHudStyle.Mint);
            pickupGlyph = AarisMobileHudStyle.Symbol(pickup.transform,
                AarisMobileHudStyle.SpriteFor(AarisMobileHudStyle.Icon.Pick),
                new Vector2(-26f, 15f), new Vector2(24f, 24f), Color.white);
            lootPreview = AarisMobileHudStyle.Symbol(pickup.transform,
                AarisMobileHudStyle.Weapon(null), new Vector2(24f, 15f), new Vector2(30f, 30f), Color.white);
            pickupName = AarisMobileHudStyle.Number(pickup.transform, "Item",
                new Vector2(0f, -4f), new Vector2(100f, 13f), 11);
            pickupName.resizeTextForBestFit = true;
            pickupName.resizeTextMinSize = 8;
            pickupName.resizeTextMaxSize = 11;
            pickupAction = AarisMobileHudStyle.Number(pickup.transform, "Action",
                new Vector2(0f, -19f), new Vector2(102f, 17f), 14);
            pickupButton = AarisMobileHudStyle.BindButton(pickup, TakeShownPickup);
            hitRects.Add(pickup.rectTransform);
            pickup.gameObject.SetActive(false);

            CreateHitMarker(go.transform);
            AarisHudGlyphs.ApplyCanvasShader(go.transform);
            UpdateArea(true);
            RefreshControls();
            // Build the small native UI mesh now, before the first hit.
            hitMarker.gameObject.SetActive(true);
            Canvas.ForceUpdateCanvases();
            hitMarker.gameObject.SetActive(false);
        }

        private Button AddControl(string name, Vector2 anchor, Vector2 offset, float size,
            AarisMobileHudStyle.Icon symbol, Color tint, UnityEngine.Events.UnityAction onClick, out Image background)
        {
            background = AarisMobileHudStyle.Backing(safeRoot, name, anchor, offset, Vector2.one * size, false, tint);
            AarisMobileHudStyle.Symbol(background.transform, AarisMobileHudStyle.SpriteFor(symbol),
                Vector2.zero, Vector2.one * (size * .69f), Color.white);
            hitRects.Add(background.rectTransform);
            return AarisMobileHudStyle.BindButton(background, onClick);
        }

        private WeaponSlot CreateSlot(int index, Vector2 offset)
        {
            var plate = AarisMobileHudStyle.Backing(safeRoot, index == 0 ? "Weapon slot 1" : "Weapon slot 2",
                Vector2.one, offset, new Vector2(176f, 52f), true, AarisMobileHudStyle.Inactive);
            var slot = new WeaponSlot { plate = plate };
            slot.button = AarisMobileHudStyle.BindButton(plate, () => inventory.SelectSlot(index));
            slot.silhouette = AarisMobileHudStyle.Symbol(plate.transform, AarisMobileHudStyle.Weapon(null),
                new Vector2(-45f, 0f), Vector2.one * 66f, Color.white);
            // Numeric geometry is independent of the button plate and glyph.
            var counters = AarisMobileHudStyle.Place(plate.transform, "Changing ammo labels",
                Vector2.one * .5f, new Vector2(31f, 0f), new Vector2(96f, 42f));
            counters.gameObject.AddComponent<Canvas>();
            slot.magazine = AarisMobileHudStyle.Number(counters, "Magazine", new Vector2(-20f, 0f),
                new Vector2(43f, 29f), 18, TextAnchor.MiddleRight);
            slot.reserve = AarisMobileHudStyle.Number(counters, "Reserve", new Vector2(25f, 0f),
                new Vector2(38f, 29f), 13, TextAnchor.MiddleLeft);
            slot.reserve.color = AarisMobileHudStyle.Cool;
            var divider = AarisMobileHudStyle.Number(counters, "Ammo separator", Vector2.zero,
                new Vector2(12f, 22f), 12);
            divider.text = "/";
            slot.separator = divider.gameObject;
            hitRects.Add(plate.rectTransform);
            return slot;
        }

        // Prebuilt overlay: no object creation, raycast or GC during firing.
        private void CreateHitMarker(Transform parent)
        {
            var root = new GameObject("Confirmed damage marker", typeof(RectTransform));
            root.transform.SetParent(parent, false);
            root.AddComponent<Canvas>();
            hitMarker = root.GetComponent<RectTransform>();
            hitMarker.anchorMin = hitMarker.anchorMax = new Vector2(.5f, .5f);
            hitMarker.pivot = new Vector2(.5f, .5f);
            hitMarker.anchoredPosition = Vector2.zero;
            hitMarker.sizeDelta = new Vector2(26f, 26f);
            for (int i = 0; i < 2; i++)
            {
                var stroke = new GameObject("Hit stroke", typeof(RectTransform), typeof(AarisHitStroke));
                stroke.transform.SetParent(hitMarker, false);
                var rect = stroke.GetComponent<RectTransform>();
                rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
                rect.anchoredPosition = Vector2.zero;
                rect.sizeDelta = new Vector2(32f, 3f);
                rect.localRotation = Quaternion.Euler(0f, 0f, i == 0 ? 45f : -45f);
                var graphic = stroke.GetComponent<Image>();
                graphic.color = NormalHitTint;
                graphic.raycastTarget = false;
                hitMarkerStrokes[i] = graphic;
            }
            root.SetActive(false);
        }

        public static void NotifyHit(GameObject attacker, bool headshot = false)
        {
            AarisAudioDirector.HitConfirmed(attacker, headshot);
            if (instance == null || attacker == null ||
                instance.inventory == null ||
                attacker != instance.inventory.gameObject ||
                instance.hitMarker == null ||
                !instance.isActiveAndEnabled || Time.timeScale <= 0f) return;
            float now = Time.unscaledTime;
            // Headshot pellets keep their critical cue even if a later body
            // pellet arrives in the same shotgun shot.
            if (headshot) instance.criticalHitMarkerUntil = now + 0.21f;
            bool critical = now < instance.criticalHitMarkerUntil;
            instance.hitMarker.localScale = critical ? CriticalHitScale : Vector3.one;
            Color tint = critical ? CriticalHitTint : NormalHitTint;
            for (int i = 0; i < instance.hitMarkerStrokes.Length; i++)
            {
                Image stroke = instance.hitMarkerStrokes[i];
                if (stroke != null && stroke.color != tint) stroke.color = tint;
            }
            instance.hitMarkerUntil = Mathf.Max(instance.hitMarkerUntil,
                now + (critical ? 0.21f : 0.13f));
            if (!instance.hitMarker.gameObject.activeSelf)
                instance.hitMarker.gameObject.SetActive(true);
        }

        private void UpdateArea(bool force)
        {
            Vector2 screen = new Vector2(Screen.width, Screen.height);
            if (!force && previousScreen == screen &&
                Time.unscaledTime < nextSafeAreaPollAt) return;
            nextSafeAreaPollAt = Time.unscaledTime + 0.4f;
            Rect safe = AarisMobileHudStyle.SafeArea;
            if (!force && previousScreen == screen && previousSafe == safe) return;
            previousScreen = screen;
            previousSafe = safe;
            if (Screen.width == 0 || Screen.height == 0) return;
            safeRoot.anchorMin = new Vector2(safe.xMin / Screen.width, safe.yMin / Screen.height);
            safeRoot.anchorMax = new Vector2(safe.xMax / Screen.width, safe.yMax / Screen.height);
            safeRoot.offsetMin = safeRoot.offsetMax = Vector2.zero;
        }

        private void LateUpdate()
        {
            if (canvas == null || !canvas.isActiveAndEnabled) return;
            UpdateArea(false);
            if (hitMarker != null && hitMarker.gameObject.activeSelf &&
                Time.unscaledTime >= hitMarkerUntil)
                hitMarker.gameObject.SetActive(false);
            RefreshControls();
        }

        private void RefreshControls()
        {
            bool usable = inventory != null && inventory.ShowWeaponControls;
            bool armed = usable && inventory.HasGun;
            SetVisible(aimButton, armed);
            SetVisible(reloadButton, armed);
            SetVisible(dropButton, armed);
            SetVisible(fistButton, usable && inventory.HasAnyGun);
            Color fistsTint = usable && inventory.FistMode ? AarisMobileHudStyle.Warm : Color.white;
            if (fistButton.targetGraphic.color != fistsTint) fistButton.targetGraphic.color = fistsTint;
            for (int i = 0; i < slots.Length; i++)
            {
                var slot = slots[i];
                SetVisible(slot.button, usable);
                if (usable) DrawSlot(slot, inventory.GunInSlot(i), inventory.SelectedSlot == i);
            }

            shownCrate = usable && inventory.CratePickupAvailable;
            shownSupply = usable && !shownCrate ? inventory.NearbySupply : null;
            shownWeapon = usable && !shownCrate && !shownSupply.HasValue ? inventory.NearbyWeapon : null;
            shownCandidateIndex = shownWeapon != null ? shownWeapon.CandidateIndex : 0;
            shownSwap = shownWeapon != null && inventory.RequiresExchangeDrop;
            bool pickup = shownCrate || shownSupply.HasValue || shownWeapon != null;
            SetVisible(pickupButton, pickup);
            if (pickup)
            {
                Sprite symbol = AarisMobileHudStyle.SpriteFor(shownSwap ? AarisMobileHudStyle.Icon.Swap :
                    AarisMobileHudStyle.Icon.Pick);
                Sprite preview = shownCrate ? AarisMobileHudStyle.SpriteFor(AarisMobileHudStyle.Icon.Crate) :
                    shownSupply.HasValue ? AarisMobileHudStyle.SpriteFor(AarisMobileHudStyle.Supply(shownSupply.Value)) :
                        AarisMobileHudStyle.Weapon(shownWeapon.Spec);
                string action = shownSwap ? "SWAP" : shownCrate ? "OPEN" : "PICK UP";
                string item = shownCrate ? "Loot crate" : shownSupply.HasValue
                    ? GroundSupplyName(shownSupply.Value) : shownWeapon.Spec.displayName;
                if (pickupAction.text != action) pickupAction.text = action;
                if (pickupName.text != item) pickupName.text = item;
                if (pickupGlyph.sprite != symbol) pickupGlyph.sprite = symbol;
                if (lootPreview.sprite != preview) lootPreview.sprite = preview;
                Color tint = shownSwap ? AarisMobileHudStyle.Warm : AarisMobileHudStyle.Mint;
                if (pickupButton.targetGraphic.color != tint) pickupButton.targetGraphic.color = tint;
            }

            if (!armed) return;
            Color aimTint = inventory.Aiming ? AarisMobileHudStyle.Cool : Color.white;
            if (aimBacking.color != aimTint) aimBacking.color = aimTint;
            var active = inventory.Current;
            string power = active.Spec.scopePower switch
            {
                6 => "6X", 4 => "4X", 2 => "2X", 1 => "1X", _ => ""
            };
            if (opticPower.text != power) opticPower.text = power;
            if (reloadProgress.enabled != active.Reloading) reloadProgress.enabled = active.Reloading;
            if (active.Reloading)
            {
                float fraction = 1f - active.ReloadTimeLeft / active.Spec.reloadSeconds;
                // Quantize the ring to avoid rebuilding its sub-mesh for
                // imperceptible fractional updates on high refresh displays.
                reloadProgress.fillAmount = Mathf.Clamp01(Mathf.Round(fraction * 32f) / 32f);
            }
        }

        private static string GroundSupplyName(AarisSupplyKind kind)
        {
            switch (kind)
            {
                case AarisSupplyKind.Medkit: return "Medkit";
                case AarisSupplyKind.Helmet: return "Helmet";
                case AarisSupplyKind.Backpack: return "Backpack";
                case AarisSupplyKind.VestKit: return "Vest";
                case AarisSupplyKind.GlooCanister: return "Gloo Wall";
                case AarisSupplyKind.FragPickup: return "Grenade";
                case AarisSupplyKind.Ammo: return "Ammo";
                default: return "Supplies";
            }
        }

        private void TakeShownPickup()
        {
            if (inventory != null && pickupButton.isActiveAndEnabled)
                inventory.RequestContextPickup(shownCrate, shownSupply, shownWeapon, shownCandidateIndex, shownSwap);
        }

        private static void DrawSlot(WeaponSlot slot, AarisEquippedGun gun, bool selected)
        {
            Color tint = selected ? AarisMobileHudStyle.Warm :
                gun != null ? Color.white : AarisMobileHudStyle.Inactive;
            if (slot.plate.color != tint) slot.plate.color = tint;
            var desired = AarisMobileHudStyle.Weapon(gun != null ? gun.Spec : null);
            if (slot.silhouette.sprite != desired) slot.silhouette.sprite = desired;
            if (slot.silhouette.color != tint) slot.silhouette.color = tint;
            if (slot.button.interactable != (gun != null)) slot.button.interactable = gun != null;
            if (slot.separator.activeSelf != (gun != null)) slot.separator.SetActive(gun != null);
            string magazine = gun != null ? AmmoNumber(gun.Magazine) : "";
            string reserve = gun != null ? AmmoNumber(gun.Reserve) : "";
            if (slot.magazine.text != magazine) slot.magazine.text = magazine;
            if (slot.reserve.text != reserve) slot.reserve.text = reserve;
        }

        private static void SetVisible(Button button, bool visible)
        {
            if (button.gameObject.activeSelf != visible) button.gameObject.SetActive(visible);
        }

        public static bool CapturesScreenPosition(Vector2 screenPosition)
        {
            // PICK must also consume touch when the player is unarmed.
            if (instance == null || !instance.isActiveAndEnabled || instance.canvas == null ||
                !instance.canvas.isActiveAndEnabled) return false;
            foreach (var rect in instance.hitRects)
                if (rect != null && rect.gameObject.activeInHierarchy &&
                    RectTransformUtility.RectangleContainsScreenPoint(rect, screenPosition, null))
                    return true;
            return false;
        }

        private void OnEnable()
        {
            // OnDisable clears the singleton used by touch capture, but the
            // scene-load bootstrap will not re-run on a HUD reactivation.
            // OnEnable also runs before Create() on initial AddComponent:
            // only reclaim a fully constructed canvas, never another HUD.
            if (canvas == null || (instance != null && instance != this)) return;
            instance = this;
            UpdateArea(true);
        }

        private void OnDisable()
        {
            if (hitMarker != null) hitMarker.gameObject.SetActive(false);
            hitMarkerUntil = criticalHitMarkerUntil = 0f;
            if (instance == this) instance = null;
        }
    }

    // Two diagonals with an open centre. Both use the same white UI texture
    // and a one-pixel dark keyline so a hit stays legible over sky or foliage.
    internal sealed class AarisHitStroke : Image
    {
        protected override void OnPopulateMesh(VertexHelper vertices)
        {
            vertices.Clear();
            float radius = rectTransform.rect.width * .5f;
            for (int side = -1; side <= 1; side += 2)
            {
                float left = side < 0 ? -radius : 7f;
                float right = side < 0 ? -7f : radius;
                Strip(vertices, left - 1f, right + 1f, 2.25f, new Color32(11, 16, 21, 226));
                Strip(vertices, left, right, 1.25f, color);
            }
        }

        private static void Strip(VertexHelper mesh, float left, float right, float half, Color32 tint)
        {
            int v = mesh.currentVertCount;
            mesh.AddVert(new Vector3(left, -half), tint, Vector2.zero);
            mesh.AddVert(new Vector3(left, half), tint, Vector2.zero);
            mesh.AddVert(new Vector3(right, half), tint, Vector2.zero);
            mesh.AddVert(new Vector3(right, -half), tint, Vector2.zero);
            mesh.AddTriangle(v, v + 1, v + 2);
            mesh.AddTriangle(v, v + 2, v + 3);
        }
    }
}
