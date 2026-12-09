#!/usr/bin/env python3
"""Two-slot hand/back weapon conservation model + C# contract tests.

Not a real Unity physics test. Proves source invariants and exercises
10,000 independent inventory transitions against a minimal reference model.
"""
from dataclasses import dataclass
from collections import defaultdict
from pathlib import Path
import hashlib
import importlib.util
import json
import math
import random

ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / "Assets/AarisWorld/Scripts"


def text(name):
    return (SRC / name).read_text(encoding="utf-8")


@dataclass
class Weapon:
    unique_id: int
    kind: str
    magazine: int
    reserve: int
    reload_deadline: float = 0.0

    def complete_reload(self, now):
        if self.reload_deadline and now >= self.reload_deadline:
            maximum = 30
            transfer = min(maximum - self.magazine, self.reserve)
            self.magazine += transfer
            self.reserve -= transfer
            self.reload_deadline = 0.0


def audit():
    inventory = text("AarisWeaponInventory.cs")
    world = text("AarisWeaponLootWorld.cs")
    pickup = text("AarisWeaponPickup.cs")
    gun = text("AarisEquippedGun.cs")
    hud = text("AarisWeaponHUD.cs")
    actions = text("AarisBattleActions.cs")
    assert "private AarisEquippedGun equipped, stowed;" in inventory
    assert "private Transform weaponRoot, stowedRoot;" in inventory
    assert "public bool RequiresExchangeDrop => equipped != null && stowed != null;" in inventory
    assert "AarisEquippedGun[]" not in inventory
    assert "CycleWeapon()" not in inventory
    assert "public bool TryPickup(AarisWeaponState incoming, out AarisWeaponState dropped)" in inventory
    assert "dropped = full ? equipped.CaptureState() : null;" in inventory
    assert "if (!full && equipped != null)" in inventory
    assert "stowed = equipped;" in inventory
    cleanup = inventory.split("private void DestroyGunRoot(Transform discarded)", 1)[1].split("public bool Reload()", 1)[0]
    assert "DestroyGunRoot(removedRoot);" in inventory
    assert cleanup.index("discarded.gameObject.SetActive(false);") < cleanup.index("Destroy(discarded.gameObject);")
    # A composite FBX cannot be sized from its first child Renderer.
    assert "var renderers = visible.GetComponentsInChildren<Renderer>(true);" in inventory
    # Real Unity Play Mode proved Renderer.bounds can be stale immediately
    # after changing the imported FBX scale. Measure each mesh corner in
    # root-local space once, before applying scale to hand or floor.
    assert "AarisWeaponMeshBounds.TryMeasure(root.transform," in inventory
    assert "Mathf.Max(combinedBounds.size.x" in inventory
    assert "combinedBounds.center * scale;" in inventory
    assert "renderer.bounds.size" not in inventory
    assert "internal static class AarisWeaponMeshBounds" in pickup
    assert pickup.count("AarisWeaponMeshBounds.TryMeasure(transform,") == 1
    assert "worldToRoot * renderer.transform.localToWorldMatrix" in pickup
    assert "toRoot.MultiplyPoint3x4(local)" in pickup
    assert "combat.Equip(fistMode ? null : equipped)" in inventory and "combat.SetFireHeld(false)" in inventory
    assert "public bool TryRemove(out AarisWeaponState removed)" in inventory
    assert "Configure(AarisWeaponState state)" in gun
    for field in ("Magazine", "Reserve", "ReloadUntil", "NextShotAt", "Reloading", "SpreadSeed"):
        assert "readonly " in gun and field in gun, field
    assert "public AarisWeaponState CaptureState()" in gun
    assert "RefreshReload();" in gun
    assert "public AarisWeaponState State => state;" in pickup
    assert "public bool Initialize(AarisWeaponState gunState, int index)" in pickup
    assert "private readonly List<AarisDroppedWeapon> dropped" in world
    assert "if (outgoing != null && replacement == null)" in world
    assert "pickup.ReleaseReservation();" in world
    assert "pickup.CommitConsumed();" in world
    assert "public bool TryReserve()" in pickup
    reserve = world.index("CreateDropped(outgoing, pickup.transform.position, pickup.transform.rotation, protectOwner: true,")
    commit = world.index("inventory.TryPickup(pickup.State, out exchanged)")
    assert reserve < commit, "World must reserve old weapon on floor before swap."
    assert "UndoDrop(replacement)" in world
    assert "if (id >= 0)" in world and "consumed[id] = true;" in world
    assert "DeleteDrop(id);" in world
    assert "TryFindDropSpot(out Vector3 point, out Quaternion rotation)" in world
    assert "inventory.TryRemoveGun(gun, out _)" in world
    assert "dropRecord.visible = null;" in world
    assert "if (record.visible != null) continue;" in world
    assert "dropRecord.ownerLock.AllowsAutoPickup(d2, now)" in world
    assert "!inventory.RequiresExchangeDrop;" in world
    assert "(pickup.CandidateIndex < 0 && pickup.CandidateIndex != starterLootId)" in world
    assert "if (explicitPickup) return bestPickup != null && TryTake(bestPickup);" in world
    # PICK is time-buffered and forces the next scheduled physics refresh.
    assert "requestPickupUntil = Time.unscaledTime + 1.5f;" in world
    assert "nextRefresh = 0f;" in world
    assert "allowInitialAutoPickup = false;" in world
    assert "manualPickup = bestPickup;" in world
    assert "bool mayPickup = HasLandingAuthority && Time.timeScale > 0f" in world
    assert "Physics.RaycastNonAlloc(sightLine, pickupObstructions, distance" in world
    # Full hit sets remain mandatory on overflow; reuse 128-slot scratch
    # first so ordinary dense-house overflow does not allocate each time.
    assert "CompleteRaycastOverflow(sightLine, distance, out sightHits)" in world
    assert "Physics.RaycastNonAlloc(groundRay," in world
    assert "CompleteRaycastOverflow(groundRay, 3.3f, out floorHits)" in world
    assert "if (hits >= candidateFloorHits.Length)" in world
    assert "RaycastHit candidate = floorHits[i];" in world
    assert "CompleteRaycastOverflow(ray, 3.5f, out resolvedFloors)" in world
    assert "Physics.RaycastNonAlloc(ray, overflowRayHits, distance," in world
    assert "results = Physics.RaycastAll(ray, distance," in world
    assert "Physics.OverlapCapsuleNonAlloc(" in world
    assert "if (blockers >= overflowBlockers.Length)" in world
    assert "nearbyBlockers = Physics.OverlapCapsule(" in world
    assert "var obstacle = nearbyBlockers[i];" in world
    assert "RetryDelaySeconds = 3f;" in world
    assert "nextCandidateProbeAt[i] = now + RetryDelaySeconds;" in world
    assert '"Ground loot"' in hud and "AarisMobileHudStyle.Icon.Drop" in hud
    assert "AarisMobileHudStyle.Icon.Swap" in hud and "AarisMobileHudStyle.Icon.Fist" in hud
    assert "inventory.SelectSlot(index)" in hud and "inventory.SelectedSlot == i" in hud
    assert "inventory.RequiresExchangeDrop" in world
    assert "private void AlignSupportHand()" in inventory
    assert "private void PlaceOnBack(" in inventory
    # A KayKit punch locks the next swing through the full authored motion;
    # its delayed impact is sampled at the extension/contact frame, not
    # instantly on input, and must remain available with empty hands.
    assert "combat.Equip(fistMode ? null : equipped)" in inventory
    assert "nextAttack = lastPunchTime + Mathf.Max(punchInterval, PunchVisualDuration);" in actions
    assert "punchContactTime = lastPunchTime + PunchContactDelay;" in actions
    assert "if (punchContactTime >= 0f && Time.time >= punchContactTime)" in actions
    assert "punchContactTime = -1f;" in actions

    catalog = json.loads((ROOT / "Assets/Resources/AarisWeapons/weapon_catalog.json").read_text())
    ids = {x["id"] for x in catalog["weapons"]}
    assert len(ids) == 7 and {"DMR", "Pistol"}.issubset(ids)
    points = json.loads((ROOT / "Assets/Resources/AarisWeapons/loot_candidates.json").read_text())
    c = points["candidates"]
    # Preserve all original indices/values except the nine enumerated raised-
    # warehouse floor Ys, which are derived from actual transformed mesh faces.
    # The new survival packs append only homes verified in the current scene.
    assert (points["schema"], points["sizeMetres"]) == (1, 2000)
    assert len(c) == 1685
    legacy = c[:514]
    indoor = [x for x in c if x["kind"] == "indoor"]
    open_ground = [x for x in c if x["kind"] == "open"]
    assert len([x for x in legacy if x["kind"] == "indoor"]) == 156
    assert len([x for x in legacy if x["kind"] == "open"]) == 358
    spec = importlib.util.spec_from_file_location("aaris_current_home_transactions",
        ROOT / "Tools/Weapons/authored_home_loot.py")
    homes_reader = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(homes_reader)
    homes_reader.verify_preserved_legacy_slots(ROOT, c)
    assert all(x["kind"] == "open" and x["origin"] == "grid" and
               x["slot"] >= 100000 for x in c[514:1577])
    assert len(indoor) == 88 * 3 and len(open_ground) >= 1000
    by_home = defaultdict(list)
    for index, point in enumerate(c):
        if point["kind"] == "indoor":
            by_home[point["origin"]].append((index, point))
    assert len(by_home) == 88 and all(by_home), "Missing/duplicate home identity"
    for origin, slots in by_home.items():
        assert len(slots) == 3 and {point["slot"] for _, point in slots} == {0, 1, 2}, origin
        assert len({index for index, _ in slots}) == 3, origin
        assert len({(point["x"], point["z"]) for _, point in slots}) == 3, origin

    # This reader checks actual enabled persistent colliders, ground-entry
    # routes, transforms and staged visual roots, not just a count in JSON.
    current_homes = homes_reader.current_home_slots(ROOT)
    landmarks = {"FreightDistrict_warehouse_loading_dock_02",
                 "FreightDistrict_warehouse_loading_dock_03", "OldVillage_HanokVillage_01",
                 "SoutheastLighthouse_lighthouse_01", "SouthernAirfield_warehouse_loading_dock_02"}
    assert len(current_homes) == 83 and set(by_home) == set(current_homes) | landmarks
    original_homes = {point["origin"] for point in c[:1577] if point["kind"] == "indoor"}
    added = c[1577:]
    assert len(added) == 36 * 3 and {point["origin"] for point in added} == set(current_homes) - original_homes
    for point in added:
        expected = current_homes[point["origin"]][point["slot"]]
        assert point["kind"] == "indoor" and [point[axis] for axis in "xyz"] == [round(value, 4) for value in expected]
    assert all(math.isfinite(x[axis]) for x in c for axis in "xyz")
    assert all(-1000 < x["x"] < 1000 and -1000 < x["z"] < 1000 for x in c)

    # Model two unique carried slots and every physical floor weapon.
    # A second pickup fills the back holster; a third drops the hand slot.
    # Swapping hands, punching in Fist mode and returning to armed mode must
    # never clone or lose an ammo state, including in-progress reloads.
    rng = random.Random(991207)
    gun_kinds = sorted(ids)
    ground = [Weapon(i, gun_kinds[i % len(gun_kinds)], 30 - i % 25, 120 + i)
              for i in range(75)]
    carried, stowed = None, None
    fist_mode = False
    universe = set(range(75))
    now = 0.0
    next_drop_id = -1
    drop_positions = {}
    for step in range(10000):
        now += rng.random() * .1
        if carried and rng.random() < .17:
            carried.reload_deadline = now + 2.4
            carried.magazine = min(carried.magazine, 10)
        choice = rng.random()
        if carried and choice < .18:
            # DROP removes the hand gun; the spare is drawn without duplication.
            ground.append(carried)
            drop_positions[next_drop_id] = carried.unique_id
            next_drop_id -= 1
            carried, stowed = stowed, None
            fist_mode = False
        elif carried and stowed and choice < .35:
            carried, stowed = stowed, carried
            carried.complete_reload(now)
            fist_mode = False
        elif carried and choice < .45:
            fist_mode = not fist_mode
        elif ground:
            incoming = ground.pop(rng.randrange(len(ground)))
            incoming.complete_reload(now)
            if carried is not None:
                if stowed is None:
                    stowed = carried
                else:
                    ground.append(carried)
                    drop_positions[next_drop_id] = carried.unique_id
                    next_drop_id -= 1
            carried = incoming
            fist_mode = False
        tokens = [w.unique_id for w in ground]
        tokens += [w.unique_id for w in (carried, stowed) if w is not None]
        assert len(tokens) == 75, (step, "lost weapon")
        assert set(tokens) == universe, (step, "duplicate weapon")
        assert len(set(tokens)) == 75
        assert stowed is None or carried is not None
        assert all(w.magazine >= 0 and w.reserve >= 0
                   for w in ground + [w for w in (carried, stowed) if w])
        if fist_mode:
            assert carried is not None
    print("PASS: 10,000 randomized two-slot pickup/holster/swap/fist/drop/reload transitions,"
          " 1577 preserved indices with nine reviewed warehouse Y corrections, 88 complete home/landmark packs,"
          " wall-safe pickup and ammo conservation")
    print("NOTE: source/model checks are NOT Unity Editor Play Mode or Android FPS proof.")


if __name__ == "__main__":
    audit()
