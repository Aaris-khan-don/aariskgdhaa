"""Prevent combat presentation from silently returning to first-shot creation.

Behavior/zero-allocation evidence comes from AarisCombatVfxQA in the real Editor.
These source guards additionally protect physical-hit authority at integration.
"""
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[2]
SCRIPTS = ROOT / "Assets/AarisWorld/Scripts"


def body(source, signature):
    start = source.index("{", source.index(signature))
    depth = 1
    end = start + 1
    while depth:
        if source[end] == "{":
            depth += 1
        elif source[end] == "}":
            depth -= 1
        end += 1
    return source[start + 1:end - 1]


class CombatJuiceVfxContract(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.bots = (SCRIPTS / "AarisRivalGunfireVfx.cs").read_text()
        cls.impacts = (SCRIPTS / "AarisCombatImpactPool.cs").read_text()
        cls.surface = (SCRIPTS / "AarisCombatSurfaceResolver.cs").read_text()
        cls.director = (SCRIPTS / "AarisOfflineBRDirector.cs").read_text()

    def test_every_bot_slot_and_both_shell_materials_exist_before_firing(self):
        bind = body(self.bots, "internal void Bind(")
        self.assertIn("slots[i] = CreateSlot()", bind)
        self.assertIn("casings[i] = CreateCasingSlot()", bind)
        self.assertIn("SharedCasingWarmupMaterial(false)", bind)
        self.assertIn("SharedCasingWarmupMaterial(true)", bind)
        emit = body(self.bots, "private void EmitWithBarrel(")
        self.assertIn("!prewarmed", emit)
        for forbidden in ("CreateSlot(", "CreateCasingSlot(", "new GameObject", "new Material", "AddComponent", "Instantiate("):
            self.assertNotIn(forbidden, emit)

    def test_impact_budget_is_fixed_and_local_slots_are_protected(self):
        constants = dict(re.findall(r"const int (LocalSlots|WorldSlots|ParticlesPerSlot) = (\d+)", self.impacts))
        self.assertEqual(set(constants), {"LocalSlots", "WorldSlots", "ParticlesPerSlot"})
        self.assertLessEqual((int(constants["LocalSlots"]) + int(constants["WorldSlots"])) * int(constants["ParticlesPerSlot"]), 60)
        emit = body(self.impacts, "private void EmitBounded(")
        self.assertIn("LocalSlots +", emit)
        self.assertIn("DroppedWorldImpacts++", emit)
        self.assertIn("ReusedLocalImpacts++", emit)
        for forbidden in ("new GameObject", "new Material", "new Texture", "new Mesh", "AddComponent", "Instantiate(", "Destroy(", "new Slot"):
            self.assertNotIn(forbidden, emit)
        awake = body(self.impacts, "private void Awake()")
        self.assertIn("particles.Emit(ParticlesPerSlot)", awake)
        self.assertIn("particles.Simulate(", awake)
        self.assertIn("StopEmittingAndClear", awake)

    def test_transparent_particle_variant_has_an_explicit_build_reference(self):
        material = (ROOT / "Assets/Resources/AarisCombatImpactTemplate.mat").read_text()
        self.assertIn("guid: 0406db5a14f94604a8c57ccfbc9f3b46", material)
        self.assertIn("m_ValidKeywords:\n  - _SURFACE_TYPE_TRANSPARENT", material)
        self.assertIn("m_CustomRenderQueue: 3000", material)
        for state in ("_Surface: 1", "_ZWrite: 0", "_SrcBlend: 5", "_DstBlend: 10"):
            self.assertIn(state, material)
        awake = body(self.impacts, "private void Awake()")
        self.assertIn('Resources.Load<Material>("AarisCombatImpactTemplate")', awake)
        self.assertIn("CreateMaterial(template, false)", awake)
        self.assertIn("CreateMaterial(template, true)", awake)
        self.assertIn("new Material(template)", self.impacts)
        self.assertNotIn('AarisShaderCache.Find("Universal Render Pipeline/Unlit")', self.impacts)
        self.assertNotIn("Resources.Load", body(self.impacts, "private void EmitBounded("))

    def test_casing_ground_query_preallocates_its_normal_retained_limit(self):
        gun = (SCRIPTS / "AarisEquippedGun.cs").read_text()
        capacity = int(re.search(r"casingGroundHits = new RaycastHit\[(\d+)\]", gun)[1])
        query = body(gun, "internal static bool TryFindCasingGround(")
        limit = int(re.search(r"ref casingGroundHits, (\d+)", query)[1])
        self.assertEqual(capacity, limit)
        self.assertGreaterEqual(capacity, 24)
        self.assertIn("AarisPhysicsHitBuffer.Raycast(", query)

    def test_surface_lookup_has_no_hot_object_name_or_unbounded_collection(self):
        resolve = body(self.surface, "internal static AarisCombatSurface Resolve(")
        self.assertNotIn(".name", resolve)
        self.assertNotIn("ClassifyDuringLoading", resolve)
        self.assertNotRegex(resolve, r"\bnew\s+[A-Za-z_][A-Za-z0-9_]*\s*[\[(]")
        self.assertIn("MaximumProbe", resolve)
        self.assertIn("ClassifyComponents", resolve)
        self.assertNotIn("Dictionary<", self.surface)

    def test_android_shader_qa_compiles_native_programs_without_a_player_build(self):
        native = (ROOT / "Assets/AarisWorld/Editor/AarisCombatShaderQA.cs").read_text()
        self.assertIn("ShaderCompilerPlatform.GLES3x", native)
        self.assertIn("ShaderCompilerPlatform.Vulkan", native)
        self.assertIn('GetMethod("CanBuildShadersFor"', native)
        self.assertIn("ShaderUtil.GetShaderData(shader)", native)
        self.assertIn("CompileVariant(ShaderType.Vertex, keywords, platform, BuildTarget.Android)", native)
        self.assertIn("item.payloadBytes > 0", native)
        self.assertIn("item.errors.Count == 0 && item.warnings.Count == 0", native)
        self.assertIn('directory.StartsWith("/tmp/"', native)
        for forbidden in ("BuildPipeline.BuildPlayer", "SwitchActiveBuildTarget", "Shader.WarmupAllShaders"):
            self.assertNotIn(forbidden, native)

    def test_bot_impact_obeys_real_first_surface_and_one_per_round(self):
        shot = body(self.director, "private bool ResolveRivalPellet(")
        self.assertIn("!roundImpactShown && (hitSurface || hitStreamedCover)", shot)
        self.assertIn("hitSurface ? shotHit.collider : null", shot)
        self.assertIn("hitSurface ? shotHit.normal : -direction", shot)
        self.assertIn("roundImpactShown = true;", shot)
        self.assertIn("return hitSurface && target != null && shotHit.collider.transform.IsChildOf(target);", shot)
        virtual = body(self.director, "private void TickVirtualCombat(")
        self.assertNotIn("ShowRivalImpact", virtual)
        # Midrange simulated rivals spend real rounds. Their existing pooled
        # muzzle/tracer/audio may signal that fight, but never synthesize a
        # hit surface or bypass range, victim mode, cover, or ammo authority.
        cue_gate = "if (carriedGun != null &&\n                (selfPosition - playerPosition).sqrMagnitude <= 180f * 180f)"
        cue = body(virtual, cue_gate)
        self.assertIn("AarisAudioDirector.GunShot(", cue)
        self.assertIn("isPlayerShot: false, sourceId: spatialSlot + 1", cue)
        self.assertIn("owner.ShowRivalGunfire(transform, targetPosition + Vector3.up, carriedGun);", cue)
        self.assertEqual(virtual.count("ShowRivalGunfire("), 1)
        spent_round = virtual.index("if (carriedGun != null) carriedMagazine--;")
        for guard in (
            "!targetHealth.IsDead && target != playerTarget",
            "if (healing || retreat || !hasTarget || now < nextAttack ||",
            "shotDistanceSqr > shotReach * shotReach",
            "(targetPosition - playerPosition).sqrMagnitude <",
            "if (!cachedVirtualDamageRival.virtualBody)",
            "if (owner.IsVirtualShotBlocked(selfPosition, targetPosition))",
        ):
            self.assertLess(virtual.index(guard), spent_round)
        self.assertLess(spent_round, virtual.index(cue_gate))
        self.assertLess(virtual.index(cue_gate), virtual.index("float hitChance"))
        for forbidden in ("new GameObject", "new Material", "Instantiate(", "Destroy(", "Resources.Load", "ApplyDamage("):
            self.assertNotIn(forbidden, cue)

    def test_native_saturation_fixture_includes_first_shot_and_gc_checks(self):
        native = (ROOT / "Assets/AarisWorld/Editor/AarisCombatVfxQA.cs").read_text()
        for label in (
            "All 32 bot tracer and 12 casing slots exist before firing",
            "1000 warmed alternating bot shots allocate zero managed bytes",
            "Eight world slots admit eight impacts then drop saturation",
            "Impact saturation keeps the exact prewarmed object count",
            "10000 cached surface lookups allocate zero managed bytes",
            "Resources impact template references the installed URP particle shader",
            "Resources template retains the transparent particle variant and alpha blend state",
            "Prewarmed dust and spark clones share retained shader and soft alpha without mutating template",
            "First prewarmed casing query through 24 colliders allocates zero managed bytes",
            "First crowded casing query keeps the prewarmed buffer instance",
            "First crowded casing query returns the nearest physical support",
            "Crowded casing fixture contains 24 real ray contacts",
        ):
            self.assertIn(label, native)


if __name__ == "__main__":
    unittest.main()
