using System.Collections.Generic;
using UnityEngine;

namespace Aaris.MapReview
{
    // An offline-built proxy of one spatially bounded group of silhouettes.
    // During a mixed-detail handoff, show the corresponding individual
    // silhouettes until the entire group is back to fallback.
    [DisallowMultipleComponent]
    public sealed class AarisChunkHlodGroup : MonoBehaviour
    {
        [SerializeField] private Renderer proxy;
        [SerializeField] private AarisChunkFallbackVisibility[] members =
            new AarisChunkFallbackVisibility[0];

        // Static district silhouettes only. Detail roots and the collider
        // index keep their independent lifetimes. One registry covers the
        // combined groups and single buildings outside the bake.
        private static readonly List<DistanceLimit> proxies = new List<DistanceLimit>(96);
        private static Vector3 lastEye;
        private static bool limited, dirty;
        internal static bool Limited => limited;
        private DistanceLimit distanceLimit;

        internal sealed class DistanceLimit
        {
            private readonly Renderer renderer;
            private readonly Bounds bounds;
            private bool hidden;

            internal DistanceLimit(Renderer target)
            {
                renderer = target;
                bounds = target.bounds;
                proxies.Add(this);
                dirty = true;
            }

            internal void Refresh(bool limit, Vector3 eye)
            {
                // Test the nearest edge. The return margin includes the
                // travel threshold, well beyond the 485 m rival range.
                float range = hidden ? 680f : 760f;
                bool hide = limit && bounds.SqrDistance(eye) > range * range;
                if (hide == hidden || renderer == null) return;
                // Never clear a pre-existing exclusion. Staged scene
                // handoffs still have sole ownership of Renderer.enabled.
                if (hide && renderer.forceRenderingOff) return;
                renderer.forceRenderingOff = hidden = hide;
            }

            internal void Release()
            {
                Refresh(false, default(Vector3));
                proxies.Remove(this);
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetGroups()
        {
            LimitDistantProxies(false, default(Vector3));
            proxies.Clear();
            limited = dirty = false;
        }

        internal static void LimitDistantProxies(bool groundOverload, Vector3 eye)
        {
            // A static group changes tier only after travel, on a mode switch
            // or when a newly enabled group needs its first evaluation.
            if (limited == groundOverload && (!limited ||
                (!dirty && (lastEye - eye).sqrMagnitude < 16f * 16f))) return;
            lastEye = eye;
            limited = groundOverload;
            dirty = false;
            for (int i = 0; i < proxies.Count; ++i)
                proxies[i].Refresh(limited, eye);
        }

        private void OnEnable()
        {
            if (proxy == null || members.Length < 2) return;
            foreach (AarisChunkFallbackVisibility member in members)
                if (member != null) member.BindHlod(this);
            Refresh();
            distanceLimit = new DistanceLimit(proxy);
        }

        private void OnDisable()
        {
            distanceLimit?.Release();
            distanceLimit = null;
            if (proxy != null) proxy.enabled = false;
            foreach (AarisChunkFallbackVisibility member in members)
                if (member != null) member.UnbindHlod(this);
        }

        internal void Refresh(AarisChunkFallbackVisibility changed = null)
        {
            if (proxy == null || !isActiveAndEnabled) return;
            bool proxyWasVisible = proxy.enabled;
            bool showProxy = changed == null || changed.WantsSilhouette;
            if (showProxy)
            {
                foreach (AarisChunkFallbackVisibility member in members)
                {
                    if (member != null && member.WantsSilhouette) continue;
                    showProxy = false;
                    break;
                }
            }
            // A staged transition inside a mixed group affects only that member.
            if (changed != null && showProxy == proxyWasVisible)
            {
                changed.SetSilhouetteRenderers(!showProxy && changed.WantsSilhouette);
                return;
            }
            if (proxyWasVisible != showProxy) proxy.enabled = showProxy;
            foreach (AarisChunkFallbackVisibility member in members)
                if (member != null) member.SetSilhouetteRenderers(!showProxy && member.WantsSilhouette);
        }
    }
}
