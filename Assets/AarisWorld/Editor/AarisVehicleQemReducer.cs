#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityMeshSimplifier;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>Editor-only component-wise QEM and independent geometric readback validation.</summary>
    public static class AarisVehicleQemReducer
    {
        public sealed class Choice
        {
            public Mesh mesh;
            public string decision;
            public float sampledSurfaceDeviation;
            public int reducedComponents, retainedComponents, inheritedDegenerateTriangles;
        }
        [Serializable] public sealed class Shape
        {
            public int components, boundaryCurves, branchBoundaryVertices, nonManifoldEdges, triangles, inheritedDegenerateTriangles;
            public int[] euler;
        }
        sealed class Data
        {
            internal Vector3[] p, n;
            internal Vector4[] t;
            internal Color[] c;
            internal bool color32;
            internal Vector4[][] uv = new Vector4[8][];
            internal int[] uvDimensions = new int[8];
            internal int[][] triangles;
            internal Bounds bounds;
        }
        sealed class Part
        {
            internal int submesh;
            internal bool inheritedDegenerate;
            internal List<int> indices = new List<int>();
        }
        sealed class Union
        {
            readonly int[] p;
            internal Union(int count) { p = new int[count]; for (int i = 0; i < count; i++) p[i] = i; }
            internal int Find(int i) { while (p[i] != i) { p[i] = p[p[i]]; i = p[i]; } return i; }
            internal void Join(int a, int b) { a = Find(a); b = Find(b); if (a != b) p[Math.Max(a, b)] = Math.Min(a, b); }
        }
        readonly struct Edge : IEquatable<Edge>
        {
            internal readonly int a, b;
            internal Edge(int x, int y) { a = Math.Min(x, y); b = Math.Max(x, y); }
            public bool Equals(Edge other) => a == other.a && b == other.b;
            public override bool Equals(object value) => value is Edge other && Equals(other);
            public override int GetHashCode() => unchecked(a * 397 ^ b);
        }
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        static bool Finite(Vector3 v) => Finite(v.x) && Finite(v.y) && Finite(v.z);
        static bool Finite(Vector4 v) => Finite(v.x) && Finite(v.y) && Finite(v.z) && Finite(v.w);
        static int TriangleCount(Data data) { int count = 0; foreach (int[] indices in data.triangles) count += indices.Length / 3; return count; }

        static Data Read(Mesh mesh, bool allowInheritedDegenerates = false)
        {
            Need(mesh != null && mesh.vertexCount > 0 && mesh.blendShapeCount == 0, "Rigid nonempty mesh required");
            var value = new Data { bounds = mesh.bounds, triangles = new int[mesh.subMeshCount][] };
            using (Mesh.MeshDataArray snapshot = MeshUtility.AcquireReadOnlyMeshData(mesh))
            {
                Mesh.MeshData data = snapshot[0];
                Need(!data.HasVertexAttribute(VertexAttribute.BlendIndices) && !data.HasVertexAttribute(VertexAttribute.BlendWeight), "Skinned geometry is excluded");
                using (var values = new NativeArray<Vector3>(mesh.vertexCount, Allocator.Temp))
                {
                    data.GetVertices(values); value.p = values.ToArray();
                    Need(data.HasVertexAttribute(VertexAttribute.Normal), "Authored normals missing"); data.GetNormals(values); value.n = values.ToArray();
                }
                if (data.HasVertexAttribute(VertexAttribute.Tangent))
                    using (var values = new NativeArray<Vector4>(mesh.vertexCount, Allocator.Temp)) { data.GetTangents(values); value.t = values.ToArray(); }
                if (data.HasVertexAttribute(VertexAttribute.Color))
                    using (var values = new NativeArray<Color>(mesh.vertexCount, Allocator.Temp))
                    { data.GetColors(values); value.c = values.ToArray(); value.color32 = data.GetVertexAttributeFormat(VertexAttribute.Color) == VertexAttributeFormat.UNorm8; }
                for (int uv = 0; uv < 8; uv++)
                {
                    VertexAttribute attribute = (VertexAttribute)((int)VertexAttribute.TexCoord0 + uv);
                    if (!data.HasVertexAttribute(attribute)) continue;
                    value.uvDimensions[uv] = data.GetVertexAttributeDimension(attribute);
                    Need(value.uvDimensions[uv] >= 2 && value.uvDimensions[uv] <= 4, "Unsupported UV dimension");
                    using (var values = new NativeArray<Vector4>(mesh.vertexCount, Allocator.Temp)) { data.GetUVs(uv, values); value.uv[uv] = values.ToArray(); }
                }
                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                {
                    Need(mesh.GetTopology(sub) == MeshTopology.Triangles, "Only triangle surfaces are supported");
                    using (var values = new NativeArray<int>(data.GetSubMesh(sub).indexCount, Allocator.Temp))
                    { data.GetIndices(values, sub, true); value.triangles[sub] = values.ToArray(); }
                }
            }
            ValidateAttributes(value, allowInheritedDegenerates); return value;
        }
        static bool Degenerate(Data data, int a, int b, int c) => a == b || b == c || c == a ||
            Vector3.Cross(data.p[b] - data.p[a], data.p[c] - data.p[a]).sqrMagnitude <= 1e-20f;
        static int DegenerateCount(Data data)
        {
            int count = 0;
            foreach (int[] indices in data.triangles) for (int i = 0; i < indices.Length; i += 3)
                if (Degenerate(data, indices[i], indices[i + 1], indices[i + 2])) count++;
            return count;
        }
        public static int InheritedDegenerateTriangleCount(Mesh mesh) => DegenerateCount(Read(mesh, true));
        static void ValidateAttributes(Data data, bool allowInheritedDegenerates = false)
        {
            for (int i = 0; i < data.p.Length; i++)
            {
                Need(Finite(data.p[i]) && Finite(data.n[i]) && data.n[i].sqrMagnitude > .01f, "Invalid position/normal");
                if (data.t != null) Need(Finite(data.t[i]) && ((Vector3)data.t[i]).sqrMagnitude > .01f && Mathf.Abs(data.t[i].w) > .5f, "Invalid tangent or handedness");
                if (data.c != null) Need(Finite((Vector4)data.c[i]), "Invalid vertex colour");
                for (int uv = 0; uv < 8; uv++) if (data.uv[uv] != null) Need(Finite(data.uv[uv][i]), "Invalid UV");
            }
            foreach (int[] indices in data.triangles)
            {
                Need(indices.Length % 3 == 0, "Incomplete triangle");
                for (int i = 0; i < indices.Length; i += 3)
                {
                    int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                    Need(a >= 0 && b >= 0 && c >= 0 && a < data.p.Length && b < data.p.Length && c < data.p.Length, "Invalid index");
                    Need(allowInheritedDegenerates || !Degenerate(data, a, b, c), "Degenerate geometric triangle");
                }
            }
        }
        readonly struct DegenerateFace
        {
            internal readonly int sub, a, b, c;
            internal DegenerateFace(int submesh, int x, int y, int z) { sub = submesh; a = x; b = y; c = z; }
        }
        static List<DegenerateFace> DegenerateFaces(Data data)
        {
            var faces = new List<DegenerateFace>();
            for (int sub = 0; sub < data.triangles.Length; sub++)
            {
                int[] indices = data.triangles[sub];
                for (int i = 0; i < indices.Length; i += 3)
                    if (Degenerate(data, indices[i], indices[i + 1], indices[i + 2]))
                        faces.Add(new DegenerateFace(sub, indices[i], indices[i + 1], indices[i + 2]));
            }
            return faces;
        }
        static bool SameCorner(Data source, int a, Data candidate, int b)
        {
            // Exact authored attributes, not Unity's approximate Vector == operator.
            if (!source.p[a].Equals(candidate.p[b]) || !source.n[a].Equals(candidate.n[b])) return false;
            if (source.t != null && !source.t[a].Equals(candidate.t[b])) return false;
            if (source.c != null && !source.c[a].Equals(candidate.c[b])) return false;
            for (int uv = 0; uv < 8; uv++) if (source.uv[uv] != null && !source.uv[uv][a].Equals(candidate.uv[uv][b])) return false;
            return true;
        }
        static bool SameFace(Data source, DegenerateFace a, Data candidate, DegenerateFace b)
        {
            if (a.sub != b.sub) return false;
            return (SameCorner(source, a.a, candidate, b.a) && SameCorner(source, a.b, candidate, b.b) && SameCorner(source, a.c, candidate, b.c)) ||
                (SameCorner(source, a.a, candidate, b.b) && SameCorner(source, a.b, candidate, b.c) && SameCorner(source, a.c, candidate, b.a)) ||
                (SameCorner(source, a.a, candidate, b.c) && SameCorner(source, a.b, candidate, b.a) && SameCorner(source, a.c, candidate, b.b));
        }
        static void ValidateInheritedDegenerates(Data source, Data candidate)
        {
            List<DegenerateFace> original = DegenerateFaces(source), retained = DegenerateFaces(candidate);
            Need(original.Count == retained.Count, "Inherited degenerate triangle count changed or new degenerates introduced");
            var matched = new bool[original.Count];
            foreach (DegenerateFace face in retained)
            {
                int found = -1;
                for (int i = 0; i < original.Count; i++) if (!matched[i] && SameFace(source, original[i], candidate, face)) { found = i; break; }
                Need(found >= 0, "Inherited degenerate triangle/material/attributes changed"); matched[found] = true;
            }
        }
        static int[] PositionIds(Data data, out int count)
        {
            // Exact coincident positions, matching QEM smart linking. No nearby panel weld.
            var positions = new Dictionary<Vector3, int>(); var ids = new int[data.p.Length];
            for (int i = 0; i < ids.Length; i++)
            {
                if (!positions.TryGetValue(data.p[i], out int id)) { id = positions.Count; positions.Add(data.p[i], id); }
                ids[i] = id;
            }
            count = positions.Count; return ids;
        }
        static void AddEdge(Dictionary<Edge, List<int>> edges, Edge edge, int face)
        {
            if (!edges.TryGetValue(edge, out var faces)) edges.Add(edge, faces = new List<int>(2)); faces.Add(face);
        }
        static List<Part> Parts(Data data, bool preserveCreases)
        {
            int[] positions = PositionIds(data, out _); var result = new List<Part>();
            for (int sub = 0; sub < data.triangles.Length; sub++)
            {
                int[] indices = data.triangles[sub]; var connected = new Union(indices.Length / 3);
                var edges = new Dictionary<Edge, List<int>>(); var normals = new Vector3[indices.Length / 3];
                var inherited = new bool[indices.Length / 3];
                for (int i = 0; i < indices.Length; i += 3)
                {
                    int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                    // Keep every inherited zero-area face in a separate, exact-copy
                    // part. It must neither poison QEM input nor disappear from output.
                    if (Degenerate(data, a, b, c)) { inherited[i / 3] = true; continue; }
                    normals[i / 3] = Vector3.Cross(data.p[b] - data.p[a], data.p[c] - data.p[a]).normalized;
                    AddEdge(edges, new Edge(positions[a], positions[b]), i / 3);
                    AddEdge(edges, new Edge(positions[b], positions[c]), i / 3);
                    AddEdge(edges, new Edge(positions[c], positions[a]), i / 3);
                }
                foreach (var edge in edges)
                {
                    if (edge.Value.Count != 2) continue;
                    int a = edge.Value[0], b = edge.Value[1];
                    if (preserveCreases && Vector3.Dot(normals[a], normals[b]) < .7660444f) continue;
                    connected.Join(a, b);
                }
                var groups = new Dictionary<int, Part>();
                for (int face = 0; face < indices.Length / 3; face++)
                {
                    int id = connected.Find(face);
                    if (!groups.TryGetValue(id, out var part)) { part = new Part { submesh = sub, inheritedDegenerate = inherited[face] }; groups.Add(id, part); result.Add(part); }
                    part.indices.Add(indices[face * 3]); part.indices.Add(indices[face * 3 + 1]); part.indices.Add(indices[face * 3 + 2]);
                }
            }
            return result;
        }
        static Data Extract(Data source, Part part)
        {
            var ids = new Dictionary<int, int>(); var original = new List<int>(); var triangles = new int[part.indices.Count];
            for (int i = 0; i < triangles.Length; i++)
            {
                int old = part.indices[i]; if (!ids.TryGetValue(old, out int id)) { id = original.Count; ids.Add(old, id); original.Add(old); } triangles[i] = id;
            }
            var data = new Data { p = new Vector3[original.Count], n = new Vector3[original.Count], triangles = new[] { triangles }, color32 = source.color32 };
            if (source.t != null) data.t = new Vector4[original.Count]; if (source.c != null) data.c = new Color[original.Count];
            for (int uv = 0; uv < 8; uv++) if (source.uv[uv] != null) { data.uv[uv] = new Vector4[original.Count]; data.uvDimensions[uv] = source.uvDimensions[uv]; }
            for (int i = 0; i < original.Count; i++)
            {
                int old = original[i]; data.p[i] = source.p[old]; data.n[i] = source.n[old];
                if (data.t != null) data.t[i] = source.t[old]; if (data.c != null) data.c[i] = source.c[old];
                for (int uv = 0; uv < 8; uv++) if (data.uv[uv] != null) data.uv[uv][i] = source.uv[uv][old];
                if (i == 0) data.bounds = new Bounds(data.p[i], Vector3.zero); else data.bounds.Encapsulate(data.p[i]);
            }
            return data;
        }
        static Mesh Write(Data data)
        {
            var mesh = new Mesh { indexFormat = data.p.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.vertices = data.p; mesh.normals = data.n; if (data.t != null) mesh.tangents = data.t;
            if (data.c != null)
            {
                if (data.color32) { var colors = new Color32[data.c.Length]; for (int i = 0; i < colors.Length; i++) colors[i] = data.c[i]; mesh.colors32 = colors; }
                else mesh.colors = data.c;
            }
            for (int uv = 0; uv < 8; uv++) if (data.uv[uv] != null)
            {
                if (data.uvDimensions[uv] == 2)
                { var values = new List<Vector2>(data.p.Length); foreach (Vector4 value in data.uv[uv]) values.Add(value); mesh.SetUVs(uv, values); }
                else if (data.uvDimensions[uv] == 3)
                { var values = new List<Vector3>(data.p.Length); foreach (Vector4 value in data.uv[uv]) values.Add(value); mesh.SetUVs(uv, values); }
                else mesh.SetUVs(uv, new List<Vector4>(data.uv[uv]));
            }
            mesh.subMeshCount = data.triangles.Length;
            for (int sub = 0; sub < data.triangles.Length; sub++) mesh.SetTriangles(data.triangles[sub], sub, false);
            mesh.bounds = data.bounds; return mesh;
        }
        static Shape Describe(Data data)
        {
            List<Part> parts = Parts(data, false); var result = new Shape { components = parts.Count, triangles = TriangleCount(data),
                inheritedDegenerateTriangles = DegenerateCount(data), euler = new int[parts.Count] };
            int[] ids = PositionIds(data, out int positions);
            for (int p = 0; p < parts.Count; p++)
            {
                var vertices = new HashSet<int>(); var edges = new Dictionary<Edge, int>();
                foreach (int index in parts[p].indices) vertices.Add(ids[index]);
                for (int i = 0; i < parts[p].indices.Count; i += 3)
                {
                    int a = ids[parts[p].indices[i]], b = ids[parts[p].indices[i + 1]], c = ids[parts[p].indices[i + 2]];
                    foreach (Edge edge in new[] { new Edge(a, b), new Edge(b, c), new Edge(c, a) })
                    { edges.TryGetValue(edge, out int n); edges[edge] = n + 1; }
                }
                var border = new Union(positions); var degrees = new Dictionary<int, int>();
                foreach (var edge in edges)
                {
                    if (edge.Value > 2) result.nonManifoldEdges++;
                    if (edge.Value != 1) continue;
                    border.Join(edge.Key.a, edge.Key.b);
                    degrees.TryGetValue(edge.Key.a, out int a); degrees[edge.Key.a] = a + 1;
                    degrees.TryGetValue(edge.Key.b, out int b); degrees[edge.Key.b] = b + 1;
                }
                var curves = new HashSet<int>();
                foreach (var vertex in degrees) { curves.Add(border.Find(vertex.Key)); if (vertex.Value != 2) result.branchBoundaryVertices++; }
                result.boundaryCurves += curves.Count;
                result.euler[p] = vertices.Count - edges.Count + parts[p].indices.Count / 3;
            }
            Array.Sort(result.euler); return result;
        }
        public static Shape Describe(Mesh mesh) => Describe(Read(mesh, true));
        public static bool SameShape(Shape a, Shape b)
        {
            if (a.components != b.components || a.boundaryCurves != b.boundaryCurves || a.branchBoundaryVertices != b.branchBoundaryVertices ||
                a.nonManifoldEdges != b.nonManifoldEdges || a.inheritedDegenerateTriangles != b.inheritedDegenerateTriangles) return false;
            for (int i = 0; i < a.euler.Length; i++) if (a.euler[i] != b.euler[i]) return false; return true;
        }

        // AABB tree for independent nearest-surface samples in both directions.
        sealed class Surface
        {
            sealed class Node { internal Bounds bounds; internal int start, count, left = -1, right = -1; }
            sealed class Order : IComparer<int>
            {
                readonly Vector3[] centers; readonly int axis;
                internal Order(Vector3[] centers, int axis) { this.centers = centers; this.axis = axis; }
                public int Compare(int a, int b) { int c = centers[a][axis].CompareTo(centers[b][axis]); return c != 0 ? c : a.CompareTo(b); }
            }
            readonly Vector3[] p; readonly int[] triangles, order; readonly Vector3[] centers;
            readonly List<Node> nodes = new List<Node>();
            internal Surface(Data data)
            {
                p = data.p; var all = new List<int>(); foreach (var indices in data.triangles) all.AddRange(indices); triangles = all.ToArray();
                order = new int[triangles.Length / 3]; centers = new Vector3[order.Length];
                for (int i = 0; i < order.Length; i++) { order[i] = i; centers[i] = (p[triangles[i * 3]] + p[triangles[i * 3 + 1]] + p[triangles[i * 3 + 2]]) / 3f; }
                Need(order.Length > 0, "Empty surface"); Build(0, order.Length);
            }
            int Build(int start, int count)
            {
                var node = new Node { start = start, count = count }; int index = nodes.Count; nodes.Add(node);
                bool has = false;
                for (int i = start; i < start + count; i++) for (int v = 0; v < 3; v++)
                { Vector3 point = p[triangles[order[i] * 3 + v]]; if (!has) { node.bounds = new Bounds(point, Vector3.zero); has = true; } else node.bounds.Encapsulate(point); }
                if (count <= 12) return index;
                Vector3 size = node.bounds.size; int axis = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;
                Array.Sort(order, start, count, new Order(centers, axis)); int half = count / 2;
                node.left = Build(start, half); node.right = Build(start + half, count - half); return index;
            }
            internal float DistanceSquared(Vector3 point)
            { float best = float.PositiveInfinity; Search(0, point, ref best); return best; }
            void Search(int index, Vector3 point, ref float best)
            {
                Node node = nodes[index]; if (node.bounds.SqrDistance(point) > best) return;
                if (node.left >= 0)
                {
                    float a = nodes[node.left].bounds.SqrDistance(point), b = nodes[node.right].bounds.SqrDistance(point);
                    if (a <= b) { Search(node.left, point, ref best); Search(node.right, point, ref best); }
                    else { Search(node.right, point, ref best); Search(node.left, point, ref best); }
                    return;
                }
                for (int i = node.start; i < node.start + node.count; i++)
                {
                    int t = order[i] * 3; Vector3 nearest = Closest(point, p[triangles[t]], p[triangles[t + 1]], p[triangles[t + 2]]);
                    best = Mathf.Min(best, (nearest - point).sqrMagnitude);
                }
            }
            static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
            {
                // Exact retained source degenerates represent only a segment/point.
                // Never feed their zero area to the barycentric denominator below.
                if (Vector3.Cross(b - a, c - a).sqrMagnitude <= 1e-20f)
                {
                    Vector3 abPoint = Segment(p, a, b), bcPoint = Segment(p, b, c), caPoint = Segment(p, c, a);
                    Vector3 best = (p - abPoint).sqrMagnitude <= (p - bcPoint).sqrMagnitude ? abPoint : bcPoint;
                    return (p - best).sqrMagnitude <= (p - caPoint).sqrMagnitude ? best : caPoint;
                }
                Vector3 ab = b - a, ac = c - a, ap = p - a; float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
                if (d1 <= 0 && d2 <= 0) return a;
                Vector3 bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp); if (d3 >= 0 && d4 <= d3) return b;
                float vc = d1 * d4 - d3 * d2; if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
                Vector3 cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp); if (d6 >= 0 && d5 <= d6) return c;
                float vb = d5 * d2 - d1 * d6; if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
                float va = d3 * d6 - d5 * d4; if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
                float inverse = 1f / (va + vb + vc); return a + ab * (vb * inverse) + ac * (vc * inverse);
            }
            static Vector3 Segment(Vector3 p, Vector3 a, Vector3 b)
            { Vector3 d = b - a; float squared = d.sqrMagnitude; return squared > 0f ? a + d * Mathf.Clamp01(Vector3.Dot(p - a, d) / squared) : a; }
        }
        static float Samples(Data source, Surface target, float permitted)
        {
            float maximum = 0f, threshold = permitted * permitted;
            foreach (Vector3 point in source.p)
            { maximum = Mathf.Max(maximum, target.DistanceSquared(point)); Need(maximum <= threshold, "Sampled vertex surface deviation exceeded limit"); }
            foreach (int[] indices in source.triangles) for (int i = 0; i < indices.Length; i += 3)
            {
                Vector3 a = source.p[indices[i]], b = source.p[indices[i + 1]], c = source.p[indices[i + 2]];
                foreach (Vector3 point in new[] { (a + b + c) / 3f, (a + b) * .5f, (b + c) * .5f, (c + a) * .5f })
                { maximum = Mathf.Max(maximum, target.DistanceSquared(point)); Need(maximum <= threshold, "Sampled face/edge surface deviation exceeded limit"); }
            }
            return Mathf.Sqrt(maximum);
        }
        static float Validate(Data source, Data candidate, float permitted)
        {
            ValidateAttributes(candidate, true);
            Need(source.triangles.Length == candidate.triangles.Length, "Material slots changed");
            for (int i = 0; i < source.triangles.Length; i++) Need((source.triangles[i].Length == 0) == (candidate.triangles[i].Length == 0), "A material surface disappeared");
            for (int uv = 0; uv < 8; uv++) Need((source.uv[uv] == null) == (candidate.uv[uv] == null) && source.uvDimensions[uv] == candidate.uvDimensions[uv], "UV channel/dimension changed");
            Need((source.t == null) == (candidate.t == null) && (source.c == null) == (candidate.c == null), "Vertex attribute missing");
            ValidateInheritedDegenerates(source, candidate);
            Need(SameShape(Describe(source), Describe(candidate)), "Geometric component/boundary-curve/Euler topology changed");
            float forward = Samples(source, new Surface(candidate), permitted), reverse = Samples(candidate, new Surface(source), permitted);
            return Mathf.Max(forward, reverse);
        }
        public static float Validate(Mesh source, Mesh candidate, float permitted) => Validate(Read(source, true), Read(candidate, true), permitted);

        static bool[] GeometricPins(Data data)
        {
            int[] ids = PositionIds(data, out _); var edges = new Dictionary<Edge, int>();
            foreach (int[] indices in data.triangles) for (int i = 0; i < indices.Length; i += 3)
            {
                int a = ids[indices[i]], b = ids[indices[i + 1]], c = ids[indices[i + 2]];
                foreach (Edge edge in new[] { new Edge(a, b), new Edge(b, c), new Edge(c, a) })
                { edges.TryGetValue(edge, out int count); edges[edge] = count + 1; }
            }
            var pinned = new HashSet<int>();
            foreach (var edge in edges) if (edge.Value != 2) { pinned.Add(edge.Key.a); pinned.Add(edge.Key.b); }
            for (int axis = 0; axis < 3; axis++)
            {
                int lo = 0, hi = 0;
                for (int i = 1; i < data.p.Length; i++) { if (data.p[i][axis] < data.p[lo][axis]) lo = i; if (data.p[i][axis] > data.p[hi][axis]) hi = i; }
                pinned.Add(ids[lo]); pinned.Add(ids[hi]);
            }
            var mask = new bool[data.p.Length]; for (int i = 0; i < mask.Length; i++) mask[i] = pinned.Contains(ids[i]); return mask;
        }
        static void RestorePinnedCoordinates(Data source, Data candidate, float scale)
        {
            float epsilon = Mathf.Max(scale * 2e-6f, 1e-9f), squared = epsilon * epsilon;
            var cells = new Dictionary<Vector3Int, List<int>>();
            Func<Vector3, Vector3Int> cell = p => new Vector3Int(Mathf.FloorToInt(p.x / epsilon), Mathf.FloorToInt(p.y / epsilon), Mathf.FloorToInt(p.z / epsilon));
            for (int i = 0; i < source.p.Length; i++)
            { Vector3Int key = cell(source.p[i]); if (!cells.TryGetValue(key, out var values)) cells.Add(key, values = new List<int>()); values.Add(i); }
            for (int i = 0; i < candidate.p.Length; i++)
            {
                Vector3 point = candidate.p[i]; Vector3Int origin = cell(point); int nearest = -1; float best = squared;
                for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++)
                    if (cells.TryGetValue(origin + new Vector3Int(x, y, z), out var values)) foreach (int v in values)
                    { float distance = (point - source.p[v]).sqrMagnitude; if (distance <= best) { best = distance; nearest = v; } }
                if (nearest >= 0) candidate.p[i] = source.p[nearest];
            }
        }

        static Data Simplify(Data original, float quality)
        {
            // Normalize and put the largest extent on X. This also avoids the
            // upstream border hash's constant-X planar division edge case.
            Vector3 size = original.bounds.size; int axis = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;
            float scale = size[axis]; Need(scale > 1e-8f, "Degenerate component size");
            Vector3 direction = axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward;
            Quaternion rotation = Quaternion.FromToRotation(direction, Vector3.right), inverse = Quaternion.Inverse(rotation); Vector3 center = original.bounds.center;
            var all = new Part(); foreach (int index in original.triangles[0]) all.indices.Add(index); Data normalized = Extract(original, all);
            for (int i = 0; i < normalized.p.Length; i++)
            {
                normalized.p[i] = rotation * (normalized.p[i] - center) / scale; normalized.n[i] = rotation * normalized.n[i];
                if (normalized.t != null) { Vector3 tangent = rotation * (Vector3)normalized.t[i]; normalized.t[i] = new Vector4(tangent.x, tangent.y, tangent.z, normalized.t[i].w); }
            }
            Mesh readable = null, output = null;
            try
            {
                readable = Write(normalized);
                var options = SimplificationOptions.Default; options.EnableSmartLink = true; options.PreserveBorderEdges = true;
                options.PreserveUVSeamEdges = true; options.PreserveUVFoldoverEdges = false; options.PreserveSurfaceCurvature = true;
                options.MaxIterationCount = 100; options.VertexLinkDistance = double.Epsilon;
                var simplifier = new MeshSimplifier { SimplificationOptions = options }; simplifier.Initialize(readable);
                simplifier.AarisPreserveVertexPositions(GeometricPins(normalized)); simplifier.SimplifyMesh(quality); output = simplifier.ToMesh();
                Data result = Read(output); result.color32 = original.color32;
                for (int uv = 0; uv < 8; uv++) result.uvDimensions[uv] = original.uvDimensions[uv];
                for (int i = 0; i < result.p.Length; i++)
                {
                    result.p[i] = inverse * result.p[i] * scale + center; result.n[i] = (inverse * result.n[i]).normalized;
                    if (result.t != null)
                    {
                        Vector3 tangent = inverse * (Vector3)result.t[i]; tangent = Vector3.ProjectOnPlane(tangent, result.n[i]).normalized;
                        Need(tangent.sqrMagnitude > .5f && Mathf.Abs(result.t[i].w) > .5f, "Collapsed tangent frame");
                        result.t[i] = new Vector4(tangent.x, tangent.y, tangent.z, Mathf.Sign(result.t[i].w));
                    }
                }
                RestorePinnedCoordinates(original, result, scale); result.bounds = original.bounds; return result;
            }
            finally { if (readable != null) Object.DestroyImmediate(readable); if (output != null) Object.DestroyImmediate(output); }
        }
        static Data Combine(Data source, List<Part> parts, List<Data> chosen)
        {
            var positions = new List<Vector3>(); var normals = new List<Vector3>();
            var tangents = source.t == null ? null : new List<Vector4>(); var colors = source.c == null ? null : new List<Color>();
            var uvs = new List<Vector4>[8]; for (int uv = 0; uv < 8; uv++) if (source.uv[uv] != null) uvs[uv] = new List<Vector4>();
            var triangles = new List<int>[source.triangles.Length]; for (int sub = 0; sub < triangles.Length; sub++) triangles[sub] = new List<int>();
            for (int p = 0; p < parts.Count; p++)
            {
                Data data = chosen[p]; int start = positions.Count; positions.AddRange(data.p); normals.AddRange(data.n);
                if (tangents != null) tangents.AddRange(data.t); if (colors != null) colors.AddRange(data.c);
                for (int uv = 0; uv < 8; uv++) if (uvs[uv] != null) uvs[uv].AddRange(data.uv[uv]);
                foreach (int index in data.triangles[0]) triangles[parts[p].submesh].Add(start + index);
            }
            var result = new Data { p = positions.ToArray(), n = normals.ToArray(), t = tangents?.ToArray(), c = colors?.ToArray(), color32 = source.color32,
                triangles = new int[triangles.Length][], bounds = source.bounds, uvDimensions = (int[])source.uvDimensions.Clone() };
            for (int sub = 0; sub < triangles.Length; sub++) result.triangles[sub] = triangles[sub].ToArray();
            for (int uv = 0; uv < 8; uv++) if (uvs[uv] != null) result.uv[uv] = uvs[uv].ToArray(); return result;
        }
        public static Choice Reduce(Mesh source, HashSet<int> protectedSlots, bool distant)
        {
            var choice = new Choice { mesh = source, decision = "Source retained: no accepted component-wise QEM reduction" };
            Data original = Read(source, true); List<Part> parts = Parts(original, true); var selected = new List<Data>(parts.Count);
            choice.inheritedDegenerateTriangles = DegenerateCount(original);
            var rejections = new Dictionary<string, int>(); int eligible = 0;
            float longest = Mathf.Max(original.bounds.size.x, Mathf.Max(original.bounds.size.y, original.bounds.size.z));
            float allowed = longest * (distant ? .006f : .0025f); float maximum = 0f;
            for (int p = 0; p < parts.Count; p++)
            {
                Data data = Extract(original, parts[p]); Data accepted = data; float measured = 0f;
                if (!parts[p].inheritedDegenerate && !protectedSlots.Contains(parts[p].submesh) && parts[p].indices.Count >= 96 * 3)
                {
                    eligible++;
                    foreach (float quality in distant ? new[] { .35f, .5f, .7f } : new[] { .62f, .76f })
                    {
                        try
                        {
                            Data candidate = Simplify(data, quality);
                            if (TriangleCount(candidate) >= TriangleCount(data) * .95f) continue;
                            measured = Validate(data, candidate, allowed); accepted = candidate; break;
                        }
                        catch (InvalidOperationException error)
                        { rejections.TryGetValue(error.Message, out int count); rejections[error.Message] = count + 1; }
                    }
                }
                selected.Add(accepted); maximum = Mathf.Max(maximum, measured);
                if (accepted != data) choice.reducedComponents++; else choice.retainedComponents++;
            }
            Data combined = Combine(original, parts, selected);
            string counts = "; components eligible=" + eligible + " reduced=" + choice.reducedComponents + " retained=" + choice.retainedComponents +
                "; exact inherited degenerate triangles retained=" + choice.inheritedDegenerateTriangles;
            foreach (var reason in rejections) counts += "; rejected " + reason.Value + "x " + reason.Key;
            if (TriangleCount(combined) >= TriangleCount(original) * .9f) { choice.decision += counts; return choice; }
            // Validate the reassembled source too: separate material/crease components
            // must join back on the same geometric boundaries without cracks.
            maximum = Mathf.Max(maximum, Validate(original, combined, allowed));
            choice.mesh = Write(combined); choice.mesh.bounds = source.bounds; choice.sampledSurfaceDeviation = maximum;
            choice.decision = "Component-wise QEM with exact smart-linked geometry, preserved atlas seams/open borders, material slots and geometric boundary curves/Euler; bidirectional vertex/edge/face surface samples <= " + allowed.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + counts;
            return choice;
        }
    }
}
#endif
