"""Read current scene colliders/routes and append missing three-slot home packs.

This is offline authoring data, not a substitute for Unity's nearby floor, roof,
clearance and pickup-reachability checks. No scenes, colliders or routes are edited.
"""
import json
import math
from pathlib import Path
import re

MANIFEST = "Assets/AarisWorld/Generated/BattleRoyaleHomes/AuthoringManifest.json"
MAIN_SCENE = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity"
TRAVERSAL_META = "Assets/AarisWorld/Scripts/AarisArchitecturalTraversal.cs.meta"
STAGE_META = "Assets/AarisWorld/Scripts/AarisChunkVisualStage.cs.meta"


def _blocks(text):
    headers = list(re.finditer(r"^--- !u!(\d+) &(-?\d+)[^\n]*\n", text, re.M))
    return {int(header[2]): (int(header[1]), text[header.end():
            headers[i + 1].start() if i + 1 < len(headers) else len(text)])
            for i, header in enumerate(headers)}


def _file_id(body, field):
    match = re.search(r"\b" + re.escape(field) + r": \{fileID: (-?\d+)", body)
    if match is None:
        raise ValueError("Missing serialized reference: " + field)
    return int(match[1])


def _vector(body, field):
    match = re.search(r"\b" + re.escape(field) + r": \{([^}]+)\}", body)
    if match is None:
        raise ValueError("Missing serialized vector: " + field)
    result = {key: float(value) for key, value in
              re.findall(r"([xyzw]): ([-+\d.eE]+)", match[1])}
    if not all(math.isfinite(value) for value in result.values()):
        raise ValueError("Nonfinite serialized vector: " + field)
    return result


def _rotate(point, quaternion):
    x, y, z = point
    qx, qy, qz, qw = (quaternion[key] for key in "xyzw")
    if not .999 < qx*qx + qy*qy + qz*qz + qw*qw < 1.001:
        raise ValueError("Invalid serialized rotation")
    tx, ty, tz = 2*(qy*z-qz*y), 2*(qz*x-qx*z), 2*(qx*y-qy*x)
    return (x+qw*tx+qy*tz-qz*ty, y+qw*ty+qz*tx-qx*tz,
            z+qw*tz+qx*ty-qy*tx)


def _world_point(point, transform_id, objects, require_active=False):
    visited = set()
    while transform_id:
        if transform_id in visited or len(visited) >= 64:
            raise ValueError("Cyclic/deep transform hierarchy")
        visited.add(transform_id)
        kind, body = objects[transform_id]
        if kind != 4:
            raise ValueError("Reference is not a Transform")
        if require_active and "  m_IsActive: 1\n" not in objects[_file_id(body, "m_GameObject")][1]:
            raise ValueError("Inactive persistent home hierarchy")
        scale, position = _vector(body, "m_LocalScale"), _vector(body, "m_LocalPosition")
        if any(abs(scale[key]) < .0001 for key in "xyz"):
            raise ValueError("Degenerate home scale")
        point = _rotate([point[i] * scale[key] for i, key in enumerate("xyz")],
                        _vector(body, "m_LocalRotation"))
        point = tuple(point[i] + position[key] for i, key in enumerate("xyz"))
        transform_id = _file_id(body, "m_Father")
    return point


def _transforms(objects):
    return {_file_id(body, "m_GameObject"): object_id for object_id, (kind, body)
            in objects.items() if kind == 4}


def _guid(path):
    return re.search(r"^guid: ([0-9a-f]{32})$", path.read_text(), re.M)[1]


def entry_pack(points):
    """Same fixed metre offsets as the runtime read-only front-entry accessor."""
    if len(points) < 3 or not all(math.isfinite(v) for p in points for v in p):
        raise ValueError("A ground entry requires three finite foot points")
    inside, previous = points[-1], points[-2]
    dx, dy, dz = (inside[i] - previous[i] for i in range(3))
    distance = math.hypot(dx, dz)
    if distance < .2 or abs(dy) > .12:
        raise ValueError("Invalid ground-entry interior direction")
    inward, side = (dx/distance, 0, dz/distance), (dz/distance, 0, -dx/distance)
    ammo = tuple(inside[i] + side[i] * .82 + inward[i] * .25 for i in range(3))
    medical = tuple(inside[i] - side[i] * .82 + inward[i] * .55 for i in range(3))
    result = (inside, ammo, medical)
    if any(abs(point[0]) > 955 or abs(point[2]) > 955 for point in result):
        raise ValueError("Home pack outside supported playable map")
    return result


def current_home_slots(root):
    """Validate live serialized identity, geometry, activation and entry transforms."""
    root = Path(root)
    manifest = json.loads((root / MANIFEST).read_text())
    houses = manifest["houses"]
    if len(houses) != manifest["residentialRoots"] or len({h["name"] for h in houses}) != len(houses):
        raise ValueError("Invalid authored residential inventory")
    main_text = (root / MAIN_SCENE).read_text()
    main = _blocks(main_text)
    transforms = _transforms(main)
    main_guid = _guid(root / (MAIN_SCENE + ".meta"))
    traversal_guid, stage_guid = _guid(root / TRAVERSAL_META), _guid(root / STAGE_META)
    build = (root / "ProjectSettings/EditorBuildSettings.asset").read_text()
    enabled_scenes = set(re.findall(r"- enabled: 1\s+path: ([^\n]+)", build))
    entries_by_object = {_file_id(body, "m_GameObject"): body for kind, body in main.values()
                         if kind == 114 and traversal_guid in body}
    detail_cache = {}
    result = {}
    reviewed_objects = set()
    geometry_root = root / "Assets/AarisWorld/Generated/BattleRoyaleHomes"
    for house in sorted(houses, key=lambda item: item["name"]):
        name, scene = house["name"], house["scene"]
        identity = house["colliderId"].split("-")
        if len(identity) != 5 or identity[2] != main_guid:
            raise ValueError("Unexpected persistent collider scene: " + name)
        kind, collider = main[int(identity[3])]
        if kind != 64 or "  m_Enabled: 1\n" not in collider or "  m_IsTrigger: 0\n" not in collider:
            raise ValueError("Missing enabled solid home collider: " + name)
        object_id = _file_id(collider, "m_GameObject")
        reviewed_objects.add(object_id)
        if "  m_Name: __AarisPersistentCover_" + name + "\n" not in main[object_id][1]:
            raise ValueError("Collider/home identity mismatch: " + name)
        mesh_guid = re.search(r"m_Mesh: \{fileID: \d+, guid: ([0-9a-f]+)", collider)[1]
        assets = geometry_root.rglob("*" + house["geometryKey"] + "_Collision.asset.meta")
        if not any(_guid(path) == mesh_guid for path in assets):
            raise ValueError("Current collider differs from reviewed geometry: " + name)
        tid = transforms[object_id]
        position = _world_point((0, 0, 0), tid, main, require_active=True)
        if math.dist(position, [house["position"][key] for key in "xyz"]) > .001:
            raise ValueError("Current home moved beyond authored metadata: " + name)
        body = entries_by_object[object_id]
        route = re.search(r"^  - kind: front_entry\n([\s\S]*?)(?=^  - kind:|^  vaultLinks:|\Z)", body, re.M)
        if route is None or float(re.search(r"clearWidth: ([-+\d.eE]+)", route[1])[1]) < .8:
            raise ValueError("No usable authored ground entrance: " + name)
        points = [tuple(float(value) for value in xyz) for xyz in re.findall(
            r"^    - \{x: ([-+\d.eE]+), y: ([-+\d.eE]+), z: ([-+\d.eE]+)\}", route[1], re.M)]
        declared = next(entry["points"] for entry in house["traversalRoutes"] if entry["kind"] == "front_entry")
        if len(points) != len(declared) or any(math.dist(a, [b[key] for key in "xyz"]) > .0001
                                              for a, b in zip(points, declared)):
            raise ValueError("Current entry route differs from authored metadata: " + name)
        world = [_world_point(point, tid, main) for point in points]
        if scene not in enabled_scenes or "scenePath: " + scene + "\n" not in main_text:
            raise ValueError("Home detail scene is not in the published streamer: " + name)
        if scene not in detail_cache:
            objects = _blocks((root / scene).read_text())
            names = {re.search(r"^  m_Name: (.*)$", body, re.M)[1]: ident
                     for ident, (kind, body) in objects.items() if kind == 1}
            stages = [body for kind, body in objects.values() if kind == 114 and stage_guid in body]
            staged = {int(ident) for body in stages for ident in
                      re.findall(r"\{fileID: (-?\d+)\}", body.split("visualRoots:")[-1])}
            detail_cache[scene] = objects, names, _transforms(objects), staged
        objects, names, detail_transforms, staged = detail_cache[scene]
        if names.get(name) not in staged or math.dist(position, _world_point(
                (0, 0, 0), detail_transforms[names[name]], objects)) > .001:
            raise ValueError("Home visual/physics transform or staging mismatch: " + name)
        result[name] = entry_pack(world)
    actual_entries = {object_id for object_id, body in entries_by_object.items()
                      if re.search(r"^  - kind: front_entry$", body, re.M)}
    if actual_entries != reviewed_objects:
        raise ValueError("Actual open-home inventory differs from manifest: unlisted=" +
                         str(sorted(actual_entries - reviewed_objects)) + " missing=" +
                         str(sorted(reviewed_objects - actual_entries)))
    return result


def append_missing_homes(root, document):
    positions = document["candidates"]
    counts = {}
    for candidate in positions:
        if candidate["kind"] == "indoor":
            counts[candidate["origin"]] = counts.get(candidate["origin"], 0) + 1
    for name, points in current_home_slots(root).items():
        if name in counts:
            if counts[name] != 3:
                raise ValueError("Existing home pack must retain three distinct roles: " + name)
            continue
        for slot, point in enumerate(points):
            positions.append({"kind": "indoor", "x": round(point[0], 4),
                              "y": round(point[1], 4), "z": round(point[2], 4),
                              "origin": name, "slot": slot})
    return document
