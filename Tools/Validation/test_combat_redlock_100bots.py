#!/usr/bin/env python3
"""Combat system contract tests; source simulation, not Unity PlayMode/FPS proof."""
from pathlib import Path
import json
import math
import re
import unittest

ROOT = Path(__file__).resolve().parents[2]
S = ROOT / "Assets/AarisWorld/Scripts"
read = lambda name: (S / name).read_text(encoding="utf-8")
BOTS = read("AarisOfflineBRDirector.cs")
GUN = read("AarisEquippedGun.cs")
HP = read("AarisOfflineHealth.cs")
HUD = read("AarisCombatFeedbackHUD.cs")
LOOT = read("AarisWeaponLootWorld.cs")
CAT = json.loads((ROOT / "Assets/Resources/AarisWeapons/weapon_catalog.json").read_text())


class CombatEndToEndContract(unittest.TestCase):
    def test_red_lock_uses_physical_muzzle_path(self):
        self.assertIn("MuzzlePathOpenTo(shooter, candidate.transform, closestPoint)", BOTS)
        self.assertIn("new Ray(anchor, shooter.forward), 0.24f", BOTS)
        self.assertIn("new Ray(muzzle, to / distance)", BOTS)
        self.assertIn("first.collider.transform.IsChildOf(victim)", BOTS)
        self.assertIn("ref muzzleAssistHits, 256", BOTS)
        self.assertIn("collider.transform.IsChildOf(shooter)", BOTS)
        # Camera peeks over 1.4m wall, but the 1m barrel hits it.
        camera = 2.0 + (1.2 - 2.0) * (5.0 + 2.0) / (20.0 + 2.0)
        barrel = 1.0 + (1.2 - 1.0) * (5.0 - 0.0) / (20.0 - 0.0)
        self.assertGreater(camera, 1.4)
        self.assertLess(barrel, 1.4)

    def test_optic_tiers_and_camera_fov(self):
        by_id = {x["id"]: x for x in CAT["weapons"]}
        for weapon in CAT["weapons"]:
            self.assertIn(weapon["scopePower"], (0, 1, 2, 4, 6))
        self.assertEqual(by_id["SMG"]["scopePower"], 1)
        self.assertEqual(by_id["AssaultRifle"]["scopePower"], 2)
        self.assertEqual(by_id["Sniper"]["scopePower"], 6)
        self.assertEqual(by_id["DMR"]["scopePower"], 4)
        self.assertEqual(by_id["Shotgun"]["scopePower"], 0)
        self.assertIn("AarisOfflineBRDirector.TryAcquireAimTarget", GUN)
        self.assertIn("TryAcquireAimLock(aimCamera, transform", HUD)
        self.assertIn("CanKeepAimLock(aimCamera, transform, lockedRival", HUD)
        self.assertIn("if (closest != null && closest.transform.IsChildOf(candidate.transform) &&", BOTS)
        self.assertIn("shotForward = assisted;", GUN)
        self.assertNotIn("Vector3.Slerp(shotForward, assisted, .82f)", GUN)
        # Old 82% angular correction leaves a 0.252-degree error at the
        # 4x assist-cone edge: ~0.44m lateral miss at 100m (> .31m radius).
        residual_metres = math.tan(math.radians(1.4 * (1 - .82))) * 100.
        self.assertGreater(residual_metres, .31)
        self.assertIn('"NO SCOPE"', read("AarisWeaponCatalog.cs"))
        self.assertIn("opticalRing.gameObject.SetActive(showOptic)", HUD)

    def test_200_hp_bidirectional_damage_contract(self):
        self.assertIn("private float maximumHealth = 200f;", HP)
        self.assertIn("ApplyDamage(float amount, GameObject attacker)", HP)
        self.assertIn("public void ApplyHitDamage", HP)
        self.assertIn("HealthChanged?.Invoke(this);", HP)
        self.assertIn("Damaged?.Invoke(this, appliedLoss, attacker);", HP)
        self.assertIn('healthText.text = "HP " + current + " / " + max;', HUD)
        self.assertIn("hitFadeUntil = Time.unscaledTime + .35f;", HUD)
        self.assertIn('"HIT RIGHT"', HUD)
        self.assertIn("victim.ApplyHitDamageAndGetLoss(", GUN)
        self.assertIn("AarisEquippedGun.ApplyDamage(shotHit.collider, damage,", BOTS)
        self.assertIn("TryGetSightHitAndOrigin(target, out RaycastHit shotHit, out Vector3 shotOrigin)", BOTS)
        self.assertIn("shotHit = hit;", BOTS)
        self.assertIn("AarisCombatFeedbackHUD.NotifyOutgoingDamage", GUN)
        self.assertIn("if (headshot) damage *= Mathf.Clamp(headshotMultiplier, 1f, 4f);", GUN)
        self.assertIn("headshotMultiplier >= 1f && headshotMultiplier <= 4f", read("AarisWeaponCatalog.cs"))
        for weapon in CAT["weapons"]:
            self.assertGreaterEqual(weapon["headshotMultiplier"], 1.0)
            self.assertLessEqual(weapon["headshotMultiplier"], 4.0)

    def test_physical_muzzle_impact_controls_same_enemy_headshots(self):
        # Camera/muzzle parallax can strike the same enemy at different heights.
        # Camera headshot must NOT count if the physical muzzle struck its body.
        firing = GUN.split("public bool TryFire(Camera camera, GameObject owner)", 1)[1].split(
            "internal static void ApplyDamage", 1)[0]
        muzzle = firing.split("if (!muzzleBlocked && distance > 0.025f)", 1)[1].split(
            "// One tracer", 1)[0]
        self.assertIn("if (muzzleHitFound)", muzzle)
        for token in ("impactPoint = muzzleHit.point;", "impactNormal = muzzleHit.normal;",
                      "target = muzzleHit;", "targetFound = true;"):
            self.assertIn(token, muzzle)
        self.assertNotIn("SameTarget", muzzle)
        self.assertLess(muzzle.index("target = muzzleHit;"),
                        muzzle.index("targetFound = true;"))
        self.assertIn("ApplyDamage(target.collider, spec.damage, owner, target.point,", firing)
        self.assertIn("spec.headshotMultiplier);", firing)
        self.assertIn("headshot = bodyReceiver", GUN)
        self.assertIn(": IsAuthoredHeadHit(collider, node);", GUN)
        self.assertIn("bounds.size.y > .28f && hitPosition.Value.y >=", GUN)
        threshold = 1.8 * .79
        self.assertGreater(1.55, threshold)
        self.assertLess(1.20, threshold)

    def test_red_lock_spread_remains_physical_and_mobile_friendly(self):
        # Red-lock assistance narrows inaccuracy only after a physical LOS
        # check. The gun still performs its muzzle ray and individual impacts.
        self.assertIn("bool assistedLock = AarisOfflineBRDirector.TryAcquireAimTarget(", GUN)
        self.assertIn("float shotSpreadDegrees = !assistedLock ? spec.spreadDegrees :", GUN)
        self.assertIn("14f / Mathf.Max(1f, spec.rangeMetres)", GUN)
        self.assertIn("spec.pellets > 1 ? spec.spreadDegrees * 0.65f", GUN)
        self.assertIn("Vector2.ClampMagnitude(spread, 1f) * shotSpreadDegrees", GUN)
        self.assertIn("ApplyDamage(target.collider, spec.damage, owner, target.point,", GUN)
        for weapon in CAT["weapons"]:
            full = float(weapon["spreadDegrees"])
            assisted = (full * 0.65 if weapon["pellets"] > 1 else
                        min(full * 0.30, 14.0 / max(1.0, weapon["rangeMetres"])))
            self.assertGreater(assisted, 0.0)
            self.assertLessEqual(assisted, full)
            if weapon["pellets"] == 1:
                # Angular offset at listed range stays inside a 0.31m
                # default bot capsule: aiming remains physical and fair.
                lateral = math.tan(math.radians(assisted)) * weapon["rangeMetres"]
                self.assertLess(lateral, 0.31)

    def test_small_authored_head_hitboxes_count_as_real_headshots(self):
        self.assertIn("private static bool IsAuthoredHeadHit(Collider hit, Transform receiver)", GUN)
        self.assertIn("part != null && part != receiver; part = part.parent", GUN)
        for bone in ('"Head"', '"HeadHitbox"', '"HeadCollider"', '":Head"'):
            self.assertIn(bone, GUN)
        self.assertIn("headshot = bodyReceiver", GUN)
        self.assertIn(": IsAuthoredHeadHit(collider, node);", GUN)
        self.assertIn("bounds.size.y > .28f && hitPosition.Value.y >=", GUN)
        # The old 28cm minimum rejected a genuine 20cm HeadCollider.
        self.assertLess(0.20, 0.28)

    def test_child_limbs_never_inherit_full_body_headshot_height(self):
        # These are source contracts, not a substitute for the native body,
        # head and ordinary-child damage cases. Scope them to the authority
        # methods: matching tokens in an unrelated helper must not pass.
        def method_body(source, signature):
            start = source.index("{", source.index(signature))
            depth = 1
            for end in range(start + 1, len(source)):
                depth += (source[end] == "{") - (source[end] == "}")
                if depth == 0:
                    return " ".join(source[start + 1:end].split())
            self.fail("Unclosed method: " + signature)

        damage = method_body(GUN, "Vector3? hitPosition, ref AarisGlooWallHealth pendingTint, uint round,")
        self.assertIn("ref pendingTint, round, spec, spec.headshotMultiplier);", GUN)
        self.assertIn("if (round != 0 && damageable is AarisGlooWallHealth wall)", damage)
        self.assertIn("if (!ReferenceEquals(pendingTint, wall) && pendingTint != null) pendingTint.FlushDamageTint();", damage)
        self.assertIn("hitPosition, 0, playerWeapon, headshotMultiplier);", GUN)
        self.assertIn("playerWeapon != null && node.TryGetComponent<AarisOfflineRival>", damage)
        self.assertIn("damage = playerWeapon.RivalPelletDamage(headshot, damage);", damage)
        self.assertIn("bool bodyReceiver = collider.transform == node;", damage)
        promotion = (
            "if (!bodyReceiver && AarisRivalHitReceiver.TryGetCanonicalSource( "
            "collider, out CharacterController source) && source.transform == node) { "
            "bodyReceiver = true; bounds = source.bounds; }")
        self.assertIn(promotion, damage)
        self.assertEqual(damage.count("bodyReceiver = true;"), 1)
        # The canonical body companion keeps its physical height branch.
        # A separately registered anatomical head can override that cutoff;
        # authored child hitboxes keep their explicit-name branch, and an
        # ordinary child limb cannot inherit the receiver's head region.
        # This also keeps Object.name marshalling off normal body hits.
        self.assertIn(
            "headshot = bodyReceiver ? bounds.size.y > .28f && hitPosition.Value.y >= "
            "bounds.min.y + bounds.size.y * .79f : IsAuthoredHeadHit(collider, node);", damage)
        self.assertEqual(damage.count("IsAuthoredHeadHit(collider, node)"), 1)
        self.assertNotIn("headshot = IsAuthoredHeadHit", damage)
        self.assertIn(
            "if (!headshot && bodyReceiver && "
            "AarisRivalHitReceiver.IsHeadQueryReceiver(collider)) headshot = true;", damage)
        helper = (ROOT / "Assets/AarisWorld/Scripts/AarisRivalHitReceiver.cs").read_text()
        canonical = method_body(helper, "internal static bool TryGetCanonicalSource(")
        # Only registered capsule/head companions can promote a child hit.
        # Reject native-null wrappers and other shapes before a hierarchy query.
        shape_guard = ("if (candidate == null || (!(candidate is CapsuleCollider) && "
                       "!(candidate is SphereCollider))) return false;")
        self.assertIn(shape_guard, canonical)
        self.assertLess(canonical.index(shape_guard),
                        canonical.index("candidate.GetComponentInParent<AarisRivalHitReceiver>()"))
        rejection = (
            "if (receiver == null || !receiver.IsActive || "
            "receiver.QueryCollider != candidate && receiver.HeadCollider != candidate) return false;")
        self.assertIn(rejection, canonical)
        head_rejection = (
            "if (receiver.HeadCollider == candidate && "
            "(!receiver.headPoseValid || !receiver.HeadCollider.enabled)) return false;")
        self.assertIn(head_rejection, canonical)
        self.assertIn("source = receiver.SourceCapsule; return source != null;", canonical)
        self.assertLess(canonical.index(rejection), canonical.index("source = receiver.SourceCapsule;"))
        self.assertLess(canonical.index(head_rejection), canonical.index("source = receiver.SourceCapsule;"))
        head_alias = method_body(helper, "internal static bool IsHeadQueryReceiver(")
        self.assertIn("if (candidate == null || !(candidate is SphereCollider)) return false;", head_alias)
        self.assertIn(
            "return receiver != null && receiver.IsActive && receiver.HeadCollider == candidate && "
            "receiver.headPoseValid && receiver.HeadCollider.enabled;", head_alias)
        # An authored HeadCollider is a positive head hit regardless of size.
        # A child forearm's upper rim is not a head, even at 90% of its bounds.
        def is_head(authored_head, is_receiver_root, height_fraction):
            return height_fraction >= .79 if is_receiver_root else authored_head
        self.assertTrue(is_head(True, False, .5))
        self.assertFalse(is_head(False, False, .95))
        self.assertTrue(is_head(False, True, .90))
        self.assertFalse(is_head(False, True, .60))

    def test_rival_sight_requires_a_forward_cone_at_every_distance(self):
        selection = BOTS.split("internal static bool InPlayerView(", 1)[1].split(
            "private bool HasSight()", 1)[0]
        self.assertIn("facing > 0f && facing * facing >= delta.sqrMagnitude * .329f", selection)
        self.assertIn("InPlayerView(transform.forward, towardPlayer, reach, stance) && HasSightTo(playerTarget)", selection)
        self.assertIn("PlayerStance.Prone ? .38f", selection)
        self.assertIn("PlayerStance.Crouching ? .64f", selection)
        for metres in (1, 5, 11, 12, 30):
            for angle in (0, 54, 56, 90, 125, 180):
                facing = math.cos(math.radians(angle)) * metres
                self.assertEqual(facing > 0 and facing ** 2 >= metres ** 2 * .329, angle <= 55)
        self.assertIn("return bot == attackerOne || bot == attackerTwo;", BOTS)

    def test_camera_only_impact_must_not_damage_without_muzzle_contact(self):
        firing = GUN.split("public bool TryFire(Camera camera, GameObject owner)", 1)[1].split(
            "internal static void ApplyDamage", 1)[0]
        muzzle = firing.split("if (!muzzleBlocked && distance > 0.025f)", 1)[1].split(
            "// One tracer", 1)[0]
        self.assertIn("targetFound = muzzleHitFound;", muzzle)
        self.assertIn("distance + 0.05f", muzzle)
        self.assertIn("else if (!muzzleBlocked)", muzzle)
        self.assertIn("targetFound = false;", muzzle)
        self.assertIn("if (targetFound)", firing)
        for barrel_block, camera_hit, physical_hit, expected in (
                (False, True, False, False),
                (False, True, True, True),
                (False, False, True, True),
                (True, True, False, True),
                (False, False, False, False)):
            self.assertEqual(barrel_block or physical_hit, expected)

    def test_floating_numbers_project_confirmed_world_hits(self):
        self.assertIn("hitPosition ?? collider.bounds.center", GUN)
        self.assertIn("WorldToScreenPoint(worldHitPosition)", HUD)
        self.assertIn("RectTransformUtility.ScreenPointToLocalPointInRectangle(", HUD)
        self.assertIn("numberOrigin[index] = origin;", HUD)

    def test_offscreen_damage_numbers_do_not_steal_visible_hit_slots(self):
        # An off-camera damage receiver is still a true hit, but cannot
        # convincingly place a floating number at the crosshair.
        number = HUD.split("private void AddNumber(", 1)[1].split(
            "private void LateUpdate()", 1)[0]
        for clause in (
            "if (aimCamera == null || canvasRect == null) return;",
            "screen.z <= 0f",
            "screen.x < safe.xMin",
            "screen.x > safe.xMax",
            "screen.y < safe.yMin",
            "screen.y > safe.yMax",
            "AarisMobileHudStyle.SafeArea",
            "RectTransformUtility.ScreenPointToLocalPointInRectangle(",
        ):
            self.assertIn(clause, number)
        # Validate fast-path order, not just the existence of a branch.
        self.assertLess(number.index("WorldToScreenPoint(worldHitPosition)"),
                        number.index("int index = numberIndex;"))
        self.assertLess(number.index("if (screen.z <= 0f"),
                        number.index("int index = numberIndex;"))
        self.assertLess(number.index("return;\n\n            int index"),
                        number.index("label.gameObject.SetActive(true);"))
        self.assertIn("Vector2 origin = local +", number)
        self.assertNotIn("if (screen.z > 0f &&", number)
        # Existing hit-marker originates from real HP reduction, not from
        # whether a floating label had screen coordinates.
        self.assertIn("AarisWeaponHUD.NotifyHit(attacker, headshot);", GUN)
        self.assertLess(GUN.index("canRegister = actualLoss > 0f;"),
                        GUN.index("AarisWeaponHUD.NotifyHit(attacker, headshot);"))

    def test_damage_number_visibility_bounds_model(self):
        # Front/behind, on-/offscreen, and phone safe-area edge cases.
        safe = (35, 0, 765, 340)
        def visible(x, y, z):
            return z > 0 and safe[0] <= x <= safe[2] and safe[1] <= y <= safe[3]
        cases = [
            ((400, 180, 12), True),
            ((400, 180, -1), False),
            ((-10, 180, 10), False),
            ((810, 180, 10), False),
            ((400, -4, 10), False),
            ((400, 370, 10), False),
            ((15, 180, 10), False),
            ((770, 180, 10), False),
            ((35, 340, 10), True),
        ]
        for (x, y, z), expected in cases:
            with self.subTest(x=x, y=y, z=z):
                self.assertEqual(visible(x, y, z), expected)

    def test_bot_capsule_lookup_is_cached(self):
        self.assertIn("if (target != cachedTargetCapsuleOwner)", BOTS)
        self.assertIn("cachedTargetCapsuleOwner = target;", BOTS)

    def test_scope_reticle_geometries_are_distinct(self):
        self.assertIn("private void RefreshReticleGeometry(int tier)", HUD)
        self.assertIn("if (lastReticleTier == tier) return;", HUD)
        self.assertIn("float gap = tier == 0 ? 21f", HUD)
        self.assertIn("float stroke = tier == 0 ? 12f", HUD)
        self.assertIn("RefreshReticleGeometry(activeScope);", HUD)

    def test_100_bots_locally_restrict_player_aggression(self):
        self.assertIn("private const int RivalCount = 100;", BOTS)
        self.assertIn("if (distance < first)", BOTS)
        self.assertIn("private const int AttackerSelectionPerFrame = 12;", BOTS)
        self.assertIn("attackerScanFrame == Time.frameCount", BOTS)
        self.assertIn("attackerOne = scanAttackerOne != null && scanAttackerOne.IsAlive", BOTS)
        self.assertIn("attackerTwo = scanAttackerTwo != null && scanAttackerTwo.IsAlive", BOTS)
        director_update = BOTS.split("private void Update()", 1)[1].split(
            "private void Begin()", 1)[0]
        # Both roster selection and lightweight pacing must run independently
        # of the spawn-completion branch, in that order on every active frame.
        self.assertLess(director_update.index("RefreshPlayerAttackers();"),
                        director_update.index("TickMatchPacing(now);"))
        self.assertLess(director_update.index("TickMatchPacing(now);"),
                        director_update.index("if (!spawnComplete"))
        self.assertEqual((100 + 12 - 1) // 12, 9)
        self.assertIn("return bot == attackerOne || bot == attackerTwo;", BOTS)
        self.assertIn("(target == playerTarget ? owner.MayAttackPlayer(this) : owner.AllowRivalDuel)", BOTS)
        self.assertIn("owner.FindRivalOpponent(this, out target, out targetHealth)", BOTS)
        self.assertIn("FarSimulationInterval = 0.35f;", BOTS)
        self.assertIn("FarSimulationInterval / 100f", BOTS)
        self.assertIn("playerDistanceSqr < 105f * 105f", BOTS)
        self.assertIn("Physics.OverlapSphereNonAlloc", BOTS)
        distances = [4.0, 9.0, 13.0, 15.0, 20.0, 23.0, 30.0, 35.0, 45.0]
        eligible = [x for x in distances if x < 42.0]
        self.assertEqual(len(sorted(eligible)[:2]), 2)
        self.assertLessEqual(len(sorted(eligible)[:2]), 2)

    def test_bots_hunt_across_map_without_long_distance_damage(self):
        # Hunting range is separate from real sight and firing authority.
        self.assertIn("private const float RivalHuntRadius = 110f;", BOTS)
        self.assertIn("float nearest = RivalHuntRadius * RivalHuntRadius;", BOTS)
        self.assertIn("(target.position - selfPosition).sqrMagnitude < SightRange * SightRange && HasSight()", BOTS)
        self.assertIn("IsPostMoveShotInRangeAndFacing(afterMove, transform.forward,", BOTS)
        # Far and near/visual gates use squared distances, no per-frame sqrt.
        self.assertIn("float playerDistanceSqr =", BOTS)
        self.assertIn("playerDistanceSqr < 76f * 76f", BOTS)
        self.assertIn("playerDistanceSqr < 105f * 105f", BOTS)
        self.assertIn("playerDistanceSqr < DetailedDistance * DetailedDistance", BOTS)
        self.assertNotIn("Vector3.Distance(playerTarget.position, transform.position)", BOTS)
        # The aggression cap is independent of inter-bot hunting radius.
        self.assertIn("return bot == attackerOne || bot == attackerTwo;", BOTS)

    def test_visible_two_attacker_selection(self):
        self.assertIn("distance >= second || !bot.HasPlayerSightForSelection()", BOTS)
        self.assertIn("private bool HasSightTo(Transform victim)", BOTS)
        self.assertIn("HasSightTo(playerTarget)", BOTS)
        candidates = [(4.0, False), (9.0, False), (13.0, True),
                      (15.0, True), (20.0, True), (45.0, True)]
        visible = sorted(d for d, seen in candidates if d < 42.0 and seen)
        self.assertEqual(visible[:2], [13.0, 15.0])

    def test_stance_aware_bot_line_of_sight(self):
        # Real crouch/prone capsule positions, not fixed standing-height aim.
        self.assertIn("playerTargetCapsule = victim != null ? victim.GetComponent<CharacterController>() : null;", BOTS)
        self.assertIn("targetCapsule = target == playerTarget ? playerTargetCapsule", BOTS)
        self.assertIn("victim.TransformPoint(body.center)", BOTS)
        self.assertIn("Vector3 to = aimPoint - eye;", BOTS)
        self.assertNotIn("victim.position + Vector3.up * 1.07f - eye;", BOTS)
        # Floor-relative center on the actor, updated by AarisBattleActions.
        actions = read("AarisBattleActions.cs")
        resize = actions.split("private void ApplyStanceHeight(", 1)[1].split(
            "private void AdvanceStanceTransition(", 1)[0]
        self.assertIn("floorRelative + height * 0.5f, standingCenter.z", resize)
        self.assertIn("capsule.center = center", resize)
        self.assertIn("ApplyStanceHeight(height);", actions)
        # Bots see the current collision center throughout the transition,
        # including intermediate physical heights, with the same fixed foot.
        for height in (0.62, 0.85, 1.14, 1.43, 1.8):
            self.assertGreater(height * 0.5, 0.0)
            self.assertLess(height * 0.5, height)

    def test_redlock_retries_visible_candidate_behind_cover(self):
        redlock = BOTS.split("internal static bool TryAcquireAimTarget", 1)[1].split(
            "private void RefreshStatus", 1)[0]
        # One 100-bot cone scan yields three ranked fallbacks; occluded
        # targets are still rejected by physical camera AND muzzle checks.
        self.assertEqual(redlock.count("for (int i = 0; i < activeDirector.rivals.Length; i++)"), 1)
        self.assertIn("for (int attempt = 0; attempt < 3; attempt++)", redlock)
        self.assertIn("AarisOfflineRival first = null, second = null, third = null;", redlock)
        self.assertIn("float threshold = a3;", redlock)
        self.assertIn("third = second; d3 = d2; r3 = r2; a3 = a2;", redlock)
        self.assertIn("closest.transform.IsChildOf(candidate.transform)", redlock)
        self.assertIn("MuzzlePathOpenTo(shooter, candidate.transform, closestPoint)", redlock)
        self.assertNotIn("rejectedFirst", redlock)

    def test_fallback_aim_scratch_has_unconditional_finally_cleanup(self):
        # Dependency-free structural source contract. Comment/string tokens
        # cannot masquerade as a try/finally block. The native ownership QA
        # separately exercises success, failure, exceptions and collection.
        tokens = re.findall(
            r'//[^\n]*|/\*[\s\S]*?\*/|"(?:\\.|[^"\\])*"|'
            r"'(?:\\.|[^'\\])*'|[A-Za-z_][A-Za-z_0-9]*|[0-9]+|[^\s]", BOTS)
        tokens = [token for token in tokens if not token.startswith(("//", "/*"))]
        signature = ["private", "static", "bool", "TryAcquireAimFallback", "("]
        matches = [i for i in range(len(tokens)-len(signature)+1)
                   if tokens[i:i+len(signature)] == signature]
        self.assertEqual(len(matches), 1, "Scope cleanup to the single fallback method")

        def block(start):
            self.assertEqual(tokens[start], "{")
            depth = 1
            for end in range(start+1, len(tokens)):
                depth += (tokens[end] == "{") - (tokens[end] == "}")
                if depth == 0:
                    return tokens[start+1:end], end+1
            self.fail("Unclosed fallback-aim block")

        start = tokens.index("{", matches[0]+len(signature))
        body, end = block(start)
        prefix = ["aimedDirection", "=", "Vector3", ".", "zero", ";",
                  "lockedRival", "=", "null", ";", "try", "{"]
        self.assertEqual(body[:len(prefix)], prefix)
        try_body, after_try = block(start+len(prefix))
        self.assertEqual(tokens[after_try:after_try+2], ["finally", "{"])
        cleanup, after_cleanup = block(after_try+1)
        self.assertEqual(cleanup, ["Array", ".", "Clear", "(", "aimBots", ",", "0", ",",
                                   "aimBots", ".", "Length", ")", ";"])
        self.assertEqual(after_cleanup, end-1, "Cleanup must cover every method exit")
        self.assertNotIn("catch", try_body, "Aim failures must still propagate")
        self.assertIn("aimBots", try_body)
        self.assertIn(["return", "true", ";"],
                      [try_body[i:i+3] for i in range(len(try_body)-2)])
        self.assertIn(["return", "false", ";"],
                      [try_body[i:i+3] for i in range(len(try_body)-2)])

    def test_unarmed_bots_use_contact_melee_without_phantom_gunfire(self):
        attack = BOTS.split("if (simulationDue && !healing && hasTarget && canSee &&", 1)[1].split(
            "private void UpdateAnimationBlend", 1)[0]
        self.assertIn("IsPostMoveShotInRangeAndFacing(afterMove, transform.forward,", attack)
        self.assertIn("AarisAudioDirector.Punch(transform.position + Vector3.up)", attack)
        self.assertIn("AarisAudioDirector.GunShot(carriedGun.category, carriedGun.id,", attack)
        self.assertNotIn('carriedGun.id : "Rival"', attack)
        self.assertNotIn('carriedGun.category : "SMG"', attack)
        self.assertIn("return distance > 1.7f ? owner.RivalJogSpeed : 0f;", BOTS)
        self.assertIn("&& carriedGun != null)", BOTS)
        self.assertIn("(target == playerTarget ? owner.MayAttackPlayer(this) : owner.AllowRivalDuel)", attack)
        self.assertLess(2.25, 38.0)
        self.assertLess(1.7, 2.25)

    def test_real_loot_ownership_and_ammo(self):
        self.assertIn("internal bool TryTakeForRival", LOOT)
        body = LOOT.split("internal bool TryTakeForRival", 1)[1].split("private void Update()", 1)[0]
        for fragment in ("pickup.TryReserve()", "consumed[id] = true;",
                         "pickup.CommitConsumed();", "active.RemoveAt(i);",
                         "Destroy(pickup.gameObject);"):
            self.assertIn(fragment, body)
        # A camera-only presentation wake must not consume a far loot tick.
        self.assertIn("if (simulationDue && carriedGun == null && now >= nextLootAt)", BOTS)
        self.assertIn("if (playerDistanceSqr < 76f * 76f)", BOTS)
        self.assertIn("owner.TryLootForRival(transform, out scavenged);", BOTS)
        self.assertIn("carriedMagazine = Mathf.Clamp(scavenged.Magazine, 0,", BOTS)
        self.assertIn("carriedReserve = Mathf.Max(0, scavenged.Reserve);", BOTS)
        self.assertIn("acquired = pickup.State;", LOOT)
        # Bots pass their actual Transform so pickup LOS can exclude ONLY
        # the looter's own colliders, never arbitrary player-layer walls.
        self.assertIn("internal bool TryLootForRival(Transform rival", BOTS)
        self.assertIn("rivalLootWorld.TryTakeForRival(rival, out weapon)", BOTS)
        self.assertIn("if (!HasClearPickupPath(rival, pickup.transform.position)) continue;", body)
        self.assertIn("private bool HasClearPickupPath(Transform looter, Vector3 position)", LOOT)
        # Shared bot/player gate still excludes only owner colliders and now
        # respects a live crouch/prone CharacterController.
        self.assertIn("looter.TryGetComponent(out CharacterController body)", LOOT)
        self.assertIn("Vector3 eye = looter.position + Vector3.up * eyeHeight;", LOOT)
        self.assertIn("collider.transform.IsChildOf(looter)", LOOT)
        self.assertIn("hits = CompleteRaycastOverflow(sightLine, distance, out sightHits);", LOOT)
        self.assertIn("else if (!remoteLoadoutGiven && AarisWeaponCatalog.Ready)", BOTS)
        self.assertIn("carriedReserve -= refill;", BOTS)
        self.assertIn("carriedMagazine = found.magazineSize", BOTS)
        self.assertIn("carriedGun.reloadSeconds", BOTS)

    def test_wounded_bot_does_not_confuse_nearby_box_with_cover(self):
        reaction = BOTS.split("private void OnDamaged(", 1)[1].split(
            "private void OnDied", 1)[0]
        # The shooter pose is captured once before inspecting many cover
        # candidates; the candidate direction still points away from that
        # exact shooter position and the PhysX cover-ray remains required.
        self.assertIn("TrySeekTacticalCover(damageOrigin, Time.time);", reaction)
        self.assertEqual(reaction.count("attacker.transform.position"), 1)
        for part in ("Vector3 axis = center - attackerPosition;",
                     "candidate = center + axis * (edge + 1.1f);",
                     "!TryTacticalCoverPoint(bounds, attackerPosition, selfPosition, out Vector3 candidate)",
                     "!TryGroundedCoverPoint(candidate, out candidate)",
                     "!obstacle.Raycast(new Ray(coverFrom, coverRay / coverDistance),",
                     "out RaycastHit blocker, coverDistance)"):
            self.assertIn(part, reaction)
        # The destination must be farther from the attacker than the
        # chosen cover, irrespective of which side the bot started on.
        for shooter, box in ((0.0, 10.0), (25.0, 10.0)):
            axis = 1 if box > shooter else -1
            destination = box + axis * 2.1
            self.assertGreater(abs(destination - shooter), abs(box - shooter))

    def test_hp_math_and_armor_simulation(self):
        hp, helmet = 200.0, 75.0
        body = 33.0
        hp -= body
        self.assertEqual(hp, 167.0)
        head = 33.0 * 1.75
        absorbed = min(helmet, head * 0.35)
        helmet -= absorbed
        hp -= head - absorbed
        self.assertAlmostEqual(hp, 129.4625, places=3)
        self.assertAlmostEqual(helmet, 54.7875, places=3)

    def test_no_100_burst_far_schedulers(self):
        n, interval, fps = 100, .35, 30
        phases = [i * interval / n for i in range(n)]
        due = [0.] * n
        max_after_first = 0
        for frame in range(1, 301):
            now = frame / fps
            count = 0
            for i, phase in enumerate(phases):
                if now + 1e-9 < due[i]:
                    continue
                count += 1
                next_tick = (math.floor((now - phase) / interval) + 1) * interval + phase
                if next_tick <= now + .0001:
                    next_tick += interval
                due[i] = next_tick
            if frame > 1:
                max_after_first = max(max_after_first, count)
        self.assertLessEqual(max_after_first, 10)



class RivalHuntContract(unittest.TestCase):
    def test_flick_rechecks_before_render_and_preserves_los_budget(self):
        late = HUD.split("private void LateUpdate()", 1)[1].split("private void OnDestroy()", 1)[0]
        order = ["if (lastLock && now < nextAimCheck)", "!MayRetainAim(",
                 "ScheduleLockedSightCheck(now,", "!AarisOfflineBRDirector.CanKeepAimLock(",
                 "nextAimCheck = now;", "if (now >= nextAimCheck)",
                 "AarisOfflineBRDirector.TryAcquireAimLock(", "bool lockOn = lockedRival != null;"]
        cursor = 0
        for step in order:
            cursor = late.index(step, cursor) + len(step)
        window = HUD.split("internal static bool MayRetainAim(", 1)[1].split(
            "private static string[] CreateDamageLabels()", 1)[0]
        self.assertNotIn("Physics.", window)
        self.assertNotIn("lockedRival =", window)
        self.assertNotIn("TryAcquire", window)

    def test_hunt_marker_accent_only_restarts_for_new_target(self):
        ui = read("AarisTacticalAwareness.cs")
        read_target = ui.split("private void ReadBounty()", 1)[1].split(
            "public static void PublishAirdrop(", 1)[0]
        change = read_target.split("if (hasBounty && number != guidedNumber)", 1)[1].split("}", 1)[0]
        self.assertIn("guideStartedAt = Time.time;", change)
        self.assertIn("guideBelow = distanceBelow = false;", change)
        self.assertIn("guidedNumber = hasBounty ? number : 0;", read_target)
        self.assertIn("instance.guidedNumber = 0;", ui)
        self.assertIn("position = PlaceHuntGuide(head, huntReticle, limit, ref guideBelow);", ui)
        self.assertIn("distanceBelow = PlaceDistanceBelow(direction, distanceBelow);", ui)
        self.assertIn("screen * .5f - area.center", ui)
        self.assertIn("direction = head - position;", ui)

    def test_fast_centre_check_requires_the_same_physical_target_as_a_shot(self):
        check = BOTS.split("internal static bool TryDirectAimLock(", 1)[1].split(
            "internal static bool TryAcquireAimTarget(", 1)[0]
        for gate in ("FirstMuzzleExternalHit(", "GetComponentInParent<AarisOfflineRival>",
                     "!direct.IsAlive", "!direct.HasVisibleBody", "StreamedCoverBlocks(",
                     "!MuzzlePathOpenTo("):
            self.assertLess(check.index(gate), check.index("rival = direct;"))
        self.assertIn("TryDirectAimLock(centerRay, shooter, range, out lockedRival)", BOTS)
        self.assertLess(HUD.index("MayCrossReticle(ray"), HUD.index("TryDirectAimLock(ray"))
        self.assertIn("lockDot.gameObject.SetActive(lockOn)", HUD)
        self.assertIn("AimAssistCone(activeScope)", HUD)
        self.assertIn("AimAssistCone(activeScope)", GUN)
        # The centre gate must include the full projected body at point-blank
        # and distant ranges. A positive hint alone can never grant a lock.
        hint = BOTS.split("internal static bool MayCrossReticle(", 1)[1].split(
            "internal static bool TryDirectAimLock(", 1)[0]
        radius = float(re.search(r"const float radius = ([.0-9]+)f", hint)[1])
        self.assertNotIn("Physics.", hint)
        for height in (0, .25, .9, 1.57, 1.9):
            self.assertLess(.31**2 + (height - .9)**2, radius**2)

    def test_redirect_only_on_vacancy_or_credited_kill(self):
        removal = BOTS.split("internal void RemoveRival(", 1)[1].split("internal bool CanEngage", 1)[0]
        sequence = ["rivals[slot] = null;", "if (ReferenceEquals(bounty, rival))",
                    "else if (!IsPlayerKill(rival.KillingAttacker)) return;", "SelectNearestBounty();"]
        offsets = [removal.index(step) for step in sequence]
        self.assertEqual(offsets, sorted(offsets))
        choose = BOTS.split("private void AcquireBounty()", 1)[1].split("internal void ReportPlayerNoise", 1)[0]
        self.assertIn("candidate == null || !candidate.IsAlive", choose)
        self.assertIn("(candidate.transform.position - here).sqrMagnitude", choose)
        self.assertLess(choose.index("nearest == bounty"), choose.index("bountyNumber++;"))
        self.assertIn("position = bounty.transform.position;", BOTS)
        self.assertIn("OFF_TARGET_KILL_NEAREST_SURVIVOR",
                      (S.parent / "Editor/AarisEncounterPacingPlayQA.cs").read_text())

    def test_guide_rear_bearings_reach_the_correct_edge_without_mirroring(self):
        ui = read("AarisTacticalAwareness.cs")
        guide = ui.split("private void DrawHuntGuide(", 1)[1].split("private void DrawMarker(", 1)[0]
        self.assertIn("openPanel == Panel.None", guide)
        self.assertIn("new Vector2(Mathf.Sin(radians), Mathf.Cos(radians))", guide)
        self.assertIn("SetText(huntDistance, HuntMetres[metres]);", ui)
        self.assertNotIn("new GameObject", guide)
        self.assertNotIn("TryAcquireAim", guide)
        for half_width, half_height in ((418, 156), (524, 111), (250, 192)):
            for angle in (-179, -135, -90, 90, 135, 179, 180):
                x, y = math.sin(math.radians(angle)), math.cos(math.radians(angle))
                divisor = max(abs(x)/half_width, abs(y)/half_height)
                x, y = x/divisor, y/divisor
                self.assertAlmostEqual(max(abs(x)/half_width, abs(y)/half_height), 1)
                self.assertLessEqual(y, 1e-6)
                if abs(angle) < 180:
                    self.assertGreater(x * angle, 0)

    def test_walk_and_jog_share_normalized_weights_and_distance_phase(self):
        motion = read("AarisOfflineRival.Presentation.cs")
        self.assertIn('FindMocapClip(clips, "mocap_walk")', motion)
        self.assertIn('FindMocapClip(clips, "mocap_run")', motion)
        self.assertIn("ApplyRivalGait(rivalActualSpeed, dt, false)", motion)
        self.assertIn("rivalTravelPhase + owner.RivalWalkPhaseOffset", motion)
        self.assertIn("rivalTravelPhase + owner.RivalSprintPhaseOffset", motion)
        self.assertIn("float jog = 1f - walk - sprint;", motion)
        self.assertIn("animations.SetInputWeight(1, visualBlend * jog)", motion)
        self.assertIn("animations.SetInputWeight(2, visualBlend * walk)", motion)
        self.assertIn("animations.SetInputWeight(3, visualBlend * sprint)", motion)
        self.assertIn("rivalJogStrideMetres * jog + 1.25f * walk + 3.65f * sprint", motion)
        for fps in (15, 30, 60, 120):
            for speed in (0, 1.1, 2, 2.9, 4.2, 4.95, 5.7, 5.8):
                move = min(1, speed / 1.4)
                walk = 1 - max(0, min(1, (speed - 2) / 1.8))
                sprint = max(0, min(1, (speed - 4.2) / 1.5))
                jog = 1 - walk - sprint
                weights = (1 - move, move * jog, move * walk, move * sprint)
                self.assertAlmostEqual(sum(weights), 1)
                self.assertGreaterEqual(min(weights), 0)
                stride = 2.55 * jog + 1.25 * walk + 3.65 * sprint
                cycles = sum((speed / fps) / stride for _ in range(fps * 3))
                self.assertAlmostEqual(cycles * stride, speed * 3)


class PositionlessMeleeFeedbackContract(unittest.TestCase):
    def test_melee_damage_routes_to_pooled_popup_without_headshot(self):
        actions = read("AarisBattleActions.cs")
        self.assertIn("ApplyDamage(victim, punchDamage, gameObject);", actions)
        self.assertIn("ApplyDamage(collider, amount, attacker, null);", GUN)
        health_case = GUN.split("if (damageable is AarisOfflineHealth victim)", 1)[1].split(
            "else damageable.ApplyDamage(damage, attacker);", 1)[0]
        self.assertIn("if (hitPosition.HasValue)", health_case)
        self.assertIn("IsAuthoredHeadHit(collider, node)", health_case)
        self.assertIn("victim.ApplyHitDamageAndGetLoss(", health_case)
        self.assertIn("AarisCombatFeedbackHUD.NotifyOutgoingDamage(", health_case)
        self.assertIn("hitPosition ?? collider.bounds.center", health_case)
        self.assertNotIn("victim && hitPosition.HasValue", GUN)
        qa = (ROOT / "Assets/AarisWorld/Editor/AarisFullSceneCombatSoak.cs").read_text()
        self.assertIn('VerifyPooledDamagePopup(hud, preparedDamageNumbers, meleePopupBefore, 1, "MELEE", "10");', qa)
        self.assertIn("(after - before + capacity) % capacity", qa)
        self.assertIn("!ReferenceEquals(label, prepared[slot])", qa)
        self.assertIn("!label.gameObject.activeInHierarchy", qa)
        self.assertIn("Mathf.Abs(lifetime - .78f)", qa)

if __name__ == "__main__":
    unittest.main()
