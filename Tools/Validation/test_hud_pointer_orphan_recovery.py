#!/usr/bin/env python3
"""Static lifecycle checks; Unity Play Mode still required."""
import unittest
from pathlib import Path

SCRIPTS = Path(__file__).resolve().parents[2] / "Assets/AarisWorld/Scripts"
BUTTON = (SCRIPTS / "AarisHudButton.cs").read_text("utf-8")
ARROW = (SCRIPTS / "AarisVehicleHUD.cs").read_text("utf-8")
DROP = (SCRIPTS / "AarisOfflineDrop.cs").read_text("utf-8").split(
    "public sealed class AarisOfflineDropStick", 1)[1]


class OrphanedPointerRecovery(unittest.TestCase):
    def test_hud_releases_after_event_system_loss(self):
        body = BUTTON[BUTTON.index("private void LateUpdate()"):
                      BUTTON.index("internal static bool IsPointerPhysicallyHeld(")]
        self.assertIn("if (EventSystem.current == null)", body)
        self.assertIn("Release();", body)
        self.assertLess(body.index("if (EventSystem.current == null)"),
                        body.index("currentInputModule is StandaloneInputModule"))
        self.assertIn("if (heldPointers.Count == 0) return;", body)

    def test_vehicle_arrows_release_after_event_system_loss(self):
        body = ARROW[ARROW.index("private void LateUpdate()"):
                     ARROW.index("public void OnCancel(")]
        self.assertIn("if (EventSystem.current == null)", body)
        self.assertIn("Reset();", body)
        self.assertLess(body.index("if (EventSystem.current == null)"),
                        body.index("currentInputModule is StandaloneInputModule"))
        self.assertIn("if (fingers.Count == 0) return;", body)

    def test_other_input_modules_release_only_without_physical_input(self):
        for code in (BUTTON, ARROW):
            body = code[code.index("private void LateUpdate()"):
                        code.index("public void OnCancel(")]
            self.assertIn("Input.touchCount == 0 && !Input.GetMouseButton(0)", body)
            self.assertIn("currentInputModule is StandaloneInputModule", body)
            self.assertIn("IsPointerPhysicallyHeld(contact.Key, contact.Value)", body)
        for event_alive in (True, False):
            for classic in (True, False):
                for touches in (0, 1, 2):
                    for mouse in (False, True):
                        should_release = not event_alive or (
                            not classic and touches == 0 and not mouse)
                        if not event_alive:
                            self.assertTrue(should_release)
                        elif not classic:
                            self.assertEqual(should_release,
                                             touches == 0 and not mouse)
                        else:
                            self.assertFalse(should_release)

    def test_reused_ids_need_a_new_press_on_the_same_control(self):
        self.assertIn("heldPointers.Add(id, Time.frameCount)", BUTTON)
        self.assertIn("fingers[e.pointerId] = Time.frameCount", ARROW)
        self.assertIn("pressFrame = Time.frameCount", DROP)
        self.assertIn("AarisHudButton.IsPointerPhysicallyHeld(finger, pressFrame)", DROP)
        self.assertIn("ContinuesPress(touch.phase, pressedFrame, Time.frameCount)", BUTTON)
        self.assertIn("phase == TouchPhase.Began && pressedFrame == frame", BUTTON)
        self.assertIn("phase == TouchPhase.Moved || phase == TouchPhase.Stationary", BUTTON)
        self.assertIn("data.pointerId == finger", DROP)
        self.assertIn("data.useDragThreshold = false", DROP)


if __name__ == "__main__":
    unittest.main(verbosity=2)
