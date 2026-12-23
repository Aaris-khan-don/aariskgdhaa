using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview
{
    public enum AarisCombatSurface : byte
    {
        Concrete, Dirt, Grass, Metal, Flesh, Wood, Water
    }

    /// <summary>
    /// One bounded surface cache shared by impact VFX and footstep audio.
    /// Authored labels/materials are read only during loading. A newly streamed
    /// collider uses component semantics until the next scene's preload; a
    /// bullet never asks Unity to marshal an Object.name string or grows a map.
    /// </summary>
    internal static class AarisCombatSurfaceResolver
    {
        private const int Capacity = 8192;
        private const int MaximumProbe = 12;
        private static readonly Collider[] colliders = new Collider[Capacity];
        private static readonly int[] identities = new int[Capacity];
        private static readonly AarisCombatSurface[] surfaces = new AarisCombatSurface[Capacity];
        private static int warmedScene = int.MinValue;

        // Sibling colliders share the same ancestry, but can have different
        // materials, names and fallback surfaces. Keep only the inherited facts.
        private struct ParentSurface
        {
            internal Transform parent;
            internal AarisCombatSurface? actor, label;
        }

        private const int ParentIndexBits = 7;
        private static readonly ParentSurface[] parents = new ParentSurface[1 << ParentIndexBits];

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            Array.Clear(colliders, 0, colliders.Length);
            Array.Clear(identities, 0, identities.Length);
            warmedScene = int.MinValue;
        }

        internal static void Prewarm(bool refresh = false)
        {
            int scene = SceneManager.GetActiveScene().handle;
            if (!refresh && scene == warmedScene) return;
            Array.Clear(colliders, 0, colliders.Length);
            Array.Clear(identities, 0, identities.Length);
            warmedScene = scene;
            Collider[] existing = UnityEngine.Object.FindObjectsByType<Collider>(
                FindObjectsInactive.Include, FindObjectsSortMode.None);
            try
            {
                for (int i = 0; i < existing.Length; i++)
                {
                    Collider collider = existing[i];
                    if (collider == null) continue;
                    Store(collider, ClassifyDuringLoading(collider));
                }
            }
            finally
            {
                // An explicit refresh in the same scene can follow a rename,
                // a reparent or a newly installed health component.
                Array.Clear(parents, 0, parents.Length);
            }
        }

        internal static AarisCombatSurface Resolve(Collider collider)
        {
            if (collider == null) return AarisCombatSurface.Concrete;
            int identity = collider.GetInstanceID();
            int start = (int)(unchecked((uint)identity * 2654435761u) & (Capacity - 1));
            for (int probe = 0; probe < MaximumProbe; probe++)
            {
                int slot = (start + probe) & (Capacity - 1);
                if (identities[slot] == identity && colliders[slot] == collider)
                    return surfaces[slot];
                if (identities[slot] == 0) break;
            }
            // Streaming may introduce new shapes after preloading. This path
            // uses typed references, not string/material reads or allocations.
            AarisCombatSurface value = ClassifyComponents(collider);
            Store(collider, value);
            return value;
        }

        private static void Store(Collider collider, AarisCombatSurface value)
        {
            int identity = collider.GetInstanceID();
            int start = (int)(unchecked((uint)identity * 2654435761u) & (Capacity - 1));
            for (int probe = 0; probe < MaximumProbe; probe++)
            {
                int slot = (start + probe) & (Capacity - 1);
                if (identities[slot] == identity || colliders[slot] == null)
                {
                    identities[slot] = identity;
                    colliders[slot] = collider;
                    surfaces[slot] = value;
                    return;
                }
            }
            // Fixed capacity: an uncached surface still resolves correctly by
            // component type; cache pressure never allocates or evicts live data.
        }

        private static AarisCombatSurface? ActorAt(Transform node)
        {
            if (node.TryGetComponent<AarisOfflineHealth>(out _)) return AarisCombatSurface.Flesh;
            if (node.TryGetComponent<AarisVehicleMotor>(out _)) return AarisCombatSurface.Metal;
            return null;
        }

        private static AarisCombatSurface Fallback(Collider collider) =>
            collider is TerrainCollider ? AarisCombatSurface.Grass : AarisCombatSurface.Concrete;

        private static AarisCombatSurface ClassifyComponents(Collider collider)
        {
            for (Transform node = collider.transform; node != null; node = node.parent)
            {
                var actor = ActorAt(node);
                if (actor.HasValue) return actor.Value;
            }
            return Fallback(collider);
        }

        private static ParentSurface ReadParent(Transform parent)
        {
            if (parent == null) return default;
            // A collision only costs another walk. Never trust a hash alone.
            uint hash = unchecked((uint)parent.GetInstanceID() * 2654435761u);
            int slot = (int)(hash >> (32 - ParentIndexBits));
            if (ReferenceEquals(parents[slot].parent, parent)) return parents[slot];

            var result = new ParentSurface { parent = parent };
            for (Transform node = parent; node != null; node = node.parent)
            {
                result.actor = ActorAt(node);
                if (result.actor.HasValue) break;
                // A more distant actor still outranks the nearest label.
                if (!result.label.HasValue && TryLabel(node.name, out var label))
                    result.label = label;
            }
            parents[slot] = result;
            return result;
        }

        private static AarisCombatSurface ClassifyDuringLoading(Collider collider)
        {
            Transform node = collider.transform;
            var actor = ActorAt(node);
            if (actor.HasValue) return actor.Value;
            var inherited = ReadParent(node.parent);
            if (inherited.actor.HasValue) return inherited.actor.Value;
            var material = collider.sharedMaterial;
            if (material != null && TryLabel(material.name, out AarisCombatSurface authored))
                return authored;
            if (TryLabel(node.name, out authored)) return authored;
            return inherited.label ?? Fallback(collider);
        }

        private static bool Has(string value, string part) =>
            value.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool TryLabel(string value, out AarisCombatSurface surface)
        {
            surface = AarisCombatSurface.Concrete;
            if (string.IsNullOrEmpty(value)) return false;
            if (Has(value, "water") || Has(value, "river") || Has(value, "stream"))
                surface = AarisCombatSurface.Water;
            else if (Has(value, "metal") || Has(value, "steel") || Has(value, "iron"))
                surface = AarisCombatSurface.Metal;
            else if (Has(value, "wood") || Has(value, "timber") || Has(value, "plank"))
                surface = AarisCombatSurface.Wood;
            else if (Has(value, "grass") || Has(value, "foliage") || Has(value, "moss"))
                surface = AarisCombatSurface.Grass;
            else if (Has(value, "dirt") || Has(value, "soil") || Has(value, "sand") || Has(value, "mud"))
                surface = AarisCombatSurface.Dirt;
            else if (!(Has(value, "concrete") || Has(value, "road") || Has(value, "asphalt") ||
                Has(value, "stone") || Has(value, "rock") || Has(value, "floor") ||
                Has(value, "foundation") || Has(value, "apron") || Has(value, "dock") ||
                Has(value, "runway") || Has(value, "bridge"))) return false;
            return true;
        }
    }
}
