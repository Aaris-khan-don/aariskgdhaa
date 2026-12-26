using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    /// <summary>
    /// Touch lifecycle is tracked per pointer. Hold-fire is released by either
    /// pointer up, a disabled button, scene unload or application pause.
    /// </summary>
    public sealed class AarisHudButton : MonoBehaviour,
        IPointerDownHandler, IPointerUpHandler, ICancelHandler, IDragHandler,
        IInitializePotentialDragHandler
    {
        private AarisBattleHUD owner;
        private AarisBattleHUD.Action kind;
        private Image background, symbol;
        private bool dragAim, iconPressed;
        private bool? lastSelected, lastArmed;
        private RectTransform bounds;
        // Fire and Jump are hold actions: multiple fingers may overlap.
        // The action remains held until the LAST finger releases, unlike
        // the previous single-pointer implementation that stopped Fire early.
        // Android may reuse an ID on the next touch without delivering a lift.
        // Only a down event on this button may claim a fresh Began sample.
        private readonly System.Collections.Generic.Dictionary<int, int> heldPointers =
            new System.Collections.Generic.Dictionary<int, int>(4);
        // One Fire finger owns camera aim; other fingers only hold Fire.
        private int aimPointerId = int.MinValue;
        private Vector2 lastAimPosition;
        private bool aimPositionKnown;
        private int lastReconcileFrame = -1;
        // Only overlapping Fire contacts need a separate baseline. Keep the
        // common single-finger drag path free of dictionary updates.
        private System.Collections.Generic.Dictionary<int, Vector2> waitingFirePositions;
        // Reused only while a button is held; no per-frame allocation.
        private readonly System.Collections.Generic.List<int> stalePointers =
            new System.Collections.Generic.List<int>(4);
        private static readonly Color Normal = Color.white;
        private static readonly Color Selected = new Color(1f, 0.85f, 0.62f, 1f);

        internal AarisBattleHUD.Action Kind => kind;
        internal bool HasPointers => heldPointers.Count > 0;
        internal bool OwnsPointer(int id) => heldPointers.ContainsKey(id);
        internal bool TryGetFireDragOrigin(int id, out Vector2 origin)
        {
            origin = lastAimPosition;
            return id == aimPointerId && dragAim && aimPositionKnown && HasPointers;
        }

        internal void Configure(AarisBattleHUD controller, AarisBattleHUD.Action action,
            Image image, Image icon, bool canDragAim)
        {
            owner = controller;
            kind = action;
            background = image;
            symbol = icon;
            dragAim = canDragAim;
            if (dragAim && kind == AarisBattleHUD.Action.Fire && waitingFirePositions == null)
                waitingFirePositions = new System.Collections.Generic.Dictionary<int, Vector2>(3);
            bounds = transform as RectTransform;
        }

        internal bool IsWithin(Vector2 point) =>
            isActiveAndEnabled && bounds != null &&
            RectTransformUtility.RectangleContainsScreenPoint(bounds, point, null);

        internal void SetSelected(bool selected)
        {
            // A second button can keep Fire selected after this thumb lifts.
            // Track the local press separately so its icon still springs back.
            if (lastSelected == selected && iconPressed == HasPointers) return;
            lastSelected = selected;
            Color tint = selected || HasPointers ? Selected :
                kind == AarisBattleHUD.Action.Fire ? AarisMobileHudStyle.Warm : Normal;
            if (background != null && background.color != tint) background.color = tint;
            // Leave the hit rectangle fixed for drag and multi-touch ownership.
            if (symbol == null) return;
            Color ink = HasPointers ? AarisMobileHudStyle.Warm :
                selected ? AarisMobileHudStyle.Mint : Normal;
            if (symbol.color != ink) symbol.color = ink;
            if (iconPressed == HasPointers) return;
            iconPressed = HasPointers;
            symbol.rectTransform.localScale = iconPressed ? Vector3.one * .87f : Vector3.one;
        }

        internal void ShowFireSymbol(bool armed)
        {
            if (lastArmed == armed) return;
            Sprite desired = AarisMobileHudStyle.SpriteFor(armed ?
                AarisMobileHudStyle.Icon.Fire : AarisMobileHudStyle.Icon.Fist);
            if (symbol.sprite != desired) symbol.sprite = desired;
            if (desired != null) lastArmed = armed;
            else lastArmed = null;
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (!isActiveAndEnabled || owner == null || !AarisBattleHUD.IsVisible || eventData == null ||
                eventData.button != PointerEventData.InputButton.Left) return;
            bool isHoldAction = kind == AarisBattleHUD.Action.Fire ||
                kind == AarisBattleHUD.Action.Jump;
            int id = eventData.pointerId;
            if (heldPointers.TryGetValue(id, out int pressed))
            {
                if (pressed == Time.frameCount || id < 0) return;
                // Start a new drag at this press, never at the last location
                // of a previous contact with the same ID.
                ReleasePointer(id, true);
            }
            if (!isHoldAction && heldPointers.Count > 0) return;
            heldPointers.Add(id, Time.frameCount);
            if (kind == AarisBattleHUD.Action.Fire)
            {
                // Resolve WALL confirmation before assigning aim. Its finger
                // stays captured but cannot block the next trigger's swipe.
                owner.Down(kind, id);
                if (!owner.IsFireTriggerPointer(id)) return;
                if (aimPointerId == int.MinValue || !owner.IsFireTriggerPointer(aimPointerId))
                {
                    if (aimPointerId != int.MinValue) owner.ReleaseLookOwner(aimPointerId);
                    aimPointerId = id;
                    lastAimPosition = eventData.position;
                    aimPositionKnown = true;
                }
                else if (waitingFirePositions != null)
                    waitingFirePositions[id] = eventData.position;
            }
            else if (heldPointers.Count == 1) owner.Down(kind, id);
        }

        // Fire is a continuous look input, not a draggable UI item. Unity's
        // default pixel drag threshold discards initial micro-aim motion.
        // Disable it for this pointer only; never change the global EventSystem.
        public void OnInitializePotentialDrag(PointerEventData eventData)
        {
            if (eventData != null && dragAim && kind == AarisBattleHUD.Action.Fire)
                eventData.useDragThreshold = false;
        }

        // Fire can drag to aim while held. Jump is a vertical ACTION,
        // not a second look joystick: routing its drag into camera aim while
        // also dragging Fire made jump-shots rotate the camera twice and
        // produced unpredictable left/right swipes on 2-thumb Android play.
        // Keep independent held-pointer ownership and jumping unchanged.
        public void OnDrag(PointerEventData eventData)
        {
            if (owner == null || eventData == null || !AarisBattleHUD.IsVisible ||
                !heldPointers.ContainsKey(eventData.pointerId)) return;
            if (kind == AarisBattleHUD.Action.Fire)
            {
                if (dragAim && eventData.pointerId == aimPointerId)
                {
                    // The lift and every drag must consume the same position
                    // history. A repeated delta at rest must not steal this
                    // frame's camera turn from a subsequent real correction.
                    Vector2 travel = aimPositionKnown ? eventData.position - lastAimPosition : Vector2.zero;
                    lastAimPosition = eventData.position;
                    aimPositionKnown = true;
                    if (travel.sqrMagnitude > 0f) owner.ForwardLookDelta(travel, eventData.pointerId);
                }
                else if (waitingFirePositions != null && waitingFirePositions.ContainsKey(eventData.pointerId))
                    waitingFirePositions[eventData.pointerId] = eventData.position;
            }
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            if (eventData == null || !heldPointers.ContainsKey(eventData.pointerId)) return;
            bool cancelled = false, nativeSample = false;
            Touch sample = default;
            // Only legacy uGUI maps positive IDs directly to native fingers.
            if (eventData.pointerId >= 0 && EventSystem.current != null &&
                EventSystem.current.currentInputModule is StandaloneInputModule)
            {
                int count = Input.touchCount;
                for (int i = 0; i < count; i++)
                {
                    Touch touch = FrameTouch(i);
                    if (touch.fingerId != eventData.pointerId) continue;
                    sample = touch;
                    nativeSample = true;
                    break;
                }
                cancelled = CancelNativeRelease(nativeSample, sample.phase, Application.isMobilePlatform, count);
            }
            // StandaloneInputModule dispatches release before dragging on
            // the last sample. A cancelled or orphaned release never adds
            // aim travel, nor can it leave a buffered attack or jump.
            if (!cancelled && dragAim && owner != null && aimPositionKnown &&
                eventData.pointerId == aimPointerId)
            {
                if (nativeSample)
                {
                    if (AarisThirdPersonPlayer.TryFinishLook(sample, lastAimPosition, out Vector2 delta))
                        owner.ForwardLookDelta(delta, eventData.pointerId);
                }
                else
                {
                    Vector2 remaining = eventData.position - lastAimPosition;
                    if (remaining.sqrMagnitude > 0f && Vector2.Dot(remaining, eventData.delta) > 0f)
                        owner.ForwardLookDelta(remaining, eventData.pointerId);
                }
            }
            ReleasePointer(eventData.pointerId, cancelled);
        }

        // Positive-ID synthetic Editor tests have no physical touch array.
        // On a real phone only an actual Ended sample proves a valid lift.
        internal static bool CancelNativeRelease(bool found, TouchPhase phase, bool mobile, int touchCount) =>
            found ? phase != TouchPhase.Ended : mobile || touchCount > 0;

        private void ReleasePointer(int pointerId, bool cancelled = false)
        {
            if (!heldPointers.Remove(pointerId)) return;
            // Promote a remaining Fire finger without cancelling the shot.
            if (pointerId == aimPointerId)
            {
                owner?.ReleaseLookOwner(pointerId);
                aimPointerId = int.MinValue;
                aimPositionKnown = false;
                foreach (var contact in heldPointers)
                {
                    int pointer = contact.Key;
                    if (owner == null || !owner.IsFireTriggerPointer(pointer)) continue;
                    aimPointerId = pointer;
                    // A short swipe can end before the promoted finger gets
                    // its first OnDrag. Ignore all movement before takeover.
                    if (waitingFirePositions != null)
                    {
                        aimPositionKnown = waitingFirePositions.TryGetValue(pointer, out lastAimPosition);
                        waitingFirePositions.Remove(pointer);
                    }
                    break;
                }
            }
            else waitingFirePositions?.Remove(pointerId);
            if (heldPointers.Count == 0) aimPointerId = int.MinValue;
            if (kind == AarisBattleHUD.Action.Fire && owner != null)
            {
                if (cancelled) owner.Cancel(kind, pointerId);
                else owner.Up(kind, pointerId);
            }
            else if (heldPointers.Count == 0 && owner != null)
            {
                if (cancelled) owner.Cancel(kind, pointerId);
                else owner.Up(kind, pointerId);
            }
        }

        // Reconcile after EventSystem.Update and BEFORE the motor consumes
        // a buffered jump. LateUpdate is a fallback when the motor is off.
        private void LateUpdate() => ReconcilePhysicalPointers();

        internal void ReconcilePhysicalPointers()
        {
            if (heldPointers.Count == 0 || lastReconcileFrame == Time.frameCount) return;
            lastReconcileFrame = Time.frameCount;
            if (!AarisBattleHUD.IsVisible)
            {
                Release();
                return;
            }
            // A replaced/destroyed EventSystem can never deliver the matching
            // PointerUp. Release now instead of leaving a held action latched.
            if (EventSystem.current == null)
            {
                Release();
                return;
            }
            // Only StandaloneInputModule guarantees the legacy finger-ID map.
            // For other modules, do not guess which remaining finger owns us;
            // conservatively release once NO physical touch/mouse remains.
            if (!(EventSystem.current.currentInputModule is StandaloneInputModule))
            {
                if (Input.touchCount == 0 && !Input.GetMouseButton(0)) Release();
                return;
            }

            stalePointers.Clear();
            foreach (var contact in heldPointers)
            {
                if (dragAim && kind == AarisBattleHUD.Action.Fire && contact.Key >= 0)
                {
                    if (!TryGetHeldTouch(contact.Key, contact.Value, out Touch touch))
                        stalePointers.Add(contact.Key);
                    else if (touch.phase == TouchPhase.Moved)
                        ReconcileFireMotion(touch);
                }
                else if (!IsPointerPhysicallyHeld(contact.Key, contact.Value))
                    stalePointers.Add(contact.Key);
            }
            for (int i = 0; i < stalePointers.Count; i++)
                ReleasePointer(stalePointers[i], true);
            stalePointers.Clear();
        }

        // Use the native sample already inspected to validate the hold.
        // OnDrag normally consumed it. If uGUI skipped a packet, take only
        // the unconsumed distance before the motor places the shot camera.
        private void ReconcileFireMotion(Touch touch)
        {
            int id = touch.fingerId;
            if (id == aimPointerId && aimPositionKnown && owner != null)
            {
                Vector2 travel = AarisThirdPersonPlayer.MoveLook(touch, ref lastAimPosition);
                if (travel.sqrMagnitude > 0f) owner.ForwardLookDelta(travel, id);
            }
            else if (waitingFirePositions != null && waitingFirePositions.ContainsKey(id))
                waitingFirePositions[id] = touch.position;
        }

        // Only use this after identifying StandaloneInputModule. Other UI
        // modules need not map their pointer IDs to Input.GetTouch indices.
        internal static bool IsPointerPhysicallyHeld(int pointerId, int pressedFrame)
        {
            if (pointerId == PointerInputModule.kMouseLeftId)
                return Input.GetMouseButton(0);
            return TryGetHeldTouch(pointerId, pressedFrame, out _);
        }

        private static bool TryGetHeldTouch(int pointerId, int pressedFrame, out Touch sample)
        {
            int count = Input.touchCount;
            for (int i = 0; i < count; i++)
            {
                Touch touch = FrameTouch(i);
                if (touch.fingerId == pointerId && ContinuesPress(touch.phase, pressedFrame, Time.frameCount))
                {
                    sample = touch;
                    return true;
                }
            }
            sample = default;
            return false;
        }

        // The legacy input snapshot is stable for one frame. Reconciliation,
        // releases and both motor passes all walk the same list. Share the
        // native reads, never the finger ownership or the per-button baseline.
        private static readonly Touch[] frameTouches = new Touch[10];
        private static int sampledFrame = -1, sampledCount;

        internal static Touch FrameTouch(int i)
        {
            if (i >= frameTouches.Length) return Input.GetTouch(i);
            int frame = Time.frameCount;
            if (frame != sampledFrame)
            {
                sampledFrame = frame;
                sampledCount = 0;
            }
            while (sampledCount <= i)
            {
                frameTouches[sampledCount] = Input.GetTouch(sampledCount);
                sampledCount++;
            }
            return frameTouches[i];
        }

        internal static bool ContinuesPress(TouchPhase phase, int pressedFrame, int frame) =>
            phase == TouchPhase.Moved || phase == TouchPhase.Stationary ||
            (phase == TouchPhase.Began && pressedFrame == frame);

        public void OnCancel(BaseEventData eventData) => Release();

        internal void CancelHold() => Release();

        private void Release()
        {
            if (heldPointers.Count == 0)
            {
                aimPointerId = int.MinValue;
                return;
            }
            if (aimPointerId != int.MinValue) owner?.ReleaseLookOwner(aimPointerId);
            stalePointers.Clear();
            if (kind == AarisBattleHUD.Action.Fire)
                foreach (var contact in heldPointers) stalePointers.Add(contact.Key);
            heldPointers.Clear();
            waitingFirePositions?.Clear();
            aimPointerId = int.MinValue;
            if (owner != null)
            {
                if (kind == AarisBattleHUD.Action.Fire)
                {
                    for (int i = 0; i < stalePointers.Count; i++)
                        owner.Cancel(kind, stalePointers[i]);
                }
                else owner.Cancel(kind, int.MinValue);
            }
            stalePointers.Clear();
        }

        // Android can suspend or lose focus while a Fire/Jump finger is down.
        // Unity is not guaranteed to dispatch PointerUp/Cancel on resume.
        // Clear the exact owned pointers and release the action so the next
        // physical touch can start a fresh hold instead of being ignored.
        private void OnApplicationPause(bool paused)
        {
            if (paused) Release();
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) Release();
        }

        private void OnDisable() => Release();
    }
}
