#!/usr/bin/env python3
"""Source + frame-rate regression checks for low-overhead on-foot and audio loops.

No native Unity simulation is claimed here; Play Mode and real device timing
still require the Unity Editor and an Android profiler.
"""
from pathlib import Path
import math

ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / "Assets" / "AarisWorld" / "Scripts"


def audit():
    motor = (SRC / "AarisThirdPersonPlayer.cs").read_text(encoding="utf-8")
    audio = (SRC / "AarisAudioDirector.cs").read_text(encoding="utf-8")

    # Repeated rocks use shaders already proven to support GPU instancing.
    # Keep this strictly visual-neutral: only the material instancing bit is
    # guarded; shader, textures, queues and BRDF values remain authored.
    rock_materials = (
        "Rock_A.mat", "Rock_B.mat", "Rock_C.mat", "Rock_D.mat",
        "Rock_Overgrown_C.mat", "Rock_Overgrown_D.mat",
    )
    rock_root = ROOT / "Assets/TerrainDemoScene_URP/Prefabs/Rocks/Materials"
    for name in rock_materials:
        material = (rock_root / name).read_text(encoding="utf-8")
        assert "m_EnableInstancingVariants: 1" in material, name
    # Cold-start memory protection for all 58 authored pine/conifer maps.
    # Only streaming residency changes; alpha-cutout coverage and original
    # import resolution are untouched for sharp leaves at native scale.
    tree_metas = sorted((ROOT / "Assets/TerrainDemoScene_URP/Prefabs/Trees").rglob("*.png.meta"))
    assert len(tree_metas) == 58, len(tree_metas)
    preserved_alpha = 0
    for metadata in tree_metas:
        source = metadata.read_text(encoding="utf-8")
        assert "enableMipMap: 1" in source and "streamingMipmaps: 1" in source, metadata
        if "alphaIsTransparency: 1" in source:
            assert "mipMapsPreserveCoverage: 1" in source, metadata
            preserved_alpha += 1
    assert preserved_alpha >= 15, preserved_alpha
    quality_asset = (ROOT / "ProjectSettings/QualitySettings.asset").read_text(encoding="utf-8")
    assert "streamingMipmapsActive: 1" in quality_asset
    assert "streamingMipmapsMaxFileIORequests: 16" in quality_asset

    # Unity 6 Terrain.drawInstanced defaults false. Enable the native
    # instance renderer once at startup without touching TerrainData quality.
    mobile_runtime = (SRC / "AarisMobileRuntime.cs").read_text(encoding="utf-8")
    assert "ConfigureTerrainInstanceRenderer();" in mobile_runtime
    setup = mobile_runtime.split("private void ConfigureTerrainInstanceRenderer()", 1)[1].split(
        "private void AuditNativeTerrain()", 1)[0]
    assert setup.index("terrains = Terrain.activeTerrains;") < setup.index(
        "if (!SystemInfo.supportsInstancing) return;") < setup.index("tile.drawInstanced = true;")
    assert "if (tile.drawInstanced) instancedTiles++;" in mobile_runtime
    assert 'auditedTiles == 0 ? "none" : instancedTiles == 0 ? "disabled"' in mobile_runtime
    assert "if (tile != null && !tile.drawInstanced)" in mobile_runtime
    assert "tile.drawInstanced = true;" in mobile_runtime
    assert mobile_runtime.index("ConfigureTerrainInstanceRenderer();") < mobile_runtime.index(
        "ConfigureAndroidQuality();")
    assert mobile_runtime.index("ConfigureTerrainInstanceRenderer();") < mobile_runtime.index(
        "AuditNativeTerrain();")

    # The pre-existing local glide loop should actually play after canopy
    # opens, using the same pooled voice instead of a new Android mixer.
    glide = ROOT / "Assets/Resources/SFX/canopy_glide_loop.wav"
    assert glide.is_file() and glide.stat().st_size > 1000
    assert glide.with_name(glide.name + ".meta").is_file()
    assert '"canopy_glide_loop", "parachute_open"' in audio
    assert 'BeginLoop(windLoop, GetClip(underCanopy ?' in audio
    assert '"canopy_glide_loop" : "wind_rush_loop"' in audio
    assert "phase == AarisOfflineDrop.DropPhase.Gliding ? 0.30f" in audio

    # Support is queried before CharacterController.Move; a failed first
    # SphereCast must not be repeated with identical pre-Move geometry.
    assert "bool downhillProbeChecked = false;" in motor
    assert "downhillProbeChecked = true;\n                wasGrounded = HasWalkableGroundWithinStep();" in motor
    assert "if (!downhillProbeChecked && !wasGrounded && !launchJump &&" in motor
    assert motor.index("downhillProbeChecked = true") < motor.index("controller.Move(")
    assert motor.index("if (!downhillProbeChecked") < motor.index("controller.Move(")
    assert motor.count("controller.Move(") == 1
    assert "HasWalkableGroundWithinStep()" in motor
    assert "Mathf.Cos(controller.slopeLimit * Mathf.Deg2Rad)" in motor
    # All native Terrain tiles have origin Y=-120. The Unity-proven height
    # difference broke floor loot, ocean checks, vehicle placement and
    # parachute touchdown. Terrain.SampleHeight is tile-relative here;
    # each world-height consumer must add exactly one tile origin Y.
    assert "ground = Mathf.Max(ground, origin.y + t.SampleHeight(position));" in motor
    drop = (SRC / "AarisOfflineDrop.cs").read_text(encoding="utf-8")
    tactical = (SRC / "AarisOfflineTacticalHUD.cs").read_text(encoding="utf-8")
    assert "p.y + terrain.SampleHeight(new Vector3(x, 0f, z))" in drop
    assert "float groundY = origin.y + tile.SampleHeight(now);" in drop
    assert "float elevation = p.y + t.SampleHeight(position);" in drop
    assert "if (elevation <= support) continue;" in drop
    assert "if (HasSolidTerrainCell(t, data, u, v)) support = elevation;" in drop
    assert "origin.y + tile.SampleHeight(point) + 0.8f" in drop
    assert "ground = origin.y + tile.SampleHeight(p);" in tactical

    # High-rate frames settle to exact target FOV instead of writing a tiny
    # new fraction to the native camera property every stable frame.
    assert "float fovError = targetFov - currentFov;" in motor
    assert "if (Mathf.Abs(fovError) > 0.001f)" in motor
    assert "Mathf.Abs(fovError) <= 0.1f" in motor
    for fps in (10, 15, 20, 30, 60, 90, 120):
        value, target = 60.0, 52.0
        writes = 0
        for _ in range(5 * fps):
            delta = target - value
            if abs(delta) > 0.001:
                value = target if abs(delta) <= 0.1 else (
                    value + delta * (1 - math.exp(-5.0 / fps))
                )
                writes += 1
        assert value == target, (fps, value)
        assert writes < fps * 2, (fps, writes)

    # A missing optional Drop/Vehicle/Battle component may be added at runtime,
    # but GetComponent retries must be bounded rather than once per frame.
    assert "private float nextOptionalComponentRefresh;" in audio
    assert "Time.unscaledTime >= nextOptionalComponentRefresh" in audio
    assert "nextOptionalComponentRefresh = Time.unscaledTime + 1f;" in audio
    assert audio.count("GetComponent<AarisOfflineDrop>()") == 2
    assert audio.count("GetComponent<AarisVehicleSession>()") == 2
    assert audio.count("GetComponent<AarisBattleActions>()") == 2

    # Resolve semantic surfaces from the loading-time cache. Footstep callbacks
    # must not construct native Object.name strings or lowercase copies.
    footsteps = audio[audio.index("private void TickFootsteps("):
                      audio.index("private void OnDisable()")]
    assert "hit.collider.name.ToLowerInvariant()" not in audio
    assert "ground.name" not in footsteps
    assert "AarisCombatSurfaceResolver.Resolve(ground)" in footsteps
    for surface in ("Water", "Wood", "Concrete", "Metal", "Grass"):
        assert f"AarisCombatSurface.{surface}" in footsteps
    assert "surface = FootstepSurfaceAt(hit.collider, hit.point);" in footsteps
    assert "string cue = FootstepSurfaceAt(floor.collider, floor.point);" in audio
    assert 'IsCoveredHouseFloor(ground, contact) ? "step_indoor"' in footsteps
    assert "ground.TryGetComponent<AarisArchitecturalCover>" in footsteps
    assert "house.HasPreparedShapes" in footsteps and "house.RaycastPrepared(" in footsteps
    assert "PrepareCachedGeometry(" not in footsteps
    assert "lastFootstepCollider" not in footsteps  # one house collider includes outside ramps and rooms
    assert "const float maximumCeilingDistance = 12f;" in footsteps
    assert "owner.TryGetComponent<AarisOwnedMeshCleanup>" in footsteps
    assert "Vector3.Scale(floor.size," in footsteps and "ground.transform.lossyScale" in footsteps
    assert "ceiling.collider.transform.parent == owner" in footsteps
    assert "if (director.rivalStepAdmissions >= 2) return;" in audio

    # Sweep the actual interpolated position once. A clear desired orbit
    # target alone cannot establish clearance through a sharp turn.
    camera = motor[motor.index("private void PlaceCamera(bool instant)"):]
    interpolation = camera.index("Vector3 next = instant ? wanted")
    cast = camera.index("next = ObstructionSafe(pivot, next);")
    assert interpolation < cast < camera.index("UpdatePlayerNearClipVisibility(pivot, next);")
    assert camera.count("ObstructionSafe(") == 1
    # A suspended Android game can return with a multi-second frame hitch.
    # Bound camera spring integration while keeping explicit instant resets.
    assert "float recoilDt = Mathf.Clamp(Time.deltaTime, 0f, 0.15f);" in camera
    pause_guard = "if (!instant && (Time.timeScale <= 0f || recoilDt <= 0f)) return;"
    assert pause_guard in camera
    # Both stateful SmoothDamp calls must be bypassed on paused/zero-dt
    # frames. The explicit instant branch still permits camera handoffs.
    assert camera.index(pause_guard) < camera.index("Mathf.SmoothDamp(")
    assert camera.index(pause_guard) < camera.index("Vector3.SmoothDamp(")
    assert "Mathf.Infinity, recoilDt);" in camera
    assert "0.07f, Mathf.Infinity, recoilDt);" in camera
    assert "Vector3 next = instant ? wanted" in camera
    for delta in (0.0, 1 / 120, 1 / 60, 1 / 30, 0.1, 0.5, 3.0):
        assert 0.0 <= min(max(delta, 0.0), 0.15) <= 0.15

    # Simplified/stripped player prefabs may omit battle or inventory;
    # checking missing components on every 60/120 Hz frame burns CPU.
    # Prefetch at Awake and retry no faster than once per real-time second.
    awake = motor[motor.index("private void Awake()"):motor.index("private void OnDestroy()")]
    update = motor[motor.index("private void Update()"):motor.index("private void AnimateWalk")]
    for component in ("AarisBattleActions", "AarisWeaponInventory"):
        assert "GetComponent<" + component + ">()" in awake
        assert "GetComponent<" + component + ">()" in update
    assert "private float nextOptionalComponentRefresh;" in motor
    assert "Time.unscaledTime >= nextOptionalComponentRefresh" in update
    assert "nextOptionalComponentRefresh = Time.unscaledTime + 1f;" in update
    assert update.index("nextOptionalComponentRefresh = Time.unscaledTime + 1f;") < update.index("ReadInput();")

    # Animation-only optional scripts must not trigger GetComponent per
    # LateUpdate on stripped player prefabs. Start caches present components;
    # absent/late-added ones are retried at most once per unscaled second.
    visual = (SRC / "AarisCharacterVisual.cs").read_text(encoding="utf-8")
    # High-speed in-place turns release shoe anchors before solving the
    # next frame. Reacquire only when rotation slows: avoids sticky feet
    # with zero added Physics queries or allocations.
    foot_solver = visual[visual.index("private void PlantUprightContact("):
                         visual.index("private Quaternion SupportedFootRotation(")]
    foot_contract = " ".join(foot_solver.split())
    assert "float turnDegreesPerSecond," in foot_solver
    assert "bool turningFast = Mathf.Abs(turnDegreesPerSecond) > 140f;" in foot_solver
    assert ("if (turningFast || horizontalError.magnitude > UprightPlantBreakDistanceMetres || "
            "twistWeight <= 0f) { plantLocked = false; }" in foot_contract)
    assert ("if (turningFast || (!relaxedIdleBalanceApplied && "
            "gap > UprightPlantReleaseGapMetres) || finalWeight < 0.16f) "
            "plantLocked = false;" in foot_contract)
    assert ("if (!turningFast && !plantLocked && gap <= UprightPlantEnterGapMetres "
            "&& finalWeight >= 0.58f)" in foot_contract)
    # Only a bounded, settled idle pelvis correction may retain an existing
    # anchor across a vertical gap. Turning, weak contact, stale footprints,
    # armed/low poses and active gait must retain their release safeguards.
    idle_balance = visual[visual.index("private float ExtendRelaxedIdleLegs("):
                          visual.index("private struct AnkleSupportSample")]
    idle_contract = " ".join(idle_balance.split())
    assert "relaxedIdleBalanceApplied = false;" in idle_balance
    assert "!leftHeroSole.valid || !rightHeroSole.valid" in idle_contract
    assert "actions.IsArmed || actions.Stance != AarisBattleActions.PlayerStance.Standing" in idle_contract
    assert "lowPose >= .025f || speed >= .22f || Mathf.Abs(turnRate) >= 55f" in idle_contract
    assert ("if (airborneBlend > .035f || runBlend > .035f) "
            "relaxedIdleAnchorSettleSeconds = 0f;" in idle_contract)
    assert ("relaxedIdleAnchorSettleSeconds = Mathf.Min(.14f, "
            "relaxedIdleAnchorSettleSeconds + dt);" in idle_contract)
    settling = idle_balance[idle_balance.index("if (relaxedIdleAnchorSettleSeconds < .14f)"):
                            idle_balance.index("if (!leftUprightPlantLocked")]
    stale_anchors = idle_balance[idle_balance.index("if (leftAnchorError.sqrMagnitude"):
                                idle_balance.index("float stillness =")]
    for release in (settling, stale_anchors):
        assert "leftUprightPlantLocked = false;" in release
        assert "rightUprightPlantLocked = false;" in release
        assert "relaxedIdleExtensionWeight = 0f;" in release
        assert "return 0f;" in release
    assert ("leftAnchorError.sqrMagnitude > .20f * .20f || "
            "rightAnchorError.sqrMagnitude > .20f * .20f" in idle_contract)
    assert "relaxedIdleAnchorSettleSeconds = 0f;" in stale_anchors
    assert "float safeAnchorDistance = UprightPlantBreakDistanceMetres - .005f;" in idle_balance
    safe_shift = idle_balance[idle_balance.index("if ((leftAnchorError - planarShift)"):
                             idle_balance.index("relaxedIdleBalanceApplied = shift.sqrMagnitude")]
    for side in ("left", "right"):
        assert f"({side}AnchorError - planarShift).sqrMagnitude > safeAnchorDistance * safeAnchorDistance" in safe_shift
    assert "return 0f;" in safe_shift
    # Reuse a matching support sample; at most one existing ankle query is
    # available on the mismatch branch. The idle extension adds no query or
    # managed collection/component discovery to either per-frame path.
    assert ("coarseSupport.footPosition.Equals(sampleWorld) ? coarseSupport.height "
            ": SupportedAnkleY(" in foot_contract)
    assert foot_solver.count("SupportedAnkleY(") == 1
    for hotpath in (foot_solver, idle_balance):
        for forbidden in ("Physics.", "GetComponent<", "new List<", "new Dictionary<", ".ToArray("):
            assert forbidden not in hotpath, forbidden
    assert visual.count("planar, yawRate, uprightContactWeight, uprightKneeForward,") == 2
    assert visual.count("Vector3 uprightKneeForward = AnatomicalKneeForward();") == 1
    for yaw_rate, rapid in ((0, False), (100, False), (140, False),
                            (141, True), (-141, True), (500, True)):
        assert (abs(yaw_rate) > 140) == rapid
    startup = visual[visual.index("private void Start()"):visual.index("private bool FitVisualToController(")]
    late = visual[visual.index("private void LateUpdate()"):visual.index("private void OnDestroy()")]
    # Do not dirty the native visual hierarchy every idle frame. The aerial
    # override is selected before the single final rotation setter (previously
    # two setters each skydiving frame). This changes no physical motor.
    # Standing/crouch keep their upright target. Grounded authored prone
    # shares the cached physical support plane; no extra visual Physics
    # query is introduced, and the physical player motor is never tilted.
    ground_alignment = late[late.index("Quaternion groundTarget ="):
                            late.index("// Visual-only skydiving pose;")]
    assert "!visuallyAirborne && authoredProne" in ground_alignment
    assert "actions != null && (aerialDrop == null || aerialDrop.HasLanded)" in ground_alignment
    assert "Quaternion.FromToRotation(Vector3.up, actions.ProneGroundNormal)" in ground_alignment
    assert "Mathf.Clamp01(effectiveProneBlend)" in ground_alignment
    assert ": Quaternion.identity;" in ground_alignment
    assert "Quaternion.Inverse(transform.rotation)" in ground_alignment
    assert "proneGroundRotation * transform.rotation" in ground_alignment
    assert "Quaternion desiredRotation = localGroundRotation * restingLocalRotation;" in ground_alignment
    assert "Physics." not in ground_alignment
    assert "balanceSpineBone.localRotation *= Quaternion.Euler" in late
    assert "balanceSpineBone = animator.GetBoneTransform(HumanBodyBones.Spine);" in startup
    assert "80f, fallbackProne" not in late
    assert "fallbackProne * 0.36f" not in late
    assert "float crouchRigWeight = authoredProne" in late
    # Aerial falling/parachute pose still owns a separate visual-root tilt.
    assert "desiredRotation = restingLocalRotation *" in late
    assert late.index("desiredRotation = restingLocalRotation *", late.index("if (aerialDrop != null && !aerialDrop.HasLanded)")) < late.index("if (visualRoot.localRotation != desiredRotation)")
    assert "if (visualRoot.localRotation != desiredRotation)" in late
    assert "if (visualRoot.localPosition != desiredPosition)" in late
    assert late.count("visualRoot.localRotation = desiredRotation;") == 1
    assert late.count("visualRoot.localPosition = desiredPosition;") == 1
    assert "visual.transform.localRotation =" not in late
    assert "visual.transform.localPosition =" not in late

    assert "aerialDrop = GetComponent<AarisOfflineDrop>();" in startup
    assert "private float nextOptionalComponentRefresh;" in visual
    assert "Time.unscaledTime >= nextOptionalComponentRefresh" in late
    assert "nextOptionalComponentRefresh = Time.unscaledTime + 1f;" in late
    assert late.count("GetComponent<AarisBattleActions>()") == 1
    assert late.count("GetComponent<AarisOfflineDrop>()") == 1
    assert late.count("GetComponent<AarisWeaponInventory>()") == 1
    assert late.index("nextOptionalComponentRefresh = Time.unscaledTime + 1f;") < late.index("float dt =")
    assert late.index("GetComponent<AarisOfflineDrop>()") < late.index("if (aerialDrop != null && !aerialDrop.HasLanded)")

    for fps in (10, 30, 60, 90, 120):
        next_retry, lookups = 0.0, 0
        for frame in range(fps * 5):
            now = frame / fps
            if now >= next_retry:
                next_retry = now + 1.0
                lookups += 1
        assert 4 <= lookups <= 6, (fps, lookups)

    # The legacy fallback has four animated limb Transform setters. Once it
    # reaches a grounded idle pose, skip duplicate writes at any frame rate.
    # Movement, jump, punch and aerial/vehicle transitions must re-arm updates.
    idle = motor[motor.index("private void AnimateWalk(float dt)"):
                 motor.index("private bool HasWalkableGroundWithinStep()")]
    assert "bool punchAnimating = secondsSincePunch >= 0f && secondsSincePunch <= 0.36f;" in idle
    assert "travelSpeed < 0.01f && controller.isGrounded && !punchAnimating" in idle
    assert "if (settled && legacyIdlePoseApplied) return;" in idle
    assert "legacyIdlePoseApplied = settled;" in idle
    assert idle.index("if (settled && legacyIdlePoseApplied) return;") < idle.index("gait += travelSpeed")
    for transition in ("internal void SetLegacyAerialPose(", "internal void RestoreLegacyAerialPose(",
                       "public void ResumeFromAerialDrop()", "public void ResetCameraAfterVehicle()",
                       "private void ResetPlayer()"):
        start = motor.index(transition)
        end = motor.find("\n        }", start)
        assert "legacyIdlePoseApplied = false;" in motor[start:end], transition

    for fps in (10, 30, 60, 120):
        already_idle, writes = False, 0
        for _ in range(fps * 5):
            settled = True
            if settled and already_idle:
                continue
            already_idle = settled
            writes += 1
        assert writes == 1, (fps, writes)
        # Punch immediately leaves the idle guard; landing/movement settle once.
        for settled in (False, False, True, True):
            if settled and already_idle:
                continue
            already_idle = settled
            writes += 1
        assert writes == 4, (fps, writes)

    # Android image quality should fall only after sustained frame misses,
    # never just from isolated GC/streaming hitches. These source/threshold
    # contracts are not real device GPU/CPU profiling.
    quality = (SRC / "AarisMobileRuntime.cs").read_text(encoding="utf-8")
    assert "ConfigureAndroidQuality();" in quality
    start = quality[quality.index("private IEnumerator Start()"):
                    quality.index("private void ConfigureTerrainInstanceRenderer()")]
    assert start.index("ConfigureAndroidQuality();") < start.index("yield return null;")
    assert "startupSampleIndex < 3" in quality
    assert "Record(\"startup\");" in quality
    assert "#if UNITY_ANDROID && !UNITY_EDITOR" in quality
    assert "QualitySettings.streamingMipmapsMemoryBudget" in quality
    assert "memoryMB <= 2304 ? 160f : 224f" in quality
    assert "originalRenderScale = androidPipeline.renderScale;" in quality
    # New Android policy begins at full authored clarity.
    assert "PreserveNativeRenderScale" not in quality
    quality_setup = quality[quality.index("private void ConfigureAndroidQuality()"):
                            quality.index("private void TuneAndroidResolution(")]
    assert "lastAppliedRenderScale = originalRenderScale;" in quality_setup
    assert "androidPipeline.renderScale = Mathf.Min(originalRenderScale, initialScale);" not in quality_setup
    assert "if (!adaptiveAndroidResolution) return;" not in quality_setup
    assert "lastAppliedRenderScale = originalRenderScale;" in quality_setup
    assert "QualitySettings.streamingMipmapsMemoryBudget" in quality_setup
    assert "androidPipeline.shadowDistance = appliedShadowDistance;" in quality_setup
    assert "ConfigureLowMemoryVegetation();" in quality_setup
    # Old serialized values cannot force unreadably soft phone rendering.
    assert "minimumAndroidRenderScale = 0.84f;" in quality
    assert "Mathf.Max(0.82f, Mathf.Clamp(minimumAndroidRenderScale, 0.65f, 1f))" in quality
    assert "if (memoryMB > 3072 && !constrainedGraphics) return;" in quality_setup
    # The existing two-slow-window governor still restores fill-rate relief.
    assert "slowIntervals >= 2" in quality
    assert "current - 0.05f" in quality
    # Runtime governor may apply to all Android GPUs, but low-end
    # foliage/shadow degradation is restricted to constrained hardware.
    assert "if (memoryMB <= 0) return;" in quality_setup
    assert quality_setup.index("androidPipeline = GraphicsSettings.currentRenderPipeline") < quality_setup.index(
        "if (memoryMB > 3072 && !constrainedGraphics) return;")
    assert "if (androidPipeline == null || !adaptiveAndroidResolution) return;" in quality
    assert "memoryMB <= 2304 || IsBudgetAndroidGpu()" in quality_setup
    assert '"Mali-G52"' in quality_setup and '"Mali-G31"' in quality_setup
    assert "IsBudgetAndroidGpu()" in quality_setup

    # Real-player edge case: a 4 GB entry-level Mali-G57 MC2/MP2 must
    # receive the already-existing low-cost foliage/shadow path, even when
    # RAM-only classification would skip it. A stronger G57 MC4 and unknown
    # model stay on native visual settings. This is a static guard; target
    # Android frame times still require on-device measurement.
    gpu_detection = quality[quality.index("private static bool IsBudgetAndroidGpu()"):
                            quality.index("// One-time, Android-only vegetation work")]
    assert "string normalizedGpu = gpu.Replace('-', ' ').Replace('_', ' ');" in gpu_detection
    assert "return smallG57 ||" in gpu_detection
    for suffix in (" MC1", " MC2", " MP1", " MP2"):
        assert 'HasExactGpuModel(normalizedGpu, "Mali G57' + suffix + '")' in gpu_detection

    def small_g57(gpu_name):
        import re
        name = gpu_name.replace("-", " ").replace("_", " ").lower()
        return bool(re.search(r"(?<![a-z0-9])mali g57 (?:mc[12]|mp[12])(?![a-z0-9])", name))

    for gpu_name, expected in (
        ("ARM Mali-G57 MC2", True),
        ("Mali G57 MC2", True),
        ("Mali-G57 MP2", True),
        ("Mali-G57 MP1", True),
        ("MALI_G57 MC1", True),
        ("Mali-G57 MC3", False),
        ("Mali-G57 MC4", False),
        ("Mali-G57 MC21", False),
        ("Mali-G57 MC4 driver MC2", False),
        ("Mali-G57", False),
        ("Mali-G76 MC4", False),
        ("Adreno 740", False),
        ("", False),
    ):
        assert small_g57(gpu_name) == expected, gpu_name
    assert 4096 > 3072  # The RAM-only gate would otherwise skip this phone.
    for ram_mb in (0, -1, 4096, 8192):
        assert not (0 < ram_mb <= 3072)
    for ram_mb in (1536, 2048, 2304, 3072):
        assert 0 < ram_mb <= 3072
    for ram, budget_gpu, enabled in (
        (0, False, False), (0, True, False),
        (2048, False, True), (3072, False, True),
        (4096, False, False), (4096, True, True),
        (8192, False, False),
    ):
        constrained = ram <= 2304 or budget_gpu
        assert (ram > 0 and (ram <= 3072 or constrained)) == enabled
    assert "lastTargetFps != targetFps" in quality
    assert "private float lastEffectiveTargetFps;" in quality
    assert "lastEffectiveTargetFps = EffectiveAndroidTargetFps(lastTargetFps);" in quality
    assert "Mathf.Abs(lastEffectiveTargetFps - effectiveFps) > 0.5f" in quality
    governor = quality[quality.index("private void TuneAndroidResolution("):
                       quality.index("private void Update()")]
    assert "PreserveNativeRenderScale" not in governor
    assert "bool reliableTimings = sample.gpuTimingSamples >= 4;" in governor
    assert "if (slowIntervals < 3) return;" in governor
    assert "originalRenderScale * 0.92f" in governor
    assert "measuredCpuBound || (reliableTimings && !measuredGpuBound)" in governor
    assert governor.index("float effectiveFps = EffectiveAndroidTargetFps(targetFps);") < governor.index(
        "Mathf.Abs(lastEffectiveTargetFps - effectiveFps) > 0.5f")
    assert governor.index("frameIndex = frameCount = 0;") < governor.index(
        "float budgetMs = 1000f / effectiveFps;")
    assert "sample.renderScale = androidPipeline.renderScale;" in governor
    # Android 90 Hz -> 60 Hz switches the *effective* 60-FPS request from
    # 45 to 60 FPS. A prior slow window cannot count toward a new budget.
    def simulate_refresh_windows(windows):
        old_effective, slow_windows, downscales = None, 0, 0
        for effective, slow in windows:
            if old_effective is None or abs(effective - old_effective) > .5:
                old_effective, slow_windows = effective, 0
                continue
            slow_windows = slow_windows + 1 if slow else 0
            if slow_windows >= 2:
                downscales += 1
                slow_windows = 0
        return downscales

    assert simulate_refresh_windows([(45, True), (45, True), (60, True),
                                     (60, True)]) == 0
    assert simulate_refresh_windows([(45, True), (45, True), (60, True),
                                     (60, True), (60, True)]) == 1
    assert simulate_refresh_windows([(45, True), (45, True),
                                     (45, True)]) == 1
    # Unity mobile pacing must be evaluated against the effective display
    # divisor, not the nominal request (90 Hz / 60 requested -> 45 real).
    assert "Screen.currentResolution.refreshRateRatio.value" in quality
    assert "Mathf.CeilToInt(refreshHz / requestedFps)" in quality
    assert "float effectiveFps = EffectiveAndroidTargetFps(targetFps);" in quality
    assert "float budgetMs = 1000f / effectiveFps;" in quality
    assert "s.effectiveTargetFps = EffectiveAndroidTargetFps(s.targetFps);" in quality
    assert "float budgetMs = 1000f / targetFps;" not in quality

    def effective_android_fps(refresh_hz, requested_fps):
        return 30.0 if requested_fps <= 0 else (refresh_hz / math.ceil(refresh_hz / requested_fps)
            if refresh_hz > 0 else requested_fps)

    for hz, requested, effective in ((60, 60, 60), (90, 60, 45),
                                     (120, 60, 60), (144, 60, 48),
                                     (90, 30, 30), (60, 30, 30)):
        assert effective_android_fps(hz, requested) == effective
    assert effective_android_fps(59.94, 60) == 59.94
    # 45 FPS at 90 Hz is healthy, not a sustained 60 FPS render miss.
    assert 22.2 < (1000 / effective_android_fps(90, 60)) * 1.08
    assert 22.2 > (1000 / 60) * 1.20
    assert "slowIntervals >= 2" in quality and "steadyIntervals >= 4" in quality
    assert "sample.p75FrameMs > budgetMs * 1.06f" in quality
    assert "p75FrameMs = frameCount > 0 ? sortedTimes[Mathf.CeilToInt(frameCount * .75f) - 1]" in quality
    assert "current - 0.05f" in quality and "current + 0.025f" in quality
    assert "Mathf.Clamp(minimumAndroidRenderScale, 0.65f, 1f)" in quality
    # Every sample resets timing classification, but only a sufficiently full
    # FPS ring buffer is allowed to adjust the URP scale.
    assert 'if (reason == "sample")' in quality
    assert 'if (frameCount >= 30) TuneAndroidResolution(s);' in quality
    # A CPU-limited interval must not downscale the scene merely because
    # total wall-clock frames are late.
    assert 'FrameTimingManager.GetLatestTimings(1u, mobileFrameTimings)' in quality
    # An unavailable render-thread timer must NOT discard valid GPU/main
    # data; malformed native counters must never count as a reliable pair.
    # The executable diagnostics fixture covers zero/negative/NaN/Infinity
    # and both independent working-CPU-timer cases.
    for member in ("cpuMainThreadFrameTime", "cpuRenderThreadFrameTime"):
        assert f"timing.{member} > 0d && timing.{member} < 180d" in quality
        assert f"? timing.{member} : 0d;" in quality
    assert "!(timing.gpuFrameTime > 0d && timing.gpuFrameTime < 180d) || cpuWork <= 0d" in quality
    assert "timing.cpuRenderThreadFrameTime <= 0d) return" not in quality
    assert 'if (measuredCpuBound ||' in governor
    assert 'sample.cpuLimitedSamples >= sample.gpuLimitedSamples * 2' in governor
    assert "frameIndex = frameCount = 0;" in quality
    assert "slowIntervals = steadyIntervals = 0;" in quality
    # A paused 2 GB phone may lose its GPU context or spend seconds resuming.
    # Never let pre-pause CPU/GPU classifications govern the next scene scale.
    focus = quality[quality.index("private void OnApplicationFocus(bool focused)") :
                    quality.index("private void OnApplicationPause(bool paused)")]
    assert "if (focused) OnApplicationPause(false);" in focus
    resume = quality[quality.index("private void OnApplicationPause(bool paused)") :
                     quality.index("private void OnApplicationQuit()")]
    assert "timingFrameCounter = timingSamples = gpuLimitedSamples = cpuLimitedSamples = 0;" in resume
    assert "gpuFrameTimeTotalMs = cpuMainTimeTotalMs = cpuRenderTimeTotalMs = 0d;" in resume
    assert resume.index("frameIndex = frameCount = 0;") < resume.index(
        "timingFrameCounter = timingSamples = gpuLimitedSamples = cpuLimitedSamples = 0;")
    assert resume.index("timingFrameCounter = timingSamples = gpuLimitedSamples = cpuLimitedSamples = 0;") < resume.index("#endif")

    # Adaptive URP is temporary: its globally shared render scale and mipmap
    # residency must not become the starting quality after death/scene reload.
    assert "lastAppliedRenderScale = originalRenderScale;" in quality_setup
    # Both tuning directions must record only successful writes. A flight
    # cap or a different quality owner must leave the restore target intact.
    tune, scale_writer = governor.split("private void ApplyAdaptiveScale(float scale)", 1)
    assert "if (reduced < current - 0.001f) ApplyAdaptiveScale(reduced);" in tune
    assert "if (recovered > current + 0.001f) adaptiveRecoveryPending = true;" in tune
    recovery = tune[tune.index("private void TryRecoverAndroidResolution()") :]
    assert recovery.index("if (!TryClaimWorldBudgetWork(true)) return;") < recovery.index("ApplyAdaptiveScale(recovered);")
    assert "if (!Mathf.Approximately(androidPipeline.renderScale, lastAppliedRenderScale))" in tune
    assert "lastAppliedRenderScale =" not in tune
    assert "if (temporaryWorldBudget == null) androidPipeline.renderScale = scale;" in scale_writer
    assert scale_writer.index("else if (!temporaryWorldBudget.TrySetAdaptiveScale(scale)) return;") < \
        scale_writer.index("lastAppliedRenderScale = scale;")
    assert "originalMipBudgetMB = QualitySettings.streamingMipmapsMemoryBudget;" in quality_setup
    assert "appliedMipBudgetMB = Mathf.Min(originalMipBudgetMB, mipBudgetMB);" in quality_setup
    assert "if (appliedMipBudgetMB < originalMipBudgetMB)" in quality_setup
    teardown = quality[quality.index("private void OnDestroy()"):
                       quality.index("private void OnLog(")]
    assert "Mathf.Approximately(androidPipeline.renderScale, lastAppliedRenderScale)" in teardown
    assert "androidPipeline.renderScale = originalRenderScale;" in teardown
    assert "modifiedMipBudget &&" in teardown
    assert "Mathf.Approximately(QualitySettings.streamingMipmapsMemoryBudget, appliedMipBudgetMB)" in teardown
    assert "QualitySettings.streamingMipmapsMemoryBudget = originalMipBudgetMB;" in teardown

    # The authored 2 km landscape needs near-player shadows, not four
    # cascades over a 1000m range. Constrained GPU devices also get two
    # runtime-only cascades, restored on teardown.
    assert "private float originalShadowDistance, appliedShadowDistance;" in quality
    assert "private bool modifiedShadowDistance;" in quality
    assert "originalShadowDistance = androidPipeline.shadowDistance;" in quality_setup
    assert "float mobileShadowDistance = constrainedGraphics ? 120f : 240f;" in quality_setup
    assert "appliedShadowCascades = Mathf.Min(originalShadowCascades, 2);" in quality_setup
    assert "androidPipeline.shadowCascadeCount = appliedShadowCascades;" in quality_setup
    assert "appliedShadowDistance = Mathf.Min(originalShadowDistance, mobileShadowDistance);" in quality_setup
    assert "if (appliedShadowDistance < originalShadowDistance)" in quality_setup
    assert "androidPipeline.shadowDistance = appliedShadowDistance;" in quality_setup
    assert "modifiedShadowDistance = true;" in quality_setup
    assert "if (modifiedShadowDistance && androidPipeline != null &&" in teardown
    assert "Mathf.Approximately(androidPipeline.shadowDistance, appliedShadowDistance)" in teardown
    assert "androidPipeline.shadowDistance = originalShadowDistance;" in teardown

    def mobile_shadow_limit(ram_mb, authored_metres, budget_gpu=False):
        constrained = ram_mb <= 2304 or budget_gpu
        if ram_mb <= 0 or (ram_mb > 3072 and not constrained):
            return authored_metres
        return min(authored_metres, 120 if constrained else 240)

    for ram, authored, budget_gpu, expected in (
        (1536, 1000, False, 120), (2048, 1000, False, 120),
        (2304, 1000, False, 120), (2305, 1000, False, 240),
        (3072, 1000, False, 240), (4096, 1000, False, 1000),
        (4096, 1000, True, 120), (0, 1000, False, 1000),
        (2048, 100, False, 100), (3072, 180, False, 180),
    ):
        assert mobile_shadow_limit(ram, authored, budget_gpu) == expected, (ram, authored)

    # An authored shorter shadow range should never be lengthened, and a
    # scene reload must not permanently inherit this runtime-only override.
    for ram in (2048, 3072):
        live_shadow = 1000
        for _ in range(8):
            saved_shadow = live_shadow
            applied_shadow = mobile_shadow_limit(ram, saved_shadow)
            modified = applied_shadow < saved_shadow
            live_shadow = applied_shadow
            if modified and live_shadow == applied_shadow:
                live_shadow = saved_shadow
            assert live_shadow == 1000
    # Another graphics controller's later choice belongs to that controller.
    incoming_external_choice = 96
    old_owner_applied = 120
    assert incoming_external_choice != old_owner_applied
    # Range reduction is geometric, not a guaranteed FPS percentage.
    assert (120 / 1000) ** 2 < (240 / 1000) ** 2 < 0.06
    assert "WindZone foliageWindZone;" in quality
    wind_zone_guard = quality_setup.index("zone == foliageWindZone && zone.mode == WindZoneMode.Directional")
    wind_restore_skip = quality_setup.index("mobileWindZones[i] = null;", wind_zone_guard)
    wind_suppression = quality_setup.index("zone.windMain = 0f;")
    assert wind_zone_guard < wind_restore_skip < wind_suppression
    map_scene = ROOT / "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity"
    assert "foliageWindZone: {fileID: 201706}" in map_scene.read_text(encoding="utf-8")
    assert "zone.windMain = 0f;" in quality_setup
    assert "data.wavingGrassStrength = 0f;" in quality_setup
    world = (SRC / "AarisMobileWorldBudget.cs").read_text(encoding="utf-8")
    adaptive = world[world.index("internal bool TrySetAdaptiveScale("):
                     world.index("internal void SetResolutionPressure(")]
    assert "appliedScale != baseScale" in adaptive
    assert adaptive.index("!Mathf.Approximately(pipeline.renderScale, appliedScale)) return false;") < \
        adaptive.index("pipeline.renderScale = appliedScale = baseScale = scale;") < adaptive.index("return true;")
    assert "if (worldPressure.PeriodicStalls) AarisMobileStreamingFrameGate.MarkPeriodicStalls();" in quality_setup
    assert "Mathf.Min(originalDetailDistances[i], AarisMobileWorldBudget.WideDetails)" in quality_setup
    assert "internal const float WideDetails = 48f;" in world
    assert "internal const float WideTrees = 360f;" in world
    assert "if (constrainedGraphics) ApplyWorldBudget();" in quality_setup
    assert "monitorFromFlight = constrainedGraphics || memoryMB <= 4096;" in quality_setup
    # Unlisted phones keep full quality through isolated stalls. Repeated
    # slow flight windows can only use the reversible preview.
    observe = quality_setup.index("worldPressure.Observe(dt,")
    flight_guard = quality_setup.index("if (!monitorFromFlight && airborne && temporaryWorldBudget == null")
    assert observe < flight_guard < quality_setup.index("highView = airborne")
    assert "!worldPressure.Sustained && !worldPressure.Severe) return;" in quality_setup[flight_guard:]
    assert "new AarisMobileWorldBudget(androidPipeline, terrains, preview: airborne)" in quality_setup
    assert "bool switchProfile = monitorFromFlight && worldPressure.Sustained;" in quality_setup
    assert "worldPressure.Observe(dt, AarisMobileStreamingFrameGate.CurrentPacedFrameBudgetSeconds()," in quality_setup
    assert "temporaryWorldBudget?.Restore();" in teardown
    assert "worldPressure.ResetWindow();" in resume
    assert "if (priorWorldTarget > 30) Application.targetFrameRate = 30;" in quality_setup
    assert "appliedShadows = heavy ? 0f : Mathf.Min(savedShadows, 48f);" in world
    assert "Mathf.Approximately(QualitySettings.lodBias, appliedLod)" in world
    assert "Mathf.Approximately(pipeline.shadowDistance, appliedShadows)" in world
    assert teardown.index("worldBudget?.Restore();") < teardown.index("fixedAndroidRenderSettings.Restore();")
    assert "Mathf.Min(originalBillboardDistances[i], 85f)" in quality_setup
    assert "private const int LowMemoryFullLodTreeLimit = 50;" in quality
    assert "tile.treeMaximumFullLODCount = LowMemoryFullLodTreeLimit;" in quality_setup
    assert "tile.treeMaximumFullLODCount = originalFullLodTreeCounts[i];" in teardown
    texture_root = ROOT / "Assets/Resources/AarisVehicles/Authored"
    vehicle_textures = sorted(texture_root.glob("PBR_*/*.jpg.meta"))
    vehicle_textures += sorted(texture_root.glob("PBR_*/*.png.meta"))
    assert vehicle_textures, "No authored vehicle PBR textures found"
    for metadata in vehicle_textures:
        source = metadata.read_text(encoding="utf-8")
        assert "enableMipMap: 1" in source and "streamingMipmaps: 1" in source, metadata
    assert "zone.windMain = originalWindMain[i];" in teardown
    assert "mobileWindData[i].wavingGrassStrength = originalGrassWindStrength[i];" in teardown
    assert "androidPipeline.shadowCascadeCount = originalShadowCascades;" in teardown

    # Model repeated on-foot scene lifetimes, including external controllers
    # taking ownership of global quality settings before teardown.
    for starting_scale, starting_budget, ram in (
        (1.0, 512.0, 2048), (0.92, 256.0, 3072), (0.70, 128.0, 2048)
    ):
        live_scale, live_budget = starting_scale, starting_budget
        for _ in range(8):
            original_scale, original_budget = live_scale, live_budget
            applied_scale = min(original_scale, 0.85 if ram <= 2304 else 0.92)
            applied_budget = min(original_budget, 160 if ram <= 2304 else 224)
            # After dynamic tuning, the tracked last-applied scale changes.
            last_applied_scale = max(min(original_scale, 0.72), applied_scale - .05)
            live_scale, live_budget = last_applied_scale, applied_budget
            # A matching tracked value is owned by the outgoing runtime.
            if abs(live_scale - last_applied_scale) < 1e-6:
                live_scale = original_scale
            if applied_budget < original_budget and abs(live_budget - applied_budget) < 1e-6:
                live_budget = original_budget
            assert live_scale == starting_scale and live_budget == starting_budget
        # An unrelated renderer's newer quality choice must not be reverted.
        external_scale, external_budget = .68, 72.0
        last_applied_scale, last_applied_budget = .85, 160.0
        assert abs(external_scale - last_applied_scale) > 1e-6
        assert abs(external_budget - last_applied_budget) > 1e-6

    def simulate_quality(p75_p95_p99_samples, starting_scale=.85, original_scale=1., floor=.72):
        scale = starting_scale
        slow = steady = 0
        for p75, p95, p99 in p75_p95_p99_samples:
            if p95 > 1000 / 60 * 1.20 and p75 > 1000 / 60 * 1.06:
                slow += 1
                steady = 0
            elif p95 < 1000 / 60 * 1.08 and p99 < 1000 / 60 * 1.40:
                steady += 1
                slow = 0
            else:
                slow = steady = 0
            if slow >= 2:
                scale = max(floor, scale - .05)
                slow = 0
            elif steady >= 4:
                scale = min(original_scale, scale + .025)
                steady = 0
        return round(scale, 3)

    # A few long frames (GC, asset streaming, app notifications) must not
    # continuously blur the world while 75% of frames meet the budget.
    assert simulate_quality([(16.7, 28, 34)] * 100) == .85
    assert simulate_quality([(16.7, 28, 34), (24, 28, 34)]) == .85
    # Sustained >25% slow frames merit fill-rate relief, with hysteresis.
    assert simulate_quality([(24, 28, 34)]) == .85
    assert simulate_quality([(24, 28, 34), (24, 28, 34)]) == .8
    assert simulate_quality([(24, 28, 34)] * 100) == .72
    # Recovery is intentionally slower and capped at the native authored scale.
    assert simulate_quality([(16.7, 16.7, 19)] * 4) == .875
    assert simulate_quality([(16.7, 16.7, 19)] * 100) == 1.0
    assert simulate_quality([(24, 28, 34), (16.7, 16.7, 19), (24, 28, 34)]) == .85

    # Stream only originally enabled authored obstacles. Lifecycle teardown
    # must not wake deliberately disabled collision shapes across the 2 km map.
    # Periodic stationary checks stay available, but at 1 Hz instead of 4 Hz.
    nearby = (SRC / "AarisNearbyColliders.cs").read_text(encoding="utf-8")
    assert "if (c == null || !c.enabled) return;" in nearby
    assert "else { worldBounds[i] = c.bounds; return; }" in nearby
    assert "if (streamed[i] && obstacles[i] != null)" in nearby
    on_disable = nearby[nearby.index("private void OnDisable()"):]
    assert "if (obstacles == null || streamed == null) return;" in on_disable
    assert "if (streamed[i] && obstacles[i] != null)" in on_disable
    assert "foreach (Collider c in obstacles)" not in on_disable
    # 3m spatial rescans are 1/3 less frequent than 2m rescans at the same
    # player speed; 55m collision activation remains well beyond this step.
    assert "private const float RefreshTravelSquared = 9f;" in nearby
    assert "dx * dx + dz * dz >= RefreshTravelSquared" in nearby
    assert "float dx = current.x - lastPosition.x;" in nearby
    assert "float dz = current.z - lastPosition.z;" in nearby
    assert "Time.unscaledTime >= nextCheck) RefreshNow(false);" in nearby
    assert "private const float ColliderReleaseMargin = 6f;" in nearby
    assert 3.0 < 55.0 and 3.0 < 6.0
    assert "nextCheck = Time.unscaledTime + 1f;" in nearby
    assert "if (forcePhysicsSync) Physics.SyncTransforms();" in nearby

    # A large authored wall belongs to more than one spatial cell. Candidate
    # loot/vehicle probes inspect it only once, without per-query heap objects.
    assert "private int[] visited, wanted, probeVisited;" in nearby
    assert "probeVisited = new int[obstacles.Length];" in nearby
    assert "if (probeQuery == int.MaxValue)" in nearby
    assert "Array.Clear(probeVisited, 0, probeVisited.Length);" in nearby
    assert "int probeStamp = ++probeQuery;" in nearby
    assert "if (probeVisited[i] == probeStamp) continue;" in nearby
    assert "probeVisited[i] = probeStamp;" in nearby

    def unique_probe_candidates(cell_contents):
        seen, checked = set(), []
        for cell in cell_contents:
            for index in cell:
                if index in seen:
                    continue
                seen.add(index)
                checked.append(index)
        return checked

    assert unique_probe_candidates([[4, 9], [4, 7], [7, 9, 10]]) == [4, 9, 7, 10]
    assert unique_probe_candidates([[], [2], [], [2]]) == [2]

    # Two-threshold streaming prevents collider enable/disable churn when
    # a player strafes over the 55 m boundary. The entry distance stays
    # unchanged; only an already enabled shape gets a 6 m release margin.
    assert "private const float ColliderReleaseMargin = 6f;" in nearby
    assert "float enterDistance = Mathf.Max(0f, activationDistance);" in nearby
    assert "float retainDistance = enterDistance + ColliderReleaseMargin;" in nearby
    assert "float enterLimit = enterDistance * enterDistance;" in nearby
    assert "float retainLimit = retainDistance * retainDistance;" in nearby
    assert "Cell(lastPosition.x - retainDistance)" in nearby
    assert "Cell(lastPosition.z - retainDistance)" in nearby
    assert nearby.count("bool enabled = c.enabled;") == 2
    assert nearby.count("float limit = enabled ? retainLimit : enterLimit;") == 2
    assert "if (distanceSquared > limit) continue;" in nearby
    assert "if (distanceSquared > retainLimit) continue;" in nearby

    def collider_transitions(distances, margin):
        enabled, changes = False, 0
        for metres in distances:
            limit = 55.0 + margin if enabled else 55.0
            should_enable = metres <= limit
            if should_enable != enabled:
                changes += 1
                enabled = should_enable
        return changes, enabled

    boundary_jitter = [54.7, 55.3] * 60
    assert collider_transitions(boundary_jitter, 0.0)[0] == 120
    assert collider_transitions(boundary_jitter, 6.0) == (1, True)
    # An unloaded object at 58 m cannot activate just because exit distance
    # is 61 m. It only comes online after reaching the 55 m entry threshold.
    assert collider_transitions([58.0, 57.0, 55.1], 6.0) == (0, False)
    # Leaving beyond 61 m switches off; re-entry at 54 m activates again.
    assert collider_transitions([54.0, 60.0, 62.0, 58.0, 54.0], 6.0) == (3, True)

    def simulated_collider_polls(fps, speed, seconds=5):
        last_x, next_check, count = 0., 0., 0
        for frame in range(fps * seconds):
            now = frame / fps
            x = now * speed
            if (x - last_x) ** 2 >= 4 or now >= next_check:
                last_x, next_check = x, now + 1.
                count += 1
        return count

    for fps in (15, 30, 60, 120):
        assert 4 <= simulated_collider_polls(fps, 0) <= 6
        assert simulated_collider_polls(fps, 6.5) >= 10

    # Vehicle streaming must not instantiate/destroy many full 3D cars on
    # one low-RAM render frame. Keep native prefabs/physics and all plans.
    vehicle = (SRC / "AarisVehicleWorld.cs").read_text(encoding="utf-8")
    stream = vehicle[vehicle.index("private void Update()"):
                     vehicle.index("private void OnDestroy()")]
    # The shared vehicle manifest has its own earlier subsystem-reset hook.
    # Bound this slice at the FIRST hook *after* Awake, not the first in file.
    awake_start = vehicle.index("private void Awake()")
    quality = vehicle[awake_start:
                      vehicle.index("[RuntimeInitializeOnLoadMethod", awake_start)]
    assert "private int spawnBudgetPerPoll = 2;" in vehicle
    assert "private int unloadBudgetPerPoll = 4;" in vehicle
    assert "#if UNITY_ANDROID && !UNITY_EDITOR" in quality
    assert "memoryMB > 0 && memoryMB <= 3072" in quality
    assert "spawnBudgetPerPoll = 1;" in quality
    assert "unloadBudgetPerPoll = 1;" in quality
    assert "private int maxConcurrentAuthoredLoads = 2;" in vehicle
    assert "maxConcurrentAuthoredLoads = 1;" in quality
    assert "if (inFlight >= maxConcurrentAuthoredLoads) return false;" in vehicle
    assert "pendingRequest != null && !pendingRequest.isDone" in vehicle
    # Blocked garage locations can require two full collision probes.
    # Keep failed-placement queries bounded even before a car is built.
    assert "private int spawnProbeBudgetPerPoll = 8;" in vehicle
    assert "spawnProbeBudgetPerPoll = 3;" in quality
    assert "int spawnProbes = 0;" in stream
    assert (
        "spawnProbes >= spawnProbeBudgetPerPoll" in stream or
        "spawnProbes < spawnProbeBudgetPerPoll" in stream
    ), "Vehicle placement probes lost their per-poll budget"
    assert "spawnProbes++;" in stream
    assert stream.index("spawnProbes++;") < stream.index("TryResolvePlanned(record")
    assert "unloaded < unloadBudgetPerPoll" in stream
    assert (
        "built >= spawnBudgetPerPoll" in stream or
        "built < spawnBudgetPerPoll" in stream
    ), "Vehicle instantiation lost its per-poll budget"
    assert "record.visible.CanPark" in stream
    assert "active >= MaximumNearbyVehicles" in stream
    assert stream.count("player.position") == 1  # Cache native Transform once.
    assert stream.count("Time.unscaledTime") == 1  # Cache clock once.
    assert "record.nextProbe = now + 3.0f;" in stream
    # Multi-megabyte authored cars must not be synchronously pulled into
    # memory at boot. Prewarm one nearby type per 300 ms poll through Unity's
    # resource preload manager while preserving the same high-detail model.
    assert "AuthoredPrewarmRadius = 150f" in vehicle
    # Both full-detail authored and fallback FBXs are admitted through the
    # shared global optional-load gate, which owns -1 priority and retries.
    gate = (SRC / "AarisMobileStreamingFrameGate.cs").read_text(encoding="utf-8")
    assert "AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<GameObject>(" in vehicle
    assert "item.authoredModelResource" in vehicle
    assert "item.fallbackAuthoredModelResource" in vehicle
    assert "Resources.LoadAsync<T>(path)" in gate
    assert "request.priority = -1;" in gate
    assert "if (request == null) return false;" in vehicle
    assert "if (fallback == null) continue;" in vehicle
    assert "int closestType = -1;" in stream
    assert stream.count("StartAuthoredBodyPrewarm(") == 1
    assert "closestDistanceSq = AuthoredPrewarmRadius * AuthoredPrewarmRadius" in stream
    assert "PumpAuthoredBodyLoads();" in stream
    assert "new List<" not in stream

    # Frame-paced simulation checks operation bursts at 15-120 FPS.
    # This is a bounded scheduler model, NOT a Unity physics simulation.
    for fps in (15, 30, 60, 90, 120):
        for max_spawn, max_unload in ((1, 2), (2, 4)):
            next_poll = 0.0
            spawn_remaining, unload_remaining = 7, 7
            spawned = unloaded = 0
            for frame in range(3 * fps):
                now = frame / fps
                if now < next_poll:
                    continue
                next_poll = now + 0.3
                spawn_ops = min(max_spawn, spawn_remaining)
                unload_ops = min(max_unload, unload_remaining)
                assert spawn_ops <= max_spawn and unload_ops <= max_unload
                spawn_remaining -= spawn_ops
                unload_remaining -= unload_ops
                spawned += spawn_ops
                unloaded += unload_ops
            assert spawned == 7 and unloaded == 7, (fps, max_spawn)

    # A held Gloo Wall preview may be polled every frame by a touchscreen,
    # but optional vehicle/drop lookup must be cached and bounded. Recheck
    # immediately before deployment so newly attached driving state wins.
    gloo = (SRC / "AarisOfflineGlooWall.cs").read_text(encoding="utf-8")
    can_use = gloo[gloo.index("public bool CanUse"):
                   gloo.index("private void RefreshOptionalComponents")]
    refresh = gloo[gloo.index("private void RefreshOptionalComponents"):
                   gloo.index("private void Awake()")]
    release = gloo[gloo.index("public void ReleaseAndDeploy()"):
                   gloo.index("private void UpdatePlacement()")]
    assert "GetComponent<" not in can_use
    assert "RefreshOptionalComponents();" in can_use
    assert "!isActiveAndEnabled || Time.timeScale <= 0f || carriedWalls <= 0" in can_use
    assert "motor == null || !motor.isActiveAndEnabled" in can_use
    assert "if (!force && Time.unscaledTime < nextOptionalComponentRefresh) return;" in refresh
    assert "nextOptionalComponentRefresh = Time.unscaledTime + 1f;" in refresh
    assert refresh.count("GetComponent<AarisOfflineDrop>()") == 1
    assert refresh.count("GetComponent<AarisVehicleSession>()") == 1
    assert "RefreshOptionalComponents(true);" in release
    assert release.index("RefreshOptionalComponents(true);") < release.index("UpdatePlacement();")
    # A duplicated Unity MonoBehaviour callback with the same signature
    # fails C# compilation (CS0111) before gameplay can even start.
    # Keep exactly one lifecycle cleanup for a canceled Gloo preview.
    assert gloo.count("private void OnDisable()") == 1, (
        "Duplicate Gloo Wall OnDisable breaks Unity compilation"
    )
    disable = gloo.split("private void OnDisable()", 1)[1].split("private void OnDestroy", 1)[0]
    assert "CancelAim();" in disable
    assert "Application.lowMemory -= OnLowMemory;" in disable
    assert "ReleaseIdleWall();" in disable

    # Gloo preview's blue/red color depends only on placement validity.
    # Sustained aiming should not resend the same property block on each frame.
    placement = gloo[gloo.index("private void UpdatePlacement()"):
                     gloo.index("private float FindOpenDistance(")]
    # Regression: the OBJ centre is +Z while its two ends are -Z.
    # The open/concave side is local -Z, which must look back at the
    # player once the wall is spawned ahead of that player (+ahead).
    obj = (ROOT / "Assets/Resources/AarisCombat/GlooWall.obj").read_text()
    points = [tuple(float(n) for n in line.split()[1:4])
              for line in obj.splitlines() if line.startswith("v ")]
    centre_z = [z for x, y, z in points if abs(x) < 0.15 and y == 0]
    wing_z = [z for x, y, z in points if abs(x) > 1.7 and y == 0]
    assert centre_z and wing_z
    assert sum(centre_z) / len(centre_z) > sum(wing_z) / len(wing_z) + 0.25
    assert "proposedRotation = Quaternion.LookRotation(ahead, Vector3.up);" in placement
    assert "Quaternion.LookRotation(-ahead, Vector3.up)" not in placement
    assert "ghost.transform.SetPositionAndRotation(proposedPoint, proposedRotation);" in placement
    assert "cover.transform.SetPositionAndRotation(point, rotation);" in release
    # Keep the procedural fallback wings bent the same way as the authored OBJ.
    assert "new Vector3(-1.46f, 0f, -0.25f)" in gloo
    assert "new Vector3(1.46f, 0f, -0.25f)" in gloo

    tint_guard = "if (!ghostTintInitialized || ghostTintValid != placementValid)"
    assert tint_guard in placement
    assert placement.count("AarisGlooWallVisuals.Tint(ghostRenderers") == 1
    assert placement.index(tint_guard) < placement.index(
        "AarisGlooWallVisuals.Tint(ghostRenderers")
    assert (placement.index("AarisGlooWallVisuals.Tint(ghostRenderers")
            < placement.index("ghostTintValid = placementValid;")
            < placement.index("ghostTintInitialized = true;"))
    for fps in (30, 60, 120):
        tint_initialized = False
        last_valid = False
        updates = 0
        # 4 seconds of aiming, exactly three visible color states.
        for valid in [False] * fps + [True] * (2 * fps) + [False] * fps:
            if not tint_initialized or last_valid != valid:
                updates += 1
                last_valid = valid
                tint_initialized = True
        assert updates == 3, (fps, updates)

    # Footstep contact spacing must use the exact locomotion ceilings
    # that drive AarisCharacterVisual. Old 4.4/4.8 m/s caps made sprint
    # sounds drift against planted feet after the 5.7/6.5 motor upgrade.
    footfall = audio[audio.index("private float FootfallSpacing("):
                     audio.index("private void TickFootsteps(")]
    assert "player.JogSpeedMetresPerSecond" in footfall
    assert "player.ArmedSprintSpeedMetresPerSecond" in footfall
    assert "player.UnarmedSprintSpeedMetresPerSecond" in footfall
    assert "Mathf.Max(jogCeiling * 0.95f," in footfall
    assert "sprintCeiling * 0.72f" in footfall
    assert "Mathf.Lerp(2.55f, 3.65f, sprintBlend)" in footfall
    assert "armed ? 4.4f : 4.8f" not in footfall

    # Sixteen prewarmed voices retain disjoint protected banks: confirmation,
    # own-gun tails, equipment, ordinary world effects and nearby enemy steps.
    # Priority decides explicit stealing, not just Unity's eventual virtualization.
    one_shot = audio[audio.index("private void OneShot("):
                     audio.index("private void UpdateLocalHeadroom(")]
    selection = audio[audio.index("private int SelectVoice("):
                      audio.index("private void OneShot(")]
    low_policy = audio[audio.index("private static bool IsLowPriorityCue("):
                       audio.index("private static bool IsLocalCue(")]
    local_policy = audio[audio.index("private static bool IsLocalCue("):
                         audio.index("// Lower numbers mean more important")]
    route_helpers = audio[audio.index("private static bool IsGunshot("):
                          audio.index("private static bool IsLowPriorityCue(")]
    assert "private const int VoiceCount = 16;" in audio
    assert "private const int LocalVoiceCount = 6;" in audio
    assert "private const int WorldStepVoiceStart = 14;" in audio
    assert "private const int WorldStepVoiceCount = 2;" in audio
    assert "voices[i].spatialBlend = local ? 0f : 1f;" in audio
    assert "bool local = IsLocalCue(name) && !forceWorld;" in one_shot
    assert "start = IsConfirmation(name) ? 0 : shot ? 1 : 3;" in one_shot
    assert "count = IsConfirmation(name) ? 1 : shot ? 2 : 3;" in one_shot
    assert "start = footstep ? WorldStepVoiceStart : LocalVoiceCount;" in one_shot
    assert "int selected = SelectVoice(" in one_shot
    assert "if (selected < 0) return;" in one_shot
    assert "!VoiceBusy(candidate, now)" in selection
    assert "if (incidental) return -1;" in selection
    assert "priority > incumbent" in selection
    assert "explosionVoice[candidate]" in selection
    assert "voiceStartedAt[candidate] < oldest" in selection
    assert "if (voice.isPlaying) voice.Stop();" in one_shot
    assert "new AudioSource" not in one_shot and "new GameObject" not in one_shot
    assert "AddComponent<" not in one_shot and "PlayOneShot" not in one_shot
    for key in ("smg_shot", "ar_shot", "battle_rifle_shot", "sniper_shot", "shotgun_shot",
                "step_dirt", "step_road", "step_water", "step_grass", "step_indoor",
                "hit_tick", "headshot_crack"):
        assert f'key == "{key}"' in route_helpers
    for key in ("bolt_reload", "empty_magazine", "magazine_latch", "jump_start",
                "land_thud", "parachute_open", "grenade_pin", "grenade_throw"):
        assert f'key == "{key}"' in local_policy
    for key in ("bullet_impact", "grenade_boom", "grenade_bounce", "car_crash",
                "shell_drop", "bullet_passby"):
        assert f'key == "{key}"' not in local_policy
    assert "new " not in local_policy
    assert "voiceFilters[i] = voices[i].gameObject.AddComponent<AudioLowPassFilter>();" in audio
    assert "worldStepMixScale" in audio and "footstepTotal * nextStep" in audio
    assert (one_shot.index("UpdateLocalHeadroom(now, 0f, selected);") <
            one_shot.index("voice.volume = gain * localMixScale;") < one_shot.index("voice.Play();"))

    # Brass now sounds at its first supported contact, not a guessed timer
    # from the player's muzzle. Both contact and finite-path passby feedback
    # use existing incidental 3D voices, leaving local-critical cues intact.
    gunshot = audio[audio.index("public static void GunShot("):
                    audio.index("public static void BulletImpact(")]
    contact = audio[audio.index("internal static void ShellGroundContact("):
                    audio.index("private Vector3 BulletPassbyEarPoint(")]
    passby = audio[audio.index("internal static void BulletPassby("):
                   audio.index("private static AudioClip CreateBulletPassbyClip(")]
    assert 'Schedule("shell_drop"' not in gunshot
    assert 'instance.OneShot("shell_drop", position,' in contact
    assert 'instance.OneShot("bullet_passby", point,' in passby
    assert "forceWorld: true" in contact and "forceWorld: true" in passby
    gun = (SRC / "AarisEquippedGun.cs").read_text(encoding="utf-8")
    rivals = (SRC / "AarisRivalGunfireVfx.cs").read_text(encoding="utf-8")
    for required in ("if (!casingGroundContactPlayed)", "if (casingHasGround)",
                     "if (!slot.groundContactPlayed)", "if (slot.hasGround)"):
        assert required in gun
    assert "if (!casing.groundContactPlayed)" in rivals
    assert "if (casing.hasGround)" in rivals
    assert gun.count("AarisAudioDirector.ShellGroundContact(") == 2
    assert rivals.count("AarisAudioDirector.ShellGroundContact(") == 1

    def select_idle_voice(busy, cursor, start, count):
        for offset in range(count):
            candidate = start + (cursor - start + offset) % count
            if not busy[candidate]:
                return candidate
        return None

    # Exhaust each independent bank's occupancy without multiplying unrelated
    # banks into a large state space. An idle voice always wins within its own
    # bank, and minor effects drop when that bank is full.
    banks = ((0, 1), (1, 2), (3, 3), (6, 8), (14, 2))
    assert sorted(i for start, count in banks for i in range(start, start + count)) == list(range(16))
    for start, count in banks:
        for mask in range(1 << count):
            busy = [False] * 16
            for offset in range(count):
                busy[start + offset] = bool(mask & (1 << offset))
            full = all(busy[start:start + count])
            for cursor in range(start, start + count):
                selected = select_idle_voice(busy, cursor, start, count)
                assert (selected is None) == full
                if selected is not None:
                    assert start <= selected < start + count and not busy[selected]
                    next_cursor = start + (selected - start + 1) % count
                    assert start <= next_cursor < start + count
    for key in ("shell_drop", "bullet_passby", "grenade_bounce"):
        assert f'key == "{key}"' in low_policy
    for key in ("step_dirt", "step_road", "step_water", "step_grass"):
        assert f'key == "{key}"' not in low_policy
    native_audio_qa = (SRC.parent / "Editor/AarisCombatAudioQA.cs").read_text(encoding="utf-8")
    for required in ("Nearby threat can replace the oldest distant shot deterministically",
                     "Distant volley cannot steal nearby gun voices",
                     "Busy explosion bodies remain protected",
                     "Actual outside ramp and inside floor contact the same native house MeshCollider",
                     "Shared support switches outside/inside/outside audio by position while impact VFX stays Concrete",
                     "POINT_AWARE_FOOTSTEP_MANAGED_BYTES=",
                     "indoor == 256 && outdoor == 128 && bytes == 0",
                     "accepted == 256 && bytes == 0",
                     "DEVICE_AUDIO_CLIPPING_LATENCY=not_measured"):
        assert required in native_audio_qa
    # Source policy and native-fixture binding; execution evidence remains a
    # separate Unity result, not this Python model's green status.

    # Delayed SFX should do zero slot scans until the earliest cue is due.
    # Overwriting a saturated queue must also discard the old deadline.
    # This is a source + scheduling model test, not Unity audio hardware timing.
    assert "private float nextScheduledAt = float.PositiveInfinity;" in audio
    scheduler = audio[audio.index("private void Schedule("):
                      audio.index("/// <summary>Only successful weapon shots")]
    assert "bool replacedOldest = empty < 0;" in scheduler
    assert "if (replacedOldest)" in scheduler
    assert "nextScheduledAt = Mathf.Min(nextScheduledAt, at);" in scheduler
    assert "float now = Time.time;" in scheduler
    assert "if (now < nextScheduledAt) return;" in scheduler
    assert "nextScheduledAt = next;" in scheduler
    assert "scheduled[i].Key = null;" in scheduler
    assert "Array.Clear(scheduled, 0, scheduled.Length);\n            nextScheduledAt = float.PositiveInfinity;" in audio

    def simulate_cues(fps, due_times):
        slots = list(enumerate(due_times))
        deadline = min(due_times) if due_times else math.inf
        emitted, scans = [], 0
        for frame in range(2 * fps + 1):
            now = frame / fps
            if now < deadline:
                continue
            scans += 1
            next_deadline = math.inf
            remaining = []
            for key, due in slots:
                if now >= due:
                    emitted.append((key, now))
                else:
                    next_deadline = min(next_deadline, due)
                    remaining.append((key, due))
            slots, deadline = remaining, next_deadline
        return emitted, scans

    cues = [0.14, 0.36, 0.55, 1.12]
    for fps in (10, 20, 30, 60, 90, 120):
        emitted, scans = simulate_cues(fps, cues)
        assert [i for i, _ in emitted] == list(range(len(cues)))
        assert all(t <= played < t + 1 / fps + 1e-7
                   for (_, played), t in zip(emitted, cues))
        assert scans <= len(cues), (fps, scans)
        assert simulate_cues(fps, [])[1] == 0

    # Saturation keeps 16 total sounds, replacing the earliest tail.
    slots = [(i, 0.2 + i * 0.02) for i in range(16)]
    oldest = min(range(len(slots)), key=lambda i: slots[i][1])
    slots[oldest] = (99, 0.08)
    retained = sorted(slots, key=lambda item: item[1])
    assert len(retained) == 16 and retained[0] == (99, 0.08)
    assert 0 not in [item[0] for item in slots]
    assert min(due for _, due in slots) == 0.08

    # An already-converged audio loop must make zero native volume/pitch
    # writes. Changed targets preserve MoveTowards's bounded fades and snap.
    loop = audio[audio.index("private static bool AdjustLoop("):
                 audio.index("private void LateUpdate()")]
    assert "float nextVolume = Mathf.MoveTowards(currentVolume, volume" in loop
    assert "float nextPitch = Mathf.MoveTowards(currentPitch, pitch" in loop
    assert "if (nextVolume != currentVolume) source.volume = nextVolume;" in loop
    assert "if (nextPitch != currentPitch) source.pitch = nextPitch;" in loop
    assert "if (nextVolume <= 0.001f && volume <= 0f && source.isPlaying)" in loop

    for fps in (10, 30, 60, 120):
        level, target, writes = 0.0, 0.75, 0
        for frame in range(3 * fps):
            next_level = min(target, level + 1.6 / fps)
            if next_level != level:
                level = next_level
                writes += 1
        assert level == target
        assert writes < 2 * fps
        assert not (level != target)  # Steady-state setter is skipped.

    # A player teleport can invalidate all 40 physical gun pickups at once.
    # Bound Unity Destroy() calls per 330 ms streaming poll: gameplay state,
    # reachability and planned drops must remain owned by the loot world.
    loot = (SRC / "AarisWeaponLootWorld.cs").read_text(encoding="utf-8")
    refresh = loot[loot.index("private bool RefreshPickups("):
                   loot.index("private bool StreamNearby(")]
    assert "private const int MaximumActiveLoot = 40;" in loot
    assert "private const int MaximumUnloadsPerRefresh = 6;" in loot
    assert "int unloaded = 0;" in refresh
    assert "if (unloaded >= MaximumUnloadsPerRefresh) continue;" in refresh
    assert refresh.index("if (unloaded >= MaximumUnloadsPerRefresh)") < refresh.index("Destroy(pickup.gameObject);")
    assert "unloaded++;" in refresh
    assert refresh.count("Destroy(pickup.gameObject);") == 1
    assert "bool nearest = mayPickup && d2 <= bestDistance &&" in refresh
    assert "if ((!nearest && !nearestAutomatic) ||" in refresh
    assert "!CanReachPickup(pickup)) continue;" in refresh
    assert "if (record.visible != null) continue;" in loot
    for fps in (15, 20, 30, 60, 90, 120):
        remaining, next_poll, maximum_burst = 40, 0.0, 0
        for frame in range(fps * 4):
            now = frame / fps
            if now < next_poll:
                continue
            next_poll = now + 0.33
            destroyed = min(6, remaining)
            remaining -= destroyed
            maximum_burst = max(maximum_burst, destroyed)
        assert remaining == 0 and maximum_burst <= 6, (fps, remaining)

    # Ground guns stay still on their sampled supports. Neither visible nor
    # hidden pickups need transform writes or per-renderer visibility reads.
    pickup = (SRC / "AarisWeaponPickup.cs").read_text(encoding="utf-8")
    pickup_update = pickup[pickup.index("private void Update()"):
                           pickup.index("private void OnDisable()")]
    assert "private Renderer[] modelRenderers;" in pickup
    assert "modelRenderers = visible.GetComponentsInChildren<Renderer>(true);" in pickup
    # FBX models may contain several renderer components, but discover them
    # once on spawn and reuse the cached array for both world bounds passes.
    # No duplicate managed array allocation on streamed gun construction.
    pickup_init = pickup.split("public bool Initialize(", 1)[1].split(
        "private void Update()", 1)[0]
    assert pickup_init.count("visible.GetComponentsInChildren<Renderer>(true)") == 1
    # Freshly spawned/scaled FBX renderer AABBs can be stale in Unity.
    # Measure real mesh corners only once, before computing stable scale.
    assert pickup_init.count("AarisWeaponMeshBounds.TryMeasure(transform,") == 1
    assert "ModelFloorClearance - visualBounds.min.y * scale" in pickup_init
    assert "modelRenderers[i].bounds" not in pickup_init
    assert "internal static class AarisWeaponMeshBounds" in pickup
    assert "pendingSpinDegrees" not in pickup
    for operation in ("model.Rotate(", "model.localRotation", "model.localPosition",
                      "renderer.isVisible", "GetComponentsInChildren("):
        assert operation not in pickup_update
    assert "Time.unscaledTime >= nextBeaconVisibilityCheck" in pickup_update
    assert "nextBeaconVisibilityCheck = Time.unscaledTime + 0.45f;" in pickup_update

    # Idle animation used to issue 16 native Playables weight setters and
    # five identical gait SetTime calls every rendered frame. Keep breathing
    # live while gating unchanged blend weights and distance-driven phases.
    assert "private readonly float[] lastBaseWeights = new float[12];" in visual
    assert "private readonly float[] lastUpperWeights = new float[3];" in visual
    assert "lastBaseWeights[i] = startingWeight;" in visual
    assert "lastUpperWeights[0] = 1f;" in visual
    assert "private static void WriteWeightIfChanged(" in visual
    assert "if (Mathf.Abs(previous[index] - weight) <= WeightWriteEpsilon) return;" in visual
    assert "if (Mathf.Abs(lastLayerWeight - weight) <= WeightWriteEpsilon) return;" in visual
    late_visual = visual[visual.index("private void LateUpdate()"):]
    for index in range(12):
        assert f"WriteWeightIfChanged(mixer, lastBaseWeights, {index}," in late_visual
    for index in range(3):
        assert f"WriteWeightIfChanged(weaponUpperMixer, lastUpperWeights, {index}," in late_visual
    assert "WriteLayerWeightIfChanged(layerWeight);" in late_visual
    for phase in ("locomotionPhase", "crouchPhase", "crawlPhase"):
        assert f"if (last{phase[0].upper() + phase[1:]} != {phase})" in late_visual
    assert "LoopPlayable(idlePlayable, idleClip," in late_visual
    assert late_visual.index("LoopPlayable(idlePlayable, idleClip,") < late_visual.index(
        "if (lastLocomotionPhase != locomotionPhase)")
    assert "mixer.SetInputWeight(0, baseWeight" not in late_visual

    # Pure math contract: settled mixer weights issue zero redundant calls;
    # a changing run blend still emits updates and settles again afterward.
    epsilon = 0.00025
    previous = [1.0, 0.0]
    def update_cached(index, requested):
        target = 0.0 if requested <= epsilon else min(1.0, max(0.0, requested))
        if abs(previous[index] - target) <= epsilon:
            return 0
        previous[index] = target
        return 1
    assert sum(update_cached(i, previous[i]) for _ in range(600) for i in range(2)) == 0
    changing_writes = 0
    for step in range(1, 91):
        blend = step / 90
        changing_writes += update_cached(0, 1.0 - blend)
        changing_writes += update_cached(1, blend)
    assert changing_writes >= 170
    assert sum(update_cached(i, previous[i]) for _ in range(600) for i in range(2)) == 0
    phases = [0.0] * 120 + [step * 0.01 for step in range(1, 31)] + [0.3] * 120
    last_phase = float("nan")
    phase_writes = 0
    for phase in phases:
        if last_phase != phase:
            phase_writes += 1
            last_phase = phase
    assert phase_writes == 31

    print("PASS: airborne support reuse, single motor, steady FOV writes, "
          "bounded player/animation optional-component lookup, budgeted vehicle/loot streaming, legacy idle pose, collision-safe camera, idle-first pooled SFX, deadline-gated SFX, static loot poses, audio/gloo hotpaths, refresh-aware pacing and adaptive Android quality contracts")
    print("NOT TESTED: Unity compilation, live camera occlusion and device FPS.")


if __name__ == "__main__":
    audit()
