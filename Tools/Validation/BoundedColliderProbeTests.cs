// Controlled C# substitute: runner injects the REAL probe/refinement bodies.
// Unity/PhysX/GPU timings and native scene compilation are not simulated.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace UnityEngine
{
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x=x; this.y=y; this.z=z; }
        public static Vector3 right => new Vector3(1, 0, 0);
        public static Vector3 up => new Vector3(0, 1, 0);
        public static Vector3 forward => new Vector3(0, 0, 1);
        public static Vector3 zero => new Vector3(0, 0, 0);
        public float sqrMagnitude => x*x+y*y+z*z;
        public float magnitude => (float)Math.Sqrt(sqrMagnitude);
        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x+b.x,a.y+b.y,a.z+b.z);
        public static Vector3 operator /(Vector3 v, float k) => new Vector3(v.x/k,v.y/k,v.z/k);
        public static Vector3 operator *(Vector3 v, float k) => new Vector3(v.x*k, v.y*k, v.z*k);
        public static Vector3 operator *(float k, Vector3 v) => v*k;
    }
    public struct Vector2
    {
        public float sqrMagnitude;
        public Vector2(float x, float y) { sqrMagnitude = x*x + y*y; }
    }
    public struct Ray
    {
        public Vector3 origin, direction;
        public Vector3 GetPoint(float distance) => origin + direction * distance;
    }
    public struct Quaternion
    {
        public float x => 0f;
        public float z => 0f;
        public float y, w;
        public static Quaternion identity => new Quaternion { w=1 };
        public static Quaternion Yaw(double angle) =>
            new Quaternion { y=(float)Math.Sin(angle/2), w=(float)Math.Cos(angle/2) };
        public static Vector3 operator *(Quaternion q, Vector3 v)
        {
            float cos = 1f - 2f * q.y * q.y;
            float sin = 2f * q.w * q.y;
            return new Vector3(cos*v.x+sin*v.z, v.y, -sin*v.x+cos*v.z);
        }
    }
    public struct Bounds
    {
        public Vector3 center, extents;
        public Bounds(Vector3 c, Vector3 size) { center=c; extents=size*0.5f; }
        public Vector3 min => new Vector3(center.x-extents.x,center.y-extents.y,center.z-extents.z);
        public Vector3 max => new Vector3(center.x+extents.x,center.y+extents.y,center.z+extents.z);
        public bool Intersects(Bounds b) =>
            Math.Abs(center.x-b.center.x) <= extents.x+b.extents.x &&
            Math.Abs(center.y-b.center.y) <= extents.y+b.extents.y &&
            Math.Abs(center.z-b.center.z) <= extents.z+b.extents.z;
    }
    public static class Mathf
    {
        public static float Abs(float f) => Math.Abs(f);
        public static int FloorToInt(float f) => (int)Math.Floor(f);
        public static int CeilToInt(float f) => (int)Math.Ceiling(f);
        public static float Min(float a, float b) => Math.Min(a,b);
        public static float Max(float a, float b) => Math.Max(a,b);
    }
    public sealed class GameObject { public bool activeInHierarchy = true; }
    public sealed class Collider
    {
        public bool enabled, isTrigger;
        public readonly GameObject gameObject = new GameObject();
    }
}

// Controlled geometry provider shared with RuntimeNativeWorkTests by its runner.
// These are axis-aligned WORLD boxes with known aperture/solid answers. The
// production transformed-box/capsule math is covered by native Cover/Movement QA,
// not by this fixture. The actual dispatch helper is always injected unchanged.
internal sealed class AarisArchitecturalCover
{
    private readonly Bounds[] solids;
    internal bool HasPreparedShapes;
    internal int OverlapCalls;
    internal AarisArchitecturalCover(params Bounds[] authoredSolids)
    {
        solids=authoredSolids ?? throw new ArgumentNullException("authoredSolids");
        HasPreparedShapes=solids.Length>0;
    }
    internal bool OverlapsBoundsPrepared(Bounds probe)
    {
        OverlapCalls++;
        if (!HasPreparedShapes) throw new Exception("Unprepared geometry must fail closed before querying");
        foreach (Bounds solid in solids)
            if (solid.Intersects(probe)) return true;
        return false;
    }
}

internal sealed class ProbeFixture
{
    internal bool isActiveAndEnabled = true, indexReady = true;
    internal Collider[] obstacles;
    internal bool[] streamed, disabledByStreaming;
    internal Bounds[] worldBounds;
    internal AarisArchitecturalCover[] architecturalCover;
    internal float cellSize = 250f;
    internal int[] probeVisited;
    internal int probeQuery;
    internal readonly Dictionary<long,List<int>> cells = new Dictionary<long,List<int>>();
    internal readonly List<int> oversizedIndices = new List<int>();
    private const int MaxCellsPerProbe = /* PROBE_CAP */;
    private const int MaxCellsPerCollider = 64;

    public ProbeFixture(int count)
    {
        obstacles=new Collider[count]; streamed=new bool[count]; disabledByStreaming=new bool[count];
        worldBounds=new Bounds[count]; probeVisited=new int[count];
        architecturalCover=new AarisArchitecturalCover[count];
    }
    private int Cell(float value) => Mathf.FloorToInt(value / cellSize);
    private static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;
    private static bool Finite(Vector3 value) { /* FINITE_BODY */ }
    private bool ArchitecturalBoundsBlocked(int index, Bounds probe)
    { /* ARCHITECTURAL_BOUNDS_BODY */ }

    /* RAY_METHODS */
    internal int query, visits;
    internal float activationDistance = 55f;
    internal Vector3 lastPosition = Vector3.zero;
    internal float[] intersections;
    private void ProbeStreamedCover(int index, Ray ray, bool includeActive, ref float closest)
    {
        visits++;
        if ((includeActive ? streamed[index] : disabledByStreaming[index]) &&
            intersections[index] < closest) closest = intersections[index];
    }

    internal void Add(int i, Bounds b, bool on, bool spatial)
    {
        obstacles[i]=new Collider { enabled=on };
        disabledByStreaming[i]=!on;
        worldBounds[i]=b;
        streamed[i]=spatial;
        if (!spatial) return;
        int x0=Cell(b.min.x), x1=Cell(b.max.x);
        int z0=Cell(b.min.z), z1=Cell(b.max.z);
        long width=(long)x1-x0+1, depth=(long)z1-z0+1;
        if(width>MaxCellsPerCollider || depth>MaxCellsPerCollider ||
           width*depth>MaxCellsPerCollider)
        { oversizedIndices.Add(i); return; }
        for (int x=x0; x<=x1; x++)
          for(int z=z0; z<=z1; z++)
          {
              long key=Key(x,z);
              if (!cells.TryGetValue(key,out List<int> list))
              { list=new List<int>();cells.Add(key,list); }
              list.Add(i);
          }
    }
    internal bool Probe(Vector3 center, Vector3 halfExtents, Quaternion rotation,
        bool includeActive = false)
    { /* PROBE_BODY */ }
    internal int[] architecturalMovementCandidates;
    internal bool pier, groundAvailable = true;
    internal int samples;
    private const float VirtualGroundClearance = .08f;
    private bool HasRivalPierAlong(Vector3 from, Vector3 travel) => pier;
    private bool TryVirtualGround(float x, float z, out float height)
    { samples++; height = 0f; return groundAvailable; }
    private bool WouldCrossInactiveCover(Vector3 from, Vector3 displacement, bool includeActive)
        => Sweep(from, displacement, includeActive);
    /* MOVEMENT_METHODS */
    internal bool Hidden(Vector3 from, Vector3 displacement, Vector3[] points = null)
    {
        Vector3 result;
        int pointCount;
        /* HIDDEN_BODY */
        if (pointCount != 0) throw new Exception("unexpected path points");
        return false; // handed off to the non-outdoor path
    }
    private ProbeFixture nearbyColliders => this;
    internal bool HasPotentialInactiveObstacle(Vector3 center, Vector3 halfExtents,
        Quaternion rotation, bool includeActive = false) => Probe(center,halfExtents,rotation,includeActive);
    internal bool Sweep(Vector3 from, Vector3 displacement, bool includeActive = false)
    { /* SWEEP_BODY */ }
    internal bool Exhaustive(Vector3 center, Vector3 halfExtents, Quaternion rotation,
        bool includeActive = false)
    {
        Vector3 right=rotation*(Vector3.right*halfExtents.x);
        Vector3 up=rotation*(Vector3.up*halfExtents.y);
        Vector3 forward=rotation*(Vector3.forward*halfExtents.z);
        Vector3 e=new Vector3(Math.Abs(right.x)+Math.Abs(up.x)+Math.Abs(forward.x),
            Math.Abs(right.y)+Math.Abs(up.y)+Math.Abs(forward.y),
            Math.Abs(right.z)+Math.Abs(up.z)+Math.Abs(forward.z));
        Bounds probe=new Bounds(center,2f*e);
        for (int i=0;i<obstacles.Length;i++)
           if (streamed[i] && worldBounds[i].Intersects(probe) &&
               obstacles[i]!=null && (includeActive
                   ? !obstacles[i].isTrigger && obstacles[i].gameObject.activeInHierarchy &&
                     (obstacles[i].enabled || disabledByStreaming[i])
                   : !obstacles[i].enabled))
               return true;
        return false;
    }
}
internal static class BoundedProbeTests
{
    static int checks;
    static void Check(bool ok,string why)
    { checks++; if(!ok) throw new Exception(why); }
    static float Range(Random r,float lo,float hi) =>
        lo+(float)r.NextDouble()*(hi-lo);
    static AarisArchitecturalCover DoorSolids() => new AarisArchitecturalCover(
        new Bounds(new Vector3(-2.1f,1.5f,0f),new Vector3(1.8f,3f,.30f)),
        new Bounds(new Vector3(2.1f,1.5f,0f),new Vector3(1.8f,3f,.30f)),
        new Bounds(new Vector3(0f,2.9f,0f),new Vector3(2.4f,.2f,.30f)));
    static ProbeFixture DoorFixture(int path,int count=1)
    {
        var f=new ProbeFixture(count) { cellSize=path==0 ? 250f : .125f };
        for (int i=0;i<count;i++)
        {
            f.Add(i,new Bounds(new Vector3(0f,1.5f,0f),new Vector3(6f,3f,.30f)),false,true);
            f.architecturalCover[i]=DoorSolids();
        }
        return f;
    }
    static void ArchitecturalRefinement()
    {
        // Exercise all three production dispatch sites: normal cells,
        // oversized collider list, and bounded fallback for a giant query.
        for (int path=0;path<3;path++)
        {
            var f=DoorFixture(path);
            var metadata=f.architecturalCover[0];
            var aperture=new Vector3(0f,.95f,0f);
            var pier=new Vector3(-2.1f,.95f,0f);
            var half=new Vector3(.30f,.85f,path==2 ? 20f : .20f);
            Check(f.oversizedIndices.Count==(path==0 ? 0 : 1),"wrong architecture path setup");
            int calls=metadata.OverlapCalls;
            Check(!f.Probe(aperture,half,Quaternion.identity),"open doorway blocked by whole house bounds path="+path);
            Check(metadata.OverlapCalls==calls+1,"prepared cover not queried exactly once path="+path);
            Check((f.probeQuery==0)==(path==2),"giant query did not use bounded fallback path="+path);
            Check(f.Probe(pier,half,Quaternion.identity),"solid pier lost in architecture path="+path);
            Check(f.Probe(new Vector3(-1f,.95f,0f),half,Quaternion.identity),"aperture edge overlap missed path="+path);
            Check(f.Probe(new Vector3(0f,2.9f,0f),new Vector3(.2f,.08f,half.z),Quaternion.identity),
                "lintel above opening disappeared path="+path);
            Check(!f.Probe(aperture,half,Quaternion.identity,true) &&
                  f.Probe(pier,half,Quaternion.identity,true),"streamed-out architecture disagrees path="+path);

            f.obstacles[0].enabled=true;
            calls=metadata.OverlapCalls;
            Check(!f.Probe(pier,half,Quaternion.identity) && metadata.OverlapCalls==calls,
                "physical probe refined live collider instead of leaving it to PhysX path="+path);
            Check(!f.Probe(aperture,half,Quaternion.identity,true) &&
                  f.Probe(pier,half,Quaternion.identity,true),"live virtual architecture disagrees path="+path);
            f.obstacles[0].isTrigger=true;
            Check(!f.Probe(pier,half,Quaternion.identity,true),"architectural trigger blocked movement path="+path);
            f.obstacles[0].isTrigger=false;
            f.obstacles[0].gameObject.activeInHierarchy=false;
            Check(!f.Probe(pier,half,Quaternion.identity,true),"inactive architecture blocked movement path="+path);
            f.obstacles[0].gameObject.activeInHierarchy=true;
            f.obstacles[0].enabled=false;
            f.disabledByStreaming[0]=false;
            Check(!f.Probe(pier,half,Quaternion.identity,true),"externally disabled architecture resurrected path="+path);
            f.disabledByStreaming[0]=true;

            calls=metadata.OverlapCalls;
            metadata.HasPreparedShapes=false;
            Check(f.Probe(aperture,half,Quaternion.identity) &&
                  f.Probe(aperture,half,Quaternion.identity,true) && metadata.OverlapCalls==calls,
                "invalid cover metadata failed open or queried unprepared geometry path="+path);
            metadata.HasPreparedShapes=true;
            f.architecturalCover[0]=null;
            Check(f.Probe(aperture,half,Quaternion.identity,true),"missing cover entry failed open path="+path);
            f.architecturalCover=null;
            Check(f.Probe(aperture,half,Quaternion.identity,true),"missing cover array failed open path="+path);
            f.architecturalCover=new[] { metadata };
            calls=metadata.OverlapCalls;
            Check(!f.Probe(new Vector3(30f,.95f,0f),half,Quaternion.identity,true) &&
                  metadata.OverlapCalls==calls,"nonintersecting house queried metadata path="+path);

            var adjacent=DoorFixture(path,2);
            adjacent.architecturalCover[1]=new AarisArchitecturalCover(
                new Bounds(new Vector3(0f,1.5f,0f),new Vector3(.2f,3f,.30f)));
            Check(adjacent.Probe(aperture,half,Quaternion.identity,true) &&
                  adjacent.architecturalCover[0].OverlapCalls==1 &&
                  adjacent.architecturalCover[1].OverlapCalls==1,
                "clear first house skipped a later solid or used wrong cover index path="+path);
        }
        var sweep=DoorFixture(0);
        foreach (bool active in new[] { false,true })
        {
            sweep.obstacles[0].enabled=active;
            Check(!sweep.Sweep(new Vector3(0f,0f,-1f),Vector3.forward*2f,true),
                "continuous virtual sweep blocked by an open doorway");
            Check(sweep.Sweep(new Vector3(-2.1f,0f,-1f),Vector3.forward*2f,true),
                "continuous virtual sweep tunneled through an architectural pier");
        }
        Console.WriteLine("ARCHITECTURAL_PROBE_DISPATCH_PATHS=3 PROVIDER=CONTROLLED_AXIS_ALIGNED_SOLIDS");
    }
    static void HiddenOutdoor()
    {
        var f = new ProbeFixture(0) { architecturalMovementCandidates = new int[0] };
        var feet = new Vector3(0f, .08f, 0f);
        var step = Vector3.forward * 1.5f;
        for (int i = 0; i < 100; i++)
            Check(f.Hidden(feet, step), "open outdoor path rejected");
        Console.WriteLine("open turns=100 probes=" + f.probeQuery + " ground=" + f.samples);
        Check(f.probeQuery == 100 && f.samples == 200, "redundant grid walks or missing ground");
        f.groundAvailable = false;
        Check(!f.Hidden(feet, step), "empty cells bypassed terrain");
        f.groundAvailable = true;
        f.pier = true;
        Check(!f.Hidden(feet, step), "pier treated as open ground");
        f.pier = false;
        Check(!f.Hidden(feet, step, new Vector3[8]), "visible motion took hidden path");

        var wall = new ProbeFixture(1) { architecturalMovementCandidates = new int[1] };
        wall.Add(0, new Bounds(new Vector3(0f, 1f, .97f), new Vector3(.1f, 2f, .01f)), true, true);
        Check(!wall.Hidden(feet, Vector3.forward * .1f), "short look-ahead outside probe lost");
        Check(!wall.Hidden(feet, step), "live thin wall ignored");
        wall.obstacles[0].enabled = false;
        wall.disabledByStreaming[0] = true;
        Check(!wall.Hidden(feet, step), "streamed wall ignored");
        wall.indexReady = false;
        Check(!wall.Hidden(feet, step), "unfinished grid reported empty");
        wall.indexReady = true;
        wall.architecturalMovementCandidates = null;
        Check(!wall.Hidden(feet, step), "absent buffer reported empty");

        var rng = new Random(119);
        for (int i = 0; i < 5000; i++)
        {
            float t = (float)rng.NextDouble() * 6.28f;
            float length = i % 3 == 0 ? .72f : (float)rng.NextDouble() * 6f;
            var move = new Vector3((float)Math.Cos(t), 0f, (float)Math.Sin(t)) * length;
            var start = new Vector3(i % 2 == 0 ? -4096f : 32f, .08f, i % 5 == 0 ? 4096f : -32f);
            var center = start + move * (float)rng.NextDouble() +
                new Vector3((float)rng.NextDouble() - .5f, 1f, (float)rng.NextDouble() - .5f);
            var grid = new ProbeFixture(1) { cellSize = 32f, architecturalMovementCandidates = new int[1] };
            grid.Add(0, new Bounds(center, new Vector3(.03f, 2f, .03f)), i % 2 == 0, true);
            Check(grid.Hidden(start, move) == !grid.Sweep(start, move, true), "sweep mismatch " + i);
        }
    }

    static void ShotCover()
    {
        var ray = new Ray { origin = Vector3.zero, direction = Vector3.right };
        foreach (float range in new[] { 480f, 4096f })
        foreach (bool oversized in new[] { false, true })
        {
            var grid = new ProbeFixture(24) { cellSize = 32f, intersections = new float[24] };
            // Active wall, aperture miss, then two disabled hits far-first
            // in one cell. The oversized case bypasses the cell lists.
            for (int i = 0; i < 24; i++)
            {
                grid.Add(i, new Bounds(new Vector3(12,0,0),
                    new Vector3(16,2,oversized ? 3000 : 2)), i == 0, true);
                grid.intersections[i] = i == 0 ? 5f : i == 2 ? 18f : i == 3 ? 7f : range;
            }
            Check(grid.HasInactiveShotCover(ray, range) && grid.visits == 3,
                "sight should stop at first disabled hit");
            Check(grid.TryGetInactiveCoverHit(ray, range, out float nearest) && nearest == 7f,
                "projectile needs nearest disabled hit");
            Check(grid.HasStreamedShotCover(ray, range), "virtual cover");
            grid.query = 1;
            Check(!grid.HasInactiveShotCover(ray, 30f), "resident shortcut");
            Check(grid.TryGetInactiveCoverHit(ray, 30f, true, out nearest) && nearest == 7f,
                "pending activation needs nearest");
            grid.intersections[2] = grid.intersections[3] = range;
            grid.visits = 0;
            Check(!grid.HasInactiveShotCover(ray, range) && grid.visits == 24,
                "clear path must exhaust candidates and ignore exact endpoint");
            Check(grid.HasStreamedShotCover(ray, range), "active wall still blocks virtual fire");
        }
    }

    public static void Main()
    {
        ShotCover();
        HiddenOutdoor();
        var cover=new ProbeFixture(1);
        var body=new Vector3(.36f,.90f,.36f);
        var wallCenter=new Vector3(0f,.90f,.70f);
        cover.Add(0,new Bounds(wallCenter,new Vector3(20f,2f,.15f)),true,true);
        Check(!cover.Probe(wallCenter,body,Quaternion.identity),
            "physical probes must retain inactive-only semantics");
        Check(cover.Probe(wallCenter,body,Quaternion.identity,true),
            "virtual movement missed active authored wall");
        cover.obstacles[0].enabled=false; cover.disabledByStreaming[0]=true;
        Check(cover.Probe(wallCenter,body,Quaternion.identity,true),
            "virtual movement missed streamed-out wall");
        cover.disabledByStreaming[0]=false;
        Check(!cover.Probe(wallCenter,body,Quaternion.identity,true),
            "external wall disable must not be undone by abstract movement");
        cover.obstacles[0].enabled=true; cover.obstacles[0].isTrigger=true;
        Check(!cover.Probe(wallCenter,body,Quaternion.identity,true),
            "trigger volume must not block virtual movement");
        cover.obstacles[0].isTrigger=false; cover.obstacles[0].gameObject.activeInHierarchy=false;
        Check(!cover.Probe(wallCenter,body,Quaternion.identity,true),
            "removed wall must not trap virtual actor");
        cover.obstacles[0].gameObject.activeInHierarchy=true;
        cover.isActiveAndEnabled=false;
        Check(cover.Probe(wallCenter,body,Quaternion.identity,true),
            "temporarily disabled streaming still leaves active cover solid to virtual actors");
        cover.indexReady=false;
        Check(cover.Probe(wallCenter,body,Quaternion.identity,true) &&
              !cover.Probe(wallCenter,body,Quaternion.identity),
            "incomplete index must hold only virtual movement");

        var nearWall=new ProbeFixture(1);
        nearWall.Add(0,new Bounds(new Vector3(0f,.90f,.325f),
            new Vector3(20f,2f,.02f)),true,true);
        foreach (float distance in new[] { .35f,.70f })
        {
            Check(nearWall.Sweep(Vector3.zero,Vector3.forward*distance,true),
                "short virtual step tunneled through near-start thin wall");
            Check(!nearWall.Sweep(Vector3.zero,new Vector3(distance,0f,-distance*.09f),true),
                "clear tangent trapped by extra steering padding at sweep start");
        }
        var corner=new ProbeFixture(1);
        corner.Add(0,new Bounds(new Vector3(.40f,.90f,.05f),
            new Vector3(.02f,2f,.02f)),true,true);
        Check(corner.Sweep(Vector3.zero,new Vector3(.5f,0f,.5f),true),
            "diagonal virtual step missed intermediate swept footprint");
        Check(nearWall.Sweep(Vector3.zero,Vector3.forward*10f,true),
            "giant unverified virtual step must remain blocked");

        var rng=new Random(20261121);
        var fixture=new ProbeFixture(400);
        for (int i=0;i<fixture.obstacles.Length;i++)
        {
            float x=Range(rng,-4500,4500), z=Range(rng,-4500,4500);
            float hx=Range(rng,.1f,120f), hz=Range(rng,.1f,120f);
            if (i%71==0) { hx=3000f;hz=1200f; }
            var box=new Bounds(new Vector3(x,0,z),
                new Vector3(hx*2f,Range(rng,1f,20f),hz*2f));
            fixture.Add(i,box,i%4==0,i%19!=0);
        }
        for(int i=0;i<1500;i++)
        {
            var p=new Vector3(Range(rng,-4500,4500),0,Range(rng,-4500,4500));
            float r=Range(rng,.1f,400f);
            var half=new Vector3(r,Range(rng,.1f,5f),r*.7f);
            var rotation=Quaternion.Yaw(Range(rng,-3.14f,3.14f));
            Check(fixture.Probe(p,half,rotation)==fixture.Exhaustive(p,half,rotation),
                "small rotated vehicle/AI clearance differs from exhaustive");
            Check(fixture.Probe(p,half,rotation,true)==fixture.Exhaustive(p,half,rotation,true),
                "virtual active-plus-disabled query differs from exhaustive");
        }
        // At 250 m/cell this covers > (6,400,000/250)^2 cells. An
        // unbounded nested grid walk would effectively hang the fixture.
        for(int i=0;i<150;i++)
        {
            float x=i%2==0?0f:30000000f;
            var p=new Vector3(x,0,0);
            var half=new Vector3(3200000f,15f,3200000f);
            Check(fixture.Probe(p,half,Quaternion.identity)==
                  fixture.Exhaustive(p,half,Quaternion.identity),
                "large probe missed disabled authored bounds");
            Check(fixture.Probe(p,half,Quaternion.identity,true)==
                  fixture.Exhaustive(p,half,Quaternion.identity,true),
                "large virtual probe missed active or disabled authored bounds");
        }
        Check(fixture.Probe(new Vector3(float.NaN,0,0),
            new Vector3(1,1,1),Quaternion.identity),
            "invalid probe should fail closed");
        Check(fixture.Probe(new Vector3(0,0,0),
            new Vector3(float.PositiveInfinity,1,1),Quaternion.identity),
            "infinite probe should fail closed");
        fixture.indexReady=false;
        Check(!fixture.Probe(new Vector3(0,0,0),
            new Vector3(1,1,1),Quaternion.identity),
            "pre-index probe must retain previous fail-solid behavior");
        ArchitecturalRefinement();
        Console.WriteLine("BOUNDED_COLLIDER_PROBE_PASS checks="+checks);
        Console.WriteLine("PRODUCTION_CSHARP_METHOD_TEST; no Unity Editor/Android FPS claim");
    }
}
