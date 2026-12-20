using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    /// <summary>Reliable Android pointer-down/up held arrow with cancel reset.</summary>
    public sealed class AarisVehicleArrowButton : MonoBehaviour,
        IPointerDownHandler, IPointerUpHandler, ICancelHandler
    {
        private readonly Dictionary<int, int> fingers = new Dictionary<int, int>(4);
        // Reused only while an arrow is held; no per-frame allocation.
        private readonly List<int> staleFingers = new List<int>(4);
        private AarisVehicleHUD owner;
        private int direction;
        internal bool OwnsPointer(int id) => fingers.ContainsKey(id);
        private Image ring;
        private Color idleTint;
        public void Initialize(AarisVehicleHUD hud, int command, Image image)
        {
            owner = hud;
            direction = command;
            ring = image;
            idleTint = image.color;
        }
        public void OnPointerDown(PointerEventData e)
        {
            // Touch and the primary mouse button are valid drive inputs.
            // A secondary mouse click must never latch throttle/steering.
            if (!isActiveAndEnabled || e == null || e.button != PointerEventData.InputButton.Left) return;
            bool first = fingers.Count == 0;
            fingers[e.pointerId] = Time.frameCount;
            if (first) State(true);
        }
        public void OnPointerUp(PointerEventData e)
        {
            if (e != null) ReleasePointer(e.pointerId);
        }

        private void ReleasePointer(int pointerId)
        {
            if (!fingers.Remove(pointerId)) return;
            if (fingers.Count == 0) State(false);
        }

        // Android can drop PointerUp/Cancel while the app remains focused
        // (system gesture, touch snapshot loss, device/input interruption).
        // Reconcile classic StandaloneInputModule pointer ownership after its
        // EventSystem.Update so a lost finger cannot leave a car accelerating
        // or steering forever. The scratch list is reused and GetTouch is
        // allocation-free; other input modules keep their own pointer IDs.
        private void LateUpdate()
        {
            if (fingers.Count == 0) return;
            // If the EventSystem disappears mid-press, no PointerUp can arrive.
            // Reset both the visible arrow and the authoritative held axis.
            if (EventSystem.current == null)
            {
                Reset();
                return;
            }
            // Non-standalone modules may use different pointer IDs. Never
            // guess which finger owns this arrow; release only after all
            // physical touch and primary mouse input has finished.
            if (!(EventSystem.current.currentInputModule is StandaloneInputModule))
            {
                if (Input.touchCount == 0 && !Input.GetMouseButton(0)) Reset();
                return;
            }

            staleFingers.Clear();
            foreach (var contact in fingers)
            {
                if (!AarisHudButton.IsPointerPhysicallyHeld(contact.Key, contact.Value))
                    staleFingers.Add(contact.Key);
            }
            for (int i = 0; i < staleFingers.Count; i++)
                ReleasePointer(staleFingers[i]);
            staleFingers.Clear();
        }

        public void OnCancel(BaseEventData e) => Reset();
        private void OnDisable() => Reset();
        private void OnApplicationPause(bool paused) { if (paused) Reset(); }
        private void OnApplicationFocus(bool focus) { if (!focus) Reset(); }
        public void Reset()
        {
            if (fingers.Count == 0) return;
            fingers.Clear();
            State(false);
        }
        private void State(bool pressed)
        {
            if (ring != null) ring.color = pressed
                ? AarisMobileHudStyle.Warm : idleTint;
            if (owner != null) owner.ArrowState(direction, pressed);
        }
    }

    /// <summary>
    /// Contextual vehicle entry and held driving controls.
    /// </summary>
    [DisallowMultipleComponent, DefaultExecutionOrder(210)]
    public sealed class AarisVehicleHUD : MonoBehaviour
    {
        private static AarisVehicleHUD activeHud;
        private AarisVehicleSession session;
        private Canvas canvas;
        private RectTransform safeRoot;
        private GameObject arrowPanel;
        private GameObject driveButton;
        private RectTransform driveBounds;
        private Image driveSymbol, driveBacking;
        private bool exitMode;
        private GameObject speedPanel;
        private Text speedCaption, directionCaption;
        private Text conditionCaption, nearbyConditionCaption;
        private int lastNearbyPercent = -1;
        private float nextSpeedUpdate;
        // Reuse the existing UI text while speed and damage stay unchanged.
        // No "km/h" or condition-string allocation at every 8 Hz HUD poll.
        private int lastRenderedKmh = -1;
        private string lastRenderedDirection;
        private int lastRenderedConditionPercent = -1;
        private static readonly string[] ConditionNumbers = BuildConditionNumbers();

        private static string[] BuildConditionNumbers()
        {
            var result = new string[101];
            for (int i = 0; i < result.Length; i++) result[i] = i + "%";
            return result;
        }
        private AarisVehicleArrowButton[] arrows = new AarisVehicleArrowButton[4];
        private readonly bool[] pressed = new bool[4];
        private Vector2 lastScreen;
        private Rect lastSafe;
        private float nextSafeAreaPollAt;

        private bool CanDrive => isActiveAndEnabled && Time.timeScale > 0f &&
            session != null && session.isActiveAndEnabled &&
            !AarisTacticalAwareness.BlocksPlayerInput(session.transform) &&
            session.DrivenCar != null && session.DrivenCar.isActiveAndEnabled && !session.DrivenCar.IsWrecked;

        internal static bool OwnsDrivePointer(int id)
        {
            if (activeHud == null || activeHud.session == null || !activeHud.session.IsDriving)
                return false;
            foreach (var arrow in activeHud.arrows)
                if (arrow != null && arrow.OwnsPointer(id)) return true;
            return false;
        }

        internal static bool CapturesEnter(Vector2 position) => activeHud != null &&
            activeHud.isActiveAndEnabled && activeHud.driveBounds != null &&
            activeHud.driveBounds.gameObject.activeInHierarchy &&
            RectTransformUtility.RectangleContainsScreenPoint(activeHud.driveBounds, position);

        public void Configure(AarisVehicleSession player)
        {
            session = player;
            activeHud = this;
            if (session != null) session.BindVehicleHud(this);
            var obj = new GameObject("Vehicle Arrow Canvas", typeof(RectTransform),
                typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            obj.transform.SetParent(transform, false);
            canvas = obj.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 250;
            var scaler = obj.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(960f, 540f);
            scaler.matchWidthOrHeight = .5f;
            var safe = new GameObject("Notch Safe Area", typeof(RectTransform));
            safe.transform.SetParent(obj.transform, false);
            safeRoot = safe.GetComponent<RectTransform>();

            arrowPanel = new GameObject("Four Arrows", typeof(RectTransform));
            arrowPanel.transform.SetParent(safeRoot, false);
            var panel = (RectTransform)arrowPanel.transform;
            panel.anchorMin = Vector2.zero;
            panel.anchorMax = Vector2.one;
            panel.offsetMin = panel.offsetMax = Vector2.zero;
            // Right thumb controls speed, left thumb steers.
            AddArrow(0, Vector2.right, new Vector2(-66f, 166f), AarisMobileHudStyle.Icon.Gas, AarisMobileHudStyle.Mint);
            AddArrow(1, Vector2.right, new Vector2(-66f, 66f), AarisMobileHudStyle.Icon.Brake, AarisMobileHudStyle.Danger);
            AddArrow(2, Vector2.zero, new Vector2(67f, 99f), AarisMobileHudStyle.Icon.Left, Color.white);
            AddArrow(3, Vector2.zero, new Vector2(169f, 99f), AarisMobileHudStyle.Icon.Right, Color.white);

            driveBacking = AarisMobileHudStyle.Backing(safeRoot, "Vehicle entry or exit", Vector2.zero,
                Vector2.zero, Vector2.one * 72f, false, AarisMobileHudStyle.Cool);
            driveButton = driveBacking.gameObject;
            driveBounds = driveBacking.rectTransform;
            PositionDriveButton(false);
            driveSymbol = AarisMobileHudStyle.Symbol(driveButton.transform,
                AarisMobileHudStyle.SpriteFor(AarisMobileHudStyle.Icon.Steering),
                Vector2.zero, Vector2.one * 54f, Color.white);
            nearbyConditionCaption = AarisMobileHudStyle.Number(driveButton.transform, "Nearby Vehicle Health",
                new Vector2(0f, -42f), new Vector2(65f, 18f), 12);
            nearbyConditionCaption.color = Color.white;
            AarisMobileHudStyle.BindButton(driveBacking, () =>
            {
                if (!isActiveAndEnabled || session == null) return;
                ClearArrows();
                session.TryEnterOrExit();
            });

            if (AarisMobileHudStyle.DetailedHud) BuildSpeedPanel();
            else
            {
                Transform accelerator = arrows[0].transform;
                var symbol = (RectTransform)accelerator.Find("Symbol");
                symbol.anchoredPosition = new Vector2(0f, 7f);
                symbol.sizeDelta = Vector2.one * 47f;
                // Only the changing readout needs to rebuild at 8 Hz. Leave
                // the accelerator and its touch target on the controls canvas.
                var readout = AarisMobileHudStyle.Place(accelerator, "Drive readout",
                    Vector2.one * .5f, Vector2.zero, Vector2.zero);
                readout.gameObject.AddComponent<Canvas>();
                speedCaption = AarisMobileHudStyle.Number(readout, "Speed",
                    new Vector2(-10f, -21f), new Vector2(38f, 17f), 13);
                directionCaption = AarisMobileHudStyle.Number(readout, "Direction",
                    new Vector2(17f, -21f), new Vector2(16f, 17f), 11);
                conditionCaption = AarisMobileHudStyle.Number(driveButton.transform, "Vehicle Health",
                    new Vector2(0f, -42f), new Vector2(65f, 18f), 12);
                conditionCaption.color = Color.white;
                conditionCaption.enabled = false;
            }
            arrowPanel.SetActive(false);
            driveButton.SetActive(false);
            AarisHudGlyphs.ApplyCanvasShader(obj.transform);
            UpdateSafe(true);
        }

        private void BuildSpeedPanel()
        {
            // Real physics speed + forward/reverse direction, not a fake
            // animated speedometer. Anchored to the notch-safe viewport.
            // No world-space gauges, physics queries or per-frame materials.
            speedPanel = new GameObject("Vehicle Speedometer",
                typeof(RectTransform), typeof(Canvas), typeof(Image));
            speedPanel.transform.SetParent(safeRoot, false);
            var speedRect = (RectTransform)speedPanel.transform;
            speedRect.anchorMin = speedRect.anchorMax = Vector2.one;
            speedRect.anchoredPosition = new Vector2(-114f, -58f);
            speedRect.sizeDelta = new Vector2(194f, 68f);
            var speedBackground = speedPanel.GetComponent<Image>();
            speedBackground.color = new Color(.025f, .04f, .075f, .74f);
            speedBackground.raycastTarget = false;
            var speedTextObject = new GameObject("Live speed and direction",
                typeof(RectTransform), typeof(Text));
            speedTextObject.transform.SetParent(speedPanel.transform, false);
            var speedTextRect = (RectTransform)speedTextObject.transform;
            speedTextRect.anchorMin = new Vector2(0f, .30f);
            speedTextRect.anchorMax = Vector2.one;
            speedTextRect.offsetMin = speedTextRect.offsetMax = Vector2.zero;
            speedCaption = speedTextObject.GetComponent<Text>();
            speedCaption.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            speedCaption.fontSize = 22;
            speedCaption.fontStyle = FontStyle.Bold;
            speedCaption.alignment = TextAnchor.MiddleCenter;
            speedCaption.color = Color.white;
            speedCaption.raycastTarget = false;
            speedCaption.text = "0";
            speedCaption.rectTransform.offsetMax = new Vector2(-46f, 0f);
            directionCaption = AarisMobileHudStyle.Number(speedPanel.transform, "Gear",
                new Vector2(64f, 8f), new Vector2(32f, 26f), 15);
            directionCaption.text = "N";
            var units = AarisMobileHudStyle.Number(speedPanel.transform, "Units",
                new Vector2(-23f, -13f), new Vector2(54f, 16f), 10);
            units.text = "km/h";

            conditionCaption = AarisMobileHudStyle.Number(speedPanel.transform, "Condition",
                new Vector2(57f, -14f), new Vector2(49f, 16f), 11);
            conditionCaption.color = AarisMobileHudStyle.Danger;
            conditionCaption.enabled = false;
            speedPanel.SetActive(false);
        }

        private void AddArrow(int direction, Vector2 anchor, Vector2 offset,
            AarisMobileHudStyle.Icon glyph, Color tint)
        {
            var ring = AarisMobileHudStyle.Backing(arrowPanel.transform, "Drive " + direction,
                anchor, offset, Vector2.one * 84f, false, tint);
            AarisMobileHudStyle.Symbol(ring.transform, AarisMobileHudStyle.SpriteFor(glyph),
                Vector2.zero, Vector2.one * 57f, Color.white);
            var input = ring.gameObject.AddComponent<AarisVehicleArrowButton>();
            input.Initialize(this, direction, ring);
            arrows[direction] = input;
        }

        public void ArrowState(int dir, bool on)
        {
            if (dir < 0 || dir >= pressed.Length ||
                (on && !isActiveAndEnabled)) return;
            if (on && !CanDrive)
            {
                ClearArrows();
                return;
            }
            pressed[dir] = on;
            ApplyInput();
        }

        private void ApplyInput()
        {
            if (session == null) return;
            float move = (pressed[0] ? 1f : 0f) - (pressed[1] ? 1f : 0f);
            float turn = (pressed[3] ? 1f : 0f) - (pressed[2] ? 1f : 0f);
            session.SetSteering(move, turn);
        }

        private void ClearArrows()
        {
            foreach (var a in arrows) if (a != null) a.Reset();
            for (int i = 0; i < pressed.Length; i++) pressed[i] = false;
            ApplyInput();
        }

        internal void CancelInput(AarisVehicleSession owner)
        {
            // A rebound HUD must never clear another session's controls.
            if (session == owner) ClearArrows();
        }

        private void UpdateSafe(bool force)
        {
            if (safeRoot == null) return;
            var screen = new Vector2(Screen.width, Screen.height);
            if (!force && screen == lastScreen &&
                Time.unscaledTime < nextSafeAreaPollAt) return;
            nextSafeAreaPollAt = Time.unscaledTime + 0.4f;
            var safe = AarisMobileHudStyle.SafeArea;
            if (!force && screen == lastScreen && safe == lastSafe) return;
            lastScreen = screen;
            lastSafe = safe;
            if (Screen.width <= 0 || Screen.height <= 0) return;
            safeRoot.anchorMin = new Vector2(safe.xMin / Screen.width,
                safe.yMin / Screen.height);
            safeRoot.anchorMax = new Vector2(safe.xMax / Screen.width,
                safe.yMax / Screen.height);
            safeRoot.offsetMin = safeRoot.offsetMax = Vector2.zero;
        }

        private void UpdateSpeedIndicator()
        {
            if (speedCaption == null || session == null ||
                Time.unscaledTime < nextSpeedUpdate) return;
            var vehicle = session.DrivenCar;
            if (vehicle == null) return;
            // UI updates at 8 Hz instead of allocating formatted strings on
            // every mobile frame. The motor supplies true PhysX velocity.
            nextSpeedUpdate = Time.unscaledTime + .125f;
            float metresPerSecond = vehicle.TotalSpeedMetresPerSecond;
            int kmh = float.IsNaN(metresPerSecond) || float.IsInfinity(metresPerSecond)
                ? 0 : Mathf.Clamp(Mathf.RoundToInt(metresPerSecond * 3.6f), 0, 350);
            float longitudinal = vehicle.SpeedMetresPerSecond;
            float throttle = vehicle.ThrottleInput;
            string direction = longitudinal < -.4f ||
                (Mathf.Abs(longitudinal) <= .4f && throttle < -.1f) ? "R" :
                longitudinal > .4f || throttle > .1f ? "F" : "N";
            if (kmh != lastRenderedKmh || direction != lastRenderedDirection)
            {
                speedCaption.text = AarisWeaponHUD.AmmoNumber(kmh);
                directionCaption.text = direction;
                lastRenderedKmh = kmh;
                lastRenderedDirection = direction;
            }
            // Brief amber cue for a strong collision. Brake indication
            // remains independent and returns after the impact cue expires.
            Color textColor = vehicle.IsRecentImpact
                ? new Color(1f, .82f, .42f, 1f)
                : vehicle.IsServiceBraking
                    ? new Color(1f, .64f, .56f, 1f) : Color.white;
            if (speedCaption.color != textColor) speedCaption.color = textColor;
            if (conditionCaption != null)
            {
                int percent = Mathf.RoundToInt(vehicle.CurrentHealth / AarisVehicleMotor.MaximumHealth * 100f);
                if (!conditionCaption.enabled) conditionCaption.enabled = true;
                if (percent != lastRenderedConditionPercent)
                {
                    conditionCaption.text = ConditionNumbers[Mathf.Clamp(percent, 0, 100)];
                    lastRenderedConditionPercent = percent;
                }
                Color healthTint = percent <= 25 ? AarisMobileHudStyle.Danger : Color.white;
                if (conditionCaption.color != healthTint) conditionCaption.color = healthTint;
            }
        }

        private void LateUpdate()
        {
            UpdateSafe(false);
            if (arrowPanel == null || driveButton == null) return;
            // A disabled/destroyed session cannot own vehicle input. Hide
            // both controls and release previously held arrow pointers.
            // Keep the car occupancy state intact: only a validated exit may
            // restore the walking CharacterController.
            if (session == null || !session.isActiveAndEnabled || Time.timeScale <= 0f ||
                AarisTacticalAwareness.BlocksPlayerInput(session.transform))
            {
                if (arrowPanel.activeSelf)
                {
                    ClearArrows();
                    arrowPanel.SetActive(false);
                }
                if (driveButton.activeSelf) driveButton.SetActive(false);
                if (speedPanel != null && speedPanel.activeSelf)
                    speedPanel.SetActive(false);
                return;
            }
            bool driving = session.IsDriving;
            bool canDrive = CanDrive;
            if (arrowPanel.activeSelf != canDrive)
            {
                if (!canDrive) ClearArrows();
                arrowPanel.SetActive(canDrive);
            }
            if (speedPanel != null && speedPanel.activeSelf != driving)
            {
                speedPanel.SetActive(driving);
                nextSpeedUpdate = 0f;
                lastRenderedKmh = -1;
                lastRenderedDirection = null;
                lastRenderedConditionPercent = -1;
            }
            if (driving) UpdateSpeedIndicator();
            else if (speedPanel == null && conditionCaption != null)
            {
                conditionCaption.enabled = false;
                lastRenderedConditionPercent = -1;
            }
            bool show = driving || session.CanEnter;
            if (driveButton.activeSelf != show) driveButton.SetActive(show);
            var nearby = !driving && show ? session.NearbyCar : null;
            if (nearbyConditionCaption != null)
            {
                bool visible = nearby != null;
                if (nearbyConditionCaption.enabled != visible) nearbyConditionCaption.enabled = visible;
                int percent = visible ? Mathf.RoundToInt(nearby.CurrentHealth / AarisVehicleMotor.MaximumHealth * 100f) : -1;
                if (percent >= 0 && lastNearbyPercent != percent)
                    nearbyConditionCaption.text = ConditionNumbers[Mathf.Clamp(percent, 0, 100)];
                lastNearbyPercent = percent;
            }
            if (show && exitMode != driving)
            {
                exitMode = driving;
                PositionDriveButton(driving);
                driveSymbol.sprite = AarisMobileHudStyle.SpriteFor(driving ? AarisMobileHudStyle.Icon.Exit :
                    AarisMobileHudStyle.Icon.Steering);
                driveBacking.color = driving ? AarisMobileHudStyle.Danger : AarisMobileHudStyle.Cool;
            }
        }

        private void PositionDriveButton(bool driving)
        {
            if (driveBounds == null) return;
            driveBounds.anchorMin = driveBounds.anchorMax = driving ? Vector2.one : new Vector2(.5f, 0f);
            driveBounds.anchoredPosition = driving ? new Vector2(-65f, -147f) : new Vector2(138f, 99f);
        }

        private void OnApplicationPause(bool paused)
        {
            if (paused) ClearArrows();
        }
        private void OnApplicationFocus(bool focused)
        {
            if (!focused) ClearArrows();
        }
        private void OnEnable()
        {
            if (canvas != null) activeHud = this;
        }

        private void OnDisable()
        {
            if (activeHud == this) activeHud = null;
            // Disabling only this MonoBehaviour leaves child UI objects active.
            // Release held input, then remove every interactive control until
            // LateUpdate can restore valid controls after re-enabling.
            ClearArrows();
            if (arrowPanel != null) arrowPanel.SetActive(false);
            if (driveButton != null) driveButton.SetActive(false);
            if (speedPanel != null) speedPanel.SetActive(false);
            lastRenderedKmh = -1;
            lastRenderedDirection = null;
            lastRenderedConditionPercent = -1;
        }
    }
}
