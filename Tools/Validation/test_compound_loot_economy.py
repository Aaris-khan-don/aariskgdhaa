#!/usr/bin/env python3
"""Authored compound balance and slot contracts; not native physics/performance proof.

The independent origin allow-list records the reviewed 2 km map design. Native
AarisTacticalSystemsAcceptanceQA executes IsPremiumHome itself and its input edge cases.
"""
from collections import Counter, defaultdict
import copy
import hashlib
import importlib.util
import json
import math
from pathlib import Path
import re
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
SCRIPTS = ROOT / "Assets/AarisWorld/Scripts"
PLAN = (SCRIPTS / "AarisCompoundLootPlan.cs").read_text()
MEDICAL = (SCRIPTS / "AarisOfflineTacticalHUD.cs").read_text()
DOCUMENT = json.loads((ROOT / "Assets/Resources/AarisWeapons/loot_candidates.json").read_text())
CATALOG = json.loads((ROOT / "Assets/Resources/AarisWeapons/weapon_catalog.json").read_text())
MANIFEST = json.loads((ROOT / "Assets/AarisWorld/Generated/BattleRoyaleHomes/AuthoringManifest.json").read_text())
EXPANSION = json.loads((ROOT / "Assets/Resources/AarisExpansion/WorldExpansionPlan.json").read_text())
_SPEC = importlib.util.spec_from_file_location("aaris_home_loot_validation",
    ROOT / "Tools/Weapons/authored_home_loot.py")
HOME_TOOLS = importlib.util.module_from_spec(_SPEC)
_SPEC.loader.exec_module(HOME_TOOLS)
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
    @classmethod
    def setUpClass(cls):
        cls.current_slots = HOME_TOOLS.current_home_slots(ROOT)

    def test_all_88_locations_have_distinct_primary_ammo_medical_slots(self):
        self.assertEqual((DOCUMENT["schema"], DOCUMENT["sizeMetres"]), (1, 2000))
        homes = authored_homes()
        self.assertEqual(len(homes), 88)
        self.assertEqual(Counter(len(slots) for slots in homes.values()), {3: 88})
        all_indices = set()
        for origin, slots in homes.items():
            with self.subTest(origin=origin):
                self.assertTrue(origin)
                self.assertEqual(len({index for index, _ in slots}), 3)
                self.assertEqual(len({(c["x"], c["z"]) for _, c in slots}), 3)
                self.assertEqual({c["slot"] for _, c in slots}, {0, 1, 2})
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
        self.assertEqual((len(observed), len(homes) - len(observed)), (16, 72))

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
        basic = re.search(r"BasicPrimaryIds\s*=\s*\{([^}]+)\}", PLAN).group(1)
        premium = re.search(r"PremiumPrimaryIds\s*=\s*\{([^}]+)\}", PLAN).group(1)
        basic_ids = set(re.findall(r'"([A-Za-z]+)"', basic))
        premium_ids = set(re.findall(r'"([A-Za-z]+)"', premium))
        self.assertEqual(premium_ids, {"BattleRifle", "DMR", "Sniper"})
        self.assertEqual(basic_ids, {"SMG", "AssaultRifle", "Shotgun"})
        weapons = {weapon["id"]: weapon for weapon in CATALOG["weapons"]}
        for weapon_id in basic_ids | premium_ids:
            with self.subTest(weapon=weapon_id):
                weapon = weapons[weapon_id]
                self.assertGreater(weapon["magazineSize"], 0)
                self.assertGreater(weapon["reserveAmmo"], 0)
        self.assertNotIn("Pistol", basic_ids | premium_ids)

    def test_every_current_residential_collider_has_a_survival_pack(self):
        # The helper independently checks actual persistent collider identity,
        # mesh GUID, transform, serialized entry route and staged visual root.
        declared = {home["name"] for home in MANIFEST["houses"]}
        self.assertEqual((MANIFEST["residentialRoots"], len(declared)), (83, 83))
        self.assertEqual(set(self.current_slots), declared)
        landmarks = {"FreightDistrict_warehouse_loading_dock_02",
                     "FreightDistrict_warehouse_loading_dock_03", "OldVillage_HanokVillage_01",
                     "SoutheastLighthouse_lighthouse_01", "SouthernAirfield_warehouse_loading_dock_02"}
        self.assertEqual(set(authored_homes()), declared | landmarks)

    def test_new_36_packs_follow_current_transformed_open_entries(self):
        candidates = DOCUMENT["candidates"]
        self.assertEqual(len(candidates), 1685)
        HOME_TOOLS.verify_preserved_legacy_slots(ROOT, candidates)
        added = candidates[1577:]
        self.assertEqual(len({point["origin"] for point in added}), 36)
        for point in added:
            expected = self.current_slots[point["origin"]][point["slot"]]
            with self.subTest(origin=point["origin"], slot=point["slot"]):
                self.assertEqual([point[axis] for axis in ("x", "y", "z")],
                                 [round(value, 4) for value in expected])
                self.assertNotIn(point["origin"], PREMIUM_ORIGINS)

    def test_warehouse_y_exceptions_match_world_transformed_solid_slab(self):
        expected = {39: 25.8551, 40: 25.8551, 41: 25.8551,
                    45: -.1718, 46: -.1718, 47: -.1718,
                    48: -.1718, 49: -.1718, 50: -.1718}
        observed = HOME_TOOLS.warehouse_floor_heights(ROOT, DOCUMENT["candidates"])
        self.assertEqual(observed, expected)
        self.assertEqual(HOME_TOOLS.verify_preserved_legacy_slots(ROOT, DOCUMENT["candidates"]), expected)
        for index, height in expected.items():
            self.assertEqual(DOCUMENT["candidates"][index]["y"], height)
        world = (SCRIPTS / "AarisWeaponLootWorld.cs").read_text()
        self.assertIn("float closestHeight = .85f;", world)
        self.assertIn("if (difference >= closestHeight) continue;", world)
        triangle = ((1, 3, 1), (1, 3, 5), (5, 3, 1))
        self.assertEqual(HOME_TOOLS._triangle_floor_y(2, 2, triangle), 3)
        self.assertEqual(HOME_TOOLS._triangle_floor_y(1, 1, triangle), 3)
        self.assertIsNone(HOME_TOOLS._triangle_floor_y(5, 5, triangle))
        for invalid in ((triangle[0], triangle[2], triangle[1]), [(0, 0, 0)] * 3,
                        [(0, 0, 0), (0, float("nan"), 1), (1, 0, 0)]):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                HOME_TOOLS._triangle_floor_y(0, 0, invalid)
        with tempfile.TemporaryDirectory(prefix="aaris-warehouse-lfs-") as temporary:
            mesh = Path(temporary) / HOME_TOOLS.WAREHOUSE_MESH
            mesh.parent.mkdir(parents=True)
            mesh.write_text("version https://git-lfs.github.com/spec/v1\n" +
                            "oid sha256:" + "0" * 64 + "\nsize 316426\n")
            with self.assertRaisesRegex(ValueError, "Git LFS pointer.*git lfs fetch"):
                HOME_TOOLS._warehouse_slab_triangles(temporary)

    def test_warehouse_exceptions_preserve_every_other_original_value_and_index(self):
        original = copy.deepcopy(DOCUMENT["candidates"][:1577])
        for index in (39, 40, 41):
            original[index]["y"] = 24.955
        for index in (45, 46, 47, 48, 49, 50):
            original[index]["y"] = -1.072
        self.assertEqual(hashlib.sha256(json.dumps(original, sort_keys=True,
                         separators=(",", ":")).encode()).hexdigest(),
                         "9f90a7499c8238b8fe1e6e55cbd99a5baa1e1d6267e5fbcb643ac4e370e387b9")
        corrections = HOME_TOOLS.warehouse_floor_heights(ROOT, DOCUMENT["candidates"])
        for index, field, value in ((39, "y", 24.955), (45, "y", -.072),
                                    (39, "x", 76), (0, "y", 123),
                                    (45, "slot", 2), (999, "z", 123)):
            changed = copy.deepcopy(DOCUMENT["candidates"])
            changed[index][field] = value
            with self.subTest(index=index, field=field), self.assertRaises(ValueError):
                HOME_TOOLS._check_legacy_prefix(changed, corrections, allow_old=False)

    def test_warehouse_rebake_is_idempotent_and_changes_only_nine_y_values(self):
        rebuilt = copy.deepcopy(DOCUMENT)
        for index, (_, _, old_y) in HOME_TOOLS.WAREHOUSE_FLOOR_EXCEPTIONS.items():
            rebuilt["candidates"][index]["y"] = old_y
        before = copy.deepcopy(rebuilt["candidates"])
        HOME_TOOLS.correct_warehouse_floor_heights(ROOT, rebuilt)
        self.assertEqual(rebuilt, DOCUMENT)
        differences = {(index, field) for index, (old, new) in
                       enumerate(zip(before, rebuilt["candidates"])) for field in old if old[field] != new[field]}
        self.assertEqual(differences, {(index, "y") for index in (39, 40, 41, 45, 46, 47, 48, 49, 50)})
        self.assertEqual(HOME_TOOLS.correct_warehouse_floor_heights(ROOT, rebuilt), DOCUMENT)

    def test_entry_pack_handles_rotation_and_rejects_invalid_routes(self):
        straight = HOME_TOOLS.entry_pack([(0, 0, 0), (0, 0, 1), (0, 0, 2)])
        self.assertEqual(straight, ((0, 0, 2), (.82, 0, 2.25), (-.82, 0, 2.55)))
        rotated = HOME_TOOLS.entry_pack([(0, 0, 0), (1, 0, 0), (2, 0, 0)])
        self.assertEqual(rotated, ((2, 0, 0), (2.25, 0, -.82), (2.55, 0, .82)))
        invalid = [[], [(0, 0, 0)] * 3,
                   [(0, 0, 0), (0, 0, 1), (0, float("nan"), 2)],
                   [(0, 0, 0), (0, 0, 1), (0, .2, 2)],
                   [(956, 0, 0), (956, 0, 1), (956, 0, 2)]]
        for points in invalid:
            with self.subTest(points=points), self.assertRaises(ValueError):
                HOME_TOOLS.entry_pack(points)

    def test_runtime_capacity_matches_separate_actual_residential_plan(self):
        residential = {site["name"] for site in EXPANSION["sites"]
                       if site["prefabKey"] in {"cottage", "bungalow", "detached"}}
        self.assertEqual(len(residential), 18)
        self.assertFalse(residential.intersection(authored_homes()))
        self.assertIn("public const int MaximumRuntimeHomes = 18;", PLAN)
        catalog = (ROOT / "Assets/Resources/AarisExpansion/AarisExpansionCatalog.asset").read_text()
        self.assertEqual(set(re.findall(r"^  - siteName: (.+)$", catalog, re.M)), residential)
        source = (SCRIPTS / "AarisSettlementExpansion.cs").read_text()
        self.assertLess(source.index("placed.Add(instance);"), source.index("RegisterPlacedHomeLoot(instance);"))
        self.assertIn("!placed.Contains(instance)", source)
        self.assertIn("runtimeLootReceipts.Close();", source)
        self.assertNotIn("static AarisCompoundLootReceipts", source)


if __name__ == "__main__":
    unittest.main()
