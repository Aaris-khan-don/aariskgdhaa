#!/usr/bin/env python3
"""Hash-pinned offline automotive geometry authoring; no Unity/runtime hooks.

The three reviewed vendor FBXs retain mesh IDs, hierarchy, material slots,
transforms, rolling radii and tyre UVs. Their inflated cabin frames and glass
are explicitly rebuilt with real apertures, thin sheet returns and a broad
roof crown. The original hull receives bounded shoulder/bonnet shaping;
Pickup gains a genuine cab/bed air gap with dark mechanical return faces.
Existing capsule handles become tangent-fitted pull bars above real pockets,
and the utility rear bumpers turn into the quarter panels with closed ends.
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

def taper_mirror_cap(vertices,indices):
    """Use the original cap rings for a shallow bevel and an outboard taper."""
    lo,hi=bounds([vertices[i] for i in indices])
    center=mul(add(lo,hi),.5);half=mul(sub(hi,lo),.5)
    side=1 if center[0]>0 else -1
    # Retain the exact lateral reach and attachment centre. Existing source
    # rings form a restrained crown bevel rather than a block cap.
    squash_ellipsoid(vertices,indices,(.62,.68,.70),(1.,.84,.74))
    for i in indices:
        x,y,z=vertices[i]
        outboard=smooth((side*(x-center[0])/half[0]+.20)/1.20)
        vertices[i]=(x,center[1]+(y-center[1])*(.94-.14*outboard),
                     center[2]+(z-center[2])*(.82-.12*outboard))

def taper_mirror_stalk(vertices,indices):
    """Slim the upper stalk while retaining the original lower body seat."""
    lo,hi=bounds([vertices[i] for i in indices]);center=mul(add(lo,hi),.5)
    for i in indices:
        x,y,z=vertices[i];height=(z-lo[2])/(hi[2]-lo[2])
        taper=smooth((height-.10)/.30)
        vertices[i]=(center[0]+(x-center[0])*(1-.38*taper),
                     center[1]+(y-center[1])*(1-.40*taper),z)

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
            taper_mirror_cap(v,ids)
            changed_parts.append("tapered_mirror_cap")
        elif n==48 and .09<size[0]<.11 and .06<size[1]<.08 and .12<size[2]<.20 and abs(center[0])>.70:
            taper_mirror_stalk(v,ids)
            changed_parts.append("slim_mirror_stalk")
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

def set_geometry(g,v,f,uv,uvi,materials,old_v=None,crease=math.radians(45),preserve_uv=False,frames=None):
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
    if frames is None:rebuild_frames(g,v,f,uv,uvi,materials,old_v,crease)
    else:
        normals,indices,tangents,binormals=frames
        if len(indices)!=3*len(f) or len(tangents)!=len(indices) or len(binormals)!=len(indices):
            raise ValueError('Retained corner-frame count mismatch')
        if any(i<0 or i>=len(normals) for i in indices):raise ValueError('Invalid retained normal index')
        if any(not math.isfinite(c) for values in (normals,tangents,binormals) for p in values for c in p):
            raise ValueError('Non-finite retained corner frame')
        if any(abs(length(p)-1)>1e-5 for values in (normals,tangents,binormals) for p in values):
            raise ValueError('Non-unit retained corner frame')
        g.one('LayerElementNormal').one('Normals').set([c for p in normals for c in p])
        g.one('LayerElementNormal').one('NormalsIndex').set(indices)
        g.one('LayerElementTangent').one('Tangents').set([c for p in tangents for c in p])
        g.one('LayerElementBinormal').one('Binormals').set([c for p in binormals for c in p])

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
        self.planar_faces=set()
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

def retained_skin_wheelhouses(detail,vertices,faces,islands,kind):
    """Remove intersecting flare shells; put the dark tub behind the real skin.

    The original exterior and its pressed return remain the only outer lip.
    Their narrow trim region is recolored after the final normal-field build.
    The independent tub is inset, so it cannot form a second floating edge.
    """
    flares=[c for c in islands if len(c['faces'])==176 and c['hi'][2]>.87
            and c['hi'][1]-c['lo'][1]>.95]
    barrels=[c for c in islands if len(c['faces'])==96 and c['hi'][0]-c['lo'][0]>1.1
             and c['hi'][2]<.90 and c['lo'][2]>.29 and c['hi'][1]-c['lo'][1]>.80]
    if len(flares)!=4 or len(barrels)!=(2 if kind=='suv' else 1):
        raise ValueError('Original overlapping wheelhouse selector changed')
    removed={fi for c in flares+barrels for fi in c['faces']}
    hull=islands[0];surface=BodySurface(vertices,faces,[hull]);report=[]
    front,rear,hub_z,radius,inner_x={
        'suv':(-1.30,1.30,.37,.439,.620),
        'pickup':(-1.62,1.62,.37,.439,.640),
    }[kind]
    end_angle=math.acos((hull['lo'][2]+.006-hub_z)/radius)
    angles=[-end_angle+2*end_angle*k/24 for k in range(25)]
    liner_angles=[-end_angle+2*end_angle*k/20 for k in range(21)]
    for axle in (front,rear):
        for sign in (-1,1):
            first=len(detail.f);sections=[]
            def hit(rad,angle):
                p=surface.point(0,axle+rad*math.sin(angle),hub_z+rad*math.cos(angle),sign,offset=0.)
                return p if p is not None and sign*p[0]>.70 else None
            for angle in angles:
                low=.37;high=None
                for k in range(1,65):
                    candidate=.37+k*.005
                    if hit(candidate,angle) is not None:high=candidate;break
                    low=candidate
                if high is None:raise ValueError('Missing actual wheel-opening boundary')
                for _ in range(28):
                    middle=(low+high)*.5
                    if hit(middle,angle) is not None:high=middle
                    else:low=middle
                sections.append((angle,high))
            # The front/SUV tubs sit radially behind the return. Pickup's
            # rear tub keeps its existing 427 mm radius inside the 455 mm
            # cargo cavity; its outer mouth remains deeply inset instead.
            cargo=kind=='pickup' and axle>0
            tub_radius=.427 if cargo else max(r for a,r in sections)+.012
            mouth_support=[]
            for i in range(20):
                for t in (0.,.25,.5,.75,1.):
                    # Measure the actual chord, not just the circular points.
                    if cargo:continue
                    a=(axle+tub_radius*math.sin(liner_angles[i]),hub_z+tub_radius*math.cos(liner_angles[i]))
                    b=(axle+tub_radius*math.sin(liner_angles[i+1]),hub_z+tub_radius*math.cos(liner_angles[i+1]))
                    yz=add(a,mul(sub(b,a),t))
                    p=surface.point(0,*yz,sign,offset=0.)
                    if p is None or sign*p[0]<=.70:raise ValueError('Inset liner chord leaves retained wheel return')
                    mouth_support.append(sign*p[0])
            if cargo:
                for angle,r in sections:
                    p=hit(r+.002,angle)
                    if p is None:raise ValueError('Missing pickup rear opening edge')
                    mouth_support.append(sign*p[0])
            lip=min(mouth_support)-.006
            inside=.530 if kind=='pickup' and axle>0 else inner_x-.18
            if kind=='pickup' and axle>0:lip=min(lip,.830)
            if lip-inside<.16:raise ValueError('Inset wheel liner has insufficient barrel depth')
            centre=(sign*inside,axle,hub_z)
            arc=[(sign*lip,axle+tub_radius*math.sin(a),hub_z+tub_radius*math.cos(a)) for a in liner_angles]
            for a,b in zip(arc,arc[1:]):
                near,far=(sign*inside,a[1],a[2]),(sign*inside,b[1],b[2])
                inward=(0,2*axle-a[1]-b[1],2*hub_z-a[2]-b[2])
                detail.quad(a,b,far,near,'dark',inward)
                detail.polygon((centre,near,far),'dark',(sign,0,0))
            report.append({'axle_y':axle,'side':sign,'triangles':len(detail.f)-first,
                           'segments':20,'opening_radius_range':[min(r for a,r in sections),max(r for a,r in sections)],
                           'tub_radius_metres':tub_radius,'minimum_sampled_inset_metres':min(mouth_support)-lip,
                           'inset_reference':'visible opening edge' if cargo else 'retained skin at mouth chord',
                           'cargo_cavity_radius_metres':.455 if cargo else None,
                           'minimum_chord_radius_metres':tub_radius*math.cos(end_angle/20),
                           'lowest_liner_z':min(p[2] for p in arc),'body_floor_z':hull['lo'][2],
                           'inboard_x':sign*inside,'mouth_x':sign*lip,
                           'outer_overlay_triangles':0})
    return removed,{'applied':True,'method':'existing hull trim with recessed independent liners',
                    'removed_overlapping_flare_triangles':sum(len(c['faces']) for c in flares),
                    'removed_redundant_barrel_triangles':sum(len(c['faces']) for c in barrels),
                    'retained_original_hull_and_wheel_geometry':True,'wheelhouses':report}


def recolor_retained_arch_skin(g,kind,wheelhouses):
    """Color the actual inward-facing return; never overlay the outer skin.

    One normal-field contour separates paint from the existing dark atlas
    swatch. Clipping occurs after the final normal build, within each original
    triangle, so all positions and interpolated corner frames remain intact.
    """
    hatch=kind=='hatchback'
    if not wheelhouses['applied'] and not hatch:return {'applied':False}
    vertices,faces,uv,uvi,materials=geometry(g)
    hulls=[c for c in components(vertices,faces) if len(c['faces'])>1800
           and c['lo'][2]<.40 and c['hi'][2]<1.2]
    if len(hulls)!=(2 if kind=='pickup' else 1):raise ValueError('Retained arch hull selector changed')
    if hatch:
        # The hatch keeps its existing wheel tubs. Only its original skin's
        # inward return needs the same final UV contour, around its smaller
        # wheels and lower hubs; no flare shell or liner geometry is removed.
        hub_z=.31;inner_limit=.64+BODY_WIDTH_GAIN[kind];radial_min=.32;radial_max=.50
        wheelhouse_parts=[{'axle_y':axle,'side':side,'body_floor_z':hulls[0]['lo'][2]}
                          for axle in (-1.22,1.20) for side in (-1,1)]
    else:
        hub_z=.37;inner_limit=.68+BODY_WIDTH_GAIN[kind];radial_min=.39;radial_max=.57
        wheelhouse_parts=wheelhouses['wheelhouses']
    selected={fi for c in hulls for fi in c['faces']}
    nn=g.one('LayerElementNormal');normals=tuples(nn.one('Normals').value(),3);ni=list(nn.one('NormalsIndex').value())
    tangents=tuples(g.one('LayerElementTangent').one('Tangents').value(),3)
    binormals=tuples(g.one('LayerElementBinormal').one('Binormals').value(),3)
    new_v=list(vertices);new_uv=list(uv);new_n=list(normals);new_f=[];new_uvi=[];new_m=[];new_ni=[];new_t=[];new_b=[]
    dark=len(new_uv);u,v=DETAIL_SWATCHES[kind]['dark'];d=1/8192
    new_uv.extend(((u-d,v-d),(u+d,v-d),(u,v+d)))
    points={};split_count=0;dark_faces=0;unchanged=0;original_area=0.;final_area=0.;threshold=.35
    unit_weights=((1.,0.,0.),(0.,1.,0.),(0.,0.,1.))
    for fi,face in enumerate(faces):
        source=[vertices[i] for i in face];values=None
        if fi in selected:
            for part in wheelhouse_parts:
                axle,side=part['axle_y'],part['side']
                radial=[math.hypot(p[1]-axle,p[2]-hub_z) for p in source]
                if min(side*p[0] for p in source)<inner_limit or min(radial)<radial_min or max(radial)>radial_max or min(p[2] for p in source)<part['body_floor_z']-1e-6:continue
                values=[dot(normals[ni[3*fi+k]],(0.,(axle-p[1])/radius,(hub_z-p[2])/radius))-threshold
                        for k,(p,radius) in enumerate(zip(source,radial))]
                break
        if values is None or max(values)<=1e-12 or min(values)>=-1e-12:
            colored=values is not None and min(values)>=-1e-12
            new_f.append(face);new_m.append(materials[fi]);new_ni.extend(ni[3*fi:3*fi+3])
            new_uvi.extend((dark,dark+1,dark+2) if colored else uvi[3*fi:3*fi+3])
            new_t.extend(tangents[3*fi:3*fi+3]);new_b.extend(binormals[3*fi:3*fi+3])
            dark_faces+=int(colored);unchanged+=int(not colored);continue
        split_count+=1;inside=[];outside=[]
        for k,p in enumerate(unit_weights):
            q=unit_weights[(k+1)%3];dp,dq=values[k],values[(k+1)%3]
            if abs(dp)<1e-12:dp=0.
            if abs(dq)<1e-12:dq=0.
            (inside if dp>=0 else outside).append(p)
            if (dp<0 and dq>0) or (dp>0 and dq<0):
                t=dp/(dp-dq);hit=tuple(x+(y-x)*t for x,y in zip(p,q));inside.append(hit);outside.append(hit)
            elif dp==0:outside.append(p)
        original_area+=length(cross(sub(source[1],source[0]),sub(source[2],source[0])))*.5
        for poly,colored in ((outside,False),(inside,True)):
            for j in range(1,len(poly)-1):
                triangle=(poly[0],poly[j],poly[j+1])
                positions=[tuple(ordered_sum(w[k]*source[k][a] for k in range(3)) for a in range(3)) for w in triangle]
                ar=length(cross(sub(positions[1],positions[0]),sub(positions[2],positions[0])))*.5
                if ar<1e-14:continue
                final_area+=ar;ids=[]
                for corner,w in enumerate(triangle):
                    original=next((k for k in range(3) if abs(w[k]-1.)<1e-12 and max(abs(w[l]) for l in range(3) if l!=k)<1e-12),None)
                    if original is not None:
                        ids.append(face[original]);normal_index=ni[3*fi+original]
                        coord_index=uvi[3*fi+original];t=tangents[3*fi+original];b=binormals[3*fi+original]
                    else:
                        p=positions[corner];key=tuple(round(c,12) for c in p)
                        if key not in points:points[key]=len(new_v);new_v.append(p)
                        ids.append(points[key])
                        def blend(vals):return tuple(ordered_sum(w[k]*vals[k][a] for k in range(3)) for a in range(len(vals[0])))
                        n=unit(blend([normals[ni[3*fi+k]] for k in range(3)]))
                        old_t=blend(tangents[3*fi:3*fi+3]);old_b=blend(binormals[3*fi:3*fi+3])
                        t=unit(sub(old_t,mul(n,dot(old_t,n))));b=mul(unit(cross(n,t)),-1 if dot(cross(n,t),old_b)<0 else 1)
                        normal_index=len(new_n);new_n.append(n);coord_index=len(new_uv);new_uv.append(blend([uv[uvi[3*fi+k]] for k in range(3)]))
                    new_ni.append(normal_index);new_uvi.append(dark+corner if colored else coord_index);new_t.append(t);new_b.append(b)
                new_f.append(tuple(ids));new_m.append(materials[fi]);dark_faces+=int(colored)
    if abs(original_area-final_area)>1e-9:raise ValueError('Arch return partition changed retained surface area')
    set_geometry(g,new_v,new_f,new_uv,new_uvi,new_m,frames=(new_n,new_ni,new_t,new_b))
    return {'applied':True,'method':'UV-only inward return contour after final corner-frame build',
            'inward_normal_threshold':threshold,'retained_hulls':len(hulls),
            'source_triangles_split':split_count,'dark_triangles':dark_faces,
            'untouched_triangles_with_exact_frames':unchanged,'triangles_added':len(new_f)-len(faces),
            'surface_area_error':abs(original_area-final_area),'duplicate_exterior_faces_added':0,
            'original_vertices_moved':0,'normal_field_rebuilt':False}


def wheelhouse_liners(detail, kind, vertices=None, faces=None, islands=None):
    if kind in ('suv','pickup'):
        return retained_skin_wheelhouses(detail,vertices,faces,islands,kind)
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
    return set(),{'applied':False,'existing_hatch_liners_preserved':True}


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
        'hatchback':(.795,.605,.715,.060,.310,.85),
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
    if kind=='hatchback':
        # A narrow bevel must not join the broad pressed faces into one
        # transitive smooth fan around a cap. Give each actual plane its
        # own normal island; coplanar triangles still share their normals.
        detail.planar_faces.update(range(first_face,len(detail.f)))
    return {'front_width_before_final_proportions':half*2,
            'outer_wing_sweep_metres':end_sweep,
            'end_height_scale':.80,'end_depth_scale':end_depth,
            'plan_profile_breaks':[-shoulder,-straight,straight,shoulder],
            'triangles_before_wrap':len(source_faces),
            'triangles_after_wrap':len(detail.f)-first_face,
            'closed_shell_triangles':shell_triangles,
            'explicit_planar_normal_islands':kind=='hatchback',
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



def wrap_rear_utility_bumper(detail,first_face,kind,face_y,mid,half):
    """Taper each rear end into the quarter panel without extending its envelope.

    The centre step/plate stays fixed. Every skin and tread triangle is split
    at the same two plan creases before the continuous inward sweep; the end
    stays a closed pressed return instead of a full-width rounded crossbar.
    """
    straight,shoulder,shoulder_sweep,end_sweep,end_depth,end_height={
        'suv':(.660,.800,.032,.120,.70,.86),
        'pickup':(.705,.845,.036,.138,.72,.88),
    }[kind]
    if not straight<shoulder<half:raise ValueError('Invalid rear bumper crease layout')
    source_faces=list(detail.f[first_face:]);source_uv=list(detail.uvi[first_face*3:])
    del detail.f[first_face:];del detail.uvi[first_face*3:]
    detail.face_keys={tuple(sorted(tri)) for tri in detail.f}
    by_uv={tuple(ids):name for name,ids in detail.swatches.items()}
    def position(p):
        x,y,z=p;a=abs(x)
        q=clamp((a-straight)/(half-straight))
        sweep=0. if a<=straight else (shoulder_sweep*(a-straight)/(shoulder-straight)
            if a<=shoulder else shoulder_sweep+(end_sweep-shoulder_sweep)*(a-shoulder)/(half-shoulder))
        return (x,face_y-sweep+(y-face_y)*(1.-q*(1.-end_depth)),
                mid+(z-mid)*(1.-q*(1.-end_height)))
    def clip(poly,plane):
        left=[];right=[]
        for a,b in zip(poly,poly[1:]+poly[:1]):
            da,db=a[0]-plane,b[0]-plane
            if da<=1e-12:left.append(a)
            if da>=-1e-12:right.append(a)
            if (da<-1e-12 and db>1e-12) or (da>1e-12 and db<-1e-12):
                hit=add(a,mul(sub(b,a),da/(da-db)));left.append(hit);right.append(hit)
        return left,right
    for no,tri in enumerate(source_faces):
        polys=[[detail.v[i] for i in tri]]
        for plane in (-shoulder,-straight,straight,shoulder):
            pieces=[]
            for poly in polys:
                if min(p[0] for p in poly)<plane-1e-12 and max(p[0] for p in poly)>plane+1e-12:
                    pieces.extend(p for p in clip(poly,plane) if len(p)>=3)
                else:pieces.append(poly)
            polys=pieces
        swatch=by_uv[tuple(source_uv[3*no:3*no+3])]
        for poly in polys:
            points=[position(p) for p in poly]
            normal=cross(sub(points[1],points[0]),sub(points[2],points[0]))
            if length(normal)<1e-12:continue
            detail.polygon(points,swatch,normal)
    formed=detail.f[first_face:];closed=[]
    for component in components(detail.v,formed):
        edges=collections.Counter(tuple(sorted((formed[fi][i],formed[fi][(i+1)%3])))
            for fi in component['faces'] for i in range(3))
        if edges and all(count==2 for count in edges.values()):closed.append(component)
    if len(closed)!=1:raise ValueError('Rear bumper lost its closed pressed shell')
    return {'applied':True,'rear_width_before_final_proportions':2*half,
            'outer_wing_sweep_metres':end_sweep,'end_height_scale':end_height,
            'end_depth_scale':end_depth,'plan_profile_breaks':[-shoulder,-straight,straight,shoulder],
            'triangles_before_wrap':len(source_faces),'triangles_after_wrap':len(detail.f)-first_face,
            'closed_shell_triangles':len(closed[0]['faces']),'closed_shell_edge_incidence':2,
            'center_step_and_plate_position_preserved':True,'parking_envelope_not_extended':True}


def fitted_surface_band(mesh,surface,outer,inner,sign,axis=0,swatch='paint',offset=.0006,closed=True):
    """Clip a narrow fitted band to the actual frontmost body triangles.

    Straight corner chords can sink into a convex shoulder. Each band patch
    stays on one original sheet-metal plane, and its inner return receives
    the same breakpoints where that plane changes.
    """
    out=[0.,0.,0.];out[axis]=sign
    first=len(mesh.f);mouth=[];source_planes=0
    projections=surface.projections[(axis,sign)];u_axis,v_axis=[k for k in range(3) if k!=axis]
    def cross2(a,b):return a[0]*b[1]-a[1]*b[0]
    def clip(poly,a,b):
        direction=sub(b,a);result=[]
        for p,q in zip(poly,poly[1:]+poly[:1]):
            dp,dq=cross2(direction,sub(p,a)),cross2(direction,sub(q,a))
            if dp>=-1e-12:result.append(p)
            if (dp<0)!=(dq<0):result.append(add(p,mul(sub(q,p),dp/(dp-dq))))
        clean=[]
        for p in result:
            if not clean or length(sub(p,clean[-1]))>1e-9:clean.append(p)
        if len(clean)>1 and length(sub(clean[0],clean[-1]))<1e-9:clean.pop()
        return clean
    for i in range(len(outer) if closed else len(outer)-1):
        j=(i+1)%len(outer)
        patch=[outer[i],outer[j],inner[j],inner[i]]
        ymin,ymax=min(p[0] for p in patch),max(p[0] for p in patch)
        zmin,zmax=min(p[1] for p in patch),max(p[1] for p in patch)
        inner_edge=sub(inner[j],inner[i]);breaks={0.,1.}
        for box,p,u,v,det in projections:
            if box[1]<ymin-1e-9 or box[0]>ymax+1e-9 or box[3]<zmin-1e-9 or box[2]>zmax+1e-9:continue
            tri=[(q[u_axis],q[v_axis]) for q in (p,add(p,u),add(p,v))]
            if cross2(sub(tri[1],tri[0]),sub(tri[2],tri[0]))<0:tri.reverse()
            poly=list(patch)
            for a,b in zip(tri,tri[1:]+tri[:1]):
                if len(poly)<3:break
                poly=clip(poly,a,b)
            if len(poly)<3:continue
            area=abs(ordered_sum(cross2(a,b) for a,b in zip(poly,poly[1:]+poly[:1])))*.5
            if area<1e-13:continue
            def project(yz):
                dy,dz=yz[0]-p[u_axis],yz[1]-p[v_axis]
                f=(dy*v[v_axis]-v[u_axis]*dz)/det;g=(u[u_axis]*dz-dy*u[v_axis])/det
                point=[0.,0.,0.];point[axis]=p[axis]+f*u[axis]+g*v[axis]+sign*offset
                point[u_axis],point[v_axis]=yz
                return tuple(point)
            centre=tuple(ordered_sum(q[k] for q in poly)/len(poly) for k in (0,1))
            actual=surface.point(axis,*centre,sign,offset=offset)
            if actual is None or abs(project(centre)[axis]-actual[axis])>1e-7:continue
            source_planes+=1
            if axis==1:
                # An ear triangulation retains every boundary breakpoint
                # with n-2 faces on these planar optical rim patches.
                for indices in triangulate_concave_2d(poly):
                    mesh.polygon([project(poly[k]) for k in indices],swatch,out)
            else:
                # Preserve the reviewed handle rim's exact emission order.
                middle=project(centre)
                for a,b in zip(poly,poly[1:]+poly[:1]):
                    aa,bb=project(a),project(b)
                    if length(cross(sub(aa,middle),sub(bb,middle)))>1e-12:
                        mesh.polygon((middle,aa,bb),swatch,out)
            for a,b in zip(tri,tri[1:]+tri[:1]):
                edge=sub(b,a);denominator=cross2(inner_edge,edge)
                if abs(denominator)<1e-14:continue
                delta=sub(a,inner[i]);t=cross2(delta,edge)/denominator
                s=cross2(delta,inner_edge)/denominator
                if 1e-8<t<1.-1e-8 and -1e-8<=s<=1.+1e-8:breaks.add(round(t,12))
        for t in sorted(breaks)[:-1]:
            yz=add(inner[i],mul(inner_edge,t));point=surface.point(axis,*yz,sign,offset=offset)
            if point is None:raise ValueError('Fitted band return leaves actual hull')
            if not mouth or length(sub(point,mouth[-1]))>1e-8:mouth.append(point)
    if not closed:
        point=surface.point(axis,*inner[-1],sign,offset=offset)
        if point is None:raise ValueError('Open fitted band endpoint leaves actual hull')
        mouth.append(point)
    if not source_planes or len(mouth)<len(inner):raise ValueError('Fitted band did not cover its opening')
    return mouth,{'source_plane_patches':source_planes,'rim_triangles':len(mesh.f)-first,
                  'wall_segments':len(mouth) if closed else len(mouth)-1,'surface_offset_metres':offset}


def fitted_handle_rim(mesh,surface,outer,inner,sign):
    return fitted_surface_band(mesh,surface,outer,inner,sign)


def pressed_door_handles(mesh,vertices,islands,kind,surface):
    """Replace the original capsule grips with a real inset pocket and pull bar.

    All parts use guarded swatches of the existing body atlas. The pocket
    opening is subtracted from the actual hull later; its floor lies 10 mm
    below that surface. A narrow chamfered grip and two closed mounting feet
    bridge it with positive finger clearance, without a floating painted cap.
    """
    expected=2 if kind=='pickup' else 4
    handles=[]
    for part in islands:
        lo,hi=part['lo'],part['hi'];size=sub(hi,lo);center=mul(add(lo,hi),.5)
        if (len(part['faces'])==80 and abs(center[0])>.65 and -.9<center[1]<1.
            and .72<center[2]<1.10 and .10<size[1]<.17 and .020<size[0]<.050
            and .025<size[2]<.065):handles.append(part)
    if len(handles)!=expected:raise ValueError('Original door handle selection changed')
    handles.sort(key=lambda c:((c['lo'][0]+c['hi'][0])>0,c['lo'][1]))
    pocket_length,pocket_height,bar_length,bar_height={
        'hatchback':(.156,.046,.128,.014),
        'suv':(.160,.049,.132,.015),
        'pickup':(.170,.052,.142,.017),
    }[kind]
    depth=.010;protrusion=.016;bar_depth=.010;bevel=.0015
    reports=[]
    def outline(cy,cz,length,height,corner):
        y0,y1=cy-length*.5,cy+length*.5;z0,z1=cz-height*.5,cz+height*.5
        return [(y0+corner,z0),(y1-corner,z0),(y1,z0+corner),(y1,z1-corner),
                (y1-corner,z1),(y0+corner,z1),(y0,z1-corner),(y0,z0+corner)]
    for part in handles:
        first=len(mesh.f);center=mul(add(part['lo'],part['hi']),.5);sign=1 if center[0]>0 else -1
        cy,cz=center[1],center[2];out=(sign,0,0)
        outer=outline(cy,cz,pocket_length,pocket_height,.008)
        inner=inset_outline(outer,.003)
        sample=[surface.point(0,y,z,sign,offset=0.) for y,z in outer+inner]
        if any(p is None for p in sample):raise ValueError('Door pocket leaves actual hull')
        # Align each rigid pull bar and pocket floor with the local door
        # sheet. A world-X plane would stick out by 40 mm on a sloped beltline.
        # Fit the complete mounting footprint rather than one triangle's
        # derivative. The hatch front door crosses a shallow authored crease;
        # a single-triangle tangent otherwise makes an unnecessarily deep well.
        centroid=tuple(ordered_sum(p[k] for p in sample)/len(sample) for k in range(3))
        rows=[sub(p,centroid) for p in sample]
        yy=ordered_sum(p[1]*p[1] for p in rows);zz=ordered_sum(p[2]*p[2] for p in rows)
        yz=ordered_sum(p[1]*p[2] for p in rows);xy=ordered_sum(p[0]*p[1] for p in rows)
        xz=ordered_sum(p[0]*p[2] for p in rows);det=yy*zz-yz*yz
        if det<1e-14:raise ValueError('Degenerate door handle footprint')
        sy=(xy*zz-xz*yz)/det;sz=(xz*yy-xy*yz)/det
        if not all(math.isfinite(k) and abs(k)<2.4 for k in (sy,sz)):raise ValueError('Invalid door handle tangent')
        def plane(y,z):return centroid[0]+sy*(y-centroid[1])+sz*(z-centroid[2])
        residual=[sign*(p[0]-plane(p[1],p[2])) for p in sample]
        # The hatch front grip sits 2 mm closer to its rising shoulder.
        stand_off=.014 if kind=='hatchback' and cy<0 else protrusion
        floor_offset=min(residual)-depth;front_offset=max(residual)+stand_off
        back_offset=front_offset-bar_depth
        def fitted(poly,offset):return [(plane(y,z)+sign*offset,y,z) for y,z in poly]
        floor_x=plane(cy,cz)+sign*floor_offset
        front_x=plane(cy,cz)+sign*front_offset;back_x=plane(cy,cz)+sign*back_offset
        rim_fit=None
        if kind=='hatchback' and cy<0:
            mouth,rim_fit=fitted_handle_rim(mesh,surface,outer,inner,sign)
            floor=fitted([(p[1],p[2]) for p in mouth],floor_offset)
            for i in range(len(mouth)):
                j=(i+1)%len(mouth)
                edge=mul(add(mouth[i],mouth[j]),.5)
                mesh.quad(mouth[i],mouth[j],floor[j],floor[i],'dark',(0,cy-edge[1],cz-edge[2]))
            floor_center=fitted([(cy,cz)],floor_offset)[0]
            for a,b in zip(floor,floor[1:]+floor[:1]):mesh.polygon((floor_center,a,b),'dark',out)
        else:
            lip=[surface.point(0,y,z,sign,offset=.0006) for y,z in outer]
            mouth=[surface.point(0,y,z,sign,offset=.0006) for y,z in inner]
            floor=fitted(inner,floor_offset)
            # Preserve the exact face order of handles outside this correction.
            for i in range(8):
                j=(i+1)%8
                mesh.quad(lip[i],lip[j],mouth[j],mouth[i],'paint',out)
                edge=mul(add(mouth[i],mouth[j]),.5)
                mesh.quad(mouth[i],mouth[j],floor[j],floor[i],'dark',(0,cy-edge[1],cz-edge[2]))
            mesh.polygon(floor,'dark',out)
        shape=outline(cy,cz,bar_length,bar_height,.003)
        inset=inset_outline(shape,bevel)
        front=fitted(inset,front_offset)
        shoulder=fitted(shape,front_offset-bevel)
        rear=fitted(shape,back_offset)
        mesh.polygon(front,'paint',out);mesh.polygon(rear,'dark',mul(out,-1))
        for i in range(8):
            j=(i+1)%8
            radial=(0,(shoulder[i][1]+shoulder[j][1])*.5-cy,(shoulder[i][2]+shoulder[j][2])*.5-cz)
            mesh.quad(front[i],front[j],shoulder[j],shoulder[i],'paint',add(radial,out))
            mesh.quad(shoulder[i],shoulder[j],rear[j],rear[i],'paint' if i in (3,4,5) else 'dark',radial)
        # Closed feet transfer the grip visually into the pocket floor. Their
        # hidden end caps cost only four triangles, keeping one watertight part.
        for end in (-1,1):
            y=cy+end*(bar_length*.5-.012);w=.009;h=.008
            foot=[(y-w*.5,cz-h*.5),(y+w*.5,cz-h*.5),(y+w*.5,cz+h*.5),(y-w*.5,cz+h*.5)]
            a=fitted(foot,floor_offset);b=fitted(foot,back_offset)
            mesh.polygon(a,'dark',mul(out,-1));mesh.polygon(b,'dark',out)
            for i in range(4):
                j=(i+1)%4;radial=(0,(a[i][1]+a[j][1])*.5-y,(a[i][2]+a[j][2])*.5-cz)
                mesh.quad(a[i],a[j],b[j],b[i],'dark',radial)
        reports.append({'side':sign,'center_yz':[cy,cz],'aperture':inner,
            'original_handle_triangles':len(part['faces']),'replacement_triangles':len(mesh.f)-first,
            'pocket_depth_metres':depth,'bar_length_metres':bar_length,'bar_height_metres':bar_height,
            'bar_depth_metres':bar_depth,'edge_bevel_metres':bevel,
            'maximum_protrusion_metres':front_offset,'finger_clearance_metres':back_offset-floor_offset,
            'local_door_tangent_slopes':[sy,sz],
            'floor_x':floor_x,'bar_front_x':front_x,'bar_back_x':back_x,
            'surface_fitted_rim':rim_fit,'new_material_slots':0})
    return {f for part in handles for f in part['faces']},reports


def carve_handle_apertures(vertices,faces,uv,uvi,materials,normals,normal_indices,pieces,hull_faces,handles):
    """Subtract small convex YZ openings without changing unrelated hull UVs."""
    output=[];cut=0;removed=0
    def mix(a,b,t):return tuple(add(mul(x,1-t),mul(y,t)) for x,y in zip(a,b))
    def split(poly,a,b):
        def distance(p):
            y,z=p[0][1],p[0][2]
            return (b[0]-a[0])*(z-a[1])-(b[1]-a[1])*(y-a[0])
        inside=[];outside=[]
        for p,q in zip(poly,poly[1:]+poly[:1]):
            dp,dq=distance(p),distance(q)
            (inside if dp>=-1e-12 else outside).append(p)
            if (dp<0)!=(dq<0):
                hit=mix(p,q,dp/(dp-dq));inside.append(hit);outside.append(hit)
        return inside,outside
    for fi,existing in pieces:
        points=[vertices[i] for i in faces[fi]]
        normal=unit(cross(sub(points[1],points[0]),sub(points[2],points[0])))
        if fi not in hull_faces or abs(normal[0])<.35:
            output.append((fi,existing));continue
        selected=[h for h in handles if normal[0]*h['side']>.35 and all(p[0]*h['side']>.55 for p in points)]
        original=existing if existing is not None else [(vertices[i],uv[uvi[3*fi+j]],normals[normal_indices[3*fi+j]]) for j,i in enumerate(faces[fi])]
        fragments=[original];changed=False
        for handle in selected:
            aperture=handle['aperture'];ymin,ymax=min(p[0] for p in aperture),max(p[0] for p in aperture)
            zmin,zmax=min(p[1] for p in aperture),max(p[1] for p in aperture);next_fragments=[]
            for poly in fragments:
                if max(p[0][1] for p in poly)<ymin or min(p[0][1] for p in poly)>ymax or max(p[0][2] for p in poly)<zmin or min(p[0][2] for p in poly)>zmax:
                    next_fragments.append(poly);continue
                remaining=poly;outside_parts=[]
                for a,b in zip(aperture,aperture[1:]+aperture[:1]):
                    if len(remaining)<3:break
                    remaining,outside=split(remaining,a,b)
                    if len(outside)>=3:outside_parts.append(outside)
                if len(remaining)>=3:changed=True;next_fragments.extend(outside_parts)
                else:next_fragments.append(poly)
            fragments=next_fragments
        if not changed:output.append((fi,existing));continue
        cut+=1
        if not fragments:removed+=1
        output.extend((fi,poly) for poly in fragments)
    if cut<len(handles):raise ValueError('A door handle pocket did not cut the actual body shell')
    return output,{'hull_faces_cut':cut,'hull_faces_removed':removed,'actual_pocket_count':len(handles),
                   'untouched_uvs_preserved':True,'cut_uvs_interpolated':True}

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
        half={'hatchback':.795,'suv':.822,'pickup':.858}[kind] if front else (hi[0]-lo[0])*.5+.018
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
        wrap_report=wrap_front_bumper(mesh,first_bumper_face,kind,face_y,mid,h) if front else (wrap_hatch_rear_bumper(mesh,first_bumper_face,face_y,mid,low) if kind=='hatchback' else wrap_rear_utility_bumper(mesh,first_bumper_face,kind,face_y,mid,half))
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


PROPORTION_REVISION=10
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
    handle_remove,handle_report=pressed_door_handles(detail,vertices,islands,kind,surface)
    remove.update(handle_remove)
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
                detail,surface,0,[(-.67,.295),(.41,.295),(.80,.305)],side,width=.0032,step=.20)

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
    wheelhouse_remove,wheelhouse_report=wheelhouse_liners(detail,kind,vertices,faces,islands)
    remove.update(wheelhouse_remove)
    for c in islands:
        n=len(c["faces"]);lo,hi=c["lo"],c["hi"];size=sub(hi,lo);center=mul(add(lo,hi),.5)
        if n==140 and size[0]<.22 and size[1]<.16 and size[2]<.18 and abs(center[0])>.8:
            for fi in c["faces"]:
                a,b,d=[vertices[i] for i in faces[fi]];normal=unit(cross(sub(b,a),sub(d,a)))
                if normal[1]>.5 and normal[2]<.5:recolor[fi]="lens";mirror_faces+=1
                elif normal[2]<.15:recolor[fi]="dark";mirror_faces+=1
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
    pieces,handle_aperture_report=carve_handle_apertures(vertices,faces,uv,uvi,materials,old_normals,old_indices,
        pieces,set(islands[0]['faces']),handle_report)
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
    new_m.extend([0]*len(detail.f));new_uvi.extend(i+uv_offset for i in detail.uvi)
    for fi,tri in enumerate(detail.f):
        if fi in detail.planar_faces:
            a,b,c=[detail.v[i] for i in tri]
            index=len(old_normals);old_normals.append(unit(cross(sub(b,a),sub(c,a))))
            new_ni.extend([index]*3)
        else:new_ni.extend([zero]*3)
    # Remove now-unused old lamp points while keeping all other positions exact.
    used=sorted({i for f in new_faces for i in f});mapping={i:j for j,i in enumerate(used)}
    new_v=[new_v[i] for i in used];new_faces=[tuple(mapping[i] for i in f) for f in new_faces]
    g.one("LayerElementNormal").one("Normals").set([x for n in old_normals for x in n])
    g.one("LayerElementNormal").one("NormalsIndex").set(new_ni)
    set_geometry(g,new_v,new_faces,new_uv,new_uvi,new_m,new_v,crease=math.radians(42))
    return {"replaced_grille_and_lamp_triangles":len(remove),"added_detail_triangles":len(detail.f),
            "body_triangles_after_details":len(new_faces),"pressed_bumpers":bumper_report,"lamps":lamps,"window_gaskets":gaskets,
            "front_apertures":aperture_report,"rear_optics":rear_report,
            "retained_skin_wheelhouses":wheelhouse_report,
            "door_handles":handle_report,"door_handle_apertures":handle_aperture_report,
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

def press_bonnet_shoulders(g,kind):
    """Tighten the photographed broad bonnet roll into a stamped shoulder.

    The existing centre profile supplies the datum. A monotone depth map
    compresses only the upper 240 mm of the outer nose, retaining a positive
    derivative instead of collapsing vertices onto a plane. The wheel opening
    and its first 20 mm of return remain fixed; separate flare islands follow
    the same map so their outer attachment cannot pull away from the hull.
    """
    old,faces,uv,uvi,materials=geometry(g);islands=components(old,faces)
    surface=BodySurface(old,faces,[islands[0]])
    end,axle,hub_z,radius={'hatchback':(-.78,-1.22,.31,.369),
                         'suv':(-.94,-1.30,.37,.439),
                         'pickup':(-1.08,-1.62,.37,.439)}[kind]
    front=islands[0]['lo'][1];begin=front+.16
    samples=[]
    for i in range(17):
        y=begin+(end-begin)*i/16;hit=surface.point(2,0.,y,1,offset=0.)
        if hit is not None:samples.append((y,hit[2]))
    if len(samples)<14:raise ValueError('Missing bonnet shoulder datum')
    half=max(abs(islands[0]['lo'][0]),abs(islands[0]['hi'][0]))
    new=[];changed=0;locked=0;band=.240;strength=.94;power=2.4
    for x,y,z in old:
        if y>=end or z<hub_z+.12:new.append((x,y,z));continue
        centre=surface.point(2,0.,y,1,offset=0.)
        if centre is None:new.append((x,y,z));continue
        crown=centre[2]-.008*(abs(x)/(half*.90))**2
        depth=crown-z
        if not 0.<depth<band:new.append((x,y,z));continue
        lateral=smooth((abs(x)-.34)/.25)
        longitudinal=1.-smooth((y-(end-.20))/.20)
        arch_distance=math.hypot(y-axle,z-hub_z)
        arch=smooth((arch_distance-(radius+.020))/.045)
        if arch==0.:locked+=1
        t=depth/band
        lift=strength*band*(t-t**power)*lateral*longitudinal*arch
        new.append((x,y,z+lift));changed+=lift>1e-8
    set_geometry(g,new,faces,uv,uvi,materials,old,crease=math.radians(42),preserve_uv=True)
    return {'applied':True,'method':'monotone upper-depth compression of actual bonnet datum',
            'changed_vertices':changed,'maximum_raise_metres':max(b[2]-a[2] for a,b in zip(old,new)),
            'depth_band_metres':band,'depth_power':power,'strength':strength,
            'datum':'actual centre sheet at the same longitudinal coordinate',
            'centre_profile_sample_height_range':[min(p[1] for p in samples),max(p[1] for p in samples)],
            'wheel_opening_locked_radius_metres':radius+.020,'locked_vertices':locked,
            'source_topology_uvs_and_lateral_positions_preserved':True}

def seat_dashboard_behind_glass(g,kind):
    """Seat the original hatch dashboard inside its actual windshield plane.

    The enlarged opening exposed a pre-existing upper dashboard corner that
    passed through the glass. Keep the vendor part intact and move it rigidly
    inward with 30 mm of clearance, using the existing charcoal interior swatch.
    """
    if kind!='hatchback':return {'applied':False}
    old,faces,uv,uvi,materials=geometry(g)
    selected=[p for p in components(old,faces) if len(p['faces'])==112
              and p['lo'][0]<-.55 and p['hi'][0]>.55
              and -.55<p['lo'][1]<-.30 and -.25<p['hi'][1]<0.
              and .85<p['lo'][2]<1.05 and 1.05<p['hi'][2]<1.25]
    if len(selected)!=1:raise ValueError('Original hatch dashboard selector changed')
    part=selected[0];d=CABIN_DESIGNS[kind]
    slope=(d['front_roof']-d['front_base'])/(d['roof_edge']-d['base_z'])
    front=lambda z:d['front_base']+(z-d['base_z'])*slope
    shift=max(0.,max(front(old[i][2])+.030-old[i][1] for i in part['vertices']))
    if not .015<shift<.080:raise ValueError('Unexpected dashboard seating correction')
    new=list(old)
    for i in part['vertices']:
        x,y,z=old[i];new[i]=(x,y+shift,z)
    u,v=DETAIL_SWATCHES[kind]['dark'];delta=1/4096
    new_uv=list(uv)+[(u-delta,v-delta),(u+delta,v-delta),(u,v+delta)]
    new_uvi=list(uvi)
    for fi in part['faces']:new_uvi[3*fi:3*fi+3]=[len(uv),len(uv)+1,len(uv)+2]
    set_geometry(g,new,faces,new_uv,new_uvi,materials,old,crease=math.radians(42))
    return {'applied':True,'original_triangles':len(part['faces']),
            'rigid_inward_shift_metres':shift,'minimum_windshield_plane_clearance_metres':.030,
            'existing_charcoal_atlas_uv':[u,v],'new_material_slots':0}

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
    # The old 75 mm corner chords crossed the shaped fascia and left
    # ragged headlamp edges. The lip now follows each actual source plane;
    # returns and backing share its exact inner edge breakpoints.
    mouth,_=fitted_surface_band(mesh,surface,outline,inner,side,axis=1,swatch='dark',offset=top)
    center=tuple(ordered_sum(p[k] for p in inner)/len(inner) for k in range(2))
    sample=[on_body(surface,p,side,0) for p in inner+[center]]
    sample.extend((p[0],p[1]-side*top,p[2]) for p in mouth)
    back_y=side*(min(side*p[1] for p in sample)-depth)
    back_center=(center[0],back_y,center[1])
    for fr,fs in zip(mouth,mouth[1:]+mouth[:1]):
        br,bs=(fr[0],back_y,fr[2]),(fs[0],back_y,fs[2])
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
  a_offset=.112,rear_offset=.120,front_glass_bottom=.955,rear_glass_bottom=1.005,
  front_margin=.035,front_header=.040,rear_margin=.045,posts=((.300,.060),(1.120,.055))),
 'suv':dict(base_z=.9437,belt_z=1.165,belt_half=.79,roof_half=.72,roof_edge=1.79,roof_top=1.83,
  front_base=-.98,front_roof=-.52,rear_base=1.94,rear_roof=1.89,side_top=1.74,
  a_offset=.100,rear_offset=.100,front_glass_bottom=1.125,rear_glass_bottom=1.190,
  front_margin=.035,front_header=.045,rear_margin=.045,posts=((.220,.065),(1.160,.060))),
 'pickup':dict(base_z=1.0365,belt_z=1.205,belt_half=.83,roof_half=.765,roof_edge=1.875,roof_top=1.905,
  front_base=-1.10,front_roof=-.550,rear_base=.54,rear_roof=.50,side_top=1.825,
  a_offset=.105,rear_offset=.080,front_glass_bottom=1.170,rear_glass_bottom=1.250,
  front_margin=.035,front_header=.045,rear_margin=.055,posts=((.180,.050),)),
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

def split_panel_heights(polygon,heights):
    """Keep a piecewise-linear sheet mapping's height breaks in its mesh."""
    pieces=[polygon]
    for height in heights:
        next_pieces=[]
        for poly in pieces:
            low,high=min(p[1] for p in poly),max(p[1] for p in poly)
            if height<=low+1e-9 or height>=high-1e-9:
                next_pieces.append(poly);continue
            for sign in (-1,1):
                clipped=[]
                for a,b in zip(poly,poly[1:]+poly[:1]):
                    da,db=sign*(a[1]-height),sign*(b[1]-height)
                    if abs(da)<1e-10:da=0.
                    if abs(db)<1e-10:db=0.
                    if da>=0:clipped.append(a)
                    if da*db<0:
                        t=(height-a[1])/(b[1]-a[1])
                        clipped.append((a[0]+t*(b[0]-a[0]),height))
                if len(clipped)>=3:next_pieces.append(clipped)
        pieces=next_pieces
    return pieces

def make_sheet_panel(mesh,outer,holes,map_point,outward,thickness=.018,height_breaks=()):
    inward=mul(outward,-thickness)
    for cell in panel_cells(outer,holes):
        for points in split_panel_heights(cell,height_breaks):
            face=[map_point(*p) for p in points]
            mesh.polygon(face,'paint',outward)
            mesh.polygon([add(p,inward) for p in face],'dark',mul(outward,-1))
    for poly in [outer]+holes:
        # Closing all outer and aperture edges makes an actual sheet frame.
        center=tuple(ordered_sum(p[k] for p in poly)/len(poly) for k in range(2))
        hole=poly is not outer
        for a,b in zip(poly,poly[1:]+poly[:1]):
            cuts=[0.,1.]
            for height in height_breaks:
                if min(a[1],b[1])+1e-9<height<max(a[1],b[1])-1e-9:
                    cuts.append((height-a[1])/(b[1]-a[1]))
            cuts.sort()
            for lo,hi in zip(cuts,cuts[1:]):
                aa=add(a,mul(sub(b,a),lo));bb=add(a,mul(sub(b,a),hi))
                pa,pb=map_point(*aa),map_point(*bb);mid=mul(add(pa,pb),.5)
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
            # The clamped half-width bends at the belt. Split both skin and
            # returns there so their A/C edges meet the front/rear panels.
            make_sheet_panel(self.body,outer,windows,mapping,(side,0.,0.),height_breaks=(d['belt_z'],))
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
            if role=='front':
                # Follow the roof crown with a shallow three-point glass top.
                # A flat top at side-window height left a 58–90 mm painted
                # forehead in the native photos despite otherwise thin posts.
                top_x=d['roof_half']-margin;header=d['front_header']
                top_corner=top-(top-edge)*(top_x/d['roof_half'])**6-header
                poly=chamfer_polygon([(-half(glass_bottom)+margin,glass_bottom),
                                      (half(glass_bottom)-margin,glass_bottom),
                                      (top_x,top_corner),(0.,top-header),(-top_x,top_corner)],.022)
            else:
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
            report["pressed_bonnet_shoulders"]=press_bonnet_shoulders(g,kind)
            report["seated_dashboard"]=seat_dashboard_behind_glass(g,kind)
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
        if label.endswith('_body'):
            report['details']['arch_skin_trim']=recolor_retained_arch_skin(g,kind,report['details']['retained_skin_wheelhouses'])
            report['triangles_after']=len(geometry(g)[1])
        after+=report["triangles_after"];report["geometry"]=label;reports.append(report)
    out=fbx.encoded();check=Fbx(out)
    if check.encoded()!=out:raise ValueError("Candidate roundtrip failed")
    current_budgets={'hatchback':15684,'suv':17176,'pickup':16210}
    if after>current_budgets[kind]:raise ValueError("Current shipped vehicle geometry budget increased: %s %s > %s" % (kind,after,current_budgets[kind]))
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
