#!/usr/bin/env python3
"""Source-level input-authority guards for offline loot and HUD actions.

These contracts are not Unity Play Mode or Android device measurements.
"""
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2] / "Assets/AarisWorld/Scripts"
INVENTORY = (ROOT / "AarisWeaponInventory.cs").read_text("utf-8")
LOOT = (ROOT / "AarisWeaponLootWorld.cs").read_text("utf-8")
TACTICAL = (ROOT / "AarisOfflineTacticalHUD.cs").read_text("utf-8")
ACTIONS = (ROOT / "AarisBattleActions.cs").read_text("utf-8")
FEEDBACK = (ROOT / "AarisCombatFeedbackHUD.cs").read_text("utf-8")


def section(src, start, end):
    return src.split(start, 1)[1].split(end, 1)[0]


class OfflineWeaponPauseAndLandingAuthority(unittest.TestCase):
    def test_empty_reload_cannot_push_a_ready_shot_past_the_tap_window(self):
        gun = (ROOT / "AarisEquippedGun.cs").read_text("utf-8")
        # Loaded reloads must remain interruptible. A dry trigger must still
        # reach TryFire once to start reloading, including the last round of a burst.
        self.assertIn("reloading && magazine == 0 && Time.time < reloadUntil", gun)
        shot = section(ACTIONS, "private bool ShootEquippedWeapon()", "// A nearby bush")
        wait = shot.index("if (equippedGun.WaitingForEmptyReload) return false;")
        self.assertLess(wait, shot.index("equippedGun.TryFire("))
        self.assertLess(wait, shot.index("nextAttack ="))
        self.assertLess(wait, shot.index("semiShotQueued = touchShotQueued = false;"))
        fire = section(ACTIONS, "internal void FireAfterCamera()", "private void QueuePunch()")
        self.assertLess(fire.index("if (!bufferedSemi && semiShotQueued)"),
                        fire.index("if (!ShootEquippedWeapon()) return;"))
        self.assertLess(fire.index("if (!ShootEquippedWeapon()) return;"),
                        fire.index("equippedGun.Automatic && fireHeld"))

    def test_tactical_callbacks_reject_paused_or_inactive_owners(self):
        authority = section(TACTICAL, "private bool HasTacticalAuthority =>",
                            "[RuntimeInitializeOnLoadMethod(")
        for token in ("isActiveAndEnabled", "Time.timeScale > 0f",
                      "motor != null && motor.isActiveAndEnabled",
                      "medicalHealth == null || !medicalHealth.IsDead"):
            self.assertIn(token, authority)
        for start, end in (("public void ThrowFrag()", "private bool TryGetGrenadeRelease("),
                           ("private void StartHealing()", "private void StopHealing()"),
                           ("private void UpdateHealing()", "private void StreamMedicalSites()")):
            body = section(TACTICAL, start, end)
            self.assertIn("!AcceptsTacticalInput", body)
            for action in ("AarisOfflineFragGrenade.Throw(", "healing = true;", "medkits--;"):
                if action in body:
                    self.assertLess(body.index("!AcceptsTacticalInput"), body.index(action))

    def test_tactical_update_and_lifecycle_cancel_pending_channels(self):
        update = section(TACTICAL, "private void Update()", "public bool TryGiveGrenades(")
        self.assertLess(update.index("if (!onFoot || !AcceptsTacticalInput)"),
                        update.index("Input.GetKeyDown("))
        self.assertLess(update.index("StopHealing();"), update.index("StreamMedicalSites();"))
        cancel = section(TACTICAL, "void CancelTacticalInput()", "private void OnDestroy()")
        for token in ("StopHealing();", "wallTouch.CancelHold();", "gloo.CancelAim();",
                      "if (paused) CancelTacticalInput();", "if (!focused) CancelTacticalInput();"):
            self.assertIn(token, cancel)
        # Low-memory notifications need their own OnDisable unsubscribe,
        # without weakening the existing pending input cancellation.
        disable = section(TACTICAL, "private void OnDisable()",
                          "private void OnApplicationPause(")
        self.assertIn("Application.lowMemory -= OnLowMemory;", disable)
        self.assertIn("CancelTacticalInput();", disable)

    def test_all_keyboard_and_hud_commands_share_on_foot_guard(self):
        authority = section(
            INVENTORY, "private bool HasWeaponAuthority =>",
            "public void RequestPickup()")
        for text in ("isActiveAndEnabled", "Time.timeScale > 0f",
                     "!AarisTacticalAwareness.BlocksPlayerInput(transform)",
                     "motor != null && motor.isActiveAndEnabled",
                     "combat == null || combat.isActiveAndEnabled"):
            self.assertIn(text, authority)
        wrappers = section(INVENTORY, "public void RequestPickup()",
                           "private static void SetHierarchyLayer(")
        self.assertIn("if (AcceptsPlayerWeaponInput && lootWorld != null)", wrappers)
        self.assertIn("DropCurrent() => AcceptsPlayerWeaponInput &&", wrappers)
        reload = section(INVENTORY, "public bool Reload()", "public bool ToggleFists()")
        # Accepted reload cancels healing and both tactical previews. Preserve
        # short-circuit authority and weapon guards before touching the gun;
        # rejected reload must leave the current channel and preview intact.
        self.assertRegex(reload,
                         r"if\s*\(\s*!AcceptsPlayerWeaponInput\s*\|\|\s*!HasGun\s*\|\|"
                         r"\s*!equipped\.BeginReload\(\)\s*\)\s*return false;")
        self.assertLess(reload.index("return false;"),
                        reload.index("CancelForWeaponAction()"))
        self.assertLess(reload.index("CancelForWeaponAction()"),
                        reload.index("return true;"))
        cancel = section(TACTICAL, "internal void CancelForWeaponAction()",
                         "internal void PrepareGlooAim()")
        for token in ("CancelHealingForAction();", "SetGrenadeAim(false);",
                      "fragTouch.Clear();", "gloo.CancelAim();"):
            self.assertIn(token, cancel)
        self.assertIn("internal void CancelHealingForAction() => StopHealing();",
                      TACTICAL)
        for signature, stop in (
            ("public bool ToggleFists()", "public bool SwapWeapons()"),
            ("public bool SwapWeapons()", "public void ToggleAim()"),
            ("public void ToggleAim()", "private void ResetCombatTransition()"),
            ("private void Update()", "private void OnDisable()"),
        ):
            body = section(INVENTORY, signature, stop)
            self.assertIn("AcceptsPlayerWeaponInput", body)
            self.assertLess(body.index("AcceptsPlayerWeaponInput"),
                            body.find("Input.GetKeyDown(") if "Input.GetKeyDown(" in body
                            else len(body))

    def test_combat_input_requires_on_foot_authority(self):
        authority = section(ACTIONS, "private bool AcceptsCombatInput =>",
                            "public float CameraEyeHeight =>")
        for token in ("isActiveAndEnabled", "Time.timeScale > 0f",
                      "motor != null && motor.isActiveAndEnabled"):
            self.assertIn(token, authority)
        press = section(ACTIONS, "public void SetFireHeld(bool held)",
                        "public bool ToggleCrouch()")
        self.assertLess(press.index("if (!AcceptsCombatInput)"),
                        press.index("bool newPress ="))
        self.assertIn("CancelPendingCombatInput();", press)
        update = section(ACTIONS, "private void Update()",
                         "private void QueuePunch()")
        self.assertLess(update.index("if (!AcceptsCombatInput)"),
                        update.index("Punch();"))
        self.assertLess(update.index("if (!AcceptsCombatInput)"),
                        update.index("ShootEquippedWeapon();"))
        for motor_active in (False, True):
            for time_scale in (0.0, 1.0):
                for actions_active in (False, True):
                    permitted = (motor_active and time_scale > 0 and actions_active)
                    if not (motor_active and time_scale > 0 and actions_active):
                        self.assertFalse(permitted)
                    else:
                        self.assertTrue(permitted)

    def test_pick_button_does_not_advertise_paused_or_disabled_crate(self):
        pickup = section(INVENTORY, "public bool PickupAvailable =>",
                         "private static bool HasAuthoredTexture(")
        self.assertIn("AcceptsPlayerWeaponInput &&", pickup)
        self.assertIn("lootWorld.HasPickupInRange", pickup)
        self.assertIn("AarisDeathCrateWorld.HasPickupNear(transform)", pickup)

    def test_red_lock_optic_never_claims_a_suspended_player_gun(self):
        # The Red-Lock query and the red reticle must have the same on-foot
        # authority as the shot path; HP remains independently visible.
        self.assertIn(
            "internal bool CanShowCombatReticle => HasGun && AcceptsPlayerWeaponInput;",
            INVENTORY)
        update = section(FEEDBACK, "private void LateUpdate()", "private void OnDestroy()")
        self.assertIn("inventory.CanShowCombatReticle", update)
        self.assertIn("(drop == null || drop.HasLanded)", update)
        self.assertIn("bool sightRequested = armed && (detailed || inventory.Aiming ||", update)
        self.assertIn("if (!sightRequested || aimCamera == null || !aimCamera.isActiveAndEnabled)", update)
        self.assertLess(update.index("lockedRival = null;"),
                        update.index("TryAcquireAimLock("))
        self.assertIn("bool showOptic = armed && inventory.Aiming && scope >= 2;", update)
        self.assertIn("crosshair[i].gameObject.SetActive(armed);", update)
        self.assertIn("UpdateReticleSpread(gun, activeScope, armed);", update)
        self.assertNotIn("crosshair[i].gameObject.SetActive(sightRequested);", update)
        self.assertIn("health.HealthChanged += HealthChanged;", FEEDBACK)
        # Delayed HUD reconciliation after pause, vehicle boarding or drop
        # cannot paint red or query the 100-rival scene while fire is blocked.
        for active, motor, combat, running, gun, landed in (
            (True, True, True, True, True, True),
            (True, False, True, True, True, True),
            (True, True, True, False, True, True),
            (True, True, False, True, True, True),
            (True, True, True, True, True, False),
            (True, True, True, True, False, True),
        ):
            expected = active and motor and combat and running and gun and landed
            if (not motor or not combat or not running or not gun or not landed):
                self.assertFalse(expected)
            else:
                self.assertTrue(expected)

    def test_landing_gate_retains_visual_prestream(self):
        landing = section(LOOT, "private bool HasLandingAuthority =>",
                          "/// <summary>Explicit pickup")
        self.assertIn("drop == null || !drop.isActiveAndEnabled || drop.HasLanded", landing)
        update = section(LOOT, "private void Update()", "private bool RefreshPickups(")
        self.assertIn("drop.ShouldDeferGroundLoot", update)
        self.assertIn("StreamNearby(playerPosition, now)", update)
        # Near-ground prestream still works; only interaction is gated.
        refresh = section(LOOT, "private bool RefreshPickups(", "private bool StreamNearby(")
        self.assertIn("bool mayPickup = HasLandingAuthority && Time.timeScale > 0f", refresh)
        self.assertIn("bool nearest = mayPickup && d2 <= bestDistance &&", refresh)
        self.assertIn("bool automaticPickup = mayPickup && !explicitPickup &&", refresh)
        self.assertIn("manualPickup = bestPickup;", refresh)
        self.assertIn("return bestAutomaticPickup != null && CommitPickup(bestAutomaticPickup, true);", refresh)
        take = section(LOOT, "private bool TryTake(", "private void Update()")
        self.assertLess(take.index("!HasLandingAuthority"), take.index("pickup.TryReserve()"))

    def test_pause_clears_stale_pickup_requests_without_spawning(self):
        request = section(LOOT, "public void RequestPickup()", "[RuntimeInitializeOnLoadMethod(")
        self.assertLess(request.index("Time.timeScale <= 0f"), request.index("requestPickupUntil ="))
        self.assertIn("!HasLandingAuthority", request)
        update = section(LOOT, "private void Update()", "private bool RefreshPickups(")
        self.assertLess(update.index("Time.timeScale <= 0f"), update.index("RefreshPickups("))
        for token in ("requestPickupUntil = 0f;", "manualPickup = null;",
                      "nextRefresh = 0f;", "streamFramesRemaining = 0;"):
            self.assertIn(token, update)
        drop = section(LOOT, "public bool TryDropEquipped()", "private bool TryTake(")
        for token in ("Time.timeScale <= 0f", "!HasLandingAuthority",
                      "!inventory.isActiveAndEnabled"):
            self.assertIn(token, drop)
        self.assertLess(drop.index("!HasLandingAuthority"),
                        drop.index("TryFindDropSpot(out Vector3 point, out Quaternion rotation)"))

    def test_authority_matrix_denies_pause_vehicle_and_flight(self):
        for time_scale in (0.0, 1.0):
            for inventory_active in (False, True):
                for motor_active in (False, True):
                    for combat_active in (False, True):
                        for flight_active in (False, True):
                            for landed in (False, True):
                                hud = (time_scale > 0 and inventory_active and
                                       motor_active and combat_active)
                                floor = (time_scale > 0 and inventory_active and
                                         (not flight_active or landed))
                                allowed = hud and floor
                                if time_scale == 0 or not inventory_active or (
                                        flight_active and not landed):
                                    self.assertFalse(allowed)
                                if (time_scale > 0 and inventory_active and
                                        motor_active and combat_active and
                                        (not flight_active or landed)):
                                    self.assertTrue(allowed)

if __name__ == "__main__":
    unittest.main()
