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
        materials = body(self.bots, "private bool PrepareSharedMaterials()")
        prewarm = body(self.bots, "private IEnumerator PrewarmAcrossFrames()")
        self.assertIn("StartCoroutine(PrewarmAcrossFrames())", bind)
        self.assertIn("if (PrepareSharedMaterials())", bind)
        self.assertIn("slots[i] = CreateSlot()", bind)
        self.assertIn("casings[i] = CreateCasingSlot()", bind)
        self.assertIn("SharedCasingWarmupMaterial(false)", materials)
        self.assertIn("SharedCasingWarmupMaterial(true)", materials)
        self.assertIn("glowMaterial != null && brassMaterial != null && shotgunMaterial != null", materials)
        self.assertLess(prewarm.index("yield return null;"), prewarm.index("PrepareSharedMaterials()"))
        self.assertLess(prewarm.index("TryClaimMeasuredWork("), prewarm.index("PrepareSharedMaterials()"))
        for array, creation in (("slots", "slots[i] = CreateSlot()"),
                                ("casings", "casings[i] = CreateCasingSlot()")):
            loop = body(prewarm, f"for (int i = 0; i < {array}.Length; i++)")
            self.assertIn("Work.VisualIn, true)) yield return null;", loop)
            self.assertLess(loop.index("TryClaimMeasuredWork("), loop.index(creation))
            self.assertLess(loop.index(creation), loop.index("RecordMeasuredWork("))
            self.assertLess(loop.index("RecordMeasuredWork("), loop.rindex("yield return null;"))
            self.assertLess(prewarm.index(creation), prewarm.index("prewarmed = true;"))
        self.assertEqual(prewarm.count("prewarmed = true;"), 1)
        self.assertIn("if (!materialsReady) { prewarmComplete = true; yield break; }", prewarm)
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
        prewarm = body(self.impacts, "private IEnumerator PrewarmAcrossFrames()")
        create = body(self.impacts, "private void CreateSlot(")
        self.assertIn("StartCoroutine(PrewarmAcrossFrames())", awake)
        self.assertIn("for (int i = 0; i < slots.Length; i++) CreateSlot(i, fade);", awake)
        loop = body(prewarm, "for (int i = 0; i < slots.Length; i++)")
        self.assertIn("Work.VisualIn, true)) yield return null;", loop)
        self.assertLess(loop.index("TryClaimMeasuredWork("), loop.index("CreateSlot(i, fade)"))
        self.assertLess(loop.index("CreateSlot(i, fade)"), loop.index("RecordMeasuredWork("))
        self.assertLess(loop.index("RecordMeasuredWork("), loop.rindex("yield return null;"))
        self.assertLess(prewarm.index("CreateSlot(i, fade)"), prewarm.index("ready = true;"))
        self.assertEqual(prewarm.count("ready = true;"), 1)
        warm = create.index("particles.Emit(ParticlesPerSlot)")
        simulate = create.index("particles.Simulate(", warm)
        clear = create.index("StopEmittingAndClear", simulate)
        self.assertLess(create.index("renderer.enabled = false;"), warm)
        self.assertLess(warm, simulate)
        self.assertLess(simulate, clear)
        self.assertLess(clear, create.index("slots[i] = new Slot"))

    def test_cleared_impact_slots_skip_native_renderer_polls_and_repeated_stops(self):
        emit = body(self.impacts, "private void EmitBounded(")
        tick = body(self.impacts, "private void Update(")
        retire = body(self.impacts, "private static void Retire(")
        disable = body(self.impacts, "private void OnDisable(")
        self.assertIn("if (slot.until != 0f)", emit)
        self.assertLess(emit.index("slot.particles.Stop("), emit.index("slot.particles.Play("))
        self.assertNotIn("renderer.enabled", tick)
        self.assertIn("if (slot.until == 0f) continue;", tick)
        self.assertIn("if (now >= slot.until) Retire(slot);", tick)
        self.assertIn("if (slot != null && slot.until != 0f) Retire(slot);", disable)
        self.assertNotIn("particles.Stop(", tick + disable)
        self.assertIn("StopEmittingAndClear", retire)
        self.assertIn("slot.until = 0f;", retire)

    def test_match_admission_waits_for_both_bounded_prewarm_attempts(self):
        update = body(self.director, "private void Update()")
        for gate in ("if (rivalGunfire != null && !rivalGunfire.Prewarmed) return;",
                     "if (!AarisCombatImpactPool.Prewarmed) return;"):
            self.assertLess(update.index(gate), update.index("Begin();"))
        emit = body(self.impacts, "internal static void Emit(")
        self.assertIn("!instance.ready", emit)

    def test_transparent_particle_variant_has_an_explicit_build_reference(self):
        material = (ROOT / "Assets/Resources/AarisCombatImpactTemplate.mat").read_text()
        self.assertIn("guid: 0406db5a14f94604a8c57ccfbc9f3b46", material)
        self.assertIn("m_ValidKeywords:\n  - _SURFACE_TYPE_TRANSPARENT", material)
        self.assertIn("m_CustomRenderQueue: 3000", material)
        for state in ("_Surface: 1", "_ZWrite: 0", "_SrcBlend: 5", "_DstBlend: 10"):
            self.assertIn(state, material)
        awake = body(self.impacts, "private void Awake()")
        self.assertIn('Resources.Load<Material>("AarisCombatImpactTemplate")', awake)
        self.assertIn("PrepareMaterials(Resources.Load<Material>", awake)
        prepare = body(self.impacts, "private Gradient PrepareMaterials(")
        self.assertIn("CreateMaterial(template, false)", prepare)
        self.assertIn("CreateMaterial(template, true)", prepare)
        prewarm = body(self.impacts, "private IEnumerator PrewarmAcrossFrames()")
        self.assertIn("TryStartOptionalLoadAsync<Material>(", prewarm)
        self.assertIn('"AarisCombatImpactTemplate"', prewarm)
        self.assertIn("while (request == null)", prewarm)
        self.assertIn("if (request == null) yield return null;", prewarm)
        self.assertLess(prewarm.index("yield return request;"), prewarm.index("PrepareMaterials(request.asset as Material)"))
        self.assertLess(prewarm.index("TryClaimMeasuredWork("), prewarm.index("PrepareMaterials(request.asset as Material)"))
        self.assertNotIn("Resources.Load", prewarm)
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

    def test_surface_prewarm_reuses_only_shared_parent_work_in_one_scan(self):
        prewarm = body(self.surface, "internal static void Prewarm(")
        parent = body(self.surface, "private static ParentSurface ReadParent(")
        load = body(self.surface, "private static AarisCombatSurface ClassifyDuringLoading(")
        hit = parent.index("ReferenceEquals(parents[slot].parent, parent)")
        self.assertLess(hit, parent.index("ActorAt(node)"))
        self.assertLess(hit, parent.index("TryLabel(node.name"))
        self.assertIn("parents[slot] = result", parent)
        self.assertIn("Array.Clear(parents,", prewarm.split("finally", 1)[1])
        self.assertIn("ReadParent(node.parent)", load)
        self.assertNotIn("ReadParent(", body(self.surface, "private static AarisCombatSurface ClassifyComponents("))
        self.assertLess(load.index("inherited.actor"), load.index("material.name"))
        self.assertLess(load.index("material.name"), load.index("node.name"))
        self.assertLess(load.index("node.name"), load.index("inherited.label"))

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
            "if (healing || !owner.AllowRivalDuel || !hasTarget || now < nextAttack ||",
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
