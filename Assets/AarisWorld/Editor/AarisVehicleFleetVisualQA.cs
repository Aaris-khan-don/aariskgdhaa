#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Unity.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Batch-only evidence fixture. Uses production factories and never saves assets/scenes.
    public static class AarisVehicleFleetVisualQA
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.Static;
        const int BaseWidth = 1280, BaseHeight = 720;
        static int Width = BaseWidth, Height = BaseHeight;
        static readonly Type World = typeof(AarisVehicleWorld), Bike = typeof(AarisRoadsideBikeScenery);
        static readonly Assembly Game = World.Assembly;
        static readonly Type Record = Game.GetType("Aaris.MapReview.AarisVehicleRecord", true);
        static readonly Type Point = Game.GetType("Aaris.MapReview.AarisVehiclePoint", true);
        static string directory;
        static Camera camera;
        static GameObject floor;
        static MeshCollider stagedRoadCollider;
        static Vector3 stageOrigin;
        static readonly List<Renderer> hiddenScenery = new List<Renderer>();
        static readonly List<(Terrain terrain, bool heightmap, bool foliage)> hiddenTerrains =
            new List<(Terrain, bool, bool)>();
        static AarisCharacterVisual scalePlayer;
        static Vector3 scalePlayerAnchor;
        static Material floorMaterial;
        static UniversalRenderer studioRenderer;
        static DepthPrimingMode previousDepthPriming;
        static Evidence evidence;
        static readonly string[] SubjectIds = { "Hatchback", "SUV", "GT", "Utility", "Bike" };
        static readonly int[] PaintVariants = { 0, 2, 3, 5, 0 };
        static readonly string[] ViewNames = { "front", "rear", "side", "low", "paint", "glass", "wheel", "headlight", "taillight" };
        static readonly int[] RoadViews = { 0, 1, 2, 5, 6, 7, 8 };
        static readonly int[] HeroFleetIndices = { 2, 4 };
        static int BaseViewCount => nativeRoad ? RoadViews.Length : ViewNames.Length;
        static readonly string[] ActiveViewNames = { "active-front", "active-brake", "active-reverse" };
        static bool activeLampLayout;
        static bool scaleViews;
        static bool carsOnly;
        static bool heroViews;
        static bool manualContacts, nativeRoad, heroPair;
        static EditorContactPreview stagedContacts;
        static string diagnosticMaterial, diagnosticSurface;
        // The optional car scope omits the final Bike entry; the default fleet is unchanged.
        static int ExpectedSubjects => heroPair ? HeroFleetIndices.Length :
            carsOnly ? SubjectIds.Length - 1 : SubjectIds.Length;
        static int FleetIndex(int index) => heroPair ? HeroFleetIndices[index] : index;
        static int ExpectedImages
        {
            get
            {
                int images = 0;
                for (int i = 0; i < ExpectedSubjects; i++) images += ViewCount(SubjectIds[FleetIndex(i)]);
                return images;
            }
        }
        static int ViewCount(Subject s) => ViewCount(s.id);
        static int ViewCount(string id) => heroPair ? 1 : BaseViewCount +
            (scaleViews ? (id == "Bike" ? 2 : 1) : 0) +
            (heroViews && id != "Bike" ? 1 : 0) +
            (activeLampLayout && id != "Bike" ? ActiveViewNames.Length : 0);
        static string ViewName(Subject s, int index)
        {
            if (heroPair) return "hero";
            if (index < BaseViewCount) return ViewNames[nativeRoad ? RoadViews[index] : index];
            index -= BaseViewCount;
            if (scaleViews)
            {
                if (index == 0) return "player-scale";
                if (s.id == "Bike") return "engine";
                index--;
            }
            if (heroViews && s.id != "Bike")
            {
                if (index == 0) return "hero";
                index--;
            }
            return ActiveViewNames[index];
        }
        enum Phase { Build, Inspect, Shot, Cleanup }
        static Phase phase;
        static int subjectIndex, viewIndex;
        static bool running, stepping, finishing;
        static AarisVehicleWorld world;
        static AarisRoadsideBikeScenery bike;
        static GameObject subject;
        static Subject currentSubject;
        static SavedSettings saved;
        static Progress progress;
        sealed class SavedSettings
        {
            internal bool asyncCompilation = ShaderUtil.allowAsyncCompilation;
            internal SimulationMode simulation = Physics.simulationMode;
            internal int antiAliasing = QualitySettings.antiAliasing;
            internal bool lodCrossFade = QualitySettings.enableLODCrossFade;
            internal bool srpBatching = GraphicsSettings.useScriptableRenderPipelineBatching;
            internal bool linearLights = GraphicsSettings.lightsUseLinearIntensity;
            internal bool colorTemperature = GraphicsSettings.lightsUseColorTemperature;
            internal AmbientMode ambient = RenderSettings.ambientMode;
            internal Color sky = RenderSettings.ambientSkyColor, equator = RenderSettings.ambientEquatorColor, ground = RenderSettings.ambientGroundColor;
            internal float intensity = RenderSettings.ambientIntensity;
            internal bool fog = RenderSettings.fog;
            internal Material skybox = RenderSettings.skybox;
            internal Light sun = RenderSettings.sun;
        }
        [Serializable] sealed class Progress
        {
            public string phase, subject, view, utc;
            public int completedImages, completedSubjects, editorUpdates;
            public double started, elapsed;
        }
        [Serializable] sealed class Evidence
        {
            public string stage, unity, graphicsApi, graphicsDevice, result, nativeScene;
            public Vector3 roadPosition;
            public bool hardwarePerformanceMeasured, androidShaderCompilationMeasured;
            public bool productionContactBatchCaptured;
            public bool manualEditorContactStaging, productionContactRegistrationCaptured;
            public int manualContactSubjectsVerified, manualContactRenderersCreated, manualContactRenderersDisposed;
            public int runtimeErrorCount, runtimeExceptionCount, runtimeAssertCount;
            public bool stagedEditorCapture = true;
            public bool forcedActiveLampLayout, carsOnly, heroViews;
            public int expectedSubjects, expectedImages;
            public int captureWidth, captureHeight;
            public bool highResolution;
            public int completedImages, completedSubjects, editorUpdates;
            public int qualityAntiAliasingBefore, qualityAntiAliasingInitialized, qualityAntiAliasingRestored;
            public bool qualityLODCrossFadeBefore, qualityLODCrossFadeInitialized, qualityLODCrossFadeRestored;
            public bool settingsRestored;
            public float playerHeightMetres, playerReferenceSourceHeightMetres;
            public string scope = "Native Editor factory studio; full production bodies, paint, wheels and parked lamp state. Play-only contact registration is skipped. Renderer slots are not measured GPU draw calls.";
            public List<Subject> subjects = new List<Subject>();
            public List<string> errors = new List<string>();
            public List<string> runtimeErrors = new List<string>();
        }
        [Serializable] sealed class Subject
        {
            public string id, pointId, requestedResource, actualBodyAsset, actualWheelAsset, error;
            public bool factoryBuilt, usedFallback, groundedFourWheels;
            public int paintVariant, renderers, materialSlots, uniqueMaterials, uniqueTextures;
            public int propertyBlockRenderers, wheelColliders, groundedWheels;
            public long triangles, vertices, textureResidentBytes;
            public long bikeCloseTriangles, bikeDistantTriangles;
            public int bikeCloseMaterialSlots, bikeDistantMaterialSlots;
            public Vector3 boundsCenter, boundsSize, bodyCenter, bodySize, frontLampCenter, rearLampCenter;
            public List<Shot> shots = new List<Shot>();
            public List<string> materialNames = new List<string>();
            public List<BikeTyreGround> bikeTyreGround = new List<BikeTyreGround>();
            public List<CarWheelFit> carWheelFit = new List<CarWheelFit>();
            public ContactEvidence contact;
        }
        [Serializable] sealed class ContactEvidence
        {
            public string scope = "Manual Editor staging of the existing production contact renderer; Play registration and runtime frame scheduling are not measured.";
            public string parameterSource = "AarisVehicleWorld.BindVehicle", materialAsset, shader;
            public Vector2 footprint;
            public float clearance, range, anchorOffset, opacity, receiverDepthBias;
            public bool wheelPhotoVerified, disposed;
        }
        [Serializable] sealed class ContactShot
        {
            public string scope = "One invocation of production DrawContacts for this Editor update; counts are submitted instances, not measured GPU draw calls.";
            public int submittedInstances, probes, productionInvocations, changedPixels, darkenedPixels, brightenedPixels;
            public bool validReceiver, occupiedWheelPlane, pixelVerified;
            public Vector3 receiverPoint, receiverNormal;
            public string controlFile;
        }
        [Serializable] sealed class CarWheelFit
        {
            public int index;
            public string wheel, visual;
            public string scope = "Read-only factory wheel geometry and native pose before/after 160 fixed 0.02 s studio steps. Before-settle native poses are uninitialized evidence, not driving or handset performance proof.";
            public bool authoredGeometryMeasured;
            public string authoredGeometrySource;
            public Vector3 authoredGeometryCenterLocal, authoredGeometrySizeLocal;
            public Vector3 visualCenterOffset;
            public Quaternion visualRotationOffset;
            public CarWheelState beforeSettle, afterSettle;
        }
        [Serializable] sealed class CarWheelState
        {
            public Vector3 rootWorldPosition, colliderMountLocal, colliderCenterLocal;
            public Quaternion poseRotationWorld;
            public Vector3 colliderCenterWorld, suspensionAxisWorld, colliderLossyScale;
            public Vector3 poseLocal, poseWorld, offsetVisualCenterWorld;
            public Vector3 geometryCenterWorld, geometryCenterLocal, geometrySizeLocal;
            public Vector3 tyreLowestWorldPoint, nativeGroundPoint, nativeGroundNormal;
            public Vector3 geometryGroundPoint, geometryGroundNormal;
            public float radius, radiusWorld, suspensionDistance, targetPosition, sprungMass, spring, damper;
            public float poseDeltaYFromMount, poseDeltaYFromColliderCenter;
            public float offsetCenterPoseError, geometryCenterPoseError;
            public float nativeGroundForce, nativePoseGroundGap, tyreWorldMinY, geometryGroundGap;
            public int indexedVertices;
            public bool geometryMeasured, nativeGroundHit, geometryGroundHit;
        }
        [Serializable] sealed class BikeTyreGround
        {
            public string wheel, material = "Aaris Road Bike 1", detail = "";
            public string scope = "Imported static tyre-submesh vertices split by root-local Z; signed vertical distance to the studio floor. Read-only geometry evidence, not WheelCollider contact or driving physics.";
            public bool measured, groundHit;
            public int indexedVertices;
            public float tyreWorldMinY, groundDistance, groundRayDistance;
            public Vector3 tyreLowestWorldPoint, groundPoint, groundNormal;
        }
        [Serializable] sealed class Shot
        {
            public string file, view;
            public bool forcedActiveLensLayout;
            public string forcedLampMaterial, forcedLampSurface;
            public int foregroundPixels, magentaPixels;
            public int width, height, renderTargetSamples;
            public float fieldOfView;
            public Vector3 eye, target;
            public CaptureState capture;
            public ContactShot contact;
        }
        [Serializable] sealed class CaptureState
        {
            public string request = "UniversalRenderPipeline.SingleCameraRequest";
            public int cameraCullingMask, cameraScene, activeScene, subjectScene, floorScene, floorLayer;
            public bool cullingParametersAvailable, floorLayerInCameraMask, floorBoundsInFrustum, subjectBoundsInFrustum;
            public uint effectiveCullingMask, floorRenderingLayerMask;
            public string cullingOptions, floorShader, liveRenderer, depthPriming;
            public bool floorActive, floorEnabled, floorForcedOff, floorShaderSupported, sameStudioRenderer;
            public int floorRenderQueue, visibleSubjectRenderers, cameraLayerIncludedSubjectRenderers;
        }
        static object Get(object target, string name) => target.GetType().GetField(name, All).GetValue(target);
        static void Set(object target, string name, object value) => target.GetType().GetField(name, All).SetValue(target, value);
        static object Call(object target, string name, params object[] args) => target.GetType().GetMethod(name, All).Invoke(target, args);
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        // Same bounded Editor staging technique as AarisMobileSubjectVisualQA.Contacts.
        // The inactive host never updates itself or enters the runtime singleton.
        // Its existing production DrawContacts performs the actual probing,
        // tyre placement, material setup and instanced submission unchanged.
        sealed class EditorContactPreview : IDisposable
        {
            internal const int Layer = 1; // Existing contact review uses TransparentFX.
            readonly Type type = Game.GetType("Aaris.MapReview.AarisSubjectContacts", true);
            readonly FieldInfo singleton;
            readonly object originalSingleton;
            readonly ContactEvidence detail;
            GameObject host;
            Component renderer;
            Array entries;
            Action<Camera> draw;
            bool counted;

            internal EditorContactPreview(AarisVehicleMotor motor, Bounds builtBounds, Subject s)
            {
                Need(!Application.isPlaying && SystemInfo.supportsInstancing, "Manual contact staging needs Edit mode and native instancing");
                singleton = type.GetField("instance", All);
                Need(singleton != null, "Production contact singleton contract missing");
                originalSingleton = singleton.GetValue(null);
                foreach (Renderer existing in Resources.FindObjectsOfTypeAll<Renderer>())
                    Need(!existing.gameObject.scene.IsValid() || existing.gameObject.scene != camera.gameObject.scene ||
                        existing.gameObject.layer != Layer, "Contact control layer contains another scene renderer");
                detail = new ContactEvidence {
                    // Exact values from the production BindVehicle call; use its
                    // actual builtBounds, not a photo's changing renderer bounds.
                    footprint = new Vector2(builtBounds.size.x * .95f, builtBounds.size.z * .92f),
                    clearance = .42f, range = 36f, anchorOffset = -.61f
                };
                Need(detail.footprint.x > 0f && detail.footprint.y > 0f, "Invalid production contact footprint");
                try
                {
                    host = new GameObject("Fleet QA manually staged production contacts");
                    host.SetActive(false); host.layer = Layer;
                    renderer = host.AddComponent(type);
                    if (Get(renderer, "paint") == null) Call(renderer, "Awake");
                    var paint = Get(renderer, "paint") as Material;
                    var mesh = Get(renderer, "quad") as Mesh;
                    var template = Resources.Load<Material>("AarisRivalContactMaterial");
                    Need(template != null && paint != null && mesh != null && paint.shader == template.shader &&
                        paint.shader.isSupported && paint.enableInstancing, "Production contact material/mesh initialization failed");
                    Need(paint.shader.name == "Aaris/Rival Soft Contact" && mesh.vertexCount == 8 && mesh.GetIndexCount(0) == 18,
                        "Unexpected production contact shader/mesh contract");
                    detail.materialAsset = AssetDatabase.GetAssetPath(template); detail.shader = paint.shader.name;
                    detail.opacity = paint.GetFloat("_Opacity"); detail.receiverDepthBias = paint.GetFloat("_ReceiverDepthBias");
                    Need(Mathf.Approximately(detail.opacity, .28f) && Mathf.Approximately(detail.receiverDepthBias, .13f),
                        "Production contact settings drifted; review before capturing");
                    entries = (Array)Get(renderer, "entries");
                    Need(entries != null && entries.Length > 0, "Production contact entry storage missing");
                    object entry = entries.GetValue(0);
                    Set(entry, "root", motor.transform); Set(entry, "vehicle", motor);
                    Set(entry, "size", detail.footprint); Set(entry, "clearance", detail.clearance);
                    Set(entry, "range", detail.range); Set(entry, "anchorOffset", detail.anchorOffset);
                    entries.SetValue(entry, 0);
                    MethodInfo method = type.GetMethod("DrawContacts", All, null, new[] { typeof(Camera) }, null);
                    Need(method != null, "Production contact drawing entrypoint missing");
                    draw = (Action<Camera>)Delegate.CreateDelegate(typeof(Action<Camera>), renderer, method);
                    Need(ReferenceEquals(singleton.GetValue(null), originalSingleton), "Manual staging changed production registration");
                    s.contact = detail; evidence.manualContactRenderersCreated++; counted = true;
                }
                catch { Dispose(); throw; }
            }

            internal ContactShot Submit(Camera observer)
            {
                Need(!Application.isPlaying && host != null && !host.activeInHierarchy && draw != null,
                    "Manual contact renderer state is invalid");
                object entry = entries.GetValue(0);
                Set(entry, "nextProbe", 0f); Set(entry, "valid", false); entries.SetValue(entry, 0);
                Physics.SyncTransforms();
                draw(observer); // Once only: all offscreen requests in this update share this submission.
                entry = entries.GetValue(0);
                var result = new ContactShot {
                    productionInvocations = 1,
                    submittedInstances = (int)type.GetProperty("LastDrawCount", All).GetValue(renderer),
                    probes = (int)type.GetProperty("LastProbeCount", All).GetValue(renderer),
                    validReceiver = (bool)Get(entry, "valid"), occupiedWheelPlane = (bool)Get(entry, "wheelPlane"),
                    receiverPoint = (Vector3)Get(entry, "sample"), receiverNormal = (Vector3)Get(entry, "normal")
                };
                Need(result.submittedInstances <= 5 && result.probes <= 1 && !result.occupiedWheelPlane,
                    "Manual parked contact staging changed production counts or entered an occupied-wheel path");
                return result;
            }

            public void Dispose()
            {
                if (host == null) return;
                var paint = renderer == null ? null : Get(renderer, "paint") as Material;
                var mesh = renderer == null ? null : Get(renderer, "quad") as Mesh;
                // Inactive Edit hosts may not receive OnDestroy. Clear the
                // production references before explicitly releasing owned data.
                if (renderer != null) { Set(renderer, "paint", null); Set(renderer, "quad", null); }
                if (entries != null) Array.Clear(entries, 0, entries.Length);
                bool persistent = (paint != null && EditorUtility.IsPersistent(paint)) ||
                    (mesh != null && EditorUtility.IsPersistent(mesh));
                Object.DestroyImmediate(host); host = null; renderer = null; draw = null;
                if (mesh != null && !EditorUtility.IsPersistent(mesh)) Object.DestroyImmediate(mesh);
                if (paint != null && !EditorUtility.IsPersistent(paint)) Object.DestroyImmediate(paint);
                Need(!persistent && ReferenceEquals(singleton.GetValue(null), originalSingleton),
                    "Contact cleanup ownership or production registration changed");
                if (counted) { detail.disposed = true; evidence.manualContactRenderersDisposed++; counted = false; }
            }
        }
        static void CaptureLog(string message, string trace, LogType type)
        {
            if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert) return;
            evidence.runtimeErrorCount++;
            if (type == LogType.Exception) evidence.runtimeExceptionCount++;
            if (type == LogType.Assert) evidence.runtimeAssertCount++;
            if (evidence.runtimeErrors.Count < 32) evidence.runtimeErrors.Add(type + ": " + message + "\n" + trace);
        }
        static object NewPoint(string id) { var p = Activator.CreateInstance(Point, true); Set(p, "id", id); return p; }
        static string PaintPoint(string id, int variant)
        {
            MethodInfo method = (id == "Bike" ? Bike : World).GetMethod(
                id == "Bike" ? "StablePaintIndex" : "StablePaintVariant", All);
            for (int i = 0; i < 2048; i++)
            {
                string p = "fleet-studio-" + id + "-" + i;
                object[] args = id == "Bike" ? new object[] { p } : new object[] { p, id };
                if ((int)method.Invoke(null, args) == variant) return p;
            }
            throw new InvalidOperationException("Stable paint variant missing: " + id);
        }
        static bool Visible(Renderer r) => r != null && r.enabled && !r.forceRenderingOff &&
            r.gameObject.activeInHierarchy && (r is MeshRenderer || r is SkinnedMeshRenderer);
        static Bounds BoundsOf(GameObject root)
        {
            Bounds b = default; bool found = false;
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true)) if (Visible(r))
            { if (!found) { b = r.bounds; found = true; } else b.Encapsulate(r.bounds); }
            Need(found && b.size.sqrMagnitude > .01f, "No visible factory geometry: " + root.name); return b;
        }
        static void Inspect(GameObject root, Subject s)
        {
            Bounds b = BoundsOf(root); s.boundsCenter = b.center; s.boundsSize = b.size;
            var motor = root.GetComponent<AarisVehicleMotor>();
            if (motor != null)
            {
                var pivot = (Transform)Get(motor, "visualBodyPivot");
                if (pivot != null && pivot.childCount > 0)
                { Bounds body = BoundsOf(pivot.GetChild(0).gameObject); s.bodyCenter = body.center; s.bodySize = body.size; }
                var front = Get(motor, "frontLamps") as Renderer;
                var rear = Get(motor, "rearLamps") as Renderer;
                if (front != null) s.frontLampCenter = front.bounds.center;
                if (rear != null) s.rearLampCenter = rear.bounds.center;
            }
            var materials = new HashSet<Material>(); var textures = new HashSet<Texture>();
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true)) if (Visible(r))
            {
                s.renderers++; if (r.HasPropertyBlock()) s.propertyBlockRenderers++;
                Mesh mesh = r is SkinnedMeshRenderer skin ? skin.sharedMesh : r.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh != null) { s.vertices += mesh.vertexCount; for (int n = 0; n < mesh.subMeshCount; n++)
                    if (mesh.GetTopology(n) == MeshTopology.Triangles) s.triangles += (long)mesh.GetIndexCount(n) / 3; }
                s.materialSlots += r.sharedMaterials.Length;
                foreach (Material m in r.sharedMaterials) if (m != null && materials.Add(m))
                {
                    s.materialNames.Add(m.name + " | " + (m.shader == null ? "MISSING" : m.shader.name));
                    Need(m.shader != null && m.shader.isSupported, "Unsupported material: " + m.name);
                    foreach (string property in m.GetTexturePropertyNames())
                    { Texture t = m.GetTexture(property); if (t != null) textures.Add(t); }
                }
            }
            s.uniqueMaterials = materials.Count; s.uniqueTextures = textures.Count;
            foreach (Texture t in textures) s.textureResidentBytes += UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(t);
            if (s.id == "Bike")
            {
                var levels = root.GetComponent<LODGroup>().GetLODs();
                Need(levels.Length == 2, "Both motorcycle detail levels must be registered");
                (s.bikeCloseTriangles, s.bikeCloseMaterialSlots) = MeshCost(levels[0].renderers);
                (s.bikeDistantTriangles, s.bikeDistantMaterialSlots) = MeshCost(levels[1].renderers);
                Need(s.bikeDistantTriangles < 2400 && s.bikeDistantMaterialSlots <= 4,
                    "Motorcycle LOD cost exceeded");
                InspectBikeTyreGround(root, s);
                return;
            }
            Need(s.materialNames.Exists(name => name.EndsWith(" | Aaris/Mobile Vehicle Glazing")),
                "Production glass was not selected: " + s.id);
            if (s.id != "GT")
                Need(s.materialNames.Exists(name => name.EndsWith(" | Aaris/Mobile Vehicle Interior")),
                    "Production cabin was not selected: " + s.id);
        }

        static (long triangles, int slots) MeshCost(Renderer[] renderers)
        {
            long triangles = 0;
            int slots = 0;
            foreach (Renderer renderer in renderers)
            {
                slots += renderer.sharedMaterials.Length;
                Mesh mesh = renderer.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null) continue;
                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                    if (mesh.GetTopology(sub) == MeshTopology.Triangles)
                        triangles += mesh.GetIndexCount(sub) / 3;
            }
            return (triangles, slots);
        }
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);

        static CarWheelState MeasureCarWheelState(AarisVehicleMotor motor, WheelCollider wheel,
            Transform visual, Vector3 centerOffset)
        {
            Transform chassis = motor.transform;
            JointSpring suspension = wheel.suspensionSpring;
            var state = new CarWheelState
            {
                rootWorldPosition = chassis.position,
                colliderMountLocal = chassis.InverseTransformPoint(wheel.transform.position),
                colliderCenterLocal = wheel.center,
                colliderCenterWorld = wheel.transform.TransformPoint(wheel.center),
                suspensionAxisWorld = wheel.transform.up,
                colliderLossyScale = wheel.transform.lossyScale,
                radius = wheel.radius,
                radiusWorld = wheel.radius * Mathf.Abs(wheel.transform.lossyScale.y),
                suspensionDistance = wheel.suspensionDistance,
                targetPosition = suspension.targetPosition,
                sprungMass = wheel.sprungMass,
                spring = suspension.spring,
                damper = suspension.damper,
                offsetVisualCenterWorld = visual.position + visual.rotation * centerOffset
            };
            Need(Finite(state.radius) && state.radius > 0f && Finite(state.radiusWorld) && state.radiusWorld > 0f &&
                Finite(state.suspensionDistance) && state.suspensionDistance >= 0f &&
                Finite(state.targetPosition) && state.targetPosition >= 0f && state.targetPosition <= 1f &&
                Finite(state.sprungMass) && state.sprungMass >= 0f && Finite(state.spring) && state.spring >= 0f &&
                Finite(state.damper) && state.damper >= 0f, "Invalid wheel measurement parameters: " + wheel.name);
            wheel.GetWorldPose(out Vector3 pose, out Quaternion rotation);
            state.poseRotationWorld = rotation;
            state.poseWorld = pose; state.poseLocal = chassis.InverseTransformPoint(pose);
            state.poseDeltaYFromMount = state.poseLocal.y - state.colliderMountLocal.y;
            state.poseDeltaYFromColliderCenter = Vector3.Dot(pose - state.colliderCenterWorld, state.suspensionAxisWorld);
            state.offsetCenterPoseError = Vector3.Distance(state.offsetVisualCenterWorld, pose);
            Need(Finite(state.rootWorldPosition) && Finite(state.colliderMountLocal) && Finite(state.colliderCenterLocal) &&
                Finite(state.colliderCenterWorld) && Finite(state.suspensionAxisWorld) && Finite(state.colliderLossyScale) &&
                Finite(pose) && Finite(state.poseLocal) && Finite(state.offsetVisualCenterWorld) &&
                Finite(state.offsetCenterPoseError), "Non-finite wheel pose evidence: " + wheel.name);

            // Measure actual referenced vertices, including importer-only GPU mesh data.
            // A renderer AABB or nominal radius cannot establish actual tyre contact.
            Bounds worldBounds = default, localBounds = default;
            foreach (MeshFilter filter in visual.GetComponentsInChildren<MeshFilter>(true))
            {
                if (!Visible(filter.GetComponent<MeshRenderer>()) || filter.sharedMesh == null) continue;
                using (Mesh.MeshDataArray snapshot = MeshUtility.AcquireReadOnlyMeshData(filter.sharedMesh))
                {
                    Mesh.MeshData data = snapshot[0];
                    using (var vertices = new NativeArray<Vector3>(data.vertexCount, Allocator.Temp))
                    {
                        data.GetVertices(vertices); var seen = new HashSet<int>();
                        for (int sub = 0; sub < data.subMeshCount; sub++)
                        using (var indices = new NativeArray<int>(data.GetSubMesh(sub).indexCount, Allocator.Temp))
                        {
                            data.GetIndices(indices, sub, true);
                            foreach (int index in indices)
                            {
                                if (!seen.Add(index)) continue;
                                Need(index >= 0 && index < vertices.Length, "Invalid measured wheel vertex index");
                                Vector3 point = filter.transform.TransformPoint(vertices[index]);
                                Vector3 local = chassis.InverseTransformPoint(point);
                                Need(Finite(point) && Finite(local), "Non-finite measured wheel vertex");
                                if (!state.geometryMeasured)
                                {
                                    worldBounds = new Bounds(point, Vector3.zero); localBounds = new Bounds(local, Vector3.zero);
                                    state.tyreLowestWorldPoint = point; state.geometryMeasured = true;
                                }
                                else
                                {
                                    worldBounds.Encapsulate(point); localBounds.Encapsulate(local);
                                    if (point.y < state.tyreLowestWorldPoint.y) state.tyreLowestWorldPoint = point;
                                }
                                state.indexedVertices++;
                            }
                        }
                    }
                }
            }
            Need(state.geometryMeasured && state.indexedVertices > 0 && Finite(localBounds.size) &&
                localBounds.size.x > 0f && localBounds.size.y > 0f && localBounds.size.z > 0f,
                "Missing/degenerate wheel geometry evidence: " + wheel.name);
            state.geometryCenterWorld = worldBounds.center;
            state.geometryCenterLocal = localBounds.center; state.geometrySizeLocal = localBounds.size;
            state.geometryCenterPoseError = Vector3.Distance(worldBounds.center, pose);
            state.tyreWorldMinY = state.tyreLowestWorldPoint.y;
            state.nativeGroundHit = wheel.GetGroundHit(out WheelHit nativeHit);
            if (state.nativeGroundHit)
            {
                state.nativeGroundPoint = nativeHit.point; state.nativeGroundNormal = nativeHit.normal;
                state.nativeGroundForce = nativeHit.force;
                state.nativePoseGroundGap = Vector3.Dot(pose - nativeHit.point, state.suspensionAxisWorld) - state.radiusWorld;
                Need(Finite(nativeHit.point) && Finite(nativeHit.normal) && Finite(nativeHit.force) && Finite(state.nativePoseGroundGap),
                    "Non-finite native wheel contact evidence: " + wheel.name);
            }
            Collider receiver = floor == null ? null : floor.GetComponent<Collider>();
            Need(receiver != null, "Studio floor receiver missing for car wheel evidence");
            var ray = new Ray(state.tyreLowestWorldPoint + Vector3.up * .5f, Vector3.down);
            state.geometryGroundHit = receiver.Raycast(ray, out RaycastHit ground, 5f);
            if (state.geometryGroundHit)
            {
                state.geometryGroundPoint = ground.point; state.geometryGroundNormal = ground.normal;
                state.geometryGroundGap = state.tyreWorldMinY - ground.point.y;
                Need(Finite(ground.point) && Finite(ground.normal) && Finite(state.geometryGroundGap),
                    "Non-finite geometric wheel contact evidence: " + wheel.name);
            }
            // Signed gaps and pose deltas are observations, never success thresholds.
            return state;
        }

        static void MeasureCarWheelFits(AarisVehicleMotor motor, Subject s, bool afterSettle)
        {
            var wheels = (WheelCollider[])Get(motor, "wheels");
            var visuals = (Transform[])Get(motor, "visualWheels");
            var offsets = (Vector3[])Get(motor, "visualWheelCenterOffsets");
            var rotations = (Quaternion[])Get(motor, "visualWheelRotationOffsets");
            var authored = (Bounds[])Get(motor, "embeddedWheelBounds");
            Need(wheels.Length == 4 && visuals.Length == 4 && offsets.Length == 4 && rotations.Length == 4 && authored.Length == 4,
                "Unexpected production wheel evidence layout");
            Need(!afterSettle || s.carWheelFit.Count == wheels.Length, "Before-settle wheel evidence missing");
            for (int i = 0; i < wheels.Length; i++)
            {
                Need(wheels[i] != null && visuals[i] != null && Finite(offsets[i]), "Incomplete production wheel evidence");
                if (!afterSettle)
                {
                    // AttachEmbeddedWheelModels retains these original bounds after detaching/synchronizing.
                    // Separate-wheel sources do not provide them; never relabel an unsettled pose as authored geometry.
                    bool measured = Finite(authored[i].center) && Finite(authored[i].size) &&
                        authored[i].size.x > 0f && authored[i].size.y > 0f && authored[i].size.z > 0f;
                    var fit = new CarWheelFit { index = i, wheel = wheels[i].name, visual = visuals[i].name,
                        authoredGeometryMeasured = measured,
                        authoredGeometrySource = measured ? "Retained pre-detach embeddedWheelBounds in chassis space" : "Unavailable for separate-wheel attachment; collider mount is recorded independently",
                        visualCenterOffset = offsets[i], visualRotationOffset = rotations[i] };
                    if (measured) { fit.authoredGeometryCenterLocal = authored[i].center; fit.authoredGeometrySizeLocal = authored[i].size; }
                    fit.beforeSettle = MeasureCarWheelState(motor, wheels[i], visuals[i], offsets[i]);
                    s.carWheelFit.Add(fit);
                }
                else s.carWheelFit[i].afterSettle = MeasureCarWheelState(motor, wheels[i], visuals[i], offsets[i]);
            }
        }

        static void InspectBikeTyreGround(GameObject root, Subject s)
        {
            // Read the rendered imported tyre surface, not a rotated renderer AABB
            // or the generator's nominal support points. Do not move any object.
            var front = new BikeTyreGround { wheel = "front" };
            var rear = new BikeTyreGround { wheel = "rear" };
            s.bikeTyreGround.Add(front); s.bikeTyreGround.Add(rear);
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                var renderer = filter.GetComponent<MeshRenderer>();
                if (!Visible(renderer)) continue;
                Mesh mesh = filter.sharedMesh; if (mesh == null) continue;
                Material[] slots = renderer.sharedMaterials;
                for (int slot = 0; slot < slots.Length && slot < mesh.subMeshCount; slot++)
                {
                    if (slots[slot] == null || !string.Equals(slots[slot].name,
                        "Aaris Road Bike 1", StringComparison.Ordinal)) continue;
                    // Editor snapshots read GPU-only imported meshes without changing
                    // importer readability or retaining a player-side CPU mesh copy.
                    using (Mesh.MeshDataArray snapshot = MeshUtility.AcquireReadOnlyMeshData(mesh))
                    {
                        Mesh.MeshData data = snapshot[0];
                        using (var vertices = new NativeArray<Vector3>(data.vertexCount, Allocator.Temp))
                        using (var indices = new NativeArray<int>(data.GetSubMesh(slot).indexCount, Allocator.Temp))
                        {
                            data.GetVertices(vertices); data.GetIndices(indices, slot, true);
                            var seen = new HashSet<int>();
                            foreach (int index in indices)
                            {
                                // Count each referenced vertex once, independent of triangle sharing.
                                if (!seen.Add(index)) continue;
                                Need(index >= 0 && index < vertices.Length, "Invalid imported tyre index");
                                Vector3 point = filter.transform.TransformPoint(vertices[index]);
                                BikeTyreGround item = root.transform.InverseTransformPoint(point).z >= 0f ? front : rear;
                                item.indexedVertices++;
                                if (!item.measured || point.y < item.tyreWorldMinY)
                                { item.tyreWorldMinY = point.y; item.tyreLowestWorldPoint = point; }
                                item.measured = true;
                            }
                        }
                    }
                }
            }
            Collider receiver = floor == null ? null : floor.GetComponent<Collider>();
            foreach (BikeTyreGround item in s.bikeTyreGround)
            {
                if (!item.measured)
                { if (string.IsNullOrEmpty(item.detail)) item.detail = "No visible indexed tyre vertices matched the production material."; continue; }
                if (receiver == null) { item.detail = "Studio floor collider unavailable."; continue; }
                // Query this receiver directly: the motorcycle BoxCollider cannot
                // intercept the ray or masquerade as the supporting road surface.
                var ray = new Ray(item.tyreLowestWorldPoint + Vector3.up * .25f, Vector3.down);
                item.groundHit = receiver.Raycast(ray, out RaycastHit hit, 1f);
                if (!item.groundHit) { item.detail = "No studio-floor hit within the one-metre downward diagnostic ray."; continue; }
                item.groundPoint = hit.point; item.groundNormal = hit.normal;
                item.groundRayDistance = hit.distance;
                item.groundDistance = item.tyreWorldMinY - hit.point.y;
                // Positive means an actual geometric gap; negative means penetration.
                // Report it without changing the photograph or treating it as a pass/fail gate.
            }
        }
        static void SetupNativeRoad()
        {
            const string scenePath = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
            ReportProgress("open-island-scene", true);
            Scene scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            ReportProgress("island-scene-loaded", true);
            saved = new SavedSettings();
            Need(scene.isLoaded && RenderSettings.sun != null && RenderSettings.skybox != null,
                "The saved island scene and its daylight are required");
            floor = GameObject.Find("Airfield_240m_Runway");
            Need(floor != null && floor.scene == scene, "Saved island runway is missing");
            var surface = floor.GetComponent<MeshRenderer>();
            var mesh = floor.GetComponent<MeshFilter>().sharedMesh;
            floorMaterial = surface.sharedMaterial;
            // The saved runway is a visual road mesh. Match the photo-stage
            // receiver to its triangles in memory, without saving the scene.
            if (!floor.TryGetComponent(out Collider receiver))
            {
                stagedRoadCollider = floor.AddComponent<MeshCollider>();
                stagedRoadCollider.sharedMesh = mesh;
                receiver = stagedRoadCollider;
            }
            Physics.SyncTransforms();
            Bounds bounds = surface.bounds;
            Vector3 above = new Vector3(bounds.center.x, bounds.max.y + 5f, bounds.center.z);
            Vector3 shoulder = (bounds.size.x > bounds.size.z ? Vector3.forward : Vector3.right) * 4f;
            float distance = bounds.size.y + 10f;
            if (!receiver.Raycast(new Ray(above + shoulder, Vector3.down), out RaycastHit hit, distance))
                Need(receiver.Raycast(new Ray(above, Vector3.down), out hit, distance),
                    "No runway receiver at the photo position");
            Need(hit.normal.y > .98f, "No flat runway receiver at the photo position");
            stageOrigin = hit.point;
            evidence.roadPosition = stageOrigin;
            evidence.nativeScene = scene.path;
            evidence.scope += " Saved island daylight, sky and runway; a temporary receiver matches the runway mesh.";
            if (!heroPair) HideSceneryForRoadComparison(scene, surface);
        }
        static void HideSceneryForRoadComparison(Scene scene, Renderer runway)
        {
            // Keep the authored light and pavement for repeatable all-angle
            // comparison, and reserve the full island draw for the hero pair.
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (Renderer item in root.GetComponentsInChildren<Renderer>())
                {
                    if (item == runway || item.forceRenderingOff) continue;
                    hiddenScenery.Add(item);
                    item.forceRenderingOff = true;
                }
                foreach (Terrain terrain in root.GetComponentsInChildren<Terrain>())
                {
                    hiddenTerrains.Add((terrain, terrain.drawHeightmap, terrain.drawTreesAndFoliage));
                    terrain.drawHeightmap = false;
                    terrain.drawTreesAndFoliage = false;
                }
            }
            evidence.scope += " Island scenery hidden for fleet comparisons; light and runway are unchanged.";
        }
        static void RestoreScenery()
        {
            foreach (Renderer item in hiddenScenery) if (item != null) item.forceRenderingOff = false;
            foreach (var item in hiddenTerrains)
            {
                if (item.terrain == null) continue;
                item.terrain.drawHeightmap = item.heightmap;
                item.terrain.drawTreesAndFoliage = item.foliage;
            }
            hiddenScenery.Clear();
            hiddenTerrains.Clear();
        }
        static void SetupStudio()
        {
            if (!nativeRoad) SetupStudioLightingAndFloor();
            camera = new GameObject("Fleet QA native camera").AddComponent<Camera>();
            camera.enabled = false;
            camera.clearFlags = nativeRoad ? CameraClearFlags.Skybox : CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(.36f, .43f, .51f);
            camera.allowHDR = false;
            camera.nearClipPlane = .025f;
            camera.farClipPlane = nativeRoad ? 180f : 100f;
            camera.fieldOfView = 38f; camera.aspect = Width / (float)Height;
            if (nativeRoad) camera.transform.position = stageOrigin + Vector3.up * 1.1f;
            var urp = camera.GetUniversalAdditionalCameraData(); urp.renderPostProcessing = false;
            urp.antialiasing = AntialiasingMode.None; urp.requiresDepthTexture = false; urp.requiresColorTexture = false;
            // Android Auto depth priming is disabled by URP. The Linux offscreen
            // camera must not enter its desktop-only depth prepass/equal-test path.
            ReportProgress("initialize-camera-renderer", true);
            InitializeCameraRenderer();
            PrepareCaptureRenderer();
            evidence.scope += " Desktop depth priming disabled on the temporary renderer instance; asset settings are unchanged.";
        }
        static void InitializeCameraRenderer()
        {
            // Force SRP creation without drawing the open world to the desktop.
            var target = RenderTexture.GetTemporary(32, 32, 24, RenderTextureFormat.ARGB32);
            int mask = camera.cullingMask;
            CameraClearFlags clearFlags = camera.clearFlags;
            try
            {
                camera.cullingMask = 0;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.targetTexture = target;
                camera.Render();
            }
            finally
            {
                camera.targetTexture = null;
                camera.clearFlags = clearFlags;
                camera.cullingMask = mask;
                RenderTexture.ReleaseTemporary(target);
            }
        }
        static void SetupStudioLightingAndFloor()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            RenderSettings.skybox = null; RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(.65f, .70f, .77f);
            RenderSettings.ambientEquatorColor = new Color(.39f, .43f, .46f);
            RenderSettings.ambientGroundColor = new Color(.23f, .24f, .23f);
            RenderSettings.ambientIntensity = 1f; RenderSettings.fog = false;
            Light sun = new GameObject("Fleet QA fixed daylight").AddComponent<Light>();
            sun.type = LightType.Directional; sun.intensity = 1.25f;
            sun.color = new Color(1f, .96f, .87f); sun.shadows = LightShadows.Soft;
            sun.transform.rotation = Quaternion.Euler(47f, -35f, 0f); RenderSettings.sun = sun;
            floor = GameObject.CreatePrimitive(PrimitiveType.Plane); floor.name = "Fleet QA road receiver";
            floor.transform.localScale = Vector3.one * 4f;
            floorMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            floorMaterial.SetColor("_BaseColor", new Color(.27f, .30f, .27f));
            floorMaterial.SetFloat("_Smoothness", .16f); floor.GetComponent<Renderer>().sharedMaterial = floorMaterial;
        }
        static GameObject BuildCar(AarisVehicleWorld world, Subject s)
        {
            Array types = (Array)Get(world, "vehicleTypes"); int index = -1;
            for (int i = 0; i < types.Length; i++) if ((string)Get(types.GetValue(i), "id") == s.id) { index = i; break; }
            Need(index >= 0, "Catalogue missing " + s.id); object type = types.GetValue(index);
            s.requestedResource = (string)Get(type, "authoredModelResource");
            Need(!string.IsNullOrEmpty(s.requestedResource), "No authored resource for " + s.id);
            GameObject source = Resources.Load<GameObject>(s.requestedResource);
            Need(source != null, "Authored resource missing: " + s.requestedResource);
            Call(world, "CommitAuthoredBody", index, source, null);
            ((bool[])Get(world, "authoredBodyResolved"))[index] = true;
            GameObject actual = ((GameObject[])Get(world, "prefabs"))[index];
            s.actualBodyAsset = AssetDatabase.GetAssetPath(actual);
            s.actualWheelAsset = AssetDatabase.GetAssetPath(((GameObject[])Get(world, "wheelPrefabs"))[index]);
            s.usedFallback = actual != source;
            Need(!s.usedFallback, "Factory retained fallback; authored body/wheel contract failed: " + s.id);
            object record = Activator.CreateInstance(Record, true);
            Set(record, "point", NewPoint(s.pointId)); Set(record, "type", type);
            Vector3 spawn = stageOrigin + Vector3.up * .72f;
            Set(record, "rotation", Quaternion.identity); Set(record, "position", spawn);
            s.factoryBuilt = (bool)Call(world, "Build", record, spawn);
            // Capture the post-Build source too: Build may reject an import and select a verified fallback.
            actual = ((GameObject[])Get(world, "prefabs"))[index]; s.usedFallback |= actual != source;
            s.actualBodyAsset = AssetDatabase.GetAssetPath(actual);
            s.actualWheelAsset = AssetDatabase.GetAssetPath(((GameObject[])Get(world, "wheelPrefabs"))[index]);
            Need(s.factoryBuilt && !s.usedFallback, "Production Build rejected " + s.id + "; fallback=" + s.usedFallback);
            var motor = (AarisVehicleMotor)Get(record, "visible"); Need(motor != null, "Factory produced no motor");
            WheelCollider[] wheels = motor.GetComponentsInChildren<WheelCollider>(); s.wheelColliders = wheels.Length;
            Need(wheels.Length == 4, "Factory did not attach exactly four real WheelColliders");
            // A newly built WheelCollider rig has no valid settled native pose until physics advances.
            Physics.SyncTransforms(); var physics = motor.gameObject.scene.GetPhysicsScene();
            MeasureCarWheelFits(motor, s, false);
            for (int frame = 0; frame < 160; frame++) { Call(motor, "FixedUpdate"); physics.Simulate(.02f); }
            Call(motor, "SyncVisibleWheels"); Physics.SyncTransforms();
            MeasureCarWheelFits(motor, s, true);
            foreach (var wheel in wheels) if (wheel.GetGroundHit(out WheelHit hit)) s.groundedWheels++;
            s.groundedFourWheels = s.groundedWheels == 4;
            if (!s.groundedFourWheels) evidence.errors.Add(s.id + " settled wheel contacts=" + s.groundedWheels + "/4");
            if (manualContacts)
            {
                Need(stagedContacts == null, "Previous manual contact renderer was not disposed");
                stagedContacts = new EditorContactPreview(motor, (Bounds)Get(record, "builtBounds"), s);
            }
            return motor.gameObject;
        }
        static GameObject BuildBike(AarisRoadsideBikeScenery factory, Subject s)
        {
            s.requestedResource = "AarisVehicles/Authored/AarisRoadBike";
            GameObject source = Resources.Load<GameObject>(s.requestedResource); Need(source != null, "Bike source missing");
            s.actualBodyAsset = AssetDatabase.GetAssetPath(source); Set(factory, "bikeSource", source);
            Set(factory, "bikeFarSource", Resources.Load<GameObject>("AarisVehicles/Authored/AarisRoadBike_LOD1"));
            Call(factory, "SetupMaterials"); var root = (GameObject)Call(factory, "CreateBike", NewPoint(s.pointId), stageOrigin);
            s.factoryBuilt = root != null; Need(s.factoryBuilt, "Production CreateBike failed");
            Physics.SyncTransforms(); return root;
        }
        static Vector3 LampTarget(GameObject root, string field, Bounds b, bool front)
        {
            var motor = root.GetComponent<AarisVehicleMotor>();
            Renderer r = motor == null ? null : Get(motor, field) as Renderer;
            if (r != null) { Bounds lamp = r.bounds; return lamp.center + Vector3.left * lamp.extents.x * .67f; }
            return b.center + new Vector3(-b.size.x * .16f, b.size.y * .03f, b.size.z * (front ? .42f : -.42f));
        }
        static void WriteView(GameObject root, Subject s, int view)
        {
            Bounds b = BoundsOf(root); float size = Mathf.Max(b.size.x, b.size.z);
            if (heroPair) { WriteHero(root, s, b); return; }
            if (view >= BaseViewCount)
            {
                string name = ViewName(s, view);
                if (name == "player-scale") { WritePlayerScale(root, s, b); return; }
                if (name == "hero") { WriteHero(root, s, b); return; }
                if (name == "engine")
                {
                    WriteShot(root, s, name, stageOrigin + new Vector3(0f, .59f, -.15f),
                        new Vector3(-1f, .13f, .20f), 1.55f);
                    return;
                }
                WriteActiveLamps(root, s, Array.IndexOf(ActiveViewNames, name));
                return;
            }
            if (nativeRoad) view = RoadViews[view];
            switch (view)
            {
                case 0: WriteShot(root, s, "front", b.center, new Vector3(-1, .56f, 1.55f), size * 1.5f); return;
                case 1: WriteShot(root, s, "rear", b.center, new Vector3(1, .48f, -1.55f), size * 1.5f); return;
                case 2: WriteShot(root, s, "side", b.center, new Vector3(-1, .18f, .025f), size * 1.45f); return;
                case 3: WriteShot(root, s, "low", b.center - Vector3.up * b.size.y * .19f, new Vector3(-1, .02f, 1.65f), size * 1.5f, true); return;
                case 4: WriteShot(root, s, "paint", b.center + new Vector3(0, b.size.y * .14f, b.size.z * .23f), new Vector3(-.72f, .75f, 1), size * .48f); return;
            }
            // The current bike has no windscreen; its lens is the actual glass-like surface.
            Vector3 glassAim = s.id == "Bike" ? LampTarget(root, "frontLamps", b, true) : b.center + new Vector3(0, b.size.y * .24f, b.size.z * .06f);
            if (view == 5) { WriteShot(root, s, "glass", glassAim, new Vector3(-1, .35f, 1.1f), size * .48f); return; }
            var motor = root.GetComponent<AarisVehicleMotor>(); Transform wheel = motor == null ? null : ((Transform[])Get(motor, "visualWheels"))[0];
            Vector3 wheelAim = wheel == null ? b.center + new Vector3(-b.extents.x * .18f, -b.size.y * .27f, b.size.z * .32f) : BoundsOf(wheel.gameObject).center;
            if (view == 6) { WriteShot(root, s, "wheel", wheelAim, new Vector3(-1, .13f, .18f), s.id == "Bike" ? 1.1f : 1.4f); return; }
            if (view == 7) { WriteShot(root, s, "headlight", LampTarget(root, "frontLamps", b, true), new Vector3(-.4f, .12f, 1), s.id == "Bike" ? 1.1f : 1.5f); return; }
            Need(view == 8, "Invalid view index");
            WriteShot(root, s, "taillight", LampTarget(root, "rearLamps", b, false), new Vector3(-.4f, .12f, -1), s.id == "Bike" ? 1.1f : 1.5f);
        }
        static void WriteHero(GameObject root, Subject s, Bounds b)
        {
            Need(scalePlayer == null || !scalePlayer.gameObject.activeInHierarchy,
                "Hero capture requires the vehicle without the player reference");
            float previousFieldOfView = camera.fieldOfView;
            bool previousOrthographic = camera.orthographic;
            try
            {
                camera.orthographic = false; camera.fieldOfView = 32f;
                bool motorcycle = s.id == "Bike";
                Vector3 target = b.center;
                Vector3 azimuth = (motorcycle ? new Vector3(-1.40f, 0f, 1.25f) : new Vector3(-1f, 0f, 1.55f)).normalized;
                Vector3 eye = default;
                float distance = Mathf.Max(b.size.x, b.size.z);
                bool framed = false;
                // Fixed road-level eye and light; fit all eight full-car bounds
                // corners inside 8% horizontal / 10% vertical image margins.
                for (int attempt = 0; attempt < 24 && !framed; attempt++)
                {
                    eye = target + azimuth * distance; eye.y = stageOrigin.y + (motorcycle ? .95f : 1.10f);
                    camera.transform.position = eye; camera.transform.LookAt(target);
                    framed = true;
                    for (int corner = 0; corner < 8; corner++)
                    {
                        Vector3 point = new Vector3((corner & 1) == 0 ? b.min.x : b.max.x,
                            (corner & 2) == 0 ? b.min.y : b.max.y, (corner & 4) == 0 ? b.min.z : b.max.z);
                        Vector3 viewport = camera.WorldToViewportPoint(point);
                        if (viewport.z <= camera.nearClipPlane || viewport.x < .08f || viewport.x > .92f ||
                            viewport.y < .10f || viewport.y > .90f) { framed = false; break; }
                    }
                    if (!framed) distance *= 1.06f;
                }
                Need(framed, "Could not frame the complete hero vehicle: " + s.id);
                Vector3 offset = eye - target;
                WriteShot(root, s, "hero", target, offset, offset.magnitude);
            }
            finally { camera.fieldOfView = previousFieldOfView; camera.orthographic = previousOrthographic; }
        }
        static void BuildPlayerScaleReference()
        {
            scalePlayer = new GameObject("Aaris player size reference").AddComponent<AarisCharacterVisual>();
            const string primary = "AarisCharacters/Primary/TacticalSoldier/TacticalSoldier";
            var source = Resources.Load<GameObject>(primary);
            Need(source != null, "Production reference player source is unavailable");
            var rig = Object.Instantiate(source, scalePlayer.transform, false);
            var animator = rig.GetComponentInChildren<Animator>(true);
            Need(animator != null, "Production player animator is unavailable");
            animator.avatar = Resources.Load<Avatar>("AarisCharacters/Primary/TacticalSoldier/AarisHeroAvatar");
            Set(scalePlayer, "visual", rig);
            Set(scalePlayer, "animator", animator);
            Call(scalePlayer, "DisablePrimaryImportHelpers", primary);
            Need((bool)Call(scalePlayer, "FitVisualToController", primary)
                && (bool)Call(scalePlayer, "ConfigureDrawableSkin", primary),
                "Production player visual fit is unavailable");
            var posed = new Mesh();
            try
            {
                var bounds = new Bounds();
                bool found = false;
                foreach (var skin in rig.GetComponentsInChildren<SkinnedMeshRenderer>())
                {
                    if (!Visible(skin) || skin.sharedMesh == null) continue;
                    skin.BakeMesh(posed);
                    foreach (Vector3 p in posed.vertices)
                    {
                        Vector3 world = skin.transform.TransformPoint(p);
                        if (!found) { bounds = new Bounds(world, Vector3.zero); found = true; }
                        else bounds.Encapsulate(world);
                    }
                }
                Need(found && bounds.size.y > .75f && bounds.size.y < 2.4f,
                    "Authored standing player mesh height outside metric range: " + bounds.size.y);
                evidence.playerReferenceSourceHeightMetres = bounds.size.y;
                // Keep the real production mesh and use its configured standing
                // height as the comparison reference independently of animation.
                float height = (float)typeof(AarisCharacterVisual)
                    .GetField("TargetHeightMetres", All).GetRawConstantValue();
                float factor = height / bounds.size.y;
                scalePlayer.transform.localScale = Vector3.one * factor;
                evidence.playerHeightMetres = bounds.size.y * factor;
                scalePlayerAnchor = -new Vector3(bounds.center.x, bounds.min.y, bounds.center.z) * factor;
            }
            finally { Object.DestroyImmediate(posed); }
            scalePlayer.gameObject.SetActive(false);
        }
        static void WritePlayerScale(GameObject root, Subject s, Bounds b)
        {
            float playerZ = b.max.z + .63f;
            scalePlayer.transform.position = scalePlayerAnchor + new Vector3(b.center.x, stageOrigin.y, playerZ);
            scalePlayer.gameObject.SetActive(true);
            float height = Mathf.Max(evidence.playerHeightMetres, b.max.y - stageOrigin.y);
            var aim = new Vector3(b.center.x, stageOrigin.y + height * .50f, (b.min.z + playerZ + .39f) * .50f);
            camera.orthographic = true;
            camera.orthographicSize = Mathf.Max(height * .58f, (playerZ + .39f - b.min.z) * .58f / camera.aspect);
            try { WriteShot(root, s, "player-scale", aim, new Vector3(-1f, .14f, 0f), 9f); }
            finally { camera.orthographic = false; scalePlayer.gameObject.SetActive(false); }
        }
        static void DestroyPlayerScaleReference()
        {
            if (scalePlayer == null) return;
            foreach (string field in new[] { "upperBodyMask", "runtimeSkin" })
            {
                if (Get(scalePlayer, field) is Object owned && owned != null)
                { Set(scalePlayer, field, null); Object.DestroyImmediate(owned); }
            }
            var materials = (IDictionary)Get(scalePlayer, "realisticSkinMaterials");
            foreach (Object material in materials.Values) if (material != null) Object.DestroyImmediate(material);
            materials.Clear();
            Object.DestroyImmediate(scalePlayer.gameObject);
            scalePlayer = null;
        }
        static void WriteActiveLamps(GameObject root, Subject s, int view)
        {
            Need(activeLampLayout && s.id != "Bike" && view >= 0 && view < ActiveViewNames.Length, "Invalid active-lamp diagnostic");
            var motor = root.GetComponent<AarisVehicleMotor>(); Need(motor != null, "Active lens layout requires the production car motor");
            // Frame against the parked body before activating any extra lens geometry.
            Bounds b = BoundsOf(root); float size = Mathf.Max(b.size.x, b.size.z);
            string field = view == 0 ? "frontLamps" : view == 1 ? "rearLamps" : "reversingLamps";
            var renderer = Get(motor, field) as Renderer;
            Need(renderer != null && renderer.gameObject.activeInHierarchy, "Missing active lamp group: " + field);
            Material material = view == 0 ? Get(motor, "headlampOn") as Material :
                view == 1 ? Get(motor, "brakeLamp") as Material : renderer.sharedMaterial;
            Need(material != null && material.shader != null && material.shader.isSupported, "Unsupported active lamp material: " + field);
            if (view < 2 && s.id == "GT")
            { WriteAuthoredHeadlamps(root, s, motor, renderer, material, b, size, view); return; }
            Material[] originalMaterials = renderer.sharedMaterials;
            bool originalEnabled = renderer.enabled, originalForcedOff = renderer.forceRenderingOff;
            string previousDiagnostic = diagnosticMaterial;
            try
            {
                // Cosmetic layout only. Do not enter a car, create a Light, change
                // driver/brake/reverse inputs, simulate motion or alter the root.
                diagnosticMaterial = material.name + " | " + material.shader.name;
                renderer.sharedMaterial = material; renderer.enabled = true; renderer.forceRenderingOff = false;
                WriteShot(root, s, ActiveViewNames[view], b.center,
                    new Vector3(0f, .12f, view == 0 ? 1f : -1f), size * 1.25f);
            }
            finally
            {
                diagnosticMaterial = previousDiagnostic;
                if (renderer != null)
                {
                    renderer.sharedMaterials = originalMaterials;
                    renderer.enabled = originalEnabled; renderer.forceRenderingOff = originalForcedOff;
                }
            }
        }
        static void CheckPaintOverrides(Renderer renderer, Material[] layout, Vector4[] colors, bool[] empty)
        {
            var block = new MaterialPropertyBlock();
            for (int i = 0; i < layout.Length; i++)
            {
                if (layout[i] == null || !layout[i].HasProperty("_AarisPaintColor")) continue;
                renderer.GetPropertyBlock(block, i);
                Need(block.isEmpty == empty[i] && block.GetVector("_AarisPaintColor").Equals(colors[i]),
                    "Authored headlamp material swap changed indexed paint override at slot " + i);
            }
        }
        static void WriteAuthoredHeadlamps(GameObject root, Subject s, AarisVehicleMotor motor,
            Renderer generic, Material active, Bounds bounds, float size, int view)
        {
            bool braking = view == 1;
            var authored = Get(motor, "authoredHeadlampRenderer") as Renderer;
            var cached = Get(motor, "authoredHeadlampMaterials") as Material[];
            var originalLens = Get(motor, braking ? "authoredBrakeLampOriginal" : "authoredHeadlampOriginal") as Material;
            int slot = (int)Get(motor, braking ? "authoredBrakeLampSlot" : "authoredHeadlampSlot");
            string expectedLens = braking ? "AarisRoadGT_RedLens" : "AarisRoadGT_ClearLens";
            Need(Visible(authored) && authored != generic && originalLens != null &&
                originalLens.name == expectedLens && cached != null &&
                slot >= 0 && slot < cached.Length, "GT active optics require the verified authored lens binding");
            Material[] originalCached = (Material[])cached.Clone(), originalActual = authored.sharedMaterials;
            Material[] originalGeneric = generic.sharedMaterials;
            Need(originalActual.Length == cached.Length, "GT authored headlamp slot layout mismatch");
            bool authoredEnabled = authored.enabled, authoredForcedOff = authored.forceRenderingOff;
            bool genericEnabled = generic.enabled, genericForcedOff = generic.forceRenderingOff;
            var paintColors = new Vector4[originalActual.Length];
            var paintEmpty = new bool[originalActual.Length];
            var block = new MaterialPropertyBlock();
            for (int i = 0; i < originalActual.Length; i++)
            {
                if (originalActual[i] == null || !originalActual[i].HasProperty("_AarisPaintColor")) continue;
                authored.GetPropertyBlock(block, i);
                paintColors[i] = block.GetVector("_AarisPaintColor"); paintEmpty[i] = block.isEmpty;
            }
            string previousMaterial = diagnosticMaterial, previousSurface = diagnosticSurface;
            try
            {
                // Exercise the actual production slot swap, retaining the original
                // curved mesh. This is forced cosmetic layout, not driving state.
                if (braking) Call(motor, "SetBrakeLampSurface", true);
                else Call(motor, "SetHeadlampSurface", true);
                Material[] actual = authored.sharedMaterials;
                Need(actual.Length == originalActual.Length && actual[slot] == active &&
                    cached[slot] == active && !generic.enabled, "GT active light did not select the authored lens surface");
                for (int i = 0; i < actual.Length; i++)
                    if (i != slot) Need(actual[i] == originalActual[i], "GT headlamp swap changed another material slot");
                CheckPaintOverrides(authored, originalActual, paintColors, paintEmpty);
                diagnosticMaterial = active.name + " | " + active.shader.name;
                diagnosticSurface = "Authored renderer " + authored.name + ", slot " + slot +
                    ", source " + expectedLens + "; indexed paint overrides preserved";
                WriteShot(root, s, ActiveViewNames[view], bounds.center, new Vector3(0f, .12f, braking ? -1f : 1f), size * 1.25f);
                if (braking)
                {
                    int frontSlot = (int)Get(motor, "authoredHeadlampSlot");
                    Material activeFront = Get(motor, "headlampOn") as Material;
                    Call(motor, "SetHeadlampSurface", true);
                    Material[] both = authored.sharedMaterials;
                    Need(both[slot] == active && both[frontSlot] == activeFront,
                        "GT front and brake lenses must remain active together");
                    Call(motor, "SetHeadlampSurface", false);
                    Need(authored.sharedMaterials[slot] == active &&
                        authored.sharedMaterials[frontSlot] == originalActual[frontSlot],
                        "GT headlamp restoration changed the active brake lens");
                    Call(motor, "SetBrakeLampSurface", false);
                    Need(authored.sharedMaterials[slot] == originalLens,
                        "GT brake restoration failed to select the parked lens");
                }
            }
            finally
            {
                diagnosticMaterial = previousMaterial; diagnosticSurface = previousSurface;
                Array.Copy(originalCached, cached, originalCached.Length);
                try
                {
                    if (authored != null)
                    {
                        authored.sharedMaterials = originalActual;
                        authored.enabled = authoredEnabled; authored.forceRenderingOff = authoredForcedOff;
                        CheckPaintOverrides(authored, originalActual, paintColors, paintEmpty);
                    }
                }
                finally
                {
                    if (generic != null)
                    {
                        generic.sharedMaterials = originalGeneric;
                        generic.enabled = genericEnabled; generic.forceRenderingOff = genericForcedOff;
                    }
                }
            }
        }
        static CaptureState InspectCaptureState(GameObject root)
        {
            Renderer receiver = floor.GetComponent<Renderer>();
            var planes = GeometryUtility.CalculateFrustumPlanes(camera);
            ScriptableRenderer live = camera.GetUniversalAdditionalCameraData().scriptableRenderer;
            var state = new CaptureState
            {
                cameraCullingMask = camera.cullingMask, cameraScene = camera.gameObject.scene.handle,
                activeScene = SceneManager.GetActiveScene().handle, subjectScene = root.scene.handle,
                floorScene = floor.scene.handle, floorLayer = floor.layer,
                floorLayerInCameraMask = (camera.cullingMask & (1 << floor.layer)) != 0,
                floorBoundsInFrustum = GeometryUtility.TestPlanesAABB(planes, receiver.bounds),
                subjectBoundsInFrustum = GeometryUtility.TestPlanesAABB(planes, BoundsOf(root)),
                floorActive = floor.activeInHierarchy, floorEnabled = receiver.enabled,
                floorForcedOff = receiver.forceRenderingOff, floorRenderingLayerMask = receiver.renderingLayerMask,
                floorShader = floorMaterial.shader == null ? "missing" : floorMaterial.shader.name,
                floorShaderSupported = floorMaterial.shader != null && floorMaterial.shader.isSupported,
                floorRenderQueue = floorMaterial.renderQueue,
                liveRenderer = live == null ? "missing" : live.GetType().FullName,
                sameStudioRenderer = ReferenceEquals(live, studioRenderer),
                depthPriming = live is UniversalRenderer universal ? universal.depthPrimingMode.ToString() : "not UniversalRenderer"
            };
            state.cullingParametersAvailable = camera.TryGetCullingParameters(out var culling);
            if (state.cullingParametersAvailable)
            {
                state.effectiveCullingMask = culling.cullingMask;
                state.cullingOptions = culling.cullingOptions.ToString();
            }
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!Visible(renderer)) continue;
                state.visibleSubjectRenderers++;
                if ((camera.cullingMask & (1 << renderer.gameObject.layer)) != 0)
                    state.cameraLayerIncludedSubjectRenderers++;
            }
            return state;
        }
        static void PrepareCaptureRenderer()
        {
            var active = camera.GetUniversalAdditionalCameraData().scriptableRenderer as UniversalRenderer;
            Need(active != null, "A Universal forward renderer is required");
            if (!ReferenceEquals(active, studioRenderer))
            {
                // Asset import and scene loading can recreate the renderer between Editor updates.
                if (studioRenderer != null) studioRenderer.depthPrimingMode = previousDepthPriming;
                studioRenderer = active;
                previousDepthPriming = active.depthPrimingMode;
            }
            active.depthPrimingMode = DepthPrimingMode.Disabled;
        }
        static void RenderStudio(RenderTexture destination)
        {
            PrepareCaptureRenderer();
            // URP's synchronous off-loop request completes before CPU readback.
            // Keep the same camera, render target, lighting and production materials.
            var request = new UniversalRenderPipeline.SingleCameraRequest { destination = destination };
            Need(RenderPipeline.SupportsRenderRequest(camera, request), "URP single-camera render requests are unavailable");
            RenderPipeline.SubmitRenderRequest(camera, request);
        }
        static void WriteShot(GameObject root, Subject s, string view, Vector3 target, Vector3 direction, float distance, bool low = false)
        {
            camera.transform.position = target + direction.normalized * distance;
            if (low) camera.transform.position = new Vector3(camera.transform.position.x, stageOrigin.y + .16f, camera.transform.position.z);
            camera.transform.LookAt(target); var shot = new Shot { view = view, file = s.id.ToLowerInvariant() + "_" + view + ".png", eye = camera.transform.position, target = target,
                fieldOfView = camera.fieldOfView,
                forcedActiveLensLayout = diagnosticMaterial != null, forcedLampMaterial = diagnosticMaterial, forcedLampSurface = diagnosticSurface };
            var rt = RenderTexture.GetTemporary(Width, Height, 24, RenderTextureFormat.ARGB32);
            shot.width = rt.width; shot.height = rt.height; shot.renderTargetSamples = rt.antiAliasing;
            RenderTexture old = RenderTexture.active; var output = new Texture2D(Width, Height, TextureFormat.RGB24, false);
            RenderTexture previousTarget = camera.targetTexture;
            int previousCullingMask = camera.cullingMask; bool previousEnabled = camera.enabled;
            bool contactProof = stagedContacts != null && view == "wheel";
            Color32[] contactControl = null;
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            var wasForcedOff = new bool[renderers.Length];
            for (int i = 0; i < renderers.Length; i++) wasForcedOff[i] = renderers[i].forceRenderingOff;
            try
            {
                camera.targetTexture = rt;
                PrepareCaptureRenderer();
                if (stagedContacts != null) camera.cullingMask = previousCullingMask | (1 << EditorContactPreview.Layer);
                shot.capture = InspectCaptureState(root);
                Debug.Log("AARIS_FLEET_CAPTURE_STATE " + s.id + "/" + view + " " + JsonUtility.ToJson(shot.capture));
                if (stagedContacts != null)
                {
                    shot.contact = stagedContacts.Submit(camera);
                    camera.cullingMask = previousCullingMask & ~(1 << EditorContactPreview.Layer);
                }
                for (int i = 0; i < renderers.Length; i++) renderers[i].forceRenderingOff = true;
                ReportProgress("render-background");
                RenderStudio(rt); RenderTexture.active = rt;
                ReportProgress("readback-background");
                output.ReadPixels(new Rect(0, 0, Width, Height), 0, 0); output.Apply(); Color32[] background = output.GetPixels32();
                for (int i = 0; i < renderers.Length; i++) renderers[i].forceRenderingOff = wasForcedOff[i];
                if (!nativeRoad)
                {
                    ReportProgress("render-subject-warmup"); RenderStudio(rt);
                }
                if (contactProof)
                {
                    Need(shot.contact.submittedInstances == 5 && shot.contact.probes == 1 && shot.contact.validReceiver &&
                        !shot.contact.occupiedWheelPlane && shot.contact.receiverNormal.y > .99f &&
                        Mathf.Abs(shot.contact.receiverPoint.y - floor.transform.position.y) < .002f,
                        "Wheel photo requires one real floor probe and all five production body/tyre contact instances");
                    ReportProgress("render-contact-control"); RenderStudio(rt); RenderTexture.active = rt;
                    output.ReadPixels(new Rect(0, 0, Width, Height), 0, 0); output.Apply(); contactControl = output.GetPixels32();
                    shot.contact.controlFile = s.id.ToLowerInvariant() + "_wheel_without-contact.png";
                    File.WriteAllBytes(Path.Combine(directory, shot.contact.controlFile), output.EncodeToPNG());
                }
                if (stagedContacts != null) camera.cullingMask = previousCullingMask | (1 << EditorContactPreview.Layer);
                ReportProgress("render-subject-final"); RenderStudio(rt); RenderTexture.active = rt;
                ReportProgress("readback-subject");
                output.ReadPixels(new Rect(0, 0, Width, Height), 0, 0); output.Apply(); Color32[] pixels = output.GetPixels32();
                for (int i = 0; i < pixels.Length; i++)
                {
                    Color32 c = pixels[i], p = background[i];
                    if (c.r > 220 && c.b > 220 && c.g < 50) shot.magentaPixels++;
                    if (Math.Abs(c.r - p.r) + Math.Abs(c.g - p.g) + Math.Abs(c.b - p.b) > 24) shot.foregroundPixels++;
                }
                if (contactProof)
                {
                    Need(contactControl != null && contactControl.Length == pixels.Length, "Contact pixel control missing");
                    for (int i = 0; i < pixels.Length; i++)
                    {
                        Color32 included = pixels[i], excluded = contactControl[i];
                        int change = (excluded.r + excluded.g + excluded.b) - (included.r + included.g + included.b);
                        if (Math.Abs(excluded.r - included.r) + Math.Abs(excluded.g - included.g) + Math.Abs(excluded.b - included.b) >= 4)
                            shot.contact.changedPixels++;
                        if (change >= 4) shot.contact.darkenedPixels++;
                        if (change <= -4) shot.contact.brightenedPixels++;
                    }
                    Need(shot.contact.darkenedPixels >= Math.Max(12, pixels.Length / 200000) &&
                        shot.contact.brightenedPixels <= Math.Max(4, shot.contact.changedPixels / 20),
                        "Production contact submission produced no valid native darkening in the wheel photo");
                    Need(s.contact != null && !s.contact.wheelPhotoVerified, "Duplicate or missing manual contact subject evidence");
                    shot.contact.pixelVerified = true; s.contact.wheelPhotoVerified = true; evidence.manualContactSubjectsVerified++;
                }
                ReportProgress("encode-png");
                File.WriteAllBytes(Path.Combine(directory, shot.file), output.EncodeToPNG()); s.shots.Add(shot);
                Need(shot.foregroundPixels > pixels.Length / 400, "No visible native subject: " + shot.file);
                Need(shot.magentaPixels < 20, "Error-magenta in native image: " + shot.file);
            }
            finally
            {
                for (int i = 0; i < renderers.Length; i++) if (renderers[i] != null) renderers[i].forceRenderingOff = wasForcedOff[i];
                camera.cullingMask = previousCullingMask; camera.enabled = previousEnabled;
                camera.targetTexture = previousTarget; RenderTexture.active = old; Object.DestroyImmediate(output); RenderTexture.ReleaseTemporary(rt);
            }
        }
        // Production teardown uses Destroy (Play Mode). Release only owned transient data first,
        // then clear its references so Editor teardown never tries to Destroy imported assets.
        static void DestroySubject(GameObject root)
        {
            if (root == null) return; var owned = new HashSet<Mesh>();
            foreach (var cleanup in root.GetComponentsInChildren<AarisOwnedMeshCleanup>(true))
            {
                var meshes = (List<Mesh>)Get(cleanup, "ownedMeshes");
                foreach (Mesh mesh in meshes) if (mesh != null && !EditorUtility.IsPersistent(mesh)) owned.Add(mesh);
                meshes.Clear(); // Empty every owner's list before any Mesh or GameObject destruction.
            }
            foreach (Mesh mesh in owned) if (mesh != null) Object.DestroyImmediate(mesh);
            Object.DestroyImmediate(root);
        }
        static void DisposeFactory(Component factory)
        {
            if (factory == null) return; var owned = new HashSet<Object>();
            foreach (FieldInfo field in factory.GetType().GetFields(All))
            {
                if (field.IsStatic) continue; object value = field.GetValue(factory);
                if ((value is Material || value is Mesh) && value is Object obj && !EditorUtility.IsPersistent(obj))
                { owned.Add(obj); field.SetValue(factory, null); }
                else if (value is Material[] array) { foreach (var item in array) if (item != null && !EditorUtility.IsPersistent(item)) owned.Add(item); Array.Clear(array, 0, array.Length); }
                else if (value is Mesh[] meshes) { foreach (var item in meshes) if (item != null && !EditorUtility.IsPersistent(item)) owned.Add(item); Array.Clear(meshes, 0, meshes.Length); }
                else if (field.Name == "authoredMaterialCache" && value is IDictionary cache)
                { foreach (object item in cache.Values) if (item is Object obj2 && !EditorUtility.IsPersistent(obj2)) owned.Add(obj2); cache.Clear(); }
            }
            DestroySubject(factory.gameObject); foreach (Object item in owned) if (item != null) Object.DestroyImmediate(item);
        }
        static void Save() => File.WriteAllText(Path.Combine(directory, "evidence.json"), JsonUtility.ToJson(evidence, true));
        static void ReportProgress(string step, bool log = false)
        {
            progress.phase = step; progress.subject = currentSubject?.id ?? "";
            progress.view = currentSubject != null && viewIndex < ViewCount(currentSubject) ?
                ViewName(currentSubject, viewIndex) : "";
            progress.utc = DateTime.UtcNow.ToString("O");
            progress.elapsed = EditorApplication.timeSinceStartup - progress.started;
            progress.completedImages = evidence.completedImages;
            progress.completedSubjects = evidence.completedSubjects; progress.editorUpdates = evidence.editorUpdates;
            File.WriteAllText(Path.Combine(directory, "progress.json"), JsonUtility.ToJson(progress, true));
            if (log) Debug.Log("AARIS_FLEET_QA_PROGRESS " + step + " subject=" + progress.subject +
                " view=" + progress.view + " images=" + progress.completedImages + " editorUpdates=" + progress.editorUpdates);
        }
        static void RecordFailure(string context, Exception error)
        {
            string message = context + ": " + error.GetBaseException();
            evidence.errors.Add(message); Debug.LogError(message);
        }
        static void CleanupCurrent()
        {
            var contacts = stagedContacts; stagedContacts = null;
            if (contacts != null) Attempt(contacts.Dispose, "Manual production contact renderer cleanup");
            DestroySubject(subject); subject = null;
            if (world != null) while (world.transform.childCount > 0) DestroySubject(world.transform.GetChild(0).gameObject);
            if (bike != null) while (bike.transform.childCount > 0) DestroySubject(bike.transform.GetChild(0).gameObject);
        }
        static void UpdateCapture()
        {
            if (!running || stepping) return;
            stepping = true; evidence.editorUpdates++;
            try
            {
                if (phase == Phase.Build)
                {
                    if (subjectIndex == ExpectedSubjects) { Finish(); return; }
                    int index = FleetIndex(subjectIndex);
                    currentSubject = new Subject { id = SubjectIds[index], paintVariant = PaintVariants[index] };
                    evidence.subjects.Add(currentSubject); viewIndex = 0;
                    currentSubject.pointId = PaintPoint(currentSubject.id, currentSubject.paintVariant);
                    ReportProgress("build-subject", true); Save();
                    if (currentSubject.id == "Bike")
                    {
                        bike = new GameObject("Fleet QA actual production bike factory").AddComponent<AarisRoadsideBikeScenery>();
                        bike.enabled = false; subject = BuildBike(bike, currentSubject);
                    }
                    else subject = BuildCar(world, currentSubject);
                    // Return to the Editor loop after registration and the exact existing physics settle.
                    phase = Phase.Inspect; ReportProgress("subject-built", true); Save(); return;
                }
                if (phase == Phase.Inspect)
                {
                    Inspect(subject, currentSubject); phase = Phase.Shot;
                    ReportProgress("subject-inspected", true); Save(); return;
                }
                if (phase == Phase.Shot)
                {
                    ReportProgress("shot-begin", true);
                    WriteView(subject, currentSubject, viewIndex);
                    evidence.completedImages++; ReportProgress("shot-complete", true); Save();
                    viewIndex++;
                    if (viewIndex == ViewCount(currentSubject)) phase = Phase.Cleanup;
                    return; // One view per Editor update; optional wheel contact proof adds one control draw.
                }
                ReportProgress("cleanup-subject", true); CleanupCurrent();
                if (currentSubject.error == null && currentSubject.shots.Count == ViewCount(currentSubject))
                    evidence.completedSubjects++;
                currentSubject = null; subjectIndex++; viewIndex = 0; phase = Phase.Build;
                ReportProgress("subject-finished", true); Save();
            }
            catch (Exception e)
            {
                if (currentSubject != null && phase != Phase.Cleanup)
                {
                    currentSubject.error = e.GetBaseException().ToString(); RecordFailure(currentSubject.id, e);
                    phase = Phase.Cleanup;
                    try { ReportProgress("subject-failed", true); Save(); }
                    catch (Exception saveError) { RecordFailure("Progress save", saveError); Finish(); }
                }
                else { RecordFailure("Capture update", e); Finish(); }
            }
            finally
            {
                stepping = false;
                if (running) EditorApplication.QueuePlayerLoopUpdate();
            }
        }
        static void Attempt(Action cleanup, string label)
        {
            try { cleanup(); } catch (Exception e) { RecordFailure(label, e); }
        }
        static void Finish()
        {
            if (finishing) return;
            finishing = true; running = false; EditorApplication.update -= UpdateCapture;
            // Each cleanup is isolated so one failed ownership callback cannot skip other restoration.
            Attempt(CleanupCurrent, "Subject cleanup");
            Attempt(() => { if (studioRenderer != null) studioRenderer.depthPrimingMode = previousDepthPriming; }, "Depth priming restore");
            Attempt(() => DisposeFactory(bike), "Bike factory cleanup");
            Attempt(() => DisposeFactory(world), "Car factory cleanup");
            Attempt(DestroyPlayerScaleReference, "Production player reference cleanup");
            Attempt(() => { if (camera != null) Object.DestroyImmediate(camera.gameObject); }, "Camera cleanup");
            Attempt(() => { if (stagedRoadCollider != null) Object.DestroyImmediate(stagedRoadCollider); }, "Road receiver cleanup");
            Attempt(RestoreScenery, "Island scenery restore");
            if (!nativeRoad)
            {
                Attempt(() => { if (floor != null) Object.DestroyImmediate(floor); }, "Floor cleanup");
                Attempt(() => { if (floorMaterial != null) Object.DestroyImmediate(floorMaterial); }, "Floor material cleanup");
                Attempt(() => { if (RenderSettings.sun != null) Object.DestroyImmediate(RenderSettings.sun.gameObject); }, "Sun cleanup");
            }
            Attempt(() =>
            {
                ShaderUtil.allowAsyncCompilation = saved.asyncCompilation; Physics.simulationMode = saved.simulation;
                RenderSettings.ambientMode = saved.ambient; RenderSettings.ambientSkyColor = saved.sky;
                RenderSettings.ambientEquatorColor = saved.equator; RenderSettings.ambientGroundColor = saved.ground;
                RenderSettings.ambientIntensity = saved.intensity; RenderSettings.fog = saved.fog;
                RenderSettings.skybox = saved.skybox; RenderSettings.sun = saved.sun != null ? saved.sun : null;
                // URP's first construction synchronizes these engine globals from its asset.
                // Restore the pre-studio values, without writing the URP asset or saving settings.
                QualitySettings.antiAliasing = saved.antiAliasing; QualitySettings.enableLODCrossFade = saved.lodCrossFade;
                GraphicsSettings.useScriptableRenderPipelineBatching = saved.srpBatching;
                GraphicsSettings.lightsUseLinearIntensity = saved.linearLights;
                GraphicsSettings.lightsUseColorTemperature = saved.colorTemperature;
                evidence.qualityAntiAliasingRestored = QualitySettings.antiAliasing;
                evidence.qualityLODCrossFadeRestored = QualitySettings.enableLODCrossFade;
                evidence.settingsRestored = QualitySettings.antiAliasing == saved.antiAliasing &&
                    QualitySettings.enableLODCrossFade == saved.lodCrossFade &&
                    ShaderUtil.allowAsyncCompilation == saved.asyncCompilation && Physics.simulationMode == saved.simulation &&
                    GraphicsSettings.useScriptableRenderPipelineBatching == saved.srpBatching &&
                    GraphicsSettings.lightsUseLinearIntensity == saved.linearLights &&
                    GraphicsSettings.lightsUseColorTemperature == saved.colorTemperature &&
                    RenderSettings.ambientMode == saved.ambient && RenderSettings.ambientSkyColor == saved.sky &&
                    RenderSettings.ambientEquatorColor == saved.equator && RenderSettings.ambientGroundColor == saved.ground &&
                    RenderSettings.ambientIntensity == saved.intensity && RenderSettings.fog == saved.fog &&
                    RenderSettings.skybox == saved.skybox && RenderSettings.sun == (saved.sun != null ? saved.sun : null);
            }, "Global settings restore");
            if (!evidence.settingsRestored) evidence.errors.Add("Studio global settings were not restored");
            if (manualContacts)
            {
                evidence.productionContactBatchCaptured = evidence.manualContactSubjectsVerified == ExpectedSubjects;
                if (!evidence.productionContactBatchCaptured || evidence.manualContactRenderersCreated != ExpectedSubjects ||
                    evidence.manualContactRenderersDisposed != ExpectedSubjects)
                    evidence.errors.Add("Incomplete manual production contact pixels or renderer cleanup");
            }
            if (evidence.completedImages != ExpectedImages || evidence.completedSubjects != ExpectedSubjects || evidence.subjects.Count != ExpectedSubjects)
                evidence.errors.Add("Incomplete fleet: subjects=" + evidence.completedSubjects + " images=" + evidence.completedImages);
            if (evidence.runtimeErrorCount > 0) evidence.errors.Add("Native Unity Error/Exception/Assert logs=" + evidence.runtimeErrorCount);
            int exit = 1;
            try
            {
                evidence.result = evidence.errors.Count == 0 && evidence.runtimeErrorCount == 0 ? "PASS" : "FAIL";
                ReportProgress("finished", true); Save();
                // Log callbacks remain subscribed through all cleanup and evidence writes.
                if (evidence.runtimeErrorCount == 0 && evidence.errors.Count == 0) exit = 0;
                else if (evidence.result != "FAIL") { evidence.result = "FAIL"; Save(); }
            }
            catch (Exception e)
            {
                RecordFailure("Final evidence save", e); evidence.result = "FAIL";
                try { Save(); } catch (Exception finalSaveError) { Debug.LogError("Could not save failure evidence: " + finalSaveError); }
            }
            finally { Application.logMessageReceived -= CaptureLog; }
            if (exit == 0) Debug.Log("AARIS_FLEET_NATIVE_QA_PASS subjects=" + ExpectedSubjects + " images=" + ExpectedImages + " runtimeErrors=0");
            else Debug.LogError("AARIS_FLEET_NATIVE_QA_FAIL images=" + evidence.completedImages + " runtimeErrors=" + evidence.runtimeErrorCount);
            EditorApplication.Exit(exit);
        }
        public static void Capture()
        {
            string requested = Environment.GetEnvironmentVariable("AARIS_FLEET_QA_DIR");
            Need(!string.IsNullOrWhiteSpace(requested), "AARIS_FLEET_QA_DIR must explicitly name a /tmp directory");
            directory = Path.GetFullPath(requested); Need(directory.StartsWith("/tmp/", StringComparison.Ordinal), "QA output must stay under /tmp");
            Need(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "Batch native graphics required");
            Need(!Array.Exists(Environment.GetCommandLineArgs(), value => string.Equals(value, "-quit", StringComparison.OrdinalIgnoreCase)),
                "Do not pass -quit: staged capture exits after its final Editor update");
            Need(!running && !finishing, "A fleet capture is already active in this Editor");
            Directory.CreateDirectory(directory); evidence = new Evidence { stage = Environment.GetEnvironmentVariable("AARIS_FLEET_QA_LABEL") ?? "unspecified", unity = Application.unityVersion, graphicsApi = SystemInfo.graphicsDeviceType.ToString(), graphicsDevice = SystemInfo.graphicsDeviceName, result = "RUNNING" };
            evidence.highResolution = Environment.GetEnvironmentVariable("AARIS_FLEET_QA_HIGH_RES") == "1";
            Width = BaseWidth * (evidence.highResolution ? 2 : 1);
            Height = BaseHeight * (evidence.highResolution ? 2 : 1);
            evidence.captureWidth = Width; evidence.captureHeight = Height;
            if (evidence.highResolution) evidence.scope += " Native Editor capture raster is doubled for detail review; production rendering resolution is unchanged.";
            saved = new SavedSettings(); progress = new Progress { started = EditorApplication.timeSinceStartup };
            activeLampLayout = Environment.GetEnvironmentVariable("AARIS_FLEET_QA_ACTIVE_LAMPS") == "1";
            scaleViews = Environment.GetEnvironmentVariable("AARIS_FLEET_QA_SCALE") == "1";
            carsOnly = Environment.GetEnvironmentVariable("AARIS_FLEET_QA_CARS_ONLY") == "1";
            heroViews = Environment.GetEnvironmentVariable("AARIS_FLEET_QA_HERO") == "1";
            manualContacts = Environment.GetEnvironmentVariable("AARIS_FLEET_QA_MANUAL_CONTACTS") == "1";
            nativeRoad = Environment.GetEnvironmentVariable("AARIS_FLEET_QA_NATIVE_ROAD") == "1";
            heroPair = Environment.GetEnvironmentVariable("AARIS_FLEET_QA_NATIVE_HERO_PAIR") == "1";
            Need(!heroPair || (nativeRoad && !carsOnly && !manualContacts && !activeLampLayout && !scaleViews),
                "The native hero pair requires the island scene and no other capture variants");
            stageOrigin = Vector3.zero;
            Need(!manualContacts || (carsOnly && !nativeRoad), "Manual production contact staging requires the cars-only studio");
            evidence.manualEditorContactStaging = manualContacts;
            evidence.productionContactRegistrationCaptured = false;
            if (manualContacts) evidence.scope += " Existing production contact renderer/material/BindVehicle footprint manually staged in Editor; Play registration and runtime frame scheduling are not measured. Wheel views include a layer-isolated native pixel control.";
            Need(SubjectIds[SubjectIds.Length - 1] == "Bike", "The optional car scope requires Bike to be the final fleet entry");
            evidence.forcedActiveLampLayout = activeLampLayout;
            evidence.carsOnly = carsOnly;
            evidence.heroViews = heroViews;
            evidence.expectedSubjects = ExpectedSubjects; evidence.expectedImages = ExpectedImages;
            evidence.scope += heroPair ? " Two hero views in the full island scene, one for GT and one for Bike." :
                carsOnly ? " Cars-only capture: Hatchback, SUV, GT and Utility; Bike is excluded." :
                " Default fleet capture includes Hatchback, SUV, GT, Utility and Bike.";
            if (scaleViews) evidence.scope += " Scale views use the production player model in its authored pose at the game's configured standing height.";
            if (heroViews) evidence.scope += " Extra car hero views use a 1.10m camera height and 32-degree vertical field of view with full-car framing margins; production assets and stage lighting are unchanged.";
            if (activeLampLayout) evidence.scope += " Extra car views show forced active lens layout, not driving physics: production headlampOn/brakeLamp materials and reverse-lens renderer, restored after each view.";
            evidence.qualityAntiAliasingBefore = saved.antiAliasing; evidence.qualityLODCrossFadeBefore = saved.lodCrossFade;
            subjectIndex = 0; viewIndex = 0; phase = Phase.Build; running = true;
            Application.logMessageReceived += CaptureLog;
            try
            {
                ReportProgress("studio-setup", true); Save();
                if (nativeRoad) SetupNativeRoad();
                ShaderUtil.allowAsyncCompilation = false; Physics.simulationMode = SimulationMode.Script; SetupStudio();
                if (scaleViews) BuildPlayerScaleReference();
                evidence.qualityAntiAliasingInitialized = QualitySettings.antiAliasing;
                evidence.qualityLODCrossFadeInitialized = QualitySettings.enableLODCrossFade;
                world = new GameObject("Fleet QA actual production car factory").AddComponent<AarisVehicleWorld>(); world.enabled = false;
                Need((bool)World.GetMethod("Setup", All, null, Type.EmptyTypes, null).Invoke(world, null), "Production vehicle Setup failed");
                ReportProgress("studio-ready", true); Save();
                EditorApplication.update += UpdateCapture;
                EditorApplication.QueuePlayerLoopUpdate();
            }
            catch (Exception e) { RecordFailure("Studio setup", e); Finish(); }
        }
    }
}
#endif
