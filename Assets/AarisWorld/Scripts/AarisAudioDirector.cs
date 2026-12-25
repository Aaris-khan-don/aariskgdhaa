using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Aaris.MapReview
{
    /// <summary>
    /// Small, offline, event-aware 3D mixer for the saved player.
    /// Uses the EXISTING movement, drop, combat and vehicle authorities.
    /// Missing clips are silent; no downloads, Update-time Resources.Load,
    /// duplicate controllers, networking or per-shot GameObject allocations.
    /// </summary>
    [DisallowMultipleComponent, DefaultExecutionOrder(900)]
    public sealed class AarisAudioDirector : MonoBehaviour
    {
        // Six local voices: hit confirmation, two weapon tails, three
        // equipment/movement voices. Ten spatial voices include two reserved
        // nearby-footstep channels. Every combat source/filter is built in Awake.
        private const int VoiceCount = 16;
        private const int LocalVoiceCount = 6;
        private const int WorldStepVoiceStart = 14;
        private const int WorldStepVoiceCount = 2;
        private const float GunshotAudibleDistance = 180f;
        private const float TacticalAudioDistance = 35f;
        private const float GrenadeAudibleDistance = 76f;
        // Fixed-size timed cue queue: zero allocations when automatic guns fire.
        private struct TimedCue
        {
            public string Key;
            public Vector3 Position;
            public float At, Volume;
            public bool Local;
        }
        private readonly TimedCue[] scheduled = new TimedCue[16];
        // Most frames have no due audio cue. Track the next deadline so a
        // quiet player does not poll all 16 slots at every display refresh.
        private float nextScheduledAt = float.PositiveInfinity;
        private static AarisAudioDirector instance;
        private static readonly string[] Keys =
        {
            "plane_engine_loop", "jump_whoosh", "wind_rush_loop",
            "canopy_glide_loop", "parachute_open", "parachute_land",
            // Load player-confirmation speech first in Android's deferred
            // sequence. It is not needed for the cold drop frame, but must be
            // resident before the player can reasonably reach the first fight.
            "first_kill", "one_more_kill",
            "grenade_pin", "grenade_throw", "grenade_bounce", "grenade_boom", "grenade_tick", "vehicle_boom",
            "step_dirt", "step_road",
            "step_water", "jump_start", "land_thud", "smg_shot",
            "ar_shot", "battle_rifle_shot", "sniper_shot", "shotgun_shot",
            "bolt_reload", "shell_drop", "bullet_impact", "punch_hit",
            "car_start", "car_engine_loop", "tire_skid", "car_crash", "gloo_deploy",
            "door_swing"
        };
        public static IReadOnlyList<string> RequiredCueKeys => Keys;
        private readonly Dictionary<string, AudioClip> clips = new Dictionary<string, AudioClip>(32);
        private readonly AudioSource[] voices = new AudioSource[VoiceCount];
        private readonly AudioLowPassFilter[] voiceFilters = new AudioLowPassFilter[VoiceCount];
        private readonly int[] voicePriorities = new int[VoiceCount];
        private readonly double[] voiceStartedAt = new double[VoiceCount];
        private readonly double[] voiceUntil = new double[VoiceCount];
        private double lastDspTime;
        private readonly float[] voiceGains = new float[VoiceCount];
        private readonly string[] voiceKeys = new string[VoiceCount];
        private const float LocalMixCeiling = .62f;
        private float localMixScale = 1f, localMixGain;
        private double nextLocalMixAt = double.PositiveInfinity;
        // All original generated cues are created once, never from a shot.
        private readonly AudioClip[] combatCueClips = new AudioClip[5];
        private AudioClip eliminationCue;
        private float lastHitCueAt = -10f, lastHeadshotCueAt = -10f;
        private float lastEmptyCueAt = -10f, lastImpactCueAt = -10f;
        // Contact samples reuse the director's existing 100 logical slots.
        // At most two actual ground probes may be accepted per display frame.
        private readonly Transform[] rivalStepActors = new Transform[100];
        private readonly Vector3[] rivalStepPositions = new Vector3[100];
        private readonly float[] rivalStepDistances = new float[100];
        private readonly float[] rivalStepTimes = new float[100];
        private int rivalStepFrame = -1, rivalStepAdmissions;
        private readonly AudioClip[] grassFoley = new AudioClip[5];
        private readonly AudioClip[] concreteFoley = new AudioClip[5];
        private readonly AudioClip[] punchFoley = new AudioClip[3];
        private AudioClip softLandingFoley, metalImpactFoley;
        private AudioClip bulletPassbyClip;
        private float lastBulletPassbyAt = -10f;
        private const float BulletPassbyInterval = .09f;
        private GameObject audioRoot;
        private AarisThirdPersonPlayer player;
        private AarisBattleActions combat;
        private AarisVehicleSession vehicle;
        private AarisOfflineDrop drop;
        private CharacterController capsule;
        private AudioSource planeLoop, windLoop, engineLoop;
        private int flyoverVoiceSlot = -1;
        private const string ForestAirKey = "SFX/forest_air_loop";
        private const string ForestRustleKey = "SFX/forest_rustle_loop";
        private const string ForestTreeIndexKey = "SFX/forest_rustle_trees";
        private AudioSource forestAir, forestRustle;
        private AudioLowPassFilter forestAirFilter;
        private Coroutine forestLoad;
#if UNITY_ANDROID && !UNITY_EDITOR
        private Coroutine stagedAudioLoad;
        private bool stagedAudioComplete;
#endif
        private bool forestMayLoad, forestLoaded, forestAirPlaying, forestRustlePlaying;
        private float nextForestVoiceCheck, nextForestLoad;
        private Vector3 sampledForestEar, sampledTree;
        private float nextTreeSample, sampledRustle;
        private float forestAirPan, forestAirPitch = 1f, forestAirCutoff = 3300f;
        private AarisWindTreeIndex forestTrees;
        private AudioListener forestListener;
        private Camera forestListenerCamera;
        private float nextForestListenerSearch, forestAirVolume, forestRustleVolume;
        private const float FoliageReleaseSeconds = 0.72f;
        private const float FoliageReleaseRange = 26f;
        private double foliageReleaseStartedAt;
        private Vector3 foliageReleasePosition;
        private float foliageReleaseGain;
        private readonly bool[] explosionVoice = new bool[VoiceCount];
        private const float WorldMixCeiling = 0.58f;
        private readonly float[] worldVoiceGains = new float[VoiceCount];
        private readonly double[] worldVoiceUntil = new double[VoiceCount];
        private float worldMixScale = 1f, worldStepMixScale = 1f, grenadeMixScale = 1f;
        private double nextWorldMixAt = double.PositiveInfinity;
        private AarisOfflineDrop.DropPhase lastDropPhase;
        private bool hasDropPhase, wasDriving;
        // These three loop sources are owned only by this director. Once
        // a silent fade has fully settled, avoid native getters every frame.
        // Entering flight/driving invalidates the matching settled state.
        private bool dropLoopsSettled = true, engineLoopSettled = true;
        private bool planeFadeComplete;
        private float previousY, previousJump = -10f, previousLand = -10f;
        private float stepDistance, lastSkidAt = -10f, lastCrashAt = -10f;
        private AarisBattleActions.PlayerStance lastFootstepStance = AarisBattleActions.PlayerStance.Standing;
        private int nextLocalVoice, nextWorldVoice = LocalVoiceCount;
        // Gunshot pitch variation must not advance Unity's global gameplay RNG.
        // This stream only affects audio presentation, not loot or AI choices.
        private uint gunshotPitchSeed = 0xC2B2AE35u;

        private float NextGunshotPitch()
        {
            gunshotPitchSeed = unchecked(
                gunshotPitchSeed * 1664525u + 1013904223u);
            return .96f + (gunshotPitchSeed & 0x00FFFFFFu) *
                (1f / 16777216f) * .08f;
        }
        private int NextFoleyVariant(int count)
        {
            gunshotPitchSeed = unchecked(gunshotPitchSeed * 1664525u + 1013904223u);
            return (int)((gunshotPitchSeed >> 8) % (uint)count);
        }
        private int vehicleGear = 1;
        private Vector3 previousPosition;
        private float nextOptionalComponentRefresh;

        private static AudioSource MakeSource(Transform parent, string name)
        {
            var obj = new GameObject(name);
            obj.transform.SetParent(parent, false);
            var source = obj.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = 1f;
            source.rolloffMode = AudioRolloffMode.Logarithmic;
            source.minDistance = 3f;
            source.maxDistance = 65f;
            source.dopplerLevel = 0f;
            source.priority = 180;
            return source;
        }

        private void Awake()
        {
            if (instance != null && instance != this) { enabled = false; return; }
            instance = this;
            player = GetComponent<AarisThirdPersonPlayer>();
            combat = GetComponent<AarisBattleActions>();
            vehicle = GetComponent<AarisVehicleSession>();
            drop = GetComponent<AarisOfflineDrop>();
            capsule = GetComponent<CharacterController>();
            // Cold-start Android only needs the airborne/drop cues immediately.
            // Keep their original clips ready before the first playable frame.
            // Everything else remains identical but is loaded one request per
            // frame after the first render, avoiding dozens of synchronous
            // decompressions during an already busy scene boot.
            foreach (string key in Keys)
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                if (!IsImmediateStartupCue(key)) continue;
#endif
                clips[key] = Resources.Load<AudioClip>("SFX/" + key);
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            stagedAudioLoad = StartCoroutine(LoadAndroidAudioAcrossFrames());
#else
            LoadOptionalFoleySynchronously();
#endif
            // One original, short mono cue is synthesized at startup. No clip,
            // sample array, coroutine or audio source is created by gunfire.
            bulletPassbyClip = CreateBulletPassbyClip();
            combatCueClips[0] = CreateCombatCue("Aaris Hit Tick", 0, .045f);
            combatCueClips[1] = CreateCombatCue("Aaris Headshot Crack", 1, .095f);
            combatCueClips[2] = CreateCombatCue("Aaris Empty Magazine", 2, .055f);
            combatCueClips[3] = CreateCombatCue("Aaris Magazine Latch", 3, .085f);
            combatCueClips[4] = CreateCombatCue("Aaris Interior Footfall", 4, .12f);
            eliminationCue = CreateCombatCue("Aaris Elimination Confirm", 5, .12f);
            // A playable character always installs the battle director. It
            // indexes the whole scene after adding the player's health, before
            // the first footstep. A standalone audio rig still owns its scan.
            if (player == null || !player.isActiveAndEnabled)
                AarisCombatSurfaceResolver.Prewarm();
            audioRoot = new GameObject("Aaris Audio Voices (16 pooled)");
            for (int i = 0; i < voices.Length; i++)
            {
                bool local = i < LocalVoiceCount;
                voices[i] = MakeSource(audioRoot.transform,
                    (local ? "Local SFX Voice " : "World SFX Voice ") + i);
                voices[i].spatialBlend = local ? 0f : 1f;
                if (!local)
                {
                    voiceFilters[i] = voices[i].gameObject.AddComponent<AudioLowPassFilter>();
                    voiceFilters[i].lowpassResonanceQ = 1f;
                    voiceFilters[i].cutoffFrequency = 22000f;
                    voiceFilters[i].enabled = false;
                }
            }
            planeLoop = MakeSource(audioRoot.transform, "Plane Engine Loop");
            windLoop = MakeSource(audioRoot.transform, "Drop Wind Loop");
            engineLoop = MakeSource(audioRoot.transform, "Vehicle Engine Loop");
            engineLoop.priority = 48; // local vehicle engine must survive world-voice virtualization
            planeLoop.loop = windLoop.loop = engineLoop.loop = true;
            // These loops represent the local player's occupied vehicle or canopy.
            // Keep them audible at the different camera offsets for each mode.
            planeLoop.spatialBlend = windLoop.spatialBlend = engineLoop.spatialBlend = 0f;
#if !UNITY_ANDROID || UNITY_EDITOR
            forestMayLoad = true;
#endif
            previousY = transform.position.y;
            previousPosition = transform.position;
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private void OnEnable()
        {
            if (instance == this && !stagedAudioComplete && stagedAudioLoad == null)
                stagedAudioLoad = StartCoroutine(LoadAndroidAudioAcrossFrames());
        }
#endif

        private void LoadOptionalFoleySynchronously()
        {
            for (int i = 0; i < grassFoley.Length; i++)
            {
                string number = i.ToString("000");
                grassFoley[i] = Resources.Load<AudioClip>("SFX/CC0/footstep_grass_" + number);
                concreteFoley[i] = Resources.Load<AudioClip>("SFX/CC0/footstep_concrete_" + number);
            }
            for (int i = 0; i < punchFoley.Length; i++)
                punchFoley[i] = Resources.Load<AudioClip>(
                    "SFX/CC0/impactPunch_medium_" + i.ToString("000"));
            softLandingFoley = Resources.Load<AudioClip>("SFX/CC0/impactSoft_heavy_000");
            metalImpactFoley = Resources.Load<AudioClip>("SFX/CC0/impactMetal_light_000");
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private static bool IsImmediateStartupCue(string key)
        {
            return key == "plane_engine_loop" || key == "jump_whoosh" ||
                   key == "wind_rush_loop" || key == "canopy_glide_loop" ||
                   key == "parachute_open" || key == "parachute_land" || key == "grenade_boom" ||
                   key == "grenade_tick" || key == "car_engine_loop" || key == "vehicle_boom";
        }

        // One Android audio staging pipeline. Both base cues and optional
        // variants retain their original source, codec and volume. Waiting
        // for each request before starting the next prevents memory/I/O bursts.
        private IEnumerator LoadAndroidAudioAcrossFrames()
        {
            yield return null; // let URP render the native terrain first
            foreach (string key in Keys)
            {
                if (IsImmediateStartupCue(key)) continue;
                if (clips.ContainsKey(key)) continue;
                ResourceRequest request = Resources.LoadAsync<AudioClip>(
                    "SFX/" + key);
                // Gameplay cues start without waiting for optional assets.
                // Only cosmetic native integration yields to this import.
                AarisMobileStreamingFrameGate.TrackEssentialAudioLoad(request);
                yield return request;
                clips[key] = request.asset as AudioClip;
                yield return null; // bound native audio integration per frame
            }
            // All base sounds are now ready; load extra Foley variants last.
            forestMayLoad = true;
            // Serialize the two ambience loops ahead of optional footstep
            // variants. All three assets still use the shared import gate.
            if (AarisLandscapeWind.Active != null && !forestLoaded && forestLoad == null)
            {
                forestLoad = StartCoroutine(LoadForestAmbience());
                yield return forestLoad;
            }
            yield return LoadOptionalFoleyAcrossFrames();
            stagedAudioComplete = isActiveAndEnabled;
            stagedAudioLoad = null;
        }

        // The thirty authored base cues remain essential and are prewarmed
        // in their original order. Only OPTIONAL CC0 Foley variants compete
        // with car, bike, rival and house native imports on low-RAM Android.
        // A blocked request is retried rather than deleting the sound.
        private enum FoleyGroup { Grass, Concrete, Punch, SoftLanding, MetalImpact }

        private IEnumerator LoadOptionalFoleyAsset(
            string path, FoleyGroup group, int index = 0)
        {
            ResourceRequest request = null;
            while (isActiveAndEnabled && request == null)
            {
                request = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<AudioClip>(
                    path);
                if (request == null) yield return null;
            }
            if (!isActiveAndEnabled) yield break;
            yield return request;
            if (!isActiveAndEnabled) yield break;
            AudioClip clip = request.asset as AudioClip;
            switch (group)
            {
                case FoleyGroup.Grass: grassFoley[index] = clip; break;
                case FoleyGroup.Concrete: concreteFoley[index] = clip; break;
                case FoleyGroup.Punch: punchFoley[index] = clip; break;
                case FoleyGroup.SoftLanding: softLandingFoley = clip; break;
                case FoleyGroup.MetalImpact: metalImpactFoley = clip; break;
            }
            // Even a completed native audio request must not be followed by
            // another optional import during the same rendered frame.
            yield return null;
        }

        private IEnumerator LoadOptionalFoleyAcrossFrames()
        {
            yield return null;
            for (int i = 0; i < grassFoley.Length; i++)
            {
                string number = i.ToString("000");
                if (grassFoley[i] == null)
                    yield return LoadOptionalFoleyAsset(
                        "SFX/CC0/footstep_grass_" + number, FoleyGroup.Grass, i);
                if (concreteFoley[i] == null)
                    yield return LoadOptionalFoleyAsset(
                        "SFX/CC0/footstep_concrete_" + number, FoleyGroup.Concrete, i);
            }
            for (int i = 0; i < punchFoley.Length; i++)
                if (punchFoley[i] == null)
                    yield return LoadOptionalFoleyAsset(
                        "SFX/CC0/impactPunch_medium_" + i.ToString("000"),
                    FoleyGroup.Punch, i);
            if (softLandingFoley == null)
                yield return LoadOptionalFoleyAsset(
                    "SFX/CC0/impactSoft_heavy_000", FoleyGroup.SoftLanding);
            if (metalImpactFoley == null)
                yield return LoadOptionalFoleyAsset(
                    "SFX/CC0/impactMetal_light_000", FoleyGroup.MetalImpact);
        }
#endif

        private AudioClip GetClip(string name)
        {
            if (name == "kill_confirm") return eliminationCue;
            if (name == "bullet_passby") return bulletPassbyClip;
            if (name == "hit_tick") return combatCueClips[0];
            if (name == "headshot_crack") return combatCueClips[1];
            if (name == "empty_magazine") return combatCueClips[2];
            if (name == "magazine_latch") return combatCueClips[3];
            if (name == "step_indoor" || name == "step_wood") return combatCueClips[4];
            AudioClip[] variants = name == "step_grass" ? grassFoley :
                name == "step_road" ? concreteFoley :
                name == "punch_hit" ? punchFoley : null;
            if (variants != null)
            {
                AudioClip selected = variants[NextFoleyVariant(variants.Length)];
                if (selected != null) return selected;
            }
            if (name == "land_thud" && softLandingFoley != null)
                return softLandingFoley;
            // Direct starts and rapid rematches may beat the Android load
            // queue. Reuse resident short cues until the real clips arrive.
            if (name == "vehicle_boom" &&
                (!clips.TryGetValue(name, out AudioClip wreck) || wreck == null))
                name = "grenade_boom";
            if (name == "grenade_pin" || name == "grenade_throw" || name == "grenade_bounce" ||
                name == "grenade_tick")
            {
                if (clips.TryGetValue(name, out AudioClip grenade) && grenade != null) return grenade;
                if (name == "grenade_throw" && clips.TryGetValue("jump_whoosh", out AudioClip air) &&
                    air != null) return air;
                if (name == "grenade_bounce" && metalImpactFoley != null) return metalImpactFoley;
                return combatCueClips[3];
            }
            if (name == "impact_metal")
            {
                if (metalImpactFoley != null) return metalImpactFoley;
                name = "bullet_impact";
            }
            if (name == "impact_soil")
            {
                if (softLandingFoley != null) return softLandingFoley;
                name = "bullet_impact";
            }
            if (name == "impact_wood") return combatCueClips[4];
            if (name == "impact_water") name = "step_water";
            if (name == "step_grass") name = "step_dirt";
            return clips.TryGetValue(name, out AudioClip value) ? value : null;
        }

        private static bool IsGunshot(string key) =>
            key == "smg_shot" || key == "ar_shot" || key == "battle_rifle_shot" ||
            key == "sniper_shot" || key == "shotgun_shot";

        private static bool IsFootstep(string key) =>
            key == "step_dirt" || key == "step_grass" || key == "step_road" ||
            key == "step_water" || key == "step_indoor" || key == "step_wood";

        private static bool IsConfirmation(string key) =>
            key == "hit_tick" || key == "headshot_crack";

        // Incidental effects may fill a free voice, but can never evict a shot,
        // nearby footfall, hit confirmation or the body of an explosion.
        private static bool IsLowPriorityCue(string key) =>
            key == "shell_drop" || key == "bullet_passby" || key == "grenade_bounce";

        private static bool IsLocalCue(string key) =>
            IsGunshot(key) || IsFootstep(key) || IsConfirmation(key) ||
            key == "empty_magazine" || key == "magazine_latch" ||
            key == "bolt_reload" || key == "punch_hit" ||
            key == "jump_start" || key == "land_thud" || key == "jump_whoosh" ||
            key == "parachute_open" || key == "parachute_land" ||
            key == "grenade_pin" || key == "grenade_throw" ||
            key == "car_start" || key == "gloo_deploy" ||
            key == "kill_confirm" ||
            key == "first_kill" || key == "one_more_kill";

        // Lower numbers mean more important, matching AudioSource.priority.
        // The same policy controls our explicit stealing, so Unity priority
        // alone cannot let a distant shot cut off a nearby warning.
        internal static int CombatCuePriority(string key, bool local, float distance)
        {
            if (key == "headshot_crack") return 12;
            if (key == "kill_confirm") return 16;
            if (key == "hit_tick") return 18;
            if (local && IsGunshot(key)) return 24;
            if (key == "first_kill" || key == "one_more_kill") return 32;
            if (key == "empty_magazine") return 40;
            if (key == "magazine_latch" || key == "bolt_reload") return local ? 44 : 130;
            if (IsFootstep(key)) return local ? 70 : 54 + (int)Mathf.Clamp(distance, 0f, 35f);
            if (key == "grenade_boom" || key == "vehicle_boom") return 72;
            if (key == "grenade_tick") return 78;
            if (key == "grenade_throw") return distance <= 10f ? 76 : 120;
            if (key == "grenade_bounce" && distance <= 24f) return 84;
            if (IsGunshot(key)) return distance <= TacticalAudioDistance
                ? 90 + (int)(distance * .5f) : 148 + (int)Mathf.Min(distance * .4f, 48f);
            if (IsLowPriorityCue(key)) return 225;
            return local ? 96 : 190;
        }

        private void ObserveAudioClock(double now)
        {
            // Audio device changes can restart the DSP clock. Deadlines from
            // the previous clock must not reserve silent sources for minutes.
            if (now < lastDspTime)
            {
                for (int i = 0; i < voices.Length; i++)
                {
                    bool playing = voices[i] != null && voices[i].isPlaying;
                    voiceStartedAt[i] = now - .03d;
                    voiceUntil[i] = playing ? now + .022d : 0d;
                    worldVoiceUntil[i] = voiceUntil[i];
                    if (playing) continue;
                    explosionVoice[i] = false;
                    voiceKeys[i] = null;
                }
                nextLocalMixAt = nextWorldMixAt = now;
            }
            lastDspTime = now;
        }

        private bool VoiceBusy(int index, double now)
        {
            AudioSource voice = voices[index];
            if (voice == null) return false;
            // A source may not have reached its first DSP block during a
            // same-frame 100-bot volley. Reserve its initial attack explicitly.
            // During that reservation the answer is independent of native
            // playback. Outside it always poll, including early clip ends.
            return (voiceKeys[index] != null && voiceUntil[index] > now &&
                now - voiceStartedAt[index] < .03d) || voice.isPlaying;
        }

        private int SelectVoice(int start, int count, int cursor, int priority,
            bool incidental, double now)
        {
            if (cursor < start || cursor >= start + count) cursor = start;
            for (int offset = 0; offset < count; offset++)
            {
                int candidate = start + (cursor - start + offset) % count;
                if (voices[candidate] != null && !VoiceBusy(candidate, now)) return candidate;
            }
            if (incidental) return -1;
            int selected = -1, worstPriority = -1;
            double oldest = double.PositiveInfinity;
            for (int offset = 0; offset < count; offset++)
            {
                int candidate = start + (cursor - start + offset) % count;
                if (voices[candidate] == null || explosionVoice[candidate]) continue;
                int incumbent = voicePriorities[candidate];
                if (priority > incumbent ||
                    (priority == incumbent && now - voiceStartedAt[candidate] < .03d)) continue;
                if (incumbent > worstPriority ||
                    (incumbent == worstPriority && voiceStartedAt[candidate] < oldest))
                {
                    selected = candidate;
                    worstPriority = incumbent;
                    oldest = voiceStartedAt[candidate];
                }
            }
            return selected;
        }

        private void OneShot(string name, Vector3 point, float volume = 1f,
            float pitch = 1f, bool forceWorld = false)
        {
            if (!isActiveAndEnabled || Time.timeScale <= 0f ||
                !AarisLeafMotion.Finite(point) || !float.IsFinite(pitch) || !float.IsFinite(volume)) return;
            bool local = IsLocalCue(name) && !forceWorld;
            bool shot = IsGunshot(name), footstep = IsFootstep(name);
            bool explosion = name == "grenade_boom" || name == "vehicle_boom";
            bool grenade = !local && (explosion || name == "grenade_throw" || name == "grenade_bounce" || name == "grenade_tick");
            AudioListener ear = grenade ? FindActiveListener() : null;
            float distanceSquared = local ? 0f :
                (point - (ear != null ? ear.transform.position : transform.position)).sqrMagnitude;
            float range = shot ? GunshotAudibleDistance : footstep ? TacticalAudioDistance :
                explosion ? GrenadeAudibleDistance : grenade ? 42f : 65f;
            if (!local && (grenade ? distanceSquared >= range * range : distanceSquared > range * range))
                return;
            AudioClip clip = GetClip(name);
            if (clip == null) return;
            int frequency = clip.frequency;
            int samples = clip.samples;
            if (frequency <= 0 || samples <= 0) return;
            float distance = local ? 0f : Mathf.Sqrt(distanceSquared);
            int start, count;
            if (local)
            {
                start = IsConfirmation(name) ? 0 : shot ? 1 : 3;
                count = IsConfirmation(name) ? 1 : shot ? 2 : 3;
            }
            else
            {
                start = footstep ? WorldStepVoiceStart : LocalVoiceCount;
                count = footstep ? WorldStepVoiceCount : WorldStepVoiceStart - LocalVoiceCount;
            }
            double now = AudioSettings.dspTime;
            ObserveAudioClock(now);
            int priority = CombatCuePriority(name, local, distance);
            bool importantImpact = name == "grenade_bounce" && distance <= 24f && volume >= .36f;
            int selected = SelectVoice(start, count, local ? nextLocalVoice : nextWorldVoice,
                priority, IsLowPriorityCue(name) && !importantImpact, now);
            if (selected < 0) return;
            AudioSource voice = voices[selected];
            if (local) nextLocalVoice = start + (selected - start + 1) % count;
            else nextWorldVoice = start + (selected - start + 1) % count;
            if (voice.isPlaying) voice.Stop();
            voice.transform.position = point;
            voice.pitch = Mathf.Clamp(pitch, .75f, 1.3f);
            voice.clip = clip;
            voice.priority = priority;
            voice.rolloffMode = grenade ? AudioRolloffMode.Linear : AudioRolloffMode.Logarithmic;
            voice.minDistance = explosion ? 4f : footstep ? 2f : 3f;
            voice.maxDistance = range;
            float distanceBlend = shot && !local
                ? Mathf.InverseLerp(TacticalAudioDistance, 120f, distance) : 0f;
            AudioLowPassFilter filter = voiceFilters[selected];
            if (filter != null)
            {
                bool filtered = distanceBlend > 0f;
                filter.cutoffFrequency = filtered ? Mathf.Lerp(9000f, 1600f, distanceBlend) : 22000f;
                filter.enabled = filtered;
            }
            float gain = Mathf.Clamp01(volume) * Mathf.Lerp(1f, .52f, distanceBlend);
            voiceKeys[selected] = name;
            voicePriorities[selected] = priority;
            voiceStartedAt[selected] = now;
            voiceUntil[selected] = now + (double)samples / (frequency * voice.pitch);
            voiceGains[selected] = gain;
            explosionVoice[selected] = explosion;
            if (local)
            {
                UpdateLocalHeadroom(now, 0f, selected);
                voice.volume = gain * localMixScale;
            }
            else
            {
                worldVoiceGains[selected] = gain;
                worldVoiceUntil[selected] = voiceUntil[selected];
            }
            // Reserve gain before starting this cue, including an entire volley
            // in one frame. This bounds the combat bus, not an unmeasured
            // hardware output limiter or a promise about every source in scene.
            UpdateWorldHeadroom(now, 0f, selected);
            if (!local) voice.volume = gain * WorldScale(selected);
            voice.Play();
        }

        private void UpdateLocalHeadroom(double now, float recovery, int startingVoice = -1)
        {
            float total = 0f;
            double deadline = double.PositiveInfinity;
            for (int i = 0; i < LocalVoiceCount; i++)
            {
                // Zero means never started or already retired. Only a live
                // reservation reaching its deadline can have a DSP tail.
                if (voiceUntil[i] <= 0d) continue;
                if (voiceUntil[i] <= now)
                {
                    if (voices[i] == null || !voices[i].isPlaying)
                    { voiceUntil[i] = 0d; continue; }
                    voiceUntil[i] = now + .022d;
                }
                total += voiceGains[i];
                deadline = Math.Min(deadline, voiceUntil[i]);
            }
            float target = LocalMixCeiling / Mathf.Max(LocalMixCeiling, total);
            float next = target < localMixScale ? target : Mathf.MoveTowards(localMixScale, target, recovery);
            nextLocalMixAt = next < target ? now : deadline;
            localMixGain = total * next;
            if (next != localMixScale)
            {
                localMixScale = next;
                // OneShot applies the final gain to the starting voice before Play.
                for (int i = 0; i < LocalVoiceCount; i++)
                    if (i != startingVoice && voiceUntil[i] > now && voices[i] != null)
                        voices[i].volume = voiceGains[i] * localMixScale;
            }
            nextWorldMixAt = now;
        }

        internal static void FoliageRelease(Vector3 position, float intensity)
        {
            AarisAudioDirector director = instance;
            if (director == null || !director.isActiveAndEnabled || director.forestRustle == null ||
                !AarisLeafMotion.Finite(position) || !AarisLeafMotion.Finite(intensity) || intensity <= 0f) return;
            double now = AarisFoliageReactions.Now;
            double age = now - director.foliageReleaseStartedAt;
            if (director.foliageReleaseGain > 0f && age >= 0d && age < FoliageReleaseSeconds) return;
            AudioListener listener = director.FindActiveListener();
            if (listener == null || (listener.transform.position - position).sqrMagnitude >=
                FoliageReleaseRange * FoliageReleaseRange) return;
            // Route releases through the dedicated rustle bed. A volley can
            // fill every combat channel without dropping the canopy response.
            director.foliageReleaseStartedAt = now;
            director.foliageReleasePosition = position;
            director.foliageReleaseGain = 0.065f + 0.105f * Mathf.Clamp01(intensity);
        }

        private bool GrenadeVoice(int index) => explosionVoice[index] ||
            voiceKeys[index] == "grenade_throw" || voiceKeys[index] == "grenade_bounce" || voiceKeys[index] == "grenade_tick";

        private float WorldScale(int index) => index >= WorldStepVoiceStart ? worldStepMixScale :
            GrenadeVoice(index) ? grenadeMixScale : worldMixScale;

        private void UpdateWorldHeadroom(double now, float recovery, int startingVoice = -1)
        {
            float total = 0f, footstepTotal = 0f, grenadeTotal = 0f;
            // Reuse this pass's classification across the 16 pooled voices.
            int grenadeSlots = 0;
            double deadline = double.PositiveInfinity;
            for (int i = LocalVoiceCount; i < VoiceCount; i++)
            {
                double end = worldVoiceUntil[i];
                if (end <= now)
                {
                    AudioSource voice = voices[i];
                    if (end <= 0d || voice == null || !voice.isPlaying)
                    {
                        worldVoiceUntil[i] = 0d;
                        continue;
                    }
                    // DSP block scheduling may finish after the clip's nominal duration.
                    worldVoiceUntil[i] = end = now + 0.022d;
                }
                if (i >= WorldStepVoiceStart) footstepTotal += worldVoiceGains[i];
                else if (GrenadeVoice(i))
                {
                    grenadeSlots |= 1 << i;
                    grenadeTotal += worldVoiceGains[i];
                }
                else total += worldVoiceGains[i];
                deadline = Math.Min(deadline, end);
            }
            // Reserve actual gain as well as voices for nearby footsteps.
            // Eight distant shots must not normalize these warnings down by
            // the sum of their unattenuated source gains.
            float budget = Mathf.Max(.12f, .88f - localMixGain);
            float stepCeiling = Mathf.Min(.22f, budget * .5f);
            float stepTarget = stepCeiling / Mathf.Max(stepCeiling, footstepTotal);
            float nextStep = stepTarget < worldStepMixScale ? stepTarget :
                Mathf.MoveTowards(worldStepMixScale, stepTarget, recovery);
            float ceiling = Mathf.Min(WorldMixCeiling,
                Mathf.Max(.08f, budget - footstepTotal * nextStep));
            // Keep spatial warnings intelligible during a full volley. Share
            // the existing ceiling after footsteps, never add gain above it.
            float grenadeCeiling = Mathf.Max(ceiling * .54f, ceiling - total);
            float grenadeTarget = grenadeCeiling / Mathf.Max(grenadeCeiling, grenadeTotal);
            float nextGrenade = grenadeTarget < grenadeMixScale ? grenadeTarget :
                Mathf.MoveTowards(grenadeMixScale, grenadeTarget, recovery);
            float remainder = Mathf.Max(0f, ceiling - grenadeTotal * nextGrenade);
            float target = total > remainder ? remainder / total : 1f;
            float next = target < worldMixScale ? target : Mathf.MoveTowards(worldMixScale, target, recovery);
            nextWorldMixAt = next < target || nextStep < stepTarget || nextGrenade < grenadeTarget
                ? now : deadline;
            bool shotsChanged = next != worldMixScale;
            bool stepsChanged = nextStep != worldStepMixScale;
            bool grenadesChanged = nextGrenade != grenadeMixScale;
            if (!shotsChanged && !stepsChanged && !grenadesChanged) return;
            worldMixScale = next;
            worldStepMixScale = nextStep;
            grenadeMixScale = nextGrenade;
            for (int i = LocalVoiceCount; i < VoiceCount; i++)
            {
                // The caller sets a new cue's volume before Play, even when
                // it replaces a different category. Only remix other voices
                // whose own scale changed. Keep the same DSP deadlines.
                if (i == startingVoice || worldVoiceUntil[i] <= now) continue;
                float scale;
                if (i >= WorldStepVoiceStart)
                {
                    if (!stepsChanged) continue;
                    scale = nextStep;
                }
                else if ((grenadeSlots & (1 << i)) != 0)
                {
                    if (!grenadesChanged) continue;
                    scale = nextGrenade;
                }
                else
                {
                    if (!shotsChanged) continue;
                    scale = next;
                }
                if (voices[i] != null) voices[i].volume = worldVoiceGains[i] * scale;
            }
        }

        // Reserve a saturated cue queue for mechanically meaningful sounds:
        // grenade release > bolt/pump cycle > incidental cartridge landing.
        // Do not drop a cue that is about to play just to accept a later,
        // equal-priority shell. A tiny integer comparison, no allocations.
        private static int ScheduledCuePriority(string key)
        {
            return key == "grenade_throw" ? 2 :
                key == "bolt_reload" ? 1 : 0;
        }

        private void Schedule(string key, Vector3 point, float seconds,
            float volume, bool local = true)
        {
            int empty = -1;
            for (int i = 0; i < scheduled.Length; i++)
                if (scheduled[i].Key == null) { empty = i; break; }
            bool replacedOldest = empty < 0;
            float at = Time.time + seconds;
            if (replacedOldest)
            {
                // Full queue: select the least-important cue, breaking ties
                // by FARTHEST future deadline. Earlier sounds keep playing.
                int lowestPriority = int.MaxValue;
                float latestAt = float.NegativeInfinity;
                for (int i = 0; i < scheduled.Length; i++)
                {
                    int priority = ScheduledCuePriority(scheduled[i].Key);
                    if (priority < lowestPriority ||
                        (priority == lowestPriority && scheduled[i].At > latestAt))
                    {
                        lowestPriority = priority;
                        latestAt = scheduled[i].At;
                        empty = i;
                    }
                }
                int incomingPriority = ScheduledCuePriority(key);
                // Never evict a more important cue. For equal priority,
                // retain the cue scheduled sooner instead of starving it.
                if (incomingPriority < lowestPriority ||
                    (incomingPriority == lowestPriority && at >= latestAt))
                    return;
            }
            scheduled[empty] = new TimedCue
            {
                Key = key, Position = point, At = at, Volume = volume,
                Local = local
            };
            if (replacedOldest)
            {
                nextScheduledAt = float.PositiveInfinity;
                for (int i = 0; i < scheduled.Length; i++)
                    if (scheduled[i].Key != null && scheduled[i].At < nextScheduledAt)
                        nextScheduledAt = scheduled[i].At;
            }
            else
                nextScheduledAt = Mathf.Min(nextScheduledAt, at);
        }

        private void PlayScheduled()
        {
            float now = Time.time;
            if (now < nextScheduledAt) return;
            float next = float.PositiveInfinity;
            for (int i = 0; i < scheduled.Length; i++)
            {
                if (scheduled[i].Key == null) continue;
                if (now < scheduled[i].At)
                {
                    next = Mathf.Min(next, scheduled[i].At);
                    continue;
                }
                TimedCue cue = scheduled[i];
                scheduled[i].Key = null;
                OneShot(cue.Key, cue.Position, cue.Volume,
                    forceWorld: !cue.Local);
            }
            nextScheduledAt = next;
        }

        /// <summary>Only successful weapon shots call this, never a held Fire button.</summary>
        public static void GunShot(string category, string id, Vector3 position,
            bool isPlayerShot = true, int sourceId = 0)
        {
            if (instance == null || !instance.isActiveAndEnabled || Time.timeScale <= 0f ||
                !AarisLeafMotion.Finite(position)) return;
            // Reject before clip selection, pitch RNG or the delayed action
            // queue. The remaining 35-180m shots share one filtered 3D voice;
            // no second echo source or per-shot filter is instantiated.
            if (!isPlayerShot &&
                (position - instance.transform.position).sqrMagnitude >
                    GunshotAudibleDistance * GunshotAudibleDistance)
                return;
            if (!isPlayerShot)
                AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Gunfire, position, sourceId);
            string sound = category == "SMG" ? "smg_shot" :
                category == "Sniper" ? "sniper_shot" :
                category == "Shotgun" ? "shotgun_shot" :
                id == "BattleRifle" ? "battle_rifle_shot" : "ar_shot";
            float pitch = category == "Pistol" ? 1.24f : 1f;
            instance.OneShot(sound, position, category == "Pistol" ? 0.68f : 0.85f,
                pitch * instance.NextGunshotPitch(), forceWorld: !isPlayerShot);
            // Casing audio now belongs to its first simulated contact with a
            // probed floor, not an unrelated timer from the muzzle position.
            if ((category == "Sniper" || category == "Shotgun") &&
                (isPlayerShot || (position - instance.transform.position).sqrMagnitude <=
                    TacticalAudioDistance * TacticalAudioDistance))
                instance.Schedule("bolt_reload", position, 0.36f, 0.44f,
                    local: isPlayerShot);
        }

        public static void BulletImpact(Vector3 position) =>
            BulletImpact(position, AarisCombatSurface.Concrete);

        public static void BulletImpact(Vector3 position, AarisCombatSurface surface)
        {
            if (instance == null || !instance.isActiveAndEnabled || Time.timeScale <= 0f ||
                !AarisLeafMotion.Finite(position) || Time.time - instance.lastImpactCueAt < .025f ||
                (position - instance.transform.position).sqrMagnitude > 65f * 65f) return;
            instance.lastImpactCueAt = Time.time;
            string cue = surface == AarisCombatSurface.Metal ? "impact_metal" :
                surface == AarisCombatSurface.Dirt || surface == AarisCombatSurface.Grass ? "impact_soil" :
                surface == AarisCombatSurface.Wood ? "impact_wood" :
                surface == AarisCombatSurface.Water ? "impact_water" :
                surface == AarisCombatSurface.Flesh ? "punch_hit" : "bullet_impact";
            float gain = surface == AarisCombatSurface.Metal ? .32f :
                surface == AarisCombatSurface.Concrete ? .27f : .18f;
            instance.OneShot(cue, position, gain, instance.NextGunshotPitch(), forceWorld: true);
        }

        // Called only by an accepted-HP-loss event. The attacker identity is
        // compared with the existing local director, never found per pellet.
        public static void HitConfirmed(GameObject attacker, bool headshot)
        {
            AarisAudioDirector director = instance;
            if (director == null || !director.isActiveAndEnabled || attacker == null ||
                attacker != director.gameObject || Time.timeScale <= 0f) return;
            float now = Time.time;
            if (headshot)
            {
                if (now - director.lastHeadshotCueAt < .075f) return;
                director.lastHeadshotCueAt = now;
            }
            else if (now - director.lastHitCueAt < .055f) return;
            director.lastHitCueAt = now;
            director.OneShot(headshot ? "headshot_crack" : "hit_tick",
                director.transform.position, headshot ? .62f : .42f);
        }

        public static void EmptyMagazine(Vector3 position)
        {
            AarisAudioDirector director = instance;
            if (director == null || !director.isActiveAndEnabled || Time.timeScale <= 0f ||
                !AarisLeafMotion.Finite(position) || Time.time - director.lastEmptyCueAt < .18f) return;
            director.lastEmptyCueAt = Time.time;
            director.OneShot("empty_magazine", position, .44f, director.NextGunshotPitch());
        }

        // Reuse the director's existing post-movement contact notification.
        // Invisible nearby enemies remain audible; distant virtual bodies do
        // no audio probing and stationary contacts never manufacture a step.
        internal static void RivalFootstep(int slot, Transform actor, Vector3 position,
            bool grounded, float playerDistanceSquared, float now)
        {
            AarisAudioDirector director = instance;
            if (director == null || !director.isActiveAndEnabled || Time.timeScale <= 0f ||
                (uint)slot >= 100u || actor == null) return;
            if (!grounded || !(playerDistanceSquared >= 0f &&
                playerDistanceSquared <= TacticalAudioDistance * TacticalAudioDistance) ||
                !AarisLeafMotion.Finite(position))
            {
                director.rivalStepActors[slot] = null;
                director.rivalStepDistances[slot] = 0f;
                return;
            }
            if (director.rivalStepActors[slot] != actor)
            {
                director.rivalStepActors[slot] = actor;
                director.rivalStepPositions[slot] = position;
                director.rivalStepDistances[slot] = 0f;
                director.rivalStepTimes[slot] = now;
                return;
            }
            Vector3 delta = position - director.rivalStepPositions[slot];
            director.rivalStepPositions[slot] = position;
            delta.y = 0f;
            float metres = delta.magnitude;
            if (metres > 2f || now < director.rivalStepTimes[slot])
            { director.rivalStepDistances[slot] = 0f; director.rivalStepTimes[slot] = now; return; }
            if (metres < .002f) return;
            float travelled = director.rivalStepDistances[slot] + metres;
            director.rivalStepDistances[slot] = Mathf.Min(travelled, 1.5f);
            if (travelled < .75f || now - director.rivalStepTimes[slot] < .18f) return;
            if (director.rivalStepFrame != Time.frameCount)
            { director.rivalStepFrame = Time.frameCount; director.rivalStepAdmissions = 0; }
            if (director.rivalStepAdmissions >= 2) return;
            director.rivalStepAdmissions++;
            director.rivalStepTimes[slot] = now;
            director.rivalStepDistances[slot] %= .75f;
            if (!Physics.Raycast(position + Vector3.up * .4f, Vector3.down,
                out RaycastHit floor, 1.6f, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore) || floor.collider.transform.IsChildOf(actor)) return;
            string cue = FootstepSurfaceAt(floor.collider, floor.point);
            AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Footstep,
                floor.point, actor.gameObject.GetInstanceID());
            director.OneShot(cue, floor.point, .54f, director.NextGunshotPitch(), forceWorld: true);
        }

        // The supply plane borrows one of the existing eight spatial voices.
        // Repeated position updates move this one cue; they never layer loops.
        internal static void AirdropFlyover(Vector3 position)
        {
            AarisAudioDirector director = instance;
            if (director == null || !director.isActiveAndEnabled ||
                Time.timeScale <= 0f || !AarisLeafMotion.Finite(position) ||
                (position - director.transform.position).sqrMagnitude > 550f * 550f) return;
            AudioClip clip = director.GetClip("plane_engine_loop");
            if (clip == null) return;
            double now = AudioSettings.dspTime;
            director.ObserveAudioClock(now);
            int slot = director.flyoverVoiceSlot;
            if (slot >= LocalVoiceCount && slot < WorldStepVoiceStart &&
                director.voiceKeys[slot] == "plane_engine_loop" && director.voiceUntil[slot] > now)
            {
                director.voices[slot].transform.position = position;
                return;
            }
            int frequency = clip.frequency;
            int samples = clip.samples;
            if (frequency <= 0 || samples <= 0) return;
            slot = director.SelectVoice(LocalVoiceCount, WorldStepVoiceStart - LocalVoiceCount,
                director.nextWorldVoice, 185, true, now);
            if (slot < 0) return;
            AudioSource voice = director.voices[slot];
            director.flyoverVoiceSlot = slot;
            voice.transform.position = position; voice.clip = clip; voice.pitch = 1f;
            voice.loop = false; voice.spatialBlend = 1f; voice.priority = 185;
            voice.rolloffMode = AudioRolloffMode.Linear; voice.minDistance = 40f; voice.maxDistance = 550f;
            if (director.voiceFilters[slot] != null) director.voiceFilters[slot].enabled = false;
            director.voiceKeys[slot] = "plane_engine_loop"; director.voicePriorities[slot] = 185;
            director.voiceStartedAt[slot] = now;
            director.voiceUntil[slot] = now + (double)samples / frequency;
            director.worldVoiceUntil[slot] = director.voiceUntil[slot];
            director.voiceGains[slot] = director.worldVoiceGains[slot] = .48f;
            director.explosionVoice[slot] = false;
            director.UpdateWorldHeadroom(now, 0f, slot);
            voice.volume = .48f * director.worldMixScale;
            voice.Play();
        }

        internal static void StopAirdropFlyover()
        {
            AarisAudioDirector director = instance;
            if (director == null) return;
            int slot = director.flyoverVoiceSlot; director.flyoverVoiceSlot = -1;
            if (slot < LocalVoiceCount || slot >= WorldStepVoiceStart ||
                director.voiceKeys[slot] != "plane_engine_loop") return;
            director.voices[slot].Stop(); director.voiceKeys[slot] = null;
            director.voiceUntil[slot] = director.worldVoiceUntil[slot] = 0d;
            director.voiceGains[slot] = director.worldVoiceGains[slot] = 0f;
        }

        /// <summary>First contact only; callers deduplicate their pooled shell.</summary>
        internal static void ShellGroundContact(Vector3 position, float speed)
        {
            if (instance == null || !instance.isActiveAndEnabled ||
                Time.timeScale <= 0f || !(speed >= .8f) ||
                (position - instance.transform.position).sqrMagnitude > 22f * 22f)
                return;
            instance.OneShot("shell_drop", position,
                Mathf.Clamp(speed * .04f, .07f, .20f), forceWorld: true);
        }

        // Detect danger at the avatar's ears, respecting its live stance.
        // The third-person camera can sit behind a bullet's actual hit point;
        // it must not extend that trajectory or decide whether the player was
        // nearly hit. The sound itself stays at the real world closest point.
        private Vector3 BulletPassbyEarPoint()
        {
            if (capsule != null)
                return transform.TransformPoint(capsule.center + Vector3.up *
                    Mathf.Max(0f, capsule.height * .5f - .12f));
            Camera camera = player != null ? player.AimCamera : null;
            return camera != null ? camera.transform.position :
                transform.position + Vector3.up * 1.6f;
        }

        internal static bool TryGetBulletPassbyPoint(Vector3 from, Vector3 to,
            Vector3 ears, out Vector3 closest, out float distanceSquared)
        {
            closest = default(Vector3);
            distanceSquared = 0f;
            Vector3 segment = to - from;
            float lengthSquared = segment.sqrMagnitude;
            if (!(lengthSquared >= 9f) || float.IsInfinity(lengthSquared)) return false;
            float along = Vector3.Dot(ears - from, segment) / lengthSquared;
            // Do not clamp: a stopped round in front of the listener or a
            // trajectory travelling away from them has not passed their ears.
            if (!(along > 0f && along <= 1f)) return false;
            closest = from + segment * along;
            if ((closest - from).sqrMagnitude < 9f) return false;
            distanceSquared = (closest - ears).sqrMagnitude;
            return distanceSquared >= 0f && distanceSquared <= 2.2f * 2.2f;
        }

        /// <summary>Call once for one resolved physical rival shot, even offscreen.</summary>
        internal static void BulletPassby(Vector3 from, Vector3 to, Transform shooter)
        {
            if (instance == null || !instance.isActiveAndEnabled ||
                Time.timeScale <= 0f || shooter == null ||
                shooter == instance.transform || shooter.IsChildOf(instance.transform))
                return;
            float now = Time.time;
            if (now - instance.lastBulletPassbyAt < BulletPassbyInterval) return;
            if (!TryGetBulletPassbyPoint(from, to, instance.BulletPassbyEarPoint(),
                out Vector3 point, out float distanceSquared)) return;
            instance.lastBulletPassbyAt = now;
            // Bounded across all bots/pellets; a minor whiz never steals an
            // occupied world voice from an enemy shot or grenade explosion.
            float closeness = 1f - Mathf.Sqrt(distanceSquared) / 2.2f;
            instance.OneShot("bullet_passby", point, .20f + closeness * .34f,
                .96f + closeness * .08f, forceWorld: true);
        }

        private static AudioClip CreateBulletPassbyClip()
        {
            const int sampleRate = 22050, samples = 1984; // 90ms, mono.
            var data = new float[samples];
            uint noise = 0x7F4A7C15u;
            float previousNoise = 0f, phase = 0f;
            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)sampleRate;
                float progress = i / (float)(samples - 1);
                noise = unchecked(noise * 1664525u + 1013904223u);
                float white = (noise & 0x00FFFFFFu) / 8388608f - 1f;
                float high = white - previousNoise;
                previousNoise = white;
                phase += 2f * Mathf.PI * Mathf.Lerp(4300f, 1100f, progress) / sampleRate;
                float envelope = Mathf.Sin(progress * Mathf.PI) * Mathf.Exp(-t * 36f);
                data[i] = Mathf.Clamp((high * .30f + Mathf.Sin(phase) * .18f) *
                    envelope, -.8f, .8f);
            }
            data[0] = data[samples - 1] = 0f;
            var clip = AudioClip.Create("Aaris Original Bullet Passby", samples,
                1, sampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        // Original synthesized mono accents: short bounded buffers prepared
        // at loading time. No downloaded assets or changed sound licenses.
        private static AudioClip CreateCombatCue(string label, int kind, float duration)
        {
            const int rate = 22050;
            int count = Mathf.CeilToInt(duration * rate);
            var data = new float[count];
            uint noise = 0xA61C39D5u + (uint)kind * 193u;
            float lowNoise = 0f;
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)rate;
                noise = unchecked(noise * 1664525u + 1013904223u);
                float white = (noise & 0x00FFFFFFu) / 8388608f - 1f;
                lowNoise += (white - lowNoise) * .18f;
                float sample;
                if (kind == 0)
                    sample = (Mathf.Sin(t * 2f * Mathf.PI * 2600f) * .44f +
                        Mathf.Sin(t * 2f * Mathf.PI * 4300f) * .17f + white * .10f) * Mathf.Exp(-t * 105f);
                else if (kind == 1)
                    sample = (white - lowNoise) * .34f * Mathf.Exp(-t * 90f) +
                        Mathf.Sin(t * 2f * Mathf.PI * 1760f) * .34f * Mathf.Exp(-t * 39f) +
                        Mathf.Sin(t * 2f * Mathf.PI * 3260f) * .13f * Mathf.Exp(-t * 56f);
                else if (kind == 2)
                    sample = (white * .33f + Mathf.Sin(t * 2f * Mathf.PI * 1350f) * .29f) * Mathf.Exp(-t * 110f);
                else if (kind == 3)
                {
                    float second = Mathf.Max(0f, t - .038f);
                    sample = (white * .34f + Mathf.Sin(t * 2f * Mathf.PI * 780f) * .20f) *
                        (Mathf.Exp(-t * 120f) + (t >= .038f ? .65f * Mathf.Exp(-second * 145f) : 0f));
                }
                else if (kind == 5)
                {
                    float second = Mathf.Max(0f, t - .035f);
                    sample = Mathf.Sin(t * 2f * Mathf.PI * 1175f) * .30f * Mathf.Exp(-t * 42f) +
                        (t >= .035f ? Mathf.Sin(second * 2f * Mathf.PI * 1760f) *
                            .34f * Mathf.Exp(-second * 45f) : 0f) +
                        (white - lowNoise) * .12f * Mathf.Exp(-t * 100f);
                }
                else
                    sample = (lowNoise * .9f + Mathf.Sin(t * 2f * Mathf.PI * 145f) * .30f +
                        Mathf.Sin(t * 2f * Mathf.PI * 470f) * .08f) * Mathf.Exp(-t * 33f);
                float fade = Mathf.Clamp01(t / .0015f) * Mathf.Clamp01((duration - t) / .004f);
                data[i] = Mathf.Clamp(sample * fade, -.72f, .72f);
            }
            data[0] = data[count - 1] = 0f;
            AudioClip clip = AudioClip.Create(label, count, 1, rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        /// <summary>
        /// Local-only confirmation for an authoritative player elimination.
        /// Bot-vs-bot and environmental deaths never call this path.
        /// </summary>
        public static void PlayerElimination(bool firstKill, Vector3 position)
        {
            if (instance == null || !instance.isActiveAndEnabled) return;
            // This resident, short cue is independent of deferred announcer
            // audio. A first early kill can never be silent while speech loads.
            instance.OneShot("kill_confirm", position, .62f);
            instance.OneShot(firstKill ? "first_kill" : "one_more_kill",
                position, 1f);
        }

        internal static void TargetAcquired(Vector3 listener)
        {
            if (instance != null && instance.isActiveAndEnabled)
                instance.OneShot("hit_tick", listener, .42f, 1.32f);
        }

        /// <summary>Called only after the actual weapon accepts a reload.</summary>
        public static void ReloadStarted(Vector3 position)
        {
            if (instance == null || !instance.isActiveAndEnabled || Time.timeScale <= 0f) return;
            instance.OneShot("magazine_latch", position, .38f);
            instance.Schedule("bolt_reload", position, .14f, .40f);
        }

        public static void Punch(Vector3 position)
        {
            if (instance != null) instance.OneShot("punch_hit", position, 0.65f);
        }

        public static void GrenadeThrow(Vector3 position)
        {
            if (instance == null || !instance.isActiveAndEnabled) return;
            instance.OneShot("grenade_pin", position, .32f);
            instance.OneShot("grenade_throw", position, .84f, forceWorld: true);
        }

        public static void GrenadeBounce(Vector3 position, float speed)
        {
            if (instance != null && speed > 1.3f)
                instance.OneShot("grenade_bounce", position,
                    Mathf.Lerp(.24f, .72f, Mathf.InverseLerp(1.3f, 11f, speed)), forceWorld: true);
        }

        public static void GrenadeTick(Vector3 position)
        {
            if (instance != null && instance.isActiveAndEnabled)
                instance.OneShot("grenade_tick", position, .65f, forceWorld: true);
        }

        public static void GrenadeExplosion(Vector3 position)
        {
            AarisAudioDirector director = instance;
            if (director == null || !director.isActiveAndEnabled || !AarisLeafMotion.Finite(position)) return;
            director.OneShot("grenade_boom", position, 1f, forceWorld: true);
        }

        public static void VehicleExplosion(Vector3 position)
        {
            AarisAudioDirector director = instance;
            if (director == null || !director.isActiveAndEnabled || !AarisLeafMotion.Finite(position)) return;
            director.OneShot("vehicle_boom", position, 1f, forceWorld: true);
        }

        public static void GlooDeployed(Vector3 position)
        {
            if (instance != null && instance.isActiveAndEnabled)
                instance.OneShot("gloo_deploy", position, 0.88f);
        }

        /// <summary>One shared 3D wood-hinge creak, dispatched only on door motion transitions.</summary>
        public static void DoorSwing(Vector3 position, bool closing)
        {
            if (instance != null && instance.isActiveAndEnabled)
                instance.OneShot("door_swing", position, closing ? 0.36f : 0.52f,
                    closing ? 1.11f : 0.94f);
        }

        public static void VehicleCrash(Vector3 position, float relativeSpeed)
        {
            if (instance == null || relativeSpeed < 4f ||
                Time.time - instance.lastCrashAt < 0.5f) return;
            instance.lastCrashAt = Time.time;
            instance.OneShot("car_crash", position, Mathf.Clamp01(relativeSpeed / 17f));
        }

        private static void BeginLoop(AudioSource source, AudioClip clip)
        {
            if (clip == null || source.clip == clip && source.isPlaying) return;
            source.clip = clip;
            source.volume = 0f;
            source.Play();
        }

        private static bool AdjustLoop(AudioSource source, float volume, float pitch, float dt)
        {
            if (source == null || source.clip == null) return true;
            // A steady loop already at its target should not issue two
            // managed-to-native AudioSource property writes every frame.
            // Preserve the exact MoveTowards result, including the final snap.
            float currentVolume = source.volume;
            float nextVolume = Mathf.MoveTowards(currentVolume, volume, dt * 1.6f);
            if (nextVolume != currentVolume) source.volume = nextVolume;
            float currentPitch = source.pitch;
            float nextPitch = Mathf.MoveTowards(currentPitch, pitch, dt * 1.8f);
            if (nextPitch != currentPitch) source.pitch = nextPitch;
            if (nextVolume <= 0.001f && volume <= 0f && source.isPlaying)
                source.Stop();
            // Do not retire a fade at the audible-stop threshold: finish
            // the exact zero-volume and pitch targets before caching silence.
            return volume <= 0f && nextVolume == 0f && nextPitch == pitch;
        }

        private IEnumerator LoadForestAsset<T>(string path, Action<T> loaded) where T : UnityEngine.Object
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            ResourceRequest request = null;
            while (isActiveAndEnabled && request == null)
            {
                request = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<T>(path);
                if (request == null) yield return null;
            }
            if (!isActiveAndEnabled) yield break;
#else
            ResourceRequest request = Resources.LoadAsync<T>(path);
#endif
            yield return request;
            if (isActiveAndEnabled) loaded(request.asset as T);
            yield return null;
        }

        private IEnumerator LoadForestAmbience()
        {
            yield return null;
            if (forestAir == null)
                yield return LoadForestAsset<AudioClip>(ForestAirKey, clip =>
                {
                    forestAir = MakeForestLoop("Forest Air", clip, 0f, 88);
                    if (forestAir != null)
                    {
                        forestAirFilter = forestAir.gameObject.AddComponent<AudioLowPassFilter>();
                        forestAirFilter.cutoffFrequency = forestAirCutoff;
                        forestAirFilter.lowpassResonanceQ = 1f;
                    }
                });
            if (forestTrees == null)
                yield return LoadForestAsset<TextAsset>(ForestTreeIndexKey,
                    data => forestTrees = AarisWindTreeIndex.Read(data));
            if (forestRustle == null)
                yield return LoadForestAsset<AudioClip>(ForestRustleKey,
                    clip => forestRustle = MakeForestLoop("Forest Leaf Rustle", clip, 0.85f, 96));
            forestLoaded = forestAir != null && forestTrees != null && forestRustle != null;
            nextForestLoad = Time.unscaledTime + 15f;
            forestLoad = null;
        }

        private AudioSource MakeForestLoop(string name, AudioClip clip, float spatial, int priority)
        {
            if (clip == null) return null;
            AudioSource source = MakeSource(audioRoot.transform, name);
            source.clip = clip;
            source.loop = true;
            source.volume = 0f;
            source.priority = priority;
            source.spatialBlend = spatial;
            // The tree index already supplies distance gain. Unity supplies
            // the perceived direction within that same audible radius.
            source.minDistance = 24f;
            source.maxDistance = 32f;
            return source;
        }

        private AudioListener FindActiveListener()
        {
            Camera camera = player != null ? player.AimCamera : null;
            if (camera != forestListenerCamera)
            {
                forestListenerCamera = camera;
                forestListener = camera != null ? camera.GetComponent<AudioListener>() : null;
                nextForestListenerSearch = 0f;
            }
            if (forestListener != null && forestListener.isActiveAndEnabled) return forestListener;
            if (Time.unscaledTime < nextForestListenerSearch) return null;
            nextForestListenerSearch = Time.unscaledTime + 1f;
            Camera main = Camera.main;
            if (main != null && main.TryGetComponent(out AudioListener mainListener) && mainListener.isActiveAndEnabled)
            {
                forestListener = mainListener;
                return mainListener;
            }
            foreach (AudioListener listener in FindObjectsByType<AudioListener>(FindObjectsSortMode.None))
            {
                if (!listener.isActiveAndEnabled) continue;
                forestListener = listener;
                return listener;
            }
            return null;
        }

        private static void SetForestVolume(AudioSource source, ref float volume, ref bool playing,
            float target, float dt)
        {
            if (source == null) return;
            if (target > 0f && !playing)
            {
                // A loop may begin at a nonzero sample. Give the DSP a silent
                // frame before the attack and let it run until the full fade.
                source.volume = volume = 0f;
                source.Play();
                playing = true;
                return;
            }
            float next = Mathf.MoveTowards(volume, target, (target > volume ? 4.4f : 1.35f) * dt);
            if (next != volume) source.volume = next;
            if (next == 0f && target == 0f && playing)
            {
                source.Stop();
                playing = false;
            }
            volume = next;
        }

        // The tree grid supplies a slowly changing background bed. Resample
        // after a short walk or a quick camera turn, even at a low frame rate.
        // Only the grid scan is throttled. Wind tone, release accents, panning
        // and the two voice envelopes still follow each rendered frame.
        private float SampleForestBed(AarisLandscapeWind wind, Vector3 ear, out Vector3 tree)
        {
            float now = Time.unscaledTime;
            if (now >= nextTreeSample || (ear - sampledForestEar).sqrMagnitude >= .75f * .75f)
            {
                sampledForestEar = ear;
                sampledRustle = forestTrees.Sample(wind, ear, out sampledTree) * .36f;
                nextTreeSample = now + 1f / 12f;
            }
            tree = sampledTree;
            return sampledRustle;
        }

        private void TickForestAmbience(bool airborneDrop, float dt)
        {
            AarisLandscapeWind wind = AarisLandscapeWind.Active;
            if (forestMayLoad && !forestLoaded && forestLoad == null && wind != null &&
                Time.unscaledTime >= nextForestLoad)
                forestLoad = StartCoroutine(LoadForestAmbience());
            if (forestAir == null && forestRustle == null || AudioListener.pause)
            {
                nextTreeSample = 0f;
                return;
            }

            dt = AarisLandscapeWind.SafeStep(dt);
            bool paused = Time.timeScale <= 0f;
            // Android can stop a voice when the output device changes. A
            // cached "playing" flag alone then keeps the loop silent forever.
            if (!paused && Time.unscaledTime >= nextForestVoiceCheck)
            {
                nextForestVoiceCheck = Time.unscaledTime + .5f;
                if (forestAirPlaying && (forestAir == null || !forestAir.isPlaying))
                    forestAirPlaying = false;
                if (forestRustlePlaying && (forestRustle == null || !forestRustle.isPlaying))
                    forestRustlePlaying = false;
            }
            bool blowing = wind != null && wind.IsBlowing;
            float releaseAge = (float)(AarisFoliageReactions.Now - foliageReleaseStartedAt);
            bool releasing = foliageReleaseGain > 0f && AarisFoliageReactions.IsActive &&
                releaseAge >= 0f && releaseAge < FoliageReleaseSeconds;
            AudioListener listener = !paused && !airborneDrop && (blowing || releasing)
                ? FindActiveListener() : null;
            if (listener == null || !blowing) nextTreeSample = 0f;
            float air = 0f, rustle = 0f;
            if (listener != null)
            {
                Transform ears = listener.transform;
                Vector3 ear = ears.position;
                if (forestAir != null && blowing)
                {
                    float gust = wind.Sample(ear);
                    float elevation = Mathf.SmoothStep(0f, 1f, (ear.y - 20f) / 140f);
                    float strength = Mathf.Min(1.35f, wind.Strength);
                    air = Mathf.Min(.34f, strength * (.105f + .155f * gust) * (1f + .20f * elevation));
                    UpdateAirTone(ears, wind.Direction, gust, elevation, dt);
                }
                if (forestRustle != null)
                {
                    Vector3 tree = ear;
                    if (blowing && forestTrees != null) rustle = SampleForestBed(wind, ear, out tree);
                    if (releasing)
                    {
                        float distanceGain = Mathf.Clamp01(1f -
                            (foliageReleasePosition - ear).sqrMagnitude / (FoliageReleaseRange * FoliageReleaseRange));
                        float envelope = Mathf.SmoothStep(0f, 1f, releaseAge / 0.075f) *
                            Mathf.SmoothStep(0f, 1f, (FoliageReleaseSeconds - releaseAge) / 0.32f);
                        float accent = foliageReleaseGain * envelope * distanceGain * distanceGain;
                        float combined = rustle + accent;
                        if (accent > 0f) tree = Vector3.Lerp(tree, foliageReleasePosition, accent / combined);
                        rustle = Mathf.Min(0.38f, combined);
                    }
                    if (rustle > 0f)
                    {
                        Transform source = forestRustle.transform;
                        source.position = forestRustleVolume == 0f
                            ? tree : Vector3.Lerp(source.position, tree, Mathf.Clamp01(12f * dt));
                    }
                }
            }
            float mixStep = paused ? AarisLandscapeWind.SafeStep(Time.unscaledDeltaTime) : dt;
            SetForestVolume(forestAir, ref forestAirVolume, ref forestAirPlaying, air, mixStep);
            SetForestVolume(forestRustle, ref forestRustleVolume, ref forestRustlePlaying, rustle, mixStep);
        }

        private void UpdateAirTone(Transform ears, Vector3 direction, float gust, float elevation, float dt)
        {
            float pan = Mathf.MoveTowards(forestAirPan, Vector3.Dot(ears.right, direction) *
                (0.12f + 0.12f * gust), dt * 1.7f);
            float pitch = Mathf.MoveTowards(forestAirPitch, 0.97f + 0.055f * gust + 0.035f * elevation, dt * 0.5f);
            float cutoff = Mathf.MoveTowards(forestAirCutoff, 3050f + 1850f * gust + 650f * elevation, dt * 7200f);
            if (Mathf.Abs(pan - forestAirPan) > 0.0001f) forestAir.panStereo = forestAirPan = pan;
            if (Mathf.Abs(pitch - forestAirPitch) > 0.0001f) forestAir.pitch = forestAirPitch = pitch;
            if (forestAirFilter != null && Mathf.Abs(cutoff - forestAirCutoff) > 0.1f)
                forestAirFilter.cutoffFrequency = forestAirCutoff = cutoff;
        }

        private void StopForestAmbience()
        {
            if (forestAir != null) { forestAir.Stop(); forestAir.volume = 0f; }
            if (forestRustle != null) { forestRustle.Stop(); forestRustle.volume = 0f; }
            nextTreeSample = 0f;
            forestAirVolume = forestRustleVolume = 0f;
            forestAirPlaying = forestRustlePlaying = false;
        }

        private void LateUpdate()
        {
            // Use real simulation time for velocity measurement. Only cap the
            // audio smoothing step; otherwise a long frame divides the same
            // displacement by a shorter dt and invents an exaggerated wind speed.
            float motionDt = Time.deltaTime;
            float dt = Mathf.Clamp(motionDt, 0f, 0.15f);
            Vector3 pos = transform.position;
            float fallSpeed = motionDt > 0.001f
                ? Mathf.Clamp((previousY - pos.y) / motionDt, 0f, 65f) : 0f;
            previousY = pos.y;
            double dspNow = AudioSettings.dspTime;
            ObserveAudioClock(dspNow);
            if (dspNow >= nextLocalMixAt) UpdateLocalHeadroom(dspNow, dt * 2.2f);
            if (dspNow >= nextWorldMixAt) UpdateWorldHeadroom(dspNow, dt * 1.7f);
            PlayScheduled();
            // Optional gameplay components can be attached after Awake.
            // If one is absent, retry at most once per second rather than
            // repeating up to three native GetComponent searches every frame.
            if ((drop == null || vehicle == null || combat == null) &&
                Time.unscaledTime >= nextOptionalComponentRefresh)
            {
                nextOptionalComponentRefresh = Time.unscaledTime + 1f;
                if (drop == null) drop = GetComponent<AarisOfflineDrop>();
                if (vehicle == null) vehicle = GetComponent<AarisVehicleSession>();
                if (combat == null) combat = GetComponent<AarisBattleActions>();
            }
            bool airborneDrop = drop != null && drop.enabled && !drop.HasLanded;
            bool driving = vehicle != null && vehicle.IsDriving;

            TickDrop(airborneDrop, fallSpeed, pos, dt);
            TickVehicle(driving, dt);
            TickForestAmbience(airborneDrop, dt);

            if (!airborneDrop && !driving && player != null && player.enabled)
                TickFootsteps(pos);
            else stepDistance = 0f;

            previousPosition = pos;
        }

        private void TickDrop(bool activeDrop, float fallSpeed, Vector3 pos, float dt)
        {
            if (!activeDrop)
            {
                if (hasDropPhase && drop != null && drop.HasLanded)
                {
                    OneShot("parachute_land", pos, 0.85f);
                    // ResumeFromAerialDrop intentionally sets LastLandingTime.
                    // The parachute touchdown already has its own cue:
                    // prevent a second generic walking landing in this frame.
                    if (player != null) previousLand = player.LastLandingTime;
                }
                if (!dropLoopsSettled)
                {
                    if (!planeFadeComplete) planeFadeComplete = AdjustLoop(planeLoop, 0f, 1f, dt);
                    bool windSettled = AdjustLoop(windLoop, 0f, 1f, dt);
                    dropLoopsSettled = planeFadeComplete && windSettled;
                }
                hasDropPhase = false;
                return;
            }
            dropLoopsSettled = false;
            var phase = drop.Phase;
            if (!hasDropPhase || phase != lastDropPhase)
            {
                if (phase == AarisOfflineDrop.DropPhase.InPlane)
                    BeginLoop(planeLoop, GetClip("plane_engine_loop"));
                else
                {
                    if (phase == AarisOfflineDrop.DropPhase.Freefall)
                        OneShot("jump_whoosh", pos, 0.8f);
                    if (phase == AarisOfflineDrop.DropPhase.Opening ||
                        (phase == AarisOfflineDrop.DropPhase.Gliding &&
                         (!hasDropPhase || lastDropPhase == AarisOfflineDrop.DropPhase.Freefall)))
                        OneShot("parachute_open", pos, 0.9f);
                    if (phase != AarisOfflineDrop.DropPhase.Landing)
                    {
                        // Reuse the same pooled 2D loop source: audible canopy
                        // flutter during slow glide, full wind rush in freefall.
                        bool underCanopy = phase == AarisOfflineDrop.DropPhase.Opening ||
                            phase == AarisOfflineDrop.DropPhase.Gliding;
                        BeginLoop(windLoop, GetClip(underCanopy ?
                            "canopy_glide_loop" : "wind_rush_loop"));
                    }
                }
                lastDropPhase = phase;
                hasDropPhase = true;
            }
            float planeVol = phase == AarisOfflineDrop.DropPhase.InPlane ? 0.65f : 0f;
            float windVol = phase == AarisOfflineDrop.DropPhase.Freefall
                ? Mathf.Lerp(0.35f, 0.85f, fallSpeed / 54f) :
                phase == AarisOfflineDrop.DropPhase.Opening ||
                phase == AarisOfflineDrop.DropPhase.Gliding ? 0.30f : 0f;
            float windPitch = phase == AarisOfflineDrop.DropPhase.Freefall
                ? Mathf.Lerp(0.9f, 1.25f, fallSpeed / 54f) : 0.85f;
            // After ejection the engine finishes fading long before the wind.
            // A new flight must always drive the engine, even with a reused clip.
            if (planeVol > 0f || !planeFadeComplete)
                planeFadeComplete = AdjustLoop(planeLoop, planeVol, 1f, dt);
            AdjustLoop(windLoop, windVol, windPitch, dt);
        }

        private void TickVehicle(bool driving, float dt)
        {
            var car = driving ? vehicle.DrivenCar : null;
            if (car != null && car.IsWrecked) car = null;
            if (car == null)
            {
                if (wasDriving) wasDriving = false;
                vehicleGear = 1;
                if (!engineLoopSettled)
                    engineLoopSettled = AdjustLoop(engineLoop, 0f, 0.85f, dt);
                return;
            }
            engineLoopSettled = false;
            if (!wasDriving)
            {
                OneShot("car_start", car.transform.position, 0.8f);
                vehicleGear = 1;
                wasDriving = true;
            }
            // A deferred import, app audio interruption or native voice stop
            // must not leave the whole drive silent until the next entry.
            if (engineLoop.clip == null || !engineLoop.isPlaying)
                BeginLoop(engineLoop, GetClip("car_engine_loop"));
            float speed = Mathf.Abs(car.SpeedMetresPerSecond);
            float normalized = Mathf.Clamp01(speed /
                Mathf.Max(1f, car.TopSpeedMetresPerSecond));
            // Four synthesized forward gears with hysteresis. The former
            // Mathf.Repeat band snapped between low/high pitch whenever road
            // speed hovered on a 25% boundary, producing audible gear chatter.
            // Audio only: WheelColliders/torque remain the physics authority.
            float signedSpeed = car.SpeedMetresPerSecond;
            if (signedSpeed < -0.2f)
                vehicleGear = 1;
            else
            {
                float upshift = vehicleGear * 0.25f + 0.015f;
                float downshift = (vehicleGear - 1) * 0.25f - 0.055f;
                if (vehicleGear < 4 && normalized > upshift)
                    vehicleGear++;
                else if (vehicleGear > 1 && normalized < downshift)
                    vehicleGear--;
            }
            float gearLow = (vehicleGear - 1) * 0.25f;
            float gearHigh = vehicleGear * 0.25f;
            float gearPhase = signedSpeed < -0.2f
                ? Mathf.Clamp01(speed / 7f)
                : Mathf.InverseLerp(gearLow, gearHigh, normalized);
            float engineLoad = Mathf.Abs(car.ThrottleInput);
            // Use the existing single engine loop. Damage makes a worn
            // motor audibly laboured, without adding more AudioSources or
            // altering the physical WheelCollider gearbox.
            float wear = car.Damage01;
            float targetPitch = Mathf.Clamp(0.82f + gearPhase * 0.58f +
                engineLoad * 0.11f - wear * .12f, 0.78f, 1.58f);
            float engineVolume = Mathf.Clamp01(0.36f + normalized * 0.42f +
                engineLoad * 0.13f);
            AdjustLoop(engineLoop, engineVolume, targetPitch, dt);
            // WheelCollider already calculates a slip-based tyre model.
            // Use its real contact slip rather than chassis lateral velocity:
            // a fast lane change with gripping tyres should not sound like a
            // drift, while a locked/braking or sideways-sliding tyre should.
            float tyreSlip = car.TyreSlip;
            float slipBlend = Mathf.InverseLerp(0.24f, 0.90f, tyreSlip);
            // The RPM/gear simulation correctly follows *forward* speed,
            // but skid audio must follow TOTAL chassis speed. A car sliding
            // sideways at road speed has near-zero longitudinal velocity
            // even while tyres are audibly scrubbing the asphalt.
            float roadSpeed = car.TotalSpeedMetresPerSecond;
            bool tyreSkidding = roadSpeed > 4f && tyreSlip > 0.24f;
            float skidCadence = Mathf.Lerp(0.82f, 0.38f, slipBlend);
            if (tyreSkidding && Time.time - lastSkidAt >= skidCadence)
            {
                lastSkidAt = Time.time;
                OneShot("tire_skid", car.transform.position,
                    Mathf.Lerp(0.28f, 0.68f, slipBlend),
                    Mathf.Lerp(0.94f, 1.06f, slipBlend));
            }
        }

        // One sound per alternate foot contact, not one sound per arbitrary
        // elapsed second. Mirror AarisCharacterVisual's distance-driven clip
        // cycles: each forward/crouch/crawl cycle contains two ground contacts.
        // Read the same authoritative motor ceilings as the animation system;
        // stale 4.4/4.8 m/s thresholds made sprint audio drift from planted feet.
        private float FootfallSpacing(float metresPerSecond, bool armed,
            AarisBattleActions.PlayerStance stance)
        {
            if (stance == AarisBattleActions.PlayerStance.Prone) return 0.45f;
            if (stance == AarisBattleActions.PlayerStance.Crouching) return 0.70f;
            float jogCeiling = player != null
                ? player.JogSpeedMetresPerSecond : 4.2f;
            float sprintCeiling = player != null
                ? (armed ? player.ArmedSprintSpeedMetresPerSecond :
                    player.UnarmedSprintSpeedMetresPerSecond)
                : (armed ? 5.7f : 6.5f);
            float runStart = Mathf.Max(1.8f, jogCeiling * 0.55f);
            float sprintStart = Mathf.Max(jogCeiling * 0.95f,
                sprintCeiling * 0.72f);
            float walkRunBlend = Mathf.InverseLerp(
                runStart, jogCeiling, metresPerSecond);
            float sprintBlend = Mathf.InverseLerp(
                sprintStart, sprintCeiling, metresPerSecond);
            float cycleDistance = Mathf.Lerp(1.25f,
                Mathf.Lerp(2.55f, 3.65f, sprintBlend), walkRunBlend);
            return cycleDistance * 0.5f;
        }

        private void TickFootsteps(Vector3 pos)
        {
            if (capsule == null || !capsule.enabled) return;
            if (player.LastJumpStartedTime > previousJump &&
                Time.unscaledTime - player.LastJumpStartedTime < 0.3f)
            {
                previousJump = player.LastJumpStartedTime;
                OneShot("jump_start", pos, 0.58f);
            }
            if (player.LastLandingTime > previousLand &&
                Time.unscaledTime - player.LastLandingTime < 0.3f)
            {
                previousLand = player.LastLandingTime;
                OneShot("land_thud", pos, 0.72f);
            }
            if (!capsule.isGrounded) { stepDistance = 0f; return; }
            var stance = combat != null ? combat.Stance : AarisBattleActions.PlayerStance.Standing;
            // The crouch and crawl clips keep independent gait clocks. Avoid
            // carrying a half-finished standing step into a new stance.
            if (stance != lastFootstepStance)
            {
                stepDistance = 0f;
                lastFootstepStance = stance;
            }
            Vector3 delta = pos - previousPosition;
            delta.y = 0f;
            float moved = delta.magnitude;
            if (moved > 1.5f) { stepDistance = 0f; return; }
            float speed = moved / Mathf.Max(Time.deltaTime, 0.001f);
            if (speed < 0.4f) return;
            float stride = FootfallSpacing(speed, combat != null && combat.IsArmed, stance);
            stepDistance += moved;
            if (stepDistance < stride) return;
            stepDistance %= stride;
            string surface = "step_dirt";
            if (Physics.Raycast(pos + Vector3.up * 0.4f, Vector3.down,
                    out RaycastHit hit, 2.0f, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore))
            {
                surface = FootstepSurfaceAt(hit.collider, hit.point);
            }
            float volume = stance == AarisBattleActions.PlayerStance.Prone
                ? 0.30f : speed >= 4.0f ? 0.61f : 0.48f;
            OneShot(surface, pos, volume, NextGunshotPitch());
        }

        private static string FootstepSurfaceAt(Collider ground, Vector3 contact)
        {
            AarisCombatSurface material = AarisCombatSurfaceResolver.Resolve(ground);
            // One authored house MeshCollider contains its outdoor entry ramp,
            // rooms, stairs and roof. Collider identity alone cannot cache an
            // indoor cue: reassess this actual footfall's position for both
            // player and the two admitted rival footsteps. VFX keeps Concrete.
            return material == AarisCombatSurface.Concrete &&
                IsCoveredHouseFloor(ground, contact) ? "step_indoor" : FootstepSurface(material);
        }

        private static bool IsCoveredHouseFloor(Collider ground, Vector3 contact)
        {
            if (ground == null) return false;
            const float maximumCeilingDistance = 12f;
            var upward = new Ray(contact + Vector3.up * .35f, Vector3.up);
            if (ground.TryGetComponent<AarisArchitecturalCover>(out var house))
            {
                // The existing static/streaming index prepares these bounded
                // shapes during loading. Never prepare or allocate on a step.
                // Testing this same house also excludes unrelated foliage and
                // distinguishes its open roof/entry apron from covered rooms.
                return house.HasPreparedShapes &&
                    house.RaycastPrepared(upward, maximumCeilingDistance, out _);
            }
            // The legacy procedural fallback has separate floor/roof boxes
            // under its existing owned-mesh component. Do not classify every
            // road beneath a tree, bridge or another actor as a house interior.
            // Its tallest authored plan is 10.244 m; the fixed 12 m query covers
            // that ceiling and occurs only on an actual accepted footfall.
            var floor = ground as BoxCollider;
            Transform owner = ground.transform.parent;
            if (floor == null || owner == null ||
                !owner.TryGetComponent<AarisOwnedMeshCleanup>(out _)) return false;
            // AarisModularHouse sizes unit primitive colliders through their
            // Transform scale, so Collider.size alone is always (1,1,1).
            Vector3 scale = ground.transform.lossyScale;
            Vector3 size = Vector3.Scale(floor.size,
                new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            if (size.x < 2f || size.z < 2f || size.y > .6f ||
                Vector3.Dot(ground.transform.up, Vector3.up) < .9f) return false;
            return Physics.Raycast(upward, out RaycastHit ceiling, maximumCeilingDistance,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                ceiling.collider != ground && ceiling.collider is BoxCollider &&
                ceiling.collider.transform.parent == owner && ceiling.normal.y < -.7f;
        }

        private static string FootstepSurface(AarisCombatSurface surface)
        {
            switch (surface)
            {
                case AarisCombatSurface.Water: return "step_water";
                case AarisCombatSurface.Wood: return "step_wood";
                case AarisCombatSurface.Concrete:
                case AarisCombatSurface.Metal: return "step_road";
                case AarisCombatSurface.Grass: return "step_grass";
                default: return "step_dirt";
            }
        }

        private void OnDisable()
        {
            if (instance != this) return;
            flyoverVoiceSlot = -1;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (stagedAudioLoad != null) { StopCoroutine(stagedAudioLoad); stagedAudioLoad = null; }
#endif
            if (forestLoad != null) { StopCoroutine(forestLoad); forestLoad = null; }
            forestListener = null;
            forestListenerCamera = null;
            nextForestListenerSearch = 0f;
            Array.Clear(explosionVoice, 0, explosionVoice.Length);
            Array.Clear(worldVoiceUntil, 0, worldVoiceUntil.Length);
            Array.Clear(voiceUntil, 0, voiceUntil.Length);
            Array.Clear(voiceKeys, 0, voiceKeys.Length);
            Array.Clear(rivalStepActors, 0, rivalStepActors.Length);
            Array.Clear(rivalStepDistances, 0, rivalStepDistances.Length);
            localMixScale = 1f;
            localMixGain = 0f;
            nextLocalMixAt = double.PositiveInfinity;
            lastHitCueAt = lastHeadshotCueAt = lastEmptyCueAt = lastImpactCueAt = -10f;
            worldMixScale = worldStepMixScale = grenadeMixScale = 1f;
            nextWorldMixAt = double.PositiveInfinity;
            foreach (var voice in voices)
                if (voice != null) voice.Stop();
            if (planeLoop != null) planeLoop.Stop();
            if (windLoop != null) windLoop.Stop();
            if (engineLoop != null) engineLoop.Stop();
            StopForestAmbience();
            Array.Clear(scheduled, 0, scheduled.Length);
            nextScheduledAt = float.PositiveInfinity;
            foliageReleaseGain = 0f;
            hasDropPhase = wasDriving = false;
            vehicleGear = 1;
            stepDistance = 0f;
            lastBulletPassbyAt = -10f;
        }

        private void OnDestroy()
        {
            if (instance == this) instance = null;
            if (audioRoot != null) Destroy(audioRoot);
            if (bulletPassbyClip != null) Destroy(bulletPassbyClip);
            if (eliminationCue != null) Destroy(eliminationCue);
            for (int i = 0; i < combatCueClips.Length; i++)
                if (combatCueClips[i] != null) Destroy(combatCueClips[i]);
        }
    }
}
