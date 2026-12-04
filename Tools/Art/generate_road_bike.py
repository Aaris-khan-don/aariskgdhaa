#!/usr/bin/env python3
"""Original reproducible roadster: eight surfaces, bounded mesh, one tiny tyre normal."""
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
tyre_uvs = {}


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


def tube(material, a, b, radius, sides=10, end_radius=None, capped=True):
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
    # Joined structural tubes bury their ends in another part; only exposed
    # ends need cap triangles. Flat cap normals never soften the tube sides.
    if capped:
        add(material, points[:sides], [(0, i+1, i) for i in range(1, sides-1)], False)
        add(material, points[sides:], [(0, i, i+1) for i in range(1, sides-1)], False)


def curved_pipe(material, points, radius, sides=8):
    """Continuous swept header, with smooth bends and no intersecting elbows."""
    vertices, previous_side = [], None
    for i, p in enumerate(points):
        before, after = points[max(0, i-1)], points[min(len(points)-1, i+1)]
        axis, side, up = basis(tuple(after[j]-before[j] for j in range(3)))
        if previous_side is not None:
            dot = sum(axis[j]*previous_side[j] for j in range(3))
            projected = tuple(previous_side[j]-axis[j]*dot for j in range(3))
            if sum(q*q for q in projected) > 1e-8:
                side = unit(projected)
                up = cross(axis,side)
        previous_side = side
        for k in range(sides):
            t = 2*pi*k/sides
            vertices.append(tuple(p[j]+radius*(cos(t)*side[j]+sin(t)*up[j]) for j in range(3)))
    faces = []
    for i in range(len(points)-1):
        for k in range(sides):
            a, b = i*sides+k, i*sides+(k+1) % sides
            faces.extend(((a,b,a+sides),(b,b+sides,a+sides)))
    add(material, vertices, faces)


def cast_spoke(z, angle, side):
    # Hub sits inboard of the outer rim: actual wheel dish, not a flat
    # stick welded to a disc. The broad cast blade tapers toward its tip.
    points = []
    for radius, x, width in ((.052,.016,.020),(.145,.026,.014),(.231,.047,.009)):
        a = angle + .14*(radius/.231)
        for depth, tangent in ((-.004,-width),(-.004,width),(.004,width),(.004,-width)):
            points.append((side*(x+depth),
                .332+radius*cos(a)-tangent*sin(a),z+radius*sin(a)+tangent*cos(a)))
    triangles = []
    for level in range(2):
        for k in range(4):
            a, b = level*4+k, level*4+(k+1) % 4
            triangles.extend(((a,b,a+4),(b,b+4,a+4)))
    triangles.extend(((0,2,1),(0,3,2),(8,9,10),(8,10,11)))
    if side < 0:
        triangles = [(a,c,b) for a,b,c in triangles]
    add("Rim",points,triangles,False)


def formed_tank():
    # Smooth crown, distinct shoulder and knee-pocket creases. A tank is a
    # pressed shell: one ellipse cannot express its flat side and tight seam.
    # Draw the rear presswork down into the nose of the saddle. Additional
    # cross-section at the knee pocket keeps the top highlight continuous.
    sections = ((-.407,.853,.091,.046),(-.315,.890,.141,.080),
                (-.211,.916,.181,.111),(-.09,.925,.198,.127),
                (.10,.925,.194,.133),(.27,.895,.134,.101),
                (.34,.875,.068,.055))
    profile = ((1,.08),(.88,.68),(.55,.95),(0,1),(-.55,.95),(-.88,.68),
               (-1,.08),(-.83,-.58),(-.44,-.90),(0,-1),(.44,-.90),(.83,-.58))
    all_points = [(x*w,cy+y*h,z) for z,cy,w,h in sections for x,y in profile]
    for band in ((1,2,3,4,5),(5,6,7),(7,8,9,10,11),(11,0,1)):
        points = [all_points[i*12+k] for i in range(len(sections)) for k in band]
        triangles, stride = [], len(band)
        for i in range(len(sections)-1):
            for k in range(stride-1):
                a, b = i*stride+k, i*stride+k+1
                triangles.extend(((a,b,a+stride),(b,b+stride,a+stride)))
        add("Paint",points,triangles)
    add("Paint",all_points[:12],[(0,i+1,i) for i in range(1,11)],False)
    add("Paint",all_points[-12:],[(0,i,i+1) for i in range(1,11)],False)


def finned_cylinder(x):
    # Air-cooled parallel twin, canted forward as a mechanical assembly.
    # Each fin has a real narrow edge and an inset cylindrical root.
    axis = unit((0,.94,.34))
    base = (x,.540,-.015)
    tube("Engine",base,tuple(base[j]+axis[j]*.173 for j in range(3)),.060,10,capped=False)
    for i in range(4):
        center = tuple(base[j]+axis[j]*(.024+i*.033) for j in range(3))
        ring("Engine",center,axis,((-.003,.059),(-.003,.083),(.003,.083),(.003,.059)),10,closed=False)
    head = tuple(base[j]+axis[j]*.175 for j in range(3))
    # Rocker covers taper at both ends rather than reading as striped bricks.
    ring("Engine",head,axis,((-.025,.061),(-.017,.078),(.013,.078),(.025,.061)),10,closed=False)
    tube("Engine",tuple(head[j]+axis[j]*.025 for j in range(3)),
         tuple(head[j]+axis[j]*.034 for j in range(3)),.060,8)


def engine():
    # Offset crankcase and smaller side covers give a manufactured silhouette.
    tube("Engine",(-.145,.470,-.060),(.145,.470,-.060),.134,16)
    for side in (-1,1):
        ring("Engine",(side*.145,.470,-.060),(side,0,0),
             ((0,.110),(.009,.124),(.018,.111),(.018,.045)),16,closed=False)
        tube("Engine",(side*.163,.470,-.060),(side*.170,.470,-.060),.102,12)
        tube("Rim",(side*.171,.470,-.060),(side*.173,.470,-.060),.040,10)
        for a in (pi*.25,pi*.85,pi*1.45):
            y, z = .470+.096*cos(a), -.060+.096*sin(a)
            tube("Rim",(side*.171,y,z),(side*.176,y,z),.008,6,capped=False)
        finned_cylinder(side*.073)
    # Short sump and dark intake fill the functional space beneath the tank.
    loft("Engine",((-.18,.356,.108,.030),(-.05,.340,.119,.035),
                   (.06,.354,.095,.026)),8)
    loft("Engine",((-.22,.680,.119,.048),(-.12,.714,.134,.063),
                   (-.02,.710,.111,.047)),8)
    for x in (-.073,.073):
        curved_pipe("Rim",((x,.680,.121),(x,.648,.190),(x,.580,.232),
            (x,.470,.238),(x+.020,.373,.186),(x*.45+.145,.329,.057),
            (.203,.330,-.168)),.019,8)


def ring(material, center, axis, profile, sides=32, closed=True):
    axis, side, up = basis(axis)
    points = [tuple(center[j]+axis[j]*x+r*(cos(2*pi*u/sides)*side[j]+sin(2*pi*u/sides)*up[j])
                    for j in range(3)) for u in range(sides) for x, r in profile]
    count = len(profile)
    # Smooth around the wheel, retain machined creases across its profile.
    for v in range(count if closed else count-1):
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


def headlamp():
    # Open the can's front so the reflector has physical depth. A sealed grey
    # face over this opening would hide the entire bowl in an opaque material.
    tube("Engine",(0,.968,.485),(0,.968,.615),.108,24,.111,capped=False)
    back = [(.108*cos(2*pi*i/24),.968+.108*sin(2*pi*i/24),.485) for i in range(24)]
    add("Engine",back,[(0,i+1,i) for i in range(1,23)],False)
    # Outer bezel flows into a recessed, polished reflector. The profile runs
    # from outside to inside so its front-facing optical surface winds outward.
    ring("Rim",(0,.968,.615),(0,0,1),
         ((0,.111),(.012,.110),(.014,.100),(.006,.098),
          (-.010,.090),(-.037,.060),(-.045,.032)),24,closed=False)
    # Only the small, curved projector occupies the opaque lens slot. Its
    # dark collar and the surrounding bright bowl remain separate visible parts.
    tube("Engine",(0,.968,.566),(0,.968,.601),.038,16)
    ring("Rim",(0,.968,.601),(0,0,1),
         ((-.002,.039),(.004,.039),(.006,.031),(.003,.030)),16,closed=False)
    lens((0,.968,.605),.030,.009,16)
    # Narrow upper/lower optical bars have support behind them, avoiding a
    # broad flat lens or a bright floating strip across the reflector opening.
    for y in (-.057,.057):
        box("Engine",(0,.968+y,.609),(.113,.008,.006))
        box("Headlamp",(0,.968+y,.6135),(.104,.0035,.003))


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
               (.80*width,.318),(width,.285),(.88*width,.255))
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
    start = len(verts) + 1
    add("Tyre", points, triangles)
    # UV seams are independent OBJ corner indices: source positions/normals and
    # the physical rolling envelope remain exactly as authored. Ten repeated
    # tiles contain twenty main staggered drainage channels per circumference.
    for u in range(sides):
        for v in range(count):
            tyre_uvs[start+u*count+v] = (v/(count-1),10*u/sides)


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
         ((-.004,.055),(-.004,outer-.036),(.004,outer-.036),(.004,.055)), 12)
    for i in range(8):
        t = 2*pi*i/8
        tube("Rim", (x,.332+(outer-.041)*cos(t),z+(outer-.041)*sin(t)),
             (x,.332+(outer-.014)*cos(t+.08),z+(outer-.014)*sin(t+.08)),
             .006, 5)
    box("Engine",(x-.023,.382,z-outer+.012),(.052,.078,.050 if front else .043))
    box("Rim",(x-.050,.386,z-outer+.020),(.009,.048,.027))


def mirror(side, distant=False):
    # Convex glass faces the rider. The pod sweeps outboard from the stalk
    # with a cast return on its leading face and a narrow black surround.
    contour = ((-.059,-.014),(-.041,-.033),(.040,-.031),(.068,-.014),
               (.064,.015),(.043,.033),(-.038,.026),(-.059,.008))
    points = []
    for scale, depth in ((.74,.017),(1,0),(.88,-.004)):
        for x,y in contour:
            points.append((side*(.353+x*scale),1.218+y*scale+.16*x,
                           .287+depth+.25*x))
    count = len(contour)
    shell = [(0,i,i+1) for i in range(1,count-1)]
    for row in range(2):
        for i in range(count):
            a,b=row*count+i,row*count+(i+1)%count
            shell.extend(((a,a+count,b),(b,a+count,b+count)))
    if side < 0:
        shell = [(a,c,b) for a,b,c in shell]
    add("Engine",points,shell,False)
    face = [(0,i+1,i) if side>0 else (0,i,i+1) for i in range(1,count-1)]
    add("Engine" if distant else "Rim",points[-count:],face,False)


def side_covers():
    # The rear subframe carries a pair of stamped airbox covers. Their
    # upper lips meet the saddle, with clearance around the rear shock.
    outline = [(-.568,.793),(-.462,.813),(-.210,.792),(-.148,.742),
               (-.259,.635),(-.365,.627)]
    for sign in (-1,1):
        rim = [(sign*.113,y,z) for z,y in outline]
        ridge = [(sign*.143,.746,-.383)]
        corners = [(i,(i+1)%len(rim),len(rim)) for i in range(len(rim))]
        if sign < 0:
            corners = [(b,a,c) for a,b,c in corners]
        add("Paint",rim+ridge,corners,False)


def build():
    # 1.47 m wheelbase, 0.86 m saddle, 2.13 m overall length: one coherent
    # compact roadster. All components remain inside the existing parking bay.
    for z, width in ((-.735,.080),(.735,.065)):
        tyre(z, width)
        ring("Rim", (0,.332,z), (1,0,0),
             ((-.052,.228),(-.058,.246),(-.045,.255),(.045,.255),(.058,.246),(.052,.228)), 24)
        ring("Engine", (0,.332,z), (1,0,0),
             ((-.047,.215),(-.047,.230),(.047,.230),(.047,.215)), 16)
        tube("Engine", (-.065,.332,z),(.065,.332,z),.053,8)
        for i in range(5):
            angle = 2*pi*i/5
            for side in (-1,1):
                cast_spoke(z,angle,side)
        brake(z, z > 0)

    # Dark swingarm, triangular frame, believable fork rake and exposed inner
    # stanchions. Alloy is reserved for machined portions, not the whole chassis.
    for sign in (-1,1):
        x = sign*.115
        tube("Engine", (x,.332,-.735),(x,.44,-.12),.024,8,capped=False)
        tube("Engine", (x,.44,-.12),(x,.87,.30),.018,8,capped=False)
        tube("Engine", (x,.87,.30),(x,.82,-.52),.017,8,capped=False)
        tube("Engine", (x,.82,-.52),(x,.44,-.12),.017,8,capped=False)
        tube("Engine", (sign*.11,.35,.735),(sign*.11,.61,.620),.027,10,capped=False)
        tube("Rim", (sign*.11,.60,.624),(sign*.11,.89,.492),.0195,10,capped=False)
        tube("Engine", (sign*.11,.87,.500),(sign*.11,1.085,.405),.026,8,capped=False)
        tube("Engine", (x,.40,-.64),(x,.82,-.41),.022,8,capped=False)
        for n in range(3):
            t = .28+.21*n
            center = (x,.40+.42*t,-.64+.23*t)
            ring("Rim",center,(0,.42,.23),
                 ((-.004,.023),(-.004,.033),(.004,.033),(.004,.023)),6)
        # 22 mm shaft, 32 mm rubber grip and 8 mm levers: hand-sized controls.
        tube("Engine",(sign*.105,1.035,.435),(sign*.27,1.08,.37),.011,8,capped=False)
        tube("Rim",(sign*.27,1.08,.37),(sign*.32,1.08,.35),.011,8,capped=False)
        tube("Seat",(sign*.32,1.08,.35),(sign*.43,1.08,.32),.016,10)
        tube("Engine",(sign*.30,1.08,.36),(sign*.33,1.08,.35),.020,8)
        curved_pipe("Rim",((sign*.30,1.068,.386),(sign*.335,1.062,.395),
            (sign*.388,1.060,.393),(sign*.422,1.061,.378)),.004,6)
        curved_pipe("Engine",((sign*.305,1.083,.356),(sign*.312,1.136,.340),
            (sign*.336,1.206,.298)),.006,6)
        mirror(sign)
        tube("Rim",(sign*.15,.40,-.15),(sign*.28,.40,-.15),.012,8)
        tube("Seat",(sign*.25,.40,-.15),(sign*.31,.40,-.15),.019,8)
    tube("Engine",(-.15,1.02,.435),(.15,1.02,.435),.026,10)
    tube("Engine",(-.14,.89,.492),(.14,.89,.492),.024,10)

    engine()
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
    formed_tank()
    loft("Seat",((-.91,.863,.100,.024),(-.79,.874,.149,.028),
                 (-.63,.863,.154,.026),(-.47,.827,.135,.022),
                 (-.335,.849,.087,.022)),16)
    loft("Paint",((-.955,.817,.070,.025),(-.85,.826,.136,.042),
                  (-.66,.808,.151,.046),(-.43,.793,.115,.041)),16)
    # The side cover meets the airbox and saddle instead of leaving a
    # straight gap through the rear of the frame triangle.
    side_covers()
    # Flush filler cap adds a restrained specular landmark to the tank crown.
    tube("Engine",(0,1.055,.055),(0,1.060,.055),.036,12)
    tube("Rim",(0,1.061,.055),(0,1.063,.055),.028,12)
    fender(.735,"Paint",.088)
    fender(-.735,"Engine",.100,-1.25,.65)

    headlamp()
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
    formed_tank()
    loft("Engine",((-.94,.855,.10,.027),(-.76,.862,.15,.035),
                   (-.57,.844,.15,.032),(-.335,.845,.087,.022)),10)
    loft("Paint",((-.955,.817,.07,.025),(-.84,.821,.136,.04),
                  (-.43,.793,.115,.041)),8)
    for x in (-.11,.11):
        tube("Engine",(x,.34,.735),(x,1.07,.405),.027,6)
        tube("Engine",(x,.33,-.735),(x,.65,-.03),.027,6)
        tube("Engine",(x,.62,-.12),(x,.86,.29),.026,6)
        side = -1 if x < 0 else 1
        tube("Engine",(x,1.04,.45),(side*.43,1.08,.32),.011,6)
        tube("Engine",(side*.305,1.083,.356),(side*.336,1.206,.298),.007,5)
        mirror(side, distant=True)
    side_covers()
    tube("Engine",(-.16,.470,-.060),(.16,.470,-.060),.134,10)
    for x in (-.073,.073):
        tube("Engine",(x,.540,-.015),(x,.736,.056),.075,8)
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
    texcoords, uv_map, face_uvs = [], {}, {}
    for face in faces["Tyre"]:
        coords = [tyre_uvs[i] for i in face]
        wrap_v = max(v for u,v in coords)-min(v for u,v in coords)>5.
        # The invisible band between both beads uses a narrow neutral margin,
        # instead of stretching the entire tread tile across its inside face.
        wrap_u = max(u for u,v in coords)-min(u for u,v in coords)>.5
        ids = []
        for u,v in coords:
            if wrap_v and v<5.: v += 10.
            if wrap_u and u<.5: u = 1.05
            key = (round(u,6),round(v,6))
            if key not in uv_map:
                uv_map[key] = len(texcoords)+1
                texcoords.append(key)
            ids.append(uv_map[key])
        face_uvs[face] = ids
    lines = ["# Aaris original roadster geometry - no third-party assets",
             "mtllib "+NAME+".mtl", "o "+name]
    lines.extend("v %.6f %.6f %.6f" % v for v in positions)
    lines.extend("vt %.6f %.6f" % uv for uv in texcoords)
    lines.extend("vn %.6f %.6f %.6f" % n for n in directions)
    for material in active:
        lines.extend(("usemtl "+material, "s 1"))
        for face in faces[material]:
            if material == "Tyre":
                lines.append("f "+" ".join("%d/%d/%d" % (position_ids[i-1],uv,normal_ids[i-1])
                    for i,uv in zip(face,face_uvs[face])))
            else:
                lines.append("f "+" ".join("%d//%d" % (position_ids[i-1],normal_ids[i-1]) for i in face))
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
    from generate_road_bike_tread import generate as generate_tread_normal
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output-dir",type=Path,default=ROOT/"Assets/Resources/AarisVehicles/Authored")
    args = parser.parse_args()
    generate_tread_normal(args.output_dir.resolve())
    build()
    write(args.output_dir.resolve())
    verts.clear()
    normals.clear()
    faces.clear()
    tyre_uvs.clear()
    build_far()
    write(args.output_dir.resolve(), NAME + "_LOD1")
