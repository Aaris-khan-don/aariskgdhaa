"""Native Android APK must package every authored Unity additive detail scene.

Source contracts plus serialized EditorBuildSettings inspection. Unity Editor and
device verification are separate gates, not implied by these assertions.
"""
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[2]
CODE = (ROOT / "Assets/AarisWorld/Editor/AarisExplorerBuild.cs").read_text()
BUILDER = (ROOT / "Assets/AarisWorld/Editor/AarisCodespaceAndroidBuild.cs").read_text()
SHELL = (ROOT / "Tools/Codespaces/android_apk.sh").read_text()
SETTINGS = (ROOT / "ProjectSettings/EditorBuildSettings.asset").read_text()
LAUNCH = "Assets/AarisWorld/Scenes/AarisMatchLoading.unity"
LAUNCH_SCRIPT = ROOT / "Assets/AarisWorld/Scripts/AarisMatchLoading.cs"


class AndroidNativeChunkBuildManifestTests(unittest.TestCase):
    def test_player_starts_in_launcher_before_the_world_and_all_detail_cells(self):
        paths = re.findall(r"(?m)^\s*- enabled: 1\s*\n\s+path: (Assets/[^\n]+\.unity)\s*$", SETTINGS)
        self.assertGreaterEqual(len(paths), 3)
        self.assertEqual(paths[0], LAUNCH)
        self.assertEqual(paths[1],
                         "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity")
        self.assertEqual(paths[2],
                         "Assets/AarisWorld/Scenes/Chunks/Aaris_ForestLookout_Detail.unity")
        self.assertEqual(len(paths), len(set(paths)))
        self.assertTrue(all((ROOT / p).is_file() for p in paths))
        for p in paths[3:]:
            self.assertRegex(p, r"^Assets/AarisWorld/Scenes/Chunks/Aaris_District_\w+_Detail\.unity$")

    def test_common_build_config_preserves_native_scene_manifest(self):
        self.assertIn("internal static string[] VerifiedBuildScenes()", CODE)
        self.assertIn('paths[0] != AarisMatchLoading.LaunchScenePath', CODE)
        self.assertIn('paths[1] != ScenePath', CODE)
        self.assertIn('paths[2] != forest', CODE)
        self.assertIn("paths.Distinct(StringComparer.Ordinal).Count()", CODE)
        self.assertIn("EditorBuildSettings.scenes.Length == 0", CODE)
        self.assertIn("if (EditorBuildSettings.scenes == null ||", CODE)
        self.assertIn("scenes = VerifiedBuildScenes()", CODE)
        self.assertIn("!options.scenes.SequenceEqual(VerifiedBuildScenes()", CODE)
        self.assertIn("ANDROID_ADDITIVE_SCENE_MANIFEST_NOT_INCLUDED", CODE)
        self.assertNotIn("scenes = new[] { ScenePath }, locationPathName", CODE)

    def test_launch_scene_only_serializes_the_loader_and_uses_the_async_queue(self):
        scene = (ROOT / LAUNCH).read_text()
        guid = re.search(r"(?m)^guid: ([0-9a-f]{32})$", LAUNCH_SCRIPT.with_suffix(".cs.meta").read_text())[1]
        self.assertEqual(re.findall(r"guid: ([0-9a-f]{32})", scene), [guid])
        self.assertEqual(re.findall(r"(?m)^--- !u!(\d+) ", scene),
                         ["1", "4", "114", "1660057539"])
        code = LAUNCH_SCRIPT.read_text()
        # The retained lobby prepares shared assets before handing the world
        # request to a separate method. Preserve the original first-frame,
        # async scene queue and build-index contracts across that refactor.
        def body(name):
            match = re.search(
                r"(?m)^(?P<indent>[ \t]+)private[ \t]+(?:IEnumerator|void)[ \t]+"
                + re.escape(name) + r"\(\)\s*\{(?P<body>[\s\S]*?)^(?P=indent)\}", code)
            self.assertIsNotNone(match, "Missing launcher lifecycle method: " + name)
            return match["body"]

        prepare = body("PrepareLobbyAndWorld")
        load = body("BeginWorldLoad")
        self.assertLess(prepare.index("yield return null;"), prepare.index("BeginWorldLoad();"))
        self.assertLess(prepare.index("yield return PrepareAircraft();"), prepare.index("BeginWorldLoad();"))
        self.assertIn("SceneUtility.GetBuildIndexByScenePath(WorldScenePath)", load)
        self.assertIn("SceneManager.LoadSceneAsync(index, LoadSceneMode.Single)", load)
        self.assertNotIn("allowSceneActivation", code)
        # Async resource preparation belongs in the lobby; a synchronous
        # Resource/scene load would reintroduce the blocked preparation frame.
        self.assertNotRegex(code, r"\bResources\.Load(?:All)?(?:<[^>]+>)?\s*\(")
        self.assertNotRegex(code, r"\bSceneManager\.LoadScene\s*\(")

    def test_codespace_native_build_and_apk_archive_match_manifest(self):
        self.assertIn("var enabled = AarisExplorerBuild.VerifiedBuildScenes();", BUILDER)
        self.assertIn("evidence.sceneCount = enabled.Length;", BUILDER)
        self.assertIn("scenes = enabled,", BUILDER)
        self.assertNotIn("enabled.Length != 1", BUILDER)
        self.assertIn("included=re.findall(", SHELL)
        self.assertIn('d["sceneCount"]==len(included)', SHELL)
        self.assertIn("enabled[0] != AarisMatchLoading.LaunchScenePath", BUILDER)
        self.assertIn("enabled[1] != MainScene", BUILDER)
        self.assertIn("assert included[:3]==[", SHELL)
        self.assertLess(SHELL.index('        "Assets/AarisWorld/Scenes/AarisMatchLoading.unity",'),
                        SHELL.index('        "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity",'))
        self.assertIn("assert all(pathlib.Path(path).is_file() for path in included)", SHELL)
        self.assertNotIn('d["sceneCount"]==1', SHELL)
        self.assertNotIn("git worktree add", SHELL)

    def test_no_quality_degradation_during_native_build(self):
        for forbidden in ("QualitySettings.shadowDistance =",
                          "UniversalRenderPipelineAsset.renderScale",
                          "TerrainData.SetHeights", "treeDistance =",
                          "Screen.SetResolution("):
            self.assertNotIn(forbidden, CODE)


if __name__ == "__main__":
    unittest.main(verbosity=2)
