#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq.Expressions;
using System.Reflection;
using Unity.Profiling;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Optional, finite workload fixture. No scene/asset is saved and no production
    // AI, visibility, receiver admission, damage, fuse or cooldown is replaced.
    public static partial class AarisTacticalSystemsAcceptanceQA
    {
        private static bool FinalZoneOnly => Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_FINAL_ZONE") == "1";
        private const string FinalZoneErrorKey = Key + ".finalZoneObservedError";
        private const int FinalZoneFrameLimit = 3500;
        private const int FinalZoneGrenadeCount = 6;
        private const float FinalZoneSampleSeconds = 20f;

        [Serializable] private sealed class FinalZoneDistribution
        {
            public int count;
            public double mean, p50, p95, p99, maximum;
        }

        [Serializable] private sealed class FinalZoneThrow
        {
            public int targetActorId, grenadeId, targetRivalSlot, nativeLaunchFrame, damageEvents, rivalDamageEvents;
            public float launchAt, detonationObservedAt;
            public Vector3 origin, velocity, targetPositionAtLaunch, actualBlastOrigin;
        }

        [Serializable] private sealed class FinalZoneWallProbe
        {
            public int site, pose, frame, inventory;
            public bool deployment, canUse, aiming, nativeValid, centerSupported, footprintSupported, coverClear, insideCircle;
            public string outcome;
            public float yaw, pitch, centerHeight, supportSpread = -1f, openDistance;
            public Vector3 observer, camera, cameraForward, proposed;
        }

        [Serializable] private sealed class FinalZoneEvidence
        {
            public string result = "RUNNING", failure, sourceCommit, unity, graphicsAPI;
            public string scope = "Finite actual production-world Editor Play Mode fixture. The production final zone clock is advanced once; " +
                "100 genuinely spawned rivals are relocated once to production-validated clear ground inside its 65m circle. " +
                "Their existing one-time 1,000,000 HP fixture and a one-time observer durability fixture prevent attrition; there is no per-frame healing. " +
                "AI, native receiver/presentation admission, combat, movement, zone damage, grenade fuse/physics/LOS and gloo validation remain production code. " +
                "Six public Throw calls use disclosed ballistic fixture velocities toward different real nearby rivals; this tests real explosions, not inventory input. " +
                "Two gloo walls are created during setup; their native collision/damage lifetime overlaps capture, but their deployment cost is not in the combat distribution. " +
                "Normal presentation counters describe active roots/eligibility, not rendered pixels. Headless runs have no GPU rasterization. " +
                "An ordinarily streamed nearby world vehicle is optional and remains parked; no vehicle is fabricated and no driving-load claim is made.";
            public string measurement = "Per-frame Time.unscaledDeltaTime, whole-Editor Main Thread and GC Allocated In Frame recorders. " +
                "Fixed arrays and cached expression getters are prepared before capture. Native object-state polling and damage observers remain included in timings. " +
                "Optional AarisCpuFrameTrace separately attributes non-pacing PlayerLoop, waits and Editor work; raw frame intervals above20ms are not isolated CPU spikes. " +
                "Setup, admission/warmup and measured combat are separate CPU-trace phases. CSV/JSON/profile serialization occurs after capture stops. " +
                "This is not Android, IL2CPP, Adreno GPU, thermal or Android-only grenade-pool validation.";
            public Vector3 zoneCenter, observerPosition, vehiclePosition;
            public Vector3 initialObserverPosition, zoneTerrainBoundsMin, zoneTerrainBoundsMax;
            public float zoneTerrainHeight, zoneTerrainNormalY, oceanBoundsMinY, oceanBoundsMaxY;
            public bool zoneTerrainObserved, oceanBoundsObserved;
            public int wallObserverSitesTested;
            public FinalZoneWallProbe[] wallSetupProbes;
            public Vector3 vehicleAuthoredPosition, vehicleLaneStart, vehicleLaneEnd, vehicleCaptureStart, vehicleCaptureEnd;
            public string vehicleAuthoredPlanId;
            public bool vehicleRequired, vehicleDriverReleased, vehicleBodyRestored, vehicleMotorRestored, vehicleWheelActuatorsRestored;
            public int vehicleSetupRelocations, vehicleMovingFrames, vehicleMovingCombatOverlapFrames;
            public float vehicleDistanceMetres, vehicleNetDistanceMetres, vehicleMaximumStepMetres, vehiclePeakSpeedMetres;
            public float zoneRadius, matchElapsed, setupSeconds, warmupSeconds, measuredSeconds, observerOriginalMaximum;
            public int placedRivals, frames, minimumAlive = 100, minimumInside = 100, peakNativeCapsules, peakActiveBodies;
            public int peakDetailedRigs, peakDetailedRenderEligible, peakVirtualBodies, peakDormant, peakPressureReservations;
            public int grenadesLaunched, grenadesDetonated, grenadesRetired, explosionDamageEvents, explosionRivalDamageEvents, bulletDamageEvents;
            public int grenadeSpecificDamageEvents, grenadeSpecificRivalDamageEvents;
            public int rivalAttributedHits, observerRivalHits, wallOverlapFrames, grenadeWallCrowdOverlapFrames, vehicleOverlapFrames;
            public float explosionHealthLoss, grenadeSpecificHealthLoss, rivalAttributedHealthLoss;
            public bool vehicleIncluded, vehicleStationary = true, actualGraphics, cpuTraceRequested, stateRestored;
            public string vehicleCoverage = "Not observed yet", vehicleName;
            public int vehicleInstanceId, wallsDeployed;
            public FinalZoneDistribution frameMs, mainThreadMs, gcBytesPerFrame;
            public FinalZoneThrow[] throws;
        }

        private struct FinalZoneRow
        {
            public int frame, alive, inside, capsules, activeBodies, detailed, eligible, virtualBodies, dormant, pressure;
            public int activeWalls, liveGrenades, detonated, explosionEvents, bulletEvents, rivalHits, vehicleActive;
            public float elapsed, radius, vehicleSpeed, vehicleDistance, vehicleThrottle;
            public Vector3 vehiclePosition;
            public int vehicleMoving;
            public double frameMs, mainMs, gcBytes;
        }

        private sealed class FinalZoneActor
        {
            public Component actor;
            public AarisOfflineHealth health;
            public Vector3 position;
            public Quaternion rotation;
            public object[] motion;
        }

        private static FinalZoneEvidence finalZone;
        private static FinalZoneRow[] finalZoneRows;
        private static FinalZoneActor[] finalZoneActors;
        private static Vector3[] finalZonePoints;
        private static readonly List<AarisGlooWallHealth> finalZoneWalls = new List<AarisGlooWallHealth>(2);
        private static HashSet<int> finalZoneExistingWalls, finalZoneActorIds;
        private static AarisOfflineFragGrenade[] finalZoneGrenades;
        private static bool[] finalZoneDetonations;
        private static float[] finalZoneLaunchTimes;
        private static Func<Component, bool> finalVirtual, finalDormant, finalSuppressed, finalDetonated;
        private static Func<Component, GameObject> finalDetailed, finalFar;
        private static Func<Component, Vector3> finalHorizontalVelocity;
        private static Func<Component, CharacterController> finalCapsule;
        private static MethodInfo finalGround, finalSpawnClear, finalTrackPosition;
        private static FieldInfo[] finalMotionFields;
        private static readonly string[] FinalMotionNames = { "virtualMotionActive", "horizontalVelocity", "verticalSpeed", "virtualTravelSinceThink" };
        private static object[] finalGroundArgs;
        private static AarisVehicleWorld finalVehicleWorld;
        private static AarisVehicleMotor finalVehicle;
        private static byte[] finalStrategicKinds;
        private static float[] finalStrategicUntil;
        private static bool[] finalGrenadeTargets;
        private static ProfilerRecorder finalMain, finalGc;
        private static int finalStep, finalFrameCount, finalWarmupFrame, finalLastLaunchFrame, finalEligibleFrame;
        private static int finalSavedWallCount;
        private static float finalBegan, finalStepAt, finalMeasureAt, finalNextWallAttempt;
        private static float finalSavedClock, finalSavedHealthMaximum, finalSavedHealthCurrent, finalSavedWallDeadline;
        private static Vector3 finalSavedObserverPosition;
        private static Quaternion finalSavedObserverRotation;
        private static bool finalObserverSaved, finalClockSaved, finalSubscriptions, finalCapturing, finalStopped;
        private static double finalDeadline;
        private const int FinalWallObserverSites = 17, FinalWallPosesPerSite = 48;
        private static readonly List<FinalZoneWallProbe> finalWallProbes = new List<FinalZoneWallProbe>();
        private static readonly float[] finalWallPairYaw = new float[2], finalWallPairPitch = new float[2];
        private static readonly Vector3[] finalWallPairPoints = new Vector3[2];
        private static int finalWallSite, finalWallPose, finalWallPairCount, finalWallAimFrame;
        private static bool finalWallSiteReady, finalWallAimPending;
        private static float finalWallFootprintRadius, finalWallMinimumPairDistance, finalWallAimYaw, finalWallAimPitch;

        private static void ResetFinalZoneObservation()
        {
            if (!FinalZoneOnly) return;
            Require(!PresentationOnly, "FINAL_ZONE_AND_PRESENTATION_ONLY_ARE_SEPARATE_MODES");
            SessionState.EraseString(FinalZoneErrorKey);
        }

        private static void ObserveFinalZoneError(string message, string stack, LogType kind)
        {
            if (!FinalZoneOnly || !SessionState.GetBool(Key + ".running", false) ||
                (kind != LogType.Error && kind != LogType.Exception && kind != LogType.Assert)) return;
            if (string.IsNullOrEmpty(SessionState.GetString(FinalZoneErrorKey, "")))
                SessionState.SetString(FinalZoneErrorKey, kind + ": " + message + "\n" + stack);
        }

        private static void ApplyFinalZoneExitErrors()
        {
            if (!FinalZoneOnly) return;
            string error = SessionState.GetString(FinalZoneErrorKey, "");
            if (string.IsNullOrEmpty(error)) return;
            SessionState.SetInt(Key + ".exit", 1);
            string output = SessionState.GetString(Key + ".folder", "");
            if (!output.StartsWith("/tmp/", StringComparison.Ordinal)) return;
            string path = Path.Combine(output, "final-zone-evidence.json");
            if (File.Exists(path))
            {
                var evidence = JsonUtility.FromJson<FinalZoneEvidence>(File.ReadAllText(path));
                evidence.result = "FAIL"; evidence.failure = (evidence.failure ?? "") + "\nObserved native error: " + error;
                File.WriteAllText(path, JsonUtility.ToJson(evidence, true));
            }
            path = Path.Combine(output, "acceptance-evidence.json");
            if (File.Exists(path))
            {
                var evidence = JsonUtility.FromJson<Evidence>(File.ReadAllText(path));
                evidence.result = "FAIL"; evidence.failure = (evidence.failure ?? "") + "\nObserved native error: " + error;
                File.WriteAllText(path, JsonUtility.ToJson(evidence, true));
            }
            File.AppendAllText(Path.Combine(output, "report.txt"), "\nFAIL observed native error including teardown: " + error + "\nRESULT=FAIL\n");
            Debug.Log("AARIS_FINAL_ZONE_EXIT_FAIL observed native error, including teardown; see /tmp evidence.");
        }

        private static void UpdateFinalZoneOutcome(bool success, string failure)
        {
            if (finalZone == null) return;
            if (!string.IsNullOrEmpty(SessionState.GetString(FinalZoneErrorKey, ""))) success = false;
            finalZone.result = success ? "PASS" : "FAIL";
            if (!success) finalZone.failure = failure + "\n" + SessionState.GetString(FinalZoneErrorKey, "");
            File.WriteAllText(Path.Combine(folder, "final-zone-evidence.json"), JsonUtility.ToJson(finalZone, true));
        }

        private static Func<Component, T> FinalGetter<T>(Type type, string name)
        {
            var input = Expression.Parameter(typeof(Component), "actor");
            var owner = Expression.Convert(input, type);
            FieldInfo field = type.GetField(name, Members);
            Expression access = field != null ? (Expression)Expression.Field(owner, field) : Expression.Property(owner, name);
            return Expression.Lambda<Func<Component, T>>(access, input).Compile();
        }

        private static void BeginFinalZoneChaos()
        {
            Require(!PresentationOnly && Time.timeScale == 1f && report.stressRivalHealthFixtures == 100,
                "FINAL_ZONE_REQUIRES_NATIVE_100_RIVAL_FIXTURE");
            phase = 22; // Existing observer-healing branch excludes this phase.
            finalZone = new FinalZoneEvidence { sourceCommit = report.sourceCommit, unity = Application.unityVersion,
                graphicsAPI = SystemInfo.graphicsDeviceType.ToString(),
                actualGraphics = SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null,
                cpuTraceRequested = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AARIS_CPU_TRACE_DIR")) };
            report.scope = "One optional finite final-zone fixture; see final-zone-evidence.json and final-zone-frames.csv. " +
                "Normal acceptance/restart phases are not executed by this mode.";
            finalBegan = finalStepAt = Time.time;
            finalDeadline = EditorApplication.timeSinceStartup + 100d;
            finalZoneRows = new FinalZoneRow[FinalZoneFrameLimit];
            finalZoneActors = new FinalZoneActor[100]; finalZonePoints = new Vector3[100];
            finalZoneGrenades = new AarisOfflineFragGrenade[FinalZoneGrenadeCount];
            finalZoneDetonations = new bool[FinalZoneGrenadeCount]; finalZoneLaunchTimes = new float[FinalZoneGrenadeCount];
            finalGrenadeTargets = new bool[100];
            finalZone.throws = new FinalZoneThrow[FinalZoneGrenadeCount];
            for (int i = 0; i < finalZone.throws.Length; i++) finalZone.throws[i] = new FinalZoneThrow();
            finalZoneActorIds = new HashSet<int>(); finalZoneExistingWalls = new HashSet<int>();
            finalZoneWalls.Clear(); finalWallProbes.Clear();
            finalWallSite = -1; finalWallPose = finalWallPairCount = 0;
            finalWallSiteReady = finalWallAimPending = false;
            Type wallVisuals = typeof(AarisOfflineGlooWall).Assembly.GetType("Aaris.MapReview.AarisGlooWallVisuals");
            Require(wallVisuals != null, "FINAL_ZONE_WALL_FOOTPRINT_API_MISSING");
            Vector3 wallHalf = (Vector3)Read(wallVisuals, "CoverSize") * .5f;
            Vector3 wallCenter = (Vector3)Read(wallVisuals, "CoverCenter");
            finalWallFootprintRadius = new Vector2(Mathf.Abs(wallCenter.x) + wallHalf.x,
                Mathf.Abs(wallCenter.z) + wallHalf.z).magnitude;
            finalWallMinimumPairDistance = finalWallFootprintRadius * 2f + .2f;
            finalZone.scope += " Gloo setup searches at most17 actor-clear observer sites within32m of the actual final center, " +
                "using at most48 real aim poses per site. Two nonoverlapping, in-circle production-valid previews are required " +
                "before either wall is created; both public releases revalidate. These bounded observer relocations and read-only " +
                "support diagnostics occur before capture and do not change the zone, ground, inventory or placement rules.";
            foreach (var wall in Object.FindObjectsByType<AarisGlooWallHealth>(FindObjectsSortMode.None))
                finalZoneExistingWalls.Add(wall.GetInstanceID());
            Type rivalType = rivals.GetValue(0).GetType();
            finalVirtual = FinalGetter<bool>(rivalType, "virtualBody");
            finalDormant = FinalGetter<bool>(rivalType, "centrallyDormant");
            finalSuppressed = FinalGetter<bool>(rivalType, "detailedRenderingSuppressed");
            finalDetailed = FinalGetter<GameObject>(rivalType, "visualRoot");
            finalFar = FinalGetter<GameObject>(rivalType, "farVisualRoot");
            finalCapsule = FinalGetter<CharacterController>(rivalType, "capsule");
            finalHorizontalVelocity = FinalGetter<Vector3>(rivalType, "horizontalVelocity");
            finalDetonated = FinalGetter<bool>(typeof(AarisOfflineFragGrenade), "detonated");
            finalMotionFields = new FieldInfo[FinalMotionNames.Length];
            for (int i = 0; i < finalMotionFields.Length; i++)
            {
                finalMotionFields[i] = rivalType.GetField(FinalMotionNames[i], Members);
                Require(finalMotionFields[i] != null, "FINAL_ZONE_MOTION_FIELD_MISSING");
            }
            finalGround = director.GetType().GetMethod("TryGetGround", Members);
            finalSpawnClear = director.GetType().GetMethod("SpawnClear", Members);
            finalTrackPosition = director.GetType().GetMethod("TrackRivalPosition", Members);
            Require(finalGround != null && finalSpawnClear != null && finalTrackPosition != null, "FINAL_ZONE_PRODUCTION_PLACEMENT_API_MISSING");
            finalGroundArgs = new object[] { 0f, 0f, 0f, 2f };
            for (int i = 0; i < 100; i++)
            {
                Component actor = rivals.GetValue(i) as Component;
                Require(actor != null && rivalHealth[i] != null && !rivalHealth[i].IsDead, "FINAL_ZONE_REAL_ROSTER_INCOMPLETE");
                // A live vault owns a terrain-linked arc. Do not transplant it
                // or silently cancel its production state to force this setup.
                Require(!(bool)Read(actor, "groundWindowVaultActive"), "FINAL_ZONE_SETUP_ACTOR_CURRENTLY_VAULTING");
                var saved = new FinalZoneActor { actor = actor, health = rivalHealth[i], position = actor.transform.position,
                    rotation = actor.transform.rotation, motion = new object[finalMotionFields.Length] };
                for (int j = 0; j < saved.motion.Length; j++) saved.motion[j] = finalMotionFields[j].GetValue(actor);
                finalZoneActors[i] = saved; finalZoneActorIds.Add(actor.gameObject.GetInstanceID());
                // Warm the cached getters outside any CPU/frame capture.
                finalVirtual(actor); finalDormant(actor); finalSuppressed(actor); finalDetailed(actor); finalFar(actor); finalCapsule(actor); finalHorizontalVelocity(actor);
            }
            finalStrategicKinds = (byte[])Read(director, "strategicKinds");
            finalStrategicUntil = (float[])Read(director, "strategicUntil");
            finalSavedObserverPosition = motor.transform.position; finalSavedObserverRotation = motor.transform.rotation;
            finalSavedHealthMaximum = health.MaximumHealth; finalSavedHealthCurrent = health.CurrentHealth;
            finalSavedWallCount = gloo.Count; finalSavedWallDeadline = (float)Read(gloo, "nextDeployment");
            finalObserverSaved = true;
            finalZone.observerOriginalMaximum = finalSavedHealthMaximum;
            Set(health, "maximumHealth", StressRivalHealth); Set(health, "current", StressRivalHealth);
            finalSavedClock = (float)Read(director, "startedAt"); finalClockSaved = true;
            // Actual Update evaluates the authored zone plan and applies its
            // real damage/retreat rules. No radius/center or damage override.
            Set(director, "startedAt", Time.time - 466f);
            finalVehicleWorld = Object.FindFirstObjectByType<AarisVehicleWorld>();
            BeginFinalZoneVehicle();
            report.workload = finalZone.scope;
            finalStep = 0;
        }

        private static bool FinalClearGround(Vector3 trial, out Vector3 result)
        {
            finalGroundArgs[0] = trial.x; finalGroundArgs[1] = trial.z; finalGroundArgs[2] = 0f;
            result = default;
            if (!(bool)finalGround.Invoke(director, finalGroundArgs)) return false;
            result = new Vector3(trial.x, (float)finalGroundArgs[2] + .08f, trial.z);
            return (bool)finalSpawnClear.Invoke(director, new object[] { result });
        }

        private static void ObserveFinalZoneTerrain()
        {
            Vector3 center = finalZone.zoneCenter;
            foreach (Terrain terrain in Terrain.activeTerrains)
            {
                if (terrain == null || terrain.terrainData == null) continue;
                Vector3 origin = terrain.transform.position, size = terrain.terrainData.size;
                if (center.x < origin.x || center.x > origin.x + size.x ||
                    center.z < origin.z || center.z > origin.z + size.z) continue;
                finalZone.zoneTerrainObserved = true;
                finalZone.zoneTerrainBoundsMin = origin; finalZone.zoneTerrainBoundsMax = origin + size;
                finalZone.zoneTerrainHeight = origin.y + terrain.SampleHeight(center);
                finalZone.zoneTerrainNormalY = terrain.terrainData.GetInterpolatedNormal(
                    (center.x - origin.x) / size.x, (center.z - origin.z) / size.z).y;
                break;
            }
            GameObject ocean = GameObject.Find("Ocean_VisualOnly");
            Renderer oceanRenderer = ocean != null ? ocean.GetComponent<Renderer>() : null;
            if (oceanRenderer == null) return;
            finalZone.oceanBoundsObserved = true;
            finalZone.oceanBoundsMinY = oceanRenderer.bounds.min.y;
            finalZone.oceanBoundsMaxY = oceanRenderer.bounds.max.y;
        }

        private static bool PrepareFinalZoneWalls()
        {
            if (Time.time < finalNextWallAttempt) return false;
            if (!finalWallSiteReady)
            {
                Require(++finalWallSite < FinalWallObserverSites, "FINAL_ZONE_TWO_VALID_GLOO_PLACEMENTS_UNAVAILABLE");
                // A walkable capsule point need not support a3.78m wall on a
                // slope. Search only this real circle; no zone/terrain override.
                Vector3 trial = finalZone.initialObserverPosition;
                if (finalWallSite > 0)
                {
                    int index = finalWallSite - 1;
                    float angle = (index % 8) * Mathf.PI / 4f;
                    trial = finalZone.zoneCenter + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) *
                        (index < 8 ? 16f : 32f);
                }
                bool enabled = capsule.enabled; Vector3 observer;
                // Exclude only the observer's own body while checking where it
                // can stand; restore before any production wall validation.
                capsule.enabled = false;
                bool clear;
                try { clear = FinalClearGround(trial, out observer); }
                finally { capsule.enabled = enabled; }
                finalZone.wallObserverSitesTested++;
                if (!clear)
                {
                    finalWallProbes.Add(new FinalZoneWallProbe { site = finalWallSite, pose = -1, frame = Time.frameCount,
                        inventory = gloo.Count, canUse = gloo.CanUse, observer = trial, outcome = "OBSERVER_STANDING_POINT_REJECTED" });
                    return false;
                }
                PlacePlayer(observer); finalZone.observerPosition = observer;
                finalWallPose = finalWallPairCount = 0;
                finalWallSiteReady = true; finalWallAimPending = false;
                return false;
            }
            bool deploying = finalWallPairCount == 2;
            int slot = finalZoneWalls.Count;
            Require(slot < 2 && gloo.Count >= 2 - slot, "FINAL_ZONE_TWO_CARRIED_GLOO_WALLS_REQUIRED");
            if (!deploying && finalWallPose >= FinalWallPosesPerSite)
            {
                gloo.CancelAim(); finalWallSiteReady = false; return false;
            }
            if (!finalWallAimPending)
            {
                finalWallAimYaw = deploying ? finalWallPairYaw[slot] : (finalWallPose % 24) * 15f;
                finalWallAimPitch = deploying ? finalWallPairPitch[slot] : (finalWallPose < 24 ? 22f : 42f);
                Set(motor, "yaw", finalWallAimYaw); Set(motor, "pitch", finalWallAimPitch);
                finalWallAimFrame = Time.frameCount; finalWallAimPending = true;
                finalNextWallAttempt = Mathf.Max(Time.time + .05f, (float)Read(gloo, "nextDeployment"));
                return false;
            }
            if (Time.frameCount < finalWallAimFrame + 3) return false;
            // A discrete QA pose must not inherit a different camera spring
            // history when replayed. Use the same collision-aware production
            // camera placement, only before setup previews/releases.
            Call(motor, "PlaceCamera", true);
            gloo.BeginAim();
            FinalZoneWallProbe probe = ObserveFinalZoneWallProbe(deploying);
            finalWallProbes.Add(probe);
            Require(probe.canUse && probe.aiming, "FINAL_ZONE_GLOO_INPUT_PRECONDITION_REJECTED");
            if (!deploying)
            {
                bool separated = finalWallPairCount == 0 || FlatSquare(probe.proposed - finalWallPairPoints[0]) >=
                    finalWallMinimumPairDistance * finalWallMinimumPairDistance;
                if (probe.nativeValid && probe.insideCircle && separated)
                {
                    int pick = finalWallPairCount++;
                    finalWallPairYaw[pick] = finalWallAimYaw; finalWallPairPitch[pick] = finalWallAimPitch;
                    finalWallPairPoints[pick] = probe.proposed; probe.outcome = "PREFLIGHT_SELECTED";
                }
                else if (probe.nativeValid) probe.outcome = !probe.insideCircle ? "OUTSIDE_FINAL_CIRCLE" : "PAIR_FOOTPRINTS_TOO_CLOSE";
                gloo.CancelAim(); finalWallPose++; finalWallAimPending = false;
                // Invalid previews have no deployment cooldown. Do not spend
                //0.65s waiting after every failed terrain/clearance candidate.
                return false;
            }
            Require(probe.nativeValid && probe.insideCircle, "FINAL_ZONE_PREFLIGHT_GLOO_PLACEMENT_CHANGED_BEFORE_RELEASE");
            int before = gloo.Count; gloo.ReleaseAndDeploy();
            Require(gloo.Count == before - 1, "FINAL_ZONE_VALID_GLOO_RELEASE_REJECTED");
            foreach (var wall in Object.FindObjectsByType<AarisGlooWallHealth>(FindObjectsSortMode.None))
                if (finalZoneExistingWalls.Add(wall.GetInstanceID())) finalZoneWalls.Add(wall);
            Require(finalZoneWalls.Count == slot + 1, "FINAL_ZONE_NATIVE_GLOO_CREATION_NOT_OBSERVED");
            finalZone.wallsDeployed++; probe.outcome = "DEPLOYED";
            finalWallAimPending = false; finalNextWallAttempt = Time.time + .65f;
            return finalZoneWalls.Count == 2;
        }

        private static float FlatSquare(Vector3 value) => value.x * value.x + value.z * value.z;

        private static FinalZoneWallProbe ObserveFinalZoneWallProbe(bool deployment)
        {
            var probe = new FinalZoneWallProbe { site = finalWallSite, pose = finalWallPose, frame = Time.frameCount,
                deployment = deployment, inventory = gloo.Count, canUse = gloo.CanUse, aiming = gloo.Aiming,
                nativeValid = gloo.PlacementValid, yaw = finalWallAimYaw, pitch = finalWallAimPitch,
                observer = motor.transform.position, camera = motor.AimCamera.transform.position,
                cameraForward = motor.AimCamera.transform.forward, proposed = gloo.PlacementPoint };
            float radius = director.SafeZoneRadius - finalWallFootprintRadius;
            probe.insideCircle = FlatSquare(probe.proposed - director.SafeZoneCenter) <= radius * radius;
            if (!probe.canUse || !probe.aiming)
            { probe.outcome = !probe.canUse ? "CAN_USE_REJECTED" : "AIM_NOT_STARTED"; return probe; }
            // Setup-only read-only calls to the actual predicates identify the
            // rejected precondition; they never assign placementValid or alter
            // support limits, inventory, colliders, layer masks or ground.
            var support = new object[] { probe.proposed, probe.observer.y, 0f };
            probe.centerSupported = (bool)Call(gloo, "TryFindSupport", support);
            if (probe.centerSupported)
            {
                probe.centerHeight = (float)support[2];
                var footprint = new object[] { probe.observer.y, probe.centerHeight, 0f, 0f };
                probe.footprintSupported = (bool)Call(gloo, "TryFindFootprintSupport", footprint);
                probe.supportSpread = (float)footprint[3] - (float)footprint[2];
                if (probe.footprintSupported) probe.coverClear = (bool)Call(gloo, "HasCoverClearance", (float)footprint[3]);
            }
            Quaternion rotation = (Quaternion)Read(gloo, "proposedRotation");
            probe.openDistance = (float)Call(gloo, "FindOpenDistance", probe.observer, rotation * Vector3.forward,
                Mathf.Sqrt(FlatSquare(probe.proposed - probe.observer)));
            probe.outcome = probe.nativeValid ? "VALID_PREVIEW" :
                !probe.centerSupported ? "CENTER_SUPPORT_MISSING_OR_STEEP" :
                probe.openDistance < (float)Read(gloo, "minimumDistance") ? "FORWARD_CLEARANCE_TOO_SHORT" :
                !probe.footprintSupported ? (probe.supportSpread > (float)Read(gloo, "MaximumSupportStep")
                    ? "FOOTPRINT_SUPPORT_HEIGHT_SPREAD" : "FOOTPRINT_SUPPORT_MISSING_OR_STEEP") :
                !probe.coverClear ? "COVER_CLEARANCE_BLOCKED" : "PUBLIC_PREVIEW_REJECTED_OTHER";
            return probe;
        }

        private static void TickFinalZoneChaos()
        {
            Require(finalZone != null && EditorApplication.timeSinceStartup < finalDeadline, "FINAL_ZONE_WALL_CLOCK_TIMEOUT");
            Require(Time.timeScale == 1f && !health.IsDead && !matchEnd.IsFinished, "FINAL_ZONE_SIMULATION_STOPPED");
            if (finalWarmupFrame > 0) Require(Time.frameCount - finalWarmupFrame < FinalZoneFrameLimit, "FINAL_ZONE_CPU_HISTORY_FRAME_LIMIT");
            if (finalStep == 0)
            {
                if (Mathf.Abs(director.SafeZoneRadius - 65f) > .01f)
                { Require(Time.time - finalStepAt < 3f, "FINAL_ZONE_CLOCK_DID_NOT_CLOSE_CIRCLE"); return; }
                finalZone.zoneCenter = director.SafeZoneCenter; finalZone.zoneRadius = director.SafeZoneRadius;
                finalZone.matchElapsed = director.MatchElapsed;
                ObserveFinalZoneTerrain();
                bool found = false; Vector3 observer = default;
                for (int ring = 0; ring <= 4 && !found; ring++)
                    for (int ray = 0; ray < (ring == 0 ? 1 : 16); ray++)
                    {
                        float angle = ray * Mathf.PI / 8f;
                        Vector3 trial = finalZone.zoneCenter + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * (ring * 4f);
                        if (!FinalClearGround(trial, out observer)) continue;
                        found = true; break;
                    }
                Require(found, "FINAL_ZONE_NO_PRODUCTION_VALID_OBSERVER_GROUND");
                PlacePlayer(observer); finalZone.observerPosition = finalZone.initialObserverPosition = observer;
                finalStep = 1; finalStepAt = Time.time; return;
            }
            if (finalStep == 1)
            {
                if (finalRequireVehicle)
                {
                    if (!AcquireFinalZoneVehicle()) return;
                    finalNextWallAttempt = Time.time; finalStep = 2; return;
                }
                // Let the real world streamer build an authored parked vehicle
                // before 100 nearby receivers can obstruct its parking probes.
                if (finalVehicle == null && finalVehicleWorld != null)
                    finalVehicle = finalVehicleWorld.NearestAvailable(motor.transform.position, 65f);
                if (Time.time - finalStepAt < (finalVehicle == null ? 6f : 2f)) return;
                finalZone.vehicleIncluded = finalVehicle != null;
                if (finalVehicle != null)
                {
                    finalZone.vehicleName = finalVehicle.name; finalZone.vehicleInstanceId = finalVehicle.GetInstanceID();
                    finalZone.vehiclePosition = finalVehicle.transform.position;
                    finalZone.vehicleCoverage = "Actual ordinarily streamed nearby world vehicle; parked native object observed, no driving-load claim.";
                }
                else finalZone.vehicleCoverage = "COVERAGE GAP: no safe, available actual world vehicle within65m after bounded ordinary streaming; none fabricated.";
                finalNextWallAttempt = Time.time; finalStep = 2; return;
            }
            if (finalStep == 2)
            {
                if (!PrepareFinalZoneWalls()) return;
                finalStep = finalRequireVehicle ? 21 : 3; return;
            }
            if (finalStep == 21)
            {
                if (!PrepareFinalZoneVehicleLane()) return;
                finalStep = 3; return;
            }
            if (finalStep == 3)
            {
                int found = 0;
                // A deterministic 4.5m grid inside52m gives the normal AI a
                // generous margin to the65m boundary, without overlapping bodies.
                for (int ring = 1; ring <= 12 && found < 100; ring++)
                    for (int x = -ring; x <= ring && found < 100; x++)
                        for (int z = -ring; z <= ring && found < 100; z++)
                        {
                            if (Mathf.Abs(x) != ring && Mathf.Abs(z) != ring) continue;
                            Vector3 trial = finalZone.zoneCenter + new Vector3(x * 4.5f, 0f, z * 4.5f);
                            Vector3 fromCenter = trial - finalZone.zoneCenter; fromCenter.y = 0f;
                            Vector3 fromObserver = trial - motor.transform.position; fromObserver.y = 0f;
                            if (fromCenter.sqrMagnitude > 52f * 52f || fromObserver.sqrMagnitude < 7f * 7f) continue;
                            if (FinalVehicleLaneReserved(trial)) continue;
                            if (FinalClearGround(trial, out Vector3 point)) finalZonePoints[found++] = point;
                        }
                Require(found == 100, "FINAL_ZONE_PHYSICALLY_CLEAR_100_ACTOR_LAYOUT_UNAVAILABLE");
                AarisCpuFrameTrace.BeginIfRequested("final-zone-chaos");
                AarisCpuFrameTrace.MarkPhase("final-zone-placement"); finalWarmupFrame = Time.frameCount;
                for (int i = 0; i < 100; i++)
                {
                    FinalZoneActor saved = finalZoneActors[i]; CharacterController body = finalCapsule(saved.actor);
                    bool enabled = body != null && body.enabled; if (enabled) body.enabled = false;
                    Vector3 facing = motor.transform.position - finalZonePoints[i]; facing.y = 0f;
                    saved.actor.transform.SetPositionAndRotation(finalZonePoints[i], Quaternion.LookRotation(facing));
                    finalMotionFields[0].SetValue(saved.actor, false); finalMotionFields[1].SetValue(saved.actor, Vector3.zero);
                    finalMotionFields[2].SetValue(saved.actor, -1.5f); finalMotionFields[3].SetValue(saved.actor, Vector3.zero);
                    finalTrackPosition.Invoke(director, new object[] { i, saved.actor, finalZonePoints[i] });
                    if (enabled) body.enabled = true;
                    finalZone.placedRivals++;
                }
                Physics.SyncTransforms();
                for (int i = 0; i < 100; i++)
                { finalZoneActors[i].health.DamageReceived += FinalZoneDamage; finalZoneActors[i].health.Damaged += FinalZoneAttributedDamage; }
                health.DamageReceived += FinalZoneDamage; health.Damaged += FinalZoneAttributedDamage; finalSubscriptions = true;
                finalZone.setupSeconds = Time.time - finalBegan;
                finalStepAt = Time.time; finalStep = 4; return;
            }
            if (finalStep == 4)
            {
                AarisCpuFrameTrace.MarkPhase("final-zone-admission-warmup"); finalStep = 40;
            }
            if (finalStep == 40)
            {
                FinalZoneRow state = FinalZoneState();
                Require(state.alive == 100, "FINAL_ZONE_WARMUP_LOST_RIVAL");
                Require(Time.time - finalStepAt < 15f, "FINAL_ZONE_NATIVE_NEARBY_ADMISSION_TIMEOUT");
                if (Time.time - finalStepAt < 4f || state.inside != 100 || state.capsules < 90 || state.activeBodies == 0) return;
                SetupFinalVehicleDiagnostic();
                finalZone.warmupSeconds = Time.time - finalStepAt;
                finalMain = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 4);
                finalGc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 4);
                Require(finalMain.Valid && finalGc.Valid, "FINAL_ZONE_NATIVE_FRAME_RECORDERS_UNAVAILABLE");
                finalEligibleFrame = Time.frameCount + 2; finalLastLaunchFrame = Time.frameCount;
                finalFrameCount = 0; finalCapturing = false; finalStep = 5; return;
            }
            Require(finalStep == 5, "FINAL_ZONE_UNKNOWN_STEP");
            if (Time.frameCount <= finalEligibleFrame) return;
            if (!finalCapturing)
            {
                finalMeasureAt = Time.time; finalCapturing = true;
                BeginFinalZoneVehicleCapture();
                AarisCpuFrameTrace.MarkPhase("final-zone-combat"); return;
            }
            FinalZoneRow row = FinalZoneState();
            TickFinalZoneVehicle(ref row);
            Require(row.alive == 100, "FINAL_ZONE_MEASURED_ROSTER_LOST_RIVAL");
            Require(row.inside == 100, "FINAL_ZONE_MEASURED_RIVAL_LEFT_CIRCLE");
            Require(Mathf.Abs(row.radius - 65f) < .01f, "FINAL_ZONE_RADIUS_CHANGED");
            Require(row.pressure <= 3, "FINAL_ZONE_PRESSURE_RESERVATION_CAP_EXCEEDED");
            // Two three-projectile bursts target different real, mobile rivals.
            // Only initial velocity is a fixture; fuse, gravity, collisions,
            // damping, exposure/LOS and damage all execute in production.
            float launchDue = 2f + (finalZone.grenadesLaunched / 3) * 6f + (finalZone.grenadesLaunched % 3) * .2f;
            if (finalZone.grenadesLaunched < FinalZoneGrenadeCount && row.elapsed >= launchDue && Time.frameCount > finalLastLaunchFrame)
            {
                int slot = finalZone.grenadesLaunched;
                Vector3 origin = motor.transform.position + Vector3.up * 1.45f;
                int selected = -1; float best = float.PositiveInfinity;
                for (int i = 0; i < finalZoneActors.Length; i++)
                {
                    var candidate = finalZoneActors[i];
                    if (finalGrenadeTargets[i] || candidate.actor == null || candidate.health.IsDead) continue;
                    float distance = (candidate.actor.transform.position - origin).sqrMagnitude;
                    // Prefer a nearby actor that is currently holding to shoot;
                    // never hold/disable it or rewrite its target/think timers.
                    float score = distance + finalHorizontalVelocity(candidate.actor).sqrMagnitude * 20f;
                    if (score < best) { selected = i; best = score; }
                }
                Require(selected >= 0, "FINAL_ZONE_NO_LIVE_GRENADE_TARGET");
                finalGrenadeTargets[selected] = true;
                Component target = finalZoneActors[selected].actor;
                Vector3 lead = Vector3.ClampMagnitude(finalHorizontalVelocity(target) * 1.5f, 5f); lead.y = 0f;
                Vector3 aim = target.transform.position + Vector3.up * .6f + lead;
                float flight = AarisOfflineFragGrenade.DefaultFuseSeconds;
                float damping = AarisOfflineFragGrenade.LaunchDamping;
                float decayIntegral = (1f - Mathf.Exp(-damping * flight)) / damping;
                Vector3 velocity = (aim - origin - (Physics.gravity / damping) * (flight - decayIntegral)) / decayIntegral;
                var grenade = AarisOfflineFragGrenade.Throw(origin, velocity, motor.gameObject);
                Require(grenade != null, "FINAL_ZONE_REAL_GRENADE_LAUNCH_FAILED");
                finalZoneGrenades[slot] = grenade; finalZoneLaunchTimes[slot] = Time.time;
                FinalZoneThrow receipt = finalZone.throws[slot];
                receipt.targetActorId = target.gameObject.GetInstanceID(); receipt.grenadeId = grenade.GetInstanceID();
                receipt.targetRivalSlot = selected; receipt.nativeLaunchFrame = Time.frameCount; receipt.launchAt = Time.time;
                receipt.origin = origin; receipt.velocity = velocity; receipt.targetPositionAtLaunch = target.transform.position;
                finalZone.grenadesLaunched++; finalLastLaunchFrame = Time.frameCount;
            }
            for (int i = 0; i < finalZone.grenadesLaunched; i++)
            {
                // A destroyed Unity object still has its managed field value.
                // Reading the actual terminal flag distinguishes detonation from
                // arbitrary Destroy/unload and never invokes private Detonate.
                if (!finalZoneDetonations[i] && finalDetonated(finalZoneGrenades[i]))
                {
                    Require(Time.time >= finalZoneLaunchTimes[i] + AarisOfflineFragGrenade.DefaultFuseSeconds - .05f,
                        "FINAL_ZONE_GRENADE_DETONATED_BEFORE_REAL_FUSE");
                    finalZoneDetonations[i] = true; finalZone.grenadesDetonated++;
                    finalZone.throws[i].detonationObservedAt = Time.time;
                }
            }
            finalZone.grenadesRetired = 0;
            for (int i = 0; i < finalZone.grenadesLaunched; i++)
                if (finalZoneDetonations[i] && (finalZoneGrenades[i] == null || !finalZoneGrenades[i].gameObject.activeInHierarchy))
                    finalZone.grenadesRetired++;
            row.detonated = finalZone.grenadesDetonated; row.explosionEvents = finalZone.explosionDamageEvents;
            row.bulletEvents = finalZone.bulletDamageEvents; row.rivalHits = finalZone.rivalAttributedHits;
            finalZone.minimumAlive = Math.Min(finalZone.minimumAlive, row.alive); finalZone.minimumInside = Math.Min(finalZone.minimumInside, row.inside);
            finalZone.peakNativeCapsules = Math.Max(finalZone.peakNativeCapsules, row.capsules);
            finalZone.peakActiveBodies = Math.Max(finalZone.peakActiveBodies, row.activeBodies);
            finalZone.peakDetailedRigs = Math.Max(finalZone.peakDetailedRigs, row.detailed);
            finalZone.peakDetailedRenderEligible = Math.Max(finalZone.peakDetailedRenderEligible, row.eligible);
            finalZone.peakVirtualBodies = Math.Max(finalZone.peakVirtualBodies, row.virtualBodies); finalZone.peakDormant = Math.Max(finalZone.peakDormant, row.dormant);
            finalZone.peakPressureReservations = Math.Max(finalZone.peakPressureReservations, row.pressure);
            if (row.activeWalls >= 2) finalZone.wallOverlapFrames++;
            if (row.activeWalls >= 2 && row.liveGrenades >= 2 && row.alive == 100 && row.inside == 100) finalZone.grenadeWallCrowdOverlapFrames++;
            if (row.vehicleActive != 0 && row.activeWalls >= 2 && row.liveGrenades > 0) finalZone.vehicleOverlapFrames++;
            if (row.vehicleSpeed > .1f) finalZone.vehicleStationary = false;
            Require(finalFrameCount < finalZoneRows.Length, "FINAL_ZONE_FRAME_ARRAY_FULL");
            finalZoneRows[finalFrameCount++] = row;
            if (row.elapsed < FinalZoneSampleSeconds || finalFrameCount < 120) return;
            StopFinalZoneCapture();
            Check(finalZone.grenadesLaunched == FinalZoneGrenadeCount && finalZone.grenadesDetonated == FinalZoneGrenadeCount &&
                finalZone.grenadesRetired == FinalZoneGrenadeCount && finalZone.grenadeSpecificDamageEvents > 0 &&
                finalZone.grenadeSpecificRivalDamageEvents > 0 && finalZone.grenadeSpecificHealthLoss > 0f,
                "Final zone: six production-fuse detonations and actual grenade-specific rival Explosion damage");
            Check(finalZone.bulletDamageEvents > 0 && finalZone.rivalAttributedHits > 0 && finalZone.rivalAttributedHealthLoss > 0f,
                "Final zone: actual rival-attributed combat HP loss, independently of grenade damage");
            Check(finalZone.grenadeWallCrowdOverlapFrames >= 10 && finalZone.wallOverlapFrames >= 10,
                "Final zone: native live grenades and deployed gloo overlap the100-living-rival circle");
            Check(finalZone.minimumAlive == 100 && finalZone.minimumInside == 100 && finalZone.peakNativeCapsules >= 90,
                "Final zone:100 real living rivals remain inside65m with normal native admission recorded");
            CheckFinalZoneVehicle();
            Finish(true, "");
        }

        private static FinalZoneRow FinalZoneState()
        {
            var row = new FinalZoneRow { frame = Time.frameCount, elapsed = Time.time - finalMeasureAt, radius = director.SafeZoneRadius,
                frameMs = Time.unscaledDeltaTime * 1000d, mainMs = finalMain.Valid ? finalMain.LastValue / 1000000d : 0d,
                gcBytes = finalGc.Valid ? finalGc.LastValue : 0d };
            Vector3 center = director.SafeZoneCenter;
            for (int i = 0; i < 100; i++)
            {
                FinalZoneActor item = finalZoneActors[i]; if (item.actor == null || item.health == null || item.health.IsDead) continue;
                row.alive++; Vector3 delta = item.actor.transform.position - center; delta.y = 0f;
                if (delta.sqrMagnitude <= 65f * 65f) row.inside++;
                CharacterController body = finalCapsule(item.actor);
                if (body != null && body.enabled && body.gameObject.activeInHierarchy) row.capsules++;
                GameObject close = finalDetailed(item.actor), far = finalFar(item.actor);
                bool closeActive = close != null && close.activeInHierarchy, farActive = far != null && far.activeInHierarchy;
                if (closeActive || farActive) row.activeBodies++;
                if (closeActive) { row.detailed++; if (!finalSuppressed(item.actor)) row.eligible++; }
                if (finalVirtual(item.actor)) row.virtualBodies++; if (finalDormant(item.actor)) row.dormant++;
                if (finalStrategicKinds[i] == 1 && finalStrategicUntil[i] > Time.time) row.pressure++;
            }
            for (int i = 0; i < finalZoneWalls.Count; i++)
                if (finalZoneWalls[i] != null && finalZoneWalls[i].isActiveAndEnabled && finalZoneWalls[i].CurrentHealth > 0f) row.activeWalls++;
            for (int i = 0; i < finalZone.grenadesLaunched; i++)
                if (finalZoneGrenades[i] != null && finalZoneGrenades[i].isActiveAndEnabled && !finalDetonated(finalZoneGrenades[i])) row.liveGrenades++;
            if (finalVehicle != null && finalVehicle.isActiveAndEnabled &&
                (finalVehicle.transform.position - motor.transform.position).sqrMagnitude <= 65f * 65f)
            { row.vehicleActive = 1; row.vehicleSpeed = finalVehicle.TotalSpeedMetresPerSecond; }
            return row;
        }

        private static void FinalZoneDamage(AarisOfflineHealth target, AarisDamageNotice notice)
        {
            if (!finalCapturing || notice.Amount <= 0f) return;
            if (notice.Kind == AarisDamageKind.Bullet) finalZone.bulletDamageEvents++;
            if (notice.Kind != AarisDamageKind.Explosion) return;
            finalZone.explosionDamageEvents++; finalZone.explosionHealthLoss += notice.Amount;
            if (target != health) finalZone.explosionRivalDamageEvents++;
            // Match a production Explosion notice to the still-executing
            // grenade's real terminal flag and exact current blast origin.
            // Bot bullet/impact damage or an unrelated explosion cannot satisfy it.
            for (int i = 0; i < finalZone.grenadesLaunched; i++)
            {
                var grenade = finalZoneGrenades[i];
                if (grenade == null || !finalDetonated(grenade) ||
                    Time.time < finalZoneLaunchTimes[i] + AarisOfflineFragGrenade.DefaultFuseSeconds - .05f ||
                    (notice.Origin - grenade.transform.position).sqrMagnitude > .0001f) continue;
                finalZone.grenadeSpecificDamageEvents++; finalZone.grenadeSpecificHealthLoss += notice.Amount;
                if (target != health) finalZone.grenadeSpecificRivalDamageEvents++;
                finalZone.throws[i].damageEvents++; finalZone.throws[i].actualBlastOrigin = notice.Origin;
                if (target != health) finalZone.throws[i].rivalDamageEvents++;
                break;
            }
        }

        private static void FinalZoneAttributedDamage(AarisOfflineHealth target, float amount, GameObject attacker)
        {
            if (!finalCapturing || amount <= 0f || attacker == null || !finalZoneActorIds.Contains(attacker.GetInstanceID())) return;
            finalZone.rivalAttributedHits++; finalZone.rivalAttributedHealthLoss += amount;
            if (target == health) finalZone.observerRivalHits++;
        }

        private static void StopFinalZoneCapture()
        {
            if (finalStopped || finalZone == null) return;
            finalCapturing = false; finalStopped = true;
            ObserveFinalVehicleDiagnosticCoverage(true);
            if (finalMain.Valid) finalMain.Stop(); if (finalGc.Valid) finalGc.Stop();
            finalZone.frames = finalFrameCount; finalZone.measuredSeconds = finalMeasureAt > 0f ? Time.time - finalMeasureAt : 0f;
            Require(AarisCpuFrameTrace.Finish(), "FINAL_ZONE_CPU_TRACE_UNAVAILABLE_OR_RESTORE_FAILED");
        }

        private static FinalZoneDistribution FinalZoneStats(Func<FinalZoneRow, double> pick)
        {
            if (finalFrameCount == 0) return new FinalZoneDistribution();
            var values = new double[finalFrameCount]; double total = 0d;
            for (int i = 0; i < values.Length; i++) { values[i] = pick(finalZoneRows[i]); total += values[i]; }
            Array.Sort(values);
            return new FinalZoneDistribution { count = values.Length, mean = total / values.Length,
                p50 = values[(int)Math.Ceiling(values.Length * .5d) - 1], p95 = values[(int)Math.Ceiling(values.Length * .95d) - 1],
                p99 = values[(int)Math.Ceiling(values.Length * .99d) - 1], maximum = values[values.Length - 1] };
        }

        private static void FinalCleanupStep(Action action, ref Exception failure)
        {
            try { action(); }
            catch (Exception error) { failure = failure == null ? error : new AggregateException(failure, error); }
        }

        private static void CleanupFinalZoneChaos(bool success, string failure)
        {
            if (finalZone == null) return;
            Exception cleanupFailure = null;
            try { StopFinalZoneCapture(); }
            catch (Exception error) { cleanupFailure = error; }
            FinalCleanupStep(() => { if (finalMain.Valid) finalMain.Dispose(); if (finalGc.Valid) finalGc.Dispose(); }, ref cleanupFailure);
            if (finalSubscriptions)
            {
                for (int i = 0; i < finalZoneActors.Length; i++)
                {
                    FinalZoneActor item = finalZoneActors[i];
                    FinalCleanupStep(() =>
                    {
                        if (item != null && item.health != null)
                        { item.health.DamageReceived -= FinalZoneDamage; item.health.Damaged -= FinalZoneAttributedDamage; }
                    }, ref cleanupFailure);
                }
                FinalCleanupStep(() =>
                {
                    if (health != null) { health.DamageReceived -= FinalZoneDamage; health.Damaged -= FinalZoneAttributedDamage; }
                }, ref cleanupFailure);
                finalSubscriptions = false;
            }
            if (finalZoneGrenades != null)
                foreach (var grenade in finalZoneGrenades)
                    FinalCleanupStep(() => { if (grenade != null) { grenade.gameObject.SetActive(false); Object.Destroy(grenade.gameObject); } }, ref cleanupFailure);
            foreach (var wall in finalZoneWalls)
                FinalCleanupStep(() => { if (wall != null) { wall.gameObject.SetActive(false); Object.Destroy(wall.gameObject); } }, ref cleanupFailure);
            if (finalZoneActors != null)
                for (int i = 0; i < finalZoneActors.Length; i++)
                {
                    FinalZoneActor saved = finalZoneActors[i]; int slot = i;
                    FinalCleanupStep(() =>
                    {
                        if (saved == null || saved.actor == null) return;
                        CharacterController body = finalCapsule(saved.actor); bool enabled = body != null && body.enabled;
                        if (enabled) body.enabled = false;
                        try
                        {
                            saved.actor.transform.SetPositionAndRotation(saved.position, saved.rotation);
                            for (int j = 0; j < saved.motion.Length; j++) finalMotionFields[j].SetValue(saved.actor, saved.motion[j]);
                            finalTrackPosition.Invoke(director, new object[] { slot, saved.actor, saved.position });
                        }
                        finally { if (enabled && body != null) body.enabled = true; }
                    }, ref cleanupFailure);
                }
            // Critical clock/observer restoration is attempted independently of
            // every actor restoration, even if another cleanup operation failed.
            FinalCleanupStep(() => { if (finalClockSaved && director != null) Set(director, "startedAt", finalSavedClock); }, ref cleanupFailure);
            FinalCleanupStep(() =>
            {
                if (finalObserverSaved && health != null)
                { Set(health, "maximumHealth", finalSavedHealthMaximum); Set(health, "current", finalSavedHealthCurrent); }
            }, ref cleanupFailure);
            FinalCleanupStep(() =>
            {
                if (finalObserverSaved && motor != null)
                { PlacePlayer(finalSavedObserverPosition); motor.transform.rotation = finalSavedObserverRotation; }
            }, ref cleanupFailure);
            FinalCleanupStep(() =>
            {
                if (finalObserverSaved && gloo != null)
                { gloo.CancelAim(); Set(gloo, "carriedWalls", finalSavedWallCount); Set(gloo, "nextDeployment", finalSavedWallDeadline); }
            }, ref cleanupFailure);
            CleanupFinalZoneVehicle(ref cleanupFailure);
            FinalCleanupStep(RestoreNativeStressPopulation, ref cleanupFailure);
            FinalCleanupStep(Physics.SyncTransforms, ref cleanupFailure);
            finalZone.stateRestored = cleanupFailure == null;
            finalZone.result = success && cleanupFailure == null ? "PASS" : "FAIL";
            finalZone.failure = failure + (cleanupFailure == null ? "" : "\n" + cleanupFailure);
            finalZone.frameMs = FinalZoneStats(row => row.frameMs); finalZone.mainThreadMs = FinalZoneStats(row => row.mainMs);
            finalZone.gcBytesPerFrame = FinalZoneStats(row => row.gcBytes);
            finalZone.wallSetupProbes = finalWallProbes.ToArray();
            using (var writer = new StreamWriter(Path.Combine(folder, "final-zone-frames.csv")))
            {
                writer.WriteLine("sample,native_frame,elapsed_s,frame_ms,main_thread_ms,gc_bytes,zone_radius,alive,inside65m,native_capsules,active_bodies,detailed_rigs,detailed_render_eligible,virtual,dormant,pressure_reservations,gloo_walls,live_grenades,detonated,explosion_damage_events,bullet_damage_events,rival_attributed_hits,nearby_vehicle,vehicle_speed_mps,vehicle_moving,vehicle_distance_m,vehicle_x,vehicle_y,vehicle_z,vehicle_throttle");
                for (int i = 0; i < finalFrameCount; i++)
                {
                    FinalZoneRow row = finalZoneRows[i];
                    writer.WriteLine(string.Join(",", i, row.frame, row.elapsed.ToString("R", CultureInfo.InvariantCulture),
                        row.frameMs.ToString("R", CultureInfo.InvariantCulture), row.mainMs.ToString("R", CultureInfo.InvariantCulture), row.gcBytes.ToString("R", CultureInfo.InvariantCulture),
                        row.radius.ToString("R", CultureInfo.InvariantCulture), row.alive, row.inside, row.capsules, row.activeBodies, row.detailed, row.eligible, row.virtualBodies,
                        row.dormant, row.pressure, row.activeWalls, row.liveGrenades, row.detonated, row.explosionEvents, row.bulletEvents, row.rivalHits, row.vehicleActive,
                        row.vehicleSpeed.ToString("R", CultureInfo.InvariantCulture), row.vehicleMoving,
                        row.vehicleDistance.ToString("R", CultureInfo.InvariantCulture), row.vehiclePosition.x.ToString("R", CultureInfo.InvariantCulture),
                        row.vehiclePosition.y.ToString("R", CultureInfo.InvariantCulture), row.vehiclePosition.z.ToString("R", CultureInfo.InvariantCulture),
                        row.vehicleThrottle.ToString("R", CultureInfo.InvariantCulture)));
                }
            }
            File.WriteAllText(Path.Combine(folder, "final-zone-evidence.json"), JsonUtility.ToJson(finalZone, true));
            if (cleanupFailure != null) throw cleanupFailure;
        }
    }
}
#endif
