#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Offline replacement of existing, non-colliding residential apron visuals.
    /// The terrain, road network, pad objects and physical walking surface are preserved.
    /// Called only by the reviewed house baker inside its backed-up scene transaction.
    /// </summary>
    public static class AarisArchitectureFoundationMargins
    {
        const string PreviousReceipt = "/tmp/aaris-world-upgrade/house-apply-receipt.json";
        static readonly Regex MarginAssetPath = new Regex("^Assets/AarisWorld/Generated/BattleRoyaleHomes/Geometry_[0-9a-f]{12}/FoundationMargins/[^/]+\\.asset$");
        public static bool IsGeneratedMarginPath(string path)
        { return !string.IsNullOrEmpty(path) && MarginAssetPath.IsMatch(path); }
        [Serializable] public sealed class PadEvidence
        {
            public string houseName, objectId, filterId, rendererId, parentId, sourceMesh, mesh;
            public Vector3 position, scale;
            public Quaternion rotation;
            public Bounds sourceWorldBounds;
            public int triangles;
        }
        [Serializable] public sealed class Evidence
        {
            public int existingPads, housesWithoutPads, triangles;
            public PadEvidence[] pads;
            public string scope = "Existing residential pad visuals only; original meshes retained, no terrain or collision edits.";
        }
        sealed class Pad
        {
            internal AarisBattleRoyaleHouseBaker.House house;
            internal MeshFilter filter;
            internal MeshRenderer renderer;
            internal Bounds originalBounds;
            internal string objectId;
            internal Matrix4x4 originalPose;
            internal PadEvidence evidence;
        }
        [Serializable] sealed class EnvelopeDiagnostic
        {
            public string house, helperSha256, sourceMesh, assignedMesh;
            public int ring;
            public Vector2 perimeterPoint;
            public Vector3 worldPoint, housePosition, houseScale;
            public Quaternion houseRotation;
            public Bounds envelope, rendererBounds, meshBounds, meshWorldBounds;
            public Matrix4x4 padPose;
            public AarisBattleRoyaleHouseGeometry.Specification specification;
        }
        static void Check(bool value, string message)
        { if (!value) throw new InvalidOperationException("AARIS_FOUNDATION_MARGIN: " + message); }
        static string EnvelopeDetails(Pad pad, int ring, Vector2 point, Vector3 worldPoint)
        {
            Bounds local = pad.filter.sharedMesh.bounds;
            Bounds world = new Bounds(pad.filter.transform.TransformPoint(local.center), Vector3.zero);
            for (int i = 0; i < 8; i++)
                world.Encapsulate(pad.filter.transform.TransformPoint(local.center + Vector3.Scale(local.extents,
                    new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1))));
            string hash;
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var stream = File.OpenRead("Assets/AarisWorld/Editor/AarisArchitectureFoundationMargins.cs"))
                hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
            return JsonUtility.ToJson(new EnvelopeDiagnostic { house = pad.house.name, helperSha256 = hash,
                sourceMesh = pad.evidence.sourceMesh, assignedMesh = AssetDatabase.GetAssetPath(pad.filter.sharedMesh),
                ring = ring, perimeterPoint = point, worldPoint = worldPoint,
                envelope = pad.originalBounds, rendererBounds = pad.renderer.bounds,
                meshBounds = local, meshWorldBounds = world, padPose = pad.filter.transform.localToWorldMatrix,
                housePosition = pad.house.position, houseRotation = pad.house.rotation,
                houseScale = pad.house.scale, specification = pad.house.specification });
        }
        static List<Pad> Inspect(Scene main, AarisBattleRoyaleHouseBaker.House[] houses)
        {
            Check(main.IsValid() && main.isLoaded && houses != null && houses.Length == 83, "saved Main and all 83 houses are required");
            var transforms = main.GetRootGameObjects().SelectMany(x => x.GetComponentsInChildren<Transform>(true))
                .GroupBy(x => x.name).ToDictionary(x => x.Key, x => x.ToArray(), StringComparer.Ordinal);
            var previous = File.Exists(PreviousReceipt)
                ? JsonUtility.FromJson<AarisBattleRoyaleHouseBaker.Manifest>(File.ReadAllText(PreviousReceipt)) : null;
            var pads = new List<Pad>();
            foreach (var house in houses)
            {
                if (!transforms.TryGetValue(house.name + "_Foundation", out Transform[] found)) continue;
                Check(found.Length == 1, "ambiguous existing pad " + house.name);
                Transform tr = found[0];
                Check(tr.parent != null && tr.parent.name == "FoundationsAndAprons", "unexpected pad owner " + house.name);
                var filter = tr.GetComponent<MeshFilter>(); var renderer = tr.GetComponent<MeshRenderer>();
                Check(filter != null && filter.sharedMesh != null && renderer != null &&
                    tr.GetComponentsInChildren<Collider>(true).Length == 0, "pad must be a saved non-colliding mesh " + house.name);
                Check(!EditorUtility.IsDirty(filter.sharedMesh), "preserve dirty source pad " + house.name);
                var lod = tr.GetComponent<LODGroup>();
                Check(lod == null || lod.GetLODs().All(level => level.renderers.All(r => r == renderer)),
                    "existing pad LOD owns unrelated renderers " + house.name);
                Check(house.specification != null && house.specification.width >= 6 && house.specification.depth >= 6,
                    "invalid reviewed house dimensions " + house.name);
                string objectId = GlobalObjectId.GetGlobalObjectIdSlow(tr.gameObject).ToString();
                var evidence = new PadEvidence { houseName = house.name, objectId = objectId,
                    filterId = GlobalObjectId.GetGlobalObjectIdSlow(filter).ToString(),
                    rendererId = GlobalObjectId.GetGlobalObjectIdSlow(renderer).ToString(),
                    parentId = GlobalObjectId.GetGlobalObjectIdSlow(tr.parent.gameObject).ToString(),
                    sourceMesh = AssetDatabase.GetAssetPath(filter.sharedMesh), sourceWorldBounds = renderer.bounds,
                    position = tr.position, rotation = tr.rotation, scale = tr.lossyScale };
                Check(!string.IsNullOrEmpty(evidence.sourceMesh), "pad must reference a saved mesh asset " + house.name);
                if (evidence.sourceMesh.StartsWith(AarisArchitectureMaterials.Root + "/", StringComparison.Ordinal))
                {
                    PadEvidence original = previous != null && previous.foundationMargins != null && previous.foundationMargins.pads != null
                        ? previous.foundationMargins.pads.SingleOrDefault(p => p.houseName == house.name) : null;
                    Check(original != null && previous.status == "authored_pending_native_visual_and_traversal_review" &&
                        Regex.IsMatch(previous.previewFingerprint ?? "", "^[0-9a-f]{64}$") &&
                        IsGeneratedMarginPath(evidence.sourceMesh) &&
                        evidence.sourceMesh == AarisArchitectureMaterials.Root + "/Geometry_" + previous.previewFingerprint.Substring(0, 12) +
                            "/FoundationMargins/" + house.name + ".asset" &&
                        original.objectId == evidence.objectId && original.filterId == evidence.filterId &&
                        original.rendererId == evidence.rendererId && original.parentId == evidence.parentId &&
                        original.mesh == evidence.sourceMesh && !string.IsNullOrEmpty(original.sourceMesh) &&
                        !original.sourceMesh.StartsWith(AarisArchitectureMaterials.Root + "/", StringComparison.Ordinal) &&
                        AssetDatabase.LoadAssetAtPath<Mesh>(original.sourceMesh) != null &&
                        Vector3.Distance(original.position, evidence.position) < .001f &&
                        Quaternion.Angle(original.rotation, evidence.rotation) < .01f && Vector3.Distance(original.scale, evidence.scale) < .001f,
                        "previous margin needs its verified original pad receipt " + house.name);
                    // Asset names may change on import. The exact saved path and
                    // receipt identify a prior strip; it is not the original pad envelope.
                    // Retain the earliest verified source across further art revisions.
                    evidence.sourceMesh = original.sourceMesh;
                    evidence.sourceWorldBounds = original.sourceWorldBounds;
                }
                pads.Add(new Pad { house = house, filter = filter, renderer = renderer, originalBounds = evidence.sourceWorldBounds,
                    objectId = objectId, originalPose = tr.localToWorldMatrix, evidence = evidence });
            }
            Check(pads.Count > 0 && pads.Count <= houses.Length, "no existing residential pads found");
            return pads;
        }
        static float Ground(Vector3 world)
        {
            foreach (Terrain terrain in Terrain.activeTerrains)
            {
                if (terrain == null || terrain.terrainData == null) continue;
                Vector3 local = world - terrain.transform.position, size = terrain.terrainData.size;
                if (local.x >= 0 && local.z >= 0 && local.x <= size.x && local.z <= size.z)
                    return terrain.SampleHeight(world) + terrain.transform.position.y;
            }
            throw new InvalidOperationException("AARIS_FOUNDATION_MARGIN: margin has no native terrain support");
        }
        static Mesh Build(Pad pad)
        {
            var spec = pad.house.specification;
            Matrix4x4 houseMatrix = Matrix4x4.TRS(pad.house.position, pad.house.rotation, pad.house.scale);
            bool exteriorStairs = spec.style == 0 || spec.style == 5;
            float centreX = exteriorStairs ? -.96f : 0f;
            // Use the actual ground slab, excluding eaves, balconies and the exterior stair strip.
            float halfX = (spec.width - .42f - (exteriorStairs ? 1.92f : 0f)) * .5f;
            float halfZ = (spec.depth - .42f) * .5f;
            int nx = Mathf.Clamp(Mathf.CeilToInt(halfX * 2f / .85f), 4, 64);
            int nz = Mathf.Clamp(Mathf.CeilToInt(halfZ * 2f / .85f), 4, 64);
            var perimeter = new List<Vector2>(2 * (nx + nz));
            for (int i = 0; i < nx; i++) perimeter.Add(new Vector2(Mathf.Lerp(-1, 1, (float)i / nx), -1));
            for (int i = 0; i < nz; i++) perimeter.Add(new Vector2(1, Mathf.Lerp(-1, 1, (float)i / nz)));
            for (int i = 0; i < nx; i++) perimeter.Add(new Vector2(Mathf.Lerp(1, -1, (float)i / nx), 1));
            for (int i = 0; i < nz; i++) perimeter.Add(new Vector2(-1, Mathf.Lerp(1, -1, (float)i / nz)));
            var vertices = new List<Vector3>(perimeter.Count * 4);
            var colors = new List<Color>(perimeter.Count * 4);
            var uv = new List<Vector2>(perimeter.Count * 4);
            var triangles = new List<int>(perimeter.Count * 18);
            for (int ring = 0; ring < 4; ring++)
                foreach (Vector2 point in perimeter)
                {
                    Vector3 basePoint = new Vector3(centreX + point.x * halfX, 0, point.y * halfZ);
                    Vector3 anchor = houseMatrix.MultiplyPoint3x4(spec.localOrigin + basePoint / spec.scale);
                    float wave = .5f + .28f * Mathf.Sin(anchor.x * 1.17f + anchor.z * .43f) +
                        .17f * Mathf.Sin(anchor.z * 1.91f - anchor.x * .71f);
                    wave = Mathf.Clamp01(wave);
                    float margin = ring == 0 ? -.10f : ring == 1 ? .04f : ring == 2 ? .22f + wave * .12f : .46f + wave * .23f;
                    Vector3 recipe = new Vector3(centreX + point.x * (halfX + margin), 0, point.y * (halfZ + margin));
                    Vector3 world = houseMatrix.MultiplyPoint3x4(spec.localOrigin + recipe / spec.scale);
                    if (!(world.x >= pad.originalBounds.min.x - .015f && world.x <= pad.originalBounds.max.x + .015f &&
                        world.z >= pad.originalBounds.min.z - .015f && world.z <= pad.originalBounds.max.z + .015f))
                        Check(false, "new margin would leave the previous pad bounds " + EnvelopeDetails(pad, ring, point, world));
                    // Opaque geometry meets the existing grass by dipping below its height.
                    // No alpha overlay, transparent sorting, new collider or runtime deformation.
                    world.y = Ground(world) + (ring == 3 ? -.026f : ring == 2 ? .010f : .018f);
                    vertices.Add(pad.filter.transform.InverseTransformPoint(world));
                    uv.Add(new Vector2(world.x, world.z));
                    float shade = (ring == 0 ? .61f : ring == 1 ? .63f : ring == 2 ? .60f : .56f) *
                        Mathf.Lerp(.94f, 1.06f, wave);
                    colors.Add(new Color(shade * .93f, shade * .88f, shade * .76f, 1));
                }
            int count = perimeter.Count;
            for (int ring = 0; ring < 3; ring++)
                for (int i = 0; i < count; i++)
                {
                    int next = (i + 1) % count, a = ring * count + i, b = ring * count + next;
                    int c = (ring + 1) * count + i, d = (ring + 1) * count + next;
                    Add(a, c, b); Add(b, c, d);
                }
            void Add(int a, int b, int c)
            {
                Vector3 wa = pad.filter.transform.TransformPoint(vertices[a]);
                Vector3 wb = pad.filter.transform.TransformPoint(vertices[b]);
                Vector3 wc = pad.filter.transform.TransformPoint(vertices[c]);
                Vector3 middle = (wa + wb + wc) / 3f;
                Check(middle.y - Ground(middle) <= .065f, "margin triangle would float above terrain " + pad.house.name);
                if (Vector3.Cross(wb - wa, wc - wa).y < 0) { int swap = b; b = c; c = swap; }
                triangles.Add(a); triangles.Add(b); triangles.Add(c);
            }
            Check(triangles.Count / 3 <= 1536, "margin triangle budget exceeded");
            var mesh = new Mesh { name = "BRH_GroundMargin_" + pad.house.name };
            mesh.SetVertices(vertices); mesh.SetColors(colors); mesh.SetUVs(0, uv); mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals(); mesh.RecalculateTangents(); mesh.RecalculateBounds();
            return mesh;
        }
        internal static int RefreshSavedAppearance(Scene main, AarisBattleRoyaleHouseBaker.House[] houses,
            HashSet<string> selected)
        {
            var prepared = new List<(Mesh target, Color[] colors)>();
            foreach (Pad pad in Inspect(main, houses))
            {
                if (selected != null && !selected.Contains(pad.house.name)) continue;
                Mesh saved = pad.filter.sharedMesh;
                Check(IsGeneratedMarginPath(AssetDatabase.GetAssetPath(saved)) && saved.isReadable,
                    "refresh requires a saved native margin " + pad.house.name);
                Mesh candidate = Build(pad);
                try
                {
                    Vector3[] current = saved.vertices, rebuilt = candidate.vertices;
                    Check(current.Length == rebuilt.Length && current.Where((point, i) =>
                        (point - rebuilt[i]).sqrMagnitude > .000001f).Any() == false &&
                        saved.GetIndices(0).SequenceEqual(candidate.GetIndices(0)),
                        "refresh changed margin geometry " + pad.house.name);
                    prepared.Add((saved, candidate.colors));
                }
                finally { UnityEngine.Object.DestroyImmediate(candidate); }
            }
            foreach (var entry in prepared)
            {
                entry.target.colors = entry.colors;
                EditorUtility.SetDirty(entry.target);
                AssetDatabase.SaveAssetIfDirty(entry.target);
            }
            return prepared.Count;
        }

        public static Evidence Preview(Scene main, AarisBattleRoyaleHouseBaker.House[] houses)
        {
            List<Pad> pads = Inspect(main, houses);
            var result = new Evidence { existingPads = pads.Count, housesWithoutPads = houses.Length - pads.Count,
                pads = pads.Select(p => p.evidence).ToArray() };
            foreach (Pad pad in pads)
            {
                Mesh mesh = Build(pad);
                try { pad.evidence.triangles = (int)mesh.GetIndexCount(0) / 3; result.triangles += pad.evidence.triangles; }
                finally { UnityEngine.Object.DestroyImmediate(mesh); }
            }
            return result;
        }
        public static Evidence Apply(Scene main, AarisBattleRoyaleHouseBaker.House[] houses, string geometryFolder, Material sharedTrim)
        {
            Check(AssetDatabase.IsValidFolder(geometryFolder) && sharedTrim != null, "reviewed asset destination/material missing");
            List<Pad> pads = Inspect(main, houses);
            var result = new Evidence { existingPads = pads.Count, housesWithoutPads = houses.Length - pads.Count,
                pads = pads.Select(p => p.evidence).ToArray() };
            string folder = geometryFolder + "/FoundationMargins";
            Check(!AssetDatabase.IsValidFolder(folder), "margin destination already exists");
            AssetDatabase.CreateFolder(geometryFolder, "FoundationMargins");
            foreach (Pad pad in pads)
            {
                Mesh mesh = Build(pad);
                string path = folder + "/" + pad.house.name + ".asset";
                try
                {
                    AssetDatabase.CreateAsset(mesh, path);
                    Check(AssetDatabase.GetAssetPath(mesh) == path, "margin mesh was not persisted " + pad.house.name);
                }
                catch
                {
                    if (!AssetDatabase.Contains(mesh)) UnityEngine.Object.DestroyImmediate(mesh);
                    throw;
                }
                pad.evidence.mesh = path;
                pad.evidence.triangles = (int)mesh.GetIndexCount(0) / 3;
                result.triangles += pad.evidence.triangles;
                pad.filter.sharedMesh = mesh; pad.renderer.sharedMaterials = new[] { sharedTrim };
                pad.renderer.shadowCastingMode = ShadowCastingMode.Off; pad.renderer.receiveShadows = true;
                var lod = pad.filter.GetComponent<LODGroup>();
                if (lod == null) lod = pad.filter.gameObject.AddComponent<LODGroup>();
                // Keep the subtle contact strip to the same final cutoff as the house detail.
                lod.SetLODs(new[] { new LOD(.008f, new Renderer[] { pad.renderer }) }); lod.RecalculateBounds();
                Check(GlobalObjectId.GetGlobalObjectIdSlow(pad.filter.gameObject).ToString() == pad.objectId &&
                    pad.filter.transform.localToWorldMatrix == pad.originalPose, "existing pad identity or pose changed");
                EditorUtility.SetDirty(pad.filter); EditorUtility.SetDirty(pad.renderer); EditorUtility.SetDirty(lod);
            }
            EditorSceneManagerMark(main);
            return result;
        }
        static void EditorSceneManagerMark(Scene scene)
        { UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(scene); }
    }
}
#endif
