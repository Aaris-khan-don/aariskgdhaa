"""Regression checks for native lookups on unordered ground hits."""

from pathlib import Path
import unittest


SCRIPTS = Path(__file__).resolve().parents[2] / "Assets/AarisWorld/Scripts"


def method(file, start, end):
    source = (SCRIPTS / file).read_text(encoding="utf-8")
    return source.split(start, 1)[1].split(end, 1)[0]


class GroundReceiverCost(unittest.TestCase):
    def test_contact_resolves_only_plausible_receivers_once(self):
        probe = method("AarisSubjectContacts.cs", "private void Probe(",
                       "private void LateUpdate(")
        compact = "".join(probe.split())
        self.assertIn("if(count>=hits.Length)return;", compact)
        self.assertEqual(compact.count("h.collider"), 1)
        resolve = compact.index("surface=h.collider")
        for gate in ("h.normal.y<.72f", "h.distance>=nearest",
                     "Mathf.Abs(p.y-h.point.y)>e.clearance"):
            self.assertLess(compact.index(gate), resolve)
        accept = compact.index("nearest=h.distance")
        for gate in ("surface==null", "surfaceisCharacterController",
                     "surface.attachedRigidbody!=null", "surface.transform.IsChildOf(e.root)"):
            self.assertLess(resolve, compact.index(gate))
            self.assertLess(compact.index(gate), accept)

    def test_crate_rejects_losing_hits_before_ancestry(self):
        snap = method("AarisDeathCrateWorld.cs", "private Vector3 SnapToStationaryGround(",
                      "private static bool HasActorCapsule(")
        resolve = snap.index("hit.collider")
        for gate in ("hit.normal.y <= 0.45f", "hit.point.y > position.y + 0.35f",
                     "hit.point.y <= bestSupportY"):
            self.assertLess(snap.index(gate), resolve)
        accept = snap.index("bestSupportY = hit.point.y")
        for gate in ("surface == null", "surface.attachedRigidbody != null",
                     "HasActorCapsule(surface.transform)"):
            self.assertLess(resolve, snap.index(gate))
            self.assertLess(snap.index(gate), accept)


if __name__ == "__main__":
    unittest.main()
