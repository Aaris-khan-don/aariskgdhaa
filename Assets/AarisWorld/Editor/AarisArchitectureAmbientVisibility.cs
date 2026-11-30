#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Offline structural visibility. Only visual Color.a is written; no scene,
    /// collider, material, normal, UV, topology or runtime behaviour is modified.
    /// </summary>
    public static class AarisArchitectureAmbientVisibility
    {
        public const string Revision = "structural-ambient-v1-32rays";
        public const int DirectionCount = 32;
        public const float MinimumAlpha = .25f;
        public const float BiasMetres = .0075f;
        const int MaximumTriangles = 1200, MaximumVertices = 40000;
        const float PositionGrid = 10000f, NormalGrid = 100000f;

        [Serializable] public sealed class Statistics
        {
            public string revision = Revision, invariantFingerprint, alphaFingerprint;
            public int vertices, uniqueSamples, reusedSamples, occluderTriangles, bvhNodes, rays, blockedRays;
            public long boundsTests, triangleTests;
            public float minimumAlpha = 1, maximumAlpha;
            public double elapsedMilliseconds;
            public bool geometryAndRgbUnchanged;
        }

        internal readonly struct SampleKey : IEquatable<SampleKey>
        {
            readonly int x, y, z, nx, ny, nz;
            internal SampleKey(Vector3 position, Vector3 normal)
            {
                x = Mathf.RoundToInt(position.x * PositionGrid); y = Mathf.RoundToInt(position.y * PositionGrid);
                z = Mathf.RoundToInt(position.z * PositionGrid);
                normal.Normalize();
                nx = Mathf.RoundToInt(normal.x * NormalGrid); ny = Mathf.RoundToInt(normal.y * NormalGrid);
                nz = Mathf.RoundToInt(normal.z * NormalGrid);
            }
            internal Vector3 Position => new Vector3(x, y, z) / PositionGrid;
            internal Vector3 Normal => new Vector3(nx, ny, nz).normalized;
            public bool Equals(SampleKey other) => x == other.x && y == other.y && z == other.z &&
                nx == other.nx && ny == other.ny && nz == other.nz;
            public override bool Equals(object other) => other is SampleKey key && Equals(key);
            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = 17;
                    hash = hash * 31 + x; hash = hash * 31 + y; hash = hash * 31 + z;
                    hash = hash * 31 + nx; hash = hash * 31 + ny; return hash * 31 + nz;
                }
            }
        }

        struct Triangle
        {
            internal Vector3 a, edge1, edge2, min, max, centroid;
        }
        struct Node
        {
            internal Vector3 min, max;
            internal int left, right, start, count;
        }

        // A private deterministic CPU query, independent of PhysX global flags,
        // active scenes, camera position, frames and the current graphics device.
        internal sealed class Occluder
        {
            readonly Triangle[] triangles;
            readonly int[] order, stack = new int[64];
            readonly Node[] nodes;
            readonly IComparer<int>[] comparers;
            int nodeCount;
            internal long BoundsTests { get; private set; }
            internal long TriangleTests { get; private set; }
            internal int TriangleCount => triangles.Length;
            internal int NodeCount => nodeCount;
            internal float MaximumDistance { get; }

            sealed class CentroidComparer : IComparer<int>
            {
                readonly Triangle[] values; readonly int axis;
                internal CentroidComparer(Triangle[] values, int axis) { this.values = values; this.axis = axis; }
                public int Compare(int a, int b)
                {
                    int result = values[a].centroid[axis].CompareTo(values[b].centroid[axis]);
                    return result == 0 ? a.CompareTo(b) : result;
                }
            }

            internal Occluder(Mesh mesh, Vector3 localOrigin, float physicalScale)
            {
                Check(mesh != null && mesh.isReadable, "Canonical LOD2 mesh must be readable");
                Vector3[] vertices = mesh.vertices;
                var indices = new List<int>(); var part = new List<int>();
                for (int submesh = 0; submesh < mesh.subMeshCount; submesh++)
                {
                    Check(mesh.GetTopology(submesh) == MeshTopology.Triangles, "Canonical topology must be triangles");
                    part.Clear(); mesh.GetTriangles(part, submesh, true); indices.AddRange(part);
                }
                Check(indices.Count > 0 && indices.Count % 3 == 0 && indices.Count / 3 <= MaximumTriangles,
                    "Canonical structural triangle budget exceeded");
                triangles = new Triangle[indices.Count / 3]; order = new int[triangles.Length];
                nodes = new Node[triangles.Length * 2];
                for (int i = 0; i < triangles.Length; i++)
                {
                    int ia = indices[i * 3], ib = indices[i * 3 + 1], ic = indices[i * 3 + 2];
                    Check((uint)ia < vertices.Length && (uint)ib < vertices.Length && (uint)ic < vertices.Length,
                        "Canonical index outside vertex array");
                    Vector3 a = (vertices[ia] - localOrigin) * physicalScale;
                    Vector3 b = (vertices[ib] - localOrigin) * physicalScale;
                    Vector3 c = (vertices[ic] - localOrigin) * physicalScale;
                    Check(Finite(a) && Finite(b) && Finite(c) &&
                        Vector3.Cross(b - a, c - a).sqrMagnitude > 1e-12f, "Invalid canonical triangle");
                    triangles[i] = new Triangle { a = a, edge1 = b - a, edge2 = c - a,
                        min = Vector3.Min(a, Vector3.Min(b, c)), max = Vector3.Max(a, Vector3.Max(b, c)),
                        centroid = (a + b + c) / 3f };
                    order[i] = i;
                }
                comparers = new IComparer<int>[] { new CentroidComparer(triangles, 0),
                    new CentroidComparer(triangles, 1), new CentroidComparer(triangles, 2) };
                Build(0, triangles.Length, 0);
                MaximumDistance = (nodes[0].max - nodes[0].min).magnitude + BiasMetres * 4;
                Check(Finite(MaximumDistance) && MaximumDistance > 0 && MaximumDistance <= 150f,
                    "Canonical physical bounds exceed one-house budget");
            }

            int Build(int start, int count, int depth)
            {
                Check(depth < 48 && nodeCount < nodes.Length, "BVH depth/node budget exceeded");
                int index = nodeCount++;
                Triangle first = triangles[order[start]];
                Vector3 min = first.min, max = first.max, low = first.centroid, high = low;
                for (int i = start + 1; i < start + count; i++)
                {
                    Triangle value = triangles[order[i]];
                    min = Vector3.Min(min, value.min); max = Vector3.Max(max, value.max);
                    low = Vector3.Min(low, value.centroid); high = Vector3.Max(high, value.centroid);
                }
                var node = new Node { min = min, max = max, start = start, count = count, left = -1, right = -1 };
                if (count > 8)
                {
                    Vector3 extent = high - low;
                    int axis = extent.y > extent.x ? 1 : 0;
                    if (extent.z > extent[axis]) axis = 2;
                    Array.Sort(order, start, count, comparers[axis]);
                    int half = count / 2;
                    node.left = Build(start, half, depth + 1);
                    node.right = Build(start + half, count - half, depth + 1);
                    node.count = 0;
                }
                nodes[index] = node;
                return index;
            }

            internal bool Occluded(Vector3 origin, Vector3 direction, float maximumDistance)
            {
                ValidateRay(origin, direction, maximumDistance);
                int pending = 0; stack[pending++] = 0;
                while (pending > 0)
                {
                    Node node = nodes[stack[--pending]]; BoundsTests++;
                    if (!RayBounds(origin, direction, maximumDistance, node.min, node.max)) continue;
                    if (node.count > 0)
                    {
                        for (int i = node.start; i < node.start + node.count; i++)
                        {
                            TriangleTests++;
                            if (RayTriangle(origin, direction, maximumDistance, triangles[order[i]])) return true;
                        }
                    }
                    else
                    {
                        Check(pending + 2 <= stack.Length, "BVH query stack exhausted");
                        stack[pending++] = node.right; stack[pending++] = node.left;
                    }
                }
                return false;
            }

            internal bool BruteForce(Vector3 origin, Vector3 direction, float maximumDistance)
            {
                ValidateRay(origin, direction, maximumDistance);
                foreach (Triangle triangle in triangles)
                    if (RayTriangle(origin, direction, maximumDistance, triangle)) return true;
                return false;
            }

            internal float Visibility(Vector3 point, Vector3 normal, out int blocked)
            {
                Check(Finite(point) && Finite(normal) && normal.sqrMagnitude > .99f && normal.sqrMagnitude < 1.01f,
                    "Visibility sample requires a finite unit normal");
                Vector3 reference = Mathf.Abs(normal.y) < .9f ? Vector3.up : Vector3.right;
                Vector3 tangent = Vector3.Cross(reference, normal).normalized;
                Vector3 bitangent = Vector3.Cross(normal, tangent);
                Vector3 origin = point + normal * BiasMetres;
                blocked = 0;
                for (int i = 0; i < DirectionCount; i++)
                {
                    Vector3 sample = Directions[i];
                    Vector3 direction = tangent * sample.x + bitangent * sample.y + normal * sample.z;
                    if (Occluded(origin, direction, MaximumDistance)) blocked++;
                }
                return (DirectionCount - blocked) / (float)DirectionCount;
            }

            static void ValidateRay(Vector3 origin, Vector3 direction, float distance)
            {
                Check(Finite(origin) && Finite(direction) && direction.sqrMagnitude > 1e-10f &&
                    Finite(distance) && distance > 0 && distance <= 200, "Invalid bounded visibility ray");
            }
            static bool RayBounds(Vector3 origin, Vector3 direction, float distance, Vector3 min, Vector3 max)
            {
                float near = 0, far = distance;
                for (int axis = 0; axis < 3; axis++)
                {
                    float d = direction[axis], o = origin[axis];
                    float a = min[axis] - .00001f, b = max[axis] + .00001f;
                    if (Mathf.Abs(d) < 1e-8f) { if (o < a || o > b) return false; continue; }
                    float x = (a - o) / d, y = (b - o) / d;
                    if (x > y) { float swap = x; x = y; y = swap; }
                    near = Mathf.Max(near, x); far = Mathf.Min(far, y);
                    if (near > far) return false;
                }
                return far >= 0;
            }
            static bool RayTriangle(Vector3 origin, Vector3 direction, float distance, Triangle triangle)
            {
                // Two-sided visibility: a decorative gable also blocks ambient
                // from its reverse face. This creates no physical/ballistic cover.
                Vector3 cross = Vector3.Cross(direction, triangle.edge2);
                float determinant = Vector3.Dot(triangle.edge1, cross);
                if (Mathf.Abs(determinant) < 1e-9f) return false;
                float inverse = 1f / determinant;
                Vector3 relative = origin - triangle.a;
                float u = Vector3.Dot(relative, cross) * inverse;
                if (u < -.000001f || u > 1.000001f) return false;
                Vector3 q = Vector3.Cross(relative, triangle.edge1);
                float v = Vector3.Dot(direction, q) * inverse;
                if (v < -.000001f || u + v > 1.000001f) return false;
                float t = Vector3.Dot(triangle.edge2, q) * inverse;
                return t > .00001f && t <= distance;
            }
        }

        sealed class Input
        {
            internal Mesh mesh;
            internal Vector3[] positions, normals;
            internal Color[] before, after;
            internal string fingerprint;
        }

        public static Statistics Bake(Mesh[] levels, Vector3 localOrigin, float physicalScale)
        {
            var watch = Stopwatch.StartNew();
            Check(levels != null && levels.Length == 3 && Finite(localOrigin) && Finite(physicalScale) &&
                physicalScale > 0 && physicalScale <= 100, "Invalid ambient bake inputs");
            var inputs = new Input[3]; var identities = new HashSet<Mesh>();
            var stats = new Statistics();
            for (int i = 0; i < levels.Length; i++)
            {
                Mesh mesh = levels[i];
                Check(mesh != null && mesh.isReadable && !AssetDatabase.Contains(mesh) && identities.Add(mesh),
                    "Ambient bake accepts three distinct temporary generated visual meshes only");
                var input = new Input { mesh = mesh, positions = mesh.vertices, normals = mesh.normals,
                    before = mesh.colors, fingerprint = Fingerprint(mesh, false) };
                Check(input.positions.Length > 0 && input.normals.Length == input.positions.Length &&
                    input.before.Length == input.positions.Length, "Visual normal/color array mismatch");
                input.after = (Color[])input.before.Clone(); inputs[i] = input;
                stats.vertices += input.positions.Length;
            }
            Check(stats.vertices <= MaximumVertices, "Ambient vertex budget exceeded");
            var tree = new Occluder(levels[2], localOrigin, physicalScale);
            stats.occluderTriangles = tree.TriangleCount; stats.bvhNodes = tree.NodeCount;
            var cache = new Dictionary<SampleKey, float>(stats.vertices);
            foreach (Input input in inputs)
                for (int i = 0; i < input.positions.Length; i++)
                {
                    Vector3 point = (input.positions[i] - localOrigin) * physicalScale, normal = input.normals[i];
                    Check(Finite(point) && Finite(normal) && point.sqrMagnitude < 22500 && normal.sqrMagnitude > 1e-8f,
                        "Invalid physical visibility sample");
                    Color color = input.before[i];
                    Check(Finite(color.r) && Finite(color.g) && Finite(color.b) && Finite(color.a), "Nonfinite visual color");
                    var key = new SampleKey(point, normal);
                    if (!cache.TryGetValue(key, out float alpha))
                    {
                        float visible = tree.Visibility(key.Position, key.Normal, out int blocked);
                        alpha = MinimumAlpha + (1f - MinimumAlpha) * visible;
                        Check(Finite(alpha) && alpha >= MinimumAlpha && alpha <= 1, "Invalid ambient visibility result");
                        cache.Add(key, alpha); stats.uniqueSamples++; stats.rays += DirectionCount; stats.blockedRays += blocked;
                    }
                    else stats.reusedSamples++;
                    color.a = alpha; input.after[i] = color;
                    stats.minimumAlpha = Mathf.Min(stats.minimumAlpha, alpha); stats.maximumAlpha = Mathf.Max(stats.maximumAlpha, alpha);
                }
            // Compute everything before the first mesh write. Roll back colors
            // if an unexpected Unity channel/layout change invalidates the proof.
            try
            {
                foreach (Input input in inputs) input.mesh.SetColors(input.after);
                foreach (Input input in inputs)
                    Check(Fingerprint(input.mesh, false) == input.fingerprint, "Ambient bake changed geometry/RGB/vertex layout");
            }
            catch
            {
                foreach (Input input in inputs) if (input.mesh != null) input.mesh.SetColors(input.before);
                throw;
            }
            stats.geometryAndRgbUnchanged = true;
            stats.invariantFingerprint = JoinFingerprints(inputs[0].fingerprint, inputs[1].fingerprint, inputs[2].fingerprint);
            stats.alphaFingerprint = JoinFingerprints(Fingerprint(levels[0], true), Fingerprint(levels[1], true), Fingerprint(levels[2], true));
            stats.boundsTests = tree.BoundsTests; stats.triangleTests = tree.TriangleTests;
            stats.elapsedMilliseconds = watch.Elapsed.TotalMilliseconds;
            return stats;
        }

        internal static string Fingerprint(Mesh mesh, bool includeAlpha)
        {
            Check(mesh != null && mesh.isReadable, "Fingerprint needs a readable mesh");
            using (var bytes = new MemoryStream())
            using (var writer = new BinaryWriter(bytes))
            {
                writer.Write(mesh.vertexCount); writer.Write((int)mesh.indexFormat); writer.Write(mesh.subMeshCount);
                Vector(writer, mesh.bounds.center); Vector(writer, mesh.bounds.size);
                var attributes = mesh.GetVertexAttributes(); writer.Write(attributes.Length);
                foreach (var attribute in attributes)
                { writer.Write((int)attribute.attribute); writer.Write((int)attribute.format); writer.Write(attribute.dimension); writer.Write(attribute.stream); }
                foreach (Vector3 p in mesh.vertices) Vector(writer, p);
                foreach (Vector3 n in mesh.normals) Vector(writer, n);
                foreach (Vector4 t in mesh.tangents) { Vector(writer, new Vector3(t.x, t.y, t.z)); writer.Write(t.w); }
                var uv = new List<Vector4>();
                for (int channel = 0; channel < 8; channel++)
                {
                    uv.Clear(); mesh.GetUVs(channel, uv); writer.Write(uv.Count);
                    foreach (Vector4 value in uv) { Vector(writer, new Vector3(value.x, value.y, value.z)); writer.Write(value.w); }
                }
                foreach (Color color in mesh.colors)
                { writer.Write(color.r); writer.Write(color.g); writer.Write(color.b); if (includeAlpha) writer.Write(color.a); }
                for (int submesh = 0; submesh < mesh.subMeshCount; submesh++)
                {
                    writer.Write((int)mesh.GetTopology(submesh)); writer.Write(mesh.GetBaseVertex(submesh));
                    int[] indices = mesh.GetIndices(submesh, false); writer.Write(indices.Length);
                    foreach (int index in indices) writer.Write(index);
                }
                writer.Flush();
                using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(bytes.ToArray()));
            }
        }
        static void Vector(BinaryWriter writer, Vector3 value) { writer.Write(value.x); writer.Write(value.y); writer.Write(value.z); }
        static string JoinFingerprints(string a, string b, string c)
        {
            using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(a + "\n" + b + "\n" + c)));
        }
        static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
        static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

        // Fixed Hammersley cosine-hemisphere sequence: disk radius sqrt((i+.5)/32),
        // azimuth 2*pi*radicalInverseBase2(i), height sqrt(1-radius^2).
        // Initialized once with no global Random state; every bake uses the same
        // sequence and the same stable normal-aligned basis.
        static readonly Vector3[] Directions = CreateDirections();
        static Vector3[] CreateDirections()
        {
            var result = new Vector3[DirectionCount];
            for (uint i = 0; i < DirectionCount; i++)
            {
                uint bits = i;
                bits = (bits << 16) | (bits >> 16);
                bits = ((bits & 0x55555555u) << 1) | ((bits & 0xAAAAAAAAu) >> 1);
                bits = ((bits & 0x33333333u) << 2) | ((bits & 0xCCCCCCCCu) >> 2);
                bits = ((bits & 0x0F0F0F0Fu) << 4) | ((bits & 0xF0F0F0F0u) >> 4);
                bits = ((bits & 0x00FF00FFu) << 8) | ((bits & 0xFF00FF00u) >> 8);
                double u = (i + .5) / DirectionCount, phi = 2 * Math.PI * bits * (1.0 / 4294967296.0);
                result[i] = new Vector3((float)(Math.Sqrt(u) * Math.Cos(phi)),
                    (float)(Math.Sqrt(u) * Math.Sin(phi)), (float)Math.Sqrt(1 - u));
            }
            return result;
        }
    }
}
#endif
