import re
import unittest
from pathlib import Path
SRC=(Path(__file__).resolve().parents[2]/"Assets/AarisWorld/Scripts/AarisThirdPersonPlayer.cs").read_text()
def safe(length, hit):
    wall_gap = 0.08
    if hit is None or hit > length + wall_gap:
        return length
    return max(0, min(length, hit - wall_gap))
class CameraCollision(unittest.TestCase):
 def test_hip_reticle_clears_the_raised_hand_at_25_metres(self):
  def number(key):
   return float(re.search(r"\b"+key+r" = ([.0-9]+)f[,;]",SRC).group(1))
  distance=number("followDistance")
  hip=number("HipShoulderOffset")
  # The visible raised hand reaches about 0.40 m from the player centre.
  # Allow a 0.30 m half-width for the rival at the 25 m approach mark.
  self.assertGreater((hip-.40)/distance, .30/(distance+25))
  self.assertLessEqual(hip,number("AdsShoulderOffset"))
  self.assertIn("Vector3 aimReference = shoulder +",SRC)
  self.assertIn("Vector3 wanted = shoulder -",SRC)
 def test_close_wall_no_overshoot(self):
  for hit in [0,.02,.06,.08,.1,.2,.5,1.5,2.5]:
   d=safe(2.5,hit);self.assertTrue(0<=d<=hit)
  self.assertEqual(safe(2.5,.02),0)
  self.assertAlmostEqual(safe(2.5,.2),.12)
 def test_point_inside_the_wall_gap_is_held_at_the_padding_boundary(self):
  hit = 1.6
  for proposed in (1.52, 1.55, 1.59, 1.61):
   self.assertAlmostEqual(safe(proposed, hit), 1.52)
  self.assertAlmostEqual(safe(1.4, hit), 1.4)
 def test_source_and_no_extra_physics(self):
  method=SRC.split("private Vector3 ObstructionSafe(",1)[1].split("private void UpdatePlayerNearClipVisibility(",1)[0]
  self.assertIn("const float wallGap = 0.08f;", method)
  self.assertIn("length + wallGap, WorldMask", method)
  self.assertIn("Mathf.Clamp(hit.distance - wallGap, 0f, length)", method)
  self.assertEqual(method.count("Physics.SphereCast("), 1)
  self.assertNotIn("Mathf.Max(0.12f",method)
  camera=SRC.split("private void PlaceCamera(bool instant)",1)[1].split("private void LateUpdate()",1)[0]
  self.assertIn("next = ObstructionSafe(pivot, next);",camera)
  self.assertLess(camera.index("Vector3.SmoothDamp("),
                  camera.index("next = ObstructionSafe(pivot, next);"))
  self.assertIn("if ((next - preCollision).sqrMagnitude > 0.00000001f)",camera)
  self.assertIn("cameraVelocity = Vector3.zero;",camera)
  self.assertEqual(camera.count("ObstructionSafe("),1)
 def test_magnified_scope_clears_the_near_shoulder_at_one_metre(self):
  culling=SRC.split("private void UpdatePlayerNearClipVisibility(",1)[1].split("internal void RestorePlayerCameraVisibility()",1)[0]
  # Lens FOV alone does not identify an optic: camera zoom can be customized.
  # Magnified ADS is owned by the live inventory and its actual scope tier.
  predicate=culling.split("bool magnifiedAds =",1)[1].split(";",1)[0]
  self.assertIn("weaponInventory != null",predicate)
  self.assertIn("weaponInventory.Aiming",predicate)
  self.assertIn("weaponInventory.ActiveScopePower >= 2",predicate)
  self.assertNotIn("weaponAimFov",predicate)
  self.assertIn("magnifiedAds ? 1.15f : 0.85f",culling)
  self.assertIn("magnifiedAds ? 1.35f : 1.25f",culling)
  self.assertIn("playerVisualsHiddenForCamera ? restoreDistance : hideDistance",culling)
if __name__=="__main__":unittest.main()
