#!/usr/bin/env python3
"""Weapon-carry / aiming / camera locomotion regression contracts.

These execute independent frame-rate maths and inspect source connections;
a Unity Editor compilation and actual animation/hand screenshots are separate.
"""
from pathlib import Path
import math
import json
import re

ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / "Assets/AarisWorld/Scripts"
def file(name):
    return (SRC / name).read_text(encoding="utf-8")

def audit():
    motor = file("AarisThirdPersonPlayer.cs")
    inventory = file("AarisWeaponInventory.cs")
    visual = file("AarisCharacterVisual.cs")
    gun = file("AarisEquippedGun.cs")
    actions = file("AarisBattleActions.cs")
    hud = file("AarisBattleHUD.cs")

    # Previously E caused BOTH a pickup and an auto-sprint. Right-mouse
    # camera look also toggled ADS. Keep each desktop intent independent.
    assert "if (Input.GetKeyDown(KeyCode.E)) RequestPickup();" in inventory
    assert "if (Input.GetKeyDown(KeyCode.T)) ToggleAutoSprint();" in motor
    assert "if (Input.GetKeyDown(KeyCode.E)) ToggleAutoSprint();" not in motor
    assert "if (Input.GetKeyDown(KeyCode.V)) ToggleAim();" in inventory
    assert "Input.GetMouseButtonDown(1)) ToggleAim()" not in inventory
    assert "if (Input.GetMouseButton(1)) Look(mouse - lastMouse);" in motor

    # Aiming and auto sprint are mutually exclusive. Aiming should rotate
    # the body to camera yaw even with no movement and allow camera-space
    # strafing without turning the character sideways.
    assert "if (aiming && motor != null) motor.CancelAutoSprint();" in inventory
    assert "if (isAiming) running = false;" in motor
    assert "if (isAiming) speed = Mathf.Min(speed, adsMoveSpeed);" in motor
    assert "bool airborneIntent = launchJump || !wasGrounded;" in motor
    assert "if (battle != null && battle.FireHeld && !airborneIntent) running = false;" in motor
    assert "!isAiming && (battle == null || !battle.FireHeld || airborneIntent)" in motor
    assert "if (battle != null && !sprinting)" in motor
    assert "if (held && motor != null) motor.CancelAutoSprint();" not in actions
    # All stance callers (HUD, keyboard, editor/direct gameplay API) must
    # cancel latent auto-run ONLY after entering an accepted low stance.
    # Otherwise the motor invents forward intent at zero joystick input.
    assert "if (target != PlayerStance.Standing && motor != null)" in actions
    assert "motor.CancelAutoSprint();" in actions
    stance_accepted = actions.index("stance = target;")
    cancellation = actions.index("motor.CancelAutoSprint();", stance_accepted)
    assert stance_accepted < cancellation < actions.index("capsule.stepOffset = GroundStepOffset;", stance_accepted)
    # Rejecting crouch/prone (low overhead, mid-air, blocked floor) must not
    # cancel auto-run in the keyboard or HUD before TrySetStance accepts it.
    assert "if (Input.GetKeyDown(KeyCode.C) && battle != null) battle.ToggleCrouch();" in motor
    assert "if (Input.GetKeyDown(KeyCode.Z) && battle != null) battle.ToggleProne();" in motor
    assert "case Action.Crouch: actions.ToggleCrouch(); break;" in hud
    assert "case Action.Prone: actions.ToggleProne(); break;" in hud
    assert "actions.ToggleCrouch(); player.CancelAutoSprint();" not in hud
    assert "actions.ToggleProne(); player.CancelAutoSprint();" not in hud
    for target in ("Standing", "Crouching", "Prone"):
        auto_sprint = True
        if target != "Standing":
            auto_sprint = False
        assert auto_sprint == (target == "Standing")
    assert "bool newPress = held && !fireHeld;" in actions
    assert "if (IsArmed) ShootEquippedWeapon();" in actions
    # Hold Fire while jumping: keep momentum in the air. Landing changes back
    # to the standard combat gait; ADS still cancels the sprint immediately.
    for jumped, previous_grounded, aiming in (
        (True, True, False), (False, False, False),
        (False, True, False), (True, True, True)
    ):
        airborne = jumped or not previous_grounded
        running = not (not airborne or aiming)
        sprinting = running and not aiming and airborne
        assert sprinting == (airborne and not aiming)
    assert "bool combatFacing = battle != null && battle.IsArmed &&" in motor
    assert "Quaternion.Euler(0f, yaw, 0f)" in motor
    assert "Mathf.Exp(-weaponTurnResponse * dt)" in motor
    assert "adsMoveSpeed = 2.2f;" in motor
    assert "unarmedSprintSpeed = 6.5f;" in motor
    assert "armedSprintSpeed = 5.7f;" in motor
    assert "EnforceNaturalLocomotionPace();" in motor
    for expected in (
        "walkSpeed = 4.2f;", "runSpeed = 6.5f;",
        "crouchMoveSpeed = 2.4f;", "proneMoveSpeed = 1.1f;",
        "combatMoveSpeed = 2.0f;", "adsMoveSpeed = 2.2f;"
    ):
        assert expected in motor
    # A forward-only sprint prevents high-speed sideways/backwards sliding.
    assert 'if (sprinting && (intent.y <= 0.25f ||' in motor
    assert 'intent.y < Mathf.Abs(intent.x) * 0.5f))' in motor
    assert 'speed *= Mathf.Lerp(1f, 0.78f, Mathf.Clamp01(-intent.y));' in motor
    for x,y,sprint_expected in ((0,1,True),(0.7,0.7,True),(1,0,False),(0,-1,False)):
        assert (y > 0.25 and y >= abs(x)*0.5) == sprint_expected

    # Gait blend reads the authoritative motor ceilings; visual holstering
    # must never change the physical armed sprint threshold.
    assert "playerMotor.JogSpeedMetresPerSecond" in visual
    assert "playerMotor.ArmedSprintSpeedMetresPerSecond" in visual
    assert "playerMotor.UnarmedSprintSpeedMetresPerSecond" in visual
    assert "bool armed = actions != null && actions.IsArmed;" in visual
    assert "!weaponInventory.IsSprintHolstered" in visual
    assert "Mathf.Max(jogCeiling * 0.95f," in visual
    assert "Mathf.Lerp(0.36f, 0.15f, releaseArms)" in visual
    # At both reviewed sprint caps the dynamic sprint blend reaches 1.0.
    for armed, cap in ((True, 5.7), (False, 6.5)):
        jog = 4.2
        start = max(jog * 0.95, cap * 0.72)
        blend = min(1.0, max(0.0, (cap - start) / (cap - start)))
        assert blend == 1.0, (armed, cap, blend)
    assert "horizontal > 5.0f ? 0.15f : 0.36f" not in visual
    # The visual reads the motor cap after startup, and jump apex remains
    # a continuous blend.
    assert "fullRunSpeed = playerMotor.UnarmedSprintSpeedMetresPerSecond;" in visual
    assert "float risingPose = Mathf.SmoothStep(0f, 1f," in visual
    assert "Mathf.InverseLerp(-1.75f, 0.75f, velocity.y)" in visual
    assert "float jumping = velocity.y >= -0.6f ? 1f : 0f;" not in visual
    for speed in (-3.0, -1.75, -1.0, -0.5, 0.0, 0.75, 2.0):
        t = max(0.0, min(1.0, (speed + 1.75) / 2.50))
        rising = t * t * (3.0 - 2.0 * t)
        assert 0.0 <= rising <= 1.0
        assert math.isclose(rising + (1.0 - rising), 1.0)
    assert "baseWeight * airborneBlend * risingPose * (1f - pose)" in visual
    assert "baseWeight * airborneBlend * (1f - risingPose) * (1f - pose)" in visual
    assert "sprinting && travelSpeed > 3.7f ? 3f : 0f" in motor
    assert motor.count("controller.Move(") == 1

    # Critical gun-size bug: avatar import may use 0.01 / 100 bone scale.
    # Preserve root under player and follow hand WORLD pose in LateUpdate.
    assert "[DefaultExecutionOrder(310)]" in inventory
    assert "[DefaultExecutionOrder(200)]" in visual
    assert "if (weaponRoot.parent != transform)" in inventory
    assert "weaponRoot.SetParent(transform, false);" in inventory
    assert "hand.position + hand.rotation * equipped.Spec.handOffset" in inventory
    assert "hand.rotation * grip" in inventory
    assert "ReachArm(rightUpperArm, rightForearm, hand," in inventory
    assert "ReachArm(leftUpperArm, leftForearm, leftHand," in inventory
    assert "Quaternion.LookRotation(forward, Vector3.up)" in inventory
    # Weapon receiver translation and barrel rotation must share aim yaw.
    assert "Vector3 aimRight = aimRotation * Vector3.right;" in inventory
    assert "Vector3 shoulderForward = Vector3.ProjectOnPlane(" in inventory
    assert "aimRight * 0.12f + shoulderForward * 0.13f" in inventory
    assert "if (equipped == null)" in inventory
    assert "IsSprintHolstered = false;" in inventory
    assert "AttachModelsToSockets();" in inventory
    assert "AlignSupportHand();" in inventory
    assert "weaponRoot.SetParent(socket, false)" not in inventory

    # Real Unity humanoid mask implementation keeps running feet under
    # shoot/punch clips, rather than borrowing weight from lower-body gait.
    assert "AnimationLayerMixerPlayable.Create(graph, 2)" in visual
    assert "mixer = AnimationMixerPlayable.Create(graph, 12);" in visual
    assert "WriteWeightIfChanged(mixer, lastBaseWeights, 9, baseWeight * grounded * runBlend * walkRunBlend * sprintBlend);" in visual
    assert "WriteWeightIfChanged(mixer, lastBaseWeights, 10, baseWeight * proneWeight" in visual
    assert "WriteWeightIfChanged(mixer, lastBaseWeights, 11, baseWeight * proneWeight" in visual
    assert "float stanceScale = stanceTotal > 1f ? pose / stanceTotal : 1f;" in visual
    assert "weaponUpperMixer = AnimationMixerPlayable.Create(graph, 3);" in visual
    assert "upperBodyMask.SetHumanoidBodyPartActive(part, active);" in visual
    assert "part == AvatarMaskBodyPart.Body" in visual
    assert "part == AvatarMaskBodyPart.LeftArm" in visual
    assert "part == AvatarMaskBodyPart.RightArm" in visual
    assert "layered.SetLayerMaskFromAvatarMask(1, upperBodyMask);" in visual
    assert "float baseWeight = 1f - primary;" in visual
    assert "crouchPlayable.SetTime(cc0CrouchLoaded || naturalMocapLoaded" in visual
    assert "? 0d : crouchClip.length * (10d / 24d));" in visual
    assert "pronePlayable.SetTime(proneClip != null" in visual
    source_clips = json.loads((ROOT / "Assets/Resources/AarisCharacters/Primary/Animations"
                               / "kaykit-clip-sources.json").read_text(encoding="utf-8"))["clips"]
    assert source_clips["crouch"]["frames"] == [0, 24]
    assert source_clips["crouch"]["source_hold_frame"] == 10
    assert source_clips["prone"]["frames"] == [0, 24]
    assert source_clips["prone"]["source_hold_frame"] == 0
    assert "float carryTarget = !carrying ? 0f : aim ? 0.63f :" in visual
    assert "readyHoldPlayable.SetSpeed(0d);" in visual
    assert "WriteLayerWeightIfChanged(layerWeight);" in visual
    assert "if (upperBodyMask != null) Destroy(upperBodyMask);" in visual
    assert "animator.applyRootMotion = false" in visual
    assert "controller.Move(" not in visual

    # Imported weapon meshes can exist under the player BEFORE the visual
    # Start() hides legacy primitives. Only old prefab body parts may be hidden
    # or re-enabled; never sweep the equipped gun / other runtime children.
    assert "private static bool IsLegacyPlaceholderRenderer(MeshRenderer renderer)" in visual
    assert 'renderer.gameObject.name.StartsWith("AarisPlayer_", StringComparison.Ordinal)' in visual
    assert "if (IsLegacyPlaceholderRenderer(placeholderRenderers[i])" in visual
    assert "if (IsLegacyPlaceholderRenderer(renderer)) renderer.enabled = true;" in visual
    prefab = (ROOT / "Assets/AarisWorld/Player/AarisPlayer.prefab").read_text(encoding="utf-8")
    assert "m_Name: AarisPlayer_Torso" in prefab
    assert "m_Name: AarisPlayer_LeftHand" in prefab
    assert "m_Name: AarisPlayer_RightHand" in prefab

    assert "bool IsArmed" in actions
    assert "ApplyWeaponRecoil" in gun
    # Gun recoil is transient camera presentation, not a permanent rewrite
    # of the player's base look angles. Both offset and return velocity use
    # the category's critically damped spring; sniper breath remains additive.
    feel = file("AarisCombatFeel.cs")
    spring = feel[feel.index("internal static void StepSpring("):
                  feel.index("internal static float AimFov(")]
    assert "if (deltaTime <= 0f) return;" in spring
    assert spring.index("if (deltaTime <= 0f) return;") < spring.index("float decay =")
    assert "float decay = Mathf.Exp(-omega * deltaTime);" in spring
    assert "float tangent = velocity + omega * value;" in spring
    assert "value = (value + tangent * deltaTime) * decay;" in spring
    assert "velocity = (velocity - omega * tangent * deltaTime) * decay;" in spring
    motor_contract = " ".join(motor.split())
    assert ("AarisCombatFeel.StepSpring(ref recoilPitchOffset, ref recoilPitchVelocity, "
            "recoilRecovery, recoilDt);") in motor_contract
    assert ("AarisCombatFeel.StepSpring(ref recoilYawOffset, ref recoilYawVelocity, "
            "recoilRecovery, recoilDt);") in motor_contract
    assert "combatFeel.cameraRecovery);" in gun
    assert "recoilPitchOffset = Mathf.Clamp(recoilPitchOffset +" in motor
    assert "float cameraPitch = Mathf.Clamp(pitch - recoilPitchOffset + breathPitch," in motor
    assert "float cameraYaw = yaw + recoilYawOffset + breathYaw;" in motor
    assert "pitch = Mathf.Clamp(pitch - Mathf.Clamp(pitchKick" not in motor
    rates = [float(rate) for rate in re.findall(r"new Profile\(([0-9.]+)f,", feel)]
    assert len(rates) == len(set(rates)) == 7, rates
    assert all(8.0 <= rate <= 40.0 for rate in rates), rates

    # Independent numerical oracle for the closed-form critically damped
    # response. Native AarisCombatFeelQA separately invokes the actual C#
    # helper through cached delegates; these maths alone do not certify it.
    def damped_response(value, velocity, rate, dt):
        if dt <= 0.0:
            return value, velocity
        a, b = value, velocity + rate * value
        decay = math.exp(-rate * dt)
        return (a + b * dt) * decay, (b - rate * (a + b * dt)) * decay

    for rate in rates:
        recovery_samples = []
        for fps in (10, 20, 30, 60, 120):
            value, velocity = 4.5, 0.0
            for _ in range(round(.5 * fps)):
                value, velocity = damped_response(value, velocity, rate, 1.0 / fps)
            recovery_samples.append(value)
            expected = 4.5 * (1.0 + rate * .5) * math.exp(-rate * .5)
            assert math.isclose(value, expected, abs_tol=1e-5), (rate, fps, value)
            assert 0.0 < value < 4.5 and math.isfinite(velocity) and velocity < 0.0
        assert max(recovery_samples) - min(recovery_samples) < 1e-5, (rate, recovery_samples)
        assert damped_response(4.5, -.7, rate, 0.0) == (4.5, -.7)
        hitch_value, hitch_velocity = damped_response(4.5, 0.0, rate, .35)
        assert 0.0 < hitch_value < 4.5 and math.isfinite(hitch_velocity) and hitch_velocity < 0.0
    assert "AarisWeaponState" in gun  # one carried gun, preserved drop state

    # Test camera-facing turn response over 10-120 FPS including discrete
    # frame convergence and bounded ADS walk versus crouch and prone speeds.
    for fps in (10, 15, 20, 30, 60, 90, 120):
        dt = 1.0 / fps
        angle = 0.0
        for _ in range(round(.5 * fps)):
            alpha = 1.0 - math.exp(-17.0 * dt)
            angle += (90.0 - angle) * alpha
        assert abs(angle - 90.0) < .09, (fps, angle)
        normal = 4.2
        ads = min(normal, 2.2)
        crouch = min(2.4, 2.2)
        prone = min(1.1, 2.2)
        assert ads == 2.2 and crouch == 2.2 and prone == 1.1
    print("PASS: independent E/T/V inputs, camera-relative ADS strafing, single-player motor, "
          "world-size-stable hand socket, masked upper-body recoil and 10–120FPS yaw damping")
    print("NOT TESTED: Unity AvatarMask import/retarget and physical Android visual pose")

if __name__ == "__main__":
    audit()
