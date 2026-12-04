#!/usr/bin/env python3
"""Offline Blender bake of the existing CC0 GT; preserves prefab/slot identity.

blender -b --python Tools/Art/refine_road_gt.py -- --source-dir INPUT --output-dir OUTPUT
This tool writes OBJ derivatives only. It does not change prefabs, GUIDs, physics,
materials, shader passes, scenes, or the working checkout unless OUTPUT requests it.
"""
import argparse
from collections import OrderedDict, defaultdict
import hashlib
import json
from math import sin, cos, pi, sqrt, radians
from pathlib import Path
import sys

import bpy
import bmesh
from mathutils import Vector
from mathutils.bvhtree import BVHTree
sys.path.insert(0, str(Path(__file__).resolve().parent))
from repair_road_gt_wheel_faces import repair as correct_unity_wheel_face, read as read_wheel_obj

SOURCE_BLOBS = {
    "AarisRoadGT_body.obj": "5f01f3107489efb7f0c37ec037e935c7a33656f1",
    "AarisRoadGT_wheel_fl.obj": "3e406e721aa4d1d567110142e3a0d6c824a3e9f1",
    "AarisRoadGT_wheel_fr.obj": "5791c7470fe56ad8088ec40f5392c687411b96d2",
    "AarisRoadGT_wheel_rl.obj": "db9918b41abf34ba76f08477922439ab4856ff63",
    "AarisRoadGT_wheel_rr.obj": "2eea752bb3c2494496aa6983c489779db8876236",
}
BODY_ORDER = ("AarisRoadGT_Black","AarisPaint_RoadGT","AarisRoadGT_Accent",
              "AarisRoadGT_Glass","AarisRoadGT_Chrome","AarisRoadGT_Steel",
              "AarisRoadGT_RedLens","AarisRoadGT_Interior","AarisRoadGT_Seat",
              "AarisRoadGT_White","AarisRoadGT_ClearLens")
WHEEL_ORDER = ("AarisRoadGT_Chrome","AarisRoadGT_Tyre")


def blob_hash(data):
    return hashlib.sha1(b"blob "+str(len(data)).encode()+b"\0"+data).hexdigest()


def read_source(path):
    data = path.read_bytes()
    if blob_hash(data) != SOURCE_BLOBS[path.name]:
        raise ValueError("Source revision changed; inspect before rebaking: "+str(path))
    positions, normals, surfaces = [], [], OrderedDict()
    material = None
    for line in data.decode().splitlines():
        t = line.split()
        if not t:
            continue
        if t[0] == "v":
            positions.append(tuple(map(float,t[1:4])))
        elif t[0] == "vn":
            normals.append(tuple(map(float,t[1:4])))
        elif t[0] == "vt":
            raise ValueError("Unexpected UV contract: rebake requires explicit preservation")
        elif t[0] == "usemtl":
            material = t[1]
            surfaces.setdefault(material,[])
        elif t[0] == "f":
            if len(t) != 4:
                raise ValueError("Expected triangulated source")
            surfaces[material].append(tuple(int(v.split('/')[0])-1 for v in t[1:]))
    return positions,surfaces


def components(positions,faces):
    # Original OBJ duplicates positions at every normal seam. Components are
    # found by exact position only; this does not merge unrelated close panels.
    lookup,points,indexed = {},[],[]
    for face in faces:
        ids=[]
        for i in face:
            p=positions[i]
            if p not in lookup:
                lookup[p]=len(points)
                points.append(p)
            ids.append(lookup[p])
        indexed.append(tuple(ids))
    parent=list(range(len(points)))
    def find(i):
        while parent[i]!=i:
            parent[i]=parent[parent[i]]
            i=parent[i]
        return i
    for a,b,c in indexed:
        root=find(a)
        parent[find(b)]=parent[find(c)]=root
    groups=OrderedDict()
    for f in indexed:
        groups.setdefault(find(f[0]),[]).append(f)
    for part,faces in enumerate(groups.values()):
        used=sorted(set(v for f in faces for v in f))
        ids={v:i for i,v in enumerate(used)}
        yield part,[points[v] for v in used],[tuple(ids[v] for v in f) for f in faces]


def bounds(points):
    return [(min(p[i] for p in points),max(p[i] for p in points)) for i in range(3)]


def clamp(x,a=0.,b=1.):
    return max(a,min(b,x))


def smooth(a,b,x):
    t=clamp((x-a)/(b-a))
    return t*t*(3-2*t)


def tighten_position(p):
    # Compress the long soap-like bumper roll into a short, controlled return.
    # A monotone end-section map preserves ordering and both exact endpoints.
    # Apply the same map to mechanically fitted trims and lens surrounds.
    x,y,z=p
    if z>1.68:
        t=clamp((z-1.68)/(2.306-1.68))
        baseline=1.68+(2.306-1.68)*t**.77
        tighter=1.68+(2.306-1.68)*t**.46
        z=baseline+(tighter-baseline)*smooth(1.70,1.92,z)
        # Tighten the vertical bumper return as well as its plan radius. The
        # long convex top/bottom roll otherwise still reads as inflated clay.
        # This strictly monotone remap retains the existing intake aperture
        # topology; every material fitted to that section receives it too.
        center,half=.36,.22
        u=(y-center)/half
        if abs(u)<1.:
            target=center+half*(1 if u>=0 else -1)*abs(u)**.44
            y+=(target-y)*smooth(2.02,2.23,z)
    elif z< -1.85:
        # Rear wheel-arch lips reach source z=-1.856. Keep their complete
        # existing shape, then introduce the tighter return beyond that lip.
        t=clamp((-z-1.85)/(2.324729-1.85))
        baseline=-1.85-(2.324729-1.85)*t**.76
        tighter=-1.85-(2.324729-1.85)*t**.44
        z=baseline+(tighter-baseline)*smooth(1.86,2.04,-z)
        center,half=.53,.40
        u=(y-center)/half
        if abs(u)<1.:
            target=center+half*(1 if u>=0 else -1)*abs(u)**.56
            y+=(target-y)*smooth(2.09,2.28,-z)
    return x,y,z


def crisp_component(points,material,part):
    lohi=bounds(points)
    # These are separately authored rounded roof/mirror/louvre/trim solids.
    # Their extents remain fixed while the oversized corner radius tightens.
    boxlike = ((material=="AarisPaint_RoadGT" and part in (0,1,2,3,4,5,6,7,8,9,10,11,14,24))
        or material in ("AarisRoadGT_Accent","AarisRoadGT_Steel","AarisRoadGT_White")
        or (material=="AarisRoadGT_Black" and part in (0,1,8,31,34,35,36,37,38,39)))
    result=[]
    for p in points:
        q=list(p)
        if boxlike:
            for j,(a,b) in enumerate(lohi):
                mid=(a+b)*.5
                half=(b-a)*.5
                if half<.001:
                    continue
                u=clamp((p[j]-mid)/half,-1,1)
                power=.68 if material!="AarisRoadGT_White" else .80
                q[j]=mid+half*(1 if u>=0 else -1)*abs(u)**power
        if (material=="AarisPaint_RoadGT" and part==15) or (material=="AarisRoadGT_Black" and part==16):
            x,y,z=p
            # The original center hood was a depressed oval. Project its upper
            # sheet onto one restrained longitudinal plane, with a narrow
            # return into the existing raised fender shoulder. Lower fascia,
            # wheel-opening lips and structural underside remain untouched.
            target=.765-.145*(z-.84)
            w=smooth(.84,1.04,z)*(1-smooth(2.17,2.27,z))
            w*=1-smooth(.500,.520,abs(x))
            w*=smooth(.405,.495,y)
            # The inboard wing of each fender falls into a shallow channel
            # on the bonnet. Taper both ends into the existing panel and
            # carry the paint and its fitted black perimeter through one map.
            rail=.430+.035*(1.-clamp((z-.84)/1.43))
            channel=clamp(1.-abs(abs(x)-rail)/.10)
            channel*=smooth(.92,1.19,z)*(1.-smooth(1.95,2.19,z))
            q[1]=y+(clamp(target-y,-.065,.065)*.91-.016*channel)*w
        if material=="AarisPaint_RoadGT" and part==15:
            x,y,z=p
            # Tighten the tail-deck return into two shallow sheet-metal slopes;
            # preserve the wheel arch and separately fitted cabin buttresses.
            # The separately authored buttresses terminate at source z=-2.012.
            # Start beyond them so their fitted edge cannot open into a gap.
            rear=smooth(2.025,2.09,-z)*(1-smooth(2.20,2.28,-z))
            upper=smooth(.77,.875,y)
            target=.959+.012*(z+1.5)-.53*max(0.,abs(x)-.635)
            side=smooth(.50,.60,abs(x))*(1-smooth(.91,.95,abs(x)))
            q[1]+=clamp(target-y,-.045,.028)*rear*upper*side*.92
        if ((material=="AarisPaint_RoadGT" and part in (22,23)) or
                (material=="AarisRoadGT_Black" and part in (32,33))):
            x,y,z=p
            w=smooth(.81,.90,abs(x))
            side=1 if x>=0 else -1
            q[0]=x+(side*(.913-.009*(z+.4))-x)*w*.70
        result.append(tighten_position(q))
    return result


def make_mesh(name,points,faces,material,smooth_faces=True,ratio=1.,weighted=True):
    mesh=bpy.data.meshes.new(name)
    mesh.from_pydata(points,[],faces)
    mesh.validate(clean_customdata=False)
    mesh.update()
    obj=bpy.data.objects.new(name,mesh)
    bpy.context.collection.objects.link(obj)
    obj["surface"]=material
    for polygon in mesh.polygons:
        polygon.use_smooth=smooth_faces
    if ratio<.999 and len(mesh.polygons)>20:
        bpy.context.view_layer.objects.active=obj
        mod=obj.modifiers.new("Bounded component simplification","DECIMATE")
        mod.decimate_type="COLLAPSE"
        mod.ratio=ratio
        mod.use_collapse_triangulate=True
        bpy.ops.object.modifier_apply(modifier=mod.name)
    if smooth_faces:
        obj.data.set_sharp_from_angle(angle=radians(36))
        if weighted:
            bpy.context.view_layer.objects.active=obj
            mod=obj.modifiers.new("Area weighted sheet metal normals","WEIGHTED_NORMAL")
            mod.keep_sharp=True
            mod.weight=40
            mod.mode="FACE_AREA_WITH_ANGLE"
            bpy.ops.object.modifier_apply(modifier=mod.name)
    return obj


def box(name,center,size,material):
    x,y,z=center
    a,b,c=(v*.5 for v in size)
    points=[(x+i*a,y+j*b,z+k*c) for i,j,k in
        ((-1,-1,-1),(1,-1,-1),(-1,1,-1),(1,1,-1),(-1,-1,1),(1,-1,1),(-1,1,1),(1,1,1))]
    faces=((0,2,1),(1,2,3),(4,5,6),(5,7,6),(0,1,4),(1,5,4),
           (2,6,3),(3,6,7),(0,4,2),(2,4,6),(1,3,5),(3,7,5))
    return make_mesh(name,points,faces,material,False)


def prism(name,outline,depth,material):
    # Outline is clockwise when viewed from its outward normal. Use a real
    # thin extrusion rather than rounded capsules for mechanical trim.
    n=len(outline)
    points=list(outline)+[tuple(p[j]+depth[j] for j in range(3)) for p in outline]
    faces=[]
    for i in range(1,n-1):
        faces.extend(((0,i+1,i),(n,n+i,n+i+1)))
    for i in range(n):
        j=(i+1)%n
        faces.extend(((i,j,n+i),(j,n+j,n+i)))
    volume=sum(Vector(points[a]).dot(Vector(points[b]).cross(Vector(points[c])))
               for a,b,c in faces)
    if volume<0:
        faces=[(a,c,b) for a,b,c in faces]
    return make_mesh(name,points,faces,material,False)


def basis(axis):
    axis=Vector(axis).normalized()
    guide=Vector((0,1,0)) if abs(axis.y)<.9 else Vector((1,0,0))
    side=axis.cross(guide).normalized()
    return axis,side,axis.cross(side)


def lathe(name,center,axis,profile,material,sides=32):
    axis,side,up=basis(axis)
    center=Vector(center)
    points=[tuple(center+axis*x+r*(cos(2*pi*i/sides)*side+sin(2*pi*i/sides)*up))
            for i in range(sides) for x,r in profile]
    faces=[]
    n=len(profile)
    for i in range(sides):
        for k in range(n):
            a,b=i*n+k,((i+1)%sides)*n+k
            c,d=i*n+(k+1)%n,((i+1)%sides)*n+(k+1)%n
            faces.extend(((a,b,c),(b,d,c)))
    return make_mesh(name,points,faces,material)


def cylinder(name,a,b,radius,material,sides=16):
    axis,side,up=basis(Vector(b)-Vector(a))
    points=[tuple(Vector(p)+radius*(cos(2*pi*i/sides)*side+sin(2*pi*i/sides)*up))
            for p in (a,b) for i in range(sides)]
    faces=[]
    for i in range(sides):
        j=(i+1)%sides
        faces.extend(((i,j,sides+i),(j,sides+j,sides+i)))
    for i in range(1,sides-1):
        faces.extend(((0,i+1,i),(sides,sides+i,sides+i+1)))
    return make_mesh(name,points,faces,material)


def convex_lens(name,center,axis,radius,bulge,material):
    axis,side,up=basis(axis)
    center=Vector(center)
    n=20
    points=[tuple(center+axis*z+r*(cos(2*pi*i/n)*side+sin(2*pi*i/n)*up))
            for r,z in ((radius,0),(radius*.55,bulge*.72)) for i in range(n)]
    points.append(tuple(center+axis*bulge))
    faces=[]
    for i in range(n):
        j=(i+1)%n
        faces.extend(((i,j,n+i),(j,n+j,n+i),(n+i,n+j,2*n)))
    return make_mesh(name,points,faces,material)


def optical_openings(objects):
    paint=[obj for obj in objects if obj["surface"]=="AarisPaint_RoadGT"]
    points,faces=[],[]
    for obj in paint:
        mesh=obj.data
        mesh.calc_loop_triangles()
        first=len(points)
        points.extend(tuple(v.co) for v in mesh.vertices)
        faces.extend(tuple(first+i for i in t.vertices) for t in mesh.loop_triangles)
    bvh=BVHTree.FromPolygons(points,faces,all_triangles=True)
    def height(x,z):
        hit,normal,index,distance=bvh.ray_cast(Vector((x,2,z)),Vector((0,-1,0)),3)
        if hit is None or hit.y<.35:
            raise ValueError("Optical opening misses the real painted skin")
        return hit.y

    outlines=[]
    for sign in (-1,1):
        outline=[(sign*x,z) for x,z in ((.525,2.060),(.56,2.025),(.78,2.025),
                  (.80,2.085),(.78,2.205),(.535,2.205))]
        area=sum(outline[i][0]*outline[(i+1)%len(outline)][1]-
                 outline[(i+1)%len(outline)][0]*outline[i][1] for i in range(len(outline)))
        if area<0:
            outline.reverse()
        outlines.append(outline)

    def split(poly,a,b):
        def dist(v):
            return (b[0]-a[0])*(v[2]-a[1])-(b[1]-a[1])*(v[0]-a[0])
        inside,outside=[],[]
        for i,p in enumerate(poly):
            q=poly[(i+1)%len(poly)]
            dp,dq=dist(p),dist(q)
            (inside if dp>=0 else outside).append(p)
            if (dp<0)!=(dq<0):
                t=dp/(dp-dq)
                hit=p+(q-p)*t
                inside.append(hit)
                outside.append(hit)
        return inside,outside

    for obj in paint:
        mesh=obj.data
        mesh.calc_loop_triangles()
        rebuilt=[]
        for triangle in mesh.loop_triangles:
            poly=[mesh.vertices[i].co.copy() for i in triangle.vertices]
            if max(v.z for v in poly)<2.02 or min(v.z for v in poly)>2.21 or min(v.y for v in poly)<.35:
                rebuilt.append(poly)
                continue
            pieces=[poly]
            for outline in outlines:
                next_pieces=[]
                for piece in pieces:
                    remaining=piece
                    for i,a in enumerate(outline):
                        if len(remaining)<3:
                            break
                        remaining,outside=split(remaining,a,outline[(i+1)%len(outline)])
                        if len(outside)>=3:
                            next_pieces.append(outside)
                    # The final inside polygon is removed: this is a true
                    # opening in the source metal, not a dark decal over it.
                pieces=next_pieces
            rebuilt.extend(pieces)
        points,faces,lookup=[],[],{}
        for poly in rebuilt:
            ids=[]
            for p in poly:
                key=tuple(round(v,7) for v in p)
                if key not in lookup:
                    lookup[key]=len(points)
                    points.append(tuple(p))
                ids.append(lookup[key])
            for i in range(1,len(ids)-1):
                face=(ids[0],ids[i],ids[i+1])
                a,b,c=(Vector(points[j]) for j in face)
                if (b-a).cross(c-a).length_squared>1e-16:
                    faces.append(face)
        old=obj.data
        new=bpy.data.meshes.new(old.name+" optical cut")
        new.from_pydata(points,[],faces)
        new.update()
        for p in new.polygons:
            p.use_smooth=True
        new.set_sharp_from_angle(angle=radians(36))
        obj.data=new
        bpy.data.meshes.remove(old)

    out=[]
    for sign,outline in zip((-1,1),outlines):
        # Clockwise X/Z contour produces upward-facing cavity floor normals.
        outline=list(reversed(outline))
        contour=[]
        for i,a in enumerate(outline):
            b=outline[(i+1)%len(outline)]
            for step in range(5):
                t=step/5
                x,z=a[0]+(b[0]-a[0])*t,a[1]+(b[1]-a[1])*t
                contour.append((x,height(x,z)+.0006,z))
        n=len(contour)
        points=contour+[(x,y-.037,z) for x,y,z in contour]
        faces=[]
        for i in range(n):
            j=(i+1)%n
            faces.extend(((i,n+i,j),(j,n+i,n+j)))
        for i in range(1,n-1):
            faces.append((n,n+i,n+i+1))
        out.append(make_mesh("Recessed optical cavity",points,faces,"AarisRoadGT_Black",False))
        for x in (.595,.727):
            x*=sign
            z=2.115
            center=Vector((x,height(x,z)-.021,z))
            axis=Vector((0,.78,.63)).normalized()
            out.append(lathe("Recessed projector reflector",center,axis,
                ((-.010,.022),(-.011,.032),(.002,.035),(.004,.029)),"AarisRoadGT_Chrome",20))
            out.append(convex_lens("Projector crystal",center+axis*.004,axis,.027,.007,"AarisRoadGT_ClearLens"))
        optic=[]
        for x,z in ((.56,2.047),(.765,2.047),(.765,2.053),(.56,2.053)):
            x*=sign
            optic.append((x,height(x,z)-.010,z))
        out.append(prism("Recessed DRL optic",optic,(0,-.003,0),"AarisRoadGT_ClearLens"))
    return out


def mechanical_body_details(objects):
    out=[]
    out.append(prism("Crisp front splitter",[(-.89,.163,2.09),(-.87,.163,2.27),
        (-.51,.163,2.306),(.51,.163,2.306),(.87,.163,2.27),(.89,.163,2.09)],
        (0,-.021,0),"AarisRoadGT_Black"))
    out.append(prism("Rear diffuser ramp",[(-.76,.195,-1.84),(-.76,.300,-2.278),
        (.76,.300,-2.278),(.76,.195,-1.84)],(0,-.014,0),"AarisRoadGT_Black"))
    for x in (-.55,-.29,.29,.55):
        out.append(prism("Diffuser strake",[(x,.181,-1.87),(x,.181,-2.275),
            (x,.290,-2.275),(x,.197,-1.87)],(.010,0,0),"AarisRoadGT_Black"))
    out+=optical_openings(objects)
    out+=diffuser_opening(objects)
    return out


def diffuser_opening(objects):
    # The original rear skin covered the added ramp completely. Remove the
    # lower painted fascia inside an angular aperture so the existing ramp
    # and strakes have real optical depth, rather than another applied slab.
    outline=[(-.735,.180),(-.700,.326),(-.590,.350),(.590,.350),(.700,.326),(.735,.180)]
    area=sum(outline[i][0]*outline[(i+1)%len(outline)][1]-
             outline[(i+1)%len(outline)][0]*outline[i][1] for i in range(len(outline)))
    if area<0: outline.reverse()
    def split(poly,a,b):
        def dist(v): return (b[0]-a[0])*(v.y-a[1])-(b[1]-a[1])*(v.x-a[0])
        inside,outside=[],[]
        for i,p in enumerate(poly):
            q=poly[(i+1)%len(poly)];dp,dq=dist(p),dist(q)
            (inside if dp>=0 else outside).append(p)
            if (dp<0)!=(dq<0):
                hit=p+(q-p)*(dp/(dp-dq));inside.append(hit);outside.append(hit)
        return inside,outside
    for obj in objects:
        if obj['surface']!='AarisPaint_RoadGT':continue
        mesh=obj.data;mesh.calc_loop_triangles();polygons=[]
        for triangle in mesh.loop_triangles:
            poly=[mesh.vertices[i].co.copy() for i in triangle.vertices]
            if min(v.z for v in poly)>-1.84 or max(v.y for v in poly)<.179 or min(v.y for v in poly)>.351:
                polygons.append(poly);continue
            remaining=poly
            for i,a in enumerate(outline):
                if len(remaining)<3:break
                remaining,outside=split(remaining,a,outline[(i+1)%len(outline)])
                if len(outside)>=3:polygons.append(outside)
        vertices,faces,lookup=[],[],{}
        for poly in polygons:
            ids=[]
            for p in poly:
                key=tuple(round(v,7) for v in p)
                if key not in lookup:lookup[key]=len(vertices);vertices.append(tuple(p))
                ids.append(lookup[key])
            for i in range(1,len(ids)-1):
                face=(ids[0],ids[i],ids[i+1]);a,b,c=(Vector(vertices[j]) for j in face)
                if (b-a).cross(c-a).length_squared>1e-16:faces.append(face)
        old=obj.data;new=bpy.data.meshes.new(old.name+' diffuser cut')
        new.from_pydata(vertices,[],faces);new.update()
        for p in new.polygons:p.use_smooth=True
        new.set_sharp_from_angle(angle=radians(36));obj.data=new;bpy.data.meshes.remove(old)
    # The existing ramp is 22-35 mm behind the mouth after the tighter rear
    # return. These side walls close the exposed bay without sealing its face.
    result=[prism('Diffuser side return',[(sign*.735,.180,-2.292),(sign*.700,.326,-2.292),
            (sign*.700,.326,-2.249),(sign*.735,.180,-2.249)],(sign*.008,0,0),'AarisRoadGT_Black')
            for sign in (-1,1)]
    result.append(prism('Diffuser recessed upper return',[(-.700,.300,-2.210),(-.700,.350,-2.210),
        (.700,.350,-2.210),(.700,.300,-2.210)],(0,0,.009),'AarisRoadGT_Black'))
    return result


def build_body(source):
    positions,surfaces=read_source(source/"AarisRoadGT_body.obj")
    if tuple(surfaces)!=BODY_ORDER:
        raise ValueError("Body material order changed")
    objects=[]
    for material,faces in surfaces.items():
        for part,points,tris in components(positions,faces):
            if material=="AarisRoadGT_ClearLens":
                continue
            if material=="AarisRoadGT_Chrome" and part in (2,3):
                continue
            if material=="AarisRoadGT_Black" and part in (9,10,11,12,17,30,40,41):
                continue
            points=crisp_component(points,material,part)
            count=len(tris)
            ratio=.22
            if count<100:
                ratio=1.
            elif material=="AarisPaint_RoadGT":
                ratio=.46 if part==15 else .40 if part in (18,19,20,21,22,23) else .24
            elif material=="AarisRoadGT_Glass":
                ratio=.28
            elif material=="AarisRoadGT_Seat":
                ratio=.24
            objects.append(make_mesh(material+"_"+str(part),points,tris,material,True,ratio,
                                     not(material=="AarisPaint_RoadGT" and part==15)))
    objects+=mechanical_body_details(objects)
    return objects


def cast_wheel_spoke(name,angle,x_outer,side):
    points=[]
    for r,x,width in ((.052,.058,.020),(.150,.029,.013),(.243,x_outer+.012,.010)):
        a=angle+.12*(r/.243)
        for depth,tangent in ((-.004,-width),(-.004,width),(.004,width),(.004,-width)):
            points.append((side*(x+depth),-.001+r*cos(a)-tangent*sin(a),r*sin(a)+tangent*cos(a)))
    faces=[]
    for level in range(2):
        for k in range(4):
            a,b=level*4+k,level*4+(k+1)%4
            faces.extend(((a,b,a+4),(b,b+4,a+4)))
    faces.extend(((0,2,1),(0,3,2),(8,9,10),(8,10,11)))
    if side<0:
        faces=[(a,c,b) for a,b,c in faces]
    return make_mesh(name,points,faces,"AarisRoadGT_Chrome",False)


def build_wheel(rear=False,right=False):
    # Keep the entire original wheel's AABB, center and rolling radius, including
    # its -1 mm source center offset. Rubber now fills the old protruding chrome
    # envelope, giving a near-flush fender fit without moving a physics pivot.
    radius=.361 if rear else .343
    xmin,xmax=-.043,.2867 if rear else .2303
    cx,half=(xmin+xmax)*.5,(xmax-xmin)*.5
    side=-1 if right else 1
    profile=((- .85,.254),(-1,radius*.89),(-.90,radius*.965),(-.74,radius),
             (-.32,radius),(-.30,radius-.003),(-.24,radius-.003),(-.22,radius),
             (.22,radius),(.24,radius-.003),(.30,radius-.003),(.32,radius),
             (.74,radius),(.90,radius*.965),(1,radius*.89),(.85,.254))
    points=[]
    n=48
    for i in range(n):
        a=2*pi*i/n
        for x,r in profile:
            # Shallow transverse channels complement the two circumferential
            # grooves. The rolling envelope and actual road contact stay exact.
            groove=.002 if i%4==1 and .32<abs(x)<.80 and abs(r-radius)<1e-8 else 0.
            points.append((side*(cx+x*half),-.001+(r-groove)*cos(a),(r-groove)*sin(a)))
    tris=[]
    count=len(profile)
    for i in range(n):
        for k in range(count):
            a,b=i*count+k,((i+1)%n)*count+k
            c,d=i*count+(k+1)%count,((i+1)%n)*count+(k+1)%count
            tris.extend(((a,b,c),(b,d,c)))
    # The source local rolling axes have opposite handedness on right wheels.
    if right:
        tris=[(a,c,b) for a,b,c in tris]
    out=[make_mesh("Crowned tread and sidewalls",points,tris,"AarisRoadGT_Tyre")]
    xo,xi=xmin+.010,xmax-.024
    out.append(lathe("Alloy rim barrel",(0,-.001,0),(side,0,0),
        ((xo,.239),(xo,.254),(xo+.012,.258),(xi-.012,.258),(xi,.254),(xi,.239)),
        "AarisRoadGT_Chrome",32))
    for i in range(10):
        out.append(cast_wheel_spoke("Concave forged spoke",2*pi*i/10,xo,side))
    out.append(cylinder("Recessed hub",(side*.048,-.001,0),(side*.069,-.001,0),.056,"AarisRoadGT_Chrome",14))
    out.append(cylinder("Center cap",(side*.043,-.001,0),(side*.048,-.001,0),.031,"AarisRoadGT_Chrome",12))
    for i in range(5):
        a=2*pi*i/5
        y,z=-.001+.043*cos(a),.043*sin(a)
        out.append(cylinder("Lug nut",(side*.043,y,z),(side*.049,y,z),.008,"AarisRoadGT_Chrome",6))
    # Separate the iron friction track from the carrier. Six cast webs span
    # the open crescent vents, leaving daylight behind the dished spokes.
    axis=(side,0,0)
    center=(0,-.001,0)
    out.append(lathe("Machined rotor track",center,axis,
        ((.077,.138),(.077,.201),(.085,.201),(.085,.138)),
        "AarisRoadGT_Chrome",24))
    out.append(lathe("Raised rotor hat",center,axis,
        ((.071,.050),(.071,.078),(.085,.086),(.085,.050)),
        "AarisRoadGT_Chrome",12))
    for i in range(6):
        angle=2*pi*i/6
        outline=[(side*.081,-.001+r*cos(angle+t),r*sin(angle+t))
                 for r,t in ((.080,-.17),(.140,-.05),(.140,.09),(.080,.20))]
        out.append(prism("Rotor carrier web",outline,(side*.004,0,0),"AarisRoadGT_Chrome"))
    return out


def write_obj(path,objects,order):
    vertices,normals=[],[]
    vi,ni={},{}
    faces={mat:[] for mat in order}
    for obj in objects:
        mesh=obj.data
        mesh.calc_loop_triangles()
        material=obj["surface"]
        for triangle in mesh.loop_triangles:
            corner=[]
            for loop in triangle.loops:
                p=tuple(round(v,6) for v in mesh.vertices[mesh.loops[loop].vertex_index].co)
                n=tuple(round(v,6) for v in mesh.corner_normals[loop].vector)
                if p not in vi:
                    vi[p]=len(vertices)+1
                    vertices.append(p)
                if n not in ni:
                    ni[n]=len(normals)+1
                    normals.append(n)
                corner.append((vi[p],ni[n]))
            if len({a for a,b in corner})<3:
                continue
            faces[material].append(corner)
    if any(not faces[mat] for mat in order):
        raise ValueError("Lost imported material slot")
    lines=["# Innerscene CC0 GT; Aaris constrained automotive geometry bake",
           "mtllib AarisRoadGT.mtl","o "+path.stem,"s 1"]
    lines.extend("v %.6f %.6f %.6f"%p for p in vertices)
    lines.extend("vn %.6f %.6f %.6f"%p for p in normals)
    for material,group in faces.items():
        lines.append("usemtl "+material)
        lines.extend("f "+" ".join("%d//%d"%p for p in face) for face in group)
    text="\n".join(lines)+"\n"
    # OBJ X is reversed by the existing Unity importer. Calibrate the exported
    # visible wheel face, including mirrored normals/winding, after the bake.
    # This preserves the original complete wheel envelope and physics pivots.
    if "_wheel_" in path.stem:
        suffix=path.stem.split("_wheel_",1)[1].split("_",1)[0]
        text,_=correct_unity_wheel_face(text,suffix)
        vertices,normals,_,_=read_wheel_obj(text)
    path.write_text(text)
    return {"triangles":sum(map(len,faces.values())),"vertices":len(vertices),
        "normals":len(normals),"materials":list(order),"bounds":bounds(vertices),
        "bytes":path.stat().st_size,"sha256":hashlib.sha256(path.read_bytes()).hexdigest()}


def reduce_lod(objects):
    result=[]
    for original in objects:
        obj=original.copy()
        obj.data=original.data.copy()
        bpy.context.collection.objects.link(obj)
        if len(obj.data.polygons)>60:
            bpy.context.view_layer.objects.active=obj
            mod=obj.modifiers.new("Distant silhouette simplification","DECIMATE")
            mod.ratio=.34
            mod.use_collapse_triangulate=True
            bpy.ops.object.modifier_apply(modifier=mod.name)
            obj.data.set_sharp_from_angle(angle=radians(38))
            mod=obj.modifiers.new("Distant weighted normals","WEIGHTED_NORMAL")
            mod.keep_sharp=True
            mod.weight=40
            bpy.ops.object.modifier_apply(modifier=mod.name)
        result.append(obj)
    return result


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source-dir",type=Path,required=True)
    parser.add_argument("--output-dir",type=Path,required=True)
    args=parser.parse_args(sys.argv[sys.argv.index("--")+1:])
    args.output_dir.mkdir(parents=True,exist_ok=True)
    for name,expected in SOURCE_BLOBS.items():
        if blob_hash((args.source_dir/name).read_bytes())!=expected:
            raise ValueError("Source revision changed; inspect before rebaking: "+name)
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete(use_global=False)
    report={"source_blobs":SOURCE_BLOBS,"blender":bpy.app.version_string,"assets":{},"lod1_assets":{}}
    objects=build_body(args.source_dir)
    path=args.output_dir/"AarisRoadGT_body.obj"
    report["assets"][path.name]=write_obj(path,objects,BODY_ORDER)
    distant=args.output_dir/"AarisRoadGT_body_LOD1.obj"
    report["lod1_assets"][distant.name]=write_obj(distant,reduce_lod(objects),BODY_ORDER)
    for suffix,rear,right in (("fl",False,False),("fr",False,True),("rl",True,False),("rr",True,True)):
        wheel=build_wheel(rear,right)
        path=args.output_dir/("AarisRoadGT_wheel_"+suffix+".obj")
        report["assets"][path.name]=write_obj(path,wheel,WHEEL_ORDER)
        distant=args.output_dir/("AarisRoadGT_wheel_"+suffix+"_LOD1.obj")
        report["lod1_assets"][distant.name]=write_obj(distant,reduce_lod(wheel),WHEEL_ORDER)
    report["total_triangles"]=sum(item["triangles"] for item in report["assets"].values())
    report["lod1_total_triangles"]=sum(item["triangles"] for item in report["lod1_assets"].values())
    (args.output_dir/"gt-geometry-evidence.json").write_text(json.dumps(report,indent=2)+"\n")
    print("AARIS_GT_GEOMETRY",json.dumps(report))


if __name__=="__main__":
    main()
