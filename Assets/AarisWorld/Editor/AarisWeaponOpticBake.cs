#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Original opaque optic artwork for the existing 2x/4x weapon variants.
    /// Run InspectMounts first, inspect native views, then supply explicit mount
    /// positions. No position is selected automatically or treated as final.
    /// </summary>
    public static class AarisWeaponOpticBake
    {
        private const string Folder = "Assets/Resources/AarisWeapons/Presentation/Optics";
        private const string OwnedRoot = "Aaris Authored Physical Optic";
        private const string AuthoringId = "aaris-physical-optic-v1";
        private const int Housing = 0, Rubber = 1, Lens = 2, Edge = 3;
        private static readonly string[] Ids = { "AssaultRifle", "BattleRifle", "DMR" };
        private static readonly Quaternion ImportedFacing = Quaternion.Euler(0f, 180f, 0f);

        [Serializable] private sealed class CatalogDocument { public AarisWeaponSpec[] weapons; }
        [Serializable] private sealed class PlacementDocument { public int schema; public Placement[] placements; }
        [Serializable] private sealed class Placement
        {
            public string id;
            // Metres relative to the normalized body AABB centre: +X right,
            // +Y up, +Z muzzle. The local optic mounting-foot plane is y=0.
            public Vector3 position_metres;
            public Vector3 rotation_degrees;
        }
        [Serializable] private sealed class Report
        {
            public int schema = 1;
            public string status, unity_version, input_file, error;
            public string coordinate_space = "Normalized weapon-body bounds centre; +X right, +Y up, +Z muzzle; optic foot underside y=0. Input placements are preview candidates until native visual review.";
            public bool original_models_edited = false, runtime_cameras_added = false;
            public bool transparent_materials = false, placement_visually_verified = false;
            public List<WeaponReport> weapons = new List<WeaponReport>();
        }
        [Serializable] private sealed class WeaponReport
        {
            public string id, prefab, body_mesh;
            public Bounds source_bounds_after_facing, canonical_body_bounds;
            public Vector3 source_root_scale;
            public float normalization, presentation_length_metres;
            public HeightSample[] centreline_samples;
            public bool attachment_written;
            public Vector3 mount_position_metres, mount_rotation_degrees;
            public Bounds generated_optic_local_bounds, canonical_optic_bounds, canonical_total_bounds;
            public int optic_vertices, optic_triangles, optic_material_slots;
            public bool optic_cpu_readable, opaque_material;
        }
        [Serializable] private sealed class HeightSample
        {
            public float z_min, z_max, top_y;
            public int vertices;
        }
        private sealed class Body
        {
            public AarisWeaponSpec spec;
            public GameObject prefab;
            public Mesh mesh;
            public Vector3 scale;
            public Bounds facedBounds, canonicalBounds;
            public float normalization;
            public WeaponReport report;
        }

        private sealed class Geometry
        {
            private readonly List<Vector3> positions = new List<Vector3>();
            private readonly List<Vector3> normals = new List<Vector3>();
            private readonly List<Vector2> uv = new List<Vector2>();
            private readonly List<int> indices = new List<int>();

            private int Vertex(Vector3 point, Vector3 normal, int finish)
            {
                int index = positions.Count;
                positions.Add(point); normals.Add(StableUnit(normal));
                uv.Add(new Vector2((finish + .5f) * .25f, .125f));
                return index;
            }
            public void Triangle(Vector3 a, Vector3 b, Vector3 c, Vector3 outward, int finish)
            {
                Vector3 normal = StableUnit(Vector3.Cross(b - a, c - a));
                if (Vector3.Dot(normal, outward) < 0f)
                { Vector3 swap = b; b = c; c = swap; normal = -normal; }
                indices.Add(Vertex(a, normal, finish));
                indices.Add(Vertex(b, normal, finish));
                indices.Add(Vertex(c, normal, finish));
            }
            public void SmoothTriangle(Vector3 a, Vector3 b, Vector3 c,
                Vector3 na, Vector3 nb, Vector3 nc, int finish)
            {
                if (Vector3.Dot(Vector3.Cross(b - a, c - a), na + nb + nc) < 0f)
                {
                    (b, c) = (c, b);
                    (nb, nc) = (nc, nb);
                }
                indices.Add(Vertex(a, na, finish));
                indices.Add(Vertex(b, nb, finish));
                indices.Add(Vertex(c, nc, finish));
            }
            public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d,
                Vector3 na, Vector3 nb, Vector3 nc, Vector3 nd, int finish)
            {
                if (Vector3.Dot(Vector3.Cross(b - a, c - a), na + nb + nc + nd) < 0f)
                {
                    Vector3 swap = b; b = d; d = swap;
                    swap = nb; nb = nd; nd = swap;
                }
                int start = Vertex(a, na, finish);
                Vertex(b, nb, finish); Vertex(c, nc, finish); Vertex(d, nd, finish);
                indices.Add(start); indices.Add(start + 1); indices.Add(start + 2);
                indices.Add(start); indices.Add(start + 2); indices.Add(start + 3);
            }
            public void FlatQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 outward, int finish)
            {
                Vector3 normal = StableUnit(Vector3.Cross(b - a, c - a));
                if (Vector3.Dot(normal, outward) < 0f) normal = -normal;
                Quad(a, b, c, d, normal, normal, normal, normal, finish);
            }
            public Mesh Build(string name, int limit)
            {
                Require(indices.Count / 3 <= limit, "Optic geometry budget exceeded.");
                var mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt16 };
                mesh.SetVertices(positions); mesh.SetNormals(normals); mesh.SetUVs(0, uv);
                mesh.SetTriangles(indices, 0); mesh.RecalculateBounds();
                // Constant palette UVs need no tangents: this material has no normal map.
                return mesh;
            }
        }

        [MenuItem("Aaris/Weapons/Inspect Physical Optic Mounts")]
        public static void InspectMounts()
        {
            Require(!EditorApplication.isPlayingOrWillChangePlaymode, "Optic inspection requires Edit Mode.");
            string reportPath = ReportPath();
            var report = new Report { status = "MOUNTS_REQUIRE_NATIVE_VISUAL_PLACEMENT", unity_version = Application.unityVersion };
            foreach (Body body in ReadBodies()) report.weapons.Add(body.report);
            File.WriteAllText(reportPath, JsonUtility.ToJson(report, true));
            Debug.Log("AARIS_WEAPON_OPTIC_MOUNTS_INSPECTED " + reportPath);
        }

        [MenuItem("Aaris/Weapons/Bake Physical Optics From Placements")]
        public static void Bake()
        {
            Require(!EditorApplication.isPlayingOrWillChangePlaymode, "Optic bake requires Edit Mode.");
            string reportPath = ReportPath();
            var report = new Report { status = "STARTED", unity_version = Application.unityVersion };
            Mesh compact = null, longScope = null;
            try
            {
                string inputPath = Environment.GetEnvironmentVariable("AARIS_WEAPON_OPTIC_PLACEMENTS");
                Require(!string.IsNullOrWhiteSpace(inputPath), "Set AARIS_WEAPON_OPTIC_PLACEMENTS to explicit per-ID metre-space mount data; there are no guessed defaults.");
                inputPath = Path.GetFullPath(inputPath);
                Require(inputPath.StartsWith("/tmp/", StringComparison.Ordinal) && File.Exists(inputPath), "Placement input must exist under /tmp.");
                report.input_file = inputPath;
                PlacementDocument document = JsonUtility.FromJson<PlacementDocument>(File.ReadAllText(inputPath));
                Require(document != null && document.schema == 1 && document.placements != null && document.placements.Length == Ids.Length,
                    "Expected schema 1 and exactly AR, BR and DMR placements.");
                var placements = new Dictionary<string, Placement>(StringComparer.Ordinal);
                foreach (Placement placement in document.placements)
                {
                    Require(placement != null && Array.IndexOf(Ids, placement.id) >= 0 &&
                        Finite(placement.position_metres) && Finite(placement.rotation_degrees) &&
                        !placements.ContainsKey(placement.id), "Invalid/duplicate placement.");
                    placements.Add(placement.id, placement);
                }
                List<Body> bodies = ReadBodies();
                foreach (Body body in bodies) ValidatePlacement(body, placements[body.spec.id]);

                compact = MakeCompact();
                longScope = MakeLong();
                VerifyMesh(compact, 750); VerifyMesh(longScope, 1000);
                EnsureFolder(Folder);
                Material finish = SavePaletteMaterial();
                compact = SaveMesh(compact, Folder + "/Low2x.asset");
                longScope = SaveMesh(longScope, Folder + "/Marksman4x.asset");

                foreach (Body body in bodies)
                {
                    Placement placement = placements[body.spec.id];
                    Mesh optic = body.spec.id == "DMR" ? longScope : compact;
                    string path = PrefabPath(body.spec.id);
                    GameObject contents = PrefabUtility.LoadPrefabContents(path);
                    try
                    {
                        RemoveOwnedOptic(contents.transform);
                        AddOptic(contents.transform, body, placement, optic, finish);
                        var bodyFilter = contents.GetComponent<MeshFilter>();
                        Require(bodyFilter != null && bodyFilter.sharedMesh == body.mesh,
                            "Original shared body geometry changed during optic authoring.");
                        bool saved;
                        GameObject asset = PrefabUtility.SaveAsPrefabAsset(contents, path, out saved);
                        Require(saved && asset != null, "Could not save optic presentation prefab.");
                        VerifySavedAttachment(asset, optic, finish);
                    }
                    finally { PrefabUtility.UnloadPrefabContents(contents); }
                    WeaponReport entry = body.report;
                    entry.attachment_written = true;
                    entry.mount_position_metres = placement.position_metres;
                    entry.mount_rotation_degrees = placement.rotation_degrees;
                    entry.generated_optic_local_bounds = optic.bounds;
                    entry.canonical_optic_bounds = TransformBounds(optic.bounds,
                        Matrix4x4.TRS(placement.position_metres, Quaternion.Euler(placement.rotation_degrees), Vector3.one));
                    entry.canonical_total_bounds = entry.canonical_body_bounds;
                    entry.canonical_total_bounds.Encapsulate(entry.canonical_optic_bounds.min);
                    entry.canonical_total_bounds.Encapsulate(entry.canonical_optic_bounds.max);
                    entry.optic_vertices = optic.vertexCount;
                    entry.optic_triangles = checked((int)optic.GetIndexCount(0)) / 3;
                    entry.optic_material_slots = 1;
                    entry.optic_cpu_readable = optic.isReadable;
                    entry.opaque_material = finish.GetFloat("_Surface") == 0f && finish.renderQueue < 2500;
                    report.weapons.Add(entry);
                }
                report.status = "BAKED_REQUIRES_NATIVE_PLACEMENT_REVIEW";
                File.WriteAllText(reportPath, JsonUtility.ToJson(report, true));
                Debug.Log("AARIS_WEAPON_OPTIC_BAKE_PASSED_REVIEW_REQUIRED " + reportPath);
            }
            catch (Exception ex)
            {
                report.status = "FAIL"; report.error = ex.ToString();
                File.WriteAllText(reportPath, JsonUtility.ToJson(report, true));
                throw;
            }
            finally
            {
                if (compact != null && !AssetDatabase.Contains(compact)) Object.DestroyImmediate(compact);
                if (longScope != null && !AssetDatabase.Contains(longScope)) Object.DestroyImmediate(longScope);
            }
        }

        private static List<Body> ReadBodies()
        {
            TextAsset json = Resources.Load<TextAsset>("AarisWeapons/weapon_catalog");
            Require(json != null, "Missing weapon catalog.");
            CatalogDocument catalog = JsonUtility.FromJson<CatalogDocument>(json.text);
            Require(catalog != null && catalog.weapons != null, "Invalid weapon catalog.");
            var result = new List<Body>();
            foreach (string id in Ids)
            {
                AarisWeaponSpec spec = Array.Find(catalog.weapons, candidate => candidate != null && candidate.id == id);
                Require(spec != null && spec.Valid && spec.scopePower == (id == "DMR" ? 4 : 2), "Unexpected optic tier: " + id);
                string expectedSource = id == "AssaultRifle" ? "AarisWeapons/PBR/M4A1/M4A1" : "AarisWeapons/PBR/BattleRifle/BattleRifle";
                Require(spec.modelResource == expectedSource, "Unreviewed source facing: " + id);
                string path = PrefabPath(id);
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Require(prefab != null, "Bake the consolidated presentation prefab first: " + path);
                MeshFilter filter = prefab.GetComponent<MeshFilter>();
                AarisBakedWeaponBounds boundsSource = prefab.GetComponent<AarisBakedWeaponBounds>();
                Require(filter != null && filter.sharedMesh != null && boundsSource != null,
                    "Expected the consolidated body and preserved source-corner descriptor.");
                var serialized = new SerializedObject(boundsSource);
                Require(serialized.FindProperty("bakedMesh").objectReferenceValue == filter.sharedMesh,
                    "Body corner descriptor does not match its mesh.");
                SerializedProperty corners = serialized.FindProperty("sourceBoundsCorners");
                Require(corners != null && corners.arraySize >= 8 && corners.arraySize % 8 == 0, "Invalid body corner descriptor.");
                Vector3 scale = prefab.transform.localScale;
                Require(Finite(scale) && scale.x > 0f && scale.y > 0f && scale.z > 0f, "Invalid body root scale.");
                Matrix4x4 facing = Matrix4x4.TRS(Vector3.zero, ImportedFacing, scale);
                Bounds faced = default(Bounds);
                for (int i = 0; i < corners.arraySize; i++)
                {
                    Vector3 point = facing.MultiplyPoint3x4(corners.GetArrayElementAtIndex(i).vector3Value);
                    Require(Finite(point), "Invalid source body corner.");
                    if (i == 0) faced = new Bounds(point, Vector3.zero); else faced.Encapsulate(point);
                }
                float longest = Mathf.Max(faced.size.x, faced.size.y, faced.size.z);
                Require(longest > .0001f, "Invalid body length.");
                float normalization = Mathf.Clamp(spec.presentationLengthMetres / longest, .0000001f, 10f);
                Require(Mathf.Abs(longest * normalization - spec.presentationLengthMetres) < .0001f,
                    "Body normalization cannot reach the catalog length.");
                var body = new Body { spec = spec, prefab = prefab, mesh = filter.sharedMesh,
                    scale = scale, facedBounds = faced, normalization = normalization,
                    canonicalBounds = new Bounds(Vector3.zero, faced.size * normalization) };
                body.report = new WeaponReport { id = id, prefab = path,
                    body_mesh = AssetDatabase.GetAssetPath(body.mesh), source_root_scale = scale,
                    source_bounds_after_facing = faced, canonical_body_bounds = body.canonicalBounds,
                    normalization = normalization, presentation_length_metres = spec.presentationLengthMetres };
                body.report.centreline_samples = CentrelineSamples(body, facing);
                result.Add(body);
            }
            return result;
        }

        private static HeightSample[] CentrelineSamples(Body body, Matrix4x4 facing)
        {
            const int bins = 16;
            var samples = new HeightSample[bins];
            float start = body.canonicalBounds.min.z, length = body.canonicalBounds.size.z;
            for (int i = 0; i < bins; i++) samples[i] = new HeightSample {
                z_min = start + length * i / bins, z_max = start + length * (i + 1) / bins,
                top_y = 0f, vertices = 0 };
            using (Mesh.MeshDataArray data = MeshUtility.AcquireReadOnlyMeshData(body.mesh))
            using (var points = new NativeArray<Vector3>(data[0].vertexCount, Allocator.Temp))
            {
                data[0].GetVertices(points);
                for (int i = 0; i < points.Length; i++)
                {
                    Vector3 point = (facing.MultiplyPoint3x4(points[i]) - body.facedBounds.center) * body.normalization;
                    if (Mathf.Abs(point.x) > .035f) continue;
                    int bin = Mathf.Clamp((int)((point.z - start) / Mathf.Max(.0001f, length) * bins), 0, bins - 1);
                    HeightSample sample = samples[bin];
                    if (sample.vertices == 0 || point.y > sample.top_y) sample.top_y = point.y;
                    sample.vertices++;
                }
            }
            return samples;
        }

        private static void ValidatePlacement(Body body, Placement placement)
        {
            Bounds limits = body.canonicalBounds; limits.Expand(new Vector3(.3f, .3f, .1f));
            Require(limits.Contains(placement.position_metres), "Mount input is outside the body vicinity: " + body.spec.id);
            Require(Mathf.Abs(placement.rotation_degrees.x) <= 180f && Mathf.Abs(placement.rotation_degrees.y) <= 180f &&
                Mathf.Abs(placement.rotation_degrees.z) <= 180f, "Invalid optic Euler rotation.");
        }

        private static void AddOptic(Transform root, Body body, Placement placement, Mesh mesh, Material material)
        {
            // Two cheap static transforms exactly cancel an arbitrary positive
            // source scale before correcting facing. A single TRS cannot in
            // general represent inverse nonuniform scale followed by rotation.
            var units = CreatePreviewObject(OwnedRoot, root);
            units.transform.localScale = new Vector3(1f / body.scale.x, 1f / body.scale.y, 1f / body.scale.z);
            units.layer = root.gameObject.layer;
            var visual = CreatePreviewObject(body.spec.id == "DMR" ? "Opaque 4x optic" : "Opaque low 2x optic", units.transform);
            Quaternion inverseFacing = Quaternion.Inverse(ImportedFacing);
            visual.transform.localPosition = inverseFacing * (body.facedBounds.center + placement.position_metres / body.normalization);
            visual.transform.localRotation = inverseFacing * Quaternion.Euler(placement.rotation_degrees);
            visual.transform.localScale = Vector3.one / body.normalization;
            visual.layer = root.gameObject.layer;
            visual.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = visual.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.On;
            renderer.receiveShadows = true;
            var marker = visual.AddComponent<AarisWeaponAttachmentVisual>();
            var serialized = new SerializedObject(marker);
            serialized.FindProperty("authoringId").stringValue = AuthoringId;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            Matrix4x4 liveBody = Matrix4x4.TRS(Vector3.zero, ImportedFacing, body.scale * body.normalization);
            Matrix4x4 child = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, units.transform.localScale) *
                Matrix4x4.TRS(visual.transform.localPosition, visual.transform.localRotation, visual.transform.localScale);
            Matrix4x4 expected = Matrix4x4.TRS(body.facedBounds.center * body.normalization + placement.position_metres,
                Quaternion.Euler(placement.rotation_degrees), Vector3.one);
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = Corner(mesh.bounds, i);
                Require(Vector3.Distance((liveBody * child).MultiplyPoint3x4(corner), expected.MultiplyPoint3x4(corner)) < .0001f,
                    "Metre-space optic transform did not reproduce the placement input.");
            }
        }

        private static void RemoveOwnedOptic(Transform root)
        {
            Transform prior = root.Find(OwnedRoot);
            if (prior == null) return;
            var markers = prior.GetComponentsInChildren<AarisWeaponAttachmentVisual>(true);
            Require(markers.Length == 1 && markers[0].AuthoringId == AuthoringId && prior.childCount == 1,
                "Existing optic subtree has unrelated content; refusing replacement.");
            Object.DestroyImmediate(prior.gameObject);
        }

        private static GameObject CreatePreviewObject(string name, Transform parent)
        {
            var result = EditorUtility.CreateGameObjectWithHideFlags(name, HideFlags.HideAndDontSave);
            SceneManager.MoveGameObjectToScene(result, parent.gameObject.scene);
            result.hideFlags = HideFlags.None;
            result.transform.hideFlags = HideFlags.None;
            result.transform.SetParent(parent, false);
            return result;
        }

        private static void VerifySavedAttachment(GameObject asset, Mesh mesh, Material material)
        {
            Transform root = asset.transform.Find(OwnedRoot);
            Require(root != null, "Saved optic subtree is missing.");
            var renderer = root.GetComponentInChildren<MeshRenderer>(true);
            var marker = root.GetComponentInChildren<AarisWeaponAttachmentVisual>(true);
            Require(renderer != null && marker != null && marker.AuthoringId == AuthoringId &&
                renderer.GetComponent<AarisWeaponAttachmentVisual>() == marker &&
                renderer.sharedMaterials.Length == 1 && renderer.sharedMaterial == material &&
                renderer.GetComponent<MeshFilter>().sharedMesh == mesh,
                "Saved optic mesh/material/marker mismatch.");
            Require(root.GetComponentsInChildren<Camera>(true).Length == 0 &&
                root.GetComponentsInChildren<Collider>(true).Length == 0 &&
                root.GetComponentsInChildren<Light>(true).Length == 0,
                "Optic contains unexpected runtime components.");
        }

        private static Mesh MakeCompact()
        {
            var geometry = new Geometry(); const float axis = .040f;
            Tube(geometry, axis, new[] { new Vector2(-.052f,.019f), new Vector2(-.048f,.021f),
                new Vector2(-.040f,.021f), new Vector2(-.034f,.017f), new Vector2(.018f,.017f),
                new Vector2(.036f,.023f), new Vector2(.052f,.023f) }, Housing);
            Tube(geometry, axis, new[] { new Vector2(-.047f,.0216f), new Vector2(-.041f,.0216f) }, Rubber);
            RingMount(geometry, axis, -.019f, .017f, .023f, .012f);
            RingMount(geometry, axis, .014f, .017f, .023f, .012f);
            RecessedLens(geometry, axis, -.052f, .019f, false);
            RecessedLens(geometry, axis, .052f, .023f, true);
            BeveledBlock(geometry, new Vector3(.019f, axis, -.003f), new Vector3(.011f,.013f,.013f), .001f, Housing);
            BeveledBlock(geometry, new Vector3(0f, axis + .021f, -.003f), new Vector3(.014f,.008f,.014f), .001f, Rubber);
            return geometry.Build("Aaris Low 2x Opaque Optic", 750);
        }

        private static Mesh MakeLong()
        {
            var geometry = new Geometry(); const float axis = .045f;
            Tube(geometry, axis, new[] { new Vector2(-.094f,.022f), new Vector2(-.087f,.024f),
                new Vector2(-.071f,.024f), new Vector2(-.058f,.018f), new Vector2(.031f,.018f),
                new Vector2(.069f,.027f), new Vector2(.094f,.027f) }, Housing);
            Tube(geometry, axis, new[] { new Vector2(-.086f,.0246f), new Vector2(-.073f,.0246f) }, Rubber);
            RingMount(geometry, axis, -.044f, .018f, .027f, .014f);
            RingMount(geometry, axis, .025f, .018f, .027f, .014f);
            RecessedLens(geometry, axis, -.094f, .022f, false);
            RecessedLens(geometry, axis, .094f, .027f, true);
            BeveledBlock(geometry, new Vector3(.022f, axis, -.004f), new Vector3(.015f,.015f,.016f), .0015f, Housing);
            BeveledBlock(geometry, new Vector3(0f, axis + .023f, -.004f), new Vector3(.018f,.012f,.018f), .0015f, Rubber);
            return geometry.Build("Aaris Marksman 4x Opaque Optic", 1000);
        }

        private static void Tube(Geometry geometry, float axis, Vector2[] profile, int finish)
        {
            const int sides = 12;
            for (int segment = 0; segment < profile.Length - 1; segment++)
            {
                Vector2 back = profile[segment], front = profile[segment + 1];
                float dz = front.x - back.x, dr = front.y - back.y;
                for (int i = 0; i < sides; i++)
                {
                    Vector3 a = Radial(i, sides), b = Radial(i + 1, sides);
                    Vector3 na = StableUnit(a * dz - Vector3.forward * dr);
                    Vector3 nb = StableUnit(b * dz - Vector3.forward * dr);
                    geometry.Quad(new Vector3(0f,axis,back.x)+a*back.y,
                        new Vector3(0f,axis,front.x)+a*front.y,
                        new Vector3(0f,axis,front.x)+b*front.y,
                        new Vector3(0f,axis,back.x)+b*back.y, na,na,nb,nb,finish);
                }
            }
        }

        private static void RingMount(Geometry geometry, float axis, float z, float tubeRadius, float footHeight, float depth)
        {
            Tube(geometry, axis, new[] { new Vector2(z-depth*.5f,tubeRadius+.0020f),
                new Vector2(z+depth*.5f,tubeRadius+.0020f) }, Edge);
            for (int face = -1; face <= 1; face += 2)
            {
                Vector3 centre = new Vector3(0f, axis, z + face * depth * .5f);
                for (int i = 0; i < 12; i++)
                {
                    Vector3 a = Radial(i,12), b = Radial(i+1,12);
                    geometry.FlatQuad(centre+a*(tubeRadius+.0020f),centre+b*(tubeRadius+.0020f),
                        centre+b*tubeRadius,centre+a*tubeRadius,Vector3.forward*face,Edge);
                }
            }
            BeveledBlock(geometry, new Vector3(0f,footHeight*.5f,z), new Vector3(.030f,footHeight,depth), .0012f,Housing);
        }

        private static void RecessedLens(Geometry geometry, float axis, float face, float radius, bool forward)
        {
            const int sides = 12; float direction = forward ? 1f : -1f;
            float innerRadius = radius * .78f, inset = face - direction * .0035f;
            Vector3 normal = Vector3.forward * direction;
            Vector3 faceCentre = new Vector3(0f,axis,face), insetCentre = new Vector3(0f,axis,inset);
            for (int i = 0; i < sides; i++)
            {
                Vector3 a = Radial(i,sides), b = Radial(i+1,sides);
                geometry.FlatQuad(faceCentre+a*radius,faceCentre+b*radius,faceCentre+b*innerRadius,faceCentre+a*innerRadius,normal,Edge);
                geometry.Quad(faceCentre+a*innerRadius,faceCentre+b*innerRadius,
                    insetCentre+b*innerRadius,insetCentre+a*innerRadius,-a,-b,-b,-a,Rubber);
                // A convex optical normal lobe moves the highlight across
                // the intact lens disk while keeping its rim and index budget.
                geometry.SmoothTriangle(insetCentre, insetCentre + a * innerRadius,
                    insetCentre + b * innerRadius, normal, normal + a * .30f,
                    normal + b * .30f, Lens);
            }
        }

        private static void BeveledBlock(Geometry geometry, Vector3 centre, Vector3 size, float bevel, int finish)
        {
            float x=size.x*.5f,y=size.y*.5f,z=size.z*.5f;
            Vector2[] section = { new Vector2(-x+bevel,-y),new Vector2(x-bevel,-y),
                new Vector2(x,-y+bevel),new Vector2(x,y-bevel),new Vector2(x-bevel,y),
                new Vector2(-x+bevel,y),new Vector2(-x,y-bevel),new Vector2(-x,-y+bevel) };
            var back=new Vector3[8]; var front=new Vector3[8];
            for(int i=0;i<8;i++)
            { back[i]=centre+new Vector3(section[i].x,section[i].y,-z); front[i]=centre+new Vector3(section[i].x,section[i].y,z); }
            for(int i=0;i<8;i++)
            {
                int next=(i+1)%8; Vector3 outward=(back[i]+back[next]+front[i]+front[next])*.25f-centre;
                geometry.FlatQuad(back[i],front[i],front[next],back[next],outward,finish);
            }
            for(int i=1;i<7;i++)
            { geometry.Triangle(back[0],back[i],back[i+1],Vector3.back,finish); geometry.Triangle(front[0],front[i],front[i+1],Vector3.forward,finish); }
        }

        private static Material SavePaletteMaterial()
        {
            Color[] baseColors = { new Color(.060f,.072f,.080f,1f),new Color(.018f,.022f,.025f,1f),
                new Color(.026f,.070f,.083f,1f),new Color(.095f,.110f,.125f,1f) };
            Color[] metal = { new Color(.62f,0f,0f,.28f),new Color(0f,0f,0f,.20f),
                new Color(.06f,0f,0f,.79f),new Color(.72f,0f,0f,.38f) };
            Texture2D baseMap=SavePalette(Folder+"/OpticBasePalette.asset",baseColors,false);
            Texture2D metalMap=SavePalette(Folder+"/OpticMetalSmoothnessPalette.asset",metal,true);
            Shader shader = Shader.Find("Aaris/Mobile Subject Lit") ??
                Shader.Find("Universal Render Pipeline/Lit");
            Require(shader!=null,"URP Lit shader is unavailable.");
            string path=Folder+"/OpaqueOpticPalette.mat";
            Material material=AssetDatabase.LoadAssetAtPath<Material>(path);
            if(material==null) { material=new Material(shader); AssetDatabase.CreateAsset(material,path); }
            material.shader=shader; material.name="Aaris Opaque Optic Palette";
            material.SetTexture("_BaseMap",baseMap); material.SetColor("_BaseColor",Color.white);
            material.SetTexture("_MetallicGlossMap",metalMap); material.SetFloat("_Metallic",1f);
            material.SetFloat("_Smoothness",1f); material.SetFloat("_WorkflowMode",1f);
            material.SetFloat("_Surface",0f); material.SetFloat("_ZWrite",1f); material.SetFloat("_AlphaClip",0f);
            material.SetFloat("_SrcBlend",(float)BlendMode.One); material.SetFloat("_DstBlend",(float)BlendMode.Zero);
            material.SetFloat("_Cull",(float)CullMode.Back); material.SetFloat("_SmoothnessTextureChannel",0f);
            material.SetFloat("_ReceiveShadows",1f); material.SetFloat("_SpecularHighlights",1f); material.SetFloat("_EnvironmentReflections",1f);
            material.EnableKeyword("_METALLICSPECGLOSSMAP"); material.DisableKeyword("_SPECULAR_SETUP");
            material.DisableKeyword("_SURFACE_TYPE_TRANSPARENT"); material.DisableKeyword("_ALPHATEST_ON");
            material.DisableKeyword("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A"); material.DisableKeyword("_RECEIVE_SHADOWS_OFF");
            material.DisableKeyword("_SPECULARHIGHLIGHTS_OFF"); material.DisableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
            material.DisableKeyword("_NORMALMAP"); material.renderQueue=(int)RenderQueue.Geometry;
            material.SetOverrideTag("RenderType","Opaque"); material.enableInstancing=true;
            EditorUtility.SetDirty(material); AssetDatabase.SaveAssetIfDirty(material);
            return material;
        }

        private static Texture2D SavePalette(string path, Color[] colors, bool linear)
        {
            var texture=new Texture2D(4,4,TextureFormat.RGBA32,false,linear) {
                name=Path.GetFileNameWithoutExtension(path), filterMode=FilterMode.Point,
                wrapMode=TextureWrapMode.Clamp, anisoLevel=0 };
            var pixels=new Color[16]; for(int i=0;i<16;i++) pixels[i]=colors[i%4];
            texture.SetPixels(pixels); texture.Apply(false,true);
            Texture2D saved=AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if(saved==null) { AssetDatabase.CreateAsset(texture,path); saved=texture; }
            else { EditorUtility.CopySerialized(texture,saved); Object.DestroyImmediate(texture); }
            EditorUtility.SetDirty(saved); AssetDatabase.SaveAssetIfDirty(saved);
            Require(saved.width==4 && saved.height==4 && !saved.isReadable,"Palette texture persistence failed.");
            return saved;
        }

        private static Mesh SaveMesh(Mesh generated,string path)
        {
            Mesh saved=AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if(saved==null) { AssetDatabase.CreateAsset(generated,path); saved=generated; }
            else { EditorUtility.CopySerialized(generated,saved); Object.DestroyImmediate(generated); }
            saved.UploadMeshData(true); EditorUtility.SetDirty(saved); AssetDatabase.SaveAssetIfDirty(saved);
            Require(!saved.isReadable,"Optic mesh retained runtime CPU readback.");
            VerifyMesh(saved,1000);
            return saved;
        }

        private static void VerifyMesh(Mesh mesh,int maxTriangles)
        {
            Require(mesh!=null && mesh.vertexCount>0 && mesh.vertexCount<65535 && mesh.subMeshCount==1 &&
                mesh.GetTopology(0)==MeshTopology.Triangles && mesh.GetIndexCount(0)%3==0 && mesh.GetIndexCount(0)/3<=maxTriangles,
                "Invalid optic mesh topology/budget.");
            using(Mesh.MeshDataArray data=MeshUtility.AcquireReadOnlyMeshData(mesh))
            using(var points=new NativeArray<Vector3>(data[0].vertexCount,Allocator.Temp))
            {
                data[0].GetVertices(points);
                for(int i=0;i<points.Length;i++) Require(Finite(points[i]),"Non-finite optic vertex.");
                data[0].GetNormals(points);
                for(int i=0;i<points.Length;i++) Require(Finite(points[i]) && points[i].sqrMagnitude>.9f,"Invalid optic normal.");
            }
        }

        private static Vector3 Radial(int i,int count) { float a=i*2f*Mathf.PI/count; return new Vector3(Mathf.Cos(a),Mathf.Sin(a),0f); }
        private static string PrefabPath(string id)=>"Assets/Resources/AarisWeapons/Presentation/"+id+".prefab";
        private static Vector3 Corner(Bounds bounds,int corner)=>bounds.center+new Vector3(
            (corner&1)==0?-bounds.extents.x:bounds.extents.x,(corner&2)==0?-bounds.extents.y:bounds.extents.y,(corner&4)==0?-bounds.extents.z:bounds.extents.z);
        private static Bounds TransformBounds(Bounds bounds,Matrix4x4 matrix)
        {
            var result=new Bounds(matrix.MultiplyPoint3x4(Corner(bounds,0)),Vector3.zero);
            for(int i=1;i<8;i++) result.Encapsulate(matrix.MultiplyPoint3x4(Corner(bounds,i)));
            return result;
        }
        // A face cross product has units of area. Unity's general-purpose
        // Vector3.normalized cutoff can zero valid millimetre bevel faces.
        // Normalize their actual magnitude while still refusing degenerate data.
        private static Vector3 StableUnit(Vector3 value)
        {
            float squaredLength = value.sqrMagnitude;
            Require(Finite(value) && Finite(squaredLength) && squaredLength > 1e-20f,
                "Degenerate or non-finite optic normal.");
            return value / Mathf.Sqrt(squaredLength);
        }
        private static bool Finite(Vector3 p)=>Finite(p.x)&&Finite(p.y)&&Finite(p.z);
        private static bool Finite(float v)=>!float.IsNaN(v)&&!float.IsInfinity(v);
        private static void Require(bool okay,string reason) { if(!okay) throw new InvalidOperationException("AARIS_OPTIC_BAKE: "+reason); }
        private static string ReportPath()
        {
            string path=Environment.GetEnvironmentVariable("AARIS_WEAPON_OPTIC_REPORT");
            if(string.IsNullOrWhiteSpace(path)) path="/tmp/aaris-optic-report-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+".json";
            path=Path.GetFullPath(path);
            Require(path.StartsWith("/tmp/",StringComparison.Ordinal)&&path.EndsWith(".json",StringComparison.OrdinalIgnoreCase)&&!File.Exists(path),"Use a new optic JSON report under /tmp.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)); return path;
        }
        private static void EnsureFolder(string folder)
        {
            string[] parts=folder.Split('/'); string current=parts[0];
            for(int i=1;i<parts.Length;i++)
            {
                string next=current+"/"+parts[i];
                if(!AssetDatabase.IsValidFolder(next)) Require(!string.IsNullOrEmpty(AssetDatabase.CreateFolder(current,parts[i])),"Cannot create optic asset folder.");
                current=next;
            }
        }
    }
}
#endif
