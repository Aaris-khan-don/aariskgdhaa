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
        internal readonly Collider floor;
        internal readonly uint weaponSeed;
        internal Vector3 ammo, medical, armor, extra, roofGun, roofStock;
        internal int extraIndex = -1, roofIndex = -1;
        internal bool hasExtra, extraWeapon, hasRoof;
        internal AarisSupplyKind extraSupply, roofSupply;
        internal const int EntryBonusSlot = MaxRooms + 2;
        internal int AdditionalWeapons => rooms.Length - 1 + (extraWeapon ? 1 : 0) + (hasRoof ? 1 : 0);
        private Vector3 center, right, forward;
        private float halfWidth, halfDepth, partition, rise;

        // Cached from the same slab and cross wall as the placement pass.
        // No door, physics or Transform queries during a streaming scan.
        internal bool ContainsPlayer(int gunIndex, Vector3 player)
        {
            Vector3 delta = player - center;
            float z = Vector3.Dot(delta, forward);
            if (Mathf.Abs(z) > halfDepth || Mathf.Abs(Vector3.Dot(delta, right)) > halfWidth)
                return false;
            if (hasRoof && Mathf.Abs(player.y - roofGun.y) <= 1.8f)
                return roofIndex >= 0 && gunIndex == roofIndex;
            bool upstairs = rise > 0f && delta.y > rise * .5f;
            if (Mathf.Abs(delta.y - (upstairs ? rise : 0f)) > 1.8f) return false;
            int room = upstairs ? rooms.Length / 2 : 0;
            if (partition > 0f && z > partition) room++;
            return rooms[room].gunIndex == gunIndex ||
                (room == 0 && extraIndex >= 0 && extraIndex == gunIndex);
        }

        private AarisRoomLoot(Collider collider, int count, uint seed)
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
            // Use the actual local axes, including mirrored house instances.
            Vector3 right = traversal.transform.TransformVector(Vector3.right).normalized;
            Vector3 forward = traversal.transform.TransformVector(Vector3.forward).normalized;
            var plan = new AarisRoomLoot(collider, perFloor * (rise > 0f ? 2 : 1), seed)
            {
                center = center, right = right, forward = forward,
                halfWidth = width * .5f, halfDepth = depth * .5f, partition = partition, rise = rise
            };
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
                plan.PlacePair(i, basePoint, minX, maxX, minZ, maxZ, origin, ref seed, previous);
                if (i == 0) plan.PlanExtra(minX, maxX, minZ, maxZ);
            }
            if (traversal.TryRoofLanding(out Vector3 landing))
            {
                // Move away from the stair exit and parapets. The landing
                // itself remains free for the separately streamed supply.
                Vector3 target = center;
                target.y = landing.y;
                plan.hasRoof = true;
                plan.roofGun = Vector3.Lerp(landing, target,
                    Mathf.Lerp(.48f, .94f, AarisWeaponRandom.Next01(ref seed)));
                // Keep the stair medkit. Place a separate refill on the far
                // side of the centre, clear of both the gun and the landing.
                // The gun's collider, height and headroom checks apply to both.
                Vector3 away = (target - landing).normalized;
                Vector3 across = Vector3.Cross(Vector3.up, away);
                plan.roofStock = target + away * 1.45f + across *
                    Mathf.Lerp(-.85f, .85f, AarisWeaponRandom.Next01(ref seed));
                float roll = AarisWeaponRandom.Next01(ref seed);
                plan.roofSupply = roll < .45f ? AarisSupplyKind.GlooCanister :
                    roll < .85f ? AarisSupplyKind.Ammo : AarisSupplyKind.FragPickup;
            }
            return plan;
        }

        // Sample the same cleared entry footprint, including its stair
        // exclusions. Keep the original rolls independent of the extra slot.
        private void PlanExtra(float left, float rightEdge, float front, float back)
        {
            uint seed = weaponSeed ^ 0xD35961CFu;
            float best = 1f;
            for (int i = 0; i < 8; i++)
            {
                float u = AarisWeaponRandom.Next01(ref seed) * .15f;
                float v = AarisWeaponRandom.Next01(ref seed) * .15f;
                float x = Mathf.Lerp(left, rightEdge, (i & 1) == 0 ? u : 1f - u);
                float z = Mathf.Lerp(front, back, (i & 2) == 0 ? v : 1f - v);
                Vector3 p = center + right * x + forward * z;
                float space = Mathf.Min((p - rooms[0].gun).sqrMagnitude, (p - rooms[0].gloo).sqrMagnitude);
                space = Mathf.Min(space, Mathf.Min((p - ammo).sqrMagnitude, (p - medical).sqrMagnitude));
                space = Mathf.Min(space, (p - armor).sqrMagnitude);
                if (space < best) continue;
                best = space;
                extra = p;
                hasExtra = true;
            }
            if (!hasExtra) return;
            float roll = AarisWeaponRandom.Next01(ref seed);
            extraWeapon = rooms.Length == 1 || roll < .4f;
            extraSupply = roll < .62f ? AarisSupplyKind.Ammo :
                roll < .84f ? AarisSupplyKind.Medkit : AarisSupplyKind.FragPickup;
        }

        // These five landmarks have no reliable walk-in route to the old
        // anchor. Use their surveyed flat approaches. The support must be
        // the selected terrain and the point must be open to the sky.
        internal static AarisRoomLoot CreateLandmark(MeshCollider shell, Terrain terrain, string origin,
            uint seed, AarisCompoundLootPlan.RoomHistory previous)
        {
            if (!shell || shell.isTrigger || !shell.sharedMesh || !terrain ||
                !terrain.TryGetComponent(out TerrainCollider ground) || !ground.enabled) return null;
            var frame = shell.transform;
            if (frame.lossyScale != Vector3.one || frame.up != Vector3.up) return null;
            bool gate = origin == "OldVillage_HanokVillage_01";
            bool tower = origin == "SoutheastLighthouse_lighthouse_01";
            bool dock = shell.sharedMesh.name == "warehouse_loading_dock" &&
                origin.IndexOf("_warehouse_loading_dock_", System.StringComparison.Ordinal) >= 0;
            if (!dock && !gate && !tower) return null;
            float width = gate ? 4f : dock ? 6.5f : 4.5f;
            float offset = gate ? -19f : dock ? -13.5f : -9.25f;
            Vector3 middle = frame.TransformPoint(new Vector3(0f, 0f, offset));
            middle.y = terrain.transform.position.y + terrain.SampleHeight(middle);
            seed = HouseSeed(origin, seed);
            var plan = new AarisRoomLoot(ground, 1, seed)
            {
                center = middle, right = frame.right, forward = frame.forward,
                halfWidth = width + 1f, halfDepth = 2.5f
            };
            plan.PlacePair(0, middle, -width, width, -1.5f, 1.5f, origin, ref seed, previous);
            return plan;
        }

        // Each roll fits the walkable rectangle without a physics retry.
        // On a rematch try up to eight pairs to avoid reusing either old
        // position, including simply placing the gun where the Gloo was.
        private void PlacePair(int i, Vector3 basePoint, float left, float rightEdge,
            float front, float back, string origin, ref uint seed, AarisCompoundLootPlan.RoomHistory previous)
        {
            Vector3 oldGun = default, oldGloo = default;
            bool rematch = previous != null && previous.TryGetSpots(origin, i, out oldGun, out oldGloo);
            const float clearanceSq = 1.2f * 1.2f;
            float best = -1f;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                bool depth = back - front >= 3.4f && AarisWeaponRandom.Next01(ref seed) < .5f;
                Vector3 along = depth ? forward : right;
                Vector3 across = depth ? right : forward;
                float minX = depth ? front : left, maxX = depth ? back : rightEdge;
                float minZ = depth ? left : front, maxZ = depth ? rightEdge : back;
                float z = Mathf.Lerp(minZ, maxZ, AarisWeaponRandom.Next01(ref seed));
                float z2 = Mathf.Lerp(minZ, maxZ, AarisWeaponRandom.Next01(ref seed));
                float x = Mathf.Lerp(minX, maxX, AarisWeaponRandom.Next01(ref seed));
                float other = Mathf.Lerp(minX, maxX, AarisWeaponRandom.Next01(ref seed));
                // Keep space for ammunition and medicine between entry
                // items. A diagonal also works in rooms with just two items.
                float gap = i == 0 ? 3.4f : 2.5f;
                float dz = i == 0 ? 0f : z - z2;
                if ((x - other) * (x - other) + dz * dz < gap * gap)
                {
                    bool reverse = x > other;
                    float split = Mathf.Lerp(minX, maxX - gap, AarisWeaponRandom.Next01(ref seed));
                    x = Mathf.Lerp(minX, split, AarisWeaponRandom.Next01(ref seed));
                    other = Mathf.Lerp(split + gap, maxX, AarisWeaponRandom.Next01(ref seed));
                    if (reverse) (x, other) = (other, x);
                }
                Vector3 gun = basePoint + along * x + across * z;
                Vector3 gloo = basePoint + along * other + across * z2;
                if (rematch)
                {
                    float same = Mathf.Min((gun - oldGun).sqrMagnitude, (gloo - oldGloo).sqrMagnitude);
                    float cross = Mathf.Min((gun - oldGloo).sqrMagnitude, (gloo - oldGun).sqrMagnitude);
                    float score = Mathf.Min(same, cross);
                    if (score <= best) continue;
                    best = score;
                    // In a tight room the two pairs may share a corner.
                    // With a 2.5 m gap a swap still guarantees both items
                    // move at least 1.2 m from their own previous positions.
                    if (same < clearanceSq)
                    {
                        (gun, gloo) = (gloo, gun);
                        (x, other) = (other, x);
                        (z, z2) = (z2, z);
                    }
                }
                rooms[i] = new Room { gun = gun, gloo = gloo };
                if (i == 0)
                {
                    Vector3 inward = along * (x < other ? 1.12f : -1.12f);
                    // Stagger the two support items within the same strip.
                    // The along-axis spacing remains at least 1.12 metres.
                    ammo = gun + inward + across * ((z2 - z) * .18f);
                    medical = gloo - inward + across * ((z - z2) * .18f);
                    armor = gun + across * (z < (minZ + maxZ) * .5f ? 1.1f : -1.1f);
                }
                if (!rematch || best >= clearanceSq) break;
            }
        }
    }
}
