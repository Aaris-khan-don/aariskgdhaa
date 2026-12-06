"""Read current scene colliders/routes and append missing three-slot home packs.

This is offline authoring data, not a substitute for Unity's nearby floor, roof,
clearance and pickup-reachability checks. No scenes, colliders or routes are edited.
"""
import hashlib
import json
import math
from pathlib import Path
import re
import struct

MANIFEST = "Assets/AarisWorld/Generated/BattleRoyaleHomes/AuthoringManifest.json"
MAIN_SCENE = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity"
TRAVERSAL_META = "Assets/AarisWorld/Scripts/AarisArchitecturalTraversal.cs.meta"
STAGE_META = "Assets/AarisWorld/Scripts/AarisChunkVisualStage.cs.meta"
WAREHOUSE_MESH = "Assets/AarisWorld/Models/warehouse_loading_dock/Geometry.asset"
LEGACY_PREFIX_SHA256 = "9f90a7499c8238b8fe1e6e55cbd99a5baa1e1d6267e5fbcb643ac4e370e387b9"
# The legacy layout used each warehouse's ground/root Y, below its raised
# loading slab. These are the only permitted original-value corrections.
# Each tuple fixes the existing identity, slot and original Y for its index.
WAREHOUSE_FLOOR_EXCEPTIONS = {
    39: ("SouthernAirfield_warehouse_loading_dock_02", 0, 24.955),
    40: ("SouthernAirfield_warehouse_loading_dock_02", 1, 24.955),
    41: ("SouthernAirfield_warehouse_loading_dock_02", 2, 24.955),
    45: ("FreightDistrict_warehouse_loading_dock_02", 0, -1.072),
    46: ("FreightDistrict_warehouse_loading_dock_02", 1, -1.072),
    47: ("FreightDistrict_warehouse_loading_dock_02", 2, -1.072),
    48: ("FreightDistrict_warehouse_loading_dock_03", 0, -1.072),
    49: ("FreightDistrict_warehouse_loading_dock_03", 1, -1.072),
    50: ("FreightDistrict_warehouse_loading_dock_03", 2, -1.072),
}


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


def _warehouse_slab_triangles(root):
    """Decode the actual collision mesh's reviewed first (loading-slab) submesh."""
    text = (Path(root) / WAREHOUSE_MESH).read_text()
    if text.startswith("version https://git-lfs.github.com/spec/v1\n"):
        raise ValueError("Warehouse collision mesh is a Git LFS pointer. Hydrate only " +
                         WAREHOUSE_MESH + " with git lfs fetch --include='" + WAREHOUSE_MESH +
                         "' --exclude='' origin HEAD, then git lfs checkout '" + WAREHOUSE_MESH +
                         "' before validating or rebaking.")
    first = re.search(r"^  m_SubMeshes:\n  - serializedVersion: \d+\n([\s\S]*?)(?=^  - serializedVersion:|^  m_Shapes:)", text, re.M)
    if first is None:
        raise ValueError("Warehouse loading slab submesh is missing")
    fields = {key: int(value) for key, value in re.findall(r"^    (\w+): (\d+)$", first[1], re.M)}
    if fields.get("topology") != 0 or fields.get("indexCount") != 36 or fields.get("baseVertex") != 0:
        raise ValueError("Warehouse loading slab topology changed; review the floor before rebaking")
    vertex = text.split("  m_VertexData:", 1)[1].split("  m_CompressedMesh:", 1)[0]
    count = int(re.search(r"m_VertexCount: (\d+)", vertex)[1])
    channels = [tuple(map(int, values)) for values in re.findall(
        r"- stream: (\d+)\n\s+offset: (\d+)\n\s+format: (\d+)\n\s+dimension: (\d+)", vertex)]
    if not channels or channels[0] != (0, 0, 0, 3) or any(stream != 0 for stream, _, _, dim in channels if dim):
        raise ValueError("Unsupported warehouse position stream")
    data = bytes.fromhex(re.search(r"_typelessdata: ([0-9a-f]+)", vertex)[1])
    if count <= 0 or len(data) % count or len(data) // count < 12:
        raise ValueError("Invalid warehouse vertex data")
    stride = len(data) // count
    index_format = int(re.search(r"^  m_IndexFormat: (\d+)$", text, re.M)[1])
    if index_format not in (0, 1):
        raise ValueError("Unsupported warehouse index format")
    index_data = bytes.fromhex(re.search(r"^  m_IndexBuffer: ([0-9a-f]+)$", text, re.M)[1])
    indices = struct.unpack_from("<36" + ("H" if index_format == 0 else "I"), index_data, fields["firstByte"])
    triangles = []
    for offset in range(0, len(indices), 3):
        if any(index >= count for index in indices[offset:offset + 3]):
            raise ValueError("Warehouse slab index exceeds vertex stream")
        points = [struct.unpack_from("<fff", data, index * stride) for index in indices[offset:offset + 3]]
        a, b, c = points
        ab, ac = [b[i] - a[i] for i in range(3)], [c[i] - a[i] for i in range(3)]
        normal = (ab[1]*ac[2]-ab[2]*ac[1], ab[2]*ac[0]-ab[0]*ac[2], ab[0]*ac[1]-ab[1]*ac[0])
        length = math.sqrt(sum(value*value for value in normal))
        if length > .0001 and normal[1] / length > .999:
            triangles.append(points)
    if len(triangles) != 2 or any(abs(point[1] - .9) > .0001 for tri in triangles for point in tri):
        raise ValueError("Warehouse loading floor changed; an explicit authoring review is required")
    return triangles


def _triangle_floor_y(x, z, triangle):
    """Intersect world XZ with an upward walkable triangle, without picking a roof."""
    if not all(math.isfinite(value) for point in triangle for value in point) or not math.isfinite(x + z):
        raise ValueError("Nonfinite warehouse floor triangle")
    a, b, c = triangle
    ab, ac = [b[i] - a[i] for i in range(3)], [c[i] - a[i] for i in range(3)]
    normal = (ab[1]*ac[2]-ab[2]*ac[1], ab[2]*ac[0]-ab[0]*ac[2], ab[0]*ac[1]-ab[1]*ac[0])
    length = math.sqrt(sum(value*value for value in normal))
    if length < .0001 or normal[1] / length < .94:
        raise ValueError("Warehouse slab is not an upward walkable surface")
    denominator = (b[2]-c[2])*(a[0]-c[0]) + (c[0]-b[0])*(a[2]-c[2])
    u = ((b[2]-c[2])*(x-c[0]) + (c[0]-b[0])*(z-c[2])) / denominator
    v = ((c[2]-a[2])*(x-c[0]) + (a[0]-c[0])*(z-c[2])) / denominator
    w = 1-u-v
    return u*a[1]+v*b[1]+w*c[1] if min(u, v, w) >= -.000001 else None


def warehouse_floor_heights(root, candidates):
    """Return only nine reviewed world-space floor heights from current solid colliders."""
    root = Path(root)
    objects = _blocks((root / MAIN_SCENE).read_text())
    transforms = _transforms(objects)
    mesh_guid = _guid(root / (WAREHOUSE_MESH + ".meta"))
    local_triangles = _warehouse_slab_triangles(root)
    result = {}
    for origin in sorted({value[0] for value in WAREHOUSE_FLOOR_EXCEPTIONS.values()}):
        matches = [ident for ident, (kind, body) in objects.items() if kind == 1 and
                   "\n  m_Name: __AarisPersistentCover_" + origin + "\n" in body]
        if len(matches) != 1:
            raise ValueError("Missing or duplicate warehouse collider identity: " + origin)
        object_id = matches[0]
        colliders = [body for kind, body in objects.values() if kind == 64 and
                     _file_id(body, "m_GameObject") == object_id]
        mesh_reference = re.search(r"^  m_Mesh: \{fileID: \d+, guid: ([0-9a-f]+),", colliders[0], re.M) if len(colliders) == 1 else None
        if mesh_reference is None or mesh_reference[1] != mesh_guid or "  m_Enabled: 1\n" not in colliders[0] or "  m_IsTrigger: 0\n" not in colliders[0]:
            raise ValueError("Warehouse no longer uses its enabled reviewed solid mesh: " + origin)
        triangles = [[_world_point(point, transforms[object_id], objects, require_active=True)
                      for point in triangle] for triangle in local_triangles]
        for index, (expected_origin, slot, _) in WAREHOUSE_FLOOR_EXCEPTIONS.items():
            if expected_origin != origin:
                continue
            if index >= len(candidates):
                raise ValueError("Missing legacy warehouse slot")
            candidate = candidates[index]
            if candidate["origin"] != origin or candidate["slot"] != slot or candidate["kind"] != "indoor":
                raise ValueError("Warehouse slot identity/index changed")
            heights = [_triangle_floor_y(candidate["x"], candidate["z"], triangle) for triangle in triangles]
            heights = [height for height in heights if height is not None]
            if not heights or max(heights)-min(heights) > .0001:
                raise ValueError("Warehouse slot is outside its current unambiguous slab")
            result[index] = round(heights[0], 4)
    return result


def _check_legacy_prefix(candidates, corrected, allow_old):
    if len(candidates) < 1577 or set(corrected) != set(WAREHOUSE_FLOOR_EXCEPTIONS):
        raise ValueError("Incomplete reviewed legacy prefix or warehouse exception set")
    original = [dict(candidate) for candidate in candidates[:1577]]
    for index, (origin, slot, old_y) in WAREHOUSE_FLOOR_EXCEPTIONS.items():
        candidate = original[index]
        if candidate["origin"] != origin or candidate["slot"] != slot or candidate["kind"] != "indoor":
            raise ValueError("Warehouse exception identity/index changed")
        if candidate["y"] != corrected[index] and (not allow_old or candidate["y"] != old_y):
            raise ValueError("Warehouse height differs from the reviewed original/current solid floor")
        candidate["y"] = old_y
    digest = hashlib.sha256(json.dumps(original, sort_keys=True, separators=(",", ":")).encode()).hexdigest()
    if digest != LEGACY_PREFIX_SHA256:
        raise ValueError("An original loot index/value changed outside the nine warehouse Y corrections")


def verify_preserved_legacy_slots(root, candidates):
    corrected = warehouse_floor_heights(root, candidates)
    _check_legacy_prefix(candidates, corrected, allow_old=False)
    return corrected


def correct_warehouse_floor_heights(root, document):
    candidates = document["candidates"]
    corrected = warehouse_floor_heights(root, candidates)
    _check_legacy_prefix(candidates, corrected, allow_old=True)
    for index, height in corrected.items():
        candidates[index]["y"] = height
    return document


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
