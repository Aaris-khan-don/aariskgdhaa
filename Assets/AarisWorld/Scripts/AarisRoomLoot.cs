using UnityEngine;

namespace Aaris.MapReview
{
    // The house baker emits the continuous ground slab first. A partial cross
    // wall marks a second room. Only a route into an upper storey adds rooms
    // upstairs (the separate roof_stairs route still belongs to roof loot).
    internal sealed class AarisRoomLoot
    {
        internal const int MaxRooms = 4;
        internal struct Room
        {
            internal int gunIndex;
            internal Vector3 gun, gloo;
        }

        internal readonly Room[] rooms;
        internal readonly MeshCollider floor;
        internal Vector3 ammo, medical, armor;

        private AarisRoomLoot(MeshCollider collider, int count)
        {
            floor = collider;
            rooms = new Room[count];
        }

        internal static AarisRoomLoot Create(AarisArchitecturalTraversal traversal, string origin, uint seed)
        {
            if (!traversal || !traversal.TryGetComponent(out AarisArchitecturalCover cover) ||
                !traversal.TryGetComponent(out MeshCollider collider) || collider.isTrigger ||
                !traversal.TryGetGroundEntryLootPoints(out Vector3 entry, out _, out _) ||
                !cover.TryGetRoomFloor(out Vector3 center, out float width, out float depth, out float partition) ||
                Mathf.Abs(entry.y - center.y) > .12f) return null;

            // Give each house an independent stream. Even when expansion houses
            // finish in a different order, their positions stay reproducible.
            for (int i = 0; i < origin.Length; i++)
                seed = unchecked((seed ^ origin[i]) * 16777619u);

            float rise = traversal.UpperRoomRise(out bool insideStairs);
            int perFloor = partition > 0f ? 2 : 1;
            var plan = new AarisRoomLoot(collider, perFloor * (rise > 0f ? 2 : 1));
            Vector3 right = traversal.transform.right, forward = traversal.transform.forward;
            for (int i = 0; i < plan.rooms.Length; i++)
            {
                bool back = i % perFloor != 0;
                float minX = -width * .5f + 1.05f, maxX = -minX;
                float minZ = back ? partition + 1f : -depth * .5f + 1.1f;
                float maxZ = !back && perFloor == 2 ? partition - 1f : depth * .5f - 1.1f;
                // Reserve the complete L/U well, including the approach on the
                // lower floor. Rear rooms have a usable strip left of the well.
                if (insideStairs)
                {
                    if (back) maxX = Mathf.Min(maxX, width * .5f - 5.7f);
                    else maxZ = Mathf.Min(maxZ, depth * .5f - 5.7f);
                }
                if (maxX - minX < 3.4f || maxZ - minZ < 1.2f) return null;

                // Two separated pairs. Randomise the long and short axes
                // independently so a doorway never dictates the first weapon.
                Vector3 basePoint = center + Vector3.up * (i >= perFloor ? rise : 0f);
                bool reverse = AarisWeaponRandom.Next01(ref seed) < .5f;
                float side = reverse ? -1f : 1f;
                float span = Mathf.Min(1.6f, (maxX - minX - 3.4f) * .5f);
                float x = (reverse ? maxX : minX) + side * span * AarisWeaponRandom.Next01(ref seed);
                float other = (reverse ? minX : maxX) - side * span * AarisWeaponRandom.Next01(ref seed);
                float z = Mathf.Lerp(minZ, maxZ, AarisWeaponRandom.Next01(ref seed));
                float z2 = Mathf.Lerp(minZ, maxZ, AarisWeaponRandom.Next01(ref seed));
                Vector3 gun = basePoint + right * x + forward * z;
                Vector3 gloo = basePoint + right * other + forward * z2;
                plan.rooms[i] = new Room { gun = gun, gloo = gloo };
                if (i == 0)
                {
                    plan.ammo = gun + right * (side * 1.12f);
                    plan.medical = gloo - right * (side * 1.12f);
                    plan.armor = gun + forward * (z < (minZ + maxZ) * .5f ? 1.1f : -1.1f);
                }
            }
            return plan;
        }
    }
}
