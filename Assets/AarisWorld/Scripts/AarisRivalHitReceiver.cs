using UnityEngine;

namespace Aaris.MapReview
{
    /// <summary>
    /// An exact query-only companion to an admitted rival's movement controller.
    /// Unity's CCT actor publishes its query pose on the physics clock; this
    /// kinematic child exposes the same measured silhouette at the visible pose.
    /// The original CharacterController remains the sole contact authority.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class AarisRivalHitReceiver : MonoBehaviour
    {
        internal CharacterController SourceCapsule { get; private set; }
        internal AarisOfflineHealth SourceHealth { get; private set; }
        internal Transform SourceRoot { get; private set; }
        internal CapsuleCollider QueryCollider { get; private set; }
        private Rigidbody queryBody;
        private int authoredLayer;
        private bool active;

        internal bool IsActive => active && isActiveAndEnabled && queryBody != null &&
            QueryCollider != null && QueryCollider.enabled &&
            SourceCapsule != null && SourceCapsule.enabled && SourceHealth != null &&
            !SourceHealth.IsDead && SourceRoot != null && SourceRoot.gameObject.activeInHierarchy;

        // Admission configures a new controller while disabled, then enables
        // it once before calling Create. Measure only here, never in Publish.
        // A failed admission leaves the ordinary CCT and its layer untouched.
        internal static AarisRivalHitReceiver Create(CharacterController source)
        {
            if (source == null || !source.enabled || !source.gameObject.activeInHierarchy)
                return null;
            AarisOfflineHealth health = source.GetComponent<AarisOfflineHealth>();
            if (health == null || health.IsDead) return null;
            AarisRivalHitReceiver receiver = source.GetComponent<AarisRivalHitReceiver>();
            if (receiver != null && receiver.SourceCapsule == source &&
                receiver.QueryCollider != null && receiver.queryBody != null)
            {
                receiver.enabled = true;
                return receiver;
            }
            if (receiver != null) receiver.Dispose();
            if ((Physics.DefaultRaycastLayers & (1 << source.gameObject.layer)) == 0 ||
                !TryMeasureNativeSilhouette(source, out float radius, out float height))
                return null;
            if (receiver == null) receiver = source.gameObject.AddComponent<AarisRivalHitReceiver>();
            receiver.enabled = true;
            receiver.SourceCapsule = source;
            receiver.SourceHealth = health;
            receiver.SourceRoot = source.transform;
            receiver.authoredLayer = source.gameObject.layer;
            var node = new GameObject("Rival combat query receiver");
            node.layer = receiver.authoredLayer;
            node.transform.SetParent(source.transform, false);
            receiver.queryBody = node.AddComponent<Rigidbody>();
            receiver.queryBody.isKinematic = true;
            receiver.queryBody.useGravity = false;
            receiver.queryBody.interpolation = RigidbodyInterpolation.None;
            receiver.QueryCollider = node.AddComponent<CapsuleCollider>();
            receiver.QueryCollider.enabled = false;
            receiver.QueryCollider.direction = 1;
            receiver.QueryCollider.radius = radius;
            receiver.QueryCollider.height = height;
            receiver.QueryCollider.center = source.center;
            receiver.QueryCollider.isTrigger = false;
            // Contact filtering does not remove the shape from scene queries.
            // Keeping it out of all contacts also prevents a teleported
            // kinematic receiver from contributing false vehicle velocity.
            receiver.QueryCollider.excludeLayers = -1;
            receiver.QueryCollider.layerOverridePriority = 1;
            receiver.PublishPose();
            health.Died += receiver.OnSourceDied;
            return receiver;
        }

        private static bool TryMeasureNativeSilhouette(CharacterController source,
            out float radius, out float height)
        {
            radius = height = 0f;
            Transform root = source.transform;
            Vector3 scale = root.lossyScale;
            float radialScale = Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
            float verticalScale = Mathf.Abs(scale.y);
            if (radialScale < .001f || verticalScale < .001f) return false;
            Vector3 center = root.TransformPoint(source.center);
            float reach = Mathf.Max(1f, source.height * verticalScale + .5f);
            if (!source.Raycast(new Ray(center - Vector3.forward * reach, Vector3.forward),
                    out RaycastHit rear, reach * 2f) ||
                !source.Raycast(new Ray(center + Vector3.forward * reach, Vector3.back),
                    out RaycastHit front, reach * 2f) ||
                !source.Raycast(new Ray(center - Vector3.right * reach, Vector3.right),
                    out RaycastHit left, reach * 2f) ||
                !source.Raycast(new Ray(center + Vector3.right * reach, Vector3.left),
                    out RaycastHit right, reach * 2f) ||
                !source.Raycast(new Ray(center + Vector3.up * reach, Vector3.down),
                    out RaycastHit top, reach * 2f) ||
                !source.Raycast(new Ray(center - Vector3.up * reach, Vector3.up),
                    out RaycastHit bottom, reach * 2f)) return false;
            float worldRadius = (front.point.z - rear.point.z) * .5f;
            float crossRadius = (right.point.x - left.point.x) * .5f;
            float worldHeight = top.point.y - bottom.point.y;
            // Query geometry can be smaller than Collider.bounds. Preserve
            // that measured silhouette; do not hard-code PhysX's shrink factor.
            // These centre checks also reject calibration of an old moving pose.
            if (worldRadius <= .01f || worldHeight < worldRadius * 2f ||
                worldRadius > source.radius * radialScale * 1.05f ||
                worldHeight > source.height * verticalScale * 1.05f ||
                Mathf.Abs(crossRadius - worldRadius) > .01f ||
                Mathf.Abs((right.point.x + left.point.x) * .5f - center.x) > .01f ||
                Mathf.Abs((front.point.z + rear.point.z) * .5f - center.z) > .01f ||
                Mathf.Abs((top.point.y + bottom.point.y) * .5f - center.y) > .01f)
                return false;
            radius = worldRadius / radialScale;
            height = worldHeight / verticalScale;
            return true;
        }

        // Returns the resulting active state. No movement or velocity writes
        // are made to the source controller during either LOD transition.
        internal bool SetActive(bool value)
        {
            if (!value || !isActiveAndEnabled || SourceCapsule == null || !SourceCapsule.enabled ||
                SourceHealth == null || SourceHealth.IsDead || SourceRoot == null ||
                !SourceRoot.gameObject.activeInHierarchy || QueryCollider == null || queryBody == null)
            {
                if (QueryCollider != null) QueryCollider.enabled = false;
                if (active && SourceRoot != null && SourceRoot.gameObject.layer == 2)
                    SourceRoot.gameObject.layer = authoredLayer;
                active = false;
                return false;
            }
            if (!active)
            {
                int layer = SourceRoot.gameObject.layer;
                if ((Physics.DefaultRaycastLayers & (1 << layer)) == 0) return false;
                authoredLayer = layer;
                QueryCollider.gameObject.layer = authoredLayer;
                PublishPose();
                QueryCollider.enabled = true;
                // Built-in Ignore Raycast remains collidable in the saved
                // project's layer matrix. Only the old query shape is hidden.
                SourceRoot.gameObject.layer = 2;
                active = true;
            }
            return true;
        }

        internal void Publish()
        {
            if (!IsActive) { SetActive(false); return; }
            PublishPose();
        }

        private void PublishPose()
        {
            // Native Rigidbody pose publication is immediate for queries.
            // No MovePosition target, interpolation, global sync or reinsertion.
            queryBody.position = SourceRoot.position;
            queryBody.rotation = SourceRoot.rotation;
        }

        internal static bool TryGetCanonicalSource(Collider candidate,
            out CharacterController source)
        {
            source = null;
            if (candidate == null || candidate is CharacterController) return false;
            AarisRivalHitReceiver receiver = candidate.GetComponentInParent<AarisRivalHitReceiver>();
            if (receiver == null || !receiver.IsActive || receiver.QueryCollider != candidate)
                return false;
            source = receiver.SourceCapsule;
            return source != null;
        }

        internal static bool IsQueryReceiver(Collider candidate) =>
            TryGetCanonicalSource(candidate, out _);

        internal static bool IsActiveSourceCollider(Collider candidate)
        {
            if (!(candidate is CharacterController source)) return false;
            AarisRivalHitReceiver receiver = source.GetComponent<AarisRivalHitReceiver>();
            return receiver != null && receiver.IsActive && receiver.SourceCapsule == source;
        }

        private void OnSourceDied(AarisOfflineHealth _) => SetActive(false);
        private void OnDisable() => SetActive(false);
        private void OnDestroy() => Dispose();

        // Retain the inexpensive root marker for reuse after distant native
        // retirement. The owned Rigidbody/collider hierarchy is released.
        internal void Dispose()
        {
            SetActive(false);
            if (SourceHealth != null) SourceHealth.Died -= OnSourceDied;
            if (QueryCollider != null)
            {
                GameObject node = QueryCollider.gameObject;
#if UNITY_EDITOR
                if (!Application.isPlaying) DestroyImmediate(node);
                else Destroy(node);
#else
                Destroy(node);
#endif
            }
            QueryCollider = null;
            queryBody = null;
            SourceCapsule = null;
            SourceHealth = null;
            SourceRoot = null;
        }
    }
}
