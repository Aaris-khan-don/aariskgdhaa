#if UNITY_EDITOR
using System;
using UnityEngine;

namespace Aaris.MapReview
{
    // Editor regression input only. The Android player contains no probe type,
    // callbacks, objects or Update. Order 300 sits between HUD 250 and inventory
    // 310; its LateUpdate observes the HUD's actual completion callback.
    [DefaultExecutionOrder(300)]
    public sealed class AarisPlayerActionEdgeProbe : MonoBehaviour
    {
        public static Action FrameUpdate, FrameLateUpdate;
        public int ObservedUpdateFrame { get; private set; } = -1;
        public int ObservedLateFrame { get; private set; } = -1;

        private void Update()
        {
            ObservedUpdateFrame = Time.frameCount;
            FrameUpdate?.Invoke();
        }

        private void LateUpdate()
        {
            ObservedLateFrame = Time.frameCount;
            FrameLateUpdate?.Invoke();
        }

        private void OnDestroy()
        {
            FrameUpdate = null;
            FrameLateUpdate = null;
        }
    }
}
#endif
