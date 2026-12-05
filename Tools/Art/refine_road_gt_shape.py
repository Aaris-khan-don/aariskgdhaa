#!/usr/bin/env python3
"""Reproduce the metric GT body from the SHA-pinned original authored OBJ.

Run: python Tools/Art/refine_road_gt_shape.py ORIGINAL.obj --output /tmp/GT.obj
The output must be a new file; this tool never overwrites its source or assets.

The geometry revision fits the actual painted arches to the unchanged wheels,
forms taut bonnet/fender sheets and a chamfered rear deck, and rebuilds paint
normals with area/corner weighting plus splits at real sheet creases. Exposed
lamp bowls and grille bars are replaced with integrated optical details.
The ten active material slots remain in the same order, and the body stays
below the original 15,327-triangle budget. Cabin, roof, wheel meshes, axle
positions, and physics are not redesigned by this generator. Winding, area and
exported-normal checks run before the output is accepted. These geometric
checks complement, and do not replace, native Unity visual/fit evidence.
"""
import argparse
from collections import Counter
import hashlib
import json
import math
from pathlib import Path

EXPECTED_SOURCE_SHA256 = "a76c18ea8878b406b246251d2c53875c4c711bfb2142a50424038e3b5237aa0b"


def clamp(t, a=0.0, b=1.0):
    return max(a, min(b, t))


def smooth(a, b, x):
    t = clamp((x - a) / (b - a))
    return t * t * (3 - 2 * t)


def band(a, b, c, d, x):
    return smooth(a, b, x) * (1 - smooth(c, d, x))


def warp(point):
    x, y, z = point
    side = 1 if x >= 0 else -1
    ax = abs(x)

    # The current roof is already 1.188565 m in source space. Do not lower it.
    # The current center hood already follows a wedge plane. Move its front
    # third down 58 mm only beyond the complete original front wheel arches
    # (their largest z is 1.6784). The full optical assembly gets a rigid
    # shift: nonlinear variation through its microscopic fan triangles caused
    # folds in rejected proposals. Splitter/floor remain untouched below .20.
    nose = smooth(1.69, 1.99, z) * smooth(.20, .50, y)
    nose_delta = -.058 * nose

    # Define the upper rear haunch without stretching the tire-opening lip.
    # The original rear arch tops are below .788 m; every point at/below .80 m
    # is untouched by this portion. Roof/buttress tips are also masked out.
    rear = band(.52, .90, 2.03, 2.27, -z)
    upper = smooth(.800, .925, y) * (1 - smooth(1.025, 1.11, y))
    flank = smooth(.60, .84, ax)
    flare = .034 * rear * upper * flank
    deck_plane = .960 - .035 * max(0.0, -z - 1.45)
    deck_delta = clamp(deck_plane - y, -.035, .028) * .78
    deck_delta *= rear * upper * smooth(.43, .70, ax)

    # Preserve the existing waist: the current dark door returns include long
    # slender triangles that folded under an independent local waist squeeze.
    q = (x + side * flare,
         y + nose_delta + deck_delta, z)
    return q


def add(a, b):
    return tuple(x + y for x, y in zip(a, b))


def sub(a, b):
    return tuple(x - y for x, y in zip(a, b))


def mul(a, s):
    return tuple(x * s for x in a)


def dot(a, b):
    return sum(x * y for x, y in zip(a, b))


def cross(a, b):
    return (a[1]*b[2]-a[2]*b[1], a[2]*b[0]-a[0]*b[2], a[0]*b[1]-a[1]*b[0])


def length(a):
    return math.sqrt(dot(a, a))


def unit(a):
    size = length(a)
    if size < 1e-12:
        raise ValueError("Invalid normal")
    return mul(a, 1 / size)


def jacobian(p):
    # Centered difference; scale is far below any intended styling feature.
    h = 1e-5
    result = []
    for axis in range(3):
        a, b = list(p), list(p)
        a[axis] += h
        b[axis] -= h
        result.append(mul(sub(warp(a), warp(b)), 1 / (2 * h)))
    return result


def transform_normal(n, columns):
    a, b, c = columns
    # Cofactor columns = det(J) * J^-T. Orientation is checked separately.
    return unit(add(add(mul(cross(b, c), n[0]), mul(cross(c, a), n[1])),
                    mul(cross(a, b), n[2])))


def bounds(points):
    return [[min(p[k] for p in points), max(p[k] for p in points)] for k in range(3)]


ARCH_SURFACES = frozenset(("AarisPaint_RoadGT", "AarisRoadGT_Black"))
# (source longitudinal coordinate, outward displacement). Profiles were
# measured against the original painted opening, not a mirror-inclusive AABB.
FRONT_KNOTS = ((.885, 0.), (.97, .085), (1.07, .142), (1.17, .202), (1.27, .241),
               (1.37, .219), (1.47, .155), (1.57, .085), (1.678, .040), (1.78, 0.))
REAR_KNOTS = ((1.04, 0.), (1.13, .070), (1.23, .103), (1.33, .114), (1.43, .118),
              (1.53, .113), (1.63, .103), (1.73, .090), (1.87, .080), (2.08, 0.))


def arch_smooth(a, b, x):
    t = max(0., min(1., (x-a)/(b-a)))
    return t*t*(3.-2.*t)


def arch_band(a, b, c, d, x):
    return arch_smooth(a, b, x)*(1.-arch_smooth(c, d, x))


def slopes(knots):
    """Shape-preserving Hermite tangents, zero at a peak and either boundary."""
    h = [b[0]-a[0] for a, b in zip(knots, knots[1:])]
    delta = [(b[1]-a[1])/width for a, b, width in zip(knots, knots[1:], h)]
    values = [0.]
    for i in range(1, len(knots)-1):
        w1, w2 = 2*h[i]+h[i-1], h[i]+2*h[i-1]
        values.append(0. if delta[i-1]*delta[i] <= 0 else (w1+w2)/(w1/delta[i-1]+w2/delta[i]))
    values.append(0.)
    return tuple(values)


FRONT_SLOPES = slopes(FRONT_KNOTS)
REAR_SLOPES = slopes(REAR_KNOTS)


def profile(x, knots, tangent):
    if x <= knots[0][0]:
        return 0.
    if x >= knots[-1][0]:
        return 0.
    for i, ((a, c), (b, d)) in enumerate(zip(knots, knots[1:])):
        if x <= b:
            h = b-a
            t = (x-a)/h
            return ((2*t**3-3*t*t+1)*c + (t**3-2*t*t+t)*h*tangent[i]
                    + (-2*t**3+3*t*t)*d + (t**3-t*t)*h*tangent[i+1])
    raise AssertionError("Unreachable remap interval")


def arch_warp(point):
    """Position-only map for paint/black surfaces, composed before nose optics."""
    x, y, z = point
    ax = abs(x)
    vertical = arch_band(.20, .32, .82, .95, y)
    # Front bridge ends at Z=.880848; side intake ends at -Z=1.031704.
    # Outside the blend into the bonnet/haunch, this is a translation rather
    # than lateral compression. The real sheet/arch return thickness survives.
    # dx'/dx >= 1 because both displacement profiles and lateral ramps are
    # nonnegative and monotone in |x|. The Z/Y openings cannot change.
    front = profile(z, FRONT_KNOTS, FRONT_SLOPES)*arch_smooth(.50, .70, ax)
    rear = profile(-z, REAR_KNOTS, REAR_SLOPES)*arch_smooth(.90, .93, ax)
    shift = (front+rear)*vertical
    return (math.copysign(ax+shift, x), y, z)


def arch_jacobian(point):
    h = 1e-5
    columns = []
    for axis in range(3):
        left, right = list(point), list(point)
        left[axis] -= h
        right[axis] += h
        a, b = arch_warp(left), arch_warp(right)
        columns.append(tuple((b[k]-a[k])/(2*h) for k in range(3)))
    return columns



# Appended to the reviewed shape helper; all coordinates are source OBJ metres.

def connected_parts(positions,faces,material):
    parent=list(range(len(positions)))
    def root(i):
        while parent[i]!=i:parent[i]=parent[parent[i]];i=parent[i]
        return i
    lookup={};selected=[]
    for fi,(mat,corners) in enumerate(faces):
        if mat!=material:continue
        selected.append(fi)
        for vi,ni in corners:
            p=positions[vi]
            if p in lookup:parent[root(vi)]=root(lookup[p])
            else:lookup[p]=vi
    for fi in selected:
        a,b,c=[root(vi) for vi,ni in faces[fi][1]]
        parent[b]=parent[c]=a
    groups={}
    for fi in selected:groups.setdefault(root(faces[fi][1][0][0]),[]).append(fi)
    return list(groups.values())

def upper_skin_height(vertices,faces,x,z,surface='AarisPaint_RoadGT'):
    result=None
    for mat,corners in faces:
        if mat!=surface:continue
        a,b,c=[vertices[vi] for vi,ni in corners]
        det=(b[2]-c[2])*(a[0]-c[0])+(c[0]-b[0])*(a[2]-c[2])
        if abs(det)<1e-12:continue
        u=((b[2]-c[2])*(x-c[0])+(c[0]-b[0])*(z-c[2]))/det
        v=((c[2]-a[2])*(x-c[0])+(a[0]-c[0])*(z-c[2]))/det
        w=1-u-v
        if min(u,v,w)<-1e-6:continue
        y=u*a[1]+v*b[1]+w*c[1]
        if y>.35 and (result is None or y>result):result=y
    return result

def hood_weight(p):
    x,y,z=p
    return smooth(.84,1.02,z)*(1-smooth(2.18,2.255,z))*(1-smooth(.50,.54,abs(x)))*smooth(.42,.51,y)

def hood_height(x,z):
    # A restrained 3 mm crown sheds the old concave bowl highlight while
    # retaining the same taut longitudinal wedge and optical cutout margins.
    return .742-.180*(z-1.)-.003*(x/.50)**2

def finish_hood(mapped,faces,parts):
    before=list(mapped)
    primary=set(vi for fi in parts['AarisPaint_RoadGT'][15] for vi,ni in faces[fi][1])
    for vi in primary:
        x,y,z=mapped[vi];w=hood_weight((x,y,z))
        if w:mapped[vi]=(x,y+(hood_height(x,z)-y)*w,z)
    # The old long, thin reveal triangles fold when this sheet is flattened.
    # Replace that complete component with a narrow surface-fitted ribbon below.


def tauten_primary_shell(mapped, faces, parts):
    """Flatten the broad fender/deck sheets, retaining every authored opening.

    Native Unity photographs show the remaining inflated highlights outside
    the already planar central bonnet. Compress that inner fender sheet toward
    the bonnet wedge, then release the correction across a broad shoulder.
    A narrow 40 mm release cut diagonally across the original longitudinal
    triangles and created 42--74 degree folds. The 380 mm smooth release keeps
    their gradients continuous and never raises the front sheet into a bulge.
    At the rear, the deck is a broad plane with a short outboard chamfer rather
    than a continuously rolled cap. The actual separate wheel-arch returns,
    cabin, mirrors, lamps, splitter and diffuser are not moved by this pass.

    A positive vertical scale about the lower sheet preserves layered skin
    rather than snapping all vertices with the same X/Z onto one ceiling.
    """
    primary = parts['AarisPaint_RoadGT'][15]
    if len(primary) != 5584:
        raise ValueError('Unexpected GT primary shell topology')
    ids = {vi for fi in primary for vi, _ in faces[fi][1]}
    before = list(mapped)
    skin = [faces[fi] for fi in primary]
    cache = {}

    def top(x, z):
        key = (x, z)
        if key not in cache:
            cache[key] = upper_skin_height(before, skin, x, z)
        return cache[key]

    changes = []
    for vi in sorted(ids):
        x, y, z = before[vi]
        ax = abs(x)
        lateral = smooth(.49, .505, ax) * (1 - smooth(.60, .98, ax))
        front = band(.90, 1.02, 2.22, 2.26, z) * lateral
        rear = smooth(1.08, 1.25, -z)
        rear *= max(smooth(.43, .52, ax), smooth(1.89, 1.96, -z))
        if not front and not rear:
            continue
        ceiling = top(x, z)
        if ceiling is None:
            continue
        delta = 0.
        anchor = .40
        if front and ceiling > anchor + .05 and y > anchor:
            delta = clamp(hood_height(x, z) - ceiling, -.09, 0.) * front
        elif rear and ceiling > .82 and y > .805:
            anchor = .805
            deck = .958 - .015 * max(0., -z - 1.40)
            target = deck - 1.10 * max(0., ax - .88)
            delta = clamp(target - ceiling, -.035, .060) * rear
            delta *= smooth(.82, .91, ceiling)
        if not delta:
            continue
        scale = (ceiling + delta - anchor) / (ceiling - anchor)
        if not .65 < scale < 1.8:
            raise ValueError(('GT sheet scale is not safely positive', vi, scale))
        mapped[vi] = (x, anchor + (y-anchor)*scale, z)
        changes.append((vi, mapped[vi][1]-y))
    if not changes:
        raise ValueError('GT taut-sheet pass did not change any source vertices')
    return {'vertices': len(changes),
            'minimum_vertical_change': min(d for _, d in changes),
            'maximum_vertical_change': max(d for _, d in changes)}


def finish_cowl_fan(mapped, source, faces, parts):
    """Fair four interior cowl points while holding the actual window border.

    The arch-width remap bends a coarse original fan at the A-pillar foot.
    Solve its four interior heights from the fixed surrounding sheet using
    the triangle cotangent weights in X/Z. This linear-precise interpolation
    removes the pinched fold without moving an opening, outer return or cabin
    edge. Only Y changes; source indices and all original feature islands stay.
    """
    primary = parts['AarisPaint_RoadGT'][15]
    selected = sorted({vi for fi in primary for vi, _ in faces[fi][1]
                       if .72 < abs(source[vi][0]) < .80 and
                       .89 < source[vi][2] < .93 and .69 < source[vi][1] < .75})
    if len(selected) != 4:
        raise ValueError('Unexpected GT interior cowl fan topology')
    lookup = {vi: row for row, vi in enumerate(selected)}
    weights = {vi: {} for vi in selected}
    for fi in primary:
        ids = [vi for vi, _ in faces[fi][1]]
        if not any(vi in lookup for vi in ids):
            continue
        points = [(mapped[vi][0], mapped[vi][2]) for vi in ids]
        for k in range(3):
            a, b = ids[(k+1) % 3], ids[(k+2) % 3]
            u = tuple(points[(k+1) % 3][j]-points[k][j] for j in range(2))
            v = tuple(points[(k+2) % 3][j]-points[k][j] for j in range(2))
            area = abs(u[0]*v[1]-u[1]*v[0])
            if area <= 1e-12:
                raise ValueError('Collapsed GT cowl parameter triangle')
            cotangent = (u[0]*v[0]+u[1]*v[1])/area
            for left, right in ((a, b), (b, a)):
                if left in weights:
                    weights[left][right] = weights[left].get(right, 0.) + cotangent
    matrix = [[0.] * 5 for _ in selected]
    for row, vi in enumerate(selected):
        for neighbour, weight in weights[vi].items():
            matrix[row][row] += weight
            if neighbour in lookup:
                matrix[row][lookup[neighbour]] -= weight
            else:
                matrix[row][4] += weight * mapped[neighbour][1]
    # Four deterministic rows; no numerical package or changed runtime input.
    for column in range(4):
        pivot = max(range(column, 4), key=lambda row: abs(matrix[row][column]))
        matrix[column], matrix[pivot] = matrix[pivot], matrix[column]
        divisor = matrix[column][column]
        if abs(divisor) < 1e-12:
            raise ValueError('Singular GT cowl interpolation')
        matrix[column] = [value/divisor for value in matrix[column]]
        for row in range(4):
            if row == column:
                continue
            factor = matrix[row][column]
            matrix[row] = [a-factor*b for a, b in zip(matrix[row], matrix[column])]
    changes = []
    for row, vi in enumerate(selected):
        x, y, z = mapped[vi]
        delta = matrix[row][4]-y
        if not math.isfinite(delta) or abs(delta) > .015:
            raise ValueError(('GT cowl adjustment exceeded 15 mm', vi, delta))
        mapped[vi] = (x, matrix[row][4], z)
        changes.append(delta)
    return {'vertices': len(selected), 'minimum_vertical_change': min(changes),
            'maximum_vertical_change': max(changes)}

def seat_cowl_leading_return(mapped, faces, parts):
    """Seat the existing scuttle bridge on the actual adjoining body sheet.

    The original separate bridge overlaps the outer bonnet by 8--13 mm and
    reads as a raised flap below the A-pillar. Lower its forward overlap only;
    the windshield border, pillar and portion spanning the real opening stay.
    Applying one displacement to every layer at the same X/Z preserves the
    bridge's existing sheet thickness instead of flattening it into the hull.
    """
    primary=[faces[fi] for fi in parts['AarisPaint_RoadGT'][15]]
    bridge=parts['AarisPaint_RoadGT'][24]
    if len(bridge)!=212:raise ValueError('Unexpected GT scuttle bridge topology')
    skin=[faces[fi] for fi in bridge];before=list(mapped);changes=[]
    for vi in sorted({vi for fi in bridge for vi,ni in faces[fi][1]}):
        x,y,z=before[vi]
        weight=smooth(.66,.70,abs(x))*smooth(.835,.858,z)
        if not weight:continue
        body=upper_skin_height(before,primary,x,z)
        ceiling=upper_skin_height(before,skin,x,z)
        if body is None or ceiling is None:continue
        delta=min(0.,body+.0006-ceiling)*weight
        if delta<-.016:raise ValueError(('Scuttle seating exceeds 16 mm',vi,delta))
        if delta>=-1e-10:continue
        mapped[vi]=(x,y+delta,z);changes.append(delta)
    if not changes:raise ValueError('Scuttle overlap correction found no vertices')
    return {'vertices':len(changes),'maximum_lowering_metres':-min(changes),
            'windshield_and_pillar_vertices_preserved':True,
            'target_overlap_clearance_metres':.0006}


def seat_hidden_front_liners(mapped, faces, parts):
    """Keep the inboard wheel-house return underneath the refined paint.

    Three inner top points of the old liner protrude through the lowered
    fender by up to 14 mm. The visible outer ring and wheel aperture remain
    fixed. Lower only intruding inner points, then rebuild the affected trim
    normals from the actual faces. The tyre crown retains positive clearance.
    """
    primary=[faces[fi] for fi in parts['AarisPaint_RoadGT'][15]]
    selected=[]
    for index in (13,14):
        component=parts['AarisRoadGT_Black'][index]
        if len(component)!=60:raise ValueError('Unexpected GT front liner topology')
        selected.extend(component)
    changes=[]
    for vi in sorted({vi for fi in selected for vi,ni in faces[fi][1]}):
        x,y,z=mapped[vi]
        if abs(x)>=.88 or y<.60:continue
        ceiling=upper_skin_height(mapped,primary,x,z)
        if ceiling is None or y<ceiling-.003:continue
        target=ceiling-.003
        if y-target>.020 or target<.699:
            raise ValueError(('Liner seating violates hidden crown clearance',vi,y,target))
        mapped[vi]=(x,target,z);changes.append((vi,y-target))
    if len(changes)!=3:raise ValueError(('Unexpected front liner intrusion count',len(changes)))
    sums={}
    for fi in selected:
        corners=faces[fi][1];a,b,c=[mapped[vi] for vi,ni in corners]
        vector=cross(sub(b,a),sub(c,a))
        for key in corners:sums[key]=add(sums.get(key,(0.,0.,0.)),vector)
    return {key:unit(value) for key,value in sums.items()}, {
        'vertices':len(changes),'maximum_lowering_metres':max(d for _,d in changes),
        'paint_clearance_metres':.003,'outer_wheel_aperture_preserved':True,
        'minimum_modified_height_metres':min(mapped[vi][1] for vi,_ in changes)}


def rebuild_paint_normals(mapped,source_normals,faces):
    # Original normal indices keep authored hard boundaries. Weight actual
    # triangle area and corner angle so a broad steel sheet dominates tiny
    # rounded rim triangles instead of inheriting a soft clay-like normal.
    sums={}
    for material,corners in faces:
        if material!='AarisPaint_RoadGT':continue
        points=[mapped[vi] for vi,ni in corners]
        fv=cross(sub(points[1],points[0]),sub(points[2],points[0]))
        if length(fv)<1e-12:raise ValueError('Paint triangle collapsed')
        for k,key in enumerate(corners):
            e1=unit(sub(points[(k+1)%3],points[k]));e2=unit(sub(points[(k+2)%3],points[k]))
            angle=math.acos(clamp(dot(e1,e2),-1.,1.))
            sums[key]=add(sums.get(key,(0.,0.,0.)),mul(fv,angle))
    return {key:unit(value) for key,value in sums.items()}


def split_sheet_crease_normals(mapped, before, faces, primary):
    """Split only newly formed, real >=35-degree creases in the main sheet.

    Keep each original normal island. Within one island, join triangle fans
    across unchanged edges; stop at an edge that was previously smooth
    (<25 degrees) and now forms a deliberate sheet/return break. The split
    changes shading vertices only, with no extra triangles or material slots.
    """
    primary = set(primary)
    vectors, old_vectors, corner_weights, edges, keys = {}, {}, {}, {}, {}
    parent = {}

    def root(key):
        while parent[key] != key:
            parent[key] = parent[parent[key]]
            key = parent[key]
        return key

    for fi, (material, corners) in enumerate(faces):
        if material != 'AarisPaint_RoadGT':
            continue
        points = [mapped[vi] for vi, _ in corners]
        old = [before[vi] for vi, _ in corners]
        vector = cross(sub(points[1], points[0]), sub(points[2], points[0]))
        vectors[fi] = unit(vector)
        old_vectors[fi] = unit(cross(sub(old[1], old[0]), sub(old[2], old[0])))
        for ci, key in enumerate(corners):
            token = (fi, ci)
            parent[token] = token
            keys.setdefault(key, []).append(token)
            a = unit(sub(points[(ci+1)%3], points[ci]))
            b = unit(sub(points[(ci+2)%3], points[ci]))
            corner_weights[token] = mul(vector, math.acos(clamp(dot(a, b), -1., 1.)))
            edges.setdefault(tuple(sorted((key[0], corners[(ci+1)%3][0]))), []).append(fi)

    blocked, sharp_edges = set(), 0
    new_limit, old_limit = math.cos(math.radians(35)), math.cos(math.radians(25))
    for edge, adjacent in edges.items():
        if len(adjacent) != 2:
            continue
        a, b = adjacent
        point = mul(add(mapped[edge[0]], mapped[edge[1]]), .5)
        x, y, z = point
        relevant = (a in primary and b in primary and
                    ((.98 < z < 2.22 and .50 < abs(x) < .92 and y > .48) or
                     (z < -1.25 and y > .85)))
        sharp = (relevant and dot(vectors[a], vectors[b]) < new_limit and
                 dot(old_vectors[a], old_vectors[b]) > old_limit)
        if sharp:
            sharp_edges += 1
        for vi in edge:
            ca = next(i for i, (v, _) in enumerate(faces[a][1]) if v == vi)
            cb = next(i for i, (v, _) in enumerate(faces[b][1]) if v == vi)
            key = faces[a][1][ca]
            if key != faces[b][1][cb]:
                continue
            if sharp:
                blocked.add(key)
            else:
                parent[root((b, cb))] = root((a, ca))

    result, split_keys = {}, 0
    for key in sorted(blocked):
        groups = {}
        for token in keys[key]:
            groups.setdefault(root(token), []).append(token)
        if len(groups) < 2:
            continue
        split_keys += 1
        for group, tokens in groups.items():
            total = (0., 0., 0.)
            for token in tokens:
                total = add(total, corner_weights[token])
            normal = unit(total)
            for fi, ci in tokens:
                result[(fi, *key)] = (group, normal)
    return result, {'new_crease_edges': sharp_edges, 'split_source_normal_keys': split_keys,
                    'split_face_corners': len(result)}

class DetailWriter:
    def __init__(self,positions,normals,faces):
        self.positions=positions;self.normals=normals;self.faces=faces
    def polygon(self,points,material,outward,shading_normal=None):
        points=list(points)
        if dot(cross(sub(points[1],points[0]),sub(points[2],points[0])),outward)<0:points.reverse()
        first=len(self.positions);self.positions.extend(points)
        normal=unit(cross(sub(points[1],points[0]),sub(points[2],points[0])))
        ni=len(self.normals);self.normals.append(normal if shading_normal is None else shading_normal)
        for i in range(1,len(points)-1):
            ids=(first,first+i,first+i+1)
            if length(cross(sub(self.positions[ids[1]],self.positions[ids[0]]),sub(self.positions[ids[2]],self.positions[ids[0]])))<1e-12:continue
            self.faces.append((material,[(vi,ni) for vi in ids]))
    def quad(self,a,b,c,d,material,outward):self.polygon((a,b,c,d),material,outward)
    def prism(self,outline,depth,material,outward):
        a=list(outline);b=[add(p,depth) for p in a]
        self.polygon(a,material,outward);self.polygon(b,material,mul(outward,-1))
        for i in range(len(a)):
            j=(i+1)%len(a)
            n=cross(sub(a[j],a[i]),depth)
            self.quad(a[i],a[j],b[j],b[i],material,n)

Z_KNOTS=(2.025,2.044,2.060,2.085,2.105,2.125,2.145,2.165,2.185,2.205)
U_KNOTS=(0.,.25,.5,.75,1.)
# The taut shoulder increases the angle across the original lamp aperture.
# Four extra millimetres of real cavity depth retain the existing projector's
# full four-millimetre clearance from both the fitted skin and inner floor.
DEPTH=.044
PROBE=.00015


def x_limits(z):
    inner=.56-(z-2.025) if z<=2.060 else .525+(z-2.060)*(.010/.145)
    outer=.78+(z-2.025)/3 if z<=2.085 else .8-(z-2.085)/6
    return inner,outer


def triangle_height(points,x,z):
    a,b,c=points
    d=(b[2]-c[2])*(a[0]-c[0])+(c[0]-b[0])*(a[2]-c[2])
    if abs(d)<1e-14:return None
    u=((b[2]-c[2])*(x-c[0])+(c[0]-b[0])*(z-c[2]))/d
    v=((c[2]-a[2])*(x-c[0])+(a[0]-c[0])*(z-c[2]))/d
    if min(u,v,1-u-v)<-1e-7:return None
    return u*a[1]+v*b[1]+(1-u-v)*c[1]


class FittedHousing:
    def __init__(self,positions,faces,sign):
        self.sign=sign
        self.paint=[]
        for material,corners in faces:
            if material!='AarisPaint_RoadGT':continue
            p=tuple(positions[i] for i,n in corners)
            if min(q[2] for q in p)>2.206 or max(q[2] for q in p)<2.024:continue
            if min(q[1] for q in p)>.75 or max(q[1] for q in p)<.40:continue
            self.paint.append(p)
        self.cache={}
        self.skin_vertices=[]
        for z in Z_KNOTS:
            inner,outer=x_limits(z)
            for u in U_KNOTS:
                x=inner+u*(outer-inner)
                self.skin_vertices.append((sign*x,self.coons(u,z),z))
        self.triangles=[]
        nx=len(U_KNOTS)
        for k in range(len(Z_KNOTS)-1):
            for j in range(nx-1):
                a=k*nx+j;b=a+1;c=a+nx;d=c+1
                self.triangles.extend(((a,c,b),(b,c,d)))
        self.floor_vertices=[(x,y-DEPTH,z) for x,y,z in self.skin_vertices]
        # Walk the perimeter exactly once; no interior ceiling is emitted.
        self.perimeter=list(range(nx))
        self.perimeter += [k*nx+nx-1 for k in range(1,len(Z_KNOTS))]
        self.perimeter += list(range((len(Z_KNOTS)-1)*nx+nx-2,(len(Z_KNOTS)-1)*nx-1,-1))
        self.perimeter += [k*nx for k in range(len(Z_KNOTS)-2,0,-1)]

    def paint_height(self,x,z):
        key=(x,z)
        if key not in self.cache:
            hits=[height for triangle in self.paint if (height:=triangle_height(triangle,x,z)) is not None]
            if not hits:raise ValueError(('No actual paint outside the optical opening',x,z))
            height=max(hits)
            if not .40<height<.70:raise ValueError(('Invalid painted lip height',x,z,height))
            self.cache[key]=height
        return self.cache[key]

    def side(self,outer,z):
        x=x_limits(z)[int(outer)]
        return self.paint_height(self.sign*(x+(PROBE if outer else -PROBE)),z)

    def end(self,front,u):
        z=Z_KNOTS[-1] if front else Z_KNOTS[0]
        inner,outer=x_limits(z);x=inner+u*(outer-inner)
        return self.paint_height(self.sign*x,z+(PROBE if front else -PROBE))

    def coons(self,u,z):
        s=(z-Z_KNOTS[0])/(Z_KNOTS[-1]-Z_KNOTS[0])
        side=(1-u)*self.side(False,z)+u*self.side(True,z)
        back=self.end(False,u)-((1-u)*self.end(False,0)+u*self.end(False,1))
        front=self.end(True,u)-((1-u)*self.end(True,0)+u*self.end(True,1))
        return side+(1-s)*back+s*front

    def skin(self,x,z):
        for indices in self.triangles:
            height=triangle_height([self.skin_vertices[i] for i in indices],x,z)
            if height is not None:return height
        raise ValueError(('Optical point is outside the existing opening',x,z))

    def floor(self,x,z):return self.skin(x,z)-DEPTH

    def projector_center(self,center_x=.665,center_z=2.112):
        # The complete 82 mm ring and convex 68 mm crystal must fit between
        # floor+4 mm and virtual skin-4 mm. Solve one vertical center interval.
        offsets=[]
        for i in range(16):
            angle=2*math.pi*i/16
            for radius,axial in ((.041,0.),(.034,.0015),(.019,.009)):
                offsets.append((radius*math.cos(angle),.6*radius*math.sin(angle)+.8*axial,
                                -.8*radius*math.sin(angle)+.6*axial))
        offsets.append((0.,.8*.014,.6*.014))
        x=self.sign*center_x
        lower=max(self.floor(x+dx,center_z+dz)+.004-dy for dx,dy,dz in offsets)
        upper=min(self.skin(x+dx,center_z+dz)-.004-dy for dx,dy,dz in offsets)
        if lower>upper:raise ValueError(('Projector cannot fit between actual floor and fender',lower,upper))
        return (x,(lower+upper)/2,center_z),offsets,(lower,upper)

    def append_geometry(self,writer):
        for ids in self.triangles:
            writer.polygon([self.floor_vertices[i] for i in ids],'AarisRoadGT_Black',(0.,1.,0.))
        cx=self.sign*.665;cz=2.112
        for i,a in enumerate(self.perimeter):
            b=self.perimeter[(i+1)%len(self.perimeter)]
            p,q=self.skin_vertices[a],self.skin_vertices[b]
            inward=(cx-(p[0]+q[0])/2,0.,cz-(p[2]+q[2])/2)
            writer.quad(p,q,self.floor_vertices[b],self.floor_vertices[a],'AarisRoadGT_Black',inward)


def longitudinal_section(positions, faces, region, z):
    section = []
    for index in region:
        points = [positions[vertex] for vertex, _ in faces[index][1]]
        for a, b in zip(points, points[1:] + points[:1]):
            if min(a[2], b[2]) <= z <= max(a[2], b[2]) and abs(a[2]-b[2]) > 1e-9:
                section.append(add(a, mul(sub(b, a), (z-a[2])/(b[2]-a[2]))))
    return section


def seat_side_window_seals(writer, faces, parts):
    # The original side panes stop above the door and expose the painted
    # shelf under them. Seat a solid exterior belt seal between the two
    # actual source surfaces, without moving either pane or opening.
    stations = (-.398, -.31, -.19, -.065, .060, .20, .34, .49, .62, .738)
    for sign, pane_index, door_index in ((-1, 0, 22), (1, 1, 23)):
        pane = parts["AarisRoadGT_Glass"][pane_index]
        door = parts["AarisPaint_RoadGT"][door_index]
        glazing_normal = unit((sign*.83,.55,0))
        if len(pane) != 188 or len(door) != 259:
            raise ValueError("Unexpected GT side-window or door topology")
        edges = []
        for z in stations:
            glass = longitudinal_section(writer.positions, faces, pane, z)
            cap = longitudinal_section(writer.positions, faces, door, z)
            if not glass or not cap:
                raise ValueError("GT belt seal has no door/glass intersection")
            base = min(glass, key=lambda p: (p[1], -sign*p[0]))
            door_y = max(p[1] for p in cap)
            shoulder = max((p for p in cap if p[1] >= door_y-.044), key=lambda p: sign*p[0])
            upper = (base[0]+sign*.003, base[1]+.004, z)
            lower = (shoulder[0]+sign*.004, shoulder[1]-.004, z)
            seal = add(lower, mul(sub(upper, lower), .08))
            edges.append((upper, seal, lower))
        side = (sign,0,0)
        for (top_a, seal_a, base_a), (top_b, seal_b, base_b) in zip(edges, edges[1:]):
            writer.polygon((top_a, seal_a, seal_b), "AarisRoadGT_Glass", side, glazing_normal)
            writer.polygon((top_a, seal_b, top_b), "AarisRoadGT_Glass", side, glazing_normal)
            writer.polygon((seal_a, base_a, base_b), "AarisRoadGT_Black", side)
            writer.polygon((seal_a, base_b, seal_b), "AarisRoadGT_Black", side)


def trim_diffuser_fins(positions, faces, fins):
    # The four original box strakes keep their 12 triangles and attachment
    # plane. Taper their leading edges into the undertray, then expand to a
    # thin rear blade: a pressed diffuser rather than hanging rectangular tabs.
    for fin in fins:
        ids = {vertex for index in fin for vertex, _ in faces[index][1]}
        center = sum(positions[index][0] for index in ids) / len(ids)
        for index in ids:
            x, y, z = positions[index]
            rear = clamp((-z-1.87)/.405)
            width = .42 + .38*rear
            lower = .249 - .068*rear
            height = clamp((y-.181)/.109)
            positions[index] = (center+(x-center)*width,
                                lower+(.290-lower)*height,
                                -2.18+(z+2.18)*.60 if z < -2.18 else z)
    # Recompute split face normals after the actual taper. Source hard-edge
    # normal indices remain separate; a reused box normal would light the
    # sloped lower return incorrectly even when triangle winding is valid.
    sums = {}
    for fin in fins:
        for index in fin:
            corners = faces[index][1]
            a, b, c = [positions[vertex] for vertex, _ in corners]
            vector = cross(sub(b,a),sub(c,a))
            for key in corners:
                sums[key] = add(sums.get(key,(0.,0.,0.)),vector)
    return {key:unit(value) for key,value in sums.items()}


def fitted_bonnet_reveal(writer, positions, faces, contour):
    """Keep the narrow reveal on the real bonnet, including its sheet breaks.

    A metre-long endpoint chord can disappear below the bonnet. Clip each
    strip to the existing upper paint triangles instead; the generated points
    then follow exactly one plane and sit 0.7 mm above it. No new material or
    per-frame geometry is required.
    """
    def cross2(a,b):return a[0]*b[1]-a[1]*b[0]
    def clip(poly,a,b):
        direction=sub(b,a);result=[]
        for p,q in zip(poly,poly[1:]+poly[:1]):
            dp=cross2(direction,sub(p,a));dq=cross2(direction,sub(q,a))
            if dp>=-1e-12:result.append(p)
            if (dp<0)!=(dq<0):result.append(add(p,mul(sub(q,p),dp/(dp-dq))))
        clean=[]
        for p in result:
            if not clean or length(sub(p,clean[-1]))>1e-9:clean.append(p)
        if len(clean)>1 and length(sub(clean[0],clean[-1]))<1e-9:clean.pop()
        return clean
    triangles=[]
    for material,corners in list(faces):
        if material!='AarisPaint_RoadGT':continue
        points=[positions[vi] for vi,ni in corners]
        a,b,c=points;u,v=sub(b,a),sub(c,a)
        det=u[0]*v[2]-u[2]*v[0]
        if abs(det)<1e-12:continue
        projection=[(p[0],p[2]) for p in points]
        if cross2(sub(projection[1],projection[0]),sub(projection[2],projection[0]))<0:projection.reverse()
        box=(min(p[0] for p in projection),max(p[0] for p in projection),
             min(p[1] for p in projection),max(p[1] for p in projection))
        triangles.append((box,a,u,v,det,projection))
    first=len(writer.faces)
    for i,(x0,z0) in enumerate(contour):
        x1,z1=contour[(i+1)%len(contour)];dx,dz=x1-x0,z1-z0;size=math.hypot(dx,dz)
        ox,oz=-dz/size*.0012,dx/size*.0012
        strip=[(x0+ox,z0+oz),(x1+ox,z1+oz),(x1-ox,z1-oz),(x0-ox,z0-oz)]
        xlo,xhi=min(p[0] for p in strip),max(p[0] for p in strip)
        zlo,zhi=min(p[1] for p in strip),max(p[1] for p in strip)
        covered=0
        for box,a,u,v,det,projection in triangles:
            if box[1]<xlo or box[0]>xhi or box[3]<zlo or box[2]>zhi:continue
            poly=list(strip)
            for p,q in zip(projection,projection[1:]+projection[:1]):
                if len(poly)<3:break
                poly=clip(poly,p,q)
            if len(poly)<3:continue
            if abs(sum(cross2(p,q) for p,q in zip(poly,poly[1:]+poly[:1])))<2e-12:continue
            def project(xz):
                dx,dz=xz[0]-a[0],xz[1]-a[2]
                f=(dx*v[2]-v[0]*dz)/det;g=(u[0]*dz-dx*u[2])/det
                return (xz[0],a[1]+f*u[1]+g*v[1]+.0007,xz[1])
            center=tuple(sum(p[k] for p in poly)/len(poly) for k in (0,1))
            actual=upper_skin_height(positions,faces,*center)
            if actual is None or abs(project(center)[1]-.0007-actual)>1e-7:continue
            world=[project(p) for p in poly]
            # A centre fan retains all clipped boundary points while avoiding
            # a fan anchored on a collinear original triangle edge.
            middle=project(center)
            for p,q in zip(world,world[1:]+world[:1]):
                if length(cross(sub(p,middle),sub(q,middle)))>1e-11:
                    writer.polygon((middle,p,q),'AarisRoadGT_Black',(0,1,0))
            covered+=1
        if not covered:raise ValueError(('Bonnet reveal segment misses upper sheet',i))
    return len(writer.faces)-first


def new_lights_and_intakes(mapped,normals,faces,parts):
    housings={sign:FittedHousing(mapped,faces,sign) for sign in (-1,1)}
    remove=set()
    for part in (12,25,42,43):remove.update(parts['AarisRoadGT_Black'][part])
    for index in (4,5,6,7):remove.update(parts['AarisRoadGT_Chrome'][index])
    for part in parts['AarisRoadGT_ClearLens']:remove.update(part)
    for index in range(13):remove.update(parts['AarisRoadGT_Steel'][index])
    for part in parts['AarisRoadGT_RedLens']:remove.update(part)
    # Engine-deck ventilation uses the existing black material, no new slot.
    black_louvres=set(fi for index in range(2,12) for fi in parts['AarisPaint_RoadGT'][index])
    # Reuse the existing matte charcoal slot for the actual wheel-house
    # returns. Their former moderately metallic black slot reads as a wide
    # grey trim ring in direct daylight. Every unrelated black part stays.
    liner_faces=set()
    for index,count,front in ((13,60,True),(14,60,True),(15,56,False),(16,56,False)):
        component=parts['AarisRoadGT_Black'][index]
        if len(component)!=count:raise ValueError('Unexpected GT wheel-house return selector')
        points=[mapped[vi] for fi in component for vi,ni in faces[fi][1]]
        if not all(.60<abs(x)<1.15 and .10<y<.79 and
                   (.87<z<1.69 if front else -1.88<z<-1.01) for x,y,z in points):
            raise ValueError('GT wheel-house return left reviewed bounds')
        liner_faces.update(component)
    if len(liner_faces)!=232:raise ValueError('GT wheel-house return count changed')
    kept=[('AarisRoadGT_Interior' if i in liner_faces else 'AarisRoadGT_Black' if i in black_louvres else mat,corners)
          for i,(mat,corners) in enumerate(faces) if i not in remove]
    writer=DetailWriter(mapped,normals,kept)
    seat_side_window_seals(writer, faces, parts)
    for housing in housings.values():housing.append_geometry(writer)
    contour=[(-.475,1.024),(.475,1.024),(.495,1.044),(.495,2.146),
             (.475,2.174),(-.475,2.174),(-.495,2.146),(-.495,1.044)]
    fitted_bonnet_reveal(writer,mapped,kept,contour)
    # A compact upper rear vent band leaves a painted lower fascia instead
    # of the old full-height black board and its uneven silver decoration.
    rear_band=[(x,y,-2.308) for x,y in ((-.73,.805),(.73,.805),(.70,.592),
               (.52,.568),(-.52,.568),(-.70,.592))]
    writer.prism(rear_band,(0,0,.014),'AarisRoadGT_Black',(0,0,-1))
    # Finish the two plate fasteners in the shared bright metal slot.
    # The rear no longer submits a separate material for only these faces.
    for sign in (-1,1):
        bolt=[(sign*.184+.0048*math.cos(i*math.pi/4),.705+.0048*math.sin(i*math.pi/4),-2.315) for i in range(8)]
        writer.polygon(bolt,'AarisRoadGT_Chrome',(0,0,-1))
    for sign in (-1,1):
        # The fitted deep floor and returned walls form the dark housing.
        # Main projector: a compact ring and genuinely convex crystal.
        center_x=sign*.665;center_z=2.112
        center,_,_=housings[sign].projector_center()
        axis=unit((0,.80,.60));side=(1.,0.,0.);up=unit(cross(axis,side));count=16
        outer=[];inner=[];dome=[]
        for i in range(count):
            radial=add(mul(side,math.cos(2*math.pi*i/count)),mul(up,math.sin(2*math.pi*i/count)))
            outer.append(add(center,mul(radial,.041)))
            inner.append(add(add(center,mul(axis,.0015)),mul(radial,.034)))
            dome.append(add(add(center,mul(axis,.009)),mul(radial,.019)))
        for i in range(count):
            j=(i+1)%count
            writer.quad(outer[i],outer[j],inner[j],inner[i],'AarisRoadGT_Chrome',axis)
            writer.quad(inner[i],inner[j],dome[j],dome[i],'AarisRoadGT_ClearLens',axis)
        apex=add(center,mul(axis,.014))
        for i in range(count):
            writer.polygon((dome[i],dome[(i+1)%count],apex),'AarisRoadGT_ClearLens',axis)
        # Angular upper light guide plus its outer downward return.
        for (x0,z0),(x1,z1) in [((.568,2.050),(.760,2.050)),((.760,2.050),(.775,2.095))]:
            width=.006;dx,dz=x1-x0,z1-z0;size=math.hypot(dx,dz);ox,oz=-dz/size*width,dx/size*width
            points=[]
            for x,z in ((x0+ox,z0+oz),(x1+ox,z1+oz),(x1-ox,z1-oz),(x0-ox,z0-oz)):
                y=housings[sign].skin(sign*x,z)
                points.append((sign*x,y-.007,z))
            # Reuse the existing nonemissive white material for a visible
            # daylight guide; active-projector switching stays on ClearLens.
            writer.prism(points,(0,-.003,0),'AarisRoadGT_White',(0,1,0))
        # Split ruby rear signatures, inset into thin dark polygonal frames.
        rear=[(sign*x,y,-2.313) for x,y in ((.12,.805),(.72,.805),(.825,.832),(.79,.866),(.15,.866))]
        writer.prism(rear,(0,0,.010),'AarisRoadGT_Black',(0,0,-1))
        for low,high in ((.815,.829),(.843,.857)):
            lens=[(sign*x,y,-2.315) for x,y in ((.16,low),(.70,low),(.780,low+.016),(.758,high+.006),(.17,high))]
            writer.prism(lens,(0,0,.006),'AarisRoadGT_RedLens',(0,0,-1))
    return kept,len(remove)

def read_shape_source(path):
    raw=path.read_bytes()
    if hashlib.sha256(raw).hexdigest()!=EXPECTED_SOURCE_SHA256:raise ValueError('Unexpected reviewed GT source')
    positions=[];normals=[];faces=[];order=[];mat=None
    for line in raw.decode().splitlines():
        t=line.split()
        if not t:continue
        if t[0]=='v':positions.append(tuple(map(float,t[1:4])))
        elif t[0]=='vn':normals.append(tuple(map(float,t[1:4])))
        elif t[0]=='vt':raise ValueError('Unexpected UV data')
        elif t[0]=='usemtl':mat=t[1];order.append(mat)
        elif t[0]=='f':
            if len(t)!=4:raise ValueError('Non-triangle input')
            faces.append((mat,[(int(s.split('//')[0])-1,int(s.split('//')[1])-1) for s in t[1:]]))
    return positions,normals,faces,order

def main():
    parser=argparse.ArgumentParser(description='Metric GT: fitted arches, planar bonnet, integrated optical geometry and weighted normals. Original source is SHA-pinned.')
    parser.add_argument('source',type=Path);parser.add_argument('--output',type=Path,required=True)
    args=parser.parse_args()
    if args.output.exists() or args.output.resolve()==args.source.resolve():raise ValueError('Use a separate new candidate output')
    positions,normals,faces,order=read_shape_source(args.source)
    parts={mat:connected_parts(positions,faces,mat) for mat in order}
    mapped=[warp(p) for p in positions]
    arch_eligible={vi for material,corners in faces if material in ARCH_SURFACES for vi,ni in corners}
    protected={vi for material,corners in faces if material not in ARCH_SURFACES for vi,ni in corners}
    if any(length(sub(arch_warp(mapped[vi]),mapped[vi]))>1e-10 for vi in arch_eligible&protected):
        raise ValueError('Fender shaping would move a protected optical/cabin surface')
    before_arch=list(mapped)
    mapped=[arch_warp(p) if vi in arch_eligible else p for vi,p in enumerate(mapped)]
    finish_hood(mapped,faces,parts)
    before_taut = list(mapped)
    surfacing = tauten_primary_shell(mapped, faces, parts)
    cowl = finish_cowl_fan(mapped, positions, faces, parts)
    scuttle = seat_cowl_leading_return(mapped, faces, parts)
    liner_normals, liner_seating = seat_hidden_front_liners(mapped, faces, parts)
    fins = parts["AarisRoadGT_Black"][38:42]
    if len(fins) != 4 or any(len(fin) != 12 for fin in fins):
        raise ValueError("Unexpected GT lower diffuser fins")
    fin_normals = trim_diffuser_fins(mapped, faces, fins)
    fin_normals.update(liner_normals)
    weights=rebuild_paint_normals(mapped,normals,faces)
    crease_normals, crease_report = split_sheet_crease_normals(
        mapped, before_taut, faces, parts['AarisPaint_RoadGT'][15])
    transformed=[];look={};newfaces=[];hemisphere_splits=0
    for fi, (material,corners) in enumerate(faces):
        cc=[]
        points = [mapped[vi] for vi, _ in corners]
        geometric = unit(cross(sub(points[1], points[0]), sub(points[2], points[0])))
        for vi,ni in corners:
            crease = crease_normals.get((fi, vi, ni))
            key=(vi,ni,material=='AarisPaint_RoadGT', None if crease is None else crease[0])
            if key in look:
                value = transformed[look[key]]
            else:
                value = crease[1] if crease is not None else (weights.get((vi,ni)) if material=='AarisPaint_RoadGT' else fin_normals.get((vi,ni)))
                if value is None:
                    value=transform_normal(normals[ni],jacobian(positions[vi]))
                    if vi in arch_eligible:value=transform_normal(value,arch_jacobian(before_arch[vi]))
            if material == 'AarisPaint_RoadGT' and dot(value, geometric) <= 0:
                # A very thin original buttress triangle has a weighted corner
                # outside its own hemisphere. Give that corner a true split;
                # a positive three-corner average alone hid the defect.
                key = (*key, fi)
                value = geometric
                hemisphere_splits += 1
            if key not in look:
                look[key]=len(transformed);transformed.append(value)
            cc.append((vi,look[key]))
        newfaces.append((material,cc))
    mapped,transformed=list(mapped),list(transformed)
    newfaces,removed=new_lights_and_intakes(mapped,transformed,newfaces,parts)
    source_faces={tuple(vi for vi,ni in corners):[positions[vi] for vi,ni in corners] for mat,corners in faces}
    reversals=0;minimum=1.;bad_normals=[]
    for i,(material,corners) in enumerate(newfaces):
        a,b,c=[mapped[vi] for vi,ni in corners]
        vector=cross(sub(b,a),sub(c,a))
        if length(vector)<1e-11:raise ValueError(('Degenerate final triangle',i,material))
        old=source_faces.get(tuple(vi for vi,ni in corners))
        if old is not None:
            old_vector=cross(sub(old[1],old[0]),sub(old[2],old[0]))
            if length(old_vector)>1e-10:
                # Large genuine panel rotations are allowed only while their
                # actual triangle orientation remains in the original hemisphere.
                if dot(old_vector,vector)<=0:reversals+=1
                minimum=min(minimum,length(vector)/length(old_vector))
        score=dot(vector,add(add(transformed[corners[0][1]],transformed[corners[1][1]]),transformed[corners[2][1]]))
        if score<=0:bad_normals.append((i,material,score))
        if any(dot(vector, transformed[ni]) <= 0 for _, ni in corners):
            raise ValueError(('Opposed individual corner normal', i, material))
    if bad_normals:raise ValueError(('Opposed corner normals',bad_normals[:20],len(bad_normals)))
    if reversals:raise ValueError(('Retained triangle orientation reversed',reversals))
    if len(newfaces)>15327:raise ValueError('GT body triangle budget increased')
    used=sorted({vi for material,corners in newfaces for vi,ni in corners});ids={vi:i+1 for i,vi in enumerate(used)}
    lines=['# Aaris GT automotive revision: actual geometry and fitted optical surfaces','mtllib AarisRoadGT.mtl','o AarisRoadGT_body','s 1']
    lines+=['v %.9f %.9f %.9f'%mapped[vi] for vi in used]
    used_n=sorted({ni for material,corners in newfaces for vi,ni in corners});nids={ni:i+1 for i,ni in enumerate(used_n)}
    lines+=['vn %.9f %.9f %.9f'%transformed[ni] for ni in used_n]
    for mat in order:
        group=[corners for material,corners in newfaces if material==mat]
        if mat == 'AarisRoadGT_Steel':
            if group:
                raise ValueError('Separate plate fastener material survived')
            continue
        if not group:raise ValueError('Lost material slot '+mat)
        lines.append('usemtl '+mat)
        lines+=['f '+' '.join('%d//%d'%(ids[vi],nids[ni]) for vi,ni in corners) for corners in group]
    args.output.parent.mkdir(parents=True,exist_ok=True);args.output.write_text('\n'.join(lines)+'\n')
    print(json.dumps({'body_triangles_before':len(faces),'body_triangles_after':len(newfaces),'old_optical_triangles_removed':removed,'vertices':len(used),'normals':len(used_n),'bounds':bounds([mapped[vi] for vi in used]),'candidate_sha256':hashlib.sha256(args.output.read_bytes()).hexdigest(),'opposed_normals':len(bad_normals),'retained_triangle_reversals':reversals,'minimum_triangle_area_ratio':minimum,'taut_sheet_surfacing':surfacing,'cowl_fan':cowl,'scuttle_seating':scuttle,'front_liner_seating':liner_seating,'wheelhouse_material_faces':232,'taut_sheet_normals':crease_report,'individual_hemisphere_splits':hemisphere_splits},indent=2))

if __name__=='__main__':main()
