#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Optional native fixture for baked per-car LODs. Reuses the production fleet
    /// factory and its settled WheelColliders; never saves assets or changes gameplay.
    /// </summary>
    public static class AarisVehicleLodQA
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        const int Width = 1280, Height = 720;
        static readonly Type Fixture = typeof(AarisVehicleFleetVisualQA);
        static readonly string[] Ids = { "Hatchback", "SUV", "GT", "Utility" };
        static readonly int[] PaintVariants = { 0, 2, 3, 5 };
        static readonly int[] ShotLevels = { 0, 1, 0, 1, 0, 2, 0, 2 };
        static readonly float[] ShotDistances = { 32, 32, 32, 32, 60, 60, 60, 60 };
        static readonly Dictionary<Mesh, Geometry> geometries = new Dictionary<Mesh, Geometry>();
        static readonly Dictionary<Mesh, float> deviations = new Dictionary<Mesh, float>();
        static string directory;
        static Report report;
        static SavedSettings saved;
        static AarisVehicleWorld world;
        static GameObject root;
        static AarisVehicleMeshLod helper;
        static AarisVehicleLodLibrary library;
        static Subject subject;
        static Inventory baseline;
        static object factoryEvidence, factorySubject;
        static readonly Dictionary<string, object> fixtureOld = new Dictionary<string, object>();
        static int subjectIndex, shotIndex, phase;
        static bool running, stepping, finishing, images, studioStarted;

        [Serializable] sealed class Report
        {
            public string result = "RUNNING", unity, graphicsApi, graphicsDevice;
            public string scope = "Native Editor production factory and exactly settled WheelCollider poses. LOD0/1/2 are explicitly forced for evidence; physics is not stepped between levels. Counts include real renderer instances. Visible totals mean enabled/active/unforced eligible renderers, not camera-frustum visibility or GPU measurements; whole-hierarchy totals are separate. Renderer/material slot totals are not measured GPU draw calls. No handset frame time, RAM, or driving result is claimed.";
            public string reductionScope = "Near and far reduction compare eligible-renderer LOD1 and LOD2 triangle totals independently with LOD0. Any means either is lower; both means both are lower than LOD0, not necessarily different from each other. Source fallback at LOD1 remains explicit in level counts and the near flag. Legacy hasMeshReduction and subjectsWithMeasuredReduction fields are near-only aliases. PASS retains the original gate: at least one subject must reduce at LOD1, with all subjects separately required to satisfy LOD2 <= LOD1 <= LOD0.";
            public bool hardwarePerformanceMeasured, settingsRestored, captureImages;
            public int completedSubjects, completedImages, nativeErrorCount, subjectsWithMeasuredReduction;
            public int subjectsWithNearReduction, subjectsWithFarReduction, subjectsWithAnyReduction, subjectsWithBothReductions;
            public List<Subject> subjects = new List<Subject>();
            public WheelMaterialSharing wheelMaterialSharing;
            public List<string> errors = new List<string>();
        }
        [Serializable] sealed class WheelMaterialSharing
        {
            public string scope = "Actual cached vendor wheel source objects versus converted material objects after all four production builds. Counts describe material identity, not render calls or measured GPU batching.";
            public int sourceMaterialObjects, convertedMaterialObjects, equivalentPairs, equivalentPairsShared;
            public bool equivalenceValidated;
            public List<string> aliases = new List<string>();
        }
        [Serializable] sealed class Subject
        {
            public string id, pointId, sourceBody, sourceWheels, libraryPath, sourceVehicleDependencyHash;
            public bool productionFactoryBuilt, fallbackUsed, fourWheelsGrounded, hasMeshReduction, restored, unknownTypePreservedSource;
            public bool hasNearMeshReduction, hasFarMeshReduction, hasAnyMeshReduction, hasBothMeshReductions;
            public int boundMeshFilters;
            public List<Level> levels = new List<Level>();
            public List<Shot> shots = new List<Shot>();
        }
        [Serializable] sealed class Level
        {
            public int level, renderers, visibleRenderers, materialSlots, visibleMaterialSlots, uniqueMaterials, meshFilters, swappedMeshFilters;
            public long hierarchyTriangles, visibleTriangles, hierarchyVertices, visibleVertices;
            public bool rendererInventoryPreserved, materialReferencesPreserved, transformsPreserved, physicsPreserved, componentTopologyPreserved;
            public List<MeshEvidence> meshes = new List<MeshEvidence>();
            public List<WheelEvidence> wheels = new List<WheelEvidence>();
        }
        [Serializable] sealed class MeshEvidence
        {
            public string hierarchy, sourceMesh, selectedMesh, sourceAsset, selectedAsset, sourceGuid, selectedGuid;
            public long sourceLocalId, selectedLocalId;
            public int sourceVertices, selectedVertices, sourceTriangles, selectedTriangles, sourceIndexedComponents, selectedIndexedComponents;
            public int sourceIndexedBoundaryEdges, selectedIndexedBoundaryEdges;
            public int sourceGeometricComponents, selectedGeometricComponents, sourceBoundaryCurves, selectedBoundaryCurves;
            public int sourceInheritedDegenerateTriangles, selectedInheritedDegenerateTriangles;
            public float sampledSurfaceDeviation, permittedSampledSurfaceDeviation;
            public int[] sourceSubmeshTriangles, selectedSubmeshTriangles;
            public bool mapped, changed, visible, boundsMetadataPreserved, componentTopologyPreserved;
            public Vector3 localBoundsCenter, localBoundsSize, geometryBoundsCenter, geometryBoundsSize;
        }
        [Serializable] sealed class WheelEvidence
        {
            public int index;
            public string collider, visual;
            public float radius, suspensionDistance, meshCenterToPose, poseMovement, localVisualMovement, geometryBoundsCenterMovement;
            public bool grounded, nativePoseUnchanged, visualTransformUnchanged, cullingBoundsPreserved;
            public Vector3 nativePose, visualOffsetCenter, visualGeometryBoundsCenter, visualGeometryBoundsSize, groundPoint;
        }
        [Serializable] sealed class Shot
        {
            public string file, angle;
            public int forcedLevel, foregroundPixels, magentaPixels;
            public float distance, verticalFieldOfView;
            public Vector3 eye, target;
        }
        sealed class SavedSettings
        {
            internal bool asyncCompilation = ShaderUtil.allowAsyncCompilation;
            internal SimulationMode simulation = Physics.simulationMode;
            internal int antiAliasing = QualitySettings.antiAliasing;
            internal bool crossFade = QualitySettings.enableLODCrossFade;
            internal bool batching = GraphicsSettings.useScriptableRenderPipelineBatching;
            internal bool linear = GraphicsSettings.lightsUseLinearIntensity, temperature = GraphicsSettings.lightsUseColorTemperature;
            internal AmbientMode ambient = RenderSettings.ambientMode;
            internal Color sky = RenderSettings.ambientSkyColor, equator = RenderSettings.ambientEquatorColor, ground = RenderSettings.ambientGroundColor;
            internal float intensity = RenderSettings.ambientIntensity;
            internal bool fog = RenderSettings.fog;
            internal Material skybox = RenderSettings.skybox;
            internal Light sun = RenderSettings.sun;
        }
        sealed class Inventory
        {
            internal Renderer[] renderers;
            internal Material[][] materials;
            internal bool[] enabled, forced;
            internal MeshFilter[] filters;
            internal Mesh[] meshes;
            internal Bounds[] rendererBounds;
            internal Transform[] transforms;
            internal Vector3[] positions, scales;
            internal Quaternion[] rotations;
            internal Collider[] colliders;
            internal WheelCollider[] wheels;
            internal Transform[] wheelVisuals;
            internal Vector3[] wheelOffsets, wheelPoses, wheelVisualPositions;
            internal Quaternion[] wheelRotations;
            internal Bounds[] wheelGeometry;
            internal float[] wheelRadii, wheelTravel;
            internal Vector3[] wheelCenters;
            internal Rigidbody body;
            internal Vector3 velocity, angularVelocity;
        }
        sealed class Geometry
        {
            internal Vector3[] vertices;
            internal bool[] used;
            internal int triangles, components, boundaryEdges;
            internal int[] submeshTriangles, componentEuler;
            internal Bounds bounds;
            internal AarisVehicleQemReducer.Shape shape;
        }
        readonly struct Edge : IEquatable<Edge>
        {
            readonly int a, b;
            internal Edge(int x, int y) { a = Math.Min(x, y); b = Math.Max(x, y); }
            public bool Equals(Edge other) => a == other.a && b == other.b;
            public override bool Equals(object value) => value is Edge other && Equals(other);
            public override int GetHashCode() => unchecked(a * 397 ^ b);
            internal int A => a;
        }

        static object Read(object value, string name) => value.GetType().GetField(name, All).GetValue(value);
        static void Write(object value, string name, object item) => value.GetType().GetField(name, All).SetValue(value, item);
        static object FixtureRead(string name) => Fixture.GetField(name, All).GetValue(null);
        static void FixtureWrite(string name, object value) => Fixture.GetField(name, All).SetValue(null, value);
        static object FixtureCall(string name, params object[] args) => Fixture.GetMethod(name, All).Invoke(null, args);
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        static bool Finite(Vector3 v) => Finite(v.x) && Finite(v.y) && Finite(v.z);
        static bool Near(Vector3 a, Vector3 b) => (a - b).sqrMagnitude <= 1e-10f;
        static bool Near(Bounds a, Bounds b) => Near(a.center, b.center) && Near(a.size, b.size);
        static bool Visible(Renderer r) => r != null && r.enabled && !r.forceRenderingOff && r.gameObject.activeInHierarchy;
        static string Hierarchy(Transform value)
        {
            string path = value.name;
            while (value.parent != null && value != root.transform) { value = value.parent; path = value.name + "/" + path; }
            return path;
        }
        static int Find(int[] parents, int v)
        {
            while (parents[v] != v) { parents[v] = parents[parents[v]]; v = parents[v]; } return v;
        }
        static void Join(int[] parents, int a, int b)
        {
            a = Find(parents, a); b = Find(parents, b); if (a != b) parents[Math.Max(a, b)] = Math.Min(a, b);
        }
        static Geometry Inspect(Mesh mesh)
        {
            if (geometries.TryGetValue(mesh, out var result)) return result;
            result = new Geometry { vertices = new Vector3[mesh.vertexCount], used = new bool[mesh.vertexCount], submeshTriangles = new int[mesh.subMeshCount] };
            var parents = new int[mesh.vertexCount]; for (int i = 0; i < parents.Length; i++) parents[i] = i;
            var edges = new Dictionary<Edge, int>(); var triangles = new List<int>();
            using (Mesh.MeshDataArray data = MeshUtility.AcquireReadOnlyMeshData(mesh))
            {
                using (var vertices = new NativeArray<Vector3>(mesh.vertexCount, Allocator.Temp))
                { data[0].GetVertices(vertices); vertices.CopyTo(result.vertices); }
                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                {
                    Need(mesh.GetTopology(sub) == MeshTopology.Triangles, "Non-triangle fleet mesh: " + mesh.name);
                    using (var indices = new NativeArray<int>(data[0].GetSubMesh(sub).indexCount, Allocator.Temp))
                    {
                        data[0].GetIndices(indices, sub, true);
                        Need(indices.Length % 3 == 0, "Incomplete triangle indices: " + mesh.name);
                        result.submeshTriangles[sub] = indices.Length / 3; result.triangles += indices.Length / 3;
                        for (int i = 0; i < indices.Length; i += 3)
                        {
                            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                            Need(a >= 0 && b >= 0 && c >= 0 && a < parents.Length && b < parents.Length && c < parents.Length, "Invalid mesh indices");
                            result.used[a] = result.used[b] = result.used[c] = true; Join(parents, a, b); Join(parents, b, c);
                            triangles.Add(a);
                            foreach (var edge in new[] { new Edge(a, b), new Edge(b, c), new Edge(c, a) })
                            { edges.TryGetValue(edge, out int count); edges[edge] = count + 1; }
                        }
                    }
                }
            }
            var euler = new Dictionary<int, int>(); bool hasBounds = false;
            for (int i = 0; i < result.vertices.Length; i++)
            {
                Need(Finite(result.vertices[i]), "Nonfinite mesh position: " + mesh.name);
                if (!result.used[i]) continue;
                int component = Find(parents, i); euler.TryGetValue(component, out int count); euler[component] = count + 1;
                if (!hasBounds) { result.bounds = new Bounds(result.vertices[i], Vector3.zero); hasBounds = true; }
                else result.bounds.Encapsulate(result.vertices[i]);
            }
            foreach (var edge in edges)
            {
                int component = Find(parents, edge.Key.A); euler[component]--;
                if (edge.Value == 1) result.boundaryEdges++;
            }
            foreach (int vertex in triangles) euler[Find(parents, vertex)]++;
            result.components = euler.Count; result.componentEuler = new int[euler.Count]; euler.Values.CopyTo(result.componentEuler, 0); Array.Sort(result.componentEuler);
            Need(hasBounds, "Empty referenced mesh: " + mesh.name); geometries.Add(mesh, result); return result;
        }
        static bool SameTopology(Geometry a, Geometry b)
        {
            if (a.components != b.components || a.boundaryEdges != b.boundaryEdges || a.submeshTriangles.Length != b.submeshTriangles.Length) return false;
            for (int i = 0; i < a.componentEuler.Length; i++) if (a.componentEuler[i] != b.componentEuler[i]) return false;
            for (int i = 0; i < a.submeshTriangles.Length; i++) if ((a.submeshTriangles[i] == 0) != (b.submeshTriangles[i] == 0)) return false;
            return true;
        }
        static Bounds WorldGeometry(Transform visual)
        {
            Bounds result = default; bool has = false;
            foreach (MeshFilter filter in visual.GetComponentsInChildren<MeshFilter>(true))
            {
                Mesh mesh = filter.sharedMesh; if (mesh == null) continue; Geometry data = Inspect(mesh);
                for (int v = 0; v < data.vertices.Length; v++) if (data.used[v])
                {
                    Vector3 point = filter.transform.TransformPoint(data.vertices[v]); Need(Finite(point), "Nonfinite transformed mesh vertex");
                    if (!has) { result = new Bounds(point, Vector3.zero); has = true; } else result.Encapsulate(point);
                }
            }
            Need(has, "No wheel geometry: " + visual.name); return result;
        }
        static Inventory Snapshot()
        {
            var value = new Inventory { renderers = root.GetComponentsInChildren<Renderer>(true), filters = root.GetComponentsInChildren<MeshFilter>(true),
                transforms = root.GetComponentsInChildren<Transform>(true), colliders = root.GetComponentsInChildren<Collider>(true) };
            value.materials = new Material[value.renderers.Length][]; value.enabled = new bool[value.renderers.Length]; value.forced = new bool[value.renderers.Length];
            value.rendererBounds = new Bounds[value.renderers.Length];
            for (int i = 0; i < value.renderers.Length; i++)
            { value.materials[i] = value.renderers[i].sharedMaterials; value.enabled[i] = value.renderers[i].enabled; value.forced[i] = value.renderers[i].forceRenderingOff; value.rendererBounds[i] = value.renderers[i].bounds; }
            value.meshes = new Mesh[value.filters.Length]; for (int i = 0; i < value.filters.Length; i++) value.meshes[i] = value.filters[i].sharedMesh;
            value.positions = new Vector3[value.transforms.Length]; value.scales = new Vector3[value.transforms.Length]; value.rotations = new Quaternion[value.transforms.Length];
            for (int i = 0; i < value.transforms.Length; i++)
            { value.positions[i] = value.transforms[i].localPosition; value.scales[i] = value.transforms[i].localScale; value.rotations[i] = value.transforms[i].localRotation; }
            var motor = root.GetComponent<AarisVehicleMotor>(); Need(motor != null, "Production motor missing");
            value.wheels = (WheelCollider[])Read(motor, "wheels"); value.wheelVisuals = (Transform[])Read(motor, "visualWheels"); value.wheelOffsets = (Vector3[])Read(motor, "visualWheelCenterOffsets");
            Need(value.wheels.Length == 4 && value.wheelVisuals.Length == 4 && value.wheelOffsets.Length == 4, "Four authored wheel bindings required");
            value.wheelPoses = new Vector3[4]; value.wheelRotations = new Quaternion[4]; value.wheelGeometry = new Bounds[4]; value.wheelVisualPositions = new Vector3[4];
            value.wheelRadii = new float[4]; value.wheelTravel = new float[4]; value.wheelCenters = new Vector3[4];
            for (int i = 0; i < 4; i++)
            {
                Need(value.wheels[i] != null && value.wheelVisuals[i] != null, "Wheel binding missing");
                value.wheels[i].GetWorldPose(out value.wheelPoses[i], out value.wheelRotations[i]);
                value.wheelRadii[i] = value.wheels[i].radius; value.wheelTravel[i] = value.wheels[i].suspensionDistance; value.wheelCenters[i] = value.wheels[i].center;
                Need(Finite(value.wheelRadii[i]) && value.wheelRadii[i] > .01f && Finite(value.wheelTravel[i]) && value.wheelTravel[i] >= 0f,
                    "Invalid native wheel dimensions");
                value.wheelVisualPositions[i] = value.wheelVisuals[i].localPosition; value.wheelGeometry[i] = WorldGeometry(value.wheelVisuals[i]);
            }
            value.body = root.GetComponent<Rigidbody>(); Need(value.body != null, "Production Rigidbody missing");
            value.velocity = value.body.linearVelocity; value.angularVelocity = value.body.angularVelocity; return value;
        }
        static void SameObjects<T>(T[] before, T[] after, string label) where T : Object
        {
            Need(before.Length == after.Length, label + " count changed");
            for (int i = 0; i < before.Length; i++) Need(before[i] == after[i], label + " object/order changed");
        }
        static Level MeasureLevel(int level)
        {
            helper.ForceLevelForEditorEvidence(level);
            var measured = new Level { level = level, rendererInventoryPreserved = true, materialReferencesPreserved = true, transformsPreserved = true, physicsPreserved = true, componentTopologyPreserved = true };
            SameObjects(baseline.renderers, root.GetComponentsInChildren<Renderer>(true), "Renderer");
            SameObjects(baseline.filters, root.GetComponentsInChildren<MeshFilter>(true), "MeshFilter");
            SameObjects(baseline.transforms, root.GetComponentsInChildren<Transform>(true), "Transform");
            SameObjects(baseline.colliders, root.GetComponentsInChildren<Collider>(true), "Collider");
            for (int i = 0; i < baseline.transforms.Length; i++)
            {
                Transform t = baseline.transforms[i];
                Need(Near(t.localPosition, baseline.positions[i]) && Near(t.localScale, baseline.scales[i]) && Quaternion.Angle(t.localRotation, baseline.rotations[i]) < .001f,
                    "LOD changed an authored/posed transform: " + Hierarchy(t));
            }
            var materials = new HashSet<Material>(); measured.renderers = baseline.renderers.Length;
            for (int i = 0; i < baseline.renderers.Length; i++)
            {
                Renderer renderer = baseline.renderers[i]; Material[] slots = renderer.sharedMaterials;
                SameObjects(baseline.materials[i], slots, "Material slot");
                Need(renderer.enabled == baseline.enabled[i] && renderer.forceRenderingOff == baseline.forced[i], "LOD changed renderer visibility");
                Need(Near(renderer.bounds, baseline.rendererBounds[i]), "LOD changed world culling bounds: " + renderer.name);
                measured.materialSlots += slots.Length; foreach (Material material in slots) if (material != null) materials.Add(material);
                bool visible = Visible(renderer); if (visible) { measured.visibleRenderers++; measured.visibleMaterialSlots += slots.Length; }
                Mesh mesh = renderer is SkinnedMeshRenderer skinned ? skinned.sharedMesh : renderer.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh != null)
                {
                    Geometry data = Inspect(mesh); measured.hierarchyTriangles += data.triangles; measured.hierarchyVertices += mesh.vertexCount;
                    if (visible) { measured.visibleTriangles += data.triangles; measured.visibleVertices += mesh.vertexCount; }
                }
            }
            measured.uniqueMaterials = materials.Count; measured.meshFilters = baseline.filters.Length;
            var entries = new Dictionary<Mesh, AarisVehicleLodLibrary.Entry>(); foreach (var entry in library.entries) entries.Add(entry.sourceMesh, entry);
            for (int i = 0; i < baseline.filters.Length; i++)
            {
                MeshFilter filter = baseline.filters[i]; Mesh original = baseline.meshes[i], current = filter.sharedMesh;
                if (original == null) { Need(current == null, "LOD created a missing mesh"); continue; }
                bool mapped = entries.TryGetValue(original, out var entry) && filter.GetComponent<MeshRenderer>() != null;
                Mesh expected = mapped && level != 0 ? (level == 1 ? entry.lod1 : entry.lod2) : original;
                Need(current == expected, "LOD selected an unexpected sharedMesh: " + Hierarchy(filter.transform));
                Geometry source = Inspect(original), selected = Inspect(current); bool topology = true;
                float measuredDeviation = 0f;
                float permittedDeviation = Mathf.Max(original.bounds.size.x, Mathf.Max(original.bounds.size.y, original.bounds.size.z)) * (level == 1 ? .0025f : .006f);
                // Index boundaries include duplicated UV/normal attributes and may
                // legitimately reduce. Compare actual geometric surfaces instead.
                if (mapped && (entry.lod1 != original || entry.lod2 != original))
                {
                    if (source.shape == null) source.shape = AarisVehicleQemReducer.Describe(original);
                    if (selected.shape == null) selected.shape = AarisVehicleQemReducer.Describe(current);
                }
                if (current != original)
                {
                    if (source.shape == null) source.shape = AarisVehicleQemReducer.Describe(original);
                    if (selected.shape == null) selected.shape = AarisVehicleQemReducer.Describe(current);
                    topology = AarisVehicleQemReducer.SameShape(source.shape, selected.shape);
                    Need(topology, "LOD changed a geometric component, boundary curve, or Euler topology: " + filter.name);
                    if (!deviations.TryGetValue(current, out measuredDeviation))
                    {
                        measuredDeviation = AarisVehicleQemReducer.Validate(original, current, permittedDeviation);
                        deviations.Add(current, measuredDeviation);
                    }
                    Need(measuredDeviation <= permittedDeviation, "Saved LOD surface samples exceeded displacement bound");
                }
                Need(original.bounds == current.bounds, "LOD changed local culling bounds");
                var meshEvidence = new MeshEvidence { hierarchy = Hierarchy(filter.transform), sourceMesh = original.name, selectedMesh = current.name,
                    sourceAsset = AssetDatabase.GetAssetPath(original), selectedAsset = AssetDatabase.GetAssetPath(current), mapped = mapped, changed = current != original,
                    sourceVertices = original.vertexCount, selectedVertices = current.vertexCount, sourceTriangles = source.triangles, selectedTriangles = selected.triangles,
                    sourceIndexedComponents = source.components, selectedIndexedComponents = selected.components,
                    sourceIndexedBoundaryEdges = source.boundaryEdges, selectedIndexedBoundaryEdges = selected.boundaryEdges,
                    sourceGeometricComponents = source.shape == null ? -1 : source.shape.components, selectedGeometricComponents = selected.shape == null ? -1 : selected.shape.components,
                    sourceBoundaryCurves = source.shape == null ? -1 : source.shape.boundaryCurves, selectedBoundaryCurves = selected.shape == null ? -1 : selected.shape.boundaryCurves,
                    sourceInheritedDegenerateTriangles = source.shape == null ? -1 : source.shape.inheritedDegenerateTriangles,
                    selectedInheritedDegenerateTriangles = selected.shape == null ? -1 : selected.shape.inheritedDegenerateTriangles,
                    sampledSurfaceDeviation = measuredDeviation, permittedSampledSurfaceDeviation = permittedDeviation,
                    sourceSubmeshTriangles = source.submeshTriangles, selectedSubmeshTriangles = selected.submeshTriangles, visible = Visible(filter.GetComponent<Renderer>()),
                    boundsMetadataPreserved = true, componentTopologyPreserved = topology, localBoundsCenter = current.bounds.center, localBoundsSize = current.bounds.size,
                    geometryBoundsCenter = selected.bounds.center, geometryBoundsSize = selected.bounds.size };
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(original, out meshEvidence.sourceGuid, out meshEvidence.sourceLocalId);
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(current, out meshEvidence.selectedGuid, out meshEvidence.selectedLocalId);
                if (current != original) measured.swappedMeshFilters++; measured.meshes.Add(meshEvidence);
            }
            Need(root.GetComponent<Rigidbody>() == baseline.body && Near(baseline.body.linearVelocity, baseline.velocity) && Near(baseline.body.angularVelocity, baseline.angularVelocity), "LOD changed Rigidbody state");
            for (int i = 0; i < 4; i++)
            {
                WheelCollider wheel = baseline.wheels[i]; Transform visual = baseline.wheelVisuals[i]; wheel.GetWorldPose(out Vector3 pose, out Quaternion rotation);
                Bounds geometry = WorldGeometry(visual); Vector3 center = visual.position + visual.rotation * baseline.wheelOffsets[i];
                bool poseUnchanged = Near(pose, baseline.wheelPoses[i]) && Quaternion.Angle(rotation, baseline.wheelRotations[i]) < .001f;
                Need(poseUnchanged && wheel.radius == baseline.wheelRadii[i] && wheel.suspensionDistance == baseline.wheelTravel[i] && wheel.center == baseline.wheelCenters[i], "LOD changed native wheel pose or physics parameters");
                Need(Finite(center) && Finite(pose) && Finite(geometry.center) && Finite(geometry.size), "Nonfinite wheel evidence");
                bool grounded = wheel.GetGroundHit(out WheelHit hit);
                measured.wheels.Add(new WheelEvidence { index = i, collider = Hierarchy(wheel.transform), visual = Hierarchy(visual),
                    radius = wheel.radius, suspensionDistance = wheel.suspensionDistance, meshCenterToPose = Vector3.Distance(center, pose),
                    poseMovement = Vector3.Distance(pose, baseline.wheelPoses[i]), localVisualMovement = Vector3.Distance(visual.localPosition, baseline.wheelVisualPositions[i]),
                    geometryBoundsCenterMovement = Vector3.Distance(geometry.center, baseline.wheelGeometry[i].center), grounded = grounded,
                    nativePoseUnchanged = poseUnchanged, visualTransformUnchanged = Near(visual.localPosition, baseline.wheelVisualPositions[i]), cullingBoundsPreserved = true,
                    nativePose = pose, visualOffsetCenter = center, visualGeometryBoundsCenter = geometry.center, visualGeometryBoundsSize = geometry.size, groundPoint = grounded ? hit.point : Vector3.zero });
            }
            return measured;
        }

        static int WheelKind(Material material)
        {
            string name = material.name.ToLowerInvariant();
            if (name.Contains("_tire_x") || name.Contains("_tyre_x")) return 0;
            if (name.Contains("_hubcap_x")) return 3;
            if (name.Contains("_rim_x")) return 1;
            return name.Contains("_trim_charcoal_x") ? 2 : -1;
        }
        static void MeasureWheelMaterials()
        {
            var evidence = new WheelMaterialSharing(); report.wheelMaterialSharing = evidence;
            var cache = (IDictionary)Read(world, "authoredMaterialCache");
            var sources = new List<Material>(); var converted = new List<Material>(); var unique = new HashSet<Material>();
            foreach (DictionaryEntry item in cache)
            {
                var source = item.Key as Material; var output = item.Value as Material;
                if (source == null || source.shader == null || source.shader.name != "Universal Render Pipeline/Lit" || WheelKind(source) < 0) continue;
                Need(output != null, "Cached wheel material was destroyed"); sources.Add(source); converted.Add(output); unique.Add(output);
                evidence.aliases.Add(source.name + " [" + source.GetInstanceID() + "] -> " + output.name + " [" + output.GetInstanceID() + "]");
            }
            evidence.sourceMaterialObjects = sources.Count; evidence.convertedMaterialObjects = unique.Count;
            MethodInfo equivalent = typeof(AarisVehicleWorld).GetMethod("SameWheelMaterialSource", All);
            Need(equivalent != null, "Shared wheel source equivalence method is missing");
            for (int i = 0; i < sources.Count; i++) for (int j = i + 1; j < sources.Count; j++)
            {
                if (WheelKind(sources[i]) != WheelKind(sources[j])) continue;
                bool equal = (bool)equivalent.Invoke(null, new object[] { sources[i], sources[j] });
                if (equal)
                {
                    evidence.equivalentPairs++;
                    Need(converted[i] == converted[j], "Equivalent wheel sources did not share converted material: " + sources[i].name + "/" + sources[j].name);
                    evidence.equivalentPairsShared++;
                }
                else Need(converted[i] != converted[j], "Different wheel source properties were aliased: " + sources[i].name + "/" + sources[j].name);
            }
            Need(sources.Count > 0, "No actual vendor wheel sources were measured"); evidence.equivalenceValidated = true;
        }
        static Bounds VisibleBounds()
        {
            Bounds bounds = default; bool has = false;
            foreach (Renderer renderer in baseline.renderers) if (Visible(renderer))
            { if (!has) { bounds = renderer.bounds; has = true; } else bounds.Encapsulate(renderer.bounds); }
            Need(has, "No production car is visible"); return bounds;
        }
        static void CaptureShot()
        {
            int level = ShotLevels[shotIndex]; helper.ForceLevelForEditorEvidence(level);
            Camera camera = (Camera)FixtureRead("camera"); Bounds bounds = VisibleBounds();
            bool side = shotIndex % 4 >= 2; float distance = ShotDistances[shotIndex];
            Vector3 direction = side ? new Vector3(-1, .12f, 0) : new Vector3(-1, .23f, 1.3f);
            camera.transform.position = bounds.center + direction.normalized * distance; camera.transform.LookAt(bounds.center);
            camera.allowMSAA = false;
            string angle = side ? "side" : "front";
            var shot = new Shot { file = subject.id.ToLowerInvariant() + "_" + distance.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "m_" + angle + "_lod" + level + ".png",
                forcedLevel = level, angle = angle, distance = distance, verticalFieldOfView = camera.fieldOfView, eye = camera.transform.position, target = bounds.center };
            RenderTexture previous = RenderTexture.active; RenderTexture target = RenderTexture.GetTemporary(Width, Height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default, 1);
            var texture = new Texture2D(Width, Height, TextureFormat.RGB24, false);
            var forced = new bool[baseline.renderers.Length]; for (int i = 0; i < forced.Length; i++) forced[i] = baseline.renderers[i].forceRenderingOff;
            try
            {
                camera.targetTexture = target;
                foreach (Renderer renderer in baseline.renderers) renderer.forceRenderingOff = true;
                FixtureCall("RenderStudio", target); RenderTexture.active = target; texture.ReadPixels(new Rect(0, 0, Width, Height), 0, 0); texture.Apply(); Color32[] background = texture.GetPixels32();
                for (int i = 0; i < forced.Length; i++) baseline.renderers[i].forceRenderingOff = forced[i];
                FixtureCall("RenderStudio", target); FixtureCall("RenderStudio", target); RenderTexture.active = target;
                texture.ReadPixels(new Rect(0, 0, Width, Height), 0, 0); texture.Apply(); Color32[] pixels = texture.GetPixels32();
                for (int i = 0; i < pixels.Length; i++)
                {
                    Color32 p = pixels[i], b = background[i];
                    if (Math.Abs(p.r - b.r) + Math.Abs(p.g - b.g) + Math.Abs(p.b - b.b) > 24) shot.foregroundPixels++;
                    if (p.r > 220 && p.b > 220 && p.g < 50) shot.magentaPixels++;
                }
                File.WriteAllBytes(Path.Combine(directory, shot.file), texture.EncodeToPNG()); subject.shots.Add(shot); report.completedImages++;
                Need(shot.foregroundPixels > 100, "No native subject at the specified distance: " + shot.file);
                Need(shot.magentaPixels < 20, "Error-magenta in native LOD photo: " + shot.file);
            }
            finally
            {
                for (int i = 0; i < forced.Length; i++) if (baseline.renderers[i] != null) baseline.renderers[i].forceRenderingOff = forced[i];
                camera.targetTexture = null; RenderTexture.active = previous; Object.DestroyImmediate(texture); RenderTexture.ReleaseTemporary(target);
            }
        }
        static void Save(string stage)
        {
            File.WriteAllText(Path.Combine(directory, "vehicle-lod-native-evidence.json"), JsonUtility.ToJson(report, true));
            File.WriteAllText(Path.Combine(directory, "vehicle-lod-native-progress.txt"), DateTime.UtcNow.ToString("O") + " " + stage + " subject=" + subjectIndex + " images=" + report.completedImages);
        }
        static void Log(string message, string trace, LogType type)
        {
            if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert) return;
            report.nativeErrorCount++;
            if (report.errors.Count < 48) report.errors.Add("Native " + type + ": " + message + "\n" + trace);
        }
        static void ClearSubject()
        {
            if (helper != null) helper.Restore(); helper = null;
            FixtureCall("DestroySubject", root); root = null;
            if (world != null) while (world.transform.childCount > 0) FixtureCall("DestroySubject", world.transform.GetChild(0).gameObject);
            baseline = null; geometries.Clear(); deviations.Clear();
        }
        static void Step()
        {
            if (!running || stepping) return; stepping = true;
            try
            {
                if (phase == 0)
                {
                    if (subjectIndex == Ids.Length) { MeasureWheelMaterials(); Finish(); return; }
                    string id = Ids[subjectIndex];
                    library = AssetDatabase.LoadAssetAtPath<AarisVehicleLodLibrary>("Assets/Resources/" + AarisVehicleLodLibrary.ResourcePathFor(id) + ".asset");
                    Need(library != null && library.vehicleTypeId == id, "Per-type LOD library missing: " + id);
                    AarisVehicleMeshLod.SetLibraryForEditorEvidence(library);
                    factorySubject = Activator.CreateInstance(Fixture.GetNestedType("Subject", BindingFlags.NonPublic), true);
                    Write(factorySubject, "id", id); Write(factorySubject, "paintVariant", PaintVariants[subjectIndex]);
                    string pointId = (string)FixtureCall("PaintPoint", id, PaintVariants[subjectIndex]); Write(factorySubject, "pointId", pointId);
                    subject = new Subject { id = id, pointId = pointId, libraryPath = AssetDatabase.GetAssetPath(library), sourceVehicleDependencyHash = library.sourceVehicleDependencyHash };
                    report.subjects.Add(subject); root = (GameObject)FixtureCall("BuildCar", world, factorySubject);
                    subject.productionFactoryBuilt = (bool)Read(factorySubject, "factoryBuilt"); subject.fallbackUsed = (bool)Read(factorySubject, "usedFallback");
                    subject.fourWheelsGrounded = (bool)Read(factorySubject, "groundedFourWheels"); subject.sourceBody = (string)Read(factorySubject, "actualBodyAsset"); subject.sourceWheels = (string)Read(factorySubject, "actualWheelAsset");
                    Need(subject.productionFactoryBuilt && !subject.fallbackUsed && subject.fourWheelsGrounded, "Production car did not build and settle: " + id);
                    phase = 1; Save("built"); return; // Allow native renderer registration before bounds/images.
                }
                if (phase == 1)
                {
                    baseline = Snapshot();
                    var unknown = new AarisVehicleMeshLod(root, "UnsupportedEvidenceType"); unknown.Sample(10000f, false);
                    Need(unknown.BoundMeshCount == 0 && !unknown.PreloadResolved, "Unknown type acquired a generic/global library");
                    for (int i = 0; i < baseline.filters.Length; i++) Need(baseline.filters[i].sharedMesh == baseline.meshes[i], "Unknown type changed authored geometry");
                    subject.unknownTypePreservedSource = true; helper = new AarisVehicleMeshLod(root, subject.id);
                    for (int level = 0; level < 3; level++) subject.levels.Add(MeasureLevel(level));
                    subject.boundMeshFilters = helper.BoundMeshCount; Need(subject.boundMeshFilters > 0, "No production meshes bound to per-type LODs");
                    Level high = subject.levels[0], near = subject.levels[1], far = subject.levels[2];
                    Need(near.hierarchyTriangles <= high.hierarchyTriangles && far.hierarchyTriangles <= near.hierarchyTriangles &&
                        near.visibleTriangles <= high.visibleTriangles && far.visibleTriangles <= near.visibleTriangles, "Actual per-car LOD counts increased");
                    subject.hasNearMeshReduction = near.visibleTriangles < high.visibleTriangles;
                    subject.hasFarMeshReduction = far.visibleTriangles < high.visibleTriangles;
                    subject.hasAnyMeshReduction = subject.hasNearMeshReduction || subject.hasFarMeshReduction;
                    subject.hasBothMeshReductions = subject.hasNearMeshReduction && subject.hasFarMeshReduction;
                    if (subject.hasNearMeshReduction) report.subjectsWithNearReduction++;
                    if (subject.hasFarMeshReduction) report.subjectsWithFarReduction++;
                    if (subject.hasAnyMeshReduction) report.subjectsWithAnyReduction++;
                    if (subject.hasBothMeshReductions) report.subjectsWithBothReductions++;
                    // Preserve old JSON consumers without changing their near-only meaning.
                    subject.hasMeshReduction = subject.hasNearMeshReduction;
                    report.subjectsWithMeasuredReduction = report.subjectsWithNearReduction;
                    helper.Restore(); for (int i = 0; i < baseline.filters.Length; i++) Need(baseline.filters[i].sharedMesh == baseline.meshes[i], "Source mesh was not restored");
                    subject.restored = true; shotIndex = 0; phase = images ? 2 : 3; Save("measured"); return;
                }
                if (phase == 2)
                {
                    CaptureShot(); shotIndex++; if (shotIndex == ShotLevels.Length) phase = 3; Save("photo"); return;
                }
                ClearSubject(); subject = null; subjectIndex++; report.completedSubjects++; phase = 0; Save("subject-complete");
            }
            catch (Exception error) { report.errors.Add(error.GetBaseException().ToString()); Finish(); }
            finally { stepping = false; if (running) EditorApplication.QueuePlayerLoopUpdate(); }
        }
        static void Attempt(Action action, string label)
        {
            try { action(); } catch (Exception error) { report.errors.Add(label + ": " + error.GetBaseException()); }
        }
        static void RestoreGlobals()
        {
            ShaderUtil.allowAsyncCompilation = saved.asyncCompilation; Physics.simulationMode = saved.simulation;
            RenderSettings.ambientMode = saved.ambient; RenderSettings.ambientSkyColor = saved.sky; RenderSettings.ambientEquatorColor = saved.equator; RenderSettings.ambientGroundColor = saved.ground;
            RenderSettings.ambientIntensity = saved.intensity; RenderSettings.fog = saved.fog; RenderSettings.skybox = saved.skybox; RenderSettings.sun = saved.sun != null ? saved.sun : null;
            QualitySettings.antiAliasing = saved.antiAliasing; QualitySettings.enableLODCrossFade = saved.crossFade;
            GraphicsSettings.useScriptableRenderPipelineBatching = saved.batching; GraphicsSettings.lightsUseLinearIntensity = saved.linear; GraphicsSettings.lightsUseColorTemperature = saved.temperature;
            report.settingsRestored = ShaderUtil.allowAsyncCompilation == saved.asyncCompilation && Physics.simulationMode == saved.simulation &&
                QualitySettings.antiAliasing == saved.antiAliasing && QualitySettings.enableLODCrossFade == saved.crossFade &&
                GraphicsSettings.useScriptableRenderPipelineBatching == saved.batching && GraphicsSettings.lightsUseLinearIntensity == saved.linear && GraphicsSettings.lightsUseColorTemperature == saved.temperature &&
                RenderSettings.ambientMode == saved.ambient && RenderSettings.ambientSkyColor == saved.sky && RenderSettings.ambientEquatorColor == saved.equator && RenderSettings.ambientGroundColor == saved.ground &&
                RenderSettings.ambientIntensity == saved.intensity && RenderSettings.fog == saved.fog && RenderSettings.skybox == saved.skybox && RenderSettings.sun == (saved.sun != null ? saved.sun : null);
        }
        static void Finish()
        {
            if (finishing) return; finishing = true; running = false; EditorApplication.update -= Step;
            Attempt(ClearSubject, "Subject cleanup");
            Attempt(() => { var renderer = FixtureRead("studioRenderer") as UniversalRenderer; if (studioStarted && renderer != null) renderer.depthPrimingMode = (DepthPrimingMode)FixtureRead("previousDepthPriming"); }, "Depth priming restore");
            Attempt(() => FixtureCall("DisposeFactory", world), "Factory cleanup"); world = null;
            Attempt(() => { var camera = FixtureRead("camera") as Camera; if (studioStarted && camera != null) Object.DestroyImmediate(camera.gameObject); }, "Camera cleanup");
            Attempt(() => { var floor = FixtureRead("floor") as GameObject; if (studioStarted && floor != null) Object.DestroyImmediate(floor); }, "Floor cleanup");
            Attempt(() => { var material = FixtureRead("floorMaterial") as Material; if (studioStarted && material != null) Object.DestroyImmediate(material); }, "Floor material cleanup");
            Attempt(() => { if (studioStarted && RenderSettings.sun != null) Object.DestroyImmediate(RenderSettings.sun.gameObject); }, "Sun cleanup");
            Attempt(RestoreGlobals, "Global settings restore");
            Attempt(() => { foreach (var item in fixtureOld) FixtureWrite(item.Key, item.Value); fixtureOld.Clear(); }, "Fixture state restore");
            Attempt(() => AarisVehicleMeshLod.SetLibraryForEditorEvidence(null), "Editor LOD injection reset");
            if (!report.settingsRestored) report.errors.Add("Global settings were not restored");
            if (report.completedSubjects != 4 || (images && report.completedImages != 32)) report.errors.Add("Incomplete native LOD fleet evidence");
            if (report.subjectsWithNearReduction == 0) report.errors.Add("No production car showed an effective eligible-renderer triangle reduction at LOD1");
            if (factoryEvidence != null)
                foreach (object error in (IList)Read(factoryEvidence, "errors")) report.errors.Add("Production factory: " + error);
            report.result = report.errors.Count == 0 && report.nativeErrorCount == 0 ? "PASS" : "FAIL";
            int exit = report.result == "PASS" ? 0 : 1;
            try { Save("finished"); }
            catch (Exception error) { exit = 1; Debug.LogError("LOD evidence save failed: " + error); }
            finally { Application.logMessageReceived -= Log; }
            Debug.Log("AARIS_VEHICLE_LOD_NATIVE_" + report.result + " subjects=" + report.completedSubjects + " images=" + report.completedImages + " errors=" + report.nativeErrorCount);
            EditorApplication.Exit(exit);
        }
        public static void Capture()
        {
            string requested = Environment.GetEnvironmentVariable("AARIS_VEHICLE_LOD_NATIVE_QA_DIR");
            Need(!string.IsNullOrWhiteSpace(requested) && Path.GetFullPath(requested).StartsWith("/tmp/", StringComparison.Ordinal), "AARIS_VEHICLE_LOD_NATIVE_QA_DIR must explicitly name a /tmp directory");
            Need(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "Batch native graphics required");
            Need(!Array.Exists(Environment.GetCommandLineArgs(), value => string.Equals(value, "-quit", StringComparison.OrdinalIgnoreCase)), "Do not pass -quit; staged LOD capture exits itself");
            Need(!running && !finishing && !(bool)FixtureRead("running"), "Another vehicle capture is active");
            directory = Path.GetFullPath(requested); Directory.CreateDirectory(directory); images = Environment.GetEnvironmentVariable("AARIS_VEHICLE_LOD_QA_IMAGES") != "0";
            report = new Report { unity = Application.unityVersion, graphicsApi = SystemInfo.graphicsDeviceType.ToString(), graphicsDevice = SystemInfo.graphicsDeviceName, captureImages = images };
            saved = new SavedSettings(); Application.logMessageReceived += Log;
            try
            {
                AarisVehicleLodBake.Validate();
                foreach (string field in new[] { "evidence", "camera", "floor", "floorMaterial", "studioRenderer", "previousDepthPriming" }) fixtureOld.Add(field, FixtureRead(field));
                factoryEvidence = Activator.CreateInstance(Fixture.GetNestedType("Evidence", BindingFlags.NonPublic), true); FixtureWrite("evidence", factoryEvidence);
                ShaderUtil.allowAsyncCompilation = false; Physics.simulationMode = SimulationMode.Script; studioStarted = true; FixtureCall("SetupStudio");
                world = new GameObject("LOD QA actual production car factory").AddComponent<AarisVehicleWorld>(); world.enabled = false;
                Need((bool)typeof(AarisVehicleWorld).GetMethod("Setup", All, null, Type.EmptyTypes, null).Invoke(world, null), "Production vehicle Setup failed");
                subjectIndex = shotIndex = phase = 0; running = true; Save("ready"); EditorApplication.update += Step; EditorApplication.QueuePlayerLoopUpdate();
            }
            catch (Exception error) { report.errors.Add(error.GetBaseException().ToString()); Finish(); }
        }
    }
}
#endif
