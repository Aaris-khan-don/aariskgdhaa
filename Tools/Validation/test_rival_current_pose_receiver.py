"""Source ownership gates for the native Play-tested current-pose hit receiver.

The native geometry/clock/contact evidence belongs to BotSurvivalPlayQA and
VehiclePlayQA. These guards prevent silent per-frame calibration, global sync,
contact duplication, or an orphan query body after an ownership transition.
"""
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[2]
SOURCE = (ROOT / "Assets/AarisWorld/Scripts/AarisOfflineBRDirector.cs").read_text()
BOT = SOURCE.split("internal sealed partial class AarisOfflineRival", 1)[1]
HELPER = (ROOT / "Assets/AarisWorld/Scripts/AarisRivalHitReceiver.cs").read_text()
PIER = (ROOT / "Assets/AarisWorld/Scripts/AarisNearbyColliders.RivalPier.cs").read_text()


def between(source, first, last):
    return source.split(first, 1)[1].split(last, 1)[0]


class CurrentPoseReceiverOwnership(unittest.TestCase):
    def test_admission_measures_only_configured_controller_once(self):
        admission = between(BOT, "private CharacterController EnsurePhysicalReceiver()",
                            "private void SetNativeReceiverEnabled")
        self.assertLess(admission.index("capsule.enabled = false;"),
                        admission.index("capsule.height = 1.8f;"))
        self.assertLess(admission.index("capsule.slopeLimit = 43f;"),
                        admission.index("capsule.enabled = true;"))
        self.assertLess(admission.index("capsule.enabled = true;"),
                        admission.index("AarisRivalHitReceiver.Create(capsule)"))
        create = between(HELPER, "internal static AarisRivalHitReceiver Create(",
                         "private static bool TryMeasureNativeSilhouette")
        self.assertEqual(create.count("TryMeasureNativeSilhouette("), 1)
        self.assertIn("receiver.QueryCollider.radius = radius;", create)
        self.assertIn("receiver.QueryCollider.height = height;", create)
        self.assertIn("receiver.QueryCollider.center = source.center;", create)
        self.assertIn("receiver.QueryCollider.excludeLayers = -1;", create)
        self.assertIn("receiver.QueryCollider.isTrigger = false;", create)
        self.assertIn("receiver.queryBody.isKinematic = true;", create)
        self.assertNotIn("source.enabled =", HELPER)

    def test_runtime_publication_has_no_global_sync_or_independent_tick(self):
        publish = between(HELPER, "private void PublishPose()", "internal static bool TryGetCanonicalSource")
        self.assertIn("SourceRoot.GetPositionAndRotation(out Vector3 position, out Quaternion rotation);", publish)
        self.assertIn("if (!queryBody.position.Equals(position)) queryBody.position = position;", publish)
        self.assertIn("if (!queryBody.rotation.Equals(rotation)) queryBody.rotation = rotation;", publish)
        for forbidden in ("Physics.SyncTransforms", "MovePosition(", "Simulate(",
                          "void Update(", "void FixedUpdate(", "void LateUpdate("):
            self.assertNotIn(forbidden, HELPER)
        self.assertNotIn("TryMeasureNativeSilhouette", publish)
        self.assertNotIn("QueryCollider.enabled", publish)
        self.assertNotIn("new ", publish)

    def test_pose_publication_follows_contact_and_final_facing(self):
        physical = between(BOT, "CollisionFlags hit = capsule.Move(displacement +", "private bool ResolveRivalPellet")
        self.assertLess(physical.index("if (!IsAlive) return;"), physical.index("hitReceiver.Publish();"))
        self.assertLess(physical.index("hitReceiver.Publish();"), physical.index("IsPostMoveShotInRangeAndFacing"))
        visible = between(BOT, "private void AdvanceVisibleVirtualMotion(float now)", "#if UNITY_ANDROID")
        self.assertEqual(visible.count("capsule.Move("), 1)
        self.assertGreater(visible.index("hitReceiver.Publish();"), visible.index("TurnTowardsTravel(facing, dt);"))
        self.assertNotIn("transform.position =", visible)
        vault = between(BOT, "private bool AdvanceGroundWindowVault(", "private Transform playerTarget;")
        self.assertGreater(vault.index("hitReceiver.Publish();"), vault.index("TurnTowardsTravel(actualTravel, dt);"))
        self.assertLess(vault.index("if (!IsAlive) return true;"), vault.index("hitReceiver.Publish();"))
        # The shared damped helper finishes the actual transform rotation
        # before either receiver publishes. It cannot move the actor or tick AI.
        turning = between(BOT, "private void TurnTowardsTravel(", "private void ObserveOpponent(")
        self.assertIn("StepFacingYaw(transform.eulerAngles.y, wanted, ref facingYawVelocity, dt)", turning)
        self.assertIn("transform.rotation = Quaternion.Euler(0f, yaw, 0f);", turning)
        for forbidden in ("transform.position =", "capsule.Move(", "Physics.", "nextAttack =", "nextThink ="):
            self.assertNotIn(forbidden, turning)

    def test_disable_death_and_retirement_release_exact_query_owner(self):
        enabled = between(BOT, "private void SetNativeReceiverEnabled(bool value)",
                          "private void RetireUnusedPhysicalReceiver")
        self.assertLess(enabled.index("hitReceiver.SetActive(false)"), enabled.index("capsule.enabled = false"))
        death = between(BOT, "private void OnDied(", "private void OnDestroy()")
        self.assertIn("SetNativeReceiverEnabled(false);", death)
        retirement = between(BOT, "private void RetireUnusedPhysicalReceiver(", "private void EnsurePhysicalCombatBuffers")
        self.assertLess(retirement.index("hitReceiver.Dispose()"), retirement.index("capsule = null;"))
        self.assertIn("lastReceiverRetireFrame == Time.frameCount", retirement)
        self.assertIn("lastReceiverBuildFrame != Time.frameCount", BOT)
        self.assertIn("SourceRoot.gameObject.layer = authoredLayer;", HELPER)
        self.assertIn("private void OnSourceDied(AarisOfflineHealth _) => SetActive(false);", HELPER)
        self.assertIn("? hitReceiver.QueryCollider.gameObject.layer : gameObject.layer;", BOT)

    def test_only_exact_companion_is_exempt_from_environment_filters(self):
        self.assertIn("receiver.QueryCollider != candidate", HELPER)
        self.assertIn("receiver.SourceCapsule == source", HELPER)
        landing = between(SOURCE, "internal bool NativeRivalVaultLandingClear(", "private static Vector3 VaultFootprintOffset")
        self.assertIn("TryGetCanonicalSource(hit, out var source) && source == receiver", landing)
        self.assertIn("AarisRivalHitReceiver.IsQueryReceiver(obstacle)", BOT)
        self.assertEqual(PIER.count("AarisRivalHitReceiver.IsQueryReceiver("), 2)


if __name__ == "__main__":
    unittest.main()
