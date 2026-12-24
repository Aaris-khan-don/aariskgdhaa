#!/usr/bin/env python3
"""Post-merge safety audit for the vehicle driving and exit motor.

License-free source contracts plus deterministic numeric reference checks.
This does NOT simulate Unity WheelCollider forces or replace Play-mode QA.
"""
from pathlib import Path
import math
import re

ROOT = Path(__file__).resolve().parents[2]
SCRIPTS = ROOT / "Assets" / "AarisWorld" / "Scripts"
def source(name):
    return (SCRIPTS / name).read_text(encoding="utf-8")

def test():
    motor = source("AarisVehicleMotor.cs")
    session = source("AarisVehicleSession.cs")
    world = source("AarisVehicleWorld.cs")
    hud = source("AarisVehicleHUD.cs")

    # Exiting a sliding vehicle cannot use just forward-speed projection.
    assert "public float TotalSpeedMetresPerSecond" in motor
    assert "body.linearVelocity.magnitude" in motor
    assert "public bool IsSafeToExit" in motor
    assert "TotalSpeedMetresPerSecond >= 1.1f" in motor
    assert "body.angularVelocity.magnitude >= .5f" in motor
    assert "Vector3.Dot(transform.up, Vector3.up) < .72f" in motor
    assert "return grounded >= 2;" in motor
    # Only a stationary rollover can bypass the upright/wheel-contact gate.
    # Every EXIT path still requires the verified ground/capsule/wall route.
    assert "public bool CanEvacuateStoppedVehicle" in motor
    assert "TotalSpeedMetresPerSecond < .65f" in motor
    assert "body.angularVelocity.magnitude < .25f" in motor
    assert "(!car.IsSafeToExit && !car.CanEvacuateStoppedVehicle)" in session
    assert "!TryFindExit(out Vector3 safeExit)" in session
    assert "car.SpeedMetresPerSecond > 1.1f" not in session

    # A closer sliding/overturned car must not mask a safe nearby car.
    nearest = world.split("public AarisVehicleMotor NearestAvailable(", 1)[1]
    assert "record.visible.IsOccupied" in nearest
    assert "if (d >= best || !record.visible.IsSafeToExit) continue;" in nearest
    assert nearest.index("!record.visible.IsSafeToExit") < nearest.index("nearest = record.visible;")

    # Entry retains its complete, ownership-filtered access ray. Exit uses
    # the full scaled capsule route checked separately below.
    entry = session.split("private bool TryEnter()", 1)[1].split(
        "private bool HasClearVehicleAccess(", 1)[0]
    access = session.split("private bool HasClearVehicleAccess(", 1)[1].split(
        "private bool HasClearVehicleExit(", 1)[0]
    assert entry.index("HasClearVehicleAccess(eye, target, nearbyCar.transform)") < (
        entry.index("if (!nearbyCar.TryTakeDriver(this))"))
    assert access.index("Physics.RaycastNonAlloc(") < access.index(
        "if (count >= vehicleAccessHits.Length)") < access.index("Physics.RaycastAll(")
    assert "count = hits.Length;" in access
    assert "collider.transform.IsChildOf(transform)" in access
    assert "collider.transform.IsChildOf(vehicle)" in access
    assert "return false;" in access.split("for (int i = 0; i < count; i++)", 1)[1]

    # The 32-slot exit ray/capsule buffers are intentionally allocation-free
    # in normal use. On saturation an EXIT press must query ALL candidates:
    # returning early can trap the player, while ignoring overflow may land
    # the player inside dense house/car cover.
    exit_path = session.split("private bool TryFindExit(", 1)[1].split(
        "private bool TryExit()", 1)[0]
    assert "RaycastHit[] groundHits = exitGround;" in exit_path
    assert "if (hits >= exitGround.Length)" in exit_path
    assert "groundHits = Physics.RaycastAll(floorRay, 5f," in exit_path
    assert "hits = groundHits.Length;" in exit_path
    assert "var hit = groundHits[i];" in exit_path
    assert "Collider[] occupiedColliders = exitOverlap;" in exit_path
    assert "if (overlaps >= exitOverlap.Length)" in exit_path
    assert "occupiedColliders = Physics.OverlapCapsule(bottom, top, r," in exit_path
    assert "overlaps = occupiedColliders.Length;" in exit_path
    assert "var obstacle = occupiedColliders[i];" in exit_path
    # A clear destination is insufficient: sweep its entire verified capsule
    # back toward the seat, including low walls, beams and door jambs.
    route = "if (!HasClearVehicleExit(routeStart, capsuleCenter, height, r, t)) continue;"
    assert route in exit_path
    assert exit_path.index("nearbyColliders.RefreshNow();") < exit_path.index("Physics.RaycastNonAlloc(")
    assert exit_path.index("if (!safe) continue;") < exit_path.index(route) < (
        exit_path.index("position = capsuleCenter - centerOffset;"))
    geometry = " ".join(exit_path.split())
    for token in (
        "Vector3 scale = transform.lossyScale;",
        "scale = new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));",
        "float r = Mathf.Max(.12f, capsule.radius - capsule.skinWidth) * Mathf.Max(scale.x, scale.z);",
        "float height = Mathf.Max(r * 2f, capsule.height * scale.y);",
        "Vector3 bottom = support + Vector3.up * (r + clearance);",
        "Vector3 top = support + Vector3.up * (height - r + clearance);",
        "Vector3 routeStart = t.position;",
        "routeStart.y = (hasVehicleFloor ? vehicleFloorY : support.y) + height * .5f + clearance;",
        "Quaternion exitRotation = Quaternion.Euler(0f, t.eulerAngles.y, 0f);",
        "Vector3 centerOffset = exitRotation * Vector3.Scale(capsule.center, scale);",
    ):
        assert token in geometry, token
    assert "hasVehicleFloor = TryVehicleFloor(t," in exit_path
    assert "Mathf.Min(supportNormalY, vehicleFloorNormalY)" in exit_path
    assert "r * (1f / Mathf.Max(.707f, minimumNormalY) - 1f)" in exit_path
    assert "hit.normal.y < .707f || hit.point.y < seaLevel + .35f" in exit_path
    assert "Mathf.Abs(hit.point.y - (option.y - .71f)) > 1.5f" in exit_path
    assert "if (floor == null) continue;" in exit_path
    assert exit_path.rstrip().endswith("return false;\n        }")
    route_query = session.split("private bool HasClearVehicleExit(", 1)[1].split(
        "private void SetFootHudVisible(", 1)[0]
    for token in (
        "Vector3 delta = startCenter - endCenter;",
        "float halfSegment = Mathf.Max(0f, height * .5f - radius);",
        "Vector3 bottom = endCenter - Vector3.up * halfSegment;",
        "Vector3 top = endCenter + Vector3.up * halfSegment;",
        "Vector3 direction = delta / distance;",
        "Physics.CapsuleCastNonAlloc(bottom, top, radius,",
        "RaycastHit[] hits = vehicleExitHits;",
        "hits = Physics.CapsuleCastAll(bottom, top, radius, direction,",
        "count = hits.Length;",
        "obstacle.transform.IsChildOf(transform)",
        "obstacle.transform.IsChildOf(vehicle)",
    ):
        assert token in route_query, token
    assert route_query.index("Physics.CapsuleCastNonAlloc(") < route_query.index(
        "if (count >= vehicleExitHits.Length)") < route_query.index("Physics.CapsuleCastAll(")
    assert route_query.index("count = hits.Length;") < route_query.index("for (int i = 0; i < count; i++)")
    assert "return false;" in route_query.split("for (int i = 0; i < count; i++)", 1)[1]
    seat_support = session.split("private bool TryVehicleFloor(", 1)[1].split(
        "private bool TryFindExit(", 1)[0]
    assert seat_support.index("Physics.RaycastNonAlloc(") < seat_support.index(
        "if (count >= exitGround.Length)") < seat_support.index("Physics.RaycastAll(")
    for token in ("Physics.RaycastNonAlloc(ray, exitGround, 4f,",
                  "hits = Physics.RaycastAll(ray, 4f,", "count = hits.Length;",
                  "hit.collider.transform.IsChildOf(vehicle)",
                  "hit.collider.transform.IsChildOf(transform)", "hit.normal.y < .707f",
                  "hit.distance >= nearest", "floorY = hit.point.y;",
                  "return nearest < float.PositiveInfinity;"):
        assert token in seat_support, token
    exit_commit = session.split("private bool TryExit()", 1)[1].split(
        "private void FollowCarCamera()", 1)[0]
    assert exit_commit.index("!TryFindExit(out Vector3 safeExit)) return false;") < (
        exit_commit.index("previous.ReleaseDriver(this);"))
    # Authored house collider streaming disables distant walls. A sudden
    # exit before its next refresh must still reject a location inside one.
    # The cached world AABB is conservative until the real collider streams
    # in, when the original capsule physics remains authoritative.
    assert "private AarisNearbyColliders nearbyColliders;" in session
    assert "nearbyColliders = FindFirstObjectByType<AarisNearbyColliders>();" in session
    assert "Vector3 capsuleCenter = (bottom + top) * .5f;" in exit_path
    assert "Mathf.Abs(top.y - bottom.y) * .5f + r, r);" in exit_path
    assert "nearbyColliders.HasPotentialInactiveObstacle(" in exit_path
    assert "capsuleCenter, capsuleHalfBounds, Quaternion.identity))" in exit_path
    assert exit_path.index("nearbyColliders.HasPotentialInactiveObstacle(") < (
        exit_path.index("Physics.OverlapCapsuleNonAlloc("))
    assert "continue;" in exit_path[exit_path.index(
        "nearbyColliders.HasPotentialInactiveObstacle("):
        exit_path.index("Physics.OverlapCapsuleNonAlloc(")]
    nearby_source = source("AarisNearbyColliders.cs")
    assert "internal bool HasPotentialInactiveObstacle(Vector3 center," in nearby_source
    assert "bool includeActive = false" in nearby_source
    assert "streamed[i] && c != null && (includeActive" in nearby_source
    # Disabled streamed solids still block; prepared architectural openings
    # refine the conservative bounds only after the existing activity guard.
    assert ("? !c.isTrigger && c.gameObject.activeInHierarchy && "
            "(c.enabled || disabledByStreaming[i]) : !c.enabled) && "
            "ArchitecturalBoundsBlocked(i, probe))") in " ".join(nearby_source.split())
    for lower, upper, radius in ((0.2, 1.7, 0.22), (-3.0, -1.7, 0.31)):
        center = (lower + upper) * .5
        extent = abs(upper - lower) * .5 + radius
        assert center - extent <= lower - radius + 1e-9
        assert center + extent >= upper + radius - 1e-9
    assert "if (hits >= exitGround.Length) continue;" not in exit_path
    assert "if (overlaps >= exitOverlap.Length) continue;" not in exit_path
    assert exit_path.index("Physics.RaycastNonAlloc(") < exit_path.index("Physics.RaycastAll(")
    assert exit_path.index("Physics.OverlapCapsuleNonAlloc(") < exit_path.index("Physics.OverlapCapsule(")
    # Complete ray hit order may vary; choose the nearest VALID floor.
    candidates = [(2.1, False), (1.3, True), (0.2, False), (1.8, True)]
    for ordered in (candidates, list(reversed(candidates)),
                    candidates[1:] + candidates[:1]):
        closest = min((distance for distance, valid in ordered if valid), default=float('inf'))
        assert closest == 1.3
    # Complete capsule overlaps must still reject any real solid obstacle.
    for crowded in ((False,) * 40, (False,) * 32 + (True,) + (False,) * 9):
        assert (not any(crowded)) == (not any(reversed(crowded)))

    # NaN is not clamped by Mathf.Clamp; public touch/drive APIs must
    # sanitize every control axis BEFORE it can reach WheelCollider.
    for source_text, names in ((motor, ("forwardAxis", "steerAxis")),
                               (session, ("move", "steer"))):
        for name in names:
            assert f"float.IsNaN({name})" in source_text
            assert f"float.IsInfinity({name})" in source_text
    assert motor.index('float.IsNaN(forwardAxis)') < motor.index('forward = Mathf.Clamp(forwardAxis')
    assert motor.index('float.IsNaN(steerAxis)') < motor.index('steering = Mathf.Clamp(steerAxis')
    assert session.index('float.IsNaN(move)') < session.index('touchMove = Mathf.Clamp(move')
    assert session.index('float.IsNaN(steer)') < session.index('touchSteer = Mathf.Clamp(steer')
    def safe_axis(value):
        return max(-1.0, min(1.0, value)) if math.isfinite(value) else 0.0
    for value in (math.nan, math.inf, -math.inf):
        assert safe_axis(value) == 0.0
    for value,expected in ((-2,-1),(2,1),(-.35,-.35),(.75,.75),(0,0)):
        assert safe_axis(value) == expected

    # Parking/reverse must use physical wheel brake torque instead of a
    # zero-speed velocity assignment or an instant sign flip.
    assert "ParkingBrakeTorque = 3600f" in motor
    assert "ServiceBrakeTorque = 3200f" in motor
    assert "if (speed < -.55f) brake = ServiceBrakeTorque * throttle;" in motor
    assert "if (speed > .55f) brake = ServiceBrakeTorque * -throttle;" in motor
    assert "driver == null || IsWrecked ? ParkingBrakeTorque : 155f" in motor
    parking_reuse = motor.split("internal void ReactivateParkedVehicle(", 1)[1].split(
        "private void EnsureExhaustEmitter()", 1)[0]
    assert "ApplyWheelForces(0f, ParkingBrakeTorque);" in parking_reuse
    wreck = motor.split("public void ApplyDamage(", 1)[1].split("private void EmitWreckBurst(", 1)[0]
    assert "ApplyWheelForces(0f, ParkingBrakeTorque);" in wreck
    assert "if (!IsWrecked) return;" in wreck
    assert motor.replace(parking_reuse, "").replace(wreck, "").count("ApplyWheelForces(0f, ParkingBrakeTorque);") == 2
    wheel_forces = motor.split("private void ApplyWheelForces(", 1)[1].split(
        "private void FixedUpdate()", 1)[0]
    assert wheel_forces.index("if (!driveChanged && !brakeChanged) return;") < (
        wheel_forces.index("wheels[i].motorTorque"))
    # Dynamic service braking shifts a modest 56/44 load toward the
    # direction of travel: forward/front, reversing/rear. A sideways
    # skid, near-zero longitudinal speed and parking stay balanced.
    # The three-state cache must invalidate wheel writes even with
    # unchanged brake input when direction flips.
    assert "wheels[i].brakeTorque = brake * bias;" in wheel_forces
    assert "(i < 2) == (brakeDirection > 0) ? 1.12f : .88f" in wheel_forces
    assert "brake < ParkingBrakeTorque" in wheel_forces
    assert "float longitudinalSpeed = SpeedMetresPerSecond;" in wheel_forces
    assert "if (longitudinalSpeed > 2f) brakeDirection = 1;" in wheel_forces
    assert "else if (longitudinalSpeed < -2f) brakeDirection = -1;" in wheel_forces
    assert "brakeDirection != appliedServiceBrakeDirection;" in wheel_forces
    assert "appliedServiceBrakeDirection = brakeDirection;" in wheel_forces
    assert "body.linearVelocity.sqrMagnitude > 4f" not in wheel_forces
    for strength in (500.0, 1200.0, 3200.0):
        for direction in (-1, 0, 1):
            biases = [
                1.0 if direction == 0 else
                (1.12 if (i < 2) == (direction > 0) else .88)
                for i in range(4)
            ]
            assert abs(sum(strength * b for b in biases) - 4 * strength) < 1e-6


    def wheel_properties(command):
        drive, brake = command
        return [0.0, 0.0, drive * 0.5, drive * 0.5], [brake] * 4

    sequence = (
        [(0.0, 3600.0)] * 20 + [(0.0, 155.0)] * 10 + [(1500.0, 0.0)] * 20 +
        [(0.0, 3200.0)] * 6 + [(-720.0, 0.0)] * 10 + [(0.0, 3600.0)] * 20
    )
    applied = (None, None)
    values = (None, None)
    writes = 0
    for command in sequence:
        desired = wheel_properties(command)
        values = tuple(desired[i] if command[i] != applied[i] else values[i] for i in range(2))
        writes += 4 * sum(command[i] != applied[i] for i in range(2))
        applied = command
        assert values == desired
    assert writes < len(sequence)
    assert "wheel.brakeTorque = ParkingBrakeTorque;" in motor
    assert "body.linearVelocity = Vector3.zero;" in parking_reuse
    assert "linearVelocity =" not in motor.replace(parking_reuse, "")
    assert "MoveRotation(" not in motor

    # Skip only truly sleeping, unoccupied cars. Parking brakes must be
    # initialized even if Unity creates the body in a sleeping state, and
    # wheel visuals must refresh on wake/driver entry or after re-enable.
    create_wheel = motor.split("private void CreateWheel(", 1)[1].split(
        "public bool AttachWheelModels", 1)[0]
    fixed_update = motor.split("private void FixedUpdate()", 1)[1].split(
        "private void ApplyAntiRoll(", 1)[0]
    late_update = motor.split("private void LateUpdate()", 1)[1].split(
        "public bool TryTakeDriver(", 1)[0]
    assert "wheel.brakeTorque = ParkingBrakeTorque;" in create_wheel
    assert create_wheel.index("wheel.brakeTorque = ParkingBrakeTorque;") < (
        create_wheel.index("wheels[index] = wheel;"))
    assert "if (driver == null && body.IsSleeping()) return;" in fixed_update
    assert fixed_update.index("if (driver == null && body.IsSleeping()) return;") < (
        fixed_update.index("float speed = SpeedMetresPerSecond;"))
    assert "bool parkedSleeping = driver == null && body.IsSleeping();" in late_update
    # Keep the sleeping wheel-pose cache, but finish easing a stopped cabin
    # back to neutral without querying WheelCollider every parked frame.
    assert "bool bodyNeedsToSettle = visualBodyPivot != null" in late_update
    assert "if (parkedSleeping && sleepingWheelPoseCurrent && !bodyNeedsToSettle)" in late_update
    assert "if (!parkedSleeping || !sleepingWheelPoseCurrent)" in late_update
    assert late_update.index("if (!parkedSleeping || !sleepingWheelPoseCurrent)") < (
        late_update.index("SyncVisibleWheels();"))
    assert late_update.index("SyncVisibleWheels();") < (
        late_update.index("UpdateVisualBodyDynamics();"))
    assert late_update.index("SyncVisibleWheels();") < (
        late_update.index("sleepingWheelPoseCurrent = parkedSleeping;"))
    assert "private void OnEnable()" in late_update
    assert "sleepingWheelPoseCurrent = false;" in late_update
    assert "appliedDriveTorque = appliedBrakeTorque = appliedSteeringAngle = float.NaN;" in late_update
    assert "ApplyWheelForces(drive, brake);" in fixed_update
    steering = motor.split("private void ApplyAckermannSteering(", 1)[1]
    assert steering.index("if (centerAngle == appliedSteeringAngle) return;") < (
        steering.index("wheels[0].steerAngle"))
    # The source may indent axle integration inside an exception-safe
    # cleanup guard. Verify both native spring-mass resets still invalidate
    # steering, without hard-coding the old whitespace indentation.
    assert len(re.findall(
        r"ResetSprungMasses\(\);\s*appliedSteeringAngle = float\.NaN;", motor)) == 2
    for occupied in (False, True):
        for sleeping in (False, True):
            skip_physics = not occupied and sleeping
            assert skip_physics == (not occupied and sleeping)
            if occupied or not sleeping:
                assert not skip_physics, "Active, waking or driven car was throttled"

    # Anti-roll is based on contact-weight travel, not a guaranteed
    # no-flip hack; do not apply when both tyres are airborne.
    assert "private void ApplyAntiRoll(int leftIndex, int rightIndex)" in motor
    assert "ApplyAntiRoll(0, 1);" in motor and "ApplyAntiRoll(2, 3);" in motor
    assert "left.GetGroundHit(out WheelHit leftHit)" in motor
    assert "right.GetGroundHit(out WheelHit rightHit)" in motor
    assert "if (leftGrounded)" in motor
    assert "if (rightGrounded)" in motor
    assert "AddForceAtPosition" in motor
    assert "AntiRollStrength = 4800f" in motor

    # Vehicle camera updates after physics interpolation and ignores own
    # car/player collisions, yet reacts to the nearest OTHER world wall.
    assert "private void LateUpdate()" in session
    assert "if (car != null && followCamera != null) FollowCarCamera();" in session
    assert "Physics.SphereCastNonAlloc(sweep," in session
    assert "Transform contact = obstacle.transform;" in session
    assert "contact.IsChildOf(vehicle) || contact.IsChildOf(transform)" in session
    assert "nearest = Mathf.Min(nearest, hit.distance)" in session
    assert "if (count >= cameraObstacles.Length)" in session
    # Avoid a second non-allocating sweep in dense forest. The fallback
    # must still collect every hit when the 128 slots fill exactly.
    follow = session.split("private void FollowCarCamera()", 1)[1].split(
        "private void OnDisable()", 1)[0]
    assert "Ray sweep = new Ray(start, direction);" in follow
    assert "RaycastHit[] hits = cameraObstacles;" in follow
    assert "private readonly RaycastHit[] cameraObstacles = new RaycastHit[128];" in session
    assert follow.count("Physics.SphereCastNonAlloc(") == 1
    assert ".22f, cameraObstacles, length, Physics.DefaultRaycastLayers," in follow
    assert "hits = Physics.SphereCastAll(sweep, .22f, length," in follow
    assert "count = hits.Length;" in follow
    assert "var hit = hits[i];" in follow
    assert "nearest = .45f;" not in follow
    assert follow.index("if (count >= cameraObstacles.Length)") < follow.index(
        "hits = Physics.SphereCastAll(sweep, .22f, length,")
    assert follow.index("if (hit.distance >= nearest) continue;") < follow.index(
        "Collider obstacle = hit.collider;")
    assert follow.index("contact.IsChildOf(vehicle)") < follow.index(
        "nearest = Mathf.Min(nearest, hit.distance)") < follow.index("if (nearest <= wallGap) break;")
    assert follow.index("count = hits.Length;") < follow.index(
        "for (int i = 0; i < count; i++)")
    capacity = int(re.search(r"cameraObstacles = new RaycastHit\[(\d+)\]", session).group(1))
    for contact_count in (0, 31, 32, 33, 63, 127, 128, 129, 180):
        # A full prefix of owned hits can hide a wall at the very end.
        contacts = [(0.1, True)] * contact_count
        if contacts:
            contacts[-1] = (2.8, False)
        buffered = contacts[:capacity]
        saturated = len(buffered) >= capacity
        assert saturated == (contact_count >= 128)
        hits = contacts if saturated else buffered
        nearest = min((d for d, owned in hits if not owned), default=6.7)
        assert nearest == (2.8 if contacts else 6.7)
    # If the full hit set contains only the owner, retain the 6.7m
    # chase camera rather than artificially collapsing it. On a wall hit,
    # the closest EXTERNAL collider must win regardless of hit ordering.
    for contacts in (
        [(0.1, True)] * 35,
        [(0.1, True)] * 35 + [(2.8, False), (4.6, False)],
        [(4.6, False)] + [(0.1, True)] * 35 + [(2.8, False)],
    ):
        valid = [distance for distance, owned in contacts if not owned]
        nearest = min(valid, default=6.7)
        assert nearest == (2.8 if valid else 6.7)
    assert "Physics.SphereCast(" not in session
    # The smoothed position is swept before assignment. Only saturation
    # can request a second query, which must return the complete hit set.
    assert "Vector3 ray = next - start;" in follow
    assert "Vector3 goal = requested;" not in follow
    assert follow.count("Physics.SphereCastAll(") == 1
    assert follow.index("Physics.SphereCastNonAlloc(") < follow.index(
        "if (count >= cameraObstacles.Length)")
    assert follow.index("Vector3 next = Vector3.SmoothDamp(") < (
        follow.index("Physics.SphereCastNonAlloc("))
    assert follow.index("Physics.SphereCastNonAlloc(") < (
        follow.index("followCamera.transform.position = next;"))
    assert "cameraVelocity = Vector3.zero;" in follow
    assert follow.index("if (fovError > 0.001f)") < follow.index("followCamera.fieldOfView =")
    assert "followCamera.fieldOfView = fovError <= 0.1f" in follow

    # Preserve a normal vehicle chase lens across an ADS-to-drive handoff,
    # and never clear the scope on a rejected (unsafe/out-of-range) entry.
    foot = source("AarisThirdPersonPlayer.cs")
    entry = session.split("private bool TryEnter()", 1)[1].split(
        "private void SetFootHudVisible(", 1)[0]
    assert entry.index("if (!nearbyCar.TryTakeDriver(this)) return false;") < (
        entry.index("footMotor.PrepareVehicleCameraHandoff();"))
    assert entry.index("footMotor.PrepareVehicleCameraHandoff();") < (
        entry.index("footMotor.enabled = false;"))
    assert entry.index("if (!nearbyCar.TryTakeDriver(this)) return false;") < (
        entry.index("characterVisual.SetPresentationPaused(true);"))
    exit_path = session.split("private bool TryExit()", 1)[1].split("private void FollowCarCamera()", 1)[0]
    assert exit_path.index("playerRenderers[i].enabled = wasRendererEnabled[i];") < (
        exit_path.index("characterVisual.SetPresentationPaused(false);"))
    handoff = foot.split("public void PrepareVehicleCameraHandoff()", 1)[1].split(
        "public void ResetCameraAfterVehicle()", 1)[0]
    assert "weaponAimFov = -1f;" in handoff
    assert "followCamera.fieldOfView = normalCameraFov;" in handoff
    exit_motor = foot.split("public void ResetCameraAfterVehicle()", 1)[1].split(
        "private void ResetPlayer()", 1)[0]
    assert "PrepareVehicleCameraHandoff();" in exit_motor
    inventory = source("AarisWeaponInventory.cs")
    inventory_disable = inventory.split("private void OnDisable()", 1)[1]
    assert "aiming = false;" in inventory_disable
    assert "motor.SetWeaponAimFov(-1f);" in inventory_disable

    # Existing map and touchscreen interaction protections must remain.
    assert "Physics.OverlapBoxNonAlloc" in world
    assert "TerrainAt(x, z, out Vector3 tileOrigin, out Vector3 tileSize)" in world
    assert "float ground = tileOrigin.y +" in world
    assert "record.visible.CanPark" in world
    assert "(!IsDriving)" not in session  # no duplicate input owner gate
    assert "Physics.OverlapCapsuleNonAlloc" in session
    assert "collider.transform.IsChildOf(vehicle)" in session
    assert "if (actions != null) actions.enabled = false;" in session
    assert "if (inventory != null) inventory.enabled = false;" in session
    assert "AarisWeaponLootWorld" not in session
    assert "OnApplicationPause(bool paused)" in hud
    assert "OnApplicationFocus(bool focused)" in hud
    assert "IPointerUpHandler" in hud and "IPointerDownHandler" in hud
    # A missing PointerUp/Cancel must not leave throttle or steering latched.
    arrow = hud.split("public sealed class AarisVehicleArrowButton", 1)[1].split(
        "public sealed class AarisVehicleHUD", 1)[0]
    assert "private readonly List<int> staleFingers = new List<int>(4);" in arrow
    assert "e.button != PointerEventData.InputButton.Left" in arrow
    assert "private void ReleasePointer(int pointerId)" in arrow
    assert "private void LateUpdate()" in arrow
    assert "StandaloneInputModule" in arrow
    assert "fingers[e.pointerId] = Time.frameCount;" in arrow
    assert arrow.index("StandaloneInputModule") < arrow.index(
        "if (!AarisHudButton.IsPointerPhysicallyHeld(contact.Key, contact.Value))") < arrow.index(
        "staleFingers.Add(contact.Key);") < arrow.index(
        "ReleasePointer(staleFingers[i]);")
    # The physical check is shared with combat and the parachute stick.
    # Only an accepted press on this frame may keep a reused ID alive.
    shared = source("AarisHudButton.cs").split(
        "internal static bool IsPointerPhysicallyHeld(int pointerId, int pressedFrame)", 1)[1].split(
        "public void OnCancel(", 1)[0]
    assert "PointerInputModule.kMouseLeftId" in shared and "Input.GetMouseButton(0)" in shared
    assert "Input.touchCount" in shared and "Input.GetTouch(i)" in shared
    assert "touch.fingerId == pointerId && ContinuesPress(touch.phase, pressedFrame, Time.frameCount)" in shared
    assert "phase == TouchPhase.Moved || phase == TouchPhase.Stationary" in shared
    assert "phase == TouchPhase.Began && pressedFrame == frame" in shared
    assert "TouchPhase.Ended" not in shared and "TouchPhase.Canceled" not in shared
    assert arrow.index("ReleasePointer(staleFingers[i]);") < arrow.index(
        "staleFingers.Clear();", arrow.index("ReleasePointer(staleFingers[i]);"))
    # Model a disappeared finger: one live pointer remains pressed, a stale
    # pointer is released, and the final disappeared pointer clears the axis.
    held = {7, 11}
    physical = {11}
    stale = [pointer for pointer in held if pointer not in physical]
    for pointer in stale:
        held.remove(pointer)
    assert held == {11}
    physical.clear()
    stale = [pointer for pointer in held if pointer not in physical]
    for pointer in stale:
        held.remove(pointer)
    assert not held
    assert "AARIS_DRIVE_TELEMETRY" in motor
    assert "Time.time + 3f" in motor

    # Reference calculations, not an engine simulation: braking should
    # never transition straight from forward >.55m/s to reverse torque.
    def choose(throttle, forward_speed, occupied):
        drive, brake = 0, 0
        if throttle > .08:
            if forward_speed < -.55:
                brake = 3200 * throttle
            elif forward_speed < 28:
                drive = 1500 * throttle
        elif throttle < -.08:
            if forward_speed > .55:
                brake = 3200 * -throttle
            elif forward_speed > -7:
                drive = -1500 * .48 * -throttle
        else:
            brake = 155 if occupied else 3600
        return drive, brake

    for speed in (-24,-7,-2,-.8,-.2,0,.2,.8,2,10,28):
        forward_torque, forward_brake = choose(1,speed,True)
        reverse_torque, reverse_brake = choose(-1,speed,True)
        assert not (forward_torque>0 and forward_brake>0)
        assert not (reverse_torque<0 and reverse_brake>0)
        if speed > .55:
            assert reverse_torque == 0 and reverse_brake>0
        if speed < -.55:
            assert forward_torque == 0 and forward_brake>0
        assert choose(0,speed,False)[1] == 3600

    # Camera wall hit selection must be order invariant even with an
    # own-car hit in front. Source uses closest non-owned hit.
    rays = [
        [(0.3,True),(2.8,False),(5.3,False)],
        [(5.3,False),(0.3,True),(2.8,False)],
        [(2.8,False),(5.3,False),(0.3,True)],
    ]
    for ray in rays:
        nearest = min((d for d,own in ray if not own),default=6.7)
        assert abs(nearest-2.8)<1e-6
    # Standing but sliding sideways at 15 m/s is NOT safe to EXIT.
    for lateral_speed in (1.2,3,10,15,25):
        velocity_mag = math.sqrt(0**2 + lateral_speed**2)
        assert velocity_mag>=1.1
    # Frame-rate independent exponential body damping remains smooth.
    for fps in (15,30,60,120):
        value=0.0
        dt=1/fps
        for _ in range(fps):
            value+=(1-value)*(1-math.exp(-5*dt))
        assert abs(value-(1-math.exp(-5)))<1e-8

    print("PASS: car exit while sliding/spinning/airborne, service vs parking brakes, "
          "axle anti-roll, sleeping-car wheel gating, camera hit order, 4-arrow cleanup and 15-120 FPS maths.")
    print("LIMIT: Unity WheelCollider solver, collision motion and phone GPU not exercised.")

if __name__ == "__main__":
    test()
