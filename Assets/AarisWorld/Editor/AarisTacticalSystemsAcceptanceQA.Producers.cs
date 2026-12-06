#if UNITY_EDITOR
using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Phase 16 follows native movement and precedes compound pickups.
    // Every cue comes from a production producer. Reflection reads evidence or
    // prepares/restores the isolated rival fixture; it never invokes Update,
    // LateUpdate, UpdateRivalContact, RivalFootstep or PublishSound.
    public static partial class AarisTacticalSystemsAcceptanceQA
    {
        [Serializable]
        private struct ProducerVehicleSnapshot
        {
            public int frame, step, cadenceTurns, driverId, awarenessOwnerId, vehicleId, groundedWheels;
            public float time, speed, peakSpeed, producerDeadline, movedMetres, listenerMetres, timeScale;
            public bool deadlineAdvanced, active, kinematic, sleeping, occupied, localDriver, healthDead, finished, canEngage, awarenessVisible;
            public int liveQueueCount, matchingRawSlots;
            public float latestRawExpiry;
            public Vector3 vehiclePosition, listenerPosition, velocity, rawCuePosition;
        }

        [Serializable]
        private sealed class ProducerVehicleDiagnostic
        {
            public string sourceCommit, unity, scope;
            public int recordedSnapshots, nextSlot, finalStep;
            public ProducerVehicleSnapshot[] snapshots;
        }

        private static ProducerVehicleSnapshot[] producerSnapshots;
        private static int producerSnapshotCount;
        private static GameObject producerShotActor, producerVehicleObject;
        private static AarisVehicleMotor producerVehicle;
        private static Rigidbody producerBody;
        private static AarisVehicleSession producerSession;
        private static AarisTacticalSoundEvent[] producerEvents;
        private static int producerStep, producerFrames, producerCadences;
        private static float producerStarted, producerStepAt, producerQuietAt;
        private static float producerClock, producerMovingAt, producerPeakSpeed;
        private static Vector3 producerVehicleStart, producerRivalStart;
        private static Vector3 producerRivalSavedPosition;
        private static Quaternion producerRivalSavedRotation;
        private static bool producerOwnsDriver, producerRivalSaved;
        private static bool producerSavedVirtual, producerSavedDormant, producerSavedReceiver;
        private static byte producerSavedKind;
        private static float producerSavedUntil;
        private static Vector3 producerSavedWaypoint;
        private static object[] producerRivalValues;
        private static readonly string[] ProducerRivalFields = {
            "horizontalVelocity", "verticalSpeed", "target", "targetHealth", "engagedOpponent",
            "canSee", "recentRivalAttackerUntil", "coverUntil", "healingUntil", "lastThreatAt", "nextThink",
            "nextSupplyLootAt", "nextLootAt", "nextFarSimulation", "lastSimulationTime", "lastMovementTime",
            "virtualMotionActive", "architecturalRoute", "pendingWindowVault", "nextArchitecturalRouteAt",
            "escapeUntil", "measureProgressAt", "aimHoldUntil", "nextAimHoldAt"
        };

        private static bool ProducerEvent(AarisTacticalSoundKind kind, int source,
            out AarisTacticalSoundEvent latest)
        {
            latest = default;
            for (int i = 0; i < producerEvents.Length; i++)
            {
                AarisTacticalSoundEvent item = producerEvents[i];
                if (item.Kind == kind && item.SourceId == source && item.ExpiresAt > Time.time &&
                    item.ExpiresAt > latest.ExpiresAt) latest = item;
            }
            return latest.ExpiresAt > Time.time;
        }

        private static void BeginSoundProducerIntegration()
        {
            Require(fixture != null && awareness != null && motor != null && health != null && !health.IsDead,
                "SOUND_PRODUCER_FIXTURE_NOT_READY");
            Require(motor.GetComponent<AarisAudioDirector>() != null &&
                motor.GetComponent<AarisAudioDirector>().isActiveAndEnabled, "SOUND_PRODUCER_AUDIO_NOT_ACTIVE");
            // Allocated once in this post-profile fixture. The production
            // producer, impulse, braking, cadence and acceptance thresholds
            // remain unchanged; this buffer preserves a failing native trace.
            producerSnapshots = new ProducerVehicleSnapshot[32];
            producerSnapshotCount = 0;
            producerEvents = (AarisTacticalSoundEvent[])Read(Read(awareness, "sounds"), "entries");
            producerSession = motor.GetComponent<AarisVehicleSession>();
            Require(producerSession != null && producerSession.isActiveAndEnabled && !producerSession.IsDriving,
                "SOUND_PRODUCER_LOCAL_SESSION_NOT_AVAILABLE");
            producerShotActor = new GameObject("QA real gun audio producer identity");
            producerShotActor.transform.SetParent(fixture.transform, false);
            int shotId = producerShotActor.GetInstanceID();
            Vector3 near = motor.transform.position + Vector3.right * 10f + Vector3.up;
            string category = inventory.Current.Spec.category, gun = inventory.Current.Spec.id;
            // A nonlocal source identity makes this an actual isPlayerShot
            // producer guard test; the queue's local-actor-ID filter cannot pass it.
            AarisAudioDirector.GunShot(category, gun, near, true, shotId);
            Check(!ProducerEvent(AarisTacticalSoundKind.Gunfire, shotId, out _),
                "Real local GunShot producer does not create an enemy sound cue");
            AarisAudioDirector.GunShot(category, gun, near, false, shotId);
            Check(ProducerEvent(AarisTacticalSoundKind.Gunfire, shotId, out var accepted) &&
                (accepted.Position - near).sqrMagnitude < .001f,
                "Real enemy GunShot producer forwards its actual origin to awareness");
            Vector3 far = motor.transform.position + Vector3.right * 121f;
            AarisAudioDirector.GunShot(category, gun, far, false, shotId);
            Check(ProducerEvent(AarisTacticalSoundKind.Gunfire, shotId, out var afterFar) &&
                afterFar.Position == accepted.Position && afterFar.ExpiresAt == accepted.ExpiresAt,
                "Out-of-range real GunShot does not replace the last audible cue");

            producerVehicleObject = new GameObject("QA native vehicle sound producer", typeof(Rigidbody));
            producerVehicleObject.transform.SetParent(fixture.transform, true);
            producerVehicleObject.transform.SetPositionAndRotation(
                movementOrigin + new Vector3(-18f, .75f, 8f), Quaternion.identity);
            producerVehicle = producerVehicleObject.AddComponent<AarisVehicleMotor>();
            producerVehicle.Configure("qa_sound_producer", 20f, 1250f);
            producerBody = producerVehicleObject.GetComponent<Rigidbody>();
            Check(producerVehicleObject.GetComponentsInChildren<WheelCollider>().Length == 4,
                "Vehicle sound fixture uses the configured four-wheel native motor");
            Physics.SyncTransforms();
            producerStarted = Time.time;
            producerStep = 0;
            BeginProducerStep();
            phaseStarted = Time.time;
            phase = 16;
        }

        private static void BeginProducerStep()
        {
            producerStepAt = Time.time;
            producerQuietAt = producerMovingAt = -1f;
            producerFrames = producerCadences = 0;
            producerClock = producerVehicle != null ? (float)Read(producerVehicle, "nextAwarenessSoundAt") : 0f;
            producerPeakSpeed = 0f;
            CaptureProducerVehicleSnapshot(false);
        }

        private static void SoundProducerIntegration()
        {
            Require(Time.time - producerStarted < 40f, "SOUND_PRODUCER_INTEGRATION_TIMEOUT");
            producerFrames++;
            if (producerVehicle != null)
            {
                float clock = (float)Read(producerVehicle, "nextAwarenessSoundAt");
                bool advanced = clock != producerClock;
                if (advanced) { producerClock = clock; producerCadences++; }
                producerPeakSpeed = Mathf.Max(producerPeakSpeed, producerVehicle.TotalSpeedMetresPerSecond);
                if (advanced) CaptureProducerVehicleSnapshot(true);
            }
            if (producerStep == 0)
            {
                Require(Time.time - producerStepAt < 8f, "VEHICLE_FIXTURE_DID_NOT_SETTLE_ON_REAL_WHEELS");
                if (!producerVehicle.IsSafeToExit) return;
                producerStep = 1; BeginProducerStep();
            }
            else if (producerStep == 1 || producerStep == 3)
            {
                Require(Time.time - producerStepAt < 10f, "VEHICLE_FIXTURE_PARKING_BRAKE_DID_NOT_STOP_BODY");
                if (!producerVehicle.IsSafeToExit || producerVehicle.TotalSpeedMetresPerSecond > .20f)
                { producerQuietAt = -1f; return; }
                if (producerQuietAt < 0f) producerQuietAt = Time.time;
                // Real .8s event TTL plus at least three .3s producer turns.
                if (Time.time - producerQuietAt < 1.25f || producerCadences < 3) return;
                Check(!ProducerEvent(AarisTacticalSoundKind.Vehicle, producerVehicleObject.GetInstanceID(), out _),
                    producerStep == 1 ? "Settled parked native car produces no vehicle radar cue" :
                    "Rolling car cue expires after its real parking brake stops it");
                if (producerStep == 1)
                {
                    producerVehicleStart = producerBody.position;
                    // One external collision-like impulse establishes rolling
                    // physics. Production FixedUpdate remains in charge of braking.
                    producerBody.AddForce(Vector3.forward * 10f, ForceMode.VelocityChange);
                    producerStep = 2; BeginProducerStep();
                }
                else
                {
                    Check(producerVehicle.TryTakeDriver(producerSession),
                        "Native motor accepts the active local player through its driver ownership API");
                    producerOwnsDriver = true;
                    producerVehicleStart = producerBody.position;
                    producerVehicle.SetInput(1f, 0f);
                    producerStep = 4; BeginProducerStep();
                }
            }
            else if (producerStep == 2)
            {
                Require(Time.time - producerStepAt < 4f, "ROLLING_NATIVE_VEHICLE_DID_NOT_EMIT_SOUND");
                if (!ProducerEvent(AarisTacticalSoundKind.Vehicle, producerVehicleObject.GetInstanceID(), out var cue) ||
                    producerFrames < 2) return;
                Check(producerFrames >= 2 && producerCadences > 0 && producerPeakSpeed > 2f &&
                    (producerBody.position - producerVehicleStart).sqrMagnitude > .04f &&
                    Vector3.Distance(cue.Position, producerBody.position) < 5f,
                    "Real driverless Rigidbody motion emits Vehicle through natural LateUpdate",
                    "frames=" + producerFrames + " cadenceTurns=" + producerCadences + " peakMps=" + producerPeakSpeed);
                producerStep = 3; BeginProducerStep();
            }
            else if (producerStep == 4)
            {
                Require(Time.time - producerStepAt < 10f, "LOCAL_NATIVE_VEHICLE_DID_NOT_REACH_AUDIBLE_SPEED");
                Require(!ProducerEvent(AarisTacticalSoundKind.Vehicle, producerVehicleObject.GetInstanceID(), out _),
                    "LOCAL_DRIVER_LEAKED_ENEMY_VEHICLE_CUE");
                if (producerVehicle.TotalSpeedMetresPerSecond <= 2f)
                { producerMovingAt = -1f; producerCadences = 0; return; }
                if (producerMovingAt < 0f) { producerMovingAt = Time.time; producerCadences = 0; }
                if (Time.time - producerMovingAt < .70f || producerCadences < 2) return;
                Check(Vector3.Distance(producerBody.position, producerVehicleStart) > .75f,
                    "Actual WheelCollider-driven local car remains absent from enemy awareness while moving",
                    "audibleSpeedSeconds=" + (Time.time - producerMovingAt) + " cadenceTurns=" + producerCadences);
                DisposeProducerVehicle();
                BeginProducerRivalWalk();
                producerStep = 5; BeginProducerStep();
            }
            else if (producerStep == 5)
            {
                Require(supplyRival != null && !supplyRival.GetComponent<AarisOfflineHealth>().IsDead,
                    "SOUND_PRODUCER_RIVAL_DIED");
                Require(Time.time - producerStepAt < 8f, "ORDINARY_RIVAL_WALK_DID_NOT_EMIT_FOOTSTEP");
                if (!ProducerEvent(AarisTacticalSoundKind.Footstep, supplyRival.gameObject.GetInstanceID(), out var step)) return;
                // Ignore any surviving cue from the earlier cargo test. This
                // must be a fresh contact on the twenty-metre-high QA floor.
                if (Mathf.Abs(step.Position.y - movementOrigin.y) > .3f || step.ExpiresAt < producerStepAt + .8f ||
                    producerFrames < 3) return;
                var nativeCapsule = supplyRival.GetComponent<CharacterController>();
                Check(producerFrames >= 3 && nativeCapsule != null && nativeCapsule.enabled &&
                    nativeCapsule.isGrounded && !(bool)Read(supplyRival, "virtualBody") &&
                    Vector3.Distance(supplyRival.transform.position, producerRivalStart) >= .75f,
                    "Ordinary rival capsule movement reaches awareness through real grounded contact",
                    "frames=" + producerFrames + " metres=" + Vector3.Distance(supplyRival.transform.position, producerRivalStart));
                CleanupSoundProducerIntegration();
                BeginMedicalPoolAdmission();
            }
        }

        private static void BeginProducerRivalWalk()
        {
            Require(supplyRival != null && !supplyRival.GetComponent<AarisOfflineHealth>().IsDead &&
                !(bool)Read(supplyRival, "groundWindowVaultActive"), "SOUND_PRODUCER_RIVAL_NOT_IDLE_AND_ALIVE");
            producerRivalSavedPosition = supplyRival.transform.position;
            producerRivalSavedRotation = supplyRival.transform.rotation;
            producerSavedVirtual = (bool)Read(supplyRival, "virtualBody");
            producerSavedDormant = (bool)Read(supplyRival, "centrallyDormant");
            var body = supplyRival.GetComponent<CharacterController>();
            producerSavedReceiver = body != null && body.enabled;
            producerRivalValues = new object[ProducerRivalFields.Length];
            for (int i = 0; i < ProducerRivalFields.Length; i++) producerRivalValues[i] = Read(supplyRival, ProducerRivalFields[i]);
            var kinds = (byte[])Read(director, "strategicKinds");
            var until = (float[])Read(director, "strategicUntil");
            var waypoints = (Vector3[])Read(director, "strategicWaypoints");
            producerSavedKind = kinds[supplyRivalSlot]; producerSavedUntil = until[supplyRivalSlot];
            producerSavedWaypoint = waypoints[supplyRivalSlot];
            producerRivalSaved = true;
            if (body != null) body.enabled = false;
            producerRivalStart = movementOrigin + new Vector3(-10f, .08f, 8f);
            supplyRival.transform.SetPositionAndRotation(producerRivalStart, Quaternion.LookRotation(Vector3.right));
            Set(supplyRival, "horizontalVelocity", Vector3.zero); Set(supplyRival, "verticalSpeed", -1f);
            Set(supplyRival, "target", null); Set(supplyRival, "targetHealth", null); Set(supplyRival, "engagedOpponent", null);
            Set(supplyRival, "canSee", false); Set(supplyRival, "recentRivalAttackerUntil", 0f);
            Set(supplyRival, "coverUntil", 0f); Set(supplyRival, "healingUntil", 0f);
            Set(supplyRival, "lastThreatAt", Time.time + 12f);
            Set(supplyRival, "nextThink", Time.time + 12f); Set(supplyRival, "nextSupplyLootAt", Time.time + 12f);
            Set(supplyRival, "nextLootAt", Time.time + 12f); Set(supplyRival, "nextFarSimulation", Time.time);
            Set(supplyRival, "lastSimulationTime", Time.time); Set(supplyRival, "lastMovementTime", Time.time);
            Set(supplyRival, "virtualMotionActive", false); Set(supplyRival, "architecturalRoute", null);
            Set(supplyRival, "pendingWindowVault", null); Set(supplyRival, "nextArchitecturalRouteAt", Time.time + 12f);
            Set(supplyRival, "escapeUntil", 0f); Set(supplyRival, "measureProgressAt", 0f);
            Set(supplyRival, "aimHoldUntil", 0f); Set(supplyRival, "nextAimHoldAt", Time.time + 12f);
            kinds[supplyRivalSlot] = 2; until[supplyRivalSlot] = Time.time + 12f;
            waypoints[supplyRivalSlot] = producerRivalStart + Vector3.right * 14f;
            Call(supplyRival, "ForceDormantProximityProbe");
            Call(supplyRival, "SetCentralDormancy", false);
            Call(director, "TrackRivalPosition", supplyRivalSlot, supplyRival, producerRivalStart);
            Physics.SyncTransforms();
            // Natural Update restores physical LOD, moves its capsule and calls
            // UpdateRivalContact. No movement/contact producer is called by QA.
        }

        private static void CaptureProducerVehicleSnapshot(bool deadlineAdvanced)
        {
            if (producerSnapshots == null || producerVehicle == null || producerBody == null || motor == null) return;
            var owner = Read(typeof(AarisTacticalAwareness), "instance") as AarisTacticalAwareness;
            var driver = Read(producerVehicle, "driver") as AarisVehicleSession;
            var result = motor.GetComponent<AarisOfflineMatchEnd>();
            var wheels = (WheelCollider[])Read(producerVehicle, "wheels");
            var snapshot = new ProducerVehicleSnapshot
            {
                frame = Time.frameCount, step = producerStep, cadenceTurns = producerCadences,
                driverId = driver != null ? driver.gameObject.GetInstanceID() : 0,
                awarenessOwnerId = owner != null ? owner.gameObject.GetInstanceID() : 0,
                vehicleId = producerVehicleObject.GetInstanceID(), time = Time.time,
                speed = producerVehicle.TotalSpeedMetresPerSecond, peakSpeed = producerPeakSpeed,
                producerDeadline = (float)Read(producerVehicle, "nextAwarenessSoundAt"),
                movedMetres = Vector3.Distance(producerBody.position, producerVehicleStart),
                listenerMetres = Vector3.Distance(producerBody.position, motor.transform.position),
                timeScale = Time.timeScale, deadlineAdvanced = deadlineAdvanced,
                active = producerVehicle.isActiveAndEnabled, kinematic = producerBody.isKinematic,
                sleeping = producerBody.IsSleeping(), occupied = producerVehicle.IsOccupied,
                localDriver = driver != null && owner != null && driver.gameObject == owner.gameObject,
                healthDead = health == null || health.IsDead, finished = result != null && result.IsFinished,
                canEngage = director != null && (bool)Read(director, "CanEngage"),
                awarenessVisible = AarisTacticalAwareness.IsVisible,
                liveQueueCount = AarisTacticalAwareness.LiveSoundCount,
                vehiclePosition = producerBody.position, listenerPosition = motor.transform.position,
                velocity = producerBody.linearVelocity
            };
            for (int i = 0; i < wheels.Length; i++)
                if (wheels[i] != null && wheels[i].isGrounded) snapshot.groundedWheels++;
            if (producerEvents != null)
                for (int i = 0; i < producerEvents.Length; i++)
                {
                    AarisTacticalSoundEvent cue = producerEvents[i];
                    if (cue.Kind != AarisTacticalSoundKind.Vehicle || cue.SourceId != snapshot.vehicleId) continue;
                    snapshot.matchingRawSlots++;
                    if (cue.ExpiresAt <= snapshot.latestRawExpiry) continue;
                    snapshot.latestRawExpiry = cue.ExpiresAt; snapshot.rawCuePosition = cue.Position;
                }
            producerSnapshots[producerSnapshotCount % producerSnapshots.Length] = snapshot;
            producerSnapshotCount++;
        }

        private static void RetainProducerVehicleDiagnostics()
        {
            if (producerSnapshots == null || producerSnapshotCount == 0) return;
            CaptureProducerVehicleSnapshot(false);
            var evidence = new ProducerVehicleDiagnostic
            {
                sourceCommit = Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_COMMIT") ?? "unrecorded",
                unity = Application.unityVersion,
                scope = "Post-profile native fixture only. Fixed32-slot ring observes natural vehicle LateUpdate deadline changes; " +
                    "the original single10m/s impulse, full production parking brake, thresholds and assertions are unchanged. " +
                    "The sampled body speed follows the native frame and is not instrumentation inside the production producer.",
                recordedSnapshots = producerSnapshotCount, nextSlot = producerSnapshotCount % producerSnapshots.Length,
                finalStep = producerStep, snapshots = producerSnapshots
            };
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "producer-vehicle-diagnostic.json"),
                JsonUtility.ToJson(evidence, true));
        }

        private static void DisposeProducerVehicle()
        {
            RetainProducerVehicleDiagnostics();
            if (producerVehicle != null)
            {
                producerVehicle.SetInput(0f, 0f);
                if (producerOwnsDriver) producerVehicle.ReleaseDriver(producerSession);
            }
            producerOwnsDriver = false;
            if (producerVehicleObject != null)
            { producerVehicleObject.SetActive(false); Object.Destroy(producerVehicleObject); }
            producerVehicleObject = null; producerVehicle = null; producerBody = null;
        }

        private static void CleanupSoundProducerIntegration()
        {
            try
            {
                if (producerRivalSaved && supplyRival != null)
                {
                    var body = supplyRival.GetComponent<CharacterController>();
                    if (body != null) body.enabled = false;
                    supplyRival.transform.SetPositionAndRotation(producerRivalSavedPosition, producerRivalSavedRotation);
                    Call(supplyRival, "SetSimulationBody", producerSavedVirtual);
                    for (int i = 0; i < ProducerRivalFields.Length; i++) Set(supplyRival, ProducerRivalFields[i], producerRivalValues[i]);
                    ((byte[])Read(director, "strategicKinds"))[supplyRivalSlot] = producerSavedKind;
                    ((float[])Read(director, "strategicUntil"))[supplyRivalSlot] = producerSavedUntil;
                    ((Vector3[])Read(director, "strategicWaypoints"))[supplyRivalSlot] = producerSavedWaypoint;
                    Call(supplyRival, "SetNativeReceiverEnabled", producerSavedReceiver);
                    Call(supplyRival, "SetCentralDormancy", producerSavedDormant);
                    Call(director, "TrackRivalPosition", supplyRivalSlot, supplyRival, producerRivalSavedPosition);
                    Call(supplyRival, "ForceDormantProximityProbe");
                    Physics.SyncTransforms();
                }
                producerRivalSaved = false; producerRivalValues = null;
            }
            finally
            {
                DisposeProducerVehicle();
                if (producerShotActor != null) Object.Destroy(producerShotActor);
                producerShotActor = null; producerEvents = null; producerSession = null;
            }
        }
    }
}
#endif
