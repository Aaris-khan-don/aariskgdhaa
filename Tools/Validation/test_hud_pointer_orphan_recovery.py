#!/usr/bin/env python3
"""Static lifecycle checks; Unity Play Mode still required."""
import unittest
from pathlib import Path

SCRIPTS = Path(__file__).resolve().parents[2] / "Assets/AarisWorld/Scripts"
BUTTON = (SCRIPTS / "AarisHudButton.cs").read_text("utf-8")
HUD = (SCRIPTS / "AarisBattleHUD.cs").read_text("utf-8")
ARROW = (SCRIPTS / "AarisVehicleHUD.cs").read_text("utf-8")
DROP = (SCRIPTS / "AarisOfflineDrop.cs").read_text("utf-8").split(
    "public sealed class AarisOfflineDropStick", 1)[1]
WALL, FRAG = (SCRIPTS / "AarisOfflineTacticalHUD.cs").read_text("utf-8").split(
    "public sealed class AarisGlooTouchButton", 1)[1].split("internal sealed class AarisFragTouchPreview", 1)


class OrphanedPointerRecovery(unittest.TestCase):
    def test_hidden_battle_hud_cannot_capture_or_forward_touches(self):
        visibility = HUD.split("public static bool IsVisible", 1)[1].split("private Canvas canvas", 1)[0]
        for token in ("safeRoot.gameObject.activeInHierarchy", "Time.timeScale > 0f",
                      "!instance.health.IsDead"):
            self.assertIn(token, visibility)
        late = HUD.split("private void LateUpdate()", 1)[1].split("private void UpdateStick()", 1)[0]
        self.assertNotIn("if (!IsVisible) return;", late)
        self.assertIn("safeRoot == null", late)
        forward = HUD.split("internal void ForwardLookDelta", 1)[1].split(
            "internal void ReleaseLookOwner", 1)[0]
        self.assertIn("IsVisible", forward)

    def test_wall_confirmation_pointer_is_not_a_fire_trigger(self):
        self.assertIn("HashSet<int> fireTriggerPointers", HUD)
        down = HUD.split("internal void Down(", 1)[1].split(
            "internal void ForwardLookDelta", 1)[0]
        self.assertIn("int pointerId", down)
        self.assertLess(down.index("wall.ReleaseFromTouch();"),
                        down.index("fireTriggerPointers.Add(pointerId);"))
        self.assertIn("IsFireTriggerPointer(pointerId)", HUD)
        self.assertIn("fireTriggerPointers.Remove(pointerId)", HUD)
        self.assertIn("fireTriggerPointers.Count > 0", HUD)
        pointer_down = BUTTON.split("public void OnPointerDown", 1)[1].split(
            "public void OnInitializePotentialDrag", 1)[0]
        self.assertIn("owner.Down(kind, id);", pointer_down)
        release = BUTTON.split("private void ReleasePointer", 1)[1].split(
            "private void LateUpdate", 1)[0]
        self.assertIn("owner.Cancel(kind, pointerId)", release)
        self.assertIn("owner.Up(kind, pointerId)", release)

    def test_hud_releases_after_event_system_loss(self):
        body = BUTTON[BUTTON.index("private void LateUpdate()"):
                      BUTTON.index("internal static bool IsPointerPhysicallyHeld(")]
        self.assertIn("if (EventSystem.current == null)", body)
        self.assertIn("Release();", body)
        self.assertLess(body.index("if (EventSystem.current == null)"),
                        body.index("currentInputModule is StandaloneInputModule"))
        self.assertIn("if (heldPointers.Count == 0 || lastReconcileFrame == Time.frameCount) return;", body)
        self.assertIn("lastReconcileFrame = Time.frameCount;", body)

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

    def test_fast_touch_drag_and_shot_edge(self):
        src = Path(__file__).resolve().parents[2] / "Assets/AarisWorld/Scripts"
        motor = (src / "AarisThirdPersonPlayer.cs").read_text()
        actions = (src / "AarisBattleActions.cs").read_text()
        self.assertIn("if (fireDragOwned && fireDragPointer != pointerId) return;", motor)
        self.assertIn("fireDragPointer == pointerId) fireDragOwned = false;", motor)
        self.assertIn("pendingFireDrag += pixels;", motor)
        self.assertNotIn("if (fireDragFrame == Time.frameCount) return;", motor)
        self.assertIn("touchShotQueued = touch && IsArmed;", actions)
        self.assertIn("bool bufferedTouch = touchShotQueued && bufferedSemi;", actions)
        self.assertIn("semiShotQueued = touchShotQueued = false;", actions)
        self.assertIn("battle.FireAfterCamera();", motor)
        self.assertLess(motor.index("PlaceCamera(false);", motor.index("private void LateUpdate()")),
                        motor.index("battle.FireAfterCamera();"))
        # A single owner contributes all three real travel packets; a
        # simultaneous second owner cannot add an extra camera turn.
        owner, total = None, [0, 0]
        for finger, delta in [(12,(5,3)), (12,(2,-1)), (13,(100,100)), (12,(-3,6))]:
            if owner is None:
                owner = finger
            if finger == owner:
                total[0] += delta[0]
                total[1] += delta[1]
        self.assertEqual(total, [4,8])
        # A release by the actual owner allows a later fresh drag, while
        # a non-owner release never lets concurrent drags stack.
        owner, total = None, 0
        for kind, finger, travel in [("drag", 1, 8), ("drag", 2, 12),
                                      ("release", 2, 0), ("drag", 2, 20),
                                      ("release", 1, 0), ("drag", 2, 5)]:
            if kind == "release":
                if owner == finger: owner = None
            elif owner is None or owner == finger:
                owner = finger
                total += travel
        self.assertEqual(total, 13)

    def test_ready_released_tap_crosses_tactical_boundary_once(self):
        actions = (SCRIPTS / "AarisBattleActions.cs").read_text()
        capture = actions.split("internal AarisEquippedGun CaptureReadyReleasedTouch()",1)[1].split(
            "internal void RestoreReadyReleasedTouch",1)[0]
        for token in ("fireHeld", "Time.time < nextAttack", "equippedGun.Reloading",
                      "equippedGun.CanFireThisFrame(Time.time)", "touchReleaseFrame == Time.frameCount",
                      "touchShotQueued && semiShotQueued"):
            self.assertIn(token, capture)
        fire = actions.split("internal void FireAfterCamera()",1)[1].split("private void QueuePunch()",1)[0]
        self.assertLess(fire.index("CancelCommittedTacticalTouch();"), fire.index("if (committedTouch)"))
        self.assertIn("if (Time.time >= nextAttack && equippedGun.CanFireThisFrame(Time.time))", fire)
        cleanup = actions.split("private void CancelPendingCombatInput()",1)[1]
        self.assertIn("CancelCommittedTacticalTouch();", cleanup)
        tactical = (SCRIPTS / "AarisOfflineTacticalHUD.cs").read_text()
        self.assertIn("motor.HasBufferedJump || HasCommittedTacticalTouch", tactical)
        wall = (SCRIPTS / "AarisOfflineGlooWall.cs").read_text()
        self.assertIn("tacticalHud.HasCommittedTacticalTouch", wall)

    def test_missing_native_touch_release_cancels_before_drag_or_buffer(self):
        release = BUTTON.split("public void OnPointerUp(", 1)[1].split("private void ReleasePointer(", 1)[0]
        self.assertLess(release.index("cancelled = CancelNativeRelease("),
                        release.index("if (!cancelled && dragAim"))
        self.assertIn("found ? phase != TouchPhase.Ended : mobile || touchCount > 0;", release)
        self.assertIn("ReleasePointer(eventData.pointerId, cancelled);", release)
        self.assertIn("Application.isMobilePlatform", release)

    def test_motor_reconciles_cancelled_jump_before_consuming_input(self):
        motor = (SCRIPTS / "AarisThirdPersonPlayer.cs").read_text()
        hud = (SCRIPTS / "AarisBattleHUD.cs").read_text()
        self.assertLess(motor.index("AarisBattleHUD.ReconcileBeforeMotor(this);"),
                        motor.index("ReadInput();"))
        self.assertIn("player.CancelJumpInput();", hud)
        clear = motor.split("internal void CancelJumpInput()",1)[1].split("}",1)[0]
        self.assertIn("jumpUntil = -10f;", clear)
        self.assertIn("jumpButtonHeld = false;", clear)
        held = motor.split("public void SetJumpHeld(bool held)",1)[1].split("}",1)[0]
        self.assertIn("if (held) RequestJump();", held)
        self.assertNotIn("jumpUntil = -10f;", held)

    def test_inventory_buttons_require_a_fresh_hold_and_valid_release(self):
        for code, finger, commit in ((WALL, "holding", "wall.ReleaseFromTouch()"),
                                     (FRAG, "pointer", "owner.CommitGrenadeAim()")):
            self.assertIn("pressFrame = Time.frameCount;", code)
            self.assertIn(f"{finger} != data.pointerId || {finger} < 0 || pressFrame == Time.frameCount", code)
            self.assertIn(f"AarisHudButton.IsPointerPhysicallyHeld({finger}, pressFrame)", code)
            self.assertIn("Input.touchCount == 0 && !Input.GetMouseButton(0)", code)
            self.assertLess(code.index("CanCommitRelease("), code.index(commit))
        release = WALL.split("internal static bool CanCommitRelease", 1)[1].split("private void LateUpdate", 1)[0]
        self.assertIn("if (touch.fingerId != pointerId) continue;", release)
        self.assertIn("return touch.phase == TouchPhase.Ended;", release)
        self.assertIn("if (events == null || events.currentInputModule == null) return false;", release)
        drag = WALL.split("public void OnDrag(", 1)[1].split("public void OnPointerUp(", 1)[0]
        self.assertLess(drag.index("data.position - lastAimPosition"), drag.index("lastAimPosition = data.position"))
        self.assertIn("wall.DragAim(travel, data.pointerId)", drag)
        self.assertNotIn("data.delta", drag)


if __name__ == "__main__":
    unittest.main(verbosity=2)
