using System;

internal struct Vector3
{
    internal float x, y, z;
    internal Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
    public static Vector3 operator *(Vector3 value, float scale) => new Vector3(value.x * scale, value.y * scale, value.z * scale);
}
internal struct Bounds
{
    internal Vector3 center, size;
    internal Bounds(Vector3 center, Vector3 size) { this.center = center; this.size = size; }
    internal Vector3 extents => size * .5f;
}
internal struct Matrix4x4
{
    internal float m00, m01, m02, m03, m10, m11, m12, m13, m20, m21, m22, m23;
    internal Vector3 MultiplyPoint3x4(Vector3 p) => new Vector3(
        m00 * p.x + m01 * p.y + m02 * p.z + m03,
        m10 * p.x + m11 * p.y + m12 * p.z + m13,
        m20 * p.x + m21 * p.y + m22 * p.z + m23);
}
internal static class Mathf { internal static float Abs(float value) => Math.Abs(value); }
internal static class Production
{
    /* PRODUCTION_TRANSFORM */
}
internal static class RivalSkinBoundsTests
{
    private static void Require(bool pass, string reason) { if (!pass) throw new Exception(reason); }
    private static float RandomValue(Random random) => (float)(random.NextDouble() * 4.0 - 2.0);
    private static bool Contains(Bounds box, Vector3 point, float tolerance = .0001f)
    {
        Vector3 extent = box.extents;
        return Math.Abs(point.x - box.center.x) <= extent.x + tolerance &&
            Math.Abs(point.y - box.center.y) <= extent.y + tolerance &&
            Math.Abs(point.z - box.center.z) <= extent.z + tolerance;
    }
    internal static void Main()
    {
        var random = new Random(6844);
        for (int sample = 0; sample < 10000; sample++)
        {
            var source = new Bounds(new Vector3(RandomValue(random), RandomValue(random), RandomValue(random)),
                new Vector3(Math.Abs(RandomValue(random)) + .01f, Math.Abs(RandomValue(random)) + .01f, Math.Abs(RandomValue(random)) + .01f));
            var matrix = new Matrix4x4 {
                m00 = RandomValue(random), m01 = RandomValue(random), m02 = RandomValue(random), m03 = RandomValue(random) * 500,
                m10 = RandomValue(random), m11 = RandomValue(random), m12 = RandomValue(random), m13 = RandomValue(random) * 500,
                m20 = RandomValue(random), m21 = RandomValue(random), m22 = RandomValue(random), m23 = RandomValue(random) * 500 };
            Bounds result = Production.TransformPoseBounds(source, matrix);
            Vector3 extent = source.extents;
            Vector3 min = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            Vector3 max = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 point = matrix.MultiplyPoint3x4(new Vector3(
                    source.center.x + ((corner & 1) == 0 ? -extent.x : extent.x),
                    source.center.y + ((corner & 2) == 0 ? -extent.y : extent.y),
                    source.center.z + ((corner & 4) == 0 ? -extent.z : extent.z)));
                Require(Contains(result, point, .0003f), "Transformed production box excluded a source corner");
                min.x = Math.Min(min.x, point.x); min.y = Math.Min(min.y, point.y); min.z = Math.Min(min.z, point.z);
                max.x = Math.Max(max.x, point.x); max.y = Math.Max(max.y, point.y); max.z = Math.Max(max.z, point.z);
            }
            Require(Math.Abs(result.size.x - (max.x - min.x)) < .0003f &&
                Math.Abs(result.size.y - (max.y - min.y)) < .0003f &&
                Math.Abs(result.size.z - (max.z - min.z)) < .0003f,
                "Transformed production box is not the tight eight-corner envelope");
        }
        var live = new Bounds(new Vector3(0, .84f, 0), new Vector3(1.65f, 1.78f, 1.9f));
        float cosine = (float)Math.Cos(87 * Math.PI / 180), sine = (float)Math.Sin(87 * Math.PI / 180);
        var roll = new Matrix4x4 { m00 = cosine, m01 = -sine, m03 = -.35f + sine * .82f,
            m10 = sine, m11 = cosine, m13 = .25f - cosine * .82f, m22 = 1f };
        Vector3 fallenHead = roll.MultiplyPoint3x4(new Vector3(0, 1.68f, 0));
        Require(!Contains(live, fallenHead), "Counterexample did not reproduce original corpse culling gap");
        Bounds corpse = Production.TransformPoseBounds(live, roll);
        Require(Contains(corpse, fallenHead) && corpse.size.x < 2f,
            "Real shoulder-roll geometry requires a following, bounded envelope");
        for (int i = 0; i < 1000; i++) corpse = Production.TransformPoseBounds(live, roll);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100000; i++) corpse = Production.TransformPoseBounds(live, roll);
        Require(GC.GetAllocatedBytesForCurrentThread() - before == 0, "Pose bounds arithmetic allocated managed memory");
        Require(Contains(corpse, fallenHead), "Final allocation-loop result changed");
        Console.WriteLine("AARIS_RIVAL_SKIN_BOUNDS_PASS: 10000 independent corner oracles, real death counterexample, 100000 zero-byte transforms");
    }
}
