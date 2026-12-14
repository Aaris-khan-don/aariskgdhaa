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
            if (!AarisMobileStreamingFrameGate.IsConstrainedDevice()) return;
            PlayerLoopSystem root = PlayerLoop.GetCurrentPlayerLoop();
            PlayerLoopSystem[] groups = root.subSystemList;
            for (int i = 0; i < groups.Length; i++)
            {
                if (groups[i].type == typeof(EarlyUpdate))
                    Prepend(ref groups[i], typeof(FrameStart),
                        AarisMobileStreamingFrameGate.BeginBudgetFrame);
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
            for (int i = 0; i < count; i++)
            {
                Touch touch = Input.GetTouch(i);
                // Reserve the input frame before optional scene/model work
                // on both thumbs. Holding or dragging the stick must leave
                // subsequent frames available for nearby tile preparation.
                bool left = touch.position.x < lookSide;
                if (touch.phase == TouchPhase.Began || touch.phase == TouchPhase.Ended ||
                    touch.phase == TouchPhase.Canceled)
                    AarisMobileStreamingFrameGate.ProtectInteraction(
                        AarisMobileStreamingFrameGate.FrameActivity.Input, 0);
                if (!left && touch.phase == TouchPhase.Moved)
                {
                    float motion = touch.deltaPosition.sqrMagnitude;
                    if (motion >= threshold)
                        AarisMobileStreamingFrameGate.ProtectInteraction(
                            AarisMobileStreamingFrameGate.FrameActivity.Turn, 2);
                    else if (motion >= 4f)
                        AarisMobileStreamingFrameGate.MarkActivity(
                            AarisMobileStreamingFrameGate.FrameActivity.Turn);
                }
            }
        }
    }
}
#endif
