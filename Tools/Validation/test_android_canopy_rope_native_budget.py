#!/usr/bin/env python3
"""Parachute first-use native work: source contract, not actual Android timing."""
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[2]
S = (ROOT / "Assets/AarisWorld/Scripts/AarisOfflineDropVisuals.cs").read_text()
DROP = (ROOT / "Assets/AarisWorld/Scripts/AarisOfflineDrop.cs").read_text()

def section(start, end):
    return S.split(start, 1)[1].split(end, 1)[0]

class CanopyNativeBudget(unittest.TestCase):
    def test_original_builtin_cylinder_geometry_is_reused(self):
        helper = section("private static Mesh EnsureCanopyCordMesh()", "private static void GetCordPose(")
        self.assertIn("GameObject.CreatePrimitive(PrimitiveType.Cylinder)", helper)
        self.assertIn("prototype.SetActive(false);", helper)
        self.assertIn("prototype.GetComponent<MeshFilter>().sharedMesh", helper)
        self.assertIn("if (cachedCanopyCordMesh != null) return cachedCanopyCordMesh;", helper)
        self.assertIn("UnityEngine.Object.Destroy(prototype);", helper)
    def test_every_legacy_rig_station_keeps_its_original_pose_and_diameter(self):
        pose = section("private static void GetCordPose(", "private static Mesh EnsureCombinedCanopyCords(")
        self.assertIn("FrontCordCount = 9, RearCordCount = 5;", S)
        self.assertIn("bool rear = index >= FrontCordCount;", pose)
        self.assertIn("rear ? (index - FrontCordCount) * 2 : index", pose)
        self.assertIn("Mathf.Lerp(-0.91f, 0.91f, station / 8f)", pose)
        self.assertIn("CanopyPoint(s, rear ? 0.88f : 0.13f)", pose)
        self.assertIn("new Vector3(s < 0f ? -0.23f : 0.23f, 1.55f, 0.12f)", pose)
        self.assertIn("if (rear) harness += Vector3.back * 0.2f;", pose)
        self.assertIn("float diameter = rear ? 0.009f : 0.011f;", pose)
        self.assertIn("Vector3 offset = harness - edge;", pose)
        self.assertIn("(edge + harness) * 0.5f", pose)
        self.assertIn("Quaternion.FromToRotation(Vector3.up, offset)", pose)
        self.assertIn("new Vector3(diameter, offset.magnitude * 0.5f, diameter)", pose)

    def test_combines_full_geometry_in_one_submesh_with_the_original_renderer_fallback(self):
        batch = section("private static Mesh EnsureCombinedCanopyCords()", "private static void AddCanopyCords(")
        place = section("private static void AddCanopyCords(", "private static Mesh BuildPropellerMesh(")
        self.assertIn("new CombineInstance[FrontCordCount + RearCordCount]", batch)
        self.assertIn("parts[i].mesh = cylinder", batch)
        self.assertIn("parts[i].transform = Matrix4x4.TRS(center, rotation, scale)", batch)
        self.assertIn("!cylinder.isReadable || cylinder.subMeshCount != 1", batch)
        self.assertIn("batch.CombineMeshes(parts, true, true)", batch)
        self.assertIn("batch.subMeshCount == 1", batch)
        self.assertIn("batch.GetIndexCount(0) == cylinder.GetIndexCount(0) * (uint)parts.Length", batch)
        self.assertIn("batch.UploadMeshData(true)", batch)
        self.assertIn("DisposeVisualObject(batch)", batch)
        self.assertIn("int count = combined != null ? 1 : FrontCordCount + RearCordCount", place)
        self.assertIn("combined != null ? combined : EnsureCanopyCordMesh()", place)
        self.assertIn("GetCordPose(i, out Vector3 center, out Quaternion rotation, out Vector3 scale)", batch)
        self.assertIn("GetCordPose(i, out Vector3 center, out Quaternion rotation, out Vector3 scale)", place)
        self.assertIn("line.transform.SetLocalPositionAndRotation(center, rotation)", place)
        self.assertIn("line.transform.localScale = scale", place)
        self.assertIn("line.GetComponent<MeshRenderer>().sharedMaterial = paint", place)
        self.assertNotIn("Collider", place)

    def test_identical_four_canopy_colors_prewarmed_after_aircraft(self):
        pre = section("internal static IEnumerator PrewarmCanopyPrefab()", "#endif")
        for expected in (
            "Paint(ref canopyBlue, new Color(0.05f, 0.23f, 0.39f));",
            "Paint(ref canopyWhite, new Color(0.91f, 0.91f, 0.83f));",
            "Paint(ref canopyOrange, new Color(0.97f, 0.45f, 0.13f));",
            "Paint(ref rope, new Color(0.09f, 0.12f, 0.15f));",
            "EnsureCombinedCanopyCords();"):
            self.assertIn(expected, pre)
        self.assertGreaterEqual(pre.count("yield return null;"), 6)
        self.assertIn("request.priority = -1;", pre)
        self.assertIn("yield return request;", pre)
        self.assertLess(pre.index("yield return request;"), pre.index("Paint(ref canopyBlue"))
        self.assertNotIn("new Material(", pre)
        self.assertNotIn("new GameObject(", pre)
    def test_open_logic_unchanged_and_original_mesh_fallback_kept(self):
        art = section("internal static GameObject CreateElongatedCanopy(", "private static Vector3 CanopyPoint(")
        for original in (
            "prewarmedCanopyPrefab != null",
            'Resources.Load<GameObject>("AarisDrop/ElongatedParachute")',
            "var model = UnityEngine.Object.Instantiate(imported, rig, false);",
            'model.name = "LocalCanopyArt";',
            'else\n            {\n                Material[] paints',
            "AddCanopyCords(rig, cords);"):
            self.assertIn(original, art)
        self.assertIn("canopy = AarisOfflineDropVisuals.CreateElongatedCanopy(transform);", DROP)
    def test_static_state_resets_without_touching_saved_assets(self):
        reset = section("private static void ResetCanopyPrewarm()", "internal static IEnumerator PrewarmAircraftFinishes()")
        for token in ("prewarmedCanopyPrefab = null;",
                      "canopyVisualsPrewarmed = false;",
                      "cachedCanopyCordMesh = null;",
                      "aircraftFinishCache.Clear();"):
            self.assertIn(token, reset)
        self.assertIn("if (canopyVisualsPrewarmed) yield break;", S)
        release = section("private static void ReleaseCanopyCordBatch()", "#if UNITY_ANDROID")
        self.assertIn("DisposeVisualObject(combinedCanopyCords)", release)
        self.assertNotIn("DisposeVisualObject(cachedCanopyCordMesh)", release)
        self.assertIn("cordCombineUnavailable = false;", release)

if __name__ == "__main__":
    unittest.main(verbosity=2)
