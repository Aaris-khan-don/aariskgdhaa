"""Bake lens coverage into the blue channel of three vendor PBR atlases (NumPy and Pillow)."""

import argparse
from collections import defaultdict
import json
from pathlib import Path
import struct
import zlib

import numpy as np
from PIL import Image, ImageChops, ImageFilter


SCALAR = {"Y": "h", "C": "?", "I": "i", "F": "f", "D": "d", "L": "q"}
ARRAY = {"d": "<f8", "f": "<f4", "i": "<i4", "l": "<i8"}
CONTAINERS = {"Objects", "Geometry", "LayerElementUV"}
STRINGS = {"MappingInformationType", "ReferenceInformationType"}
ARRAYS = {"Vertices", "PolygonVertexIndex", "UV", "UVIndex"}
PROFILES = {
    "1990s-hatchback": {
        "front": (0.29, 0.67, 0.50, 0.67, 1.90),
        "rear": (0.0, 0.05, 0.68, 0.79, -1.88),
        "front_counts": [60, 60, 130, 130, 130, 130, 182, 182],
        "rear_counts": [150, 300],
    },
    "1990s-suv": {
        "front": (0.31, 0.69, 0.71, 0.87, 2.08),
        "rear": (0.55, 0.89, 0.69, 0.97, -2.04),
        "front_counts": [60, 60, 130, 130, 130, 130, 182, 189],
        "rear_counts": [100, 100],
    },
    "1990s-pickup-truck": {
        "front": (0.39, 0.75, 0.76, 0.96, 2.43),
        "rear": (0.65, 0.94, 0.69, 1.10, -2.45),
        "front_counts": [60, 60, 130, 130, 130, 130, 182, 189],
        "rear_counts": [130, 130],
    },
}


def read_body(path):
    source = path.read_bytes()
    if not source.startswith(b"Kaydara FBX Binary"):
        raise ValueError(f"{path} is not binary FBX")
    version = struct.unpack_from("<I", source, 23)[0]
    header = "<QQQB" if version >= 7500 else "<IIIB"
    header_size = struct.calcsize(header)

    def nodes(start, end):
        while start + header_size <= end:
            stop, count, size, name_length = struct.unpack_from(header, source, start)
            if stop == 0:
                break
            name_start = start + header_size
            offset = name_start + name_length
            name = source[name_start:offset].decode()
            property_end = offset + size
            if name in CONTAINERS or name in STRINGS:
                values = []
                for _ in range(count):
                    code = chr(source[offset])
                    offset += 1
                    if code in SCALAR:
                        pattern = "<" + SCALAR[code]
                        values.append(struct.unpack_from(pattern, source, offset)[0])
                        offset += struct.calcsize(pattern)
                    elif code == "S":
                        length = struct.unpack_from("<I", source, offset)[0]
                        offset += 4
                        values.append(source[offset:offset + length].decode(errors="replace"))
                        offset += length
                    else:
                        raise ValueError(f"Unexpected {code} property in {name}")
                children = list(nodes(property_end, stop)) if name in CONTAINERS else []
                yield name, values, children
            elif name in ARRAYS:
                kind = chr(source[offset])
                length, encoding, byte_count = struct.unpack_from("<III", source, offset + 1)
                payload = source[offset + 13:offset + 13 + byte_count]
                if encoding:
                    payload = zlib.decompress(payload)
                yield name, np.frombuffer(payload, dtype=ARRAY[kind], count=length), []
            start = stop

    objects = next(children for name, _, children in nodes(27, len(source)) if name == "Objects")
    return next(children for name, values, children in objects
                if name == "Geometry" and values[1].split("\0")[0].endswith("_body"))


def connected_faces(body):
    vertices = next(value for name, value, _ in body if name == "Vertices").reshape(-1, 3)
    # Convert the vendor FBX raw basis to right, up, forward for component classification.
    vertices = vertices[:, [0, 2, 1]].copy()
    vertices[:, 2] *= -1
    polygon_corners = next(value for name, value, _ in body if name == "PolygonVertexIndex")
    uv_layer = next({tag: value for tag, value, _ in children}
                    for name, _, children in body if name == "LayerElementUV")
    if (uv_layer["MappingInformationType"] != ["ByPolygonVertex"]
            or uv_layer["ReferenceInformationType"] != ["IndexToDirect"]):
        raise ValueError("Unexpected UV mapping or reference type")
    per_corner_uv = uv_layer["UV"].reshape(-1, 2)[uv_layer["UVIndex"]]
    if len(polygon_corners) != len(per_corner_uv):
        raise ValueError("UV indices do not match FBX polygon corners")

    positions, ids = np.unique(np.round(vertices, 4), axis=0, return_inverse=True)
    parent = list(range(len(positions)))

    def root(index):
        while parent[index] != index:
            parent[index] = parent[parent[index]]
            index = parent[index]
        return index

    faces = []
    start = 0
    for stop, value in enumerate(polygon_corners):
        if value >= 0:
            continue
        corners = polygon_corners[start:stop + 1].copy()
        corners[-1] = ~corners[-1]
        corners = ids[corners]
        anchor = root(int(corners[0]))
        for index in corners[1:]:
            parent[root(int(index))] = anchor
        faces.append((corners, per_corner_uv[start:stop + 1]))
        start = stop + 1

    groups = defaultdict(list)
    for corners, uv in faces:
        groups[root(int(corners[0]))].append((corners, uv))
    return positions, list(groups.values())


def lamp_category(centre, points, profile):
    lateral = abs(centre[0])
    height, forward = centre[1], centre[2]
    min_x, max_x, min_y, max_y, min_z = profile["front"]
    if min_x < lateral < max_x and min_y < height < max_y and forward > min_z:
        return "front"

    min_x, max_x, min_y, max_y, max_z = profile["rear"]
    in_lateral_range = min_x <= lateral < max_x
    if min_x == 0:
        in_lateral_range &= np.ptp(points[:, 0]) > 0.33
    if in_lateral_range and min_y < height < max_y and forward < max_z:
        return "rear"
    return "other"


def metrics(points):
    return [[round(float(value), 5) for value in vector]
            for vector in (points.min(axis=0), points.max(axis=0))]


def rasterize_face(mask, points):
    # Test texel centres directly. Pillow versions rasterize fractional
    # polygon edges differently, which would make the packed map vary by host.
    for i in range(1, len(points) - 1):
        triangle = points[[0, i, i + 1]]
        a, b, c = triangle
        area = (b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0])
        if abs(area) < 1e-8:
            continue
        sign = 1.0 if area > 0 else -1.0
        min_x, min_y = np.maximum(0, np.ceil(triangle.min(axis=0))).astype(int)
        max_x, max_y = np.minimum([mask.shape[1] - 1, mask.shape[0] - 1],
                                  np.floor(triangle.max(axis=0))).astype(int)
        if min_x > max_x or min_y > max_y:
            continue
        y, x = np.ogrid[min_y:max_y + 1, min_x:max_x + 1]
        inside = np.ones((max_y - min_y + 1, max_x - min_x + 1), dtype=bool)
        for p, q in ((a, b), (b, c), (c, a)):
            side = (q[0] - p[0]) * (y - p[1]) - (q[1] - p[1]) * (x - p[0])
            inside &= side * sign >= -1e-8
        mask[min_y:max_y + 1, min_x:max_x + 1] |= inside


def render_masks(name, directory, profile, output):
    positions, groups = connected_faces(read_body(directory / f"{name}.fbx"))
    filename = f"{name}_body_pbr_metal_smooth.png"
    image = Image.open(directory / ("PBR_" + name) / filename)
    original = np.asarray(image)
    if original.shape != (image.height, image.width, 4):
        raise ValueError(f"{name} requires an RGBA PBR atlas")
    coverage = {category: np.zeros((image.height, image.width), dtype=bool)
                for category in ("front", "rear", "other")}
    components = []
    uv_scale = np.array([image.width, -image.height], dtype=float)
    uv_offset = np.array([-0.5, image.height - 0.5], dtype=float)

    for group in groups:
        indices = np.unique(np.concatenate([corners for corners, _ in group]))
        points = positions[indices]
        centre = points.mean(axis=0)
        category = lamp_category(centre, points, profile) if len(group) >= 10 else "other"
        for _, uv in group:
            rasterize_face(coverage[category], uv * uv_scale + uv_offset)
        if category != "other":
            uv = np.concatenate([coords for _, coords in group])
            components.append({
                "category": category,
                "polygonCount": len(group),
                "centerRightUpForward": [round(float(value), 5) for value in centre],
                "positionsRightUpForward": metrics(points),
                "uvBounds": metrics(uv),
            })

    for category in ("front", "rear"):
        actual = sorted(c["polygonCount"] for c in components if c["category"] == category)
        if actual != profile[category + "_counts"]:
            raise ValueError(f"Unexpected {name} {category} polygons {actual}")

    masks = {category: Image.fromarray(mask.astype(np.uint8) * 255)
             for category, mask in coverage.items()}
    raw = ImageChops.lighter(masks["front"], masks["rear"])
    other = masks["other"].filter(ImageFilter.MaxFilter(3))
    # Leave one texel of non-lamp guard band. Grow only into unused atlas space.
    protected = ImageChops.subtract(raw.filter(ImageFilter.MaxFilter(3)), other)
    blue = np.asarray(protected)
    other_texels = np.asarray(masks["other"])
    if np.any((blue > 0) & (other_texels > 0)):
        raise ValueError(f"{name} packed mask crosses a non-lamp UV chart")
    if np.any(original[:, :, 2]) and not np.array_equal(original[:, :, 2], blue):
        raise ValueError(f"{name} already has different blue-channel data")
    combined = original.copy()
    combined[:, :, 2] = blue
    if not np.array_equal(original[:, :, [0, 1, 3]], combined[:, :, [0, 1, 3]]):
        raise ValueError(f"{name} R, G or A changed")
    Image.fromarray(combined).save(output / filename)
    return {
        "atlasSize": image.size,
        "lamps": components,
        "rawFrontTexels": int(np.count_nonzero(np.asarray(masks["front"]))),
        "rawRearTexels": int(np.count_nonzero(np.asarray(masks["rear"]))),
        "rawSharedLampAndBodyTexels": int(np.count_nonzero((np.asarray(raw) > 0) & (other_texels > 0))),
        "packedTexels": int(np.count_nonzero(blue)),
        "retainedOriginalLampTexels": int(np.count_nonzero((np.asarray(raw) > 0) & (blue > 0))),
        "packedNonLampTexels": int(np.count_nonzero((blue > 0) & (other_texels > 0))),
    }


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("repo", type=Path)
    cli.add_argument("output", type=Path)
    args = cli.parse_args()
    output = args.output.resolve()
    if not output.is_relative_to(Path("/tmp")) or output.is_relative_to(args.repo.resolve()):
        cli.error("Output must be under /tmp and outside the repo")
    output.mkdir(parents=True, exist_ok=True)
    directory = args.repo / "Assets/Resources/AarisVehicles/Authored"
    report = {name: render_masks(name, directory, profile, output)
              for name, profile in PROFILES.items()}
    (output / "lamp-masks.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    for name, metrics in report.items():
        print(name, {key: value for key, value in metrics.items() if key != "lamps"})


if __name__ == "__main__":
    main()
