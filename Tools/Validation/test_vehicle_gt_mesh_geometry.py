"""Read actual GT OBJ geometry: optical openings, wheel fit and mobile cost."""
from functools import lru_cache
from math import isfinite, sqrt, sin, cos, pi
from pathlib import Path
import unittest

ROOT=Path(__file__).resolve().parents[2]
ASSETS=ROOT/"Assets/Resources/AarisVehicles/PremiumRoadGT"
PARTS=("body","wheel_fl","wheel_fr","wheel_rl","wheel_rr")
BODY_MATERIALS=("AarisRoadGT_Black","AarisPaint_RoadGT","AarisRoadGT_Accent",
    "AarisRoadGT_Glass","AarisRoadGT_Chrome","AarisRoadGT_Steel","AarisRoadGT_RedLens",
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
        # This is a ray measurement of the painted metal, not its AABB. A
        # 120 mm tall fascia band must not retreat 0.10-0.13 m into the bonnet.
        swapped=[(x,z,y) for x,y,z in vertices]
        for x in (0.,.30,.50):
            lower=[z for z in heights(swapped,faces,"AarisPaint_RoadGT",x,.40) if z>1.68]
            upper=[z for z in heights(swapped,faces,"AarisPaint_RoadGT",x,.52) if z>1.68]
            self.assertTrue(lower and upper)
            self.assertLess(abs(max(lower)-max(upper)),.040,"Front bumper still has an oversized rounded return")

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
