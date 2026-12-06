"""Source and integration contract for the five-control Android battle HUD.

This is NOT a Unity editor playmode test. It verifies that the saved Unity
controller is preserved, that exactly five safe-area action controls exist,
that sprint/stance/fire aren't implemented as a competing movement motor,
and that all new C# script GUIDs are checked in.
"""
from __future__ import annotations

import hashlib
import math
import re
import struct
import json
from pathlib import Path
from tree_sitter import Language, Parser
import tree_sitter_c_sharp
import yaml

ROOT = Path(__file__).resolve().parents[2]
SCRIPTS = ROOT / "Assets/AarisWorld/Scripts"


def text(name: str) -> str:
    return (SCRIPTS / name).read_text(encoding="utf-8")


def anchored_rect(source: str, prefix: str, sized: bool = False):
    """Read authored anchors/offsets; do not assume every control is right-anchored."""
    number = r"(-?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+))f"
    pair = r"new Vector2\(" + number + r",\s*" + number + r"\)"
    expression = prefix + r"\s*" + pair + r",\s*" + pair
    if sized:
        expression += r",\s*" + number
    match = re.search(expression, source)
    assert match, "Missing authored HUD rectangle: " + prefix
    values = tuple(map(float, match.groups()))
    return values[:2], values[2:4], (values[4], values[4]) if sized else (78.0, 78.0)


def bounds(rect, width: float, height: float):
    anchor, offset, size = rect
    x, y = anchor[0] * width + offset[0], anchor[1] * height + offset[1]
    return x - size[0] / 2, y - size[1] / 2, x + size[0] / 2, y + size[1] / 2


def overlaps(a, b):
    return max(a[0], b[0]) < min(a[2], b[2]) and max(a[1], b[1]) < min(a[3], b[3])


def check() -> None:
    filenames = (
        "AarisThirdPersonPlayer.cs",
        "AarisBattleActions.cs",
        "AarisBattleHUD.cs",
        "AarisHudButton.cs",
        "AarisEquippedGun.cs",
        "AarisHudGlyphs.cs",
        "AarisCharacterVisual.cs",
    )
    parser = Parser(Language(tree_sitter_c_sharp.language()))
    guids = set()
    for name in filenames:
        content = (SCRIPTS / name).read_bytes()
        assert not parser.parse(content).root_node.has_error, f"Invalid C# syntax: {name}"
        meta = SCRIPTS / (name + ".meta")
        assert meta.exists(), f"Missing Unity asset GUID for {name}"
        header = yaml.safe_load(meta.read_text(encoding="utf-8"))
        guid = header["guid"]
        assert re.fullmatch(r"[0-9a-f]{32}", guid), f"Invalid GUID on {name}"
        assert guid not in guids, f"Duplicate GUID on {name}"
        guids.add(guid)

    motor = text("AarisThirdPersonPlayer.cs")
    state = text("AarisBattleActions.cs")
    hud = text("AarisBattleHUD.cs")
    glyph = text("AarisHudGlyphs.cs")
    button = text("AarisHudButton.cs")
    gun = text("AarisEquippedGun.cs")
    visual = text("AarisCharacterVisual.cs")

    controls = re.findall(r"^\s+Add\(Action\.(\w+),", hud, flags=re.MULTILINE)
    assert controls == ["Sprint", "Fire", "Jump", "Crouch", "Prone"], controls
    assert len(set(controls)) == 5
    assert "Screen.safeArea" in hud and "CanvasScaler.ScaleMode.ScaleWithScreenSize" in hud
    assert "OnPointerDown" in button and "OnPointerUp" in button
    # Android may pause while a Fire/Jump pointer is held without delivering
    # another pointer-up event. No stale finger may lock the next press.
    for fragment in (
        "private void OnApplicationPause(bool paused)",
        "if (paused) Release();",
        "private void OnApplicationFocus(bool focused)",
        "if (!focused) Release();",
        "private void OnDisable() => Release();",
        "heldPointers.Clear();",
        "if (owner != null) owner.Up(kind);",
    ):
        assert fragment in button, "Missing held-touch interruption cleanup: " + fragment
    assert "SetFireHeld(false)" in hud and "CapturesScreenPosition" in hud
    # Lost touch snapshots must be reconciled without cancelling surviving
    # fingers, and desktop right-click look must never press HUD actions.
    for fragment in (
        "eventData.button != PointerEventData.InputButton.Left",
        "currentInputModule is StandaloneInputModule",
        "if (heldPointers.Count == 0) return;",
        "if (!IsPointerPhysicallyHeld(pointerId))",
        "ReleasePointer(stalePointers[i]);",
        "touch.fingerId == pointerId",
        "touch.phase != TouchPhase.Ended",
        "touch.phase != TouchPhase.Canceled",
        "Input.GetMouseButton(0)",
        "if (!heldPointers.Remove(pointerId)) return;",
        "if (pointerId == aimPointerId)",
        "if (heldPointers.Count == 0 && owner != null) owner.Up(kind);",
    ):
        assert fragment in button, "Missing orphaned-pointer recovery: " + fragment

    # The HUD forwards Fire-button drag to the player's ONLY look motor.
    # Without this exact player method Unity fails compilation (CS1061),
    # even when tree-sitter accepts every individual C# source file.
    assert "player.ForwardLookDelta(pixels);" in hud
    assert "owner.ForwardLookDelta(eventData.delta);" in button
    # Claw controls: holding Jump and Fire simultaneously must NEVER add
    # two camera drags. The Fire thumb is allowed to aim; the Jump thumb
    # only requests a buffered jump. An independent look finger still wins.
    jump_drag = button.split("public void OnDrag(PointerEventData eventData)", 1)[1].split(
        "public void OnPointerUp(", 1)[0]
    assert "if (kind == AarisBattleHUD.Action.Fire)" in jump_drag
    assert "kind == AarisBattleHUD.Action.Jump" not in jump_drag
    assert jump_drag.count("owner.ForwardLookDelta(eventData.delta);") == 1
    assert "public void ForwardLookDelta(Vector2 pixels)" in motor
    forwarded = motor.split("public void ForwardLookDelta(Vector2 pixels)", 1)[1]
    forwarded = forwarded.split("private void ReadInput()", 1)[0]
    assert "if (!isActiveAndEnabled" in forwarded
    assert "if (lookFinger >= 0) return;" in forwarded
    assert forwarded.index("if (lookFinger >= 0) return;") < forwarded.index("Look(pixels);")
    assert "Look(pixels);" in forwarded
    assert "standaloneInputModule" not in hud  # Do not rely on arbitrary user-provided code.
    # Disabling the HUD releases held fire/jump and clears the singleton.
    # Re-enabling the same Canvas must restore pointer capture and refresh
    # safe-area anchors without constructing a second set of controls.
    on_enable = hud[hud.index("private void OnEnable()"):
                    hud.index("private void OnDisable()")]
    on_disable = hud[hud.index("private void OnDisable()"):]
    assert "if (canvas == null || (instance != null && instance != this)) return;" in on_enable
    assert "instance = this;" in on_enable
    assert "UpdateSafeArea(true);" in on_enable
    assert "ReleaseAllPointers();" in on_disable
    assert "if (instance == this) instance = null;" in on_disable
    assert hud.count("Add(Action.") == 5
    # Tactical Canvas sorts above the core Fire Canvas. Its Medkit Image
    # must not raycast across Fire or Gloo, even in compressed aspect ratios.
    tactical = text("AarisOfflineTacticalHUD.cs")
    fire = anchored_rect(hud, r'Add\(Action\.Fire,', sized=True)
    sprint = anchored_rect(hud, r'Add\(Action\.Sprint,', sized=True)
    medkit = anchored_rect(tactical, r'medicalText = CreateAction\("Medkit",')
    gloo = anchored_rect(tactical, r'wallLabel = CreateAction\("Gloo Wall",')
    helmet = anchored_rect(tactical, r'helmetText = CreateAction\("Helmet durability",')
    awareness = text("AarisTacticalAwareness.cs")
    feedback = text("AarisCombatFeedbackHUD.cs")
    number = r'(-?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+))f'
    pair = r'new Vector2\(' + number + r',\s*' + number + r'\)'
    hp = re.search(r'"HP background",\s*' + pair + r',\s*' + pair + r',\s*' + pair, feedback)
    assert hp
    hp_values = tuple(map(float, hp.groups()))
    hp_rect = hp_values[:2], hp_values[4:6], hp_values[2:4]
    radar = re.search(r'radarRoot = Rect\(safeRoot, "Sound radar 120 metres",\s*' + pair +
                      r',\s*' + pair + r',\s*' + pair, awareness)
    assert radar
    radar_values = tuple(map(float, radar.groups()))
    radar_rect = radar_values[:2], radar_values[4:6], radar_values[2:4]
    # Compass markers have labels beneath the strip. At any bearing their
    # occupied envelope is 76.5 units below the safe top, not just the tick row.
    assert 'new Vector2(0f, -14f)' in awareness
    assert 'new Vector2(0f, -12f)' in awareness and 'new Vector2(46f, 15f)' in awareness
    assert 'Mathf.Clamp(bearing, -89f, 89f) * 1.9f, -43f' in awareness
    assert 'new Vector2(0f, -60f)' in awareness and 'new Vector2(88f, 14f)' in awareness
    for width, height, side_insets, top_insets in (
        (960, 540, 0, 0), (1280, 960, 0, 0), (1920, 1080, 96, 0),
        (2400, 1080, 160, 24), (2560, 1440, 80, 32),
    ):
        scale = math.sqrt(width / 960.0 * height / 540.0)
        safe_width, safe_height = (width - side_insets) / scale, (height - top_insets) / scale
        touch = bounds(medkit, safe_width, safe_height)
        for label, rect in (("Fire", fire), ("Gloo", gloo), ("Sprint", sprint), ("Helmet", helmet)):
            assert not overlaps(touch, bounds(rect, safe_width, safe_height)), (width, height, "Medkit", label)
        compass = safe_width * .5 - 190, safe_height - 76.5, safe_width * .5 + 190, safe_height - 3
        radar_bounds = bounds(radar_rect, safe_width, safe_height)
        radar_with_label = radar_bounds[0], min(radar_bounds[1], safe_height - 140), radar_bounds[2], radar_bounds[3]
        health_bounds = bounds(hp_rect, safe_width, safe_height)
        for label, area in (("HP", health_bounds), ("Medkit", touch),
                            ("Helmet", bounds(helmet, safe_width, safe_height))):
            assert not overlaps(area, compass), (width, height, label, "Compass")
            assert not overlaps(area, radar_with_label), (width, height, label, "Sound radar")
        assert not overlaps(touch, health_bounds), (width, height, "Medkit", "HP")
        assert 0 <= touch[0] < touch[2] <= safe_width and 0 <= touch[1] < touch[3] <= safe_height
    assert "canvas.sortingOrder = 200;" in tactical
    assert "canvas.sortingOrder = 180;" in hud


    # The optional ADS/PICK/DROP/RELOAD canvas has its own touch-capture
    # singleton. A disable/re-enable cycle must restore it too, otherwise
    # touches on those controls leak into camera movement.
    weapon_hud = text("AarisWeaponHUD.cs")
    weapon_enable = weapon_hud[weapon_hud.index("private void OnEnable()"):
                               weapon_hud.index("private void OnDisable()")]
    weapon_disable = weapon_hud[weapon_hud.index("private void OnDisable()"):]
    assert "if (canvas == null || (instance != null && instance != this)) return;" in weapon_enable
    assert "instance = this;" in weapon_enable
    assert "UpdateArea(true);" in weapon_enable
    assert "if (instance == this) instance = null;" in weapon_disable
    assert "RectTransformUtility.RectangleContainsScreenPoint" in weapon_hud


    # A single CharacterController is moved by the original, terrain-checked
    # saved player script. Movement or gravity can never be applied twice.
    assert motor.count("controller.Move(") == 1
    assert "controller.Move(" not in state and "controller.Move(" not in hud
    assert "SafeFooting(candidate)" in motor and "Mathf.Abs(candidate.x) > 975f" in motor
    assert "followCamera" in motor and "AarisBattleHUD.CapturesScreenPosition" in motor
    assert "RequestJump()" in motor and "CancelAutoSprint()" in motor
    assert "horizontalVelocity = Vector3.MoveTowards" in motor
    assert "if (running && intent.sqrMagnitude < 0.04f) intent = Vector2.up;" in motor

    # Assert each actual field, not an unrelated occurrence of its literal.
    # Authoritative offline BR pacing matches the reviewed movement profile.
    expected_speeds = {
        "unarmedSprintSpeed": "6.5",
        "armedSprintSpeed": "5.7",
        "walkSpeed": "4.2",
        "crouchMoveSpeed": "2.4",
        "proneMoveSpeed": "1.1",
        "combatMoveSpeed": "2.0",
    }
    for field, value in expected_speeds.items():
        assert re.search(rf"\b{field}\s*=\s*{value}f\b", motor), (
            f"movement setting changed: {field} != {value} m/s"
        )
    assert "horizontalBraking" in motor and "normalCameraFov" in motor
    assert "Debug.isDebugBuild" in motor, "Release APK must hide saved debugging buttons"

    # Collider width stays compatible with the saved radius of 0.28m.
    assert "Standing, Crouching, Prone" in state
    assert "crouchHeight = 1.14f" in state and "proneHeight = 0.62f" in state
    assert "capsule.radius * 2f" in state and "HasRoomAbove" in state
    assert "Physics.OverlapCapsuleNonAlloc" in state
    assert "TrySetStance(PlayerStance.Standing)" in state
    assert "OverlapSphereNonAlloc" in state and "equippedGun.TryFire" in state
    # EventSystem runs after the combat Update execution order. On a low-FPS
    # device a Down/Up pair can arrive before its next Update; shoot once at
    # the actual press edge while retaining the held auto-fire path.
    press = state[state.index("public void SetFireHeld(bool held)"):
                  state.index("public bool ToggleCrouch()")]
    combat_update = state[state.index("private void Update()"):
                          state.index("private void Punch()")]
    assert "bool newPress = held && !fireHeld;" in press
    # A released semi-auto trigger must stay queued briefly when the prior
    # shot's cooldown outlasts a very short tap. Automatic and unarmed
    # releases still stop immediately.
    assert "if (!held && (!IsArmed || equippedGun.Automatic))" in press
    assert "fireBufferUntil = Time.time + SemiTapBufferSeconds;" in press
    assert "private const float SemiTapBufferSeconds = 0.16f;" in state
    assert "if (!newPress) return;" in press
    assert "Time.time < nextAttack) return;" in press
    assert "if (IsArmed) ShootEquippedWeapon();" in press
    assert "else QueuePunch();" in press
    assert "ShootEquippedWeapon();" in press
    assert "QueuePunch();" in combat_update
    assert combat_update.count("lastPunchTime = Time.time;") == 1
    assert "bool bufferedSemi = IsArmed && !equippedGun.Automatic &&" in combat_update
    assert "semiShotQueued && Time.time <= fireBufferUntil;" in combat_update
    assert "if ((!fireHeld && !bufferedSemi) || Time.time < nextAttack) return;" in combat_update
    assert "if (!equippedGun.Automatic && !bufferedSemi) return;" in combat_update
    # Consume the trigger edge only when TryFire actually succeeds.
    assert combat_update.index("if (equippedGun.TryFire(motor.AimCamera, gameObject))") < combat_update.index("semiShotQueued = false;")
    assert "fireBufferUntil = 0f;" in combat_update
    assert "ShootEquippedWeapon();" in combat_update
    assert combat_update.count("equippedGun.TryFire(motor.AimCamera, gameObject)") == 1
    # Per-shot GetComponent costs must not scale with weapon fire rate.
    assert "if (cachedOwner != owner)" in gun
    assert gun.count("owner.GetComponent<AarisBattleActions>()") == 1
    assert gun.count("owner.GetComponent<AarisThirdPersonPlayer>()") == 1
    assert "cachedMotor.ApplyWeaponRecoil" in gun
    assert "AarisPhysicsHitBuffer.Raycast" in gun
    assert "IAarisDamageable" in gun
    assert "Animator.applyRootMotion = false" not in state
    assert "animator.applyRootMotion = false" in visual
    assert 'FindClip("crouch", "crouch")' in visual and "LastPunchTime" in visual
    # Twelve normalized locomotion inputs cover walk/run/sprint,
    # crouch, genuine prone/crawl and jump stages. Punch, shoot and
    # weapon ready are upper-body masked (never a second motion motor).
    assert "AnimationMixerPlayable.Create(graph, 12)" in visual
    assert 'FindClip("sprint", "sprint")' in visual
    assert 'FindClip("prone", "prone")' in visual
    assert 'FindClip("crawl", "crawl")' in visual
    assert "float stanceScale = stanceTotal > 1f ? pose / stanceTotal : 1f;" in visual
    assert "weaponUpperMixer = AnimationMixerPlayable.Create(graph, 3)" in visual
    assert "AnimationLayerMixerPlayable.Create(graph, 2)" in visual
    assert "SetLayerMaskFromAvatarMask(1, upperBodyMask)" in visual
    assert "LastJumpStartedTime" in motor and "LastLandingTime" in motor
    assert "jumpStartPlayable" in visual and "jumpLandPlayable" in visual
    assert 'FindClip("crouch_walk", "crouch")' in visual
    assert 'FindClip("punch", "punch")' in visual
    assert 'FindClip("shoot", "shoot")' in visual
    source = json.loads((ROOT / "Assets/Resources/AarisCharacters/Primary/Animations/clip-sources.json")
                        .read_text(encoding="utf-8"))
    # The original Quaternius animation manifest retains only the clips still
    # sourced from that package. All replacement motion clips use the reviewed
    # CC0 KayKit manifest and unchanged local .fbx/.meta GUID pairs.
    for clip, action_name in {
        "jump": "Jump_Loop",
        "jump_start": "Jump_Start",
        "jump_land": "Jump_Land",
        "shoot": "Pistol_Shoot",
    }.items():
        assert action_name in source[clip]["source_action"], (clip, source[clip])
    kaykit = json.loads((ROOT / "Assets/Resources/AarisCharacters/Primary/Animations/kaykit-clip-sources.json")
                        .read_text(encoding="utf-8"))
    assert kaykit["license"] == "CC0-1.0"
    assert "CC0" in (ROOT / "Assets/Resources/AarisCharacters/Primary/LICENSE-KAYKIT-ANIMATIONS.txt").read_text()
    required = {
        "walk": "Walking_A",
        "run": "Running_A",
        "crouch": "Crouching",
        "crouch_walk": "Crouching",
        "prone": "Crawling",
        "crawl": "Crawling",
        "punch": "Melee_Unarmed_Attack_Punch_A",
    }
    base = ROOT / "Assets/Resources/AarisCharacters/Primary/Animations"
    assert set(kaykit["clips"]) == set(required)
    assert "sprint" not in kaykit["clips"]
    for clip, action in required.items():
        assert kaykit["clips"][clip]["source_action"] == action, (clip, action)

    provenance = json.loads((ROOT / "Assets/Resources/AarisCharacters/Primary/asset-source.json")
                            .read_text(encoding="utf-8"))
    sprint = provenance["sprint_animation"]
    assert sprint["source_action"] == "Sprint_Loop_Armature"
    assert sprint["license"] == "CC0-1.0"
    assert sprint["output_sha256"] == "ced84d553b95742e7e27b161985a08561a6a11397bacc2f187b373fdd4a6d99e"
    sprint_bytes = (base / "sprint.fbx").read_bytes()
    if sprint_bytes.startswith(b"version https://git-lfs.github.com/spec/v1"):
        pointer_lines = sprint_bytes.decode("ascii").splitlines()
        assert "oid sha256:" + sprint["output_sha256"] in pointer_lines
        assert "size 394796" in pointer_lines
    else:
        assert len(sprint_bytes) == 394796
        assert hashlib.sha256(sprint_bytes).hexdigest() == sprint["output_sha256"]

    for clip in tuple(source) + tuple(required) + ("sprint",):
        assert (base / (clip + ".fbx")).is_file(), f"Missing local {clip} FBX"
        assert (base / (clip + ".fbx.meta")).is_file(), f"Missing Unity GUID for {clip}"

    # The bundled RGBA atlas is the normal path. The original rasterizer
    # remains available for rebaking and a missing or invalid resource.
    header = (ROOT / "Assets/Resources/AarisHudAtlas.png").read_bytes()[:26]
    assert header.startswith(b"\x89PNG\r\n\x1a\n")
    assert struct.unpack(">IIBB", header[16:26]) == (384, 384, 8, 6)
    assert 'Resources.Load<Texture2D>("AarisHudAtlas")' in glyph
    assert glyph.count("new Texture2D(") == 1 and "BuildAtlas()" in glyph and "Sprite.Create" in glyph
    assert 'AddStickGraphic("Move Stick", AarisHudGlyphs.Ring' in hud
    assert "https://" not in glyph and "UnityWebRequest" not in hud
    assert "Resources.Load<Sprite>" not in hud
    print("PASS: five mobile controls, one motor, sprint/stance/combat, "
          "visual animation hooks, all script GUIDs and original offline icons")


if __name__ == "__main__":
    check()
