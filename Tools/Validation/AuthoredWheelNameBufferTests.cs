// Source-extracted production wheel resolution, facing and grounding under
// controlled Unity-style transform/hierarchy stubs. The three Original methods
// below are copied from main 2f6abe80 (symbols renamed only). No native Unity,
// PhysX, import, Adreno frame time or thermal claim is made by this fixture.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
namespace UnityEngine
{
    public struct Vector3
    {
        public float x,y,z;
        public Vector3(float x,float y,float z){this.x=x;this.y=y;this.z=z;}
        public static Vector3 zero => new Vector3();
        public static Vector3 one => new Vector3(1,1,1);
        public static Vector3 up => new Vector3(0,1,0);
        public float sqrMagnitude => x*x+y*y+z*z;
        public static Vector3 operator+(Vector3 a,Vector3 b)=>new Vector3(a.x+b.x,a.y+b.y,a.z+b.z);
        public static Vector3 operator-(Vector3 a,Vector3 b)=>new Vector3(a.x-b.x,a.y-b.y,a.z-b.z);
        public static Vector3 operator*(Vector3 a,float b)=>new Vector3(a.x*b,a.y*b,a.z*b);
        public static Vector3 Scale(Vector3 a,Vector3 b)=>new Vector3(a.x*b.x,a.y*b.y,a.z*b.z);
        public static Vector3 Min(Vector3 a,Vector3 b)=>new Vector3(Math.Min(a.x,b.x),Math.Min(a.y,b.y),Math.Min(a.z,b.z));
        public static Vector3 Max(Vector3 a,Vector3 b)=>new Vector3(Math.Max(a.x,b.x),Math.Max(a.y,b.y),Math.Max(a.z,b.z));
    }
    public struct Quaternion
    {
        public float x,y,z,w;
        public Quaternion(float x,float y,float z,float w){this.x=x;this.y=y;this.z=z;this.w=w;}
        public static Quaternion identity=>new Quaternion(0,0,0,1);
        static Quaternion Axis(float degrees,Vector3 axis)
        {double half=degrees*Math.PI/360;float s=(float)Math.Sin(half);return new Quaternion(axis.x*s,axis.y*s,axis.z*s,(float)Math.Cos(half));}
        public static Quaternion Euler(float x,float y,float z)=>Axis(y,Vector3.up)*Axis(x,new Vector3(1,0,0))*Axis(z,new Vector3(0,0,1));
        public static Quaternion Inverse(Quaternion q)
        {float n=q.x*q.x+q.y*q.y+q.z*q.z+q.w*q.w;return new Quaternion(-q.x/n,-q.y/n,-q.z/n,q.w/n);}
        public static Quaternion operator*(Quaternion a,Quaternion b)=>new Quaternion(
            a.w*b.x+a.x*b.w+a.y*b.z-a.z*b.y,
            a.w*b.y-a.x*b.z+a.y*b.w+a.z*b.x,
            a.w*b.z+a.x*b.y-a.y*b.x+a.z*b.w,
            a.w*b.w-a.x*b.x-a.y*b.y-a.z*b.z);
        public static Vector3 operator*(Quaternion q,Vector3 v)
        {Quaternion p=q*new Quaternion(v.x,v.y,v.z,0)*Inverse(q);return new Vector3(p.x,p.y,p.z);}
    }
    public struct Bounds
    {
        public Vector3 size,center;
        public Bounds(Vector3 center,Vector3 size){this.center=center;this.size=size;}
        public Vector3 min=>center-size*.5f;
    }
    public static class Mathf
    {
        public static float Max(float a,float b)=>Math.Max(a,b);
        public static float Min(float a,float b)=>Math.Min(a,b);
        public static float Abs(float a)=>Math.Abs(a);
    }
    public sealed class Transform
    {
        string label;
        public string name {get{nameReads++;return label;}set{label=value;}}
        public Vector3 localPosition,localScale=Vector3.one;
        public Quaternion localRotation=Quaternion.identity;
        public Transform parent;
        public Bounds meshBounds=new Bounds(Vector3.zero,new Vector3(.42f,.74f,.74f));
        public bool validBounds=true,throwOnQuery;
        public static int queries,nameReads;
        public static readonly HashSet<object> queryLists=new HashSet<object>();
        public readonly List<Transform> children=new List<Transform>();
        public Vector3 position=>TransformPoint(Vector3.zero);
        public Vector3 TransformPoint(Vector3 p)
        {Vector3 local=localRotation*Vector3.Scale(p,localScale)+localPosition;return parent==null?local:parent.TransformPoint(local);}
        public Vector3 InverseTransformPoint(Vector3 p)
        {Vector3 local=Quaternion.Inverse(localRotation)*((parent==null?p:parent.InverseTransformPoint(p))-localPosition);return new Vector3(local.x/localScale.x,local.y/localScale.y,local.z/localScale.z);}
        public bool IsChildOf(Transform ancestor)
        {for(Transform item=this;item!=null;item=item.parent)if(Object.ReferenceEquals(item,ancestor))return true;return false;}
        static void Append<T>(Transform root,List<T> results)
        {results.Add((T)(object)root);foreach(Transform child in root.children)if(child!=null)Append(child,results);}
        public void GetComponentsInChildren<T>(bool includeInactive,List<T> results)
        {
            if(typeof(T)!=typeof(Transform)||!includeInactive)throw new Exception("incorrect Unity hierarchy query");
            queries++;queryLists.Add(results);results.Clear();
            if(throwOnQuery)throw new InvalidOperationException("failed native child query");
            Append(this,results);
        }
    }
}
namespace Aaris.MapReview
{
    /* PRODUCTION_WHEEL_VALUE */
    internal static class AarisVehicleWorld
    {
        [ThreadStatic] private static List<Transform> namedWheelQueryScratch;
        /* PRODUCTION_WHEEL_RESOLVER */
        /* PRODUCTION_FACE_AND_GROUND */
        static bool TryGetVisualBoundsLocal(Transform chassis,Transform wheel,out Bounds bounds)
        {
            Vector3 low=new Vector3(float.PositiveInfinity,float.PositiveInfinity,float.PositiveInfinity);
            Vector3 high=new Vector3(float.NegativeInfinity,float.NegativeInfinity,float.NegativeInfinity);
            for(int i=0;i<8;i++)
            {
                Vector3 size=wheel.meshBounds.size;
                Vector3 p=wheel.meshBounds.center+new Vector3((i&1)==0?-size.x*.5f:size.x*.5f,
                    (i&2)==0?-size.y*.5f:size.y*.5f,(i&4)==0?-size.z*.5f:size.z*.5f);
                p=chassis.InverseTransformPoint(wheel.TransformPoint(p));low=Vector3.Min(low,p);high=Vector3.Max(high,p);
            }
            bounds=new Bounds((low+high)*.5f,high-low);return wheel.validBounds;
        }
private static Transform OriginalFindNamedWheel(Transform root, string token)
        {
            if (root == null) return null;
            List<Transform> all = namedWheelQueryScratch;
            if (all == null)
                namedWheelQueryScratch = all = new List<Transform>(64);
            try
            {
                all.Clear();
                root.GetComponentsInChildren<Transform>(true, all);
                for (int i = 0; i < all.Count; i++)
                    if (all[i] != null &&
                        all[i].name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                        return all[i];
                return null;
            }
            finally
            {
                // Never retain a streamed-out FBX hierarchy after the lookup,
                // including early matches and unexpected native query errors.
                all.Clear();
            }
        }
private static void OriginalFaceEmbeddedVehicleForward(Transform chassis,
            Transform model)
        {
            if (chassis == null || model == null) return;
            Transform fl = OriginalFindNamedWheel(model, "wheel_fl");
            Transform fr = OriginalFindNamedWheel(model, "wheel_fr");
            Transform rl = OriginalFindNamedWheel(model, "wheel_rl");
            Transform rr = OriginalFindNamedWheel(model, "wheel_rr");
            if (fl == null || fr == null || rl == null || rr == null) return;
            float frontZ = (chassis.InverseTransformPoint(fl.position).z +
                            chassis.InverseTransformPoint(fr.position).z) * .5f;
            float rearZ = (chassis.InverseTransformPoint(rl.position).z +
                           chassis.InverseTransformPoint(rr.position).z) * .5f;
            if (Mathf.Abs(frontZ - rearZ) < .20f) return;
            if (frontZ < rearZ)
                model.localRotation *= Quaternion.Euler(0f, 180f, 0f);
        }
private static bool OriginalAlignEmbeddedTyresToRoad(Transform chassis,
            Transform model)
        {
            if (chassis == null || model == null) return false;
            string[] names = { "wheel_fl", "wheel_fr", "wheel_rl", "wheel_rr" };
            float totalBottom = 0f;
            float minimumBottom = float.PositiveInfinity;
            float maximumBottom = float.NegativeInfinity;
            for (int i = 0; i < names.Length; i++)
            {
                Transform tyre = OriginalFindNamedWheel(model, names[i]);
                if (tyre == null || !TryGetVisualBoundsLocal(
                    chassis, tyre, out Bounds tyreBounds)) return false;
                float diameter = Mathf.Max(tyreBounds.size.y, tyreBounds.size.z);
                if (diameter < .40f || diameter > 1.06f) return false;
                float bottom = tyreBounds.min.y;
                if (float.IsNaN(bottom) || float.IsInfinity(bottom)) return false;
                totalBottom += bottom;
                minimumBottom = Mathf.Min(minimumBottom, bottom);
                maximumBottom = Mathf.Max(maximumBottom, bottom);
            }
            // Different wheel heights indicate a tilted/broken source rig,
            // not a value to correct by blindly moving the whole car.
            if (maximumBottom - minimumBottom > .22f) return false;
            // Spawn support raises the chassis root .71 m above the ground.
            // The tyres should start with a slight 10 cm spring-compression
            // margin, not float 60+ cm above roads before PhysX settles.
            const float TyreBottomInChassis = -.71f + .10f;
            float offset = TyreBottomInChassis - totalBottom * .25f;
            if (Mathf.Abs(offset) > .95f) return false;
            model.localPosition += Vector3.up * offset;
            return true;
        }
        // Exact original motor name scan (main 2f6abe80); attachment/physics
        // equivalence is exercised separately by EmbeddedWheelLookupTests.
        static readonly string[] tokens={"wheel_fl","wheel_fr","wheel_rl","wheel_rr"};
        static readonly List<Transform> embeddedWheelTransforms=new List<Transform>(64);
        static void OriginalMotorNames(Transform bodyRoot,Transform[] found)
        {
            Array.Clear(found,0,found.Length);
                embeddedWheelTransforms.Clear();
                bodyRoot.GetComponentsInChildren<Transform>(true, embeddedWheelTransforms);
                for (int i = 0; i < embeddedWheelTransforms.Count; i++)
                {
                    Transform candidate = embeddedWheelTransforms[i];
                    if (candidate == null) continue;
                    // Every actual wheel token is ASCII. Case-insensitive
                    // comparison avoids allocating lowercase strings for
                    // every bone, including irrelevant hierarchy nodes.
                    string label = candidate.name;
                    for (int w = 0; w < tokens.Length; w++)
                        if (found[w] == null &&
                            label.IndexOf(tokens[w], StringComparison.OrdinalIgnoreCase) >= 0)
                            found[w] = candidate;
                }

            embeddedWheelTransforms.Clear();
        }
        internal static int Retained => namedWheelQueryScratch==null?0:namedWheelQueryScratch.Count;
        internal static bool Assemble(Transform chassis,Transform model,bool original,Transform[] found)
        {
            if(original)
            {
                OriginalFaceEmbeddedVehicleForward(chassis,model);
                if(!OriginalAlignEmbeddedTyresToRoad(chassis,model))return false;
                OriginalMotorNames(model,found);
                return true;
            }
            var wheels=ResolveEmbeddedWheels(model);
            FaceEmbeddedVehicleForward(chassis,model,wheels);
            if(!AlignEmbeddedTyresToRoad(chassis,model,wheels))return false;
            for(int i=0;i<4;i++)found[i]=wheels[i];
            return true;
        }
        internal static bool WrongOwner(Transform chassis,Transform model,Transform other)
        {
            var wheels=ResolveEmbeddedWheels(other);
            return AlignEmbeddedTyresToRoad(chassis,model,wheels);
        }
    }
}
internal static class NativeWheelNameTests
{
    static int checks;
    static void Check(bool ok,string why){checks++;if(!ok)throw new Exception(why);}
    static bool Near(Vector3 a,Vector3 b)=>(a-b).sqrMagnitude<.0000001f;
    static Transform Make(float yaw,bool backwards,bool invalid,out Transform chassis)
    {
        chassis=new Transform{name="chassis",localPosition=new Vector3(71,1.4f,-133),localRotation=Quaternion.Euler(2,yaw,-3)};
        var model=new Transform{name="car_body",parent=chassis,localPosition=new Vector3(.04f,.1f,-.07f),localScale=new Vector3(1.03f,.98f,1.07f),localRotation=Quaternion.Euler(0,backwards?180:0,0)};
        chassis.children.Add(model);
        for(int i=0;i<80;i++)model.children.Add(new Transform{name="panel_"+i,parent=model});
        var names=new[]{"CAR_WHEEL_FL","Wheel_Fr","wheel_RL","wheel_rr"};
        for(int i=0;i<4;i++)
        {
            var wheel=new Transform{name=names[i],parent=model,localPosition=new Vector3((i&1)==0?-.78f:.78f,.32f,i<2?1.34f:-1.34f)};
            if(invalid&&i==2)wheel.localPosition+=Vector3.up*.5f;
            model.children.Add(wheel);
        }
        model.children.Add(new Transform{name="duplicate_WHEEL_FL",parent=model,localPosition=new Vector3(10,10,10)});
        return model;
    }
    static void Compare(float yaw,bool backwards,bool invalid)
    {
        Transform oldChassis,newChassis;
        Transform oldModel=Make(yaw,backwards,invalid,out oldChassis),newModel=Make(yaw,backwards,invalid,out newChassis);
        var oldFound=new Transform[4];var newFound=new Transform[4];
        int q=Transform.queries,n=Transform.nameReads;
        bool oldResult=Aaris.MapReview.AarisVehicleWorld.Assemble(oldChassis,oldModel,true,oldFound);
        int oldQueries=Transform.queries-q,oldReads=Transform.nameReads-n;q=Transform.queries;n=Transform.nameReads;
        bool newResult=Aaris.MapReview.AarisVehicleWorld.Assemble(newChassis,newModel,false,newFound);
        int newQueries=Transform.queries-q,newReads=Transform.nameReads-n;
        Check(oldResult==newResult,"facing/ground acceptance changed");
        Check(newQueries==1,"resolved pipeline repeated hierarchy traversal");
        Check(oldQueries==(invalid?8:9),"legacy baseline query count changed");
        Check(newReads<oldReads,"per-child name reads did not decrease");
        Check(Near(oldModel.localPosition,newModel.localPosition),"grounded model position changed");
        Check(Near(oldModel.TransformPoint(new Vector3(.8f,.5f,1.7f)),newModel.TransformPoint(new Vector3(.8f,.5f,1.7f))),"final rotation/scale/position changed");
        Check(Aaris.MapReview.AarisVehicleWorld.Retained==0,"resolver retained streamed body");
        if(oldResult)
            for(int i=0;i<4;i++)
            {
                Check(oldFound[i].name==newFound[i].name,"first-match wheel identity changed");
                Check(Near(oldFound[i].position,newFound[i].position),"final wheel world centre changed");
                Check(newFound[i].name!="duplicate_WHEEL_FL","duplicate displaced first authored wheel");
            }
        Check(!Aaris.MapReview.AarisVehicleWorld.WrongOwner(newChassis,newModel,oldModel),"cross-body resolved wheel set accepted");
    }
    static void Benchmark(bool original)
    {
        Transform chassis;Transform model=Make(135,true,false,out chassis);
        var found=new Transform[4];
        for(int i=0;i<10;i++)Aaris.MapReview.AarisVehicleWorld.Assemble(chassis,model,original,found);
        int queryStart=Transform.queries,nameStart=Transform.nameReads;
        const int iterations=1500;
        var timer=new Stopwatch();timer.Start();timer.Stop();timer.Reset();
        long bytes=GC.GetAllocatedBytesForCurrentThread();timer.Start();
        for(int i=0;i<iterations;i++)Aaris.MapReview.AarisVehicleWorld.Assemble(chassis,model,original,found);
        timer.Stop();long allocated=GC.GetAllocatedBytesForCurrentThread()-bytes;
        Console.WriteLine((original?"ORIGINAL":"RESOLVED")+" iterations="+iterations+" queries="+(Transform.queries-queryStart)+
            " name_reads="+(Transform.nameReads-nameStart)+" wall_ms="+timer.Elapsed.TotalMilliseconds.ToString("F3",System.Globalization.CultureInfo.InvariantCulture)+" managed_bytes="+allocated);
        Check(Transform.queries-queryStart==iterations*(original?9:1),"steady-state traversal budget changed");
    }
    public static void Main()
    {
        foreach(float yaw in new float[]{0,45,90,135,180})
        {Compare(yaw,false,false);Compare(yaw,true,false);Compare(yaw,true,true);}
        Transform chassis;var body=Make(0,false,false,out chassis);
        var resolved=Aaris.MapReview.AarisVehicleWorld.ResolveEmbeddedWheels(body);
        Check(Object.ReferenceEquals(resolved.FrontLeft,body.children[80]),"first duplicate match not preserved");
        Check(resolved.IsFor(body)&&!resolved.IsFor(chassis),"value owner identity lost");
        body.children.RemoveAt(83);
        Check(Aaris.MapReview.AarisVehicleWorld.ResolveEmbeddedWheels(body).RearRight==null,"missing wheel reused stale identity");
        Check(!Aaris.MapReview.AarisVehicleWorld.ResolveEmbeddedWheels(null).IsFor(body),"null resolver returned stale body");
        body.throwOnQuery=true;bool failed=false;
        try{Aaris.MapReview.AarisVehicleWorld.ResolveEmbeddedWheels(body);}catch(InvalidOperationException){failed=true;}
        Check(failed&&Aaris.MapReview.AarisVehicleWorld.Retained==0,"query error swallowed or hierarchy retained");
        long before=GC.GetAllocatedBytesForCurrentThread();var positive=new byte[8192];
        long calibration=GC.GetAllocatedBytesForCurrentThread()-before;GC.KeepAlive(positive);
        Check(calibration>=positive.Length,"Mono byte counter failed positive control");
        Benchmark(true);Benchmark(false);
        Console.WriteLine("AUTHORED_WHEEL_CONSTRUCTION_EQUIVALENCE_PASS checks="+checks);
        Console.WriteLine("Exact production helpers with managed transform/hierarchy stubs; no native Unity/PhysX/Adreno performance claim.");
    }
}
