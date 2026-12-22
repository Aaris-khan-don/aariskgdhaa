// Actual production draw/visibility/director bodies are injected by the runner.
// Controlled native sight providers establish state transitions and budgets,
// not Unity collision fidelity, rendered marker appearance, or Android FPS.
using System;
using UnityEngine;
using Aaris.MapReview;

/* SOUND_QUEUE */

namespace UnityEngine
{
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float a, float b, float c) { x=a; y=b; z=c; }
        public static Vector3 up => new Vector3(0f,1f,0f);
        public float sqrMagnitude => x*x+y*y+z*z;
        public float magnitude => (float)Math.Sqrt(sqrMagnitude);
        public static Vector3 operator +(Vector3 a,Vector3 b) => new Vector3(a.x+b.x,a.y+b.y,a.z+b.z);
        public static Vector3 operator -(Vector3 a,Vector3 b) => new Vector3(a.x-b.x,a.y-b.y,a.z-b.z);
        public static Vector3 operator /(Vector3 a,float b) => new Vector3(a.x/b,a.y/b,a.z/b);
    }
    public static class Mathf { public static int Min(int a,int b) => Math.Min(a,b); }
    public sealed class Transform
    {
        public Vector3 position;
        public Transform parent;
        public bool IsChildOf(Transform other) => this==other || parent!=null && parent.IsChildOf(other);
    }
    public sealed class Camera
    {
        public readonly Transform transform=new Transform();
        public bool isActiveAndEnabled=true;
        public float nearClipPlane=.1f;
        public Vector3 viewport=new Vector3(.5f,.5f,10f);
        public Vector3 WorldToViewportPoint(Vector3 point) => viewport;
    }
    public sealed class GameObject { public bool activeSelf; }
    public sealed class RectTransform { public readonly GameObject gameObject=new GameObject(); }
    public struct Ray
    {
        public Vector3 origin,direction;
        public Ray(Vector3 o,Vector3 d) { origin=o; direction=d; }
    }
    public struct RaycastHit { public Transform transform; }
    public enum QueryTriggerInteraction { Ignore }
    public static class Time { public static float time, timeScale=1f; }
    public static class Physics
    {
        public const int DefaultRaycastLayers=~4;
        public static int calls, lastMask;
        public static Transform hit;
        public static Vector3 lastFrom,lastTo;
        public static bool Linecast(Vector3 from,Vector3 to,out RaycastHit result,
            int mask,QueryTriggerInteraction trigger)
        {
            calls++; lastMask=mask; lastFrom=from; lastTo=to;
            result=new RaycastHit { transform=hit };
            return hit!=null;
        }
        public static void Reset() { calls=0; lastMask=0; hit=null; }
    }
}

internal sealed class AarisNearbyColliders
{
    internal bool blocked,lastPending;
    internal int calls;
    internal float lastDistance;
    internal Ray lastRay;
    internal bool TryGetInactiveCoverHit(Ray ray,float distance,bool checkPendingActivation,out float hitDistance)
    {
        calls++; lastRay=ray; lastDistance=distance; lastPending=checkPendingActivation;
        hitDistance=blocked ? distance*.5f : 0f;
        return blocked;
    }
}
internal sealed class AarisOfflineRival
{
    internal readonly Transform transform=new Transform();
    internal bool IsAlive=true, HasVisibleBody=true, HasLivePlayerEncounter;
}
internal sealed class AarisOfflineBRDirector
{
    internal static AarisOfflineBRDirector active;
    internal static AarisOfflineBRDirector ForPlayer(Transform player) => active;
    internal readonly AarisOfflineRival[] rivals=new AarisOfflineRival[100];
    internal AarisOfflineRival attackerOne,attackerTwo;
    internal bool CanEngage=true;
    internal readonly AarisNearbyColliders nearbyColliders=new AarisNearbyColliders();
    /* DIRECTOR_METHODS */
}
internal sealed class PlayerMotor { internal Camera AimCamera=new Camera(); }
internal sealed class Health { internal bool IsDead; }
internal sealed class MatchEnd { internal bool IsFinished; }
internal sealed class Drop { internal bool HasLanded=true; }

internal sealed class EnemyCueFixture
{
    private const float HudInterval=1f/12f;
    internal enum Panel { None,Map }
    internal Panel openPanel;
    internal bool bountyInEnemyCues;
    internal readonly Transform transform=new Transform();
    internal readonly PlayerMotor motor=new PlayerMotor();
    internal readonly Health health=new Health();
    internal readonly MatchEnd matchEnd=new MatchEnd();
    internal readonly Drop drop=new Drop();
    private readonly AarisTacticalSoundQueue sounds=new AarisTacticalSoundQueue();
    private readonly RectTransform[] enemyCues={new RectTransform(),new RectTransform()};
    private readonly RectTransform enemyLayer=new RectTransform();
    internal readonly AarisOfflineBRDirector director=new AarisOfflineBRDirector();
    internal readonly Vector3[] positions=new Vector3[2];
    internal readonly bool[] live=new bool[2];
    internal int placements;
    /* ENEMY_SIGHT_FIELDS */
    /* ENEMY_CUE_METHODS */
    internal EnemyCueFixture()
    {
        AarisOfflineBRDirector.active=director;
        Time.time=0f; Time.timeScale=1f; Physics.Reset();
    }
    private static void SetActive(GameObject obj,bool visible) { obj.activeSelf=visible; }
    private void PlaceEnemyCue(int slot,Camera camera,Vector3 listener,Vector3 position,float heading,bool confirmed)
    { placements++; positions[slot]=position; live[slot]=confirmed; }
    internal void Draw() { placements=0; DrawEnemyCues(0f); }
    internal bool Visible => enemyLayer.gameObject.activeSelf;
    internal AarisOfflineRival Rival(int id,Vector3 feet)
    {
        var rival=new AarisOfflineRival(); rival.transform.position=feet;
        director.rivals[id-1]=rival; return rival;
    }
    internal void Shot(int id,Vector3 position)
    { sounds.TryPush(AarisTacticalSoundKind.Gunfire,position,transform.position,id,false,Time.time); }
}

internal sealed class VehicleMarkerFixture
{
    internal const int VehicleMarkerCount = 10;
    internal readonly RectTransform[] miniVehicles = new RectTransform[VehicleMarkerCount];
    internal readonly RectTransform[] overviewVehicles = new RectTransform[VehicleMarkerCount];
    private readonly Vector3[] mapVehicles = new Vector3[VehicleMarkerCount];
    private int mapVehicleCount;
    internal int projections, hides;

    internal VehicleMarkerFixture()
    {
        for (int i=0; i<VehicleMarkerCount; i++)
        {
            miniVehicles[i]=new RectTransform();
            overviewVehicles[i]=new RectTransform();
        }
    }

    private void PlaceMini(RectTransform marker, bool live, Vector3 position)
    { projections++; marker.gameObject.activeSelf=live; }
    private void PlaceOverview(RectTransform marker, bool live, Vector3 position)
    { projections++; marker.gameObject.activeSelf=live; }
    private void SetActive(GameObject marker, bool live)
    { hides++; marker.activeSelf=live; }

    internal void Tick(int count, bool full)
    {
        int previousCount=mapVehicleCount;
        mapVehicleCount=count;
        projections=hides=0;
        DrawVehicleMarkers(full, previousCount);
    }

    private void DrawVehicleMarkers(bool full, int previousCount)
    {
        /* VEHICLE_MARKERS */
    }
}

internal static class EnemyCueVisibilityTests
{
    private static int checks;
    private static void Check(bool success,string description)
    { checks++; if(!success) throw new Exception(description); }
    private static bool Same(Vector3 a,Vector3 b) => (a-b).sqrMagnitude<.000001f;

    private static void StreamedCover()
    {
        var f=new EnemyCueFixture();
        var feet=new Vector3(0f,0f,120f);
        var bot=f.Rival(1,feet); var heard=feet+Vector3.up;
        f.Shot(1,heard); f.director.nearbyColliders.blocked=true; f.Draw();
        Check(f.Visible && f.placements==1 && !f.live[0] && Same(f.positions[0],heard),
            "Streamed-out wall exposed a live position instead of the last sound");
        Check(Physics.calls==1 && f.director.nearbyColliders.calls==1 && f.director.nearbyColliders.lastPending,
            "Sight omitted the inactive/pending-activation cover query");
        Check(Same(f.director.nearbyColliders.lastRay.origin,f.motor.AimCamera.transform.position) &&
            Math.Abs(f.director.nearbyColliders.lastDistance-(heard-f.motor.AimCamera.transform.position).magnitude)<.0001f,
            "Streamed cover checked a different or shortened ray");
        bot.transform.position=new Vector3(.5f,0f,120f); Time.time=.02f; f.Draw();
        Check(!f.live[0] && Same(f.positions[0],heard) && Physics.calls==1,
            "Occluded shooter moved its sound memory or repeated native work");
        f.director.nearbyColliders.blocked=false; Time.time=.09f; f.Draw();
        Check(f.live[0] && Same(f.positions[0],bot.transform.position),
            "An exposed shooter was not promoted on the next sample");
        Check(Physics.lastMask==(Physics.DefaultRaycastLayers & ~(1<<8)),
            "Player visuals were included in the enemy sight mask");
    }

    private static void PhysicalCover()
    {
        var f=new EnemyCueFixture(); var bot=f.Rival(1,new Vector3(0f,0f,25f));
        f.Shot(1,bot.transform.position+Vector3.up); Physics.hit=new Transform(); f.Draw();
        Check(!f.live[0] && f.director.nearbyColliders.calls==0,
            "A physical wall was ignored or performed an unnecessary indexed query");
        Physics.hit=new Transform { parent=bot.transform }; Time.time=.09f; f.Draw();
        Check(f.live[0] && f.director.nearbyColliders.calls==1,
            "A shooter child collider occluded its own marker");
    }

    private static void SmoothMotionAndCadence()
    {
        var f=new EnemyCueFixture(); var a=f.Rival(1,new Vector3(0f,0f,35f));
        var b=f.Rival(2,new Vector3(5f,0f,40f));
        f.Shot(1,a.transform.position+Vector3.up); f.Shot(2,b.transform.position+Vector3.up);
        for(int frame=0;frame<120;frame++)
        {
            Time.time=frame/120f;
            a.transform.position=new Vector3(frame*.005f,0f,35f);
            b.transform.position=new Vector3(5f+frame*.005f,0f,40f);
            f.motor.AimCamera.transform.position=new Vector3(frame*.005f,2f,0f);
            f.Draw();
            Check(f.placements==2 && f.live[0] && f.live[1] &&
                Same(f.positions[0],b.transform.position) && Same(f.positions[1],a.transform.position),
                "HUD cadence delayed live actor positions between sight samples");
        }
        Check(Physics.calls>=20 && Physics.calls<=26 && f.director.nearbyColliders.calls==Physics.calls,
            "Two live cues exceeded the shared twelve-Hz native sight budget");
    }

    private static void ChangedIdentityAndCamera()
    {
        var f=new EnemyCueFixture(); var a=f.Rival(1,new Vector3(0f,0f,20f));
        f.Shot(1,a.transform.position+Vector3.up); f.Draw();
        Check(f.live[0],"Initial shooter was not admitted");
        for(int i=2;i<18;i++)
        {
            Time.time=(i-1)*.004f;
            var b=f.Rival(i,new Vector3(i,0f,25f)); f.Shot(i,b.transform.position+Vector3.up); f.Draw();
            Check(!f.live[0] && Same(f.positions[0],b.transform.position+Vector3.up),
                "A different shooter inherited the old live sample");
        }
        Check(Physics.calls==1,"New sound sources bypassed the shared query deadline");
        Time.time=.09f; f.Draw(); Check(f.live[0] && f.live[1],"New source never obtained a sight sample");
        int calls=Physics.calls;
        f.motor.AimCamera=new Camera(); Time.time=.1f; f.Draw();
        Check(!f.live[0] && !f.live[1] && Physics.calls==calls,
            "Replacement camera reused another camera's visibility");
        Time.time=.18f; f.Draw(); Check(f.live[0],"Replacement camera did not refresh visibility");
    }

    private static void ImmediateInvalidation()
    {
        var f=new EnemyCueFixture(); var bot=f.Rival(1,new Vector3(0f,0f,20f));
        var heard=bot.transform.position+Vector3.up; f.Shot(1,heard); f.Draw();
        bot.transform.position=new Vector3(3f,0f,20f); Time.time=.02f; f.Draw();
        Check(!f.live[0] && Physics.calls==1 && Same(f.positions[0],heard),"Teleport reused a live ray");
        Time.time=.09f; f.Draw(); Check(f.live[0],"Teleport was not checked on schedule");
        f.motor.AimCamera.viewport=new Vector3(1.1f,.5f,20f); Time.time=.1f; f.Draw();
        Check(!f.live[0] && Same(f.positions[0],heard),"Offscreen actor retained a projected live cue");
        f.motor.AimCamera.viewport=new Vector3(.5f,.5f,20f); Time.time=.18f; f.Draw();
        bot.HasVisibleBody=false; Time.time=.19f; f.Draw();
        Check(!f.live[0],"Unloaded body retained a live cue");
        bot.HasVisibleBody=true; Time.time=.27f; f.Draw();
        bot.transform.position=new Vector3(0f,0f,181f); Time.time=.28f; f.Draw();
        Check(!f.live[0] && Same(f.positions[0],heard),"Out-of-range actor retained a live cue");
        bot.IsAlive=false; Time.time=.29f; f.Draw();
        Check(!f.Visible && f.placements==0,"Dead shooter kept a FIRE cue");
    }

    private static void LifecycleAndEngagedSlots()
    {
        var f=new EnemyCueFixture(); var a=f.Rival(1,new Vector3(0f,0f,20f));
        f.Shot(1,a.transform.position+Vector3.up); f.Draw();
        f.openPanel=EnemyCueFixture.Panel.Map; Time.time=.01f; f.Draw();
        Check(!f.Visible,"Map left enemy labels visible");
        f.openPanel=EnemyCueFixture.Panel.None; f.director.nearbyColliders.blocked=true;
        Time.time=.02f; f.Draw();
        Check(!f.live[0] && Physics.calls==2,"Map close reused a pre-map sight result");
        f.director.nearbyColliders.blocked=false;
        Time.timeScale=0f; f.Draw(); Check(!f.Visible,"Pause left enemy labels visible");
        Time.timeScale=1f; Time.time=.03f; f.Draw(); Check(f.live[0],"Pause did not invalidate cached LOS");
        Time.time=1.36f; f.Draw(); Check(!f.Visible && f.placements==0,"Expired gunfire stayed visible");

        f=new EnemyCueFixture(); a=f.Rival(1,new Vector3(0f,0f,20f));
        var b=f.Rival(2,new Vector3(4f,0f,30f)); var c=f.Rival(3,new Vector3(8f,0f,40f));
        a.HasLivePlayerEncounter=b.HasLivePlayerEncounter=true;
        f.director.attackerOne=a; f.director.attackerTwo=b;
        f.Shot(1,a.transform.position+Vector3.up); f.Shot(3,c.transform.position+Vector3.up); f.Draw();
        Check(f.placements==2 && f.live[0] && f.live[1] && Physics.calls==0,
            "Recent gunfire exceeded the two-label budget or rescanned confirmed encounters");
        f.health.IsDead=true; f.Draw(); Check(!f.Visible,"Player death left enemy labels visible");
        f.health.IsDead=false; f.matchEnd.IsFinished=true; f.Draw();
        Check(!f.Visible,"Finished match left enemy labels visible");
    }

    private static void VehicleMarkers()
    {
        var f=new VehicleMarkerFixture();
        f.Tick(0,false);
        Check(f.projections==0 && f.hides==0,"Empty radar touched unused vehicle slots");
        f.Tick(10,true);
        Check(f.projections==20,"Both maps must show all ten vehicles");
        f.Tick(2,false);
        Check(f.projections==2 && f.hides==16,"Shrink must retire both tails exactly once");
        for (int i=2; i<10; i++)
            Check(!f.miniVehicles[i].gameObject.activeSelf && !f.overviewVehicles[i].gameObject.activeSelf,
                "A retired vehicle survived while the overview was closed");
        f.Tick(2,false);
        Check(f.projections==2 && f.hides==0,"Keep live camera tracking without idle work");
        f.Tick(4,true);
        Check(f.projections==8 && f.overviewVehicles[3].gameObject.activeSelf,
            "Reopening the overview lost a reused marker");
        f.Tick(0,true);
        Check(f.projections==0 && f.hides==8,"Last vehicles were not removed");
    }

    private static void Main()
    {
        VehicleMarkers();
        StreamedCover(); PhysicalCover(); SmoothMotionAndCadence();
        ChangedIdentityAndCamera(); ImmediateInvalidation(); LifecycleAndEngagedSlots();
        Console.WriteLine("AARIS_ENEMY_CUE_VISIBILITY_PASS checks="+checks);
    }
}
