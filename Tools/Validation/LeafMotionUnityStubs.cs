// Minimal arithmetic/material test doubles. This is not a Unity API substitute
// for product compilation; it lets the production flight source run in Mono.
using System;
using System.Collections.Generic;

namespace UnityEngine
{
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public static Vector3 zero => new Vector3(0, 0, 0);
        public static Vector3 up => new Vector3(0, 1, 0);
        public static Vector3 right => new Vector3(1, 0, 0);
        public static Vector3 forward => new Vector3(0, 0, 1);
        public float sqrMagnitude => x * x + y * y + z * z;
        public float magnitude => (float)Math.Sqrt(sqrMagnitude);
        public void Normalize() { float length = magnitude; if (length > 0) { x /= length; y /= length; z /= length; } }
        public static float Distance(Vector3 a, Vector3 b) => (a - b).magnitude;
        public static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;
        public static Vector3 Cross(Vector3 a, Vector3 b) => new Vector3(a.y * b.z - a.z * b.y,
            a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);
        public float this[int index] { get { return index == 0 ? x : index == 1 ? y : z; } }
        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3 operator *(Vector3 a, float b) => new Vector3(a.x * b, a.y * b, a.z * b);
        public static Vector3 operator /(Vector3 a, float b) => new Vector3(a.x / b, a.y / b, a.z / b);
    }

    public struct Vector4
    {
        public float x, y, z, w;
        public Vector4(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
        public static Vector4 zero => new Vector4(0, 0, 0, 0);
    }

    public sealed class TextAsset
    {
        public readonly byte[] bytes;
        public TextAsset(byte[] data) { bytes = data; }
    }

    public static class Mathf
    {
        public static int FloorToInt(float x) => (int)Math.Floor(x);
        public static int Max(int a, int b) => Math.Max(a, b);
        public static float Min(float a, float b) => Math.Min(a, b);
        public static int Min(int a, int b) => Math.Min(a, b);
        public static float Max(float a, float b) => Math.Max(a, b);
        public static float Abs(float x) => Math.Abs(x);
        public static float Sqrt(float x) => (float)Math.Sqrt(x);
        public static float Floor(float x) => (float)Math.Floor(x);
        public static float Clamp(float x, float lo, float hi) => Max(lo, Min(hi, x));
        public static float Clamp01(float x) => Clamp(x, 0, 1);
        public static float Sin(float x) => (float)Math.Sin(x);
        public static float Cos(float x) => (float)Math.Cos(x);
        public static float Exp(float x) => (float)Math.Exp(x);
    }

    public struct Bounds
    {
        public Vector3 min, max;
        public Bounds(Vector3 center, Vector3 size) { min = center - size * 0.5f; max = center + size * 0.5f; }
        public void Encapsulate(Vector3 p)
        {
            min = new Vector3(Math.Min(min.x, p.x), Math.Min(min.y, p.y), Math.Min(min.z, p.z));
            max = new Vector3(Math.Max(max.x, p.x), Math.Max(max.y, p.y), Math.Max(max.z, p.z));
        }
        public void Expand(Vector3 amount) { min = min - amount * 0.5f; max = max + amount * 0.5f; }
        public bool Contains(Vector3 p) => p.x >= min.x && p.y >= min.y && p.z >= min.z &&
            p.x <= max.x && p.y <= max.y && p.z <= max.z;
    }

    public static class Shader
    {
        private static readonly Dictionary<string, int> ids = new Dictionary<string, int>();
        public static readonly Dictionary<int, Vector4[]> globals = new Dictionary<int, Vector4[]>();
        public static readonly Dictionary<int, int> integers = new Dictionary<int, int>();
        private static readonly Dictionary<int, Vector4> vectors = new Dictionary<int, Vector4>();
        public static void SetGlobalVector(int id, Vector4 value) => vectors[id] = value;
        public static Vector4 GetGlobalVector(int id) => vectors.TryGetValue(id, out Vector4 value) ? value : Vector4.zero;
        public static void SetGlobalInt(int id, int value) => integers[id] = value;
        public static void SetGlobalVectorArray(int id, Vector4[] value) => globals[id] = (Vector4[])value.Clone();
        public static int PropertyToID(string name)
        {
            if (!ids.TryGetValue(name, out int result)) { result = ids.Count + 1; ids[name] = result; }
            return result;
        }
    }

    public class Material
    {
        public readonly Dictionary<int, Vector4[]> arrays = new Dictionary<int, Vector4[]>();
        public int uploads;
        public void SetVectorArray(int id, Vector4[] values) { arrays[id] = (Vector4[])values.Clone(); uploads++; }
    }

    public class Object { }
    public sealed class Transform
    {
        public Vector3 position;
        public Vector3 forward = Vector3.forward;
    }
    public sealed class GameObject { public bool activeInHierarchy = true; }
    public sealed class WindZone
    {
        public readonly GameObject gameObject = new GameObject();
        public readonly Transform transform = new Transform();
        public float windMain;
    }
    public enum RuntimeInitializeLoadType { SubsystemRegistration }
    public sealed class RuntimeInitializeOnLoadMethodAttribute : Attribute
    {
        public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType loadType) { }
    }
    public sealed class Camera
    {
        public static Camera main;
        public readonly Transform transform = new Transform();
    }
    public static class Time { public static double timeAsDouble; }
}

namespace Aaris.MapReview
{
    internal static class AarisAudioDirector
    {
        internal static int ExplosionCount;
        internal static UnityEngine.Vector3 ExplosionPosition;

        internal static int VehicleCount;
        internal static UnityEngine.Vector3 VehiclePosition;

        internal static void VehicleExplosion(UnityEngine.Vector3 position)
        {
            VehicleCount++;
            VehiclePosition = position;
        }

        internal static void GrenadeExplosion(UnityEngine.Vector3 position)
        {
            ExplosionCount++;
            ExplosionPosition = position;
        }
    }

    internal static class AarisFallingLeaves
    {
        internal static int ExplosionCount;
        internal static UnityEngine.Vector3 ExplosionPosition;
        internal static float ExplosionRadius;

        internal static void Explosion(UnityEngine.Vector3 position, float radius, int count)
        {
            ExplosionCount++;
            ExplosionPosition = position;
            ExplosionRadius = radius;
        }
    }
}
