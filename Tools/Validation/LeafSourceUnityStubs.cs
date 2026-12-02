// Only the small value APIs used by the production binary reader. This is
// a parser/query test host, not a substitute for Unity mesh/import validation.
using System;
namespace UnityEngine
{
    public sealed class TextAsset
    {
        private readonly byte[] value;
        public TextAsset(byte[] value) { this.value = (byte[])value.Clone(); }
        public byte[] bytes => (byte[])value.Clone();
    }
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public float sqrMagnitude => x * x + y * y + z * z;
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
    }
    public struct Vector4
    {
        public float x, y, z, w;
        public Vector4(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
    }
    public static class Mathf
    {
        public static int FloorToInt(float x) => (int)Math.Floor(x);
        public static float Abs(float x) => Math.Abs(x);
        public static int Max(int a, int b) => Math.Max(a, b);
        public static int Min(int a, int b) => Math.Min(a, b);
    }
}
