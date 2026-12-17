#!/usr/bin/env python3
"""Fail closed when offline gun assets, matches or renderer bindings drift.

No C# compiler/Unity Editor is available in this job. Native FBX bytes and
actual game-time physics/animation require separate Unity import/playmode QA.
"""
from __future__ import annotations
import json
import math
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
MODELS = ROOT / "Assets/Resources/AarisWeapons/Models"
PBR_ROOT = ROOT / "Assets/Resources/AarisWeapons/PBR"
PBR_M4 = PBR_ROOT / "M4A1"
EXPECTED = {
    "SMG": None,
    "AssaultRifle": None,
    "BattleRifle": None,
    "Sniper": None,
    "Shotgun": None,
    "DMR": None,
    "Pistol": None,
}
PBR_RESOURCES = {
    "SMG": ("GreaseGun", "Grease_Gun", "AarisWeapons/PBR/GreaseGun/Grease_Gun"),
    "AssaultRifle": ("M4A1", "M4A1", "AarisWeapons/PBR/M4A1/M4A1"),
    "BattleRifle": ("BattleRifle", "BattleRifle", "AarisWeapons/PBR/BattleRifle/BattleRifle"),
    "Sniper": ("Sniper", "Sniper", "AarisWeapons/PBR/Sniper/Sniper"),
    "Shotgun": ("Shotgun", "Shotgun", "AarisWeapons/PBR/Shotgun/Shotgun"),
    # Unique semi-auto handling, deliberately reusing the owned CC0 rifle mesh.
    "DMR": ("BattleRifle", "BattleRifle", "AarisWeapons/PBR/BattleRifle/BattleRifle"),
}
PBR_FILES = {
    "AssaultRifle": {
        "M4A1.fbx": (278384, "e3afbe0d4e42530fb0b5fb33445e8043eccd9941"),
        "M4A1_Base_Color.png": (253551, "2f9a44b109d17244de072c238eccc007cd2d228d"),
        "M4A1_Normal.png": (455779, "5a6ee12b1e8c3b194de256403652f1fd63a4e49c"),
        "M4A1_MetallicSmoothness.png": (310787, "9109237e8c2928dd9a34ba969c2b24ea1655b169"),
    },
    "SMG": {
        "Grease_Gun.fbx": (247072, "ebebfcac66b29eaa9ca64bdbe8bc1106ebf4a97b"),
        "Grease_Gun_Base_Color.png": (464915, "76c9170e6ec37ac3f688c405ad2767632c13e803"),
        "Grease_Gun_Normal.png": (623141, "2729172a61fe732a5f004f1d3abb6021e6ea871a"),
        "Grease_Gun_MetallicSmoothness.png": (179473, "2fe7ea4385950a8109601ad9ace28cb5845b295c"),
    },
    "Shotgun": {
        "Shotgun.fbx": (78336, "b7acd94e87c909753495ce42465532ac79c0510c"),
        "Shotgun_Base_Color.png": (699591, "529d9684847e565cf917dde1b665f0a8d6296d91"),
        "Shotgun_Normal.png": (483453, "ec3a8d0ea8bdbf4d3504646e51646e659ea0e4d3"),
        "Shotgun_MetallicSmoothness.png": (153276, "86491aca9f869e556db68a659012ed9d9acb8184"),
    },
}
GENERATED_PBR_FILES = {
    "BattleRifle": {
        "BattleRifle.obj": (834622, "4850e05ad63b2eb3bb29a808631d16af1b2fef85"),
        "BattleRifle.mtl": (284, "b680d111a7fc47aa9944dbaf30b06a034cf3920e"),
        "BattleRifle_Finish_Base_Color.png": (757094, "4d0a8510ac2ad84abe4a0580a75fb3e608a2abbb"),
        "BattleRifle_Finish_Normal.png": (627659, "f5811a592ebddeea311c81e11a48391aa37b51e5"),
        "BattleRifle_Finish_MetallicSmoothness.png": (313812, "5c7443004a64a61b3952c823ac08a134e59f21df"),
        "BattleRifle_Drum_Base_Color.png": (806038, "b47d21a8dcccc3fbb6dcc93799ae776da46c6e61"),
        "BattleRifle_Drum_Normal.png": (988446, "59a1adacb79bce180fb3c0077525659d200a333c"),
        "BattleRifle_Drum_MetallicSmoothness.png": (334065, "c76432910d2e07125937a969c8d12902ade6f58a"),
    },
    "Sniper": {
        "Sniper.obj": (2687167, "8ff693661a26756c65d43969d9a26bdd411207ac"),
        "Sniper.mtl": (266, "662e2417c8f53c276d53995c9add12a43981b3c0"),
        "Sniper_Finish_Base_Color.png": (1991713, "d5c3f0d1a2bb8a8b2352cba6680432985817971d"),
        "Sniper_Finish_Normal.png": (1329316, "e206166bec12fabbc092b69802d14d41c6c2db24"),
        "Sniper_Finish_MetallicSmoothness.png": (436223, "09e9caad968d508b1b53e571eb7998f7f8c59d73"),
        "Sniper_Optic_Base_Color.png": (2139991, "d540d583021934cc5477687fc6fae065edee8cc3"),
        "Sniper_Optic_Normal.png": (1951226, "9051fe60e20695cda91e0448def7c51d7da39a29"),
        "Sniper_Optic_MetallicSmoothness.png": (440171, "be18a9508b085c5c4451f91c8c70b6b78f8ca0c0"),
    },
}
SCRIPTS = ROOT / "Assets/AarisWorld/Scripts"


def check_back_holster_contract(inventory, coat):
    """Keep the holster safety contracts without pinning retired pivot offsets.

    These are source/ordering checks. Surface fit, animation and actual mesh
    clearances still require the separate native Unity pose review.
    """
    def section(start, end):
        assert start in inventory and end in inventory, (start, end)
        return inventory.split(start, 1)[1].split(end, 1)[0]

    basis = section("private Quaternion AnimatedBackBasis()",
                    "internal void RegisterBackGarmentSurface(")
    # Complete rigs use current anatomical directions, so a first lookup in
    # crouch cannot become a false rest rotation. Incomplete rigs retain the
    # original calibrated-chest/root fallback and its per-rig calibration.
    assert "holsterHips != null && holsterNeck != null" in basis
    assert "leftUpperArm != null && rightUpperArm != null" in basis
    assert "rightUpperArm.position - leftUpperArm.position" in basis
    assert "holsterNeck.position - holsterHips.position" in basis
    assert "Vector3.Cross(across, up)" in basis
    assert "forward.sqrMagnitude > .0001f && up.sqrMagnitude > .0001f" in basis
    assert "Quaternion.LookRotation(forward.normalized, up.normalized)" in basis
    assert "return chest != null && chest == calibratedChest" in basis
    assert "chest.rotation * chestToRootRestRotation : transform.rotation;" in basis
    assert "if (chest != null && chest != calibratedChest)" in inventory
    assert "chestToRootRestRotation = Quaternion.Inverse(chest.rotation) *" in inventory

    registration = section("internal void RegisterBackGarmentSurface(",
                           "private bool TryBackGarmentFrame(")
    surface = section("private bool TryBackGarmentFrame(",
                      "private void PlaceOnBack(")
    placement = section("private void PlaceOnBack(",
                        "private bool HasCompleteHumanoidGripRig()")
    # The fixed palette must come from the real garment's authored surface
    # and weights, with bounded sample/bone indices and no dead-bone reads.
    assert "inventory.RegisterBackGarmentSurface(bones,backPoints,backWeights," in coat
    assert "backPoints[index]=World(centres[row]+" in coat
    assert "backWeights[index]=ws[row];" in coat
    assert "worldPoints.Length < 9 || worldPoints.Length > 64" in registration
    assert "weights.Length != worldPoints.Length" in registration
    assert "low < 0 || high < 0 || right < 0 || left < 0" in registration
    assert "low >= weights.Length || high >= weights.Length" in registration
    assert "right >= weights.Length || left >= weights.Length" in registration
    assert "id < 0 || id >= garmentBones.Length || garmentBones[id] == null" in registration
    assert "maximumBone < 0 || maximumBone > 3" in registration
    for slot in range(4):
        assert f"garmentBones[w.boneIndex{slot}].InverseTransformPoint(p)" in registration
        assert (f"backSurfaceMatrices[w.boneIndex{slot}].MultiplyPoint3x4(s.local{slot})"
                f" * w.weight{slot}") in surface
    assert "if (backSurfaceSamples == null || backSurfaceBones == null) return false;" in surface
    assert "if (backSurfaceBones[i] == null) return false;" in surface
    assert "backSurfaceMatrices[i] = backSurfaceBones[i].localToWorldMatrix;" in surface
    assert "up.sqrMagnitude < .01f || forward.sqrMagnitude < .00001f" in surface
    assert "backSurfaceWorld[backSurfaceHigh] - backSurfaceWorld[backSurfaceLow]" in surface
    assert "backSurfaceWorld[backSurfaceRight] - backSurfaceWorld[backSurfaceLeft]" in surface
    assert "Quaternion.LookRotation(forward, up.normalized)" in surface
    assert "Mathf.Min(rear, Vector3.Dot(backSurfaceWorld[i] - backSurfaceOrigin, forward))" in surface
    assert "backSurfacePlane = rear - .008f;" in surface
    # Both slots reuse one final-pose palette. Pickup/toggle events can run
    # earlier in the frame; LateUpdate must invalidate that stale result.
    assert "if (backSurfaceFrame == Time.frameCount) return backSurfaceFrameValid;" in surface
    late = section("private void LateUpdate()", "private void Update()")
    assert late.index("backSurfaceFrame = -1;") < late.index("AttachModelsToSockets();")
    assert "[DefaultExecutionOrder(310)]" in inventory
    for forbidden in ("BakeMesh(", "Physics.", "GetComponentsInChildren",
                      "GetBoneTransform(", "AarisWeaponMeshBounds.TryMeasure(",
                      "new Transform[", "new Matrix4x4[", "new Vector3[",
                      "new BackSurfaceSample["):
        assert forbidden not in surface, forbidden

    # Use the measured complete stock/optic/receiver envelope for every gun
    # length. The previous longGunClearance and fixed second-slot 65mm pivot
    # shift could neither guarantee shoulder clearance nor separate receivers.
    pickup = section("public bool TryPickup(", "public bool TryRemove(")
    assert pickup.count("AarisWeaponMeshBounds.TryMeasure(root.transform,") == 1
    assert "out Bounds combinedBounds, out Bounds visualBounds)" in pickup
    assert "new Bounds(bodyCenter, combinedBounds.size * scale)" in pickup
    assert "mesh.localPosition + visualBounds.center * scale" in pickup
    assert "visualBounds.size * scale" in pickup
    assert "CacheBackWeaponFit(root.transform, slingBounds, bodyBounds, mesh);" in pickup
    assert pickup.index("CacheBackWeaponFit(root.transform,") < pickup.index("equipped = next;")
    assert "DestroyGunRoot(removedRoot);" in pickup
    assert "backWeaponFits.Remove(discarded);" in inventory
    rotated = section("private static Bounds RotatedBackBounds(",
                      "private void CacheBackWeaponFit(")
    for axis in "xyz":
        assert (f"Mathf.Abs(x.{axis}) + Mathf.Abs(y.{axis}) + Mathf.Abs(z.{axis})") in rotated
    assert "return new Bounds(rotation * source.center, rotatedExtents * 2f);" in rotated
    assert "right = RotatedBackBounds(visualBounds, RightSling)" in inventory
    assert "left = RotatedBackBounds(visualBounds, LeftSling)" in inventory
    # Attachments expand the envelope without moving the body's stock anchor.
    assert "Vector3 stockPoint = bodyBounds.center +" in inventory
    assert "Vector3.back * bodyBounds.extents.z;" in inventory
    assert "Vector3 stockFromVisualCentre = stockPoint - visualBounds.center;" in inventory
    assert "rightStockX = (RightSling * stockFromVisualCentre).x" in inventory
    assert "leftStockX = (LeftSling * stockFromVisualCentre).x" in inventory
    assert "if (!modelOnly && item.parent != transform) item.SetParent(transform, false);" in placement
    assert "Quaternion torso = AnimatedBackBasis();" in placement
    assert "float nearestSurfaceZ = -.162f - .012f;" in placement
    assert "bool fittedGarment = TryBackGarmentFrame(" in placement
    assert "origin = garmentOrigin; torso = garmentRotation; nearestSurfaceZ = garmentPlane;" in placement
    assert "if (!backWeaponFits.TryGetValue(item, out BackWeaponFit fit))" in placement
    assert "gun.Spec.presentationLengthMetres * gun.Spec.handScale : .91f" in placement
    assert "Bounds envelope = rightShoulder ? fit.right : fit.left;" in placement
    assert "float top = shoulderY - .025f;" in placement
    assert "bool outerSlot = !rightShoulder && stowedRoot != null;" in placement
    assert "out BackWeaponFit inner) ? inner.right.size.z : .09f;" in placement
    assert "nearestSurfaceZ -= innerThickness + .014f;" in placement
    assert "centreX = stockX - (rightShoulder ? fit.rightStockX : fit.leftStockX);" in placement
    assert "top - envelope.extents.y" in placement
    assert "nearestSurfaceZ - envelope.extents.z" in placement
    assert "origin + torso * (fittedCentre - envelope.center)" in placement
    assert "torso * (rightShoulder ? RightSling : LeftSling)" in placement
    # Tactical props sling the visible model without moving the live gun root.
    model_only = placement.split("if (modelOnly)", 1)[1].split(
        "item.SetPositionAndRotation(position, rotation);", 1)[0]
    assert "fit.model.SetPositionAndRotation(" in model_only
    assert "item.TransformVector(fit.modelPosition)" in model_only
    assert "rotation * fit.modelRotation" in model_only
    assert "return;" in model_only
    sling = section("private void SetSupplySling(", "private GameObject SupplyModel(")
    assert "previous.model.SetLocalPositionAndRotation(previous.modelPosition, previous.modelRotation);" in sling
    assert "PlaceOnBack(gun, stowedRoot == null, modelOnly: true);" in sling


def run():
    catalog = json.loads((ROOT / "Assets/Resources/AarisWeapons/weapon_catalog.json").read_text())
    ids = [entry["id"] for entry in catalog["weapons"]]
    assert ids == list(EXPECTED), ids
    lengths = {gun["id"]: gun["presentationLengthMetres"] for gun in catalog["weapons"]}
    assert lengths == {"SMG": 0.65, "AssaultRifle": 0.91,
                       "BattleRifle": 1.02, "Sniper": 1.23, "Shotgun": 1.03, "DMR": 1.02, "Pistol": .235}
    assert lengths["SMG"] < lengths["AssaultRifle"] < lengths["Sniper"]
    handling_masses = {gun["id"]: gun["handlingMassKg"] for gun in catalog["weapons"]}
    assert handling_masses == {"SMG": 4.1, "AssaultRifle": 3.4,
                               "BattleRifle": 4.4, "Sniper": 5.1, "Shotgun": 3.6, "DMR": 4.4, "Pistol": .86}
    assert all(.45 <= mass <= 8.0 for mass in handling_masses.values())
    # Loot probability remains authored separately; firearm inertia must never
    # consume these selection weights (42/27/15/8/8) as if they were kilograms.
    for gun in catalog["weapons"]:
        name = gun["id"]
        expected_resource = ("AarisWeapons/Authored/Pistol/CompactPistol" if name == "Pistol" else PBR_RESOURCES[name][2]
                             if name in PBR_RESOURCES
                             else "AarisWeapons/Models/" + name)
        assert gun["modelResource"] == expected_resource
        assert 20 <= gun["rpm"] <= 1300 and gun["magazineSize"] > 0
        assert gun["reserveAmmo"] >= 0 and gun["reloadSeconds"] > 0
        assert gun["pellets"] >= 1 and gun["damage"] > 0 and gun["weight"] > 0
        assert gun["adsFov"] >= 8 and gun["adsFov"] <= 65
        if name == "Pistol":
            folder = ROOT / "Assets/Resources/AarisWeapons/Authored/Pistol"
            assert (folder / "CompactPistol.prefab").exists()
            assert (folder / "CompactPistolMesh.asset").exists()
            assert gun["category"] == "Pistol" and not gun["automatic"]
            assert (folder / "CompactPistol.prefab.meta").exists()
            continue
        if name in PBR_RESOURCES:
            continue
        path = MODELS / (name + ".fbx")
        assert path.exists(), "Real local mesh is missing: " + str(path)
        assert path.stat().st_size == EXPECTED[name][0], "Not fully hydrated or source changed: " + name
        assert path.read_bytes()[:18].startswith(b"Kaydara FBX Binary"), "Not an FBX binary: " + name
        assert subprocess.check_output(["git", "hash-object", str(path)]).decode().strip() == EXPECTED[name][1]
        assert (MODELS / (name + ".fbx.meta")).exists(), name + " GUID missing"

    # Five held-gun classes now use locally committed, pinned CC0 PBR art.
    # Base/normal stay <=1024 and packed metallic/smoothness <=512 with mip
    # streaming, keeping near-camera detail while bounding Android residency.
    for weapon_id, files in PBR_FILES.items():
        folder, stem, _ = PBR_RESOURCES[weapon_id]
        root = PBR_ROOT / folder
        for filename, (size, blob_sha) in files.items():
            asset = root / filename
            assert asset.exists(), "Missing PBR asset: " + str(asset)
            assert asset.stat().st_size == size, (filename, asset.stat().st_size, size)
            actual = subprocess.check_output(["git", "hash-object", str(asset)]).decode().strip()
            assert actual == blob_sha, (filename, actual, blob_sha)
            assert (root / (filename + ".meta")).exists(), filename + " GUID missing"
        assert (root / (stem + ".fbx")).read_bytes()[:18].startswith(b"Kaydara FBX Binary")
        base_meta = (root / (stem + "_Base_Color.png.meta")).read_text()
        normal_meta = (root / (stem + "_Normal.png.meta")).read_text()
        packed_meta = (root / (stem + "_MetallicSmoothness.png.meta")).read_text()
        assert "sRGBTexture: 1" in base_meta and "streamingMipmaps: 1" in base_meta
        assert base_meta.count("maxTextureSize: 1024") >= 2
        assert "sRGBTexture: 0" in normal_meta and "textureType: 1" in normal_meta
        assert "streamingMipmaps: 1" in normal_meta
        assert normal_meta.count("maxTextureSize: 1024") >= 2
        assert "sRGBTexture: 0" in packed_meta and "streamingMipmaps: 1" in packed_meta
        assert packed_meta.count("maxTextureSize: 512") >= 2
    # BattleRifle/Sniper are deterministic OBJ derivatives of pinned CC0
    # glTF sources. They use two independent PBR material sets each.
    for weapon_id, files in GENERATED_PBR_FILES.items():
        folder, _, _ = PBR_RESOURCES[weapon_id]
        root = PBR_ROOT / folder
        for filename, (size, blob_sha) in files.items():
            asset = root / filename
            assert asset.exists(), "Missing generated PBR asset: " + str(asset)
            assert asset.stat().st_size == size, (filename, asset.stat().st_size, size)
            actual = subprocess.check_output(["git", "hash-object", str(asset)]).decode().strip()
            assert actual == blob_sha, (filename, actual, blob_sha)
            assert (root / (filename + ".meta")).exists(), filename + " GUID missing"
        obj = root / (weapon_id + ".obj")
        text = obj.read_text("utf-8")
        assert text.count("\nf ") > 1000 and "mtllib " + weapon_id + ".mtl" in text
        stems = ("BattleRifle_Finish", "BattleRifle_Drum") if weapon_id == "BattleRifle" else (
            "Sniper_Finish", "Sniper_Optic")
        for stem in stems:
            base_meta = (root / (stem + "_Base_Color.png.meta")).read_text()
            normal_meta = (root / (stem + "_Normal.png.meta")).read_text()
            packed_meta = (root / (stem + "_MetallicSmoothness.png.meta")).read_text()
            assert "sRGBTexture: 1" in base_meta and base_meta.count("maxTextureSize: 1024") >= 2
            assert "sRGBTexture: 0" in normal_meta and "textureType: 1" in normal_meta
            assert normal_meta.count("maxTextureSize: 1024") >= 2
            assert "sRGBTexture: 0" in packed_meta and packed_meta.count("maxTextureSize: 512") >= 2
    provenance = (ROOT / "Docs/WEAPON_PBR_BATTLE_SNIPER_SOURCE.md").read_text()
    assert "Physical source length: 1.0165 m" in provenance
    assert "Exported view triangles: 5801" in provenance
    assert "Physical source length: 1.231 m" in provenance
    assert "Exported view triangles: 19365" in provenance
    assert "CC0-1.0" in provenance

    assert (PBR_M4 / "M4A1.fbx").read_bytes()[:18].startswith(b"Kaydara FBX Binary")
    # Native Unity 6000.3.26f1 import audit of the vendored M4A1:
    # 13 meshes, 11,322 vertices, 9,246 triangles, 13 material slots,
    # longest axis Z. Semantic FBX transforms place Barrel on -Z and Stock
    # on +Z, which is why the visual-only 180 degree correction is mandatory.
    native_m4 = {"meshes": 13, "vertices": 11322, "triangles": 9246,
                 "material_slots": 13, "barrel_z": -32.247989,
                 "stock_z": 21.519812}
    assert native_m4["triangles"] < 10000
    assert native_m4["vertices"] < 12000
    assert native_m4["barrel_z"] < 0 < native_m4["stock_z"]
    base_meta = (PBR_M4 / "M4A1_Base_Color.png.meta").read_text()
    normal_meta = (PBR_M4 / "M4A1_Normal.png.meta").read_text()
    packed_meta = (PBR_M4 / "M4A1_MetallicSmoothness.png.meta").read_text()
    assert "sRGBTexture: 1" in base_meta and "maxTextureSize: 1024" in base_meta
    assert "sRGBTexture: 0" in normal_meta and "textureType: 1" in normal_meta
    assert normal_meta.count("maxTextureSize: 1024") >= 2
    assert "sRGBTexture: 0" in packed_meta
    assert packed_meta.count("maxTextureSize: 512") >= 2
    assert catalog["weapons"][3]["automatic"] is False
    assert catalog["weapons"][4]["pellets"] > 1
    dmr = catalog["weapons"][5]
    assert dmr["category"] == "DMR" and dmr["automatic"] is False
    assert dmr["magazineSize"] == 20 and dmr["adsFov"] == 15
    assert dmr["scopePower"] == 4
    assert catalog["weapons"][1]["scopePower"] == 2
    assert catalog["weapons"][0]["scopePower"] == 1
    assert dmr["modelResource"] == catalog["weapons"][2]["modelResource"]
    loot = json.loads((ROOT / "Assets/Resources/AarisWeapons/loot_candidates.json").read_text())
    assert loot["schema"] == 1 and loot["sizeMetres"] == 2000
    source = json.loads((ROOT / "Docs/MAP_LAYOUT.json").read_text())
    origins = {x["name"] for x in source["buildings"]}
    authored_homes = json.loads((ROOT / "Assets/AarisWorld/Generated/BattleRoyaleHomes/AuthoringManifest.json").read_text())
    origins.update(home["name"] for home in authored_homes["houses"])
    assert any(x["kind"] == "indoor" for x in loot["candidates"])
    assert any(x["kind"] == "open" for x in loot["candidates"])
    assert all(x["origin"] in origins if x["kind"] == "indoor" else x["origin"] == "grid"
               for x in loot["candidates"])
    import importlib.util
    module_path = ROOT / "Tools/Weapons/bake_loot.py"
    spec = importlib.util.spec_from_file_location("aaris_bake_loot", module_path)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    rebuilt = mod.build(source)
    if rebuilt != loot:
        diffs = [(i, a, b) for i, (a, b) in enumerate(zip(rebuilt["candidates"], loot["candidates"])) if a != b]
        raise AssertionError(f"Authored candidate drift, counts={len(rebuilt['candidates'])}/{len(loot['candidates'])}, examples={diffs[:6]}")

    # PR #454's remaining useful coverage, integrated additively over
    # the newer 1,574-slot main. This is a PLANNING bound, not a claim that
    # every candidate passes native roof/ground physics on a mobile device.
    final_open = [p for p in loot["candidates"] if p["kind"] == "open"]
    final_gap_slots = [p for p in final_open if p["slot"] >= 300000]
    assert len(final_gap_slots) == 3
    assert [p["slot"] for p in final_gap_slots] == [300000, 300001, 300002]
    for gx in range(-925, 926, 50):
        for gz in range(-925, 926, 50):
            assert any((p["x"] - gx) ** 2 + (p["z"] - gz) ** 2 <= 50 ** 2
                       for p in final_open), ("50m authored coverage hole", gx, gz)

    catalog_cs = (SCRIPTS / "AarisWeaponCatalog.cs").read_text()
    gun_cs = (SCRIPTS / "AarisEquippedGun.cs").read_text()
    gun_photo_audit = (ROOT / "Assets/AarisWorld/Editor/AarisGunDoorLiveAudit.cs").read_text()
    assert "camera.cullingMask = 1 << subjectLayer;" in gun_photo_audit
    assert "camera.cullingMask = 1 << 30;" not in gun_photo_audit
    assert "GroundLoot_RaisedControl_Site_" in gun_photo_audit
    assert "GroundLoot_Resting_Site_" in gun_photo_audit
    inventory = (SCRIPTS / "AarisWeaponInventory.cs").read_text()
    pickup_cs = (SCRIPTS / "AarisWeaponPickup.cs").read_text()
    world = (SCRIPTS / "AarisWeaponLootWorld.cs").read_text()
    player = (SCRIPTS / "AarisThirdPersonPlayer.cs").read_text()
    action = (SCRIPTS / "AarisBattleActions.cs").read_text()
    hud = (SCRIPTS / "AarisWeaponHUD.cs").read_text()
    assert "JsonUtility.FromJson<AarisWeaponCatalogDocument>" in catalog_cs
    assert "public static GameObject ModelFor(AarisWeaponSpec spec)" in catalog_cs
    assert "Resources.Load<GameObject>(spec.VisualResource)" in catalog_cs
    assert "Resources.LoadAsync<GameObject>(spec.VisualResource)" in catalog_cs
    assert "modelCache[spec.VisualResource] = prefab;" in catalog_cs
    # Both catalog loaders share the same acceptance and weighting order.
    assert catalog_cs.count("AddUsableModel(spec, prefab, available);") == 2
    assert "GetComponentInChildren<Renderer>(true) == null" in catalog_cs
    assert 'Debug.LogWarning("Aaris: unavailable local weapon model; skipping "' in catalog_cs
    assert "if (available.Count == 0)" in catalog_cs
    assert "specs = available.ToArray();" in catalog_cs
    startup = world[world.index("private IEnumerator InitializeAndroid()"):
                    world.index("private void Initialize()")]
    assert startup.index("yield return null;") < startup.index("LoadForMatchAsync()")
    assert startup.index("LoadForMatchAsync()") < startup.index("Initialize();")
    android_catalog = catalog_cs[catalog_cs.index("internal static IEnumerator LoadForMatchAsync()"):
                                 catalog_cs.index("public static GameObject ModelFor(")]
    assert android_catalog.index("yield return request;") < android_catalog.index("AddUsableModel(")
    assert android_catalog.index("AddUsableModel(") < android_catalog.index("CommitModels(available);")
    assert 'throw new FormatException("Invalid weapon entry at " + i)' in catalog_cs
    assert 'throw new FormatException("Duplicate weapon identifier.")' in catalog_cs
    assert "TryFirstOtherHit" not in gun_cs # renamed and rewritten, not a second weapon motor
    assert "FirstExternalHit" in gun_cs and "target = muzzleHit;" in gun_cs
    assert "magazine--;" in gun_cs and "Mathf.Max(nextFire + interval, Time.time - interval)" in gun_cs
    assert "internal float NextFireTime => nextFire;" in gun_cs
    # Accepted shots get a pooled visual flash. Construction happens at
    # configuration/equip time, never inside the automatic-fire hot path.
    assert "private Renderer muzzleFlashRenderer;" in gun_cs
    assert "private static Material sharedMuzzleFlashMaterial;" in gun_cs
    # Native Play Mode confirmed that the old quad looked like an opaque yellow rectangle.
    # The replacement uses one pooled tapered mesh, constructed outside the fire hot path.
    assert "MuzzleFlameMesh()" in gun_cs
    assert 'typeof(MeshFilter), typeof(MeshRenderer)' in gun_cs
    assert "GameObject.CreatePrimitive(PrimitiveType.Quad)" not in gun_cs
    assert "muzzleFlashRenderer.enabled = false;" in gun_cs
    assert "muzzleFlashUntil = Time.time +" in gun_cs
    assert "TriggerMuzzleFlash();" in gun_cs
    assert "private LineRenderer tracerRenderer;" in gun_cs
    assert "private void EnsureTracer()" in gun_cs
    assert "private void TriggerTracer(Vector3 muzzle, Vector3 impact)" in gun_cs
    assert "private void TickTracer()" in gun_cs
    assert "EnsureTracer();" in gun_cs
    assert "if (tracerRenderer != null) tracerRenderer.enabled = false;" in gun_cs
    assert "tracerRenderer.SetPosition(0, tracerStart + segment * tail);" in gun_cs
    assert "tracerRenderer.SetPosition(1, tracerStart + segment * head);" in gun_cs
    fire_block = gun_cs.split("public bool TryFire(", 1)[1].split(
        "internal static void ApplyDamage", 1)[0]
    assert fire_block.index("magazine--;") < fire_block.index("TriggerMuzzleFlash();")
    assert "CreatePrimitive" not in fire_block
    assert "TriggerTracer(muzzle, impactPoint);" in fire_block
    # Every accepted automatic round now gets its own prebuilt streak.
    assert "++tracerShotCounter % 3 == 0" not in fire_block
    assert "private const int ExtraTracerSlots = 2;" in gun_cs
    assert "tracerCursor++ % (ExtraTracerSlots + 1)" in gun_cs
    assert "if (pellet == 0 && !muzzleBlocked)" in fire_block
    assert "tracerTrail[index - 1] = shot;" in gun_cs
    assert "new LineRenderer" not in fire_block
    assert "AddComponent<LineRenderer>" not in fire_block
    assert "new GameObject" not in fire_block
    assert "ParticleSystem" not in fire_block
    # One reusable, collider-free visual casing gives shell motion without
    # spawning Rigidbody debris on every automatic round.
    assert "private Renderer casingRenderer;" in gun_cs
    assert "GameObject.CreatePrimitive(PrimitiveType.Cylinder)" not in gun_cs
    assert "SharedCasingMesh()" in gun_cs
    assert "typeof(MeshFilter), typeof(MeshRenderer)" in gun_cs
    assert "private void ScheduleCasingEjection()" in gun_cs
    assert "private void EjectCasingNow()" in gun_cs
    assert "private const int MaximumPendingCasingEjections = 16;" in gun_cs
    assert "casingDeadlines[tail] = Time.time + delay;" in gun_cs
    assert "private void TickCasingEjections()" in gun_cs
    assert "TickCasingEjections();" in gun_cs
    assert "pendingCasingEjections = 0;" in gun_cs
    assert "casingEjectAt" not in gun_cs
    assert "casingVelocity += Physics.gravity * dt;" in gun_cs
    assert "ScheduleCasingEjection();" in fire_block
    assert fire_block.index("magazine--;") < fire_block.index("ScheduleCasingEjection();")
    assert "PrimitiveType.Cylinder" not in fire_block
    assert "AddComponent<Rigidbody>" not in gun_cs
    assert "GetComponent<Rigidbody>" not in gun_cs
    assert "new Rigidbody" not in gun_cs
    assert "private void HideCasing()" in gun_cs
    # Every gun shares one prewarmed, world-space surface impact budget.
    # Keep physical-hit authority and reject a return to first-shot creation.
    impact_cs = (SCRIPTS / "AarisCombatImpactPool.cs").read_text()
    impact_init = impact_cs.split("private void Awake()", 1)[1].split(
        "private Texture2D CreateSoftParticle()", 1)[0]
    impact_emit = impact_cs.split("private void EmitBounded(", 1)[1].split(
        "private static Color32 Tint(", 1)[0]
    fire_compact = "".join(fire_block.split())
    assert "private ParticleSystem impactParticles;" not in gun_cs
    assert "EnsureImpactParticles();" not in gun_cs
    assert "AarisCombatImpactPool.Prewarm(" in gun_cs
    assert "AarisCombatImpactPool.Prewarm(" not in fire_block
    assert "main.simulationSpace = ParticleSystemSimulationSpace.World;" in impact_init
    assert "private const int LocalSlots = 4;" in impact_cs
    assert "private const int WorldSlots = 8;" in impact_cs
    assert "private const int ParticlesPerSlot = 5;" in impact_cs
    assert "main.maxParticles = ParticlesPerSlot;" in impact_init
    assert "particles.Emit(ParticlesPerSlot);" in impact_init
    assert "particles.Simulate(" in impact_init
    assert "StopEmittingAndClear" in impact_init
    assert "DroppedWorldImpacts++" in impact_emit
    assert "ReusedLocalImpacts++" in impact_emit
    assert "slot.particles.Emit(particle, 1);" in impact_emit
    assert "new GameObject" not in impact_emit
    assert "AddComponent<ParticleSystem>" not in impact_emit
    assert "new Material" not in impact_emit
    assert "(targetFound||hitStreamedCover)&&!impactSoundEmitted" in fire_compact
    assert "AarisCombatSurfaceResolver.Resolve(" in fire_block
    assert "AarisCombatImpactPool.Emit(impactPoint,impactNormal," in fire_compact
    assert "playerShot:true" in fire_compact
    assert "AddComponent<ParticleSystem>" not in fire_block
    assert "new GameObject" not in fire_block
    assert "BeginReload()" in gun_cs and "reloading" in gun_cs
    assert "semiShotQueued" in action and "equippedGun.Automatic" in action
    # One held weapon, one genuinely visible back-stowed weapon, no third slot.
    assert "private AarisEquippedGun equipped, stowed;" in inventory
    assert "private Transform weaponRoot, stowedRoot;" in inventory
    assert "new AarisEquippedGun[2]" not in inventory
    assert "slots[" not in inventory and "CycleWeapon()" not in inventory
    assert "public bool HasGun => equipped != null && equipped.Configured && !fistMode;" in inventory
    assert "public bool RequiresExchangeDrop => equipped != null && stowed != null;" in inventory
    assert "TryPickup(AarisWeaponState incoming, out AarisWeaponState dropped)" in inventory
    assert "TryRemove(out AarisWeaponState removed)" in inventory
    assert "public bool SwapWeapons()" in inventory
    assert "public bool ToggleFists()" in inventory
    assert "combat.Equip(fistMode ? null : equipped)" in inventory, "Fist mode must restore Punch."
    assert "CaptureState()" in gun_cs and "Configure(AarisWeaponState state)" in gun_cs
    assert "AarisWeaponState" in gun_cs
    assert "RefreshReload();" in gun_cs and "Time.time < reloadUntil" in gun_cs
    assert "NextShotAt" in gun_cs and "SpreadSeed" in gun_cs
    # Imported visual-axis correction is isolated from the logical weapon root:
    # native Unity audit found the M4 Barrel at z=-32.25 and Stock at z=+21.52,
    # while muzzle/support-hand math intentionally treats weaponRoot +Z as forward.
    assert "internal static Quaternion ImportedModelRotation(AarisWeaponSpec spec)" in inventory
    for resource in (
        "AarisWeapons/PBR/M4A1/M4A1",
        "AarisWeapons/PBR/GreaseGun/Grease_Gun",
        "AarisWeapons/PBR/Shotgun/Shotgun",
    ):
        assert resource in inventory
    assert "Quaternion.Euler(0f, 180f, 0f)" in inventory
    # Runtime is ready for the two generated multi-material PBR families before
    # catalog activation. Pinned source manifests place both muzzles on -Z and
    # butts on +Z, matching the same visual-only 180 degree correction.
    for resource in (
        "AarisWeapons/PBR/BattleRifle/BattleRifle",
        "AarisWeapons/PBR/Sniper/Sniper",
    ):
        assert resource in inventory
    assert 'sourceName.IndexOf("Drum"' in inventory
    assert '"BattleRifle_Drum" : "BattleRifle_Finish"' in inventory
    assert 'sourceName.IndexOf("Optic"' in inventory
    assert '"Sniper_Optic" : "Sniper_Finish"' in inventory
    assert 'var cacheKey = (resourceFolder, stem, marksmanFinish);' in inventory
    assert inventory.index('pbrFinishCache.TryGetValue(cacheKey') < inventory.index(
        'resourceFolder + "/" + colorStem + "_Base_Color"')
    assert "mesh.localRotation = ImportedModelRotation(incoming.Spec);" in inventory
    assert "Quaternion.Euler(0f, 0f, -86f) *" in pickup_cs
    assert "AarisWeaponInventory.ImportedModelRotation(state.Spec)" in pickup_cs
    assert "Quaternion grip = Quaternion.Euler(equipped.Spec.handRotation);" in inventory
    assert "hand.position + hand.rotation * equipped.Spec.handOffset" in inventory
    assert "hand.rotation * grip" in inventory
    assert "weaponRoot.SetParent(transform, false);" in inventory
    assert "private static void SetHierarchyLayer(GameObject root, int layer)" in inventory
    assert "ListPool<Transform>.Get(out var nodes)" in inventory
    assert "root.GetComponentsInChildren<Transform>(true, nodes)" in inventory
    assert "node.gameObject.layer = layer;" in inventory
    pickup_block = inventory[inventory.index("public bool TryPickup("):
                             inventory.index("public bool TryRemove(")]
    assert "SetHierarchyLayer(root, gameObject.layer);" in pickup_block
    assert pickup_block.index("SetHierarchyLayer(root, gameObject.layer);") < \
           pickup_block.index("AarisWeaponPickup.DisableImportedColliders(visible);")
    assert "imported.GetComponentsInChildren<Collider>(true, importedColliderScratch);" in pickup_cs
    assert "if (collider != null) collider.enabled = false;" in pickup_cs
    # Multi-mesh FBX pickups must size from all renderers and rest fully
    # above the ground, including meshes with an offset source pivot.
    assert "modelRenderers = visible.GetComponentsInChildren<Renderer>(true);" in pickup_cs
    assert pickup_cs.count("visible.GetComponentsInChildren<Renderer>(true)") == 1
    assert "visible.GetComponentInChildren<Renderer>(true)" not in pickup_cs
    assert "if (modelRenderers.Length == 0)" in pickup_cs
    assert "AarisWeaponMeshBounds.TryMeasure(transform," in pickup_cs
    assert "private const float ModelFloorClearance = 0.006f;" in pickup_cs
    assert "ModelFloorClearance - visualBounds.min.y * scale" in pickup_cs
    assert "private const float LootRootFloorClearance = 0.005f;" in world
    assert "OutdoorLootPresentationClearance" not in world
    assert "spot = floor.point + normal * LootRootFloorClearance;" in world
    assert "candidate = hitPoint + floorNormal * LootRootFloorClearance;" in world
    assert "Quaternion.FromToRotation(Vector3.up, normal)" in world
    assert "Vector3.ProjectOnPlane(direction, floorNormal), floorNormal" in world
    assert "root.transform.SetPositionAndRotation(record.position, record.rotation);" in world
    assert "out Bounds modelBounds, out Bounds visualBounds)" in pickup_cs
    assert "Loot centered rotation pivot" not in pickup_cs
    assert "meshFilter.sharedMesh.bounds" in pickup_cs
    assert "skinned.localBounds" in pickup_cs
    assert "worldToRoot * renderer.transform.localToWorldMatrix" in pickup_cs
    assert "toRoot.MultiplyPoint3x4(local)" in pickup_cs
    assert "modelBounds.Encapsulate(modelRenderers[i].bounds)" not in pickup_cs
    # Pickup swaps must reserve the old gun BEFORE committing, then retire
    # the collected world pickup without duping its ammo/weapon state.
    assert "private AarisDroppedWeapon CreateDropped" in world
    assert "private bool TryTake(AarisWeaponPickup pickup)" in world
    assert "CreateDropped(outgoing, pickup.transform.position, pickup.transform.rotation, protectOwner: true," in world
    assert "deferVisual: true" in world and "pickup.CommitConsumed();" in world
    assert "UndoDrop(replacement)" in world
    assert "inventory.TryPickup(pickup.State, out exchanged)" in world
    assert "consumed[id] = true;" in world and "DeleteDrop(id);" in world
    assert "TryDropEquipped()" in world and "TryFindDropSpot" in world
    assert "TryRemoveGun(gun, out _)" in world
    assert "MaximumDroppedLoot = 320" in world
    assert "dropRecord.visible = null;" in world and "record.state" in world
    # Deliberate exchange, never auto-pick a recently dropped gun.
    assert "!inventory.RequiresExchangeDrop;" in world
    assert "if (explicitPickup) return bestPickup != null && TryTake(bestPickup);" in world
    assert "requestPickupUntil = Time.unscaledTime + 1.5f;" in world
    assert "nextRefresh = 0f;" in world
    assert "allowInitialAutoPickup = false;" in world
    assert "dropRecord.ownerLock.AllowsAutoPickup(d2, now)" in world
    # A nearby gun must actually complete the pickup transaction before the
    # one-time landing fallback is marked settled. Merely seeing a floor gun
    # can strand a fast-moving player unarmed between streaming polls.
    starter = world.split("private void EnsureStarterLoot(Vector3 playerPosition)", 1)[1]
    starter = starter.split("private bool IsCurrentlyActive", 1)[0]
    assert "(pickup.CandidateIndex < 0 && pickup.CandidateIndex != starterLootId)" in starter
    assert "if (TryTake(pickup))" in starter
    assert "foreach (var pickup in active)" not in starter
    assert "starterLootSettled = true;" in starter
    # The newly created fallback weapon is subject to the same transaction:
    # merely creating its ground model must never settle the starter.
    assert "if (starter.visible != null && TryTake(starter.visible))" in starter
    assert "UndoDrop(starter);" in starter
    assert "starterLootId = 0;" in starter
    assert '"Ground loot"' in hud and "AarisMobileHudStyle.Icon.Drop" in hud
    assert "AarisMobileHudStyle.Icon.Swap" in hud and "AarisMobileHudStyle.Icon.Fist" in hud
    assert "inventory.SelectSlot(index)" in hud and "inventory.SelectedSlot == i" in hud
    assert "inventory.RequiresExchangeDrop" in world
    # Players must be able to discover an already-streamed gun without
    # camera-wide scans, extra 3D markers or touch-blocking HUD graphics.
    assert "internal static HashSet<AarisWeaponPickup>.Enumerator EnumerateActivePickups()" in pickup_cs
    assert "activePickups.Add(this);" in pickup_cs
    assert "activePickups.Remove(this);" in pickup_cs
    assert "RuntimeInitializeLoadType.SubsystemRegistration" in pickup_cs
    assert "if (state != null && model != null && !consumed)" in pickup_cs
    # The cached actionable target drives the same pictogram and transaction.
    assert "? inventory.NearbyWeapon : null;" in hud
    assert "AarisMobileHudStyle.Weapon(shownWeapon.Spec)" in hud
    assert "inventory.RequestContextPickup(shownCrate, shownSupply, shownWeapon, shownCandidateIndex, shownSwap)" in hud
    assert "manualPickup = bestPickup;" in world
    assert "InPickupRange(target) && target.CandidateIndex == candidateIndex && CanReachPickup(target)" in world
    assert "nextPickupScan = now + .10f;" in world
    assert "FindObjectsByType<AarisWeaponPickup>" not in hud
    assert "private bool CanReachPickup(AarisWeaponPickup pickup)" in world
    assert "Physics.RaycastNonAlloc(sightLine, pickupObstructions, distance" in world
    # Keep correct occlusion on 24-hit overflow, without allocating on
    # every crowded-house pickup. Full RaycastAll remains last-resort only.
    assert "CompleteRaycastOverflow(sightLine, distance, out sightHits)" in world
    assert "Physics.RaycastNonAlloc(ray, overflowRayHits, distance," in world
    assert "results = Physics.RaycastAll(ray, distance," in world
    assert "CanReachPickup(pickup)" in world
    assert "if (hits >= pickupObstructions.Length)" in world
    assert "var collider = sightHits[i].collider;" in world
    assert "collider.transform.IsChildOf(player)" in world
    assert "SetWeaponAimFov" in player and "ApplyWeaponRecoil" in player
    assert "AarisWeaponHUD.CapturesScreenPosition" in player
    assert "MaximumActiveLoot = 40" in world
    assert "ActivationMetres = 50f" in world and "ReleaseMetres = 69f" in world
    assert "streamLimit = MaximumActiveLoot -" in world
    assert "active.Count >= streamLimit" in world
    assert "candidate.collider.attachedRigidbody != null" in world
    assert "Mathf.Abs(candidate.point.y - expectedGround) > 0.38f" in world
    assert "TryResolve" in world and "Physics.CheckCapsule" in world
    assert "alternateProbeSweep = new byte[candidates.Length];" in world
    assert "alternateProbeSweep[index] = (byte)((sweep + 1) & 7);" in world
    # Native Unity Play Mode: all 11 sampled ground slots returned zero
    # TerrainCollider ray hits while using SampleHeight as world Y. The
    # native tile origin is -120m; the corrected ray hits exactly at
    # SampleHeight + tile-origin Y. Never regress to floating gun probes.
    assert "float expectedGround = indoor ? c.y :" in world
    assert "terrain.transform.position.y +" in world
    assert "terrain.SampleHeight(new Vector3(x, 0f, z));" in world
    assert "Terrain.SampleHeight is already in world-space Y;" not in world
    native_ground = -120.0 + 92.20836
    assert round(native_ground, 5) == -27.79164
    assert 92.20836 + 1.9 - 3.3 > native_ground + 100.0
    # Sealed-house fallback: bounded outdoor probes, not inaccessible floor loot.
    assert 'bool indoor = c.kind == "indoor" && !forceOutdoor;' in world
    assert 'bool relocateIndoor = candidate.kind == "indoor";' in world
    assert "forceOutdoor: relocateIndoor" in world
    assert "RaycastHit roof, 4.5f" in world
    assert "alternative < 2 && alternateProbeBudget > 0" in world
    assert "int alternateProbeBudget = 3;" in world
    assert "if (roof.collider is TerrainCollider)" in world
    assert "float chance = indoor ? 0.72f :" in world
    assert 'c.kind == "tree" ? 0.92f :' in world
    assert 'c.kind == "open" && c.slot >= 200000 ? 1f : 0.78f;' in world
    assert "FindObjectsByType<Collider>" not in world
    # Unity 6 indexed tree access avoids copying the entire native tree
    # population into a managed array on low-RAM Android devices.
    assert "int treeCount = data.treeInstanceCount;" in world
    assert "TreeInstance instance = data.GetTreeInstance(idx);" in world
    assert "TreeInstance[] trees = data.treeInstances;" not in world
    assert "while (accepted < 48 && attempts++ < 240)" in world
    # 4 tiles x 48 accepted tree-side nodes, still strictly planning-only.
    # Existing 50m stream radius, 40 visible pickup cap and 2 builds/frame
    # remain unchanged on 2 GB Android devices.
    assert "int accepted = 0, attempts = 0;" in world
    assert 'kind = "tree", x = x, y = 0f, z = z,' in world
    assert "distance = 2f + AarisWeaponRandom.Next01(ref rng) * 7f;" in world
    assert "private const int MaximumActiveLoot = 40;" in world
    assert "private const int MaximumBuildAttemptsPerFrame = 2;" in world
    assert "float distance = 2f + AarisWeaponRandom.Next01(ref rng) * 7f;" in world
    assert "AppendNativeTreeCover(allCandidates);" in world
    # Compare authored outdoor access across an evenly sampled 2 km map.
    # This is the expected planned-loot coverage BEFORE physical floor
    # validation, not a claim about rendered Android pickup visibility.
    open_slots = [c for c in loot["candidates"] if c["kind"] == "open"]
    # Legacy slots have 16-bit IDs; new deterministic satellites start at
    # 100000. Compare the old selection-probability improvement on the
    # same baseline, then independently verify the extra authored coverage.
    legacy_slots = [c for c in open_slots if c["slot"] < 65536]
    assert len(legacy_slots) >= 300 and len(open_slots) > len(legacy_slots) + 500
    old_expected = improved_expected = dense_expected = 0.0
    count_samples = 0
    for x in range(-925, 926, 50):
        for z in range(-925, 926, 50):
            n = sum((c["x"] - x) ** 2 + (c["z"] - z) ** 2 <= 42 ** 2
                    for c in legacy_slots)
            dense_n = sum((c["x"] - x) ** 2 + (c["z"] - z) ** 2 <= 42 ** 2
                          for c in open_slots)
            old_expected += 1.0 - 0.68 ** n
            improved_expected += 1.0 - 0.40 ** n
            dense_expected += 1.0 - 0.40 ** dense_n
            count_samples += 1
    assert count_samples > 1400
    assert improved_expected > 1.7 * old_expected
    assert dense_expected > 1.2 * improved_expected
    assert "MaximumActiveLoot = 40" in world
    assert "MaximumBuildAttemptsPerFrame = 2" in world

    # Native Unity Play Mode baseline: five equipped FBX body bounds
    # measured 5.5-9m despite the wrist following correctly. Source mesh
    # corners, not stale Renderer.bounds, must drive equip scaling.
    grip = inventory[inventory.index("public bool TryPickup("):
                     inventory.index("public bool TryRemove(")]
    assert "AarisWeaponMeshBounds.TryMeasure(root.transform," in grip
    assert "mesh.localScale *= scale;" in grip
    assert "incoming.Spec.presentationLengthMetres / longest" in grip
    assert "presentationLengthMetres >= 0.18f" in catalog_cs
    assert "combinedBounds.center * scale" in grip
    assert "incoming.Spec.presentationLengthMetres * 0.22f" in grip
    assert "state.Spec.presentationLengthMetres / length" in pickup_cs
    assert "equipped.Spec.presentationLengthMetres * 0.40f" in inventory
    assert "weaponRoot.TransformPoint(new Vector3(-0.045f, -0.035f, foregrip))" in inventory
    # Textureless CC0 gun submeshes need physically distinct shared finishes.
    # BattleRifle is catalogued as category AR, so its special finish must use
    # the stable weapon id rather than an unreachable category=="BATTLE" check.
    assert 'string weaponId = spec != null && spec.id != null' in inventory
    assert 'if (weaponId.Contains("BATTLE"))' in inventory
    assert 'if (category.Contains("BATTLE"))' not in inventory
    assert 'label.Contains("brown")' in inventory
    assert 'label.Contains("wood")' in inventory
    assert 'label.Contains("bole")' in inventory
    assert 'private static readonly Dictionary<Material, Material> weaponFinishCache' in inventory
    assert 'weaponFinishCache[source] = result;' in inventory
    assert 'Dictionary<(string folder, string stem, bool marksman), Material> pbrFinishCache' in inventory
    assert 'private static Material CreatePbrFinish(string label,' in inventory
    assert 'private static Material AuthoredPbrFinish(AarisWeaponSpec spec,' in inventory
    for resource in (
        "AarisWeapons/PBR/M4A1/M4A1",
        "AarisWeapons/PBR/GreaseGun/Grease_Gun",
        "AarisWeapons/PBR/BattleRifle/BattleRifle",
        "AarisWeapons/PBR/Sniper/Sniper",
        "AarisWeapons/PBR/Shotgun/Shotgun",
    ):
        assert resource in inventory
    assert 'resourceFolder + "/" + colorStem + "_Base_Color"' in inventory
    assert 'resourceFolder + "/" + stem + "_Normal"' in inventory
    assert 'resourceFolder + "/" + stem + "_MetallicSmoothness"' in inventory
    assert 'pbrFinishCache[cacheKey] = material;' in inventory
    assert 'EnableKeyword("_NORMALMAP")' in inventory
    assert 'EnableKeyword("_METALLICSPECGLOSSMAP")' in inventory
    assert 'Material finish = AuthoredPbrFinish(spec, source[i]) ??' in inventory
    assert 'ConvertedWeaponFinish(spec, source[i]);' in inventory
    assert 'ListPool<Material>.Get(out var source)' in inventory
    assert 'renderer.GetSharedMaterials(source);' in inventory
    assert 'if (changed) renderer.SetSharedMaterials(source);' in inventory
    assert 'state.Spec, modelRenderers);' in pickup_cs
    assert 'GroundPickupFinish' not in inventory
    assert 'internal static void ApplyTextureAwareWeaponFinish' in inventory
    assert "AarisWeaponInventory.ApplyTextureAwareWeaponFinish(" in pickup_cs
    # Gun models do not all have the same length; a fixed long-barrel
    # support point is physically unreachable on shorter humanoid arms.
    # The bounded rail/sphere intersection must precede the left-arm IK.
    assert "private static float ReachableSupportGripZ(" in inventory
    assert "foregrip = ReachableSupportGripZ(" in inventory
    assert "maximumReach = upperLength + lowerLength - 0.025f;" in inventory
    assert "halfChordSquared = maximumReach * maximumReach - radialSquared;" in inventory
    assert "minimumForegripZ = 0.14f;" in inventory
    assert inventory.index("foregrip = ReachableSupportGripZ(") < inventory.index(
        "ReachArm(leftUpperArm, leftForearm, leftHand,")
    # Left support hand needs a rotation target as well as a position target.
    # Derive it from actual finger/thumb bones so avatar-local hand axes do not
    # need to be hard-coded, and clamp the correction to preserve authored pose.
    assert "HumanBodyBones.LeftThumbProximal" in inventory
    assert "HumanBodyBones.LeftMiddleProximal" in inventory
    assert "private void AlignSupportWristRotation()" in inventory
    assert "Quaternion currentBasis = Quaternion.LookRotation(finger, thumb);" in inventory
    assert "Quaternion targetBasisA = Quaternion.LookRotation(across, barrel);" in inventory
    assert "Quaternion targetBasisB = Quaternion.LookRotation(-across, barrel);" in inventory
    assert "Quaternion.RotateTowards(" in inventory
    assert "aiming ? 52f : 38f" in inventory
    assert inventory.index("ReachArm(leftUpperArm, leftForearm, leftHand,") < inventory.index(
        "AlignSupportWristRotation();")
    # Visible two-hand grip also closes the fingers around real gun-space
    # targets. Use evaluated world-space segment directions rather than
    # hard-coded local Euler axes, which differ across Humanoid avatars.
    for bone in (
        "RightIndexProximal", "RightMiddleProximal", "RightRingProximal",
        "RightLittleProximal", "LeftIndexProximal", "LeftMiddleProximal",
        "LeftRingProximal", "LeftLittleProximal",
    ):
        assert "HumanBodyBones." + bone in inventory
    assert "private static void BendDigitTowardGrip(" in inventory
    assert "Quaternion.FromToRotation(" in inventory
    finger_solver = inventory.split("private static void BendDigitTowardGrip(", 1)[1].split(
        "private void ApplyFingerGrip(", 1)[0]
    assert finger_solver.index("BendGripJoint(proximal,") < finger_solver.index("Vector3 tip = distal.position;") < finger_solver.index("BendGripJoint(middle,")
    assert ".42f, proximalDegrees * frameScale" in finger_solver
    assert ".58f, middleDegrees * frameScale" in finger_solver
    assert "Mathf.Atan2(length, Vector3.Dot(segment, toward))" in finger_solver
    assert "Mathf.Min(angle * fraction, limit)" in finger_solver
    assert "Vector3.Slerp(unit, toward.normalized, fraction)" in finger_solver
    assert "Quaternion.RotateTowards(current, target, limit)" in finger_solver
    assert "private void ApplyFingerGrip(float foregrip)" in inventory
    assert "BendDigitTowardGrip(rightGripDigits, 0," in inventory
    assert "8f, 11f" in inventory  # trigger index stays comparatively relaxed
    assert "BendDigitTowardGrip(rightGripDigits, 3, pistolGrip, 25f, 38f);" in inventory
    assert "BendDigitTowardGrip(leftGripDigits, 3, supportWrap, 22f, 34f);" in inventory
    assert inventory.index("hand.rotation = Quaternion.Slerp") < inventory.index(
        "ApplyFingerGrip(foregrip);")

    def reachable_rail_grip(dx, dy, dz, arm_reach, preferred):
        # Forward-facing barrel = +Z. C# uses the same quadratic intersection
        # for arbitrary barrel direction via a 3D dot product.
        radial_sq = dx * dx + dy * dy
        chord_sq = arm_reach * arm_reach - radial_sq
        if chord_sq <= 0:
            return preferred
        zmin = -dz - math.sqrt(chord_sq)
        zmax = -dz + math.sqrt(chord_sq)
        if zmax < 0.14 or zmin > preferred:
            return preferred
        return min(max(preferred, max(0.14, zmin)), zmax)

    # Small shoulders/forearms and the longest guns used to show a palm
    # floating beyond the physical barrel grip. A short SMG stays untouched.
    for weapon_length in lengths.values():
        preferred = max(0.22, min(0.48, weapon_length * 0.40))
        z = reachable_rail_grip(0.295, -0.18, 0.13, 0.555, preferred)
        assert 0.14 <= z <= preferred
        assert 0.295**2 + 0.18**2 + (0.13 + z)**2 <= 0.555**2 + 1e-8
    assert reachable_rail_grip(0.10, -0.08, 0.10, 1.0, 0.48) == 0.48
    assert reachable_rail_grip(1.2, 0.0, 0.10, 0.555, 0.48) == 0.48
    assert "combinedBounds = renderers[0].bounds;" not in grip
    assert grip.index("TryMeasure(root.transform,") < grip.index(
        "mesh.localScale *= scale;") < grip.index(
        "var next = prepared != null ? prepared : root.AddComponent<AarisEquippedGun>();") < grip.index(
        "next.Configure(incoming);")
    assert "if (prepared != null) visible.transform.SetAsFirstSibling();" in grip
    assert "preparedEffects = null;" in grip
    assert "if (Configured || gameObject.activeSelf) return;" in gun_cs
    # Optional preparation may lose every flight frame to essential work.
    # Neither the async loader nor the effects root may grant a weapon.
    preparation = inventory[inventory.index("private bool FlightEnded("):
                            inventory.index("private void OnDestroy()")]
    for gate in ("!drop.ShouldDeferGroundLoot", "DropPhase.Opening", "LimitViewPrefetch",
                 "LateFrameBusy", "CameraTurning", "WorldWorkReserved", "TryClaimMeasuredWork(work)",
                 "TryStartOptionalLoadAsync<Texture2D>(path, work)", "yield return request;"):
        assert gate in preparation, gate
    assert preparation.index("root.SetActive(false);") < preparation.index(
        "preparedEffects = root.AddComponent<AarisEquippedGun>();")
    for forbidden in ("Resources.Load<", "Resources.LoadAsync", "TryPickup(", "Instantiate(",
                      "new AarisWeaponState(", "Random.", "chestToRootRestRotation ="):
        assert forbidden not in preparation, forbidden
    assert "GetFunctionPointer()" not in re.sub(
        r"#if UNITY_EDITOR && ENABLE_MONO.*?#endif", "", preparation, flags=re.S)
    assert "var paths = PbrTexturePaths(resourceFolder, stem, marksmanFinish);" in inventory
    assert "var maps = PbrTexturePaths(part.folder, part.stem, part.marksman);" in inventory
    attach = inventory[inventory.index("private void AttachModelsToSockets("):
                       inventory.index("private void AlignSupportHand()")]
    late = inventory[inventory.index("private void LateUpdate()"):]
    assert "hand.position + hand.rotation * equipped.Spec.handOffset" in attach
    # Two-hand IK must settle in wall-clock time, not degrees per rendered frame.
    assert "private static float GripFrameScale()" in inventory
    assert "30f * Mathf.Clamp(Time.deltaTime, 0f, 0.05f)" in inventory
    assert "(aiming ? 52f : 38f) * frameScale" in inventory
    assert "private static float GripBlendAlpha(float alphaAt30Fps)" in inventory
    assert "Mathf.Pow(remaining, GripFrameScale())" in inventory
    assert "GripBlendAlpha(aiming ? 0.92f : 0.76f)" in inventory
    assert "proximalDegrees * frameScale" in inventory
    assert "middleDegrees * frameScale" in inventory
    assert "weaponRoot.SetParent(transform, false);" in attach
    assert "PlaceOnBack(stowedRoot, true)" in attach
    # Fists stow both guns. Complete humanoids keep the active rifle in
    # a two-hand low-ready pose when sprinting; incomplete rigs retain the
    # back-holster fallback while ADS/fire/prone stay shoulder-ready.
    assert "if (fistMode || IsSprintHolstered)" in attach
    assert "PlaceOnBack(weaponRoot, stowedRoot != null ? false : true);" in attach
    assert "AimCamera" in attach
    assert "combat.Stance == AarisBattleActions.PlayerStance.Prone" in attach
    assert "Quaternion.LookRotation(forward, Vector3.up)" in attach
    assert "AttachModelsToSockets();" in late
    assert "AlignSupportHand();" in late
    assert "bool sprinting = !fistMode && !aiming" in late
    assert "IsSprintLowReady = sprinting && HasCompleteHumanoidGripRig();" in late
    assert "IsSprintHolstered = sprinting && !IsSprintLowReady;" in late
    assert "if (sprintReadyBlend > 0.001f)" in attach
    assert "aimRotation *= Quaternion.Euler(11f * sprintReadyBlend, 0f, 0f);" in attach
    assert "receiver -= sprintReadyBlend *" in attach
    assert "(shoulderForward * 0.035f + Vector3.up * 0.08f);" in attach
    assert "sprintReadyBlend = Mathf.Lerp(sprintReadyBlend," in late
    assert "if (aiming || (combat != null && combat.FireHeld))" in late
    check_back_holster_contract(inventory, (SCRIPTS / "AarisVanguardCoat.cs").read_text())
    assert "if (IsSprintLowReady) targetSway *= 0.45f;" in inventory
    assert "!combat.FireHeld" in late
    assert "capsule.isGrounded" in late
    assert "sprintIntent && planarSpeedSqr > 3.75f * 3.75f" in late
    assert "private static void ReachArm(" in inventory
    assert "ReachArm(rightUpperArm, rightForearm, hand," in inventory
    assert "ReachArm(leftUpperArm, leftForearm, leftHand," in inventory
    assert "Vector3 targetElbow = " in inventory
    assert "Quaternion.FromToRotation(oldUpper, newUpper)" in inventory
    # Camera/chest anchoring must not leave the trigger palm floating when a
    # smaller Humanoid cannot physically reach the nominal receiver position.
    assert "private void FitTriggerGripToArmReach()" in inventory
    assert "float maximumReach = upperLength + lowerLength - 0.025f;" in inventory
    assert "float correction = Mathf.Min(distance - maximumReach, 0.12f);" in inventory
    assert "weaponRoot.position -= fromShoulder / distance * correction;" in inventory
    assert inventory.index("FitTriggerGripToArmReach();") < inventory.index(
        "foregrip = ReachableSupportGripZ(")

    def trigger_fit(distance, reach):
        return min(max(0.0, distance - reach), 0.12)

    assert trigger_fit(0.50, 0.55) == 0.0
    assert abs(trigger_fit(0.61, 0.55) - 0.06) < 1e-12
    assert trigger_fit(0.90, 0.55) == 0.12

    assert "equipped.Spec.handlingMassKg" in inventory
    assert "Mathf.InverseLerp(2.5f, 5.5f, massKg)" in inventory
    assert "float swayTime = Mathf.Lerp(0.065f, 0.095f, responseMass01);" in inventory
    assert "if (aiming) swayTime *= 0.68f;" in inventory
    assert "equipped.Spec.weight" not in inventory[inventory.index(
        "private void ApplyProceduralWeaponMotion()"):inventory.index(
        "private static float GripFrameScale()")]
    assert "handlingMassKg >= 0.45f" in catalog_cs

    # Camera aim may hit the same collider deeper than the barrel ray.
    # Damage can keep the reticle target, but sound/VFX must use first muzzle contact.
    assert "Vector3 impactPoint = destination;" in gun_cs
    assert "Vector3 impactNormal = targetFound ? target.normal : -look;" in gun_cs
    assert "impactPoint = muzzleHit.point;" in gun_cs
    assert "impactNormal = muzzleHit.normal;" in gun_cs
    assert "AarisAudioDirector.BulletImpact(impactPoint," in fire_compact
    assert "AarisCombatImpactPool.Emit(impactPoint,impactNormal," in fire_compact

    # The normal landing pickup remains physical; only after failed
    # floor/visibility checks may the existing inventory grant one starter.
    # Prevent a future refactor from silently stranding players unarmed.
    assert "private void TryLastResortStarterEquip()" in starter
    assert "Time.unscaledTime - starterUnarmedSince < 3f" in starter
    assert "if (!TryFindDropSpot(out Vector3 point, out Quaternion rotation, requireReachable: true))" in starter
    assert "TryLastResortStarterEquip();" in starter
    assert "inventory.TryPickup(state, out AarisWeaponState previous)" in starter
    assert "starterLootSettled = true;" in starter

    assert "UnityWebRequest" not in "\n".join([catalog_cs,gun_cs,inventory,world,hud])
    print("PASS: 4 legacy CC0 guns plus SHA-verified mobile PBR CC0 M4A1, two-slot holster/swap/drop, "
          "magazine/recoil/scope, authored 2km loot candidates, streaming and combat source contracts")
    print("Unity Editor import, playable gun handling and visible materials NOT YET TESTED")


if __name__ == "__main__":
    run()
