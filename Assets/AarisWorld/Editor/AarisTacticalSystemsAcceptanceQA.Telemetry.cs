#if UNITY_EDITOR
using System;
using Unity.Profiling;
using UnityEngine;

namespace Aaris.MapReview.Editor
{
    public static partial class AarisTacticalSystemsAcceptanceQA
    {
        private const int DirectorMarkerCapacity = 256;
        private const int SoundMarkerCapacity = 4096;
        private const int PublishMarkerCapacity = 65536;

        // Editor-only fixed storage is initialized before the measured recorders
        // start. Stamp when each sample index is FIRST OBSERVED by this poll;
        // ProfilerRecorder does not supply an invocation frame timestamp here.
        private sealed class MarkerObservationBuffer
        {
            public readonly int[] NativeFrames, FrameSamples;
            public readonly byte[] Passes;
            public int Count { get; private set; }

            public MarkerObservationBuffer(int capacity)
            {
                NativeFrames = new int[capacity];
                FrameSamples = new int[capacity];
                Passes = new byte[capacity];
            }

            public void Reset() { Count = 0; }

            public void Observe(ProfilerRecorder recorder, int nativeFrame, int frameSample, byte pass)
            {
                Require(recorder.Valid && !recorder.WrappedAround,
                    "MARKER_OBSERVATION_RECORDER_INVALID_OR_WRAPPED");
                int available = recorder.Count;
                Require(available >= Count && available <= NativeFrames.Length,
                    "MARKER_OBSERVATION_CAPACITY_OR_COUNT_CHANGED");
                for (int i = Count; i < available; i++)
                {
                    NativeFrames[i] = nativeFrame;
                    FrameSamples[i] = frameSample;
                    Passes[i] = pass;
                }
                Count = available;
            }
        }

        private static readonly MarkerObservationBuffer directorObservations = new MarkerObservationBuffer(DirectorMarkerCapacity);
        private static readonly MarkerObservationBuffer soundObservations = new MarkerObservationBuffer(SoundMarkerCapacity);
        private static readonly MarkerObservationBuffer publishObservations = new MarkerObservationBuffer(PublishMarkerCapacity);

        private static void ResetMarkerObservations()
        {
            directorObservations.Reset(); soundObservations.Reset(); publishObservations.Reset();
        }

        private static void ObserveProfilerMarkers(int nativeFrame, int frameSample, bool afterStop = false)
        {
            byte pass = afterStop ? (byte)2 : frameSample < 0 ? (byte)0 : (byte)1;
            directorObservations.Observe(directorRecorder, nativeFrame, frameSample, pass);
            soundObservations.Observe(soundRecorder, nativeFrame, frameSample, pass);
            publishObservations.Observe(publishRecorder, nativeFrame, frameSample, pass);
        }

        private static readonly byte[] measuredFatalKinds = new byte[100];
        private static bool measuredDeathsBound;
        private static int measuredHealsBefore;
        private const float StressRivalHealth = 1000000f;
        private static readonly float[] stressOriginalMaximum = new float[100];
        private static readonly float[] stressOriginalCurrent = new float[100];
        private static readonly bool[] stressDurabilityApplied = new bool[100];

        private static void PreserveNativeStressPopulation()
        {
            if (director == null || report.matchesObserved != 1 || phase > 7) return;
            if (rivals == null) rivals = (Array)Read(director, "rivals");
            for (int i = 0; i < rivals.Length; i++)
            {
                if (stressDurabilityApplied[i]) continue;
                var actor = rivals.GetValue(i) as Component;
                if (actor == null) continue;
                AarisOfflineHealth actorHealth = actor.GetComponent<AarisOfflineHealth>();
                Require(actorHealth != null && !actorHealth.IsDead, "STRESS_RIVAL_DIED_BEFORE_HEALTH_FIXTURE_" + i);
                stressOriginalMaximum[i] = actorHealth.MaximumHealth;
                stressOriginalCurrent[i] = actorHealth.CurrentHealth;
                rivalHealth[i] = actorHealth;
                Set(actorHealth, "maximumHealth", StressRivalHealth);
                Set(actorHealth, "current", StressRivalHealth);
                stressDurabilityApplied[i] = true;
                report.stressRivalHealthFixtures++;
            }
        }

        private static void CaptureRivalSimulationModes(bool before)
        {
            int virtualBodies = 0, dormant = 0, visibleBodies = 0, enabledCapsules = 0;
            for (int i = 0; i < rivals.Length; i++)
            {
                var actor = rivals.GetValue(i) as Component;
                if (actor == null) continue;
                if ((bool)Read(actor, "virtualBody")) virtualBodies++;
                if ((bool)Read(actor, "centrallyDormant")) dormant++;
                if ((bool)Read(actor, "HasVisibleBody")) visibleBodies++;
                var body = actor.GetComponent<CharacterController>();
                if (body != null && body.enabled && body.gameObject.activeInHierarchy) enabledCapsules++;
            }
            if (before)
            {
                report.virtualBodiesAtSampleStart = virtualBodies; report.dormantAtSampleStart = dormant;
                report.cameraVisibleBodiesAtSampleStart = visibleBodies; report.enabledCapsulesAtSampleStart = enabledCapsules;
            }
            else
            {
                report.virtualBodiesAtSampleEnd = virtualBodies; report.dormantAtSampleEnd = dormant;
                report.cameraVisibleBodiesAtSampleEnd = visibleBodies; report.enabledCapsulesAtSampleEnd = enabledCapsules;
            }
        }

        private static void RestoreNativeStressPopulation()
        {
            for (int i = 0; i < stressDurabilityApplied.Length; i++)
            {
                if (!stressDurabilityApplied[i]) continue;
                if (rivalHealth[i] != null)
                {
                    Set(rivalHealth[i], "maximumHealth", stressOriginalMaximum[i]);
                    Set(rivalHealth[i], "current", stressOriginalCurrent[i]);
                    report.stressRivalHealthRestored++;
                }
                stressDurabilityApplied[i] = false;
            }
        }

        private static void BeginMeasuredMatchContext()
        {
            Require(report.stressRivalHealthFixtures == 100, "STRESS_WINDOW_REQUIRES_100_GENUINELY_SPAWNED_RIVALS");
            CaptureRivalSimulationModes(true);
            report.matchElapsedAtSampleStart = director.MatchElapsed;
            report.zoneRadiusAtSampleStart = director.SafeZoneRadius;
            report.zoneCenterAtSampleStart = director.SafeZoneCenter;
            report.observerAtSampleStart = motor.transform.position;
            report.timeScaleDuringSample = Time.timeScale;
            measuredHealsBefore = report.fixtureHealthRestores;
            for (int i = 0; i < rivalHealth.Length; i++)
            {
                measuredFatalKinds[i] = byte.MaxValue;
                if (rivalHealth[i] == null) continue;
                rivalHealth[i].DamageReceived += ObserveMeasuredRivalDamage;
                rivalHealth[i].Died += ObserveMeasuredRivalDeath;
            }
            measuredDeathsBound = true;
        }

        private static void ObserveMeasuredRivalDamage(AarisOfflineHealth target, AarisDamageNotice notice)
        {
            if (!measuredDeathsBound) return;
            for (int i = 0; i < rivalHealth.Length; i++)
                if (rivalHealth[i] == target) { measuredFatalKinds[i] = (byte)notice.Kind; return; }
        }

        private static void ObserveMeasuredRivalDeath(AarisOfflineHealth target)
        {
            if (!measuredDeathsBound) return;
            for (int i = 0; i < rivalHealth.Length; i++)
            {
                if (rivalHealth[i] != target) continue;
                report.measuredDeaths++;
                switch (measuredFatalKinds[i])
                {
                    case (byte)AarisDamageKind.Bullet: report.measuredBulletDeaths++; break;
                    case (byte)AarisDamageKind.Zone: report.measuredZoneDeaths++; break;
                    case (byte)AarisDamageKind.Explosion: report.measuredExplosionDeaths++; break;
                    case (byte)AarisDamageKind.Impact: report.measuredImpactDeaths++; break;
                    default: report.measuredUnclassifiedDeaths++; break;
                }
                GameObject killer = target.KillingAttacker;
                if (killer != null && killer != motor.gameObject && killer.GetComponent<AarisOfflineHealth>() != null)
                    report.measuredRivalAttributedDeaths++;
                return;
            }
        }

        private static void EndMeasuredMatchContext()
        {
            CaptureRivalSimulationModes(false);
            report.matchElapsedAtSampleEnd = director.MatchElapsed;
            report.zoneRadiusAtSampleEnd = director.SafeZoneRadius;
            report.zoneCenterAtSampleEnd = director.SafeZoneCenter;
            report.observerAtSampleEnd = motor.transform.position;
            report.measuredObserverHealthRestores = report.fixtureHealthRestores - measuredHealsBefore;
            UnbindMeasuredRivalDeaths();
        }

        private static void UnbindMeasuredRivalDeaths()
        {
            if (!measuredDeathsBound) return;
            measuredDeathsBound = false;
            for (int i = 0; i < rivalHealth.Length; i++)
                if (rivalHealth[i] != null)
                {
                    rivalHealth[i].DamageReceived -= ObserveMeasuredRivalDamage;
                    rivalHealth[i].Died -= ObserveMeasuredRivalDeath;
                }
        }

        private static AarisAudioDirector supplyAudio;
        private static GameObject supplyPlane;
        private static float observedFlybyDeadline;
        private static int observedFlybyDispatches, observedFlybyPositions;
        private static int observedFlybySlot = -1;
        private static AudioSource observedFlybyVoice;

        private static void BeginSupplyAudioObservation()
        {
            supplyAudio = motor.GetComponent<AarisAudioDirector>();
            Require(supplyAudio != null, "PRODUCTION_AUDIO_DIRECTOR_MISSING");
            supplyPlane = (GameObject)Read(supply, "plane");
            Require(supplyPlane != null && supplyPlane.activeInHierarchy, "SCHEDULED_SUPPLY_AIRCRAFT_MISSING");
            observedFlybyDeadline = (float)Read(supply, "nextFlybyAudioAt");
            observedFlybyDispatches = observedFlybyPositions = 0;
            observedFlybySlot = -1; observedFlybyVoice = null;
            // Put the native listener at the scheduler's validated open cargo
            // point for this isolated spatial-audio fixture, after profiling.
            // No actor, plane, voice, dispatch clock or clip is fabricated.
            PlacePlayer(supply.LandingPosition + Vector3.up * .1f);
        }

        private static void ObserveSupplyAudio()
        {
            float deadline = (float)Read(supply, "nextFlybyAudioAt");
            if (deadline <= observedFlybyDeadline) return;
            observedFlybyDeadline = deadline;
            observedFlybyDispatches++;
            float flight = Time.time - (float)Read(supply, "flyoverStarted");
            int slot = (int)Read(supplyAudio, "flyoverVoiceSlot");
            if (flight < 1f || flight >= 17f || slot < 0 ||
                (supplyPlane.transform.position - supplyAudio.transform.position).sqrMagnitude > 550f * 550f) return;
            var voices = (AudioSource[])Read(supplyAudio, "voices");
            var keys = (string[])Read(supplyAudio, "voiceKeys");
            int first = (int)Read(typeof(AarisAudioDirector), "LocalVoiceCount");
            int limit = (int)Read(typeof(AarisAudioDirector), "WorldStepVoiceStart");
            Require(slot >= first && slot < limit && slot < voices.Length, "FLYOVER_BORROWED_NONSPATIAL_VOICE");
            AudioSource voice = voices[slot];
            Require(voice != null && voice.clip != null && keys[slot] == "plane_engine_loop" &&
                voice.clip.name == "plane_engine_loop" && Mathf.Approximately(voice.spatialBlend, 1f) &&
                Mathf.Approximately(voice.minDistance, 40f) && Mathf.Approximately(voice.maxDistance, 550f) &&
                voice.rolloffMode == AudioRolloffMode.Linear && !voice.loop,
                "FLYOVER_VOICE_MISSING_AUTHORED_CLIP_OR_SPATIAL_CONFIGURATION");
            Require((voice.transform.position - supplyPlane.transform.position).sqrMagnitude < .01f,
                "FLYOVER_VOICE_DID_NOT_FOLLOW_AIRCRAFT_AT_DISPATCH");
            if (observedFlybyVoice != null && observedFlybyVoice == voice) observedFlybyPositions++;
            observedFlybyVoice = voice; observedFlybySlot = slot;
        }

        private static void VerifySupplyAudioObservation()
        {
            report.supplyAudioDispatches = observedFlybyDispatches;
            report.supplyAudioTrackedPositions = observedFlybyPositions;
            report.supplyAudioVoiceSlot = observedFlybySlot;
            Check(observedFlybyDispatches >= 20 && observedFlybyPositions >= 2 && observedFlybyVoice != null,
                "Real aircraft updates one pooled spatial voice with its authored engine clip",
                "dispatches=" + observedFlybyDispatches + "; tracked positions=" + observedFlybyPositions +
                "; native AudioSource configuration only, no audible-device claim");
            Check(!supplyPlane.activeSelf && (int)Read(supplyAudio, "flyoverVoiceSlot") == -1,
                "Aircraft exit stops and releases its borrowed flyover voice");
        }
    }
}
#endif
