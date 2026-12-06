#if UNITY_EDITOR
using System;
using System.Collections;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    public static partial class AarisTacticalSystemsAcceptanceQA
    {
        // Opt-in extension of the identical 100-rival final-zone fixture.
        // Stream an authored car through its normal world, then disclose one
        // setup relocation. During capture ONLY public wheel input moves it.
        private static bool finalRequireVehicle;
        private static object[] finalVehiclePlans;
        private static object finalVehiclePlan, finalVehicleProbe;
        private static int finalVehiclePlanIndex, finalVehicleLaneAttempt;
        private static float finalVehiclePlanAt, finalVehicleSettledAt;
        private static bool finalVehiclePlanApproached, finalVehicleSaved, finalVehicleRelocated;
        private static AarisVehicleSession finalVehicleDriver;
        private static GameObject finalVehicleToken;
        private static Rigidbody finalVehicleBody;
        private static Func<Component, AarisVehicleSession> finalVehicleDriverGetter;
        private static MethodInfo finalVehicleResolve;
        private static object[] finalVehicleResolveArgs;
        private static Vector3 finalVehicleSavedPosition, finalVehicleSavedVelocity, finalVehicleSavedAngularVelocity;
        private static Quaternion finalVehicleSavedRotation;
        private static bool finalVehicleSavedKinematic, finalVehicleSavedSleeping;
        private static float finalVehicleSavedDamage;
        private static WheelCollider[] finalVehicleSavedWheels;
        private static float[] finalVehicleSavedWheelActuators;
        private static readonly string[] FinalVehicleRestoreFields = {
            "forward", "steering", "smoothSteer", "previousPhysicsVelocity", "hasPreviousPhysicsVelocity",
            "impactApproachVelocity", "impactApproachTime", "groundedWheelCount", "groundedAxleMask",
            "wheelShadowPoints", "wheelShadowNormals", "wheelShadowSampleTime", "nextDamageAt", "impactFlashUntil", "nextAwarenessSoundAt",
            "appliedDriveTorque", "appliedBrakeTorque", "appliedSteeringAngle", "appliedServiceBrakeDirection"
        };
        private static object[] finalVehicleSavedFields;
        private static Vector3 finalVehicleLaneStart, finalVehicleLaneEnd, finalVehicleLaneForward;
        private static Vector3 finalVehicleLastPosition, finalVehicleCaptureStart;

        private static void BeginFinalZoneVehicle()
        {
            finalRequireVehicle = Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_FINAL_ZONE_VEHICLE") == "1";
            finalZone.vehicleRequired = finalRequireVehicle;
            if (!finalRequireVehicle) return;
            finalZone.scope = finalZone.scope.Replace(
                "An ordinarily streamed nearby world vehicle is optional and remains parked; no vehicle is fabricated and no driving-load claim is made.", "");
            finalZone.scope += "Required moving-vehicle extension: the observer approaches an authored parking plan to request normal " +
                "streaming, and the exact streamed car is claimed through TryTakeDriver by an unconfigured nonlocal QA session. " +
                "After gloo setup, that car is relocated ONCE to an in-zone lane validated by production TryResolve support/clearance checks. " +
                "This disclosed setup transport is not a road-travel result. Public SetInput and native WheelColliders alone move the car during capture. " +
                "Vehicle construction/boarding are setup; cold material/construction costs have a separate first-use fixture. " +
                "The real player remains on foot so all 100 rivals retain the same observer, AI and native receiver workload.";
            finalZone.vehicleCoverage = "Required real authored, ordinarily streamed car; awaiting native movement and simultaneous combat evidence.";
            Require(finalVehicleWorld != null, "FINAL_ZONE_REQUIRED_VEHICLE_WORLD_MISSING");
            var plans = Read(finalVehicleWorld, "plans") as IList;
            Require(plans != null && plans.Count > 0, "FINAL_ZONE_REQUIRED_AUTHORED_PLANS_MISSING");
            finalVehiclePlans = new object[plans.Count];
            plans.CopyTo(finalVehiclePlans, 0);
            finalVehiclePlanIndex = finalVehicleLaneAttempt = 0;
            finalVehiclePlanApproached = finalVehicleSaved = finalVehicleRelocated = false;
            finalVehicleDriverGetter = FinalGetter<AarisVehicleSession>(typeof(AarisVehicleMotor), "driver");
            finalVehicleResolve = typeof(AarisVehicleWorld).GetMethod("TryResolve", Members);
            Require(finalVehicleResolve != null, "FINAL_ZONE_PRODUCTION_VEHICLE_PLACEMENT_API_MISSING");
            finalVehicleResolveArgs = new object[] { null, Vector3.zero, 0f, 0f };
        }

        private static Vector3 FinalVehiclePlanPosition(object plan)
        {
            if ((bool)Read(plan, "previouslySpawned")) return (Vector3)Read(plan, "position");
            object point = Read(plan, "point");
            return new Vector3((float)Read(point, "x"), (float)Read(point, "y"), (float)Read(point, "z"));
        }

        private static bool AcquireFinalZoneVehicle()
        {
            if (finalVehiclePlans == null) return false;
            if (!finalVehiclePlanApproached)
            {
                if (finalVehiclePlanIndex == 0)
                    Array.Sort(finalVehiclePlans, (left, right) =>
                        (FinalVehiclePlanPosition(left) - finalZone.zoneCenter).sqrMagnitude.CompareTo(
                        (FinalVehiclePlanPosition(right) - finalZone.zoneCenter).sqrMagnitude));
                Require(finalVehiclePlanIndex < Math.Min(4, finalVehiclePlans.Length),
                    "FINAL_ZONE_NO_SAFE_REAL_STREAMED_VEHICLE_AFTER_FOUR_AUTHORED_PLANS");
                finalVehiclePlan = finalVehiclePlans[finalVehiclePlanIndex++];
                Vector3 parking = FinalVehiclePlanPosition(finalVehiclePlan);
                bool found = false;
                for (int ray = 0; ray < 16; ray++)
                {
                    float angle = ray * Mathf.PI / 8f;
                    Vector3 trial = parking + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * 12f;
                    if (!FinalClearGround(trial, out Vector3 observer)) continue;
                    PlacePlayer(observer); found = true; break;
                }
                if (!found) return false;
                finalVehiclePlanAt = Time.time; finalVehiclePlanApproached = true;
                finalZone.vehicleAuthoredPlanId = (string)Read(Read(finalVehiclePlan, "point"), "id");
                finalZone.vehicleAuthoredPosition = parking;
                return false;
            }
            var candidate = Read(finalVehiclePlan, "visible") as AarisVehicleMotor;
            if (candidate == null || !candidate.isActiveAndEnabled || candidate.IsOccupied || !candidate.IsSafeToExit)
            {
                if (Time.time - finalVehiclePlanAt >= 8f) finalVehiclePlanApproached = false;
                return false;
            }
            Require(finalVehicleDriverGetter(candidate) == null, "FINAL_ZONE_REAL_VEHICLE_MUST_HAVE_NO_PREEXISTING_OWNER");
            finalVehicle = candidate; finalVehicleBody = candidate.GetComponent<Rigidbody>();
            Require(finalVehicleBody != null && !finalVehicleBody.isKinematic,
                "FINAL_ZONE_STREAMED_VEHICLE_HAS_NO_DYNAMIC_NATIVE_BODY");
            finalVehicleSavedPosition = finalVehicleBody.position; finalVehicleSavedRotation = finalVehicleBody.rotation;
            finalVehicleSavedVelocity = finalVehicleBody.linearVelocity; finalVehicleSavedAngularVelocity = finalVehicleBody.angularVelocity;
            finalVehicleSavedKinematic = finalVehicleBody.isKinematic; finalVehicleSavedSleeping = finalVehicleBody.IsSleeping();
            finalVehicleSavedDamage = candidate.Damage01;
            finalVehicleSavedWheels = (WheelCollider[])((WheelCollider[])Read(candidate, "wheels")).Clone();
            Require(finalVehicleSavedWheels.Length == 4, "FINAL_ZONE_REAL_FOUR_WHEEL_RIG_REQUIRED");
            finalVehicleSavedWheelActuators = new float[12];
            for (int i = 0; i < finalVehicleSavedWheels.Length; i++)
            {
                WheelCollider wheel = finalVehicleSavedWheels[i];
                Require(wheel != null, "FINAL_ZONE_REAL_NATIVE_WHEEL_MISSING");
                finalVehicleSavedWheelActuators[i * 3] = wheel.motorTorque;
                finalVehicleSavedWheelActuators[i * 3 + 1] = wheel.brakeTorque;
                finalVehicleSavedWheelActuators[i * 3 + 2] = wheel.steerAngle;
            }
            finalVehicleSavedFields = new object[FinalVehicleRestoreFields.Length];
            for (int i = 0; i < finalVehicleSavedFields.Length; i++)
            {
                object value = Read(candidate, FinalVehicleRestoreFields[i]);
                finalVehicleSavedFields[i] = value is Array mutable ? mutable.Clone() : value;
            }
            finalVehicleSaved = true;
            finalVehicleToken = new GameObject("QA final-zone nonlocal driver token");
            finalVehicleDriver = finalVehicleToken.AddComponent<AarisVehicleSession>();
            Require(finalVehicleDriver.isActiveAndEnabled && Read(finalVehicleDriver, "world") == null &&
                Read(finalVehicleDriver, "footMotor") == null, "FINAL_ZONE_DRIVER_TOKEN_MUST_NOT_CONTROL_PLAYER");
            Require(candidate.TryTakeDriver(finalVehicleDriver) &&
                finalVehicleDriverGetter(candidate) == finalVehicleDriver, "FINAL_ZONE_REAL_VEHICLE_DRIVER_CLAIM_REJECTED");
            candidate.SetInput(0f, 0f);
            finalVehicleProbe = Activator.CreateInstance(finalVehiclePlan.GetType(), true);
            Set(finalVehicleProbe, "point", Read(finalVehiclePlan, "point"));
            Set(finalVehicleProbe, "type", Read(finalVehiclePlan, "type"));
            Set(finalVehicleProbe, "previouslySpawned", true);
            finalVehicleResolveArgs[0] = finalVehicleProbe;
            finalZone.vehicleIncluded = true;
            finalZone.vehicleName = candidate.name; finalZone.vehicleInstanceId = candidate.GetInstanceID();
            finalZone.vehiclePosition = finalVehicleSavedPosition;
            PlacePlayer(finalZone.observerPosition);
            return true;
        }

        private static bool PrepareFinalZoneVehicleLane()
        {
            Require(finalVehicle != null && finalVehicleBody != null && finalVehicleDriver != null &&
                finalVehicleDriverGetter(finalVehicle) == finalVehicleDriver,
                "FINAL_ZONE_REQUIRED_VEHICLE_OWNERSHIP_LOST_DURING_SETUP");
            if (finalVehicleRelocated)
            {
                Require(Time.time - finalVehicleSettledAt < 6f, "FINAL_ZONE_RELOCATED_VEHICLE_DID_NOT_SETTLE");
                return Time.time - finalVehicleSettledAt >= 1f && finalVehicle.IsSafeToExit;
            }
            // Bounded setup only: each candidate checks the entire 36m lane at
            // 2m intervals with the actual car type's five-ray support and full
            // body clearance. Probe records are never inserted into world plans.
            Require(finalVehicleLaneAttempt < 64, "FINAL_ZONE_NO_PRODUCTION_VALID_36M_VEHICLE_LANE");
            int attempt = finalVehicleLaneAttempt++;
            float angle = (attempt % 16) * Mathf.PI / 8f;
            Vector3 forward = new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle));
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            float offset = 18f + (attempt / 16) * 4f;
            Vector3 start = finalZone.zoneCenter + right * offset - forward * 18f;
            Vector3 end = start + forward * 36f;
            Quaternion rotation = Quaternion.LookRotation(forward);
            Set(finalVehicleProbe, "rotation", rotation);
            Vector3 resolvedStart = default, resolvedEnd = default;
            for (int i = 0; i <= 18; i++)
            {
                Vector3 trial = Vector3.Lerp(start, end, i / 18f);
                if (!FinalClearGround(trial, out Vector3 ground)) return false;
                Set(finalVehicleProbe, "position", ground + Vector3.up * .63f);
                finalVehicleResolveArgs[1] = Vector3.zero;
                if (!(bool)finalVehicleResolve.Invoke(finalVehicleWorld, finalVehicleResolveArgs)) return false;
                if (i == 0) resolvedStart = (Vector3)finalVehicleResolveArgs[1];
                if (i == 18) resolvedEnd = (Vector3)finalVehicleResolveArgs[1];
            }
            finalVehicleLaneStart = resolvedStart; finalVehicleLaneEnd = resolvedEnd; finalVehicleLaneForward = forward;
            finalZone.vehicleLaneStart = resolvedStart; finalZone.vehicleLaneEnd = resolvedEnd;
            finalVehicle.SetInput(0f, 0f);
            finalVehicleBody.position = resolvedStart; finalVehicleBody.rotation = rotation;
            finalVehicleBody.linearVelocity = Vector3.zero; finalVehicleBody.angularVelocity = Vector3.zero;
            Physics.SyncTransforms(); finalVehicleBody.WakeUp();
            finalVehicleRelocated = true; finalVehicleSettledAt = Time.time;
            finalZone.vehicleSetupRelocations = 1;
            return false;
        }

        private static bool FinalVehicleLaneReserved(Vector3 point)
        {
            if (!finalRequireVehicle || !finalVehicleRelocated) return false;
            Vector3 delta = point - finalVehicleLaneStart; delta.y = 0f;
            float along = Vector3.Dot(delta, finalVehicleLaneForward);
            Vector3 lateral = delta - finalVehicleLaneForward * along;
            // Only initial fixture placement avoids the starting corridor.
            // Production rivals remain free to enter it and collide thereafter.
            return along >= -4f && along <= 40f && lateral.sqrMagnitude < 4f * 4f;
        }

        private static void BeginFinalZoneVehicleCapture()
        {
            if (!finalRequireVehicle) return;
            Require(finalVehicleRelocated && finalVehicleBody != null, "FINAL_ZONE_REQUIRED_VEHICLE_SETUP_INCOMPLETE");
            finalVehicleCaptureStart = finalVehicleLastPosition = finalVehicleBody.position;
            finalZone.vehicleCaptureStart = finalVehicleCaptureStart;
        }

        private static void TickFinalZoneVehicle(ref FinalZoneRow row)
        {
            if (!finalRequireVehicle) return;
            Require(finalVehicle != null && finalVehicleBody != null && finalVehicleDriver != null &&
                finalVehicle.isActiveAndEnabled && finalVehicleDriverGetter(finalVehicle) == finalVehicleDriver &&
                !finalVehicleBody.isKinematic, "FINAL_ZONE_REQUIRED_NATIVE_VEHICLE_OWNERSHIP_LOST");
            Vector3 position = finalVehicleBody.position;
            Require(!float.IsNaN(position.x) && !float.IsInfinity(position.x) &&
                !float.IsNaN(position.y) && !float.IsInfinity(position.y) &&
                !float.IsNaN(position.z) && !float.IsInfinity(position.z), "FINAL_ZONE_VEHICLE_NONFINITE_POSE");
            Vector3 centerDelta = position - finalZone.zoneCenter; centerDelta.y = 0f;
            Require(centerDelta.sqrMagnitude <= 65f * 65f, "FINAL_ZONE_REQUIRED_VEHICLE_LEFT_CIRCLE");
            Vector3 step = position - finalVehicleLastPosition; step.y = 0f;
            float travelled = step.magnitude;
            Require(travelled < 2f, "FINAL_ZONE_VEHICLE_DISCONTINUOUS_CAPTURE_POSE");
            finalVehicleLastPosition = position; finalZone.vehicleDistanceMetres += travelled;
            finalZone.vehicleMaximumStepMetres = Mathf.Max(finalZone.vehicleMaximumStepMetres, travelled);
            Vector3 net = position - finalVehicleCaptureStart; net.y = 0f;
            finalZone.vehicleNetDistanceMetres = net.magnitude; finalZone.vehicleCaptureEnd = position;
            row.vehiclePosition = position; row.vehicleDistance = finalZone.vehicleDistanceMetres;
            row.vehicleActive = 1; row.vehicleSpeed = finalVehicle.TotalSpeedMetresPerSecond;
            Require(!float.IsNaN(row.vehicleSpeed) && !float.IsInfinity(row.vehicleSpeed), "FINAL_ZONE_VEHICLE_NONFINITE_SPEED");
            row.vehicleMoving = row.vehicleSpeed >= .5f ? 1 : 0;
            finalZone.vehiclePeakSpeedMetres = Mathf.Max(finalZone.vehiclePeakSpeedMetres, row.vehicleSpeed);
            if (row.vehicleMoving != 0)
            {
                finalZone.vehicleMovingFrames++;
                if (row.activeWalls >= 2 && row.liveGrenades > 0 && row.alive == 100 && row.inside == 100 && row.capsules >= 90)
                    finalZone.vehicleMovingCombatOverlapFrames++;
            }
            // A low-speed native pass stays inside the final circle. Signed
            // speed matters: negative downhill rollback must request forward
            // torque rather than confuse an unsigned speed controller.
            Vector3 toEnd = finalVehicleLaneEnd - position; toEnd.y = 0f;
            float remaining = Vector3.Dot(toEnd, finalVehicleLaneForward);
            float desiredSpeed = remaining > 3f ? 1.8f : 0f;
            float signedSpeed = finalVehicle.SpeedMetresPerSecond;
            float throttle = Mathf.Clamp((desiredSpeed - signedSpeed) * .55f, -.35f, .70f);
            if (desiredSpeed == 0f && Mathf.Abs(signedSpeed) < .55f) throttle = 0f;
            float steer = toEnd.sqrMagnitude > 1f
                ? Mathf.Clamp(Vector3.SignedAngle(finalVehicle.transform.forward, toEnd, Vector3.up) / 28f, -1f, 1f) : 0f;
            finalVehicle.SetInput(throttle, steer); row.vehicleThrottle = throttle;
        }

        private static void CheckFinalZoneVehicle()
        {
            if (!finalRequireVehicle) return;
            Check(finalZone.vehicleIncluded && finalZone.vehicleSetupRelocations == 1 &&
                finalZone.vehicleDistanceMetres >= 15f && finalZone.vehicleNetDistanceMetres >= 12f &&
                finalZone.vehicleMovingFrames >= 120 && finalZone.vehiclePeakSpeedMetres >= .8f &&
                finalZone.vehicleMovingCombatOverlapFrames >= 30 && !finalZone.vehicleStationary,
                "Final zone: real streamed native vehicle travels15m, moves120frames and overlaps grenades/gloo/100 rivals/90nativecapsules for30frames");
            finalZone.vehicleCoverage = "Required real authored streamed vehicle passed native WheelCollider travel and simultaneous combat gates. " +
                "One disclosed setup relocation; no car transform/velocity writes during the measured pass. This is crowd+driving load, not road traversal or player boarding QA.";
        }

        private static void CleanupFinalZoneVehicle(ref Exception failure)
        {
            if (!finalRequireVehicle) return;
            // Independent steps guarantee driver release and original body
            // restoration are attempted even if capture or another cleanup fails.
            FinalCleanupStep(() =>
            {
                if (!finalVehicleSaved) return;
                Require(finalVehicle != null && finalVehicleBody != null, "FINAL_ZONE_REQUIRED_VEHICLE_DESTROYED_BEFORE_RESTORE");
                var owner = finalVehicleDriverGetter(finalVehicle);
                Require(owner == null || owner == finalVehicleDriver, "FINAL_ZONE_VEHICLE_ACQUIRED_ANOTHER_OWNER");
                if (owner != null && owner == finalVehicleDriver)
                {
                    finalVehicle.SetInput(0f, 0f);
                    finalVehicle.ReleaseDriver(finalVehicleDriver);
                }
                Require(!finalVehicle.IsOccupied, "FINAL_ZONE_REQUIRED_VEHICLE_DRIVER_NOT_RELEASED");
                finalZone.vehicleDriverReleased = true;
            }, ref failure);
            FinalCleanupStep(() =>
            {
                if (!finalVehicleSaved) return;
                Require(finalVehicle != null && finalVehicleBody != null, "FINAL_ZONE_REQUIRED_VEHICLE_BODY_RESTORE_MISSING");
                Require(!finalVehicle.IsOccupied, "FINAL_ZONE_BODY_RESTORE_MUST_NOT_MOVE_ANOTHER_DRIVER");
                finalVehicleBody.isKinematic = finalVehicleSavedKinematic;
                finalVehicleBody.position = finalVehicleSavedPosition; finalVehicleBody.rotation = finalVehicleSavedRotation;
                if (!finalVehicleSavedKinematic)
                {
                    finalVehicleBody.linearVelocity = finalVehicleSavedVelocity;
                    finalVehicleBody.angularVelocity = finalVehicleSavedAngularVelocity;
                }
                Physics.SyncTransforms();
                finalZone.vehicleBodyRestored = (finalVehicleBody.position - finalVehicleSavedPosition).sqrMagnitude < .0001f &&
                    Quaternion.Angle(finalVehicleBody.rotation, finalVehicleSavedRotation) < .01f &&
                    finalVehicleBody.isKinematic == finalVehicleSavedKinematic &&
                    (finalVehicleBody.linearVelocity - finalVehicleSavedVelocity).sqrMagnitude < .0001f &&
                    (finalVehicleBody.angularVelocity - finalVehicleSavedAngularVelocity).sqrMagnitude < .0001f;
                if (finalVehicleSavedSleeping) finalVehicleBody.Sleep();
                Require(finalZone.vehicleBodyRestored, "FINAL_ZONE_REQUIRED_VEHICLE_BODY_RESTORE_FAILED");
            }, ref failure);
            FinalCleanupStep(() =>
            {
                if (!finalVehicleSaved) return;
                Require(finalVehicle != null, "FINAL_ZONE_REQUIRED_VEHICLE_MOTOR_RESTORE_MISSING");
                Require(!finalVehicle.IsOccupied, "FINAL_ZONE_MOTOR_RESTORE_MUST_NOT_OVERRIDE_ANOTHER_DRIVER");
                for (int i = 0; i < finalVehicleSavedFields.Length; i++)
                {
                    object value = finalVehicleSavedFields[i];
                    if (value is Array savedArray)
                    {
                        var currentArray = Read(finalVehicle, FinalVehicleRestoreFields[i]) as Array;
                        Require(currentArray != null && currentArray.Rank == 1 && savedArray.Rank == 1 &&
                            currentArray.Length == savedArray.Length, "FINAL_ZONE_VEHICLE_RESTORE_ARRAY_SHAPE_CHANGED");
                        // Preserve field identity, including any readonly array.
                        Array.Copy(savedArray, currentArray, savedArray.Length);
                    }
                    else Set(finalVehicle, FinalVehicleRestoreFields[i], value);
                }
                finalVehicle.RestoreStreamedDamage(finalVehicleSavedDamage);
                finalZone.vehicleMotorRestored = !finalVehicle.IsOccupied && Mathf.Abs(finalVehicle.Damage01 - finalVehicleSavedDamage) < .0001f;
                for (int i = 0; i < finalVehicleSavedFields.Length; i++)
                {
                    object saved = finalVehicleSavedFields[i], current = Read(finalVehicle, FinalVehicleRestoreFields[i]);
                    if (saved is Array savedArray && current is Array currentArray)
                    {
                        for (int element = 0; element < savedArray.Length; element++)
                            finalZone.vehicleMotorRestored &= object.Equals(savedArray.GetValue(element), currentArray.GetValue(element));
                    }
                    else finalZone.vehicleMotorRestored &= object.Equals(current, saved);
                }
                Require(finalZone.vehicleMotorRestored, "FINAL_ZONE_REQUIRED_VEHICLE_MOTOR_RESTORE_FAILED");
            }, ref failure);
            FinalCleanupStep(() =>
            {
                if (!finalVehicleSaved) return;
                Require(finalVehicle != null && !finalVehicle.IsOccupied,
                    "FINAL_ZONE_WHEEL_RESTORE_MUST_NOT_OVERRIDE_ANOTHER_DRIVER");
                var currentWheels = (WheelCollider[])Read(finalVehicle, "wheels");
                Require(currentWheels.Length == finalVehicleSavedWheels.Length, "FINAL_ZONE_WHEEL_RIG_CHANGED_DURING_CAPTURE");
                finalZone.vehicleWheelActuatorsRestored = true;
                for (int i = 0; i < finalVehicleSavedWheels.Length; i++)
                {
                    WheelCollider wheel = finalVehicleSavedWheels[i];
                    Require(wheel != null && currentWheels[i] == wheel, "FINAL_ZONE_NATIVE_WHEEL_REPLACED_BEFORE_RESTORE");
                    wheel.motorTorque = finalVehicleSavedWheelActuators[i * 3];
                    wheel.brakeTorque = finalVehicleSavedWheelActuators[i * 3 + 1];
                    wheel.steerAngle = finalVehicleSavedWheelActuators[i * 3 + 2];
                    finalZone.vehicleWheelActuatorsRestored &=
                        Mathf.Abs(wheel.motorTorque - finalVehicleSavedWheelActuators[i * 3]) < .0001f &&
                        Mathf.Abs(wheel.brakeTorque - finalVehicleSavedWheelActuators[i * 3 + 1]) < .0001f &&
                        Mathf.Abs(wheel.steerAngle - finalVehicleSavedWheelActuators[i * 3 + 2]) < .0001f;
                }
                Require(finalZone.vehicleWheelActuatorsRestored, "FINAL_ZONE_NATIVE_WHEEL_ACTUATOR_RESTORE_FAILED");
            }, ref failure);
            FinalCleanupStep(() =>
            {
                if (finalVehicleToken == null) return;
                int grass = Shader.PropertyToID("_AarisGrassInteractor");
                Vector4 previousGrass = Shader.GetGlobalVector(grass);
                try { finalVehicleToken.SetActive(false); Object.Destroy(finalVehicleToken); }
                finally { Shader.SetGlobalVector(grass, previousGrass); }
                finalVehicleToken = null; finalVehicleDriver = null;
            }, ref failure);
        }
    }
}
#endif
