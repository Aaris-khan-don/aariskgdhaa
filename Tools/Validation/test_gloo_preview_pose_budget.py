#!/usr/bin/env python3
"""Source-level admission regression, not Unity/Android profiling."""
from collections import Counter
from pathlib import Path
import unittest

S = (Path(__file__).resolve().parents[2] /
     "Assets/AarisWorld/Scripts/AarisOfflineGlooWall.cs").read_text(encoding="utf-8")
def part(a,b): return S.split(a,1)[1].split(b,1)[0]

class GlooPreviewPoseBudget(unittest.TestCase):
    def test_closed_ice_shell_and_side_uvs(self):
        path = Path(__file__).resolve().parents[2] / "Assets/Resources/AarisCombat/GlooWall.obj"
        edges, vertices, uv = Counter(), [None], [None]
        sides = Counter()
        for line in path.read_text(encoding="utf-8").splitlines():
            if line.startswith("v "):
                vertices.append(tuple(map(float, line.split()[1:])))
            elif line.startswith("vt "):
                uv.append(tuple(map(float, line.split()[1:])))
            elif line.startswith("f "):
                face = [tuple(map(int, item.split("/")[:2])) for item in line.split()[1:]]
                self.assertEqual(len(face), 3)
                xyz = [vertices[v] for v, t in face]
                for a, b in zip(xyz, xyz[1:] + xyz[:1]):
                    edges[a, b] += 1
                # End strips bridge the front/back sheets. Each triangle
                # must face outwards and have a nonzero texture footprint.
                if all(t >= len(vertices) for v, t in face):
                    (x, y, z), (_, y1, z1), (_, y2, z2) = xyz
                    nx = (y1 - y) * (z2 - z) - (z1 - z) * (y2 - y)
                    self.assertGreater(x * nx, 0)
                    (a, b), (c, d), (e, f) = [uv[t] for v, t in face]
                    self.assertGreater(abs((c-a)*(f-b) - (d-b)*(e-a)), 1e-8)
                    sides[x > 0] += 1
        self.assertEqual(sides, {False: 14, True: 14})
        for (a, b), uses in edges.items():
            self.assertEqual((uses, edges[b, a]), (1, 1), (a, b))

    def test_crossing_and_fire_confirmation(self):
        share = part("private static bool CanShareFootprint", "private bool TryFindFootprintSupport")
        self.assertIn("other.attachedRigidbody == null", share)
        self.assertIn("AarisGlooWallHealth", share)
        self.assertIn("HasTreeAncestry", share)
        for start, end in (("private float FindOpenDistance", "private bool TryFindSupport"),
                           ("private bool TryFindSupport", "private bool HasCoverClearance"),
                           ("private bool HasCoverClearance", "private void OnApplicationPause")):
            self.assertIn("CanShareFootprint(", part(start, end))
        hud = (Path(__file__).resolve().parents[2] /
               "Assets/AarisWorld/Scripts/AarisBattleHUD.cs").read_text(encoding="utf-8")
        fire = hud.split("case Action.Fire:", 1)[1].split("case Action.Jump:", 1)[0]
        self.assertLess(fire.index("wall.Aiming"), fire.index("wall.ReleaseFromTouch();"))
        release = part("internal void ReleaseFromTouch()", "public void ReleaseAndDeploy()")
        self.assertIn("releaseAfterLook = true;", release)
        self.assertIn("else ReleaseAndDeploy();", release)
        self.assertIn("if (releaseAfterLook) { ReleaseAndDeploy(); return; }", S)
        self.assertLess(fire.index("break;"), fire.index("actions.SetTouchFireHeld(true);"))

    def test_pose_cache_is_short_and_uses_camera_and_player(self):
        body = part("private void UpdatePlacement()", "private float FindOpenDistance(")
        for token in ("PreviewPhysicsMaxAgeSeconds = 0.08f",
                      "Time.unscaledTime", "now < nextPreviewPhysicsRefresh",
                      "player == previewPlayerPosition", "cameraPosition == previewCameraPosition",
                      "look == previewLook", "ghost.activeSelf", "previewPoseCached = true;",
                      "nextPreviewPhysicsRefresh = now + PreviewPhysicsMaxAgeSeconds"):
            self.assertIn(token, S)
        self.assertLess(body.index("if (previewPoseCached &&"),
                        body.index("CompleteRayHits(cameraPosition,"))
    def test_collision_and_visuals_remain_with_full_footprint_support(self):
        body = part("private void UpdatePlacement()", "private float FindOpenDistance(")
        for token in ("FindOpenDistance(player, ahead, desired)",
                      "TryFindSupport(proposedPoint, player.y, out float centerY)",
                      "TryFindFootprintSupport(centerY, out float bottom, out float top)",
                      "for (int corner = 0; corner < 4; corner++)",
                      "center.z + ((corner & 2) == 0 ? -half.z : half.z)",
                      "if (top - bottom > MaximumSupportStep) return false;",
                      "placementValid = HasCoverClearance(top);",
                      "ghost.transform.SetPositionAndRotation(proposedPoint, proposedRotation);",
                      "ghostTintValid != placementValid", "forwardHits, out cameraHitResults"):
            self.assertIn(token,body)
        self.assertIn("Collider[] overlaps = new Collider[128]", S)
        clearance = part("private bool HasCoverClearance", "private void OnApplicationPause")
        self.assertIn("AarisPhysicsHitBuffer.OverlapBox(center, halfSize, proposedRotation,", clearance)
        self.assertIn("groundAndCoverMask, ref overlaps, 256, out Collider[] nearby", clearance)
        self.assertIn("System.Array.Clear(overlaps, 0, Mathf.Min(count, overlaps.Length))", clearance)
        self.assertIn("Collider other = nearby[i];", clearance)

    def test_ray_prefilters_skip_unused_collider_queries(self):
        for segment, early in (
            (part("int cameraHits = CompleteRayHits", "Vector3 right = Vector3.Cross"), "hit.distance >= nearestGround"),
            (part("private float FindOpenDistance", "private bool TryFindSupport"), "stop >= nearest"),
            (part("private bool SampleSupport", "private bool HasCoverClearance"), "hit.point.y <= height"),
        ):
            self.assertLess(segment.index(early), segment.index("= hit.collider;"))
            self.assertLess(segment.index("hit.normal.y"), segment.index("= hit.collider;"))
            self.assertEqual(segment.count("hit.collider"), 1)
    def test_release_always_fresh_before_spending_wall(self):
        release=part("public void ReleaseAndDeploy()", "private int CompleteRayHits(")
        self.assertLess(release.index("previewPoseCached = false;"),release.index("UpdatePlacement();"))
        self.assertLess(release.index("UpdatePlacement();"),release.index("bool allowed = CanUse && placementValid"))
        self.assertLess(release.index("bool allowed ="),release.index("carriedWalls--;"))
        self.assertIn("root.AddComponent<AarisGlooWallHealth>()",release)
    def test_new_aim_and_cancel_invalidate_cache(self):
        begin=part("public void BeginAim()", "public void CancelAim()")
        cancel=part("public void CancelAim()", "public void ReleaseAndDeploy()")
        body=part("private void UpdatePlacement()", "private float FindOpenDistance(")
        self.assertLess(begin.index("previewPoseCached = false;"),begin.index("UpdatePlacement();"))
        self.assertIn("previewPoseCached = false;",cancel)
        self.assertIn("previewPoseCached = false;",body)
    def test_continuous_aim_input_still_updates_and_revalidates(self):
        update=part("private void Update()", "public void AddWalls(")
        self.assertIn("if (!aiming) return;",update)
        self.assertIn("if (!CanUse) { CancelAim(); return; }",update)
        self.assertIn("UpdatePlacement();",update)
        placement=part("private void UpdatePlacement()", "private float FindOpenDistance(")
        for token in ("previewPlayerPosition = player;", "previewCameraPosition = cameraPosition;",
                      "previewLook = look;","ghost.activeSelf"):
            self.assertIn(token,placement)
if __name__=="__main__": unittest.main(verbosity=2)
