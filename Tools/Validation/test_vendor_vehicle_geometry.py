#!/usr/bin/env python3
"""Versioned vendor FBX invariants; native Unity and device evidence remain separate.

The manifest captures reviewed source bounds, transforms, material links and
rubber UVs. CI checks the real decoded meshes, not generator source strings.
Regeneration is explicit and requires the exact reviewed originals.
"""
import argparse
import array
import hashlib
import importlib.util
import json
import math
from pathlib import Path
import struct
import sys
import unittest

ROOT = Path(__file__).resolve().parents[2]
ASSET_PATH = Path("Assets/Resources/AarisVehicles/Authored")
MANIFEST_PATH = Path("Tools/Art/vendor_vehicle_geometry_manifest.json")
GENERATOR_PATH = Path("Tools/Art/refine_vendor_vehicle_geometry.py")
ORIGINAL_REVISION = "827109764cd2eeb79b82b83cf052a1b0c7bc98cc"
ORIGINALS = {
    "1990s-hatchback": ("9266b0ac0bbccee09cb03a3ade7a17483d641fbe8d4baffbf6fd6bcb0271c932", 18484),
    "1990s-suv": ("64069497f9c436ef8c2d8b197c51e8abf8c9f9656bedfe6834f04c9996673f1b", 19885),
    "1990s-pickup-truck": ("a561a47fe2b92404a7a35d32be209d4d618a6b5e9475e70cfa4dc1394fc6ab5d", 18384),
}
AXLES = ("wheel_fl", "wheel_fr", "wheel_rl", "wheel_rr")
GEOMETRY_REVISION = 10
KINDS = {"1990s-hatchback": "hatchback", "1990s-suv": "suv", "1990s-pickup-truck": "pickup"}
# These reviewed limits are deliberately independent of the generator. A new
# manifest cannot silently approve either a larger mesh or an arbitrary stance.
CURRENT_TRIANGLE_CEILINGS = {"1990s-hatchback": 15684, "1990s-suv": 17176, "1990s-pickup-truck": 16210}
WHEEL_LATERAL_TRANSFORMS = {
    "hatchback": {"width_scale": 1.06, "outward_offset_metres": .032},
    "suv": {"width_scale": 1.08, "outward_offset_metres": .040},
    "pickup": {"width_scale": 1.12, "outward_offset_metres": .035},
}
PHYSICAL_ENVELOPES = {
    "hatchback": {"width": (1.90, 1.94), "length": (4.00, 4.10), "height": (1.39, 1.41),
                  "tyre_width": (.220, .225), "track": (1.50, 1.51), "wheelbase": (2.418, 2.422)},
    "suv": {"width": (2.06, 2.09), "length": (4.68, 4.71), "height": (1.85, 1.88),
            "tyre_width": (.268, .272), "track": (1.61, 1.63), "wheelbase": (2.598, 2.602)},
    "pickup": {"width": (2.14, 2.18), "length": (5.30, 5.34), "height": (1.89, 1.92),
               "tyre_width": (.278, .282), "track": (1.68, 1.70), "wheelbase": (3.238, 3.242)},
}
LATERAL_TRANSFORM_TOLERANCE = 1e-8


def require(condition, message):
    if not condition:
        raise AssertionError(message)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def canonical(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":"), allow_nan=False).encode()


def load_refiner(path):
    spec = importlib.util.spec_from_file_location("vendor_fbx_reader", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def vec_sub(a, b):
    return tuple(x - y for x, y in zip(a, b))


def vec_cross(a, b):
    return (a[1]*b[2]-a[2]*b[1], a[2]*b[0]-a[0]*b[2], a[0]*b[1]-a[1]*b[0])


def vec_dot(a, b):
    return sum(x*y for x, y in zip(a, b))


def norm(v):
    return math.sqrt(vec_dot(v, v))


def extent(vertices):
    return [[min(p[k] for p in vertices) for k in range(3)],
            [max(p[k] for p in vertices) for k in range(3)]]


def packed_doubles(values):
    result = array.array("d", values)
    if sys.byteorder != "little":
        result.byteswap()
    return result.tobytes()


def numeric_digest(node, refiner):
    """A canonical 10 nm / 1e-8-normal fingerprint ignores harmless libm ulps."""
    digest = hashlib.sha256()
    def visit(current, path):
        path = path + "/" + current.name
        for index, prop in enumerate(current.props):
            if prop.typ not in refiner.ARRAY_TYPES:
                continue
            values = [round(x*1e8) for x in prop.value] if prop.typ in ("d", "f") else list(prop.value)
            digest.update(canonical((path, index, prop.typ, values)))
        for child in current.children:
            visit(child, path)
    visit(node, "")
    return digest.hexdigest()


def metadata_digest(fbx):
    result = hashlib.sha256()
    for name in ("Connections", "Definitions", "GlobalSettings", "Documents", "References"):
        result.update(fbx._encode(fbx.one(name), 0))
    for name in ("Model", "Material", "Texture", "Video"):
        for node in fbx.one("Objects").find(name):
            result.update(fbx._encode(node, 0))
    return result.hexdigest()


def model_links(fbx):
    objects = fbx.one("Objects")
    models = {node.props[0].value: node for node in objects.find("Model")}
    materials = {node.props[0].value for node in objects.find("Material")}
    geometry_models = {}
    palettes = {}
    for connection in fbx.one("Connections").find("C"):
        source, target = connection.props[1].value, connection.props[2].value
        if target not in models:
            continue
        if source in materials:
            palettes.setdefault(target, []).append(source)
        else:
            geometry_models[source] = target
    return models, geometry_models, palettes


def model_properties(node):
    return {item.props[0].value: [p.value for p in item.props[4:]]
            for item in node.one("Properties70").find("P")}


def quality(g, refiner, enforce_unit=True):
    vertices, faces, uv, uvi, materials = refiner.geometry(g)
    normal_node = g.one("LayerElementNormal")
    normals = refiner.tuples(normal_node.one("Normals").value(), 3)
    ni = list(normal_node.one("NormalsIndex").value())
    require(vertices and faces and normals, "Empty authored geometry")
    require(all(math.isfinite(x) for p in vertices + uv + normals for x in p), "Non-finite geometry/UV/normal")
    require(all(0 <= i < len(vertices) for face in faces for i in face), "Vertex index outside mesh")
    require(all(0 <= i < len(uv) for i in uvi), "UV index outside array")
    require(len(ni) == 3*len(faces) and all(0 <= i < len(normals) for i in ni), "Normal corner/index mismatch")
    require(all(m >= 0 for m in materials), "Negative material slot")
    maximum_normal_error = max(abs(norm(n) - 1) for n in normals)
    if enforce_unit:
        require(maximum_normal_error < 1e-4, "Non-unit revised normals")
    for layer, key in (("LayerElementTangent", "Tangents"), ("LayerElementBinormal", "Binormals")):
        for node in g.find(layer):
            values = node.one(key).value()
            require(len(values) == 9*len(faces), "Tangent corner count mismatch")
            require(all(math.isfinite(x) for x in values), "Non-finite tangent frame")
    microscopic = 0
    opposed = 0
    for no, face in enumerate(faces):
        a, b, c = [vertices[i] for i in face]
        cross = vec_cross(vec_sub(b, a), vec_sub(c, a))
        area2 = norm(cross)
        if area2 < 2e-10:
            microscopic += 1
            continue
        average = tuple(sum(normals[ni[3*no+j]][k] for j in range(3)) for k in range(3))
        if vec_dot(cross, average) <= 0:
            opposed += 1
    return {"triangles": len(faces), "bounds": extent(vertices),
            "normal_vectors": len(normals), "microscopic_faces": microscopic,
            "opposed_geometric_normals": opposed, "max_normal_length_error": maximum_normal_error}


def rolling_faces(vertices, faces, materials):
    # A cap can share the tyre atlas, but its triangles meet the axle
    # and do not belong to the original annular rubber/UV audit.
    return [i for i, material in enumerate(materials) if material == 0
            and all(math.hypot(vertices[j][1], vertices[j][2]) > 1e-5 for j in faces[i])]


def rubber_record(g, refiner):
    vertices, faces, uv, uvi, materials = refiner.geometry(g)
    selected = rolling_faces(vertices, faces, materials)
    points = sorted({vertices[i] for no in selected for i in faces[no]})
    radius = max(math.hypot(p[1], p[2]) for p in points)
    outside = sorted(p for p in points if math.hypot(p[1], p[2]) >= .92*radius)
    coords = [uv[uvi[3*no+j]] for no in selected for j in range(3)]
    return {"triangles": len(selected), "bounds": extent(points), "outer_radius": radius,
            "ordered_uv_sha256": sha(packed_doubles(x for p in coords for x in p)),
            "outer_tread_profile_sha256": sha(packed_doubles(x for p in outside for x in p)),
            "outer_tread_profile_points": len(outside)}


def outer_tread_points(g, refiner):
    vertices, faces, _, _, materials = refiner.geometry(g)
    points = sorted({vertices[i] for no in rolling_faces(vertices, faces, materials) for i in faces[no]})
    radius = max(math.hypot(p[1], p[2]) for p in points)
    return sorted(p for p in points if math.hypot(p[1], p[2]) >= .92*radius)


def quantized_points_digest(points):
    return sha(canonical([[round(x*1e8) for x in p] for p in points]))


def wheel_lateral_spec(kind, label):
    require(label.endswith(tuple("_" + axle for axle in AXLES)), "Unknown wheel side: " + label)
    return {**WHEEL_LATERAL_TRANSFORMS[kind],
            "outward_sign": 1 if label.endswith(("_fl", "_rl")) else -1}


def validate_rubber_envelope(original, measured, spec):
    """Only the reviewed X widening/translation may change the rolling envelope."""
    require(original["triangles"] == measured["triangles"], "Original rubber topology budget changed")
    require(original["ordered_uv_sha256"] == measured["ordered_uv_sha256"], "Original tyre UV corners changed")
    require(original["outer_tread_profile_points"] == measured["outer_tread_profile_points"], "Original tread point count changed")
    require(abs(original["outer_radius"] - measured["outer_radius"]) < LATERAL_TRANSFORM_TOLERANCE,
            "Original rolling radius changed")
    for source, actual in zip(original["bounds"], measured["bounds"]):
        expected_x = source[0]*spec["width_scale"] + spec["outward_sign"]*spec["outward_offset_metres"]
        require(abs(actual[0] - expected_x) < LATERAL_TRANSFORM_TOLERANCE, "Tyre X extent differs from reviewed widening/track transform")
        require(max(abs(actual[k] - source[k]) for k in (1, 2)) < LATERAL_TRANSFORM_TOLERANCE,
                "Original tyre radial Y/Z envelope changed")


def reviewed_rubber_record(source, current, kind, label, refiner):
    original, measured = rubber_record(source, refiner), rubber_record(current, refiner)
    spec = wheel_lateral_spec(kind, label)
    validate_rubber_envelope(original, measured, spec)
    before, after = outer_tread_points(source, refiner), outer_tread_points(current, refiner)
    expected = sorted((p[0]*spec["width_scale"] + spec["outward_sign"]*spec["outward_offset_metres"], p[1], p[2]) for p in before)
    require(len(expected) == len(after), "Outer tread correspondence changed")
    maximum_error = max(abs(a[k] - b[k]) for a, b in zip(expected, after) for k in range(3))
    require(maximum_error < LATERAL_TRANSFORM_TOLERANCE, "Outer tread changed beyond reviewed X transform")
    radial_digest = lambda points: sha(packed_doubles(x for p in points for x in p[1:]))
    require(radial_digest(before) == radial_digest(after), "Original outer tread Y/Z points changed")
    return {"original_rubber": original, "reviewed_rubber": measured,
            "rubber_lateral_transform": {**spec,
                "maximum_outer_tread_transform_error_metres": maximum_error,
                "tolerance_metres": LATERAL_TRANSFORM_TOLERANCE,
                "original_outer_tread_yz_sha256": radial_digest(before),
                "expected_outer_tread_xyz_sha256_1e8": quantized_points_digest(expected)}}


def verify_reviewed_rubber(g, contract, kind, label, refiner):
    spec = wheel_lateral_spec(kind, label)
    recorded = contract["rubber_lateral_transform"]
    require(all(recorded.get(key) == value for key, value in spec.items()), "Unreviewed tyre width/track specification")
    require(recorded.get("tolerance_metres") == LATERAL_TRANSFORM_TOLERANCE and
            0 <= recorded["maximum_outer_tread_transform_error_metres"] < LATERAL_TRANSFORM_TOLERANCE,
            "Reviewed source-to-tyre transform audit failed")
    measured = rubber_record(g, refiner)
    vertices, faces, _, _, materials = refiner.geometry(g)
    cap = set(i for i, material in enumerate(materials) if material == 0) - set(rolling_faces(vertices, faces, materials))
    require(set(materials) == {0, 1, 2} and len(cap) == 24, "Wheel backing must share the existing tyre submission")
    cap_points = {vertices[index] for i in cap for index in faces[i]}
    require(len({p[0] for p in cap_points}) == 1 and
            max(math.hypot(p[1], p[2]) for p in cap_points) < .70 * measured["outer_radius"],
            "Shared backing must stay on the inner barrel plane")
    require(measured == contract["reviewed_rubber"], "Reviewed tyre geometry/UV data changed")
    validate_rubber_envelope(contract["original_rubber"], measured, spec)
    points = outer_tread_points(g, refiner)
    require(sha(packed_doubles(x for p in points for x in p[1:])) == recorded["original_outer_tread_yz_sha256"],
            "Original outer tread Y/Z profile changed")
    require(quantized_points_digest(points) == recorded["expected_outer_tread_xyz_sha256_1e8"],
            "Tyre tread differs from expected bounded X transform")


def physical_dimensions_record(fbx, kind, refiner):
    """Measure actual vertices plus original node translations, before Unity fit.

    These FBX mesh nodes share one rigid parent. Their authored frame is X
    across the vehicle, Y along it, Z up; root -90 degree conversion is rigid.
    The original metadata is separately pinned, so none of the dimensions are
    inferred from stale vendor descriptions or from the runtime catalogue.
    """
    models, parents, _ = model_links(fbx)
    model_parents = {c.props[1].value: c.props[2].value for c in fbx.one("Connections").find("C")
                     if c.props[1].value in models}
    common_parents, all_points, wheels = set(), [], {}
    for g in fbx.one("Objects").find("Geometry"):
        label = g.props[1].value.split("\0", 1)[0]
        model_id = parents[g.props[0].value]
        common_parents.add(model_parents[model_id])
        properties = model_properties(models[model_id])
        for key in ("Lcl Rotation", "PreRotation", "PostRotation", "GeometricRotation", "GeometricTranslation"):
            require(all(abs(x) < 1e-8 for x in properties.get(key, (0, 0, 0))), "Unexpected non-translational mesh frame")
        for key in ("Lcl Scaling", "GeometricScaling"):
            require(all(abs(x - 1) < 1e-8 for x in properties.get(key, (1, 1, 1))), "Unexpected mesh node scale")
        translation = properties.get("Lcl Translation", (0, 0, 0))
        vertices = refiner.geometry(g)[0]
        points = [tuple(p[k] + translation[k] for k in range(3)) for p in vertices]
        all_points.extend(points)
        if "_wheel_" in label:
            lo, hi = extent(points)
            rubber = rubber_record(g, refiner)
            axle = next(axle for axle in AXLES if label.endswith("_" + axle))
            require(axle not in wheels, "Duplicate physical axle")
            wheels[axle] = {"center_metres": [(lo[k] + hi[k])*.5 for k in range(3)],
                            "tyre_width_metres": rubber["bounds"][1][0] - rubber["bounds"][0][0],
                            "rolling_radius_metres": rubber["outer_radius"]}
            require(max(abs((hi[k] - lo[k]) - (rubber["bounds"][1][k] - rubber["bounds"][0][k])) for k in range(3)) < 1e-8,
                    "Wheel detail protrudes outside the reviewed tyre envelope")
    require(len(common_parents) == 1 and set(wheels) == set(AXLES), "Physical dimension frame or axle set changed")
    lo, hi = extent(all_points)
    dimensions = {key: hi[k] - lo[k] for k, key in enumerate(("width", "length", "height"))}
    tracks = {name: abs(wheels[left]["center_metres"][0] - wheels[right]["center_metres"][0])
              for name, left, right in (("front", "wheel_fl", "wheel_fr"), ("rear", "wheel_rl", "wheel_rr"))}
    wheelbases = {side: abs(wheels[rear]["center_metres"][1] - wheels[front]["center_metres"][1])
                  for side, front, rear in (("left", "wheel_fl", "wheel_rl"), ("right", "wheel_fr", "wheel_rr"))}
    def bounded(key, value):
        low, high = PHYSICAL_ENVELOPES[kind][key]
        require(low <= value <= high, "Actual " + kind + " " + key + " outside reviewed physical range: " + str(value))
    for key, value in dimensions.items():
        bounded(key, value)
    for wheel in wheels.values():
        bounded("tyre_width", wheel["tyre_width_metres"])
    for value in tracks.values():
        bounded("track", value)
    for value in wheelbases.values():
        bounded("wheelbase", value)
    return stable_measurement({"scope": "actual FBX vertices and original translations before Unity runtime fitting",
        "axes": "X width, Y longitudinal, Z up; metres", "bounds_metres": (lo, hi),
        "dimensions_metres": dimensions, "wheel_centers_and_tyres": wheels,
        "track_width_metres": tracks, "wheelbase_metres": wheelbases,
        "reviewed_ranges_metres": PHYSICAL_ENVELOPES[kind]})


def source_orientation_audit(old, current, refiner):
    """Match untouched UV corners, then compare actual face winding in 3D.

    Deliberate new/recolored optics, seats and trim have no source face match.
    Microscopic vendor seam slivers are counted separately from visible faces.
    """
    av, af, au, ai, am = refiner.geometry(old)
    bv, bf, bu, bi, bm = refiner.geometry(current)
    def signatures(faces, uv, indices, materials):
        result = {}
        for no in range(len(faces)):
            key = (materials[no], tuple(uv[indices[3*no+j]] for j in range(3)))
            result.setdefault(key, []).append(no)
        return result
    left, right = signatures(af, au, ai, am), signatures(bf, bu, bi, bm)
    compared = 0
    significant_reversals = 0
    microscopic_reversals = 0
    for key in left.keys() & right.keys():
        if len(left[key]) != 1 or len(right[key]) != 1:
            continue
        a = [av[i] for i in af[left[key][0]]]
        b = [bv[i] for i in bf[right[key][0]]]
        an = vec_cross(vec_sub(a[1], a[0]), vec_sub(a[2], a[0]))
        bn = vec_cross(vec_sub(b[1], b[0]), vec_sub(b[2], b[0]))
        compared += 1
        if vec_dot(an, bn) < 0:
            if min(norm(an), norm(bn)) < 2e-7:
                microscopic_reversals += 1
            else:
                significant_reversals += 1
    require(significant_reversals == 0, "Visible source face reversed")
    return {"common_unique_uv_faces_compared": compared,
            "significant_reversals": significant_reversals,
            "microscopic_reversals_below_1e_minus7_square_metres": microscopic_reversals}


def stable_measurement(value):
    # Cross-Python/libm ulps are far below physical 1 nm measurement precision.
    if isinstance(value,float):
        require(math.isfinite(value),"Non-finite physical geometry measurement")
        return round(value,9)
    if isinstance(value,(list,tuple)):return [stable_measurement(v) for v in value]
    if isinstance(value,dict):return {k:stable_measurement(v) for k,v in value.items()}
    return value


def segment_gap(a,b,c,d):
    u,v,w=vec_sub(b,a),vec_sub(d,c),vec_sub(a,c)
    aa,bb,cc,dd,ee=vec_dot(u,u),vec_dot(u,v),vec_dot(v,v),vec_dot(u,w),vec_dot(v,w)
    denominator=aa*cc-bb*bb
    s=max(0,min(1,(bb*ee-cc*dd)/denominator)) if denominator>1e-15 else .5
    t=max(0,min(1,(bb*s+ee)/cc));s=max(0,min(1,(bb*t-dd)/aa))
    return norm(tuple(a[k]+s*u[k]-c[k]-t*v[k] for k in range(3)))


def authored_glazing_record(body,window,kind,refiner):
    from collections import Counter,defaultdict
    vertices,faces,uv,uvi,materials=refiner.geometry(window)
    body_v,body_f,*_=refiner.geometry(body)
    panes=refiner.components(vertices,faces)
    require(len(panes)==(6 if kind=='pickup' else 8),'Wrong reconstructed glazing pane count')
    values=[]
    surface=refiner.BodySurface(body_v,body_f,[{'faces':list(range(len(body_f)))}])
    for pane in panes:
        lo,hi=pane['lo'],pane['hi'];side=1 if lo[0]>0 else -1 if hi[0]<0 else 0
        role='side' if side else 'front' if hi[1]<0 else 'rear';axis=0 if side else 1;sign=side if side else -1 if role=='front' else 1
        edges=Counter(tuple(sorted((faces[i][j],faces[i][(j+1)%3]))) for i in pane['faces'] for j in range(3))
        boundary=[edge for edge,count in edges.items() if count==1];degree=Counter(x for edge in boundary for x in edge)
        expected_boundary=10 if role=='front' else 8
        require(len(boundary)==expected_boundary and set(degree.values())=={2},'Glazing perimeter is not its single authored chamfered loop')
        require(all(count in (1,2) for count in edges.values()),'Nonmanifold glazing topology')
        center=tuple(sum(vertices[i][k] for i in degree)/len(degree) for k in range(3))
        samples=[center]+[tuple(.55*center[k]+.45*vertices[i][k] for k in range(3)) for i in degree]
        obstruction=0.
        other=[k for k in range(3) if k!=axis]
        for point in samples:
            hit=surface.point(axis,point[other[0]],point[other[1]],sign,offset=0.)
            if hit is not None:obstruction=max(obstruction,(hit[axis]-point[axis])*sign)
        require(obstruction<.003,'Opaque body surface covers reconstructed glazing opening')
        normal_alignment=1.
        for i in pane['faces']:
            a,b,c=[vertices[j] for j in faces[i]];n=vec_cross(vec_sub(b,a),vec_sub(c,a));normal_alignment=min(normal_alignment,n[axis]*sign/max(1e-20,norm(n)))
        require(normal_alignment>.35,'Rebuilt glazing face points into cabin')
        values.append(dict(role=role,side=side,bounds=(lo,hi),triangles=len(pane['faces']),boundary=boundary,center=center,
                           minimum_outward_alignment=normal_alignment,maximum_outer_body_obstruction_metres=obstruction))
    front=next(p for p in values if p['role']=='front');rear=next(p for p in values if p['role']=='rear')
    def rim_edge(pane,side):
        valid=[]
        for i,j in pane['boundary']:
            a,b=vertices[i],vertices[j]
            if abs(a[2]-b[2])<.25:continue
            midpoint=(a[0]+b[0])*.5*side if pane['role']!='side' else (a[1]+b[1])*.5
            valid.append((midpoint,(a,b)))
        require(valid,'Missing pillar edge')
        return max(valid,key=lambda p:p[0])[1]
    a_gaps=[];rear_gaps=[];head_rails=[]
    roof_half={'hatchback':.700,'suv':.785,'pickup':.830}[kind]
    roof_points=[p for p in body_v if abs(abs(p[0])-roof_half)<1e-6]
    require(roof_points,'Missing physical roof edge')
    roof_z=max(p[2] for p in roof_points)
    for side in (-1,1):
        side_panes=sorted((p for p in values if p['side']==side),key=lambda p:p['center'][1])
        first,last=side_panes[0],side_panes[-1]
        # A-pillar side boundary is the forward inclined edge of the front pane.
        possible=[]
        for i,j in first['boundary']:
            a,b=vertices[i],vertices[j]
            if abs(a[2]-b[2])>.25:possible.append(((a[1]+b[1])*.5,(a,b)))
        side_a=min(possible,key=lambda p:p[0])[1]
        a_gaps.append(segment_gap(*side_a,*rim_edge(front,side)))
        rear_gaps.append(segment_gap(*rim_edge(last,side),*rim_edge(rear,side)))
        head_rails.extend(roof_z-p['bounds'][1][2] for p in side_panes)
    require(all(.070<x<.130 for x in a_gaps),'A-pillar actual opening separation outside authored range')
    require(all(.070<x<.145 for x in rear_gaps),'Rear pillar actual opening separation outside authored range')
    require(all(.035<x<.060 for x in head_rails),'Roof-edge actual metal band outside 35–60 mm range')
    roof_center_z=max(p[2] for p in body_v if abs(p[0])<.025)
    front_header=roof_center_z-front['bounds'][1][2]
    header_low,header_high=(.027,.038) if kind=='hatchback' else (.040,.060)
    require(header_low<front_header<header_high,'Front windshield header is not the reviewed thin crowned band')
    return stable_measurement({'reconstruction':'thin frame with actual unobstructed glazing apertures','panes':len(values),
            'a_pillar_opening_separation_metres':a_gaps,'rear_pillar_opening_separation_metres':rear_gaps,
            'roof_edge_to_side_glass_metres':head_rails,'roof_outer_edge_z_metres':roof_z,
            'roof_center_to_front_glass_metres':front_header,'front_perimeter_edges':10,
            'minimum_outward_glazing_alignment':min(p['minimum_outward_alignment'] for p in values),
            'maximum_outer_body_obstruction_metres':max(p['maximum_outer_body_obstruction_metres'] for p in values),
            'all_pane_perimeters_simple_closed_loops':True})


def actual_pickup_gap_record(body,refiner):
    v,f,*_=refiner.geometry(body);near,far=.551,.579
    require(not any(near+1e-7<p[1]<far-1e-7 for p in v),'Body point fills cab/bed air gap')
    require(not any(min(v[i][1] for i in tri)<near-1e-7 and max(v[i][1] for i in tri)>far+1e-7 for tri in f),'Body triangle bridges cab/bed air gap')
    counts=[sum(abs(p[1]-plane)<1e-7 for p in v) for plane in (near,far)]
    require(min(counts)>20,'Missing actual cut-edge geometry')
    return stable_measurement({'planes_y_metres':[near,far],'actual_air_gap_metres':far-near,'cut_plane_vertices':counts,'no_body_triangles_bridge_gap':True})


def authored_hull_normal_audit(source,current,refiner,enforce=True):
    from collections import defaultdict
    av,af,au,ai,am=refiner.geometry(source);bv,bf,bu,bi,bm=refiner.geometry(current)
    an=refiner.tuples(source.one('LayerElementNormal').one('Normals').value(),3);ani=list(source.one('LayerElementNormal').one('NormalsIndex').value())
    bn=refiner.tuples(current.one('LayerElementNormal').one('Normals').value(),3);bni=list(current.one('LayerElementNormal').one('NormalsIndex').value())
    def sigs(faces,uv,indices,materials):
        result=defaultdict(list)
        for i in range(len(faces)):result[(materials[i],tuple(uv[indices[3*i+j]] for j in range(3)))].append(i)
        return result
    sa,sb=sigs(af,au,ai,am),sigs(bf,bu,bi,bm);mapping={}
    for key,indices in sa.items():
        if len(indices)==1 and len(sb.get(key,()))==1:mapping[indices[0]]=sb[key][0]
    edges=defaultdict(list)
    for no in refiner.components(av,af)[0]['faces']:
        if no not in mapping:continue
        points=[tuple(round(c,6) for c in av[i]) for i in af[no]]
        for j in range(3):edges[tuple(sorted((points[j],points[(j+1)%3])))].append((no,{points[k]:k for k in range(3)}))
    compared=0;broken=0;maximum=0.;source_hard_corners=0
    def unit_dot(a,b):return max(-1,min(1,vec_dot(a,b)/max(1e-20,norm(a)*norm(b))))
    for (a,b),adj in edges.items():
        if len(adj)!=2:continue
        (i,ic),(j,jc)=adj;ii,jj=mapping[i],mapping[j]
        pa=[bv[x] for x in bf[ii]];pb=[bv[x] for x in bf[jj]]
        fn1=vec_cross(vec_sub(pa[1],pa[0]),vec_sub(pa[2],pa[0]));fn2=vec_cross(vec_sub(pb[1],pb[0]),vec_sub(pb[2],pb[0]))
        if norm(fn1)<2e-7 or norm(fn2)<2e-7 or unit_dot(fn1,fn2)<math.cos(math.radians(20)):continue
        for point in (a,b):
            left,right=ic[point],jc[point]
            if norm(vec_sub(pa[left],pb[right]))>1e-6:continue
            original1,original2=an[ani[i*3+left]],an[ani[j*3+right]]
            if min(norm(original1),norm(original2))<.99 or unit_dot(original1,original2)<math.cos(math.radians(.5)):
                source_hard_corners+=1;continue
            angle=math.degrees(math.acos(unit_dot(bn[bni[ii*3+left]],bn[bni[jj*3+right]])))
            compared+=1;maximum=max(maximum,angle)
            if angle>1.:broken+=1
    require(compared>1000,'Insufficient original smooth hull corner coverage')
    if enforce:require(broken==0,'Artificial normal discontinuity across a source-smooth shallow hull edge')
    return stable_measurement({'source_smooth_corners_compared':compared,'source_hard_or_invalid_corners_excluded':source_hard_corners,
      'candidate_dihedral_limit_degrees':20.,'source_normal_tolerance_degrees':.5,
      'new_breaks_over_one_degree':broken,'maximum_candidate_normal_difference_degrees':maximum})



def craftsmanship_record(body,kind,refiner):
    """Measure the decoded pocket air gaps and rear shell, without generator reports.

    The fixed source-space probes are inside each production door handle. A
    solid capsule or uncut body skin fails the third-ray-layer test even when
    a newly generated manifest has otherwise accepted its hashes.
    """
    from collections import Counter
    vertices,faces,_,_,_=refiner.geometry(body)
    centres={
        'hatchback':((-.2350281,.8202403),(.5650014,.8203539)),
        'suv':((-.41502465,.99034807),(.52499999,.99038577)),
        'pickup':((-.0149967,1.00049007),),
    }[kind]
    clearance_probe=.019 if kind=='pickup' else .017
    def layers(y,z,side):
        hits=[]
        for triangle in faces:
            a,b,c=[vertices[i] for i in triangle]
            denominator=(b[2]-c[2])*(a[1]-c[1])+(c[1]-b[1])*(a[2]-c[2])
            if abs(denominator)<1e-14:continue
            u=((b[2]-c[2])*(y-c[1])+(c[1]-b[1])*(z-c[2]))/denominator
            v=((c[2]-a[2])*(y-c[1])+(a[1]-c[1])*(z-c[2]))/denominator
            w=1-u-v
            if min(u,v,w)<-1e-8:continue
            x=side*(u*a[0]+v*b[0]+w*c[0])
            if x>.55:hits.append(round(x,7))
        result=[]
        for value in sorted(hits,reverse=True):
            if not result or result[-1]-value>2e-6:result.append(value)
        return result
    handles=[]
    for side in (-1,1):
        for y,z in centres:
            centre=layers(y,z,side)
            require(len(centre)>=3,'Grip front/back and actual pocket floor are missing')
            thickness=centre[0]-centre[1]
            require(.0095<thickness<.0105,'Pull bar must remain a slim 10 mm closed section')
            floors=[]
            for dy in (-.020,0.,.020):
                below=layers(y+dy,z-clearance_probe,side)
                above=layers(y+dy,z+clearance_probe,side)
                require(below and above,'Open handle pocket has no dark backing surface')
                floors.append((below[0]+above[0])*.5)
            floor=floors[1]
            require(abs(centre[2]-floor)<.00015,'Body skin still closes the finger pocket')
            require(abs(floor-(floors[0]+floors[2])*.5)<.00015,'Pocket floor is not a fitted plane')
            gap=centre[1]-floor
            require(.014<gap<.024,'Handle must have 14–24 mm of clear space behind the grip')
            rim=None
            if kind=='hatchback' and y<0:
                # The source shoulder bends across these narrow painted
                # lips. Probe inside the entire strip, not just its corners:
                # the retained door skin is the next ray layer underneath.
                y0,y1=y-.078,y+.078;z0,z1=z-.023,z+.023;c=.008
                outer=[(y0+c,z0),(y1-c,z0),(y1,z0+c),(y1,z1-c),
                       (y1-c,z1),(y0+c,z1),(y0,z1-c),(y0,z0+c)]
                inner=refiner.inset_outline(outer,.003);offsets=[]
                for i in range(8):
                    j=(i+1)%8
                    for along in (.25,.5,.75):
                        a=tuple(outer[i][k]+along*(outer[j][k]-outer[i][k]) for k in (0,1))
                        b=tuple(inner[i][k]+along*(inner[j][k]-inner[i][k]) for k in (0,1))
                        for across in (.25,.5,.75):
                            probe=tuple(a[k]+across*(b[k]-a[k]) for k in (0,1))
                            hits=layers(*probe,side)
                            require(len(hits)>=2,'Painted handle rim or retained supporting door skin is missing')
                            offset=hits[0]-hits[1]
                            require(abs(offset-.0006)<.00003,'Handle rim chord sinks into or floats above the source shoulder')
                            offsets.append(offset)
                rim={'interior_probes':len(offsets),'minimum_surface_offset':min(offsets),
                     'maximum_surface_offset':max(offsets)}
            handles.append({'side':side,'center_yz':[y,z],'bar_front':centre[0],
                'bar_back':centre[1],'floor':floor,'grip_depth':thickness,'finger_clearance':gap,
                'fitted_rim':rim})
    rear=None
    if kind in ('suv','pickup'):
        rear_y,half,sweep_min={'suv':(2.200000048,.933000024,.115),
                              'pickup':(2.699567047,.972999986,.130)}[kind]
        candidates=[]
        for part in refiner.components(vertices,faces):
            lo,hi=part['lo'],part['hi']
            if (len(part['faces'])>150 and hi[1]>rear_y-.002 and
                hi[2]<.70 and hi[0]-lo[0]>1.50):candidates.append(part)
        require(len(candidates)==1,'Expected one connected rear pressed bumper shell')
        shell=candidates[0];lo,hi=shell['lo'],shell['hi']
        edges=Counter(tuple(sorted((faces[fi][j],faces[fi][(j+1)%3])))
                      for fi in shell['faces'] for j in range(3))
        require(edges and all(n==2 for n in edges.values()),'Rear bumper shell has a boundary or nonmanifold edge')
        require(abs(hi[1]-rear_y)<1e-5,'Rear centre step/plate mounting depth changed')
        require(abs(hi[0]-half)<1e-5 and abs(lo[0]+half)<1e-5,'Rear bumper parking width changed')
        ends=[]
        for side in (-1,1):
            points=[vertices[i] for i in shell['vertices'] if vertices[i][0]*side>half-1e-5]
            require(points,'Rear tapered end cap missing')
            sweep=rear_y-max(p[1] for p in points)
            height=max(p[2] for p in points)-min(p[2] for p in points)
            require(sweep_min<sweep<.165,'Rear corner must turn into the quarter panel')
            require(height<(hi[2]-lo[2])*.91,'Rear end cap is still a full-height slab')
            ends.append({'side':side,'inward_sweep':sweep,'height':height})
        rear={'closed_shell_triangles':len(shell['faces']),'edge_incidence':2,
              'bounds':[lo,hi],'end_caps':ends,'centre_step_retained':True}
    return stable_measurement({'handles':handles,'actual_open_pockets':len(handles),'rear_bumper':rear})

def nonshading_geometry_digest(g,refiner):
    # Normals/tangent frames are intentionally excluded. Every coordinate,
    # triangle, UV corner and material assignment remains part of this hash.
    return sha(canonical(refiner.geometry(g)))


def record_vehicle(name, original, candidate, refiner):
    require(sha(original) == ORIGINALS[name][0], "Original source hash changed: " + name)
    old, current = refiner.Fbx(original), refiner.Fbx(candidate)
    require(old.encoded() == original and current.encoded() == candidate, "FBX binary roundtrip failed")
    old_metadata = metadata_digest(old)
    require(metadata_digest(current) == old_metadata, "Hierarchy, pivot or material metadata changed")
    original_nodes = {g.props[1].value.split("\0", 1)[0]: g for g in old.one("Objects").find("Geometry")}
    current_nodes = {g.props[1].value.split("\0", 1)[0]: g for g in current.one("Objects").find("Geometry")}
    require(original_nodes.keys() == current_nodes.keys(), "Geometry identities changed")
    models, parents, palettes = model_links(old)
    kind = KINDS[name]
    geometry = {}
    for label, source in original_nodes.items():
        asset = current_nodes[label]
        source_quality, asset_quality = quality(source, refiner, enforce_unit=False), quality(asset, refiner)
        require(asset.props[0].value == source.props[0].value, "Geometry ID changed")
        require(asset_quality["opposed_geometric_normals"] <= source_quality["opposed_geometric_normals"], "New inverted normal faces")
        model_id = parents[source.props[0].value]
        _, _, _, _, assigned = refiner.geometry(asset)
        require(max(assigned) < len(palettes[model_id]), "Material slot outside original palette")
        entry = {"id": source.props[0].value, "model_id": model_id,
                 "model_name": models[model_id].props[1].value.split("\0", 1)[0],
                 "source_model_properties": model_properties(models[model_id]),
                 "material_ids": palettes[model_id], "source": source_quality, "asset": asset_quality,
                 "numeric_sha256_1e8": numeric_digest(asset, refiner),"nonshading_geometry_sha256":nonshading_geometry_digest(asset,refiner)}
        if "_wheel_" in label:
            entry.update(reviewed_rubber_record(source, asset, kind, label, refiner))
            require(asset_quality["triangles"] <= source_quality["triangles"], "Wheel geometry budget increased")
            entry["orientation_audit"] = source_orientation_audit(source, asset, refiner)
        elif label.endswith("_windows"):
            body=next(node for key,node in current_nodes.items() if key.endswith("_body"))
            entry["authored_glazing"]=authored_glazing_record(body,asset,kind,refiner)
        elif label.endswith("_body"):
            entry["smooth_hull_normal_audit"]=authored_hull_normal_audit(source,asset,refiner)
            entry["orientation_audit"] = source_orientation_audit(source, asset, refiner)
            entry["craftsmanship"] = craftsmanship_record(asset,kind,refiner)
            if name=="1990s-pickup-truck":entry["actual_cab_bed_gap"]=actual_pickup_gap_record(asset,refiner)
        else:
            require(old._encode(source, 0) == current._encode(asset, 0), "Unrelated mesh changed")
        geometry[label] = entry
    before = sum(g["source"]["triangles"] for g in geometry.values())
    after = sum(g["asset"]["triangles"] for g in geometry.values())
    require(before == ORIGINALS[name][1] and after <= before and after <= CURRENT_TRIANGLE_CEILINGS[name],
            "Vehicle triangle budget increased beyond original or current shipped ceiling")
    for axle in AXLES:
        require(sum(label.endswith("_" + axle) for label in geometry) == 1, "Missing/duplicate axle")
    return {"source_sha256": ORIGINALS[name][0], "asset_sha256": sha(candidate),
            "asset_bytes": len(candidate),
            "source_triangles": before, "asset_triangles": after,
            "current_shipped_triangle_ceiling": CURRENT_TRIANGLE_CEILINGS[name],
            "physical_dimensions": physical_dimensions_record(current, kind, refiner),
            "source_metadata_sha256": old_metadata, "geometry": geometry}


def build_manifest(source_dir, asset_dir, generator_path):
    refiner = load_refiner(generator_path)
    return {"schema_version": 1, "geometry_revision": GEOMETRY_REVISION, "shading_revision":1, "original_revision": ORIGINAL_REVISION,
            "generator": {"path": str(GENERATOR_PATH), "sha256": sha(generator_path.read_bytes())},
            "numeric_quantization": 1e-8,
            "vehicles": {name: record_vehicle(name, (source_dir/(name+".fbx")).read_bytes(),
                                               (asset_dir/(name+".fbx")).read_bytes(), refiner)
                         for name in ORIGINALS}}


def verify_manifest(manifest, asset_dir, generator_path):
    require(manifest["schema_version"] == 1 and manifest["geometry_revision"] == GEOMETRY_REVISION and manifest.get("shading_revision")==1, "Unsupported geometry/shading manifest")
    require(manifest["original_revision"] == ORIGINAL_REVISION, "Source revision changed")
    require(set(manifest["vehicles"]) == set(ORIGINALS), "Unexpected revised vehicle set")
    require(manifest["generator"]["path"] == str(GENERATOR_PATH), "Unexpected generator path")
    require(manifest["generator"]["sha256"] == sha(generator_path.read_bytes()), "Generator provenance changed")
    refiner = load_refiner(generator_path)
    checked = []
    for name, expected in manifest["vehicles"].items():
        require(expected["source_sha256"] == ORIGINALS[name][0], "Source identity changed")
        require(expected["source_triangles"] == ORIGINALS[name][1], "Original triangle count changed")
        require(expected["current_shipped_triangle_ceiling"] == CURRENT_TRIANGLE_CEILINGS[name], "Current mesh budget changed")
        kind = KINDS[name]
        raw = (asset_dir/(name+".fbx")).read_bytes()
        require(len(raw) == expected["asset_bytes"] and sha(raw) == expected["asset_sha256"],
                "Reviewed asset size or hash changed: " + name)
        fbx = refiner.Fbx(raw)
        require(fbx.encoded() == raw, "FBX parse/write does not preserve original binary")
        require(metadata_digest(fbx) == expected["source_metadata_sha256"], "Source hierarchy/material metadata changed")
        actual = {g.props[1].value.split("\0", 1)[0]: g for g in fbx.one("Objects").find("Geometry")}
        require(actual.keys() == expected["geometry"].keys(), "Mesh identity set changed")
        models, parents, palettes = model_links(fbx)
        total = 0
        for label, g in actual.items():
            contract = expected["geometry"][label]
            measured = quality(g, refiner)
            require(g.props[0].value == contract["id"], "Geometry ID changed")
            require(parents[g.props[0].value] == contract["model_id"], "Geometry parent changed")
            require(model_properties(models[contract["model_id"]]) == contract["source_model_properties"], "Original pivots/transforms changed")
            require(palettes[contract["model_id"]] == contract["material_ids"], "Original material slots changed")
            require(measured["triangles"] == contract["asset"]["triangles"], "Triangle count changed")
            require(numeric_digest(g, refiner) == contract["numeric_sha256_1e8"], "Decoded geometry/normal/UV data changed")
            require(measured["opposed_geometric_normals"] <= contract["source"]["opposed_geometric_normals"], "New opposed normals")
            require(max(abs(a-b) for aa,bb in zip(measured["bounds"],contract["asset"]["bounds"]) for a,b in zip(aa,bb)) < 1e-6, "Mesh extent changed")
            if "orientation_audit" in contract:
                require(contract["orientation_audit"]["significant_reversals"] == 0, "Reviewed source winding audit failed")
                require(contract["orientation_audit"]["common_unique_uv_faces_compared"] > 0, "No source face winding evidence")
            require(nonshading_geometry_digest(g,refiner)==contract["nonshading_geometry_sha256"],"Geometry/UV/material data changed independently of shading")
            if "smooth_hull_normal_audit" in contract:
                audit=contract["smooth_hull_normal_audit"]
                require(audit["source_smooth_corners_compared"]>1000 and audit["new_breaks_over_one_degree"]==0,"Reviewed source-smooth normal continuity failed")
            if "authored_glazing" in contract:
                body=next(node for key,node in actual.items() if key.endswith("_body"))
                require(authored_glazing_record(body,g,kind,refiner)==contract["authored_glazing"],"Actual aperture/pillar geometry changed")
            if "craftsmanship" in contract:
                require(craftsmanship_record(g,kind,refiner)==contract["craftsmanship"],"Door pockets or rear bumper craftsmanship changed")
            if "actual_cab_bed_gap" in contract:
                require(actual_pickup_gap_record(g,refiner)==contract["actual_cab_bed_gap"],"Actual cab/bed air gap changed")
            if "_wheel_" in label:
                verify_reviewed_rubber(g, contract, kind, label, refiner)
                require(measured["triangles"] <= contract["source"]["triangles"], "Wheel triangle budget increased")
            total += measured["triangles"]
        require(total == expected["asset_triangles"] and total <= ORIGINALS[name][1] and total <= CURRENT_TRIANGLE_CEILINGS[name],
                "Whole-vehicle triangle budget exceeded")
        dimensions = physical_dimensions_record(fbx, kind, refiner)
        require(dimensions == expected["physical_dimensions"], "Actual vehicle/tyre/track dimensions changed")
        checked.append({"vehicle": name, "triangles": total, "original_triangles": ORIGINALS[name][1],
                        "current_shipped_triangle_ceiling": CURRENT_TRIANGLE_CEILINGS[name],
                        "geometry_nodes": len(actual), "original_axles_preserved": True,
                        "physical_dimensions_metres": dimensions["dimensions_metres"],
                        "track_width_metres": dimensions["track_width_metres"]})
    return checked


class VendorVehicleGeometry(unittest.TestCase):
    def test_reviewed_mesh_geometry_and_original_axle_contracts(self):
        manifest = json.loads((ROOT/MANIFEST_PATH).read_text())
        checked = verify_manifest(manifest, ROOT/ASSET_PATH, ROOT/GENERATOR_PATH)
        self.assertEqual(len(checked), 3)


if __name__ == "__main__":
    if "--generate" in sys.argv or "--check" in sys.argv:
        ap = argparse.ArgumentParser(description=__doc__)
        mode = ap.add_mutually_exclusive_group(required=True)
        mode.add_argument("--generate", action="store_true")
        mode.add_argument("--check", action="store_true")
        ap.add_argument("--source-dir", type=Path)
        ap.add_argument("--asset-dir", type=Path, default=ROOT/ASSET_PATH)
        ap.add_argument("--manifest", type=Path, default=ROOT/MANIFEST_PATH)
        ap.add_argument("--refiner", type=Path, default=ROOT/GENERATOR_PATH)
        args = ap.parse_args()
        if args.generate:
            if args.source_dir is None:
                ap.error("--generate requires the exact original --source-dir")
            manifest = build_manifest(args.source_dir, args.asset_dir, args.refiner)
            args.manifest.parent.mkdir(parents=True, exist_ok=True)
            args.manifest.write_text(json.dumps(manifest, indent=2) + "\n")
        else:
            manifest = json.loads(args.manifest.read_text())
        print(json.dumps({"status": "passed", "vehicles": verify_manifest(manifest, args.asset_dir, args.refiner)}))
    else:
        unittest.main()
