// Generated fixture uses actual production methods/branches. No Unity runtime.
using System;
using UnityEngine;

namespace UnityEngine
{
    public struct Vector3
    {
        public float x;
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3 { x = a.x - b.x };
        public float sqrMagnitude => x * x;
    }
    internal sealed class AarisLandscapeWind { }
    internal sealed class TestForest
    {
        internal int scans;
        internal float Sample(AarisLandscapeWind wind, Vector3 ear, out Vector3 tree)
        {
            scans++;
            tree = ear;
            return .5f;
        }
    }
    public static class Time { public static float unscaledTime; }
    public sealed class AudioClip { }
    public sealed class AudioSource
    {
        public AudioClip rawClip;
        public float rawVolume, rawPitch=1f;
        public bool rawPlaying;
        public int reads, writes, plays, stops;
        public AudioClip clip { get { reads++; return rawClip; } set { writes++; rawClip=value; } }
        public float volume { get { reads++; return rawVolume; } set { writes++; rawVolume=value; } }
        public float pitch { get { reads++; return rawPitch; } set { writes++; rawPitch=value; } }
        public bool isPlaying { get { reads++; return rawPlaying; } }
        public void Play() { plays++; rawPlaying=true; }
        public void Stop() { stops++; rawPlaying=false; }
    }
    public static class Mathf
    {
        public static float Max(float a,float b) => Math.Max(a,b);
        public static float Min(float a,float b) => Math.Min(a,b);
        public static float MoveTowards(float current,float target,float maxDelta)
        { return Math.Abs(target-current)<=maxDelta ? target : current+Math.Sign(target-current)*maxDelta; }
        public static float InverseLerp(float a,float b,float t) => Math.Min(1f,Math.Max(0f,(t-a)/(b-a)));
        public static float Lerp(float a,float b,float t) => a+(b-a)*t;
    }
}

internal sealed class Mixer
{
    internal readonly float[] weights;
    internal Mixer(bool walk) { weights=new float[walk ? 3 : 2]; }
    internal int writes;
    internal void SetInputWeight(int i,float weight) { weights[i]=weight; writes++; }
}
internal sealed class AnimationFixture
{
    private float visualBlend, appliedMoveBlend, rivalWalkSeconds, rivalWalkShare;
    private float rivalSprintSeconds, rivalSprintShare;
    private AnimationFixture owner => this;
    private float RivalJogSpeed => 4.2f;
    private float RivalArmedSprintSpeed => 5.7f;
    private float rivalStrideMetres, rivalJogStrideMetres=2.55f;
    internal Mixer animations;
    internal AnimationFixture(bool walk=false) { Rebuild(walk); }
    internal void Tick(float wanted,float dt)
    {
        UpdateAnimationBlend(wanted,dt);
        ApplyRivalGait(wanted*1.4f,dt,false);
    }
    internal void Rebuild(bool walk=false)
    {
        animations=new Mixer(walk);
        rivalWalkSeconds=walk ? 1f : 0f;
        rivalSprintSeconds=0f; // Exercise both legacy graph shapes without the optional sprint.
        visualBlend=0f;
        ApplyRivalGait(0f,0f,true);
        animations.writes=0; // Count only recurring work after initial setup.
    }
    /* ANIMATION_METHOD */
    /* GAIT_METHOD */
}
internal sealed class AudioFixture
{
    internal AudioSource forestAir = new AudioSource(), forestRustle = new AudioSource();
    private float nextForestVoiceCheck, airGain, rustleGain;
    private bool forestAirPlaying, forestRustlePlaying;
    internal readonly TestForest forestTrees = new TestForest();
    private Vector3 sampledForestEar, sampledTree;
    private float nextTreeSample, sampledRustle;
    /* FOREST_BED */
    /* FOREST_VOLUME */
    internal void Forest(float now, float target)
    {
        Time.unscaledTime = now;
        bool paused = false;
        /* FOREST_VOICE_CHECK */
        SetForestVolume(forestAir, ref airGain, ref forestAirPlaying, target, .1f);
        SetForestVolume(forestRustle, ref rustleGain, ref forestRustlePlaying, target, .1f);
    }
    internal AudioSource planeLoop=new AudioSource(), windLoop=new AudioSource(), engineLoop=new AudioSource();
    internal bool dropLoopsSettled=true, engineLoopSettled=true;
    internal bool hasDropPhase, wasDriving;
    internal int vehicleGear=1, landingCues;
    internal float previousLand;
    internal AarisOfflineDrop drop=new AarisOfflineDrop();
    private AarisOfflineDrop.DropPhase lastDropPhase;
    private bool planeFadeComplete;
    private readonly AudioClip engine=new AudioClip(), wind=new AudioClip(), canopy=new AudioClip();
    private AudioClip GetClip(string name) => name=="plane_engine_loop" ? engine :
        name=="wind_rush_loop" ? wind : canopy;
    internal Player player=new Player();
    internal sealed class AarisOfflineDrop
    {
        internal enum DropPhase { InPlane, Freefall, Opening, Gliding, Landing, Landed }
        internal DropPhase Phase;
        internal bool HasLanded => Phase==DropPhase.Landed;
    }
    internal sealed class Player { internal float LastLandingTime=42; }
    internal int opens, jumps;
    private void OneShot(string key,Vector3 pos,float volume)
    {
        if(key=="parachute_land") landingCues++;
        if(key=="parachute_open") opens++;
        if(key=="jump_whoosh") jumps++;
    }
    internal void TickDrop(bool activeDrop,float fallSpeed,Vector3 pos,float dt)
    {
        /* TICK_DROP */
    }
    internal void Step(AarisOfflineDrop.DropPhase phase,float dt)
    {
        drop.Phase=phase;
        TickDrop(!drop.HasLanded,54f,default(Vector3),dt);
    }
    internal void InactiveDrop(float dt) => Step(AarisOfflineDrop.DropPhase.Landed,dt);
    internal void InactiveEngine(float dt) { /* INACTIVE_ENGINE */ }
    internal void FlightBegan() => Step(AarisOfflineDrop.DropPhase.InPlane, .016f);
    internal void DrivingBegan() { wasDriving=true; /* ENGINE_INVALIDATION */ }
    internal static bool Apply(AudioSource s,float v,float p,float dt) { return AdjustLoop(s,v,p,dt); }
    internal static void Begin(AudioSource s,AudioClip clip) { BeginLoop(s,clip); }
    /* ADJUST_METHOD */
    /* BEGIN_METHOD */
}
internal sealed class VolleyFixture
{
    private readonly AudioSource[] voices = new AudioSource[16];
    private readonly string[] voiceKeys = new string[16];
    private readonly double[] voiceStartedAt = new double[16], voiceUntil = new double[16];
    private readonly int[] voicePriorities = new int[16];
    private readonly bool[] explosionVoice = new bool[16];
    private readonly double[] worldVoiceUntil = new double[16];
    private readonly float[] worldVoiceGains = new float[16];
    private float worldMixScale = 1f, worldStepMixScale = 1f, grenadeMixScale = 1f;
    private float localMixGain;
    private double nextWorldMixAt;
    /* WORLD_MIX */
    private readonly float[] voiceGains = new float[VoiceCount];
    private float localMixScale = 1f;
    private double nextLocalMixAt = double.PositiveInfinity;
    /* LOCAL_MIX */

    private void StartLocal(int selected, float gain, double now, double end)
    {
        AudioSource voice = voices[selected];
        voiceGains[selected] = gain;
        voiceUntil[selected] = end;
        /* LOCAL_START */
        voice.Play();
    }

    internal void LocalMix()
    {
        for (int i = 0; i < LocalVoiceCount; i++) voices[i] = new AudioSource();
        // Gunshot, kill cue, announcer and hit confirmation in one frame.
        StartLocal(1, .85f, 0, .25);
        StartLocal(3, .62f, 0, .125);
        StartLocal(4, 1f, 0, .5);
        StartLocal(0, .42f, 0, .125);
        int reads = 0, writes = 0;
        for (int i = 0; i < LocalVoiceCount; i++)
        {
            reads += voices[i].reads;
            writes += voices[i].writes;
            if (Math.Abs(voices[i].rawVolume - voiceGains[i] * .62f / 2.89f) > .00001f)
                throw new Exception("Local volley gain changed");
        }
        Console.WriteLine("Local kill mix playback reads=" + reads + " volume writes=" + writes);
        if (reads != 0 || writes != 10 || nextLocalMixAt != .125 || nextWorldMixAt != 0)
            throw new Exception("Redundant local playback reads, writes or incorrect mix deadline");

        // Only one of the two cues at the first deadline has actually ended.
        voices[0].Stop();
        UpdateLocalHeadroom(.125, 1);
        if (voices[0].reads != 1 || voices[3].reads != 1 || voiceUntil[0] != 0 ||
            nextLocalMixAt != .125 + .022 || nextWorldMixAt != .125 ||
            Math.Abs(localMixGain - .62f) > .00001f)
            throw new Exception("Lost delayed DSP tail or wrong world mix deadline");
        voices[3].Stop();
        UpdateLocalHeadroom(nextLocalMixAt, 1);
        if (voices[0].reads != 1 || voices[3].reads != 2 || nextLocalMixAt != .25)
            throw new Exception("Retired local voice polled again or tail retained");
        voices[1].Stop();
        voices[4].Stop();
        UpdateLocalHeadroom(.5, 1);
        if (!double.IsPositiveInfinity(nextLocalMixAt) || localMixGain != 0 || localMixScale != 1)
            throw new Exception("Local mix failed to settle");
        StartLocal(0, .42f, .75, 1);
        if (voices[0].rawVolume != .42f || voices[0].plays != 2 || nextLocalMixAt != 1)
            throw new Exception("Reused voice lost its initial volume at unchanged scale");
    }

    internal void Mix()
    {
        // Seven gunshots, one grenade and two footsteps, all still reserved.
        for (int i = 6; i < 16; i++)
        {
            voices[i] = new AudioSource();
            voiceKeys[i] = i >= 14 ? "step_dirt" : i == 13 ? "grenade_tick" : "ar_shot";
            worldVoiceUntil[i] = 1;
            worldVoiceGains[i] = i < 13 ? .5f : .1f;
            voices[i].volume = worldVoiceGains[i];
            voices[i].writes = 0;
        }
        UpdateWorldHeadroom(0, 0, 7);
        if (voices[7].writes != 0)
            throw new Exception("New cue already receives its volume before Play");
        voices[7].volume = worldVoiceGains[7] * WorldScale(7);
        if (voices[13].writes + voices[14].writes + voices[15].writes != 0)
            throw new Exception("Gunshot limiting rewrote unchanged grenade or step gain");
        if (voices[6].writes != 1 || Math.Abs(voices[6].volume - .48f/7) > .00001f)
            throw new Exception("Gunshot limiting missing");
        localMixGain = .62f;
        UpdateWorldHeadroom(.2, 0);
        if (voices[14].writes != 1 || Math.Abs(voices[14].volume - .065f) > .00001f ||
            voices[13].writes != 1 || Math.Abs(voices[13].volume - .0702f) > .00001f)
            throw new Exception("Local cue failed to rebalance spatial warnings");
        localMixGain = 0;
        UpdateWorldHeadroom(.3, 1);
        if (voices[14].volume != .1f || voices[13].volume != .1f || nextWorldMixAt != 1)
            throw new Exception("Warning recovery changed");
        voices[13].rawPlaying = true;
        UpdateWorldHeadroom(1, 1);
        if (worldVoiceUntil[13] <= 1 || worldVoiceUntil[6] != 0 || voices[6].writes != 3)
            throw new Exception("DSP tail or expired voice changed");
    }
    /* VOICE_BUSY */
    /* SELECT_VOICE */

    internal void Run()
    {
        for (int i = 6; i < 14; i++)
        {
            voices[i] = new AudioSource { rawPlaying = i % 2 == 0 };
            voiceKeys[i] = "ar_shot";
            voicePriorities[i] = 90;
            voiceUntil[i] = .5;
        }
        // Eight occupied world slots. Some have not reached their first DSP block.
        for (int shot = 0; shot < 100; shot++)
            if (SelectVoice(6, 8, 6 + shot % 8, 90, false, .029) != -1)
                throw new Exception("Equal priority displaced a protected attack");
        int reads = 0;
        for (int i = 6; i < 14; i++) reads += voices[i].reads;
        Console.WriteLine("Reserved volley playback reads=" + reads);
        if (reads != 0) throw new Exception("Polled reserved voices");

        explosionVoice[6] = true;
        if (SelectVoice(6, 8, 6, 40, false, .029) != 7 ||
            SelectVoice(6, 8, 6, 40, true, .029) != -1)
            throw new Exception("Explosion protection or replacement policy changed");
        if (SelectVoice(6, 8, 6, 90, true, .030) != 7 ||
            voices[6].reads != 1 || voices[7].reads != 1)
            throw new Exception("Expected live playback at the attack boundary");
        voiceUntil[7] = .01;
        if (VoiceBusy(7, .01) || !VoiceBusy(6, .5))
            throw new Exception("Clip deadline overrode playback");
        voiceKeys[7] = null;
        voiceUntil[7] = .5;
        if (VoiceBusy(7, .005) || VoiceBusy(0, .005))
            throw new Exception("Missing cue or source reserved");
    }
}

internal static class IdleAudioAnimationTests
{
    private static int checks;
    private static void Check(bool ok,string message) { checks++; if(!ok) throw new Exception(message); }
    private static AudioSource Copy(AudioSource s) => s==null ? null : new AudioSource {
        rawClip=s.rawClip,rawVolume=s.rawVolume,rawPitch=s.rawPitch,rawPlaying=s.rawPlaying };
    // Old behavior: issue native reads every inactive frame, preserving exact
    // MoveTowards fades and the original stop threshold.
    private static void ReferenceFade(AudioSource source,float pitch,float dt)
    {
        if(source==null || source.rawClip==null) return;
        source.rawVolume=Mathf.MoveTowards(source.rawVolume,0f,dt*1.6f);
        source.rawPitch=Mathf.MoveTowards(source.rawPitch,pitch,dt*1.8f);
        if(source.rawVolume<=.001f && source.rawPlaying) source.rawPlaying=false;
    }
    private static void Same(AudioSource actual,AudioSource expected)
    {
        Check(actual.rawClip==expected.rawClip && actual.rawVolume==expected.rawVolume &&
            actual.rawPitch==expected.rawPitch && actual.rawPlaying==expected.rawPlaying,
            "Silent caching changed fade, pitch or playback");
    }
    private static void ForestMotion()
    {
        var f = new AudioFixture();
        var wind = new AarisLandscapeWind();
        var ear = new Vector3();
        Vector3 tree;
        for (int i=0; i<600; i++)
        {
            Time.unscaledTime = i / 60f;
            float level = f.SampleForestBed(wind, ear, out tree);
            Check(level == .18f && tree.x == 0f, "Cached rustle changed while still");
        }
        int scans = f.forestTrees.scans;
        Check(scans >= 99 && scans <= 120, "Background scan cadence");
        ear.x = .8f;
        f.SampleForestBed(wind, ear, out tree);
        Check(tree.x == .8f && f.forestTrees.scans == scans + 1, "Travel must refresh the source");
        ear.x = 1f;
        f.SampleForestBed(wind, ear, out tree);
        Check(tree.x == .8f, "Tiny movements should share a sample");
        Time.unscaledTime += .09f;
        f.SampleForestBed(wind, ear, out tree);
        Check(tree.x == 1f, "Small moves must become audible by the deadline");
    }

    private static void ForestRecovery()
    {
        var f = new AudioFixture();
        f.Forest(0f, .12f);
        f.Forest(.1f, .12f);
        var air = f.forestAir;
        var leaves = f.forestRustle;
        Check(air.rawVolume == .12f && leaves.rawVolume == .12f, "No initial wind");
        air.rawPlaying = false;
        f.Forest(.49f, .12f);
        Check(air.reads == 0 && leaves.reads == 0, "Polling voices every frame");
        f.Forest(.50f, .12f);
        Check(air.plays == 2 && air.rawVolume == 0 && leaves.plays == 1,
            "Lost air loop did not restart silently or disturbed rustle");
        f.Forest(.60f, .12f);
        Check(air.rawVolume == .12f, "Stale volume kept restarted air silent");
        leaves.rawPlaying = false;
        f.Forest(1f, .12f);
        f.Forest(1.1f, .12f);
        Check(leaves.plays == 2 && leaves.rawVolume == .12f && air.plays == 2,
            "Independent rustle recovery failed");
        f.Forest(1.2f, 0f);
        f.Forest(2f, 0f);
        Check(!air.rawPlaying && !leaves.rawPlaying && air.plays == 2 && leaves.plays == 2,
            "Silent weather restarted ambience");
    }
    private static void Audio()
    {
        var initial=new AudioFixture();
        for(int i=0;i<1000;i++) { initial.InactiveDrop(.016f); initial.InactiveEngine(.016f); }
        Check(initial.planeLoop.reads+initial.windLoop.reads+initial.engineLoop.reads==0,
            "Never-started loops made native reads");
        var random=new Random(20261119);
        foreach(int fps in new[]{10,15,30,60,90,120})
            for(int scenario=0;scenario<30;scenario++)
            {
                var f=new AudioFixture();
                f.FlightBegan(); f.DrivingBegan();
                var sources=new[]{f.planeLoop,f.windLoop,f.engineLoop};
                foreach(var s in sources)
                {
                    s.rawClip=new AudioClip(); s.rawVolume=(float)random.NextDouble();
                    s.rawPitch=(float)(.6+random.NextDouble()*1.2); s.rawPlaying=true;
                }
                var expected=new[]{Copy(sources[0]),Copy(sources[1]),Copy(sources[2])};
                for(int i=0;i<3*fps;i++)
                {
                    float dt=i%19==0 ? 0f : 1f/fps;
                    f.InactiveDrop(dt); f.InactiveEngine(dt);
                    ReferenceFade(expected[0],1f,dt); ReferenceFade(expected[1],1f,dt);
                    ReferenceFade(expected[2],.85f,dt);
                    for(int j=0;j<3;j++) Same(sources[j],expected[j]);
                }
                Check(f.dropLoopsSettled && f.engineLoopSettled,"Fade never retired");
                Check(f.landingCues==1 && f.previousLand==42 && !f.wasDriving && f.vehicleGear==1,
                    "Landing/vehicle transition changed");
                foreach(var s in sources) { s.reads=s.writes=0; }
                for(int i=0;i<1200;i++) { f.InactiveDrop(1f/fps); f.InactiveEngine(1f/fps); }
                foreach(var s in sources) Check(s.reads==0 && s.writes==0,"Silent loops still touched engine");
                // Real new flight/drive must invalidate silence and resume fading.
                f.FlightBegan(); f.DrivingBegan();
                foreach(var s in sources) { AudioFixture.Begin(s,new AudioClip()); s.rawVolume=.8f; }
                f.InactiveDrop(1f/fps); f.InactiveEngine(1f/fps);
                foreach(var s in sources) Check(s.rawVolume<.8f && s.reads>0,"Reentry kept stale silent cache");
            }
        Check(AudioFixture.Apply(null,0,1,.1f),"Missing source should be quiet");
        Check(AudioFixture.Apply(new AudioSource(),0,1,.1f),"Missing clip should be quiet");
        var tiny=new AudioSource { rawClip=new AudioClip(),rawVolume=.0005f,rawPitch=.6f,rawPlaying=true };
        Check(!AudioFixture.Apply(tiny,0,1,.001f),"Stop threshold prematurely retired pitch fade");
        Check(!tiny.rawPlaying,"Audible-stop threshold changed");
    }
    private static void AnimationStep(AnimationFixture f,float wanted,float dt)
    {
        float before=f.animations.weights[1]; int writes=f.animations.writes;
        f.Tick(wanted,dt);
        float next=f.animations.weights[1], idle=f.animations.weights[0];
        Check(next>=0f && next<=1f && idle>=0f && idle<=1f && Math.Abs(next+idle-1f)<.000001f,
            "Animation weights lost their normalized bounded range");
        Check(next>=Math.Min(before,wanted)-.000001f && next<=Math.Max(before,wanted)+.000001f &&
            Math.Abs(next-wanted)<=Math.Abs(before-wanted)+.000001f,
            "Animation blend overshot or moved away from its target");
        Check(f.animations.writes-writes==(next==before ? 0 : 2),
            "Animation wrote unchanged weights or did not update both mixer inputs once");
        if(dt==0f) Check(next==before,"Zero elapsed time changed the animation blend");
        if(dt>.001f && Math.Abs(before-wanted)>.001f)
            Check(next!=before,"A moving animation target failed to make progress");
    }
    private static float SettleAnimation(AnimationFixture f,float wanted,int fps)
    {
        float elapsed=0f,dt=1f/fps;
        for(int frame=0;frame<fps && f.animations.weights[1]!=wanted;frame++)
        { AnimationStep(f,wanted,dt); elapsed+=dt; }
        Check(f.animations.weights[1]==wanted,"Animation did not converge within one second");
        return elapsed;
    }
    private static void Animation()
    {
        var f=new AnimationFixture();
        for(int i=0;i<2000;i++) f.Tick(0,1f/60);
        Check(f.animations.writes==0,"Idle mixer was rewritten");
        for(int i=0;i<120;i++) f.Tick(1,1f/60);
        Check(f.animations.weights[0]==0 && f.animations.weights[1]==1,"Run blend did not converge");
        int old=f.animations.writes;
        for(int i=0;i<2000;i++) f.Tick(1,1f/60);
        Check(f.animations.writes==old,"Steady run mixer was rewritten");

        var patrol=new AnimationFixture(true);
        for(int i=0;i<2000;i++) patrol.Tick(0,1f/60);
        Check(patrol.animations.writes==0 && patrol.animations.weights[0]==1f,
            "Three-input idle mixer was rewritten or lost its idle pose");
        for(int i=0;i<120;i++) patrol.Tick(1f,1f/60);
        Check(patrol.animations.weights[0]==0f && patrol.animations.weights[1]==0f &&
            patrol.animations.weights[2]==1f,"Patrol did not reach the walk pose");
        int patrolWrites=patrol.animations.writes;
        for(int i=0;i<2000;i++) patrol.Tick(1f,1f/60);
        Check(patrol.animations.writes==patrolWrites,"Steady walk mixer was rewritten");

        // Response requirements replace equality to the obsolete 4/s ramp.
        // Starts take at most 200ms; stopped feet settle within 100ms plus
        // one rendered frame, with visible interpolation at ordinary rates.
        foreach(int fps in new[]{10,15,30,60,90,120})
        {
            var response=new AnimationFixture(); float dt=1f/fps;
            AnimationStep(response,1f,dt);
            Check(response.animations.weights[1]>0f && response.animations.weights[1]<1f,
                "Run onset snapped instantly or stayed idle");
            float start=dt+SettleAnimation(response,1f,fps);
            Check(start<=.20f+.00001f,"Run onset missed the 200ms response budget");
            AnimationStep(response,0f,dt);
            if(fps>=30) Check(response.animations.weights[1]>0f,"Idle transition snapped in one ordinary frame");
            float stop=dt+SettleAnimation(response,0f,fps);
            Check(stop<=.10f+dt+.00001f,"Stopped motion failed to settle promptly into idle");
            SettleAnimation(response,.35f,fps);
            int settledWrites=response.animations.writes;
            for(int i=0;i<200;i++) AnimationStep(response,.35f,dt);
            Check(response.animations.writes==settledWrites,"Steady partial movement rewrote mixer weights");
        }

        // Partitioning the same elapsed interval must not change the result.
        // Compare production calls with each other, not an imitation formula.
        float[] starts={0f,1f,0f,1f},targets={1f,0f,.35f,.35f},seconds={.12f,.06f,.04f,.05f};
        for(int scenario=0;scenario<starts.Length;scenario++)
        {
            float reference=-1f;
            foreach(int slices in new[]{1,2,4,12})
            {
                var partition=new AnimationFixture(); partition.Tick(starts[scenario],1f);
                for(int i=0;i<slices;i++) AnimationStep(partition,targets[scenario],seconds[scenario]/slices);
                if(reference<0f) reference=partition.animations.weights[1];
                Check(Math.Abs(partition.animations.weights[1]-reference)<.00001f,
                    "Animation response changed with frame partitioning");
            }
        }
        var rng=new Random(20261119);
        for(int i=0;i<20000;i++)
        {
            float wanted=i%11==0 ? 0f : i%17==0 ? .024f : (float)rng.NextDouble();
            float dt=i%19==0 ? 0f : .001f+(float)(rng.NextDouble()*.119);
            AnimationStep(f,wanted,dt);
        }
        f.Rebuild(); f.Tick(0,.016f);
        Check(f.animations.weights[0]==1 && f.animations.weights[1]==0 && f.animations.writes==0,
            "Rebuilt graph had stale blend");
    }
    private static void Canopy(int fps)
    {
        float dt=1f/fps;
        var f=new AudioFixture();
        for(int flight=1;flight<=2;flight++)
        {
            for(int i=0;i<fps;i++) f.Step(AudioFixture.AarisOfflineDrop.DropPhase.InPlane,dt);
            var plane=f.planeLoop;
            Check(plane.rawPlaying && plane.rawVolume==.65f && plane.plays==flight,"Plane restart");
            var reference=Copy(plane);
            for(int i=0;i<fps;i++)
            {
                float step=i%9==0 ? 0f : dt;
                f.Step(AudioFixture.AarisOfflineDrop.DropPhase.Freefall,step);
                ReferenceFade(reference,1f,step);
                Same(plane,reference);
            }
            Check(plane.stops==flight && !plane.rawPlaying && plane.rawVolume==0,"Engine fade");
            plane.reads=plane.writes=0;
            f.Step(AudioFixture.AarisOfflineDrop.DropPhase.Opening,dt);
            for(int i=0;i<20*fps;i++) f.Step(AudioFixture.AarisOfflineDrop.DropPhase.Gliding,dt);
            Check(f.windLoop.rawPlaying && f.windLoop.rawVolume==.30f && f.windLoop.rawPitch==.85f,
                "Live canopy wind did not reach its target");
            Console.WriteLine("Glide Hz="+fps+" flight="+flight+" retired engine reads="+plane.reads);
            Check(plane.reads==0 && plane.writes==0,"Retired plane polled during glide");
            for(int i=0;i<fps;i++) f.InactiveDrop(dt);
            Check(plane.reads==0 && !f.windLoop.rawPlaying && f.landingCues==flight &&
                f.opens==flight && f.jumps==flight,"Drop cue or independent fade changed");
        }
    }
    public static void Main()
    {
        foreach(int fps in new[]{30,60,90,120}) Canopy(fps);
        new VolleyFixture().LocalMix();
        new VolleyFixture().Mix();
        new VolleyFixture().Run();
        Audio(); Animation(); ForestRecovery(); ForestMotion();
        Console.WriteLine("IDLE_AUDIO_ANIMATION_UNIT_PASS checks="+checks);
        Console.WriteLine("SILENT_FRAMES=216000 LOOP_SOURCE_READS=0 LOOP_SOURCE_WRITES=0 after settling");
        Console.WriteLine("STEADY_MIXER_TICKS=8000 EXTRA_WEIGHT_WRITES=0");
        Console.WriteLine("Controlled API fixtures only; no Unity audio output or device FPS proof.");
    }
}
