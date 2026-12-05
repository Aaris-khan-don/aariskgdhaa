#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>Bounded shading refresh of already-saved district meshes. No scene mutation.</summary>
    public static class AarisArchitectureHlodRefresh
    {
        const string Main = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string Folder = "Assets/AarisWorld/Surfaces/MobileHlod/";
        const string Trim = "Assets/AarisWorld/Generated/BattleRoyaleHomes/Trim.mat";
        const string Timber = "Assets/AarisWorld/Generated/BattleRoyaleHomes/Timber.mat";
        const string Work = "/tmp/aaris-world-upgrade/hlod-visual-refresh";
        static bool busy;

        [Serializable] public sealed class Item
        {
            public string name, path, mode, sourceHash, metadataHash, candidateHash, savedHash, identity;
            public string[] materials;
            public int verticesBefore, verticesRebuilt, verticesAfter, unusedBefore, unusedRebuilt, draws;
            public int[] indicesBefore, indicesAfter;
            public long trianglesBefore, trianglesAfter, vertexBytesBefore, vertexBytesAfter;
            public int changedReferencedColors, reroutedTriangles, cabinMembers;
            public float maximumRgbDelta;
            public bool fullGeometryMultisetPreserved, alphaPreserved, nativeReadbackPassed;
            public FloorRoute[] floors;
        }
        [Serializable] public sealed class FloorRoute
        {
            public string house, sourceMesh;
            public Vector3 worldFloorCenter;
            public float width, depth, maximumFloorHeightError;
            public int variant, routedTriangles;
        }
        sealed class CabinFloor
        {
            internal AarisBattleRoyaleHouseGeometry.Specification spec;
            internal Matrix4x4 proxyToSource;
            internal FloorRoute evidence;
        }
        [Serializable] public sealed class Report
        {
            public string status, reason, observedUtc, sourceFingerprint, previewFingerprint, sceneHash, backupFolder;
            public string scope = "Saved HLOD mesh shading only; no scene, collider, material, draw-slot, bound or triangle-budget increase; device FPS not measured.";
            public Item[] items;
            public int colorOnlyGroups, cabinMaterialGroups, alreadyCurrentGroups;
            public long verticesBefore, verticesAfter, trianglesBefore, trianglesAfter, vertexBytesBefore, vertexBytesAfter;
            public int drawsBefore, drawsAfter;
            public bool sceneUnchanged;
        }
        sealed class Change : IDisposable
        {
            internal Mesh saved, candidate;
            internal Item row;
            public void Dispose() { if (candidate != null) Object.DestroyImmediate(candidate); }
        }
        sealed class Plan : IDisposable
        {
            internal Report report;
            internal List<Change> changes = new List<Change>();
            public void Dispose() { foreach (Change change in changes) change.Dispose(); }
        }
        sealed class Channel
        {
            internal VertexAttribute attribute;
            internal VertexAttributeFormat format;
            internal int stream, offset, bytes, dimension;
        }
        sealed class Data
        {
            internal int vertexCount;
            internal byte[][] streams;
            internal int[] strides;
            internal int[][] indices;
            internal Channel[] channels;
            internal Color[] colors;
            internal Vector3[] positions;
            internal Vector3[] normals;
            internal Vector2[] uv;
            internal VertexAttributeDescriptor[] descriptors;
            internal Bounds bounds;
            internal IndexFormat indexFormat;
            internal bool readable;
            internal long VertexBytes => streams.Sum(b => (long)b.Length);
            internal Channel Color => channels.Single(c => c.attribute == VertexAttribute.Color);
            internal int ReferencedCount => indices.SelectMany(a => a).Distinct().Count();
            internal Data(Mesh mesh)
            {
                vertexCount = mesh.vertexCount; bounds = mesh.bounds; indexFormat = mesh.indexFormat; readable = mesh.isReadable;
                descriptors = mesh.GetVertexAttributes();
                channels = descriptors.Select(d => new Channel { attribute = d.attribute, format = d.format, dimension = d.dimension,
                    stream = d.stream, offset = mesh.GetVertexAttributeOffset(d.attribute), bytes = FormatBytes(d.format) * d.dimension }).ToArray();
                Check(channels.Any(c => c.attribute == VertexAttribute.Color && c.format == VertexAttributeFormat.Float32 && c.dimension == 4), "EXPECTED_FLOAT32_COLOR4");
                Check(channels.Any(c => c.attribute == VertexAttribute.TexCoord0 && c.format == VertexAttributeFormat.Float32 && c.dimension == 2), "EXPECTED_FLOAT32_UV0_2");
                using (Mesh.MeshDataArray array = MeshUtility.AcquireReadOnlyMeshData(mesh))
                {
                    Mesh.MeshData data = array[0]; streams = new byte[mesh.vertexBufferCount][]; strides = new int[streams.Length];
                    for (int s = 0; s < streams.Length; s++) { strides[s] = mesh.GetVertexBufferStride(s); streams[s] = data.GetVertexData<byte>(s).ToArray(); }
                    indices = new int[data.subMeshCount][];
                    for (int s = 0; s < indices.Length; s++)
                    {
                        Check(data.GetSubMesh(s).topology == MeshTopology.Triangles, "TRIANGLE_TOPOLOGY_REQUIRED");
                        using (var values = new NativeArray<int>(data.GetSubMesh(s).indexCount, Allocator.Temp))
                        { data.GetIndices(values, s, true); indices[s] = values.ToArray(); }
                    }
                    using (var values = new NativeArray<Vector3>(vertexCount, Allocator.Temp)) { data.GetVertices(values); positions = values.ToArray(); }
                    using (var values = new NativeArray<Vector3>(vertexCount, Allocator.Temp)) { data.GetNormals(values); normals = values.ToArray(); }
                    using (var values = new NativeArray<Color>(vertexCount, Allocator.Temp)) { data.GetColors(values); colors = values.ToArray(); }
                    using (var values = new NativeArray<Vector2>(vertexCount, Allocator.Temp)) { data.GetUVs(0, values); uv = values.ToArray(); }
                }
            }
        }
        sealed class Triangle
        {
            internal int material, a, b, c;
            internal int At(int i) => i == 0 ? a : i == 1 ? b : c;
        }
        static void Check(bool condition, string reason)
        { if (!condition) throw new InvalidOperationException("AARIS_HLOD_VISUAL_" + reason); }
        static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        static string Hash(byte[] bytes) { using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(bytes)); }
        static string HashText(string text) => Hash(Encoding.UTF8.GetBytes(text));
        static string HashFile(string path) { using (var sha = SHA256.Create()) using (var stream = File.OpenRead(path)) return Hex(sha.ComputeHash(stream)); }
        static string F(float f) => f.ToString("R", CultureInfo.InvariantCulture);
        static int FormatBytes(VertexAttributeFormat format)
        {
            switch (format)
            {
                case VertexAttributeFormat.Float32: case VertexAttributeFormat.UInt32: case VertexAttributeFormat.SInt32: return 4;
                case VertexAttributeFormat.Float16: case VertexAttributeFormat.UNorm16: case VertexAttributeFormat.SNorm16:
                case VertexAttributeFormat.UInt16: case VertexAttributeFormat.SInt16: return 2;
                case VertexAttributeFormat.UNorm8: case VertexAttributeFormat.SNorm8:
                case VertexAttributeFormat.UInt8: case VertexAttributeFormat.SInt8: return 1;
                default: throw new InvalidOperationException("Unsupported native vertex format: " + format);
            }
        }
        static bool SameLayout(Data a, Data b) => a.channels.Length == b.channels.Length && a.channels.Zip(b.channels, (x, y) =>
            x.attribute == y.attribute && x.format == y.format && x.dimension == y.dimension).All(v => v);
        static bool SameVertex(Data a, int ai, Data b, int bi, bool includeRgb, bool includeUv0)
        {
            for (int channel = 0; channel < a.channels.Length; channel++)
            {
                Channel x = a.channels[channel], y = b.channels[channel];
                if (!includeUv0 && x.attribute == VertexAttribute.TexCoord0) continue;
                int start = !includeRgb && x.attribute == VertexAttribute.Color ? 12 : 0;
                for (int n = start; n < x.bytes; n++)
                    if (a.streams[x.stream][ai * a.strides[x.stream] + x.offset + n] != b.streams[y.stream][bi * b.strides[y.stream] + y.offset + n]) return false;
            }
            return true;
        }
        static string MeshHash(Data data)
        {
            var text = new StringBuilder();
            text.Append(data.vertexCount).Append('|').Append(data.indexFormat).Append('|').Append(data.readable).Append('|').Append(JsonUtility.ToJson(data.bounds));
            foreach (Channel c in data.channels) text.Append('|').Append(c.attribute).Append(':').Append(c.format).Append(':').Append(c.dimension).Append(':').Append(c.stream).Append(':').Append(c.offset);
            foreach (byte[] bytes in data.streams) text.Append('|').Append(Hash(bytes));
            foreach (int[] values in data.indices) { var bytes = new byte[values.Length * 4]; Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length); text.Append('|').Append(Hash(bytes)); }
            return HashText(text.ToString());
        }
        static float RgbDelta(Color a, Color b) => Mathf.Max(Mathf.Abs(a.r - b.r), Mathf.Max(Mathf.Abs(a.g - b.g), Mathf.Abs(a.b - b.b)));
        static bool IndexedSame(Data saved, Data current, bool includeRgb)
        {
            if (!SameLayout(saved, current) || saved.indices.Length != current.indices.Length) return false;
            for (int s = 0; s < saved.indices.Length; s++)
            {
                if (saved.indices[s].Length != current.indices[s].Length) return false;
                for (int i = 0; i < saved.indices[s].Length; i++)
                    if (!SameVertex(saved, saved.indices[s][i], current, current.indices[s][i], includeRgb, true)) return false;
            }
            return true;
        }
        static Mesh ColorOnly(Mesh savedMesh, Data saved, Data current, Item row)
        {
            Check(IndexedSame(saved, current, false), "COLOR_ONLY_GEOMETRY_CHANGED");
            var mapping = Enumerable.Repeat(-1, saved.vertexCount).ToArray();
            for (int s = 0; s < saved.indices.Length; s++) for (int i = 0; i < saved.indices[s].Length; i++)
            {
                int a = saved.indices[s][i], b = current.indices[s][i];
                if (mapping[a] >= 0) Check(current.colors[mapping[a]].Equals(current.colors[b]), "ONE_SAVED_VERTEX_HAS_CONFLICTING_CURRENT_COLORS");
                mapping[a] = b;
            }
            Mesh candidate = Object.Instantiate(savedMesh);
            try
            {
                Channel target = saved.Color, source = current.Color; byte[] buffer = (byte[])saved.streams[target.stream].Clone();
                for (int i = 0; i < mapping.Length; i++) if (mapping[i] >= 0)
                {
                    int b = mapping[i]; float delta = RgbDelta(saved.colors[i], current.colors[b]);
                    if (delta > 0) row.changedReferencedColors++;
                    row.maximumRgbDelta = Mathf.Max(row.maximumRgbDelta, delta);
                    Buffer.BlockCopy(current.streams[source.stream], b * current.strides[source.stream] + source.offset,
                        buffer, i * saved.strides[target.stream] + target.offset, target.bytes);
                }
                candidate.SetVertexBufferData(buffer, 0, 0, buffer.Length, target.stream, MeshUpdateFlags.DontRecalculateBounds);
                Data written = new Data(candidate);
                Check(IndexedSame(written, current, true), "COLOR_ONLY_CURRENT_SOURCE_READBACK_MISMATCH");
                Check(written.vertexCount == saved.vertexCount && written.VertexBytes == saved.VertexBytes &&
                    written.indices.Zip(saved.indices, (a, b) => a.SequenceEqual(b)).All(v => v), "COLOR_ONLY_CHANGED_GEOMETRY_BUDGET");
                row.fullGeometryMultisetPreserved = row.alphaPreserved = true;
                row.mode = row.changedReferencedColors > 0 ? "color_only_existing_vertex_layout" : "already_current";
                return candidate;
            }
            catch { Object.DestroyImmediate(candidate); throw; }
        }
        static ulong Mix(ulong hash, byte value) { unchecked { return (hash ^ value) * 1099511628211UL; } }
        static ulong VertexKey(Data data, int vertex)
        {
            ulong hash = 1469598103934665603UL;
            foreach (Channel channel in data.channels)
            {
                if (channel.attribute == VertexAttribute.TexCoord0) continue;
                int start = channel.attribute == VertexAttribute.Color ? 12 : 0;
                int offset = vertex * data.strides[channel.stream] + channel.offset;
                for (int n = start; n < channel.bytes; n++) hash = Mix(hash, data.streams[channel.stream][offset + n]);
            }
            return hash;
        }
        static bool CycleLess(ulong a, ulong b, ulong c, ulong x, ulong y, ulong z) => a < x || (a == x && (b < y || (b == y && c < z)));
        static ulong TriangleKey(ulong a, ulong b, ulong c)
        {
            // Cyclic rotations preserve winding. Hash collisions are resolved by complete vertex-byte comparisons below.
            ulong oa = a, ob = b, oc = c;
            if (CycleLess(ob, oc, oa, a, b, c)) { a = ob; b = oc; c = oa; }
            if (CycleLess(oc, oa, ob, a, b, c)) { a = oc; b = oa; c = ob; }
            ulong hash = 1469598103934665603UL;
            for (int i = 0; i < 8; i++) hash = Mix(hash, (byte)(a >> (i * 8)));
            for (int i = 0; i < 8; i++) hash = Mix(hash, (byte)(b >> (i * 8)));
            for (int i = 0; i < 8; i++) hash = Mix(hash, (byte)(c >> (i * 8)));
            return hash;
        }
        static int MatchRotation(Data old, Triangle a, Data current, Triangle b, bool includeUv0)
        {
            for (int rotation = 0; rotation < 3; rotation++)
                if (SameVertex(old, a.a, current, b.At(rotation), false, includeUv0) &&
                    SameVertex(old, a.b, current, b.At((rotation + 1) % 3), false, includeUv0) &&
                    SameVertex(old, a.c, current, b.At((rotation + 2) % 3), false, includeUv0)) return rotation;
            return -1;
        }
        static bool IsApprovedFloorUvChange(Data old, Triangle a, Data current, Triangle b, int rotation, CabinFloor[] floors)
        {
            foreach (CabinFloor floor in floors)
            {
                float offset = floor.spec.variant * .29f, maximumError = 0;
                bool matches = true;
                for (int i = 0; i < 3; i++)
                {
                    int av = a.At(i), bv = b.At((rotation + i) % 3);
                    Vector3 local = (floor.proxyToSource.MultiplyPoint3x4(current.positions[bv]) - floor.spec.localOrigin) * floor.spec.scale;
                    maximumError = Mathf.Max(maximumError, Mathf.Abs(local.y));
                    if (Mathf.Abs(local.y) > .002f || Mathf.Abs(local.x) > floor.evidence.width * .5f + .002f || Mathf.Abs(local.z) > floor.evidence.depth * .5f + .002f ||
                        old.normals[av].y < .99f || Mathf.Abs(old.positions[av].y - old.positions[a.a].y) > .0001f ||
                        Mathf.Abs(old.uv[av].x - current.uv[bv].x) > .0001f ||
                        Mathf.Abs(current.uv[bv].y - old.uv[av].y * .8f - offset) > .0001f) { matches = false; break; }
                }
                if (!matches) continue;
                floor.evidence.routedTriangles++; floor.evidence.maximumFloorHeightError = Mathf.Max(floor.evidence.maximumFloorHeightError, maximumError);
                return true;
            }
            return false;
        }
        static CabinFloor[] ReadCabinFloors(List<AarisChunkHlodBaker.Source> sources, Vector3 proxyOrigin, StringBuilder fingerprint)
        {
            var cabins = sources.Where(s => AssetDatabase.GetAssetPath(s.mesh).Contains("/ForestCabin_")).ToArray();
            if (cabins.Length == 0) return Array.Empty<CabinFloor>();
            var recipe = AarisBattleRoyaleHouseBaker.PreviousReceipt();
            Check(recipe != null && recipe.houses != null && recipe.houses.Length == 83 && !string.IsNullOrEmpty(recipe.previewFingerprint) && recipe.previewFingerprint.Length >= 12 &&
                (recipe.status == "authored_pending_native_visual_and_traversal_review" || recipe.status == "houses_saved_pending_hlod_refresh"), "CURRENT_SAVED_CABIN_RECIPE_REQUIRED");
            var result = new List<CabinFloor>();
            foreach (var source in cabins)
            {
                string name = new SerializedObject(source.member).FindProperty("stagedVisualName").stringValue;
                var matches = recipe.houses.Where(h => h.name == name).ToArray();
                Check(matches.Length == 1 && matches[0].specification != null && matches[0].specification.style == 2, "CABIN_RECIPE_IDENTITY_MISMATCH");
                var house = matches[0]; var spec = house.specification;
                string path = AssetDatabase.GetAssetPath(source.mesh);
                Check(path == "Assets/AarisWorld/Generated/BattleRoyaleHomes/Geometry_" + recipe.previewFingerprint.Substring(0, 12) + "/ForestCabin_" + house.geometryKey + "_LOD2.asset", "CABIN_RECIPE_MESH_PROVENANCE_MISMATCH");
                fingerprint.AppendLine(name + "|" + house.geometryKey + "|" + JsonUtility.ToJson(spec));
                result.Add(new CabinFloor { spec = spec, proxyToSource = source.renderer.worldToLocalMatrix * Matrix4x4.Translate(proxyOrigin),
                    evidence = new FloorRoute { house = name, sourceMesh = path, worldFloorCenter = source.renderer.transform.TransformPoint(spec.localOrigin),
                        width = spec.width - .42f, depth = spec.depth - .42f, variant = spec.variant } });
            }
            return result.ToArray();
        }
        static void ProveCabinTransfer(Data old, Data current, string[] materials, Item row, CabinFloor[] floors)
        {
            Check(SameLayout(old, current), "UNREVIEWED_VERTEX_CHANNEL_LAYOUT_CHANGE");
            int trim = Array.IndexOf(materials, Trim), timber = Array.IndexOf(materials, Timber);
            Check(trim >= 0 && timber >= 0 && row.cabinMembers > 0, "ONLY_EXISTING_CABIN_TIMBER_TRANSFER_ALLOWED");
            int transferredIndices = 24 * row.cabinMembers; // The LOD2 ground top is four existing quads per cabin.
            for (int s = 0; s < old.indices.Length; s++)
            {
                int expected = s == trim ? -transferredIndices : s == timber ? transferredIndices : 0;
                Check(current.indices[s].Length - old.indices[s].Length == expected, "UNREVIEWED_PER_MATERIAL_TRIANGLE_TRANSFER");
            }
            ulong[] oldKeys = Enumerable.Range(0, old.vertexCount).Select(v => VertexKey(old, v)).ToArray();
            ulong[] newKeys = Enumerable.Range(0, current.vertexCount).Select(v => VertexKey(current, v)).ToArray();
            var bag = new Dictionary<ulong, List<Triangle>>();
            for (int s = 0; s < old.indices.Length; s++) for (int i = 0; i < old.indices[s].Length; i += 3)
            {
                var triangle = new Triangle { material = s, a = old.indices[s][i], b = old.indices[s][i + 1], c = old.indices[s][i + 2] };
                ulong key = TriangleKey(oldKeys[triangle.a], oldKeys[triangle.b], oldKeys[triangle.c]);
                if (!bag.TryGetValue(key, out var bucket)) bag.Add(key, bucket = new List<Triangle>());
                bucket.Add(triangle);
            }
            for (int s = 0; s < current.indices.Length; s++) for (int i = 0; i < current.indices[s].Length; i += 3)
            {
                var triangle = new Triangle { material = s, a = current.indices[s][i], b = current.indices[s][i + 1], c = current.indices[s][i + 2] };
                ulong key = TriangleKey(newKeys[triangle.a], newKeys[triangle.b], newKeys[triangle.c]);
                Check(bag.TryGetValue(key, out var bucket), "TRIANGLE_GEOMETRY_OR_WINDING_CHANGED");
                int match = -1;
                for (int k = 0; k < bucket.Count; k++) if (bucket[k].material == s && MatchRotation(old, bucket[k], current, triangle, true) >= 0) { match = k; break; }
                if (match < 0 && s == timber)
                    for (int k = 0; k < bucket.Count; k++) if (bucket[k].material == trim)
                    {
                        int rotation = MatchRotation(old, bucket[k], current, triangle, false);
                        if (rotation >= 0 && IsApprovedFloorUvChange(old, bucket[k], current, triangle, rotation, floors)) { match = k; row.reroutedTriangles++; break; }
                    }
                Check(match >= 0, "TRIANGLE_ATTRIBUTE_OR_UNAPPROVED_MATERIAL_CHANGE");
                bucket.RemoveAt(match); if (bucket.Count == 0) bag.Remove(key);
            }
            Check(bag.Count == 0 && row.reroutedTriangles == 8 * row.cabinMembers && floors.All(f => f.evidence.routedTriangles == 8), "CABIN_TRIANGLE_MULTISET_NOT_EXACT");
            row.fullGeometryMultisetPreserved = row.alphaPreserved = true;
        }
        /// <summary>Remove only unreferenced vertices, keeping every indexed attribute byte and triangle.</summary>
        internal static Mesh CompactUnused(Mesh source)
        {
            Data data = new Data(source); var used = new bool[data.vertexCount];
            foreach (int[] indices in data.indices) foreach (int index in indices) used[index] = true;
            var remap = new int[data.vertexCount]; int count = 0;
            for (int i = 0; i < remap.Length; i++) remap[i] = used[i] ? count++ : -1;
            var result = new Mesh { indexFormat = source.indexFormat, name = source.name };
            try
            {
                result.SetVertexBufferParams(count, data.descriptors);
                for (int stream = 0; stream < data.streams.Length; stream++)
                {
                    int stride = data.strides[stream]; Check(result.GetVertexBufferStride(stream) == stride, "COMPACTION_VERTEX_STRIDE_CHANGED");
                    var packed = new byte[count * stride];
                    for (int i = 0; i < used.Length; i++) if (used[i]) Buffer.BlockCopy(data.streams[stream], i * stride, packed, remap[i] * stride, stride);
                    result.SetVertexBufferData(packed, 0, 0, packed.Length, stream, MeshUpdateFlags.DontRecalculateBounds);
                }
                result.subMeshCount = data.indices.Length;
                for (int s = 0; s < data.indices.Length; s++) result.SetIndices(data.indices[s].Select(i => remap[i]).ToArray(), MeshTopology.Triangles, s, false);
                result.bounds = data.bounds;
                Check(IndexedSame(new Data(result), data, true), "COMPACTION_CHANGED_INDEXED_ATTRIBUTE_BYTES");
                return result;
            }
            catch { Object.DestroyImmediate(result); throw; }
        }
        static Scene ReadMain()
        {
            Check(!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling && !EditorApplication.isUpdating, "EDITOR_BUSY");
            for (int i = 0; i < SceneManager.sceneCount; i++) Check(!SceneManager.GetSceneAt(i).isDirty, "PRESERVE_UNSAVED_SCENE");
            Scene main = SceneManager.GetSceneByPath(Main); Check(main.IsValid() && main.isLoaded, "OPEN_SAVED_MAIN_SCENE"); return main;
        }
        static Plan Prepare()
        {
            Scene main = ReadMain(); var plan = new Plan();
            try
            {
                var report = plan.report = new Report { status = "preview_only_no_assets_changed", observedUtc = DateTime.UtcNow.ToString("O"), sceneHash = HashFile(Main) };
                var fingerprints = new StringBuilder(report.sceneHash);
                AarisChunkHlodGroup[] groups = main.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<AarisChunkHlodGroup>(true)).OrderBy(g => g.name, StringComparer.Ordinal).ToArray();
                Check(groups.Length == 22, "EXPECTED_22_SAVED_GROUPS");
                var colliders = new List<MeshCollider>();
                for (int i = 0; i < SceneManager.sceneCount; i++) colliders.AddRange(SceneManager.GetSceneAt(i).GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<MeshCollider>(true)));
                foreach (AarisChunkHlodGroup group in groups)
                {
                    var serialized = new SerializedObject(group); var proxy = serialized.FindProperty("proxy").objectReferenceValue as MeshRenderer;
                    var members = serialized.FindProperty("members");
                    Check(proxy != null && proxy.transform.rotation == Quaternion.identity && proxy.transform.lossyScale == Vector3.one &&
                        proxy.TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh != null && members.arraySize >= 2, "INVALID_PROXY_" + group.name);
                    // The out local in the condition above is definitely assigned only after the successful check.
                    Mesh saved = proxy.GetComponent<MeshFilter>().sharedMesh; string path = AssetDatabase.GetAssetPath(saved);
                    Check(path.StartsWith(Folder, StringComparison.Ordinal) && File.Exists(path) && !EditorUtility.IsDirty(saved), "PRESERVE_NATIVE_PROXY_ASSET");
                    Check(!plan.changes.Any(c => c.row.path == path), "PROXY_ASSET_SHARED_BY_MULTIPLE_GROUPS");
                    Check(saved.isReadable && !colliders.Any(c => c.sharedMesh == saved), "PRESERVE_READABILITY_AND_COLLIDER_BINDINGS");
                    var sources = new List<AarisChunkHlodBaker.Source>();
                    for (int i = 0; i < members.arraySize; i++)
                    {
                        var member = members.GetArrayElementAtIndex(i).objectReferenceValue as AarisChunkFallbackVisibility;
                        Check(AarisChunkHlodBaker.TryReadSilhouette(member, out var source), "INVALID_NATIVE_MEMBER");
                        Check(!EditorUtility.IsDirty(source.mesh), "PRESERVE_DIRTY_SOURCE_MESH"); sources.Add(source);
                        Matrix4x4 matrix = source.renderer.localToWorldMatrix;
                        fingerprints.AppendLine(AssetDatabase.GetAssetPath(source.mesh) + "|" + AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(source.mesh)) + "|" + string.Join(",", Enumerable.Range(0, 16).Select(k => F(matrix[k]))));
                    }
                    Material[] materials = proxy.sharedMaterials;
                    Check(materials.Length == saved.subMeshCount && materials.Distinct().Count() == materials.Length && new HashSet<Material>(sources.SelectMany(s => s.materials)).SetEquals(materials), "MATERIAL_SLOT_SET_CHANGED");
                    Mesh currentMesh = AarisChunkHlodBaker.Combine(sources, materials, proxy.transform.position);
                    Check(currentMesh != null, "CURRENT_SOURCE_COMBINE_FAILED");
                    try
                    {
                        Data old = new Data(saved), current = new Data(currentMesh);
                        var row = new Item { name = group.name, path = path, sourceHash = HashFile(path), metadataHash = HashFile(path + ".meta"), identity = GlobalObjectId.GetGlobalObjectIdSlow(saved).ToString(),
                            materials = materials.Select(AssetDatabase.GetAssetPath).ToArray(), verticesBefore = old.vertexCount, verticesRebuilt = current.vertexCount,
                            unusedBefore = old.vertexCount - old.ReferencedCount, unusedRebuilt = current.vertexCount - current.ReferencedCount, draws = materials.Length,
                            indicesBefore = old.indices.Select(a => a.Length).ToArray(), indicesAfter = current.indices.Select(a => a.Length).ToArray(),
                            trianglesBefore = old.indices.Sum(a => (long)a.Length / 3), trianglesAfter = current.indices.Sum(a => (long)a.Length / 3), vertexBytesBefore = old.VertexBytes,
                            cabinMembers = sources.Count(s => AssetDatabase.GetAssetPath(s.mesh).Contains("/ForestCabin_")) };
                        Check(row.trianglesAfter == row.trianglesBefore && old.indices.Length == current.indices.Length && old.bounds.Equals(current.bounds), "GEOMETRY_BUDGET_OR_BOUNDS_CHANGED");
                        CabinFloor[] floors = ReadCabinFloors(sources, proxy.transform.position, fingerprints);
                        row.floors = floors.Select(f => f.evidence).ToArray();
                        var change = new Change { saved = saved, row = row }; plan.changes.Add(change);
                        Mesh candidate;
                        if (IndexedSame(old, current, false)) candidate = ColorOnly(saved, old, current, row);
                        else
                        {
                            ProveCabinTransfer(old, current, row.materials, row, floors);
                            candidate = CompactUnused(currentMesh); row.mode = "cabin_ground_floor_transfer_compact_unused";
                        }
                        change.candidate = candidate;
                        Data after = new Data(candidate); row.verticesAfter = after.vertexCount; row.vertexBytesAfter = after.VertexBytes;
                        Check(after.vertexCount <= old.vertexCount && after.VertexBytes <= old.VertexBytes && after.readable == old.readable &&
                            after.indexFormat == old.indexFormat && after.bounds.Equals(old.bounds) && IndexedSame(after, current, true), "CANDIDATE_BUDGET_OR_SOURCE_IDENTITY_FAILED");
                        row.candidateHash = MeshHash(after);
                        fingerprints.AppendLine(row.path + "|" + row.sourceHash + "|" + row.metadataHash + "|" + row.identity + "|" + string.Join(",", row.materials));
                    }
                    finally { Object.DestroyImmediate(currentMesh); }
                }
                report.items = plan.changes.Select(c => c.row).ToArray();
                report.sourceFingerprint = HashText(fingerprints.ToString()); report.previewFingerprint = HashText(report.sourceFingerprint + "|" + string.Join("|", report.items.Select(r => r.candidateHash)));
                report.colorOnlyGroups = report.items.Count(r => r.mode == "color_only_existing_vertex_layout");
                report.cabinMaterialGroups = report.items.Count(r => r.mode == "cabin_ground_floor_transfer_compact_unused");
                report.alreadyCurrentGroups = report.items.Count(r => r.mode == "already_current");
                report.verticesBefore = report.items.Sum(r => (long)r.verticesBefore); report.verticesAfter = report.items.Sum(r => (long)r.verticesAfter);
                report.trianglesBefore = report.items.Sum(r => r.trianglesBefore); report.trianglesAfter = report.items.Sum(r => r.trianglesAfter);
                report.vertexBytesBefore = report.items.Sum(r => r.vertexBytesBefore); report.vertexBytesAfter = report.items.Sum(r => r.vertexBytesAfter);
                report.drawsBefore = report.drawsAfter = report.items.Sum(r => r.draws);
                Check(HashFile(Main) == report.sceneHash && report.items.All(r => HashFile(r.path) == r.sourceHash && HashFile(r.path + ".meta") == r.metadataHash), "PREVIEW_CHANGED_SOURCE_BYTES");
                return plan;
            }
            catch (Exception error)
            {
                if (plan.report != null)
                {
                    plan.report.items = plan.changes.Select(c => c.row).ToArray(); plan.report.status = "preview_failed_no_assets_changed";
                    plan.report.reason = error.GetType().Name + ": " + error.Message; Write(Work, "preview-failure.json", plan.report);
                }
                plan.Dispose(); throw;
            }
        }
        static void Write(string folder, string name, Report report)
        { Directory.CreateDirectory(folder); File.WriteAllText(Path.Combine(folder, name), JsonUtility.ToJson(report, true)); }
        [MenuItem("Aaris/World Art/Preview bounded HLOD shading refresh")]
        public static void Preview()
        {
            Check(!busy, "ALREADY_RUNNING"); busy = true;
            try { using (Plan plan = Prepare()) { Write(Work, "preview.json", plan.report); Debug.Log("AARIS_HLOD_VISUAL_PREVIEW " + plan.report.previewFingerprint); } }
            finally { busy = false; }
        }
        static void ApplyPrepared(Plan plan, string folder)
        {
            Report report = plan.report; Check(!File.Exists(Path.Combine(folder, "receipt.json")), "EXISTING_RECEIPT_REQUIRES_REVIEW");
            report.backupFolder = Path.Combine(folder, "backup_" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ"));
            foreach (Change change in plan.changes.Where(c => c.row.mode != "already_current")) foreach (string path in new[] { change.row.path, change.row.path + ".meta" })
            {
                string backup = Path.Combine(report.backupFolder, path); Directory.CreateDirectory(Path.GetDirectoryName(backup)); File.Copy(path, backup, false);
                Check(HashFile(path) == HashFile(backup), "BACKUP_HASH_MISMATCH");
            }
            report.status = "backed_up_before_first_mesh_write"; Write(folder, "receipt.json", report);
            try
            {
                foreach (Change change in plan.changes)
                {
                    if (change.row.mode != "already_current")
                    {
                        change.candidate.name = change.saved.name; EditorUtility.CopySerialized(change.candidate, change.saved);
                        Check(MeshHash(new Data(change.saved)) == change.row.candidateHash && GlobalObjectId.GetGlobalObjectIdSlow(change.saved).ToString() == change.row.identity, "NATIVE_MESH_READBACK_OR_FILEID_CHANGED");
                        EditorUtility.SetDirty(change.saved); AssetDatabase.SaveAssetIfDirty(change.saved);
                    }
                    Check(HashFile(change.row.path + ".meta") == change.row.metadataHash, "MESH_GUID_CHANGED");
                    change.row.nativeReadbackPassed = true; change.row.savedHash = HashFile(change.row.path);
                }
                Check(HashFile(Main) == report.sceneHash && !SceneManager.GetSceneByPath(Main).isDirty, "SCENE_CHANGED");
                report.sceneUnchanged = true; report.status = "refreshed_pending_native_visual_review"; Write(folder, "receipt.json", report);
                Debug.Log("AARIS_HLOD_VISUAL_REFRESHED colors=" + report.colorOnlyGroups + " cabin_groups=" + report.cabinMaterialGroups + " vertices=" + report.verticesBefore + "->" + report.verticesAfter + " triangles=" + report.trianglesAfter + " draws=" + report.drawsAfter);
            }
            catch (Exception error) { report.status = "failed_backups_preserved"; report.reason = error.Message; Write(folder, "receipt.json", report); Write(folder, "failure.json", report); throw; }
        }
        [MenuItem("Aaris/World Art/Apply bounded HLOD shading refresh")]
        public static void Apply()
        {
            Check(!busy, "ALREADY_RUNNING"); busy = true;
            try
            {
                Check(File.Exists(Work + "/preview.json"), "SAVED_PREVIEW_REQUIRED");
                var preview = JsonUtility.FromJson<Report>(File.ReadAllText(Work + "/preview.json"));
                using (Plan plan = Prepare()) { Check(preview != null && preview.previewFingerprint == plan.report.previewFingerprint, "FRESH_PREVIEW_MISMATCH"); ApplyPrepared(plan, Work); }
            }
            finally { busy = false; }
        }
        internal static void SynchronizeAfterHouseRefresh()
        {
            Check(!busy, "ALREADY_RUNNING"); busy = true;
            try
            {
                string folder = Work + "/house-refresh-" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ");
                using (Plan plan = Prepare()) { Write(folder, "preview.json", plan.report); ApplyPrepared(plan, folder); }
            }
            finally { busy = false; }
        }
    }
}
#endif
