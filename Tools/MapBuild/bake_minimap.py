"""Bake the saved island's minimap relief from its real terrain and landmarks."""
import json
import math
import re
from pathlib import Path

import numpy as np
from PIL import Image
import UnityPy

ROOT = Path(__file__).resolve().parents[2]
SIDE = 384
ORIGIN = -1120.0
TILE_METRES = 1000.0
PIXEL_METRES = 2240.0 / SIDE
SEA = -38.07552
WATER = (19, 34, 51)
ROAD = np.array([153, 154, 148])
HOME = (169, 156, 123)


def bake(root):
    sources = json.loads((root / "Docs/MAP_BUILD_REPORT.json").read_text())["terrain_files"]
    axis = ORIGIN + (np.arange(SIDE) + .5) * PIXEL_METRES
    pixels = np.empty((SIDE, SIDE, 3), dtype=np.uint8)
    pixels[:] = WATER
    for path in sources:
        tile = re.search(r"Terrain_(\d)_(\d)_", Path(path).name)
        start_x, start_z = ((int(index) - 2) * TILE_METRES for index in tile.groups())
        env = UnityPy.load(str(root / path))
        terrain = next(obj.read_typetree() for obj in env.objects if obj.type.name == "TerrainData")
        raw = np.asarray(terrain["m_Heightmap"]["m_Heights"])
        resolution = math.isqrt(raw.size)
        # The saved TerrainData stores terrain height over an 800 m range
        # with its tile transform 120 m below world zero.
        heights = raw.reshape(resolution, resolution) * (800 / 32766) - 120
        ix = np.flatnonzero((axis >= start_x) & (axis < start_x + TILE_METRES))
        iz = np.flatnonzero((axis >= start_z) & (axis < start_z + TILE_METRES))
        x, z = np.meshgrid((axis[ix] - start_x) / TILE_METRES * (resolution - 1),
                           (axis[iz] - start_z) / TILE_METRES * (resolution - 1))
        x0, z0 = x.astype(int), z.astype(int)
        u, v = x - x0, z - z0
        near = heights[z0, x0] * (1 - u) + heights[z0, x0 + 1] * u
        far = heights[z0 + 1, x0] * (1 - u) + heights[z0 + 1, x0 + 1] * u
        elevation = near * (1 - v) + far * v
        land = np.clip((elevation - SEA) / 155, 0, 1)
        contour = (np.floor((elevation - SEA) / 12).astype(int) & 1) * 6
        color = np.stack((42 + 65 * land + contour, 67 + 43 * land + contour,
                          57 + 36 * land + contour), axis=-1)
        pixels[np.ix_(iz, ix)] = np.where((elevation > SEA + .2)[..., None], color, WATER)

    landmarks = json.loads((root / "Assets/Resources/AarisTacticalLandmarks.json").read_text())
    for road in landmarks["roads"]:
        points = [np.array([point["x"], point["y"]]) for point in road["points"]]
        reach = road["width"] * .5 + PIXEL_METRES
        for start, end in zip(points, points[1:]):
            lower = np.minimum(start, end) - reach
            upper = np.maximum(start, end) + reach
            ix = np.flatnonzero((axis >= lower[0]) & (axis <= upper[0]))
            iz = np.flatnonzero((axis >= lower[1]) & (axis <= upper[1]))
            positions = np.stack(np.meshgrid(axis[ix], axis[iz]), axis=-1) - start
            delta = end - start
            along = np.clip((positions @ delta) / max(.001, delta @ delta), 0, 1)
            distance = np.linalg.norm(positions - along[..., None] * delta, axis=-1)
            blend = np.clip((reach - distance) / PIXEL_METRES, 0, 1)[..., None] * .87
            indexes = np.ix_(iz, ix)
            pixels[indexes] = pixels[indexes] * (1 - blend) + ROAD * blend
    for home in landmarks["homes"]:
        x, z = (math.floor((home[axis_name] - ORIGIN) / PIXEL_METRES) for axis_name in ("x", "y"))
        if 0 <= x < SIDE and 0 <= z < SIDE:
            pixels[z, x] = HOME

    # PNG rows start at the north edge while Unity texture UVs start south.
    Image.fromarray(np.flipud(pixels)).save(root / "Assets/Resources/AarisIslandMinimap.png")


if __name__ == "__main__":
    bake(ROOT)
