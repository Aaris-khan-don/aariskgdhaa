"""Stationary/hidden far bots sleep; visible motion preserves the far AI clock."""
import unittest
from pathlib import Path

source = (Path(__file__).resolve().parents[2] /
          "Assets/AarisWorld/Scripts/AarisOfflineBRDirector.cs").read_text()
director, bot = source.split("internal sealed partial class AarisOfflineRival", 1)

class VisibleFarCentralSleepTests(unittest.TestCase):
    def test_visible_virtual_only_not_close_physical(self):
        u = bot.split("private void Update()", 1)[1].split(
            "private void TickVirtualCombat(", 1)[0]
        eligible = u.split("bool dormantVisibleFarVirtual =", 1)[1].split(
            "SetCentralDormancy(", 1)[0]
        for token in ("!dormantOutOfVisualRange", "lastCameraRelevant",
                      "virtualBody", "playerDistanceSqr >= DetailedDistance * DetailedDistance",
                      "visualRoot == null || !visualRoot.activeSelf",
                      "!virtualMotionActive",
                      "nextDormantProximityProbe = nextCameraProbe;"):
            self.assertIn(token, eligible)
        self.assertIn("dormantVisibleFarVirtual);", u)
        # Changing the update dispatcher must never remove the stationary
        # player-bullet hit receiver or turn far combat into per-frame physics.
        self.assertIn("cameraRelevant && HasVisibleBody &&", u)
        self.assertIn("SetNativeReceiverEnabled(needsPhysicalReceiver);", u)
        self.assertIn("TickVirtualCombat(now, dt, playerPosition);", u)
        self.assertIn("bool simulationDue = !farSimulation || now >= nextFarSimulation;", u)
        self.assertLess(u.index("SetCentralDormancy("),
                        u.index("bool simulationDue ="))

    def test_visible_motion_advances_real_receiver_without_extra_ai_or_queries(self):
        step = bot.split("private void AdvanceVisibleVirtualMotion(float now)", 1)[1].split(
            "#if UNITY_ANDROID", 1)[0]
        for token in ("if (!virtualMotionActive)", "!lastCameraRelevant",
                      "MovementDelta(now, lastMovementTime, Time.deltaTime, false)",
                      "virtualMotionSpeed * dt", "Vector3 requested = after;",
                      "after = transform.position;",
                      "if (hitReceiver != null) hitReceiver.Publish();",
                      "owner.TrackRivalPosition(spatialSlot, this, after)",
                      "Vector3 actual = after - before;", "virtualTravelSinceThink += actual"):
            self.assertIn(token, step)
        for forbidden in ("Physics.", "TryVirtualSupportedMove(", "TryVirtualMotionPath(",
                          "TryVirtualGround(", "TryGetGround(", "nextAttack =",
                          "nextThink =", "new GameObject", "Physics.SyncTransforms", "capsule.enabled ="):
            self.assertNotIn(forbidden, step)
        self.assertEqual(step.count("capsule.Move("), 1)
        # The abstract support route retains its eight-centimetre clearance;
        # only the existing native Move spends it against real collision.
        # Native RivalQA proves actual floor/wall/step contact. These ownership
        # guards prevent a second Move, a snapped path, or new per-frame probes.
        self.assertIn("internal const float VirtualGroundClearance = .08f;", director)
        self.assertIn("capsule.Move(requested - before - Vector3.up * "
                      "AarisOfflineBRDirector.VirtualGroundClearance);", " ".join(step.split()))
        path = director.split("private bool ResolveVirtualSupportedMove(", 1)[1].split(
            "internal bool WouldCrossInactiveCover(", 1)[0]
        self.assertIn("next.y = ground + VirtualGroundClearance;", path)
        self.assertIn("desired.y = ground + VirtualGroundClearance;", path)
        self.assertLess(step.index("if (dt <= 0f) return;"), step.index("capsule.Move("))
        self.assertIn("if (capsule == null || !capsule.enabled)", step)
        self.assertIn("if (!IsAlive) { virtualMotionActive = false; return; }", step)
        self.assertLess(step.index("after = transform.position;"),
                        step.index("owner.TrackRivalPosition(spatialSlot, this, after)"))
        self.assertIn("disagreement.sqrMagnitude > .025f * .025f", step)
        self.assertIn("Mathf.Abs(after.y - requested.y) > .16f", step)
        self.assertNotIn("transform.position =", step)
        self.assertGreater(step.index("hitReceiver.Publish();"),
                           step.index("TurnTowardsTravel(facing, dt);"))
        # A retained detailed rig in the 145-155m return band remains virtual.
        # It needs frame movement and gait even though the far proxy is hidden.
        # Both representations remain gated by camera visibility and vaulting.
        admission = bot.split("smoothVirtualMotion = virtualBody && cameraRelevant &&", 1)[1].split(";", 1)[0]
        self.assertIn("HasVisibleBody && !groundWindowVaultActive", admission)
        self.assertNotIn("farVisualRoot", admission)
        visible = bot.split("internal bool HasVisibleBody =>", 1)[1].split(";", 1)[0]
        self.assertIn("visualRoot != null && visualRoot.activeInHierarchy", visible)
        self.assertIn("farVisualRoot != null && farVisualRoot.activeInHierarchy", visible)
        # Stationary detailed animation may settle between distant AI turns,
        # but hidden/stationary far actors must not gain native body movement.
        stationary = step.split("if (!virtualMotionActive)", 1)[1].split(
            "if (!virtualBody ||", 1)[0]
        for token in ("smoothVirtualMotion && virtualBody && lastCameraRelevant",
                      "visualRoot != null && visualRoot.activeSelf",
                      "!detailedRenderingSuppressed && !groundWindowVaultActive",
                      "AnimateVisibleVirtualTravel(Vector3.zero, stillDelta)", "return;"):
            self.assertIn(token, stationary)
        for forbidden in ("capsule.Move(", "transform.position =", "hitReceiver.Publish(",
                          "owner.TrackRivalPosition(", "Physics.", "TickVirtualCombat("):
            self.assertNotIn(forbidden, stationary)
        self.assertIn("AnimateVisibleVirtualTravel(actualPlanar, dt);", step)
        self.assertLess(step.index("capsule.Move("),
                        step.index("AnimateVisibleVirtualTravel(actualPlanar, dt);"))
        gait = step.split("private void AnimateVisibleVirtualTravel(", 1)[1]
        self.assertIn("!visualRoot.activeSelf || detailedRenderingSuppressed", gait)
        self.assertIn("TickRivalLocomotion(actualTravel, dt);", gait)
        turning = bot.split("private void TurnTowardsTravel(", 1)[1].split(
            "private void ObserveOpponent(", 1)[0]
        self.assertIn("StepFacingYaw(transform.eulerAngles.y, wanted, ref facingYawVelocity, dt)", turning)
        self.assertIn("transform.rotation = Quaternion.Euler(0f, yaw, 0f);", turning)
        for forbidden in ("transform.position =", "capsule.Move(", "Physics.", "nextAttack =", "nextThink ="):
            self.assertNotIn(forbidden, turning)
        virtual = bot.split("private void TickVirtualCombat(", 1)[1].split(
            "private static float HorizontalShotDistanceSquared", 1)[0]
        self.assertIn("nextFarSimulation - now", virtual)
        self.assertIn("float checkedSeconds = movementSeconds + .12f;", virtual)
        # The route belongs to the staggered component spawn, including
        # native synthetic actors that bypass Initialize. Camera entry and
        # ordinary virtual combat must reuse this exact bounded array.
        self.assertIn("private readonly Vector3[] virtualMotionPath = new Vector3[27];", bot)
        self.assertEqual(bot.count("new Vector3[27]"), 1)
        self.assertNotIn("new Vector3[", virtual)
        self.assertNotIn("smoothVirtualMotion = false;", virtual)
        carry = bot.split("private void CarryVisibleVirtualMotion(float now)", 1)[1].split(
            "private void AdvanceVisibleVirtualMotion(float now)", 1)[0]
        self.assertNotIn("new Vector3[", carry)
        self.assertIn("virtualMotionPath == null", carry)
        self.assertIn("owner.TryVirtualSupportedMove(selfPosition, step, out next)", virtual)
        self.assertLess(virtual.index("owner.TryVirtualMotionPath("),
                        virtual.index("virtualMotionPointCount = checkedPoints;"))
        self.assertIn("smoothVirtualMotion ? measuredTravel : selfPosition - beforeVirtualMove", virtual)
        self.assertIn("SetCentralDormancy(false);", virtual)
        self.assertIn("if (!smoothVirtualMotion && hasAnimations && visualRoot != null &&", virtual)

    def test_100_visible_far_agents_preserve_all_combat_ticks(self):
        for fps in (15, 30, 60, 120):
            with self.subTest(fps=fps):
                phases = [i * (.35 / 100.) for i in range(100)]
                baseline_next = phases.copy()
                sleeping_next = phases.copy()
                camera_next = [0.] * 100
                proximity_next = [0.] * 100
                baseline_fights = [0] * 100
                sleeping_fights = [0] * 100
                scheduled_wakes = 0
                total_updates = fps * 10 * 100
                for frame in range(1, fps * 10 + 1):
                    now = frame / fps
                    for i in range(100):
                        if now >= baseline_next[i]:
                            baseline_fights[i] += 1
                            baseline_next[i] = now + .35
                        if now < min(sleeping_next[i], camera_next[i],
                                     proximity_next[i]):
                            continue
                        scheduled_wakes += 1
                        if now >= camera_next[i]:
                            camera_next[i] = now + .12
                        if now >= proximity_next[i]:
                            proximity_next[i] = now + .12
                        if now >= sleeping_next[i]:
                            sleeping_fights[i] += 1
                            sleeping_next[i] = now + .35
                self.assertEqual(sleeping_fights, baseline_fights)
                self.assertLess(scheduled_wakes, total_updates * .66)
                self.assertGreater(min(sleeping_fights), 20)

    def test_onscreen_far_receiver_and_mathematical_kills_still_authoritative(self):
        self.assertIn("TickRival(now, playerPosition);", bot)
        self.assertIn("now >= bot.NextDormantWakeTime", director)
        self.assertIn("bool needsPhysicalReceiver = !virtualBody ||", bot)
        self.assertIn("targetHealth.ApplyDamage(damage, gameObject);", bot)
        self.assertIn("owner.ReportRivalElimination(attacker, gameObject);", bot)
        self.assertIn("private const float FarSimulationInterval = 0.35f;", bot)

if __name__ == "__main__":
    unittest.main()
