#!/usr/bin/env python3
"""Authored compound balance and slot contracts; not native physics/performance proof.

The independent origin allow-list records the reviewed 2 km map design. Native
AarisTacticalSystemsAcceptanceQA executes IsPremiumHome itself and its input edge cases.
"""
from collections import Counter, defaultdict
import json
import math
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[2]
SCRIPTS = ROOT / "Assets/AarisWorld/Scripts"
PLAN = (SCRIPTS / "AarisCompoundLootPlan.cs").read_text()
MEDICAL = (SCRIPTS / "AarisOfflineTacticalHUD.cs").read_text()
DOCUMENT = json.loads((ROOT / "Assets/Resources/AarisWeapons/loot_candidates.json").read_text())
CATALOG = json.loads((ROOT / "Assets/Resources/AarisWeapons/weapon_catalog.json").read_text())
POLICY = PLAN.split("internal static bool IsPremiumHome(", 1)[1].split(
    "internal void ApplyWeapons(", 1)[0]
TOKENS = re.findall(r'origin\.IndexOf\("(_[^"\n]+_)"', POLICY)
DENSITY_THRESHOLD = int(re.search(r"nearbyHomes >= (\d+)", POLICY)[1])
PREMIUM_ORIGINS = {
    "ClockTowerTown_detached_two_storey_house_05",
    "HighlandObservatory_detached_two_storey_house_03",
    "EasternPort_row_three_townhouses_04",
    "SouthernAirfield_warehouse_loading_dock_02",
    "FreightDistrict_warehouse_loading_dock_02",
    "FreightDistrict_warehouse_loading_dock_03",
    "CanalMarket_detached_two_storey_house_02",
    "CanalMarket_row_three_townhouses_05",
    "OldVillage_HanokVillage_01",
    "OldVillage_row_three_townhouses_03",
    "LakesideHamlet_detached_two_storey_house_05",
    "ValleySettlement_row_three_townhouses_01",
    "ValleySettlement_detached_two_storey_house_03",
    "NorthernRidgeTown_detached_two_storey_house_01",
    "NorthernRidgeTown_row_three_townhouses_04",
    "CoastalHamlet_row_three_townhouses_02",
}


def authored_homes():
    homes = defaultdict(list)
    for index, candidate in enumerate(DOCUMENT["candidates"]):
        if candidate and candidate.get("kind") == "indoor":
            homes[candidate["origin"]].append((index, candidate))
    return dict(homes)


class CompoundLootEconomy(unittest.TestCase):
    def test_all_52_homes_have_distinct_primary_ammo_medical_slots(self):
        self.assertEqual((DOCUMENT["schema"], DOCUMENT["sizeMetres"]), (1, 2000))
        homes = authored_homes()
        self.assertEqual(len(homes), 52)
        self.assertEqual(Counter(len(slots) for slots in homes.values()), {3: 52})
        all_indices = set()
        for origin, slots in homes.items():
            with self.subTest(origin=origin):
                self.assertTrue(origin)
                self.assertEqual(len({index for index, _ in slots}), 3)
                self.assertEqual(len({(c["x"], c["z"]) for _, c in slots}), 3)
                self.assertFalse(all_indices.intersection(index for index, _ in slots))
                all_indices.update(index for index, _ in slots)
                for _, candidate in slots:
                    self.assertTrue(all(math.isfinite(candidate[axis]) for axis in ("x", "y", "z")))
                    self.assertLessEqual(max(abs(candidate["x"]), abs(candidate["z"])), 955)

    def test_declared_model_policy_retains_precise_small_home_exclusion(self):
        # These tokens are part of the authored model schema, not a loose
        # substring such as "warehouse" or a density-only promotion rule.
        self.assertEqual(TOKENS, ["_warehouse_loading_dock_", "_detached_two_storey_house_",
                                  "_row_three_townhouses_", "_HanokVillage_"])
        self.assertEqual(DENSITY_THRESHOLD, 4)
        self.assertEqual(POLICY.count("StringComparison.OrdinalIgnoreCase"), 4)
        self.assertIn("string.IsNullOrEmpty(origin) || nearbyHomes < 1", POLICY)
        self.assertIn("home.IsPremium = IsPremiumHome(home.Origin, neighbors);", PLAN)
        self.assertNotIn("home.IsPremium = neighbors >= 4 ||", PLAN)
        self.assertIn("delta.x * delta.x + delta.z * delta.z <= 180f * 180f", PLAN)

    def test_authored_policy_selects_exact_reviewed_16_anchors(self):
        homes = authored_homes()
        observed = set()
        # Project the declared model tokens over real authored geometry. The
        # expected set above is independently reviewed, not generated here.
        for origin, slots in homes.items():
            center = slots[0][1]
            nearby = sum(math.hypot(center["x"] - other[0][1]["x"],
                                    center["z"] - other[0][1]["z"]) <= 180
                         for other in homes.values())
            lower = origin.casefold()
            if TOKENS[0].casefold() in lower or (nearby >= DENSITY_THRESHOLD and
                    any(token.casefold() in lower for token in TOKENS[1:])):
                observed.add(origin)
        self.assertEqual(observed, PREMIUM_ORIGINS)
        self.assertEqual((len(observed), len(homes) - len(observed)), (16, 36))

    def test_every_multi_home_poi_keeps_a_premium_anchor_and_basic_home(self):
        regions = defaultdict(list)
        for origin in authored_homes():
            regions[origin.split("_", 1)[0]].append(origin)
        self.assertEqual(len(regions), 12)
        multi_home = 0
        for region, origins in regions.items():
            with self.subTest(region=region):
                premium = sum(origin in PREMIUM_ORIGINS for origin in origins)
                if len(origins) > 1:
                    multi_home += 1
                    self.assertGreaterEqual(premium, 1)
                    self.assertLess(premium, len(origins))
                    self.assertLessEqual(premium, 2)
                else:
                    self.assertEqual(premium, 0)
        self.assertEqual(multi_home, 11)

    def test_primary_and_support_roles_share_distinct_authored_indices(self):
        self.assertIn("if (primary != null) choices[home.FirstIndex] = primary;", PLAN)
        self.assertIn("if (home.SecondIndex >= 0) choices[home.SecondIndex] = null;", PLAN)
        self.assertIn("if (home.ThirdIndex >= 0) choices[home.ThirdIndex] = null;", PLAN)
        self.assertRegex(MEDICAL, r"kind\s*=\s*AarisSupplyKind\.Ammo,\s*compoundCandidate\s*=\s*home\.SecondIndex")
        self.assertRegex(MEDICAL, r"kind\s*=\s*AarisSupplyKind\.Medkit,\s*compoundCandidate\s*=\s*home\.ThirdIndex")
        self.assertIn("rounds = home.IsPremium ? 48 : 30", MEDICAL)

    def test_both_tiers_use_valid_fighting_primaries_and_never_pistol_rolls(self):
        selection = PLAN.split("string id = home.IsPremium", 1)[1].split(
            "AarisWeaponSpec primary", 1)[0]
        premium, basic = selection.split(": (roll < .55f", 1)
        self.assertEqual(set(re.findall(r'"([A-Za-z]+)"', premium)), {"BattleRifle", "DMR", "Sniper"})
        self.assertEqual(set(re.findall(r'"([A-Za-z]+)"', basic)), {"SMG", "AssaultRifle", "Shotgun"})
        weapons = {weapon["id"]: weapon for weapon in CATALOG["weapons"]}
        for weapon_id in re.findall(r'"([A-Za-z]+)"', selection):
            with self.subTest(weapon=weapon_id):
                weapon = weapons[weapon_id]
                self.assertGreater(weapon["magazineSize"], 0)
                self.assertGreater(weapon["reserveAmmo"], 0)
        self.assertNotIn('"Pistol"', selection)


if __name__ == "__main__":
    unittest.main()
