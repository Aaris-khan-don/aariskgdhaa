using System.Collections;
using UnityEngine;

namespace Aaris.MapReview
{
    public sealed partial class AarisOfflineBRDirector
    {
        internal sealed class RivalHeadQuery
        {
            internal Rigidbody body;
            internal SphereCollider shape;
        }

        private readonly RivalHeadQuery[] rivalHeadQueries = new RivalHeadQuery[RivalCount];
        private bool rivalHeadQueriesReady, rivalHeadAnatomyReady;
        private Vector3 rivalHeadQueryLocalCenter;
        private float rivalHeadQueryRadius;

        private void FitRivalHeadAnatomy(Transform head, Vector3 minimum, Vector3 maximum)
        {
            Vector3 size = maximum - minimum;
            rivalHeadQueryRadius = Mathf.Clamp(Mathf.Min(size.x, size.z) * .5f, .085f, .125f);
            Vector3 center = (minimum + maximum) * .5f;
            center.y = maximum.y - rivalHeadQueryRadius;
            Vector3 worldCenter = transform.position + transform.rotation * center;
            rivalHeadQueryLocalCenter = head.InverseTransformPoint(worldCenter);
            rivalHeadAnatomyReady = true;
        }

        private IEnumerator PrewarmRivalHeadQueries()
        {
            if (rivalHeadQueriesReady) yield break;
            // On a small phone only the opening patrol must be ready before
            // the clock starts. The rest are prepared ahead of their own
            // roster slot, never on first aim, contact or animation wake.
            int count = AarisMobileStreamingFrameGate.IsConstrainedDevice()
                ? OpeningEncounterRivals : RivalCount;
            for (int slot = 0; slot < count; slot++)
            {
                while (!PrepareRivalQuery(slot)) yield return null;
                yield return null;
            }
            rivalHeadQueriesReady = true;
        }

        private bool PrepareRivalQuery(int slot)
        {
            if (rivalHeadQueries[slot] != null) return true;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                AarisMobileStreamingFrameGate.Work.RivalReceiver, due: true)) return false;
            long startedAt = AarisMobileStreamingFrameGate.Timestamp();
#endif
            var node = new GameObject("Prewarmed rival anatomical head query");
            node.SetActive(false);
            node.transform.SetParent(transform, false);
            var body = node.AddComponent<Rigidbody>();
            body.isKinematic = true; body.useGravity = false;
            body.interpolation = RigidbodyInterpolation.None;
            var shape = node.AddComponent<SphereCollider>();
            shape.enabled = false; shape.isTrigger = false;
            shape.radius = rivalHeadAnatomyReady ? rivalHeadQueryRadius : .10f;
            shape.excludeLayers = -1; shape.layerOverridePriority = 1;
            // Keep the tiny kinematic actor resident. Only its query
            // shape is admitted later; no new hierarchy or component
            // is created when this roster slot approaches the camera.
            node.SetActive(true);
            rivalHeadQueries[slot] = new RivalHeadQuery { body = body, shape = shape };
#if UNITY_ANDROID && !UNITY_EDITOR
            AarisMobileStreamingFrameGate.RecordMeasuredWork(
                AarisMobileStreamingFrameGate.Work.RivalReceiver, startedAt);
#endif
            return true;
        }

        internal bool TryRivalHeadQuery(int slot, out RivalHeadQuery query)
        {
            query = (uint)slot < rivalHeadQueries.Length ? rivalHeadQueries[slot] : null;
            return rivalHeadQueriesReady && query != null && query.body != null && query.shape != null;
        }

        internal bool TryRivalHeadAnatomy(out Vector3 localCenter, out float radius)
        {
            localCenter = rivalHeadQueryLocalCenter; radius = rivalHeadQueryRadius;
            return rivalHeadAnatomyReady;
        }

        private void DisposeRivalHeadQueries()
        {
            for (int slot = 0; slot < rivalHeadQueries.Length; slot++)
            {
                RivalHeadQuery query = rivalHeadQueries[slot];
                if (query == null) continue;
                if (query.shape != null) query.shape.enabled = false;
                if (query.body != null) Destroy(query.body.gameObject);
                rivalHeadQueries[slot] = null;
            }
            rivalHeadQueriesReady = false;
        }
    }

    internal sealed partial class AarisOfflineRival
    {
        private void BindRivalHeadQuery()
        {
            if (hitReceiver != null && owner != null && owner.TryRivalHeadQuery(spatialSlot,
                out AarisOfflineBRDirector.RivalHeadQuery query))
                hitReceiver.BindHeadQuery(query.body, query.shape);
        }

        private void PublishRivalHeadQuery()
        {
            if (hitReceiver == null) return;
            if (!IsAlive || !hitReceiver.IsActive)
            { hitReceiver.ClearHeadPose(); return; }
            if (visualRoot != null && visualRoot.activeInHierarchy && !detailedRenderingSuppressed &&
                rivalPoseReady && rivalHead != null && owner != null &&
                owner.TryRivalHeadAnatomy(out Vector3 center, out float radius))
            {
                hitReceiver.PublishHeadPose(rivalHead.TransformPoint(center), radius);
                return;
            }
            if (!PublishRivalFarHeadQuery()) hitReceiver.ClearHeadPose();
        }

        private bool PublishRivalFarHeadQuery()
        {
            if (hitReceiver == null || !hitReceiver.IsActive || !IsAlive || farVisualRoot == null ||
                !farVisualRoot.activeInHierarchy || !lastCameraRelevant) return false;
            // Matches the existing authored far-LOD head box, not a stale
            // skinned bone. The body proxy and movement CCT stay unchanged.
            Transform far = farVisualRoot.transform;
            Vector3 scale = far.lossyScale;
            float radius = .15f * Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            hitReceiver.PublishHeadPose(far.TransformPoint(new Vector3(0f, 1.65f, 0f)), radius);
            return true;
        }
    }
}
