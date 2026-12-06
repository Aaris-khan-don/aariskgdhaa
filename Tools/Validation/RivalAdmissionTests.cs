// The runner appends this to the existing controlled Unity API fixture and
// inserts exact production spawn/presentation blocks, not a policy mirror.
namespace Aaris.MapReview
{
    internal sealed class RivalAdmissionDirectorFixture
    {
        /* RIVAL_LIMITS */
        private readonly bool[] populatedSlots = new bool[RivalCount];
        private int attemptedSlots, spawnedRivals, spawnPasses;
        private bool spawnComplete;
        private float nextSpawn = 0.6f;
        private readonly MatchEndFixture matchEnd = new MatchEndFixture();
        private sealed class MatchEndFixture { internal void FailMatchSetup() { throw new System.Exception("Fixture failed population"); } }
        internal int Spawned => spawnedRivals;
        internal int Attempted => attemptedSlots;
        internal bool Complete => spawnComplete;
        internal void MarkFirstPopulated() { populatedSlots[0]=true; }
        internal bool Admission() => CanAttemptRivalSpawn();
        internal void Tick()
        {
            /* SPAWN_UPDATE */
        }
        private void TrySpawnSlot(int slot)
        {
            // Native terrain/placement is the controlled boundary. Every test
            // slot is valid, so we can observe production admission/bookkeeping.
            if (populatedSlots[slot]) throw new System.Exception("Resurrected populated slot");
            populatedSlots[slot]=true;
            spawnedRivals++;
        }
        /* SPAWN_ADMISSION */
    }

    internal sealed class VehicleRequiredPollFixture
    {
        private float nextPoll;
        private sealed class Record { internal float nextProbe; }
        private readonly Record record = new Record();
        internal int Builds;
        internal void Tick(float now)
        {
            /* VEHICLE_POLL_CADENCE */
            while (true)
            {
                /* VEHICLE_REQUIRED_ADMISSION */
                Builds++; // Native build is the controlled successful boundary.
                break;
            }
        }
    }

    internal sealed class RivalPresentationFixture
    {
        /* FAR_VISUAL_LIMIT */
        private bool visualBuilt;
        private UnityEngine.GameObject visualRoot, farVisualRoot;
        private float rigAdmissionDeadline=-1f, proxyAdmissionDeadline=-1f;
        private float nextVisualCheck, staggeredVisualDelay;
        /* VISIBLE_BODY_PROPERTY */
        internal int Rigs, Proxies;
        private void BuildVisual() { Rigs++; visualBuilt=true; visualRoot=new UnityEngine.GameObject { activeSelf=true }; }
        private void BuildDistantVisual() { Proxies++; farVisualRoot=new UnityEngine.GameObject { activeSelf=true }; }
        internal void Tick(float now, float playerDistanceSqr, bool cameraRelevant)
        {
            /* PRESENTATION_CADENCE_OPEN */
            /* RIG_PRESENTATION */
            /* PROXY_PRESENTATION */
            /* PRESENTATION_RETRY */
            }
        }
    }
}
internal static class RivalAdmissionTests
{
    private static int checks, failures;
    private static void Check(bool condition,string label)
    { checks++; if (!condition) { failures++; System.Console.WriteLine("FAIL "+label); } }
    private static void Configure()
    {
        typeof(Aaris.MapReview.AarisMobileStreamingFrameGate).GetMethod("Reset",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static).Invoke(null,null);
        UnityEngine.SystemInfo.ram=4096; UnityEngine.SystemInfo.gpu="Adreno (TM) 610";
        UnityEngine.Application.targetFrameRate=30;
        UnityEngine.Screen.resolution=new UnityEngine.Resolution { refreshRateRatio=new UnityEngine.RefreshRate { value=60d } };
        Aaris.MapReview.AarisAndroidThermalGovernor.ModerateThermalPressure=false;
        Aaris.MapReview.AarisAndroidThermalGovernor.SuspendSpeculativePrefetch=false;
        UnityEngine.Resources.requests=0;
    }
    private static void Frame(int frame,float delta=.04f,bool freshPressure=false)
    {
        UnityEngine.Time.frameCount=frame;
        UnityEngine.Time.unscaledDeltaTime=delta;
        UnityEngine.Time.time=UnityEngine.Time.unscaledTime=frame*delta;
        UnityEngine.Time.timeScale=1f;
        Aaris.MapReview.AarisMobileStreamingFrameGate.BeginBudgetFrame();
        if (freshPressure || frame==1 || frame%15==0)
            Aaris.MapReview.AarisMobileStreamingFrameGate.ObserveFrameTiming(12d,40d,(ulong)frame);
    }
    private static void PopulationProgress()
    {
        Configure();
        var director=new Aaris.MapReview.RivalAdmissionDirectorFixture();
        int first=0, complete=0, previous=0;
        for (int frame=1;frame<=3600;frame++)
        {
            Frame(frame);
            director.Tick();
            if (director.Spawned>previous)
            {
                if (first==0) first=frame;
                Check(director.Spawned==previous+1,"one population attempt per admitted native frame");
                Check(!Aaris.MapReview.AarisMobileStreamingFrameGate.TryClaimSceneRetirement(),"spawn and retirement shared one native frame");
            }
            previous=director.Spawned;
            Check(!Aaris.MapReview.AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),"required spawn leaked into optional General work");
            if (director.Complete && complete==0) complete=frame;
        }
        System.Console.WriteLine("RIVAL_POPULATION spawned="+director.Spawned+" firstFrame="+first+" completeFrame="+complete);
        Check(director.Spawned==100 && director.Complete,"100 valid authored logical slots finish under sustained fresh 40ms GPU pressure");
        Check(first>0 && first<100,"first due population attempt makes bounded progress");
        Configure(); Frame(2,.016f,true);
        director=new Aaris.MapReview.RivalAdmissionDirectorFixture();
        Check(!director.Admission() && director.Attempted==0,"denied population admission does not consume a slot");
        Configure();
        UnityEngine.Time.frameCount=1;UnityEngine.Time.unscaledTime=UnityEngine.Time.time=.016f;UnityEngine.Time.unscaledDeltaTime=.016f;
        Aaris.MapReview.AarisMobileStreamingFrameGate.BeginBudgetFrame();
        director=new Aaris.MapReview.RivalAdmissionDirectorFixture();director.MarkFirstPopulated();
        Check(director.Admission() && Aaris.MapReview.AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
            "already populated retry slot consumes no native admission");
    }
    private static void RequiredVehiclePollProgress()
    {
        Configure();
        var world=new Aaris.MapReview.VehicleRequiredPollFixture();
        for (int frame=1;frame<=900;frame++)
        {
            Frame(frame);
            int before=world.Builds;
            world.Tick(UnityEngine.Time.time);
            if (world.Builds>before)
                Check(!Aaris.MapReview.AarisMobileStreamingFrameGate.TryClaimUrgentSceneLoad(),
                    "vehicle pressure retry retains same-frame exclusivity");
            Check(!Aaris.MapReview.AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild(),
                "vehicle poll fairness leaked into optional General");
        }
        System.Console.WriteLine("REQUIRED_VEHICLE_POLL builds="+world.Builds);
        Check(world.Builds>=10,"actual 0.3s required vehicle poll escapes prior-frame pressure phase lock");
    }

    private static void PresentationProgress()
    {
        foreach (int scenario in new[] { 0,1,2,3,4,5 })
        {
            Configure();
            var rival=new Aaris.MapReview.RivalPresentationFixture();
            float distance=scenario==0?40f:scenario==1||scenario==2?80f:scenario==5?485f:250f;
            bool camera=scenario==1||scenario==3||scenario==5;
            for (int frame=1;frame<=900;frame++)
            {
                Frame(frame);
                rival.Tick(UnityEngine.Time.time,distance*distance,camera);
                Check(!Aaris.MapReview.AarisMobileStreamingFrameGate.TryClaimMeasuredWork(Aaris.MapReview.AarisMobileStreamingFrameGate.Work.General,true),
                    "rival fairness elevated explicitly due General work");
            }
            System.Console.WriteLine("RIVAL_PRESENTATION scenario="+scenario+" rigs="+rival.Rigs+" proxies="+rival.Proxies);
            if (scenario==0 || scenario==1) Check(rival.Rigs==1,"actual near or visible <105m rival receives its rig");
            if (scenario==3) Check(rival.Proxies==1 && rival.Rigs==0,"visible 250m rival receives existing proxy without detailed rig");
            if (scenario==2 || scenario==4 || scenario==5)
                Check(rival.Rigs==0 && rival.Proxies==0,"hidden or out-of-range rival acquires no new presentation work");
        }
        Configure();
        for (int frame=1;frame<=240;frame++)
        {
            Frame(frame);
            Check(!Aaris.MapReview.AarisMobileStreamingFrameGate.TryClaimMeasuredWork(Aaris.MapReview.AarisMobileStreamingFrameGate.Work.RivalRig,false) &&
                !Aaris.MapReview.AarisMobileStreamingFrameGate.TryClaimMeasuredWork(Aaris.MapReview.AarisMobileStreamingFrameGate.Work.RivalProxy,false),
                "non-due rig/proxy queue bypassed measured pressure");
        }
    }
    private static bool Claim(int kind,Aaris.MapReview.RivalAdmissionDirectorFixture director)
    {
        if (kind==0) return director.Admission();
        return Aaris.MapReview.AarisMobileStreamingFrameGate.TryClaimMeasuredWork(kind==1?
            Aaris.MapReview.AarisMobileStreamingFrameGate.Work.RivalRig:
            Aaris.MapReview.AarisMobileStreamingFrameGate.Work.RivalProxy,true);
    }
    private static void RequiredRivalFences()
    {
        for (int kind=0;kind<3;kind++)
        {
            Configure();var director=new Aaris.MapReview.RivalAdmissionDirectorFixture();
            Frame(2,.016f,true);Check(!Claim(kind,director),"required rival initial pressure wait");
            Frame(40,.016f,true);
            Aaris.MapReview.AarisMobileStreamingFrameGate.ProtectInteraction(Aaris.MapReview.AarisMobileStreamingFrameGate.FrameActivity.Shot,1);
            Check(!Claim(kind,director),"required rival cannot bypass shot frame");
            Frame(41,.016f);Check(!Claim(kind,director),"required rival cannot bypass interaction tail");
            Frame(42,.016f);
            typeof(Aaris.MapReview.AarisMobileStreamingFrameGate).GetField("frameStartTicks",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static).SetValue(null,
                Aaris.MapReview.AarisMobileStreamingFrameGate.Timestamp()-System.Diagnostics.Stopwatch.Frequency/25);
            Check(!Claim(kind,director),"required rival cannot spend an already overloaded current CPU frame");
            Frame(43,.016f);var request=new UnityEngine.ResourceRequest();
            Aaris.MapReview.AarisMobileStreamingFrameGate.TrackEssentialWeaponLoad(request);
            Check(!Claim(kind,director),"required rival cannot overlap essential import");
            Frame(44,.016f);request.isDone=true;
            Check(!Claim(kind,director),"required rival cannot overlap import completion");
            Frame(45,.016f);Check(Claim(kind,director),"required rival resumes after physical fences clear");
            Check(!Claim(kind,director),"required rival cannot double-claim native frame");
            Configure();director=new Aaris.MapReview.RivalAdmissionDirectorFixture();
            UnityEngine.Time.frameCount=10;UnityEngine.Time.time=UnityEngine.Time.unscaledTime=.16f;UnityEngine.Time.unscaledDeltaTime=.016f;
            Aaris.MapReview.AarisMobileStreamingFrameGate.BeginBudgetFrame();
            Aaris.MapReview.AarisAndroidThermalGovernor.SuspendSpeculativePrefetch=true;
            Check(Claim(kind,director),"first required rival work under thermal pressure");
            UnityEngine.Time.frameCount=11;UnityEngine.Time.time=UnityEngine.Time.unscaledTime=.176f;
            Aaris.MapReview.AarisMobileStreamingFrameGate.BeginBudgetFrame();
            Check(!Claim(kind,director),"required rival retains severe four-frame thermal spacing");
            Check(Aaris.MapReview.AarisMobileStreamingFrameGate.ThermalSpacingDeferredAttempts>0,
                "required rival thermal spacing recorded by existing gate");
            UnityEngine.Time.frameCount=14;UnityEngine.Time.time=UnityEngine.Time.unscaledTime=.224f;
            Aaris.MapReview.AarisMobileStreamingFrameGate.BeginBudgetFrame();
            Check(Claim(kind,director),"required rival resumes after thermal interval");
        }
    }
    private static void LongHitchRecoveryRemainsProtected()
    {
        for (int kind=0;kind<3;kind++)
        {
            Configure();var director=new Aaris.MapReview.RivalAdmissionDirectorFixture();
            for (int frame=1;frame<=6;frame++)
            {
                Frame(frame,.30f,true);
                Check(!Claim(kind,director),"expired required timer cannot shorten six-frame repeated-long-hitch recovery");
            }
            Frame(7,.30f,true);
            Check(Claim(kind,director),"required rival progresses on the existing bounded long-hitch release frame");
        }
    }

    public static int Main()
    {
        try { PopulationProgress(); RequiredVehiclePollProgress(); PresentationProgress(); RequiredRivalFences(); LongHitchRecoveryRemainsProtected(); }
        catch (System.Exception e) { failures++; System.Console.WriteLine("FAIL fixture exception "+e); }
        System.Console.WriteLine("RIVAL_ADMISSION_CHECKS="+checks+" FAILURES="+failures);
        System.Console.WriteLine("Actual production gate/spawn/presentation bodies with controlled Unity/native boundaries; no AI combat, phone frame-time or GPU measurement.");
        return failures==0?0:1;
    }
}
