#!/usr/bin/env python3
import unittest
from pathlib import Path

SOURCE = (Path(__file__).resolve().parents[2] /
    "Assets/AarisWorld/Scripts/AarisOfflineBRDirector.cs").read_text("utf-8")

class RivalVisualGuard(unittest.TestCase):
    def test_fallback_prefabs_are_mesh_checked(self):
        body=SOURCE.split("internal void ResolveRivalAssets(",1)[1].split(
            "internal static bool HasRenderableRivalPrefab(",1)[0]
        self.assertGreaterEqual(body.count("!HasRenderableRivalPrefab(rivalPrefab)"),3)
        self.assertIn("rivalPrefab = null;",body)

    def test_non_renderable_parts_are_rejected(self):
        body=SOURCE.split("internal static bool HasRenderableRivalPrefab(",1)[1].split(
            "private static AnimationClip LoadRivalClip(",1)[0]
        for required in ("source.activeSelf", "!renderer.enabled",
            "renderer.forceRenderingOff", "!node.gameObject.activeSelf",
            "skinned.sharedMesh.vertexCount > 0",
            "filter.sharedMesh.vertexCount > 0"):
            self.assertIn(required,body)
        self.assertNotIn("Renderer.bounds",body)

    def test_runtime_checks_before_animation(self):
        body=SOURCE.split("private void BuildVisual()",1)[1].split(
            "private void BuildFallbackSilhouette()",1)[0]
        validation = "TryGetRivalRenderers(visual, out Renderer[] renderers)"
        self.assertIn(validation,body)
        self.assertIn("Destroy(visual);",body)
        self.assertLess(body.index(validation), body.index("detailedRenderers = renderers;"))
        self.assertLess(body.index("detailedRenderers = renderers;"),
                        body.index("RememberRendererDefaults();"))
        self.assertLess(body.index("RememberRendererDefaults();"), body.index("TryFitHumanoidModel("))
        self.assertNotIn("CacheDetailedRenderers()", body)
        self.assertNotIn("GetComponentsInChildren<Renderer>", body)
        check = SOURCE.split("internal static bool TryGetRivalRenderers(", 1)[1].split(
            "internal void PrepareImportedRival(", 1)[0]
        self.assertEqual(check.count("GetComponentsInChildren<Renderer>(true)"), 1)
        fallback=SOURCE.split("private void BuildFallbackSilhouette()",1)[1].split(
            "private static bool TryFitHumanoidModel(",1)[0]
        self.assertIn("BuildDistantVisual();", fallback)
        self.assertIn("visualRoot = farVisualRoot;", fallback)
        self.assertIn("farVisualRoot = null;", fallback)
        distant = SOURCE.split("private void BuildDistantVisual()",1)[1].split(
            "private void BuildFallbackSilhouette()",1)[0]
        self.assertIn("typeof(MeshFilter), typeof(MeshRenderer)", distant)
        self.assertIn("DistantRivalMesh()", distant)
        self.assertNotIn("CreatePrimitive", distant + fallback)
        self.assertNotIn("AddComponent<", distant + fallback)
        self.assertNotIn("typeof(Collider)", distant + fallback)

if __name__ == "__main__":
    unittest.main()
