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
            public int frame, step, cadenceTurns, audibleCadenceTurns, driverId, awarenessOwnerId, vehicleId, groundedWheels;
            public float time, speed, peakSpeed, throttleInput, producerDeadline, movedMetres, listenerMetres, timeScale;
            public bool deadlineAdvanced, active, kinematic, sleeping, occupied, localDriver, nonlocalTokenDriver, healthDead, finished, canEngage, awarenessVisible;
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
        private static GameObject producerShotActor, producerVehicleObject, producerDriverToken;
        private static AarisVehicleMotor producerVehicle;
        private static Rigidbody producerBody;
        private static AarisVehicleSession producerSession, producerNonlocalSession, producerDriverOwner;
        private static AarisTacticalSoundEvent[] producerEvents;
        private static int producerStep, producerFrames, producerCadences, producerAudibleCadences;
        private static float producerStarted, producerStepAt, producerQuietAt;
        private static float producerClock, producerMovingAt, producerPeakSpeed, producerCueExpiry;
        private static Vector3 producerVehicleStart, producerRivalStart;
        private static Vector3 producerRivalSavedPosition;
        private static Quaternion producerRivalSavedRotation;
        private static bool producerRivalSaved;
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
            // Allocated once in this post-profile fixture. Real WheelCollider
            // acceleration uses public motor ownership/input; all production
            // braking, sound cadence and audibility thresholds stay unchanged.
            // This buffer also preserves a failing native trace.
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
            producerVehicleStart = producerBody.position;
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
            producerFrames = producerCadences = producerAudibleCadences = 0;
            producerClock = producerVehicle != null ? (float)Read(producerVehicle, "nextAwarenessSoundAt") : 0f;
            producerPeakSpeed = 0f;
            producerCueExpiry = 0f;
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
                    "Nonlocal moving car cue expires after public driver release and real parking-brake stop");
                if (producerStep == 1)
                {
                    // This token deliberately has no configured player, world
                    // or camera. Its Update therefore cannot overwrite the
                    // public motor input or take ownership of the local player.
                    // This tests motor ownership and sound, not an NPC driver AI.
                    producerDriverToken = new GameObject("QA nonlocal motor ownership token");
                    producerDriverToken.transform.SetParent(fixture.transform, false);
                    producerNonlocalSession = producerDriverToken.AddComponent<AarisVehicleSession>();
                    Require(producerNonlocalSession.isActiveAndEnabled &&
                        producerNonlocalSession.gameObject != motor.gameObject &&
                        Read(producerNonlocalSession, "world") == null &&
                        Read(producerNonlocalSession, "footMotor") == null,
                        "NONLOCAL_MOTOR_TOKEN_MUST_NOT_BIND_PLAYER_OR_WORLD");
                    bool acceptedDriver = producerVehicle.TryTakeDriver(producerNonlocalSession);
                    if (acceptedDriver) producerDriverOwner = producerNonlocalSession;
                    Check(acceptedDriver,
                        "Native motor accepts a distinct active nonlocal ownership token through its public API");
                    producerVehicleStart = producerBody.position;
                    producerVehicle.SetInput(1f, 0f);
                    producerStep = 2; BeginProducerStep();
                }
                else
                {
                    bool acceptedDriver = producerVehicle.TryTakeDriver(producerSession);
                    if (acceptedDriver) producerDriverOwner = producerSession;
                    Check(acceptedDriver,
                        "Native motor accepts the active local player through its driver ownership API");
                    producerVehicleStart = producerBody.position;
                    producerVehicle.SetInput(1f, 0f);
                    producerStep = 4; BeginProducerStep();
                }
            }
            else if (producerStep == 2)
            {
                Require(Time.time - producerStepAt < 10f, "NONLOCAL_WHEEL_DRIVEN_VEHICLE_DID_NOT_EMIT_SOUND");
                Require(producerVehicle.IsOccupied &&
                    ReferenceEquals(Read(producerVehicle, "driver"), producerNonlocalSession) &&
                    producerVehicle.ThrottleInput > .9f,
                    "NONLOCAL_TOKEN_LOST_PUBLIC_MOTOR_OWNERSHIP_OR_THROTTLE");
                if (producerVehicle.TotalSpeedMetresPerSecond <= 2f)
                {
                    producerMovingAt = -1f;
                    producerCadences = producerAudibleCadences = 0;
                    producerCueExpiry = 0f;
                    return;
                }
                if (producerMovingAt < 0f)
                {
                    producerMovingAt = Time.time;
                    producerCadences = producerAudibleCadences = 0;
                    producerCueExpiry = 0f;
                }
                bool audible = ProducerEvent(AarisTacticalSoundKind.Vehicle,
                    producerVehicleObject.GetInstanceID(), out var cue);
                // Distinct expiry extensions prove actual publication on at
                // least two natural producer turns, rather than rereading one cue.
                if (audible && cue.ExpiresAt > producerCueExpiry)
                {
                    producerCueExpiry = cue.ExpiresAt;
                    producerAudibleCadences++;
                }
                if (Time.time - producerMovingAt < .70f || producerCadences < 2 ||
                    producerAudibleCadences < 2 || !audible) return;
                int groundedWheels = 0;
                foreach (var wheel in (WheelCollider[])Read(producerVehicle, "wheels"))
                    if (wheel != null && wheel.isGrounded) groundedWheels++;
                Check(producerFrames >= 3 && producerPeakSpeed > 2f && groundedWheels >= 2 &&
                    producerVehicle.SpeedMetresPerSecond > 2f &&
                    Vector3.ProjectOnPlane(producerBody.position - producerVehicleStart, Vector3.up).magnitude > .75f &&
                    Vector3.Distance(cue.Position, producerBody.position) < 5f,
                    "Real nonlocal-owned WheelCollider acceleration publishes Vehicle on two natural sound cadences",
                    "audibleSpeedSeconds=" + (Time.time - producerMovingAt) + " cadenceTurns=" + producerCadences +
                    " cueRefreshes=" + producerAudibleCadences + " peakMps=" + producerPeakSpeed);
                producerVehicle.ReleaseDriver(producerNonlocalSession);
                producerDriverOwner = null;
                Check(!producerVehicle.IsOccupied && producerVehicle.ThrottleInput == 0f,
                    "Public release removes nonlocal motor ownership and restores production parking brakes");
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

        private static bool ProducerRivalEligible(Component candidate, int slot,
            Array registeredRivals, bool[] populated, out string observation)
        {
            bool present = candidate != null;
            bool registered = present && slot >= 0 && slot < registeredRivals.Length &&
                slot < populated.Length && populated[slot] &&
                ReferenceEquals(registeredRivals.GetValue(slot), candidate) &&
                ReferenceEquals(Read(candidate, "owner"), director) &&
                (int)Read(candidate, "spatialSlot") == slot;
            var receiver = present ? candidate.GetComponent<AarisOfflineHealth>() : null;
            bool alive = receiver != null && !receiver.IsDead && receiver.CurrentHealth > 0f &&
                (bool)Read(candidate, "IsAlive");
            bool vaulting = present && (bool)Read(candidate, "groundWindowVaultActive");
            bool dormant = present && (bool)Read(candidate, "centrallyDormant");
            var behaviour = candidate as Behaviour;
            bool available = present && candidate.gameObject.activeInHierarchy &&
                behaviour != null && (behaviour.enabled || dormant);
            observation = "slot=" + slot + " actor=" + (present ? candidate.GetInstanceID() : 0) +
                " registered=" + registered + " health=" + (receiver != null) +
                " hp=" + (receiver != null ? receiver.CurrentHealth.ToString("R") : "unavailable") +
                " alive=" + alive + " vaulting=" + vaulting + " available=" + available +
                " dormant=" + dormant;
            return registered && alive && !vaulting && available;
        }

        private static void SelectProducerRivalAtPointOfUse()
        {
            // The cargo actor has continued ordinary combat since arrival. Do
            // not resurrect it or cancel a real vault to satisfy this later,
            // independent contact fixture. Revalidate current registration and
            // health, retaining that actor when it is still eligible.
            var registeredRivals = (Array)Read(director, "rivals");
            var populated = (bool[])Read(director, "populatedSlots");
            bool retained = ProducerRivalEligible(supplyRival, supplyRivalSlot,
                registeredRivals, populated, out string previous);
            string selected = previous;
            if (!retained)
            {
                supplyRival = null;
                supplyRivalSlot = -1;
                for (int slot = 0; slot < registeredRivals.Length; slot++)
                {
                    var candidate = registeredRivals.GetValue(slot) as Component;
                    if (!ProducerRivalEligible(candidate, slot, registeredRivals, populated, out string current)) continue;
                    supplyRival = candidate;
                    supplyRivalSlot = slot;
                    selected = current;
                    break;
                }
            }
            Check(supplyRival != null,
                "Sound producer uses a currently living nonvaulting registered rival",
                "previous: " + previous + "; retained=" + retained + "; selected: " +
                (supplyRival != null ? selected : "none among " + registeredRivals.Length + " registered slots"));
        }

        private static void BeginProducerRivalWalk()
        {
            SelectProducerRivalAtPointOfUse();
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
                audibleCadenceTurns = producerAudibleCadences,
                driverId = driver != null ? driver.gameObject.GetInstanceID() : 0,
                awarenessOwnerId = owner != null ? owner.gameObject.GetInstanceID() : 0,
                vehicleId = producerVehicleObject.GetInstanceID(), time = Time.time,
                speed = producerVehicle.TotalSpeedMetresPerSecond, peakSpeed = producerPeakSpeed,
                throttleInput = producerVehicle.ThrottleInput,
                producerDeadline = (float)Read(producerVehicle, "nextAwarenessSoundAt"),
                movedMetres = Vector3.Distance(producerBody.position, producerVehicleStart),
                listenerMetres = Vector3.Distance(producerBody.position, motor.transform.position),
                timeScale = Time.timeScale, deadlineAdvanced = deadlineAdvanced,
                active = producerVehicle.isActiveAndEnabled, kinematic = producerBody.isKinematic,
                sleeping = producerBody.IsSleeping(), occupied = producerVehicle.IsOccupied,
                localDriver = driver != null && owner != null && driver.gameObject == owner.gameObject,
                nonlocalTokenDriver = driver != null && driver == producerNonlocalSession,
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
                scope = "Post-profile motor-ownership fixture, not NPC driving AI. An active unconfigured nonlocal session token " +
                    "uses public TryTakeDriver/SetInput/ReleaseDriver; actual four-wheel acceleration must exceed 2m/s across " +
                    "two natural 0.3s producer cadences with distinct audible cue refreshes. Public release restores the full " +
                    "production parking brake; its stop and unchanged 0.8s cue TTL precede the real local-owner suppression test. " +
                    "Fixed 32-slot diagnostics observe natural vehicle LateUpdate deadline changes without changing the producer. " +
                    "The sampled body speed follows the native frame and is not instrumentation inside the production producer.",
                recordedSnapshots = producerSnapshotCount, nextSlot = producerSnapshotCount % producerSnapshots.Length,
                finalStep = producerStep, snapshots = producerSnapshots
            };
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "producer-vehicle-diagnostic.json"),
                JsonUtility.ToJson(evidence, true));
        }

        private static void DisposeProducerVehicle()
        {
            try
            {
                RetainProducerVehicleDiagnostics();
            }
            finally
            {
                AarisVehicleMotor vehicle = producerVehicle;
                AarisVehicleSession driverOwner = producerDriverOwner;
                GameObject vehicleObject = producerVehicleObject;
                producerVehicleObject = null; producerVehicle = null; producerBody = null;
                producerDriverOwner = null;
                try
                {
                    if (vehicle != null)
                    {
                        vehicle.SetInput(0f, 0f);
                        if (driverOwner != null) vehicle.ReleaseDriver(driverOwner);
                    }
                }
                finally
                {
                    try
                    {
                        if (vehicleObject != null)
                        { vehicleObject.SetActive(false); Object.Destroy(vehicleObject); }
                    }
                    finally { DisposeProducerDriverToken(); }
                }
            }
        }

        private static void DisposeProducerDriverToken()
        {
            GameObject token = producerDriverToken;
            producerDriverToken = null; producerNonlocalSession = null;
            if (token == null) return;
            // Session.OnDisable clears the shared grass interactor even for
            // an unconfigured token. Restore the real player's current global
            // value, without relying on its next movement to invalidate a cache.
            int grass = Shader.PropertyToID("_AarisGrassInteractor");
            Vector4 previousGrass = Shader.GetGlobalVector(grass);
            try
            {
                token.SetActive(false);
                Object.Destroy(token);
            }
            finally { Shader.SetGlobalVector(grass, previousGrass); }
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
