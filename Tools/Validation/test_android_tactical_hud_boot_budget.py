#!/usr/bin/env python3
"""Android aircraft-first tactical HUD construction: source regression checks."""
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[2]
TACTICAL = (ROOT / "Assets/AarisWorld/Scripts/AarisOfflineTacticalHUD.cs").read_text()
DROP = (ROOT / "Assets/AarisWorld/Scripts/AarisOfflineDrop.cs").read_text()
WEAPON = (ROOT / "Assets/AarisWorld/Scripts/AarisWeaponHUD.cs").read_text()


class AndroidFlightTacticalHud(unittest.TestCase):
    def test_android_flight_only_defer_and_editor_immediate(self):
        start = TACTICAL.split("private void Start()", 1)[1].split(
            "private IEnumerator BuildAfterAndroidFlightFrames()", 1)[0]
        self.assertIn("#if UNITY_ANDROID && !UNITY_EDITOR", start)
        self.assertIn("if (drop != null && !drop.HasLanded)", start)
        self.assertIn("StartCoroutine(BuildAfterAndroidFlightFrames());", start)
        self.assertIn("bool deferTacticalHud = false;", start)
        self.assertIn("deferTacticalHud = true;", start)
        self.assertIn("if (!deferTacticalHud)", start)
        self.assertIn("Build();", start)
        self.assertIn("initialized = true;", start)
        self.assertNotIn("else\\n#endif", start)
        self.assertLess(start.index("StartCoroutine(BuildAfterAndroidFlightFrames());"),
                        start.index("if (!deferTacticalHud)"))
        self.assertIn("if (motor == null || gloo == null) { enabled = false; return; }", start)

    def test_at_least_two_frames_before_optional_build(self):
        method = TACTICAL.split("private IEnumerator BuildAfterAndroidFlightFrames()", 1)[1].split(
            "// Stripped player prefabs", 1)[0]
        self.assertEqual(method.count("yield return null;"), 2)
        self.assertLess(method.index("RefreshOptionalComponents(true);"), method.index("Build();"))
        self.assertLess(method.index("Build();"), method.index("initialized = true;"))
        self.assertIn("if (!isActiveAndEnabled) yield break;", method)

    def test_aircraft_controls_not_blocked_by_new_overlay(self):
        method = TACTICAL.split("private IEnumerator BuildAfterAndroidFlightFrames()", 1)[1].split(
            "// Stripped player prefabs", 1)[0]
        self.assertIn("bool onFoot = Time.timeScale > 0f && (drop == null || drop.HasLanded)", method)
        self.assertIn("(vehicle == null || !vehicle.IsDriving)", method)
        self.assertIn("canvas.enabled = false;", method)
        self.assertIn("raycaster.enabled = false;", method)
        self.assertLess(method.index("raycaster.enabled = false;"), method.index("initialized = true;"))
        self.assertIn("if (!initialized) return;", TACTICAL)

    def test_existing_tactical_controls_and_prewarm_retained(self):
        for token in ('CreateAction("Gloo Wall"', 'CreateAction("Frag Grenade"',
                      'CreateAction("Medkit"', 'AarisMobileHudStyle.Backing(safe, "Protection"',
                      "StartCoroutine(AarisOfflineFragGrenade.PrewarmGrenadeAssets());"):
            self.assertIn(token, TACTICAL)
        # The low-memory eviction patch extends OnDisable to unsubscribe
        # from Application.lowMemory, but cancellation remains mandatory.
        disable = TACTICAL.split("private void OnDisable()", 1)[1].split(
            "private void OnApplicationPause(", 1)[0]
        self.assertIn("Application.lowMemory -= OnLowMemory;", disable)
        self.assertIn("CancelTacticalInput();", disable)

    def test_compact_awareness_registers_only_the_reset_pool(self):
        scripts = ROOT / "Assets/AarisWorld/Scripts"
        hud = (scripts / "AarisTacticalAwareness.cs").read_text()
        build = hud.split("private void Build()", 1)[1].split("private static void WarmCombatText", 1)[0]
        self.assertIn("if (!AarisMobileHudStyle.DetailedHud) root.SetActive(false);", build)
        self.assertLess(build.index("root.SetActive(false)"), build.index("safeRoot = Rect("))
        self.assertIn("Canvas.ForceUpdateCanvases();", build)
        awake = hud.split("private void Awake()", 1)[1].split("private void BindHealth()", 1)[0]
        self.assertLess(awake.index("Build();"), awake.index("ResetForNewMatch();"))
        self.assertLess(awake.index("ResetForNewMatch();"), awake.index("canvas.gameObject.SetActive(true)"))
        self.assertLess(awake.index("canvas.gameObject.SetActive(true)"), awake.index("RefreshSafeArea();"))

    def test_diagnostic_label_tables_warm_only_with_the_detailed_compass(self):
        hud = (ROOT / "Assets/AarisWorld/Scripts/AarisTacticalAwareness.cs").read_text()
        labels = hud.split("private static class DetailedLabels", 1)[1].split("\n        }", 1)[0]
        # An explicit type initializer prevents beforefieldinit on the nested cache.
        self.assertIn("static DetailedLabels()", labels)
        for table in ("Headings", "HuntMetres", "RivalLabels", "EliminationCounts",
                      "SoundDistanceLabels"):
            initializer = f"= Build{table}();"
            self.assertIn(initializer, labels)
            self.assertEqual(hud.count(initializer), 1)
        self.assertIn("if (AarisMobileHudStyle.DetailedHud) BuildDetailedCompass();", hud)
        self.assertEqual(hud.count("DetailedLabels.Warm();"), 1)
        compass = hud.split("private void BuildDetailedCompass()", 1)[1].split("\n        }", 1)[0]
        self.assertIn("DetailedLabels.Warm();", compass)
        self.assertIn("private static readonly string[] ScoreDigits = BuildScoreDigits();", hud)

    def test_match_panels_are_inactive_before_content_is_attached(self):
        panels = (ROOT / "Assets/AarisWorld/Scripts/AarisTacticalAwareness.Map.cs").read_text()
        build = panels.split("private void BuildMapsAndBag()", 1)[1].split("private void BuildLeaveControls()", 1)[0]
        self.assertLess(build.index("overlayObject.SetActive(false)"), build.index("overlaySafe = Rect("))
        self.assertIn("SetActive(overlayCanvas.gameObject, panel != Panel.None);", panels)

    def test_weapon_hud_cached_by_flight_unchanged(self):
        self.assertIn("weaponCanvas = weaponHud != null ? weaponHud.GetComponentInChildren<Canvas>(true) : null;", DROP)
        self.assertIn("ui.Create(inv);", WEAPON)
        self.assertNotIn("BuildAfterAndroidFlightFrames", WEAPON)


if __name__ == "__main__":
    unittest.main(verbosity=2)
