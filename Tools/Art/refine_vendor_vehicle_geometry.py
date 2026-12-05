#!/usr/bin/env python3
"""Hash-pinned offline automotive geometry authoring; no Unity/runtime hooks.

The three reviewed vendor FBXs retain mesh IDs, hierarchy, material slots,
transforms, rolling radii and tyre UVs. Their inflated cabin frames and glass
are explicitly rebuilt with real apertures, thin sheet returns and a broad
roof crown. The original hull receives bounded shoulder/bonnet shaping;
Pickup gains a genuine cab/bed air gap with dark mechanical return faces.
Existing atlas swatches supply paint, trim and optical details without new
materials. Type-specific tyre width and track are revised after the concave alloy bake;
rolling diameters remain unchanged and final mesh bounds drive collider fitting.
Output is separate and requires native camera review before source replacement.
"""
import argparse
import array
import collections
import hashlib
import json
import math
from pathlib import Path
import struct
import sys
import zlib

def ordered_sum(values, start=0):
    """Preserve Python 3.10 accumulation order on every supported interpreter.

    Python 3.12 changed float sum() to compensated accumulation. That only
    changes our normals/tangent frames below 1e-8, but it changes compressed
    FBX bytes and provenance hashes. Explicit left-to-right accumulation makes
    this offline baker reproducible without changing the reviewed geometry.
    """
    total = start
    for value in values:
        total += value
    return total

SOURCES = {
    "1990s-hatchback.fbx": ("9266b0ac0bbccee09cb03a3ade7a17483d641fbe8d4baffbf6fd6bcb0271c932", "hatchback"),
    "1990s-suv.fbx": ("64069497f9c436ef8c2d8b197c51e8abf8c9f9656bedfe6834f04c9996673f1b", "suv"),
    "1990s-pickup-truck.fbx": ("a561a47fe2b92404a7a35d32be209d4d618a6b5e9475e70cfa4dc1394fc6ab5d", "pickup"),
}
ARRAY_TYPES = {"f": "f", "d": "d", "l": "q", "i": "i", "b": "b", "c": "b"}
SCALAR_TYPES = {"Y": ("h", 2), "C": ("?", 1), "I": ("i", 4),
                "F": ("f", 4), "D": ("d", 8), "L": ("q", 8)}

def digest(data): return hashlib.sha256(data).hexdigest()
def add(a,b): return tuple(x+y for x,y in zip(a,b))
def sub(a,b): return tuple(x-y for x,y in zip(a,b))
def mul(a,k): return tuple(x*k for x in a)
def dot(a,b): return ordered_sum(x*y for x,y in zip(a,b))
def cross(a,b): return (a[1]*b[2]-a[2]*b[1], a[2]*b[0]-a[0]*b[2], a[0]*b[1]-a[1]*b[0])
def length(a): return math.sqrt(dot(a,a))
def unit(a):
    n=length(a)
    return mul(a,1/n) if n>1e-15 else (0.,0.,1.)
def clamp(t,a=0.,b=1.): return min(b,max(a,t))
def smooth(t):
    t=clamp(t)
    return t*t*(3-2*t)
def bounds(v):
    return tuple(min(p[k] for p in v) for k in range(3)), tuple(max(p[k] for p in v) for k in range(3))
def tuples(a,n): return [tuple(a[i:i+n]) for i in range(0,len(a),n)]

class Prop:
    def __init__(self, typ, value, raw=None):
        self.typ,self.value,self.raw=typ,value,raw
    def encoded(self):
        if self.raw is not None: return self.raw
        typ=self.typ
        if typ in ARRAY_TYPES:
            a=array.array(ARRAY_TYPES[typ],self.value)
            if sys.byteorder!="little": a.byteswap()
            blob=zlib.compress(a.tobytes(),9)
            return typ.encode()+struct.pack("<III",len(a),1,len(blob))+blob
        if typ=="S":
            s=self.value.encode("utf8")
            return b"S"+struct.pack("<I",len(s))+s
        raise ValueError("Unsupported new property "+typ)
    def set(self,value):
        self.value=value; self.raw=None

class Node:
    def __init__(self,name,props,children=(),end_marker=False):
        self.name,self.props,self.children,self.end_marker=name,props,list(children),end_marker
    def find(self,name): return [n for n in self.children if n.name==name]
    def one(self,name):
        ns=self.find(name)
        if len(ns)!=1: raise ValueError("Expected one "+name+" in "+self.name)
        return ns[0]
    def value(self): return self.props[0].value
    def set(self,value): self.props[0].set(value)

class Fbx:
    def __init__(self,data):
        if not data.startswith(b"Kaydara FBX Binary  "): raise ValueError("Not binary FBX")
        self.data=data; self.version=struct.unpack_from("<I",data,23)[0]
        self.wide=self.version>=7500; self.hs=25 if self.wide else 13
        self.fmt="<QQQB" if self.wide else "<IIIB"
        self.roots=[]; pos=27
        while True:
            n,pos=self._node(pos)
            if n is None: break
            self.roots.append(n)
        self.footer=data[pos:]
    def _prop(self,pos):
        start=pos; typ=chr(self.data[pos]); pos+=1
        if typ in SCALAR_TYPES:
            fmt,n=SCALAR_TYPES[typ]; value=struct.unpack_from("<"+fmt,self.data,pos)[0];pos+=n
        elif typ in ARRAY_TYPES:
            count,enc,n=struct.unpack_from("<III",self.data,pos);pos+=12
            blob=self.data[pos:pos+n];pos+=n
            if enc==1: blob=zlib.decompress(blob)
            elif enc!=0: raise ValueError("Unknown FBX compression")
            value=array.array(ARRAY_TYPES[typ]);value.frombytes(blob)
            if sys.byteorder!="little": value.byteswap()
            if len(value)!=count: raise ValueError("Array length mismatch")
        elif typ in ("S","R"):
            n=struct.unpack_from("<I",self.data,pos)[0];pos+=4;value=self.data[pos:pos+n];pos+=n
            if typ=="S": value=value.decode("utf8")
        else: raise ValueError("Unknown property type "+typ)
        return Prop(typ,value,self.data[start:pos]),pos
    def _node(self,pos):
        end,nprops,proplen,namelen=struct.unpack_from(self.fmt,self.data,pos)
        if end==0: return None,pos+self.hs
        if end>len(self.data): raise ValueError("Invalid node end")
        pos+=self.hs; name=self.data[pos:pos+namelen].decode("ascii");pos+=namelen
        props=[]; start=pos
        for _ in range(nprops):
            p,pos=self._prop(pos);props.append(p)
        if pos-start!=proplen: raise ValueError("Property byte count mismatch")
        children=[];marker=False
        while pos<end:
            n,pos=self._node(pos)
            if n is None: marker=True;break
            children.append(n)
        if pos!=end: raise ValueError("Unexpected node tail")
        return Node(name,props,children,marker),end
    def _encode(self,node,start):
        name=node.name.encode("ascii")
        props=b"".join(p.encoded() for p in node.props)
        pos=start+self.hs+len(name)+len(props)
        parts=[]
        for child in node.children:
            encoded=self._encode(child,pos);parts.append(encoded);pos+=len(encoded)
        if node.end_marker: parts.append(bytes(self.hs));pos+=self.hs
        return struct.pack(self.fmt,pos,len(node.props),len(props),len(name))+name+props+b"".join(parts)
    def encoded(self):
        parts=[self.data[:27]];pos=27
        for n in self.roots:
            b=self._encode(n,pos);parts.append(b);pos+=len(b)
        parts.extend((bytes(self.hs),self.footer))
        return b"".join(parts)
    def one(self,name):
        matches=[n for n in self.roots if n.name==name]
        if len(matches)!=1: raise ValueError("Missing root "+name)
        return matches[0]

def geometry(g):
    vertices=tuples(g.one("Vertices").value(),3)
    raw=list(g.one("PolygonVertexIndex").value())
    faces=[];face=[]
    for i in raw:
        face.append(-i-1 if i<0 else i)
        if i<0:
            if len(face)!=3: raise ValueError("Original faces must be triangulated")
            faces.append(tuple(face));face=[]
    if face: raise ValueError("Unterminated face")
    uvnode=g.one("LayerElementUV")
    uv=tuples(uvnode.one("UV").value(),2)
    uvi=list(uvnode.one("UVIndex").value())
    if len(uvi)!=3*len(faces): raise ValueError("UV index count mismatch")
    mat=list(g.one("LayerElementMaterial").one("Materials").value())
    if len(mat)==1: mat*=len(faces)
    if len(mat)!=len(faces): raise ValueError("Material count mismatch")
    return vertices,faces,uv,uvi,mat

def components(vertices,faces):
    # Weld only for island selection; the exported source points stay separate.
    keys={}; weld=[]
    for v in vertices:
        key=tuple(round(x,5) for x in v)
        if key not in keys: keys[key]=len(keys)
        weld.append(keys[key])
    parent=list(range(len(keys)))
    def root(a):
        while parent[a]!=a:
            parent[a]=parent[parent[a]];a=parent[a]
        return a
    for tri in faces:
        a,b,c=[root(weld[i]) for i in tri];parent[b]=a;parent[c]=a
    groups=collections.defaultdict(list)
    for i,tri in enumerate(faces): groups[root(weld[tri[0]])].append(i)
    result=[]
    for fis in groups.values():
        vis=sorted({v for f in fis for v in faces[f]})
        lo,hi=bounds([vertices[i] for i in vis])
        result.append({"faces":fis,"vertices":vis,"lo":lo,"hi":hi})
    return sorted(result,key=lambda c:(-len(c["faces"]),c["lo"]))

def squash_ellipsoid(vertices,indices,exponent,scale=(1.,1.,1.)):
    lo,hi=bounds([vertices[i] for i in indices])
    center=mul(add(lo,hi),.5);half=mul(sub(hi,lo),.5)
    for i in indices:
        p=vertices[i];out=[]
        for k in range(3):
            t=(p[k]-center[k])/half[k] if half[k]>1e-8 else 0.
            # Native sphere-axis epsilon is not a deliberate bevel.
            if abs(t)<1e-4: t=0.
            e=exponent[k] if isinstance(exponent,tuple) else exponent
            out.append(center[k]+math.copysign(abs(t)**e,t)*half[k]*scale[k])
        vertices[i]=tuple(out)

def sharpen_edge(t,lo,hi,band,amount):
    if t<lo+band:
        q=clamp((t-lo)/band)
        return lo+band*(q-amount*q*(1-q)*(1-q))
    if t>hi-band:
        q=clamp((hi-t)/band)
        return hi-band*(q-amount*q*(1-q)*(1-q))
    return t

def cabin_map(p,kind):
    x,y,z=p
    sill,top,widen,raise_top={
        "hatchback":(.94,1.52,.028,.035),
        "suv":(1.08,1.82,.018,.010),
        "pickup":(1.12,1.90,.014,.005)}[kind]
    rise=smooth((z-sill)/max(.1,top-sill))
    # Widen the upper greenhouse rather than inflate the whole vehicle.
    x+=math.copysign(widen*rise*smooth(abs(x)/.45),x)
    # Tighter roof-edge curvature; shared mapping on the native glazing.
    depth=top-z
    z+=raise_top*rise
    if depth<.16:
        z+=max(0.,depth)*.63*smooth((.16-depth)/.10)
    return (x,y,z)

def darken_cabin_uv(vertices,faces,uv,uvi,kind):
    # Exact reviewed source hashes guard these geometric island selectors and
    # atlas coordinates. The original vendor upholstery was cream/gray inside
    # the body atlas, independent of the runtime cabin shader/material.
    limits={"hatchback":(.64,-.18,1.20,.94,1.48,8,704),
            "suv":(.65,-.18,1.38,1.08,1.68,10,864),
            "pickup":(.64,-.15,.42,1.11,1.73,4,384)}
    swatches={"hatchback":(.461181640625,.152099609375),
              "suv":(.597900390625,.570556640625),
              "pickup":(.407958984375,.770751953125)}
    # The flat-normal swatches have metal/lamp-mask R/B=0. RGB and smoothness
    # sampled from the original, matching 2048-square source atlas textures.
    samples={"hatchback":((60,62,74),(0,0,0,101),297),
             "suv":((56,56,68),(0,0,0,7),129),
             "pickup":((56,56,68),(0,0,0,7),124)}
    x,yl,yh,zl,zh,expected_islands,expected_seat_faces=limits[kind]
    seats=[];hubs=[]
    for c in components(vertices,faces):
        lo,hi=c["lo"],c["hi"];n=len(c["faces"])
        if n in (80,112) and lo[0]>-x and hi[0]<x and lo[1]>yl and hi[1]<yh and lo[2]>=zl and hi[2]<=zh:
            seats.append(c)
        if n==72 and lo[0]>0 and hi[0]<.5 and lo[1]>-.5 and hi[1]<0 and lo[2]>1 and hi[2]<1.4:
            hubs.append(c)
    if len(seats)!=expected_islands or ordered_sum(len(c["faces"]) for c in seats)!=expected_seat_faces or len(hubs)!=1:
        raise ValueError("Original cabin island selection changed")
    selected={f for c in seats+hubs for f in c["faces"]}
    if len(selected)!=expected_seat_faces+72:raise ValueError("Cabin face overlap")
    center=swatches[kind];delta=1/4096
    # A small, nondegenerate UV triangle keeps a valid tangent basis; every
    # point is far inside the verified flat charcoal swatch and its mip guard.
    new_uv=list(uv)+[(center[0]-delta,center[1]-delta),
                     (center[0]+delta,center[1]-delta),(center[0],center[1]+delta)]
    new_uvi=list(uvi)
    for f in selected:new_uvi[3*f:3*f+3]=[len(uv),len(uv)+1,len(uv)+2]
    if new_uv[:len(uv)]!=uv:raise ValueError("Existing atlas coordinates changed")
    if any(new_uvi[i]!=uvi[i] for i in range(len(uvi)) if i//3 not in selected):
        raise ValueError("Exterior UV corner changed")
    rgb,pbr,margin=samples[kind]
    return new_uv,new_uvi,{"seat_islands":len(seats),"seat_triangles":expected_seat_faces,
            "steering_hub_triangles":72,"changed_uv_triangles":len(selected),
            "changed_uv_corners":3*len(selected),"atlas_uv_center":center,
            "atlas_swatch_rgb":rgb,"atlas_swatch_metal_lamp_smooth_rgba":pbr,
            "atlas_swatch_guard_pixels":margin,"exterior_uv_preserved":True,
            "original_uv_values_preserved":True,"material_slots_added":0}

def body_sculpt(g,kind):
    original,faces,uv,uvi,materials=geometry(g);v=list(original)
    islands=components(v,faces)
    if len(islands)<45 or len(islands[0]["faces"])<3500: raise ValueError("Unexpected body islands")
    hull,cabin=islands[0],islands[1]
    expected={"hatchback":(3712,2640),"suv":(3584,2668),"pickup":(3900,2280)}[kind]
    if (len(hull["faces"]),len(cabin["faces"]))!=expected: raise ValueError("Unexpected primary shells")
    half_width=max(abs(hull["lo"][0]),abs(hull["hi"][0]))
    hood_end={"hatchback":-.78,"suv":-.90,"pickup":-1.05}[kind]
    # A continuous fitted bonnet plane avoids discontinuous lifts at the
    # vendor mesh's irregular Y rows. Sample the actual central skin, then fit
    # one physical slope and a subtle 8 mm transverse crown.
    surface=BodySurface(original,faces,islands)
    begin=hull["lo"][1]+.20
    samples=[]
    for k in range(13):
        y=begin+(hood_end-begin)*k/12
        hit=surface.point(2,0.,y,1,offset=0.)
        if hit is not None:samples.append((y,hit[2]))
    if len(samples)<10:raise ValueError("Incomplete bonnet profile samples")
    mean_y=ordered_sum(p[0] for p in samples)/len(samples)
    mean_z=ordered_sum(p[1] for p in samples)/len(samples)
    slope=ordered_sum((y-mean_y)*(z-mean_z) for y,z in samples)/ordered_sum((y-mean_y)**2 for y,z in samples)
    intercept=mean_z-slope*mean_y
    for i in hull["vertices"]:
        x,y,z=original[i];a=abs(x)
        side=smooth((a-(half_width-.22))/.18)
        x+=math.copysign(.026*(1-math.exp(-max(0.,half_width-a)/.045))*side,x)
        # Narrow the broad moulded edge rolls into a controlled sheet-metal return.
        # This monotone map preserves the original wheel-opening topology.
        planar_input=abs(x)
        if planar_input>half_width-.18:
            q=clamp((planar_input-(half_width-.18))/.18)
            planar=half_width-.18*(1-q)**2.1
            x=math.copysign(planar_input+(planar-planar_input)*.76,x)
        y=sharpen_edge(y,hull["lo"][1],hull["hi"][1],.28,.94)
        oy=original[i][1]
        if oy<hood_end:
            crown=intercept+slope*oy-.008*(a/(half_width*.86))**2
            depth=crown-z
            upper=smooth((.15-depth)/.09)
            lateral=smooth((half_width-a-.015)/.18)
            longitudinal=smooth((oy-hull["lo"][1]-.08)/.20)*(1-smooth((oy-hood_end+.08)/.10))
            z+=.065*math.tanh((crown-z)/.065)*.94*upper*lateral*longitudinal
        if kind=="pickup" and .56<y<.72:
            x-=math.copysign(.010*math.sin(math.pi*(y-.56)/.16)**2,x)
        v[i]=(x,y,z)
    for i in cabin["vertices"]:v[i]=cabin_map(original[i],kind)

    changed_parts=[]
    for island in islands[2:]:
        n=len(island["faces"]);lo,hi=island["lo"],island["hi"]
        size=sub(hi,lo);center=mul(add(lo,hi),.5);ids=island["vertices"]
        if n==280 and size[0]>1.4 and size[1]>.18 and hi[2]<.70:
            # These source bumpers are scaled spheres. Reprofile their
            # same vertices into box-section bumpers with a small edge roll.
            squash_ellipsoid(v,ids,(.24,.24,.30))
            if kind=="pickup" and center[1]>2.3:
                # The middle step tread is slightly inset; ends retain
                # the original parking envelope and existing number plate.
                for i in ids:
                    x,y,z=v[i]
                    recess=.018*smooth((.48-abs(x))/.13)
                    v[i]=(x,y-recess*max(0.,(y-center[1])/(size[1]*.5)),z)
            changed_parts.append("rectangular_front_bumper" if center[1]<0 else "rectangular_rear_bumper")
        elif kind=="suv" and n==224 and lo[2]>1.75 and size[1]>1.4:
            squash_ellipsoid(v,ids,(.48,1.,.45),(.86,1.,.57))
            # Preserve the original lower attachment level.
            for i in ids:v[i]=(v[i][0],v[i][1],v[i][2]-.021)
            changed_parts.append("slim_roof_rail")
        elif n==140 and size[0]<.22 and size[1]<.16 and size[2]<.18 and abs(center[0])>.8:
            squash_ellipsoid(v,ids,(.45,.50,.44),(1.,.84,.74))
            changed_parts.append("crisp_mirror")
        elif n in (182,189) and size[0]>.25 and center[1]<-1.8 and .5<lo[2]<.85:
            squash_ellipsoid(v,ids,(.58,.72,.57))
            changed_parts.append("angular_headlamp")
        elif kind in ("suv","pickup") and n==176 and hi[2]>.87 and size[1]>.95:
            # Form a raised, flatter shoulder outside the circular tyre opening.
            # The inner flare ring stays at the original wheel-arch radius.
            axle=(lo[1]+hi[1])*.5
            for i in ids:
                x,y,z=v[i]
                lateral=smooth((abs(x)-.71)/.14)
                radius=math.hypot(y-axle,z-.37)
                outer=smooth((radius-.442)/.065)
                shoulder=smooth((abs(y-axle)-.13)/.16)*smooth((z-.53)/.17)
                v[i]=(x+math.copysign(.013*outer*lateral,x),y,z+.042*outer*shoulder*lateral)
            changed_parts.append("stamped_flare_shoulder")
        elif kind=="pickup" and n==576 and lo[1]>.5 and size[1]>1.8:
            # Slim the bed's soft rolled rail and establish a visible cab gap.
            for i in ids:
                x,y,z=v[i]
                y+=.025*(1-smooth((y-.564)/.22))
                z=center[2]+(z-center[2])*.58
                v[i]=(x,y,z)
            changed_parts.append("bed_rail_cab_separation")
    dark_uv,dark_uvi,cabin_report=darken_cabin_uv(original,faces,uv,uvi,kind)
    set_geometry(g,v,faces,dark_uv,dark_uvi,materials,original,crease=math.radians(42),preserve_uv=True)
    # Preserve the original polygon/edge/material arrays; only the explicitly
    # selected interior UV corners and three appended coordinates change.
    g.one("LayerElementUV").one("UV").set([c for p in dark_uv for c in p])
    g.one("LayerElementUV").one("UVIndex").set(dark_uvi)
    return {"body_parts":changed_parts,"bonnet_profile":{"slope":slope,"intercept":intercept,"samples":len(samples)},"cabin_uv":cabin_report,"moved_vertices":ordered_sum(length(sub(a,b))>1e-7 for a,b in zip(original,v)),
            "maximum_displacement":max(length(sub(a,b)) for a,b in zip(original,v)),
            "triangles_before":len(faces),"triangles_after":len(faces)}

def window_sculpt(g,kind):
    old,faces,uv,uvi,materials=geometry(g)
    v=[cabin_map(p,kind) for p in old]
    set_geometry(g,v,faces,uv,uvi,materials,old,crease=math.radians(60),preserve_uv=True)
    return {"moved_vertices":ordered_sum(length(sub(a,b))>1e-7 for a,b in zip(old,v)),
            "triangles_before":len(faces),"triangles_after":len(faces)}

class Wheel:
    def __init__(self):
        self.v=[];self.f=[];self.uv=[];self.uvi=[];self.mat=[]
    def point(self,p):
        self.v.append(tuple(p));return len(self.v)-1
    def face(self,ids,material,normal=None,coords=None):
        ids=list(ids)
        if normal is not None and dot(cross(sub(self.v[ids[1]],self.v[ids[0]]),sub(self.v[ids[2]],self.v[ids[0]])),normal)<0:
            ids.reverse()
            if coords is not None:coords=list(reversed(coords))
        for a in range(1,len(ids)-1):
            self.f.append((ids[0],ids[a],ids[a+1]));self.mat.append(material)
            for k in (0,a,a+1):
                self.uvi.append(len(self.uv));self.uv.append(coords[k] if coords is not None else (.5,.5))
    def ring(self,x,r,n=24):
        return [self.point((x,math.sin(2*math.pi*j/n)*r,math.cos(2*math.pi*j/n)*r)) for j in range(n)]
    def annulus(self,x,inner,outer,material,sign=1,n=24):
        a,b=self.ring(x,inner,n),self.ring(x,outer,n)
        for j in range(n):self.face([a[j],b[j],b[(j+1)%n],a[(j+1)%n]],material,(sign,0,0))
    def cylinder(self,x0,x1,r,material,sign=1,n=12,cy=0.,cz=0.):
        a=self.ring(x0,r,n);b=self.ring(x1,r,n)
        for i in a+b:
            p=self.v[i];self.v[i]=(p[0],p[1]+cy,p[2]+cz)
        ca,cb=self.point((x0,cy,cz)),self.point((x1,cy,cz))
        for j in range(n):
            k=(j+1)%n;rad=(0,math.sin(2*math.pi*(j+.5)/n),math.cos(2*math.pi*(j+.5)/n))
            self.face([a[j],a[k],b[k],b[j]],material,rad)
            self.face([ca,a[k],a[j]],material,(-sign,0,0))
            self.face([cb,b[j],b[k]],material,(sign,0,0))

def wheel_sculpt(g,kind):
    old,faces,uv,uvi,materials=geometry(g)
    if set(materials)!={0,1,2,3}:raise ValueError("Expected existing four wheel slots")
    outward=1 if ordered_sum(old[i][0] for f,m in zip(faces,materials) if m==1 for i in f)>0 else -1
    radius=max(math.hypot(p[1],p[2]) for p in old)
    width=max(abs(p[0]) for p in old)
    rim_radius=radius*{"hatchback":.68,"suv":.64,"pickup":.63}[kind]
    old_rim=radius*(.1885/.31 if kind=="hatchback" else .225/.37)
    rim_gain=rim_radius/old_rim
    w=Wheel();old_to_new={}
    rubber_uv=[]
    for fno,(face,mat) in enumerate(zip(faces,materials)):
        if mat!=0:continue
        inds=[]
        for i in face:
            if i not in old_to_new:
                x,y,z=old[i];r=math.hypot(y,z)
                blend=1-smooth((r/radius-.69)/.23)
                gain=1+(rim_gain-1)*blend
                old_to_new[i]=w.point((x,y*gain,z*gain))
            inds.append(old_to_new[i])
        coords=[uv[uvi[3*fno+j]] for j in range(3)]
        w.face(inds,0,coords=coords);rubber_uv.extend(coords)
    lip=width*.86
    profile=[(-width*.44,rim_radius*.93),(lip-.018,rim_radius*.91),
             (lip,rim_radius),(lip+.003,rim_radius*.975)]
    rings=[w.ring(outward*x,r) for x,r in profile]
    for i in range(len(rings)-1):
        for j in range(24):
            k=(j+1)%24
            midpoint=mul(add(w.v[rings[i][j]],w.v[rings[i+1][k]]),.5)
            expected=(0.,-midpoint[1],-midpoint[2]) if i==0 else (outward,0,0)
            w.face([rings[i][j],rings[i][k],rings[i+1][k],rings[i+1][j]],1,expected)
    spokes = {
        "hatchback": (6, (-1,1), .0085, .012, .160),
        "suv": (5, (0,), .019, .027, .065),
        "pickup": (6, (0,), .020, .034, -.050),
    }
    groups, branches, root_half, tip_half, sweep = spokes[kind]
    for j in range(groups):
        theta=2*math.pi*j/groups
        for branch in branches:
            points=[]
            for depth in (0.,-.014):
                for r,half,ax,angle in [(.24*rim_radius,root_half,.022,theta),
                                       (.95*rim_radius,tip_half,lip-.006,theta+sweep*(branch if branch else 1))]:
                    d=(math.sin(angle),math.cos(angle));t=(d[1],-d[0])
                    for side in (-1,1):
                        points.append(w.point((outward*(ax+depth),d[0]*r+t[0]*half*side,d[1]*r+t[1]*half*side)))
            center=tuple(ordered_sum(w.v[i][k] for i in points)/8 for k in range(3))
            for quad in ((0,1,3,2),(4,6,7,5),(0,4,5,1),(2,3,7,6),(0,2,6,4),(1,5,7,3)):
                ids=[points[k] for k in quad];mid=tuple(ordered_sum(w.v[i][k] for i in ids)/4 for k in range(3))
                w.face(ids,1,sub(mid,center))
    # Rotor is behind the spoke plane. A caliper would need a fixed/steering
    # chassis attachment; never bake one into a spinning wheel.
    w.annulus(outward*.009,rim_radius*.23,rim_radius*.74,2,outward)
    # The opaque, larger inner backing disc already hides the back rotor face.
    hub_r=radius*.14
    w.cylinder(outward*.020,outward*.044,hub_r,2,outward)
    bolts={"hatchback":4,"suv":5,"pickup":6}[kind]
    for j in range(bolts):
        theta=2*math.pi*j/bolts;bolt_r=hub_r*.72
        w.cylinder(outward*.045,outward*.051,.008,1,outward,6,math.sin(theta)*bolt_r,math.cos(theta)*bolt_r)
    center=w.point((-outward*width*.48,0,0));back=w.ring(-outward*width*.48,rim_radius*.91)
    # Use one guarded dark swatch of the existing tyre map for the hidden
    # barrel cap. This combines the two matte surfaces in one submission.
    def backing_uv(index):
        _, y, z = w.v[index]
        return (.3828125 + .0015*y/rim_radius, .904296875 + .0015*z/rim_radius)
    for j in range(24):
        triangle = [center, back[j], back[(j+1)%24]]
        w.face(triangle, 0, (-outward,0,0), [backing_uv(index) for index in triangle])
    if len(w.f)>len(faces):raise ValueError("Wheel triangle budget increased")
    if bounds(w.v)!=bounds(old):
        lo,hi=bounds(w.v);ol,oh=bounds(old)
        if max(abs(a-b) for a,b in zip(lo+hi,ol+oh))>1e-5:raise ValueError("Wheel envelope changed")
    set_geometry(g,w.v,w.f,w.uv,w.uvi,w.mat,None,crease=math.radians(44))
    return {"triangles_before":len(faces),"triangles_after":len(w.f),"rim_radius":rim_radius,
            "dish_depth":lip-.022,"spokes":groups*len(branches),"rubber_uv_sha256":digest(repr(rubber_uv).encode()),
            "rubber_faces":ordered_sum(m==0 for m in materials),"material_slots":3,"caliper_baked_into_spinning_wheel":False}

def set_geometry(g,v,f,uv,uvi,materials,old_v=None,crease=math.radians(45),preserve_uv=False):
    if not all(math.isfinite(x) for p in v for x in p):raise ValueError("Non-finite vertex")
    original_indices=g.one("PolygonVertexIndex").props[0].raw
    original_uvs=(g.one("LayerElementUV").one("UV").props[0].raw,g.one("LayerElementUV").one("UVIndex").props[0].raw)
    g.one("Vertices").set([c for p in v for c in p])
    if not preserve_uv:
        g.one("PolygonVertexIndex").set([i if j<2 else -i-1 for face in f for j,i in enumerate(face)])
        g.one("LayerElementUV").one("UV").set([c for p in uv for c in p])
        g.one("LayerElementUV").one("UVIndex").set(uvi)
        g.one("LayerElementMaterial").one("Materials").set(materials)
        g.one("LayerElementMaterial").one("MappingInformationType").set("ByPolygon")
        edge_set={};edges=[]
        for no,face in enumerate(f):
            for j in range(3):
                edge=tuple(sorted((face[j],face[(j+1)%3])))
                if edge not in edge_set:edge_set[edge]=True;edges.append(no*3+j)
        g.one("Edges").set(edges)
        for smoothing in g.find("LayerElementSmoothing"):
            if smoothing.one("MappingInformationType").value()=="ByPolygon":
                smoothing.one("Smoothing").set([1]*len(f))
    elif original_indices!=g.one("PolygonVertexIndex").props[0].raw or original_uvs!=(g.one("LayerElementUV").one("UV").props[0].raw,g.one("LayerElementUV").one("UVIndex").props[0].raw):
        raise ValueError("Body UV/topology modified")
    rebuild_frames(g,v,f,uv,uvi,materials,old_v,crease)

def rebuild_frames(g,v,faces,uv,uvi,materials,old_v,crease):
    normal_node=g.one("LayerElementNormal")
    old_normals=tuples(normal_node.one("Normals").value(),3)
    old_ni=list(normal_node.one("NormalsIndex").value())
    face_vectors=[];face_normals=[];tangents=[];bitangents=[]
    for no,face in enumerate(faces):
        a,b,c=[v[i] for i in face];ab,ac=sub(b,a),sub(c,a);fv=cross(ab,ac)
        if length(fv)<1e-13:
            # Original vendor meshes contain microscopic UV seam slivers;
            # never introduce an exact zero-area triangle.
            if old_v is None: raise ValueError("Degenerate regenerated geometry")
            oa,ob,oc=[old_v[i] for i in face]
            if length(cross(sub(ob,oa),sub(oc,oa)))>1e-10:raise ValueError("Sculpt collapsed a source face")
        face_vectors.append(fv);face_normals.append(unit(fv))
        ua,ub,uc=[uv[uvi[no*3+j]] for j in range(3)]
        du,dv=sub(ub,ua),sub(uc,ua);det=du[0]*dv[1]-du[1]*dv[0]
        if abs(det)>1e-12:
            tangents.append(mul(sub(mul(ab,dv[1]),mul(ac,du[1])),1/det))
            bitangents.append(mul(sub(mul(ac,du[0]),mul(ab,dv[0])),1/det))
        else:tangents.append((0.,1.,0.));bitangents.append((0.,0.,1.))
    groups=collections.defaultdict(list)
    for no,face in enumerate(faces):
        for j,i in enumerate(face):
            position=old_v[i] if old_v is not None else v[i]
            old_n=old_normals[old_ni[no*3+j]] if old_v is not None else (0,0,0)
            key=(tuple(round(c,6) for c in position),materials[no])
            groups[key].append((no,j))
    cos_limit=math.cos(crease);normals=[];ni=[0]*(3*len(faces));corner_t=[None]*len(ni);corner_b=[None]*len(ni)
    for corners in groups.values():
        # Smoothing follows connected face fans across actual shared edges.
        # An all-pairs angle cluster splits a smoothly curved fan whenever
        # distant faces span >crease, creating arbitrary visible normal cracks
        # even though each adjacent dihedral is shallow. Preserve authored
        # normal islands with an angular comparison, then cut only locally
        # sharp geometric edges. Decimal normal bins split nearly identical
        # source UV-seam normals merely because they straddle a rounding bound.
        parent=list(range(len(corners)));edges=collections.defaultdict(list)
        def root(i):
            while parent[i]!=i:parent[i]=parent[parent[i]];i=parent[i]
            return i
        for ci,(no,j) in enumerate(corners):
            tri=faces[no]
            for k in ((j+1)%3,(j+2)%3):
                position=old_v[tri[k]] if old_v is not None else v[tri[k]]
                key=tuple(round(c,6) for c in position)
                for other in edges[key]:
                    other_face,other_corner=corners[other]
                    authored_continuous=True
                    if old_v is not None:
                        na=old_normals[old_ni[no*3+j]];nb=old_normals[old_ni[other_face*3+other_corner]]
                        la,lb=length(na),length(nb)
                        authored_continuous=(la<1e-8 and lb<1e-8) or (la>1e-8 and lb>1e-8 and dot(na,nb)>=math.cos(math.radians(1.))*la*lb)
                    if authored_continuous and dot(face_normals[no],face_normals[other_face])>=cos_limit:
                        a,b=root(ci),root(other)
                        if a!=b:parent[max(a,b)]=min(a,b)
                edges[key].append(ci)
        fans=collections.OrderedDict()
        for ci,corner in enumerate(corners):fans.setdefault(root(ci),[]).append(corner)
        clusters=list(fans.values())
        for cluster in clusters:
            weighted=(0.,0.,0.);ts=(0.,0.,0.);bs=(0.,0.,0.)
            for no,j in cluster:
                tri=faces[no];p=v[tri[j]];a=unit(sub(v[tri[(j+1)%3]],p));b=unit(sub(v[tri[(j+2)%3]],p))
                angle=math.acos(clamp(dot(a,b),-1,1))
                weighted=add(weighted,mul(face_vectors[no],angle))
                ts=add(ts,tangents[no]);bs=add(bs,bitangents[no])
            normal=unit(weighted);tangent=unit(sub(ts,mul(normal,dot(normal,ts))))
            if abs(dot(normal,tangent))>.01:
                tangent=unit(cross((1.,0.,0.) if abs(normal[0])<.9 else (0.,1.,0.),normal))
            bitangent=mul(unit(cross(normal,tangent)),-1 if dot(cross(normal,tangent),bs)<0 else 1)
            idx=len(normals);normals.append(normal)
            for no,j in cluster:
                k=no*3+j;ni[k]=idx;corner_t[k]=tangent;corner_b[k]=bitangent
    normal_node.one("Normals").set([c for p in normals for c in p])
    normal_node.one("NormalsIndex").set(ni)
    for name,values in (("LayerElementTangent",corner_t),("LayerElementBinormal",corner_b)):
        nodes=g.find(name)
        if nodes:
            node=nodes[0];key="Tangents" if name.endswith("Tangent") else "Binormals"
            node.one(key).set([c for p in values for c in p])
    if max(abs(length(n)-1) for n in normals)>1e-5:raise ValueError("Non-unit normal")

# Additional body details are baked into the existing atlas/submesh.
DETAIL_SWATCHES={
    "hatchback":{"dark":(.461181640625,.152099609375),"metal":(.087646484375,.537841796875),"lens":(.970458984375,.749755859375),"amber":(.119384765625,.990478515625)},
    "suv":{"dark":(.597900390625,.570556640625),"metal":(.934326171875,.454833984375),"lens":(.174072265625,.951416015625),"amber":(.670654296875,.682373046875)},
    "pickup":{"dark":(.407958984375,.770751953125),"metal":(.644775390625,.650634765625),"lens":(.556396484375,.780517578125),"amber":(.854248046875,.705810546875)},
}

class BodyDetailMesh:
    def __init__(self,kind):
        self.v=[];self.f=[];self.uvi=[];self.uv=[];self.point_ids={};self.swatches={};self.face_keys=set()
        for name,(u,v) in DETAIL_SWATCHES[kind].items():
            start=len(self.uv);d=1/8192
            self.uv.extend(((u-d,v-d),(u+d,v-d),(u,v+d)))
            self.swatches[name]=(start,start+1,start+2)
    def point(self,p):
        key=tuple(round(x,9) for x in p)
        if key not in self.point_ids:
            self.point_ids[key]=len(self.v);self.v.append(tuple(p))
        return self.point_ids[key]
    def polygon(self,points,swatch,normal):
        points=list(points)
        if dot(cross(sub(points[1],points[0]),sub(points[2],points[0])),normal)<0:points.reverse()
        ids=[self.point(p) for p in points]
        for j in range(1,len(ids)-1):
            tri=(ids[0],ids[j],ids[j+1])
            if length(cross(sub(self.v[tri[1]],self.v[tri[0]]),sub(self.v[tri[2]],self.v[tri[0]])))<1e-12:
                raise ValueError("Degenerate detail face")
            key=tuple(sorted(tri))
            if key in self.face_keys:continue
            self.face_keys.add(key)
            self.f.append(tri);self.uvi.extend(self.swatches[swatch])
    def quad(self,a,b,c,d,swatch,normal):self.polygon((a,b,c,d),swatch,normal)

class BodySurface:
    def __init__(self,vertices,faces,islands):
        self.projections={(axis,sign):[] for axis in range(3) for sign in (-1,1)}
        self.cache={}
        for ci in range(len(islands)):
            if len(islands[ci]["faces"])<100:continue
            for fi in islands[ci]["faces"]:
                p,q,r=[vertices[i] for i in faces[fi]];u,v=sub(q,p),sub(r,p);normal=unit(cross(u,v))
                for axis in range(3):
                    j,k=[a for a in range(3) if a!=axis]
                    det=u[j]*v[k]-v[j]*u[k]
                    if abs(det)<1e-12:continue
                    sign=1 if normal[axis]>0 else -1
                    if normal[axis]*sign<.04:continue
                    box=(min(p[j],q[j],r[j]),max(p[j],q[j],r[j]),min(p[k],q[k],r[k]),max(p[k],q[k],r[k]))
                    self.projections[(axis,sign)].append((box,p,u,v,det))
    def point(self,axis,a,b,sign,offset=.0018):
        key=(axis,a,b,sign,offset)
        if key in self.cache:return self.cache[key]
        j,k=[i for i in range(3) if i!=axis];hits=[]
        for box,p,u,v,det in self.projections[(axis,sign)]:
            if a<box[0]-1e-7 or a>box[1]+1e-7 or b<box[2]-1e-7 or b>box[3]+1e-7:continue
            da,db=a-p[j],b-p[k]
            f=(da*v[k]-v[j]*db)/det;g=(u[j]*db-da*u[k])/det
            if f>=-1e-7 and g>=-1e-7 and f+g<=1+1e-7:
                hits.append(p[axis]+f*u[axis]+g*v[axis])
        if not hits:self.cache[key]=None;return None
        t=max(hits) if sign>0 else min(hits);out=[0.,0.,0.]
        out[j]=a;out[k]=b;out[axis]=t+sign*offset
        result=tuple(out);self.cache[key]=result;return result

def panel_ribbon(mesh,surface,axis,path,sign,width=.0032,closed=False,step=.16,bevel=0.):
    segments=list(zip(path,path[1:]))
    if closed:segments.append((path[-1],path[0]))
    normal=[0.,0.,0.];normal[axis]=sign
    made=0;missed=0;splits=0;maximum_residual=0.;bridges=0;maximum_bridge=0.
    def emit(a,b,perpendicular,depth=0):
        nonlocal made,missed,splits,maximum_residual,bridges,maximum_bridge
        endpoints=[]
        for c,s in ((a,-1),(a,1),(b,1),(b,-1)):
            p=add(c,mul(perpendicular,s));endpoints.append(surface.point(axis,p[0],p[1],sign))
        if any(p is None for p in endpoints):missed+=1;return
        error=0.;delta=sub(b,a)
        for fraction in (.25,.5,.75):
            middle=add(a,mul(delta,fraction))
            for side,first,last in ((-1,endpoints[0],endpoints[3]),(1,endpoints[1],endpoints[2])):
                p=add(middle,mul(perpendicular,side));actual=surface.point(axis,p[0],p[1],sign)
                if actual is None:missed+=1;return
                chord=first[axis]+fraction*(last[axis]-first[axis])
                error=max(error,abs(actual[axis]-chord))
        if error>.0009 and depth<12 and length(delta)>.00025:
            middle=add(a,mul(delta,.5));splits+=1
            emit(a,middle,perpendicular,depth+1);emit(middle,b,perpendicular,depth+1);return
        if error>.0015:
            # At a genuine sheet/shoulder step the visible contour has a small
            # depth jump. Connect that mechanical return explicitly; never
            # hide a large hole or cabin mismatch behind a floating ribbon.
            if axis!=0 or length(delta)>.00025 or error>.020:
                raise ValueError("Panel surface discontinuity: axis=%d points=%r -> %r residual=%g"%(axis,a,b,error))
            bridges+=1;maximum_bridge=max(maximum_bridge,error)
        else:maximum_residual=max(maximum_residual,error)
        mesh.polygon(endpoints,"dark",normal);made+=1
        if bevel:
            outer=[]
            for c,side in ((a,-1),(a,1),(b,1),(b,-1)):
                q=add(c,mul(perpendicular,side*(1+2*bevel/width)))
                point=surface.point(axis,q[0],q[1],sign,offset=.0008)
                if point is None:raise ValueError("Missing bonnet bevel surface")
                outer.append(point)
            mesh.polygon((outer[0],endpoints[0],endpoints[3],outer[3]),"paint",normal)
            mesh.polygon((endpoints[1],outer[1],outer[2],endpoints[2]),"paint",normal)
    for a,b in segments:
        d=sub(b,a);span=length(d)
        if span<1e-7:continue
        perpendicular=(-d[1]/span*width*.5,d[0]/span*width*.5)
        count=max(1,math.ceil(span/step))
        for j in range(count):emit(add(a,mul(d,j/count)),add(a,mul(d,(j+1)/count)),perpendicular)
    return {"segments":made,"missing_surface_segments":missed,"width_metres":width,
            "adaptive_splits":splits,"maximum_surface_chord_error_metres":maximum_residual,
            "surface_lift_metres":.0018,"paint_bevel_width_metres":bevel,"hard_sheet_returns":bridges,"maximum_sheet_return_metres":maximum_bridge}

def lamp_rectangle(lo,hi,y,inset=0.,corner=.007):
    x0,x1=lo[0]+inset,hi[0]-inset;z0,z1=lo[2]+inset,hi[2]-inset
    c=min(corner,(x1-x0)*.2,(z1-z0)*.2)
    return [(x0+c,y,z0),(x1-c,y,z0),(x1,y,z0+c),(x1,y,z1-c),
            (x1-c,y,z1),(x0+c,y,z1),(x0,y,z1-c),(x0,y,z0+c)]

def projector_ring(cx,cz,y,r,n=12):
    return [(cx+math.cos(2*math.pi*j/n)*r,y,cz+math.sin(2*math.pi*j/n)*r) for j in range(n)]

def glass_gaskets(mesh,window,kind):
    original,faces,uv,uvi,mat=geometry(window);v=original
    total=0
    for c in components(v,faces):
        edge_faces=collections.defaultdict(list);positions={}
        for no in c["faces"]:
            keys=[]
            for i in faces[no]:
                key=tuple(round(x,5) for x in v[i]);positions[key]=v[i];keys.append(key)
            for j in range(3):edge_faces[tuple(sorted((keys[j],keys[(j+1)%3])))].append(no)
        boundary=[(edge,fs[0]) for edge,fs in edge_faces.items() if len(fs)==1]
        center=mul(add(c["lo"],c["hi"]),.5)
        for (ka,kb),face in boundary:
            a,b=positions[ka],positions[kb];tri=faces[face]
            normal=unit(cross(sub(v[tri[1]],v[tri[0]]),sub(v[tri[2]],v[tri[0]])))
            tangent=unit(sub(b,a));out=unit(cross(tangent,normal));mid=mul(add(a,b),.5)
            if dot(out,sub(mid,center))<0:out=mul(out,-1)
            lift=mul(normal,.002)
            # Narrow rubber outside, ceramic frit on the glass side.
            aa=add(add(a,mul(out,.0035)),lift);bb=add(add(b,mul(out,.0035)),lift)
            cc=add(add(b,mul(out,-.0065)),lift);dd=add(add(a,mul(out,-.0065)),lift)
            mesh.quad(aa,bb,cc,dd,"dark",normal);total+=1
    return {"windows":len(components(v,faces)),"edge_segments":total,"triangles":total*2,
            "outer_rubber_width_metres":.0035,"inner_frit_width_metres":.0065}

def wheelhouse_liners(detail, kind):
    # Continuous, inward-facing wheel tubs sit inside the painted arch lip.
    # A solid inboard wall closes the view through to the opposite fender.
    front, rear, hub_z, arch_radius, inner_x = {
        "hatchback": (-1.22,1.20,.31,.369,.600),
        "suv": (-1.30,1.30,.37,.439,.620),
        "pickup": (-1.62,1.62,.37,.439,.640),
    }[kind]
    radius = arch_radius-.012
    for axle in (front,rear):
        for sign in (-1,1):
            # Keep the rear liner inside the new cargo housing, with its
            # existing radial clearance and outer fender lip unchanged.
            inside, lip = sign*(.530 if kind=="pickup" and axle>0 else inner_x-.18), sign*(inner_x+.19)
            center = (inside,axle,hub_z)
            for i in range(14):
                a,b=[math.radians(-100+200*k/14) for k in (i,i+1)]
                y0,z0=axle+radius*math.sin(a),hub_z+radius*math.cos(a)
                y1,z1=axle+radius*math.sin(b),hub_z+radius*math.cos(b)
                near,far=(inside,y0,z0),(inside,y1,z1)
                detail.polygon((center,near,far),"dark",(sign,0,0))
                inward=(0,2*axle-y0-y1,2*hub_z-z0-z1)
                detail.quad(near,far,(lip,y1,z1),(lip,y0,z0),"dark",inward)


def parked_wipers(mesh, kind):
    d = CABIN_DESIGNS[kind]
    slope = (d["front_roof"]-d["front_base"])/(d["roof_edge"]-d["base_z"])
    def surface(x,z,lift):
        return (x,d["front_base"]+(z-d["base_z"])*slope-lift,z)
    def strip(a,b,width,lift):
        dx,dz=b[0]-a[0],b[1]-a[1]
        scale=width*.5/math.hypot(dx,dz)
        nx,nz=-dz*scale,dx*scale
        mesh.quad(surface(a[0]+nx,a[1]+nz,lift),surface(b[0]+nx,b[1]+nz,lift),
                  surface(b[0]-nx,b[1]-nz,lift),surface(a[0]-nx,a[1]-nz,lift),"dark",(0,-1,0))
    sill = d["front_glass_bottom"]
    for pivot in (-.19,.43):
        strip((pivot,sill-.015),(pivot-.10,sill+.049),.014,.009)
        strip((pivot-.37,sill+.064),(pivot+.13,sill+.035),.013,.013)



def wrap_front_bumper(detail, first_face, kind, face_y, mid, half_height):
    """Sweep the bumper wings into the lower nose, preserving a closed skin.

    Split at each plan-profile crease before deformation.  This makes the
    broad center and tapered return panels genuinely planar; it also gives
    every shared edge the same split points, without a floating outer shell.
    """
    half, straight, shoulder, shoulder_sweep, end_sweep, end_depth = {
        'hatchback':(.765,.605,.700,.030,.150,.85),
        'suv':(.822,.680,.780,.035,.150,.60),
        'pickup':(.858,.700,.820,.035,.168,.65),
    }[kind]
    source_faces=list(detail.f[first_face:])
    source_uv=list(detail.uvi[first_face*3:])
    del detail.f[first_face:]
    del detail.uvi[first_face*3:]
    detail.face_keys={tuple(sorted(tri)) for tri in detail.f}
    by_uv={tuple(ids):name for name,ids in detail.swatches.items()}
    def section(a):
        if a<=straight:return 0.,0.
        q=min(1.,(a-straight)/(half-straight))
        if a<=shoulder:
            sweep=shoulder_sweep*(a-straight)/(shoulder-straight)
        else:
            sweep=shoulder_sweep+(end_sweep-shoulder_sweep)*(a-shoulder)/(half-shoulder)
        return sweep,q
    def position(p):
        x,y,z=p;sweep,q=section(abs(x))
        return (x,face_y+sweep+(y-face_y)*(1.-q*(1.-end_depth)),
                mid+(z-mid)*(1.-.20*q))
    def clip(poly,plane):
        left=[];right=[]
        for a,b in zip(poly,poly[1:]+poly[:1]):
            da,db=a[0]-plane,b[0]-plane
            if da<=1e-12:left.append(a)
            if da>=-1e-12:right.append(a)
            if (da<-1e-12 and db>1e-12) or (da>1e-12 and db<-1e-12):
                t=da/(da-db);point=add(a,mul(sub(b,a),t))
                left.append(point);right.append(point)
        return left,right
    shell_triangles=0
    for no,tri in enumerate(source_faces):
        first_emitted=len(detail.f)
        polys=[[detail.v[i] for i in tri]]
        for plane in (-shoulder,-straight,straight,shoulder):
            next_polys=[]
            for poly in polys:
                if min(p[0] for p in poly)<plane-1e-12 and max(p[0] for p in poly)>plane+1e-12:
                    next_polys.extend(p for p in clip(poly,plane) if len(p)>=3)
                else:next_polys.append(poly)
            polys=next_polys
        swatch=by_uv[tuple(source_uv[3*no:3*no+3])]
        for poly in polys:
            points=[position(p) for p in poly]
            normal=cross(sub(points[1],points[0]),sub(points[2],points[0]))
            if length(normal)<1e-12:continue
            detail.polygon(points,swatch,normal)
        if no<len(source_faces)-2:shell_triangles+=len(detail.f)-first_emitted
    return {'front_width_before_final_proportions':half*2,
            'outer_wing_sweep_metres':end_sweep,
            'end_height_scale':.80,'end_depth_scale':end_depth,
            'plan_profile_breaks':[-shoulder,-straight,straight,shoulder],
            'triangles_before_wrap':len(source_faces),
            'triangles_after_wrap':len(detail.f)-first_face,
            'closed_shell_triangles':shell_triangles,
            'center_intake_and_plate_position_preserved':True}


def wrap_hatch_rear_bumper(detail,first_face,face_y,mid,low):
    """Slim painted rear fascia with swept ends and a graphite lower apron."""
    half,straight,sweep=.805,.660,.065
    cut_z=low+.055
    source_faces=list(detail.f[first_face:]);source_uv=list(detail.uvi[first_face*3:])
    del detail.f[first_face:];del detail.uvi[first_face*3:]
    detail.face_keys={tuple(sorted(tri)) for tri in detail.f}
    by_uv={tuple(ids):name for name,ids in detail.swatches.items()}
    def clip(poly,axis,plane):
        left=[];right=[]
        for a,b in zip(poly,poly[1:]+poly[:1]):
            da,db=a[axis]-plane,b[axis]-plane
            if da<=1e-12:left.append(a)
            if da>=-1e-12:right.append(a)
            if (da<-1e-12 and db>1e-12) or (da>1e-12 and db<-1e-12):
                point=add(a,mul(sub(b,a),da/(da-db)));left.append(point);right.append(point)
        return left,right
    def position(p):
        x,y,z=p;q=clamp((abs(x)-straight)/(half-straight))
        return (x,face_y-sweep*q+(y-face_y)*(1.-.15*q),mid+(z-mid)*(1.-.20*q))
    for no,tri in enumerate(source_faces):
        polys=[[detail.v[i] for i in tri]]
        for axis,plane in ((0,-straight),(0,straight),(2,cut_z)):
            pieces=[]
            for poly in polys:
                if min(p[axis] for p in poly)<plane-1e-12 and max(p[axis] for p in poly)>plane+1e-12:
                    pieces.extend(p for p in clip(poly,axis,plane) if len(p)>=3)
                else:pieces.append(poly)
            polys=pieces
        original_swatch=by_uv[tuple(source_uv[3*no:3*no+3])]
        for poly in polys:
            swatch='dark' if sum(p[2] for p in poly)/len(poly)<cut_z-1e-12 else original_swatch
            points=[position(p) for p in poly]
            normal=cross(sub(points[1],points[0]),sub(points[2],points[0]))
            if length(normal)<1e-12:continue
            detail.polygon(points,swatch,normal)
    return {'applied':True,'rear_width_before_final_proportions':2*half,
            'outer_wing_sweep_metres':sweep,'end_height_scale':.8,
            'graphite_lower_apron_height_metres':.055,
            'closed_shell_triangles':len(detail.f)-first_face,
            'center_position_preserved':True,
            'redundant_lip_projection_removed_metres':.0008}


def pressed_bumpers(mesh,vertices,islands,kind):
    """Replace spherical bumper and chrome-strip islands, using the body atlas.

    Closed volumes have a flat intake center, swept tapered wings and 12 mm edge chamfers.
    Existing plates remain. No additional mesh node, material or overlay shell.
    """
    bumpers=[c for c in islands if len(c['faces'])==280 and
             c['hi'][0]-c['lo'][0]>1.4 and c['hi'][2]<.70]
    if len(bumpers)!=2:raise ValueError('Expected two reviewed bumper volumes')
    removed=set();report=[]
    for part in bumpers:
        lo,hi=part['lo'],part['hi'];front=(lo[1]+hi[1])<0;sign=-1 if front else 1
        removed.update(part['faces'])
        half={'hatchback':.765,'suv':.822,'pickup':.858}[kind] if front else (hi[0]-lo[0])*.5+.018
        if kind=='hatchback' and not front:half=.805
        first_bumper_face=len(mesh.f)
        low,high=lo[2],hi[2]
        if kind=='hatchback' and not front:high=low+.170
        if kind=='pickup' and front:high-=.045
        if kind=='pickup' and not front:low-=.010
        face_y=lo[1] if front else hi[1]
        back_y=face_y-sign*.13
        mid=(low+high)*.5;h=(high-low)*.5;bevel=min(.012,h*.18)
        corner=.024
        def outline(w,h,c):
            return [(-w+c,-h),(w-c,-h),(w,-h+c),(w,h-c),
                    (w-c,h),(-w+c,h),(-w,h-c),(-w,-h+c)]
        shape=outline(half,h,corner)
        # Offset the eight edges by the bevel width. The diagonal inset is
        # sqrt(2)*bevel; this retains parallel, uniform chamfer surfaces.
        inner_corner=corner-(2-math.sqrt(2))*bevel
        front_shape=outline(half-bevel,h-bevel,inner_corner)
        front_ring=[(x,face_y,mid+z) for x,z in front_shape]
        outer=[(x,face_y-sign*bevel,mid+z) for x,z in shape]
        back=[(x,back_y,mid+z) for x,z in shape]
        face='paint' if kind=='hatchback' else 'dark'
        if front:
            # Real lower-air opening, with sealed graphite cavity, replaces
            # the flat bright central rectangle and frees the bumper face.
            bottom_width,top_width={'hatchback':(.535,.595),'suv':(.530,.590),'pickup':(.550,.620)}[kind]
            z0,z1=low+.034,high-.030;corner=.012
            hole=[(-bottom_width+corner,z0),(bottom_width-corner,z0),
                  (bottom_width,z0+corner),(top_width,z1-corner),
                  (top_width-corner,z1),(-top_width+corner,z1),
                  (-top_width,z1-corner),(-bottom_width,z0+corner)]
            mouth=[(x,face_y,z) for x,z in hole]
            cavity=[(x,face_y-sign*.028,z) for x,z in hole]
            for i in range(8):
                j=(i+1)%8
                mesh.quad(front_ring[i],front_ring[j],mouth[j],mouth[i],face,(0,sign,0))
                midhole=((mouth[i][0]+mouth[j][0])*.5,face_y,(mouth[i][2]+mouth[j][2])*.5)
                mesh.quad(mouth[i],mouth[j],cavity[j],cavity[i],'dark',(-midhole[0],0,mid-midhole[2]))
            mesh.polygon(cavity,'dark',(0,sign,0))
        elif kind in ("suv","pickup"):
            # Recess the center between the step shoulders. The pickup plate
            # remains on the tailgate. The SUV plate mounts in the recess.
            width=.290 if kind=="suv" else .335
            lower,upper=low+.042,high-.014
            inset=outline(width,(upper-lower)*.5,.016)
            mouth=[(x,face_y,(upper+lower)*.5+z) for x,z in inset]
            floor=[(x,face_y-.061,z) for x,_,z in mouth]
            for i in range(8):
                j=(i+1)%8
                mesh.quad(front_ring[i],front_ring[j],mouth[j],mouth[i],face,(0,1,0))
                x=(mouth[i][0]+mouth[j][0])*.5
                z=(mouth[i][2]+mouth[j][2])*.5
                mesh.quad(mouth[i],mouth[j],floor[j],floor[i],"dark",(-x,0,mid-z))
            mesh.polygon(floor,"dark",(0,1,0))
            for side in (-1,1):
                # The bevel and shadow at each tread break up the full-width slab.
                x0,x1=sorted((side*(width+.038),side*(half-.067)))
                mesh.polygon([(x0,face_y-.045,high+.003),(x1,face_y-.050,high+.003),
                              (x1-.012,face_y-.099,high+.003),(x0+.012,face_y-.103,high+.003)],
                             "dark",(0,0,1))
        else:mesh.polygon(front_ring,face,(0,sign,0))
        mesh.polygon(back,'dark',(0,-sign,0))
        for i in range(8):
            j=(i+1)%8
            mesh.quad(front_ring[i],front_ring[j],outer[j],outer[i],
                      'dark' if i in (0,1,7) else face,
                      (outer[i][0]+outer[j][0],sign,outer[i][2]+outer[j][2]-2*mid))
            mesh.quad(outer[i],outer[j],back[j],back[i],
                      'dark' if i in (0,1,7) else face,
                      (outer[i][0]+outer[j][0],0,outer[i][2]+outer[j][2]-2*mid))
        # Bright central skid boards were rejected in round1 native photos.
        # A flat graphite lower lip establishes a sharp grounded silhouette.
        lip_half=half-corner-.002;lip_low=low+bevel+.001
        if front or kind!='hatchback':
            mesh.quad((-lip_half,face_y+sign*.0008,lip_low),(lip_half,face_y+sign*.0008,lip_low),
                      (lip_half,face_y+sign*.0008,lip_low+.020),(-lip_half,face_y+sign*.0008,lip_low+.020),
                      'dark',(0,sign,0))
        wrap_report=wrap_front_bumper(mesh,first_bumper_face,kind,face_y,mid,h) if front else (wrap_hatch_rear_bumper(mesh,first_bumper_face,face_y,mid,low) if kind=='hatchback' else {'applied':False})
        plates=[]
        for c in islands:
            a,b=c['lo'],c['hi']
            if len(c['faces'])!=100 or not a[0]<-.20<.20<b[0]:continue
            if (a[1]+b[1])*sign<=0 or abs((a[1]+b[1])*.5-face_y)>.08:continue
            if b[2]<=low or a[2]>=high:continue
            # Original curved plate volumes were fitted to the discarded
            # spherical bumper. Keep UVs/topology and use a 6 mm mounting
            # depth, entirely 3 mm in front of the new center insert.
            distances=[sign*vertices[i][1] for i in c['vertices']]
            near,far=min(distances),max(distances)
            if far-near<1e-6:raise ValueError('Degenerate original plate depth')
            insert_out=sign*face_y+(-.059 if kind=='suv' and not front else .002)
            back_out=insert_out+.003;thickness=.006
            for i in c['vertices']:
                x,y,z=vertices[i]
                t=(sign*y-near)/(far-near)
                vertices[i]=(x,sign*(back_out+t*thickness),z)
            plates.append({'triangles':len(c['faces']),'thickness_metres':thickness,
                           'insert_clearance_metres':.003,'back_y':sign*back_out,
                           'front_y':sign*(back_out+thickness),'uvs_preserved':True})
        for c in islands:
            n=len(c['faces']);a,b=c['lo'],c['hi']
            if n not in (100,110,200):continue
            if b[0]-a[0]<.30 or (a[0]<-.20 and b[0]>.20 and n==100):continue
            if a[2]>=lo[2]-.01 and b[2]<=hi[2]+.01 and abs((a[1]+b[1])*.5-face_y)<.065:
                removed.update(c['faces'])
        report.append({'front':front,'face_y':face_y,'width':2*half,'height':high-low,
                       'perimeter_bevel_depth_metres':bevel,'perimeter_bevel_width_metres':bevel,
                       'closed_shell_triangles':wrap_report.get('closed_shell_triangles',44),'fitted_plates':plates,'integrated_wings':wrap_report})
    return removed,report


PROPORTION_REVISION=9
BODY_WIDTH_GAIN={'hatchback':.030,'suv':.065,'pickup':.065}
WHEEL_WIDTH_SCALE={'hatchback':1.06,'suv':1.08,'pickup':1.12}
WHEEL_TRACK_OFFSET={'hatchback':.032,'suv':.040,'pickup':.035}

def proportion_point(p,kind):
    x,y,z=p
    # Broaden the sheet-metal stance while retaining a smooth central bonnet.
    x+=math.copysign(BODY_WIDTH_GAIN[kind]*smooth(abs(x)/.55),x)
    if kind=='hatchback' and z>.985:
        # Correct the over-tall hot-hatch greenhouse, including its attached
        # glass, trim and original interior, as one continuous monotone map.
        z=.985+(z-.985)*(.415/.570)
    return (x,y,z)

def final_proportions(g,kind):
    label=g.props[1].value.split('\0',1)[0]
    v,f,uv,uvi,materials=geometry(g)
    if '_wheel_' in label:
        outward=1 if label.endswith(('_fl','_rl')) else -1
        new=[(p[0]*WHEEL_WIDTH_SCALE[kind]+outward*WHEEL_TRACK_OFFSET[kind],p[1],p[2]) for p in v]
    elif label.endswith(('_body','_windows')):
        new=[proportion_point(p,kind) for p in v]
    else:return {'applied':False}
    set_geometry(g,new,f,uv,uvi,materials,v,crease=math.radians(42),preserve_uv=True)
    return {'applied':True,'revision':PROPORTION_REVISION,'triangles_unchanged':len(f),
            'maximum_displacement':max(length(sub(a,b)) for a,b in zip(v,new)),
            'width_scale':WHEEL_WIDTH_SCALE[kind] if '_wheel_' in label else None,
            'track_offset':WHEEL_TRACK_OFFSET[kind] if '_wheel_' in label else None,
            'rolling_radius_and_uvs_preserved':True if '_wheel_' in label else None}

def finish_body_detail(g,window,kind,cabin):
    vertices,faces,uv,uvi,materials=geometry(g);islands=components(vertices,faces)
    detail=BodyDetailMesh(kind);surface=BodySurface(vertices,faces,[islands[0]])
    covers=[c for c in islands if len(c["faces"]) in (182,189) and c["hi"][1]<-1.8 and c["lo"][2]>.50]
    if len(covers)!=2:raise ValueError("Expected two original opaque lamp covers")
    remove=grille_cassette(detail,islands,islands[0],kind,surface);lamps=[]
    bumper_remove,bumper_report=pressed_bumpers(detail,vertices,islands,kind)
    remove.update(bumper_remove)
    parked_wipers(detail,kind)
    for cover in covers:
        lo,hi=cover["lo"],cover["hi"]
        related=[c for c in islands if len(c["faces"]) in (130,60) and c["hi"][1]<-1.8
                 and c["lo"][0]>=lo[0]-.001 and c["hi"][0]<=hi[0]+.001
                 and c["lo"][2]>=lo[2]-.001 and c["hi"][2]<=hi[2]+.001]
        if sorted(len(c["faces"]) for c in related)!=[60,130,130]:raise ValueError("Unexpected source lamp internals")
        for c in [cover]+related:remove.update(c["faces"])
        lamps.append(bake_headlamp(detail,cover,related,islands[0],surface,kind))
    gaskets=glass_gaskets(detail,window,kind)
    rear_remove,rear_report=rear_optics(detail,surface,islands,kind)
    remove.update(rear_remove)
    panel_reports={}
    hood={"hatchback":(.615,-1.81,-.79),"suv":(.655,-1.97,-.92),"pickup":(.70,-2.29,-1.08)}[kind]
    hw,hf,hr=hood
    hood_path=[(-hw+.05,hf),(hw-.05,hf),(hw,hf+.06),(hw,hr-.04),(hw-.04,hr),(-hw+.04,hr),(-hw,hr-.04),(-hw,hf+.06)]
    panel_reports["hood"]=panel_ribbon(detail,surface,2,hood_path,1,width=.005,closed=True,bevel=.0025)
    surface=BodySurface(vertices,faces,[islands[0],{"faces":list(range(cabin.frame_first_face,cabin.frame_first_face+len(cabin.body.f)))}])
    paths={
      "hatchback":[[(-.49,.94),(-.59,.86),(-.61,.43),(-.50,.34),(.30,.34),(.30,.94)],
                   [(.30,.94),(1.12,.94),(1.10,.86),(.96,.77),(.86,.61),(.82,.38),(.74,.34),(.30,.34)]],
      "suv":[[(-.65,1.10),(-.75,.98),(-.76,.53),(-.60,.46),(.22,.46),(.22,1.10)],
             [(.22,1.10),(1.16,1.10),(1.14,.96),(1.04,.86),(.94,.73),(.82,.51),(.74,.46),(.22,.46)]],
      "pickup":[[(-.87,1.14),(-.98,1.00),(-.98,.52),(-.81,.46),(.20,.46),(.20,1.14)]]}[kind]
    for side in (-1,1):
        for no,path in enumerate(paths):
            panel_reports["door_%s_%s"%(side,no)]=panel_ribbon(detail,surface,0,path,side,closed=True)
    rear={"hatchback":[(-.65,1.51),(.65,1.51),(.72,1.005),(.71,.94),(.64,.69),(.58,.59),(-.58,.59),(-.64,.69),(-.71,.94),(-.72,1.005)],
          "suv":[(-.705,1.78),(.705,1.78),(.77,1.19),(.78,1.10),(.75,.71),(.69,.62),(-.69,.62),(-.75,.71),(-.78,1.10),(-.77,1.19)],
          "pickup":[(-.78,1.10),(-.78,.65),(.78,.65),(.78,1.10)]}[kind]
    panel_reports["tailgate"]=panel_ribbon(detail,surface,1,rear,1,closed=kind!="pickup")
    fy,fz,fw,fh={"hatchback":(1.48,.82,.145,.11),"suv":(1.66,.98,.16,.13),"pickup":(1.03,.94,.17,.14)}[kind]
    flap=[(fy-fw*.5,fz-fh*.5),(fy+fw*.5,fz-fh*.5),(fy+fw*.5,fz+fh*.5),(fy-fw*.5,fz+fh*.5)]
    panel_reports["fuel_flap"]=panel_ribbon(detail,surface,0,flap,1,closed=True,step=.08)

    if any(p["missing_surface_segments"] for p in panel_reports.values()):
        raise ValueError("Panel seam crosses a source opening")

    if kind=="hatchback":
        mouldings=[part for part in islands if len(part["faces"])==140
                   and part["hi"][1]-part["lo"][1]>1.45 and .49<part["lo"][2]<.53
                   and part["hi"][2]<.59]
        if len(mouldings)!=2:
            raise ValueError("Expected the two original door mouldings")
        for part in mouldings:
            remove.update(part["faces"])
        for side in (-1,1):
            panel_reports["rocker_reveal_%s" % side]=panel_ribbon(
                detail,surface,0,[(-.67,.451),(.41,.451),(.80,.468)],side,width=.010,step=.20)

    if kind=="pickup":
        # Each dark reveal stops against its own side of the real 28 mm gap.
        for side in (-1,1):
            for edge in (.545,.585):
                panel_reports["cab_bed_trim_%s_%s" % (side,edge)]=panel_ribbon(
                    detail,surface,0,[(edge,.472),(edge,.755),(edge,1.035)],
                    side,width=.010,step=.14)

    # Mirror lower cases and narrow B-pillars are mechanical dark trim. Their
    # existing positions and exterior top-cap paint UVs remain untouched.
    recolor={};mirror_faces=0;pillar_faces=0
    wheelhouse_liners(detail,kind)
    for c in islands:
        n=len(c["faces"]);lo,hi=c["lo"],c["hi"];size=sub(hi,lo);center=mul(add(lo,hi),.5)
        if n==140 and size[0]<.22 and size[1]<.16 and size[2]<.18 and abs(center[0])>.8:
            for fi in c["faces"]:
                a,b,d=[vertices[i] for i in faces[fi]];normal=unit(cross(sub(b,a),sub(d,a)))
                if normal[1]>.5 and normal[2]<.5:recolor[fi]="lens";mirror_faces+=1
                elif normal[2]<.15:recolor[fi]="dark";mirror_faces+=1
    if kind in ("suv","pickup"):
        min_outer_x = .75 if kind=="suv" else .79
        for island in islands:
            lo,hi=island["lo"],island["hi"]
            if len(island["faces"])!=176 or hi[2]<.87 or hi[1]-lo[1]<.95:
                continue
            axle=(lo[1]+hi[1])*.5
            for fi in island["faces"]:
                pts=[vertices[index] for index in faces[fi]]
                if all(abs(x)>min_outer_x and math.hypot(y-axle,z-.37)<.48 for x,y,z in pts):
                    recolor[fi]="dark"
    low,high,sill,top={"hatchback":(.27,.33,1.00,1.46),"suv":(.185,.255,1.20,1.72),"pickup":(.155,.205,1.18,1.56)}[kind]
    for fi in range(len(faces)):
        pts=[vertices[i] for i in faces[fi]]
        if all(abs(p[0])>.55 and low-.025<=p[1]<=high+.025 and sill<=p[2]<=top for p in pts):
            recolor[fi]="dark";pillar_faces+=1
    old_normals=tuples(g.one("LayerElementNormal").one("Normals").value(),3)
    old_indices=list(g.one("LayerElementNormal").one("NormalsIndex").value())
    layout=fascia_layout(kind)
    apertures=[inset_outline(layout['grille'],.007)]+[inset_outline(mirror_outline(layout['lamp'],s),.005) for s in (-1,1)]
    pieces,aperture_report=carve_front_apertures(vertices,faces,uv,uvi,materials,old_normals,old_indices,
        set(islands[0]['faces']),apertures,islands[0]['lo'][1]+.72)
    zero=len(old_normals)
    old_normals.append((0.,0.,0.));new_faces=[];new_uvi=[];new_m=[];new_ni=[]
    new_uv=list(uv)+detail.uv;uv_offset=len(uv)
    new_v=list(vertices)
    for fi,poly in pieces:
        if fi in remove:continue
        if poly is None:
            new_faces.append(faces[fi]);new_m.append(materials[fi]);new_ni.extend(old_indices[fi*3:fi*3+3])
            new_uvi.extend([uv_offset+k for k in detail.swatches[recolor[fi]]] if fi in recolor else uvi[fi*3:fi*3+3])
            continue
        for k in range(1,len(poly)-1):
            tri=(poly[0],poly[k],poly[k+1])
            if length(cross(sub(tri[1][0],tri[0][0]),sub(tri[2][0],tri[0][0])))<1e-12:continue
            ids=[]
            for position,coord,normal in tri:
                ids.append(len(new_v));new_v.append(position)
                new_uvi.append(len(new_uv));new_uv.append(coord)
                new_ni.append(len(old_normals));old_normals.append(unit(normal))
            new_faces.append(tuple(ids));new_m.append(materials[fi])
    base=len(new_v);new_v.extend(detail.v)
    new_faces.extend(tuple(i+base for i in f) for f in detail.f)
    new_m.extend([0]*len(detail.f));new_uvi.extend(i+uv_offset for i in detail.uvi);new_ni.extend([zero]*(3*len(detail.f)))
    # Remove now-unused old lamp points while keeping all other positions exact.
    used=sorted({i for f in new_faces for i in f});mapping={i:j for j,i in enumerate(used)}
    new_v=[new_v[i] for i in used];new_faces=[tuple(mapping[i] for i in f) for f in new_faces]
    g.one("LayerElementNormal").one("Normals").set([x for n in old_normals for x in n])
    g.one("LayerElementNormal").one("NormalsIndex").set(new_ni)
    set_geometry(g,new_v,new_faces,new_uv,new_uvi,new_m,new_v,crease=math.radians(42))
    return {"replaced_grille_and_lamp_triangles":len(remove),"added_detail_triangles":len(detail.f),
            "body_triangles_after_details":len(new_faces),"pressed_bumpers":bumper_report,"lamps":lamps,"window_gaskets":gaskets,
            "front_apertures":aperture_report,"rear_optics":rear_report,
            "panel_cutlines":panel_reports,"mirror_trim_triangles":mirror_faces,
            "black_b_pillar_triangles":pillar_faces,"new_material_slots":0,
            "unmodified_exterior_uv_corners_preserved":True,
            "intentional_uv_retargets":["original_seats_and_hub","mirror_lower_case_and_lens","b_pillar_trim","replacement_optical_housings","recessed_front_fascia","rear_ruby_optics"]}

# Model-specific optics and recessed body openings, authored offline only.
RUBY_SWATCHES={
 'hatchback':(.874267578125,.721435546875),
 'suv':(.458740234375,.968505859375),
 'pickup':(.028076171875,.581787109375),
}
for _kind,_uv in RUBY_SWATCHES.items():DETAIL_SWATCHES[_kind]['ruby']=_uv

# White daytime guides are diffuse optical elements, separate from the
# transparent-projector response selected by the atlas blue lamp mask.
# These exact existing atlas islands have R <= 3 and G/B == 0 at the sample,
# flat normals, and a 10-pixel or wider semantic guard in the 2048px source.
DRL_SWATCHES={
    'hatchback':(.939208984375,.301025390625),
    'suv':(.194580078125,.985595703125),
    'pickup':(.218994140625,.343017578125),
}
for _kind,_uv in DRL_SWATCHES.items():DETAIL_SWATCHES[_kind]['drl']=_uv


def inset_outline(poly,amount):
    poly=list(poly)
    area=ordered_sum(poly[i][0]*poly[(i+1)%len(poly)][1]-poly[(i+1)%len(poly)][0]*poly[i][1] for i in range(len(poly)))
    if area<0:poly.reverse()
    result=[]
    for i,p in enumerate(poly):
        a=poly[i-1];b=poly[(i+1)%len(poly)]
        u=unit2(sub(p,a));w=unit2(sub(b,p))
        aa=add(p,mul((-u[1],u[0]),amount));bb=add(p,mul((-w[1],w[0]),amount))
        det=u[0]*w[1]-u[1]*w[0]
        if abs(det)<1e-10:result.append(aa);continue
        d=sub(bb,aa);t=(d[0]*w[1]-d[1]*w[0])/det
        result.append(add(aa,mul(u,t)))
    return result

def unit2(p):
    n=math.hypot(*p)
    if n<1e-12:raise ValueError('Zero outline edge')
    return (p[0]/n,p[1]/n)

def raise_muscular_nose(g,kind):
    if kind=='hatchback':return {'applied':False}
    old,faces,uv,uvi,materials=geometry(g)
    start,end,low,high,lift={'suv':(-2.01,-.94,.60,.83,.105),
                             'pickup':(-2.32,-1.08,.65,.89,.090)}[kind]
    new=[]
    for x,y,z in old:
        forward=1-smooth((y-start)/(end-start))
        upper=smooth((z-low)/(high-low))
        new.append((x,y,z+lift*forward*upper))
    set_geometry(g,new,faces,uv,uvi,materials,old,crease=math.radians(42),preserve_uv=True)
    return {'applied':True,'maximum_raise_metres':lift,'cab_join_y':end,
            'actual_maximum_displacement':max(length(sub(a,b)) for a,b in zip(old,new))}

def fascia_layout(kind):
    # Coordinates are on the original, shaped hull before final width scaling.
    if kind=='hatchback':
        lamp=[(.318,.535),(.594,.535),(.677,.602),(.656,.652),(.373,.645),(.318,.610)]
        grille=[(-.294,.536),(.294,.536),(.294,.610),(.274,.632),(-.274,.632),(-.294,.610)]
        projector=(.419,.587,.030)
        drl=[(.343,.624),(.638,.632),(.656,.602),(.598,.552)]
    elif kind=='suv':
        lamp=[(.466,.706),(.725,.706),(.748,.734),(.725,.934),(.489,.946),(.466,.919)]
        grille=[(-.438,.661),(.438,.661),(.438,.926),(.414,.982),(-.414,.982),(-.438,.926)]
        projector=(.584,.830,.047)
        drl=[(.492,.918),(.700,.910),(.716,.742),(.492,.732)]
    else:
        lamp=[(.516,.724),(.791,.724),(.818,.756),(.794,1.016),(.545,1.029),(.516,.998)]
        grille=[(-.484,.660),(.484,.660),(.484,.995),(.453,1.034),(-.453,1.034),(-.484,.995)]
        projector=(.643,.878,.045)
        drl=[(.548,1.002),(.772,.991),(.791,.764),(.550,.751)]
    return {'lamp':lamp,'grille':grille,'projector':projector,'drl':drl}

def mirror_outline(poly,side):
    result=[(side*x,z) for x,z in poly]
    if side<0:result.reverse()
    return result

def on_body(surface,p,side,lift=0.):
    point=surface.point(1,p[0],p[1],side,offset=lift)
    if point is None:raise ValueError('Optical outline leaves hull: '+repr((p,side)))
    return point

def projected_fill(mesh,surface,poly,side,lift,swatch,tolerance=.002):
    center=tuple(ordered_sum(p[k] for p in poly)/len(poly) for k in range(2))
    made=0
    def triangle(points,depth=0):
        nonlocal made
        positions=[on_body(surface,p,side,lift) for p in points]
        middles=[mul(add(points[i],points[(i+1)%3]),.5) for i in range(3)]
        true=[on_body(surface,p,side,lift) for p in middles]
        err=max(abs(true[i][1]-(positions[i][1]+positions[(i+1)%3][1])*.5) for i in range(3))
        if err>tolerance and depth<5:
            a,b,c=points;ab,bc,ca=middles
            for tri in ((a,ab,ca),(ab,b,bc),(ca,bc,c),(ab,bc,ca)):triangle(tri,depth+1)
        else:
            mesh.polygon(positions,swatch,(0,side,0));made+=1
    for a,b in zip(poly,poly[1:]+poly[:1]):triangle((center,a,b))
    return made

def surface_recess(mesh,surface,outline,side=-1,depth=.026,border=.005,cut=True):
    """A fitted opening lip, joined returns and one planar internal backing.

    Independent adaptive triangle splits previously left millimetre gaps in
    the curved internal fan. The backing now shares every perimeter sample
    with its returns and stays behind the whole aperture, with no front cover.
    """
    inner=inset_outline(outline,border)
    top=.0018
    contour=[]
    for i,a in enumerate(outline):
        j=(i+1)%len(outline);b=outline[j];aa,bb=inner[i],inner[j]
        steps=max(1,math.ceil(max(length(sub(a,b)),length(sub(aa,bb)))/.075))
        for k in range(steps):
            t0,t1=k/steps,(k+1)/steps
            p,q=add(a,mul(sub(b,a),t0)),add(a,mul(sub(b,a),t1))
            r,s=add(aa,mul(sub(bb,aa),t0)),add(aa,mul(sub(bb,aa),t1))
            contour.append((p,q,r,s))
    center=tuple(ordered_sum(p[k] for p in inner)/len(inner) for k in range(2))
    sample=[on_body(surface,p,side,0) for p in inner+[center]]
    sample.extend(on_body(surface,r,side,0) for _,_,r,_ in contour)
    back_y=side*(min(side*p[1] for p in sample)-depth)
    back_center=(center[0],back_y,center[1])
    for p,q,r,s in contour:
        fp,fq,fr,fs=[on_body(surface,p,side,top) for p in (p,q,r,s)]
        br,bs=(r[0],back_y,r[1]),(s[0],back_y,s[1])
        mesh.quad(fp,fq,fs,fr,'dark',(0,side,0))
        edge_center=mul(add(fr,fs),.5)
        mesh.quad(fr,fs,bs,br,'dark',sub(back_center,edge_center))
        mesh.polygon((back_center,br,bs),'dark',(0,side,0))
    return inner

def surface_strip(mesh,surface,path,side,width,swatch,lift=.004):
    for a,b in zip(path,path[1:]):
        d=sub(b,a);span=length(d);n=(-d[1]/span*width*.5,d[0]/span*width*.5)
        count=max(1,math.ceil(span/.070))
        for i in range(count):
            p=add(a,mul(d,i/count));q=add(a,mul(d,(i+1)/count))
            points=[on_body(surface,r,side,lift) for r in (add(p,n),add(q,n),sub(q,n),sub(p,n))]
            mesh.polygon(points,swatch,(0,side,0))

def single_projector(mesh,surface,cx,cz,radius):
    h=.003;left=on_body(surface,(cx-h,cz),-1);right=on_body(surface,(cx+h,cz),-1)
    low=on_body(surface,(cx,cz-h),-1);high=on_body(surface,(cx,cz+h),-1)
    normal=unit(((right[1]-left[1])/(2*h),-1.,(high[1]-low[1])/(2*h)))
    u=unit((1.,(right[1]-left[1])/(2*h),0.));w=unit(cross(normal,u))
    center=on_body(surface,(cx,cz),-1,.002)
    def ring(r,depth):return [add(add(center,mul(normal,depth)),add(mul(u,r*math.cos(2*math.pi*i/12)),mul(w,r*math.sin(2*math.pi*i/12)))) for i in range(12)]
    outer=ring(radius,0.);bezel=ring(radius*.86,-.001);bowl=ring(radius*.59,-.012);lens=ring(radius*.58,-.001)
    apex=add(center,mul(normal,.004))
    for i in range(12):
        j=(i+1)%12
        mesh.quad(outer[i],outer[j],bezel[j],bezel[i],'dark',normal)
        mesh.quad(bezel[i],bezel[j],bowl[j],bowl[i],'metal',normal)
        mesh.polygon((lens[i],lens[j],apex),'lens',normal)

def bake_headlamp(mesh,cover,related,hull,surface,kind):
    side=1 if cover['lo'][0]>0 else -1;d=fascia_layout(kind)
    outline=mirror_outline(d['lamp'],side);inner=surface_recess(mesh,surface,outline)
    cx,cz,r=d['projector'];single_projector(mesh,surface,side*cx,cz,r)
    surface_strip(mesh,surface,[(side*x,z) for x,z in d['drl']],-1,.012,'drl',.005)
    # A tiny separate amber marker remains amber under the packed lamp mask.
    x=side*(d['projector'][0]+r+.034)
    surface_strip(mesh,surface,[(x,cz-.027),(x,cz+.027)],-1,.005,'amber',.003)
    return {'projectors':1,'drl_width_metres':.012,'drl_diffuse_uv':DRL_SWATCHES[kind],'projector_lens_uv_preserved':True,'housing_depth_metres':.026,
            'model_specific_outline':outline,'aperture':inner,'surface_fitted':True}

def grille_cassette(mesh,islands,hull,kind,surface):
    counts={'hatchback':(160,0),'suv':(170,2),'pickup':(200,3)}
    shell_count,blade_count=counts[kind]
    shell,=[c for c in islands if len(c['faces'])==shell_count and c['hi'][1]<-1.8 and c['lo'][0]<-.2<.2<c['hi'][0]]
    lo,hi=shell['lo'],shell['hi']
    strips=[c for c in islands if len(c['faces'])==110 and lo[2]<c['lo'][2]<hi[2] and c['hi'][1]<-1.8 and c['lo'][0]<-.2<.2<c['hi'][0]]
    if len(strips)!=blade_count:raise ValueError('Unexpected original grille assembly')
    outline=fascia_layout(kind)['grille'];surface_recess(mesh,surface,outline,depth=.032,border=.007)
    x0,x1=min(x for x,z in outline)+.020,max(x for x,z in outline)-.020
    z0,z1=min(z for x,z in outline)+.020,max(z for x,z in outline)-.020
    if kind=='suv':
        # Five upright graphite channels distinguish the upright SUV face.
        for k in range(5):
            x=x0+(x1-x0)*(k+1)/6
            surface_strip(mesh,surface,[(x,z0),(x,z1)],-1,.022,'dark',-.012)
            surface_strip(mesh,surface,[(x-.008,z0),(x-.008,z1)],-1,.003,'metal',-.010)
    else:
        count=1 if kind=='hatchback' else 2
        for k in range(count):
            z=z0+(z1-z0)*(k+1)/(count+1)
            surface_strip(mesh,surface,[(x0,z),(x1,z)],-1,.014 if kind=='hatchback' else .027,'dark',-.011)
            surface_strip(mesh,surface,[(x0,z+.006),(x1,z+.006)],-1,.0025,'metal',-.009)
    return {f for c in [shell]+strips for f in c['faces']}

def rear_optics(mesh,surface,islands,kind):
    if kind=='hatchback':
        targets=[c for c in islands if len(c['faces'])==300 and c['lo'][1]>1.8 and c['lo'][0]<-.5<.5<c['hi'][0] and .65<c['lo'][2]<.75]
        if len(targets)!=1:raise ValueError('Hatch rear lamp selector changed')
        half=[(.285,.694),(.600,.694),(.663,.728),(.653,.796),(.336,.788),(.285,.765)]
        outlines=[mirror_outline(half,s) for s in (-1,1)]
    else:
        count=100 if kind=='suv' else 130
        targets=[c for c in islands if len(c['faces'])==count and c['lo'][1]>1.8 and abs((c['lo'][0]+c['hi'][0])*.5)>.55 and .64<c['lo'][2]<.75 and c['hi'][2]>.90]
        if len(targets)!=2:raise ValueError('Rear lamp selector changed')
        outlines=[]
        for c in targets:
            a,b=c['lo'],c['hi'];x0,x1=a[0],b[0];z0,z1=a[2],b[2];cut=.012
            outlines.append([(x0+cut,z0),(x1-cut,z0),(x1,z0+cut),(x1,z1-cut),(x1-cut,z1),(x0+cut,z1),(x0,z1-cut),(x0,z0+cut)])
    report=[]
    for outline in outlines:
        inside=inset_outline(outline,.0045)
        # Rear optical parts fit directly over their existing mechanical skin.
        for i,a in enumerate(outline):
            j=(i+1)%len(outline)
            outer=[on_body(surface,p,1,.003) for p in (a,outline[j])]
            inner=[on_body(surface,p,1,.010) for p in (inside[i],inside[j])]
            mesh.quad(outer[0],outer[1],inner[1],inner[0],'dark',(0,1,0))
        projected_fill(mesh,surface,inside,1,.010,'ruby',.003)
        x0,x1=min(x for x,z in inside),max(x for x,z in inside);z0,z1=min(z for x,z in inside),max(z for x,z in inside)
        if kind=='hatchback':
            z=z0+(z1-z0)*.43;inboard=x0+.012 if x0>0 else x1-.012
            outboard=inboard+(.065 if x0>0 else -.065)
            surface_strip(mesh,surface,[(inboard,z),(outboard,z)],1,.012,'lens',.0118)
        else:
            z=z0+(z1-z0)*.34
            surface_strip(mesh,surface,[(x0+.012,z),(x1-.012,z)],1,.018,'lens',.0118)
            # Fine internal relief catches light without another lens material.
            for t in (.57,.78):
                z=z0+(z1-z0)*t
                surface_strip(mesh,surface,[(x0+.009,z),(x1-.009,z)],1,.003,'ruby',.013)
        report.append({'outline':outline,'lens_lift_metres':.010,'border_metres':.0045,'ruby_uv':RUBY_SWATCHES[kind]})
    return {f for c in targets for f in c['faces']},report

def carve_front_apertures(vertices,faces,uv,uvi,materials,normals,normal_indices,hull_faces,apertures,front_limit):
    # Convex projected subtraction; every retained cut vertex receives the
    # original triangle's interpolated UV and normal. Source IDs stay external.
    output=[];cut=0;removed=0
    def mix(a,b,t):return tuple(add(mul(x,1-t),mul(y,t)) for x,y in zip(a,b))
    def split(poly,a,b):
        def dist(v):
            x,z=v[0][0],v[0][2]
            return (b[0]-a[0])*(z-a[1])-(b[1]-a[1])*(x-a[0])
        inside=[];outside=[]
        for p,q in zip(poly,poly[1:]+poly[:1]):
            dp,dq=dist(p),dist(q)
            (inside if dp>=-1e-12 else outside).append(p)
            if (dp<0)!=(dq<0):
                hit=mix(p,q,dp/(dp-dq));inside.append(hit);outside.append(hit)
        return inside,outside
    for fi,face in enumerate(faces):
        points=[vertices[i] for i in face]
        normal=unit(cross(sub(points[1],points[0]),sub(points[2],points[0])))
        if fi not in hull_faces or max(p[1] for p in points)>front_limit or normal[1]>-.08:
            output.append((fi,None));continue
        original=[(vertices[i],uv[uvi[3*fi+j]],normals[normal_indices[3*fi+j]]) for j,i in enumerate(face)]
        pieces=[original];changed=False
        for aperture in apertures:
            xmin,xmax=min(p[0] for p in aperture),max(p[0] for p in aperture);zmin,zmax=min(p[1] for p in aperture),max(p[1] for p in aperture)
            next_pieces=[]
            for poly in pieces:
                if max(p[0][0] for p in poly)<xmin or min(p[0][0] for p in poly)>xmax or max(p[0][2] for p in poly)<zmin or min(p[0][2] for p in poly)>zmax:
                    next_pieces.append(poly);continue
                remaining=poly;outside_parts=[]
                for a,b in zip(aperture,aperture[1:]+aperture[:1]):
                    if len(remaining)<3:break
                    remaining,outside=split(remaining,a,b)
                    if len(outside)>=3:outside_parts.append(outside)
                if len(remaining)>=3:
                    changed=True;next_pieces.extend(outside_parts)
                else:next_pieces.append(poly)
            pieces=next_pieces
        if not changed:output.append((fi,None));continue
        cut+=1
        if not pieces:removed+=1
        for poly in pieces:output.append((fi,poly))
    return output,{'source_hull_faces_cut':cut,'source_hull_faces_removed':removed,'apertures':apertures}


# V6: explicit thin sheet-metal frames in the original body/glazing nodes.
PAINT_SWATCHES={
 'hatchback':(.112548828125,.205322265625),
 'suv':(.395751953125,.707275390625),
 'pickup':(.117431640625,.185791015625),
}
CABIN_DESIGNS={
 'hatchback':dict(base_z=.773,belt_z=.985,belt_half=.74,roof_half=.67,roof_edge=1.525,roof_top=1.555,
  front_base=-.88,front_roof=.010,rear_base=1.82,rear_roof=1.37,side_top=1.475,
  a_offset=.135,rear_offset=.120,front_glass_bottom=.955,rear_glass_bottom=1.005,
  front_margin=.045,rear_margin=.045,posts=((.300,.060),(1.120,.055))),
 'suv':dict(base_z=.9437,belt_z=1.165,belt_half=.79,roof_half=.72,roof_edge=1.79,roof_top=1.83,
  front_base=-.98,front_roof=-.52,rear_base=1.94,rear_roof=1.89,side_top=1.74,
  a_offset=.125,rear_offset=.100,front_glass_bottom=1.125,rear_glass_bottom=1.190,
  front_margin=.045,rear_margin=.045,posts=((.220,.065),(1.160,.060))),
 'pickup':dict(base_z=1.0365,belt_z=1.205,belt_half=.83,roof_half=.765,roof_edge=1.875,roof_top=1.905,
  front_base=-1.10,front_roof=-.550,rear_base=.54,rear_roof=.50,side_top=1.825,
  a_offset=.125,rear_offset=.080,front_glass_bottom=1.170,rear_glass_bottom=1.250,
  front_margin=.045,rear_margin=.055,posts=((.180,.050),)),
}

def chamfer_polygon(points,radius=.018):
    result=[]
    for i,p in enumerate(points):
        before,after=points[(i-1)%len(points)],points[(i+1)%len(points)]
        a,b=sub(before,p),sub(after,p);la,lb=length(a),length(b)
        distance=min(radius,la*.20,lb*.20)
        result.extend((add(p,mul(a,distance/la)),add(p,mul(b,distance/lb))))
    return result

def polygon_intervals(polygon,x):
    crossing=[]
    for a,b in zip(polygon,polygon[1:]+polygon[:1]):
        if min(a[0],b[0])<x<max(a[0],b[0]):
            slope=(b[1]-a[1])/(b[0]-a[0]);intercept=a[1]-slope*a[0]
            crossing.append((slope*x+intercept,slope,intercept))
    crossing.sort()
    if len(crossing)!=2:raise ValueError('Expected convex frame/glazing section')
    return crossing

def panel_cells(outer,holes):
    # Constrained vertical decomposition. Breaks include every polygon corner,
    # so no triangle crosses an opening; all operations use deterministic order.
    breaks=sorted(set(p[0] for poly in [outer]+holes for p in poly));result=[]
    for left,right in zip(breaks,breaks[1:]):
        if right-left<1e-9:continue
        middle=(left+right)*.5
        if not min(p[0] for p in outer)<middle<max(p[0] for p in outer):continue
        low,high=polygon_intervals(outer,middle);voids=[]
        for hole in holes:
            if min(p[0] for p in hole)<middle<max(p[0] for p in hole):
                a,b=polygon_intervals(hole,middle)
                if a[0]<low[0]-1e-6 or b[0]>high[0]+1e-6:raise ValueError('Window outside frame')
                voids.append((a,b))
        voids.sort(key=lambda pair:pair[0][0]);start=low
        for bottom,top in voids+[(high,high)]:
            if bottom[0]<start[0]-1e-7:raise ValueError('Window openings overlap')
            if bottom[0]-start[0]>1e-8:
                z=lambda edge,x:edge[1]*x+edge[2]
                points=[(left,z(start,left)),(right,z(start,right)),(right,z(bottom,right)),(left,z(bottom,left))]
                clean=[]
                for p in points:
                    if not clean or length(sub(p,clean[-1]))>1e-8:clean.append(p)
                if len(clean)>2 and length(sub(clean[0],clean[-1]))<1e-8:clean.pop()
                if len(clean)>=3:result.append(clean)
            start=top
    return result

def make_sheet_panel(mesh,outer,holes,map_point,outward,thickness=.018):
    inward=mul(outward,-thickness)
    for points in panel_cells(outer,holes):
        face=[map_point(*p) for p in points]
        mesh.polygon(face,'paint',outward)
        mesh.polygon([add(p,inward) for p in face],'dark',mul(outward,-1))
    for poly in [outer]+holes:
        # Closing all outer and aperture edges makes an actual sheet frame.
        center=tuple(ordered_sum(p[k] for p in poly)/len(poly) for k in range(2))
        hole=poly is not outer
        for a,b in zip(poly,poly[1:]+poly[:1]):
            pa,pb=map_point(*a),map_point(*b);mid=mul(add(pa,pb),.5)
            radial=sub(mid,map_point(*center));normal=mul(radial,-1 if hole else 1)
            mesh.quad(pa,pb,add(pb,inward),add(pa,inward),'dark' if hole else 'paint',normal)

def triangulate_glass(mesh,polygon,map_point,outward,depth=.0014):
    points=[sub(map_point(*p),mul(outward,depth)) for p in polygon]
    center=tuple(ordered_sum(p[k] for p in points)/len(points) for k in range(3))
    # One interior ring gives the original transparent material a smooth,
    # explicit convex surface without opaque covers or extra draw calls.
    inner=[add(mul(p,.55),mul(center,.45)) for p in points]
    center=add(center,mul(outward,.002))
    inner=[add(p,mul(outward,.0015)) for p in inner]
    ids=[mesh.point(p) for p in points];ii=[mesh.point(p) for p in inner];ci=mesh.point(center)
    axis=max(range(3),key=lambda k:abs(outward[k]));coords=[k for k in range(3) if k!=axis]
    low,high=bounds(points);all_ids=ids+ii+[ci]
    mapping={i:tuple((mesh.v[i][k]-low[k])/max(1e-8,high[k]-low[k]) for k in coords) for i in all_ids}
    for j in range(len(points)):
        k=(j+1)%len(points)
        mesh.face((ids[j],ids[k],ii[k]),0,outward,[mapping[i] for i in (ids[j],ids[k],ii[k])])
        mesh.face((ids[j],ii[k],ii[j]),0,outward,[mapping[i] for i in (ids[j],ii[k],ii[j])])
        mesh.face((ii[j],ii[k],ci),0,outward,[mapping[i] for i in (ii[j],ii[k],ci)])
    return points

class CabinRebuild:
    def __init__(self,kind):
        d=CABIN_DESIGNS[kind];self.kind=kind;self.design=d
        DETAIL_SWATCHES[kind]['paint']=PAINT_SWATCHES[kind]
        self.body=BodyDetailMesh(kind);self.glass=Wheel();self.panes=[]
        base,edge,top=d['base_z'],d['roof_edge'],d['roof_top']
        def front(z):return d['front_base']+(d['front_roof']-d['front_base'])*(z-base)/(edge-base)
        def rear(z):return d['rear_base']+(d['rear_roof']-d['rear_base'])*(z-base)/(edge-base)
        def half(z):return d['belt_half']+(d['roof_half']-d['belt_half'])*clamp((z-d['belt_z'])/(edge-d['belt_z']))
        outer=[(d['front_base'],base),(d['rear_base'],base),(d['rear_roof'],edge),(d['front_roof'],edge)]
        bottom,upper=d['belt_z'],d['side_top'];posts=d['posts']
        windows=[]
        left_top,left_bottom=front(upper)+d['a_offset'],front(bottom)+d['a_offset']
        for index,(center,width) in enumerate(posts):
            right=center-width*.5
            windows.append(chamfer_polygon([(left_bottom,bottom),(right,bottom),(right,upper),(left_top,upper)]))
            left_top=left_bottom=center+width*.5
        windows.append(chamfer_polygon([(left_bottom,bottom),(rear(bottom)-d['rear_offset'],bottom),
                                        (rear(upper)-d['rear_offset'],upper),(left_top,upper)]))
        for side in (-1,1):
            mapping=lambda y,z,side=side:(side*half(z),y,z)
            make_sheet_panel(self.body,outer,windows,mapping,(side,0.,0.))
            for index,poly in enumerate(windows):
                start=len(self.glass.f);points=triangulate_glass(self.glass,poly,mapping,(side,0.,0.))
                self.panes.append(dict(role='side',side=side,index=index,first_face=start,face_count=len(self.glass.f)-start,
                                      boundary=points,bounds=bounds(points)))
        for role,line,sign,glass_bottom,margin in (('front',front,-1,d['front_glass_bottom'],d['front_margin']),
                                                  ('rear',rear,1,d['rear_glass_bottom'],d['rear_margin'])):
            # The top header follows the same roof crown as the roof itself.
            xs=[-1.,-.96,-.80,-.55,0.,.55,.80,.96,1.]
            roof_edge_points=[(u*d['roof_half'],top-(top-edge)*abs(u)**6) for u in xs]
            outer_front=[(-d['belt_half'],base),(d['belt_half'],base),(d['belt_half'],d['belt_z'])]+list(reversed(roof_edge_points))+[(-d['belt_half'],d['belt_z'])]
            poly=chamfer_polygon([(-half(glass_bottom)+margin,glass_bottom),(half(glass_bottom)-margin,glass_bottom),
                                  (half(upper)-margin,upper),(-half(upper)+margin,upper)],.022)
            mapping=lambda x,z,line=line:(x,line(z),z)
            make_sheet_panel(self.body,outer_front,[poly],mapping,(0.,sign,0.))
            start=len(self.glass.f);points=triangulate_glass(self.glass,poly,mapping,(0.,sign,0.))
            self.panes.append(dict(role=role,side=0,index=0,first_face=start,face_count=len(self.glass.f)-start,
                                  boundary=points,bounds=bounds(points)))
        # A low crown across broad, flat roof panels with a tight edge roll.
        across=[-1.,-.96,-.80,-.55,0.,.55,.80,.96,1.];along=[0.,.025,.15,.50,.85,.975,1.]
        roof=[]
        for u in across:
            x=u*d['roof_half'];z=top-(top-edge)*abs(u)**6
            roof.append([(x,front(z)+(rear(z)-front(z))*t,z) for t in along])
        for i in range(len(across)-1):
            for j in range(len(along)-1):
                points=(roof[i][j],roof[i+1][j],roof[i+1][j+1],roof[i][j+1])
                self.body.polygon(points,'paint',(0.,0.,1.))
                self.body.polygon([sub(p,(0.,0.,.020)) for p in points],'dark',(0.,0.,-1.))
        boundary=roof[0]+[roof[i][-1] for i in range(1,len(roof))]+list(reversed(roof[-1][:-1]))+[roof[i][0] for i in range(len(roof)-2,0,-1)]
        roof_center=(0.,(d['front_roof']+d['rear_roof'])*.5,top-.01)
        for a,b in zip(boundary,boundary[1:]+boundary[:1]):
            self.body.quad(a,b,sub(b,(0.,0.,.020)),sub(a,(0.,0.,.020)),'paint',sub(mul(add(a,b),.5),roof_center))
        if kind=="hatchback":
            # A shallow trailing spoiler with a small chamfer on the tips.
            # It uses the same body atlas and sits above the hatch glass.
            z=top-.013
            leading=rear(z)-.028
            outline=[(-.610,leading,z),(.610,leading,z),(.625,leading+.080,z+.005),
                     (.587,leading+.125,z+.005),(-.587,leading+.125,z+.005),(-.625,leading+.080,z+.005)]
            bottom=[sub(point,(0,0,.021)) for point in outline]
            self.body.polygon(outline,"dark",(0,0,1))
            self.body.polygon(bottom,"dark",(0,0,-1))
            for i,a in enumerate(outline):
                j=(i+1)%len(outline)
                b=outline[j]
                self.body.quad(a,b,bottom[j],bottom[i],"dark",(b[1]-a[1],a[0]-b[0],0))
        self.report={'method':'explicit thin frame and glazing reconstruction in existing mesh nodes',
          'roof_outer_height_metres':top,'roof_edge_height_metres':edge,'roof_half_width_metres':d['roof_half'],
          'side_head_rail_height_metres':edge-upper,'sheet_return_depth_metres':.018,
          'roof_sheet_thickness_metres':.020,'glazing_panes':len(self.panes),
          'replacement_frame_triangles':len(self.body.f),'replacement_glass_triangles':len(self.glass.f),
          'paint_atlas_uv':PAINT_SWATCHES[kind],'new_material_slots':0,
          'actual_openings':True,'source_rounded_cabin_replaced':True,
          'panes':[{k:v for k,v in p.items() if k!='boundary'} for p in self.panes]}

    def apply_body(self,g):
        v,f,uv,uvi,mat=geometry(g);cabin=components(v,f)[1];remove=set(cabin['faces']);mesh=self.body
        oldn=tuples(g.one('LayerElementNormal').one('Normals').value(),3);oldni=list(g.one('LayerElementNormal').one('NormalsIndex').value());zero=len(oldn);oldn.append((0.,0.,0.))
        newf=[];newuv=list(uv)+mesh.uv;newuvi=[];newmat=[];newni=[]
        for i,tri in enumerate(f):
            if i in remove:continue
            newf.append(tri);newuvi.extend(uvi[3*i:3*i+3]);newmat.append(mat[i]);newni.extend(oldni[3*i:3*i+3])
        self.frame_first_face=len(newf)
        offset=len(v);newv=list(v)+mesh.v;uvoffset=len(uv)
        newf.extend(tuple(i+offset for i in tri) for tri in mesh.f);newuvi.extend(i+uvoffset for i in mesh.uvi)
        newmat.extend([0]*len(mesh.f));newni.extend([zero]*(3*len(mesh.f)))
        used=sorted({i for tri in newf for i in tri});mapping={i:j for j,i in enumerate(used)}
        newv=[newv[i] for i in used];newf=[tuple(mapping[i] for i in tri) for tri in newf]
        g.one('LayerElementNormal').one('Normals').set([x for p in oldn for x in p]);g.one('LayerElementNormal').one('NormalsIndex').set(newni)
        set_geometry(g,newv,newf,newuv,newuvi,newmat,newv,crease=math.radians(42))
        return {'removed_original_frame_triangles':len(remove),**self.report}

    def apply_window(self,g):
        mesh=self.glass;before=len(geometry(g)[1])
        set_geometry(g,mesh.v,mesh.f,mesh.uv,mesh.uvi,mesh.mat,None,crease=math.radians(60))
        return {'triangles_before':before,'triangles_after':len(mesh.f),'reconstructed_glazing':True}

def split_pickup_cab_bed(g,kind):
    if kind!='pickup':return {'applied':False}
    v,f,uv,uvi,mat=geometry(g);old_n=tuples(g.one('LayerElementNormal').one('Normals').value(),3)
    old_ni=list(g.one('LayerElementNormal').one('NormalsIndex').value())
    near,far=.551,.579;depth=.032;detail=BodyDetailMesh(kind)
    newv=list(v);newf=[];newuv=list(uv);newuvi=[];newmat=[];normals=list(old_n);ni=[]
    cut_faces=0;removed_faces=0;cut_edges=0
    def mix(a,b,t):return tuple(add(mul(x,1-t),mul(y,t)) for x,y in zip(a,b))
    def clip(poly,plane,sign):
        out=[]
        for a,b in zip(poly,poly[1:]+poly[:1]):
            da=(a[0][1]-plane)*sign;db=(b[0][1]-plane)*sign
            if da>=-1e-12:out.append(a)
            if (da>1e-12 and db<-1e-12) or (da<-1e-12 and db>1e-12):out.append(mix(a,b,da/(da-db)))
        return out
    def append(poly,material):
        if len(poly)<3:return
        for k in range(1,len(poly)-1):
            points=[poly[0],poly[k],poly[k+1]]
            if length(cross(sub(points[1][0],points[0][0]),sub(points[2][0],points[0][0])))<1e-12:continue
            ids=[]
            for pos,coord,normal in points:
                ids.append(len(newv));newv.append(pos);newuvi.append(len(newuv));newuv.append(coord)
                ni.append(len(normals));normals.append(unit(normal))
            newf.append(tuple(ids));newmat.append(material)
    def inside(p):return (p[0]*(1-depth/.92),p[1],.75+(p[2]-.75)*(1-depth/.40))
    for no,tri in enumerate(f):
        ys=[v[i][1] for i in tri]
        if max(ys)<=near+1e-12 or min(ys)>=far-1e-12:
            newf.append(tri);newuvi.extend(uvi[3*no:3*no+3]);newmat.append(mat[no]);ni.extend(old_ni[3*no:3*no+3]);continue
        cut_faces+=1
        poly=[(v[i],uv[uvi[3*no+j]],old_n[old_ni[3*no+j]]) for j,i in enumerate(tri)]
        left,right=clip(poly,near,-1),clip(poly,far,1)
        if not left and not right:removed_faces+=1
        append(left,mat[no]);append(right,mat[no])
        for plane,sign in ((near,1),(far,-1)):
            points=[]
            for a,b in zip(poly,poly[1:]+poly[:1]):
                dy=b[0][1]-a[0][1]
                if abs(dy)<1e-12:continue
                t=(plane-a[0][1])/dy
                if -1e-10<=t<=1+1e-10:
                    p=add(a[0],mul(sub(b[0],a[0]),clamp(t)))
                    if all(length(sub(p,q))>1e-8 for q in points):points.append(p)
            if len(points)==2 and length(sub(points[1],points[0]))>1e-7:
                a,b=points;detail.quad(a,b,inside(b),inside(a),'dark',(0.,sign,0.));cut_edges+=1
    offset=len(newv);uvoffset=len(newuv);zero=len(normals);normals.append((0.,0.,0.))
    newv.extend(detail.v);newuv.extend(detail.uv);newf.extend(tuple(i+offset for i in tri) for tri in detail.f)
    newuvi.extend(i+uvoffset for i in detail.uvi);newmat.extend([0]*len(detail.f));ni.extend([zero]*(3*len(detail.f)))
    used=sorted({i for tri in newf for i in tri});mapping={i:j for j,i in enumerate(used)}
    newv=[newv[i] for i in used];newf=[tuple(mapping[i] for i in tri) for tri in newf]
    g.one('LayerElementNormal').one('Normals').set([x for p in normals for x in p]);g.one('LayerElementNormal').one('NormalsIndex').set(ni)
    set_geometry(g,newv,newf,newuv,newuvi,newmat,newv,crease=math.radians(42))
    if any(min(newv[i][1] for i in tri)<near-1e-8 and max(newv[i][1] for i in tri)>far+1e-8 for tri in newf):
        raise ValueError('Body triangle still bridges actual cab/bed air gap')
    if any(near+1e-7<p[1]<far-1e-7 for p in newv):raise ValueError('Retained body vertex inside cab/bed air gap')
    return {'applied':True,'cab_plane_metres':near,'bed_plane_metres':far,'physical_air_gap_metres':far-near,
            'dark_return_depth_metres':depth,'source_faces_cut':cut_faces,'source_faces_removed':removed_faces,
            'dark_cut_edge_returns':cut_edges,'dark_return_triangles':len(detail.f),
            'triangles_before':len(f),'triangles_after':len(newf),'no_exterior_triangle_bridges_air_gap':True}


def triangulate_concave_2d(poly):
    """Deterministic ear clipping for the wheel-clearance end profile."""
    order=list(range(len(poly)))
    area=ordered_sum(poly[i][0]*poly[(i+1)%len(poly)][1]-poly[(i+1)%len(poly)][0]*poly[i][1] for i in order)
    if area<0:order.reverse()
    def orient(a,b,c):return (b[0]-a[0])*(c[1]-a[1])-(b[1]-a[1])*(c[0]-a[0])
    result=[]
    while len(order)>3:
        for j,b in enumerate(order):
            a,c=order[j-1],order[(j+1)%len(order)]
            if orient(poly[a],poly[b],poly[c])<=1e-12:continue
            if any(k not in (a,b,c) and min(orient(poly[a],poly[b],poly[k]),orient(poly[b],poly[c],poly[k]),orient(poly[c],poly[a],poly[k]))>=-1e-12 for k in order):continue
            result.append((a,b,c));del order[j];break
        else:raise ValueError('Wheel housing end profile could not be triangulated')
    result.append(tuple(order));return result

def cargo_wheel_housing(mesh,side):
    """A closed stamped cover with a real open-bottom/outboard wheel cavity.

    The cargo-facing end is sealed. A radial cavity starts 12 mm behind it,
    leaving the approved tyre envelope clear instead of placing a solid box
    or bottom plate through the upper tyre.
    """
    x0,x1,wall=.500,.880,.012
    cy,hub,radius=1.620,.370,.455
    low,high,half,bevel=.700,.940,.500,.045
    theta=math.acos((low-hub)/radius)
    arc=[(cy+radius*math.sin(-theta+2*theta*i/12),hub+radius*math.cos(-theta+2*theta*i/12)) for i in range(13)]
    arc[0]=(arc[0][0],low);arc[-1]=(arc[-1][0],low)
    ya,yb=arc[0][0],arc[-1][0]
    outer=[(cy-half,low),(cy+half,low),(cy+half,high-bevel),
           (cy+half-bevel,high),(cy-half+bevel,high),(cy-half,high-bevel)]
    cap=[outer[0],(ya,low),(yb,low)]+outer[1:]
    notch=[outer[0]]+arc+outer[1:]
    def p(x,yz):return (side*x,yz[0],yz[1])
    first=len(mesh.f)
    center=(cy,(low+high)*.5)
    for a,b in zip(cap,cap[1:]+cap[:1]):mesh.polygon((p(x0,center),p(x0,a),p(x0,b)),'dark',(-side,0,0))
    for tri in triangulate_concave_2d(notch):mesh.polygon([p(x1,notch[i]) for i in tri],'dark',(side,0,0))
    # Split the external walls at the cavity's closed inner end, so all
    # bottom and wall edges share their exact vertices.
    for a,b in zip(outer[1:],outer[2:]+outer[:1]):
        normal=(0,b[1]-a[1],a[0]-b[0])
        for left,right in ((x0,x0+wall),(x0+wall,x1)):
            mesh.quad(p(left,a),p(right,a),p(right,b),p(left,b),'dark',normal)
    for a,b in ((cy-half,ya),(ya,yb),(yb,cy+half)):
        mesh.quad(p(x0,(a,low)),p(x0+wall,(a,low)),p(x0+wall,(b,low)),p(x0,(b,low)),'dark',(0,0,-1))
    for a,b in ((cy-half,ya),(yb,cy+half)):
        mesh.quad(p(x0+wall,(a,low)),p(x1,(a,low)),p(x1,(b,low)),p(x0+wall,(b,low)),'dark',(0,0,-1))
    mesh.polygon([p(x0+wall,a) for a in arc],'dark',(side,0,0))
    for a,b in zip(arc,arc[1:]):
        normal=(0,cy-(a[0]+b[0])*.5,hub-(a[1]+b[1])*.5)
        mesh.quad(p(x0+wall,a),p(x0+wall,b),p(x1,b),p(x1,a),'dark',normal)
    return {'triangles':len(mesh.f)-first,'cargo_floor_z':low,'housing_top_z':high,
            'cavity_radius_metres':radius,'cavity_inner_wall_metres':wall,
            'inboard_x':side*x0,'outboard_x':side*x1,'axle_y':cy,'axle_z':hub,
            'bottom_opening_y':[ya,yb],'cargo_end_sealed':True}

def deepen_pickup_bed(g,kind):
    if kind!='pickup':return {'applied':False}
    old,faces,uv,uvi,materials=geometry(g);islands=components(old,faces);hull=islands[0]
    key=lambda p:tuple(round(c,5) for c in p)
    edges=collections.defaultdict(list);allowed=set();floor=set()
    for fi in hull['faces']:
        pts=[old[j] for j in faces[fi]];keys=[key(p) for p in pts]
        for a,b in zip(keys,keys[1:]+keys[:1]):edges[tuple(sorted((a,b)))].append(fi)
        if all(.86999<=p[2]<=.92001 and .58<p[1]<2.5 for p in pts):allowed.add(fi)
        if all(abs(p[2]-.87)<1e-6 and p[1]>.58 for p in pts):floor.add(fi)
    if len(floor)!=34:raise ValueError('Original pickup load floor changed')
    selected=set(floor);stack=list(floor)
    while stack:
        fi=stack.pop();keys=[key(old[j]) for j in faces[fi]]
        for a,b in zip(keys,keys[1:]+keys[:1]):
            for other in edges[tuple(sorted((a,b)))]:
                if other in allowed and other not in selected:selected.add(other);stack.append(other)
    lowered_keys={key(old[j]) for fi in selected for j in faces[fi]}
    if len(selected)!=178 or len(lowered_keys)!=108:raise ValueError('Pickup inner basin selector changed')
    vertices=[(p[0],p[1],1.10-(1.10-p[2])*(.40/.23)) if key(p) in lowered_keys else p for p in old]
    # This original opaque half-barrel spans the entire axle and would block
    # a deeper cargo floor. The existing exterior arches and all four wheel
    # nodes remain; the two local housings replace only this internal roof.
    barrels=[c for c in islands if len(c['faces'])==96 and 1.17<c['lo'][1]<1.19 and 2.05<c['hi'][1]<2.07 and abs(c['lo'][0]+.64)<1e-5 and abs(c['hi'][0]-.64)<1e-5]
    if len(barrels)!=1:raise ValueError('Original rear cross-axle inner liner changed')
    remove=set(barrels[0]['faces'])
    normals=tuples(g.one('LayerElementNormal').one('Normals').value(),3)
    indices=list(g.one('LayerElementNormal').one('NormalsIndex').value())
    new_v=list(vertices);new_uv=list(uv);new_f=[];new_uvi=[];new_m=[];new_ni=[]
    # Clear both the flat floor and its lowered edge bevel under the housings.
    # The original upper wall remains above the tyre crown; the housing roof
    # overlaps it at x=.880 so the cargo liner has no exposed outer slit.
    holes=[[(s*.50,1.12),(s*.90,1.12),(s*.90,2.12),(s*.50,2.12)] for s in (-1,1)]
    holes[0].reverse()
    def mix(a,b,t):return tuple(add(mul(x,1-t),mul(y,t)) for x,y in zip(a,b))
    def split(poly,a,b):
        def dist(v):return (b[0]-a[0])*(v[0][1]-a[1])-(b[1]-a[1])*(v[0][0]-a[0])
        inside=[];outside=[]
        for p,q in zip(poly,poly[1:]+poly[:1]):
            dp,dq=dist(p),dist(q)
            (inside if dp>=-1e-12 else outside).append(p)
            if (dp<0)!=(dq<0):
                hit=mix(p,q,dp/(dp-dq));inside.append(hit);outside.append(hit)
        return inside,outside
    cut_floor=0
    for fi,tri in enumerate(faces):
        if fi in remove:continue
        if fi not in selected:
            new_f.append(tri);new_uvi.extend(uvi[fi*3:fi*3+3]);new_m.append(materials[fi]);new_ni.extend(indices[fi*3:fi*3+3]);continue
        polys=[[(vertices[i],uv[uvi[fi*3+j]],normals[indices[fi*3+j]]) for j,i in enumerate(tri)]]
        for hole in holes:
            next_polys=[]
            for poly in polys:
                remaining=poly;outside_parts=[]
                for a,b in zip(hole,hole[1:]+hole[:1]):
                    if len(remaining)<3:break
                    remaining,outside=split(remaining,a,b)
                    if len(outside)>=3:outside_parts.append(outside)
                next_polys.extend(outside_parts if len(remaining)>=3 else [poly])
            polys=next_polys
        for poly in polys:
            for j in range(1,len(poly)-1):
                pts=(poly[0],poly[j],poly[j+1])
                if length(cross(sub(pts[1][0],pts[0][0]),sub(pts[2][0],pts[0][0])))<1e-12:continue
                ids=[]
                for pos,coord,n in pts:
                    ids.append(len(new_v));new_v.append(pos);new_uvi.append(len(new_uv));new_uv.append(coord);new_ni.append(len(normals));normals.append(unit(n))
                new_f.append(tuple(ids));new_m.append(materials[fi]);cut_floor+=1
    detail=BodyDetailMesh(kind);housings=[cargo_wheel_housing(detail,s) for s in (-1,1)]
    offset=len(new_v);uv_offset=len(new_uv);zero=len(normals);normals.append((0.,0.,0.))
    new_v.extend(detail.v);new_uv.extend(detail.uv);new_f.extend(tuple(i+offset for i in tri) for tri in detail.f)
    new_uvi.extend(i+uv_offset for i in detail.uvi);new_m.extend([0]*len(detail.f));new_ni.extend([zero]*(3*len(detail.f)))
    used=sorted({i for tri in new_f for i in tri});mapping={i:j for j,i in enumerate(used)}
    new_v=[new_v[i] for i in used];new_f=[tuple(mapping[i] for i in tri) for tri in new_f]
    g.one('LayerElementNormal').one('Normals').set([c for n in normals for c in n]);g.one('LayerElementNormal').one('NormalsIndex').set(new_ni)
    set_geometry(g,new_v,new_f,new_uv,new_uvi,new_m,new_v,crease=math.radians(42))
    return {'applied':True,'original_floor_z':.870,'floor_z':.700,'lowering_metres':.170,
            'original_inner_basin_faces':len(selected),'lowered_source_position_keys':len(lowered_keys),
            'original_floor_triangles':len(floor),'basin_triangles_with_actual_housing_openings':cut_floor,
            'replaced_cross_axle_inner_liner_triangles':len(remove),'wheel_housings':housings,
            'rear_liner_inboard_x_metres':.530,
            'existing_exterior_arches_and_wheel_nodes_preserved':True,'triangles_before':len(faces),'triangles_after':len(new_f)}


def refine(source,destination,kind):
    data=source.read_bytes();expected=SOURCES[source.name][0]
    if digest(data)!=expected:raise ValueError("Source changed; expected exact reviewed original: "+source.name)
    fbx=Fbx(data)
    if fbx.encoded()!=data:raise ValueError("Lossless parser round-trip failed")
    objects=fbx.one("Objects");reports=[];before=0;after=0
    window_original=next(g for g in Fbx(data).one("Objects").find("Geometry") if g.props[1].value.split("\0",1)[0].endswith("_windows"))
    cabin=CabinRebuild(kind)
    cabin.apply_window(window_original)
    for g in objects.find("Geometry"):
        label=g.props[1].value.split("\0",1)[0]
        n=len(geometry(g)[1]);before+=n
        if label.endswith("_body"):
            report=body_sculpt(g,kind)
            report["raised_front"]=raise_muscular_nose(g,kind)
            report["cargo_bed"]=deepen_pickup_bed(g,kind)
            report["cabin_rebuild"]=cabin.apply_body(g)
            report["details"]=finish_body_detail(g,window_original,kind,cabin)
            report["cab_bed_gap"]=split_pickup_cab_bed(g,kind)
            report["triangles_after"]=len(geometry(g)[1])
        elif label.endswith("_windows"):
            report=cabin.apply_window(g);report["triangles_before"]=n
        elif "_wheel_" in label:report=wheel_sculpt(g,kind)
        else:report={"triangles_before":n,"triangles_after":n,"preserved":True}
        report['proportions']=final_proportions(g,kind)
        after+=report["triangles_after"];report["geometry"]=label;reports.append(report)
    out=fbx.encoded();check=Fbx(out)
    if check.encoded()!=out:raise ValueError("Candidate roundtrip failed")
    current_budgets={'hatchback':15684,'suv':17176,'pickup':16210}
    if after>current_budgets[kind]:raise ValueError("Current shipped vehicle geometry budget increased")
    # IDs, hierarchy, transforms, imported material/texture definitions survive.
    old=Fbx(data)
    for name in ("Connections","Definitions","GlobalSettings","Documents","References"):
        a=old.one(name);b=check.one(name)
        if old._encode(a,0)!=check._encode(b,0):raise ValueError("Non-geometry section changed: "+name)
    for name in ("Model","Material","Texture","Video"):
        aa=old.one("Objects").find(name);bb=check.one("Objects").find(name)
        if len(aa)!=len(bb):raise ValueError("Object count changed")
        if any(old._encode(a,0)!=check._encode(b,0) for a,b in zip(aa,bb)):raise ValueError("Object metadata changed: "+name)
    destination.parent.mkdir(parents=True,exist_ok=True)
    if destination.exists():raise ValueError("Refuse overwriting candidate: "+str(destination))
    destination.write_bytes(out)
    return {"source":source.name,"source_sha256":digest(data),"candidate_sha256":digest(out),
            "source_bytes":len(data),"candidate_bytes":len(out),"triangles_before":before,
            "triangles_after":after,"source_binary_roundtrip":True,"preserved_hierarchy_materials_transforms":True,
            "untouched_exterior_uvs_preserved":True,"front_skin_apertures_rebuilt":True,"rounded_cabin_replaced_with_thin_frames":True,"body_detail_atlas_only":True,
            "original_vendor_seat_uv_retargeted":True,"geometry":reports}

def main():
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--source-dir",type=Path,required=True)
    ap.add_argument("--output-dir",type=Path,required=True)
    args=ap.parse_args()
    if args.source_dir.resolve()==args.output_dir.resolve():raise SystemExit("Separate reviewed output directory required")
    report=[]
    for name,(_,kind) in SOURCES.items():
        report.append(refine(args.source_dir/name,args.output_dir/name,kind))
    (args.output_dir/"geometry-refinement-report.json").write_text(json.dumps(report,indent=2)+"\n")
    print(json.dumps({"status":"candidate_generated","vehicles":[{k:r[k] for k in ("source","triangles_before","triangles_after","candidate_sha256")} for r in report]}))
if __name__=="__main__":main()
