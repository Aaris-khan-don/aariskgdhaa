#if UNITY_EDITOR
using System;
using UnityEngine;

namespace Aaris.MapReview
{
    // Only the disposable native QA fixture creates this editor-only observer.
    // Sampling after production LateUpdate keeps pose and lock flags from the
    // same frame. Player builds contain neither the type nor the callback.
    [DefaultExecutionOrder(31000)]
    public sealed class AarisRivalPoseFrameObserver : MonoBehaviour
    {
        public Action Completed;
        private void LateUpdate() { Completed?.Invoke(); }
    }
}
#endif
