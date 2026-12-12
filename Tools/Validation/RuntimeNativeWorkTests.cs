// The runner injects actual production C# bodies into these controlled fixtures.
// This exercises policy and state transitions, not native Unity/PhysX or FPS.
using System;
using System.Collections.Generic;
using UnityEngine;

// The runner inserts production collider loop bodies. Record their calls to
// the shared frame gate without pretending to execute Unity/Android native work.
internal static class AarisMobileStreamingFrameGate
{
    internal static int Claimed;
    internal static void ResetClaims() { Claimed = 0; }
    internal static void ReservePhysicsStreamingFrame() { Claimed++; }
}

namespace UnityEngine
{
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float a, float b, float c) { x=a; y=b; z=c; }
        public static Vector3 operator -(Vector3 a, Vector3 b) =>
            new Vector3(a.x-b.x, a.y-b.y, a.z-b.z);
        public float sqrMagnitude => x*x + y*y + z*z;
    }
    public struct Bounds
    {
        public Vector3 center, extents;
        public Bounds(Vector3 c, Vector3 e) { center=c; extents=e; }
        public Vector3 ClosestPoint(Vector3 p) => new Vector3(
            Math.Max(center.x-extents.x, Math.Min(center.x+extents.x,p.x)),
            Math.Max(center.y-extents.y, Math.Min(center.y+extents.y,p.y)),
            Math.Max(center.z-extents.z, Math.Min(center.z+extents.z,p.z)));
        public bool Intersects(Bounds b) =>
            Math.Abs(center.x-b.center.x) <= extents.x+b.extents.x &&
            Math.Abs(center.y-b.center.y) <= extents.y+b.extents.y &&
            Math.Abs(center.z-b.center.z) <= extents.z+b.extents.z;
    }
    public sealed class GameObject { public bool activeInHierarchy = true; }
    public sealed class Collider
    {
        public bool isTrigger;
        public readonly GameObject gameObject = new GameObject();
        public bool state, destroyed;
        public int gets, sets;
        public bool enabled { get { gets++; if(destroyed) throw new Exception("Destroyed collider read"); return state; }
                              set { sets++; state=value; } }
        public static bool operator ==(Collider a, Collider b)
        {
            if(ReferenceEquals(a,b)) return true;
            if(ReferenceEquals(a,null)) return b.destroyed;
            if(ReferenceEquals(b,null)) return a.destroyed;
            return false;
        }
        public static bool operator !=(Collider a, Collider b) => !(a==b);
        public override bool Equals(object other) => ReferenceEquals(this,other);
        public override int GetHashCode() => base.GetHashCode();
    }
}

// Shared controlled union-of-world-boxes provider, not Unity transformed-box
// geometry. The runner injects it from BoundedColliderProbeTests.cs unchanged.
/* CONTROLLED_ARCHITECTURAL_COVER */

internal sealed class ColliderFixture
{
    internal Collider[] obstacles=new Collider[1];
    internal Bounds[] worldBounds=new Bounds[1];
    internal bool[] streamed=new bool[1];
    internal bool[] disabledByStreaming=new bool[1];
    internal AarisArchitecturalCover[] architecturalCover=new AarisArchitecturalCover[1];
    private int query=1;
    private int[] visited=new int[1], wanted=new int[1];
    private List<int> nextActive=new List<int>();
    internal Vector3 lastPosition;
    internal bool Grid(float enterLimit,float retainLimit)
    {
        visited[0]=wanted[0]=0; nextActive.Clear();
        foreach(int i in new[]{0}) { /* GRID_BODY */ }
        return nextActive.Count==1 && wanted[0]==query;
    }
    internal bool Oversized(float enterLimit,float retainLimit)
    {
        visited[0]=wanted[0]=0; nextActive.Clear();
        foreach(int i in new[]{0}) { /* OVERSIZED_BODY */ }
        return nextActive.Count==1 && wanted[0]==query;
    }
    private bool ArchitecturalBoundsBlocked(int index, Bounds probe)
    { /* ARCHITECTURAL_BOUNDS_BODY */ }
    internal bool Probe(Collider c, Bounds probe, bool includeActive=false)
    {
        int i=0;
        return /* PROBE_EXPRESSION */ false;
    }
}

internal sealed class AarisOfflineRival
{
    internal int SpatialSlot, reads;
    internal bool alive = true;
    internal bool IsAlive { get { reads++; return alive; } }
    internal AarisOfflineRival transform => this;
    internal Vector3 position;
}

internal sealed class HuntFixture
{
    private const int RivalCount = 100;
    internal readonly AarisOfflineRival[] rivals = new AarisOfflineRival[RivalCount];
    internal readonly AarisOfflineRival player = new AarisOfflineRival();
    internal AarisOfflineRival bounty;
    internal int activeRivals = RivalCount, bountyNumber, wakes, sounds, removals;
    internal float nextStatusTick = 1f;
    internal bool CanEngage = true;
    private HuntFixture AarisTacticalAwareness => this;
    private HuntFixture AarisAudioDirector => this;
    private void WakeBountyDisplay() { wakes++; }
    private void TargetAcquired(Vector3 origin) { sounds++; }
    // Count calls to other subsystems. Their native state is covered in Play Mode.
    private void ForgetDormantRival(int slot) { removals++; }
    private void RemoveRivalSpacingSlot(int slot) { removals++; }
    private void RemoveRivalSpatialSlot(int slot) { removals++; }
    private void ClearRivalContact(int slot) { removals++; }
    internal void Tick() { AcquireBounty(); }
    /* HUNT_METHODS */
}

internal static class RuntimeNativeWorkTests
{
    private static int checks, skippedStateReads;
    private static void Check(bool ok,string message)
    { checks++; if(!ok) throw new Exception(message); }
    private static void Colliders()
    {
        var rng=new Random(20261119);
        for(int sample=0;sample<12000;sample++)
        {
            var bounds=new Bounds(new Vector3((float)(rng.NextDouble()*600-300),
                (float)(rng.NextDouble()*80-40),(float)(rng.NextDouble()*600-300)),
                new Vector3((float)(rng.NextDouble()*80),20,(float)(rng.NextDouble()*80)));
            var player=new Vector3((float)(rng.NextDouble()*120-60),0,
                (float)(rng.NextDouble()*120-60));
            foreach(bool oversized in new[]{false,true})
                foreach(int mode in new[]{0,1,2,3}) // null, destroyed, off, on
                {
                    Collider c=mode==0 ? null : new Collider { destroyed=mode==1,state=mode==3 };
                    var f=new ColliderFixture { lastPosition=player };
                    f.obstacles[0]=c; f.worldBounds[0]=bounds;
                    f.disabledByStreaming[0]=mode==2;
                    Vector3 q=bounds.ClosestPoint(player);
                    float dx=q.x-player.x, dz=q.z-player.z;
                    float d2=dx*dx+dz*dz;
                    bool expected=mode>=2 && d2 <= (mode==3 ? 61f*61f : 55f*55f);
                    AarisMobileStreamingFrameGate.ResetClaims();
                    bool accepted=oversized ? f.Oversized(55f*55f,61f*61f) :
                                             f.Grid(55f*55f,61f*61f);
                    Check(accepted==expected,"Activation/hysteresis changed");
                    // A no-op scan must not claim the optional streamer's
                    // frame. Exactly one originally-off solid entering range
                    // should reserve native physics before it is enabled.
                    int expectedClaims=mode==2 && expected ? 1 : 0;
                    Check(AarisMobileStreamingFrameGate.Claimed==expectedClaims,
                          "Collider change/idle frame admission mismatch");
                    if(mode>=2)
                    {
                        Check(c.state==(expected || mode==3),"Collider state changed incorrectly");
                        Check(f.disabledByStreaming[0]==(mode==2 && !expected),
                            "Reactivated cover is no longer disabled by streaming");
                        if(d2>61f*61f) { Check(c.gets==0 && c.sets==0,"Far native state read"); skippedStateReads++; }
                        else Check(c.gets == 1, "Eligible collider must read native state only once");
                    }
                    foreach(bool managed in new[]{false,true})
                    {
                        f.streamed[0]=managed;
                        if(mode!=0) { c.gets=c.sets=0; }
                        var probe=new Bounds(player,new Vector3(1,1,1));
                        bool intersects=bounds.Intersects(probe);
                        bool blocked=managed && intersects && mode>=2 && !c.state;
                        Check(f.Probe(c,probe)==blocked,"Inactive-cover decision changed");
                        if(mode>=2 && !intersects) Check(c.gets==0,"Nonintersecting native state read");
                    }
                }
        }
        // Exact hysteresis boundaries and elevated/long structures.
        foreach(float distance in new[]{0f,55f,55.001f,61f,61.001f})
            foreach(bool active in new[]{false,true})
            {
                var f=new ColliderFixture();
                f.obstacles[0]=new Collider { state=active };
                f.disabledByStreaming[0]=!active;
                f.worldBounds[0]=new Bounds(new Vector3(distance,200,0),new Vector3(0,1,0));
                Check(f.Grid(55f*55f,61f*61f)==(distance<=(active?61f:55f)),"Boundary changed");
            }
        var externallyDisabled = new ColliderFixture();
        externallyDisabled.obstacles[0] = new Collider { state=false };
        AarisMobileStreamingFrameGate.ResetClaims();
        Check(!externallyDisabled.Grid(55f*55f, 61f*61f) &&
            !externallyDisabled.obstacles[0].state &&
            AarisMobileStreamingFrameGate.Claimed == 0,
            "Streaming must not resurrect an intentionally disabled collider");
    }
    private static void ArchitecturalProbe()
    {
        // This fixture's Bounds constructor takes HALF extents (unlike Unity's
        // size constructor). Keep the explicit 2.4m-wide, 2.8m-high opening.
        var f=new ColliderFixture();
        var c=new Collider { state=false };
        f.obstacles[0]=c; f.streamed[0]=true; f.disabledByStreaming[0]=true;
        f.worldBounds[0]=new Bounds(new Vector3(0f,1.5f,0f),new Vector3(3f,1.5f,.15f));
        var cover=new AarisArchitecturalCover(
            new Bounds(new Vector3(-2.1f,1.5f,0f),new Vector3(.9f,1.5f,.15f)),
            new Bounds(new Vector3(2.1f,1.5f,0f),new Vector3(.9f,1.5f,.15f)),
            new Bounds(new Vector3(0f,2.9f,0f),new Vector3(1.2f,.1f,.15f)));
        f.architecturalCover[0]=cover;
        var aperture=new Bounds(new Vector3(0f,.95f,0f),new Vector3(.3f,.85f,.2f));
        var pier=new Bounds(new Vector3(-2.1f,.95f,0f),new Vector3(.3f,.85f,.2f));
        foreach (bool active in new[] { false,true })
        {
            c.state=active;
            Check(!f.Probe(c,aperture),"physical doorway refinement blocked an opening");
            Check(f.Probe(c,pier)==!active,"physical solid refinement changed active admission");
            Check(!f.Probe(c,aperture,true) && f.Probe(c,pier,true),
                "virtual doorway/pier refinement disagrees with authored solids");
        }
        c.state=false; f.disabledByStreaming[0]=false;
        Check(!f.Probe(c,pier,true),"virtual refinement resurrected external disable");
        f.disabledByStreaming[0]=true;
        c.isTrigger=true;
        Check(!f.Probe(c,pier,true),"virtual refinement admitted a trigger as solid");
        c.isTrigger=false; c.gameObject.activeInHierarchy=false;
        Check(!f.Probe(c,pier,true),"virtual refinement admitted inactive geometry");
        c.gameObject.activeInHierarchy=true;
        int calls=cover.OverlapCalls;
        cover.HasPreparedShapes=false;
        Check(f.Probe(c,aperture) && f.Probe(c,aperture,true) && cover.OverlapCalls==calls,
            "unprepared architectural metadata must retain solid fallback");
        f.architecturalCover[0]=null;
        Check(f.Probe(c,aperture,true),"missing architectural entry failed open");
        f.architecturalCover=null;
        Check(f.Probe(c,aperture,true),"missing architectural cache failed open");
        Console.WriteLine("ARCHITECTURAL_EXPRESSION_DISPATCH=PRODUCTION PROVIDER=CONTROLLED_AXIS_ALIGNED_SOLIDS");
    }
    private static void Hunt()
    {
        var f = new HuntFixture();
        for (int i=0; i<100; i++)
            f.rivals[i] = new AarisOfflineRival { SpatialSlot=i, position=new Vector3(101-i,0,0) };
        f.CanEngage=false;
        f.Tick();
        Check(f.bounty==null && f.sounds==0, "Locked before match");
        f.CanEngage=true;
        f.rivals[98].position=new Vector3(-2,0,0);
        f.Tick();
        var first=f.rivals[98];
        Check(f.bounty==first && f.sounds==1 && f.nextStatusTick==0, "Nearest or stable tie broken");
        var other=f.rivals[0];
        other.position=new Vector3(0,0,0);
        for (int i=0; i<1000; i++)
        {
            first.position=new Vector3(i,1,-i);
            f.Tick();
            Check(f.TryGetBounty(out Vector3 p,out int n) && n==1 && p.x==i && p.z==-i,
                "Moving actor or sequence lost");
        }
        Check(other.reads==1 && f.sounds==1 && f.wakes==1, "Live reads rescanned roster or replayed feedback");
        f.RemoveRival(other);
        f.RemoveRival(other);
        Check(f.bounty==first && f.activeRivals==99 && f.removals==4, "Off-target or duplicate death changed lock");
        first.alive=false;
        Check(!f.TryGetBounty(out Vector3 stale,out int old) && old==0, "Dead lock still visible");
        f.RemoveRival(first);
        Check(f.bounty==f.rivals[99] && f.sounds==2 && f.bountyNumber==2, "Missing synchronous second lock");
        f.RemoveRival(f.bounty);
        Check(f.bounty==f.rivals[97] && f.sounds==3 && f.bountyNumber==3, "Missing synchronous third lock");
        for (int i=97; i>=1; i--)
        {
            Check(f.bounty==f.rivals[i], "Out-of-order re-lock");
            f.RemoveRival(f.bounty);
        }
        Check(f.activeRivals==0 && f.bounty==null && f.sounds==99 && f.removals==400 &&
            !f.TryGetBounty(out Vector3 last,out int end) && end==0, "Phantom final target");
    }
    public static void Main()
    {
        Colliders(); ArchitecturalProbe(); Hunt();
        Console.WriteLine("RUNTIME_NATIVE_WORK_UNIT_PASS checks="+checks);
        Console.WriteLine("FAR_CANDIDATES_WITH_ZERO_STATE_READS="+skippedStateReads);
        Console.WriteLine("LIVE_HUNT_READS=1000 EXTRA_ROSTER_SCANS=0 REMOVED_RIVALS=100");
        Console.WriteLine("Controlled API fixtures; no native Unity/PhysX or Android FPS claim.");
    }
}
