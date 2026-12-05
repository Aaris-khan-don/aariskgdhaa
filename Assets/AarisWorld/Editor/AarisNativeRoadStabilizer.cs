using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// One-off authoring repair for the checked-in native roads. Runs only with
    /// a local opt-in marker, never in a shipped game and never every frame.
    /// Both the asphalt and its paint are sampled from the same four terrains.
    /// Save directly into existing Mesh assets to retain their GUID/fileIDs.
    /// </summary>
    [InitializeOnLoad]
    public static class AarisNativeRoadStabilizer
    {
        const string Marker = "/tmp/aaris-codespaces/stabilize-native-roads.request";
        const string Result = "/tmp/aaris-codespaces/stabilize-native-roads.txt";
        const float AsphaltOffset = 0.12f;
        const float PaintOffset = 0.155f;
        const float MaxSegment = 1.75f;
        const float SegmentTolerance = .001f; // 1 mm covers world-coordinate float rounding on repeat repairs.
        const int CrossSections = 4; // three lateral quads; no excessive road tessellation

        static AarisNativeRoadStabilizer()
        {
            EditorApplication.delayCall += () =>
            {
                if (File.Exists(Marker) && !EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    File.Delete(Marker);
                    Rebuild();
                }
            };
        }

        static Vector3[] ReadVertices(Mesh mesh)
        {
            using (var data = MeshUtility.AcquireReadOnlyMeshData(mesh))
            using (var result = new NativeArray<Vector3>(data[0].vertexCount, Allocator.Temp))
            {
                data[0].GetVertices(result);
                return result.ToArray();
            }
        }

        static int[] ReadIndices(Mesh mesh)
        {
            using (var data = MeshUtility.AcquireReadOnlyMeshData(mesh))
            using (var result = new NativeArray<int>(data[0].GetSubMesh(0).indexCount, Allocator.Temp))
            {
                data[0].GetIndices(result, 0);
                return result.ToArray();
            }
        }

        static float Ground(Vector3 p, Terrain[] tiles)
        {
            foreach (var tile in tiles)
            {
                if (tile == null || tile.terrainData == null) continue;
                Vector3 origin = tile.transform.position;
                Vector3 size = tile.terrainData.size;
                if (p.x >= origin.x - .002f && p.x <= origin.x + size.x + .002f &&
                    p.z >= origin.z - .002f && p.z <= origin.z + size.z + .002f)
                    return tile.SampleHeight(p) + origin.y;
            }
            throw new InvalidOperationException("ROAD_VERTEX_OUTSIDE_NATIVE_TERRAIN");
        }

        static Vector3 Lift(Vector3 p, Terrain[] tiles, float offset)
        {
            p.y = Ground(p, tiles) + offset;
            return p;
        }

        static void Put(List<Vector3> pos, List<Vector2> uv, Vector3 p)
        {
            pos.Add(p);
            uv.Add(new Vector2(p.x * .25f, p.z * .25f));
        }

        static Mesh Asphalt(Mesh original, Terrain[] tiles)
        {
            Vector3[] source = RoadEdges(original);
            var pos = new List<Vector3>(source.Length * 5);
            var uv = new List<Vector2>(source.Length * 5);
            var triangles = new List<int>(source.Length * 15);
            int lastRow = 0;
            for (int i = 0; i + 3 < source.Length; i += 2)
            {
                Vector3 left = source[i], right = source[i + 1];
                Vector3 nextLeft = source[i + 2], nextRight = source[i + 3];
                float span = Mathf.Max(
                    Vector2.Distance(new Vector2(left.x, left.z), new Vector2(nextLeft.x, nextLeft.z)),
                    Vector2.Distance(new Vector2(right.x, right.z), new Vector2(nextRight.x, nextRight.z)));
                int sections = Mathf.Max(1, Mathf.CeilToInt(Mathf.Max(0f, span - SegmentTolerance) / MaxSegment));
                for (int step = 0; step < sections; step++)
                {
                    float t = (float)step / sections;
                    AddRow(Vector3.Lerp(left, nextLeft, t), Vector3.Lerp(right, nextRight, t), tiles, pos, uv);
                    lastRow++;
                }
            }
            AddRow(source[source.Length - 2], source[source.Length - 1], tiles, pos, uv);
            for (int row = 0; row < lastRow; row++)
                for (int col = 0; col < CrossSections - 1; col++)
                {
                    int a = row * CrossSections + col;
                    int b = (row + 1) * CrossSections + col;
                    int c = a + 1, d = b + 1;
                    triangles.Add(a); triangles.Add(b); triangles.Add(c);
                    triangles.Add(c); triangles.Add(b); triangles.Add(d);
                }
            if (triangles.Count < 3) throw new InvalidOperationException("NO_ROAD_TRIANGLES");
            // Correct orientation once; the original road uses upward-facing winding.
            Vector3 normal = Vector3.Cross(pos[triangles[1]] - pos[triangles[0]],
                                           pos[triangles[2]] - pos[triangles[0]]);
            if (normal.y < 0f)
                for (int i = 0; i < triangles.Count; i += 3)
                {
                    int tmp = triangles[i + 1];
                    triangles[i + 1] = triangles[i + 2];
                    triangles[i + 2] = tmp;
                }
            return Build(original.name, pos, uv, triangles);
        }

        // The original generator writes two edge vertices per row, while this
        // stabilizer writes four. Never reinterpret an already-stabilized
        // road's inner columns as new outer edges on a subsequent repair.
        static Vector3[] RoadEdges(Mesh mesh)
        {
            if (mesh.subMeshCount != 1)
                throw new InvalidOperationException("UNEXPECTED_NATIVE_ROAD_SUBMESHES");
            Vector3[] source = ReadVertices(mesh);
            int[] indices = ReadIndices(mesh);
            if (IsRowGrid(source.Length, indices, CrossSections))
            {
                var edges = new Vector3[source.Length / CrossSections * 2];
                for (int row = 0; row < source.Length / CrossSections; row++)
                {
                    Vector3 left = source[row * CrossSections];
                    Vector3 right = source[row * CrossSections + CrossSections - 1];
                    for (int col = 1; col < CrossSections - 1; col++)
                        if (HorizontalSqr(source[row * CrossSections + col],
                            Vector3.Lerp(left, right, (float)col / (CrossSections - 1))) > .0004f)
                            throw new InvalidOperationException("UNEXPECTED_STABILIZED_ROAD_COLUMNS");
                    edges[row * 2] = left;
                    edges[row * 2 + 1] = right;
                }
                return edges;
            }
            if (!IsRowGrid(source.Length, indices, 2))
                throw new InvalidOperationException("UNEXPECTED_NATIVE_ROAD_MESH_LAYOUT");
            return source;
        }

        static bool IsRowGrid(int vertexCount, int[] indices, int columns)
        {
            if (vertexCount < columns * 2 || vertexCount % columns != 0 ||
                indices.Length != (vertexCount / columns - 1) * (columns - 1) * 6)
                return false;
            int offset = 0;
            for (int row = 0; row < vertexCount / columns - 1; row++)
                for (int col = 0; col < columns - 1; col++, offset += 6)
                {
                    int a = row * columns + col, b = a + columns, c = a + 1, d = b + 1;
                    bool diagonalBC =
                        (SameTriangle(indices, offset, a, b, c) && SameTriangle(indices, offset + 3, c, b, d)) ||
                        (SameTriangle(indices, offset, c, b, d) && SameTriangle(indices, offset + 3, a, b, c));
                    bool diagonalAD =
                        (SameTriangle(indices, offset, a, b, d) && SameTriangle(indices, offset + 3, a, d, c)) ||
                        (SameTriangle(indices, offset, a, d, c) && SameTriangle(indices, offset + 3, a, b, d));
                    if (!diagonalBC && !diagonalAD) return false;
                }
            return true;
        }

        static bool SameTriangle(int[] indices, int offset, int a, int b, int c)
        {
            int x = indices[offset], y = indices[offset + 1], z = indices[offset + 2];
            return x != y && y != z && z != x &&
                (x == a || x == b || x == c) && (y == a || y == b || y == c) && (z == a || z == b || z == c);
        }

        static void AddRow(Vector3 a, Vector3 b, Terrain[] tiles, List<Vector3> pos, List<Vector2> uv)
        {
            for (int col = 0; col < CrossSections; col++)
                Put(pos, uv, Lift(Vector3.Lerp(a, b, (float)col / (CrossSections - 1)),
                                  tiles, AsphaltOffset));
        }

        static float HorizontalSqr(Vector3 a, Vector3 b)
        {
            return (a.x - b.x) * (a.x - b.x) + (a.z - b.z) * (a.z - b.z);
        }

        static void PaintTri(Vector3 a, Vector3 b, Vector3 c, int depth, Terrain[] tiles,
            List<Vector3> pos, List<Vector2> uv, List<int> triangles)
        {
            float ab = HorizontalSqr(a, b), bc = HorizontalSqr(b, c), ca = HorizontalSqr(c, a);
            if (depth < 8 && Mathf.Max(ab, Mathf.Max(bc, ca)) > MaxSegment * MaxSegment)
            {
                if (ab >= bc && ab >= ca)
                {
                    Vector3 mid = (a + b) * .5f;
                    PaintTri(a, mid, c, depth + 1, tiles, pos, uv, triangles);
                    PaintTri(mid, b, c, depth + 1, tiles, pos, uv, triangles);
                }
                else if (bc >= ca)
                {
                    Vector3 mid = (b + c) * .5f;
                    PaintTri(a, b, mid, depth + 1, tiles, pos, uv, triangles);
                    PaintTri(a, mid, c, depth + 1, tiles, pos, uv, triangles);
                }
                else
                {
                    Vector3 mid = (c + a) * .5f;
                    PaintTri(a, b, mid, depth + 1, tiles, pos, uv, triangles);
                    PaintTri(mid, b, c, depth + 1, tiles, pos, uv, triangles);
                }
                return;
            }
            int first = pos.Count;
            Put(pos, uv, Lift(a, tiles, PaintOffset));
            Put(pos, uv, Lift(b, tiles, PaintOffset));
            Put(pos, uv, Lift(c, tiles, PaintOffset));
            triangles.Add(first);
            triangles.Add(first + 1);
            triangles.Add(first + 2);
        }

        static Mesh Markings(Mesh original, Terrain[] tiles)
        {
            Vector3[] verts = ReadVertices(original);
            int[] indices = ReadIndices(original);
            var pos = new List<Vector3>(verts.Length * 3);
            var uv = new List<Vector2>(verts.Length * 3);
            var triangles = new List<int>(indices.Length * 3);
            for (int i = 0; i + 2 < indices.Length; i += 3)
                PaintTri(verts[indices[i]], verts[indices[i + 1]], verts[indices[i + 2]],
                         0, tiles, pos, uv, triangles);
            if (triangles.Count < 3) throw new InvalidOperationException("NO_PAINT_TRIANGLES");
            return Build(original.name, pos, uv, triangles);
        }

        static Mesh Build(string name, List<Vector3> pos, List<Vector2> uv, List<int> triangles)
        {
            var mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(pos);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        [Serializable] sealed class RoadRegenerationItem
        {
            public string path, beforeHash, afterHash;
            public int sourceVertices, firstVertices, secondVertices, sourceTriangles, firstTriangles, secondTriangles;
            public float minWidth, maxWidth, maxSourceEdgeXZError, maxRepeatedPositionError;
            public bool sourceDirtyBefore, sourceDirtyAfter, metadataValid, sourceFileUnchanged, repeatedIndicesUnchanged;
        }

        [Serializable] sealed class RoadRegenerationReport
        {
            public string status = "failed", reason, utc, unity;
            public string scope = "Read-only native asphalt regeneration into temporary meshes. No original mesh/material/scene writes; no Android frame-time claim.";
            public int roads, sourceVertices, regeneratedVertices, secondVertices, sourceTriangles, regeneratedTriangles;
            public List<RoadRegenerationItem> items = new List<RoadRegenerationItem>();
        }

        [MenuItem("Aaris/Review/Preview Native Road Regeneration Without Saving")]
        public static void PreviewRegeneration()
        {
            const string output = "/tmp/aaris-native-road-regeneration-qa";
            var report = new RoadRegenerationReport { utc = DateTime.UtcNow.ToString("O"), unity = Application.unityVersion };
            var first = new Dictionary<string, Mesh>();
            var second = new Dictionary<string, Mesh>();
            var sources = new Dictionary<string, Mesh>();
            Exception failure = null;
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
                    throw new InvalidOperationException("IDLE_EDITOR_REQUIRED");
                GameObject root = GameObject.Find("RoadNetwork");
                Terrain[] tiles = Terrain.activeTerrains;
                if (root == null || tiles == null || tiles.Length != 4)
                    throw new InvalidOperationException("FOUR_TILE_NATIVE_SCENE_REQUIRED");
                foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>(true))
                {
                    Mesh source = filter.sharedMesh;
                    if (source == null) continue;
                    string path = AssetDatabase.GetAssetPath(source);
                    if (!path.StartsWith("Assets/AarisWorld/Surfaces/Road_", StringComparison.Ordinal)) continue;
                    if (sources.ContainsKey(path)) throw new InvalidOperationException("DUPLICATE_NATIVE_ROAD_MESH_OWNER " + path);
                    sources.Add(path, source);
                    var item = new RoadRegenerationItem {
                        path = path, beforeHash = AssetHash(path), sourceVertices = source.vertexCount,
                        sourceTriangles = (int)source.GetIndexCount(0) / 3, sourceDirtyBefore = EditorUtility.IsDirty(source)
                    };
                    report.items.Add(item);
                    first.Add(path, Asphalt(source, tiles));
                }
                if (first.Count != 39) throw new InvalidOperationException("EXPECTED_39_NATIVE_ASPHALT_ROADS");
                // Preview can validate future metadata before material rollout.
                // Only unsaved replacement meshes receive these channels.
                if (AarisGroundedSurfaceBaker.AnnotateRegeneratedRoadMeshes(first, tiles, false) != 39)
                    throw new InvalidOperationException("FIRST_METADATA_GENERATION_INCOMPLETE");
                foreach (var pair in first) second.Add(pair.Key, Asphalt(pair.Value, tiles));
                if (AarisGroundedSurfaceBaker.AnnotateRegeneratedRoadMeshes(second, tiles, false) != 39)
                    throw new InvalidOperationException("SECOND_METADATA_GENERATION_INCOMPLETE");

                foreach (RoadRegenerationItem item in report.items)
                {
                    Mesh source = sources[item.path], one = first[item.path], two = second[item.path];
                    Vector3[] oldEdges = RoadEdges(source), newEdges = RoadEdges(one);
                    Vector3[] firstPositions = ReadVertices(one), secondPositions = ReadVertices(two);
                    item.firstVertices = one.vertexCount; item.secondVertices = two.vertexCount;
                    item.firstTriangles = (int)one.GetIndexCount(0) / 3; item.secondTriangles = (int)two.GetIndexCount(0) / 3;
                    if (item.sourceVertices != item.firstVertices || item.firstVertices != item.secondVertices ||
                        item.sourceTriangles != item.firstTriangles || item.firstTriangles != item.secondTriangles || oldEdges.Length != newEdges.Length)
                        throw new InvalidOperationException("NATIVE_ROAD_REGENERATION_COUNT_CHANGED " + item.path);
                    item.minWidth = float.PositiveInfinity; item.maxWidth = 0f;
                    for (int i = 0; i < oldEdges.Length; i++)
                    {
                        item.maxSourceEdgeXZError = Mathf.Max(item.maxSourceEdgeXZError, Mathf.Sqrt(HorizontalSqr(oldEdges[i], newEdges[i])));
                        if (i % 2 == 0)
                        {
                            float width = Mathf.Sqrt(HorizontalSqr(newEdges[i], newEdges[i + 1]));
                            item.minWidth = Mathf.Min(item.minWidth, width); item.maxWidth = Mathf.Max(item.maxWidth, width);
                        }
                    }
                    for (int i = 0; i < firstPositions.Length; i++)
                    {
                        if (!FinitePosition(firstPositions[i]) || !FinitePosition(secondPositions[i]))
                            throw new InvalidOperationException("NONFINITE_REGENERATED_ROAD_POSITION " + item.path);
                        item.maxRepeatedPositionError = Mathf.Max(item.maxRepeatedPositionError, Vector3.Distance(firstPositions[i], secondPositions[i]));
                    }
                    item.repeatedIndicesUnchanged = ReadIndices(one).SequenceEqual(ReadIndices(two));
                    item.metadataValid = ValidSurfaceMetadata(one) && ValidSurfaceMetadata(two);
                    item.afterHash = AssetHash(item.path);
                    item.sourceFileUnchanged = item.beforeHash == item.afterHash;
                    item.sourceDirtyAfter = EditorUtility.IsDirty(source);
                    if (item.minWidth < 2f || item.maxWidth > 40f || item.maxSourceEdgeXZError > SegmentTolerance ||
                        item.maxRepeatedPositionError > SegmentTolerance || !item.repeatedIndicesUnchanged || !item.metadataValid ||
                        !item.sourceFileUnchanged || item.sourceDirtyBefore != item.sourceDirtyAfter)
                        throw new InvalidOperationException("NATIVE_ROAD_REGENERATION_INVARIANT_FAILED " + item.path);
                }
                report.roads = report.items.Count;
                report.sourceVertices = report.items.Sum(i => i.sourceVertices);
                report.regeneratedVertices = report.items.Sum(i => i.firstVertices);
                report.secondVertices = report.items.Sum(i => i.secondVertices);
                report.sourceTriangles = report.items.Sum(i => i.sourceTriangles);
                report.regeneratedTriangles = report.items.Sum(i => i.firstTriangles);
                report.status = "passed"; report.reason = "39_SAVED_ROADS_TWO_REGENERATIONS_STABLE_METADATA_RETAINED_NO_ASSET_WRITES";
            }
            catch (Exception error)
            {
                report.reason = error.GetType().Name + ": " + error.Message;
                failure = error;
            }
            finally
            {
                foreach (Mesh mesh in first.Values.Concat(second.Values))
                    if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh);
                Directory.CreateDirectory(output);
                File.WriteAllText(output + "/result.json", JsonUtility.ToJson(report, true));
            }
            if (failure != null) throw new InvalidOperationException("AARIS_ROAD_REGENERATION_QA_FAILED " + output + "/result.json", failure);
            Debug.Log("AARIS_ROAD_REGENERATION_QA_PASS " + output + "/result.json roads=" + report.roads +
                " vertices=" + report.sourceVertices + " regenerated_vertices=" + report.regeneratedVertices);
        }

        static bool ValidSurfaceMetadata(Mesh mesh)
        {
            var data = new List<Vector4>(); mesh.GetUVs(1, data);
            Color32[] colors = mesh.colors32;
            if (data.Count != mesh.vertexCount || colors.Length != mesh.vertexCount ||
                mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord1) != 4) return false;
            for (int i = 0; i < data.Count; i++)
            {
                Vector4 value = data[i];
                if (!float.IsFinite(value.x) || !float.IsFinite(value.y) || !float.IsFinite(value.z) || !float.IsFinite(value.w) ||
                    value.x < 0f || value.x > 1f || value.y < 0f || value.y > 1f || value.z < 2f || value.z > 40f ||
                    value.w <= 0f || colors[i].a != 255) return false;
            }
            return true;
        }

        static bool FinitePosition(Vector3 value) =>
            float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);

        static string AssetHash(string assetPath)
        {
            string path = Path.GetFullPath(Path.Combine(Application.dataPath, "..", assetPath));
            using (SHA256 hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant();
        }

        [MenuItem("Aaris/Review/Fix Native Road Flicker In Core Meshes")]
        public static void Rebuild()
        {
            string summary = "AARIS_ROAD_STABILIZE";
            var meshes = new Dictionary<string, Mesh>();
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode)
                    throw new InvalidOperationException("STOP_PLAY_MODE_BEFORE_NATIVE_REBUILD");
                var root = GameObject.Find("RoadNetwork");
                Terrain[] tiles = Terrain.activeTerrains;
                if (root == null || tiles == null || tiles.Length != 4)
                    throw new InvalidOperationException("FOUR_TILE_NATIVE_SCENE_REQUIRED");

                int roads = 0, painted = 0, vertices = 0;
                var filters = root.GetComponentsInChildren<MeshFilter>(true);
                foreach (var filter in filters)
                {
                    if (filter.sharedMesh == null) continue;
                    string path = AssetDatabase.GetAssetPath(filter.sharedMesh);
                    if (!path.StartsWith("Assets/AarisWorld/Surfaces/Road_", StringComparison.Ordinal) &&
                        !path.StartsWith("Assets/AarisWorld/Surfaces/RoadMark_", StringComparison.Ordinal))
                        continue;
                    var old = filter.sharedMesh;
                    if (EditorUtility.IsDirty(old))
                        throw new InvalidOperationException("UNSAVED_NATIVE_ROAD_MESH_PRESERVED " + path);
                    if (meshes.ContainsKey(path))
                        throw new InvalidOperationException("DUPLICATE_NATIVE_ROAD_MESH_OWNER " + path);
                    Mesh fresh = filter.name.EndsWith("_Markings", StringComparison.Ordinal)
                        ? Markings(old, tiles) : Asphalt(old, tiles);
                    meshes.Add(path, fresh);
                }
                // Construct all meshes before touching any original assets.
                if (meshes.Count != 78)
                    throw new InvalidOperationException("EXPECTED_39_ROADS_AND_39_MARKINGS");
                // Annotate fresh road meshes before any existing asset is changed.
                // This is a no-op until the grounded asphalt material is enabled;
                // it never rebakes pads, switches shaders or creates renderers.
                int groundedRoads = AarisGroundedSurfaceBaker.AnnotateRegeneratedRoadMeshes(meshes, tiles);
                foreach (var pair in meshes)
                {
                    Mesh old = AssetDatabase.LoadAssetAtPath<Mesh>(pair.Key);
                    AarisGroundedSurfaceBaker.CopyReadFlags(old, pair.Value);
                    EditorUtility.CopySerialized(pair.Value, old);
                    EditorUtility.SetDirty(old);
                    AssetDatabase.SaveAssetIfDirty(old);
                    vertices += pair.Value.vertexCount;
                    if (pair.Key.Contains("/RoadMark_")) painted++; else roads++;
                    UnityEngine.Object.DestroyImmediate(pair.Value);
                }
                summary += " roads=" + roads + " markings=" + painted +
                           " vertices=" + vertices + " offset_m=" + AsphaltOffset +
                           " paint_offset_m=" + PaintOffset + " grounded_roads=" + groundedRoads + " status=SAVED_NATIVE_ASSETS";
            }
            catch (Exception ex)
            {
                summary += " status=FAILED reason=" + ex.GetType().Name +
                           " message=" + ex.Message;
                Debug.LogError(summary);
            }
            finally
            {
                // Also release prepared meshes if metadata validation/readback
                // failed before the save loop began.
                foreach (Mesh mesh in meshes.Values)
                    if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Result));
            File.WriteAllText(Result, summary + "\n");
            Debug.Log(summary);
        }
    }
}
