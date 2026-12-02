"""Bake small root-cover clusters into existing TerrainData control channels.

Reads verified, hydrated source terrain. Writes a separate set of assets for
review and LFS publication. Run with the dependencies in requirements.txt.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
import re

import numpy as np
import UnityPy


WORLD = Path("Assets/TerrainDemoScene_URP")
DATA = WORLD / "Terrain/Data"
TILE_NAME = re.compile(r"Terrain_([12])_([12])_.+\.asset")
ROOT_REPORT = Path("Docs/MAP_BUILD_REPORT.json")
COVER_MAX_M = 2.3


def read_guids(paths):
    names = {}
    for path in paths:
        guid = re.search(r"(?m)^guid: ([a-f0-9]{32})$", path.read_text())[1]
        names[guid] = path.name.split(".")[0]
    return names


def reference_name(reference, environment, names):
    file_id = reference["m_FileID"]
    if file_id < 1:
        return None
    serialized = environment.file.externals[file_id - 1].guid.hex()
    # SerializedFile stores a Unity GUID as low nibble first within each byte.
    guid = "".join(serialized[i + 1] + serialized[i] for i in range(0, 32, 2))
    return names.get(guid)


def load_tiles(source):
    source_report = json.loads((source / ROOT_REPORT).read_text())
    if "root_cover_bake" in source_report:
        raise ValueError("Use the original, unpainted TerrainData inputs for this bake")
    tree_names = read_guids((source / WORLD / "Prefabs/Trees").rglob("*.prefab.meta"))
    layer_names = read_guids((source / WORLD / "Terrain/Layers").glob("*.terrainlayer.meta"))
    tiles = []
    for relative, expected in sorted(source_report["terrain_files"].items()):
        path = Path(relative)
        match = TILE_NAME.fullmatch(path.name)
        if path.parent != DATA or match is None:
            raise ValueError(f"Unexpected TerrainData path: {path}")
        data = (source / path).read_bytes()
        if len(data) != expected["size"] or hashlib.sha256(data).hexdigest() != expected["sha256"]:
            raise ValueError(f"Source does not match its hydrated TerrainData checksum: {path}")
        environment = UnityPy.load(data)
        terrain = next(obj for obj in environment.objects if obj.type.name == "TerrainData")
        raw = terrain.read_typetree()
        database = raw["m_DetailDatabase"]
        scale = raw["m_Heightmap"]["m_Scale"]
        size_x = scale["x"] * (raw["m_Heightmap"]["m_Resolution"] - 1)
        size_z = scale["z"] * (raw["m_Heightmap"]["m_Resolution"] - 1)
        origin = ((int(match[1]) - 2) * size_x, (int(match[2]) - 2) * size_z)
        tree_indices = {i for i, tree in enumerate(database["m_TreePrototypes"])
                        if reference_name(tree["prefab"], environment, tree_names)}
        roots = [(origin[0] + tree["position"]["x"] * size_x,
                  origin[1] + tree["position"]["z"] * size_z,
                  tree["widthScale"], tree["rotation"])
                 for tree in database["m_TreeInstances"] if tree["index"] in tree_indices]
        splat = raw["m_SplatDatabase"]
        layers = [reference_name(ref, environment, layer_names) for ref in splat["m_TerrainLayers"]]
        if any(name is None for name in layers) or not roots:
            raise ValueError(f"Missing live tree or TerrainLayer references: {path}")
        if any(ref["m_FileID"] != 0 for ref in splat["m_AlphaTextures"]):
            raise ValueError(f"Control textures must be embedded: {path}")
        textures = [environment.file.objects[ref["m_PathID"]] for ref in splat["m_AlphaTextures"]]
        tiles.append((path, data, environment, origin, (size_x, size_z), layers, textures, roots))
    if len(tiles) != 4:
        raise ValueError("Expected four connected native TerrainData tiles")
    return tiles


def smooth(x):
    x = np.clip(x, 0, 1)
    return x * x * (3 - 2 * x)


def root_masks(resolution, origin, size, roots):
    """Generate irregular clusters on the same native terrain-UV grid."""
    moss = np.zeros((resolution, resolution), dtype=np.float32)
    soil = np.zeros_like(moss)
    step_x, step_z = (length / (resolution - 1) for length in size)
    for world_x, world_z, width, yaw in roots:
        x = (world_x - origin[0]) / step_x
        z = (world_z - origin[1]) / step_z
        radius = min(COVER_MAX_M, max(1.55, 1.52 + 0.43 * width))
        margin_x, margin_z = int(np.ceil(radius / step_x)), int(np.ceil(radius / step_z))
        x0, x1 = max(0, int(np.floor(x)) - margin_x), min(resolution, int(np.ceil(x)) + margin_x + 1)
        z0, z1 = max(0, int(np.floor(z)) - margin_z), min(resolution, int(np.ceil(z)) + margin_z + 1)
        if x0 >= x1 or z0 >= z1:
            continue
        dx = (np.arange(x0, x1)[None, :] - x) * step_x / radius
        dz = (np.arange(z0, z1)[:, None] - z) * step_z / radius
        angle = yaw + world_x * 0.031 + world_z * 0.043
        u = dx * np.cos(angle) - dz * np.sin(angle)
        v = dx * np.sin(angle) + dz * np.cos(angle)
        distance_sq = (u * 1.18) ** 2 + v ** 2
        fringe = smooth(1.0 - distance_sq) * smooth(11.0 * distance_sq - 0.2)
        # Break the outline into low, elongated clumps on the existing palette.
        stagger = 0.63 + 0.37 * (0.5 + 0.5 * np.cos(12.0 * u + 4.0 * v))
        cell = np.s_[z0:z1, x0:x1]
        moss[cell] = np.maximum(moss[cell], 0.39 * fringe * stagger)
        soil[cell] = np.maximum(soil[cell], 0.35 * smooth(1.0 - 4.8 * distance_sq))
    return moss, soil


def transfer(weights, target, donors, strength):
    """Transfer whole bytes within one RGBA group, preserving its exact sum."""
    want = np.rint(255 * strength).astype(np.uint16)
    receiver = weights[:, :, target]
    for donor in donors:
        available = weights[:, :, donor]
        delta = np.minimum(np.minimum(available, want), 255 - receiver).astype(np.uint8)
        available -= delta
        receiver += delta
        want -= delta


def bake_control(obj, names, moss, soil, asset_bytes):
    texture = obj.read()
    width = texture.m_Width
    height = texture.m_Height
    source = texture.image_data
    if (texture.m_TextureFormat != 4 or width != height or width != len(moss)
            or texture.m_StreamData.size != 0):
        raise ValueError(f"Unsupported control texture layout: {texture.m_Name}")
    image = bytearray(source)
    offset = 0
    changed = 0
    for level in range(texture.m_MipCount):
        length = width * height * 4
        old = np.frombuffer(source, dtype=np.uint8, count=length, offset=offset).reshape(height, width, 4)
        weights = np.frombuffer(image, dtype=np.uint8, count=length, offset=offset).reshape(height, width, 4)
        step = 1 << level
        local_moss = moss.reshape(height, step, width, step).mean(axis=(1, 3))
        local_soil = soil.reshape(height, step, width, step).mean(axis=(1, 3))
        slots = {name: i for i, name in enumerate(names)}
        if "Grass_A" in slots:
            a, b, s = (slots[name] for name in ("Grass_A", "Grass_B", "Grass_Soil_A"))
            transfer(weights, s, (a, b), local_soil)
            transfer(weights, b, (a, s), local_moss)
        elif "Cliff_Mossy_E" in slots:
            land = np.clip(1.0 - weights[:, :, slots["Tidal_Pools_B"]] / 90.0, 0, 1)
            target = slots["Grass_Moss_A" if "Grass_Moss_A" in slots else "Heather_A"]
            transfer(weights, target, (slots["Cliff_Mossy_E"],), local_moss * land * 0.43)
        if not np.array_equal(old.sum(axis=2), weights.sum(axis=2)):
            raise ValueError(f"Terrain control-pass weight changed: {texture.m_Name} mip {level}")
        if level == 0:
            changed = np.any(old != weights, axis=2)
        width = max(1, width // 2)
        height = max(1, height // 2)
        offset += length
    if offset != len(image):
        raise ValueError(f"Unexpected mip tail: {texture.m_Name}")
    raw = obj.get_raw_data()
    if raw.count(source) != 1:
        raise ValueError(f"Control payload is missing or ambiguous: {texture.m_Name}")
    start = obj.byte_start + raw.index(source)
    if asset_bytes[start:start + len(source)] != source:
        raise ValueError(f"Control payload offset mismatch: {texture.m_Name}")
    asset_bytes[start:start + len(source)] = image
    return changed, raw.replace(source, bytes(image), 1)


def bake(source, output):
    tiles = load_tiles(source)
    all_roots = [root for *_, roots in tiles for root in roots]
    result = {}
    for path, source_bytes, environment, origin, size, layers, textures, roots in tiles:
        resolution = textures[0].read().m_Width
        moss, soil = root_masks(resolution, origin, size, all_roots)
        affected = np.zeros((resolution, resolution), dtype=bool)
        objects = {obj.path_id: obj.get_raw_data() for obj in environment.objects}
        candidate = bytearray(source_bytes)
        for i, texture in enumerate(textures):
            changed, payload = bake_control(texture, layers[i * 4:(i + 1) * 4], moss, soil, candidate)
            affected |= changed
            objects[texture.path_id] = payload
        data = bytes(candidate)
        reloaded = UnityPy.load(data)
        for obj in reloaded.objects:
            if obj.get_raw_data() != objects[obj.path_id]:
                raise ValueError(f"Unexpected reserialized object: {path} {obj.path_id}")
        covered = 0
        for x, z, *_ in roots:
            px = np.clip(round((x - origin[0]) * (resolution - 1) / size[0]), 0, resolution - 1)
            pz = np.clip(round((z - origin[1]) * (resolution - 1) / size[1]), 0, resolution - 1)
            covered += bool(affected[max(0, pz-2):pz+3, max(0, px-2):px+3].any())
        target = output / path
        target.parent.mkdir(parents=True, exist_ok=True)
        with target.open("xb") as file:
            file.write(data)
        result[path.as_posix()] = {"sha256": hashlib.sha256(data).hexdigest(),
                                   "size": len(data), "roots": len(roots),
                                   "roots_with_changed_nearby_texels": covered,
                                   "changed_texels": int(affected.sum())}
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", required=True, type=Path, help="Verified source Unity project")
    parser.add_argument("--output", required=True, type=Path, help="Separate staging directory")
    args = parser.parse_args()
    if args.output.resolve().is_relative_to(args.source.resolve()):
        parser.error("Stage baked terrain outside the source project")
    print(json.dumps(bake(args.source, args.output), indent=2))
