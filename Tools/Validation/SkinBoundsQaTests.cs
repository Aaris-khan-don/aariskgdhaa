using System;
using System.Collections.Generic;
using Aaris.MapReview.Editor;

// Controlled engine services only. The complete source under review is compiled
// unchanged alongside this file. This does not simulate native Unity skinning.
namespace UnityEngine
{
    public class Object { public static int Destroyed; public static void Destroy(Object value) { Destroyed++; } }
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x+b.x, a.y+b.y, a.z+b.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x-b.x, a.y-b.y, a.z-b.z);
        public static Vector3 operator *(Vector3 a, float b) => new Vector3(a.x*b, a.y*b, a.z*b);
    }
    public struct Matrix4x4
    {
        public float m00,m01,m02,m03,m10,m11,m12,m13,m20,m21,m22,m23;
        public static Matrix4x4 identity => new Matrix4x4 { m00=1, m11=1, m22=1 };
        public Vector3 MultiplyPoint3x4(Vector3 p) => new Vector3(
            m00*p.x + m01*p.y + m02*p.z + m03,
            m10*p.x + m11*p.y + m12*p.z + m13,
            m20*p.x + m21*p.y + m22*p.z + m23);
    }
    public struct Bounds
    {
        public Vector3 center, extents;
        public Vector3 size => extents*2f;
        public Vector3 min => center-extents;
        public Vector3 max => center+extents;
    }
    public sealed class Transform { public string name="root"; public Matrix4x4 localToWorldMatrix=Matrix4x4.identity; }
    public class GameObject
    {
        public bool activeInHierarchy=true;
        public SkinnedMeshRenderer[] skins=Array.Empty<SkinnedMeshRenderer>();
        public T[] GetComponentsInChildren<T>() => (T[])(object)skins;
    }
    public class Mesh : Object
    {
        public readonly List<Vector3> vertices=new List<Vector3>();
        public void GetVertices(List<Vector3> target) { target.Clear(); target.AddRange(vertices); }
    }
    public sealed class SkinnedMeshRenderer
    {
        public string name="test skin";
        public bool enabled=true, forceRenderingOff;
        public Mesh sharedMesh=new Mesh();
        public GameObject gameObject=new GameObject();
        public Transform transform=new Transform(), rootBone=new Transform();
        public Bounds bounds;
        public int bakeCalls;
        public bool lastUseScale;
        public void BakeMesh(Mesh target, bool useScale)
        { bakeCalls++; lastUseScale=useScale; sharedMesh.GetVertices(target.vertices); }
    }
    public static class Mathf
    {
        // Exact Unity-Technologies/UnityCsReference 6000.3 Mathf.cs semantics.
        public static float Max(float a,float b) { return a>b ? a : b; }
    }
    public static class Time { public static int frameCount=7; }
    public static class Debug { public static void Log(string text) {} }
    public static class JsonUtility { public static string ToJson(object value) => "{}"; }
}

static class SkinBoundsQaTests
{
    static int assertions, failures;
    static void Expect(bool ok,string name)
    {
        assertions++;
        Console.WriteLine((ok ? "PASS " : "FAIL ")+name);
        if (!ok) failures++;
    }
    static UnityEngine.Bounds Box() => new UnityEngine.Bounds {
        center=new UnityEngine.Vector3(0,0,0), extents=new UnityEngine.Vector3(1,1,1) };
    static UnityEngine.SkinnedMeshRenderer Skin(UnityEngine.Bounds bounds) =>
        new UnityEngine.SkinnedMeshRenderer { bounds=bounds };
    static AarisSkinBoundsQA.Receipt Observe(UnityEngine.Bounds bounds, UnityEngine.Matrix4x4 matrix,
        UnityEngine.Vector3 point)
    {
        var receipt=new AarisSkinBoundsQA.Receipt { pose="controlled finite-value regression" };
        AarisSkinBoundsQA.Observe(receipt,Skin(bounds),new List<UnityEngine.Vector3>{point},matrix);
        return receipt;
    }
    static void Reject(string name,UnityEngine.Bounds bounds,UnityEngine.Matrix4x4 matrix)
    {
        try { Observe(bounds,matrix,new UnityEngine.Vector3(.5f,.5f,.5f)); Expect(false,name+" silently accepted"); }
        catch (InvalidOperationException error)
        { Expect(error.Message.StartsWith("NON_FINITE_SKIN_BOUNDS_MEASUREMENT "),name+" preserves nonfinite failure reason"); }
    }
    static void Axis(ref UnityEngine.Vector3 vector,int axis,float value)
    { if (axis==0) vector.x=value; else if(axis==1) vector.y=value; else vector.z=value; }
    static int Main()
    {
        Expect(UnityEngine.Mathf.Max(float.NaN,0f)==0f,"exact Mathf.Max drops earlier NaN");
        Expect(float.IsNaN(UnityEngine.Mathf.Max(0f,float.NaN)),"exact Mathf.Max retains later NaN");
        var identity=UnityEngine.Matrix4x4.identity;
        var good=Observe(Box(),identity,new UnityEngine.Vector3(.5f,-.5f,.75f));
        AarisSkinBoundsQA.Require(good);
        Expect(good.vertices==1 && good.outsideVertices==0 && good.maximumEscapeMetres==0,"finite interior control");
        var tolerated=Observe(Box(),identity,new UnityEngine.Vector3(1.004f,0,0));
        AarisSkinBoundsQA.Require(tolerated);
        Expect(tolerated.outsideVertices==0 && tolerated.maximumEscapeMetres>.0039f,"original five-millimetre tolerance retained");
        var escaped=Observe(Box(),identity,new UnityEngine.Vector3(1.006f,0,0));
        try { AarisSkinBoundsQA.Require(escaped); Expect(false,"finite outside vertex silently accepted"); }
        catch(InvalidOperationException error)
        { Expect(error.Message.StartsWith("ACTUAL_SKIN_OUTSIDE_NATIVE_CULLING_BOUNDS "),"finite escape still rejected"); }
        for(int axis=0;axis<3;axis++)
        {
            foreach(float value in new[]{float.NaN,float.PositiveInfinity,float.NegativeInfinity})
            {
                var matrix=identity;
                // One invalid matrix row yields exactly one nonfinite WORLD
                // coordinate without IEEE 0*NaN spreading across the others.
                if(axis==0)matrix.m03=value;else if(axis==1)matrix.m13=value;else matrix.m23=value;
                Reject("world coordinate axis="+axis+" value="+value,Box(),matrix);
                var center=Box();Axis(ref center.center,axis,value);
                Reject("bounds center axis="+axis+" value="+value,center,identity);
                var extent=Box();Axis(ref extent.extents,axis,value);
                Reject("bounds extent axis="+axis+" value="+value,extent,identity);
            }
        }
        var overflow=Box();overflow.center.x=float.MaxValue;overflow.extents.x=float.MaxValue;
        Reject("finite components with overflowed maximum",overflow,identity);
        var finiteSize=Box();finiteSize.extents.x=float.MaxValue/4f;
        var finiteSizeReceipt=Observe(finiteSize,identity,new UnityEngine.Vector3(.5f,.5f,.5f));
        AarisSkinBoundsQA.Require(finiteSizeReceipt);
        Expect(finiteSizeReceipt.outsideVertices==0,"large finite exported size remains valid");
        var sizeOverflow=Box();sizeOverflow.extents.x=float.MaxValue*.75f;
        Reject("finite min/max with overflowed exported size",sizeOverflow,identity);
        var model=new UnityEngine.GameObject();var skin=Skin(Box());model.skins=new[]{skin};
        skin.sharedMesh.vertices.Add(new UnityEngine.Vector3(.5f,.5f,.5f));
        int destroyed=UnityEngine.Object.Destroyed;
        var measured=AarisSkinBoundsQA.MeasureAndRequire(model,"retained complete helper path");
        Expect(measured.vertices==1 && skin.bakeCalls==1 && skin.lastUseScale,
            "complete helper still calls BakeMesh with scale compensation");
        Expect(UnityEngine.Object.Destroyed==destroyed+1,"complete helper releases its temporary mesh");
        skin.bounds=overflow;destroyed=UnityEngine.Object.Destroyed;
        try { AarisSkinBoundsQA.MeasureAndRequire(model,"failed complete helper path"); Expect(false,"complete helper accepted nonfinite bounds"); }
        catch(InvalidOperationException error)
        { Expect(error.Message.StartsWith("NON_FINITE_SKIN_BOUNDS_MEASUREMENT "),"complete helper rejects invalid bounds"); }
        Expect(UnityEngine.Object.Destroyed==destroyed+1,"failed helper still releases temporary mesh");
        Console.WriteLine("ASSERTIONS="+assertions+" FAILURES="+failures);
        return failures==0?0:1;
    }
}
