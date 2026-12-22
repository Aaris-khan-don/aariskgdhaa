#!/usr/bin/env python3
"""Android-only grenade root pooling guard: source-level, not Play Mode proof."""
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[2]
FRAG = (ROOT / "Assets/AarisWorld/Scripts/AarisOfflineFragGrenade.cs").read_text()
HUD = (ROOT / "Assets/AarisWorld/Scripts/AarisOfflineTacticalHUD.cs").read_text()


class AndroidFragVisualPool(unittest.TestCase):
    def test_bounded_pool_and_old_desktop_path(self):
        self.assertIn("private const int MaxPooledGrenades = 6;", FRAG)
        self.assertIn("new Stack<AarisOfflineFragGrenade>(MaxPooledGrenades)", FRAG)
        self.assertIn("RuntimeInitializeLoadType.SubsystemRegistration", FRAG)
        self.assertIn("#if UNITY_ANDROID && !UNITY_EDITOR", FRAG)
        throw = FRAG.split("public static AarisOfflineFragGrenade Throw(", 1)[1].split(
            "private static bool IsUrpFinish(", 1
        )[0]
        self.assertLess(throw.index("while (idleGrenades.Count > 0)"),
                        throw.index('new GameObject("Aaris_FragGrenade")'))
        pool_branch = throw.split("while (idleGrenades.Count > 0)", 1)[1].split("#endif", 1)[0]
        self.assertIn("reused.gameObject.SetActive(true);", pool_branch)
        self.assertIn("reused.Launch(reused.body, velocity, thrower);", pool_branch)
        self.assertNotIn("new GameObject(", pool_branch)
        self.assertNotIn("Instantiate(", pool_branch)
        self.assertIn('new GameObject("Aaris_FragGrenade")', throw)

    def test_reused_physics_and_collision_owner_are_reset(self):
        launch = FRAG.split("private void Launch(", 1)[1].split(
            "private void Update()", 1
        )[0]
        for check in (
            "detonateAt = Time.time + fuseSeconds;",
            "lastBounceAudio = -10f;",
            "detonated = false;",
            "armed = true;",
            "body.linearVelocity = velocity;",
            "body.angularVelocity = new Vector3(4f, 6f, 2f);",
            "Physics.IgnoreCollision(grenadeCollider, playerCapsule, true);",
        ):
            self.assertIn(check, launch)
        detonate = FRAG.split("private void Detonate()", 1)[1].split(
            "private bool HasBlastLineOfSight(", 1
        )[0]
        self.assertIn("idleGrenades.Count < MaxPooledGrenades", detonate)
        self.assertIn("body.linearVelocity = Vector3.zero;", detonate)
        self.assertIn("body.angularVelocity = Vector3.zero;", detonate)
        self.assertIn("body.isKinematic = true;", detonate)
        self.assertIn("gameObject.SetActive(false);", detonate)
        self.assertIn("idleGrenades.Push(this);", detonate)
        self.assertIn("Destroy(gameObject);", detonate)
        self.assertLess(detonate.index("blastTargets.Clear();", detonate.index("ApplyDamage(")),
                        detonate.index("idleGrenades.Push(this);"))
        self.assertIn("damageableScratch.Clear();", detonate)
        self.assertIn("owner = null;", detonate)

    def test_async_asset_preload_keeps_original_look(self):
        prewarm = FRAG.split("internal static IEnumerator PrewarmGrenadeAssets()", 1)[1].split(
            "#endif", 1
        )[0]
        self.assertIn("WaitForSecondsRealtime(2f)", prewarm)
        self.assertIn("TryStartOptionalLoadAsync<GameObject>(", prewarm)
        self.assertEqual(prewarm.count("TryStartOptionalLoadAsync<Material>("), 3)
        for request in ("model", "shell", "light", "metal"):
            self.assertIn("yield return " + request + ";", prewarm)
        self.assertLess(prewarm.index("yield return shell;"),
                        prewarm.index('"AarisCombat/Materials/FragGrenade-OliveLight"'))
        self.assertLess(prewarm.index("yield return light;"),
                        prewarm.index('"AarisCombat/Materials/FragGrenade-DarkMetal"'))
        gate = (ROOT / "Assets/AarisWorld/Scripts/AarisMobileStreamingFrameGate.cs").read_text()
        self.assertIn("Resources.LoadAsync<T>(path)", gate)
        self.assertIn("request.priority = -1;", gate)
        self.assertIn("StartCoroutine(AarisOfflineFragGrenade.PrewarmGrenadeAssets());", HUD)
        self.assertIn("GameObject imported = cachedGrenadePrefab;", FRAG)
        self.assertIn('Resources.Load<GameObject>("AarisCombat/FragGrenade")', FRAG)
        self.assertIn("ResolveGrenadeFinish(slots[i])", FRAG)

    def test_explosion_authority_and_geometry_unchanged(self):
        for clause in (
            "SphereCollider>();",
            "public const float PhysicalRadius = .13f;",
            "sphere.radius = PhysicalRadius;",
            "rigidbody.mass = 0.38f;",
            "rigidbody.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;",
            "Physics.OverlapSphereNonAlloc(blast, blastRadius,",
            "Physics.RaycastNonAlloc(ray, rays, length,",
            "entry.Key.ApplyDamage(entry.Value.amount, owner);",
            "rb.AddExplosionForce(340f, blast, blastRadius, 0.25f, ForceMode.Impulse);",
            "AarisFoliageReactions.NotifyExplosion(blast, foliageRadius);",
        ):
            self.assertIn(clause, FRAG)
        # Physics and the zero-allocation preview share the exact shell size;
        # the incoming hit cue must retain the explosion origin, not the thrower.
        preview = (ROOT / "Assets/AarisWorld/Scripts/AarisGrenadeTrajectory.cs").read_text()
        self.assertIn("AarisOfflineFragGrenade.PhysicalRadius", preview)
        self.assertIn("ApplyExplosionDamage(entry.Value.amount, owner, blast)", FRAG)
        foliage = ((ROOT / "Assets/AarisWorld/Scripts") / "AarisFoliageReactions.cs").read_text()
        notify = foliage.split("internal static void NotifyExplosion(", 1)[1].split(
            "\n        }", 1)[0]
        self.assertLess(notify.index("AarisAudioDirector.GrenadeExplosion(position);"),
                        notify.index("if (AddExplosion(position, radius) >= 0)"))


    def test_idle_trajectory_reset_skips_native_state_reads(self):
        source = (ROOT / "Assets/AarisWorld/Scripts/AarisGrenadeTrajectory.cs").read_text()
        awake = source.split("private void Awake()", 1)[1].split("private void LateUpdate()", 1)[0]
        self.assertLess(awake.index("arc.enabled = false;"), awake.index("if (shader == null)"))
        self.assertIn("impact.SetActive(false);", awake)
        refresh = source.split("public void RefreshPreview()", 1)[1].split("private bool BlockedRelease", 1)[0]
        self.assertLess(refresh.index("VisiblePointCount = used;"), refresh.index("arc.enabled = true;"))
        self.assertLess(refresh.index("VisiblePointCount = used;"), refresh.index("impact.SetActive(HasImpact);"))
        reset = source.split("public void ResetForNewMatch()", 1)[1].split("private void HidePreview()", 1)[0]
        self.assertLess(reset.index("nextRefresh = 0f;"), reset.index("HidePreview();"))
        hide = source.split("private void HidePreview()", 1)[1].split("private void OnDisable()", 1)[0]
        guard = hide.index("if (VisiblePointCount == 0) return;")
        for token in ("arc != null", "impact != null", "arc.enabled = false;",
                      "impact.SetActive(false);", "HasImpact = false;",
                      "VisiblePointCount = 0;", "PredictedImpact = Vector3.zero;"):
            self.assertGreater(hide.index(token), guard)

    def test_reused_grenade_releases_old_ignored_owner(self):
        launch = FRAG.split("private void Launch(", 1)[1].split("private void ClearIgnoredThrower(", 1)[0]
        clear = FRAG.split("private void ClearIgnoredThrower(", 1)[1].split("private void Update()", 1)[0]
        self.assertLess(launch.index("ClearIgnoredThrower();"), launch.index("owner = thrower;"))
        self.assertIn("ignoredThrower = playerCapsule;", launch)
        self.assertIn("Physics.IgnoreCollision(grenadeBodyCollider, ignoredThrower, false);", clear)
        self.assertIn("ignoredThrower = null;", clear)
        self.assertIn("ClearIgnoredThrower();\n            owner = null;", FRAG)

if __name__ == "__main__":
    unittest.main()
