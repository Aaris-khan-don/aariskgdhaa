#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;

namespace Aaris.MapReview
{
    // Establish a current-frame stopwatch before fixed simulation. Sample raw
    // input before any MonoBehaviour can admit background native work.
    internal static class AarisMobileFrameLoop
    {
        private struct FrameStart { }
        private struct InteractionInput { }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Install()
        {
            PlayerLoopSystem root = PlayerLoop.GetCurrentPlayerLoop();
            PlayerLoopSystem[] groups = root.subSystemList;
            for (int i = 0; i < groups.Length; i++)
            {
                if (groups[i].type == typeof(EarlyUpdate))
                    Prepend(ref groups[i], typeof(FrameStart),
                        AarisMobileStreamingFrameGate.BeginOptionalFrame);
                if (groups[i].type == typeof(PreUpdate))
                    Prepend(ref groups[i], typeof(InteractionInput), ReadGesture);
            }
            PlayerLoop.SetPlayerLoop(root);
        }

        private static void Prepend(ref PlayerLoopSystem group, Type type,
            PlayerLoopSystem.UpdateFunction update)
        {
            PlayerLoopSystem[] old = group.subSystemList;
            foreach (PlayerLoopSystem item in old)
                if (item.type == type) return;
            var next = new PlayerLoopSystem[old.Length + 1];
            next[0] = new PlayerLoopSystem { type = type, updateDelegate = update };
            Array.Copy(old, 0, next, 1, old.Length);
            group.subSystemList = next;
        }

        private static void ReadGesture()
        {
            if (!AarisMobileStreamingFrameGate.PaceOptionalWork) return;
            // A held finger has no Began edge. Reserve only its due frames
            // before early streamers run, even for a released buffered tap.
            // TryFire still owns the actual shot event and its recovery tail.
            if (AarisBattleHUD.HasDueFireInput)
                AarisMobileStreamingFrameGate.ProtectInteraction(
                    AarisMobileStreamingFrameGate.FrameActivity.Input, 0);
            int count = Input.touchCount;
            if (count == 0) return;
            float minimum = Mathf.Max(20f, Screen.height * 0.032f);
            float threshold = minimum * minimum;
            float lookSide = Screen.width * 0.40f;
            // The foot and flight controllers own a look gesture until
            // release, even if a long sweep crosses the screen split.
            var player = AarisBattleHUD.InputPlayer;
            bool onFoot = player != null && player.isActiveAndEnabled;
            int move = onFoot ? player.MoveFingerId : -1;
            int look = onFoot ? player.LookFingerId : -1;
            if (!onFoot && player != null && player.Flight != null)
            {
                // The canopy stick keeps its pointer even beyond the screen split.
                move = player.Flight.MoveFingerId;
                look = player.Flight.LookFingerId;
            }
            Vector2 lookTravel = default, fireTravel = default;
            float wallMotion = 0f, fallbackMotion = 0f;
            for (int i = 0; i < count; i++)
            {
                Touch touch = AarisHudButton.FrameTouch(i);
                // Reserve the input frame before optional scene/model work
                // on both thumbs. Holding or dragging the stick must leave
                // subsequent frames available for nearby tile preparation.
                if (touch.phase == TouchPhase.Began || touch.phase == TouchPhase.Ended ||
                    touch.phase == TouchPhase.Canceled)
                    AarisMobileStreamingFrameGate.ProtectInteraction(
                        AarisMobileStreamingFrameGate.FrameActivity.Input, 0);
                bool lift = touch.phase == TouchPhase.Ended;
                if ((!lift && touch.phase != TouchPhase.Moved) || touch.fingerId == move) continue;

                // Preview the same unconsumed pixels as the motor and HUD.
                // Android can repeat a native delta or report zero after a move.
                // Only the owner updates its baseline later in the frame.
                Vector2 origin = default;
                bool fire = false, wall = false;
                if (touch.fingerId != look)
                {
                    // Jump, spare Fire fingers and drive arrows retain their
                    // press outside the button. Only the aim owner can turn.
                    if (onFoot)
                    {
                        fire = AarisBattleHUD.TryGetFireDragOrigin(touch.fingerId, out origin, out bool captured);
                        if (captured && !fire) continue;
                        if (!captured)
                            wall = AarisOfflineTacticalHUD.TryGetWallDragOrigin(touch.fingerId, out origin);
                    }
                    else if (touch.position.x >= lookSide && AarisVehicleHUD.OwnsDrivePointer(touch.fingerId))
                        continue;
                }
                if (touch.fingerId == look || touch.position.x >= lookSide || fire || wall)
                {
                    if (touch.fingerId == look)
                        origin = onFoot ? player.LastLookPosition : player.Flight.LastLookPosition;
                    else if (!fire && !wall)
                    {
                        // An unowned lift has no baseline. Its native delta may be stale.
                        if (!lift) fallbackMotion = Mathf.Max(fallbackMotion, touch.deltaPosition.sqrMagnitude);
                        continue;
                    }

                    // A short swipe may deliver all its motion on lift. Preview
                    // exactly what the owner will consume without advancing it.
                    Vector2 travel;
                    if (!lift) travel = touch.position - origin;
                    else if (!AarisThirdPersonPlayer.TryFinishLook(touch, origin, out travel)) continue;
                    if (wall) wallMotion = travel.sqrMagnitude;
                    else if (fire)
                    {
                        // Either button may deliver the first real drag. One
                        // conservative preview is enough, never stack them.
                        if (travel.sqrMagnitude > fireTravel.sqrMagnitude) fireTravel = travel;
                    }
                    else lookTravel = travel;
                }
            }
            // Preview both axes before the first streamer runs. A small
            // horizontal correction must not hide a large vertical swipe.
            if (fireTravel.sqrMagnitude < .0001f) fireTravel = default;
            float aim = AarisThirdPersonPlayer.ResolveAimDrag(lookTravel, fireTravel).sqrMagnitude;
            float motion = Mathf.Max(aim > 0f ? aim : wallMotion, fallbackMotion);
            if (motion >= threshold)
                AarisMobileStreamingFrameGate.ProtectInteraction(
                    AarisMobileStreamingFrameGate.FrameActivity.Turn, 2);
            else if (motion >= 4f || aim >= 1f)
                AarisMobileStreamingFrameGate.MarkActivity(
                    AarisMobileStreamingFrameGate.FrameActivity.Turn);
        }
    }
}
#endif
