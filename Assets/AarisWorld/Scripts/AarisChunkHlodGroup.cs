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

        private void OnEnable()
        {
            if (proxy == null || members.Length < 2) return;
            foreach (AarisChunkFallbackVisibility member in members)
                if (member != null) member.BindHlod(this);
            Refresh();
        }

        private void OnDisable()
        {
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
