using System.Collections.Generic;
using UnityEngine;

namespace Aaris.MapReview
{
    // One bounded, cover-aware health event on the irreversible wreck transition.
    // This is deliberately combatant-only: nearby cars and walls cannot create
    // recursive wreck cascades or change this explosion's already-sampled cover.
    internal static class AarisVehicleBlastDamage
    {
        private const float Radius = 6f;
        private const float MaximumDamage = 90f;
        private static Scratch shared;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => shared = null;

        internal static void Prewarm()
        {
            if (shared == null) shared = new Scratch();
        }

        internal static void Apply(AarisVehicleMotor source, GameObject attacker,
            AarisVehicleSession seated, Vector3 blast, AarisNearbyColliders cover)
        {
            Prewarm();
            // A damage listener could trigger another car's wreck. Never
            // mutate the first explosion's candidate snapshot in that callback.
            Scratch scratch = shared.busy ? new Scratch() : shared;
            scratch.Run(source, attacker, seated, blast, cover);
        }

        private sealed class Scratch
        {
            internal bool busy;
            private readonly Collider[] overlaps = new Collider[96];
            private readonly RaycastHit[] rays = new RaycastHit[48];
            private readonly Dictionary<AarisOfflineHealth, float> targets =
                new Dictionary<AarisOfflineHealth, float>(128);

            internal void Run(AarisVehicleMotor source, GameObject attacker,
                AarisVehicleSession seated, Vector3 blast, AarisNearbyColliders cover)
            {
                busy = true;
                try
                {
                    int count = Physics.OverlapSphereNonAlloc(blast, Radius, overlaps,
                        Physics.AllLayers, QueryTriggerInteraction.Ignore);
                    Collider[] candidates = overlaps;
                    if (count >= overlaps.Length)
                    {
                        candidates = Physics.OverlapSphere(blast, Radius, Physics.AllLayers,
                            QueryTriggerInteraction.Ignore);
                        count = candidates.Length;
                    }
                    for (int i = 0; i < count; i++)
                    {
                        Collider collider = candidates[i];
                        if (collider == null || collider.transform.IsChildOf(source.transform) ||
                            AarisRivalHitReceiver.IsActiveSourceCollider(collider)) continue;
                        Collider exposure = collider;
                        if (AarisRivalHitReceiver.TryGetCanonicalSource(collider, out CharacterController canonical))
                            exposure = canonical;
                        var health = exposure.GetComponentInParent<AarisOfflineHealth>();
                        if (health == null || !health.isActiveAndEnabled || health.IsDead) continue;
                        Vector3 near = exposure.ClosestPoint(blast);
                        float amount = MaximumDamage * (1f - (near - blast).sqrMagnitude / (Radius * Radius));
                        if (amount <= .05f ||
                            (targets.TryGetValue(health, out float previous) && previous >= amount)) continue;
                        if (AarisOfflineFragGrenade.IsBlastExposed(blast, near, health.transform,
                            source.transform, cover, rays))
                            targets[health] = amount;
                    }

                    // Entering a car disables the character capsule. Include
                    // the occupant explicitly, once, independent of overlap.
                    if (seated != null)
                    {
                        var health = seated.GetComponent<AarisOfflineHealth>();
                        if (health != null && health.isActiveAndEnabled && !health.IsDead)
                            targets[health] = MaximumDamage;
                    }
                    foreach (var entry in targets)
                        if (entry.Key != null)
                            entry.Key.ApplyExplosionDamage(entry.Value, attacker, blast);
                }
                finally
                {
                    targets.Clear();
                    System.Array.Clear(overlaps, 0, overlaps.Length);
                    System.Array.Clear(rays, 0, rays.Length);
                    busy = false;
                }
            }
        }
    }
}
