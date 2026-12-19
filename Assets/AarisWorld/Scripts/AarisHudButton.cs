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
        private readonly System.Collections.Generic.HashSet<int> heldPointers =
            new System.Collections.Generic.HashSet<int>(4);
        // One Fire finger owns camera aim; other fingers only hold Fire.
        private int aimPointerId = int.MinValue;
        private Vector2 lastAimPosition;
        private bool aimPositionKnown;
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
        internal bool OwnsFireDrag(int id) => id == aimPointerId && dragAim && HasPointers;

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
            if (!isHoldAction && heldPointers.Count > 0) return;
            if (!heldPointers.Add(eventData.pointerId)) return;
            if (heldPointers.Count == 1)
            {
                if (kind == AarisBattleHUD.Action.Fire)
                {
                    aimPointerId = eventData.pointerId;
                    lastAimPosition = eventData.position;
                    aimPositionKnown = true;
                }
                owner.Down(kind);
            }
            else if (waitingFirePositions != null)
                waitingFirePositions[eventData.pointerId] = eventData.position;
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
                !heldPointers.Contains(eventData.pointerId)) return;
            if (kind == AarisBattleHUD.Action.Fire)
            {
                if (dragAim && eventData.pointerId == aimPointerId)
                {
                    lastAimPosition = eventData.position;
                    aimPositionKnown = true;
                    owner.ForwardLookDelta(eventData.delta);
                }
                else if (waitingFirePositions != null)
                    waitingFirePositions[eventData.pointerId] = eventData.position;
            }
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            if (eventData == null) return;
            // StandaloneInputModule dispatches release before dragging on
            // the last sample. Count only new, coherent travel by this owner.
            if (dragAim && owner != null && aimPositionKnown &&
                eventData.pointerId == aimPointerId && heldPointers.Contains(aimPointerId))
                FinishFireDrag(eventData);
            ReleasePointer(eventData.pointerId);
        }

        private void FinishFireDrag(PointerEventData eventData)
        {
            // Legacy uGUI sends PointerUp for both Ended and Canceled.
            // Only this module maps pointer IDs directly to native fingers.
            if (eventData.pointerId >= 0 && EventSystem.current != null &&
                EventSystem.current.currentInputModule is StandaloneInputModule)
            {
                int count = Input.touchCount;
                for (int i = 0; i < count; i++)
                {
                    Touch touch = Input.GetTouch(i);
                    if (touch.fingerId != eventData.pointerId) continue;
                    if (AarisThirdPersonPlayer.TryFinishLook(touch, lastAimPosition, out Vector2 delta))
                        owner.ForwardLookDelta(delta);
                    return;
                }
                if (count > 0) return;
            }

            // Mouse, synthetic pointers and other modules have no native phase.
            Vector2 remaining = eventData.position - lastAimPosition;
            if (remaining.sqrMagnitude > 0f && Vector2.Dot(remaining, eventData.delta) > 0f)
                owner.ForwardLookDelta(remaining);
        }

        private void ReleasePointer(int pointerId)
        {
            if (!heldPointers.Remove(pointerId)) return;
            // Promote a remaining Fire finger without cancelling the shot.
            if (pointerId == aimPointerId)
            {
                aimPointerId = int.MinValue;
                aimPositionKnown = false;
                foreach (int pointer in heldPointers)
                {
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
            if (heldPointers.Count == 0 && owner != null) owner.Up(kind);
        }

        // PointerUp is usually delivered by the EventSystem. A lost touch
        // snapshot (without focus loss) can otherwise leave Fire/Jump held
        // forever. Reconcile after EventSystem.Update, never infer ownership
        // from a new touch's screen position.
        private void LateUpdate()
        {
            if (heldPointers.Count == 0) return;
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
            foreach (int pointerId in heldPointers)
            {
                if (!IsPointerPhysicallyHeld(pointerId))
                    stalePointers.Add(pointerId);
            }
            for (int i = 0; i < stalePointers.Count; i++)
                ReleasePointer(stalePointers[i]);
            stalePointers.Clear();
        }

        private static bool IsPointerPhysicallyHeld(int pointerId)
        {
            if (pointerId == PointerInputModule.kMouseLeftId)
                return Input.GetMouseButton(0);

            int count = Input.touchCount;
            for (int i = 0; i < count; i++)
            {
                Touch touch = Input.GetTouch(i);
                if (touch.fingerId == pointerId &&
                    touch.phase != TouchPhase.Ended &&
                    touch.phase != TouchPhase.Canceled)
                    return true;
            }
            return false;
        }

        public void OnCancel(BaseEventData eventData) => Release();

        internal void CancelHold() => Release();

        private void Release()
        {
            if (heldPointers.Count == 0)
            {
                aimPointerId = int.MinValue;
                return;
            }
            heldPointers.Clear();
            waitingFirePositions?.Clear();
            aimPointerId = int.MinValue;
            if (owner != null) owner.Up(kind);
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
