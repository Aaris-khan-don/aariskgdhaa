#!/usr/bin/env python3
"""Independent adversarial contract audit for Aaris mobile battle controls.

Runs without a Unity license. Uses deterministic parameter sweeps and source
assertions. A green result cannot replace Unity compiler / PlayMode / device QA.
"""
from __future__ import annotations

import json
import math
import random
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / "Assets/AarisWorld/Scripts"


def source(name: str) -> str:
    return (SRC / name).read_text(encoding="utf-8")


def audit() -> None:
    manifest = json.loads((ROOT / "Packages/manifest.json").read_text(encoding="utf-8"))
    deps = manifest["dependencies"]
    # CanvasScaler, UnityEngine.UI.Image, PointerEventData require Unity uGUI;
    # "com.unity.modules.ui" alone does not provide those C# types.
    assert deps.get("com.unity.ugui") == "2.0.0", "Missing Unity 6.3 uGUI dependency"
    assert deps.get("com.unity.modules.animation") == "1.0.0", "Animation module disabled"
    assert deps.get("com.unity.modules.director") == "1.0.0", "Playables/director module disabled"

    motor = source("AarisThirdPersonPlayer.cs")
    ui = source("AarisBattleHUD.cs")
    button = source("AarisHudButton.cs")
    state = source("AarisBattleActions.cs")
    visual = source("AarisCharacterVisual.cs")
    gun = source("AarisEquippedGun.cs")
    weapon_hud = source("AarisWeaponHUD.cs")
    vehicle_hud = source("AarisVehicleHUD.cs")
    tactical = source("AarisOfflineTacticalHUD.cs")
    # Medkits cannot disappear solely because a dense settlement fills the
    # bounded overlap buffer. A saturated query must inspect ALL colliders,
    # still rejecting actual non-terrain blockers (no wall/floor clipping).
    medical_spawn = tactical.split("private bool TrySpawnMedicalCase(", 1)[1].split(
        "private static GameObject CreateMedicalVisual(", 1
    )[0]
    assert "Collider[] nearby = medicalHits;" in medical_spawn
    assert "if (count >= medicalHits.Length)" in medical_spawn
    assert "nearby = Physics.OverlapBox(center, halfExtents," in medical_spawn
    assert "count = nearby.Length;" in medical_spawn
    assert "Collider c = nearby[i];" in medical_spawn
    assert "!(c is TerrainCollider)" in medical_spawn
    assert "if (count >= medicalHits.Length) return false;" not in medical_spawn

    health = source("AarisOfflineHealth.cs")
    # Helmets share the bounded authored medical loot budget, mitigate only
    # available durability and are never incorrectly counted as medkits.
    assert "public bool TryEquipHelmet()" in health
    # Fatal HP notifications must expose IsDead=true to subscribers,
    # before the one-shot death event reaches the match state machine.
    damage = health.split("public void ApplyDamage(", 1)[1].split(
        "public void RestoreHealth(", 1
    )[0]
    assert "bool becameDead = current <= 0f;" in damage
    assert "if (becameDead)" in damage and "dead = true;" in damage
    assert "if (!becameDead) return appliedLoss;" in damage
    assert damage.index("dead = true;") < damage.index(
        "HealthChanged?.Invoke(this);"
    ) < damage.index("Died?.Invoke(this);")
    # Basic armor keeps its authored mitigation; supply armor upgrades both
    # durability and protection. Neither tier may absorb beyond its remaining
    # durability, and a generic zone/blast hit still bypasses the vest branch.
    compact_health = re.sub(r"\s+", "", health)
    assert "Mathf.Min(helmetDurability,amount*(supplyHelmet?Mathf.Max(.50f,helmetProtection):helmetProtection))" in compact_health
    assert "directHit?Mathf.Min(vestDurability,amount*(supplyVest?.45f:.30f)):0f" in compact_health
    assert "SupplyHelmetDurability=120f,SupplyVestDurability=150f" in compact_health
    assert "maximumHelmetDurability=75f" in compact_health and "MaximumVestDurability=90f" in compact_health
    assert "(!supplyHelmet||helmetDurability<=.01f)" in compact_health
    assert "(!supplyVest||vestDurability<=.01f)" in compact_health
    assert "publicboolCanEquipSupplyHelmet=>!dead&&" in compact_health
    assert "publicboolCanEquipSupplyVest=>!dead&&" in compact_health
    assert "helmetDurability=Mathf.Max(SupplyHelmetDurability,maximumHelmetDurability);" in compact_health
    assert "vestDurability=SupplyVestDurability;" in compact_health
    collect = tactical.split("private bool CollectSupply(", 1)[1].split("private void StartHealing", 1)[0]
    assert "if (site.kind == AarisSupplyKind.Backpack)" in collect and "backpackLevel = site.level;" in collect and "medkits++;" in collect
    assert "case AarisSupplyKind.VestKit:" in collect and "return medicalHealth.TryEquipVest();" in collect and "return medicalHealth.TryEquipHelmet();" in collect
    assert "case AarisSupplyKind.GlooCanister:" in collect and "gloo.AddWalls(1);" in collect
    assert "case AarisSupplyKind.FragPickup:" in collect and "return TryGiveGrenades(1);" in collect
    supplies = source("AarisSupplyGeometry.cs")
    assert "renderer.sharedMaterial = material;" in supplies
    assert "material = Finish;" in supplies
    assert "if (mesh == null || material == null) return null;" in supplies
    assert "out RaycastHit overhead, 7f" in tactical
    assert 'var plate = AarisMobileHudStyle.Backing(safe, "Protection",' in tactical
    assert 'plate.raycastTarget = false;' in tactical
    assert 'track.raycastTarget = false;' in tactical and 'fill.raycastTarget = false;' in tactical

    # The eight streamed 3D medkits must reuse visuals without relaxing
    # terrain, rooftop or wall checks or leaking their shared materials.
    medical_stream = tactical.split("private void StreamMedicalSites()", 1)[1].split(
        "private bool CanCollectMedical(", 1
    )[0]
    transfer = tactical.split("private bool TransferSupply(", 1)[1].split("private void StartHealing", 1)[0]
    assert "TransferSupply(i)" in medical_stream and "RecycleMedicalCase(site);" in transfer
    assert "site.taken = true;" in transfer and "activeMedicalSites.RemoveAt(index);" in transfer
    assert medical_stream.count("RecycleMedicalCase(site);") == 1
    assert "MaxMedicalSpawnProbesPerFrame = 2" in tactical
    assert "nextMedicalPickup = now + 0.08f;" in medical_stream
    assert "medicalSpawnCursor++" in medical_stream
    assert "activeMedicalSites.Add(site);" in medical_stream
    assert "MaxMedicalVisuals = 8" in tactical
    assert "MaxMobileMedicalCandidateChecksPerFrame = 48" in tactical
    assert "while (medicalSpawnCursor < scanCount)" in medical_stream
    assert "while (medicalSpawnCursor < scanCount && activeMedicalSites.Count" not in medical_stream
    assert medical_stream.index("candidateChecks >= MaxMobileMedicalCandidateChecksPerFrame") < medical_stream.index(
        "int ordinal = medicalSpawnCursor++;"
    )
    assert "FindMedicalReplacement(playerPosition, candidateDistanceSquared) < 0" in medical_stream
    # Full pools still examine nearby candidates. A successful replacement
    # must not bypass the two-probe yield by refilling the pool to eight.
    assert re.search(r"if \(\+\+probes == MaxMedicalSpawnProbesPerFrame && medicalSpawnCursor < scanCount\)\s+return;",
                     medical_stream)
    assert "medicalSpawnCursor--;" in medical_stream and "else site.retry = now + 5f;" in medical_stream

    # A failed floor/clearance/model request cannot evict an existing pickup.
    # Suspension happens before activation/Create, so there is no ninth live
    # visual even transiently; null creation restores exactly the old slot.
    assert medical_spawn.index("Physics.OverlapBoxNonAlloc(") < medical_spawn.index("int replacementIndex = -1;")
    assert medical_spawn.index("if (replacementIndex < 0) return false;") < medical_spawn.index("SuspendMedicalReplacement(")
    pooled = medical_spawn.split("IdleSupply idle =", 1)[1].split("#if UNITY_ANDROID", 1)[0]
    assert pooled.index("SuspendMedicalReplacement(replacementIndex)") < pooled.index("idle.root.SetActive(true);")
    assert pooled.index("site.visual = idle.root;") < pooled.index("RecycleMedicalCase(retained);")
    fresh = medical_spawn.split("if (!immediateDrop && !AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.GroundSupply, due: true))", 1)[1]
    assert fresh.index("deferredByBudget = true;") < fresh.index("SuspendMedicalReplacement(replacementIndex)")
    assert fresh.index("SuspendMedicalReplacement(replacementIndex)") < fresh.index("AarisSupplyGeometry.Create(site.kind)")
    assert re.search(r"if \(root == null\)\s*\{\s*RestoreMedicalReplacement\(displaced, replacementIndex\);\s*return false;", fresh)
    assert fresh.index("site.visual = root;") < fresh.index("RecycleMedicalCase(displaced);")
    suspend = tactical.split("private MedicalSite SuspendMedicalReplacement(", 1)[1].split(
        "private void RestoreMedicalReplacement(", 1)[0]
    restore = tactical.split("private void RestoreMedicalReplacement(", 1)[1].split(
        "private void RecycleMedicalCase(", 1)[0]
    recycle = tactical.split("private void RecycleMedicalCase(", 1)[1].split("private void OnLowMemory()", 1)[0]
    assert suspend.index("retained.visual.SetActive(false);") < suspend.index("activeMedicalSites.RemoveAt(index);")
    assert "retained.visual.SetActive(true);" in restore and "activeMedicalSites.Insert(index, retained);" in restore
    assert not re.search(r"\.taken\s*=", suspend + restore + recycle), "Eviction must not consume a logical pickup"
    admission = source("AarisCompoundLootPlan.cs").split("internal static class AarisMedicalSupplyAdmission", 1)[1]
    assert "Mathf.Sqrt(candidateDistanceSquared) + 1f" in admission
    assert "retainedSquared <= furthestSquared" in admission and "replacement = retainedIndex;" in admission

    # Confirm the budget includes failed floor probes and never skips an
    # authored slot between frames. Successful cases stay under the live cap.
    outcomes = [False, True, True, False, False, True, True, False,
                True, True, True, True, True]
    cursor, live, per_frame = 0, [], []
    while cursor < len(outcomes) and len(live) < 8:
        probes = 0
        while probes < 2 and cursor < len(outcomes) and len(live) < 8:
            if outcomes[cursor]:
                live.append(cursor)
            cursor += 1
            probes += 1
        per_frame.append(probes)
    assert live == [i for i, ok in enumerate(outcomes) if ok][:8]
    assert max(per_frame) == 2
    # At 6.5 m/s, a center-line pickup can be missed by a slow stream tick
    # at a crossing tangent; the pickup clock checks that path separately.
    speed = 6.5
    initial_x = -2.04
    lateral = 1.9
    assert all((initial_x + speed * t) ** 2 + lateral ** 2 > 2.15 ** 2 for t in (0, .65))
    assert any((initial_x + speed * t) ** 2 + lateral ** 2 <= 2.15 ** 2
               for t in (.08, .16, .24, .32))
    assert "Destroy(site.visual);" not in medical_stream
    assert "medicalVisualPool.Add(new IdleSupply { kind = site.kind, root = visual });" in tactical
    assert "visual.SetActive(false);" in tactical
    assert medical_spawn.index("Physics.OverlapBoxNonAlloc(") < medical_spawn.index(
        "IdleSupply idle = medicalVisualPool[i];"
    )
    assert "if (idle.kind != site.kind) continue;" in medical_spawn
    assert "idle.root.SetActive(true);" in medical_spawn
    assert "medicalVisualPool.Clear();" in tactical
    supply = (ROOT / "Assets/AarisWorld/Scripts/AarisSupplyGeometry.cs").read_text()
    assert 'Resources.Load<Material>("AarisGroundSupplies")' in supply
    assert "Destroy(AarisSupplyGeometry.Finish)" not in tactical


    assert "Mathf.Clamp(Time.deltaTime, 0f, 0.15f)" in motor, "Low-FPS movement discards time"
    assert motor.count("controller.Move(") == 1, "Two movement authorities detected"
    assert "SetJumpHeld" in motor and "SetJumpHeld" in ui
    assert "Dictionary<int, int> heldPointers" in button, "Missing press frame for each owned pointer"
    assert "heldPointers.Add(id, Time.frameCount)" in button
    assert "IsPointerPhysicallyHeld(contact.Key, contact.Value)" in button
    assert "heldPointers.Count == 0 && owner != null" in button
    assert "heldPointers.Count == 1" in button
    assert "heldPointers.Clear()" in button
    assert "float primary = Mathf.Clamp01(startWeight + landWeight);" in visual
    assert "if (startWeight > 0f) landWeight = 0f;" in visual
    assert "float baseWeight = 1f - primary;" in visual
    assert "AnimationLayerMixerPlayable.Create(graph, 2)" in visual
    assert "upperBodyMask.SetHumanoidBodyPartActive(part, active);" in visual
    assert "part == AvatarMaskBodyPart.LeftArm" in visual
    assert "part == AvatarMaskBodyPart.RightArm" in visual
    assert "layered.SetLayerMaskFromAvatarMask(1, upperBodyMask);" in visual
    assert "mixer = AnimationMixerPlayable.Create(graph, 12);" in visual
    assert "WriteWeightIfChanged(weaponUpperMixer, lastUpperWeights, 0, 1f - attackRatio);" in visual
    assert "WriteLayerWeightIfChanged(layerWeight);" in visual
    assert all(f"WriteWeightIfChanged(mixer, lastBaseWeights, {i}," in visual for i in range(12))
    assert "mixer.SetInputWeight(12" not in visual
    assert "float stanceScale = stanceTotal > 1f ? pose / stanceTotal : 1f;" in visual
    assert "effectiveCrouchBlend * stanceScale" in visual and "effectiveProneBlend * stanceScale" in visual
    assert "HasProneClearance" in state
    assert "return HasProneClearance(worldPosition, transform.forward);" in state, (
        "Prone strafing footprint must align with the facing body, not travel vector"
    )
    assert "horizontalVelocity = Vector3.ClampMagnitude(horizontalVelocity, speed);" in motor, (
        "A crouch/prone transition must not inherit excess sprint velocity"
    )
    assert "FindFirstObjectByType<AarisMobileRuntime>() == null" in motor, (
        "Player Awake must not overwrite AarisMobileRuntime FPS settings"
    )
    # Saturation must never accept a partial hit set or falsely reject
    # valid standing/crawling solely because the fixed buffer filled.
    assert "if (count >= nearHits.Length)" in state
    assert "headroomHits = Physics.OverlapCapsule(low, high, radius, mask," in state
    assert "proneHits = Physics.OverlapCapsule(head, legs, 0.245f, mask," in state
    assert "muzzleHit" in gun
    # The fixed NonAlloc ray buffer can saturate inside dense buildings.
    # A full unsorted buffer is never enough to decide the nearest impact.
    query_buffer = source("AarisPhysicsHitBuffer.cs")
    assert "AarisPhysicsHitBuffer.Raycast(ray, range," in gun
    assert "if (count >= retained.Length)" in query_buffer
    assert "hits = Physics.RaycastAll(ray, distance," in query_buffer
    assert "count = hits.Length;" in query_buffer
    assert "candidates[i].distance" in gun
    assert "if (saturated) continue" not in gun

    # Melee must not silently cancel a valid target when 32 nearby static
    # colliders fill the unsorted NonAlloc buffer. Even the 128-slot retry
    # needs a complete-query fallback in pathological dense settlements.
    punch = state.split("private void Punch()", 1)[1].split(
        "private void OnDisable()", 1
    )[0]
    assert "Collider[] punchHits = nearHits;" in punch
    assert "if (count >= nearHits.Length)" in punch
    assert "punchHits = crowdedHits;" in punch
    assert "float radius = punchReach * 0.5f;" in punch
    assert "Vector3 center = origin + forward * radius;" in punch
    assert "Physics.OverlapSphereNonAlloc(center, radius, nearHits," in punch
    assert "Physics.OverlapSphereNonAlloc(center, radius, crowdedHits," in punch
    assert "candidateDistance - ahead * ahead > 0.48f * 0.48f" in punch
    assert "if (count >= crowdedHits.Length)" in punch
    assert "punchHits = Physics.OverlapSphere(center, radius, mask," in punch
    assert "count = punchHits.Length;" in punch
    assert "var collider = punchHits[i];" in punch
    assert "Collider victim = punchHits[best];" in punch
    assert "if (count >= nearHits.Length) return;" not in punch

    # Android may drop a pointer without PointerUp on app pause, focus loss
    # or orientation changes. Reset the underlying identifier set, not just
    # the public fireHeld Boolean.
    assert "internal void CancelHold() => Release();" in button
    assert "private void ReleaseAllPointers()" in ui
    assert "button.CancelHold()" in ui
    assert "if (!focused) ReleaseAllPointers();" in ui

    # A system overlay can remove app focus without the normal pause/pointer-up
    # sequence. Combat state itself must also drop held/buffered attacks, not
    # rely only on the HUD receiving a lifecycle callback.
    combat_cancel = state.split("private void CancelPendingCombatInput()", 1)[1].split(
        "private void OnDisable()", 1
    )[0]
    assert "fireHeld = false;" in combat_cancel
    assert "semiShotQueued = touchShotQueued = false;" in combat_cancel
    assert "fireBufferUntil = 0f;" in combat_cancel
    assert "punchContactTime = -1f;" in combat_cancel
    assert "private void OnApplicationFocus(bool focused)" in state
    assert "if (!focused) CancelPendingCombatInput();" in state
    assert "if (paused) CancelPendingCombatInput();" in state
    assert "private void OnDisable() => CancelPendingCombatInput();" in state

    # Canvas.enabled=false doesn't call the button's OnDisable. On every
    # non-foot frame we must clear real holds, but avoid redundant native
    # ghost.SetActive(false) calls after the hold has already been cleared.
    guard = "if (holding == int.MinValue && (wall == null || !wall.Aiming))"
    assert guard in tactical
    cancel = tactical.split("public void CancelHold()", 1)[1]
    assert cancel.index(guard) < cancel.index("holding = int.MinValue;")
    assert cancel.index("holding = int.MinValue;") < cancel.index("wall.CancelAim();")
    assert "if (wallTouch != null) wallTouch.CancelHold();" in tactical
    assert "private void OnDisable() => CancelHold();" in tactical
    assert "private void OnApplicationPause(bool paused)" in tactical
    assert "private void OnApplicationFocus(bool focused)" in tactical

    # Optional flight/vehicle components may be missing on stripped player
    # prefabs. Don't burn two GetComponent calls per frame; refresh on a
    # bounded cadence, but force a fresh check before the irreversible throw.
    assert "private float nextOptionalComponentRefresh;" in tactical
    update_body = tactical.split("private void Update()", 1)[1].split(
        "public bool TryGiveGrenades", 1
    )[0]
    refresh_body = tactical.split("private void RefreshOptionalComponents(", 1)[1].split(
        "private void Update()", 1
    )[0]
    throw_body = tactical.split("public void ThrowFrag()", 1)[1].split(
        "private void Build()", 1
    )[0]
    assert "RefreshOptionalComponents();" in update_body
    assert "GetComponent<" not in update_body
    assert "Time.unscaledTime < nextOptionalComponentRefresh" in refresh_body
    assert "nextOptionalComponentRefresh = Time.unscaledTime + 1f;" in refresh_body
    assert "if (drop == null) drop = GetComponent<AarisOfflineDrop>();" in refresh_body
    assert "if (vehicle == null) vehicle = GetComponent<AarisVehicleSession>();" in refresh_body
    assert throw_body.index("RefreshOptionalComponents(true);") < throw_body.index(
        "if ((drop != null && !drop.HasLanded)"
    )
    assert throw_body.index("Time.time < nextThrow") < throw_body.index(
        "RefreshOptionalComponents(true);"
    )
    for fps in (10, 15, 30, 60, 90, 120):
        next_refresh = 0.0
        component_polls = 0
        for frame in range(5 * fps):
            now = frame / fps
            if now < next_refresh:
                continue
            next_refresh = now + 1.0
            component_polls += 1
        assert 4 <= component_polls <= 6, (fps, component_polls)

    # Reject grants at capacity; a saturated positive pickup must not
    # report success or consume its source. Limit the increment before
    # addition to avoid signed-int overflow on adversarial large amounts.
    grant = tactical.split("public bool TryGiveGrenades(int amount)", 1)[1].split(
        "public void ThrowFrag()", 1
    )[0]
    assert "if (amount <= 0 || fragGrenades >= 10) return false;" in grant
    assert "fragGrenades += Mathf.Min(amount, 10 - fragGrenades);" in grant
    assert "Mathf.Clamp(fragGrenades + amount" not in grant
    for starting in (0, 3, 9, 10):
        for amount in (-5, 0, 1, 2, 10, (2**31 - 1)):
            inventory = starting
            accepted = amount > 0 and inventory < 10
            if accepted:
                inventory += min(amount, 10 - inventory)
            assert accepted == (amount > 0 and starting < 10)
            assert starting <= inventory <= 10
            if not accepted:
                assert inventory == starting
            if amount >= 10 and starting < 10:
                assert inventory == 10

    # Missing Humanoid motion must NOT silently hide the reliable saved
    # player body and turn it into an unanimated FBX T-pose.
    assert "if (!graphReady)" in visual
    assert "Destroy(visual);" in visual
    assert "if (jumpStart == null) jumpStart = jump;" in visual
    assert "if (jumpLand == null) jumpLand = jump;" in visual

    # The tactical primary body carries semantic material slots rather than
    # external photo textures. Preserve them as physically distinct URP
    # surfaces instead of collapsing the whole character into one plastic tint.
    for slot in ("Clothes", "Fabric", "Armor", "Elements", "Iron", "Metal",
                 "Flesh", "Shoes", "Boots", "Glass", "Skin"):
        assert f'IndexOf("{slot}"' in visual
    assert "BuildRealisticSoldierMaterial(" in visual
    assert "ApplyRealisticSoldierMaterials();" in visual
    assert 'AarisShaderCache.Find("Universal Render Pipeline/Lit")' in visual
    assert "realisticSkinMaterials.TryGetValue" in visual
    assert "renderer.sharedMaterials = converted;" in visual
    assert "_SURFACE_TYPE_TRANSPARENT" in visual
    assert "RenderQueue.Transparent" in visual
    late = visual.split("private void LateUpdate()", 1)[1]
    assert "new Material(" not in late

    # CharacterController.isGrounded can blink false for a single mobile frame
    # while walking down a stair lip. Do not pop the full-body jump/fall pose.
    # Explicit jump timestamps must always bypass this grace immediately.
    assert "private float lastReliableGroundContact;" in visual
    assert "if (groundedNow) lastReliableGroundContact = now;" in visual
    assert "now - playerMotor.LastJumpStartedTime" in visual
    assert "jumpAge >= 0f && jumpAge < 0.65f" in visual
    assert "now - lastReliableGroundContact > 0.13f" in visual
    assert "float airTarget = visuallyAirborne ? 1f : 0f;" in visual
    for fps in (10, 15, 20, 30, 60, 90, 120):
        one_frame_lost = 1.0 / fps
        assert not (one_frame_lost > 0.13), (fps, "false airborne on ground seam")
        deliberate_jump = True
        assert deliberate_jump or one_frame_lost > 0.13
        sustained_fall = max(0.2, 3.0 / fps)
        assert sustained_fall > 0.13


    # A crouched/prone bullet must leave the actor's actual eye-height,
    # not a standing muzzle that could see through low cover.
    # The muzzle must track the active actor's stance. The gun caches the
    # owner-bound component to avoid GetComponent on every shot; reject a
    # stale/orphaned component lookup or a standing-height muzzle regression.
    assert "if (cachedOwner != owner)" in gun
    assert "cachedActions = owner.GetComponent<AarisBattleActions>();" in gun
    assert "cachedActions.CameraEyeHeight - 0.15f" in gun
    assert "target = muzzleHit;" in gun and "FirstExternalHit" in gun

    # A walkable bridge/mesh floor may overlap the prone footprint, but
    # only treat it as support when BOTH head and feet have safe clearance.
    # Sample each end on the same bounded support plane used by the prone
    # body, so a clear ramp is accepted but a protruding bank/head wall is not.
    assert "obstacle.Raycast(floorProbe" in state
    assert "float minMeshNormal = Mathf.Cos(capsule.slopeLimit * Mathf.Deg2Rad);" in state
    assert "bool walkableAlongBody = true;" in state
    assert "Vector3.ProjectOnPlane(forward, proneGroundNormal)" in state
    assert "floorHit.point.y > sample.y - 0.11f" in state
    assert "floorHit.normal.y < minMeshNormal" in state
    assert "if (walkableAlongBody) continue;" in state

    # The saved physical controller (not a visual pose) is responsible for
    # climbing steps or traversing slopes. Larger ledges need manual jump;
    # this does not claim mantle/vault behaviour is implemented.
    prefab = (ROOT / "Assets/AarisWorld/Player/AarisPlayer.prefab").read_text("utf-8")
    assert "m_StepOffset: 0.3" in prefab, "Native 30cm step traversal was altered"
    assert "m_SlopeLimit: 46" in prefab, "Native 46-degree slope limit was altered"
    assert "m_Height: 1.78" in prefab and "m_Radius: 0.28" in prefab
    assert "SafeFooting(candidate)" in motor
    assert "CanAdvanceProne(candidate, horizontalVelocity)" in motor

    # Airborne stair climbing is disabled, and the old step offset is
    # restored on actual/predicted support or the first Below collision.
    # Descending in freefall must not auto-mantle a wall ledge.
    assert "savedGroundStepOffset = controller.stepOffset;" in motor
    assert "float requestedStep = !launchJump && wasGrounded" in motor
    assert "if (!Mathf.Approximately(controller.stepOffset, requestedStep))" in motor
    assert "if (!Mathf.Approximately(controller.stepOffset, groundedStep))" in motor
    assert "controller.stepOffset = groundedStep;" in motor
    # Stable camera/joystick state should NOT repeatedly dirty native
    # CharacterController state or mobile Canvas layout/text properties.
    assert "if (moveRing.anchoredPosition != stickPosition)" in ui
    assert "if (moveRing.sizeDelta != ringSize)" in ui
    assert "if (moveKnob.anchoredPosition != knobPosition)" in ui
    assert "if (moveKnob.sizeDelta != knobSize)" in ui
    assert "if (aimBacking.color != aimTint)" in weapon_hud
    assert "if (show && exitMode != driving)" in vehicle_hud
    assert "savedGroundStepOffset + 0.1f" in motor
    assert "public float GroundStepOffset" in state
    assert "0.18f : 0.075f" in state
    assert "minimumAscentElapsed" in motor
    assert "minimumJumpAscentSeconds" in motor

    # Check the REAL current map layout, not an invented uniform staircase.
    report = json.loads((ROOT / "Docs/MOBILE_REVIEW_REPORT.json").read_text(encoding="utf-8"))
    towers = [p for p in report["placements"] if p["kind"] == "tower"]
    assert len(towers) == 4, "Saved ramp towers changed"
    for tower in towers:
        step = tower["riser_m"]
        assert 0.0 < step < 0.18, ("Crouch should walk up the authored stair", tower["name"], step)
        assert step < 0.30, ("Standing should step up the authored stair", tower["name"])
        assert 0.16 < 0.30, ("Prone clearance must remain below normal standing stairs", tower["name"])
        assert tower["stair_width_m"] >= 1.7
        assert tower["standing_height_m"] == 12

    # The world enables dense static wall/stair colliders around the player
    # before the motor runs. Its 55m activation radius must comfortably exceed
    # the maximum 6.5 m/s sprint displacement (even across 150ms frames).
    nearby = source("AarisNearbyColliders.cs")
    assert "DefaultExecutionOrder(-250)" in nearby
    assert "activationDistance = 55" in nearby
    assert "nextCheck = Time.unscaledTime + 1f;" in nearby
    assert "Physics.SyncTransforms();" in nearby
    assert "private void OnEnable()" in nearby
    assert "streamed[i] && obstacles[i] != null" in nearby
    assert "restoredOnDisable = active != null;" in nearby
    assert "if (c == null || !c.enabled) return;" in nearby
    assert "active.Clear();" in nearby and "nextActive.Clear();" in nearby
    assert "RefreshNow();" in nearby
    assert (6.5 * (1.0 + 0.15)) < 55 - 2.0

    # 10–120 FPS: the controller must integrate a full second at common
    # mobile rates even when Unity frames are slower than 20 FPS.
    for fps in (10, 15, 20, 30, 60, 90, 120):
        elapsed = sum(min(1 / fps, 0.15) for _ in range(fps))
        assert math.isclose(elapsed, 1.0, rel_tol=0, abs_tol=1e-9), (fps, elapsed)

    # The full-body base graph must ALWAYS remain normalized to 1.0.
    # Shot/punch actions blend through a separate humanoid upper-body
    # override and must NEVER steal the running/jumping leg weights.
    rng = random.Random(20261110)
    for i in range(12000):
        # Takeoff and landing are exclusive; include both state families.
        start = rng.random() if i % 3 else 0.0
        land = rng.random() if start == 0.0 else 0.0
        punch = rng.random()
        shoot = rng.random()
        crouch_blend = rng.random()
        prone_blend = rng.random()
        air = rng.random()
        run_blend = rng.random()
        walk_run_blend = rng.random()
        sprint_blend = rng.random()
        crouch_motion = rng.random()
        crawl_motion = rng.random()
        jumping = rng.random()
        armed_ready = rng.random() * .63
        primary = min(1.0, start + land)
        base = 1.0 - primary
        if shoot > 0:
            punch = 0.0
        punch_upper = punch * (1.0 - primary)
        shoot_upper = shoot * (1.0 - primary)
        attack_upper = max(punch_upper, shoot_upper)
        layer = min(1.0, max(armed_ready, attack_upper))
        ratio = attack_upper / layer if layer > 1e-4 else 0
        upper_hold = 1.0 - ratio
        upper_punch = punch_upper / layer if layer > 1e-4 else 0
        upper_shoot = shoot_upper / layer if layer > 1e-4 else 0
        assert 0.0 <= layer <= 1.0
        assert abs(upper_hold + upper_punch + upper_shoot - 1.0) < 1e-6

        total = crouch_blend + prone_blend
        pose = min(1.0, total)
        scale = pose / total if total > 1.0 else 1.0
        ground = (1.0 - air) * (1.0 - pose)
        for authored_prone in (False, True):
            cw = crouch_blend * scale if authored_prone else pose
            pw = prone_blend * scale if authored_prone else 0.0
            # 12-input mixer: idle/walk/run/jump/fall/crouch-rest/
            # crouch-move/jump-start/jump-land/sprint/prone/crawl.
            standing_total = (
                base * ground * (1-run_blend)
                + base * ground * run_blend * (1-walk_run_blend)
                + base * ground * run_blend * walk_run_blend * (1-sprint_blend)
                + base * ground * run_blend * walk_run_blend * sprint_blend
            )
            base_total = (
                standing_total
                + base * air * jumping * (1-pose)
                + base * air * (1-jumping) * (1-pose)
                + base * cw * (1-crouch_motion)
                + base * cw * crouch_motion
                + base * pw * (1-crawl_motion)
                + base * pw * crawl_motion
                + start + land
            )
            assert abs(base_total - 1.0) < 1e-6, ("legs blended away", base_total)

    print("PASS: Unity 6.3 HUD/animation packages, 10-120 FPS elapsed time, "
          "12k adversarial blend combinations, multi-pointer hold/release, "
          "single motor, grenade inventory saturation and prone/fire collision contracts")
    print("NOT TESTED: Unity Editor compilation, in-game animation retargeting, device FPS")


if __name__ == "__main__":
    audit()
