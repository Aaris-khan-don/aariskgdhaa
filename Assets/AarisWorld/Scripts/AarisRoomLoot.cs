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
        internal readonly uint weaponSeed;
        internal Vector3 ammo, medical, armor;

        private AarisRoomLoot(MeshCollider collider, int count, uint seed)
        {
            floor = collider;
            weaponSeed = seed ^ 0xBA5EBA11u;
            rooms = new Room[count];
        }

        // Expansion receipts can be delivered in any order during gameplay.
        internal static uint HouseSeed(string origin, uint seed)
        {
            for (int i = 0; i < origin.Length; i++)
                seed = unchecked((seed ^ origin[i]) * 16777619u);
            return seed;
        }

        internal static AarisRoomLoot Create(AarisArchitecturalTraversal traversal, string origin, uint seed,
            AarisCompoundLootPlan.RoomHistory previous)
        {
            if (!traversal || !traversal.TryGetComponent(out AarisArchitecturalCover cover) ||
                !traversal.TryGetComponent(out MeshCollider collider) || collider.isTrigger ||
                !traversal.TryGetGroundEntryLootPoints(out Vector3 entry, out _, out _) ||
                !cover.TryGetRoomFloor(out Vector3 center, out float width, out float depth, out float partition) ||
                Mathf.Abs(entry.y - center.y) > .12f) return null;

            // Give each house an independent stream. Even when expansion houses
            // finish in a different order, their positions stay reproducible.
            seed = HouseSeed(origin, seed);

            float rise = traversal.UpperRoomRise(out bool insideStairs);
            int perFloor = partition > 0f ? 2 : 1;
            var plan = new AarisRoomLoot(collider, perFloor * (rise > 0f ? 2 : 1), seed);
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

                Vector3 basePoint = center + Vector3.up * (i >= perFloor ? rise : 0f);
                // Rotate the layout inside the cleared rectangle, never the
                // stair exclusion. A narrow room still has the full X strip.
                bool alongDepth = maxZ - minZ >= 3.4f && AarisWeaponRandom.Next01(ref seed) < .5f;
                if (alongDepth)
                {
                    (minX, minZ) = (minZ, minX);
                    (maxX, maxZ) = (maxZ, maxX);
                }
                Vector3 along = alongDepth ? forward : right;
                Vector3 across = alongDepth ? right : forward;
                float z = Mathf.Lerp(minZ, maxZ, AarisWeaponRandom.Next01(ref seed));
                float z2 = Mathf.Lerp(minZ, maxZ, AarisWeaponRandom.Next01(ref seed));
                float x = Mathf.Lerp(minX, maxX, AarisWeaponRandom.Next01(ref seed));
                float other = Mathf.Lerp(minX, maxX, AarisWeaponRandom.Next01(ref seed));
                // The entry pack needs space for ammo and medicine between
                // the items. A diagonal is fine in a room with just two items.
                float gap = i == 0 ? 3.4f : 2.5f;
                float dz = i == 0 ? 0f : z - z2;
                if ((x - other) * (x - other) + dz * dz < gap * gap)
                {
                    bool left = x < other;
                    float split = Mathf.Lerp(minX, maxX - gap, AarisWeaponRandom.Next01(ref seed));
                    x = Mathf.Lerp(minX, split, AarisWeaponRandom.Next01(ref seed));
                    other = Mathf.Lerp(split + gap, maxX, AarisWeaponRandom.Next01(ref seed));
                    if (!left) (x, other) = (other, x);
                }
                Vector3 gun = basePoint + along * x + across * z;
                Vector3 gloo = basePoint + along * other + across * z2;
                // Both pairs are at least 2.5 m apart. If one item rolled
                // within 1.2 m of its old spot, swapping puts BOTH farther
                // than 1.2 m from theirs. No retries or extra random draws.
                if (previous != null && previous.RepeatsSpot(origin, i, gun, gloo))
                {
                    (gun, gloo) = (gloo, gun);
                    (x, other) = (other, x);
                    z = z2;
                }
                plan.rooms[i] = new Room { gun = gun, gloo = gloo };
                if (i == 0)
                {
                    Vector3 inward = along * (x < other ? 1.12f : -1.12f);
                    plan.ammo = gun + inward;
                    plan.medical = gloo - inward;
                    plan.armor = gun + across * (z < (minZ + maxZ) * .5f ? 1.1f : -1.1f);
                }
            }
            return plan;
        }
    }
}
