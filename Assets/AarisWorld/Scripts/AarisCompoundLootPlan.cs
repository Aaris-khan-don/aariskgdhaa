using System;
using System.Collections.Generic;
using UnityEngine;

namespace Aaris.MapReview
{
    /// <summary>One logical loadout per ready home; existing nearby pools own all visuals.</summary>
    public sealed class AarisCompoundLootPlan
    {
        public const int MaximumRuntimeHomes = 18;
        private static readonly string[] BasicPrimaryIds = { "SMG", "AssaultRifle", "Shotgun" };
        private static readonly string[] PremiumPrimaryIds = { "BattleRifle", "DMR", "Sniper" };

        public struct Home
        {
            public string Origin;
            public Vector3 Center;
            public int FirstIndex, SecondIndex, ThirdIndex;
            internal int NearbyHomeCount;
            public bool IsPremium;
            public bool IsRuntime;
        }

        private readonly Home[] homes;
        // Only values survive an offline restart. Never retain a scene object,
        // pickup state or inventory reference between maps.
        internal sealed class RoomHistory
        {
            private struct LastRoll
            {
                internal string id;
                internal Vector3 gun, gloo;
                internal bool placed;
            }
            private readonly Dictionary<(string, int), LastRoll> rolls =
                new Dictionary<(string, int), LastRoll>(256);

            internal string Previous(string origin, int room) =>
                rolls.TryGetValue((origin, room), out var roll) ? roll.id : null;

            internal void Remember(string origin, int room, AarisWeaponSpec choice)
            {
                if (choice == null) return;
                rolls.TryGetValue((origin, room), out var roll);
                roll.id = choice.id;
                rolls[(origin, room)] = roll;
            }

            internal void RememberSpots(string origin, int room, Vector3 gun, Vector3 gloo)
            {
                rolls.TryGetValue((origin, room), out var roll);
                roll.gun = gun;
                roll.gloo = gloo;
                roll.placed = true;
                rolls[(origin, room)] = roll;
            }

            internal bool RepeatsSpot(string origin, int room, Vector3 gun, Vector3 gloo)
            {
                if (!rolls.TryGetValue((origin, room), out var roll) || !roll.placed) return false;
                const float clearance = 1.2f;
                return (gun - roll.gun).sqrMagnitude < clearance * clearance ||
                    (gloo - roll.gloo).sqrMagnitude < clearance * clearance;
            }
        }
        private int homeCount;
        public int HomeCount => homeCount;
        public int AuthoredHomeCount { get; }
        public int RuntimeHomeCount => homeCount - AuthoredHomeCount;
        public int PremiumHomeCount { get; private set; }
        public Home GetHome(int index) => homes[index];

        internal AarisCompoundLootPlan(AarisLootCandidate[] candidates)
        {
            var indices = new Dictionary<string, int>(StringComparer.Ordinal);
            var planned = new List<Home>(96);
            for (int i = 0; i < candidates.Length; i++)
            {
                AarisLootCandidate c = candidates[i];
                if (c == null || c.kind != "indoor" || string.IsNullOrEmpty(c.origin) ||
                    float.IsNaN(c.x) || float.IsNaN(c.z) ||
                    Mathf.Abs(c.x) > 955f || Mathf.Abs(c.z) > 955f) continue;
                if (!indices.TryGetValue(c.origin, out int homeIndex))
                {
                    homeIndex = planned.Count;
                    indices.Add(c.origin, homeIndex);
                    planned.Add(new Home { Origin = c.origin,
                        Center = new Vector3(c.x, c.y, c.z),
                        FirstIndex = i, SecondIndex = -1, ThirdIndex = -1 });
                }
                else
                {
                    Home home = planned[homeIndex];
                    if (home.SecondIndex < 0) home.SecondIndex = i;
                    else if (home.ThirdIndex < 0) home.ThirdIndex = i;
                    planned[homeIndex] = home;
                }
            }
            AuthoredHomeCount = homeCount = planned.Count;
            homes = new Home[homeCount + MaximumRuntimeHomes];
            planned.CopyTo(homes);
            // This bounded authored-home pass runs once at initialization, never in a loot poll.
            // A dense neighborhood alone must not make every cabin premium.
            // Larger compound anchors earn extra reward; all homes retain the
            // fighting-primary, ammunition and medical guarantees below.
            for (int i = 0; i < homeCount; i++)
            {
                int neighbors = 0;
                for (int j = 0; j < homeCount; j++)
                {
                    Vector3 delta = homes[i].Center - homes[j].Center;
                    if (delta.x * delta.x + delta.z * delta.z <= 180f * 180f) neighbors++;
                }
                Home home = homes[i];
                home.NearbyHomeCount = neighbors;
                home.IsPremium = IsPremiumHome(home.Origin, neighbors);
                homes[i] = home;
                if (home.IsPremium) PremiumHomeCount++;
            }
        }

        // Authored origin keys include an exact model token between underscores.
        // Warehouses remain useful isolated landmarks; large residential anchors
        // need a compound of four homes (including themselves) within 180 metres.
        internal static bool IsPremiumHome(string origin, int nearbyHomes)
        {
            if (string.IsNullOrEmpty(origin) || nearbyHomes < 1) return false;
            return origin.IndexOf("_warehouse_loading_dock_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                (nearbyHomes >= 4 &&
                 (origin.IndexOf("_detached_two_storey_house_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                  origin.IndexOf("_row_three_townhouses_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                  origin.IndexOf("_HanokVillage_", StringComparison.OrdinalIgnoreCase) >= 0));
        }

        internal void ApplyWeapons(AarisWeaponSpec[] choices, ref uint seed, RoomHistory history = null)
        {
            AarisWeaponSpec[] basic = ResolvePrimaries(BasicPrimaryIds);
            AarisWeaponSpec[] premium = ResolvePrimaries(PremiumPrimaryIds);
            var nearby = new int[3];
            for (int i = 0; i < homeCount; i++)
            {
                Home home = homes[i];
                AarisWeaponSpec[] tier = home.IsPremium ? premium : basic;
                int preferred = PreferredPrimary(home.IsPremium, ref seed);
                Array.Clear(nearby, 0, nearby.Length);
                for (int j = 0; j < i; j++)
                {
                    Home neighbor = homes[j];
                    if (neighbor.IsPremium != home.IsPremium) continue;
                    Vector3 delta = neighbor.Center - home.Center;
                    if (delta.x * delta.x + delta.z * delta.z > 90f * 90f) continue;
                    AarisWeaponSpec assigned = choices[neighbor.FirstIndex];
                    for (int role = 0; role < tier.Length; role++)
                        if (assigned != null && assigned == tier[role])
                        { nearby[role]++; break; }
                }
                // Balance neighbours among the remaining choices. A missing
                // model must never cost a room its only usable primary.
                string last = history?.Previous(home.Origin, 0);
                int selected = -1;
                for (int step = 0; step < tier.Length; step++)
                {
                    int role = (preferred + step) % tier.Length;
                    if (tier[role] != null && tier[role].id != last &&
                        (selected < 0 || nearby[role] < nearby[selected]))
                        selected = role;
                }
                AarisWeaponSpec primary = selected >= 0 ? tier[selected] :
                    AarisWeaponCatalog.Get(last) ?? basic[0] ?? basic[1] ?? basic[2];
                if (primary != null) choices[home.FirstIndex] = primary;
                history?.Remember(home.Origin, 0, primary);
                // The other two authored slots now have distinct useful roles.
                // Medical HUD streams these same positions, so a cabin cannot
                // roll three pistols while containing no healing or spare ammo.
                if (home.SecondIndex >= 0) choices[home.SecondIndex] = null;
                if (home.ThirdIndex >= 0) choices[home.ThirdIndex] = null;
            }
        }

        internal static AarisWeaponSpec SelectPrimary(Home home, ref uint seed, string last = null)
        {
            int role = PreferredPrimary(home.IsPremium, ref seed);
            string[] tier = home.IsPremium ? PremiumPrimaryIds : BasicPrimaryIds;
            for (int i = 0; i < tier.Length; i++)
            {
                var spec = AarisWeaponCatalog.Get(tier[(role + i) % tier.Length]);
                if (spec != null && spec.id != last) return spec;
            }
            return AarisWeaponCatalog.Get(last) ?? AarisWeaponCatalog.Get(BasicPrimaryIds[0]);
        }

        // Try all six fighting primaries without replacement. A large home
        // can now have a distinct fourth weapon. Keep long-range guns rare
        // in the smaller homes and never spend a room on a pistol.
        internal static AarisWeaponSpec SelectRoomPrimary(AarisWeaponSpec first,
            AarisWeaponSpec second, AarisWeaponSpec previous, ref uint seed, string last = null)
        {
            bool bonus = AarisWeaponRandom.Next01(ref seed) < .125f;
            int direction = AarisWeaponRandom.Next01(ref seed) < .5f ? 1 : 2;
            AarisWeaponSpec repeat = null, fallback = null;
            for (int pass = 0; pass < 2; pass++)
            {
                bool premium = pass == 0 ? bonus : !bonus;
                var tier = premium ? PremiumPrimaryIds : BasicPrimaryIds;
                int start = PreferredPrimary(premium, ref seed);
                for (int i = 0; i < tier.Length; i++)
                {
                    var spec = AarisWeaponCatalog.Get(tier[(start + i * direction) % tier.Length]);
                    if (spec == null || spec == previous) continue;
                    if (spec == first || spec == second) { fallback = fallback ?? spec; continue; }
                    if (spec.id != last) return spec;
                    repeat = spec;
                }
            }
            return repeat ?? fallback ?? previous;
        }

        private static AarisWeaponSpec[] ResolvePrimaries(string[] ids)
        {
            var specs = new AarisWeaponSpec[ids.Length];
            for (int i = 0; i < ids.Length; i++) specs[i] = AarisWeaponCatalog.Get(ids[i]);
            return specs;
        }

        private static int PreferredPrimary(bool premium, ref uint seed)
        {
            float roll = AarisWeaponRandom.Next01(ref seed);
            if (roll < (premium ? .40f : .55f)) return 0;
            return roll < (premium ? .75f : .85f) ? 1 : 2;
        }

        public bool TryFindHome(string origin, out int index)
        {
            for (int i = 0; i < homeCount; i++)
                if (string.Equals(homes[i].Origin, origin, StringComparison.Ordinal))
                { index = i; return true; }
            index = -1;
            return false;
        }

        internal bool TryAppendRuntimeHome(AarisCompoundLootReceipt receipt,
            int firstIndex, int secondIndex, int thirdIndex, out int index)
        {
            index = -1;
            if (homeCount >= homes.Length || string.IsNullOrEmpty(receipt.Origin) ||
                firstIndex < 0 || secondIndex <= firstIndex || thirdIndex <= secondIndex ||
                TryFindHome(receipt.Origin, out _) ||
                !AarisCompoundLootReceipts.ValidPoints(receipt.Primary, receipt.Ammo, receipt.Medical))
                return false;
            index = homeCount++;
            homes[index] = new Home { Origin = receipt.Origin, Center = receipt.Primary,
                FirstIndex = firstIndex, SecondIndex = secondIndex, ThirdIndex = thirdIndex,
                IsRuntime = true, IsPremium = false };
            return true;
        }
    }

    /// <summary>A successful placed home's final world floor points, before nearby physics validation.</summary>
    public struct AarisCompoundLootReceipt
    {
        public readonly string Origin;
        public readonly Vector3 Primary, Ammo, Medical;
        public readonly int Generation;

        internal AarisCompoundLootReceipt(string origin, Vector3 primary, Vector3 ammo,
            Vector3 medical, int generation)
        { Origin = origin; Primary = primary; Ammo = ammo; Medical = medical; Generation = generation; }
    }

    // A settlement instance owns these eighteen receipts. They never cross a
    // scene reload or become a static cache, and acknowledging a duplicate can
    // never recreate a consumed weapon or medical pickup.
    internal sealed class AarisCompoundLootReceipts
    {
        private readonly AarisCompoundLootReceipt[] receipts =
            new AarisCompoundLootReceipt[AarisCompoundLootPlan.MaximumRuntimeHomes];
        private readonly bool[] applied = new bool[AarisCompoundLootPlan.MaximumRuntimeHomes];
        private bool closed;
        internal int Generation { get; }
        internal int Count { get; private set; }
        internal int AppliedCount { get; private set; }
        internal int PendingCount => Count - AppliedCount;

        internal AarisCompoundLootReceipts(int generation) { Generation = generation; }

        internal bool TryRecord(int generation, string origin, Vector3 primary,
            Vector3 ammo, Vector3 medical, out int index)
        {
            index = -1;
            if (closed || generation != Generation || string.IsNullOrEmpty(origin) ||
                !ValidPoints(primary, ammo, medical)) return false;
            for (int i = 0; i < Count; i++)
                if (string.Equals(receipts[i].Origin, origin, StringComparison.Ordinal))
                { index = i; return false; }
            if (Count >= receipts.Length) return false;
            index = Count++;
            receipts[index] = new AarisCompoundLootReceipt(origin, primary, ammo, medical, Generation);
            return true;
        }

        internal bool TryGet(int index, out AarisCompoundLootReceipt receipt)
        {
            receipt = default;
            if (closed || index < 0 || index >= Count) return false;
            receipt = receipts[index];
            return true;
        }

        internal bool IsApplied(int index) => !closed && index >= 0 && index < Count && applied[index];

        internal bool Acknowledge(int index)
        {
            if (closed || index < 0 || index >= Count || applied[index]) return false;
            applied[index] = true;
            AppliedCount++;
            return true;
        }

        internal void Close()
        {
            Array.Clear(receipts, 0, receipts.Length);
            Array.Clear(applied, 0, applied.Length);
            Count = AppliedCount = 0;
            closed = true;
        }

        internal static bool ValidPoints(Vector3 primary, Vector3 ammo, Vector3 medical) =>
            ValidPoint(primary) && ValidPoint(ammo) && ValidPoint(medical) &&
            Separated(primary, ammo) && Separated(primary, medical) && Separated(ammo, medical);

        private static bool ValidPoint(Vector3 point) =>
            !float.IsNaN(point.x) && !float.IsNaN(point.y) && !float.IsNaN(point.z) &&
            !float.IsInfinity(point.x) && !float.IsInfinity(point.y) && !float.IsInfinity(point.z) &&
            Mathf.Abs(point.x) <= 955f && Mathf.Abs(point.z) <= 955f && Mathf.Abs(point.y) <= 1000f;

        private static bool Separated(Vector3 a, Vector3 b)
        {
            Vector3 delta = a - b;
            return delta.sqrMagnitude >= .50f * .50f && delta.sqrMagnitude <= 4f * 4f &&
                Mathf.Abs(delta.y) <= .35f;
        }
    }

    internal static class AarisMedicalSupplyAdmission
    {
        // One metre of separation prevents visual churn when two nearby packs
        // exchange order by a few centimetres during ordinary player movement.
        internal static float ReplacementThresholdSquared(float candidateDistanceSquared)
        {
            if (float.IsNaN(candidateDistanceSquared) || float.IsInfinity(candidateDistanceSquared) ||
                candidateDistanceSquared < 0f) return float.PositiveInfinity;
            float retainedDistance = Mathf.Sqrt(candidateDistanceSquared) + 1f;
            return retainedDistance * retainedDistance;
        }

        internal static void ConsiderFarthest(float retainedSquared, int retainedIndex,
            ref float furthestSquared, ref int replacement)
        {
            if (float.IsNaN(retainedSquared) || float.IsInfinity(retainedSquared) ||
                retainedSquared <= furthestSquared) return;
            furthestSquared = retainedSquared;
            replacement = retainedIndex;
        }
    }
}
