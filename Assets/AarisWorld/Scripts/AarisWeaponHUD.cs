using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    /// <summary>
    /// Compact utility HUD: ADS, PICK, DROP, RELOAD, SWAP and FIST/DRAW.
    /// The original five movement/combat buttons remain unchanged.
    /// PICK is available near reachable floor loot, even with equipped guns.
    /// </summary>
    public sealed class AarisWeaponHUD : MonoBehaviour
    {
        private static AarisWeaponHUD instance;
        private readonly List<RectTransform> hitRects = new List<RectTransform>(6);
        private readonly List<Button> buttons = new List<Button>(6);
        private readonly List<Text> captions = new List<Text>(6);
        // Two prebuilt strokes allow a distinct critical-hit marker with no
        // per-hit GameObjects, materials, or sprite allocations.
        private readonly Image[] hitMarkerStrokes = new Image[2];
        private static readonly Color NormalHitTint = new Color(1f, .86f, .45f, .95f);
        private static readonly Color CriticalHitTint = new Color(1f, .31f, .13f, 1f);
        private AarisWeaponInventory inventory;
        private Text nearbyGunHint;
        private string lastHintPrefix, lastHintName, lastHintSuffix;
        private int lastHintMetres;
        private RectTransform hitMarker;
        private float hitMarkerUntil, criticalHitMarkerUntil;
        private Transform nearbyGunOwner;
        private float nextNearbyGunHintAt;
        private Canvas canvas;
        private RectTransform safeRoot;
        private Vector2 previousScreen;
        private Rect previousSafe;
        private float nextSafeAreaPollAt;
        private int shownMagazine = -1, shownReserve = -1;
        private bool shownReloading;
        private int shownReloadTenths = -1;
        // Separate prebuilt labels avoid an allocated "magazine/reserve"
        // string for every round. One numeric cache serves every weapon;
        // it does not create a magazine-by-reserve matrix.
        private static readonly string[] AmmoNumbers = CreateAmmoNumbers();
        private Text reserveCaption, ammoSeparator;
        private bool ammoCounterVisible;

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
            nearbyGunOwner = inv.transform;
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
            Add("ADS", new Vector2(-309f, -57f), () => inventory.ToggleAim());
            Add("PICK", new Vector2(-225f, -57f), () =>
            {
                inventory.RequestPickup();
                nextNearbyGunHintAt = 0f;
            });
            Add("DROP", new Vector2(-141f, -57f), () => inventory.DropCurrent());
            Add("RELOAD", new Vector2(-57f, -57f), () => inventory.Reload());
            Add("SWAP", new Vector2(-141f, -137f), () => inventory.SwapWeapons());
            Add("FIST", new Vector2(-57f, -137f), () => inventory.ToggleFists());
            CreateAmmoCounter();
            AddNearbyGunHint();
            CreateHitMarker(go.transform);
            AarisHudGlyphs.ApplyCanvasShader(go.transform);
            UpdateArea(true);
        }

        private void Add(string label, Vector2 offset, UnityEngine.Events.UnityAction callback)
        {
            var go = new GameObject(label, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(safeRoot, false);
            var rect = go.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(.5f, .5f);
            rect.anchoredPosition = offset;
            rect.sizeDelta = new Vector2(66f, 66f);
            var image = go.GetComponent<Image>();
            image.sprite = AarisHudGlyphs.Ring;
            image.color = Color.white;
            var button = go.GetComponent<Button>();
            button.targetGraphic = image;
            button.onClick.AddListener(callback);
            var txt = new GameObject("Label", typeof(RectTransform), typeof(Text));
            txt.transform.SetParent(go.transform, false);
            var textRect = txt.GetComponent<RectTransform>();
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = textRect.offsetMax = Vector2.zero;
            var text = txt.GetComponent<Text>();
            text.text = label == "PICK" ? "PICK UP" : label;
            text.color = Color.white;
            text.fontSize = 13;
            text.alignment = TextAnchor.MiddleCenter;
            text.raycastTarget = false;
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (label == "PICK")
            {
                text.fontStyle = FontStyle.Bold;
                textRect.anchoredPosition = new Vector2(0f, -10f);
                var glyph = new GameObject("Pick up arrow", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
                glyph.rectTransform.SetParent(go.transform, false);
                glyph.rectTransform.sizeDelta = new Vector2(24f, 24f);
                glyph.rectTransform.anchoredPosition = new Vector2(0f, 11f);
                glyph.sprite = AarisHudGlyphs.VehicleChevrons;
                glyph.color = new Color(.58f, 1f, .78f);
                glyph.raycastTarget = false;
            }
            hitRects.Add(rect);
            buttons.Add(button);
            captions.Add(text);
        }

        private void CreateAmmoCounter()
        {
            // Force numeric/font initialization during HUD creation, before
            // the first accepted shot can update any text geometry.
            Text magazine = captions[3];
            var counters = new GameObject("Changing ammo labels", typeof(RectTransform), typeof(Canvas));
            var layout = (RectTransform)counters.transform;
            layout.SetParent(magazine.transform.parent, false);
            layout.anchorMin = Vector2.zero;
            layout.anchorMax = Vector2.one;
            layout.offsetMin = layout.offsetMax = Vector2.zero;
            magazine.rectTransform.SetParent(layout, false);
            string zero = AmmoNumber(0);
            if (magazine.font != null)
                magazine.font.RequestCharactersInTexture("0123456789/+LOADING", 13, FontStyle.Normal);
            reserveCaption = CreateAmmoPart(magazine, "Reserve", .56f, 1f, zero);
            ammoSeparator = CreateAmmoPart(magazine, "Slash", .44f, .56f, "/");
            reserveCaption.gameObject.SetActive(false);
            ammoSeparator.gameObject.SetActive(false);
        }

        private static Text CreateAmmoPart(Text template, string name,
            float left, float right, string initial)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(template.transform.parent, false);
            Text label = go.GetComponent<Text>();
            label.font = template.font;
            label.fontSize = template.fontSize;
            label.color = template.color;
            label.alignment = TextAnchor.MiddleCenter;
            label.raycastTarget = false;
            label.text = initial;
            RectTransform rect = label.rectTransform;
            rect.anchorMin = new Vector2(left, 0f);
            rect.anchorMax = new Vector2(right, 1f);
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            return label;
        }

        private void ShowAmmoCounter(bool visible)
        {
            if (ammoCounterVisible == visible || reserveCaption == null || ammoSeparator == null) return;
            ammoCounterVisible = visible;
            RectTransform magazine = captions[3].rectTransform;
            magazine.anchorMax = visible ? new Vector2(.44f, 1f) : Vector2.one;
            reserveCaption.gameObject.SetActive(visible);
            ammoSeparator.gameObject.SetActive(visible);
        }

        // Prebuilt overlay: no object creation, raycast or GC during firing.
        private void CreateHitMarker(Transform parent)
        {
            var root = new GameObject("Confirmed damage marker", typeof(RectTransform));
            root.transform.SetParent(parent, false);
            hitMarker = root.GetComponent<RectTransform>();
            hitMarker.anchorMin = hitMarker.anchorMax = new Vector2(.5f, .5f);
            hitMarker.pivot = new Vector2(.5f, .5f);
            hitMarker.anchoredPosition = Vector2.zero;
            hitMarker.sizeDelta = new Vector2(26f, 26f);
            for (int i = 0; i < 2; i++)
            {
                var stroke = new GameObject("Hit stroke", typeof(RectTransform), typeof(Image));
                stroke.transform.SetParent(hitMarker, false);
                var rect = stroke.GetComponent<RectTransform>();
                rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
                rect.anchoredPosition = Vector2.zero;
                rect.sizeDelta = new Vector2(19f, 3f);
                rect.localRotation = Quaternion.Euler(0f, 0f, i == 0 ? 45f : -45f);
                var graphic = stroke.GetComponent<Image>();
                graphic.color = new Color(1f, .86f, .45f, .95f);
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

        private void AddNearbyGunHint()
        {
            // Text-only, raycast-free location feedback: no extra 3D mesh,
            // camera scan, lighting pass or mobile control obstruction.
            var hint = new GameObject("Nearby gun direction hint",
                typeof(RectTransform), typeof(Text));
            hint.transform.SetParent(safeRoot, false);
            var rect = hint.GetComponent<RectTransform>();
            // The top band belongs to bearings and match state. Keep loot
            // discovery in the bottom safe-area gap between the two thumbs.
            rect.anchorMin = rect.anchorMax = new Vector2(.5f, 0f);
            rect.pivot = new Vector2(.5f, 0f);
            rect.anchoredPosition = new Vector2(0f, 16f);
            rect.sizeDelta = new Vector2(420f, 30f);
            nearbyGunHint = hint.GetComponent<Text>();
            nearbyGunHint.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            nearbyGunHint.alignment = TextAnchor.MiddleCenter;
            nearbyGunHint.fontSize = 15;
            nearbyGunHint.color = new Color(.9f, .95f, 1f, .9f);
            nearbyGunHint.raycastTarget = false;
            nearbyGunHint.enabled = false;
        }

        private void RefreshNearbyGunHint()
        {
            if (nearbyGunHint == null || nearbyGunOwner == null)
                return;
            AarisWeaponPickup closest = null;
            float closestSquare = 48f * 48f;
            Vector3 playerPosition = nearbyGunOwner.position;
            // Only the <=40 live, already-streamed pickups are checked.
            // No physics query, FindObjectsByType call or world activation.
            var pickups = AarisWeaponPickup.EnumerateActivePickups();
            while (pickups.MoveNext())
            {
                var pickup = pickups.Current;
                if (pickup == null || pickup.IsConsumed || pickup.Spec == null ||
                    !pickup.gameObject.activeInHierarchy) continue;
                Vector3 direction = pickup.transform.position - playerPosition;
                if (Mathf.Abs(direction.y) > 4f) continue;
                float distanceSquare = direction.sqrMagnitude;
                if (distanceSquare >= closestSquare) continue;
                closest = pickup;
                closestSquare = distanceSquare;
            }
            // A reachable crate wins the PICK tap even when a floor gun is
            // closer. Distant crates are discovery hints, never pickup prompts.
            if (AarisDeathCrateWorld.TryGetNearbyHint(nearbyGunOwner,
                out string crateLabel, out float crateDistance,
                out bool cratePickupReady) &&
                (cratePickupReady || closest == null ||
                 crateDistance * crateDistance < closestSquare))
            {
                ShowNearbyHint("DEATH CRATE  ", crateLabel, Mathf.RoundToInt(crateDistance),
                    cratePickupReady ? "  PICK" : "");
                return;
            }
            if (closest == null)
            {
                nearbyGunHint.enabled = false;
                return;
            }
            Vector3 toGun = closest.transform.position - playerPosition;
            // Classify the horizontal bearing in the player's yaw frame.
            // A rear pickup must not be reported as ahead; elevation must not
            // change the compass sector of an otherwise identical pickup.
            toGun.y = 0f;
            Vector3 forward = nearbyGunOwner.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < .0001f) forward = Vector3.forward;
            float front = Vector3.Dot(forward, toGun);
            float side = Vector3.Dot(Vector3.Cross(Vector3.up, forward), toGun);
            string directionLabel = toGun.sqrMagnitude < .01f ? "  HERE" :
                Mathf.Abs(side) > Mathf.Abs(front) ? (side > 0f ? "  RIGHT" : "  LEFT") :
                (front >= 0f ? "  AHEAD" : "  BEHIND");
            // Proximity only; a solid wall can still obstruct pickup.
            ShowNearbyHint("GUN NEARBY  ", closest.Spec.displayName,
                Mathf.RoundToInt(Mathf.Sqrt(closestSquare)), directionLabel);
        }

        private void ShowNearbyHint(string prefix, string name, int metres, string suffix)
        {
            if (prefix != lastHintPrefix || name != lastHintName ||
                metres != lastHintMetres || suffix != lastHintSuffix)
            {
                nearbyGunHint.text = prefix + name + "  " + metres + "m" + suffix;
                lastHintPrefix = prefix;
                lastHintName = name;
                lastHintMetres = metres;
                lastHintSuffix = suffix;
            }
            nearbyGunHint.enabled = true;
        }

        private void UpdateArea(bool force)
        {
            Vector2 screen = new Vector2(Screen.width, Screen.height);
            if (!force && previousScreen == screen &&
                Time.unscaledTime < nextSafeAreaPollAt) return;
            nextSafeAreaPollAt = Time.unscaledTime + 0.4f;
            Rect safe = Screen.safeArea;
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
            // Script/domain reload can leave this HUD partially rebuilt for one frame.
            // Never index a caption until all six authored controls exist.
            if (captions.Count < 6) return;
            bool armed = inventory != null && inventory.HasGun;
            // The gun hint is refreshed at most once per 1.25s, never by a
            // scene-wide search or during each mobile HUD frame.
            // An auto-equipped starter gun must not hide discovery of nearby
            // floor loot: players still need to fill/swap their back weapon.
            // The hint scans only the already-streamed pickups every 1.25s,
            // without additional physics, 3D draw calls or touch targets.
            if (Time.unscaledTime >= nextNearbyGunHintAt)
            {
                nextNearbyGunHintAt = Time.unscaledTime + 1.25f;
                RefreshNearbyGunHint();
            }
            bool canPick = inventory != null && inventory.PickupAvailable;
            bool hasStored = inventory != null && inventory.HasStowedGun;
            bool hasAny = inventory != null && inventory.HasAnyGun;
            for (int i = 0; i < buttons.Count; i++)
            {
                bool show = i == 1 ? canPick :
                    i == 4 ? hasStored : i == 5 ? hasAny : armed;
                if (buttons[i].gameObject.activeSelf != show)
                    buttons[i].gameObject.SetActive(show);
            }
            string fistLabel = inventory != null && inventory.FistMode ? "DRAW" : "FIST";
            if (captions.Count > 5 && captions[5] != null && captions[5].text != fistLabel) captions[5].text = fistLabel;
            if (!armed)
            {
                // A drop while aiming must not retain stale ADS text or
                // cached ammo when another weapon is picked up.
                if (captions.Count > 0 && captions[0] != null && captions[0].text != "ADS") captions[0].text = "ADS";
                shownMagazine = shownReserve = -1;
                shownReloadTenths = -1;
                shownReloading = false;
                ShowAmmoCounter(false);
                return;
            }
            string aimCaption = inventory.Aiming ? "ADS ON" : "ADS";
            if (captions.Count > 0 && captions[0] != null && captions[0].text != aimCaption)
                captions[0].text = aimCaption;
            var gun = inventory.Current;
            int magazine = gun.Magazine, reserve = gun.Reserve;
            bool reloading = gun.Reloading;
            if (shownMagazine != magazine || shownReserve != reserve || shownReloading != reloading)
            {
                shownMagazine = magazine;
                shownReserve = reserve;
                shownReloading = reloading;
                ShowAmmoCounter(!shownReloading);
                if (!shownReloading && reserveCaption != null)
                {
                    shownReloadTenths = -1;
                    captions[3].text = AmmoNumber(shownMagazine);
                    reserveCaption.text = AmmoNumber(shownReserve);
                }
            }
            if (reloading)
            {
                int tenths = Mathf.CeilToInt(gun.ReloadTimeLeft * 10f);
                if (shownReloadTenths != tenths)
                {
                    shownReloadTenths = tenths;
                    captions[3].text = "RELOAD\n" + AmmoNumber(tenths / 10) + "." + AmmoNumber(tenths % 10) + "s";
                }
            }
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
}
