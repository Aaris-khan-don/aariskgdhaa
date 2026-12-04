"""Geometry checks for dished wheels, hand-sized controls and continuous pipes."""
import importlib.util
import unittest
from collections import Counter
from math import sqrt
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SPEC = importlib.util.spec_from_file_location("road_bike_geometry", ROOT / "Tools/Art/generate_road_bike.py")
BIKE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(BIKE)


def reset():
    BIKE.verts.clear()
    BIKE.normals.clear()
    BIKE.faces.clear()


def length(v):
    return sqrt(sum(q*q for q in v))


class MechanicalGeometry(unittest.TestCase):
    def setUp(self):
        reset()

    def test_airbox_covers_face_outward_on_both_sides(self):
        BIKE.side_covers()
        for side in (-1, 1):
            triangles = [tri for tri in BIKE.faces["Paint"]
                         if all(side * BIKE.verts[i-1][0] > 0 for i in tri)]
            self.assertEqual(len(triangles), 6)
            for tri in triangles:
                self.assertTrue(all(side * BIKE.normals[i-1][0] > 0 for i in tri))

    def test_cast_spokes_are_closed_outward_solids_with_real_dish(self):
        for side in (-1, 1):
            reset()
            BIKE.cast_spoke(.735, .31, side)
            volume, edges = 0., Counter()
            for a, b, c in BIKE.faces["Rim"]:
                p = [BIKE.verts[i-1] for i in (a, b, c)]
                cross = BIKE.cross(p[1], p[2])
                volume += sum(p[0][j]*cross[j] for j in range(3))/6
                for v, w in ((p[0],p[1]),(p[1],p[2]),(p[2],p[0])):
                    edges[(v,w)] += 1
            self.assertGreater(volume, 0., "Back-face culling must expose the outside of both wheel sides")
            for (a,b), count in edges.items():
                self.assertEqual(count, edges[(b,a)], "Every edge must close with opposite winding")
            lateral = [abs(p[0]) for p in BIKE.verts]
            self.assertGreater(max(lateral)-min(lateral), .025, "Hub and rim must occupy different lateral planes")

    def test_swept_header_frames_do_not_twist_at_vertical_bends(self):
        # Cross the guide-axis threshold used by a naive per-ring basis.
        path = ((0,0,0),(0,.09,.055),(0,.20,.080),(0,.32,.085),(0,.42,.070))
        BIKE.curved_pipe("Rim",path,.019,8)
        sides = [tuple((BIKE.verts[i*8][j]-p[j])/.019 for j in range(3)) for i,p in enumerate(path)]
        for a,b in zip(sides,sides[1:]):
            self.assertGreater(sum(a[j]*b[j] for j in range(3)), .9,
                "A connected header cannot acquire a quarter-turn crease between adjacent rings")

    def test_headlamp_exposes_a_recessed_bowl_around_its_projector(self):
        BIKE.headlamp()

        def front_hit(x, y):
            hits = []
            for material, faces in BIKE.faces.items():
                for face in faces:
                    a,b,c = [BIKE.verts[i-1] for i in face]
                    d = (b[1]-c[1])*(a[0]-c[0]) + (c[0]-b[0])*(a[1]-c[1])
                    if abs(d) < 1e-12:
                        continue
                    u = ((b[1]-c[1])*(x-c[0])+(c[0]-b[0])*(y-c[1]))/d
                    v = ((c[1]-a[1])*(x-c[0])+(a[0]-c[0])*(y-c[1]))/d
                    if min(u,v,1-u-v) < -1e-7:
                        continue
                    normal = BIKE.cross(tuple(b[i]-a[i] for i in range(3)),
                                        tuple(c[i]-a[i] for i in range(3)))
                    if normal[2] > 0:
                        hits.append((u*a[2]+v*b[2]+(1-u-v)*c[2], material))
            self.assertTrue(hits, "A front ray must hit visible outward-facing geometry")
            return max(hits)

        lip,lip_material = front_hit(.103,.968)
        bowl,bowl_material = front_hit(.070,.968)
        projector,projector_material = front_hit(0,.968)
        self.assertEqual((lip_material,bowl_material,projector_material),
                         ("Rim","Rim","Headlamp"))
        self.assertGreater(lip-bowl,.030,
            "The polished bowl must be visibly recessed rather than sealed by an opaque disc")
        self.assertGreater(lip-projector,.010,
            "The projector must sit inside the housing, not on its outer face")
        projected_optic_area = 0.
        for face in BIKE.faces["Headlamp"]:
            a,b,c = [BIKE.verts[i-1] for i in face]
            normal = BIKE.cross(tuple(b[i]-a[i] for i in range(3)),
                                tuple(c[i]-a[i] for i in range(3)))
            projected_optic_area += max(normal[2],0)*.5
        self.assertLess(projected_optic_area, .005,
            "The existing opaque lens slot must leave most of the reflector visible")

    def test_visible_controls_use_real_hand_scale(self):
        BIKE.build()

        def section(material, x, a, b):
            axis = BIKE.unit(tuple(b[j]-a[j] for j in range(3)))
            radii = []
            for face in BIKE.faces[material]:
                p = [BIKE.verts[i-1] for i in face]
                for first,last in ((p[0],p[1]),(p[1],p[2]),(p[2],p[0])):
                    if (first[0]-x)*(last[0]-x) > 0 or abs(last[0]-first[0]) < 1e-10:
                        continue
                    t = (x-first[0])/(last[0]-first[0])
                    q = tuple(first[j]+t*(last[j]-first[j]) for j in range(3))
                    if not (1.0 < q[1] < 1.13 and .30 < q[2] < .46):
                        continue
                    delta = tuple(q[j]-a[j] for j in range(3))
                    along = sum(delta[j]*axis[j] for j in range(3))
                    radii.append(length(tuple(delta[j]-along*axis[j] for j in range(3))))
            self.assertTrue(radii, "The control must contain actual visible geometry")
            return max(radii)

        shaft = section("Engine",.20,(.105,1.035,.435),(.27,1.08,.37))
        grip = section("Seat",.375,(.32,1.08,.35),(.43,1.08,.32))
        self.assertTrue(.0095 <= shaft <= .012, "Shaft diameter must remain around 22 mm")
        self.assertTrue(.014 <= grip <= .018, "Grip diameter must remain around 32 mm")

    def test_distant_mesh_preserves_envelope_and_reduces_cost(self):
        def measure(build):
            reset()
            build()
            return (sum(map(len, BIKE.faces.values())), set(BIKE.faces),
                    [(min(p[i] for p in BIKE.verts), max(p[i] for p in BIKE.verts)) for i in range(3)])
        close_count,close_surfaces,close_bounds = measure(BIKE.build)
        far_count,far_surfaces,far_bounds = measure(BIKE.build_far)
        self.assertLessEqual(close_count, 8500)
        self.assertLessEqual(far_count, 2400)
        self.assertLess(far_count, close_count*.30)
        self.assertEqual(len(close_surfaces), 8)
        self.assertEqual(far_surfaces, {"Paint","Tyre","Rim","Engine"})
        for close,far in zip(close_bounds,far_bounds):
            for a,b in zip(close,far):
                self.assertAlmostEqual(a,b,delta=.025,
                    msg="The reduced mesh cannot pop to a differently sized bike")


if __name__ == "__main__":
    unittest.main()
