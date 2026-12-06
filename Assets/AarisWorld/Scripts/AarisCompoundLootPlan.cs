using System;
using System.Collections.Generic;
using UnityEngine;

namespace Aaris.MapReview
{
    /// <summary>One immutable logical loadout per authored home; existing nearby pools own all visuals.</summary>
    public sealed class AarisCompoundLootPlan
    {
        public struct Home
        {
            public string Origin;
            public Vector3 Center;
            public int FirstIndex, SecondIndex, ThirdIndex;
            public bool IsPremium;
        }

        private readonly Home[] homes;
        public int HomeCount => homes.Length;
        public int PremiumHomeCount { get; private set; }
        public Home GetHome(int index) => homes[index];

        internal AarisCompoundLootPlan(AarisLootCandidate[] candidates)
        {
            var indices = new Dictionary<string, int>(StringComparer.Ordinal);
            var planned = new List<Home>(64);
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
            homes = planned.ToArray();
            // This bounded 52-home pass runs once at initialization, never in a loot poll.
            // A dense neighborhood alone must not make every cabin premium.
            // Larger compound anchors earn extra reward; all homes retain the
            // fighting-primary, ammunition and medical guarantees below.
            for (int i = 0; i < homes.Length; i++)
            {
                int neighbors = 0;
                for (int j = 0; j < homes.Length; j++)
                {
                    Vector3 delta = homes[i].Center - homes[j].Center;
                    if (delta.x * delta.x + delta.z * delta.z <= 180f * 180f) neighbors++;
                }
                Home home = homes[i];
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

        internal void ApplyWeapons(AarisWeaponSpec[] choices, ref uint seed)
        {
            for (int i = 0; i < homes.Length; i++)
            {
                Home home = homes[i];
                float roll = AarisWeaponRandom.Next01(ref seed);
                string id = home.IsPremium
                    ? (roll < .40f ? "BattleRifle" : roll < .75f ? "DMR" : "Sniper")
                    : (roll < .55f ? "SMG" : roll < .85f ? "AssaultRifle" : "Shotgun");
                AarisWeaponSpec primary = AarisWeaponCatalog.Get(id) ?? AarisWeaponCatalog.Get("SMG");
                if (primary != null) choices[home.FirstIndex] = primary;
                // The other two authored slots now have distinct useful roles.
                // Medical HUD streams these same positions, so a cabin cannot
                // roll three pistols while containing no healing or spare ammo.
                if (home.SecondIndex >= 0) choices[home.SecondIndex] = null;
                if (home.ThirdIndex >= 0) choices[home.ThirdIndex] = null;
            }
        }
    }
}
