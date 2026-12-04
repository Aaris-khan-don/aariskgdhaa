#!/usr/bin/env python3
"""Original reproducible roadster: eight surfaces, bounded mesh, no textures."""
import argparse
from collections import defaultdict
from math import sin, cos, pi, sqrt, isfinite
from pathlib import Path
import re
import uuid

ROOT = Path(__file__).resolve().parents[2]
NAME = "AarisRoadBike"
PALETTE = {
    "Paint": (.06, .13, .22), "Tyre": (.035, .039, .044),
    "Rim": (.28, .31, .34), "Engine": (.075, .083, .092),
    "Seat": (.025, .030, .033), "Headlamp": (.32, .40, .48),
    "TailLamp": (.38, .012, .020), "Amber": (.55, .19, .018),
}
# Keep the existing imported submesh order as well as the material names.
SURFACE_ORDER = ("Tyre", "Rim", "Engine", "Seat", "Paint", "Amber", "Headlamp", "TailLamp")
verts, normals = [], []
faces = defaultdict(list)


def cross(a, b):
    return (a[1]*b[2]-a[2]*b[1], a[2]*b[0]-a[0]*b[2], a[0]*b[1]-a[1]*b[0])


def unit(v):
    length = sqrt(sum(q*q for q in v))
    if length < 1e-12:
        raise ValueError("Degenerate geometry normal")
    return tuple(q / length for q in v)


def add(material, points, triangles, smooth=True):
    """Explicit normals keep the same highlights with any OBJ importer default."""
    if not smooth:
        points, triangles = ([points[i] for t in triangles for i in t],
                             [(3*i, 3*i+1, 3*i+2) for i in range(len(triangles))])
    n = [[0., 0., 0.] for _ in points]
    for a, b, c in triangles:
        ab = tuple(points[b][j]-points[a][j] for j in range(3))
        ac = tuple(points[c][j]-points[a][j] for j in range(3))
        face = cross(ab, ac)
        if sum(q*q for q in face) < 1e-20:
            raise ValueError("Degenerate triangle in " + material)
        for i in (a, b, c):
            for j in range(3):
                n[i][j] += face[j]
    start = len(verts) + 1
    verts.extend(points)
    normals.extend(unit(v) for v in n)
    faces[material].extend(tuple(start+i for i in t) for t in triangles)


def basis(axis):
    axis = unit(axis)
    guide = (0, 1, 0) if abs(axis[1]) < .9 else (1, 0, 0)
    side = unit(cross(axis, guide))
    return axis, side, cross(axis, side)


def tube(material, a, b, radius, sides=10, end_radius=None):
    axis, side, up = basis(tuple(b[i]-a[i] for i in range(3)))
    points = []
    for p, r in ((a, radius), (b, radius if end_radius is None else end_radius)):
        for i in range(sides):
            t = 2*pi*i/sides
            points.append(tuple(p[j]+r*(cos(t)*side[j]+sin(t)*up[j]) for j in range(3)))
    tris = []
    for i in range(sides):
        j = (i+1) % sides
        tris.extend(((i, j, sides+i), (j, sides+j, sides+i)))
    add(material, points, tris)
    # Duplicate end vertices so flat machined ends do not soften the tube sides.
    add(material, points[:sides], [(0, i+1, i) for i in range(1, sides-1)], False)
    add(material, points[sides:], [(0, i, i+1) for i in range(1, sides-1)], False)


def ring(material, center, axis, profile, sides=32):
    axis, side, up = basis(axis)
    points = [tuple(center[j]+axis[j]*x+r*(cos(2*pi*u/sides)*side[j]+sin(2*pi*u/sides)*up[j])
                    for j in range(3)) for u in range(sides) for x, r in profile]
    count = len(profile)
    # Smooth around the wheel, retain machined creases across its profile.
    for v in range(count):
        band = [points[u*count+q] for u in range(sides) for q in (v,(v+1) % count)]
        triangles = []
        for u in range(sides):
            a, b = 2*u, 2*((u+1) % sides)
            triangles.extend(((a,b,a+1),(b,b+1,a+1)))
        add(material, band, triangles)


def box(material, center, size):
    cx, cy, cz = center
    x, y, z = (v/2 for v in size)
    points = [(cx+i*x, cy+j*y, cz+k*z) for i, j, k in
              ((-1,-1,-1),(1,-1,-1),(-1,1,-1),(1,1,-1),
               (-1,-1,1),(1,-1,1),(-1,1,1),(1,1,1))]
    triangles = ((0,2,1),(1,2,3),(4,5,6),(5,7,6),
                 (0,1,4),(1,5,4),(2,6,3),(3,6,7),
                 (0,4,2),(2,4,6),(1,3,5),(3,7,5))
    add(material, points, triangles, False)


def lens(center, radius, bulge, sides=24):
    # A shallow convex optical face in the existing Headlamp submesh. The dark
    # housing closes its back; front normals vary across the lens without alpha.
    cx, cy, cz = center
    points = [(cx+r*cos(2*pi*i/sides),cy+r*sin(2*pi*i/sides),cz+z)
              for r,z in ((radius,0),(radius*.55,bulge*.72)) for i in range(sides)]
    points.append((cx,cy,cz+bulge))
    triangles = []
    for i in range(sides):
        j = (i+1) % sides
        triangles.extend(((i,j,sides+i),(j,sides+j,sides+i),
                          (sides+i,sides+j,sides*2)))
    add("Headlamp",points,triangles)


def loft(material, sections, sides=16, lower_taper=1.0):
    """Joined cross-sections (z, centre-y, half-width, half-height), +Z forward."""
    points = []
    for z, cy, width, height in sections:
        for i in range(sides):
            angle = 2*pi*i/sides
            sy = sin(angle)
            taper = 1-(1-lower_taper)*max(0, -sy)
            points.append((width*cos(angle)*taper,
                           cy+height*(1 if sy >= 0 else -1)*abs(sy)**.72, z))
    triangles = []
    for r in range(len(sections)-1):
        for i in range(sides):
            a, b = r*sides+i, r*sides+(i+1) % sides
            c, d = a+sides, b+sides
            triangles.extend(((a,b,c),(b,d,c)))
    add(material, points, triangles)
    add(material, points[:sides], [(0,i+1,i) for i in range(1,sides-1)], False)
    add(material, points[-sides:], [(0,i,i+1) for i in range(1,sides-1)], False)


def tyre(cz, width, coarse=False):
    # One closed tyre with an inset bead, rounded sidewalls and shallow diagonal
    # tread channels. The grooves are geometry in the existing rubber surface.
    profile = ((-.88*width,.255),(-width,.285),(-.80*width,.318),
               (-.38*width,.329),(0,.332),(.38*width,.329),
               (.80*width,.318),(width,.285),(.88*width,.255),(0,.248))
    if coarse:
        profile = ((-.86*width,.253),(-width,.292),(-.54*width,.322),
                   (0,.332),(.54*width,.322),(width,.292),(.86*width,.253))
    sides, points = (24 if coarse else 40), []
    for u in range(sides):
        for x, radius in profile:
            groove = .0045 if not coarse and u % 4 == 1 and radius >= .318 else 0
            # Symmetric chevron: no alternating high-frequency metal sparkle.
            angle = 2*pi*u/sides + .035*abs(x)/width
            points.append((x, .332+(radius-groove)*cos(angle), cz+(radius-groove)*sin(angle)))
    triangles, count = [], len(profile)
    for u in range(sides):
        for v in range(count):
            a, b = u*count+v, ((u+1) % sides)*count+v
            c, d = u*count+(v+1) % count, ((u+1) % sides)*count+(v+1) % count
            triangles.extend(((a,b,c),(b,d,c)))
    add("Tyre", points, triangles)


def fender(cz, material, width, start=-1.22, end=1.22):
    # Thin arched panel follows the tyre; no inflated ellipsoid over the wheel.
    profile = ((-width,.352),(-width*.8,.362),(0,.368),
               (width*.8,.362),(width,.352),(0,.353))
    steps, points = 16, []
    for u in range(steps+1):
        angle = start+(end-start)*u/steps
        points.extend((x, .332+r*cos(angle), cz+r*sin(angle)) for x, r in profile)
    count = len(profile)
    # Separate inner/outer normals at the thin lip so the broad inner shell
    # cannot turn the visible upper-edge normals inward.
    for indices in ((0,1,2,3,4),(4,5,0)):
        band = [points[u*count+i] for u in range(steps+1) for i in indices]
        stride, triangles = len(indices), []
        for u in range(steps):
            for v in range(stride-1):
                a, b = u*stride+v, (u+1)*stride+v
                triangles.extend(((a,b,a+1),(b,b+1,a+1)))
        add(material, band, triangles)
    # Fan from the inner arch, not from an outer corner across this concavity.
    add(material, points[:count], [(count-1,i,i+1) for i in range(count-2)], False)
    add(material, points[-count:], [(count-1,i+1,i) for i in range(count-2)], False)


def brake(z, front):
    # Radial cutouts leave a true view through the front/rear rotor.
    x = -.079 if front else -.090
    outer = .151 if front else .117
    center = (x,.332,z)
    ring("Rim", center, (1,0,0),
         ((-.003,outer-.017),(-.003,outer),(.003,outer),(.003,outer-.017)), 24)
    ring("Engine", center, (1,0,0),
         ((-.004,.055),(-.004,outer-.036),(.004,outer-.036),(.004,.055)), 16)
    for i in range(8):
        t = 2*pi*i/8
        tube("Rim", (x,.332+(outer-.041)*cos(t),z+(outer-.041)*sin(t)),
             (x,.332+(outer-.014)*cos(t+.08),z+(outer-.014)*sin(t+.08)),
             .006, 5)
    box("Engine",(x-.023,.382,z-outer+.012),(.052,.078,.050 if front else .043))
    box("Rim",(x-.050,.386,z-outer+.020),(.009,.048,.027))


def build():
    # 1.47 m wheelbase, 0.86 m saddle, 2.13 m overall length: one coherent
    # compact roadster. All components remain inside the existing parking bay.
    for z, width in ((-.735,.080),(.735,.065)):
        tyre(z, width)
        ring("Rim", (0,.332,z), (1,0,0),
             ((-.052,.228),(-.058,.246),(-.045,.255),(.045,.255),(.058,.246),(.052,.228)), 24)
        ring("Engine", (0,.332,z), (1,0,0),
             ((-.047,.215),(-.047,.230),(.047,.230),(.047,.215)), 20)
        tube("Engine", (-.085,.332,z),(.085,.332,z),.053,12)
        for i in range(5):
            angle = 2*pi*i/5
            for offset in (-.085,.085):
                tube("Rim", (0,.332+.050*cos(angle),z+.050*sin(angle)),
                     (0,.332+.229*cos(angle+offset),z+.229*sin(angle+offset)),.012,6)
        brake(z, z > 0)

    # Dark swingarm, triangular frame, believable fork rake and exposed inner
    # stanchions. Alloy is reserved for machined portions, not the whole chassis.
    for sign in (-1,1):
        x = sign*.115
        tube("Engine", (x,.332,-.735),(x,.44,-.12),.030,8)
        tube("Engine", (x,.44,-.12),(x,.87,.30),.025,10)
        tube("Engine", (x,.87,.30),(x,.82,-.52),.024,10)
        tube("Engine", (x,.82,-.52),(x,.44,-.12),.023,10)
        tube("Engine", (sign*.11,.35,.735),(sign*.11,.61,.620),.030,10)
        tube("Rim", (sign*.11,.60,.624),(sign*.11,.89,.492),.021,10)
        tube("Engine", (sign*.11,.87,.500),(sign*.11,1.085,.405),.033,10)
        tube("Engine", (x,.40,-.64),(x,.82,-.41),.026,10)
        for n in range(3):
            t = .28+.21*n
            center = (x,.40+.42*t,-.64+.23*t)
            ring("Rim",center,(0,.42,.23),
                 ((-.006,.025),(-.006,.037),(.006,.037),(.006,.025)),8)
        tube("Engine",(sign*.105,1.035,.505),(sign*.27,1.08,.37),.019,10)
        tube("Rim",(sign*.27,1.08,.37),(sign*.35,1.08,.34),.019,10)
        tube("Seat",(sign*.35,1.08,.34),(sign*.43,1.08,.32),.025,10)
        tube("Rim",(sign*.30,1.07,.394),(sign*.411,1.057,.390),.006,7)
        tube("Engine",(sign*.32,1.085,.35),(sign*.38,1.265,.29),.010,8)
        # Compact mirrors: shallow black shell with a separate machined face.
        tube("Engine",(sign*.39,1.275,.285),(sign*.39,1.275,.267),.053,12)
        tube("Rim",(sign*.39,1.275,.266),(sign*.39,1.275,.263),.044,12)
        tube("Rim",(sign*.15,.40,-.15),(sign*.28,.40,-.15),.012,8)
        tube("Seat",(sign*.25,.40,-.15),(sign*.31,.40,-.15),.019,8)
    tube("Engine",(-.15,1.02,.435),(.15,1.02,.435),.026,10)
    tube("Engine",(-.14,.89,.492),(.14,.89,.492),.024,10)

    # Defined crankcase and separated cooling fins replace a round engine blob.
    box("Engine",(0,.62,.045),(.27,.27,.27))
    tube("Engine",(-.165,.485,-.055),(.165,.485,-.055),.140,20)
    for sign in (-1,1):
        tube("Rim",(sign*.166,.485,-.055),(sign*.174,.485,-.055),.092,12)
    for n in range(6):
        box("Engine",(0,.575+n*.029,.045),(.306,.008,.278))
    box("Engine",(0,.670,.236),(.262,.225,.030))
    for n in range(6):
        box("Rim",(0,.584+n*.035,.254),(.231,.006,.008))
    for x in (-.08,.08):
        tube("Rim",(x,.65,.19),(x,.40,.31),.022,10)
        tube("Rim",(x,.40,.31),(.205,.32,-.16),.022,10)
    tube("Rim",(.235,.35,-.20),(.275,.42,-.68),.054,12,.066)
    tube("Engine",(.275,.42,-.68),(.283,.435,-.765),.053,12)
    tube("Rim",(.283,.435,-.765),(.284,.437,-.778),.056,12)
    # Left-side roller chain follows the cast swingarm around two sprockets.
    for z, radius in ((-.735,.101),(-.19,.052)):
        ring("Engine",(-.128,.332,z),(1,0,0),
             ((-.009,radius-.018),(-.009,radius),(.009,radius),
              (.009,radius-.018)),10)
    for side in (-1,1):
        tube("Engine",(-.128,.332+.101*side,-.735),
             (-.128,.332+.052*side,-.19),.008,6)

    # Lower knee pockets, a continuous tank/saddle junction and a low tail cowl.
    loft("Paint",((-.37,.875,.090,.052),(-.28,.91,.158,.095),
                  (-.10,.93,.202,.132),(.10,.93,.198,.140),
                  (.27,.90,.136,.105),(.34,.875,.068,.055)),20,.80)
    loft("Seat",((-.91,.863,.100,.024),(-.79,.874,.149,.028),
                 (-.63,.863,.154,.026),(-.47,.827,.135,.022),
                 (-.34,.831,.095,.020)),16)
    loft("Paint",((-.955,.817,.070,.025),(-.85,.826,.136,.042),
                  (-.66,.808,.151,.046),(-.43,.793,.115,.041)),16)
    loft("Engine",((-.52,.747,.125,.045),(-.24,.751,.137,.066),
                   (-.16,.797,.117,.027)),12)
    # Flush filler cap adds a restrained specular landmark to the tank crown.
    tube("Engine",(0,1.067,.055),(0,1.073,.055),.036,16)
    tube("Rim",(0,1.074,.055),(0,1.076,.055),.028,16)
    fender(.735,"Paint",.088)
    fender(-.735,"Engine",.100,-1.25,.65)

    # Recessed circular lamp: dark can, machined bezel, reflector annulus, then
    # a small cool lens. No large emissive ellipsoid or additional light pass.
    tube("Engine",(0,.968,.485),(0,.968,.615),.108,24,.111)
    ring("Rim",(0,.968,.615),(0,0,1),
         ((-.006,.096),(-.006,.111),(.008,.111),(.014,.101),(.010,.092)),24)
    lens((0,.968,.620),.090,.006,24)
    ring("Engine",(0,.968,.627),(0,0,1),
         ((-.002,.032),(-.002,.044),(.004,.044),(.004,.032)),16)
    ring("Rim",(0,.968,.632),(0,0,1),
         ((-.002,.026),(-.002,.032),(.002,.032),(.002,.026)),16)
    lens((0,.968,.635),.025,.004,16)
    for y in (-.042,.042):
        box("Rim",(0,.968+y,.627),(.100,.006,.003))
    for sign in (-1,1):
        tube("Engine",(sign*.11,.93,.56),(sign*.205,.93,.585),.009,8)
        box("Engine",(sign*.223,.93,.585),(.047,.029,.042))
        box("Amber",(sign*.223,.93,.608),(.036,.019,.007))
        tube("Engine",(sign*.12,.795,-.89),(sign*.205,.795,-.93),.009,8)
        box("Engine",(sign*.223,.795,-.93),(.045,.028,.037))
        box("Amber",(sign*.223,.795,-.950),(.034,.017,.007))
    box("Engine",(0,.827,-.955),(.177,.047,.035))
    box("TailLamp",(0,.829,-.975),(.149,.024,.008))
    box("Engine",(0,.726,-.961),(.136,.130,.014))
    # Stand foot meets the wheel contact plane after the existing 3.5 degree
    # left lean; the physics root/parking collider stays upright and unchanged.
    tube("Engine",(-.13,.37,-.20),(-.34,.027,-.30),.014,8)
    box("Engine",(-.34,.024,-.30),(.055,.006,.044))


def build_far():
    # Preserve the roadster silhouette using four existing surfaces. Slots for
    # seat stitching, lenses, indicators, fin stacks and thin hardware drop out.
    for z, width in ((-.735,.080),(.735,.065)):
        tyre(z, width, coarse=True)
        ring("Rim",(0,.332,z),(1,0,0),
             ((-.045,.223),(-.046,.251),(.046,.251),(.045,.223)),16)
        for angle in range(0,360,72):
            t = angle*pi/180
            tube("Rim",(0,.332,z),(0,.332+.238*cos(t),z+.238*sin(t)),.014,5)
    loft("Paint",((-.36,.875,.09,.05),(-.23,.916,.18,.10),
                  (.09,.93,.195,.13),(.34,.875,.068,.055)),10,.80)
    loft("Engine",((-.94,.855,.10,.027),(-.76,.862,.15,.035),
                   (-.57,.844,.15,.032),(-.34,.827,.095,.025)),10)
    loft("Paint",((-.955,.817,.07,.025),(-.84,.821,.136,.04),
                  (-.43,.793,.115,.041)),8)
    for x in (-.11,.11):
        tube("Engine",(x,.34,.735),(x,1.07,.405),.027,6)
        tube("Engine",(x,.33,-.735),(x,.65,-.03),.027,6)
        tube("Engine",(x,.62,-.12),(x,.86,.29),.026,6)
        side = -1 if x < 0 else 1
        tube("Engine",(x,1.04,.45),(side*.43,1.08,.32),.018,6)
        tube("Engine",(side*.32,1.08,.35),(side*.38,1.275,.29),.009,5)
        tube("Engine",(side*.39,1.275,.285),(side*.39,1.275,.266),.05,8)
    box("Engine",(0,.62,.04),(.29,.28,.31))
    tube("Rim",(.20,.34,-.17),(.278,.42,-.75),.050,8,.063)
    tube("Rim",(0,.968,.486),(0,.968,.631),.102,12)
    fender(.735,"Paint",.087)
    tube("Engine",(-.13,.37,-.20),(-.34,.025,-.30),.013,6)


def write(out, name=NAME):
    triangles = sum(map(len, faces.values()))
    active = tuple(surface for surface in SURFACE_ORDER if surface in faces)
    if name == NAME and (set(active) != set(PALETTE) or triangles > 8500):
        raise ValueError("Eight-surface / 8500 triangle close bike budget exceeded")
    if name != NAME and (len(active) != 4 or triangles > 2400):
        raise ValueError("Four-surface / 2400 triangle distant bike budget exceeded")
    if not all(isfinite(q) for v in verts+normals for q in v):
        raise ValueError("Non-finite motorcycle geometry")
    # OBJ position and normal indices are independent. Weld repeated positions
    # while retaining separate normals at hard machined edges and tube endcaps.
    positions, directions, position_ids, normal_ids = [], [], [], []
    position_map, normal_map = {}, {}
    for point, normal in zip(verts, normals):
        for value, table, values, ids in ((point,position_map,positions,position_ids),
                                          (normal,normal_map,directions,normal_ids)):
            key = tuple(round(q,6) for q in value)
            if key not in table:
                table[key] = len(values)+1
                values.append(key)
            ids.append(table[key])
    if len(positions) > 5000:
        raise ValueError("Existing 5000 source-position bike budget exceeded")
    out.mkdir(parents=True, exist_ok=True)
    obj = out / (name+".obj")
    lines = ["# Aaris original roadster geometry - no third-party assets",
             "mtllib "+NAME+".mtl", "o "+name]
    lines.extend("v %.6f %.6f %.6f" % v for v in positions)
    lines.extend("vn %.6f %.6f %.6f" % n for n in directions)
    for material in active:
        lines.extend(("usemtl "+material, "s 1"))
        lines.extend("f "+" ".join("%d//%d" % (position_ids[i-1],normal_ids[i-1])
                                  for i in face) for face in faces[material])
    obj.write_text("\n".join(lines)+"\n")
    mtl = out / (NAME+".mtl")
    mtl.write_text("\n".join("newmtl %s\nKd %.3f %.3f %.3f\nKa 0 0 0\nKs 0.2 0.2 0.2\nNs 60\n" %
                             (name,*rgb) for name,rgb in PALETTE.items()).rstrip()+"\n")
    for path in (obj, mtl):
        meta = path.with_name(path.name+".meta")
        if meta.exists():
            continue  # Preserve the actual import contract and existing GUID.
        key = "aaris-original-roadside-bike-" + path.suffix
        if name != NAME:
            key += "-" + name
        guid = uuid.uuid5(uuid.NAMESPACE_URL,key).hex
        if path.suffix == ".obj":
            template = ROOT/"Assets/Resources/AarisVehicles/Authored/QuaterniusSports.obj.meta"
            original = template.read_text()
            meta.write_text(re.sub(r"(?m)^guid: [0-9a-f]{32}$", "guid: "+guid, original))
        else:
            meta.write_text("fileFormatVersion: 2\nguid: "+guid+"\n")
    print("ORIGINAL_BIKE_MODEL",len(positions),"positions",len(directions),"normals",
          triangles,"triangles",len(faces),"materials",obj.stat().st_size,"bytes")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output-dir",type=Path,default=ROOT/"Assets/Resources/AarisVehicles/Authored")
    args = parser.parse_args()
    build()
    write(args.output_dir.resolve())
    verts.clear()
    normals.clear()
    faces.clear()
    build_far()
    write(args.output_dir.resolve(), NAME + "_LOD1")
