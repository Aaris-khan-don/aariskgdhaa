using UnityEngine;

namespace Aaris.MapReview
{
    public sealed partial class AarisNearbyColliders
    {
        // The saved map has one elevated transport mesh at this exact path.
        // Its native shape, not its bounds, establishes deck height/clearance.
        // Reuse ordinary index ownership and short support-pin expiry.
        private int rivalPierIndex = -1;
        private readonly RaycastHit[] rivalPierSweepHits = new RaycastHit[16];
        private readonly Collider[] rivalPierOverlapHits = new Collider[16];

        private void IndexRivalPier(int index, MeshCollider collider)
        {
            Transform node = collider.transform;
            if (rivalPierIndex >= 0 || node.name != "Port_Sea_Pier" ||
                node.parent == null || node.parent.name != "EasternPort" ||
                collider.isTrigger || collider.attachedRigidbody != null) return;
            rivalPierIndex = index;
            // Initializes the existing support-deadline array even though
            // this source mesh deliberately has no house traversal metadata.
            IndexArchitecturalMovement(index, collider);
        }

        internal bool HasRivalPierAlong(Vector3 feet, Vector3 travel)
        {
            if (!indexReady || rivalPierIndex < 0 || worldBounds == null) return false;
            Bounds probe = new Bounds(feet + travel * .5f,
                new Vector3(.8f + Mathf.Abs(travel.x), 1.4f + Mathf.Abs(travel.y),
                    .8f + Mathf.Abs(travel.z)));
            return worldBounds[rivalPierIndex].Intersects(probe);
        }

        internal void EnsureRivalPierSupport(Vector3 feet, Vector3 travel)
        {
            travel.y = 0f;
            Vector3 ahead = travel.sqrMagnitude > .000001f ? travel.normalized * 1.5f : Vector3.zero;
            if (!HasRivalPierAlong(feet, ahead)) return;
            PinRivalPier();
        }

        private Collider PinRivalPier()
        {
            if (!isActiveAndEnabled || !indexReady || rivalPierIndex < 0 ||
                architecturalSupportUntil == null) return null;
            Collider pier = obstacles[rivalPierIndex];
            if (pier == null || pier.isTrigger || !pier.gameObject.activeInHierarchy ||
                pier.attachedRigidbody != null ||
                (Physics.DefaultRaycastLayers & (1 << pier.gameObject.layer)) == 0 ||
                !pier.enabled && !disabledByStreaming[rivalPierIndex]) return null;
            architecturalSupportUntil[rivalPierIndex] = Time.unscaledTime + .75f;
            if (!pier.enabled)
            {
                AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
                pier.enabled = true;
                disabledByStreaming[rivalPierIndex] = false;
            }
            RetainForNextRefresh(rivalPierIndex);
            return pier;
        }

        internal bool TryRivalPierHeight(Vector3 feet, out float height)
        {
            height = 0f;
            if (!HasRivalPierAlong(feet, Vector3.zero)) return false;
            Collider pier = PinRivalPier();
            if (pier == null) return false;
            // Same .28m step and .42m drop policy as authored house support,
            // accounting for the rival's existing .08m sole offset.
            Ray ray = new Ray(feet + Vector3.up * .20f, Vector3.down);
            if (!pier.Raycast(ray, out RaycastHit hit, .70f) || hit.normal.y < .731f)
                return false;
            height = hit.point.y;
            return true;
        }

        // The known pier's mesh bounds also enclose nearby house entrances.
        // Refine only its own candidate after architectural support resolves.
        // Re-running the ordinary pier mover here would
        // replace a sloped house's exact capsule test with its sweep AABB.
        private bool IsRivalPierArchitecturalStepClear(int index, Vector3 from, Vector3 to)
        {
            if (index != rivalPierIndex || !Finite(from) || !Finite(to)) return false;
            Vector3 delta = to - from;
            float distance = delta.magnitude;
            if (distance > .65f) return false;
            Collider pier = PinRivalPier();
            if (pier == null || !RivalPierCapsuleClear(pier, from)) return false;
            // A cast does not report an initial overlap. Check both ends as
            // well as the continuous path, retaining the full .31m radius
            // and 1.8m headroom without the deck mover's sole contact band.
            if (distance > .00001f)
            {
                int hits = Physics.CapsuleCastNonAlloc(from + Vector3.up * .31f,
                    from + Vector3.up * 1.49f, .31f, delta / distance,
                    rivalPierSweepHits, distance, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore);
                if (hits >= rivalPierSweepHits.Length) return false;
                for (int i = 0; i < hits; i++)
                    if (rivalPierSweepHits[i].collider == pier) return false;
            }
            return RivalPierCapsuleClear(pier, to);
        }

        private bool RivalPierCapsuleClear(Collider pier, Vector3 feet)
        {
            int overlaps = Physics.OverlapCapsuleNonAlloc(feet + Vector3.up * .31f,
                feet + Vector3.up * 1.49f, .31f, rivalPierOverlapHits,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            // Other candidates retain their own architectural/generic tests.
            // A full unordered native buffer cannot prove this pier absent.
            if (overlaps >= rivalPierOverlapHits.Length) return false;
            for (int i = 0; i < overlaps; i++)
                if (rivalPierOverlapHits[i] == pier) return false;
            return true;
        }

        internal bool IsRivalPierStepClear(Vector3 from, Vector3 to)
        {
            if (!HasRivalPierAlong(from, to - from)) return false;
            Collider pier = PinRivalPier();
            if (pier == null) return false;
            Vector3 delta = to - from;
            float distance = delta.magnitude;
            if (distance > .65f) return false;
            // Preserve every other indexed wall, including streamed-out
            // obstacles. Only this separately checked native pier may skip
            // its coarse whole-mesh AABB (which can include rails/posts).
            Bounds sweep = new Bounds((from + to) * .5f + Vector3.up * .9f,
                new Vector3(.62f + Mathf.Abs(delta.x), 1.8f + Mathf.Abs(delta.y),
                    .62f + Mathf.Abs(delta.z)));
            int candidates = CollectArchitecturalMovementCandidates(sweep);
            if (candidates < 0 || candidates > 24) return false;
            for (int i = 0; i < candidates; i++)
            {
                int index = architecturalMovementCandidates[i];
                if (index != rivalPierIndex && ArchitecturalBoundsBlocked(index, sweep)) return false;
            }
            // Leave only the existing .05m skin contact band below the
            // capsule's lower hemisphere; retain full .31m body width and
            // head height, including railings, posts and low overhead beams.
            Vector3 low = from + Vector3.up * .36f, high = from + Vector3.up * 1.49f;
            if (distance > .00001f)
            {
                int hits = Physics.CapsuleCastNonAlloc(low, high, .31f,
                    delta / distance, rivalPierSweepHits, distance,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                if (hits >= rivalPierSweepHits.Length) return false;
                for (int i = 0; i < hits; i++)
                    if (rivalPierSweepHits[i].collider != null &&
                        !(rivalPierSweepHits[i].collider is CharacterController) &&
                        !AarisRivalHitReceiver.IsQueryReceiver(rivalPierSweepHits[i].collider)) return false;
            }
            int overlaps = Physics.OverlapCapsuleNonAlloc(to + Vector3.up * .36f,
                to + Vector3.up * 1.49f, .31f, rivalPierOverlapHits,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (overlaps >= rivalPierOverlapHits.Length) return false;
            for (int i = 0; i < overlaps; i++)
                if (rivalPierOverlapHits[i] != null &&
                    !(rivalPierOverlapHits[i] is CharacterController) &&
                    !AarisRivalHitReceiver.IsQueryReceiver(rivalPierOverlapHits[i])) return false;
            return true;
        }
    }
}
