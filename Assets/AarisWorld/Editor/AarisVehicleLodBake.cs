#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>Offline component-wise QEM of the exact four production car sources.</summary>
    public static class AarisVehicleLodBake
    {
        const string OutputDirectory = "Assets/Resources/AarisVehicles/Lods";
        static readonly string[] TypeIds = { "Hatchback", "SUV", "Utility", "GT" };
        static string Output(string typeId) => "Assets/Resources/" + AarisVehicleLodLibrary.ResourcePathFor(typeId) + ".asset";
        static readonly string[] Sources =
        {
            "Assets/Resources/AarisVehicles/Authored/1990s-hatchback.fbx",
            "Assets/Resources/AarisVehicles/Authored/1990s-suv.fbx",
            "Assets/Resources/AarisVehicles/Authored/1990s-pickup-truck.fbx",
            "Assets/Resources/AarisVehicles/PremiumRoadGT/AarisRoadGT.prefab"
        };

        [Serializable] sealed class Report
        {
            public string result = "RUNNING", unity, scope = "Offline mesh bake and synthetic invariants. Triangle/vertex totals count unique mesh assets, not renderer instances. Per-type libraries retain only their own source/LOD meshes. Buffer bytes are native vertex-stride/index-buffer payloads; Editor object memory is a separate native Editor measurement. These exclude textures, renderer/driver overhead and handset frame times.";
            public int sourceTriangles, lod1Triangles, lod2Triangles, generatedMeshes, selfTests;
            public List<Row> meshes = new List<Row>();
            public List<TypeBudget> libraries = new List<TypeBudget>();
            public List<string> errors = new List<string>();
        }
        [Serializable] sealed class TypeBudget
        {
            public string vehicleTypeId, libraryPath, sourceVehicleAssetPath, sourceVehicleDependencyHash;
            public string[] dependencyAssetPaths;
            public int sourceTriangles, lod1Triangles, lod2Triangles, generatedMeshes;
            public long sourceMeshBufferBytes, additionalLodMeshBufferBytes, allResidentMeshBufferBytes, nativeEditorMeshMemoryBytes;
        }
        [Serializable] sealed class Row
        {
            public string vehicleTypeId, source, mesh, dependencyHash, lod1Decision, lod2Decision;
            public int sourceTriangles, lod1Triangles, lod2Triangles, sourceVertices, lod1Vertices, lod2Vertices, protectedVertices;
            public int sourceInheritedDegenerateTriangles = -1, lod1InheritedDegenerateTriangles = -1, lod2InheritedDegenerateTriangles = -1;
            public string inheritedDegenerateMeasurement;
            public long sourceMeshBufferBytes, lod1MeshBufferBytes, lod2MeshBufferBytes;
            public float lod1SampledSurfaceDeviation, lod2SampledSurfaceDeviation;
        }
        sealed class Input
        {
            public Mesh mesh;
            public readonly HashSet<int> protectedSlots = new HashSet<int>();
        }
        sealed class Package
        {
            public TypeBudget budget;
            public readonly List<AarisVehicleLodLibrary.Entry> entries = new List<AarisVehicleLodLibrary.Entry>();
            public readonly List<Mesh> generated = new List<Mesh>();
        }
        sealed class Data
        {
            public Vector3[] vertices, normals;
            public Vector4[] tangents;
            public Color[] colors;
            public bool color32;
            public readonly Vector4[][] uvs = new Vector4[8][];
            public readonly int[] uvDimensions = new int[8];
            public int[][] triangles;
            public Bounds bounds;
            public int TriangleCount { get { int n = 0; foreach (var t in triangles) n += t.Length / 3; return n; } }
        }
        sealed class Union
        {
            readonly int[] parents;
            public Union(int n) { parents = new int[n]; for (int i = 0; i < n; i++) parents[i] = i; }
            public int Find(int x) { while (parents[x] != x) { parents[x] = parents[parents[x]]; x = parents[x]; } return x; }
            public void Join(int a, int b) { a = Find(a); b = Find(b); if (a != b) parents[Math.Max(a, b)] = Math.Min(a, b); }
        }
        readonly struct Edge : IEquatable<Edge>
        {
            public readonly int a, b;
            public Edge(int x, int y) { a = Math.Min(x, y); b = Math.Max(x, y); }
            public bool Equals(Edge other) => a == other.a && b == other.b;
            public override bool Equals(object other) => other is Edge value && Equals(value);
            public override int GetHashCode() => unchecked(a * 397 ^ b);
        }
        sealed class EdgeInfo { public int count; public Vector3 normal; public bool sharp; }
        sealed class Topology
        {
            public readonly Dictionary<Edge, EdgeInfo> edges = new Dictionary<Edge, EdgeInfo>();
            public Union components;
            public bool[] used, locked;
            public int componentCount, euler, lockedCount;
        }
        sealed class Choice { public Mesh mesh; public string decision; public float displacement; }

        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
        static bool Finite(Vector4 value) => Finite(value.x) && Finite(value.y) && Finite(value.z) && Finite(value.w);

        static Data Read(Mesh mesh)
        {
            Need(mesh != null && mesh.vertexCount > 0 && mesh.blendShapeCount == 0, "Missing or deformable source mesh");
            Need(!mesh.HasVertexAttribute(VertexAttribute.BlendIndices) && !mesh.HasVertexAttribute(VertexAttribute.BlendWeight),
                "Skinned source is outside this rigid-car bake");
            var result = new Data { bounds = mesh.bounds, triangles = new int[mesh.subMeshCount][] };
            using (Mesh.MeshDataArray snapshot = MeshUtility.AcquireReadOnlyMeshData(mesh))
            {
                Mesh.MeshData data = snapshot[0];
                using (var values = new NativeArray<Vector3>(data.vertexCount, Allocator.Temp))
                {
                    data.GetVertices(values); result.vertices = values.ToArray();
                    if (data.HasVertexAttribute(VertexAttribute.Normal)) { data.GetNormals(values); result.normals = values.ToArray(); }
                }
                if (data.HasVertexAttribute(VertexAttribute.Tangent))
                    using (var values = new NativeArray<Vector4>(data.vertexCount, Allocator.Temp))
                    { data.GetTangents(values); result.tangents = values.ToArray(); }
                if (data.HasVertexAttribute(VertexAttribute.Color))
                    using (var values = new NativeArray<Color>(data.vertexCount, Allocator.Temp))
                    {
                        data.GetColors(values); result.colors = values.ToArray();
                        result.color32 = data.GetVertexAttributeFormat(VertexAttribute.Color) == VertexAttributeFormat.UNorm8;
                    }
                for (int uv = 0; uv < 8; uv++)
                {
                    var attribute = (VertexAttribute)((int)VertexAttribute.TexCoord0 + uv);
                    if (!data.HasVertexAttribute(attribute)) continue;
                    int dimensions = data.GetVertexAttributeDimension(attribute);
                    Need(dimensions >= 2 && dimensions <= 4, "Unsupported UV dimension; retain source");
                    result.uvDimensions[uv] = dimensions;
                    using (var values = new NativeArray<Vector4>(data.vertexCount, Allocator.Temp))
                    { data.GetUVs(uv, values); result.uvs[uv] = values.ToArray(); }
                }
                for (int sub = 0; sub < data.subMeshCount; sub++)
                {
                    Need(mesh.GetTopology(sub) == MeshTopology.Triangles, "Non-triangle source; retain source");
                    using (var values = new NativeArray<int>(data.GetSubMesh(sub).indexCount, Allocator.Temp))
                    { data.GetIndices(values, sub, true); result.triangles[sub] = values.ToArray(); }
                }
            }
            Need(result.normals != null, "Normals must be authored before the LOD bake");
            for (int i = 0; i < result.vertices.Length; i++)
            {
                Need(Finite(result.vertices[i]) && Finite(result.normals[i]) && result.normals[i].sqrMagnitude > .01f,
                    "Invalid source position/normal");
                if (result.tangents != null) Need(Finite(result.tangents[i]), "Invalid source tangent");
                if (result.colors != null) Need(Finite((Vector4)result.colors[i]), "Invalid source color");
                for (int uv = 0; uv < 8; uv++) if (result.uvs[uv] != null) Need(Finite(result.uvs[uv][i]), "Invalid source UV");
            }
            return result;
        }

        static void AddEdge(Dictionary<Edge, EdgeInfo> edges, int a, int b, Vector3 normal)
        {
            var key = new Edge(a, b);
            if (!edges.TryGetValue(key, out var info)) edges.Add(key, info = new EdgeInfo { normal = normal });
            else if (Vector3.Dot(info.normal, normal) < .7660444f) info.sharp = true; // Forty-degree crease.
            info.count++;
        }

        static Topology Inspect(Data data, HashSet<int> protectedSlots)
        {
            int n = data.vertices.Length;
            var result = new Topology { components = new Union(n), used = new bool[n], locked = new bool[n] };
            var materials = new int[n]; for (int i = 0; i < n; i++) materials[i] = -1;
            for (int sub = 0; sub < data.triangles.Length; sub++)
            {
                int[] triangles = data.triangles[sub]; Need(triangles.Length % 3 == 0, "Untriangulated source");
                for (int t = 0; t < triangles.Length; t += 3)
                {
                    int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                    Need(a >= 0 && a < n && b >= 0 && b < n && c >= 0 && c < n, "Invalid source indices");
                    Need(a != b && b != c && c != a, "Degenerate source indices; retain source");
                    Vector3 normal = Vector3.Cross(data.vertices[b] - data.vertices[a], data.vertices[c] - data.vertices[a]);
                    Need(normal.sqrMagnitude > 1e-20f, "Degenerate source triangle; retain source"); normal.Normalize();
                    result.components.Join(a, b); result.components.Join(b, c);
                    AddEdge(result.edges, a, b, normal); AddEdge(result.edges, b, c, normal); AddEdge(result.edges, c, a, normal);
                    for (int k = 0; k < 3; k++)
                    {
                        int v = triangles[t + k]; result.used[v] = true;
                        if (materials[v] >= 0 && materials[v] != sub) result.locked[v] = true;
                        materials[v] = sub;
                        if (protectedSlots != null && protectedSlots.Contains(sub)) result.locked[v] = true;
                    }
                }
            }
            foreach (var pair in result.edges)
            {
                Need(pair.Value.count <= 2, "Non-manifold source edge; retain source");
                if (pair.Value.count == 1 || pair.Value.sharp)
                { result.locked[pair.Key.a] = true; result.locked[pair.Key.b] = true; }
            }
            // Split UV/normal seams are index boundaries and therefore already locked.
            // Keep one vertex at each geometric extremum. Locking every vertex
            // on a flat extremum plane would prevent all planar-body reduction.
            var minima = new int[] { -1, -1, -1 }; var maxima = new int[] { -1, -1, -1 };
            var counts = new Dictionary<int, int>(); int used = 0;
            for (int i = 0; i < n; i++) if (result.used[i])
            {
                used++; int component = result.components.Find(i);
                counts.TryGetValue(component, out int count); counts[component] = count + 1;
                Vector3 p = data.vertices[i];
                for (int axis = 0; axis < 3; axis++)
                {
                    if (minima[axis] < 0 || p[axis] < data.vertices[minima[axis]][axis]) minima[axis] = i;
                    if (maxima[axis] < 0 || p[axis] > data.vertices[maxima[axis]][axis]) maxima[axis] = i;
                }
            }
            for (int axis = 0; axis < 3; axis++)
            { if (minima[axis] >= 0) result.locked[minima[axis]] = true; if (maxima[axis] >= 0) result.locked[maxima[axis]] = true; }
            for (int i = 0; i < n; i++) if (result.used[i])
            {
                if (counts[result.components.Find(i)] < 16) result.locked[i] = true;
                if (result.locked[i]) result.lockedCount++;
            }
            result.componentCount = counts.Count;
            result.euler = used - result.edges.Count + data.TriangleCount;
            return result;
        }

        static Vector3Int Cell(Vector3 point, Vector3 origin, float size) => new Vector3Int(
            Mathf.FloorToInt((point.x - origin.x) / size), Mathf.FloorToInt((point.y - origin.y) / size), Mathf.FloorToInt((point.z - origin.z) / size));

        static bool AttributesClose(Data data, int a, int b, float cosine, float uvLimit)
        {
            if (Vector3.Dot(data.normals[a].normalized, data.normals[b].normalized) < cosine) return false;
            if (data.tangents != null)
            {
                Vector3 ta = data.tangents[a], tb = data.tangents[b];
                if (ta.sqrMagnitude < .01f || tb.sqrMagnitude < .01f || data.tangents[a].w * data.tangents[b].w < 0f ||
                    Vector3.Dot(ta.normalized, tb.normalized) < cosine) return false;
            }
            for (int uv = 0; uv < 8; uv++)
                if (data.uvs[uv] != null && (data.uvs[uv][a] - data.uvs[uv][b]).sqrMagnitude > uvLimit * uvLimit) return false;
            if (data.colors != null)
            {
                Vector4 delta = (Vector4)data.colors[a] - (Vector4)data.colors[b];
                if (delta.sqrMagnitude > .04f * .04f) return false;
            }
            return true;
        }

        static Mesh Cluster(Data data, Topology topology, float cellSize, bool distant, out float maximumDisplacement)
        {
            maximumDisplacement = 0f; int n = data.vertices.Length;
            float cosine = distant ? .9063078f : .9659258f, uvLimit = distant ? .035f : .018f;
            var groups = new Union(n); var cells = new Vector3Int[n];
            for (int i = 0; i < n; i++) cells[i] = Cell(data.vertices[i], data.bounds.min, cellSize);
            // Only merge vertices connected by a source edge, within one spatial cell.
            // Nearby disconnected panels, opposite sidewalls and material seams cannot weld.
            foreach (var pair in topology.edges)
            {
                int a = pair.Key.a, b = pair.Key.b;
                if (topology.locked[a] || topology.locked[b] || cells[a] != cells[b] ||
                    !AttributesClose(data, a, b, cosine, uvLimit)) continue;
                groups.Join(a, b);
            }
            var members = new Dictionary<int, List<int>>();
            for (int i = 0; i < n; i++) if (topology.used[i])
            {
                int key = groups.Find(i);
                if (!members.TryGetValue(key, out var list)) members.Add(key, list = new List<int>());
                list.Add(i);
            }
            var vertices = new List<Vector3>(); var normals = new List<Vector3>();
            var tangents = data.tangents == null ? null : new List<Vector4>();
            var colors = data.colors == null ? null : new List<Color>();
            var uvs = new List<Vector4>[8];
            for (int uv = 0; uv < 8; uv++) if (data.uvs[uv] != null) uvs[uv] = new List<Vector4>();
            var remap = new int[n]; for (int i = 0; i < n; i++) remap[i] = -1;
            foreach (var pair in members)
            {
                List<int> list = pair.Value;
                Vector3 normal = Vector3.zero; foreach (int index in list) normal += data.normals[index]; normal.Normalize();
                bool safe = normal.sqrMagnitude > .5f;
                foreach (int index in list) if (Vector3.Dot(normal, data.normals[index].normalized) < cosine) safe = false;
                if (tangents != null)
                {
                    Vector3 average = Vector3.zero; foreach (int index in list) average += (Vector3)data.tangents[index];
                    average = Vector3.ProjectOnPlane(average, normal).normalized;
                    if (average.sqrMagnitude < .5f) safe = false;
                    foreach (int index in list) if (Vector3.Dot(average, ((Vector3)data.tangents[index]).normalized) < cosine) safe = false;
                }
                // Long edge chains in one cell must not cross a normal or UV gradient.
                for (int uv = 0; uv < 8; uv++) if (uvs[uv] != null)
                {
                    Vector4 average = Vector4.zero; foreach (int index in list) average += data.uvs[uv][index]; average /= list.Count;
                    foreach (int index in list) if ((average - data.uvs[uv][index]).sqrMagnitude > uvLimit * uvLimit) safe = false;
                }
                if (!safe)
                {
                    foreach (int index in list)
                        Append(data, new List<int> { index }, vertices, normals, tangents, colors, uvs, remap, ref maximumDisplacement);
                }
                else Append(data, list, vertices, normals, tangents, colors, uvs, remap, ref maximumDisplacement);
            }
            var output = new int[data.triangles.Length][];
            for (int sub = 0; sub < output.Length; sub++)
            {
                var indices = new List<int>(); int[] original = data.triangles[sub];
                for (int t = 0; t < original.Length; t += 3)
                {
                    int a = remap[original[t]], b = remap[original[t + 1]], c = remap[original[t + 2]];
                    if (a == b || b == c || c == a) continue;
                    Vector3 oldNormal = Vector3.Cross(data.vertices[original[t + 1]] - data.vertices[original[t]],
                        data.vertices[original[t + 2]] - data.vertices[original[t]]);
                    Vector3 nextNormal = Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]);
                    Need(nextNormal.sqrMagnitude > 1e-20f && Vector3.Dot(oldNormal.normalized, nextNormal.normalized) > .25f,
                        "Clustering folded or collapsed a surviving triangle");
                    indices.Add(a); indices.Add(b); indices.Add(c);
                }
                Need(original.Length == 0 || indices.Count > 0, "Clustering erased a material surface");
                output[sub] = indices.ToArray();
            }
            ValidateTopology(data, topology, vertices.Count, output, remap);
            var mesh = new Mesh { indexFormat = vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(vertices); mesh.SetNormals(normals);
            if (tangents != null) mesh.SetTangents(tangents);
            if (colors != null)
            {
                if (data.color32) { var bytes = new List<Color32>(colors.Count); foreach (Color color in colors) bytes.Add(color); mesh.SetColors(bytes); }
                else mesh.SetColors(colors);
            }
            for (int uv = 0; uv < 8; uv++) if (uvs[uv] != null)
            {
                if (data.uvDimensions[uv] == 2)
                { var values = new List<Vector2>(uvs[uv].Count); foreach (Vector4 v in uvs[uv]) values.Add(new Vector2(v.x, v.y)); mesh.SetUVs(uv, values); }
                else if (data.uvDimensions[uv] == 3)
                { var values = new List<Vector3>(uvs[uv].Count); foreach (Vector4 v in uvs[uv]) values.Add(new Vector3(v.x, v.y, v.z)); mesh.SetUVs(uv, values); }
                else mesh.SetUVs(uv, uvs[uv]);
            }
            mesh.subMeshCount = output.Length;
            for (int sub = 0; sub < output.Length; sub++) mesh.SetTriangles(output[sub], sub, false);
            // Original bounds are deliberately retained across swaps for stable culling.
            mesh.bounds = data.bounds;
            return mesh;
        }

        static void Append(Data data, List<int> members, List<Vector3> vertices, List<Vector3> normals,
            List<Vector4> tangents, List<Color> colors, List<Vector4>[] uvs, int[] remap, ref float displacement)
        {
            if (members.Count == 1)
            {
                int index = members[0]; remap[index] = vertices.Count;
                vertices.Add(data.vertices[index]); normals.Add(data.normals[index]);
                if (tangents != null) tangents.Add(data.tangents[index]);
                if (colors != null) colors.Add(data.colors[index]);
                for (int uv = 0; uv < 8; uv++) if (uvs[uv] != null) uvs[uv].Add(data.uvs[uv][index]);
                return;
            }
            int outputIndex = vertices.Count; Vector3 position = Vector3.zero, normal = Vector3.zero;
            Vector4 tangent = Vector4.zero; Color color = Color.clear;
            foreach (int index in members)
            {
                position += data.vertices[index]; normal += data.normals[index];
                if (tangents != null) tangent += data.tangents[index];
                if (colors != null) color += data.colors[index];
                remap[index] = outputIndex;
            }
            position /= members.Count; normal.Normalize();
            vertices.Add(position); normals.Add(normal);
            if (tangents != null)
            {
                Vector3 direction = new Vector3(tangent.x, tangent.y, tangent.z);
                direction = (direction - normal * Vector3.Dot(normal, direction)).normalized;
                tangents.Add(new Vector4(direction.x, direction.y, direction.z, data.tangents[members[0]].w));
            }
            if (colors != null) colors.Add(color / members.Count);
            for (int uv = 0; uv < 8; uv++) if (uvs[uv] != null)
            {
                Vector4 value = Vector4.zero; foreach (int index in members) value += data.uvs[uv][index];
                uvs[uv].Add(value / members.Count);
            }
            foreach (int index in members) displacement = Mathf.Max(displacement, Vector3.Distance(position, data.vertices[index]));
        }

        static void ValidateTopology(Data data, Topology source, int vertexCount, int[][] triangles, int[] remap)
        {
            var edges = new Dictionary<Edge, int>(); var components = new Union(vertexCount); var used = new HashSet<int>();
            int faces = 0;
            foreach (int[] list in triangles) for (int t = 0; t < list.Length; t += 3)
            {
                int a = list[t], b = list[t + 1], c = list[t + 2]; faces++;
                used.Add(a); used.Add(b); used.Add(c); components.Join(a, b); components.Join(b, c);
                foreach (Edge edge in new[] { new Edge(a, b), new Edge(b, c), new Edge(c, a) })
                { edges.TryGetValue(edge, out int count); edges[edge] = count + 1; Need(count < 2, "Clustering created a non-manifold edge"); }
            }
            var originalBoundary = new HashSet<Edge>();
            for (int i = 0; i < source.locked.Length; i++) if (source.used[i] && source.locked[i])
                Need(used.Contains(remap[i]), "Clustering erased a protected seam/crease/extremum vertex");
            foreach (var pair in source.edges) if (pair.Value.count == 1)
            {
                var edge = new Edge(remap[pair.Key.a], remap[pair.Key.b]);
                Need(edge.a != edge.b && originalBoundary.Add(edge), "Clustering changed a source boundary");
            }
            foreach (var pair in edges) if (pair.Value == 1) Need(originalBoundary.Remove(pair.Key), "Clustering opened a new hole");
            Need(originalBoundary.Count == 0, "Clustering closed or erased an existing opening");
            var roots = new HashSet<int>(); foreach (int vertex in used) roots.Add(components.Find(vertex));
            Need(roots.Count == source.componentCount, "Clustering erased or split a connected component");
            Need(used.Count - edges.Count + faces == source.euler, "Clustering changed surface topology");
            var originalEuler = new Dictionary<int, int>(); var nextEuler = new Dictionary<int, int>();
            var origin = new int[vertexCount]; for (int i = 0; i < origin.Length; i++) origin[i] = -1;
            for (int i = 0; i < source.used.Length; i++) if (source.used[i])
            {
                int component = source.components.Find(i); originalEuler.TryGetValue(component, out int value); originalEuler[component] = value + 1;
                Need(origin[remap[i]] < 0 || origin[remap[i]] == component, "Clustering welded disconnected components"); origin[remap[i]] = component;
            }
            foreach (var pair in source.edges) originalEuler[source.components.Find(pair.Key.a)]--;
            foreach (var list in data.triangles) for (int t = 0; t < list.Length; t += 3) originalEuler[source.components.Find(list[t])]++;
            foreach (int vertex in used) { int component = origin[vertex]; nextEuler.TryGetValue(component, out int value); nextEuler[component] = value + 1; }
            foreach (var pair in edges) nextEuler[origin[pair.Key.a]]--;
            foreach (var list in triangles) for (int t = 0; t < list.Length; t += 3) nextEuler[origin[list[t]]]++;
            Need(originalEuler.Count == nextEuler.Count, "Clustering erased a complete component");
            foreach (var pair in originalEuler) Need(nextEuler.TryGetValue(pair.Key, out int value) && value == pair.Value,
                "Clustering changed an individual component's topology");
        }

        static Choice Choose(Mesh original, Data data, Topology topology, bool distant)
        {
            var choice = new Choice { mesh = original, decision = "Source retained: no valid reduction of at least ten percent" };
            float longest = Mathf.Max(data.bounds.size.x, Mathf.Max(data.bounds.size.y, data.bounds.size.z));
            Need(Finite(longest) && longest > 1e-6f, "Invalid source bounds");
            bool wheel = original.name.IndexOf("wheel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                original.name.IndexOf("tire", StringComparison.OrdinalIgnoreCase) >= 0 || original.name.IndexOf("tyre", StringComparison.OrdinalIgnoreCase) >= 0;
            string sourcePath = AssetDatabase.GetAssetPath(original);
            wheel |= sourcePath.IndexOf("wheel", StringComparison.OrdinalIgnoreCase) >= 0;
            float[] fractions = distant ? (wheel ? new[] { .055f, .08f, .11f } : new[] { .024f, .04f, .06f })
                : (wheel ? new[] { .028f, .04f, .055f } : new[] { .008f, .014f, .022f });
            int best = data.TriangleCount;
            foreach (float fraction in fractions)
            {
                Mesh candidate = null;
                try
                {
                    candidate = Cluster(data, topology, longest * fraction, distant, out float displacement);
                    int count = TriangleCount(candidate);
                    if (count <= data.TriangleCount * .9f && count < best)
                    {
                        if (choice.mesh != original) Object.DestroyImmediate(choice.mesh);
                        choice.mesh = candidate; candidate = null; best = count; choice.displacement = displacement;
                        choice.decision = "Validated boundary/component/topology/attribute-preserving clustering; cell fraction=" + fraction.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                    }
                    if (best <= data.TriangleCount * (distant ? .35f : .62f)) break;
                }
                catch (InvalidOperationException) { /* This bounded candidate is rejected; original remains valid. */ }
                finally { if (candidate != null) Object.DestroyImmediate(candidate); }
            }
            return choice;
        }

        static int TriangleCount(Mesh mesh)
        {
            int count = 0; for (int sub = 0; sub < mesh.subMeshCount; sub++) count += checked((int)mesh.GetIndexCount(sub) / 3); return count;
        }

        static bool ProtectedMaterial(Material material)
        {
            if (material == null) return true;
            string name = material.name.ToLowerInvariant();
            return name.Contains("glass") || name.Contains("window") || name.Contains("interior") || name.Contains("seat") ||
                name.Contains("lamp") || name.Contains("light") || name.Contains("lens");
        }

        static List<Input> Discover(string path)
        {
            var ordered = new List<Input>(); var found = new Dictionary<Mesh, Input>();
                GameObject root = AssetDatabase.LoadAssetAtPath<GameObject>(path); Need(root != null, "Missing fleet source: " + path);
                foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>(true))
                {
                    Mesh mesh = filter.sharedMesh; var renderer = filter.GetComponent<MeshRenderer>();
                    if (mesh == null || renderer == null) continue;
                    if (!found.TryGetValue(mesh, out var input))
                    { input = new Input { mesh = mesh }; found.Add(mesh, input); ordered.Add(input); }
                    var slots = renderer.sharedMaterials;
                    for (int sub = 0; sub < mesh.subMeshCount; sub++)
                        if (sub >= slots.Length || ProtectedMaterial(slots[sub])) input.protectedSlots.Add(sub);
                }
            return ordered;
        }

        static long MeshBufferBytes(Mesh mesh)
        {
            long bytes = 0;
            for (int stream = 0; stream < mesh.vertexBufferCount; stream++)
                bytes += (long)mesh.GetVertexBufferStride(stream) * mesh.vertexCount;
            using (Mesh.MeshDataArray snapshot = MeshUtility.AcquireReadOnlyMeshData(mesh))
                bytes += mesh.indexFormat == IndexFormat.UInt16 ?
                    snapshot[0].GetIndexData<ushort>().Length * 2L : snapshot[0].GetIndexData<uint>().Length * 4L;
            return bytes;
        }

        static void ValidateSaved(AarisVehicleLodLibrary value)
        {
            Need(value != null && value.version == AarisVehicleLodLibrary.CurrentVersion, "Saved LOD library missing");
            Need(AarisVehicleLodLibrary.ResourcePathFor(value.vehicleTypeId) != null && value.entries != null && value.entries.Length > 0,
                "Saved per-type LOD identity/entries missing");
            Need(AssetDatabase.GetAssetDependencyHash(value.sourceVehicleAssetPath).ToString() == value.sourceVehicleDependencyHash,
                "LOD source vehicle/prefab dependency changed: " + value.vehicleTypeId);
            int typeIndex = Array.IndexOf(TypeIds, value.vehicleTypeId);
            Need(typeIndex >= 0 && value.sourceVehicleAssetPath == Sources[typeIndex], "Unexpected source vehicle for LOD type");
            var allowed = new HashSet<Mesh>();
            foreach (Input input in Discover(value.sourceVehicleAssetPath)) allowed.Add(input.mesh);
            foreach (var entry in value.entries)
            {
                Need(entry != null && entry.sourceMesh != null && entry.lod1 != null && entry.lod2 != null, "Saved LOD mesh reference missing");
                Need(allowed.Remove(entry.sourceMesh), "Duplicate or foreign vehicle source in LOD library: " + value.vehicleTypeId);
                Need(AssetDatabase.GetAssetDependencyHash(entry.sourceAssetPath).ToString() == entry.sourceDependencyHash,
                    "LOD source dependency changed during bake: " + entry.sourceAssetPath);
                Need(entry.sourceMesh.subMeshCount == entry.lod1.subMeshCount && entry.sourceMesh.subMeshCount == entry.lod2.subMeshCount,
                    "Saved material slot count changed");
                Need(TriangleCount(entry.sourceMesh) == entry.sourceTriangles && TriangleCount(entry.lod1) == entry.lod1Triangles &&
                    TriangleCount(entry.lod2) == entry.lod2Triangles && entry.lod1Triangles <= entry.sourceTriangles && entry.lod2Triangles <= entry.lod1Triangles,
                    "Saved triangle counts are not monotonic");
                foreach (Mesh mesh in new[] { entry.lod1, entry.lod2 })
                {
                    Need(mesh.bounds == entry.sourceMesh.bounds, "Saved LOD culling bounds changed");
                    Data roundTrip = Read(mesh); Need(roundTrip.TriangleCount == TriangleCount(mesh), "Saved mesh data could not be read back");
                }
            }
            Need(allowed.Count == 0, "Per-type LOD library omitted a source mesh");
        }

        public static void Validate()
        {
            foreach (string typeId in TypeIds) ValidateSaved(AssetDatabase.LoadAssetAtPath<AarisVehicleLodLibrary>(Output(typeId)));
            Debug.Log("AARIS_VEHICLE_LOD_SOURCE_HASHES_PASS");
        }

        static void MeasureSavedBudget(AarisVehicleLodLibrary library, TypeBudget budget)
        {
            budget.dependencyAssetPaths = AssetDatabase.GetDependencies(budget.libraryPath, true);
            foreach (string dependency in budget.dependencyAssetPaths)
                for (int i = 0; i < TypeIds.Length; i++)
                    Need(TypeIds[i] == library.vehicleTypeId || dependency != Sources[i],
                        "Per-type LOD library has a foreign vehicle dependency: " + dependency);
            var sources = new HashSet<Mesh>(); var lods = new HashSet<Mesh>();
            foreach (var entry in library.entries)
            {
                sources.Add(entry.sourceMesh); lods.Add(entry.lod1); lods.Add(entry.lod2);
            }
            foreach (Mesh source in sources) lods.Remove(source);
            foreach (Mesh source in sources)
            {
                budget.sourceMeshBufferBytes += MeshBufferBytes(source);
                budget.nativeEditorMeshMemoryBytes += UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(source);
            }
            foreach (Mesh lod in lods)
            {
                budget.additionalLodMeshBufferBytes += MeshBufferBytes(lod);
                budget.nativeEditorMeshMemoryBytes += UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(lod);
            }
            budget.allResidentMeshBufferBytes = budget.sourceMeshBufferBytes + budget.additionalLodMeshBufferBytes;
            budget.generatedMeshes = lods.Count;
        }

        static void Publish(Package package)
        {
            string path = package.budget.libraryPath;
            var library = AssetDatabase.LoadAssetAtPath<AarisVehicleLodLibrary>(path);
            var oldMeshes = new List<Mesh>();
            if (library != null)
            {
                foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(path))
                    if (asset is Mesh mesh)
                    { Need(mesh.name.StartsWith("AarisLod_", StringComparison.Ordinal), "Unexpected owned subasset"); oldMeshes.Add(mesh); }
            }
            else
            {
                library = ScriptableObject.CreateInstance<AarisVehicleLodLibrary>();
                AssetDatabase.CreateAsset(library, path);
            }
            Need(library != null && AssetDatabase.GetAssetPath(library) == path, "Could not load/create owned LOD library: " + path);
            library.version = AarisVehicleLodLibrary.CurrentVersion;
            library.vehicleTypeId = package.budget.vehicleTypeId;
            library.sourceVehicleAssetPath = package.budget.sourceVehicleAssetPath;
            library.sourceVehicleDependencyHash = package.budget.sourceVehicleDependencyHash;
            library.entries = package.entries.ToArray();
            foreach (Mesh mesh in package.generated) AssetDatabase.AddObjectToAsset(mesh, library);
            EditorUtility.SetDirty(library); AssetDatabase.SaveAssets();
            foreach (Mesh old in oldMeshes) Object.DestroyImmediate(old, true);
            foreach (Mesh mesh in package.generated) { mesh.UploadMeshData(true); EditorUtility.SetDirty(mesh); }
            AssetDatabase.SaveAssets(); AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            library = AssetDatabase.LoadAssetAtPath<AarisVehicleLodLibrary>(path);
            ValidateSaved(library); MeasureSavedBudget(library, package.budget);
        }

        public static void Bake()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "LOD bake is Editor-only outside Play Mode");
            string folder = Environment.GetEnvironmentVariable("AARIS_VEHICLE_LOD_QA_DIR");
            Need(!string.IsNullOrEmpty(folder) && Path.GetFullPath(folder).StartsWith("/tmp/", StringComparison.Ordinal), "LOD report must be under /tmp");
            Directory.CreateDirectory(folder);
            var report = new Report { unity = Application.unityVersion };
            var packages = new List<Package>(); var generated = new List<Mesh>(); int exit = 1;
            try
            {
                report.selfTests = SelfTests();
                for (int typeIndex = 0; typeIndex < TypeIds.Length; typeIndex++)
                {
                    string typeId = TypeIds[typeIndex], vehiclePath = Sources[typeIndex];
                    var package = new Package { budget = new TypeBudget { vehicleTypeId = typeId,
                        libraryPath = Output(typeId), sourceVehicleAssetPath = vehiclePath,
                        sourceVehicleDependencyHash = AssetDatabase.GetAssetDependencyHash(vehiclePath).ToString() } };
                    packages.Add(package); report.libraries.Add(package.budget);
                    foreach (Input input in Discover(vehiclePath))
                    {
                        Mesh source = input.mesh; string path = AssetDatabase.GetAssetPath(source);
                        var row = new Row { vehicleTypeId = typeId, source = path, mesh = source.name,
                            dependencyHash = AssetDatabase.GetAssetDependencyHash(path).ToString(),
                            sourceTriangles = TriangleCount(source), sourceVertices = source.vertexCount };
                        report.meshes.Add(row);
                        Choice near = new Choice { mesh = source, decision = "Protected/small source retained" }, far = near;
                        if (input.protectedSlots.Count < source.subMeshCount && row.sourceTriangles >= 96)
                        {
                            try
                            {
                                var nearChoice = AarisVehicleQemReducer.Reduce(source, input.protectedSlots, false);
                                near = new Choice { mesh = nearChoice.mesh, decision = nearChoice.decision, displacement = nearChoice.sampledSurfaceDeviation };
                                var farChoice = AarisVehicleQemReducer.Reduce(source, input.protectedSlots, true);
                                far = new Choice { mesh = farChoice.mesh, decision = farChoice.decision, displacement = farChoice.sampledSurfaceDeviation };
                                if (TriangleCount(far.mesh) >= TriangleCount(near.mesh))
                                {
                                    if (far.mesh != source && far.mesh != near.mesh) Object.DestroyImmediate(far.mesh);
                                    far = new Choice { mesh = near.mesh, decision = "LOD1 retained: no additional valid reduction", displacement = near.displacement };
                                }
                            }
                            catch (InvalidOperationException error)
                            {
                                if (near.mesh != source) Object.DestroyImmediate(near.mesh);
                                if (far.mesh != source && far.mesh != near.mesh) Object.DestroyImmediate(far.mesh);
                                near = new Choice { mesh = source, decision = "Source retained: " + error.Message }; far = near;
                            }
                        }
                        row.lod1Triangles = TriangleCount(near.mesh); row.lod2Triangles = TriangleCount(far.mesh);
                        row.lod1Vertices = near.mesh.vertexCount; row.lod2Vertices = far.mesh.vertexCount;
                        try
                        {
                            row.sourceInheritedDegenerateTriangles = AarisVehicleQemReducer.InheritedDegenerateTriangleCount(source);
                            row.lod1InheritedDegenerateTriangles = near.mesh == source ? row.sourceInheritedDegenerateTriangles : AarisVehicleQemReducer.InheritedDegenerateTriangleCount(near.mesh);
                            row.lod2InheritedDegenerateTriangles = far.mesh == near.mesh ? row.lod1InheritedDegenerateTriangles : far.mesh == source ? row.sourceInheritedDegenerateTriangles : AarisVehicleQemReducer.InheritedDegenerateTriangleCount(far.mesh);
                            row.inheritedDegenerateMeasurement = "Native imported/readable mesh data; reduced variants require exact material and all corner attributes retained";
                        }
                        catch (InvalidOperationException error) { row.inheritedDegenerateMeasurement = "Not measured: " + error.Message; }
                        row.lod1Decision = near.decision; row.lod2Decision = far.decision;
                        row.lod1SampledSurfaceDeviation = near.displacement; row.lod2SampledSurfaceDeviation = far.displacement;
                        row.sourceMeshBufferBytes = MeshBufferBytes(source);
                        row.lod1MeshBufferBytes = MeshBufferBytes(near.mesh); row.lod2MeshBufferBytes = MeshBufferBytes(far.mesh);
                        report.sourceTriangles += row.sourceTriangles; report.lod1Triangles += row.lod1Triangles; report.lod2Triangles += row.lod2Triangles;
                        package.budget.sourceTriangles += row.sourceTriangles;
                        package.budget.lod1Triangles += row.lod1Triangles; package.budget.lod2Triangles += row.lod2Triangles;
                        foreach (Mesh mesh in new[] { near.mesh, far.mesh })
                            if (mesh != source && !package.generated.Contains(mesh))
                            {
                                mesh.name = "AarisLod_" + typeId + "_" + package.entries.Count + "_" + package.generated.Count;
                                package.generated.Add(mesh); generated.Add(mesh);
                            }
                        package.entries.Add(new AarisVehicleLodLibrary.Entry { sourceMesh = source, lod1 = near.mesh, lod2 = far.mesh,
                            sourceAssetPath = path, sourceDependencyHash = row.dependencyHash, sourceTriangles = row.sourceTriangles,
                            lod1Triangles = row.lod1Triangles, lod2Triangles = row.lod2Triangles, lod1Decision = near.decision, lod2Decision = far.decision });
                    }
                    Need(package.entries.Count > 0, "No source meshes for car type " + typeId);
                }
                Need(generated.Count > 0 && report.lod1Triangles < report.sourceTriangles && report.lod2Triangles <= report.lod1Triangles,
                    "No usable fleet reduction was produced; no asset is published");
                if (!AssetDatabase.IsValidFolder(OutputDirectory)) AssetDatabase.CreateFolder("Assets/Resources/AarisVehicles", "Lods");
                foreach (Package package in packages) Publish(package);
                report.generatedMeshes = generated.Count; report.result = "PASS"; exit = 0;
            }
            catch (Exception error) { report.result = "FAIL"; report.errors.Add(error.ToString()); }
            finally
            {
                foreach (Mesh mesh in generated) if (mesh != null && !AssetDatabase.Contains(mesh)) Object.DestroyImmediate(mesh);
                File.WriteAllText(Path.Combine(folder, "vehicle-lod-evidence.json"), JsonUtility.ToJson(report, true));
            }
            Debug.Log("AARIS_VEHICLE_LOD_BAKE_" + report.result + " triangles=" + report.sourceTriangles + "/" + report.lod1Triangles + "/" + report.lod2Triangles);
            if (Application.isBatchMode) EditorApplication.Exit(exit);
            else Need(exit == 0, "Vehicle LOD bake failed; inspect private evidence");
        }

        static Mesh Grid(int resolution, bool splitMaterials, bool secondComponent)
        {
            var vertices = new List<Vector3>(); var normals = new List<Vector3>(); var uv = new List<Vector2>();
            var tangents = new List<Vector4>(); var colors = new List<Color32>();
            var left = new List<int>(); var right = new List<int>();
            for (int component = 0; component < (secondComponent ? 2 : 1); component++)
            {
                int offset = vertices.Count;
                for (int y = 0; y <= resolution; y++) for (int x = 0; x <= resolution; x++)
                {
                    vertices.Add(new Vector3(x / (float)resolution, y / (float)resolution, component * .001f));
                    normals.Add(Vector3.forward); uv.Add(new Vector2(x / (float)resolution * .1f, y / (float)resolution * .1f));
                    tangents.Add(new Vector4(1, 0, 0, 1)); colors.Add(new Color32(80, 90, 100, 255));
                }
                for (int y = 0; y < resolution; y++) for (int x = 0; x < resolution; x++)
                {
                    int a = offset + y * (resolution + 1) + x, b = a + 1, c = a + resolution + 1, d = c + 1;
                    var list = splitMaterials && x >= resolution / 2 ? right : left;
                    list.Add(a); list.Add(b); list.Add(d); list.Add(a); list.Add(d); list.Add(c);
                }
            }
            var mesh = new Mesh(); mesh.SetVertices(vertices); mesh.SetNormals(normals); mesh.SetUVs(0, uv); mesh.SetTangents(tangents); mesh.SetColors(colors);
            mesh.subMeshCount = splitMaterials ? 2 : 1; mesh.SetTriangles(left, 0);
            if (splitMaterials) mesh.SetTriangles(right, 1); mesh.RecalculateBounds(); return mesh;
        }

        static Mesh SplitTriangleAttributes(Mesh source, bool constantX)
        {
            Data data = Read(source); var p = new List<Vector3>(); var n = new List<Vector3>(); var t = new List<Vector4>();
            var uv = new List<Vector2>(); var colors = new List<Color>(); var indices = new List<int>[data.triangles.Length];
            for (int sub = 0; sub < indices.Length; sub++)
            {
                indices[sub] = new List<int>();
                foreach (int v in data.triangles[sub])
                {
                    indices[sub].Add(p.Count); Vector3 point = data.vertices[v], normal = data.normals[v]; Vector4 tangent = data.tangents[v];
                    if (constantX) { point = new Vector3(point.z, point.x, point.y); normal = Vector3.right; tangent = new Vector4(0, 1, 0, 1); }
                    p.Add(point); n.Add(normal); t.Add(tangent); uv.Add(data.uvs[0][v]); colors.Add(data.colors[v]);
                }
            }
            var mesh = new Mesh(); mesh.SetVertices(p); mesh.SetNormals(n); mesh.SetTangents(t); mesh.SetUVs(0, uv); mesh.SetColors(colors);
            mesh.subMeshCount = indices.Length; for (int sub = 0; sub < indices.Length; sub++) mesh.SetTriangles(indices[sub], sub, false);
            mesh.RecalculateBounds(); return mesh;
        }

        static int SelfTests()
        {
            int passed = 0;
            foreach (var mode in new[] { 0, 1, 2, 3 })
            {
                Mesh grid = Grid(32, mode == 3, mode == 2), source = null, reduced = null;
                try
                {
                    // Every triangle has split attribute indices. Geometrically
                    // these are still connected planes, including constant-X.
                    source = SplitTriangleAttributes(grid, mode == 1);
                    var protectedSlots = new HashSet<int>(); if (mode == 3) protectedSlots.Add(1);
                    var choice = AarisVehicleQemReducer.Reduce(source, protectedSlots, true); reduced = choice.mesh;
                    Need(reduced != source && TriangleCount(reduced) < TriangleCount(source) * .8f, "Split-seam QEM fixture did not reduce");
                    Need(reduced.subMeshCount == source.subMeshCount && reduced.bounds == source.bounds, "QEM slots/bounds changed");
                    var before = AarisVehicleQemReducer.Describe(source); var after = AarisVehicleQemReducer.Describe(reduced);
                    Need(AarisVehicleQemReducer.SameShape(before, after) && before.components == (mode == 2 || mode == 3 ? 2 : 1), "QEM changed geometric components/boundaries/Euler");
                    if (mode == 3) Need(reduced.GetIndexCount(1) == source.GetIndexCount(1), "Protected material surface was reduced");
                    Need(Finite(choice.sampledSurfaceDeviation) && choice.sampledSurfaceDeviation < .006f, "QEM surface sample error exceeded bound"); passed++;
                }
                finally
                {
                    if (reduced != null && reduced != source) Object.DestroyImmediate(reduced);
                    if (source != null) Object.DestroyImmediate(source); Object.DestroyImmediate(grid);
                }
            }
            // Real vendor sources contain a few inherited zero-area faces. They
            // must survive verbatim without excluding otherwise valid geometry.
            Mesh inheritedSource = Grid(32, false, false), inheritedReduced = null, corrupt = null;
            try
            {
                var indices = new List<int>(inheritedSource.GetTriangles(0)); indices.Add(0); indices.Add(1); indices.Add(2);
                inheritedSource.SetTriangles(indices, 0, false);
                var choice = AarisVehicleQemReducer.Reduce(inheritedSource, new HashSet<int>(), true); inheritedReduced = choice.mesh;
                Need(inheritedReduced != inheritedSource && TriangleCount(inheritedReduced) < TriangleCount(inheritedSource) * .8f,
                    "Inherited degenerates prevented valid surface reduction");
                Need(choice.inheritedDegenerateTriangles == 1 && AarisVehicleQemReducer.InheritedDegenerateTriangleCount(inheritedReduced) == 1,
                    "Inherited degenerate triangle was lost");
                AarisVehicleQemReducer.Validate(inheritedSource, inheritedReduced, .006f);
                corrupt = Object.Instantiate(inheritedReduced);
                int[] corruptIndices = corrupt.GetTriangles(0); corruptIndices[0] = corruptIndices[1]; corrupt.SetTriangles(corruptIndices, 0, false);
                bool rejected = false;
                try { AarisVehicleQemReducer.Validate(inheritedSource, corrupt, .006f); }
                catch (InvalidOperationException error) { rejected = error.Message.Contains("Inherited degenerate"); }
                Need(rejected, "Newly introduced degenerate face was accepted");
                Object.DestroyImmediate(corrupt); corrupt = Object.Instantiate(inheritedReduced);
                int[] retained = corrupt.GetTriangles(0); Vector3[] positions = corrupt.vertices; Vector2[] uv = corrupt.uv;
                bool changed = false;
                for (int i = 0; i < retained.Length; i += 3)
                    if (Vector3.Cross(positions[retained[i + 1]] - positions[retained[i]], positions[retained[i + 2]] - positions[retained[i]]).sqrMagnitude <= 1e-20f)
                    { uv[retained[i]] += Vector2.one * .001f; changed = true; break; }
                Need(changed, "Retained-degenerate attribute fixture missing"); corrupt.uv = uv; rejected = false;
                try { AarisVehicleQemReducer.Validate(inheritedSource, corrupt, .006f); }
                catch (InvalidOperationException error) { rejected = error.Message.Contains("Inherited degenerate"); }
                Need(rejected, "Inherited degenerate corner attributes changed without rejection"); passed++;
            }
            finally
            {
                if (corrupt != null) Object.DestroyImmediate(corrupt);
                if (inheritedReduced != null && inheritedReduced != inheritedSource) Object.DestroyImmediate(inheritedReduced);
                Object.DestroyImmediate(inheritedSource);
            }
            Mesh high = Grid(8, false, false), low = Grid(4, false, false), unknown = Grid(3, false, false);
            var library = ScriptableObject.CreateInstance<AarisVehicleLodLibrary>();
            var otherLibrary = ScriptableObject.CreateInstance<AarisVehicleLodLibrary>();
            GameObject root = new GameObject("LOD lifecycle invariant"), otherRoot = new GameObject("LOD type isolation invariant");
            try
            {
                low.bounds = high.bounds;
                library.vehicleTypeId = "Hatchback";
                library.entries = new[] { new AarisVehicleLodLibrary.Entry { sourceMesh = high, lod1 = low, lod2 = low,
                    sourceTriangles = TriangleCount(high), lod1Triangles = TriangleCount(low), lod2Triangles = TriangleCount(low) } };
                var filter = root.AddComponent<MeshFilter>(); filter.sharedMesh = high; var renderer = root.AddComponent<MeshRenderer>();
                AarisVehicleMeshLod.SetLibraryForEditorEvidence(library); var runtime = new AarisVehicleMeshLod(root, "Hatchback");
                unknown.bounds = high.bounds; otherLibrary.vehicleTypeId = "SUV";
                otherLibrary.entries = new[] { new AarisVehicleLodLibrary.Entry { sourceMesh = high, lod1 = unknown, lod2 = unknown,
                    sourceTriangles = TriangleCount(high), lod1Triangles = TriangleCount(unknown), lod2Triangles = TriangleCount(unknown) } };
                AarisVehicleMeshLod.SetLibraryForEditorEvidence(otherLibrary);
                var otherFilter = otherRoot.AddComponent<MeshFilter>(); otherFilter.sharedMesh = high; otherRoot.AddComponent<MeshRenderer>();
                var otherRuntime = new AarisVehicleMeshLod(otherRoot, "SUV"); otherRuntime.Sample(30f * 30f, false);
                Need(otherFilter.sharedMesh == unknown, "Per-type lookup selected another vehicle library");
                runtime.Sample(30f * 30f, false); Need(filter.sharedMesh == low && runtime.TargetLevel == 1, "Distance did not select LOD1");
                Need(otherFilter.sharedMesh == unknown, "One car type changed another car type's mesh"); passed++;
                runtime.Sample(25f * 25f, false); Need(filter.sharedMesh == low, "Return hysteresis failed");
                runtime.Sample(60f * 60f, true); Need(filter.sharedMesh == high, "Driver force-close failed");
                renderer.enabled = false; runtime.Sample(60f * 60f, false); Need(filter.sharedMesh == high, "Hidden renderer changed unnecessarily");
                renderer.enabled = true; runtime.Sample(60f * 60f, false); Need(filter.sharedMesh == low, "Re-enabled renderer was not updated");
                filter.sharedMesh = unknown; runtime.Restore(); Need(filter.sharedMesh == unknown, "Later external geometry was overwritten"); passed++;
            }
            finally
            {
                AarisVehicleMeshLod.SetLibraryForEditorEvidence(null); Object.DestroyImmediate(root); Object.DestroyImmediate(otherRoot);
                Object.DestroyImmediate(library); Object.DestroyImmediate(otherLibrary);
                Object.DestroyImmediate(high); Object.DestroyImmediate(low); Object.DestroyImmediate(unknown);
            }
            return passed;
        }
    }
}
#endif
