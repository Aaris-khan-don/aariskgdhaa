// The runner injects actual production C# bodies into these controlled fixtures.
// This exercises policy and state transitions, not native Unity/PhysX or FPS.
using System;
using System.Collections.Generic;
using UnityEngine;
using Aaris.MapReview;
using AarisHudButton = PlayerStepFixture;
using AarisThirdPersonPlayer = PlayerStepFixture;

/* SOUND_QUEUE */

// The runner inserts production collider loop bodies. Record their calls to
// the shared frame gate without pretending to execute Unity/Android native work.
internal static class AarisMobileStreamingFrameGate
{
    internal static int Claimed;
    internal static void ResetClaims() { Claimed = 0; }
    internal static void ReservePhysicsStreamingFrame() { Claimed++; }
}

internal sealed class TerrainLandingFixture
{
    private sealed class TerrainData
    {
        public readonly int holesResolution = 32;
        public bool hole;
        public int holeReads;
        public bool IsHole(int x, int z)
        {
            if (x < 0 || z < 0 || x >= holesResolution || z >= holesResolution)
                throw new InvalidOperationException("Hole cell is outside the height field");
            holeReads++;
            return hole;
        }
        public Vector3 GetInterpolatedNormal(float u, float v) => new Vector3(0f, 1f, 0f);
    }
    private sealed class TerrainCollider { public bool enabled = true; }
    private sealed class GameObject { public bool activeInHierarchy = true; }
    private sealed class Terrain
    {
        public readonly TerrainData terrainData = new TerrainData();
        public readonly GameObject gameObject = new GameObject();
        public TerrainCollider solid = new TerrainCollider();
        public float SampleHeight(Vector3 position) => 0f;
        public bool TryGetComponent(out TerrainCollider result) { result = solid; return result != null; }
    }
    private sealed class Capsule
    {
        public bool enabled = true;
        public readonly float slopeLimit = 45f, skinWidth = .08f;
    }
    private sealed class Transform { public Vector3 position = new Vector3(32f, .10f, 32f); }
    private const float SeaSurfaceHeight = -38.07552f;
    private readonly Capsule capsule = new Capsule();
    private readonly Transform transform = new Transform();
    private FlightTile[] flightTerrains;
    private int landings;
    private void Land() { landings++; }
    /* TERRAIN_TOUCHDOWN */

    private void Reject(Vector3 before, string reason)
    {
        if (TryNativeTerrainTouchdown(before) || landings != 0 ||
            !capsule.enabled || transform.position.y != .10f)
            throw new InvalidOperationException(reason);
    }

    private void CheckSupport(float y, float expectedElevation, float expectedRayLength)
    {
        var position = new Vector3(32f, y, 32f);
        float support = TerrainSupportElevation(position);
        if (support != expectedElevation ||
            Math.Abs(SupportProbeLength(y, support, 5f) - expectedRayLength) > .0001f)
            throw new InvalidOperationException("Terrain incorrectly shortened the native support ray");
    }

    private void CheckCamera(float y, float expectedY)
    {
        Vector3 moved = ClampCameraAboveTerrain(new Vector3(32f, y, 32f));
        if (moved.x != 32f || moved.z != 32f || Math.Abs(moved.y - expectedY) > .0001f)
            throw new InvalidOperationException("Aerial camera used the wrong terrain surface");
    }

    internal static void Verify()
    {
        var fixture = new TerrainLandingFixture();
        var terrain = new Terrain();
        var tile = new FlightTile { terrain = terrain, size = new Vector3(64f, 16f, 64f) };
        fixture.flightTerrains = new[] { tile };
        Vector3 before = new Vector3(32f, .25f, 32f);
        fixture.CheckCamera(-2f, .8f);
        int reads = terrain.terrainData.holeReads;
        fixture.CheckCamera(10f, 10f);
        if (terrain.terrainData.holeReads != reads)
            throw new InvalidOperationException("High camera queried terrain holes unnecessarily");
        fixture.CheckSupport(.10f, 0f, .90f);
        fixture.CheckSupport(-.25f, 0f, 0f);
        terrain.terrainData.hole = true;
        fixture.CheckCamera(-2f, -2f);
        fixture.CheckSupport(-.25f, SeaSurfaceHeight, 5f);
        fixture.Reject(before, "Heightfield hole ended the drop");
        terrain.terrainData.hole = false;
        terrain.solid.enabled = false;
        fixture.CheckSupport(-.25f, SeaSurfaceHeight, 5f);
        fixture.Reject(before, "Disabled collider ended the drop");
        terrain.solid.enabled = true;
        terrain.gameObject.activeInHierarchy = false;
        fixture.CheckSupport(-.25f, SeaSurfaceHeight, 5f);
        fixture.Reject(before, "Inactive tile ended the drop");
        terrain.gameObject.activeInHierarchy = true;
        terrain.solid = null;
        fixture.CheckSupport(-.25f, SeaSurfaceHeight, 5f);
        fixture.Reject(before, "Missing collider ended the drop");

        // Outermost coordinate maps to the last hole cell. An overlapping
        // second tile remains eligible after the first is rejected.
        fixture.transform.position = new Vector3(64f, .10f, 64f);
        terrain.terrainData.hole = true;
        fixture.flightTerrains = new[] { tile, new FlightTile { terrain = new Terrain(), size = tile.size } };
        fixture.CheckCamera(-2f, .8f);
        fixture.CheckSupport(.10f, 0f, .90f);
        if (!fixture.TryNativeTerrainTouchdown(before) || fixture.landings != 1 ||
            !fixture.capsule.enabled || fixture.transform.position.y != .08f)
            throw new InvalidOperationException("Solid overlapping edge failed to land");
        Console.WriteLine("TERRAIN_TOUCHDOWN_POLICY=5");
        Console.WriteLine("TERRAIN_SUPPORT_RAY_POLICY=7");
        Console.WriteLine("AERIAL_CAMERA_TERRAIN_POLICY=4");
    }
}

internal static class AarisMobilePerfOverlay
{
    internal enum Section { Colliders }
    internal static long BeginSection() => 0L;
    internal static void EndSection(long start, Section section) {}
}

namespace UnityEngine
{
    public struct Matrix4x4
    {
        public float m00, m11, m02;
        public static bool operator ==(Matrix4x4 a, Matrix4x4 b) =>
            a.m00 == b.m00 && a.m11 == b.m11 && a.m02 == b.m02;
        public static bool operator !=(Matrix4x4 a, Matrix4x4 b) => !(a == b);
        public override bool Equals(object other) => other is Matrix4x4 && this == (Matrix4x4)other;
        public override int GetHashCode() => m11.GetHashCode();
    }
    public enum TouchPhase { Began, Moved, Stationary, Ended, Canceled }
    public struct Touch { public int fingerId; public TouchPhase phase; public Vector2 position, deltaPosition; }
    public struct Vector2
    {
        public float x,y;
        public Vector2(float x,float y) { this.x=x; this.y=y; }
        public static Vector2 zero => default(Vector2);
        public float sqrMagnitude => x*x + y*y;
        public static float Dot(Vector2 a,Vector2 b) => a.x*b.x + a.y*b.y;
        public static Vector2 ClampMagnitude(Vector2 v,float max) =>
            v.sqrMagnitude <= max*max ? v : v * (max/Mathf.Sqrt(v.sqrMagnitude));
        public static Vector2 operator -(Vector2 a,Vector2 b) => new Vector2(a.x-b.x,a.y-b.y);
        public static Vector2 operator +(Vector2 a,Vector2 b) => new Vector2(a.x+b.x,a.y+b.y);
        public static Vector2 operator *(Vector2 a,float k) => new Vector2(a.x*k,a.y*k);
    }
    public struct Vector3
    {
        public static Vector3 zero => default;
        public float x, y, z;
        public Vector3(float a, float b, float c) { x=a; y=b; z=c; }
        public static Vector3 operator -(Vector3 a, Vector3 b) =>
            new Vector3(a.x-b.x, a.y-b.y, a.z-b.z);
        public static Vector3 operator +(Vector3 a, Vector3 b) =>
            new Vector3(a.x+b.x, a.y+b.y, a.z+b.z);
        public static Vector3 Lerp(Vector3 a, Vector3 b, float t) => a + (b-a)*Mathf.Clamp01(t);
        public static Vector3 MoveTowards(Vector3 a, Vector3 b, float step)
        {
            float distance = (b-a).magnitude;
            return distance <= step ? b : a + (b-a)*(step/distance);
        }
        public static int SquaredLengthReads;
        public float sqrMagnitude { get { SquaredLengthReads++; return x*x + y*y + z*z; } }
        public float magnitude => (float)Math.Sqrt(sqrMagnitude);
        public static float Dot(Vector3 a, Vector3 b) => a.x*b.x + a.y*b.y + a.z*b.z;
        public static Vector3 operator *(Vector3 a, float s) => new Vector3(a.x*s,a.y*s,a.z*s);
    }
    public struct Ray { public Vector3 origin, direction; }
    public static class Mathf
    {
        public const float Deg2Rad=(float)(Math.PI/180);
        public static float Cos(float radians) => (float)Math.Cos(radians);
        public static float Sqrt(float value) => (float)Math.Sqrt(value);
        public static float Exp(float value) => (float)Math.Exp(value);
        public static float Abs(float a) => Math.Abs(a);
        public static int Min(int a,int b) => Math.Min(a,b);
        public static float Min(float a,float b) => Math.Min(a,b);
        public static float Max(float a,float b) => Math.Max(a,b);
        public static float Clamp(float v,float a,float b) => Math.Min(b,Math.Max(a,v));
        public static float Clamp01(float v) => Math.Max(0f, Math.Min(1f,v));
        public static float Lerp(float a, float b, float t) => a + (b-a)*Clamp01(t);
        public static float InverseLerp(float a, float b, float v) => Clamp01((v-a)/(b-a));
        public static float Repeat(float v, float length) => v - (float)Math.Floor(v/length)*length;
        public static float MoveTowards(float v, float target, float amount) =>
            Math.Abs(target-v)<=amount ? target : v + Math.Sign(target-v)*amount;
    }
    public struct Bounds
    {
        public Vector3 center, extents;
        public Bounds(Vector3 c, Vector3 e) { center=c; extents=e; }
        // Oracle only. A production call back into Bounds.ClosestPoint must
        // fail compilation here instead of silently using the managed stub.
        public Vector3 ReferenceClosestPoint(Vector3 p) => new Vector3(
            Math.Max(center.x-extents.x, Math.Min(center.x+extents.x,p.x)),
            Math.Max(center.y-extents.y, Math.Min(center.y+extents.y,p.y)),
            Math.Max(center.z-extents.z, Math.Min(center.z+extents.z,p.z)));
        public bool Intersects(Bounds b) =>
            Math.Abs(center.x-b.center.x) <= extents.x+b.extents.x &&
            Math.Abs(center.y-b.center.y) <= extents.y+b.extents.y &&
            Math.Abs(center.z-b.center.z) <= extents.z+b.extents.z;
    }
    public sealed class GameObject
    {
        public bool activeInHierarchy = true;
        internal AarisOfflineRival transform;
    }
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
    /* HORIZONTAL_OFFSET */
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
    internal const float PlayerThreatBroadphaseRange = 92f;
    internal int SpatialSlot, reads, probes, wakes;
    internal bool HasPlayerSightForSelection() { probes++; return canSee && HasVisibleBody; }
    internal void RecheckPlayerSoon(float now) { wakes++; }
    internal bool virtualBody, canSee, HasVisibleBody;
    internal AarisOfflineRival target, playerTarget;
    /* LIVE_ENCOUNTER */
    internal bool alive = true;
    internal bool IsAlive { get { reads++; return alive; } }
    internal AarisOfflineRival transform => this;
    internal AarisOfflineRival parent;
    internal GameObject KillingAttacker;
    internal bool IsChildOf(AarisOfflineRival actor)
    {
        for (var node = this; node != null; node = node.parent)
            if (node == actor) return true;
        return false;
    }
    internal Vector3 position;
}

internal sealed class HuntFixture
{
    private const int RivalCount = 100;
    private const int OpeningEncounterRivals = 3;
    internal bool spawnComplete = true;
    internal int spawnedRivals;
    internal static HuntFixture activeDirector;
    internal int indexedRivals;
    internal readonly bool[] rivalSpatialRegistered = new bool[RivalCount];
    internal readonly Vector3[] rivalSpatialPositions = new Vector3[RivalCount];
    internal readonly AarisOfflineRival[] rivals = new AarisOfflineRival[RivalCount];
    internal readonly AarisOfflineRival player = new AarisOfflineRival();
    internal AarisOfflineRival bounty;
    internal AarisOfflineRival attackerOne, attackerTwo, preferredRival;
    internal float nextAttackerSelection, preferUntil, confirmedUntil, nextPriorityProbe;
    internal static class Time { internal static float time; }
    internal void Select(float now) { Time.time = now; RefreshPriority(now); }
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

// Record mixer writes and clip times while executing the production gait code.
internal sealed class GaitFixture
{
    internal sealed class Clip
    {
        internal float time;
        internal bool IsValid() => true;
        internal void SetTime(float value) { time=value; }
    }
    private GaitFixture animations => this;
    private GaitFixture owner => this;
    private GaitFixture transform => this;
    private Vector3 forward => new Vector3(0,0,1);
    private float RivalJogSpeed => 4.2f;
    private float RivalArmedSprintSpeed => 5.7f;
    private float RivalSprintPhaseOffset => -.125f;
    private float RivalWalkPhaseOffset => .25f;
    private bool hasAnimations=true, canSee=true, rivalBackpedalling, rivalMotionSampled;
    private float rivalJogStrideMetres=2.55f, rivalRunSeconds=.8f, rivalWalkSeconds;
    private float rivalActualSpeed, visualBlend, rivalWalkShare, appliedMoveBlend;
    private float rivalSprintSeconds, rivalSprintShare;
    private Vector3 rivalActualVelocity;
    internal float rivalStrideMetres, rivalTravelPhase;
    internal readonly float[] weights;
    internal readonly Clip walkPlayable=new Clip(), runPlayable=new Clip(), sprintPlayable=new Clip();
    internal GaitFixture(bool walk,bool sprint=false)
    {
        weights=new float[sprint ? 4 : walk ? 3 : 2];
        rivalWalkSeconds=walk ? 1f : 0f;
        rivalSprintSeconds=sprint ? .65f : 0f;
        ApplyRivalGait(0f,0f,true);
    }
    private void SetInputWeight(int i, float weight) { weights[i]=weight; }
    internal void Step(float speed,float dt)
    {
        UpdateAnimationBlend(Mathf.Clamp01(Math.Abs(speed)/1.4f),dt);
        TickRivalLocomotion(new Vector3(0,.03f,speed*dt),dt);
    }
    /* GAIT_METHODS */
}

internal sealed class PlayerStepFixture
{
    internal static class Time { internal static int frameCount; }
    internal static class Input
    {
        internal static int reads;
        internal static Touch[] contacts;
        internal static int touchCount => contacts.Length;
        internal static bool GetMouseButton(int button) => false;
        internal static Vector3 mousePosition => default;
        internal static Touch GetTouch(int i) { reads++; return contacts[i]; }
    }
    internal Vector3 horizontalVelocity;
    private const float horizontalBraking = 19f, horizontalAcceleration = 13f, airborneSteering = .78f;
    private static class Screen { public const int width = 1280, height = 720; }
    private sealed class EventSystem
    {
        internal static readonly EventSystem current = new EventSystem();
        internal bool IsPointerOverGameObject(int id) => id == 99;
    }
    private sealed class FlightHud
    {
        internal bool CapturesScreenPosition(Vector2 position) => position.x > 1200;
    }
    private readonly FlightHud hud = new FlightHud();
    private Vector3 previousMouse;
    private Vector2 lastLookPosition;
    internal int lookFinger = -1;
    internal Vector2 travel;
    private enum DropPhase { InPlane, Gliding, Landing, Landed }
    private DropPhase phase = DropPhase.Gliding;
    private Vector3 cameraTravel;
    internal int extraSweeps, terrainChecks;
    internal bool blockStep;
    private Vector3 CameraSafePosition(Vector3 focus, Vector3 goal)
    {
        extraSweeps++;
        return blockStep ? focus : goal;
    }
    private Vector3 ClampCameraAboveTerrain(Vector3 point)
    {
        terrainChecks++;
        return point;
    }
    // pos already passed the primary sweep. Count the interpolated sweep only.
    internal Vector3 CameraStep(Vector3 carried, Vector3 pos, float orbitSeconds, bool plane=false)
    {
        phase = plane ? DropPhase.InPlane : DropPhase.Gliding;
        Vector3 focus = new Vector3(0,0,0);
        /* FLIGHT_CAMERA_STEP */
        return next;
    }
    private float yaw, pitch, dragYaw, dragPitch;
    private float pendingAerialYaw, pendingAerialPitch, pendingOrbitYaw, pendingOrbitPitch;
    private bool hasPendingAerialLook;
    private const float minLookPitch = -70f, maxLookPitch = 70f;
    private void ApplyLookDrag(Vector2 pixels)
    {
        travel += pixels;
        /* APPLY_FLIGHT_DRAG */
    }
    private void ResumeFromAerialDrop(float impactSpeed)
    {
        if (!hasPendingAerialLook) throw new Exception("Missing landing pose");
        yaw = pendingAerialYaw;
        pitch = Mathf.Clamp(pendingAerialPitch, minLookPitch, maxLookPitch);
        hasPendingAerialLook = false;
    }
    internal PlayerStepFixture Touchdown(float downwardSpeed, bool abort)
    {
        phase = abort ? DropPhase.Landed : DropPhase.Landing;
        var footMotor = new PlayerStepFixture();
        /* LANDING_TRANSFER */
        return footMotor;
    }
    internal Vector2 TakeSwipe()
    {
        /* TAKE_SWIPE */
        return new Vector2(swipe, verticalSwipe);
    }
    internal void FlightFrame(bool earlyScan, params Touch[] touches)
    {
        // The preceding frame's LateUpdate already presented its turn.
        dragYaw = dragPitch = 0f;
        Time.frameCount++;
        Input.contacts = touches;
        Input.reads = 0;
        travel = default;
        if (earlyScan)
            for (int i = 0; i < touches.Length; ++i) FrameTouch(i);
        ReadLookInput();
    }
    /* PLAYER_STEP_METHODS */
    internal Vector3 Travel(Vector3 target, bool air, float dt) =>
        IntegratePlanarStep(target, air, dt) * dt;
}

internal static class RuntimeNativeWorkTests
{
    private static int checks, skippedStateReads;
    private static void Check(bool ok,string message)
    { checks++; if(!ok) throw new Exception(message); }
    /* COVER_RAY_FILTER */
    private static void ParallelCoverRays()
    {
        // A ceiling probe stays in its XZ column. A patrol ray stays on its floor.
        foreach(float direction in new[]{0f, -0f, 9.99e-8f, -9.99e-8f})
        {
            float inverse = Reciprocal(direction);
            foreach(float start in new[]{-1000f, 0f, 1000f})
            {
                float first = 0f, last = 4096f;
                Check(!MayCross(start, inverse, start+1f, start+2f, ref first, ref last),
                    "Unreachable upper slab survived");
                Check(!MayCross(start, inverse, start-2f, start-1f, ref first, ref last),
                    "Unreachable lower slab survived");
                float end = start + direction * last;
                Check(MayCross(start, inverse, end, end, ref first, ref last),
                    "Near-parallel endpoint culled");
                Check(MayCross(start, inverse, start+.02f, start+1f, ref first, ref last),
                    "Lost conservative padding");
                Check(first == 0f && last == 4096f, "Parallel axis clipped other axes");
            }
        }
        float enter = 0f, exit = 4096f;
        Check(MayCross(0f, Reciprocal(1e-5f), .035f, .04f, ref enter, ref exit) &&
            enter > 0f && enter < exit, "Travel into a shallow slab was lost");
    }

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
                    Vector3 q=bounds.ReferenceClosestPoint(player);
                    float dx=q.x-player.x, dz=q.z-player.z;
                    ColliderFixture.HorizontalOffset(bounds,player,out float actualX,out float actualZ);
                    Check(actualX==dx && actualZ==dz,"XZ offset differs from clamped bounds");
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
        // Corners at 33/44 and 11/60 are exactly 55 and 61 metres away.
        foreach(int sign in new[]{-1,1})
            foreach(bool active in new[]{false,true})
                foreach(float extra in new[]{-.001f,0f,.001f})
                {
                    var f=new ColliderFixture { lastPosition=new Vector3(-480,-500,720) };
                    f.obstacles[0]=new Collider { state=active };
                    f.disabledByStreaming[0]=!active;
                    float x=-480+sign*((active ? 11f : 33f)+4f);
                    float z=720-sign*((active ? 60f : 44f)+7f+extra);
                    f.worldBounds[0]=new Bounds(new Vector3(x,300,z),new Vector3(4,2,7));
                    Check(f.Oversized(55f*55f,61f*61f)==(extra<=0f),"Corner boundary changed");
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
    private static void HuntRedirects()
    {
        var f = new HuntFixture { spawnComplete=false, spawnedRivals=1, activeRivals=6 };
        for (int i=0; i<6; i++)
            f.rivals[i] = new AarisOfflineRival { SpatialSlot=i, position=new Vector3(6-i,0,0) };
        f.Tick();
        Check(f.bounty==null && f.sounds==0, "Opening pick happened before the three landings");
        f.spawnedRivals=3;
        f.Tick();
        var first=f.bounty;
        Check(first==f.rivals[5] && f.bountyNumber==1, "Missing nearest opening pick");
        var local = new GameObject { transform=f.player };
        f.rivals[0].KillingAttacker=local;
        f.RemoveRival(f.rivals[0]);
        Check(f.bounty==first && f.sounds==1 && f.wakes==1, "Announced the same nearest actor twice");
        f.player.position=new Vector3(4,0,0);
        f.rivals[1].KillingAttacker=new GameObject { transform=f.rivals[2] };
        f.RemoveRival(f.rivals[1]);
        Check(f.bounty==first, "Unrelated remote kill redirected a live target");
        var other=f.rivals[4];
        other.KillingAttacker=local;
        f.RemoveRival(other);
        f.RemoveRival(other);
        Check(f.bounty==f.rivals[2] && f.bountyNumber==2 && f.sounds==2 && f.activeRivals==3,
            "Player kill must select the nearest survivor exactly once from the current position");
        f.player.position=new Vector3(1,0,0);
        f.rivals[3].KillingAttacker=new GameObject { transform=new AarisOfflineRival { parent=f.player } };
        f.RemoveRival(f.rivals[3]);
        Check(f.bounty==first && f.bountyNumber==3 && f.sounds==3, "Child attacker lost player credit");
    }
    private static void Reticle()
    {
        var f = new HuntFixture { indexedRivals=1, activeRivals=1 };
        HuntFixture.activeDirector=f;
        var ray = new Ray { origin=new Vector3(0,1.85f,0), direction=new Vector3(0,0,1) };
        f.rivalSpatialRegistered[99]=true;
        f.rivalSpatialPositions[99]=new Vector3(.31f,0,45);
        Check(HuntFixture.MayCrossReticle(ray,45), "Head crossing at range was skipped");
        Check(!HuntFixture.MayCrossReticle(ray,20), "Out-of-range body spent a fast probe");
        f.rivalSpatialPositions[99]=new Vector3(4,0,20);
        Check(!HuntFixture.MayCrossReticle(ray,45), "Empty centre spent a fast probe");
        f.rivalSpatialPositions[99]=new Vector3(0,0,-5);
        Check(!HuntFixture.MayCrossReticle(ray,45), "Rear body spent a fast probe");
        HuntFixture.activeDirector=null;
        // Geometry only invalidates a stale lock. It cannot authorize one.
        ray.origin=new Vector3(0,1.12f,0);
        foreach(float distance in new[]{8f,24f,70f})
        {
            var inside=new Vector3(distance*.078f,0,distance);
            var outside=new Vector3(distance*.115f,0,distance);
            Check(HuntFixture.MayRetainAim(ray,inside,90,5),"Hip cone lost a valid target");
            Check(!HuntFixture.MayRetainAim(ray,inside,90,1.5f),"Scope retained old hip cone");
            Check(!HuntFixture.MayRetainAim(ray,outside,90,5),"Swipe left a stale target");
        }
        Check(!HuntFixture.MayRetainAim(ray,new Vector3(0,0,-8),80,5),"Turn retained rear target");
        Check(!HuntFixture.MayRetainAim(ray,new Vector3(0,0,60),40,5),"Lock beyond range");
        foreach(float height in new[]{0f,.9f,1.75f})
        {
            ray.origin=new Vector3(0,height,0);
            Check(HuntFixture.MayRetainAim(ray,new Vector3(.3f,0,2),20,1.5f),"Close body contact was lost");
        }
    }
    private static void Guide()
    {
        foreach(var limit in new[]{new Vector2(418,156),new Vector2(524,111),new Vector2(250,192)})
        foreach(var centre in new[]{new Vector2(0,0),new Vector2(-34,8),new Vector2(43,-10)})
        {
            bool below=false;
            for(int x=-2400;x<=2400;x+=60)
            for(int y=-1200;y<=1200;y+=30)
            {
                var head=new Vector2(x,y);
                var pin=HuntFixture.PlaceHuntGuide(head,centre,limit,ref below);
                Check(Math.Abs(pin.x)<=limit.x+.001f && Math.Abs(pin.y)<=limit.y+.001f,"Marker left safe bounds");
                if(Math.Abs(x)>limit.x || Math.Abs(y)>limit.y)
                {
                    var a=head-centre;
                    var b=pin-centre;
                    Check(Math.Abs(a.x*b.y-a.y*b.x)<.25f && a.x*b.x+a.y*b.y>0,"Off-screen arrow drift");
                    Check(Math.Abs(Math.Abs(pin.x)-limit.x)<.001f ||
                          Math.Abs(Math.Abs(pin.y)-limit.y)<.001f,"Arrow missed first safe edge");
                }
                else Check(Math.Abs(pin.x-centre.x)>=62 || Math.Abs(pin.y-centre.y)>=67.99f,
                    "Marker covered central aim");
            }
            foreach(bool down in new[]{false,true})
            {
                var start=centre+new Vector2(0,down ? -58f : -24f);
                HuntFixture.PlaceHuntGuide(start,centre,limit,ref below);
                bool label=HuntFixture.PlaceDistanceBelow(new Vector2(1,down ? .5f : -.5f),!down);
                for(int i=0;i<120;i++)
                {
                    float bob=(i%2==0 ? 1 : -1)*6f;
                    Vector2 head=centre+new Vector2(0,-42f+bob);
                    var pin=HuntFixture.PlaceHuntGuide(head,centre,limit,ref below);
                    label=HuntFixture.PlaceDistanceBelow(new Vector2(100,bob),label);
                    Check(below==down && (pin.y<centre.y)==down,"Walking bob reversed the guide");
                    Check(label==down,"Horizontal marker flipped its distance");
                }
            }
        }
    }
    private static void Gait()
    {
        foreach(int hz in new[]{15,30,60,120})
        {
            float dt=1f/hz;
            var f=new GaitFixture(true);
            foreach(float speed in new[]{2f,4.2f,1.1f,-1.1f,0f})
            {
                for(int i=0;i<hz;i++)
                {
                    float before=f.rivalTravelPhase;
                    f.Step(speed,dt);
                    float delta=Mathf.Repeat(f.rivalTravelPhase-before+.5f,1f)-.5f;
                    Check(Math.Abs(delta*f.rivalStrideMetres-speed*dt)<.00001f,"Incorrect planar stride or sign");
                    Check(Math.Abs(f.weights[0]+f.weights[1]+f.weights[2]-1f)<.0001f,"Gait weights lost normalization");
                }
                if (speed==0) Check(f.weights[0]==1,"Blocked bot did not settle");
                else if (speed>3) Check(f.weights[1]==1,"Jog did not reach full weight");
                else Check(f.weights[2]>.7f && Math.Abs(f.walkPlayable.time-
                    Mathf.Repeat(f.rivalTravelPhase+.25f,1f))<.0001f,"Walk lost its measured foot phase");
            }
            var fallback=new GaitFixture(false);
            for(int i=0;i<hz;i++) fallback.Step(2f,dt);
            Check(fallback.weights[1]==1 && fallback.walkPlayable.time==0,"Missing walk must preserve two clips");
            for(int i=0;i<hz;i++) f.Step(5.8f,dt);
            Check(f.weights[1]==1 && f.sprintPlayable.time==0,"Missing sprint must preserve the jog");
            var runner=new GaitFixture(true,true);
            foreach(float speed in new[]{1.2f,4.2f,5.8f,0f,5.8f,1.2f,4.95f,0f})
            {
                for(int i=0;i<hz;i++)
                {
                    float phase=runner.rivalTravelPhase;
                    runner.Step(speed,dt);
                    float sum=0f;
                    foreach(float w in runner.weights) { Check(w>=0f && w<=1f,"Gait weight out of bounds"); sum+=w; }
                    Check(Math.Abs(sum-1f)<.00001f,"Four-way mixer lost normalization");
                    float delta=Mathf.Repeat(runner.rivalTravelPhase-phase,1f);
                    Check(Math.Abs(delta*runner.rivalStrideMetres-speed*dt)<.00001f,"Sprint drift or phase reset");
                    if(runner.weights[3]>0f)
                        Check(Math.Abs(runner.sprintPlayable.time-
                            Mathf.Repeat(runner.rivalTravelPhase-.125f,1f)*.65f)<.00001f,"Sprint foot phase mismatch");
                }
                if(speed==0f) Check(runner.weights[0]==1f,"Stopped sprint failed to settle");
                if(speed==5.8f) Check(runner.weights[3]==1f && runner.rivalStrideMetres==3.65f,"Fast jog instead of sprint");
                if(speed==4.95f) Check(Math.Abs(runner.weights[3]-.5f)<.00001f,"Sprint crossfade snapped");
            }
        }
    }
    private static void UpwardCamera()
    {
        foreach (float arm in new[] { 4.2f, 3.2f, 2.2f })
        {
            float previous = arm;
            for (int step = -700; step <= 700; step++)
            {
                float rise = (float)Math.Sin(step * Math.PI / 1800);
                float d = PlayerStepFixture.UpwardOrbitDistance(arm, rise);
                Check(d > 0f && d <= previous + .00001f, "Orbit extended on upward pan");
                Check(arm * rise > .4f || d == arm, "Level or downward view changed");
                Check(rise * d <= .55f && previous - d < .08f, "Orbit dipped or jumped");
                previous = d;
            }
        }
        float up = (float)Math.Sin(14 * Math.PI / 180);
        float height = 1.45f - up * PlayerStepFixture.UpwardOrbitDistance(4.2f, up);
        Check(height >= .9f && height < 1.1f, "Forest view lost standing eye clearance");
    }

    private static void GlideCamera()
    {
        foreach(int hz in new[]{30,60})
            foreach(float x in new[]{0f,-800f,800f})
            {
                var f = new PlayerStepFixture();
                Vector3 position = new Vector3(x+.3f,60,0);
                Vector3 travel = new Vector3(0,-9.5f/hz,15.555f/hz);
                Vector3 target = new Vector3(x,60,0);
                for(int frame=0;frame<4*hz;frame++)
                {
                    target += travel;
                    position = f.CameraStep(position+travel,target,1f/hz);
                    if(frame==0) Check(f.extraSweeps==1 && position.x>x,"Lost glide smoothing");
                    if(frame==2*hz-1) f.extraSweeps=0;
                }
                Check(f.extraSweeps==0 && position.x==x,"Settled glide kept sweeping at "+x);
                Check(f.terrainChecks==4*hz,"Missed terrain floor");
            }
        var blocked = new PlayerStepFixture { blockStep=true };
        var end = new Vector3(800,10,12);
        var close = new Vector3(800.0003f,10,12);
        Check(blocked.CameraStep(close,end,1f/60f).x==end.x && blocked.extraSweeps==0,
              "Reuse the actual swept endpoint");
        Check(blocked.CameraStep(close,end,0f).x==0f && blocked.extraSweeps==1,
              "Do not settle through an obstruction on pause");
        var corner = new Vector3(800.00045f,10.00045f,12);
        Check(blocked.CameraStep(corner,end,1f/60f).x==0f && blocked.extraSweeps==2,
              "A distinct diagonal step must still respect the second sweep");
        Check(blocked.CameraStep(corner,end,1f/60f,true).x==end.x &&
              blocked.extraSweeps==2 && blocked.terrainChecks==3,"Aircraft performed ground work");
    }

    private static void FlightLook()
    {
        foreach (bool early in new[] { false, true })
        foreach (bool reversed in new[] { false, true })
        {
            var f = new PlayerStepFixture();
            var stick = new Touch { fingerId = 5, position = new Vector2(120, 260), phase = TouchPhase.Began };
            var aim = new Touch { fingerId = 7, position = new Vector2(980, 360), phase = TouchPhase.Began };
            f.FlightFrame(early, stick, aim);
            Check(f.lookFinger == 7 && f.travel.sqrMagnitude == 0, "Aerial press jumped");
            stick.phase = aim.phase = TouchPhase.Moved;
            stick.position.x = 900;
            aim.position = new Vector2(610, 395);
            f.FlightFrame(early, reversed ? aim : stick, reversed ? stick : aim);
            Check(f.travel.x == -370 && f.travel.y == 35, "Crossed aerial swipe changed");
            Check(PlayerStepFixture.Input.reads == (early || !reversed ? 2 : 1), "Duplicate flight reads");

            aim.phase = TouchPhase.Stationary;
            f.FlightFrame(early, aim, stick);
            Check(f.lookFinger == 7 && f.travel.sqrMagnitude == 0, "Resting thumb lost ownership");
            aim.phase = TouchPhase.Ended;
            aim.position.x += 11;
            var next = new Touch { fingerId = 8, phase = TouchPhase.Began, position = new Vector2(820, 310) };
            f.FlightFrame(early, reversed ? next : aim, reversed ? aim : next);
            Check(f.lookFinger == 8 && f.travel.x == 11, "Flight handoff dropped final motion");
            Check(PlayerStepFixture.Input.reads == 2, "Handoff reread native contacts");

            var blocked = next;
            blocked.position.x = 1250;
            next.fingerId = 99;
            f.FlightFrame(early, blocked, next);
            Check(f.lookFinger == -1 && f.travel.sqrMagnitude == 0, "Reused ID bypassed flight HUD");
            next.fingerId = 9;
            f.FlightFrame(early, next);
            next.phase = TouchPhase.Canceled;
            next.position.x += 20;
            f.FlightFrame(early, next);
            Check(f.lookFinger == -1 && f.travel.sqrMagnitude == 0, "Canceled flight drag moved view");
        }
    }

    private static void LandingSwipe()
    {
        foreach (TouchPhase phase in new[] { TouchPhase.Moved, TouchPhase.Ended, TouchPhase.Canceled, TouchPhase.Stationary })
        foreach (float speed in new[] { -9.5f, 0f })
        foreach (bool abort in new[] { false, true })
        {
            var f = new PlayerStepFixture();
            var t = new Touch { fingerId = 1, phase = TouchPhase.Began, position = new Vector2(800, 100) };
            f.FlightFrame(true, t);
            t.phase = TouchPhase.Moved;
            t.position = new Vector2(820, 130);
            f.FlightFrame(true, t);
            t.phase = phase;
            if (phase != TouchPhase.Stationary) t.position = new Vector2(870, 155);
            f.FlightFrame(true, t);
            var motor = f.Touchdown(speed, abort);
            Vector2 delta = motor.TakeSwipe();
            bool carry = !abort && speed < 0 && (phase == TouchPhase.Moved || phase == TouchPhase.Ended);
            Check(Math.Abs(delta.x - (carry ? 6f : 0f)) < .0001f &&
                  Math.Abs(delta.y - (carry ? -2.5f : 0f)) < .0001f, "Wrong first grounded swipe");
            Check(motor.TakeSwipe().sqrMagnitude == 0f, "Landing replayed the swipe");
        }
    }

    private static void TouchControls()
    {
        // The HUD may stop at its own finger, the motor reads the full
        // snapshot twice and a tactical release can arrive in between.
        foreach (int count in new[] { 4, 1, 0, 3, 10, 12, 2 })
        {
            int frame = ++PlayerStepFixture.Time.frameCount;
            var contacts = new Touch[count];
            for (int i = 0; i < count; i++)
                contacts[i] = new Touch { fingerId = (frame + i) % count,
                    phase = (TouchPhase)((frame + i) % 5), position = new Vector2(i, frame) };
            PlayerStepFixture.Input.contacts = contacts;
            PlayerStepFixture.Input.reads = 0;
            for (int pass = 0; pass < 4; pass++)
                for (int index = 0; index < count; index++)
                {
                    int i = pass % 2 == 0 ? count - 1 - index : index;
                    Touch sampled = PlayerStepFixture.FrameTouch(i);
                    Check(sampled.fingerId == contacts[i].fingerId && sampled.phase == contacts[i].phase &&
                        sampled.position.y == frame, "Stale or reordered native touch");
                }
            if (count <= 10) Check(PlayerStepFixture.Input.reads == count, "Repeated native touch read");
        }
        foreach (float sign in new[] { 1f, -1f })
        {
            var axis = new Vector2(.6f * sign, -.8f);
            foreach (int steps in new[] {1, 3, 9, 30, 60, 120})
            {
                Vector2 down = new Vector2(147f, 92f), origin = down;
                Check(PlayerStepFixture.FloatingStick(down, ref origin).sqrMagnitude == 0f,
                    "Touch down outside the old centre must be neutral");
                Vector2 intent = Vector2.zero;
                for (int n = 1; n <= steps; n++)
                    intent = PlayerStepFixture.FloatingStick(down + axis * (240f*n/steps), ref origin);
                Check((intent-axis).sqrMagnitude < 1e-8f, "Lost full travel");
                intent = PlayerStepFixture.FloatingStick(down + axis * 210f, ref origin);
                Check((intent-axis*.5f).sqrMagnitude < 1e-8f, "Reverse must slow immediately");
                Check(PlayerStepFixture.FloatingStick(down + axis * 180f, ref origin).sqrMagnitude == 0,
                    "Excess travel trapped a held thumb");
                intent = PlayerStepFixture.FloatingStick(down + axis * 120f, ref origin);
                Check((intent+axis).sqrMagnitude < 1e-8f, "Lost opposite direction");
            }
            float last = 0f;
            for (int i = 0; i <= 150; i++)
            {
                float r = i / 100f;
                Vector2 v = PlayerStepFixture.StickIntent(axis * r);
                float along = Vector2.Dot(v, axis);
                Check(along >= last - 1e-6f && along <= 1.00001f, "Stick response reversed or exceeded full travel");
                Check(Math.Abs(v.x*axis.y - v.y*axis.x) < 1e-6f, "Stick direction changed");
                if (r <= .06f) Check(v.sqrMagnitude < 1e-12f, "Resting thumb drifted");
                if (r >= .25f) Check(Math.Abs(along - Math.Min(r, 1f)) < 1e-6f, "Outer range changed");
                last = along;
            }
        }
        var start = new Vector2(950, 480);
        var full = new Vector2(-120, 42);
        foreach (int count in new[] { 1, 2, 3, 6, 12 })
        {
            Vector2 step = full * (1f/count);
            Vector2 moved = step * (count - 1);
            Vector2 previous = start, consumed = Vector2.zero;
            for (int i = 1; i <= count; i++)
            {
                var move = new Touch { position = start + step * i, deltaPosition = Vector2.zero, phase = TouchPhase.Moved };
                consumed += PlayerStepFixture.MoveLook(move, ref previous);
                move.deltaPosition = step;
                Check(PlayerStepFixture.MoveLook(move, ref previous).sqrMagnitude == 0f, "Duplicate moved packet doubled aim");
            }
            Check((consumed - full).sqrMagnitude < .00001f, "Coalesced move lost absolute travel");
            var sample = new Touch { position = start + full, deltaPosition = step, phase = TouchPhase.Ended };
            Check(PlayerStepFixture.TryFinishLook(sample, start + moved, out Vector2 tail) &&
                (moved + tail - full).sqrMagnitude < .00001f, "Release dropped the final camera step");
            Check(!PlayerStepFixture.TryFinishLook(sample, sample.position, out _), "Repeated lift delta doubled the turn");
            sample.deltaPosition = Vector2.zero;
            Check(PlayerStepFixture.TryFinishLook(sample, start + moved, out tail) &&
                (moved + tail - full).sqrMagnitude < .00001f, "Coalesced lift lost travel");
            Check(!PlayerStepFixture.TryFinishLook(sample, sample.position, out _), "Tap rotated the camera");
            sample.deltaPosition = step * -1f;
            Check(!PlayerStepFixture.TryFinishLook(sample, start + moved, out _), "Contradictory lift turned the camera");
            sample.deltaPosition = step;
            foreach (var phase in new[] { TouchPhase.Canceled, TouchPhase.Began, TouchPhase.Stationary, TouchPhase.Moved })
            {
                sample.phase = phase;
                Check(!PlayerStepFixture.TryFinishLook(sample, start, out _), "Non-release moved camera on lift");
            }
        }
    }

    private static void PlayerSteps()
    {
        // Each leg lasts exactly one second, including the irregular case.
        var direction = new Vector3(.6f, 0f, .8f);
        foreach (int hz in new[] { 10, 15, 30, 60, 120, 0 })
        foreach (float speed in new[] { 1.1f, 2.4f, 4.2f, 5.7f, 6.5f })
        {
            var player = new PlayerStepFixture();
            float ramp = speed / 13f, brake = speed / 19f;
            float[] expected = { speed*(1f-.5f*ramp), speed*(1.5f*brake+.5f*ramp-1f), -.5f*speed*brake };
            for (int leg = 0; leg < 3; leg++)
            {
                Vector3 target = direction * (leg == 0 ? speed : leg == 1 ? -speed : 0f);
                Vector3 distance = default(Vector3);
                for (int i = 0; i < (hz == 0 ? 24 : hz); i++)
                {
                    float dt = hz == 0 ? (i%2 == 0 ? 1f/15f : 1f/60f) : 1f/hz;
                    distance += player.Travel(target, false, dt);
                }
                Check((distance-direction*expected[leg]).magnitude < .002f,
                    "Player travel drift at Hz=" + hz + " speed=" + speed + " leg=" + leg);
                Check((player.horizontalVelocity-target).magnitude < .0001f, "End velocity lost");
            }
        }
        var jump = new PlayerStepFixture { horizontalVelocity = direction * 6.5f };
        float travel = jump.Travel(default(Vector3), true, .1f).magnitude;
        Check(Math.Abs(travel - (.65f - .005f*19f*.18f)) < .0001f, "Airborne braking changed");
    }

    private static void DropSteps()
    {
        // The altimeter requests a long ray. A raised floor just above the
        // sampled terrain must remain reachable from the lifted origin.
        float length = PlayerStepFixture.SupportProbeLength(85f, -15f, 1600f);
        Check(length >= 100.75f && length < 101f, "Drop ray missed a low roof or crossed the ground");
        Check(PlayerStepFixture.SupportProbeLength(85f, -15f, 2.5f) == 2.5f,
            "Terrain bound lengthened the short contact probe");
        Check(PlayerStepFixture.SupportProbeLength(5f, 5f, 1600f) == 0f &&
            PlayerStepFixture.SupportProbeLength(-40f, -38f, 1600f) == 0f,
            "Zero altitude still requested a support ray");
        foreach (float hz in new[] { 20f, 30f, 45f, 60f, 90f, 120f })
        {
            float sink = -54f, dy = 0f, dt = 1f/hz;
            Vector3 horizontal = new Vector3(34f,0f,0f);
            float dx = 0f;
            for(int i=0;i<(int)hz;i++)
            {
                dy += PlayerStepFixture.IntegrateSink(ref sink, -9.5f, 65f, dt) * dt;
                dx += PlayerStepFixture.IntegrateVelocity(ref horizontal, new Vector3(17f,0f,0f), 28f, dt).x * dt;
            }
            Check(Math.Abs(dy + 9.5f + 44.5f*44.5f/130f)<.0001f && sink == -9.5f,
                "Canopy lost braking distance at "+hz);
            Check(Math.Abs(dx - 17f - 17f*17f/56f)<.0001f && horizontal.x == 17f,
                "Canopy lost forward distance at "+hz);
        }
    }

    private static void SoundRankingWork()
    {
        var queue = new AarisTacticalSoundQueue();
        var listener = new Vector3();
        var output = new AarisTacticalSoundEvent[6];
        const int capacity = AarisTacticalSoundQueue.Capacity;
        Vector3.SquaredLengthReads = 0;
        for (int i = 1; i <= capacity; i++)
            queue.TryPush(AarisTacticalSoundKind.Footstep, new Vector3(i,0,0), listener, i, false, 0f);
        Check(queue.Count == capacity && Vector3.SquaredLengthReads == capacity,
            "An available slot should only need the incoming range check");

        // Reverse the entire ranking and force insertions into a full output.
        Vector3.SquaredLengthReads = 0;
        int used = queue.CopyVisible(new Vector3(capacity,0,0), .1f, output);
        Check(used == output.Length && Vector3.SquaredLengthReads == capacity,
            "Each live radar candidate should be measured once per sample");
        for (int i = 0; i < used; i++)
            Check(output[i].SourceId == capacity - i, "Wrong reverse sound ranking");
        queue.CopyVisible(new Vector3(3.5f,0,0), .2f, output);
        Check(output[0].SourceId == 3 && output[1].SourceId == 4 &&
            output[4].SourceId == 1 && output[5].SourceId == 6, "Moved listener lost stable ties");
    }

    private static void GunfireUnderLoad()
    {
        var q = new AarisTacticalSoundQueue();
        var zero = new Vector3();
        var far = new Vector3(179,0,0);
        var fire = AarisTacticalSoundKind.Gunfire;
        for (int i = 1; i <= AarisTacticalSoundQueue.Capacity; i++)
            q.TryPush(AarisTacticalSoundKind.Footstep, zero, zero, i, false, 0f);
        Check(!q.TryPush(fire, far, zero, 99, false, .1f), "Distant shot evicted close steps");
        Check(q.ShotAt(0).SourceId == 99, "Busy radar lost enemy direction");
        var visible = new AarisTacticalSoundEvent[6];
        Check(q.CopyVisible(zero,.2f,visible) == 6 && visible[5].Kind == AarisTacticalSoundKind.Footstep,
            "Direction label changed radar priority");
        q.TryPush(fire, far, zero, 88, false, .2f);
        q.TryPush(fire, far, zero, 99, false, .3f);
        q.TryPush(fire, far, zero, 99, false, .4f);
        q.TryPush(fire, far, zero, 42, true, .5f);
        q.TryPush(fire, new Vector3(181,0,0), zero, 43, false, .6f);
        Check(q.ShotAt(0).SourceId == 99 && q.ShotAt(1).SourceId == 88 && q.ShotAt(2).SourceId == 0,
            "Source deduplication or local/range rejection failed");
        Check(Math.Abs(q.ShotAt(0).ExpiresAt - 1.75f) < .0001f, "Burst expiry failed");
        q.ResetForNewMatch();
        for (int i = 0; i < q.ShotSlots; i++) Check(q.ShotAt(i).ExpiresAt == 0, "Shot leaked across restart");

        q.TryPush(AarisTacticalSoundKind.Footstep, new Vector3(20,0,0), zero, 101, false, 1f);
        q.TryPush(AarisTacticalSoundKind.Vehicle, new Vector3(30,0,0), zero, 102, false, 1f);
        for (int i = 1; i <= 6; i++) q.TryPush(fire, new Vector3(i,0,0), zero, i, false, 1f);
        Check(q.CopyVisible(zero,1.1f,visible, includeGunfire: false) == 2 &&
            visible[0].SourceId == 101 && visible[1].SourceId == 102 && visible[2].ExpiresAt == 0,
            "Compact radar lost steps or engines to hidden gunfire");
        Check(q.ShotAt(0).SourceId == 6 && q.Count == 8 &&
            q.CopyVisible(zero,1.1f,visible) == 6 && visible[5].Kind == fire,
            "Filtering compact icons changed the shot shortlist or full map");
        Check(q.CopyVisible(zero,2f,visible, includeGunfire: false) == 0 &&
            visible[0].ExpiresAt == 0 && q.Count == 6, "Expired radar entries left stale icons");
        Check(q.CopyVisible(zero,2.5f,visible, includeGunfire: false) == 0 && q.Count == 0,
            "Filtered shots stopped aging out");
    }

    private static void FocusTransfer()
    {
        var f = new HuntFixture();
        var a = f.rivals[0] = new AarisOfflineRival { canSee = true, HasVisibleBody = true };
        var b = f.rivals[1] = new AarisOfflineRival { SpatialSlot = 1, HasVisibleBody = true };
        var c = f.rivals[2] = new AarisOfflineRival { SpatialSlot = 2, canSee = true, HasVisibleBody = true };
        int[] styles = new int[4];
        for (int i = 0; i < 100; i++) styles[(int)HuntFixture.StyleFor(i)]++;
        Check(string.Join(",", styles) == "15,25,40,20", "Unexpected style distribution");
        f.attackerOne = a;
        f.Select(10f);
        f.Prioritize(b, true);
        f.Prioritize(c, false);
        f.Select(10.01f);
        Check(f.HasPriority(b, 10.01f) && !f.HasPriority(a, 10.01f), "Aim stole a hit or shared focus");
        Check(f.attackerOne == a && f.attackerTwo == null, "Blind actor acquired the player");
        b.canSee = true;
        f.Select(10.04f);
        Check(b.probes == 1, "Unbounded priority probes");
        f.Select(10.13f);
        Check(f.attackerOne == b && f.attackerTwo == a, "Visible focus failed to take first slot");
        f.Prioritize(c, true);
        f.Select(10.14f);
        Check(f.attackerOne == c && f.attackerTwo == b, "New hit failed to rotate the support slot");
        c.alive = false;
        f.RemoveRival(c);
        Check(f.preferredRival == null && f.attackerOne == b && f.attackerTwo == null,
            "Defeated actor retained priority");
        f.rivalSpatialPositions[0] = new Vector3(500f, 0f, 0f);
        f.Prioritize(a, true);
        Check(f.preferredRival == null, "Remote actor took close focus");
        f.rivalSpatialPositions[0] = default;
        f.Prioritize(a, false);
        f.Select(10.51f);
        Check(f.preferredRival == null && f.HasPriority(b, 10.51f), "Stale reticle did not expire");
    }

    private static void AttackerPins()
    {
        var f = new HuntFixture();
        var bot = new AarisOfflineRival { canSee = true, HasVisibleBody = true, position = new Vector3(6,1,7) };
        f.attackerTwo = bot;
        f.rivals[99] = bot;
        Check(!f.TryGetSeparateShooter(0, out _) && !f.TryGetSeparateShooter(101, out _) &&
            !f.TryGetSeparateShooter(1, out _), "Invalid or empty source accepted");
        Check(f.TryGetSeparateShooter(100, out var heard) && heard == bot, "Unengaged shooter lost the hearing cue");
        Vector3 where;
        Check(!f.TryGetEngagedRival(1, out where), "An unassigned target leaked onto the map");
        bot.playerTarget = bot.target = f.player;
        Check(f.TryGetEngagedRival(1, out where) && (where - bot.position).sqrMagnitude == 0,
            "Missing active second attacker");
        Check(!f.TryGetSeparateShooter(100, out _), "Duplicated a live attacker as FIRE");
        Check(!f.TryGetEngagedRival(0, out where) && !f.TryGetEngagedRival(2, out where), "Extra attacker pin");
        bot.canSee = false;
        Check(!f.TryGetEngagedRival(1, out where), "Occluded target stayed pinned");
        bot.canSee = true;
        bot.target = bot;
        Check(!f.TryGetEngagedRival(1, out where), "Unrelated fight gave away a position");
        bot.target = f.player;
        bot.virtualBody = true;
        Check(!f.TryGetEngagedRival(1, out where), "Virtual rival stayed pinned");
        bot.virtualBody = false;
        bot.alive = false;
        Check(!f.TryGetEngagedRival(1, out where) && where.sqrMagnitude == 0, "Dead rival stayed pinned");
        Check(!f.TryGetSeparateShooter(100, out _), "Dead shooter retained a FIRE cue");
        f.attackerOne = bot;
        bot.alive = true;
        f.CanEngage = false;
        Check(!f.TryGetEngagedRival(0, out where), "Disabled match showed attackers");
        bot.canSee = false;
        Check(!f.TryGetSeparateShooter(100, out _), "Disabled match showed a FIRE cue");
        foreach (float y in new[] { -120f, 0f, 68f, 120f })
        {
            var first = new Vector2(20f, y);
            var second = HuntFixture.SeparateEnemyCues(first, first, Vector2.zero);
            Check(Math.Abs(second.y - y) >= 32f && second.x == first.x, "Enemy labels overlap");
            var other = new Vector2(-130f, y);
            Check(HuntFixture.SeparateEnemyCues(other, first, Vector2.zero).y == y,
                "Separated labels were shifted");
        }
    }

    private static void ScopeSweep()
    {
        var original = new Matrix4x4 { m00=1f, m11=1.73f };
        var view = original;
        view.m11 *= 1.15f;
        Check(HuntFixture.SameWakeProjection(view, original, .016f), "Lens ease repeated a scan");
        Check(!HuntFixture.SameWakeProjection(view, original, .05f), "Settled zoom never woke");
        view.m02 = .08f;
        Check(!HuntFixture.SameWakeProjection(view, original, .01f), "Ignored asymmetric projection");
        view = original;
        view.m11 *= 3f;
        Check(!HuntFixture.SameWakeProjection(view, original, .01f), "Ignored abrupt cut");
        Check(HuntFixture.WakeRotationDot(1.73f) < Math.Cos(3*Math.PI/180), "Wide view over-sensitive");
        Check(HuntFixture.WakeRotationDot(3.46f) > Math.Cos(3*Math.PI/180), "2x missed six-degree pan");
        Check(HuntFixture.WakeRotationDot(10.39f) > Math.Cos(1.5*Math.PI/180), "6x missed three-degree pan");
        Check(HuntFixture.WakeRotationDot(10.39f) > Math.Cos(.5*Math.PI/180), "6x missed one-degree pan");
        Check(HuntFixture.WakeRotationDot(10.39f) < Math.Cos(.1*Math.PI/180), "Breathing woke ranged targets");
        Check(HuntFixture.ScopedEyeMoved(6.9f, new Vector3(1.05f,0,0), default(Vector3)), "Missed 4x sidestep");
        Check(!HuntFixture.ScopedEyeMoved(10.39f, new Vector3(.15f,0,0), default(Vector3)), "Tiny eye jitter woke all bots");
        Check(!HuntFixture.ScopedEyeMoved(1.73f, new Vector3(1.1f,0,0), default(Vector3)), "Changed unscoped cadence");
        foreach (int hz in new[] { 30, 60, 120 })
        {
            int scans=0, baseline=0;
            float previous=0, fov=60f;
            var last = original;
            var old = original;
            for (int i=1;i<=hz*2;i++)
            {
                float target = i<=hz ? 11f : 60f;
                fov += (target-fov)*(1f-(float)Math.Exp(-(i<=hz?14f:10f)/hz));
                float scale=1f/(float)Math.Tan(fov*Math.PI/360);
                view = new Matrix4x4 { m00=scale/1.73f, m11=scale };
                float now=(float)i/hz;
                if (!HuntFixture.SameWakeProjection(view,old,1f)) { old=view; baseline++; }
                if (!HuntFixture.SameWakeProjection(view,last,now-previous))
                { scans++; last=view; previous=now; }
            }
            Check(scans < baseline && Math.Abs(last.m11-view.m11)<.02f,"Lens scan budget or convergence");
            Console.WriteLine("Scope sweep at "+hz+" Hz, scans "+baseline+" -> "+scans);
        }
    }

    private static void CoverOrdering()
    {
        var random = new Random(1719);
        var heap = new HuntFixture.CoverOption[128];
        var supported = new bool[128];
        var cost = new float[128];
        for (int trial = 0; trial < 4096; trial++)
        {
            int size = trial == 0 ? 128 : 1 + trial % 128;
            float minimum = float.PositiveInfinity;
            int expected = int.MaxValue;
            for (int i = 0; i < size; i++)
            {
                // Include a reverse-ordered dense query, many tied costs,
                // unsupported ground and later candidates with less elevation.
                float lower = trial == 0 ? 129 - i : 2 + random.Next(159);
                supported[i] = trial == 0 || (trial % 37 != 0 && random.Next(4) != 0);
                cost[i] = lower + (trial == 0 ? 0 : random.Next(4) * .25f);
                HuntFixture.CoverOption.Push(heap, i, new HuntFixture.CoverOption {
                    cost = lower, point = new Vector3(0, 0, i), index = i });
                if (!supported[i] || cost[i] > 160 || cost[i] >= minimum) continue;
                minimum = cost[i];
                expected = i;
            }
            int probes = 0, bestIndex = int.MaxValue;
            float best = float.PositiveInfinity;
            while (size > 0)
            {
                var option = HuntFixture.CoverOption.Pop(heap, --size);
                Check(option.point.z == option.index, "Heap detached a candidate from its collider");
                if (option.cost > best || (option.cost == best && option.index >= bestIndex)) break;
                probes++;
                int i = option.index;
                if (!supported[i] || cost[i] > 160 || cost[i] > best ||
                    (cost[i] == best && i >= bestIndex)) continue;
                best = cost[i];
                bestIndex = i;
            }
            Check(bestIndex == expected && minimum == best, "Cover differs from exhaustive ranking");
            if (trial == 0) Check(probes == 1, "Nearest supported candidate did not prune the dense query");
        }
        Console.WriteLine("COVER_ORDER_PARITY=4096 REVERSE_128_SUPPORTED_PROBES=1");
    }

    public static void Main()
    {
        ParallelCoverRays();
        CoverOrdering();
        ScopeSweep();
        AttackerPins();
        FocusTransfer();
        GunfireUnderLoad();
        SoundRankingWork();
        DropSteps();
        UpwardCamera();
        GlideCamera();
        TerrainLandingFixture.Verify();
        FlightLook();
        LandingSwipe();
        TouchControls();
        PlayerSteps();
        Colliders(); ArchitecturalProbe(); Hunt(); HuntRedirects(); Reticle(); Guide(); Gait();
        Console.WriteLine("GUIDE_SAMPLES=59049 BOB_FRAMES=2160 SWIPE_CHECKS=PASS SPRINT_HZ=15,30,60,120");
        Console.WriteLine("RUNTIME_NATIVE_WORK_UNIT_PASS checks="+checks);
        Console.WriteLine("FAR_CANDIDATES_WITH_ZERO_STATE_READS="+skippedStateReads);
        Console.WriteLine("LIVE_HUNT_READS=1000 EXTRA_ROSTER_SCANS=0 REMOVED_RIVALS=100");
        Console.WriteLine("Controlled API fixtures; no native Unity/PhysX or Android FPS claim.");
    }
}
