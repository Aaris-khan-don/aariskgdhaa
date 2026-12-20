#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Drives the actual rival's vault admission, integration and LOD transition
    /// methods against native house triangles and the production streamed index.
    /// No Play Mode, authored scene saves, player mutation or device FPS claim.
    /// </summary>
    public static class AarisArchitecturalVaultQA
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly string Folder = Path.Combine(Path.GetTempPath(), "aaris-architectural-vault-qa");
        const float Dt = 1f / 60f;
        // Outside the authored two-kilometre terrain: the real authoring helper
        // must sample this fixture tile even when the saved map is also open.
        static readonly Vector3 Origin = new Vector3(10000f, 6f, 10000f);
        static readonly Type RivalType = typeof(AarisOfflineBRDirector).Assembly.GetType("Aaris.MapReview.AarisOfflineRival", true);
        static readonly FieldInfo ActiveDirector = typeof(AarisOfflineBRDirector).GetField("activeDirector", BindingFlags.Static | BindingFlags.NonPublic);
        static StringBuilder text;
        static Receipt receipt;
        static readonly List<CaseResult> cases = new List<CaseResult>();
        static int failures, checks, errors;

        delegate bool BeginQuery(AarisArchitecturalTraversal traversal, int link, bool fromInside, float now);
        delegate bool AdvanceQuery(float now, float dt, float playerDistanceSquared);
        delegate void BodyQuery(bool virtualized);
        delegate bool ReserveQuery(int link, int owner, float now, float seconds);
        delegate void ReleaseQuery(int link, int owner);
        delegate bool SupportQuery(Vector3 feet, out float support, bool wholeFootprint, float maximumDrop);

        [Serializable] sealed class Receipt
        {
            public string status, createdUtc, unity, graphicsDevice, graphicsApi, scope, limitations;
            public int styles, authoredLinks, checks, failures, observedErrors, motionCases, negativeCases;
            public float capsuleHeight = 1.8f, capsuleRadius = .31f, skinWidth = .05f, stepOffset = .28f;
            public string[] scenePathsBefore, scenePathsAfter;
            public bool[] sceneDirtyBefore, sceneDirtyAfter;
            public CaseResult[] cases;
        }

        [Serializable] sealed class CaseResult
        {
            public string style, direction, mode, result, reason;
            public bool admitted, completed, aborted, switched, initialVirtual, finalVirtual;
            public int ticks;
            public float launchFeetOffset, finalFeetOffset, elapsed, duration, horizontalError, largestScheduledTick, maximumArcError;
            public Vector3 start, end, expectedEnd;
        }

        sealed class Fixture : IDisposable
        {
            internal readonly Scene scene;
            internal readonly PhysicsScene physics;
            internal readonly GameObject root, house;
            internal readonly Terrain terrain;
            internal readonly TerrainData terrainData;
            internal readonly AarisBattleRoyaleHouseGeometry.Result geometry;
            internal readonly AarisArchitecturalTraversal traversal;
            internal readonly AarisNearbyColliders grid;
            internal readonly AarisOfflineBRDirector owner;
            internal readonly MeshCollider houseCollider;
            internal readonly BoxCollider headBlock, insideBlock, outsideBlock;
            internal readonly Vector3 inside, outside;
            internal readonly string label;
            internal readonly ReserveQuery reserve;
            internal readonly ReleaseQuery release;
            internal readonly SupportQuery support;
            internal Component rival;
            internal CharacterController capsule;
            internal BeginQuery begin;
            internal AdvanceQuery advance;
            internal BodyQuery body;
            readonly object originalDirector;

            internal Fixture(int style)
            {
                label = AarisBattleRoyaleHouseGeometry.Styles[style];
                originalDirector = ActiveDirector.GetValue(null);
                scene = EditorSceneManager.NewPreviewScene();
                physics = scene.GetPhysicsScene();
                try
                {
                    if (!physics.IsValid() || physics.Equals(Physics.defaultPhysicsScene))
                        throw new InvalidOperationException("PREVIEW_PHYSICS_NOT_ISOLATED");
                    root = NewObject("Temporary real rival vault fixture", scene);
                    terrainData = new TerrainData { heightmapResolution = 33, size = new Vector3(64f, 8f, 64f) };
                    var ground = NewObject("Native flat vault terrain", scene, root.transform);
                    ground.transform.position = Origin + new Vector3(-32f, -.15f, -32f);
                    terrain = ground.AddComponent<Terrain>();
                    terrain.terrainData = terrainData;
                    ground.AddComponent<TerrainCollider>().terrainData = terrainData;
                    terrain.Flush();
                    bool found = false;
                    foreach (Terrain active in Terrain.activeTerrains) if (active == terrain) found = true;
                    if (!found) throw new InvalidOperationException("PREVIEW_TERRAIN_NOT_VISIBLE_TO_ACTUAL_VAULT_BAKER");

                    var spec = new AarisBattleRoyaleHouseGeometry.Specification {
                        style = style, width = 8.6f, depth = 8.6f, scale = 1.25f,
                        frontGround = -.15f, backGround = -.15f, stairGround = -.15f };
                    geometry = AarisBattleRoyaleHouseGeometry.Build(spec);
                    house = NewObject("Actual collision and authored vault links", scene, root.transform);
                    house.transform.SetPositionAndRotation(Origin, Quaternion.Euler(0f, 37f, 0f));
                    house.transform.localScale = Vector3.one * spec.scale;
                    houseCollider = house.AddComponent<MeshCollider>();
                    houseCollider.sharedMesh = geometry.collision;
                    var cover = house.AddComponent<AarisArchitecturalCover>();
                    var boxes = new AarisArchitecturalCover.BoxShape[geometry.solids.Length];
                    for (int i = 0; i < boxes.Length; i++)
                        boxes[i] = new AarisArchitecturalCover.BoxShape(geometry.solids[i].center,
                            geometry.solids[i].size, geometry.solids[i].rotation);
                    cover.SetShapes(boxes);
                    traversal = house.AddComponent<AarisArchitecturalTraversal>();
                    var routes = new AarisArchitecturalTraversal.Route[geometry.traversalRoutes.Length];
                    for (int i = 0; i < routes.Length; i++)
                        routes[i] = new AarisArchitecturalTraversal.Route {
                            kind = geometry.traversalRoutes[i].kind, points = geometry.traversalRoutes[i].points,
                            clearWidth = geometry.traversalRoutes[i].clearWidth };
                    traversal.SetRoutes(routes);
                    var links = AarisArchitecturalVaultBaker.BuildLinks(label, house.transform.localToWorldMatrix,
                        spec, geometry, out string authoring);
                    text.AppendLine("AUTHORING " + authoring);
                    if (links.Length < 1) throw new InvalidOperationException("NO_VALID_GROUND_WINDOW_LINK: " + authoring);
                    traversal.SetVaultLinks(links);
                    receipt.authoredLinks += links.Length;
                    inside = house.transform.TransformPoint(links[0].insideFeet);
                    outside = house.transform.TransformPoint(links[0].outsideFeet);
                    Vector3 window = house.transform.TransformPoint(links[0].openingCenter);
                    // Standing at the endpoints remains clear; the airborne head
                    // must not cross this real, indexed low ceiling.
                    headBlock = Block("Actual head obstruction", new Vector3(window.x, Origin.y + 2.5f, window.z),
                        new Vector3(3f, .30f, 3f));
                    insideBlock = Block("Actual inside landing obstruction", inside + Vector3.up * .85f,
                        new Vector3(.80f, 1.7f, .80f));
                    outsideBlock = Block("Actual outside landing obstruction", outside + Vector3.up * .85f,
                        new Vector3(.80f, 1.7f, .80f));

                    var distant = NewObject("Distant fixture target", scene, root.transform);
                    distant.transform.position = Origin + Vector3.right * 1000f;
                    grid = NewObject("Production architectural movement index", scene, root.transform).AddComponent<AarisNearbyColliders>();
                    Set(grid, "target", distant.transform);
                    Collider[] obstacles = { houseCollider, headBlock, insideBlock, outsideBlock };
                    int count = obstacles.Length;
                    Set(grid, "obstacles", obstacles);
                    Set(grid, "worldBounds", new Bounds[count]);
                    Set(grid, "localBoxBounds", new Bounds[count]);
                    Set(grid, "worldToBox", new Matrix4x4[count]);
                    foreach (string name in new[] { "streamed", "disabledByStreaming", "colliderReleaseQueued" }) Set(grid, name, new bool[count]);
                    foreach (string name in new[] { "visited", "wanted", "probeVisited" }) Set(grid, name, new int[count]);
                    Set(grid, "active", new List<int>());
                    Set(grid, "nextActive", new List<int>());
                    Physics.SyncTransforms();
                    for (int i = 0; i < count; i++) Call(grid, "IndexCollider", i);
                    Set(grid, "indexReady", true);
                    headBlock.enabled = insideBlock.enabled = outsideBlock.enabled = false;
                    owner = NewObject("Actual rival director fixture", scene, root.transform).AddComponent<AarisOfflineBRDirector>();
                    owner.enabled = false;
                    Set(owner, "nearbyColliders", grid);
                    Set(owner, "terrains", new[] { terrain });
                    Call(owner, "CacheTerrainProbeMetadata");
                    reserve = Bind<ReserveQuery>(traversal, "TryReserveVault");
                    release = Bind<ReleaseQuery>(traversal, "ReleaseVault");
                    support = Bind<SupportQuery>(owner, "TryRivalVaultSupport");
                    if (!traversal.TryGetPreparedVault(0, true, out _, out _, out _))
                        throw new InvalidOperationException("PRODUCTION_INDEX_DID_NOT_PREPARE_VAULT");
                }
                catch { Dispose(); throw; }
            }

            BoxCollider Block(string name, Vector3 center, Vector3 size)
            {
                var item = NewObject(name, scene, root.transform);
                item.transform.position = center;
                var collider = item.AddComponent<BoxCollider>(); collider.size = size;
                return collider;
            }

            internal void ResetActor(bool fromInside, bool virtualized, CaseResult row)
            {
                RemoveActor();
                headBlock.enabled = insideBlock.enabled = outsideBlock.enabled = false;
                houseCollider.enabled = true;
                ((bool[])Get(grid, "disabledByStreaming"))[0] = false;
                var actor = NewObject("Actual AarisOfflineRival under test", scene, root.transform);
                actor.layer = 2;
                Vector3 start = fromInside ? inside : outside;
                actor.transform.position = start;
                capsule = actor.AddComponent<CharacterController>();
                capsule.height = 1.8f; capsule.radius = .31f; capsule.center = Vector3.up * .9f;
                capsule.skinWidth = .05f; capsule.stepOffset = .28f; capsule.slopeLimit = 43f;
                capsule.minMoveDistance = 0f; capsule.detectCollisions = true;
                var health = actor.AddComponent<AarisOfflineHealth>();
                rival = actor.AddComponent(RivalType);
                ((Behaviour)rival).enabled = false; // Only the real methods named below are driven.
                Set(rival, "owner", owner); Set(rival, "capsule", capsule);
                Set(rival, "health", health); Set(rival, "spatialSlot", 0);
                ((Array)Get(owner, "rivals")).SetValue(rival, 0);
                begin = Bind<BeginQuery>(rival, "BeginGroundWindowVault");
                advance = Bind<AdvanceQuery>(rival, "AdvanceGroundWindowVault");
                body = Bind<BodyQuery>(rival, "SetSimulationBody");
                Physics.SyncTransforms();
                if (virtualized)
                {
                    body(true);
                    houseCollider.enabled = false;
                    ((bool[])Get(grid, "disabledByStreaming"))[0] = true;
                }
                else
                {
                    float speed = 0f;
                    for (int i = 0; i < 35; i++)
                    {
                        speed -= 21.5f * Dt;
                        CollisionFlags flags = capsule.Move(Vector3.up * (speed * Dt));
                        physics.Simulate(Dt);
                        if ((flags & CollisionFlags.Below) != 0) speed = -1.5f;
                    }
                    if (!capsule.isGrounded) throw new InvalidOperationException("NATIVE_LAUNCH_DID_NOT_SETTLE");
                }
                Call(owner, "TrackRivalPosition", 0, rival, rival.transform.position);
                if (!support(rival.transform.position, out float height, true, .3f))
                    throw new InvalidOperationException("ACTUAL_LAUNCH_SUPPORT_UNAVAILABLE");
                row.launchFeetOffset = rival.transform.position.y - height;
                row.start = rival.transform.position;
                row.expectedEnd = fromInside ? outside : inside;
                row.initialVirtual = virtualized;
            }

            internal bool Active => (bool)GetProperty(rival, "GroundWindowVaultActive");
            internal bool Aborted => (bool)GetProperty(rival, "GroundWindowVaultAborted");
            internal AarisArchitecturalTraversal.VaultArc Arc => (AarisArchitecturalTraversal.VaultArc)Get(rival, "groundWindowArc");

            internal void RemoveActor()
            {
                if (rival != null) Object.DestroyImmediate(rival.gameObject);
                if (owner != null) ((Array)Get(owner, "rivals")).SetValue(null, 0);
                rival = null; capsule = null;
                if (release != null) { release(0, 0); release(0, 1); }
            }

            public void Dispose()
            {
                try { RemoveActor(); }
                finally
                {
                    try
                    {
                        if (root != null) Object.DestroyImmediate(root);
                        if (geometry != null) AarisBattleRoyaleHouseGeometry.Destroy(geometry);
                        if (terrainData != null) Object.DestroyImmediate(terrainData);
                        if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
                    }
                    finally { ActiveDirector.SetValue(null, originalDirector); }
                }
            }
        }

        [MenuItem("Aaris/CI/Verify actual rival ground-window vaults")]
        public static void Run()
        {
            failures = checks = errors = 0; cases.Clear(); text = new StringBuilder();
            receipt = new Receipt {
                createdUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                unity = Application.unityVersion, graphicsDevice = SystemInfo.graphicsDeviceName,
                graphicsApi = SystemInfo.graphicsDeviceType.ToString(),
                scope = "Actual AarisOfflineRival admission, native CharacterController and streamed virtual integration; one authored ground window per recipe, both directions.",
                limitations = "Isolated native Edit Mode fixtures with flat terrain and controlled blockers. The production Editor-only admission-budget bypass is active: this does not test the two-admissions-per-rendered-frame throttle. Does not prove natural AI route selection, full saved-map neighbours, 100-bot frame time, mobile FPS, character animation or visual quality." };
            Snapshot(out receipt.scenePathsBefore, out receipt.sceneDirtyBefore);
            Application.logMessageReceived += ObserveLog;
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                    throw new InvalidOperationException("EDITOR_BUSY");
                for (int style = 0; style < AarisBattleRoyaleHouseGeometry.Styles.Length; style++)
                {
                    try
                    {
                        using (var fixture = new Fixture(style))
                        {
                            receipt.styles++;
                            for (int direction = 0; direction < 2; direction++)
                                for (int mode = 0; mode < 4; mode++) Motion(fixture, direction == 0, mode);
                            if (style == 0)
                            {
                                Check(!fixture.reserve(0, 1, -1f, 1.5f) &&
                                    !fixture.reserve(0, 1, float.NaN, 1.5f) &&
                                    !fixture.reserve(0, 1, float.MaxValue, 1.5f),
                                    "Invalid clock values cannot reserve a vault");
                                for (int direction = 0; direction < 2; direction++)
                                    for (int mode = 0; mode < 2; mode++)
                                        for (int obstruction = 0; obstruction < 3; obstruction++)
                                            Negative(fixture, direction == 0, mode == 1, obstruction);
                                DynamicOccupancy(fixture, true);
                                DynamicOccupancy(fixture, false);
                            }
                        }
                    }
                    catch (Exception ex) { Check(false, "FIXTURE " + style + " " + ex.GetBaseException().Message); }
                }
            }
            catch (Exception ex) { Check(false, "RUN " + ex.GetBaseException().Message); }
            finally { Application.logMessageReceived -= ObserveLog; }
            Snapshot(out receipt.scenePathsAfter, out receipt.sceneDirtyAfter);
            Check(Same(receipt.scenePathsBefore, receipt.scenePathsAfter) && Same(receipt.sceneDirtyBefore, receipt.sceneDirtyAfter),
                "Original loaded scene paths and dirty flags preserved");
            Check(errors == 0, "Observed Unity errors/exceptions/assertions=" + errors);
            Check(receipt.styles == 8 && receipt.motionCases == 64 && receipt.negativeCases == 14,
                "Required cases completed: styles=" + receipt.styles + " motion=" + receipt.motionCases + " negative=" + receipt.negativeCases);
            receipt.checks = checks; receipt.failures = failures; receipt.observedErrors = errors;
            receipt.status = failures == 0 ? "passed" : "failed"; receipt.cases = cases.ToArray();
            Directory.CreateDirectory(Folder);
            text.AppendLine("RESULT=" + receipt.status.ToUpperInvariant());
            text.AppendLine(receipt.scope); text.AppendLine(receipt.limitations);
            File.WriteAllText(Path.Combine(Folder, "report.txt"), text.ToString());
            File.WriteAllText(Path.Combine(Folder, "report.json"), JsonUtility.ToJson(receipt, true));
            if (failures == 0) Debug.Log("ARCHITECTURAL_VAULT_QA_PASS " + Folder);
            else Debug.LogError("ARCHITECTURAL_VAULT_QA_FAIL " + failures + " " + Folder);
        }

        public static void RunBatch()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("RunBatch is for a dedicated batch Editor only; use Run in a live GUI.");
            try { Run(); EditorApplication.Exit(failures == 0 ? 0 : 1); }
            catch (Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); }
        }

        static void Motion(Fixture f, bool fromInside, int mode)
        {
            bool initialVirtual = mode == 1 || mode == 3;
            string[] modes = { "native_60Hz", "virtual_350_460ms", "native_to_virtual_midair", "virtual_to_native_midair" };
            var row = new CaseResult { style = f.label, direction = fromInside ? "inside_to_outside" : "outside_to_inside", mode = modes[mode] };
            int startFailures = failures;
            try
            {
                f.ResetActor(fromInside, initialVirtual, row);
                float now = 100f;
                row.admitted = f.begin(f.traversal, 0, fromInside, now);
                if (!row.admitted) throw new InvalidOperationException("ACTUAL_RIVAL_REJECTED_CLEAR_AUTHORED_VAULT; measured launch offset=" + row.launchFeetOffset.ToString("F5"));
                row.duration = f.Arc.duration;
                bool switched = false;
                for (int tick = 0; tick < 180 && f.Active; tick++)
                {
                    float switchAt = mode == 3 ? f.Arc.duration * .65f : .12f;
                    if ((mode == 2 || mode == 3) && !switched && f.Arc.elapsed >= switchAt)
                    {
                        Vector3 position = f.rival.transform.position;
                        float elapsed = f.Arc.elapsed, up = (float)Get(f.rival, "verticalSpeed");
                        bool nextVirtual = mode == 2;
                        f.body(nextVirtual);
                        Check((f.rival.transform.position - position).sqrMagnitude < .00000001f &&
                            Mathf.Abs(f.Arc.elapsed - elapsed) < .000001f &&
                            Mathf.Abs((float)Get(f.rival, "verticalSpeed") - up) < .000001f &&
                            f.capsule.enabled == !nextVirtual,
                            CaseName(row) + " mode switch preserves position, arc time and vertical velocity");
                        switched = row.switched = true;
                    }
                    bool virtualNow = (bool)Get(f.rival, "virtualBody");
                    float dt = virtualNow ? ((mode == 3 && !switched) ? .14f : (tick % 2 == 0 ? .35f : .46f)) : Dt;
                    row.largestScheduledTick = Mathf.Max(row.largestScheduledTick, dt);
                    now += dt;
                    if (!f.advance(now, dt, 1000f * 1000f)) throw new InvalidOperationException("ACTIVE_RIVAL_DID_NOT_HANDLE_VAULT_TICK");
                    if (!virtualNow) f.physics.Simulate(Dt);
                    row.ticks++;
                    if (f.Active && !f.Aborted && f.Arc.elapsed < f.Arc.duration - .0001f)
                        row.maximumArcError = Mathf.Max(row.maximumArcError,
                            Vector3.Distance(f.rival.transform.position, f.Arc.FeetAt(f.Arc.elapsed)));
                    if (!virtualNow && f.Active && Mathf.Abs(f.capsule.stepOffset) > .0001f)
                        throw new InvalidOperationException("NATIVE_AIRBORNE_STEP_OFFSET_NOT_ZERO");
                    if (mode == 1 && f.houseCollider.enabled)
                        throw new InvalidOperationException("VIRTUAL_VAULT_WOKE_NATIVE_HOUSE_COLLIDER");
                }
                row.completed = !f.Active; row.aborted = f.Aborted;
                row.elapsed = f.Arc.elapsed; row.end = f.rival.transform.position;
                row.finalVirtual = (bool)Get(f.rival, "virtualBody");
                Vector3 horizontal = row.end - row.expectedEnd; horizontal.y = 0f;
                row.horizontalError = horizontal.magnitude;
                bool supported = f.support(row.end, out float support, true, .3f);
                row.finalFeetOffset = supported ? row.end.y - support : float.NaN;
                Check(row.completed && !row.aborted && row.elapsed >= row.duration - .0001f,
                    CaseName(row) + " completed real arc without recovery/abort");
                Check(supported && row.horizontalError < .09f && row.finalFeetOffset >= -.06f && row.finalFeetOffset <= .13f,
                    CaseName(row) + " real supported destination; horizontal=" + row.horizontalError.ToString("F5") + " sole=" + row.finalFeetOffset.ToString("F5"));
                Check(row.maximumArcError < .075f && Mathf.Abs(f.capsule.stepOffset - .28f) < .0001f,
                    CaseName(row) + " bounded native/virtual arc deviation and restored step offset; deviation=" + row.maximumArcError.ToString("F5"));
                if (mode >= 2) Check(switched, CaseName(row) + " actual midair transition executed");
                if (mode == 1) Check(row.largestScheduledTick >= .46f && !f.houseCollider.enabled,
                    CaseName(row) + " .35/.46 second scheduled ticks traversed with native house collider disabled");
            }
            catch (Exception ex) { row.reason = ex.GetBaseException().Message; Check(false, CaseName(row) + " " + row.reason); }
            finally
            {
                row.result = failures == startFailures ? "passed" : "failed";
                cases.Add(row); receipt.motionCases++; f.RemoveActor();
            }
        }

        static void Negative(Fixture f, bool fromInside, bool virtualized, int obstruction)
        {
            string[] names = { "blocked_head", "blocked_landing", "other_owner_reservation" };
            var row = new CaseResult { style = f.label, direction = fromInside ? "inside_to_outside" : "outside_to_inside",
                mode = (virtualized ? "virtual_" : "native_") + names[obstruction] };
            int startFailures = failures;
            try
            {
                f.ResetActor(fromInside, virtualized, row);
                if (obstruction == 0) f.headBlock.enabled = true;
                else if (obstruction == 1) (fromInside ? f.outsideBlock : f.insideBlock).enabled = true;
                else if (!f.reserve(0, 1, 100f, 1.5f)) throw new InvalidOperationException("OTHER_OWNER_RESERVATION_SETUP_FAILED");
                Physics.SyncTransforms();
                row.admitted = f.begin(f.traversal, 0, fromInside, 100.1f);
                row.end = f.rival.transform.position;
                Check(!row.admitted && !f.Active && (row.end - row.start).sqrMagnitude < .00000001f,
                    CaseName(row) + " rejected before movement");
                if (obstruction == 2)
                    Check(f.reserve(0, 1, 100.2f, 1.5f), CaseName(row) + " other owner's reservation remains intact");
                f.headBlock.enabled = f.insideBlock.enabled = f.outsideBlock.enabled = false;
                f.release(0, 1); Physics.SyncTransforms();
                Check(f.begin(f.traversal, 0, fromInside, 102f), CaseName(row) + " admits the same pose after blocker/reservation removal");
            }
            catch (Exception ex) { row.reason = ex.GetBaseException().Message; Check(false, CaseName(row) + " " + row.reason); }
            finally
            {
                row.result = failures == startFailures ? "passed" : "failed";
                cases.Add(row); receipt.negativeCases++; f.RemoveActor();
            }
        }

        static void DynamicOccupancy(Fixture f, bool fromInside)
        {
            var row = new CaseResult { style = f.label, direction = fromInside ? "inside_to_outside" : "outside_to_inside",
                mode = "virtual_landing_occupied_after_admission" };
            int startFailures = failures;
            Component intruder = null;
            try
            {
                f.ResetActor(fromInside, true, row);
                row.admitted = f.begin(f.traversal, 0, fromInside, 100f);
                if (!row.admitted) throw new InvalidOperationException("DYNAMIC_CASE_INITIAL_ADMISSION_FAILED");
                f.advance(100.12f, .12f, 1000f * 1000f);
                if (!f.Active || f.Aborted)
                    throw new InvalidOperationException("DYNAMIC_CASE_NOT_IN_CLEAR_FLIGHT_BEFORE_INTRUDER");
                var other = NewObject("Actual rival entering the landing after takeoff", f.scene, f.root.transform);
                other.transform.position = row.expectedEnd;
                var health = other.AddComponent<AarisOfflineHealth>();
                intruder = other.AddComponent(RivalType); ((Behaviour)intruder).enabled = false;
                Set(intruder, "owner", f.owner); Set(intruder, "health", health); Set(intruder, "spatialSlot", 1);
                ((Array)Get(f.owner, "rivals")).SetValue(intruder, 1);
                Call(f.owner, "TrackRivalPosition", 1, intruder, other.transform.position);
                float now = 100.12f, minimumSeparation = float.PositiveInfinity;
                bool aborted = false;
                for (int tick = 0; tick < 24 && f.Active; tick++)
                {
                    float dt = tick % 2 == 0 ? .35f : .46f; now += dt;
                    f.advance(now, dt, 1000f * 1000f); row.ticks++;
                    Vector3 away = f.rival.transform.position - other.transform.position;
                    if (Mathf.Abs(away.y) <= 2.5f)
                    { away.y = 0f; minimumSeparation = Mathf.Min(minimumSeparation, away.magnitude); }
                    aborted |= f.Aborted;
                }
                row.aborted = aborted; row.completed = !f.Active; row.end = f.rival.transform.position;
                Check(aborted, CaseName(row) + " real arc detects a newly occupied landing");
                Check(minimumSeparation >= .639f, CaseName(row) + " every observed fallback preserves rival spacing; minimum=" + minimumSeparation.ToString("F5"));
                if (!f.Active)
                {
                    Vector3 away = row.end - other.transform.position; away.y = 0f;
                    Check(away.magnitude >= .639f && f.support(row.end, out _, true, .3f),
                        CaseName(row) + " any recovery completion is supported and outside the occupied landing");
                }
                Check(!f.houseCollider.enabled, CaseName(row) + " dynamic virtual recovery keeps native house collider streamed out");
            }
            catch (Exception ex) { row.reason = ex.GetBaseException().Message; Check(false, CaseName(row) + " " + row.reason); }
            finally
            {
                if (intruder != null) Object.DestroyImmediate(intruder.gameObject);
                ((Array)Get(f.owner, "rivals")).SetValue(null, 1);
                row.result = failures == startFailures ? "passed" : "failed";
                cases.Add(row); receipt.negativeCases++; f.RemoveActor();
            }
        }

        static string CaseName(CaseResult row) => row.style + " " + row.direction + " " + row.mode;
        static void Check(bool pass, string message) { checks++; if (!pass) failures++; text.AppendLine((pass ? "PASS " : "FAIL ") + message); }
        static void ObserveLog(string condition, string trace, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
            { errors++; text.AppendLine("OBSERVED_ERROR " + condition); }
        }
        static GameObject NewObject(string name, Scene scene, Transform parent = null)
        {
            var go = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
            SceneManager.MoveGameObjectToScene(go, scene);
            if (parent != null) go.transform.SetParent(parent, false);
            return go;
        }
        static T Bind<T>(object target, string name) where T : Delegate
        {
            MethodInfo method = target.GetType().GetMethod(name, Private);
            if (method == null) throw new MissingMethodException(target.GetType().FullName, name);
            return (T)Delegate.CreateDelegate(typeof(T), target, method);
        }
        static object Get(object target, string name)
        {
            FieldInfo field = target.GetType().GetField(name, Private);
            if (field == null) throw new MissingFieldException(target.GetType().FullName, name);
            return field.GetValue(target);
        }
        static void Set(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, Private);
            if (field == null) throw new MissingFieldException(target.GetType().FullName, name);
            field.SetValue(target, value);
        }
        static object Call(object target, string name, params object[] args)
        {
            MethodInfo method = target.GetType().GetMethod(name, Private);
            if (method == null) throw new MissingMethodException(target.GetType().FullName, name);
            return method.Invoke(target, args);
        }
        static object GetProperty(object target, string name)
        {
            PropertyInfo property = target.GetType().GetProperty(name, Private);
            if (property == null) throw new MissingMemberException(target.GetType().FullName, name);
            return property.GetValue(target);
        }
        static void Snapshot(out string[] paths, out bool[] dirty)
        {
            paths = new string[SceneManager.sceneCount]; dirty = new bool[paths.Length];
            for (int i = 0; i < paths.Length; i++)
            { Scene scene = SceneManager.GetSceneAt(i); paths[i] = scene.path; dirty[i] = scene.isDirty; }
        }
        static bool Same<T>(T[] a, T[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (!EqualityComparer<T>.Default.Equals(a[i], b[i])) return false;
            return true;
        }
    }
}
#endif
