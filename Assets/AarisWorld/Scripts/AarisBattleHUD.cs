using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    /// <summary>Safe-area movement and combat controls, built once per match.</summary>
    [DisallowMultipleComponent]
    public sealed class AarisBattleHUD : MonoBehaviour
    {
        internal enum Action { Fire, Jump, Crouch, Prone, Sprint }

        private static AarisBattleHUD instance;
        private readonly HashSet<int> fireTriggerPointers = new HashSet<int>();
        internal static AarisThirdPersonPlayer InputPlayer => instance != null ? instance.player : null;
        internal static bool HasDueFireInput => instance != null &&
            instance.actions != null && instance.actions.HasDueFireInput;
        internal static bool HasHeldButton
        {
            get
            {
                if (instance == null) return false;
                foreach (var button in instance.buttons)
                    if (button != null && button.HasPointers) return true;
                return false;
            }
        }

        internal static bool TryGetFireDragOrigin(int id, out Vector2 origin, out bool captured)
        {
            origin = default;
            captured = false;
            if (instance == null) return false;
            foreach (var button in instance.buttons)
            {
                if (button == null || !button.OwnsPointer(id)) continue;
                captured = true;
                return instance.IsFireTriggerPointer(id) &&
                    button.TryGetFireDragOrigin(id, out origin);
            }
            return false;
        }

        public static bool IsVisible => instance != null && instance.isActiveAndEnabled &&
            instance.canvas != null && instance.canvas.isActiveAndEnabled &&
            instance.safeRoot != null && instance.safeRoot.gameObject.activeInHierarchy &&
            Time.timeScale > 0f && (instance.health == null || !instance.health.IsDead);
        private Canvas canvas;
        private RectTransform moveRing, moveKnob;
        private readonly List<AarisHudButton> buttons = new List<AarisHudButton>(6);
        private AarisBattleActions actions;
        private AarisThirdPersonPlayer player;
        private AarisWeaponInventory inventory;
        private AarisOfflineHealth health;
        private RectTransform safeRoot;
        private Vector2 previousScreen;
        private Rect previousSafeArea;
        private float nextSafeAreaPollAt;
        private bool stickLayoutValid;
        private Vector2 stickScreenCenter;
        private float stickScale;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            EnsureForPlayer(FindFirstObjectByType<AarisThirdPersonPlayer>());
        }

        internal static void EnsureForPlayer(AarisThirdPersonPlayer existing)
        {
            if (existing == null || FindFirstObjectByType<AarisBattleHUD>() != null) return;

            var state = existing.GetComponent<AarisBattleActions>();
            if (state == null) state = existing.gameObject.AddComponent<AarisBattleActions>();

            var hudObject = new GameObject("Aaris Mobile Battle HUD");
            var hud = hudObject.AddComponent<AarisBattleHUD>();
            hud.Build(existing, state);
        }

        internal static void CreateEventSystemIfMissing(Transform owner = null)
        {
            if (FindFirstObjectByType<EventSystem>() != null) return;
            var es = new GameObject("Aaris UI Event System");
            if (owner != null) es.transform.SetParent(owner, false);
            es.AddComponent<EventSystem>();
            // The saved project explicitly uses Unity's classic Input Manager.
            es.AddComponent<StandaloneInputModule>();
        }

        private void Build(AarisThirdPersonPlayer motor, AarisBattleActions state)
        {
            if (instance != null && instance != this) { Destroy(gameObject); return; }
            instance = this;
            actions = state;
            player = motor;
            health = player.GetComponent<AarisOfflineHealth>();
            CreateEventSystemIfMissing();

            var canvasObj = new GameObject("Mobile Battle Canvas", typeof(RectTransform),
                typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasObj.transform.SetParent(transform, false);
            canvas = canvasObj.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 180;
            var scaler = canvasObj.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(960f, 540f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            var safeAreaObject = new GameObject("Safe Area", typeof(RectTransform));
            safeAreaObject.transform.SetParent(canvasObj.transform, false);
            safeRoot = safeAreaObject.GetComponent<RectTransform>();
            safeRoot.offsetMin = Vector2.zero;
            safeRoot.offsetMax = Vector2.zero;

            // Left thumb moves and sprints. Either hand can hold Fire;
            // either Fire button can drag to aim.
            Add(Action.Sprint, new Vector2(0f, .5f), new Vector2(134f, 12f), 64f);
            Add(Action.Fire, new Vector2(1f, .5f), new Vector2(-185f, -5f), 94f);
            Add(Action.Fire, new Vector2(0f, .5f), new Vector2(54f, 12f), 64f, true);
            Add(Action.Jump, new Vector2(1f, .5f), new Vector2(-68f, -48f), 74f);
            Add(Action.Crouch, new Vector2(1f, 0f), new Vector2(-68f, 76f), 70f);
            Add(Action.Prone, new Vector2(1f, 0f), new Vector2(-158f, 76f), 70f);

            // Stick movement should rebuild only its two graphics.
            var stickLayer = new GameObject("Joystick Canvas", typeof(RectTransform), typeof(Canvas));
            var stickArea = (RectTransform)stickLayer.transform;
            stickArea.SetParent(safeRoot, false);
            stickArea.anchorMin = Vector2.zero;
            stickArea.anchorMax = Vector2.one;
            stickArea.offsetMin = stickArea.offsetMax = Vector2.zero;
            moveRing = AddStickGraphic("Move Stick", AarisHudGlyphs.Ring, stickArea);
            moveKnob = AddStickGraphic("Move Knob", AarisHudGlyphs.Knob, moveRing);
            AarisHudGlyphs.ApplyCanvasShader(canvasObj.transform);
            UpdateSafeArea(true);
        }

        private void Add(Action action, Vector2 anchor, Vector2 offset, float diameter, bool leftFire = false)
        {
            bool fire = action == Action.Fire;
            string name = fire && leftFire ? "HUD Left Fire" : "HUD " + action;
            var background = AarisMobileHudStyle.Backing(safeRoot, name, anchor, offset,
                Vector2.one * diameter, false, fire ? AarisMobileHudStyle.Warm : Color.white);
            var glyph = fire ? AarisMobileHudStyle.SpriteFor(AarisMobileHudStyle.Icon.Fire) :
                AarisHudGlyphs.Get((AarisHudGlyphs.Glyph)action);
            var icon = AarisMobileHudStyle.Symbol(background.transform, glyph, Vector2.zero,
                Vector2.one * (diameter * .76f), Color.white);
            var button = background.gameObject.AddComponent<AarisHudButton>();
            button.Configure(this, action, background, icon, fire);
            buttons.Add(button);
        }

        private static RectTransform AddStickGraphic(string name, Sprite sprite, RectTransform parent)
        {
            var obj = new GameObject(name, typeof(RectTransform), typeof(Image));
            var image = obj.GetComponent<Image>();
            image.rectTransform.SetParent(parent, false);
            image.sprite = sprite;
            image.raycastTarget = false;
            return image.rectTransform;
        }

        private void UpdateSafeArea(bool force)
        {
            var resolution = new Vector2(Screen.width, Screen.height);
            if (!force && previousScreen == resolution &&
                Time.unscaledTime < nextSafeAreaPollAt) return;
            nextSafeAreaPollAt = Time.unscaledTime + 0.4f;
            var safe = AarisMobileHudStyle.SafeArea;
            if (!force && previousScreen == resolution && previousSafeArea == safe) return;
            previousScreen = resolution;
            previousSafeArea = safe;
            stickLayoutValid = false;
            if (Screen.width <= 0 || Screen.height <= 0) return;
            safeRoot.anchorMin = new Vector2(safe.xMin / Screen.width, safe.yMin / Screen.height);
            safeRoot.anchorMax = new Vector2(safe.xMax / Screen.width, safe.yMax / Screen.height);
            safeRoot.offsetMin = safeRoot.offsetMax = Vector2.zero;
        }

        private void LateUpdate()
        {
            // IsVisible includes safeRoot's gameplay visibility. Use the
            // owning canvas here so an unpause or respawn can show it again.
            if (instance != this || canvas == null || !canvas.isActiveAndEnabled || safeRoot == null) return;
            UpdateSafeArea(false);
            if (health == null && player != null) health = player.GetComponent<AarisOfflineHealth>();
            bool visible = (health == null || !health.IsDead) && Time.timeScale > 0f;
            if (safeRoot.gameObject.activeSelf != visible)
            {
                if (!visible) ReleaseAllPointers();
                safeRoot.gameObject.SetActive(visible);
            }
            if (!visible) return;
            if (inventory == null && player != null) inventory = player.GetComponent<AarisWeaponInventory>();
            if (player != null) UpdateStick();
            bool armed = inventory != null && inventory.HasGun;
            foreach (var button in buttons)
            {
                bool selected = button.Kind == Action.Sprint && player != null && player.IsAutoSprinting ||
                    button.Kind == Action.Fire && actions != null && actions.FireHeld ||
                    button.Kind == Action.Crouch && actions != null &&
                        actions.Stance == AarisBattleActions.PlayerStance.Crouching ||
                    button.Kind == Action.Prone && actions != null &&
                        actions.Stance == AarisBattleActions.PlayerStance.Prone;
                button.SetSelected(selected);
                if (button.Kind == Action.Fire)
                    button.ShowFireSymbol(armed);
            }
        }

        private void UpdateStick()
        {
            // Screen-to-plane conversion only depends on the overlay layout.
            // The thumb still updates every rendered frame, including reversals.
            Vector2 center = player.MoveStickScreenCenter;
            float scale = player.MoveStickScreenScale / canvas.scaleFactor;
            if (!stickLayoutValid || stickScreenCenter != center || stickScale != scale)
            {
                if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                        safeRoot, center, null, out Vector2 stickPosition)) return;
                Vector2 ringSize = Vector2.one * (152f * scale);
                Vector2 knobSize = Vector2.one * (56f * scale);
                if (moveRing.anchoredPosition != stickPosition)
                    moveRing.anchoredPosition = stickPosition;
                if (moveRing.sizeDelta != ringSize)
                    moveRing.sizeDelta = ringSize;
                if (moveKnob.sizeDelta != knobSize)
                    moveKnob.sizeDelta = knobSize;
                stickScreenCenter = center;
                stickScale = scale;
                stickLayoutValid = true;
            }
            Vector2 knobPosition = player.MoveStickInput * (44f * scale);
            if (moveKnob.anchoredPosition != knobPosition)
                moveKnob.anchoredPosition = knobPosition;
        }

        internal void Down(Action action, int pointerId)
        {
            if (actions == null || !actions.isActiveAndEnabled || player == null ||
                !player.isActiveAndEnabled || Time.timeScale <= 0f ||
                AarisTacticalAwareness.BlocksPlayerInput(player.transform)) return;
            switch (action)
            {
                case Action.Fire:
                    // WALL first: Fire confirms. During a burst, another
                    // trigger is a handoff, never permission to spend cover.
                    if (!actions.FireHeld) fireTriggerPointers.Clear();
                    if (!actions.FireHeld && player.TryGetComponent<AarisOfflineGlooWall>(out var wall) && wall.Aiming)
                    {
                        wall.ReleaseFromTouch();
                        break;
                    }
                    // Raw button ownership also includes a Gloo confirmation.
                    // Only a contact recorded here may keep Fire or drag aim.
                    fireTriggerPointers.Add(pointerId);
                    actions.SetTouchFireHeld(true);
                    break;
                case Action.Jump: player.SetJumpHeld(true); break;
                // Stance authority cancels auto-run only on an accepted low pose.
                case Action.Crouch: actions.ToggleCrouch(); break;
                case Action.Prone: actions.ToggleProne(); break;
                case Action.Sprint: player.ToggleAutoSprint(); break;
            }
        }

        internal void ForwardLookDelta(Vector2 pixels, int pointerId)
        {
            // FIRE can serve as a WALL confirmation without becoming an
            // active trigger. Never let that confirmation steal aim.
            if (IsVisible && player != null && IsFireTriggerPointer(pointerId))
                player.ForwardLookDelta(pixels, pointerId);
        }

        internal bool IsFireTriggerPointer(int pointerId) =>
            actions != null && actions.FireHeld && fireTriggerPointers.Contains(pointerId);

        internal void ReleaseLookOwner(int pointerId)
        {
            if (player != null) player.ReleaseForwardLookOwner(pointerId);
        }

        internal static void ReconcileBeforeMotor(AarisThirdPersonPlayer motor)
        {
            if (instance == null || instance.player != motor) return;
            foreach (var button in instance.buttons)
                if (button != null && button.HasPointers) button.ReconcilePhysicalPointers();
        }

        internal void Up(Action action, int pointerId)
        {
            if (action == Action.Fire && actions != null)
            {
                if (!fireTriggerPointers.Remove(pointerId)) return;
                if (fireTriggerPointers.Count > 0) return;
                actions.SetTouchFireHeld(false);
            }
            if (action == Action.Jump && player != null) player.SetJumpHeld(false);
        }

        internal void Cancel(Action action, int pointerId)
        {
            if (action == Action.Jump)
            {
                if (player != null) player.CancelJumpInput();
                return;
            }
            if (action != Action.Fire || actions == null) return;
            if (!fireTriggerPointers.Remove(pointerId)) return;
            if (fireTriggerPointers.Count > 0) return;
            actions.InterruptForTacticalAction();
        }

        public static bool CapturesScreenPosition(Vector2 screenPosition) =>
            CapturesScreenPosition(screenPosition, includeStick: true);

        internal static bool CapturesScreenPosition(Vector2 screenPosition, bool includeStick)
        {
            if (!IsVisible) return false;
            foreach (var b in instance.buttons)
                if (b != null && b.IsWithin(screenPosition)) return true;
            if (!includeStick) return false;
            // The decorative stick is not a raycast target. Capture its
            // screen-space area so a second thumb never becomes lookFinger.
            if (instance.player != null)
            {
                Vector2 delta = screenPosition - instance.player.MoveStickScreenCenter;
                float radius = 110f * instance.player.MoveStickScreenScale;
                if (delta.sqrMagnitude <= radius * radius) return true;
            }
            return false;
        }

        /// <summary>Clear held Fire/Jump before switching control modes.</summary>
        public void CancelVehicleInputs() => ReleaseAllPointers();

        internal static void ReleaseFirePointers()
        {
            if (instance == null) return;
            foreach (var button in instance.buttons)
                if (button.Kind == Action.Fire) button.CancelHold();
        }

        internal static void ReleasePlayerPointers()
        {
            if (instance != null) instance.ReleaseAllPointers();
        }

        private void ReleaseAllPointers()
        {
            // On Android a fingerprint can disappear during app switching
            // without any PointerUp/Cancel from the UI EventSystem.
            // Otherwise the next touch cannot press these buttons again.
            foreach (var button in buttons)
                if (button != null) button.CancelHold();
            fireTriggerPointers.Clear();
            if (actions != null) actions.InterruptForTacticalAction();
            if (player != null) player.SetJumpHeld(false);
        }

        private void OnApplicationPause(bool paused)
        {
            if (paused) ReleaseAllPointers();
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) ReleaseAllPointers();
        }

        private void OnEnable()
        {
            // A paused or temporarily disabled HUD must reclaim its shared
            // input visibility after reactivation. Boot() only runs at scene
            // load, so OnDisable's cleared instance was previously never set
            // again, leaving the controls unresponsive on re-enable.
            // OnEnable precedes Build() for a newly added component: only
            // register an already constructed canvas and never steal another HUD.
            if (canvas == null || (instance != null && instance != this)) return;
            instance = this;
            UpdateSafeArea(true);
        }

        private void OnDisable()
        {
            ReleaseAllPointers();
            if (instance == this) instance = null;
        }
    }
}
