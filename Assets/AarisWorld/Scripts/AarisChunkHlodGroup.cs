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

        // Only combined distant building meshes participate. Detail roots,
        // individual fallback members and colliders keep their own lifecycle.
        private static readonly List<AarisChunkHlodGroup> groups = new List<AarisChunkHlodGroup>(24);
        private static Vector3 lastEye;
        private static bool limited, dirty;
        internal static bool Limited => limited;
        private Bounds worldBounds;
        private bool hiddenByBudget;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetGroups()
        {
            LimitDistantProxies(false, default(Vector3));
            groups.Clear();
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
            for (int i = 0; i < groups.Count; ++i)
            {
                var group = groups[i];
                // Test the closest point of the entire district. The return
                // margin includes the travel threshold, far beyond the 485 m
                // rival range. A narrow lens or flight releases all overrides.
                float range = group.hiddenByBudget ? 680f : 760f;
                bool hide = limited && group.worldBounds.SqrDistance(eye) > range * range;
                group.SetDistanceLimit(hide);
            }
        }

        private void SetDistanceLimit(bool hide)
        {
            if (hide == hiddenByBudget || proxy == null) return;
            // Never take ownership of a pre-existing exclusion. The regular
            // mixed-detail handoff still controls Renderer.enabled.
            if (hide && proxy.forceRenderingOff) return;
            proxy.forceRenderingOff = hide;
            hiddenByBudget = hide;
        }

        private void OnEnable()
        {
            if (proxy == null || members.Length < 2) return;
            foreach (AarisChunkFallbackVisibility member in members)
                if (member != null) member.BindHlod(this);
            Refresh();
            worldBounds = proxy.bounds;
            groups.Add(this);
            dirty = true;
        }

        private void OnDisable()
        {
            groups.Remove(this);
            SetDistanceLimit(false);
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
