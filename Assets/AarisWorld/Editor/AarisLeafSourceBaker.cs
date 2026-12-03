#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Unity.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    // Explicit offline operation. It never changes native meshes, textures,
    // TerrainData, scene contents or source importer readability.
    public static class AarisLeafSourceBaker
    {
        private const string ScenePath = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        private const string TreeFolder = "Assets/TerrainDemoScene_URP/Prefabs/Trees/";
        private const string Folder = "Assets/Resources/Foliage";
        private const string IndexPath = Folder + "/leaf_sources.bytes";
        private const string AtlasPath = Folder + "/leaf_atlas.png";
        private const string CurvedLeafShader = "Aaris/Nature/SpeedTree8Mobile";
        private const int AtlasSize = 512, Grid = 8, TileSize = AtlasSize / Grid, Padding = 3;
        private const int ContentSize = TileSize - Padding * 2;
        private const int SamplesPerPrototype = 8, AnchorsPerTree = 4;

        private sealed class Card
        {
            internal Vector3 center, renderedCenter, normal;
            internal Vector2 low = Vector2.one * float.MaxValue;
            internal Vector2 high = Vector2.one * float.MinValue;
            internal int samples, tile = -1;
            internal bool oversized;
            internal Texture2D texture;
            internal readonly List<Vector2> triangles = new List<Vector2>(12);
        }

        // Native importers can duplicate edge vertices for normals. Weld only
        // exact position AND UV matches: a UV seam is still a separate card.
        private readonly struct CardVertex : IEquatable<CardVertex>
        {
            private readonly Vector3 position;
            private readonly Vector2 uv;
            internal CardVertex(Vector3 position, Vector2 uv) { this.position = position; this.uv = uv; }
            public bool Equals(CardVertex other) => position.Equals(other.position) && uv.Equals(other.uv);
            public override bool Equals(object value) => value is CardVertex other && Equals(other);
            public override int GetHashCode() => unchecked(position.GetHashCode() * 397 ^ uv.GetHashCode());
        }

        private readonly struct CardEdge : IEquatable<CardEdge>
        {
            private readonly Vector3Int hinge;
            private readonly int first, second;
            internal CardEdge(Vector3Int hinge, int a, int b)
            {
                this.hinge = hinge;
                first = Math.Min(a, b); second = Math.Max(a, b);
            }
            public bool Equals(CardEdge other) => hinge.Equals(other.hinge) && first == other.first && second == other.second;
            public override bool Equals(object value) => value is CardEdge other && Equals(other);
            public override int GetHashCode() => unchecked((hinge.GetHashCode() * 397 ^ first) * 397 ^ second);
        }

        private sealed class Prototype
        {
            internal readonly List<Card> cards = new List<Card>(SamplesPerPrototype);
            internal float height;
        }

        private sealed class Record
        {
            internal int tree;
            internal Vector3 position, root, normal;
            internal float height;
            internal Vector4 uv;
        }

        private sealed class BakeState : IDisposable
        {
            internal readonly Dictionary<GameObject, Prototype> prototypes = new Dictionary<GameObject, Prototype>();
            internal readonly Dictionary<Texture2D, Texture2D> readable = new Dictionary<Texture2D, Texture2D>();
            internal readonly Dictionary<string, int> tileKeys = new Dictionary<string, int>(StringComparer.Ordinal);
            internal readonly SortedDictionary<string, int> colliderTypes = new SortedDictionary<string, int>(StringComparer.Ordinal);
            internal readonly Color32[] atlas = new Color32[AtlasSize * AtlasSize];
            internal readonly List<Record> records = new List<Record>();
            internal int trees, skippedPrototypes, skippedTrees;
            internal int sourceTriangles, hingeGroups, connectedComponents, splitHinges, oversizedComponents;
            internal int transparentPixels, partialPixels, opaquePixels;
            internal float minimumCoverage = 1f, maximumCoverage;
            public void Dispose()
            {
                foreach (Texture2D copy in readable.Values)
                    if (copy != null) UnityEngine.Object.DestroyImmediate(copy);
            }
        }

        [MenuItem("Aaris/Foliage/Bake Falling Leaf Sources")]
        public static void Build()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Bake falling-leaf sources outside Play Mode.");
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                throw new InvalidOperationException("Leaf atlas bake needs an Editor graphics device for read-only texture copies; do not use -nographics.");
            Scene scene = SceneManager.GetSceneByPath(ScenePath);
            bool opened = !scene.isLoaded;
            if (opened) scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Additive);
            try
            {
                if (scene.isDirty)
                    throw new InvalidOperationException("Save or reconcile the authored scene before baking leaf sources; no scene changes were saved.");
                var previous = CaptureGeneratedPair();
                using var state = new BakeState();
                Terrain[] terrains = scene.GetRootGameObjects()
                    .SelectMany(root => root.GetComponentsInChildren<Terrain>())
                    .Where(tile => tile.terrainData != null && tile.drawTreesAndFoliage)
                    .OrderBy(tile => tile.GetPosition().x).ThenBy(tile => tile.GetPosition().z)
                    .ThenBy(tile => tile.name, StringComparer.Ordinal).ToArray();
                foreach (Terrain terrain in terrains) AddTerrain(terrain, state);
                if (state.records.Count == 0)
                    throw new InvalidOperationException("No supported native leaf cards were found; existing generated assets were retained.");
                using var temporaryAtlas = new DisposableTexture(new Texture2D(AtlasSize, AtlasSize, TextureFormat.RGBA32, false, false));
                temporaryAtlas.texture.SetPixels32(state.atlas);
                temporaryAtlas.texture.Apply(false, false);
                byte[] png = temporaryAtlas.texture.EncodeToPNG();
                if (png == null || png.Length == 0) throw new InvalidOperationException("Leaf atlas PNG encoding failed.");
                byte[] index = Encode(state, Digest(png));
                if (!AarisLeafSourceIndex.ValidateBytes(index))
                    throw new InvalidOperationException("Leaf source binary failed preflight; existing generated files were retained.");
                PublishPair(previous, png, index);
                AarisLeafSourceIndex decoded = VerifyGeneratedPair();
                if (decoded.Count != state.records.Count || decoded.TreeCount != state.trees)
                    throw new InvalidOperationException("Falling-leaf source counts did not round-trip.");
                Debug.Log("AARIS_LEAF_SOURCE_BAKE trees=" + state.trees + " anchors=" + state.records.Count +
                    " tiles=" + state.tileKeys.Count + " index_bytes=" + index.Length +
                    " skipped_prototypes=" + state.skippedPrototypes + " skipped_trees=" + state.skippedTrees);
                Debug.Log("AARIS_LEAF_SOURCE_COLLIDERS " + string.Join(",", state.colliderTypes.Select(pair => pair.Key + "=" + pair.Value)));
                Debug.Log("AARIS_LEAF_SOURCE_COMPONENTS triangles=" + state.sourceTriangles +
                    " hinges=" + state.hingeGroups + " components=" + state.connectedComponents +
                    " split_hinges=" + state.splitHinges + " oversized_rejected=" + state.oversizedComponents);
                Debug.Log("AARIS_LEAF_ATLAS_TRANSPARENCY tiles=" + state.tileKeys.Count +
                    " min_cutout_coverage=" + state.minimumCoverage.ToString("F4", CultureInfo.InvariantCulture) +
                    " max_cutout_coverage=" + state.maximumCoverage.ToString("F4", CultureInfo.InvariantCulture) +
                    " transparent_pixels=" + state.transparentPixels + " partial_pixels=" + state.partialPixels +
                    " opaque_pixels=" + state.opaquePixels);
            }
            finally
            {
                if (opened) EditorSceneManager.CloseScene(scene, true);
            }
        }

        private sealed class DisposableTexture : IDisposable
        {
            internal readonly Texture2D texture;
            internal DisposableTexture(Texture2D texture) { this.texture = texture; }
            public void Dispose() { if (texture != null) UnityEngine.Object.DestroyImmediate(texture); }
        }

        private static void AddTerrain(Terrain terrain, BakeState state)
        {
            TerrainData data = terrain.terrainData;
            TreePrototype[] prototypes = data.treePrototypes;
            var lookup = new Prototype[prototypes.Length];
            for (int i = 0; i < prototypes.Length; i++)
            {
                GameObject prefab = prototypes[i].prefab;
                if (prefab == null || !AssetDatabase.GetAssetPath(prefab).StartsWith(TreeFolder, StringComparison.Ordinal))
                    continue;
                if (!state.prototypes.TryGetValue(prefab, out Prototype prototype))
                {
                    prototype = ReadPrototype(prefab, state);
                    state.prototypes.Add(prefab, prototype);
                    if (prototype == null) state.skippedPrototypes++;
                }
                lookup[i] = prototype;
            }

            Vector3 origin = terrain.GetPosition(), size = data.size;
            foreach (TreeInstance tree in data.treeInstances)
            {
                if ((uint)tree.prototypeIndex >= (uint)lookup.Length) continue;
                Prototype prototype = lookup[tree.prototypeIndex];
                if (prototype == null || !Finite(tree.widthScale) || !Finite(tree.heightScale) ||
                    !Finite(tree.rotation) || tree.widthScale <= 0f || tree.heightScale <= 0f)
                {
                    state.skippedTrees++;
                    continue;
                }
                if (state.trees >= AarisLeafSourceIndex.MaximumTrees ||
                    state.records.Count + AnchorsPerTree > AarisLeafSourceIndex.MaximumAnchors)
                    throw new InvalidOperationException("Native leaf-source bake exceeds its bounded format; choose an explicit smaller authored source set.");
                Vector3 root = origin + Vector3.Scale(tree.position, size);
                Matrix4x4 matrix = Matrix4x4.TRS(root, Quaternion.Euler(0f, tree.rotation * Mathf.Rad2Deg, 0f),
                    new Vector3(tree.widthScale, tree.heightScale, tree.widthScale));
                Matrix4x4 normals = matrix.inverse.transpose;
                int treeId = state.trees++;
                int count = Mathf.Min(AnchorsPerTree, prototype.cards.Count);
                uint hash = Hash((uint)treeId + 1u);
                int first = (int)(hash % (uint)prototype.cards.Count);
                for (int n = 0; n < count; n++)
                {
                    Card card = prototype.cards[(first + n * prototype.cards.Count / count) % prototype.cards.Count];
                    Vector3 normal = normals.MultiplyVector(card.normal).normalized;
                    state.records.Add(new Record
                    {
                        tree = treeId, root = root, position = matrix.MultiplyPoint3x4(card.renderedCenter),
                        normal = normal, height = Mathf.Clamp(prototype.height * tree.heightScale, 0.25f, 200f),
                        uv = TileRect(card.tile)
                    });
                }
            }
        }

        private static uint Hash(uint value)
        {
            value ^= value >> 16; value *= 0x7feb352du;
            value ^= value >> 15; value *= 0x846ca68bu;
            return value ^ (value >> 16);
        }

        private static Prototype ReadPrototype(GameObject prefab, BakeState state)
        {
            foreach (Collider collider in prefab.GetComponentsInChildren<Collider>(true))
            {
                string kind = collider.GetType().Name;
                state.colliderTypes.TryGetValue(kind, out int total);
                state.colliderTypes[kind] = total + 1;
            }
            LODGroup lod = prefab.GetComponentInChildren<LODGroup>();
            if (lod == null) return null;
            LOD[] levels = lod.GetLODs();
            if (levels.Length == 0) return null;
            var all = new List<Card>();
            bool hasBounds = false;
            Bounds bounds = default;
            foreach (Renderer renderer in levels[0].renderers)
            {
                if (renderer == null) continue;
                MeshFilter filter = renderer.GetComponent<MeshFilter>();
                Mesh mesh = filter != null ? filter.sharedMesh : null;
                if (mesh == null || mesh.vertexCount == 0 || mesh.vertexCount > 250000) continue;
                Matrix4x4 matrix = prefab.transform.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
                for (int c = 0; c < 8; c++)
                {
                    Vector3 sign = new Vector3((c & 1) == 0 ? -1f : 1f,
                        (c & 2) == 0 ? -1f : 1f, (c & 4) == 0 ? -1f : 1f);
                    Vector3 corner = matrix.MultiplyPoint3x4(mesh.bounds.center + Vector3.Scale(mesh.bounds.extents, sign));
                    if (hasBounds) bounds.Encapsulate(corner);
                    else { bounds = new Bounds(corner, Vector3.zero); hasBounds = true; }
                }
                ReadCards(mesh, renderer.sharedMaterials, matrix, all, state);
            }
            if (!hasBounds || bounds.size.y < 0.25f || bounds.size.y > 200f) return null;
            all = all.Where(card => card.samples >= 3 && card.center.y >= bounds.min.y + bounds.size.y * 0.2f &&
                    card.high.x > card.low.x + 0.001f && card.high.y > card.low.y + 0.001f &&
                    card.low.x >= 0f && card.low.y >= 0f && card.high.x <= 1f && card.high.y <= 1f)
                .OrderBy(card => card.center.y).ThenBy(card => card.center.x).ThenBy(card => card.center.z)
                .ThenBy(card => card.low.x).ThenBy(card => card.low.y).ToList();
            if (all.Count == 0) return null;

            var prototype = new Prototype { height = bounds.size.y };
            // Evenly spaced choices in height-sorted real cards cover more than
            // the first branch. Unsupported atlas regions never become fake leaves.
            int attempts = Mathf.Min(all.Count, SamplesPerPrototype * 8);
            for (int i = 0; i < attempts && prototype.cards.Count < SamplesPerPrototype; i++)
            {
                Card card = all[(int)((long)i * all.Count / attempts)];
                int tile = AtlasTile(card, state);
                if (tile < 0) continue;
                card.tile = tile;
                prototype.cards.Add(card);
            }
            return prototype.cards.Count == 0 ? null : prototype;
        }

        private static void ReadCards(Mesh mesh, Material[] materials, Matrix4x4 matrix, List<Card> result, BakeState state)
        {
            // Editor API skips the runtime isReadable gate without changing any
            // source importer. All snapshots and native arrays are disposed.
            using Mesh.MeshDataArray snapshot = MeshUtility.AcquireReadOnlyMeshData(mesh);
            Mesh.MeshData data = snapshot[0];
            if (!data.HasVertexAttribute(VertexAttribute.TexCoord0) ||
                !data.HasVertexAttribute(VertexAttribute.TexCoord1) ||
                !data.HasVertexAttribute(VertexAttribute.TexCoord2) ||
                !data.HasVertexAttribute(VertexAttribute.TexCoord3)) return;
            int count = data.vertexCount;
            using var vertices = new NativeArray<Vector3>(count, Allocator.Temp);
            using var uv0 = new NativeArray<Vector4>(count, Allocator.Temp);
            using var uv1 = new NativeArray<Vector4>(count, Allocator.Temp);
            using var uv2 = new NativeArray<Vector4>(count, Allocator.Temp);
            using var uv3 = new NativeArray<Vector4>(count, Allocator.Temp);
            data.GetVertices(vertices);
            data.GetUVs(0, uv0); data.GetUVs(1, uv1); data.GetUVs(2, uv2); data.GetUVs(3, uv3);
            Matrix4x4 normalMatrix = matrix.inverse.transpose;
            for (int submesh = 0; submesh < data.subMeshCount && submesh < materials.Length; submesh++)
            {
                Material material = materials[submesh];
                Texture2D texture = material != null && material.HasProperty("_MainTex")
                    ? material.GetTexture("_MainTex") as Texture2D : null;
                if (texture == null) continue;
                bool curvesFixedLeaves = material.shader != null && material.shader.name == CurvedLeafShader;
                SubMeshDescriptor description = data.GetSubMesh(submesh);
                if (description.topology != MeshTopology.Triangles || description.indexCount < 3) continue;
                using var indices = new NativeArray<int>(description.indexCount, Allocator.Temp);
                data.GetIndices(indices, submesh, true);
                var triangles = new List<int>();
                var parents = new List<int>();
                var verticesByPositionAndUv = new Dictionary<CardVertex, int>();
                var edges = new Dictionary<CardEdge, int>();
                Vector2 scale = material.GetTextureScale("_MainTex"), offset = material.GetTextureOffset("_MainTex");
                for (int tri = 0; tri + 2 < indices.Length; tri += 3)
                {
                    int ia = indices[tri], ib = indices[tri + 1], ic = indices[tri + 2];
                    if ((uint)ia >= (uint)count || (uint)ib >= (uint)count || (uint)ic >= (uint)count ||
                        !IsLeaf(uv3[ia].w) || !IsLeaf(uv3[ib].w) || !IsLeaf(uv3[ic].w)) continue;
                    Vector3 anchor = new Vector3(uv1[ia].z, uv1[ia].w, uv2[ia].w);
                    Vector3 anchorB = new Vector3(uv1[ib].z, uv1[ib].w, uv2[ib].w);
                    Vector3 anchorC = new Vector3(uv1[ic].z, uv1[ic].w, uv2[ic].w);
                    if (!Finite(anchor) || !Finite(anchorB) || !Finite(anchorC) ||
                        (anchorB - anchor).sqrMagnitude > 0.000001f ||
                        (anchorC - anchor).sqrMagnitude > 0.000001f) continue;
                    var key = new Vector3Int(Mathf.RoundToInt(anchor.x * 10000f),
                        Mathf.RoundToInt(anchor.y * 10000f), Mathf.RoundToInt(anchor.z * 10000f));
                    if (!Finite(vertices[ia]) || !Finite(vertices[ib]) || !Finite(vertices[ic])) continue;
                    Vector3 geometricNormal = Vector3.Cross(vertices[ib] - vertices[ia], vertices[ic] - vertices[ia]);
                    if (!Finite(geometricNormal) || geometricNormal.sqrMagnitude <= 0.00000001f) continue;
                    Vector2 a = Vector2.Scale(new Vector2(uv0[ia].x, uv0[ia].y), scale) + offset;
                    Vector2 b = Vector2.Scale(new Vector2(uv0[ib].x, uv0[ib].y), scale) + offset;
                    Vector2 c = Vector2.Scale(new Vector2(uv0[ic].x, uv0[ic].y), scale) + offset;
                    if (!Finite(a) || !Finite(b) || !Finite(c) ||
                        Mathf.Abs(Cross(b - a, c - a)) < 0.00000001f) continue;
                    int id = triangles.Count;
                    triangles.Add(tri); parents.Add(id);
                    int va = CardVertexId(verticesByPositionAndUv, vertices[ia], a);
                    int vb = CardVertexId(verticesByPositionAndUv, vertices[ib], b);
                    int vc = CardVertexId(verticesByPositionAndUv, vertices[ic], c);
                    JoinCardEdge(edges, parents, new CardEdge(key, va, vb), id);
                    JoinCardEdge(edges, parents, new CardEdge(key, vb, vc), id);
                    JoinCardEdge(edges, parents, new CardEdge(key, vc, va), id);
                }
                var cards = new Dictionary<int, Card>();
                var componentsPerHinge = new Dictionary<Vector3Int, int>();
                for (int t = 0; t < triangles.Count; t++)
                {
                    int tri = triangles[t], ia = indices[tri], ib = indices[tri + 1], ic = indices[tri + 2];
                    int component = CardRoot(parents, t);
                    if (!cards.TryGetValue(component, out Card card))
                    {
                        Vector3 first = RenderedLeafVertex(vertices[ia], uv1[ia], uv2[ia], uv3[ia].w, curvesFixedLeaves);
                        Vector3 second = RenderedLeafVertex(vertices[ib], uv1[ib], uv2[ib], uv3[ib].w, curvesFixedLeaves);
                        Vector3 third = RenderedLeafVertex(vertices[ic], uv1[ic], uv2[ic], uv3[ic].w, curvesFixedLeaves);
                        Vector3 geometricNormal = Vector3.Cross(second - first, third - first);
                        card = new Card { texture = texture, normal = normalMatrix.MultiplyVector(geometricNormal).normalized };
                        cards.Add(component, card);
                        Vector3 anchor = new Vector3(uv1[ia].z, uv1[ia].w, uv2[ia].w);
                        var hinge = new Vector3Int(Mathf.RoundToInt(anchor.x * 10000f),
                            Mathf.RoundToInt(anchor.y * 10000f), Mathf.RoundToInt(anchor.z * 10000f));
                        componentsPerHinge.TryGetValue(hinge, out int existing);
                        componentsPerHinge[hinge] = existing + 1;
                    }
                    // Reject an unsupported component in full. Truncating it
                    // would invent a partial silhouette and a false centre.
                    if (card.triangles.Count >= 192) { card.oversized = true; continue; }
                    for (int corner = 0; corner < 3; corner++)
                    {
                        int id = indices[tri + corner];
                        Vector2 uv = Vector2.Scale(new Vector2(uv0[id].x, uv0[id].y), scale) + offset;
                        card.low = Vector2.Min(card.low, uv); card.high = Vector2.Max(card.high, uv);
                        card.triangles.Add(uv);
                        card.center += matrix.MultiplyPoint3x4(vertices[id]);
                        card.renderedCenter += matrix.MultiplyPoint3x4(
                            RenderedLeafVertex(vertices[id], uv1[id], uv2[id], uv3[id].w, curvesFixedLeaves));
                        card.samples++;
                    }
                }
                state.sourceTriangles += triangles.Count;
                state.hingeGroups += componentsPerHinge.Count;
                state.connectedComponents += cards.Count;
                foreach (int components in componentsPerHinge.Values)
                    if (components > 1) state.splitHinges++;
                foreach (Card card in cards.Values)
                    if (card.oversized) state.oversizedComponents++;
                    else if (card.samples > 0)
                    {
                        card.center /= card.samples;
                        card.renderedCenter /= card.samples;
                        if (Finite(card.center) && Finite(card.renderedCenter) && Finite(card.normal)) result.Add(card);
                    }
            }
        }

        private static Vector3 RenderedLeafVertex(Vector3 vertex, Vector4 uv1, Vector4 uv2,
            float packedGeometry, bool curvesFixedLeaves)
        {
            int geometry = (int)(packedGeometry + 0.25f);
            if (!curvesFixedLeaves || (geometry != 2 && geometry != 4)) return vertex;

            // Match AarisPitchLeafCard in AarisSpeedTree8MobilePasses.hlsl.
            // Keep the raw positions for card grouping and atlas ordering.
            Vector3 hinge = new Vector3(uv1.z, uv1.w, uv2.w);
            var fromHinge = new Vector2(vertex.x - hinge.x, vertex.z - hinge.z);
            float phase = Vector3.Dot(hinge, new Vector3(0.17f, 0.29f, 0.41f));
            phase -= Mathf.Floor(phase);
            var tilt = new Vector2((phase - 0.5f) * 0.32f, geometry == 4 ? -0.12f : 0.12f);
            float curl = 0.085f + 0.065f * phase;
            float loft = Vector2.Dot(fromHinge, tilt) - curl * fromHinge.sqrMagnitude;
            vertex.y += Mathf.Clamp(loft, -0.20f, 0.20f);
            return vertex;
        }

        private static int CardVertexId(Dictionary<CardVertex, int> vertices, Vector3 position, Vector2 uv)
        {
            var key = new CardVertex(position, uv);
            if (vertices.TryGetValue(key, out int id)) return id;
            id = vertices.Count; vertices.Add(key, id); return id;
        }

        private static int CardRoot(List<int> parents, int id)
        {
            int root = id;
            while (parents[root] != root) root = parents[root];
            while (parents[id] != id)
            {
                int next = parents[id]; parents[id] = root; id = next;
            }
            return root;
        }

        private static void JoinCardEdge(Dictionary<CardEdge, int> edges, List<int> parents, CardEdge edge, int triangle)
        {
            if (!edges.TryGetValue(edge, out int adjacent)) { edges.Add(edge, triangle); return; }
            int a = CardRoot(parents, adjacent), b = CardRoot(parents, triangle);
            if (a != b) parents[Math.Max(a, b)] = Math.Min(a, b);
        }

        private static bool IsLeaf(float packed)
        {
            if (!Finite(packed)) return false;
            int geometry = (int)(packed + 0.25f);
            if (geometry > 3) geometry -= 2;
            return geometry == 2 || geometry == 3;
        }

        private static int AtlasTile(Card card, BakeState state)
        {
            string path = AssetDatabase.GetAssetPath(card.texture);
            string key = path + "|" + Mathf.RoundToInt(card.low.x * 65536f) + "," +
                Mathf.RoundToInt(card.low.y * 65536f) + "," + Mathf.RoundToInt(card.high.x * 65536f) + "," +
                Mathf.RoundToInt(card.high.y * 65536f) + "|" + MaskHash(card.triangles);
            if (state.tileKeys.TryGetValue(key, out int existing)) return existing;
            if (state.tileKeys.Count >= Grid * Grid) return -1;
            if (!state.readable.TryGetValue(card.texture, out Texture2D copy))
            {
                copy = CopyForSampling(card.texture);
                state.readable.Add(card.texture, copy);
            }
            var pixels = new Color32[TileSize * TileSize];
            int covered = 0;
            for (int y = 0; y < ContentSize; y++)
                for (int x = 0; x < ContentSize; x++)
                {
                    var uv = new Vector2(Mathf.Lerp(card.low.x, card.high.x, (x + 0.5f) / ContentSize),
                        Mathf.Lerp(card.low.y, card.high.y, (y + 0.5f) / ContentSize));
                    Color sample = copy.GetPixelBilinear(uv.x, uv.y);
                    // Unrelated atlas regions must not survive in transparent
                    // RGB. Dilation below extends only this component's edge
                    // colour, retaining valid fractional source alpha.
                    if (!InsideTriangles(uv, card.triangles)) sample = Color.clear;
                    else if (sample.a <= 0f) sample = Color.clear;
                    if (sample.a >= 0.45f) covered++;
                    pixels[(y + Padding) * TileSize + x + Padding] = sample;
                }
            float coverage = covered / (float)(ContentSize * ContentSize);
            if (coverage < 0.025f || coverage > 0.98f) return -1;
            DilateRgb(pixels);
            state.minimumCoverage = Mathf.Min(state.minimumCoverage, coverage);
            state.maximumCoverage = Mathf.Max(state.maximumCoverage, coverage);
            foreach (Color32 pixel in pixels)
                if (pixel.a == 0) state.transparentPixels++;
                else if (pixel.a == 255) state.opaquePixels++;
                else state.partialPixels++;
            int tile = state.tileKeys.Count, tileX = tile % Grid * TileSize, tileY = tile / Grid * TileSize;
            for (int y = 0; y < TileSize; y++)
                Array.Copy(pixels, y * TileSize, state.atlas, (tileY + y) * AtlasSize + tileX, TileSize);
            state.tileKeys.Add(key, tile);
            return tile;
        }

        private static bool InsideTriangles(Vector2 point, List<Vector2> triangle)
        {
            for (int i = 0; i + 2 < triangle.Count; i += 3)
            {
                Vector2 a = triangle[i], b = triangle[i + 1], c = triangle[i + 2];
                if (Mathf.Abs(Cross(b - a, c - a)) < 0.00000001f) continue;
                float ab = Cross(b - a, point - a), bc = Cross(c - b, point - b), ca = Cross(a - c, point - c);
                if ((ab >= -0.000001f && bc >= -0.000001f && ca >= -0.000001f) ||
                    (ab <= 0.000001f && bc <= 0.000001f && ca <= 0.000001f)) return true;
            }
            return false;
        }

        private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        private static uint MaskHash(List<Vector2> vertices)
        {
            uint hash = 2166136261u;
            foreach (Vector2 uv in vertices)
            {
                hash = unchecked((hash ^ (uint)Mathf.RoundToInt(uv.x * 65536f)) * 16777619u);
                hash = unchecked((hash ^ (uint)Mathf.RoundToInt(uv.y * 65536f)) * 16777619u);
            }
            return hash;
        }

        private static void DilateRgb(Color32[] pixels)
        {
            // Preserve alpha; extend only edge colour into transparent texels.
            // Each iteration uses a snapshot so scan direction cannot bias it.
            var old = new Color32[pixels.Length];
            var known = new bool[pixels.Length];
            var oldKnown = new bool[pixels.Length];
            for (int i = 0; i < pixels.Length; i++) known[i] = pixels[i].a >= 8;
            for (int pass = 0; pass < Padding + 1; pass++)
            {
                Array.Copy(pixels, old, pixels.Length); Array.Copy(known, oldKnown, known.Length);
                for (int y = 0; y < TileSize; y++)
                    for (int x = 0; x < TileSize; x++)
                    {
                        int p = y * TileSize + x;
                        if (oldKnown[p]) continue;
                        int neighbour = -1;
                        if (x > 0 && oldKnown[p - 1]) neighbour = p - 1;
                        else if (x + 1 < TileSize && oldKnown[p + 1]) neighbour = p + 1;
                        else if (y > 0 && oldKnown[p - TileSize]) neighbour = p - TileSize;
                        else if (y + 1 < TileSize && oldKnown[p + TileSize]) neighbour = p + TileSize;
                        if (neighbour < 0) continue;
                        Color32 color = old[neighbour]; color.a = old[p].a;
                        pixels[p] = color; known[p] = true;
                    }
            }
        }

        private static Texture2D CopyForSampling(Texture2D source)
        {
            float scale = Mathf.Min(1f, 2048f / Mathf.Max(source.width, source.height));
            int width = Mathf.Max(1, Mathf.RoundToInt(source.width * scale));
            int height = Mathf.Max(1, Mathf.RoundToInt(source.height * scale));
            RenderTexture previous = RenderTexture.active;
            bool previousSrgb = GL.sRGBWrite;
            RenderTexture target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32,
                RenderTextureReadWrite.sRGB);
            Texture2D result = null;
            try
            {
                GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear;
                Graphics.Blit(source, target);
                RenderTexture.active = target;
                result = new Texture2D(width, height, TextureFormat.RGBA32, false, false);
                result.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                result.Apply(false, false);
                return result;
            }
            catch
            {
                if (result != null) UnityEngine.Object.DestroyImmediate(result);
                throw;
            }
            finally
            {
                GL.sRGBWrite = previousSrgb;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        private static Vector4 TileRect(int tile) => new Vector4(
            (tile % Grid * TileSize + Padding) / (float)AtlasSize,
            (tile / Grid * TileSize + Padding) / (float)AtlasSize,
            ContentSize / (float)AtlasSize, ContentSize / (float)AtlasSize);

        private static byte[] Encode(BakeState state, byte[] atlasDigest)
        {
            int left = state.records.Min(r => AarisLeafSourceIndex.Cell(r.root.x));
            int bottom = state.records.Min(r => AarisLeafSourceIndex.Cell(r.root.z));
            int width = state.records.Max(r => AarisLeafSourceIndex.Cell(r.root.x)) - left + 1;
            int depth = state.records.Max(r => AarisLeafSourceIndex.Cell(r.root.z)) - bottom + 1;
            int cells = checked(width * depth);
            if (cells > AarisLeafSourceIndex.MaximumCells || width > ushort.MaxValue || depth > ushort.MaxValue)
                throw new InvalidOperationException("Native leaf-source cell bounds exceed the validated format.");
            int Key(Record r) => (AarisLeafSourceIndex.Cell(r.root.z) - bottom) * width +
                AarisLeafSourceIndex.Cell(r.root.x) - left;
            Record[] ordered = state.records.OrderBy(Key).ThenBy(r => r.tree)
                .ThenBy(r => r.position.y).ThenBy(r => r.position.x).ThenBy(r => r.position.z).ToArray();
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(AarisLeafSourceIndex.Signature);
            writer.Write((ushort)AarisLeafSourceIndex.Version);
            writer.Write((ushort)AarisLeafSourceIndex.CellSize);
            writer.Write(left); writer.Write(bottom);
            writer.Write(checked((ushort)width)); writer.Write(checked((ushort)depth));
            writer.Write(ordered.Length); writer.Write(state.trees); writer.Write(AarisLeafSourceIndex.RecordSize);
            if (atlasDigest == null || atlasDigest.Length != 32) throw new InvalidOperationException("Invalid atlas digest.");
            writer.Write(atlasDigest);
            int next = 0;
            for (int cell = 0; cell < cells; cell++)
            {
                writer.Write(next);
                while (next < ordered.Length && Key(ordered[next]) == cell) next++;
            }
            writer.Write(next);
            foreach (Record r in ordered)
            {
                writer.Write(r.tree);
                Write(writer, r.position); Write(writer, r.root); Write(writer, r.normal);
                writer.Write(r.height);
                writer.Write(r.uv.x); writer.Write(r.uv.y); writer.Write(r.uv.z); writer.Write(r.uv.w);
                writer.Write(0); // Reserved; nonzero values are rejected by v1.
            }
            writer.Flush();
            return stream.ToArray();
        }

        private static void Write(BinaryWriter writer, Vector3 value)
        {
            writer.Write(value.x); writer.Write(value.y); writer.Write(value.z);
        }

        private static byte[] Digest(byte[] data)
        {
            using SHA256 sha = SHA256.Create();
            return sha.ComputeHash(data);
        }

        private static bool RawPairValid(byte[] index, byte[] atlas)
        {
            if (!AarisLeafSourceIndex.ValidateBytes(index) || atlas == null || atlas.Length < 33 ||
                atlas[0] != 137 || atlas[1] != 80 || atlas[2] != 78 || atlas[3] != 71 ||
                atlas[4] != 13 || atlas[5] != 10 || atlas[6] != 26 || atlas[7] != 10 ||
                atlas[12] != 73 || atlas[13] != 72 || atlas[14] != 68 || atlas[15] != 82)
                return false;
            int width = atlas[16] << 24 | atlas[17] << 16 | atlas[18] << 8 | atlas[19];
            int height = atlas[20] << 24 | atlas[21] << 16 | atlas[22] << 8 | atlas[23];
            if (width != AtlasSize || height != AtlasSize) return false;
            byte[] hash = Digest(atlas);
            for (int i = 0; i < hash.Length; i++)
                if (index[32 + i] != hash[i]) return false;
            return true;
        }

        private static Dictionary<string, byte[]> CaptureGeneratedPair()
        {
            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (string path in new[] { AtlasPath, IndexPath, AtlasPath + ".meta", IndexPath + ".meta" })
                files.Add(path, File.Exists(path) ? File.ReadAllBytes(path) : null);
            if ((files[AtlasPath] == null) != (files[IndexPath] == null) ||
                (files[IndexPath] != null && !RawPairValid(files[IndexPath], files[AtlasPath])))
                throw new InvalidOperationException("Existing leaf atlas/index pair is incomplete or mismatched; reconcile that generation before rebaking.");
            return files;
        }

        private static void PublishPair(Dictionary<string, byte[]> previous, byte[] png, byte[] index)
        {
            if (!RawPairValid(index, png))
                throw new InvalidOperationException("New leaf atlas/index pair failed preflight; no generated files were changed.");
            foreach (KeyValuePair<string, byte[]> file in previous)
            {
                byte[] actual = File.Exists(file.Key) ? File.ReadAllBytes(file.Key) : null;
                if ((actual == null) != (file.Value == null) ||
                    (actual != null && !actual.SequenceEqual(file.Value)))
                    throw new InvalidOperationException("Generated leaf assets changed during bake; refusing to overwrite newer work.");
            }
            // Keep a private recovery copy outside tracked source. Ordinary
            // import/write failures restore both assets and their exact metas.
            // A process/power loss still requires reconciliation of this copy;
            // separate filesystem writes are not claimed to be atomic.
            string recovery = Path.Combine("/tmp", "aaris-leaf-bake-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(recovery);
            foreach (KeyValuePair<string, byte[]> file in previous)
                if (file.Value != null) File.WriteAllBytes(Path.Combine(recovery, Path.GetFileName(file.Key)), file.Value);
            File.WriteAllText(Path.Combine(recovery, "state.txt"), "generated-pair-pending\n" + IndexPath + "\n" + AtlasPath);
            bool succeeded = false;
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllBytes(AtlasPath, png);
                File.WriteAllBytes(IndexPath, index);
                AssetDatabase.ImportAsset(AtlasPath, ImportAssetOptions.ForceSynchronousImport);
                ConfigureAtlas();
                AssetDatabase.ImportAsset(IndexPath, ImportAssetOptions.ForceSynchronousImport);
                VerifyGeneratedPair();
                succeeded = true;
            }
            catch (Exception failure)
            {
                try
                {
                    foreach (KeyValuePair<string, byte[]> file in previous)
                        if (file.Value != null) File.WriteAllBytes(file.Key, file.Value);
                        else if (File.Exists(file.Key)) File.Delete(file.Key);
                    AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                }
                catch (Exception restoreFailure)
                {
                    throw new AggregateException("Leaf asset publication and restoration failed; inspect the private /tmp bake recovery copy before another write.",
                        failure, restoreFailure);
                }
                throw new InvalidOperationException("Leaf asset publication failed; the previous generated pair was restored.", failure);
            }
            finally
            {
                if (succeeded)
                    try { Directory.Delete(recovery, true); }
                    catch (IOException) { Debug.LogWarning("Validated leaf asset pair retained; temporary bake recovery cleanup was deferred."); }
                    catch (UnauthorizedAccessException) { Debug.LogWarning("Validated leaf asset pair retained; temporary bake recovery cleanup was deferred."); }
            }
        }

        private static AarisLeafSourceIndex VerifyGeneratedPair()
        {
            if (!File.Exists(IndexPath) || !File.Exists(AtlasPath) ||
                !RawPairValid(File.ReadAllBytes(IndexPath), File.ReadAllBytes(AtlasPath)))
                throw new InvalidOperationException("Generated leaf source/atlas provenance check failed.");
            AarisLeafSourceIndex index = AarisLeafSourceIndex.Read(AssetDatabase.LoadAssetAtPath<TextAsset>(IndexPath));
            Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(AtlasPath);
            if (index == null || texture == null || texture.width != AtlasSize || texture.height != AtlasSize)
                throw new InvalidOperationException("Generated leaf sources or texture did not import correctly.");
            return index;
        }

        public static void Verify()
        {
            AarisLeafSourceIndex index = VerifyGeneratedPair();
            Debug.Log("AARIS_LEAF_SOURCE_PAIR_PASS trees=" + index.TreeCount + " anchors=" + index.Count +
                " atlas_sha256=" + index.AtlasSha256);
        }

        private static void ConfigureAtlas()
        {
            var importer = (TextureImporter)AssetImporter.GetAtPath(AtlasPath);
            if (importer == null) throw new InvalidOperationException("Leaf atlas importer unavailable.");
            importer.textureType = TextureImporterType.Default;
            importer.sRGBTexture = true;
            importer.alphaSource = TextureImporterAlphaSource.FromInput;
            importer.alphaIsTransparency = true;
            importer.isReadable = false;
            importer.mipmapEnabled = true;
            importer.mipMapsPreserveCoverage = true;
            importer.alphaTestReferenceValue = 0.45f;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.filterMode = FilterMode.Trilinear;
            importer.maxTextureSize = AtlasSize;
            importer.textureCompression = TextureImporterCompression.Compressed;
            TextureImporterPlatformSettings android = importer.GetPlatformTextureSettings("Android");
            android.name = "Android"; android.overridden = true;
            android.maxTextureSize = AtlasSize; android.format = TextureImporterFormat.ASTC_6x6;
            android.compressionQuality = 50;
            importer.SetPlatformTextureSettings(android);
            importer.SaveAndReimport();
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool Finite(Vector2 value) => Finite(value.x) && Finite(value.y);
        private static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
    }
}
#endif
