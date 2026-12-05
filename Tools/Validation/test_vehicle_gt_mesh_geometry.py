"""Read actual GT OBJ geometry: optical openings, wheel fit and mobile cost."""
from functools import lru_cache
from math import isfinite, sqrt, sin, cos, pi
from pathlib import Path
import re
import unittest

ROOT=Path(__file__).resolve().parents[2]
ASSETS=ROOT/"Assets/Resources/AarisVehicles/PremiumRoadGT"
WORLD=ROOT/"Assets/AarisWorld/Scripts/AarisVehicleWorld.cs"
PARTS=("body","wheel_fl","wheel_fr","wheel_rl","wheel_rr")
BODY_MATERIALS=("AarisRoadGT_Black","AarisPaint_RoadGT","AarisRoadGT_Accent",
    "AarisRoadGT_Glass","AarisRoadGT_Chrome","AarisRoadGT_RedLens",
    "AarisRoadGT_Interior","AarisRoadGT_Seat","AarisRoadGT_White","AarisRoadGT_ClearLens")


@lru_cache(None)
def mesh(part):
    vertices,normals,faces,materials=[],[],[],[]
    material=None
    for line in (ASSETS/("AarisRoadGT_"+part+".obj")).read_text().splitlines():
        t=line.split()
        if not t:
            continue
        if t[0]=="v": vertices.append(tuple(map(float,t[1:4])))
        elif t[0]=="vn": normals.append(tuple(map(float,t[1:4])))
        elif t[0]=="usemtl": material=t[1];materials.append(material)
        elif t[0]=="f": faces.append((material,[tuple(int(n)-1 for n in x.split("//")) for x in t[1:]]))
    return vertices,normals,faces,materials


def cross(a,b):
    return (a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0])


def heights(vertices,faces,material,x,z):
    hits=[]
    for surface,face in faces:
        if surface!=material:
            continue
        a,b,c=[vertices[i] for i,n in face]
        determinant=(b[2]-c[2])*(a[0]-c[0])+(c[0]-b[0])*(a[2]-c[2])
        if abs(determinant)<1e-12:
            continue
        u=((b[2]-c[2])*(x-c[0])+(c[0]-b[0])*(z-c[2]))/determinant
        v=((c[2]-a[2])*(x-c[0])+(a[0]-c[0])*(z-c[2]))/determinant
        w=1-u-v
        if min(u,v,w)>=-1e-6:
            hits.append(u*a[1]+v*b[1]+w*c[1])
    return hits


def paint_components(vertices,faces):
    """Find actual disconnected painted sheets; weld position-only OBJ splits."""
    parent=list(range(len(vertices)))
    def find(i):
        while i!=parent[i]:
            parent[i]=parent[parent[i]]
            i=parent[i]
        return i
    painted=[face for material,face in faces if material=="AarisPaint_RoadGT"]
    welded={}
    for face in painted:
        for i,n in face:
            position=vertices[i]
            if position in welded:
                parent[find(i)]=find(welded[position])
            else:
                welded[position]=i
    for face in painted:
        root=find(face[0][0])
        for i,n in face[1:]:
            parent[find(i)]=root
    groups={}
    for face in painted:
        groups.setdefault(find(face[0][0]),[]).append(face)
    return list(groups.values())


def longitudinal_section(vertices,faces,z):
    """Intersect actual triangle edges with an axle plane, not mesh bounds."""
    points=[]
    for face in faces:
        triangle=[vertices[i] for i,n in face]
        for a,b in zip(triangle,triangle[1:]+triangle[:1]):
            if abs(a[2]-z)<1e-10:
                points.append(a)
            if (a[2]-z)*(b[2]-z)<0:
                t=(z-a[2])/(b[2]-a[2])
                points.append(tuple(a[j]+t*(b[j]-a[j]) for j in range(3)))
    return points


def prefab_transforms():
    source=(ASSETS/"AarisRoadGT.prefab").read_text()
    names,transforms={},{}
    for match in re.finditer(r"^--- !u!(\d+) &(\d+)\n(.*?)(?=^--- !u!|\Z)",source,re.M|re.S):
        kind,identifier,body=match.groups()
        if kind=="1":
            names[identifier]=re.search(r"^  m_Name: (.*)$",body,re.M).group(1)
        elif kind=="4":
            game_object=re.search(r"m_GameObject: \{fileID: (\d+)\}",body).group(1)
            values={}
            for field,axes in (("Position","xyz"),("Rotation","xyzw"),("Scale","xyz")):
                row=re.search(r"m_Local"+field+r": \{([^}]+)\}",body).group(1)
                values[field]=tuple(float(re.search(axis+r": ([^,}]+)",row).group(1)) for axis in axes)
            transforms[game_object]=values
    return [(names[identifier],values) for identifier,values in transforms.items()]


def runtime_body_fit():
    # The wheel fit is established before the cosmetic shell fit. Read the
    # actual production scalar so retaining the old 97% target fails here.
    expression=re.search(r"float fit = Mathf\.Clamp\(widthMetres\s*(?:\*\s*([.\d]+)f\s*)?/\s*"
        r"Mathf\.Max\(\.01f, gtShell\.size\.x\),\s*([.\d]+)f,\s*([.\d]+)f\)",WORLD.read_text())
    if expression is None:
        raise AssertionError("Review the GT cosmetic width-fit expression before changing this geometry gate")
    factor,minimum,maximum=expression.groups()
    return float(factor or 1.),float(minimum),float(maximum)


class GTMeshGeometry(unittest.TestCase):
    def test_material_contract_and_main_geometry_budget(self):
        total=0
        for part in PARTS:
            vertices,normals,faces,materials=mesh(part)
            self.assertEqual(tuple(materials),BODY_MATERIALS if part=="body" else
                             ("AarisRoadGT_Chrome","AarisRoadGT_Tyre"))
            self.assertTrue(vertices and normals and faces)
            total+=len(faces)
        self.assertLessEqual(total,30000,"The full GT includes its four wheels")

    def test_prefab_uses_mesh_material_order_for_every_renderer(self):
        # The prefab has explicit material overrides and must follow the
        # imported OBJ submesh order after the active material set changes.
        prefab = (ASSETS / "AarisRoadGT.prefab").read_text()
        blocks = re.findall(r"^  m_Materials:\n((?:  - [^\n]+\n)+)", prefab, re.M)
        actual = [tuple(re.findall(r"guid: ([0-9a-f]{32})", block)) for block in blocks]

        def guid(name):
            source = (ASSETS / "PBRMaterials" / (name + ".mat.meta")).read_text()
            return re.search(r"^guid: ([0-9a-f]{32})$", source, re.M).group(1)

        body = tuple(guid(name) for name in mesh("body")[3])
        wheel = tuple(guid(name) for name in mesh("wheel_fl")[3])
        self.assertCountEqual(actual, [body, wheel, wheel, wheel, wheel])

    def test_triangles_and_imported_normals_are_valid(self):
        for part in PARTS:
            vertices,normals,faces,materials=mesh(part)
            self.assertTrue(all(isfinite(x) for p in vertices+normals for x in p))
            for n in normals:
                self.assertAlmostEqual(sqrt(sum(v*v for v in n)),1.,delta=1e-4)
            for surface,face in faces:
                self.assertEqual(len(face),3)
                self.assertTrue(all(0<=p<len(vertices) and 0<=n<len(normals) for p,n in face))
                a,b,c=[vertices[p] for p,n in face]
                geometric=cross(tuple(b[j]-a[j] for j in range(3)),tuple(c[j]-a[j] for j in range(3)))
                self.assertGreater(sum(v*v for v in geometric),1e-20)
                self.assertGreater(sum(geometric[j]*sum(normals[n][j] for p,n in face) for j in range(3)),0.)

    def test_wheel_envelopes_keep_existing_physics_centers(self):
        for part in PARTS[1:]:
            vertices,normals,faces,materials=mesh(part)
            rear=part.startswith("wheel_r")
            right=part.endswith("r")
            radius=.361 if rear else .343
            inside=.2867 if rear else .2303
            expected=((-inside,.043) if right else (-.043,inside),
                      (-.001-radius,-.001+radius),(-radius,radius))
            for axis,(lo,hi) in enumerate(expected):
                self.assertAlmostEqual(min(p[axis] for p in vertices),lo,delta=1e-6)
                self.assertAlmostEqual(max(p[axis] for p in vertices),hi,delta=1e-6)
            # The hub is genuinely behind the outer rim, not a flat hubcap.
            chrome={p for material,face in faces if material=="AarisRoadGT_Chrome" for p,n in face}
            # Unity's OBJ X conversion makes +source X the left outboard face.
            outward=-1 if right else 1
            middle=[outward*vertices[p][0] for p in chrome if .12<sqrt((vertices[p][1]+.001)**2+vertices[p][2]**2)<.19]
            lip=[outward*vertices[p][0] for p in chrome if .248<sqrt((vertices[p][1]+.001)**2+vertices[p][2]**2)<.262]
            self.assertTrue(middle and lip)
            self.assertGreater(max(lip)-max(middle),.035,"Spokes must dish inward from the actual Unity outside lip")

    def test_spokes_remain_visible_ahead_of_rotors_from_unity_outboard(self):
        # Native prefab evidence: Unity imported FL/RL center offsets are -X,
        # despite their positive OBJ center offsets. Probe the observed side,
        # not an assumed mesh-name convention or a two-sided Blender render.
        for part in PARTS[1:]:
            vertices,normals,faces,materials=mesh(part)
            outward=-1 if part.endswith("r") else 1
            def nearest(y,z):
                distances=[]
                for surface,face in faces:
                    if surface!="AarisRoadGT_Chrome": continue
                    if outward*sum(normals[n][0] for p,n in face)<=0: continue
                    # Reuse the independent barycentric ray helper by mapping
                    # the wheel's axial coordinate to its height coordinate.
                    a,b,c=[vertices[p] for p,n in face]
                    d=(b[2]-c[2])*(a[1]-c[1])+(c[1]-b[1])*(a[2]-c[2])
                    if abs(d)<1e-12: continue
                    u=((b[2]-c[2])*(y-c[1])+(c[1]-b[1])*(z-c[2]))/d
                    v=((c[2]-a[2])*(y-c[1])+(a[1]-c[1])*(z-c[2]))/d
                    if min(u,v,1-u-v)>=-1e-7:
                        distances.append(outward*(u*a[0]+v*b[0]+(1-u-v)*c[0]))
                self.assertTrue(distances,"An outward-facing wheel surface must be visible")
                return max(distances)
            for spoke in range(10):
                angle=2*pi*spoke/10+.12*(.150/.243)
                face=nearest(-.001+.150*cos(angle),.150*sin(angle))
                rotor=nearest(-.001+.150*cos(angle+pi/10),.150*sin(angle+pi/10))
                self.assertGreater(face-rotor,.030,
                    "A flat rotor face must never hide the dished spokes from Unity's actual exterior")

    def test_headlamps_have_real_openings_in_the_painted_skin(self):
        vertices,normals,faces,materials=mesh("body")
        for x in (-.727,-.595,.595,.727):
            paint=heights(vertices,faces,"AarisPaint_RoadGT",x,2.115)
            cavity=heights(vertices,faces,"AarisRoadGT_Black",x,2.115)
            self.assertFalse(any(y>.35 for y in paint),"A lens pasted onto intact paint is not a recess")
            self.assertTrue(cavity and .40<max(cavity)<.65,"The optical opening must have a real dark inner floor")

    def test_bonnet_sheet_and_front_fascia_do_not_revert_to_a_puffy_roll(self):
        vertices,normals,faces,materials=mesh("body")
        # The central upper skin must be a taut sheet, with small crown across
        # its width, instead of the previous 30-42 mm depressed oval bonnet.
        for z in (1.10,1.30,1.50):
            middle=max(heights(vertices,faces,"AarisPaint_RoadGT",0.,z))
            shoulder=max(heights(vertices,faces,"AarisPaint_RoadGT",.30,z))
            self.assertLess(abs(shoulder-middle),.009,"The central bonnet is inflated or deeply dished")
        # A low supercar nose needs one taut longitudinal wedge. A rounded
        # hump or a new S-shaped dip must not hide between the transverse rays.
        rear=max(heights(vertices,faces,"AarisPaint_RoadGT",0.,1.10))
        front=max(heights(vertices,faces,"AarisPaint_RoadGT",0.,2.10))
        self.assertTrue(.15<rear-front<.22,"The bonnet must descend toward the low nose")
        for z in (1.30,1.50,1.70,1.90):
            actual=max(heights(vertices,faces,"AarisPaint_RoadGT",0.,z))
            expected=rear+(front-rear)*(z-1.10)
            self.assertLess(abs(actual-expected),.008,"The bonnet has an inflated or melted longitudinal transition")
        # The nose was lowered 58 mm; the old Y=.52 ray now hits the bonnet
        # with a mostly upward normal. Keep the SAME 120 mm band height and
        # 40 mm maximum retreat, sampling the actual fascia at Y=.34-.46.
        # Test both sides and intermediate heights so a local bulge cannot
        # disappear between the two old endpoint rays.
        swapped=[(x,z,y) for x,y,z in vertices]
        for x in (-.50,-.30,0.,.30,.50):
            profile=[]
            for y in (.34,.36,.38,.40,.42,.44,.46):
                hits=[z for z in heights(swapped,faces,"AarisPaint_RoadGT",x,y) if z>1.68]
                self.assertTrue(hits,"The lowered fascia must retain an actual painted sheet")
                profile.append(max(hits))
            self.assertLess(max(profile)-min(profile),.040,"Front bumper still has an oversized rounded return")

    def test_arch_lips_follow_actual_tyre_edges_without_moving_wheel_inputs(self):
        vertices,normals,faces,materials=mesh("body")
        transforms=prefab_transforms()
        pivots={name:values["Position"] for name,values in transforms if name in PARTS[1:]}
        expected={"wheel_fl":(-.90095,.344,1.27),"wheel_fr":(.90095,.344,1.27),
                  "wheel_rl":(-.95615,.362,-1.43),"wheel_rr":(.95615,.362,-1.43)}
        self.assertEqual(pivots,expected,"Cosmetic arch changes must not move the authored physics inputs")
        for name,values in transforms:
            self.assertEqual(values["Rotation"],(0.,0.,0.,1.))
            self.assertEqual(values["Scale"],(1.,1.,1.))
            if name not in expected:
                self.assertEqual(values["Position"],(0.,0.,0.))

        # Unity's OBJ importer reverses X. Assemble the unchanged prefab wheel
        # geometry first, just as the runtime measures it before detaching it.
        wheel_points={part:[(pivots[part][0]-x,pivots[part][1]+y,pivots[part][2]+z)
                            for x,y,z in mesh(part)[0]] for part in PARTS[1:]}
        full_x=[-p[0] for p in vertices]+[p[0] for points in wheel_points.values() for p in points]
        wheel_scale=2.08/(max(full_x)-min(full_x))
        body_span=max(p[0] for p in vertices)-min(p[0] for p in vertices)
        factor,minimum,maximum=runtime_body_fit()
        body_scale=wheel_scale*max(minimum,min(maximum,2.08*factor/(body_span*wheel_scale)))
        self.assertLess(body_span,max(full_x)-min(full_x),"Painted flares must not change the original wheel-driven footprint")
        components=paint_components(vertices,faces)
        for part in PARTS[1:]:
            pivot=pivots[part]
            source_side=1 if pivot[0]<0 else -1
            outward=-source_side
            wheel_vertices,_,wheel_faces,_=mesh(part)
            rubber={i for material,face in wheel_faces if material=="AarisRoadGT_Tyre" for i,n in face}
            radius=(max(wheel_vertices[i][1] for i in rubber)-min(wheel_vertices[i][1] for i in rubber))/2
            center_y=pivot[1]+(max(wheel_vertices[i][1] for i in rubber)+min(wheel_vertices[i][1] for i in rubber))/2
            outer=max(outward*wheel_points[part][i][0] for i in rubber)*wheel_scale
            arches=[]
            for component in components:
                points=[vertices[i] for face in component for i,n in face]
                low=[min(p[j] for p in points) for j in range(3)]
                high=[max(p[j] for p in points) for j in range(3)]
                if (min(source_side*p[0] for p in points)>.55 and
                    low[2]<pivot[2]-.20 and high[2]>pivot[2]+.20 and
                    high[2]-low[2]<2*radius+.30 and low[1]<center_y+.05 and
                    .02<high[1]-(center_y+radius)<.12):
                    arches.append(component)
            self.assertEqual(len(arches),1,"Locate the actual painted arch return, not mirrors or the whole-body AABB")
            for offset in (-.20,-.10,0.,.10,.20):
                with self.subTest(wheel=part,axle_offset=offset):
                    section=longitudinal_section(vertices,arches[0],pivot[2]+offset)
                    self.assertTrue(section)
                    lip=max(source_side*p[0] for p in section)*body_scale
                    self.assertLessEqual(abs(outer-lip),.008,
                        "The painted arch must remain within 8 mm of the actual tyre edge after production fitting")
                    tyre_top=center_y+sqrt(radius*radius-offset*offset)
                    self.assertGreater(min(p[1] for p in section)-tyre_top,.012)
                    self.assertLess(max(p[1] for p in section)-tyre_top,.110)

    def test_rear_diffuser_is_visible_through_an_actual_painted_aperture(self):
        vertices,normals,faces,materials=mesh("body")
        swapped=[(x,z,y) for x,y,z in vertices]
        for x in (-.50,0.,.50):
            for y in (.23,.27,.31):
                paint=[z for z in heights(swapped,faces,"AarisPaint_RoadGT",x,y) if z< -1.84]
                recess=[z for z in heights(swapped,faces,"AarisRoadGT_Black",x,y) if -2.31<z< -1.84]
                self.assertFalse(paint,"The painted rear skin must not cover the diffuser ramp")
                self.assertTrue(recess,"The open rear diffuser needs a real dark ramp or inner return")


if __name__=="__main__":
    unittest.main()
